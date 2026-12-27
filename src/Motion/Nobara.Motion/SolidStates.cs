// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Blocks;
using Nobara.Core;
using Nobara.Voxel;

namespace Nobara.Motion;

/// <summary>
/// The sums of a solid volume: the volume itself, and the integrals of each
/// coordinate and of its square over it, which add up from block to block.
/// </summary>
internal struct SolidSums
{
    private double _volume;
    private double _x;
    private double _y;
    private double _z;
    private double _xx;
    private double _yy;
    private double _zz;

    /// <summary>Gets the volume, in cubic blocks.</summary>
    public readonly double Volume { [HotPath] get => _volume; }

    /// <summary>Adds a box that is full.</summary>
    [HotPath]
    public void AddBox(Vector3 minimum, Vector3 maximum)
    {
        Vector3 size = maximum - minimum;
        Vector3 middle = (minimum + maximum) / 2;
        double volume = (double)size.X * size.Y * size.Z;
        _volume += volume;
        _x += volume * middle.X;
        _y += volume * middle.Y;
        _z += volume * middle.Z;
        _xx += volume * (((double)middle.X * middle.X) + ((double)size.X * size.X / 12));
        _yy += volume * (((double)middle.Y * middle.Y) + ((double)size.Y * size.Y / 12));
        _zz += volume * (((double)middle.Z * middle.Z) + ((double)size.Z * size.Z / 12));
    }

    /// <summary>Adds the volume of a block, whose cell has its corner at a place.</summary>
    [HotPath]
    public void Add(in SolidSums block, int x, int y, int z)
    {
        double v = block._volume;
        _volume += v;
        _x += block._x + (v * x);
        _y += block._y + (v * y);
        _z += block._z + (v * z);
        _xx += block._xx + (2 * x * block._x) + (v * x * x);
        _yy += block._yy + (2 * y * block._y) + (v * y * y);
        _zz += block._zz + (2 * z * block._z) + (v * z * z);
    }

    /// <summary>Gives the same shape another volume.</summary>
    [HotPath]
    public readonly SolidSums WithVolume(double volume)
    {
        double scale = volume / _volume;
        return new SolidSums { _volume = volume, _x = _x * scale, _y = _y * scale, _z = _z * scale, _xx = _xx * scale, _yy = _yy * scale, _zz = _zz * scale };
    }

    /// <summary>
    /// Gets the box that stands for the volume: with its center, and its
    /// spread on each axis. It is the volume itself when that is a full box.
    /// </summary>
    [HotPath]
    public readonly void ToBox(out Vector3 center, out Vector3 halfSize)
    {
        double x = _x / _volume;
        double y = _y / _volume;
        double z = _z / _volume;
        center = new Vector3((float)x, (float)y, (float)z);
        halfSize = new Vector3(Half(_xx, x), Half(_yy, y), Half(_zz, z));
    }

    // An even spread over a length has a variance of a twelfth of its square.
    [HotPath]
    private readonly float Half(double square, double mean) => MathF.Max((float)Math.Sqrt(3 * Math.Max(0, (square / _volume) - (mean * mean))), 1e-3f);
}

/// <summary>
/// What each block displaces in a medium: the volume of its collision boxes,
/// or what its shape does not leave to fluids. Read once when Motion starts,
/// except for the states whose shape depends on the instance.
/// </summary>
internal sealed class SolidStates
{
    /// <summary>The most boxes of a shape whose overlaps are looked for; the boxes of a finer shape are taken as apart.</summary>
    private const int MaximumCut = 16;

    private readonly SolidSums[] _states;
    private readonly bool[] _instance;
    private readonly IShapeRegistry _shapes;

    private SolidStates(SolidSums[] states, bool[] instance, IShapeRegistry shapes) => (_states, _instance, _shapes) = (states, instance, shapes);

