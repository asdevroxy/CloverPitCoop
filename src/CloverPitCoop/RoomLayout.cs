using System;
using System.Collections.Generic;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// Milestone 1: widens the vanilla room into two halves.
    ///
    /// The vanilla room spans x = -4..4. We keep the local player's half exactly where the game put it
    /// (so every camera anchor and script keeps working) and add a mirrored copy on the right, x = 4..12.
    /// The right side wall is pushed out to x = 12, and the shared things that used to hang on it
    /// (ATM, clover ticket machine, reward box, deadline monitor) move to the back wall at the seam (x = 4).
    ///
    /// The partner half is visual only: every game script is stripped from it before it wakes,
    /// so nothing in it can be used and no game singleton gets overwritten.
    /// </summary>
    internal static class RoomLayout
    {
        public const float HalfWidth = 4f;          // vanilla side walls sit at x = -4 and x = +4
        public const float SeamX = HalfWidth;        // middle of the widened room
        public const float MirrorPlaneX = SeamX;     // partner half = reflection of ours about this plane

        // The partner half is built from two kinds of copies:
        //  * the room shell (walls, floor, beams, pipes) is copied as a true mirror image, which is fine because it has no text;
        //  * every prop is copied UNflipped and only moved, so text, the 666 floppy, posters etc. read normally.
        private const string ShellPart = "STATIC";

        // Props on the back/front walls or free-standing: each piece is shifted so its centre lands on the reflected spot.
        private static readonly string[] FrontBackProps =
        {
            "Light", "Fan", "Grata", "SLOT TABLE", "Item Organizer", "Store",
            "Terminal Table (Old Magazine Table)", "Terminal", "TrashBin", "Poster Rarity",
            "Run Modifiers - Cards / Altar / Deck Box",
            "Reward Box", // each player has their own reward box and door key
        };

        // Groups whose pieces are shifted one by one, so their layout is mirrored (slot machine and shelf swap ends of the desk).
        private static readonly string[] OnSlotMachine = { "Toy Phone", "Deck Box & Altar" };
        // The desk and everything on or around it (machine, shelf, charm spots, skeleton spots, bin, altar) move as ONE
        // block by the desk's shift, so the partner's desk is an exact copy of theirs and every charm spot on it
        // (shelf, desk top, the wall beside the shelf) lands exactly where it is for them.
        private static readonly string[] RigidDesk = { "SLOT TABLE", "Item Organizer", "TrashBin" };
        private static float? _deskShift;
        private static float DeskShift()
        {
            if (_deskShift.HasValue) return _deskShift.Value;
            Transform desk = FindPath("SLOT TABLE/Desk", quiet: true);
            Vector3 c = desk != null ? VisualCenter(desk) : Vector3.zero;
            _deskShift = Reflect(c).x - c.x;
            return _deskShift.Value;
        }
        private static readonly string[] PerChildProps = { "SLOT TABLE", "Store", "Item Organizer", "Run Modifiers - Cards / Altar / Deck Box" };
        // (The altar/deck box group also holds the crane pack far up near the ceiling, so its pieces must move one by one.)

        // Props on the left side wall: turned 180 degrees around their centre so they hang on the far right wall.
        private static readonly string[] SideWallProps = { "Porta", "Telephone", "Poster Symbols", "Poster Patterns" };

        // Text/picture pieces inside the shell that must not be mirrored. Side-wall ones are turned, the rest shifted.
        private static readonly string[] ShellFrontBackText = { "Decorazioni Muro/Label Lucky Charms", "Decorazioni Muro/Giant Number", "Decorazioni Varie/Real? Text", "Mesh__RaccoinQuad" };
        private static readonly string[] ShellSideWallText = { "Decorazioni Muro/Thin One Text" };

        // Loose shell decorations that sit on a prop: path in the shell, and which prop's shift they take.
        private static readonly (string path, string follow)[] ShellLooseDecor =
        {
            ("MOVABLE DECORATIONS/Mov Decor Holder 0/Decorazioni", "desk"),
            ("MOVABLE DECORATIONS/Mov Decor Holder 1/Decorazioni", "desk"),
            ("MOVABLE DECORATIONS/Mov Decor Holder 0/Charms table", "Store/Store Table Holder"),
            ("MOVABLE DECORATIONS/Mov Decor Holder 1/Charms table", "Store/Store Table Holder"),
        };
        private static readonly Dictionary<Transform, string> _fixedShift = new Dictionary<Transform, string>();

        private static float FollowShift(string follow)
        {
            if (follow == "desk") return DeskShift();
            Transform t = FindPath(follow, quiet: true);
            if (t == null) return DeskShift();
            Vector3 c = ChildCenter(t);
            return Reflect(c).x - c.x;
        }

        // Shell pieces not shown on the partner side at all: the wall-decoration mesh has graffiti baked in that would read
        // backwards, and these two sit on the vanilla right wall, which is now the middle of the room.
        private static readonly string[] ShellHidden =
        {
            "Walls/Mesh_SideWalls", "Walls/Coop_SideWallsScaler", "Decorazioni Muro/Mesh_Walldecorations",
            "Decorazioni Muro/Telecamera", "Decorazioni Muro/Golden Toilet Sticker",
        };

        // Hidden on BOTH sides: loose cables left hanging in the middle once the right wall is gone.
        private static readonly string[] CablesToHide =
        {
            "Reward Box/Mesh_rewardBoxCables", "Reward Box/Cable MaskAtm", "Reward Box/Cable MaskAtm (1)", "Reward Box/Cable MaskAtm (2)",
        };

        // The floor junction boxes + wires are part of the grate's skinned mesh, driven by bones B1/B2. Hiding a bone
        // does nothing to the mesh, so the bones are scaled to zero, which collapses those parts of the mesh.
        private static readonly string[] BonesToCollapse = { "Grata/Mesh_Grata/Grata/B1", "Grata/Mesh_Grata/Grata/B2" };

        public static GameObject PartnerHalf { get; private set; }

        private static readonly List<(Transform copy, Transform src, bool sideWall, bool perChild)> _props = new List<(Transform, Transform, bool, bool)>();

        private static Transform _room;
        private static readonly Dictionary<Transform, Pose> _vanillaPoses = new Dictionary<Transform, Pose>();
        private static readonly Dictionary<Transform, Vector3> _vanillaScales = new Dictionary<Transform, Vector3>();
        private static Transform _sideWallsScaler;

        /// <summary>Goes up every time the room (and the partner copy) is rebuilt.</summary>
        public static int BuildId { get; private set; }

        /// <summary>Our prop i and its partner copy i (same order on both PCs).</summary>
        public static int PropCount => _props.Count;
        public static (Transform copy, Transform src, bool perChild) GetProp(int i) => (_props[i].copy, _props[i].src, _props[i].perChild);

        public static void Build()
        {
            BuildId++;
            _vanillaPoses.Clear();
            _vanillaScales.Clear();
            _sideWallsScaler = null;
            PartnerHalf = null;
            _deskShift = null;
            _props.Clear();
            _fixedShift.Clear();
            _mirrored.Clear();
            _shiftAnchors.Clear();
            _hiddenOwn.RemoveWhere(r => r == null);
            _partnerSurgery = null;
            _partnerSurgeryRenderers.Clear();
            _partnerSurgeryShown = null;

            GameObject roomGo = GameObject.Find("Room");
            if (roomGo == null)
            {
                Plugin.Log.LogWarning("RoomLayout: no 'Room' object in this scene, skipping.");
                return;
            }
            _room = roomGo.transform;

            ApplyPerPlayer();     // our own stuff first, so the partner copy picks up the new spots
            BuildPartnerHalf();
            WidenSideWalls();
            ApplyShared();
            Plugin.Log.LogInfo("RoomLayout: room widened, partner half built, shared objects moved.");
        }

        /// <summary>Re-applies every config-driven position and rebuilds the partner copy to match.</summary>
        public static void Reapply()
        {
            if (_room == null) return;
            try
            {
                ApplyPerPlayer();
                // The partner copy is never re-copied (the live room now holds charms and UI the game spawned);
                // its pieces are just re-placed from the current positions of ours.
                _shiftAnchors.Clear();
                foreach (var p in _props) PlaceProp(p.copy, p.src, p.sideWall, p.perChild);
                ApplyShared();
                Plugin.Log.LogInfo("RoomLayout: layout re-applied from config.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("RoomLayout.Reapply failed: " + e);
            }
        }

        // ---------------------------------------------------------------- partner half

        private static void BuildPartnerHalf()
        {
            HideOwnStuff();

            // Build under an inactive holder so Awake/OnEnable never run on the copies.
            var holder = new GameObject("Coop_PartnerHalf");
            holder.SetActive(false);
            holder.transform.SetParent(_room, false);

            // Shell: true mirror image about x = MirrorPlaneX  (x' = 2*MirrorPlaneX - x).
            var mirror = new GameObject("MirroredShell").transform;
            mirror.SetParent(holder.transform, false);
            mirror.localPosition = new Vector3(2f * MirrorPlaneX, 0f, 0f);
            mirror.localScale = new Vector3(-1f, 1f, 1f);

            var props = new GameObject("Props").transform;
            props.SetParent(holder.transform, false);

            var keepText = new List<Transform>();
            Transform shellSrc = FindPath(ShellPart);
            if (shellSrc != null)
            {
                Transform shell = Copy(shellSrc, mirror);
                foreach (string p in ShellHidden) SetActiveIfFound(shell, p, false);

                // Pull text pieces out of the mirror and place them as unflipped props instead.
                foreach (string p in ShellFrontBackText) keepText.Add(CopyAsProp(FindPath(p, shellSrc), props, sideWall: false, perChild: false));
                foreach (string p in ShellSideWallText) keepText.Add(CopyAsProp(FindPath(p, shellSrc), props, sideWall: true, perChild: false));
                foreach (string p in ShellFrontBackText) SetActiveIfFound(shell, p, false);

                // Papers and post-its lying on the desk/shelf and on the shop table belong to those pieces, not to the
                // walls: they move with them (the desk as one block, the shop table by its own shift) instead of
                // being mirrored with the shell.
                foreach (var (path, follow) in ShellLooseDecor)
                {
                    Transform src = FindPath(path, shellSrc, quiet: true);
                    if (src == null) continue;
                    _fixedShift[src] = follow;
                    Transform c = CopyAsProp(src, props, sideWall: false, perChild: false);
                    if (c != null) c.gameObject.SetActive(src.gameObject.activeInHierarchy);
                    SetActiveIfFound(shell, path, false);
                }
                foreach (string p in ShellSideWallText) SetActiveIfFound(shell, p, false);
            }

            // Our charms' models (meshHolders) sit inside the shop capsules, shelf and drawers without their
            // PowerupScript, so they'd be copied too. Tag them for the copy, then delete the tagged copies.
            const string Tag = "\u00a7coopcharm";
            var tagged = new List<(GameObject go, string name)>();
            foreach (var pw in PowerupScript.all)
                if (pw != null && pw.meshHolder != null) { tagged.Add((pw.meshHolder, pw.meshHolder.name)); pw.meshHolder.name += Tag; }
            // The slot's side prompts (control hints that slide out beside the screen) are only for the player at
            // that machine; on the partner's copy they showed up as a black bar. Same trick: tag, copy, delete.
            if (SlotSideUIScript.instance != null)
            {
                foreach (var rt in new[] { SlotSideUIScript.instance.leftPromptHolder, SlotSideUIScript.instance.rightPromptHolder })
                    if (rt != null) { tagged.Add((rt.gameObject, rt.gameObject.name)); rt.gameObject.name += Tag; }
            }
            try
            {
                foreach (string name in FrontBackProps) CopyAsProp(FindPath(name), props, sideWall: false, perChild: Array.IndexOf(PerChildProps, name) >= 0);
                foreach (string name in SideWallProps) CopyAsProp(FindPath(name), props, sideWall: true, perChild: false);
                // The partner's DLC surgery machine sits on the back wall like the terminal. Its renderers start as
                // the game left them (we may have hidden our own), and UpdatePartnerSurgery decides if it shows.
                Transform surgerySrc = FindPath("Surgery Machine", quiet: true);
                if (surgerySrc != null)
                {
                    _partnerSurgery = CopyAsProp(surgerySrc, props, sideWall: false, perChild: false);
                    var srcR = surgerySrc.GetComponentsInChildren<Renderer>(true);
                    var cpyR = _partnerSurgery.GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < cpyR.Length && i < srcR.Length; i++)
                        if (srcR[i].enabled || _hiddenOwn.Contains(srcR[i])) _partnerSurgeryRenderers.Add(cpyR[i]);
                    foreach (var r in cpyR) r.enabled = false;
                    foreach (var c in _partnerSurgery.GetComponentsInChildren<Canvas>(true)) c.enabled = false;
                }
                // The toilet is copied as a true mirror image (no text on it), so the partner's faces ours.
                CopyMirrored(FindPath("WC"), mirror);
            }
            finally
            {
                foreach (var (go, name) in tagged) if (go != null) go.name = name;
            }
            int stale = 0;
            foreach (var t in props.GetComponentsInChildren<Transform>(true))
                if (t != null && t.name.EndsWith(Tag)) { UnityEngine.Object.DestroyImmediate(t.gameObject); stale++; }
            Plugin.Log.LogInfo($"RoomLayout: removed {stale} copies of our own charm models and local-only UI from the partner half.");

            foreach (string p in CablesToHide) SetActiveIfFound(props, p, false);
            CollapseBones(props);
            if (Plugin.Cfg.general.rebuildGameMeshes)
                try { AddPartnerWallDecorations(props); } catch (Exception e) { Plugin.Log.LogWarning("RoomLayout: partner wall decorations failed: " + e.Message); }

            VisualCopy.RemoveCharms(holder);   // our equipped/shop charms must not appear on the partner side
            VisualCopy.MakeInert(holder);

            holder.SetActive(true);
            TrimGrate(FindPath("Grata", quiet: true));
            foreach (var p in _props) if (p.src != null && p.src.name == "Grata") TrimGrate(p.copy);
            FixPartnerPhone(holder.transform);
            PartnerHalf = holder;
        }

        /// <summary>
        /// The phone's script hides its mesh during the intro and swaps handset/no-handset meshes; the copy has no
        /// script, so force the "handset on the hook" look and log what renders, for diagnosing.
        /// </summary>
        private static void FixPartnerPhone(Transform holder)
        {
            Transform phone = null;
            foreach (var t in holder.GetComponentsInChildren<Transform>(true)) if (t.name == "Telephone") { phone = t; break; }
            if (phone == null) { Plugin.Log.LogWarning("RoomLayout: partner telephone copy not found."); return; }
            SetActiveIfFound(phone, "Meshes Holder", true);
            SetActiveIfFound(phone, "Meshes Holder/Scaler", true);
            SetActiveIfFound(phone, "Meshes Holder/Scaler/With Cornetta", true);
            SetActiveIfFound(phone, "Meshes Holder/Scaler/Without Cornetta", false);
            SetActiveIfFound(phone, "Meshes Holder/Effects Holder", false);
            foreach (var r in phone.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name != "Light Glow" && !(r is SpriteRenderer)) r.enabled = true;
                if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
                Plugin.Log.LogInfo($"RoomLayout: partner phone renderer {r.name} active={r.gameObject.activeInHierarchy} enabled={r.enabled} " +
                    $"layer={LayerMask.LayerToName(r.gameObject.layer)} bounds={r.bounds.center} mats={string.Join(",", System.Array.ConvertAll(r.sharedMaterials, m => m == null ? "null" : m.name + "/" + m.shader.name))}");
            }
        }

        // ---------------------------------------------------------------- floor junction boxes

        private static Mesh _trimmedGrate;
        private static bool _grateTried, _grateFailed;

        /// <summary>
        /// The floor grate's mesh also holds a junction box and two cables running up the vanilla right wall (now the open
        /// middle of the room). They share a bone with the grate's rails, so they can't be collapsed on their own: the mesh
        /// is read back and rebuilt without those pieces (the grate itself still skins and opens as before).
        /// </summary>
        private static void TrimGrate(Transform grata)
        {
            if (grata == null || !Plugin.Cfg.general.rebuildGameMeshes) return;
            foreach (var smr in grata.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null || smr.name != "Cube.029") continue;
                // Runtime meshes can be unloaded between scenes; rebuild it then.
                if (!_grateTried || _trimmedGrate == null)
                {
                    if (_grateTried && _trimmedGrate == null && _grateFailed) continue;
                    _grateTried = true;
                    _grateFailed = true;
                    Mesh m = MeshTools.ReadableCopy(smr.sharedMesh);
                    if (m != null)
                    {
                        if (m.bindposes == null || m.bindposes.Length != smr.bones.Length)
                        {
                            // Bind poses from the rest pose (the trapdoor is shut when the room is built).
                            var bp = new Matrix4x4[smr.bones.Length];
                            for (int i = 0; i < bp.Length; i++) bp[i] = smr.bones[i] != null ? smr.bones[i].worldToLocalMatrix * smr.transform.localToWorldMatrix : Matrix4x4.identity;
                            m.bindposes = bp;
                        }
                        _trimmedGrate = RemoveSeamPieces(m);
                        _trimmedGrate.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        _grateFailed = false;
                    }
                }
                if (_trimmedGrate != null) smr.sharedMesh = _trimmedGrate;
            }
        }

        private static Mesh RemoveSeamPieces(Mesh m)
        {
            var tris = MeshTools.Pieces(m, out int[] piece);
            Vector3[] v = m.vertices;
            var lo = new Dictionary<int, float>(); var hi = new Dictionary<int, float>();
            for (int i = 0; i < v.Length; i++)
            {
                int p = piece[i];
                lo[p] = lo.TryGetValue(p, out float a) ? Mathf.Min(a, v[i].y) : v[i].y;
                hi[p] = hi.TryGetValue(p, out float b) ? Mathf.Max(b, v[i].y) : v[i].y;
            }
            // In the grate mesh's own space, y runs across the room; the box and cables sit wholly at its far end.
            bool Junk(int p) => lo[p] > 3.3f || hi[p] < -3.3f;
            int removed = 0;
            for (int s = 0; s < tris.Length; s++)
            {
                var kept = new List<int>(tris[s].Count);
                for (int t = 0; t + 2 < tris[s].Count; t += 3)
                {
                    if (Junk(piece[tris[s][t]])) { removed++; continue; }
                    kept.Add(tris[s][t]); kept.Add(tris[s][t + 1]); kept.Add(tris[s][t + 2]);
                }
                m.SetTriangles(kept, s, false);
            }
            m.RecalculateBounds();
            Plugin.Log.LogInfo($"RoomLayout: removed {removed} triangles of floor junction box/cables from the grate.");
            return m;
        }

        // ---------------------------------------------------------------- partner wall decorations

        /// <summary>
        /// The wall-decoration mesh (pipes, conduits, boxes, graffiti) is not mirrored because the graffiti would read
        /// backwards. Instead it is split by wall: the left-wall part is turned 180 degrees onto the partner's far wall,
        /// the front/back-wall part is shifted across, so everything shows on the partner side and text reads normally.
        /// (Bits on the vanilla right wall are now in the shared middle and already shown once.)
        /// </summary>
        private static void AddPartnerWallDecorations(Transform props)
        {
            Transform src = FindPath("STATIC/Decorazioni Muro/Mesh_Walldecorations", quiet: true);
            var mf = src != null ? src.GetComponent<MeshFilter>() : null;
            var mr = src != null ? src.GetComponent<MeshRenderer>() : null;
            if (mf == null || mr == null || mf.sharedMesh == null) return;
            Mesh m = MeshTools.ReadableCopy(mf.sharedMesh);
            if (m == null) return;

            Vector3[] v = m.vertices;
            Matrix4x4 w = src.localToWorldMatrix;
            var groups = new[] { "Left", "FrontBack" };
            for (int g = 0; g < groups.Length; g++)
            {
                var part = UnityEngine.Object.Instantiate(m);
                part.name = m.name + " " + groups[g];
                bool any = false; Bounds b = default;
                for (int s = 0; s < m.subMeshCount; s++)
                {
                    int[] t = m.GetTriangles(s);
                    var kept = new List<int>(t.Length);
                    for (int i = 0; i + 2 < t.Length; i += 3)
                    {
                        Vector3 c = w.MultiplyPoint3x4((v[t[i]] + v[t[i + 1]] + v[t[i + 2]]) / 3f);
                        int grp = c.x < -HalfWidth + 0.8f ? 0 : c.x > HalfWidth - 0.8f ? -1 : 1;
                        if (grp != g) continue;
                        kept.Add(t[i]); kept.Add(t[i + 1]); kept.Add(t[i + 2]);
                        if (!any) { b = new Bounds(c, Vector3.zero); any = true; } else b.Encapsulate(c);
                    }
                    part.SetTriangles(kept, s, false);
                }
                if (!any) continue;
                part.RecalculateBounds();
                var go = new GameObject("Coop_WallDecorations_" + groups[g]);
                go.layer = src.gameObject.layer;
                go.transform.SetParent(props, false);
                go.AddComponent<MeshFilter>().sharedMesh = part;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterials = mr.sharedMaterials;
                r.shadowCastingMode = mr.shadowCastingMode;
                r.receiveShadows = mr.receiveShadows;
                go.transform.localScale = src.lossyScale;
                Vector3 centre = b.center;
                if (g == 0)
                {
                    Quaternion turn = Quaternion.Euler(0f, 180f, 0f);
                    go.transform.SetPositionAndRotation(Reflect(centre) + turn * (src.position - centre), turn * src.rotation);
                }
                else go.transform.SetPositionAndRotation(src.position + new Vector3(Reflect(centre).x - centre.x, 0f, 0f), src.rotation);
            }
            Plugin.Log.LogInfo("RoomLayout: wall decorations added to the partner side.");
        }

        /// <summary>The partner copy of one of our own transforms inside a copied prop (null if there is none).</summary>
        public static Transform CopyOf(Transform ours)
        {
            if (ours == null) return null;
            foreach (var p in _props)
            {
                if (p.src == null || p.copy == null || !ours.IsChildOf(p.src)) continue;
                var chain = new List<Transform>();
                for (Transform t = ours; t != p.src; t = t.parent) chain.Add(t);
                Transform cur = p.copy;
                for (int i = chain.Count - 1; i >= 0 && cur != null; i--)
                {
                    Transform mine = chain[i];
                    int k = 0;
                    for (int j = 0; j < mine.parent.childCount; j++) { var sib = mine.parent.GetChild(j); if (sib == mine) break; if (sib.name == mine.name) k++; }
                    Transform next = null;
                    for (int j = 0; j < cur.childCount; j++) { var c = cur.GetChild(j); if (c.name == mine.name && k-- == 0) { next = c; break; } }
                    cur = next;
                }
                if (cur != null) return cur;
            }
            return null;
        }

        private static void CollapseBones(Transform root)
        {
            foreach (string p in BonesToCollapse)
            {
                Transform bone = FindPath(p, root, quiet: true);
                if (bone == null) continue;
                bone.gameObject.SetActive(true);
                bone.localScale = Vector3.zero;
            }
        }

        /// <summary>Things in our own half that should not be visible in co-op.</summary>
        private static void HideOwnStuff()
        {
            foreach (string p in CablesToHide) SetActiveIfFound(_room, p, false);
            CollapseBones(_room);
            // The DLC surgery machine shows only for a player with the DLC on. Only renderers/colliders are turned off
            // so the game's script (which already does nothing without the DLC) stays alive.
            // The magazine stand is removed too (FISH: clutter at the front-wall seam).
            // (Read when the room is built, i.e. at the start of a run.)
            var hide = new System.Collections.Generic.List<string>();
            if (!Dlc.LocalActive) hide.Add("Surgery Machine");
            if (Plugin.Cfg.layout.hideMagazineStand) hide.Add("Magazine Stand & Magazines");
            foreach (string path in hide)
            {
                Transform t = FindPath(path);
                if (t == null) continue;
                foreach (var r in t.GetComponentsInChildren<Renderer>(true)) { if (r.enabled) _hiddenOwn.Add(r); r.enabled = false; }
                foreach (var c in t.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            }
        }

        // Renderers of ours we switched off; still counted when working out where a prop's copy goes.
        private static readonly HashSet<Renderer> _hiddenOwn = new HashSet<Renderer>();

        // The partner's surgery machine: shown only while linked to a partner who has the DLC on.
        private static Transform _partnerSurgery;
        private static readonly List<Renderer> _partnerSurgeryRenderers = new List<Renderer>();
        private static bool? _partnerSurgeryShown;

        /// <summary>Called every frame (cheap): shows or hides the partner's surgery machine.</summary>
        public static void UpdatePartnerSurgery()
        {
            if (_partnerSurgery == null) return;
            var s = CoopSession.Instance;
            bool show = s != null && s.IsLinked && s.Partner.HasDlc && !Dlc.ForcedOff;
            if (_partnerSurgeryShown == show) return;
            _partnerSurgeryShown = show;
            foreach (var r in _partnerSurgeryRenderers) if (r != null) r.enabled = show;
            // Its screen is a world-space canvas (not a Renderer): hide that too, or its text floats on the wall.
            foreach (var c in _partnerSurgery.GetComponentsInChildren<Canvas>(true)) c.enabled = show;
        }

        private static Transform Copy(Transform src, Transform parent)
        {
            // Room sits at the origin with no rotation, so copying the local pose reproduces the world pose.
            GameObject copy = UnityEngine.Object.Instantiate(src.gameObject, parent, false);
            copy.name = src.name;
            return copy.transform;
        }

        /// <summary>
        /// Copies a prop unflipped onto the partner side.
        /// Front/back-wall props are shifted so their visual centre lands on the reflected spot (keeps them facing the same way).
        /// Side-wall props are turned 180 degrees around their centre, which hangs them on the opposite wall facing in.
        /// With perChild, each direct child is shifted on its own, so e.g. the slot machine and shelf swap sides on the desk.
        /// </summary>
        private static Transform CopyAsProp(Transform src, Transform propsRoot, bool sideWall, bool perChild)
        {
            if (src == null) return null;
            Transform copy = Copy(src, propsRoot);
            _props.Add((copy, src, sideWall, perChild));
            PlaceProp(copy, src, sideWall, perChild);
            return copy;
        }

        private static readonly HashSet<Transform> _mirrored = new HashSet<Transform>();

        /// <summary>Copies a prop under the mirrored shell: the copy is our prop reflected about the middle of the room.</summary>
        private static Transform CopyMirrored(Transform src, Transform mirrorRoot)
        {
            if (src == null) return null;
            Transform copy = Copy(src, mirrorRoot);
            _mirrored.Add(copy);
            _props.Add((copy, src, false, false));
            PlaceProp(copy, src, false, false);
            return copy;
        }

        private static void PlaceProp(Transform copy, Transform src, bool sideWall, bool perChild)
        {
            if (copy == null || src == null) return;
            if (_mirrored.Contains(copy))
            {
                // Same pose as ours in room space; the mirrored parent reflects it onto the partner's half.
                copy.localPosition = src.position;
                copy.localRotation = src.rotation;
                copy.localScale = src.lossyScale;
                return;
            }
            copy.SetPositionAndRotation(src.position, src.rotation);
            copy.localScale = src.lossyScale;

            if (sideWall)
            {
                Vector3 c = VisualCenter(src);
                Vector3 target = Reflect(c);
                Quaternion turn = Quaternion.Euler(0f, 180f, 0f);
                copy.SetPositionAndRotation(target + turn * (src.position - c), turn * src.rotation);
                return;
            }

            if (_fixedShift.TryGetValue(src, out string follow))
            {
                float fs = FollowShift(follow);
                copy.position = src.position + new Vector3(fs, 0f, 0f);
                AddAnchor(src, VisualCenter(src), fs, true);
                return;
            }

            if (Array.IndexOf(RigidDesk, src.name) >= 0)
            {
                float ds = DeskShift();
                copy.position = src.position + new Vector3(ds, 0f, 0f);
                if (perChild) for (int i = 0; i < src.childCount; i++) AddAnchor(src.GetChild(i), ChildCenter(src.GetChild(i)), ds, true);
                else AddAnchor(src, VisualCenter(src), ds, false);
                return;
            }

            if (perChild && copy.childCount > 0)
            {
                for (int i = 0; i < copy.childCount; i++)
                {
                    Transform child = copy.GetChild(i);
                    Transform srcChild = src.GetChild(i);
                    Vector3 c = ChildCenter(srcChild);
                    // Things sitting on top of the slot machine (toy phone, memory-card altar) move with the machine,
                    // so they keep the same spot on it as on the partner's own machine.
                    if (Array.IndexOf(OnSlotMachine, srcChild.name) >= 0)
                    {
                        float ds = DeskShift();
                        child.position = srcChild.position + new Vector3(ds, 0f, 0f); AddAnchor(srcChild, c, ds, true); continue;
                    }
                    child.position = srcChild.position + new Vector3(Reflect(c).x - c.x, 0f, 0f);
                    AddAnchor(srcChild, c, Reflect(c).x - c.x, true);
                }
            }
            else
            {
                // The bin sits inside the desk's frame; the desk itself is copied unflipped, so the bin must move
                // with the desk (same shift) rather than to its own reflected spot, or it clips into the desk drawers.
                Transform anchor = src.name == "TrashBin" ? FindPath("SLOT TABLE/Desk", quiet: true) : null;
                Vector3 c = VisualCenter(anchor != null ? anchor : src);
                copy.position = src.position + new Vector3(Reflect(c).x - c.x, 0f, 0f);
                AddAnchor(src, VisualCenter(src), Reflect(c).x - c.x, false);
            }
        }

        /// <summary>
        /// How far along x something standing at <paramref name="p"/> in a player's own half moves when shown in the
        /// partner's half: the shift of the nearest copied front/back prop (per child where props are split).
        /// </summary>
        /// <summary>How far our slot machine moves when shown as the partner's (things on/at it move with it).</summary>
        public static float SlotMachineShift()
        {
            // Measured from where the partner's machine copy actually is, so things placed with it always line up.
            Transform slot = _room != null ? FindPath("SLOT TABLE/SlotMachine", quiet: true) : null;
            if (slot == null) return Reflect(Vector3.zero).x;
            Transform copy = CopyOf(slot);
            if (copy != null) return copy.position.x - slot.position.x;
            Vector3 c = VisualCenter(slot);
            return Reflect(c).x - c.x;
        }

        public static float PartnerShiftFor(Vector3 p)
        {
            // Uses the centres and shifts recorded when the pieces were placed, so a charm gets exactly the shift its
            // shop box / shelf / drawer got, whatever has moved or been bought since. The mirrored toilet isn't in
            // the list: it's reflected, not shifted, and it sits right beside the shop.
            // 1) The smallest piece whose visible box holds the point: a charm in a shop box, a drawer, on the shelf.
            //    Split pieces (where charms live) first, whole props only if no piece holds it.
            float shift = Reflect(p).x - p.x;
            bool found = false;
            for (int pass = 0; pass < 2 && !found; pass++)
            {
                float bestVol = float.MaxValue;
                foreach (var a in _shiftAnchors)
                {
                    if (!a.hasBox || (pass == 0 && !a.piece)) continue;
                    Bounds b = a.box;
                    b.Expand(0.1f);
                    if (!b.Contains(p)) continue;
                    float vol = b.size.x * b.size.y * b.size.z;
                    if (vol < bestVol) { bestVol = vol; shift = a.shift; found = true; }
                }
            }
            if (found) return shift;
            // 2) Otherwise the nearest split piece (shop boxes, shelf, desk parts, drawers: where charms live),
            //    then any piece at all. Whole props like the surgery machine or the fan only count as a last resort.
            for (int pass = 0; pass < 2; pass++)
            {
                float best = float.MaxValue;
                foreach (var a in _shiftAnchors)
                {
                    if (pass == 0 && !a.piece) continue;
                    float d = (a.center - p).sqrMagnitude;
                    if (d < best) { best = d; shift = a.shift; found = true; }
                }
                if (found) return shift;
            }
            return shift;
        }

        // Each shifted front/back piece as it was when placed: its visible box, centre and how far it moved.
        private static readonly List<(Bounds box, bool hasBox, Vector3 center, float shift, bool piece)> _shiftAnchors
            = new List<(Bounds, bool, Vector3, float, bool)>();

        private static void AddAnchor(Transform t, Vector3 center, float shift, bool piece)
        {
            Bounds? b = VisualBounds(t) ?? VisualBounds(t, 25f);
            _shiftAnchors.Add((b ?? default, b.HasValue, center, shift, piece));
        }

        private static readonly HashSet<Transform> _charmModels = new HashSet<Transform>();
        private static int _charmModelsFrame = -1;

        private static bool IsCharmModel(Transform t)
        {
            if (_charmModelsFrame != Time.frameCount)
            {
                _charmModelsFrame = Time.frameCount;
                _charmModels.Clear();
                foreach (var pw in PowerupScript.all)
                    if (pw != null && pw.meshHolder != null) _charmModels.Add(pw.meshHolder.transform);
            }
            for (; t != null; t = t.parent) if (_charmModels.Contains(t)) return true;
            return false;
        }

        public const int MaxRoomPathDepth = 32;

        /// <summary>
        /// Where t sits in our room as (child name, index among same-named siblings) from the room root, or null if
        /// it isn't in the room (or is inside the partner half). The partner resolves it in their own room.
        /// </summary>
        public static List<(string name, int k)> RoomPath(Transform t)
        {
            if (t == null || _room == null || !t.IsChildOf(_room) || t == _room) return null;
            if (PartnerHalf != null && t.IsChildOf(PartnerHalf.transform)) return null;
            var path = new List<(string, int)>();
            for (Transform c = t; c != _room; c = c.parent)
            {
                int k = 0;
                for (int j = 0; j < c.parent.childCount; j++) { var sib = c.parent.GetChild(j); if (sib == c) break; if (sib.name == c.name) k++; }
                path.Add((c.name, k));
                if (path.Count > MaxRoomPathDepth) return null;
            }
            path.Reverse();
            return path;
        }

        /// <summary>Our own transform at a path the partner sent (null if our room has nothing there).</summary>
        public static Transform ResolveRoomPath(List<(string name, int k)> path)
        {
            if (path == null || _room == null) return null;
            Transform cur = _room;
            foreach (var (name, k) in path)
            {
                Transform next = null; int left = k;
                for (int j = 0; j < cur.childCount; j++) { var c = cur.GetChild(j); if (c.name == name && left-- == 0) { next = c; break; } }
                if (next == null) return null;
                cur = next;
            }
            if (PartnerHalf != null && cur.IsChildOf(PartnerHalf.transform)) return null;
            return cur;
        }

        /// <summary>
        /// The partner-half spot for a pose the partner gave relative to one of their own room objects: found through
        /// our same object and its copy (or the nearest copied ancestor). False if nothing on the way is copied.
        /// </summary>
        public static bool PartnerPoseAt(List<(string name, int k)> path, Vector3 localPos, Quaternion localRot, out Vector3 pos, out Quaternion rot)
        {
            pos = default; rot = Quaternion.identity;
            Transform ours = ResolveRoomPath(path);
            if (ours == null) return false;
            for (Transform a = ours; a != null && a != _room; a = a.parent)
            {
                Transform copy = CopyOf(a);
                if (copy == null) continue;
                Vector3 lp = a.InverseTransformPoint(ours.TransformPoint(localPos));
                Quaternion lr = Quaternion.Inverse(a.rotation) * (ours.rotation * localRot);
                pos = copy.TransformPoint(lp);
                rot = copy.rotation * lr;
                return true;
            }
            return false;
        }

        public static Vector3 Reflect(Vector3 p) => new Vector3(2f * MirrorPlaneX - p.x, p.y, p.z);

        /// <summary>Centre of everything visible under t, or its pivot if nothing renders.</summary>
        /// <summary>Centre of one piece of a split prop; pieces hung far from their pivot (the crane pack) still get one.</summary>
        private static Vector3 ChildCenter(Transform t)
        {
            Vector3 c = VisualCenter(t);
            return c == t.position ? VisualCenter(t, 25f) : c;
        }

        private static Vector3 VisualCenter(Transform t, float maxDistance = 6f)
        {
            Bounds? b = VisualBounds(t, maxDistance);
            return b.HasValue ? b.Value.center : t.position;
        }

        /// <summary>Box around everything visible under t (charm models and far-off helper rigs left out), or null.</summary>
        private static Bounds? VisualBounds(Transform t, float maxDistance = 6f)
        {
            bool any = false;
            Bounds b = default;
            foreach (var r in t.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || (!r.enabled && !_hiddenOwn.Contains(r)) || !r.gameObject.activeInHierarchy) continue;
                if (IsCharmModel(r.transform)) continue; // a charm sitting in a shop box mustn't pull its centre around
                if (r.bounds.size == Vector3.zero) continue;
                // Some props keep helper rigs far away (the slot machine's screen camera sits at x = 48); ignore them.
                if ((r.bounds.center - t.position).sqrMagnitude > maxDistance * maxDistance) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return any ? b : (Bounds?)null;
        }

        private static void SetActiveIfFound(Transform root, string path, bool active)
        {
            Transform t = FindPath(path, root, quiet: true);
            if (t != null) t.gameObject.SetActive(active);
        }

        // ---------------------------------------------------------------- walls

        private static void WidenSideWalls()
        {
            Transform sideWalls = _room.Find("STATIC/Walls/Mesh_SideWalls");
            if (sideWalls == null)
            {
                Plugin.Log.LogWarning("RoomLayout: Mesh_SideWalls not found, room not widened.");
                return;
            }
            // Side walls are flat planes at x = -H and x = +H. Map x -> H + 2x so they land on -H and 3H.
            // Scaling a YZ plane along X does not stretch its texture, it only moves it.
            var scaler = new GameObject("Coop_SideWallsScaler").transform;
            scaler.SetParent(sideWalls.parent, false);
            scaler.localPosition = new Vector3(HalfWidth, 0f, 0f);
            scaler.localScale = new Vector3(2f, 1f, 1f);
            sideWalls.SetParent(scaler, false);
            _sideWallsScaler = scaler;
        }

        // ---------------------------------------------------------------- shared objects

        /// <summary>Things each player has their own of, moved off the vanilla right wall (which is now open).</summary>
        private static void ApplyPerPlayer()
        {
            CameraController cam = CameraController.instance;
            Place(FindPath("Reward Box"), Plugin.Cfg.layout.rewardBox, cam?.rewardBoxTransform);
            // Pattern multipliers depend on each player's charms, so each player has their own poster (side wall,
            // above the symbols poster); the partner's copy shows their values.
            Place(FindPath("Poster Patterns"), Plugin.Cfg.layout.patternsPoster);
            Place(FindPath("Poster Symbols"), Plugin.Cfg.layout.symbolsPoster);
            // Our toilet, with the two views the game flies to when you use it (the partner's is its mirror image).
            // If it's ever turned or moved so it reaches the middle, it slides back so it can't run into the partner's.
            Transform wc = FindPath("WC");
            Place(wc, Plugin.Cfg.layout.wc, cam?.wcPiss, cam?.wcPoop);
            KeepOffSeam(wc, Plugin.Cfg.layout.wcSeamGap, cam?.wcPiss, cam?.wcPoop);
        }

        /// <summary>
        /// The partner's copy is our mirror image, so anything of ours that reaches the middle of the room runs into
        /// its own copy. Slides the object (and its camera views) away from the middle until its nearest point is
        /// <paramref name="gap"/> short of it. Measured from what actually renders, so it holds for any yaw.
        /// </summary>
        private static void KeepOffSeam(Transform obj, float gap, params Transform[] anchors)
        {
            if (obj == null) return;
            bool any = false;
            Bounds b = default;
            foreach (var r in obj.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled || r is ParticleSystemRenderer || r.name.Contains("ToiletPaper")) continue; // the paper roll hangs on a wall
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            if (!any) return;
            float dx = (SeamX - gap) - b.max.x;
            if (dx >= 0f) return; // already clear
            obj.position += new Vector3(dx, 0f, 0f);
            foreach (var a in anchors) if (a != null) a.position += new Vector3(dx, 0f, 0f);
        }

        /// <summary>Shared things, placed in the middle of the widened room.</summary>
        private static void ApplyShared()
        {
            CameraController cam = CameraController.instance;
            if (cam == null) Plugin.Log.LogWarning("RoomLayout: CameraController not ready; camera anchors not moved.");
            var c = Plugin.Cfg.layout;

            Place(FindPath("ATM"), c.atm, cam?.ATMTransform, cam?.ATMStraightTransform);
            Place(FindPath("Deadline Monitor/Mesh_DeadlineMonitor"), c.deadlineMonitor);
            // The bonus screen is a scene root object, not part of the Room. Its hanging cables pointed at the old wall.
            Transform bonus = DeadlineBonusScreen.instance != null ? DeadlineBonusScreen.instance.transform : GameObject.Find("Deadline Bonus Screen")?.transform;
            if (bonus == null) Plugin.Log.LogWarning("RoomLayout: deadline bonus screen not found.");
            else
            {
                for (int i = 0; i < bonus.childCount; i++)
                    if (bonus.GetChild(i).name.StartsWith("Cable")) bonus.GetChild(i).gameObject.SetActive(false);
                Place(bonus, c.deadlineBonusScreen, cam?.deadlineBonusTransform);
            }
            Place(FindPath("Ticket Machine"), c.ticketMachine, cam?.cloverTicketsMachineTransform);
            // The security camera hung on the vanilla right wall, now the seam between the two reward boxes.
            Place(FindPath("STATIC/Decorazioni Muro/Telecamera"), c.securityCamera);
            // The golden toilet sticker (completion %) hung on the vanilla right wall too, so it floated in the middle.
            Place(FindPath("STATIC/Decorazioni Muro/Golden Toilet Sticker"), c.goldenToiletSticker);
        }

        /// <summary>
        /// Moves an object (and the camera anchors the game flies to when you use it) as one rigid piece:
        /// turned by the configured yaw around the object's vanilla pivot, then put at the configured position.
        /// Always computed from the vanilla pose, so re-applying never compounds.
        /// </summary>
        private static void Place(Transform obj, Placement cfg, params Transform[] anchors)
        {
            if (obj == null) return;
            Remember(obj);
            foreach (var a in anchors) if (a != null) Remember(a);

            Vector3 pivotFrom = _vanillaPoses[obj].position;
            Vector3 pivotTo = cfg.position;
            Quaternion turn = Quaternion.Euler(0f, cfg.yaw, 0f);

            Move(obj, pivotFrom, pivotTo, turn);
            if (!_vanillaScales.ContainsKey(obj)) _vanillaScales[obj] = obj.localScale;
            obj.localScale = _vanillaScales[obj] * (cfg.scale > 0f ? cfg.scale : 1f);
            foreach (var a in anchors) if (a != null) Move(a, pivotFrom, pivotTo, turn);
        }

        private static void Remember(Transform t)
        {
            if (!_vanillaPoses.ContainsKey(t)) _vanillaPoses[t] = new Pose(t.position, t.rotation);
        }

        private static void Move(Transform t, Vector3 pivotFrom, Vector3 pivotTo, Quaternion turn)
        {
            Pose v = _vanillaPoses[t];
            t.position = pivotTo + turn * (v.position - pivotFrom);
            t.rotation = turn * v.rotation;
        }

        /// <summary>Like Transform.Find, but each path segment is matched by exact child name, so names may contain '/'.</summary>
        private static Transform FindPath(string path, Transform root = null, bool quiet = false)
        {
            Transform cur = root ?? _room;
            foreach (string seg in path.Split(new[] { '/' }))
            {
                Transform next = null;
                for (int i = 0; i < cur.childCount; i++)
                    if (cur.GetChild(i).name == seg) { next = cur.GetChild(i); break; }
                if (next == null)
                {
                    // Names that themselves contain '/' (e.g. "Run Modifiers - Cards / Altar / Deck Box").
                    for (int i = 0; i < cur.childCount; i++)
                        if (cur.GetChild(i).name == path) return cur.GetChild(i);
                    if (!quiet) Plugin.Log.LogWarning($"RoomLayout: '{path}' not found.");
                    return null;
                }
                cur = next;
            }
            return cur;
        }
    }
}
