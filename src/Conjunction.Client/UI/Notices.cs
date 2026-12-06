using System;
using System.Collections.Generic;
using Conjunction.Shared;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Server notices in KSP's own message app (MessageSystem, the envelope on the stock toolbar) instead of only the window's Log
    /// (ui.md "Notices"). By FeedKind: Event (joins, leaves) stays in the Log; Notice / Achievement / Nation / Alert / Server become
    /// stock messages; Alert and Server also flash on screen. Lines wait while no message app exists (main menu, loading) and are
    /// dropped after 5 minutes.
    /// </summary>
    public static class Notices
    {
        /// <summary>Masks addresses and secrets (ConjunctionAddon.UiSafe).</summary>
        public static Func<string, string> Mask = s => s;
        private struct Pending { public string Line; public FeedKind Kind; public float At; }
        private static readonly Queue<Pending> _queue = new Queue<Pending>();
        public static int Posted;

        public static void Install(ClientSession s) { s.FeedAdded += OnFeed; }

        private static void OnFeed(string line, FeedKind kind)
        {
            if (kind == FeedKind.Event || kind == FeedKind.NationRefused || string.IsNullOrEmpty(line)) return; // refusals: NationChoice popup
            _queue.Enqueue(new Pending { Line = line, Kind = kind, At = Time.realtimeSinceStartup });
            while (_queue.Count > 30) _queue.Dequeue();
        }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            if (_queue.Count == 0) return;
            var ms = MessageSystem.Instance;
            if (ms == null || !MessageSystem.Ready || HighLogic.LoadedScene == GameScenes.MAINMENU || HighLogic.LoadedScene == GameScenes.LOADING) return;
            while (_queue.Count > 0)
            {
                var p = _queue.Dequeue();
                if (Time.realtimeSinceStartup - p.At > 300f) continue;
                try { Post(ms, p.Line, p.Kind); }
                catch (Exception e) { Debug.LogError("[Conjunction] Notice: " + e); }
            }
        }

        private static void Post(MessageSystem ms, string line, FeedKind kind)
        {
            string text = NameMods(Mask(line)), title; MessageSystemButton.MessageButtonColor color; MessageSystemButton.ButtonIcons icon;
            switch (kind)
            {
                case FeedKind.Achievement: title = "Space race"; color = MessageSystemButton.MessageButtonColor.YELLOW; icon = MessageSystemButton.ButtonIcons.ACHIEVE;
                    if (text.StartsWith("FIRST: ", StringComparison.Ordinal)) text = "First: " + text.Substring(7); break;
                case FeedKind.Nation: title = "Nations"; color = MessageSystemButton.MessageButtonColor.BLUE; icon = MessageSystemButton.ButtonIcons.MESSAGE; break;
                case FeedKind.Alert: title = "Server"; color = MessageSystemButton.MessageButtonColor.RED; icon = MessageSystemButton.ButtonIcons.ALERT; break;
                case FeedKind.Server: title = "Server notice"; color = MessageSystemButton.MessageButtonColor.ORANGE; icon = MessageSystemButton.ButtonIcons.ALERT;
                    if (text.StartsWith("Server: ", StringComparison.Ordinal)) text = text.Substring(8); break;
                default: title = "Conjunction"; color = MessageSystemButton.MessageButtonColor.GREEN; icon = MessageSystemButton.ButtonIcons.MESSAGE; break;
            }
            ms.AddMessage(new MessageSystem.Message(title, text, color, icon), true);
            Posted++;
            if (kind == FeedKind.Alert || kind == FeedKind.Server)
                ScreenMessages.PostScreenMessage(title + ": " + text, 8f, ScreenMessageStyle.UPPER_CENTER);
            Debug.Log("[Conjunction] Notice to the message app (" + kind + "): " + text);
        }

        private const string PartsMarker = "parts this server does not have (";
        /// <summary>
        /// A vessel refused for parts the server lacks: name the mods those parts come from on this PC (the part's GameData
        /// folder), so a player sees which of their own mods the server does not have. The server only knows part names.
        /// </summary>
        public static string NameMods(string text)
        {
            int a = text.IndexOf(PartsMarker, StringComparison.Ordinal);
            if (a < 0) return text;
            int b = text.IndexOf(')', a + PartsMarker.Length);
            if (b < 0) return text;
            var mods = new List<string>();
            foreach (var n in text.Substring(a + PartsMarker.Length, b - a - PartsMarker.Length).Split(','))
            {
                var info = PartLoader.getPartInfoByName(n.Trim().Replace('_', '.'));
                string url = info?.partUrl ?? "";
                int slash = url.IndexOf('/');
                string mod = slash > 0 ? url.Substring(0, slash) : null;
                if (mod != null && mod != "Squad" && mod != "SquadExpansion" && !mods.Contains(mod)) mods.Add(mod);
            }
            if (mods.Count == 0) return text;
            return text + ". " + (mods.Count == 1 ? "Those parts come from your mod " + mods[0] + ", which this server does not use."
                : "Those parts come from your mods " + string.Join(", ", mods.ToArray()) + ", which this server does not use.")
                + " Remove " + (mods.Count == 1 ? "it" : "them") + " from Personal mods in the launcher to fly here.";
        }
    }
}
