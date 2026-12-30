using System;
using System.Collections.Generic;
using UnityEngine;

namespace Singray.Foundation.SampleScenes
{
    /// <summary>Decodes one little-endian ToF reconstruction snapshot. Surface storage is reused on the next Parse.</summary>
    public sealed class ReconstructionPacket
    {
        public enum Result { Complete, Truncated, Invalid }

        public sealed class Surface
        {
            public readonly List<Vector3> Points = new List<Vector3>();
            public Vector3 Normal;
            public double Distance;
        }

        // Demo budgets limit allocations and the amount of geometry processed per update.
        private const int MaxPlanes = 256;
        private const int MaxPointsPerPlane = 16384;
        private const int MaxPointsTotal = 65536;
        private const int MaxIdBytes = 4096;
        private const float PointEpsilonSquared = 1e-10f;

        private readonly List<Surface> pool = new List<Surface>();
        public readonly List<Surface> Surfaces = new List<Surface>();
        public int SkippedCount { get; private set; }

        public Result Parse(byte[] data, int length)
        {
            Surfaces.Clear();
            SkippedCount = 0;
            if (data == null || length < 0 || length > data.Length || !BitConverter.IsLittleEndian)
                return Result.Invalid;
            if (length < 4) return Result.Truncated;

            int count = BitConverter.ToInt32(data, 0);
            if (count < 0 || count > MaxPlanes) return Result.Invalid;
            int offset = 4;
            int remainingPoints = MaxPointsTotal;
            for (int i = 0; i < count; i++)
            {
                // The native getter may return true with only complete records that fit.
                // The header still counts every plane, even when the first record did not fit.
                if (length - offset < 4) return Reject(Result.Truncated);
                int n = BitConverter.ToInt32(data, offset);
                offset += 4;
                if (n < 0 || n > MaxPointsPerPlane || n > remainingPoints)
                    return Reject(Result.Invalid);
                remainingPoints -= n;

                // Each XYZ is three doubles. Then normal XYZ, distance and an int32 ID byte count.
                if (length - offset < 24 * n + 36) return Reject(Result.Truncated);
                int idOffset = offset + 24 * n + 32;
                int idBytes = BitConverter.ToInt32(data, idOffset);
                if (idBytes < 0 || idBytes > MaxIdBytes) return Reject(Result.Invalid);
                if (length - idOffset - 4 < idBytes) return Reject(Result.Truncated);

                if (Surfaces.Count == pool.Count) pool.Add(new Surface());
                Surface surface = pool[Surfaces.Count];
                List<Vector3> points = surface.Points;
                points.Clear();
                for (int j = 0; j < n; j++, offset += 24)
                {
                    Vector3 point = ReadVector(data, offset);
                    if (!InRange(point)) return Reject(Result.Invalid);
                    if (points.Count == 0 || (point - points[points.Count - 1]).sqrMagnitude > PointEpsilonSquared)
                        points.Add(point);
                }

                surface.Normal = ReadVector(data, offset);
                surface.Distance = BitConverter.ToDouble(data, offset + 24);
                if (!InRange(surface.Normal) || double.IsNaN(surface.Distance) || double.IsInfinity(surface.Distance))
                    return Reject(Result.Invalid);
                // The opaque ID has no terminator or alignment padding.
                offset = idOffset + 4 + idBytes;

                int last = points.Count - 1;
                if (last > 0 && (points[last] - points[0]).sqrMagnitude <= PointEpsilonSquared)
                    points.RemoveAt(last);
                if (surface.Normal.sqrMagnitude > PointEpsilonSquared && HasArea(points))
                    Surfaces.Add(surface);
                else
                    SkippedCount++;
            }

            return offset == length ? Result.Complete : Reject(Result.Invalid);
        }

        private Result Reject(Result reason)
        {
            Surfaces.Clear();
            SkippedCount = 0;
            return reason;
        }

        private static Vector3 ReadVector(byte[] data, int offset)
        {
            // Reflect both vertices and normals into the Unity coordinate system.
            return new Vector3((float)BitConverter.ToDouble(data, offset),
                -(float)BitConverter.ToDouble(data, offset + 8),
                (float)BitConverter.ToDouble(data, offset + 16));
        }

        private static bool InRange(Vector3 v)
        {
            // Finite bounds keep cross products and squared distances in float range.
            return Mathf.Abs(v.x) <= 1e6f && Mathf.Abs(v.y) <= 1e6f && Mathf.Abs(v.z) <= 1e6f;
        }

        private static bool HasArea(List<Vector3> points)
        {
            if (points.Count < 3) return false;
            Vector3 edge = points[1] - points[0];
            float threshold = edge.sqrMagnitude * PointEpsilonSquared;
            for (int i = 2; i < points.Count; i++)
            {
                if (Vector3.Cross(edge, points[i] - points[0]).sqrMagnitude > threshold)
                    return true;
            }
            return false;
        }
    }
}
