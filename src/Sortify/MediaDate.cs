using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Sortify
{
    /// <summary>
    /// Reads the date a photo or video was taken from inside the file, without any extra libraries.
    /// Supports JPEG, HEIC/HEIF/AVIF and TIFF-based RAW files (EXIF "DateTimeOriginal"),
    /// and MOV/MP4 videos (the "created" time in the movie header).
    /// Returns null when the file has no usable date; callers then fall back to "Date modified".
    /// </summary>
    public static class MediaDate
    {
        public static DateTime? Read(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.RandomAccess))
                {
                    var head = ReadAt(fs, 0, 16);
                    if (head.Length < 12) return null;

                    if (head[0] == 0xFF && head[1] == 0xD8) return FromJpeg(fs);
                    if ((head[0] == 'I' && head[1] == 'I' && head[2] == 42 && head[3] == 0) ||
                        (head[0] == 'M' && head[1] == 'M' && head[2] == 0 && head[3] == 42))
                    {
                        var tiff = ReadAt(fs, 0, (int)Math.Min(fs.Length, 1 << 20));
                        return FromTiff(tiff, 0);
                    }
                    if (LooksLikeIsoBmff(head)) return FromIsoBmff(fs);
                }
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ helpers

        static byte[] ReadAt(Stream s, long offset, int count)
        {
            if (offset < 0 || offset >= s.Length) return new byte[0];
            count = (int)Math.Min(count, s.Length - offset);
            var buf = new byte[count];
            s.Position = offset;
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, read, count - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < count) Array.Resize(ref buf, read);
            return buf;
        }

        static uint BE32(byte[] b, int i) => (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]);
        static ushort BE16(byte[] b, int i) => (ushort)(b[i] << 8 | b[i + 1]);
        static ulong BE64(byte[] b, int i) => (ulong)BE32(b, i) << 32 | BE32(b, i + 4);

        static ulong BEn(byte[] b, ref int i, int size)
        {
            ulong v = 0;
            for (int k = 0; k < size; k++) v = v << 8 | b[i + k];
            i += size;
            return v;
        }

        static string FourCC(byte[] b, int i) => Encoding.ASCII.GetString(b, i, 4);

        static bool Sane(DateTime d) => d.Year >= 1990 && d <= DateTime.Now.AddDays(2);

        // ------------------------------------------------------------------ EXIF / TIFF

        /// <summary>Reads DateTimeOriginal (or DateTimeDigitized, or DateTime) from a TIFF block.</summary>
        public static DateTime? FromTiff(byte[] b, int start)
        {
            if (start + 8 > b.Length) return null;
            bool le = b[start] == 'I';
            Func<int, int> u16 = i => i + 2 > b.Length ? -1 : (le ? b[i] | b[i + 1] << 8 : b[i] << 8 | b[i + 1]);
            Func<int, long> u32 = i => i + 4 > b.Length ? -1 :
                (le ? (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24) : BE32(b, i));

            var found = new Dictionary<int, DateTime>();
            long ifd0 = u32(start + 4);
            long exifIfd = -1;
            foreach (var pass in new[] { 0, 1 })
            {
                long ifd = pass == 0 ? ifd0 : exifIfd;
                if (ifd <= 0) continue;
                int p = start + (int)ifd;
                int n = u16(p);
                if (n <= 0 || n > 1000) continue;
                for (int e = 0; e < n; e++)
                {
                    int entry = p + 2 + e * 12;
                    if (entry + 12 > b.Length) break;
                    int tag = u16(entry);
                    if (tag == 0x8769) exifIfd = u32(entry + 8);
                    else if (tag == 0x9003 || tag == 0x9004 || tag == 0x0132)
                    {
                        long count = u32(entry + 4);
                        if (count < 19 || count > 64) continue;
                        int off = start + (int)u32(entry + 8);
                        if (off < 0 || off + 19 > b.Length) continue;
                        string s = Encoding.ASCII.GetString(b, off, 19);
                        if (DateTime.TryParseExact(s, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && Sane(d))
                            found[tag] = d;
                    }
                }
            }
            foreach (var tag in new[] { 0x9003, 0x9004, 0x0132 })
                if (found.TryGetValue(tag, out var d)) return d;
            return null;
        }

        static DateTime? FromJpeg(Stream fs)
        {
            long pos = 2;
            for (int guard = 0; guard < 64; guard++)
            {
                var m = ReadAt(fs, pos, 4);
                if (m.Length < 4 || m[0] != 0xFF) return null;
                int marker = m[1];
                if (marker == 0xDA || marker == 0xD9) return null;   // image data starts: no EXIF
                int len = BE16(m, 2);
                if (marker == 0xE1 && len > 8)
                {
                    var seg = ReadAt(fs, pos + 4, len - 2);
                    if (seg.Length > 6 && seg[0] == 'E' && seg[1] == 'x' && seg[2] == 'i' && seg[3] == 'f' && seg[4] == 0)
                        return FromTiff(seg, 6);
                }
                pos += 2 + len;
            }
            return null;
        }

        // ------------------------------------------------------------------ ISO media (HEIC, MOV, MP4)

        static bool LooksLikeIsoBmff(byte[] h)
        {
            string t = Encoding.ASCII.GetString(h, 4, 4);
            return t == "ftyp" || t == "moov" || t == "mdat" || t == "wide" || t == "free" || t == "skip" || t == "pnot";
        }

        struct Box { public string Type; public long Start, DataStart, End; }

        static IEnumerable<Box> Boxes(Stream s, long from, long to)
        {
            long pos = from;
            int guard = 0;
            while (pos + 8 <= to && guard++ < 10000)
            {
                var h = ReadAt(s, pos, 16);
                if (h.Length < 8) yield break;
                long size = BE32(h, 0);
                string type = FourCC(h, 4);
                long header = 8;
                if (size == 1) { if (h.Length < 16) yield break; size = (long)BE64(h, 8); header = 16; }
                else if (size == 0) size = to - pos;
                if (size < header) yield break;
                yield return new Box { Type = type, Start = pos, DataStart = pos + header, End = Math.Min(pos + size, to) };
                pos += size;
            }
        }

        static DateTime? FromIsoBmff(Stream fs)
        {
            foreach (var box in Boxes(fs, 0, fs.Length))
            {
                if (box.Type == "meta")
                {
                    var d = FromHeifMeta(fs, box);
                    if (d != null) return d;
                }
                else if (box.Type == "moov")
                {
                    foreach (var child in Boxes(fs, box.DataStart, box.End))
                    {
                        if (child.Type != "mvhd") continue;
                        var b = ReadAt(fs, child.DataStart, 12);
                        if (b.Length < 12) return null;
                        ulong secs = b[0] == 1 ? BE64(b, 4) : BE32(b, 4);
                        if (secs == 0) return null;
                        var utc = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(secs);
                        var local = utc.ToLocalTime();
                        return Sane(local) ? local : (DateTime?)null;
                    }
                }
            }
            return null;
        }

        /// <summary>Finds the EXIF item in a HEIF "meta" box (via iinf + iloc) and reads its date.</summary>
        static DateTime? FromHeifMeta(Stream fs, Box meta)
        {
            if (meta.End - meta.DataStart > (4 << 20)) return null;
            long childStart = meta.DataStart + 4; // full box: version + flags
            uint exifId = 0;
            byte[] iloc = null;
            foreach (var child in Boxes(fs, childStart, meta.End))
            {
                if (child.Type == "iinf")
                {
                    var b = ReadAt(fs, child.DataStart, (int)(child.End - child.DataStart));
                    int ver = b[0];
                    int p = 4 + (ver == 0 ? 2 : 4);
                    while (p + 8 <= b.Length)
                    {
                        long size = BE32(b, p);
                        if (size < 8 || p + size > b.Length) break;
                        if (FourCC(b, p + 4) == "infe")
                        {
                            int v = b[p + 8];
                            int q = p + 12;
                            if (v >= 2)
                            {
                                uint id = v == 2 ? BE16(b, q) : BE32(b, q);
                                q += v == 2 ? 2 : 4;
                                q += 2; // protection index
                                if (q + 4 <= b.Length && FourCC(b, q) == "Exif") exifId = id;
                            }
                        }
                        p += (int)size;
                    }
                }
                else if (child.Type == "iloc")
                {
                    iloc = ReadAt(fs, child.DataStart, (int)(child.End - child.DataStart));
                }
            }
            if (exifId == 0 || iloc == null) return null;

            int version = iloc[0];
            int i = 4;
            int offsetSize = iloc[i] >> 4, lengthSize = iloc[i] & 15;
            int baseOffsetSize = iloc[i + 1] >> 4, indexSize = version >= 1 ? iloc[i + 1] & 15 : 0;
            i += 2;
            uint itemCount = version < 2 ? BE16(iloc, i) : BE32(iloc, i);
            i += version < 2 ? 2 : 4;
            for (uint n = 0; n < itemCount && i < iloc.Length; n++)
            {
                uint id = version < 2 ? BE16(iloc, i) : BE32(iloc, i);
                i += version < 2 ? 2 : 4;
                int construction = 0;
                if (version >= 1) { construction = iloc[i + 1] & 15; i += 2; }
                i += 2; // data reference index
                long baseOffset = (long)BEn(iloc, ref i, baseOffsetSize);
                int extents = BE16(iloc, i);
                i += 2;
                long firstOffset = -1, firstLength = 0;
                for (int e = 0; e < extents; e++)
                {
                    if (version >= 1 && indexSize > 0) BEn(iloc, ref i, indexSize);
                    long off = (long)BEn(iloc, ref i, offsetSize);
                    long len = (long)BEn(iloc, ref i, lengthSize);
                    if (e == 0) { firstOffset = off; firstLength = len; }
                }
                if (id != exifId) continue;
                if (construction != 0 || firstOffset < 0) return null;
                long start = baseOffset + firstOffset;
                int want = (int)Math.Min(firstLength > 0 ? firstLength : 65536, 1 << 20);
                var data = ReadAt(fs, start, want);
                if (data.Length < 8) return null;
                int tiffStart = 4 + (int)BE32(data, 0);
                return FromTiff(data, tiffStart);
            }
            return null;
        }
    }
}
