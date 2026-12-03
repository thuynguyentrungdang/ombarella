using System;

namespace ombarella.Core
{
    /// <summary>
    /// Rough camouflage: how much the player's torso pixels differ from the pixels just around the player's outline
    /// in the same frame. Pure (no Unity types) so it unit-tests. Not pattern matching: mean color and brightness only.
    /// </summary>
    public static class CamoCalculator
    {
        public const int MinPixels = 4;
        /// <summary>Relative color distance (|player - background| / brighter mean) that reads as clearly visible (~90%) in bright light. Blackwell: ~90% detection at ~1.6x the 50% threshold; contrast gains flatten past ~0.1-0.2 Weber (Pieron).</summary>
        public const float DefaultVisibleDistance = 1f;
        static float _visibleDistance = DefaultVisibleDistance;
        /// <summary>Set from config each sample (main thread only). Invalid values (NaN, zero or negative) fall back to the default; clamped to 0.05..3.</summary>
        public static float VisibleDistance
        {
            get { return _visibleDistance; }
            set { _visibleDistance = !(value > 0f) ? DefaultVisibleDistance : (value < 0.05f ? 0.05f : (value > 3f ? 3f : value)); }
        }
        /// <summary>Ring brightness (0..1 mean of RGB) at or above which the threshold is the bright-light value; below it the threshold grows as sqrt(L0/L) (square-root law at low luminance).</summary>
        public const float BrightLevel = 0.3f;
        /// <summary>Cap on the low-light threshold multiplier.</summary>
        public const float MaxLowLightMul = 3f;
        const float Sharpness = 2.302585f; // 1 - exp(-ln10) = 0.9 at rel == threshold
        /// <summary>Floor on the brighter mean color norm (0..1.73, exposed scale) so near-black scenes don't turn tiny differences into full contrast.</summary>
        const float BrightnessFloor = 0.15f;
        /// <summary>Background ring thickness as a fraction of the larger box side.</summary>
        const float RingFrac = 0.15f;

        /// <summary>
        /// raw = pre-exposure RGBA32 frame (size x size, row 0 = bottom, same as viewport y), gain = exposure gain applied to the means, box = player outline in viewport 0..1
        /// (x0,y0 = bottom-left). Player = torso core of the box, background = ring just outside the box.
        /// False when either region has too few rendered pixels (caller leaves the score alone).
        /// contrast: 0 = same color as surroundings, 1 = fully contrasting. Relative, so dark scenes are not auto-camo.
        /// </summary>
        public static bool TryContrast(ReadOnlySpan<byte> raw, int size, float x0, float y0, float x1, float y1, float gain, out float contrast)
        {
            return TryContrast(raw, size, x0, y0, x1, y1, x0, y0, x1, y1, gain, out contrast);
        }

