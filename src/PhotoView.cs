// One photo surface: fit, wheel zoom about the pointer (eased, interruptible), drag to pan, double-click for 100%,
// crossfade between photos, and linking (compare panes follow each other's zoom and position).
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace vPhoto
{
    class PhotoView : Grid
    {
        public event Action<PhotoView> UserChanged;   // the user zoomed or panned (linked views follow)
        public event Action<PhotoView> Changed;       // scale changed (zoom label)
        public event Action<PhotoView> NeedFull;      // zoomed past the pixels of the current bitmap

        readonly Canvas stage = new Canvas();
        readonly TranslateTransform nudge = new TranslateTransform();
        Canvas cur, old;
        BitmapSource bmp;
        bool bmpFull;
        public string Path { get; private set; }      // photo this view is for (may still be decoding)
        public string Shown { get; private set; }     // photo whose pixels are on screen
        public bool HasImage { get { return cur != null; } }
        public bool IsFull { get { return bmpFull; } }

        double iw = 1, ih = 1;                       // full-size photo in pixels
        int rot;                                     // view rotation, clockwise degrees (0, 90, 180, 270)
        double EW { get { return rot % 180 == 0 ? iw : ih; } }   // photo size as shown (after rotation)
        double EH { get { return rot % 180 == 0 ? ih : iw; } }
        // Rotation per file for this session (view only; the file is not changed).
        public static readonly System.Collections.Generic.Dictionary<string, int> Rotations =
            new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly RotateTransform spin = new RotateTransform();
        Point anchorAt;                              // wheel burst: pointer position and the photo point it centred
        double anchorU, anchorV;
        bool anchored;
        double s = 1, x, y;                          // shown: DIP per photo pixel, top-left in DIP
        double ts = 1, tx, ty;                       // target of the easing
        bool fit = true, animating, needFullSent;
        TimeSpan last;
        const double Tau = 0.055;                    // easing time constant (s)

        bool dragging, moved;
        Point dragStart;
        double dragX, dragY;

        readonly StackPanel msg = new StackPanel();
        readonly TextBlock msgText;
        readonly Path spinner;
        readonly DispatcherTimer busyDelay = new DispatcherTimer();

        public PhotoView()
        {
            ClipToBounds = true;
            Background = Brushes.Transparent;
            Focusable = false;
            TransformGroup tg = new TransformGroup();
            tg.Children.Add(spin);
            tg.Children.Add(nudge);
            stage.RenderTransform = tg;
            Children.Add(stage);

            msg.HorizontalAlignment = HorizontalAlignment.Center;
            msg.VerticalAlignment = VerticalAlignment.Center;
            msg.IsHitTestVisible = false;
            msg.Visibility = Visibility.Collapsed;
            spinner = new Path();
            spinner.Data = Geometry.Parse("M12,2 A10,10 0 0 1 22,12");
            spinner.Stroke = Theme.Text;
            spinner.StrokeThickness = 2;
            spinner.StrokeStartLineCap = spinner.StrokeEndLineCap = PenLineCap.Round;
            spinner.Width = spinner.Height = 24;
            spinner.RenderTransformOrigin = new Point(0.5, 0.5);
            spinner.RenderTransform = new RotateTransform();
            spinner.HorizontalAlignment = HorizontalAlignment.Center;
            msg.Children.Add(spinner);
            msgText = Theme.Label("", 13, Theme.Dim);
            msgText.TextAlignment = TextAlignment.Center;
            msgText.TextWrapping = TextWrapping.Wrap;
            msgText.TextTrimming = TextTrimming.None;
            msgText.MaxWidth = 420;
            msgText.Margin = new Thickness(0, 10, 0, 0);
            msg.Children.Add(msgText);
            Children.Add(msg);

            busyDelay.Interval = TimeSpan.FromMilliseconds(250);
            busyDelay.Tick += delegate { busyDelay.Stop(); ShowSpinner(true); };

            SizeChanged += delegate { Relayout(); };
        }

        double Dpi
        {
            get
            {
                PresentationSource ps = PresentationSource.FromVisual(this);
                return ps != null && ps.CompositionTarget != null ? ps.CompositionTarget.TransformToDevice.M11 : 1;
            }
        }

        public double FitScale
        {
            get
            {
                if (ActualWidth <= 0 || ActualHeight <= 0) return 1;
                return Math.Min(ActualWidth / EW, ActualHeight / EH);
            }
        }

        // Zoom in percent of the photo's real pixels (100% = one photo pixel per screen pixel).
        public double Percent { get { return ts * Dpi * 100; } }
        public bool IsFit { get { return fit; } }

        // ---------- content ----------

        public void Show(string path, BitmapSource b, bool full, double w, double h, bool fade)
        {
            Busy(false, null);
            if (old != null) { stage.Children.Remove(old); old = null; }
            if (cur != null)
            {
                if (fade && Theme.Motion)
                {
                    old = cur;
                    Canvas o = old;
                    Theme.To(o, OpacityProperty, 0, new Duration(TimeSpan.FromMilliseconds(200)), delegate
                    {
                        stage.Children.Remove(o);
                        if (old == o) old = null;
                    });
                }
                else stage.Children.Remove(cur);
            }
            Path = Shown = path;
            iw = Math.Max(1, w);
            ih = Math.Max(1, h);
            bmp = b;
            bmpFull = full;
            needFullSent = false;
            anchored = false;
            if (!Rotations.TryGetValue(path, out rot)) rot = 0;
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            spin.Angle = 0;
            cur = Host(b);
            stage.Children.Add(cur);
            fit = true;
            StopAnim();
            Place();
            if (fade && Theme.Motion)
            {
                cur.Opacity = 0;
                Theme.To(cur, OpacityProperty, 1, new Duration(TimeSpan.FromMilliseconds(160)), null);
            }
        }

        // A sharper bitmap of the photo already on screen (preview -> full size). Keeps the zoom and position.
        public void Upgrade(string path, BitmapSource b, bool full, double w, double h)
        {
            if (cur == null || !string.Equals(path, Shown, StringComparison.OrdinalIgnoreCase)) return;
            if (Math.Abs(w - iw) > 0.5 || Math.Abs(h - ih) > 0.5)
            {
                // Real size differs a little from the header's (RAW margins): keep the shown size.
                double k = iw / w;
                s *= k; ts *= k;
                iw = w; ih = h;
            }
            bmp = b;
            bmpFull = full;
            Canvas n = Host(b);
            double op = cur.Opacity;
            n.Opacity = op;
            stage.Children.Add(n);
            stage.Children.Remove(cur);
            cur = n;
            if (op < 1) Theme.To(n, OpacityProperty, 1, new Duration(TimeSpan.FromMilliseconds(120)), null);   // carry the running fade-in over
            needFullSent = false;
            Apply();
        }

        public void Clear()
        {
            stage.Children.Clear();
            cur = old = null;
            Path = Shown = null;
            bmp = null;
            Busy(false, null);
            if (Changed != null) Changed(this);
        }

        public void Fail(string path, string text)
        {
            Clear();
            Path = path;
            Message(text);
        }

        public void Message(string text)
        {
            busyDelay.Stop();
            ShowSpinner(false);
            msgText.Text = text;
            msg.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // Spinner after a short delay (fast decodes never flash it).
        public void Busy(bool on, string pathForBusy)
        {
            if (on)
            {
                if (pathForBusy != null && cur != null && pathForBusy != Path && old == null)
                {
                    // Dim the outgoing photo while the next one decodes.
                    cur.Opacity = 0.55;
                }
                msgText.Text = "";
                busyDelay.Start();
            }
            else
            {
                busyDelay.Stop();
                ShowSpinner(false);
                msg.Visibility = Visibility.Collapsed;
            }
        }

        // Placeholder for a photo that is still decoding: keeps the path so the result can be matched.
        public void Expect(string path)
        {
            if (cur != null && path != Path) cur.Opacity = 0.55;
            Path = path;
            Busy(true, null);
        }

        void ShowSpinner(bool on)
        {
            spinner.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            msg.Visibility = on || msgText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            RotateTransform r = (RotateTransform)spinner.RenderTransform;
            if (on)
            {
                DoubleAnimation a = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(900)));
                a.RepeatBehavior = RepeatBehavior.Forever;
                r.BeginAnimation(RotateTransform.AngleProperty, a);
            }
            else r.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        Canvas Host(BitmapSource b)
        {
            Canvas h = new Canvas();
            h.Width = iw;
            h.Height = ih;
            h.RenderTransform = new MatrixTransform();
            h.IsHitTestVisible = false;
            const int Max = 8000, T = 4096, Over = 2;
            if (b.PixelWidth <= Max && b.PixelHeight <= Max) h.Children.Add(Tile(b, 0, 0, iw, ih));
            else
            {
                // Very large photos: tiles stay under the GPU texture limit (WPF renders bigger bitmaps in software).
                double kx = iw / b.PixelWidth, ky = ih / b.PixelHeight;
                for (int y0 = 0; y0 < b.PixelHeight; y0 += T)
                    for (int x0 = 0; x0 < b.PixelWidth; x0 += T)
                    {
                        int cw = Math.Min(T + Over, b.PixelWidth - x0), ch = Math.Min(T + Over, b.PixelHeight - y0);
                        CroppedBitmap cb = new CroppedBitmap(b, new Int32Rect(x0, y0, cw, ch));
                        cb.Freeze();
                        h.Children.Add(Tile(cb, x0 * kx, y0 * ky, cw * kx, ch * ky));
                    }
            }
            return h;
        }

        static Image Tile(BitmapSource b, double x, double y, double w, double h)
        {
            Image im = new Image();
            im.Source = b;
            im.Stretch = Stretch.Fill;
            im.Width = w;
            im.Height = h;
            Canvas.SetLeft(im, x);
            Canvas.SetTop(im, y);
            return im;
        }

        // ---------- geometry ----------

        void Place()
        {
            double fs = FitScale;
            s = ts = fs;
            Center(ts, out tx, out ty);
            x = tx; y = ty;
            Snap();
            Apply();
        }

        void Center(double sc, out double cx, out double cy)
        {
            cx = (ActualWidth - EW * sc) / 2;
            cy = (ActualHeight - EH * sc) / 2;
        }

        void Clamp(double sc, ref double px, ref double py)
        {
            double W = ActualWidth, H = ActualHeight, dw = EW * sc, dh = EH * sc;
            px = dw <= W ? (W - dw) / 2 : Util.Clamp(px, W - dw, 0);
            py = dh <= H ? (H - dh) / 2 : Util.Clamp(py, H - dh, 0);
        }

        double MinScale { get { return Math.Min(FitScale, 1 / Dpi); } }
        double MaxScale { get { return Math.Max(FitScale, 32 / Dpi); } }

        void Relayout()
        {
            if (cur == null) return;
            if (fit) { StopAnim(); Place(); Fire(false); return; }
            // Keep the photo point at the centre of the view where it was.
            double u = (PrevW / 2 - x) / s, v = (PrevH / 2 - y) / s;
            double fs = FitScale;
            if (ts < fs) ts = s = fs;
            x = ActualWidth / 2 - u * s;
            y = ActualHeight / 2 - v * s;
            Clamp(s, ref x, ref y);
            tx = x; ty = y; ts = s;
            StopAnim();
            Apply();
        }
        double PrevW { get { return prevW > 0 ? prevW : ActualWidth; } }
        double PrevH { get { return prevH > 0 ? prevH : ActualHeight; } }
        double prevW, prevH;

        void Apply()
        {
            prevW = ActualWidth; prevH = ActualHeight;
            if (cur == null) return;
            Matrix m0;
            switch (rot)
            {
                case 90: m0 = new Matrix(0, 1, -1, 0, ih, 0); break;
                case 180: m0 = new Matrix(-1, 0, 0, -1, iw, ih); break;
                case 270: m0 = new Matrix(0, -1, 1, 0, 0, iw); break;
                default: m0 = Matrix.Identity; break;
            }
            m0.Append(new Matrix(s, 0, 0, s, x, y));
            ((MatrixTransform)cur.RenderTransform).Matrix = m0;
            double screenPerBmp = s * Dpi * iw / Math.Max(1, bmp.PixelWidth);
            BitmapScalingMode m = screenPerBmp < 1 ? BitmapScalingMode.HighQuality
                : screenPerBmp < 3 ? BitmapScalingMode.Linear : BitmapScalingMode.NearestNeighbor;
            foreach (UIElement c in cur.Children) RenderOptions.SetBitmapScalingMode(c, m);
            SmoothLater(screenPerBmp);
            if (Changed != null) Changed(this);
            if (!bmpFull && !needFullSent && ts * Dpi * iw > bmp.PixelWidth * 1.02 && NeedFull != null)
            {
                needFullSent = true;
                NeedFull(this);
            }
        }

        // ---------- smooth enlargement of small photos ----------
        // The GPU enlarges bitmaps with plain bilinear (or nearest past 3x), which makes text in small screenshots
        // look jagged. Once the zoom settles, a small enlarged photo is resampled once with Catmull-Rom at the exact
        // screen size and shown 1:1. Only when the result stays small (fit-enlarged pictures, not 400% pixel peeping).
        const double HqMaxPixels = 9e6;
        readonly DispatcherTimer hqTimer = new DispatcherTimer();
        BitmapSource hqBmp;                          // resampled bitmap on screen, or null
        double hqK;                                  // screen pixels per bitmap pixel it was made for

        void SmoothLater(double k)
        {
            Image tile = cur.Children.Count == 1 ? cur.Children[0] as Image : null;
            bool want = tile != null && k > 1.05 && k <= 8 && bmp.PixelWidth * k * bmp.PixelHeight * k <= HqMaxPixels;
            if (want && hqBmp != null && Math.Abs(hqK - k) < 1e-4 && tile.Source == hqBmp)
            {
                RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.Linear);   // drawn 1:1
                return;
            }
            if (tile != null && tile.Source != bmp) tile.Source = bmp;
            hqBmp = null;
            hqTimer.Stop();
            if (!want) return;
            if (hqTimer.Tag == null)
            {
                hqTimer.Tag = this;
                hqTimer.Interval = TimeSpan.FromMilliseconds(140);
                hqTimer.Tick += delegate { hqTimer.Stop(); MakeSmooth(); };
            }
            hqTimer.Start();
        }

        void MakeSmooth()
        {
            if (cur == null || animating || dragging || cur.Children.Count != 1) return;
            Image tile = cur.Children[0] as Image;
            if (tile == null) return;
            double k = s * Dpi * iw / Math.Max(1, bmp.PixelWidth);
            int W = (int)Math.Round(bmp.PixelWidth * k), H = (int)Math.Round(bmp.PixelHeight * k);
            if (W < 2 || H < 2 || (double)W * H > HqMaxPixels) return;
            try
            {
                hqBmp = Resample.CatmullRom(bmp, W, H);
                hqK = k;
                tile.Source = hqBmp;
                RenderOptions.SetBitmapScalingMode(tile, BitmapScalingMode.Linear);
            }
            catch (Exception ex) { Log.Error("smooth", ex); hqBmp = null; }
        }

        void Snap()
        {
            double d = Dpi;
            x = Math.Round(x * d) / d;
            y = Math.Round(y * d) / d;
        }

        // ---------- zoom ----------

        public void ZoomTo(double ns, Point at, bool user)
        {
            if (cur == null) return;
            ns = Util.Clamp(ns, MinScale, MaxScale);
            double qx = (at.X - x) / s, qy = (at.Y - y) / s;
            ts = ns;
            tx = at.X - qx * ns;
            ty = at.Y - qy * ns;
            Clamp(ts, ref tx, ref ty);
            fit = Math.Abs(ts - FitScale) < FitScale * 0.002;
            Animate();
            Fire(user);
        }

        // Zoom so the photo point (u, v) (unscaled, as shown) lands in the centre of the view.
        void ZoomCentred(double ns, double u, double v)
        {
            if (cur == null) return;
            ns = Util.Clamp(ns, MinScale, MaxScale);
            ts = ns;
            tx = ActualWidth / 2 - u * ns;
            ty = ActualHeight / 2 - v * ns;
            Clamp(ts, ref tx, ref ty);
            fit = Math.Abs(ts - FitScale) < FitScale * 0.002;
            Animate();
            Fire(true);
        }

        // Mouse wheel: the spot under the pointer moves to the centre. While the pointer stays put, a burst of
        // notches keeps centring the same spot (otherwise each notch would pick a new spot and the photo would drift).
        public void WheelZoom(double factor, Point at)
        {
            if (cur == null) return;
            if (!anchored || (at - anchorAt).Length > 3)
            {
                anchorU = (at.X - x) / s;
                anchorV = (at.Y - y) / s;
                anchorAt = at;
                anchored = true;
            }
            ZoomCentred(ts * factor, anchorU, anchorV);
        }

        public void Rotate(int dir)
        {
            if (cur == null || Shown == null) return;
            double oldS = s;
            rot = ((rot + 90 * dir) % 360 + 360) % 360;
            if (rot == 0) Rotations.Remove(Shown); else Rotations[Shown] = rot;
            anchored = false;
            fit = true;
            StopAnim();
            Place();
            if (Theme.Motion)
            {
                // Turn from the old orientation and size into the new fit.
                spin.CenterX = ActualWidth / 2;
                spin.CenterY = ActualHeight / 2;
                DoubleAnimation a = new DoubleAnimation(-90 * dir, 0, new Duration(TimeSpan.FromMilliseconds(240)));
                a.EasingFunction = Theme.EaseOut;
                spin.BeginAnimation(RotateTransform.AngleProperty, a);
                if (Math.Abs(oldS / s - 1) > 0.01)
                {
                    ScaleTransform z = new ScaleTransform(1, 1, ActualWidth / 2, ActualHeight / 2);
                    ((TransformGroup)stage.RenderTransform).Children.Insert(0, z);
                    DoubleAnimation za = new DoubleAnimation(oldS / s, 1, new Duration(TimeSpan.FromMilliseconds(240)));
                    za.EasingFunction = Theme.EaseOut;
                    za.Completed += delegate { ((TransformGroup)stage.RenderTransform).Children.Remove(z); };
                    z.BeginAnimation(ScaleTransform.ScaleXProperty, za);
                    z.BeginAnimation(ScaleTransform.ScaleYProperty, za);
                }
            }
            Fire(true);
        }

        public void ZoomBy(double factor, Point at) { ZoomTo(ts * factor, at, true); }
        public void ZoomStep(int dir) { ZoomBy(Math.Pow(1.25, dir), new Point(ActualWidth / 2, ActualHeight / 2)); }

        public void FitAnimated(bool user)
        {
            if (cur == null) return;
            ts = FitScale;
            Center(ts, out tx, out ty);
            fit = true;
            Animate();
            Fire(user);
        }

        public void Actual(Point at) { ZoomTo(1 / Dpi, at, true); }

        public void Toggle100(Point at)
        {
            if (fit || ts < 1 / Dpi * 0.98) { anchored = false; ZoomCentred(1 / Dpi, (at.X - x) / s, (at.Y - y) / s); }
            else FitAnimated(true);
        }

        // Copies the zoom (relative to fit) and centre (relative to the photo) of another view.
        public void Follow(PhotoView lead)
        {
            if (cur == null || lead.cur == null) return;
            double u = (lead.ActualWidth / 2 - lead.tx) / (lead.ts * lead.EW);
            double v = (lead.ActualHeight / 2 - lead.ty) / (lead.ts * lead.EH);
            fit = lead.fit;
            ts = fit ? FitScale : Util.Clamp(FitScale * lead.ts / lead.FitScale, MinScale, MaxScale);
            tx = ActualWidth / 2 - u * EW * ts;
            ty = ActualHeight / 2 - v * EH * ts;
            Clamp(ts, ref tx, ref ty);
            if (lead.animating) Animate();
            else { StopAnim(); s = ts; x = tx; y = ty; Apply(); }
        }

        void Fire(bool user) { if (user && UserChanged != null) UserChanged(this); }

        void Animate()
        {
            if (!Theme.Motion) { s = ts; x = tx; y = ty; Snap(); Apply(); return; }
            if (animating) return;
            animating = true;
            last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        void StopAnim()
        {
            if (!animating) return;
            animating = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
            if (now == last) return;
            double dt = last == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.05, (now - last).TotalSeconds);
            last = now;
            double k = 1 - Math.Exp(-dt / Tau);
            double ns = Math.Exp(Math.Log(s) + (Math.Log(ts) - Math.Log(s)) * k);
            // Move about the fixed point of the current -> target transform, so the pointer's spot stays put.
            if (Math.Abs(ts - s) > 1e-9)
            {
                double qx = (x - tx) / (ts - s), qy = (y - ty) / (ts - s);
                x += qx * (s - ns);
                y += qy * (s - ns);
            }
            else { x += (tx - x) * k; y += (ty - y) * k; }
            s = ns;
            if (Math.Abs(Math.Log(ts / s)) < 0.0015 && Math.Abs(tx - x) < 0.3 && Math.Abs(ty - y) < 0.3)
            {
                s = ts; x = tx; y = ty;
                Snap();
                StopAnim();
            }
            Apply();
        }

        // Small sideways bump: there is no photo further in that direction.
        public void Nudge(int dir)
        {
            if (!Theme.Motion) return;
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new EasingDoubleKeyFrame(-12 * dir, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), Theme.EaseOut));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), Theme.EaseOut));
            nudge.BeginAnimation(TranslateTransform.XProperty, a);
        }

        // ---------- input ----------

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (cur == null) return;
            WheelZoom(Math.Pow(1.25, e.Delta / 120.0), e.GetPosition(this));
            e.Handled = true;
        }

        bool Pannable { get { return EW * ts > ActualWidth + 0.5 || EH * ts > ActualHeight + 0.5; } }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (cur == null) return;
            if (e.ClickCount == 2) { Toggle100(e.GetPosition(this)); e.Handled = true; return; }
            if (!Pannable) return;
            dragging = true;
            moved = false;
            dragStart = e.GetPosition(this);
            StopAnim();
            s = ts;
            dragX = x; dragY = y;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = dragging ? Cursors.SizeAll : (cur != null && Pannable ? Cursors.Hand : null);
            if (!dragging) return;
            Point p = e.GetPosition(this);
            if (!moved && (Math.Abs(p.X - dragStart.X) + Math.Abs(p.Y - dragStart.Y)) < 3) return;
            moved = true;
            x = dragX + p.X - dragStart.X;
            y = dragY + p.Y - dragStart.Y;
            Clamp(s, ref x, ref y);
            tx = x; ty = y; ts = s;
            Apply();
            Fire(true);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!dragging) return;
            dragging = false;
            ReleaseMouseCapture();
            Snap();
            tx = x; ty = y;
            Apply();
            Fire(true);
        }
    }

    // Separable Catmull-Rom resampling of a premultiplied BGRA bitmap (used to enlarge small photos smoothly).
    static class Resample
    {
        public static BitmapSource CatmullRom(BitmapSource src, int W, int H)
        {
            BitmapSource f = src.Format == PixelFormats.Pbgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            int w = f.PixelWidth, h = f.PixelHeight;
            byte[] a = new byte[w * h * 4];
            f.CopyPixels(a, w * 4, 0);
            int[] ix; float[] wx; Taps(w, W, out ix, out wx);
            int[] iy; float[] wy; Taps(h, H, out iy, out wy);
            float[] tmp = new float[W * h * 4];
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4, orow = y * W * 4;
                for (int x = 0; x < W; x++)
                {
                    float b = 0, g = 0, r = 0, al = 0;
                    for (int t = 0; t < 4; t++)
                    {
                        float k = wx[x * 4 + t];
                        int p = row + ix[x * 4 + t] * 4;
                        b += a[p] * k; g += a[p + 1] * k; r += a[p + 2] * k; al += a[p + 3] * k;
                    }
                    int o = orow + x * 4;
                    tmp[o] = b; tmp[o + 1] = g; tmp[o + 2] = r; tmp[o + 3] = al;
                }
            }
            byte[] outp = new byte[W * H * 4];
            for (int y = 0; y < H; y++)
            {
                int o = y * W * 4;
                for (int x = 0; x < W * 4; x += 4)
                {
                    float b = 0, g = 0, r = 0, al = 0;
                    for (int t = 0; t < 4; t++)
                    {
                        float k = wy[y * 4 + t];
                        int p = iy[y * 4 + t] * W * 4 + x;
                        b += tmp[p] * k; g += tmp[p + 1] * k; r += tmp[p + 2] * k; al += tmp[p + 3] * k;
                    }
                    byte A = B(al);
                    outp[o + x] = Math.Min(B(b), A); outp[o + x + 1] = Math.Min(B(g), A); outp[o + x + 2] = Math.Min(B(r), A); outp[o + x + 3] = A;
                }
            }
            BitmapSource res = BitmapSource.Create(W, H, 96, 96, PixelFormats.Pbgra32, null, outp, W * 4);
            res.Freeze();
            return res;
        }

        static byte B(float v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f); }

        // For each output pixel: 4 source indices (clamped at the edges) and their weights.
        static void Taps(int n, int N, out int[] idx, out float[] wt)
        {
            idx = new int[N * 4];
            wt = new float[N * 4];
            double sc = (double)n / N;
            for (int i = 0; i < N; i++)
            {
                double c = (i + 0.5) * sc - 0.5;
                int x0 = (int)Math.Floor(c) - 1;
                double sum = 0;
                for (int t = 0; t < 4; t++)
                {
                    double d = Math.Abs(c - (x0 + t));
                    double k = d <= 1 ? 1.5 * d * d * d - 2.5 * d * d + 1 : d < 2 ? -0.5 * d * d * d + 2.5 * d * d - 4 * d + 2 : 0;
                    idx[i * 4 + t] = Math.Max(0, Math.Min(n - 1, x0 + t));
                    wt[i * 4 + t] = (float)k;
                    sum += k;
                }
                for (int t = 0; t < 4; t++) wt[i * 4 + t] = (float)(wt[i * 4 + t] / sum);
            }
        }
    }
}
