// Reads EXIF and finds the embedded JPEG previews of photo files without decoding any image data.
// RAW files are never demosaiced: CR2/NEF/ARW/DNG/ORF/RW2/PEF are walked as TIFF, CR3 as ISO-BMFF boxes,
// RAF through its header, JPEG through its EXIF thumbnail and MPF preview.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace vPhoto
{
    // A JPEG stream somewhere inside a file. W/H are the stored (not yet rotated) dimensions.
    class JpegRef
    {
        public long Off;
        public long Len;
        public int W, H;
        public bool WholeFile;     // the file itself, decoded by WIC (JPEG, PNG, TIFF, HEIC...)
        public string Path;        // which file (RAW or its JPEG twin)

        public int Long { get { return Math.Max(W, H); } }
    }

    class PhotoMeta
    {
        public DateTime Taken = DateTime.MinValue;
        public int Orientation = 1;
        public string Make = "", Model = "", Serial = "", Lens = "";
        public int Iso;
        public double Exposure, FNumber, Focal;
        public int FullW, FullH;

        public string Camera { get { return Serial.Length > 0 ? Serial : (Make + " " + Model).Trim(); } }

        // Names shown in the camera and lens filters.
        public string CameraName { get { string m = Model.Length > 0 ? Model : Make; return m.Length > 0 ? m : "Unknown camera"; } }
        public string LensName { get { return Lens.Length > 0 ? Lens : "Unknown lens"; } }
    }

    class ProbeResult
    {
        public PhotoMeta Meta = new PhotoMeta();
        public JpegRef Thumb;      // small, for the grid while the real thumbnail is not made yet
        public JpegRef Preview;    // largest embedded preview (or the file itself): the source for 100% zoom
        public JpegRef Mid;        // cheapest source with a long edge >= 1500 px: the source of the 1600 px working preview
        public readonly List<JpegRef> Cands = new List<JpegRef>();
        public byte[] ThumbBytes;  // the small thumbnail, read while the file is open anyway
    }

    // Random-access reader with a fixed head buffer (most headers live there) and a small moving window.
    class Src : IDisposable
    {
        readonly FileStream fs;
        readonly byte[] head;
        readonly byte[] win = new byte[16384];
        long winOff = -1;
        int winLen;
        public readonly long Length;
        public readonly string Path;

        public Src(string path, int headSize)
        {
            Path = path;
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
            Length = fs.Length;
            head = new byte[(int)Math.Min(headSize, Length)];
            ReadFully(0, head, head.Length);
        }

        void ReadFully(long off, byte[] buf, int len)
        {
            fs.Position = off;
            int got = 0;
            while (got < len)
            {
                int n = fs.Read(buf, got, len - got);
                if (n <= 0) break;
                got += n;
            }
        }

        public int B(long o)
        {
            if (o < 0 || o >= Length) throw new EndOfStreamException();
            if (o < head.Length) return head[o];
            if (o < winOff || o >= winOff + winLen)
            {
                winOff = o;
                winLen = (int)Math.Min(win.Length, Length - o);
                ReadFully(winOff, win, winLen);
            }
            return win[o - winOff];
        }

        public byte[] Read(long off, long len)
        {
            if (off < 0 || len <= 0 || off + len > Length) throw new EndOfStreamException();
            byte[] r = new byte[len];
            if (off + len <= head.Length) Buffer.BlockCopy(head, (int)off, r, 0, (int)len);
            else ReadFully(off, r, (int)len);
            return r;
        }

        public int U16BE(long o) { return B(o) << 8 | B(o + 1); }
        public uint U32BE(long o) { return (uint)(B(o) << 24 | B(o + 1) << 16 | B(o + 2) << 8 | B(o + 3)); }

        public string Ascii(long o, int n)
        {
            StringBuilder sb = new StringBuilder(n);
            for (int i = 0; i < n; i++) sb.Append((char)B(o + i));
            return sb.ToString();
        }

        public bool Match(long o, string s)
        {
            if (o + s.Length > Length) return false;
            for (int i = 0; i < s.Length; i++) if (B(o + i) != s[i]) return false;
            return true;
        }

        public void Dispose() { fs.Dispose(); }
    }

    struct IfdEntry
    {
        public int Tag, Type;
        public long Count;
        public long Pos;   // absolute position of the value data
    }

    // One TIFF structure (whole file, EXIF APP1 block, CR3 CMT box or MPF block).
    class Tiff
    {
        readonly Src s;
        public readonly long Base;
        readonly bool le;

        public Tiff(Src src, long tiffBase)
        {
            s = src;
            Base = tiffBase;
            le = s.B(Base) == 'I';
        }

        public int U16(long o) { return le ? (s.B(o) | s.B(o + 1) << 8) : (s.B(o) << 8 | s.B(o + 1)); }
        public uint U32(long o)
        {
            return le ? (uint)(s.B(o) | s.B(o + 1) << 8 | s.B(o + 2) << 16 | s.B(o + 3) << 24)
                      : (uint)(s.B(o) << 24 | s.B(o + 1) << 16 | s.B(o + 2) << 8 | s.B(o + 3));
        }

        public long FirstIfd { get { return Base + U32(Base + 4); } }

        static int TypeSize(int t)
        {
            switch (t) { case 1: case 2: case 6: case 7: return 1; case 3: case 8: return 2; case 4: case 9: case 11: case 13: return 4; case 5: case 10: case 12: return 8; }
            return 1;
        }

        // Reads the entries of one IFD; next = absolute offset of the next IFD or 0.
        public List<IfdEntry> Ifd(long off, out long next)
        {
            List<IfdEntry> list = new List<IfdEntry>();
            next = 0;
            int n = U16(off);
            if (n <= 0 || n > 1000) return list;
            for (int i = 0; i < n; i++)
            {
                long e = off + 2 + i * 12;
                IfdEntry en = new IfdEntry();
                en.Tag = U16(e);
                en.Type = U16(e + 2);
                en.Count = U32(e + 4);
                long size = en.Count * TypeSize(en.Type);
                en.Pos = size <= 4 ? e + 8 : Base + U32(e + 8);
                list.Add(en);
            }
            uint nx = U32(off + 2 + n * 12);
            next = nx == 0 ? 0 : Base + nx;
            return list;
        }

        public long Int(IfdEntry e, int i)
        {
            switch (e.Type)
            {
                case 1: case 7: return s.B(e.Pos + i);
                case 3: return U16(e.Pos + i * 2);
                case 8: return (short)U16(e.Pos + i * 2);
                case 9: return (int)U32(e.Pos + i * 4);
                default: return U32(e.Pos + i * 4);
            }
        }

        public double Real(IfdEntry e)
        {
            if (e.Type == 5 || e.Type == 10)
            {
                double num = e.Type == 5 ? (double)U32(e.Pos) : (double)(int)U32(e.Pos);
                double den = e.Type == 5 ? (double)U32(e.Pos + 4) : (double)(int)U32(e.Pos + 4);
                return den == 0 ? 0 : num / den;
            }
            return Int(e, 0);
        }

        public string Str(IfdEntry e)
        {
            int n = (int)Math.Min(e.Count, 256);
            StringBuilder sb = new StringBuilder(n);
            for (int i = 0; i < n; i++)
            {
                int c = s.B(e.Pos + i);
                if (c == 0) break;
                sb.Append((char)c);
            }
            return sb.ToString().Trim();
        }
    }

    static class MetaReader
    {
        static readonly string[] RawExt = { ".cr2", ".cr3", ".crw", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".dng", ".raf", ".orf", ".rw2", ".pef", ".srw", ".x3f", ".3fr", ".iiq", ".rwl" };
        static readonly string[] JpegExt = { ".jpg", ".jpeg", ".jpe", ".jfif" };
        static readonly string[] OtherExt = { ".png", ".tif", ".tiff", ".heic", ".heif", ".hif", ".avif", ".webp", ".bmp", ".dib", ".gif", ".ico", ".jxr", ".wdp" };
        public static IEnumerable<string> AllExt() { foreach (string e in JpegExt) yield return e; foreach (string e in OtherExt) yield return e; foreach (string e in RawExt) yield return e; }

        public static bool IsRaw(string ext) { return Array.IndexOf(RawExt, ext.ToLowerInvariant()) >= 0; }
        public static bool IsJpeg(string ext) { return Array.IndexOf(JpegExt, ext.ToLowerInvariant()) >= 0; }
        public static bool IsImage(string ext) { string e = ext.ToLowerInvariant(); return IsRaw(e) || IsJpeg(e) || Array.IndexOf(OtherExt, e) >= 0; }

        public static ProbeResult Probe(string path)
        {
            ProbeResult r = new ProbeResult();
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            using (Src s = new Src(path, 64 * 1024))
            {
                try
                {
                    if (s.Length >= 16 && s.Match(4, "ftyp")) Cr3(s, r);
                    else if (s.Match(0, "FUJIFILMCCD-RAW")) Raf(s, r);
                    else if (s.Length > 4 && s.B(0) == 0xFF && s.B(1) == 0xD8)
                    {
                        int w, h;
                        if (JpegInfo(s, 0, s.Length, out w, out h, r))
                            r.Cands.Add(new JpegRef { Off = 0, Len = s.Length, W = w, H = h, WholeFile = true, Path = path });
                    }
                    else if (s.Length > 8 && (s.Match(0, "II") || s.Match(0, "MM"))) TiffFile(s, r);
                }
                catch (EndOfStreamException) { }

                Pick(s, r);
                if (r.Thumb != null && r.Thumb.Len < 600 * 1024)
                    try { r.ThumbBytes = s.Read(r.Thumb.Off, r.Thumb.Len); } catch (EndOfStreamException) { }
            }
            // Formats with no usable embedded JPEG (PNG, TIFF, HEIC, some RAWs): decode the file itself through WIC.
            if (r.Preview == null && !IsRaw(ext))
                r.Preview = r.Mid = new JpegRef { Off = 0, Len = new FileInfo(path).Length, WholeFile = true, Path = path, W = r.Meta.FullW, H = r.Meta.FullH };
            if (r.Meta.FullW == 0 && r.Preview != null) { r.Meta.FullW = r.Preview.W; r.Meta.FullH = r.Preview.H; }
            return r;
        }

        // Validates the candidates (baseline JPEG, readable SOF) and chooses the smallest and the largest.
        static void Pick(Src s, ProbeResult r)
        {
            JpegRef small = null, big = null;
            foreach (JpegRef c in r.Cands)
            {
                c.Path = s.Path;
                if (c.W == 0)
                {
                    int w, h;
                    try { if (!JpegInfo(s, c.Off, Math.Min(s.Length, c.Off + c.Len), out w, out h, null)) continue; }
                    catch (EndOfStreamException) { continue; }
                    c.W = w; c.H = h;
                }
                if (c.W < 32 || c.H < 32) continue;
                if (big == null || (long)c.W * c.H > (long)big.W * big.H) big = c;
                if (small == null || (long)c.W * c.H < (long)small.W * small.H) small = c;
            }
            r.Preview = big;
            r.Thumb = small;
            foreach (JpegRef c in r.Cands)
                if (c.W > 0 && c.Long >= 1500 && (r.Mid == null || (long)c.W * c.H < (long)r.Mid.W * r.Mid.H)) r.Mid = c;
            if (r.Mid == null) r.Mid = big;
        }

        static void TiffFile(Src s, ProbeResult r)
        {
            Tiff t = new Tiff(s, 0);
            int magic = t.U16(2);
            if (magic != 42 && magic != 0x4F52 && magic != 0x5352 && magic != 0x55 && magic != 43) return;
            Walk(t, t.FirstIfd, r, true, 0, new HashSet<long>());
        }

        // Walks an IFD chain plus SubIFDs, collecting metadata and embedded JPEG candidates.
        static void Walk(Tiff t, long off, ProbeResult r, bool isMain, int depth, HashSet<long> seen)
        {
            int chain = 0;
            while (off > 0 && depth < 4 && chain < 8 && seen.Add(off))
            {
                long next;
                List<IfdEntry> ents = t.Ifd(off, out next);
                long jOff = -1, jLen = -1, strip = -1, stripLen = -1, comp = 0, subType = -1, w = 0, h = 0;
                bool stripSingle = false;
                foreach (IfdEntry e in ents)
                {
                    switch (e.Tag)
                    {
                        case 0x00FE: subType = t.Int(e, 0); break;
                        case 0x0100: w = t.Int(e, 0); break;
                        case 0x0101: h = t.Int(e, 0); break;
                        case 0x0103: comp = t.Int(e, 0); break;
                        case 0x0111: strip = t.Base + t.Int(e, 0); stripSingle = e.Count == 1; break;
                        case 0x0117: stripLen = t.Int(e, 0); break;
                        case 0x0201: jOff = t.Base + t.Int(e, 0); break;
                        case 0x0202: jLen = t.Int(e, 0); break;
                        case 0x002E: if (e.Type == 7 && e.Count > 1024) r.Cands.Add(new JpegRef { Off = e.Pos, Len = e.Count }); break;   // RW2 JpgFromRaw
                        case 0x014A:
                            for (int i = 0; i < Math.Min(e.Count, 8); i++)
                                Walk(t, t.Base + t.Int(e, i), r, false, depth + 1, seen);
                            break;
                        case 0x8769: if (chain == 0 && isMain) Exif(t, t.Base + t.Int(e, 0), r.Meta); break;
                    }
                    if (chain == 0 && isMain) Basic(t, e, r.Meta);
                }
                if (jOff > 0 && jLen > 0) r.Cands.Add(new JpegRef { Off = jOff, Len = jLen });
                if (strip > 0 && stripSingle && stripLen > 1024 && (comp == 6 || comp == 7)) r.Cands.Add(new JpegRef { Off = strip, Len = stripLen });
                if (subType == 0 && w > r.Meta.FullW) { r.Meta.FullW = (int)w; r.Meta.FullH = (int)h; }
                off = next;
                chain++;
                isMain = false;
            }
        }

        // IFD0-level tags.
        static void Basic(Tiff t, IfdEntry e, PhotoMeta m)
        {
            switch (e.Tag)
            {
                case 0x010F: m.Make = t.Str(e); break;
                case 0x0110: m.Model = t.Str(e); break;
                case 0x0112: int o = (int)t.Int(e, 0); if (o >= 1 && o <= 8) m.Orientation = o; break;
                case 0x0132: if (m.Taken == DateTime.MinValue) m.Taken = ParseDate(t.Str(e)); break;
            }
        }

        static void Exif(Tiff t, long off, PhotoMeta m)
        {
            long next;
            int sub = -1;
            DateTime taken = DateTime.MinValue;
            foreach (IfdEntry e in t.Ifd(off, out next))
            {
                switch (e.Tag)
                {
                    case 0x9003: taken = ParseDate(t.Str(e)); break;
                    case 0x9291: int v; if (int.TryParse(t.Str(e), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) sub = v; break;
                    case 0x8827: m.Iso = (int)t.Int(e, 0); break;
                    case 0x829A: m.Exposure = t.Real(e); break;
                    case 0x829D: m.FNumber = t.Real(e); break;
                    case 0x920A: m.Focal = t.Real(e); break;
                    case 0xA431: m.Serial = t.Str(e); break;
                    case 0xA434: m.Lens = t.Str(e); break;
                    case 0xA002: if (m.FullW == 0) m.FullW = (int)t.Int(e, 0); break;
                    case 0xA003: if (m.FullH == 0) m.FullH = (int)t.Int(e, 0); break;
                }
            }
            if (taken != DateTime.MinValue)
            {
                if (sub >= 0)
                {
                    // SubSecTime is a decimal fraction written as digits ("5" = 0.5 s, "05" = 0.05 s).
                    string ss = sub.ToString(CultureInfo.InvariantCulture);
                    double frac = sub / Math.Pow(10, ss.Length);
                    taken = taken.AddMilliseconds(Math.Round(frac * 1000));
                }
                m.Taken = taken;
            }
        }

        static DateTime ParseDate(string s)
        {
            DateTime d;
            if (s.Length >= 19 && DateTime.TryParseExact(s.Substring(0, 19), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
            return DateTime.MinValue;
        }

        // Walks JPEG markers until the frame header. Lossless (raw) JPEG is rejected. When r is set, EXIF and MPF are read too.
        public static bool JpegInfo(Src s, long off, long end, out int w, out int h, ProbeResult r)
        {
            w = h = 0;
            if (s.B(off) != 0xFF || s.B(off + 1) != 0xD8) return false;
            long o = off + 2;
            int guard = 0;
            while (o + 4 <= end && guard++ < 200)
            {
                if (s.B(o) != 0xFF) return false;
                int m = s.B(o + 1);
                if (m == 0xFF) { o++; continue; }
                if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { o += 2; continue; }
                int len = s.U16BE(o + 2);
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                {
                    if (m == 0xC3 || m == 0xC7 || m == 0xCB || m == 0xCF) return false;   // lossless: this is raw data, not a preview
                    h = s.U16BE(o + 5);
                    w = s.U16BE(o + 7);
                    return w > 0 && h > 0;
                }
                if (m == 0xDA) return false;
                if (r != null && m == 0xE1 && s.Match(o + 4, "Exif\0\0")) ExifBlock(s, o + 10, r);
                else if (r != null && m == 0xE2 && s.Match(o + 4, "MPF\0")) Mpf(s, o + 8, r);
                o += 2 + len;
            }
            return false;
        }

        // EXIF inside a JPEG APP1: IFD0 + EXIF IFD for metadata, IFD1 for the thumbnail.
        static void ExifBlock(Src s, long tiffBase, ProbeResult r)
        {
            try
            {
                Tiff t = new Tiff(s, tiffBase);
                if (t.U16(tiffBase + 2) != 42) return;
                long next;
                foreach (IfdEntry e in t.Ifd(t.FirstIfd, out next))
                {
                    Basic(t, e, r.Meta);
                    if (e.Tag == 0x8769) Exif(t, t.Base + t.Int(e, 0), r.Meta);
                }
                if (next > 0)
                {
                    long n2, jOff = -1, jLen = -1;
                    foreach (IfdEntry e in t.Ifd(next, out n2))
                    {
                        if (e.Tag == 0x0201) jOff = t.Base + t.Int(e, 0);
                        if (e.Tag == 0x0202) jLen = t.Int(e, 0);
                    }
                    if (jOff > 0 && jLen > 0) r.Cands.Add(new JpegRef { Off = jOff, Len = jLen });
                }
            }
            catch (EndOfStreamException) { }
        }

        // Multi-Picture Format: Sony, Canon and others store a ~1600 px preview after the main JPEG.
        static void Mpf(Src s, long tiffBase, ProbeResult r)
        {
            try
            {
                Tiff t = new Tiff(s, tiffBase);
                long next;
                foreach (IfdEntry e in t.Ifd(t.FirstIfd, out next))
                {
                    if (e.Tag != 0xB002) continue;
                    int n = (int)Math.Min(e.Count / 16, 8);
                    for (int i = 1; i < n; i++)
                    {
                        long ent = e.Pos + i * 16;
                        long size = t.U32(ent + 4), off = t.U32(ent + 8);
                        if (size > 1024 && off > 0) r.Cands.Add(new JpegRef { Off = tiffBase + off, Len = size });
                    }
                }
            }
            catch (EndOfStreamException) { }
        }

        static void Raf(Src s, ProbeResult r)
        {
            long off = s.U32BE(84), len = s.U32BE(88);
            if (off <= 0 || len <= 0 || off + len > s.Length) return;
            int w, h;
            if (JpegInfo(s, off, off + len, out w, out h, r)) r.Cands.Add(new JpegRef { Off = off, Len = len, W = w, H = h });
        }

        // Canon CR3 (ISO-BMFF): metadata in moov/uuid(CMT1, CMT2), thumbnail in THMB, ~1620 px preview in uuid/PRVW.
        static void Cr3(Src s, ProbeResult r)
        {
            long o = 0;
            int guard = 0;
            while (o + 8 <= s.Length && guard++ < 64)
            {
                long size, hdr;
                string type = Box(s, o, out size, out hdr);
                if (size < hdr) break;
                if (type == "moov") Cr3Moov(s, o + hdr, o + size, r);
                else if (type == "uuid" && Uuid(s, o + hdr) == "eaf42b5e1c984b88b9fbb7dc406e4d16")
                {
                    long p = Find(s, o + hdr + 16, Math.Min(o + size, o + hdr + 96), "PRVW");
                    if (p > 0) AddBoxJpeg(s, p - 4, r);
                }
                o += size;
            }
        }

        static void Cr3Stbl(Src s, long start, long end, ref long off, ref long len, int depth)
        {
            long o = start;
            while (o + 8 <= end && depth < 5)
            {
                long size, hdr;
                string type = Box(s, o, out size, out hdr);
                if (size < hdr || o + size > end) break;
                long d = o + hdr;
                if (type == "mdia" || type == "minf" || type == "stbl") Cr3Stbl(s, d, o + size, ref off, ref len, depth + 1);
                else if (type == "stsz") { long one = s.U32BE(d + 4), n = s.U32BE(d + 8); len = one != 0 ? one : (n > 0 ? (long)s.U32BE(d + 12) : -1L); }
                else if (type == "co64") { if (s.U32BE(d + 4) > 0) off = (long)s.U32BE(d + 8) << 32 | s.U32BE(d + 12); }
                else if (type == "stco") { if (s.U32BE(d + 4) > 0) off = s.U32BE(d + 8); }
                o += size;
            }
        }

        static void Cr3Moov(Src s, long start, long end, ProbeResult r)
        {
            bool trak = false;
            long o = start;
            while (o + 8 <= end)
            {
                long size, hdr;
                string type = Box(s, o, out size, out hdr);
                if (size < hdr) break;
                if (type == "trak" && !trak)
                {
                    // The first track holds the full-size JPEG: offset in co64 / stco, size in stsz.
                    trak = true;
                    long off = -1, len = -1;
                    Cr3Stbl(s, o + hdr, o + size, ref off, ref len, 0);
                    if (off > 0 && len > 1024 && off + len <= s.Length) r.Cands.Add(new JpegRef { Off = off, Len = len });
                }
                if (type == "uuid" && Uuid(s, o + hdr) == "85c0b687820f11e08111f4ce462b6a48")
                {
                    long c = o + hdr + 16;
                    while (c + 8 <= o + size)
                    {
                        long cs, ch;
                        string ct = Box(s, c, out cs, out ch);
                        if (cs < ch) break;
                        if (ct == "CMT1")
                        {
                            Tiff t = new Tiff(s, c + ch);
                            long next;
                            foreach (IfdEntry e in t.Ifd(t.FirstIfd, out next)) Basic(t, e, r.Meta);
                        }
                        else if (ct == "CMT2")
                        {
                            Tiff t = new Tiff(s, c + ch);
                            Exif(t, t.FirstIfd, r.Meta);
                        }
                        else if (ct == "THMB") AddBoxJpeg(s, c, r);
                        c += cs;
                    }
                }
                o += size;
            }
        }

        static void AddBoxJpeg(Src s, long box, ProbeResult r)
        {
            long size, hdr;
            Box(s, box, out size, out hdr);
            long end = box + size;
            for (long p = box + hdr; p < Math.Min(end - 2, box + hdr + 64); p++)
                if (s.B(p) == 0xFF && s.B(p + 1) == 0xD8 && s.B(p + 2) == 0xFF)
                {
                    r.Cands.Add(new JpegRef { Off = p, Len = end - p });
                    return;
                }
        }

        static string Box(Src s, long o, out long size, out long hdr)
        {
            size = s.U32BE(o);
            hdr = 8;
            string type = s.Ascii(o + 4, 4);
            if (size == 1) { size = (long)s.U32BE(o + 8) << 32 | s.U32BE(o + 12); hdr = 16; }
            else if (size == 0) size = s.Length - o;
            return type;
        }

        static string Uuid(Src s, long o)
        {
            StringBuilder sb = new StringBuilder(32);
            for (int i = 0; i < 16; i++) sb.Append(s.B(o + i).ToString("x2"));
            return sb.ToString();
        }

        static long Find(Src s, long from, long to, string tag)
        {
            for (long p = from; p + tag.Length <= to; p++) if (s.Match(p, tag)) return p;
            return -1;
        }
    }
}
