using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;
using Host = Unified.Godot.GameHost<Drift.RaceState, Drift.Drive, Drift.Crossing>;

namespace Drift;

public partial class Main {
    private static Drive Script(int tick, int controller) {
        int phase = (tick + controller * 27) % 144;
        int steer = phase < 45 ? 1 : phase is >= 86 and < 101 ? -1 : 0;
        return new Drive(steer, phase is >= 12 and < 67);
    }

    private static ulong Digest(Host game) => StateHash.Match(game.Frames(0).Verified);

    private void Check() {
        static Drive Sample(int tick, PlayerRef player) => Script(tick, player.Id - 1);
        using var baseline = Race.Start().Local(Race.Hz, Sample, finished: Race.Finished);
        using var late = Race.Start().Local(Race.Hz, Sample, delayTicks: 6, delayedSlot: 1, finished: Race.Finished);
        int wins = 0;
        late.Confirmed += notice => wins += notice.Value.Lap == Race.Laps ? 1 : 0;
        using var history = new MemoryStream();
        bool boost = false;
        using (late.RecordLocal(history, Race.Protocol())) {
            for (int i = 0; i < 90 * Race.Hz && !late.Finished; i++) {
                baseline.Tick();
                late.Tick();
                var cars = baseline.Frames(0).Verified.Read(baseline.Verified.Cars);
                foreach (var id in cars) {
                    ref readonly var car = ref cars.Read(id);
                    boost |= car.Boost > 0;
                    if (Fix.Abs(car.Lane) > Race.Rail || car.Distance < 0) {
                        throw new InvalidOperationException("A car left the course.");
                    }
                }
            }
        }
        ulong expected = Digest(baseline);
        if (!late.Finished || !baseline.Finished || wins != 1 || !boost || late.ReplayedTicks == 0 || Digest(late) != expected) {
            throw new InvalidOperationException("Delayed steering changed the result.");
        }
        CheckReplay(history, expected);
        CheckParty(2, RoomTransport.Tcp, expected);
        CheckParty(1, RoomTransport.Datagram, expected);

        using var solo = new InputEventKey { Keycode = Key.Enter, Pressed = true };
        using var menu = new InputEventKey { Keycode = Key.Escape, Pressed = true };
        using var pair = new InputEventKey { Keycode = Key.Tab, Pressed = true };
        _UnhandledInput(solo);
        for (int tick = 0; tick < Race.Countdown + 10; tick++) {
            _PhysicsProcess(1d / Race.Hz);
        }
        if (_lobby || _game.VerifiedTick <= Race.Countdown) {
            throw new InvalidOperationException("Solo race did not start.");
        }
        _UnhandledInput(menu);
        _UnhandledInput(pair);
        if (_lobby || _drivers != 2 || _game.VerifiedTick != 0) {
            throw new InvalidOperationException("Two-player restart did not reset the race.");
        }
        GD.Print($"Drift passed. TCP and UDP, {late.ReplayedTicks} replayed ticks, finish={late.VerifiedTick} digest={expected:x16}");
    }

    private static void CheckReplay(MemoryStream history, ulong expected) {
        history.Position = 0;
        var replay = new Playback<Drive>(history, Race.Protocol());
        using var game = Race.Start();
        while (replay.Step(game.Session)) { }
        if (StateHash.Match(game.Session.Verified) != expected) {
            throw new InvalidOperationException("Recording diverged.");
        }
    }

    private static void CheckParty(int hostDrivers, RoomTransport transport, ulong expected) {
        var listen = new GameLaunch(PlayMode.Listen, "127.0.0.1", 0, transport);
        using var host = Open(listen, hostDrivers, Script);
        using var history = new MemoryStream();
        long deadline = System.Environment.TickCount64 + 10000;
        using (host.RecordRoom(history)) {
            while (host.LocalPlayers.IsEmpty && System.Environment.TickCount64 < deadline) {
                host.Tick();
            }
            var join = listen with { Mode = PlayMode.Online, Port = host.ListeningPort };
            int joining = Race.Drivers - hostDrivers;
            using var guest = Open(join, joining, (tick, index) => Script(tick, index + hostDrivers));
            while ((!host.Finished || !guest.Finished) && System.Environment.TickCount64 < deadline) {
                host.Tick();
                guest.Tick();
            }
            if (!host.Finished || !guest.Finished || host.LocalPlayers.Length != hostDrivers || guest.LocalPlayers.Length != joining ||
                Digest(host) != expected || Digest(guest) != expected) {
                throw new InvalidOperationException($"{transport} party diverged at {host.VerifiedTick}/{guest.VerifiedTick}.");
            }
        }
        CheckReplay(history, expected);
    }
}
