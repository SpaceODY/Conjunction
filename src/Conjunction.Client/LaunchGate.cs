using System;
using System.IO;
using Conjunction.Shared;
using HarmonyLib;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M9: Conjunction is entered only through the Conjunction launcher. The launcher writes a one-use ticket
    /// (LaunchTicket) and starts KSP with -conj-server host:port -conj-launch token. Without a valid ticket (stock exe,
    /// Steam, a shortcut) the main menu shows "Please start KSP from the Conjunction launcher" and Quit, nothing else.
    /// With one, Start Game reads "Enter Universe" and joins the ticket's server straight into its Space Center.
    /// No single-player path. Dev bypass: KerbalHarness loaded (dev-only mod, never shipped), so harness runs keep working.
    /// </summary>
    internal static class LaunchGate
    {
        public static bool Ok { get; private set; }
        public static bool Bypass { get; private set; }
        public static string Reason { get; private set; } = "";
        public static LaunchTicket Ticket { get; private set; }
        public static string Host = ""; public static int Port = Protocol.DefaultPort;

        private static string _argToken = "", _argServer = "";

        /// <summary>From ReadCommandLine: true if args[i] was ours (i advanced past its value).</summary>
        public static bool ReadArg(string[] args, ref int i)
        {
            if (args[i] == "-conj-launch" && i + 1 < args.Length) { _argToken = args[++i]; return true; }
            if (args[i] == "-conj-server" && i + 1 < args.Length) { _argServer = args[++i]; return true; }
            return false;
        }

        public static void Check()
        {
            string path = LaunchTicket.PathIn(KSPUtil.ApplicationRootPath);
            LaunchTicket t = null;
            try
            {
                if (File.Exists(path)) { t = LaunchTicket.Read(File.ReadAllText(path)); File.Delete(path); } // one use
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Launch ticket unreadable: " + e.Message); }

            Reason = LaunchTicket.Validate(t, _argToken, _argServer, LaunchTicket.NowUnix()) ?? "";
            Ok = Reason.Length == 0;
            if (Ok)
            {
                string host; int port;
                if (!LaunchTicket.ParseAddress(t.Server, out host, out port)) { Ok = false; Reason = "The launcher gave a bad server address."; }
                else { Ticket = t; Host = host; Port = port; }
            }
            if (!Ok && HarnessLoaded())
            {
                Bypass = true; Ok = true;
                Debug.Log("[Conjunction] Launch gate bypassed: KerbalHarness is loaded (dev build). Would have said: " + Reason);
                Reason = "";
            }
            Debug.Log("[Conjunction] Launch: " + (Ticket != null ? "from the launcher, server " + Ticket.Server : Bypass ? "dev bypass" : "refused (" + Reason + ")"));
        }

        private static bool HarnessLoaded()
        {
            foreach (var a in AssemblyLoader.loadedAssemblies)
                if (a != null && string.Equals(a.name, "KerbalHarness", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---- main menu ----
        public static bool MenuPatched { get; private set; }
        private static Action _enter;
        private static MainMenu _menu;
        private static PopupDialog _gate;

        public static void InstallMenuPatch(Harmony h, Action enterUniverse)
        {
            _enter = enterUniverse;
            try
            {
                h.Patch(AccessTools.Method(typeof(MainMenu), "startGame"), prefix: new HarmonyMethod(typeof(LaunchGate), nameof(StartGamePrefix)));
                MenuPatched = true;
                Debug.Log("[Conjunction] Main menu hooked: Start Game is Enter Universe");
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Main menu hook failed: " + e); }
        }

        // Stock: moves the menu camera to Resume / New / Load. Here: enter the server's universe, or the gate.
        private static bool StartGamePrefix()
        {
            if (!Ok) ShowGate();
            else if (_enter != null) _enter();
            return false;
        }

        /// <summary>Every frame in the main menu: relabel Start Game once per menu, keep the gate up when refused.</summary>
        public static void MenuUpdate()
        {
            if (HighLogic.LoadedScene != GameScenes.MAINMENU) { _menu = null; return; }
            if (_menu == null)
            {
                _menu = UnityEngine.Object.FindObjectOfType<MainMenu>();
                if (_menu == null) return;
                Relabel(_menu);
            }
            if (!Ok && _gate == null) ShowGate();
        }

        private static void Relabel(MainMenu menu)
        {
            try
            {
                // TextProButton3D.Text is a TextMeshPro; set it by reflection so we need no TMPro reference.
                var tmp = AccessTools.Property(typeof(TextProButton3D), "Text").GetValue(menu.startBtn, null);
                if (tmp != null) AccessTools.Property(tmp.GetType(), "text").SetValue(tmp, Ok ? "Enter Universe" : "Conjunction launcher", null);
                // Quit closes KSP; the launcher that started it comes back on its own when KSP exits (launcher.md "While you play")
                var q = Ok && menu.quitBtn != null ? AccessTools.Property(typeof(TextProButton3D), "Text").GetValue(menu.quitBtn, null) : null;
                if (q != null) AccessTools.Property(q.GetType(), "text").SetValue(q, "Return to Launcher", null);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not relabel Start Game: " + e.Message); }
        }

        public static void ShowGate()
        {
            if (_gate != null) return;
            if (_menu != null)
                try { AccessTools.Method(typeof(MainMenu), "lockEverything").Invoke(_menu, null); } catch (Exception) { }
            _gate = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionLaunchGate",
                    "Please start KSP from the Conjunction Launcher.\n\nOpen Conjunction from the Start menu, pick a server there, and it opens KSP for you (it also checks your mods).\n\n(" + Reason + ")",
                    "Conjunction", HighLogic.UISkin, 440f,
                    new DialogGUIButton("Quit KSP", Application.Quit, true)),
                false, HighLogic.UISkin, true);
            Debug.Log("[Conjunction] Launch gate shown: " + Reason);
        }
    }
}
