using System;
using System.Collections.Generic;
using System.Reflection;
using Conjunction.Shared;
using HarmonyLib;
using KSP.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Conjunction
{
    /// <summary>
    /// Groups the stock Tracking Station list by owner after SpaceTracking.ConstructUIList: nation groups (mine first, then A-Z),
    /// players without a nation, unowned. A header row per player ("Kerbal Union · Bill · 4") folds its group on click; fold
    /// state lasts the game session. No headers when the scope is one player (Mine / Player). Rows stay stock widgets, so the
    /// stock selection (listToggleGroup) is untouched; only their sibling order and visibility change.
    /// </summary>
    public static class TrackingList
    {
        private static readonly Dictionary<string, bool> _folded = new Dictionary<string, bool>();
        private const float FoldBox = 18f; // px, the +/- box on a group header
        private static readonly List<GameObject> _headers = new List<GameObject>();
        private static FieldInfo _widgets, _container;
        public static int Headers => _headers.Count;

        private static List<TrackingStationWidget> Widgets(SpaceTracking st)
        {
            if (_widgets == null) _widgets = AccessTools.Field(typeof(SpaceTracking), "vesselWidgets");
            return _widgets != null ? _widgets.GetValue(st) as List<TrackingStationWidget> : null;
        }

        private static Transform Container(SpaceTracking st)
        {
            if (_container == null) _container = AccessTools.Field(typeof(SpaceTracking), "listContainer");
            return _container != null ? _container.GetValue(st) as Transform : null;
        }

        public static void Arrange(SpaceTracking st)
        {
            foreach (var h in _headers) if (h != null) { h.SetActive(false); UnityEngine.Object.Destroy(h); }
            _headers.Clear();
            var widgets = Widgets(st); var box = Container(st);
            if (widgets == null || box == null || widgets.Count == 0) return;
            VesselAccess.HookRows(widgets);

            var s = TrackingFilter.Session;
            var rows = new List<Row>();
            foreach (var w in widgets)
            {
                if (w == null || w.vessel == null) continue;
                var r = new Row { W = w }; TrackingFilter.OwnerOf(w.vessel, out r.Owner, out r.Nation); rows.Add(r);
            }
            var sorted = TrackingOrder.Sort(rows, r => r.Owner, r => r.Nation, s.MyName, s.MyNation);
            var kind = TrackingFilter.Scope.Kind;
            bool headers = kind != ScopeKind.Mine && kind != ScopeKind.Player;

            int sib = 0, i = 0;
            while (i < sorted.Count)
            {
                string key = TrackingOrder.GroupKey(sorted[i].Owner);
                int j = i; while (j < sorted.Count && TrackingOrder.GroupKey(sorted[j].Owner) == key) j++;
                bool folded = headers && _folded.ContainsKey(key) && _folded[key];
                if (headers)
                {
                    var hdr = MakeHeader(sorted[i].W, box, sorted[i].Owner, sorted[i].Nation, j - i, key, folded);
                    if (hdr != null) { hdr.transform.SetSiblingIndex(sib++); _headers.Add(hdr); }
                }
                for (int k = i; k < j; k++)
                {
                    var go = sorted[k].W.gameObject;
                    go.transform.SetSiblingIndex(sib++);
                    if (go.activeSelf == folded) go.SetActive(!folded);
                }
                i = j;
            }
        }

        private sealed class Row { public TrackingStationWidget W; public string Owner = "", Nation = ""; }

        /// <summary>A copy of a stock row with the widget, toggle and icon removed: same font, background and width.</summary>
        private static GameObject MakeHeader(TrackingStationWidget like, Transform box, string owner, string nation, int count, string key, bool folded)
        {
            var go = UnityEngine.Object.Instantiate(like.gameObject, box, false);
            go.name = "Conj Header " + (owner.Length > 0 ? owner : "unowned");
            go.SetActive(true);
            var w = go.GetComponent<TrackingStationWidget>();
            TextMeshProUGUI name = w != null ? w.textName : null, status = w != null ? w.textStatus : null, info = w != null ? w.textInfo : null;
            var icon = w != null && w.iconSprite != null ? w.iconSprite.gameObject : null;
            var toggle = w != null ? w.toggle : go.GetComponent<Toggle>();
            if (w != null) UnityEngine.Object.DestroyImmediate(w);
            Graphic bg = null;
            if (toggle != null)
            {
                bg = toggle.targetGraphic;
                if (toggle.graphic != null) toggle.graphic.enabled = false; // the "selected" highlight
                toggle.group = null;
                UnityEngine.Object.DestroyImmediate(toggle);
            }
            foreach (var c in go.GetComponents<Component>()) // stock hover/tooltip behaviours refer to the vessel
            {
                if (!(c is MonoBehaviour)) continue;
                string ns = c.GetType().Namespace ?? "";
                if (ns.StartsWith("UnityEngine") || ns.StartsWith("TMPro")) continue; // layout, graphics, text
                UnityEngine.Object.DestroyImmediate(c);
            }
            foreach (var t in go.GetComponents<UnityEngine.EventSystems.EventTrigger>()) UnityEngine.Object.DestroyImmediate(t); // hover hooks of the old row
            // the icon frame becomes the fold box: "+" folded, "-" open
            if (icon != null)
            {
                var frame = icon.transform.parent != null && icon.transform.parent != go.transform ? icon.transform.parent.gameObject : null;
                icon.SetActive(false);
                if (frame != null && status != null)
                {
                    var frt = frame.GetComponent<RectTransform>();
                    var fit = frame.GetComponent<AspectRatioFitter>(); if (fit != null) fit.enabled = false;
                    // a fixed small square, vertically centred, like KSP's own list expanders: the stock frame stretches to
                    // the row's height (anchors / layout group), which made a tall thin bar
                    var fle = frame.GetComponent<LayoutElement>() ?? frame.AddComponent<LayoutElement>();
                    fle.minWidth = fle.preferredWidth = fle.minHeight = fle.preferredHeight = FoldBox;
                    fle.flexibleWidth = fle.flexibleHeight = 0; fle.ignoreLayout = true;
                    frt.anchorMin = frt.anchorMax = new Vector2(0f, 0.5f); frt.pivot = new Vector2(0f, 0.5f);
                    frt.sizeDelta = new Vector2(FoldBox, FoldBox); frt.anchoredPosition = new Vector2(6f, 0f);
                    var mark = UnityEngine.Object.Instantiate(status.gameObject, frame.transform, false);
                    mark.name = "Fold";
                    var mt = mark.GetComponent<TextMeshProUGUI>();
                    var mrt = mt.rectTransform; mrt.anchorMin = Vector2.zero; mrt.anchorMax = Vector2.one; mrt.offsetMin = mrt.offsetMax = Vector2.zero; mrt.pivot = new Vector2(0.5f, 0.5f);
                    mt.text = folded ? "+" : "-"; mt.alignment = TextAlignmentOptions.Center; mt.fontStyle = FontStyles.Bold; mt.fontSize = 14;
                    mt.enableWordWrapping = false; mt.color = Color.white;
                }
            }
            string col = "#c8c8c8";
            NationInfo n;
            if (nation.Length > 0 && TrackingFilter.Session.Nations.TryGetValue(nation, out n))
                col = "#" + ColorUtility.ToHtmlStringRGB(Color.Lerp(NationView.ColorOf(n), Color.white, 0.35f)); // readable on the grey row
            if (name != null)
            {
                name.text = "<color=" + col + ">" + TrackingOrder.Header(owner, nation, count) + "</color>";
                name.fontStyle = FontStyles.Bold;
                var nrt = name.rectTransform; nrt.offsetMin = new Vector2(30, nrt.offsetMin.y); nrt.anchoredPosition = new Vector2(30, -3);
            }
            if (status != null) status.text = "";
            if (info != null) info.text = "";
            var b = go.AddComponent<Button>();
            if (bg == null) bg = go.GetComponent<Graphic>();
            b.targetGraphic = bg;
            b.onClick.AddListener(() => Fold(key));
            var le = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            le.minHeight = le.preferredHeight = 26;
            return go;
        }

        public static void Fold(string key)
        {
            bool f; _folded.TryGetValue(key, out f); _folded[key] = !f;
            Debug.Log("[Conjunction] Tracking group " + (key.Length > 0 ? "player" : "unowned") + (f ? " unfolded" : " folded"));
            TrackingFilter.Refresh();
        }

        public static bool IsFolded(string owner) { bool f; return _folded.TryGetValue(TrackingOrder.GroupKey(owner), out f) && f; }

        /// <summary>A vessel this client sees in another time (M5 ghost): dimmed name with a "ghost" tag.</summary>
        public static void MarkGhost(TrackingStationWidget w)
        {
            if (w == null || w.textName == null || w.vessel == null) return;
            const string tag = " <color=#8a96a3>(ghost)</color>";
            bool ghost = Ghosts.IsGhost(w.vessel);
            string t = w.textName.text ?? "";
            if (ghost && !t.EndsWith(tag)) { w.textName.text = t + tag; w.textName.alpha = 0.65f; }
            else if (!ghost && t.EndsWith(tag)) { w.textName.text = t.Substring(0, t.Length - tag.Length); w.textName.alpha = 1f; }
        }
    }
}
