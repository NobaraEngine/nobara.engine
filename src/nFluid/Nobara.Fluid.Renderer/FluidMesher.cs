// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Renderer;
using Nobara.Voxel;
using Nobara.Voxel.Renderer;

namespace Nobara.Fluid.Renderer;

/// <summary>Draws the fluid layer for nVoxel.Renderer, and asks for the colors of the fluids.</summary>
internal sealed class FluidMesher(ModuleContext context, DenseChannelDefinition channel, IFluidRegistry fluids, IRenderResources resources, FluidBiomes? biomes) : ILayerMesher, ITintUser
{
    private const string PlaceholderTexture = "texture://Nobara/Voxel/Placeholder";

    private FluidBiomes? _biomes = biomes;
    private FluidVisuals? _requested;

    /// <summary>Gets what is drawn of each fluid.</summary>
    public FluidVisuals Visuals { [HotPath] get; private set; } = new([default], null);

    /// <summary>Gets or sets the heights of the fluids beside each block, set when the module starts.</summary>
    public FluidProfiles Profiles { [HotPath] get; set; } = null!;

    /// <inheritdoc/>
    public IReadOnlyList<DenseChannelDefinition> Channels { get; } = [channel];

    /// <inheritdoc/>
    public ChunkLayerMesher CreateChunkMesher() => new FluidChunkMesher(this, _biomes?.CreateFrozen());

    /// <summary>Gives the fluids their own colors, once nWorld is disabled.</summary>
    public void DropBiomes() => _biomes = null;

    /// <inheritdoc/>
    public void RequestTints(ITintPalette palette)
    {
        var visuals = new FluidVisual[fluids.Fluids.Count == 0 ? 1 : fluids.Fluids.Max(f => f.Index) + 1];
        visuals[0] = new FluidVisual(resources.GetTexture(PlaceholderTexture).Location, ChunkCategory.Opaque, 0, FluidVisuals.FlowOf(5), true);
        foreach (Fluid fluid in fluids.Fluids)
        {
            RenderTexture? texture = null;
            if (fluid.Texture is { } id && !resources.TryGetTexture(id, out texture))
            {
                context.Logger.Warning($"The texture '{id}' of '{fluid.ObjectId}' does not exist: the fluid has the texture of a missing block.");
            }

            visuals[fluid.Index] = new FluidVisual(
                texture?.Location ?? visuals[0].Texture,
                texture is not null && IsTransparent(texture) ? ChunkCategory.Transparent : ChunkCategory.Opaque,
                palette.Request(fluid.Color.R, fluid.Color.G, fluid.Color.B, fluid.ObjectId),
                FluidVisuals.FlowOf(fluid.Viscosity),
                fluid.Mode == FluidMode.Levels);
        }

        _requested = new FluidVisuals(visuals, _biomes?.Request(palette, fluids.Fluids, visuals.Length));
    }

    /// <inheritdoc/>
    public void ApplyTints() => Visuals = _requested ?? Visuals;

    private static bool IsTransparent(RenderTexture texture)
    {
        ReadOnlySpan<byte> texels = texture.Texels.Span;
        for (int i = 3; i < texels.Length; i += 4)
        {
            if (texels[i] < 255) return true;
        }

        return false;
    }
}

/// <summary>
/// Meshes the fluid of one chunk. The height of the surface at a corner comes
/// from the four cells around it, which two chunks that share the corner both
/// copy: they find the same height.
/// </summary>
internal sealed class FluidChunkMesher(FluidMesher owner, FrozenBiomes? biomes) : ChunkLayerMesher
{
    private const int One = FluidProfile.One;
    private const int StepX = 1;
    private const int StepZ = LayerMeshContext.Size;
    private const int StepY = LayerMeshContext.Size * LayerMeshContext.Size;
    private const int Chunk = VoxelCoordinates.ChunkSize;

    // The copy that tells the streams: two cells around the chunk, and three above it.
    private const int Around = 2;
    private const int Above = 3;
    private const int WideZ = Chunk + (2 * Around);
    private const int WideY = WideZ * WideZ;
    private const int WideVolume = WideY * (Chunk + Around + Above);

