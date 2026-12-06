using System;
using System.Collections.Generic;
using System.IO;
using CloverPitCoop.Net;
using TMPro;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// Makes the partner's half of the room move like the real thing. Every prop we copied for the partner
    /// (desk, slot machine, shop, terminal, reward box, phone, posters...) exists on both PCs. Each PC watches the
    /// parts of its OWN props (local position/rotation/scale, on/off, text, renderer on/off) and sends what changed;
    /// the other PC applies it to the matching parts of its partner copy. That covers lids, the key box, terminal
    /// and machine animations, skeleton bones, charm counts, shop price labels and the posters' numbers.
    /// Charm models themselves are handled by <see cref="PartnerView"/>.
    /// </summary>
    internal class StationSync : MonoBehaviour
    {
        public static StationSync Instance { get; private set; }
        private CoopSession S => CoopSession.Instance;
        private void Awake() => Instance = this;

        private const byte FPose = 1, FActive = 2, FText = 4, FRenderer = 8, FDefine = 16, FExtra = 128;
        // Second flags byte (after FExtra): looks that aren't on/off.
        private const byte XColor = 1, XSprite = 2, XLight = 4, XParticle = 8, XMaterial = 16;
        private const int MaxTargets = 50000;

        // ------------------------------------------------------------------ sending (our props)

        private class Node
        {
            public int Id, Prop;
            public string Path;
            public Transform T, Parent;
            public TMP_Text Text;
            public Renderer R;
            public UnityEngine.UI.Graphic G; // UI pieces toggled by enabled (e.g. the slot's title-logo RawImage)
            public SpriteRenderer SR;
            public UnityEngine.UI.Image Img;
            public Light L;
            public ParticleSystem PS;
            public Sprite LastSpr; public string LastSprName = ""; public Material LastMat; public string LastMatName = ""; // name reads allocate: only redo them when the reference changes
            public Color ColorValue; public string SpriteValue, MaterialValue; public bool LightOn, Emitting; public float LightIntensity; public Color LightColor;
            public bool Defined, Known;
            public int Kids; // child count when last walked: the game adds some pieces later (score pop-ups)
            public Vector3 Pos, Scale;
            public Quaternion Rot;
            public bool Active, REnabled;
            public string TextValue;
        }

        private readonly List<Node> _nodes = new List<Node>();
        private int _builtFor = -1;
        private float _next;

        public void OnLinked() => ResendAll();

        /// <summary>Partner asked for everything again (they rebuilt their room, or just joined).</summary>
        public void ResendAll()
        {
            foreach (var n in _nodes) { n.Defined = false; n.Known = false; }
        }

        private readonly HashSet<Transform> _nodeSet = new HashSet<Transform>();
        private HashSet<Transform> _skip = new HashSet<Transform>();
        private float _nextNewScan;

        private void BuildNodes()
        {
            _nodes.Clear();
            _nodeSet.Clear();
            _builtFor = RoomLayout.BuildId;
            var skip = _skip = new HashSet<Transform>();
            foreach (var p in PowerupScript.all)
                if (p != null) { skip.Add(p.transform); if (p.meshHolder != null) skip.Add(p.meshHolder.transform); }

            for (int i = 0; i < RoomLayout.PropCount; i++)
            {
                var (copy, src, perChild) = RoomLayout.GetProp(i);
                if (src == null) continue;
                // The prop's own root too (e.g. the giant wall number is a text on the root itself). Its pose is the layout's.
                _nodes.Add(new Node
                {
                    Id = _nodes.Count, Prop = i, Path = ".", T = src, Parent = src.parent,
                    Text = src.GetComponent<TMP_Text>(), R = src.GetComponent<Renderer>(), G = src.GetComponent<UnityEngine.UI.Graphic>(),
                    SR = src.GetComponent<SpriteRenderer>(), Img = src.GetComponent<UnityEngine.UI.Image>(), L = src.GetComponent<Light>(), PS = src.GetComponent<ParticleSystem>(),
                    Scale = new Vector3(float.NaN, 0, 0), Kids = src.childCount,
                });
                _nodeSet.Add(src);
                for (int c = 0; c < src.childCount; c++)
                    Walk(src.GetChild(c), i, Seg(src, src.GetChild(c)), perChild, skip);
            }
            Plugin.Log.LogInfo($"StationSync: watching {_nodes.Count} parts of our station.");
        }

        private void Walk(Transform t, int prop, string path, bool skipPose, HashSet<Transform> skip)
        {
            if (skip.Contains(t)) return;
            var n = new Node
            {
                Id = _nodes.Count, Prop = prop, Path = path, T = t, Parent = t.parent,
                Text = t.GetComponent<TMP_Text>(), R = t.GetComponent<Renderer>(), G = t.GetComponent<UnityEngine.UI.Graphic>(),
                SR = t.GetComponent<SpriteRenderer>(), Img = t.GetComponent<UnityEngine.UI.Image>(), L = t.GetComponent<Light>(), PS = t.GetComponent<ParticleSystem>(),
            };
            if (skipPose) n.Scale = new Vector3(float.NaN, 0, 0); // marker: this child is placed by the layout, don't send its pose
            n.Kids = t.childCount;
            _nodes.Add(n);
            _nodeSet.Add(t);
            for (int c = 0; c < t.childCount; c++)
                Walk(t.GetChild(c), prop, path + "/" + Seg(t, t.GetChild(c)), false, skip);
        }

        /// <summary>
        /// Pieces the game creates while playing (the slot screen's score pop-ups come from a pool that grows on
        /// demand) are added as they appear, so the partner's copy can make and drive matching ones.
        /// </summary>
        private void AddNewChildren()
        {
            int before = _nodes.Count;
            for (int i = 0; i < before && _nodes.Count < MaxTargets; i++)
            {
                Node n = _nodes[i];
                if (n.T == null || n.T.childCount == n.Kids) continue;
                n.Kids = n.T.childCount;
                for (int c = 0; c < n.T.childCount; c++)
                {
                    Transform ch = n.T.GetChild(c);
                    if (_nodeSet.Contains(ch) || _skip.Contains(ch)) continue;
                    Walk(ch, n.Prop, (n.Path == "." ? "" : n.Path + "/") + Seg(n.T, ch), false, _skip);
                }
            }
        }

        /// <summary>Path segment: name plus which same-named sibling it is.</summary>
        private static string Seg(Transform parent, Transform child)
        {
            int k = 0;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform s = parent.GetChild(i);
                if (s == child) break;
                if (s.name == child.name) k++;
            }
            return k == 0 ? child.name : child.name + "#" + k;
        }

        private int _idleBuild = -1;
        private bool _wasLinked;
        private float _idleAt;

        private void Update()
        {
            // Nobody linked: show the partner half as a fresh station (once per room build, and again after a partner leaves).
            if (S != null && S.IsLinked) _wasLinked = true;
            else if (RoomLayout.PartnerHalf != null && CoopSession.LocalInRun)
            {
                if (_idleBuild != RoomLayout.BuildId || _wasLinked) { _idleBuild = RoomLayout.BuildId; _wasLinked = false; _idleAt = Time.unscaledTime + 1f; }
                if (_idleAt > 0f && Time.unscaledTime >= _idleAt) { _idleAt = 0f; PartnerIdle.Apply(); }
            }
            if (S == null || !S.IsLinked) return;
            if (RoomLayout.BuildId != _builtFor && RoomLayout.PropCount > 0 && CoopSession.LocalInRun)
            {
                BuildNodes();
                ResolveTargets();
                RequestAll(); // our copy is new too: ask the partner for their full state
            }
            if (Time.unscaledTime >= _nextNewScan && _nodes.Count > 0) { _nextNewScan = Time.unscaledTime + 0.25f; AddNewChildren(); }
            if (Time.unscaledTime < _next || !CoopSession.LocalInRun || _nodes.Count == 0) return;
            _next = Time.unscaledTime + 1f / Plugin.Cfg.sync.stationPerSecond;
            try { SendChanges(); } catch (Exception e) { Plugin.Log.LogError("StationSync send: " + e); }
        }

        private void SendChanges()
        {
            MemoryStream ms = null; BinaryWriter w = null; int count = 0; long countPos = 0;
            foreach (var n in _nodes)
            {
                if (n.T == null || n.T.parent != n.Parent) continue; // destroyed, or the game moved it elsewhere
                byte f = 0;
                Vector3 lp = n.T.localPosition, ls = n.T.localScale;
                Quaternion lr = n.T.localRotation;
                if (!n.Defined) f |= FDefine;
                if (!IsPoseMarked(n) && (!n.Known || (lp - n.Pos).sqrMagnitude > 1e-6f || Quaternion.Angle(lr, n.Rot) > 0.05f || (ls - n.Scale).sqrMagnitude > 1e-6f)) f |= FPose;
                bool active = n.T.gameObject.activeSelf;
                if (!n.Known || active != n.Active) f |= FActive;
                string text = n.Text != null ? n.Text.text : null;
                if (n.Text != null && (!n.Known || text != n.TextValue)) f |= FText;
                bool hasEn = n.R != null || n.G != null;
                bool ren = n.R != null ? n.R.enabled : n.G != null && n.G.enabled;
                if (hasEn && (!n.Known || ren != n.REnabled)) f |= FRenderer;

                var sc = Plugin.Cfg.sync;
                byte x = 0;
                bool hasColor = sc.syncColors && (n.G != null || n.SR != null);
                Color col = n.G != null ? n.G.color : n.SR != null ? n.SR.color : default;
                if (hasColor && (!n.Known || col != n.ColorValue)) x |= XColor;
                Sprite spr = n.Img != null ? n.Img.sprite : n.SR != null ? n.SR.sprite : null;
                if (!ReferenceEquals(spr, n.LastSpr)) { n.LastSpr = spr; n.LastSprName = spr != null ? spr.name : ""; }
                string sprName = n.LastSprName;
                if (sc.syncSprites && (n.Img != null || n.SR != null) && (!n.Known || sprName != n.SpriteValue)) x |= XSprite;
                bool lOn = n.L != null && n.L.enabled; float lI = n.L != null ? n.L.intensity : 0f; Color lC = n.L != null ? n.L.color : default;
                if (sc.syncLights && n.L != null && (!n.Known || lOn != n.LightOn || Mathf.Abs(lI - n.LightIntensity) > 0.01f || lC != n.LightColor)) x |= XLight;
                bool emit = n.PS != null && n.PS.isEmitting;
                if (sc.syncParticles && n.PS != null && (!n.Known || emit != n.Emitting)) x |= XParticle;
                // Material swaps: golden lever knob, the machine "burning" as a spin heats up, and the like.
                string matName = null;
                if (sc.syncMaterials && n.R != null && !(n.R is ParticleSystemRenderer))
                {
                    Material m0 = n.R.sharedMaterial;
                    if (!ReferenceEquals(m0, n.LastMat)) { n.LastMat = m0; n.LastMatName = m0 != null ? m0.name : ""; }
                    matName = n.LastMatName;
                    if (!n.Known || matName != n.MaterialValue) x |= XMaterial;
                }
                if (x != 0) f |= FExtra;
                if (f == 0) continue;

                if (ms == null) { (ms, w) = Msg.Begin(MsgType.StationState); countPos = ms.Position; w.Write(0); }
                w.Write(n.Id);
                w.Write(f);
                if ((f & FDefine) != 0) { w.Write(n.Prop); w.Write(n.Path); n.Defined = true; }
                if ((f & FPose) != 0) { w.Write(lp); w.Write(lr); w.Write(ls); if (!IsPoseMarked(n)) { n.Pos = lp; n.Rot = lr; n.Scale = ls; } }
                if ((f & FActive) != 0) { w.Write(active); n.Active = active; }
                if ((f & FText) != 0) { w.Write(text ?? ""); n.TextValue = text; }
                if ((f & FRenderer) != 0) { w.Write(ren); n.REnabled = ren; }
                if ((f & FExtra) != 0)
                {
                    w.Write(x);
                    if ((x & XColor) != 0) { WriteColor(w, col); n.ColorValue = col; }
                    if ((x & XSprite) != 0) { w.Write(sprName); n.SpriteValue = sprName; }
                    if ((x & XLight) != 0) { w.Write(lOn); w.Write(lI); WriteColor(w, lC); n.LightOn = lOn; n.LightIntensity = lI; n.LightColor = lC; }
                    if ((x & XParticle) != 0) { w.Write(emit); n.Emitting = emit; }
                    if ((x & XMaterial) != 0) { w.Write(matName); n.MaterialValue = matName; }
                }
                n.Known = true;
                count++;
                if (ms.Length > 60000) { Flush(ms, w, countPos, count); ms = null; count = 0; }
            }
            if (ms != null) Flush(ms, w, countPos, count);
        }

        private static bool IsPoseMarked(Node n) => float.IsNaN(n.Scale.x);

        private void Flush(MemoryStream ms, BinaryWriter w, long countPos, int count)
        {
            w.Flush();
            long end = ms.Position;
            ms.Position = countPos;
            w.Write(count);
            w.Flush();
            ms.Position = end;
            S.Send(ms, bulk: true);
        }

        // ------------------------------------------------------------------ receiving (the partner copy)

        private class Target
        {
            public int Prop;
            public string Path;
            public Transform T;
            public TMP_Text Text;
            public Renderer R;
            public UnityEngine.UI.Graphic G; // UI pieces toggled by enabled (e.g. the slot's title-logo RawImage)
            public SpriteRenderer SR;
            public UnityEngine.UI.Image Img;
            public Light L;
            public ParticleSystem PS;
        }

        private static void WriteColor(BinaryWriter w, Color c) { w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a); }
        private static Color ReadColor(BinaryReader r) => new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v) && Mathf.Abs(v) < 10000f;
        private static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        private static bool Finite(Quaternion q) => Finite(q.x) && Finite(q.y) && Finite(q.z) && Finite(q.w);
        private static bool Finite(Color c) => Finite(c.r) && Finite(c.g) && Finite(c.b) && Finite(c.a);

        private const int MaxTextLength = 4096;
        // Rich-text tags that load assets by name or point at links; the game's own screen texts don't need them.
        private static readonly System.Text.RegularExpressions.Regex BlockedTags = new System.Text.RegularExpressions.Regex(
            @"</?\s*(font|material|link|page|a)\b[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            System.TimeSpan.FromMilliseconds(50));

        /// <summary>Text from the partner goes on our screen copies: bounded length, no asset-loading or link tags.</summary>
        private static string SafeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length > MaxTextLength) text = text.Substring(0, MaxTextLength);
            try { return BlockedTags.Replace(text, ""); }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return ""; }
        }

        private static Dictionary<string, Sprite> _sprites;
        private static float _nextSpriteScan;

        private static Sprite FindSprite(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_sprites != null && _sprites.TryGetValue(name, out var s)) return s;
            if (_sprites != null && Time.unscaledTime < _nextSpriteScan) return null; // rescans are costly: at most every 2 s
            _nextSpriteScan = Time.unscaledTime + 2f;
            _sprites = new Dictionary<string, Sprite>();
            foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
                if (sp != null && !_sprites.ContainsKey(sp.name)) _sprites[sp.name] = sp;
            _sprites.TryGetValue(name, out s);
            return s;
        }

        private readonly Dictionary<int, Target> _targets = new Dictionary<int, Target>();

        private void RequestAll()
        {
            if (S == null || !S.IsLinked) return;
            S.Send(Msg.Begin(MsgType.StationRequest).ms);
        }

        private void ResolveTargets()
        {
            foreach (var t in _targets.Values) Resolve(t);
        }

        private static void Resolve(Target t)
        {
            t.T = null; t.Text = null; t.R = null; t.G = null; t.SR = null; t.Img = null; t.L = null; t.PS = null;
            if (t.Prop < 0 || t.Prop >= RoomLayout.PropCount) return;
            Transform cur = RoomLayout.GetProp(t.Prop).copy;
            if (cur == null) return;
            if (t.Path != ".")
            foreach (string seg in t.Path.Split('/'))
            {
                string name = seg; int k = 0;
                int hash = seg.LastIndexOf('#');
                if (hash > 0 && int.TryParse(seg.Substring(hash + 1), out int kk)) { name = seg.Substring(0, hash); k = kk; }
                // The reel symbols are drawn by SlotScreenSync; the room sync leaves what's inside the columns alone.
                if (SlotScreenSync.IsReelColumn(cur)) return;
                Transform next = null;
                for (int i = 0; i < cur.childCount; i++)
                {
                    Transform c = cur.GetChild(i);
                    if (c.name != name) continue;
                    if (k-- == 0) { next = c; break; }
                }
                if (next == null) next = MakeClone(cur, name, k);
                if (next == null) return;
                cur = next;
            }
            t.T = cur;
            t.Text = cur.GetComponent<TMP_Text>();
            t.R = cur.GetComponent<Renderer>();
            t.G = cur.GetComponent<UnityEngine.UI.Graphic>();
            t.SR = cur.GetComponent<SpriteRenderer>();
            t.Img = cur.GetComponent<UnityEngine.UI.Image>();
            t.L = cur.GetComponent<Light>();
            t.PS = cur.GetComponent<ParticleSystem>();
        }

        // Pieces we made to match ones the partner's game created ("Name(Clone)"), counted so a partner can't make us
        // build thousands. Only inside the partner's live screen rig, from a template that's already there.
        private static int _clonesMade, _clonesBuild = -1;
        private const int MaxClones = 256;

        private static Transform MakeClone(Transform parent, string name, int index)
        {
            if (!name.EndsWith("(Clone)") || !VisualCopy.InLiveScreen(parent)) return null;
            if (_clonesBuild != RoomLayout.BuildId) { _clonesBuild = RoomLayout.BuildId; _clonesMade = 0; }
            string baseName = name.Substring(0, name.Length - "(Clone)".Length).TrimEnd();
            Transform template = null;
            int have = 0;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform c = parent.GetChild(i);
                if (c.name == baseName && template == null) template = c;
                if (c.name == name) have++;
            }
            if (template == null || index >= 64) return null;
            Transform made = null;
            while (have <= index && _clonesMade < MaxClones)
            {
                made = UnityEngine.Object.Instantiate(template.gameObject, parent, false).transform;
                made.name = name;
                made.gameObject.SetActive(false); // the partner's state switches it on
                have++; _clonesMade++;
            }
            if (have <= index) return null;
            int k = index;
            for (int i = 0; i < parent.childCount; i++)
                if (parent.GetChild(i).name == name && k-- == 0) return parent.GetChild(i);
            return made;
        }

        public void Receive(BinaryReader r)
        {
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int id = r.ReadInt32();
                byte f = r.ReadByte();
                if (!_targets.TryGetValue(id, out var t) && id >= 0 && _targets.Count < MaxTargets) { t = new Target { Prop = -1, Path = "" }; _targets[id] = t; }
                int prop = -1; string path = null;
                if ((f & FDefine) != 0) { prop = r.ReadInt32(); path = r.ReadString(); }
                Vector3 p = default, s = default; Quaternion q = default; bool act = false, ren = false; string text = null;
                if ((f & FPose) != 0) { p = r.ReadVector3(); q = r.ReadQuaternion(); s = r.ReadVector3(); }
                if ((f & FActive) != 0) act = r.ReadBoolean();
                if ((f & FText) != 0) text = r.ReadString();
                if ((f & FRenderer) != 0) ren = r.ReadBoolean();
                byte x = 0; Color col = default, lC = default; string spr = null, mat = null; bool lOn = false, emit = false; float lI = 0f;
                if ((f & FExtra) != 0)
                {
                    x = r.ReadByte();
                    if ((x & XColor) != 0) col = ReadColor(r);
                    if ((x & XSprite) != 0) spr = r.ReadString();
                    if ((x & XLight) != 0) { lOn = r.ReadBoolean(); lI = r.ReadSingle(); lC = ReadColor(r); }
                    if ((x & XParticle) != 0) emit = r.ReadBoolean();
                    if ((x & XMaterial) != 0) mat = r.ReadString();
                }
                if (t == null) continue;
                if ((f & FDefine) != 0 && path.Length <= 1024) { t.Prop = prop; t.Path = path; Resolve(t); }
                if (t.T == null) continue;
                if ((f & FPose) != 0 && Finite(p) && Finite(q) && Finite(s)) { t.T.localPosition = p; t.T.localRotation = q; t.T.localScale = s; }
                if ((f & FActive) != 0 && t.T.gameObject.activeSelf != act) t.T.gameObject.SetActive(act);
                if ((f & FText) != 0 && t.Text != null) t.Text.text = SafeText(text);
                if ((f & FRenderer) != 0 && t.R != null && !IsHiddenOffStage(t.R)) t.R.enabled = ren;
                else if ((f & FRenderer) != 0 && t.R == null && t.G != null && (t.G.transform.position.magnitude <= 25f || VisualCopy.InLiveScreen(t.G.transform))) t.G.enabled = ren;
                if (x == 0) continue;
                if ((x & XColor) != 0 && Finite(col)) { if (t.G != null) t.G.color = col; else if (t.SR != null) t.SR.color = col; }
                if ((x & XSprite) != 0 && spr.Length <= 256)
                {
                    Sprite sp = spr.Length == 0 ? null : FindSprite(spr);
                    if (sp != null || spr.Length == 0) { if (t.Img != null) t.Img.sprite = sp; else if (t.SR != null) t.SR.sprite = sp; }
                }
                if ((x & XMaterial) != 0 && t.R != null && mat.Length > 0 && mat.Length <= 256)
                {
                    Material cur = t.R.sharedMaterial;
                    // Screens in the copy use their own partner textures: never swap those back.
                    bool partnerScreen = cur != null && cur.name.Contains("(coop partner)");
                    if (!partnerScreen && (cur == null || cur.name.Replace(" (Instance)", "") != mat.Replace(" (Instance)", "")))
                    {
                        Material found = PartnerView.FindMaterial(mat);
                        if (found != null) t.R.sharedMaterial = found;
                    }
                }
                if ((x & XLight) != 0 && t.L != null && Finite(lI) && Finite(lC)) { t.L.enabled = lOn; t.L.intensity = lI; t.L.color = lC; }
                if ((x & XParticle) != 0 && t.PS != null && (t.PS.transform.position.magnitude <= 25f || VisualCopy.InLiveScreen(t.PS.transform)))
                {
                    if (emit && !t.PS.isEmitting) t.PS.Play(false);
                    else if (!emit && t.PS.isEmitting) t.PS.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                }
            }
        }

        // Parts we hid on purpose in the copy (the off-stage screen rig) stay hidden.
        private static bool IsHiddenOffStage(Renderer r) => (r.transform.position.magnitude > 25f || r.bounds.center.magnitude > 25f) && !VisualCopy.InLiveScreen(r.transform);

        // The copy's screen rig sits exactly on top of our own one, so anything of it that ends up off-stage
        // (moved there by a synced pose, or switched on by a synced active state) would show on OUR slot screen.
        // Sweep the whole copy a few times a second and keep every off-stage piece switched off.
        private float _nextSweep;
        private GameObject _sweptHalf;
        private Renderer[] _sweepR;
        private UnityEngine.UI.Graphic[] _sweepG;
        private bool[] _liveR, _liveG; // InLiveScreen walks the parents: work it out once per build
        private bool _sweepLogged;

        private void LateUpdate()
        {
            GameObject half = RoomLayout.PartnerHalf;
            if (half == null || Time.unscaledTime < _nextSweep) return;
            _nextSweep = Time.unscaledTime + 0.1f;
            if (half != _sweptHalf)
            {
                _sweptHalf = half;
                _sweepR = half.GetComponentsInChildren<Renderer>(true);
                _sweepG = half.GetComponentsInChildren<UnityEngine.UI.Graphic>(true);
                _liveR = new bool[_sweepR.Length]; _liveG = new bool[_sweepG.Length];
                for (int i = 0; i < _sweepR.Length; i++) _liveR[i] = _sweepR[i] != null && VisualCopy.InLiveScreen(_sweepR[i].transform);
                for (int i = 0; i < _sweepG.Length; i++) _liveG[i] = _sweepG[i] != null && VisualCopy.InLiveScreen(_sweepG[i].transform);
            }
            int n = 0;
            for (int i = 0; i < _sweepR.Length; i++)
            {
                var r = _sweepR[i];
                if (r == null || !r.enabled || _liveR[i]) continue;
                if (r.transform.position.magnitude > 25f || r.bounds.center.magnitude > 25f) { r.enabled = false; n++; if (!_sweepLogged) Plugin.Log.LogInfo("StationSync: hid off-stage copy piece " + r.name); }
            }
            for (int i = 0; i < _sweepG.Length; i++)
            {
                var g = _sweepG[i];
                if (g != null && g.enabled && !_liveG[i] && g.transform.position.magnitude > 25f) { g.enabled = false; n++; if (!_sweepLogged) Plugin.Log.LogInfo("StationSync: hid off-stage copy graphic " + g.name); }
            }
            if (n > 0) _sweepLogged = true;
        }
    }
}
