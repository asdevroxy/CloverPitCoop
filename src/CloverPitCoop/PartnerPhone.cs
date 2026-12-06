using System;
using System.Collections.Generic;
using System.IO;
using CloverPitCoop.Net;
using HarmonyLib;
using Panik;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// The partner's voicemail (toy phone): each PC sends the list of phone abilities it has picked, and clicking the
    /// partner's toy phone opens the game's own voicemail screen with their list. While it's open the list is lent
    /// to our run's data (the screen reads it from there) and given back the moment the screen closes, before any
    /// save, and whenever anything goes wrong.
    /// </summary>
    internal class PartnerPhone : MonoBehaviour
    {
        public static PartnerPhone Instance { get; private set; }
        private CoopSession S => CoopSession.Instance;
        private void Awake() => Instance = this;

        private const int MaxAbilities = 256;
        private List<AbilityScript.Identifier> _partnerList;
        private int _lastHash;
        private float _nextCheck, _nextResend;

        // ------------------------------------------------------------------ sending

        private void SendIfChanged()
        {
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 1f;
            var g = GameplayData.Instance;
            if (g == null || _ours != null) return; // not while their list is lent out
            var list = g.phoneAbilitiesPickHistory;
            int hash = 17;
            foreach (var a in list) hash = hash * 31 + (int)a;
            if (hash == _lastHash && Time.unscaledTime < _nextResend) return;
            _lastHash = hash;
            _nextResend = Time.unscaledTime + 10f;
            var (ms, w) = Msg.Begin(MsgType.PhoneHistory);
            int n = Mathf.Min(list.Count, MaxAbilities);
            w.Write((ushort)n);
            for (int i = 0; i < n; i++) w.Write((int)list[i]);
            S.Send(ms);
        }

        public void OnLinked() { _lastHash = 0; _partnerList = null; }

        public void Receive(BinaryReader r)
        {
            int n = r.ReadUInt16();
            if (n > MaxAbilities) return;
            var list = new List<AbilityScript.Identifier>(n);
            for (int i = 0; i < n; i++)
            {
                var id = (AbilityScript.Identifier)r.ReadInt32();
                if (Enum.IsDefined(typeof(AbilityScript.Identifier), id)) list.Add(id);
            }
            _partnerList = list;
        }

        // ------------------------------------------------------------------ viewing

        private static List<AbilityScript.Identifier> _ours; // our own list while the partner's is lent to the screen
        private static GameplayData _lentTo;
        private bool _opened;
        private float _openedAt;

        private void Update()
        {
            try
            {
                if (_ours != null && (!ToyPhoneUIScript.IsEnabled() && (_opened || Time.unscaledTime - _openedAt > 1f) || GameplayData.Instance != _lentTo)) GiveBack();
                if (_ours != null && ToyPhoneUIScript.IsEnabled()) _opened = true;
                if (S == null || !S.IsLinked || !CoopSession.LocalInRun) return;
                SendIfChanged();
                if (_ours == null) CheckClick();
            }
            catch (Exception e)
            {
                GiveBack();
                if (!_logged) { _logged = true; Plugin.Log.LogError("PartnerPhone: " + e); }
            }
        }
        private bool _logged;

        private void CheckClick()
        {
            if (_partnerList == null || _partnerList.Count == 0 || ToyPhoneUIScript.instance == null || ToyPhoneUIScript.IsEnabled()) return;
            if (ToyPhoneScript.instance == null || !Controls.ActionButton_PressedGet(0, Controls.InputAction.menuSelect)) return;
            Transform phone = RoomLayout.CopyOf(ToyPhoneScript.instance.transform);
            if (phone == null) return;
            Camera cam = CameraGame.firstInstance != null ? CameraGame.firstInstance.myCamera : Camera.main;
            if (cam == null) return;
            Vector2 at = VirtualCursors.IsCursorVisible(0) ? VirtualCursors.CursorPositionNormalizedGet(0) : new Vector2(0.5f, 0.5f);
            Ray ray = cam.ViewportPointToRay(new Vector3(at.x, at.y, 0f));
            bool hit = false;
            foreach (var r in phone.GetComponentsInChildren<Renderer>(false))
            {
                if (!r.enabled) continue;
                Bounds b = r.bounds;
                b.Expand(0.15f);
                if (b.IntersectRay(ray, out float d) && d < 10f) { hit = true; break; }
            }
            if (!hit) return;
            Open();
        }

        private void Open()
        {
            var g = GameplayData.Instance;
            if (g == null) return;
            _ours = g.phoneAbilitiesPickHistory;
            _lentTo = g;
            _opened = false;
            _openedAt = Time.unscaledTime;
            g.phoneAbilitiesPickHistory = new List<AbilityScript.Identifier>(_partnerList);
            S.Toast($"{S.Partner.Name}'s voicemail ({_partnerList.Count} picked).");
            ToyPhoneUIScript.instance.PickUp();
        }

        private static void GiveBack()
        {
            if (_ours == null) return;
            if (_lentTo != null) _lentTo.phoneAbilitiesPickHistory = _ours;
            _ours = null;
            _lentTo = null;
            try { ToyPhoneScript.instance?.UpdateLabelText(); } catch { }
        }

        /// <summary>Never let the partner's list be saved as ours.</summary>
        [HarmonyPatch(typeof(GameplayData), "_Phone_PrepareForSerialization")]
        private static class SavePatch
        {
            private static void Prefix() => GiveBack();
        }
    }
}
