using System.Collections.Generic;
using System.IO;
using CloverPitCoop.Net;
using HarmonyLib;
using Panik;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// Lets each player hear the other's station: lever pulls, wins, charm triggers, shop buys, phone, drawers,
    /// reward box... Sounds of shared things (ATM, deadline, death, door, ticket machine) already play on both PCs
    /// and are not forwarded. The partner hears them in 3D from the matching spot on our half of the room
    /// (flat 2D sounds come from our slot machine).
    /// </summary>
    internal static class PartnerSounds
    {
        // Only sounds made by a player's own station.
        private static readonly string[] Forwarded =
        {
            "SoundSlot", "SoundAutoToggle", "SoundRedButton", "SoundPowerup", "SoundStoreBuy", "SoundTerminal",
            "SoundPhone", "SoundToyPhone", "SoundRewardBox", "SoundSkeletonImpact", "SoundDrawer", "SoundKeyboardType",
            "SoundSpecialPattern", "SoundWc", "SoundCoinsMultipleFall", "SoundSpark",
        };

        // The partner's slot machine noises (lever, reels, wins...). Muted while we're playing our own machine.
        private static readonly string[] MachineSounds = { "SoundSlot", "SoundAutoToggle", "SoundRedButton", "SoundSpecialPattern", "SoundCoinsMultipleFall" };

        private static bool IsMachineSound(string name)
        {
            foreach (string p in MachineSounds) if (name.StartsWith(p)) return true;
            return false;
        }

        private static bool PlayingOwnMachine()
            => GameplayMaster.instance != null && (GameplayMaster.GetGamePhase() == GameplayMaster.GamePhase.gambling || SlotMachineScript.IsSpinning());

        private static bool _replaying;
        private static float _windowStart;
        private static int _sentInWindow, _playedInWindow;
        private static readonly HashSet<string> _unknown = new HashSet<string>();

        private static CoopSession S => CoopSession.Instance;

        private static bool IsForwarded(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
            foreach (string p in Forwarded) if (name.StartsWith(p)) return true;
            return false;
        }

        private static bool Budget(ref int counter)
        {
            if (Time.unscaledTime - _windowStart >= 1f) { _windowStart = Time.unscaledTime; _sentInWindow = 0; _playedInWindow = 0; }
            if (counter >= Plugin.Cfg.sync.maxSoundsPerSecond) return false;
            counter++;
            return true;
        }

        [HarmonyPatch(typeof(Sound), nameof(Sound._Play))]
        private static class PlayPatch
        {
            private static void Prefix(AudioClip sound, bool _3d, Vector3 position, float vol, float pitch)
            {
                if (_replaying || sound == null || S == null || !S.IsLinked || !Plugin.Cfg.sync.syncSounds) return;
                if (!CoopSession.LocalInRun || !S.Partner.InRun) return;
                if (!IsForwarded(sound.name) || !Budget(ref _sentInWindow)) return;
                // 3D sounds outside our half (the shared middle) aren't ours to forward.
                if (_3d && position.x > RoomLayout.HalfWidth - 0.25f) return;
                var (ms, w) = Msg.Begin(MsgType.Sound);
                w.Write(sound.name);
                w.Write(_3d);
                w.Write(_3d ? position : Vector3.zero);
                w.Write(vol);
                w.Write(pitch);
                S.Send(ms);
            }
        }

        public static void Receive(BinaryReader r)
        {
            string name = r.ReadString();
            bool is3d = r.ReadBoolean();
            Vector3 pos = r.ReadVector3();
            float vol = r.ReadSingle(), pitch = r.ReadSingle();
            if (!Plugin.Cfg.sync.syncSounds || !CoopSession.LocalInRun || !IsForwarded(name) || _unknown.Contains(name)) return;
            if (float.IsNaN(vol) || float.IsNaN(pitch) || float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsNaN(pos.z)) return;
            if (Plugin.Cfg.sync.mutePartnerMachineWhilePlaying && IsMachineSound(name) && PlayingOwnMachine()) return;
            if (!Budget(ref _playedInWindow)) return;

            if (!is3d || pos.magnitude > 50f)
                pos = SlotMachineScript.instance != null ? SlotMachineScript.instance.transform.position + Vector3.up * 2f : new Vector3(0f, 4f, 4f);
            pos += new Vector3(RoomLayout.PartnerShiftFor(pos), 0f, 0f);

            AudioClip clip = AssetMaster.GetSound(name);
            if (clip == null) { if (_unknown.Count < 256) _unknown.Add(name); return; } // bounded: names come from the partner
            _replaying = true;
            try
            {
                Sound.Play3D(name, pos, Plugin.Cfg.sync.partnerSoundDistance,
                    Mathf.Clamp01(vol) * Plugin.Cfg.sync.partnerSoundVolume, Mathf.Clamp(pitch, 0.1f, 3f));
            }
            finally { _replaying = false; }
        }
    }
}
