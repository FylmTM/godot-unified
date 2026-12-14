using System.Net;
using Godot;
using Unified;
using Unified.Godot;
using Unified.Net;

namespace Playground;

public partial class Main {
    private bool _bot;

    private GameHost<PlaygroundState, Shot, Hit> Open(Scene scene) {
        var args = OS.GetCmdlineUserArgs();
        _bot = args.Contains("--bot");
        var protocol = Simulation.Protocol(scene, level: _level);
        var play = new GameLaunch(PlayMode.Local, "127.0.0.1", 32718).WithArguments(args);
        static bool Finished(PlaygroundState state) => state.Tick >= Simulation.OnlineTicks;
        var match = Simulation.Create(scene, play.Mode == PlayMode.Local ? 1 : protocol.Slots, _level);
        return play.Mode switch {
            PlayMode.Listen => match.Listen(
                protocol,
                Sample,
                new IPEndPoint(IPAddress.Parse(play.Host), play.Port),
                Finished,
                new RoomOptions { Transport = play.Transport }
            ),
            PlayMode.Online => match.Join(protocol, Sample, play.Host, play.Port, play.Ticket, Finished, play.Transport),
            PlayMode.Watch => match.Watch(protocol, play.Host, play.Port, Finished, play.Transport),
            PlayMode.Replay => match.Replay(protocol, play.ReplayPath),
            _ => match.Local(Simulation.Hz, Sample, Delay, delayWhen: input => _delay && (input.Launch || input.Return))
        };
    }

    private Shot Sample(int tick, PlayerRef player) {
        if (_scene == Scene.Course) {
            if (_bot) {
                return Course.Bot(tick);
            }
            static int Held(Key physical, Key arrow) => Input.IsPhysicalKeyPressed(physical) || Input.IsKeyPressed(arrow) ? 1 : 0;
            int x = Held(Key.D, Key.Right) - Held(Key.A, Key.Left);
            int z = Held(Key.S, Key.Down) - Held(Key.W, Key.Up);
            return new Shot(_launch, x, z, _return);
        }
        const int interval = 2 * Simulation.Hz;
        const int stagger = Simulation.Hz / 2;
        return new Shot(_bot ? tick % interval == player.Id * stagger : _launch);
    }

    private void Fail(Exception error) {
        ProcessMode = ProcessModeEnum.Disabled;
        GD.PushError(error.ToString());
        GetTree().Quit(1);
    }
}
