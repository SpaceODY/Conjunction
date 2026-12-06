using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>Web admin extras (webadmin.md): wallpapers and logo, release check and upgrade, issue reports.</summary>
    public sealed partial class WebAdmin
    {
        public readonly Updater Updates = new Updater();

        /// <summary>Set after an upgrade or rollback swapped the server file: the loop stops and Program starts the new one.</summary>
        public volatile bool RestartRequested;

        // ---------------------------------------------------------------- wallpapers and logo

        public sealed class Wallpaper { public string id { get; set; } public string title { get; set; } public string caption { get; set; } public string credit { get; set; } public string nasaId { get; set; } public string release { get; set; } }

        private static List<Wallpaper> _gallery;

        /// <summary>The NASA photos built into this release (wallpapers.json). Each release adds one and makes it the default.</summary>
        public static List<Wallpaper> Gallery
        {
            get
            {
                if (_gallery != null) return _gallery;
                using (var s = typeof(WebAdmin).Assembly.GetManifestResourceStream("webadmin/wallpapers.json"))
                    _gallery = s == null ? new List<Wallpaper>() : JsonSerializer.Deserialize<List<Wallpaper>>(new StreamReader(s).ReadToEnd()) ?? new List<Wallpaper>();
                return _gallery;
            }
        }

        /// <summary>This release's photo: the newest one whose release is not after the running version.</summary>
        public static Wallpaper DefaultWallpaper()
        {
            Wallpaper best = null;
            foreach (var w in Gallery)
                if (!string.IsNullOrEmpty(w.release) && Updater.Compare(w.release, Updater.Current) <= 0 && (best == null || Updater.Compare(w.release, best.release) > 0)) best = w;
            return best ?? (Gallery.Count > 0 ? Gallery[Gallery.Count - 1] : null);
        }

        private string CustomPath()
        {
            foreach (var ext in new[] { ".jpg", ".png", ".webp" })
            {
                string f = Path.Combine(_host.DataDir, "admin", "wallpaper" + ext);
                if (File.Exists(f)) return f;
            }
            return null;
        }

        private static object WallView(Wallpaper w) => new
        {
            w.id, w.title, w.caption, w.credit, url = "/img/" + w.id + ".jpg", thumb = "/img/" + w.id + "-thumb.jpg",
            link = "https://images.nasa.gov/details/" + Uri.EscapeDataString(w.nasaId ?? ""),
        };

        /// <summary>Wallpaper and logo; also shown before sign-in, so nothing private.</summary>
        private object Look()
        {
            string choice = _host.Config.AdminWallpaper ?? "";
            string custom = CustomPath();
            if (choice == "custom" && custom != null)
                return new { wallpaper = new { id = "custom", title = "Your image", caption = "", credit = "", url = "/wallpaper/custom?v=" + File.GetLastWriteTimeUtc(custom).Ticks, link = "" }, version = Updater.Current };
            var w = Gallery.Find(x => x.id == choice) ?? DefaultWallpaper();
            return new { wallpaper = w == null ? null : WallView(w), version = Updater.Current };
        }

        private Response StaticMore(string path)
        {
            if (path == "/favicon.ico") path = "/img/favicon-32.png";
            if (path.StartsWith("/img/"))
            {
                string name = path.Substring(5);
                if (!Regex.IsMatch(name, "^[a-z0-9-]{1,60}\\.(jpg|png)$")) return Response.Error(404, "Not found");
                using (var s = typeof(WebAdmin).Assembly.GetManifestResourceStream("webadmin/img/" + name))
                {
                    if (s == null) return Response.Error(404, "Not found");
                    var ms = new MemoryStream(); s.CopyTo(ms);
                    return new Response { Body = ms.ToArray(), Type = name.EndsWith(".png") ? "image/png" : "image/jpeg" };
                }
            }
            if (path == "/wallpaper/custom")
            {
                string f = CustomPath();
                if (f == null) return Response.Error(404, "Not found");
                string ext = Path.GetExtension(f);
                return new Response { Body = File.ReadAllBytes(f), Type = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg" };
            }
            return null;
        }

        /// <summary>JPEG, PNG or WebP by its first bytes, with its size read from the header. Null if it is none of those.</summary>
        public static string ImageKind(byte[] d, out int width, out int height)
        {
            width = height = 0;
            if (d.Length > 24 && d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G' && d[12] == 'I' && d[13] == 'H' && d[14] == 'D' && d[15] == 'R')
            {
                width = (d[16] << 24) | (d[17] << 16) | (d[18] << 8) | d[19]; height = (d[20] << 24) | (d[21] << 16) | (d[22] << 8) | d[23];
                return ".png";
            }
            if (d.Length > 30 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P')
            {
                string chunk = Encoding.ASCII.GetString(d, 12, 4);
                if (chunk == "VP8X") { width = 1 + (d[24] | d[25] << 8 | d[26] << 16); height = 1 + (d[27] | d[28] << 8 | d[29] << 16); }
                else if (chunk == "VP8 ") { width = (d[26] | d[27] << 8) & 0x3fff; height = (d[28] | d[29] << 8) & 0x3fff; }
                else if (chunk == "VP8L") { width = 1 + (d[21] | (d[22] & 0x3f) << 8); height = 1 + ((d[22] >> 6) | d[23] << 2 | (d[24] & 0x0f) << 10); }
                else return null;
                return ".webp";
            }
            if (d.Length > 4 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF)
            {
                int i = 2;
                while (i + 9 < d.Length)
                {
                    if (d[i] != 0xFF) return null;
                    int marker = d[i + 1];
                    if (marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01) { i += 2; continue; }
                    int len = (d[i + 2] << 8) | d[i + 3];
                    if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                    {
                        height = (d[i + 5] << 8) | d[i + 6]; width = (d[i + 7] << 8) | d[i + 8];
                        return ".jpg";
                    }
                    i += 2 + len;
                }
                return null;
            }
            return null;
        }

        /// <summary>Main thread. Store an uploaded wallpaper (one at a time) and select it. Null or why not.</summary>
        private string SaveCustom(byte[] data)
        {
            int w, h;
            string ext = ImageKind(data, out w, out h);
            if (ext == null) return "That is not a JPEG, PNG or WebP image.";
            if (w < 640 || h < 360 || w > 8000 || h > 8000) return "Use an image between 640 x 360 and 8000 x 8000 pixels (this one is " + w + " x " + h + ").";
            string dir = Path.Combine(_host.DataDir, "admin");
            Directory.CreateDirectory(dir);
            foreach (var e in new[] { ".jpg", ".png", ".webp" }) { string f = Path.Combine(dir, "wallpaper" + e); if (File.Exists(f)) File.Delete(f); }
            File.WriteAllBytes(Path.Combine(dir, "wallpaper" + ext), data);
            _host.Config.AdminWallpaper = "custom";
            _host.SaveConfig();
            _host.Log("Web admin: new wallpaper uploaded (" + w + " x " + h + ")");
            return null;
        }

        // ---------------------------------------------------------------- routes

        private Response ApiMore(Request req, string key, JsonElement b)
        {
            switch (key)
            {
                case "GET /api/mods": return Main(() => _host.AdminMods());
                case "GET /api/game": return Main(() => _host.AdminGame());
                case "POST /api/game":
                {
                    if (b.ValueKind != JsonValueKind.Object) return Response.Error(400, "JSON object");
                    var values = new Dictionary<string, string>(StringComparer.Ordinal);
                    JsonElement vs;
                    if (b.TryGetProperty("values", out vs) && vs.ValueKind == JsonValueKind.Object)
                        foreach (var p in vs.EnumerateObject())
                        {
                            if (values.Count >= GameSettings.MaxValues || p.Name.Length > 300) return Response.Error(400, "Too many settings");
                            values[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ValueKind == JsonValueKind.True ? "true" : p.Value.ValueKind == JsonValueKind.False ? "false"
                                : p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetRawText() : p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                        }
                    string preset = Str(b, "preset");
                    return Done(() => _host.SetGameSettings(preset, values, "web admin"));
                }
                case "GET /api/mods/search":
                {
                    string q = QueryValue(req.Query, "q") ?? "";
                    if (q.Length > 60) q = q.Substring(0, 60);
                    var c = _host.Catalog;
                    var items = c.Search(q, 30).Select(e =>
                    {
                        var st = _host.ModStatusWithDeps(e.Id, e.Versions.Count > 0 ? e.Versions[0] : "");
                        return (object)new { id = e.Id, name = e.Name, summary = e.Abstract.Length > 200 ? e.Abstract.Substring(0, 200) + "…" : e.Abstract,
                            license = e.License, latest = e.Versions.Count > 0 ? e.Versions[0] : "", versions = e.Versions.Take(25).ToList(), depends = e.Depends, level = st.level, text = st.text };
                    }).ToList();
                    return Response.Json(new { ready = c.Ready, state = c.State, items });
                }
                case "POST /api/mods/catalog": _host.Catalog.RefreshSoon(true, _host.Log); return Response.Json(new { ok = true });
                case "POST /api/mods/publish":
                {
                    JsonElement arr;
                    if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("mods", out arr) || arr.ValueKind != JsonValueKind.Array) return Response.Error(400, "mods: a list");
                    if (arr.GetArrayLength() > ServerHost.MaxListedMods) return Response.Error(400, "At most " + ServerHost.MaxListedMods + " mods");
                    var picks = new List<KeyValuePair<string, string>>();
                    foreach (var m in arr.EnumerateArray()) picks.Add(new KeyValuePair<string, string>(Str(m, "id"), Str(m, "version")));
                    var dlc = new List<string>();
                    JsonElement da;
                    if (b.TryGetProperty("dlc", out da) && da.ValueKind == JsonValueKind.Array)
                        foreach (var x in da.EnumerateArray()) if (x.ValueKind == JsonValueKind.String && dlc.Count < 4) dlc.Add(x.GetString());
                    return Done(() => _host.PublishMods(picks, "web admin", dlc));
                }
                case "POST /api/mods/stock": return Done(() => _host.UnpublishMods("web admin"));
                case "GET /api/wallpapers":
                    return Main(() =>
                    {
                        var list = new List<object>();
                        foreach (var w in Gallery) list.Add(WallView(w));
                        return new { items = list, selected = _host.Config.AdminWallpaper ?? "", standard = DefaultWallpaper()?.id ?? "", hasCustom = CustomPath() != null };
                    });
                case "POST /api/wallpaper":
                {
                    string id = Str(b, "id");
                    if (id != "" && id != "custom" && Gallery.Find(x => x.id == id) == null) return Response.Error(400, "No such wallpaper");
                    return Done(() =>
                    {
                        if (id == "custom" && CustomPath() == null) return "Upload an image first";
                        _host.Config.AdminWallpaper = id; _host.SaveConfig(); return null;
                    });
                }
                case "POST /api/wallpaper/upload":
                {
                    byte[] data;
                    try { data = Convert.FromBase64String(Str(b, "data")); } catch (FormatException) { return Response.Error(400, "Bad image data"); }
                    if (data.Length == 0) return Response.Error(400, "No image");
                    if (data.Length > 5 * 1024 * 1024) return Response.Error(413, "Images up to 5 MB");
                    return Done(() => SaveCustom(data));
                }
                case "POST /api/wallpaper/remove":
                    return Done(() =>
                    {
                        string f = CustomPath(); if (f != null) File.Delete(f);
                        if (_host.Config.AdminWallpaper == "custom") { _host.Config.AdminWallpaper = ""; _host.SaveConfig(); }
                        return null;
                    });

                case "GET /api/update":
                    return Main(() => { if (_host.Config.UpdateCheck) Updates.CheckSoon(false, OnMainLog); return Updates.View(_host.Config); });
                case "POST /api/update/check":
                    Updates.CheckSoon(true, OnMainLog);
                    return Response.Json(new { ok = true });
                case "POST /api/update/install":
                case "POST /api/update/rollback":
                {
                    if (!_host.Config.AllowUpgrade) return Response.Error(403, "Upgrades from this page are off. Turn on AllowUpgrade under Settings first.");
                    bool ok; lock (_verify) ok = CheckPassword(Str(b, "password"), _host.Config.AdminPasswordHash);
                    if (!ok) return Response.Error(403, "Wrong admin password");
                    if (Updates.State == "working") return Response.Error(409, "An upgrade is already running");
                    bool install = key.EndsWith("install");
                    string tag = Str(b, "tag");
                    Updates.State = "working"; Updates.Message = install ? "Starting" : "Rolling back";
                    new Thread(() =>
                    {
                        string why = install ? Updates.Install(tag, _host, OnMain) : Updates.Rollback(_host);
                        if (why == null) { Updates.State = "restarting"; Updates.Message = "Restarting the server"; Thread.Sleep(1500); RestartRequested = true; }
                        else { Updates.State = "failed"; Updates.Message = why; OnMainLog(why); }
                    }) { IsBackground = true, Name = "upgrade" }.Start();
                    return Response.Json(new { ok = true });
                }

                case "POST /api/report":
                    return Main(() => BuildReport(Str(b, "what")));
                case "GET /api/report/download":
                {
                    string file = QueryValue(req.Query, "file") ?? "";
                    if (!Regex.IsMatch(file, "^conjunction-server-report-[0-9-]{15}\\.zip$")) return Response.Error(404, "Not found");
                    string path = Path.Combine(_host.DataDir, "reports", file);
                    if (!File.Exists(path)) return Response.Error(404, "Not found");
                    var r = new Response { Body = File.ReadAllBytes(path), Type = "application/zip" };
                    r.Extra.Add("Content-Disposition: attachment; filename=\"" + file + "\"");
                    return r;
                }
            }
            return null;
        }

        private void OnMainLog(string line) => OnMainQuiet(() => _host.Log(line));

        // ---------------------------------------------------------------- issue reports

        /// <summary>Main thread. Write a scrubbed diagnostics zip to data/reports and return its name and a prefilled issue link.</summary>
        private object BuildReport(string what)
        {
            var c = _host.Config;
            // Names and addresses this server knows: players become Player1..n; host names and the server name are removed.
            var secrets = new List<KeyValuePair<string, string>>();
            int n = 0;
            foreach (var p in _host.Universe.Players.Keys) secrets.Add(new KeyValuePair<string, string>(p, "Player" + (++n)));
            foreach (var h in c.AdminHosts) secrets.Add(new KeyValuePair<string, string>(h, "<host>"));
            if (c.ServerName != new ServerConfig().ServerName) secrets.Add(new KeyValuePair<string, string>(c.ServerName, "<server name>"));
            if (!string.IsNullOrEmpty(c.Password)) secrets.Add(new KeyValuePair<string, string>(c.Password, "<removed>"));
            try { secrets.Add(new KeyValuePair<string, string>(Environment.MachineName, "<machine>")); } catch (Exception) { }
            try { secrets.Add(new KeyValuePair<string, string>(Environment.UserName, "<user>")); } catch (Exception) { }
            secrets.Add(new KeyValuePair<string, string>(Path.GetFullPath(_host.DataDir), "<data>"));
            string exeDir = Path.GetDirectoryName(Updater.ExePath ?? "");
            if (!string.IsNullOrEmpty(exeDir)) secrets.Add(new KeyValuePair<string, string>(exeDir, "<server folder>"));

            var info = new StringBuilder();
            info.Append("Conjunction ").Append(Updater.Current).Append(" (dedicated server)").Append(", protocol ").Append((int)Protocol.Version).Append('\n');
            info.Append("OS: ").Append(RuntimeInformation.OSDescription).Append(" (").Append(Updater.Rid).Append("), .NET ").Append(Environment.Version).Append('\n');
            info.Append("Release build: ").Append(Updater.SingleFile ? "yes" : "no (built from source)").Append('\n');
            info.Append("Settings: GameMode=").Append(c.GameMode).Append(", MaxPlayers=").Append(c.MaxPlayers).Append(", PartsCheck=").Append(c.PartsCheck)
                .Append(", BackupMinutes=").Append(c.BackupMinutes).Append(", JoinPasswordSet=").Append(string.IsNullOrEmpty(c.Password) ? "no" : "yes")
                .Append(", AdminPage=").Append(IsLoopback(c.AdminBind) ? "this machine only" : "private network").Append('\n');
            info.Append("\nStatus:\n").Append(JsonSerializer.Serialize(_host.AdminStatus(), new JsonSerializerOptions { WriteIndented = true })).Append('\n');

            var log = new StringBuilder();
            string lastError = "";
            foreach (var l in LogSince(0, LogKeep))
            {
                log.Append(l.t).Append("  ").Append(l.text).Append('\n');
                if (Regex.IsMatch(l.text, "error|exception|failed|crash", RegexOptions.IgnoreCase)) lastError = l.text;
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string name = "conjunction-server-report-" + stamp + ".zip";
            string dir = Path.Combine(_host.DataDir, "reports");
            Directory.CreateDirectory(dir);
            using (var fs = File.Create(Path.Combine(dir, name)))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Add(zip, "about.txt", IssueReport.Scrub(info.ToString(), secrets));
                Add(zip, "server-log.txt", IssueReport.Scrub(log.ToString(), secrets));
                Add(zip, "README.txt", "Made by the Conjunction server's admin page for a bug report. Player names, addresses, host names, paths and passwords were removed.\n");
            }
            // keep the newest 10
            var old = new List<string>(Directory.GetFiles(dir, "conjunction-server-report-*.zip"));
            old.Sort(StringComparer.Ordinal);
            for (int i = 0; i < old.Count - 10; i++) try { File.Delete(old[i]); } catch (Exception) { }

            string summary = (what ?? "").Trim();
            if (summary.Length > 500) summary = summary.Substring(0, 500);
            string body = (summary.Length > 0 ? summary + "\n\n" : "") + (lastError.Length > 0 ? "Last error in the server log: " + IssueReport.Scrub(lastError, secrets) : "");
            if (body.Length == 0) body = "Describe what happened here.";
            string title = summary.Length > 0 ? (summary.Length > 80 ? summary.Substring(0, 80) : summary) : "Server: ";
            _host.Log("Web admin: issue report saved as reports/" + name);
            return new
            {
                file = name,
                download = "/api/report/download?file=" + name,
                issueUrl = IssueReport.NewIssueUrl(title, "Server", Updater.Current, body, "", name),
                issuesUrl = Updater.RepoUrl + "/issues",
            };
        }

        private static void Add(ZipArchive zip, string name, string text)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = e.Open()) { var bytes = Encoding.UTF8.GetBytes(text); s.Write(bytes, 0, bytes.Length); }
        }
    }
}
