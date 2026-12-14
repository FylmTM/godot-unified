using Unified;
using Tick = Unified.GameFrame<Beacon.BattleState, Beacon.Controls, Beacon.Effect>;

namespace Beacon;

public readonly record struct Rules(int Duration, int SpawnInterval, int Integrity, uint Seed) {
    public static Rules Standard => new(45 * Battle.Hz, 18, 12, 731);

    public void Validate() {
        if (Duration is < Battle.Hz or > 36000 || SpawnInterval is < 4 or > 128 || Integrity is < 1 or > 1000) {
            throw new ArgumentOutOfRangeException(nameof(Rules), "Expected 64–36000 ticks, 4–128 ticks between spawns and 1–1000 integrity.");
        }
    }
}

public enum EffectKind : byte { Pulse, Shatter, Breach, Victory, Defeat }
public readonly record struct Effect(EffectKind Kind, Fix2 Position, PlayerRef Player = default);

public struct Hero {
    public PlayerRef Player;
    public Fix2 Position;
    public Fix2 Heading;
    public int Dash;
    public int Recovery;
    public int Pulse;
    public int Shot;
    public bool Moving;
}

public struct Wisp {
    public Fix2 Position;
    public int Health;
    public int Burning;
    public PlayerRef LastHit;
}

public record struct Bolt(Fix2 Position, Handle<Wisp> Target, PlayerRef Owner);

public struct BattleState {
    public Table<Hero> Heroes;
    public Table<Wisp> Wisps;
    public Table<Bolt> Bolts;
    public int Integrity;
    public int Defeated;
    public int FinishedAt;
    public uint Wave;
}

public static class Battle {
    public const int Hz = 64;
    public const int HalfWidth = 9;
    public const int HalfDepth = 5;
    public const int PulseCooldown = Hz * 3;
    public const int PulseRadius = 3;
    public const int DashTicks = 8;
    private const int DashCooldown = Hz;
    private const int FireInterval = 14;
    private const int Range = 5;
    private const int BurnTicks = 32;
    private const int MaxWisps = 128;
    private const int MaxBolts = 32;
    private static readonly Fix Speed = Fix.FromRatio(5, Hz);
    private static readonly Fix DashSpeed = Fix.FromRatio(18, Hz);
    private static readonly Fix BoltSpeed = Fix.FromRatio(22, Hz);
    private static readonly Fix WispSpeed = Fix.FromRatio(2, Hz);
    private static readonly Fix BeaconRadius = Fix.FromRatio(3, 5);

    public static Match<BattleState, Controls, Effect> Start(Rules rules) {
        rules.Validate();
        return new Match<BattleState, Controls, Effect>(
            2,
            frame => Initialize(frame, rules),
            frame => Update(frame, rules),
            predict: last => last with { Pressed = Buttons.None }
        );
    }

    private static void Initialize(Tick frame, Rules rules) {
        ref var state = ref frame.State;
        state.Integrity = rules.Integrity;
        state.Wave = rules.Seed;
        state.Heroes = frame.CreateTable<Hero>(frame.SlotCount);
        state.Wisps = frame.CreateTable<Wisp>(MaxWisps);
        state.Bolts = frame.CreateTable<Bolt>(MaxBolts);
        var heroes = frame.Edit(state.Heroes);
        for (int i = 0; i < frame.SlotCount; i++) {
            heroes.Add(new Hero {
                Player = frame.PlayerAt(i),
                Position = new Fix2(i == 0 ? -2 : 2, 0),
                Heading = new Fix2(0, 1)
            });
        }
    }

    private static void Update(Tick frame, Rules rules) {
        ref var state = ref frame.State;
        if (state.FinishedAt != 0) {
            return;
        }
        if ((frame.Tick - 1) % rules.SpawnInterval == 0) {
            Spawn(frame);
        }
        var heroes = frame.Edit(state.Heroes);
        foreach (var id in heroes) {
            ref var hero = ref heroes.Edit(id);
            MoveAndCast(frame, ref hero);
        }
        Fly(frame);
        ProcessWisps(frame);
        if (state.Integrity == 0 || frame.Tick == rules.Duration) {
            state.FinishedAt = frame.Tick;
            var result = state.Integrity == 0 ? EffectKind.Defeat : EffectKind.Victory;
            frame.Emit(new Effect(result, Fix2.Zero));
        }
    }

