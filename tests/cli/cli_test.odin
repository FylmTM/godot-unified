// unified:cli's library parts (src/cli/README.md, Testing): the config and .env parsers, zip writing and reading,
// build manifests, SHA-256, and the small parsers the commands use. The commands themselves run end to end in
// `uni selftest` and every CI job.
package test_cli

import "core:fmt"
import "core:os"
import "core:slice"
import "core:strings"
import "core:testing"
import "core:time"
import "unified:cli"
import "unified:level"

@(test)
config_sections_keys_quotes_comments :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	config := cli.config_parse(
		`; a comment
top = "level"
[odin]
tag = "dev-2026-11a"
commit = 9a6991685
[godot_templates]
version.txt = "abc"
`,
	)
	value, ok := cli.config_get(config, "odin", "tag")
	testing.expect(t, ok)
	testing.expect_value(t, value, "dev-2026-11a")
	value, ok = cli.config_get(config, "odin", "commit")
	testing.expect_value(t, value, "9a6991685")
	value, ok = cli.config_get(config, "", "top")
	testing.expect_value(t, value, "level")
	value, ok = cli.config_get(config, "godot_templates", "version.txt")
	testing.expect_value(t, value, "abc")
	_, ok = cli.config_get(config, "odin", "missing")
	testing.expect(t, !ok)
}

@(test)
env_takes_unified_keys_only :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	pairs, err := cli.env_parse("# local paths\nUNIFIED_GODOT=/opt/godot/Godot\n\nUNIFIED_EOS_SDK = /sdk \n")
	testing.expect_value(t, err, "")
	testing.expect_value(t, len(pairs), 2)
	testing.expect_value(t, pairs[0], [2]string{"UNIFIED_GODOT", "/opt/godot/Godot"})
	testing.expect_value(t, pairs[1], [2]string{"UNIFIED_EOS_SDK", "/sdk"})
	_, err = cli.env_parse("PATH=/bin\n")
	testing.expect(t, err != "", "a key outside UNIFIED_* is an error")
	_, err = cli.env_parse("UNIFIED_GODOT\n")
	testing.expect(t, err != "", "a line without = is an error")
	_, err = cli.env_parse("UNIFIED_godot=x\n")
	testing.expect(t, err != "", "a lowercase key is an error")
}

@(test)
zip_round_trip :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, temp_err := os.make_directory_temp("", "unified-cli-test-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	big := make([]byte, 200_000)
	for &element, i in big {
		element = byte(i * 7 % 251)
	}
	writer: cli.Zip_Writer
	cli.zip_add(&writer, "VERSION", transmute([]byte)string("1.2.3\n"))
	cli.zip_add(&writer, "SDK/Bin/lib.so", big, 0o755)
	path := cli.join(dir, "a.zip")
	testing.expect(t, cli.write_file(path, cli.zip_finish(&writer)))
	reader := cli.zip_open_file(path)
	entries := cli.zip_entries(&reader)
	testing.expect_value(t, len(entries), 2)
	testing.expect_value(t, entries[1].name, "SDK/Bin/lib.so")
	testing.expect_value(t, entries[1].mode & 0o777, 0o755)
	testing.expect_value(t, string(cli.zip_read(&reader, entries[0])), "1.2.3\n")
	got := cli.zip_read(&reader, entries[1])
	testing.expect_value(t, len(got), len(big))
	testing.expect(t, string(got) == string(big))
	// Writing the same files again gives the same bytes (fixed timestamps): the packed SDK's hashes are pinned.
	second_writer: cli.Zip_Writer
	cli.zip_add(&second_writer, "VERSION", transmute([]byte)string("1.2.3\n"))
	cli.zip_add(&second_writer, "SDK/Bin/lib.so", big, 0o755)
	again := cli.zip_finish(&second_writer)
	first, _ := os.read_entire_file(path, context.allocator)
	testing.expect(t, string(again) == string(first))
	// A release zip of one top folder unpacks flattened (the unified-box3d release).
	flat_writer: cli.Zip_Writer
	cli.zip_add(&flat_writer, "pkg-1.0/", nil)
	cli.zip_add(&flat_writer, "pkg-1.0/lib/x/lib.so", big, 0o755)
	cli.zip_add(&flat_writer, "pkg-1.0/README.md", transmute([]byte)string("hi\n"))
	top := cli.join(dir, "top.zip")
	testing.expect(t, cli.write_file(top, cli.zip_finish(&flat_writer)))
	flat_reader := cli.zip_open_file(top)
	flat := cli.join(dir, "flat")
	cli.zip_extract_all(&flat_reader, flat, strip_top = true)
	readme, _ := os.read_entire_file(cli.join(flat, "README.md"), context.allocator)
	testing.expect_value(t, string(readme), "hi\n")
	lib, _ := os.read_entire_file(cli.join(flat, "lib", "x", "lib.so"), context.allocator)
	testing.expect(t, string(lib) == string(big))
	testing.expect(t, !os.exists(cli.join(flat, "pkg-1.0")))
}

// Bytes without repeats but with a skewed spread (7 bits of 8) deflate to a dynamic block with no match. Its
// distance tree must still hold a code: Windows' extractor refuses an empty one (src/cli/deflate/README.md).
@(test)
zip_matchless_block_has_a_distance_code :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	data := make([]byte, 1000)
	seed: u32 = 12345
	for &element in data {
		seed = seed * 1664525 + 1013904223
		element = byte(seed >> 25)
	}
	name :: "a.bin"
	writer: cli.Zip_Writer
	cli.zip_add(&writer, name, data)
	archive := cli.zip_finish(&writer)
	stream := archive[30 + len(name):] // the member's local header, then its deflate stream
	block_type := (stream[0] >> 1) & 3
	distance_codes := int(stream[1] & 0x1F) + 1 // HDIST: bits 8 to 12
	testing.expect_value(t, block_type, 2)
	testing.expect(t, distance_codes >= 2, "a dynamic block's distance tree is empty")
}

