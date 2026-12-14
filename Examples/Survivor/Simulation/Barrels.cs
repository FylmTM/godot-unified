using Unified;
using Tick = Unified.GameFrame<Survivor.ArenaState, Survivor.Controls>;

namespace Survivor;

internal static class Barrels {
    /// <summary>A crate or barrel with a new body at its marker. A barrel that comes back is a new row with a new view.</summary>
    public static void Place(Tick game, ArenaLevel level, int spot) {
        var kind = level.KindAt(spot);
        var body = Bodies.AddItem(game.Frame, level, spot);
        var pose = game.Frame.Physics().Read(body);
        var items = game.Edit(game.State.Items);
        items.Add(new Item {
            Spot = spot,
            Kind = kind,
            Body = body,
            Pose = pose,
            Position = Bodies.Position(pose),
            Health = kind == ItemKind.Barrel ? Tuning.BarrelHealth : 0
        });
    }

    /// <summary>
    /// Destroyed barrels come back when due. A barrel at zero health explodes: an impulse on the bodies around, damage
    /// to the enemies within the blast and to the players close by.
    /// </summary>
    public static void Explode(Tick game, ArenaLevel level) {
        ref var arena = ref game.State;
        var wrecks = game.Edit(arena.Wrecks);
        foreach (var id in wrecks) {
            var wreck = wrecks.Read(id);
            if (wreck.Back.Expired(game.Tick)) {
                wrecks.Remove(id);
                Place(game, level, wreck.Spot);
            }
        }
        var items = game.Edit(arena.Items);
        foreach (var id in items) {
            var barrel = items.Read(id);
            if (barrel.Kind != ItemKind.Barrel || barrel.Health > 0) {
                continue;
            }
            var center = barrel.Position;
            foreach (var other in items) {
                ref readonly var item = ref items.Read(other);
                if (other != id) {
                    Blast(game, item.Body, item.Position, center);
                }
            }
            var characters = game.Edit(arena.Characters);
            foreach (var player in game.Players) {
                ref readonly var character = ref characters.Read(player);
                if (character.Alive) {
                    Blast(game, character.Body, character.Position, center);
                }
            }
            var ground = new Fix2(center.X, center.Z);
            var enemies = game.Edit(arena.Enemies);
            foreach (var target in enemies) {
                ref var enemy = ref enemies.Edit(target);
                if (enemy.Position.IsWithin(ground, Tuning.BlastRadius)) {
                    enemy.Health -= Tuning.BlastEnemyDamage;
                    enemy.HitAt = game.Tick;
                }
            }
            foreach (var player in game.Players) {
                ref readonly var character = ref characters.Read(player);
                var at = new Fix2(character.Position.X, character.Position.Z);
                if (character.Alive && at.IsWithin(ground, Tuning.BlastPlayerRadius)) {
                    Players.Damage(game, player, Tuning.BlastPlayerDamage);
                }
            }
            game.Frame.Destroy(barrel.Body);
            items.Remove(id);
            var back = new Countdown();
            back.Start(game.Tick, Tuning.BarrelRespawnTicks);
            wrecks.Add(new Wreck(barrel.Spot, back));
            game.Emit(new BarrelExploded(barrel.Spot, center));
        }
    }

    /// <summary>Away from the centre and a little up, from the full impulse at the centre to nothing at the blast radius.</summary>
    private static void Blast(Tick game, Entity body, Fix3 position, Fix3 center) {
        var offset = position - center;
        if (!offset.IsWithin(Fix3.Zero, Tuning.BlastRadius)) {
            return;
        }
        var distance = offset.Length();
        if (distance >= Tuning.BlastRadius) {
            return;
        }
        var away = new Fix2(offset.X, offset.Z).Normalized();
        var direction = new Fix3(away.X, Tuning.BlastLift, away.Y).Normalized();
        var strength = Tuning.BlastImpulse * (Fix.One - distance / Tuning.BlastRadius);
        Bodies.Push(game.Frame, body, direction * strength);
    }
}
