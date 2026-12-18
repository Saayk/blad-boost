using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shapes = System.Windows.Shapes;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("GameBoost")]
[assembly: AssemblyDescription("GameBoost - Optimizador de PC para juegos")]
[assembly: AssemblyCompany("BLAD Studios")]
[assembly: AssemblyProduct("GameBoost")]
[assembly: AssemblyCopyright("© 2026 BLAD Studios")]
[assembly: AssemblyTrademark("GameBoost es una marca de BLAD Studios")]
[assembly: AssemblyVersion("1.3.1.0")]
[assembly: AssemblyFileVersion("1.3.1.0")]
[assembly: AssemblyInformationalVersion("1.3.1")]

namespace GameBoost
{
    static class Program
    {
        public static bool SelfTest;

        [STAThread]
        static int Main(string[] args)
        {
            var a = new HashSet<string>(args, StringComparer.OrdinalIgnoreCase);
            SelfTest = a.Contains("--selftest");
            var settings = Store.Load<Settings>("settings.json");
            L.Init(a.Contains("--lang-en") ? "en" : a.Contains("--lang-es") ? "es" : settings.Lang);
            if (a.Contains("--uninstall")) return RunUninstall();
            if (a.Contains("--autostart-on")) { Installer.SetAutostart(true); return Installer.AutostartEnabled() ? 0 : 1; }
            if (a.Contains("--autostart-off")) { Installer.SetAutostart(false); return Installer.AutostartEnabled() ? 1 : 0; }
            if (a.Contains("--benchtest"))
            {
                var r = Bench.Run((p, s) => { }, false);
                Directory.CreateDirectory(Store.Dir);
                File.WriteAllText(Path.Combine(Store.Dir, "benchtest.txt"), new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(r));
                return 0;
            }

            Mutex mutex = null;
            EventWaitHandle showEvt = null;
            if (!SelfTest)
            {
                bool created;
                mutex = new Mutex(true, "BLADStudios.GameBoost.Instance", out created);
                showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, "BLADStudios.GameBoost.Show");
                if (!created) { showEvt.Set(); return 0; }
            }

            int code = 0;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try { Directory.CreateDirectory(Store.Dir); File.WriteAllText(Path.Combine(Store.Dir, "error.log"), e.Exception.ToString()); } catch { }
                e.Handled = true;
                if (SelfTest) { code = 1; app.Shutdown(1); return; }
                MessageBox.Show(e.Exception.Message, "GameBoost");
            };
            Window w;
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml")) w = (Window)XamlReader.Load(st);
            try { w.Icon = BitmapFrame.Create(Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")); } catch { }
            L.Translate(w);
            var c = new Controller(w, settings, showEvt);
            if (SelfTest)
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -20000; w.Top = -20000; w.ShowActivated = false; w.ShowInTaskbar = false;
                w.Show();
                c.RunSelfTest();
            }
            else if (!a.Contains("--tray")) w.Show();
            app.Run();
            GC.KeepAlive(mutex);
            return code;
        }

        static int RunUninstall()
        {
            var r = MessageBox.Show(L.T("¿Quieres desinstalar GameBoost?") + "\n\n" +
                L.T("Sí: desinstalar y restaurar tu configuración original de Windows.") + "\n" +
                L.T("No: desinstalar y mantener la configuración actual."),
                "GameBoost", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return 0;
            var games = Store.Load<GameList>("games.json");
            if (games.Games != null) foreach (var g in games.Games) Sys.Ifeo(g.Proc, "Normal");
            Installer.Uninstall(r == MessageBoxResult.Yes);
            MessageBox.Show(L.T("GameBoost se desinstaló correctamente."), "GameBoost", MessageBoxButton.OK, MessageBoxImage.Information);
            return 0;
        }
    }

    class Rec
    {
        public int Sev; // 0 ok, 1 info, 2 medio, 3 alto
        public string Title, Desc, Btn;
        public Action Do;
    }

    class AppRec
    {
        public string Name, Desc, Url, Key, Glyph, Price;
        public bool Mine;
    }

    class BenchMetric
    {
        public string Glyph, Title, Fmt, Unit;
        public bool Higher;
        public Func<BenchResult, double> Get;
    }

    class Controller
    {
        const string UrlNvidia = "https://www.nvidia.com/es-la/software/nvidia-app/";
        const string UrlAmdGpu = "https://www.amd.com/es/products/software/adrenalin.html";
        const string UrlAmdDrivers = "https://www.amd.com/es/support/download/drivers.html";
        const string UrlIntel = "https://www.intel.com/content/www/us/en/support/intel-driver-support-assistant.html";

