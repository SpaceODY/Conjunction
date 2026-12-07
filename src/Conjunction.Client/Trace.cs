using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Opt-in detailed trace for bug reports (playtest 2026-12-07: a ship seen 30 km off during a control swap left no
    /// trace in any log). While on: every step, changes of pilot / simulator / custodian per ship, active-ship switches and
    /// position jumps over JumpMetres (relative to my active ship, loaded or not, so map copies count); once a second, one
    /// line per ship within Near metres (or with an owner other than me nearby) and the controls of a ship I fly as a
    /// guest or simulate for someone. Kept in memory (last MaxLines) and appended to trace.log; the report zip takes it.
    /// </summary>
    public static class Trace
    {
        public static bool On;
        /// <summary>Also recording because the player sends opt-in diagnostics to an official server (Diagnostics.cs).</summary>
        public static bool ForDiagnostics;
        public static bool Active => On || ForDiagnostics;
        /// <summary>Dev only (environment CONJUNCTION_TRACE_DENSE=1): a P line every physics step with the body-fixed position
        /// of my active vessel and every loaded ship near it, so two games' traces can be compared to the centimetre.</summary>
        public static readonly bool Dense = System.Environment.GetEnvironmentVariable("CONJUNCTION_TRACE_DENSE") == "1";
        /// <summary>Lines recorded since KSP started (the ring keeps the last MaxLines of them).</summary>
        public static long Total;
        public static string FileName = "trace.log"; // per profile, set by the window (test slots share one folder)
        public const int MaxLines = 40000;
        public const double JumpMetres = 100, Near = 30000;
        private const long FileCap = 16L * 1024 * 1024;

        private static readonly Queue<string> _ring = new Queue<string>();
        private static readonly List<string> _pending = new List<string>();
        private static readonly Dictionary<Guid, string> _roles = new Dictionary<Guid, string>();
        private static readonly Dictionary<Guid, Vector3d> _rel = new Dictionary<Guid, Vector3d>();
        private static readonly Dictionary<Guid, int> _sent = new Dictionary<Guid, int>();
        private static readonly Dictionary<Guid, int> _rxLast = new Dictionary<Guid, int>();
        private static readonly HashSet<Guid> _seen = new HashSet<Guid>();
        private static readonly List<Guid> _gone = new List<Guid>();
        private static Guid _active;
        private static double _lastUt = double.NaN;
        private static float _nextSecond, _nextFlush;

        public static void Line(string s)
        {
            if (!Active) return;
            string l = DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + s;
            _ring.Enqueue(l); while (_ring.Count > MaxLines) _ring.Dequeue();
            _pending.Add(l); Total++;
        }

        /// <summary>Lines recorded after seq (a Total value), oldest first; seq moves to Total. Lines already pushed out of
        /// the ring are skipped.</summary>
        public static List<string> Since(ref long seq)
        {
            var list = new List<string>();
            long first = Total - _ring.Count, i = first;
            foreach (var l in _ring) { if (i >= seq) list.Add(l); i++; }
            seq = Total;
            return list;
        }

        public static void Sent(Guid id) { if (!Active) return; int n; _sent.TryGetValue(id, out n); _sent[id] = n + 1; }

        public static string Dump()
        {
            if (_ring.Count == 0) return Active ? "(trace on, nothing recorded yet)" : "(detailed trace was off; turn it on under Options to include one)";
            var sb = new StringBuilder();
            foreach (var l in _ring) sb.AppendLine(l);
            return sb.ToString();
        }

        public static void Reset() { _roles.Clear(); _rel.Clear(); _sent.Clear(); _rxLast.Clear(); _active = Guid.Empty; _lastUt = double.NaN; }

        static string Id(Guid g) { return g.ToString("N").Substring(0, 8); }
        static string Name(Vessel v) { return Id(v.id) + " '" + v.vesselName + "'"; }

        /// <summary>From BubbleSync.Step, once per physics step.</summary>
        public static void Step(ClientSession s, Vessel active, double ut, bool following, bool guest)
        {
            if (!Active || active == null) return;
            float now = Time.realtimeSinceStartup;
            if (active.id != _active) { Line("ACTIVE " + Name(active) + " (was " + (_active == Guid.Empty ? "none" : Id(_active)) + ")"); _active = active.id; _rel.Clear(); }
            double dt = double.IsNaN(_lastUt) ? 0 : ut - _lastUt;
            if (dt < 0 || dt > 5) { if (!double.IsNaN(_lastUt)) Line("UT " + _lastUt.ToString("F2") + " -> " + ut.ToString("F2")); _rel.Clear(); dt = 0; }
            _lastUt = ut;
            Vector3d ap = Pos(active), av = active.obt_velocity;
            if (Dense)
            {
                var sb = new System.Text.StringBuilder("P ut=" + ut.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " kb=" + Krakensbane.GetFrameVelocity().magnitude.ToString("F0") + " " + Id(active.id) + "=" + Lla(active));
                var ld = FlightGlobals.VesselsLoaded;
                for (int i = 0; i < ld.Count; i++) if (ld[i] != active && ld[i].mainBody == active.mainBody && (Pos(ld[i]) - ap).sqrMagnitude < 25e6) sb.Append(" " + Id(ld[i].id) + "=" + Lla(ld[i]));
                Line(sb.ToString());
            }
            bool second = now >= _nextSecond;
            if (second)
            {
                _nextSecond = now + 1f;
                Line("T ut=" + ut.ToString("F2") + " active=" + Id(active.id) + " following=" + following + " guest=" + guest + " warp=" + TimeWarp.CurrentRate.ToString("F1") + " scale=" + Time.timeScale.ToString("F2") + " map=" + MapView.MapIsEnabled);
            }
            _seen.Clear();
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || v.mainBody != active.mainBody) continue;
                Vector3d rel = Pos(v) - ap;
                double d = rel.magnitude;
                int pilot = s.ControllerOf(v.id), sim = s.DelegateOf(v.id), cust = s.CustodianOf(v.id);
                bool someone = pilot != 0 || sim != 0 || cust != 0;
                if (d > Near && v != active) { _rel.Remove(v.id); continue; }
                if (!someone && v != active) continue;
                _seen.Add(v.id);
                string roles = pilot + "/" + sim + "/" + cust;
                string old;
                if (!_roles.TryGetValue(v.id, out old) || old != roles) { Line("ROLES " + Name(v) + " pilot/sim/custodian " + (old ?? "-") + " -> " + roles + " d=" + d.ToString("F0")); _roles[v.id] = roles; }
                Vector3d rv = v.obt_velocity - av;
                Vector3d last;
                if (v != active && dt > 0 && _rel.TryGetValue(v.id, out last))
                {
                    double jump = (rel - (last + rv * dt)).magnitude;
                    if (jump > JumpMetres) Line("JUMP " + Name(v) + " " + jump.ToString("F0") + " m in one step, d " + last.magnitude.ToString("F0") + " -> " + d.ToString("F0") + " loaded=" + v.loaded + " packed=" + v.packed + " roles=" + roles);
                }
                _rel[v.id] = rel;
                if (!second) continue;
                ReceivedState rs; int rx = 0, cnt; double age = -1;
                if (s.States.TryGetValue(v.id, out rs)) { int prev; rx = _rxLast.TryGetValue(v.id, out prev) ? rs.Count - prev : 0; _rxLast[v.id] = rs.Count; age = ut - rs.State.UT; }
                int tx = _sent.TryGetValue(v.id, out cnt) ? cnt : 0; _sent[v.id] = 0;
                Vector3d fwd = active.srf_velocity.sqrMagnitude > 1 ? active.srf_velocity.normalized : Vector3d.zero, up = (ap - active.mainBody.position).normalized;
                Line("V " + Name(v) + " d=" + d.ToString("F0") + " rel=" + Fmt(rel)
                    + (v != active && fwd != Vector3d.zero ? " ahead=" + Vector3d.Dot(rel, fwd).ToString("F1") + " above=" + Vector3d.Dot(rel, up).ToString("F1") : "") + " relv=" + rv.magnitude.ToString("F1") + " srf=" + v.srfSpeed.ToString("F1") + " loaded=" + v.loaded + " packed=" + v.packed + " sit=" + v.situation + " lla=" + Lla(v) + " roles=" + roles + " rx=" + rx + " tx=" + tx + (age >= 0 ? " stateAge=" + age.ToString("F2") : ""));
                if (v.loaded && (v == active ? guest || (pilot != 0 && pilot != s.MyId) : sim == s.MyId)) Controls(v);
            }
            if (second)
            {
                _gone.Clear();
                foreach (var id in _roles.Keys) if (!_seen.Contains(id)) _gone.Add(id);
                for (int i = 0; i < _gone.Count; i++) { Line("LEFT " + Id(_gone[i]) + " (out of range or gone)"); _roles.Remove(_gone[i]); _rel.Remove(_gone[i]); _rxLast.Remove(_gone[i]); }
            }
            if (now >= _nextFlush) { _nextFlush = now + 5f; Flush(); }
        }

        static void Controls(Vessel v)
        {
            var c = v.ctrlState;
            Line("CTRL " + Id(v.id) + " thr=" + c.mainThrottle.ToString("F2") + " pyr=" + c.pitch.ToString("F2") + "," + c.yaw.ToString("F2") + "," + c.roll.ToString("F2") + " xyz=" + c.X.ToString("F2") + "," + c.Y.ToString("F2") + "," + c.Z.ToString("F2") + " rcs=" + v.ActionGroups[KSPActionGroup.RCS] + " sas=" + v.ActionGroups[KSPActionGroup.SAS] + (v.Autopilot != null ? " sasMode=" + v.Autopilot.Mode : "")
                + (v == FlightGlobals.ActiveVessel && FlightInputHandler.state != null ? " input=" + FlightInputHandler.state.pitch.ToString("F2") + "," + FlightInputHandler.state.X.ToString("F2") + "," + FlightInputHandler.state.Y.ToString("F2") + "," + FlightInputHandler.state.Z.ToString("F2") + "," + FlightInputHandler.state.mainThrottle.ToString("F2") : ""));
        }

        // Where the ship is drawn: the root part's transform for a loaded ship. GetWorldPos3D of a packed puppet in surface
        // mode comes from an idle orbit, not from where it is drawn (2026-12-07: read 12-45 m off in formation).
        // Body-fixed position of the drawn vessel: two games' lines for one ship can be compared directly (formation bias, 2026-12-07)
        static string Lla(Vessel v)
        {
            var b = v.mainBody; Vector3d p = Pos(v); var ic = System.Globalization.CultureInfo.InvariantCulture;
            return b.GetLatitude(p).ToString("F9", ic) + "," + b.GetLongitude(p).ToString("F9", ic) + "," + b.GetAltitude(p).ToString("F3", ic);
        }

        static Vector3d Pos(Vessel v) { return v.loaded && v.vesselTransform != null ? (Vector3d)v.vesselTransform.position : v.GetWorldPos3D(); }

        static string Fmt(Vector3d p) { return "(" + p.x.ToString("F0") + "," + p.y.ToString("F0") + "," + p.z.ToString("F0") + ")"; }

        public static void Flush()
        {
            if (_pending.Count == 0) return;
            try
            {
                string path = ClientPaths.File(FileName);
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > FileCap) { string old = path + ".old"; if (File.Exists(old)) File.Delete(old); File.Move(path, old); }
                File.AppendAllText(path, string.Join("\n", _pending.ToArray()) + "\n");
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Trace file: " + e.Message); }
            _pending.Clear();
        }
    }
}
