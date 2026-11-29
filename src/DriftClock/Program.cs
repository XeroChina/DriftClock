using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DriftClock
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            // Make the GDI coordinate space PHYSICAL before any window or Screen.Bounds call.
            // Without this, Screen.Bounds reports physical pixels while the paint surface is DWM-virtualized
            // (scaled by the display factor), so every layout metric rendered ~1.5x too large and drifted
            // off-screen on high-DPI displays.
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            RegisterCrashHandlers();

            ScreensaverArgs a = ScreensaverArgs.Parse(args);
            switch (a.Mode)
            {
                case SaverMode.Fullscreen: RunSaver(); break;
                case SaverMode.Preview: RunPreview(a.Handle); break;
                default: RunSettings(a.Handle); break;
            }
        }

        /// <summary>
        /// Three hooks covering every possible place an uncaught exception can surface in a WinForms process.
        /// All of them append to crash.log so a silent failure (screensaver, minimized preview) can still be diagnosed.
        /// </summary>
        private static void RegisterCrashHandlers()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => { LogCrash("ThreadException", e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { LogCrash("AppDomain", e.ExceptionObject as Exception); };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                LogCrash("TaskScheduler", e.Exception);
                e.SetObserved(); // keep the process alive if possible
            };
        }

        private static void RunSaver()
        {

            Settings settings = Settings.Load(Settings.DefaultPath);
            using (var data = new DataService(settings))
            {
                data.Start();
                Application.AddMessageFilter(new SaverInput());

                SaverForm primary = null;
                foreach (Screen screen in Screen.AllScreens.OrderBy(sc => sc.Primary))
                {
                    var form = new SaverForm(screen, screen.Primary, data, settings);
                    if (screen.Primary) primary = form;
                    form.Show();
                }
                if (primary == null) return;

                // Monitors added/removed/resized while running (dock, hot-plug, cable drop): the forms would sit on
                // stale bounds and a monitor could show the static desktop, so just close. Windows restarts the saver
                // on the next idle period.
                var initial = Screen.AllScreens.Select(sc => sc.Bounds).ToList();
                EventHandler onDisplayChange = (s, e) =>
                {
                    if (ScreenLayout.Differs(initial, Screen.AllScreens.Select(sc => sc.Bounds)))
                    {
                        try { primary.BeginInvoke(new Action(Application.Exit)); }
                        catch { Environment.Exit(0); }
                    }
                };
                SystemEvents.DisplaySettingsChanged += onDisplayChange;
                try { Application.Run(primary); }
                finally { SystemEvents.DisplaySettingsChanged -= onDisplayChange; }
            }
        }

        /// <summary>Best-effort crash log so a silent saver can still be diagnosed.</summary>
        private static void LogCrash(string source, Exception ex)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriftClock");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "crash.log"),
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + source + Environment.NewLine
                  + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }

        private static void RunPreview(IntPtr parent)
        {
            Settings settings = Settings.Load(Settings.DefaultPath);
            using (var data = new DataService(settings)) // cache only: Start() is not called, so no network
            using (var preview = new PreviewWindow(parent, data, settings))
            {
                preview.Attach();
                Application.Run(); // ends via Application.Exit() when the parent window goes away
            }
        }

        private static void RunSettings(IntPtr owner)
        {
            using (var form = new SettingsForm(Settings.Load(Settings.DefaultPath)))
            {
                if (owner != IntPtr.Zero) form.ShowDialog(new Win32Owner(owner));
                else form.ShowDialog();
            }
        }
    }
}
