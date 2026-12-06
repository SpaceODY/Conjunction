using System;
using System.Collections.Generic;
using Conjunction.Shared;
using HarmonyLib;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// limits.md, client side. The server decides every limit where a new vessel first reaches it; this only makes the common
    /// case pleasant: a launch that the server would refuse is stopped before it spawns (FlightDriver.StartWithNewLaunch is
    /// the one call both the VAB / SPH and the KSC launch-site dialog make, confirmed in the 1.12.5 IL), with the server's own
    /// wording. Also sends the anti-exploit reference (my part names and tech costs) once per entering.
    /// </summary>
    public static class SpawnLimits
    {
        public static ClientSession Session;
        /// <summary>Launches refused here before spawning (tests read it).</summary>
        public static int RefusedLaunches;
        public static string LastRefusal = "";
        /// <summary>Tests only (harness): skip the check here, so the server's own refusal path can be exercised.</summary>
        public static bool SkipCheck;
        private static bool _installed, _wasIn, _refSent;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var h = new Harmony("conjunction.limits");
            var m = AccessTools.Method(typeof(FlightDriver), nameof(FlightDriver.StartWithNewLaunch), new[] { typeof(string), typeof(string), typeof(string), typeof(VesselCrewManifest) });
            if (m == null) { Debug.LogError("[Conjunction] Launch limits: FlightDriver.StartWithNewLaunch not found"); return; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(SpawnLimits), nameof(LaunchPrefix)));
        }

        private static bool LaunchPrefix(string fullFilePath)
        {
            try
            {
                var s = Session;
                if (s == null || !s.InUniverse || s.Limits == null || SkipCheck) return true;
                var craft = ConfigNode.Load(fullFilePath);
                if (craft == null) return true;
                int parts = craft.GetNodes("PART").Length;
                string name = craft.GetValue("ship") ?? "This vessel";
                var u = s.MyUsage;
                // the oldest launch in the window may have left it since the server's numbers came
                double age = (s.Clock.ServerNowUs() - s.UsageReceivedUs) / 1e6;
                if (u.LaunchesInWindow > 0 && age >= u.WaitSeconds) { u.LaunchesInWindow--; u.WaitSeconds = 1; }
                else u.WaitSeconds = Math.Max(1, (int)Math.Ceiling(u.WaitSeconds - age));
                string why = LimitRules.CheckNew(s.Limits, parts, false, false, true, u, Localize(name));
                if (why == null) return true;
                RefusedLaunches++; LastRefusal = why;
                Debug.Log("[Conjunction] Launch refused before spawning: " + why);
                ScreenMessages.PostScreenMessage(why, 8f, ScreenMessageStyle.UPPER_CENTER);
                PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), "conjLimit", "Launch refused", why, "OK", false, HighLogic.UISkin);
                return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Launch limit check failed (launch allowed; the server still checks): " + e.Message); return true; }
        }

        /// <summary>Harness probe (conjui call LimitsProbe ...): "state", "skip on|off".</summary>
        public static string Probe(string what)
        {
            var s = Session;
            if (what == "skip on" || what == "skip off") { SkipCheck = what == "skip on"; return "skip=" + SkipCheck; }
            var u = s != null ? s.MyUsage : default(LimitRules.Usage);
            return "limits=[" + (s?.Limits?.ToString() ?? "none") + "] vessels=" + u.Vessels + " parts=" + u.Parts + " total=" + u.TotalParts + " launches=" + u.LaunchesInWindow +
                " wait=" + u.WaitSeconds + " refusedHere=" + RefusedLaunches + " refusedByServer=" + (s?.RefusedVessels ?? 0) + " last=" + LastRefusal;
        }

        private static string Localize(string name)
        {
            try { return KSP.Localization.Localizer.Format(name); } catch (Exception) { return name; }
        }

        /// <summary>Each frame: on entering the universe, send the reference data once (the server keeps the first match).</summary>
        public static void Update()
        {
            var s = Session;
            if (s == null) return;
            bool inU = s.InUniverse;
            if (inU && !_wasIn) _refSent = false;
            _wasIn = inU;
            if (!inU || _refSent || !s.MyProgress.Received) return;
            _refSent = true;
            try
            {
                var rd = new ReferenceData();
                var all = PartLoader.LoadedPartsList;
                if (all != null) for (int i = 0; i < all.Count; i++) if (all[i] != null) rd.Parts.Add(all[i].name);
                foreach (var tree in GameDatabase.Instance.GetConfigNodes("TechTree"))
                    foreach (var n in tree.GetNodes("RDNode"))
                    {
                        string id = n.GetValue("id"); int cost;
                        if (!string.IsNullOrEmpty(id) && int.TryParse(n.GetValue("cost"), out cost) && !rd.Techs.ContainsKey(id)) rd.Techs[id] = cost;
                    }
                var data = Ionic.Zlib.DeflateStream.CompressString(rd.ToJson());
                if (s.SendReference(data)) Debug.Log("[Conjunction] Reference sent: " + rd.Parts.Count + " parts, " + rd.Techs.Count + " tech nodes (" + data.Length + " bytes)");
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not send the reference data: " + e.Message); }
        }
    }
}