        /// <summary>
        /// Body box (x0..y1, skinned renderers) places the torso core. Outer box (ex0..ey1, every drawn mesh incl. weapon/gear) is the
        /// no-go zone: ring = just outside it, its pixels never count as background. Outer must contain body; it is widened if not.
        /// </summary>
        public static bool TryContrast(ReadOnlySpan<byte> raw, int size, float x0, float y0, float x1, float y1,
            float ex0, float ey0, float ex1, float ey1, float gain, out float contrast)
        {
            contrast = 1f;
            if (size <= 0 || raw.Length != size * size * 4) return false; // stale or resized readback
            if (!(gain > 0f)) return false;
            if (!(x0 < x1) || !(y0 < y1)) return false; // also rejects NaN
            if (!(ex0 < ex1) || !(ey0 < ey1)) return false;
            float w = x1 - x0, h = y1 - y0;
            if (w < 0.04f || h < 0.04f) return false;
            if (ex0 > x0) ex0 = x0; if (ey0 > y0) ey0 = y0; if (ex1 < x1) ex1 = x1; if (ey1 < y1) ey1 = y1;
            float ew = ex1 - ex0, eh = ey1 - ey0;

            // player core: central 40% width; standing (taller than wide) = torso band 20..55% down from the top,
            // lying/crouched (wider than tall) = central 40% height. Keeps head, legs and gun out.
            float cx = (x0 + x1) * 0.5f;
            float px0 = cx - 0.2f * w, px1 = cx + 0.2f * w;
            float py0, py1;
            if (h >= w) { py1 = y1 - 0.2f * h; py0 = y1 - 0.55f * h; }
            else { float cy = (y0 + y1) * 0.5f; py0 = cy - 0.2f * h; py1 = cy + 0.2f * h; }

            float t = RingFrac * (ew > eh ? ew : eh);
            float rx0 = ex0 - t, rx1 = ex1 + t, ry0 = ey0 - t, ry1 = ey1 + t;

            int sx0 = Px(rx0, size, false), sx1 = Px(rx1, size, true), sy0 = Px(ry0, size, false), sy1 = Px(ry1, size, true);
            int bx0 = Px(ex0, size, false), bx1 = Px(ex1, size, true), by0 = Px(ey0, size, false), by1 = Px(ey1, size, true); // outer box = excluded from background
            int cpx0 = Px(px0, size, true), cpx1 = Px(px1, size, false), cpy0 = Px(py0, size, true), cpy1 = Px(py1, size, false); // core rounds inward

            long pr = 0, pg = 0, pb = 0, br = 0, bg = 0, bb = 0;
            int pc = 0, bc = 0;
            for (int y = sy0; y < sy1; y++)
            {
                bool inBoxRow = y >= by0 && y < by1;
                bool inCoreRow = y >= cpy0 && y < cpy1;
                for (int x = sx0; x < sx1; x++)
                {
                    int i = (y * size + x) * 4;
                    if (raw[i + 3] == 0) continue; // empty view (alpha-0 clear), same rule as ScoreCalculator
                    bool inBox = inBoxRow && x >= bx0 && x < bx1;
                    if (!inBox) { br += raw[i]; bg += raw[i + 1]; bb += raw[i + 2]; bc++; }
                    else if (inCoreRow && x >= cpx0 && x < cpx1) { pr += raw[i]; pg += raw[i + 1]; pb += raw[i + 2]; pc++; }
                }
            }
            if (pc < MinPixels || bc < MinPixels) return false;

            float k = gain / 255f; // means on the exposed scale (unclipped), so the constants below match what the meter sees
            float mpr = pr * k / pc, mpg = pg * k / pc, mpb = pb * k / pc;
            float mbr = br * k / bc, mbg = bg * k / bc, mbb = bb * k / bc;
            float dr = mpr - mbr, dg = mpg - mbg, db = mpb - mbb;
            float d = (float)Math.Sqrt(dr * dr + dg * dg + db * db);
            float lp = (float)Math.Sqrt(mpr * mpr + mpg * mpg + mpb * mpb);
            float lb = (float)Math.Sqrt(mbr * mbr + mbg * mbg + mbb * mbb);
            float m = lp > lb ? lp : lb;
            if (m < BrightnessFloor) m = BrightnessFloor;
            float ringL = (mbr + mbg + mbb) / 3f;
            return Finish(d / m, ringL, out contrast);
        }

        /// <summary>Saturating visibility curve: 1 - exp(-k * rel / threshold). Threshold rises in dim light.</summary>
        public static bool Finish(float rel, float ringLuma, out float contrast)
        {
            float mul = 1f;
            if (ringLuma < BrightLevel)
            {
                mul = ringLuma > 0.001f ? (float)Math.Sqrt(BrightLevel / ringLuma) : MaxLowLightMul;
                if (mul > MaxLowLightMul) mul = MaxLowLightMul;
            }
            float c = 1f - (float)Math.Exp(-Sharpness * rel / (VisibleDistance * mul));
            contrast = c < 0f ? 0f : (c > 1f ? 1f : c);
            return true;
        }

        /// <summary>score * (1 - strength*(1-contrast)), kept in [MinScore, 1]. strength 0 = unchanged.</summary>
        public static float ApplyToScore(float score, float contrast, float strength)
        {
            if (!(strength > 0f)) return score; // also NaN
            if (strength > 1f) strength = 1f;
            float s = score * (1f - strength * (1f - contrast));
            if (!(s >= ScoreCalculator.MinScore)) return ScoreCalculator.MinScore; // also NaN
            return s > 1f ? 1f : s;
        }

        static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

        // viewport 0..1 -> pixel index; lower edge floors, upper edge ceils, clamped to [0,size]
        static int Px(float v, int size, bool upper)
        {
            if (v < 0f) v = 0f; else if (v > 1f) v = 1f;
            float f = v * size;
            int p = upper ? (int)Math.Ceiling(f) : (int)f;
            return p < 0 ? 0 : (p > size ? size : p);
        }
    }
}