@(test)
manifest_notices_changes :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, _ := os.make_directory_temp("", "unified-cli-test-*", context.allocator)
	defer os.remove_all(dir)
	pkg := cli.join(dir, "pkg")
	src := cli.join(pkg, "a.odin")
	testing.expect(t, cli.write_file(src, transmute([]byte)string("package a\n")))
	manifest_path := cli.join(dir, "out", "out.manifest") // apart from the sources, like .out/ (writing it changes its directory)
	cli.write_manifest(manifest_path, "key-1", {src}, "")
	entries, key, ok := cli.read_manifest(manifest_path)
	testing.expect(t, ok)
	testing.expect_value(t, key, "key-1")
	testing.expect(t, cli.entries_current(entries), "nothing changed")
	time.sleep(20 * time.Millisecond) // a new modification time
	testing.expect(t, cli.write_file(src, transmute([]byte)string("package a // edited\n")))
	testing.expect(t, !cli.entries_current(entries), "an edited source is noticed")
	cli.write_manifest(manifest_path, "key-1", {src}, "")
	entries, _, _ = cli.read_manifest(manifest_path)
	time.sleep(20 * time.Millisecond)
	testing.expect(t, cli.write_file(cli.join(pkg, "b.odin"), transmute([]byte)string("package a\n")))
	testing.expect(t, !cli.entries_current(entries), "a new file in a source directory is noticed")
	// a #loaded file is watched alone: a new file beside it is no input (the project's root holds pins.cfg)
	root := cli.join(dir, "root")
	loaded := cli.join(root, "pins.cfg")
	testing.expect(t, cli.write_file(loaded, transmute([]byte)string("[odin]\n")))
	cli.write_manifest(manifest_path, "key-1", {src}, "", {loaded})
	entries, _, _ = cli.read_manifest(manifest_path)
	testing.expect(t, cli.entries_current(entries), "nothing changed")
	time.sleep(20 * time.Millisecond)
	testing.expect(t, cli.write_file(cli.join(root, "scratch.txt"), transmute([]byte)string("x\n")))
	testing.expect(t, cli.entries_current(entries), "a new file beside a loaded file leaves the manifest current")
	testing.expect(t, cli.write_file(loaded, transmute([]byte)string("[odin]\ntag = x\n")))
	testing.expect(t, !cli.entries_current(entries), "an edited loaded file is noticed")
}

@(test)
sha256_known_vector :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	testing.expect_value(
		t,
		cli.sha256_hex(transmute([]byte)string("abc")),
		"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
	)
}

@(test)
small_parsers :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	testing.expect_value(t, len(cli.split_list(" odin, godot ,,")), 2)
	testing.expect(t, cli.valid_game_name("dots_2"))
	testing.expect(t, !cli.valid_game_name("2dots"))
	testing.expect(t, !cli.valid_game_name("Dots"))
	testing.expect(t, !cli.valid_game_name("my-game"))
	testing.expect_value(t, cli.parse_i64("1234 bytes"), 1234)
	testing.expect_value(t, cli.join("a/", "b", "", "c"), "a/b/c")
}

// `drive click`'s node path, back from what Git Bash makes of a leading /; a button's text and a path it never
// touched come back as they are.
@(test)
drive_node_paths_survive_git_bash :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	testing.expect_value(t, cli.node_path_unmangled("C:/Program Files/Git/root/Main/Start"), "/root/Main/Start")
	testing.expect_value(t, cli.node_path_unmangled(`D:\Git\root\Main`), "/root/Main")
	testing.expect_value(t, cli.node_path_unmangled("C:/Program Files/Git/root"), "/root")
	testing.expect_value(t, cli.node_path_unmangled("/root/Main/Start"), "/root/Main/Start")
	testing.expect_value(t, cli.node_path_unmangled("root/Main/Start"), "root/Main/Start")
	testing.expect_value(t, cli.node_path_unmangled("Single player"), "Single player")
	testing.expect_value(t, cli.node_path_unmangled("C:/elsewhere"), "C:/elsewhere")
}

// `drive eval`'s expression keeps its double quotes whichever shell passed it: the arguments when they kept them (a
// POSIX shell, Git Bash), else the raw Windows command line as PowerShell 5.1 or cmd wrote it.
@(test)
drive_eval_keeps_its_quotes :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	EXE :: `"C:\x\.out\cli\uni-1.exe" drive survivor eval `
	// Git Bash and POSIX shells: the arguments are right (the raw line escapes the quotes)
	testing.expect_value(t, cli.eval_expression({`str("a b")`}, EXE + `"str(\"a b\")"`), `str("a b")`)
	testing.expect_value(t, cli.eval_expression({`str("a b")`}, ""), `str("a b")`)
	// PowerShell 5.1: an argument with a space wrapped in quotes, its own quotes as typed
	testing.expect_value(t, cli.eval_expression({"str(a b)"}, EXE + `"str("a b")"`), `str("a b")`)
	testing.expect_value(t, cli.eval_expression({"abc.length()"}, EXE + `"abc".length()`), `"abc".length()`)
	// cmd: as typed, several arguments, the global flags left out
	testing.expect_value(
		t,
		cli.eval_expression({"len(abc)", "+", "1"}, EXE + `len("abc") + 1 --json`),
		`len("abc") + 1`,
	)
	// nothing quoted: the arguments joined
	testing.expect_value(t, cli.eval_expression({"6", "*", "7"}, EXE + "6 * 7"), "6 * 7")
	testing.expect_value(t, cli.eval_expression({"str('a b')"}, EXE + `"str('a b')"`), "str('a b')")
}

// `init`'s default submodule URL: a GitHub SSH origin becomes HTTPS (no keys needed); anything else stays.
@(test)
init_public_url :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	HTTPS :: "https://github.com/FylmTM/godot-unified.git"
	testing.expect_value(t, cli.public_url("git@github.com:FylmTM/godot-unified.git"), HTTPS)
	testing.expect_value(t, cli.public_url("git@github.com:FylmTM/godot-unified"), HTTPS)
	testing.expect_value(t, cli.public_url("ssh://git@github.com/FylmTM/godot-unified.git"), HTTPS)
	testing.expect_value(t, cli.public_url(HTTPS), HTTPS)
	testing.expect_value(t, cli.public_url("git@gitlab.com:someone/unified.git"), "git@gitlab.com:someone/unified.git")
	testing.expect_value(t, cli.public_url("C:/work/unified"), "C:/work/unified")
}

