using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Compiled into the KSP plugin, the server, and (as a linked file) the launcher. No Unity or KSP types here.
namespace Conjunction.Shared
{
    /// <summary>
    /// A player's identity: an Ed25519 key pair. The public key IS the player on every server; the name is a label.
    /// Kept in the user profile, outside any KSP install, so reinstalling or copying KSP never loses or leaks it:
    ///   Windows  %APPDATA%\Conjunction\identity.cjid
    ///   Linux    $XDG_CONFIG_HOME/conjunction/identity.cjid (default ~/.config/conjunction)
    ///   macOS    ~/Library/Application Support/Conjunction/identity.cjid
    /// A test profile (-conj-profile N) uses identity-N.cjid, so two game instances on one PC are two players.
    /// </summary>
    public sealed class PlayerIdentity
    {
        public const string Warning = "Never share this file. Anyone with it can play as you.";
        public const int Pbkdf2Iterations = 310000;

        public byte[] PublicKey { get; private set; }
        private byte[] _seed;
        /// <summary>The random token of Conjunction 0.10 and older (protocol 15), kept only to move an old server record to this key.</summary>
        public string LegacySecret = "";
        /// <summary>The player has been told to back the file up (first-run reminder done).</summary>
        public bool BackupReminded;
        public DateTime CreatedUtc;
        public string Path { get; private set; } = "";

        public string Fingerprint => Crypto.Fingerprint(PublicKey);
        /// <summary>For anything a player sees in game or in KSP.log: enough to tell two identities apart, nothing more.</summary>
        public string ShortFingerprint => Fingerprint.Substring(0, 9) + "...";
        /// <summary>The server keeps its own identity in this format; it needs the raw private key to sign key exchanges.</summary>
        public byte[] ExportSeedForServer() { return (byte[])_seed.Clone(); }
        public byte[] Sign(byte[] msg) { return Crypto.EdSign(_seed, msg); }

        public static PlayerIdentity Create()
        {
            var seed = Crypto.RandomBytes(32);
            return new PlayerIdentity { _seed = seed, PublicKey = Crypto.EdPublicKey(seed), CreatedUtc = DateTime.UtcNow };
        }

        // ---------------------------------------------------------------- where it lives

