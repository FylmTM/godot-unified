using System.Diagnostics;
using System.Net;
using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;
using Unified.Testing;
using static Survivor.View.Driver;

namespace Survivor.View;

public partial class Main {
    // One file per process, so checks running side by side never read each other's record.
    private static readonly string CheckRecordPath = $"user://survivor-check-{System.Environment.ProcessId}.cfg";
    private const string ReplayPath = "res://Checks/Survivor.replay";
    private const int ScenarioTicks = 480;
    private const int LateJoinTick = 320;

    /// <summary>A quick-dying tuning: crowds from the start, so a solo bot falls in seconds.</summary>
    private static Tuning Swarming => Tuning.Stress;

    /// <summary>The same crowds in a match that never ends, for respawns, picks and barrels.</summary>
    private static Tuning Endless => Tuning.Stress with { Endless = true };

    private void Check() {
        try {
            var clock = Stopwatch.StartNew();
            CheckLevel();
            CheckMatch();
            CheckPresence();
            CheckEntries();
            CheckPicks();
            CheckBarrels();
            CheckRespawn();
            CheckContact();
            CheckProgress();
            CheckDevOrders();
            CheckRecord();
            CheckRehost();
            CheckControls();
            CheckOnlineEntries();
            CheckScenarios();
            GD.Print($"Survivor checks passed in {clock.Elapsed.TotalSeconds:0.0} s.");
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static void Expect(bool condition, string failure) {
        if (!condition) {
            throw new InvalidOperationException(failure);
        }
    }

    /// <summary>Within one tick of the spot: the rest of the tick moves the body, at most a dash step.</summary>
    private static bool Near(Fix3 position, Fix3 spot) => position.IsWithin(spot, Fix.FromRatio(1, 2));

    private static string Describe(in Character c) =>
        $"[L{c.Level} xp {c.Xp} pending {c.Pending} {c.Role} fire {c.FireInterval} +{c.DamageBonus} speed {c.Speed} " +
        $"alive {c.Alive} {c.Health} HP at {c.Position} body {c.Body}]";

    private void CheckLevel() {
        int barrels = Enumerable.Range(0, _level.ItemCount).Count(spot => _level.KindAt(spot) == ItemKind.Barrel);
        Expect(
            _level.Spawns.Length == Game.Slots && _level.ItemCount == 40 && barrels == 8 && _level.Pillars.Length == 8 &&
            _level.Inner == 30,
            $"The arena baked {_level.ItemCount} items, {barrels} barrels, {_level.Pillars.Length} pillars, inner {_level.Inner}."
        );
        var decoded = new ArenaLevel(StaticLevel.Decode(_level.Source.Encode()));
        Expect(Game.Protocol(decoded).Rules == _protocol.Rules, "A decoded arena changed the protocol.");
        GD.Print("Level passed. 4 spawns, 32 crates, 8 barrels, 8 pillars.");
    }

    /// <summary>A solo bot leaves the start circle, falls to the crowd, and the arena resets to the lobby.</summary>
    private void CheckMatch() {
        using var run = new Driver(Game.Start(_level, new Setup(Difficulty.Normal, 2), [P1, default, default, default], Swarming), P1);
        var phases = new List<Phase> { run.State.Phase };
        MatchOver? over = null;
        int started = 0;
        run.Session.Events<MatchStarted>().Confirmed += _ => started++;
        run.Session.Events<MatchOver>().Confirmed += notice => over = notice.Value;
        Expect(run.State.BestWave == 2 && run.State.Setup.Difficulty == Difficulty.Normal, "The setup was not stored in state.");
        int overTicks = 0;
        for (int tick = 0; tick < 30_000 && phases.Count < 4; tick++) {
            run.Step();
            if (run.State.Phase != phases[^1]) {
                phases.Add(run.State.Phase);
            }
            if (run.State.Phase == Phase.Over) {
                overTicks++;
                Expect(!run.Character(P1).Alive, $"P1 came back during the match-over hold at tick {run.Tick}.");
            }
        }
        // The hold outlasts a respawn, so the loop above would see one if the rules allowed it.
        Expect(overTicks > Tuning.RespawnTicks, $"The hold lasted {overTicks} ticks, too short to test respawns.");
        Expect(
            phases.SequenceEqual([Phase.Lobby, Phase.Match, Phase.Over, Phase.Lobby]),
            $"Phases went {string.Join(", ", phases)}."
        );
        Expect(started == 1 && over is { Waves: > 0 } ended && ended.BestWave == Math.Max(2, ended.Waves), $"Unexpected {over}.");
        var result = over!.Value;
        ref readonly var arena = ref run.State;
        var hero = run.Character(P1);
        Expect(
            run.Frame.Read(arena.Items).Count == _level.ItemCount && run.Frame.Read(arena.Enemies).Count == 0 &&
            run.Frame.Read(arena.Gems).Count == 0 && run.Frame.Read(arena.Projectiles).Count == 0 &&
            run.Frame.Read(arena.Wrecks).Count == 0 && arena.BestWave == result.BestWave,
            "The reset left the last match behind."
        );
        Expect(
            hero.Alive && hero.Level == 1 && hero.Xp == 0 && hero.Pending == 0 && hero.Health == Tuning.PlayerHealth &&
            Near(hero.Position, _level.Spawns[0]),
            "The reset did not refresh the player at their start spot."
        );
        GD.Print($"Match passed. Over at wave {result.Waves} after {result.Ticks} ticks, reset by tick {run.Tick}.");
    }

    /// <summary>A player who leaves loses their body and keeps their progress for when they return, in any seat.</summary>
    private void CheckPresence() {
        using var run = new Driver(Game.Start(_level, roster: [P1, P2, default, default], tuning: Endless), P1, P2);
        run.Until(() => run.Character(P2).Level >= 2, 6000, "level-up for P2");
        var before = run.Character(P2);
        var left = new List<PlayerLeft>();
        var joined = new List<PlayerJoined>();
        run.Session.Events<PlayerLeft>().Confirmed += notice => left.Add(notice.Value);
        run.Session.Events<PlayerJoined>().Confirmed += notice => joined.Add(notice.Value);
        run.Seats[1] = default;
        run.Step();
        Expect(
            left.SequenceEqual([new PlayerLeft(P2)]) && !run.Frame.Exists(before.Body) && run.Frame.SlotOf(P2) < 0 &&
            run.Frame.Read(run.State.Characters).Contains(P2),
            "A leaving player kept their body or lost their progress."
        );
        run.Step(100);
        run.Seats[2] = P2;
        run.Seats[1] = P3;
        run.Step();
        var back = run.Character(P2);
        var fresh = run.Character(P3);
        Expect(
            joined.SequenceEqual([new PlayerJoined(P3, false), new PlayerJoined(P2, true)]),
            $"Expected P2 back and P3 new, saw {string.Join(", ", joined)}."
        );
        Expect(
            // The rest of the join tick runs too, so the crowd may already have hit them or dropped a gem.
            back.Level == before.Level && back.Xp >= before.Xp && back.Pending >= before.Pending && back.Role == before.Role &&
            back.FireInterval == before.FireInterval && back.DamageBonus == before.DamageBonus && back.Speed == before.Speed &&
            back.Alive && Near(back.Position, _level.Spawns[2]) && back.Body != before.Body,
            $"The returning player did not get their progress back at their new seat. {Describe(before)} then {Describe(back)}"
        );
        Expect(fresh.Level == 1 && fresh.Xp == 0 && fresh.Role == Role.Gunner, "A new player did not start fresh.");
        GD.Print($"Presence passed. P2 left at level {before.Level} and came back to it in slot 3.");
    }

    /// <summary>The role chosen before joining is the player's input on their first tick, locally and in a session.</summary>
    private void CheckEntries() {
        using var run = new Driver(Game.Start(_level, roster: [P1, default, default, default]), P1);
        const int joinTick = 40;
        // P2 picks Runner before joining and sends Gunner afterwards. P1 plays the bot's Bruiser.
        run.Play = (tick, player) => player != P2 ? Game.Bot(tick, player)
            : tick == joinTick ? new Controls(Role: Role.Runner)
            : Game.Bot(tick, player) with { Role = Role.Gunner };
        run.Step(joinTick - 1);
        run.Seats[1] = P2;
        run.Step();
        var runner = run.Character(P2);
        var first = run.Character(P1);
        Expect(
            runner.Role == Role.Runner && runner.Speed == Tuning.PlayerSpeed + Tuning.RoleSpeed && first.Role == Role.Bruiser &&
            first.DamageBonus == Tuning.RoleDamage,
            "The role in the first tick's input was not applied."
        );
        run.Step(10);
        Expect(run.Character(P2).Role == Role.Runner, "A later input changed the role.");

        using var host = Game.Start(_level).Local(Game.Hz, (_, _) => new Controls(Role: Role.Gunner));
        var couch = host.AddPlayer(new Controls(Role: Role.Bruiser));
        host.Tick();
        var characters = host.Frames(0).Verified.Read(host.Verified.Characters);
        Expect(
            host.VerifiedTick == 1 && characters.Contains(couch) && characters.Read(couch).Role == Role.Bruiser,
            "A couch player's entry was not their role on the first tick."
        );
        GD.Print("Entries passed. Roles come from the first tick's input, in a session and from AddPlayer.");
    }

    /// <summary>A pick names the level it is for. A repeated or mistaken pick is refused rather than spent on the next level.</summary>
    private void CheckPicks() {
        var fast = Endless with { XpFirst = 2, XpStep = 1 };
        using var run = new Driver(Game.Start(_level, roster: [P1, default, default, default], tuning: fast), P1);
        var bot = run.Play;
        run.Play = (tick, player) => bot(tick, player) with { Orders = default };
        run.Until(() => run.Character(P1).Pending >= 3, 8000, "three pending level-ups");
        var hero = run.Character(P1);
        int level = hero.OldestPending;
        int Taken() => run.Character(P1).Level - run.Character(P1).Pending;
        var first = Offer(level).First;
        void Press(params Order[] picks) {
            run.Play = (tick, player) => bot(tick, player) with { Orders = Batch(picks) };
            run.Step();
            run.Play = (tick, player) => bot(tick, player) with { Orders = default };
        }
        int taken = Taken();
        Press(Order.Choose(first, level));
        Expect(Taken() == taken + 1 && run.Character(P1).OldestPending == level + 1, "An offered pick for the oldest level was refused.");
        Press(Order.Choose(first, level));
        Expect(Taken() == taken + 1, "A repeated pick for a taken level was spent on the next one.");
        Press(Order.Choose(Offer(level + 1).First, level + 5));
        Expect(Taken() == taken + 1, "A pick naming a future level was accepted.");
        var next = Offer(level + 1);
        var absent = Enum.GetValues<Upgrade>().First(upgrade => upgrade != Upgrade.None && upgrade != next.First && upgrade != next.Second);
        Press(Order.Choose(absent, level + 1));
        Expect(Taken() == taken + 1, "A card that was not offered was accepted.");
        // Two picks in one tick both count, in the order sent: the second names the level the first one cleared.
        Press(Order.Choose(next.Second, level + 1), Order.Choose(Offer(level + 2).First, level + 2));
        Expect(Taken() == taken + 3, "Two picks sent on one tick did not both count in order.");
        GD.Print($"Picks passed. Two picks in one tick count in order; stale, future and unoffered picks refused at level {level + 1}.");

        (Upgrade First, Upgrade Second) Offer(int at) => Players.Offers(run.State.Seed, P1, at);
    }

    /// <summary>
    /// Every kill drops a gem worth its kind's XP where the enemy fell, and every level and point of XP a player holds
    /// came from gems they collected. Hard scales the spawns and health per wave. An empty arena resets to the lobby.
    /// </summary>
    private void CheckProgress() {
        using (var run = new Driver(Game.Start(_level, roster: [P1, P2, default, default], tuning: Endless), P1, P2)) {
            var collected = new Dictionary<PlayerRef, int>();
            var dropped = new Dictionary<Fix2, int>();
            int drops = 0;
            // Events arrive in tick and emission order, so a kill is seen before a pickup of its gem on the same tick.
            run.Session.Events<EnemyDied>().Confirmed += notice => {
                dropped[notice.Value.Position] = Tuning.Stats(notice.Value.Kind).Xp;
                drops++;
            };
            run.Session.Events<GemCollected>().Confirmed += notice => {
                var gem = notice.Value;
                Expect(
                    dropped.Remove(gem.Position, out int xp) && xp == gem.Xp,
                    $"{gem.Player} collected {gem.Xp} XP at tick {notice.Tick} where no kill dropped that much."
                );
                collected[gem.Player] = collected.GetValueOrDefault(gem.Player) + gem.Xp;
            };
            run.Until(() => run.Character(P1).Level >= 3 && run.Character(P2).Level >= 2, 12_000, "levels from gems");
            foreach (var player in new[] { P1, P2 }) {
                var hero = run.Character(player);
                int earned = hero.Xp;
                for (int level = 1; level < hero.Level; level++) {
                    earned += run.State.Tuning.XpNext(level);
                }
                Expect(earned == collected[player], $"{player} holds {earned} XP of levels and points but collected {collected[player]}.");
            }
            // Only a full gem table hands XP over directly, which would skew the sums above.
            Expect(run.Frame.Read(run.State.Gems).Count < Tuning.MaxGems, "The gem table filled up.");
            GD.Print($"Gems passed. {drops} kills dropped gems; P1 reached level {run.Character(P1).Level} on {collected[P1]} XP.");
        }
        using (var normal = Game.Start(_level, new Setup(Difficulty.Normal)))
        using (var hard = Game.Start(_level, new Setup(Difficulty.Hard))) {
            var (easy, harsh) = (normal.Verified.Tuning, hard.Verified.Tuning);
            // 150% of one extra enemy per wave rounds down to one, so Hard raises the base burst and the health.
            Expect(
                harsh == Tuning.Play.For(Difficulty.Hard) && harsh.SpawnBase > easy.SpawnBase &&
                harsh.SpawnPerWave >= easy.SpawnPerWave && harsh.HealthPercentPerWave > easy.HealthPercentPerWave,
                "Hard did not raise the base burst and the health per wave."
            );
        }
        using (var run = new Driver(Game.Start(_level, roster: [P1, default, default, default], tuning: Swarming), P1)) {
            run.Until(() => run.State.Phase == Phase.Match && run.Frame.Read(run.State.Enemies).Count > 0, 2000, "a match with enemies");
            run.Seats[0] = default;
            run.Until(() => run.State.Phase == Phase.Lobby, 4, "a reset after everyone left");
            Expect(run.Frame.Read(run.State.Enemies).Count == 0, "Enemies stayed after the empty arena reset.");
        }
        GD.Print("Progress passed. XP adds up to collected gems, Hard is harder and an empty arena resets.");
    }

    /// <summary>Dev orders change nothing unless the host's Setup allows them. Then they give XP, skip a wave and spawn.</summary>
    private void CheckDevOrders() {
        int Run(bool allowed, out ArenaState state, out int mine) {
            var setup = new Setup(DevOrders: allowed);
            using var run = new Driver(Game.Start(_level, setup, [P1, default, default, default]), P1);
            var bot = run.Play;
            run.Until(() => run.State.Phase == Phase.Match, 2000, "the match");
            int xp = Earned(run);
            var orders = Batch(Order.GiveXp(5), Order.SkipWave(), Order.Spawn(EnemyKind.Brute, 3));
            run.Play = (tick, player) => bot(tick, player) with { Orders = orders };
            run.Step();
            state = run.State;
            mine = Earned(run) - xp;
            var enemies = run.Frame.Read(run.State.Enemies);
            int brutes = 0;
            foreach (var id in enemies) {
                ref readonly var enemy = ref enemies.Read(id);
                brutes += enemy.Kind == EnemyKind.Brute && enemy.Born == run.Frame.Tick ? 1 : 0;
            }
            return brutes;
        }
        // XP held in levels and points, so a gift that crosses a level still counts in full.
        static int Earned(Driver run) {
            var hero = run.Character(P1);
            int earned = hero.Xp;
            for (int level = 1; level < hero.Level; level++) {
                earned += run.State.Tuning.XpNext(level);
            }
            return earned;
        }
        int ignored = Run(allowed: false, out var plain, out int plainXp);
        Expect(ignored == 0 && plain.Wave == 0 && plainXp == 0, $"Dev orders applied without the Setup: {ignored} brutes, wave {plain.Wave}, {plainXp} XP.");
        int spawned = Run(allowed: true, out var dev, out int devXp);
        Expect(spawned - ignored == 3 && dev.Wave == 1 && devXp == 5, $"Dev orders did not apply exactly: {spawned} brutes, wave {dev.Wave}, {devXp} XP.");
        GD.Print("Dev orders passed. Ignored by default; with the Setup they gave XP, skipped to wave 2 and spawned 3 brutes.");
    }

    private static CommandBatch<Order> Batch(params Order[] orders) {
        CommandBatch<Order> batch = default;
        foreach (var order in orders) {
            batch.Add(order);
        }
        return batch;
    }

    /// <summary>Shots break a barrel. It blasts the items around it away, then comes back at its spot as a new row.</summary>
    private void CheckBarrels() {
        // Four players hold the centre while a thin crowd streams in. Shots at enemies behind a barrel break it.
        using var run = new Driver(Game.Start(_level, roster: [P1, P2, P3, P4], population: 60), P1, P2, P3, P4) {
            Play = (_, player) => new Controls(Role: (Role)(player.Id % 3))
        };
        BarrelExploded? blast = null;
        int at = 0;
        run.Session.Events<BarrelExploded>().Confirmed += notice => {
            if (blast == null) {
                (blast, at) = (notice.Value, notice.Tick);
            }
        };
        var before = new Dictionary<int, (Handle<Item> Id, Fix3 Position)>();
        var health = new Dictionary<Handle<Enemy>, int>();
        while (blast == null && run.Tick < 4000) {
            before.Clear();
            var rows = run.Frame.Read(run.State.Items);
            foreach (var id in rows) {
                before[rows.Read(id).Spot] = (id, rows.Read(id).Position);
            }
            health.Clear();
            var crowd = run.Frame.Read(run.State.Enemies);
            foreach (var id in crowd) {
                health[id] = crowd.Read(id).Health;
            }
            run.Step();
        }
        Expect(blast != null, $"No barrel exploded in {run.Tick} ticks.");
        int spot = blast!.Value.Spot;
        // Enemies move before barrels blow, so an enemy inside the radius now was inside it at the blast.
        var ground = new Fix2(blast.Value.Position.X, blast.Value.Position.Z);
        var enemies = run.Frame.Read(run.State.Enemies);
        int hurt = 0;
        foreach (var id in enemies) {
            ref readonly var enemy = ref enemies.Read(id);
            // An enemy born on the blast tick, such as one split off by it, had no health to compare.
            if (enemy.Position.IsWithin(ground, Tuning.BlastRadius) && health.ContainsKey(id)) {
                Expect(enemy.Health <= health[id] - Tuning.BlastEnemyDamage, $"{id} inside the blast lost only {health[id] - enemy.Health} health.");
                hurt++;
            }
        }
        int killed = 0;
        foreach (var id in health.Keys) {
            killed += enemies.Contains(id) ? 0 : 1;
        }
        bool Present(int at) {
            var rows = run.Frame.Read(run.State.Items);
            foreach (var id in rows) {
                if (rows.Read(id).Spot == at) {
                    return true;
                }
            }
            return false;
        }
        Expect(!Present(spot) && run.Frame.Read(run.State.Wrecks).Count >= 1, "The barrel row remained after the blast.");
        run.Step(16);
        int pushed = 0;
        var items = run.Frame.Read(run.State.Items);
        foreach (var id in items) {
            ref readonly var item = ref items.Read(id);
            if (before.TryGetValue(item.Spot, out var old) && old.Id == id &&
                old.Position.IsWithin(blast.Value.Position, Tuning.BlastRadius - Fix.FromRatio(1, 2)) &&
                !item.Position.IsWithin(old.Position, Fix.FromRatio(1, 10))) {
                pushed++;
            }
        }
        Expect(pushed > 0, $"The blast at {blast.Value.Position} moved no nearby item.");
        Expect(hurt + killed > 0, "The blast hurt no enemy.");
        run.Step(at + Tuning.BarrelRespawnTicks - run.Tick);
        Expect(Present(spot), "The barrel did not come back.");
        items = run.Frame.Read(run.State.Items);
        foreach (var id in items) {
            if (items.Read(id).Spot == spot) {
                Expect(id != before[spot].Id && items.Read(id).Health == Tuning.BarrelHealth, "The barrel came back as its old row.");
            }
        }
        GD.Print($"Barrels passed. Spot {spot} blew at tick {at}, pushed {pushed} items and came back as a new row.");
    }

    /// <summary>A fallen player waits, then warps back to their start spot, and the view snaps rather than slides.</summary>
    private void CheckRespawn() {
        using var run = new Driver(Game.Start(_level, roster: [P1, P2, default, default], tuning: Endless), P1, P2);
        PlayerDied? died = null;
        int diedAt = 0, backAt = 0;
        run.Session.Events<PlayerDied>().Confirmed += notice => {
            if (died == null) {
                (died, diedAt) = (notice.Value, notice.Tick);
            }
        };
        run.Session.Events<PlayerRespawned>().Confirmed += notice => {
            if (died is { } fallen && notice.Value.Player == fallen.Player && backAt == 0) {
                backAt = notice.Tick;
            }
        };
        run.Until(() => died != null, 8000, "death");
        var player = died!.Value.Player;
        var down = run.Character(player);
        var track = new ViewTrack<Entity>();
        var weights = new List<float>();
        Expect(!down.Alive && down.Respawn.Running(run.Tick), "The fallen player is still up.");
        while (backAt == 0 && run.Tick < diedAt + Tuning.RespawnTicks + 4) {
            var character = run.Character(player);
            weights.Add(track.BlendWeight(new ViewFrames(run.Frame, run.Frame, 1.0 / 60, Game.Hz), character.Body, 1, character.Pose.Warp));
            run.Step();
        }
        var up = run.Character(player);
        float snap = track.BlendWeight(new ViewFrames(run.Frame, run.Frame, 1.0 / 60, Game.Hz), up.Body, 1, up.Pose.Warp);
        Expect(
            backAt == diedAt + Tuning.RespawnTicks && up.Alive && up.Body == down.Body &&
            Near(up.Position, _level.Spawns[run.Frame.SlotOf(player)]) && up.Pose.Warp > down.Pose.Warp,
            $"P{player.Id} fell at {diedAt} and came back at {backAt}: {Describe(down)} to {Describe(up)}."
        );
        Expect(snap == 1 && weights.Skip(1).All(weight => weight < 1), "The view did not snap exactly on the respawn.");
        GD.Print($"Respawn passed. P{player.Id} fell at tick {diedAt} and warped back at {backAt}.");
    }

    /// <summary>
    /// Two grunts touch two players on one spot. The first fells P1, who had one health left. The second skips the
    /// fallen player and hurts P2 instead of spending its hit on a body.
    /// </summary>
    private void CheckContact() {
        var spot = new Fix3(0, 0, 0);
        using var match = new Match<ArenaState, Controls>(
            [P1, P2, default, default],
            game => Game.Initialize(game, _level, default, Tuning.Play.For(Difficulty.Normal), 0),
            game => {
                Players.Arrive(game, _level);
                if (game.Tick != 1) {
                    return;
                }
                var characters = game.Edit(game.State.Characters);
                foreach (var player in game.Players) {
                    ref var character = ref characters.Edit(player);
                    character.Position = spot;
                    character.Health = player == P1 ? 1 : Tuning.PlayerHealth;
                }
                var enemies = game.Edit(game.State.Enemies);
                for (int i = 0; i < 2; i++) {
                    enemies.Add(new Enemy { Position = new Fix2(spot.X, spot.Z), Kind = EnemyKind.Grunt, Health = 10 });
                }
                Enemies.HurtPlayers(game);
            }
        );
        PlayerRef[] seats = [P1, P2, default, default];
        for (int slot = 0; slot < seats.Length; slot++) {
            match.Session.Submit(1, slot, seats[slot], default);
        }
        match.Session.Advance();
        Expect(match.Session.Verified.Tick == 1, "The contact tick was not verified.");
        var characters = match.Session.Verified.Read(match.Verified.Characters);
        int expected = Tuning.PlayerHealth - Tuning.Stats(EnemyKind.Grunt).Damage;
        Expect(
            !characters.Read(P1).Alive && characters.Read(P2).Health == expected,
            $"Contact after a fall: {Describe(characters.Read(P1))} {Describe(characters.Read(P2))}, expected P2 at {expected}."
        );
        GD.Print("Contact passed. A grunt skips a player who fell earlier in the tick.");
    }

    /// <summary>
    /// The record is written when the match that raised it is verified, never on a prediction. A repeat of the same
    /// match does not raise it again.
    /// </summary>
    private void CheckRecord() {
        _record = new Record(CheckRecordPath);
        DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(CheckRecordPath));
        int best = 0;
        for (int round = 0; round < 2; round++) {
            var setup = new Setup(Difficulty.Normal, _record.Best(Difficulty.Normal));
            var match = Game.Start(_level, setup, [P1, default, default, default], Swarming);
            Host(match.Local(Game.Hz, Game.Bot, delayTicks: 8, delayedSlot: 0), setup);
            int early = 0;
            MatchOver? over = null;
            _game.Events<MatchOver>().Emitted += notice => {
                if (notice.Tick > _game.VerifiedTick) {
                    early++;
                    Expect(_record.Best(Difficulty.Normal) == setup.BestWave, "A predicted match over changed the record.");
                }
            };
            _game.Events<MatchOver>().Confirmed += notice => over = notice.Value;
            int sounds = 0;
            void Sounds<T>() where T : unmanaged, IEquatable<T> => _game.Events<T>().Emitted += _ => sounds++;
            Sounds<EnemyDied>();
            Sounds<GemCollected>();
            Sounds<PlayerRespawned>();
            Sounds<MatchStarted>();
            Sounds<MatchOver>();
            Sounds<LeveledUp>();
            Sounds<PlayerDied>();
            Sounds<BarrelExploded>();
            int unconfirmed = 0;
            for (int tick = 0; tick < 30_000 && over == null; tick++) {
                _game.Tick();
                Present(1.0 / Game.Hz);
                // A gem appears once its kill is confirmed and goes as soon as it is collected.
                var frames = _game.Frames(0);
                var predicted = frames.Predicted.Read(frames.Predicted.State<ArenaState>().Gems);
                var verified = frames.Verified.Read(frames.Verified.State<ArenaState>().Gems);
                int confirmed = 0;
                foreach (var id in predicted) {
                    confirmed += verified.Contains(id) ? 1 : 0;
                }
                unconfirmed += predicted.Count - confirmed;
                Expect(_stage.GemsShown == confirmed, $"{_stage.GemsShown} gems drawn of {confirmed} confirmed at tick {_game.PredictedTick}.");
            }
            Expect(unconfirmed > 0, "No predicted gem waited for confirmation, so the gem policy went untested.");
            Expect(over != null && early > 0, $"Round {round + 1} ended {over} after {early} predicted announcements.");
            Present(1.0 / Game.Hz);
            Expect(sounds > 0 && _feedback.Played == sounds, $"{_feedback.Played} sounds played for {sounds} emitted events.");
            string expected = round == 0 ? "New best!" : $"Record {over!.Value.BestWave} waves";
            Expect(_hud.OverText?.Contains(expected) == true, $"Round {round + 1} showed \"{_hud.OverText}\", not {expected}.");
            int saved = _record.Best(Difficulty.Normal);
            if (round == 0) {
                best = over!.Value.BestWave;
                Expect(saved == best && best > 0, $"The record {saved} was not raised to {best}.");
            } else {
                Expect(saved == best && over!.Value.BestWave == best, "Repeating the same match changed the record.");
            }
        }
        DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(CheckRecordPath));
        GD.Print($"Record passed. Wave {best} saved once verified, kept on a repeat.");
    }

