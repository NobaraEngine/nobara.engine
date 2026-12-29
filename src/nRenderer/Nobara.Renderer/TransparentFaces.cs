// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers;
using System.Numerics;
using Nobara.Core;
using Nobara.Core.Jobs;
using Nobara.Core.Mathematics;

namespace Nobara.Renderer;

/// <summary>
/// The transparent triangles of a section, kept on the CPU so they can be
/// sorted from back to front when the camera moves: their indices as the
/// mesher gave them, the planes that separate them, and the order of the last
/// sort.
/// </summary>
/// <remarks>
/// The distance of a face to the camera does not tell which of two faces hides
/// the other: the center of a large pane may be farther than what is right
/// behind it. A plane between them does: what is on the side of the camera is
/// drawn last. The first sort splits the faces with such planes, across the
/// axes, into a tree that serves every camera. No plane of the tree cuts a face.
/// </remarks>
internal sealed class TransparentFaces
{
    /// <summary>The most faces that no plane separates and that are compared two by two; more are sorted by their centers.</summary>
    private const int MaxCompared = 64;

    private const int WholePlanes = WorldPosition.ChunkSize + 1;

    private int _nodeCount;

    private TransparentFaces(int triangles)
    {
        TriangleCount = triangles;
        Triangles = ArrayPool<uint>.Shared.Rent(triangles * 3);
        Sorted = ArrayPool<uint>.Shared.Rent(triangles * 3);
        Faces = ArrayPool<Face>.Shared.Rent(triangles);
        
        // A leaf holds a face at least, and so does a split that has a single part: there are fewer than two nodes per face.
        Nodes = ArrayPool<Node>.Shared.Rent(triangles * 2);
        Keys = ArrayPool<float>.Shared.Rent(triangles);
        Order = ArrayPool<int>.Shared.Rent(triangles);
    }

    private enum NodeKind : byte
    {
        /// <summary>A plane separates the faces.</summary>
        Split,

        /// <summary>The faces are in one plane: none hides another.</summary>
        Flat,

        /// <summary>No plane separates the faces without cutting one.</summary>
        Mixed,
    }

    public int TriangleCount { get; }

    /// <summary>Gets the number of faces: the triangles in a row that fill the same box, such as the two of a rectangle, are one.</summary>
    public int FaceCount { get; private set; }

    private uint[] Triangles { get; }

    private uint[] Sorted { get; }

    private Face[] Faces { get; }

    private Node[] Nodes { get; }

    private float[] Keys { get; }

    private int[] Order { get; }

    /// <summary>Gets or sets whether the faces were sorted once.</summary>
    public bool HasOrder { get; set; }

    /// <summary>Gets or sets the camera of the last sort, in blocks from the corner of the section.</summary>
    public Vector3 SortedFrom { get; set; }

    public static TransparentFaces Create(ReadOnlySpan<ChunkVertex> vertices, ReadOnlySpan<uint> indices)
    {
        var faces = new TransparentFaces(indices.Length / 3);
        indices.CopyTo(faces.Triangles);
        int count = 0;
        for (int i = 0; i < faces.TriangleCount * 3; i += 3)
        {
            Vector3 a = vertices[(int)indices[i]].Position;
            Vector3 b = vertices[(int)indices[i + 1]].Position;
            Vector3 c = vertices[(int)indices[i + 2]].Position;
            Vector3 min = Vector3.Min(Vector3.Min(a, b), c);
            Vector3 max = Vector3.Max(Vector3.Max(a, b), c);
            if (count > 0 && faces.Faces[count - 1].Min == min && faces.Faces[count - 1].Max == max)
            {
                faces.Faces[count - 1].Length += 3;
            }
            else
            {
                faces.Faces[count++] = new Face { Min = min, Max = max, Start = i, Length = 3 };
            }
        }

        faces.FaceCount = count;
        return faces;
    }

    /// <summary>Gets the triangles of the last sort.</summary>
    public ReadOnlySpan<uint> SortedIndices
    {
        [HotPath]
        get => Sorted.AsSpan(0, TriangleCount * 3);
    }

    /// <summary>
    /// Gets whether the camera moved enough since the last sort: farther than
    /// <paramref name="distance"/>, and farther than the distance to the
    /// center of the section times the sine of <paramref name="angle"/>, so
    /// the direction from the section to the camera turned by about that
    /// angle.
    /// </summary>
    [HotPath]
    public bool NeedsSort(Vector3 camera, Vector3 center, float distance, float angle)
    {
        if (!HasOrder)
        {
            return true;
        }

        float moved = Vector3.Distance(camera, SortedFrom);
        float turn = Vector3.Distance(SortedFrom, center) * MathF.Sin(angle * (MathF.PI / 180));
        return moved > Math.Max(distance, turn);
    }

