using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Short fading tails behind the aircraft (Night look): one mesh for all of them, drawn with the route ribbon
/// shader (camera-facing, vertex colours, one eye each in the headset). A tail is straight, behind the nose
/// direction; it is not the flown path. Per frame: Clear, Add for each aircraft, Draw.
/// </summary>
public class AircraftTrails
{
    private readonly List<Vector3> vertices = new List<Vector3>();
    private readonly List<Vector3> directions = new List<Vector3>();
    private readonly List<Vector2> sides = new List<Vector2>(); // x = side (-1 / +1), y = width (m)
    private readonly List<Color32> colors = new List<Color32>();
    private readonly List<int> triangles = new List<int>();
    private Mesh mesh;
    private Material material;

    public void Clear()
    {
        vertices.Clear();
        directions.Clear();
        sides.Clear();
        colors.Clear();
        triangles.Clear();
    }

    /// <summary>A tail from `head` back against `forward`, `length` m long and `width` m wide at the aircraft.</summary>
    public void Add(Vector3 head, Vector3 forward, float length, float width, Color color)
    {
        forward.Normalize();
        int first = vertices.Count;
        Color end = color;
        end.a = 0f;
        color.a = 0.75f;
        AddPoint(head, forward, width, color);
        AddPoint(head - forward * length, forward, width * 0.3f, end);
        triangles.Add(first);
        triangles.Add(first + 2);
        triangles.Add(first + 1);
        triangles.Add(first + 1);
        triangles.Add(first + 2);
        triangles.Add(first + 3);
    }

    private void AddPoint(Vector3 position, Vector3 direction, float width, Color32 color)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            vertices.Add(position);
            directions.Add(direction);
            sides.Add(new Vector2(side, width));
            colors.Add(color);
        }
    }

    public void Draw(int layer)
    {
        if (vertices.Count == 0 || !Create()) return;
        // The triangles only change with the number of aircraft: else just the points are written.
        bool resized = vertices.Count != mesh.vertexCount;
        if (resized) mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetNormals(directions);
        mesh.SetUVs(0, sides);
        mesh.SetColors(colors);
        if (resized) mesh.SetTriangles(triangles, 0, false);
        var parameters = new RenderParams(material)
        {
            layer = layer,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            worldBounds = new Bounds(Vector3.zero, Vector3.one * 100000f),
        };
        Graphics.RenderMesh(parameters, mesh, 0, Matrix4x4.identity);
    }

    private bool Create()
    {
        if (material != null) return true;
        Shader shader = Shader.Find("FlightlyVR/EdgeRibbon");
        if (shader == null) return false;
        material = new Material(shader) { name = "Aircraft Trails (runtime)" };
        // As the routes: before the panels and labels (the mesh's bounds say nothing about its distance).
        material.renderQueue = (int)RenderQueue.Transparent - 8;
        mesh = new Mesh { name = "Aircraft Trails", indexFormat = IndexFormat.UInt32 };
        mesh.MarkDynamic();
        return true;
    }

    public void Destroy()
    {
        if (material != null) Object.Destroy(material);
        if (mesh != null) Object.Destroy(mesh);
    }
}