    /// <summary>The mark of a cell whose fluid goes on in the cell above, beside its height.</summary>
    private const ushort Joined = 0x8000;

    /// <summary>What separates the faces of a fluid from those of a block in the same plane, so that neither shows through the other.</summary>
    private const int Inset = 4;

    /// <summary>The difference of height between two cells, in all directions, under which the fluid looks still.</summary>
    private const float StillSlope = 16;

    private static ReadOnlySpan<BlockFace> Sides { [HotPath] get => [BlockFace.West, BlockFace.East, BlockFace.North, BlockFace.South]; }

    private readonly ushort[] _heights = new ushort[LayerMeshContext.Size * LayerMeshContext.Size * LayerMeshContext.Size];
    private readonly ulong[] _flat = new ulong[Chunk * Chunk];

    // The cells and the blocks of the chunk and of what is around it, then the cells as they are drawn: whether a piece
    // belongs to a stream depends on the cells around it, which the chunk beside must see the same way.
    private readonly uint[] _cells = new uint[WideVolume];
    private readonly uint[] _blocks = new uint[WideVolume];
    private readonly uint[] _wide = new uint[WideVolume];
    private readonly uint[] _drawn = new uint[LayerMeshContext.Size * LayerMeshContext.Size * LayerMeshContext.Size];
    private FluidVisuals _visuals = null!;
    private FluidProfiles _profiles = null!;
    private bool _hasBiomes;

    [HotPath]
    public override bool TryFreeze(Grid grid, ChunkCoordinate chunk)
    {
        _visuals = owner.Visuals;
        _profiles = owner.Profiles;
        _hasBiomes = biomes is not null && _visuals.HasBiomeTints && biomes.TryFreeze(grid, chunk);
        if (_visuals.HasVolumes)
        {
            // What the context does not hold: the layers under and above it, then its four sides.
            const int Low = -Around;
            const int High = Chunk + Around;
            Freeze(grid, chunk, (Low, High), (Low, -1), (Low, High));
            Freeze(grid, chunk, (Low, High), (Chunk + 1, Chunk + Above), (Low, High));
            Freeze(grid, chunk, (Low, -1), (-1, Chunk + 1), (Low, High));
            Freeze(grid, chunk, (Chunk + 1, High), (-1, Chunk + 1), (Low, High));
            Freeze(grid, chunk, (-1, Chunk + 1), (-1, Chunk + 1), (Low, -1));
            Freeze(grid, chunk, (-1, Chunk + 1), (-1, Chunk + 1), (Chunk + 1, High));
        }

        return true;
    }

    // Copies the cells and the blocks of a box, from its lowest corner to its highest one, excluded, whichever chunks they are in.
    [HotPath]
    private void Freeze(Grid grid, ChunkCoordinate chunk, (int From, int To) x, (int From, int To) y, (int From, int To) z)
    {
        const int Mask = Chunk - 1;
        uint absent = grid.Residency == GridResidency.Kept ? 0 : LayerMeshContext.NotLoaded;
        for (int y0 = y.From, y1; y0 < y.To; y0 = y1)
        {
            y1 = Math.Min(y.To, (y0 | Mask) + 1);
            for (int z0 = z.From, z1; z0 < z.To; z0 = z1)
            {
                z1 = Math.Min(z.To, (z0 | Mask) + 1);
                for (int x0 = x.From, x1; x0 < x.To; x0 = x1)
                {
                    x1 = Math.Min(x.To, (x0 | Mask) + 1);
                    bool isLoaded = grid.Storage.TryGetChunk(new ChunkCoordinate(chunk.X + (x0 >> 5), chunk.Y + (y0 >> 5), chunk.Z + (z0 >> 5)), out Chunk? source);
                    int start = WideIndex(x0, y0, z0);
                    if (isLoaded)
                    {
                        source!.CopyChannel(
                            owner.Channels[0],
                            new LocalBlockCoordinate(x0 & Mask, y0 & Mask, z0 & Mask),
                            new LocalBlockCoordinate((x1 - 1) & Mask, (y1 - 1) & Mask, (z1 - 1) & Mask),
                            _cells.AsSpan(start),
                            WideZ,
                            WideY);
                    }

                    bool isUniform = !isLoaded || source!.Palette.IsUniform;
                    uint uniform = isLoaded && isUniform ? source!.Palette.GetEntry(0) : absent;
                    for (int row = 0; row < (y1 - y0) * (z1 - z0); row++)
                    {
                        (int dy, int dz) = Math.DivRem(row, z1 - z0);
                        int at = start + (dy * WideY) + (dz * WideZ);
                        if (!isLoaded) _cells.AsSpan(at, x1 - x0).Clear();
                        if (isUniform)
                        {
                            _blocks.AsSpan(at, x1 - x0).Fill(uniform);
                            continue;
                        }

                        int local = VoxelCoordinates.ToIndex(new LocalBlockCoordinate(x0 & Mask, (y0 + dy) & Mask, (z0 + dz) & Mask));
                        for (int i = 0; i < x1 - x0; i++) _blocks[at + i] = source!.GetState(local + i);
                    }
                }
            }
        }
    }

