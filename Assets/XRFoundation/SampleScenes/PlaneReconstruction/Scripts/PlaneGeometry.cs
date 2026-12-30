using System.Collections.Generic;
using UnityEngine;

namespace Singray.Foundation.SampleScenes
{
    /// <summary>Builds one world-space mesh from ordered, metre-scale reconstruction boundaries.</summary>
    public sealed class PlaneGeometry
    {
        const int MaxBoundaryPoints = 8192;
        const int MaxFillPoints = 256;
        const float HalfWidth = 0.003f;
        const float Epsilon = 1e-8f;
        readonly List<Vector3> vertices = new List<Vector3>(1024);
        readonly List<Color32> colors = new List<Color32>(1024);
        readonly List<int> triangles = new List<int>(3072);
        readonly List<Vector3> ring = new List<Vector3>(128);
        readonly Vector2[] flat = new Vector2[MaxFillPoints];
        readonly int[] order = new int[MaxFillPoints];
        readonly int[] ears = new int[(MaxFillPoints - 2) * 3];
        int work;

        public int Horizontal { get; private set; }
        public int Vertical { get; private set; }
        public int Inclined { get; private set; }

        public void Build(ReconstructionPacket packet, Mesh mesh, bool fill)
        {
            vertices.Clear();
            colors.Clear();
            triangles.Clear();
            Horizontal = Vertical = Inclined = 0;
            int remaining = MaxBoundaryPoints;
            work = 128000; // Shared clipping budget. All remaining boundaries still receive an outline.
            foreach (var surface in packet.Surfaces)
            {
                var points = surface.Points;
                if (points.Count < 3 || points.Count > remaining) continue;
                remaining -= points.Count;
                ring.Clear();
                foreach (var p in points)
                {
                    if (float.IsNaN(p.sqrMagnitude) || float.IsInfinity(p.sqrMagnitude)) { ring.Clear(); break; }
                    if (ring.Count == 0 || (p - ring[ring.Count - 1]).sqrMagnitude > Epsilon) ring.Add(p);
                }
                if (ring.Count > 2 && (ring[0] - ring[ring.Count - 1]).sqrMagnitude <= Epsilon)
                    ring.RemoveAt(ring.Count - 1);
                if (ring.Count < 3) continue;

                var normal = surface.Normal.normalized;
                if (normal.sqrMagnitude < 0.5f)
                {
                    for (int i = 2; i < ring.Count; ++i)
                        normal += Vector3.Cross(ring[i - 1] - ring[0], ring[i] - ring[0]);
                    normal.Normalize();
                }
                if (!(normal.sqrMagnitude > 0.5f)) continue;
                Color32 color;
                float up = Mathf.Abs(normal.y);
                // Within 15 degrees of a level surface or a vertical wall.
                if (up >= 0.9659258f) { ++Horizontal; color = new Color32(56, 230, 196, 230); }
                else if (up <= 0.2588191f) { ++Vertical; color = new Color32(104, 182, 255, 230); }
                else { ++Inclined; color = new Color32(255, 186, 95, 230); }

                Outline(normal, color);
                if (fill && ring.Count <= MaxFillPoints && work > 0) Fill(normal, color);
            }
            mesh.Clear();
            if (vertices.Count == 0) return;
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0, true);
        }

        void Outline(Vector3 normal, Color32 color)
        {
            int start = vertices.Count, n = ring.Count;
            var previous = Vector3.Cross(normal, ring[0] - ring[n - 1]).normalized;
            for (int i = 0; i < n; ++i)
            {
                int next = (i + 1) % n;
                var side = Vector3.Cross(normal, ring[next] - ring[i]).normalized;
                var join = (previous + side).normalized;
                if (join.sqrMagnitude < 0.5f) join = side;
                // Cap the miter at twice the half-width to avoid spikes at sharp corners.
                var offset = join * (HalfWidth / Mathf.Max(0.5f, Vector3.Dot(join, side)));
                vertices.Add(ring[i] - offset);
                vertices.Add(ring[i] + offset);
                colors.Add(color);
                colors.Add(color);
                int a = start + i * 2, b = start + next * 2;
                triangles.Add(a); triangles.Add(b); triangles.Add(a + 1);
                triangles.Add(a + 1); triangles.Add(b); triangles.Add(b + 1);
                previous = side;
            }
        }

        static float Turn(Vector2 a, Vector2 b, Vector2 p) =>
            (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

        static bool SameSide(float a, float b) =>
            (a > Epsilon && b > Epsilon) || (a < -Epsilon && b < -Epsilon);

        static bool Intersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            if (Mathf.Max(a.x, b.x) < Mathf.Min(c.x, d.x) || Mathf.Max(c.x, d.x) < Mathf.Min(a.x, b.x) ||
                Mathf.Max(a.y, b.y) < Mathf.Min(c.y, d.y) || Mathf.Max(c.y, d.y) < Mathf.Min(a.y, b.y)) return false;
            return !SameSide(Turn(a, b, c), Turn(a, b, d)) && !SameSide(Turn(c, d, a), Turn(c, d, b));
        }

        // Project onto the plane before ear clipping. Never publish a partial fill.
        void Fill(Vector3 normal, Color32 color)
        {
            int n = ring.Count;
            var u = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(normal, u);
            float area = 0;
            for (int i = 0; i < n; ++i)
            {
                var delta = ring[i] - ring[0];
                flat[i] = new Vector2(Vector3.Dot(delta, u), Vector3.Dot(delta, v));
                if (i >= 2) area += Turn(flat[0], flat[i - 1], flat[i]);
            }
            if (Mathf.Abs(area) <= Epsilon) return;
            for (int i = 0; i < n; ++i)
            {
                order[i] = area > 0 ? i : n - 1 - i;
                for (int j = i + 2; j < n; ++j)
                {
                    if (i == 0 && j == n - 1) continue;
                    if (--work < 0 || Intersect(flat[i], flat[i + 1], flat[j], flat[(j + 1) % n])) return;
                }
            }

            int count = n, written = 0;
            while (count >= 3)
            {
                bool clipped = false;
                for (int i = 0; i < count; ++i)
                {
                    if (--work < 0) return;
                    int a = order[(i + count - 1) % count], b = order[i], c = order[(i + 1) % count];
                    if (Turn(flat[a], flat[b], flat[c]) <= Epsilon) continue;
                    bool contains = false;
                    for (int j = 0; j < count; ++j)
                    {
                        if (--work < 0) return;
                        int k = order[j];
                        if (k == a || k == b || k == c) continue;
                        if (Turn(flat[a], flat[b], flat[k]) >= -Epsilon &&
                            Turn(flat[b], flat[c], flat[k]) >= -Epsilon &&
                            Turn(flat[c], flat[a], flat[k]) >= -Epsilon) { contains = true; break; }
                    }
                    if (contains) continue;
                    ears[written++] = a;
                    ears[written++] = b;
                    ears[written++] = c;
                    System.Array.Copy(order, i + 1, order, i, count - i - 1);
                    --count;
                    clipped = true;
                    break;
                }
                if (!clipped) return;
            }
            int start = vertices.Count;
            color.a = 38;
            vertices.AddRange(ring);
            for (int i = 0; i < n; ++i) colors.Add(color);
            for (int i = 0; i < written; ++i) triangles.Add(start + ears[i]);
        }
    }
}
