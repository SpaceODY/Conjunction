using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Kerbal Joint Reinforcement (KJR Continued) holds to its shipped settings while connected (mod-compat.md "KJR").
    /// KJR decides how stiff a ship's joints are, and in a bubble one machine simulates everyone's ships: a player who changed
    /// KJR's toggles (difficulty settings, KJR section) or its config.xml would make other players' rockets stiffer or
    /// floppier than on their own machine. Pinned: the physics fields of KJRSettings; not pinned: debug. Never released: a KSP
    /// started by the launcher only plays on servers (LaunchGate). KJR's own OnSave may write the pinned toggles to its
    /// config.xml. KJR is found by reflection: Conjunction never references it.
    /// </summary>
    public static class KjrPin
    {
        public static ClientSession Session;

        /// <summary>KJR Continued 3.9.0.0's shipped PluginData/KerbalJointReinforcement/config.xml (decouplerAndClampJointStrength -1 = infinite).</summary>
        private static readonly KeyValuePair<string, object>[] Profile =
        {
            P("reinforceAttachNodes", true), P("multiPartAttachNodeReinforcement", true), P("reinforceDecouplersFurther", true),
            P("reinforceLaunchClampsFurther", false), P("worldSpaceJoints", true), P("useVolumeNotArea", true),
            P("breakForceMultiplier", 1f), P("breakTorqueMultiplier", 1f), P("breakStrengthPerArea", 1500f), P("breakTorquePerMOI", 6000f),
            P("decouplerAndClampJointStrength", float.PositiveInfinity), P("stiffeningExtensionMassRatioThreshold", 5f), P("massForAdjustment", 0.01f),
            P("exemptModuleTypes", new[] { "WingManipulator", "SingleGroupMan", "KerbalEVA", "MuMechToggle", "ModuleKerbetrotterHitch" }),
            P("decouplerStiffeningExtensionType", new[] { "ModuleEngines", "ModuleEnginesFX", "ModuleHybridEngine", "ModuleHybridEngines", "ModuleEngineConfigs" }),
        };
        private static KeyValuePair<string, object> P(string k, object v) { return new KeyValuePair<string, object>(k, v); }

        private static bool _looked;
        private static Type _type;
        private static FieldInfo[] _fields;
        private static MethodInfo _get;

        public static bool Present { get { Find(); return _type != null; } }

        private static void Find()
        {
            if (_looked) return;
            _looked = true;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                if (a == null || a.assembly == null || !string.Equals(a.name, "KerbalJointReinforcement", StringComparison.OrdinalIgnoreCase)) continue;
                _type = a.assembly.GetType("KerbalJointReinforcement.KJRSettings", false);
                break;
            }
            if (_type == null) return;
            _fields = new FieldInfo[Profile.Length];
            for (int i = 0; i < Profile.Length; i++)
            {
                _fields[i] = _type.GetField(Profile[i].Key, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_fields[i] == null) { Debug.LogWarning("[Conjunction] KJR: KJRSettings has no field " + Profile[i].Key + " (another KJR version?): settings not pinned"); _type = null; return; }
            }
            // GameParameters has CustomParams<T>() and an overload taking a Type: take the generic one by shape
            foreach (var m in typeof(GameParameters).GetMethods(BindingFlags.Instance | BindingFlags.Public))
                if (m.Name == "CustomParams" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0) { _get = m.MakeGenericMethod(_type); break; }
            if (_get == null) { Debug.LogWarning("[Conjunction] KJR: GameParameters.CustomParams<T> not found: settings not pinned"); _type = null; return; }
            Debug.Log("[Conjunction] KJR found (" + _type.Assembly.GetName().Version + "): its physics settings are held at the shipped values while connected");
        }

        private static object Instance()
        {
            var g = HighLogic.CurrentGame;
            if (g == null || g.Parameters == null) return null;
            try { return _get.Invoke(g.Parameters, null); } catch (Exception) { return null; }
        }

        /// <summary>Every frame (cheap): while connected, any physics field that differs goes back to the shipped value.</summary>
        public static void Update()
        {
            Find();
            if (_type == null) return;
            var s = Session;
            if (s == null || s.State != SessionState.Connected) return;
            var inst = Instance();
            if (inst == null) return;
            // A new game's KJRSettings starts at KJR's code defaults (weaker than its shipped file: breakStrengthPerArea 40,
            // not 1500), and KJR re-reads its config.xml when a save node loads: either way the shipped values go back on.
            var before = Read(inst);
            int changed = Apply(inst);
            if (changed > 0) Debug.Log("[Conjunction] KJR settings held at the shipped values for multiplayer (" + changed + " differed: " + Diff(before) + ")");
        }

        private static object[] Read(object inst)
        {
            var r = new object[_fields.Length];
            for (int i = 0; i < _fields.Length; i++)
            {
                var v = _fields[i].GetValue(inst);
                r[i] = v is IList l ? new List<string>(Strings(l)) : v;
            }
            return r;
        }

        private static IEnumerable<string> Strings(IList l) { foreach (var o in l) yield return o as string; }

        /// <summary>Sets every field that differs from the profile; returns how many did.</summary>
        private static int Apply(object inst)
        {
            int n = 0;
            for (int i = 0; i < _fields.Length; i++)
            {
                object want = Profile[i].Value, have = _fields[i].GetValue(inst);
                if (want is string[] arr)
                {
                    var l = have as List<string>;
                    if (l != null && Same(l, arr)) continue;
                    if (l == null) { l = new List<string>(); _fields[i].SetValue(inst, l); }
                    l.Clear(); l.AddRange(arr); n++;
                }
                else if (!Equals(have, want)) { _fields[i].SetValue(inst, want); n++; }
            }
            return n;
        }

        private static bool Same(List<string> l, string[] a)
        {
            if (l.Count != a.Length) return false;
            for (int i = 0; i < a.Length; i++) if (l[i] != a[i]) return false;
            return true;
        }

        private static string Diff(object[] own)
        {
            if (own == null) return "";
            var parts = new List<string>();
            for (int i = 0; i < own.Length; i++)
            {
                object want = Profile[i].Value;
                bool same = want is string[] arr ? own[i] is List<string> l && Same(l, arr) : Equals(own[i], want);
                if (!same) parts.Add(Profile[i].Key + " " + Show(own[i]) + "->" + Show(want));
            }
            return string.Join(", ", parts.ToArray());
        }

        private static string Show(object v) { return v is IEnumerable e && !(v is string) ? "[" + string.Join(",", new List<string>(Strings(new ArrayList(Collect(e)))).ToArray()) + "]" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }
        private static ICollection Collect(IEnumerable e) { var a = new ArrayList(); foreach (var o in e) a.Add(o); return a; }
    }
}
