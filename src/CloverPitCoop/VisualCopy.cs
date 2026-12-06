using System;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>Helpers that turn a cloned piece of the room into a look-only prop.</summary>
    internal static class VisualCopy
    {
        private static readonly System.Reflection.Assembly GameAssembly = typeof(GameplayMaster).Assembly;

        /// <summary>
        /// Removes every game script, rigidbody and sound source from a (still inactive) copy, and puts
        /// its colliders on Ignore Raycast so the game's click/aim raycasts can never land on it.
        /// Colliders are turned off: players sit at fixed spots and must not be able to click the partner's things.
        /// </summary>
        public static void MakeInert(GameObject root, bool screens = true, bool solids = true)
        {
            int removed = 0;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                Type t = mb.GetType();
                bool isGameScript = t.Assembly == GameAssembly || t.Assembly.GetName().Name == "Assembly-CSharp-firstpass";
                if (!isGameScript) continue; // keep UI / TextMeshPro so text still renders
                UnityEngine.Object.DestroyImmediate(mb);
                removed++;
            }
            foreach (var rb in root.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(rb);
            foreach (var a in root.GetComponentsInChildren<AudioSource>(true)) a.enabled = false;

            // Copied particle effects (sparks, confetti, glow...) must not play on their own. On the partner half they
            // are stopped and then started/stopped by StationSync when the partner's own effects play; elsewhere
            // (or with particle sync off) they're switched off for good.
            bool driven = screens && Plugin.Cfg.sync.syncParticles;
            foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (driven)
                {
                    var main = ps.main;
                    main.playOnAwake = false;
                    ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                    continue;
                }
                var em = ps.emission;
                em.enabled = false;
                var psr = ps.GetComponent<ParticleSystemRenderer>();
                if (psr != null) psr.enabled = false;
            }

            if (screens)
            {
                // The partner's real poses arrive over the network (StationSync); local animators would fight them.
                foreach (var b in root.GetComponentsInChildren<Behaviour>(true)) if (b != null && b.GetType().Name == "Animator") b.enabled = false;

            // Copied cameras (e.g. the slot machine's screen camera) would draw into the same screen texture as ours.
            // Each gets its own texture (the partner's streamed screen is drawn into it) and is switched off.
            // The copied off-stage screen rig (symbols at x ~ 48) is hidden: it sits exactly on top of our own rig,
            // so our screen camera would otherwise see both sets of symbols.
            var remap = new System.Collections.Generic.Dictionary<Texture, Texture>();
            PartnerScreens.Clear();
            foreach (var cam in root.GetComponentsInChildren<Camera>(true))
            {
                RenderTexture old = cam.targetTexture;
                cam.enabled = false;
                if (old == null || remap.ContainsKey(old)) continue;
                var fresh = new RenderTexture(old.descriptor) { name = old.name + " (coop partner)", filterMode = old.filterMode, wrapMode = old.wrapMode };
                remap[old] = fresh;
                cam.targetTexture = fresh;
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = fresh;
                GL.Clear(true, true, Color.black);
                RenderTexture.active = prev;
                if (Plugin.Cfg.sync.rebuildPartnerScreen) MakeLiveScreen(cam);
            }
            foreach (var kv in remap) PartnerScreens[kv.Key] = (RenderTexture)kv.Value;
            if (LiveScreenRigs.Count > 0) HideScreenLayerFromOtherCameras();
            int offStage = 0;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                if ((r.bounds.center.magnitude > 25f || r.transform.position.magnitude > 25f) && !InLiveScreen(r.transform)) { r.enabled = false; offStage++; }
            foreach (var g in root.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
                if (g.transform.position.magnitude > 25f && !InLiveScreen(g.transform)) { g.enabled = false; offStage++; }
            foreach (var t in root.GetComponentsInChildren<TMPro.TMP_Text>(true))
                if (t.transform.position.magnitude > 25f && !InLiveScreen(t.transform)) { t.enabled = false; offStage++; }
            Plugin.Log.LogInfo($"VisualCopy: hid {offStage} off-stage pieces (copied screen rigs).");
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    foreach (string prop in m.GetTexturePropertyNames())
                    {
                        Texture tex = m.GetTexture(prop);
                        if (!(tex is RenderTexture)) continue;
                        if (!changed) { mats = (Material[])mats.Clone(); changed = true; }
                        if (mats[i] == m) mats[i] = new Material(m) { name = m.name + " (coop partner)" };
                        mats[i].SetTexture(prop, remap.TryGetValue(tex, out var t) ? t : Texture2D.blackTexture);
                    }
                }
                if (changed) r.sharedMaterials = mats;
            }
            foreach (var raw in root.GetComponentsInChildren<UnityEngine.UI.RawImage>(true))
                if (raw.texture is RenderTexture) raw.texture = remap.TryGetValue(raw.texture, out var t) ? t : Texture2D.blackTexture;
            }

            // Highlight outlines are extra materials the game adds at runtime; a copy made while something
            // was highlighted would keep them forever.
            int outlines = 0;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                var kept = new System.Collections.Generic.List<Material>(mats.Length);
                foreach (var m in mats)
                {
                    bool isOutline = m != null && (m.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0
                        || (m.shader != null && m.shader.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0));
                    if (isOutline) outlines++; else kept.Add(m);
                }
                // Never strip a renderer bare: some props (e.g. the telephone) use a toon shader with "Outline" in its name.
                if (kept.Count != mats.Length && kept.Count > 0) r.sharedMaterials = kept.ToArray();
                else if (kept.Count == 0) outlines -= mats.Length;
            }

            // The partner's half must stay solid (players can walk), but the game's click raycasts must never land on it.
            // Each solid collider is rebuilt on a child object on the Ignore Raycast layer, so the mesh keeps its own
            // layer (which the game camera draws). Triggers are simply turned off.
            int solid = 0;
            int solidLayer = SolidLayer();
            foreach (var c in root.GetComponentsInChildren<Collider>(true))
            {
                if (c == null) continue;
                bool wasSolid = c.enabled && !c.isTrigger;
                c.enabled = false;
                if (!solids || !wasSolid || !Plugin.Cfg.sync.partnerHalfIsSolid) continue;
                if (CloneCollider(c, solidLayer)) solid++;
            }
            Plugin.Log.LogInfo($"VisualCopy: stripped {removed} game scripts and {outlines} outline materials and kept {solid} solid colliders on {root.name}.");
        }

        private const int IgnoreRaycastLayer = 2;

        /// <summary>Ignore Raycast, unless the game stopped that layer from hitting the player (then the original layer is kept).</summary>
        private static int SolidLayer()
        {
            int playerLayer = 0;
            try { var pl = PlayerScript.instanceP1; if (pl != null) playerLayer = pl.gameObject.layer; } catch { }
            return Physics.GetIgnoreLayerCollision(playerLayer, IgnoreRaycastLayer) ? -1 : IgnoreRaycastLayer;
        }

        private static bool CloneCollider(Collider c, int layer)
        {
            var go = new GameObject("§coopsolid");
            go.layer = layer >= 0 ? layer : c.gameObject.layer;
            go.transform.SetParent(c.transform, false);
            Collider n = null;
            switch (c)
            {
                case BoxCollider b: { var x = go.AddComponent<BoxCollider>(); x.center = b.center; x.size = b.size; n = x; break; }
                case SphereCollider sp: { var x = go.AddComponent<SphereCollider>(); x.center = sp.center; x.radius = sp.radius; n = x; break; }
                case CapsuleCollider cp: { var x = go.AddComponent<CapsuleCollider>(); x.center = cp.center; x.radius = cp.radius; x.height = cp.height; x.direction = cp.direction; n = x; break; }
                case MeshCollider m:
                    {
                        if (m.sharedMesh == null) break;
                        var x = go.AddComponent<MeshCollider>(); x.sharedMesh = m.sharedMesh; x.convex = m.convex; n = x; break;
                    }
            }
            if (n == null) { UnityEngine.Object.DestroyImmediate(go); return false; }
            n.sharedMaterial = c.sharedMaterial;
            return true;
        }

        /// <summary>Our screen texture -> the partner copy's texture (filled by the partner's streamed frames).</summary>
        public static readonly System.Collections.Generic.Dictionary<Texture, RenderTexture> PartnerScreens = new System.Collections.Generic.Dictionary<Texture, RenderTexture>();

        // ------------------------------------------------------------------ partner's screen, drawn here

        // The copied screen rig (camera + symbols + texts) is kept running: StationSync already moves its symbols,
        // swaps its texts and switches its pieces like the partner's, so its camera draws the partner's screen on
        // this PC. Nothing but a few changed values crosses the network, instead of a JPEG per frame.
        // The rig sits on a layer of its own that only its camera sees, and every other camera skips that layer,
        // so it can't show up on our own slot screen (the two rigs are side by side, off-stage).
        public static readonly System.Collections.Generic.HashSet<Transform> LiveScreenRigs = new System.Collections.Generic.HashSet<Transform>();
        private static int _screenLayer = -2;

        public static int ScreenLayer
        {
            get
            {
                if (_screenLayer != -2) return _screenLayer;
                _screenLayer = -1;
                for (int i = 31; i >= 8; i--) if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) { _screenLayer = i; break; }
                if (_screenLayer < 0) Plugin.Log.LogWarning("VisualCopy: no free layer for the partner's screen; it stays blank.");
                return _screenLayer;
            }
        }

        public static bool InLiveScreen(Transform t)
        {
            if (LiveScreenRigs.Count == 0) return false;
            for (; t != null; t = t.parent) if (LiveScreenRigs.Contains(t)) return true;
            return false;
        }

        private static void MakeLiveScreen(Camera cam)
        {
            int layer = ScreenLayer;
            if (layer < 0) return;
            LiveScreenRigs.RemoveWhere(x => x == null);
            Transform rig = cam.transform;
            foreach (var t in rig.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            cam.cullingMask = 1 << layer;
            foreach (var c in rig.GetComponentsInChildren<Canvas>(true))
                if (c.renderMode != RenderMode.WorldSpace) { c.renderMode = RenderMode.ScreenSpaceCamera; c.worldCamera = cam; }
            foreach (var l in rig.GetComponentsInChildren<Light>(true)) l.cullingMask = 1 << layer;
            cam.enabled = true;
            LiveScreenRigs.Add(rig);
            Plugin.Log.LogInfo($"VisualCopy: partner screen '{cam.name}' is drawn here (layer {layer}).");
        }

        /// <summary>Every camera except the partner's screen rigs leaves the screen layer out.</summary>
        public static void HideScreenLayerFromOtherCameras()
        {
            int layer = ScreenLayer;
            if (layer < 0) return;
            foreach (var cam in Resources.FindObjectsOfTypeAll<Camera>())
                if (cam != null && !InLiveScreen(cam.transform)) cam.cullingMask &= ~(1 << layer);
            foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                if (l != null && !InLiveScreen(l.transform)) l.cullingMask &= ~(1 << layer);
        }

        /// <summary>Deletes charm objects (anything carrying a PowerupScript) from a copy, before its scripts are stripped.</summary>
        public static void RemoveCharms(GameObject root)
        {
            int n = 0;
            foreach (var p in root.GetComponentsInChildren<PowerupScript>(true))
            {
                if (p == null) continue;
                UnityEngine.Object.DestroyImmediate(p.gameObject);
                n++;
            }
            Plugin.Log.LogInfo($"VisualCopy: removed {n} copied charms.");
        }

        public static void HideDynamicUi(Transform root, System.Collections.Generic.List<Transform> keep)
        {
            bool Kept(Transform t)
            {
                foreach (var k in keep) if (k != null && t.IsChildOf(k)) return true;
                return false;
            }
            int hidden = 0;
            foreach (var canvas in root.GetComponentsInChildren<Canvas>(true))
                if (!Kept(canvas.transform)) { canvas.enabled = false; hidden++; }
            foreach (var tmp in root.GetComponentsInChildren<TMPro.TMP_Text>(true))
                if (!Kept(tmp.transform)) { tmp.enabled = false; var r = tmp.GetComponent<Renderer>(); if (r != null) r.enabled = false; hidden++; }
            foreach (var tm in root.GetComponentsInChildren<TextMesh>(true))
                if (!Kept(tm.transform)) { var r = tm.GetComponent<Renderer>(); if (r != null) r.enabled = false; hidden++; }
            Plugin.Log.LogInfo($"VisualCopy: hid {hidden} runtime-filled texts/canvases on the partner side.");
        }

        private static void FlipX(Transform t)
        {
            Vector3 s = t.localScale;
            s.x = -s.x;
            t.localScale = s;
        }
    }
}
