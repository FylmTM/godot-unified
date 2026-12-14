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
            CheckSave();
            GD.Print("Emberwatch passed. Focus, previews, hands and draw order agree after delay, restart and reload.");
            GetTree().Quit();
        } catch (Exception error) {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckSave() {
        string path = Path.Combine(Path.GetTempPath(), $"emberwatch-{Guid.NewGuid():N}.sav");
        try {
            Restart();
            _delay.ButtonPressed = false;
            Select(0);
            Select(Deck.HandSize);
            Resolve();
            var first = _match.Verified;
            ulong saved = StateHash.Match(_match.Session.Verified);

            _delay.ButtonPressed = true;
            Select(1);
            Select(Deck.HandSize + 1);
            Resolve();
            Bookmark(Key.F5, path);
            _Process(DelaySeconds);
            ulong second = StateHash.Match(_match.Session.Verified);

            // Loading while a third round is pending must discard it and restore the first confirmed round.
            Select(0);
            Resolve();
            Bookmark(Key.F9, path);
            _Process(DelaySeconds);
            if (StateHash.Match(_match.Session.Verified) != saved || _match.Session.Predicted.Tick != 1 || _resolve.Disabled) {
                throw new InvalidOperationException("The saved game included a prediction or retained a pending turn.");
            }
            CheckDeck(first.Left, _match.Verified.Left);
            CheckDeck(first.Right, _match.Verified.Right);
            Select(1);
            Select(Deck.HandSize + 1);
            Resolve();
            _Process(DelaySeconds);
            if (StateHash.Match(_match.Session.Verified) != second) {
                throw new InvalidOperationException("The same choices produced a different turn after loading.");
            }

            File.WriteAllBytes(path, [0]);
            try {
                Load(path);
                throw new InvalidOperationException("Accepted a truncated save.");
            } catch (EndOfStreamException) {
                if (StateHash.Match(_match.Session.Verified) != second) {
                    throw new InvalidOperationException("Failed load replaced the encounter.");
                }
            }
        } finally {
            File.Delete(path);
        }
    }

    private void CheckCommands() {
        ulong initial = StateHash.Match(_match.Session.Verified);
        var state = _match.Verified;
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
        if (StateHash.Match(_match.Session.Verified) != initial) {
            throw new InvalidOperationException("Resolving a preview changed the live encounter.");
        }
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
        if (_match.Session.Predicted.Tick != 1 || _match.Session.Verified.Tick != 0 ||
            _plays[0] != default || _plays[1] != new Play(1, 1)) {
            throw new InvalidOperationException("A pending round accepted a new choice or resolved twice.");
        }
        Restart();
        _Process(DelaySeconds);
        if (_match.Session.Predicted.Tick != 0 || _plays[1] != default || _resolve.Disabled || _delay.Disabled) {
            throw new InvalidOperationException("A delayed choice survived restart.");
        }
    }

    private void CheckMatch(bool delayed) {
        Restart();
        _delay.ButtonPressed = delayed;
        using var clean = Encounter.Start();
        var expected = new List<TickEvent<Outcome>>();
        var actual = new List<TickEvent<Outcome>>();
        clean.Session.Events<Outcome>().Confirmed += expected.Add;
        _match.Session.Events<Outcome>().Confirmed += actual.Add;

        foreach (var (left, right) in new[] { (3, 0), (1, 1), (3, 3), (1, 1) }) {
            Select(left - 1);
            if (right != 0) {
                Select(Deck.HandSize + right - 1);
            }
            int tick = clean.Session.Verified.Tick + 1;
            var preview = clean.Verified;
            var outcome = preview.Resolve(_plays[0], _plays[1]);
            clean.Session.Submit(tick, 0, _plays[0]);
            clean.Session.Submit(tick, 1, _plays[1]);
            clean.Session.Advance();
            Resolve();
            if (delayed && tick == 4 && _match.Predicted.Keep != 0) {
                throw new InvalidOperationException("A missing final strike should predict defeat.");
            }
            _Process(DelaySeconds);
            ulong expectedHash = StateHash.Match(clean.Session.Verified);
            if (StateHash.Match(_match.Session.Verified) != expectedHash || StateHash.Match(_match.Session.Predicted) != expectedHash) {
                throw new InvalidOperationException($"Late delivery changed round {tick}.");
            }
            var state = _match.Verified;
            CheckDeck(preview.Left, state.Left);
            CheckDeck(preview.Right, state.Right);
            if (state.Round != preview.Round || state.Keep != preview.Keep || state.Frost != preview.Frost || outcome != actual[^1].Value) {
                throw new InvalidOperationException($"Preview diverged on round {tick}.");
            }
        }
        Select(0);
        Resolve();
        int replays = delayed ? 3 : 0;
        var final = _match.Verified;
        if (final.Frost != 0 || !_resolve.Disabled || _plays[0] != default ||
            _match.Session.Predicted.Tick != clean.Session.Verified.Tick) {
            throw new InvalidOperationException("The winning strike should end the encounter.");
        }
        if (!actual.SequenceEqual(expected) || _match.Session.ReplayedTicks != replays) {
            throw new InvalidOperationException("The winning strike must confirm once with either delivery schedule.");
        }
    }
}
