using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Conjunction.Shared;
using LiteNetLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;

namespace Conjunction
{
    /// <summary>
    /// Main menu, "no panel" design (ui.md "Main menu"). The stock KSP logo is left exactly as it is. Under it, centred on it,
    /// floating in the scene with only a soft shadow: the Conjunction mark + name, the server's name and "players / ping",
    /// a faint divider, then the stock 3D buttons that stay (Enter Universe = stock Start Game, so LaunchGate's startGame
    /// prefix runs; Settings, Credits, Quit relabelled Return to Launcher), and a footnote. The other stock buttons are hidden at runtime.
    /// The server is never shown by address: only its own name, from the status query (ServerPing).
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, false)]
    public class MenuPanel : MonoBehaviour
    {
        private static readonly Color Grey = new Color(0.78f, 0.80f, 0.83f), Quiet = new Color(0.60f, 0.63f, 0.67f),
            Foot = new Color(0.50f, 0.53f, 0.57f), LogoRed = new Color(0.86f, 0.16f, 0.12f);
        private const float EnterScale = 1.35f;

        private MainMenu _menu;
        private readonly List<GameObject> _hidden = new List<GameObject>();
        private Camera _cam;
        private RectTransform _root;
        private TextMeshProUGUI _brand, _server, _stats, _foot;
        private Image _mark, _divider, _underline;
        private Vector2 _layoutFor; private Vector3 _camPos; private Quaternion _camRot;
        private readonly List<Renderer> _logoR = new List<Renderer>();
        private Rect _logo; private bool _logoFound;
        private Vector3 _startHome, _settingHome, _creditsHome, _quitHome; // the stock positions, to lay out from
        private Vector3 _startScale; private int _layouts;

        // server status (ServerPing), no connection
        private NetManager _net; private readonly EventBasedNetListener _listener = new EventBasedNetListener();
        private readonly ConcurrentQueue<KeyValuePair<double, byte[]>> _inbox = new ConcurrentQueue<KeyValuePair<double, byte[]>>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private volatile IPEndPoint _ep; private string _epFor = ""; private volatile bool _resolving;   // set by the DNS worker
        private long _token; private double _sentMs = -1, _nextPingMs;
        private string _name = ""; private int _players = -1, _max, _ms; private volatile bool _noAnswer;

        private double Now { get { lock (_clock) return _clock.Elapsed.TotalMilliseconds; } }

        private void Start() { StartCoroutine(Place()); }

        private IEnumerator Place()
        {
            yield return null; yield return null; // let MainMenu finish its own Start (and LaunchGate relabel Start Game)
            try
            {
                _menu = FindObjectOfType<MainMenu>();
                if (_menu == null || _menu.startBtn == null || _menu.settingBtn == null || _menu.creditsBtn == null || _menu.quitBtn == null)
                { Debug.LogWarning("[Conjunction] Menu: main menu buttons not found"); yield break; }
                foreach (var b in new[] { _menu.commBtn, _menu.spaceportBtn, _menu.merchandiseBtn, _menu.buyMakingHistoryBtn, _menu.buySerenityBtn })
                    if (b != null) { _hidden.Add(b.gameObject); b.gameObject.SetActive(false); }
                _cam = CameraFor(_menu.startBtn.gameObject.layer);
                _startHome = _menu.startBtn.transform.position; _settingHome = _menu.settingBtn.transform.position;
                _creditsHome = _menu.creditsBtn.transform.position; _quitHome = _menu.quitBtn.transform.position;
                _startScale = _menu.startBtn.transform.localScale;
                _menu.startBtn.transform.localScale = _startScale * EnterScale;
                Glow(_menu.startBtn.Text);
                if (_menu.quitBtn.Text != null) _menu.quitBtn.Text.enableWordWrapping = false; // "Return to Launcher" wrapped in the stock box
                BuildOverlay();
                FindLogo();
                Debug.Log("[Conjunction] Menu: no-panel layout on, " + _hidden.Count + " stock buttons hidden, camera " + (_cam != null ? _cam.name : "none"));
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Menu layout: " + e); }
        }

        private void OnDestroy()
        {
            try { if (_net != null) _net.Stop(); } catch (Exception) { }
            if (_root != null) Destroy(_root.gameObject);
        }

        private void Update()
        {
            if (_menu == null || _root == null) return;
            foreach (var g in _hidden) if (g != null && g.activeSelf) g.SetActive(false); // stock may switch them back on
            // The menu camera glides in after load and moves away for Credits / Start: the layout follows the camera while
            // the logo is on screen (the first menu page), and the overlay shows only then.
            bool home = _cam != null && LogoOnScreen();
            if (home)
            {
                var size = new Vector2(Screen.width, Screen.height);
                var ct = _cam.transform;
                if (size != _layoutFor || (ct.position - _camPos).sqrMagnitude > 1e-8f || Quaternion.Angle(ct.rotation, _camRot) > 0.001f)
                { _layoutFor = size; _camPos = ct.position; _camRot = ct.rotation; Layout(); }
            }
            if (_root.gameObject.activeSelf != home) _root.gameObject.SetActive(home);
            Ping();
            Refresh();
        }

        // ---- layout ----

        private void Layout()
        {
            float u = Screen.height / 1080f;
            FindLogo();
            float cx, top;
            if (_logoFound) { cx = _logo.center.x; top = _logo.yMin; } // screen px, y up: yMin = logo bottom
            else
            {   // no logo renderer found: the stock column started about one button spacing under it
                Vector3 s = ToScreen(_startHome), g = ToScreen(_settingHome);
                cx = s.x; top = s.y + (s.y - g.y) * 1.25f;
            }
            Vector3 hs = ToScreen(_startHome), hg = ToScreen(_settingHome);
            float sp = Mathf.Clamp(Mathf.Abs(hs.y - hg.y), 30 * u, 90 * u); // stock button spacing at this camera pose
            float y = top - 40 * u;
            // brand row: mark + CONJUNCTION, centred as one (2026-12-06 sizing pass: both about twice the first cut)
            float fb = Mathf.Max(24f, 34 * u); Size(_brand, fb);
            float bw = _brand.preferredWidth, mw = Mathf.Max(44f, 60 * u), gap = 14 * u, row = mw + gap + bw;
            Put(_mark.rectTransform, cx - row / 2 + mw / 2, y, mw, mw);
            Put(_brand.rectTransform, cx - row / 2 + mw + gap + bw / 2, y, bw + 4, 2.2f * fb);
            // server name about the size of Settings / Credits, stats a step smaller;
            // Enter Universe (stock size x EnterScale) stays the biggest line
            float fs = Mathf.Max(32f, 48 * u), ft = Mathf.Max(20f, 30 * u); // the 3D menu font reads smaller than its size
            y -= 0.5f * mw + 0.95f * fs; Size(_server, fs); Put(_server.rectTransform, cx, y, 900 * u, 2.2f * fs);
            y -= 0.65f * fs + 0.75f * ft; Size(_stats, ft); Put(_stats.rectTransform, cx, y, 700 * u, 2.2f * ft);
            y -= 0.6f * ft + 14 * u; Put(_divider.rectTransform, cx, y, 180 * u, Mathf.Max(1f, u));
            y -= sp; Move(_menu.startBtn, cx, y);
            var eb = ScreenBounds(_menu.startBtn);
            Put(_underline.rectTransform, cx, (eb.height > 0 ? eb.yMin : y - 18 * u) - Mathf.Max(6f, 0.2f * sp), 64 * u, Mathf.Max(1f, 2 * u));
            y -= sp * 1.3f; Move(_menu.settingBtn, cx, y);
            y -= sp; Move(_menu.creditsBtn, cx, y);
            y -= sp; Move(_menu.quitBtn, cx, y); FitCollider(_menu.quitBtn);
            float ff = Mathf.Max(12f, 13 * u); y -= sp; Size(_foot, ff); Put(_foot.rectTransform, cx, y, 600 * u, 2.2f * ff);
            if (++_layouts > 1) return; // once per menu in the log: the camera glide relays out every frame
            Debug.Log("[Conjunction] Menu layout " + Screen.width + "x" + Screen.height + ": server " + (int)fs + " px, stats " + (int)ft + " px, logo " + (_logoFound ? "found" : "estimated") + " centre x " + (int)cx + ", bottom y " + (int)top);
        }

        /// <summary>Puts a stock 3D button so its text's centre is at the screen point (x, y).</summary>
        private void Move(TextProButton3D b, float x, float y)
        {
            if (_cam == null) return;
            var t = b.transform;
            try { if (b.Text != null) b.Text.ForceMeshUpdate(); } catch (Exception) { }
            var r = ScreenBounds(b);
            Vector3 at = ToScreen(t.position);
            Vector2 off = r.height > 0 ? r.center - new Vector2(at.x, at.y) : Vector2.zero; // text centre vs pivot
            t.position = _cam.ScreenToWorldPoint(new Vector3(x - off.x, y - off.y, at.z));
        }

        /// <summary>The longer "Return to Launcher" label is wider than the stock Quit hit box: widen the box to the text.</summary>
        private static void FitCollider(TextProButton3D b)
        {
            var col = b.GetComponent<BoxCollider>(); var rend = b.Text != null ? b.Text.GetComponent<Renderer>() : null;
            if (col == null || rend == null) return;
            float w = Mathf.Abs(b.transform.InverseTransformVector(new Vector3(rend.bounds.size.x, 0, 0)).x);
            if (w > col.size.x) col.size = new Vector3(w * 1.05f, col.size.y, col.size.z);
        }

        private Rect ScreenBounds(TextProButton3D b)
        {
            var rend = b.Text != null ? b.Text.GetComponent<Renderer>() : b.GetComponentInChildren<Renderer>();
            return rend != null ? ScreenRect(rend.bounds) : new Rect();
        }

        private Rect ScreenRect(Bounds w)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                var p = ToScreen(new Vector3(i % 2 == 0 ? w.min.x : w.max.x, (i / 2) % 2 == 0 ? w.min.y : w.max.y, i / 4 == 0 ? w.min.z : w.max.z));
                x0 = Mathf.Min(x0, p.x); y0 = Mathf.Min(y0, p.y); x1 = Mathf.Max(x1, p.x); y1 = Mathf.Max(y1, p.y);
            }
            return Rect.MinMaxRect(x0, y0, x1, y1);
        }

        private Vector3 ToScreen(Vector3 world) { return _cam != null ? _cam.WorldToScreenPoint(world) : Vector3.zero; }
        private bool OnScreen(Vector3 world)
        {
            var p = ToScreen(world);
            return p.z > 0 && p.x >= 0 && p.x <= Screen.width && p.y >= 0 && p.y <= Screen.height;
        }

        /// <summary>The stock KSP logo: renderers named like "logo" seen by the menu camera. Logged once, so a miss is visible.</summary>
        private void FindLogo()
        {
            if (_cam == null || _logoR.Count > 0) { LogoRect(); return; }
            var names = new List<string>();
            foreach (var r in FindObjectsOfType<Renderer>())
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                string n = r.gameObject.name;
                if (n.IndexOf("logo", StringComparison.OrdinalIgnoreCase) < 0 && (r.transform.parent == null || r.transform.parent.name.IndexOf("logo", StringComparison.OrdinalIgnoreCase) < 0)) continue;
                if ((_cam.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                _logoR.Add(r); names.Add(n + " (" + r.GetType().Name + ")");
            }
            LogoRect();
            Debug.Log("[Conjunction] Menu logo: " + (names.Count > 0 ? string.Join("; ", names.ToArray()) : "none found"));
        }

        private void LogoRect()
        {
            _logoFound = false;
            foreach (var r in _logoR)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                var s = ScreenRect(r.bounds);
                if (s.width < 40 || s.width > Screen.width * 0.8f) continue;
                _logo = _logoFound ? Rect.MinMaxRect(Mathf.Min(_logo.xMin, s.xMin), Mathf.Min(_logo.yMin, s.yMin), Mathf.Max(_logo.xMax, s.xMax), Mathf.Max(_logo.yMax, s.yMax)) : s;
                _logoFound = true;
            }
        }

        private bool LogoOnScreen()
        {
            if (_logoR.Count == 0) return OnScreen(_startHome);
            LogoRect();
            return _logoFound && _logo.xMax > 0 && _logo.xMin < Screen.width && _logo.yMax > 0 && _logo.yMin < Screen.height && ToScreen(_logoR[0].bounds.center).z > 0;
        }

        private static Camera CameraFor(int layer)
        {
            Camera best = null;
            foreach (var c in Camera.allCameras)
                if (c != null && c.enabled && (c.cullingMask & (1 << layer)) != 0 && (best == null || c.depth > best.depth)) best = c;
            return best;
        }

        // ---- overlay ----

        private void BuildOverlay()
        {
            var go = new GameObject("Conjunction Menu");
            go.layer = LayerMask.NameToLayer("UI");
            var canvas = go.AddComponent<Canvas>();
            var ui = KSP.UI.UIMasterController.Instance != null ? KSP.UI.UIMasterController.Instance.uiCamera : null;
            if (ui != null) { canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = ui; canvas.planeDistance = 1f; }
            else canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5;
            canvas.pixelPerfect = false;
            _root = go.GetComponent<RectTransform>();
            DontDestroyOnLoad(go); // destroyed with this addon (OnDestroy), so it never outlives the main menu
            var font = _menu.startBtn.Text != null ? _menu.startBtn.Text.font : null;
            _mark = Img("Mark", Color.white);
            var tex = Icons.Texture("conjunction-mark");
            if (tex != null) _mark.sprite = UnityEngine.Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            else _mark.enabled = false;
            _mark.preserveAspect = true;
            var sh = _mark.gameObject.AddComponent<Shadow>(); sh.effectColor = new Color(0, 0, 0, 0.6f); sh.effectDistance = new Vector2(1, -1);
            var sans = UISkinManager.TMPFont ?? font; // KSP's own UI font: small grey lines stay readable
            _brand = Label("Brand", sans, Grey); _brand.fontStyle = FontStyles.Bold; _brand.text = "CONJUNCTION"; _brand.characterSpacing = 20;
            _server = Label("Server", font, Color.white);
            _stats = Label("Stats", sans, Quiet);
            _divider = Img("Divider", new Color(1, 1, 1, 0.2f));
            _underline = Img("Underline", LogoRed);
            _foot = Label("Footnote", sans, Foot); _foot.text = "Change server in the Conjunction launcher";
        }

        private Image Img(string name, Color c)
        {
            var g = new GameObject(name, typeof(RectTransform)); g.layer = _root.gameObject.layer; g.transform.SetParent(_root, false);
            var i = g.AddComponent<Image>(); i.color = c; i.raycastTarget = false; return i;
        }

        private TextMeshProUGUI Label(string name, TMP_FontAsset font, Color c)
        {
            var g = new GameObject(name, typeof(RectTransform)); g.layer = _root.gameObject.layer; g.transform.SetParent(_root, false);
            var t = g.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.color = c; t.alignment = TextAlignmentOptions.Center; t.enableWordWrapping = false; t.overflowMode = TextOverflowModes.Ellipsis;
            t.richText = false; t.raycastTarget = false; // server names are data: no markup
            Shadowed(t);
            return t;
        }

        /// <summary>Soft dark drop shadow (TMP underlay) for legibility over the stars and the planet.</summary>
        private static void Shadowed(TMP_Text t)
        {
            try
            {
                var m = t.fontMaterial; // instance
                if (!m.HasProperty(ShaderUtilities.ID_UnderlayColor)) return;
                m.EnableKeyword(ShaderUtilities.Keyword_Underlay);
                m.SetColor(ShaderUtilities.ID_UnderlayColor, new Color(0, 0, 0, 0.8f));
                m.SetFloat(ShaderUtilities.ID_UnderlayOffsetX, 0.35f); m.SetFloat(ShaderUtilities.ID_UnderlayOffsetY, -0.35f);
                m.SetFloat(ShaderUtilities.ID_UnderlayDilate, 0.4f); m.SetFloat(ShaderUtilities.ID_UnderlaySoftness, 0.6f);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Menu text shadow: " + e.Message); }
        }

        /// <summary>Enter Universe: soft warm glow around the stock yellow text (TMP glow, else a warm soft underlay).</summary>
        private static void Glow(TMP_Text t)
        {
            if (t == null) return;
            try
            {
                var m = t.fontMaterial;
                if (m.HasProperty(ShaderUtilities.ID_GlowColor))
                {
                    m.EnableKeyword(ShaderUtilities.Keyword_Glow);
                    m.SetColor(ShaderUtilities.ID_GlowColor, new Color(1f, 0.72f, 0.2f, 0.45f));
                    m.SetFloat(ShaderUtilities.ID_GlowOffset, 0f); m.SetFloat("_GlowInner", 0.1f);
                    m.SetFloat(ShaderUtilities.ID_GlowOuter, 0.45f); m.SetFloat(ShaderUtilities.ID_GlowPower, 0.75f);
                }
                else if (m.HasProperty(ShaderUtilities.ID_UnderlayColor))
                {
                    m.EnableKeyword(ShaderUtilities.Keyword_Underlay);
                    m.SetColor(ShaderUtilities.ID_UnderlayColor, new Color(1f, 0.7f, 0.15f, 0.35f));
                    m.SetFloat(ShaderUtilities.ID_UnderlayOffsetX, 0f); m.SetFloat(ShaderUtilities.ID_UnderlayOffsetY, 0f);
                    m.SetFloat(ShaderUtilities.ID_UnderlayDilate, 0.5f); m.SetFloat(ShaderUtilities.ID_UnderlaySoftness, 0.9f);
                }
                Debug.Log("[Conjunction] Menu: Enter Universe glow on shader " + m.shader.name);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Menu glow: " + e.Message); }
        }

        /// <summary>Font size in screen pixels (canvas units differ from pixels by the canvas scale).</summary>
        private void Size(TextMeshProUGUI t, float px) { t.fontSize = px * _root.rect.height / Mathf.Max(1, Screen.height); }

        /// <summary>Centre (x, y) in screen pixels, y up. The canvas has no scaler, so canvas units are pixels.</summary>
        private void Put(RectTransform r, float x, float y, float w, float h)
        {
            var cr = _root.rect;
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f); r.pivot = new Vector2(0.5f, 0.5f);
            float sx = cr.width / Mathf.Max(1, Screen.width), sy = cr.height / Mathf.Max(1, Screen.height);
            r.sizeDelta = new Vector2(w * sx, h * sy);
            r.anchoredPosition = new Vector2((x - Screen.width / 2f) * sx, (y - Screen.height / 2f) * sy);
        }

        private void Refresh()
        {
            bool have = ServerHost().Length > 0 && LaunchGate.Ok;
            _server.gameObject.SetActive(have); _stats.gameObject.SetActive(have);
            if (!have) return;
            string name = _name.Length > 0 ? _name : SessionName();
            var addon = ConjunctionAddon.Instance;
            if (addon != null) name = addon.FilteredServerName(name); // the player's swear-word filter (chat Options) covers server names too
            _server.text = name.Length > 0 ? name : "Conjunction server";
            _stats.text = _players >= 0 ? _players + " / " + _max + " online · " + _ms + " ms"
                        : _noAnswer ? "No answer from the server" : "Checking the server …";
        }

        // ---- server status ----

        private static string ServerHost() { var a = ConjunctionAddon.Instance; return a != null ? a.MenuHost : ""; }
        private static string SessionName() { var a = ConjunctionAddon.Instance; return a != null ? PublicList.CleanName(a.MenuServerName) ?? "" : ""; }

        private void Ping()
        {
            string host = ServerHost(); int port = ConjunctionAddon.Instance != null ? ConjunctionAddon.Instance.MenuPort : 0;
            if (host.Length == 0 || port <= 0) return;
            string key = host + ":" + port;
            if (key != _epFor && !_resolving)
            {
                _resolving = true; _ep = null; _epFor = key;
                ThreadPool.QueueUserWorkItem(_ => // DNS can block: off the main thread
                {
                    IPEndPoint ep = null;
                    try
                    {
                        IPAddress ip;
                        if (!IPAddress.TryParse(host, out ip))
                        {
                            var all = Dns.GetHostAddresses(host);
                            foreach (var a in all) if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
                            if (ip == null && all.Length > 0) ip = all[0];
                        }
                        if (ip != null) ep = new IPEndPoint(ip, port);
                    }
                    catch (Exception) { }
                    _ep = ep; _resolving = false;
                    if (ep == null) _noAnswer = true;
                });
            }
            if (_net == null)
            {
                _net = new NetManager(_listener, new SecureLayer(false)) { UnconnectedMessagesEnabled = true, IPv6Enabled = true, UnsyncedEvents = true };
                _listener.NetworkReceiveUnconnectedEvent += (from, r, t) => { _inbox.Enqueue(new KeyValuePair<double, byte[]>(Now, r.GetRemainingBytes())); };
                if (!_net.Start()) { _net = null; _noAnswer = true; return; }
            }
            KeyValuePair<double, byte[]> got;
            while (_inbox.TryDequeue(out got))
            {
                var st = ServerPing.ReadReply(new LiteNetLib.Utils.NetDataReader(got.Value));
                if (st == null || st.Token != _token || _sentMs < 0) continue;
                _ms = (int)Math.Round(got.Key - _sentMs); _sentMs = -1;
                _players = st.Players; _max = st.MaxPlayers; _noAnswer = false;
                _name = PublicList.CleanName(st.Name) ?? "";
                if (_name.Length > 48) _name = _name.Substring(0, 48);
            }
            double now = Now;
            if (_sentMs >= 0 && now - _sentMs > 3000) { _sentMs = -1; _noAnswer = _players < 0; }
            if (_ep != null && _sentMs < 0 && now >= _nextPingMs)
            {
                var b = new byte[8]; new System.Random().NextBytes(b); _token = BitConverter.ToInt64(b, 0);
                _sentMs = now; _nextPingMs = now + 5000;
                _net.SendUnconnectedMessage(ServerPing.Request(_token), _ep);
            }
        }
    }
}
