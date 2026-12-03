using System;

namespace ombarella.Core
{
    /// <summary>
    /// Rough camouflage: how much the player's pixels differ from the surrounding scene pixels in the same frame.
    /// Pure (no Unity types) so it unit-tests. Not pattern matching: mean color and brightness only.
    /// </summary>
    public static class CamoCalculator
    {
        public const int MinPixels = 4;
        /// <summary>Normalized RGB distance (0..1) that counts as full contrast.</summary>
        public const float FullContrastDistance = 0.35f;

        /// <summary>
        /// One frame (RGBA32, size x size), camera aimed at the player: the centre square (centerFrac of the width)
        /// stands in for the player, the outer ring for the background. Approximation, no mask render.
        /// False when either region has too few lit pixels (caller leaves the score alone).
        /// contrast: 0 = identical mean color, 1 = fully contrasting.
        /// </summary>
        public static bool TryContrast(ReadOnlySpan<byte> full, int size, float centerFrac, out float contrast)
        {
            contrast = 1f;
            if (size <= 0 || full.Length < size * size * 4) return false;
            if (!(centerFrac > 0.05f)) centerFrac = 0.05f;
            if (centerFrac > 0.95f) centerFrac = 0.95f;
            int half = (int)(size * centerFrac * 0.5f);
            int lo = size / 2 - half, hi = size / 2 + half; // centre = [lo, hi)
            long pr = 0, pg = 0, pb = 0, br = 0, bg = 0, bb = 0;
            int pc = 0, bc = 0;
            for (int y = 0; y < size; y++)
            {
                bool rowIn = y >= lo && y < hi;
                for (int x = 0; x < size; x++)
                {
                    int i = (y * size + x) * 4;
                    if (!Lit(full, i)) continue; // empty view (alpha-0 clear): not part of the scene
                    if (rowIn && x >= lo && x < hi) { pr += full[i]; pg += full[i + 1]; pb += full[i + 2]; pc++; }
                    else { br += full[i]; bg += full[i + 1]; bb += full[i + 2]; bc++; }
                }
            }
            if (pc < MinPixels || bc < MinPixels) return false;

            float dr = (pr / (float)pc - br / (float)bc) / 255f;
            float dg = (pg / (float)pc - bg / (float)bc) / 255f;
            float db = (pb / (float)pc - bb / (float)bc) / 255f;
            float d = (float)Math.Sqrt(dr * dr + dg * dg + db * db) / 1.7320508f;
            float c = d / FullContrastDistance;
            contrast = c < 0f ? 0f : (c > 1f ? 1f : c);
            return true;
        }

        /// <summary>score * (1 - strength*(1-contrast)), kept in [MinScore, 1]. strength 0 = unchanged.</summary>
        public static float ApplyToScore(float score, float contrast, float strength)
        {
            if (strength <= 0f) return score;
            if (strength > 1f) strength = 1f;
            float s = score * (1f - strength * (1f - contrast));
            return s < ScoreCalculator.MinScore ? ScoreCalculator.MinScore : (s > 1f ? 1f : s);
        }

        // alpha-0 clear OR dark: a pixel with alpha 0 and rgb 0 is treated as empty. Pitch-black player pixels
        // fall in that bucket, which is fine (contrast is irrelevant when nothing is lit).
        static bool Lit(ReadOnlySpan<byte> p, int i)
        {
            return p[i + 3] != 0 || (p[i] | p[i + 1] | p[i + 2]) != 0;
        }
    }
}
