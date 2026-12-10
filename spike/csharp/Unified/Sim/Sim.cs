using System;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Unified.Sim;

/// <summary>
/// A running simulation of a game: the tick counter, the state block, the World and the ring of saved ticks that a
/// rollback restores from. A save is a copy of the block (a memcpy); a checksum is XXH3-64 over the tick and the
/// block's bytes.
/// </summary>
public sealed class Sim<TGame, TState, TWorld, TInput, THero, TCommand>
    where TGame : struct, IGame<TState, TWorld, TInput, THero, TCommand>
    where TState : unmanaged, IGameState<TState, THero, TInput>
    where TWorld : class
    where TInput : unmanaged
    where THero : unmanaged
    where TCommand : unmanaged
{
    private const int MinRingSize = 10;
    private const int MaxRingSize = 32;

    /// <summary>The state block.</summary>
    public TState State;

    /// <summary>Scratch outside the block.</summary>
    public readonly TWorld World;

    /// <summary>The session's seed.</summary>
    public readonly ulong Seed;

    /// <summary>The tick the state is at.</summary>
    public uint Tick { get; private set; }

    /// <summary>The zone clock steps time zones with (null: none).</summary>
    public ZoneClock? Zones { get; set; }

    private readonly RingSlot[] _ring;
    private readonly XxHash3 _hasher = new();

    private sealed class RingSlot
    {
        public uint Tick;
        public bool Valid; // the slot holds Tick's events
        public bool Saved; // ... and its state
        public TState State;
        public readonly EventList Events = new();
    }

    public Sim(ulong seed)
    {
        Seed = seed;
        World = TGame.CreateWorld();
        _ring = new RingSlot[RingSize];
        for (int i = 0; i < _ring.Length; i++) _ring[i] = new RingSlot();
        Save(); // tick 0, so the first ticks can roll back to the start
    }

    /// <summary>The ring keeps about 250 ms of ticks: 16 at 64 Hz.</summary>
    public static int RingSize => Math.Clamp(TGame.TickHz / 4, MinRingSize, MaxRingSize);

    /// <summary>The deepest rollback the netcode makes: two ticks short of the ring.</summary>
    public static int PredictionWindow => RingSize - 2;

    /// <summary>The bytes each save copies.</summary>
    public static int SaveBytes => Unsafe.SizeOf<TState>();

    /// <summary>
    /// Advances one tick with these inputs and, unless <paramref name="save"/> is false, saves the new state into the
    /// ring. The State's Players are updated first and their join and leave events emitted before the game's.
    /// </summary>
    public void Step(ref readonly Inputs<TInput, TCommand> inputs, bool save = true)
    {
        uint number = Tick + 1;
        RingSlot slot = _ring[number % (uint)_ring.Length];
        slot.Tick = number;
        slot.Valid = true;
        slot.Saved = false;
        slot.Events.Clear();
        var t = new Tick<TState, TWorld, TInput, THero, TCommand>(
            ref State, World, number, Seed, TGame.TickHz, in inputs, slot.Events, Zones);
        ref Clock clock = ref TState.ClockOf(ref State);
        t.Paused = clock.Paused;
        if (!clock.Paused) clock.Time += 1;
        t.Time = clock.Time;
        UpdatePlayers(ref t);
        TGame.Tick(ref t);
        RememberInputs(in inputs);
        Tick = number;
        if (save) Save();
    }

    /// <summary>Saves the current state into its ring slot (keeping that slot's events).</summary>
    public void Save()
    {
        RingSlot slot = _ring[Tick % (uint)_ring.Length];
        slot.State = State;
        slot.Tick = Tick;
        slot.Valid = true;
        slot.Saved = true;
    }

    /// <summary>
    /// Restores the saved state of <paramref name="tick"/>; false, changing nothing, when the ring no longer holds it.
    /// The later ticks leave the ring: they are another timeline's until stepped again.
    /// </summary>
    public bool Restore(uint tick)
    {
        RingSlot slot = _ring[tick % (uint)_ring.Length];
        if (!slot.Saved || slot.Tick != tick) return false;
        State = slot.State;
        Tick = tick;
        foreach (RingSlot later in _ring)
        {
            if (later.Tick > tick)
            {
                later.Valid = false;
                later.Saved = false;
            }
        }
        return true;
    }

    /// <summary>The events the step to <paramref name="tick"/> emitted (empty when the ring no longer holds it).</summary>
    public ReadOnlySpan<RawEvent> EventsAt(uint tick)
    {
        RingSlot slot = _ring[tick % (uint)_ring.Length];
        return slot.Valid && slot.Tick == tick ? slot.Events.Items : default;
    }

    /// <summary>XXH3-64 (seed 0) over the tick (u32, little-endian) and the block's bytes, streamed: no copy.</summary>
    public ulong Checksum()
    {
        Span<byte> tick = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(tick, Tick);
        _hasher.Reset();
        _hasher.Append(tick);
        _hasher.Append(MemoryMarshal.AsBytes(new ReadOnlySpan<TState>(in State)));
        return _hasher.GetCurrentHashAsUInt64();
    }

    // Applies the tick's presence and join records to the State's Players before the game's tick: leaves first (a
    // slot no longer present, or present with another member's join record), then joins in slot order.
    private void UpdatePlayers(ref Tick<TState, TWorld, TInput, THero, TCommand> t)
    {
        ref Players<THero, TInput> players = ref TState.PlayersOf(ref State);
        ref readonly Inputs<TInput, TCommand> inputs = ref t.Inputs;
        ref PlayerChanges changes = ref t.Changes;
        for (int slot = 0; slot < Players<THero, TInput>.Count; slot++)
        {
            Player holder = players.Slots[slot];
            ushort record = inputs.Joins[slot];
            if (holder.Id == 0 || (inputs.IsPresent(slot) && (record == 0 || record == holder.Id))) continue;
            Leave(ref t, ref players, slot);
        }
        for (int slot = 0; slot < Players<THero, TInput>.Count; slot++)
        {
            ushort record = inputs.Joins[slot];
            if (record == 0 || !inputs.IsPresent(slot) || players.Slots[slot].Id != 0) continue;
            int index = -1;
            for (int i = 0; i < Players<THero, TInput>.Count * Players<THero, TInput>.MembersPerSlot; i++)
            {
                if (players.Members[i].Id == record)
                {
                    index = i;
                    break;
                }
            }
            bool returning = index >= 0;
            if (returning)
            {
                byte elsewhere = players.Members[index].Slot;
                if (elsewhere != Players<THero, TInput>.NoSlot) Leave(ref t, ref players, elsewhere);
            }
            else
            {
                index = Entry(ref players, t.Number);
                if (index < 0) continue;
                players.Members[index] = new Member { Id = record };
                players.Data[index] = default;
            }
            ref Member member = ref players.Members[index];
            member.Slot = (byte)slot;
            member.Since = t.Number;
            players.Before[slot] = default;
            var player = new Player((ushort)index, record);
            players.Slots[slot] = player;
            changes.ArrivedBuffer[changes.ArrivedCount++] = player;
            if (!returning) changes.JoinedBuffer[changes.JoinedCount++] = player;
            t.Emit(new EventPlayerJoined { Player = player, Slot = (byte)slot, Returning = returning });
        }
    }

    private static void Leave(ref Tick<TState, TWorld, TInput, THero, TCommand> t, ref Players<THero, TInput> players,
        int slot)
    {
        Player holder = players.Slots[slot];
        ref Member member = ref players.Members[holder.Index];
        member.Slot = Players<THero, TInput>.NoSlot;
        member.Since = t.Number;
        players.Slots[slot] = default;
        t.Changes.LeftBuffer[t.Changes.LeftCount++] = holder;
        t.Emit(new EventPlayerLeft { Player = holder, Slot = (byte)slot });
    }

    // A free member entry, or else the longest-absent member's (not one that left this tick); -1: none.
    private static int Entry(ref Players<THero, TInput> players, uint number)
    {
        int oldest = -1;
        for (int i = 0; i < Players<THero, TInput>.Count * Players<THero, TInput>.MembersPerSlot; i++)
        {
            Member member = players.Members[i];
            if (member.Id == 0) return i;
            if (member.Slot == Players<THero, TInput>.NoSlot && member.Since != number &&
                (oldest < 0 || member.Since < players.Members[oldest].Since))
            {
                oldest = i;
            }
        }
        return oldest;
    }

    // After the tick: each slot's input becomes its Before for the next (zero for a slot nobody holds).
    private void RememberInputs(ref readonly Inputs<TInput, TCommand> inputs)
    {
        ref Players<THero, TInput> players = ref TState.PlayersOf(ref State);
        for (int slot = 0; slot < Players<THero, TInput>.Count; slot++)
        {
            players.Before[slot] = players.Slots[slot].Id != 0 ? inputs.Input[slot] : default;
        }
    }
}
