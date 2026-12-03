using EFT;
using EFT.InventoryLogic;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ombarella
{
    /// <summary>
    /// Cached renderer list of one player + per-renderer optic classification + reusable state save/restore.
    /// Old code re-classified every renderer by name (string allocs) and allocated lists every sample; this rebuilds
    /// only when a renderer died, the held item changed, or the optic option flipped. Apply/Restore allocate nothing
    /// and only write properties whose value must change.
    /// </summary>
    public sealed class PlayerRendererSet
    {
        Player _owner;
        int _handsId;
        bool _excludeOptics;
        Renderer[] _all = Array.Empty<Renderer>();
        bool[] _hide = Array.Empty<bool>();
        SkinnedMeshRenderer[] _skinned = Array.Empty<SkinnedMeshRenderer>();

        // saved state (parallel arrays, reused)
        bool[] _enabled = Array.Empty<bool>();
        bool[] _forceOff = Array.Empty<bool>();
        ShadowCastingMode[] _shadow = Array.Empty<ShadowCastingMode>();
        bool[] _offscreen = Array.Empty<bool>();
        bool _applied;
        public int Count { get { return _all.Length; } }
        // diagnostics: full rebuilds since last ResetStats (a rebuild every sample = hands/renderers churn)
        public int RebuildCount;
        public double RebuildMs;
        public void ResetStats() { RebuildCount = 0; RebuildMs = 0; }

        static readonly string[] OpticTokens =
        {
            "optic", "scope", "magnifier", "prism", "acog", "elcan", "hamr", "bravo", "valday", "razor",
            "vudu", "tac30", "march", "nightforce", "schmidt", "leupold"
        };

        /// <summary>Rebuild when stale. Returns false when player has no renderers.</summary>
        public bool Refresh(Player player, bool excludeOptics)
        {
            if (player == null) return false;
            GameObject hands = GetHands(player);
            int handsId = hands != null ? hands.GetInstanceID() : 0;

            if (_owner == player && _excludeOptics == excludeOptics && _handsId == handsId && !HasNull())
                return _all.Length > 0;

            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _owner = player;
            _excludeOptics = excludeOptics;
            _handsId = handsId;
            _all = player.GetComponentsInChildren<Renderer>(true);
            int n = _all.Length;
            _hide = new bool[n];
            _skinned = new SkinnedMeshRenderer[n];
            _enabled = new bool[n];
            _forceOff = new bool[n];
            _shadow = new ShadowCastingMode[n];
            _offscreen = new bool[n];

            HashSet<Renderer> sightRenderers = excludeOptics ? CollectRangedOpticRenderers(hands) : null;
            for (int i = 0; i < n; i++)
            {
                Renderer r = _all[i];
                if (r == null) continue;
                _skinned[i] = r as SkinnedMeshRenderer;
                if (excludeOptics)
                    _hide[i] = (sightRenderers != null && sightRenderers.Contains(r)) || LooksLikeOptic(r);
            }
            RebuildCount++;
            RebuildMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return n > 0;
        }

        bool HasNull()
        {
            for (int i = 0; i < _all.Length; i++)
                if (_all[i] == null) return true;
            return false;
        }

        public void Apply(bool force)
        {
            if (_applied) Restore();
            for (int i = 0; i < _all.Length; i++)
            {
                Renderer r = _all[i];
                if (r == null) continue;
                bool hide = _hide[i];
                if (!hide && !force) continue;

                SkinnedMeshRenderer sk = _skinned[i];
                _enabled[i] = r.enabled;
                _forceOff[i] = r.forceRenderingOff;
                _shadow[i] = r.shadowCastingMode;
                if (sk != null) _offscreen[i] = sk.updateWhenOffscreen;

                if (hide)
                {
                    if (!_forceOff[i]) r.forceRenderingOff = true;
                    continue;
                }
                if (!_enabled[i]) r.enabled = true;
                if (_forceOff[i]) r.forceRenderingOff = false;
                if (_shadow[i] != ShadowCastingMode.On) r.shadowCastingMode = ShadowCastingMode.On;
                if (sk != null && !_offscreen[i]) sk.updateWhenOffscreen = true;
            }
            _applied = true;
            _lastForce = force;
        }

        bool _lastForce;

        public void Restore()
        {
            if (!_applied) return;
            for (int i = 0; i < _all.Length; i++)
            {
                Renderer r = _all[i];
                if (r == null) continue;
                if (!_hide[i] && !_lastForce) continue;

                if (r.enabled != _enabled[i]) r.enabled = _enabled[i];
                if (r.forceRenderingOff != _forceOff[i]) r.forceRenderingOff = _forceOff[i];
                if (r.shadowCastingMode != _shadow[i]) r.shadowCastingMode = _shadow[i];
                SkinnedMeshRenderer sk = _skinned[i];
                if (sk != null && sk.updateWhenOffscreen != _offscreen[i]) sk.updateWhenOffscreen = _offscreen[i];
            }
            _applied = false;
        }

        /// <summary>
        /// Player outline in cam viewport 0..1 (x0,y0 bottom-left): body box = union of skinned renderer bounds, outer box = all drawn
        /// mesh renderers (weapon, gear), 8 corners projected each. Hidden (forceRenderingOff) renderers skipped. No allocation. False when nothing is in front of the camera.
        /// </summary>
        public bool TryProjectBounds(Camera cam, out float x0, out float y0, out float x1, out float y1,
            out float ex0, out float ey0, out float ex1, out float ey1)
        {
            x0 = y0 = ex0 = ey0 = float.MaxValue; x1 = y1 = ex1 = ey1 = float.MinValue;
            bool body = false, drawn = false;
            // Call right after Render, before Restore: forceRenderingOff then marks what the meter really hid (optics).
            for (int i = 0; i < _all.Length; i++)
            {
                Renderer r = _all[i];
                if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy) continue;
                if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue; // not drawn into the meter frame
                bool sk = _skinned[i] != null;
                if (!sk && !(r is MeshRenderer)) continue; // particles, lines, trails are not the player's silhouette
                Bounds b = r.bounds;
                Vector3 c = b.center, e = b.extents;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 p = new Vector3(c.x + ((k & 1) == 0 ? -e.x : e.x), c.y + ((k & 2) == 0 ? -e.y : e.y), c.z + ((k & 4) == 0 ? -e.z : e.z));
                    Vector3 v = cam.WorldToViewportPoint(p);
                    // corner behind the camera or non-finite: the projected box would be partial, so no box (camo skips this sample)
                    if (v.z <= 0f || float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsInfinity(v.x) || float.IsInfinity(v.y)) return false;
                    if (v.x < ex0) ex0 = v.x; if (v.x > ex1) ex1 = v.x;
                    if (v.y < ey0) ey0 = v.y; if (v.y > ey1) ey1 = v.y;
                    drawn = true;
                    if (!sk) continue;
                    if (v.x < x0) x0 = v.x; if (v.x > x1) x1 = v.x;
                    if (v.y < y0) y0 = v.y; if (v.y > y1) y1 = v.y;
                    body = true;
                }
            }
            if (!drawn) return false;
            if (!body) { x0 = ex0; y0 = ey0; x1 = ex1; y1 = ey1; } // no skinned body: whole silhouette
            return true;
        }

        public void Clear()
        {
            Restore();
            _owner = null;
            _all = Array.Empty<Renderer>();
        }

        static GameObject GetHands(Player p)
        {
            return p.HandsController == null ? null : p.HandsController.ControllerGameObject;
        }

        static HashSet<Renderer> CollectRangedOpticRenderers(GameObject hands)
        {
            if (hands == null) return null;
            var result = new HashSet<Renderer>();
            SightModVisualControllers[] sights = hands.GetComponentsInChildren<SightModVisualControllers>(true);
            for (int i = 0; i < sights.Length; i++)
            {
                if (!IsRangedOptic(sights[i])) continue;
                Renderer[] rs = sights[i].GetComponentsInChildren<Renderer>(true);
                for (int j = 0; j < rs.Length; j++)
                    if (rs[j] != null) result.Add(rs[j]);
            }
            return result;
        }

        static bool IsRangedOptic(SightModVisualControllers s)
        {
            if (s == null || s.SightMod == null) return false;
            ScopeZoomHandler zoom;
            if (s.TryGetZoomHandler(out zoom) && zoom != null) return true;
            ScopePrefabCache cache = s.GetComponent<ScopePrefabCache>();
            return cache != null && cache.HasOptics;
        }

        // Name-based fallback. Runs once per renderer per rebuild (not per sample like before).
        static bool LooksLikeOptic(Renderer r)
        {
            Transform t = r.transform;
            for (int depth = 0; t != null && depth < 8; depth++, t = t.parent)
                if (HasToken(t.name)) return true;

            Material[] mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null) continue;
                if (HasToken(m.name) || (m.shader != null && HasToken(m.shader.name))) return true;
            }
            return false;
        }

        static bool HasToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < OpticTokens.Length; i++)
                if (value.IndexOf(OpticTokens[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
