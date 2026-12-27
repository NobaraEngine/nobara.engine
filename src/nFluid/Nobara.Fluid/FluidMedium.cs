// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using System.Runtime.CompilerServices;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;
using Nobara.Physics;
using Nobara.Voxel;

namespace Nobara.Fluid;

/// <summary>
/// Describes the fluids of the terrain to nPhysics, on the server and on its
/// clients, each from its own layer. Created only when nPhysics is active.
/// </summary>
/// <remarks>
/// A cell is filled from its bottom, by its amount out of its capacity. The
/// places are computed from the chunk of the point asked, in whole cells, so
/// that they stay exact far from the origin. Nothing read from a chunk is kept
/// from one call to the next.
/// </remarks>
[UsesOptionalDependency(ModuleId)]
internal static class FluidMedium
{
    /// <summary>The identifier of nPhysics.</summary>
    public const string ModuleId = "nobara.physics";

    /// <summary>The speed of a current at its strongest, as a share of the speed at which the fluid spreads over the cells.</summary>
    public const float CurrentShare = 0.25f;

    /// <summary>The slope, in blocks, up to which a fluid is still: a volume at rest keeps one unit between two cells.</summary>
    private const float StillSlope = 4f / FluidCell.Full;

    /// <summary>What a slope is multiplied by to give the share of the strongest current: an eighth of a block gives all of it.</summary>
    private const float SlopeGain = 8;

    /// <summary>The most columns read along a horizontal axis of a box.</summary>
    private const int MostColumns = 4;

    /// <summary>Adds the fluids of a context to its physics.</summary>
    /// <returns>What takes them away, when disposed.</returns>
    public static IDisposable Add(ModuleContext context, FluidLayer layer, FluidRegistry fluids) =>
        context.Resolve<IPhysicsSystem>().AddMediumProvider(context, new Provider(context.Resolve<IVoxelWorlds>(), context.Resolve<IGameTime>(), layer, fluids));

    private sealed class Provider : IMediumProvider
    {
        private readonly IVoxelWorlds _worlds;
        private readonly IGameTime _time;
        private readonly FluidLayer _layer;
        private readonly FluidRegistry _fluids;
        private readonly Dictionary<DimensionId, Grid> _terrains = [];

        public Provider(IVoxelWorlds worlds, IGameTime time, FluidLayer layer, FluidRegistry fluids) => (_worlds, _time, _layer, _fluids) = (worlds, time, layer, fluids);

        [HotPath]
        public bool TrySample(DimensionId dimension, in WorldPosition position, out MediumSample sample)
        {
            sample = default;
            if (!TryGetTerrain(dimension, out Grid? terrain)) return false;
            var cells = new Cells(_layer, terrain!, position);
            (int x, int y, int z) = ((int)MathF.Floor(position.Local.X), (int)MathF.Floor(position.Local.Y), (int)MathF.Floor(position.Local.Z));
            if (!cells.HasFluid(x, y, z) || !cells.TryRead(x, y, z, out Site site) || site.Cell.IsEmpty || position.Local.Y >= y + site.Fill) return false;
            if (_fluids.Get(site.Cell) is not { } fluid) return false;
            sample = new MediumSample(fluid.Density, fluid.Drag, GetCurrent(ref cells, x, y, z, site, fluid));
            return true;
        }

