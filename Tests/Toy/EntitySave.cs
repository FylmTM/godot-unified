using Unified;
using Unified.Net;
using static Unified.Tests.Assertions;

namespace Toy;

internal static partial class NetworkChecks {
    private record struct Team(Entity First, Entity Middle, Entity Last, Table<int> Scores);
    private record struct Shield(bool Enabled, int Strength);

    private static Match<Team, Tap, int> Arena(bool reserve = true) => new([First, Second], game => {
        var world = game.Frame;
        world.Reserve<Counter>(192);
        if (reserve) {
            world.Reserve<Shield>(192);
        }
        game.State.Scores = game.CreateTable<int>(16);
        for (int i = 0; i < 130; i++) {
            var member = world.Create();
            world.Add(member, new Counter(i));
            if (i == 0) {
                game.State.First = member;
            } else if (i == 65) {
                game.State.Middle = member;
            }
            game.State.Last = member;
        }
    }, game => {
        var world = game.Frame;
        if (game.Tick == 1) {
            world.Destroy(game.State.First);
            world.Destroy(game.State.Middle);
            world.Add(game.State.Last, new Shield(true, 12));
        } else if (game.Tick <= 3) {
            var member = world.Create();
            game.State.Last = member;
            world.Add(member, new Counter(game.Input(0).Power));
        }
        var scores = game.Edit(game.State.Scores);
        scores.Add(game.Input(0).Power);
        game.Emit(game.Tick);
    });

    private static void CapacityBoundary() {
        using var match = new Match<int, Tap, int>(2, game => {
            game.Frame.Reserve<Counter>(1);
            game.Frame.Add<Counter>(game.Frame.Create());
        }, game => game.Frame.Add<Counter>(game.Frame.Create()));
        var session = match.Session;
        Check(session.Advance());
        Snapshot.Save(Stream.Null, session, Rules);
        session.Submit(1, 0, default);
        session.Submit(1, 1, default);
        session.Reconcile();
        Check(session.Verified.Tick == 1);
        Throws<InvalidOperationException>(() => Snapshot.Save(Stream.Null, session, Rules));
    }

    private static void EntitySave() {
        CapacityBoundary();
        static void Step(Session<Tap, int> session, int tick) {
            session.Submit(tick, 0, First, new Tap(2));
            session.Submit(tick, 1, Second, default);
            session.Advance();
        }
        using var original = Arena();
        using var loaded = Arena();
        Step(original.Session, 1);
        Check(original.Session.Advance()); // The extra predicted spawn must stay out of the save.
        using var save = new MemoryStream();
        Snapshot.Save(save, original.Session, Rules);
        byte[] bytes = save.ToArray();
        using var different = Arena(reserve: false);
        Throws<InvalidDataException>(() => Snapshot.Load(new MemoryStream(bytes), different.Session, Rules));
        Step(different.Session, 1);
        Throws<InvalidOperationException>(() => Snapshot.Save(Stream.Null, different.Session, Rules));
        foreach (int tail in new[] { 1, 10, 17, 25, 50, 165, 575, 800 }) {
            byte[] corrupt = (byte[])bytes.Clone();
            corrupt[^tail] ^= 0x80;
            Throws<InvalidDataException>(() => Snapshot.Load(new MemoryStream(corrupt), loaded.Session, Rules));
            Check(loaded.Session.Verified.Tick == 0);
        }
        save.Position = 0;
        Snapshot.Load(save, loaded.Session, Rules);
        Check(Digest(original.Session.Verified) == Digest(loaded.Session.Verified));
        Check(loaded.Session.Verified.Read<Shield>(loaded.Verified.Last) == new Shield(true, 12));
        for (int tick = 2; tick <= 3; tick++) {
            Step(original.Session, tick);
            Step(loaded.Session, tick);
            Check(loaded.Verified.Last == new Entity(tick == 2 ? 65 : 0, 2));
            Check(Digest(original.Session.Verified) == Digest(loaded.Session.Verified));
        }
    }

    private static void JoinWithEntities(RoomTransport transport, bool tinyImage = false) {
        using var referee = Arena();
        using var player = Arena();
        using var viewer = Arena();
        var options = new RoomOptions {
            MinimumPlayers = 1,
            Transport = transport,
            SnapshotBytes = tinyImage ? 90 : 8192,
            HistoryBytes = tinyImage ? 1024 : 0
        };
        using var room = new LocalServer<Tap, int>(referee.Session, Rules, options: options);
        using var a = new LocalClient<Tap, int>(player.Session, Rules, transport: transport);
        using var b = new LocalClient<Tap, int>(viewer.Session, Rules, transport: transport);
        void Drive() {
            room.Pump();
            room.Step();
            a.Pump();
        }
        a.Connect(room.Port);
        Until(() => a.Connected, Drive);
        Check(a.Advance(new Tap(1)));
        Until(() => player.Session.Verified.Tick == 1, Drive);
        Check(room.CanWatch);
        int effects = 0;
        viewer.Session.Confirmed += _ => effects++;
        b.Watch("127.0.0.1", room.Port);
        Until(() => b.Connected, () => { Drive(); b.Pump(); });
        Check(effects == 0 && Digest(referee.Session.Verified) == Digest(viewer.Session.Verified));
        Check(a.Advance(new Tap(3)));
        Until(() => viewer.Session.Verified.Tick == 2, () => { Drive(); b.Pump(); });
        Check(effects == 1 && viewer.Verified.Last == new Entity(65, 2));
    }
}
