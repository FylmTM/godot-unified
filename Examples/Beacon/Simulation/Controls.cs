using Unified;
using Unified.Net;

namespace Beacon;

[Flags]
public enum Buttons : byte {
    None = 0,
    Dash = 1,
    Pulse = 2
}

public readonly record struct Controls(sbyte X, sbyte Z, Buttons Pressed = Buttons.None) : IGameInput<Controls> {
    public static int Size => 3;

    public void Encode(Span<byte> destination) {
        destination[0] = unchecked((byte)X);
        destination[1] = unchecked((byte)Z);
        destination[2] = (byte)Pressed;
    }

    public static Controls Decode(ReadOnlySpan<byte> source) {
        var input = new Controls(unchecked((sbyte)source[0]), unchecked((sbyte)source[1]), (Buttons)source[2]);
        if (input.X is < -1 or > 1 || input.Z is < -1 or > 1 || (input.Pressed & ~(Buttons.Dash | Buttons.Pulse)) != 0) {
            throw new InvalidDataException("Unknown movement or action.");
        }
        return input;
    }

    public static Controls Companion(int tick, PlayerRef player) {
        // Patrol opposite sides of the crystal. Every third turn starts with a dash.
        const int stride = Battle.Hz / 2;
        var phase = ((tick - 1) / stride + (player.Id - 1) * 2) % 4;
        var action = tick % (stride * 3) == 1 ? Buttons.Dash : Buttons.None;
        if (tick % Battle.PulseCooldown == Battle.Hz) {
            action |= Buttons.Pulse;
        }
        return phase switch {
            0 => new Controls(1, 0, action),
            1 => new Controls(0, 1, action),
            2 => new Controls(-1, 0, action),
            _ => new Controls(0, -1, action)
        };
    }
}
