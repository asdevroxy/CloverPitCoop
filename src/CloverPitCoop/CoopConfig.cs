using System;
using System.IO;
using UnityEngine;

namespace CloverPitCoop
{
    // Every setting of the mod lives in BepInEx/config/CloverPitCoop.json. The file is rewritten with every key on
    // load, so new settings show up with their defaults; keys missing from the file keep their defaults; unknown keys
    // are ignored. Saving the file while the game runs reloads it and re-applies the room layout.
    //
    // While linked, the client plays by the host's "rules" and "layout" sections (sent over the network). They only
    // replace the in-memory settings: the client's own file is never touched, and its own values come back on disconnect.

    [Serializable]
    internal class Placement
    {
        public Vector3 position;
        public float yaw;
        public float scale = 1f;
        public Placement() { }
        public Placement(Vector3 p, float y, float s = 1f) { position = p; yaw = y; scale = s; }
    }

    [Serializable]
    internal class GeneralSettings
    {
        public bool enabled = true; // needs a game restart
        // Rebuilds two of the game's meshes at runtime (cuts the floor junction box out of the grate, splits the wall
        // decorations for the partner side). Turn off if another mod changes those meshes or something looks broken.
        // Read when the room is built (start of a run). Local only: the host's settings never change it.
        public bool rebuildGameMeshes = true;
    }

    [Serializable]
    internal class RulesSettings
    {
        // Money
        public int startingResourcesMultiplier = 2;      // starting coins, clover tickets and deposit of a new run
        public int vanillaStartingDeposit = 30;          // for "has deposited anything yet" (times the multiplier)
        public int debtMultiplier = 2;                   // every deadline's debt
        public bool clientUsesHostDebt = true;           // both ATMs agree on the debt (charms like Limbo change it on one side)
        public bool scaleMemoryCardGrants = true;        // coins/tickets/deposit handed out by memory cards x startingResourcesMultiplier
        public bool interestsGrowPaysForBoth = true;     // "Interests Grow" pays its per-deadline interest twice (once per player)
        // Deadlines and losing
        public bool atmShowsCombinedRounds = true;
        public bool waitForPartnerRoundsBeforeDying = true;
        public bool holdDeathForPartnerLastChance = true;
        public bool loseTogether = true;
        public bool holdDeadlineWhilePartnerSpins = true;
        // Shared things
        public bool sharedSkeleton = true;
        public bool lockEquippedLimbs = true;
        public bool shareHostMemoryCard = true;
        // Door
        public bool doorNeedsBothKeys = true;
        public bool doorNeedsBothClicks = true;
        // DLC (Unholy Fusion): on for each player who owns it, unless this is true, which turns it off for everyone.
        // Like every rule, the host's value is used by both players while linked (the joiner's file isn't changed).
        // A player without the DLC can't join a host whose memory card is a DLC card. Applies from the next run.
        public bool forceDisableDlc = false;
    }

    [Serializable]
    internal class SyncSettings
    {
        public float statusPerSecond = 30f;
        public float stationPerSecond = 30f;
        // The partner's slot screen is redrawn on this PC from the synced symbols (rebuildPartnerScreen). The old
        // JPEG stream is off by default; set screenFramesPerSecond above 0 to send it as well.
        public bool rebuildPartnerScreen = true;
        public float screenFramesPerSecond = 0f;
        public int screenMaxSize = 512;
        public int screenJpegQuality = 70;
        public float charmCheckSeconds = 0.25f;
        public float charmResendSeconds = 3f;
        public float partnerTimeoutSeconds = 15f;
        public bool requireSameModVersion = true;
        public bool syncColors = true;
        public bool syncSprites = true;
        public bool syncLights = true;
        public bool syncParticles = true;
        public bool syncMaterials = true;                  // material swaps: golden lever knob, burning machine...
        public bool syncSounds = true;
        public float partnerSoundVolume = 0.7f;
        public float partnerSoundDistance = 20f;
        public int maxSoundsPerSecond = 25;
        public bool mutePartnerMachineWhilePlaying = true; // don't hear their slot machine while you're at your own
        public bool partnerHalfIsSolid = true;
    }