// `init`'s target: a typed path resolved against the working directory, so `../game` from a checkout names the sibling
// (outside the checkout), not `<root>/../game` (which starts with `<root>/`).
@(test)
init_path_resolves_dots :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	ROOT :: "C:/work/unified" when ODIN_OS == .Windows else "/work/unified"
	PARENT :: "C:/work" when ODIN_OS == .Windows else "/work"
	testing.expect_value(t, cli.absolute_path(ROOT, "../mygame"), PARENT + "/mygame")
	testing.expect_value(t, cli.absolute_path(ROOT, "./examples/../../mygame"), PARENT + "/mygame")
	testing.expect_value(t, cli.absolute_path(ROOT, ".out/scratch/"), ROOT + "/.out/scratch")
	testing.expect_value(t, cli.absolute_path(ROOT, "examples//game"), ROOT + "/examples/game")
	testing.expect_value(t, cli.absolute_path(ROOT, PARENT + "/x/../mygame"), PARENT + "/mygame")
	when ODIN_OS == .Windows {
		testing.expect_value(t, cli.absolute_path(ROOT, `..\mygame`), PARENT + "/mygame")
	}
}

// A .gdextension's [dependencies], written by `uni build` from what the extension links: added when missing, replaced
// when stale (with the comment above it), removed when it links nothing, the rest of the file as it was.
@(test)
dependencies_follow_what_the_extension_links :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	BASE :: "[configuration]\n\nentry_symbol = \"g_init\"\n\n[libraries]\n\nwindows.x86_64 = \"res://.out/bin/g.dll\"\n"
	testing.expect_value(t, cli.dependencies_section(false, false), "")
	testing.expect_value(t, cli.with_dependencies(BASE, ""), BASE)
	box3d := cli.dependencies_section(true, false)
	both := cli.dependencies_section(true, true)
	testing.expect(t, strings.contains(box3d, `windows.x86_64 = { "res://.out/bin/box3d.dll": "" }`))
	testing.expect(t, !strings.contains(box3d, "EOSSDK"))
	testing.expect(
		t,
		strings.contains(
			both,
			`macos.release = { "res://.out/bin/libbox3d.dylib": "Contents/Frameworks", "res://.out/bin/libEOSSDK-Mac-Shipping.dylib": "Contents/Frameworks" }`,
		),
	)
	testing.expect(t, strings.contains(both, `linux.x86_64 = { "res://.out/bin/libbox3d.so": "" }`)) // no EOS on Linux
	added := cli.with_dependencies(BASE, box3d)
	testing.expect_value(t, added, strings.concatenate({BASE, "\n", box3d}))
	testing.expect_value(t, cli.with_dependencies(added, box3d), added) // current: unchanged
	replaced := cli.with_dependencies(added, both)
	testing.expect_value(t, replaced, strings.concatenate({BASE, "\n", both}))
	testing.expect_value(t, cli.with_dependencies(replaced, ""), BASE)
	// a section after it stays
	LATER :: "[icons]\n\nGame = \"res://icon.svg\"\n"
	testing.expect_value(
		t,
		cli.with_dependencies(strings.concatenate({added, "\n", LATER}), both),
		strings.concatenate({BASE, "\n", both, "\n", LATER}),
	)
}

// The test root's game imports (tests/games.gen.odin, written by uni): every in-repo game's tests, sorted, so a new
// game (init --in-repo) edits no shared file.
@(test)
game_test_imports_are_generated :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	text := cli.game_test_imports({"survivor", "drift", "minimal"})
	testing.expect(t, strings.contains(text, "package tests\n"))
	testing.expect(
		t,
		strings.has_suffix(
			text,
			"\n@(require) import drift_tests \"../examples/drift/simulation/tests\"\n" +
			"@(require) import minimal_tests \"../examples/minimal/simulation/tests\"\n" +
			"@(require) import survivor_tests \"../examples/survivor/simulation/tests\"\n",
		),
	)
	testing.expect(t, strings.has_suffix(cli.game_test_imports({}), "package tests\n"))
}

// The test runner's output (-define:ODIN_TEST_LOG_STATE_CHANGES=true) as the test watchdog reads it.
@(test)
test_watch_follows_the_runner :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	watch: cli.Test_Watch
	lines := []string {
		"[INFO ] --- [2026-11-14 10:44:53] Test #0 test_b3.crashes changed state to Running.\n",
		"[INFO ] --- [2026-11-14 10:44:53] Test #1 test_b3.waits changed state to Running.\r\n",
		"[INFO ] --- [2026-11-14 10:44:53] Test #2 test_sim.quick changed state to Running.\n",
		"[INFO ] --- [2026-11-14 10:44:53] Test #2 test_sim.quick changed state to Successful.\n",
		"[FATAL] --- [2026-11-14 10:44:53] Caught signal to stop test #0 test_b3.crashes for: Segmentation_Fault.\n",
		"[INFO ] --- [2026-11-14 10:44:53] [x.odin:1:p()] a test's own line: Test #9 a.b changed state to Running.\n",
	}
	echoed := 0
	for line in lines {
		if !cli.test_watch_line(&watch, line) {
			echoed += 1
		}
	}
	testing.expect_value(t, echoed, 2) // the crash and the test's own line
	testing.expect_value(t, len(watch.crashed), 1)
	testing.expect_value(t, watch.crashed[0], "test_b3.crashes")
	testing.expect_value(t, len(watch.running), 1)
	testing.expect_value(t, watch.running[0], "test_b3.waits")
	cli.test_watch_line(&watch, "[INFO ] --- [2026-11-14 10:44:53] Test #1 test_b3.waits changed state to Failed.\n")
	testing.expect_value(t, len(watch.failed), 1)
}

