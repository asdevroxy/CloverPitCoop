using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Panik;
using TMPro;
using UnityEngine;

namespace CloverPitCoop
{
    /// <summary>
    /// What the partner's half shows while nobody is linked: a fresh, untouched station instead of a frozen copy of
    /// ours. Posters show the base symbol/pattern values, the charm counter reads 0, the giant wall number 00, the red
    /// button is unlit, the lever knob is the plain one and no memory card sits on the altar. Once a partner links, their real state replaces all of it.
    /// </summary>
    internal static class PartnerIdle
    {
        public static void Apply()
        {
            Try("giant number", () =>
            {
                for (int i = 0; i < RoomLayout.PropCount; i++)
                {
                    var (copy, src, _) = RoomLayout.GetProp(i);
                    if (src == null || copy == null || src.name != "Giant Number") continue;
                    var t = copy.GetComponent<TMP_Text>();
                    if (t != null) t.text = "00";
                }
            });
            Try("posters", () =>
            {
                foreach (var ps in UnityEngine.Object.FindObjectsByType<PosterScript>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (ps == null || ps.text == null) continue;
                    Transform c = RoomLayout.CopyOf(ps.text.transform);
                    var t = c != null ? c.GetComponent<TMP_Text>() : null;
                    if (t == null) continue;
                    t.text = ps.posterKind == PosterScript.PosterKind.symbols ? SymbolsText() : PatternsText();
                    t.enabled = true;
                    for (Transform p = c; p != null && p != RoomLayout.PartnerHalf?.transform; p = p.parent)
                    {
                        if (!p.gameObject.activeSelf) p.gameObject.SetActive(true);
                        var canvas = p.GetComponent<Canvas>(); if (canvas != null) canvas.enabled = true;
                    }
                }
            });
            Try("charm counter", () =>
            {
                var io = ItemOrganizerScript.instance;
                if (io == null || io.alarmText == null) return;
                var t = RoomLayout.CopyOf(io.alarmText.transform)?.GetComponent<TMP_Text>();
                if (t == null) return;
                int max = 7;
                try { max = GameplayData.MaxEquippablePowerupsGet(considerPowerups: false); } catch { }
                t.text = "<sprite name=\"Horse Shoe\">: 0 / " + max;
            });
            Try("red button", () =>
            {
                var rb = RedButtonScript.instance;
                if (rb == null || rb.buttonMaterial_Off == null) return;
                foreach (var r in new Renderer[] { rb.buttonRenderer, rb.buttonBaseRenderer })
                {
                    var c = r != null ? RoomLayout.CopyOf(r.transform)?.GetComponent<Renderer>() : null;
                    if (c != null) c.sharedMaterial = rb.buttonMaterial_Off;
                }
            });
            Try("golden knob", () =>
            {
                var sm = SlotMachineScript.instance;
                if (sm == null || sm.materialBurningSlotMachine == null || sm.materialBurningSlotMachine.Length == 0) return;
                Material plain = sm.materialBurningSlotMachine[0];
                foreach (var r in new Renderer[] { sm.meshRendererSlotMachine, sm.meshRendererLever })
                {
                    var c = r != null ? RoomLayout.CopyOf(r.transform)?.GetComponent<Renderer>() : null;
                    if (c != null && plain != null) c.sharedMaterial = plain;
                }
                var l = sm.goldenKnobLight != null ? RoomLayout.CopyOf(sm.goldenKnobLight.transform)?.GetComponent<Light>() : null;
                if (l != null) l.enabled = false;
            });
            Try("memory card", () => PartnerView.Instance?.ClearCard());
        }

        private static void Try(string what, Action a)
        {
            try { a(); } catch (Exception e) { Plugin.Log.LogWarning($"PartnerIdle {what}: {e.Message}"); }
        }

        /// <summary>The symbols poster as it reads with no charms: base values and base odds.</summary>
        private static string SymbolsText()
        {
            var sb = new StringBuilder(256);
            sb.Append(" - ").Append(Translation.Get("SYMBOLS_POSTER_TITLE")).Append(" - \n");
            var syms = new List<SymbolScript.Kind>(GameplayData.SymbolsAvailable_GetAll(sanityCheck: false));
            syms.Sort((a, b) => GameplayData.Symbol_CoinsValue_GetBasic(a).CompareTo(GameplayData.Symbol_CoinsValue_GetBasic(b)));
            float total = 0f;
            foreach (var k in syms) total += GameplayData.Symbol_Chance_GetBasic(k);
            foreach (var k in syms)
            {
                float perc = total > 0f ? GameplayData.Symbol_Chance_GetBasic(k) * 100f / total : 0f;
                sb.Append(Strings.GetSpriteString_SlotMachineSymbol(k)).Append("  ");
                sb.Append("<sprite name=\"CoinSymbolOrange64\">: <color=white>").Append(GameplayData.Symbol_CoinsValue_GetBasic(k)).Append("</color>   ");
                sb.Append("<sprite name=\"Dice\">:<color=white>").Append(perc.ToString("0.0", CultureInfo.InvariantCulture)).Append("</color>%\n");
            }
            sb.Append("<size=0.05>\n</size>");
            sb.Append(Strings.Sanitize(Strings.SantizationKind.ui, Translation.Get("VARIOUS_POSTER_ALL_SYMBOLS_MULTIPLIER"))).Append("1");
            return sb.ToString();
        }

        /// <summary>The patterns poster with base multipliers.</summary>
        private static string PatternsText()
        {
            var sb = new StringBuilder(256);
            sb.Append(" - ").Append(Translation.Get("PATTERNS_POSTER_TITLE")).Append(" - \n");
            var pats = new List<PatternScript.Kind>(GameplayData.PatternsAvailable_GetAll());
            // Same order as the game: by value, jackpot last.
            pats.Sort((a, b) =>
            {
                bool ja = a.ToString().IndexOf("jackpot", StringComparison.OrdinalIgnoreCase) >= 0, jb = b.ToString().IndexOf("jackpot", StringComparison.OrdinalIgnoreCase) >= 0;
                if (ja != jb) return ja ? 1 : -1;
                return GameplayData.Pattern_Value_GetBasic(a).CompareTo(GameplayData.Pattern_Value_GetBasic(b));
            });
            foreach (var k in pats)
            {
                sb.Append(Strings.GetSpriteString_SlotMachinePattern(k)).Append(PatternScript.GetPatterTranslatedName_Short(k)).Append(" ");
                sb.Append("<sprite name=\"CoinSymbolOrange64\">X<color=white>")
                  .Append(GameplayData.Pattern_Value_GetBasic(k).ToStringSmart("0.0", CultureInfo.InvariantCulture)).Append("</color>\n");
            }
            sb.Append("<size=0.075>\n</size>");
            sb.Append(Strings.Sanitize(Strings.SantizationKind.ui, Translation.Get("VARIOUS_POSTER_ALL_PATTERNS_MULTIPLIER"))).Append("1");
            return sb.ToString();
        }
    }
}
