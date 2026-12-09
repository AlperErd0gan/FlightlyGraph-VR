using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Life in the hall, all made at runtime (nothing in the scene changes): a spot light and an information plaque at each
/// corner model, stars and a few distant aircraft beyond the dome, the small hanging aircraft turning very slightly and
/// the lights of the airliners blinking. Reduce motion stops the movement and the blinking.
/// The aircraft come from Tools -> ExpoHall -> Update Airliner. Adds itself when the scene has the ExpoHall.
/// </summary>
public class HallDecor : MonoBehaviour
{
    [Header("Corner models")]
    [Tooltip("Spot light above each model on the floor (no shadows).")]
    public bool spotLights = true;
    public float spotIntensity = 40f;
    [Tooltip("Plaque place from the model: to the side, and towards the middle of the hall (m).")]
    public Vector2 plaqueOffset = new Vector2(2.7f, 1.5f);
    [Header("Beyond the dome")]
    public int starCount = 900;
    public int distantAircraft = 4;
    [Header("Motion")]
    [Tooltip("How far the small hanging aircraft turn to each side (deg).")]
    public float swayDegrees = 2f;

    private static readonly string[] Facts =
    {
        "<b>One point, one airport</b>\n<size=70%>Every glowing point in the hall is an airport. The busier it is, the bigger.</size>",
        "<b>One arc, one route</b>\n<size=70%>An arc joins two airports with flights between them. Pick one to read about it.</size>",
        "<b>Regions</b>\n<size=70%>The regional view colours airports that fly mostly among themselves.</size>",
        "<b>Network on the map</b>\n<size=70%>The map view puts every airport at its place on the Earth.</size>",
    };

    private class Sway { public Transform plane; public Vector3 position, centre; public Quaternion rotation; public float phase; }
    private class Blink { public Renderer renderer; public float offset; public bool beacon; }
    private class Far { public Transform dot; public float angle, speed, height, radius, offset; public Renderer renderer; }

    private readonly List<Sway> sways = new List<Sway>();
    private readonly List<Blink> blinks = new List<Blink>();
    private readonly List<Far> distant = new List<Far>();
    private readonly List<Object> made = new List<Object>(); // runtime meshes and materials, destroyed with this

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToScene()
    {
        if (GameObject.Find("ExpoHall") == null || FindFirstObjectByType<HallDecor>() != null) return;
        new GameObject("HallDecor").AddComponent<HallDecor>();
    }

    private void Start()
    {
        GameObject hall = GameObject.Find("ExpoHall");
        if (hall == null) return;
        BuildSky();
        Transform details = hall.transform.Find("Details");
        Transform models = details != null ? details.Find("Aircraft_Models") : null;
        if (details != null) AddLights(details.Find("Airliner"), 0f);
        if (models == null)
        {
            Debug.Log("HallDecor: no aircraft models (Tools -> ExpoHall -> Update Airliner); no corner plaques.");
            return;
        }
        int corner = 0, hanging = 0;
        bool batched = false;
        foreach (Transform child in models)
        {
            if (child.name.StartsWith("Display_Stand_")) BuildCorner(child, corner++);
            else if (child.name.StartsWith("Hanging_") && child.name != "Hanging_Cables")
            {
                AddLights(child, 0.4f * ++hanging);
                Renderer renderer = child.GetComponent<Renderer>();
                if (renderer == null) continue;
                if (renderer.isPartOfStaticBatch) batched = true; // batched meshes cannot move
                else sways.Add(new Sway { plane = child, position = child.position, rotation = child.rotation, centre = renderer.bounds.center, phase = 2.1f * hanging });
            }
        }
        if (batched) Debug.LogWarning("HallDecor: the hanging aircraft are static (run Tools -> ExpoHall -> Update Airliner again); they do not move.");
    }

    private void OnDestroy()
    {
        foreach (Object o in made) if (o != null) Destroy(o);
    }

    // ---- Corner models: light and plaque ----------------------------------------------------

