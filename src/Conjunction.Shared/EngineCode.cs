using System;

namespace Conjunction.Shared
{
    /// <summary>
    /// The output byte of one engine part in VesselState.Engines (0 = off). A part with two engine modes (MultiModeEngine,
    /// e.g. the RAPIER) carries its running mode in the lowest bit: odd = primary, even = secondary, so other players' copies
    /// light only that mode's plume (before 2026-12-06 both modes' plumes showed). Same 5-byte entries, no protocol bump; an
    /// older reader sees at most 1/255 of throttle difference.
    /// </summary>
    public static class EngineCode
    {
        public const int Single = 0, Primary = 1, Secondary = 2;
        /// <summary>Codes 1 and 2 (the lowest output) mean "ignited, throttle at zero": shown as ignited with no output.</summary>
        public const float IdleMax = 2.5f / 255f;

        public static byte Encode(float level, int mode)
        {
            int q = Math.Max(1, Math.Min(255, (int)Math.Round(level * 255f)));
            if (mode == Primary) q |= 1;
            else if (mode == Secondary) { q &= ~1; if (q == 0) q = 2; }
            return (byte)q;
        }

        /// <summary>Output 0..1; for a two-mode part also whether the secondary mode runs.</summary>
        public static float Decode(byte b, bool twoModes, out bool secondary)
        {
            secondary = twoModes && b != 0 && (b & 1) == 0;
            return b / 255f;
        }
    }
}
