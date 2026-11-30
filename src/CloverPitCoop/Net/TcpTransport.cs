using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace CloverPitCoop.Net
{
    /// <summary>
    /// Direct-connection transport for LAN play and testing without Steam (e.g. two copies on one PC).
    /// Length-prefixed frames over one TCP socket; reading happens on a background thread.
    /// </summary>
    internal sealed class TcpTransport : ITransport
    {
        private readonly ConcurrentQueue<byte[]> _inbox = new ConcurrentQueue<byte[]>();
        private readonly object _sendLock = new object();
        private TcpListener _listener;
        private TcpClient _client;
        private NetworkStream _stream;
        private Thread _thread;
        private volatile bool _connected;
        private volatile bool _disposed;
        private volatile string _status;

        public bool IsHost { get; }
        public bool IsConnected => _connected;
        public string PartnerName { get; set; } = "Partner";
        public string Status => _status;

        private TcpTransport(bool host) { IsHost = host; }

        public static TcpTransport Host(int port)
        {
            var t = new TcpTransport(true);
            t._listener = new TcpListener(IPAddress.Any, port);
            t._listener.Start();
            t._status = $"Waiting for a partner on port {port}...";
            t._thread = new Thread(() =>
            {
                try
                {
                    var c = t._listener.AcceptTcpClient();
                    t._listener.Stop();
                    t.Attach(c);
                }
                catch (Exception e) { if (!t._disposed) t._status = "Host error: " + e.Message; }
            }) { IsBackground = true, Name = "cpcoop-tcp-accept" };
            t._thread.Start();
            return t;
        }

        public static TcpTransport Join(string address, int port)
        {
            var t = new TcpTransport(false) { _status = $"Connecting to {address}:{port}..." };
            t._thread = new Thread(() =>
            {
                try
                {
                    var c = new TcpClient();
                    c.Connect(address, port);
                    t.Attach(c);
                }
                catch (Exception e) { if (!t._disposed) t._status = "Could not connect: " + e.Message; }
            }) { IsBackground = true, Name = "cpcoop-tcp-connect" };
            t._thread.Start();
            return t;
        }

        private void Attach(TcpClient c)
        {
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
                    if (len < 0 || len > 8 * 1024 * 1024) throw new IOException("bad frame length " + len);
                    _inbox.Enqueue(reader.ReadBytes(len));
                }
            }
            catch (Exception e)
            {
                if (!_disposed) _status = "Disconnected: " + e.Message;
            }
            _connected = false;
        }

        public void Poll(Action<byte[]> onMessage)
        {
            while (_inbox.TryDequeue(out var m)) onMessage(m);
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

        public void Dispose()
        {
            _disposed = true;
            _connected = false;
            try { _listener?.Stop(); } catch { }
            try { _client?.Close(); } catch { }
        }
    }
}
