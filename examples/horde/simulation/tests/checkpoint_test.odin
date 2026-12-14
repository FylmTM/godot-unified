// Exercise a reused ring entry and kept save after a large wave disappears.
package test_horde

import g "../horde"
import "core:testing"
import "unified:sim"

@(test)
checkpoint_after_clearing_a_wave :: proc(t: ^testing.T) {
	game := sim.create(&g.GAME, 42)
	defer sim.destroy(game)
	enemies := &game.state.enemies
	sim.despawn_all(enemies)
	last: sim.Handle(g.Enemy)
	for i in 0 ..< g.MAX_ENEMIES {
		enemy, handle, ok := sim.spawn(enemies)
		testing.expect(t, ok)
		enemy.hp = i32(i + 1)
		last = handle
	}
	sim.save(game)
	testing.expect(t, sim.snapshot_keep(game, 0, 0))
	sim.despawn_all(enemies)
	first, _, _ := sim.spawn(enemies)
	first.hp = 91
	sim.save(game)
	digest := sim.checksum(game)
	testing.expect(t, sim.snapshot_keep(game, 0, 0))
	for _ in 1 ..< g.MAX_ENEMIES {
		enemy, _, _ := sim.spawn(enemies)
		enemy.hp = 4
	}
	testing.expect(t, sim.restore(game, 0))
	testing.expect_value(t, sim.checksum(game), digest)
	testing.expect_value(t, enemies.items[0].hp, i32(91))
	testing.expect_value(t, enemies.items[last.index].hp, i32(0))
	testing.expect_value(t, enemies.slots[last.index].generation, last.generation)
	testing.expect(t, sim.get(enemies, last) == nil)
	image := make([dynamic]u8)
	defer delete(image)
	bytes, _, kept := sim.snapshot_encode_kept(game, 0, &image)
	testing.expect(t, kept)
	loaded, err := sim.from_snapshot(&g.GAME, bytes)
	testing.expect_value(t, err, sim.Snap_Error.None)
	if loaded == nil do return
	defer sim.destroy(loaded)
	testing.expect_value(t, sim.checksum(loaded), digest)
	for _ in 1 ..< g.MAX_ENEMIES {
		enemy, _, _ := sim.spawn(&loaded.state.enemies)
		testing.expect_value(t, enemy.hp, i32(0))
	}
	testing.expect(t, sim.get(&loaded.state.enemies, last) == nil)
}
