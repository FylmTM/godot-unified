using Godot;
using Unified;

namespace Deckbuilder;

public partial class Main {
    private void Check() {
        try {
            CheckCommands();
            CheckMatch();
            GD.Print("Emberwatch passed. Pass, stale choice, shared focus, previews and a late winning card agree.");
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
        var invalid = state.Resolve(new Play(2, 1), new Play(3, 4));
        if (invalid.Left != ActionResult.Invalid || invalid.Right != ActionResult.Invalid || invalid.Focus != 3) {
            throw new InvalidOperationException("Invalid slots and stale rounds must spend nothing.");
        }
    }

    private void CheckMatch() {
        using var clean = Encounter.Start();
        var expected = new List<TickEvent<Outcome>>();
        var actual = new List<TickEvent<Outcome>>();
        clean.Confirmed += expected.Add;
        _session.Confirmed += actual.Add;

        foreach (var (left, right) in new[] { (3, 0), (1, 1), (3, 3), (1, 1) }) {
            Select(left - 1);
            if (right != 0) {
                Select(right + 2);
            }
            int tick = clean.Verified.Tick + 1;
            var preview = clean.Verified.Singleton<Encounter>();
            var outcome = preview.Resolve(_plays[0], _plays[1]);
            clean.Submit(tick, 0, _plays[0]);
            clean.Submit(tick, 1, _plays[1]);
            clean.Advance();
            Resolve();
            if (tick == 4 && _session.Predicted.Singleton<Encounter>().Keep != 0) {
                throw new InvalidOperationException("A missing final strike should predict defeat.");
            }
            _Process(1);
            var state = _session.Verified.Singleton<Encounter>();
            if (state.Keep != preview.Keep || state.Frost != preview.Frost || outcome != actual[^1].Value) {
                throw new InvalidOperationException($"Preview diverged on round {tick}.");
            }
        }
        if (_session.Verified.Singleton<Encounter>().Frost != 0 || !actual.SequenceEqual(expected) || _session.ReplayedTicks != 3) {
            throw new InvalidOperationException("The late winning strike failed to correct the encounter.");
        }
    }
}
