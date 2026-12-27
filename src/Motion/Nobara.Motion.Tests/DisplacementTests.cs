// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Numerics;
using Nobara.Blocks;
using Nobara.Motion.Tests.Support;
using Nobara.Physics;
using Nobara.Voxel;

namespace Nobara.Motion.Tests;

/// <summary>What the blocks of a grid displace: the volume of each shape, and the groups that follow the changes.</summary>
public sealed class DisplacementTests
{
    private static readonly BlockDataType<int> Carving = new("example.game.carving", static (value, writer) =>
    {
        BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(sizeof(int)), value);
        writer.Advance(sizeof(int));
    }, static source => BinaryPrimitives.ReadInt32LittleEndian(source));

    [Fact]
    public void AShapeDisplacesItsBoxesOnceOrWhatItDoesNotLeaveToFluids()
    {
        var slab = new CollisionBox(Vector3.Zero, new Vector3(1, 0.5f, 1));
        var step = new CollisionBox(Vector3.Zero, new Vector3(1, 1, 0.5f));

        Check(SolidStates.Of(Shape(null, slab)), 0.5, new Vector3(0.5f, 0.25f, 0.5f), new Vector3(0.5f, 0.25f, 0.5f));
        Assert.Equal(0.75, SolidStates.Of(Shape(null, slab, step)).Volume, 6);
        Assert.Equal(0, SolidStates.Of(Shape(null)).Volume);

        // A shape that says what it leaves to fluids displaces the rest.
        Check(SolidStates.Of(Shape(0.25f, slab)), 0.75, new Vector3(0.5f, 0.25f, 0.5f), new Vector3(0.5f, 0.25f, 0.5f));
        Check(SolidStates.Of(Shape(0f)), 1, new Vector3(0.5f), new Vector3(0.5f));
        Assert.Equal(0, SolidStates.Of(Shape(1f, slab)).Volume);

        static ShapeEvaluation Shape(float? capacity, params CollisionBox[] boxes)
        {
            var collision = new CollisionShape(boxes);
            return new ShapeEvaluation(collision, FaceMask.Empty, ContactMasks.FromCollision(collision), fluidCapacity: capacity);
        }

        static void Check(in SolidSums sums, double volume, Vector3 center, Vector3 half)
        {
            sums.ToBox(out Vector3 c, out Vector3 h);
            Assert.Equal(volume, sums.Volume, 6);
            Assert.True(Vector3.Distance(center, c) < 1e-5f, $"The center is {c}.");
            Assert.True(Vector3.Distance(half, h) < 1e-4f, $"Half the size is {h}.");
        }
    }

    [Theory]
    [InlineData(1, 64, 1)]
    [InlineData(1, 65, 2)]
    [InlineData(2, 33, 2)]
    [InlineData(2, 32, 1)]
    [InlineData(1, 10_000, 4)]
    [InlineData(4, 257, 4)]
    [InlineData(1, 100_000, 8)]
    [InlineData(8, 0, 1)]
    [InlineData(1, 5_000_000, 16)]
    public void TheSizeOfTheGroupsFollowsTheNumberOfBlocksWithAMargin(int size, int blocks, int expected) =>
        Assert.Equal(expected, GridDisplacement.SizeOf(size, blocks));

    [Fact]
    public void FullGroupsAreTheirOwnBoxes()
    {
        using var scene = new MotionScene();
        Grid grid = scene.Grid(scene.At(8, 10, 8), scene.State("stone"), MotionScene.Box(-4, 0, -4, 11, 3, 11));   // 1,024 blocks: groups of four
        scene.Motion.Add(grid, GridMotionMode.Kinematic);
        scene.Tick();

        GridDisplacement displacement = ((MotionSystem)scene.Motion).DisplacementOf(grid);

        Assert.Equal(4, displacement.Size);
        Assert.Equal(16, displacement.Volumes.Length);
        foreach (DisplacedVolume volume in displacement.Volumes)
        {
            Assert.Equal(64, volume.Volume, 1e-3f);
            Assert.True(Vector3.Distance(new Vector3(2), volume.HalfSize) < 1e-3f);
            Assert.Equal(2, volume.Center.Y, 1e-4f);
        }
    }

    [Fact]
    public void ABlockWhoseShapeDependsOnItsInstanceDisplacesItsOwnVolume()
    {
        using var scene = new MotionScene();
        Grid grid = scene.Grid(scene.At(8, 10, 8), scene.State("stone"), new BlockCoordinate(0, 0, 0));
        scene.Motion.Add(grid, GridMotionMode.Kinematic);
        scene.Tick();

        scene.Carved.Height = 0.25f;
        scene.Place(grid, scene.State("carved"), new BlockCoordinate(1, 0, 0));
        scene.Tick(2);

        DisplacedVolume carved = Assert.Single(((MotionSystem)scene.Motion).DisplacementOf(grid).Volumes.ToArray(), v => v.Center.X > 1);
        Assert.Equal(0.25f, carved.Volume, 1e-5f);
        Assert.Equal(0.125f, carved.Center.Y, 1e-5f);

        // The same state with other data: the shape gives another volume.
        scene.Carved.Height = 0.75f;
        scene.Probe.Context.Resolve<IVoxelBatches>().WriteMetadata(grid, default, BlockCause.Command, [CellMetadataWrite.SetData(new BlockCoordinate(1, 0, 0), Carving, 1)]);
        scene.Tick(2);
        carved = Assert.Single(((MotionSystem)scene.Motion).DisplacementOf(grid).Volumes.ToArray(), v => v.Center.X > 1);
        Assert.Equal(0.75f, carved.Volume, 1e-5f);
    }

    [Fact]
    public void ChangesOfBlocksLeaveTheGroupsThatCountingAgainGives()
    {
        using var scene = new MotionScene();
        var random = new Random(21);
        uint[] states = [scene.State("stone"), scene.State("grass"), scene.State("plank")];
        Grid grid = scene.Grid(scene.At(8, 10, 8), scene.State("stone"), MotionScene.Box(-3, 0, -3, 4, 1, 4));   // 128 blocks
        scene.Motion.Add(grid, GridMotionMode.Kinematic);
        scene.Tick();
        var motion = (MotionSystem)scene.Motion;
        for (int i = 0; i < 60; i++)
        {
            BlockCoordinate[] cells = [.. Enumerable.Range(0, 1 + random.Next(4)).Select(_ => new BlockCoordinate(random.Next(-5, 6), random.Next(-2, 4), random.Next(-5, 6))).Distinct()];
            ILookup<bool, BlockCoordinate> full = cells.ToLookup(c => grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(c), out Chunk? chunk) && chunk!.GetState(VoxelCoordinates.ToIndex(c)) != 0);
            scene.Break(grid, [.. full[true]]);
            scene.Place(grid, states[random.Next(states.Length)], [.. full[false]]);

            scene.Tick(2);
        }

        DisplacedVolume[] kept = Sorted(motion.DisplacementOf(grid));
        Assert.NotEmpty(kept);
        var again = new GridDisplacement();
        again.Update(grid, scene.Motion.GetState(grid).Blocks, SolidStates.Build(scene.Probe.Blocks, scene.Probe.Shapes));
        DisplacedVolume[] counted = Sorted(again);
        Assert.Equal(motion.DisplacementOf(grid).Size, again.Size);
        Assert.Equal(counted, kept);

        static DisplacedVolume[] Sorted(GridDisplacement displacement) => [.. displacement.Volumes.ToArray().OrderBy(v => v.Center.X).ThenBy(v => v.Center.Y).ThenBy(v => v.Center.Z)];
    }
}