    /// <summary>Reads the shape of every state.</summary>
    public static SolidStates Build(IBlockRegistry blocks, IShapeRegistry shapes)
    {
        var states = new SolidSums[blocks.StateCount];
        bool[] instance = new bool[states.Length];
        for (uint state = 1; state < (uint)states.Length; state++)
        {
            BlockType type = blocks.TypeOf(state);
            if (type.IsAir)
            {
                continue;
            }

            instance[state] = shapes.TryGet(type.Shape, out IBlockShape? shape) && shape!.IsInstanceDependent;
            if (!instance[state])
            {
                states[state] = Of(shapes.Get(state, BlockDataView.Empty));
            }
        }

        return new SolidStates(states, instance, shapes);
    }

    /// <summary>Tells whether a change of a cell may change what it displaces.</summary>
    [HotPath]
    public bool MayDiffer(uint before, uint after) => before != after || (after < (uint)_instance.Length && _instance[after]);

    /// <summary>Gets what a cell of a chunk displaces, from the corner of the cell.</summary>
    [HotPath]
    public SolidSums Get(Chunk chunk, int cell, uint state)
    {
        if (state >= (uint)_states.Length)
        {
            return default;
        }

        return _instance[state] ? Of(_shapes.Get(state, chunk.GetBlockDataView(cell))) : _states[state];
    }

    /// <summary>Gets what a shape displaces, from the corner of its cell.</summary>
    [HotPath]
    internal static SolidSums Of(in ShapeEvaluation shape)
    {
        SolidSums sums = Union(shape.Collision);
        if (shape.FluidCapacity is not { } capacity || !float.IsFinite(capacity))
        {
            return sums;
        }

        // The shape says what it leaves to fluids: the rest is what it displaces, wherever its boxes are.
        double volume = 1 - Math.Clamp(capacity, 0f, 1f);
        if (volume <= 0)
        {
            return default;
        }

        if (sums.Volume <= 0)
        {
            sums.AddBox(Vector3.Zero, Vector3.One);
        }

        return sums.WithVolume(volume);
    }

    /// <summary>Adds up the boxes of a shape, the places where they overlap counted once.</summary>
    [HotPath]
    private static SolidSums Union(CollisionShape shape)
    {
        SolidSums sums = default;
        if (shape.Count is 1 or > MaximumCut)
        {
            for (int i = 0; i < shape.Count; i++)
            {
                sums.AddBox(shape[i].Minimum, shape[i].Maximum);
            }

            return sums;
        }

        // The sides of the boxes cut the cell in parts that are each full or empty.
        int count = 2 * shape.Count;
        Span<float> xs = stackalloc float[count];
        Span<float> ys = stackalloc float[count];
        Span<float> zs = stackalloc float[count];
        for (int i = 0; i < shape.Count; i++)
        {
            (Vector3 minimum, Vector3 maximum) = (shape[i].Minimum, shape[i].Maximum);
            (xs[2 * i], ys[2 * i], zs[2 * i]) = (minimum.X, minimum.Y, minimum.Z);
            (xs[(2 * i) + 1], ys[(2 * i) + 1], zs[(2 * i) + 1]) = (maximum.X, maximum.Y, maximum.Z);
        }

        xs.Sort();
        ys.Sort();
        zs.Sort();
        for (int y = 1; y < count; y++)
        {
            for (int z = 1; z < count; z++)
            {
                for (int x = 1; x < count; x++)
                {
                    var low = new Vector3(xs[x - 1], ys[y - 1], zs[z - 1]);
                    var high = new Vector3(xs[x], ys[y], zs[z]);
                    if (low.X < high.X && low.Y < high.Y && low.Z < high.Z && IsFull(shape, (low + high) / 2))
                    {
                        sums.AddBox(low, high);
                    }
                }
            }
        }

        return sums;
    }

    [HotPath]
    private static bool IsFull(CollisionShape shape, Vector3 point)
    {
        for (int i = 0; i < shape.Count; i++)
        {
            (Vector3 minimum, Vector3 maximum) = (shape[i].Minimum, shape[i].Maximum);
            if (point.X > minimum.X && point.Y > minimum.Y && point.Z > minimum.Z && point.X < maximum.X && point.Y < maximum.Y && point.Z < maximum.Z)
            {
                return true;
            }
        }

        return false;
    }
}
