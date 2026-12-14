// The Extra's mismatch report (sim.Extra.diff, physics' slot_diff): a re-simulation that moves a body differently while
// the block agrees is named in the sync-test's report by body, by the block's ref to it, by field and by both values.
package test_physics

import "core:strings"
import "core:testing"

import "unified:headless"
import "unified:physics"
import "unified:sim"

Nudge_State :: struct {
	crates:  [2]physics.Body_Ref,
	players: sim.Players(u32, sim.No_Profile, Rig_Input, 1),
}

Nudge_World :: struct {
	phys: ^physics.World,
}

Nudge_Game :: sim.Game(
	Nudge_State,
	Rig_Input,
	Nudge_World,
	Library_Events,
	sim.No_Commands,
	sim.No_Setup,
	sim.No_Profile,
	1,
)

// Two crates falling in the air (no ground: nothing but gravity moves them). Tick code that pushes the second one
// only while draws are kept: the sync-test's re-simulations keep every draw group, its forward ticks none, so the
// re-simulated world differs from the forward run's while the block (two refs) agrees.
NUDGE := Nudge_Game {
	name = "nudge",
	version = "1",
	tick_hz = HZ,
	world_create = proc(_: u64, _: []sim.Level_File, _: sim.No_Setup) -> ^Nudge_World {
		nudge_world := new(Nudge_World)
		nudge_world.phys = new_world()
		return nudge_world
	},
	world_destroy = proc(nudge_world: ^Nudge_World) {
		physics.destroy(nudge_world.phys)
		free(nudge_world)
	},
	extra = proc(nudge_world: ^Nudge_World) -> sim.Extra {return physics.extra(nudge_world.phys, Nudge_State)},
	init = proc(t: ^sim.Tick(Nudge_Game)) {
		for &crate, i in t.state.crates {
			crate, _ = box(t.world.phys, {f32(i) * 2, 10, 0}, {0.5, 0.5, 0.5}, .Dynamic, tag = 0x20 + u64(i))
		}
	},
	tick = proc(t: ^sim.Tick(Nudge_Game)) {
		if sim.drawing(t) do physics.body_set_linear_velocity(t.world.phys, t.state.crates[1], {1, 0, 0})
		physics.step(t.world.phys)
	},
}

@(test)
the_sync_test_names_the_body_that_differs :: proc(t: ^testing.T) {
	result := headless.run_synctest(&NUDGE, 16, 8, 1, 1)
	testing.expect(t, result.mismatches > 0, "the nudge is a mismatch")
	testing.expect_value(t, result.first_tick, 1)
	report := result.first_diff
	testing.expectf(t, strings.has_prefix(report, "the State agrees; the Extra: body "), "%s", report)
	testing.expectf(
		t,
		strings.contains(report, "(crates[1], tag 0x21)"),
		"names the block's ref and the tag: %s",
		report,
	)
	testing.expectf(
		t,
		strings.contains(report, "linear_velocity.x 0 vs 1"),
		"the field, forward vs re-simulated: %s",
		report,
	)
	testing.expectf(t, !strings.contains(report, "crates[0]"), "the first crate agrees: %s", report)
}

// The diff hook puts the live world back as it found it: the sync-test with it and without it (an Extra with no
// diff, which reports only that the Extra differs) finds the same mismatches and ends on the same checksum.
@(test)
the_diff_leaves_the_world_as_found :: proc(t: ^testing.T) {
	without := NUDGE
	without.extra = proc(nudge_world: ^Nudge_World) -> sim.Extra {
		extra := physics.extra(nudge_world.phys, Nudge_State)
		extra.diff = nil
		return extra
	}
	with_diff := headless.run_synctest(&NUDGE, 16, 8, 1, 1)
	plain := headless.run_synctest(&without, 16, 8, 1, 1)
	testing.expect_value(t, plain.first_diff, "the State agrees: the Extra differs")
	testing.expect(t, with_diff.first_diff != plain.first_diff, "the hook reports more")
	testing.expect_value(t, with_diff.mismatches, plain.mismatches)
	testing.expect_value(t, with_diff.resimulated, plain.resimulated)
	testing.expect_value(t, with_diff.final_checksum, plain.final_checksum)
}
