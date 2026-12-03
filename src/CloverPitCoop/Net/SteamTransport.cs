using System;
using System.Linq;
using Steamworks;
using Steamworks.Data;

namespace CloverPitCoop.Net
{
    /// <summary>
    /// Steam transport: a friends-only lobby of two (so invites and "Join game" work from the Steam overlay)
    /// plus Steam's relayed P2P packets, so nobody has to forward ports. Uses the Facepunch.Steamworks copy
    /// that ships with the game.
    /// </summary>
    internal sealed class SteamTransport : ITransport
    {
        private const int ChannelMain = 0;
        private const int ChannelBulk = 1;
        public const string LobbyKey = "cpcoop";

        private Lobby? _lobby;
        private SteamId _partner;
        private bool _helloSeen;
        private string _status;

        public bool IsHost { get; }
        public bool IsConnected => _partner.IsValid && _helloSeen;
        public string PartnerName { get; private set; } = "Partner";
        public string Status => _status;
        public string PartnerId => _partner.IsValid ? "steam:" + _partner.Value : "";

        /// <summary>Raised when the partner's first packet arrives (so the session can say hello back).</summary>
        public event Action PartnerFound;
        public bool HasLobby => _lobby.HasValue;

        private SteamTransport(bool host)
        {
            IsHost = host;
            SteamNetworking.OnP2PSessionRequest += OnSessionRequest;
            SteamMatchmaking.OnLobbyMemberJoined += OnMemberJoined;
            SteamMatchmaking.OnLobbyMemberLeave += OnMemberLeft;
            SteamMatchmaking.OnLobbyMemberDisconnected += OnMemberLeft;
        }

        public static bool SteamAvailable
        {
            get { try { return SteamClient.IsValid; } catch { return false; } }
        }

        public static SteamTransport Host()
        {
            var t = new SteamTransport(true) { _status = "Creating Steam lobby..." };
            t.CreateLobby();
            return t;
        }

        public static SteamTransport Join(Lobby lobby)
        {
            var t = new SteamTransport(false) { _status = "Joining Steam lobby..." };
            t.JoinLobby(lobby);
            return t;
        }

        private async void CreateLobby()
        {
            try
            {
                Lobby? lobby = await SteamMatchmaking.CreateLobbyAsync(2);
                if (!lobby.HasValue) { _status = "Could not create a Steam lobby."; return; }
                Lobby l = lobby.Value;
                if (Plugin.Cfg.connection.steamLobbyFriendsOnly) l.SetFriendsOnly(); else l.SetPrivate(); // invite-only
                l.SetJoinable(true);
                l.SetData(LobbyKey, Plugin.Version);
                _lobby = l;
                _status = _readyStatus;
            }
            catch (Exception e) { _status = "Lobby error: " + e.Message; }
        }

        private async void JoinLobby(Lobby lobby)
        {
            try
            {
                RoomEnter r = await lobby.Join();
                if (r != RoomEnter.Success) { _status = "Could not join: " + r; return; }
                _lobby = lobby;
                string theirVersion = lobby.GetData(LobbyKey);
                if (!string.IsNullOrEmpty(theirVersion) && theirVersion != Plugin.Version)
                    _status = $"Warning: host has mod {theirVersion}, you have {Plugin.Version}.";
                Friend owner = lobby.Owner;
                _partner = owner.Id;
                PartnerName = CoopSession.CleanName(owner.Name);
                SteamNetworking.AllowP2PPacketRelay(true);
                _status = "Joined " + PartnerName + "'s lobby. Connecting...";
                PartnerFound?.Invoke();
            }
            catch (Exception e) { _status = "Join error: " + e.Message; }
        }

        public void InviteOverlay()
        {
            if (_lobby.HasValue) SteamFriends.OpenGameInviteOverlay(_lobby.Value.Id);
        }

        private void OnMemberJoined(Lobby lobby, Friend friend)
        {
            if (!IsHost || !_lobby.HasValue || lobby.Id != _lobby.Value.Id || friend.Id == SteamClient.SteamId) return;
            if (BanList.IsBanned("steam:" + friend.Id.Value))
            {
                // Steam lobbies can't kick, and a banned player would take the second seat: start a fresh lobby.
                Plugin.Log.LogInfo("Steam: banned player tried to join; making a new lobby.");
                ResetLobby("A banned player tried to join. New lobby ready: invite again.");
                return;
            }
            _partner = friend.Id;
            PartnerName = CoopSession.CleanName(friend.Name);
            SteamNetworking.AllowP2PPacketRelay(true);
            _status = PartnerName + " joined. Connecting...";
            PartnerFound?.Invoke();
        }

        private void OnMemberLeft(Lobby lobby, Friend friend)
        {
            if (!_lobby.HasValue || lobby.Id != _lobby.Value.Id || friend.Id != _partner) return;
            _status = PartnerName + " left.";
            _helloSeen = false;
            _partner = default;
        }

        private void OnSessionRequest(SteamId id)
        {
            // Only accept the person in our lobby, and never a banned one.
            if (BanList.IsBanned("steam:" + id.Value)) return;
            if (_lobby.HasValue && _lobby.Value.Members.Any(m => m.Id == id))
                SteamNetworking.AcceptP2PSessionWithUser(id);
        }

        public void Poll(Action<byte[]> onMessage)
        {
            for (int ch = 0; ch <= ChannelBulk; ch++)
            {
                while (SteamNetworking.IsP2PPacketAvailable(ch))
                {
                    P2Packet? p = SteamNetworking.ReadP2PPacket(ch);
                    if (!p.HasValue) break;
                    if (p.Value.SteamId != _partner || BanList.IsBanned(PartnerId)) continue;
                    if (!_helloSeen) { _helloSeen = true; _status = "Connected to " + PartnerName; }
                    onMessage(p.Value.Data);
                }
            }
        }

        /// <summary>Sends even before the handshake completes, so the hello can get through.</summary>
        public void Send(byte[] message, bool bulk = false)
        {
            if (!_partner.IsValid) return;
            SteamNetworking.SendP2PPacket(_partner, message, message.Length, bulk ? ChannelBulk : ChannelMain, P2PSend.Reliable);
        }

        public void DropPartner()
        {
            if (_partner.IsValid) SteamNetworking.CloseP2PSessionWithUser(_partner);
            _partner = default;
            _helloSeen = false;
            if (IsHost) ResetLobby("Lobby ready. Invite a friend.");
            else { _lobby?.Leave(); _lobby = null; _status = "Left the lobby."; }
        }

        /// <summary>Host: leave the current lobby (and whoever is in it) and open a new one.</summary>
        private void ResetLobby(string readyStatus)
        {
            if (_partner.IsValid) SteamNetworking.CloseP2PSessionWithUser(_partner);
            _partner = default;
            _helloSeen = false;
            _lobby?.Leave();
            _lobby = null;
            _readyStatus = readyStatus;
            _status = "Making a new lobby...";
            CreateLobby();
        }

        private string _readyStatus = "Lobby ready. Invite a friend.";

        public void Dispose()
        {
            SteamNetworking.OnP2PSessionRequest -= OnSessionRequest;
            SteamMatchmaking.OnLobbyMemberJoined -= OnMemberJoined;
            SteamMatchmaking.OnLobbyMemberLeave -= OnMemberLeft;
            SteamMatchmaking.OnLobbyMemberDisconnected -= OnMemberLeft;
            if (_partner.IsValid) SteamNetworking.CloseP2PSessionWithUser(_partner);
            _lobby?.Leave();
        }
    }
}
