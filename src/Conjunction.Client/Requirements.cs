using System;
using UnityEngine;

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
        public static bool Ok => HasHarmony && HasModuleManager;
        public static string Missing { get; private set; } = "";

        public static void Check()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.GetName().Name;
                if (n == "0Harmony") HasHarmony = true;
                else if (n == "ModuleManager") HasModuleManager = true;
            }
            Missing = (HasHarmony ? "" : "Harmony (000_Harmony) ") + (HasModuleManager ? "" : "ModuleManager");
            Missing = Missing.Trim();
            if (Ok) Debug.Log("[Conjunction] Requirements found: Harmony, ModuleManager");
            else Debug.LogError("[Conjunction] Missing required mod(s): " + Missing + ". Conjunction will not connect until they are installed in GameData.");
        }
    }
}
