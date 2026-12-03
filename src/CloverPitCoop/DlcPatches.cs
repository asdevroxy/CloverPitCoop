using System;
using HarmonyLib;
using Panik;

namespace CloverPitCoop
{
    /// <summary>
    /// The Unholy Fusion DLC (surgery machine, fusion charms, fusion memory cards...) is on for each player who owns it,
    /// unless the rules turn it off (rules.forceDisableDlc; while linked, the host's rules count for both). The game gates all of it behind one ownership
    /// check, which runs on each player's own PC, so a player without the DLC never gets DLC content on their side.
    /// </summary>
    internal static class Dlc
    {
        private static bool _raw;

        /// <summary>Whether this PC really owns the DLC, whatever the co-op rules say.</summary>
        public static bool LocalOwns
        {
            get
            {
                if (PlatformAPI.instance == null) return false;
                _raw = true;
                try { return PlatformAPI.instance.OwnsDlc1_UnholyFusion(); }
                catch { return false; }
                finally { _raw = false; }
            }
        }

        private static bool _latched, _latchedSet;

        /// <summary>
        /// The forceDisableDlc rule as this run sees it. The game asks about the DLC all through a run (charm pool,
        /// odds, surgery machine...), so a change (menu, file edit, or the host's rules arriving) waits for the next run.
        /// </summary>
        public static bool ForcedOff
        {
            get
            {
                if (!_latchedSet || !CoopSession.LocalInRun) { _latched = Plugin.Cfg.rules.forceDisableDlc; _latchedSet = true; }
                return _latched;
            }
        }

        /// <summary>DLC content is on for this player right now.</summary>
        public static bool LocalActive => !ForcedOff && LocalOwns;

        public static bool IsDlcCard(RunModifierScript.Identifier id)
            => id >= RunModifierScript.Identifier.Fusion_ViciousCicle && id <= RunModifierScript.Identifier.Fusion_BrightOutsideDarkInside;

        /// <summary>A readable card name ("Vicious Circle"), from the game's own prefab name.</summary>
        public static string CardLabel(RunModifierScript.Identifier id)
        {
            try
            {
                string n = RunModifierScript.GetCardPrefabName(id);
                if (!string.IsNullOrEmpty(n)) return n.StartsWith("Card ") ? n.Substring(5) : n;
            }
            catch { }
            return id.ToString();
        }

        [HarmonyPatch]
        private static class Patches
        {
            [HarmonyPatch(typeof(PlatformAPI_Steam), nameof(PlatformAPI_Steam.OwnsDlc1_UnholyFusion))]
            [HarmonyPrefix]
            private static bool Steam(ref bool __result) { if (_raw || !ForcedOff) return true; __result = false; return false; }

            [HarmonyPatch(typeof(PlatformAPI_Noone), nameof(PlatformAPI_Noone.OwnsDlc1_UnholyFusion))]
            [HarmonyPrefix]
            private static bool Noone(ref bool __result) { if (_raw || !ForcedOff) return true; __result = false; return false; }

            /// <summary>Co-op runs don't count for the single-player leaderboards.</summary>
            [HarmonyPatch(typeof(PlatformAPI), nameof(PlatformAPI.Leaderboards_PlayerHighcoreSet_Try))]
            [HarmonyPrefix]
            private static bool NoLeaderboardUpload(ref bool __result) { __result = false; return false; } // always: not a setting
        }
    }
}
