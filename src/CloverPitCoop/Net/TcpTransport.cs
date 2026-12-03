using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CloverPitCoop.Net
{
    /// <summary>
    /// Direct-connection transport for LAN play and testing without Steam (e.g. two copies on one PC).
    /// Length-prefixed frames over one TCP socket; reading happens on a background thread.
    ///
    /// Before any game message is read, both sides prove they know the shared password (connection.directPassword)
    /// with a challenge-response (HMAC-SHA256 over random nonces), so the password itself never crosses the wire.
    /// Traffic after that is NOT encrypted: anyone on the path can read it.
    /// </summary>
    internal sealed class TcpTransport : ITransport
    {
        /// <summary>Largest single frame. Screen frames are at most 1 MB; everything else is far smaller.</summary>
        private const int MaxFrameBytes = 2 * 1024 * 1024;
        /// <summary>Most bytes waiting to be handled at once. A partner sending faster than this is dropped.</summary>
        private const long MaxInboxBytes = 32L * 1024 * 1024;
        private const int MaxInboxMessages = 20000;
        private const int HandshakeTimeoutMs = 10000;
        private const int NonceBytes = 32;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("CPCOOP-AUTH1");

        private readonly ConcurrentQueue<byte[]> _inbox = new ConcurrentQueue<byte[]>();
        private long _inboxBytes;
        private readonly object _sendLock = new object();
        private TcpListener _listener;
        private TcpClient _client;
        private NetworkStream _stream;
        private Thread _thread;
        private volatile bool _connected;
        private volatile bool _disposed;
        private volatile string _status;
        private byte[] _key;

        public bool IsHost { get; }
        public bool IsConnected => _connected;
        public string PartnerName { get; set; } = "Partner";
        public string Status => _status;
        public string PartnerId => _partnerId ?? "";
        private volatile string _partnerId;
        private int _port;

        private TcpTransport(bool host, string password)
        {
            IsHost = host;
            _key = Encoding.UTF8.GetBytes(password ?? "");
        }

        public static TcpTransport Host(int port, string password)
        {
            var t = new TcpTransport(true, password) { _port = port };
            t._listener = new TcpListener(IPAddress.Any, port);
            t._listener.Start();
            string waiting = string.IsNullOrEmpty(password)
                ? $"Waiting for a partner on port {port} (no password set: anyone who can reach this port can join)..."
                : $"Waiting for a partner on port {port}...";
            t._status = waiting;
            // One partner at a time. Banned addresses are hung up on; when the partner leaves (or is kicked)
            // the host goes back to waiting for someone else.
            t._thread = new Thread(() =>
            {
                try
                {
                    while (!t._disposed)
                    {
                        var c = t._listener.AcceptTcpClient();
                        string id = "ip:" + ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                        if (BanList.IsBanned(id)) { try { c.Close(); } catch { } continue; }
                        if (!t.Handshake(c))
                        {
                            try { c.Close(); } catch { }
                            Plugin.Log.LogWarning("Direct: refused a connection from " + id + " (wrong password or not the co-op mod).");
                            Thread.Sleep(1000); // slows down password guessing
                            continue;
                        }
                        t._partnerId = id;
                        t.Attach(c); // returns when the partner is gone
                        t._partnerId = null;
                        if (!t._disposed) t._status = "Partner left. " + waiting;
                    }
                }
                catch (Exception e) { if (!t._disposed) t._status = "Host error: " + e.Message; }
            }) { IsBackground = true, Name = "cpcoop-tcp-accept" };
            t._thread.Start();
            return t;
        }

        public static TcpTransport Join(string address, int port, string password)
        {
            var t = new TcpTransport(false, password) { _status = $"Connecting to {address}:{port}..." };
            t._thread = new Thread(() =>
            {
                try
                {
                    var c = new TcpClient();
                    c.Connect(address, port);
                    t._partnerId = "ip:" + ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                    if (BanList.IsBanned(t._partnerId)) { c.Close(); t._status = "That host is on your ban list."; return; }
                    if (!t.Handshake(c)) { try { c.Close(); } catch { } t._status = "Could not connect: wrong password, or that isn't a co-op host."; return; }
                    t.Attach(c);
                }
                catch (Exception e) { if (!t._disposed) t._status = "Could not connect: " + e.Message; }
            }) { IsBackground = true, Name = "cpcoop-tcp-connect" };
            t._thread.Start();
            return t;
        }

        /// <summary>
        /// Mutual challenge-response: each side sends a random nonce and answers the other's with
        /// HMAC-SHA256(password, magic | role | theirNonce | ourNonce). Fails closed on any error or timeout.
        /// </summary>
        private bool Handshake(TcpClient c)
        {
            // Hard deadline for the whole exchange: a peer trickling one byte at a time can't hold the host's
            // accept thread (and so the seat) for longer than this.
            int done = 0;
            using (new Timer(_ => { if (Interlocked.CompareExchange(ref done, 0, 0) == 0) { try { c.Close(); } catch { } } }, null, HandshakeTimeoutMs, Timeout.Infinite))
            try
            {
                c.ReceiveTimeout = HandshakeTimeoutMs;
                c.SendTimeout = HandshakeTimeoutMs;
                var s = c.GetStream();
                byte[] mine = new byte[NonceBytes];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(mine);
                WriteAll(s, Magic);
                WriteAll(s, mine);
                byte[] theirMagic = ReadExactly(s, Magic.Length);
                if (!FixedEquals(theirMagic, Magic)) return false;
                byte[] theirs = ReadExactly(s, NonceBytes);
                if (FixedEquals(theirs, mine)) return false; // reflected nonce
                // Our proof binds our role, so the other side can't just echo it back.
                WriteAll(s, Proof(IsHost ? (byte)'H' : (byte)'C', theirs, mine));
                byte[] got = ReadExactly(s, 32);
                byte[] want = Proof(IsHost ? (byte)'C' : (byte)'H', mine, theirs);
                if (!FixedEquals(got, want)) return false;
                Interlocked.Exchange(ref done, 1);
                c.ReceiveTimeout = 0; // the read loop blocks for as long as the game runs
                c.SendTimeout = 0;
                return c.Connected;
            }
            catch { return false; }
        }

        private byte[] Proof(byte role, byte[] challenge, byte[] own)
        {
            using (var h = new HMACSHA256(_key))
            {
                var buf = new byte[Magic.Length + 1 + challenge.Length + own.Length];
                Buffer.BlockCopy(Magic, 0, buf, 0, Magic.Length);
                buf[Magic.Length] = role;
                Buffer.BlockCopy(challenge, 0, buf, Magic.Length + 1, challenge.Length);
                Buffer.BlockCopy(own, 0, buf, Magic.Length + 1 + challenge.Length, own.Length);
                return h.ComputeHash(buf);
            }
        }

        private static void WriteAll(Stream s, byte[] b) => s.Write(b, 0, b.Length);

        private static byte[] ReadExactly(Stream s, int n)
        {
            var b = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = s.Read(b, got, n - got);
                if (r <= 0) throw new IOException("connection closed");
                got += r;
            }
            return b;
        }

        /// <summary>Constant-time comparison, so timing doesn't leak how much of a proof was right.</summary>
        private static bool FixedEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private void Attach(TcpClient c)
        {
            while (_inbox.TryDequeue(out _)) { } // nothing from a previous partner
            Interlocked.Exchange(ref _inboxBytes, 0);
            c.NoDelay = true;
            _client = c;
            _stream = c.GetStream();
            _connected = true;
            _status = "Connected (direct)";
            ReadLoop();
        }

        private void ReadLoop()
        {
            try
            {
                var reader = new BinaryReader(_stream);
                while (!_disposed)
                {
                    int len = reader.ReadInt32();
                    if (len <= 0 || len > MaxFrameBytes) throw new IOException("bad frame length " + len);
                    // A partner flooding faster than we can handle would eat memory without end: drop the link instead.
                    if (_inbox.Count >= MaxInboxMessages || Interlocked.Read(ref _inboxBytes) + len > MaxInboxBytes)
                        throw new IOException("partner is sending too much");
                    byte[] frame = ReadExactly(_stream, len);
                    Interlocked.Add(ref _inboxBytes, len);
                    _inbox.Enqueue(frame);
                }
            }
            catch (Exception e)
            {
                if (!_disposed) _status = "Disconnected: " + e.Message;
            }
            _connected = false;
            try { _client?.Close(); } catch { }
        }

        public void Poll(Action<byte[]> onMessage)
        {
            while (_inbox.TryDequeue(out var m))
            {
                Interlocked.Add(ref _inboxBytes, -m.Length);
                onMessage(m);
            }
        }

        public void Send(byte[] message, bool bulk = false)
        {
            if (!_connected) return;
            try
            {
                lock (_sendLock)
                {
                    var len = BitConverter.GetBytes(message.Length);
                    _stream.Write(len, 0, 4);
                    _stream.Write(message, 0, message.Length);
                }
            }
            catch (Exception e)
            {
                _connected = false;
                _status = "Disconnected: " + e.Message;
            }
        }

        public void DropPartner()
        {
            _connected = false;
            try { _client?.Close(); } catch { }
            if (!IsHost) _status = "Disconnected.";
        }

        public void Dispose()
        {
            _disposed = true;
            _connected = false;
            try { _listener?.Stop(); } catch { }
            try { _client?.Close(); } catch { }
        }
    }
}
