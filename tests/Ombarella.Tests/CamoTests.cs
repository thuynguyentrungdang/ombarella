using ombarella.Core;
using Xunit;

public class CamoTests
{
    const int Size = 16;
    const float Center = 0.5f; // centre = pixels 4..11

    // centre square = (pr,pg,pb), ring = (br,bg,bb)
    static byte[] Frame(byte pr, byte pg, byte pb, byte br, byte bg, byte bb)
    {
        var f = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                bool c = x >= 4 && x < 12 && y >= 4 && y < 12;
                int i = (y * Size + x) * 4;
                f[i] = c ? pr : br; f[i + 1] = c ? pg : bg; f[i + 2] = c ? pb : bb; f[i + 3] = 255;
            }
        return f;
    }

    [Fact]
    public void SameColor_ZeroContrast()
    {
        Assert.True(CamoCalculator.TryContrast(Frame(80, 90, 70, 80, 90, 70), Size, Center, out float c));
        Assert.Equal(0f, c, 3);
    }

    [Fact]
    public void BlackVsWhite_FullContrast()
    {
        Assert.True(CamoCalculator.TryContrast(Frame(255, 255, 255, 1, 1, 1), Size, Center, out float c));
        Assert.Equal(1f, c, 3);
    }

    [Fact]
    public void EmptyRing_Rejected()
    {
        var full = Frame(50, 50, 50, 0, 0, 0);
        for (int i = 3; i < full.Length; i += 4) { int p = i / 4, x = p % Size, y = p / Size; if (!(x >= 4 && x < 12 && y >= 4 && y < 12)) full[i] = 0; }
        Assert.False(CamoCalculator.TryContrast(full, Size, Center, out _)); // no background pixels lit
    }

    [Fact]
    public void ShortBuffer_Rejected()
    {
        Assert.False(CamoCalculator.TryContrast(new byte[32], Size, Center, out _));
    }

    [Fact]
    public void Apply_StrengthZero_Unchanged_FullMatchScales_Clamped()
    {
        Assert.Equal(0.8f, CamoCalculator.ApplyToScore(0.8f, 0f, 0f), 4);
        Assert.Equal(0.56f, CamoCalculator.ApplyToScore(0.8f, 0f, 0.3f), 4); // 0.8 * 0.7
        Assert.Equal(0.8f, CamoCalculator.ApplyToScore(0.8f, 1f, 0.3f), 4);  // full contrast: no reduction
        Assert.Equal(ScoreCalculator.MinScore, CamoCalculator.ApplyToScore(0.01f, 0f, 1f), 4);
    }
}