    [HotPath]
    private static int WideIndex(int x, int y, int z) => ((y + Around) * WideY) + ((z + Around) * WideZ) + x + Around;

    [HotPath]
    public override void Mesh(in LayerMeshContext chunk, LayerMeshWriter writer)
    {
        ReadOnlySpan<uint> states = chunk.States;
        ReadOnlySpan<uint> values = _visuals.HasVolumes ? DrawVolumes(chunk.GetChannel(0), states) : chunk.GetChannel(0);
        ComputeHeights(values, states);
        for (int y = 0; y < Chunk; y++)
        {
            bool hasFlat = false;
            for (int z = 0; z < Chunk; z++)
            {
                int i = LayerMeshContext.IndexOf(0, y, z);
                for (int x = 0; x < Chunk; x++, i++)
                {
                    FluidCell cell = FluidCell.FromRaw(values[i]);
                    if (!cell.IsEmpty && !IsInside(values, i, cell.FluidIndex)) hasFlat |= MeshCell(chunk, writer, values, states, new Cell(x, y, z, i, cell));
                }
            }

            if (hasFlat) MergeFlat(chunk, writer, values, y);
        }
    }

    // A cell among others of its fluid shows nothing: the most common case in a lake.
    [HotPath]
    private bool IsInside(ReadOnlySpan<uint> values, int i, int fluid) =>
        (_heights[i] & Joined) != 0
        && Holds(values[i - StepY], fluid) && Holds(values[i - StepX], fluid) && Holds(values[i + StepX], fluid)
        && Holds(values[i - StepZ], fluid) && Holds(values[i + StepZ], fluid);

    [HotPath]
    private static bool Holds(uint value, int fluid) => FluidCell.FromRaw(value).FluidIndex == fluid;

    // Gives the cells of the context as they are drawn.
    [HotPath]
    private ReadOnlySpan<uint> DrawVolumes(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states)
    {
        for (int row = 0; row < StepZ * StepZ; row++)
        {
            (int y, int z) = Math.DivRem(row, StepZ);
            int wide = WideIndex(-1, y - 1, z - 1);
            values.Slice(row * StepZ, StepZ).CopyTo(_cells.AsSpan(wide));
            states.Slice(row * StepZ, StepZ).CopyTo(_blocks.AsSpan(wide));
        }

        _cells.CopyTo(_wide, 0);
        JoinStreams(_cells, _blocks);
        JoinEdges(_cells, _blocks);
        Settle(_wide, _blocks);
        for (int row = 0; row < StepZ * StepZ; row++)
        {
            (int y, int z) = Math.DivRem(row, StepZ);
            _wide.AsSpan(WideIndex(-1, y - 1, z - 1), StepZ).CopyTo(_drawn.AsSpan(row * StepZ));
        }

        return _drawn;
    }

    // A small flow of a volume falls one cell at a time, with an empty cell between two pieces: these cells are drawn full, as one stream.
    [HotPath]
    private void JoinStreams(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states)
    {
        for (int i = WideY; i < values.Length - WideY; i++)
        {
            // Any amount shows as a full cell: the fluid goes on above.
            uint above = values[i + WideY];
            if (above != 0 && values[i] == 0 && IsGap(values, states, i, FluidCell.FromRaw(above).FluidIndex)) _wide[i] = above;
        }
    }

