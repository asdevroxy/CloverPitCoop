using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using CloverPitCoop.Net;
using Panik;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// Shows the partner in our room: a simple avatar where their camera is, their real slot-machine screen
    /// (streamed as small JPEG frames) and their equipped charms on their shelf.
    /// </summary>
    internal class PartnerView : MonoBehaviour
    {
        public static PartnerView Instance { get; private set; }
        private CoopSession S => CoopSession.Instance;

        private void Awake()
        {
            Instance = this;
            // Avatar settings (style, skull size/turn, limb lengths) apply live: rebuild it when the config changes.
            Plugin.Cfg.Changed += () => { if (_avatar != null) Destroy(_avatar); _avatar = null; _label = null; _bodyParts.Clear(); };
        }

        public void OnLinked()
        {
            _lastCharmsHash = 0; // resend
            _lastCardKey = null;
        }

        private void Update()
        {
            // Charms placed before the room was (re)built sit at stale spots: place them again.
            if (_items != null && RoomLayout.PartnerHalf != null && _charmsBuiltFor != RoomLayout.BuildId && Time.unscaledTime - _lastCharmsBuild >= 0.25f)
                try { _lastCharmsBuild = Time.unscaledTime; BuildCharms(); } catch (Exception e) { LogOnce("charms rebuild", e); }
            try { HideSeamCharms(); } catch (Exception e) { LogOnce("seam charms", e); }
            try { RoomLayout.UpdatePartnerSurgery(); } catch (Exception e) { LogOnce("partner surgery", e); }
            if (S == null || !S.IsLinked)
            {
                if (_avatar != null) _avatar.SetActive(false);
                try { UpdateOffline(); } catch (Exception e) { LogOnce("offline charms", e); }
                return;
            }
            try { SendCardIfChanged(); } catch (Exception e) { LogOnce("card", e); }
            try { UpdateAvatar(); } catch (Exception e) { LogOnce("avatar", e); }
            try { StreamScreen(); } catch (Exception e) { LogOnce("screen", e); }
            try { SendCharmsIfChanged(); } catch (Exception e) { LogOnce("charms", e); }
            try { if (_charmsHolder == null && _items != null && CoopSession.LocalInRun && Time.frameCount % 30 == 0) BuildCharms(); } catch (Exception e) { LogOnce("charms rebuild", e); }
        }

        private readonly HashSet<string> _logged = new HashSet<string>();
        private void LogOnce(string what, Exception e)
        {
            if (_logged.Add(what)) Plugin.Log.LogError($"PartnerView {what}: {e}");
        }

        // ------------------------------------------------------------------ avatar
        //
        // A blocky, low-poly figure hunched toward their machine, drawn with the game's own lit material (so the
        // room's lighting, fog and pixelation apply) and a small grimy pixel texture. Eyes glow faintly; the name
        // floats above in the game's in-world font.

        private GameObject _avatar;
        private TMPro.TextMeshPro _label;
        private Transform _head;
        private Material _bodyMat, _eyeMat, _skinMat;
        private Color _bodyColorApplied, _skinApplied;

        private void UpdateAvatar()
        {
            bool show = Plugin.Cfg.avatar.show && CoopSession.LocalInRun && S.Partner.InRun && Time.unscaledTime - S.Partner.LastStatusTime < 5f;
            if (_avatar == null)
            {
                if (!show) return;
                BuildAvatar();
            }
            _avatar.SetActive(show);
            if (!show) return;

            // The partner's half is our half mirrored across the seam.
            Vector3 p = RoomLayout.Reflect(S.Partner.CamPos);
            Quaternion q = S.Partner.CamRot;
            Quaternion mirrored = new Quaternion(q.x, -q.y, -q.z, q.w);
            float yaw = mirrored.eulerAngles.y;
            var av = Plugin.Cfg.avatar;
            if (_bodyColorApplied != av.color || _skinApplied != av.skinColor) { TintBody(av.color); _bodyColorApplied = av.color; _skinApplied = av.skinColor; }
            if (_eyeMat.color != av.eyeColor) _eyeMat.color = av.eyeColor;
            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * av.smoothing);
            _avatar.transform.position = Vector3.Lerp(_avatar.transform.position, p, k);
            _avatar.transform.rotation = Quaternion.Slerp(_avatar.transform.rotation, Quaternion.Euler(0f, yaw, 0f), k);
            float pitch = Mathf.DeltaAngle(0f, mirrored.eulerAngles.x);
            _head.localRotation = Quaternion.Slerp(_head.localRotation, Quaternion.Euler(Mathf.Clamp(pitch, -60f, 70f), 0f, 0f), k);

            if (_label != null)
            {
                _label.gameObject.SetActive(av.showName);
                if (_label.text != S.Partner.Name) _label.text = S.Partner.Name;
                _label.color = av.nameColor;
                _label.transform.localScale = Vector3.one * (av.nameSize / 0.05f);
                Camera cam = CameraGame.firstInstance != null ? CameraGame.firstInstance.myCamera : Camera.main;
                if (cam != null) _label.transform.rotation = Quaternion.LookRotation(_label.transform.position - cam.transform.position);
            }
        }

        private readonly List<Renderer> _bodyParts = new List<Renderer>();

        private void TintBody(Color c)
        {
            if (_bodyMat == null) return;
            if (_bodyMat.HasProperty("_Color")) _bodyMat.SetColor("_Color", c);
            if (_bodyMat.HasProperty("_BaseColor")) _bodyMat.SetColor("_BaseColor", c);
            Color skin = Plugin.Cfg.avatar.skinColor;
            if (_skinMat != null && _skinMat.HasProperty("_Color")) _skinMat.SetColor("_Color", skin);
            if (_skinMat != null && _skinMat.HasProperty("_BaseColor")) _skinMat.SetColor("_BaseColor", skin);
        }

        /// <summary>The game's own lit material (from the slot machine), so the avatar is shaded like the room.</summary>
        private static Material GameLitMaterial()
        {
            Material src = null;
            try
            {
                if (SlotMachineScript.instance != null && SlotMachineScript.instance.meshRendererSlotMachine != null)
                    src = SlotMachineScript.instance.meshRendererSlotMachine.sharedMaterial;
            }
            catch { }
            Material m;
            if (src != null) m = new Material(src) { name = "Coop Avatar" };
            else
            {
                Shader sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Texture");
                m = new Material(sh) { name = "Coop Avatar" };
            }
            foreach (string prop in new[] { "_EmissionColor", "_Emission" })
                if (m.HasProperty(prop)) m.SetColor(prop, Color.black);
            m.mainTexture = GrimeTexture();
            return m;
        }

        /// <summary>32x32 point-filtered grime: like the game's own low-res, noisy textures.</summary>
        private static Texture2D GrimeTexture()
        {
            var tex = new Texture2D(32, 32, TextureFormat.RGB24, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, name = "Coop Avatar Grime" };
            var rng = new System.Random(1234);
            var px = new Color[32 * 32];
            for (int y = 0; y < 32; y++)
                for (int x = 0; x < 32; x++)
                {
                    float n = 0.62f + (float)rng.NextDouble() * 0.38f;
                    if (rng.NextDouble() < 0.06) n *= 0.45f;                 // dark specks
                    if (y < 4 || (x % 11 == 0 && rng.NextDouble() < 0.5)) n *= 0.75f; // seams / dirt streaks
                    px[y * 32 + x] = new Color(n, n * 0.97f, n * 0.9f);
                }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private void BuildAvatar()
        {
            if (string.Equals(Plugin.Cfg.avatar.style, "capsule", StringComparison.OrdinalIgnoreCase)) { BuildCapsule(); return; }
            _avatar = new GameObject("Coop Partner Avatar");
            _bodyMat = GameLitMaterial();
            _skinMat = new Material(_bodyMat) { name = "Coop Avatar Skin" };
            TintBody(Plugin.Cfg.avatar.color);
            _bodyColorApplied = Plugin.Cfg.avatar.color;
            Shader unlit = Shader.Find("Unlit/Color");
            _eyeMat = unlit != null ? new Material(unlit) : new Material(_bodyMat);
            _eyeMat.color = Plugin.Cfg.avatar.eyeColor;

            Transform root = _avatar.transform;
            bool skeleton = false;
            if (string.Equals(Plugin.Cfg.avatar.style, "skeleton", StringComparison.OrdinalIgnoreCase))
            {
                try { skeleton = TryBuildSkeleton(root); }
                catch (Exception e) { Plugin.Log.LogWarning("Skeleton avatar failed, using blocks: " + e.Message); }
                if (!skeleton) { Destroy(_avatar); _avatar = new GameObject("Coop Partner Avatar"); root = _avatar.transform; _bodyParts.Clear(); }
            }
            if (skeleton) { BuildLabel(root); return; }
            if (string.Equals(Plugin.Cfg.avatar.style, "suit", StringComparison.OrdinalIgnoreCase)) { BuildSuit(root); BuildLabel(root); return; }
            // The avatar's origin is the partner's camera (their eyes). Everything hangs below/behind it.
            var body = new GameObject("Body").transform;
            body.SetParent(root, false);
            body.localPosition = new Vector3(0f, -0.55f, -0.45f);
            body.localRotation = Quaternion.Euler(14f, 0f, 0f); // hunched toward the machine

            Block(body, new Vector3(0f, -0.65f, 0f), new Vector3(0.95f, 1.15f, 0.55f), Quaternion.identity);        // torso
            Block(body, new Vector3(0f, -0.02f, 0.02f), new Vector3(1.05f, 0.22f, 0.6f), Quaternion.identity);      // shoulders
            Block(body, new Vector3(0f, 0.15f, 0.05f), new Vector3(0.26f, 0.2f, 0.26f), Quaternion.identity);       // neck
            // Arms reaching forward to the desk, elbows bent.
            foreach (float side in new[] { -1f, 1f })
            {
                // shoulder (0.6, -0.1, 0.05) -> elbow (0.6, -0.65, 0.4) -> wrist (0.54, -0.72, 0.98)
                Block(body, new Vector3(0.6f * side, -0.375f, 0.225f), new Vector3(0.24f, 0.68f, 0.24f), Quaternion.Euler(-32f, 0f, 0f));   // upper arm
                Block(body, new Vector3(0.57f * side, -0.685f, 0.69f), new Vector3(0.21f, 0.21f, 0.64f), Quaternion.Euler(7f, 0f, 0f));      // forearm
                Block(body, new Vector3(0.54f * side, -0.73f, 1.06f), new Vector3(0.19f, 0.12f, 0.2f), Quaternion.identity, _skinMat);       // hand
            }
            // Legs under the desk.
            foreach (float side in new[] { -1f, 1f })
            {
                Block(body, new Vector3(0.24f * side, -1.35f, 0.45f), new Vector3(0.32f, 0.3f, 0.95f), Quaternion.identity); // thigh
                Block(body, new Vector3(0.24f * side, -1.95f, 0.85f), new Vector3(0.28f, 1.1f, 0.28f), Quaternion.identity); // shin
            }

            // Head: a slightly long block, turned by the partner's look pitch.
            _head = new GameObject("Head").transform;
            _head.SetParent(root, false);
            _head.localPosition = new Vector3(0f, -0.1f, -0.3f);
            Block(_head, new Vector3(0f, 0.05f, 0f), new Vector3(0.52f, 0.62f, 0.56f), Quaternion.identity, _skinMat);
            Block(_head, new Vector3(0f, -0.2f, 0.18f), new Vector3(0.4f, 0.16f, 0.28f), Quaternion.identity, _skinMat); // jaw
            Block(_head, new Vector3(0f, 0.38f, -0.02f), new Vector3(0.56f, 0.1f, 0.6f), Quaternion.identity);           // shaved-scalp shadow / cap
            foreach (float side in new[] { -1f, 1f })
                Block(_head, new Vector3(0.12f * side, 0.1f, 0.285f), new Vector3(0.1f, 0.06f, 0.02f), Quaternion.identity, _eyeMat);

            BuildLabel(root);
        }

        private void BuildLabel(Transform root)
        {
            // Name tag in the game's in-world font.
            var labelGo = new GameObject("Name");
            labelGo.transform.SetParent(root, false);
            labelGo.transform.localPosition = new Vector3(0f, 0.55f, -0.3f);
            _label = labelGo.AddComponent<TMPro.TextMeshPro>();
            TMPro.TextMeshPro world = null;
            foreach (var t in UnityEngine.Object.FindObjectsByType<TMPro.TextMeshPro>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t != null && t != _label && t.font != null) { world = t; break; }
            if (world != null) { _label.font = world.font; _label.fontSharedMaterial = world.fontSharedMaterial; }
            _label.alignment = TMPro.TextAlignmentOptions.Bottom;
            _label.fontSize = 3f;
            _label.enableWordWrapping = false;
            _label.rectTransform.sizeDelta = new Vector2(6f, 1f);
            _label.text = S.Partner.Name;
        }

        // ------------------------------------------------------------------ skeleton avatar
        //
        // Made from the game's own skeleton limb charms (skull, two arms, two legs). Their models are copied,
        // stripped of scripts, measured, and each one is turned so its long axis runs from joint to hand/foot.
        // The game has no ribcage piece, so a spine, ribs, collarbone and pelvis are built from blocks wearing
        // the skull's own bone material.

        private bool TryBuildSkeleton(Transform root)
        {
            var av = Plugin.Cfg.avatar;
            GameObject Model(PowerupScript.Identifier id)
            {
                PowerupScript p = PowerupScript.GetPowerup_Quick(id);
                if (p == null || p.meshHolder == null) return null;
                return p.meshHolder;
            }
            GameObject skull = Model(PowerupScript.Identifier.Skeleton_Head);
            GameObject arm1 = Model(PowerupScript.Identifier.Skeleton_Arm1), arm2 = Model(PowerupScript.Identifier.Skeleton_Arm2);
            GameObject leg1 = Model(PowerupScript.Identifier.Skeleton_Leg1), leg2 = Model(PowerupScript.Identifier.Skeleton_Leg2);
            if (skull == null || arm1 == null || arm2 == null || leg1 == null || leg2 == null) return false;

            var holder = new GameObject("Skeleton");
            holder.SetActive(false); // nothing copied may run while we strip it
            holder.transform.SetParent(root, false);

            // Spine/ribs: the game's lit material with the grime texture, tinted old-bone white.
            Material bone = new Material(_bodyMat) { name = "Coop Avatar Bone" };
            Color boneColor = Plugin.Cfg.avatar.boneColor;
            if (bone.HasProperty("_Color")) bone.SetColor("_Color", boneColor);
            if (bone.HasProperty("_BaseColor")) bone.SetColor("_BaseColor", boneColor);

            var body = new GameObject("Body").transform;
            body.SetParent(holder.transform, false);
            body.localPosition = new Vector3(0f, -0.55f, -0.45f);
            body.localRotation = Quaternion.Euler(14f, 0f, 0f);

            // Spine, ribs, collarbone, pelvis.
            for (int i = 0; i < 8; i++) Block(body, new Vector3(0f, 0.39f - 0.22f * i, -0.18f), new Vector3(0.13f, 0.15f, 0.13f), Quaternion.identity, bone); // neck + spine
            Block(body, new Vector3(0f, -0.08f, 0f), new Vector3(1.0f, 0.07f, 0.09f), Quaternion.identity, bone);                  // collarbone
            for (int i = 0; i < 4; i++)
            {
                float w = 0.72f - 0.06f * Mathf.Abs(i - 1.2f);
                Block(body, new Vector3(0f, -0.3f - 0.17f * i, 0.02f), new Vector3(w, 0.05f, 0.05f), Quaternion.identity, bone);      // rib front
                foreach (float side in new[] { -1f, 1f })
                    Block(body, new Vector3(side * w * 0.5f, -0.3f - 0.17f * i, -0.09f), new Vector3(0.05f, 0.05f, 0.25f), Quaternion.identity, bone); // rib side
            }
            Block(body, new Vector3(0f, -1.3f, -0.08f), new Vector3(0.58f, 0.2f, 0.3f), Quaternion.identity, bone);                   // pelvis

            // Limbs: joint -> hand/foot (body frame). Arms reach to the desk, legs go forward and down under it.
            Limb(arm1, body, new Vector3(-0.5f, -0.12f, 0.02f), new Vector3(-0.48f, -0.72f, 1.02f), av.armLength);
            Limb(arm2, body, new Vector3(0.5f, -0.12f, 0.02f), new Vector3(0.48f, -0.72f, 1.02f), av.armLength);
            Limb(leg1, body, new Vector3(-0.2f, -1.36f, 0.0f), new Vector3(-0.24f, -2.55f, 0.95f), av.legLength);
            Limb(leg2, body, new Vector3(0.2f, -1.36f, 0.0f), new Vector3(0.24f, -2.55f, 0.95f), av.legLength);

            // Skull on the head pivot (turns with the partner's look).
            _head = new GameObject("Head").transform;
            _head.SetParent(holder.transform, false);
            _head.localPosition = new Vector3(0f, -0.1f, -0.3f);
            var skullPivot = new GameObject("Skull").transform;
            skullPivot.SetParent(_head, false);
            skullPivot.localRotation = Quaternion.Euler(0f, av.skullYaw, 0f);
            Transform sk = Instantiate(skull, skullPivot, false).transform;
            sk.gameObject.SetActive(true);
            sk.localPosition = Vector3.zero; sk.localRotation = Quaternion.identity; sk.localScale = Vector3.one;
            Bounds b = LocalBounds(skullPivot, sk);
            float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
            if (size < 1e-4f) { Destroy(holder); return false; }
            float k = av.skullSize / size;
            sk.localScale = Vector3.one * k;
            sk.localPosition = -b.center * k;
            // Faint glow in the eye sockets.
            foreach (float side in new[] { -1f, 1f })
                Block(_head, new Vector3(0.1f * side, 0.04f, av.skullSize * 0.36f), new Vector3(0.06f, 0.05f, 0.02f), Quaternion.identity, _eyeMat);

            VisualCopy.MakeInert(holder, screens: false, solids: false);
            foreach (var c in holder.GetComponentsInChildren<Collider>(true)) Destroy(c);
            foreach (var r in holder.GetComponentsInChildren<Renderer>(true)) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            holder.SetActive(true);
            Plugin.Log.LogInfo("PartnerView: partner avatar built from the game's skeleton pieces.");
            return true;
        }

        /// <summary>Places a copy of a limb model so its long axis runs from <paramref name="joint"/> to <paramref name="end"/>.</summary>
        private void Limb(GameObject model, Transform parent, Vector3 joint, Vector3 end, float lengthScale)
        {
            var pivot = new GameObject(model.name + " (partner)").transform;
            pivot.SetParent(parent, false);
            pivot.localPosition = joint;
            Transform m = Instantiate(model, pivot, false).transform;
            m.gameObject.SetActive(true);
            m.localPosition = Vector3.zero; m.localRotation = Quaternion.identity; m.localScale = Vector3.one;

            Bounds b = LocalBounds(pivot, m);
            Vector3 axis = b.size.x >= b.size.y && b.size.x >= b.size.z ? Vector3.right : b.size.y >= b.size.z ? Vector3.up : Vector3.forward;
            float len = Vector3.Dot(b.size, axis);
            if (len < 1e-4f) return;
            // Which end is the hand/foot? The end where most of the vertices are (fingers and toes are detailed).
            float bias = VertexBias(pivot, m, b.center, axis);
            Vector3 distal = bias >= 0f ? axis : -axis;

            Vector3 dir = end - joint;
            float k = dir.magnitude * lengthScale / len;
            Quaternion turn = Quaternion.FromToRotation(distal, dir.normalized);
            m.localRotation = turn;
            m.localScale = Vector3.one * k;
            // Put the joint end of the model on the joint.
            Vector3 jointEndLocal = b.center - distal * (len * 0.5f);
            m.localPosition = -(turn * (jointEndLocal * k));
        }

        /// <summary>Bounds of all meshes under <paramref name="model"/>, in <paramref name="space"/>'s local coordinates.</summary>
        private static Bounds LocalBounds(Transform space, Transform model)
        {
            bool any = false;
            var b = new Bounds();
            foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = space.InverseTransformPoint(mf.transform.TransformPoint(c));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            return b;
        }

        private static float VertexBias(Transform space, Transform model, Vector3 center, Vector3 axis)
        {
            float sum = 0f; int n = 0;
            foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = mf.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                foreach (var v in mesh.vertices)
                {
                    sum += Vector3.Dot(space.InverseTransformPoint(mf.transform.TransformPoint(v)) - center, axis);
                    n++;
                }
            }
            return n == 0 ? 1f : sum / n;
        }

        /// <summary>The original avatar: flat-coloured capsule body, sphere head that tilts with the look, two dark eyes.</summary>
        private void BuildCapsule()
        {
            _avatar = new GameObject("Coop Partner Avatar");
            var av = Plugin.Cfg.avatar;
            Shader unlit = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            _bodyMat = new Material(unlit) { name = "Coop Avatar", color = av.color };
            _skinMat = new Material(_bodyMat) { name = "Coop Avatar Skin", color = av.color };
            _eyeMat = new Material(unlit) { name = "Coop Avatar Eyes", color = av.eyeColor };
            _bodyColorApplied = av.color;
            _skinApplied = av.skinColor;
            Transform root = _avatar.transform;
            Prim(PrimitiveType.Capsule, root, new Vector3(0f, -1.7f, -0.35f), new Vector3(0.9f, 1.1f, 0.9f), _bodyMat);
            _head = Prim(PrimitiveType.Sphere, root, new Vector3(0f, -0.1f, -0.35f), Vector3.one * 0.6f, _bodyMat);
            Prim(PrimitiveType.Cube, _head, new Vector3(-0.22f, 0.1f, 0.42f), new Vector3(0.2f, 0.12f, 0.1f), _eyeMat);
            Prim(PrimitiveType.Cube, _head, new Vector3(0.22f, 0.1f, 0.42f), new Vector3(0.2f, 0.12f, 0.1f), _eyeMat);
            BuildLabel(root);
        }

        private Transform Prim(PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _bodyParts.Add(r);
            return go.transform;
        }

        /// <summary>A chunky work suit: round-ish helmet with a visor, harness straps and two air tanks with hazard bands.</summary>
        private void BuildSuit(Transform root)
        {
            var av = Plugin.Cfg.avatar;
            Material Tint(string name, Color c)
            {
                var m = new Material(_bodyMat) { name = "Coop Avatar " + name };
                if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                return m;
            }
            var mats = new Dictionary<string, Material>
            {
                { "suit", _bodyMat }, { "eye", _eyeMat },
                { "strap", Tint("Strap", av.strapColor) }, { "metal", Tint("Metal", av.metalColor) },
                { "dark", Tint("Dark", av.darkColor) }, { "visor", Tint("Visor", av.visorColor) },
            };
            Material hazard = Tint("Hazard", Color.white);
            hazard.mainTexture = HazardTexture();
            mats["hazard"] = hazard;

            var body = new GameObject("Body").transform;
            body.SetParent(root, false);
            body.localPosition = new Vector3(0f, -0.55f, -0.45f);
            body.localRotation = Quaternion.Euler(14f, 0f, 0f); // hunched toward the machine
            _head = new GameObject("Head").transform;
            _head.SetParent(root, false);
            _head.localPosition = new Vector3(0f, -0.1f, -0.3f);

            // (parent, cylinder?, position, size, rotation, material). Kept in step with the preview renderer.
            var parts = new (string, bool, Vector3, Vector3, Vector3, string)[]
            {
                ("body", false, new Vector3(0f, -0.62f, 0f), new Vector3(1f, 1.1f, 0.64f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0f, -0.62f, 0f), new Vector3(0.9f, 1f, 0.7f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0f, -0.02f, 0f), new Vector3(0.74f, 0.14f, 0.58f), new Vector3(0f, 0f, 0f), "metal"),
                ("body", false, new Vector3(-0.55f, -0.12f, 0f), new Vector3(0.36f, 0.32f, 0.56f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0.55f, -0.12f, 0f), new Vector3(0.36f, 0.32f, 0.56f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0f, -0.32f, 0f), new Vector3(1.04f, 0.08f, 0.74f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(0f, -1.12f, 0f), new Vector3(1.04f, 0.12f, 0.74f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(0f, -0.32f, 0.37f), new Vector3(0.18f, 0.13f, 0.04f), new Vector3(0f, 0f, 0f), "metal"),
                ("body", false, new Vector3(0f, -1.12f, 0.37f), new Vector3(0.2f, 0.15f, 0.04f), new Vector3(0f, 0f, 0f), "metal"),
                ("body", false, new Vector3(-0.26f, -0.62f, 0.355f), new Vector3(0.08f, 1f, 0.02f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(-0.26f, -0.55f, -0.355f), new Vector3(0.08f, 0.95f, 0.02f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(0.26f, -0.62f, 0.355f), new Vector3(0.08f, 1f, 0.02f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(0.26f, -0.55f, -0.355f), new Vector3(0.08f, 0.95f, 0.02f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", true, new Vector3(-0.21f, -0.55f, -0.56f), new Vector3(0.32f, 0.44f, 0.32f), new Vector3(0f, 0f, 0f), "metal"),
                ("body", true, new Vector3(-0.21f, -0.05f, -0.56f), new Vector3(0.16f, 0.07f, 0.16f), new Vector3(0f, 0f, 0f), "dark"),
                ("body", true, new Vector3(-0.21f, -0.68f, -0.56f), new Vector3(0.34f, 0.08f, 0.34f), new Vector3(0f, 0f, 0f), "hazard"),
                ("body", true, new Vector3(0.21f, -0.55f, -0.56f), new Vector3(0.32f, 0.44f, 0.32f), new Vector3(0f, 0f, 0f), "metal"),
                ("body", true, new Vector3(0.21f, -0.05f, -0.56f), new Vector3(0.16f, 0.07f, 0.16f), new Vector3(0f, 0f, 0f), "dark"),
                ("body", true, new Vector3(0.21f, -0.68f, -0.56f), new Vector3(0.34f, 0.08f, 0.34f), new Vector3(0f, 0f, 0f), "hazard"),
                ("body", false, new Vector3(0f, 0.06f, -0.5f), new Vector3(0.36f, 0.06f, 0.06f), new Vector3(0f, 0f, 0f), "dark"),
                ("body", false, new Vector3(-0.6f, -0.4f, 0.21f), new Vector3(0.3f, 0.72f, 0.3f), new Vector3(-32f, 0f, 0f), "suit"),
                ("body", false, new Vector3(-0.58f, -0.69f, 0.66f), new Vector3(0.27f, 0.27f, 0.66f), new Vector3(7f, 0f, 0f), "suit"),
                ("body", false, new Vector3(-0.57f, -0.71f, 0.86f), new Vector3(0.31f, 0.31f, 0.1f), new Vector3(7f, 0f, 0f), "hazard"),
                ("body", false, new Vector3(-0.55f, -0.74f, 1.06f), new Vector3(0.25f, 0.18f, 0.26f), new Vector3(0f, 0f, 0f), "dark"),
                ("body", false, new Vector3(0.6f, -0.4f, 0.21f), new Vector3(0.3f, 0.72f, 0.3f), new Vector3(-32f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0.58f, -0.69f, 0.66f), new Vector3(0.27f, 0.27f, 0.66f), new Vector3(7f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0.57f, -0.71f, 0.86f), new Vector3(0.31f, 0.31f, 0.1f), new Vector3(7f, 0f, 0f), "hazard"),
                ("body", false, new Vector3(0.55f, -0.74f, 1.06f), new Vector3(0.25f, 0.18f, 0.26f), new Vector3(0f, 0f, 0f), "dark"),
                ("body", false, new Vector3(-0.25f, -1.36f, 0.42f), new Vector3(0.38f, 0.36f, 0.98f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(-0.25f, -1.98f, 0.86f), new Vector3(0.34f, 1.1f, 0.34f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(-0.25f, -1.78f, 0.86f), new Vector3(0.37f, 0.1f, 0.37f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(-0.25f, -2.5f, 0.95f), new Vector3(0.38f, 0.22f, 0.52f), new Vector3(0f, 0f, 0f), "dark"),
                ("body", false, new Vector3(0.25f, -1.36f, 0.42f), new Vector3(0.38f, 0.36f, 0.98f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0.25f, -1.98f, 0.86f), new Vector3(0.34f, 1.1f, 0.34f), new Vector3(0f, 0f, 0f), "suit"),
                ("body", false, new Vector3(0.25f, -1.78f, 0.86f), new Vector3(0.37f, 0.1f, 0.37f), new Vector3(0f, 0f, 0f), "strap"),
                ("body", false, new Vector3(0.25f, -2.5f, 0.95f), new Vector3(0.38f, 0.22f, 0.52f), new Vector3(0f, 0f, 0f), "dark"),
                ("head", false, new Vector3(0f, 0.05f, 0f), new Vector3(0.66f, 0.6f, 0.66f), new Vector3(0f, 0f, 0f), "suit"),
                ("head", false, new Vector3(0f, 0.05f, 0f), new Vector3(0.74f, 0.46f, 0.54f), new Vector3(0f, 0f, 0f), "suit"),
                ("head", false, new Vector3(0f, 0.05f, 0f), new Vector3(0.54f, 0.46f, 0.74f), new Vector3(0f, 0f, 0f), "suit"),
                ("head", false, new Vector3(0f, 0.37f, 0f), new Vector3(0.5f, 0.08f, 0.5f), new Vector3(0f, 0f, 0f), "suit"),
                ("head", false, new Vector3(0f, -0.15f, 0f), new Vector3(0.76f, 0.07f, 0.76f), new Vector3(0f, 0f, 0f), "strap"),
                ("head", false, new Vector3(0f, 0.07f, 0.36f), new Vector3(0.48f, 0.34f, 0.06f), new Vector3(0f, 0f, 0f), "metal"),
                ("head", false, new Vector3(0f, 0.07f, 0.385f), new Vector3(0.38f, 0.24f, 0.03f), new Vector3(0f, 0f, 0f), "visor"),
                ("head", false, new Vector3(-0.09f, 0.08f, 0.401f), new Vector3(0.07f, 0.04f, 0.01f), new Vector3(0f, 0f, 0f), "eye"),
                ("head", false, new Vector3(-0.38f, 0.05f, 0f), new Vector3(0.06f, 0.16f, 0.16f), new Vector3(0f, 0f, 0f), "metal"),
                ("head", false, new Vector3(0.09f, 0.08f, 0.401f), new Vector3(0.07f, 0.04f, 0.01f), new Vector3(0f, 0f, 0f), "eye"),
                ("head", false, new Vector3(0.38f, 0.05f, 0f), new Vector3(0.06f, 0.16f, 0.16f), new Vector3(0f, 0f, 0f), "metal"),
            };
            foreach (var (par, cyl, pos, size, euler, mat) in parts)
                Block(par == "head" ? _head : body, pos, size, Quaternion.Euler(euler), mats[mat], cyl);
        }

        /// <summary>16x16 yellow/black diagonal stripes, point-filtered and a little dirty.</summary>
        private static Texture2D HazardTexture()
        {
            var tex = new Texture2D(16, 16, TextureFormat.RGB24, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, name = "Coop Avatar Hazard" };
            var rng = new System.Random(77);
            var px = new Color[16 * 16];
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    float n = 0.75f + (float)rng.NextDouble() * 0.25f;
                    bool yellow = ((x + y) / 4) % 2 == 0;
                    px[y * 16 + x] = yellow ? new Color(0.95f * n, 0.72f * n, 0.08f * n) : new Color(0.07f * n, 0.06f * n, 0.05f * n);
                }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        private Transform Block(Transform parent, Vector3 pos, Vector3 scale, Quaternion rot, Material mat = null, bool cylinder = false)
        {
            GameObject go = GameObject.CreatePrimitive(cylinder ? PrimitiveType.Cylinder : PrimitiveType.Cube);
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat ?? _bodyMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _bodyParts.Add(r);
            return go.transform;
        }

        // ------------------------------------------------------------------ screen streaming

        private static MethodInfo _encodeJpg, _loadImage;
        private static bool _imageApiLooked;

        private static void FindImageApi()
        {
            if (_imageApiLooked) return;
            _imageApiLooked = true;
            Type t = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
            if (t == null) { Plugin.Log.LogWarning("PartnerView: ImageConversion not found; partner screen won't stream."); return; }
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                var ps = m.GetParameters();
                if (m.Name == "EncodeToJPG" && ps.Length == 2 && ps[0].ParameterType == typeof(Texture2D) && ps[1].ParameterType == typeof(int)) _encodeJpg = m;
                if (m.Name == "LoadImage" && ps.Length == 2 && ps[0].ParameterType == typeof(Texture2D) && ps[1].ParameterType == typeof(byte[])) _loadImage = m;
            }
        }

        private float _nextFrame;
        private int _screenIndex;
        private Texture2D _readback;

        private void StreamScreen()
        {
            float fps = Plugin.Cfg.sync.screenFramesPerSecond;
            if (fps <= 0f || !CoopSession.LocalInRun || !S.Partner.InRun || Time.unscaledTime < _nextFrame) return;
            if (VisualCopy.PartnerScreens.Count == 0) return;
            FindImageApi();
            if (_encodeJpg == null) return;

            var keys = new List<Texture>(VisualCopy.PartnerScreens.Keys);
            _screenIndex = (_screenIndex + 1) % keys.Count;
            var rt = keys[_screenIndex] as RenderTexture;
            _nextFrame = Time.unscaledTime + 1f / fps / keys.Count;
            if (rt == null || !rt.IsCreated()) return;

            int max = Plugin.Cfg.sync.screenMaxSize;
            int w = Mathf.Min(rt.width, max), h = Mathf.Min(rt.height, max);
            if (_readback == null || _readback.width != w || _readback.height != h)
                _readback = new Texture2D(w, h, TextureFormat.RGB24, false);
            RenderTexture tmp = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(rt, tmp);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = tmp;
            _readback.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            _readback.Apply(false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(tmp);

            var jpg = (byte[])_encodeJpg.Invoke(null, new object[] { _readback, Plugin.Cfg.sync.screenJpegQuality });
            if (_loggedSend.Add(rt.name)) Plugin.Log.LogInfo($"PartnerView: streaming screen '{rt.name}' {w}x{h}, {jpg.Length} bytes per frame.");
            var (ms, wr) = Msg.Begin(MsgType.ScreenFrame);
            wr.Write(rt.name);
            wr.Write(jpg.Length);
            wr.Write(jpg);
            S.Send(ms, bulk: true);
        }

        private readonly HashSet<string> _loggedSend = new HashSet<string>(), _loggedRecv = new HashSet<string>();
        private readonly Dictionary<string, Texture2D> _incoming = new Dictionary<string, Texture2D>();

        public void ReceiveScreen(BinaryReader r)
        {
            string name = r.ReadString();
            int len = r.ReadInt32();
            if (len <= 0 || len > MaxFrameBytes) return;
            byte[] jpg = r.ReadBytes(len);
            if (VisualCopy.LiveScreenRigs.Count > 0) return; // we draw the partner's screen ourselves
            // Only small, real JPEGs: LoadImage also takes PNGs, and either format can claim a huge size and eat all memory.
            if (!JpegSizeOk(jpg, 2048)) return;
            FindImageApi();
            if (_loadImage == null) return;
            RenderTexture target = null;
            foreach (var kv in VisualCopy.PartnerScreens)
                if (kv.Key != null && kv.Key.name == name) { target = kv.Value; break; }
            if (_loggedRecv.Add(name))
                Plugin.Log.LogInfo($"PartnerView: first screen frame '{name}' ({jpg.Length} bytes), partner screen texture {(target != null ? "found" : "NOT found among " + string.Join(", ", System.Linq.Enumerable.Select(VisualCopy.PartnerScreens.Keys, k => k != null ? k.name : "null")))}.");
            if (target == null) return;
            if (!_incoming.TryGetValue(name, out var tex) || tex == null)
                _incoming[name] = tex = new Texture2D(2, 2, TextureFormat.RGB24, false);
            _loadImage.Invoke(null, new object[] { tex, jpg });
            Graphics.Blit(tex, target);
        }

        private const int MaxFrameBytes = 1024 * 1024;

        /// <summary>Checks the JPEG header (SOI marker, then the frame header's size) without decoding.</summary>
        private static bool JpegSizeOk(byte[] d, int maxSide)
        {
            if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return false;
            int i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) return false;
                byte marker = d[i + 1];
                if (marker == 0xFF) { i++; continue; }
                int segLen = (d[i + 2] << 8) | d[i + 3];
                if (segLen < 2) return false;
                bool sof = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                if (sof)
                {
                    int h = (d[i + 5] << 8) | d[i + 6], w = (d[i + 7] << 8) | d[i + 8];
                    return w > 0 && h > 0 && w <= maxSide && h <= maxSide;
                }
                i += 2 + segLen;
            }
            return false;
        }

        // ------------------------------------------------------------------ charms on the partner's shelf

        private float _nextCharmCheck;
        private int _lastCharmsHash;
        private float _nextCharmResend;

        private void SendCharmsIfChanged()
        {
            if (!CoopSession.LocalInRun || Time.unscaledTime < _nextCharmCheck) return;
            _nextCharmCheck = Time.unscaledTime + Plugin.Cfg.sync.charmCheckSeconds;

            // Everything charm-shaped the partner should see on our side: equipped charms, skeleton, shop, drawers.
            var list = new List<PowerupScript>();
            void Add(PowerupScript p) { if (p != null && p.gameObject.activeInHierarchy && !list.Contains(p)) list.Add(p); }
            foreach (var p in PowerupScript.list_EquippedNormal) Add(p);
            foreach (var p in PowerupScript.list_EquippedSkeleton) Add(p);
            foreach (var p in StoreCapsuleScript.storePowerups) Add(p);
            foreach (var p in PowerupScript.array_InDrawer) Add(p);

            int hash = 17;
            foreach (var p in list)
            {
                Vector3 pos = Visual(p).position;
                hash = hash * 31 + (int)p.identifier;
                foreach (var t in Visual(p).GetComponentsInChildren<Transform>(true)) hash = hash * 3 + (t.gameObject.activeSelf ? 1 : 0);
                foreach (var rr in Visual(p).GetComponentsInChildren<Renderer>(true)) { var m = rr.sharedMaterial; hash = hash * 7 + (m != null ? m.name.GetHashCode() : 0); }
                // Shop items bob up and down all the time: their position alone isn't worth a resend (and a rebuild
                // of every charm copy on the partner's PC). Anything else about them still is.
                if (Array.IndexOf(StoreCapsuleScript.storePowerups, p) < 0)
                    hash = hash * 31 + Mathf.RoundToInt(pos.x * 4f) * 7 + Mathf.RoundToInt(pos.y * 4f) * 13 + Mathf.RoundToInt(pos.z * 4f);
            }
            // Resend now and then even if nothing changed: the partner may have just joined or reloaded the room.
            if (hash == _lastCharmsHash && Time.unscaledTime < _nextCharmResend) return;
            _lastCharmsHash = hash;
            _nextCharmResend = Time.unscaledTime + Plugin.Cfg.sync.charmResendSeconds;

            var (ms, w) = Msg.Begin(MsgType.Charms);
            w.Write(list.Count);
            foreach (var p in list)
            {
                Transform v = Visual(p);
                w.Write(p.identifier.ToString());
                // Equipped skeleton limbs lie in front of the machine and move with it; a limb in a drawer or the
                // shop goes with that drawer/shop instead.
                w.Write(PowerupScript.list_EquippedSkeleton.Contains(p));
                w.Write(v.position);
                w.Write(v.rotation);
                w.Write(v.lossyScale);
                // Modifier looks (extra effect objects, swapped materials) live inside the model.
                var ts = v.GetComponentsInChildren<Transform>(true);
                w.Write(ts.Length);
                foreach (var t in ts) { w.Write(t.gameObject.activeSelf); w.Write(NameKey(t.name)); }
                var rs = v.GetComponentsInChildren<Renderer>(true);
                w.Write(rs.Length);
                foreach (var rr in rs)
                {
                    var mats = rr.sharedMaterials;
                    w.Write(mats.Length);
                    foreach (var m in mats) w.Write(m != null ? m.name : "");
                }
                // Where it sits on our side (shelf slot, shop box, drawer...), so the partner puts it at the same spot
                // on their copy of that object instead of guessing from the world position.
                // The model hangs under its charm, which the game parents onto an organizer spot: use that spot.
                Transform spot = v.parent;
                if (spot != null && spot == p.transform) spot = spot.parent;
                var path = spot != null ? RoomLayout.RoomPath(spot) : null;
                w.Write(path != null);
                if (path != null)
                {
                    w.Write((byte)path.Count);
                    foreach (var (name, k) in path) { w.Write(name); w.Write((ushort)Mathf.Min(k, ushort.MaxValue)); }
                    w.Write(spot.InverseTransformPoint(v.position));
                    w.Write(Quaternion.Inverse(spot.rotation) * v.rotation);
                }
            }
            S.Send(ms);
        }

        private struct CharmItem
        {
            public PowerupScript.Identifier id; public Vector3 pos; public Quaternion rot; public Vector3 scale;
            public bool[] active; public string[][] mats;
            public bool onMachine; // an equipped skeleton limb, lying in front of the slot machine
            public List<(string name, int k)> path; public Vector3 localPos; public Quaternion localRot; // its spot on the partner's side
            public int[] keys; // name of each part of the model, matching active[] (only parts with the same name are switched)
            public static implicit operator CharmItem((PowerupScript.Identifier id, Vector3 pos, Quaternion rot, Vector3 scale, bool[] active, string[][] mats, bool onMachine) t)
                => new CharmItem { id = t.id, pos = t.pos, rot = t.rot, scale = t.scale, active = t.active, mats = t.mats, onMachine = t.onMachine };
        }

        private static Dictionary<string, Material> _materials;

        private static readonly HashSet<string> _missing = new HashSet<string>();

        internal static Material FindMaterial(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string clean = name.Replace(" (Instance)", "");
            if (_materials == null || (!_materials.ContainsKey(clean) && _missing.Add(clean)))
            {
                _materials = new Dictionary<string, Material>();
                foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                    if (m != null && !_materials.ContainsKey(m.name)) _materials[m.name] = m;
            }
            _materials.TryGetValue(clean, out var found);
            return found;
        }

        /// <summary>Gives our copy of a charm the partner's modifier look (effect objects + materials).</summary>
        /// <summary>A stable number for a part's name (string.GetHashCode differs between runtimes, this doesn't).</summary>
        private static int NameKey(string n)
        {
            unchecked
            {
                int h = (int)2166136261;
                foreach (char c in n.Replace("(Clone)", "").Trim()) h = (h ^ c) * 16777619;
                return h;
            }
        }

        private static readonly HashSet<string> _lookLogged = new HashSet<string>();

        private static void ApplyLook(Transform copy, CharmItem it)
        {
            var ts = copy.GetComponentsInChildren<Transform>(true);
            int skipped = 0;
            if (ts.Length == it.active.Length)
                for (int k = 1; k < ts.Length; k++)
                {
                    // Only switch a part the partner has under the same name at the same spot: their model can hold
                    // parts ours doesn't (or in another order), and switching the wrong one breaks the model's look.
                    if (it.keys != null && it.keys[k] != NameKey(ts[k].name)) { skipped++; continue; }
                    if (ts[k].gameObject.activeSelf != it.active[k]) ts[k].gameObject.SetActive(it.active[k]);
                }
            else skipped = -1;
            var rs = copy.GetComponentsInChildren<Renderer>(true);
            if ((skipped != 0 || rs.Length != it.mats.Length) && _lookLogged.Add(it.id.ToString()))
                Plugin.Log.LogInfo($"PartnerView: {it.id} model differs from the partner's ({ts.Length} vs {it.active.Length} parts, {skipped} skipped; {rs.Length} vs {it.mats.Length} renderers).");
            if (rs.Length != it.mats.Length) return;
            for (int k = 0; k < rs.Length; k++)
            {
                var cur = rs[k].sharedMaterials;
                if (cur.Length != it.mats[k].Length) continue;
                bool changed = false;
                for (int m = 0; m < cur.Length; m++)
                {
                    if (cur[m] != null && cur[m].name.Replace(" (Instance)", "") == it.mats[k][m].Replace(" (Instance)", "")) continue;
                    Material found = FindMaterial(it.mats[k][m]);
                    if (found != null) { cur[m] = found; changed = true; }
                }
                if (changed)
                {
                    if (_lookLogged.Add(it.id + "/mat" + k))
                        Plugin.Log.LogInfo($"PartnerView: {it.id} renderer {rs[k].name} takes the partner's materials: {string.Join(", ", it.mats[k])}.");
                    rs[k].sharedMaterials = cur;
                }
            }
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z)) && v.magnitude < 1000f;

        private static Transform Visual(PowerupScript p) => p.meshHolder != null ? p.meshHolder.transform : p.transform;

        private GameObject _charmsHolder;
        private readonly HashSet<string> _placeLog = new HashSet<string>();
        private int _charmsBuiltFor = -1;
        private float _lastCharmsBuild = -10f;
        private bool _loggedCharms;

        public void ReceiveCharms(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 512) return;
            var items = new List<CharmItem>();
            for (int i = 0; i < n; i++)
            {
                string name = r.ReadString();
                bool onMachine = r.ReadBoolean();
                Vector3 pos = r.ReadVector3();
                Quaternion rot = r.ReadQuaternion();
                Vector3 scale = r.ReadVector3();
                int na = r.ReadInt32();
                if (na < 0 || na > 4096) return;
                var active = new bool[na];
                var keys = new int[na];
                for (int k = 0; k < active.Length; k++) { active[k] = r.ReadBoolean(); keys[k] = r.ReadInt32(); }
                int nr = r.ReadInt32();
                if (nr < 0 || nr > 1024) return;
                var mats = new string[nr][];
                for (int k = 0; k < mats.Length; k++)
                {
                    int nm = r.ReadInt32();
                    if (nm < 0 || nm > 64) return;
                    mats[k] = new string[nm];
                    for (int m = 0; m < mats[k].Length; m++) mats[k][m] = r.ReadString();
                }
                List<(string, int)> path = null; Vector3 lpos = default; Quaternion lrot = Quaternion.identity;
                if (r.ReadBoolean())
                {
                    int np = r.ReadByte();
                    if (np < 1 || np > RoomLayout.MaxRoomPathDepth) return;
                    path = new List<(string, int)>(np);
                    for (int k = 0; k < np; k++)
                    {
                        string seg = r.ReadString();
                        int idx = r.ReadUInt16();
                        if (seg.Length > 128 || idx > 256) return;
                        path.Add((seg, idx));
                    }
                    lpos = r.ReadVector3();
                    lrot = r.ReadQuaternion();
                    if (!Finite(lpos) || float.IsNaN(lrot.w) || float.IsInfinity(lrot.w)) path = null;
                }
                if (!Finite(pos) || !Finite(scale) || scale.magnitude > 100f || float.IsNaN(rot.w)) continue;
                if (GameRules.TryParseId(name, out PowerupScript.Identifier id))
                {
                    CharmItem it = (id, pos, rot, scale, active, mats, onMachine && GameRules.IsSkeleton(id));
                    it.path = path; it.localPos = lpos; it.localRot = lrot; it.keys = keys;
                    items.Add(it);
                }
            }
            SetItems(items);
        }

        private void SetItems(List<CharmItem> items)
        {
            // What the charms are (which ones, where they sit, their looks) vs. just where exactly they are: a charm
            // bobbing in the shop or sliding in a drawer only moves the existing copy instead of rebuilding them all.
            int sig = items.Count, poseSig = 17;
            foreach (var it in items)
            {
                sig = sig * 31 + (int)it.id * 7 + (it.onMachine ? 5 : 0);
                if (it.path != null) foreach (var (n, k) in it.path) sig = sig * 31 + n.GetHashCode() + k;
                else sig = sig * 31 + Mathf.RoundToInt(it.pos.x * 4f) * 13 + Mathf.RoundToInt(it.pos.y * 4f) * 17 + Mathf.RoundToInt(it.pos.z * 4f);
                foreach (bool a in it.active) sig = sig * 3 + (a ? 1 : 0);
                foreach (var ms in it.mats) foreach (var m in ms) sig = sig * 7 + m.GetHashCode();
                poseSig = poseSig * 31 + Mathf.RoundToInt(it.pos.x * 200f) * 13 + Mathf.RoundToInt(it.pos.y * 200f) * 17 + Mathf.RoundToInt(it.pos.z * 200f)
                    + Mathf.RoundToInt(it.localPos.x * 200f) * 7 + Mathf.RoundToInt(it.localPos.y * 200f) * 11 + Mathf.RoundToInt(it.localPos.z * 200f) * 19;
            }
            bool built = _charmsHolder != null && _charmsBuiltFor == RoomLayout.BuildId && _copies.Count == items.Count;
            if (sig == _itemsSig && built)
            {
                if (poseSig == _poseSig) return;
                _poseSig = poseSig;
                _items = items;
                UpdatePoses();
                return;
            }
            _itemsSig = sig;
            _poseSig = poseSig;
            _items = items;
            // Rebuilding copies every charm model: at most 4 times a second, the latest list wins.
            if (Time.unscaledTime - _lastCharmsBuild < 0.25f) { _charmsBuiltFor = -1; return; }
            _lastCharmsBuild = Time.unscaledTime;
            BuildCharms();
        }

        // ------------------------------------------------------------------ nobody linked

        private float _nextOffline;

        /// <summary>
        /// With no partner, their side still shows what is shared: the skeleton limbs we've equipped (the skeleton is
        /// shared, so they're on both machines). Nothing else: their shelf is empty.
        /// </summary>
        private void UpdateOffline()
        {
            if (!CoopSession.LocalInRun || Time.unscaledTime < _nextOffline) return;
            _nextOffline = Time.unscaledTime + 0.5f;
            var items = new List<CharmItem>();
            if (Plugin.Cfg.rules.sharedSkeleton)
                foreach (var p in PowerupScript.list_EquippedSkeleton)
                {
                    if (p == null || !p.gameObject.activeInHierarchy) continue;
                    Transform v = Visual(p);
                    var ts = v.GetComponentsInChildren<Transform>(true);
                    var active = new bool[ts.Length];
                    for (int k = 0; k < ts.Length; k++) active[k] = ts[k].gameObject.activeSelf;
                    var rs = v.GetComponentsInChildren<Renderer>(true);
                    var mats = new string[rs.Length][];
                    for (int k = 0; k < rs.Length; k++) mats[k] = Array.ConvertAll(rs[k].sharedMaterials, m => m != null ? m.name : "");
                    items.Add((p.identifier, v.position, v.rotation, v.lossyScale, active, mats, true));
                }
            SetItems(items);
        }

        /// <summary>The partner's charms hanging at the open middle of the room would block the view of the ATM cutscenes.</summary>
        private void HideSeamCharms()
        {
            if (_charmsHolder == null || CameraController.instance == null) return;
            var kind = CameraController.GetPositionKind();
            bool atAtm = kind == CameraController.PositionKind.ATM || kind == CameraController.PositionKind.ATMStraight
                || kind == CameraController.PositionKind.DeadlineBonus || kind == CameraController.PositionKind.CloverTicketsMachine;
            Transform h = _charmsHolder.transform;
            for (int i = 0; i < h.childCount; i++)
            {
                Transform c = h.GetChild(i);
                bool show = !(atAtm && c.position.x < RoomLayout.SeamX + 1.5f);
                if (c.gameObject.activeSelf != show) c.gameObject.SetActive(show);
            }
        }

        // ------------------------------------------------------------------ memory card on the altar

        private string _lastCardKey;
        private float _nextCardCheck, _nextCardResend;
        private GameObject _cardHolder;

        private static CardScript OurCard()
        {
            var db = DeckBoxScript.instance;
            if (db == null || db.summonedCardHolder == null) return null;
            return db.summonedCardHolder.GetComponentInChildren<CardScript>(false);
        }

        private void SendCardIfChanged()
        {
            if (!CoopSession.LocalInRun || Time.unscaledTime < _nextCardCheck) return;
            _nextCardCheck = Time.unscaledTime + 1f;
            CardScript card = OurCard();
            string id = card != null ? card.identifier.ToString() : "";
            int foil = 0;
            if (card != null) try { foil = Data.game.RunModifier_FoilLevel_Get(card.identifier); } catch { }
            string key = id + "|" + foil;
            if (key == _lastCardKey && Time.unscaledTime < _nextCardResend) return;
            _lastCardKey = key;
            _nextCardResend = Time.unscaledTime + Plugin.Cfg.sync.charmResendSeconds;
            var (ms, w) = Msg.Begin(MsgType.Card);
            w.Write(id);
            w.Write(foil);
            S.Send(ms);
        }

        private string _shownCardKey;

        private float _cardBuildWindow; private int _cardBuilds;

        public void ReceiveCard(BinaryReader r)
        {
            string name = r.ReadString();
            int foil = r.ReadInt32();
            if (name.Length > 64 || foil < 0 || foil > 2) return;
            string key = name + "|" + foil;
            if (key == _shownCardKey && _cardHolder != null) return;
            // The card only changes a few times a run; a stream of different cards is junk (each one spawns a model).
            if (Time.unscaledTime - _cardBuildWindow > 1f) { _cardBuildWindow = Time.unscaledTime; _cardBuilds = 0; }
            if (++_cardBuilds > 3) return;
            ClearCard();
            _shownCardKey = key;
            if (name.Length == 0 || !GameRules.TryParseId(name, out RunModifierScript.Identifier id)) return;
            if (id == RunModifierScript.Identifier.undefined || id == RunModifierScript.Identifier.count) return;
            BuildCard(id, foil);
        }

        public void ClearCard()
        {
            if (_cardHolder != null) Destroy(_cardHolder);
            _cardHolder = null;
            _shownCardKey = null;
        }

        private void BuildCard(RunModifierScript.Identifier id, int foil)
        {
            var db = DeckBoxScript.instance;
            Transform at = db != null ? RoomLayout.CopyOf(db.summonedCardHolder) : null;
            if (at == null) return;
            CardScript src = OurCard();
            CardScript pooled = null;
            if (src == null || src.identifier != id) { pooled = CardScript.PoolSpawn(id, 1f, null); src = pooled; }
            if (src == null) return;
            try
            {
                _cardHolder = new GameObject("Coop Partner Card");
                _cardHolder.SetActive(false);
                _cardHolder.transform.SetParent(at, false);
                GameObject copy = Instantiate(src.gameObject, _cardHolder.transform, false);
                copy.transform.localPosition = Vector3.zero;
                copy.transform.localRotation = Quaternion.identity;
                copy.transform.localScale = Vector3.one;
                var cs = copy.GetComponent<CardScript>();
                if (cs != null)
                {
                    if (cs.meshHolder != null) cs.meshHolder.localRotation = Quaternion.identity; // face up
                    if (cs.cardMeshRenderer != null && cs.cardMeshRenderer.sharedMaterial != null)
                    {
                        var m = new Material(cs.cardMeshRenderer.sharedMaterial) { name = cs.cardMeshRenderer.sharedMaterial.name + " (coop partner)" };
                        m.SetFloat("_FoilLevel0", foil == 1 ? 1f : 0f);
                        m.SetFloat("_FoilLevel1", foil == 2 ? 1f : 0f);
                        cs.cardMeshRenderer.sharedMaterial = m;
                    }
                    foreach (var go in new[] { cs.canFlipGlow, cs.particlesCommon, cs.particlesUncommon, cs.particlesRare, cs.particlesEpic, cs.foilingParticles0, cs.foilingParticles1 })
                        if (go != null) go.SetActive(false);
                }
                foreach (var t in copy.GetComponentsInChildren<TMPro.TMP_Text>(true)) t.enabled = false;
                foreach (var b in copy.GetComponentsInChildren<Behaviour>(true)) if (b != null && b.GetType().Name == "Animator") b.enabled = false;
                VisualCopy.MakeInert(_cardHolder, screens: false, solids: false);
                _cardHolder.SetActive(true);
            }
            finally { if (pooled != null) CardScript.PoolDestroy(pooled); }
        }

        /// <summary>The slot machine's material, so the "?" is lit like the room (null: flat colour).</summary>
        private static Material QuestionMarkMaterialSource()
        {
            try
            {
                if (SlotMachineScript.instance != null && SlotMachineScript.instance.meshRendererSlotMachine != null)
                    return SlotMachineScript.instance.meshRendererSlotMachine.sharedMaterial;
            }
            catch { }
            return null;
        }

        private List<CharmItem> _items;
        private int _itemsSig, _poseSig;
        private readonly List<GameObject> _copies = new List<GameObject>(); // one per item (null: not shown)
        private Vector3 _qBase;

        /// <summary>Where item it goes on our side of the room.</summary>
        private static void Place(CharmItem it, out Vector3 pos, out Quaternion rot)
        {
            if (!PartnerPose(it, out pos, out rot))
            {
                // Skeleton limbs lie in a row in front of the machine: all move with it.
                float shift = it.onMachine ? RoomLayout.SlotMachineShift() : RoomLayout.PartnerShiftFor(it.pos);
                pos = it.pos + new Vector3(shift, 0f, 0f); rot = it.rot;
            }
        }

        private void UpdatePoses()
        {
            for (int i = 0; i < _items.Count && i < _copies.Count; i++)
            {
                GameObject go = _copies[i];
                if (go == null) continue;
                var it = _items[i];
                Place(it, out Vector3 pos, out Quaternion rot);
                if (PowerupScript.GetPowerup_Quick(it.id) == null) { go.transform.position = pos + _qBase; continue; } // a "?"
                go.transform.SetPositionAndRotation(pos, rot);
                go.transform.localScale = it.scale;
            }
        }

        /// <summary>The partner's charm at the same spot on our copy of the object it sits on, as they see it.</summary>
        private static bool PartnerPose(CharmItem it, out Vector3 pos, out Quaternion rot)
        {
            pos = default; rot = Quaternion.identity;
            if (it.path == null) return false;
            try { return RoomLayout.PartnerPoseAt(it.path, it.localPos, it.localRot, out pos, out rot) && Finite(pos); }
            catch { return false; }
        }

        private void BuildCharms()
        {
            // Placement is worked out from the partner half, so wait until the room (and its copy) is built.
            if (_items == null || !CoopSession.LocalInRun || RoomLayout.PartnerHalf == null) return;
            _charmsBuiltFor = RoomLayout.BuildId;
            var items = _items;
            if (_charmsHolder != null) Destroy(_charmsHolder);
            _charmsHolder = new GameObject("Coop Partner Charms");
            _charmsHolder.SetActive(false); // nothing inside runs Awake while we strip it

            var unknown = new List<(CharmItem it, int index)>();
            var built = new List<(GameObject copy, Vector3 pos)>();
            _copies.Clear();
            for (int idx = 0; idx < items.Count; idx++)
            {
                var it = items[idx];
                _copies.Add(null);
                PowerupScript src = PowerupScript.GetPowerup_Quick(it.id);
                // A charm this game never loaded (a DLC charm when we don't have the DLC): a "?" goes there instead.
                if (src == null) { unknown.Add((it, idx)); continue; }
                // The charm's model lives in its meshHolder, which the game re-parents onto the shelf/shop slot.
                GameObject copy = Instantiate(Visual(src).gameObject, _charmsHolder.transform, false);
                copy.name = "Partner " + it.id;
                copy.SetActive(true);
                _copies[idx] = copy;
                Place(it, out Vector3 pos, out Quaternion rot);
                if (_placeLog.Add(it.id + "|" + (it.path != null ? string.Join("/", it.path.ConvertAll(x => x.name)) : "-")))
                    Plugin.Log.LogInfo($"PartnerView: partner charm {it.id} at {it.pos} shown at {pos} (spot: {(it.path != null ? string.Join("/", it.path.ConvertAll(x => x.name)) : "none")}).");
                copy.transform.SetPositionAndRotation(pos, rot);
                copy.transform.localScale = it.scale;
                ApplyLook(copy.transform, it);
                if (!it.onMachine) built.Add((copy, pos));
            }
            VisualCopy.MakeInert(_charmsHolder, screens: false, solids: false);
            _charmsHolder.SetActive(true);
            // How tall the partner's other charms are and how far their bottom sits from the pivot, so the "?" fits in.
            // (Measured once the holder is active: hidden renderers report empty bounds.)
            float sizeSum = 0f; Vector3 offsetSum = Vector3.zero; int sized = 0;
            if (unknown.Count > 0)
                foreach (var (copy, pos) in built)
                {
                    var rs = copy.GetComponentsInChildren<Renderer>(false);
                    if (rs.Length == 0) continue;
                    Bounds b = rs[0].bounds;
                    for (int k = 1; k < rs.Length; k++) b.Encapsulate(rs[k].bounds);
                    if (b.size.y > 0.05f && b.size.y < 3f) { sizeSum += b.size.y; offsetSum += b.min - pos; sized++; }
                }
            float qHeight = sized > 0 ? Mathf.Clamp(sizeSum / sized, 0.15f, 1.5f) : 0.45f;
            Vector3 qBase = sized > 0 ? offsetSum / sized : Vector3.zero;
            qBase.x = 0f; qBase.z = 0f; // only lift it: sideways offsets differ charm to charm
            _qBase = qBase;
            foreach (var (it, idx) in unknown)
            {
                if (it.onMachine) continue;
                Vector3 pos;
                if (PartnerPose(it, out pos, out _)) pos += qBase;
                else pos = it.pos + new Vector3(RoomLayout.PartnerShiftFor(it.pos), 0f, 0f) + qBase;
                GameObject q = QuestionMark.Create(_charmsHolder.transform, qHeight, QuestionMarkMaterialSource());
                q.name = "Partner " + it.id + " (unknown)";
                q.transform.position = pos;
                _copies[idx] = q;
            }
            if (!_loggedCharms) { _loggedCharms = true; Plugin.Log.LogInfo($"PartnerView: showing {_charmsHolder.transform.childCount} of the partner's charms (got {items.Count})."); }
        }
    }
}
