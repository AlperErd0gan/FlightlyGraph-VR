using System.Collections.Generic;
using UnityEngine;

/// <summary>The low-poly airliner model, built in code (used by the start screen).</summary>
public static class AircraftMesh
{
    /// <summary>
    /// Default aircraft, 1 m long (scaled by the caller), nose along +Z, up +Y: a low-poly
    /// airliner — round fuselage with nose and tail cones, swept wings and tailplane with some
    /// thickness, two engines under the wings, a fin. Flat-shaded: every triangle has its own
    /// vertices and an outward normal, so a lit material shows its shape.
    /// </summary>
    public static Mesh Build(int fuselageSides = 10)
    {
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();

        // One triangle, wound so its front (and normal) faces `outward`.
        void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (Vector3.Dot(n, outward) < 0f)
            {
                (b, c) = (c, b);
                n = -n;
            }
            n.Normalize();
            int i = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            normals.Add(n);
            normals.Add(n);
            normals.Add(n);
            triangles.Add(i);
            triangles.Add(i + 1);
            triangles.Add(i + 2);
        }

        // A tube along Z through `rings` (z, radius), sides sides, centred on (x, y); radius 0 = a point.
        void Tube(float x, float y, (float z, float r)[] rings, int sides)
        {
            for (int k = 0; k + 1 < rings.Length; k++)
            {
                for (int j = 0; j < sides; j++)
                {
                    float a0 = 2f * Mathf.PI * j / sides, a1 = 2f * Mathf.PI * (j + 1) / sides;
                    Vector3 Ring(int ring, float a) => new Vector3(x + Mathf.Cos(a) * rings[ring].r, y + Mathf.Sin(a) * rings[ring].r, rings[ring].z);
                    Vector3 p00 = Ring(k, a0), p01 = Ring(k, a1), p10 = Ring(k + 1, a0), p11 = Ring(k + 1, a1);
                    Vector3 outward = new Vector3(Mathf.Cos((a0 + a1) * 0.5f), Mathf.Sin((a0 + a1) * 0.5f), 0f);
                    if (rings[k].r > 0f) Tri(p00, p01, p11, outward);
                    if (rings[k + 1].r > 0f) Tri(p00, p11, p10, outward);
                    else Tri(p00, p01, p10, outward);
                }
            }
        }

        // A thin plate: outline in its own plane (u, v), `axis` = 1 for horizontal (y = level),
        // 0 for vertical (x = level); thickness t. Top, bottom and the edges.
        void Plate(Vector2[] outline, float level, float t, bool horizontal)
        {
            Vector3 At(Vector2 p, float side) => horizontal
                ? new Vector3(p.x, level + side * t * 0.5f, p.y)
                : new Vector3(level + side * t * 0.5f, p.x, p.y);
            Vector3 up = horizontal ? Vector3.up : Vector3.right;
            for (int i = 1; i + 1 < outline.Length; i++)
            {
                Tri(At(outline[0], 1f), At(outline[i], 1f), At(outline[i + 1], 1f), up);
                Tri(At(outline[0], -1f), At(outline[i], -1f), At(outline[i + 1], -1f), -up);
            }
            Vector2 centre = Vector2.zero;
            foreach (Vector2 p in outline) centre += p;
            centre /= outline.Length;
            for (int i = 0; i < outline.Length; i++)
            {
                Vector2 a = outline[i], b = outline[(i + 1) % outline.Length];
                Vector2 mid = (a + b) * 0.5f - centre;
                Vector3 outward = horizontal ? new Vector3(mid.x, 0f, mid.y) : new Vector3(0f, mid.x, mid.y);
                Tri(At(a, 1f), At(b, 1f), At(b, -1f), outward);
                Tri(At(a, 1f), At(b, -1f), At(a, -1f), outward);
            }
        }

        // Fuselage: nose cone, cabin, tail cone (slightly raised, as on airliners).
        Tube(0f, 0f, new[] { (0.5f, 0f), (0.46f, 0.03f), (0.4f, 0.05f), (0.3f, 0.058f), (-0.25f, 0.058f), (-0.4f, 0.04f), (-0.5f, 0f) }, fuselageSides);
        // Wings (low, swept back) and tailplane.
        Plate(new[] { new Vector2(0.04f, 0.14f), new Vector2(0.5f, -0.1f), new Vector2(0.5f, -0.16f), new Vector2(0.04f, -0.08f) }, -0.025f, 0.016f, true);
        Plate(new[] { new Vector2(-0.04f, 0.14f), new Vector2(-0.04f, -0.08f), new Vector2(-0.5f, -0.16f), new Vector2(-0.5f, -0.1f) }, -0.025f, 0.016f, true);
        Plate(new[] { new Vector2(0.03f, -0.33f), new Vector2(0.19f, -0.43f), new Vector2(0.19f, -0.48f), new Vector2(0.03f, -0.45f) }, 0.015f, 0.01f, true);
        Plate(new[] { new Vector2(-0.03f, -0.33f), new Vector2(-0.03f, -0.45f), new Vector2(-0.19f, -0.48f), new Vector2(-0.19f, -0.43f) }, 0.015f, 0.01f, true);
        // Fin (vertical; outline in (y, z)).
        Plate(new[] { new Vector2(0.03f, -0.26f), new Vector2(0.21f, -0.43f), new Vector2(0.21f, -0.49f), new Vector2(0.03f, -0.48f) }, 0f, 0.01f, false);
        // Engines under the wings.
        var engine = new[] { (0.13f, 0.022f), (0.12f, 0.03f), (-0.02f, 0.03f), (-0.05f, 0.02f) };
        Tube(0.19f, -0.065f, engine, Mathf.Max(6, fuselageSides * 4 / 5));
        Tube(-0.19f, -0.065f, engine, Mathf.Max(6, fuselageSides * 4 / 5));

        var mesh = new Mesh { name = "Aircraft" };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        return mesh;
    }
}
