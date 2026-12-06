using System;
using System.Collections.Generic;
using Conjunction.Shared;
using KSP.UI;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Conjunction
{
    /// <summary>
    /// A vessel's multiplayer settings where KSP keeps a vessel's other settings (ui.md "Vessel access"): in flight a "Vessel access"
    /// group in the right-click menu of its command parts (root part if it has none): Recover, Terminate (click cycles Only me /
    /// My nation / Anyone) and "Who may use it..."; in the Tracking Station a right-click on the vessel's row. Both open the same
    /// stock dialog. Only the owner changes anything (the server checks too); everyone else sees the values.
    /// </summary>
    public static class VesselAccess
    {
        private static ClientSession S => Permissions.Session;
        private const string Group = "conjAccess", EvRecover = "conjRecover", EvTerminate = "conjTerminate", EvAccess = "conjAccess";
        public static readonly Access[] Levels = { Access.None, Access.Track, Access.Interact, Access.Fly };
        private static readonly RemoveScope[] Scopes = { RemoveScope.OnlyMe, RemoveScope.MyNation, RemoveScope.Anyone };

        public static string LevelName(Access a)
        {
            switch (a)
            {
                case Access.None: return "Hidden";
                case Access.Track: return "Can see";
                case Access.Interact: return "Dock / board";
                case Access.Fly: return "Can fly";
                default: return "Manage";
            }
        }
        public static string ScopeName(RemoveScope s) { return s == RemoveScope.OnlyMe ? "Only me" : (s == RemoveScope.MyNation ? "My nation" : "Anyone"); }
        /// <summary>The same setting as a non-owner reads it ("Only me" would be wrong in their menu).</summary>
        private static string ScopeFor(RemoveScope s, string owner, bool mine)
        {
            if (mine) return ScopeName(s);
            return s == RemoveScope.OnlyMe ? "Only " + owner : (s == RemoveScope.MyNation ? owner + "'s nation" : "Anyone");
        }

        // Rules just sent: shown until the server's copy matches (or 5 s), so a click shows at once.
        private static Guid _pendingId; private static List<AccessRule> _pending; private static float _pendingAt;

        private static bool Known(Guid id, out VesselMetaInfo m)
        {
            m = default(VesselMetaInfo);
            return S != null && S.InUniverse && S.VesselMeta.TryGetValue(id, out m);
        }
        private static List<AccessRule> RulesOf(Guid id, VesselMetaInfo m)
        {
            if (_pending != null && _pendingId == id && Time.realtimeSinceStartup - _pendingAt < 5f) return _pending;
            return m.Rules ?? new List<AccessRule>();
        }
        private static bool IsMine(VesselMetaInfo m) { return string.Equals(m.Owner, S.MyName, StringComparison.OrdinalIgnoreCase); }

        private static void Send(Guid id, List<AccessRule> next)
        {
            _pendingId = id; _pending = next; _pendingAt = Time.realtimeSinceStartup;
            S.SendVesselRules(id, next);
            Debug.Log("[Conjunction] Vessel access: sent " + string.Join(", ", next.ConvertAll(r => r.ToString()).ToArray()));
        }

        public static void SetScope(Guid id, byte kind, RemoveScope scope)
        {
            VesselMetaInfo m; if (!Known(id, out m) || !IsMine(m)) return;
            var next = new List<AccessRule>(RulesOf(id, m)); Perm.SetScope(next, kind, scope); Send(id, next);
        }

        public static void SetLevel(Guid id, byte kind, string name, Access? level)
        {
            VesselMetaInfo m; if (!Known(id, out m) || !IsMine(m)) return;
            var next = new List<AccessRule>(RulesOf(id, m));
            int at = next.FindIndex(r => r.Kind == kind && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            if (level == null) { if (at >= 0) next.RemoveAt(at); }
            else if (at >= 0) next[at] = new AccessRule { Kind = kind, Name = name, Level = level.Value };
            else next.Add(new AccessRule { Kind = kind, Name = name, Level = level.Value });
            Send(id, next);
        }

        private static void Cycle(Vessel v, byte kind)
        {
            if (v == null) return;
            VesselMetaInfo m; if (!Known(v.id, out m)) return;
            if (!IsMine(m)) { Permissions.Refuse("Only " + m.Owner + " can change " + v.GetDisplayName() + "'s settings"); return; }
            var cur = Perm.ScopeOf(RulesOf(v.id, m), kind);
            SetScope(v.id, kind, Scopes[((int)cur + 1) % Scopes.Length]);
            Refresh(v); Rebuild();
        }

        // ---------------------------------------------------------------- right-click menu (flight)
        private static float _nextScan;

        /// <summary>Called every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            try
            {
                if (_rebuild) { _rebuild = false; Spawn(); }
                if (_dlg != null && _fitAt > 0 && Time.frameCount >= _fitAt) { _fitAt = 0; FitInFlight(); }
                if (_dlg != null && S != null && !S.InUniverse) Close();
                if (!HighLogic.LoadedSceneIsFlight || Time.realtimeSinceStartup < _nextScan) return;
                _nextScan = Time.realtimeSinceStartup + 0.5f;
                var loaded = FlightGlobals.VesselsLoaded;
                for (int i = 0; i < loaded.Count; i++) Refresh(loaded[i]);
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Vessel access: " + e); _nextScan = Time.realtimeSinceStartup + 5f; }
        }

        private static readonly List<Part> _hosts = new List<Part>();
        private static void Refresh(Vessel v)
        {
            if (v == null || v.isEVA || v.parts == null || v.parts.Count == 0) return;
            _hosts.Clear();
            foreach (var p in v.parts) if (p != null && p.FindModuleImplementing<ModuleCommand>() != null) _hosts.Add(p);
            if (_hosts.Count == 0 && v.rootPart != null) _hosts.Add(v.rootPart);
            VesselMetaInfo m; bool known = Known(v.id, out m);
            bool mine = known && IsMine(m);
            var rules = known ? RulesOf(v.id, m) : null;
            string rec = known ? "Recover: " + ScopeFor(Perm.ScopeOf(rules, Perm.RecoverRule), m.Owner, mine) : "";
            string ter = known ? "Terminate: " + ScopeFor(Perm.ScopeOf(rules, Perm.TerminateRule), m.Owner, mine) : "";
            string acc = !known ? "" : (mine ? "Who may use it..." : "Owner: " + m.Owner + " (you: " + LevelName(S.MyAccess(v.id)) + ")");
            if (!known)
            {
                // hidden events still leave the "Vessel access" group header in the stock menu: take them out until known again
                foreach (var p in v.parts) if (p != null && p.Events.Contains(EvRecover)) p.Events.RemoveAll(e => e != null && (e.name == EvRecover || e.name == EvTerminate || e.name == EvAccess));
                return;
            }
            foreach (var p in _hosts)
            {
                Ensure(p);
                Show(p.Events[EvRecover], known, rec);
                Show(p.Events[EvTerminate], known, ter);
                Show(p.Events[EvAccess], known, acc);
            }
        }

        private static void Show(BaseEvent e, bool on, string name)
        {
            if (e == null) return;
            if (e.guiActive != on) { e.guiActive = on; e.guiActiveUnfocused = on; e.active = on; }
            if (on && e.guiName != name) e.guiName = name;
        }

        private static void Ensure(Part p)
        {
            if (p.Events.Contains(EvRecover)) return;
            Add(p, EvRecover, () => Cycle(p.vessel, Perm.RecoverRule));
            Add(p, EvTerminate, () => Cycle(p.vessel, Perm.TerminateRule));
            Add(p, EvAccess, () => Open(p.vessel, Input.mousePosition));
        }

        private static void Add(Part p, string name, BaseEventDelegate act)
        {
            var attr = new KSPEvent
            {
                guiName = name, active = false, guiActive = false, guiActiveUnfocused = false, unfocusedRange = 200f, guiActiveUncommand = true,
                requireFullControl = false, externalToEVAOnly = false, isPersistent = false,
                groupName = Group, groupDisplayName = "Vessel access", groupStartCollapsed = true,
            };
            p.Events.Add(new BaseEvent(p.Events, name, act, attr));
        }

        // ---------------------------------------------------------------- Tracking Station row right-click
        /// <summary>After SpaceTracking.ConstructUIList: a right-click on a row opens the vessel's access dialog.</summary>
        public static void HookRows(List<TrackingStationWidget> widgets)
        {
            if (widgets == null) return;
            foreach (var w in widgets)
            {
                if (w == null || w.toggle == null) continue;
                var h = w.toggle.gameObject.GetComponent<RowRightClick>() ?? w.toggle.gameObject.AddComponent<RowRightClick>();
                h.W = w;
            }
        }

        private class RowRightClick : MonoBehaviour, IPointerClickHandler
        {
            public TrackingStationWidget W;
            public void OnPointerClick(PointerEventData e)
            {
                if (e.button != PointerEventData.InputButton.Right || W == null || W.vessel == null) return;
                Open(W.vessel, e.position);
            }
        }

        // ---------------------------------------------------------------- dialog
        private static PopupDialog _dlg; private static Guid _dlgId; private static string _dlgName; private static Vector2 _dlgAt;
        private static bool _rebuild;
        private static int _fitAt;

        // Flight: the dialog opens where the part menu was clicked, which at a large UI scale put it over the navball. Once its
        // size is known (two frames after it spawns), its top goes just under the altimeter, so it ends above the navball when
        // there is room (at 720p and UI scale 150% there is not: KSP's own gauges fill most of the screen).
        private static void FitInFlight()
        {
            if (!HighLogic.LoadedSceneIsFlight || UIMasterController.Instance == null) return;
            var rt = _dlg.transform as RectTransform; var parent = rt != null ? rt.parent as RectTransform : null; if (parent == null) return;
            var cam = UIMasterController.Instance.uiCamera;
            var c = new Vector3[4]; rt.GetWorldCorners(c);
            Vector2 top = RectTransformUtility.WorldToScreenPoint(cam, c[1]), bottom = RectTransformUtility.WorldToScreenPoint(cam, c[0]);
            float h = top.y - bottom.y, want = Screen.height - 92f * GameSettings.UI_SCALE;
            if (h <= 0 || h > Screen.height) return;
            float dy = Mathf.Min(want, Screen.height) - top.y;
            if (bottom.y + dy < 0) dy = -bottom.y;   // taller than the room under the altimeter: keep it on screen
            if (Mathf.Abs(dy) < 2f) return;
            Vector3 a, b;
            if (RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, top, cam, out a) && RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, top + new Vector2(0, dy), cam, out b))
                rt.position += b - a;
        }
        public static bool IsOpen => _dlg != null;

        public static void Open(Vessel v, Vector2 screen)
        {
            if (v == null || S == null || !S.InUniverse) return;
            if (!S.VesselMeta.ContainsKey(v.id)) { Permissions.Refuse(v.GetDisplayName() + " is not on the server yet: its settings open once it is"); return; }
            _dlgId = v.id; _dlgName = ClientSession.Plain(v.GetDisplayName());
            _dlgAt = new Vector2(Mathf.Clamp(screen.x / Screen.width, 0.2f, 0.8f), Mathf.Clamp(screen.y / Screen.height, 0.3f, 0.75f));
            Spawn();
        }
        /// <summary>Same vessel, same place, current values (after a click).</summary>
        private static void Rebuild() { if (_dlg != null) _rebuild = true; }
        public static void Close() { if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static DialogGUIBase Row(string label, params DialogGUIBase[] cells)
        {
            var l = new List<DialogGUIBase> { new DialogGUILabel(label, 110, 24) };
            l.AddRange(cells);
            return new DialogGUIHorizontalLayout(false, false, 2, new RectOffset(0, 0, 0, 0), TextAnchor.MiddleLeft, l.ToArray());
        }
        private static DialogGUIBase Choice(string text, bool on, bool enabled, Callback act, float w)
        {
            string t = on ? "<b><color=#a0dc5a>" + text + "</color></b>" : text;
            if (!enabled) return new DialogGUILabel(on ? t : "<color=#808080>" + text + "</color>", w, 24);
            return new DialogGUIButton(t, () => { act(); Rebuild(); }, w, 24, false);
        }

        private static void Spawn()
        {
            if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); }
            VesselMetaInfo m;
            if (!Known(_dlgId, out m)) return;
            Guid id = _dlgId; bool mine = IsMine(m);
            var rules = RulesOf(id, m);
            var items = new List<DialogGUIBase>();
            string nation = m.Nation ?? "";
            items.Add(new DialogGUILabel("Owner: <b>" + m.Owner + "</b>" + (nation.Length > 0 ? "   Nation: " + NationView.Tag(nation) : "")
                + (mine ? "" : "   You: <b>" + LevelName(S.MyAccess(id)) + "</b>"), 500, 22));

            items.Add(new DialogGUILabel("<b>Who besides " + (mine ? "you" : m.Owner) + " may recover or terminate it</b>", 500, 22));
            foreach (byte kind in new[] { Perm.RecoverRule, Perm.TerminateRule })
            {
                var cur = Perm.ScopeOf(rules, kind); byte k = kind;
                var cells = new List<DialogGUIBase>();
                foreach (var sc in Scopes) { var s = sc; cells.Add(Choice(mine ? ScopeName(s) : ScopeFor(s, m.Owner, false), cur == s, mine, () => SetScope(id, k, s), mine ? 96 : 120)); }
                items.Add(Row(kind == Perm.RecoverRule ? "Recover" : "Terminate", cells.ToArray()));
            }

            items.Add(new DialogGUILabel("<b>Who may use it</b>", 500, 22));
            items.Add(new DialogGUILabel("<color=#9aa4ad>Hidden: not shown (found anyway within 2.5 km). Can see: on the map. Dock / board: dock, board, move crew. Can fly: take the controls. A nation's row overrides Everyone.</color>", 500, 40));
            AccessRow(items, id, rules, 0, "", "Everyone", mine);
            foreach (var n in S.Nations.Values) AccessRow(items, id, rules, 1, n.Name, NationView.Tag(n.Name), mine);
            if (!mine) items.Add(new DialogGUILabel("<color=#9aa4ad>Only " + m.Owner + " can change these.</color>", 500, 22));
            items.Add(new DialogGUIButton("Close", () => { _dlg = null; }, 120, 26, true));

            var box = new DialogGUIVerticalLayout(510, -1, 3, new RectOffset(6, 6, 6, 6), TextAnchor.UpperLeft, items.ToArray());
            var dlg = new MultiOptionDialog("ConjVesselAccess", "", _dlgName + ": access", UISkinManager.defaultSkin, new Rect(_dlgAt.x, _dlgAt.y, 530, 80), box);
            _dlg = PopupDialog.SpawnPopupDialog(_dlgAt, _dlgAt, dlg, false, UISkinManager.defaultSkin, false);
            if (_dlg != null) { var me = _dlg; _dlg.OnDismiss = () => { if (_dlg == me) _dlg = null; }; _fitAt = Time.frameCount + 2; }
        }

        private static void AccessRow(List<DialogGUIBase> items, Guid id, List<AccessRule> rules, byte kind, string name, string label, bool mine)
        {
            int at = rules.FindIndex(r => r.Kind == kind && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            var cells = new List<DialogGUIBase>();
            if (kind != 0) cells.Add(Choice("default", at < 0, mine, () => SetLevel(id, kind, name, null), 56));
            else cells.Add(new DialogGUILabel("", 56, 24));
            foreach (var lv in Levels) { var l = lv; cells.Add(Choice(LevelName(l), at >= 0 && rules[at].Level == l, mine, () => SetLevel(id, kind, name, l), 82)); }
            items.Add(Row(label, cells.ToArray()));
        }
    }
}
