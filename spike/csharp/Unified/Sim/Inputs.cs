using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Unified.Sim;

/// <summary>
/// One tick's inputs, as every peer has them: who is present in each slot (with a join record where a member arrives),
/// each slot's Input, and the commands sent for the tick, ordered by slot.
/// </summary>
public struct Inputs<TInput, TCommand>
    where TInput : unmanaged
    where TCommand : unmanaged
{
    /// <summary>The most commands one tick carries.</summary>
    public const int MaxCommands = 16;

    /// <summary>A bit per slot present this tick.</summary>
    public uint Present;

    public Inline4<TInput> Input;

    /// <summary>A member arriving in a slot this tick (their id); 0: no join record.</summary>
    public Inline4<ushort> Joins;

    public int CommandCount;
    public Inline16<TCommand> Commands;
    public Inline16<byte> CommandSlots;

    public readonly bool IsPresent(int slot) => (Present & 1u << slot) != 0;

    /// <summary>
    /// Seats <paramref name="member"/> in <paramref name="slot"/> for this tick: present, with a join record when
    /// someone else holds the slot in the state the tick steps from.
    /// </summary>
    public void Seat<THero>(in Players<THero, TInput> players, int slot, ushort member) where THero : unmanaged
    {
        Present |= 1u << slot;
        if (players.Slots[slot].Id != member) Joins[slot] = member;
    }

    /// <summary>Adds a command from a slot (in slot order); false when the tick holds no more.</summary>
    public bool AddCommand(int slot, in TCommand command)
    {
        if (CommandCount == MaxCommands) return false;
        Debug.Assert(CommandCount == 0 || CommandSlots[CommandCount - 1] <= slot, "commands go in slot order");
        Commands[CommandCount] = command;
        CommandSlots[CommandCount] = (byte)slot;
        CommandCount++;
        return true;
    }

    /// <summary>The commands a slot sent, in the order sent.</summary>
    [UnscopedRef]
    public readonly ReadOnlySpan<TCommand> CommandsOf(int slot)
    {
        int start = 0;
        while (start < CommandCount && CommandSlots[start] < slot) start++;
        int end = start;
        while (end < CommandCount && CommandSlots[end] == slot) end++;
        ReadOnlySpan<TCommand> all = Commands;
        return all[start..end];
    }
}
