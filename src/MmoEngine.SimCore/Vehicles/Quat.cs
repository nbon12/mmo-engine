using System;
using System.Globalization;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// A rotation as a quaternion (x, y, z, w) of <see cref="float"/>s, in the core's frame
/// (specs/016-vehicle-physics-selection/data-model.md#vehicle-state): it rotates a vector v to q v q⁻¹, so a
/// vehicle's local +X (right), +Y (up) and +Z (forward) turn to <see cref="Right"/>, <see cref="Up"/> and
/// <see cref="Forward"/>. A vehicle's orientation holds the engine's own bits and is never renormalised by
/// the core; on load its <see cref="LengthSquared"/> must be within [0.998, 1.002]
/// (<see cref="VehicleState.IsLoadableOrientation"/>, contracts/vehicle-formats.md). Every operation is
/// written in float with the parenthesisation on its member and without fused multiply-add, so every build
/// rounds it the same way.
/// </summary>
/// <remarks>
/// Two quaternions are equal when their components have the same bits, as <see cref="Vec3"/>'s are, so −0
/// differs from +0 and a NaN equals itself: the rule the canonical state and its hash apply.
/// </remarks>
public readonly struct Quat(float X, float Y, float Z, float W) : IEquatable<Quat>
{
    /// <summary>The X component of the vector part.</summary>
    public float X { get; } = X;

    /// <summary>The Y component of the vector part.</summary>
    public float Y { get; } = Y;

    /// <summary>The Z component of the vector part.</summary>
    public float Z { get; } = Z;

    /// <summary>The scalar part.</summary>
    public float W { get; } = W;

    /// <summary>The identity rotation, (0, 0, 0, 1).</summary>
    public static Quat Identity => new(0f, 0f, 0f, 1f);

    /// <summary>The squared length, <c>(((X*X) + (Y*Y)) + (Z*Z)) + (W*W)</c>.</summary>
    public static float LengthSquared(Quat q) => (((q.X * q.X) + (q.Y * q.Y)) + (q.Z * q.Z)) + (q.W * q.W);

    /// <summary>
    /// The rotation's three axes, the columns of its matrix: where local +X, +Y and +Z turn to. With
    /// s = <c>2f / LengthSquared(q)</c> (0 for the zero quaternion, which gives the identity), each entry is
    /// the unit-quaternion formula with s in place of 2, so a quaternion a few ulps from unit length still
    /// gives a rotation: <c>right = (1f - (s * ((Y*Y) + (Z*Z))), s * ((X*Y) + (Z*W)), s * ((X*Z) - (Y*W)))</c>,
    /// <c>up = (s * ((X*Y) - (Z*W)), 1f - (s * ((X*X) + (Z*Z))), s * ((Y*Z) + (X*W)))</c> and
    /// <c>forward = (s * ((X*Z) + (Y*W)), s * ((Y*Z) - (X*W)), 1f - (s * ((X*X) + (Y*Y))))</c>.
    /// </summary>
    public static void Axes(Quat q, out Vec3 right, out Vec3 up, out Vec3 forward)
    {
        var n = LengthSquared(q);
        var s = n > 0f ? 2f / n : 0f;
        float x = q.X, y = q.Y, z = q.Z, w = q.W;
        float xx = x * x, yy = y * y, zz = z * z;
        float xy = x * y, xz = x * z, yz = y * z;
        float xw = x * w, yw = y * w, zw = z * w;
        right = new Vec3(1f - (s * (yy + zz)), s * (xy + zw), s * (xz - yw));
        up = new Vec3(s * (xy - zw), 1f - (s * (xx + zz)), s * (yz + xw));
        forward = new Vec3(s * (xz + yw), s * (yz - xw), 1f - (s * (xx + yy)));
    }

    /// <summary>Where local +X turns to: the first column of <see cref="Axes"/>.</summary>
    public static Vec3 Right(Quat q)
    {
        Axes(q, out var right, out _, out _);
        return right;
    }

    /// <summary>Where local +Y turns to: the second column of <see cref="Axes"/>.</summary>
    public static Vec3 Up(Quat q)
    {
        Axes(q, out _, out var up, out _);
        return up;
    }

    /// <summary>Where local +Z turns to: the third column of <see cref="Axes"/>.</summary>
    public static Vec3 Forward(Quat q)
    {
        Axes(q, out _, out _, out var forward);
        return forward;
    }

    /// <summary>
    /// <paramref name="v"/> rotated by <paramref name="q"/>: <c>((right * v.X) + (up * v.Y)) + (forward * v.Z)</c>
    /// with the axes of <see cref="Axes"/>.
    /// </summary>
    public static Vec3 Rotate(Quat q, Vec3 v)
    {
        Axes(q, out var right, out var up, out var forward);
        return ((right * v.X) + (up * v.Y)) + (forward * v.Z);
    }

    /// <summary>True when every component of the two quaternions has the same bits.</summary>
    public bool Equals(Quat other) =>
        BitConverter.SingleToUInt32Bits(X) == BitConverter.SingleToUInt32Bits(other.X)
        && BitConverter.SingleToUInt32Bits(Y) == BitConverter.SingleToUInt32Bits(other.Y)
        && BitConverter.SingleToUInt32Bits(Z) == BitConverter.SingleToUInt32Bits(other.Z)
        && BitConverter.SingleToUInt32Bits(W) == BitConverter.SingleToUInt32Bits(other.W);

    public override bool Equals(object? obj) => obj is Quat other && Equals(other);

    /// <summary>A hash of the component bits; it uses no per-process seed.</summary>
    public override int GetHashCode() => unchecked((int)(
        BitConverter.SingleToUInt32Bits(X)
        ^ (BitConverter.SingleToUInt32Bits(Y) * 0x9E3779B1u)
        ^ (BitConverter.SingleToUInt32Bits(Z) * 0x85EBCA77u)
        ^ (BitConverter.SingleToUInt32Bits(W) * 0xC2B2AE3Du)));

    /// <summary>The components in invariant round-trip form, <c>(x, y, z, w)</c>.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"({X:R}, {Y:R}, {Z:R}, {W:R})");
}
