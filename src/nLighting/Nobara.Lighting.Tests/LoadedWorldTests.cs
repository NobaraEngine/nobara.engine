// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Voxel;

namespace Nobara.Lighting.Tests;

/// <summary>
/// The blocks, the heights, and the light of a world that loads, against
/// those recorded when the loop thread wrote chunks cell by cell: how a chunk
/// is prepared and applied must not show.
/// </summary>
public sealed class LoadedWorldTests
{
    [Theory]
    [InlineData(false, true, "E1E1A57AB5EE46FB94DAFBD3744928A3B53C879C6503BBDA07D26DF0F1F0AD71")]
    [InlineData(true, true, "E1624601ECB4C3B83D897DB399AD1CD9009456572B9C69FB5A5ED6C40FCE2728")]
    [InlineData(false, false, "82F92AC898C53BBCCC7EC7AE51C25E16AC720FF2D66018270BFCAAEEB4581F3D")]
    [InlineData(true, false, "AACDAA10A4C4B2D2694F0AEBC3198B71CE32ED4115B367544CD8A8E18EE0D14B")]
    public void AWorldThatLoadsHasTheSameBlocksHeightsAndLight(bool colored, bool mist, string expected)
    {
        using var harness = new LightingHarness(colored, developmentMode: false);
        harness.ConfigureOwner = probe => probe.Loading.AddProvider(probe.Context, new CaveProvider(probe, mist));
        using Engine engine = harness.Start();
        Probe probe = harness.Owner;
        Grid terrain = probe.Terrain;
        var area = new ChunkArea(2, 2);
        probe.Tickets.Add(probe.Loading.AddAreaTicket(probe.Context, terrain, WorldPosition.FromBlocks(16, 16, 16), area, TicketLevel.Loaded));
        harness.RunUntil(engine, () => probe.Loading.PendingChunks == 0);
        harness.Tick(engine, 2);

        // The light no longer depends on the order in which the chunks came.
        SortedDictionary<(int X, int Y, int Z), ushort[]> light = probe.Dump(terrain);
        Assert.Equal(area.Count, light.Count);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        IHeightMaps heights = probe.Context.Resolve<IHeightMaps>();
        int[] column = new int[1024];
        uint[] states = new uint[Chunk.Volume];
        foreach (((int x, int y, int z), ushort[] values) in light)
        {
            Assert.True(terrain.Storage.TryGetChunk(new ChunkCoordinate(x, y, z), out Chunk? chunk));
            for (int cell = 0; cell < states.Length; cell++) states[cell] = chunk!.GetState(cell);
            Assert.True(heights.CopyColumn(terrain, x, z, column));
            hash.AppendData(MemoryMarshal.AsBytes(states.AsSpan()));
            hash.AppendData(MemoryMarshal.AsBytes(column.AsSpan()));
            hash.AppendData(MemoryMarshal.AsBytes(values.AsSpan()));
        }

        Assert.Equal(expected, Convert.ToHexString(hash.GetHashAndReset()));
    }

    /// <summary>Hills with caves, lamps, colored glass, and mist, which alone takes light from the sky, from integers alone.</summary>
    private sealed class CaveProvider(Probe probe, bool mist) : IChunkProvider
    {
        private uint[] _blocks = [];

        public bool Accepts(in ChunkRequest request)
        {
            if (_blocks.Length == 0) _blocks = [probe.State("stone"), probe.State("lamp"), probe.State("redlamp"), probe.State("torch"), probe.State("blueglass"), probe.State(mist ? "mist" : "redglass")];
            return request.IsTerrain;
        }

        public void Produce(in ChunkRequest request, Span<uint> states)
        {
            for (int cell = 0; cell < states.Length; cell++)
            {
                int x = (request.Chunk.X * 32) + (cell & 31);
                int z = (request.Chunk.Z * 32) + ((cell >> 5) & 31);
                int y = (request.Chunk.Y * 32) + (cell >> 10);
                int top = Wave(x, 40) + Wave(z, 56) - 16;
                if (y > top) continue;
                uint hash = (uint)((x * 73856093) ^ (y * 19349663) ^ (z * 83492791)) * 2654435761u;
                bool cave = Wave(x + (2 * y), 34) + Wave(z - y, 26) > 20;
                uint kind = hash >> 23;
                if (cave && kind > 5) continue;
                states[cell] = kind <= 5 ? _blocks[kind] : _blocks[0];
            }
        }

        // A triangle wave from 0 to half its period.
        private static int Wave(int at, int period)
        {
            int phase = ((at % period) + period) % period;
            return Math.Min(phase, period - phase);
        }
    }
}
