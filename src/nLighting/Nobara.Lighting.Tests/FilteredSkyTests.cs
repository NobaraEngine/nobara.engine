// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Lighting.Tests;

/// <summary>The sky under blocks that take light from it, such as tinted glass.</summary>
public sealed class FilteredSkyTests
{
    private const string Blocks = LightingHarness.Blocks + """
        <Block><Name>Glass</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>cutout</Opacity></Content></Block>
        <Block><Name>Smoked</Name><Content><Shape>shape:nobara.cube</Shape><Opacity>translucent</Opacity></Content><Properties><LightFilter>3</LightFilter></Properties></Block>
        """;

    [Theory]
    [InlineData("glass", 15, 15, false)]
    [InlineData("redglass", 15, 15, true)]
    [InlineData("smoked", 12, 12, false)]
    [InlineData("smoked", 12, 12, true)]
    [InlineData("stone", 0, 0, false)]
    public void ARoofTakesItsFilterAndNothingElseFromTheSkyOfARoom(string roof, int ceiling, int floor, bool colored)
    {
        using var world = new World(colored);
        Grid grid = world.Probe.CreateGrid();

        // A closed room over two chunks, 45 blocks high, first without its roof.
        world.Set(grid, Room());
        SortedDictionary<(int, int, int), ushort[]> open = world.Probe.Dump(grid);
        Assert.Equal(15, world.Sky(grid, 10, 1, 10));

        world.Set(grid, Roof(world.Probe.State(roof)));
        Assert.Equal((ceiling, floor), (world.Sky(grid, 10, 45, 10), world.Sky(grid, 10, 1, 10)));
        Assert.Equal((ceiling, floor), (world.Sky(grid, 8, 45, 12), world.Sky(grid, 8, 1, 12)));
        Assert.Equal(15, world.Sky(grid, 10, 47, 10));

        world.Set(grid, Roof(0));
        PropagationTests.AssertSame(open, world.Probe.Dump(grid));

        (int, int, int, uint)[] Room()
        {
            uint stone = world.Probe.State("stone");
            return [.. from y in Enumerable.Range(0, 47) from x in Enumerable.Range(7, 7) from z in Enumerable.Range(7, 7) where y == 0 || x is 7 or 13 || z is 7 or 13 select (x, y, z, stone)];
        }

        static (int, int, int, uint)[] Roof(uint state) => [.. from x in Enumerable.Range(8, 5) from z in Enumerable.Range(8, 5) select (x, 46, z, state)];
    }

