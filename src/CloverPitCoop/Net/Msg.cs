using System.IO;
using System.Numerics;
using UnityEngine;
using Vector3 = UnityEngine.Vector3;
using Quaternion = UnityEngine.Quaternion;

namespace CloverPitCoop.Net
{
    internal enum MsgType : byte
    {
        Hello = 1,          // name, mod version
        Status = 2,         // ~30 Hz (config): where I am and the per-player numbers the partner needs
        EconomyDelta = 3,   // change to the shared pool made on the sender's side
        EconomySnapshot = 4,// host -> client: authoritative shared pool
        DebtNext = 5,       // sender cleared the deadline
        GameOver = 6,       // sender's run died
        SkeletonPiece = 7,  // sender got a skeleton limb (shared skeleton)
        MemoryCard = 8,     // host -> client: the run's memory card
        Charms = 9,         // sender's equipped charms (for the partner's shelf)
        ScreenFrame = 10,   // JPEG of the sender's slot machine screen
        StationState = 11,  // changed parts of the sender's station (poses, on/off, texts)
        StationRequest = 12,// please resend your whole station state
        DoorReady = 13,     // sender clicked the door (true) or cancelled (false)
        Sound = 14,         // a sound the sender's station made (the partner plays it from that spot)
        Kick = 16,          // "you've been removed" (kick / ban), with a reason; the receiver disconnects
        Card = 17,          // the memory card on the sender's altar: id + holographic (foil) level
        Settings = 15,      // host -> client: the host's rules and layout (JSON), used for this session only
        JoinDenied = 18,
        ScreenEffect = 21,  // a win effect (coins, stars) the sender's slot screen just spawned: prefab name + spot
        PhoneHistory = 22,  // the phone abilities the sender has picked (for their voicemail on the partner's side)
        RunState = 20,      // host -> joiner on another deadline: the host's deadline and the joiner's remembered rounds
        ScreenSymbols = 19, // the symbols in view on the sender's slot reels (the partner draws the screen itself)    // host -> joiner: you can't play in this game (reason code + detail); the host then hangs up
    }

    internal static class Msg
    {
        public static (MemoryStream ms, BinaryWriter w) Begin(MsgType t)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write((byte)t);
            return (ms, w);
        }

        public static void WriteBig(this BinaryWriter w, BigInteger v)
        {
            byte[] b = v.ToByteArray();
            w.Write((ushort)b.Length);
            w.Write(b);
        }

        public static BigInteger ReadBig(this BinaryReader r)
        {
            int n = r.ReadUInt16();
            if (n > 256) throw new InvalidDataException("number too large"); // ~10^616: far beyond anything a run reaches
            return new BigInteger(r.ReadBytes(n));
        }

        public static void Write(this BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        public static Vector3 ReadVector3(this BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        public static void Write(this BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
        public static Quaternion ReadQuaternion(this BinaryReader r) => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }
}