    // The first cell of a stream, beside the edge that it leaves, is empty every other step too, and the edge holds more until it gives again.
    // Both are drawn as they are at the other step: the edge has shared what it holds with that cell.
    [HotPath]
    private void JoinEdges(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states)
    {
        for (int i = WideY; i < values.Length; i++)
        {
            if (values[i - WideY] == 0 || (values[i] | states[i]) != 0) continue;
            FluidCell under = FluidCell.FromRaw(values[i - WideY]);
            if (under.IsEmpty || under.Amount > FluidCell.Full / 2 || _visuals.Get(under.FluidIndex).FallsFromSources || !_profiles.AreOpen(states[i - WideY], BlockFace.Up, 0)) continue;
            int most = 0;
            foreach (BlockFace face in Sides)
            {
                if (!TryGetEdge(values, states, i, face, under.FluidIndex, out int edge)) continue;
                FluidCell cell = FluidCell.FromRaw(values[edge]);
                if (cell.Amount <= under.Amount) continue;

                // At a steady flow, each step takes the edge from 5/7 of what feeds it to 3/7, and back.
                int share = Math.Max(1, cell.Amount * 3 / 5);
                _wide[edge] = cell.WithAmount(share).Raw;
                most = Math.Max(most, share);
            }

            if (most != 0) _wide[i] = under.WithAmount(most).Raw;
        }
    }

    // The cell behind a face is an edge when it holds the fluid and stands on something else.
    [HotPath]
    private bool TryGetEdge(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, int i, BlockFace face, int fluid, out int edge)
    {
        (int z, int x) = Math.DivRem(i % WideY, WideZ);
        (bool isInside, int step) = face switch
        {
            BlockFace.West => (x > 0, -StepX),
            BlockFace.East => (x < WideZ - 1, StepX),
            BlockFace.North => (z > 0, -WideZ),
            _ => (z < WideZ - 1, WideZ),
        };
        edge = i + step;
        return isInside && Holds(values[edge], fluid) && states[edge - WideY] != 0 && !Holds(values[edge - WideY], fluid) && _profiles.AreOpen(states[i], face, states[edge]);
    }

    // Whether a cell of air separates two pieces of a volume that falls.
    [HotPath]
    private bool IsGap(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, int i, int fluid) =>
        FluidCell.FromRaw(values[i]).IsEmpty && states[i] == 0
        && Holds(values[i + WideY], fluid) && Holds(values[i - WideY], fluid) && !_visuals.Get(fluid).FallsFromSources
        && _profiles.AreOpen(0, BlockFace.Up, states[i + WideY]) && _profiles.AreOpen(states[i - WideY], BlockFace.Up, 0);

    // The last layer of a volume that goes down leaves little over cells that are not full any more: it is drawn in them, as it will be once it has fallen.
    [HotPath]
    private void Settle(Span<uint> values, ReadOnlySpan<uint> states)
    {
        for (int i = WideY; i < values.Length - (2 * WideY); i++)
        {
            if (values[i] == 0 || values[i + WideY] == 0 || (states[i] | states[i + WideY]) != 0) continue;
            FluidCell cell = FluidCell.FromRaw(values[i]);
            int fluid = cell.FluidIndex;
            if (cell.IsEmpty || cell.Amount == FluidCell.Full || !Holds(values[i + WideY], fluid) || Holds(values[i + (2 * WideY)], fluid) || _visuals.Get(fluid).FallsFromSources) continue;

            // Only on a volume that lies on something: the pieces of a stream stay where they are.
            if (states[i - WideY] == 0 && !IsPool(values[i], fluid)) continue;
            FluidCell above = FluidCell.FromRaw(values[i + WideY]);
            int fall = Math.Min(above.Amount, FluidCell.Full - cell.Amount);
            values[i] = cell.WithAmount(cell.Amount + fall).Raw;
            values[i + WideY] = above.WithAmount(above.Amount - fall).Raw;
        }
    }