    private static void Spawn(Tick frame) {
        ref var state = ref frame.State;
        var wisps = frame.Edit(state.Wisps);
        // Keep the generator inside the rollback state. Pick a point on one of the four arena edges.
        state.Wave = unchecked(1664525u * state.Wave + 1013904223u);
        var offset = Fix.FromRatio((int)(state.Wave >> 16) - 32768, 32768);
        var position = ((state.Wave >> 12) & 3) switch {
            0 => new Fix2(-HalfWidth, offset * HalfDepth),
            1 => new Fix2(HalfWidth, offset * HalfDepth),
            2 => new Fix2(offset * HalfWidth, -HalfDepth),
            _ => new Fix2(offset * HalfWidth, HalfDepth)
        };
        const int health = 3;
        wisps.Add(new Wisp { Position = position, Health = health });
    }

    private static void MoveAndCast(Tick frame, ref Hero hero) {
        ref readonly var input = ref frame.Input(hero.Player);
        var wisps = frame.Edit(frame.State.Wisps);
        var shots = frame.Edit(frame.State.Bolts);
        hero.Recovery = Math.Max(0, hero.Recovery - 1);
        hero.Pulse = Math.Max(0, hero.Pulse - 1);
        hero.Shot = Math.Max(0, hero.Shot - 1);
        hero.Dash = Math.Max(0, hero.Dash - 1);
        bool walking = input.X != 0 || input.Z != 0;
        if (walking && hero.Dash == 0) {
            hero.Heading = new Fix2(input.X, input.Z).Normalized();
        }
        if (hero.Recovery == 0 && (input.Pressed & Buttons.Dash) != 0) {
            hero.Dash = DashTicks;
            hero.Recovery = DashCooldown;
        }
        var before = hero.Position;
        if (walking || hero.Dash > 0) {
            var next = before + hero.Heading * (hero.Dash > 0 ? DashSpeed : Speed);
            hero.Position = new Fix2(Fix.Clamp(next.X, -HalfWidth, HalfWidth), Fix.Clamp(next.Y, -HalfDepth, HalfDepth));
        }
        hero.Moving = hero.Position != before;
        bool cast = hero.Pulse == 0 && (input.Pressed & Buttons.Pulse) != 0;
        if (cast) {
            hero.Pulse = PulseCooldown;
            frame.Emit(new Effect(EffectKind.Pulse, hero.Position, hero.Player));
        }
        if (!cast && hero.Shot != 0) {
            return;
        }
        Handle<Wisp> target = default;
        Fix nearest = Range * Range;
        foreach (var id in wisps) {
            ref var enemy = ref wisps.Edit(id);
            if (cast && enemy.Position.IsWithin(hero.Position, PulseRadius)) {
                enemy.Burning = BurnTicks;
                enemy.LastHit = hero.Player;
            }
            if (hero.Shot != 0 || !enemy.Position.IsWithin(hero.Position, Range)) {
                continue;
            }
            var distance = (enemy.Position - hero.Position).LengthSquared();
            if (target == default || distance < nearest) {
                target = id;
                nearest = distance;
            }
        }
        if (hero.Shot == 0 && target != default && shots.TryAdd(new Bolt(hero.Position, target, hero.Player), out _)) {
            hero.Shot = FireInterval;
        }
    }

    private static void Fly(Tick frame) {
        var wisps = frame.Edit(frame.State.Wisps);
        var shots = frame.Edit(frame.State.Bolts);
        foreach (var id in shots) {
            ref var shot = ref shots.Edit(id);
            if (!wisps.Contains(shot.Target)) {
                shots.Remove(id);
                continue;
            }
            ref var target = ref wisps.Edit(shot.Target);
            if (shot.Position.IsWithin(target.Position, BoltSpeed)) {
                target.Health--;
                target.LastHit = shot.Owner;
                shots.Remove(id);
            } else {
                shot.Position += (target.Position - shot.Position).Normalized() * BoltSpeed;
            }
        }
    }

    private static void ProcessWisps(Tick frame) {
        ref var state = ref frame.State;
        var wisps = frame.Edit(state.Wisps);
        const int burnInterval = 8;
        foreach (var id in wisps) {
            ref var enemy = ref wisps.Edit(id);
            if (enemy.Burning > 0) {
                enemy.Burning--;
                if (enemy.Burning % burnInterval == 0) {
                    enemy.Health--;
                }
            }
            if (enemy.Health <= 0) {
                state.Defeated++;
                frame.Emit(new Effect(EffectKind.Shatter, enemy.Position, enemy.LastHit));
                wisps.Remove(id);
            } else if (enemy.Position.IsWithin(Fix2.Zero, BeaconRadius)) {
                state.Integrity = Math.Max(0, state.Integrity - 1);
                frame.Emit(new Effect(EffectKind.Breach, enemy.Position));
                wisps.Remove(id);
            } else {
                enemy.Position -= enemy.Position.Normalized() * WispSpeed;
            }
        }
    }
}
