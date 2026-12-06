using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace CloverPitCoop
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "cloverpit.coop";
        public const string Name = "CloverPit Co-op";
        public const string Version = "0.9.23";

        internal static ManualLogSource Log;
        internal static CoopConfig Cfg;
        internal static Plugin Instance;

        private FileSystemWatcher _cfgWatcher;
        private volatile bool _cfgChanged;
        private bool _legacyInputOk = true;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Cfg = CoopConfig.Load(Path.Combine(Paths.ConfigPath, "CloverPitCoop.json"));
            Cfg.Changed += RoomLayout.Reapply;
            if (!Cfg.general.enabled)
            {
                Log.LogInfo("Co-op disabled in config.");
                return;
            }
            new Harmony(Guid).PatchAll();

            WatchConfigFile();
            CoopSession.Create();
            Log.LogInfo($"{Name} {Version} loaded.");
        }

        /// <summary>
        /// Builds the co-op room a couple of frames after the gameplay scene starts, once every script has set up
        /// its visuals (screens, lids, lights). Copying earlier shows objects in their raw editor state.
        /// </summary>
        internal void BuildRoomSoon() => StartCoroutine(BuildRoomRoutine());

        private System.Collections.IEnumerator BuildRoomRoutine()
        {
            yield return null;
            yield return null;
            try
            {
                RoomLayout.Build();
                if (Cfg.debug.dumpRoomOnLoad) RoomDebug.DumpRoom();
            }
            catch (Exception e) { Log.LogError("Room layout failed: " + e); }
        }

        // Editing the JSON while the game runs reloads it (and re-applies the room layout), so things can be tuned live.
        private void WatchConfigFile()
        {
            try
            {
                string path = Path.Combine(Paths.ConfigPath, "CloverPitCoop.json");
                _cfgWatcher = new FileSystemWatcher(Path.GetDirectoryName(path), Path.GetFileName(path));
                _cfgWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size;
                _cfgWatcher.Changed += (s, e) => _cfgChanged = true;
                _cfgWatcher.EnableRaisingEvents = true;
            }
            catch (Exception e)
            {
                Log.LogWarning("Config watcher not available: " + e.Message);
            }
        }

        private void Update()
        {
            if (_cfgChanged)
            {
                _cfgChanged = false;
                Cfg.ReloadFile(); // raises Changed -> layout re-applied, host sends its settings again

            }

            if (!_legacyInputOk) return;
            try
            {
                if (Input.GetKeyDown(CoopConfig.Key(Cfg.debug.dumpKey, KeyCode.F8))) RoomDebug.DumpRoom();
                if (Input.GetKeyDown(CoopConfig.Key(Cfg.debug.reapplyKey, KeyCode.F7))) RoomLayout.Reapply();
            }
            catch (InvalidOperationException)
            {
                _legacyInputOk = false;
                Log.LogWarning("Legacy Input is disabled in this game; debug hotkeys are off. Edit the config file to re-apply the layout instead.");
            }
        }
    }

    [HarmonyPatch(typeof(GameplayMaster), "Start")]
    internal static class GameplayMasterStartPatch
    {
        private static void Postfix()
        {
            Plugin.Instance.BuildRoomSoon();
        }
    }
}