    [Serializable]
    internal class AvatarSettings
    {
        public bool show = true;
        public string style = "capsule";    // "capsule" (the original), "suit" (work suit with air tanks), "skeleton" (the game's skeleton limbs) or "blocks"
        public float skullSize = 0.6f;
        public float skullYaw = 0f;         // turn the skull if it faces the wrong way
        public float armLength = 1f;        // limb length multipliers
        public float legLength = 1f;
        public Color boneColor = new Color(0.86f, 0.8f, 0.68f, 1f); // spine and ribs (skeleton style)
        public Color color = new Color(0.55f, 0.75f, 0.45f, 1f);         // body colour
        public Color strapColor = new Color(0.33f, 0.22f, 0.12f, 1f);    // suit: harness, belt, knee straps
        public Color metalColor = new Color(0.58f, 0.6f, 0.57f, 1f);     // suit: air tanks, buckles, visor frame
        public Color darkColor = new Color(0.16f, 0.15f, 0.14f, 1f);     // suit: gloves, boots, valves
        public Color visorColor = new Color(0.05f, 0.08f, 0.09f, 1f);    // suit: helmet glass
        public Color skinColor = new Color(0.62f, 0.55f, 0.47f, 1f);     // head and hands: pallid
        public Color eyeColor = new Color(0.08f, 0.08f, 0.08f, 1f);
        public float smoothing = 12f;
        public bool showName = true;
        public float nameSize = 0.05f;
        public Color nameColor = Color.white;
    }

    [Serializable]
    internal class UiSettings
    {
        public string menuKey = "F6";
        public bool showStatus = true;
        public float toastSeconds = 6f;
        public int maxToasts = 4;
        public int toastFontSize = 26;
    }

    [Serializable]
    internal class ConnectionSettings
    {
        public string directJoinAddress = "127.0.0.1";
        public int directPort = 27777;
        public bool steamLobbyFriendsOnly = true;          // false: invite-only lobby
        // Direct (IP) games: both players must type the same password here. It is checked with a challenge-response,
        // so it never crosses the network, but the game traffic itself is not encrypted. Empty = anyone who can reach
        // the port can join. Local only: the host's settings never change it.
        public string directPassword = "";
    }

    [Serializable]
    internal class LayoutSettings
    {
        public Placement atm = new Placement(new Vector3(4f, 4f, 6.7f), -90f);
        public Placement deadlineMonitor = new Placement(new Vector3(4.1f, 7.39f, 6.95f), -90f);
        // The two posters sit side by side at eye level on the side wall, a bit smaller (higher up, pipes ran across them).
        public Placement patternsPoster = new Placement(new Vector3(-3.98f, 6.25f, 3.15f), 180f, 0.75f);
        public Placement symbolsPoster = new Placement(new Vector3(-3.98f, 6.25f, 5.6f), 0f, 0.75f);
        public Placement ticketMachine = new Placement(new Vector3(4.6f, 4.48f, -6.95f), 90f);
        public Placement deadlineBonusScreen = new Placement(new Vector3(3.2f, 4.9f, -6.9f), 90f);
        public Placement rewardBox = new Placement(new Vector3(2.6f, 6.6f, -6.95f), 90f);
        public Placement securityCamera = new Placement(new Vector3(4f, 9.4f, -6.95f), 90f); // shared, above the reward boxes
        public Placement goldenToiletSticker = new Placement(new Vector3(3f, 4f, -6.96f), 90f); // completion %, on the front wall above the WC
        // Each player's toilet, where the game puts it (the partner's is the mirror image, on their side).
        public Placement wc = new Placement(new Vector3(3f, 0f, -6f), 0f);
        public float wcSeamGap = 0.3f; // the toilet slides away from the middle until its front is this far short of it (so the two never overlap)
        public bool hideMagazineStand = true;
    }

