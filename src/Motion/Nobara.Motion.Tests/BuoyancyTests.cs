// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Motion.Tests.Support;
using Nobara.Physics;
using Nobara.Voxel;

namespace Nobara.Motion.Tests;

/// <summary>Grids in a medium: they float or sink after the mass and the place of their solid blocks, level or lean, drift, sleep, and wake when the medium changes.</summary>
[Collection(Serial.Name)]
public sealed class BuoyancyTests
{
    private const float Surface = 12;

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void ACubeOfPlanksFloatsHalfImmersedAndSleeps(int side)
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface));
        Grid cube = scene.Grid(scene.At(14, 12, 14), scene.State("plank"), MotionScene.Box(0, 0, 0, side - 1, side - 1, side - 1));
        scene.Motion.Add(cube);

        Settle(scene, cube);

        // Half the density of the water: the center is at the surface, whichever side is up.
        Assert.Equal(Surface, Center(scene, cube).Y, 0.05f * side);
    }

    [Fact]
    public void ACubeOfStoneSinksToTheGround()
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface));
        Grid cube = scene.Grid(scene.At(14, 8, 14), scene.State("stone"), MotionScene.Box(0, 0, 0, 2, 2, 2));
        scene.Motion.Add(cube);

        scene.Tick(30);

        // Slower than a free fall, whose speed would be 9.8 by now.
        Assert.InRange(scene.Motion.GetState(cube).LinearVelocity.Y, -5f, -2f);
        Settle(scene, cube);
        Assert.Equal(0, scene.Height(cube), 0.05);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    public void ARaftFloatsLevelAtTheHeightOfItsDensity(int side)
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface));
        Grid raft = scene.Grid(scene.At(6, 12.5, 6), scene.State("plank"), MotionScene.Box(0, 0, 0, side - 1, 0, side - 1));
        scene.Motion.Add(raft);

        Settle(scene, raft);

        Assert.Equal(Surface - 0.5, scene.Height(raft), 0.05 * 0.5);
        Assert.True(Up(raft).Y > 0.9999f, $"The raft leans: {Up(raft)}.");
    }

    [Fact]
    public void ARaftLoadedOnOneSideLeansToThatSide()
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface));
        Grid raft = scene.Grid(scene.At(12, 12, 12), scene.State("plank"), MotionScene.Box(0, 0, 0, 8, 0, 8));
        scene.Motion.Add(raft);
        Settle(scene, raft);

        scene.Place(raft, scene.State("wood"), [.. MotionScene.Box(7, 1, 3, 7, 1, 5)]);
        scene.Tick(5);
        Assert.False(scene.Motion.GetState(raft).IsAsleep);
        Settle(scene, raft);

        // 3 tons, 3 blocks off the middle, against the second moment of the surface of the raft, 9⁴ / 12, less what its raised
        // center of mass takes: it leans to +X, and not to Z. Groups of two blocks hold it a little less than its blocks would.
        const float Lean = 3 * 3 / (546.75f - 13);
        Vector3 up = Up(raft);
        Assert.InRange(up.X, 0.95f * Lean, 1.2f * Lean);
        Assert.Equal(0, up.Z, 0.005f);
        Assert.True(scene.Motion.GetState(raft).IsAsleep);
    }

    [Fact]
    public void AHullFloatsByItsSolidBlocksAlone()
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface));
        BlockCoordinate[] shell = [.. MotionScene.Box(0, 0, 0, 6, 3, 6).Where(c => c.Y == 0 || c.X is 0 or 6 || c.Z is 0 or 6)];
        Grid wooden = scene.Grid(scene.At(2, 10, 12), scene.State("plank"), shell);
        Grid stone = scene.Grid(scene.At(18, 10, 12), scene.State("stone"), shell);
        scene.Motion.Add(wooden);
        scene.Motion.Add(stone);

        Settle(scene, wooden);
        Settle(scene, stone);

        // The air in the hull of stone would hold it up: it counts as the water around.
        Assert.Equal(0, scene.Height(stone), 0.05);

        // Half of its 121 blocks are in the water: the floor, 49, and 11.5 of its sides, 24 per block of height.
        Assert.Equal(Surface - 1 - (11.5 / 24), scene.Height(wooden), 0.05 * 4);
    }

    [Fact]
    public void ACurrentCarriesARaft()
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface) { Water = new MediumSample(1000, 2, new Vector3(0, 0, 1.2f)) });
        Grid raft = scene.Grid(scene.At(14, 11.5, 2), scene.State("plank"), MotionScene.Box(0, 0, 0, 4, 0, 4));
        scene.Motion.Add(raft);

        scene.Tick(150);

        Assert.Equal(1.2f, scene.Motion.GetState(raft).LinearVelocity.Z, 0.02f);
        Assert.False(scene.Motion.GetState(raft).IsAsleep);
    }

    [Fact]
    public void ARaftFollowsASeaThatDrainsDownToTheGround()
    {
        using var scene = new MotionScene();
        var sea = new Sea(Surface);
        Fill(scene, sea);
        Grid raft = scene.Grid(scene.At(12, 11.5, 12), scene.State("plank"), MotionScene.Box(0, 0, 0, 4, 0, 4));
        scene.Motion.Add(raft);
        Settle(scene, raft);

        sea.Surface = 9;
        scene.Tick(10);
        Assert.False(scene.Motion.GetState(raft).IsAsleep);
        Settle(scene, raft);
        Assert.Equal(8.5, scene.Height(raft), 0.03);

        sea.Surface = 0;
        scene.Tick(10);
        Settle(scene, raft);
        Assert.Equal(0, scene.Height(raft), 0.05);
    }

    [Fact]
    public void AKinematicOrAFrozenGridFeelsNoMediumUntilItIsReleased()
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface) { Water = new MediumSample(1000, 2, new Vector3(1, 0, 0)) });
        Grid lift = scene.Grid(scene.At(4, 8, 8), scene.State("plank"), MotionScene.Box(0, 0, 0, 2, 0, 2));
        Grid held = scene.Grid(scene.At(4, 8, 20), scene.State("plank"), MotionScene.Box(0, 0, 0, 2, 0, 2));
        scene.Motion.Add(lift, GridMotionMode.Kinematic);
        scene.Motion.Add(held);
        scene.Motion.Freeze(held);

        scene.Tick(60);
        Assert.Equal(8, scene.Height(lift), 1e-4);
        Assert.Equal(8, scene.Height(held), 1e-4);

        scene.Motion.Release(held);
        scene.Tick(120);
        Assert.Equal(Surface - 0.5, scene.Height(held), 0.05);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000_000_000, -1_000_000_000)]
    [InlineData(-1_000_000_000, 1_000_000_000)]
    public void ARaftAcrossChunksFloatsAnywhere(int x, int z)
    {
        using var scene = new MotionScene(center: WorldPosition.FromBlocks(x + 16, 16, z + 16));
        Fill(scene, new Sea(Surface));

        // Across two chunks of the terrain, and across the four chunks of its own around its origin.
        Grid raft = scene.Grid(scene.At(32, 12, 16), scene.State("plank"), MotionScene.Box(-4, 0, -4, 3, 0, 3));
        scene.Motion.Add(raft);

        Settle(scene, raft);

        Assert.Equal(Surface - 0.5, scene.Height(raft), 0.025);
        Assert.True(Up(raft).Y > 0.9999f);
    }

    [Fact]
    public void ACharacterStandsOnARaftThatDrifts()
    {
        using var scene = new MotionScene();
        Fill(scene, new Sea(Surface) { Water = new MediumSample(1000, 2, new Vector3(0.8f, 0, 0)) });
        Grid raft = scene.Grid(scene.At(6, 11.5, 12), scene.State("plank"), MotionScene.Box(0, 0, 0, 6, 0, 6));
        scene.Motion.Add(raft);
        scene.Tick(120);
        EntityId character = scene.Probe.CreateEntity(new WorldTransform(raft.Transform.TransformPoint(new Vector3(3.5f, 1.05f, 3.5f)), Quaternion.Identity, Vector3.One));
        scene.Physics.AddCharacter(DimensionId.Default, character, CharacterBody.Default);
        scene.Tick(30);
        Vector3 stood = OnRaft();

        scene.Tick(120);

        Assert.Equal(0.8f, scene.Motion.GetState(raft).LinearVelocity.X, 0.03f);
        Assert.True(Vector3.Distance(stood, OnRaft()) < 0.02f, $"The character slid from {stood} to {OnRaft()}.");

        Vector3 OnRaft() => scene.Probe.World.Read(character, scene.Probe.Entities.WorldTransform).Position.RelativeTo(raft.Transform.Position);
    }

    [Fact]
    public void ALargeGridFloatsAndAllocatesNothing()
    {
        using var scene = new MotionScene(new ChunkArea(2, 1));
        Fill(scene, new Sea(Surface) { Water = new MediumSample(1000, 2, new Vector3(0.3f, 0, 0)) });

        // 10,000 blocks, in groups of four: 169 of them.
        Grid barge = scene.Grid(scene.At(-9, 10.5, -9), scene.State("plank"), MotionScene.Box(0, 0, 0, 49, 3, 49));
        scene.Motion.Add(barge);
        scene.Tick(240);
        Assert.Equal(Surface - 2, scene.Height(barge), 0.05 * 2);

        // The current keeps it awake.
        Assert.False(scene.Motion.GetState(barge).IsAsleep);
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            scene.Tick(10);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
    }

    private static MediumProviderHandle Fill(MotionScene scene, Sea sea) => scene.Physics.AddMediumProvider(scene.Probe.Context, sea);

    /// <summary>Ticks until a grid sleeps.</summary>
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

        GridMotionState state = scene.Motion.GetState(grid);
        Assert.Fail($"The grid still moves, at {state.LinearVelocity} and {state.AngularVelocity}, {scene.Height(grid)} high.");
    }

    private static Vector3 Up(Grid grid) => Vector3.Transform(Vector3.UnitY, grid.Transform.Rotation);

    private static Vector3 Center(MotionScene scene, Grid grid) => grid.Transform.TransformPoint(scene.Motion.GetState(grid).CenterOfMass).RelativeTo(scene.At(0, 0, 0));

    /// <summary>A sea without shores, below a height that can change; it knows how much of a box is under its surface.</summary>
    private sealed class Sea(float surface) : IMediumProvider
    {
        public float Surface { get; set; } = surface;

        public MediumSample Water { get; init; } = new(1000, 2, Vector3.Zero);

        public bool TrySample(DimensionId dimension, in WorldPosition position, out MediumSample sample)
        {
            sample = Water;
            return HeightOf(position) < Surface;
        }

        public bool TrySampleBox(DimensionId dimension, in WorldPosition center, Vector3 halfSize, out MediumBoxSample sample)
        {
            float fraction = Math.Clamp((Surface - (HeightOf(center) - halfSize.Y)) / (2 * halfSize.Y), 0, 1);
            sample = new MediumBoxSample(fraction, Water);
            return fraction > 0;
        }

        private static float HeightOf(in WorldPosition position) => (position.ChunkY * (float)WorldPosition.ChunkSize) + position.Local.Y;
    }
}