        static readonly Dictionary<string, string> KnownGames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "FortniteClient-Win64-Shipping", "Fortnite" }, { "VALORANT-Win64-Shipping", "VALORANT" }, { "cs2", "Counter-Strike 2" },
            { "r5apex", "Apex Legends" }, { "r5apex_dx12", "Apex Legends" }, { "RocketLeague", "Rocket League" }, { "GTA5", "GTA V" },
            { "GTA5_Enhanced", "GTA V" }, { "Overwatch", "Overwatch 2" }, { "League of Legends", "League of Legends" },
            { "RobloxPlayerBeta", "Roblox" }, { "Minecraft.Windows", "Minecraft" }, { "cod", "Call of Duty" }, { "FiveM", "FiveM" },
            { "eldenring", "Elden Ring" }, { "Marvel-Win64-Shipping", "Marvel Rivals" }, { "RainbowSix", "Rainbow Six Siege" },
            { "PUBG-Win64-Shipping", "PUBG" }, { "dota2", "Dota 2" }, { "TslGame", "PUBG" }, { "FC25", "EA SPORTS FC 25" }, { "FC26", "EA SPORTS FC 26" }
        };

        readonly Window win;
        Settings settings;
        GameList games;
        BenchList bench;
        SysInfo sys;
        List<string> installedApps;
        readonly List<string> adaptations = new List<string>();
        long junkBytes = -1;
        bool rebootPending, closing, statesLoaded, realExit, benchRunning, restoreArmed;
        readonly Dictionary<string, CheckBox> tweakSwitches = new Dictionary<string, CheckBox>();
        readonly Dictionary<string, CheckBox> cleanSwitches = new Dictionary<string, CheckBox>();
        readonly Dictionary<string, TextBlock> cleanSizes = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, TextBlock> catCounters = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, ImageSource> iconCache = new Dictionary<string, ImageSource>();

        TextBlock cpuVal, cpuSub, ramVal, ramSub, pingVal, pingSub, diskVal, diskSub;
        ScaleTransform cpuBar, ramBar, pingBar, diskBar;
        long lastIdle, lastKernel, lastUser;
        DispatcherTimer statTimer, toastTimer;

        WF.NotifyIcon tray;
        WF.ToolStripItem trayModeItem;
        UpdateInfo pendingUpdate;

        volatile bool sessionActive, sessionBusy;
        volatile string ignoredProc, sessionProc;
        DateTime sessionStart;
        Game sessionGame;
        string sessionName;
        List<string> stoppedSvcs = new List<string>(), closedApps = new List<string>();
        bool timerHeld;

        Game editing;
        bool deleteArmed;

        public Controller(Window w, Settings s, EventWaitHandle showEvt)
        {
            win = w;
            settings = s;
            games = Store.Load<GameList>("games.json");
            if (games.Games == null) games.Games = new List<Game>();
            bench = Store.Load<BenchList>("bench.json");
            if (bench.Items == null) bench.Items = new List<BenchResult>();

            E<TextBlock>("AboutTitle").Text = "GameBoost " + Installer.Version;
            E<TextBlock>("AboutRight").Text = "© 2026 BLAD Studios\n" + (Installer.RunningInstalled ? Tr("Versión instalada") : Tr("Versión portátil"));
            WireChrome();
            WireNav();
            BuildStats();
            BuildTweaks();
            BuildClean();
            BuildGeneral();
            BuildSettings();
            BuildCrosshair();
            BuildAim();
            BuildMacros();
            BuildNet();
            WireGames();
            WireDashboard();
            WireBench();
            BuildBench();
            BuildTips();
            BuildApps();
            RebuildGames();
            RebuildQuick();
            SetGreeting();
            SetRing(0, false);
            UpdateBackupInfo();

            statTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            statTimer.Tick += (x, e) => UpdateStats();
            statTimer.Start();
            new Thread(PingLoop) { IsBackground = true }.Start();

            if (!Program.SelfTest)
            {
                InitTray();
                new Thread(WatchLoop) { IsBackground = true }.Start();
                if (showEvt != null) new Thread(() => { while (true) { showEvt.WaitOne(); Ui(ShowWindow); } }) { IsBackground = true }.Start();
                if (settings.CheckUpdates)
                {
                    var ut = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                    ut.Tick += (x, e) => { ut.Stop(); CheckUpdates(false); };
                    ut.Start();
                }
            }
            win.Dispatcher.BeginInvoke(new Action(StartupScan), DispatcherPriority.Background);
            win.Closing += OnWindowClosing;
            AnimateStartup();
            Log("GameBoost " + Installer.Version + " " + Tr("iniciado"));
        }

        // ============================================================ helpers
        T E<T>(string name) where T : class { return (T)win.FindName(name); }
        static string Tr(string s) { return L.T(s); }
        static string Tf(string s, params object[] a) { return L.F(s, a); }
        Brush Br(string k) { return (Brush)win.FindResource(k); }
        Style St(string k) { return (Style)win.FindResource(k); }
        FontFamily IconFont { get { return (FontFamily)win.FindResource("Icons"); } }
        static SolidColorBrush Hex(string h) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h)); b.Freeze(); return b; }
        void Ui(Action a) { if (!closing) win.Dispatcher.BeginInvoke(a); }
        void Bg(Action a)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { a(); }
                catch (Exception ex) { Ui(() => { Log("Error: " + ex.Message); Toast("Error: " + ex.Message, 3); }); }
            });
        }

        TextBlock Txt(string t, double size, Brush fg, FontWeight? weight = null)
        {
            var tb = new TextBlock { Text = t, FontSize = size, Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis };
            if (weight.HasValue) tb.FontWeight = weight.Value;
            return tb;
        }
        TextBlock Cap(string t) { return new TextBlock { Text = t, Style = St("Cap") }; }
        TextBlock Glyph(string g, double size, Brush fg)
        {
            var tb = new TextBlock { Text = g, FontFamily = IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            if (fg != null) tb.Foreground = fg;
            return tb;
        }
        Border Badge(string text, string fg, string bg)
        {
            return new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 3), Background = Hex(bg), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex(fg) }
            };
        }
        Border IconBox(string glyph, string fg, string bg, double size = 34)
        {
            return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(9), Background = Hex(bg), Child = Glyph(glyph, size * 0.45, Hex(fg)), VerticalAlignment = VerticalAlignment.Top };
        }
        Button Btn(string text, string style, Action click)
        {
            var b = new Button { Content = text, Style = St(style), Padding = new Thickness(13, 7, 13, 7), FontSize = 12.5 };
            b.Click += (s, e) => click();
            return b;
        }

        FrameworkElement Row(string title, string desc, IEnumerable<UIElement> badges, FrameworkElement right, bool first, FrameworkElement left = null)
        {
            var g = new Grid { Margin = new Thickness(20, 14, 20, 14) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (left != null) { left.Margin = new Thickness(0, 0, 14, 0); left.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(left); }
            var sp = new StackPanel { Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
            var tl = new WrapPanel();
            tl.Children.Add(Txt(title, 13.5, Br("Text"), FontWeights.SemiBold));
            if (badges != null) foreach (var b in badges) tl.Children.Add(b);
            sp.Children.Add(tl);
            if (!string.IsNullOrEmpty(desc)) { var c = Cap(desc); c.Margin = new Thickness(0, 3, 0, 0); sp.Children.Add(c); }
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            if (right != null) { right.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(right, 2); g.Children.Add(right); }
            return new Border { BorderBrush = Br("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g };
        }

        static long NowSec() { return DateTime.Now.Ticks / TimeSpan.TicksPerSecond; }
        static DateTime FromSec(long s) { return new DateTime(s * TimeSpan.TicksPerSecond); }
        static string DateStr(long sec) { return FromSec(sec).ToString(L.En ? "MM/dd/yyyy HH:mm" : "dd/MM/yyyy HH:mm"); }

        // ============================================================ log / toast / tray
        readonly List<string> logLines = new List<string>();
        void Log(string msg)
        {
            if (!win.Dispatcher.CheckAccess()) { Ui(() => Log(msg)); return; }
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
            logLines.Add(line);
            var lb = E<TextBox>("LogBox");
            lb.AppendText((lb.Text.Length > 0 ? Environment.NewLine : "") + line);
            lb.ScrollToEnd();
        }

        void Toast(string msg, int kind, bool sticky = false)
        {
            if (!win.Dispatcher.CheckAccess()) { Ui(() => Toast(msg, kind, sticky)); return; }
            var t = E<Border>("Toast");
            E<TextBlock>("ToastText").Text = msg;
            var ic = E<TextBlock>("ToastIcon");
            ic.Text = kind == 0 ? "" : kind == 1 ? "" : kind == 2 ? "" : "";
            ic.Foreground = kind == 0 ? Br("Ok") : kind == 3 ? Br("Warn") : Br("Accent");
            t.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            var slide = t.RenderTransform as TranslateTransform;
            if (slide == null) { slide = new TranslateTransform(); t.RenderTransform = slide; }
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
            if (toastTimer != null) toastTimer.Stop();
            if (sticky) return;
            toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(3.2, msg.Length / 18.0)) };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); t.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300))); };
            toastTimer.Start();
        }

        void InitTray()
        {
            tray = new WF.NotifyIcon();
            try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Installer.CurrentExe); } catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            tray.Text = "GameBoost";
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add(Tr("Abrir GameBoost"), null, (s, e) => ShowWindow());
            trayModeItem = menu.Items.Add(Tr("Activar Modo Juego"), null, (s, e) => { if (sessionActive) EndSession(true); else StartSession(null, false, null); });
            menu.Items.Add(Tr("Mostrar/ocultar crosshair"), null, (s, e) => crossHost.Toggle());
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(Tr("Salir"), null, (s, e) => ExitApp());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (s, e) => ShowWindow();
            tray.Visible = true;
        }

        void Balloon(string title, string text)
        {
            if (tray == null) return;
            if (!win.Dispatcher.CheckAccess()) { Ui(() => Balloon(title, text)); return; }
            try { tray.ShowBalloonTip(4000, title, string.IsNullOrEmpty(text) ? " " : text, WF.ToolTipIcon.Info); } catch { }
        }

        void ShowWindow()
        {
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
            win.Topmost = true; win.Topmost = false;
        }

        void ExitApp() { realExit = true; win.Close(); }

        static void RelaunchDelayed(string exe, string args)
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & start \"\" \"" + exe + "\" " + args)
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }

        void OnWindowClosing(object s, CancelEventArgs e)
        {
            if (!realExit && settings.TrayOnClose && tray != null)
            {
                e.Cancel = true;
                win.Hide();
                if (!settings.TrayHintShown)
                {
                    Balloon(Tr("GameBoost sigue activo"), Tr("Está en la bandeja del sistema y activará el Modo Juego cuando abras un juego."));
                    settings.TrayHintShown = true;
                    Store.Save("settings.json", settings);
                }
                return;
            }
            closing = true;
            if (statTimer != null) statTimer.Stop();
            if (sessionActive)
            {
                SessionOps.StartServices(stoppedSvcs);
                if (timerHeld) { uint cur; Native.NtSetTimerResolution(5000, false, out cur); }
            }
            Store.Save("settings.json", settings);
            Store.Save("games.json", games);
            crossHost.Dispose();
            macroHost.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            Application.Current.Shutdown();
        }

        // ============================================================ chrome / nav
        void WireChrome()
        {
            E<Grid>("TitleBar").MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) win.DragMove(); };
            E<Button>("BtnMin").Click += (s, e) => win.WindowState = WindowState.Minimized;
            E<Button>("BtnClose").Click += (s, e) => win.Close();
        }

        readonly string[] pageNames = { "Dash", "Games", "Tweaks", "Net", "Clean", "Bench", "Cross", "Aim", "Macros", "Tips", "Apps", "Settings" };
        void WireNav()
        {
            foreach (var n in pageNames)
            {
                string name = n;
                E<RadioButton>("Nav" + name).Checked += (s, e) => ShowPage(name);
            }
        }
        void Nav(string name) { E<RadioButton>("Nav" + name).IsChecked = true; }
        // Transición al cambiar de pestaña: la página entra deslizándose y sus bloques aparecen uno tras otro.
        void ShowPage(string name)
        {
            foreach (var n in pageNames)
            {
                var p = E<ScrollViewer>("Page" + n);
                if (n != name) { p.Visibility = Visibility.Collapsed; continue; }
                p.Visibility = Visibility.Visible;
                p.ScrollToTop();
                var tt = new TranslateTransform(22, 0);
                p.RenderTransform = tt;
                p.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(22, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                var panel = p.Content as Panel;
                if (panel != null)
                {
                    int i = 0;
                    foreach (UIElement c in panel.Children) { if (i >= 14) break; AnimateIn(c, 40 + i * 35, 14, false); i++; }
                }
            }
            if (aimTrainer != null) { if (name == "Aim") aimTrainer.SetLook(CL); else aimTrainer.Stop(); }
            if (name == "Net") { CheckLinkWarnings(); StartNetLive(); if (!netAutoMeasured) { netAutoMeasured = true; MeasureRegions(); MeasureDns(); } }
            else StopNetLive();
            if (name == "Clean" && Cleaner.Items.All(i => i.Size < 0)) Analyze();
            if (name == "Apps") Bg(() => { var inst = Sys.InstalledApps(); Ui(() => { installedApps = inst; BuildApps(); }); });
        }

        // ============================================================ startup
        void StartupScan()
        {
            Bg(() =>
            {
                var info = SysInfo.Collect();
                var inst = Sys.InstalledApps();
                Ui(() =>
                {
                    sys = info; installedApps = inst;
                    ApplyProfile();
                    BuildTweaks();
                    if (statesLoaded) UpdateScore();
                    BuildSysList(); BuildProfileUi(); BuildTips(); BuildApps(); BuildRecs();
                    Log(Tr("Perfil detectado") + ": " + string.Join(" · ", Chips()));
                });
            });
            RefreshTweakStates();
            Bg(() =>
            {
                long j = 0;
                foreach (var id in new[] { "temp", "wintemp", "prefetch", "dumps", "recycle", "delivery" })
                {
                    var it = Cleaner.Get(id);
                    it.Size = Cleaner.Measure(it);
                    j += it.Size;
                }
                Ui(() => { junkBytes = j; UpdateCleanSizes(); BuildRecs(); });
            });
            ScanGames(false);
        }

        // ============================================================ hardware profile
        List<string> Chips()
        {
            var c = new List<string>();
            if (sys == null) return c;
            c.Add(Tr(sys.FormFactor));
            c.Add(sys.CpuVendor == "amd" ? (sys.DualX3D ? "AMD Ryzen X3D" : "AMD Ryzen") : sys.CpuVendor == "intel" ? (sys.IntelHybrid ? Tr("Intel híbrido (P+E)") : "Intel Core") : "CPU");
            c.Add(!sys.DedicatedGpu ? Tr("Gráficos integrados") : sys.GpuVendor == "nvidia" ? "NVIDIA GeForce" : sys.GpuVendor == "amd" ? "AMD Radeon" : sys.GpuVendor == "intel" ? "Intel Arc" : Tr("GPU dedicada"));
            if (sys.HybridGraphics) c.Add(Tr("Gráficos híbridos"));
            if (sys.Disk != "") c.Add(sys.Disk);
            if (sys.RamGB > 0) c.Add(sys.RamGB + " GB RAM");
            return c;
        }

        void ApplyProfile()
        {
            adaptations.Clear();
            if (sys.DualX3D)
            {
                var p = Tweaks.Get("power");
                p.Rec = false;
                p.Desc = Tf("No recomendado en tu {0}: los X3D de doble CCD necesitan core parking y el plan Equilibrado para llevar los juegos a los núcleos con 3D V-Cache.", sys.Cpu);
                adaptations.Add(Tr("CPU X3D de doble CCD: se mantiene el plan Equilibrado y no se cierra la Xbox Game Bar (el driver de V-Cache la necesita)."));
            }
            if (sys.IntelHybrid)
            {
                Tweaks.Get("throttle").Impact = 3;
                adaptations.Add(Tr("Intel con núcleos P y E: desactivar Power Throttling pasa a impacto alto, así el juego no termina en los E-cores."));
            }
            if (!sys.HagsSupported)
            {
                var h = Tweaks.Get("hags");
                h.Rec = false;
                string na = Tr("No disponible en tu gráfica.");
                if (!h.Desc.Contains(na)) h.Desc += " " + na;
                adaptations.Add(Tr("Programación de GPU por hardware fuera de las recomendaciones: tu gráfica no la soporta."));
            }
            if (!sys.DedicatedGpu)
            {
                Tweaks.Get("transp").Rec = true;
                adaptations.Add(Tr("Gráficos integrados: se recomienda quitar transparencias para liberar GPU y memoria compartida."));
            }
            if (sys.HybridGraphics) adaptations.Add(Tf("Gráficos híbridos: cada juego que abras con GameBoost se asigna a la {0}.", sys.Gpu));
            if (sys.HasBattery) adaptations.Add(Tr("Portátil: aviso automático si juegas con batería y consejos de energía específicos."));
            if (sys.IsHdd) adaptations.Add(Tr("Windows en disco duro (HDD): no se pausa SysMain ni se borra Prefetch, porque aceleran la carga en discos mecánicos."));
            if (sys.RamGB > 0 && sys.RamGB <= 8) adaptations.Add(Tf("{0} GB de RAM: liberación de RAM y cierre de apps activados en cada partida.", sys.RamGB));
            if (sys.GpuVendor == "nvidia") adaptations.Add(Tr("NVIDIA: consejos de Reflex y del Panel de control, revisión del driver y NVIDIA App en Apps recomendadas."));
            else if (sys.GpuVendor == "amd") adaptations.Add(Tr("AMD Radeon: consejos de Anti-Lag 2 y Adrenalin, revisión del driver y AMD Software en Apps recomendadas."));
            if (sys.CpuVendor == "amd") adaptations.Add(Tr("AMD Ryzen: se comprueban los drivers de chipset de AMD (mejoran el planificador y la gestión de energía)."));

            if (!settings.Adapted)
            {
                if (sys.DualX3D) settings.KillList = SessionOps.Without(settings.KillList, "GameBar");
                if (sys.IsHdd)
                {
                    settings.Services = SessionOps.Without(settings.Services, "SysMain");
                    cleanSwitches["prefetch"].IsChecked = false;
                    settings.CleanSel = Cleaner.Items.Where(i => cleanSwitches[i.Id].IsChecked == true).Select(i => i.Id).ToList();
                }
                settings.Adapted = true;
                Store.Save("settings.json", settings);
                E<TextBox>("KillBox").Text = settings.KillList;
                E<TextBox>("SvcBox").Text = settings.Services;
            }
        }

        WrapPanel ChipPanel(WrapPanel w)
        {
            w.Children.Clear();
            foreach (var c in Chips())
            {
                var b = Badge(c, "#FFC2C6", "#33111A");
                b.Margin = new Thickness(0, 0, 6, 6);
                b.Padding = new Thickness(9, 3, 9, 4);
                w.Children.Add(b);
            }
            return w;
        }

        void BuildProfileUi()
        {
            ChipPanel(E<WrapPanel>("SysChips"));
            ChipPanel(E<WrapPanel>("ProfileChips"));
            E<TextBlock>("ProfileTitle").Text = sys.Cpu + "  ·  " + sys.Gpu;
            var l = E<StackPanel>("ProfileList");
            l.Children.Clear();
            foreach (var a in adaptations)
            {
                var g = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var ic = Glyph("", 11, Hex("#FF6B75")); ic.Margin = new Thickness(0, 3, 10, 0); ic.VerticalAlignment = VerticalAlignment.Top;
                g.Children.Add(ic);
                var t = Cap(a); t.Foreground = Hex("#CFCFD6");
                Grid.SetColumn(t, 1); g.Children.Add(t);
                l.Children.Add(g);
            }
            E<Border>("ProfileBanner").Visibility = Visibility.Visible;
        }

        // ============================================================ dashboard
        void SetGreeting()
        {
            int h = DateTime.Now.Hour;
            E<TextBlock>("Greeting").Text = h >= 5 && h < 12 ? Tr("Buenos días") : h >= 12 && h < 20 ? Tr("Buenas tardes") : Tr("Buenas noches");
        }

        void WireDashboard()
        {
            E<Button>("BtnGameMode").Click += (s, e) => { if (sessionActive) EndSession(true); else StartSession(null, false, null); };
            E<Button>("BtnApplyRec").Click += (s, e) => ApplyRecommended();
            E<Button>("BtnApplyRec2").Click += (s, e) => ApplyRecommended();
            E<Button>("BtnRevertAll").Click += (s, e) => RevertAll();
            E<Button>("BtnRevertAll2").Click += (s, e) => RevertAll();
            E<Button>("BtnAllGames").Click += (s, e) => Nav("Games");
            E<Button>("UpdSkip").Click += (s, e) =>
            {
                if (pendingUpdate != null) { settings.SkipVersion = pendingUpdate.version; Store.Save("settings.json", settings); }
                E<Border>("UpdateBanner").Visibility = Visibility.Collapsed;
            };
            E<Button>("UpdGo").Click += (s, e) => InstallUpdate();
        }

        Border StatCard(string glyph, string title, string color, out TextBlock val, out TextBlock sub, out ScaleTransform bar, Button extra = null)
        {
            var card = new Border { Style = St("CardB"), Margin = new Thickness(6), Padding = new Thickness(18, 16, 18, 16) };
            var sp = new StackPanel();
            var head = new Grid();
            var hs = new StackPanel { Orientation = Orientation.Horizontal };
            hs.Children.Add(IconBox(glyph, color, "#1C1C20", 28));
            var tt = Txt(title, 12.5, Br("Sub")); tt.Margin = new Thickness(10, 0, 0, 0); tt.VerticalAlignment = VerticalAlignment.Center;
            hs.Children.Add(tt);
            head.Children.Add(hs);
            if (extra != null) { extra.HorizontalAlignment = HorizontalAlignment.Right; extra.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(extra); }
            sp.Children.Add(head);
            val = new TextBlock { Text = "—", FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0), FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
            sp.Children.Add(val);
            sub = Cap(" "); sub.TextTrimming = TextTrimming.CharacterEllipsis; sub.TextWrapping = TextWrapping.NoWrap;
            sp.Children.Add(sub);
            var track = new Grid { Height = 4, Margin = new Thickness(0, 12, 0, 0) };
            track.Children.Add(new Border { Background = Hex("#27272C"), CornerRadius = new CornerRadius(2) });
            bar = new ScaleTransform(0, 1);
            track.Children.Add(new Border { Background = Hex(color), CornerRadius = new CornerRadius(2), RenderTransform = bar });
            sp.Children.Add(track);
            card.Child = sp;
            return card;
        }

        void BuildStats()
        {
            var g = E<UniformGrid>("StatsGrid");
            var free = new Button { Style = St("Ghost"), Padding = new Thickness(8, 3, 8, 3), Content = new TextBlock { Text = Tr("Liberar"), FontSize = 12 } };
            free.Click += (s, e) => Bg(() => { Sys.PurgeStandby(); Toast(Tr("Memoria en espera (standby) liberada"), 0); Log(Tr("Memoria en espera (standby) liberada")); });
            g.Children.Add(StatCard("", Tr("Procesador"), "#E5242F", out cpuVal, out cpuSub, out cpuBar));
            g.Children.Add(StatCard("", Tr("Memoria RAM"), "#B5121F", out ramVal, out ramSub, out ramBar, free));
            g.Children.Add(StatCard("", Tr("Latencia de red"), "#22C55E", out pingVal, out pingSub, out pingBar));
            g.Children.Add(StatCard("", Tr("Disco del sistema"), "#F5A524", out diskVal, out diskSub, out diskBar));
            cpuSub.Text = Tf("{0} hilos", Environment.ProcessorCount);
            pingSub.Text = Tr("Midiendo...");
        }

        void Anim(ScaleTransform t, double v)
        {
            t.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(Math.Max(0, Math.Min(1, v)), TimeSpan.FromMilliseconds(500)) { EasingFunction = new CubicEase() });
        }

        int diskTick;
        void UpdateStats()
        {
            if (!win.IsVisible && !sessionActive) return;
            long idle, kernel, user;
            if (Native.GetSystemTimes(out idle, out kernel, out user))
            {
                if (lastKernel != 0)
                {
                    long di = idle - lastIdle, dt = (kernel - lastKernel) + (user - lastUser);
                    double pct = dt > 0 ? 1.0 - (double)di / dt : 0;
                    cpuVal.Text = Math.Round(pct * 100) + "%";
                    Anim(cpuBar, pct);
                }
                lastIdle = idle; lastKernel = kernel; lastUser = user;
            }
            var m = new Native.MEMORYSTATUSEX();
            if (Native.GlobalMemoryStatusEx(m))
            {
                double tot = m.ullTotalPhys / 1073741824.0, used = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                ramVal.Text = m.dwMemoryLoad + "%";
                ramSub.Text = Tf("{0} de {1} GB en uso", used.ToString("0.0"), tot.ToString("0"));
                Anim(ramBar, m.dwMemoryLoad / 100.0);
            }
            if (diskTick++ % 20 == 0)
            {
                try
                {
                    var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                    diskVal.Text = Sys.Fmt(d.AvailableFreeSpace);
                    diskSub.Text = Tf("libres de {0} en {1}", Sys.Fmt(d.TotalSize), d.Name.TrimEnd('\\')) + (sys != null && sys.Disk != "" ? " · " + sys.Disk : "");
                    Anim(diskBar, 1 - (double)d.AvailableFreeSpace / d.TotalSize);
                }
                catch { }
            }
            if (sessionActive)
            {
                var mins = (int)(DateTime.Now - sessionStart).TotalMinutes;
                E<TextBlock>("SessSub").Text = (sessionName != null ? sessionName + " · " : "") + (mins < 1 ? Tr("recién activado") : mins + " min");
            }
        }

        void PingLoop()
        {
            var samples = new List<long>();
            while (!closing)
            {
                if (!win.Dispatcher.Invoke(() => win.IsVisible)) { Thread.Sleep(3000); continue; }
                long ms = -1;
                try { using (var p = new Ping()) { var r = p.Send("1.1.1.1", 1500); if (r.Status == IPStatus.Success) ms = r.RoundtripTime; } } catch { }
                if (ms >= 0) { samples.Add(ms); if (samples.Count > 10) samples.RemoveAt(0); }
                long jitter = samples.Count > 1 ? (long)samples.Zip(samples.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
                long v = ms;
                Ui(() =>
                {
                    if (v < 0) { pingVal.Text = Tr("Sin red"); pingSub.Text = Tr("No hay respuesta de 1.1.1.1"); Anim(pingBar, 1); return; }
                    pingVal.Text = v + " ms";
                    pingSub.Text = "Jitter " + jitter + " ms · " + (v < 30 ? Tr("Excelente") : v < 60 ? Tr("Buena") : v < 100 ? Tr("Regular") : Tr("Alta"));
                    Anim(pingBar, Math.Min(1, v / 150.0));
                });
                Thread.Sleep(3000);
            }
        }

        double ringShown;
        void SetRing(double pct, bool animate)
        {
            var path = E<Shapes.Path>("RingArc");
            if (!animate) { DrawArc(path, pct); ringShown = pct; return; }
            double from = ringShown; int step = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            t.Tick += (s, e) =>
            {
                step++;
                double k = Math.Min(1, step / 40.0); k = 1 - Math.Pow(1 - k, 3);
                double v = from + (pct - from) * k;
                DrawArc(path, v);
                E<TextBlock>("ScoreText").Text = Math.Round(v * 100) + "%";
                if (step >= 40) { t.Stop(); ringShown = pct; }
            };
            t.Start();
        }
        static void DrawArc(Shapes.Path path, double pct)
        {
            double r = 61, c = 66;
            pct = Math.Max(0.0005, Math.Min(0.9995, pct));
            double ang = pct * 360, rad = (ang - 90) * Math.PI / 180;
            var fig = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
            fig.Segments.Add(new ArcSegment(new Point(c + r * Math.Cos(rad), c + r * Math.Sin(rad)), new Size(r, r), 0, ang > 180, SweepDirection.Clockwise, true));
            var geo = new PathGeometry(); geo.Figures.Add(fig);
            path.Data = geo;
        }

        void UpdateScore()
        {
            var rec = Tweaks.All.Where(t => t.Rec).ToList();
            int on = rec.Count(t => t.State);
            double pct = rec.Count == 0 ? 1 : (double)on / rec.Count;
            SetRing(pct, true);
            E<TextBlock>("ScoreSub").Text = Tf("{0} de {1} optimizaciones recomendadas activas", on, rec.Count);
            E<Button>("BtnApplyRec").Visibility = on < rec.Count ? Visibility.Visible : Visibility.Collapsed;
            E<TextBlock>("GreetingSub").Text = pct >= 1 ? Tr("Tu PC está lista para jugar.") : Tf("Tu PC está optimizada al {0}%. Activa lo que falta con un clic.", Math.Round(pct * 100));
            E<TextBlock>("TweaksSub").Text = Tf("{0} de {1} ajustes activos · Todo es reversible con un clic.", Tweaks.All.Count(t => t.State), Tweaks.All.Count);
            foreach (var cat in Tweaks.Cats)
            {
                TextBlock tb;
                if (!catCounters.TryGetValue(cat, out tb)) continue;
                var l = Tweaks.All.Where(t => t.Cat == cat).ToList();
                tb.Text = Tf("{0}/{1} activos", l.Count(t => t.State), l.Count);
            }
            UpdateBackupInfo();
        }

        void BuildSysList()
        {
            var l = E<StackPanel>("SysList");
            l.Children.Clear();
            ulong up = Native.GetTickCount64() / 1000;
            string upt = up > 86400 ? (up / 86400) + " d " + (up % 86400 / 3600) + " h" : (up / 3600) + " h " + (up % 3600 / 60) + " min";
            string drv = sys.GpuDriver == "" ? "—" : sys.GpuDriver + (sys.DriverDate.HasValue ? " · " + sys.DriverDate.Value.ToString("MM/yyyy") : "");
            var rows = new[]
            {
                new[] { "", Tr("Procesador"), sys.Cpu },
                new[] { "", Tr("Gráfica"), sys.Gpu },
                new[] { "", Tr("Driver gráfico"), drv },
                new[] { "", Tr("Memoria"), sys.Ram },
                new[] { "", Tr("Pantalla"), sys.Display + (sys.MaxHz > sys.Hz ? "  (" + Tf("máx. {0} Hz", sys.MaxHz) + ")" : "") },
                new[] { "", Tr("Sistema"), sys.Os },
                new[] { "", Tr("Encendido"), upt },
            };
            bool first = true;
            foreach (var r in rows)
            {
                var g = new Grid { Margin = new Thickness(20, 9, 20, 9) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var ic = Glyph(r[0], 14, Br("Mute")); ic.Margin = new Thickness(0, 1, 12, 0); ic.VerticalAlignment = VerticalAlignment.Top;
                g.Children.Add(ic);
                var sp = new StackPanel();
                sp.Children.Add(Txt(r[1], 11.5, Br("Sub")));
                var v = Txt(r[2], 13, Br("Text")); v.ToolTip = r[2];
                sp.Children.Add(v);
                Grid.SetColumn(sp, 1); g.Children.Add(sp);
                l.Children.Add(new Border { BorderBrush = Br("Line"), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = g });
                first = false;
            }
        }

        bool IsInstalled(string key)
        {
            return key != null && installedApps != null && installedApps.Any(n => n.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        string DriverUrl() { return sys.GpuVendor == "nvidia" ? UrlNvidia : sys.GpuVendor == "amd" ? UrlAmdGpu : UrlIntel; }

        void BuildRecs()
        {
            var recs = new List<Rec>();
            if (statesLoaded)
            {
                var pending = Tweaks.All.Where(t => t.Rec && !t.State).ToList();
                if (pending.Count > 0)
                    recs.Add(new Rec
                    {
                        Sev = pending.Any(t => t.Impact == 3) ? 3 : 2,
                        Title = pending.Count == 1 ? Tr("1 optimización recomendada sin aplicar") : Tf("{0} optimizaciones recomendadas sin aplicar", pending.Count),
                        Desc = string.Join(", ", pending.Take(4).Select(t => t.Title)) + (pending.Count > 4 ? " " + Tf("y {0} más.", pending.Count - 4) : "."),
                        Btn = Tr("Aplicar"), Do = ApplyRecommended
                    });
            }
            if (rebootPending)
                recs.Add(new Rec { Sev = 2, Title = Tr("Reinicia para completar los cambios"), Desc = Tr("Algunos ajustes (programación de GPU, timer, teclas especiales) se activan tras reiniciar.") });
            if (sys != null)
            {
                if (sys.MaxHz > sys.Hz && sys.Hz > 0)
                    recs.Add(new Rec { Sev = 3, Title = Tf("Tu pantalla está a {0} Hz pero soporta {1} Hz", sys.Hz, sys.MaxHz), Desc = Tr("Estás perdiendo fluidez. Cámbialo en Configuración > Pantalla > Pantalla avanzada > Frecuencia de actualización."), Btn = Tr("Abrir"), Do = () => Open("ms-settings:display-advanced") });
                if (sys.OnBattery)
                    recs.Add(new Rec { Sev = 3, Title = Tr("Estás usando la batería"), Desc = Tr("En batería la CPU y la GPU bajan su rendimiento. Conecta el cargador para jugar.") });
                if (sys.DriverDate.HasValue && sys.DedicatedGpu)
                {
                    int months = (int)((DateTime.Now - sys.DriverDate.Value).TotalDays / 30);
                    if (months >= 5)
                        recs.Add(new Rec
                        {
                            Sev = 2, Title = Tf("Driver de gráficos de hace {0} meses", months),
                            Desc = Tf("Tienes el driver {0}. Los drivers nuevos traen más FPS y correcciones para juegos recientes.", sys.GpuDriver),
                            Btn = Tr("Actualizar"), Do = () => Open(DriverUrl())
                        });
                }
                if (sys.CpuVendor == "amd" && installedApps != null && !IsInstalled("AMD Chipset Software"))
                    recs.Add(new Rec { Sev = sys.DualX3D ? 3 : 1, Title = Tr("Instala los drivers de chipset de AMD"), Desc = sys.DualX3D ? Tf("Imprescindibles en tu {0}: incluyen el driver que envía los juegos a los núcleos con 3D V-Cache.", sys.Cpu) : Tr("Mejoran el planificador de núcleos y la gestión de energía de tu Ryzen."), Btn = Tr("Descargar"), Do = () => Open(UrlAmdDrivers) });
                if (sys.Startup > 6)
                    recs.Add(new Rec { Sev = 1, Title = Tf("{0} programas se inician con Windows", sys.Startup), Desc = Tr("Desactiva los que no uses (launchers, actualizadores, Spotify...) para tener más RAM y CPU libres."), Btn = Tr("Gestionar"), Do = () => Open("taskmgr", "/0 /startup") });
                if ((sys.RamType == 26 && sys.RamMHz > 0 && sys.RamMHz <= 2666) || (sys.RamType == 34 && sys.RamMHz > 0 && sys.RamMHz <= 4800 && !sys.HasBattery))
                    recs.Add(new Rec { Sev = 1, Title = Tf("Tu RAM funciona a {0} MT/s", sys.RamMHz), Desc = Tr("Si tu memoria es de mayor velocidad, activa el perfil XMP/EXPO en la BIOS: puede dar un 5-15% más de FPS en juegos que dependen de la CPU.") });
                if (sys.RamGB > 0 && sys.RamGB < 12)
                    recs.Add(new Rec { Sev = 1, Title = Tf("Tienes {0} GB de RAM", sys.RamGB), Desc = Tr("Los juegos actuales piden 16 GB. Cierra el navegador antes de jugar; el Modo Juego ya cierra las apps en segundo plano.") });
                if (sys.IsHdd)
                    recs.Add(new Rec { Sev = 2, Title = Tr("Windows está en un disco duro (HDD)"), Desc = Tr("Un SSD es la mejora más notable que puedes hacer: cargas 5-10 veces más rápidas y menos tirones.") });
            }
            if (junkBytes > 300L * 1024 * 1024)
                recs.Add(new Rec { Sev = 2, Title = Tf("{0} en archivos basura", Sys.Fmt(junkBytes)), Desc = Tr("Temporales, prefetch, volcados de errores, papelera y caché de actualizaciones."), Btn = Tr("Limpiar"), Do = QuickClean });
            ulong upDays = Native.GetTickCount64() / 86400000;
            if (upDays >= 3)
                recs.Add(new Rec { Sev = 2, Title = Tf("Tu PC lleva {0} días encendida", upDays), Desc = Tr("Reiniciar libera memoria, cierra procesos colgados y aplica actualizaciones pendientes. El 'Inicio rápido' no cuenta como reinicio.") });
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                if ((double)d.AvailableFreeSpace / d.TotalSize < 0.12)
                    recs.Add(new Rec { Sev = 3, Title = Tf("Poco espacio en {0} ({1} libres)", d.Name.TrimEnd('\\'), Sys.Fmt(d.AvailableFreeSpace)), Desc = Tr("Con menos del 10-15% libre el SSD se vuelve más lento y Windows no puede actualizar bien."), Btn = Tr("Limpiar"), Do = () => Nav("Clean") });
            }
            catch { }
            if (bench.Items.Count == 0)
                recs.Add(new Rec { Sev = 1, Title = Tr("Mide el rendimiento de tu PC"), Desc = Tr("Ejecuta un benchmark para tener una referencia y comparar después de optimizar."), Btn = Tr("Abrir"), Do = () => Nav("Bench") });
            if (recs.Count == 0)
                recs.Add(new Rec { Sev = 0, Title = Tr("Todo en orden"), Desc = Tr("Tu PC está optimizada. Pulsa Jugar en cualquier juego y GameBoost hará el resto.") });

            recs = recs.OrderByDescending(r => r.Sev).ToList();
            var list = E<StackPanel>("RecsList");
            list.Children.Clear();
            int pend = recs.Count(r => r.Sev > 0);
            E<TextBlock>("RecsCount").Text = pend > 0 ? Tf("{0} pendientes", pend) : "";
            bool first = true;
            foreach (var r in recs)
            {
                string fg = r.Sev == 3 ? "#F5A524" : r.Sev == 2 ? "#FF7A83" : r.Sev == 1 ? "#D4D4D8" : "#22C55E";
                string bg = r.Sev == 3 ? "#2A2113" : r.Sev == 2 ? "#2A1014" : r.Sev == 1 ? "#1C1C20" : "#11261A";
                string gl = r.Sev == 3 ? "" : r.Sev == 2 ? "" : r.Sev == 1 ? "" : "";
                FrameworkElement btn = null;
                if (r.Do != null) { var a = r.Do; btn = Btn(r.Btn, "Secondary", () => a()); }
                list.Children.Add(Row(r.Title, r.Desc, null, btn, first, IconBox(gl, fg, bg)));
                first = false;
            }
        }

        void Open(string target, string args = null)
        {
            try { Process.Start(new ProcessStartInfo(target, args ?? "") { UseShellExecute = true }); } catch (Exception ex) { Toast(Tr("No se pudo abrir") + ": " + ex.Message, 3); }
        }

        // ============================================================ updates
        void CheckUpdates(bool manual)
        {
            if (manual) Toast(Tr("Buscando actualizaciones..."), 2, true);
            Bg(() =>
            {
                UpdateInfo u = null; string err = null;
                try { u = Updater.Check(); } catch (Exception ex) { err = ex.Message; }
                Ui(() =>
                {
                    if (u != null && (manual || u.version != settings.SkipVersion))
                    {
                        pendingUpdate = u;
                        E<TextBlock>("UpdTitle").Text = Tf("GameBoost {0} disponible", u.version);
                        E<TextBlock>("UpdNotes").Text = string.IsNullOrEmpty(u.notes) ? Tr("Incluye mejoras y correcciones.") : u.notes;
                        E<Border>("UpdateBanner").Visibility = Visibility.Visible;
                        if (manual) { Toast(Tf("GameBoost {0} disponible", u.version), 0); Nav("Dash"); }
                        if (!win.IsVisible) Balloon(Tf("GameBoost {0} disponible", u.version), Tr("Abre GameBoost para actualizar."));
                        Log(Tf("GameBoost {0} disponible", u.version));
                    }
                    else if (manual)
                        Toast(err != null ? Tr("No se pudo conectar con el servidor de actualizaciones") : Tf("Ya tienes la última versión ({0})", Installer.Version), err != null ? 3 : 0);
                });
            });
        }

        void InstallUpdate()
        {
            var u = pendingUpdate;
            if (u == null) return;
            E<Button>("UpdGo").IsEnabled = false;
            Bg(() =>
            {
                try
                {
                    string f = Updater.Download(u, p => Ui(() => E<TextBlock>("UpdNotes").Text = Tf("Descargando... {0}%", p)));
                    Log(Tf("Instalando GameBoost {0}", u.version));
                    Process.Start(new ProcessStartInfo(f, "--update") { UseShellExecute = true });
                    Ui(ExitApp);
                }
                catch (Exception ex)
                {
                    Ui(() => { E<Button>("UpdGo").IsEnabled = true; E<TextBlock>("UpdNotes").Text = Tr("No se pudo descargar la actualización") + ": " + ex.Message; });
                }
            });
        }

        // ============================================================ quick play
        void RebuildQuick()
        {
            var g = E<UniformGrid>("QuickGrid");
            g.Children.Clear();
            var list = games.Games.OrderByDescending(x => x.LastPlayed).ThenByDescending(x => x.Plays).ThenBy(x => x.Name).Take(4).ToList();
            if (list.Count == 0)
            {
                var b = new Border { Style = St("CardB"), Margin = new Thickness(6), Padding = new Thickness(18) };
                b.Child = Cap(Tr("Aún no hay juegos. Ve a Juegos y pulsa 'Buscar juegos' o 'Agregar juego'."));
                g.Columns = 1;
                g.Children.Add(b);
                return;
            }
            g.Columns = 4;
            foreach (var game in list)
            {
                var gm = game;
                var tile = new Border { Height = 96, Margin = new Thickness(6), CornerRadius = new CornerRadius(12), Background = HeaderBrush(gm), Cursor = Cursors.Hand, BorderBrush = Br("Line"), BorderThickness = new Thickness(1), ClipToBounds = true };
                var grid = new Grid();
                if (string.IsNullOrEmpty(gm.Image) || !File.Exists(gm.Image)) AddIconCenter(grid, gm, 30, new Thickness(0, 0, 0, 22));
                grid.Children.Add(new Border { CornerRadius = new CornerRadius(11), Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(215, 8, 10, 14), 90) });
                var name = Txt(gm.Name, 13, Brushes.White, FontWeights.SemiBold);
                name.VerticalAlignment = VerticalAlignment.Bottom; name.Margin = new Thickness(12, 0, 52, 11);
                grid.Children.Add(name);
                var play = new Button { Style = St("Round"), Content = "", Width = 32, Height = 32, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 10, 9) };
                play.Click += (s, e) => Play(gm);
                grid.Children.Add(play);
                tile.Child = grid;
                tile.MouseEnter += (s, e) => tile.BorderBrush = Hex("#8A1A22");
                tile.MouseLeave += (s, e) => tile.BorderBrush = Br("Line");
                g.Children.Add(tile);
            }
        }

        // ============================================================ games
        static readonly string[][] Palettes =
        {
            new[] { "#6A1820", "#26262C" }, new[] { "#5A1E25", "#3E1218" }, new[] { "#0F4C45", "#15304F" },
            new[] { "#4A2A0F", "#3A1418" }, new[] { "#1E3A5F", "#42131A" }, new[] { "#34343A", "#1C1C20" }
        };
        Brush HeaderBrush(Game g)
        {
            if (!string.IsNullOrEmpty(g.Image) && File.Exists(g.Image))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.UriSource = new Uri(g.Image); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 560; bi.EndInit(); bi.Freeze();
                    return new ImageBrush(bi) { Stretch = Stretch.UniformToFill };
                }
                catch { }
            }
            var p = Palettes[Math.Abs((g.Name ?? "").GetHashCode()) % Palettes.Length];
            return new LinearGradientBrush((Color)ColorConverter.ConvertFromString(p[0]), (Color)ColorConverter.ConvertFromString(p[1]), 35);
        }

        ImageSource GetIcon(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            ImageSource s;
            if (iconCache.TryGetValue(path, out s)) return s;
            try
            {
                using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    s = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    s.Freeze();
                }
            }
            catch { s = null; }
            iconCache[path] = s;
            return s;
        }

        void AddIconCenter(Grid grid, Game g, double size, Thickness margin)
        {
            var ic = GetIcon(g.Icon) ?? GetIcon(File.Exists(g.Target ?? "") ? g.Target : null);
            if (ic != null)
            {
                var img = new Image { Source = ic, Width = size, Height = size, Margin = margin, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                grid.Children.Add(img);
            }
            else
            {
                string ini = string.Concat((g.Name ?? "?").Split(new[] { ' ', '-', ':' }, StringSplitOptions.RemoveEmptyEntries).Take(2).Select(x => char.ToUpper(x[0])));
                grid.Children.Add(new TextBlock { Text = ini, FontSize = size * 1.1, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = margin });
            }
        }

        void WireGames()
        {
            E<Button>("BtnScan").Click += (s, e) => ScanGames(true);
            E<Button>("BtnAddGame").Click += (s, e) => OpenEditor(null);
            E<Button>("EdCancel").Click += (s, e) => CloseEditor();
            E<Button>("EdSave").Click += (s, e) => SaveEditor();
            E<Button>("EdBrowse").Click += (s, e) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = Tr("Programas") + " (*.exe)|*.exe|" + Tr("Todos los archivos") + " (*.*)|*.*", Title = Tr("Selecciona el ejecutable del juego") };
                if (d.ShowDialog(win) != true) return;
                E<TextBox>("EdTarget").Text = d.FileName;
                if (E<TextBox>("EdProc").Text.Trim() == "") E<TextBox>("EdProc").Text = Path.GetFileNameWithoutExtension(d.FileName);
                if (E<TextBox>("EdName").Text.Trim() == "") E<TextBox>("EdName").Text = Path.GetFileNameWithoutExtension(d.FileName);
            };
            E<Button>("EdDelete").Click += (s, e) =>
            {
                if (editing == null) return;
                if (!deleteArmed) { deleteArmed = true; E<TextBlock>("EdDeleteText").Text = Tr("¿Seguro? Pulsa otra vez"); return; }
                Sys.Ifeo(editing.Proc, "Normal");
                games.Games.Remove(editing);
                Store.Save("games.json", games);
                Toast(Tr("Juego eliminado") + ": " + editing.Name, 1);
                CloseEditor(); RebuildGames(); RebuildQuick();
            };
            E<Grid>("Overlay").MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == E<Grid>("Overlay")) CloseEditor(); };
        }

        void ScanGames(bool manual)
        {
            if (manual) Toast(Tr("Buscando juegos en Steam, Epic y Riot..."), 2, true);
            Bg(() =>
            {
                var found = Detect.All();
                Ui(() =>
                {
                    int added = 0;
                    foreach (var f in found)
                    {
                        var ex = games.Games.FirstOrDefault(x => x.Id == f.Id);
                        if (ex == null) { games.Games.Add(f); added++; continue; }
                        ex.Target = f.Target; ex.Image = f.Image ?? ex.Image; ex.Icon = f.Icon ?? ex.Icon; ex.Source = f.Source;
                        if (string.IsNullOrEmpty(ex.Proc)) ex.Proc = f.Proc;
                        if (string.IsNullOrEmpty(ex.Args)) ex.Args = f.Args;
                    }
                    Store.Save("games.json", games);
                    RebuildGames(); RebuildQuick();
                    if (manual) Toast(Tf("{0} juegos detectados", found.Count) + (added > 0 ? " · " + Tf("{0} nuevos", added) : ""), 0);
                    if (added > 0) Log(Tf("{0} juegos nuevos detectados", added));
                });
            });
        }

        void RebuildGames()
        {
            var w = E<WrapPanel>("GamesWrap");
            w.Children.Clear();
            var list = games.Games.OrderByDescending(x => x.LastPlayed).ThenBy(x => x.Name).ToList();
            E<TextBlock>("GamesSub").Text = list.Count == 0 ? Tr("No hay juegos todavía. Búscalos automáticamente o agrégalos a mano.") :
                (list.Count == 1 ? Tr("1 juego") : Tf("{0} juegos", list.Count)) + " · " + Tr("Pulsa ▶ y GameBoost optimiza la PC, cierra lo que sobra y abre el juego.");
            foreach (var g in list) w.Children.Add(GameCard(g));

            var add = new Grid { Width = 270, Height = 222, Margin = new Thickness(0, 0, 12, 12), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var rect = new Shapes.Rectangle { RadiusX = 12, RadiusY = 12, Stroke = Hex("#313137"), StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 } };
            add.Children.Add(rect);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(Glyph("", 22, Br("Sub")));
            var t = Txt(Tr("Agregar juego"), 13, Br("Sub")); t.Margin = new Thickness(0, 10, 0, 0); t.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(t);
            add.Children.Add(sp);
            add.MouseEnter += (s, e) => rect.Stroke = Br("Accent");
            add.MouseLeave += (s, e) => rect.Stroke = Hex("#313137");
            add.MouseLeftButtonUp += (s, e) => OpenEditor(null);
            w.Children.Add(add);
        }

        FrameworkElement GameCard(Game g)
        {
            var card = new Border { Width = 270, Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(12), Background = Br("Card"), BorderBrush = Br("Line"), BorderThickness = new Thickness(1) };
            var sp = new StackPanel();
            var head = new Border { Height = 126, CornerRadius = new CornerRadius(11, 11, 0, 0), Background = HeaderBrush(g) };
            var hg = new Grid();
            if (string.IsNullOrEmpty(g.Image) || !File.Exists(g.Image)) AddIconCenter(hg, g, 40, new Thickness(0));
            string srcCol = g.Source == "Steam" ? "#66C0F4" : g.Source == "Epic" ? "#F5F5F7" : g.Source == "Riot" ? "#FF6B6B" : "#FF9AA1";
            hg.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 3), Background = new SolidColorBrush(Color.FromArgb(190, 10, 12, 18)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10),
                Child = new TextBlock { Text = g.Source == "Manual" || g.Source == null ? Tr("Manual") : g.Source, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Hex(srcCol) }
            });
            head.Child = hg;
            sp.Children.Add(head);

            var bottom = new Grid { Margin = new Thickness(16, 13, 12, 14) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition());
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Txt(g.Name, 14, Br("Text"), FontWeights.SemiBold));
            string sub = g.LastPlayed > 0 ? Tr("Jugado") + " " + Ago(FromSec(g.LastPlayed)) : (string.IsNullOrEmpty(g.Proc) ? Tr("Sin proceso configurado") : g.Proc + ".exe");
            var st = Txt(sub, 12, Br("Sub")); st.Margin = new Thickness(0, 2, 0, 0);
            info.Children.Add(st);
            bottom.Children.Add(info);
            var edit = new Button { Style = St("Ghost"), Content = Glyph("", 13, null), Margin = new Thickness(0, 0, 6, 0), ToolTip = Tr("Editar") };
            edit.Click += (s, e) => OpenEditor(g);
            Grid.SetColumn(edit, 1); bottom.Children.Add(edit);
            var play = new Button { Style = St("Round"), Content = "", ToolTip = Tr("Optimizar y jugar") };
            play.Click += (s, e) => Play(g);
            Grid.SetColumn(play, 2); bottom.Children.Add(play);
            sp.Children.Add(bottom);
            card.Child = sp;
            card.MouseEnter += (s, e) => card.BorderBrush = Hex("#5A141A");
            card.MouseLeave += (s, e) => card.BorderBrush = Br("Line");
            return card;
        }

        static string Ago(DateTime d)
        {
            var t = DateTime.Now - d;
            if (t.TotalMinutes < 60) return Tf("hace {0} min", Math.Max(1, (int)t.TotalMinutes));
            if (t.TotalHours < 24) return Tf("hace {0} h", (int)t.TotalHours);
            if (t.TotalDays < 2) return Tr("ayer");
            return Tf("hace {0} días", (int)t.TotalDays);
        }

        void OpenEditor(Game g)
        {
            editing = g; deleteArmed = false;
            E<TextBlock>("EdDeleteText").Text = Tr("Eliminar juego");
            E<Button>("EdDelete").Visibility = g == null ? Visibility.Collapsed : Visibility.Visible;
            E<TextBlock>("EdTitle").Text = g == null ? Tr("Agregar juego") : Tr("Editar") + " " + g.Name;
            E<TextBox>("EdName").Text = g == null ? "" : g.Name;
            E<TextBox>("EdTarget").Text = g == null ? "" : g.Target;
            E<TextBox>("EdArgs").Text = g == null ? "" : g.Args;
            E<TextBox>("EdProc").Text = g == null ? "" : g.Proc;
            string p = g == null ? "High" : (g.Priority ?? "High");
            E<RadioButton>(p == "Normal" ? "EdPrioN" : p == "AboveNormal" ? "EdPrioA" : "EdPrioH").IsChecked = true;
            var ov = E<Grid>("Overlay");
            ov.Visibility = Visibility.Visible;
            ov.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            E<TextBox>("EdName").Focus();
        }
        void CloseEditor() { E<Grid>("Overlay").Visibility = Visibility.Collapsed; editing = null; }

        void SaveEditor()
        {
            string name = E<TextBox>("EdName").Text.Trim(), target = E<TextBox>("EdTarget").Text.Trim();
            if (name == "" || target == "") { Toast(Tr("Pon al menos el nombre y el ejecutable o URL"), 3); return; }
            var g = editing;
            if (g == null) { g = new Game { Id = "manual:" + Guid.NewGuid().ToString("N"), Source = "Manual" }; games.Games.Add(g); }
            string oldProc = g.Proc;
            g.Name = name; g.Target = target;
            g.Args = E<TextBox>("EdArgs").Text.Trim();
            string proc = E<TextBox>("EdProc").Text.Trim();
            if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) proc = proc.Substring(0, proc.Length - 4);
            g.Proc = proc;
            g.Priority = E<RadioButton>("EdPrioN").IsChecked == true ? "Normal" : E<RadioButton>("EdPrioA").IsChecked == true ? "AboveNormal" : "High";
            if (g.Icon == null && File.Exists(target)) g.Icon = target;
            if (!string.IsNullOrEmpty(oldProc) && oldProc != proc) Sys.Ifeo(oldProc, "Normal");
            Sys.Ifeo(g.Proc, g.Priority);
            Store.Save("games.json", games);
            CloseEditor(); RebuildGames(); RebuildQuick();
            Toast(Tr("Guardado") + ": " + g.Name, 0);
        }

        // ============================================================ tweaks
        void BuildTweaks()
        {
            var list = E<StackPanel>("TweaksList");
            list.Children.Clear(); tweakSwitches.Clear(); catCounters.Clear();
            foreach (var cat in Tweaks.Cats)
            {
                list.Children.Add(new TextBlock { Text = Tr(cat).ToUpperInvariant(), Style = St("Sec") });
                var counter = Cap(""); counter.HorizontalAlignment = HorizontalAlignment.Right; counter.Margin = new Thickness(0, -27, 4, 10);
                catCounters[cat] = counter;
                list.Children.Add(counter);
                var card = new Border { Style = St("CardB"), Padding = new Thickness(0) };
                var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
                bool first = true;
                foreach (var t in Tweaks.All.Where(x => x.Cat == cat))
                {
                    var tw = t;
                    var badges = new List<UIElement>();
                    if (tw.Impact == 3) badges.Add(Badge(Tr("Impacto alto"), "#F5B04B", "#2A2113"));
                    else if (tw.Impact == 2) badges.Add(Badge(Tr("Impacto medio"), "#D4D4D8", "#232327"));
                    else badges.Add(Badge(Tr("Impacto bajo"), "#A1A1AA", "#1C1C20"));
                    if (tw.Rec) badges.Add(Badge(Tr("Recomendado"), "#FF8A93", "#2E1015"));
                    if (tw.Reboot) badges.Add(Badge(Tr("Requiere reinicio"), "#A1A1AA", "#1C1C20"));
                    var sw = new CheckBox { Style = St("Switch"), IsChecked = tw.State, IsEnabled = statesLoaded };
                    sw.Click += (s, e) => ToggleTweak(tw, sw);
                    tweakSwitches[tw.Id] = sw;
                    sp.Children.Add(Row(tw.Title, tw.Desc, badges, sw, first));
                    first = false;
                }
                card.Child = sp;
                list.Children.Add(card);
            }
        }

        void ToggleTweak(Tweak t, CheckBox sw)
        {
            bool want = sw.IsChecked == true;
            sw.IsEnabled = false;
            Bg(() =>
            {
                string err = null;
                try { if (want) t.Apply(); else t.Revert(); } catch (Exception ex) { err = ex.Message; }
                bool now = t.SafeCheck();
                Ui(() =>
                {
                    t.State = now; sw.IsChecked = now; sw.IsEnabled = true;
                    SyncTweakSwitches(t);
                    if (err != null) { Toast(Tf("No se pudo cambiar '{0}'", t.Title) + ": " + err, 3); Log("Error: " + t.Title + ": " + err); }
                    else
                    {
                        if (t.Reboot) rebootPending = true;
                        Toast((want ? Tr("Activado") : Tr("Desactivado")) + ": " + t.Title + (t.Reboot ? " · " + Tr("requiere reinicio") : ""), want ? 0 : 1);
                        Log((want ? Tr("Activado") : Tr("Desactivado")) + ": " + t.Title);
                    }
                    UpdateScore(); BuildRecs();
                });
            });
        }

        void RefreshTweakStates()
        {
            Bg(() =>
            {
                var states = Tweaks.All.ToDictionary(t => t.Id, t => t.SafeCheck());
                Ui(() =>
                {
                    statesLoaded = true;
                    foreach (var t in Tweaks.All)
                    {
                        t.State = states[t.Id];
                        CheckBox sw;
                        if (tweakSwitches.TryGetValue(t.Id, out sw)) { sw.IsChecked = t.State; sw.IsEnabled = true; }
                        if (netSwitches.TryGetValue(t.Id, out sw)) { sw.IsChecked = t.State; sw.IsEnabled = true; }
                    }
                    UpdateScore(); BuildRecs();
                });
            });
        }

        void ApplyRecommended()
        {
            var todo = Tweaks.All.Where(t => t.Rec && !t.State).ToList();
            if (todo.Count == 0) { Toast(Tr("Ya tienes todas las optimizaciones recomendadas"), 0); return; }
            Toast(Tf("Aplicando {0} optimizaciones...", todo.Count), 2, true);
            Bg(() =>
            {
                int ok = 0;
                foreach (var t in todo) { try { t.Apply(); ok++; if (t.Reboot) rebootPending = true; } catch (Exception ex) { Log("Error: " + t.Title + ": " + ex.Message); } }
                Log(Tf("{0} optimizaciones aplicadas", ok));
                Ui(() => Toast(Tf("{0} optimizaciones aplicadas", ok) + (rebootPending ? " · " + Tr("reinicia para completar") : ""), 0));
                RefreshTweakStates();
            });
        }

        void RevertAll()
        {
            var todo = Tweaks.All.Where(t => t.State).ToList();
            if (todo.Count == 0) { Toast(Tr("No hay ajustes que restaurar"), 1); return; }
            Toast(Tr("Restaurando valores de Windows..."), 2, true);
            Bg(() =>
            {
                foreach (var t in todo) { try { t.Revert(); } catch (Exception ex) { Log("Error: " + t.Title + ": " + ex.Message); } }
                Log(Tf("{0} ajustes restaurados a los valores de Windows", todo.Count));
                Ui(() => Toast(Tr("Windows restaurado a sus valores por defecto"), 0));
                RefreshTweakStates();
            });
        }

        // ============================================================ clean
        void BuildClean()
        {
            var list = E<StackPanel>("CleanList");
            var sel = settings.CleanSel ?? Cleaner.Items.Where(i => i.Def).Select(i => i.Id).ToList();
            bool first = true;
            foreach (var it in Cleaner.Items)
            {
                var sw = new CheckBox { Style = St("Switch"), IsChecked = sel.Contains(it.Id) };
                sw.Click += (s, e) => { settings.CleanSel = Cleaner.Items.Where(x => cleanSwitches[x.Id].IsChecked == true).Select(x => x.Id).ToList(); UpdateCleanTotal(); };
                cleanSwitches[it.Id] = sw;
                var size = new TextBlock { Text = it.Kind == 2 ? "" : "—", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Br("Sub"), MinWidth = 70, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
                cleanSizes[it.Id] = size;
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                right.Children.Add(size); right.Children.Add(sw);
                list.Children.Add(Row(it.Name, it.Desc, null, right, first));
                first = false;
            }
            E<Button>("BtnAnalyze").Click += (s, e) => Analyze();
            E<Button>("BtnCleanNow").Click += (s, e) => CleanSelected();
            UpdateCleanLast();
        }

        void UpdateCleanLast()
        {
            E<TextBlock>("CleanLast").Text = settings.LastClean > 0 ? Tr("Última limpieza") + " " + Ago(FromSec(settings.LastClean)) + "\n" + Tf("{0} liberados", Sys.Fmt(settings.LastCleanBytes)) : "";
        }

        bool analyzing;
        void Analyze()
        {
            if (analyzing) return; analyzing = true;
            E<TextBlock>("CleanTotalSub").Text = Tr("Analizando...");
            foreach (var it in Cleaner.Items) if (it.Kind != 2) cleanSizes[it.Id].Text = "...";
            Bg(() =>
            {
                foreach (var it in Cleaner.Items)
                {
                    it.Size = Cleaner.Measure(it);
                    Ui(() => UpdateCleanSizes());
                }
                Ui(() =>
                {
                    analyzing = false;
                    junkBytes = new[] { "temp", "wintemp", "prefetch", "dumps", "recycle", "delivery" }.Sum(id => Math.Max(0, Cleaner.Get(id).Size));
                    UpdateCleanTotal(); BuildRecs();
                });
            });
        }

        void UpdateCleanSizes()
        {
            foreach (var it in Cleaner.Items)
            {
                if (it.Kind == 2) continue;
                var tb = cleanSizes[it.Id];
                tb.Text = it.Size < 0 ? "—" : Sys.Fmt(it.Size);
                tb.Foreground = it.Size > 100L * 1024 * 1024 ? Br("Text") : Br("Sub");
            }
            UpdateCleanTotal();
        }

        void UpdateCleanTotal()
        {
            if (Cleaner.Items.All(i => i.Size < 0)) return;
            long tot = Cleaner.Items.Where(i => cleanSwitches[i.Id].IsChecked == true && i.Size > 0).Sum(i => i.Size);
            E<TextBlock>("CleanTotal").Text = Sys.Fmt(tot);
            E<TextBlock>("CleanTotalSub").Text = analyzing ? Tr("Analizando...") : Tr("pueden liberarse con la selección actual");
        }

        void CleanSelected()
        {
            var sel = Cleaner.Items.Where(i => cleanSwitches[i.Id].IsChecked == true).ToList();
            if (sel.Count == 0) { Toast(Tr("Selecciona al menos una categoría"), 3); return; }
            RunClean(sel);
        }

        void QuickClean()
        {
            var ids = new List<string> { "temp", "wintemp", "dumps", "recycle", "dns", "delivery" };
            if (sys == null || !sys.IsHdd) ids.Add("prefetch");
            RunClean(ids.Select(Cleaner.Get).ToList());
        }

        void RunClean(List<CleanItem> items)
        {
            Toast(Tf("Limpiando {0} categorías...", items.Count), 2, true);
            E<Button>("BtnCleanNow").IsEnabled = false;
            Bg(() =>
            {
                long total = 0;
                foreach (var it in items)
                {
                    long f = Cleaner.Clean(it);
                    total += f;
                    if (it.Kind != 2) Log(Tr("Limpieza") + " · " + it.Name + ": " + Sys.Fmt(f));
                    it.Size = Cleaner.Measure(it);
                }
                Ui(() =>
                {
                    E<Button>("BtnCleanNow").IsEnabled = true;
                    settings.LastClean = NowSec(); settings.LastCleanBytes = total;
                    Store.Save("settings.json", settings);
                    junkBytes = new[] { "temp", "wintemp", "prefetch", "dumps", "recycle", "delivery" }.Sum(id => Math.Max(0, Cleaner.Get(id).Size));
                    UpdateCleanSizes(); UpdateCleanLast(); BuildRecs();
                    Toast(Tf("Limpieza completa · {0} liberados", Sys.Fmt(total)), 0);
                    Log(Tf("Limpieza completa · {0} liberados", Sys.Fmt(total)));
                });
            });
        }

        // ============================================================ benchmark
        static readonly BenchMetric[] Metrics =
        {
            new BenchMetric { Glyph = "", Title = "CPU · un núcleo", Get = r => r.Single, Fmt = "N0", Unit = "", Higher = true },
            new BenchMetric { Glyph = "", Title = "CPU · multinúcleo", Get = r => r.Multi, Fmt = "N0", Unit = "", Higher = true },
            new BenchMetric { Glyph = "", Title = "Temporizador", Get = r => r.TimerMs, Fmt = "0.00", Unit = " ms", Higher = false },
            new BenchMetric { Glyph = "", Title = "CPU en segundo plano", Get = r => r.IdleCpu, Fmt = "0.0", Unit = "%", Higher = false },
            new BenchMetric { Glyph = "", Title = "Procesos activos", Get = r => r.Procs, Fmt = "N0", Unit = "", Higher = false },
            new BenchMetric { Glyph = "", Title = "RAM libre", Get = r => r.RamFreeGB, Fmt = "0.0", Unit = " GB", Higher = true },
            new BenchMetric { Glyph = "", Title = "Ping", Get = r => r.Ping, Fmt = "0", Unit = " ms", Higher = false },
            new BenchMetric { Glyph = "", Title = "Jitter", Get = r => r.Jitter, Fmt = "0.0", Unit = " ms", Higher = false },
        };

        BenchResult Baseline
        {
            get
            {
                if (bench.Items.Count == 0) return null;
                int i = settings.BaselineIdx;
                return i >= 0 && i < bench.Items.Count ? bench.Items[i] : bench.Items[0];
            }
        }

        void WireBench()
        {
            E<Button>("BtnBench").Click += (s, e) => RunBench();
            E<Button>("BtnBaseline").Click += (s, e) => SetBaseline(bench.Items.Count - 1);
        }

        void SetBaseline(int idx)
        {
            settings.BaselineIdx = idx;
            Store.Save("settings.json", settings);
            BuildBench();
            Toast(Tr("Referencia actualizada"), 0);
        }

        // Devuelve (texto, fg, bg) del indicador de cambio
        static string[] DeltaStyle(double now, double baseV, bool higherBetter)
        {
            if (baseV <= 0 || now < 0) return null;
            double pct = (now - baseV) / baseV * 100;
            string txt = (pct >= 0 ? "+" : "−") + Math.Abs(pct).ToString("0.0") + "%";
            if (Math.Abs(pct) < 1.5) return new[] { "≈ " + Math.Abs(pct).ToString("0.0") + "%", "#A1A1AA", "#1C1C20" };
            bool better = higherBetter ? pct > 0 : pct < 0;
            return better ? new[] { txt, "#4ADE80", "#11261A" } : new[] { txt, "#F87171", "#2A1414" };
        }

        void BuildBench()
        {
            var last = bench.Items.LastOrDefault();
            var bl = Baseline;
            E<Button>("BtnBaseline").Visibility = last != null && last != bl ? Visibility.Visible : Visibility.Collapsed;
            var grid = E<UniformGrid>("BenchGrid");
            var hist = E<StackPanel>("BenchHistory");
            grid.Children.Clear(); hist.Children.Clear();
            var deltaB = E<Border>("BenchDelta");
            if (last == null)
            {
                E<TextBlock>("BenchScore").Text = "—";
                deltaB.Visibility = Visibility.Collapsed;
                E<TextBlock>("BenchSub").Text = Tr("Aún no hay resultados. Ejecuta el primer benchmark (tarda unos 15 segundos).");
                var c = Cap(Tr("El historial aparecerá aquí.")); c.Margin = new Thickness(20, 14, 20, 14);
                hist.Children.Add(c);
                return;
            }
            E<TextBlock>("BenchScore").Text = last.Score.ToString("N0");
            var ds = bl != null && bl != last ? DeltaStyle(last.Score, bl.Score, true) : null;
            if (ds != null)
            {
                deltaB.Visibility = Visibility.Visible; deltaB.Background = Hex(ds[2]);
                var dt = E<TextBlock>("BenchDeltaText"); dt.Text = ds[0]; dt.Foreground = Hex(ds[1]);
                E<TextBlock>("BenchSub").Text = Tf("Comparado con tu referencia del {0}", DateStr(bl.Time)) + (last.GameMode ? " · " + Tr("medido con Modo Juego activo") : "");
            }
            else
            {
                deltaB.Visibility = Visibility.Collapsed;
                E<TextBlock>("BenchSub").Text = Tr("Este resultado es tu referencia. Optimiza tu PC o activa el Modo Juego y vuelve a medir para ver la mejora.");
            }

            foreach (var m in Metrics)
            {
                double v = m.Get(last);
                var card = new Border { Style = St("CardB"), Margin = new Thickness(6), Padding = new Thickness(16, 14, 16, 14) };
                var sp = new StackPanel();
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(Glyph(m.Glyph, 12, Br("Mute")));
                var tt = Txt(Tr(m.Title), 12, Br("Sub")); tt.Margin = new Thickness(8, 0, 0, 0);
                head.Children.Add(tt);
                sp.Children.Add(head);
                var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                var val = Txt(v < 0 ? "—" : v.ToString(m.Fmt) + m.Unit, 20, Br("Text"), FontWeights.SemiBold);
                row.Children.Add(val);
                var d = bl != null && bl != last ? DeltaStyle(v, m.Get(bl), m.Higher) : null;
                if (d != null) { var b = Badge(d[0], d[1], d[2]); b.Margin = new Thickness(8, 4, 0, 0); row.Children.Add(b); }
                sp.Children.Add(row);
                if (bl != null && bl != last)
                {
                    double bv = m.Get(bl);
                    var c = Cap(Tr("Referencia") + ": " + (bv < 0 ? "—" : bv.ToString(m.Fmt) + m.Unit)); c.FontSize = 11.5; c.Margin = new Thickness(0, 4, 0, 0);
                    sp.Children.Add(c);
                }
                card.Child = sp;
                grid.Children.Add(card);
            }

            bool first = true;
            for (int i = bench.Items.Count - 1; i >= 0 && i >= bench.Items.Count - 10; i--)
            {
                var r = bench.Items[i];
                int idx = i;
                var badges = new List<UIElement>();
                if (r == bl) badges.Add(Badge(Tr("Referencia"), "#FFC2C6", "#4A1219"));
                if (r.GameMode) badges.Add(Badge(Tr("Modo Juego"), "#4ADE80", "#11261A"));
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                var sc = Txt(r.Score.ToString("N0"), 15, Br("Text"), FontWeights.SemiBold); sc.VerticalAlignment = VerticalAlignment.Center; sc.Margin = new Thickness(0, 0, 14, 0);
                right.Children.Add(sc);
                if (r != bl)
                {
                    var b = new Button { Style = St("Ghost"), Content = new TextBlock { Text = Tr("Usar como referencia"), FontSize = 12 }, Padding = new Thickness(10, 5, 10, 5) };
                    b.Click += (s, e) => SetBaseline(idx);
                    right.Children.Add(b);
                }
                hist.Children.Add(Row(DateStr(r.Time), Tf("CPU {0} / {1} · Temporizador {2} ms · Ping {3} ms", r.Single.ToString("N0"), r.Multi.ToString("N0"), r.TimerMs.ToString("0.00"), r.Ping < 0 ? "—" : r.Ping.ToString("0")), badges, right, first));
                first = false;
            }
        }

        void RunBench()
        {
            if (benchRunning) return;
            benchRunning = true;
            E<Button>("BtnBench").IsEnabled = false;
            E<StackPanel>("BenchProgress").Visibility = Visibility.Visible;
            E<Border>("BenchBar").Width = 0;
            bool gm = sessionActive;
            Bg(() =>
            {
                BenchResult r = null;
                try
                {
                    r = Bench.Run((p, step) => Ui(() =>
                    {
                        if (step != "") E<TextBlock>("BenchStep").Text = step;
                        E<Border>("BenchBar").BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(260 * p / 100.0, TimeSpan.FromMilliseconds(400)));
                    }), gm);
                }
                finally
                {
                    var res = r;
                    Ui(() =>
                    {
                        benchRunning = false;
                        E<Button>("BtnBench").IsEnabled = true;
                        E<StackPanel>("BenchProgress").Visibility = Visibility.Collapsed;
                        if (res == null) return;
                        bench.Items.Add(res);
                        if (bench.Items.Count > 50)
                        {
                            bench.Items.RemoveAt(0);
                            if (settings.BaselineIdx > 0) settings.BaselineIdx--; else settings.BaselineIdx = -1;
                        }
                        Store.Save("bench.json", bench);
                        BuildBench(); BuildRecs();
                        Toast(Tf("Benchmark completado · {0} puntos", res.Score.ToString("N0")), 0);
                        Log(Tf("Benchmark completado · {0} puntos", res.Score.ToString("N0")));
                    });
                }
            });
        }

        // ============================================================ settings
        void BuildGeneral()
        {
            var list = E<StackPanel>("GeneralList");
            list.Children.Clear();

            // Idioma
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            var restart = Btn(Tr("Reiniciar ahora"), "Secondary", () => { RelaunchDelayed(Installer.CurrentExe, ""); ExitApp(); });
            restart.Visibility = Visibility.Collapsed; restart.Margin = new Thickness(0, 0, 10, 0);
            foreach (var opt in new[] { new[] { "auto", Tr("Automático") }, new[] { "es", "Español" }, new[] { "en", "English" } })
            {
                string code = opt[0];
                var rb = new RadioButton { Style = St("Seg"), Content = opt[1], GroupName = "lang", IsChecked = (settings.Lang ?? "auto") == code };
                rb.Checked += (s, e) => { settings.Lang = code; Store.Save("settings.json", settings); restart.Visibility = Visibility.Visible; };
                seg.Children.Add(rb);
            }
            var segBorder = new Border { Background = Hex("#0F0F12"), CornerRadius = new CornerRadius(9), Padding = new Thickness(3), BorderBrush = Br("Line"), BorderThickness = new Thickness(1), Child = seg };
            var langRight = new StackPanel { Orientation = Orientation.Horizontal };
            langRight.Children.Add(restart); langRight.Children.Add(segBorder);
            list.Children.Add(Row(Tr("Idioma") + " · Language", Tr("Se aplica al reiniciar GameBoost."), null, langRight, true));

            Action<string, string, Func<bool>, Action<bool>> toggle = (title, desc, get, set) =>
            {
                var sw = new CheckBox { Style = St("Switch"), IsChecked = get() };
                sw.Click += (s, e) => { set(sw.IsChecked == true); Store.Save("settings.json", settings); };
                list.Children.Add(Row(title, desc, null, sw, false));
            };
            toggle(Tr("Detectar juegos automáticamente"), Tr("Activa el Modo Juego solo cuando abres un juego, aunque lo inicies desde Steam, Epic o un acceso directo."), () => settings.AutoDetect, v => settings.AutoDetect = v);
            toggle(Tr("Seguir en la bandeja al cerrar"), Tr("Al cerrar la ventana, GameBoost sigue en la bandeja del sistema para detectar tus juegos."), () => settings.TrayOnClose, v => settings.TrayOnClose = v);

            var auto = new CheckBox { Style = St("Switch"), IsEnabled = false };
            auto.Click += (s, e) =>
            {
                bool on = auto.IsChecked == true;
                auto.IsEnabled = false;
                Bg(() =>
                {
                    Installer.SetAutostart(on);
                    bool now = Installer.AutostartEnabled();
                    Ui(() =>
                    {
                        auto.IsChecked = now; auto.IsEnabled = true;
                        Toast(now ? Tr("GameBoost se iniciará con Windows (en la bandeja)") : Tr("GameBoost ya no se iniciará con Windows"), now == on ? 0 : 3);
                    });
                });
            };
            Bg(() => { bool on = Installer.AutostartEnabled(); Ui(() => { auto.IsChecked = on; auto.IsEnabled = true; }); });
            list.Children.Add(Row(Tr("Iniciar con Windows"), Tr("Arranca minimizado en la bandeja al iniciar sesión, listo para detectar tus juegos."), null, auto, false));

            toggle(Tr("Buscar actualizaciones automáticamente"), Tr("Comprueba al iniciar si hay una versión nueva de GameBoost."), () => settings.CheckUpdates, v => settings.CheckUpdates = v);

            // Instalación
            bool installed = Installer.RunningInstalled;
            FrameworkElement instBtn = installed
                ? (FrameworkElement)Btn(Tr("Desinstalar"), "Secondary", () =>
                {
                    try { Process.Start(new ProcessStartInfo(Installer.ExePath, "--uninstall") { UseShellExecute = true }); ExitApp(); }
                    catch (Exception ex) { Toast(ex.Message, 3); }
                })
                : Btn(Installer.IsInstalled ? Tr("Actualizar instalación") : Tr("Instalar en este PC"), "Primary", InstallSelf);
            list.Children.Add(Row(installed ? Tr("Instalado en este PC") : Tr("Versión portátil"),
                installed ? Installer.InstallDir : Tr("Instálalo para tener acceso en el menú Inicio, inicio con Windows y desinstalador en Configuración > Aplicaciones."),
                null, instBtn, false));
        }

        void InstallSelf()
        {
            Toast(Tr("Instalando GameBoost..."), 2, true);
            Bg(() =>
            {
                string src = Installer.CurrentExe;
                Installer.Install(() => File.OpenRead(src), true, false, step => Toast(step, 2, true));
                Ui(() =>
                {
                    Toast(Tr("Instalado. Abriendo la versión instalada..."), 0);
                    Log(Tr("GameBoost instalado en") + " " + Installer.InstallDir);
                    RelaunchDelayed(Installer.ExePath, "");
                    ExitApp();
                });
            });
        }

        void UpdateBackupInfo()
        {
            var d = Backup.Data;
            int n = Backup.Count;
            var btn = E<Button>("BtnRestoreBackup");
            if (n == 0)
            {
                E<TextBlock>("BackupInfo").Text = Tr("Todavía no hay copia: se crea automáticamente la primera vez que GameBoost cambia un ajuste.");
                btn.IsEnabled = false;
            }
            else
            {
                E<TextBlock>("BackupInfo").Text = Tf("Copia creada el {0} · {1} valores originales guardados. Devuelve Windows exactamente a como estaba antes de GameBoost.", DateStr(d.Created), n);
                btn.IsEnabled = true;
            }
        }

        void BuildSettings()
        {
            var list = E<StackPanel>("SessionList");
            var defs = new List<Tuple<string, string, Func<bool>, Action<bool>>>
            {
                Tuple.Create(Tr("Aplicar optimizaciones recomendadas"), Tr("Activa automáticamente los ajustes recomendados para tu PC que falten."), (Func<bool>)(() => settings.AutoTweaks), (Action<bool>)(v => settings.AutoTweaks = v)),
                Tuple.Create(Tr("Limpiar temporales"), Tr("Borra temporales y volcados de errores antes de abrir el juego."), (Func<bool>)(() => settings.CleanTemp), (Action<bool>)(v => settings.CleanTemp = v)),
                Tuple.Create(Tr("Cerrar apps en segundo plano"), Tr("Cierra las apps de la lista de abajo (OneDrive, Teams, Widgets...)."), (Func<bool>)(() => settings.CloseApps), (Action<bool>)(v => settings.CloseApps = v)),
                Tuple.Create(Tr("Reabrir apps al terminar"), Tr("Vuelve a abrir las apps cerradas cuando sales del juego."), (Func<bool>)(() => settings.ReopenApps), (Action<bool>)(v => settings.ReopenApps = v)),
                Tuple.Create(Tr("Pausar servicios de Windows"), Tr("Detiene indexación, telemetría y Windows Update durante la partida."), (Func<bool>)(() => settings.PauseServices), (Action<bool>)(v => settings.PauseServices = v)),
                Tuple.Create(Tr("Liberar memoria RAM en espera"), Tr("Vacía la lista standby para que el juego tenga más RAM libre al cargar."), (Func<bool>)(() => settings.PurgeRam), (Action<bool>)(v => settings.PurgeRam = v)),
                Tuple.Create(Tr("Limpiar caché DNS"), Tr("Evita fallos de conexión a servidores con direcciones antiguas."), (Func<bool>)(() => settings.FlushDns), (Action<bool>)(v => settings.FlushDns = v)),
                Tuple.Create(Tr("Timer del sistema a 0.5 ms"), Tr("Mejora la precisión del frametime y del input mientras dure la sesión."), (Func<bool>)(() => settings.Timer), (Action<bool>)(v => settings.Timer = v)),
                Tuple.Create(Tr("Restaurar todo al cerrar el juego"), Tr("Reanuda servicios y apps automáticamente cuando el juego se cierra."), (Func<bool>)(() => settings.RestoreOnExit), (Action<bool>)(v => settings.RestoreOnExit = v)),
                Tuple.Create(Tr("Minimizar GameBoost al jugar"), Tr("Se oculta en la barra de tareas al lanzar el juego."), (Func<bool>)(() => settings.Minimize), (Action<bool>)(v => settings.Minimize = v)),
            };
            bool first = true;
            foreach (var d in defs)
            {
                var def = d;
                var sw = new CheckBox { Style = St("Switch"), IsChecked = def.Item3() };
                sw.Click += (s, e) => { def.Item4(sw.IsChecked == true); Store.Save("settings.json", settings); };
                list.Children.Add(Row(def.Item1, def.Item2, null, sw, first));
                first = false;
            }
            var kb = E<TextBox>("KillBox"); kb.Text = settings.KillList;
            kb.LostFocus += (s, e) => { settings.KillList = kb.Text; Store.Save("settings.json", settings); };
            var sb = E<TextBox>("SvcBox"); sb.Text = settings.Services;
            sb.LostFocus += (s, e) => { settings.Services = sb.Text; Store.Save("settings.json", settings); };
            E<Button>("BtnOpenData").Click += (s, e) => { Directory.CreateDirectory(Store.Dir); Open(Store.Dir); };
            E<Button>("BtnCheckUpdates").Click += (s, e) => CheckUpdates(true);
            E<Button>("BtnRestoreBackup").Click += (s, e) =>
            {
                var b = E<Button>("BtnRestoreBackup");
                if (!restoreArmed) { restoreArmed = true; b.Content = Tr("¿Seguro? Pulsa otra vez"); return; }
                restoreArmed = false; b.Content = Tr("Restaurar mi configuración original"); b.IsEnabled = false;
                Toast(Tr("Restaurando tu configuración original..."), 2, true);
                Bg(() =>
                {
                    int n = Backup.Restore();
                    rebootPending = true;
                    Log(Tf("Configuración original restaurada · {0} valores", n));
                    Ui(() => { Toast(Tf("Configuración original restaurada · {0} valores", n) + " · " + Tr("reinicia para completar"), 0); b.IsEnabled = true; });
                    RefreshTweakStates();
                });
            };
            E<Button>("BtnRestorePoint").Click += (s, e) =>
            {
                Toast(Tr("Creando punto de restauración (puede tardar un minuto)..."), 2, true);
                Bg(() =>
                {
                    string o = Sys.Run("powershell", "-NoProfile -ExecutionPolicy Bypass -Command \"Enable-ComputerRestore -Drive $env:SystemDrive -ErrorAction SilentlyContinue; Checkpoint-Computer -Description 'GameBoost' -RestorePointType MODIFY_SETTINGS\"");
                    bool ok = string.IsNullOrWhiteSpace(o);
                    Log(ok ? Tr("Punto de restauración creado") : Tr("Punto de restauración") + ": " + o.Trim());
                    Toast(ok ? Tr("Punto de restauración creado") : Tr("Windows solo permite 1 punto cada 24 h o la protección está desactivada"), ok ? 0 : 3);
                });
            };
        }

        // ============================================================ tips
        static bool Rx(string s, string pattern) { return System.Text.RegularExpressions.Regex.IsMatch(s ?? "", pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase); }

        void BuildTips()
        {
            var list = E<StackPanel>("TipsList");
            list.Children.Clear();
            var mine = new List<string[]>();
            if (sys != null)
            {
                if (sys.GpuVendor == "nvidia")
                {
                    mine.Add(new[] { "", Tr("NVIDIA Reflex: Activado + Boost"), Tr("En Fortnite, Valorant, CS2, Apex y COD. Es la mayor reducción de latencia que existe: hasta un 30-50% menos.") });
                    mine.Add(new[] { "", Tr("Panel de control NVIDIA"), Tr("Administración de energía: 'Preferir rendimiento máximo'. Modo de baja latencia: 'Activado' en juegos sin Reflex. Tamaño de caché de shaders: 10 GB.") });
                    if (Rx(sys.Gpu, @"RTX\s*[2-5]0")) mine.Add(new[] { "", Tf("DLSS en tu {0}", sys.Gpu.Replace("NVIDIA ", "").Replace("GeForce ", "")), Tr("Activa DLSS en modo Calidad o Equilibrado: más FPS con una imagen casi idéntica a la nativa.") + (Rx(sys.Gpu, @"RTX\s*[45]0") ? " " + Tr("Tu GPU también soporta Frame Generation.") : "") });
                }
                else if (sys.GpuVendor == "amd" && sys.DedicatedGpu)
                {
                    mine.Add(new[] { "", "AMD Anti-Lag 2", Tr("Actívalo en Adrenalin (y en el juego si lo soporta). Desactiva Radeon Chill y Enhanced Sync para mínima latencia.") });
                    mine.Add(new[] { "", Tr("Adrenalin: perfil eSports"), Tr("Usa el perfil gráfico 'eSports' y FSR en los juegos que lo incluyan para ganar FPS.") });
                }
                else if (!sys.DedicatedGpu)
                    mine.Add(new[] { "", Tr("Gráficos integrados"), Tr("Usa FSR/XeSS en modo Rendimiento, resolución 1080p o menor y, si tu BIOS lo permite, asigna más memoria de vídeo (UMA Frame Buffer).") });
                if (sys.DualX3D)
                    mine.Add(new[] { "", Tf("Tu {0}", sys.Cpu), Tr("Mantén el plan Equilibrado, la Game Bar y los drivers de chipset de AMD al día: así los juegos usan el CCD con 3D V-Cache.") });
                if (sys.MaxHz > 60)
                    mine.Add(new[] { "", Tf("Pantalla de {0} Hz", sys.MaxHz), (sys.Hz < sys.MaxHz ? Tf("Ahora está a {0} Hz: súbela a {1} Hz en Configuración > Pantalla > Pantalla avanzada.", sys.Hz, sys.MaxHz) + " " : "") +
                        Tf("Para FPS estables limita a {0} FPS (en el juego o en el panel de NVIDIA/AMD) con G-Sync/FreeSync activado. Si tu PC no aguanta siempre {1}, pon un tope que sí aguante: un frametime parejo se nota más que FPS altos que suben y bajan.", sys.MaxHz - 3, sys.MaxHz) + (sys.HasBattery ? "" : " " + Tr("Usa cable DisplayPort o HDMI 2.0+.")) });
                if (sys.RamGB > 0 && sys.RamGB < 16)
                    mine.Add(new[] { "", Tf("{0} GB de RAM", sys.RamGB), Tr("Cierra el navegador antes de jugar: Chrome puede ocupar 1-3 GB. El Modo Juego ya cierra las apps en segundo plano.") });
                if (sys.HasBattery)
                    mine.Add(new[] { "", Tr("Portátil"), Tr("Juega enchufado y sobre una superficie dura o una base con ventilación: el calor es lo que más rendimiento le quita a un portátil.") + (sys.HybridGraphics ? " " + Tr("Si tu marca tiene modo 'GPU dedicada / MUX', actívalo para unos FPS extra.") : "") });
                if (sys.HasBattery)
                {
                    // El modo de rendimiento del fabricante sube los límites de potencia de CPU y GPU: es lo que más estabiliza los FPS en un portátil.
                    string how = sys.Maker == "lenovo" ? Tr("Pulsa Fn+Q hasta el modo Rendimiento (luz roja o blanca) o elígelo en Lenovo Vantage / Legion Space.")
                        : sys.Maker == "asus" ? Tr("Elige el modo Turbo en Armoury Crate (Fn+F5 cambia de modo).")
                        : sys.Maker == "hp" ? Tr("Elige el modo Rendimiento en OMEN Gaming Hub o HP Command Center.")
                        : sys.Maker == "msi" ? Tr("Elige Extreme Performance en MSI Center (Fn+F7 cambia de modo).")
                        : sys.Maker == "acer" ? Tr("Elige el modo Turbo o Rendimiento en NitroSense o PredatorSense.")
                        : sys.Maker == "dell" ? Tr("Elige el modo Rendimiento en Alienware Command Center o Dell Power Manager.")
                        : sys.Maker == "gigabyte" ? Tr("Elige el modo Rendimiento en el Control Center de Gigabyte/AORUS.")
                        : Tr("Busca el modo Rendimiento o Turbo en la app de tu fabricante.");
                    string brand = sys.Maker == "" ? Tr("tu portátil") : sys.Maker == "hp" || sys.Maker == "msi" ? sys.Maker.ToUpperInvariant() : sys.Maker.Substring(0, 1).ToUpperInvariant() + sys.Maker.Substring(1);
                    mine.Add(new[] { "\uE945", Tf("Modo rendimiento de {0}", brand),
                        how + " " + Tr("Enchufado, sube los límites de potencia de la CPU y la GPU: los FPS dejan de subir y bajar. En modo Equilibrado o Silencioso el portátil se frena para no calentarse.") });
                }
            }
            if (mine.Count > 0) AddTipSection(list, Tr("PARA TU EQUIPO"), mine);

            AddTipSection(list, Tr("FORTNITE Y SHOOTERS COMPETITIVOS"), new List<string[]>
            {
                new[] { "", Tr("Modo de renderizado"), Tr("Fortnite: 'Rendimiento' da el máximo de FPS en PCs medias. DirectX 12 es mejor con GPU moderna, pero la primera partida compila shaders.") },
                new[] { "", Tr("Limita los FPS"), Tr("Un tope estable (Hz del monitor o un poco más) da un frametime más parejo que FPS altos que suben y bajan.") },
                new[] { "", Tr("Pantalla completa"), Tr("Usa pantalla completa o ventana sin bordes con 'Optimizaciones para juegos en ventana' activado (pestaña Optimizar).") },
                new[] { "", Tr("Calidad baja donde no se nota"), Tr("Sombras, efectos, post-procesado y hierba en bajo: más FPS y mejor visibilidad. Texturas según la VRAM de tu GPU.") },
                new[] { "", Tr("Mouse a 1000 Hz o más"), Tr("Configura el polling rate en el software de tu mouse y usa la sensibilidad de Windows en 6/11 (por defecto).") },
                new[] { "", Tr("Verifica los archivos del juego"), Tr("Si tienes tirones o crasheos: Epic > Biblioteca > ... > Administrar > Verificar. En Steam: Propiedades > Archivos instalados.") },
            });

            AddTipSection(list, Tr("WINDOWS Y HARDWARE"), new List<string[]>
            {
                new[] { "", Tr("Activa XMP / EXPO en la BIOS"), Tr("La RAM viene por defecto a velocidad básica. Activar su perfil puede dar un 5-15% más de FPS en juegos que dependen de la CPU.") },
                new[] { "", Tr("Drivers de GPU al día"), Tr("Actualiza desde NVIDIA App / AMD Adrenalin. Si hay problemas, haz una instalación limpia con DDU en modo seguro.") },
                new[] { "", Tr("Vigila las temperaturas"), Tr("CPU por encima de 90 °C o GPU por encima de 85 °C provocan throttling. Limpia el polvo y revisa la pasta térmica cada 2-3 años.") },
                new[] { "", Tr("Juegos en SSD / NVMe"), Tr("Cargas mucho más rápidas y menos tirones al cargar zonas. Deja al menos un 15% del disco libre.") },
                new[] { "", Tr("Reinicia de verdad"), Tr("Apagar con 'Inicio rápido' no limpia la memoria del kernel. Reinicia la PC cada pocos días o antes de una sesión larga.") },
                new[] { "", Tr("Evita los 'limpiadores de registro'"), Tr("No mejoran el rendimiento y pueden romper Windows. Un solo antivirus (Defender es suficiente).") },
            });

            AddTipSection(list, Tr("RED"), new List<string[]>
            {
                new[] { "", Tr("Usa cable Ethernet"), Tr("El Wi-Fi añade jitter y pérdida de paquetes. Si no puedes, usa 5 GHz y ponte cerca del router.") },
                new[] { "", Tr("Elige bien la región"), Tr("Juega en el servidor con menor ping (en Fortnite: Configuración > Juego > Región de matchmaking).") },
                new[] { "", Tr("Cuidado con las descargas"), Tr("Steam, Epic, OneDrive y Windows Update descargando en segundo plano disparan el ping. El Modo Juego pausa Windows Update.") },
                new[] { "", Tr("QoS en el router"), Tr("Si compartes conexión, activa QoS / prioridad para gaming en el router para la IP de tu PC.") },
            });
        }

        UniformGrid CardGrid(StackPanel list, string title)
        {
            list.Children.Add(new TextBlock { Text = title, Style = St("Sec") });
            var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-6, 0, -6, 0) };
            list.Children.Add(grid);
            return grid;
        }

        void AddTipSection(StackPanel list, string title, List<string[]> tips)
        {
            var grid = CardGrid(list, title);
            foreach (var t in tips)
            {
                var card = new Border { Style = St("CardB"), Margin = new Thickness(6), Padding = new Thickness(18, 16, 18, 16) };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(IconBox(t[0], "#FF6B75", "#2A0E12"));
                var sp = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
                var h = Txt(t[1], 13.5, Br("Text"), FontWeights.SemiBold); h.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(h);
                var c = Cap(t[2]); c.Margin = new Thickness(0, 4, 0, 0);
                sp.Children.Add(c);
                Grid.SetColumn(sp, 1); g.Children.Add(sp);
                card.Child = g;
                grid.Children.Add(card);
            }
        }

        // ============================================================ recommended apps
        void BuildApps()
        {
            var list = E<StackPanel>("AppsList");
            list.Children.Clear();
            bool known = sys != null;
            bool nv = known && sys.GpuVendor == "nvidia", amdG = known && sys.GpuVendor == "amd" && sys.DedicatedGpu, amdC = known && sys.CpuVendor == "amd";
            bool intel = known && (sys.CpuVendor == "intel" || sys.GpuVendor == "intel");
            bool weakGpu = known && (!sys.DedicatedGpu || sys.HasBattery);
            string free = Tr("Gratis");

            var drivers = new List<AppRec>();
            if (nv || !known) drivers.Add(new AppRec { Name = "NVIDIA App", Glyph = "", Price = free, Mine = nv, Url = UrlNvidia, Key = "NVIDIA app", Desc = Tr("Drivers Game Ready, ajustes óptimos por juego, filtros, ShadowPlay para grabar y overlay de rendimiento.") });
            if (amdG || !known) drivers.Add(new AppRec { Name = "AMD Software: Adrenalin", Glyph = "", Price = free, Mine = amdG, Url = UrlAmdGpu, Key = "AMD Software", Desc = Tr("Drivers Radeon con Anti-Lag 2, HYPR-RX, Radeon Boost, FSR a nivel de driver y grabación ReLive.") });
            if (amdC || !known) drivers.Add(new AppRec { Name = Tr("Drivers de chipset AMD"), Glyph = "", Price = free, Mine = amdC, Url = UrlAmdDrivers, Key = "AMD Chipset Software", Desc = Tr("Mejoran el planificador de núcleos y la energía de los Ryzen. Imprescindibles en los X3D.") });
            if (intel || !known) drivers.Add(new AppRec { Name = "Intel Driver & Support Assistant", Glyph = "", Price = free, Mine = intel, Url = UrlIntel, Key = "Driver & Support Assistant", Desc = Tr("Detecta y actualiza drivers de chipset, gráficos, Wi-Fi y Bluetooth de Intel.") });
            AddAppSection(list, Tr("DRIVERS PARA TU EQUIPO"), drivers);

            AddAppSection(list, Tr("MONITOREO"), new List<AppRec>
            {
                new AppRec { Name = "MSI Afterburner + RivaTuner", Glyph = "", Price = free, Url = "https://www.msi.com/Landing/afterburner/graphics-cards", Key = "MSI Afterburner", Desc = Tr("Overlay con FPS, frametime, temperaturas y uso en el juego. RivaTuner es el limitador de FPS más estable que existe.") },
                new AppRec { Name = "HWiNFO", Glyph = "", Price = free, Mine = known && sys.HasBattery, Url = "https://www.hwinfo.com/download/", Key = "HWiNFO", Desc = Tr("Todos los sensores del PC: temperaturas, consumo y si la CPU o GPU están haciendo throttling.") },
                new AppRec { Name = "CPU-Z", Glyph = "", Price = free, Url = "https://www.cpuid.com/softwares/cpu-z.html", Key = "CPU-Z", Desc = Tr("Comprueba la velocidad real de tu RAM (si XMP/EXPO está activo) y los datos exactos de tu CPU.") },
                new AppRec { Name = "CrystalDiskInfo", Glyph = "", Price = free, Mine = known && sys.IsHdd, Url = "https://crystalmark.info/en/software/crystaldiskinfo/", Key = "CrystalDiskInfo", Desc = Tr("Salud y temperatura de tus SSD y discos. Te avisa antes de que un disco falle.") },
            });

            AddAppSection(list, Tr("RENDIMIENTO Y MANTENIMIENTO"), new List<AppRec>
            {
                new AppRec { Name = "Process Lasso", Glyph = "", Price = Tr("Gratis / Pro"), Mine = known && (sys.IntelHybrid || sys.DualX3D), Url = "https://bitsum.com/", Key = "Process Lasso", Desc = Tr("Mantiene la prioridad y afinidad de cada juego de forma automática y evita que otros procesos le roben CPU.") },
                new AppRec { Name = "Display Driver Uninstaller (DDU)", Glyph = "", Price = free, Url = "https://www.guru3d.com/download/display-driver-uninstaller-download/", Key = null, Desc = Tr("Borra por completo el driver de la GPU antes de reinstalarlo. La solución a crasheos y tirones tras actualizar.") },
                new AppRec { Name = "Bulk Crap Uninstaller", Glyph = "", Price = free, Url = "https://www.bcuninstaller.com/", Key = "BCUninstaller", Desc = Tr("Desinstala bloatware y programas en lote, y limpia los restos que dejan.") },
                new AppRec { Name = "Lossless Scaling", Glyph = "", Price = Tr("De pago"), Mine = weakGpu, Url = "https://store.steampowered.com/app/993090/Lossless_Scaling/", Key = null, Desc = Tr("Frame generation y escalado para cualquier juego. Muy útil en portátiles y GPUs modestas para duplicar FPS.") },
            });

            AddAppSection(list, Tr("GRABAR Y TRANSMITIR"), new List<AppRec>
            {
                new AppRec { Name = "OBS Studio", Glyph = "", Price = free, Url = "https://obsproject.com/", Key = "OBS Studio", Desc = Tf("Graba y transmite usando el encoder de tu GPU ({0}) casi sin perder FPS. Reemplaza al Game DVR que desactivamos.", nv ? "NVENC" : amdG ? "AMF" : "hardware") },
            });
        }

        void AddAppSection(StackPanel list, string title, List<AppRec> apps)
        {
            if (apps.Count == 0) return;
            var grid = CardGrid(list, title);
            foreach (var a in apps.OrderByDescending(x => x.Mine))
            {
                var app = a;
                bool inst = IsInstalled(app.Key);
                var card = new Border { Style = St("CardB"), Margin = new Thickness(6), Padding = new Thickness(18, 16, 18, 16) };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(IconBox(app.Glyph, app.Mine ? "#FFFFFF" : "#FF6B75", app.Mine ? "#C41C28" : "#2A0E12", 38));
                var sp = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
                sp.Children.Add(Txt(app.Name, 13.5, Br("Text"), FontWeights.SemiBold));
                var badges = new WrapPanel { Margin = new Thickness(-8, 6, 0, 0) };
                if (app.Mine) badges.Children.Add(Badge(Tr("Para tu PC"), "#FFC2C6", "#4A1219"));
                if (inst) badges.Children.Add(Badge(Tr("Instalado"), "#4ADE80", "#11261A"));
                badges.Children.Add(Badge(app.Price, "#A1A1AA", "#1C1C20"));
                sp.Children.Add(badges);
                var c = Cap(app.Desc); c.Margin = new Thickness(0, 8, 0, 12);
                sp.Children.Add(c);
                var b = Btn(inst ? Tr("Sitio web") : Tr("Descargar"), inst ? "Secondary" : "Primary", () => Open(app.Url));
                b.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(b);
                Grid.SetColumn(sp, 1); g.Children.Add(sp);
                card.Child = g;
                grid.Children.Add(card);
            }
        }

        // ============================================================ session
        static string GameName(string proc)
        {
            string n;
            return KnownGames.TryGetValue(proc, out n) ? n : proc;
        }

        // Vigila los procesos y activa el Modo Juego automáticamente al abrir un juego
        void WatchLoop()
        {
            while (!closing)
            {
                Thread.Sleep(4000);
                try
                {
                    if (!settings.AutoDetect || sessionActive || sessionBusy) continue;
                    var running = new HashSet<string>(Process.GetProcesses().Select(p => p.ProcessName), StringComparer.OrdinalIgnoreCase);
                    if (ignoredProc != null && !running.Contains(ignoredProc)) ignoredProc = null;
                    Game g = games.Games.ToList().FirstOrDefault(x => !string.IsNullOrEmpty(x.Proc) && running.Contains(x.Proc) && !string.Equals(x.Proc, ignoredProc, StringComparison.OrdinalIgnoreCase));
                    string proc = g != null ? g.Proc : KnownGames.Keys.FirstOrDefault(k => running.Contains(k) && !string.Equals(k, ignoredProc, StringComparison.OrdinalIgnoreCase));
                    if (proc == null) continue;
                    var gg = g; var pp = proc;
                    Ui(() => { if (!sessionActive && !sessionBusy) { Log(Tf("{0} detectado: activando Modo Juego", gg != null ? gg.Name : GameName(pp))); StartSession(gg, false, pp); } });
                    Thread.Sleep(6000);
                }
                catch { }
            }
        }

        void Play(Game g)
        {
            if (string.IsNullOrWhiteSpace(g.Target)) { Toast(Tr("Este juego no tiene ejecutable o URL. Edítalo primero."), 3); OpenEditor(g); return; }
            if (sessionBusy) { Toast(Tr("Espera, estoy preparando la sesión..."), 1); return; }
            if (sessionActive)
            {
                sessionGame = g; sessionName = g.Name; sessionProc = string.IsNullOrEmpty(g.Proc) ? null : g.Proc;
                Bg(() => LaunchGame(g));
                return;
            }
            StartSession(g, true, null);
        }

        void SetSessionUi(bool active)
        {
            E<Shapes.Ellipse>("SessDot").Fill = active ? Br("Ok") : Br("Mute");
            E<TextBlock>("SessTitle").Text = active ? Tr("Modo Juego activo") : Tr("Modo Juego inactivo");
            E<TextBlock>("SessSub").Text = active ? (sessionName ?? Tr("recién activado")) : Tr("Pulsa Jugar en cualquier juego");
            E<TextBlock>("GameModeText").Text = active ? Tr("Desactivar Modo Juego") : Tr("Activar Modo Juego");
            E<TextBlock>("GameModeIcon").Text = active ? "" : "";
            if (crossHost != null) { crossHost.SetGameActive(active); SyncCrossUi(); }
            if (macroHost != null) macroHost.SetPaused(active);
            var b = E<Button>("BtnGameMode");
            b.Background = active ? Hex("#1F2A22") : Br("AccentGrad");
            b.BorderBrush = active ? Hex("#2E5C3E") : null;
            b.BorderThickness = new Thickness(active ? 1 : 0);
            if (tray != null)
            {
                trayModeItem.Text = active ? Tr("Desactivar Modo Juego") : Tr("Activar Modo Juego");
                string tt = active ? "GameBoost · " + Tr("Modo Juego activo") : "GameBoost";
                tray.Text = tt.Length > 63 ? tt.Substring(0, 63) : tt;
            }
        }

        void StartSession(Game g, bool launch, string runningProc)
        {
            if (sessionBusy || sessionActive) return;
            sessionBusy = true;
            E<Button>("BtnGameMode").IsEnabled = false;
            var s = settings;
            string kill = s.KillList, svcs = s.Services;
            if (sys != null && sys.DualX3D) kill = SessionOps.Without(kill, "GameBar");
            if (sys != null && sys.IsHdd) svcs = SessionOps.Without(svcs, "SysMain");
            string name = g != null ? g.Name : runningProc != null ? GameName(runningProc) : null;
            string proc = g != null && !string.IsNullOrEmpty(g.Proc) ? g.Proc : runningProc;
            string prio = g != null ? (g.Priority ?? "High") : "High";
            Toast(name != null ? Tf("Preparando tu PC para {0}...", name) : Tr("Activando Modo Juego..."), 2, true);
            Bg(() =>
            {
                var summary = new List<string>();
                try
                {
                    if (s.AutoTweaks)
                    {
                        int n = 0;
                        foreach (var t in Tweaks.All.Where(x => x.Rec).ToList())
                            if (!t.SafeCheck()) { try { t.Apply(); n++; if (t.Reboot) rebootPending = true; } catch { } }
                        if (n > 0) summary.Add(Tf("{0} ajustes", n));
                    }
                    if (s.CleanTemp)
                    {
                        long f = 0;
                        foreach (var id in new[] { "temp", "wintemp", "dumps" }) f += Cleaner.Clean(Cleaner.Get(id));
                        if (f > 0) summary.Add(Tf("{0} limpiados", Sys.Fmt(f)));
                    }
                    if (s.FlushDns) Sys.Run("ipconfig", "/flushdns");
                    if (s.CloseApps)
                    {
                        int cnt;
                        closedApps = SessionOps.KillApps(kill, out cnt);
                        if (cnt > 0) summary.Add(Tf("{0} apps cerradas", cnt));
                    }
                    else closedApps = new List<string>();
                    stoppedSvcs = s.PauseServices ? SessionOps.StopServices(svcs) : new List<string>();
                    if (stoppedSvcs.Count > 0) summary.Add(Tf("{0} servicios pausados", stoppedSvcs.Count));
                    if (s.PurgeRam) { Sys.PurgeStandby(); summary.Add(Tr("RAM liberada")); }
                    if (s.Timer) { uint cur; Native.NtSetTimerResolution(5000, true, out cur); timerHeld = true; }
                    sessionStart = DateTime.Now; sessionGame = g; sessionName = name; sessionProc = proc;
                    sessionActive = true;
                    string sum = summary.Count > 0 ? string.Join(" · ", summary) : "";
                    Log(Tr("Modo Juego activado") + (sum != "" ? ": " + sum : ""));
                    Ui(() =>
                    {
                        sessionBusy = false;
                        E<Button>("BtnGameMode").IsEnabled = true;
                        SetSessionUi(true);
                        Toast(Tr("Modo Juego activo") + (sum != "" ? " · " + sum : ""), 0);
                        if (runningProc != null || !win.IsVisible) Balloon(name != null ? Tf("Modo Juego activado para {0}", name) : Tr("Modo Juego activo"), sum);
                    });
                    RefreshTweakStates();
                    if (launch && g != null) LaunchGame(g);
                    else if (runningProc != null) WatchProc(runningProc, prio, g, false);
                }
                catch (Exception ex)
                {
                    Ui(() => { sessionBusy = false; E<Button>("BtnGameMode").IsEnabled = true; Toast("Error: " + ex.Message, 3); });
                }
            });
        }

        // GameBoost corre como administrador; Epic/Fortnite (EAC) fallan si se lanzan elevados.
        // explorer.exe abre el destino con los permisos del usuario normal.
        static void LaunchUnelevated(string target, string args)
        {
            string open = target;
            if (!string.IsNullOrWhiteSpace(args) && File.Exists(target))
            {
                // explorer no acepta argumentos: se pasan mediante un acceso directo temporal
                string lnk = Path.Combine(Path.GetTempPath(), "gb_launch_" + Guid.NewGuid().ToString("N") + ".lnk");
                var shellT = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(shellT);
                object sc = shellT.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                var scT = sc.GetType();
                scT.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { target });
                scT.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { args });
                scT.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
                scT.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
                open = lnk;
                ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(30000); try { File.Delete(lnk); } catch { } });
            }
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + open + "\"") { UseShellExecute = false });
        }

        void LaunchGame(Game g)
        {
            try
            {
                Sys.Ifeo(g.Proc, g.Priority ?? "High");
                if (Sys.GpuPref(g.Icon) | Sys.GpuPref(g.Target)) Log(Tf("GPU de alto rendimiento asignada a {0}", g.Name));
                LaunchUnelevated(g.Target, g.Args);
                Log(Tf("Lanzando {0}", g.Name));
                Ui(() =>
                {
                    g.LastPlayed = NowSec(); g.Plays++;
                    Store.Save("games.json", games);
                    RebuildQuick(); RebuildGames();
                    E<TextBlock>("SessSub").Text = Tf("Abriendo {0}...", g.Name);
                    if (settings.Minimize) win.WindowState = WindowState.Minimized;
                });
                if (!string.IsNullOrWhiteSpace(g.Proc)) WatchProc(g.Proc, g.Priority ?? "High", g, true);
            }
            catch (Exception ex)
            {
                Log(Tf("No se pudo abrir {0}", g.Name) + ": " + ex.Message);
                Toast(Tf("No se pudo abrir {0}", g.Name) + ": " + ex.Message, 3);
            }
        }

        void WatchProc(string proc, string prioStr, Game g, bool waitStart)
        {
            var prio = prioStr == "Normal" ? ProcessPriorityClass.Normal : prioStr == "AboveNormal" ? ProcessPriorityClass.AboveNormal : ProcessPriorityClass.High;
            if (waitStart)
            {
                int i = 0;
                for (; i < 150 && !closing; i++)
                {
                    if (Process.GetProcessesByName(proc).Length > 0) break;
                    Thread.Sleep(2000);
                }
                if (i >= 150) { Log(Tf("No se detectó {0}.exe en 5 minutos", proc)); return; }
                Thread.Sleep(6000);
            }
            else Thread.Sleep(1500);
            Sys.Ifeo(proc, prioStr);
            foreach (var p in Process.GetProcessesByName(proc))
            {
                try
                {
                    string exe = p.MainModule.FileName;
                    if (Sys.GpuPref(exe)) Log(Tf("GPU dedicada asignada a {0} (se aplica desde la próxima vez que abras el juego)", Path.GetFileName(exe)));
                    if (g != null && g.Icon == null) { g.Icon = exe; Ui(() => { Store.Save("games.json", games); RebuildGames(); RebuildQuick(); }); }
                }
                catch { }
                try { if (p.PriorityClass != prio) p.PriorityClass = prio; Log(Tf("Prioridad {0} aplicada a {1}.exe", prio, proc)); }
                catch { Log(Tf("Prioridad de {0} aplicada por registro (el anti-cheat bloquea el cambio en vivo)", proc)); }
            }
            string nm = g != null ? g.Name : GameName(proc);
            Ui(() => { if (sessionActive) E<TextBlock>("SessSub").Text = Tf("Jugando {0}", nm); });
            int gone = 0;
            while (!closing && sessionActive && sessionProc == proc)
            {
                Thread.Sleep(3000);
                if (Process.GetProcessesByName(proc).Length > 0) { gone = 0; continue; }
                if (++gone >= 5) break;
            }
            if (closing || !sessionActive || sessionProc != proc) return;
            Log(Tf("{0} cerrado tras {1} min", nm, (int)(DateTime.Now - sessionStart).TotalMinutes));
            if (settings.RestoreOnExit) Ui(() => EndSession(false));
        }

        void EndSession(bool manual)
        {
            if (!sessionActive) return;
            if (manual && sessionProc != null && Process.GetProcessesByName(sessionProc).Length > 0) ignoredProc = sessionProc;
            sessionActive = false;
            var svcs = stoppedSvcs; var apps = closedApps; bool reopen = settings.ReopenApps;
            int mins = (int)(DateTime.Now - sessionStart).TotalMinutes;
            sessionGame = null; sessionName = null; sessionProc = null;
            SetSessionUi(false);
            Bg(() =>
            {
                SessionOps.StartServices(svcs);
                if (timerHeld) { uint cur; Native.NtSetTimerResolution(5000, false, out cur); timerHeld = false; }
                if (reopen)
                    foreach (var a in apps) { try { Process.Start(new ProcessStartInfo(a) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized }); } catch { } }
                stoppedSvcs = new List<string>(); closedApps = new List<string>();
                string msg = Tf("Modo Juego desactivado · sesión de {0} min", mins) + (svcs.Count > 0 ? " · " + Tr("servicios reanudados") : "");
                Log(msg);
                Toast(msg, 1);
                if (!manual && !win.Dispatcher.Invoke(() => win.IsVisible)) Balloon(Tr("Modo Juego desactivado"), msg);
            });
        }

        // ============================================================ crosshair
        CrosshairHost crossHost;
        CrosshairVisual crossPreview;
        CheckBox crossSwitch;

        CrosshairLook CL { get { return crossHost.S.Look; } }

        void BuildCrosshair()
        {
            crossHost = new CrosshairHost(Store.Load<CrosshairSettings>("crosshair.json"), !Program.SelfTest);
            crossHost.Toggled += () =>
            {
                SyncCrossUi();
                Toast(crossHost.S.Enabled ? Tr("Crosshair activado") : Tr("Crosshair desactivado"), crossHost.S.Enabled ? 0 : 1);
            };

            crossPreview = new CrosshairVisual { Look = CL };
            E<Border>("CrossPreviewBox").Child = crossPreview;

            crossSwitch = E<CheckBox>("CrossSwitch");
            crossSwitch.Click += (s, e) =>
            {
                crossHost.S.Enabled = crossSwitch.IsChecked == true;
                crossHost.Refresh(); crossHost.Save(); SyncCrossUi();
            };

            var acts = E<WrapPanel>("CrossActions");
            acts.Children.Add(CrossBtn(Tr("Copiar código"), () =>
            {
                try { Clipboard.SetText(CL.Export()); Toast(Tr("Código copiado. Compártelo con quien quieras."), 0); }
                catch (Exception ex) { Toast(ex.Message, 3); }
            }));
            acts.Children.Add(CrossBtn(Tr("Pegar código"), () =>
            {
                CrosshairLook imp = null;
                try { imp = CrosshairLook.Import(Clipboard.GetText()); } catch { }
                if (imp == null) { Toast(Tr("El portapapeles no contiene un código de crosshair válido."), 3); return; }
                CL.CopyFrom(imp);
                CrossRefreshAll();
                Toast(Tr("Crosshair importado"), 0);
            }));
            acts.Children.Add(CrossBtn(Tr("Restablecer"), () => { CL.CopyFrom(new CrosshairLook()); CrossRefreshAll(); }));

            var pre = E<WrapPanel>("CrossPresets");
            foreach (var p in CrosshairPresets.All)
            {
                var preset = p;
                pre.Children.Add(CrossBtn(Tr(preset.Name), () => { CL.CopyFrom(preset.Look); CrossRefreshAll(); }));
            }

            RebuildCrossStyles();
            BuildCrossRows();
            SyncCrossUi();
        }

        Button CrossBtn(string text, Action click)
        {
            var b = Btn(text, "Secondary", click);
            b.Margin = new Thickness(0, 0, 10, 10);
            return b;
        }

        // Cambio hecho desde la interfaz: aplica a la pantalla, a la vista previa y guarda.
        void CrossChanged()
        {
            crossHost.Refresh();
            crossHost.SaveSoon();
            crossPreview.InvalidateVisual();
            SyncCrossUi();
        }

        // Tras importar un código, aplicar un preset o restablecer: reconstruye todos los controles.
        void CrossRefreshAll()
        {
            RebuildCrossStyles();
            BuildCrossRows();
            CrossChanged();
        }

        void SyncCrossUi()
        {
            if (crossHost == null || crossSwitch == null) return;
            var s = crossHost.S;
            crossSwitch.IsChecked = s.Enabled;
            string st = !s.Enabled ? Tr("Crosshair apagado")
                : crossHost.Showing ? Tr("Crosshair visible sobre la pantalla")
                : Program.SelfTest ? Tr("Crosshair visible sobre la pantalla")
                : Tr("Activado: se mostrará cuando juegues (Modo Juego)");
            if (s.Hotkey != "None") st += " · " + Tf("Atajo: {0}", s.Hotkey);
            E<TextBlock>("CrossStatus").Text = st;
        }

        void RebuildCrossStyles()
        {
            var wp = E<WrapPanel>("CrossStyles");
            wp.Children.Clear();
            for (int i = 0; i < CrosshairVisual.StyleNames.Length; i++)
            {
                int idx = i;
                var cell = new Grid { Width = 64, Height = 64 };
                if (idx == 9) cell.Children.Add(Glyph("", 22, Br("Sub")));
                else
                {
                    var tl = CL.Clone();
                    tl.Style = idx; tl.Size = 10; tl.Gap = 3; tl.Thickness = 2; tl.Rotation = 0; tl.Opacity = 100;
                    tl.Outline = false; tl.Glow = false; tl.Dot = idx == 4; tl.DotSize = idx == 4 ? 6 : 3; tl.DotOwnColor = false;
                    cell.Children.Add(new CrosshairVisual { Look = tl });
                }
                var box = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(10), Background = Hex("#0F0F12"), Child = cell,
                    BorderThickness = new Thickness(2), BorderBrush = CL.Style == idx ? Br("Accent") : Br("Line") };
                var tile = new StackPanel { Margin = new Thickness(0, 0, 12, 12), Cursor = Cursors.Hand, Background = Brushes.Transparent, Width = 72 };
                tile.Children.Add(box);
                tile.Children.Add(new TextBlock { Text = Tr(CrosshairVisual.StyleNames[idx]), FontSize = 11.5, Foreground = CL.Style == idx ? Br("Text") : Br("Sub"),
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
                tile.MouseLeftButtonUp += (s, e) =>
                {
                    if (idx == 9 && !PickCrossImage()) return;
                    CL.Style = idx;
                    RebuildCrossStyles();
                    CrossChanged();
                };
                wp.Children.Add(tile);
            }
        }

        bool PickCrossImage()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Tr("Elige la imagen de tu crosshair"),
                Filter = Tr("Imágenes") + "|*.png;*.jpg;*.jpeg;*.bmp;*.gif"
            };
            if (dlg.ShowDialog(win) != true) return false;
            CL.Image = dlg.FileName;
            return true;
        }

        void BuildCrossRows()
        {
            var look = E<StackPanel>("CrossLook"); look.Children.Clear();
            var fx = E<StackPanel>("CrossFx"); fx.Children.Clear();
            var pos = E<StackPanel>("CrossPos"); pos.Children.Clear();
            var beh = E<StackPanel>("CrossBehave"); beh.Children.Clear();
            var s = crossHost.S;

            CrossColor(look, "Color", "Color principal de la mira.", () => CL.Color, v => CL.Color = v, true);
            CrossSlider(look, "Opacidad", "Qué tan visible es la mira.", 10, 100, () => CL.Opacity, v => CL.Opacity = v, "%", false);
            CrossSlider(look, "Tamaño", "Largo de cada brazo o radio de la forma.", 1, 100, () => CL.Size, v => CL.Size = v, " px", false);
            CrossSlider(look, "Grosor", "Grosor de las líneas.", 1, 12, () => CL.Thickness, v => CL.Thickness = v, " px", false);
            CrossSlider(look, "Separación central", "Hueco en el centro de la cruz, el aspa y el chevron.", 0, 50, () => CL.Gap, v => CL.Gap = v, " px", false);
            CrossSlider(look, "Rotación", "Gira toda la mira.", 0, 359, () => CL.Rotation, v => CL.Rotation = v, "°", false);
            CrossSlider(look, "Tamaño de la imagen", "Solo para la forma Imagen (PNG con transparencia).", 8, 256, () => CL.ImageSize, v => CL.ImageSize = v, " px", false);

            CrossToggle(fx, "Punto central", "Añade un punto en el centro.", () => CL.Dot, v => CL.Dot = v, true);
            CrossSlider(fx, "Tamaño del punto", null, 1, 24, () => CL.DotSize, v => CL.DotSize = v, " px", false);
            CrossToggle(fx, "Punto de otro color", "Usa un color distinto para el punto.", () => CL.DotOwnColor, v => CL.DotOwnColor = v, false);
            CrossColor(fx, "Color del punto", null, () => CL.DotColor, v => CL.DotColor = v, false);
            CrossToggle(fx, "Contorno", "Borde oscuro para que la mira se vea sobre cualquier fondo.", () => CL.Outline, v => CL.Outline = v, false);
            CrossSlider(fx, "Grosor del contorno", null, 1, 4, () => CL.OutlineWidth, v => CL.OutlineWidth = v, " px", false);
            CrossColor(fx, "Color del contorno", null, () => CL.OutlineColor, v => CL.OutlineColor = v, false);
            CrossToggle(fx, "Brillo", "Halo suave alrededor de la mira.", () => CL.Glow, v => CL.Glow = v, false);

            CrossSlider(pos, "Desplazamiento horizontal", "Mueve la mira a la izquierda (−) o a la derecha (+) del centro.", -400, 400, () => s.OffsetX, v => s.OffsetX = v, " px", true);
            CrossSlider(pos, "Desplazamiento vertical", "Mueve la mira hacia arriba (−) o hacia abajo (+) del centro.", -400, 400, () => s.OffsetY, v => s.OffsetY = v, " px", false);
            var center = Btn(Tr("Centrar"), "Secondary", () => { s.OffsetX = 0; s.OffsetY = 0; BuildCrossRows(); CrossChanged(); });
            pos.Children.Add(Row(Tr("Centrar la mira"), Tr("Vuelve al centro exacto del monitor."), null, center, false));
            var screens = WF.Screen.AllScreens;
            if (screens.Length > 1)
            {
                var opts = new List<string[]> { new[] { "-1", Tr("Principal") } };
                for (int i = 0; i < screens.Length; i++) opts.Add(new[] { i.ToString(), Tf("Pantalla {0}", i + 1) });
                CrossSeg(pos, "Monitor", "En qué pantalla se dibuja la mira.", "crossmon", opts, s.Monitor.ToString(),
                    c => { s.Monitor = int.Parse(c); CrossChanged(); }, false);
            }

            CrossToggle(beh, "Mostrar solo mientras juegas", "Se muestra cuando GameBoost detecta un juego (Modo Juego activo) y se oculta al salir.",
                () => s.OnlyInGame, v => s.OnlyInGame = v, true);
            var keys = new List<string[]>();
            foreach (var k in CrosshairHost.Hotkeys) keys.Add(new[] { k, k == "None" ? Tr("Ninguno") : k });
            CrossSeg(beh, "Atajo de teclado", "Activa o desactiva la mira desde cualquier juego. Elige uno que el juego no use.", "crosskey", keys, s.Hotkey,
                c =>
                {
                    s.Hotkey = c;
                    bool ok = crossHost.ApplyHotkey();
                    CrossChanged();
                    if (!ok) Toast(Tr("No se pudo registrar ese atajo: otra aplicación lo usa. Prueba con otro."), 3);
                }, false);
        }

        void CrossToggle(StackPanel list, string title, string desc, Func<bool> get, Action<bool> set, bool first)
        {
            var sw = new CheckBox { Style = St("Switch"), IsChecked = get() };
            sw.Click += (s, e) => { set(sw.IsChecked == true); CrossChanged(); };
            list.Children.Add(Row(Tr(title), Tr(desc), null, sw, first));
        }

        void CrossSlider(StackPanel list, string title, string desc, int min, int max, Func<int> get, Action<int> set, string suffix, bool first)
        {
            var sl = new Slider { Style = St("Sld"), Minimum = min, Maximum = max, Value = get(), Width = 200, SmallChange = 1, LargeChange = Math.Max(1, (max - min) / 10), IsSnapToTickEnabled = true, TickFrequency = 1 };
            var val = new TextBlock { Width = 58, TextAlignment = TextAlignment.Right, Foreground = Br("Sub"), VerticalAlignment = VerticalAlignment.Center, Text = get() + suffix };
            sl.ValueChanged += (s, e) =>
            {
                int v = (int)Math.Round(sl.Value);
                val.Text = v + suffix;
                set(v);
                CrossChanged();
            };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(sl); right.Children.Add(val);
            list.Children.Add(Row(Tr(title), Tr(desc), null, right, first));
        }

        void CrossColor(StackPanel list, string title, string desc, Func<string> get, Action<string> set, bool first)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            var hex = new TextBox { Width = 86, Text = get(), Margin = new Thickness(6, 0, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
            var swatches = new List<Shapes.Ellipse>();
            Action refresh = () =>
            {
                foreach (var el in swatches)
                {
                    bool on = string.Equals((string)el.Tag, get(), StringComparison.OrdinalIgnoreCase);
                    el.Stroke = on ? Br("Text") : Br("Line");
                    el.StrokeThickness = on ? 2 : 1;
                }
            };
            Action<string> apply = c => { set(c); hex.Text = c; refresh(); RebuildCrossStyles(); CrossChanged(); };
            foreach (var c in CrosshairVisual.Palette)
            {
                string cc = c;
                var el = new Shapes.Ellipse { Width = 20, Height = 20, Fill = Hex(c), Tag = c, Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
                el.MouseLeftButtonUp += (s, e) => apply(cc);
                swatches.Add(el); right.Children.Add(el);
            }
            right.Children.Add(hex);
            Action commit = () =>
            {
                string t = hex.Text.Trim();
                if (!t.StartsWith("#")) t = "#" + t;
                Color col;
                if (CrosshairLook.TryColor(t, out col)) apply(t.ToUpperInvariant()); else hex.Text = get();
            };
            hex.LostFocus += (s, e) => commit();
            hex.KeyDown += (s, e) => { if (e.Key == Key.Enter) commit(); };
            refresh();
            list.Children.Add(Row(Tr(title), Tr(desc), null, right, first));
        }

        void CrossSeg(StackPanel list, string title, string desc, string group, List<string[]> opts, string current, Action<string> set, bool first)
        {
            var seg = new WrapPanel { MaxWidth = 440 };
            foreach (var o in opts)
            {
                string code = o[0];
                var rb = new RadioButton { Style = St("Seg"), Content = o[1], GroupName = group, IsChecked = code == current };
                rb.Checked += (s, e) => set(code);
                seg.Children.Add(rb);
            }
            var b = new Border { Background = Hex("#0F0F12"), CornerRadius = new CornerRadius(9), Padding = new Thickness(3), BorderBrush = Br("Line"), BorderThickness = new Thickness(1), Child = seg };
            list.Children.Add(Row(Tr(title), Tr(desc), null, b, first));
        }

        // ============================================================ animaciones
        // Aparición con retraso: el elemento entra desde abajo (o desde la izquierda) mientras se hace visible.
        static void AnimateIn(UIElement c, int delayMs, double distance, bool fromLeft)
        {
            var anim = new DoubleAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + 260)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            c.BeginAnimation(UIElement.OpacityProperty, anim);
            var t = c.RenderTransform as TranslateTransform;
            if (t == null && (c.RenderTransform == null || c.RenderTransform == Transform.Identity)) { t = new TranslateTransform(); c.RenderTransform = t; }
            if (t == null) return;
            var move = new DoubleAnimationUsingKeyFrames();
            move.KeyFrames.Add(new DiscreteDoubleKeyFrame(distance, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            move.KeyFrames.Add(new DiscreteDoubleKeyFrame(distance, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
            move.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + 320)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            t.BeginAnimation(fromLeft ? TranslateTransform.XProperty : TranslateTransform.YProperty, move);
        }

        // Al abrir: la ventana crece un poco mientras aparece, el menú entra en cascada y el logo "respira".
        void AnimateStartup()
        {
            var root = win.Content as FrameworkElement;
            if (root != null)
            {
                root.RenderTransformOrigin = new Point(0.5, 0.5);
                var sc = new ScaleTransform(0.97, 0.97);
                root.RenderTransform = sc;
                root.Opacity = 0;
                RoutedEventHandler onShow = null;
                onShow = (s, e) =>
                {
                    win.Loaded -= onShow;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
                    int i = 0;
                    foreach (UIElement c in E<StackPanel>("NavList").Children) AnimateIn(c, 120 + i++ * 28, -18, true);
                };
                if (win.IsLoaded) onShow(null, null); else win.Loaded += onShow;
            }
            var logo = E<Border>("Logo");
            var glow = logo != null ? logo.Effect as System.Windows.Media.Effects.DropShadowEffect : null;
            if (glow != null)
                glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
                    new DoubleAnimation(10, 26, TimeSpan.FromSeconds(2.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        }

        void SyncTweakSwitches(Tweak t)
        {
            CheckBox sw;
            if (tweakSwitches.TryGetValue(t.Id, out sw)) sw.IsChecked = t.State;
            if (netSwitches.TryGetValue(t.Id, out sw)) sw.IsChecked = t.State;
        }

        // ============================================================ red y ping
        readonly Dictionary<string, CheckBox> netSwitches = new Dictionary<string, CheckBox>();
        readonly List<long> netSamples = new List<long>(); // ms; -1 = paquete perdido
        string netTarget = "1.1.1.1";
        volatile bool netLive;
        volatile int netGen;
        bool netAutoMeasured, netRegionsBusy, netDnsBusy;
        TextBlock netPing, netAvg, netJitter, netLoss, netScale;
        Canvas netCanvas;
        Shapes.Polyline netLine;
        Shapes.Polygon netArea;

        Brush QualityBrush(double ms) { return ms < 60 ? Br("Ok") : ms < 120 ? Br("Warn") : Br("Bad"); }

        void BuildNet()
        {
            Tweaks.GameProcesses = () =>
            {
                var l = KnownGames.Keys.ToList();
                l.AddRange(games.Games.ToList().Where(g => !string.IsNullOrEmpty(g.Proc)).Select(g => g.Proc));
                return l;
            };

            // Fichas de estadísticas
            var stats = E<UniformGrid>("NetStats");
            Func<string, bool, TextBlock> tile = (label, last) =>
            {
                var v = new TextBlock { Text = "—", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = label, Foreground = Br("Sub"), FontSize = 12 });
                sp.Children.Add(v);
                stats.Children.Add(new Border { Background = Hex("#0F0F12"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 12),
                                                Margin = new Thickness(0, 0, last ? 0 : 10, 0), BorderBrush = Br("Line"), BorderThickness = new Thickness(1), Child = sp });
                return v;
            };
            netPing = tile(Tr("Ping actual"), false);
            netAvg = tile(Tr("Media (1 min)"), false);
            netJitter = tile(Tr("Jitter"), false);
            netLoss = tile(Tr("Pérdida"), true);

            // Destino del ping
            var custom = new TextBox { Width = 180, Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 0, 0), ToolTip = Tr("IP o dominio del servidor de tu juego") };
            Action commit = () =>
            {
                string h = custom.Text.Trim();
                if (h.Length == 0) return;
                SetNetTarget(h);
            };
            custom.LostFocus += (s, e) => commit();
            custom.KeyDown += (s, e) => { if (e.Key == Key.Enter) commit(); };
            var targets = new[] { new[] { "1.1.1.1", "Cloudflare" }, new[] { "8.8.8.8", "Google" }, new[] { "custom", Tr("Mi servidor") } };
            var tg = E<WrapPanel>("NetTargets");
            tg.Children.Add(SegBox("nettarget", targets, "1.1.1.1", c =>
            {
                custom.Visibility = c == "custom" ? Visibility.Visible : Visibility.Collapsed;
                if (c == "custom") { custom.Focus(); commit(); } else SetNetTarget(c);
            }));
            tg.Children.Add(custom);
            UpdateNetTargetText();

            // Gráfica
            netCanvas = new Canvas();
            var area = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            area.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 0xE5, 0x24, 0x2F), 0));
            area.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE5, 0x24, 0x2F), 1));
            netArea = new Shapes.Polygon { Fill = area };
            netLine = new Shapes.Polyline { Stroke = Br("Accent"), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            netScale = new TextBlock { Foreground = Br("Mute"), FontSize = 11 };
            Canvas.SetLeft(netScale, 10); Canvas.SetTop(netScale, 6);
            netCanvas.Children.Add(netArea); netCanvas.Children.Add(netLine); netCanvas.Children.Add(netScale);
            netCanvas.SizeChanged += (s, e) => DrawNetChart();
            E<Border>("NetChartBox").Child = netCanvas;

            E<Button>("BtnNetRegions").Click += (s, e) => MeasureRegions();
            E<Button>("BtnNetDns").Click += (s, e) => MeasureDns();
            E<Button>("BtnNetOptimize").Click += (s, e) => OptimizeNetwork();
            RenderRegions(new Dictionary<NetRegion, double>(), false);
            RenderDns(new List<NetDns>(), new Dictionary<NetDns, double>(), null, false);
            BuildNetTweaks();
        }

        // Avisos de conexión física: cable que negocia por debajo de 1 Gbps, o Wi-Fi y cable conectados a la vez.
        void CheckLinkWarnings()
        {
            var msgs = new List<string>();
            try
            {
                string[] virt = { "virtual", "vpn", "tap", "hyper-v", "vmware", "virtualbox", "wintun", "wireguard", "loopback" };
                var up = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
                    .Where(n => !virt.Any(v => n.Description.ToLowerInvariant().Contains(v)))
                    .ToList();
                var eth = up.Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet || n.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet).ToList();
                bool wifi = up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
                foreach (var e in eth)
                    if (e.Speed > 0 && e.Speed < 1000000000L)
                        msgs.Add(Tf("Tu cable de red conecta a {0} Mbps, no a 1000. Casi siempre es un cable viejo o dañado (usa uno Cat 5e o Cat 6) o un puerto lento del router: pierdes velocidad y estabilidad.", e.Speed / 1000000));
                if (eth.Count > 0 && wifi)
                    msgs.Add(Tr("El Wi-Fi y el cable están conectados a la vez. Desconecta el Wi-Fi para que Windows no cambie de conexión en plena partida."));
            }
            catch { }
            E<TextBlock>("NetWarnText").Text = string.Join("\n\n", msgs);
            E<Border>("NetWarn").Visibility = msgs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void SetNetTarget(string host)
        {
            if (host == netTarget) return;
            netTarget = host;
            netSamples.Clear();
            netGen++;
            UpdateNetTargetText();
            DrawNetChart();
            foreach (var tb in new[] { netPing, netAvg, netJitter, netLoss }) { tb.Text = "—"; tb.Foreground = Br("Text"); }
            if (netLive) { netLive = false; StartNetLive(); }
        }

        void UpdateNetTargetText() { E<TextBlock>("NetTargetText").Text = Tf("Midiendo contra {0} cada segundo", netTarget); }

        void StartNetLive()
        {
            if (netLive || Program.SelfTest) return;
            netLive = true;
            int gen = ++netGen;
            new Thread(() =>
            {
                while (netLive && gen == netGen && !closing)
                {
                    string target = netTarget;
                    var sw = Stopwatch.StartNew();
                    long ms = NetTools.Ping(target, 1000);
                    Ui(() => { if (gen == netGen && target == netTarget) AddNetSample(ms); });
                    int rest = 1000 - (int)sw.ElapsedMilliseconds;
                    if (rest > 0) Thread.Sleep(rest);
                }
            }) { IsBackground = true }.Start();
        }

        void StopNetLive() { netLive = false; netGen++; }

        void AddNetSample(long ms)
        {
            netSamples.Add(ms);
            if (netSamples.Count > 60) netSamples.RemoveAt(0);
            var ok = netSamples.Where(x => x >= 0).ToList();
            netPing.Text = ms < 0 ? Tr("Perdido") : ms + " ms";
            netPing.Foreground = ms < 0 ? Br("Bad") : QualityBrush(ms);
            if (ok.Count > 0)
            {
                double avg = ok.Average();
                netAvg.Text = Math.Round(avg) + " ms"; netAvg.Foreground = QualityBrush(avg);
                double jit = 0;
                for (int i = 1; i < ok.Count; i++) jit += Math.Abs(ok[i] - ok[i - 1]);
                jit = ok.Count > 1 ? jit / (ok.Count - 1) : 0;
                netJitter.Text = Math.Round(jit, 1) + " ms"; netJitter.Foreground = jit < 5 ? Br("Ok") : jit < 15 ? Br("Warn") : Br("Bad");
            }
            double loss = 100.0 * (netSamples.Count - ok.Count) / netSamples.Count;
            netLoss.Text = Math.Round(loss, 1) + " %"; netLoss.Foreground = loss == 0 ? Br("Ok") : loss < 3 ? Br("Warn") : Br("Bad");
            DrawNetChart();
        }

        void DrawNetChart()
        {
            if (netCanvas == null) return;
            double w = netCanvas.ActualWidth, h = netCanvas.ActualHeight;
            if (w <= 0 || h <= 0) return;
            var ok = netSamples.Where(x => x >= 0).ToList();
            double max = Math.Max(60, (ok.Count > 0 ? ok.Max() : 0) * 1.25);
            netScale.Text = Tf("escala: {0} ms", Math.Round(max));
            var pts = new PointCollection();
            for (int i = 0; i < netSamples.Count; i++)
            {
                double v = netSamples[i] < 0 ? max : netSamples[i];
                double x = netSamples.Count == 1 ? w : w * (i + 60 - netSamples.Count) / 59.0;
                pts.Add(new Point(x, h - 6 - (v / max) * (h - 26)));
            }
            netLine.Points = pts;
            var poly = new PointCollection(pts);
            if (pts.Count > 0) { poly.Add(new Point(pts[pts.Count - 1].X, h)); poly.Add(new Point(pts[0].X, h)); }
            netArea.Points = poly;
        }

        void MeasureRegions()
        {
            if (netRegionsBusy || Program.SelfTest) return;
            netRegionsBusy = true;
            var btn = E<Button>("BtnNetRegions");
            btn.IsEnabled = false;
            var res = new Dictionary<NetRegion, double>();
            RenderRegions(res, true);
            int left = NetTools.Regions.Length;
            foreach (var r in NetTools.Regions)
            {
                var reg = r;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    double ms = NetTools.TcpLatency(reg.Host);
                    Ui(() =>
                    {
                        res[reg] = ms; left--;
                        RenderRegions(res, left > 0);
                        if (left == 0) { netRegionsBusy = false; btn.IsEnabled = true; }
                    });
                });
            }
        }

        // Fila con barra animada (más larga = más lejos) y la latencia.
        FrameworkElement LatencyRight(bool has, double v, double max, bool busy, FrameworkElement extra)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            var track = new Border { Width = 150, Height = 6, CornerRadius = new CornerRadius(3), Background = Hex("#1C1C20"), VerticalAlignment = VerticalAlignment.Center };
            var fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = has && v >= 0 ? QualityBrush(v) : Br("Line") };
            track.Child = fill;
            if (has && v >= 0)
                fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(0, Math.Max(6, 150 * v / Math.Max(1, max)), TimeSpan.FromMilliseconds(520)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            right.Children.Add(track);
            string txt = !has ? (busy ? Tr("Midiendo...") : "—") : v < 0 ? Tr("Sin respuesta") : Math.Round(v) + " ms";
            right.Children.Add(new TextBlock { Text = txt, Width = 100, TextAlignment = TextAlignment.Right, Foreground = has && v >= 0 ? Br("Text") : Br("Sub"), VerticalAlignment = VerticalAlignment.Center });
            if (extra != null) { extra.Margin = new Thickness(14, 0, 0, 0); right.Children.Add(extra); }
            return right;
        }

        void RenderRegions(Dictionary<NetRegion, double> res, bool busy)
        {
            var list = E<StackPanel>("NetRegions");
            list.Children.Clear();
            var valid = res.Values.Where(v => v >= 0).ToList();
            double max = valid.Count > 0 ? valid.Max() : 100, best = valid.Count > 0 ? valid.Min() : -1;
            var ordered = NetTools.Regions.OrderBy(r => { double v; return res.TryGetValue(r, out v) && v >= 0 ? v : double.MaxValue; }).ToList();
            bool first = true;
            foreach (var r in ordered)
            {
                double v; bool has = res.TryGetValue(r, out v);
                var badges = has && v >= 0 && v == best && !busy ? new List<UIElement> { Badge(Tr("Más cercana"), "#FFC2C6", "#2A0E12") } : null;
                list.Children.Add(Row(Tr(r.Name), r.Host, badges, LatencyRight(has, v, max, busy, null), first));
                first = false;
            }
        }

        void MeasureDns()
        {
            if (netDnsBusy || Program.SelfTest) return;
            netDnsBusy = true;
            var btn = E<Button>("BtnNetDns");
            btn.IsEnabled = false;
            Bg(() =>
            {
                string cur = NetTools.CurrentDns();
                var entries = NetTools.DnsServers.ToList();
                NetDns current = null;
                if (cur != null)
                {
                    current = entries.FirstOrDefault(d => d.Primary == cur || d.Secondary == cur);
                    if (current == null) { current = new NetDns { Name = Tr("Tu DNS actual"), Primary = cur }; entries.Insert(0, current); }
                }
                var res = new Dictionary<NetDns, double>();
                Ui(() => RenderDns(entries, res, current, true));
                int left = entries.Count;
                foreach (var d in entries)
                {
                    var dns = d;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        double ms = NetTools.DnsLatency(dns.Primary);
                        Ui(() =>
                        {
                            res[dns] = ms; left--;
                            RenderDns(entries, res, current, left > 0);
                            if (left == 0) { netDnsBusy = false; btn.IsEnabled = true; }
                        });
                    });
                }
            });
        }

        void RenderDns(List<NetDns> entries, Dictionary<NetDns, double> res, NetDns current, bool busy)
        {
            var list = E<StackPanel>("NetDnsList");
            list.Children.Clear();
            if (entries.Count == 0)
            {
                list.Children.Add(Row(Tr("Compara los DNS públicos"), Tr("Pulsa Comparar DNS: mide cuánto tarda cada uno en responder desde tu conexión."), null, null, true));
                return;
            }
            var valid = res.Values.Where(v => v >= 0).ToList();
            double max = valid.Count > 0 ? valid.Max() : 100, best = valid.Count > 0 ? valid.Min() : -1;
            var ordered = entries.OrderBy(d => { double v; return res.TryGetValue(d, out v) && v >= 0 ? v : double.MaxValue; }).ToList();
            bool first = true;
            foreach (var d in ordered)
            {
                var dns = d;
                double v; bool has = res.TryGetValue(d, out v);
                var badges = new List<UIElement>();
                if (has && v >= 0 && v == best && !busy) badges.Add(Badge(Tr("Más rápido"), "#FFC2C6", "#2A0E12"));
                if (d == current) badges.Add(Badge(Tr("En uso"), "#4ADE80", "#11261A"));
                FrameworkElement use = null;
                if (d != current && d.Secondary != null)
                    use = Btn(Tr("Usar"), "Secondary", () => ApplyDns(dns));
                list.Children.Add(Row(dns.Name, dns.Primary + (dns.Secondary != null ? " · " + dns.Secondary : ""), badges, LatencyRight(has, v, max, busy, use), first));
                first = false;
            }
            var reset = Btn(Tr("DNS automático"), "Secondary", () => ApplyDns(null));
            list.Children.Add(Row(Tr("Volver al DNS de tu proveedor"), Tr("Deshace el cambio y usa el DNS que da tu router."), null, reset, false));
        }

        void ApplyDns(NetDns d)
        {
            Toast(d == null ? Tr("Restaurando el DNS automático...") : Tf("Cambiando el DNS a {0}...", d.Name), 2, true);
            Bg(() =>
            {
                Tweaks.SetDns(d == null ? null : d.Primary, d == null ? null : d.Secondary);
                Ui(() =>
                {
                    Toast(d == null ? Tr("DNS automático restaurado") : Tf("DNS cambiado a {0}", d.Name), 0);
                    Log(d == null ? Tr("DNS automático restaurado") : Tf("DNS cambiado a {0}", d.Name));
                    RefreshTweakStates();
                    if (!netDnsBusy) MeasureDns();
                });
            });
        }

        void BuildNetTweaks()
        {
            var sp = E<StackPanel>("NetTweaks");
            sp.Children.Clear(); netSwitches.Clear();
            bool first = true;
            foreach (var t in Tweaks.All.Where(x => x.Cat == "Red"))
            {
                var tw = t;
                var badges = new List<UIElement>();
                if (tw.Impact >= 2) badges.Add(Badge(Tr("Impacto medio"), "#D4D4D8", "#232327"));
                if (tw.Reboot) badges.Add(Badge(Tr("Requiere reinicio"), "#A1A1AA", "#1C1C20"));
                var sw = new CheckBox { Style = St("Switch"), IsChecked = tw.State, IsEnabled = statesLoaded };
                sw.Click += (s, e) => ToggleTweak(tw, sw);
                netSwitches[tw.Id] = sw;
                sp.Children.Add(Row(tw.Title, tw.Desc, badges, sw, first));
                first = false;
            }
        }

        // Activa los ajustes de red que bajan la latencia (no cambia el DNS: eso se elige arriba, midiendo).
        void OptimizeNetwork()
        {
            // "nicpower" va al final: reinicia el adaptador y corta la red unos segundos.
            var ids = new[] { "nagle", "netthrottle", "p2p", "qos", "nicpower" };
            var todo = Tweaks.All.Where(t => ids.Contains(t.Id) && !t.State).ToList();
            if (todo.Count == 0) { Toast(Tr("Tu red ya está optimizada"), 0); return; }
            var btn = E<Button>("BtnNetOptimize");
            btn.IsEnabled = false;
            Toast(Tr("Optimizando la red..."), 2, true);
            Bg(() =>
            {
                int ok = 0; bool reboot = false;
                foreach (var t in todo)
                {
                    try { t.Apply(); if (t.SafeCheck()) { ok++; if (t.Reboot) reboot = true; } }
                    catch (Exception ex) { Log("Error: " + t.Title + ": " + ex.Message); }
                }
                Ui(() =>
                {
                    btn.IsEnabled = true;
                    if (reboot) rebootPending = true;
                    string msg = Tf("{0} ajustes de red aplicados", ok) + (reboot ? " · " + Tr("requiere reinicio") : "");
                    Toast(msg, ok == todo.Count ? 0 : 3);
                    Log(msg);
                    RefreshTweakStates();
                });
            });
        }

        Border SegBox(string group, IEnumerable<string[]> opts, string current, Action<string> set)
        {
            var seg = new WrapPanel();
            foreach (var o in opts)
            {
                string code = o[0];
                var rb = new RadioButton { Style = St("Seg"), Content = o[1], GroupName = group, IsChecked = code == current };
                rb.Checked += (s, e) => set(code);
                seg.Children.Add(rb);
            }
            return new Border { Background = Hex("#0F0F12"), CornerRadius = new CornerRadius(9), Padding = new Thickness(3), BorderBrush = Br("Line"),
                                BorderThickness = new Thickness(1), Child = seg, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        }

        // ============================================================ entrenador de puntería
        AimTrainer aimTrainer;
        AimHistory aimHist;
        string aimMode = "flick";
        int aimSize = 1;

        void BuildAim()
        {
            aimHist = Store.Load<AimHistory>("aim.json");
            if (aimHist.Items == null) aimHist.Items = new List<AimResult>();
            aimTrainer = new AimTrainer(CL);
            aimTrainer.Finished += OnAimResult;
            E<Border>("AimHost").Child = aimTrainer;

            var bar = E<WrapPanel>("AimModes");
            var modes = AimTrainer.Modes.Select(m => new[] { m, Tr(AimTrainer.ModeName(m)) });
            bar.Children.Add(SegBox("aimmode", modes, aimMode, c =>
            {
                aimMode = c; aimTrainer.SetMode(c);
                E<TextBlock>("AimModeDesc").Text = Tr(AimTrainer.ModeDesc(c));
            }));
            var sizes = new[] { new[] { "0", Tr("Pequeño") }, new[] { "1", Tr("Mediano") }, new[] { "2", Tr("Grande") } };
            var sb = SegBox("aimsize", sizes, aimSize.ToString(), c => { aimSize = int.Parse(c); aimTrainer.SetSize(aimSize); });
            sb.Margin = new Thickness(12, 0, 0, 0);
            bar.Children.Add(sb);
            AimTrainer.SoundOn = !aimHist.Mute;
            var sounds = new[] { new[] { "on", Tr("Con sonido") }, new[] { "off", Tr("Sin sonido") } };
            var snd = SegBox("aimsound", sounds, aimHist.Mute ? "off" : "on", c =>
            {
                aimHist.Mute = c == "off";
                AimTrainer.SoundOn = !aimHist.Mute;
                if (!Program.SelfTest) Store.Save("aim.json", aimHist);
            });
            snd.Margin = new Thickness(12, 0, 0, 0);
            bar.Children.Add(snd);
            E<TextBlock>("AimModeDesc").Text = Tr(AimTrainer.ModeDesc(aimMode));
            E<Button>("BtnAimFull").Click += (s, e) => OpenAimFullscreen();
            BuildAimStats();
        }

        void OnAimResult(AimResult r)
        {
            aimHist.Items.Add(r);
            if (aimHist.Items.Count > 300) aimHist.Items.RemoveRange(0, aimHist.Items.Count - 300);
            if (!Program.SelfTest) Store.Save("aim.json", aimHist);
            BuildAimStats();
        }

        void BuildAimStats()
        {
            var list = E<StackPanel>("AimStats");
            list.Children.Clear();
            bool first = true;
            foreach (var m in AimTrainer.Modes)
            {
                string mode = m;
                var plays = aimHist.Items.Where(x => x.Mode == mode).ToList();
                string unit = AimTrainer.LowerIsBetter(mode) ? " ms" : "";
                string right = "—", desc = Tr("Sin partidas todavía");
                if (plays.Count > 0)
                {
                    int best = AimTrainer.LowerIsBetter(mode) ? plays.Min(x => x.Score) : plays.Max(x => x.Score);
                    right = Tf("Mejor {0} · Última {1}", best + unit, plays[plays.Count - 1].Score + unit);
                    desc = Tf("{0} partidas", plays.Count);
                }
                list.Children.Add(Row(Tr(AimTrainer.ModeName(mode)), desc, null, Txt(right, 13, Br("Text")), first));
                first = false;
            }
        }

        void OpenAimFullscreen()
        {
            aimTrainer.Stop();
            var t = new AimTrainer(CL) { EscHint = true };
            t.SetSize(aimSize);
            t.SetMode(aimMode);
            t.Finished += OnAimResult;
            var w = new Window
            {
                Title = "GameBoost", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowState = WindowState.Maximized,
                Topmost = true, ShowInTaskbar = false, Background = Hex("#0B0B0D"), Content = t, Owner = win.IsVisible ? win : null
            };
            w.KeyDown += (s, e) => { if (e.Key == Key.Escape) w.Close(); };
            w.Show();
            w.Activate();
        }

        // ============================================================ macros
        MacroHost macroHost;

        void BuildMacros()
        {
            var data = Store.Load<MacroList>("macros.json");
            macroHost = new MacroHost(data, !Program.SelfTest, MacroBlock);
            macroHost.Notify += (m, k) => Ui(() => Toast(m, k));

            E<Button>("BtnNewMacro").Click += (s, e) =>
            {
                var m = new Macro { Name = Tr("Nueva macro") };
                m.Steps.Add(new MacroStep { Kind = "text" });
                macroHost.Data.Items.Add(m);
                macroOpen.Add(m.Id);
                MacroSaved(false);
                RebuildMacros();
            };
            var ex = E<WrapPanel>("MacroExamples");
            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                var b = Btn("+ " + MacroExample(idx).Name, "Secondary", () => AddMacroExample(idx));
                b.Margin = new Thickness(0, 0, 10, 10);
                ex.Children.Add(b);
            }
            RebuildMacros();
            var failed = macroHost.Register();
            if (failed.Count > 0) Log(Tf("No se pudo registrar el atajo de: {0}. Otra app lo usa o está repetido.", string.Join(", ", failed)));
        }

        // Si hay un juego delante o el Modo Juego está activo, la macro no se ejecuta.
        string MacroBlock()
        {
            if (sessionActive) return Tr("Modo Juego activo");
            string p = MacroHost.ForegroundProcess();
            if (p != null && (KnownGames.ContainsKey(p) || games.Games.Any(g => string.Equals(g.Proc, p, StringComparison.OrdinalIgnoreCase))))
                return GameName(p);
            return null;
        }

        Macro MacroExample(int i)
        {
            var m = new Macro();
            switch (i)
            {
                case 0:
                    m.Name = Tr("Insertar fecha y hora"); m.Hotkey = "Ctrl+Alt+D";
                    m.Steps.Add(new MacroStep { Kind = "text", Value = "{fecha} {hora}" });
                    break;
                case 1:
                    m.Name = Tr("Firma de correo"); m.Hotkey = "Ctrl+Alt+F";
                    m.Steps.Add(new MacroStep { Kind = "text", Value = Tr("Un saludo,") + "\n" + Tr("[Tu nombre]") });
                    break;
                case 2:
                    m.Name = Tr("Pegar sin formato"); m.Hotkey = "Ctrl+Alt+V";
                    m.Steps.Add(new MacroStep { Kind = "text", Value = "{portapapeles}" });
                    break;
                case 3:
                    m.Name = Tr("Negrita y subrayado"); m.Hotkey = "Ctrl+Alt+B";
                    m.Steps.Add(new MacroStep { Kind = "keys", Value = "Ctrl+B" });
                    m.Steps.Add(new MacroStep { Kind = "keys", Value = "Ctrl+U" });
                    break;
                default:
                    m.Name = Tr("Abrir Word"); m.Hotkey = "Ctrl+Alt+W";
                    m.Steps.Add(new MacroStep { Kind = "open", Value = "winword" });
                    break;
            }
            return m;
        }

        void AddMacroExample(int i)
        {
            var m = MacroExample(i);
            macroHost.Data.Items.Add(m);
            macroOpen.Add(m.Id);
            MacroSaved(true);
            RebuildMacros();
            Toast(Tf("Macro añadida: {0} ({1})", m.Name, m.Hotkey), 0);
        }

        void MacroSaved(bool reRegister)
        {
            if (!Program.SelfTest) macroHost.Save();
            if (!reRegister) return;
            var failed = macroHost.Register();
            if (failed.Count > 0) Toast(Tf("No se pudo registrar el atajo de: {0}. Otra app lo usa o está repetido.", string.Join(", ", failed)), 3);
        }

        void RebuildMacros()
        {
            var list = E<StackPanel>("MacroList");
            list.Children.Clear();
            if (macroHost.Data.Items.Count == 0)
            {
                var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 18) };
                empty.Children.Add(new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(14), Background = Br("AccentSoft"), Child = Glyph("", 22, Br("Accent")) });
                var t = Cap(Tr("Aún no tienes macros. Crea una o añade un ejemplo de arriba."));
                t.Margin = new Thickness(0, 12, 0, 0); t.TextAlignment = TextAlignment.Center;
                empty.Children.Add(t);
                list.Children.Add(new Border { Style = St("CardB"), Child = empty });
                return;
            }
            foreach (var m in macroHost.Data.Items) list.Children.Add(MacroCard(m));
        }

        // Campo que graba una tecla o combinación al pulsarla (y, si es un atajo, también la rueda o los botones laterales del ratón).
        // Con el campo vacío, Retroceso o Supr se graban como tecla; con algo grabado, lo borran.
        TextBox KeyRecorder(string value, bool hotkey, Action<string> set)
        {
            var tb = new TextBox { Text = value, IsReadOnly = true, Cursor = Cursors.Hand, Width = 170, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
                                   ToolTip = hotkey ? Tr("Haz clic aquí y pulsa una tecla, una combinación o un botón del ratón (rueda o laterales)")
                                                    : Tr("Haz clic aquí y pulsa la combinación de teclas") };
            Action<string> accept = t =>
            {
                if (hotkey && !HotkeyText.IsSafeHotkey(t))
                    Toast(Tr("Ojo: sin Ctrl, Alt o Win, esa tecla dejará de funcionar en otras apps mientras la macro esté activa."), 1);
                tb.Text = t;
                set(t);
            };
            tb.PreviewKeyDown += (s, e) =>
            {
                e.Handled = true;
                Key k = e.Key == Key.System ? e.SystemKey : e.Key;
                if ((k == Key.Back || k == Key.Delete) && Keyboard.Modifiers == ModifierKeys.None && tb.Text.Length > 0) { tb.Text = ""; set(""); return; }
                string t = HotkeyText.FromKeys(Keyboard.Modifiers, k);
                if (t != null) accept(t);
            };
            if (hotkey)
                tb.PreviewMouseDown += (s, e) =>
                {
                    string t = HotkeyText.FromMouse(Keyboard.Modifiers, e.ChangedButton);
                    if (t == null) return; // clic izquierdo/derecho: se usan para enfocar el campo
                    e.Handled = true;
                    tb.Focus();
                    accept(t);
                };
            return tb;
        }

        // Caja numérica en milisegundos (se valida al salir del campo).
        TextBox MsBox(int value, int max, Action<int> set)
        {
            var tb = new TextBox { Text = value.ToString(), Width = 64, HorizontalContentAlignment = HorizontalAlignment.Right };
            tb.LostFocus += (s, e) =>
            {
                int v;
                if (!int.TryParse(tb.Text.Trim(), out v)) v = value;
                v = Math.Max(0, Math.Min(max, v));
                tb.Text = v.ToString(); value = v; set(v);
            };
            return tb;
        }

        StackPanel MsField(string label, string tip, int value, int max, Action<int> set)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0), ToolTip = tip };
            p.Children.Add(new TextBlock { Text = label, Foreground = Br("Sub"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            p.Children.Add(MsBox(value, max, set));
            p.Children.Add(new TextBlock { Text = "ms", Foreground = Br("Mute"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
            return p;
        }

        Button IconBtn(string glyph, string tip, Action click)
        {
            var b = new Button { Style = St("Ghost"), Content = Glyph(glyph, 12, Br("Sub")), Padding = new Thickness(8, 6, 8, 6), ToolTip = tip };
            b.Click += (s, e) => click();
            return b;
        }

        readonly HashSet<string> macroOpen = new HashSet<string>();

        static string KindGlyph(string kind)
        {
            return kind == "keys" ? "" : kind == "mouse" ? "" : kind == "wait" ? "" : kind == "open" ? "" : "";
        }

        string MacroSummary(Macro m)
        {
            if (m.Steps.Count == 0) return Tr("Sin pasos todavía");
            var names = MacroKinds().ToDictionary(k => k[0], k => k[1]);
            var kinds = m.Steps.Select(s => names.ContainsKey(s.Kind) ? names[s.Kind] : s.Kind).Distinct();
            return Tf("{0} pasos", m.Steps.Count) + " · " + string.Join(", ", kinds);
        }

        Button IconTextBtn(string glyph, string text, string style, Action click)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Glyph(glyph, 12, null));
            row.Children.Add(new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Style = St(style), Content = row, Padding = new Thickness(12, 7, 12, 7), FontSize = 12.5 };
            b.Click += (s, e) => click();
            return b;
        }

        // Tarjeta plegable: cabecera con resumen (clic para abrir) y, debajo, el editor completo.
        FrameworkElement MacroCard(Macro m)
        {
            bool open = macroOpen.Contains(m.Id);
            var sp = new StackPanel();
            var card = new Border { Style = St("CardB"), Margin = new Thickness(0, 0, 0, 12), Padding = new Thickness(0), Child = sp };

            // ---- cabecera
            var head = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(16, 12, 12, 12) };
            foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var iconBg = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Background = m.Enabled ? Br("AccentSoft") : Hex("#1C1C20"),
                                      Child = Glyph("", 16, m.Enabled ? Br("Accent") : Br("Sub")) };
            head.Children.Add(iconBg);
            var texts = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var title = Txt(string.IsNullOrEmpty(m.Name) ? Tr("Macro sin nombre") : m.Name, 14.5, Br("Text"), FontWeights.SemiBold);
            var summary = Cap(MacroSummary(m)); summary.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(title); texts.Children.Add(summary);
            Grid.SetColumn(texts, 1); head.Children.Add(texts);
            var chipText = new TextBlock { Text = string.IsNullOrEmpty(m.Hotkey) ? Tr("Sin atajo") : m.Hotkey, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
                                           Foreground = string.IsNullOrEmpty(m.Hotkey) ? Br("Mute") : Br("Text") };
            var chip = new Border { Background = Hex("#0F0F12"), BorderBrush = Br("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                                    Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = chipText };
            Grid.SetColumn(chip, 2); head.Children.Add(chip);
            var sw = new CheckBox { Style = St("Switch"), IsChecked = m.Enabled, Margin = new Thickness(14, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Tr("Activar o desactivar esta macro") };
            sw.Click += (s, e) =>
            {
                m.Enabled = sw.IsChecked == true;
                iconBg.Background = m.Enabled ? Br("AccentSoft") : Hex("#1C1C20");
                iconBg.Child = Glyph("", 16, m.Enabled ? Br("Accent") : Br("Sub"));
                MacroSaved(true);
            };
            Grid.SetColumn(sw, 3); head.Children.Add(sw);
            var chevron = Glyph("", 12, Br("Sub"));
            var rot = new RotateTransform(open ? 180 : 0);
            chevron.RenderTransformOrigin = new Point(0.5, 0.5); chevron.RenderTransform = rot; chevron.Margin = new Thickness(6, 0, 4, 0);
            Grid.SetColumn(chevron, 4); head.Children.Add(chevron);
            sp.Children.Add(head);

            // ---- editor
            var body = new StackPanel { Margin = new Thickness(18, 0, 18, 18), Visibility = open ? Visibility.Visible : Visibility.Collapsed };
            body.Children.Add(new Border { Height = 1, Background = Br("Line"), Margin = new Thickness(0, 0, 0, 14) });

            var fields = new WrapPanel();
            var nameBox = new TextBox { Text = m.Name, Width = 230, FontWeight = FontWeights.SemiBold };
            nameBox.LostFocus += (s, e) =>
            {
                m.Name = nameBox.Text.Trim();
                title.Text = string.IsNullOrEmpty(m.Name) ? Tr("Macro sin nombre") : m.Name;
                MacroSaved(false);
            };
            Func<string, FrameworkElement, FrameworkElement> labeled = (label, ctl) =>
            {
                var p = new StackPanel { Margin = new Thickness(0, 0, 22, 10) };
                p.Children.Add(new TextBlock { Text = label, Foreground = Br("Sub"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
                p.Children.Add(ctl);
                return p;
            };
            fields.Children.Add(labeled(Tr("Nombre"), nameBox));
            fields.Children.Add(labeled(Tr("Atajo"), KeyRecorder(m.Hotkey, true, v =>
            {
                m.Hotkey = v;
                chipText.Text = string.IsNullOrEmpty(v) ? Tr("Sin atajo") : v;
                chipText.Foreground = string.IsNullOrEmpty(v) ? Br("Mute") : Br("Text");
                MacroSaved(true);
            })));
            var delay = MsField("", Tr("Espera desde que pulsas el atajo hasta que empieza la macro."), m.StartDelay, 10000, v => { m.StartDelay = v; MacroSaved(false); });
            fields.Children.Add(labeled(Tr("Retardo antes de empezar"), delay));
            body.Children.Add(fields);

            body.Children.Add(new TextBlock { Text = Tr("PASOS"), Style = St("Sec"), Margin = new Thickness(2, 12, 0, 8) });
            if (m.Steps.Count == 0) body.Children.Add(Cap(Tr("Añade el primer paso con los botones de abajo.")));
            for (int i = 0; i < m.Steps.Count; i++) body.Children.Add(StepRow(m, i));

            var add = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var kd in MacroKinds())
            {
                string kind = kd[0];
                var b = IconTextBtn(KindGlyph(kind), kd[1], "Secondary", () =>
                {
                    m.Steps.Add(new MacroStep { Kind = kind, Value = DefaultStepValue(kind) });
                    MacroSaved(true);
                    RebuildMacros();
                });
                b.Margin = new Thickness(0, 0, 8, 8);
                add.Children.Add(b);
            }
            body.Children.Add(add);

            var foot = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            var dup = IconTextBtn("", Tr("Duplicar"), "Ghost", () => DuplicateMacro(m));
            dup.HorizontalAlignment = HorizontalAlignment.Left;
            foot.Children.Add(dup);
            bool armed = false;
            var delText = new TextBlock { Text = Tr("Eliminar"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var delRow = new StackPanel { Orientation = Orientation.Horizontal };
            delRow.Children.Add(Glyph("", 12, null)); delRow.Children.Add(delText);
            var del = new Button { Style = St("Ghost"), Foreground = Br("Bad"), Padding = new Thickness(12, 7, 12, 7), Content = delRow, HorizontalAlignment = HorizontalAlignment.Right };
            del.Click += (s, e) =>
            {
                if (!armed) { armed = true; delText.Text = Tr("¿Seguro?"); return; }
                macroHost.Data.Items.Remove(m);
                macroOpen.Remove(m.Id);
                MacroSaved(true);
                RebuildMacros();
            };
            foot.Children.Add(del);
            body.Children.Add(foot);
            sp.Children.Add(body);

            head.MouseLeftButtonUp += (s, e) =>
            {
                open = !open;
                if (open) macroOpen.Add(m.Id); else macroOpen.Remove(m.Id);
                rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 180 : 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                if (open) { int k = 0; foreach (UIElement c in body.Children) AnimateIn(c, k++ * 30, 10, false); }
            };
            return card;
        }

        void DuplicateMacro(Macro m)
        {
            var copy = new Macro { Name = m.Name + " " + Tr("(copia)"), Hotkey = "", Enabled = m.Enabled, StartDelay = m.StartDelay };
            foreach (var s in m.Steps) copy.Steps.Add(new MacroStep { Kind = s.Kind, Value = s.Value, Hold = s.Hold, Delay = s.Delay });
            macroHost.Data.Items.Insert(macroHost.Data.Items.IndexOf(m) + 1, copy);
            macroOpen.Add(copy.Id);
            MacroSaved(true);
            RebuildMacros();
            Toast(Tr("Macro duplicada. Ponle un atajo nuevo."), 0);
        }

        List<string[]> MacroKinds()
        {
            return new List<string[]> { new[] { "text", Tr("Texto") }, new[] { "keys", Tr("Teclas") }, new[] { "mouse", Tr("Ratón") }, new[] { "wait", Tr("Esperar") }, new[] { "open", Tr("Abrir programa") } };
        }

        static string DefaultStepValue(string kind)
        {
            return kind == "wait" ? "500" : kind == "mouse" ? "Left" : "";
        }

        FrameworkElement StepRow(Macro m, int i)
        {
            var st = m.Steps[i];
            // Fila 1: número, tipo de paso y botones (subir/bajar/quitar). Fila 2: editor del paso a todo el ancho.
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            g.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Background = Br("AccentSoft"), HorizontalAlignment = HorizontalAlignment.Left,
                                        VerticalAlignment = VerticalAlignment.Center, Child = Glyph(KindGlyph(st.Kind), 12, Br("Accent")), ToolTip = Tf("Paso {0}", i + 1) });
            var kinds = SegBox("mk" + m.Id + "_" + i, MacroKinds(), st.Kind, c =>
            {
                st.Kind = c; st.Value = DefaultStepValue(c);
                MacroSaved(false);
                RebuildMacros();
            });
            Grid.SetColumn(kinds, 1); g.Children.Add(kinds);

            FrameworkElement editor;
            if (st.Kind == "keys")
            {
                var rec = KeyRecorder(st.Value, false, v => { st.Value = v; MacroSaved(false); });
                rec.HorizontalAlignment = HorizontalAlignment.Left;
                editor = rec;
            }
            else if (st.Kind == "mouse")
            {
                var buttons = new[] { new[] { "Left", Tr("Izquierdo") }, new[] { "Right", Tr("Derecho") }, new[] { "Middle", Tr("Rueda") },
                                      new[] { "X1", Tr("Lateral 4") }, new[] { "X2", Tr("Lateral 5") } };
                editor = SegBox("mb" + m.Id + "_" + i, buttons, string.IsNullOrEmpty(st.Value) ? "Left" : st.Value, c => { st.Value = c; MacroSaved(false); });
            }
            else if (st.Kind == "wait")
            {
                var w = new StackPanel { Orientation = Orientation.Horizontal };
                var tb = new TextBox { Text = st.Value, Width = 90 };
                tb.LostFocus += (s, e) =>
                {
                    int ms;
                    if (!int.TryParse(tb.Text.Trim(), out ms)) ms = 500;
                    ms = Math.Max(0, Math.Min(60000, ms));
                    tb.Text = ms.ToString(); st.Value = tb.Text; MacroSaved(false);
                };
                w.Children.Add(tb);
                w.Children.Add(new TextBlock { Text = Tr("milisegundos"), Foreground = Br("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
                editor = w;
            }
            else if (st.Kind == "open")
            {
                var og = new Grid();
                var tb = new TextBox { Text = st.Value, Margin = new Thickness(0, 0, 52, 0), ToolTip = Tr("Programa, archivo o dirección web") };
                tb.LostFocus += (s, e) => { st.Value = tb.Text.Trim(); MacroSaved(false); };
                var browse = new Button { Style = St("Secondary"), Width = 44, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(0, 8, 0, 8), Content = Glyph("", 13, null) };
                browse.Click += (s, e) =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Title = Tr("Elige el programa o archivo"), Filter = Tr("Todos los archivos") + "|*.*" };
                    if (dlg.ShowDialog(win) != true) return;
                    tb.Text = dlg.FileName; st.Value = dlg.FileName; MacroSaved(false);
                };
                og.Children.Add(tb); og.Children.Add(browse);
                editor = og;
            }
            else
            {
                var tb = new TextBox { Text = st.Value, AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.Wrap, MinHeight = 34, MaxHeight = 140,
                                       VerticalScrollBarVisibility = ScrollBarVisibility.Auto, ToolTip = Tr("Etiquetas: {fecha}, {hora} y {portapapeles}") };
                tb.LostFocus += (s, e) => { st.Value = tb.Text; MacroSaved(false); };
                editor = tb;
            }
            // Tiempos de pulsación y pausa para los pasos de texto y teclas.
            if (st.Kind == "text" || st.Kind == "keys" || st.Kind == "mouse")
            {
                var box = new StackPanel();
                box.Children.Add(editor);
                var times = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                times.Children.Add(MsField(Tr("Pulsación"), st.Kind == "text" ? Tr("Cuánto tiempo se mantiene pulsada cada letra.")
                                                        : st.Kind == "mouse" ? Tr("Cuánto tiempo se mantiene pulsado el botón.") : Tr("Cuánto tiempo se mantiene pulsada la combinación."),
                    st.Hold, 5000, v => { st.Hold = v; MacroSaved(false); }));
                times.Children.Add(MsField(st.Kind == "text" ? Tr("Entre letras") : Tr("Pausa después"),
                    st.Kind == "text" ? Tr("Pausa entre cada letra. Con 0 y 0 el texto se escribe de golpe.") : Tr("Pausa al terminar este paso, antes del siguiente."),
                    st.Delay, 10000, v => { st.Delay = v; MacroSaved(false); }));
                box.Children.Add(times);
                editor = box;
            }
            editor.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(editor, 1); Grid.SetColumn(editor, 1); Grid.SetColumnSpan(editor, 2); g.Children.Add(editor);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btns.Children.Add(IconBtn("", Tr("Subir"), () =>
            {
                if (i == 0) return;
                m.Steps.RemoveAt(i); m.Steps.Insert(i - 1, st); MacroSaved(false); RebuildMacros();
            }));
            btns.Children.Add(IconBtn("", Tr("Bajar"), () =>
            {
                if (i >= m.Steps.Count - 1) return;
                m.Steps.RemoveAt(i); m.Steps.Insert(i + 1, st); MacroSaved(false); RebuildMacros();
            }));
            btns.Children.Add(IconBtn("", Tr("Quitar paso"), () =>
            {
                m.Steps.RemoveAt(i); MacroSaved(true); RebuildMacros();
            }));
            Grid.SetColumn(btns, 2); g.Children.Add(btns);
            return new Border { Background = Hex("#0F0F12"), BorderBrush = Br("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                                Padding = new Thickness(12, 10, 10, 12), Margin = new Thickness(0, 0, 0, 8), Child = g };
        }

        // ============================================================ self test
        public void RunSelfTest()
        {
            Action<string> snap = n =>
            {
                var rtb = new RenderTargetBitmap((int)win.ActualWidth, (int)win.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(win);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(Path.Combine(Store.Dir, "shot_" + (L.En ? "en_" : "") + n + ".png"))) enc.Save(fs);
            };
            var steps = new List<Action>
            {
                () => {}, () => {}, () => {}, () => {}, () => snap("dash"),
                () => Nav("Games"), () => snap("games"),
                () => Nav("Tweaks"), () => snap("tweaks"),
                () => Nav("Net"), () => {}, () => snap("net"),
                () => { var sv = E<ScrollViewer>("PageNet"); sv.ScrollToVerticalOffset(700); }, () => snap("net2"),
                () => Nav("Bench"), () => snap("bench"),
                () => Nav("Cross"), () => snap("cross"),
                () => { var sv = E<ScrollViewer>("PageCross"); sv.ScrollToVerticalOffset(520); }, () => snap("cross2"),
                () => Nav("Aim"), () => snap("aim"),
                () => Nav("Macros"), () => snap("macros"),
                () => AddMacroExample(0), () => AddMacroExample(3), () => snap("macros2"),
                () => { var mm = macroHost.Data.Items.Last(); mm.Steps.Add(new MacroStep { Kind = "mouse", Value = "X1", Hold = 40, Delay = 100 }); RebuildMacros();
                        E<ScrollViewer>("PageMacros").ScrollToEnd(); }, () => snap("macros3"),
                () => Nav("Apps"), () => {}, () => snap("apps"),
                () => Nav("Tips"), () => snap("tips"),
                () => Nav("Settings"), () => snap("settings"),
                () => { var sv = E<ScrollViewer>("PageSettings"); sv.ScrollToVerticalOffset(900); }, () => snap("settings2"),
                () => OpenEditor(games.Games.FirstOrDefault()), () => snap("editor"), () => CloseEditor(), () => Nav("Dash")
            };
            int i = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            t.Tick += (s, e) =>
            {
                if (i < steps.Count) { steps[i++](); return; }
                t.Stop();
                File.WriteAllText(Path.Combine(Store.Dir, "selftest.txt"),
                    "games=" + games.Games.Count + "\r\nprofile=" + string.Join(" | ", Chips()) +
                    "\r\nbackup=" + Backup.Count + "\r\ninstalled=" + Installer.RunningInstalled +
                    "\r\nmissing=\r\n" + string.Join("\r\n", L.Missing.OrderBy(x => x)) +
                    "\r\nlog=\r\n" + string.Join("\r\n", logLines));
                win.Close();
            };
            t.Start();
        }
    }
}
