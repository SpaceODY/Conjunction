using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M7 step 1: nations on screen. Orbit lines of every vessel take its nation's colour (map view, tracking station).
    /// OrbitRendererBase.SetColor exists in the 1.12.5 assembly (tools/kspapi.ps1); stock sets the colour again when a vessel
    /// changes type or is targeted, so it is re-applied every 2 s.
    /// </summary>
    public static class NationView
    {
        public static ClientSession Session;
        private static float _next;
        private static readonly Dictionary<string, Color> _colors = new Dictionary<string, Color>();

        public static Color ColorOf(NationInfo n)
        {
            Color c;
            if (n == null) return Color.white;
            if (_colors.TryGetValue(n.Color, out c)) return c;
            if (!ColorUtility.TryParseHtmlString(n.Color, out c)) c = Color.white;
            _colors[n.Color] = c;
            return c;
        }

        /// <summary>Unity rich-text colour tag for a nation name.</summary>
        public static string Tag(string nation)
        {
            NationInfo n;
            if (Session == null || string.IsNullOrEmpty(nation) || !Session.Nations.TryGetValue(nation, out n)) return nation ?? "";
            return "<color=" + UiLayout.TextColor(n.Color) + ">" + nation + "</color>";
        }

        public static void Update()
        {
            if (Session == null || !Session.InUniverse || Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + 2f;
            if (FlightGlobals.fetch == null || (HighLogic.LoadedScene != GameScenes.FLIGHT && HighLogic.LoadedScene != GameScenes.TRACKSTATION)) return;
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || v.orbitRenderer == null) continue;
                var n = Session.NationOfVessel(v.id);
                if (n == null) continue;
                try { v.orbitRenderer.SetColor(ColorOf(n)); } catch (Exception) { }
            }
        }

        /// <summary>"owner (nation)" for the harness / tooltips.</summary>
        public static string Describe(Guid id)
        {
            VesselMetaInfo m;
            if (Session == null || !Session.VesselMeta.TryGetValue(id, out m)) return "";
            return " owner=" + (m.Owner.Length > 0 ? m.Owner.Replace(' ', '_') : "-") + " nation=" + (m.Nation.Length > 0 ? m.Nation.Replace(' ', '_') : "-");
        }
    }
}
