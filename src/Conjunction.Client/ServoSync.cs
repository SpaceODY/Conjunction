using System;
using System.Collections.Generic;
using Conjunction.Shared;
using Expansions.Serenity;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M8 (R7, Breaking Ground): hinges, rotors, pistons on another player's vessel. That vessel is a puppet here: packed,
    /// so its parts are rigid at the pose of the last full update. Its simulator sends, 10 times a second while something
    /// moves (once a second otherwise), the pose of every part carried by a servo (relative to the root part) and of each
    /// servo's moving mesh; here they are put back every frame after KSP has placed the vessel.
    /// </summary>
    public sealed class ServoSync
    {
        private const float SendInterval = 0.1f, IdleInterval = 1f, Smooth = 15f; // smoothing rate, 1/s
        private readonly ClientSession _s;
        private readonly BubbleSync _bubble;
        private readonly Dictionary<Guid, PoseSet> _lastSent = new Dictionary<Guid, PoseSet>();
        private readonly Dictionary<Guid, float> _lastSentAt = new Dictionary<Guid, float>();
        private float _next;
        private readonly List<Vessel> _work = new List<Vessel>();
        public int Sent { get; private set; }
        public int Applied { get; private set; }

        public ServoSync(ClientSession s, BubbleSync bubble) { _s = s; _bubble = bubble; }

        private static bool HasServo(Vessel v) { foreach (var p in v.parts) if (p.FindModuleImplementing<BaseServo>() != null) return true; return false; }

        // ---------------------------------------------------------------- sending (the simulator of the vessel)

        public void Update()
        {
            if (!_s.InUniverse || !HighLogic.LoadedSceneIsFlight || Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + SendInterval;
            try
            {
                _work.Clear(); _work.AddRange(FlightGlobals.VesselsLoaded);
                foreach (var v in _work)
                {
                    if (v == null || v.packed || v.rootPart == null || _bubble.SimulatedElsewhere(v) || !HasServo(v)) continue;
                    var set = Capture(v);
                    PoseSet last; float at;
                    bool moved = !_lastSent.TryGetValue(v.id, out last) || Differs(last, set);
                    if (!moved && _lastSentAt.TryGetValue(v.id, out at) && Time.realtimeSinceStartup - at < IdleInterval) continue;
                    _s.SendPoses(set); _lastSent[v.id] = set; _lastSentAt[v.id] = Time.realtimeSinceStartup; Sent++;
                }
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Servo send: " + e); }
        }

        private static PoseSet Capture(Vessel v)
        {
            var set = new PoseSet { Vessel = v.id, UT = Planetarium.GetUniversalTime() };
            var root = v.rootPart.transform; var seen = new HashSet<uint>();
            var queue = new Queue<Part>();
            foreach (var p in v.parts)
            {
                var servo = p.FindModuleImplementing<BaseServo>(); if (servo == null) continue;
                var mo = servo.MovingObject();
                if (mo != null) set.Poses.Add(Pose(p.flightID, 1, mo.transform.localPosition, mo.transform.localRotation));
                foreach (var c in p.children) queue.Enqueue(c);
            }
            while (queue.Count > 0 && set.Poses.Count < PoseSet.MaxPoses)
            {
                var p = queue.Dequeue(); if (!seen.Add(p.flightID)) continue;
                set.Poses.Add(Pose(p.flightID, 0, root.InverseTransformPoint(p.transform.position), Quaternion.Inverse(root.rotation) * p.transform.rotation));
                foreach (var c in p.children) queue.Enqueue(c);
            }
            return set;
        }

        private static PartPose Pose(uint id, byte kind, Vector3 pos, Quaternion rot)
        { return new PartPose { Part = id, Kind = kind, Px = pos.x, Py = pos.y, Pz = pos.z, Rx = rot.x, Ry = rot.y, Rz = rot.z, Rw = rot.w }; }

        private static bool Differs(PoseSet a, PoseSet b)
        {
            if (a.Poses.Count != b.Poses.Count) return true;
            for (int i = 0; i < a.Poses.Count; i++)
            {
                var x = a.Poses[i]; var y = b.Poses[i];
                if (x.Part != y.Part || x.Kind != y.Kind) return true;
                if ((Pos(x) - Pos(y)).sqrMagnitude > 1e-6f || Quaternion.Angle(Rot(x), Rot(y)) > 0.05f) return true;
            }
            return false;
        }

        private static Vector3 Pos(PartPose p) { return new Vector3(p.Px, p.Py, p.Pz); }
        private static Quaternion Rot(PartPose p) { return new Quaternion(p.Rx, p.Ry, p.Rz, p.Rw); }

        // ---------------------------------------------------------------- applying (everyone else)

        /// <summary>Every frame, after the puppets are placed: their robotic parts as the simulator has them.</summary>
        public void LateUpdate()
        {
            if (!_s.InUniverse || !HighLogic.LoadedSceneIsFlight || _s.Poses.Count == 0) return;
            float k = 1f - Mathf.Exp(-Smooth * Time.deltaTime);
            foreach (var kv in _s.Poses)
            {
                var v = FlightGlobals.FindVessel(kv.Key);
                if (v == null || !v.loaded || !v.packed || v.rootPart == null || !_bubble.SimulatedElsewhere(v)) continue;
                try { Apply(v, kv.Value, k); } catch (Exception e) { Debug.LogError("[Conjunction] Servo apply: " + e); }
            }
        }

        private readonly Dictionary<uint, Part> _byId = new Dictionary<uint, Part>();

        private void Apply(Vessel v, PoseSet set, float k)
        {
            _byId.Clear(); foreach (var p in v.parts) _byId[p.flightID] = p;
            var root = v.rootPart.transform;
            foreach (var pose in set.Poses) // parents come before their children (breadth first)
            {
                Part p; if (!_byId.TryGetValue(pose.Part, out p) || p == v.rootPart) continue;
                if (pose.Kind == 1)
                {
                    var servo = p.FindModuleImplementing<BaseServo>(); var mo = servo != null ? servo.MovingObject() : null; if (mo == null) continue;
                    mo.transform.localPosition = Vector3.Lerp(mo.transform.localPosition, Pos(pose), k);
                    mo.transform.localRotation = Quaternion.Slerp(mo.transform.localRotation, Rot(pose), k);
                }
                else
                {
                    var t = p.transform;
                    t.position = Vector3.Lerp(t.position, root.TransformPoint(Pos(pose)), k);
                    t.rotation = Quaternion.Slerp(t.rotation, root.rotation * Rot(pose), k);
                }
            }
            Applied++;
        }

        /// <summary>Test harness: each servo's angle, as the child part attached to it shows it (degrees, relative to the servo).</summary>
        public static string Describe(Vessel v)
        {
            if (v == null || !v.loaded) return "";
            var sb = new System.Text.StringBuilder();
            foreach (var p in v.parts)
            {
                var servo = p.FindModuleImplementing<BaseServo>(); if (servo == null) continue;
                float a = p.children.Count > 0 ? Quaternion.Angle(p.transform.rotation, p.children[0].transform.rotation) : -1;
                var mo = servo.MovingObject();
                float m = mo != null ? Quaternion.Angle(p.transform.rotation, mo.transform.rotation) : -1;
                sb.Append(' ').Append(servo.GetType().Name).Append('#').Append(p.flightID).Append('=').Append(a.ToString("F2")).Append('/').Append(m.ToString("F2"));
            }
            return sb.ToString();
        }
    }
}
