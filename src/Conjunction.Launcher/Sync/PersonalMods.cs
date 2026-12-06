using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// The player's own mods, kept across every server (visual and sound mods, mostly): installed from CKAN-meta by the
    /// player, or imported from a folder or zip the player already has (paid packs: never downloaded, hosted or shared).
    /// Nothing here decides what a server allows: the server checks on join whether a mod changes gameplay.
    /// </summary>
    public static class PersonalMods
    {
        public sealed class Suggestion { public string Id, Name, Blurb; }

        /// <summary>Popular visual and sound mods, shown first. Only suggestions: any CKAN mod can be added.</summary>
        public static readonly Suggestion[] Popular =
        {
            new Suggestion { Id = "Scatterer", Name = "Scatterer", Blurb = "Atmospheres, oceans and sunlight." },
            new Suggestion { Id = "EnvironmentalVisualEnhancements", Name = "Environmental Visual Enhancements", Blurb = "Clouds and city lights (pick a config pack with it)." },
            new Suggestion { Id = "AstronomersVisualPack", Name = "Astronomer's Visual Pack", Blurb = "A complete cloud and planet look for EVE and Scatterer." },
            new Suggestion { Id = "DistantObject", Name = "Distant Object Enhancement", Blurb = "See planets and vessels far away." },
            new Suggestion { Id = "Deferred", Name = "Deferred", Blurb = "Deferred rendering: many more lights, better shadows." },
            new Suggestion { Id = "TUFX", Name = "TUFX", Blurb = "Post-processing: bloom, colour grading, ambient occlusion." },
            new Suggestion { Id = "PlanetShine", Name = "PlanetShine", Blurb = "Light reflected from the planet below." },
            new Suggestion { Id = "Waterfall", Name = "Waterfall", Blurb = "Engine plume effects (add a plume pack such as Stock Waterfall Effects)." },
            new Suggestion { Id = "StockWaterfallEffects", Name = "Stock Waterfall Effects", Blurb = "Waterfall plumes for the stock engines." },
            new Suggestion { Id = "RocketSoundEnhancement-Config-Default", Name = "Rocket Sound Enhancement", Blurb = "Engine, staging and impact sounds (the plugin with its stock sound pack)." },
            new Suggestion { Id = "Firefly", Name = "Firefly", Blurb = "Re-entry heating effects." },
            new Suggestion { Id = "TextureReplacer", Name = "TextureReplacer", Blurb = "Kerbal suits, skyboxes and reflections." },
            new Suggestion { Id = "Chatterer", Name = "Chatterer", Blurb = "Radio chatter and capsule ambience." },
        };

        public sealed class Item
        {
            public string Id = "", Name = "", Version = "", Abstract = "", Author = "";
            public bool Popular;
            public override string ToString() { return Name; }
        }

        /// <summary>
        /// Every installable mod in CKAN-meta for this KSP version: newest compatible version of each, popular first.
        /// Reading the whole archive takes a while, so the result is kept beside it until the archive changes.
        /// </summary>
        private const char Tab = (char)9;
        public static List<Item> Catalog(string archivePath, string ksp)
        {
            string cache = Path.Combine(Path.GetDirectoryName(archivePath), "catalog2-" + string.Concat(ksp.Where(char.IsLetterOrDigit)) + ".tsv");
            string stamp = File.GetLastWriteTimeUtc(archivePath).Ticks + "|" + new FileInfo(archivePath).Length;
            var best = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(cache))
                {
                    var lines = File.ReadAllLines(cache, Encoding.UTF8);
                    if (lines.Length > 0 && lines[0] == stamp)
                    {
                        foreach (var l in lines.Skip(1)) { var c = l.Split(Tab); if (c.Length == 5) best[c[0]] = new Item { Id = c[0], Name = c[1], Version = c[2], Abstract = c[3], Author = c[4] }; }
                        return Order(best);
                    }
                }
            }
            catch (Exception) { best.Clear(); }
            ReadCatalog(archivePath, ksp, best);
            try
            {
                Func<string, string> clean = x => new string((x ?? "").Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
                File.WriteAllLines(cache, new[] { stamp }.Concat(best.Values.Select(i => string.Join(Tab.ToString(), clean(i.Id), clean(i.Name), clean(i.Version), clean(i.Abstract), clean(i.Author)))), Encoding.UTF8);
            }
            catch (Exception) { }
            return Order(best);
        }

        private static void ReadCatalog(string archivePath, string ksp, Dictionary<string, Item> best)
        {
            using (var fs = File.OpenRead(archivePath))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                Tar.Read(gz, (path, data) =>
                {
                    if (!path.EndsWith(".ckan", StringComparison.OrdinalIgnoreCase) || path.Split('/').Length != 3) return;
                    string text = Encoding.UTF8.GetString(data());
                    CkanModule m;
                    try { m = CkanModule.Parse(text); } catch (Exception) { return; }
                    if (m.Id.Length == 0 || !m.IsPackage || !m.CompatibleWith(ksp) || ModCompat.IsDlc(m.Id)) return;
                    if (best.TryGetValue(m.Id, out var have) && CkanVersion.Compare(m.Version, have.Version) <= 0) return;
                    string abs = "", by = "";
                    try
                    {
                        var o = MiniJson.Parse(text);
                        abs = MiniJson.Str(o, "abstract") ?? "";
                        var a = (o as Dictionary<string, object>)?.TryGetValue("author", out var au) == true ? au : null;
                        by = a as string ?? (a is List<object> al ? string.Join(", ", al.OfType<string>()) : "");
                    }
                    catch (Exception) { }
                    best[m.Id] = new Item { Id = m.Id, Name = m.Name.Length > 0 ? m.Name : m.Id, Version = m.Version, Abstract = abs, Author = by };
                });
        }

        private static List<Item> Order(Dictionary<string, Item> best)
        {
            var pop = Popular.Select((p, i) => new { p.Id, i }).ToDictionary(x => x.Id, x => x.i, StringComparer.OrdinalIgnoreCase);
            foreach (var it in best.Values) if (pop.ContainsKey(it.Id)) it.Popular = true;
            // blocked mods, and mods every player in a bubble must share (KJR: ModCompat.EveryPlayer), are never a personal choice
            return best.Values.Where(it => ModCompat.FindBlocked(it.Id) == null && !ModCompat.IsEveryPlayer(it.Id) && !it.Id.Equals("Conjunction", StringComparison.OrdinalIgnoreCase))
                .OrderBy(it => pop.TryGetValue(it.Id, out var i) ? i : int.MaxValue).ThenBy(it => it.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>On the quick list: Conjunction tested it with one player having it and another not (launcher.md "Personal
        /// mods, tested client-side"). Everything else is the player's own risk.</summary>
        public static bool Tested(string id) => Popular.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

        public static IEnumerable<Item> Search(List<Item> all, string q)
        {
            q = (q ?? "").Trim();
            if (q.Length == 0) return all.Where(i => i.Popular);
            return all.Where(i => i.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || i.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                                  || i.Abstract.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Plan for adding the player's own mods: like a server sync, but it never removes another mod.</summary>
        public static SyncPlan Plan(IEnumerable<string> ids, InstalledMods mine, Manifest man, CkanMeta meta)
        {
            var pack = new ModPack { Name = "personal" };
            foreach (var id in ids) pack.Depends.Add(new ModPack.Dep { Id = id });
            var plan = Resolver.Plan(pack, mine, man, meta);
            foreach (var e in plan.Unneeded) plan.Remove.Remove(e);
            plan.Unneeded.Clear();
            foreach (var id in ids) plan.Personal.Add(id);
            // an installed mod the player now chooses (e.g. one a server brought in) becomes theirs without reinstalling
            return plan;
        }
    }

    public sealed partial class ModInstaller
    {
        /// <summary>Adds mods from CKAN-meta as the player's own. Null on success, else why not.</summary>
        public async Task<string> InstallPersonal(IList<string> ids, InstalledMods mine)
        {
            Manifest man;
            try { man = Manifest.Load(_ksp); }
            catch (Exception e) { return "The launcher's install record (" + Manifest.PathIn(_ksp) + ") is unreadable: " + e.Message; }
            string archive = Path.Combine(Manifest.DataDir(_ksp), "ckan-meta.tar.gz");
            string err = await CkanMeta.Refresh(_http, archive, _log).ConfigureAwait(false);
            if (err != null) return err;
            var meta = new CkanMeta(archive);
            SyncPlan plan;
            try { plan = await Task.Run(() => PersonalMods.Plan(ids, mine, man, meta)).ConfigureAwait(false); }
            catch (Exception e) { return "Could not read CKAN's mod list: " + e.Message; }
            foreach (var n in plan.Notes) _log(n);
            if (!plan.Ok) return string.Join("\n", plan.Errors);
            if (plan.Install.Count > MaxMods) return "That needs " + plan.Install.Count + " mods; the launcher installs at most " + MaxMods + ".";

            // already installed by the launcher (for a server): just mark it as the player's own
            bool marked = false;
            foreach (var id in ids)
                if (man.Mods.TryGetValue(id, out var e) && !e.Personal && !plan.Install.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                { e.Personal = true; marked = true; _log(id + " is now one of your own mods."); }
            if (marked) man.Save(_ksp);
            if (plan.Install.Count == 0) { if (!marked) _log("Nothing to install."); return null; }
            _log("To install: " + string.Join(", ", plan.Install.Select(m => m.ToString())));
            if (Confirm != null && !await Confirm(plan).ConfigureAwait(false)) return "Cancelled. Nothing was installed.";
            return await Apply(plan, man).ConfigureAwait(false);
        }

        /// <summary>Takes out one of the player's own mods (its tweaked configs are kept under ConjunctionLauncher/tweaks).</summary>
        public string RemovePersonal(string id)
        {
            Manifest man;
            try { man = Manifest.Load(_ksp); } catch (Exception e) { return "The launcher's install record is unreadable: " + e.Message; }
            if (!man.Mods.TryGetValue(id, out var en) || !en.Personal) return id + " is not one of your own mods.";
            return Uninstall(new[] { id });
        }

        // ---- import from the player's own files ----

        public const long MaxImportBytes = 4L << 30;
        public const int MaxImportFiles = 40000;
        private static readonly string[] Reserved = { "Squad", "SquadExpansion", "Conjunction", "ConjunctionLauncher" };

        /// <summary>One top-level GameData folder found in what the player picked.</summary>
        public sealed class ImportFolder
        {
            public string Name;                                                          // GameData/<Name>
            public readonly List<KeyValuePair<string, string>> Files = new List<KeyValuePair<string, string>>(); // source (path or zip entry) -> path inside the folder
            public long Bytes;
        }

        /// <summary>What a folder or zip would import, or why it cannot be imported.</summary>
        public static string ReadImport(string source, out List<ImportFolder> folders, out List<string> skipped)
        {
            folders = new List<ImportFolder>(); skipped = new List<string>();
            try
            {
                var files = new List<KeyValuePair<string, string>>(); // source key -> path relative to the picked root, '/' separators
                var sizes = new Dictionary<string, long>();
                if (File.Exists(source) && source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using (var z = ZipFile.OpenRead(source))
                        foreach (var e in z.Entries)
                        {
                            if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) continue;
                            string rel = e.FullName.Replace('\\', '/').TrimStart('/');
                            files.Add(new KeyValuePair<string, string>(e.FullName, rel)); sizes[e.FullName] = e.Length;
                            if (files.Count > MaxImportFiles) return "That has more than " + MaxImportFiles + " files; refused.";
                        }
                }
                else if (Directory.Exists(source))
                {
                    if (IsLink(source)) return "That folder is a link; pick the real folder.";
                    var stack = new Stack<string>(); stack.Push(source);
                    while (stack.Count > 0)
                    {
                        string d = stack.Pop();
                        foreach (var sub in Directory.GetDirectories(d)) { if (IsLink(sub)) return "It contains a link (" + Path.GetFileName(sub) + "); refused."; stack.Push(sub); }
                        foreach (var f in Directory.GetFiles(d))
                        {
                            var fi = new FileInfo(f);
                            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) return "It contains a link (" + fi.Name + "); refused.";
                            files.Add(new KeyValuePair<string, string>(f, f.Substring(source.Length).Replace('\\', '/').TrimStart('/'))); sizes[f] = fi.Length;
                            if (files.Count > MaxImportFiles) return "That has more than " + MaxImportFiles + " files; refused.";
                        }
                    }
                }
                else return "Pick a folder or a .zip file.";
                if (sizes.Values.Sum() > MaxImportBytes) return "That is larger than 4 GB; refused.";

                // where the mod folders are: under the shallowest GameData/, else the root itself, else the picked folder is one mod
                string root = files.Select(f => f.Value).Select(p => { int k = IndexOfSegment(p, "GameData"); return k < 0 ? null : p.Substring(0, k + "GameData/".Length); })
                    .Where(p => p != null).OrderBy(p => p.Length).FirstOrDefault();
                bool single = false;
                if (root == null)
                {
                    root = "";
                    // a picked mod folder (its files and Plugins sit at the top) is one folder named after it
                    single = Directory.Exists(source) && files.Any(f => !f.Value.Contains("/") || f.Value.StartsWith("Plugins/", StringComparison.OrdinalIgnoreCase));
                }
                var byName = new Dictionary<string, ImportFolder>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    string p = f.Value;
                    if (!p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;  // readme, licence beside GameData
                    p = p.Substring(root.Length);
                    if (single) p = Path.GetFileName(source.TrimEnd('\\', '/')) + "/" + p;
                    int slash = p.IndexOf('/');
                    if (slash <= 0) { skipped.Add(p); continue; }                       // a loose file at GameData's top
                    string name = p.Substring(0, slash), inner = p.Substring(slash + 1);
                    var segs = p.Split('/');
                    if (segs.Any(s => s.Length == 0 || s == "." || s == ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                        return "It contains an unsafe path (" + p + "); refused.";
                    if (Reserved.Contains(name, StringComparer.OrdinalIgnoreCase)) { if (!skipped.Contains(name + "/")) skipped.Add(name + "/"); continue; }
                    if (!byName.TryGetValue(name, out var fo)) byName[name] = fo = new ImportFolder { Name = name };
                    fo.Files.Add(new KeyValuePair<string, string>(f.Key, inner)); fo.Bytes += sizes[f.Key];
                }
                folders = byName.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
                return folders.Count == 0 ? "No mod folders found there (looked for GameData/<mod>)." : null;
            }
            catch (Exception e) { return "Could not read that: " + e.Message; }
        }

        private static int IndexOfSegment(string path, string seg)
        {
            if (path.StartsWith(seg + "/", StringComparison.OrdinalIgnoreCase)) return 0;
            int k = path.IndexOf("/" + seg + "/", StringComparison.OrdinalIgnoreCase);
            return k < 0 ? -1 : k + 1;
        }
        private static bool IsLink(string dir) { return (new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0; }

        /// <summary>
        /// Copies the player's own files into GameData as personal mods ("import:&lt;folder&gt;"). Replaces an earlier import of
        /// the same folder, or a personal CKAN mod that owns it (the paid build of a free mod); refuses a folder a server's
        /// mod list or the player's hand install owns. Tweaked config files of what it replaces are kept. Null on success.
        /// </summary>
        public string Import(string source, out List<string> imported)
        {
            imported = new List<string>();
            try
            {
                if ((Path.GetFullPath(source).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(_kspFull, StringComparison.OrdinalIgnoreCase))
                    return "Pick files outside the Conjunction KSP folder (your download, or your other KSP).";
            }
            catch (Exception) { return "Pick a folder or a .zip file."; }
            string why = ReadImport(source, out var folders, out var skipped);
            if (why != null) return why;
            Manifest man;
            try { man = Manifest.Load(_ksp); } catch (Exception e) { return "The launcher's install record is unreadable: " + e.Message; }

            // who owns each target folder now
            var replace = new List<Manifest.Entry>();
            foreach (var fo in folders)
            {
                string dir = Full("GameData/" + fo.Name);
                var owners = man.Mods.Values.Where(e => e.Files.Any(f => f.StartsWith("GameData/" + fo.Name + "/", StringComparison.OrdinalIgnoreCase))).ToList();
                if (owners.Any(o => !o.Personal))
                    return "GameData/" + fo.Name + " belongs to " + owners.First(o => !o.Personal).Id + ", which a server's mod list uses. Nothing was imported.";
                if (owners.Count == 0 && Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
                    return "GameData/" + fo.Name + " is already there and the launcher did not install it. Delete it first, then import again. Nothing was imported.";
                foreach (var o in owners) if (!replace.Contains(o)) replace.Add(o);
            }
            foreach (var s in skipped) _log("Skipped " + s + " (only mod folders inside GameData are imported).");

            // save the player's tweaks of what is replaced, keyed by path, to put back over the new copies
            var tweaks = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in replace) foreach (var rel in o.Files) if (Tweaked(o, rel)) tweaks[rel] = File.ReadAllBytes(Full(rel));

            string stage = Path.Combine(Manifest.DataDir(_ksp), "importing");
            string aside = Path.Combine(Manifest.DataDir(_ksp), "rollback", DateTime.UtcNow.Ticks.ToString());
            var movedIn = new List<string>(); var movedAside = new List<KeyValuePair<string, string>>();
            var entries = new List<Manifest.Entry>();
            try
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                ZipArchive zip = File.Exists(source) ? ZipFile.OpenRead(source) : null;
                try
                {
                    foreach (var fo in folders)
                    {
                        _log("Copying " + fo.Name + " (" + (fo.Bytes >> 20) + " MB) …");
                        var e = new Manifest.Entry { Id = Manifest.ImportPrefix + fo.Name, Version = DateTime.UtcNow.ToString("yyyy-MM-dd"), Personal = true };
                        foreach (var f in fo.Files)
                        {
                            string rel = "GameData/" + fo.Name + "/" + f.Value;
                            string to = Path.Combine(stage, fo.Name, f.Value.Replace('/', Path.DirectorySeparatorChar));
                            Directory.CreateDirectory(Path.GetDirectoryName(to));
                            string saved = TweakPath(e.Id, rel);
                            if (tweaks.TryGetValue(rel, out var mine)) { File.WriteAllBytes(to, mine); e.Hashes[rel] = ""; }
                            else if (File.Exists(saved)) { File.Copy(saved, to, false); e.Hashes[rel] = ""; } // kept when it was removed before
                            else
                            {
                                if (zip != null)
                                {
                                    var ze = zip.GetEntry(f.Key);
                                    using (var src = ze.Open()) using (var dst = new FileStream(to, FileMode.CreateNew)) CkanMeta.Copy(src, dst, ze.Length).Wait();
                                }
                                else File.Copy(f.Key, to, false);
                                long len = new FileInfo(to).Length;
                                if (IsConfig(rel, len)) e.Hashes[rel] = Sha256(to);
                            }
                            e.Files.Add(rel);
                        }
                        entries.Add(e);
                    }
                }
                finally { zip?.Dispose(); }

                // what it replaces goes aside, then the new folders go in
                foreach (var o in replace)
                    foreach (var rel in o.Files)
                    {
                        string full = Full(rel);
                        if (!File.Exists(full)) continue;
                        string to = Path.Combine(aside, rel.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        File.Move(full, to);
                        movedAside.Add(new KeyValuePair<string, string>(full, to));
                    }
                PruneDirs(movedAside.Select(kv => kv.Key));
                foreach (var fo in folders)
                {
                    string dst = Full("GameData/" + fo.Name);
                    if (Directory.Exists(dst))
                    {   // only empty folders can be left here (owned files moved aside above)
                        if (Directory.EnumerateFiles(dst, "*", SearchOption.AllDirectories).Any()) throw new IOException("GameData/" + fo.Name + " still has files the launcher does not own.");
                        Directory.Delete(dst, true);
                    }
                    Directory.Move(Path.Combine(stage, fo.Name), dst);
                    movedIn.Add(dst);
                }
            }
            catch (Exception ex)
            {
                foreach (var d in movedIn) try { Directory.Delete(d, true); } catch (Exception) { }
                foreach (var kv in movedAside) try { Directory.CreateDirectory(Path.GetDirectoryName(kv.Key)); File.Move(kv.Value, kv.Key); } catch (Exception) { }
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (Exception) { }
                return "Import failed, nothing was changed: " + ex.Message;
            }

            foreach (var o in replace) { man.Mods.Remove(o.Id); _log("Replaced " + o.Id + "."); }
            foreach (var e in entries) { man.Mods[e.Id] = e; imported.Add(e.Id.Substring(Manifest.ImportPrefix.Length)); }
            man.Save(_ksp);
            try { Directory.Delete(aside, true); } catch (Exception) { }
            try { Directory.Delete(stage, true); } catch (Exception) { }
            _log("Imported " + string.Join(", ", imported) + ".");
            return null;
        }
    }
}
