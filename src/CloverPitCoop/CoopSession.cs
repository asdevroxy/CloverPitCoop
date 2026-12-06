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
        public bool HasDlc;     // they own the DLC: their own claim (from the hello), not verified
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
            Plugin.Cfg.Changed += Instance.OnConfigChanged;
            go.AddComponent<CoopUI>();
            go.AddComponent<SharedEconomy>();
            go.AddComponent<PartnerView>();
            go.AddComponent<StationSync>();
            go.AddComponent<SlotScreenSync>();
            go.AddComponent<RunSync>();
            go.AddComponent<PartnerPhone>();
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
            if (BanList.IsBanned("steam:" + friend.Value) || BanList.IsBanned("steam:" + lobby.Owner.Id.Value))
            {
                Toast("That player is on your ban list.");
                return;
            }
            Plugin.Log.LogInfo("Steam: join requested for lobby " + lobby.Id);
            Disconnect();
            var t = SteamTransport.Join(lobby);
            t.PartnerFound += SayHello;
            Transport = t;
        }

        // ------------------------------------------------------------------ managing the partner

        public enum RemoveKind { Kick, BanSession, BanPermanent }

        /// <summary>Removes the partner. The host stays open for someone else; a client leaves.</summary>
        public void RemovePartner(RemoveKind kind)
        {
            if (Transport == null) return;
            string id = Transport.PartnerId;
            string name = Partner.Name;
            if (kind == RemoveKind.BanSession) BanList.BanSession(id);
            if (kind == RemoveKind.BanPermanent) BanList.BanPermanent(id, name);
            if (kind != RemoveKind.Kick && string.IsNullOrEmpty(id)) Toast("Couldn't tell who they are, so only kicked them.");

            var (ms, w) = Msg.Begin(MsgType.Kick);
            w.Write(kind == RemoveKind.Kick ? "kicked" : kind == RemoveKind.BanSession ? "banned for this session" : "banned");
            Send(ms);
            ITransport t = Transport;
            if (HelloReceived) Unlink(kind == RemoveKind.Kick ? $"Kicked {name}." : $"Banned {name}" + (kind == RemoveKind.BanPermanent ? "." : " for this session."));
            StartCoroutine(DropSoon(t)); // give the kick message a moment to arrive
            if (!t.IsHost) { Transport = null; }
        }

        private System.Collections.IEnumerator DropSoon(ITransport t)
        {
            float until = Time.unscaledTime + 0.5f;
            while (Time.unscaledTime < until) yield return null;
            try
            {
                if (t.IsHost) t.DropPartner();
                else t.Dispose();
            }
            catch (Exception e) { Plugin.Log.LogWarning("Dropping partner: " + e.Message); }
        }

        public const byte JoinDeniedDlcCard = 1;
        private float _lastDeny = -999f;

        /// <summary>
        /// Host: the partner can't play our DLC memory card. Tell them why, tell ourselves, and hang up
        /// (a Steam host opens a fresh lobby, as after a kick).
        /// </summary>
        public void DenyForDlc(string who, RunModifierScript.Identifier card)
        {
            if (Transport == null || !IsHost) return;
            if (Time.unscaledTime - _lastDeny < 3f) return; // the joiner's repeated hellos get one answer
            _lastDeny = Time.unscaledTime;
            var (ms, w) = Msg.Begin(MsgType.JoinDenied);
            w.Write(JoinDeniedDlcCard);
            w.Write(card.ToString());
            Send(ms);
            string msg = $"{who} can't join: your memory card \"{Dlc.CardLabel(card)}\" is from the Unholy Fusion DLC, and they don't own it.";
            if (HelloReceived) Unlink(msg); else Toast(msg);
            StartCoroutine(DropSoon(Transport));
        }

        public void HostDirect(int port) { Disconnect(); Transport = TcpTransport.Host(port, Plugin.Cfg.connection.directPassword); }
        public void JoinDirect(string ip, int port) { Disconnect(); Transport = TcpTransport.Join(ip, port, Plugin.Cfg.connection.directPassword); }

                private float _lastRelink = -999f;
        private bool _versionWarned;

        /// <summary>Partner gone but the transport stays open: forget their state and keep saying hello, so they can come back.</summary>
        private void Unlink(string why)
        {
            HelloReceived = false;
            PartnerDied = false;
            GameRules.ResetDoor();
            _deferred.Clear();
            Partner = new PartnerState();
            Plugin.Cfg.SetHostShared(null); // back to our own settings
            Toast(why);
        }

        public void Disconnect()
        {
            if (Transport != null)
            {
                try { Transport.Dispose(); } catch (Exception e) { Plugin.Log.LogWarning("Disconnect: " + e.Message); }
            }
            Transport = null;
            HelloReceived = false;
            Plugin.Cfg?.SetHostShared(null);
            PartnerDied = false;
            GameRules.ResetDoor();
            _deferred.Clear();
            Partner = new PartnerState();
            _versionWarned = false;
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

            // Partner lost: the transport says so, or nothing has arrived for a while (crash, frozen game).
            if (HelloReceived && (!Transport.IsConnected || (Partner.LastStatusTime > 0f && now - Partner.LastStatusTime > Plugin.Cfg.sync.partnerTimeoutSeconds)))
                Unlink(Transport.IsConnected ? Partner.Name + " stopped responding." : Partner.Name + " disconnected.");

            if (IsLinked && now >= _nextStatus)
            {
                _nextStatus = now + 1f / Plugin.Cfg.sync.statusPerSecond;
                SendStatus();
            }

            RunDeferred();
        }

        /// <summary>Runs queued remote actions (e.g. the partner cleared the deadline) once it's safe to touch the game.</summary>
        public void Defer(Action a, bool anyPhase = false)
        {
            if (_deferred.Count >= 64) { Plugin.Log.LogWarning("Co-op: too many queued partner actions, dropping one."); return; }
            _deferred.Add((a, anyPhase));
        }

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
            while (_toasts.Count > Plugin.Cfg.ui.maxToasts) _toasts.RemoveAt(0);
            _toastUntil = Time.unscaledTime + Plugin.Cfg.ui.toastSeconds;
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

        /// <summary>Host: our rules and layout are the ones both players use.</summary>
        public void SendSettings()
        {
            if (!IsHost || !IsLinked) return;
            var (ms, w) = Msg.Begin(MsgType.Settings);
            w.Write(Plugin.Cfg.SharedJson());
            Send(ms);
        }

        private void OnConfigChanged()
        {
            if (IsHost && IsLinked) SendSettings();
        }

        private void SayHello()
        {
            var (ms, w) = Msg.Begin(MsgType.Hello);
            w.Write(LocalName());
            w.Write(Plugin.Version);
            // Ownership, not our own rule: once linked the joiner plays by the host's rules anyway.
            w.Write(Dlc.LocalOwns);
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
            try { HandleUnsafe(data); }
            catch (Exception e) { Plugin.Log.LogWarning("Co-op: bad message from partner skipped: " + e.Message); }
        }

        /// <summary>Partner names end up in UI text: no rich-text tags, sane length.</summary>
        public static string CleanName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "Partner";
            if (n.Length > 256) n = n.Substring(0, 256);
            var sb = new System.Text.StringBuilder(n.Length);
            foreach (char ch in n)
            {
                if (ch == '<' || ch == '>') continue;                                  // no rich-text tags
                sb.Append(char.IsControl(ch) ? ' ' : ch); // no \r, \n, tabs... (names go into the ban file, one per line)
            }
            n = sb.ToString().Trim();
            if (n.Length > 32) n = n.Substring(0, 32);
            return n.Length == 0 ? "Partner" : n;
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        private void HandleUnsafe(byte[] data)
        {
            if (data == null || data.Length == 0) return;
            using (var r = new BinaryReader(new MemoryStream(data)))
            {
                var type = (MsgType)r.ReadByte();
                // Nothing but the hello counts until the handshake (and its version check) has passed.
                // (JoinDenied is the exception: a host turns a joiner away before linking.)
                if (!HelloReceived && type != MsgType.Hello && type != MsgType.JoinDenied) return;
                switch (type)
                {
                    case MsgType.Hello:
                    {
                        string name = CleanName(r.ReadString());
                        string version = r.ReadString();
                        // Every release changes the messages, so both players must run the same mod version.
                        if (version != Plugin.Version && Plugin.Cfg.sync.requireSameModVersion)
                        {
                            if (!_versionWarned) { _versionWarned = true; Toast($"{name} has co-op mod {CleanName(version)}, you have {Plugin.Version}. Both players need the same version."); }
                            return;
                        }
                        bool partnerDlc = r.ReadBoolean();
                        // On Steam, show the name Steam vouches for, not the one the partner typed into their hello.
                        if (Transport is SteamTransport && !string.IsNullOrEmpty(Transport.PartnerName)) name = Transport.PartnerName;
                        // A joiner without the DLC can't play the host's DLC memory card: turn them away.
                        if (IsHost && !partnerDlc && GameRules.HostDlcCard(out RunModifierScript.Identifier dlcCard))
                        {
                            DenyForDlc(name, dlcCard);
                            return;
                        }
                        Partner.HasDlc = partnerDlc;
                        Partner.Name = name;
                        Partner.ModVersion = CleanName(version);
                        bool first = !HelloReceived;
                        // A hello while already linked means the partner restarted their side: link again (rate-limited,
                        // so the two hellos can't ping-pong forever).
                        if (!first && Time.unscaledTime - _lastRelink < 3f) break;
                        HelloReceived = true;
                        _lastRelink = Time.unscaledTime;
                        Partner.LastStatusTime = Time.unscaledTime;
                        SayHello(); // make sure they got ours too
                        if (first) Toast(Partner.Name + " connected.");
                        if (IsHost) SendSettings();
                        SharedEconomy.Instance?.OnLinked();
                        GameRules.OnLinked();
                        PartnerView.Instance?.OnLinked();
                        StationSync.Instance?.OnLinked();
                        PartnerPhone.Instance?.OnLinked();
                        // Station data rides Steam's unordered bulk channel, so some of it can beat the hello here and is
                        // ignored (nothing counts before the handshake). Ask for a full copy now that we're linked.
                        if (first) Send(Msg.Begin(MsgType.StationRequest).ms);
                        break;
                    }

                    case MsgType.Status:
                        Partner.InRun = r.ReadBoolean();
                        Partner.RoundsLeft = r.ReadInt32();
                        Partner.DebtIndex = r.ReadInt64();
                        Partner.Debt = r.ReadBig();
                        Partner.HasDoorKey = r.ReadBoolean();
                        Partner.ReadyToDie = r.ReadBoolean();
                        Partner.Phase = r.ReadInt32();
                        Vector3 cp = r.ReadVector3();
                        Quaternion cr = r.ReadQuaternion();
                        if (Finite(cp) && Finite(new Vector3(cr.x, cr.y, cr.z)) && !float.IsNaN(cr.w)) { Partner.CamPos = cp; Partner.CamRot = cr; }
                        Partner.LastStatusTime = Time.unscaledTime;
                        break;

                    case MsgType.EconomyDelta: SharedEconomy.Instance?.ReceiveDelta(r); break;
                    case MsgType.EconomySnapshot: SharedEconomy.Instance?.ReceiveSnapshot(r); break;
                    case MsgType.GameOver: GameRules.ReceiveGameOver(); break;
                    case MsgType.SkeletonPiece: GameRules.ReceiveSkeletonPiece(r); break;
                    case MsgType.MemoryCard: GameRules.ReceiveMemoryCard(r); break;
                    case MsgType.Charms: PartnerView.Instance?.ReceiveCharms(r); break;
                    case MsgType.Card: PartnerView.Instance?.ReceiveCard(r); break;
                    case MsgType.ScreenFrame: PartnerView.Instance?.ReceiveScreen(r); break;
                    case MsgType.StationState: StationSync.Instance?.Receive(r); break;
                    case MsgType.ScreenSymbols: SlotScreenSync.Instance?.Receive(r); break;
                    case MsgType.RunState: RunSync.Instance?.Receive(r); break;
                    case MsgType.ScreenEffect: SlotScreenSync.Instance?.ReceiveEffect(r); break;
                    case MsgType.PhoneHistory: PartnerPhone.Instance?.Receive(r); break;
                    case MsgType.StationRequest:
                        StationSync.Instance?.ResendAll();
                        break;
                    case MsgType.DoorReady: GameRules.ReceiveDoorReady(r); break;
                    case MsgType.Sound: PartnerSounds.Receive(r); break;
                    case MsgType.Kick:
                    {
                        string reason = CleanName(r.ReadString());
                        string who = Partner.Name;
                        if (IsHost)
                        {
                            // The client left (or blocked us): keep hosting for someone else.
                            if (HelloReceived) Unlink($"{who} left the game.");
                            Transport.DropPartner();
                            return;
                        }
                        Disconnect();
                        Toast($"{who} removed you from the game ({reason}).");
                        return;
                    }
                    case MsgType.JoinDenied:
                    {
                        if (IsHost) break; // only a host turns people away
                        byte reason = r.ReadByte();
                        string detail = r.ReadString();
                        string host = HelloReceived ? Partner.Name : CleanName(Transport?.PartnerName);
                        if (host == "Partner") host = "the host";
                        string why;
                        if (reason == JoinDeniedDlcCard)
                        {
                            string card = GameRules.TryParseId(detail, out RunModifierScript.Identifier id) && Dlc.IsDlcCard(id) ? "\"" + Dlc.CardLabel(id) + "\"" : "a DLC card";
                            why = $"they're playing the memory card {card} from the Unholy Fusion DLC, and you don't own the DLC.";
                        }
                        else why = "they turned you away.";
                        Disconnect();
                        Toast($"Can't join {host}: {why}");
                        return;
                    }
                    case MsgType.Settings:
                    {
                        string json = r.ReadString();
                        if (IsHost || json.Length > 65536) break;
                        bool firstTime = !Plugin.Cfg.UsingHostSettings;
                        Plugin.Cfg.SetHostShared(json); // in memory only: our own file is left alone
                        if (firstTime) Toast($"Playing by {Partner.Name}'s rules and layout.");
                        break;
                    }
                    default: Plugin.Log.LogWarning("Unknown message " + type); break;
                }
            }
        }

        private void OnDestroy() => Disconnect();
    }
}
