using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// The data folder's format (docs/compatibility.md). data-version.json records which format the folder is in and which builds
    /// wrote it. At every start (ServerHost) the folder is brought up to this build's format: a copy goes to upgrade-backups/
    /// first, then each migration step runs in order, and the stamp is written last. A folder in a NEWER format than this
    /// build reads is refused: an older build must never rewrite it (it would drop what it does not know).
    /// Rules for later releases: a new field with a safe default needs no new format (unknown JSON fields and unknown trailing
    /// bytes of vessel files are kept by every build from 0.12.0). A rename, a changed meaning, a moved file or a new required
    /// file is a new format: raise Current and add a Step from the old number.
    /// </summary>
    public static class DataVersion
    {
        /// <summary>1 = every release up to and including 0.12.x (they wrote no stamp).</summary>
        public const int Current = 1;
        public const string FileName = "data-version.json";
        public const string MarkerFile = "migration-in-progress.txt";

        public delegate void Step(string dataDir, Action<string> log);

        /// <summary>Format N -> N+1, keyed by N. Each step must work from the folder exactly as its snapshot left it.</summary>
        public static readonly SortedDictionary<int, (string What, Step Run)> Steps = new SortedDictionary<int, (string, Step)>();

        public sealed class Stamp
        {
            public int Format = 1;
            public string WrittenBy = "", FirstWrittenBy = "";
            public List<string> History = new List<string>();
        }

        public sealed class NewerDataException : Exception
        {
            public NewerDataException(string m) : base(m) { }
        }

        /// <summary>Folders and files that belong to the program run, not to the world: never copied into or restored from a snapshot.
        /// diagnostics/ (opt-in player diagnostics) is kept out on purpose: a deleted upload must not live on in an upgrade copy.</summary>
        private static readonly HashSet<string> NotData = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "backups", "upgrade-backups", "cache", "diagnostics", Updater.PendingFile, MarkerFile, "commands.txt", "command-output.txt" };
        public static bool IsData(string name) => !NotData.Contains(name) && !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

        public static Stamp Read(string dir)
        {
            string p = Path.Combine(dir, FileName);
            if (!File.Exists(p)) return null;
            var o = MiniJson.Parse(File.ReadAllText(p));
            var s = new Stamp();
            if (!int.TryParse(MiniJson.Str(o, "format") ?? "", out s.Format) || s.Format < 1) throw new InvalidDataException(FileName + " has no format number");
            s.WrittenBy = MiniJson.Str(o, "writtenBy") ?? ""; s.FirstWrittenBy = MiniJson.Str(o, "firstWrittenBy") ?? "";
            var h = MiniJson.Arr(o, "history"); if (h != null) foreach (var x in h) if (x is string t) s.History.Add(t);
            return s;
        }

        public static void Write(string dir, Stamp s)
        {
            while (s.History.Count > 50) s.History.RemoveAt(0);
            string p = Path.Combine(dir, FileName), tmp = p + ".tmp";
            File.WriteAllText(tmp, MiniJson.Write(new Dictionary<string, object>
            {
                { "format", s.Format }, { "writtenBy", s.WrittenBy }, { "firstWrittenBy", s.FirstWrittenBy }, { "history", s.History.Cast<object>().ToList() },
                { "note", "Conjunction server data format. Do not edit. A server older than writtenBy may refuse this folder (docs/compatibility.md)." },
            }));
            File.Move(tmp, p, true);
        }

        /// <summary>
        /// Brings dataDir up to this build's format. Throws NewerDataException when the folder is newer than this build reads.
        /// A folder with no data yet just gets a stamp. Returns the upgrade copy it made, or null.
        /// </summary>
        public static string Prepare(string dataDir, Action<string> log, string version = null, int current = Current, IDictionary<int, (string What, Step Run)> steps = null)
        {
            version = version ?? Protocol.ModVersion; steps = steps ?? Steps; log = log ?? delegate { };
            Directory.CreateDirectory(dataDir);
            string marker = Path.Combine(dataDir, MarkerFile);
            if (File.Exists(marker))
            {   // a migration was cut off (crash, power): start it again from the copy it made first
                string snap = File.ReadAllText(marker).Trim();
                if (!Directory.Exists(snap)) throw new InvalidDataException("An upgrade of this data folder was interrupted and its copy (" + snap + ") is gone. Restore a folder from upgrade-backups or backups by hand.");
                Restore(dataDir, snap);
                log("An interrupted data upgrade was undone from " + snap + "; running it again.");
            }
            Stamp s = Read(dataDir);
            bool hasData = DataFolder.HasData(dataDir);
            if (s == null)
            {
                s = new Stamp { Format = 1, FirstWrittenBy = hasData ? "0.12.0 or older" : version, WrittenBy = hasData ? "0.12.0 or older" : version };
                if (!hasData) s.Format = current;
            }
            if (s.Format > current)
                throw new NewerDataException("This data folder is in data format " + s.Format + ", written by Conjunction server " + s.WrittenBy + ". This server is "
                    + version + " and reads up to format " + current + ", so it will not touch it. Run " + s.WrittenBy + " or newer"
                    + (NewestCopyAtMost(dataDir, current) is string c ? ", or to go back, stop the server and copy the files of upgrade-backups/" + Path.GetFileName(c) + " over this folder (everything after it is lost)." : "."));

            bool versionChanged = !string.Equals(s.WrittenBy, version, StringComparison.Ordinal);
            if (s.Format == current && !versionChanged && File.Exists(Path.Combine(dataDir, FileName))) return null;

            string copy = null;
            // A copy before the first start of a different build. Updater already made one when the admin page installed it.
            if (hasData && (s.Format < current || versionChanged) && !File.Exists(Path.Combine(dataDir, Updater.PendingFile)))
            {
                copy = Snapshot(dataDir, s.WrittenBy, version);
                log("Data folder copied to " + copy + " before " + (s.Format < current ? "upgrading its format" : "the first start of " + version));
            }
            if (s.Format < current)
            {
                if (copy == null) { copy = Snapshot(dataDir, s.WrittenBy, version); log("Data folder copied to " + copy + " before upgrading its format"); }
                File.WriteAllText(marker, copy);
                for (int f = s.Format; f < current; f++)
                {
                    if (!steps.TryGetValue(f, out var step)) throw new InvalidDataException("No upgrade step from data format " + f + " (a bug in this build): nothing was changed beyond " + copy);
                    log("Upgrading the data folder from format " + f + " to " + (f + 1) + ": " + step.What);
                    step.Run(dataDir, log);
                }
            }
            if (s.Format < current) s.History.Add(DateTime.UtcNow.ToString("yyyy-MM-dd") + " format " + s.Format + " -> " + current + " by " + version);
            else if (versionChanged) s.History.Add(DateTime.UtcNow.ToString("yyyy-MM-dd") + " opened by " + version + " (was " + s.WrittenBy + ")");
            if (Updater.Compare(version, s.WrittenBy) < 0 && s.Format == current && hasData)
                log("Note: this data was last written by " + s.WrittenBy + ", newer than this server (" + version + "). Same data format, so that is fine.");
            s.Format = current; s.WrittenBy = version;
            if (string.IsNullOrEmpty(s.FirstWrittenBy)) s.FirstWrittenBy = version;
            Write(dataDir, s);
            if (File.Exists(marker)) File.Delete(marker);
            return copy;
        }

        // ---------------------------------------------------------------- copies

        public static string Snapshot(string dataDir, string from, string to)
        {
            string root = Updater.UpgradeBackupDir(dataDir);
            string ts = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"), tail = "-" + Clean(from) + "-to-" + Clean(to);
            string dest = Path.Combine(root, ts + tail);
            for (int i = 2; Directory.Exists(dest); i++) dest = Path.Combine(root, ts + "_" + i + tail);
            CopyData(dataDir, dest);
            Prune(root);
            return dest;
        }

        private static string Clean(string v)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            var a = v.Select(ch => char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' ? ch : '_').ToArray();
            string r = new string(a); return r.Length == 0 ? "unknown" : r.Length > 30 ? r.Substring(0, 30) : r;
        }

        /// <summary>Keeps the newest Updater.UpgradeCopiesKept copies; never deletes the copy a running migration depends on.</summary>
        public static void Prune(string root)
        {
            if (!Directory.Exists(root)) return;
            var all = Directory.GetDirectories(root); Array.Sort(all, StringComparer.Ordinal);
            for (int i = 0; i < all.Length - Updater.UpgradeCopiesKept; i++) try { Directory.Delete(all[i], true); } catch (Exception) { }
        }

        public static void CopyData(string dataDir, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var f in Directory.GetFiles(dataDir)) if (IsData(Path.GetFileName(f))) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(dataDir)) if (IsData(Path.GetFileName(d))) DataFolder.CopyTree(d, Path.Combine(dest, Path.GetFileName(d)));
        }

        /// <summary>Makes dataDir's data exactly the copy's (program-run files, backups and copies stay).</summary>
        public static void Restore(string dataDir, string copy)
        {
            foreach (var f in Directory.GetFiles(dataDir)) if (IsData(Path.GetFileName(f))) File.Delete(f);
            foreach (var d in Directory.GetDirectories(dataDir)) if (IsData(Path.GetFileName(d))) Directory.Delete(d, true);
            CopyData(copy, dataDir);
        }

        /// <summary>Format of an upgrade copy (no stamp = format 1, written by 0.12.0 or older).</summary>
        public static int FormatOf(string dir) { try { return Read(dir)?.Format ?? 1; } catch (Exception) { return int.MaxValue; } }

        private static string NewestCopyAtMost(string dataDir, int format)
        {
            string root = Updater.UpgradeBackupDir(dataDir);
            if (!Directory.Exists(root)) return null;
            var all = Directory.GetDirectories(root); Array.Sort(all, StringComparer.Ordinal);
            return all.Reverse().FirstOrDefault(d => FormatOf(d) <= format);
        }

        /// <summary>
        /// Before going back to the previous program file (Rollback, a failed trial): if this build moved the data to a newer
        /// format, the previous build cannot read it, so the copy made before the upgrade goes back. The data as it is now is
        /// copied aside first. Returns a line for the log, or null when the data could stay.
        /// </summary>
        public static string PrepareRollback(string dataDir, string version = null)
        {
            version = version ?? Protocol.ModVersion;
            Stamp s; try { s = Read(dataDir); } catch (Exception) { s = null; }
            if (s == null) return null;
            string root = Updater.UpgradeBackupDir(dataDir);
            if (!Directory.Exists(root)) return null;
            var all = Directory.GetDirectories(root); Array.Sort(all, StringComparer.Ordinal);
            string before = all.Reverse().FirstOrDefault(d => Path.GetFileName(d).EndsWith("-to-" + Clean(version), StringComparison.OrdinalIgnoreCase));
            if (before == null || FormatOf(before) >= s.Format) return null;
            string aside = Snapshot(dataDir, version, "rollback");
            Restore(dataDir, before);
            return "The data went back to the copy made before the upgrade (" + Path.GetFileName(before) + "): the previous build cannot read format " + s.Format
                + ". The data as it was is kept in " + Path.GetFileName(aside) + ".";
        }
    }
}
