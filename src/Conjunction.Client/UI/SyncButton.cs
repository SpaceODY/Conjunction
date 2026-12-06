using System;
using System.Collections.Generic;
using System.Linq;
using Conjunction.Shared;
using KSP.UI;
using KSP.UI.TooltipTypes;
using UnityEngine;
using UnityEngine.UI;

namespace Conjunction
{
    /// <summary>
    /// Sync (M5) beside KSP's own time-warp control (ui.md "Sync by time warp"): a button right of the stock warp arrows (and of the
    /// KSC/Tracking Station "warp to morning" button) in flight, KSC and Tracking Station. Pressing it drops a stock dialog listing
    /// every other player, nearest first (flight), each with their time gap; only players ahead can be picked (time only moves
    /// forward), and nothing is ever chosen for you.
    /// </summary>
    public static class SyncButton
    {
        public static ClientSession Session;
        /// <summary>Does the jump; returns the message for the player (already masked).</summary>
        public static Func<int, string> DoSync;

        private static GameObject _go;
        private static TooltipController_Text _tip;
        private static float _nextLook, _nextTip;
        private static PopupDialog _menu;

        private static bool Wanted()
        {
            if (Session == null || !Session.InUniverse) return false;
            var s = HighLogic.LoadedScene;
            return s == GameScenes.FLIGHT || s == GameScenes.SPACECENTER || s == GameScenes.TRACKSTATION;
        }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            try
            {
                if (!Wanted()) { Remove(); return; }
                if (_go == null && Time.realtimeSinceStartup >= _nextLook) { _nextLook = Time.realtimeSinceStartup + 1f; Create(); }
                if (_go != null && Time.realtimeSinceStartup >= _nextTip) { _nextTip = Time.realtimeSinceStartup + 1f; Place(); if (_tip != null) _tip.SetText(TipText()); }
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Sync button: " + e); _nextLook = Time.realtimeSinceStartup + 10f; }
        }

        private static void Remove()
        {
            if (_menu != null) { var m = _menu; _menu = null; m.Dismiss(); }
            if (_go != null) { UnityEngine.Object.Destroy(_go); _go = null; _tip = null; }
        }

        public static bool Exists => _go != null;

        private static UITimeWarpController Controller()
        {
            foreach (var c in UnityEngine.Object.FindObjectsOfType<UITimeWarpController>()) if (c != null && c.isActiveAndEnabled) return c;
            return null;
        }

        // Where it goes. KSC / Tracking Station: right of the warp arrows (UITimeWarpController) and the "warp to morning" button.
        // Flight: the warp arrows only slide out on hover (TimeQuadrant, UITimeWarpHoverController), so: right of the clock row
        // (MET button) and the telemetry icons beside it, on the clock row (ui.md "Sync by time warp").
        private static RectTransform _parent; private static readonly List<RectTransform> _rightOf = new List<RectTransform>(); private static RectTransform _row;

        private static bool FindAnchors()
        {
            _rightOf.Clear(); _parent = null; _row = null;
            if (HighLogic.LoadedSceneIsFlight)
            {
                var met = UnityEngine.Object.FindObjectOfType<KSP.UI.Screens.Flight.METDisplay>(); if (met == null) return false;
                var quad = met.transform.parent; if (quad == null || quad.parent == null) return false;
                _parent = quad.parent as RectTransform;
                _row = met.transform as RectTransform;
                var metButton = quad.Find("METButton") as RectTransform; _rightOf.Add(metButton != null ? metButton : _row);
                var tel = KSP.UI.Screens.Flight.TelemetryUpdate.Instance;
                if (tel != null) { var bg = tel.transform.Find("Background_Lg") as RectTransform; _rightOf.Add(bg != null ? bg : tel.transform as RectTransform); }
                return _parent != null;
            }
            var ctl = Controller(); if (ctl == null) return false;
            _parent = ctl.transform.parent as RectTransform; _row = ctl.transform as RectTransform; _rightOf.Add(_row);
            if (_parent != null) foreach (var m in _parent.GetComponentsInChildren<UIWarpToNextMorning>(false)) _rightOf.Add(m.transform as RectTransform);
            // Tracking Station: the stock vessel-type filter row starts right there and runs to the CommNet button (and into the
            // Exit button at 720p/150%), so the button goes at the end of our own owner-filter row under it instead
            // (TrackingBar "Conj OwnerFilters"); until that row exists, after the stock filters
            if (HighLogic.LoadedScene == GameScenes.TRACKSTATION)
            {
                var owner = OwnerRow();
                if (owner != null) { _rightOf.Clear(); _rightOf.Add(owner); _row = owner; }
                else if (MapViewFiltering.Instance != null)
                    foreach (var f in MapViewFiltering.Instance.GetComponentsInChildren<KSP.UI.Screens.TrackingStationObjectButton>(false)) _rightOf.Add(f.transform as RectTransform);
            }
            return _parent != null;
        }

