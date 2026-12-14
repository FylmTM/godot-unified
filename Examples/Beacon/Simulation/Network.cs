using Unified;
using Unified.Net;

namespace Beacon;

public static class Network {
    public const int Port = 32717;

    public static Protocol<Controls> Protocol(Rules rules) {
        rules.Validate();
        const int version = 3;
        StateHash key = default;
        key.Add(version);
        key.AddValue(rules);
        return new Protocol<Controls>(key.Value, Battle.Hz, 2, StateHash.Match);
    }
}
