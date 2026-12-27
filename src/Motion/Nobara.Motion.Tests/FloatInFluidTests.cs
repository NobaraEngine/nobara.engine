// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Fluid;
using Nobara.Motion.Tests.Support;
using Nobara.Voxel;
using Xunit.Abstractions;

namespace Nobara.Motion.Tests;

/// <summary>Grids in the fluids of the terrain, with nFluid as the provider of medium.</summary>
[Collection(Serial.Name)]
public sealed class FloatInFluidTests(ITestOutputHelper output)
{
    [Fact]
    public void ARaftFloatsInAPoolFollowsItsLevelDownAndRestsOnTheBottom()
    {
        using var scene = new MotionScene(fluids: true);
        Fluid.Fluid water = FluidOf(scene, "water");
        Pool(scene, water, 4, 27, 6);
        Grid raft = scene.Grid(scene.At(12, 5.5, 12), scene.State("plank"), MotionScene.Box(0, 0, 0, 5, 0, 5));
        scene.Motion.Add(raft);
        Settle(scene, raft);
        Assert.Equal(5.5, scene.Height(raft), 0.025);

        Drain(scene, 3, 6);
        scene.Tick(20);
        Assert.False(scene.Motion.GetState(raft).IsAsleep);
        Settle(scene, raft);
        Assert.Equal(2.5, scene.Height(raft), 0.025);

        Drain(scene, 0, 3);
        scene.Tick(20);
        Settle(scene, raft);
        Assert.Equal(0, scene.Height(raft), 0.05);
    }

    [Fact]
    public void AGridFloatsAfterTheDensityOfTheFluid()
    {
        using var scene = new MotionScene(fluids: true);
        Pool(scene, FluidOf(scene, "oil"), 4, 27, 6);
        Grid raft = scene.Grid(scene.At(12, 5.5, 12), scene.State("plank"), MotionScene.Box(0, 0, 0, 5, 0, 5));
        scene.Motion.Add(raft);

        Settle(scene, raft);

        Assert.Equal(6 - (500.0 / 800), scene.Height(raft), 0.025);
    }

    [Theory]
    [InlineData(50, 4, 50, 1)]
    [InlineData(4, 1, 4, 100)]
    public void ManyGridsAndALargeOneFloatWhileTheyTurn(int x, int y, int z, int count)
    {
        using var scene = new MotionScene(new ChunkArea(2, 1), fluids: true);
        Pool(scene, FluidOf(scene, "water"), -30, 61, 6);
        for (int i = 0; i < count; i++)
        {
            Grid grid = scene.Grid(scene.At(16 - (x / 2) + (((i % 10) - (count > 1 ? 5 : 0)) * 8), 6 - (y / 2.0), 16 - (z / 2) + (((i / 10) - (count > 1 ? 5 : 0)) * 8)), scene.State("plank"), MotionScene.Box(0, 0, 0, x - 1, y - 1, z - 1));
            scene.Motion.Add(grid);
        }

        scene.Tick(30);
        double[] ticks = new double[30];
        for (int i = 0; i < ticks.Length; i++)
        {
            // A slow turn keeps each grid awake.
            foreach (Grid grid in scene.Motion.Grids)
            {
                scene.Motion.SetVelocity(grid, Vector3.Zero, new Vector3(0, 0.5f, 0));
            }

            long start = Stopwatch.GetTimestamp();
            scene.Tick();
            ticks[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        Array.Sort(ticks);
        Assert.Equal(count, scene.Physics.Statistics.AwakeBodies);
        output.WriteLine($"{count} grids of {x * y * z} blocks: median {ticks[15]:F2} ms, worst {ticks[^1]:F2} ms, step {scene.Physics.Statistics.LastStep.TotalMilliseconds:F2} ms.");
        Assert.All(scene.Motion.Grids, grid => Assert.Equal(6 - (y / 2.0), scene.Height(grid), 0.05 * y));
    }

    private static IFluidLayer LayerOf(MotionScene scene) => scene.Probe.Context.Resolve<IFluidLayer>();

    private static Fluid.Fluid FluidOf(MotionScene scene, string name) => scene.Probe.Context.Resolve<IFluidRegistry>().Get("fluid:example.test." + name);

    /// <summary>Fills a square of the terrain with fluid from the ground up to a height, between walls of stone.</summary>
    private static void Pool(MotionScene scene, Fluid.Fluid fluid, int from, int to, int height)
    {
        uint stone = scene.State("stone");
        foreach (BlockCoordinate cell in MotionScene.Box(from - 1, 0, from - 1, to + 1, height, to + 1))
        {
            bool isWall = cell.X < from || cell.X > to || cell.Z < from || cell.Z > to;
            if (isWall)
            {
                Assert.True(scene.Terrain.Storage.TryGetChunk(VoxelCoordinates.ToChunk(cell), out Chunk? chunk));
                chunk!.Palette.Set(VoxelCoordinates.ToIndex(cell), stone);
            }
            else if (cell.Y < height)
            {
                Assert.True(LayerOf(scene).Set(scene.Terrain, cell, new FluidCell(fluid, FluidCell.Full, isSource: fluid.Mode == FluidMode.Levels)));
            }
        }
    }

    private static void Drain(MotionScene scene, int from, int to)
    {
        foreach (BlockCoordinate cell in MotionScene.Box(4, from, 4, 27, to - 1, 27))
        {
            Assert.True(LayerOf(scene).Set(scene.Terrain, cell, FluidCell.Empty));
        }
    }

    private static void Settle(MotionScene scene, Grid grid)
    {
        for (int tick = 0; tick < 1200; tick += 10)
        {
            scene.Tick(10);
            if (scene.Motion.GetState(grid).IsAsleep)
            {
                return;
            }
        }

        Assert.Fail($"The grid still moves, at {scene.Motion.GetState(grid).LinearVelocity}, {scene.Height(grid)} high.");
    }
}