// A failing run's output keeps a failed test's memory report to its first line and a count; a passing test's stays
// whole.
@(test)
test_output_cuts_the_leaks_of_failed_tests :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	output :=
		"[WARN ] --- [2026-11-19 07:00:00] [runner.odin:653:run()] <  32B/  64B> <  64B> (  1/  3) :: test_x.fails\n" +
		"        +++ leak         16B @ 0x1 [a.odin:1:f()]\n" +
		"        +++ leak         16B @ 0x2 [a.odin:2:f()]\n" +
		"[WARN ] --- [2026-11-19 07:00:00] [runner.odin:653:run()] <  16B/  64B> <  64B> (  1/  3) :: test_x.leaks\n" +
		"        +++ leak         16B @ 0x3 [a.odin:3:f()]\n" +
		" - test_x.fails  the reason\n"
	trimmed := cli.test_output_without_leaks(output, {"test_x.fails"}, "out.log")
	testing.expect(t, !strings.contains(trimmed, "0x1") && !strings.contains(trimmed, "0x2"), trimmed)
	testing.expect(t, strings.contains(trimmed, "(2 leak lines of a failed test left out: out.log)"), trimmed)
	testing.expect(t, strings.contains(trimmed, "0x3"), "a passing test's leak stays")
	testing.expect(t, strings.contains(trimmed, "the reason"), trimmed)
}

@(test)
config_readers_take_crlf :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	config := cli.config_parse("[odin]\r\ntag = \"dev-2026-11a\"\r\n")
	value, _ := cli.config_get(config, "odin", "tag")
	testing.expect_value(t, value, "dev-2026-11a")
	pairs, err := cli.env_parse("UNIFIED_GODOT=/opt/godot\r\n")
	testing.expect_value(t, err, "")
	testing.expect_value(t, pairs[0], [2]string{"UNIFIED_GODOT", "/opt/godot"})
}

// The import stays current through a script body's edit, and goes stale when a class name, an asset or its import
// settings (.import) change, or when the class cache is gone.
@(test)
import_current_follows_class_names_assets_and_the_cache :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, temp_err := os.make_directory_temp("", "unified-cli-import-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	write :: proc(dir, name, text: string) {
		cli.write_text(cli.join(dir, name), text)
	}
	write(dir, "project.godot", "[application]\n")
	write(dir, "game/main.gd", "class_name Main\nextends Node\n")
	testing.expect(t, !cli.import_current(dir), "a fresh checkout has no import")
	write(dir, ".godot/global_script_class_cache.cfg", "list=[]\n")
	cli.import_mark_current(dir)
	testing.expect(t, cli.import_current(dir), "just imported")
	write(dir, "game/main.gd", "class_name Main\nextends Node\n\nfunc _ready() -> void:\n\tpass\n")
	testing.expect(t, cli.import_current(dir), "a script body changed: no import needed")
	write(dir, "unified/tools_godot/validate.gd", "class_name UnifiedValidate\nextends SceneTree\n")
	testing.expect(t, !cli.import_current(dir), "the mirrored tool scripts gained a class")
	cli.import_mark_current(dir)
	testing.expect(t, cli.import_current(dir))
	write(dir, "art/rock.png", "png")
	testing.expect(t, !cli.import_current(dir), "a new asset")
	cli.import_mark_current(dir)
	write(dir, "art/rock.png.import", "[params]\n")
	testing.expect(t, !cli.import_current(dir), "an asset's import settings appeared")
	cli.import_mark_current(dir)
	later := time.time_add(time.now(), time.Second)
	testing.expect(t, os.change_times(cli.join(dir, "art/rock.png.import"), later, later) == nil)
	testing.expect(t, !cli.import_current(dir), "an asset's import settings changed")
	cli.import_mark_current(dir)
	os.remove(cli.join(dir, ".godot", "global_script_class_cache.cfg"))
	testing.expect(t, !cli.import_current(dir), "the class cache is gone")
}

// The godot suite never runs a step that writes a project's import cache beside another step on it: the headless
// editor replaces the class cache as it starts, and a tool script starting then can't find the game's classes.
@(test)
godot_plan_runs_import_cache_writers_alone :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	join :: proc(steps: []string) -> string {return strings.join(steps, ",")}
	for cores in ([]int{4, 28}) {
		for only in ([][]string{nil, {"editor"}, {"editor", "walk"}, {"walk"}, {"session", "walk"}, {"import"}}) {
			plan := cli.godot_plan(only, cores)
			testing.expectf(t, len(plan.alone) > 0 && plan.alone[0] == "import", "%v: the import first", only)
			for step in cli.GODOT_STEPS_ALONE {
				in_lane := slice.contains(plan.apart, step) || slice.contains(plan.rest, step)
				testing.expectf(t, !in_lane, "%v on %d cores: %s runs beside other steps", only, cores, step)
			}
			if len(plan.apart) > 0 {
				testing.expectf(t, len(plan.rest) > 0, "%v on %d cores: a lane apart beside nothing", only, cores)
			}
		}
	}
	all := cli.godot_plan(nil, 28)
	testing.expect_value(t, join(all.alone), "import,editor")
	testing.expect_value(t, join(all.apart), "walk")
	testing.expect_value(t, join(all.rest), "session,bake,validate,drive,render")
	few := cli.godot_plan(nil, 4)
	testing.expect_value(t, len(few.apart), 0)
	testing.expect_value(t, join(few.rest), "session,bake,validate,walk,drive,render")
	testing.expect_value(t, join(cli.godot_plan({"walk"}, 28).rest), "walk")
	testing.expect_value(t, len(cli.godot_plan({"editor"}, 28).rest), 0)
}

