// The app around the input core: what's remembered, installing and removing itself,
// the engine that decides when the touchpad gets its ghost, and startup.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GhostCursor
{
    // ---------------------------------------------------------------- state on disk

    static class State
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GhostCursor");
        static readonly string answersPath = Path.Combine(Dir, "answers.txt");
        static readonly string pausedPath = Path.Combine(Dir, "paused");
        // Written while we've changed the touchpad setting, so a crash gets undone next start.
        static readonly string touchpadPath = Path.Combine(Dir, "touchpad-was.txt");

        /// answers.txt: one "vid:pid=yes|Name" per mouse.
        public static Dictionary<string, bool> LoadAnswers(Dictionary<string, string> names)
        {
            var answers = new Dictionary<string, bool>();
            try
            {
                foreach (var line in File.ReadAllLines(answersPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq), rest = line.Substring(eq + 1);
                    int bar = rest.IndexOf('|');
                    answers[key] = (bar < 0 ? rest : rest.Substring(0, bar)).Trim() == "yes";
                    if (bar >= 0 && rest.Length > bar + 1) names[key] = rest.Substring(bar + 1);
                }
            }
            catch (IOException) { }
            return answers;
        }

        public static void SaveAnswers(Dictionary<string, bool> answers, Dictionary<string, string> names)
        {
            Directory.CreateDirectory(Dir);
            var lines = new List<string>();
            foreach (var kv in answers)
            {
                string name;
                names.TryGetValue(kv.Key, out name);
                lines.Add(kv.Key + "=" + (kv.Value ? "yes" : "no") + (name != null ? "|" + name : ""));
            }
            File.WriteAllLines(answersPath, lines.ToArray());
        }

        public static bool Paused
        {
            get { return File.Exists(pausedPath); }
            set
            {
                Directory.CreateDirectory(Dir);
                if (value) File.WriteAllText(pausedPath, "");
                else try { File.Delete(pausedPath); } catch (IOException) { }
            }
        }

        public static bool? TouchpadWas()
        {
            try { return File.ReadAllText(touchpadPath).Trim() == "1"; }
            catch (IOException) { return null; }
        }

        public static void RememberTouchpad(bool allowWithMouse)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(touchpadPath, allowWithMouse ? "1" : "0");
        }

        public static void ForgetTouchpad() { try { File.Delete(touchpadPath); } catch (IOException) { } }

        /// Put the touchpad setting back if a crash left it changed.
        public static void RestoreTouchpad()
        {
            var was = TouchpadWas();
            if (!was.HasValue) return;
            TouchpadSetting.SetAllowWithMouse(was.Value);
            ForgetTouchpad();
            Log.Write("restored the touchpad setting");
        }
    }

    // ---------------------------------------------------------------- install

    /// A per-user install: no admin, no installer framework. The exe copies itself to
    /// %LOCALAPPDATA%\Programs\GhostCursor and registers like any other app, so it shows
    /// in Start and in Settings > Apps, where Uninstall runs "GhostCursor.exe /uninstall".
    static class Install
    {
        public const string Version = "1.0";
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GhostCursor");
        public static readonly string Exe = Path.Combine(Dir, "GhostCursor.exe");
        static readonly string shortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Ghost Cursor.lnk");
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GhostCursor";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Installed { get { return File.Exists(Exe); } }

        public static bool RunningInstalled
        {
            get
            {
                return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(Exe),
                                     StringComparison.OrdinalIgnoreCase);
            }
        }

        public static bool Autostart
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue("GhostCursor") != null;
            }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue("GhostCursor", "\"" + Exe + "\"");
                    else k.DeleteValue("GhostCursor", false);
                }
            }
        }

        /// Ask a running copy to quit (it puts the touchpad back on its way out) and wait for it.
        public static void StopRunning()
        {
            Signals.Send(Signals.Quit);
            int me = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName("GhostCursor"))
            {
                if (p.Id == me) continue;
                try { if (!p.WaitForExit(5000)) p.Kill(); p.WaitForExit(2000); }
                catch (Exception e) { Log.Write("couldn't stop the running copy: " + e.Message); }
            }
        }

        public static void Run()
        {
            StopRunning();
            Directory.CreateDirectory(Dir);
            File.Copy(Application.ExecutablePath, Exe, true);
            MakeShortcut();
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Ghost Cursor");
                k.SetValue("DisplayVersion", Version);
                k.SetValue("DisplayIcon", Exe);
                k.SetValue("InstallLocation", Dir);
                k.SetValue("UninstallString", "\"" + Exe + "\" /uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024) + 1, RegistryValueKind.DWord);
            }
            Autostart = true;
        }

        static void MakeShortcut()
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            try
            {
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcut });
                var t = link.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { Exe });
                t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Dir });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Give your touchpad its own cursor" });
                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { Exe + ",0" });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        /// Undo everything Run did, plus the app's own data. The running copy must be stopped first.
        public static void Remove()
        {
            State.RestoreTouchpad();
            try { Autostart = false; } catch (Exception) { }
            try { File.Delete(shortcut); } catch (Exception) { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch (Exception) { }
            try { Directory.Delete(State.Dir, true); } catch (Exception) { }
        }

        /// The exe can't delete itself while it runs: a hidden cmd waits for this process to
        /// finish, then removes the install folder. Call last, right before exiting.
        public static void DeleteFolderAfterExit()
        {
            if (Directory.Exists(Dir))
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + Dir + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetTempPath();
                Process.Start(psi);
            }
        }
    }

    /// Named events between copies of the app: "open your window" and "please quit".
    static class Signals
    {
        public const string Show = @"Local\GhostCursor.Show", Quit = @"Local\GhostCursor.Quit";

        public static void Send(string name)
        {
            EventWaitHandle e;
            if (EventWaitHandle.TryOpenExisting(name, out e)) using (e) e.Set();
        }

        /// Calls back on the UI thread when another copy sends a signal.
        public static void Listen(Control ui, Action onShow, Action onQuit)
        {
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, Show);
            var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Quit);
            var t = new Thread(delegate()
            {
                while (true)
                {
                    int which = WaitHandle.WaitAny(new WaitHandle[] { show, quit });
                    try { ui.BeginInvoke(which == 0 ? onShow : onQuit); }
                    catch (InvalidOperationException) { return; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    // ---------------------------------------------------------------- the engine

    class Mouse { public IntPtr Handle; public string Key, Name; }

    /// One row of the mice list in the settings window.
    class MouseRow { public string Key, Name; public bool Plugged, Yes, Answered; }

    /// A hidden window that watches devices, owns the profile, and reads the touchpad.
    class Engine : Form
    {
        static readonly Guid HidInterface = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        internal static readonly Regex VidPid = new Regex(@"VID[_&](?:0002|02)?([0-9A-F]{4})[_&]PID[_&]([0-9A-F]{4})", RegexOptions.IgnoreCase);

        readonly Pointer pointer = new Pointer();
        readonly Ghost ghost;
        readonly Gestures gestures;
        readonly Ask ask = new Ask();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly Dictionary<string, string> names = new Dictionary<string, string>();
        readonly Dictionary<string, bool> answers;
        readonly HashSet<string> asked = new HashSet<string>();     // popup up, or skipped, until unplugged
        Dictionary<string, Mouse> mice = new Dictionary<string, Mouse>();
        readonly List<string> order = new List<string>();           // plug-in order, for the list
        IntPtr touchpad = IntPtr.Zero;
        TouchpadReader reader;
        bool active, sawInput, paused = State.Paused, shutDown;
        readonly System.Windows.Forms.Timer rescan = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer pulse = new System.Windows.Forms.Timer();
        int rescanAgainAt;
        SettingsForm settings;

        public event Action Changed;

        public Engine()
        {
            answers = State.LoadAnswers(names);
            ghost = new Ghost(pointer);
            gestures = new Gestures(ghost);
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            CreateHandle();

            State.RestoreTouchpad();     // in case a crash left it changed

            ask.Answered += OnAnswer;
            rescan.Interval = 300;
            rescan.Tick += delegate { rescan.Stop(); Rescan(); };
            pulse.Interval = 20;
            pulse.Tick += delegate
            {
                gestures.Tick();
                if (rescanAgainAt != 0 && Environment.TickCount - rescanAgainAt >= 0) { rescanAgainAt = 0; Rescan(); }
            };
            pulse.Start();
            var top = new System.Windows.Forms.Timer { Interval = 2000 };
            top.Tick += delegate { ghost.KeepOnTop(); };
            top.Start();

            WatchHotplug();
            BuildTray();
            Rescan();
        }

        protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

        // ------------------------------------------------ what the settings window sees and changes

        public bool Paused { get { return paused; } }
        public bool HasTouchpad { get { return touchpad != IntPtr.Zero; } }
        public bool Active { get { return active; } }

        public string ActiveMouse
        {
            get
            {
                foreach (var k in order)
                {
                    bool yes;
                    if (mice.ContainsKey(k) && answers.TryGetValue(k, out yes) && yes) return mice[k].Name;
                }
                return null;
            }
        }

        public List<MouseRow> Mice()
        {
            var rows = new List<MouseRow>();
            var seen = new HashSet<string>();
            Action<string> add = delegate(string k)
            {
                if (!seen.Add(k)) return;
                bool yes;
                bool answered = answers.TryGetValue(k, out yes);
                string name;
                if (mice.ContainsKey(k)) name = mice[k].Name;
                else if (!names.TryGetValue(k, out name)) name = "Mouse " + k;
                rows.Add(new MouseRow { Key = k, Name = name, Plugged = mice.ContainsKey(k), Yes = yes, Answered = answered });
            };
            foreach (var k in order) if (mice.ContainsKey(k)) add(k);
            foreach (var k in answers.Keys) add(k);
            return rows;
        }

        public void SetYes(string key, bool yes)
        {
            ask.Cancel(key);
            Remember(key, yes);
            Apply();
        }

        public void SetPaused(bool value)
        {
            paused = value;
            State.Paused = value;
            if (value) foreach (var k in mice.Keys) ask.Cancel(k);
            else asked.Clear();
            Rescan();
        }

        public void ShowSettings()
        {
            if (settings == null)
            {
                settings = new SettingsForm(this);
                settings.FormClosed += delegate { settings = null; };
            }
            settings.Show();
            if (settings.WindowState == FormWindowState.Minimized) settings.WindowState = FormWindowState.Normal;
            settings.Activate();
        }

        public void Uninstall()
        {
            if (!Dialogs.ConfirmUninstall(settings)) return;
            Shutdown();
            Install.Remove();
            Dialogs.Removed(settings);
            Install.DeleteFolderAfterExit();
            Application.Exit();
        }

        void Notify() { if (Changed != null) Changed(); }

        // ------------------------------------------------ devices

        void WatchHotplug()
        {
            var filter = new Native.DEV_BROADCAST_DEVICEINTERFACE();
            filter.dbcc_size = Marshal.SizeOf(typeof(Native.DEV_BROADCAST_DEVICEINTERFACE));
            filter.dbcc_devicetype = 5;     // DBT_DEVTYP_DEVICEINTERFACE
            filter.dbcc_classguid = HidInterface;
            IntPtr buf = Marshal.AllocHGlobal(filter.dbcc_size);
            Marshal.StructureToPtr(filter, buf, false);
            if (Native.RegisterDeviceNotification(Handle, buf, 0) == IntPtr.Zero)
                Log.Write("no device notifications; relying on broadcasts");
        }

        void BuildTray()
        {
            tray.Icon = Look.TrayIcon();
            tray.Text = "Ghost Cursor";
            var menu = new ContextMenuStrip();
            var open = new ToolStripMenuItem("Open Ghost Cursor");
            open.Font = new Font(open.Font, FontStyle.Bold);
            open.Click += delegate { ShowSettings(); };
            var quit = new ToolStripMenuItem("Quit");
            quit.Click += delegate { Application.Exit(); };
            menu.Items.AddRange(new ToolStripItem[] { open, new ToolStripSeparator(), quit });
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowSettings(); };
            tray.Visible = true;
        }

        static string DeviceName(IntPtr h)
        {
            uint size = 0;
            Native.GetRawInputDeviceInfo(h, Native.RIDI_DEVICENAME, IntPtr.Zero, ref size);
            if (size == 0) return "";
            IntPtr buf = Marshal.AllocHGlobal((int)size * 2);
            try
            {
                Native.GetRawInputDeviceInfo(h, Native.RIDI_DEVICENAME, buf, ref size);
                return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static string HidProduct(string path, string fallback)
        {
            IntPtr f = Native.CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (f == new IntPtr(-1)) return fallback;
            try
            {
                var sb = new StringBuilder(128);
                if (Native.HidD_GetProductString(f, sb, sb.Capacity * 2) && sb.ToString().Trim().Length > 0)
                    return sb.ToString().Trim();
                return fallback;
            }
            finally { Native.CloseHandle(f); }
        }

        void Rescan()
        {
            uint count = 0, entry = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICELIST));
            Native.GetRawInputDeviceList(IntPtr.Zero, ref count, entry);
            IntPtr list = Marshal.AllocHGlobal((int)(Math.Max(count, 1) * entry));
            var found = new Dictionary<string, Mouse>();
            IntPtr pad = IntPtr.Zero;
            try
            {
                count = Native.GetRawInputDeviceList(list, ref count, entry);
                for (int i = 0; i < count && count != uint.MaxValue; i++)
                {
                    var d = (Native.RAWINPUTDEVICELIST)Marshal.PtrToStructure(new IntPtr(list.ToInt64() + i * entry), typeof(Native.RAWINPUTDEVICELIST));
                    if (d.dwType == Native.RIM_TYPEHID)
                    {
                        var info = new Native.RID_DEVICE_INFO();
                        info.cbSize = (uint)Marshal.SizeOf(typeof(Native.RID_DEVICE_INFO));
                        uint sz = info.cbSize;
                        IntPtr ib = Marshal.AllocHGlobal((int)sz);
                        Marshal.StructureToPtr(info, ib, false);
                        if (Native.GetRawInputDeviceInfo(d.hDevice, Native.RIDI_DEVICEINFO, ib, ref sz) != uint.MaxValue)
                            info = (Native.RID_DEVICE_INFO)Marshal.PtrToStructure(ib, typeof(Native.RID_DEVICE_INFO));
                        Marshal.FreeHGlobal(ib);
                        if (info.hidUsagePage == 0x0D && info.hidUsage == 0x05 && pad == IntPtr.Zero) pad = d.hDevice;
                    }
                    else if (d.dwType == Native.RIM_TYPEMOUSE)
                    {
                        string path = DeviceName(d.hDevice);
                        var m = VidPid.Match(path);
                        if (!m.Success) continue;              // built-in (I2C) or virtual (RDP): not "a mouse you plugged in"
                        string key = (m.Groups[1].Value + ":" + m.Groups[2].Value).ToLowerInvariant();
                        if (found.ContainsKey(key)) continue;
                        found[key] = new Mouse { Handle = d.hDevice, Key = key, Name = HidProduct(path, "Mouse " + key) };
                    }
                }
            }
            finally { Marshal.FreeHGlobal(list); }

            foreach (var k in mice.Keys)
                if (!found.ContainsKey(k)) { Log.Write("gone: " + mice[k].Name); asked.Remove(k); ask.Cancel(k); order.Remove(k); }
            foreach (var m in found.Values)
            {
                if (!mice.ContainsKey(m.Key)) { Log.Write("found mouse: " + m.Name + " (" + m.Key + ")"); order.Remove(m.Key); order.Add(m.Key); }
                if (answers.ContainsKey(m.Key) && (!names.ContainsKey(m.Key) || names[m.Key] != m.Name)) { names[m.Key] = m.Name; State.SaveAnswers(answers, names); }
                if (!paused && !answers.ContainsKey(m.Key) && !asked.Contains(m.Key)) { asked.Add(m.Key); ask.Enqueue(m.Key, m.Name); }
            }
            mice = found;
            if (pad != touchpad) { touchpad = pad; reader = null; Log.Write(pad == IntPtr.Zero ? "no touchpad" : "found touchpad"); }
            Apply();
        }

        void Remember(string key, bool yes)
        {
            answers[key] = yes;
            if (mice.ContainsKey(key)) names[key] = mice[key].Name;
            State.SaveAnswers(answers, names);
        }

        void OnAnswer(string key, string verdict)
        {
            if (verdict == "yes" || verdict == "no") Remember(key, verdict == "yes");
            Apply();
        }

        bool Wanted()
        {
            if (paused || touchpad == IntPtr.Zero) return false;
            foreach (var m in mice.Values)
            {
                bool yes;
                if (answers.TryGetValue(m.Key, out yes) && yes) return true;
            }
            return false;
        }

        void Apply()
        {
            bool want = Wanted();
            if (want && !active) TurnOn();
            else if (!want && active) TurnOff();
            Notify();
        }

        void TurnOn()
        {
            var allow = TouchpadSetting.AllowWithMouse();
            if (allow.HasValue)
            {
                if (allow.Value)
                {
                    State.RememberTouchpad(true);
                    if (!TouchpadSetting.SetAllowWithMouse(false)) Log.Write("couldn't change the touchpad setting");
                }
            }
            else Log.Write("this Windows can't switch the touchpad off for us; turn off 'Leave touchpad on when a mouse is connected' in Settings");

            var dev = new Native.RAWINPUTDEVICE[] { new Native.RAWINPUTDEVICE { UsagePage = 0x0D, Usage = 0x05, Flags = Native.RIDEV_INPUTSINK, Target = Handle } };
            if (!Native.RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE))))
                Log.Write("couldn't register for touchpad input: " + Marshal.GetLastWin32Error());
            active = true;
            ghost.Appear();
            Log.Write("touchpad has its own cursor");
        }

        void TurnOff()
        {
            gestures.Reset();
            pointer.ReleaseAll();
            var dev = new Native.RAWINPUTDEVICE[] { new Native.RAWINPUTDEVICE { UsagePage = 0x0D, Usage = 0x05, Flags = Native.RIDEV_REMOVE, Target = IntPtr.Zero } };
            Native.RegisterRawInputDevices(dev, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
            State.RestoreTouchpad();
            active = false;
            ghost.Vanish();
            Log.Write("touchpad is back on the real cursor");
        }

        public void Shutdown()
        {
            if (shutDown) return;
            shutDown = true;
            if (active) TurnOff();
            tray.Visible = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_INPUT && active) OnInput(m.LParam);
            else if (m.Msg == Native.WM_DEVICECHANGE)
            {
                rescan.Stop(); rescan.Start();
                rescanAgainAt = Environment.TickCount + 1500;      // Windows finishes setting devices up a beat later
            }
            base.WndProc(ref m);
        }

        void OnInput(IntPtr handle)
        {
            uint headerSize = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTHEADER)), size = 0;
            Native.GetRawInputData(handle, Native.RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (size == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Native.GetRawInputData(handle, Native.RID_INPUT, buf, ref size, headerSize) != size) return;
                var header = (Native.RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(Native.RAWINPUTHEADER));
                if (header.dwType != Native.RIM_TYPEHID || header.hDevice != touchpad) return;
                if (reader == null) reader = new TouchpadReader(touchpad);
                if (!sawInput) { sawInput = true; Log.Write("touchpad reports are arriving"); }
                if (!reader.Ready) return;
                int sizeHid = Marshal.ReadInt32(buf, (int)headerSize);
                int countHid = Marshal.ReadInt32(buf, (int)headerSize + 4);
                for (int i = 0; i < countHid; i++)
                {
                    var report = new byte[sizeHid];
                    Marshal.Copy(new IntPtr(buf.ToInt64() + headerSize + 8 + i * sizeHid), report, 0, sizeHid);
                    List<Contact> contacts;
                    bool clicked;
                    if (reader.Feed(report, out contacts, out clicked)) gestures.Frame(contacts, clicked);
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    // ---------------------------------------------------------------- startup

    static class Program
    {
        /// Run from anywhere but the install folder: the setup window.
        /// Run installed: the tray app (or, if it's already running, open its window).
        /// "/uninstall": what Settings > Apps > Uninstall runs.
        [STAThread]
        static void Main(string[] args)
        {
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }      // per-monitor v2
            catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.Load();
            SystemEvents.UserPreferenceChanged += delegate { Theme.Load(); };

            var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in args) flags.Add(a);

            if (flags.Contains("/uninstall"))
            {
                if (!Dialogs.ConfirmUninstall(null)) return;
                Install.StopRunning();
                Install.Remove();
                Dialogs.Removed(null);
                Install.DeleteFolderAfterExit();
                return;
            }

            if (!Install.RunningInstalled)
            {
                Application.Run(new SetupForm());
                return;
            }

            bool fresh;
            using (var once = new Mutex(true, @"Local\GhostCursor", out fresh))
            {
                if (!fresh)
                {
                    Native.AllowSetForegroundWindow(-1);     // let the running copy bring its window forward
                    Signals.Send(Signals.Show);
                    return;
                }
                Directory.CreateDirectory(State.Dir);
                Log.Start();
                var engine = new Engine();
                Signals.Listen(engine, engine.ShowSettings, Application.Exit);
                Application.ApplicationExit += delegate { engine.Shutdown(); };
                SystemEvents.SessionEnding += delegate { engine.Shutdown(); };
                if (flags.Contains("/welcome")) engine.ShowSettings();
                Application.Run(new ApplicationContext());
            }
        }
    }
}