        [HotPath]
        public bool TrySampleBox(DimensionId dimension, in WorldPosition center, Vector3 halfSize, out MediumBoxSample sample)
        {
            sample = default;
            if (!TryGetTerrain(dimension, out Grid? terrain)) return false;
            var cells = new Cells(_layer, terrain!, center);
            var x = new Span(center.Local.X, halfSize.X);
            var y = new Span(center.Local.Y, halfSize.Y);
            var z = new Span(center.Local.Z, halfSize.Z);
            float filled = 0;
            float density = 0;
            float drag = 0;
            Vector3 current = default;
            for (int i = 0; i < z.Columns; i++)
            {
                (int cellZ, float depth) = z.GetColumn(i);
                for (int j = 0; j < x.Columns; j++)
                {
                    (int cellX, float width) = x.GetColumn(j);
                    Vector3 columnCurrent = default;
                    bool isUnderSurface = false;
                    for (int cellY = y.Last; cellY >= y.First; cellY--)
                    {
                        if (!cells.HasFluid(cellX, cellY, cellZ))
                        {
                            // Down to the lowest cell of this chunk, then to the next one.
                            cellY &= ~(VoxelCoordinates.ChunkSize - 1);
                            continue;
                        }

                        if (!cells.TryRead(cellX, cellY, cellZ, out Site site) || site.Cell.IsEmpty) continue;
                        double height = Math.Min(y.Upper, cellY + (double)site.Fill) - Math.Max(y.Lower, cellY);
                        if (height <= y.Touch || _fluids.Get(site.Cell) is not { } fluid) continue;
                        if (!isUnderSurface)
                        {
                            columnCurrent = GetCurrent(ref cells, cellX, cellY, cellZ, site, fluid);
                            isUnderSurface = true;
                        }

                        float part = (float)(height / (y.Upper - y.Lower)) * width * depth;
                        filled += part;
                        density += fluid.Density * part;
                        drag += fluid.Drag * part;
                        current += columnCurrent * part;
                    }
                }
            }

            if (filled <= 0) return false;
            sample = new MediumBoxSample(Math.Min(1, filled), new MediumSample(density / filled, drag / filled, current / filled));
            return true;
        }

        /// <summary>
        /// Gets the velocity of the fluid of a cell: down in a fall, or else toward
        /// the lower cells and over the edge of a fall, as the surface shows it.
        /// </summary>
        [HotPath]
        private Vector3 GetCurrent(ref Cells cells, int x, int y, int z, in Site site, Fluid fluid)
        {
            float speed = CurrentShare * (float)_time.TickRate / fluid.Viscosity;
            FluidCell cell = site.Cell;
            if (!cell.IsSource && !cell.IsReservoir && (fluid.Mode == FluidMode.Levels || cell.Amount < site.Capacity.Amount)
                && cells.TryRead(x, y + 1, z, out Site above) && above.Cell.Holds(fluid) && site.Capacity.IsOpenTo(BlockFace.Up, above.Capacity))
            {
                return new Vector3(0, -speed, 0);
            }

            var slope = new Vector3(
                GetDrop(ref cells, x + 1, y, z, BlockFace.East, site, fluid) - GetDrop(ref cells, x - 1, y, z, BlockFace.West, site, fluid),
                0,
                GetDrop(ref cells, x, y, z + 1, BlockFace.South, site, fluid) - GetDrop(ref cells, x, y, z - 1, BlockFace.North, site, fluid));
            float length = slope.Length();
            return length <= StillSlope ? default : slope * (speed * Math.Min(1 / length, SlopeGain));
        }

        /// <summary>Gets how much lower the fluid stands behind a face; below 0 when it stands higher.</summary>
        [HotPath]
        private static float GetDrop(ref Cells cells, int x, int y, int z, BlockFace face, in Site site, Fluid fluid)
        {
            if (!cells.TryRead(x, y, z, out Site next) || !site.Capacity.IsOpenTo(face, next.Capacity)) return 0;
            if (next.Cell.Holds(fluid)) return site.Fill - next.Fill;
            return next.Cell.IsEmpty && cells.TryRead(x, y - 1, z, out Site under) && under.Cell.Holds(fluid) ? site.Fill : 0;
        }

        // To look for the terrain of a dimension allocates: it is kept as long as it exists.
        [HotPath]
        private bool TryGetTerrain(DimensionId dimension, out Grid? terrain)
        {
            if (_terrains.TryGetValue(dimension, out terrain) && !terrain.IsDestroyed) return true;
            return FindTerrain(dimension, out terrain);
        }

        [AllocatingWork("The terrain of a dimension is looked for once per world.")]
        private bool FindTerrain(DimensionId dimension, out Grid? terrain)
        {
            if (_worlds.TryGetTerrain(dimension, out terrain))
            {
                _terrains[dimension] = terrain!;
                return true;
            }

            _terrains.Remove(dimension);
            return false;
        }
    }

    /// <summary>What a cell holds, and how much of its height that is, from 0 to 1.</summary>
    private readonly struct Site
    {
        [HotPath]
        public Site(FluidCell cell, in FluidCapacity capacity)
        {
            Cell = cell;
            Capacity = capacity;
            Fill = cell.IsEmpty || capacity.Amount == 0 ? 0 : Math.Min(1, cell.Amount / (float)capacity.Amount);
        }

        public readonly FluidCell Cell;
        public readonly FluidCapacity Capacity;
        public readonly float Fill;
    }

