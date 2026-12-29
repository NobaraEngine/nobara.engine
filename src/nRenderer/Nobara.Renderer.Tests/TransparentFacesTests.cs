// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;

namespace Nobara.Renderer.Tests;

public sealed class TransparentFacesTests
{
    private readonly List<ChunkVertex> _vertices = [];
    private readonly List<uint> _indices = [];

    [Fact]
    public void ASmallFaceBehindALargePaneIsDrawnFirst()
    {
        // The center of the pane is farther from the camera than the water right behind the part of it that is near.
        AddFace(new Vector3(0, 0, 10), new Vector3(32, 32, 10));
        AddFace(new Vector3(0, 0, 9), new Vector3(1, 1, 9));
        Assert.Equal([1, 1, 0, 0], Sort(new Vector3(0.5f, 0.5f, 12)));

        // From the other side, the pane is behind.
        Assert.Equal([0, 0, 1, 1], Sort(new Vector3(0.5f, 0.5f, 5)));
    }

    [Fact]
    public void ATankOfGlassIsInOrderFromEverySide()
    {
        AddBox(new Vector3(4, 4, 4), new Vector3(20, 14, 12));
        AddBox(new Vector3(5, 5, 5), new Vector3(19, 14, 11));
        AddFace(new Vector3(5, 12.5f, 5), new Vector3(19, 12.5f, 11));
        for (int x = 5; x < 19; x++)
        {
            AddFace(new Vector3(x, 5, 5.002f), new Vector3(x + 1, 12.5f, 5.002f));
            AddFace(new Vector3(x, 5, 10.998f), new Vector3(x + 1, 12.5f, 10.998f));
        }

        AssertOrderFromEverywhere();
    }

    [Fact]
    public void FacesThatNoPlaneSeparatesAreInOrder()
    {
        // Four rectangles that turn around a hole, over four others: every plane between two of them cuts a third one.
        foreach (float y in new[] { 0f, 3f })
        {
            AddBox(new Vector3(0, y, 0), new Vector3(20, y + 2, 10));
            AddBox(new Vector3(20, y, 0), new Vector3(30, y + 2, 20));
            AddBox(new Vector3(10, y, 20), new Vector3(30, y + 2, 30));
            AddBox(new Vector3(0, y, 10), new Vector3(10, y + 2, 30));
        }

        // From the hole, each wall hides the end of the next one, all around: no order is right.
        AssertOrderFromEverywhere(camera => camera is { X: > 10 and < 20, Z: > 10 and < 20 });
    }

    [Fact]
    public void EveryTriangleIsDrawnOnceWhenManyFacesCross()
    {
        for (int i = 0; i < 100; i++)
        {
            float at = 1 + (i * 0.25f);
            AddFace(new Vector3(at, 0, 0), new Vector3(at, 32, 32));
            AddFace(new Vector3(0, at, 0), new Vector3(32, at, 32));
        }

        Assert.Equal(Enumerable.Range(0, 200).SelectMany(f => new[] { f, f }), Sort(new Vector3(40, 50, 60)).Order());
    }

