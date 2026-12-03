using System.Collections.Generic;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// A "?" model built in code (no asset files): a round tube bent into the hook and stem, with rounded ends,
    /// plus a ball for the dot. It stands in for a partner's charm this game can't show (a DLC charm when this
    /// player doesn't have the DLC). One unit tall, base at y = 0, centred on x, lying in the XY plane.
    /// </summary>
    internal static class QuestionMark
    {
        private static Mesh _mesh;
        private static Material _mat;

        private const float Tube = 0.075f;   // tube radius
        private const int Sides = 14;        // around the tube
        private const float DotRadius = 0.095f;

        public static Mesh Mesh => _mesh != null ? _mesh : (_mesh = Build());

        private static Mesh Build()
        {
            // The centre line: an arc over the top (hook), then a short straight stem down.
            var path = new List<Vector3>();
            Vector3 c = new Vector3(0f, 0.70f, 0f);
            const float R = 0.20f;
            const int arcSteps = 26;
            const float endDeg = -70f;
            for (int i = 0; i <= arcSteps; i++)
            {
                float a = Mathf.Lerp(155f, endDeg, i / (float)arcSteps) * Mathf.Deg2Rad;
                path.Add(c + new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f) * R);
            }
            // Bend smoothly from the end of the hook into a straight-down stem (no kink): a quadratic curve whose
            // control point sits where the hook's end tangent meets the stem's line (x = 0).
            Vector3 p0 = path[path.Count - 1];
            float e = endDeg * Mathf.Deg2Rad;
            Vector3 hookEnd = new Vector3(Mathf.Sin(e), -Mathf.Cos(e), 0f); // clockwise tangent
            Vector3 q = p0 + hookEnd * (-p0.x / hookEnd.x);
            Vector3 p2 = new Vector3(0f, 0.39f, 0f);
            for (int i = 1; i <= 8; i++)
            {
                float t = i / 8f;
                path.Add((1 - t) * (1 - t) * p0 + 2 * (1 - t) * t * q + t * t * p2);
            }
            path.Add(new Vector3(0f, 0.33f, 0f));

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var tris = new List<int>();

            // Tube rings along the path. The path is flat, so the ring frame is (in-plane normal, Z).
            for (int i = 0; i < path.Count; i++)
            {
                Vector3 t = (path[Mathf.Min(i + 1, path.Count - 1)] - path[Mathf.Max(i - 1, 0)]).normalized;
                Vector3 n = Vector3.Cross(t, Vector3.forward).normalized;
                for (int s = 0; s < Sides; s++)
                {
                    float a = s / (float)Sides * Mathf.PI * 2f;
                    Vector3 dir = n * Mathf.Cos(a) + Vector3.forward * Mathf.Sin(a);
                    verts.Add(path[i] + dir * Tube);
                    norms.Add(dir);
                }
            }
            for (int i = 0; i < path.Count - 1; i++)
                for (int s = 0; s < Sides; s++)
                {
                    int a = i * Sides + s, b = i * Sides + (s + 1) % Sides;
                    int a2 = a + Sides, b2 = b + Sides;
                    tris.AddRange(new[] { a, a2, b, b, a2, b2 });
                }

            // Rounded ends and the dot.
            AddSphere(verts, norms, tris, path[0], Tube, 10, 14);
            AddSphere(verts, norms, tris, path[path.Count - 1], Tube, 10, 14);
            AddSphere(verts, norms, tris, new Vector3(0f, 0.11f, 0f), DotRadius, 12, 16);

            // Base at y = 0.
            float minY = float.MaxValue;
            foreach (var v in verts) minY = Mathf.Min(minY, v.y);
            for (int i = 0; i < verts.Count; i++) verts[i] -= new Vector3(0f, minY, 0f);

            var m = new Mesh { name = "Coop Question Mark" };
            m.SetVertices(verts);
            m.SetNormals(norms);
            m.SetTriangles(tris, 0);
            m.RecalculateBounds();
            return m;
        }

        private static void AddSphere(List<Vector3> verts, List<Vector3> norms, List<int> tris, Vector3 centre, float r, int rings, int segs)
        {
            int start = verts.Count;
            for (int i = 0; i <= rings; i++)
            {
                float v = i / (float)rings * Mathf.PI;
                for (int j = 0; j <= segs; j++)
                {
                    float u = j / (float)segs * Mathf.PI * 2f;
                    Vector3 d = new Vector3(Mathf.Sin(v) * Mathf.Cos(u), Mathf.Cos(v), Mathf.Sin(v) * Mathf.Sin(u));
                    verts.Add(centre + d * r);
                    norms.Add(d);
                }
            }
            for (int i = 0; i < rings; i++)
                for (int j = 0; j < segs; j++)
                {
                    int a = start + i * (segs + 1) + j, b = a + segs + 1;
                    tris.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
                }
        }

        /// <summary>Lit like the room when the game's own material can be borrowed, flat colour otherwise.</summary>
        private static Material Material(Material litSource)
        {
            if (_mat != null) return _mat;
            Color col = new Color(0.62f, 0.32f, 0.85f, 1f); // fusion purple
            if (litSource != null)
            {
                _mat = new Material(litSource) { name = "Coop Question Mark" };
                _mat.mainTexture = Texture2D.whiteTexture;
                foreach (string p in new[] { "_EmissionColor", "_Emission" })
                    if (_mat.HasProperty(p)) _mat.SetColor(p, col * 0.35f);
            }
            else
            {
                Shader sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
                _mat = new Material(sh) { name = "Coop Question Mark" };
            }
            _mat.color = col;
            if (_mat.HasProperty("_BaseColor")) _mat.SetColor("_BaseColor", col);
            return _mat;
        }

        /// <summary>A spinning "?" about <paramref name="height"/> tall, base at its pivot.</summary>
        public static GameObject Create(Transform parent, float height, Material litSource)
        {
            var go = new GameObject("Coop Question Mark");
            go.transform.SetParent(parent, false);
            var model = new GameObject("Model");
            model.transform.SetParent(go.transform, false);
            model.transform.localScale = Vector3.one * height;
            model.AddComponent<MeshFilter>().sharedMesh = Mesh;
            var mr = model.AddComponent<MeshRenderer>();
            mr.sharedMaterial = Material(litSource);
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.AddComponent<Spin>();
            return go;
        }

        /// <summary>Turns slowly, so the "?" reads the right way round part of the time from anywhere.</summary>
        private class Spin : MonoBehaviour
        {
            private void Update() => transform.Rotate(0f, 60f * Time.deltaTime, 0f, Space.World);
        }
    }
}
