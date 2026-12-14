using Unified;

namespace Beacon;

[Flags]
public enum Buttons : byte {
    None = 0,
    Dash = 1,
    Pulse = 2
}

[GameInput]
public readonly partial record struct Controls(
    [InputRange(-1, 1)] sbyte X,
    [InputRange(-1, 1)] sbyte Z,
    [OneShot] Buttons Pressed = Buttons.None
) {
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
