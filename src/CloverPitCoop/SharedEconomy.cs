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
    /// The host also re-sends its totals every couple of seconds. Each client delta carries a number and the host's
    /// totals say which one it applied last, so the client takes the host's totals plus its own not-yet-applied
    /// changes: a change lost, clamped or doubled on either side can't leave the two pools apart for good.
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

        // Client: our deltas the host hasn't confirmed yet. Host: the last client delta number we applied.
        private long _sentSeq, _hostAckSeq;
        private readonly System.Collections.Generic.List<(long seq, BigInteger c, BigInteger d, BigInteger i, long t)> _pending
            = new System.Collections.Generic.List<(long, BigInteger, BigInteger, BigInteger, long)>();
        private const int MaxPending = 1024;
        private float _nextResync;
        private const float ResyncSeconds = 2f;

        private void Awake() => Instance = this;

        private CoopSession S => CoopSession.Instance;

        public void OnLinked()
        {
            _sentSeq = 0; _hostAckSeq = 0; _pending.Clear();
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

            // Host: send our totals now and then, so the client lines up even if some change went astray.
            if (CoopSession.IsHost && Time.unscaledTime >= _nextResync)
            {
                _nextResync = Time.unscaledTime + ResyncSeconds;
                SendDelta(run); // any change of ours goes out first, so the totals below already include it
                SendSnapshot(quiet: true);
                return;
            }
            SendDelta(run);
        }

        private void SendDelta(GameplayData run)
        {
            BigInteger dc = Coins(run) - _coins, dd = Deposit(run) - _deposit, di = Interest(run) - _interest;
            long dt = Tickets(run) - _tickets;
            if (dc.IsZero && dd.IsZero && di.IsZero && dt == 0) return;

            // The deadline-clear cutscene plays on both PCs. Its vanilla bonus is paid once, by the host (the client
            // skips it in GameRules); charm procs on either PC are real gains and are shared like any other change.

            long seq = 0;
            if (!CoopSession.IsHost)
            {
                seq = ++_sentSeq;
                _pending.Add((seq, dc, dd, di, dt));
                if (_pending.Count > MaxPending) _pending.RemoveAt(0);
            }
            var (ms, w) = Msg.Begin(MsgType.EconomyDelta);
            w.WriteBig(dc); w.WriteBig(dd); w.WriteBig(di); w.Write(dt);
            w.Write(seq);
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
            long seq = r.ReadInt64();
            GameplayData run = GameplayData.Instance;
            if (CoopSession.IsHost && seq > _hostAckSeq) _hostAckSeq = seq;
            if (run == null || _waitingForSnapshot)
            {
                if (run == null) Plugin.Log.LogInfo($"SharedEconomy: partner change {dc} coins dropped (no run here).");
                return; // the snapshot will include it
            }
            if ((Coins(run) + dc).Sign < 0 || (Deposit(run) + dd).Sign < 0)
                Plugin.Log.LogInfo($"SharedEconomy: partner change {dc} coins / {dd} deposit took us below zero; clamped.");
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

        public void SendSnapshot(bool quiet = false)
        {
            GameplayData run = GameplayData.Instance;
            if (run == null || S == null) return;
            ResetBaseline();
            var (ms, w) = Msg.Begin(MsgType.EconomySnapshot);
            w.Write(true);
            w.WriteBig(_coins); w.WriteBig(_deposit); w.WriteBig(_interest); w.Write(_tickets);
            w.WriteBig(GameplayData.DebtIndexGet());
            w.Write(_hostAckSeq);
            w.Write(quiet);
            S.Send(ms);
        }

        public void ReceiveSnapshot(BinaryReader r)
        {
            bool isData = r.ReadBoolean();
            if (!isData)
            {
                if (CoopSession.IsHost) { if (GameplayData.Instance != null) SendDelta(GameplayData.Instance); SendSnapshot(); }
                return;
            }
            if (CoopSession.IsHost) return; // only the host's numbers count
            BigInteger c = r.ReadBig(), d = r.ReadBig(), i = r.ReadBig();
            long t = r.ReadInt64();
            BigInteger hostDebtIndex = r.ReadBig();
            long ack = r.ReadInt64();
            bool quiet = r.ReadBoolean();
            GameplayData run = GameplayData.Instance;
            if (run == null) return;
            // A routine re-check while we wait for a full sync, or from a different deadline: leave it to the full one.
            if (quiet && (_waitingForSnapshot || hostDebtIndex != GameplayData.DebtIndexGet())) return;
            // Our changes the host hasn't applied yet are still on their way to it: keep them on top of its totals.
            // Changes made on this PC since our last delta go out first, so they aren't lost by the overwrite.
            if (!_waitingForSnapshot) SendDelta(run);
            _pending.RemoveAll(p => p.seq <= ack);
            BigInteger pc = BigInteger.Zero, pd = BigInteger.Zero, pi = BigInteger.Zero; long pt = 0;
            foreach (var p in _pending) { pc += p.c; pd += p.d; pi += p.i; pt += p.t; }
            BigInteger nc = Clamp(c + pc), nd = Clamp(d + pd), ni = Clamp(i + pi);
            long nt = System.Math.Max(0, t + pt);
            if (quiet && (nc != Coins(run) || nd != Deposit(run)))
                Plugin.Log.LogInfo($"SharedEconomy: corrected from the host: coins {Coins(run)} -> {nc}, deposit {Deposit(run)} -> {nd}.");
            Coins(run) = nc; Deposit(run) = nd; Interest(run) = ni; Tickets(run) = nt;
            ResetBaseline();
            _waitingForSnapshot = false;
            if (quiet) return;
            if (hostDebtIndex != GameplayData.DebtIndexGet())
                S.Toast("You and the host are on different deadlines: catching up with the host's run...");
            else
                S.Toast("Shared money synced with the host.");
        }
    }
}
