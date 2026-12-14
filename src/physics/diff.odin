// What a mismatch changed in the physics world (sim.Extra.diff, the sync-test's report): the body table and every live
// body's pose, velocities and sleep state, read live and from a ring slot's save, compared bit for bit and named by
// body, by the block's ref to it, by field and by both values.
package physics

import "base:runtime"
import "core:fmt"

import box3d "box3d:bindings"
import "unified:dmath"
import "unified:sim"

// What the diff compares of a live body: what a step moves, and whether it sleeps.
@(private)
Body_Sample :: struct {
	position: [3]f32,
	rotation: [4]f32,
	linear:   [3]f32,
	angular:  [3]f32,
	awake:    bool,
	type:     box3d.BodyType,
	shapes:   i32,
	joints:   i32,
}

// What the diff compares of the whole world: what it holds (Box3D's counters; the rest of them are per-step
// statistics).
@(private)
World_Sample :: struct {
	bodies, shapes, contacts, joints, islands: i32,
}

@(private)
world_sample :: proc(world: ^World) -> World_Sample {
	counters := box3d.World_GetCounters(world.id)
	return {
		counters.bodyCount,
		counters.shapeCount,
		counters.contactCount,
		counters.jointCount,
		counters.islandCount,
	}
}

// Differences listed by slot_diff; the rest are counted.
@(private)
SLOT_DIFF_MAX :: 8

// What the live world differs in from ring slot `slot`'s save ("" when the world's counts, the body table and every
// body's type, shape and joint counts, pose, velocities and sleep agree, and so does Box3D's whole hash;
// temp-allocated): "body 7 (crates[3].body, tag 0x2a): position.y 1.25 vs 1.2500001", the slot's value first, as
// the sync-test lists the forward run's first. The slot is put in the world for the time it takes and the live state
// put back after (as `image` does), so a sync-test's re-simulation continues from the state it had. When everything
// sampled agrees but the whole-world hash doesn't, says so, with the first byte the two canonical images differ at.
@(private)
slot_diff :: proc(world: ^World, state: rawptr, slot: int) -> string {
	live_hash, live_world := box3d.World_HashState(world.id), world_sample(world)
	live := make([]Body_Sample, len(world.bodies), context.temp_allocator)
	bodies_sample(world, world.bodies[:], live)
	saved_entries := world.body_ring[slot][:]
	saved := make([]Body_Sample, len(saved_entries), context.temp_allocator)
	box3d.World_SaveSnapshot(world.id, &world.scratch)
	box3d.World_RestoreSnapshot(world.id, &world.ring[slot])
	saved_hash, saved_world := box3d.World_HashState(world.id), world_sample(world)
	bodies_sample(world, saved_entries, saved)
	box3d.World_RestoreSnapshot(world.id, &world.scratch)

	text := ""
	count := 0
	note :: proc(text: ^string, count: ^int, format: string, args: ..any) {
		count^ += 1
		if count^ > SLOT_DIFF_MAX do return
		line := fmt.tprintf(format, ..args)
		text^ = line if count^ == 1 else fmt.tprintf("%s; %s", text^, line)
	}
	if saved_world != live_world do note(&text, &count, "the world holds %v vs %v", saved_world, live_world)
	if len(saved_entries) != len(world.bodies) {
		note(&text, &count, "the body table holds %d vs %d entries", len(saved_entries), len(world.bodies))
	}
	for index in 0 ..< dmath.min(len(saved_entries), len(world.bodies)) {
		before, after := saved_entries[index], world.bodies[index]
		alive := .Alive in before.flags && .Alive in after.flags
		same_sample := !alive || runtime.memory_compare(&saved[index], &live[index], size_of(Body_Sample)) == 0
		if before == after && same_sample do continue // named only when something differs: a scan of the State's refs
		name := slot_body_name(world, state, index, after if .Alive in after.flags else before)
		if before.flags != after.flags {
			note(&text, &count, "%s: flags %v vs %v", name, before.flags, after.flags)
		}
		if before.tag != after.tag do note(&text, &count, "%s: tag 0x%x vs 0x%x", name, before.tag, after.tag)
		if before.warp != after.warp do note(&text, &count, "%s: warp %d vs %d", name, before.warp, after.warp)
		if before.generation != after.generation {
			note(&text, &count, "%s: generation %d vs %d", name, before.generation, after.generation)
		}
		if .Alive not_in before.flags || .Alive not_in after.flags do continue
		saved_body, live_body := saved[index], live[index]
		if saved_body.awake != live_body.awake {
			note(&text, &count, "%s: awake %v vs %v", name, saved_body.awake, live_body.awake)
		}
		if saved_body.type != live_body.type {
			note(&text, &count, "%s: type %v vs %v", name, saved_body.type, live_body.type)
		}
		if saved_body.shapes != live_body.shapes {
			note(&text, &count, "%s: %d vs %d shapes", name, saved_body.shapes, live_body.shapes)
		}
		if saved_body.joints != live_body.joints {
			note(&text, &count, "%s: %d vs %d joints", name, saved_body.joints, live_body.joints)
		}
		vectors := [4]struct {
			field:  string,
			a, b:   [4]f32,
			length: int,
		} {
			{
				"position",
				{saved_body.position.x, saved_body.position.y, saved_body.position.z, 0},
				{live_body.position.x, live_body.position.y, live_body.position.z, 0},
				3,
			},
			{"rotation", saved_body.rotation, live_body.rotation, 4},
			{
				"linear_velocity",
				{saved_body.linear.x, saved_body.linear.y, saved_body.linear.z, 0},
				{live_body.linear.x, live_body.linear.y, live_body.linear.z, 0},
				3,
			},
			{
				"angular_velocity",
				{saved_body.angular.x, saved_body.angular.y, saved_body.angular.z, 0},
				{live_body.angular.x, live_body.angular.y, live_body.angular.z, 0},
				3,
			},
		}
		axes := "xyzw"
		for vector in vectors {
			for k in 0 ..< vector.length {
				if transmute(u32)vector.a[k] == transmute(u32)vector.b[k] do continue
				note(
					&text,
					&count,
					"%s: %s.%c %s",
					name,
					vector.field,
					axes[k],
					sim.floats_text(vector.a[k], vector.b[k]),
				)
			}
		}
	}
	if count == 0 {
		if saved_hash == live_hash do return ""
		return fmt.tprintf(
			"what the diff samples agrees (the world's counts; each body's table entry, type, shape and joint counts, pose, velocities and sleep): something it doesn't sample differs (a shape's or a joint's settings, contacts, warm starts, islands, trees), from byte %d of Box3D's canonical image",
			image_divergence(world, slot),
		)
	}
	if count > SLOT_DIFF_MAX do text = fmt.tprintf("%s; and %d more", text, count - SLOT_DIFF_MAX)
	return text
}

