using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Conjunction.Shared;

namespace Conjunction
{
    /// <summary>
    /// What an EVA kerbal looks like, not only where it is. A kerbal simulated on another PC is a packed puppet here, where KSP's
    /// KerbalEVA would keep playing its own idle animation (2026-12-07: a kerbal climbing a ladder on its simulator showed
    /// "Idle (Floating)" everywhere else). The simulating PC sends, with each state of a kerbal: helmet, neck ring, lamp and
    /// jetpack, its FSM state's name, and every playing clip of every Animation on the kerbal (name, time, weight, speed).
    /// Every other PC plays the same clips on its copy and keeps KerbalEVA's own logic off it. Clips are read generically, so a
    /// mod that animates kerbals with ordinary Animation clips comes along.
    /// Also: a kerbal handed between PCs (simulator takes over, or hands back) loses KerbalEVA's ladder grab, because the FSM on
    /// the new machine did not see it. When the last pose said "on a ladder", the new machine grabs again (Regrab).
    /// </summary>
    public static class KerbalPose
    {
        public static BubbleSync Bubble;
        private const byte Lamp = 1, Jetpack = 2, Helmet = 4, Neck = 8;
        private const int MaxStates = 6;

        // ---------------------------------------------------------------- sending

        private static readonly MemoryStream _buf = new MemoryStream(256);
        private static readonly List<Animation> _anims = new List<Animation>();