    /// <summary>
    /// The cells that a box covers along an axis, counted from the chunk of its
    /// center. A cell that it only touches, by a rounding, is not one of them.
    /// </summary>
    private readonly struct Span
    {
        private const double MostTouch = 1e-4;

        [HotPath]
        public Span(float center, float halfSize)
        {
            double half = Math.Max(halfSize, MostTouch / 2);
            Touch = Math.Min(MostTouch, half / 2);
            (double lower, double upper) = ((double)center - half, (double)center + half);
            First = (int)Math.Floor(lower + Touch);
            Last = (int)Math.Ceiling(upper - Touch) - 1;
            Lower = Math.Max(lower, First);
            Upper = Math.Min(upper, Last + 1.0);
        }

        public readonly int First;
        public readonly int Last;
        public readonly double Lower;
        public readonly double Upper;

        /// <summary>The length under which a cell counts as touched only.</summary>
        public readonly double Touch;

        /// <summary>Gets how many columns stand for the box: every cell, or a few of a large box.</summary>
        public int Columns { [HotPath] get => Math.Min(Last - First + 1, MostColumns); }

        /// <summary>Gets a column, and the share of the box that it stands for.</summary>
        [HotPath]
        public (int Cell, float Share) GetColumn(int index)
        {
            double length = Upper - Lower;
            if (Last - First >= MostColumns) return ((int)Math.Floor(Lower + ((index + 0.5) * length / MostColumns)), 1f / MostColumns);
            int cell = First + index;
            return (cell, (float)((Math.Min(Upper, cell + 1.0) - Math.Max(Lower, cell)) / length));
        }
    }

    /// <summary>Reads cells around a place, and looks for each chunk once as long as they are in the same 2 × 2 × 2 ones.</summary>
    private ref struct Cells
    {
        private readonly FluidLayer _layer;
        private readonly Grid _terrain;
        private readonly int _chunkX;
        private readonly int _chunkY;
        private readonly int _chunkZ;
        private Found _found;

        [HotPath]
        public Cells(FluidLayer layer, Grid terrain, in WorldPosition origin) =>
            (_layer, _terrain, _chunkX, _chunkY, _chunkZ) = (layer, terrain, origin.ChunkX, origin.ChunkY, origin.ChunkZ);

        /// <summary>Tells whether the chunk of a cell is in memory and may hold fluid.</summary>
        [HotPath]
        public bool HasFluid(int x, int y, int z) => Find(x, y, z).HasFluid;

        /// <summary>Reads a cell.</summary>
        /// <returns><see langword="false"/> when its chunk is not in memory.</returns>
        [HotPath]
        public bool TryRead(int x, int y, int z, out Site site)
        {
            Slot slot = Find(x, y, z);
            if (slot.Chunk is not { } chunk)
            {
                site = default;
                return false;
            }

            const int Mask = VoxelCoordinates.ChunkSize - 1;
            int index = VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x & Mask, y & Mask, z & Mask));
            site = new Site(slot.HasFluid ? _layer.Get(chunk, index) : FluidCell.Empty, _layer.GetCapacity(chunk, index));
            return true;
        }

        [HotPath]
        private Slot Find(int x, int y, int z)
        {
            (x, y, z) = (x >> 5, y >> 5, z >> 5);
            int at = (x & 1) | ((y & 1) << 1) | ((z & 1) << 2);
            Slot slot = _found[at];
            if (slot.IsKnown && slot.X == x && slot.Y == y && slot.Z == z) return slot;
            _terrain.Storage.TryGetChunk(new ChunkCoordinate(_chunkX + x, _chunkY + y, _chunkZ + z), out Chunk? chunk);
            slot = new Slot { IsKnown = true, X = x, Y = y, Z = z, Chunk = chunk, HasFluid = chunk is not null && _layer.HasFluid(chunk) };
            _found[at] = slot;
            return slot;
        }
    }

    private struct Slot
    {
        public Chunk? Chunk;
        public int X;
        public int Y;
        public int Z;
        public bool IsKnown;
        public bool HasFluid;
    }

    [InlineArray(8)]
    private struct Found
    {
        private Slot _slot;
    }
}
