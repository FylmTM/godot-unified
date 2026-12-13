using System.Runtime.CompilerServices;
using Unified;

namespace Deckbuilder;

internal enum Card { Ember, Ward, Flare, Forge, Inferno }
internal enum ActionResult { Pass, Played, OutOfFocus, Invalid }

// Zero means pass, including the default input. Hand slots in commands are one-based.
internal readonly record struct Play(int Round, int Slot);
internal readonly record struct Outcome(ActionResult Left, ActionResult Right, int Focus, int Strike, int Guard, int Lost);

[InlineArray(Deck.Size)]
internal struct Cards {
    private Card _first;
}

internal struct Deck {
    public const int HandSize = 3;
    public const int Size = 6;
    private Cards _cards;
    private int _draw = HandSize;

    public Deck(params ReadOnlySpan<Card> cards) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(cards.Length, Size);
        cards.CopyTo(_cards);
    }

    public readonly Card this[int index] => _cards[index];
    public readonly Card Next => _cards[_draw];

    public void Refill(int index) {
        // The played card goes to the back of the draw pile.
        (_cards[index], _cards[_draw]) = (_cards[_draw], _cards[index]);
        _draw = _draw == Size - 1 ? HandSize : _draw + 1;
    }
}

internal struct Encounter {
    public const int Focus = 3;
    public const int MaxKeep = 14;
    public const int MaxFrost = 30;

    public int Round;
    public int Keep;
    public int Frost;
    public Deck Left;
    public Deck Right;

    public readonly int Incoming => Round + 3;
    public readonly bool Finished => Keep == 0 || Frost == 0;
    public readonly bool LeftFirst => Round % 2 == 1;

    public static (int Cost, int Strike, int Guard) Stats(Card card) => card switch {
        Card.Ember => (1, 3, 0),
        Card.Ward => (1, 0, 4),
        Card.Flare => (2, 6, 0),
        Card.Forge => (2, 4, 3),
        Card.Inferno => (3, 10, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(card))
    };

    private ActionResult Apply(Play play, ref Deck deck, ref int focus, ref int strike, ref int guard) {
        if (play.Slot == 0) {
            return ActionResult.Pass;
        }
        if (play.Round != Round || play.Slot is < 1 or > Deck.HandSize) {
            return ActionResult.Invalid;
        }
        var stats = Stats(deck[play.Slot - 1]);
        if (stats.Cost > focus) {
            return ActionResult.OutOfFocus;
        }
        focus -= stats.Cost;
        strike += stats.Strike;
        guard += stats.Guard;
        deck.Refill(play.Slot - 1);
        return ActionResult.Played;
    }

    public Outcome Resolve(Play left, Play right) {
        int focus = Focus, strike = 0, guard = 0;
        ActionResult a, b;
        if (LeftFirst) {
            a = Apply(left, ref Left, ref focus, ref strike, ref guard);
            b = Apply(right, ref Right, ref focus, ref strike, ref guard);
        } else {
            b = Apply(right, ref Right, ref focus, ref strike, ref guard);
            a = Apply(left, ref Left, ref focus, ref strike, ref guard);
        }
        Frost = Math.Max(0, Frost - strike);
        int lost = Frost == 0 ? 0 : Math.Clamp(Incoming - guard, 0, Keep);
        Keep -= lost;
        Round++;
        return new Outcome(a, b, focus, strike, guard, lost);
    }

    public static Session<Play, Outcome> Start() => new(2, Initialize, Update, predict: static _ => default);

    private static void Initialize(Frame frame) {
        frame.Add(frame.Create(), new Encounter {
            Round = 1,
            Keep = MaxKeep,
            Frost = MaxFrost,
            Left = new Deck(Card.Flare, Card.Ward, Card.Inferno, Card.Forge, Card.Ember, Card.Ward),
            Right = new Deck(Card.Ember, Card.Forge, Card.Ward, Card.Flare, Card.Inferno, Card.Ember)
        });
    }

    private static void Update(Frame<Play, Outcome> frame) {
        foreach (var entity in frame.Query().With<Encounter>()) {
            ref var state = ref frame.Edit<Encounter>(entity);
            if (!state.Finished) {
                frame.Emit(state.Resolve(frame.Input(0), frame.Input(1)));
            }
        }
    }

    public static Encounter Read(ReadOnlyFrame frame) {
        foreach (var entity in frame.Query().With<Encounter>()) {
            return frame.Read<Encounter>(entity);
        }
        throw new InvalidOperationException("No encounter in this frame.");
    }
}
