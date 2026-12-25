using Scrinium.Search.Extraction;
using Scrinium.Search.Scan;
using Xunit;

namespace Scrinium.Core.Tests;

/// <summary>The two encoders of the scanned pages, read back by others: a decoder written here from T.88 for JBIG2, and LaminaPDF for JPEG 2000 and the whole page.</summary>
public class ScanCodecTests
{
    // ---- JBIG2 ----

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(7, 40)]
    [InlineData(64, 64)]
    [InlineData(333, 217)]
    public void TheMaskComesBackExactly(int width, int height)
    {
        var random = new Random(width * 31 + height);
        foreach (var share in new[] { 0.0, 0.03, 0.5, 1.0 })
        {
            var stride = (width + 7) / 8;
            var rows = new byte[stride * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    if (random.NextDouble() < share || (x / 9 + y / 5) % 7 == 0 && share < 1 && share > 0) rows[y * stride + x / 8] |= (byte)(0x80 >> x % 8);
            Assert.Equal(rows, Decode(Jbig2Encoder.Encode(rows, width, height), width, height));
        }
    }

    /// <summary>Windows.Data.Pdf fills the page with noise when the shortcut for repeated lines is on.</summary>
    [Fact]
    public void TheMaskDoesNotUseWhatWindowsReadsWrong() => Assert.Equal(0, Jbig2Encoder.Encode(new byte[8], 8, 8)[11 + 19 + 11 + 17]);

    static byte[] Decode(byte[] data, int width, int height)
    {
        const int Header = 11, Page = 19, Region = 18 + 8;
        Assert.Equal(48, data[4]);
        Assert.Equal(38, data[Header + Page + 4]);
        var reader = new MqDecoder(data, Header + Page + Header + Region, 1 << 16);
        var stride = (width + 7) / 8;
        var rows = new byte[stride * height];
        int At(int x, int y) => x < 0 || y < 0 || x >= width ? 0 : rows[y * stride + x / 8] >> 7 - x % 8 & 1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var context = 0;
                for (var k = -2; k <= 2; k++) context = context << 1 | At(x + k, y - 2);
                for (var k = -3; k <= 3; k++) context = context << 1 | At(x + k, y - 1);
                for (var k = -4; k <= -1; k++) context = context << 1 | At(x + k, y);
                if (reader.Next(context) != 0) rows[y * stride + x / 8] |= (byte)(0x80 >> x % 8);
            }
        return rows;
    }

    /// <summary>T.88, annex E.3.</summary>
    sealed class MqDecoder
    {
        static readonly (int Odds, int Likely, int Unlikely, bool Switch)[] States =
        {
            (0x5601, 1, 1, true), (0x3401, 2, 6, false), (0x1801, 3, 9, false), (0x0AC1, 4, 12, false), (0x0521, 5, 29, false), (0x0221, 38, 33, false), (0x5601, 7, 6, true),
            (0x5401, 8, 14, false), (0x4801, 9, 14, false), (0x3801, 10, 14, false), (0x3001, 11, 17, false), (0x2401, 12, 18, false), (0x1C01, 13, 20, false), (0x1601, 29, 21, false),
            (0x5601, 15, 14, true), (0x5401, 16, 14, false), (0x5101, 17, 15, false), (0x4801, 18, 16, false), (0x3801, 19, 17, false), (0x3401, 20, 18, false), (0x3001, 21, 19, false),
            (0x2801, 22, 19, false), (0x2401, 23, 20, false), (0x2201, 24, 21, false), (0x1C01, 25, 22, false), (0x1801, 26, 23, false), (0x1601, 27, 24, false), (0x1401, 28, 25, false),
            (0x1201, 29, 26, false), (0x1101, 30, 27, false), (0x0AC1, 31, 28, false), (0x09C1, 32, 29, false), (0x08A1, 33, 30, false), (0x0521, 34, 31, false), (0x0441, 35, 32, false),
            (0x02A1, 36, 33, false), (0x0221, 37, 34, false), (0x0141, 38, 35, false), (0x0111, 39, 36, false), (0x0085, 40, 37, false), (0x0049, 41, 38, false), (0x0025, 42, 39, false),
            (0x0015, 43, 40, false), (0x0009, 44, 41, false), (0x0005, 45, 42, false), (0x0001, 45, 43, false), (0x5601, 46, 46, false),
        };
        readonly byte[] _data; readonly int[] _state, _likely;
        int _at, _count; uint _c, _a = 0x8000;

        public MqDecoder(byte[] data, int from, int contexts)
        {
            (_data, _at, _state, _likely) = (data, from, new int[contexts], new int[contexts]);
            _c = (uint)Byte(_at) << 16;
            More();
            _c <<= 7; _count -= 7;
        }

        int Byte(int i) => i < _data.Length ? _data[i] : 0xFF;

        void More()
        {
            if (Byte(_at) == 0xFF)
            {
                if (Byte(_at + 1) > 0x8F) { _c += 0xFF00; _count = 8; }
                else { _at++; _c += (uint)Byte(_at) << 9; _count = 7; }
            }
            else { _at++; _c += (uint)Byte(_at) << 8; _count = 8; }
        }

        public int Next(int context)
        {
            var (odds, likely, unlikely, turns) = States[_state[context]];
            _a -= (uint)odds;
            bool usual;
            if (_c >> 16 < odds) { usual = _a < odds; _a = (uint)odds; }
            else
            {
                _c -= (uint)odds << 16;
                if ((_a & 0x8000) != 0) return _likely[context];
                usual = _a >= odds;
            }
            var bit = usual ? _likely[context] : 1 - _likely[context];
            if (!usual && turns) _likely[context] ^= 1;
            _state[context] = usual ? likely : unlikely;
            do { if (_count == 0) More(); _a <<= 1; _c <<= 1; _count--; } while ((_a & 0x8000) == 0);
            return bit;
        }
    }

    // ---- JPEG 2000 and the whole page ----

    static byte[] Picture(int width, int height)
    {
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 3;
                rgb[i] = (byte)(40 + 180 * x / width); rgb[i + 1] = (byte)(200 - 150 * y / height); rgb[i + 2] = (byte)(x * 4 / width % 2 == 0 ? 60 : 190);
            }
        return rgb;
    }

    /// <summary>A page that is only this picture, drawn at its own size.</summary>
    static LaminaPdf.RenderedImage Drawn(byte[] picture, int width, int height, bool gray)
    {
        var file = Path.Combine(Path.GetTempPath(), "scrinium-j2k-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            var writer = new ScanPdfWriter();
            writer.AddPage(new MrcPage { WidthPt = width, HeightPt = height, Gray = gray, Background = picture, BackgroundWidth = width, BackgroundHeight = height }, null, 0);
            writer.Save(file);
            using var pages = LaminaPages.Open(file, CancellationToken.None);
            return pages.Draw(0, width, CancellationToken.None);
        }
        finally { File.Delete(file); }
    }

    // Sizes of one pixel, odd ones, and past a block of 64 at every level
    [Theory]
    [InlineData(1, 1, false)]
    [InlineData(8, 8, true)]
    [InlineData(17, 5, false)]
    [InlineData(65, 129, false)]
    [InlineData(500, 333, true)]
    [InlineData(1300, 901, false)]
    public void ThePictureLooksTheSame(int width, int height, bool gray)
    {
        if (!LaminaPages.Available) return;
        var rgb = Picture(width, height);
        var made = Drawn(Jpeg2000Encoder.Encode(rgb, width, height, gray, 60), width, height, gray);
        Assert.Equal((width, height), (made.Width, made.Height));
        double error = 0;
        for (var i = 0; i < width * height; i++)
        {
            int r = rgb[i * 3], g = rgb[i * 3 + 1], b = rgb[i * 3 + 2];
            if (gray) r = g = b = (299 * r + 587 * g + 114 * b) / 1000;
            error += Math.Abs(made.Rgba[i * 4] - r) + Math.Abs(made.Rgba[i * 4 + 1] - g) + Math.Abs(made.Rgba[i * 4 + 2] - b);
        }
        Assert.InRange(error / (width * height * 3), 0, 6);
    }

    [Fact]
    public void MoreQualityTakesMoreAndAnEvenPaperAlmostNothing()
    {
        var random = new Random(1);
        var noise = Picture(400, 300);
        for (var i = 0; i < noise.Length; i++) noise[i] = (byte)Math.Clamp(noise[i] + random.Next(-25, 26), 0, 255);
        int Size(byte[] rgb, int quality) => Jpeg2000Encoder.Encode(rgb, 400, 300, false, quality).Length;
        Assert.True(Size(noise, 35) < Size(noise, 60) && Size(noise, 60) < Size(noise, 90));
        Assert.InRange(Size(Enumerable.Repeat((byte)240, 400 * 300 * 3).ToArray(), 60), 100, 400);
    }
}
