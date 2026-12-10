using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Unified.Numerics;

namespace Unified.Sim;

/// <summary>
/// What a game's tick gets: the state, the World, the tick's inputs and commands, its player changes and its event
/// list, with the per-tick helpers (rolls, timers, players, events). The harness makes one per step; systems take it
/// by ref (<c>static void Steer(ref Tick t)</c>).
/// </summary>
public ref struct Tick<TState, TWorld, TInput, THero, TCommand>
    where TState : unmanaged, IGameState<TState, THero, TInput>
    where TWorld : class
    where TInput : unmanaged
    where THero : unmanaged
    where TCommand : unmanaged
{
    /// <summary>The state block.</summary>
    public ref TState State;

    /// <summary>Scratch outside the block, rebuilt by whatever pass needs it.</summary>
    public readonly TWorld World;

    /// <summary>The tick being computed.</summary>
    public readonly uint Number;

    /// <summary>The session's seed.</summary>
    public readonly ulong Seed;

    /// <summary>Seconds per tick.</summary>
    public readonly FP Dt;

    public readonly int TickHz;

    /// <summary>The State's Clock after this tick's advance: what stamps hold.</summary>
    public GameTime Time;

    /// <summary>The Clock stood still this tick.</summary>
    public bool Paused;

    internal readonly ref readonly Inputs<TInput, TCommand> Inputs;
    internal readonly EventList Events;
    internal readonly ZoneClock? Zones;
    internal PlayerChanges Changes;

    internal Tick(ref TState state, TWorld world, uint number, ulong seed, int tickHz,
        ref readonly Inputs<TInput, TCommand> inputs, EventList events, ZoneClock? zones)
    {
        State = ref state;
        World = world;
        Number = number;
        Seed = seed;
        TickHz = tickHz;
        Dt = FP.One / tickHz;
        Inputs = ref inputs;
        Events = events;
        Zones = zones;
        Time = default;
        Paused = false;
        Changes = default;
    }

    // Events

    /// <summary>Emits an event for the view.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void Emit<E>(in E value) where E : unmanaged, IEvent => Events.Add(in value);

    // Keyed rolls

    /// <summary>A roll uniform in [0, n) for this tick, named by purpose, key and index (Rng.RollBelowAt).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint RollBelow<TPurpose>(uint n, TPurpose purpose, ulong key = 0, int index = 0)
        where TPurpose : unmanaged, Enum => Rng.RollBelowAt(Seed, Number, n, purpose, key, index);

    /// <summary>A roll uniform in [0, 1) for this tick, named like RollBelow's.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly FP RollUnit<TPurpose>(TPurpose purpose, ulong key = 0, int index = 0)
        where TPurpose : unmanaged, Enum => Rng.RollUnitAt(Seed, Number, purpose, key, index);

    // Players

    /// <summary>The members new this tick (zeroed data), in slot order.</summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<Player> Joined => ((ReadOnlySpan<Player>)Changes.JoinedBuffer)[..Changes.JoinedCount];

    /// <summary>The player's data (valid while they are away too).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ref THero Data(Player player)
    {
        ref Players<THero, TInput> players = ref TState.PlayersOf(ref State);
        Debug.Assert(players.Known(player));
        return ref players.Data[player.Index];
    }

    /// <summary>The slot the player holds this tick, or -1 when absent.</summary>
    public readonly int SlotOf(Player player) => TState.PlayersOf(ref State).SlotOf(player);

    /// <summary>The players holding a slot this tick.</summary>
    public readonly int PresentCount => TState.PlayersOf(ref State).PresentCount;

    /// <summary>A walk over the present players in slot order: <c>foreach (Player p in t.Present())</c>.</summary>
    public readonly PresentWalk Present() => new(TState.PlayersOf(ref State).Slots);

    /// <summary>The player's input this tick (the default when absent).</summary>
    public readonly TInput Input(Player player)
    {
        int slot = SlotOf(player);
        return slot >= 0 ? Inputs.Input[slot] : default;
    }

    /// <summary>The commands the player sent for this tick, in the order sent (empty when absent).</summary>
    public readonly ReadOnlySpan<TCommand> Commands(Player player)
    {
        int slot = SlotOf(player);
        return slot >= 0 ? Inputs.CommandsOf(slot) : default;
    }

    // Timers

    /// <summary>Starts a timer that ends the ticks nearest <paramref name="seconds"/> from now.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void Start(ref Timer timer, FP seconds) =>
        timer = new Timer { Start = Time, Target = Time + Ticks.Of(seconds, TickHz) };

    /// <summary>Starts a timer that ends <paramref name="count"/> ticks from now.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void StartTicks(ref Timer timer, uint count) =>
        timer = new Timer { Start = Time, Target = Time + count };

    /// <summary>Whether a timer is running this tick.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Running(Timer timer) => timer.RunningAt(Time);

    /// <summary>Whether a timer is done this tick (or was never started).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Done(Timer timer) => timer.DoneAt(Time);

    /// <summary>Whether a timer ends on this tick: true on exactly one tick, never on a paused one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Fired(Timer timer) => timer.Target.Value != 0 && Time == timer.Target && !Paused;

    // Zones

    /// <summary>Times what runs until the scope ends as one of the game's zones: <c>using (t.Zone(Zone.Steer)) { ... }</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly ZoneScope Zone<TZone>(TZone zone) where TZone : unmanaged, Enum =>
        new(Zones, (int)Rng.Bits(zone));

    /// <summary>The walk <see cref="Present"/> starts.</summary>
    public ref struct PresentWalk
    {
        private readonly Span<Player> _slots;
        private int _slot;

        internal PresentWalk(Span<Player> slots)
        {
            _slots = slots;
            _slot = -1;
        }

        public readonly PresentWalk GetEnumerator() => this;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            while (++_slot < _slots.Length)
            {
                if (_slots[_slot].Id != 0) return true;
            }
            return false;
        }

        public readonly Player Current => _slots[_slot];
    }
}