    /// <summary>Presses from keys, pads, cards and the dev panel reach the seated player's next input, in order.</summary>
    private void CheckControls() {
        Launch(new GameLaunch(PlayMode.Local, "127.0.0.1", Port), default, Role.Bruiser, seated: true);
        var player = Seated(Pad.Keys);
        Send(Pad.Keys, Order.SkipWave());
        Send(Pad.Keys, Order.GiveXp(5));
        _pressed[(int)Pad.Keys].Dash = true;
        var controls = Sample(_game.VerifiedTick + 1, player);
        Expect(
            player != default && !_menu.Open && controls.Dash && controls.Role == Role.Bruiser && controls.Orders.Count == 2 &&
            controls.Orders[0] == Order.SkipWave() && controls.Orders[1] == Order.GiveXp(5),
            $"The seated player's input lost its presses: {controls}."
        );
        GD.Print("Controls passed. A dash and two orders reached the next input in the order sent.");
    }

    /// <summary>Hosting again from the menu reuses the port the last room held.</summary>
    private void CheckRehost() {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0)) {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var play = new GameLaunch(PlayMode.Listen, "127.0.0.1", port);
        Launch(play, default, Role.Gunner, seated: true);
        Launch(play, default, Role.Runner, seated: true);
        Expect(_game.Mode == PlayMode.Listen && _game.ListeningPort == port, $"Hosting again left {_game.Mode} on {_game.ListeningPort}.");
        Launch(new GameLaunch(PlayMode.Local, "127.0.0.1", port), default, Role.Gunner, seated: false);
        GD.Print("Rehost passed. A second room took the first one's port.");
    }

    /// <summary>Roles chosen before hosting and joining reach every peer on the players' first tick.</summary>
    private void CheckOnlineEntries() {
        var setup = new Setup(Difficulty.Hard, 3);
        static Controls Idle(int tick, PlayerRef player) => default;
        using var host = Game.Start(_level, setup).Listen(
            _protocol,
            Idle,
            new IPEndPoint(IPAddress.Loopback, 0),
            options: new RoomOptions { MinimumPlayers = 2 },
            entry: new Controls(Role: Role.Bruiser)
        );
        // The guest starts from the defaults, as the menu does, and takes the host's setup with the state.
        using var guest = Game.Start(_level).Join(
            _protocol,
            Idle,
            "127.0.0.1",
            host.ListeningPort,
            entry: new Controls(Role: Role.Runner)
        );
        long deadline = System.Environment.TickCount64 + 5000;
        bool Seated(GameHost<ArenaState, Controls> peer) {
            var frame = peer.Frames(0).Verified;
            var characters = frame.Read(frame.State<ArenaState>().Characters);
            return characters.Contains(host.LocalPlayer) && characters.Contains(guest.LocalPlayer);
        }
        while ((!Seated(host) || !Seated(guest) || guest.VerifiedTick < host.VerifiedTick - 2) && System.Environment.TickCount64 < deadline) {
            host.Tick();
            guest.Tick();
            guest.Tick();
        }
        foreach (var peer in new[] { host, guest }) {
            var frame = peer.Frames(0).Verified;
            var characters = frame.Read(frame.State<ArenaState>().Characters);
            Expect(
                Seated(peer) && characters.Read(host.LocalPlayer).Role == Role.Bruiser &&
                characters.Read(guest.LocalPlayer).Role == Role.Runner && frame.State<ArenaState>().Setup == setup,
                $"A peer at tick {frame.Tick} did not see both chosen roles. {peer.DisconnectReason}"
            );
        }
        GD.Print("Online entries passed. The host's setup and both chosen roles reached both peers.");
    }

    /// <summary>
    /// Three bots with chosen roles, through rollback, a lossy network, players leaving and returning, a late joiner
    /// and the recorded replay. After each run the referee must have started the match and kept every role.
    /// </summary>
    private void CheckScenarios() {
        static Role Chosen(int index) => (Role)(index % 3);
        var scenario = new Scenario<ArenaState, Controls>(() => Game.Start(_level, tuning: Swarming), _protocol, Game.Bot) {
            Ticks = ScenarioTicks,
            Players = 3,
            Entry = index => new Controls(Role: Chosen(index)),
            Finally = (run, referee) => {
                var frame = referee.Session.Verified;
                ref readonly var arena = ref frame.State<ArenaState>();
                var characters = frame.Read(arena.Characters);
                foreach (var player in characters) {
                    // Entries go by join order. In Churn the return is the fourth join, so the newcomer P4 is the fifth.
                    int order = run == "Churn" && player.Id == 4 ? 4 : player.Id - 1;
                    Expect(
                        characters.Read(player).Role == Chosen(order),
                        $"{run}: P{player.Id} plays {characters.Read(player).Role}, not the role chosen before joining."
                    );
                }
                Expect(arena.Phase != Phase.Lobby && characters.Count >= 3, $"{run}: {characters.Count} players, phase {arena.Phase}.");
            }
        };
        var rollback = scenario.Rollback();
        Expect(rollback.Replayed > 0, "Rollback replayed nothing.");
        GD.Print(rollback);
        GD.Print(scenario.Online(Game.Slots)); // a full room
        GD.Print(scenario.Churn(3));
        GD.Print(scenario.LateJoin(3, at: LateJoinTick));
        var replay = scenario.Replay(ProjectSettings.GlobalizePath(ReplayPath));
        Expect(replay.Digest == rollback.Digest, "The replay reached another state than the rollback run.");
        GD.Print(replay);
    }
}
