// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;
using Nobara.Entity;
using Nobara.Game;
using Nobara.Physics;
using Nobara.Voxel;

namespace Nobara.Fluid.Tests;

/// <summary>What nPhysics reads of the fluids of the terrain, asked through its own services.</summary>
public sealed class FluidMediumTests
{
    private const string Oil = "<Fluid><Name>Oil</Name><Content><Mode>Volume</Mode><Density>800</Density><Drag>4</Drag></Content></Fluid>";
    private const string Fluids = FluidHarness.Water + Oil;

    /// <summary>Half of the 6 blocks per second at which a fluid of viscosity 5 spreads.</summary>
    private const float Speed = 3f;

    private static FluidWorld Start(BlockCoordinate origin = default, bool developmentMode = true) => new(Fluids, origin: origin, developmentMode: developmentMode, physics: true);

    private static IPhysicsSystem PhysicsOf(FluidHarness harness) => harness.Context.Resolve<IPhysicsSystem>();

    private static WorldPosition At(FluidWorld world, float x, float y, float z) => VoxelCoordinates.ToWorldPosition(world.At(0, 0, 0)).Offset(new Vector3(x, y, z));

    /// <summary>Writes cells; nothing moves until a tick.</summary>
    private static void Put(FluidWorld world, string fluid, int amount, params (int X, int Y, int Z)[] cells)
    {
        foreach ((int x, int y, int z) in cells) Assert.True(world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), new FluidCell(world.Harness.Fluid(fluid), amount)));
    }

    private static (int X, int Y, int Z)[] Cells(int fromX, int toX, int fromY, int toY, int fromZ, int toZ) =>
        [.. from y in Enumerable.Range(fromY, toY - fromY + 1) from z in Enumerable.Range(fromZ, toZ - fromZ + 1) from x in Enumerable.Range(fromX, toX - fromX + 1) select (x, y, z)];

    private static MediumSample? Point(FluidWorld world, float x, float y, float z) =>
        PhysicsOf(world.Harness).TrySampleMedium(DimensionId.Default, At(world, x, y, z), out MediumSample sample) ? sample : null;

    private static MediumBoxSample? Box(FluidWorld world, Vector3 center, Vector3 halfSize) =>
        PhysicsOf(world.Harness).TrySampleMediumBox(DimensionId.Default, At(world, center.X, center.Y, center.Z), halfSize, out MediumBoxSample sample) ? sample : null;

    private static float Fraction(FluidWorld world, Vector3 center, float halfSize) => Box(world, center, new Vector3(halfSize))?.Fraction ?? 0;

    [Fact]
    public void ACharacterAddedByASystemThatReadsNoChunkIsInTheFluidFromItsFirstStep()
    {
        FluidWorld? world = null;
        EntityId swimmer = default;
        using FluidWorld started = new(Fluids, physics: true, initialize: context =>
        {
            IEntityWorlds entities = context.Resolve<IEntityWorlds>();
            JobData Data<T>()
                where T : unmanaged => entities.TryGetComponent(out ComponentType<T> type) ? entities.GetComponent(type).Data : throw new InvalidOperationException(typeof(T).Name);
            context.Resolve<ITickSchedule>().AddSystem(context, "example.game.spawn", TickStages.Intents, new Spawn(() =>
            {
                if (world is null || !swimmer.IsNull) return;
                EntityWorld place = entities.TryGet(DimensionId.Default, out EntityWorld? found) ? found! : throw new InvalidOperationException();
                swimmer = place.Create(place.GetArchetype(entities.WorldTransform));
                place.Set(swimmer, entities.WorldTransform, new WorldTransform(At(world, 4, 1, 4), Quaternion.Identity, Vector3.One));
                context.Resolve<IPhysicsSystem>().AddCharacter(DimensionId.Default, swimmer, CharacterBody.Default);
            }), new TickSystemOptions
            {
                Writes = [entities.Structure, entities.GetComponent(entities.WorldTransform).Data, entities.GetComponent(entities.LocalTransform).Data, entities.GetComponent(entities.ParentLink).Data, Data<MovementIntent>(), Data<CharacterBody>(), Data<CharacterState>(), Data<BodyVelocity>(), Data<PhysicsBody>()],
            });
        });
        Put(started, "oil", 255, Cells(0, 8, 0, 5, 0, 8));
        world = started;

        started.Harness.Tick();

        IEntityWorlds worlds = started.Harness.Context.Resolve<IEntityWorlds>();
        Assert.False(swimmer.IsNull);
        Assert.True(worlds.TryGetComponent(out ComponentType<CharacterState> component));
        Assert.True(worlds.TryGet(DimensionId.Default, out EntityWorld? inhabited));
        CharacterState state = inhabited!.Read(swimmer, component);
        Assert.Equal((1f, true), (state.Immersion, state.IsHeadImmersed));
        Assert.Equal(0, state.Velocity.Y, 0.01f);   // the oil, of its own density, holds it from its first step
    }

    [Fact]
    public void APointIsInTheFluidUnderItsSurface()
    {
        using FluidWorld world = Start();
        Put(world, "oil", 102, (3, 0, 3));

        Assert.Equal(new MediumSample(800, 4, Vector3.Zero), Point(world, 3.5f, 0.39f, 3.5f));
        Assert.Null(Point(world, 3.5f, 0.41f, 3.5f));
        Assert.Null(Point(world, 4.5f, 0.1f, 3.5f));
        Assert.Null(Point(world, 3.5f, -0.1f, 3.5f));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000_000_000, -1_000_000_000)]
    [InlineData(-1_000_000_000, 1_000_000_000)]
    public void ABoxAcrossTheSurfaceIsFilledUpToIt(int originX, int originZ)
    {
        using FluidWorld world = Start(new BlockCoordinate(originX, 0, originZ));
        Put(world, "oil", 255, Cells(2, 5, 0, 0, 2, 5));
        Put(world, "oil", 102, Cells(2, 5, 1, 1, 2, 5));

        // From 0.7 to 1.7, under a surface at 1.4, on two cells of each axis.
        MediumBoxSample sample = Box(world, new Vector3(4, 1.2f, 4), new Vector3(0.5f))!.Value;
        Assert.Equal(0.7, sample.Fraction, 1e-5);
        Assert.Equal((800f, 4f), (MathF.Round(sample.Medium.Density, 2), MathF.Round(sample.Medium.Drag, 4)));
        Assert.Equal(Vector3.Zero, sample.Medium.Current);
        Assert.Equal(1, Fraction(world, new Vector3(4, 0.7f, 4), 0.5f), 1e-5);
        Assert.Null(Box(world, new Vector3(4, 2, 4), new Vector3(0.5f)));
        Assert.NotNull(Point(world, 4, 1.39f, 4));
        Assert.Null(Point(world, 4, 1.41f, 4));
    }

    [Fact]
    public void ABoxReadsTheCellsThatItCoversOnly()
    {
        using FluidWorld world = Start();
        Put(world, "oil", 255, (4, 0, 4), (31, 0, 31), (32, 0, 32));

        // Beside the cell, above it, and on it.
        Assert.Null(Box(world, new Vector3(5.5f, 0.5f, 4.5f), new Vector3(0.5f)));
        Assert.Null(Box(world, new Vector3(5.49999f, 0.5f, 4.5f), new Vector3(0.5f)));
        Assert.Null(Box(world, new Vector3(4.5f, 1.5f, 4.5f), new Vector3(0.5f)));
        Assert.Equal(1f, Fraction(world, new Vector3(4.5f, 0.5f, 4.5f), 0.5f));
        Assert.Equal(1f, Fraction(world, new Vector3(4.50001f, 0.50001f, 4.5f), 0.5f));
        Assert.Equal(0.25, Fraction(world, new Vector3(5.25f, 0.5f, 4.5f), 0.5f), 1e-5);

        // Two of the four cells around the edge that four chunks share; and a box without a size.
        Assert.Equal(0.5, Fraction(world, new Vector3(32, 0.5f, 32), 0.5f), 1e-5);
        Assert.Equal(1f, Fraction(world, new Vector3(4.5f, 0.5f, 4.5f), 0));
        Assert.Equal(0f, Fraction(world, new Vector3(4.5f, 1.5f, 4.5f), 0));
    }

    [Fact]
    public void ALargeBoxHalfInASeaIsHalfImmersed()
    {
        using FluidWorld world = Start();
        FluidCell sea = new(world.Harness.Fluid("water"), 255, isSource: true, isReservoir: true);
        foreach ((int x, int y, int z) in Cells(-6, 25, 0, 7, -6, 25)) Assert.True(world.Harness.Layer.Set(world.Terrain, world.At(x, y, z), sea));

        MediumBoxSample sample = Box(world, new Vector3(9.3f, 8, 9.7f), new Vector3(8))!.Value;
        Assert.Equal(0.5, sample.Fraction, 1e-5);
        Assert.Equal(Vector3.Zero, sample.Medium.Current);
        Assert.Equal(1, Fraction(world, new Vector3(9.3f, 4, 9.7f), 3.9f), 1e-5);
    }

    [Fact]
    public void ABlockLeavesTheRestOfItsCellToTheFluid()
    {
        using FluidWorld world = Start();
        world.Set("slab", (3, 0, 3));
        world.Set("stone", (7, 0, 7));
        Put(world, "oil", 64, (3, 0, 3));
        Put(world, "oil", 255, (6, 0, 7));

        // Half of what the slab leaves fills half of the cell; stone holds nothing.
        Assert.Equal(0.5, Fraction(world, new Vector3(3.5f, 0.5f, 3.5f), 0.5f), 1e-5);
        Assert.Equal(0.5, Fraction(world, new Vector3(7, 0.5f, 7.5f), 0.5f), 1e-5);
        Assert.Null(Point(world, 7.5f, 0.5f, 7.5f));
    }

    [Fact]
    public void TwoFluidsInABoxAreWeightedByTheirVolumes()
    {
        using FluidWorld world = Start();
        Put(world, "oil", 255, (3, 0, 3));
        Put(world, "water", 255, (4, 0, 3));

        MediumBoxSample sample = Box(world, new Vector3(3.75f, 0.5f, 3.5f), new Vector3(0.5f))!.Value;
        Assert.Equal(1, sample.Fraction, 1e-5);
        Assert.Equal(850, sample.Medium.Density, 1e-2);
        Assert.Equal(3.5, sample.Medium.Drag, 1e-4);
    }

    [Fact]
    public void AFluidAtRestHasNoCurrent()
    {
        using FluidWorld world = Start();
        foreach (int x in new[] { 0, 10 }) world.Set("stone", [.. Cells(x, x + 5, 0, 1, 0, 5).Where(c => c.X == x || c.X == x + 5 || c.Z is 0 or 5)]);
        foreach ((int x, int y, int z) in Cells(1, 4, 0, 1, 1, 4)) world.Pour("water", x, y, z);
        Put(world, "oil", 200, Cells(11, 12, 1, 1, 1, 4));
        world.Settle();

        for (int x = 1; x <= 4; x++)
        {
            for (int z = 1; z <= 4; z++)
            {
                Assert.Equal(Vector3.Zero, Point(world, x + 0.5f, 0.1f, z + 0.5f)!.Value.Current);
                Assert.Equal(Vector3.Zero, Point(world, x + 10.5f, 0.1f, z + 0.5f)!.Value.Current);
            }
        }

        Assert.Equal(Vector3.Zero, Box(world, new Vector3(3, 1, 3), new Vector3(2, 1, 2))!.Value.Medium.Current);
    }

    [Fact]
    public void AFlowCarriesDownstreamAndAFallCarriesDown()
    {
        using FluidWorld world = Start();
        world.Pour("water", 0, 0, 0);
        world.Pour("water", 20, 5, 20);
        world.Settle();

        AssertClose(new Vector3(Speed, 0, 0), Point(world, 3.5f, 0.1f, 0.5f)!.Value.Current);
        AssertClose(new Vector3(0, 0, -Speed), Point(world, 0.5f, 0.1f, -2.5f)!.Value.Current);
        AssertClose(new Vector3(0, -Speed, 0), Point(world, 20.5f, 3.5f, 20.5f)!.Value.Current);

        // The current of a column is the one of its highest cell of fluid.
        AssertClose(new Vector3(0, -Speed, 0), Box(world, new Vector3(20.5f, 3, 20.5f), new Vector3(0.4f, 1.5f, 0.4f))!.Value.Medium.Current);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.25")]
    [InlineData("1.5")]
    public void EachFluidHasTheCurrentThatItDeclares(string current)
    {
        string fluid = $"<Fluid><Name>River</Name><Content><Mode>Levels</Mode><Current>{current}</Current></Content></Fluid>";
        using var world = new FluidWorld(fluid, physics: true);
        world.Pour("river", 0, 5, 0);
        world.Settle();

        // 6 blocks per second, for a viscosity of 5 at 30 ticks per second.
        float speed = 6 * float.Parse(current, System.Globalization.CultureInfo.InvariantCulture);
        AssertClose(new Vector3(0, -speed, 0), Point(world, 0.5f, 3.5f, 0.5f)!.Value.Current);
        AssertClose(new Vector3(speed, 0, 0), Point(world, 3.5f, 0.1f, 0.5f)!.Value.Current);
    }

    [Fact]
    public void AFluidRunsOverTheEdgeOfAFallAndAVolumeFallsWhereItIsNotFull()
    {
        using FluidWorld world = Start();
        Put(world, "oil", 255, (3, 5, 3), (4, 4, 3));
        Put(world, "oil", 100, (10, 5, 3));
        Put(world, "oil", 200, (10, 6, 3));
        Put(world, "oil", 255, (15, 5, 3), (15, 6, 3));

        AssertClose(new Vector3(Speed, 0, 0), Point(world, 3.5f, 5.5f, 3.5f)!.Value.Current);
        AssertClose(new Vector3(0, -Speed, 0), Point(world, 10.5f, 5.1f, 3.5f)!.Value.Current);
        Assert.Equal(Vector3.Zero, Point(world, 15.5f, 5.1f, 3.5f)!.Value.Current);
    }

    [Fact]
    public void AChunkOutOfMemoryAndAnotherGridHoldNoMedium()
    {
        using FluidWorld world = Start();
        Put(world, "oil", 255, (63, 0, 3));
        Grid ship = world.Harness.CreateGrid();
        Assert.True(world.Harness.Layer.Set(ship, new BlockCoordinate(3, 10, 3), new FluidCell(world.Harness.Fluid("oil"), 255)));

        Assert.Null(Point(world, 3.5f, 10.5f, 3.5f));
        Assert.Null(Point(world, 3000, 0.5f, 3));
        Assert.Null(Box(world, new Vector3(3000, 0.5f, 3), new Vector3(2)));
        Assert.False(PhysicsOf(world.Harness).TrySampleMedium(new DimensionId(7), At(world, 63.5f, 0.5f, 3.5f), out _));

        // Half over the edge of the chunks in memory.
        MediumBoxSample sample = Box(world, new Vector3(64, 0.5f, 3.5f), new Vector3(0.5f))!.Value;
        Assert.Equal((0.5f, Vector3.Zero), (sample.Fraction, sample.Medium.Current));
    }

    [Fact]
    public void AClientDescribesTheSameMediumAsItsServer()
    {
        using var pair = new FluidPair(false, true, Fluids);
        FluidHarness client = pair.Connect();
        pair.Server.Pour("water", 16, 3, 16);
        Put(pair.Server, "oil", 255, Cells(4, 6, 1, 2, 4, 6));
        pair.Settle();
        Assert.True(pair.AssertSame(client) > 0);

        int found = 0;
        for (int i = 0; i < 400; i++)
        {
            WorldPosition at = At(pair.Server, 1 + (i % 20 * 1.1f), i % 3 * 0.7f, 1 + (i / 20 * 1.1f));
            Vector3 half = new(0.3f + (i % 5 * 0.4f), 0.5f + (i % 2), 0.3f);
            bool isFound = PhysicsOf(pair.Server.Harness).TrySampleMediumBox(DimensionId.Default, at, half, out MediumBoxSample expected);
            Assert.Equal(isFound, PhysicsOf(client).TrySampleMediumBox(DimensionId.Default, at, half, out MediumBoxSample actual));
            Assert.Equal(expected, actual);
            if (isFound) found++;
        }

        Assert.True(found > 50, $"Only {found} boxes hold fluid.");
    }

    [Fact]
    public void SamplingAllocatesNothingOnceWarm()
    {
        using FluidWorld world = Start(developmentMode: false);
        world.Pour("water", 0, 3, 0);
        world.Settle();
        IPhysicsSystem physics = PhysicsOf(world.Harness);
        WorldPosition at = At(world, 0.5f, 0.5f, 0.5f);
        Assert.True(Sample());

        // The runtime may allocate now and then on this thread: a round without allocation must come.
        long allocated = -1;
        for (int round = 0; round < 10 && allocated != 0; round++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) Sample();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);

        bool Sample() => physics.TrySampleMedium(DimensionId.Default, at, out _) & physics.TrySampleMediumBox(DimensionId.Default, at, new Vector3(2), out _);
    }

    [Fact]
    public void TheMediumIsThereWithNPhysicsOnlyAndGoesWithItsRegistration()
    {
        using (FluidHarness alone = FluidHarness.Start(Fluids))
        {
            Assert.Null(alone.Module.Medium);
        }

        using FluidWorld world = Start();
        Put(world, "oil", 255, (3, 0, 3));
        Assert.NotNull(Point(world, 3.5f, 0.5f, 3.5f));
        world.Harness.Module.Medium!.Dispose();
        Assert.Null(Point(world, 3.5f, 0.5f, 3.5f));
    }

    private static void AssertClose(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"{actual} instead of {expected}.");

    private sealed class Spawn(Action action) : ITickSystem
    {
        public void Run(in TickTime time) => action();
    }
}
