using System;
using System.Collections.Generic;
using System.Text;
using Conjunction.Shared;
using UnityEngine;
using UnityEngine.UI;

namespace Conjunction
{
    /// <summary>
    /// Nation, players online and the space race in KSP's own Administration building (ui.md "Administration building"). A stock dialog
    /// fills the stock screen's strategy-detail panel while it is idle (hidden while a strategy is selected) during a Conjunction session, with three pages (Nation / Players / Space race) whose
    /// text is read live from the session. Without a nation it offers the nation choice (NationChoice), which also pops up by itself
    /// the first time a player without a nation reaches the Space Center.
    /// </summary>
    public static class AdminPanel
    {
        public static ClientSession Session;
        /// <summary>Masks addresses and secrets (ConjunctionAddon.UiSafe).</summary>
        public static Func<string, string> Mask = s => s;
        public enum Page { Nation, Players, Race }
        public static Page Current = Page.Nation;
        private static PopupDialog _dlg;
        private static bool _inAdmin, _installed;
        private static int _openAt = -1;
        public static bool IsOpen { get { return _dlg != null; } }

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            // EventVoid wants an instance target (EvtDelegate reads evt.Target.GetType(); a static method throws)
            var l = new Listener();
            GameEvents.onGUIAdministrationFacilitySpawn.Add(l.Spawn);
            GameEvents.onGUIAdministrationFacilityDespawn.Add(l.Despawn);
        }

        private static bool On { get { return Session != null && Session.State == SessionState.Connected; } }

