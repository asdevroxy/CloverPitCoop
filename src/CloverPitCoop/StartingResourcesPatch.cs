using System.Numerics;
using HarmonyLib;

namespace CloverPitCoop
{
    /// <summary>
    /// Coins and clover tickets are one shared pool for two players, so a fresh run starts with double
    /// (vanilla 13 coins / 2 tickets / 30 deposited -> 26 / 4 / 60). Loaded runs read their values from the save, so this only
    /// affects new runs.
    /// </summary>
    [HarmonyPatch(typeof(GameplayData), MethodType.Constructor)]
    internal static class StartingResourcesPatch
    {
        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> Coins = AccessTools.FieldRefAccess<GameplayData, BigInteger>("coins");
        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> Deposit = AccessTools.FieldRefAccess<GameplayData, BigInteger>("depositedCoins");
        private static readonly AccessTools.FieldRef<GameplayData, long> Tickets = AccessTools.FieldRefAccess<GameplayData, long>("cloverTickets");

        private static void Postfix(GameplayData __instance)
        {
            int m = Plugin.Cfg.rules.startingResourcesMultiplier;
            Coins(__instance) *= m;
            Tickets(__instance) *= m;
            Deposit(__instance) *= m; // vanilla starts with 30 already deposited -> 60
        }
    }

    /// <summary>"Has the player deposited anything yet?" compares against the starting deposit, which is now doubled.</summary>
    [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.HasDepositedSomething))]
    internal static class HasDepositedPatch
    {
        private static bool Prefix(ref bool __result)
        {
            __result = GameplayData.DepositGet() > Plugin.Cfg.rules.vanillaStartingDeposit * Plugin.Cfg.rules.startingResourcesMultiplier;
            return false;
        }
    }
}
