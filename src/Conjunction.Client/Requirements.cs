using System;
using UnityEngine;
using Conjunction.Shared;

namespace Conjunction
{
    /// <summary>
    /// Harmony (000_Harmony) and ModuleManager are hard requirements (design.md §3a). Without either, Conjunction
    /// loads, says what is missing, and will not connect.
    /// </summary>
    public static class Requirements
    {
        public static bool HasHarmony { get; private set; }
        public static bool HasModuleManager { get; private set; }
        public static bool StockKsp { get; private set; } = true;
        public static bool Ok => HasHarmony && HasModuleManager && StockKsp;
        public static string Missing { get; private set; } = "";

        public static void Check()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                if (n == "0Harmony") HasHarmony = true;
                else if (n == "ModuleManager") HasModuleManager = true;
            }
            // Stock KSP 1.12.5 on Unity 2019.4 only: rebuilt games (KSP Retooled: Unity 6, "1.13") change the physics and
            // assemblies the whole mod is built against (2026-12-06).
            StockKsp = Versioning.version_major == 1 && Versioning.version_minor == 12 && Versioning.Revision == 5
                       && Application.unityVersion.StartsWith("2019.4.", StringComparison.Ordinal);
            if (!StockKsp) Debug.LogError("[Conjunction] " + Protocol.StockKspOnly + " (found KSP " + Versioning.GetVersionString() + ", Unity " + Application.unityVersion + ")");
            Missing = (StockKsp ? "" : "stock KSP 1.12.5 ") + (HasHarmony ? "" : "Harmony (000_Harmony) ") + (HasModuleManager ? "" : "ModuleManager");
            Missing = Missing.Trim();
            if (Ok) Debug.Log("[Conjunction] Requirements found: Harmony, ModuleManager");
            else Debug.LogError("[Conjunction] Missing required mod(s): " + Missing + ". Conjunction will not connect until they are installed in GameData.");
        }
    }
}
