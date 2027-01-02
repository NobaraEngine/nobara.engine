// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Security.Cryptography;
using System.Text;
using Nobara.Blocks;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Nof;
using Nobara.Voxel;
using Nobara.World.Tests.Support;

namespace Nobara.World.Tests;

/// <summary>
/// The world of <c>Samples/reference.nof</c>, with the features of
/// <c>Samples/features.nof</c> and two houses, has the bits written in
/// <c>fingerprints.txt</c>, on every machine. A change of a fingerprint is a
/// change of the worlds of every generator: explain it in the pull request.
/// </summary>
public sealed class ReferenceFingerprintTests
{
    private const string GeneratorId = "generator:example.worlds.overworld";

    // A billion blocks from the origin.
    private const int Far = 31_250_000;

    private static readonly (int X, int Z)[] Places = [(-2, -2), (Far, Far), (-Far, Far), (Far, -Far), (-Far, -Far)];

    private static readonly CompiledModule Worlds = WorldHarness.Module("example.worlds", Sample("reference.nof"));
    private static readonly CompiledModule Features = WorldHarness.Module("example.features", Sample("features.nof"), Worlds);
    private static readonly Lazy<byte[]> House = new(() => StructureWorlds.Write(StructureWorlds.House));

    [Theory]
    [InlineData(1)]
    [InlineData(20260101)]
    [InlineData(ulong.MaxValue)]
    public void TheWorldIsTheOneOfReference(ulong seed)
    {
        string[] expected = [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "fingerprints.txt")).Where(l => l.StartsWith($"{seed} ", StringComparison.Ordinal))];
        using GeneratedWorld world = Start(seed);

        string[] actual = [.. Places.Select(p => $"{seed} {p.X} {p.Z} {Fingerprint(Load(world, p.X, p.Z))}")];

        Assert.True(expected.SequenceEqual(actual), "The fingerprints are now:" + Environment.NewLine + string.Join(Environment.NewLine, actual));
    }

    [Fact]
    public void TheWorldOfReferenceHasEveryBlock()
    {
        using GeneratedWorld world = Start(1);
        IBlockRegistry blocks = world.Harness.Context.Resolve<IBlockRegistry>();

        // Without one of them, the fingerprints would not see a change of what places it.
        HashSet<string> placed = [.. Places.SelectMany(p => Load(world, p.X, p.Z).States.ToArray()).Distinct().Select(s => blocks.TypeOf(s).ObjectId)];

        string[] expected =
        [
            "worlds.stone", "worlds.dirt", "worlds.grass", "worlds.sand", "worlds.snow", "worlds.boulder",
            "features.log", "features.leaves", "features.iron_ore", "features.cactus", "features.mushroom",
            "buildings.stairs", "buildings.gate",
        ];
        string[] missing = [.. expected.Where(b => !placed.Contains("block:example." + b))];
        Assert.Empty(missing);
    }

    private static GeneratedWorld Start(ulong seed) => new(world =>
    {
        world.Content = Worlds;
        world.Generator = GeneratorId;
        world.WorldSeed = new GenerationSeed(seed);
        world.Mods.Add(Features);
        world.Mods.Add(Houses());
        world.Harness.Files["house.nbst"] = House.Value;
        world.Declare = stages => ReferenceStages.Declare(stages, world);
        StructureWorlds.DeclareNotes(world);
    });

    private static CompiledModule Houses()
    {
        string nof = StructureWorlds.Village.Replace(StructureWorlds.ToHills, $"<Generator>{GeneratorId}</Generator>", StringComparison.Ordinal);
        CompilationResult result = WorldHarness.Compile(StructureWorlds.Module, $"<Nobara version=\"1.0.0\" namespace=\"Example/Buildings\">{StructureWorlds.Blocks}{nof}</Nobara>", ["house.nbst"], [Worlds]);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return new CompiledModule(new Nobara.Formats.ModuleManifest { Format = 1, Id = StructureWorlds.Module, Version = "1.0.0" }, null, result.Bundle!);
    }

    private static FeatureArea Load(GeneratedWorld world, int x, int z) => world.LoadArea(x, z, 4, minY: -2, maxY: 2);

    /// <summary>Gets the SHA-256 of the states of the blocks, by their identifiers: the order of the registry does not change it.</summary>
    private static string Fingerprint(FeatureArea area)
    {
        IBlockRegistry blocks = area.World.Harness.Context.Resolve<IBlockRegistry>();
        var hashes = new Dictionary<uint, byte[]>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (uint state in area.States)
        {
            if (!hashes.TryGetValue(state, out byte[]? name)) hashes[state] = name = SHA256.HashData(Encoding.UTF8.GetBytes(blocks.Describe(state)))[..4];
            hash.AppendData(name);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));
}
