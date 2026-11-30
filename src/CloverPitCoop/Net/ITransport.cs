using System;

namespace CloverPitCoop.Net
{
    /// <summary>A two-party pipe that carries whole messages. Implementations: Steam P2P (real play) and TCP (LAN/testing).</summary>
    internal interface ITransport : IDisposable
    {
        bool IsHost { get; }
        bool IsConnected { get; }
        string PartnerName { get; }
        string Status { get; }

        /// <summary>Called every frame on the main thread. Delivers received messages.</summary>
        void Poll(Action<byte[]> onMessage);

        void Send(byte[] message, bool bulk = false);
    }
}