// sources_import reads import lines only: a commented-out import doesn't count, an attributed one does.
@(test)
sources_import_reads_import_lines :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, temp_err := os.make_directory_temp("", "unified-cli-sources-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	cli.write_text(cli.join(dir, "a.odin"), "package a\n\n// import \"unified:physics\"\nx := \"unified:physics\"\n")
	testing.expect(t, !cli.scan_imports(dir, {`"unified:physics"`}), "a comment or a string is not an import")
	cli.write_text(cli.join(dir, "sub/b.odin"), "package b\n\n@(require) import \"unified:physics\"\n")
	testing.expect(t, cli.scan_imports(dir, {`"unified:physics"`}), "an attributed import counts")
	testing.expect(t, !cli.scan_imports(dir, {`"unified:eos"`}))
}

// The level scenes uni bake exports: every scene in game/levels/, and any other one with its .level beside it, never
// one under a hidden or .gdignore'd directory or addons/ (src/level/README.md, Baking).
@(test)
level_scenes_are_found_wherever_a_game_keeps_them :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, temp_err := os.make_directory_temp("", "unified-cli-test-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	files := []string {
		"game/levels/arena.tscn", // the default place: baked even before its first .level
		"game/levels/props/crate.tscn", // a scene below it, no .level: not a level
		"maps/yard.tscn",
		"maps/yard.level", // a level kept elsewhere
		"maps/menu.tscn", // no .level beside it: not a level
		"addons/tool/demo.tscn",
		"addons/tool/demo.level",
		".hidden/x.tscn",
		".hidden/x.level",
		"vendor/.gdignore",
		"vendor/v.tscn",
		"vendor/v.level",
	}
	for file in files {
		path := cli.join(dir, file)
		os.make_directory_all(cli.join(dir, file[:strings.last_index(file, "/")]))
		testing.expect(t, cli.write_file(path, transmute([]byte)string("x")), path)
	}
	testing.expect_value(
		t,
		strings.join(cli.level_scenes(dir), " "),
		"res://game/levels/arena.tscn res://maps/yard.tscn",
	)
}

// A game's name is the library its .gdextension loads from res://.out/bin/, whatever its folder is called (a worktree,
// a clone into another folder); the folder's name only when no .gdextension names one.
@(test)
a_game_is_named_by_its_gdextension :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, temp_err := os.make_directory_temp("", "unified-cli-test-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	testing.expect_value(t, cli.game_name(dir), os.base(dir)) // nothing names it
	os.make_directory_all(cli.join(dir, "addons", "steam"))
	extension := `[configuration]
entry_symbol = "steam_init"
[libraries]
windows.x86_64 = "res://addons/steam/steam.dll"
`
	testing.expect(
		t,
		cli.write_file(cli.join(dir, "addons", "steam", "steam.gdextension"), transmute([]byte)extension),
	)
	testing.expect_value(t, cli.game_name(dir), os.base(dir)) // another extension's library is not the game's
	os.make_directory_all(cli.join(dir, "game"))
	extension = `; the game's
[configuration]
entry_symbol = "game_init"
[libraries]
macos.debug = "res://.out/bin/libmygame.dylib"
windows.x86_64 = "res://.out/bin/mygame.dll"
linux.x86_64 = "res://.out/bin/libmygame.so"
`
	testing.expect(t, cli.write_file(cli.join(dir, "game", "mygame.gdextension"), transmute([]byte)extension))
	testing.expect_value(t, cli.game_name(dir), "mygame")
	os.remove(cli.join(dir, "game", "mygame.gdextension"))
	os.make_directory_all(cli.join(dir, "bin"))
	extension = `[libraries]
linux.x86_64 = "res://.out/bin/libelsewhere.so"
`
	testing.expect(t, cli.write_file(cli.join(dir, "bin", "game.gdextension"), transmute([]byte)extension))
	testing.expect_value(t, cli.game_name(dir), "elsewhere") // kept anywhere Godot sees
}

// What fails a Godot run: a game script's warning (its backtrace names res://game/), a leak at exit and an error line;
// the engine's own warnings pass.
@(test)
godot_problems_name_game_warnings_and_leaks :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	out :=
		"WARNING: marker view: no level marker 4\r\n" +
		"     at: push_warning (core/variant/variant_utility.cpp:1118)\r\n" +
		"     GDScript backtrace (most recent call first):\r\n" +
		"         [0] _ready (res://game/views/marker_view.gd:31)\r\n" +
		"WARNING: an engine warning\r\n" +
		"     at: some_engine_function (scene/main/node.cpp:10)\r\n" +
		"WARNING: 2 ObjectDB instances were leaked at exit (run with --verbose for details).\r\n" +
		"ERROR: something broke\r\n"
	problems := cli.godot_problems(out)
	testing.expect_value(t, len(problems), 3)
	if len(problems) == 3 {
		testing.expect(t, strings.has_prefix(problems[0], "game warning: WARNING: marker view"), problems[0])
		testing.expect(t, strings.has_prefix(problems[1], "leak at exit:"), problems[1])
		testing.expect(t, strings.has_prefix(problems[2], "error line: ERROR: something broke"), problems[2])
	}
	testing.expect_value(t, len(cli.godot_problems("WARNING: an engine warning\n     at: f (a.cpp:1)\n")), 0)
	// an extension that did not install: only why, not the script errors that follow from it
	not_installed := cli.godot_problems(
		"ERROR: unified: the game toy is not installed: data type Data_Hud: Data_Hud.score: int is platform-sized (use a sized integer: i32, u64, ...)\n" +
		"   at: register_classes (views.odin:172)\n" +
		"SCRIPT ERROR: Parse Error: Identifier \"EnumPhase\" not declared in the current scope.\n",
	)
	testing.expect_value(t, len(not_installed), 1)
	testing.expect(t, cli.not_installed(not_installed), "not installed")
	if len(not_installed) == 1 {
		testing.expect_value(
			t,
			not_installed[0],
			"the extension is not installed: data type Data_Hud: Data_Hud.score: int is platform-sized (use a sized integer: i32, u64, ...)",
		)
	}
}

