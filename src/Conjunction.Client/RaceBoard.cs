using System;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M7 step 2: stock progress milestones (ProgressTracking, all game modes) completed here are reported to the server, which
    /// keeps the first nation per milestone. GameEvents.OnProgressComplete gives the node; its path is found by walking the tree.
    /// </summary>
    public static class RaceBoard
    {
        public static ClientSession Session;
        private static bool _installed;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            // GameEvents throws on a static handler (EvtDelegate reads the delegate's Target): register through an instance.
            var l = new Listener();
            GameEvents.OnProgressComplete.Add(l.OnComplete);
            GameEvents.OnProgressReached.Add(l.OnReached);
        }

        private sealed class Listener { public void OnComplete(ProgressNode node) { Report(node, 0); } public void OnReached(ProgressNode node) { Report(node, 1); } }

        // kind 0 completed, 1 reached. Every path goes to the server: the nation's progress (M7 step 3) keeps all of them,
        // the board takes completed non-Records ones.
        private static void Report(ProgressNode node, byte kind)
        {
            try
            {
                if (Session == null || !Session.InUniverse || node == null || ProgressTracking.Instance == null) return;
                string path = PathOf(ProgressTracking.Instance.achievementTree, node, 0);
                if (path == null) return;
                Debug.Log("[Conjunction] Milestone " + (kind == 0 ? "completed: " : "reached: ") + path);
                Session.SendAchieved(path, Planetarium.GetUniversalTime(), kind);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Milestone report failed: " + e.Message); }
        }

        private static string PathOf(ProgressTree tree, ProgressNode target, int depth)
        {
            if (tree == null || depth > 6) return null;
            for (int i = 0; i < tree.Count; i++)
            {
                var n = tree[i];
                if (n == null) continue;
                if (n == target) return n.Id;
                var sub = PathOf(n.Subtree, target, depth + 1);
                if (sub != null) return n.Id + "/" + sub;
            }
            return null;
        }

        /// <summary>The board as window lines, newest first (at most max).</summary>
        public static void Draw(int max)
        {
            if (Session == null || Session.Board.Count == 0) return;
            GUILayout.Label("Space race - firsts (" + Session.Board.Count + ")");
            for (int i = Session.Board.Count - 1, shown = 0; i >= 0 && shown < max; i--, shown++)
            {
                var f = Session.Board[i];
                GUILayout.Label("  " + RaceFirst.Title(f.Path) + ": " + (f.Nation.Length > 0 ? NationView.Tag(f.Nation) : "-") + " (" + f.Player + ")");
            }
        }
    }
}
