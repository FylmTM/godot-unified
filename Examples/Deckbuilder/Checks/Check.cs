using Godot;
using Unified;

namespace Deckbuilder;

public partial class Main {
    private void Check() {
        try {
            CheckCommands();
            CheckRestartDuringDelay();
            CheckMatch(delayed: false);
            CheckMatch(delayed: true);
            GD.Print("Emberwatch passed. Restart, focus, previews, hands and draw order agree with and without delay.");
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckCommands() {
        var state = _session.Verified.Singleton<Encounter>();
        var first = state.Resolve(new Play(1, 1), new Play(1, 2));
        if (first.Right != ActionResult.OutOfFocus || state.Right[1] != Card.Forge) {
            throw new InvalidOperationException("P2 must keep the unaffordable card.");
        }
        var second = state.Resolve(new Play(2, 3), new Play(2, 2));
        if (second.Left != ActionResult.OutOfFocus || second.Right != ActionResult.Played) {
            throw new InvalidOperationException("P2 spends first on even rounds.");
        }
        var before = state;
        var invalid = state.Resolve(new Play(2, 1), new Play(3, Deck.HandSize + 1));
        if (invalid.Left != ActionResult.Invalid || invalid.Right != ActionResult.Invalid || invalid.Focus != Encounter.Focus) {
            throw new InvalidOperationException("Invalid slots and stale rounds must spend nothing.");
        }
        CheckDeck(before.Left, state.Left);
        CheckDeck(before.Right, state.Right);
    }

    private static void CheckDeck(Deck expected, Deck actual) {
        for (int i = 0; i < Deck.HandSize; i++) {
            if (expected[i] != actual[i]) {
                throw new InvalidOperationException($"Card in slot {i + 1} differs.");
            }
        }
        // Walk both draw piles on copies. Comparing only the current hand misses a shifted draw cursor.
        for (int i = Deck.HandSize; i < Deck.Size; i++) {
            if (expected.Next != actual.Next) {
                throw new InvalidOperationException("Draw order changed.");
            }
            expected.Refill(0);
            actual.Refill(0);
        }
    }

    private void CheckRestartDuringDelay() {
        Select(0);
        Select(0);
        Select(Deck.HandSize);
        Resolve();
        _Process(DelaySeconds / 2);
        Select(Deck.HandSize + 1);
        Resolve();
        if (_session.Predicted.Tick != 1 || _session.Verified.Tick != 0 || _plays[0] != default || _plays[1] != new Play(1, 1)) {
            throw new InvalidOperationException("A pending round accepted a new choice or resolved twice.");
        }
        Restart();
        _Process(DelaySeconds);
        if (_session.Predicted.Tick != 0 || _plays[1] != default || _resolve.Disabled || _delay.Disabled) {
            throw new InvalidOperationException("A delayed choice survived restart.");
        }
    }

    private void CheckMatch(bool delayed) {
        Restart();
        _delay.ButtonPressed = delayed;
        using var clean = Encounter.Start();
        var expected = new List<TickEvent<Outcome>>();
        var actual = new List<TickEvent<Outcome>>();
        clean.Confirmed += expected.Add;
        _session.Confirmed += actual.Add;

        foreach (var (left, right) in new[] { (3, 0), (1, 1), (3, 3), (1, 1) }) {
            Select(left - 1);
            if (right != 0) {
                Select(Deck.HandSize + right - 1);
            }
            int tick = clean.Verified.Tick + 1;
            var preview = clean.Verified.Singleton<Encounter>();
            var outcome = preview.Resolve(_plays[0], _plays[1]);
            clean.Submit(tick, 0, _plays[0]);
            clean.Submit(tick, 1, _plays[1]);
            clean.Advance();
            Resolve();
            if (delayed && tick == 4 && _session.Predicted.Singleton<Encounter>().Keep != 0) {
                throw new InvalidOperationException("A missing final strike should predict defeat.");
            }
            _Process(DelaySeconds);
            var state = _session.Verified.Singleton<Encounter>();
            CheckDeck(preview.Left, state.Left);
            CheckDeck(preview.Right, state.Right);
            if (state.Round != preview.Round || state.Keep != preview.Keep || state.Frost != preview.Frost || outcome != actual[^1].Value) {
                throw new InvalidOperationException($"Preview diverged on round {tick}.");
            }
        }
        Select(0);
        Resolve();
        int replays = delayed ? 3 : 0;
        var final = _session.Verified.Singleton<Encounter>();
        if (final.Frost != 0 || !_resolve.Disabled || _session.Predicted.Tick != clean.Verified.Tick || _plays[0] != default) {
            throw new InvalidOperationException("The winning strike should end the encounter.");
        }
        if (!actual.SequenceEqual(expected) || _session.ReplayedTicks != replays) {
            throw new InvalidOperationException("The winning strike must confirm once with either delivery schedule.");
        }
    }
}