        public static void Put(Vessel a, ref VesselState st)
        {
            if (!a.isEVA || !a.loaded || a.rootPart == null) return;
            var k = a.rootPart.FindModuleImplementing<KerbalEVA>();
            if (k == null) return;
            _buf.SetLength(0);
            var w = new BinaryWriter(_buf);
            var pcm = a.rootPart.protoModuleCrew.Count > 0 ? a.rootPart.protoModuleCrew[0] : null;
            byte flags = 0;
            if (k.lampOn) flags |= Lamp;
            if (k.JetpackDeployed) flags |= Jetpack;
            if (pcm != null ? pcm.hasHelmetOn : k.helmetTransform != null && k.helmetTransform.gameObject.activeSelf) flags |= Helmet;
            if (pcm != null ? pcm.hasNeckRingOn : k.neckRingTransform != null && k.neckRingTransform.gameObject.activeSelf) flags |= Neck;
            w.Write(flags);
            Str(w, k.fsm != null && k.fsm.CurrentState != null ? k.fsm.CurrentState.name : "");
            Anims(a.rootPart);
            int at = (int)_buf.Position; w.Write((byte)0); byte comps = 0;
            for (int i = 0; i < _anims.Count && i < 32; i++)
            {
                var an = _anims[i]; if (an == null || !an.isPlaying) continue;
                long head = _buf.Position; w.Write((byte)i); w.Write((byte)0); byte n = 0;
                foreach (AnimationState s in an)
                {
                    if (!s.enabled || s.weight < 0.01f || n >= MaxStates) continue;
                    Str(w, s.name); w.Write(s.time); w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(s.weight * 255f), 0, 255)); w.Write(s.speed);
                    n++;
                }
                if (n == 0) { _buf.SetLength(head); _buf.Position = head; continue; }
                long end = _buf.Position; _buf.Position = head + 1; w.Write(n); _buf.Position = end;
                comps++;
                if (_buf.Length > VesselState.MaxKerbal - 64) break;
            }
            long last = _buf.Position; _buf.Position = at; w.Write(comps); _buf.Position = last;
            if (_buf.Length > VesselState.MaxKerbal) return;
            st.Kerbal = _buf.ToArray(); st.Flags |= VesselState.FlagKerbal;
        }

        private static void Str(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s ?? "");
            int n = Math.Min(b.Length, 60); w.Write((byte)n); w.Write(b, 0, n);
        }

        private static void Anims(Part p)
        {
            _anims.Clear();
            p.GetComponentsInChildren(true, _anims); // same prefab, same order on every PC
        }

        // ---------------------------------------------------------------- showing

        private sealed class Shown { public float Seen, First = Time.realtimeSinceStartup; public string Fsm = ""; }
        private static readonly Dictionary<Guid, Shown> _shown = new Dictionary<Guid, Shown>();

        /// <summary>The FSM state the simulating PC last reported for this kerbal ("" when none).</summary>
        public static string LastFsm(Guid id) { Shown s; return _shown.TryGetValue(id, out s) ? s.Fsm : ""; }

        /// <summary>Play the simulator's pose on a copy that is not simulated here. elapsed: seconds since the state was sampled.</summary>
        public static void Show(Vessel v, VesselState st, double elapsed)
        {
            if (!v.isEVA || !v.loaded || v.rootPart == null || st.Kerbal == null || (st.Flags & VesselState.FlagKerbal) == 0) return;
            var k = v.rootPart.FindModuleImplementing<KerbalEVA>();
            if (k == null) return;
            Shown sh; if (!_shown.TryGetValue(v.id, out sh)) { sh = new Shown(); _shown[v.id] = sh; }
            sh.Seen = Time.realtimeSinceStartup;
            float dt = (float)Math.Max(0, Math.Min(elapsed, 1.0));
            try
            {
                var r = new BinaryReader(new MemoryStream(st.Kerbal, false));
                byte flags = r.ReadByte();
                sh.Fsm = RStr(r);
                Equip(k, flags);
                Anims(v.rootPart);
                int comps = r.ReadByte();
                var used = new HashSet<Animation>();
                for (int c = 0; c < comps; c++)
                {
                    int idx = r.ReadByte(), n = r.ReadByte();
                    var an = idx < _anims.Count ? _anims[idx] : null;
                    if (an != null && !used.Contains(an)) { used.Add(an); foreach (AnimationState s in an) s.weight = 0f; }
                    for (int i = 0; i < n; i++)
                    {
                        string name = RStr(r); float time = r.ReadSingle(); float weight = r.ReadByte() / 255f; float speed = r.ReadSingle();
                        if (an == null) continue;
                        var s = an[name];
                        if (s == null) continue; // a clip this PC does not have (a mod only they run)
                        s.enabled = true; s.weight = weight; s.speed = speed; s.time = time + dt * speed;
                    }
                }
                // Clips no longer playing on the simulator stop here too.
                for (int i = 0; i < _anims.Count; i++)
                {
                    var an = _anims[i]; if (an == null || used.Contains(an)) continue;
                    foreach (AnimationState s in an) if (s.enabled) { s.enabled = false; s.weight = 0f; }
                }
            }
            catch (EndOfStreamException) { }
        }

        /// <summary>Diagnostics (test harness): the pose shown here and the strongest playing clip.</summary>
        public static string Describe(Vessel v)
        {
            string best = "-"; float w = 0f;
            Anims(v.rootPart);
            for (int i = 0; i < _anims.Count; i++) { var an = _anims[i]; if (an == null) continue; foreach (AnimationState s in an) if (s.enabled && s.weight > w) { w = s.weight; best = s.name; } }
            var k = v.rootPart.FindModuleImplementing<KerbalEVA>();
            return " shown=" + (LastFsm(v.id) == "" ? "-" : LastFsm(v.id).Replace(' ', '_')) + " clip=" + best + " lamp=" + (k != null && k.lampOn) + " helmet=" + (k != null && k.helmetTransform != null && k.helmetTransform.gameObject.activeSelf);
        }

        private static string RStr(BinaryReader r) { int n = r.ReadByte(); return Encoding.UTF8.GetString(r.ReadBytes(n)); }

        private static readonly System.Reflection.MethodInfo _toggleJetpack = AccessTools.Method(typeof(KerbalEVA), "ToggleJetpack", new[] { typeof(bool) });

        private static void Equip(KerbalEVA k, byte flags)
        {
            bool lamp = (flags & Lamp) != 0, pack = (flags & Jetpack) != 0, helmet = (flags & Helmet) != 0, neck = (flags & Neck) != 0;
            if (k.lampOn != lamp) k.ToggleLamp();
            if (k.JetpackDeployed != pack)
            {
                if (_toggleJetpack != null) _toggleJetpack.Invoke(k, new object[] { pack }); else k.ToggleJetpack();
            }
            bool hasHelmet = k.helmetTransform != null && k.helmetTransform.gameObject.activeSelf;
            bool hasNeck = k.neckRingTransform != null && k.neckRingTransform.gameObject.activeSelf;
            if ((k.helmetTransform != null && hasHelmet != helmet) || (k.neckRingTransform != null && hasNeck != neck))
                k.ToggleHelmetAndNeckRing(helmet, neck, false, true); // display only: the kerbal's own record stays with its simulator
        }

        // ---------------------------------------------------------------- KerbalEVA off on shown copies

        public static void Hook(Harmony h)
        {
            var t = typeof(KerbalPose);
            foreach (var m in new[] { "Update", "FixedUpdate", "LateUpdate" })
                h.Patch(AccessTools.Method(typeof(KerbalEVA), m), prefix: new HarmonyMethod(t, nameof(Shut)) { priority = Priority.First });
            h.Patch(AccessTools.Method(typeof(Krakensbane), "FixedUpdate"), prefix: new HarmonyMethod(t, nameof(KrakensbanePrefix)));
        }

        /// <summary>A packed copy whose pose comes from another PC: KerbalEVA would only fight the pose with its own animations.</summary>
        private static bool Shut(KerbalEVA __instance)
        {
            var v = __instance.vessel;
            if (v == null || !v.packed || Bubble == null) return true;
            Shown sh;
            if (!_shown.TryGetValue(v.id, out sh) || Time.realtimeSinceStartup - sh.Seen > 2f) return true; // no pose (an older client): KSP as before
            return !Bubble.SimulatedElsewhere(v);
        }

        // ---------------------------------------------------------------- Krakensbane while my vessel is followed

        /// <summary>
        /// While my vessel follows another PC's simulation it is packed, and Krakensbane would take a packed active vessel's
        /// velocity as "excess" and strip it from every physical vessel here (Vessel.ChangeWorldVelocity(-excess)). Normally
        /// nothing else here is physical then; but out of a hatch right after boarding, my own ship was still simulated here and
        /// lost its orbital speed (0.3 m/s left), fell out of its orbit, was put on an escape trajectory and removed
        /// (2026-12-07, scenario-eva FAST). While followed: the velocity frame is reset once (stock Zero() gives the frame
        /// velocity back to every physical vessel) and Krakensbane stays off.
        /// </summary>
        private static bool KrakensbanePrefix(Krakensbane __instance)
        {
            var a = FlightGlobals.ActiveVessel;
            if (a == null || !a.packed || Bubble == null || !Bubble.Following) return true;
            if (!Krakensbane.GetFrameVelocity().IsZero())
            {
                Debug.Log("[Conjunction] My vessel is followed: Krakensbane frame (" + Krakensbane.GetFrameVelocity().magnitude.ToString("F0") + " m/s) reset and held off");
                Krakensbane.ResetVelocityFrame(true);
                if (!Krakensbane.GetFrameVelocity().IsZero()) Krakensbane.ResetVelocityFrame(false);
            }
            return false;
        }

        // ---------------------------------------------------------------- ladder after a hand-over

        private sealed class Grab { public Vessel V; public float Until; public int Tries, Unpacked; }
        private static readonly List<Grab> _grabs = new List<Grab>();
        private static readonly AccessTools.FieldRef<KerbalEVA, List<Collider>> _triggers = FieldOrNull("currentLadderTriggers");

        private static AccessTools.FieldRef<KerbalEVA, List<Collider>> FieldOrNull(string name)
        {
            try { return AccessTools.FieldRefAccess<KerbalEVA, List<Collider>>(name); } catch (Exception) { return null; }
        }

        private static readonly AccessTools.FieldRef<KerbalEVA, Part> _ladderPart = PartRefOrNull("_currentLadderPart");
        private static AccessTools.FieldRef<KerbalEVA, Part> PartRefOrNull(string name)
        {
            try { return AccessTools.FieldRefAccess<KerbalEVA, Part>(name); } catch (Exception) { return null; }
        }

        /// <summary>Kerbal v has just left a hatch and KSP has not finished setting it up (stock grabs the hatch ladder then).</summary>
        public static bool Settling(Vessel v)
        {
            if (v == null || !v.isEVA || !v.loaded || v.rootPart == null) return false;
            var k = v.rootPart.FindModuleImplementing<KerbalEVA>();
            return k != null && (!k.Ready || k.fsm == null || k.fsm.CurrentState == null);
        }

        /// <summary>The vessel whose ladder kerbal v is on (null when not on a ladder).</summary>
        public static Vessel LadderVessel(Vessel v)
        {
            if (v == null || !v.loaded || v.rootPart == null) return null;
            var k = v.rootPart.FindModuleImplementing<KerbalEVA>();
            if (k == null || k.fsm == null || k.fsm.CurrentState == null || !k.fsm.CurrentState.name.StartsWith("Ladder", StringComparison.Ordinal)) return null;
            var p = _ladderPart != null ? _ladderPart(k) : null;
            return p != null ? p.vessel : null;
        }

        /// <summary>This machine just started simulating kerbal v. If its previous machine last had it on a ladder, grab again.</summary>
        public static void Regrab(Vessel v, string lastFsm)
        {
            if (v == null || !v.isEVA) return;
            // A kerbal handed over within seconds of leaving the hatch had not grabbed yet: stock grabs on start
            // (autoGrabLadderOnStart), which the handed-over copy never runs (2026-12-07: re-EVA 1 s after boarding, left floating).
            Shown sh; var k = v.rootPart != null ? v.rootPart.FindModuleImplementing<KerbalEVA>() : null;
            bool fresh = _shown.TryGetValue(v.id, out sh) && Time.realtimeSinceStartup - sh.First < 5f && k != null && k.autoGrabLadderOnStart;
            if (fresh && (string.IsNullOrEmpty(lastFsm) || lastFsm.StartsWith("Idle", StringComparison.Ordinal))) lastFsm = "Ladder (start)";
            if (string.IsNullOrEmpty(lastFsm) || !lastFsm.StartsWith("Ladder", StringComparison.Ordinal)) return;
            _grabs.RemoveAll(g => g.V == v);
            _grabs.Add(new Grab { V = v, Until = Time.realtimeSinceStartup + 15f });
            Debug.Log("[Conjunction] " + v.vesselName + " was on a ladder (" + lastFsm + "): grabbing it again here");
        }

        /// <summary>Once per physics step.</summary>
        public static void Tick()
        {
            for (int i = _grabs.Count - 1; i >= 0; i--)
            {
                var g = _grabs[i];
                if (g.V == null || !g.V.loaded || Time.realtimeSinceStartup > g.Until) { if (g.V != null) { var gk = g.V.loaded && g.V.rootPart != null ? g.V.rootPart.FindModuleImplementing<KerbalEVA>() : null; var gt = gk != null && _triggers != null ? _triggers(gk) : null; Debug.LogWarning("[Conjunction] " + g.V.vesselName + ": no ladder to grab again after " + g.Tries + " tries (packed=" + g.V.packed + " unpackedSteps=" + g.Unpacked + " triggers=" + (gt != null ? gt.Count.ToString() : "?") + " fsm=" + (gk != null && gk.fsm != null && gk.fsm.CurrentState != null ? gk.fsm.CurrentState.name : "-") + ")"); } _grabs.RemoveAt(i); continue; }
                if (g.V.packed) continue;
                g.Unpacked++;
                var k = g.V.rootPart != null ? g.V.rootPart.FindModuleImplementing<KerbalEVA>() : null;
                if (k == null || k.fsm == null || k.fsm.CurrentState == null) continue;
                if (k.fsm.CurrentState.name.StartsWith("Ladder", StringComparison.Ordinal)) { Debug.Log("[Conjunction] " + g.V.vesselName + " holds the ladder again (" + k.fsm.CurrentState.name + ")"); _grabs.RemoveAt(i); continue; }
                var tr = _triggers != null ? _triggers(k) : null;
                if (tr == null || tr.Count == 0) continue; // its ladder trigger is seen a few physics steps after unpacking
                g.Tries++;
                k.fsm.RunEvent(k.On_ladderGrabStart);
            }
        }
    }
}
