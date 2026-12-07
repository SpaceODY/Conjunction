using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Turns off colliders that mods add to the ground while connected (LimitSet.ModTerrainColliders off, the default).
    /// A player without such a mod (Parallax Continued rocks, for one) has no rock where the physics owner has one, so the
    /// owner's crash would destroy a vessel that, for everyone else, touched nothing.
    /// Mod-agnostic: stock KSP puts its only ground collider on the PQ quad's own GameObject (PQSMod_QuadMeshColliders);
    /// stock scatter has no colliders, and KSC buildings and anomalies hang off PQSCity, not a quad. So any enabled collider on a
    /// child of a quad came from a mod (Parallax 1.1: pooled "ParallaxCollider" MeshCollider, layer 15, parented to the quad;
    /// checked in its IL 2026-12-06). Parallax only adds a collider once a craft is inside that object's mesh bound, so this
    /// runs every frame in LateUpdate, after every mod's Update and before the next physics step. Only colliders near loaded
    /// vessels are looked at; a turned-off one is no longer returned by the overlap query, so each is handled once. All come back on when leaving or when the server allows them.
    /// </summary>
    public static class ModGroundColliders
    {
        public static ClientSession Session;
        private static readonly HashSet<Collider> _off = new HashSet<Collider>();
        private static readonly Collider[] _hits = new Collider[512];
        private static int _logged;

        public static void Update()
        {
            var s = Session;
            bool strip = s != null && s.State == SessionState.Connected && (s.Limits == null || !s.Limits.ModTerrainColliders)
                && HighLogic.LoadedSceneIsFlight;
            if (!strip) { if (_off.Count > 0) Restore(); return; }
            var loaded = FlightGlobals.VesselsLoaded;
            if (loaded == null) return;
            int turned = 0;
            for (int v = 0; v < loaded.Count; v++)
            {
                var vessel = loaded[v];
                // Packed ships too (#22): a parked rover on rails sat inside a mod rock that stayed solid; the moment it went off
                // rails (taking control) the physics step threw it 13 m up at 118 m/s, before this LateUpdate could react.
                if (vessel == null) continue;
                float r = 100f + 0.5f * (float)vessel.srfSpeed;
                int n = Physics.OverlapSphereNonAlloc(vessel.transform.position, r, _hits, 1 << 15, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    var c = _hits[i];
                    if (c == null || !c.enabled || c.GetComponent<PQ>() != null) continue;
                    var parent = c.transform.parent;
                    if (parent == null || parent.GetComponentInParent<PQ>() == null) continue;
                    c.enabled = false; _off.Add(c); turned++;
                }
            }
            if (turned > 0 && _logged < 5)
            {
                _logged++;
                Debug.Log("[Conjunction] Turned off " + turned + " ground colliders added by mods (" + _off.Count + " in all); this server keeps them off for everyone");
            }
        }

        private static void Restore()
        {
            foreach (var c in _off) if (c != null) c.enabled = true;
            Debug.Log("[Conjunction] Mod ground colliders back on (" + _off.Count + ")");
            _off.Clear(); _logged = 0;
        }
    }
}