        private const string OwnerRowName = "Conj OwnerFilters";
        private static RectTransform OwnerRow()
        {
            var top = _parent != null ? _parent.parent : null; if (top == null) return null;
            var t = top.Find(OwnerRowName) as RectTransform;
            return t != null && t.gameObject.activeInHierarchy ? t : null;
        }

        private static readonly Vector3[] _c = new Vector3[4];
        private static void Place()
        {
            if (_go == null || _parent == null || _row == null) return;
            if (_rightOf.Exists(r => r == null)) { var keep = _parent; FindAnchors(); if (_parent != keep) return; }   // a stock row was rebuilt
            if (HighLogic.LoadedScene == GameScenes.TRACKSTATION && _row != null && _row.name != OwnerRowName && OwnerRow() != null) { var keep = _parent; FindAnchors(); if (_parent != keep || _row == null) return; }
            float right = float.MinValue;
            foreach (var r in _rightOf) { if (r == null || !r.gameObject.activeInHierarchy) continue; r.GetWorldCorners(_c); if (_c[2].x > right) right = _c[2].x; }
            if (right == float.MinValue) return;
            _row.GetWorldCorners(_c); float mid = (_c[0].y + _c[1].y) * 0.5f;
            var local = _parent.InverseTransformPoint(new Vector3(right, mid, _row.position.z));
            var rt = (RectTransform)_go.transform;
            var want = new Vector3(local.x + 4f, local.y, 0f);
            if ((rt.localPosition - want).sqrMagnitude > 0.25f) rt.localPosition = want;
        }

        private static void Create()
        {
            if (!FindAnchors()) return;
            var parent = _parent;
            _go = new GameObject("Conj Sync", typeof(RectTransform));
            _go.layer = parent.gameObject.layer;
            var rt = (RectTransform)_go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f); rt.pivot = new Vector2(0f, 0.5f);
            rt.sizeDelta = HighLogic.LoadedSceneIsFlight ? new Vector2(26, 26) : new Vector2(30, 30);
            rt.localScale = Vector3.one;
            Place();

            var img = _go.AddComponent<Image>();
            var sprite = Icons.Sprite("sync");
            if (sprite != null) { img.sprite = sprite; img.preserveAspect = true; }
            img.color = new Color(0.86f, 0.9f, 0.92f, 1f);
            var b = _go.AddComponent<Button>();
            b.targetGraphic = img;
            var cb = b.colors; cb.normalColor = Color.white; cb.highlightedColor = new Color(1f, 0.85f, 0.35f); cb.pressedColor = new Color(0.8f, 0.7f, 0.3f); b.colors = cb;
            b.onClick.AddListener(Toggle);
            if (sprite == null)
            {
                // no art shipped: text, never placeholder art
                img.color = new Color(0, 0, 0, 0.35f);
                var tgo = new GameObject("Label", typeof(RectTransform)); tgo.transform.SetParent(_go.transform, false);
                var t = tgo.AddComponent<TMPro.TextMeshProUGUI>(); t.text = "Sync"; t.fontSize = 11; t.alignment = TMPro.TextAlignmentOptions.Center;
                var trt = (RectTransform)tgo.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
                rt.sizeDelta = new Vector2(40, 24);
            }
            var stockTip = parent.GetComponentInChildren<TooltipController_Text>(true);
            if (stockTip != null && stockTip.prefab != null) { _tip = _go.AddComponent<TooltipController_Text>(); _tip.prefab = stockTip.prefab; _tip.SetText(TipText()); }
            Debug.Log("[Conjunction] Sync button added beside the time-warp control (" + HighLogic.LoadedScene + ")");
        }

        // ---------------------------------------------------------------- the list
        public struct Row { public int Id; public string Name; public double Gap; public double Dist; public bool Known; }

