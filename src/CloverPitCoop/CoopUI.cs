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
            public bool EditIp, EditPort, EditPass;
            public int Page;          // 0 = main, 1 = players
            public bool Confirm;      // needs a second click within a few seconds
            public TextMeshProUGUI Text;
            public Image Back;
        }

        private GameObject _canvasGo;
        private GameObject _panel;
        private TextMeshProUGUI _status, _toasts, _hint;
        private readonly List<Row> _rows = new List<Row>();      // rows of the page that's showing
        private readonly List<Row> _allRows = new List<Row>();
        private int _page;
        private TextMeshProUGUI _title;
        private Row _armed;
        private float _armedUntil;
        private int _sel;
        private bool _open;
        private string _ip, _port, _pass;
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
            _ip = Plugin.Cfg.connection.directJoinAddress;
            _port = Plugin.Cfg.connection.directPort.ToString();
            _pass = Plugin.Cfg.connection.directPassword ?? "";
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
            BuildRows();
            int maxRows = 0;
            for (int pg = 0; pg <= 1; pg++) { int n = 0; foreach (var r in _allRows) if (r.Page == pg) n++; maxRows = Mathf.Max(maxRows, n); }
            Place(prt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760, 100 + 56 * maxRows + 80));
            var outline = _panel.AddComponent<UnityEngine.UI.Outline>();
            outline.effectColor = SelColor;
            outline.effectDistance = new Vector2(3, -3);

            var title = _title = MakeText(prt, "Title", 40, TextAlignmentOptions.Top);
            title.text = "CO-OP";
            title.color = SelColor;
            Place(title.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -20), new Vector2(700, 56));

            var pageY = new float[] { -100, -100 };
            foreach (var r in _allRows)
            {
                float y = pageY[r.Page];
                pageY[r.Page] -= 56;
                var go = new GameObject("Row", typeof(RectTransform));
                go.transform.SetParent(prt, false);
                r.Back = go.AddComponent<Image>();
                r.Back.color = RowColor;
                Place((RectTransform)go.transform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, y), new Vector2(680, 48));
                r.Text = MakeText(go.transform, "Label", 28, TextAlignmentOptions.MidlineLeft);
                Place(r.Text.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(18, 0), new Vector2(644, 44), pivot: new Vector2(0, 0.5f));
                // Long labels shrink to fit the row instead of running past it (and are cut with "..." at the smallest size).
                r.Text.enableAutoSizing = true;
                r.Text.fontSizeMax = 28;
                r.Text.fontSizeMin = 16;
                r.Text.overflowMode = TextOverflowModes.Ellipsis;
            }
            ShowPage(0);

            _hint = MakeText(prt, "Hint", 20, TextAlignmentOptions.Bottom);
            _hint.color = new Color(0.7f, 0.7f, 0.65f);
            Place(_hint.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 16), new Vector2(720, 60));

            _panel.SetActive(false);
            return true;
        }

        private void ShowPage(int page)
        {
            _page = page;
            _rows.Clear();
            foreach (var r in _allRows)
            {
                bool on = r.Page == page;
                if (r.Back != null) r.Back.gameObject.SetActive(on);
                if (on) _rows.Add(r);
            }
            _sel = 0;
            _armed = null;
            if (_title != null) _title.text = page == 0 ? "CO-OP" : "CO-OP  /  PLAYERS";
        }

        /// <summary>Runs a row's action; rows marked Confirm need a second click within 4 seconds.</summary>
        private void Activate(Row r)
        {
            if (r.Confirm && (_armed != r || Time.unscaledTime > _armedUntil))
            {
                _armed = r;
                _armedUntil = Time.unscaledTime + 4f;
                return;
            }
            _armed = null;
            r.Activate();
        }

        private bool Armed(Row r) => r != null && _armed == r && Time.unscaledTime <= _armedUntil;

        private Row Add(Row r) { _allRows.Add(r); return r; }

        private string PartnerLine()
        {
            if (S.Transport == null) return "Not connected";
            if (!S.IsLinked) return "No partner yet";
            string id = S.Transport.PartnerId;
            return $"{S.Partner.Name}" + (string.IsNullOrEmpty(id) ? "" : $"   <color=#888>{id}</color>");
        }

        private bool HasPartner => S.Transport != null && S.IsLinked;

        private void BuildPlayerRows()
        {
            Row kick = null, banS = null, banP = null, clearS = null, clearP = null;
            Add(new Row { Page = 1, Label = () => "Partner:  " + PartnerLine(), Activate = () => { } });
            kick = Add(new Row
            {
                Page = 1, Confirm = true,
                Label = () => !HasPartner ? "Kick  <color=#888>(no partner)</color>" : Armed(kick) ? "Kick: click again to confirm" : (CoopSession.IsHost ? "Kick" : "Leave the game"),
                Activate = () => { if (HasPartner) S.RemovePartner(CoopSession.RemoveKind.Kick); },
            });
            banS = Add(new Row
            {
                Page = 1, Confirm = true,
                Label = () => !HasPartner ? "Ban for this session  <color=#888>(no partner)</color>" : Armed(banS) ? "Ban for this session: click again to confirm" : "Ban for this session",
                Activate = () => { if (HasPartner) S.RemovePartner(CoopSession.RemoveKind.BanSession); },
            });
            banP = Add(new Row
            {
                Page = 1, Confirm = true,
                Label = () => !HasPartner ? "Ban permanently  <color=#888>(no partner)</color>" : Armed(banP) ? "Ban permanently: click again to confirm" : "Ban permanently",
                Activate = () => { if (HasPartner) S.RemovePartner(CoopSession.RemoveKind.BanPermanent); },
            });
            clearS = Add(new Row
            {
                Page = 1, Confirm = true,
                Label = () => Armed(clearS) ? "Clear session bans: click again to confirm" : $"Clear session bans  <color=#888>({BanList.SessionCount})</color>",
                Activate = () => { BanList.ClearSession(); S.Toast("Session bans cleared."); },
            });
            clearP = Add(new Row
            {
                Page = 1, Confirm = true,
                Label = () => Armed(clearP) ? "Clear permanent bans: click again to confirm" : $"Clear permanent bans  <color=#888>({BanList.PermanentCount})</color>",
                Activate = () => { BanList.ClearPermanent(); S.Toast("Permanent bans cleared."); },
            });
            Add(new Row { Page = 1, Label = () => "Back", Activate = () => ShowPage(0) });
        }

        private void BuildRows()
        {
            _allRows.Clear();
            Add(new Row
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
            Add(new Row { Label = () => "Join with Steam: accept a friend's invite", Activate = () => S.Toast("Open Steam (Shift+Tab) and accept your friend's game invite.") });
            Add(new Row { Label = () => "Direct IP:   " + _ip + (Blink(0) ? "_" : ""), EditIp = true, Activate = () => { } });
            Add(new Row { Label = () => "Port:   " + _port + (Blink(1) ? "_" : ""), EditPort = true, Activate = () => { } });
            // Direct-game password: each player types their own (it's never synced from the host, and never sent).
            // Shown masked so it doesn't end up on a stream or screenshot.
            Add(new Row
            {
                Label = () => "Password:   " + (_pass.Length == 0 && !Blink(2) ? "<color=#888>none (anyone can join)</color>" : new string('*', _pass.Length)) + (Blink(2) ? "_" : ""),
                EditPass = true, Activate = () => { },
            });
            Add(new Row { Label = () => "Host direct game", Activate = () => { if (TryPort(out int p)) { SaveAddress(); S.HostDirect(p); S.Toast($"Hosting a direct game on port {p}."); } } });
            Add(new Row { Label = () => "Join direct game", Activate = () => { if (TryPort(out int p)) { SaveAddress(); S.JoinDirect(_ip.Trim(), p); S.Toast($"Joining {_ip}:{p}..."); } } });
            Add(new Row { Label = () => S.Transport != null ? "Disconnect" : "Disconnect (not connected)", Activate = () => { if (S.Transport != null) { S.Disconnect(); S.Toast("Disconnected."); } } });
            Add(new Row { Label = () => "Players" + (HasPartner ? $"  <color=#888>({S.Partner.Name})</color>" : ""), Activate = () => ShowPage(1) });
            Add(new Row
            {
                Label = () => (Plugin.Cfg.rules.forceDisableDlc ? "DLC: forced off" : "DLC: on for owners")
                    + (Plugin.Cfg.UsingHostSettings ? "  <color=#888>(host's rule)</color>" : "  <color=#888>(from next run)</color>"),
                Activate = () =>
                {
                    // The host decides the rules for both players: a joiner can't change them while linked.
                    if (Plugin.Cfg.UsingHostSettings) { S.Toast("The host decides this while you're in their game."); return; }
                    bool off = !Plugin.Cfg.rules.forceDisableDlc;
                    Plugin.Cfg.SaveForceDisableDlc(off);
                    S.Toast(off ? "DLC forced off for everyone in your games, from the next run." : "DLC on for players who own it, from the next run.");
                },
            });
            Add(new Row { Label = () => "Close", Activate = () => SetOpen(false) });
            BuildPlayerRows();
        }

        private bool Blink(int which)
        {
            Row r = _rows[_sel];
            bool editing = which == 0 ? r.EditIp : which == 1 ? r.EditPort : r.EditPass;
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
                Plugin.Cfg.SaveConnection(_ip.Trim(), int.TryParse(_port, out int p) ? p : Plugin.Cfg.connection.directPort, _pass);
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
                // Pick up the file's values in case it was edited (and reloaded) while the menu was closed.
                _ip = Plugin.Cfg.connection.directJoinAddress;
                _port = Plugin.Cfg.connection.directPort.ToString();
                _pass = Plugin.Cfg.connection.directPassword ?? "";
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
                    if (!IsEdit(_rows[hover])) Activate(_rows[hover]);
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
            if (Input.GetKeyDown(MenuKey)) { SetOpen(!_open); return; }
            if (!_open) return;

            if (Input.GetKeyDown(KeyCode.Escape)) { if (_page != 0) ShowPage(0); else SetOpen(false); return; }
            HandleMouse();
            if (!_open) return;
            if (Input.GetKeyDown(KeyCode.DownArrow)) _sel = (_sel + 1) % _rows.Count;
            if (Input.GetKeyDown(KeyCode.UpArrow)) _sel = (_sel + _rows.Count - 1) % _rows.Count;

            Row r = _rows[_sel];
            if (IsEdit(r))
            {
                foreach (char ch in Input.inputString)
                {
                    if (ch == '\b')
                    {
                        if (r.EditIp && _ip.Length > 0) _ip = _ip.Substring(0, _ip.Length - 1);
                        if (r.EditPort && _port.Length > 0) _port = _port.Substring(0, _port.Length - 1);
                        if (r.EditPass && _pass.Length > 0) _pass = _pass.Substring(0, _pass.Length - 1);
                    }
                    else if (r.EditPass) { if (!char.IsControl(ch) && _pass.Length < CoopConfig.MaxPasswordLength) _pass += ch; }
                    else if (r.EditIp && (char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == ':') && _ip.Length < 64) _ip += ch;
                    else if (r.EditPort && char.IsDigit(ch) && _port.Length < 5) _port += ch;
                }
            }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (IsEdit(r)) _sel = (_sel + 1) % _rows.Count;
                else Activate(r);
            }
        }

        private static bool IsEdit(Row r) => r.EditIp || r.EditPort || r.EditPass;

        private static KeyCode MenuKey => CoopConfig.Key(Plugin.Cfg.ui.menuKey, KeyCode.F6);

        private void Refresh()
        {
            string line = S.IsLinked
                ? $"<color=#7CD957>CO-OP</color>  with {S.Partner.Name}" + (Plugin.Cfg.UsingHostSettings ? "  |  host's rules" : "") + (S.Partner.InRun ? $"  |  their rounds left: {S.Partner.RoundsLeft}" + (S.Partner.HasDoorKey ? "  |  has key" : "") : "  |  not in a run")
                : S.Transport != null ? "<color=#F08C1A>CO-OP</color>  " + S.Transport.Status
                : $"<color=#888>CO-OP  not connected ({MenuKey})</color>";
            if (!Plugin.Cfg.ui.showStatus) line = "";
            if (_status.text != line) _status.text = line;
            if (_toasts.fontSize != Plugin.Cfg.ui.toastFontSize) _toasts.fontSize = Plugin.Cfg.ui.toastFontSize;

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
            _hint.text = IsEdit(cur)
                ? "Type to edit  |  Backspace to delete  |  Enter: next  |  Esc: close"
                : $"Click or Enter: choose  |  Up/Down: move  |  Esc or {MenuKey}: close";
        }

        private void OnDestroy()
        {
            if (_canvasGo != null) Destroy(_canvasGo);
        }
    }
}