    private void BuildCorner(Transform stand, int index)
    {
        Vector3 floor = stand.position;
        Vector3 outward = Vector3.ProjectOnPlane(floor, Vector3.up).normalized;
        if (outward.sqrMagnitude < 0.5f) return;

        if (spotLights)
        {
            Light spot = new GameObject("Corner Spot").AddComponent<Light>();
            spot.transform.SetParent(transform, false);
            spot.transform.position = floor - outward * 1.1f + Vector3.up * 4.2f;
            spot.transform.rotation = Quaternion.LookRotation(floor + Vector3.up * 1.2f - spot.transform.position);
            spot.type = LightType.Spot;
            spot.spotAngle = 62f;
            spot.innerSpotAngle = 34f;
            spot.range = 7f;
            spot.intensity = spotIntensity;
            spot.color = new Color(1f, 0.95f, 0.86f);
            spot.shadows = LightShadows.None;
        }

        // A lectern beside the model, leaning back. Beside, not in front: a lift stands between the model and the middle of
        // the hall and would hide it.
        Vector3 spotOnFloor = floor - outward * plaqueOffset.y + Vector3.Cross(Vector3.up, outward) * plaqueOffset.x;
        Vector3 away = Vector3.ProjectOnPlane(spotOnFloor, Vector3.up).normalized; // read it coming from the middle
        var size = new Vector2(820f, 440f);
        Canvas canvas = UIKit.WorldCanvas("Corner Plaque", size);
        canvas.transform.SetParent(transform, false);
        canvas.transform.localScale *= 1.3f;
        canvas.transform.SetPositionAndRotation(spotOnFloor + Vector3.up * 1.15f,
                                                Quaternion.LookRotation(away) * Quaternion.Euler(25f, 0f, 0f));
        UIKit.Stretch(UIKit.Box(canvas.transform, "Background", UIKit.PanelColor, UIKit.PanelRadius).rectTransform);
        TextMeshProUGUI text = UIKit.Text(canvas.transform, Facts[index % Facts.Length], 58f, UIKit.TextColor,
                                          44f, 40f, size.x - 88f, size.y - 80f, TextAlignmentOptions.Center);
        text.richText = true;
        text.textWrappingMode = TextWrappingModes.Normal;

        Renderer look = stand.GetComponent<Renderer>();
        if (look == null) return;
        GameObject pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        pole.name = "Corner Plaque Pole";
        Destroy(pole.GetComponent<Collider>());
        pole.transform.SetParent(transform, false);
        pole.transform.position = spotOnFloor + away * 0.04f + Vector3.up * 0.45f;
        pole.transform.localScale = new Vector3(0.08f, 0.45f, 0.08f);
        pole.GetComponent<Renderer>().sharedMaterial = look.sharedMaterials[look.sharedMaterials.Length - 1]; // the stand's steel
    }

    // ---- Beyond the dome --------------------------------------------------------------------

    private Material Unlit(Color color)
    {
        var material = new Material(Shader.Find("Sprites/Default")) { name = "Hall Decor (runtime)", color = color };
        made.Add(material);
        return material;
    }