    // The height of the surface of each cell, and whether its fluid goes on above.
    [HotPath]
    private void ComputeHeights(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states)
    {
        for (int y = 0; y < Chunk; y++)
        {
            int start = LayerMeshContext.IndexOf(-1, y, -1);
            for (int i = start; i < start + StepY; i++)
            {
                FluidCell cell = FluidCell.FromRaw(values[i]);
                if (cell.IsEmpty)
                {
                    _heights[i] = 0;
                }
                else if (Holds(values[i + StepY], cell.FluidIndex) && _profiles.AreOpen(states[i], BlockFace.Up, states[i + StepY]))
                {
                    _heights[i] = One | Joined;
                }
                else
                {
                    _heights[i] = (ushort)_profiles[states[i]].GetHeight(cell.Amount);
                }
            }
        }
    }

    // The height at the corner between four cells, the lowest of which is given: full under a fall, else the mean of the cells that hold the fluid.
    // The edge of a volume that lies on more of it goes down to it, without a step.
    [HotPath]
    private int Corner(ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, int i, int fluid)
    {
        (int sum, int count, int cap) = (0, 0, One);
        (bool isEdge, bool isOnMore) = (false, true);
        for (int k = 0; k < 4; k++)
        {
            int cell = i + ((k & 1) * StepX) + ((k >> 1) * StepZ);
            if (!Holds(values[cell], fluid))
            {
                isEdge |= (values[cell] | states[cell]) == 0 && IsPool(values[cell - StepY], fluid);
                continue;
            }

            int height = _heights[cell];
            if ((height & Joined) != 0) return One;
            sum += height;
            count++;
            isOnMore &= Holds(values[cell - StepY], fluid);
            if (states[cell + StepY] is not (0 or LayerMeshContext.NotLoaded)) cap = One - Inset;
        }

        return isEdge && isOnMore ? 0 : Math.Min((sum + (count / 2)) / count, cap);
    }

    // A piece of a small flow that falls holds less: it left its edge by halves.
    [HotPath]
    private bool IsPool(uint value, int fluid) => Holds(value, fluid) && FluidCell.FromRaw(value).Amount > FluidCell.Full / 2 && !_visuals.Get(fluid).FallsFromSources;

    // Returns whether the surface of the cell is flat and still, and waits in the layer to join others.
    [HotPath]
    private bool MeshCell(in LayerMeshContext chunk, LayerMeshWriter writer, ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, Cell cell)
    {
        (int i, int fluid, uint state) = (cell.Index, cell.Content.FluidIndex, states[cell.Index]);
        FluidProfile profile = _profiles[state];
        ref readonly FluidVisual visual = ref _visuals.Get(fluid);
        bool isJoined = (_heights[i] & Joined) != 0;
        (int floor, int ceiling) = (profile.Floor, profile.Ceiling);
        int c00 = Math.Clamp(Corner(values, states, i - StepX - StepZ, fluid), floor, ceiling);
        int c10 = Math.Clamp(Corner(values, states, i - StepZ, fluid), floor, ceiling);
        int c01 = Math.Clamp(Corner(values, states, i - StepX, fluid), floor, ceiling);
        int c11 = Math.Clamp(Corner(values, states, i, fluid), floor, ceiling);
        Vector2 current = isJoined ? default : Current(chunk, values, states, i, fluid);
        int flow = current == default ? 0 : visual.Flow;
        var look = new Look(visual.Texture, visual.Category, chunk.GetLight(i), GetTint(cell, fluid));

        bool waits = false;
        if (!isJoined && !IsTopHidden(chunk, profile, i, Math.Min(Math.Min(c00, c10), Math.Min(c01, c11))))
        {
            bool isSeenFromInside = FluidCell.FromRaw(values[i + StepY]).IsEmpty;
            if (flow == 0 && c00 == c10 && c00 == c01 && c00 == c11 && isSeenFromInside)
            {
                _flat[(cell.Z * Chunk) + cell.X] = Key(c00, look, fluid);
                waits = true;
            }
            else
            {
                MeshSurface(writer, look, cell, (c00, c10, c01, c11), current, flow, isSeenFromInside);
            }
        }

        // A cell under another one falls, unless it is a source, or a volume at rest that fills its room.
        bool falls = isJoined && !cell.Content.IsSource && !cell.Content.IsReservoir && (visual.FallsFromSources || cell.Content.Amount < profile.Capacity.Amount);
        int sideFlow = falls ? visual.Flow : flow;
        MeshSide(chunk, writer, values, states, look, cell, BlockFace.West, -StepX, floor, c00, c01, sideFlow);
        MeshSide(chunk, writer, values, states, look, cell, BlockFace.East, StepX, floor, c11, c10, sideFlow);
        MeshSide(chunk, writer, values, states, look, cell, BlockFace.North, -StepZ, floor, c10, c00, sideFlow);
        MeshSide(chunk, writer, values, states, look, cell, BlockFace.South, StepZ, floor, c01, c11, sideFlow);
        if (!Holds(values[i - StepY], fluid) && !chunk.Hides(i - StepY, BlockFace.Up) && !chunk.Hides(i, BlockFace.Down) && (state == 0 || profile.Capacity.GetOpenings(BlockFace.Down) != 0))
        {
            MeshBottom(writer, look, cell, state != 0 || states[i - StepY] != 0 ? Inset : 0, FluidCell.FromRaw(values[i - StepY]).IsEmpty);
        }

        return waits;
    }

