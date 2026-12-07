using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// "Report an issue" (Log tab): writes a scrubbed diagnostics zip to reports/ in the user data folder (ClientPaths), opens that folder,
    /// and opens GitHub's bug form prefilled. Nothing is uploaded by Conjunction: the player attaches the zip themselves.
    /// </summary>
    public partial class ConjunctionAddon
    {
        private string _issueWhat = "";

        private void DrawReportIssue()
        {
            UiStyle.Section("Report an issue");
            UiStyle.Hint("Saves a diagnostics file (Conjunction's lines from KSP.log, this session's events, the detailed trace if on, versions, mod list, OS) with names, addresses, paths and passwords removed, then opens GitHub's bug form. You attach the file there.");
            GUILayout.Label("What went wrong (optional, one line):", UiStyle.Small);
            _issueWhat = GUILayout.TextField(_issueWhat, 200);
            if (GUILayout.Button("Report an issue …", GUILayout.Height(28)))
                Confirm("Report an issue", "Conjunction will save a diagnostics file and open GitHub's bug form in your browser. Nothing is sent by itself: you attach the file and press Submit.\n\nNames, addresses, paths and passwords are removed from the file.", "Continue", ReportIssue);
        }

        /// <summary>From the Esc menu (EscReport): same report, description from its dialog.</summary>
        private void ReportFromMenu(string what) { _issueWhat = what ?? ""; ReportIssue(); }

        private void ReportIssue()
        {
            try
            {
                string dir = ClientPaths.File("reports");
                Directory.CreateDirectory(dir);
                string zipName = "conjunction-report-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".zip";
                string mods = ModList();
                var secrets = Secrets();

                using (var zip = new Ionic.Zip.ZipFile())
                {
                    zip.AddEntry("summary.txt", IssueReport.Scrub(Summary(mods), secrets), Encoding.UTF8);
                    zip.AddEntry("ksp-log-conjunction.txt", IssueReport.Scrub(KspLogLines(), secrets), Encoding.UTF8);
                    zip.AddEntry("session-events.txt", IssueReport.Scrub(string.Join("\n", _session.Feed.ToArray()), secrets), Encoding.UTF8);
                    Trace.Flush();
                    zip.AddEntry("trace.txt", IssueReport.Scrub(Trace.Dump(), secrets), Encoding.UTF8);
                    zip.Save(Path.Combine(dir, zipName));
                }
                Debug.Log("[Conjunction] Issue report saved: reports/" + zipName);

                string what = _issueWhat.Trim().Length > 0 ? IssueReport.Scrub(_issueWhat.Trim(), secrets) : "";
                string title = what.Length > 0 ? (what.Length > 80 ? what.Substring(0, 80) : what) : "";
                Application.OpenURL(new Uri(dir).AbsoluteUri);
                Application.OpenURL(IssueReport.NewIssueUrl(title, "Client (in KSP)", Protocol.ModVersion, what, IssueReport.Scrub(mods, secrets), zipName));
                Say.Show("Report saved as " + zipName + ". Attach it on the GitHub page.", 8f);
            }
            catch (Exception e)
            {
                Debug.LogError("[Conjunction] Issue report failed: " + e);
                Popup("Report an issue", "Could not write the report: " + UiSafe(e.Message));
            }
        }

        // Exact strings that identify the player, other players, their server and secrets.
        private List<KeyValuePair<string, string>> Secrets()
        {
            var l = new List<KeyValuePair<string, string>>();
            void Add(string s, string with) { if (!string.IsNullOrEmpty(s) && s.Trim().Length >= 2) l.Add(new KeyValuePair<string, string>(s.Trim(), with)); }
            Add(_name, "<me>"); Add(_session.MyName, "<me>");
            Add(LegacySecretText, "<removed>"); Add(_password, "<removed>");
            if (_host.Trim() != "127.0.0.1" && _host.Trim() != "localhost") Add(_host, "<server>");
            int n = 0;
            var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _session.Players.Values) others.Add(p.Name);
            foreach (var k in _session.PlayerNations.Keys) others.Add(k);
            foreach (var m in _session.VesselMeta.Values) if (!string.IsNullOrEmpty(m.Owner)) others.Add(m.Owner);
            foreach (var o in others) if (!string.Equals(o, _name.Trim(), StringComparison.OrdinalIgnoreCase)) Add(o, "<player" + (++n) + ">");
            try { Add(Environment.UserName, "<user>"); Add(Environment.MachineName, "<pc>"); } catch (Exception) { }
            return l;
        }

        private string Summary(string mods)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Conjunction " + Protocol.ModVersion + " (protocol " + Protocol.Version + ")");
            sb.AppendLine("KSP " + Versioning.GetVersionString() + "  DLC: " + (Expansions.ExpansionsLoader.IsExpansionInstalled("MakingHistory") ? "MakingHistory " : "") + (Expansions.ExpansionsLoader.IsExpansionInstalled("Serenity") ? "Serenity" : ""));
            sb.AppendLine("OS: " + SystemInfo.operatingSystem + "   CPU: " + SystemInfo.processorType + " x" + SystemInfo.processorCount + "   RAM: " + SystemInfo.systemMemorySize + " MB");
            sb.AppendLine("GPU: " + SystemInfo.graphicsDeviceName + " (" + SystemInfo.graphicsDeviceVersion + ")");
            sb.AppendLine("Scene: " + HighLogic.LoadedScene + "   Session: " + _session.State + "   " + _session.StatusText);
            sb.AppendLine("Players online: " + _session.Players.Count + "   In universe: " + _universe.Active + (_universe.Warning.Length > 0 ? "   Warning: " + _universe.Warning : ""));
            if (_session.State == SessionState.Connected) sb.AppendLine("Clock: synced " + _session.Clock.Synced + ", rtt " + (_session.Clock.BestRttUs / 1000.0).ToString("F1") + " ms");
            sb.AppendLine("Harmony " + Requirements.HasHarmony + ", ModuleManager " + Requirements.HasModuleManager);
            sb.AppendLine();
            sb.AppendLine("Mods (loaded assemblies outside Squad):");
            sb.AppendLine(mods);
            if (_universe.Bubble.OverlayLines.Count > 0) { sb.AppendLine(); sb.AppendLine("Bubble:"); foreach (var line in _universe.Bubble.OverlayLines) sb.AppendLine(line); }
            return sb.ToString();
        }

        private static string ModList()
        {
            var seen = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                if (a == null || a.assembly == null) continue;
                string url = a.url ?? "";
                if (url.StartsWith("Squad", StringComparison.OrdinalIgnoreCase)) continue;
                var v = a.assembly.GetName().Version;
                seen[a.name + " " + v] = url;
            }
            var sb = new StringBuilder();
            foreach (var kv in seen) sb.AppendLine(kv.Key + "  (GameData/" + kv.Value + ")");
            return sb.Length > 0 ? sb.ToString().TrimEnd() : "none";
        }

        // KSP keeps KSP.log open: read it shared. Conjunction, Harmony and ModuleManager lines, exceptions with their stack.
        private static string KspLogLines()
        {
            string path = Path.Combine(KSPUtil.ApplicationRootPath, "KSP.log");
            if (!File.Exists(path)) return "(KSP.log not found)";
            var lines = new List<string>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs))
            {
                string line;
                while ((line = r.ReadLine()) != null) lines.Add(line);
            }
            return IssueReport.Pick(lines, new[] { "[Conjunction]", "HarmonyLib", "[ModuleManager]" }, 4000);
        }
    }
}