    [Serializable]
    internal class DebugSettings
    {
        public bool dumpRoomOnLoad = false;
        public string dumpKey = "F8";
        public string reapplyKey = "F7";
    }

    /// <summary>The part of the settings the host decides for both players.</summary>
    [Serializable]
    internal class SharedSettings
    {
        public RulesSettings rules = new RulesSettings();
        public LayoutSettings layout = new LayoutSettings();
    }

    [Serializable]
    internal class CoopConfig
    {
        public string _about = "CloverPit Co-op settings. Save this file while the game runs to apply. Delete a key to get its default back. Keys use Unity KeyCode names (F6, Insert, ...). When you join someone, their rules and layout are used for that session; this file is not changed.";
        public GeneralSettings general = new GeneralSettings();
        public RulesSettings rules = new RulesSettings();
        public SyncSettings sync = new SyncSettings();
        public AvatarSettings avatar = new AvatarSettings();
        public UiSettings ui = new UiSettings();
        public ConnectionSettings connection = new ConnectionSettings();
        public LayoutSettings layout = new LayoutSettings();
        public DebugSettings debug = new DebugSettings();

        // ------------------------------------------------------------------ file + host override

        [NonSerialized] private string _path;
        [NonSerialized] private CoopConfig _file;        // exactly what the file says (sanitized)
        [NonSerialized] private string _hostShared;      // host's rules+layout JSON while linked as client
        [NonSerialized] private string _lastWritten;

        /// <summary>Raised after the effective settings changed (file edited, host settings arrived or dropped).</summary>
        [NonSerialized] public Action Changed;

        public bool UsingHostSettings => _hostShared != null;

        public static CoopConfig Load(string path)
        {
            var cfg = new CoopConfig { _path = path };
            cfg._file = ReadFile(path, out bool ok);
            if (ok) cfg.WriteFile(); // adds any missing keys with their defaults (a broken file is left alone)
            cfg.Rebuild();
            return cfg;
        }

        private static CoopConfig ReadFile(string path, out bool ok)
        {
            var c = new CoopConfig();
            ok = true;
            try { if (File.Exists(path)) ConfigJson.Overwrite(File.ReadAllText(path), c); }
            catch (Exception e) { ok = false; c = new CoopConfig(); Plugin.Log.LogError($"Config: could not read {path} ({e.Message}). Using defaults until it's fixed; the file is left as it is."); }
            // Untouched defaults from the remodel attempts go back to the original look; colours someone picked are kept.
            var d = new AvatarSettings();
            bool remodelDefault = Near(c.avatar.color, new Color(0.25f, 0.45f, 0.62f, 1f)) || Near(c.avatar.color, new Color(0.3f, 0.31f, 0.26f, 1f));
            // The old high patterns-poster spot (behind the pipes) moves to the new side-by-side layout.
            if (c.layout.patternsPoster != null && (c.layout.patternsPoster.position - new Vector3(-3.98f, 10.2f, 4.25f)).sqrMagnitude < 0.01f)
            { var l = new LayoutSettings(); c.layout.patternsPoster = l.patternsPoster; c.layout.symbolsPoster = l.symbolsPoster; }
            // 0.9.7/0.9.8 turned the toilets to face each other by default; that default is gone, so an untouched one goes back.
            if (c.layout.wc != null && (c.layout.wc.position - new Vector3(3f, 0f, -6f)).sqrMagnitude < 0.01f && Mathf.Abs(c.layout.wc.yaw - 90f) < 0.01f)
                c.layout.wc.yaw = 0f;
            if (remodelDefault)
            {
                c.avatar.style = d.style;
                c.avatar.color = d.color;
                if (Near(c.avatar.eyeColor, new Color(0.9f, 0.25f, 0.1f, 1f))) c.avatar.eyeColor = d.eyeColor;
                if (Near(c.avatar.nameColor, new Color(0.95f, 0.55f, 0.1f, 1f))) c.avatar.nameColor = d.nameColor;
            }
            c.Sanitize();
            return c;
        }