    // Only a surface at the top of the room touches what is above it.
    [HotPath]
    private static bool IsTopHidden(in LayerMeshContext chunk, FluidProfile profile, int i, int lowest)
    {
        if (chunk.Hides(i, BlockFace.Up)) return lowest >= profile.Ceiling - Inset;
        if (lowest < profile.Ceiling - Inset) return false;
        return (profile.Ceiling == One && chunk.Hides(i + StepY, BlockFace.Down)) || (profile.Ceiling < One && profile.Capacity.GetOpenings(BlockFace.Up) == 0);
    }

    // Where the fluid of a cell runs: toward the lower cells, and over the edge of a fall. Zero when it is still.
    [HotPath]
    private Vector2 Current(in LayerMeshContext chunk, ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, int i, int fluid)
    {
        Vector2 slope = new(
            Drop(chunk, values, states, i, StepX, BlockFace.East, fluid) - Drop(chunk, values, states, i, -StepX, BlockFace.West, fluid),
            Drop(chunk, values, states, i, StepZ, BlockFace.South, fluid) - Drop(chunk, values, states, i, -StepZ, BlockFace.North, fluid));
        float length = slope.Length();
        return length < StillSlope ? default : slope / length;
    }

    [HotPath]
    private int Drop(in LayerMeshContext chunk, ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, int i, int step, BlockFace face, int fluid)
    {
        int next = i + step;
        if (!_profiles.AreOpen(states[i], face, states[next])) return 0;
        int height = _heights[i];
        if (Holds(values[next], fluid)) return height - (_heights[next] & ~Joined);
        return FluidCell.FromRaw(values[next]).IsEmpty && Holds(values[next - StepY], fluid) ? height : 0;
    }

    [HotPath]
    private int GetTint(Cell cell, int fluid) => _hasBiomes ? _visuals.GetTint(fluid, biomes!.GetBiome(cell.X, cell.Y, cell.Z)) : _visuals.Get(fluid).Tint;

    // The corners are named after their X, then their Z.
    [HotPath]
    private static void MeshSurface(LayerMeshWriter writer, in Look look, Cell cell, (int C00, int C10, int C01, int C11) height, Vector2 current, int flow, bool isSeenFromInside)
    {
        Span<int> v =
        [
            Surface(writer, look, cell, 0, 1, height.C01, current, flow),
            Surface(writer, look, cell, 1, 1, height.C11, current, flow),
            Surface(writer, look, cell, 1, 0, height.C10, current, flow),
            Surface(writer, look, cell, 0, 0, height.C00, current, flow),
        ];
        Quad(writer, look.Category, v, isSeenFromInside);
    }

