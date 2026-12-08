// Test hook: VPHOTO_SCRIPT=<file> runs one command per line and writes snapshots of the window, without synthetic input.
// VPHOTO_OFFSCREEN=1 keeps the window off screen and unfocused; VPHOTO_INI=<file> keeps the real settings untouched.
// Commands: open <path> | openmany <p1>|<p2> | key <Key> [ctrl] [shift] [alt] | shiftup | wait <ms> | shot <png>
//           size <w> <h> | wheel <notches> <fx> <fy> | split <0..1> | pane | state | exit
//           hoverclose | dragover <side: 0, 1, or -1 = none> | dropside <side> <path> | nchit <dx> <dy> (device px from the
//           window's top-left; negative = from the right / bottom edge; logs the WM_NCHITTEST result)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace vPhoto
{
    partial class MainWindow
    {
        public static bool Offscreen { get { return Environment.GetEnvironmentVariable("VPHOTO_OFFSCREEN") == "1"; } }
        Queue<string> script;
        string scriptLog;

        public void RunScript()
        {
            string f = Environment.GetEnvironmentVariable("VPHOTO_SCRIPT");
            if (string.IsNullOrEmpty(f) || !File.Exists(f)) return;
            script = new Queue<string>(File.ReadAllLines(f));
            scriptLog = f + ".log";
            File.WriteAllText(scriptLog, "");
            Step();
        }

        void Say(string s) { File.AppendAllText(scriptLog, s + "\r\n"); }

        void Step()
        {
            while (script.Count > 0)
            {
                string line = script.Dequeue().Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] a = line.Split(new char[] { ' ' }, 2);
                string arg = a.Length > 1 ? a[1] : "";
                string[] w = arg.Split(' ');
                try
                {
                    switch (a[0])
                    {
                        case "wait":
                            DispatcherTimer t = new DispatcherTimer();
                            t.Interval = TimeSpan.FromMilliseconds(int.Parse(arg));
                            t.Tick += delegate { t.Stop(); Step(); };
                            t.Start();
                            return;
                        case "open": OpenPaths(new string[] { arg }); break;
                        case "openmany": OpenPaths(arg.Split('|')); break;
                        case "key":
                            {
                                ModifierKeys m = ModifierKeys.None;
                                if (arg.Contains(" ctrl")) m |= ModifierKeys.Control;
                                if (arg.Contains(" shift")) m |= ModifierKeys.Shift;
                                if (arg.Contains(" alt")) m |= ModifierKeys.Alt;
                                Say("key " + arg + " -> " + HandleKey((Key)Enum.Parse(typeof(Key), w[0]), m));
                                break;
                            }
                        case "shiftup": if (flip >= 0) { flip = -1; ShowAll(false); } break;
                        case "size": Width = D(w[0]); Height = D(w[1]); break;
                        case "wheel":
                            {
                                PhotoView v = Primary;
                                v.WheelZoom(Math.Pow(1.25, D(w[0])), new Point(D(w[1]) * v.ActualWidth, D(w[2]) * v.ActualHeight));
                                break;
                            }
                        case "split": split = D(arg); UpdateSplit(); break;
                        case "pane": TogglePane(); break;
                        case "state":
                            Say(string.Format(CultureInfo.InvariantCulture, "index={0}/{1} sel={2} mode={3} flip={4} ref={5} A={6} B={7} zoom={8:0.0} full={9} title='{10}' info='{11}' count='{12}'",
                                index, items.Count, selection, mode, flip, refPath == null ? "-" : Path.GetFileName(refPath),
                                A.Path == null ? "-" : Path.GetFileName(A.Path) + (A.IsFull ? "(full)" : ""),
                                B.Path == null ? "-" : Path.GetFileName(B.Path) + (B.IsFull ? "(full)" : ""),
                                Primary.Percent, full, tName.Text, tInfo.Text, tCount.Text));
                            break;
                        case "shot": Shot(arg); break;
                        case "shifthold": SetShiftHeld(arg == "1"); break;
                        case "hoverclose": bClose.TestHover(true); break;
                        case "dragover": if (w[0] == "-1") ClearDrop(); else HighlightDrop(true, int.Parse(w[0])); break;
                        case "dropside": { string[] f = new string[] { arg.Substring(w[0].Length + 1) }; if (slots) DropOnSide(int.Parse(w[0]), f); else if (TwoSides) ReplaceSide(int.Parse(w[0]), f); else OpenPaths(f); break; }
                        case "nchit":
                            {
                                Native.RECT r;
                                Native.GetWindowRect(hwnd, out r);
                                int dx = int.Parse(w[0]), dy = int.Parse(w[1]);
                                int x = dx >= 0 ? r.Left + dx : r.Right + dx, y = dy >= 0 ? r.Top + dy : r.Bottom + dy;
                                IntPtr res = SendMessage(hwnd, 0x84, IntPtr.Zero, new IntPtr((y << 16) | (x & 0xffff)));
                                Say("nchit " + arg + " -> " + res.ToInt64());
                                break;
                            }
                        case "exit": Close(); return;
                        default: Say("unknown: " + line); break;
                    }
                }
                catch (Exception ex) { Say("ERROR " + line + ": " + ex.Message); }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        static double D(string s) { return double.Parse(s, CultureInfo.InvariantCulture); }

        void Shot(string file)
        {
            PresentationSource ps = PresentationSource.FromVisual(this);
            double k = ps != null ? ps.CompositionTarget.TransformToDevice.M11 : 1;
            FrameworkElement el = (FrameworkElement)Content;
            int w = (int)Math.Round(el.ActualWidth * k), h = (int)Math.Round(el.ActualHeight * k);
            RenderTargetBitmap rt = new RenderTargetBitmap(w, h, 96 * k, 96 * k, PixelFormats.Pbgra32);
            DrawingVisual dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            rt.Render(dv);
            PngBitmapEncoder e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(rt));
            using (FileStream fs = File.Create(file)) e.Save(fs);
            Say("shot " + file);
        }
    }
}
