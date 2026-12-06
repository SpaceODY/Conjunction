using System.Collections.Generic;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Conjunction's on-screen messages (stock ScreenMessages, upper centre). No "Conjunction:" prefix; the same text is not
    /// posted again while the first copy is still on screen, so a repeating event shows one message.
    /// </summary>
    public static class Say
    {
        private static readonly Dictionary<string, float> _until = new Dictionary<string, float>();

        public static void Show(string text, float seconds, ScreenMessageStyle style = ScreenMessageStyle.UPPER_CENTER)
        {
            if (string.IsNullOrEmpty(text)) return;
            float now = Time.realtimeSinceStartup, until;
            if (_until.TryGetValue(text, out until) && now < until) return;
            if (_until.Count > 64) _until.Clear();
            _until[text] = now + seconds;
            ScreenMessages.PostScreenMessage(text, seconds, style);
        }
    }
}