        /// <summary>The file changed on disk.</summary>
        public void ReloadFile()
        {
            _file = ReadFile(_path, out bool ok);
            if (ok) WriteFile(); // keys deleted or missing come back with their defaults
            Rebuild();
            Plugin.Log.LogInfo("Config reloaded" + (UsingHostSettings ? " (rules and layout still come from the host)." : "."));
        }

        /// <summary>Client side: play by the host's rules and layout (null = back to our own file).</summary>
        public void SetHostShared(string json)
        {
            if (json == _hostShared) return;
            _hostShared = json;
            Rebuild();
        }

        public string SharedJson() => ConfigJson.Write(new SharedSettings { rules = rules, layout = layout }, false);

        private void Rebuild()
        {
            ConfigJson.Overwrite(ConfigJson.Write(_file, false), this);
            if (_hostShared != null)
            {
                try
                {
                    var shared = new SharedSettings();
                    ConfigJson.Overwrite(_hostShared, shared);
                    rules = shared.rules;
                    layout = shared.layout;
                }
                catch (Exception e) { Plugin.Log.LogWarning("Host settings unreadable, using our own: " + e.Message); }
            }
            Sanitize();
            try { Changed?.Invoke(); } catch (Exception e) { Plugin.Log.LogWarning("Config change handler: " + e.Message); }
        }

        /// <summary>Changes our own connection settings (menu edits) and saves just those to the file.</summary>
        /// <summary>Menu edit of the direct-connection settings. Local only: never part of what the host shares.</summary>
        public void SaveConnection(string address, int port, string password)
        {
            _file.connection.directJoinAddress = address;
            _file.connection.directPort = port;
            _file.connection.directPassword = password ?? "";
            _file.Sanitize();
            connection.directJoinAddress = _file.connection.directJoinAddress;
            connection.directPort = _file.connection.directPort;
            connection.directPassword = _file.connection.directPassword;
            WriteFile();
        }

        /// <summary>
        /// Menu edit of our own rule (host or not linked). Saved to our file; a host's linked partner gets it with
        /// the rest of the rules (in memory only). While we play by a host's rules, theirs stays in effect.
        /// </summary>
        public const int MaxPasswordLength = 64;

        public void SaveForceDisableDlc(bool off)
        {
            _file.rules.forceDisableDlc = off;
            WriteFile();
            Rebuild();
        }