    [Theory]
    [InlineData(16)]
    [InlineData(512)]
    public void ASlopedSurfaceIsSortedWhole(int cells)
    {
        // One corner of each cell is lower: its two triangles do not fill the same box, so each is a face of its own.
        for (int i = 0; i < cells; i++)
        {
            (float x, float z) = (i % 32, i / 32);
            uint first = (uint)_vertices.Count;
            foreach (Vector3 position in new[] { new Vector3(x, 0.875f, z), new Vector3(x, 0.875f, z + 1), new Vector3(x + 1, 0.875f, z + 1), new Vector3(x + 1, 0.625f, z) })
            {
                _vertices.Add(new ChunkVertex(position, Vector2.Zero, default, ChunkNormal.PositiveY, ChunkLight.Full, 0));
            }

            _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        Assert.Equal(Enumerable.Range(0, cells).SelectMany(f => new[] { f, f }), Sort(new Vector3(40, 5, 3)).Order());
    }

    [Fact]
    public void FacesOutsideTheChunkAreInOrder()
    {
        for (int i = -15; i < 47; i += 3)
        {
            AddFace(new Vector3(i, -15, -15), new Vector3(i, 47, 47));
        }

        AddFace(new Vector3(-14.5f, 3, 3), new Vector3(-14.5f, 4, 4));
        AddFace(new Vector3(46.5f, 3, 3), new Vector3(46.5f, 4, 4));
        AssertOrderFromEverywhere();
    }

    private void AddBox(Vector3 min, Vector3 max)
    {
        AddFace(min, max with { X = min.X });
        AddFace(min with { X = max.X }, max);
        AddFace(min, max with { Y = min.Y });
        AddFace(min with { Y = max.Y }, max);
        AddFace(min, max with { Z = min.Z });
        AddFace(min with { Z = max.Z }, max);
    }

    // Adds a rectangle that is flat along one axis: four vertices and two triangles.
    private void AddFace(Vector3 min, Vector3 max)
    {
        Vector3 size = max - min;
        (Vector3 u, Vector3 v) = size.X == 0 ? (new Vector3(0, size.Y, 0), new Vector3(0, 0, size.Z))
            : size.Y == 0 ? (new Vector3(size.X, 0, 0), new Vector3(0, 0, size.Z))
            : (new Vector3(size.X, 0, 0), new Vector3(0, size.Y, 0));
        uint first = (uint)_vertices.Count;
        foreach (Vector3 position in new[] { min, min + u, max, min + v })
        {
            _vertices.Add(new ChunkVertex(position, Vector2.Zero, default, ChunkNormal.PositiveY, ChunkLight.Full, 0));
        }

        _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }

    // The face of each triangle, in the order they are drawn.
    private int[] Sort(Vector3 camera)
    {
        TransparentFaces faces = TransparentFaces.Create([.. _vertices], [.. _indices]);
        faces.Sort(camera);
        int[] order = [.. faces.SortedIndices.ToArray().Chunk(3).Select(t => (int)t[0] / 4)];
        faces.Return();
        return order;
    }

    // From a grid of cameras in and around the section, no face is drawn before one that it can hide.
    private void AssertOrderFromEverywhere(Predicate<Vector3>? isSkipped = null)
    {
        (Vector3 Min, Vector3 Max)[] boxes = [.. _vertices.Chunk(4).Select(v => (Vector3.Min(v[0].Position, v[2].Position), Vector3.Max(v[0].Position, v[2].Position)))];
        for (int i = 0; i < 1000; i++)
        {
            var camera = new Vector3(-20.3f + (i / 100 * 7.7f), -20.3f + (i / 10 % 10 * 7.7f), -20.3f + (i % 10 * 7.7f));
            if (isSkipped?.Invoke(camera) == true) continue;
            int[] order = [.. Sort(camera).Distinct()];
            for (int a = 0; a < order.Length; a++)
            {
                for (int b = a + 1; b < order.Length; b++)
                {
                    bool isWrong = CanHide(boxes[order[a]], boxes[order[b]], camera) && !CanHide(boxes[order[b]], boxes[order[a]], camera);
                    Assert.False(isWrong, $"From {camera}, face {order[a]} is drawn before face {order[b]}, which is behind it.");
                }
            }
        }
    }

    // Whether a box can be in front of another one: no plane between them has the other one on the side of the camera.
    private static bool CanHide((Vector3 Min, Vector3 Max) front, (Vector3 Min, Vector3 Max) back, Vector3 camera)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            if (back.Max[axis] <= front.Min[axis] && camera[axis] <= front.Min[axis]) return false;
            if (back.Min[axis] >= front.Max[axis] && camera[axis] >= front.Max[axis]) return false;
        }

        return true;
    }
}