// Samples each live body of `entries` (the body table the world holds now) into `out`, by body index.
@(private)
bodies_sample :: proc(world: ^World, entries: []Body_Entry, out: []Body_Sample) {
	for entry, index in entries {
		if .Alive not_in entry.flags do continue
		id := body_id(world, Body_Ref{index1 = i32(index + 1), generation = entry.generation})
		if !box3d.Body_IsValid(id) do continue
		out[index] = {
			position = transmute([3]f32)box3d.Body_GetPosition(id),
			rotation = transmute([4]f32)box3d.Body_GetRotation(id),
			linear   = transmute([3]f32)box3d.Body_GetLinearVelocity(id),
			angular  = transmute([3]f32)box3d.Body_GetAngularVelocity(id),
			awake    = box3d.Body_IsAwake(id),
			type     = box3d.Body_GetType(id),
			shapes   = box3d.Body_GetShapeCount(id),
			joints   = box3d.Body_GetJointCount(id),
		}
	}
}

// A body as a diff names it: its index, the block's ref to it (its path in the State, sim.leaf_path) or its owner
// (the World's, the level's), its name when it has one, and its tag.
@(private)
slot_body_name :: proc(world: ^World, state: rawptr, index: int, entry: Body_Entry) -> string {
	owner := ""
	switch {
	case .Level in entry.flags:
		owner = "the level's"
	case .World in entry.flags:
		owner = "the World's"
	case state != nil && world.state_type != nil:
		base := ([^]u8)(state)
		for offset in world.refs.bodies {
			ref := (^Body_Ref)(&base[offset])^
			if int(ref.index1) - 1 != index do continue
			path := sim.leaf_path(world.state_type, base[:world.state_type.size], offset)
			suffix :: ".index1"
			has_suffix := len(path) >= len(suffix) && path[len(path) - len(suffix):] == suffix
			owner = path[:len(path) - len(suffix)] if has_suffix else path
			break
		}
	}
	name := ""
	if .Alive in entry.flags {
		id := body_id(world, Body_Ref{index1 = i32(index + 1), generation = entry.generation})
		if box3d.Body_IsValid(id) do name = string(box3d.Body_GetName(id))
	}
	if owner != "" do owner = fmt.tprintf("%s, ", owner)
	if name != "" do name = fmt.tprintf("%q, ", name)
	return fmt.tprintf("body %d (%s%stag 0x%x)", index, owner, name, entry.tag)
}

// The first byte at which the canonical images (Box3D's, without geometry) of ring slot `slot` and of the live world
// differ (their shorter length when one is a prefix of the other): where to look in Box3D's image layout when no body
// differs. The live state is put back after.
@(private)
image_divergence :: proc(world: ^World, slot: int) -> int {
	image :: proc(world: ^World) -> []u8 {
		size := box3d.World_SaveImage(world.id, world.image, false)
		bytes := box3d.WorldState_GetData(world.image)[:box3d.WorldState_GetSize(world.image)][:size]
		copied := make([]u8, len(bytes), context.temp_allocator)
		copy(copied, bytes)
		return copied
	}
	live := image(world)
	box3d.World_SaveSnapshot(world.id, &world.scratch)
	box3d.World_RestoreSnapshot(world.id, &world.ring[slot])
	saved := image(world)
	box3d.World_RestoreSnapshot(world.id, &world.scratch)
	first := 0
	for first < dmath.min(len(saved), len(live)) && saved[first] == live[first] do first += 1
	return first
}