        private sealed class Listener { public void Spawn() { OnSpawn(); } public void Despawn() { OnDespawn(); } }
        private static void OnSpawn() { _inAdmin = true; _openAt = Time.frameCount + 2; }   // after the stock screen builds
        private static void OnDespawn() { _inAdmin = false; Close(); _tab = null; }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            // the despawn event does not come when the scene changes under the building (seen: KSC reload, then launch): the
            // stock screen's own instance decides
            var adm = KSP.UI.Screens.Administration.Instance;
            if (_inAdmin && (adm == null || HighLogic.LoadedScene != GameScenes.SPACECENTER) && Time.frameCount > _openAt + 10) { _inAdmin = false; _tab = null; }
            if (_dlg != null && (!On || !_inAdmin || _builtFor != Session.MyNation || _builtFounder != NationManage.IsFounder)) Close();   // founder handed over: button follows
            if (_dlg == null && _inAdmin && adm != null && On && _openAt >= 0 && Time.frameCount >= _openAt) Open();
            if (_dlg == null) return;
            // it sits in the strategy-detail panel's idle space: out of the way while a strategy is selected there
            bool show = adm == null || adm.SelectedWrapper == null;
            if (_dlg.gameObject.activeSelf != show) { _dlg.gameObject.SetActive(show); StockIdleText(!show); }
            var tab = ReturnTab();
            if (tab != null && tab.activeSelf == show) tab.SetActive(!show);
            if (show && Time.realtimeSinceStartup >= _nextPlace) { _nextPlace = Time.realtimeSinceStartup + 1f; Place(); }
        }

        private static string _builtFor = "";
        private static bool _builtFounder;
        private static float _nextPlace;

        // The stock screen's upper-right list (strategy details; "Nothing selected" when idle), or null.
        private static RectTransform Slot()
        {
            var adm = KSP.UI.Screens.Administration.Instance;
            if (adm == null) return null;
            var t = adm.transform.Find("Admin/bg and aspectFitter/content_space/Panel_upperRight/ListAndScrollbar");
            return t as RectTransform;
        }

        // While a strategy is selected the panel steps aside, and the stock screen has no way to unselect: a copy of the stock
        // "Active Strategies" tab, at the right end of the same row, brings it back (Administration.UnselectStrategy).
        private static GameObject _tab;
        private static GameObject ReturnTab()
        {
            if (_tab != null) return _tab;
            var adm = KSP.UI.Screens.Administration.Instance; if (adm == null) return null;
            var src = adm.transform.Find("Admin/bg and aspectFitter/content_space/Panel_bottom/Tab/ActiveStrategiesTab") as RectTransform;
            if (src == null) return null;
            _tab = UnityEngine.Object.Instantiate(src.gameObject, src.parent, false);
            _tab.name = "ConjunctionMultiplayerTab";
            var rt = (RectTransform)_tab.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(1, 1); rt.anchoredPosition = new Vector2(-src.rect.width * 0.5f, src.anchoredPosition.y);
            var text = _tab.GetComponentInChildren<TMPro.TextMeshProUGUI>(true);
            if (text != null) text.text = "Multiplayer";
            var b = _tab.AddComponent<Button>();
            b.targetGraphic = _tab.GetComponent<Image>();
            b.onClick.AddListener(Unselect);
            _tab.SetActive(false);
            return _tab;
        }

        private static void Unselect()
        {
            var a = KSP.UI.Screens.Administration.Instance; if (a == null) return;
            a.UnselectStrategy();
            // UnselectStrategy leaves the strategy button lit (and a click on it would not select it again)
            foreach (var r in a.GetComponentsInChildren<KSP.UI.UIRadioButton>())
                if (r.CurrentState == KSP.UI.UIRadioButton.State.True) r.SetState(KSP.UI.UIRadioButton.State.False, KSP.UI.UIRadioButton.CallType.APPLICATION, null, false);
        }

        // the stock "Nothing selected" line would show through the dialog's translucent background
        private static void StockIdleText(bool on)
        {
            var slot = Slot(); if (slot == null) return;
            var t = slot.Find("Panel/ScrollRect/UIList/Text noSelection");
            if (t != null && t.gameObject.activeSelf != on) t.gameObject.SetActive(on);
        }

        // The stock list's own scrollbar (right edge of the slot): the panel stays left of it (it overlapped it by its width).
        private static RectTransform Bar(RectTransform slot)
        {
            foreach (var sb in slot.GetComponentsInChildren<Scrollbar>(false))
                if (sb.direction == Scrollbar.Direction.BottomToTop || sb.direction == Scrollbar.Direction.TopToBottom) return sb.transform as RectTransform;
            return null;
        }

        private static Vector2 _builtSize;

        // size of the stock panel it covers (canvas units; MainCanvas and DialogCanvas share the UI scale)
        private static void Size(RectTransform slot, out float W, out float H)
        {
            var bar = slot != null ? Bar(slot) : null;
            float barW = bar != null ? bar.rect.width : 0;
            W = slot != null ? Mathf.Clamp(slot.rect.width - barW - 4, 280, 460) : 330;
            H = slot != null ? Mathf.Clamp(slot.rect.height, 360, 640) : 420;
        }

        private static void Place()
        {
            var slot = Slot(); if (slot == null || _dlg == null) return;
            // the stock panel changes size with the resolution and the UI scale (aspect fitter): build the panel again to match
            float sw, sh; Size(slot, out sw, out sh);
            if (Mathf.Abs(sw - _builtSize.x) > 6 || Mathf.Abs(sh - _builtSize.y) > 6) { Close(); _openAt = Time.frameCount + 1; return; }
            var rt = _dlg.transform as RectTransform; if (rt == null) return;
            var w = new Vector3[4]; slot.GetWorldCorners(w);
            var bar = Bar(slot);
            if (bar != null) { var b = new Vector3[4]; bar.GetWorldCorners(b); if (b[0].x > w[0].x && b[0].x < w[2].x) w[2].x = b[0].x; }
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.position = (w[0] + w[2]) * 0.5f;
        }

        public static void Open()
        {
            if (_dlg != null || !On) return;
            _builtFor = Session.MyNation;
            bool none = _builtFor.Length == 0;
            // size to the stock panel it covers (canvas units; MainCanvas and DialogCanvas share the UI scale)
            var slot = Slot();
            float W, H; Size(slot, out W, out H);
            _builtSize = new Vector2(W, H);
            var tabs = new DialogGUIHorizontalLayout(true, false, 4, new RectOffset(), TextAnchor.MiddleCenter,
                PageButton(Page.Nation, "Nation", (W - 30) / 3), PageButton(Page.Players, "Players", (W - 30) / 3), PageButton(Page.Race, "Space race", (W - 30) / 3));
            var items = new List<DialogGUIBase> { tabs };
            bool founder = !none && NationManage.IsFounder;
            _builtFounder = founder;
            float scrollH = H - 100 - (none || founder ? 36 : 0);
            items.Add(new DialogGUIScrollList(new Vector2(W - 20, scrollH), false, true,
                new DialogGUIVerticalLayout(10, 100, 4, new RectOffset(6, 24, 6, 6), TextAnchor.UpperLeft,
                    new DialogGUIContentSizer(ContentSizeFitter.FitMode.Unconstrained, ContentSizeFitter.FitMode.PreferredSize, true),
                    new DialogGUILabel(Text, W - 50, -1))));
            if (none) items.Add(new DialogGUIButton("Choose your nation...", () => NationChoice.Open(), W - 20, 30, false));
            if (founder) items.Add(new DialogGUIButton("Manage my nation...", () => NationManage.Open(), W - 20, 30, false));
            var dlg = new MultiOptionDialog("ConjAdminPanel", "", "Multiplayer", HighLogic.UISkin, W, items.ToArray());
            _dlg = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, false);
            if (_dlg == null) return;
            var me = _dlg;   // a rebuild (nation chosen) opens the next one before this one is destroyed
            _dlg.onDestroy.AddListener(() => { if (_dlg == me) _dlg = null; if (_dlg == null) StockIdleText(true); });
            Place(); StockIdleText(false);
            Debug.Log("[Conjunction] Administration panel opened (" + Current + ", " + W.ToString("F0") + "x" + H.ToString("F0") + (slot == null ? ", no stock panel found" : "") + ")");
        }

        public static void Close() { if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static DialogGUIToggleButton PageButton(Page p, string label, float w)
        {
            return new DialogGUIToggleButton(() => Current == p, label, on => { if (on) Current = p; }, w, 28);
        }

        // ---------- page text (rebuilt by the label every frame it is shown; small lists) ----------

        private const string Dim = "#9aa4ad";
        private static string C(string col, string s) { return "<color=" + col + ">" + s + "</color>"; }

        public static string Text()
        {
            if (!On) return "";
            try
            {
                switch (Current)
                {
                    case Page.Players: return Players();
                    case Page.Race: return Race();
                    default: return Nation();
                }
            }
            catch (Exception e) { return "(" + e.GetType().Name + ")"; }
        }

        private static bool Online(string name)
        {
            foreach (var p in Session.Players.Values) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static int Firsts(string nation)
        {
            int n = 0;
            foreach (var f in Session.Board) if (string.Equals(f.Nation, nation, StringComparison.OrdinalIgnoreCase)) n++;
            return n;
        }

        private static string Nation()
        {
            var sb = new StringBuilder();
            string mine = Session.MyNation;
            if (mine.Length > 0)
            {
                NationInfo n; Session.Nations.TryGetValue(mine, out n);
                sb.Append("<size=120%><b>").Append(NationView.Tag(mine)).Append("</b></size>\n");
                if (n != null) sb.Append(C(Dim, "Founded by " + Mask(n.Founder))).Append('\n');
                if (n != null) sb.Append(C(Dim, n.Locked ? "Locked: joining needs the founder's password" : "Open: anyone can join")).Append('\n');
                sb.Append('\n').Append("<b>Members</b>\n");
                var members = new List<string>();
                foreach (var kv in Session.PlayerNations) if (string.Equals(kv.Value, mine, StringComparison.OrdinalIgnoreCase)) members.Add(kv.Key);
                members.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (var m in members) sb.Append("  ").Append(Mask(m)).Append(Online(m) ? C(Dim, "  online") : "").Append('\n');
                sb.Append('\n').Append("<b>Space race</b>\n  ").Append(Firsts(mine)).Append(" of ").Append(Session.Board.Count).Append(" firsts taken so far\n");
                sb.Append('\n').Append(C(Dim, "Your nation shares one career: funds, science, reputation and the tech tree.")).Append('\n');
            }
            else
            {
                string removedFrom = NationChoice.RemovedFrom();
                if (removedFrom != null) sb.Append(C(Dim, "The founder of " + removedFrom + " removed you from it.")).Append('\n');
                sb.Append("<b>You have not chosen a nation yet.</b>\n");
                sb.Append(C(Dim, "Found your own or join one. You share its career, funds and science. The choice is permanent.")).Append('\n');
            }
            var others = new List<NationInfo>();
            foreach (var o in Session.Nations.Values) if (!string.Equals(o.Name, mine, StringComparison.OrdinalIgnoreCase)) others.Add(o);
            sb.Append('\n').Append("<b>").Append(mine.Length > 0 ? "Other nations" : "Nations").Append("</b>\n");
            if (others.Count == 0) sb.Append(C(Dim, "  none yet")).Append('\n');
            foreach (var o in others)
            {
                int members = 0; foreach (var kv in Session.PlayerNations) if (string.Equals(kv.Value, o.Name, StringComparison.OrdinalIgnoreCase)) members++;
                sb.Append("  ").Append(NationView.Tag(o.Name)).Append(C(Dim, "  " + members + (members == 1 ? " member" : " members") + ", " + Firsts(o.Name) + (Firsts(o.Name) == 1 ? " first" : " firsts") + (o.Locked ? ", password" : ""))).Append('\n');
            }
            return sb.ToString().TrimEnd();
        }

        private static string Players()
        {
            var sb = new StringBuilder();
            sb.Append("<b>Players online (").Append(Session.Players.Count).Append(")</b>\n");
            if (Session.Players.Count == 0) { sb.Append(C(Dim, "  none")); return sb.ToString(); }
            var list = new List<PlayerInfo>(Session.Players.Values);
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            bool inGame = HighLogic.CurrentGame != null;
            double now = inGame ? Planetarium.GetUniversalTime() : 0;
            long nowUs = Session.Clock.ServerNowUs();
            foreach (var p in list)
            {
                bool me = p.Id == Session.MyId;
                string nation = Session.NationOfPlayer(p.Name);
                sb.Append("  <b>").Append(Mask(p.Name)).Append("</b>").Append(me ? C(Dim, " (you)") : "").Append('\n');
                sb.Append("     ").Append(nation.Length > 0 ? NationView.Tag(nation) : C(Dim, "no nation yet"));
                sb.Append(C(Dim, "  ·  " + Where(p.Scene)));
                if (!me && inGame && p.UT > 0)
                {
                    double gap = p.UTNow(nowUs) - now;
                    sb.Append(C(Dim, "  ·  " + Gap(gap)));
                }
                sb.Append('\n');
            }
            sb.Append('\n').Append(C(Dim, "Players more than 2 minutes ahead see your changes as ghosts, and you see theirs, until someone syncs (the button beside the time-warp arrows)."));
            return sb.ToString();
        }

        private static string Gap(double gap)
        {
            if (Math.Abs(gap) <= Ghosts.GroupGapS) return "same time";
            return KSPUtil.PrintTimeCompact(Math.Abs(gap), false) + (gap > 0 ? " ahead" : " behind");
        }

        private static string Where(string scene)
        {
            switch (scene)
            {
                case "FLIGHT": return "flying";
                case "SPACECENTER": return "Space Center";
                case "TRACKSTATION": return "Tracking Station";
                case "EDITOR": return "building";
                case "MAINMENU": case "": return "menu";
                default: return scene.ToLowerInvariant();
            }
        }

        private static string Race()
        {
            var sb = new StringBuilder();
            sb.Append("<b>Space race: firsts (").Append(Session.Board.Count).Append(")</b>\n");
            if (Session.Board.Count == 0) { sb.Append(C(Dim, "No firsts yet. The first nation to reach a milestone (first launch, first orbit, first Mun landing ...) takes it.")); return sb.ToString(); }
            var groups = new List<string>(); var byBody = new Dictionary<string, List<RaceFirst>>();
            foreach (var f in Session.Board)
            {
                int i = f.Path.IndexOf('/'); string body = i > 0 ? f.Path.Substring(0, i) : "General";
                if (!byBody.ContainsKey(body)) { byBody[body] = new List<RaceFirst>(); groups.Add(body); }
                byBody[body].Add(f);
            }
            foreach (var g in groups)
            {
                sb.Append('\n').Append("<b>").Append(g).Append("</b>\n");
                foreach (var f in byBody[g])
                    sb.Append("  ").Append(RaceFirst.Title(f.Path)).Append("  ").Append(f.Nation.Length > 0 ? NationView.Tag(f.Nation) : "-")
                      .Append(f.Player.Length > 0 ? C(Dim, "  " + Mask(f.Player)) : "").Append('\n');
            }
            return sb.ToString().TrimEnd();
        }
    }
}