        private void WriteFile()
        {
            try
            {
                string json = ConfigJson.Write(_file, true);
                if (json == _lastWritten) return;
                if (File.Exists(_path) && File.ReadAllText(_path) == json) { _lastWritten = json; return; }
                File.WriteAllText(_path, json);
                _lastWritten = json;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Config save failed: " + e.Message); }
        }

        /// <summary>Keeps numbers in ranges the mod can live with, whatever the file (or the host) says.</summary>
        private void Sanitize()
        {
            if (general == null) general = new GeneralSettings();
            if (rules == null) rules = new RulesSettings();
            if (sync == null) sync = new SyncSettings();
            if (avatar == null) avatar = new AvatarSettings();
            if (ui == null) ui = new UiSettings();
            if (connection == null) connection = new ConnectionSettings();
            if (layout == null) layout = new LayoutSettings();
            if (debug == null) debug = new DebugSettings();
            rules.startingResourcesMultiplier = Mathf.Clamp(rules.startingResourcesMultiplier, 1, 100);
            rules.debtMultiplier = Mathf.Clamp(rules.debtMultiplier, 1, 100);
            rules.vanillaStartingDeposit = Mathf.Max(0, rules.vanillaStartingDeposit);
            sync.statusPerSecond = Mathf.Clamp(sync.statusPerSecond, 1f, 120f);
            sync.stationPerSecond = Mathf.Clamp(sync.stationPerSecond, 1f, 120f);
            sync.screenFramesPerSecond = Mathf.Clamp(sync.screenFramesPerSecond, 0f, 60f);
            sync.screenMaxSize = Mathf.Clamp(sync.screenMaxSize, 64, 1024);
            sync.screenJpegQuality = Mathf.Clamp(sync.screenJpegQuality, 10, 100);
            sync.charmCheckSeconds = Mathf.Clamp(sync.charmCheckSeconds, 0.05f, 10f);
            sync.charmResendSeconds = Mathf.Clamp(sync.charmResendSeconds, 0.5f, 60f);
            sync.partnerTimeoutSeconds = Mathf.Clamp(sync.partnerTimeoutSeconds, 3f, 600f);
            sync.partnerSoundVolume = Mathf.Clamp01(sync.partnerSoundVolume);
            sync.partnerSoundDistance = Mathf.Clamp(sync.partnerSoundDistance, 1f, 200f);
            sync.maxSoundsPerSecond = Mathf.Clamp(sync.maxSoundsPerSecond, 0, 200);
            avatar.smoothing = Mathf.Clamp(avatar.smoothing, 0.1f, 100f);
            avatar.nameSize = Mathf.Clamp(avatar.nameSize, 0.005f, 1f);
            ui.toastSeconds = Mathf.Clamp(ui.toastSeconds, 0.5f, 60f);
            ui.maxToasts = Mathf.Clamp(ui.maxToasts, 1, 20);
            ui.toastFontSize = Mathf.Clamp(ui.toastFontSize, 8, 96);
            connection.directPort = Mathf.Clamp(connection.directPort, 1, 65535);
            if (string.IsNullOrWhiteSpace(connection.directJoinAddress)) connection.directJoinAddress = "127.0.0.1";
            if (connection.directPassword == null) connection.directPassword = "";
            if (connection.directPassword.Length > MaxPasswordLength) connection.directPassword = connection.directPassword.Substring(0, MaxPasswordLength);
            foreach (var p in new[] { layout.atm, layout.deadlineMonitor, layout.patternsPoster, layout.ticketMachine, layout.deadlineBonusScreen, layout.rewardBox, layout.securityCamera, layout.goldenToiletSticker, layout.symbolsPoster, layout.wc })
            {
                if (p == null) continue;
                if (!IsFinite(p.position) || p.position.magnitude > 100f) p.position = Vector3.zero;
                if (float.IsNaN(p.yaw) || float.IsInfinity(p.yaw)) p.yaw = 0f;
                if (float.IsNaN(p.scale) || p.scale <= 0.05f || p.scale > 5f) p.scale = 1f;
            }
            if (layout.atm == null) layout.atm = new LayoutSettings().atm;
            if (layout.deadlineMonitor == null) layout.deadlineMonitor = new LayoutSettings().deadlineMonitor;
            if (layout.patternsPoster == null) layout.patternsPoster = new LayoutSettings().patternsPoster;
            if (layout.ticketMachine == null) layout.ticketMachine = new LayoutSettings().ticketMachine;
            if (layout.deadlineBonusScreen == null) layout.deadlineBonusScreen = new LayoutSettings().deadlineBonusScreen;
            if (layout.rewardBox == null) layout.rewardBox = new LayoutSettings().rewardBox;
            if (layout.securityCamera == null) layout.securityCamera = new LayoutSettings().securityCamera;
            if (layout.goldenToiletSticker == null) layout.goldenToiletSticker = new LayoutSettings().goldenToiletSticker;
            if (layout.wc == null) layout.wc = new LayoutSettings().wc;
            if (float.IsNaN(layout.wcSeamGap) || float.IsInfinity(layout.wcSeamGap)) layout.wcSeamGap = 0.3f;
            layout.wcSeamGap = Mathf.Clamp(layout.wcSeamGap, 0f, 3f);
            if (layout.symbolsPoster == null) layout.symbolsPoster = new LayoutSettings().symbolsPoster;
        }

        private static bool Near(Color a, Color b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 0.02f;

        private static bool IsFinite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        public static KeyCode Key(string name, KeyCode fallback)
            => !string.IsNullOrEmpty(name) && Enum.TryParse(name.Trim(), true, out KeyCode k) ? k : fallback;
    }
}
