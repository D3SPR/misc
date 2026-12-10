// Ghost cursor for Windows: the touchpad gets a cursor of its own.
//
// When a mouse you've said "yes" to is plugged in, the touchpad stops driving
// the real cursor and drives a ghost instead. Windows does the switching
// itself: we turn off "leave touchpad on when a mouse is connected", so the
// moment the mouse goes away Windows hands the touchpad back to the real
// cursor, even if this program has crashed. Meanwhile we read the touchpad's
// raw HID contacts and do our own gestures. A ghost clicks and scrolls by
// borrowing the real pointer: one SendInput batch moves it to the ghost,
// clicks, and moves it back.
//
// This file is the input side: touchpad reports, gestures, the ghost. App.cs has the
// engine, install and startup; Ui.cs has the windows. Build with build.cmd. C# 5 only.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GhostCursor
{
    static class Feel
    {
        // Touchpad distances are millimetres, speeds mm/s, gains px per mm at 100% scale.
        public const double SlowGain = 6.0, FastGain = 22.0, FastSpeed = 160.0;
        public const double WheelPerMm = 22.0;        // 120 = one notch
        public const bool NaturalScroll = true;       // Windows' touchpad default
        public const int TapMs = 180, TapDragMs = 180;
        public const double TapMm = 2.0;
        public const int AskTimeoutMs = 20000;
    }

    // ---------------------------------------------------------------- native

    static class Native
    {
        public const int WM_INPUT = 0x00FF, WM_DEVICECHANGE = 0x0219;
        public const uint RID_INPUT = 0x10000003;
        public const uint RIDI_PREPARSEDDATA = 0x20000005, RIDI_DEVICENAME = 0x20000007, RIDI_DEVICEINFO = 0x2000000b;
        public const uint RIM_TYPEMOUSE = 0, RIM_TYPEHID = 2;
        public const uint RIDEV_REMOVE = 0x1, RIDEV_INPUTSINK = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE { public ushort UsagePage; public ushort Usage; public uint Flags; public IntPtr Target; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }

        [StructLayout(LayoutKind.Explicit, Size = 32)]
        public struct RID_DEVICE_INFO
        {
            [FieldOffset(0)] public uint cbSize;
            [FieldOffset(4)] public uint dwType;
            [FieldOffset(8)] public uint hidVendorId;
            [FieldOffset(12)] public uint hidProductId;
            [FieldOffset(16)] public uint hidVersion;
            [FieldOffset(20)] public ushort hidUsagePage;
            [FieldOffset(22)] public ushort hidUsage;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputDeviceList(IntPtr list, ref uint count, uint size);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetRawInputDeviceInfoW")]
        public static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref uint size, uint headerSize);

        // HID parsing
        public const int HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        public struct HIDP_VALUE_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(6)] public ushort LinkCollection;
            [FieldOffset(12)] public byte IsRange;
            [FieldOffset(32)] public uint UnitsExp;
            [FieldOffset(36)] public uint Units;
            [FieldOffset(40)] public int LogicalMin;
            [FieldOffset(44)] public int LogicalMax;
            [FieldOffset(48)] public int PhysicalMin;
            [FieldOffset(52)] public int PhysicalMax;
            [FieldOffset(56)] public ushort Usage;      // UsageMin when IsRange
            [FieldOffset(58)] public ushort UsageMax;
        }

        [StructLayout(LayoutKind.Explicit, Size = 72)]
        public struct HIDP_BUTTON_CAPS
        {
            [FieldOffset(0)] public ushort UsagePage;
            [FieldOffset(6)] public ushort LinkCollection;
            [FieldOffset(12)] public byte IsRange;
            [FieldOffset(56)] public ushort Usage;      // UsageMin when IsRange
            [FieldOffset(58)] public ushort UsageMax;
        }

        [DllImport("hid.dll")]
        public static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
        [DllImport("hid.dll")]
        public static extern int HidP_GetValueCaps(int type, [Out] HIDP_VALUE_CAPS[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")]
        public static extern int HidP_GetButtonCaps(int type, [Out] HIDP_BUTTON_CAPS[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")]
        public static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value,
                                                    IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")]
        public static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint length,
                                                IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        public static extern bool HidD_GetProductString(IntPtr device, StringBuilder buffer, int bytes);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        // Input injection
        public const uint INPUT_MOUSE = 0;
        public const uint MOVE = 0x1, LEFTDOWN = 0x2, LEFTUP = 0x4, RIGHTDOWN = 0x8, RIGHTUP = 0x10,
                          MIDDLEDOWN = 0x20, MIDDLEUP = 0x40, WHEEL = 0x800, HWHEEL = 0x1000,
                          VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public MOUSEINPUT mi; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        // Touchpad settings (Windows 11)
        public const uint SPI_GETTOUCHPADPARAMETERS = 0x00AE, SPI_SETTOUCHPADPARAMETERS = 0x00AF;

        [StructLayout(LayoutKind.Sequential)]
        public struct TOUCHPAD_PARAMETERS
        {
            public uint versionNumber, maxSupportedContacts, legacyTouchpadFeatures;
            public uint flags1;   // touchpadPresent, legacyTouchpadPresent, externalMousePresent, touchpadEnabled, ...
            public uint flags2;   // bit 0: allowActiveWhenMousePresent, then feedback, tap, tapAndDrag, ...
            public uint sensitivityLevel, cursorSpeed, feedbackIntensity, clickForce, rightClickZoneWidth, rightClickZoneHeight;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint action, uint param, ref TOUCHPAD_PARAMETERS data, uint winIni);

        // Windows
        public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80,
                         WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT dst, ref SIZE size, IntPtr hdcSrc,
                                                      ref POINT src, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")]
        public static extern uint GetDpiForSystem();

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size, dbcc_devicetype, dbcc_reserved;
            public Guid dbcc_classguid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 255)] public string dbcc_name;
        }
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr RegisterDeviceNotification(IntPtr recipient, IntPtr filter, int flags);

        public static float Scale()
        {
            try { return GetDpiForSystem() / 96f; } catch (EntryPointNotFoundException) { return 1f; }
        }
    }

    static class Log
    {
        static readonly string path = Path.Combine(State.Dir, "log.txt");
        public static void Start() { try { File.WriteAllText(path, ""); } catch (IOException) { } }
        public static void Write(string msg)
        {
            try { File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff ") + msg + Environment.NewLine); }
            catch (IOException) { }
        }
    }

    // ---------------------------------------------------------------- touchpad setting

    static class TouchpadSetting
    {
        static bool Get(out Native.TOUCHPAD_PARAMETERS p)
        {
            p = new Native.TOUCHPAD_PARAMETERS();
            p.versionNumber = 1;
            return Native.SystemParametersInfo(Native.SPI_GETTOUCHPADPARAMETERS,
                (uint)Marshal.SizeOf(typeof(Native.TOUCHPAD_PARAMETERS)), ref p, 0);
        }

        /// "Leave touchpad on when a mouse is connected"; null if Windows can't tell us.
        public static bool? AllowWithMouse()
        {
            Native.TOUCHPAD_PARAMETERS p;
            if (!Get(out p)) return null;
            return (p.flags2 & 1) != 0;
        }

        public static bool SetAllowWithMouse(bool allow)
        {
            Native.TOUCHPAD_PARAMETERS p;
            if (!Get(out p)) return false;
            p.flags2 = allow ? (p.flags2 | 1) : (p.flags2 & ~1u);
            return Native.SystemParametersInfo(Native.SPI_SETTOUCHPADPARAMETERS,
                (uint)Marshal.SizeOf(typeof(Native.TOUCHPAD_PARAMETERS)), ref p, 3);   // update ini + broadcast
        }
    }

    // ---------------------------------------------------------------- the real pointer

    /// Lends the one real pointer to the ghost. Each SendInput batch is processed in
    /// order, so "go there, click, come back" lands as one unit.
    class Pointer
    {
        readonly HashSet<int> held = new HashSet<int>();
        Native.POINT home;
        bool hasAnchor;
        Native.POINT anchor;     // where the real pointer lives, so repeated hops never drift
        readonly System.Windows.Forms.Timer settle = new System.Windows.Forms.Timer();

        public Pointer()
        {
            settle.Interval = 80;
            settle.Tick += delegate
            {
                settle.Stop();
                Native.POINT p;
                if (hasAnchor && held.Count == 0 && Native.GetCursorPos(out p) && Near(p, anchor) && (p.X != anchor.X || p.Y != anchor.Y))
                    Native.SetCursorPos(anchor.X, anchor.Y);
            };
        }

        public bool Borrowed { get { return held.Count > 0; } }

        static bool Near(Native.POINT a, Native.POINT b) { return Math.Abs(a.X - b.X) <= 2 && Math.Abs(a.Y - b.Y) <= 2; }

        Native.POINT Home()
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            if (hasAnchor && Near(p, anchor)) return anchor;
            anchor = p; hasAnchor = true;
            return p;
        }

        static Native.INPUT Mouse(uint flags, int dx, int dy, uint data)
        {
            var i = new Native.INPUT();
            i.type = Native.INPUT_MOUSE;
            i.mi.dx = dx; i.mi.dy = dy; i.mi.mouseData = data; i.mi.dwFlags = flags;
            return i;
        }

        static Native.INPUT MoveTo(double x, double y)
        {
            int left = Native.GetSystemMetrics(76), top = Native.GetSystemMetrics(77);
            int w = Math.Max(Native.GetSystemMetrics(78), 1), h = Math.Max(Native.GetSystemMetrics(79), 1);
            // aim a quarter pixel in, so either rounding Windows uses lands on the pixel
            long nx = ((4L * ((long)Math.Round(x) - left) + 1) * 65536L) / (4L * w);
            long ny = ((4L * ((long)Math.Round(y) - top) + 1) * 65536L) / (4L * h);
            return Mouse(Native.MOVE | Native.ABSOLUTE | Native.VIRTUALDESK,
                         (int)Math.Max(0, Math.Min(65535, nx)), (int)Math.Max(0, Math.Min(65535, ny)), 0);
        }

        static Native.INPUT Button(int n, bool down)
        {
            uint f = n == 2 ? (down ? Native.RIGHTDOWN : Native.RIGHTUP)
                   : n == 3 ? (down ? Native.MIDDLEDOWN : Native.MIDDLEUP)
                   : (down ? Native.LEFTDOWN : Native.LEFTUP);
            return Mouse(f, 0, 0, 0);
        }

        static void Send(List<Native.INPUT> inputs)
        {
            var arr = inputs.ToArray();
            Native.SendInput((uint)arr.Length, arr, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        public void Click(int n, PointF g)
        {
            var h = Home();
            Send(new List<Native.INPUT> { MoveTo(g.X, g.Y), Button(n, true), Button(n, false), MoveTo(h.X, h.Y) });
            settle.Stop(); settle.Start();
        }

        public void Press(int n, PointF g)
        {
            if (held.Count == 0) home = Home();
            held.Add(n);
            Send(new List<Native.INPUT> { MoveTo(g.X, g.Y), Button(n, true) });
        }

        public void Follow(PointF g)
        {
            if (held.Count > 0) Send(new List<Native.INPUT> { MoveTo(g.X, g.Y) });
        }

        public void Release(int n)
        {
            if (!held.Remove(n)) return;
            var batch = new List<Native.INPUT> { Button(n, false) };
            if (held.Count == 0) { batch.Add(MoveTo(home.X, home.Y)); anchor = home; hasAnchor = true; settle.Stop(); settle.Start(); }
            Send(batch);
        }

        public void ReleaseAll()
        {
            foreach (var n in new List<int>(held)) Release(n);
        }

        public void Scroll(PointF g, int wheel, int hwheel)
        {
            var batch = new List<Native.INPUT>();
            Native.POINT h = new Native.POINT();
            bool hop = held.Count == 0;
            if (hop) { h = Home(); batch.Add(MoveTo(g.X, g.Y)); }
            if (wheel != 0) batch.Add(Mouse(Native.WHEEL, 0, 0, unchecked((uint)wheel)));
            if (hwheel != 0) batch.Add(Mouse(Native.HWHEEL, 0, 0, unchecked((uint)hwheel)));
            if (hop) batch.Add(MoveTo(h.X, h.Y));
            Send(batch);
            if (hop) { settle.Stop(); settle.Start(); }
        }
    }

    // ---------------------------------------------------------------- touchpad HID

    struct Contact { public uint Id; public double X, Y; public bool Tip; }

    /// What the gestures drive: the ghost (or a recorder in tests).
    interface ICursor { void Move(double dx, double dy); void Click(int n); void Press(int n); void Release(int n); void Scroll(int wheel, int hwheel); }

    /// Reads Precision Touchpad reports: per-finger X/Y/tip/id, the contact count, the click button.
    class TouchpadReader
    {
        class Finger { public ushort Link; public bool HasX, HasY, HasTip, HasId; }

        readonly IntPtr preparsed;
        readonly List<Finger> fingers = new List<Finger>();
        ushort countLink; bool hasCount;
        ushort buttonLink; bool hasButton;
        public readonly double MmPerX, MmPerY;
        readonly List<Contact> frame = new List<Contact>();
        int expected;
        bool button;
        readonly ushort[] usages = new ushort[64];

        public TouchpadReader(IntPtr device)
        {
            uint size = 0;
            Native.GetRawInputDeviceInfo(device, Native.RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            preparsed = Marshal.AllocHGlobal((int)size);
            Native.GetRawInputDeviceInfo(device, Native.RIDI_PREPARSEDDATA, preparsed, ref size);

            Native.HIDP_CAPS caps;
            Native.HidP_GetCaps(preparsed, out caps);

            var byLink = new Dictionary<ushort, Finger>();
            Func<ushort, Finger> finger = delegate(ushort link)
            {
                Finger f;
                if (!byLink.TryGetValue(link, out f)) { f = new Finger(); f.Link = link; byLink[link] = f; }
                return f;
            };

            double mmx = 0, mmy = 0;
            ushort nv = caps.NumberInputValueCaps;
            var vcaps = new Native.HIDP_VALUE_CAPS[Math.Max((int)nv, 1)];
            Native.HidP_GetValueCaps(0, vcaps, ref nv, preparsed);
            for (int i = 0; i < nv; i++)
            {
                var c = vcaps[i];
                if (c.UsagePage == 0x0D && c.Usage == 0x54) { countLink = c.LinkCollection; hasCount = true; }
                else if (c.UsagePage == 0x0D && c.Usage == 0x51) finger(c.LinkCollection).HasId = true;
                else if (c.UsagePage == 0x01 && c.Usage == 0x30) { finger(c.LinkCollection).HasX = true; if (mmx == 0) mmx = MmPerUnit(c); }
                else if (c.UsagePage == 0x01 && c.Usage == 0x31) { finger(c.LinkCollection).HasY = true; if (mmy == 0) mmy = MmPerUnit(c); }
            }

            ushort nb = caps.NumberInputButtonCaps;
            var bcaps = new Native.HIDP_BUTTON_CAPS[Math.Max((int)nb, 1)];
            Native.HidP_GetButtonCaps(0, bcaps, ref nb, preparsed);
            for (int i = 0; i < nb; i++)
            {
                var c = bcaps[i];
                bool tip = c.UsagePage == 0x0D && (c.IsRange != 0 ? c.Usage <= 0x42 && 0x42 <= c.UsageMax : c.Usage == 0x42);
                if (tip) finger(c.LinkCollection).HasTip = true;
                else if (c.UsagePage == 0x09) { buttonLink = c.LinkCollection; hasButton = true; }
            }

            foreach (var f in byLink.Values)
                if (f.HasX && f.HasY && f.HasTip) fingers.Add(f);
            fingers.Sort(delegate(Finger a, Finger b) { return a.Link.CompareTo(b.Link); });

            MmPerX = mmx > 0 ? mmx : 0.03;
            MmPerY = mmy > 0 ? mmy : MmPerX;
            Log.Write(string.Format("touchpad: {0} finger slots, count={1}, button={2}, {3:0.000}x{4:0.000} mm/unit",
                                    fingers.Count, hasCount, hasButton, MmPerX, MmPerY));
        }

        static double MmPerUnit(Native.HIDP_VALUE_CAPS c)
        {
            int exp = (int)(c.UnitsExp & 0xF);
            if (exp > 7) exp -= 16;
            double phys = c.PhysicalMax - c.PhysicalMin;
            double logical = c.LogicalMax - c.LogicalMin;
            if (logical <= 0) return 0;
            double mm = 0;
            if (phys > 0 && (c.Units & 0xF) == 1) mm = phys * Math.Pow(10, exp) * 10;          // SI linear: cm
            else if (phys > 0 && (c.Units & 0xF) == 3) mm = phys * Math.Pow(10, exp) * 25.4;   // English linear: inch
            if (mm < 20 || mm > 400) mm = 100;                                                  // unknown: guess a laptop pad
            return mm / logical;
        }

        public bool Ready { get { return fingers.Count > 0; } }

        bool Has(ushort page, ushort link, ushort usage, byte[] report)
        {
            uint n = (uint)usages.Length;
            if (Native.HidP_GetUsages(0, page, link, usages, ref n, preparsed, report, (uint)report.Length) != Native.HIDP_STATUS_SUCCESS)
                return false;
            for (int i = 0; i < n; i++) if (usage == 0 || usages[i] == usage) return true;
            return false;
        }

        uint Value(ushort page, ushort link, ushort usage, byte[] report)
        {
            uint v;
            return Native.HidP_GetUsageValue(0, page, link, usage, out v, preparsed, report, (uint)report.Length)
                   == Native.HIDP_STATUS_SUCCESS ? v : 0;
        }

        /// Feed one report; returns true when a whole frame (all contacts) is in.
        public bool Feed(byte[] report, out List<Contact> contacts, out bool clicked)
        {
            contacts = null; clicked = button;
            uint count = hasCount ? Value(0x0D, countLink, 0x54, report) : (uint)fingers.Count;
            if (count > 0)
            {
                expected = (int)count;
                frame.Clear();
                if (hasButton) button = Has(0x09, buttonLink, 0, report);
            }
            foreach (var f in fingers)
            {
                if (frame.Count >= expected) break;
                var c = new Contact();
                c.Tip = Has(0x0D, f.Link, 0x42, report);
                c.X = Value(0x01, f.Link, 0x30, report) * MmPerX;
                c.Y = Value(0x01, f.Link, 0x31, report) * MmPerY;
                c.Id = f.HasId ? Value(0x0D, f.Link, 0x51, report) : f.Link;
                frame.Add(c);
            }
            if (expected > 0 && frame.Count >= expected)
            {
                contacts = new List<Contact>(frame);
                clicked = button;
                expected = 0;
                return true;
            }
            if (count == 0 && expected == 0)     // all fingers up: an empty frame
            {
                if (hasButton) button = Has(0x09, buttonLink, 0, report);
                contacts = new List<Contact>();
                clicked = button;
                return true;
            }
            return false;
        }
    }

    // ---------------------------------------------------------------- gestures

    /// Same gestures as the Linux version: move with acceleration, tap (1/2/3 fingers),
    /// tap-and-drag, tap-tap double click, physical click (2 fingers = right), natural
    /// two-finger scroll.
    class Gestures
    {
        readonly ICursor ghost;
        int lastFingers;
        bool lastButton;
        bool havePos;
        uint trackId;
        double lx, ly;
        int lastTime;
        int touchStart, touchMax;
        double travel;
        int clicked;          // ghost button held by the physical click
        bool dragging;        // tap-and-drag in progress
        public int TapAt;     // a one-finger tap waiting to see if it becomes a drag
        double wheelAcc, hwheelAcc;

        public Gestures(ICursor ghost) { this.ghost = ghost; }

        public void Frame(List<Contact> contacts, bool button)
        {
            int now = Environment.TickCount;
            int fingers = 0;
            Contact track = new Contact();
            bool found = false;
            foreach (var c in contacts)
            {
                if (!c.Tip) continue;
                fingers++;
                if (!found || c.Id < track.Id) { track = c; found = true; }
            }

            if (button != lastButton)
            {
                if (button)
                {
                    if (TapAt != 0) { TapAt = 0; ghost.Click(1); }
                    clicked = fingers >= 3 ? 3 : fingers == 2 ? 2 : 1;
                    ghost.Press(clicked);
                    travel = Feel.TapMm;              // a press is never also a tap
                }
                else if (clicked != 0) { ghost.Release(clicked); clicked = 0; }
            }

            if (fingers > 0 && lastFingers == 0)
            {
                touchStart = now; touchMax = fingers; travel = button ? Feel.TapMm : 0;
                if (TapAt != 0) { TapAt = 0; dragging = true; ghost.Press(1); }
            }
            if (fingers != lastFingers) { havePos = false; touchMax = Math.Max(touchMax, fingers); wheelAcc = hwheelAcc = 0; }
            if (found && havePos && track.Id != trackId) havePos = false;

            if (fingers > 0 && havePos)
            {
                double dx = track.X - lx, dy = track.Y - ly;
                travel += Math.Sqrt(dx * dx + dy * dy);
                if (fingers == 2 && clicked == 0)
                {
                    double k = Feel.NaturalScroll ? 1 : -1;
                    wheelAcc += dy * Feel.WheelPerMm * k;
                    hwheelAcc += -dx * Feel.WheelPerMm * k;
                    int w = (int)wheelAcc, hw = (int)hwheelAcc;
                    wheelAcc -= w; hwheelAcc -= hw;
                    if (w != 0 || hw != 0) ghost.Scroll(w, hw);
                }
                else if (fingers <= 2)
                {
                    double dt = Math.Max(now - lastTime, 4) / 1000.0;
                    double speed = Math.Sqrt(dx * dx + dy * dy) / dt;
                    double gain = Feel.SlowGain + (Feel.FastGain - Feel.SlowGain) * Math.Min(speed / Feel.FastSpeed, 1.0);
                    ghost.Move(dx * gain, dy * gain);
                }
            }

            if (fingers == 0 && lastFingers > 0)
            {
                bool tap = clicked == 0 && now - touchStart < Feel.TapMs && travel < Feel.TapMm;
                if (dragging)
                {
                    dragging = false;
                    ghost.Release(1);
                    if (tap) ghost.Click(1);        // it was tap-tap: a double click
                }
                else if (tap && touchMax == 1) TapAt = now + Feel.TapDragMs;
                else if (tap) ghost.Click(Math.Min(touchMax, 3));
            }

            if (found) { lx = track.X; ly = track.Y; trackId = track.Id; havePos = true; }
            else havePos = false;
            lastFingers = fingers; lastButton = button; lastTime = now;
        }

        public void Tick()
        {
            if (TapAt != 0 && Environment.TickCount - TapAt >= 0) { TapAt = 0; ghost.Click(1); }
        }

        public void Reset()
        {
            if (dragging) { dragging = false; ghost.Release(1); }
            if (clicked != 0) { ghost.Release(clicked); clicked = 0; }
            TapAt = 0; lastFingers = 0; lastButton = false; havePos = false;
        }
    }

    // ---------------------------------------------------------------- windows

    /// A borderless, never-focused, always-on-top window drawn from a bitmap with
    /// per-pixel alpha, so edges are properly smooth. Fully transparent pixels let clicks through.
    class Layered : Form
    {
        public Layered()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        protected virtual int ExtraStyle { get { return 0; } }
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE
                            | Native.WS_EX_TOPMOST | ExtraStyle;
                return cp;
            }
        }

        protected void Blit(Bitmap bmp, int x, int y, float alpha)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(mem, hbmp);
            try
            {
                var dst = new Native.POINT { X = x, Y = y };
                var sz = new Native.SIZE { cx = bmp.Width, cy = bmp.Height };
                var src = new Native.POINT();
                var blend = new Native.BLENDFUNCTION
                {
                    SourceConstantAlpha = (byte)Math.Max(0, Math.Min(255, 255 * alpha)),
                    AlphaFormat = 1     // AC_SRC_ALPHA
                };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref sz, mem, ref src, 0, ref blend, 2);
            }
            finally
            {
                Native.SelectObject(mem, old);
                Native.DeleteObject(hbmp);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public void KeepOnTop()
        {
            if (Visible) Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | 0x2 | Native.SWP_NOACTIVATE);
        }
    }

    // ---------------------------------------------------------------- the ghost

    /// The touchpad's arrow, in the accent colour. Click-through. Rings bloom from the tip
    /// on a click (two for right, three for middle); it fades back after 4 s untouched.
    class Ghost : Layered, ICursor
    {
        readonly Pointer pointer;
        readonly float scale = Native.Scale();
        readonly int size;
        PointF pos;
        Color fill = Look.Accent();
        int lastMove = Environment.TickCount, appearAt;
        float alpha = 1f;
        int bloomStart = -1, bloomRings;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer();

        public Ghost(Pointer pointer)
        {
            this.pointer = pointer;
            size = (int)Math.Ceiling(48 * scale);
            var b = Screen.PrimaryScreen.Bounds;
            pos = new PointF(b.Left + b.Width / 2f, b.Top + b.Height / 2f);
            anim.Interval = 16;
            anim.Tick += delegate { Animate(); };
        }

        protected override int ExtraStyle { get { return Native.WS_EX_TRANSPARENT; } }

        public void Appear()
        {
            fill = Look.Accent();
            alpha = 1f; lastMove = appearAt = Environment.TickCount;
            Show();
            Render();
            anim.Start();
        }

        public void Vanish() { anim.Stop(); Hide(); }

        public new void Move(double dx, double dy)
        {
            var v = SystemInformation.VirtualScreen;
            pos.X = (float)Math.Max(v.Left, Math.Min(v.Right - 1, pos.X + dx));
            pos.Y = (float)Math.Max(v.Top, Math.Min(v.Bottom - 1, pos.Y + dy));
            Wake();
            Render();
            pointer.Follow(pos);
        }

        public new void Click(int n) { pointer.Click(n, pos); Bloom(n); }
        public void Press(int n) { pointer.Press(n, pos); Bloom(n); }
        public void Release(int n) { pointer.Release(n); }
        public new void Scroll(int wheel, int hwheel) { Wake(); pointer.Scroll(pos, wheel, hwheel); }

        void Wake()
        {
            lastMove = Environment.TickCount;
            if (alpha < 1f) { alpha = 1f; Render(); }
            if (!anim.Enabled) anim.Start();
        }

        void Bloom(int rings) { Wake(); bloomStart = Environment.TickCount; bloomRings = rings; }

        void Animate()
        {
            int now = Environment.TickCount;
            bool busy = now - appearAt < 300;
            if (bloomStart >= 0)
            {
                if (now - bloomStart > 380 + 90 * (bloomRings - 1)) bloomStart = -1;
                busy = true;
            }
            float target = now - lastMove > 4000 ? 0.35f : 1f;
            if (Math.Abs(alpha - target) > 0.01f) { alpha += (target - alpha) * 0.06f; busy = true; }
            else alpha = target;
            Render();
            if (!busy) anim.Stop();
        }

        static float OutBack(float k, float s)
        {
            k -= 1;
            return 1 + (s + 1) * k * k * k + s * k * k;
        }

        void Render()
        {
            using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    float c = size / 2f;
                    if (bloomStart >= 0)
                    {
                        int t = Environment.TickCount - bloomStart;
                        for (int i = 0; i < bloomRings; i++)
                        {
                            float k = (t - i * 90) / 380f;
                            if (k < 0 || k > 1) continue;
                            float ease = 1 - (1 - k) * (1 - k) * (1 - k);
                            float r = (2 + 16 * ease) * scale;
                            int a = (int)(230 * (1 - k * k));
                            using (var p = new Pen(Color.FromArgb(a, fill), 1.5f * scale))
                                g.DrawEllipse(p, c - r, c - r, 2 * r, 2 * r);
                        }
                    }
                    // pops in from the tip when it appears
                    float grow = 0.4f + 0.6f * OutBack(Math.Min(1f, (Environment.TickCount - appearAt) / 260f), 2f);
                    Look.DrawArrow(g, scale * grow, c, c, fill, Look.Frame, 1.4f);
                }
                Blit(bmp, (int)pos.X - size / 2, (int)pos.Y - size / 2, alpha);
            }
        }
    }
}
