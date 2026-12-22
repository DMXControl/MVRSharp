using System;
using System.Collections.Generic;
using System.Numerics;

namespace MVRSharp.Types
{
    /// <summary>
    /// MVR <c>Matrix</c>: a 4x3 transform <c>{u1,u2,u3}{v1,v2,v3}{w1,w2,w3}{o1,o2,o3}</c>. U, V and W are the axes of the
    /// local coordinate system, O is its origin in millimetres; right-handed, Z up. Stored in double precision, so that
    /// positions far away from the origin survive reading and writing. Start from <see cref="Identity"/>:
    /// <c>default(MvrMatrix)</c> is all zeros.
    /// </summary>
    public readonly struct MvrMatrix : IEquatable<MvrMatrix>
    {
        /// <summary>No rotation, no scale, no offset: the default of the format.</summary>
        public static readonly MvrMatrix Identity = new MvrMatrix(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0);

        public double U1 { get; }
        public double U2 { get; }
        public double U3 { get; }
        public double V1 { get; }
        public double V2 { get; }
        public double V3 { get; }
        public double W1 { get; }
        public double W2 { get; }
        public double W3 { get; }

        /// <summary>X position in millimetres.</summary>
        public double O1 { get; }

        /// <summary>Y position in millimetres.</summary>
        public double O2 { get; }

        /// <summary>Z position (height) in millimetres.</summary>
        public double O3 { get; }

        public MvrMatrix(double u1, double u2, double u3, double v1, double v2, double v3,
            double w1, double w2, double w3, double o1, double o2, double o3)
        {
            U1 = u1;
            U2 = u2;
            U3 = u3;
            V1 = v1;
            V2 = v2;
            V3 = v3;
            W1 = w1;
            W2 = w2;
            W3 = w3;
            O1 = o1;
            O2 = o2;
            O3 = o3;
        }

        /// <summary>A pure offset in millimetres.</summary>
        public static MvrMatrix CreateTranslation(double x, double y, double z) => new MvrMatrix(1, 0, 0, 0, 1, 0, 0, 0, 1, x, y, z);

        /// <summary>True when there is neither rotation nor scale.</summary>
        public bool IsTranslation => U1 == 1 && U2 == 0 && U3 == 0 && V1 == 0 && V2 == 1 && V3 == 0 && W1 == 0 && W2 == 0 && W3 == 1;

        public bool IsIdentity => IsTranslation && O1 == 0 && O2 == 0 && O3 == 0;

        /// <summary>
        /// Combines two transforms like <see cref="Matrix4x4"/> does: <c>child * parent</c> is the child's transform in the
        /// coordinate system the parent lives in.
        /// </summary>
        public static MvrMatrix operator *(MvrMatrix a, MvrMatrix b)
        {
            var (u1, u2, u3) = b.Rotate(a.U1, a.U2, a.U3);
            var (v1, v2, v3) = b.Rotate(a.V1, a.V2, a.V3);
            var (w1, w2, w3) = b.Rotate(a.W1, a.W2, a.W3);
            var (o1, o2, o3) = b.Transform(a.O1, a.O2, a.O3);
            return new MvrMatrix(u1, u2, u3, v1, v2, v3, w1, w2, w3, o1, o2, o3);
        }

        /// <summary>Applies the transform to a point.</summary>
        public (double X, double Y, double Z) Transform(double x, double y, double z)
        {
            var (rx, ry, rz) = Rotate(x, y, z);
            return (rx + O1, ry + O2, rz + O3);
        }

        private (double, double, double) Rotate(double x, double y, double z) =>
            (x * U1 + y * V1 + z * W1, x * U2 + y * V2 + z * W2, x * U3 + y * V3 + z * W3);

        /// <summary>The same transform for System.Numerics (single precision, still in millimetres).</summary>
        public Matrix4x4 ToMatrix4x4() => new Matrix4x4(
            (float)U1, (float)U2, (float)U3, 0,
            (float)V1, (float)V2, (float)V3, 0,
            (float)W1, (float)W2, (float)W3, 0,
            (float)O1, (float)O2, (float)O3, 1);

        /// <summary>Takes over a System.Numerics transform. The fourth column is ignored: MVR has no projections.</summary>
        public static MvrMatrix FromMatrix4x4(Matrix4x4 m) =>
            new MvrMatrix(m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43);

        public static MvrMatrix Parse(string value) =>
            TryParse(value, out var result) ? result : throw new FormatException($"'{value}' is not a valid MVR Matrix.");

        /// <summary>Parses four brace-enclosed rows of three numbers.</summary>
        public static bool TryParse(string? value, out MvrMatrix result)
        {
            result = Identity;
            if (value == null) return false;
            var rows = value.Split('}');
            if (rows.Length != 5 || rows[4].Trim().Length != 0) return false;

            var v = new double[12];
            for (var row = 0; row < 4; row++)
            {
                var text = rows[row].Trim();
                if (text.Length == 0 || text[0] != '{') return false;
                var columns = text.Substring(1).Split(',');
                if (columns.Length != 3) return false;
                for (var column = 0; column < 3; column++)
                {
                    if (!MvrFormat.TryParseDouble(columns[column], out v[row * 3 + column])) return false;
                }
            }

            result = new MvrMatrix(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11]);
            return true;
        }

        private IEnumerable<double> Values()
        {
            yield return U1;
            yield return U2;
            yield return U3;
            yield return V1;
            yield return V2;
            yield return V3;
            yield return W1;
            yield return W2;
            yield return W3;
            yield return O1;
            yield return O2;
            yield return O3;
        }

        internal bool IsFinite()
        {
            foreach (var value in Values())
                if (double.IsNaN(value) || double.IsInfinity(value)) return false;
            return true;
        }

        public bool Equals(MvrMatrix other) =>
            U1.Equals(other.U1) && U2.Equals(other.U2) && U3.Equals(other.U3) &&
            V1.Equals(other.V1) && V2.Equals(other.V2) && V3.Equals(other.V3) &&
            W1.Equals(other.W1) && W2.Equals(other.W2) && W3.Equals(other.W3) &&
            O1.Equals(other.O1) && O2.Equals(other.O2) && O3.Equals(other.O3);

        public override bool Equals(object? obj) => obj is MvrMatrix other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var value in Values()) hash.Add(value);
            return hash.ToHashCode();
        }

        public static bool operator ==(MvrMatrix left, MvrMatrix right) => left.Equals(right);
        public static bool operator !=(MvrMatrix left, MvrMatrix right) => !left.Equals(right);

        public override string ToString()
        {
            static string F(double value) => MvrFormat.FormatDouble(value);
            return $"{{{F(U1)},{F(U2)},{F(U3)}}}{{{F(V1)},{F(V2)},{F(V3)}}}{{{F(W1)},{F(W2)},{F(W3)}}}{{{F(O1)},{F(O2)},{F(O3)}}}";
        }
    }
}
