using System;
using System.Collections.Generic;
using System.Reflection;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Re-entry effects on other players' ships when the Firefly mod is installed here (soft dependency: found by reflection,
    /// nothing happens without it). Other players' copies are packed puppets: Firefly creates its effects only for unpacked
    /// vessels (or ones it sees descending), and sizes them from the active vessel's stock AerodynamicsFX plus the vessel's own
    /// dynamic pressure, which reads 0 on a puppet. So a watcher saw at best a faint glow (two-player check 2026-12-06).
    /// Firefly's public API (FireflyAPI.IFireflyModule, implemented by its VesselModule) lets another mod drive one vessel's
    /// effect: OverridePhysics + entry direction, strength, state and angle of attack. Here they are worked out for each puppet
    /// the way stock AerodynamicsFX and Firefly's AtmoFxModule.GetEntryStrength would (both read from their IL, Firefly 1.0.6),
    /// from the puppet's own motion measured relative to the ground.
    /// </summary>
    public static class FireflyFeed
    {
        public static ClientSession Session;

        private sealed class Track
        {
            public double Lat, Lon, Alt; public float T; public bool Has;
            public Vector3 Vel; public bool Driving; public object Module;
        }

        private static readonly Dictionary<Guid, Track> _tracks = new Dictionary<Guid, Track>();
        private static readonly List<Guid> _drop = new List<Guid>();
        private static bool _probed, _present;
        private static Type _api;
        private static PropertyInfo _override, _dir, _strength, _state, _aoa, _bodyName;
        private static MethodInfo _create, _reset, _getConfig;
        private static FieldInfo _isLoaded, _planetPack, _transitionOffset;
        private static object _settings; private static PropertyInfo _settingsItem;
        private static AerodynamicsFX _aero; private static FieldInfo _p0;
        private static int _logged;
        private const float MaxSpeed = 12000f; // faster than any re-entry: a position jump, not motion

        private static bool Probe()
        {
            if (_probed) return _present;
            _probed = true;
            try
            {
                foreach (var a in AssemblyLoader.loadedAssemblies)
                {
                    if (_api == null && a.name == "FireflyAPI") _api = a.assembly.GetType("FireflyAPI.IFireflyModule");
                    if (a.name == "Firefly")
                    {
                        var mod = a.assembly.GetType("Firefly.AtmoFxModule") ?? a.assembly.GetType("AtmoFxModule");
                        if (mod != null)
                        {
                            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                            _isLoaded = mod.GetField("isLoaded", F); _getConfig = mod.GetMethod("GetCurrentConfig", F, null, Type.EmptyTypes, null);
                        }
                        var ms = a.assembly.GetType("Firefly.ModSettings") ?? a.assembly.GetType("ModSettings");
                        if (ms != null)
                        {
                            var inst = ms.GetProperty("I", BindingFlags.Static | BindingFlags.Public);
                            _settings = inst != null ? inst.GetValue(null, null) : null;
                            _settingsItem = ms.GetProperty("Item", new[] { typeof(string) });
                        }
                    }
                }
                if (_api == null) return _present = false;
                _override = _api.GetProperty("OverridePhysics"); _dir = _api.GetProperty("OverrideEntryDirection");
                _strength = _api.GetProperty("OverrideEffectStrength"); _state = _api.GetProperty("OverrideEffectState");
                _aoa = _api.GetProperty("OverrideAngleOfAttack"); _bodyName = _api.GetProperty("OverrideBodyConfigName");
                _create = _api.GetMethod("CreateVesselFx"); _reset = _api.GetMethod("ResetOverride");
                _present = _override != null && _dir != null && _strength != null && _state != null && _create != null && _reset != null;
                Debug.Log("[Conjunction] Firefly " + (_present ? "found: other players' ships get re-entry effects from their motion" : "API not as expected: not fed"));
            }
            catch (Exception e) { _present = false; Debug.LogWarning("[Conjunction] Firefly probe failed: " + e.Message); }
            return _present;
        }

        public static void Update()
        {
            var s = Session;
            bool on = s != null && s.State == SessionState.Connected && HighLogic.LoadedSceneIsFlight;
            if (!on) { if (_tracks.Count > 0) ReleaseAll(); return; }
            if (!Probe()) return;
            var loaded = FlightGlobals.VesselsLoaded; var active = FlightGlobals.ActiveVessel;
            if (loaded == null) return;
            float now = Time.time;
            _drop.Clear(); foreach (var id in _tracks.Keys) _drop.Add(id);
            for (int i = 0; i < loaded.Count; i++)
            {
                var v = loaded[i];
                if (v == null || v == active || !v.packed || v.mainBody == null) continue; // unpacked ships: Firefly's own path
                _drop.Remove(v.id);
                Track t; if (!_tracks.TryGetValue(v.id, out t)) { t = new Track(); _tracks[v.id] = t; }
                Feed(v, t, now);
            }
            foreach (var id in _drop) { Track t; if (_tracks.TryGetValue(id, out t)) Release(t); _tracks.Remove(id); }
        }

        private static void Feed(Vessel v, Track t, float now)
        {
            var body = v.mainBody; Vector3d pos = v.CoMD;
            double alt = body.GetAltitude(pos); var ll = body.GetLatitudeAndLongitude(pos, true);
            if (t.Has && now > t.T)
            {
                // where the point under the ship was a moment ago is now (the ground turns; the frame may have shifted)
                Vector3d before = body.GetWorldSurfacePosition(t.Lat, t.Lon, t.Alt);
                var vel = (Vector3)((pos - before) / (now - t.T));
                // a jump (snapshot replaced, position corrected, a slow frame) is not motion: keep the last estimate
                if (vel.sqrMagnitude < MaxSpeed * MaxSpeed && (t.Vel.sqrMagnitude < 1f || (vel - t.Vel).magnitude < 0.5f * t.Vel.magnitude + 200f))
                {
                    float k = Mathf.Clamp01((now - t.T) / 0.3f); t.Vel = Vector3.Lerp(t.Vel, vel, k);
                }
            }
            t.Lat = ll.x; t.Lon = ll.y; t.Alt = alt; t.T = now; t.Has = true;

            if (t.Module as UnityEngine.Object == null) t.Module = FindModule(v); // also after the puppet was rebuilt
            if (t.Module == null) return;
            bool inAir = body.atmosphere && alt < body.atmosphereDepth;
            if (!inAir) { Release(t); return; }

            double p = body.GetPressure(alt), temp = body.GetTemperature(alt), rho = body.GetDensity(p, temp);
            double speed = t.Vel.magnitude, sos = body.GetSpeedOfSound(p, rho);
            float mach = sos > 0 ? (float)(speed / sos) : 0f;
            float state = Mathf.Clamp01(Mathf.InverseLerp(PhysicsGlobals.AeroFXStartThermalFX, PhysicsGlobals.AeroFXFullThermalFX, mach));
            float scalar = FxScalar(rho, speed, state);
            float qkPa = (float)(0.5 * rho * speed * speed / 1000.0);
            float strength = Mathf.Min((scalar + Offset(t.Module) * state) * Mathf.Lerp(0.13f, 1f, state) + Mathf.Min(qkPa * 10f, 0.2f) * state, 1f) * Base();

            try
            {
                _override.SetValue(t.Module, true, null);
                if (_bodyName != null) _bodyName.SetValue(t.Module, body.bodyName, null);
                Vector3 dir = speed > 0.1 ? t.Vel / (float)speed : Vector3.zero;
                _dir.SetValue(t.Module, dir, null);
                _strength.SetValue(t.Module, strength, null);
                _state.SetValue(t.Module, state, null);
                if (_aoa != null && speed > 0.1) { var tr = v.GetTransform(); _aoa.SetValue(t.Module, tr != null ? Vector3.Angle(tr.forward, dir) * Mathf.Deg2Rad : 0f, null); }
                t.Driving = true;
                if (strength > 0.001f && _isLoaded != null && !(bool)_isLoaded.GetValue(t.Module)) _create.Invoke(t.Module, null);
                if (_logged < 5 && strength > 0.05f) { _logged++; Debug.Log("[Conjunction] Firefly: " + v.vesselName + " re-entry shown at " + speed.ToString("F0") + " m/s, mach " + mach.ToString("F1") + ", strength " + strength.ToString("F2")); }
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Firefly feed for " + v.vesselName + " failed: " + e.Message); t.Module = null; }
        }

        /// <summary>Stock AerodynamicsFX.Update/LateUpdate for these conditions (its fields read from the scene's instance).</summary>
        private static float FxScalar(double rho, double speed, float state)
        {
            if (_aero == null) { _aero = UnityEngine.Object.FindObjectOfType<AerodynamicsFX>(); _p0 = typeof(AerodynamicsFX).GetField("p0", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public); }
            double cut = _aero != null ? _aero.densityCutoffMultiplier : 0.0;
            double p0 = _aero != null && _p0 != null ? Convert.ToDouble(_p0.GetValue(_aero)) : 0.0;
            double df = rho;
            if (df < PhysicsGlobals.AeroFXDensityFadeStart) df = UtilMath.Lerp(0.0, df, df * cut);
            df = Math.Pow(df, PhysicsGlobals.AeroFXDensityExponent1) * PhysicsGlobals.AeroFXDensityScalar1 + Math.Pow(df, PhysicsGlobals.AeroFXDensityExponent2) * PhysicsGlobals.AeroFXDensityScalar2;
            if (df * speed <= 0 || p0 <= 0) return 0f;
            double flux = 0.5 * df * Math.Pow(speed, PhysicsGlobals.AeroFXVelocityExponent);
            float fx = (float)Math.Min(1.0, (flux - p0) / (5.0 * p0));
            if (state < 1f && rho < PhysicsGlobals.AeroFXMachFXFadeStart)
            {
                float f = rho > PhysicsGlobals.AeroFXMachFXFadeEnd ? (float)((PhysicsGlobals.AeroFXMachFXFadeEnd - rho) / (PhysicsGlobals.AeroFXMachFXFadeEnd - PhysicsGlobals.AeroFXMachFXFadeStart)) : 0f;
                fx *= Mathf.Lerp(f, 1f, state);
            }
            return Mathf.Max(fx, 0f);
        }

        private static float Offset(object module)
        {
            try
            {
                var cfg = _getConfig != null ? _getConfig.Invoke(module, null) : null; if (cfg == null) return 0f;
                if (_planetPack == null) _planetPack = cfg.GetType().GetField("planetPack");
                var pp = _planetPack != null ? _planetPack.GetValue(cfg) : null; if (pp == null) return 0f;
                if (_transitionOffset == null) _transitionOffset = pp.GetType().GetField("transitionOffset");
                return _transitionOffset != null ? Convert.ToSingle(_transitionOffset.GetValue(pp)) : 0f;
            }
            catch (Exception) { return 0f; }
        }

        private static float Base()
        {
            try { return _settings != null && _settingsItem != null ? Convert.ToSingle(_settingsItem.GetValue(_settings, new object[] { "strength_base" })) : 1f; }
            catch (Exception) { return 1f; }
        }

        private static object FindModule(Vessel v)
        {
            var ms = v.vesselModules;
            if (ms == null) return null;
            for (int i = 0; i < ms.Count; i++) if (ms[i] != null && _api.IsInstanceOfType(ms[i])) return ms[i];
            return null;
        }

        private static void Release(Track t)
        {
            if (!t.Driving || t.Module == null) return;
            t.Driving = false;
            var u = t.Module as UnityEngine.Object; if (u == null) return; // destroyed with its vessel
            try { _reset.Invoke(t.Module, null); } catch (Exception) { }
        }

        private static void ReleaseAll() { foreach (var t in _tracks.Values) Release(t); _tracks.Clear(); }
    }
}