        /// <summary>The folder for identity and known server keys. Override with CONJUNCTION_HOME (tests, portable installs).</summary>
        public static string Folder()
        {
            string over = UserData.Override();
            if (over != null) return over;
            string home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            var os = IsWindows ? UserData.OS.Windows : IsMac ? UserData.OS.Mac : UserData.OS.Linux;
            return UserData.BaseFor(os, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), home, Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));
        }

        /// <summary>Where Export writes backups and where Import looks for a file. Shown in game only as folder names, never as paths.</summary>
        public static string ExportFolder() { return System.IO.Path.Combine(Folder(), "exports"); }
        public static string ImportFolder() { return System.IO.Path.Combine(Folder(), "import"); }

        public static string FileFor(string profile)
        {
            string name = string.IsNullOrEmpty(profile) ? "identity.cjid" : "identity-" + SafeProfile(profile) + ".cjid";
            return System.IO.Path.Combine(Folder(), name);
        }

        internal static string SafeProfile(string p)
        {
            var sb = new StringBuilder();
            foreach (char c in p) if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            return sb.Length == 0 ? "x" : sb.ToString();
        }

        private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;
        private static bool IsMac => Environment.OSVersion.Platform == PlatformID.MacOSX || (Environment.OSVersion.Platform == PlatformID.Unix && Directory.Exists("/System/Library/CoreServices") && Directory.Exists("/Applications"));

        /// <summary>Load the identity for this profile, or make and save a new one. created = true the first time.</summary>
        public static PlayerIdentity LoadOrCreate(string profile, out bool created)
        {
            string path = FileFor(profile);
            created = false;
            if (File.Exists(path))
            {
                string err; var id = Parse(File.ReadAllText(path, Encoding.UTF8), null, out err);
                if (id == null) throw new InvalidDataException("Your identity file " + path + " could not be read (" + err + "). It was not changed. Restore it from your backup or move it away to make a new identity.");
                id.Path = path;
                return id;
            }
            var fresh = Create(); fresh.Path = path; fresh.Save();
            created = true;
            return fresh;
        }

        public void Save()
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            string tmp = Path + ".tmp";
            File.WriteAllText(tmp, Serialize(null), new UTF8Encoding(false));
            RestrictToOwner(tmp);
            if (File.Exists(Path)) File.Delete(Path);
            File.Move(tmp, Path);
        }

        // ---------------------------------------------------------------- file format

        /// <summary>Text, one "key = value" per line. With a password, the private key is sealed (PBKDF2-SHA256 + ChaCha20-Poly1305).</summary>
        public string Serialize(string password)
        {
            var sb = new StringBuilder();
            sb.Append("# Conjunction player identity. ").Append(Warning).Append('\n');
            sb.Append("# Public fingerprint: ").Append(Fingerprint).Append('\n');
            sb.Append("format = 1\n");
            sb.Append("public = ").Append(Convert.ToBase64String(PublicKey)).Append('\n');
            sb.Append("created = ").Append(CreatedUtc.ToString("o")).Append('\n');
            if (string.IsNullOrEmpty(password))
            {
                sb.Append("private = ").Append(Convert.ToBase64String(_seed)).Append('\n');
                if (!string.IsNullOrEmpty(LegacySecret)) sb.Append("legacy = ").Append(LegacySecret).Append('\n');
                if (BackupReminded) sb.Append("reminded = 1\n");
            }
            else
            {
                byte[] salt = Crypto.RandomBytes(16), nonce = Crypto.RandomBytes(12);
                byte[] key = Crypto.Pbkdf2(Crypto.Utf8(password), salt, Pbkdf2Iterations, 32);
                sb.Append("kdf = pbkdf2-sha256\n");
                sb.Append("iterations = ").Append(Pbkdf2Iterations).Append('\n');
                sb.Append("salt = ").Append(Convert.ToBase64String(salt)).Append('\n');
                sb.Append("nonce = ").Append(Convert.ToBase64String(nonce)).Append('\n');
                sb.Append("sealed = ").Append(Convert.ToBase64String(Crypto.Seal(key, nonce, _seed, PublicKey))).Append('\n');
            }
            return sb.ToString();
        }

        public static bool NeedsPassword(string text) { return text != null && text.Contains("sealed ="); }

        /// <summary>Null and a reason when the text is not a valid identity (or the password is wrong). Never throws.</summary>
        public static PlayerIdentity Parse(string text, string password, out string error)
        {
            error = null;
            try
            {
                if (text == null || text.Length > 8192) { error = "not an identity file"; return null; }
                var v = new Dictionary<string, string>();
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0) v[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                string s;
                if (!v.TryGetValue("format", out s) || s != "1") { error = "not an identity file (or a newer format)"; return null; }
                if (!v.TryGetValue("public", out s)) { error = "no public key"; return null; }
                var pub = Convert.FromBase64String(s);
                byte[] seed;
                if (v.TryGetValue("sealed", out s))
                {
                    if (string.IsNullOrEmpty(password)) { error = "this file is protected by a password"; return null; }
                    int it; if (!int.TryParse(Get(v, "iterations"), out it) || it < 10000 || it > 10000000) { error = "bad iteration count"; return null; }
                    var key = Crypto.Pbkdf2(Crypto.Utf8(password), Convert.FromBase64String(Get(v, "salt")), it, 32);
                    seed = Crypto.Open(key, Convert.FromBase64String(Get(v, "nonce")), Convert.FromBase64String(s), pub);
                    if (seed == null) { error = "wrong password, or the file was changed"; return null; }
                }
                else if (v.TryGetValue("private", out s)) seed = Convert.FromBase64String(s);
                else { error = "no private key"; return null; }
                if (seed.Length != 32 || pub.Length != 32) { error = "bad key length"; return null; }
                if (!Crypto.FixedTimeEquals(Crypto.EdPublicKey(seed), pub)) { error = "the private key does not match the public key"; return null; }
                var id = new PlayerIdentity { _seed = seed, PublicKey = pub, LegacySecret = Get(v, "legacy"), BackupReminded = Get(v, "reminded") == "1" };
                DateTime c; id.CreatedUtc = DateTime.TryParse(Get(v, "created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out c) ? c : DateTime.UtcNow;
                return id;
            }
            catch (Exception e) { error = "unreadable (" + e.GetType().Name + ")"; return null; }
        }

        private static string Get(Dictionary<string, string> v, string k) { string s; return v.TryGetValue(k, out s) ? s : ""; }

        /// <summary>Write a copy elsewhere (backup). password null/empty = unprotected copy.</summary>
        public void Export(string path, string password)
        {
            File.WriteAllText(path, Serialize(password), new UTF8Encoding(false));
            RestrictToOwner(path);
        }

        /// <summary>Replace this profile's identity with the one in a file. The old file is kept as identity-replaced-*.cjid.</summary>
        public static PlayerIdentity Import(string sourcePath, string password, string profile, out string error)
        {
            error = null;
            var info = new FileInfo(sourcePath);
            if (!info.Exists || info.Length > 8192) { error = "not an identity file"; return null; }
            var id = Parse(File.ReadAllText(sourcePath, Encoding.UTF8), password, out error);
            if (id == null) return null;
            id.Path = FileFor(profile);
            if (File.Exists(id.Path))
            {
                string keep = System.IO.Path.Combine(Folder(), "identity-replaced-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".cjid");
                File.Copy(id.Path, keep);
            }
            id.BackupReminded = true; // they had a copy: that is the backup
            id.Save();
            return id;
        }

        // ---------------------------------------------------------------- file permissions

        [DllImport("libc", EntryPoint = "chmod", SetLastError = true)]
        private static extern int chmod(string path, int mode);

        /// <summary>Owner-only on Linux and macOS (0600). On Windows the profile folder is already private to the user.</summary>
        public static void RestrictToOwner(string path)
        {
            if (IsWindows) return;
            try { chmod(path, 0x180); } catch (Exception) { } // 0600; best effort (no libc symbol: leave as is)
        }
    }

    /// <summary>
    /// Trust on first use for server identities: the first time this player connects to host:port the server's key is
    /// remembered; a different key later is refused with a warning (someone in between, or the host reinstalled).
    /// File: known_servers.txt beside the identity, lines "host:port key-base64".
    /// </summary>
    public sealed class KnownServers
    {
        private readonly Dictionary<string, string> _keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly string _path;

        public KnownServers(string path) { _path = path; Load(); }
        public static KnownServers ForProfile(string profile)
        {
            string name = string.IsNullOrEmpty(profile) ? "known_servers.txt" : "known_servers-" + PlayerIdentity.SafeProfile(profile) + ".txt";
            return new KnownServers(System.IO.Path.Combine(PlayerIdentity.Folder(), name));
        }

        public static string Key(string host, int port) { return (host ?? "").Trim().ToLowerInvariant() + ":" + port; }

        public enum Result { New, Same, Changed }

        public Result Check(string host, int port, byte[] serverId)
        {
            string k = Key(host, port), b = Convert.ToBase64String(serverId), have;
            lock (_keys)
            {
                if (!_keys.TryGetValue(k, out have)) return Result.New;
                return have == b ? Result.Same : Result.Changed;
            }
        }

        public void Remember(string host, int port, byte[] serverId) { lock (_keys) _keys[Key(host, port)] = Convert.ToBase64String(serverId); Save(); }
        public bool Forget(string host, int port) { bool r; lock (_keys) r = _keys.Remove(Key(host, port)); if (r) Save(); return r; }
        public string FingerprintOf(string host, int port)
        {
            string have; lock (_keys) if (!_keys.TryGetValue(Key(host, port), out have)) return "";
            try { return Crypto.Fingerprint(Convert.FromBase64String(have)); } catch (Exception) { return ""; }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(_path)) return;
                foreach (var raw in File.ReadAllLines(_path, Encoding.UTF8))
                {
                    var line = raw.Trim(); if (line.Length == 0 || line[0] == '#') continue;
                    int sp = line.LastIndexOf(' '); if (sp <= 0) continue;
                    _keys[line.Substring(0, sp).Trim()] = line.Substring(sp + 1).Trim();
                }
            }
            catch (Exception) { }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path));
                var sb = new StringBuilder("# Conjunction: server identities seen before (host:port key). Delete a line to trust a server's new key.\n");
                lock (_keys) foreach (var kv in _keys) sb.Append(kv.Key).Append(' ').Append(kv.Value).Append('\n');
                File.WriteAllText(_path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }
}
