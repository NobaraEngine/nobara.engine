// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using Nobara.Core;
using Nobara.Core.Mathematics;
using Nobara.Game;

namespace Nobara.Physics;

/// <summary>
/// The providers of medium, and what the medium does: before the worlds
/// step, each dynamic body in it is lifted by the weight of what it
/// displaces, and drawn to the velocity of the medium; so is each character
/// as it moves. Without a provider, nothing here runs.
/// </summary>
/// <remarks>
/// A body is lifted through the boxes that hold parts of it: four columns
/// along its axis nearest the vertical, one box for a sphere, or one for each
/// child of a compound. The share of a box that is in the medium, times the
/// share of the volume of the shape that the box stands for, is what it
/// displaces there; where the boxes are makes the body turn upright or over.
/// A body given its volumes, such as a grid, is lifted through those instead.
/// </remarks>
internal sealed partial class PhysicsSimulation
{
    /// <summary>A sleeping body asks for its medium again once in this number of steps, to wake when it changed.</summary>
    private const int MediumSleepSteps = 8;

    /// <summary>The change of the acceleration that the medium gives a sleeping body, in blocks per square second, that wakes it.</summary>
    private const float MediumWakeAcceleration = 0.1f;

    /// <summary>
    /// The same change, for a body seen asleep for the first time, whose medium
    /// is compared with the one of its last step awake: larger, since that one
    /// was taken a little further, and a surface is found to a fraction of a box.
    /// </summary>
    private const float MediumRestAcceleration = 0.5f;

    /// <summary>How far a body that the medium still moves goes between two times that it falls asleep, in blocks; under it, something holds it.</summary>
    private const float MediumRestDistance = 1e-3f;

    /// <summary>The most volumes given to a body that are each taken in four columns.</summary>
    private const int ColumnedVolumes = 8;

    private readonly List<MediumProviderHandle> _mediums = [];
    private bool _mediumsChanged;

