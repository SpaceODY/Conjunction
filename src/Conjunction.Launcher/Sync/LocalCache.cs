using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// The launcher's cache on this PC (%LOCALAPPDATA%\Conjunction\cache), shared by every server and KSP folder, so switching
    /// between servers never downloads a mod twice and KSP starts fast on a mod set it has loaded before:
    ///   downloads/&lt;sha256&gt;.zip  mod archives, named by their published checksum (checked again on every use)
    ///   mmcache/&lt;loadout&gt;/       ModuleManager's cache files for one exact GameData file set
    /// Both are trimmed least-recently-used first. Clear() empties it; nothing in a KSP folder depends on it.
    /// </summary>
    public sealed class LocalCache
    {
        public static readonly string[] MmFiles = { "ModuleManager.ConfigCache", "ModuleManager.ConfigSHA", "ModuleManager.Physics", "ModuleManager.TechTree" };
        public long MaxDownloadBytes = 4L << 30, MaxMmBytes = 1L << 30;
        public int MaxLoadouts = 24;

        public readonly string Root;
        /// <summary>The cache in the Windows user folder (the default).</summary>
        public static string UserRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Conjunction", "cache");
        /// <summary>Set by the launcher when the player keeps Conjunction's data inside the KSP folder; null = UserRoot.</summary>
        public static string DefaultRoot;
        public LocalCache(string root = null)
        {
            Root = root ?? DefaultRoot ?? UserRoot;
        }
        public string Downloads => Path.Combine(Root, "downloads");
        public string MmCache => Path.Combine(Root, "mmcache");

        /// <summary>Cache file for a module: named by SHA-256 (or SHA-1), never by anything a server sent.</summary>
        public string DownloadPath(CkanModule m)
        {
            string h = (!string.IsNullOrEmpty(m.Sha256) ? m.Sha256 : m.Sha1 ?? "").ToUpperInvariant();
            if (h.Length == 0 || h.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException(m + ": no usable checksum.");
            Directory.CreateDirectory(Downloads);
            return Path.Combine(Downloads, h + ".zip");
        }

        public static void Touch(string path) { try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception) { } }

        // ---- ModuleManager cache per loadout ----

        /// <summary>
        /// A fingerprint of everything in GameData that ModuleManager reads: every file's path and size, except MM's own cache
        /// files, logs and PluginData. Identical mod sets give the same key. A wrong match is harmless: MM checks its own
        /// SHA of every config and rebuilds when it differs.
        /// </summary>
        public static string LoadoutKey(string kspDir)
        {
            string gd = Path.Combine(kspDir, "GameData");
            if (!Directory.Exists(gd)) return null;
            var lines = new List<string>();
            int cut = gd.Length + 1;
            foreach (var f in Directory.EnumerateFiles(gd, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(cut).Replace('\\', '/');
                if (MmFiles.Contains(rel, StringComparer.OrdinalIgnoreCase)) continue;
                if (rel.IndexOf("/PluginData/", StringComparison.OrdinalIgnoreCase) >= 0 || rel.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                lines.Add(rel.ToLowerInvariant() + "|" + new FileInfo(f).Length);
            }
            lines.Sort(StringComparer.Ordinal);
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Replace("-", "").Substring(0, 32);
        }

        /// <summary>Keeps a copy of the current ModuleManager cache under the current loadout (before GameData changes).</summary>
        public bool SaveMm(string kspDir)
        {
            string gd = Path.Combine(kspDir, "GameData");
            if (!File.Exists(Path.Combine(gd, "ModuleManager.ConfigCache")) || !File.Exists(Path.Combine(gd, "ModuleManager.ConfigSHA"))) return false;
            string key = LoadoutKey(kspDir); if (key == null) return false;
            string dir = Path.Combine(MmCache, key), tmp = dir + ".tmp";
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                foreach (var n in MmFiles) { string src = Path.Combine(gd, n); if (File.Exists(src)) File.Copy(src, Path.Combine(tmp, n)); }
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.Move(tmp, dir);
                Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow);
                Trim();
                return true;
            }
            catch (Exception) { try { Directory.Delete(tmp, true); } catch (Exception) { } return false; }
        }

        /// <summary>Puts back the ModuleManager cache saved for the loadout now in GameData, if there is one.</summary>
        public bool RestoreMm(string kspDir)
        {
            string key = LoadoutKey(kspDir); if (key == null) return false;
            string dir = Path.Combine(MmCache, key);
            if (!File.Exists(Path.Combine(dir, "ModuleManager.ConfigCache"))) return false;
            string gd = Path.Combine(kspDir, "GameData");
            foreach (var n in MmFiles)
            {
                string src = Path.Combine(dir, n), dst = Path.Combine(gd, n);
                if (File.Exists(src)) File.Copy(src, dst, true);
                else if (File.Exists(dst)) File.Delete(dst); // a stale file from another loadout would only confuse MM
            }
            Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow);
            return true;
        }

        // ---- size, trim, clear ----

        public long Size() { return DirSize(Root); }

        public void Trim()
        {
            TrimFiles(Downloads, MaxDownloadBytes);
            if (!Directory.Exists(MmCache)) return;
            var sets = new DirectoryInfo(MmCache).GetDirectories().Where(d => !d.Name.EndsWith(".tmp")).OrderByDescending(d => d.LastWriteTimeUtc).ToList();
            long total = 0; int n = 0;
            foreach (var d in sets)
            {
                total += DirSize(d.FullName); n++;
                if (n > MaxLoadouts || total > MaxMmBytes) try { d.Delete(true); } catch (Exception) { }
            }
        }

        public void Clear() { try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch (Exception) { } }

        private static void TrimFiles(string dir, long max)
        {
            if (!Directory.Exists(dir)) return;
            long total = 0;
            foreach (var f in new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc))
            {
                total += f.Length;
                if (total > max || f.Name.EndsWith(".part")) try { f.Delete(); } catch (Exception) { }
            }
        }
        private static long DirSize(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            long s = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) try { s += new FileInfo(f).Length; } catch (Exception) { }
            return s;
        }
    }
}
