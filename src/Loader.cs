// Background decoding. Two levels per photo:
//   0 = display: about the screen's long side (JPEG uses the decoder's 1/2, 1/4, 1/8 DCT scaling; RAW uses an embedded JPEG)
//   1 = full:    every pixel (JPEG / other formats decoded whole; RAW = full-size embedded JPEG if any, else WIC RAW decode)
// Results come back on the UI thread and are kept in a small LRU cache.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace vPhoto
{
    class PhotoInfo
    {
        public string Path, Name, Type;
        public long Bytes;
        public DateTime Modified;
        public int W, H;                // full size after orientation (0 = not known yet)
        public int Orientation = 1;
        public bool Raw;
        public PhotoMeta Meta;          // EXIF (null when the format has none we read)
        public string Format = "";      // pixel format / bit depth note
    }

    class Result
    {
        public string Path;
        public int Level;
        public BitmapSource Bmp;
        public PhotoInfo Info;
        public string Error;
        public bool WantFull;           // the display image is much smaller than the screen needs: decode level 1 now
        public bool IsFull;             // Bmp holds every pixel of the photo
    }

    class Loader
    {
        class Job { public string Path; public int Level, Prio; public long Seq; }
        class Entry { public BitmapSource Disp, Full; public bool DispIsFull; }

        public event Action<Result> Done;
        public static int DispLong = 2560;

        readonly Dispatcher ui;
        readonly List<Job> queue = new List<Job>();
        readonly HashSet<string> running = new HashSet<string>();
        readonly object gate = new object();
        long seq;

        readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> lru = new LinkedList<string>();
        static readonly Dictionary<string, PhotoInfo> infos = new Dictionary<string, PhotoInfo>(StringComparer.OrdinalIgnoreCase);
        const int KeepDisp = 9, KeepFull = 3;

        public Loader(Dispatcher d)
        {
            ui = d;
            int w = Native.GetSystemMetrics(0), h = Native.GetSystemMetrics(1);
            DispLong = Math.Max(1600, Math.Min(4096, Math.Max(w, h)));
            for (int i = 0; i < 2; i++)
            {
                Thread t = new Thread(Worker);
                t.IsBackground = true;
                t.Priority = ThreadPriority.BelowNormal;
                t.Name = "decode" + i;
                t.Start();
            }
        }

        // ---------- UI thread ----------

        public BitmapSource Best(string path, out bool full)
        {
            full = false;
            Entry e;
            if (!cache.TryGetValue(path, out e)) return null;
            Touch(path);
            if (e.Full != null) { full = true; return e.Full; }
            full = e.DispIsFull;
            return e.Disp;
        }

        public bool Has(string path, int level)
        {
            Entry e;
            if (!cache.TryGetValue(path, out e)) return false;
            return level == 0 ? (e.Disp != null || e.Full != null) : (e.Full != null || e.DispIsFull);
        }

        public static PhotoInfo CachedInfo(string path)
        {
            lock (infos) { PhotoInfo i; return infos.TryGetValue(path, out i) ? i : null; }
        }

        public void Want(string path, int level, int prio)
        {
            if (string.IsNullOrEmpty(path) || Has(path, level)) return;
            lock (gate)
            {
                if (running.Contains(Key(path, level))) return;
                foreach (Job j in queue)
                    if (j.Level == level && string.Equals(j.Path, path, StringComparison.OrdinalIgnoreCase))
                    {
                        j.Prio = Math.Min(j.Prio, prio);
                        j.Seq = ++seq;
                        return;
                    }
                queue.Add(new Job { Path = path, Level = level, Prio = prio, Seq = ++seq });
                Monitor.PulseAll(gate);
            }
        }

        // Drops queued jobs that are no longer wanted (prefetches for photos the user went past).
        public void DropBelow(int prio)
        {
            lock (gate) queue.RemoveAll(delegate(Job j) { return j.Prio >= prio; });
        }

        public void Forget(string path)
        {
            cache.Remove(path);
            lru.Remove(path);
            lock (infos) infos.Remove(path);
        }

        void Touch(string path)
        {
            lru.Remove(path);
            lru.AddFirst(path);
        }

        void Store(Result r)
        {
            Entry e;
            if (!cache.TryGetValue(r.Path, out e)) { e = new Entry(); cache[r.Path] = e; }
            if (r.Level == 0) { e.Disp = r.Bmp; e.DispIsFull = r.IsFull; if (r.IsFull) e.Full = r.Bmp; }
            else e.Full = r.Bmp;
            Touch(r.Path);
            // Trim: full-size images are big, keep only the most recent few.
            int n = 0, nf = 0;
            List<string> drop = new List<string>();
            foreach (string p in lru)
            {
                Entry x = cache[p];
                n++;
                if (x.Full != null && !x.DispIsFull && ++nf > KeepFull) x.Full = null;
                if (n > KeepDisp) drop.Add(p);
            }
            foreach (string p in drop) { cache.Remove(p); lru.Remove(p); }
        }

        // ---------- workers ----------

        static string Key(string p, int l) { return l + "|" + p.ToLowerInvariant(); }

        void Worker()
        {
            while (true)
            {
                Job job;
                lock (gate)
                {
                    while (queue.Count == 0) Monitor.Wait(gate);
                    job = queue[0];
                    foreach (Job j in queue)
                        if (j.Prio < job.Prio || (j.Prio == job.Prio && j.Seq > job.Seq)) job = j;
                    queue.Remove(job);
                    running.Add(Key(job.Path, job.Level));
                }
                Result r;
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                try { r = Run(job.Path, job.Level); }
                catch (Exception ex)
                {
                    r = new Result { Path = job.Path, Level = job.Level, Error = Friendly(ex) };
                    try { r.Info = Info(job.Path); } catch { }
                    if (!(ex is FileNotFoundException) && !(ex is NotSupportedException)) Log.Error("decode " + job.Path, ex);
                }
                string tf = Environment.GetEnvironmentVariable("VPHOTO_TIMING");
                if (!string.IsNullOrEmpty(tf))
                    try { lock (gate) File.AppendAllText(tf, "L" + job.Level + " " + sw.ElapsedMilliseconds + " ms " + System.IO.Path.GetFileName(job.Path) + (r.Bmp != null ? " " + r.Bmp.PixelWidth + "x" + r.Bmp.PixelHeight + (r.IsFull ? " full" : "") : " ERR") + Environment.NewLine); } catch { }
                Result done = r;
                ui.BeginInvoke(new Action(delegate
                {
                    lock (gate) running.Remove(Key(done.Path, done.Level));
                    if (done.Bmp != null) Store(done);
                    if (Done != null) Done(done);
                }));
            }
        }

        static string Friendly(Exception ex)
        {
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return "The file was moved or deleted.";
            if (ex is UnauthorizedAccessException) return "Windows denied access to this file.";
            if (ex is NotSupportedException || ex is FileFormatException) return "This file type can't be decoded. For HEIC, AVIF or WebP, install the matching extension from the Microsoft Store.";
            if (ex is IOException) return "The file could not be read: " + ex.Message;
            return ex.Message;
        }

        // File facts + EXIF. Cheap: headers only. Cached for the session.
        public static PhotoInfo Info(string path)
        {
            PhotoInfo c = CachedInfo(path);
            if (c != null) return c;
            FileInfo fi = new FileInfo(path);
            if (!fi.Exists) throw new FileNotFoundException(path);
            PhotoInfo i = new PhotoInfo();
            i.Path = path;
            i.Name = fi.Name;
            i.Bytes = fi.Length;
            i.Modified = fi.LastWriteTime;
            i.Type = Util.TypeName(path);
            string ext = fi.Extension;
            i.Raw = MetaReader.IsRaw(ext);
            if (i.Raw || MetaReader.IsJpeg(ext) || ext.Equals(".tif", StringComparison.OrdinalIgnoreCase) || ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    ProbeResult pr = MetaReader.Probe(path);
                    i.Meta = pr.Meta;
                    i.Orientation = pr.Meta.Orientation;
                    probes[path.ToLowerInvariant()] = pr;
                    int w = pr.Meta.FullW, h = pr.Meta.FullH;
                    if (!i.Raw)
                    {
                        // JPEG: the whole-file candidate has the real stored size.
                        foreach (JpegRef r in pr.Cands) if (r.WholeFile) { w = r.W; h = r.H; }
                    }
                    if (w > 0 && h > 0)
                    {
                        bool swap = i.Orientation >= 5 && i.Orientation <= 8;
                        i.W = swap ? h : w;
                        i.H = swap ? w : h;
                    }
                }
                catch (Exception ex) { Log.Error("probe " + path, ex); }
            }
            lock (infos) infos[path] = i;
            return i;
        }

        static readonly Dictionary<string, ProbeResult> probes = new Dictionary<string, ProbeResult>();

        static ProbeResult ProbeOf(string path)
        {
            ProbeResult pr;
            lock (infos) if (probes.TryGetValue(path.ToLowerInvariant(), out pr)) return pr;
            pr = MetaReader.Probe(path);
            lock (infos) probes[path.ToLowerInvariant()] = pr;
            return pr;
        }

        Result Run(string path, int level)
        {
            PhotoInfo info = Info(path);
            Result r = new Result { Path = path, Level = level, Info = info };
            string ext = System.IO.Path.GetExtension(path);

            if (info.Raw)
            {
                ProbeResult pr = ProbeOf(path);
                List<JpegRef> c = new List<JpegRef>();
                foreach (JpegRef j in pr.Cands) if (j.W >= 32 && j.H >= 32) c.Add(j);
                c.Sort(delegate(JpegRef a, JpegRef b) { return ((long)a.W * a.H).CompareTo((long)b.W * b.H); });
                JpegRef big = c.Count > 0 ? c[c.Count - 1] : null;
                int fullLong = Math.Max(info.W, info.H);
                bool bigIsFull = big != null && fullLong > 0 && big.Long >= fullLong * 0.9;
                if (level == 0 && big != null)
                {
                    JpegRef pick = big;
                    foreach (JpegRef j in c) if (j.Long >= DispLong * 0.75) { pick = j; break; }
                    r.Bmp = DecodeBytes(Io.ReadRange(path, pick.Off, pick.Len), pick.W, pick.H, DispLong, info.Orientation);
                    r.IsFull = bigIsFull && pick == big && Math.Max(r.Bmp.PixelWidth, r.Bmp.PixelHeight) >= big.Long;
                    int need = fullLong > 0 ? Math.Min(DispLong, fullLong) : DispLong;
                    r.WantFull = big.Long < need * 0.6;
                    if (info.W == 0) { info.W = r.Bmp.PixelWidth; info.H = r.Bmp.PixelHeight; }
                    return r;
                }
                if (bigIsFull)
                {
                    r.Bmp = DecodeBytes(Io.ReadRange(path, big.Off, big.Len), big.W, big.H, 0, info.Orientation);
                    r.IsFull = true;
                    return r;
                }
                // Real RAW decode through the Windows codec (Microsoft Raw Image Extension).
                try
                {
                    r.Bmp = DecodeRaw(path, info);
                    r.IsFull = true;
                    info.W = r.Bmp.PixelWidth;
                    info.H = r.Bmp.PixelHeight;
                    return r;
                }
                catch (Exception ex)
                {
                    if (big == null) throw new NotSupportedException("No preview and no RAW codec for this file. Install \"Raw Image Extension\" from the Microsoft Store.", ex);
                    r.Bmp = DecodeBytes(Io.ReadRange(path, big.Off, big.Len), big.W, big.H, 0, info.Orientation);
                    return r;
                }
            }

            if (MetaReader.IsJpeg(ext) && info.W > 0)
            {
                int stored = Math.Max(info.W, info.H);
                int max = 0;
                if (level == 0 && stored > DispLong)
                {
                    int k = 1;
                    while (k < 8 && stored / (k * 2) >= DispLong * 0.75) k *= 2;
                    max = stored / k;
                    if (max >= stored) max = 0;
                }
                bool swap = info.Orientation >= 5 && info.Orientation <= 8;
                using (FileStream fs = Open(path))
                    r.Bmp = DecodeStream(fs, swap ? info.H : info.W, swap ? info.W : info.H, max, info.Orientation);
                r.IsFull = max == 0;
                return r;
            }

            // PNG, TIFF, HEIC, WebP, GIF, BMP...: one full decode serves both levels.
            using (FileStream fs = Open(path))
            {
                BitmapDecoder d = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                BitmapFrame f = d.Frames[0];
                int o = info.Orientation;
                if (info.Meta == null) o = OrientationOf(f);
                info.Orientation = o;
                BitmapSource b = Normalise(f);
                b = Orient(b, o);
                b.Freeze();
                r.Bmp = b;
                r.IsFull = true;
                info.W = b.PixelWidth;
                info.H = b.PixelHeight;
                if (info.Meta == null) info.Meta = WicMeta(f);
                info.Format = f.Format.BitsPerPixel + "-bit" + (d.Frames.Count > 1 ? " · " + d.Frames.Count + " frames" : "");
            }
            return r;
        }

        static FileStream Open(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        }

        static BitmapSource DecodeRaw(string path, PhotoInfo info)
        {
            using (FileStream fs = Open(path))
            {
                BitmapDecoder d = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                BitmapFrame f = d.Frames[0];
                BitmapSource b = Normalise(f);
                // The codec returns the sensor orientation; turn it like the camera's preview.
                b = Orient(b, info.Orientation);
                b.Freeze();
                return b;
            }
        }

        static BitmapSource DecodeBytes(byte[] bytes, int w, int h, int maxLong, int orient)
        {
            using (MemoryStream ms = new MemoryStream(bytes)) return DecodeStream(ms, w, h, maxLong, orient);
        }

        // w, h = stored (unrotated) size; maxLong 0 = full size.
        static BitmapSource DecodeStream(Stream s, int w, int h, int maxLong, int orient)
        {
            BitmapImage bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            if (maxLong > 0 && Math.Max(w, h) > maxLong)
            {
                if (w >= h) bi.DecodePixelWidth = maxLong; else bi.DecodePixelHeight = maxLong;
            }
            bi.StreamSource = s;
            bi.EndInit();
            BitmapSource b = Orient(bi, orient);
            b.Freeze();
            return b;
        }

        // Deep or unusual pixel formats are converted once here, so the GPU never converts them per frame.
        static BitmapSource Normalise(BitmapSource b)
        {
            PixelFormat f = b.Format;
            if (f == PixelFormats.Bgr32 || f == PixelFormats.Bgra32 || f == PixelFormats.Pbgra32 || f == PixelFormats.Bgr24 || f == PixelFormats.Gray8) return b;
            bool alpha = f == PixelFormats.Rgba64 || f == PixelFormats.Prgba64 || f == PixelFormats.Rgba128Float || f == PixelFormats.Prgba128Float
                || f == PixelFormats.Indexed8 || f == PixelFormats.Indexed4 || f == PixelFormats.Indexed2 || f == PixelFormats.Indexed1 || f == PixelFormats.Bgra32;
            FormatConvertedBitmap c = new FormatConvertedBitmap(b, alpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, 0);
            WriteableBitmap wb = new WriteableBitmap(c);
            return wb;
        }

        public static BitmapSource Orient(BitmapSource b, int o)
        {
            if (o <= 1 || o > 8) return b;
            Transform t;
            switch (o)
            {
                case 2: t = new ScaleTransform(-1, 1); break;
                case 3: t = new RotateTransform(180); break;
                case 4: t = new ScaleTransform(1, -1); break;
                case 5: t = Group(new RotateTransform(90), new ScaleTransform(-1, 1)); break;
                case 6: t = new RotateTransform(90); break;
                case 7: t = Group(new RotateTransform(270), new ScaleTransform(-1, 1)); break;
                default: t = new RotateTransform(270); break;
            }
            TransformedBitmap tb = new TransformedBitmap(b, t);
            return new WriteableBitmap(tb);   // realise the rotation here, on the worker
        }

        static Transform Group(Transform a, Transform b)
        {
            TransformGroup g = new TransformGroup();
            g.Children.Add(a);
            g.Children.Add(b);
            return g;
        }

        static int OrientationOf(BitmapFrame f)
        {
            try
            {
                BitmapMetadata m = f.Metadata as BitmapMetadata;
                if (m == null) return 1;
                object v = m.GetQuery("System.Photo.Orientation");
                if (v is ushort) return (ushort)v;
            }
            catch { }
            return 1;
        }

        // EXIF of formats MetaReader does not parse (HEIC, PNG, WebP...) through the Windows property system.
        static PhotoMeta WicMeta(BitmapFrame f)
        {
            try
            {
                BitmapMetadata m = f.Metadata as BitmapMetadata;
                if (m == null) return null;
                PhotoMeta p = new PhotoMeta();
                p.Make = Str(m, "System.Photo.CameraManufacturer");
                p.Model = Str(m, "System.Photo.CameraModel");
                p.Lens = Str(m, "System.Photo.LensModel");
                object t = Q(m, "System.Photo.DateTaken");
                if (t is System.Runtime.InteropServices.ComTypes.FILETIME)
                {
                    System.Runtime.InteropServices.ComTypes.FILETIME ft = (System.Runtime.InteropServices.ComTypes.FILETIME)t;
                    p.Taken = DateTime.FromFileTime(((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime);
                }
                object iso = Q(m, "System.Photo.ISOSpeed");
                if (iso is ushort) p.Iso = (ushort)iso;
                p.Exposure = Dbl(Q(m, "System.Photo.ExposureTime"));
                p.FNumber = Dbl(Q(m, "System.Photo.FNumber"));
                p.Focal = Dbl(Q(m, "System.Photo.FocalLength"));
                if (p.Make.Length == 0 && p.Model.Length == 0 && p.Taken == DateTime.MinValue && p.Iso == 0) return null;
                return p;
            }
            catch { return null; }
        }

        static object Q(BitmapMetadata m, string q) { try { return m.GetQuery(q); } catch { return null; } }
        static string Str(BitmapMetadata m, string q) { object o = Q(m, q); return o == null ? "" : o.ToString().Trim(); }
        static double Dbl(object o) { if (o is double) return (double)o; if (o is float) return (float)o; return 0; }
    }

    static class Io
    {
        public static byte[] ReadRange(string path, long off, long len)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess))
            {
                if (off + len > fs.Length) len = fs.Length - off;
                byte[] b = new byte[len];
                fs.Position = off;
                int got = 0;
                while (got < len)
                {
                    int n = fs.Read(b, got, (int)(len - got));
                    if (n <= 0) break;
                    got += n;
                }
                return b;
            }
        }
    }
}
