// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.World.Tests.Support;

/// <summary>
/// The stages of the world of reference, which use what decides blocks in
/// nWorld: the biomes and their blend, the noises over a column and
/// over a volume, a stage that reads the chunks around its own, the
/// structures, and the features. Their blocks are in <c>fingerprints.txt</c>:
/// a change here hides whether nWorld changed, so leave them as they are.
/// </summary>
internal static class ReferenceStages
{
    private const int Layer = 1024;
    private const int BlendRadius = 20;

    private static readonly GenerationData<int> s_heights = new("example.terrain.ground", Layer);

    /// <summary>Declares the stages, with the blocks of <c>Samples/reference.nof</c>.</summary>
    public static void Declare(StageList stages, GeneratedWorld world) => stages
        .Add("example.terrain.relief", new StageOptions { Writes = [GenerationData.Blocks, s_heights] }, c => new ReliefStage(c, world.Block("stone")))
        .Add("example.terrain.tunnels", new StageOptions { Writes = [GenerationData.Blocks] }, c => new TunnelStage(c))
        .Add("example.terrain.cover", new StageOptions { HorizontalRadius = 1, VerticalRadius = 1, Reads = [GenerationData.Blocks, s_heights], Writes = [GenerationData.Blocks] }, c => new CoverStage(c, world))
        .AddStructures("example.terrain.structures", c => new Ground(c))
        .AddFeatures("example.terrain.features", s_heights);

    // The height of the ground, mixed near the borders of the biomes.
    private sealed class Ground : IGroundHeight
    {
        private readonly BiomeBlend _blend;
        private readonly HillsBiome[] _biomes;
        private readonly Noise[][] _relief;

        public Ground(StageContext context)
        {
            _blend = new BiomeBlend(context.Dimension.Biomes!, BlendRadius);
            _biomes = [.. context.Dimension.Generator.Biomes.Select(b => (HillsBiome)b.Parameters)];

            // The seed of the dimension, so that the relief and the structures agree.
            GenerationSeed seed = context.Dimension.Seed.Derive("example.terrain.relief");
            _relief = [.. _biomes.Select(b => b.Relief.Select((n, i) => new Noise(n, seed.Derive(b.ObjectId + i))).ToArray())];
        }

        public int GetHeight(int x, int z)
        {
            Span<int> heights = stackalloc int[Layer];
            Fill(heights, VoxelCoordinates.ToChunk(new BlockCoordinate(x, 0, z)));
            return heights[(x & 31) + (32 * (z & 31))];
        }

        [HotPath]
        public void Fill(Span<int> heights, ChunkCoordinate chunk)
        {
            BlockCoordinate origin = VoxelCoordinates.ToBlock(chunk, default);
            Span<ushort> around = stackalloc ushort[_blend.CellCount];
            Span<double> weights = stackalloc double[Layer];
            Span<double> relief = stackalloc double[Layer];
            Span<double> sums = stackalloc double[Layer];
            sums.Clear();
            _blend.FillBiomes(around, chunk, 0);
            for (int biome = 0; biome < _biomes.Length; biome++)
            {
                _blend.FillWeights(weights, around, biome);
                for (int i = 0; i < Layer; i++) sums[i] += weights[i] * _biomes[biome].Height;
                foreach (Noise noise in _relief[biome])
                {
                    noise.Fill(relief, origin.X, origin.Z, 32, 32);
                    for (int i = 0; i < Layer; i++) sums[i] += weights[i] * relief[i];
                }
            }

            for (int i = 0; i < Layer; i++) heights[i] = (int)Math.Floor(sums[i] + 0.5);
        }
    }

    private sealed class ReliefStage(StageContext context, uint stone) : IGenerationStage
    {
        private readonly Ground _ground = new(context);

        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<int> heights = chunk.Write(s_heights);
            _ground.Fill(heights, chunk.Coordinate);
            Span<uint> blocks = chunk.Blocks;
            for (int i = 0; i < blocks.Length; i++)
            {
                if (chunk.Origin.Y + (i >> 10) <= heights[i & (Layer - 1)]) blocks[i] = stone;
            }
        }
    }

    private sealed class TunnelStage(StageContext context) : IGenerationStage
    {
        private readonly Noise _noise = new(new NoiseSettings { Frequency = 0.04, Octaves = 2 }, context.StageSeed);

        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<uint> blocks = chunk.Blocks;
            Span<double> density = stackalloc double[Chunk.Volume / 8];
            for (int part = 0; part < 8; part++)
            {
                // Layers of four blocks: the whole chunk does not fit on the stack.
                var corner = new BlockCoordinate(chunk.Origin.X, chunk.Origin.Y + (part * 4), chunk.Origin.Z);
                _noise.Fill(density, corner, 32, 4, 32);
                for (int i = 0; i < density.Length; i++)
                {
                    if (density[i] > 0.25) blocks[(part * density.Length) + i] = 0;
                }
            }
        }
    }

    // Near the surface, what sees the air above takes the block of its biome, and what sees it on a side only becomes dirt.
    private sealed class CoverStage(StageContext context, GeneratedWorld world) : IGenerationStage
    {
        private readonly BiomeSampler _sampler = context.Dimension.Biomes!;
        private readonly uint _stone = world.Block("stone");
        private readonly uint _dirt = world.Block("dirt");
        private readonly uint[] _tops =
            [.. context.Dimension.Generator.Biomes.Select(b => world.Block(b.Biome.ObjectId switch
            {
                "biome:example.worlds.desert" => "sand",
                "biome:example.worlds.mountains" => "snow",
                _ => "grass",
            }))];

        [HotPath]
        public void Run(in StageChunk chunk)
        {
            Span<ushort> cells = stackalloc ushort[64];
            _sampler.Fill(cells, new BlockCoordinate(chunk.Origin.X, 0, chunk.Origin.Z), 8, 8);
            ReadOnlySpan<int> heights = chunk.Read(s_heights);
            ReadOnlySpan<uint> here = chunk.Read(GenerationData.Blocks, 0, 0, 0);
            ReadOnlySpan<uint> above = chunk.Read(GenerationData.Blocks, 0, 1, 0);
            ReadOnlySpan<uint> west = chunk.Read(GenerationData.Blocks, -1, 0, 0);
            ReadOnlySpan<uint> east = chunk.Read(GenerationData.Blocks, 1, 0, 0);
            ReadOnlySpan<uint> north = chunk.Read(GenerationData.Blocks, 0, 0, -1);
            ReadOnlySpan<uint> south = chunk.Read(GenerationData.Blocks, 0, 0, 1);
            Span<uint> blocks = chunk.Blocks;
            for (int i = 0; i < blocks.Length; i++)
            {
                if (here[i] != _stone || chunk.Origin.Y + (i >> 10) < heights[i & (Layer - 1)] - 8) continue;
                int x = i & 31, z = (i >> 5) & 31;
                if ((i < Chunk.Volume - Layer ? here[i + Layer] : above[i - Chunk.Volume + Layer]) == 0)
                {
                    blocks[i] = _tops[cells[(z >> 2 << 3) | (x >> 2)]];
                }
                else if ((x > 0 ? here[i - 1] : west[i + 31]) == 0
                    || (x < 31 ? here[i + 1] : east[i - 31]) == 0
                    || (z > 0 ? here[i - 32] : north[i + 992]) == 0
                    || (z < 31 ? here[i + 32] : south[i - 992]) == 0)
                {
                    blocks[i] = _dirt;
                }
            }
        }
    }
}