    // Small squares far outside the dome, each facing the middle of the hall; the walls hide whatever is low.
    private void BuildSky()
    {
        const float radius = 140f;
        var random = new System.Random(5);
        var vertices = new Vector3[starCount * 4];
        var colors = new Color[starCount * 4];
        var triangles = new int[starCount * 6];
        for (int i = 0; i < starCount; i++)
        {
            float y = Mathf.Lerp(0.08f, 1f, (float)random.NextDouble());
            float a = (float)random.NextDouble() * Mathf.PI * 2f;
            float flat = Mathf.Sqrt(1f - y * y);
            Vector3 direction = new Vector3(Mathf.Cos(a) * flat, y, Mathf.Sin(a) * flat);
            Vector3 right = Vector3.Cross(Vector3.forward, direction).normalized;
            if (right.sqrMagnitude < 0.5f) right = Vector3.right;
            Vector3 up = Vector3.Cross(direction, right);
            float bright = Mathf.Pow((float)random.NextDouble(), 2.5f);
            float size = Mathf.Lerp(0.12f, 0.45f, bright);
            Color color = Color.Lerp(new Color(0.65f, 0.75f, 1f), new Color(1f, 0.93f, 0.8f), (float)random.NextDouble());
            color.a = Mathf.Lerp(0.35f, 1f, bright);
            Vector3 centre = direction * radius;
            vertices[4 * i] = centre - right * size;
            vertices[4 * i + 1] = centre + up * size;
            vertices[4 * i + 2] = centre + right * size;
            vertices[4 * i + 3] = centre - up * size;
            for (int k = 0; k < 4; k++) colors[4 * i + k] = color;
            int[] quad = { 0, 1, 2, 0, 2, 3 };
            for (int k = 0; k < 6; k++) triangles[6 * i + k] = 4 * i + quad[k];
        }
        var mesh = new Mesh { name = "Hall Stars", vertices = vertices, colors = colors, triangles = triangles };
        made.Add(mesh);
        var stars = new GameObject("Stars");
        stars.transform.SetParent(transform, false);
        stars.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer renderer = stars.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = Unlit(Color.white);
        renderer.shadowCastingMode = ShadowCastingMode.Off;

        for (int i = 0; i < distantAircraft; i++)
        {
            Renderer dot = Dot("Distant Aircraft", transform, 0.55f, Unlit(i % 2 == 0 ? Color.white : new Color(1f, 0.35f, 0.3f)));
            distant.Add(new Far
            {
                dot = dot.transform, renderer = dot, angle = 360f * i / Mathf.Max(1, distantAircraft),
                speed = (i % 2 == 0 ? 1f : -1f) * (0.8f + 0.35f * i), height = 55f + 14f * i, radius = 105f - 8f * i, offset = 0.31f * i,
            });
        }
        MoveDistant(0f);
    }

    private static Renderer Dot(string name, Transform parent, float size, Material material)
    {
        GameObject dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        dot.name = name;
        Destroy(dot.GetComponent<Collider>());
        dot.transform.SetParent(parent, false);
        dot.transform.localScale = Vector3.one * size;
        Renderer renderer = dot.GetComponent<Renderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return renderer;
    }

    private void MoveDistant(float dt)
    {
        foreach (Far f in distant)
        {
            f.angle += f.speed * dt;
            f.dot.position = Quaternion.Euler(0f, f.angle, 0f) * new Vector3(0f, f.height, f.radius);
        }
    }

    // ---- Blinking and turning ---------------------------------------------------------------

    // Wing tip strobes and the beacon on top, in the airliner model's own coordinates.
    private void AddLights(Transform plane, float offset)
    {
        if (plane == null) return;
        Material strobe = Unlit(Color.white), beacon = Unlit(new Color(1f, 0.18f, 0.12f));
        foreach (float side in new[] { -1f, 1f })
        {
            Renderer tip = Dot("Strobe", plane, 0.2f, strobe);
            tip.transform.localPosition = new Vector3(side * 5.78f, -0.02f, 7.2f);
            tip.enabled = false;
            blinks.Add(new Blink { renderer = tip, offset = offset });
        }
        Renderer top = Dot("Beacon", plane, 0.17f, beacon);
        top.transform.localPosition = new Vector3(0f, 0.74f, 5.6f);
        top.enabled = false;
        blinks.Add(new Blink { renderer = top, offset = offset, beacon = true });
    }

    private void Update()
    {
        bool still = Comfort.ReduceMotion;
        float time = Time.time;
        foreach (Blink b in blinks)
        {
            float t = Mathf.Repeat(time + b.offset, 1.6f);
            // Strobes: two short flashes; beacon: one longer one half a period later.
            b.renderer.enabled = !still && (b.beacon ? t > 0.8f && t < 0.98f : t < 0.05f || (t > 0.16f && t < 0.21f));
        }
        foreach (Far f in distant) f.renderer.enabled = still || Mathf.Repeat(time * 0.9f + f.offset, 1f) < 0.5f;
        if (!still) MoveDistant(Time.deltaTime);
        foreach (Sway s in sways)
        {
            float angle = still ? 0f : Mathf.Sin(time * 0.35f + s.phase) * swayDegrees;
            Quaternion turn = Quaternion.AngleAxis(angle, Vector3.up); // about the vertical, so the cables stay on
            s.plane.SetPositionAndRotation(s.centre + turn * (s.position - s.centre), turn * s.rotation);
        }
    }
}