    // V grows along the current. The texture goes on from one cell to the next that runs the same way.
    [HotPath]
    private static int Surface(LayerMeshWriter writer, in Look look, Cell cell, int x, int z, int height, Vector2 current, int flow)
    {
        var position = new Vector3(cell.X + x, cell.Y + (height / (float)One), cell.Z + z);
        Vector2 uv = new(x, z);
        if (flow != 0)
        {
            Vector2 center = new(cell.X + 0.5f, cell.Z + 0.5f);
            Vector2 corner = new(x - 0.5f, z - 0.5f);
            Vector2 across = new(-current.Y, current.X);
            uv = new Vector2(Fraction(Vector2.Dot(center, across)) + Vector2.Dot(corner, across) + 1, Fraction(Vector2.Dot(center, current)) + Vector2.Dot(corner, current) + 1);
        }

        return writer.AddVertex(ChunkVertex.Flowing(position, uv, look.Texture, ChunkNormal.PositiveY, look.Light, flow, 0, look.Tint));
    }

    [HotPath]
    private static float Fraction(float value) => value - MathF.Floor(value);

    // The heights are those of the two corners of the face, from its left to its right seen from outside.
    [HotPath]
    private static void MeshSide(in LayerMeshContext chunk, LayerMeshWriter writer, ReadOnlySpan<uint> values, ReadOnlySpan<uint> states, in Look look, Cell cell, BlockFace face, int step, int floor, int left, int right, int flow)
    {
        int next = cell.Index + step;
        if ((left <= floor && right <= floor) || Holds(values[next], cell.Content.FluidIndex)) return;
        if (chunk.Hides(next, Opposite(face)) || chunk.Hides(cell.Index, face)) return;
        float inset = (states[cell.Index] | states[next]) == 0 ? 0 : Inset / (float)One;
        (Vector3 a, Vector3 b, ChunkNormal normal) = face switch
        {
            BlockFace.West => (new Vector3(inset, 0, 0), new Vector3(inset, 0, 1), ChunkNormal.NegativeX),
            BlockFace.East => (new Vector3(1 - inset, 0, 1), new Vector3(1 - inset, 0, 0), ChunkNormal.PositiveX),
            BlockFace.North => (new Vector3(1, 0, inset), new Vector3(0, 0, inset), ChunkNormal.NegativeZ),
            _ => (new Vector3(0, 0, 1 - inset), new Vector3(1, 0, 1 - inset), ChunkNormal.PositiveZ),
        };
        Span<int> v =
        [
            Side(writer, look, cell, a, 0, floor, normal, flow),
            Side(writer, look, cell, b, 1, floor, normal, flow),
            Side(writer, look, cell, b, 1, right, normal, flow),
            Side(writer, look, cell, a, 0, left, normal, flow),
        ];
        Quad(writer, look.Category, v, FluidCell.FromRaw(values[next]).IsEmpty);
    }

    // V grows downward, as the fluid falls.
    [HotPath]
    private static int Side(LayerMeshWriter writer, in Look look, Cell cell, Vector3 corner, float u, int height, ChunkNormal normal, int flow)
    {
        float y = height / (float)One;
        return writer.AddVertex(ChunkVertex.Flowing(new Vector3(cell.X, cell.Y + y, cell.Z) + corner, new Vector2(u, 1 - y), look.Texture, normal, look.Light, flow, 0, look.Tint));
    }

    [HotPath]
    private static void MeshBottom(LayerMeshWriter writer, in Look look, Cell cell, int inset, bool isSeenFromInside)
    {
        var corner = new Vector3(cell.X, cell.Y + (inset / (float)One), cell.Z);
        Span<int> v =
        [
            writer.AddVertex(new ChunkVertex(corner, new Vector2(0, 0), look.Texture, ChunkNormal.NegativeY, look.Light, 0, look.Tint)),
            writer.AddVertex(new ChunkVertex(corner + Vector3.UnitX, new Vector2(1, 0), look.Texture, ChunkNormal.NegativeY, look.Light, 0, look.Tint)),
            writer.AddVertex(new ChunkVertex(corner + new Vector3(1, 0, 1), new Vector2(1, 1), look.Texture, ChunkNormal.NegativeY, look.Light, 0, look.Tint)),
            writer.AddVertex(new ChunkVertex(corner + Vector3.UnitZ, new Vector2(0, 1), look.Texture, ChunkNormal.NegativeY, look.Light, 0, look.Tint)),
        ];
        Quad(writer, look.Category, v, isSeenFromInside);
    }

