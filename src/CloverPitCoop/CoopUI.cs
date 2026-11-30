using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CloverPitCoop
{
    /// <summary>
    /// The co-op menu: a Unity UI overlay driven by the keyboard (CloverPit's own cursor doesn't drive Unity UI).
    /// MenuKey (F6) opens/closes it; Up/Down to move, Enter to choose, type to edit the IP/port rows.
    /// Also shows a status line (top right) and short notices (bottom left) at all times.
    /// </summary>
    internal class CoopUI : MonoBehaviour
    {
        private class Row
        {
            public Func<string> Label;
            public Action Activate;
            public Func<bool> Visible = () => true;
            public bool EditIp, EditPort;
            public TextMeshProUGUI Text;
            public Image Back;
        }

        private GameObject _canvasGo;
        private GameObject _panel;
        private TextMeshProUGUI _status, _toasts, _hint;
        private readonly List<Row> _rows = new List<Row>();
        private int _sel;
        private bool _open;
        private string _ip, _port;
        private bool _openInviteWhenReady;
        private TMP_FontAsset _font;
        private Material _textMat;

        private static readonly Color PanelColor = new Color(0.04f, 0.05f, 0.04f, 0.92f);
        private static readonly Color RowColor = new Color(1f, 1f, 1f, 0.04f);
        private static readonly Color SelColor = new Color(0.95f, 0.55f, 0.1f, 0.9f);
        private static readonly Color TextColor = new Color(0.92f, 0.9f, 0.8f);
        private static readonly Color AccentColor = new Color(0.45f, 0.85f, 0.35f);

        private CoopSession S => CoopSession.Instance;

        private void Start()
        {
            _ip = Plugin.Cfg.DirectJoinAddress.Value;
            _port = Plugin.Cfg.DirectPort.Value.ToString();
        }

        // ------------------------------------------------------------------ building

        private bool EnsureBuilt()
        {
            if (_canvasGo != null) return true;
            _font = FindGameFont();
            if (_font == null) return false; // the game hasn't loaded any text yet; try again next frame

            _textMat = new Material(_font.material);
            Shader tmp = Shader.Find("TextMeshPro/Mobile/Distance Field") ?? Shader.Find("TextMeshPro/Distance Field");
            if (tmp != null && !_textMat.shader.name.StartsWith("TextMeshPro")) _textMat.shader = tmp; // custom in-world shader
            // The game's font material can carry a dark face colour/tint meant for its in-world signs.
            foreach (string prop in new[] { "_FaceColor", "_Color" }) if (_textMat.HasProperty(prop)) _textMat.SetColor(prop, Color.white);
            foreach (string prop in new[] { "_OutlineWidth", "_UnderlayDilate", "_GlowPower" }) if (_textMat.HasProperty(prop)) _textMat.SetFloat(prop, 0f);
            if (_textMat.HasProperty("_UnderlayColor")) _textMat.SetColor("_UnderlayColor", new Color(0, 0, 0, 0));
            _textMat.renderQueue = 3000;
            Plugin.Log.LogInfo($"CoopUI: font {_font.name}, material shader {_textMat.shader.name}");

            _canvasGo = new GameObject("CloverPitCoop.UI");
            DontDestroyOnLoad(_canvasGo);
            var canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            var scaler = _canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 1f;

            _status = MakeText(_canvasGo.transform, "Status", 22, TextAlignmentOptions.TopRight);
            Place(_status.rectTransform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-24, -16), new Vector2(1200, 40));
            _toasts = MakeText(_canvasGo.transform, "Toasts", 26, TextAlignmentOptions.BottomLeft);
            Place(_toasts.rectTransform, new Vector2(0, 0), new Vector2(0, 0), new Vector2(24, 24), new Vector2(1400, 200));

            _panel = new GameObject("Panel", typeof(RectTransform));
            _panel.transform.SetParent(_canvasGo.transform, false);
            var bg = _panel.AddComponent<Image>();
            bg.color = PanelColor;
            var prt = (RectTransform)_panel.transform;
            Place(prt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760, 560));
            var outline = _panel.AddComponent<UnityEngine.UI.Outline>();
            outline.effectColor = SelColor;
            outline.effectDistance = new Vector2(3, -3);

            var title = MakeText(prt, "Title", 40, TextAlignmentOptions.Top);
            title.text = "CO-OP";
            title.color = SelColor;
            Place(title.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -20), new Vector2(700, 56));

            BuildRows();
            float y = -100;
            foreach (var r in _rows)
            {
                var go = new GameObject("Row", typeof(RectTransform));
                go.transform.SetParent(prt, false);
                r.Back = go.AddComponent<Image>();
                r.Back.color = RowColor;
                Place((RectTransform)go.transform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, y), new Vector2(680, 48));
                r.Text = MakeText(go.transform, "Label", 28, TextAlignmentOptions.MidlineLeft);
                Place(r.Text.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(18, 0), new Vector2(650, 44), pivot: new Vector2(0, 0.5f));
                y -= 56;
            }

            _hint = MakeText(prt, "Hint", 20, TextAlignmentOptions.Bottom);
            _hint.color = new Color(0.7f, 0.7f, 0.65f);
            Place(_hint.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 16), new Vector2(720, 60));

            _panel.SetActive(false);
            return true;
        }

        private void BuildRows()
        {
            _rows.Clear();
            _rows.Add(new Row
            {
                Label = () => S.Transport is Net.SteamTransport st && st.IsHost ? "Invite a Steam friend" : "Host with Steam",
                Activate = () =>
                {
                    if (S.Transport is Net.SteamTransport st && st.IsHost) { S.InviteSteamFriend(); return; }
                    if (!Net.SteamTransport.SteamAvailable) { S.Toast("Steam isn't running. Use a direct connection."); return; }
                    S.HostSteam();
                    _openInviteWhenReady = true;
                    S.Toast("Hosting a Steam lobby. The invite window opens when it's ready.");
                },
            });
            _rows.Add(new Row { Label = () => "Join with Steam: accept your friend's invite in Steam", Activate = () => S.Toast("Open Steam (Shift+Tab) and accept your friend's game invite.") });
            _rows.Add(new Row { Label = () => "Direct IP:   " + _ip + (Blink(0) ? "_" : ""), EditIp = true, Activate = () => { } });
            _rows.Add(new Row { Label = () => "Port:   " + _port + (Blink(1) ? "_" : ""), EditPort = true, Activate = () => { } });
            _rows.Add(new Row { Label = () => "Host direct game", Activate = () => { if (TryPort(out int p)) { S.HostDirect(p); S.Toast($"Hosting a direct game on port {p}."); } } });
            _rows.Add(new Row { Label = () => "Join direct game", Activate = () => { if (TryPort(out int p)) { SaveAddress(); S.JoinDirect(_ip.Trim(), p); S.Toast($"Joining {_ip}:{p}..."); } } });
            _rows.Add(new Row { Label = () => S.Transport != null ? "Disconnect" : "Disconnect (not connected)", Activate = () => { if (S.Transport != null) { S.Disconnect(); S.Toast("Disconnected."); } } });
            _rows.Add(new Row { Label = () => "Close", Activate = () => SetOpen(false) });
        }

        private bool Blink(int which)
        {
            Row r = _rows[_sel];
            bool editing = which == 0 ? r.EditIp : r.EditPort;
            return editing && (Time.unscaledTime % 1f) < 0.5f;
        }

        private bool TryPort(out int port)
        {
            if (int.TryParse(_port, out port) && port > 0 && port < 65536) return true;
            S.Toast("That port isn't valid.");
            return false;
        }

        private void SaveAddress()
        {
            try
            {
                Plugin.Cfg.DirectJoinAddress.Value = _ip.Trim();
                if (int.TryParse(_port, out int p)) Plugin.Cfg.DirectPort.Value = p;
            }
            catch { }
        }

        private static TMP_FontAsset FindGameFont()
        {
            foreach (var t in UnityEngine.Object.FindObjectsByType<TextMeshProUGUI>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t.font != null) return t.font;
            foreach (var t in UnityEngine.Object.FindObjectsByType<TextMeshPro>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t.font != null) return t.font;
            return TMP_Settings.defaultFontAsset;
        }

        private TextMeshProUGUI MakeText(Transform parent, string name, float size, TextAlignmentOptions align)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = _font;
            t.fontSharedMaterial = _textMat;
            t.fontSize = size;
            t.alignment = align;
            t.color = TextColor;
            t.raycastTarget = false;
            t.enableWordWrapping = false;
            return t;
        }

        private static void Place(RectTransform rt, Vector2 anchor, Vector2 pivotIgnored, Vector2 pos, Vector2 size, Vector2? pivot = null)
        {
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = pivot ?? anchor;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        // ------------------------------------------------------------------ input + refresh

        private bool _savedVisible;
        private CursorLockMode _savedLock;

        private void SetOpen(bool open)
        {
            if (open == _open) return;
            _open = open;
            InputBlock.Blocked = open;
            if (_panel != null) _panel.SetActive(open);
            if (open)
            {
                _savedVisible = Cursor.visible;
                _savedLock = Cursor.lockState;
                _lastMouse = Input.mousePosition;
            }
            else
            {
                SaveAddress();
                Cursor.visible = _savedVisible;
                Cursor.lockState = _savedLock;
            }
        }

        private Vector3 _lastMouse;

        // The game hides and locks the system cursor every frame; while the menu is open we free it again.
        private void LateUpdate()
        {
            if (!_open) return;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void HandleMouse()
        {
            Vector3 m = Input.mousePosition;
            bool moved = (m - _lastMouse).sqrMagnitude > 0.5f;
            _lastMouse = m;
            int hover = -1;
            for (int i = 0; i < _rows.Count; i++)
                if (RectTransformUtility.RectangleContainsScreenPoint((RectTransform)_rows[i].Back.transform, m, null)) { hover = i; break; }
            if (hover >= 0 && moved) _sel = hover;
            if (Input.GetMouseButtonDown(0))
            {
                if (hover >= 0)
                {
                    _sel = hover;
                    if (!_rows[hover].EditIp && !_rows[hover].EditPort) _rows[hover].Activate();
                }
                else if (!RectTransformUtility.RectangleContainsScreenPoint((RectTransform)_panel.transform, m, null)) SetOpen(false);
            }
        }

        private void Update()
        {
            if (S == null) return;
            if (!EnsureBuilt()) return;

            try { HandleInput(); } catch (Exception e) { Plugin.Log.LogError("CoopUI input: " + e); }

            if (_openInviteWhenReady && S.Transport is Net.SteamTransport t2 && t2.HasLobby)
            {
                _openInviteWhenReady = false;
                S.InviteSteamFriend();
            }

            Refresh();
        }

        private void HandleInput()
        {
            if (Input.GetKeyDown(Plugin.Cfg.MenuKey.Value)) { SetOpen(!_open); return; }
            if (!_open) return;

            if (Input.GetKeyDown(KeyCode.Escape)) { SetOpen(false); return; }
            HandleMouse();
            if (!_open) return;
            if (Input.GetKeyDown(KeyCode.DownArrow)) _sel = (_sel + 1) % _rows.Count;
            if (Input.GetKeyDown(KeyCode.UpArrow)) _sel = (_sel + _rows.Count - 1) % _rows.Count;

            Row r = _rows[_sel];
            if (r.EditIp || r.EditPort)
            {
                foreach (char ch in Input.inputString)
                {
                    if (ch == '\b')
                    {
                        if (r.EditIp && _ip.Length > 0) _ip = _ip.Substring(0, _ip.Length - 1);
                        if (r.EditPort && _port.Length > 0) _port = _port.Substring(0, _port.Length - 1);
                    }
                    else if (r.EditIp && (char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == ':') && _ip.Length < 64) _ip += ch;
                    else if (r.EditPort && char.IsDigit(ch) && _port.Length < 5) _port += ch;
                }
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (r.EditIp || r.EditPort) _sel = (_sel + 1) % _rows.Count;
                else r.Activate();
            }
        }

        private void Refresh()
        {
            var c = Plugin.Cfg;
            string line = S.IsLinked
                ? $"<color=#7CD957>CO-OP</color>  with {S.Partner.Name}" + (S.Partner.InRun ? $"  |  their rounds left: {S.Partner.RoundsLeft}" + (S.Partner.HasDoorKey ? "  |  has key" : "") : "  |  not in a run")
                : S.Transport != null ? "<color=#F08C1A>CO-OP</color>  " + S.Transport.Status
                : $"<color=#888>CO-OP  not connected ({c.MenuKey.Value})</color>";
            if (_status.text != line) _status.text = line;

            var toasts = S.Toasts;
            string t = toasts.Count == 0 ? "" : string.Join("\n", toasts);
            if (_toasts.text != t) _toasts.text = t;

            if (!_open) return;
            for (int i = 0; i < _rows.Count; i++)
            {
                Row r = _rows[i];
                bool sel = i == _sel;
                string label = (sel ? "> " : "  ") + r.Label();
                if (r.Text.text != label) r.Text.text = label;
                r.Back.color = sel ? SelColor : RowColor;
                r.Text.color = sel ? Color.black : TextColor;
            }
            Row cur = _rows[_sel];
            _hint.text = cur.EditIp || cur.EditPort
                ? "Type to edit  |  Backspace to delete  |  Enter: next  |  Esc: close"
                : $"Click or Enter: choose  |  Up/Down: move  |  Esc or {c.MenuKey.Value}: close";
        }

        private void OnDestroy()
        {
            if (_canvasGo != null) Destroy(_canvasGo);
        }
    }
}
