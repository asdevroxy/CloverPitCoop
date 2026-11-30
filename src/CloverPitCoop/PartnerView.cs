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

        private void Awake() => Instance = this;

        public void OnLinked()
        {
            _lastCharmsHash = 0; // resend
        }

        private void Update()
        {
            if (S == null || !S.IsLinked) { if (_avatar != null) _avatar.SetActive(false); return; }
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

        private GameObject _avatar;
        private TextMesh _label;

        private void UpdateAvatar()
        {
            bool show = CoopSession.LocalInRun && S.Partner.InRun && Time.unscaledTime - S.Partner.LastStatusTime < 5f;
            if (_avatar == null)
            {
                if (!show) return;
                BuildAvatar();
            }
            _avatar.SetActive(show);
            if (!show) return;

            // The partner's half is our half mirrored across x = 4.
            Vector3 p = RoomLayout.Reflect(S.Partner.CamPos);
            Quaternion q = S.Partner.CamRot;
            Quaternion mirrored = new Quaternion(q.x, -q.y, -q.z, q.w);
            float yaw = mirrored.eulerAngles.y;
            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 12f);
            _avatar.transform.position = Vector3.Lerp(_avatar.transform.position, p, k);
            _avatar.transform.rotation = Quaternion.Slerp(_avatar.transform.rotation, Quaternion.Euler(0f, yaw, 0f), k);
            _head.localRotation = Quaternion.Euler(mirrored.eulerAngles.x, 0f, 0f);
            if (_label.text != S.Partner.Name) _label.text = S.Partner.Name;

            Camera cam = CameraGame.firstInstance != null ? CameraGame.firstInstance.myCamera : Camera.main;
            if (cam != null) _label.transform.rotation = Quaternion.LookRotation(_label.transform.position - cam.transform.position);
        }

        private Transform _head;

        private void BuildAvatar()
        {
            _avatar = new GameObject("Coop Partner Avatar");
            Shader sh = Shader.Find("Unlit/Color") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard");
            Material mat;
            if (sh != null) mat = new Material(sh);
            else
            {
                GameObject probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                mat = new Material(probe.GetComponent<Renderer>().sharedMaterial);
                Destroy(probe);
            }
            mat.color = new Color(0.55f, 0.75f, 0.45f);
            var dark = new Material(mat) { color = new Color(0.08f, 0.08f, 0.08f) };

            GameObject body = Prim(PrimitiveType.Capsule, _avatar.transform, new Vector3(0f, -1.7f, -0.35f), new Vector3(0.9f, 1.1f, 0.9f), mat);
            GameObject headGo = Prim(PrimitiveType.Sphere, _avatar.transform, new Vector3(0f, -0.1f, -0.35f), Vector3.one * 0.6f, mat);
            _head = headGo.transform;
            Prim(PrimitiveType.Cube, _head, new Vector3(-0.22f, 0.1f, 0.42f), new Vector3(0.2f, 0.12f, 0.1f), dark);
            Prim(PrimitiveType.Cube, _head, new Vector3(0.22f, 0.1f, 0.42f), new Vector3(0.2f, 0.12f, 0.1f), dark);

            var labelGo = new GameObject("Name");
            labelGo.transform.SetParent(_avatar.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 0.45f, -0.35f);
            _label = labelGo.AddComponent<TextMesh>();
            _label.anchor = TextAnchor.LowerCenter;
            _label.alignment = TextAlignment.Center;
            _label.characterSize = 0.05f;
            _label.fontSize = 48;
            _label.color = Color.white;
            _label.text = S.Partner.Name;
        }

        private static GameObject Prim(PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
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
        private const float FrameInterval = 1f / 8f;

        private void StreamScreen()
        {
            if (!CoopSession.LocalInRun || !S.Partner.InRun || Time.unscaledTime < _nextFrame) return;
            if (VisualCopy.PartnerScreens.Count == 0) return;
            FindImageApi();
            if (_encodeJpg == null) return;

            var keys = new List<Texture>(VisualCopy.PartnerScreens.Keys);
            _screenIndex = (_screenIndex + 1) % keys.Count;
            var rt = keys[_screenIndex] as RenderTexture;
            _nextFrame = Time.unscaledTime + FrameInterval / keys.Count;
            if (rt == null || !rt.IsCreated()) return;

            int w = Mathf.Min(rt.width, 512), h = Mathf.Min(rt.height, 512);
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

            var jpg = (byte[])_encodeJpg.Invoke(null, new object[] { _readback, 70 });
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
            byte[] jpg = r.ReadBytes(r.ReadInt32());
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

        // ------------------------------------------------------------------ charms on the partner's shelf

        private float _nextCharmCheck;
        private int _lastCharmsHash;
        private float _nextCharmResend;

        private void SendCharmsIfChanged()
        {
            if (!CoopSession.LocalInRun || Time.unscaledTime < _nextCharmCheck) return;
            _nextCharmCheck = Time.unscaledTime + 0.5f;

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
                hash = hash * 31 + Mathf.RoundToInt(pos.x * 4f) * 7 + Mathf.RoundToInt(pos.y * 4f) * 13 + Mathf.RoundToInt(pos.z * 4f); // coarse: shop items bob
            }
            // Resend now and then even if nothing changed: the partner may have just joined or reloaded the room.
            if (hash == _lastCharmsHash && Time.unscaledTime < _nextCharmResend) return;
            _lastCharmsHash = hash;
            _nextCharmResend = Time.unscaledTime + 3f;

            var (ms, w) = Msg.Begin(MsgType.Charms);
            w.Write(list.Count);
            foreach (var p in list)
            {
                Transform v = Visual(p);
                w.Write(p.identifier.ToString());
                w.Write(v.position);
                w.Write(v.rotation);
                w.Write(v.lossyScale);
                // Modifier looks (extra effect objects, swapped materials) live inside the model.
                var ts = v.GetComponentsInChildren<Transform>(true);
                w.Write(ts.Length);
                foreach (var t in ts) w.Write(t.gameObject.activeSelf);
                var rs = v.GetComponentsInChildren<Renderer>(true);
                w.Write(rs.Length);
                foreach (var rr in rs)
                {
                    var mats = rr.sharedMaterials;
                    w.Write(mats.Length);
                    foreach (var m in mats) w.Write(m != null ? m.name : "");
                }
            }
            S.Send(ms);
        }

        private struct CharmItem
        {
            public PowerupScript.Identifier id; public Vector3 pos; public Quaternion rot; public Vector3 scale;
            public bool[] active; public string[][] mats;
            public static implicit operator CharmItem((PowerupScript.Identifier id, Vector3 pos, Quaternion rot, Vector3 scale, bool[] active, string[][] mats) t)
                => new CharmItem { id = t.id, pos = t.pos, rot = t.rot, scale = t.scale, active = t.active, mats = t.mats };
        }

        private static Dictionary<string, Material> _materials;

        private static readonly HashSet<string> _missing = new HashSet<string>();

        private static Material FindMaterial(string name)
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
        private static void ApplyLook(Transform copy, CharmItem it)
        {
            var ts = copy.GetComponentsInChildren<Transform>(true);
            if (ts.Length == it.active.Length)
                for (int k = 1; k < ts.Length; k++) if (ts[k].gameObject.activeSelf != it.active[k]) ts[k].gameObject.SetActive(it.active[k]);
            var rs = copy.GetComponentsInChildren<Renderer>(true);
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
                if (changed) rs[k].sharedMaterials = cur;
            }
        }

        private static Transform Visual(PowerupScript p) => p.meshHolder != null ? p.meshHolder.transform : p.transform;

        private GameObject _charmsHolder;
        private bool _loggedCharms;

        public void ReceiveCharms(BinaryReader r)
        {
            int n = r.ReadInt32();
            var items = new List<CharmItem>();
            for (int i = 0; i < n; i++)
            {
                string name = r.ReadString();
                Vector3 pos = r.ReadVector3();
                Quaternion rot = r.ReadQuaternion();
                Vector3 scale = r.ReadVector3();
                var active = new bool[r.ReadInt32()];
                for (int k = 0; k < active.Length; k++) active[k] = r.ReadBoolean();
                var mats = new string[r.ReadInt32()][];
                for (int k = 0; k < mats.Length; k++)
                {
                    mats[k] = new string[r.ReadInt32()];
                    for (int m = 0; m < mats[k].Length; m++) mats[k][m] = r.ReadString();
                }
                if (Enum.TryParse(name, out PowerupScript.Identifier id)) items.Add((id, pos, rot, scale, active, mats));
            }
            int sig = items.Count;
            foreach (var it in items)
            {
                sig = sig * 31 + (int)it.id * 7 + Mathf.RoundToInt(it.pos.x * 4f) * 13 + Mathf.RoundToInt(it.pos.y * 4f) * 17 + Mathf.RoundToInt(it.pos.z * 4f);
                foreach (bool a in it.active) sig = sig * 3 + (a ? 1 : 0);
                foreach (var ms in it.mats) foreach (var m in ms) sig = sig * 7 + m.GetHashCode();
            }
            if (sig == _itemsSig && _charmsHolder != null) return;
            _itemsSig = sig;
            _items = items;
            BuildCharms();
        }

        private List<CharmItem> _items;
        private int _itemsSig;

        private void BuildCharms()
        {
            if (_items == null || !CoopSession.LocalInRun) return;
            var items = _items;
            if (_charmsHolder != null) Destroy(_charmsHolder);
            _charmsHolder = new GameObject("Coop Partner Charms");
            _charmsHolder.SetActive(false); // nothing inside runs Awake while we strip it

            foreach (var it in items)
            {
                PowerupScript src = PowerupScript.GetPowerup_Quick(it.id);
                if (src == null) continue;
                // The charm's model lives in its meshHolder, which the game re-parents onto the shelf/shop slot.
                GameObject copy = Instantiate(Visual(src).gameObject, _charmsHolder.transform, false);
                copy.name = "Partner " + it.id;
                copy.SetActive(true);
                Vector3 pos = it.pos + new Vector3(RoomLayout.PartnerShiftFor(it.pos), 0f, 0f);
                copy.transform.SetPositionAndRotation(pos, it.rot);
                copy.transform.localScale = it.scale;
                ApplyLook(copy.transform, it);
            }
            VisualCopy.MakeInert(_charmsHolder, screens: false);
            _charmsHolder.SetActive(true);
            if (!_loggedCharms) { _loggedCharms = true; Plugin.Log.LogInfo($"PartnerView: showing {_charmsHolder.transform.childCount} of the partner's charms (got {items.Count})."); }
        }
    }
}
