// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.InteropServices;
using Nobara.Core;
using Nobara.Physics;
using Nobara.Voxel;

namespace Nobara.Motion;

/// <summary>
/// What a grid displaces in a medium, as nPhysics takes it: its solid blocks,
/// gathered in cubic groups. A change of a block makes its group be added up
/// again, whatever the size of the grid.
/// </summary>
/// <remarks>
/// <para>
/// A group is the box that has the volume, the center, and the spread of its
/// blocks: once immersed, a group lifts and turns the grid as its blocks
/// would, and one that the surface crosses is off by what its blocks differ
/// from an even filling.
/// </para>
/// <para>
/// The size of the groups follows the number of blocks, so that a small raft
/// is taken block by block and a large ship costs a few hundred boxes. A
/// margin keeps a grid near a limit from changing its groups each time.
/// </para>
/// </remarks>
internal sealed class GridDisplacement
{
    private const int ChunkSize = VoxelCoordinates.ChunkSize;

    /// <summary>The largest groups; every size divides a chunk, so that a group is in one.</summary>
    private const int MaximumSize = 16;

    private readonly Dictionary<BlockCoordinate, int> _index = [];
    private readonly List<BlockCoordinate> _groups = [];
    private readonly List<DisplacedVolume> _volumes = [];
    private readonly HashSet<BlockCoordinate> _changed = [];
    private readonly List<Chunk> _chunks = [];
    private bool _all = true;

    /// <summary>Gets the length of a side of the groups, in blocks.</summary>
    public int Size { [HotPath] get; private set; } = 1;

    /// <summary>Gets the groups that displace something, in the frame of the grid.</summary>
    public ReadOnlySpan<DisplacedVolume> Volumes { [HotPath] get => CollectionsMarshal.AsSpan(_volumes); }

    /// <summary>Notes that every block of the grid may have changed.</summary>
    [HotPath]
    public void ChangeAll() => _all = true;

    /// <summary>Notes that a block changed.</summary>
    [HotPath]
    public void Change(BlockCoordinate cell)
    {
        if (!_all)
        {
            _changed.Add(new BlockCoordinate(FloorTo(cell.X), FloorTo(cell.Y), FloorTo(cell.Z)));
        }
    }

    /// <summary>Adds up the groups that changed.</summary>
    /// <param name="grid">The grid.</param>
    /// <param name="blocks">The number of its blocks.</param>
    /// <param name="solids">What each block displaces.</param>
    /// <returns><see langword="true"/> when the volumes may have changed.</returns>
    [HotPath]
    public bool Update(Grid grid, int blocks, SolidStates solids)
    {
        int size = SizeOf(Size, blocks);
        if (_all || size != Size)
        {
            Size = size;
            Rebuild(grid, solids);
            return true;
        }

        if (_changed.Count == 0)
        {
            return false;
        }

        foreach (BlockCoordinate group in _changed)
        {
            SolidSums sums = grid.Storage.TryGetChunk(VoxelCoordinates.ToChunk(group), out Chunk? chunk) ? Sum(chunk!, group, solids) : default;
            Set(group, sums);
        }

        _changed.Clear();
        return true;
    }

    /// <summary>Gets the size of the groups of a grid, from the one they have.</summary>
    [HotPath]
    internal static int SizeOf(int size, int blocks)
    {
        while (size < MaximumSize && blocks > MostBlocks(size))
        {
            size *= 2;
        }

        while (size > 1 && blocks <= MostBlocks(size / 2) / 2)
        {
            size /= 2;
        }

        return size;
    }

    // The most blocks of a grid whose groups have a size.
    [HotPath]
    private static int MostBlocks(int size) => size switch
    {
        1 => 64,
        2 => 512,
        4 => 16_384,
        8 => 131_072,
        _ => int.MaxValue,
    };

    [HotPath]
    private int FloorTo(int coordinate) => coordinate & -Size;

    [HotPath]
    private void Rebuild(Grid grid, SolidStates solids)
    {
        _all = false;
        _changed.Clear();
        _index.Clear();
        _groups.Clear();
        _volumes.Clear();
        _chunks.Clear();
        grid.Storage.GetResidentChunks(_chunks);
        foreach (Chunk chunk in _chunks)
        {
            if (chunk.Palette.IsUniform && chunk.Palette.GetEntry(0) == 0)
            {
                continue;
            }

            for (int y = 0; y < ChunkSize; y += Size)
            {
                for (int z = 0; z < ChunkSize; z += Size)
                {
                    for (int x = 0; x < ChunkSize; x += Size)
                    {
                        var group = new BlockCoordinate((chunk.Coordinate.X * ChunkSize) + x, (chunk.Coordinate.Y * ChunkSize) + y, (chunk.Coordinate.Z * ChunkSize) + z);
                        Set(group, Sum(chunk, group, solids));
                    }
                }
            }
        }

        _chunks.Clear();
    }

    /// <summary>Adds up the blocks of a group, from its corner.</summary>
    [HotPath]
    private SolidSums Sum(Chunk chunk, BlockCoordinate group, SolidStates solids)
    {
        SolidSums sums = default;
        int corner = VoxelCoordinates.ToIndex(group);
        Palette palette = chunk.Palette;
        for (int y = 0; y < Size; y++)
        {
            for (int z = 0; z < Size; z++)
            {
                for (int x = 0; x < Size; x++)
                {
                    int cell = corner + (((y * ChunkSize) + z) * ChunkSize) + x;
                    uint state = palette.Get(cell);
                    if (state != 0)
                    {
                        sums.Add(solids.Get(chunk, cell, state), x, y, z);
                    }
                }
            }
        }

        return sums;
    }

    /// <summary>Writes a group, or takes it away when it displaces nothing.</summary>
    [HotPath]
    private void Set(BlockCoordinate group, in SolidSums sums)
    {
        bool isKnown = _index.TryGetValue(group, out int index);
        if (sums.Volume > 1e-6)
        {
            sums.ToBox(out Vector3 center, out Vector3 half);
            var volume = new DisplacedVolume(new Vector3(group.X, group.Y, group.Z) + center, half, (float)sums.Volume);
            if (isKnown)
            {
                _volumes[index] = volume;
                return;
            }

            _index.Add(group, _volumes.Count);
            _groups.Add(group);
            _volumes.Add(volume);
            return;
        }

        if (!isKnown)
        {
            return;
        }

        // The last group takes the place of the one that goes.
        int last = _volumes.Count - 1;
        _index[_groups[last]] = index;
        _groups[index] = _groups[last];
        _volumes[index] = _volumes[last];
        _index.Remove(group);
        _groups.RemoveAt(last);
        _volumes.RemoveAt(last);
    }
}
