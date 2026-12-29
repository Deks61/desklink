using DeskLink.Core;
using Xunit;

namespace DeskLink.Tests;

public sealed class QrCodeGeneratorTests
{
    [Theory]
    [InlineData("http://192.168.1.42:8765/pair?token=AbCdEf123456")]
    [InlineData("https://example-random-subdomain.trycloudflare.com/pair?token=0123456789abcdefABCDEF_-")]
    [InlineData("https://very-long-subdomain-name-1234567890.lhr.life/pair?token=abcdefghijklmnopqrstuvwxyz0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
    public void Encode_ProducesValidStructureAndBitmap(string url)
    {
        var matrix = QrCodeGenerator.Encode(url);
        Assert.InRange(matrix.Version, 1, 10);
        Assert.Equal(17 + 4 * matrix.Version, matrix.Size);

        // Verify all 3 7x7 finder patterns.
        AssertFinderPattern(matrix, 0, 0);
        AssertFinderPattern(matrix, matrix.Size - 7, 0);
        AssertFinderPattern(matrix, 0, matrix.Size - 7);

        // Verify alternating timing patterns along row 6 and col 6.
        for (int i = 8; i < matrix.Size - 8; i++)
        {
            Assert.Equal(i % 2 == 0, matrix.GetModule(i, 6));
            Assert.Equal(i % 2 == 0, matrix.GetModule(6, i));
        }

        // Dark module check.
        Assert.True(matrix.GetModule(8, 4 * matrix.Version + 9));

        using var bmp = QrCodeGenerator.RenderBitmap(url, pixelsPerModule: 4, quietZone: 4);
        int expected = (matrix.Size + 8) * 4;
        Assert.Equal(expected, bmp.Width);
        Assert.Equal(expected, bmp.Height);
    }

    private static void AssertFinderPattern(QrMatrix matrix, int ox, int oy)
    {
        for (int dy = 0; dy < 7; dy++)
        {
            for (int dx = 0; dx < 7; dx++)
            {
                int dist = Math.Max(Math.Abs(dx - 3), Math.Abs(dy - 3));
                bool expectedDark = dist != 2;
                Assert.Equal(expectedDark, matrix.GetModule(ox + dx, oy + dy));
            }
        }
    }
}