    /// <summary>Sorts the triangles from back to front.</summary>
    /// <param name="camera">The camera, in blocks from the corner of the section.</param>
    [HotPath]
    public void Sort(Vector3 camera)
    {
        if (_nodeCount == 0 && FaceCount > 0)
        {
            Build(0, FaceCount);
        }

        int written = 0;
        if (FaceCount > 0)
        {
            Write(0, camera, ref written);
        }

        SortedFrom = camera;
        HasOrder = true;
    }

    public void Return()
    {
        ArrayPool<uint>.Shared.Return(Triangles);
        ArrayPool<uint>.Shared.Return(Sorted);
        ArrayPool<Face>.Shared.Return(Faces);
        ArrayPool<Node>.Shared.Return(Nodes);
        ArrayPool<float>.Shared.Return(Keys);
        ArrayPool<int>.Shared.Return(Order);
    }

    // Adds the node of a range of faces, then those under it, and returns its index.
    [HotPath]
    private int Build(int start, int end)
    {
        int index = _nodeCount++;
        var node = new Node { Start = start, End = end, LowEnd = start, HighStart = end, Kind = NodeKind.Mixed };
        Span<Face> faces = Faces.AsSpan(start, end - start);
        if (IsFlat(faces))
        {
            node.Kind = NodeKind.Flat;
        }
        else if (TryFindWholePlane(faces, out int axis, out float plane) || TryFindPlane(faces, out axis, out plane))
        {
            (int low, int high) = Partition(faces, axis, plane);
            (node.Kind, node.Axis, node.Plane) = (NodeKind.Split, axis, plane);
            (node.LowEnd, node.HighStart) = (start + low, start + high);
            node.Low = low > 0 ? Build(start, node.LowEnd) : -1;
            node.High = node.HighStart < end ? Build(node.HighStart, end) : -1;
        }

        Nodes[index] = node;
        return index;
    }

    [HotPath]
    private static bool IsFlat(ReadOnlySpan<Face> faces)
    {
        (Vector3 min, Vector3 max) = (faces[0].Min, faces[0].Max);
        foreach (ref readonly Face face in faces)
        {
            min = Vector3.Min(min, face.Min);
            max = Vector3.Max(max, face.Max);
        }

        return faces.Length == 1 || min.X == max.X || min.Y == max.Y || min.Z == max.Z;
    }

    // Finds the plane between two layers of blocks that cuts no face and leaves the smallest parts: most faces follow the blocks.
    [HotPath]
    private static bool TryFindWholePlane(ReadOnlySpan<Face> faces, out int axis, out float plane)
    {
        (axis, plane) = (0, 0);
        int best = faces.Length;
        Span<int> ends = stackalloc int[WholePlanes];
        Span<int> starts = stackalloc int[WholePlanes];
        Span<int> flats = stackalloc int[WholePlanes];
        for (int a = 0; a < 3; a++)
        {
            ends.Clear();
            starts.Clear();
            flats.Clear();
            int above = 0;
            foreach (ref readonly Face face in faces)
            {
                (float min, float max) = (face.Min[a], face.Max[a]);
                int end = Math.Max((int)MathF.Ceiling(max), 0);
                int first = Math.Min((int)MathF.Floor(min), WholePlanes - 1);
                if (end < WholePlanes)
                {
                    ends[end]++;
                }

                if (first >= 0)
                {
                    starts[first]++;
                    above++;
                }

                if (min == max && min == first && first >= 0)
                {
                    flats[first]++;
                }
            }

            // The faces that end at the plane or before it, and those that start at it or after it: those in the plane are both.
            int below = 0;
            for (int p = 0; p < WholePlanes; p++)
            {
                below += ends[p];
                int largest = Math.Max(flats[p], Math.Max(below, above) - flats[p]);
                if (below + above - flats[p] == faces.Length && largest < best)
                {
                    (best, axis, plane) = (largest, a, p);
                }

                above -= starts[p];
            }
        }

        return best < faces.Length;
    }

    // Finds the plane, through the start of a face, that cuts no face and leaves the smallest parts.
    [HotPath]
    private bool TryFindPlane(ReadOnlySpan<Face> faces, out int axis, out float plane)
    {
        (axis, plane) = (0, 0);
        int best = faces.Length;
        Span<float> keys = Keys.AsSpan(0, faces.Length);
        Span<int> order = Order.AsSpan(0, faces.Length);
        for (int a = 0; a < 3; a++)
        {
            for (int i = 0; i < faces.Length; i++)
            {
                (keys[i], order[i]) = (faces[i].Min[a], i);
            }

            keys.Sort(order);
            float reached = float.NegativeInfinity;
            for (int i = 0; i < faces.Length;)
            {
                (int below, float start, float end) = (i, keys[i], reached);
                int flat = 0;
                for (; i < faces.Length && keys[i] == start; i++)
                {
                    float max = faces[order[i]].Max[a];
                    end = Math.Max(end, max);
                    flat += max == start ? 1 : 0;
                }

                int largest = Math.Max(flat, Math.Max(below, faces.Length - below - flat));
                if (reached <= start && largest < best)
                {
                    (best, axis, plane) = (largest, a, start);
                }

                reached = end;
            }
        }

        return best < faces.Length;
    }

