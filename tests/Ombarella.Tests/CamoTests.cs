using ombarella.Core;
using Xunit;

public class CamoTests
{
    const int Size = 32;
    // player box in viewport: x 0.375..0.625 (px 12..20), y 0.25..0.75 (px 8..24)
    const float X0 = 0.375f, Y0 = 0.25f, X1 = 0.625f, Y1 = 0.75f;

    static bool InBox(int x, int y) { return x >= 12 && x < 20 && y >= 8 && y < 24; }

    // inside box = (pr,pg,pb), outside = (br,bg,bb), alpha 255
    static byte[] Frame(byte pr, byte pg, byte pb, byte br, byte bg, byte bb)
    {
        var f = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                bool c = InBox(x, y);
                int i = (y * Size + x) * 4;
                f[i] = c ? pr : br; f[i + 1] = c ? pg : bg; f[i + 2] = c ? pb : bb; f[i + 3] = 255;
            }
        return f;
    }

    static bool Run(byte[] f, out float c) { return CamoCalculator.TryContrast(f, Size, X0, Y0, X1, Y1, 1f, out c); }

    [Fact]
    public void WhiteOnSnow_ZeroContrast()
    {
        Assert.True(Run(Frame(240, 240, 240, 240, 240, 240), out float c));
        Assert.Equal(0f, c, 3);
    }

    [Fact]
    public void GreenOnSnow_FullContrast()
    {
        Assert.True(Run(Frame(50, 70, 40, 240, 240, 240), out float c));
        Assert.True(c > 0.8f);
    }

    [Fact]
    public void GreenOnGrass_ModerateContrast_NotSaturated()
    {
        // olive outfit vs sunlit grass: gap ~0.3 relative, must not read as ~1.0
        Assert.True(Run(Frame(50, 64, 38, 77, 102, 38), out float c));
        Assert.True(c > 0.1f && c < 0.85f, "contrast " + c);
    }

    [Fact]
    public void Sensitivity_Setter_ValidatesAndFallsBack()
    {
        try
        {
            CamoCalculator.VisibleDistance = float.NaN; Assert.Equal(CamoCalculator.DefaultVisibleDistance, CamoCalculator.VisibleDistance);
            CamoCalculator.VisibleDistance = -1f; Assert.Equal(CamoCalculator.DefaultVisibleDistance, CamoCalculator.VisibleDistance);
            CamoCalculator.VisibleDistance = 99f; Assert.Equal(3f, CamoCalculator.VisibleDistance);
            CamoCalculator.VisibleDistance = 0.001f; Assert.Equal(0.05f, CamoCalculator.VisibleDistance);
        }
        finally { CamoCalculator.VisibleDistance = CamoCalculator.DefaultVisibleDistance; }
    }

    [Fact]
    public void DarkOnDark_StillContrasts()
    {
        // same absolute gap as green-on-snow shrunk 10x: relative distance still large, floor keeps it from exploding
        Assert.True(Run(Frame(5, 7, 4, 24, 24, 24), out float c));
        Assert.True(c > 0.3f);
    }

    [Fact]
    public void MixedBox_OnlyTorsoCoreCounts()
    {
        // box edges (head/legs/gun) black, torso core white = ring white -> still no contrast
        var f = Frame(0, 0, 0, 240, 240, 240);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                // core: x 14..18 (cx +- 0.2w -> 0.5+-0.05 = px 14.4..17.6), torso band y from top 20%..55% = viewport 0.65..0.475 = px 15..20
                if (x >= 14 && x < 18 && y >= 15 && y < 21) { int i = (y * Size + x) * 4; f[i] = f[i + 1] = f[i + 2] = 240; }
            }
        Assert.True(Run(f, out float c));
        Assert.Equal(0f, c, 2);
    }

    [Fact]
    public void GunOutsideBody_ExcludedFromRing_WhenOuterBoxCoversIt()
    {
        var f = Frame(240, 240, 240, 240, 240, 240);
        for (int y = 14; y < 18; y++)
            for (int x = 20; x < 24; x++) { int i = (y * Size + x) * 4; f[i] = f[i + 1] = f[i + 2] = 0; } // black gun beside body
        Assert.True(CamoCalculator.TryContrast(f, Size, X0, Y0, X1, Y1, 1f, out float without));
        Assert.True(without > 0.1f); // gun pollutes ring when only body box known
        Assert.True(CamoCalculator.TryContrast(f, Size, X0, Y0, X1, Y1, X0, Y0, 0.75f, Y1, 1f, out float with));
        Assert.Equal(0f, with, 2);
    }

    [Fact]
    public void OuterBox_WidenedToContainBody_AndBadOuterRejected()
    {
        var f = Frame(240, 240, 240, 240, 240, 240);
        Assert.True(CamoCalculator.TryContrast(f, Size, X0, Y0, X1, Y1, 0.45f, 0.45f, 0.55f, 0.55f, 1f, out float c));
        Assert.Equal(0f, c, 2);
        Assert.False(CamoCalculator.TryContrast(f, Size, X0, Y0, X1, Y1, 0.7f, 0.2f, 0.4f, 0.8f, 1f, out _));
    }

    [Fact]
    public void EmptyRing_Rejected()
    {
        var f = Frame(50, 50, 50, 0, 0, 0);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (!InBox(x, y)) f[(y * Size + x) * 4 + 3] = 0;
        Assert.False(Run(f, out _));
    }

    [Fact]
    public void BadBox_Rejected()
    {
        var f = Frame(50, 50, 50, 200, 200, 200);
        Assert.False(CamoCalculator.TryContrast(f, Size, 0.6f, 0.2f, 0.4f, 0.8f, 1f, out _)); // inverted
        Assert.False(CamoCalculator.TryContrast(f, Size, float.NaN, 0.2f, 0.5f, 0.8f, 1f, out _));
        Assert.False(CamoCalculator.TryContrast(f, Size, 0.5f, 0.5f, 0.51f, 0.51f, 1f, out _)); // tiny
        Assert.False(CamoCalculator.TryContrast(new byte[32], Size, X0, Y0, X1, Y1, 1f, out _)); // short buffer
    }

    [Fact]
    public void Apply_StrengthZero_Unchanged_FullMatchScales_Clamped_NaNSafe()
    {
        Assert.Equal(0.8f, CamoCalculator.ApplyToScore(0.8f, 0f, 0f), 4);
        Assert.Equal(0.56f, CamoCalculator.ApplyToScore(0.8f, 0f, 0.3f), 4);
        Assert.Equal(0.8f, CamoCalculator.ApplyToScore(0.8f, 1f, 0.3f), 4);
        Assert.Equal(ScoreCalculator.MinScore, CamoCalculator.ApplyToScore(0.01f, 0f, 1f), 4);
        Assert.Equal(ScoreCalculator.MinScore, CamoCalculator.ApplyToScore(0.5f, float.NaN, 0.3f), 4);
        Assert.Equal(0.5f, CamoCalculator.ApplyToScore(0.5f, 0f, float.NaN), 4);
    }

    [Fact]
    public void Curve_NinetyPercentAtVisibleDistance_BrightLight()
    {
        CamoCalculator.Finish(CamoCalculator.VisibleDistance, 0.8f, out float c);
        Assert.Equal(0.9f, c, 3);
        CamoCalculator.Finish(0f, 0.8f, out float z);
        Assert.Equal(0f, z, 4);
    }

    [Fact]
    public void Curve_Monotonic_AndSaturating()
    {
        float prev = -1f;
        for (float rel = 0f; rel <= 6f; rel += 0.05f)
        {
            CamoCalculator.Finish(rel, 0.8f, out float c);
            Assert.True(c >= prev && c <= 1f);
            prev = c;
        }
        Assert.True(prev > 0.999f);
    }

    [Fact]
    public void LowLight_NeedsMoreContrast_CappedAt3x()
    {
        CamoCalculator.Finish(0.1f, 0.8f, out float bright);
        CamoCalculator.Finish(0.1f, 0.05f, out float dim);
        CamoCalculator.Finish(0.1f, 0f, out float black);
        CamoCalculator.Finish(0.1f, 0.0001f, out float tiny);
        Assert.True(dim < bright);
        Assert.Equal(black, tiny, 4); // both at the 3x cap
        CamoCalculator.Finish(0.45f, 0.8f, out float cb);
        Assert.Equal(cb, 1f - (float)System.Math.Exp(-2.302585 * 0.45 / CamoCalculator.VisibleDistance), 3);
    }
}
