using System;
using System.Collections.Generic;

namespace Conjunction.Shared
{
    /// <summary>
    /// Lines up a received part's saved MODULE list with the modules this install's part has. Players may run different
    /// visual mods (Waterfall adds ModuleWaterfallFX to engines through ModuleManager), so a vessel from another player can
    /// carry modules this install lacks, or lack modules it has. Stock KSP matches saved modules to the part's modules partly
    /// by position, so one extra or missing module can shift engine or tank data into the wrong module.
    /// </summary>
    public static class ModuleAlign
    {
        /// <summary>
        /// For each of this install's modules (in order), the index of the saved module that belongs to it, or -1 when the
        /// vessel has none (the part's own default config is used). Saved modules matched by name in order of occurrence;
        /// saved modules no install module claims are dropped.
        /// </summary>
        public static int[] Plan(IList<string> local, IList<string> saved, Func<string, string, bool> related = null)
        {
            var map = new int[local.Count];
            var used = new bool[saved.Count];
            for (int i = 0; i < local.Count; i++)
            {
                map[i] = -1;
                for (int j = 0; j < saved.Count; j++)
                    if (!used[j] && string.Equals(saved[j], local[i], StringComparison.Ordinal)) { map[i] = j; used[j] = true; break; }
            }
            // Second pass: a mod that swaps a module for a related type (Stock Waterfall Effects turns ModuleEngines into
            // ModuleEnginesFX) keeps the engine's saved state: the saved module goes to the related local one, in order.
            if (related != null)
                for (int i = 0; i < local.Count; i++)
                {
                    if (map[i] >= 0) continue;
                    for (int j = 0; j < saved.Count; j++)
                        if (!used[j] && related(saved[j], local[i])) { map[i] = j; used[j] = true; break; }
                }
            return map;
        }

        /// <summary>True when the saved list already is this install's list, in order: nothing to change.</summary>
        public static bool Same(IList<string> local, IList<string> saved)
        {
            if (local.Count != saved.Count) return false;
            for (int i = 0; i < local.Count; i++) if (!string.Equals(local[i], saved[i], StringComparison.Ordinal)) return false;
            return true;
        }
    }
}
