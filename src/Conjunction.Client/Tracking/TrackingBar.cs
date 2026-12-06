using System;
using System.Collections.Generic;
using System.Linq;
using Conjunction.Shared;
using KSP.UI;
using KSP.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Conjunction
{
    /// <summary>
    /// Owner bar in the Tracking Station: a second row of stock filter buttons under the type filter bar (MapViewFiltering,
    /// "TrackingFilters (1)" in Top Bar). Buttons are copies of the stock Debris button (same frame, count badge) with our own
    /// click: All, Mine, My nation, one per nation (colour swatch), Player ▾ (stock PopupDialog listing the players).
    /// The active scope is lit; the rest are dimmed like an off stock filter. Badges count the vessels the list would show.
    /// </summary>
    public static class TrackingBar
    {
        private sealed class Btn { public GameObject Go; public Image Bg, Icon; public TextMeshProUGUI Count, Label; public TrackingScope Scope; public bool IsPlayerMenu, HasArt; public Color Tint = Color.white; }

        private static GameObject _bar;
        private static readonly List<Btn> _buttons = new List<Btn>();
        private static string _layout = "";
        private static float _next;
        private static PopupDialog _menu;
        private static readonly Color On = Color.white, Off = new Color(0.5f, 0.5f, 0.5f, 1f);

        public static void Update()
        {
            if (!TrackingFilter.Active || MapViewFiltering.Instance == null) { _bar = null; _buttons.Clear(); _layout = ""; return; }
            if (Time.realtimeSinceStartup < _next && _bar != null) return;
            _next = Time.realtimeSinceStartup + 0.5f;
            try
            {
                // a new bar is always filled: when the stock filter bar is replaced under us (entering the Tracking Station from
                // flight builds MapViewFiltering twice) our first bar dies with it and its layout key would skip the new one's Fill
                if (_bar == null) { _buttons.Clear(); _layout = ""; Build(); }
                if (_bar == null) return;
                string layout = Layout();
                if (layout != _layout) { Fill(); _layout = layout; }
                Paint();
            }
            catch (Exception e)
            {
                Debug.LogError("[Conjunction] Tracking bar: " + e); _next = Time.realtimeSinceStartup + 10f;
                if (_bar != null) UnityEngine.Object.Destroy(_bar); _bar = null; _buttons.Clear(); _layout = "";
            }
        }

        private static string Layout()
        {
            var s = TrackingFilter.Session;
            return s.MyNation + "|" + string.Join(",", s.Nations.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        }

        private static GameObject Template()
        {
            var bar = MapViewFiltering.Instance;
            var fb = bar.FilterButtons;
            if (fb != null) foreach (var f in fb) if (f != null && f.button != null) return f.button.gameObject;
            var b = bar.GetComponentInChildren<TrackingStationObjectButton>(true);
            return b != null ? b.gameObject : null;
        }

        private static void Build()
        {
            var stock = MapViewFiltering.Instance.transform as RectTransform;
            if (stock == null || Template() == null) return;
            _bar = new GameObject("Conj OwnerFilters", typeof(RectTransform));
            _bar.layer = stock.gameObject.layer;
            var rt = (RectTransform)_bar.transform;
            rt.SetParent(stock.parent, false);
            rt.anchorMin = rt.anchorMax = stock.anchorMin; rt.pivot = stock.pivot;
            rt.anchoredPosition = stock.anchoredPosition + new Vector2(0, -Mathf.Max(stock.rect.height, 44f) + 2);
            var hl = _bar.AddComponent<HorizontalLayoutGroup>();
            var shl = stock.GetComponent<HorizontalLayoutGroup>();
            if (shl != null) { hl.spacing = shl.spacing; hl.padding = shl.padding; hl.childAlignment = shl.childAlignment; }
            hl.childForceExpandWidth = hl.childForceExpandHeight = false; hl.childControlWidth = hl.childControlHeight = true;
            var fit = _bar.AddComponent<ContentSizeFitter>();
            fit.horizontalFit = fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            Debug.Log("[Conjunction] Tracking Station owner bar added under " + stock.name);
        }

        private static void Fill()
        {
            for (int i = _bar.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(_bar.transform.GetChild(i).gameObject);
            _buttons.Clear();
            var s = TrackingFilter.Session;
            Add("all", "All", new TrackingScope(ScopeKind.All), null, "All vessels");
            Add("mine", "Mine", new TrackingScope(ScopeKind.Mine), null, "My vessels");
            if (s.MyNation.Length > 0) Add("nation", "My nation", new TrackingScope(ScopeKind.MyNation), null, "My nation's vessels");
            var nations = s.Nations.Values.ToList();
            nations.Sort((a, b) => TrackingOrder.Compare("x", a.Name, "x", b.Name, "", s.MyNation));
            foreach (var n in nations) Add("nation", null, TrackingScope.OfNation(n.Name), NationView.ColorOf(n), n.Name);
            var p = Add("player", "Player...", default(TrackingScope), null, "One player's vessels");
            p.IsPlayerMenu = true; if (p.Count != null) p.Count.gameObject.SetActive(false);
        }

        /// <summary>
        /// One owner button. With icon art (Icons/&lt;icon&gt;.png) the State image shows it (tinted for a nation) and only the
        /// Player button gets text (the chosen name); without art, text labels and a colour swatch stand in.
        /// </summary>
        private static Btn Add(string icon, string label, TrackingScope scope, Color? tint, string tip)
        {
            var go = UnityEngine.Object.Instantiate(Template(), _bar.transform, false);
            go.name = "Conj " + (scope.Kind == ScopeKind.Nation ? "Nation " + scope.Name : label == null ? scope.Kind.ToString() : label.Replace("...", ""));
            go.SetActive(true);
            var tsob = go.GetComponent<TrackingStationObjectButton>();
            TextMeshProUGUI count = tsob != null ? tsob.textCount : go.GetComponentInChildren<TextMeshProUGUI>(true);
            Image state = tsob != null ? tsob.image : null;
            // drop the stock behaviours (they belong to a type filter); keep the frame, the State image, the count badge and the
            // stock tooltip. Two passes: the stock button script requires the Button, so it goes first.
            for (int pass = 0; pass < 2; pass++)
                foreach (var c in go.GetComponents<MonoBehaviour>())
                {
                    if (c == null || c is Graphic || c is KSP.UI.TooltipTypes.TooltipController_Text) continue;
                    string ns = c.GetType().Namespace ?? "";
                    bool stockScript = !(ns.StartsWith("UnityEngine") || ns.StartsWith("TMPro")) || c is UnityEngine.EventSystems.EventTrigger;
                    if (pass == 0 ? stockScript : c is Selectable) UnityEngine.Object.DestroyImmediate(c);
                }
            var tt = go.GetComponent<KSP.UI.TooltipTypes.TooltipController_Text>();
            if (tt != null) tt.SetText(tip);
            var b = new Btn { Go = go, Bg = go.GetComponent<Image>(), Count = count, Scope = scope, Icon = state, Tint = tint ?? Color.white };
            var button = go.GetComponent<Button>() ?? go.AddComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.targetGraphic = b.Bg;
            button.onClick.AddListener(() => Click(b));
            var art = Icons.Sprite(icon);
            bool playerMenu = label == "Player...";
            if (state != null)
            {
                var srt = state.rectTransform;
                if (art != null)
                {
                    state.sprite = art; state.color = b.Tint; state.preserveAspect = true; b.HasArt = true;
                    srt.anchorMin = srt.anchorMax = new Vector2(0, 0.5f); srt.pivot = new Vector2(0.5f, 0.5f);
                    srt.sizeDelta = new Vector2(28, 28); srt.anchoredPosition = new Vector2(21, 2);
                }
                else if (tint.HasValue)
                {
                    state.sprite = null; state.color = tint.Value;
                    srt.anchorMin = srt.anchorMax = new Vector2(0.5f, 0.55f);
                    srt.sizeDelta = new Vector2(18, 18); srt.anchoredPosition = Vector2.zero;
                }
                else state.enabled = false;
            }
            if (count != null && (art == null && label != null || playerMenu))
            {
                var lab = UnityEngine.Object.Instantiate(count.gameObject, go.transform, false);
                lab.name = "Label"; lab.SetActive(true);
                var t = lab.GetComponent<TextMeshProUGUI>();
                var lrt = t.rectTransform; lrt.anchorMin = Vector2.zero; lrt.anchorMax = Vector2.one; lrt.pivot = new Vector2(0.5f, 0.5f);
                lrt.offsetMin = new Vector2(art != null ? 38 : 4, 8); lrt.offsetMax = new Vector2(-4, -2);
                t.fontSize = 13; t.enableAutoSizing = false; t.alignment = art != null ? TextAlignmentOptions.Left : TextAlignmentOptions.Center;
                t.enableWordWrapping = false; t.color = Color.white;
                b.Label = t;
                SetLabel(b, art != null ? "" : label);
            }
            _buttons.Add(b);
            return b;
        }

        private static void SetLabel(Btn b, string text)
        {
            if (b.Label == null || b.Label.text == text) return;
            b.Label.text = text;
            var le = b.Go.GetComponent<LayoutElement>() ?? b.Go.AddComponent<LayoutElement>();
            float lead = b.HasArt ? 38 : 4;
            le.minWidth = le.preferredWidth = text.Length == 0 ? 42 : Mathf.Max(42, lead + b.Label.GetPreferredValues(text).x + 8);
        }

        private static void Click(Btn b)
        {
            if (b.IsPlayerMenu) { OpenPlayerMenu(); return; }
            TrackingFilter.SetScope(b.Scope);
            Paint();
        }

        private static void Paint()
        {
            var stock = TrackingFilter.StockVisible();
            var cur = TrackingFilter.Scope;
            foreach (var b in _buttons)
            {
                if (b.Go == null) continue;
                bool on = b.IsPlayerMenu ? cur.Kind == ScopeKind.Player : b.Scope.Equals(cur);
                if (b.Bg != null) b.Bg.color = on ? On : Off;
                if (b.HasArt && b.Icon != null) b.Icon.color = on ? b.Tint : Color.Lerp(b.Tint, new Color(0.45f, 0.45f, 0.45f), 0.45f);
                if (b.Label != null)
                {
                    b.Label.color = on ? Color.white : new Color(0.75f, 0.75f, 0.75f);
                    if (b.IsPlayerMenu) SetLabel(b, cur.Kind == ScopeKind.Player ? cur.Name : b.HasArt ? "" : "Player...");
                }
                if (!b.IsPlayerMenu && b.Count != null) b.Count.text = TrackingFilter.Count(stock, b.Scope).ToString();
            }
        }

        // ---------------------------------------------------------------- player menu
        /// <summary>Players for the menu: online first, then the rest, each A-Z; everyone with a nation or a vessel.</summary>
        public static List<string> Players()
        {
            var s = TrackingFilter.Session;
            var online = new HashSet<string>(s.Players.Values.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            var all = new HashSet<string>(online, StringComparer.OrdinalIgnoreCase);
            foreach (var k in s.PlayerNations.Keys) all.Add(k);
            foreach (var m in s.VesselMeta.Values) if (!string.IsNullOrEmpty(m.Owner)) all.Add(m.Owner);
            return all.OrderBy(n => online.Contains(n) ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void OpenPlayerMenu()
        {
            if (_menu != null) { _menu.Dismiss(); _menu = null; return; }
            var s = TrackingFilter.Session;
            var online = new HashSet<string>(s.Players.Values.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            var stock = TrackingFilter.StockVisible();
            var items = new List<DialogGUIBase>();
            foreach (var name in Players())
            {
                string who = name;
                string nation = s.NationOfPlayer(who); NationInfo n;
                string col = nation.Length > 0 && s.Nations.TryGetValue(nation, out n) ? "#" + ColorUtility.ToHtmlStringRGB(Color.Lerp(NationView.ColorOf(n), Color.white, 0.35f)) : "#c8c8c8";
                int c = TrackingFilter.Count(stock, TrackingScope.OfPlayer(who));
                string text = "<color=" + col + ">" + who + "</color>" + (string.Equals(who, s.MyName, StringComparison.OrdinalIgnoreCase) ? " (you)" : "")
                    + "  <color=#9a9a9a>" + (online.Contains(who) ? "online" : "offline") + " · " + c + "</color>";
                items.Add(new DialogGUIButton(text, () => { _menu = null; TrackingFilter.SetScope(TrackingScope.OfPlayer(who)); Paint(); }, 220, 24, true));
            }
            if (items.Count == 0) items.Add(new DialogGUILabel("No players yet"));
            items.Add(new DialogGUIButton("Cancel", () => { _menu = null; }, 220, 24, true));
            var box = new DialogGUIVerticalLayout(220, -1, 2, new RectOffset(4, 4, 4, 4), TextAnchor.UpperLeft, items.ToArray());
            var dlg = new MultiOptionDialog("ConjTrackPlayers", "", "Show one player's vessels", UISkinManager.defaultSkin, new Rect(0.5f, 0.5f, 250, 60), box);
            Vector2 at = new Vector2(0.5f, 0.5f);
            var pm = _buttons.FirstOrDefault(b => b.IsPlayerMenu);
            if (pm != null && pm.Go != null && UIMasterController.Instance != null)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(UIMasterController.Instance.uiCamera, pm.Go.transform.position);
                at = new Vector2(Mathf.Clamp01(sp.x / Screen.width), Mathf.Clamp(sp.y / Screen.height - 0.06f, 0.1f, 0.9f));
            }
            dlg.dialogRect = new Rect(at.x, at.y, 250, 60);
            _menu = PopupDialog.SpawnPopupDialog(new Vector2(at.x, at.y), new Vector2(at.x, at.y), dlg, false, UISkinManager.defaultSkin, false);
            if (_menu != null) _menu.OnDismiss = () => _menu = null;
        }
    }
}
