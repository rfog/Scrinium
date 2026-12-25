using System.IO;

namespace Scrinium.Search.Scan
{
    /// <summary>
    /// JBIG2 (T.88) encoder for 1-bit images, as a PDF embeds them (/JBIG2Decode): the whole image as one generic region, each pixel written with the odds given
    /// by the 16 around it. Nothing is lost, and the ink mask of a page takes about a quarter less than with CCITT G4.
    /// It does not use the symbol dictionary of the format, which draws alike letters with one of them and can change a digit into another.
    /// </summary>
    public static class Jbig2Encoder
    {
        /// <param name="rows">Packed rows, most significant bit first, 1 = black (ink); each row padded to a whole byte.</param>
        public static byte[] Encode(byte[] rows, int width, int height)
        {
            var data = Region(rows, width, height);
            using (var f = new MemoryStream())
            {
                Segment(f, 0, 48, 19); // page information
                Number(f, width); Number(f, height); Number(f, 0); Number(f, 0);
                f.Write(new byte[] { 0, 0, 0 }, 0, 3);

                Segment(f, 1, 38, 26 + data.Length + 2); // immediate generic region
                Number(f, width); Number(f, height); Number(f, 0); Number(f, 0);
                // Arithmetic coding with template 0. NOT the shortcut for repeated lines (bit 3, TPGDON): Windows.Data.Pdf loses its way with it and fills the page with noise
                f.Write(new byte[] { 0, 0, 0x03, 0xFF, 0xFD, 0xFF, 0x02, 0xFE, 0xFE, 0xFE }, 0, 10);
                f.Write(data, 0, data.Length);
                f.WriteByte(0xFF); f.WriteByte(0xAC);
                return f.ToArray();
            }
        }

        static byte[] Region(byte[] rows, int width, int height)
        {
            var coder = new MqEncoder(1 << 16);
            // The two lines above and the one being written, a byte per pixel, with white around
            const int Left = 4;
            byte[] far = new byte[width + 9], near = new byte[width + 9], line = new byte[width + 9];
            var stride = (width + 7) / 8;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++) line[x + Left] = (byte)((rows[y * stride + (x >> 3)] >> (7 - (x & 7))) & 1);
                int a = far[Left] << 1 | far[Left + 1], b = near[Left] << 2 | near[Left + 1] << 1 | near[Left + 2], c = 0;
                for (var x = Left; x < width + Left; x++)
                {
                    a = (a << 1 | far[x + 2]) & 0x1F;
                    b = (b << 1 | near[x + 3]) & 0x7F;
                    int bit = line[x];
                    coder.Encode(a << 11 | b << 4 | c, bit);
                    c = (c << 1 | bit) & 0x0F;
                }
                var spare = far; far = near; near = line; line = spare;
            }
            return coder.Finish();
        }

        static void Segment(Stream f, int number, byte type, int length)
        {
            Number(f, number);
            f.WriteByte(type); f.WriteByte(0); f.WriteByte(1); // refers to no other, belongs to page 1
            Number(f, length);
        }

        static void Number(Stream f, int v) { f.WriteByte((byte)(v >> 24)); f.WriteByte((byte)(v >> 16)); f.WriteByte((byte)(v >> 8)); f.WriteByte((byte)v); }
    }
}
