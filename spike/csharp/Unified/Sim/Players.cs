using System;
using System.Runtime.InteropServices;

namespace Unified.Sim;

/// <summary>
/// A session member: Index is its entry in <see cref="Players{THero, TInput}.Members"/>, Id the member id the relay
/// gave the person. The default is nobody.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct Player : IEquatable<Player>
{
    public readonly ushort Index;
    public readonly ushort Id;

    public Player(ushort index, ushort id)
    {
        Index = index;
        Id = id;
    }

    /// <summary>A key unique among a session's players (0: nobody).</summary>
    public ulong Key => Id != 0 ? (ulong)Id << 16 | Index : 0;

    public bool Equals(Player other) => Index == other.Index && Id == other.Id;

    public override bool Equals(object? obj) => obj is Player other && Equals(other);

    public override int GetHashCode() => Index | Id << 16;

    public static bool operator ==(Player a, Player b) => a.Equals(b);

    public static bool operator !=(Player a, Player b) => !a.Equals(b);
}

/// <summary>One entry of the member table: Id 0 is a free entry.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Member
{
    public ushort Id;

    /// <summary><see cref="Players{THero, TInput}.NoSlot"/> while absent.</summary>
    public byte Slot;

    private byte _pad;

    /// <summary>The tick of the member's last join or leave.</summary>
    public uint Since;
}

/// <summary>
/// Who is in the session, in the State: the member table (two entries per slot, so someone who leaves and comes back
/// keeps their data), who holds each slot, each slot's input of the tick before, and the game's per-player data by
/// member index. The spike fixes the slot count at <see cref="Count"/>; the library would make it a parameter.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Players<THero, TInput>
    where THero : unmanaged
    where TInput : unmanaged
{
    /// <summary>Input slots: the most players in the game at once.</summary>
    public const int Count = 4;

    /// <summary>Member entries per slot.</summary>
    public const int MembersPerSlot = 2;

    /// <summary>A member's Slot while absent.</summary>
    public const byte NoSlot = 0xFF;

    public Inline8<Member> Members;
    public Inline4<Player> Slots;
    public Inline4<TInput> Before;
    public Inline8<THero> Data;

    /// <summary>Whether the handle names a member the table still holds.</summary>
    public readonly bool Known(Player player) =>
        player.Id != 0 && player.Index < Count * MembersPerSlot && Members[player.Index].Id == player.Id;

    /// <summary>The slot the player holds, or -1 when absent or unknown.</summary>
    public readonly int SlotOf(Player player) =>
        Known(player) && Members[player.Index].Slot != NoSlot ? Members[player.Index].Slot : -1;

    /// <summary>The players holding a slot.</summary>
    public readonly int PresentCount
    {
        get
        {
            int count = 0;
            for (int slot = 0; slot < Count; slot++)
            {
                if (Slots[slot].Id != 0) count++;
            }
            return count;
        }
    }
}

/// <summary>A tick's changes to the State's Players: who arrived (new or back) and who of them is new, in slot order.</summary>
public struct PlayerChanges
{
    internal Inline4<Player> ArrivedBuffer;
    internal Inline4<Player> JoinedBuffer;
    internal Inline4<Player> LeftBuffer;
    internal int ArrivedCount, JoinedCount, LeftCount;
}
