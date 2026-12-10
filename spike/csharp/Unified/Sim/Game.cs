namespace Unified.Sim;

/// <summary>
/// What the harness needs of a game's State: its Players and its Clock. Static, so a generic harness reaches them on
/// the struct itself, with no boxing and no interface dispatch.
/// </summary>
public interface IGameState<TSelf, THero, TInput>
    where TSelf : unmanaged, IGameState<TSelf, THero, TInput>
    where THero : unmanaged
    where TInput : unmanaged
{
    static abstract ref Players<THero, TInput> PlayersOf(ref TSelf state);

    static abstract ref Clock ClockOf(ref TSelf state);
}

/// <summary>
/// A game, as the harness, the bench and the tools see it. A game implements it on a struct, so every generic use is
/// specialized for it and its Tick inlines into the harness's step.
/// </summary>
public interface IGame<TState, TWorld, TInput, THero, TCommand>
    where TState : unmanaged, IGameState<TState, THero, TInput>
    where TWorld : class
    where TInput : unmanaged
    where THero : unmanaged
    where TCommand : unmanaged
{
    static abstract string Name { get; }

    /// <summary>Ticks per second.</summary>
    static abstract int TickHz { get; }

    /// <summary>The names of the game's timing zones, by index (<see cref="Tick{TState, TWorld, TInput, THero, TCommand}.Zone"/>).</summary>
    static abstract string[] ZoneNames { get; }

    /// <summary>The scratch World outside the block, made once per simulation.</summary>
    static abstract TWorld CreateWorld();

    /// <summary>One tick: the state goes from tick Number - 1 to Number.</summary>
    static abstract void Tick(ref Tick<TState, TWorld, TInput, THero, TCommand> t);

    /// <summary>A scripted player's input: a pure function of (seed, slot, tick).</summary>
    static abstract TInput ScriptedInput(ulong seed, int slot, uint tick);

    /// <summary>A scripted player's commands for a tick, added to <paramref name="inputs"/> for <paramref name="slot"/>.</summary>
    static abstract void ScriptedCommands(ulong seed, int slot, uint tick, ref Inputs<TInput, TCommand> inputs);

    /// <summary>The bench's setup: a population of <paramref name="count"/> entities, outside any tick.</summary>
    static abstract void BenchPrepare(ref TState state, TWorld world, int count);
}
