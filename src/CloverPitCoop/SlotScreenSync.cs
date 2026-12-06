using System;
using System.Collections.Generic;
using System.IO;
using CloverPitCoop.Net;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// The reels of the partner's slot screen. The game takes reel symbols from a pool and moves them between the
    /// columns and the pool on every spin, so the room sync (which follows fixed places in the hierarchy) can't
    /// follow them. Instead each PC sends, 30 times a second while something changes, what each column shows:
    /// the column's offset and every symbol currently in view (kind, modifier, position, size, material, whether
    /// it's playing its scoring animation). The other PC builds matching symbols inside its copy of the screen,
    /// which its own camera draws (see VisualCopy.MakeLiveScreen).
    /// </summary>
    internal class SlotScreenSync : MonoBehaviour
    {
        public static SlotScreenSync Instance { get; private set; }
        private CoopSession S => CoopSession.Instance;
        private void Awake() => Instance = this;

        private const int Columns = 5;
        private const int MaxPerColumn = 48;
        private const int MaxClonesPerKind = 64;

        // ------------------------------------------------------------------ sending

        private float _next;
        private int _lastHash;
        private float _nextResend;

        private void Update()
        {
            try
            {
                if (S == null || !S.IsLinked || !CoopSession.LocalInRun || !Plugin.Cfg.sync.rebuildPartnerScreen) return;
                if (Time.unscaledTime < _next) return;
                _next = Time.unscaledTime + 1f / Mathf.Max(1f, Plugin.Cfg.sync.stationPerSecond);
                Send();
            }
            catch (Exception e) { LogOnce("send", e); }
        }

        private readonly List<(int col, SymbolScript s)> _visible = new List<(int, SymbolScript)>();

        private void Send()
        {
            var slot = SlotMachineScript.instance;
            if (slot == null || slot.columnsRectTr == null || slot.columnsRectTr.Length < Columns) return;
            Camera cam = ScreenCamera(slot.columnsRectTr[0]);
            _visible.Clear();
            int hash = 17;
            for (int c = 0; c < Columns; c++)
            {
                RectTransform col = slot.columnsRectTr[c];
                if (col == null) return;
                hash = hash * 31 + Q(col.localPosition.y);
                int n = 0;
                for (int i = 0; i < col.childCount && n < MaxPerColumn; i++)
                {
                    Transform t = col.GetChild(i);
                    if (!t.gameObject.activeSelf) continue;
                    var s = t.GetComponent<SymbolScript>();
                    if (s == null) continue;
                    if (cam != null)
                    {
                        Vector3 v = cam.WorldToViewportPoint(t.position);
                        if (v.y < -0.35f || v.y > 1.35f) continue; // out of view: not worth sending
                    }
                    _visible.Add((c, s));
                    n++;
                    hash = hash * 31 + (int)s.kind * 7 + (int)s.ModifierGet() * 13 + Q(t.localPosition.y) + Q(t.localScale.y) * 3 + (s.IsAnimationPlaying() ? 5 : 0);
                    var r = MainRenderer(s);
                    if (r != null && r.sharedMaterial != null) hash = hash * 7 + r.sharedMaterial.GetInstanceID();
                }
            }
            if (hash == _lastHash && Time.unscaledTime < _nextResend) return;
            _lastHash = hash;
            _nextResend = Time.unscaledTime + 2f;

            var (ms, w) = Msg.Begin(MsgType.ScreenSymbols);
            for (int c = 0; c < Columns; c++) w.Write(slot.columnsRectTr[c].localPosition);
            w.Write((ushort)_visible.Count);
            foreach (var (col, s) in _visible)
            {
                Transform t = s.transform;
                w.Write((byte)col);
                w.Write((short)s.kind);
                w.Write((short)s.ModifierGet());
                w.Write(t.localPosition);
                w.Write(t.localScale);
                w.Write(s.IsAnimationPlaying());
                var r = MainRenderer(s);
                w.Write(r != null && r.sharedMaterial != null ? r.sharedMaterial.name : "");
            }
            S.Send(ms, bulk: true);
        }

        private static int Q(float v) => Mathf.RoundToInt(v * 200f);

        private static Camera ScreenCamera(Transform column)
        {
            var canvas = column.GetComponentInParent<Canvas>();
            if (canvas != null && canvas.worldCamera != null) return canvas.worldCamera;
            return column.GetComponentInParent<Camera>();
        }

        private static readonly Dictionary<Component, SkinnedMeshRenderer> _mainR = new Dictionary<Component, SkinnedMeshRenderer>();
        private static SkinnedMeshRenderer MainRenderer(Component s)
        {
            if (_mainR.TryGetValue(s, out var r) && r != null && r.gameObject.activeInHierarchy) return r;
            if (_mainR.Count > 1024) _mainR.Clear(); // symbols are pooled, so this only grows with destroyed ones
            r = s.GetComponentInChildren<SkinnedMeshRenderer>();
            if (r != null) _mainR[s] = r;
            return r;
        }

        // ------------------------------------------------------------------ receiving

        private class Clone
        {
            public GameObject Go;
            public SymbolScript.Kind Kind;
            public SkinnedMeshRenderer Main;
            public Animator[] Anims;
            public GameObject Outline;
            public Dictionary<SymbolScript.Modifier, GameObject> Mods;
            public bool Animating;
            public bool Used;
        }

        private class Template
        {
            public GameObject Go;
            public Dictionary<SymbolScript.Modifier, string> ModPaths;
            public string OutlinePath;
            public int Made;
        }

        private readonly Dictionary<SymbolScript.Kind, Template> _templates = new Dictionary<SymbolScript.Kind, Template>();
        private readonly List<Clone> _clones = new List<Clone>();
        private GameObject _templateHolder;
        private int _builtFor = -1;
        private readonly Transform[] _cols = new Transform[Columns];

        public void Receive(BinaryReader r)
        {
            var pos = new Vector3[Columns];
            for (int c = 0; c < Columns; c++) pos[c] = r.ReadVector3();
            int n = r.ReadUInt16();
            if (n > Columns * MaxPerColumn) return;
            var items = new List<(int col, SymbolScript.Kind kind, SymbolScript.Modifier mod, Vector3 p, Vector3 s, bool anim, string mat)>(n);
            for (int i = 0; i < n; i++)
            {
                int col = r.ReadByte();
                var kind = (SymbolScript.Kind)r.ReadInt16();
                var mod = (SymbolScript.Modifier)r.ReadInt16();
                Vector3 p = r.ReadVector3(), s = r.ReadVector3();
                bool anim = r.ReadBoolean();
                string mat = r.ReadString();
                if (col >= Columns || !Finite(p) || !Finite(s) || s.magnitude > 20f || mat.Length > 128) continue;
                if (!Enum.IsDefined(typeof(SymbolScript.Kind), kind) || kind == SymbolScript.Kind.undefined || kind == SymbolScript.Kind.count) continue;
                if (!Enum.IsDefined(typeof(SymbolScript.Modifier), mod)) mod = SymbolScript.Modifier.none;
                items.Add((col, kind, mod, p, s, anim, mat));
            }
            try { Apply(pos, items); } catch (Exception e) { LogOnce("apply", e); }
        }

        /// <summary>True for our copy of one of the partner's reel columns while the reels are rebuilt from symbols.</summary>
        public static bool IsReelColumn(Transform t)
        {
            var me = Instance;
            if (me == null || t == null || !Plugin.Cfg.sync.rebuildPartnerScreen || !VisualCopy.InLiveScreen(t)) return false;
            try { if (!me.FindColumns()) return false; } catch { return false; }
            return Array.IndexOf(me._cols, t) >= 0;
        }

        private bool FindColumns()
        {
            if (_builtFor == RoomLayout.BuildId && _cols[0] != null) return true;
            foreach (var cl in _clones) if (cl.Go != null) Destroy(cl.Go);
            _clones.Clear();
            foreach (var t in _templates.Values) t.Made = 0;
            _builtFor = RoomLayout.BuildId;
            var slot = SlotMachineScript.instance;
            if (slot == null || slot.columnsRectTr == null || slot.columnsRectTr.Length < Columns) return false;
            for (int c = 0; c < Columns; c++)
            {
                _cols[c] = RoomLayout.CopyOf(slot.columnsRectTr[c]);
                if (_cols[c] == null || !VisualCopy.InLiveScreen(_cols[c])) { _cols[0] = null; return false; }
            }
            return true;
        }

        private void Apply(Vector3[] colPos, List<(int col, SymbolScript.Kind kind, SymbolScript.Modifier mod, Vector3 p, Vector3 s, bool anim, string mat)> items)
        {
            if (!FindColumns()) return;
            int layer = VisualCopy.ScreenLayer;
            for (int c = 0; c < Columns; c++)
            {
                if (Finite(colPos[c])) _cols[c].localPosition = colPos[c];
                // Whatever the copy had in the columns when it was made (and anything the room sync switched on)
                // is stale: only our own clones show.
                for (int i = 0; i < _cols[c].childCount; i++)
                {
                    GameObject g = _cols[c].GetChild(i).gameObject;
                    if (g.activeSelf && !IsOurs(g)) g.SetActive(false);
                }
            }
            foreach (var cl in _clones) cl.Used = false;
            foreach (var it in items)
            {
                Clone cl = Take(it.kind, layer);
                if (cl == null) continue;
                cl.Used = true;
                Transform t = cl.Go.transform;
                if (t.parent != _cols[it.col]) t.SetParent(_cols[it.col], false);
                t.localPosition = it.p;
                t.localRotation = Quaternion.identity;
                t.localScale = it.s;
                if (!cl.Go.activeSelf) cl.Go.SetActive(true);
                foreach (var kv in cl.Mods) if (kv.Value != null && kv.Value.activeSelf != (kv.Key == it.mod)) kv.Value.SetActive(kv.Key == it.mod);
                if (cl.Main != null && it.mat.Length > 0 && (cl.Main.sharedMaterial == null || cl.Main.sharedMaterial.name != it.mat))
                {
                    Material m = PartnerView.FindMaterial(it.mat);
                    if (m != null) cl.Main.sharedMaterial = m;
                }
                if (it.anim && !cl.Animating)
                    foreach (var a in cl.Anims) if (a != null) { a.enabled = true; a.SetTrigger("playAnim"); }
                if (cl.Outline != null && cl.Outline.activeSelf != it.anim) cl.Outline.SetActive(it.anim);
                cl.Animating = it.anim;
            }
            foreach (var cl in _clones) if (!cl.Used && cl.Go != null && cl.Go.activeSelf) { cl.Go.SetActive(false); cl.Animating = false; }
            Diagnose(items.Count);
        }

        // What the rebuilt reels look like, logged when it changes (at most every 3 s), to find symbols that don't show.
        private string _lastDiag;
        private float _nextDiag;
        private void Diagnose(int count)
        {
            if (Time.unscaledTime < _nextDiag) return;
            Clone first = null;
            foreach (var cl in _clones) if (cl.Used && cl.Go != null) { first = cl; break; }
            string d = $"{count} symbols, columns active={_cols[0].gameObject.activeInHierarchy} col0 y={_cols[0].localPosition.y:0.00}";
            if (first != null)
            {
                var r = first.Main;
                var cam = ScreenCamera(_cols[0]);
                Vector3 v = cam != null ? cam.WorldToViewportPoint(first.Go.transform.position) : Vector3.zero;
                d += $"; first {first.Kind} active={first.Go.activeInHierarchy} layer={first.Go.layer} local={first.Go.transform.localPosition} scale={first.Go.transform.lossyScale}"
                   + $" renderer={(r != null ? r.enabled + "/" + r.gameObject.activeInHierarchy + "/" + r.gameObject.layer + "/" + (r.sharedMaterial != null ? r.sharedMaterial.name : "none") : "none")}"
                   + $" cam={(cam != null ? cam.name + " on=" + cam.isActiveAndEnabled + " mask=" + cam.cullingMask : "none")} viewport={v}";
            }
            if (d == _lastDiag) return;
            _lastDiag = d;
            _nextDiag = Time.unscaledTime + 3f;
            Plugin.Log.LogInfo("SlotScreenSync: partner reels " + d);
        }

        private readonly HashSet<GameObject> _ours = new HashSet<GameObject>();
        private bool IsOurs(GameObject g) => _ours.Contains(g);

        private Clone Take(SymbolScript.Kind kind, int layer)
        {
            foreach (var cl in _clones) if (!cl.Used && cl.Kind == kind && cl.Go != null) return cl;
            Template tp = GetTemplate(kind);
            if (tp == null || tp.Made >= MaxClonesPerKind) return null;
            tp.Made++;
            GameObject go = Instantiate(tp.Go, _cols[0], false);
            go.name = "Partner symbol " + kind;
            if (layer >= 0) foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            var cl2 = new Clone
            {
                Go = go, Kind = kind,
                Main = go.GetComponentInChildren<SkinnedMeshRenderer>(true),
                Anims = go.GetComponentsInChildren<Animator>(true),
                Mods = new Dictionary<SymbolScript.Modifier, GameObject>(),
            };
            foreach (var kv in tp.ModPaths) { Transform m = go.transform.Find(kv.Value); if (m != null) cl2.Mods[kv.Key] = m.gameObject; }
            if (tp.OutlinePath != null) { Transform o = go.transform.Find(tp.OutlinePath); if (o != null) cl2.Outline = o.gameObject; }
            foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true)) r.updateWhenOffscreen = true;
            go.SetActive(false);
            _clones.Add(cl2);
            _ours.Add(go);
            return cl2;
        }

        /// <summary>
        /// One inert copy of the symbol's prefab per kind, made under an inactive holder so none of the game's own
        /// code (pools, scoring lists) ever runs for it. Mirrors what the symbol sets up when it wakes: the rainbow
        /// outline copy of its model, and where each modifier's decoration is.
        /// </summary>
        private Template GetTemplate(SymbolScript.Kind kind)
        {
            if (_templates.TryGetValue(kind, out var tp)) return tp;
            _templates[kind] = null; // one try per kind
            string name = SymbolScript.GetPrefabName(kind);
            GameObject prefab = string.IsNullOrEmpty(name) ? null : Panik.AssetMaster.GetPrefab(name);
            if (prefab == null) return null;
            if (_templateHolder == null)
            {
                _templateHolder = new GameObject("CloverPitCoop.SymbolTemplates");
                _templateHolder.SetActive(false);
                DontDestroyOnLoad(_templateHolder);
            }
            GameObject go = Instantiate(prefab, _templateHolder.transform, false);
            var s = go.GetComponent<SymbolScript>();
            tp = new Template { Go = go, ModPaths = new Dictionary<SymbolScript.Modifier, string>() };
            if (s != null)
            {
                void Mod(SymbolScript.Modifier m, GameObject h) { if (h != null) { tp.ModPaths[m] = PathFrom(go.transform, h.transform); h.SetActive(false); } }
                Mod(SymbolScript.Modifier.instantReward, s.modifierHolder_InstantReward);
                Mod(SymbolScript.Modifier.cloverTicket, s.modifierHolder_Ticket);
                Mod(SymbolScript.Modifier.golden, s.modifierHolder_Golden);
                Mod(SymbolScript.Modifier.repetition, s.modifierHolder_Repetition);
                Mod(SymbolScript.Modifier.battery, s.modifierHolder_Battery);
                Mod(SymbolScript.Modifier.chain, s.modifierHolder_Chain);
                Mod(SymbolScript.Modifier.Revenge, s.modifierHolder_Revenge);
                Mod(SymbolScript.Modifier.SMult, s.modifierHolder_SMult);
                Mod(SymbolScript.Modifier.Interest, s.modifierHolder_Interest);
                Mod(SymbolScript.Modifier.Copy, s.modifierHolder_Copy);
            }
            // The rainbow outline the symbol makes in Awake: a copy of its animated model, 2.5 behind it.
            var anim = go.GetComponentInChildren<Animator>(true);
            if (anim != null)
            {
                GameObject o = Instantiate(anim.gameObject, anim.transform.parent, false);
                o.name = "Coop outline";
                o.transform.localPosition = anim.transform.localPosition + new Vector3(0f, 0f, 2.5f);
                o.transform.localRotation = anim.transform.localRotation;
                o.transform.localScale = anim.transform.localScale;
                try
                {
                    Material rainbow = Panik.Colors.GetMaterial_RainbowPausable();
                    foreach (var sr in o.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (rainbow != null) sr.sharedMaterial = rainbow;
                }
                catch { }
                o.SetActive(false);
                tp.OutlinePath = PathFrom(go.transform, o.transform);
            }
            VisualCopy.MakeInert(go, screens: false, solids: false); // strips the game's scripts, keeps the animators
            _templates[kind] = tp;
            return tp;
        }

        private static string PathFrom(Transform root, Transform t)
        {
            var parts = new List<string>();
            for (; t != null && t != root; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        // ------------------------------------------------------------------ screen effects (coins, stars on wins)

        // The win effects (coins, stars) are spawned from the game's pool into the pool's own holder, not into the
        // screen, so neither the room sync nor the reels carry them. The sender reports each one (prefab name and
        // where it is relative to its screen camera); the receiver plays an inert copy in front of its copy camera.
        private const int MaxLiveEffects = 48;
        private const int MaxEffectsPerSecond = 60;
        private static Camera _ourScreenCam;

        [HarmonyLib.HarmonyPatch(typeof(Panik.Spawn), nameof(Panik.Spawn.FromPool), new[] { typeof(string), typeof(Vector3), typeof(Transform) })]
        private static class FromPoolPatch
        {
            private static void Postfix(string prefabName, Vector3 position)
            {
                try { Instance?.OnLocalEffect(prefabName, position); } catch { }
            }
        }

        private void OnLocalEffect(string name, Vector3 pos)
        {
            if (name == null || !name.StartsWith("Effect ") || name.Length > 64) return;
            if (S == null || !S.IsLinked || !CoopSession.LocalInRun || !Plugin.Cfg.sync.rebuildPartnerScreen) return;
            var slot = SlotMachineScript.instance;
            if (slot == null || slot.columnsRectTr == null || slot.columnsRectTr.Length == 0 || slot.columnsRectTr[0] == null) return;
            if (_ourScreenCam == null) _ourScreenCam = ScreenCamera(slot.columnsRectTr[0]);
            if (_ourScreenCam == null) return;
            Vector3 rel = _ourScreenCam.transform.InverseTransformPoint(pos);
            if (rel.sqrMagnitude > 30f * 30f) return; // not on the screen
            var (ms, w) = Msg.Begin(MsgType.ScreenEffect);
            w.Write(name);
            w.Write(rel);
            S.Send(ms, bulk: true);
        }

        private readonly Dictionary<string, GameObject> _fxTemplates = new Dictionary<string, GameObject>();
        private readonly List<GameObject> _liveFx = new List<GameObject>();
        private float _fxWindow; private int _fxCount;

        public void ReceiveEffect(BinaryReader r)
        {
            string name = r.ReadString();
            Vector3 rel = r.ReadVector3();
            if (name.Length > 64 || !name.StartsWith("Effect ") || !Finite(rel) || rel.sqrMagnitude > 30f * 30f) return;
            if (Time.unscaledTime - _fxWindow > 1f) { _fxWindow = Time.unscaledTime; _fxCount = 0; }
            if (++_fxCount > MaxEffectsPerSecond) return;
            try
            {
                if (!FindColumns()) return;
                Camera cam = ScreenCamera(_cols[0]);
                if (cam == null) return;
                GameObject tp = FxTemplate(name);
                if (tp == null) return;
                _liveFx.RemoveAll(g => g == null);
                if (_liveFx.Count >= MaxLiveEffects) { Destroy(_liveFx[0]); _liveFx.RemoveAt(0); }
                GameObject go = Instantiate(tp, cam.transform, false);
                go.name = "Partner " + name;
                go.transform.localPosition = rel;
                go.transform.localRotation = Quaternion.identity;
                int layer = VisualCopy.ScreenLayer;
                if (layer >= 0) foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
                go.SetActive(true);
                foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
                {
                    var em = ps.emission; em.enabled = true;
                    ps.Play(false);
                }
                _liveFx.Add(go);
                Destroy(go, 6f);
            }
            catch (Exception e) { LogOnce("effect", e); }
        }

        private GameObject FxTemplate(string name)
        {
            if (_fxTemplates.TryGetValue(name, out var tp)) return tp;
            _fxTemplates[name] = null; // one try per name
            if (_fxTemplates.Count > 64) return null;
            GameObject prefab = Panik.AssetMaster.GetPrefab(name);
            if (prefab == null) return null;
            if (_templateHolder == null)
            {
                _templateHolder = new GameObject("CloverPitCoop.SymbolTemplates");
                _templateHolder.SetActive(false);
                DontDestroyOnLoad(_templateHolder);
            }
            tp = Instantiate(prefab, _templateHolder.transform, false);
            VisualCopy.MakeInert(tp, screens: true, solids: false); // strips scripts, particles wait to be played
            _fxTemplates[name] = tp;
            return tp;
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z)) && v.sqrMagnitude < 1e8f;

        private readonly HashSet<string> _logged = new HashSet<string>();
        private void LogOnce(string what, Exception e) { if (_logged.Add(what)) Plugin.Log.LogError($"SlotScreenSync {what}: {e}"); }
    }
}