    // Puts the faces under the plane first, then those in it, then those over it, and returns where the last two start.
    [HotPath]
    private static (int Flat, int High) Partition(Span<Face> faces, int axis, float plane)
    {
        (int low, int high) = (0, faces.Length);
        for (int i = 0; i < high;)
        {
            if (faces[i].Min[axis] < plane)
            {
                (faces[low], faces[i]) = (faces[i], faces[low]);
                low++;
                i++;
            }
            else if (faces[i].Max[axis] > plane)
            {
                high--;
                (faces[high], faces[i]) = (faces[i], faces[high]);
            }
            else
            {
                i++;
            }
        }

        return (low, high);
    }

    // Writes the faces of a node: beyond the plane, in it, then on the side of the camera.
    [HotPath]
    private void Write(int index, Vector3 camera, ref int written)
    {
        ref readonly Node node = ref Nodes[index];
        if (node.Kind == NodeKind.Mixed)
        {
            WriteMixed(Faces.AsSpan(node.Start, node.End - node.Start), camera, ref written);
            return;
        }

        bool isOver = node.Kind == NodeKind.Split && camera[node.Axis] > node.Plane;
        (int far, int near) = isOver ? (node.Low, node.High) : (node.High, node.Low);
        if (node.Kind == NodeKind.Split && far >= 0)
        {
            Write(far, camera, ref written);
        }

        foreach (ref readonly Face face in Faces.AsSpan(node.LowEnd, node.HighStart - node.LowEnd))
        {
            WriteFace(face, ref written);
        }

        if (node.Kind == NodeKind.Split && near >= 0)
        {
            Write(near, camera, ref written);
        }
    }

    [HotPath]
    private void WriteFace(in Face face, ref int written)
    {
        Triangles.AsSpan(face.Start, face.Length).CopyTo(Sorted.AsSpan(written));
        written += face.Length;
    }

    // Writes faces that no plane separates together, though one may separate each two of them: a face waits for those
    // that it can hide. The farthest center goes first among those that wait for none, and when faces wait for each other.
    [HotPath]
    private void WriteMixed(ReadOnlySpan<Face> faces, Vector3 camera, ref int written)
    {
        int count = faces.Length;
        Span<float> keys = Keys.AsSpan(0, count);
        Span<int> order = Order.AsSpan(0, count);
        for (int i = 0; i < count; i++)
        {
            (keys[i], order[i]) = (-Vector3.DistanceSquared((faces[i].Min + faces[i].Max) * 0.5f, camera), i);
        }

        keys.Sort(order);
        if (count > MaxCompared)
        {
            foreach (int face in order)
            {
                WriteFace(faces[face], ref written);
            }

            return;
        }

        // One bit per face, by its place among the centers: those that it waits for, and those that are left.
        Span<ulong> waits = stackalloc ulong[MaxCompared];
        for (int front = 0; front < count; front++)
        {
            ulong bits = 0;
            for (int back = 0; back < count; back++)
            {
                if (CanHide(faces[order[front]], faces[order[back]], camera) && !CanHide(faces[order[back]], faces[order[front]], camera))
                {
                    bits |= 1UL << back;
                }
            }

            waits[front] = bits;
        }

        ulong left = count == MaxCompared ? ulong.MaxValue : (1UL << count) - 1;
        while (left != 0)
        {
            int next = BitOperations.TrailingZeroCount(left);
            for (ulong bits = left; bits != 0; bits &= bits - 1)
            {
                int place = BitOperations.TrailingZeroCount(bits);
                if ((waits[place] & left) == 0)
                {
                    next = place;
                    break;
                }
            }

            WriteFace(faces[order[next]], ref written);
            left &= ~(1UL << next);
        }
    }

    // Whether a face may be in front of another one: no plane between them has the other one on the side of the camera.
    [HotPath]
    private static bool CanHide(in Face front, in Face back, Vector3 camera)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            if ((back.Max[axis] <= front.Min[axis] && camera[axis] <= front.Min[axis])
                || (back.Min[axis] >= front.Max[axis] && camera[axis] >= front.Max[axis]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Sorts the transparent faces of several sections, one section per index.</summary>
    internal readonly struct SortJob(TransparentFaces?[] faces, Vector3[] cameras) : IJobFor
    {
        [HotPath]
        public void Execute(int index) => faces[index]!.Sort(cameras[index]);
    }

    /// <summary>Triangles that fill the same box, and that box.</summary>
    private struct Face
    {
        public Vector3 Min;
        public Vector3 Max;
        public int Start;
        public int Length;
    }

    /// <summary>A range of faces, split by a plane: those under it, those in it, and those over it.</summary>
    private struct Node
    {
        public int Start;
        public int End;
        public int LowEnd;
        public int HighStart;
        public int Low;
        public int High;
        public float Plane;
        public int Axis;
        public NodeKind Kind;
    }
}
