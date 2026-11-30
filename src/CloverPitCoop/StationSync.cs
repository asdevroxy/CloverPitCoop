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

        private const float Interval = 1f / 12f;
        private const byte FPose = 1, FActive = 2, FText = 4, FRenderer = 8, FDefine = 16;

        // ------------------------------------------------------------------ sending (our props)

        private class Node
        {
            public int Id, Prop;
            public string Path;
            public Transform T, Parent;
            public TMP_Text Text;
            public Renderer R;
            public bool Defined, Known;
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

        private void BuildNodes()
        {
            _nodes.Clear();
            _builtFor = RoomLayout.BuildId;
            var skip = new HashSet<Transform>();
            foreach (var p in PowerupScript.all)
                if (p != null) { skip.Add(p.transform); if (p.meshHolder != null) skip.Add(p.meshHolder.transform); }

            for (int i = 0; i < RoomLayout.PropCount; i++)
            {
                var (copy, src, perChild) = RoomLayout.GetProp(i);
                if (src == null) continue;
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
                Text = t.GetComponent<TMP_Text>(), R = t.GetComponent<Renderer>(),
            };
            if (skipPose) n.Scale = new Vector3(float.NaN, 0, 0); // marker: this child is placed by the layout, don't send its pose
            _nodes.Add(n);
            for (int c = 0; c < t.childCount; c++)
                Walk(t.GetChild(c), prop, path + "/" + Seg(t, t.GetChild(c)), false, skip);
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

        private void Update()
        {
            if (S == null || !S.IsLinked) return;
            if (RoomLayout.BuildId != _builtFor && RoomLayout.PropCount > 0 && CoopSession.LocalInRun)
            {
                BuildNodes();
                ResolveTargets();
                RequestAll(); // our copy is new too: ask the partner for their full state
            }
            if (Time.unscaledTime < _next || !CoopSession.LocalInRun || _nodes.Count == 0) return;
            _next = Time.unscaledTime + Interval;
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
                bool ren = n.R != null && n.R.enabled;
                if (n.R != null && (!n.Known || ren != n.REnabled)) f |= FRenderer;
                if (f == 0) continue;

                if (ms == null) { (ms, w) = Msg.Begin(MsgType.StationState); countPos = ms.Position; w.Write(0); }
                w.Write(n.Id);
                w.Write(f);
                if ((f & FDefine) != 0) { w.Write(n.Prop); w.Write(n.Path); n.Defined = true; }
                if ((f & FPose) != 0) { w.Write(lp); w.Write(lr); w.Write(ls); if (!IsPoseMarked(n)) { n.Pos = lp; n.Rot = lr; n.Scale = ls; } }
                if ((f & FActive) != 0) { w.Write(active); n.Active = active; }
                if ((f & FText) != 0) { w.Write(text ?? ""); n.TextValue = text; }
                if ((f & FRenderer) != 0) { w.Write(ren); n.REnabled = ren; }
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
            t.T = null; t.Text = null; t.R = null;
            if (t.Prop < 0 || t.Prop >= RoomLayout.PropCount) return;
            Transform cur = RoomLayout.GetProp(t.Prop).copy;
            if (cur == null) return;
            foreach (string seg in t.Path.Split('/'))
            {
                string name = seg; int k = 0;
                int hash = seg.LastIndexOf('#');
                if (hash > 0 && int.TryParse(seg.Substring(hash + 1), out int kk)) { name = seg.Substring(0, hash); k = kk; }
                Transform next = null;
                for (int i = 0; i < cur.childCount; i++)
                {
                    Transform c = cur.GetChild(i);
                    if (c.name != name) continue;
                    if (k-- == 0) { next = c; break; }
                }
                if (next == null) return;
                cur = next;
            }
            t.T = cur;
            t.Text = cur.GetComponent<TMP_Text>();
            t.R = cur.GetComponent<Renderer>();
        }

        public void Receive(BinaryReader r)
        {
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int id = r.ReadInt32();
                byte f = r.ReadByte();
                if (!_targets.TryGetValue(id, out var t)) { t = new Target { Prop = -1, Path = "" }; _targets[id] = t; }
                if ((f & FDefine) != 0) { t.Prop = r.ReadInt32(); t.Path = r.ReadString(); Resolve(t); }
                Vector3 p = default, s = default; Quaternion q = default; bool act = false, ren = false; string text = null;
                if ((f & FPose) != 0) { p = r.ReadVector3(); q = r.ReadQuaternion(); s = r.ReadVector3(); }
                if ((f & FActive) != 0) act = r.ReadBoolean();
                if ((f & FText) != 0) text = r.ReadString();
                if ((f & FRenderer) != 0) ren = r.ReadBoolean();
                if (t.T == null) continue;
                if ((f & FPose) != 0) { t.T.localPosition = p; t.T.localRotation = q; t.T.localScale = s; }
                if ((f & FActive) != 0 && t.T.gameObject.activeSelf != act) t.T.gameObject.SetActive(act);
                if ((f & FText) != 0 && t.Text != null) t.Text.text = text;
                if ((f & FRenderer) != 0 && t.R != null && !IsHiddenOffStage(t.R)) t.R.enabled = ren;
            }
        }

        // Parts we hid on purpose in the copy (the off-stage screen rig) stay hidden.
        private static bool IsHiddenOffStage(Renderer r) => r.transform.position.magnitude > 25f;
    }
}
