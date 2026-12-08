// Theme, icons, preferences, logging and the Win32 calls vPhoto needs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

// Without this attribute the runtime runs the app in .NET 4.0 compatibility mode (no per-monitor DPI scaling in WPF).
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

[assembly: System.Reflection.AssemblyTitle("vPhoto")]
[assembly: System.Reflection.AssemblyProduct("vPhoto")]
[assembly: System.Reflection.AssemblyCompany("#nhvtrung")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.0")]

namespace vPhoto
{
    static class Theme
    {
        public static readonly Brush Bg = B(0x1c, 0x1c, 0x1c);          // photo area (#1c1c1c)
        public static readonly Brush Chrome = B(0x2a, 0x2a, 0x2a);      // window bar
        public static readonly Brush Pane = B(0x2a, 0x2a, 0x2a);        // properties pane
        public static readonly Brush Flyout = B(0x2c, 0x2c, 0x2c);      // menus, dialogs, toasts
        public static readonly Brush Line = B(0x3d, 0x3d, 0x3d);
        public static readonly Brush FlyoutHalf = A(0x80, 0x2c, 0x2c, 0x2c);   // compare bar: Flyout at 50 %
        public static readonly Brush LineHalf = A(0x80, 0x3d, 0x3d, 0x3d);
        public static readonly Brush Text = B(0xf2, 0xf2, 0xf2);
        public static readonly Brush Dim = B(0xb0, 0xb0, 0xb0);         // secondary text: 7.9:1 on Chrome
        public static readonly Brush Faint = B(0x6e, 0x6e, 0x6e);       // disabled icons
        public static readonly Brush Hover = A(0x1a, 0xff, 0xff, 0xff);
        public static readonly Brush Press = A(0x0f, 0xff, 0xff, 0xff);
        public static readonly Brush On = A(0x24, 0xff, 0xff, 0xff);    // toggled button
        public static readonly Brush Accent = B(0x6b, 0x84, 0xea);
        public static readonly Brush AccentHover = B(0x7d, 0x94, 0xf0);
        public static readonly Brush OpenBlue = B(0x1f, 0x67, 0xdb);       // "Open photo" button, drop box highlight (white text 5.3:1)
        public static readonly Brush OpenBlueHover = B(0x3a, 0x7a, 0xe6);
        public static readonly Brush DropTint = A(0x26, 0x1f, 0x67, 0xdb);  // drop box fill while files are dragged over it
        public static readonly Brush Danger = B(0xc4, 0x2b, 0x1c);
        public static readonly Brush DangerHover = B(0xd4, 0x3a, 0x2b);
        public static readonly Brush Scrim = A(0x99, 0x10, 0x10, 0x10);
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly Duration Fast = new Duration(TimeSpan.FromMilliseconds(120));
        public static readonly Duration Normal = new Duration(TimeSpan.FromMilliseconds(180));
        public static readonly Duration NavIn = new Duration(TimeSpan.FromMilliseconds(260));    // previous / next buttons
        public static readonly Duration NavOut = new Duration(TimeSpan.FromMilliseconds(520));
        public static readonly Brush FactLine = A(0x8c, 0xff, 0xff, 0xff);   // half-pixel wide, so a stronger colour reads as a faint line   // hairline between the window-bar facts

        // Windows "Show animations in Windows" off = no fades or eased zoom.
        public static bool Motion { get { return SystemParameters.ClientAreaAnimation; } }

        static Brush B(byte r, byte g, byte b) { Brush x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        static Brush A(byte a, byte r, byte g, byte b) { Brush x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }

        public static IEasingFunction EaseOut { get { CubicEase e = new CubicEase(); e.EasingMode = EasingMode.EaseOut; e.Freeze(); return e; } }

        // Animates a dependency property; with animations off it jumps to the end value.
        public static void To(UIElement el, DependencyProperty p, double to, Duration d, EventHandler done)
        {
            if (!Motion) d = new Duration(TimeSpan.Zero);
            DoubleAnimation a = new DoubleAnimation(to, d);
            a.EasingFunction = EaseOut;
            if (done != null) a.Completed += done;
            el.BeginAnimation(p, a, HandoffBehavior.SnapshotAndReplace);
        }

        // Opacity fade with an ease-in-out curve (soft start and end), for elements that come and go.
        public static void Fade(UIElement el, double to, Duration d, EventHandler done)
        {
            if (!Motion) d = new Duration(TimeSpan.Zero);
            DoubleAnimation a = new DoubleAnimation(to, d);
            SineEase e = new SineEase();
            e.EasingMode = EasingMode.EaseInOut;
            a.EasingFunction = e;
            if (done != null) a.Completed += done;
            el.BeginAnimation(UIElement.OpacityProperty, a, HandoffBehavior.SnapshotAndReplace);
        }

        public static TextBlock Label(string text, double size, Brush fg)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontFamily = Font;
            t.FontSize = size;
            t.Foreground = fg;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        // Dark tooltip (the default one is light).
        public static ToolTip Tip(string text)
        {
            ToolTip t = new ToolTip();
            t.Content = text;
            t.Background = Flyout;
            t.Foreground = Text;
            t.BorderBrush = Line;
            t.FontFamily = Font;
            t.FontSize = 12;
            t.Padding = new Thickness(8, 4, 8, 5);
            t.HasDropShadow = true;
            return t;
        }
    }

    // Line icons on a 16 x 16 grid, drawn with a 1.25 DIP stroke.
    static class Icons
    {
        public const string Open = "M1.5,3.5 H6 L7.5,5 H14.5 V12.5 H1.5 Z";
        public const string Delete = "M2.5,4 H13.5 M6,4 V2.5 H10 V4 M3.5,4 L4.3,13.5 H11.7 L12.5,4 M6.5,6.5 V11 M9.5,6.5 V11";
        public const string Full = "M2,6 V2 H6 M10,2 H14 V6 M14,10 V14 H10 M6,14 H2 V10";
        public const string ExitFull = "M6,2 V6 H2 M10,2 V6 H14 M14,10 H10 V14 M2,10 H6 V14";
        public const string Compare = "M2,3 H14 V13 H2 Z M8,1.5 V14.5";
        public const string CompareH = "M2,3 H14 V13 H2 Z M0.5,8 H15.5";
        public const string Info = "M14.25,8 A6.25,6.25 0 1 1 1.75,8 A6.25,6.25 0 1 1 14.25,8 Z M8,7 V11.25 M8,4.75 V4.8";
        public const string Left = "M10,3 L5,8 L10,13";
        public const string Right = "M6,3 L11,8 L6,13";
        public const string Min = "M3,8 H13";
        public const string Max = "M3.5,3.5 H12.5 V12.5 H3.5 Z";
        public const string Restore = "M3.5,5.5 H10.5 V12.5 H3.5 Z M5.5,5.5 V3.5 H12.5 V10.5 H10.5";
        public const string Close = "M3.5,3.5 L12.5,12.5 M12.5,3.5 L3.5,12.5";
        public const string Swap = "M2.5,5.5 H13 M10.5,3 L13,5.5 L10.5,8 M13.5,10.5 H3 M5.5,8 L3,10.5 L5.5,13";
        public const string More = "M3.5,8 H3.6 M8,8 H8.1 M12.5,8 H12.6";
        public const string Photo = "M2,3 H14 V13 H2 Z M2,11 L6,7 L9,10 L11,8 L14,11 M10.5,5.5 H10.6";
        public const string Rotate = "M13.25,8 A5.25,5.25 0 1 1 9.5,2.97 M7.97,0.62 L9.5,2.97 L6.92,4.07";
        public const string Resolution = "M1.5,3.5 H14.5 V12.5 H1.5 Z M4,8 V6 H6.5 M12,8 V10 H9.5";
        public const string FileSize = "M2.5,2.5 H11 L13.5,5 V13.5 H2.5 Z M5,2.5 V5.5 H10 V2.5 M5,13.5 V9.5 H11 V13.5";
        public const string Frames = "M5,2 H14 V11 H5 Z M2,5 V14 H11 M5,9 L8,6.5 L10,8.5 L11.5,7.5 L14,9.5";
        public const string Shift = "M8,2 L14,8.5 H10.75 V14 H5.25 V8.5 H2 Z";   // keyboard Shift key
        public const string Grab = "M5.5,5 L2.5,8 L5.5,11 M10.5,5 L13.5,8 L10.5,11";

        public static Path Make(string data, Brush stroke, double size)
        {
            Path p = new Path();
            p.Data = Geometry.Parse(data);
            p.Stroke = stroke;
            p.StrokeThickness = data == More ? 2.2 : 1.25;
            p.StrokeStartLineCap = p.StrokeEndLineCap = PenLineCap.Round;
            p.StrokeLineJoin = PenLineJoin.Round;
            p.Width = p.Height = 16;
            p.Stretch = Stretch.None;
            p.SnapsToDevicePixels = false;
            if (size != 16) p.LayoutTransform = new ScaleTransform(size / 16, size / 16);
            p.HorizontalAlignment = HorizontalAlignment.Center;
            p.VerticalAlignment = VerticalAlignment.Center;
            p.IsHitTestVisible = false;
            return p;
        }
    }

    // key=value file next to the exe.
    static class Prefs
    {
        static readonly Dictionary<string, string> v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static string FilePath { get { string e = Environment.GetEnvironmentVariable("VPHOTO_INI"); return !string.IsNullOrEmpty(e) ? e : System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vPhoto.ini"); } }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) v[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            }
            catch (Exception ex) { Log.Error("prefs load", ex); }
        }

        public static void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in v) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("prefs save", ex); }
        }

        public static string Get(string k, string def) { string s; return v.TryGetValue(k, out s) ? s : def; }
        public static bool Bool(string k, bool def) { string s = Get(k, null); return s == null ? def : s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase); }
        public static double Num(string k, double def)
        {
            double d;
            return double.TryParse(Get(k, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : def;
        }
        public static void Set(string k, string s) { v[k] = s; }
        public static void Set(string k, bool b) { v[k] = b ? "1" : "0"; }
        public static void Set(string k, double d) { v[k] = d.ToString("0.##", CultureInfo.InvariantCulture); }
    }

    static class Log
    {
        public static void Error(string where, Exception ex)
        {
            try
            {
                File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + where + ": " + ex + "\r\n\r\n");
            }
            catch { }
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }

        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, int flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, int flags);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr m, int type, out uint x, out uint y);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] public static extern int StrCmpLogicalW(string a, string b);
        [DllImport("shell32.dll")] public static extern void SHChangeNotify(int e, int f, IntPtr a, IntPtr b);

        public const int SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

        public static MONITORINFO Monitor(IntPtr m)
        {
            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            GetMonitorInfo(m, ref mi);
            return mi;
        }

        public static IntPtr CursorMonitor()
        {
            POINT p;
            GetCursorPos(out p);
            return MonitorFromPoint(p, 2);
        }

        public static double MonitorScale(IntPtr m)
        {
            uint x, y;
            try { if (GetDpiForMonitor(m, 0, out x, out y) == 0) return x / 96.0; } catch { }
            return 1;
        }

        public static void Corners(IntPtr h, bool round)
        {
            int v = round ? 2 : 1;   // DWMWCP_ROUND / DWMWCP_DONOTROUND (Windows 11; ignored before)
            try { DwmSetWindowAttribute(h, 33, ref v, 4); } catch { }
        }

        // Windows 11 draws a 1 px border round every window (DWMWA_BORDER_COLOR 34): none in full screen, default otherwise.
        public static void Border(IntPtr h, bool show)
        {
            int v = show ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFFFFFFFE);   // DWMWA_COLOR_DEFAULT / DWMWA_COLOR_NONE
            try { DwmSetWindowAttribute(h, 34, ref v, 4); } catch { }
        }

        public static void DarkFrame(IntPtr h)
        {
            int on = 1;
            try { DwmSetWindowAttribute(h, 20, ref on, 4); } catch { }
        }
    }

    static class Util
    {
        public static string Size(long b)
        {
            if (b < 1024) return b + " B";
            if (b < 1024 * 1024) return (b / 1024.0).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
            if (b < 1024L * 1024 * 1024) return (b / 1048576.0).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
            return (b / 1073741824.0).ToString("0.##", CultureInfo.CurrentCulture) + " GB";
        }

        public static string Shutter(double s)
        {
            if (s <= 0) return "";
            if (s >= 0.3) return s.ToString("0.#", CultureInfo.InvariantCulture) + " s";
            return "1/" + Math.Round(1 / s).ToString(CultureInfo.InvariantCulture) + " s";
        }

        public static double Clamp(double v, double a, double b) { return v < a ? a : v > b ? b : v; }

        public static int Compare(string a, string b) { return Native.StrCmpLogicalW(a, b); }

        public static string TypeName(string path)
        {
            string e = System.IO.Path.GetExtension(path).ToLowerInvariant().TrimStart('.');
            switch (e)
            {
                case "jpg": case "jpeg": case "jpe": case "jfif": return "JPEG";
                case "tif": case "tiff": return "TIFF";
                case "arw": case "srf": case "sr2": return "Sony " + e.ToUpperInvariant();
                case "cr2": case "cr3": case "crw": return "Canon " + e.ToUpperInvariant();
                case "nef": case "nrw": return "Nikon " + e.ToUpperInvariant();
                case "raf": return "Fujifilm RAF";
                case "hif": return "HEIF";
            }
            return e.ToUpperInvariant();
        }
    }
}
