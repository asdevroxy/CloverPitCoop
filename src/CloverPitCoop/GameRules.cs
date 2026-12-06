using System;
using System.IO;
using System.Numerics;
using CloverPitCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>The co-op rules that touch gameplay: debt, deadlines, losing together, keys, skeleton, memory card.</summary>
    internal static class GameRules
    {
        private static CoopSession S => CoopSession.Instance;
        private static bool Linked => S != null && S.IsLinked;

        // ------------------------------------------------------------------ helpers

        /// <summary>Enum names from the network: only real, named values (no "12345" numbers the game has never heard of).</summary>
        public static bool TryParseId<T>(string name, out T id) where T : struct
        {
            id = default;
            if (string.IsNullOrEmpty(name) || name.Length > 64 || char.IsDigit(name[0]) || name[0] == '-') return false;
            return Enum.TryParse(name, false, out id) && Enum.IsDefined(typeof(T), id);
        }

        public static bool IsSafeToApplyRemote()
        {
            if (GameplayMaster.instance == null) return false;
            var phase = GameplayMaster.GetGamePhase();
            if (phase != GameplayMaster.GamePhase.preparation) return false;
            if (DialogueScript.IsEnabled() || ATMScript.DebtClearCutsceneIsPlaying() || SlotMachineScript.IsSpinning()) return false;
            return true;
        }

        private static bool _rawDoorCheck;
        public static bool LocalHasDoorKey()
        {
            _rawDoorCheck = true;
            try { return DoorScript.IsInConditionToUnlock(); }
            catch { return false; }
            finally { _rawDoorCheck = false; }
        }

        public static void OnLinked()
        {
            if (CoopSession.IsHost && GameplayData.Instance != null && GameplayData.RunModifier_AlreadyPicked())
                SendMemoryCard(GameplayData.RunModifier_GetCurrent());
            SendAllSkeletonPieces();
        }

        // ------------------------------------------------------------------ debt x2 (+ client uses the host's figure)

        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.DebtGetExt))]
        private static class DebtPatch
        {
            private static void Postfix(BigInteger debtIndex, ref BigInteger __result)
            {
                __result *= Plugin.Cfg.rules.debtMultiplier;
                // Charms like Limbo change the debt on one side only. The client uses the host's current debt so
                // both ATMs agree on when the deadline is cleared.
                if (Plugin.Cfg.rules.clientUsesHostDebt && Linked && !CoopSession.IsHost && S.Partner.Debt.Sign > 0 && debtIndex == S.Partner.DebtIndex && debtIndex == GameplayData.DebtIndexGet())
                    __result = S.Partner.Debt;
            }
        }

        // ------------------------------------------------------------------ ATM shows both players' rounds

        private static bool _inAtmText;

        [HarmonyPatch(typeof(ATMScript), nameof(ATMScript.UpdateStrings))]
        private static class AtmTextPatch
        {
            private static void Prefix() => _inAtmText = true;
            private static void Finalizer() => _inAtmText = false;
        }

        /// <summary>Only while the ATM writes its "rounds left" text: show our rounds plus the partner's.</summary>
        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.RoundsLeftToDeadline))]
        private static class RoundsShownPatch
        {
            private static void Postfix(ref int __result)
            {
                if (_inAtmText && Plugin.Cfg.rules.atmShowsCombinedRounds && Linked && S.Partner.InRun) __result += Mathf.Max(0, S.Partner.RoundsLeft);
            }
        }

        // ------------------------------------------------------------------ lose together

        [HarmonyPatch(typeof(GameplayMaster), nameof(GameplayMaster.IsDeathCondition))]
        private static class DeathWaitPatch
        {
            private static float _nextToast;
            private static void Postfix(bool considerRounds, ref bool __result)
            {
                if (considerRounds && !__result) LocalReadyToDie = false;
                if (!__result || !considerRounds || !Linked || !S.Partner.InRun || !Plugin.Cfg.rules.waitForPartnerRoundsBeforeDying) return;
                // Out of rounds but the partner can still win coins for the shared pool: wait for them.
                // The game counts a round as used the moment it starts, so a partner spinning their last round
                // shows 0 rounds left: they're still playing until their round is over.
                bool partnerInRound = S.Partner.Phase == (int)GameplayMaster.GamePhase.gambling;
                if ((S.Partner.RoundsLeft > 0 || partnerInRound) && !S.PartnerDied)
                {
                    __result = false;
                    LocalReadyToDie = false;
                    if (Time.unscaledTime > _nextToast)
                    {
                        _nextToast = Time.unscaledTime + 20f;
                        S.Toast(S.Partner.RoundsLeft > 0
                            ? $"Out of rounds. Waiting for {S.Partner.Name} ({S.Partner.RoundsLeft} left)..."
                            : $"Out of rounds. {S.Partner.Name} is playing their last round...");
                    }
                }
            }
        }

        /// <summary>We're out of rounds and coins but haven't died yet, so the partner's last chance can still save us.</summary>
        public static bool LocalReadyToDie;

        [HarmonyPatch(typeof(GameplayMaster), nameof(GameplayMaster.DieTry))]
        private static class DiePatch
        {
            private static float _nextToast;

            private static bool Prefix(GameplayMaster __instance, bool callLastChanceCallback, ref bool __result)
            {
                if (!Linked || CoopSession.ApplyingRemote || S.PartnerDied || !S.Partner.InRun || !Plugin.Cfg.rules.holdDeathForPartnerLastChance) return true;
                // Our own last chance (Ankh, Book of Ra...) goes first: the game handles it inside DieTry.
                if (callLastChanceCallback && __instance.onDeathLastChance != null) return true;
                // Partner is also done (or already dying): the run is over.
                if (S.Partner.ReadyToDie || S.Partner.Phase == (int)GameplayMaster.GamePhase.death) return true;
                // Otherwise hold on: the partner may still be saved by their own Ankh and get more rounds.
                LocalReadyToDie = true;
                __result = false;
                if (Time.unscaledTime > _nextToast) { _nextToast = Time.unscaledTime + 15f; S.Toast($"Out of luck... waiting to see if {S.Partner.Name} can save the run."); }
                return false;
            }

            private static void Postfix(bool __result)
            {
                if (!__result || CoopSession.ApplyingRemote || !Linked || !Plugin.Cfg.rules.loseTogether) return;
                S.Send(Msg.Begin(MsgType.GameOver).ms);
            }
        }

        public static void ReceiveGameOver()
        {
            if (S == null || !Plugin.Cfg.rules.loseTogether) return;
            S.PartnerDied = true;
            S.Toast(S.Partner.Name + " is out. The run is lost.");
            S.Defer(() =>
            {
                if (GameplayMaster.instance == null || GameplayMaster.GetGamePhase() == GameplayMaster.GamePhase.death) return;
                CoopSession.ApplyingRemote = true;
                try { GameplayMaster.instance.DieTry(GameplayMaster.DeathStep.lookAtAtm, false); }
                finally { CoopSession.ApplyingRemote = false; }
            }, anyPhase: true);
        }

        // ------------------------------------------------------------------ door needs both keys

        [HarmonyPatch(typeof(DoorScript), nameof(DoorScript.IsInConditionToUnlock))]
        private static class DoorPatch
        {
            private static float _nextToast;
            private static void Postfix(ref bool __result)
            {
                if (_rawDoorCheck || !__result || !Linked || !Plugin.Cfg.rules.doorNeedsBothKeys) return;
                if (!S.Partner.HasDoorKey)
                {
                    __result = false;
                    if (Time.unscaledTime > _nextToast) { _nextToast = Time.unscaledTime + 10f; S.Toast($"The door needs both keys. {S.Partner.Name} doesn't have theirs yet."); }
                }
            }
        }

        // ------------------------------------------------------------------ both players click the door

        public static bool LocalAtDoor { get; private set; }
        public static bool PartnerAtDoor { get; private set; }
        private static bool _doorGo;

        public static void ResetDoor() { LocalAtDoor = false; PartnerAtDoor = false; }

        private static void SendDoor(bool ready)
        {
            var (ms, w) = Msg.Begin(MsgType.DoorReady);
            w.Write(ready);
            S.Send(ms);
        }

        [HarmonyPatch(typeof(GameplayMaster), nameof(GameplayMaster.FCall_DoorOpenTry))]
        private static class DoorClickPatch
        {
            private static bool Prefix()
            {
                if (_doorGo || !Linked || !Plugin.Cfg.rules.doorNeedsBothClicks) return true;
                if (!LocalHasDoorKey() || (Plugin.Cfg.rules.doorNeedsBothKeys && !S.Partner.HasDoorKey)) return true; // locked: the game shows its usual dialogue
                if (LocalAtDoor)
                {
                    LocalAtDoor = false;
                    SendDoor(false);
                    S.Toast("You stepped away from the door.");
                    return false;
                }
                LocalAtDoor = true;
                SendDoor(true);
                if (PartnerAtDoor) { OpenDoorNow(); return false; }
                S.Toast($"Waiting for {S.Partner.Name} to click the door. Click it again to cancel.");
                return false;
            }
        }

        private static void OpenDoorNow()
        {
            if (GameplayMaster.instance == null) return;
            _doorGo = true;
            try { GameplayMaster.instance.FCall_DoorOpenTry(); }
            finally { _doorGo = false; ResetDoor(); }
        }

        public static void ReceiveDoorReady(BinaryReader r)
        {
            bool ready = r.ReadBoolean();
            PartnerAtDoor = ready;
            if (!ready) { S.Toast($"{S.Partner.Name} stepped away from the door."); return; }
            if (LocalAtDoor) S.Defer(OpenDoorNow, anyPhase: true);
            else S.Toast($"{S.Partner.Name} is at the door. Click the door to leave together.");
        }

        // ------------------------------------------------------------------ no new deadline mid-round

        private static float _nextDeadlineToast;

        [HarmonyPatch(typeof(ATMScript), "DebtClearCutsceneStart")]
        private static class DeadlineWaitPatch
        {
            private static bool Prefix()
            {
                if (!Linked || !Plugin.Cfg.rules.holdDeadlineWhilePartnerSpins || !S.Partner.InRun || S.Partner.Phase != (int)GameplayMaster.GamePhase.gambling) return true;
                if (Time.unscaledTime > _nextDeadlineToast) { _nextDeadlineToast = Time.unscaledTime + 15f; S.Toast($"Deadline paid. Waiting for {S.Partner.Name} to finish their round..."); }
                return false; // the ATM tries again every frame, so it goes ahead once their round is over
            }

            /// <summary>The cutscene really starts: note what the vanilla (once-per-team) bonus will be.</summary>
            private static void Postfix()
            {
                if (!ATMScript.DebtClearCutsceneIsPlaying()) return;
                _cutsceneDebtIndex = GameplayData.DebtIndexGet();
                _cutsceneRoundsLeft = Mathf.Max(GameplayData.RoundsLeftToDeadline(), 0);
                _baseTicketsPending = _baseInterestPending = Linked && !CoopSession.IsHost;
            }
        }

        // ------------------------------------------------------------------ deadline bonus: once for the team, charms for everyone
        //
        // The deadline clears on both PCs (the deposit is shared), so both run the deadline cutscene and both
        // players' charms (Clover Pot, Hourglass, modified-charm ticket bonuses, Jimbo...) proc on their own PC and
        // reach the shared pool as normal deltas. Only the vanilla part of the bonus (interest from the debt level,
        // tickets for the rounds left) is the team's, paid by the host: the client skips just that part.

        private static BigInteger _cutsceneDebtIndex;
        private static int _cutsceneRoundsLeft;
        private static bool _baseTicketsPending, _baseInterestPending;

        private static bool ClientInCutscene => Linked && !CoopSession.IsHost && ATMScript.DebtClearCutsceneIsPlaying();

        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.CloverTicketsAdd))]
        private static class DeadlineTicketsPatch
        {
            private static void Prefix(ref long value, bool addToStats)
            {
                if (!_baseTicketsPending || !addToStats || !ClientInCutscene) return;
                _baseTicketsPending = false;
                long baseTickets = GameplayData.DeadlineReward_CloverTickets(_cutsceneRoundsLeft);
                value = Math.Max(0L, value - baseTickets); // keep our charms' extra tickets
            }
        }

        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.InterestEarnedGrow_Manual))]
        private static class DeadlineInterestPatch
        {
            private static bool Prefix(BigInteger value)
            {
                if (!_baseInterestPending || !ClientInCutscene) return true;
                if (value != GameplayData.DeadlineReward_CoinsGet(_cutsceneDebtIndex)) return true;
                _baseInterestPending = false;
                return false; // the host pays the debt-level interest for the team
            }
        }

        // ------------------------------------------------------------------ shared skeleton

        internal static bool IsSkeleton(PowerupScript.Identifier id)
        {
            PowerupScript p = PowerupScript.GetPowerup_Quick(id);
            return p != null && p.category == PowerupScript.Category.skeleton;
        }

        [HarmonyPatch(typeof(PowerupScript), nameof(PowerupScript.Equip))]
        private static class EquipPatch
        {
            private static void Postfix(PowerupScript.Identifier identifier, bool isInitializationCall, bool __result)
            {
                if (!__result || isInitializationCall || CoopSession.ApplyingRemote || !Linked || !Plugin.Cfg.rules.sharedSkeleton) return;
                if (IsSkeleton(identifier)) SendSkeletonPiece(identifier);
            }
        }

        /// <summary>Limbs stay on: they can't be put away or thrown out once equipped.</summary>
        [HarmonyPatch(typeof(PowerupScript), nameof(PowerupScript.PutInDrawer))]
        private static class NoDrawerPatch
        {
            private static bool Prefix(PowerupScript.Identifier identifier, bool isInitializationCall, ref bool __result)
            {
                if (isInitializationCall || !Plugin.Cfg.rules.lockEquippedLimbs) return true;
                if (IsSkeleton(identifier) && PowerupScript.IsEquipped(identifier)) { __result = false; return false; }
                return true;
            }
        }

        [HarmonyPatch(typeof(PowerupScript), nameof(PowerupScript.ThrowAway))]
        private static class NoThrowPatch
        {
            private static bool Prefix(PowerupScript.Identifier identifier, bool isInitializationCall, ref bool __result)
            {
                if (isInitializationCall || !Plugin.Cfg.rules.lockEquippedLimbs) return true;
                if (IsSkeleton(identifier) && PowerupScript.IsEquipped(identifier)) { __result = false; return false; }
                return true;
            }
        }

        private static void SendSkeletonPiece(PowerupScript.Identifier id)
        {
            var (ms, w) = Msg.Begin(MsgType.SkeletonPiece);
            w.Write(id.ToString());
            S.Send(ms);
        }

        private static void SendAllSkeletonPieces()
        {
            if (!Plugin.Cfg.rules.sharedSkeleton || GameplayData.Instance == null) return;
            foreach (var p in PowerupScript.list_EquippedSkeleton)
                if (p != null) SendSkeletonPiece(p.identifier);
        }

        public static void ReceiveSkeletonPiece(BinaryReader r)
        {
            string name = r.ReadString();
            if (!Plugin.Cfg.rules.sharedSkeleton || !TryParseId(name, out PowerupScript.Identifier id) || !IsSkeleton(id)) return;
            S.Defer(() =>
            {
                if (PowerupScript.IsEquipped(id)) return;
                CoopSession.ApplyingRemote = true;
                try
                {
                    PowerupScript.EquipFlag_IgnoreSpaceCondition();
                    if (PowerupScript.Equip(id, false, false))
                        S.Toast($"{S.Partner.Name} found a limb. It's on your skeleton too.");
                }
                finally { CoopSession.ApplyingRemote = false; }
            });
        }

        // ------------------------------------------------------------------ same memory card

        private static RunModifierScript.Identifier? _hostCard;
        private static GameplayData _cardAppliedRun; // the run the client already set the host's card up in

        /// <summary>Called when this PC starts (or loads) a run.</summary>
        public static void OnLocalNewRun()
        {
            if (S == null) return;
            S.PartnerDied = false;
            LocalReadyToDie = false;
            ResetDoor();
            if (!Linked) return;
            if (CoopSession.IsHost)
            {
                if (GameplayData.RunModifier_AlreadyPicked()) SendMemoryCard(GameplayData.RunModifier_GetCurrent());
                else { var (ms, w) = Msg.Begin(MsgType.MemoryCard); w.Write(""); S.Send(ms); }
            }
        }

        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.RunModifier_SetCurrent))]
        private static class CardPatch
        {
            private static bool Prefix(ref RunModifierScript.Identifier identifier, ref bool setByPlayer, out bool __state)
            {
                __state = false;
                if (CoopSession.ApplyingRemote || !Linked || CoopSession.IsHost || !Plugin.Cfg.rules.shareHostMemoryCard) return true;
                // The client always plays the host's card, and its setup (e.g. Class Dunce halving 2 symbols) runs once.
                if (_cardAppliedRun != null && _cardAppliedRun == GameplayData.Instance) return false;
                if (_hostCard.HasValue)
                {
                    _cardAppliedRun = GameplayData.Instance;
                    identifier = _hostCard.Value;
                    __state = setByPlayer; // remember to run the card's setup ourselves
                    setByPlayer = false;    // don't spend a card the client may not own
                    return true;
                }
                S.Toast("Your memory card will be the host's. Waiting for them to pick...");
                return false;
            }

            private static void Postfix(RunModifierScript.Identifier identifier, bool __state)
            {
                if (__state) RunModifierScript.OnRunModifierSet(identifier);
                if (CoopSession.IsHost && Linked && !CoopSession.ApplyingRemote && Plugin.Cfg.rules.shareHostMemoryCard) SendMemoryCard(identifier);
            }
        }

        // Cards that hand out coins/tickets/deposit when picked (Head Start, One Round Per Deadline, All Charms
        // Modded, Extra Packs...). Both PCs run the card's setup, but the pool is shared: only the host's grant
        // counts, scaled like the starting resources (x2); the client's copy of the grant is undone.
        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> FCoins = AccessTools.FieldRefAccess<GameplayData, BigInteger>("coins");
        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> FDeposit = AccessTools.FieldRefAccess<GameplayData, BigInteger>("depositedCoins");
        private static readonly AccessTools.FieldRef<GameplayData, long> FTickets = AccessTools.FieldRefAccess<GameplayData, long>("cloverTickets");

        [HarmonyPatch(typeof(RunModifierScript), nameof(RunModifierScript.OnRunModifierSet))]
        private static class CardGrantPatch
        {
            private static void Prefix(out (BigInteger c, BigInteger d, long t) __state)
            {
                var g = GameplayData.Instance;
                __state = g == null ? default : (FCoins(g), FDeposit(g), FTickets(g));
            }

            private static void Postfix((BigInteger c, BigInteger d, long t) __state)
            {
                var g = GameplayData.Instance;
                if (g == null) return;
                if (Linked && !CoopSession.IsHost && Plugin.Cfg.rules.shareHostMemoryCard)
                {
                    FCoins(g) = __state.c; FDeposit(g) = __state.d; FTickets(g) = __state.t;
                    return;
                }
                if (!Plugin.Cfg.rules.scaleMemoryCardGrants) return;
                int m = Plugin.Cfg.rules.startingResourcesMultiplier;
                BigInteger dc = FCoins(g) - __state.c;
                long dt = FTickets(g) - __state.t;
                if (dc.Sign > 0) FCoins(g) += dc * (m - 1);
                if (dt > 0) FTickets(g) += dt * (m - 1);
                if (FDeposit(g) != __state.d) FDeposit(g) *= m; // Extra Packs sets the deposit to 15 -> 30
            }
        }

        /// <summary>
        /// "Interests Grow" pays interest once per deadline instead of every round. Normally both players' rounds
        /// pay interest, so the host's per-deadline payout is doubled to match (the client's copy is undone).
        /// </summary>
        [HarmonyPatch(typeof(GameplayData), nameof(GameplayData.InterestEarnedGrow))]
        private static class InterestsGrowPatch
        {
            private static bool Prefix()
            {
                // The client's per-deadline "Interests Grow" payout is the host's job.
                if (ClientInCutscene && GameplayData.RunModifier_GetCurrent() == RunModifierScript.Identifier.interestsGrow) return false;
                return true;
            }

            private static void Postfix()
            {
                if (!Plugin.Cfg.rules.interestsGrowPaysForBoth || (Linked && !CoopSession.IsHost)) return;
                if (GameplayData.RunModifier_GetCurrent() != RunModifierScript.Identifier.interestsGrow || !ATMScript.DebtClearCutsceneIsPlaying()) return;
                GameplayData.InterestEarnedGrow_Manual(GameplayData.InterestEarnedHypotetically());
            }
        }

        /// <summary>Host: the DLC memory card our run is using, if any, and the partner would have to play it.</summary>
        public static bool HostDlcCard(out RunModifierScript.Identifier card)
        {
            card = RunModifierScript.Identifier.undefined;
            if (!Plugin.Cfg.rules.shareHostMemoryCard || GameplayData.Instance == null || !GameplayData.RunModifier_AlreadyPicked()) return false;
            card = GameplayData.RunModifier_GetCurrent();
            return Dlc.IsDlcCard(card);
        }

        private static void SendMemoryCard(RunModifierScript.Identifier id)
        {
            // A partner without the DLC can't play a DLC card: they're dropped instead (with the reason, on both sides).
            if (CoopSession.IsHost && Plugin.Cfg.rules.shareHostMemoryCard && Dlc.IsDlcCard(id) && !S.Partner.HasDlc)
            {
                S.DenyForDlc(S.Partner.Name, id);
                return;
            }
            var (ms, w) = Msg.Begin(MsgType.MemoryCard);
            w.Write(id.ToString());
            S.Send(ms);
        }

        public static void ReceiveMemoryCard(BinaryReader r)
        {
            if (CoopSession.IsHost || !Plugin.Cfg.rules.shareHostMemoryCard) return;
            string name = r.ReadString();
            if (name.Length == 0) { _hostCard = null; return; } // host started a new run and hasn't picked yet
            if (!TryParseId(name, out RunModifierScript.Identifier id)) return;
            if (Dlc.IsDlcCard(id) && !Dlc.LocalActive)
            {
                // The host should have turned us away already; never set up a card our game can't run.
                S.Toast($"The host is playing \"{Dlc.CardLabel(id)}\", a DLC memory card. The DLC is off on your side (not owned, or switched off for this run).");
                return;
            }
            _hostCard = id;
            if (GameplayData.Instance == null) return;
            bool picked = GameplayData.RunModifier_AlreadyPicked() || _cardAppliedRun == GameplayData.Instance;
            if (picked && GameplayData.RunModifier_GetCurrent() == id) return; // already the host's
            // Not picked yet, or a different card: the client always plays the host's card, so it's switched over.
            // (A different card's own setup, if it had one, can't be undone; its money grants never counted.)
            _cardAppliedRun = GameplayData.Instance;
            CoopSession.ApplyingRemote = true;
            try
            {
                GameplayData.RunModifier_SetCurrent(id, false);
                RunModifierScript.OnRunModifierSet(id);
                S.Toast((picked ? "Memory card switched to " : "Memory card: ") + id + " (the host's).");
                Plugin.Log.LogInfo($"GameRules: memory card set to the host's {id}{(picked ? " (replacing ours)" : "")}.");
            }
            finally { CoopSession.ApplyingRemote = false; }
        }
    }
}