// A parse error in a tool script under the debugger crashes Godot (signal 11): the run's problems name the script
// error first, as file:line and message, and its output shown leaves the C++ backtrace out. A script error without
// the debugger names its `at:` place; one seen both ways is listed once.
@(test)
script_errors_name_the_cause_of_a_crash :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	crash :=
		"unified: extension initialized (game)\r\n" +
		"Debugger Break, Reason: 'Parser Error: Expected expression for variable initial value after \"=\".'\r\n" +
		"*Frame 0 - res://game/tools/broken.gd:5 in function ''\r\n" +
		"Enter \"help\" for assistance.\r\n" +
		"debug> \r\n" +
		"================================================================\r\n" +
		"CrashHandlerException: Program crashed with signal 11\r\n" +
		"Dumping the backtrace.\r\n" +
		"[1] 7ff67e564d61 (main+40d4d61) - no debug info in PE/COFF executable\r\n" +
		"-- END OF C++ BACKTRACE --\r\n" +
		"================================================================\r\n"
	want := "res://game/tools/broken.gd:5: Parser Error: Expected expression for variable initial value after \"=\"."
	errors := cli.script_errors(crash)
	testing.expect(t, len(errors) == 1 && errors[0] == want, fmt.tprint(errors))
	problems := cli.godot_problems(crash)
	testing.expect(t, len(problems) > 0 && problems[0] == fmt.tprintf("script error: %s", want), fmt.tprint(problems))
	shown := cli.tool_output_shown(crash)
	testing.expect(t, !strings.contains(shown, "main+40d4d61") && !strings.contains(shown, "====="), shown)
	testing.expect(t, strings.contains(shown, "*Frame 0 - res://game/tools/broken.gd:5"), shown)
	// a crash with no debugger break before it (a window or coop run): its backtrace stays, the only clue
	other_crash := "SCRIPT ERROR: x\n   at: f (res://a.gd:1)\nCrashHandlerException: Program crashed with signal 11\n[1] main+40\n"
	testing.expect_value(t, cli.tool_output_shown(other_crash), other_crash)
	plain := cli.script_errors(
		"SCRIPT ERROR: Parse Error: Identifier \"Foo\" not declared in the current scope.\n" +
		"          at: GDScript::reload (res://game/main.gd:12)\n" +
		"SCRIPT ERROR: Parse Error: Identifier \"Foo\" not declared in the current scope.\n" +
		"          at: GDScript::reload (res://game/main.gd:12)\n",
	)
	testing.expect(
		t,
		len(plain) == 1 &&
		plain[0] == "res://game/main.gd:12: Parse Error: Identifier \"Foo\" not declared in the current scope.",
		fmt.tprint(plain),
	)
}

// uni doc's reading of `odin doc` text: sections, declarations and docs (a formatter directive is no doc), a proc
// group with its procs, names and parts of names, and the brief form.
@(test)
doc_reads_selects_and_briefs :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	text :=
		"package toy\n\ttoy.odin\n\t\tThe toy.\n\n\tprocedures\n" +
		"\t\tgo_fast :: proc(x: int)  // src/toy/toy.odin:3\n\t\t\todinfmt: disable\n" +
		"\t\tgo_slow :: proc()  // src/toy/toy.odin:9\n\t\t\tGoes slowly. Then stops.\n\n" +
		"\tproc_group\n\t\tgo :: proc{go_fast, go_slow}\n\t\t\tGoes.\n\n" +
		"\ttypes\n\t\tThing :: struct {a: int}\n\t\t\tA thing.\n\n\tfullpath:\n\t\t/src/toy\n\tfiles:\n\t\ttoy.odin\n"
	doc := cli.doc_parse(text)
	testing.expect_value(t, doc.package_line, "package toy")
	testing.expect_value(t, len(doc.entries), 4)
	if len(doc.entries) != 4 do return
	testing.expect_value(t, doc.entries[0].name, "go_fast")
	testing.expect_value(t, len(doc.entries[0].doc), 0) // the directive left out
	testing.expect_value(t, doc.entries[3].section, "types")
	chosen, missing := cli.doc_select(doc, {"go", "THI", "nothing"})
	testing.expect_value(t, len(chosen), 4) // the group with its two procs, and Thing by part of its name
	testing.expect_value(t, len(missing), 1)
	brief := cli.doc_brief(doc, "toy")
	testing.expect(t, !strings.contains(brief, "go_fast"), "a group's procs fold into it")
	testing.expect(t, strings.contains(brief, "go     Goes."), brief)
	testing.expect(t, strings.contains(brief, "Thing  A thing."), brief)
	testing.expect_value(t, cli.doc_first_sentence({"Goes slowly. Then", "stops."}), "Goes slowly.")
}

// A struct's source for uni doc: through its closing brace (braces in strings, tags and comments don't count), and
// only when its body has a comment.
@(test)
doc_source_block_takes_commented_bodies :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	commented := []string {
		"Opts :: struct {",
		"\t// the name {not a brace}",
		"\tname: string `usage:\"a }\"`,",
		"}",
		"after",
	}
	testing.expect_value(t, len(cli.doc_source_block(commented)), 4)
	testing.expect_value(t, len(cli.doc_source_block([]string{"Plain :: struct {", "\ta: int,", "}"})), 0)
}

// The .level uni bake writes before a level's first bake (cli.level_placeholders) reads as an empty level with the
// current format: the extension that embeds it builds and runs until the bake replaces it.
@(test)
the_placeholder_level_is_a_valid_empty_one :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	bytes := cli.empty_level()
	loaded, ok := level.load(bytes)
	testing.expectf(
		t,
		ok,
		"level.load refuses it (format version %d, level.VERSION %d)",
		cli.LEVEL_FORMAT_VERSION,
		level.VERSION,
	)
	testing.expect(t, len(loaded.bodies) == 0 && len(loaded.markers) == 0, "empty")
	testing.expect_value(t, level.scene_of(bytes), "")
}