    public MediumProviderHandle AddMediumProvider(ModuleContext module, IMediumProvider provider)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(provider);
        var handle = new MediumProviderHandle(module, provider, RemoveMediumProvider);
        _mediums.Add(handle);
        _mediumsChanged = true;
        return handle;
    }

    [HotPath]
    public bool TrySampleMedium(DimensionId dimension, in WorldPosition position, out MediumSample sample)
    {
        for (int i = 0; i < _mediums.Count; i++)
        {
            MediumProviderHandle handle = _mediums[i];
            try
            {
                if (handle.Provider.TrySample(dimension, position, out sample) && sample.Density > 0 && float.IsFinite(sample.Density))
                {
                    return true;
                }
            }
            catch (Exception exception)
            {
                handle.Module.ReportFault(exception);
            }
        }

        sample = default;
        return false;
    }

    [HotPath]
    public bool TrySampleMediumBox(DimensionId dimension, in WorldPosition center, Vector3 halfSize, out MediumBoxSample sample)
    {
        for (int i = 0; i < _mediums.Count; i++)
        {
            MediumProviderHandle handle = _mediums[i];
            try
            {
                if (handle.Provider.TrySampleBox(dimension, center, halfSize, out sample) && Usable(ref sample))
                {
                    return true;
                }
            }
            catch (Exception exception)
            {
                handle.Module.ReportFault(exception);
            }
        }

        sample = default;
        return false;
    }

    [HotPath]
    public void SetDisplacement(BodyHandle body, ReadOnlySpan<DisplacedVolume> volumes)
    {
        ref BodyRecord record = ref RequireBody(body);
        for (int i = 0; i < volumes.Length; i++)
        {
            DisplacedVolume volume = volumes[i];
            if (!IsFinite(volume.Center) || !IsFinite(volume.HalfSize) || !(volume.HalfSize.X > 0 && volume.HalfSize.Y > 0 && volume.HalfSize.Z > 0) || !(volume.Volume >= 0) || !float.IsFinite(volume.Volume))
            {
                throw new ArgumentException($"A displaced volume is finite, in a box whose size is above 0; here {volume}.", nameof(volumes));
            }
        }

        if (record.Displaced is null || record.Displaced.Length < volumes.Length)
        {
            record.Displaced = GrowDisplacement(volumes.Length);
        }

        volumes.CopyTo(record.Displaced);
        record.DisplacedCount = volumes.Length;
    }

    [AllocatingWork("The volumes of a body are kept in an array, which grows to their number.")]
    private static DisplacedVolume[] GrowDisplacement(int count) => new DisplacedVolume[Math.Max(4, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)count))];

    private void RemoveMediumProvider(MediumProviderHandle handle)
    {
        _mediums.Remove(handle);
        _mediumsChanged = true;
    }

    /// <summary>
    /// Gets the acceleration of a gravity on something that displaces a mass
    /// of medium: the one place where the gravity makes the medium push.
    /// </summary>
    [HotPath]
    private static Vector3 Buoyant(Vector3 gravity, float displacedMass, float mass) => gravity * (1f - (displacedMass / mass));

    /// <summary>
    /// Gets the share of an acceleration that is left, on average over a step,
    /// as a drag of some rate takes hold: with it, a step under a drag of any
    /// strength ends where the exact motion does, and never past the velocity
    /// of the medium.
    /// </summary>
    [HotPath]
    private static float DragShare(float rate, float delta)
    {
        float turn = rate * delta;
        return turn > 1e-4f ? (1f - MathF.Exp(-turn)) / turn : 1f - (turn / 2);
    }

    /// <summary>
    /// Gives each dynamic body in a medium the acceleration of its step, and
    /// wakes the sleeping bodies whose medium changed. The body of a grid
    /// displaces only what its volumes say.
    /// </summary>
    [HotPath]
    private void ApplyMedium(float delta)
    {
        if (_mediums.Count == 0 && !_mediumsChanged)
        {
            return;
        }

        bool everyBody = _mediumsChanged;
        _mediumsChanged = false;
        for (int i = 0; i < _bodyHigh; i++)
        {
            ref BodyRecord body = ref _bodies[i];
            if (!body.Alive || body.World is null || (body.Grid is not null && body.Displaced is null))
            {
                continue;
            }

            if (body.Kind != BodyKind.Dynamic)
            {
                Release(ref body);
                continue;
            }

            PhysicsBackendWorld backend = body.World.Backend;
            backend.ReadBody(body.BackendId, out BackendBodyState state);
            if (!state.IsAsleep)
            {
                body.MediumAtRest = false;
            }
            else if (body.MediumAtRest && !everyBody && (_steps + (ulong)i) % MediumSleepSteps != 0)
            {
                continue;
            }

            MediumLoad load = LoadOf(body, state, delta);
            if (state.IsAsleep)
            {
                bool changed = Differs(load, body.Medium, body, body.MediumAtRest || everyBody ? MediumWakeAcceleration : MediumRestAcceleration);
                if (!body.MediumAtRest && SleptTooSoon(ref body, state, load))
                {
                    changed = true;
                }
                else if (!body.MediumAtRest)
                {
                    body.Medium = load;   // as it fell asleep: what later answers are compared with
                    body.MediumAtRest = true;
                }

                if (!changed)
                {
                    if (load.Mass <= 0)
                    {
                        Release(ref body);
                    }

                    continue;
                }

                backend.Wake(body.BackendId);
                body.MediumAtRest = false;
            }

            body.Medium = load;
            if (load.Mass > 0)
            {
                body.InMedium = true;
                Accelerate(body, state, load, delta);
            }
            else
            {
                Release(ref body);
            }
        }
    }

    /// <summary>Takes back the acceleration the medium gave a body, if it gave one: it is out of it, or no longer dynamic.</summary>
    [HotPath]
    private void Release(ref BodyRecord body)
    {
        if (body.InMedium)
        {
            body.InMedium = false;
            SetAcceleration(body, Vector3.Zero, Vector3.Zero);
        }
    }

    /// <summary>Gives a body, and its ghosts, the acceleration of a load for the step.</summary>
    [HotPath]
    private void Accelerate(in BodyRecord body, in BackendBodyState state, in MediumLoad load, float delta)
    {
        Acceleration(body, state, load, DragShare(load.DragMass / body.Mass, delta), out Vector3 linear, out Vector3 angular);
        SetAcceleration(body, linear - _gravity, angular);   // the world adds the gravity
    }

    /// <summary>Gets the acceleration of a body under a load and the gravity, times the share that the drag leaves over the step.</summary>
    [HotPath]
    private void Acceleration(in BodyRecord body, in BackendBodyState state, in MediumLoad load, float share, out Vector3 linear, out Vector3 angular)
    {
        float rate = load.DragMass / body.Mass;
        Vector3 current = load.DragMass > 0 ? load.Flow / load.DragMass : Vector3.Zero;
        linear = share * (Buoyant(_gravity, load.Mass, body.Mass) + (rate * (current - state.LinearVelocity)));
        Vector3 torque = Vector3.Cross(load.Arm, -_gravity);
        Quaternion inverse = Quaternion.Conjugate(state.Rotation);
        angular = share * (Vector3.Transform(Turned(body.Inertia, Vector3.Transform(torque, inverse)), state.Rotation) - (rate * state.AngularVelocity));
    }

    /// <summary>Sets the acceleration of a body on top of the gravity, in its world and in those of its ghosts.</summary>
    [HotPath]
    private void SetAcceleration(in BodyRecord body, Vector3 linear, Vector3 angular)
    {
        body.World!.Backend.SetAcceleration(body.BackendId, linear, angular);
        for (int g = body.FirstGhost - 1; g >= 0; g = _ghosts[g].NextOfBody - 1)
        {
            _ghosts[g].Host!.Backend.SetAcceleration(_ghosts[g].BackendId, linear, angular);
        }
    }

    /// <summary>
    /// Tells whether a body fell asleep while the medium still moves it. The
    /// backend puts a slow body to sleep, and a heavy raft whose load has just
    /// moved is slow at first. A body that something holds, such as a stone on
    /// the bottom, is pushed too, but has not moved since it was last woken
    /// here: it sleeps.
    /// </summary>
    [HotPath]
    private bool SleptTooSoon(ref BodyRecord body, in BackendBodyState state, in MediumLoad load)
    {
        if (load.Mass <= 0)
        {
            return false;
        }

        float radius = _shapes[body.Shape.Index].Radius;
        Acceleration(body, state, load, 1, out Vector3 linear, out Vector3 angular);
        if (linear.Length() + (angular.Length() * radius) < MediumWakeAcceleration)
        {
            return false;
        }

        WorldPosition position = PhysicsFrame.ToWorld(body.World!.Origin, state.Position);
        Quaternion rotation = Quaternion.Normalize(state.Rotation);
        Quaternion turn = rotation * Quaternion.Conjugate(body.MediumWokenRotation);
        float turned = 2 * new Vector3(turn.X, turn.Y, turn.Z).Length() * radius;
        if (position.RelativeTo(body.MediumWokenAt).Length() + turned < MediumRestDistance)
        {
            return false;
        }

        (body.MediumWokenAt, body.MediumWokenRotation) = (position, rotation);
        return true;
    }

    /// <summary>Tells whether the medium of a sleeping body changed enough to move it.</summary>
    [HotPath]
    private bool Differs(in MediumLoad now, in MediumLoad before, in BodyRecord body, float acceleration)
    {
        float most = body.Mass * acceleration;
        float gravity = _gravity.Length();
        return MathF.Abs(now.Mass - before.Mass) * gravity > most
            || (now.Flow - before.Flow).Length() > most
            || (now.Arm - before.Arm).Length() * gravity > most * _shapes[body.Shape.Index].Radius;
    }

    /// <summary>
    /// Gets what the medium does to a body where it will be at the end of the
    /// step with the velocity it has: taken where it is now, the push would
    /// come late and make a floating body bob ever higher.
    /// </summary>
    [HotPath]
    private MediumLoad LoadOf(in BodyRecord body, in BackendBodyState state, float delta)
    {
        Vector3 position = state.Position;
        Quaternion rotation = Quaternion.Normalize(state.Rotation);
        if (!state.IsAsleep)
        {
            position += state.LinearVelocity * delta;
            Vector3 turn = state.AngularVelocity * (delta / 2);
            rotation = Quaternion.Normalize(new Quaternion(turn, 1) * rotation);
        }

        WorldPosition center = PhysicsFrame.ToWorld(body.World!.Origin, position);
        MediumLoad load = default;
        if (body.Displaced is not null)
        {
            // A single box has no torque of its own to level a body: few of them are taken in columns.
            bool columns = body.DisplacedCount <= ColumnedVolumes;
            for (int i = 0; i < body.DisplacedCount; i++)
            {
                ref readonly DisplacedVolume volume = ref body.Displaced[i];
                ImmerseBox(body.Dimension, center, rotation, Vector3.Zero, volume.HalfSize, volume.Volume, Vector3.Transform(volume.Center - body.Center, rotation), columns, ref load);
            }

            return load;
        }

        ShapeDescription shape = _shapes[body.Shape.Index].Description!;
        if (shape.Kind != ShapeKind.Compound)
        {
            Immerse(body.Dimension, center, rotation, body.Shape, Vector3.Zero, columns: true, ref load);
            return load;
        }

        ReadOnlySpan<CompoundChild> children = shape.Children.Span;
        for (int i = 0; i < children.Length; i++)
        {
            Immerse(body.Dimension, center, Quaternion.Normalize(rotation * children[i].Rotation), children[i].Shape, Vector3.Transform(children[i].Position, rotation), columns: false, ref load);
        }

        return load;
    }

    /// <summary>Adds to a load what a convex shape displaces, its center at an offset from the center of the body, along the axes of the world.</summary>
    [HotPath]
    private void Immerse(DimensionId dimension, in WorldPosition body, Quaternion rotation, PhysicsShape shape, Vector3 offset, bool columns, ref MediumLoad load)
    {
        ref ShapeSlot slot = ref _shapes[shape.Index];
        ShapeDescription description = slot.Description!;
        if (!description.IsConvex)
        {
            return;
        }

        if (slot.Volume <= 0)
        {
            slot.Volume = _backend!.ComputeVolume(description);
        }

        if (description.Kind == ShapeKind.Sphere)
        {
            if (TrySampleMediumBox(dimension, body.Offset(offset), new Vector3(description.Radius), out MediumBoxSample ball))
            {
                float height = ball.Fraction;
                load.Add(ball.Medium, slot.Volume * height * height * (3f - (2f * height)), offset);   // the cap of a sphere cut at that share of its height
            }

            return;
        }

        Bounds(description, out Vector3 minimum, out Vector3 maximum);
        ImmerseBox(dimension, body, rotation, (minimum + maximum) / 2, (maximum - minimum) / 2, slot.Volume, offset, columns, ref load);
    }

    /// <summary>
    /// Adds to a load what a box displaces of a volume spread evenly in it.
    /// The offset is along the axes of the world; the middle, in the frame of
    /// the box, moves where the medium is taken and not where it pushes.
    /// </summary>
    [HotPath]
    private void ImmerseBox(DimensionId dimension, in WorldPosition body, Quaternion rotation, Vector3 middle, Vector3 half, float volume, Vector3 offset, bool columns, ref MediumLoad load)
    {
        Vector3 up = Vector3.Transform(Vector3.UnitY, Quaternion.Conjugate(rotation));   // the vertical in the frame of the shape
        Vector3 steep = Vector3.Abs(up);
        Vector3 along = steep.Y >= steep.X && steep.Y >= steep.Z ? Vector3.UnitY : steep.X >= steep.Z ? Vector3.UnitX : Vector3.UnitZ;
        Vector3 down = Vector3.Dot(up, along) > 0 ? -along : along;
        Vector3 side = along == Vector3.UnitX ? Vector3.UnitY : Vector3.UnitX;
        Vector3 other = along == Vector3.UnitZ ? Vector3.UnitY : Vector3.UnitZ;
        int count = columns ? 4 : 1;
        Vector3 part = columns ? half * (along + ((side + other) / 2)) : half;
        Vector3 reach = Spread(rotation, part);
        for (int i = 0; i < count; i++)
        {
            Vector3 place = columns ? half * (((i & 1) == 0 ? -side : side) + ((i & 2) == 0 ? -other : other)) / 2 : Vector3.Zero;
            if (TrySampleMediumBox(dimension, body.Offset(offset + Vector3.Transform(middle + place, rotation)), reach, out MediumBoxSample sample))
            {
                // The middle of the part of the column that is in the medium, which fills it from below. The middle of a
                // hull is taken as its center of mass: the exact centroid of its volume is not known here, and an offset
                // of its bounds from it would make an immersed hull turn forever.
                Vector3 pushed = place + (half * down * (1f - sample.Fraction));
                load.Add(sample.Medium, volume / count * sample.Fraction, offset + Vector3.Transform(pushed, rotation));
            }
        }
    }

    /// <summary>Gets the angular acceleration a torque gives, both in the frame of the body: the torque times the inverse of the inertia tensor.</summary>
    [HotPath]
    private static Vector3 Turned(in BodyInertia inertia, Vector3 torque)
    {
        // In units of its own size: the determinant of the inertia of a large grid is past the range of a float.
        float unit = MathF.Max(inertia.XX, MathF.Max(inertia.YY, inertia.ZZ));
        if (!(unit > 0))
        {
            return Vector3.Zero;
        }

        torque /= unit;
        var x = new Vector3(inertia.XX, inertia.YX, inertia.ZX) / unit;
        var y = new Vector3(inertia.YX, inertia.YY, inertia.ZY) / unit;
        var z = new Vector3(inertia.ZX, inertia.ZY, inertia.ZZ) / unit;
        Vector3 yz = Vector3.Cross(y, z);
        float determinant = Vector3.Dot(x, yz);
        return determinant > 0 && float.IsFinite(determinant)
            ? new Vector3(Vector3.Dot(yz, torque), Vector3.Dot(Vector3.Cross(z, x), torque), Vector3.Dot(Vector3.Cross(x, y), torque)) / determinant
            : Vector3.Zero;
    }

    /// <summary>Tells whether an answer of a provider fills a part of the box with something, and brings its values into their ranges.</summary>
    [HotPath]
    private static bool Usable(ref MediumBoxSample sample)
    {
        MediumSample medium = sample.Medium;
        if (!(sample.Fraction > 0) || !(medium.Density > 0) || !float.IsFinite(medium.Density))
        {
            return false;
        }

        sample = new MediumBoxSample(
            MathF.Min(sample.Fraction, 1f),
            new MediumSample(medium.Density, medium.Drag > 0 && float.IsFinite(medium.Drag) ? medium.Drag : 0f, IsFinite(medium.Current) ? medium.Current : Vector3.Zero));
        return true;
    }

    /// <summary>
    /// Takes the medium a character is in where it stands, for its rules and
    /// for its next step: after a step, and after a prediction put it back in
    /// a state, so that a replay starts from the same medium as the server.
    /// </summary>
    [HotPath]
    private void ImmerseCharacter(ref CharacterRecord record, in CharacterBody body, ref CharacterState state)
    {
        record.Medium = default;
        record.IsMediumUnknown = false;
        state.Immersion = 0;
        state.MediumDensity = 0;
        state.IsHeadImmersed = false;
        if (_mediums.Count == 0)
        {
            return;
        }

        FrameOf(record.World!, record.Entity, record.Support, out Frame frame, out Vector3 feet);
        if (TrySampleMediumBox(record.Dimension, frame.ToWorld(feet + new Vector3(0, body.Size.Y / 2, 0)), Spread(frame.Rotation, body.Size / 2), out record.Medium))
        {
            state.Immersion = record.Medium.Fraction;
            state.MediumDensity = record.Medium.Medium.Density;
            state.IsHeadImmersed = TrySampleMedium(record.Dimension, frame.ToWorld(feet + new Vector3(0, body.HeadHeight, 0)), out MediumSample head) && head.Density > 0;
        }
    }

    /// <summary>
    /// Makes the velocity of a step in a medium, as <see cref="Steer"/> does
    /// out of one: the medium lifts the character, slows it toward the
    /// current, and holds back its walk on the ground.
    /// </summary>
    /// <returns>The velocity of the step, in the frame of the character.</returns>
    [HotPath]
    private Vector3 SteerInMedium(Vector3 v, in MovementIntent intent, in CharacterBody body, in CharacterRecord record, in Frame frame, Vector3 feet, bool wasGrounded, float delta, out bool jumped)
    {
        MediumSample medium = record.Medium.Medium;
        Quaternion inverse = Quaternion.Conjugate(frame.Rotation);
        float displaced = medium.Density * body.Volume * record.Medium.Fraction;
        float rate = medium.Drag * body.DragScale * displaced / body.Mass;
        Vector3 carried = record.Support is null ? Vector3.Zero : SupportVelocity(record.Support, frame.ToWorld(feet));
        Vector3 current = Vector3.Transform(medium.Current - carried, inverse);
        Vector3 pull = Vector3.Transform(Buoyant(_gravity * body.GravityScale, displaced, body.Mass), inverse);
        v = Steer(v, intent, body, inverse, Vector3.Zero, wasGrounded, delta, out jumped);
        float share = DragShare(rate, delta) * delta;
        if (wasGrounded && !jumped)
        {
            float slip = rate > 0 ? rate / (rate + body.Grip) : 0f;
            v.X += (current.X - v.X) * slip;
            v.Z += (current.Z - v.Z) * slip;
            v.Y += (pull.Y + (rate * (current.Y - v.Y))) * share;
            return v;
        }

        return v + ((pull + (rate * (current - v))) * share);
    }

    /// <summary>What the medium does to a body where it is.</summary>
    private struct MediumLoad
    {
        /// <summary>The mass of the medium the body displaces, in kilograms.</summary>
        public float Mass;

        /// <summary>That mass times the drag of the medium, in kilograms per second.</summary>
        public float DragMass;

        /// <summary><see cref="DragMass"/> times the current.</summary>
        public Vector3 Flow;

        /// <summary>The displaced mass times where it is from the center of the body, along the axes of the world.</summary>
        public Vector3 Arm;

        [HotPath]
        public void Add(in MediumSample medium, float volume, Vector3 offset)
        {
            float mass = medium.Density * volume;
            Mass += mass;
            DragMass += mass * medium.Drag;
            Flow += medium.Current * (mass * medium.Drag);
            Arm += offset * mass;
        }
    }
}
