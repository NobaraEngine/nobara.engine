// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Renderer;

namespace Nobara.Voxel.Renderer.Tests.Support;

/// <summary>The corners of the blocks, from the vertices of faces that go a little past them.</summary>
internal static class VertexCorners
{
    /// <summary>Gets the corner of a vertex, to the nearest sixteenth of a block: without <see cref="ChunkMesher.Overlap"/>.</summary>
    public static Vector3 Corner(this ChunkVertex vertex) =>
        new(MathF.Round(vertex.Position.X * 16) / 16, MathF.Round(vertex.Position.Y * 16) / 16, MathF.Round(vertex.Position.Z * 16) / 16);
}
