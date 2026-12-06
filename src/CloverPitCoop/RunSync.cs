using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CloverPitCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// Brings a joiner whose run is on a different deadline up to the host's, instead of asking both to start over.
    /// The host sends its deadline (debt index and multiplier, the deadline's round total and where it began) plus
    /// how many rounds the joiner had left when the host last saw them on this deadline; the joiner's run takes those
    /// numbers. Shared money follows through the economy sync once the deadlines match. Each player's own charms,
    /// symbols and shop stay as their own save has them.
    /// </summary>
    internal class RunSync : MonoBehaviour
    {
        public static RunSync Instance { get; private set; }
        private CoopSession S => CoopSession.Instance;
        private void Awake() => Instance = this;

        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> OutOfRangeMult = AccessTools.FieldRefAccess<GameplayData, BigInteger>("debtOutOfRangeMult");
        private static readonly AccessTools.FieldRef<GameplayData, int> RoundOfDeadline = AccessTools.FieldRefAccess<GameplayData, int>("roundOfDeadline");
        private static readonly AccessTools.FieldRef<GameplayData, int> Trail = AccessTools.FieldRefAccess<GameplayData, int>("roundDeadlineTrail");
        private static readonly AccessTools.FieldRef<GameplayData, int> TrailAtBegin = AccessTools.FieldRefAccess<GameplayData, int>("roundDeadlineTrail_AtDeadlineBegin");

        private const long MaxDebtIndex = 1_000_000;
        private const int MaxRounds = 100_000;

        // ------------------------------------------------------------------ host

        // Rounds each joiner had left the last time we saw them on a deadline: partner id -> (debt index, rounds left).
        private readonly Dictionary<string, (long debt, int left)> _remembered = new Dictionary<string, (long, int)>();
        private float _nextSend, _mismatchSince = -1f;

        private void Update()
        {
            try
            {
                if (S == null || !S.IsLinked || !CoopSession.LocalInRun) { _pending = null; return; }
                if (CoopSession.IsHost) HostUpdate();
                else if (_pending.HasValue) TryApply();
            }
            catch (System.Exception e) { if (!_logged) { _logged = true; Plugin.Log.LogError("RunSync: " + e); } }
        }
        private bool _logged;

        private void HostUpdate()
        {
            var p = S.Partner;
            if (!p.InRun || Time.unscaledTime - p.LastStatusTime > 3f) return;
            long ours = (long)GameplayData.DebtIndexGet();
            string id = S.Transport != null ? S.Transport.PartnerId : "";
            if (p.DebtIndex == ours)
            {
                _mismatchSince = -1f;
                if (id.Length > 0) _remembered[id] = (ours, p.RoundsLeft);
                return;
            }
            // They're on another deadline. Right after a deadline is cleared the two can differ for a moment (the
            // clear is on its way), so only a difference that lasts counts. Then send ours, again every few seconds
            // until their status catches up.
            if (_mismatchSince < 0f) _mismatchSince = Time.unscaledTime;
            if (Time.unscaledTime - _mismatchSince < 5f || Time.unscaledTime < _nextSend) return;
            _nextSend = Time.unscaledTime + 3f;
            int left = -1;
            if (id.Length > 0 && _remembered.TryGetValue(id, out var r) && r.debt == ours) left = r.left;
            GameplayData run = GameplayData.Instance;
            var (ms, w) = Msg.Begin(MsgType.RunState);
            w.Write(ours);
            w.WriteBig(OutOfRangeMult(run));
            w.Write(RoundOfDeadline(run));
            w.Write(TrailAtBegin(run));
            w.Write(left);
            S.Send(ms);
            Plugin.Log.LogInfo($"RunSync: {p.Name} is on deadline {p.DebtIndex}, we're on {ours}: sent ours ({(left >= 0 ? left + " rounds left for them" : "a full deadline for them")}).");
        }

        // ------------------------------------------------------------------ joiner

        private (long debt, BigInteger mult, int roundOf, int atBegin, int left)? _pending;

        public void Receive(BinaryReader r)
        {
            long debt = r.ReadInt64();
            BigInteger mult = r.ReadBig();
            int roundOf = r.ReadInt32(), atBegin = r.ReadInt32(), left = r.ReadInt32();
            if (CoopSession.IsHost) return;
            if (debt < 0 || debt > MaxDebtIndex || mult.Sign <= 0 || mult > 1_000_000
                || roundOf < 0 || roundOf > MaxRounds || atBegin < 0 || atBegin > roundOf || left < -1 || left > MaxRounds) return;
            _pending = (debt, mult, roundOf, atBegin, left);
        }

        private void TryApply()
        {
            // Not in the middle of a spin, a deadline cutscene or the death countdown: wait for a quiet moment.
            var state = SlotMachineScript.StateGet();
            if (state == SlotMachineScript.State.spinning || state == SlotMachineScript.State.bootingUp) return;
            var (debt, mult, roundOf, atBegin, left) = _pending.Value;
            _pending = null;
            GameplayData run = GameplayData.Instance;
            if (run == null || (long)GameplayData.DebtIndexGet() == debt) return; // already there
            if (S.Partner.DebtIndex != debt) return; // the host has moved on since: its next message will say where
            int total = roundOf - atBegin;
            int roundsLeft = left >= 0 ? Mathf.Min(left, total) : total;
            GameplayData.DebtIndexSet(debt);
            OutOfRangeMult(run) = mult;
            RoundOfDeadline(run) = roundOf;
            TrailAtBegin(run) = atBegin;
            Trail(run) = Mathf.Max(0, roundOf - roundsLeft);
            // Out of rounds on the old deadline: the countdown to death stops now that there are rounds again.
            if (roundsLeft > 0 && GameplayMaster.DeathCountdownHasStarted()) GameplayMaster.DeathCountdownResetRequest(true);
            Plugin.Log.LogInfo($"RunSync: caught up with the host: deadline {debt}, {roundsLeft} of {total} rounds left.");
            S.Toast($"Caught up with {S.Partner.Name}'s run: deadline {debt + 1}, {roundsLeft} rounds left.");
            SharedEconomy.Instance?.OnLinked(); // money: line up with the host now that the deadlines match
        }
    }
}
