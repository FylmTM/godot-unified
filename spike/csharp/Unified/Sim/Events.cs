using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unified.Numerics;

namespace Unified.Sim;

/// <summary>
/// An event a tick tells the view (a shot, a hit, a pickup): a plain struct with a kind. Events are kept per tick in
/// the ring as kind + bytes and emitted again when a tick is re-simulated; not state, not hashed. Kinds 0 and 1 are
/// the library's (joins and leaves); a game numbers its own from <see cref="FirstGameKind"/>.
/// </summary>
public interface IEvent
{
    /// <summary>The first kind a game's own events may use.</summary>
    public const byte FirstGameKind = 2;

    static abstract byte Kind { get; }
}

/// <summary>A point in sim units (2D games: Z is 0).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Position
{
    public FP X, Y, Z;

    /// <summary>A point on a 2D game's plane: (x, y, 0).</summary>
    public static Position Of(FPVector2 point) => new() { X = point.X, Y = point.Y };
}

/// <summary>A member joined a slot (Returning: they were here before and keep their handle and data).</summary>
public struct EventPlayerJoined : IEvent
{
    public static byte Kind => 0;
    public Player Player;
    public byte Slot;
    public bool Returning;
}

/// <summary>A member left a slot.</summary>
public struct EventPlayerLeft : IEvent
{
    public static byte Kind => 1;
    public Player Player;
    public byte Slot;
}

/// <summary>One event of a tick: its kind and its struct's bytes.</summary>
public struct RawEvent
{
    /// <summary>The most bytes an event's struct may have.</summary>
    public const int MaxSize = 64;

    public byte Kind;
    public byte Size;
    public Inline64<byte> Data;

    /// <summary>The event as its type (the caller has checked Kind).</summary>
    public readonly E As<E>() where E : unmanaged, IEvent
    {
        Debug.Assert(Kind == E.Kind && Size == Unsafe.SizeOf<E>());
        return Unsafe.ReadUnaligned<E>(in Data[0]);
    }
}

/// <summary>A tick's events in emission order: grows to the most a tick emits, then never allocates again.</summary>
public sealed class EventList
{
    private RawEvent[] _items = new RawEvent[64];

    public int Count { get; private set; }

    /// <summary>The events, in emission order.</summary>
    public ReadOnlySpan<RawEvent> Items => _items.AsSpan(0, Count);

    public void Clear() => Count = 0;

    /// <summary>Appends an event.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add<E>(in E value) where E : unmanaged, IEvent
    {
        Debug.Assert(Unsafe.SizeOf<E>() <= RawEvent.MaxSize);
        if (Count == _items.Length) Array.Resize(ref _items, _items.Length * 2);
        ref RawEvent raw = ref _items[Count++];
        raw.Kind = E.Kind;
        raw.Size = (byte)Unsafe.SizeOf<E>();
        Unsafe.WriteUnaligned(ref raw.Data[0], value);
    }
}
