using System;
using System.Collections.Generic;
using Horde;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unified.Numerics;
using Unified.Sim;
using HordeBench = Unified.Sim.Bench<Horde.Game, Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;
using HordeSim = Unified.Sim.Sim<Horde.Game, Horde.State, Horde.World, Horde.Input, Horde.Hero, Horde.Command>;
using EnemyTable = Unified.Sim.Table<Horde.Enemy, Unified.Sim.Inline4096<Horde.Enemy>, Unified.Sim.Inline4096<Unified.Sim.Slot>>;

namespace Unified.Tests;

[TestClass]
public sealed class SimTests
{
    private static ulong Play(int ticks, ulong seed = 1, int players = 4)
    {
        var sim = new HordeSim(seed);
        for (uint tick = 1; tick <= ticks; tick++)
        {
            Inputs<Input, Command> inputs = HordeBench.Scripted(sim, tick, players);
            sim.Step(in inputs);
        }
        return sim.Checksum();
    }

    /// <summary>
    /// A scripted play run's last checksum, pinned. The f32 control's is the Odin horde's own (`horde sim --ticks 3000
    /// --seed 1 --players 4`): the port computes what the Odin sim does, bit for bit. Fixed point's proves the same
    /// bits on every platform and code generator that runs it.
    /// </summary>
    [TestMethod]
    public void PlayRunChecksumIsPinned()
    {
#if NUMBERS_F32
        Assert.AreEqual(0x35d69889bafe03e8UL, Play(3000));
#elif NUMBERS_FIXED32
        ulong checksum = Play(3000);
        Assert.AreEqual(0x8f1e5cd2b08d945bUL, checksum, $"{checksum:x16}");
#else
        ulong checksum = Play(3000);
        Assert.AreEqual(0x38973f423ff0f13eUL, checksum, $"{checksum:x16}");
#endif
    }

    [TestMethod]
    public void RollbackEveryTickResimulatesTheSameStates()
    {
        BenchResult result = HordeBench.Run(entities: 500, window: 14, ticks: 200, seed: 3, players: 4);
        Assert.AreEqual(0, result.Mismatches);
    }

    [TestMethod]
    public void RestoreBringsBackTheSavedStateAndItsEvents()
    {
        var sim = new HordeSim(5);
        Assert.IsTrue(sim.Restore(0), "a new sim holds tick 0");
        var recorded = new List<Inputs<Input, Command>>();
        for (uint tick = 1; tick <= 120; tick++)
        {
            recorded.Add(HordeBench.Scripted(sim, tick, 4));
            Inputs<Input, Command> inputs = recorded[^1];
            sim.Step(in inputs);
        }
        ulong at120 = sim.Checksum();
        int eventsAt120 = sim.EventsAt(120).Length;
        Assert.IsTrue(sim.Restore(110));
        Assert.IsTrue(sim.EventsAt(115).IsEmpty, "ticks after the restored one leave the ring");
        for (uint tick = 111; tick <= 120; tick++)
        {
            Inputs<Input, Command> inputs = recorded[(int)tick - 1];
            sim.Step(in inputs);
        }
        Assert.AreEqual(at120, sim.Checksum());
        Assert.AreEqual(eventsAt120, sim.EventsAt(120).Length);
        Assert.IsFalse(sim.Restore(90), "the ring holds 16 ticks");
    }

    [TestMethod]
    public void TableReusesFreedSlotsLastInFirstOutWithNewGenerations()
    {
        var table = new EnemyTable();
        var handles = new Handle<Enemy>[3];
        for (int i = 0; i < 3; i++) Assert.IsTrue(table.TrySpawn(out handles[i]));
        table[handles[1]].Hp = 7;
        Assert.IsTrue(table.Despawn(handles[1]));
        Assert.IsFalse(table.Despawn(handles[1]), "stale");
        Assert.AreEqual(0, table[1].Hp, "a freed item is zeroed");
        Assert.IsTrue(table.TrySpawn(out Handle<Enemy> again));
        Assert.AreEqual(1u, again.Index);
        Assert.AreEqual(2u, again.Generation);
        Assert.IsFalse(table.Contains(handles[1]));
        var live = new List<uint>();
        foreach (Handle<Enemy> handle in table.Live()) live.Add(handle.Index);
        CollectionAssert.AreEqual(new uint[] { 0, 1, 2 }, live);
        while (table.TrySpawn(out _)) { }
        Assert.AreEqual(EnemyTable.Capacity, table.Count);
    }

    [TestMethod]
    public void GridNearFindsEveryCloseIdInCellOrder()
    {
        var grid = new Grid(10 * 10, 512);
        var random = new Random(4);
        var points = new FPVector2[512];
        grid.Begin(new(0, 0), 1, 10, 10);
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new(FP.FromDouble(random.Next(10_000) / 1000.0), FP.FromDouble(random.Next(10_000) / 1000.0));
            grid.Add(i, points[i]);
        }
        grid.End();
        var query = new FPVector2(FP.FromDouble(4.5), FP.FromDouble(5.2));
        var found = new HashSet<int>();
        int previousCell = -1;
        foreach (ReadOnlySpan<int> row in grid.Near(query))
        foreach (int id in row)
        {
            Assert.IsTrue(found.Add(id));
            int cell = points[id].Y.ToIntClamped(0, 9) * 10 + points[id].X.ToIntClamped(0, 9);
            Assert.IsTrue(cell >= previousCell, "row by row, then column");
            previousCell = cell;
        }
        for (int i = 0; i < points.Length; i++)
        {
            if (FPMath.LengthSq(points[i] - query) < 1) Assert.IsTrue(found.Contains(i), $"point {i} is within 1");
        }
    }
}
