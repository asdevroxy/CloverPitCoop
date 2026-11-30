using System;
using System.Collections.Generic;
using System.IO;
using CloverPitCoop.Net;
using Steamworks;
using Steamworks.Data;
using Panik;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>What we know about the other player, from their messages.</summary>
    internal class PartnerState
    {
        public string Name = "Partner";
        public string ModVersion = "";
        public bool InRun;
        public int RoundsLeft;
        public long DebtIndex;
        public System.Numerics.BigInteger Debt;
        public bool HasDoorKey;
        public bool ReadyToDie;
        public int Phase;
        public Vector3 CamPos;
        public Quaternion CamRot = Quaternion.identity;
        public float LastStatusTime = -999f;
    }

    /// <summary>
    /// Owns the connection and routes messages. Lives on its own DontDestroyOnLoad object.
    /// Rules of thumb: the host is the authority for the shared pool and the memory card; every player is the
    /// authority for their own machine, charms, rounds and shop.
    /// </summary>
    internal class CoopSession : MonoBehaviour
    {
        public static CoopSession Instance { get; private set; }

        public ITransport Transport { get; private set; }
        public PartnerState Partner { get; private set; } = new PartnerState();
        public bool HelloReceived { get; private set; }
        public bool PartnerDied;

        /// <summary>True while a remote action is being replayed locally; patches must not echo it back.</summary>
        public static bool ApplyingRemote;

        public static bool Active => Instance != null && Instance.IsLinked;
        public static bool IsHost => Instance?.Transport?.IsHost ?? false;

        /// <summary>Connected, handshake done, and both of us are inside a run.</summary>
        public bool IsLinked => Transport != null && Transport.IsConnected && HelloReceived;
        public bool BothInRun => IsLinked && LocalInRun && Partner.InRun && Time.unscaledTime - Partner.LastStatusTime < 10f;

        public static bool LocalInRun => GameplayMaster.instance != null && GameplayData.Instance != null;

        private float _nextHello, _nextStatus;
        private readonly List<(Action act, bool anyPhase)> _deferred = new List<(Action, bool)>();
        private readonly List<string> _toasts = new List<string>();
        private float _toastUntil;

        public static void Create()
        {
            if (Instance != null) return;
            var go = new GameObject("CloverPitCoop.Session");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            Instance = go.AddComponent<CoopSession>();
            go.AddComponent<CoopUI>();
            go.AddComponent<SharedEconomy>();
            go.AddComponent<PartnerView>();
            go.AddComponent<StationSync>();
        }

        private bool _steamHooked;
        private float _nextSteamHookTry;

        /// <summary>Steam starts after the mod loads, so the "join friend" hook is added once Steam is up.</summary>
        private void TryHookSteam()
        {
            if (_steamHooked || Time.unscaledTime < _nextSteamHookTry) return;
            _nextSteamHookTry = Time.unscaledTime + 2f;
            try
            {
                if (!SteamTransport.SteamAvailable) return;
                SteamFriends.OnGameLobbyJoinRequested += OnSteamJoinRequested;
                _steamHooked = true;
                Plugin.Log.LogInfo("Co-op: Steam invites hooked.");
            }
            catch (Exception e) { _steamHooked = true; Plugin.Log.LogWarning("Steam join hook unavailable: " + e.Message); }
        }

        // ------------------------------------------------------------------ connection control

        public void HostSteam()
        {
            Disconnect();
            var t = SteamTransport.Host();
            t.PartnerFound += SayHello;
            Transport = t;
        }

        public void InviteSteamFriend() => (Transport as SteamTransport)?.InviteOverlay();

        private void OnSteamJoinRequested(Lobby lobby, SteamId friend)
        {
            Plugin.Log.LogInfo("Steam: join requested for lobby " + lobby.Id);
            Disconnect();
            var t = SteamTransport.Join(lobby);
            t.PartnerFound += SayHello;
            Transport = t;
        }

        public void HostDirect(int port) { Disconnect(); Transport = TcpTransport.Host(port); }
        public void JoinDirect(string ip, int port) { Disconnect(); Transport = TcpTransport.Join(ip, port); }

        public void Disconnect()
        {
            if (Transport != null)
            {
                try { Transport.Dispose(); } catch (Exception e) { Plugin.Log.LogWarning("Disconnect: " + e.Message); }
            }
            Transport = null;
            HelloReceived = false;
            PartnerDied = false;
            GameRules.ResetDoor();
            _deferred.Clear();
            Partner = new PartnerState();
        }

        // ------------------------------------------------------------------ loop

        private void Update()
        {
            TryHookSteam();
            if (Transport == null) return;
            try { Transport.Poll(Handle); }
            catch (Exception e) { Plugin.Log.LogError("Receive error: " + e); }

            float now = Time.unscaledTime;
            if (!HelloReceived && now >= _nextHello && (Transport.IsConnected || Transport is SteamTransport))
            {
                _nextHello = now + 1f;
                SayHello();
            }

            if (IsLinked && now >= _nextStatus)
            {
                _nextStatus = now + 1f / 15f;
                SendStatus();
            }

            RunDeferred();
        }

        /// <summary>Runs queued remote actions (e.g. the partner cleared the deadline) once it's safe to touch the game.</summary>
        public void Defer(Action a, bool anyPhase = false) => _deferred.Add((a, anyPhase));

        private void RunDeferred()
        {
            if (_deferred.Count == 0 || !LocalInRun) return;
            bool safe = GameRules.IsSafeToApplyRemote();
            for (int i = 0; i < _deferred.Count; i++)
            {
                if (!safe && !_deferred[i].anyPhase) continue;
                Action a = _deferred[i].act;
                _deferred.RemoveAt(i);
                try { a(); } catch (Exception e) { Plugin.Log.LogError("Applying partner action failed: " + e); }
                return; // one per frame
            }
        }

        public void Toast(string text)
        {
            _toasts.Add(text);
            if (_toasts.Count > 4) _toasts.RemoveAt(0);
            _toastUntil = Time.unscaledTime + 6f;
            Plugin.Log.LogInfo("[toast] " + text);
        }

        public IReadOnlyList<string> Toasts => Time.unscaledTime < _toastUntil ? _toasts : (IReadOnlyList<string>)Array.Empty<string>();

        // ------------------------------------------------------------------ sending

        public void Send(MemoryStream ms, bool bulk = false)
        {
            if (Transport == null) return;
            try { Transport.Send(ms.ToArray(), bulk); }
            catch (Exception e) { Plugin.Log.LogWarning("Send failed: " + e.Message); }
        }

        private void SayHello()
        {
            var (ms, w) = Msg.Begin(MsgType.Hello);
            w.Write(LocalName());
            w.Write(Plugin.Version);
            Send(ms);
        }

        private static string LocalName()
        {
            try { if (SteamTransport.SteamAvailable) return SteamClient.Name; } catch { }
            return Environment.UserName;
        }

        private void SendStatus()
        {
            var (ms, w) = Msg.Begin(MsgType.Status);
            bool inRun = LocalInRun;
            w.Write(inRun);
            w.Write(inRun ? GameplayData.RoundsLeftToDeadline() : 0);
            w.Write(inRun ? (long)GameplayData.DebtIndexGet() : 0L);
            w.WriteBig(inRun ? GameplayData.DebtGet() : System.Numerics.BigInteger.Zero);
            w.Write(inRun && GameRules.LocalHasDoorKey());
            w.Write(inRun && GameRules.LocalReadyToDie);
            w.Write(inRun ? (int)GameplayMaster.GetGamePhase() : -1);
            Camera cam = CameraGame.firstInstance != null ? CameraGame.firstInstance.myCamera : Camera.main;
            w.Write(cam != null ? cam.transform.position : Vector3.zero);
            w.Write(cam != null ? cam.transform.rotation : Quaternion.identity);
            Send(ms);
        }

        // ------------------------------------------------------------------ receiving

        private void Handle(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            using (var r = new BinaryReader(new MemoryStream(data)))
            {
                var type = (MsgType)r.ReadByte();
                switch (type)
                {
                    case MsgType.Hello:
                        Partner.Name = r.ReadString();
                        Partner.ModVersion = r.ReadString();
                        bool first = !HelloReceived;
                        HelloReceived = true;
                        if (first)
                        {
                            SayHello(); // make sure they got ours too
                            Toast(Partner.Name + " connected" + (Partner.ModVersion != Plugin.Version ? $" (mod {Partner.ModVersion}, you have {Plugin.Version}!)" : "."));
                            SharedEconomy.Instance?.OnLinked();
                            GameRules.OnLinked();
                            PartnerView.Instance?.OnLinked();
                            StationSync.Instance?.OnLinked();
                        }
                        break;

                    case MsgType.Status:
                        Partner.InRun = r.ReadBoolean();
                        Partner.RoundsLeft = r.ReadInt32();
                        Partner.DebtIndex = r.ReadInt64();
                        Partner.Debt = r.ReadBig();
                        Partner.HasDoorKey = r.ReadBoolean();
                        Partner.ReadyToDie = r.ReadBoolean();
                        Partner.Phase = r.ReadInt32();
                        Partner.CamPos = r.ReadVector3();
                        Partner.CamRot = r.ReadQuaternion();
                        Partner.LastStatusTime = Time.unscaledTime;
                        break;

                    case MsgType.EconomyDelta: SharedEconomy.Instance?.ReceiveDelta(r); break;
                    case MsgType.EconomySnapshot: SharedEconomy.Instance?.ReceiveSnapshot(r); break;
                    case MsgType.GameOver: GameRules.ReceiveGameOver(); break;
                    case MsgType.SkeletonPiece: GameRules.ReceiveSkeletonPiece(r); break;
                    case MsgType.MemoryCard: GameRules.ReceiveMemoryCard(r); break;
                    case MsgType.Charms: PartnerView.Instance?.ReceiveCharms(r); break;
                    case MsgType.ScreenFrame: PartnerView.Instance?.ReceiveScreen(r); break;
                    case MsgType.StationState: StationSync.Instance?.Receive(r); break;
                    case MsgType.StationRequest: StationSync.Instance?.ResendAll(); break;
                    case MsgType.DoorReady: GameRules.ReceiveDoorReady(r); break;
                    default: Plugin.Log.LogWarning("Unknown message " + type); break;
                }
            }
        }

        private void OnDestroy() => Disconnect();
    }
}
