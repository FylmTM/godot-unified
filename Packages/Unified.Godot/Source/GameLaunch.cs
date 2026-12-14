using Unified.Net;

namespace Unified.Godot;

/// <summary>Optional command-line overrides for the scene's play settings. Never save tickets in scenes.</summary>
public readonly record struct GameLaunch(
    PlayMode Mode,
    string Host,
    int Port,
    RoomTransport Transport = RoomTransport.Tcp,
    string ReplayPath = "",
    Guid Ticket = default
) {
    public GameLaunch WithArguments(string[] args) {
        string? Value(string flag) {
            int index = Array.IndexOf(args, flag);
            if (index < 0) {
                return null;
            }
            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal)) {
                throw new ArgumentException($"Missing value for {flag}.");
            }
            return args[index + 1];
        }

        if (args.Count(arg => arg is "--listen" or "--join" or "--watch" or "--replay") > 1) {
            throw new ArgumentException("Choose only one of --listen, --join, --watch or --replay.");
        }
        var launch = this;
        if (Value("--listen") is { } listen) {
            launch = this with { Mode = PlayMode.Listen, Port = int.Parse(listen) };
        } else if (Value("--join") is { } join) {
            launch = this with { Mode = PlayMode.Online, Port = int.Parse(join) };
        } else if (Value("--watch") is { } watch) {
            launch = this with { Mode = PlayMode.Watch, Port = int.Parse(watch) };
        } else if (Value("--replay") is { } path) {
            launch = this with { Mode = PlayMode.Replay, ReplayPath = path };
        }
        if (launch.Mode is PlayMode.Listen or PlayMode.Online or PlayMode.Watch && launch.Port is < 1 or > 65535) {
            throw new ArgumentOutOfRangeException(nameof(Port), "Use a port between 1 and 65535.");
        }
        return launch with {
            Host = Value("--host") ?? Host,
            Ticket = Value("--ticket") is { } ticket ? Guid.Parse(ticket) : Ticket,
            Transport = args.Contains("--udp") ? RoomTransport.Datagram : Transport
        };
    }
}
