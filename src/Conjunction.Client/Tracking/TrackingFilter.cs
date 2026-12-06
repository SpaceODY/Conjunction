using System;
using System.Collections.Generic;
using System.Reflection;
using Conjunction.Shared;
using HarmonyLib;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Tracking Station owner filter (ui.md "Tracking Station filters"): whose vessels the stock list and the map show
    /// (All / Mine / My nation / a nation / a player), ANDed with the stock vessel-type filter. Only narrows: vessels the server
    /// never sent (hidden by permissions) are not in FlightGlobals at all, and nothing here adds one.
    /// Hooks: postfix MapViewFiltering.CheckAgainstFilter (list, orbit lines, icons, targeting all ask it) and postfix
    /// SpaceTracking.ConstructUIList (grouped list, TrackingList). Outside the Tracking Station stock behaviour is untouched.
    /// </summary>
    public static class TrackingFilter
    {
        public static ClientSession Session;
        public static TrackingScope Scope = TrackingScope.All;
        /// <summary>Called after a scope change (the window saves ui.cfg).</summary>
        public static Action Changed;

        private static bool _installed, _bypass;
        private static FieldInfo _typeFilter, _tracked;

        public static bool InTrackingStation => HighLogic.LoadedScene == GameScenes.TRACKSTATION;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var h = new Harmony("conjunction.tracking");
            _typeFilter = AccessTools.Field(typeof(MapViewFiltering), "vesselTypeFilter");
            _tracked = AccessTools.Field(typeof(SpaceTracking), "trackedVessels");
            Patch(h, AccessTools.Method(typeof(MapViewFiltering), nameof(MapViewFiltering.CheckAgainstFilter), new[] { typeof(Vessel) }), nameof(FilterPostfix));
            Patch(h, AccessTools.Method(typeof(SpaceTracking), "ConstructUIList"), nameof(ListPostfix));
            // the row rewrites its texts in Update (seen in-game: a tag set after ConstructUIList was gone a frame later)
            Patch(h, AccessTools.Method(typeof(TrackingStationWidget), "Update"), nameof(RowPostfix));
        }

        private static void Patch(Harmony h, MethodBase target, string postfix)
        {
            try
            {
                if (target == null) throw new Exception("target method not found");
                h.Patch(target, postfix: new HarmonyMethod(typeof(TrackingFilter), postfix));
                Debug.Log("[Conjunction] Tracking Station hook " + target.DeclaringType.Name + "." + target.Name + " installed");
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not patch for " + postfix + ": " + e.Message); }
        }

        // ---------------------------------------------------------------- data
        /// <summary>Owner and nation of a vessel ("" when the server has not described it: debris without meta, asteroids).</summary>
        public static void OwnerOf(Vessel v, out string owner, out string nation)
        {
            owner = ""; nation = "";
            VesselMetaInfo m;
            if (Session == null || v == null || !Session.VesselMeta.TryGetValue(v.id, out m)) return;
            owner = m.Owner ?? "";
            nation = !string.IsNullOrEmpty(m.Nation) ? m.Nation : Session.NationOfPlayer(owner);
        }

        public static bool Pass(Vessel v, TrackingScope s)
        {
            if (s.IsAll) return true;
            if (Session == null) return true;
            string owner, nation; OwnerOf(v, out owner, out nation);
            return TrackingScope.Matches(s, owner, nation, Session.MyName, Session.MyNation);
        }

        public static bool Active => InTrackingStation && Session != null && Session.InUniverse;

        private static void FilterPostfix(Vessel __0, ref bool __result)
        {
            try
            {
                if (!__result || _bypass || Scope.IsAll || !Active) return;
                __result = Pass(__0, Scope);
            }
            catch (Exception) { }
        }

        private static void ListPostfix(SpaceTracking __instance)
        {
            try { if (Active) TrackingList.Arrange(__instance); }
            catch (Exception e) { Debug.LogError("[Conjunction] Tracking list: " + e); }
        }

        private static void RowPostfix(TrackingStationWidget __instance)
        {
            try { if (Active) TrackingList.MarkGhost(__instance); } catch (Exception) { }
        }

        // ---------------------------------------------------------------- scope
        public static void SetScope(TrackingScope s)
        {
            if (s.Equals(Scope)) return;
            Scope = s;
            Debug.Log("[Conjunction] Tracking scope " + s);
            try { if (Changed != null) Changed(); } catch (Exception) { }
            Refresh();
        }

        /// <summary>Rebuild the list and map as a stock filter change does (SpaceTracking.OnMapViewFiltersModified -> ConstructUIList).</summary>
        public static void Refresh()
        {
            if (!InTrackingStation || MapViewFiltering.Instance == null) return;
            GameEvents.OnMapViewFiltersModified.Fire(CurrentTypeFilter());
        }

        public static MapViewFiltering.VesselTypeFilter CurrentTypeFilter()
        {
            if (_typeFilter == null) return MapViewFiltering.VesselTypeFilter.All;
            return (MapViewFiltering.VesselTypeFilter)_typeFilter.GetValue(_typeFilter.IsStatic ? null : MapViewFiltering.Instance);
        }

        /// <summary>The vessels the stock list could show right now: known to me and passing the stock type filter (scope ignored).</summary>
        public static List<Vessel> StockVisible()
        {
            var r = new List<Vessel>();
            var st = SpaceTracking.Instance;
            var tracked = st != null && _tracked != null ? _tracked.GetValue(st) as List<Vessel> : null;
            if (tracked == null) return r;
            _bypass = true;
            try { foreach (var v in tracked) if (v != null && MapViewFiltering.CheckAgainstFilter(v)) r.Add(v); }
            finally { _bypass = false; }
            return r;
        }

        public static int Count(List<Vessel> stock, TrackingScope s)
        {
            int n = 0; foreach (var v in stock) if (Pass(v, s)) n++; return n;
        }

        // ---------------------------------------------------------------- ui.cfg
        public static void Load(ConfigNode n) { if (n != null && n.HasValue("trackScope")) Scope = TrackingScope.Parse(n.GetValue("trackScope")); }
        public static void Save(ConfigNode n) { n.AddValue("trackScope", Scope.ToString()); }
    }
}