        /// <summary>Other players: nearest first (a vessel they control in my game, flight only), then by time gap, ahead first.</summary>
        public static List<Row> Rows()
        {
            var rows = new List<Row>();
            if (Session == null) return rows;
            double my = Planetarium.GetUniversalTime(); long now = Session.Clock.ServerNowUs();
            var me = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            var dist = new Dictionary<int, double>();
            if (me != null)
                foreach (var v in FlightGlobals.Vessels)
                {
                    if (v == null || v == me) continue;
                    int who = Session.ControllerOf(v.id); if (who == 0 || who == Session.MyId) continue;
                    double d = Vector3d.Distance(v.GetWorldPos3D(), me.GetWorldPos3D());
                    double old; if (!dist.TryGetValue(who, out old) || d < old) dist[who] = d;
                }
            foreach (var p in Session.Players.Values)
            {
                if (p.Id == Session.MyId) continue;
                double ut = p.UTNow(now); double d;
                rows.Add(new Row { Id = p.Id, Name = p.Name, Known = ut > 0, Gap = ut > 0 ? ut - my : 0, Dist = dist.TryGetValue(p.Id, out d) ? d : double.NaN });
            }
            return rows.OrderBy(r => double.IsNaN(r.Dist) ? 1 : 0).ThenBy(r => double.IsNaN(r.Dist) ? 0 : r.Dist)
                       .ThenByDescending(r => r.Known ? r.Gap : double.MinValue).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool CanSync(Row r) { return r.Known && r.Gap > Ghosts.GroupGapS; }

        public static string GapText(Row r)
        {
            if (!r.Known) return "time not known yet";
            if (Math.Abs(r.Gap) <= Ghosts.GroupGapS) return "same time";
            string t = KSPUtil.PrintTime(Math.Abs(r.Gap), 2, false);
            return r.Gap > 0 ? t + " ahead" : t + " behind";
        }

        private static string TipText()
        {
            int ahead = Rows().Count(CanSync);
            return ahead == 0 ? "Sync time: nobody is ahead of you" : "Sync time: " + ahead + (ahead == 1 ? " player is" : " players are") + " ahead of you";
        }

        private static string DistText(double d) { return d < 1000 ? d.ToString("F0") + " m" : (d < 1e6 ? (d / 1000).ToString("F1") + " km" : (d / 1e6).ToString("F1") + " Mm"); }

        public static void Toggle()
        {
            if (_menu != null) { var m = _menu; _menu = null; m.Dismiss(); return; }
            Open();
        }

        public static void Open()
        {
            if (_go == null || Session == null) return;
            var items = new List<DialogGUIBase>();
            items.Add(new DialogGUILabel("<color=#9aa4ad>Jump forward to a player's time. Their changed vessels stop being ghosts. Time only moves forward.</color>", 330, 34));
            var rows = Rows();
            foreach (var r in rows)
            {
                var row = r;
                string nation = Session.NationOfPlayer(r.Name);
                string text = r.Name + (nation.Length > 0 ? "  " + NationView.Tag(nation) : "") + "\n<size=11>" + GapText(r) + (double.IsNaN(r.Dist) ? "" : "  ·  " + DistText(r.Dist)) + "</size>";
                if (CanSync(r)) items.Add(new DialogGUIButton(text, () => { _menu = null; Confirm(row); }, 330, 38, true));
                else items.Add(new DialogGUILabel("<color=#808080>" + text + "</color>", 330, 38));
            }
            if (rows.Count == 0) items.Add(new DialogGUILabel("No other players online", 330, 24));
            items.Add(new DialogGUIButton("Close", () => { _menu = null; }, 330, 24, true));
            var box = new DialogGUIVerticalLayout(330, -1, 3, new RectOffset(4, 4, 4, 4), TextAnchor.UpperLeft, items.ToArray());

            Vector2 at = new Vector2(0.3f, 0.75f);
            if (UIMasterController.Instance != null)
            {
                var c = new Vector3[4]; ((RectTransform)_go.transform).GetWorldCorners(c);
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(UIMasterController.Instance.uiCamera, c[0]);
                // the dialog is 360 wide at UI scale 1 and scales with it: its left edge at the button's, at any scale
                at = new Vector2(UiLayout.DialogRightOf(sp.x, 360f, GameSettings.UI_SCALE, Screen.width), Mathf.Clamp01(sp.y / Screen.height - 0.02f));
            }
            var dlg = new MultiOptionDialog("ConjSync", "", "Sync time", UISkinManager.defaultSkin, new Rect(at.x, at.y, 360, 60), box);
            _menu = PopupDialog.SpawnPopupDialog(at, at, dlg, false, UISkinManager.defaultSkin, false);
            if (_menu != null) { var me = _menu; _menu.OnDismiss = () => { if (_menu == me) _menu = null; }; }
        }

        private static void Confirm(Row r)
        {
            int pid = r.Id;
            var dlg = new MultiOptionDialog("ConjSyncConfirm",
                "Jump forward " + KSPUtil.PrintTime(r.Gap, 3, false) + " to " + r.Name + "'s time?\n\nTheir vessels stop being ghosts and you can meet them. Time only moves forward: you cannot come back.",
                "Sync to " + r.Name, HighLogic.UISkin,
                new DialogGUIButton("Jump forward", () => { string msg = DoSync != null ? DoSync(pid) : "Not ready"; ScreenMessages.PostScreenMessage("Conjunction: " + msg, 5f, ScreenMessageStyle.UPPER_CENTER); }, true),
                new DialogGUIButton("Cancel", () => { }, true));
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin);
        }
    }
}