// `uni tool <script>`: a name ending in .gd is a script file by path, anywhere (an agent's throwaway script), absolute
// or relative to the working directory, handed to Godot absolute with forward slashes; no such file: none.
@(test)
tool_script_takes_a_file_by_path :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	cwd, cwd_err := os.get_working_directory(context.allocator)
	testing.expect(t, cwd_err == nil)
	// under the working directory, for relative paths, but in its .out/: a test never writes into the source tree
	// (a new entry in the project's root would make every build that #loads pins.cfg look stale)
	out := cli.join(cwd, ".out", "tmp")
	os.make_directory_all(out)
	dir, temp_err := os.make_directory_temp(out, "unified-cli-test-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	game := cli.Game {
		name = "game",
		dir  = cli.join(dir, "game"),
	}
	path := cli.join(dir, "throwaway.gd")
	testing.expect(t, cli.write_file(path, transmute([]byte)string("extends UnifiedTool\n")), path)
	script := cli.tool_script(game, path)
	testing.expect(t, strings.has_suffix(script, "/throwaway.gd") && !strings.contains(script, "\\"), script)
	testing.expect(t, os.is_absolute_path(script), script)
	testing.expect_value(t, cli.tool_script(game, cli.aprintf(".out/tmp/%s/throwaway.gd", os.base(dir))), script)
	testing.expect_value(t, cli.tool_script(game, cli.join(dir, "gone.gd")), "")
}

// `uni tool` refuses a script Godot wouldn't run as its main loop (it would run the main scene, never ending): one
// runs when it extends SceneTree or MainLoop through the project's classes, unified's tools and res:// scripts.
@(test)
tool_script_runs_only_a_main_loop :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator // the CLI never frees: it is short-lived
	dir, temp_err := os.make_directory_temp("", "unified-cli-test-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(dir)
	game, library := cli.join(dir, "game"), cli.join(dir, "library")
	files := [][2]string {
		{"library/tool.gd", "class_name UnifiedTool\nextends SceneTree\n"},
		{"library/export.gd", "extends SceneTree # a comment\n"},
		{"game/game/tools/menu_tool.gd", "class_name MenuTool extends UnifiedTool\n"},
		{"game/game/tools/walk.gd", "@tool\n## A walk.\nextends MenuTool\n\nfunc _run() -> void:\n\tpass\n"},
		{"game/game/tools/tour.gd", "extends \"res://game/tools/walk.gd\"\n"},
		{"game/game/tools/check.gd", "extends 'res://unified/tools_godot/export.gd'\n"},
		{"game/game/ui/score.gd", "extends Control\n"},
		{"game/game/ui/bare.gd", "func f() -> void:\n\tpass\n"},
	}
	for file in files {
		path := cli.join(dir, file[0])
		os.make_directory_all(cli.join(dir, file[0][:strings.last_index(file[0], "/")]))
		testing.expect(t, cli.write_file(path, transmute([]byte)file[1]), path)
	}
	for runs in ([]string{"walk", "tour", "check"}) {
		ok, _ := cli.tool_script_runs(cli.join(game, "game", "tools", cli.aprintf("%s.gd", runs)), game, library)
		testing.expect(t, ok, runs)
	}
	ok, extends := cli.tool_script_runs(cli.join(game, "game", "ui", "score.gd"), game, library)
	testing.expect(t, !ok && extends == "Control", extends)
	ok, extends = cli.tool_script_runs(cli.join(game, "game", "ui", "bare.gd"), game, library)
	testing.expect(t, !ok && extends == "", extends)
}

// `test`, `test --long`, `test --bless` and both together compile the optimised root with different defines: each has
// its own binary, so switching between them recompiles nothing.
@(test)
long_and_bless_tests_have_their_own_binaries :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	stems := []string {
		cli.test_binary_stem("unified", false, false),
		cli.test_binary_stem("unified", true, false),
		cli.test_binary_stem("unified", false, true),
		cli.test_binary_stem("unified", true, true),
	}
	for stem, i in stems {
		for other in stems[i + 1:] do testing.expect(t, stem != other, stem)
	}
	testing.expect(t, strings.has_prefix(stems[0], "unified_tests"), stems[0])
}

// What `release` stamps it swaps for the run (swap_text): the first original is kept (two stamps of one file put
// back the bytes before both), restore_texts puts it back byte for byte and again does nothing, a failing command's
// unwind does the same, and a run killed before either leaves a backup the next run's restore_backups puts back.
@(test)
release_stamps_never_outlive_the_run :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	dir, _ := os.make_directory_temp("", "unified-cli-test-*", context.allocator)
	defer os.remove_all(dir)
	root := cli.state.project.root
	cli.state.project.root = dir
	defer cli.state.project.root = root
	path := cli.join(dir, "game", "project.godot")
	original := "config/version=\"dev\"\r\n" // CRLF and all: put back byte for byte
	testing.expect(t, cli.write_file(path, transmute([]byte)original))
	backups := cli.join(dir, ".out", "release", "restore")
	read :: proc(path: string) -> string {
		data, _ := os.read_entire_file(path, context.temp_allocator)
		return string(data)
	}
	cli.swap_text(path, "config/version=\"1.0\"\n", backups)
	cli.swap_text(path, "config/version=\"2.0\"\n", backups)
	testing.expect_value(t, read(path), "config/version=\"2.0\"\n")
	testing.expect_value(t, read(cli.join(backups, "game", "project.godot")), original)
	cli.restore_texts()
	testing.expect_value(t, read(path), original)
	testing.expect(t, !os.exists(backups), "the backups go")
	cli.restore_texts()
	testing.expect_value(t, read(path), original)
	cli.swap_text(path, "stamped\n", backups)
	cli.unwind() // what fatal does
	testing.expect_value(t, read(path), original)
	// killed: the stamp stays, its backup too
	testing.expect(t, cli.write_file(cli.join(backups, "game", "project.godot"), transmute([]byte)original))
	testing.expect(t, cli.write_file(path, transmute([]byte)string("stamped by a killed run\n")))
	restored := cli.restore_backups(backups)
	testing.expect_value(t, len(restored), 1)
	testing.expect_value(t, read(path), original)
	testing.expect(t, !os.exists(backups), "nothing left to restore")
	testing.expect_value(t, len(cli.restore_backups(backups)), 0)
}

