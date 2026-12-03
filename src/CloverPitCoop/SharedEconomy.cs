using System.IO;
using System.Numerics;
using CloverPitCoop.Net;
using HarmonyLib;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// One shared pool of coins, deposit, interest and clover tickets.
    /// Every frame we compare the game's fields with what we last saw; any change made on this PC is sent to the
    /// partner as a delta, and the partner's deltas are added straight to our fields. Deltas (not totals) mean two
    /// players spending at the same moment both get deducted. The host's numbers win when a run (re)links.
    /// </summary>
    internal class SharedEconomy : MonoBehaviour
    {
        public static SharedEconomy Instance { get; private set; }

        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> Coins = AccessTools.FieldRefAccess<GameplayData, BigInteger>("coins");
        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> Deposit = AccessTools.FieldRefAccess<GameplayData, BigInteger>("depositedCoins");
        private static readonly AccessTools.FieldRef<GameplayData, BigInteger> Interest = AccessTools.FieldRefAccess<GameplayData, BigInteger>("interestEarned");
        private static readonly AccessTools.FieldRef<GameplayData, long> Tickets = AccessTools.FieldRefAccess<GameplayData, long>("cloverTickets");

        private GameplayData _run;
        private BigInteger _coins, _deposit, _interest;
        private long _tickets;
        private bool _waitingForSnapshot;
        private float _waitSince;
        private float _lastSnapshotAnswer = -999f;

        private void Awake() => Instance = this;

        private CoopSession S => CoopSession.Instance;

        public void OnLinked()
        {
            ResetBaseline();
            if (CoopSession.IsHost) SendSnapshot();
            else RequestSnapshot();
        }

        private void LateUpdate()
        {
            GameplayData run = GameplayData.Instance;
            if (run != _run)
            {
                // New run (or a save was loaded): take the new numbers as the baseline, then line up with the host.
                _run = run;
                ResetBaseline();
                if (run != null) GameRules.OnLocalNewRun();
                if (run != null && S != null && S.IsLinked)
                {
                    if (CoopSession.IsHost) SendSnapshot();
                    else RequestSnapshot();
                }
                return;
            }
            if (_waitingForSnapshot && S != null && S.IsLinked && Time.unscaledTime - _waitSince > 5f) RequestSnapshot(); // lost, or the host wasn't in a run yet
            if (run == null || S == null || !S.IsLinked || _waitingForSnapshot) return;

            BigInteger dc = Coins(run) - _coins, dd = Deposit(run) - _deposit, di = Interest(run) - _interest;
            long dt = Tickets(run) - _tickets;
            if (dc.IsZero && dd.IsZero && di.IsZero && dt == 0) return;

            // The deadline-clear cutscene plays on both PCs. Its vanilla bonus is paid once, by the host (the client
            // skips it in GameRules); charm procs on either PC are real gains and are shared like any other change.

            var (ms, w) = Msg.Begin(MsgType.EconomyDelta);
            w.WriteBig(dc); w.WriteBig(dd); w.WriteBig(di); w.Write(dt);
            S.Send(ms);
            ResetBaseline();
        }

        private void ResetBaseline()
        {
            GameplayData run = GameplayData.Instance;
            if (run == null) return;
            _coins = Coins(run); _deposit = Deposit(run); _interest = Interest(run); _tickets = Tickets(run);
        }

        public void ReceiveDelta(BinaryReader r)
        {
            BigInteger dc = r.ReadBig(), dd = r.ReadBig(), di = r.ReadBig();
            long dt = r.ReadInt64();
            GameplayData run = GameplayData.Instance;
            if (run == null || _waitingForSnapshot) return; // the snapshot will include it
            Coins(run) = Clamp(Coins(run) + dc); _coins = Clamp(_coins + dc);
            Deposit(run) = Clamp(Deposit(run) + dd); _deposit = Clamp(_deposit + dd);
            Interest(run) = Clamp(Interest(run) + di); _interest = Clamp(_interest + di);
            Tickets(run) = System.Math.Max(0, Tickets(run) + dt); _tickets = System.Math.Max(0, _tickets + dt);
        }

        private static BigInteger Clamp(BigInteger v) => v.Sign < 0 ? BigInteger.Zero : v;

        private void RequestSnapshot()
        {
            if (GameplayData.Instance == null) return;
            _waitingForSnapshot = true;
            _waitSince = Time.unscaledTime;
            var (ms, w) = Msg.Begin(MsgType.EconomySnapshot);
            w.Write(false); // request
            S.Send(ms);
        }

        public void SendSnapshot()
        {
            GameplayData run = GameplayData.Instance;
            if (run == null || S == null) return;
            ResetBaseline();
            var (ms, w) = Msg.Begin(MsgType.EconomySnapshot);
            w.Write(true);
            w.WriteBig(_coins); w.WriteBig(_deposit); w.WriteBig(_interest); w.Write(_tickets);
            w.WriteBig(GameplayData.DebtIndexGet());
            S.Send(ms);
        }

        public void ReceiveSnapshot(BinaryReader r)
        {
            bool isData = r.ReadBoolean();
            if (!isData)
            {
                // Answer requests at most once a second, however often the partner asks.
                if (CoopSession.IsHost && Time.unscaledTime - _lastSnapshotAnswer >= 1f)
                {
                    _lastSnapshotAnswer = Time.unscaledTime;
                    SendSnapshot();
                }
                return;
            }
            if (CoopSession.IsHost) return; // only the host's numbers count
            BigInteger c = r.ReadBig(), d = r.ReadBig(), i = r.ReadBig();
            long t = r.ReadInt64();
            BigInteger hostDebtIndex = r.ReadBig();
            GameplayData run = GameplayData.Instance;
            if (run == null) return;
            Coins(run) = c; Deposit(run) = d; Interest(run) = i; Tickets(run) = t;
            ResetBaseline();
            _waitingForSnapshot = false;
            if (hostDebtIndex != GameplayData.DebtIndexGet())
                S.Toast("You and the host are on different deadlines. Start new runs together for a clean game.");
            else
                S.Toast("Shared money synced with the host.");
        }
    }
}
