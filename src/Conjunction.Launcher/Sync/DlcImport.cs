using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Conjunction.Shared;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// Copies Squad's paid expansions (Making History, Breaking Ground) from the player's own KSP into the Conjunction KSP.
    /// Expansions are never downloaded, uploaded or shared: the only source is a KSP folder the player picked on this PC,
    /// it is only read, and only the official GameData/SquadExpansion/&lt;expansion&gt; folders are copied. An expansion that is
    /// already in the Conjunction KSP is left as it is. The launcher never removes an expansion.
    /// </summary>
    public static class DlcImport
    {
        public const long MaxBytes = 3L << 30;
        public const int MaxFiles = 20000;

        public sealed class Result
        {
            public readonly List<string> Copied = new List<string>(), Present = new List<string>(), Errors = new List<string>();
            public bool Ok => Errors.Count == 0;
        }

        /// <summary>What the folder at kspDir holds: expansions found there (by CKAN id), and why it cannot be used, if it cannot.</summary>
        public static string CheckSource(string source, string target, out List<ModCompat.Dlc> found)
        {
            found = new List<ModCompat.Dlc>();
            if (string.IsNullOrEmpty(source) || !File.Exists(Path.Combine(source, "KSP_x64.exe")) && !File.Exists(Path.Combine(source, "KSP.exe")))
                return "That folder is not a KSP install (no KSP_x64.exe).";
            if (Same(source, target)) return "That is the Conjunction KSP itself. Choose the KSP you play normally (Steam, GOG or the KSP Store).";
            string v = InstalledMods.ReadKspVersion(source);
            if (!v.StartsWith("1.12.")) return "That KSP is version " + (v.Length > 0 ? v : "unknown") + ". Update it to 1.12 first, so its expansions match.";
            foreach (var d in ModCompat.Dlcs) if (Valid(Path.Combine(source, "GameData", "SquadExpansion", d.Folder), d)) found.Add(d);
            if (found.Count == 0) return "That KSP has no expansions installed.";
            return null;
        }

        /// <summary>An official expansion folder: its readme, legal notice and .kspexpansion file, and no links out of it.</summary>
        public static bool Valid(string dir, ModCompat.Dlc d)
        {
            try
            {
                if (!Directory.Exists(dir) || IsLink(dir)) return false;
                return File.Exists(Path.Combine(dir, "readme.txt")) && File.Exists(Path.Combine(dir, "LegalNotice.txt"))
                    && Directory.GetFiles(dir, "*.kspexpansion").Length > 0;
            }
            catch (Exception) { return false; }
        }

        public static Result Import(string source, string target, Action<string> log = null)
        {
            var r = new Result();
            string why = CheckSource(source, target, out var found);
            if (why != null) { r.Errors.Add(why); return r; }
            string expDir = Path.Combine(target, "GameData", "SquadExpansion");
            foreach (var d in found)
            {
                string src = Path.Combine(source, "GameData", "SquadExpansion", d.Folder), dst = Path.Combine(expDir, d.Folder);
                if (Directory.Exists(dst)) { r.Present.Add(d.Name); continue; }
                string tmp = dst + ".importing";
                try
                {
                    var files = new List<string>(); long bytes = 0;
                    Walk(src, src, files, ref bytes);
                    Directory.CreateDirectory(expDir);
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    Directory.CreateDirectory(tmp);
                    log?.Invoke("Copying " + d.Name + " (" + (bytes >> 20) + " MB) …");
                    foreach (var rel in files)
                    {
                        string to = Path.Combine(tmp, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        File.Copy(Path.Combine(src, rel), to, false);
                    }
                    Directory.Move(tmp, dst);
                    r.Copied.Add(d.Name);
                    log?.Invoke("Imported " + d.Name + ".");
                }
                catch (Exception e)
                {
                    try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception) { }
                    r.Errors.Add(d.Name + " could not be copied: " + e.Message);
                }
            }
            return r;
        }

        /// <summary>Lists files under dir (relative), refusing links and anything past the caps.</summary>
        private static void Walk(string root, string dir, List<string> files, ref long bytes)
        {
            foreach (var sub in Directory.GetDirectories(dir))
            {
                if (IsLink(sub)) throw new InvalidDataException("it contains a link (" + Path.GetFileName(sub) + ").");
                Walk(root, sub, files, ref bytes);
            }
            foreach (var f in Directory.GetFiles(dir))
            {
                var fi = new FileInfo(f);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("it contains a link (" + fi.Name + ").");
                bytes += fi.Length;
                files.Add(f.Substring(root.Length).TrimStart('\\', '/'));
                if (bytes > MaxBytes || files.Count > MaxFiles) throw new InvalidDataException("it is far larger than an expansion should be.");
            }
        }

        private static bool IsLink(string dir) { return (new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0; }

        private static bool Same(string a, string b)
        {
            if (string.IsNullOrEmpty(b)) return false;
            string n(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
            return string.Equals(n(a), n(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