    // The renderer hides the back of a triangle: a face that is seen from inside the fluid has a second pair of them.
    [HotPath]
    private static void Quad(LayerMeshWriter writer, ChunkCategory category, ReadOnlySpan<int> v, bool isSeenFromInside)
    {
        writer.AddTriangle(category, v[0], v[1], v[2]);
        writer.AddTriangle(category, v[0], v[2], v[3]);
        if (!isSeenFromInside) return;
        writer.AddTriangle(category, v[0], v[2], v[1]);
        writer.AddTriangle(category, v[0], v[3], v[2]);
    }

    // Joins the flat and still surfaces of a layer into rectangles, and empties the layer.
    [HotPath]
    private void MergeFlat(in LayerMeshContext chunk, LayerMeshWriter writer, ReadOnlySpan<uint> values, int y)
    {
        for (int z = 0; z < Chunk; z++)
        {
            for (int x = 0; x < Chunk; x++)
            {
                ulong key = _flat[(z * Chunk) + x];
                if (key == 0) continue;
                int width = 1;
                while (x + width < Chunk && _flat[(z * Chunk) + x + width] == key) width++;
                int depth = 1;
                while (z + depth < Chunk && _flat.AsSpan(((z + depth) * Chunk) + x, width).IndexOfAnyExcept(key) < 0) depth++;
                for (int row = 0; row < depth; row++) _flat.AsSpan(((z + row) * Chunk) + x, width).Clear();

                int i = LayerMeshContext.IndexOf(x, y, z);
                int fluid = FluidCell.FromRaw(values[i]).FluidIndex;
                ref readonly FluidVisual visual = ref _visuals.Get(fluid);
                (ChunkLight light, int tint) = (chunk.GetLight(i), GetTint(new Cell(x, y, z, i, default), fluid));
                float top = y + (((int)(key & 0x7FF)) / (float)One);
                Span<int> v =
                [
                    writer.AddVertex(new ChunkVertex(new Vector3(x, top, z + depth), new Vector2(x, z + depth), visual.Texture, ChunkNormal.PositiveY, light, 0, tint)),
                    writer.AddVertex(new ChunkVertex(new Vector3(x + width, top, z + depth), new Vector2(x + width, z + depth), visual.Texture, ChunkNormal.PositiveY, light, 0, tint)),
                    writer.AddVertex(new ChunkVertex(new Vector3(x + width, top, z), new Vector2(x + width, z), visual.Texture, ChunkNormal.PositiveY, light, 0, tint)),
                    writer.AddVertex(new ChunkVertex(new Vector3(x, top, z), new Vector2(x, z), visual.Texture, ChunkNormal.PositiveY, light, 0, tint)),
                ];
                Quad(writer, visual.Category, v, isSeenFromInside: true);
            }
        }
    }

    // What two surfaces share to be one: the height (11 bits), the fluid (6), the tint (7), and the light (5 per channel). Never 0, since a cell holds a fluid.
    [HotPath]
    private static ulong Key(int height, in Look look, int fluid) =>
        (uint)height | ((ulong)fluid << 11) | ((ulong)look.Tint << 17) | (Half(look.Light.Sky) << 24) | (Half(look.Light.Red) << 29) | (Half(look.Light.Green) << 34) | (Half(look.Light.Blue) << 39);

    [HotPath]
    private static ulong Half(float light) => (ulong)(light * 2);

    [HotPath]
    private static BlockFace Opposite(BlockFace face) => face switch
    {
        BlockFace.West => BlockFace.East,
        BlockFace.East => BlockFace.West,
        BlockFace.North => BlockFace.South,
        _ => BlockFace.North,
    };

    /// <summary>A cell of the chunk that holds a fluid.</summary>
    [method: HotPath]
    private readonly record struct Cell(int X, int Y, int Z, int Index, FluidCell Content);

    /// <summary>What every vertex of a cell shares.</summary>
    [method: HotPath]
    private readonly record struct Look(TextureLocation Texture, ChunkCategory Category, ChunkLight Light, int Tint);
}
