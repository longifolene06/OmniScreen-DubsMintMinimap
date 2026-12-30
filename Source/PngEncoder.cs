// AI 辅助生成
using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace OmniScreenDubsMintMinimap
{
    /// <summary>
    /// 零外部依赖的纯 C# RGBA32 PNG 编码器（可在后台线程压缩，不阻塞 RimWorld 主线程）。
    /// </summary>
    public static class PngEncoder
    {
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        private static readonly uint[] CrcTable = BuildCrcTable();

        public static readonly byte[] Transparent1x1Png = EncodeRgbaTopDown(new byte[] { 0, 0, 0, 0 }, 1, 1);

        public static byte[] EncodeRgbaTopDown(byte[] rgbaTopDown, int width, int height)
        {
            if (rgbaTopDown == null || width <= 0 || height <= 0)
                throw new ArgumentException("Invalid RGBA buffer or dimensions.");

            int stride = width * 4;
            if (rgbaTopDown.Length < stride * height)
                throw new ArgumentException("RGBA buffer is smaller than width * height * 4.");

            // Add PNG filter byte (0 = None) at the start of each scanline
            byte[] rawScanlines = new byte[height * (1 + stride)];
            for (int y = 0; y < height; y++)
            {
                int dstOffset = y * (1 + stride);
                rawScanlines[dstOffset] = 0;
                Buffer.BlockCopy(rgbaTopDown, y * stride, rawScanlines, dstOffset + 1, stride);
            }

            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    zlib.Write(rawScanlines, 0, rawScanlines.Length);
                }
                compressed = ms.ToArray();
            }

            using (var output = new MemoryStream(compressed.Length + 128))
            {
                output.Write(PngSignature, 0, PngSignature.Length);

                byte[] ihdr = new byte[13];
                WriteBigEndian(ihdr, 0, (uint)width);
                WriteBigEndian(ihdr, 4, (uint)height);
                ihdr[8] = 8;  // bit depth
                ihdr[9] = 6;  // color type: RGBA
                ihdr[10] = 0; // compression
                ihdr[11] = 0; // filter
                ihdr[12] = 0; // interlace
                WriteChunk(output, "IHDR", ihdr);
                WriteChunk(output, "IDAT", compressed);
                WriteChunk(output, "IEND", Array.Empty<byte>());

                return output.ToArray();
            }
        }

        public static string ComputeETag(byte[] data)
        {
            if (data == null)
                return "\"0\"";

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(18);
                sb.Append('"');
                for (int i = 0; i < 8; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                sb.Append('"');
                return sb.ToString();
            }
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            byte[] lenBytes = new byte[4];
            WriteBigEndian(lenBytes, 0, (uint)data.Length);
            stream.Write(lenBytes, 0, 4);

            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            stream.Write(typeBytes, 0, 4);
            if (data.Length > 0)
            {
                stream.Write(data, 0, data.Length);
            }

            uint crc = ComputeCrc(typeBytes, data);
            byte[] crcBytes = new byte[4];
            WriteBigEndian(crcBytes, 0, crc);
            stream.Write(crcBytes, 0, 4);
        }

        private static void WriteBigEndian(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)((val >> 24) & 0xFF);
            buf[offset + 1] = (byte)((val >> 16) & 0xFF);
            buf[offset + 2] = (byte)((val >> 8) & 0xFF);
            buf[offset + 3] = (byte)(val & 0xFF);
        }

        private static uint ComputeCrc(byte[] typeBytes, byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < typeBytes.Length; i++)
            {
                crc = CrcTable[(crc ^ typeBytes[i]) & 0xFF] ^ (crc >> 8);
            }
            for (int i = 0; i < data.Length; i++)
            {
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }

        private static uint[] BuildCrcTable()
        {
            uint[] table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }
    }
}