    [Fact]
    public void FiltersOfAColumnAddUpAndLightComesInFromItsSides()
    {
        using var world = new World(colored: false);
        Grid grid = world.Probe.CreateGrid();
        uint smoked = world.Probe.State("smoked");
        world.Set(grid, [.. from y in new[] { 5, 20, 40 } from x in Enumerable.Range(4, 21) from z in Enumerable.Range(4, 21) select (x, y, z, smoked)]);

        // Far from the sides, 3 levels less under each pane.
        Assert.Equal([15, 12, 12, 9, 9, 6, 6], new[] { 41, 40, 21, 20, 6, 5, 0 }.Select(y => world.Sky(grid, 14, y, 14)));

        // Beside the open sky, one level per block, and the filter in a pane.
        Assert.Equal([14, 13, 12, 11, 10, 9, 9], Enumerable.Range(4, 7).Select(x => world.Sky(grid, x, 10, 14)));
        Assert.Equal(11, world.Sky(grid, 4, 20, 14));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void AnyBlocksGiveTheLightOfTheRuleWhateverTheOrderAndTheBudget(int seed, bool colored)
    {
        const int Size = 64;
        string[] names = ["stone", "smoked", "smoked", "mist", "blueglass", "glass", "torch", ""];
        var random = new Random(seed);
        var steps = new List<(int X, int Y, int Z, string Name)[]>();
        var blocks = new Dictionary<(int X, int Y, int Z), string>();
        for (int step = 0; step < 10; step++)
        {
            var placed = new Dictionary<(int X, int Y, int Z), string>();
            for (int i = 0; i < 30; i++)
            {
                string name = names[random.Next(names.Length)];
                (int x, int y, int z) = (random.Next(Size), random.Next(Size), random.Next(Size));
                int width = random.Next(1, 24);
                int height = random.Next(6) == 0 ? 10 : 1;
                for (int dx = 0; dx < width && x + dx < Size; dx++)
                {
                    for (int dz = 0; dz < width && z + dz < Size; dz++)
                    {
                        for (int dy = 0; dy < height && y + dy < Size; dy++) placed[(x + dx, y + dy, z + dz)] = name;
                    }
                }
            }

            foreach (((int, int, int) at, string name) in placed) blocks[at] = name;
            steps.Add([.. placed.Select(b => (b.Key.X, b.Key.Y, b.Key.Z, b.Value))]);
        }

        using var stepped = new World(colored, budget: 4_096);
        Grid grid = stepped.Probe.CreateGrid();
        foreach ((int, int, int, string)[] step in steps) stepped.Set(grid, stepped.States(step), settle: false);
        stepped.Settle();

        using var whole = new World(colored);
        Grid other = whole.Probe.CreateGrid();
        whole.Set(other, whole.States([.. blocks.Select(b => (b.Key.X, b.Key.Y, b.Key.Z, b.Value))]));
        PropagationTests.AssertSame(whole.Probe.Dump(other), stepped.Probe.Dump(grid));

        // The rule itself, computed one level after the other without queues of removals, chunks, or heights.
        Assert.Equal(8, whole.Probe.Dump(other).Count);
        byte[] expected = Reference(blocks, Size);
        for (int i = 0; i < expected.Length; i++)
        {
            (int x, int y, int z) = (i % Size, i / (Size * Size), i / Size % Size);
            int sky = whole.Sky(other, x, y, z);
            if (sky != expected[i]) Assert.Fail($"({x}, {y}, {z}): {expected[i]} expected, {sky} found.");
        }
    }

    // The sky of a cube of blocks, with nothing around it.
    private static byte[] Reference(Dictionary<(int X, int Y, int Z), string> blocks, int size)
    {
        byte[] sky = new byte[size * size * size];
        int[] filters = new int[sky.Length];
        foreach (((int x, int y, int z), string name) in blocks) filters[x + (size * (z + (size * y)))] = name switch { "stone" => 100, "smoked" => 3, "mist" => 2, _ => 0 };
        for (int column = 0; column < size * size; column++)
        {
            int level = 15;
            for (int y = size - 1; y >= 0; y--)
            {
                int at = column + (size * size * y);
                level = Math.Max(level - filters[at], 0);
                sky[at] = (byte)level;
            }
        }

        for (bool changed = true; changed;)
        {
            changed = false;
            for (int at = 0; at < sky.Length; at++)
            {
                (int x, int z, int y) = (at % size, at / size % size, at / (size * size));
                int beside = 0;
                if (x > 0) beside = Math.Max(beside, sky[at - 1]);
                if (x < size - 1) beside = Math.Max(beside, sky[at + 1]);
                if (z > 0) beside = Math.Max(beside, sky[at - size]);
                if (z < size - 1) beside = Math.Max(beside, sky[at + size]);
                if (y > 0) beside = Math.Max(beside, sky[at - (size * size)]);
                if (y < size - 1) beside = Math.Max(beside, sky[at + (size * size)]);
                int level = beside - 1 - filters[at];
                if (level <= sky[at]) continue;
                sky[at] = (byte)level;
                changed = true;
            }
        }

        return sky;
    }

    /// <summary>A server with blocks that filter.</summary>
    private sealed class World : IDisposable
    {
        private readonly LightingHarness _harness;
        private readonly Engine _engine;

        public World(bool colored, int budget = int.MaxValue)
        {
            _harness = new LightingHarness(colored, Blocks, budget: budget);
            _engine = _harness.Start();
        }

        public Probe Probe => _harness.Owner;

        public (int, int, int, uint)[] States((int X, int Y, int Z, string Name)[] blocks) => [.. blocks.Select(b => (b.X, b.Y, b.Z, b.Name.Length == 0 ? 0 : Probe.State(b.Name)))];

        public void Set(Grid grid, (int, int, int, uint)[] blocks, bool settle = true)
        {
            Probe.Set(grid, blocks);
            _harness.Tick(_engine);
            if (settle) Settle();
        }

        public void Settle() => _harness.RunUntil(_engine, () => Probe.Lighting.Backlog.Chunks == 0);

        public int Sky(Grid grid, int x, int y, int z) => Probe.Light(grid, x, y, z).Sky;

        public void Dispose()
        {
            _engine.Dispose();
            _harness.Dispose();
        }
    }
}
