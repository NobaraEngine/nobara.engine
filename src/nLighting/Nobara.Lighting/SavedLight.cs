// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;
using Nobara.Lighting.Schemas;
using Nobara.Save;
using Nobara.Voxel;

namespace Nobara.Lighting;

/// <summary>The light of a chunk as a save kept it, which fits the blocks of the chunk.</summary>
/// <param name="sky">The direct sky that entered the chunk from above in each column of blocks, from 0 to 15, or <see cref="Closed"/>, when the light was saved.</param>
/// <param name="values">The values, as <see cref="LightChunk.AsBytes"/> gave them.</param>
/// <param name="faces">The faces across which light may have come from another chunk, one bit per face.</param>
/// <param name="layers">What <see cref="LayerCells.GetDigest"/> gave for the light layers of the chunk.</param>
internal sealed class SavedLight(ReadOnlyMemory<byte> sky, ReadOnlyMemory<byte> values, int faces, ulong layers)
{
    /// <summary>The value of <see cref="Sky"/> under an opaque block above the chunk, which the height maps know.</summary>
    public const byte Closed = SkyColumn.Full + 1;

    /// <summary>The identifier of nSave, an optional dependency.</summary>
    public const string SaveModuleId = "nobara.save";

    public ReadOnlyMemory<byte> Sky { get; } = sky;

    public ReadOnlyMemory<byte> Values { get; } = values;

    public int Faces { get; } = faces;

    public ulong Layers { get; } = layers;

    /// <summary>Gets the sky that the filters above the chunk let through, or <see langword="null"/> when there were none.</summary>
    public byte[]? GetFilteredSky()
    {
        if (!Sky.Span.ContainsAnyInRange((byte)0, (byte)(SkyColumn.Full - 1))) return null;
        byte[] sky = Sky.ToArray();
        sky.AsSpan().Replace(Closed, (byte)SkyColumn.Full);
        return sky;
    }

    /// <summary>Gets or sets the chunk that receives it.</summary>
    public ChunkCoordinate Chunk { get; set; }
}

/// <summary>Saves the light of each chunk with its blocks, and gives it back when the chunk loads. Created only when nSave is active.</summary>
[UsesOptionalDependency(SavedLight.SaveModuleId)]
internal static class LightContributor
{
    /// <summary>Registers the light of a context in its saves.</summary>
    /// <param name="context">The context of nLighting, which initializes.</param>
    /// <param name="lighting">The light.</param>
    /// <param name="enabled">Whether light is saved. When it is not, the light that a world holds is left out, and dropped as its chunks are saved.</param>
    public static void Add(ModuleContext context, Lighting lighting, bool enabled) =>
        context.Resolve<ISaveParticipants>().AddToChunks(context, "light", new Contributor(lighting, enabled), new ChunkContributorOptions { Reads = [lighting.LightAccess] });

    private sealed class Contributor(Lighting lighting, bool enabled) : IChunkContributor<SavedLight, LightRecord>
    {
        public LightRecord? Capture(Grid terrain, Chunk chunk) => enabled ? lighting.Capture(terrain, chunk) : null;

        public SavedLight? Read(LightRecord message, uint version, ChunkContent content) => enabled && version == 1 ? lighting.Read(message, content) : null;

        public void Load(Grid terrain, ChunkCoordinate chunk, SavedLight content) => lighting.Restore(terrain, chunk, content);
    }
}
