using System;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // With floats the errors of a thousand steps add up, and the angles that the components snap at can't be told from 0.

    /// <summary>A Vector3 of doubles.</summary>
    internal readonly struct Double3
    {
        public readonly double X, Y, Z;

        public Double3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static implicit operator Double3(Vector3 v) => new Double3(v.x, v.y, v.z);
        public static explicit operator Vector3(Double3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);

        public static Double3 operator +(Double3 a, Double3 b) => new Double3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Double3 operator -(Double3 a, Double3 b) => new Double3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Double3 operator *(Double3 v, double by) => new Double3(v.X * by, v.Y * by, v.Z * by);

        public static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        /// <summary>The largest of the three, signs aside.</summary>
        public double Size => Math.Max(Math.Max(Math.Abs(X), Math.Abs(Y)), Math.Abs(Z));
        /// <summary>Of length 1; stays 0 when there is no direction.</summary>
        public Double3 Direction => this * (1.0 / Math.Max(Math.Sqrt(Dot(this, this)), 1e-12));
    }

    /// <summary>A rotation, as a Quaternion of doubles.</summary>
    internal readonly struct DoubleTurn
    {
        private readonly double _x, _y, _z, _w;

        private DoubleTurn(double x, double y, double z, double w)
        {
            double by = 1.0 / Math.Max(Math.Sqrt(x * x + y * y + z * z + w * w), 1e-12);
            _x = x * by;
            _y = y * by;
            _z = z * by;
            _w = w * by;
        }

        public static DoubleTurn None => new DoubleTurn(0.0, 0.0, 0.0, 1.0);
        public static implicit operator DoubleTurn(Quaternion q) => new DoubleTurn(q.x, q.y, q.z, q.w);

        public static DoubleTurn Around(Vector3 axis, double degrees)
        {
            double half = degrees * (Math.PI / 360.0), sine = Math.Sin(half);
            return new DoubleTurn(axis.x * sine, axis.y * sine, axis.z * sine, Math.Cos(half));
        }

        /// <summary>The shortest one between two directions of length 1.</summary>
        public static DoubleTurn Between(Double3 from, Double3 to)
        {
            double along = 1.0 + Double3.Dot(from, to);
            // Nothing is the shortest way to the opposite direction, so any axis will do.
            if (along < 1e-12) return Math.Abs(from.X) < 0.9 ? new DoubleTurn(0.0, from.Z, -from.Y, 0.0) : new DoubleTurn(-from.Z, 0.0, from.X, 0.0);
            return new DoubleTurn(from.Y * to.Z - from.Z * to.Y, from.Z * to.X - from.X * to.Z, from.X * to.Y - from.Y * to.X, along);
        }

        public DoubleTurn Inverse => new DoubleTurn(-_x, -_y, -_z, _w);

        /// <summary>First <paramref name="b"/>, then <paramref name="a"/>.</summary>
        public static DoubleTurn operator *(DoubleTurn a, DoubleTurn b) => new DoubleTurn(
            a._w * b._x + a._x * b._w + a._y * b._z - a._z * b._y,
            a._w * b._y + a._y * b._w + a._z * b._x - a._x * b._z,
            a._w * b._z + a._z * b._w + a._x * b._y - a._y * b._x,
            a._w * b._w - a._x * b._x - a._y * b._y - a._z * b._z);

        public static Double3 operator *(DoubleTurn turn, Double3 v)
        {
            double x = 2.0 * (turn._y * v.Z - turn._z * v.Y), y = 2.0 * (turn._z * v.X - turn._x * v.Z), z = 2.0 * (turn._x * v.Y - turn._y * v.X);
            return new Double3(
                v.X + turn._w * x + turn._y * z - turn._z * y,
                v.Y + turn._w * y + turn._z * x - turn._x * z,
                v.Z + turn._w * z + turn._x * y - turn._y * x);
        }
    }
}