// The pure parts of `release`: which versions it takes, what the zip and the platforms' numeric fields show, the
// stamp of a ConfigFile key, and the lines of Godot's output that fail a step.
@(test)
release_versions_keys_and_errors :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	for good in ([]string{"0.1.2", "0.2.0-rc.1", "dev-1a2b3c4", "1.0+build.5"}) do testing.expect(t, cli.valid_version(good), good)
	for bad in ([]string{"", "-1", "1 0", "v1/2", "é1"}) do testing.expect(t, !cli.valid_version(bad), bad)
	testing.expect_value(t, cli.release_label("0.1.2"), "v0.1.2")
	testing.expect_value(t, cli.release_label("dev-1a2b3c4"), "dev-1a2b3c4")
	testing.expect_value(t, cli.platform_version("0.2.0-rc.1"), "0.2.0")
	testing.expect_value(t, cli.platform_version("1.2.3.4"), "1.2.3.4")
	testing.expect_value(t, cli.platform_version("dev-1a2b3c4"), "0.0.0")
	testing.expect_value(t, cli.platform_version("1.2.3.4.5"), "0.0.0")
	presets :=
		"[preset.1]\nname=\"Windows Desktop\"\n[preset.1.options]\napplication/file_version=\"0.0.0\"\n" +
		"application/product_version = \"0.0.0\"\n[preset.2.options]\napplication/file_version=\"0.0.0\"\n"
	stamped := cli.set_keys(
		presets,
		"preset.1.options",
		{"application/file_version", "application/product_version"},
		"1.2.0",
		"export_presets.cfg",
	)
	testing.expect(t, strings.contains(stamped, "[preset.1.options]\napplication/file_version=\"1.2.0\"\n"), stamped)
	testing.expect(t, strings.contains(stamped, "application/product_version=\"1.2.0\""), stamped)
	testing.expect(t, strings.has_suffix(stamped, "[preset.2.options]\napplication/file_version=\"0.0.0\"\n"), stamped)
	errors := cli.release_errors(
		"Godot Engine v4.7.2\n  ERROR: something\nUSER SCRIPT ERROR: Parse Error: x\nCan't open dynamic library: a.dll\nok\n",
	)
	testing.expect_value(t, len(errors), 3)
}

// What release_imports_before_it_counts_errors saw release_imports call, in order.
@(private = "file")
release_calls: [dynamic]string

// A release makes the import cache (ensure_imported) before the import and the export that count Godot's error lines:
// a fresh checkout's first import prints them for a theme whose textures are not imported yet.
@(test)
release_imports_before_it_counts_errors :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	release_calls = make([dynamic]string, context.temp_allocator)
	target := cli.release_imports(
		{name = "g", dir = "games/g"},
		{editor = "godot", version = "1.2.0"},
		proc(dir: string) -> []string {
			append(&release_calls, cli.aprintf("ensure_imported %s", dir))
			return nil
		},
		proc(game: cli.Game, export: cli.Release_Export) -> string {
			append(&release_calls, cli.aprintf("import and export %s %s", game.name, export.version))
			return "out/g"
		},
	)
	testing.expect_value(t, target, "out/g")
	testing.expect_value(t, strings.join(release_calls[:], ", "), "ensure_imported games/g, import and export g 1.2.0")
}

// --json and --verbose are uni's only before a `--`: after it they belong to the game, the script or the mode.
@(test)
global_flags_stop_at_double_dash :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	argv, as_json, verbose := cli.split_global_flags({"run", "g", "--json", "--", "--verbose", "--json"})
	testing.expect(t, as_json && !verbose, "--json before --, --verbose after it")
	testing.expect_value(t, strings.join(argv, " "), "run g -- --verbose --json")
	argv, as_json, verbose = cli.split_global_flags({"--verbose", "test"})
	testing.expect(t, !as_json && verbose)
	testing.expect_value(t, strings.join(argv, " "), "test")
}

// An `overflow` that takes only what follows -- (`uni run`, `uni coop`): the positionals core:flags put there from
// before the -- are strays (`uni run survivor mute`: a forgotten --).
@(test)
stray_positionals_come_before_double_dash :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	stray := cli.stray_positionals({"survivor", "mute", "--", "--lag", "80"}, {"mute", "--lag", "80"})
	testing.expect_value(t, strings.join(stray, " "), "mute")
	testing.expect_value(t, len(cli.stray_positionals({"survivor", "--", "--lag"}, {"--lag"})), 0)
	testing.expect_value(t, strings.join(cli.stray_positionals({"survivor", "lan"}, {"lan"}), " "), "lan")
	testing.expect_value(t, len(cli.stray_positionals({"survivor", "--mute"}, nil)), 0)
}

// A project with no view scenes passes no view index define (Odin rejects `-define:UNIFIED_VIEW_INDEX=`, and
// src/godot's default is the empty index); one with a view scene passes its index.
@(test)
view_index_define_only_with_view_scenes :: proc(t: ^testing.T) {
	context.allocator = context.temp_allocator
	root, temp_err := os.make_directory_temp("", "unified-view-index-test-*", context.allocator)
	testing.expect(t, temp_err == nil)
	defer os.remove_all(root)
	cli.write_text(
		cli.join(root, "game", "main.tscn"),
		"[gd_scene format=3]\n\n[node name=\"Main\" type=\"Node3D\"]\n",
	)
	testing.expect_value(t, len(cli.view_index_defines(root)), 0)
	cli.write_text(
		cli.join(root, "game", "views", "crate.tscn"),
		"[gd_scene format=3]\n\n[node name=\"Crate\" type=\"Node3D\"]\n\n[node name=\"View\" type=\"UnifiedView\" parent=\".\"]\nkind = \"crate\"\n",
	)
	defines := cli.view_index_defines(root)
	testing.expect_value(t, len(defines), 1)
	if len(defines) == 1 {
		testing.expect_value(t, defines[0], "-define:UNIFIED_VIEW_INDEX=crate=res://game/views/crate.tscn")
	}
}
