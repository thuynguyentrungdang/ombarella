using System.Collections.Generic;
using UnityEngine;

namespace ombarella
{
    /// <summary>
    /// Hides things that paint the empty background of the light camera while it renders, then restores them:
    /// 1) EFT's TOD sky dome renderers (6 flag writes),
    /// 2) oversized deferred decals. The probe found a ~1000 m "mark_solid" decal box: in deferred rendering it paints
    ///    every pixel whose depth falls inside the box, including empty background at the far plane, as a white solid.
    /// Big-decal list is cached per raid. First scan is synchronous; rescans every ScanSeconds are sliced (SliceMs per call)
    /// and the previous list stays live until the new one is swapped in. Reset() on raid end.
    /// </summary>
    public sealed class SkyHider
    {
        const float ScanSeconds = 60f;
        const float BigDecalSize = 100f;
        const double SliceMs = 0.5; // per-call budget for sliced rescans

        readonly Renderer[] _r = new Renderer[6];
        readonly bool[] _was = new bool[6];
        readonly List<Renderer> _decals = new List<Renderer>();
        readonly List<Renderer> _hiddenDecals = new List<Renderer>();
        float _nextScan;
        bool _applied;
        public string Status = "not run";

        public void Hide()
        {
            if (_applied) return;
            int tod = HideTod();
            int dec = HideBigDecals();
            _applied = true;
            Status = "hid " + tod + "/6 TOD renderers, " + dec + " big decals (cached " + _decals.Count + ")";
        }

        int HideTod()
        {
            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || !sky.Initialized || sky.Components == null) return 0;
            TOD_Components c = sky.Components;
            _r[0] = c.SpaceRenderer; _r[1] = c.AtmosphereRenderer; _r[2] = c.ClearRenderer;
            _r[3] = c.CloudRenderer; _r[4] = c.SunRenderer; _r[5] = c.MoonRenderer;
            int n = 0;
            for (int i = 0; i < _r.Length; i++)
            {
                Renderer r = _r[i];
                if (r == null) continue; // Unity null: destroyed
                _was[i] = r.forceRenderingOff;
                r.forceRenderingOff = true;
                n++;
            }
            return n;
        }

        int HideBigDecals()
        {
            // First scan of a raid runs to completion in one call: the list must exist before the first render, or the
            // white decal contaminates the reading. Later rescans are sliced across calls; the old list stays live until swap.
            if (_scan == null && (!_hasList || Time.unscaledTime >= _nextScan)) BeginScan();
            if (_scan != null) ContinueScan(!_hasList);
            for (int i = _decals.Count - 1; i >= 0; i--)
            {
                Renderer r = _decals[i];
                if (r == null) { _decals.RemoveAt(i); continue; }
                if (r.forceRenderingOff) continue; // already off, not ours to restore
                r.forceRenderingOff = true;
                _hiddenDecals.Add(r);
            }
            return _hiddenDecals.Count;
        }

        // diagnostics: decal scans since last ResetStats
        public int ScanCount, ScanRenderers;
        public double ScanMs, ScanMaxMs;
        public void ResetStats() { ScanCount = 0; ScanRenderers = 0; ScanMs = 0; ScanMaxMs = 0; }

        // Scan state. _scan != null means a scan is in flight; _decals is swapped only when it completes.
        Renderer[] _scan;
        int _scanIndex;
        bool _hasList; // a completed scan exists for this raid
        readonly List<Renderer> _scanBuild = new List<Renderer>();
        // shader instance id -> name contains "Decal". Avoids a Shader.name string allocation per renderer.
        readonly Dictionary<int, bool> _decalShader = new Dictionary<int, bool>();

        /// <summary>Drop all per-raid scan state (raid end). Next Hide does a fresh synchronous first scan.</summary>
        public void Reset()
        {
            _scan = null; _scanIndex = 0; _scanBuild.Clear();
            _decals.Clear(); _hasList = false; _nextScan = 0f;
            _decalShader.Clear();
        }

        static double Ms(long ticks) { return ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }

        void BeginScan()
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _scan = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
            _scanIndex = 0;
            _scanBuild.Clear();
            ScanRenderers = _scan.Length;
            Account(System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        }

        // sync: run to completion. Otherwise stop after SliceMs and resume on the next call.
        void ContinueScan(bool sync)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            long deadline = sync ? long.MaxValue : t0 + (long)(SliceMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
            Renderer[] all = _scan;
            int i = _scanIndex;
            for (; i < all.Length; i++)
            {
                if (!sync && (i & 31) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) break;
                Renderer r = all[i];
                if (r == null) continue;
                Material m = r.sharedMaterial;
                if (m == null) continue;
                Shader s = m.shader;
                if (s == null) continue;
                int id = s.GetInstanceID();
                bool decal;
                if (!_decalShader.TryGetValue(id, out decal))
                {
                    decal = s.name.IndexOf("Decal", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    _decalShader[id] = decal;
                }
                if (!decal) continue;
                float size = r.bounds.size.magnitude;
                if (float.IsInfinity(size) || size > BigDecalSize) _scanBuild.Add(r);
            }
            _scanIndex = i;
            if (i >= all.Length)
            {
                _decals.Clear();
                _decals.AddRange(_scanBuild);
                _scanBuild.Clear();
                _scan = null;
                _hasList = true;
                _nextScan = Time.unscaledTime + ScanSeconds;
                ScanCount++;
            }
            Account(System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        }

        // ScanMs = total CPU spent scanning; ScanMaxMs = longest single block (the hitch a frame can see).
        void Account(long ticks)
        {
            double ms = Ms(ticks);
            ScanMs += ms;
            if (ms > ScanMaxMs) ScanMaxMs = ms;
        }

        public void Restore()
        {
            if (!_applied) return;
            _applied = false;
            for (int i = 0; i < _r.Length; i++)
            {
                Renderer r = _r[i];
                if (r != null && r.forceRenderingOff != _was[i]) r.forceRenderingOff = _was[i];
                _r[i] = null;
            }
            for (int i = 0; i < _hiddenDecals.Count; i++)
                if (_hiddenDecals[i] != null) _hiddenDecals[i].forceRenderingOff = false;
            _hiddenDecals.Clear();
        }
    }
}
