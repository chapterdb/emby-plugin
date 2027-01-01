using System;
using System.Globalization;
using System.IO;

namespace ChapterDB.Emby.Core.Hashing
{
    /// <summary>
    /// OpenSubtitles hash: the file size plus the 64-bit little-endian sums of the first and last
    /// 64 KiB, zero-padded to whole words. It reads 128 KiB at most and never uploads anything:
    /// only the resulting 16 hex digits are sent to ChapterDB. Must equal what ChapterDB Connect
    /// and the Jellyfin plugin compute, byte for byte, or exact-file lookups miss.
    /// </summary>
    public static class OsHash
    {
        private const int Chunk = 64 * 1024;

        public static string Compute(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.RandomAccess))
            {
                return Compute(stream);
            }
        }

        public static string Compute(Stream stream)
        {
            long size = stream.Length;
            ulong hash = unchecked((ulong)size);
            unchecked
            {
                hash += SumWords(ReadUpTo(stream, 0, Chunk));
                hash += SumWords(ReadUpTo(stream, Math.Max(0, size - Chunk), Chunk));
            }

            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        private static byte[] ReadUpTo(Stream stream, long offset, int count)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            var buf = new byte[count];
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buf, total, count - total);
                if (n == 0)
                {
                    break;
                }

                total += n;
            }

            int padded = (total + 7) / 8 * 8;
            Array.Resize(ref buf, padded);
            return buf;
        }

        private static ulong SumWords(byte[] buf)
        {
            ulong sum = 0;
            unchecked
            {
                for (int i = 0; i < buf.Length; i += 8)
                {
                    sum += BitConverter.IsLittleEndian
                        ? BitConverter.ToUInt64(buf, i)
                        : ReverseToUInt64(buf, i);
                }
            }

            return sum;
        }

        private static ulong ReverseToUInt64(byte[] buf, int i)
        {
            ulong v = 0;
            for (int b = 7; b >= 0; b--)
            {
                v = (v << 8) | buf[i + b];
            }

            return v;
        }
    }
}
