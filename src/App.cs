// Entry point, multi-file launches from Explorer, embedded resources, "default photo viewer" registration.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace vPhoto
{
    static class App
    {
        static MainWindow win;
        static Mutex burstMutex;
        static readonly List<string> early = new List<string>();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--register") { string e = Register(); return e == null ? 0 : 1; }
            if (args.Length == 1 && args[0] == "--unregister") { Unregister(); return 0; }

            // Explorer opens a multi-file selection as one process per file, a few milliseconds apart.
            // The first process listens briefly; the later ones hand over their file and exit.
            if (args.Length == 1 && File.Exists(args[0]) && Forward(args[0])) return 0;

            Prefs.Load();
            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
            {
                Log.Error("ui", e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Error("fatal", e.ExceptionObject as Exception); };
            win = new MainWindow();
            if (MainWindow.Offscreen) win.ShowActivated = false;
            win.Loaded += delegate
            {
                if (args.Length > 0) win.OpenPaths(args);
                Flush();
                win.RunScript();
            };
            return app.Run(win);
        }

        static string PipeName { get { return "vPhoto.Burst." + Process.GetCurrentProcess().SessionId; } }

        static bool Forward(string path)
        {
            bool created;
            try { burstMutex = new Mutex(false, @"Local\vPhoto.Burst", out created); }
            catch { return false; }
            if (created)
            {
                Thread t = new Thread(Listen);
                t.IsBackground = true;
                t.Start();
                return false;
            }
            burstMutex.Dispose();
            burstMutex = null;
            try
            {
                using (NamedPipeClientStream c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    c.Connect(1500);
                    byte[] b = Encoding.UTF8.GetBytes(Path.GetFullPath(path));
                    c.Write(b, 0, b.Length);
                    c.Flush();
                }
                return true;
            }
            catch { return false; }   // no listener (it already stopped): open in a window of its own
        }

        static void Listen()
        {
            DateTime end = DateTime.Now.AddMilliseconds(1500), hard = DateTime.Now.AddSeconds(6);
            try
            {
                while (DateTime.Now < end && DateTime.Now < hard)
                {
                    using (NamedPipeServerStream s = new NamedPipeServerStream(PipeName, PipeDirection.In, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        IAsyncResult ar = s.BeginWaitForConnection(null, null);
                        int wait = (int)Math.Max(1, (end - DateTime.Now).TotalMilliseconds);
                        if (!ar.AsyncWaitHandle.WaitOne(wait)) break;
                        s.EndWaitForConnection(ar);
                        MemoryStream ms = new MemoryStream();
                        byte[] buf = new byte[4096];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        string p = Encoding.UTF8.GetString(ms.ToArray());
                        end = DateTime.Now.AddMilliseconds(800);
                        Deliver(p);
                    }
                }
            }
            catch (Exception ex) { Log.Error("burst", ex); }
            try { burstMutex.Dispose(); } catch { }
        }

        static void Deliver(string p)
        {
            lock (early) early.Add(p);
            MainWindow w = win;
            if (w != null) w.Dispatcher.BeginInvoke(new Action(Flush), DispatcherPriority.ApplicationIdle);
        }

        // UI thread. Before Loaded the Loaded handler flushes (after it opened the first file).
        static void Flush()
        {
            if (win == null || !win.IsLoaded) return;
            List<string> l;
            lock (early) { l = new List<string>(early); early.Clear(); }
            foreach (string p in l) win.AddBurst(p);
        }

        // ---------- registration (current user only) ----------

        const string ProgId = "vPhoto.Image";

        public static string Register()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                string cmd = "\"" + exe + "\" \"%1\"";
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
                {
                    k.SetValue("", "vPhoto image");
                    using (RegistryKey i = k.CreateSubKey("DefaultIcon")) i.SetValue("", "\"" + exe + "\",0");
                    using (RegistryKey c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", cmd);
                }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\vPhoto.exe"))
                {
                    k.SetValue("FriendlyAppName", "vPhoto");
                    using (RegistryKey c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", cmd);
                    using (RegistryKey st = k.CreateSubKey("SupportedTypes"))
                        foreach (string e in MetaReader.AllExt()) st.SetValue(e, "");
                }
                using (RegistryKey cap = Registry.CurrentUser.CreateSubKey(@"Software\vPhoto\Capabilities"))
                {
                    cap.SetValue("ApplicationName", "vPhoto");
                    cap.SetValue("ApplicationDescription", "Fast photo viewer with RAW support and compare modes");
                    using (RegistryKey fa = cap.CreateSubKey("FileAssociations"))
                        foreach (string e in MetaReader.AllExt()) fa.SetValue(e, ProgId);
                }
                using (RegistryKey ra = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                    ra.SetValue("vPhoto", @"Software\vPhoto\Capabilities");
                foreach (string e in MetaReader.AllExt())
                    using (RegistryKey ow = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + e + @"\OpenWithProgids"))
                        ow.SetValue(ProgId, new byte[0], RegistryValueKind.None);
                Native.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("register", ex);
                return "Couldn't register vPhoto: " + ex.Message;
            }
        }

        static void Unregister()
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Applications\vPhoto.exe", false);
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\vPhoto", false);
                using (RegistryKey ra = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true))
                    if (ra != null) ra.DeleteValue("vPhoto", false);
                foreach (string e in MetaReader.AllExt())
                    using (RegistryKey ow = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + e + @"\OpenWithProgids", true))
                        if (ow != null) ow.DeleteValue(ProgId, false);
                Native.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Error("unregister", ex); }
        }
    }

    static class Res
    {
        static readonly Dictionary<string, BitmapSource> cache = new Dictionary<string, BitmapSource>();

        public static BitmapSource Png(string name)
        {
            BitmapSource b;
            if (cache.TryGetValue(name, out b)) return b;
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                {
                    if (s == null) return null;
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = s;
                    bi.EndInit();
                    bi.Freeze();
                    b = bi;
                }
            }
            catch (Exception ex) { Log.Error("res " + name, ex); }
            cache[name] = b;
            return b;
        }
    }
}
