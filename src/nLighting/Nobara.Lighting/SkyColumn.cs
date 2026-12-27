// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Lighting;

/// <summary>
/// The direct sky of one column of chunks of a grid: the sky that falls
/// straight down each column of blocks. It is full above the highest cell that
/// filters it, loses the filter of each cell it crosses and nothing else, and
/// ends at the highest opaque block, as nLighting last read it from nVoxel.
/// </summary>
/// <remarks>
/// The direct sky never grows on its way down, so a column of blocks keeps one
/// height per level: the highest cell where the direct sky is at most that
/// level. Without a filter, the heights of every level are the one of the
/// opaque block, and only <see cref="Heights"/> is kept. Written on the loop
/// thread between rounds; read by the propagation jobs.
/// </remarks>
internal sealed class SkyColumn
{
    /// <summary>The height of a column whose height is unknown: no cell is under an opaque block.</summary>
    public const int Unknown = int.MinValue;

    /// <summary>The full sky.</summary>
    public const int Full = 15;

    private const int Columns = 32 * 32;

    // The levels under the last one, which Heights holds.
    private const int Lower = Full - 1;

    private int[]? _steps;
    private int[]? _opaque;

    public SkyColumn() => Array.Fill(Heights, Unknown);

    /// <summary>The highest cell of each column of blocks that is not in full direct sky, by <c>x + 32 z</c>.</summary>
    public int[] Heights { [HotPath] get; } = new int[Columns];

    /// <summary>The highest opaque block of each column of blocks.</summary>
    public int[] Opaque => _opaque ?? Heights;

    /// <summary>Whether a filter ever took light from the direct sky of the column, so that levels between 0 and 15 may exist.</summary>
    public bool HasSteps => _steps is not null;

    /// <summary>The chunks of the column that have light, from the highest one down.</summary>
    public List<LightChunk> Chunks { get; } = [];

    /// <summary>Gets the direct sky of a cell, from 0 to 15.</summary>
    /// <param name="at">The column of blocks, by <c>x + 32 z</c>.</param>
    /// <param name="y">The coordinate of the cell along Y.</param>
    [HotPath]
    public int LevelAt(int at, int y)
    {
        if (y > Heights[at]) return Full;
        return _steps is null ? 0 : LevelAt(_steps.AsSpan(at * Lower, Lower), y);
    }

    /// <summary>Adds a chunk that has light.</summary>
    public void Add(LightChunk chunk)
    {
        int index = 0;
        while (index < Chunks.Count && Chunks[index].BaseY > chunk.BaseY) index++;
        Chunks.Insert(index, chunk);
    }

    /// <summary>Tells whether a cell of the chunks may filter the sky.</summary>
    public bool AnyFilter()
    {
        foreach (LightChunk chunk in Chunks)
        {
            if (chunk.FiltersSky || chunk.SkyAbove is not null) return true;
        }

        return false;
    }

    /// <summary>Makes room for the levels between 0 and 15.</summary>
    public void AddSteps()
    {
        if (_steps is not null) return;
        _opaque = [.. Heights];
        _steps = new int[Columns * Lower];
        for (int at = 0; at < Columns; at++) _steps.AsSpan(at * Lower, Lower).Fill(Heights[at]);
    }

    /// <summary>Finds the heights of the levels of a column of blocks, from its highest opaque block and the filters above it.</summary>
    /// <param name="at">The column of blocks.</param>
    /// <param name="opaque">Its highest opaque block.</param>
    /// <param name="states">The light of every block state.</param>
    /// <param name="heights">Receives, for each level from 0 to 14, the highest cell where the direct sky is at most that level.</param>
    public void Find(int at, int opaque, StateLight[] states, Span<int> heights)
    {
        int level = Full;
        foreach (LightChunk chunk in Chunks)
        {
            if (level == 0 || chunk.BaseY + 31 <= opaque) break;
            if (chunk.SkyAbove is { } above)
            {
                while (level > above[at]) heights[--level] = chunk.BaseY + 32;
            }

            if (!chunk.FiltersSky) continue;
            for (int y = 31; y >= 0 && level > 0 && chunk.BaseY + y > opaque; y--)
            {
                int left = Math.Max(level - chunk.SkyFilterOf(at + (Columns * y), states), 0);
                while (level > left) heights[--level] = chunk.BaseY + y;
            }
        }

        heights[..level].Fill(opaque);
    }

    /// <summary>Copies the heights of the levels of a column of blocks, as <see cref="Find"/> gives them.</summary>
    public void CopyTo(int at, Span<int> heights)
    {
        if (_steps is null) heights[..Lower].Fill(Heights[at]);
        else _steps.AsSpan(at * Lower, Lower).CopyTo(heights);
        heights[Lower] = Heights[at];
    }

    /// <summary>Writes what <see cref="Find"/> gave, once <see cref="AddSteps"/> made room.</summary>
    public void Set(int at, int opaque, ReadOnlySpan<int> heights)
    {
        _opaque![at] = opaque;
        Heights[at] = heights[Lower];
        heights[..Lower].CopyTo(_steps.AsSpan(at * Lower, Lower));
    }

    /// <summary>Gets the direct sky of a cell from the heights of the levels under it.</summary>
    [HotPath]
    public static int LevelAt(ReadOnlySpan<int> heights, int y)
    {
        // Most cells under a filter are in the dark, under the ground.
        if (y <= heights[0]) return 0;
        int level = heights.Length;
        while (y <= heights[level - 1]) level--;
        return level;
    }
}
