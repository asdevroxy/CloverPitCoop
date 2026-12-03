using HarmonyLib;
using Panik;

namespace CloverPitCoop
{
    /// <summary>
    /// Co-op never uses DLC content (Unholy Fusion: surgery machine, fusion charms, fusion memory cards...),
    /// whether or not either player owns it. The game gates all of it behind this one check.
    /// </summary>
    [HarmonyPatch]
    internal static class DlcOffPatches
    {
        [HarmonyPatch(typeof(PlatformAPI_Steam), nameof(PlatformAPI_Steam.OwnsDlc1_UnholyFusion))]
        [HarmonyPrefix]
        private static bool SteamNoDlc(ref bool __result) { if (!Plugin.Cfg.rules.disableDlc) return true; __result = false; return false; }

        [HarmonyPatch(typeof(PlatformAPI_Noone), nameof(PlatformAPI_Noone.OwnsDlc1_UnholyFusion))]
        [HarmonyPrefix]
        private static bool NooneNoDlc(ref bool __result) { if (!Plugin.Cfg.rules.disableDlc) return true; __result = false; return false; }

        /// <summary>Co-op runs don't count for the single-player leaderboards.</summary>
        [HarmonyPatch(typeof(PlatformAPI), nameof(PlatformAPI.Leaderboards_PlayerHighcoreSet_Try))]
        [HarmonyPrefix]
        private static bool NoLeaderboardUpload(ref bool __result) { __result = false; return false; } // always: not a setting
    }
}
