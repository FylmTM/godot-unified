using Unified;

namespace Survivor.View;

/// <summary>
/// Plays a match directly through its session, every input on time, with the roster in the check's hands. Put a
/// player in a seat to join them, clear it to make them leave.
/// </summary>
internal sealed class Driver : IDisposable {
    public static readonly PlayerRef P1 = new(1), P2 = new(2), P3 = new(3), P4 = new(4);

    public readonly Match<ArenaState, Controls> Match;
    public readonly PlayerRef[] Seats = new PlayerRef[Game.Slots];
    public Func<int, PlayerRef, Controls> Play = Game.Bot;

    public Driver(Match<ArenaState, Controls> match, params PlayerRef[] players) {
        Match = match;
        // Every tick runs twice from its checkpoint, so state kept outside the frame fails the check that touched it.
        Match.Session.VerifyRollback = true;
        players.CopyTo(Seats, 0);
    }

    public Session<Controls> Session => Match.Session;
    public ReadOnlyFrame Frame => Match.Session.Verified;
    public ref readonly ArenaState State => ref Match.Verified;
    public int Tick => Frame.Tick;

    public Character Character(PlayerRef player) => Frame.Read(State.Characters).Read(player);

    public void Step(int ticks = 1) {
        for (int i = 0; i < ticks; i++) {
            int tick = Tick + 1;
            for (int slot = 0; slot < Seats.Length; slot++) {
                var player = Seats[slot];
                Session.Submit(tick, slot, player, player == default ? default : Play(tick, player));
            }
            Session.Advance();
        }
    }

    /// <summary>Step at least once and until the condition holds, or fail naming what was awaited.</summary>
    public void Until(Func<bool> done, int limit, string awaited) {
        int steps = 0;
        do {
            Step();
        } while (++steps < limit && !done());
        if (!done()) {
            throw new InvalidOperationException($"No {awaited} within {limit} ticks, at tick {Tick} in phase {State.Phase}.");
        }
    }

    public void Dispose() => Match.Dispose();
}
