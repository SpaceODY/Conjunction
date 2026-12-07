using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// Personal GameData (launcher.md "Personal GameData"): a folder the player owns, in the launcher's data folder. Every
    /// top-level folder in it is one of the player's own mods ("drop:&lt;folder&gt;" in installed.json), copied into KSP's
    /// GameData before every launch, after the server's mods, so it comes along to every server. Trusted to be visual or
    /// sound only: the server checks gameplay on join and refuses craft with parts it does not have. Files are copied, never
    /// linked, never uploaded, never put in the shared download cache.
    /// </summary>
    public sealed partial class ModInstaller
    {
        public const string PersonalFolderName = "Personal GameData";

        /// <summary>GameData folders a personal folder never replaces: KSP, Conjunction, and the two required libraries.</summary>
        private static readonly string[] Never = { "Squad", "SquadExpansion", "Conjunction", "ConjunctionLauncher", "000_Harmony", "ModuleManager" };

        /// <summary>CKAN ids a dropped folder stands in for (by folder name): the paid volumetric EVE ships EVE and Scatterer.</summary>
        public static IEnumerable<string> Supplies(string folder)
        {
            yield return folder;
            if (folder.Equals("Scatterer", StringComparison.OrdinalIgnoreCase)) { yield return "Scatterer-config"; yield return "Scatterer-sunflare"; }
            if (folder.Equals("EnvironmentalVisualEnhancements", StringComparison.OrdinalIgnoreCase)) yield return "EnvironmentalVisualEnhancements-HR";
        }

        private static bool IsNever(string name) { return Never.Contains(name, StringComparer.OrdinalIgnoreCase); }

        /// <summary>
        /// Brings GameData in line with the Personal GameData folder: new and changed files are copied in, files gone from it
        /// are removed, and a folder gone from it is taken out (settings the player changed in game are kept under tweaks/).
        /// A folder a server's mod list uses wins for that session; one a personal CKAN mod or an earlier import owns is replaced.
        /// notes gets one line per folder that was skipped or replaced. Null on success, else what went wrong.
        /// </summary>
        public string MirrorPersonal(string dropDir, List<string> notes)
        {
            Manifest man;
            try { man = Manifest.Load(_ksp); } catch (Exception e) { return "The launcher's install record is unreadable: " + e.Message; }
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new List<DirectoryInfo>();
            var loose = new List<FileInfo>();
            if (!string.IsNullOrEmpty(dropDir) && Directory.Exists(dropDir))
            {
                foreach (var d in new DirectoryInfo(dropDir).GetDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) { notes.Add(d.Name + " is a link; put the real folder in Personal GameData."); continue; }
                    if (IsNever(d.Name)) { notes.Add(d.Name + " is skipped: the launcher manages that folder itself."); continue; }
                    folders.Add(d);
                }
                foreach (var f in Directory.GetFiles(dropDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith(".")) continue;
                    if (name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) && (File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0) loose.Add(new FileInfo(f)); // a patch or config that sits loose in GameData (#9)
                    else notes.Add(name + " is skipped: put mods in Personal GameData as folders, the way they sit in GameData (loose .cfg files are fine).");
                }
            }

            var gone = new List<string>();
            try
            {
                foreach (var d in folders)
                {
                    string id = Manifest.DropPrefix + d.Name, prefix = "GameData/" + d.Name + "/";
                    var owners = man.Mods.Values.Where(e => !e.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && e.Files.Any(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToList();
                    var server = owners.FirstOrDefault(o => !o.Personal);
                    if (server != null)
                    {   // the server's copy is used while playing there; the player's comes back afterwards
                        notes.Add(d.Name + ": this server uses its own copy (" + server.Id + "), so yours is not used here.");
                        if (man.Mods.TryGetValue(id, out var stale)) { man.Mods.Remove(id); man.Save(_ksp); }
                        present.Add(id);
                        continue;
                    }
                    string dst = Full("GameData/" + d.Name);
                    if (owners.Count == 0 && !man.Mods.ContainsKey(id) && Directory.Exists(dst) && Directory.EnumerateFileSystemEntries(dst).Any())
                    {
                        notes.Add(d.Name + " is already in GameData and the launcher did not put it there. Delete GameData\\" + d.Name + " to use your copy.");
                        continue;
                    }
                    if (owners.Count > 0)
                    {
                        Uninstall(owners.Select(o => o.Id));
                        man = Manifest.Load(_ksp);
                        foreach (var o in owners) notes.Add(o.Id + " is replaced by your files in Personal GameData (" + d.Name + ").");
                    }
                    present.Add(id);
                    CopyFolder(d, id, man, notes);
                    man.Save(_ksp);
                }
                if (loose.Count > 0) { present.Add(LooseId); CopyLoose(loose, man, notes); man.Save(_ksp); }
                // folders taken out of Personal GameData come out of GameData
                var removed = man.Mods.Values.Where(e => e.Dropped && !present.Contains(e.Id)).Select(e => e.Id).ToList();
                if (removed.Count > 0) { Uninstall(removed); foreach (var r in removed) notes.Add(r.Substring(Manifest.DropPrefix.Length) + " was taken out of Personal GameData, so it is removed from GameData."); }
            }
            catch (Exception e) { return "Could not copy your Personal GameData: " + e.Message; }
            return null;
        }

        /// <summary>The .cfg files that sit loose in Personal GameData, copied loose into GameData (#9): one entry for all of them.</summary>
        public const string LooseId = Manifest.DropPrefix + "(loose files)";

        private void CopyLoose(List<FileInfo> files, Manifest man, List<string> notes)
        {
            if (!man.Mods.TryGetValue(LooseId, out var e)) man.Mods[LooseId] = e = new Manifest.Entry { Id = LooseId, Personal = true };
            e.Personal = true;
            var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int copied = 0;
            foreach (var f in files)
            {
                string rel = "GameData/" + f.Name, dst = Full(rel);
                var owner = man.Mods.Values.FirstOrDefault(o => o != e && o.Files.Contains(rel, StringComparer.OrdinalIgnoreCase));
                if (owner != null) { notes.Add(f.Name + " is skipped: GameData already has it from " + owner.Id + "."); continue; }
                if (!e.Files.Contains(rel, StringComparer.OrdinalIgnoreCase) && File.Exists(dst))
                { notes.Add(f.Name + " is already in GameData and the launcher did not put it there. Delete GameData\\" + f.Name + " to use your copy."); continue; }
                now.Add(rel);
                if (Unchanged(e, rel, f, dst)) continue;
                File.Copy(f.FullName, dst, true);
                File.SetLastWriteTimeUtc(dst, f.LastWriteTimeUtc);
                if (IsConfig(rel, f.Length)) e.Hashes[rel] = Sha256(dst); else e.Hashes.Remove(rel);
                if (!e.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) e.Files.Add(rel);
                copied++;
            }
            var drop = e.Files.Where(r => !now.Contains(r)).ToList();
            foreach (var rel in drop) { string full = Full(rel); if (File.Exists(full)) File.Delete(full); e.Files.Remove(rel); e.Hashes.Remove(rel); }
            e.Version = files.Max(f => f.LastWriteTimeUtc).ToString("yyyy-MM-dd");
            if (copied > 0 || drop.Count > 0) _log("Personal GameData: loose files (" + copied + " copied" + (drop.Count > 0 ? ", " + drop.Count + " removed" : "") + ").");
        }

        /// <summary>Copies one Personal GameData folder into GameData: only new or changed files; files it no longer has are removed.</summary>
        private void CopyFolder(DirectoryInfo src, string id, Manifest man, List<string> notes)
        {
            if (!man.Mods.TryGetValue(id, out var e)) man.Mods[id] = e = new Manifest.Entry { Id = id, Personal = true };
            e.Personal = true;
            e.Version = src.LastWriteTimeUtc.ToString("yyyy-MM-dd");
            var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int copied = 0;
            var stack = new Stack<DirectoryInfo>(); stack.Push(src);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                foreach (var sub in dir.GetDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) { notes.Add(src.Name + ": skipped the link " + sub.Name + "."); continue; }
                    stack.Push(sub);
                }
                foreach (var f in dir.GetFiles())
                {
                    if ((f.Attributes & FileAttributes.ReparsePoint) != 0) { notes.Add(src.Name + ": skipped the link " + f.Name + "."); continue; }
                    string rel = "GameData/" + src.Name + "/" + f.FullName.Substring(src.FullName.Length).TrimStart('\\', '/').Replace('\\', '/');
                    string dst = Full(rel);
                    now.Add(rel);
                    if (Unchanged(e, rel, f, dst)) continue;
                    if (File.Exists(dst) && Tweaked(e, rel))
                    {   // the mod's file changed, but the player had changed the game's copy: keep theirs aside
                        string keep = TweakPath(id, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(keep));
                        File.Copy(dst, keep, true);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f.FullName, dst, true);
                    File.SetLastWriteTimeUtc(dst, f.LastWriteTimeUtc);
                    if (IsConfig(rel, f.Length)) e.Hashes[rel] = Sha256(dst); else e.Hashes.Remove(rel);
                    if (!e.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) e.Files.Add(rel);
                    copied++;
                }
            }
            // files the folder no longer has
            var drop = e.Files.Where(r => !now.Contains(r)).ToList();
            foreach (var rel in drop)
            {
                string full = Full(rel);
                if (File.Exists(full)) File.Delete(full);
                e.Files.Remove(rel); e.Hashes.Remove(rel);
            }
            PruneDirs(drop.Select(Full));
            if (copied > 0 || drop.Count > 0) _log("Personal GameData: " + src.Name + " (" + copied + " file" + (copied == 1 ? "" : "s") + " copied" + (drop.Count > 0 ? ", " + drop.Count + " removed" : "") + ").");
        }

        /// <summary>
        /// True when GameData already has this file as last copied. Text configs are compared by the hash recorded at copy time,
        /// so a setting the player (or the mod, in game) changed in GameData stays until the Personal GameData copy itself changes.
        /// </summary>
        private bool Unchanged(Manifest.Entry e, string rel, FileInfo src, string dst)
        {
            if (!File.Exists(dst) || !e.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) return false;
            if (e.Hashes.TryGetValue(rel, out var h) && h.Length > 0)
                return src.Length <= MaxConfigBytes && string.Equals(Sha256(src.FullName), h, StringComparison.OrdinalIgnoreCase);
            var d = new FileInfo(dst);
            return d.Length == src.Length && d.LastWriteTimeUtc == src.LastWriteTimeUtc;
        }

        /// <summary>
        /// Unpacks a mod the player already has (folder or .zip) into Personal GameData. Each mod folder in it replaces the
        /// player's earlier copy of that folder (the old one is kept beside Personal GameData). Refuses folders that another
        /// mod owns in GameData (packs that add files into another mod's folder). Null on success.
        /// </summary>
        public string ImportToPersonal(string source, string dropDir, out List<string> names, List<string> notes)
        {
            names = new List<string>();
            try
            {
                if ((Path.GetFullPath(source).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(_kspFull, StringComparison.OrdinalIgnoreCase))
                    return "Pick files outside the Conjunction KSP folder (your download, or your other KSP).";
                string dropFull = Path.GetFullPath(dropDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if ((Path.GetFullPath(source).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(dropFull, StringComparison.OrdinalIgnoreCase))
                    return "That is already in Personal GameData.";
            }
            catch (Exception) { return "Pick a folder or a .zip file."; }
            string why = ReadImport(source, out var folders, out var skipped);
            if (why != null) return why;
            Manifest man;
            try { man = Manifest.Load(_ksp); } catch (Exception e) { return "The launcher's install record is unreadable: " + e.Message; }
            foreach (var fo in folders)
            {
                if (IsNever(fo.Name)) return fo.Name + " is managed by the launcher itself and cannot be imported. Nothing was imported.";
                var owner = man.Mods.Values.FirstOrDefault(e => !e.Personal && e.Files.Any(f => f.StartsWith("GameData/" + fo.Name + "/", StringComparison.OrdinalIgnoreCase)));
                if (owner != null)
                    return "It adds files to GameData/" + fo.Name + ", which belongs to " + owner.Id + " from a server's mod list. Packs that change another mod's folder are not supported yet. Nothing was imported.";
            }
            foreach (var s in skipped) notes.Add("Skipped " + s + " (only mod folders inside GameData are imported).");

            string stage = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dropDir).TrimEnd('\\', '/')), "Personal GameData (importing)");
            string replaced = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dropDir).TrimEnd('\\', '/')), "Personal GameData (replaced)");
            try
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                using (var zip = File.Exists(source) ? ZipFile.OpenRead(source) : null)
                    foreach (var fo in folders)
                    {
                        _log("Unpacking " + fo.Name + " (" + (fo.Bytes >> 20) + " MB) …");
                        foreach (var f in fo.Files)
                        {
                            string to = Path.Combine(stage, fo.Name, f.Value.Replace('/', Path.DirectorySeparatorChar));
                            Directory.CreateDirectory(Path.GetDirectoryName(to));
                            if (zip != null)
                            {
                                var ze = zip.GetEntry(f.Key);
                                using (var src = ze.Open()) using (var dst = new FileStream(to, FileMode.CreateNew)) CkanMeta.Copy(src, dst, ze.Length).Wait();
                            }
                            else File.Copy(f.Key, to, false);
                        }
                    }
                Directory.CreateDirectory(dropDir);
                foreach (var fo in folders)
                {
                    string dst = Path.Combine(dropDir, fo.Name);
                    if (Directory.Exists(dst))
                    {
                        Directory.CreateDirectory(replaced);
                        string old = Path.Combine(replaced, fo.Name + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss"));
                        Directory.Move(dst, old);
                        notes.Add("Your earlier copy of " + fo.Name + " was moved to " + Path.GetFileName(replaced) + ".");
                    }
                    Directory.Move(Path.Combine(stage, fo.Name), dst);
                    names.Add(fo.Name);
                }
            }
            catch (Exception ex) { return "Import failed: " + ex.Message; }
            finally { try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (Exception) { } }
            return null;
        }
    }
}
