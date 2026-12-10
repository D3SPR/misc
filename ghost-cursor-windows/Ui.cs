// The windows people see: setup, settings, and the "give the touchpad its own cursor?"
// popup. Drawn by hand to look like Windows 11, following its light/dark mode and accent.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GhostCursor
{
    // ---------------------------------------------------------------- colours and type

    static class Theme
    {
        public static bool Dark;
        public static Color Bg, Card, CardHover, Flyout, Stroke, Text, TextDim, Accent, AccentHover, OnAccent, Danger, Knob;
        public static string Font = "Segoe UI", Display = "Segoe UI Semibold";

        public static void Load()
        {
            object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                                             "AppsUseLightTheme", 1);
            Dark = light is int && (int)light == 0;
            if (Dark)
            {
                Bg = Hex(0x202020); Card = Hex(0x2b2b2b); CardHover = Hex(0x323232); Flyout = Hex(0x2c2c2c);
                Stroke = Hex(0x1d1d1d); Text = Hex(0xffffff); TextDim = Hex(0xc5c5c5); OnAccent = Hex(0x000000);
                Danger = Hex(0xff99a4); Knob = Hex(0xcfcfcf);
                Accent = Palette(1, Hex(0x4cc2ff));      // the lighter accent Windows uses on dark
                AccentHover = Palette(2, Hex(0x99ebff));
            }
            else
            {
                Bg = Hex(0xf3f3f3); Card = Hex(0xfbfbfb); CardHover = Hex(0xf6f6f6); Flyout = Hex(0xf9f9f9);
                Stroke = Hex(0xe0e0e0); Text = Hex(0x1b1b1b); TextDim = Hex(0x5d5d5d); OnAccent = Hex(0xffffff);
                Danger = Hex(0xc42b1c); Knob = Hex(0x5d5d5d);
                Accent = Palette(4, Hex(0x005fb8));      // the darker accent Windows uses on light
                AccentHover = Palette(3, Hex(0x0067c0));
            }
            Font = Pick("Segoe UI Variable Text", "Segoe UI");
            Display = Pick("Segoe UI Variable Display Semibold", "Segoe UI Variable Display Semib", "Segoe UI Semibold", "Segoe UI");
        }

        static Color Hex(int rgb) { return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        /// One of the eight shades in the user's accent palette (0 lightest .. 6 darkest).
        static Color Palette(int index, Color fallback)
        {
            try
            {
                var pal = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent",
                                            "AccentPalette", null) as byte[];
                if (pal != null && pal.Length >= 4 * index + 3) return Color.FromArgb(pal[4 * index], pal[4 * index + 1], pal[4 * index + 2]);
            }
            catch (Exception) { }
            return fallback;
        }

        static string Pick(params string[] names)
        {
            foreach (var name in names)
                using (var f = new Font(name, 10f))
                    if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return name;
            return names[names.Length - 1];
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float radius, Color fill, Color stroke)
        {
            using (var path = Round(r, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (stroke != Color.Empty) using (var p = new Pen(stroke, 1f)) g.DrawPath(p, path);
            }
        }
    }

    static class Look
    {
        public static readonly Color Frame = Color.FromArgb(0x0b, 0x0c, 0x0b);
        static readonly Color Grey = Color.FromArgb(0x8a, 0x8a, 0x8a);

        /// The ghost's colour: a light tint of the accent, so it reads on anything.
        public static Color Accent()
        {
            try
            {
                var pal = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent",
                                            "AccentPalette", null) as byte[];
                if (pal != null && pal.Length >= 8) return Color.FromArgb(pal[4], pal[5], pal[6]);
            }
            catch (Exception) { }
            return Color.FromArgb(0x99, 0xeb, 0xff);
        }

        public static PointF[] Arrow(float s, float ox, float oy)
        {
            float[] xy = { 0, 0, 0, 18, 4.6f, 13.8f, 7.6f, 20.6f, 10.6f, 19.3f, 7.7f, 12.7f, 13.6f, 12.7f };
            var pts = new PointF[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(ox + xy[2 * i] * s, oy + xy[2 * i + 1] * s);
            return pts;
        }

        public static void DrawArrow(Graphics g, float s, float ox, float oy, Color fill, Color edge, float edgeWidth)
        {
            var pts = Arrow(s, ox, oy);
            using (var b = new SolidBrush(fill)) g.FillPolygon(b, pts);
            using (var p = new Pen(edge, edgeWidth * s)) { p.LineJoin = LineJoin.Round; g.DrawPolygon(p, pts); }
        }

        /// The logo: your cursor, and one more. Fits a size x size box.
        public static void DrawLogo(Graphics g, float x, float y, float size)
        {
            float s = size / 26f;
            DrawArrow(g, s, x + 1.5f * s, y + 1 * s, Grey, Frame, 1.2f);
            DrawArrow(g, s, x + 9.5f * s, y + 5 * s, Theme.Accent, Frame, 1.2f);
        }

        public static Icon MakeIcon(int px)
        {
            using (var bmp = new Bitmap(px, px))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    DrawLogo(g, 0, 0, px);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        public static Icon TrayIcon() { return MakeIcon(Math.Max(16, SystemInformation.SmallIconSize.Width)); }
    }

    static class Dialogs
    {
        public static bool ConfirmUninstall(IWin32Window owner)
        {
            return MessageBox.Show(owner, "Remove Ghost Cursor from this PC? Your touchpad goes back to working the normal way.",
                                   "Uninstall Ghost Cursor", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                                   MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        public static void Removed(IWin32Window owner)
        {
            MessageBox.Show(owner, "Ghost Cursor is uninstalled.", "Ghost Cursor", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // ---------------------------------------------------------------- hand-drawn windows

    /// A normal window (title bar, close button) whose content is drawn to match Windows 11
    /// settings pages: cards, toggle switches, accent buttons.
    abstract class Page : Form
    {
        protected readonly float s = Native.Scale();
        protected Font Body, Small, Strong, Title;
        class Hit { public RectangleF R; public string Id; public Action Click; }
        readonly List<Hit> hits = new List<Hit>();
        protected string Hover;
        readonly Dictionary<string, float> knobs = new Dictionary<string, float>();
        readonly Timer anim = new Timer { Interval = 15 };
        readonly UserPreferenceChangedEventHandler themeChanged;

        protected Page(int width)
        {
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            KeyPreview = true;
            Text = "Ghost Cursor";
            Icon = Look.MakeIcon(32);
            ClientSize = new Size((int)(width * s), (int)(200 * s));
            MakeFonts();
            anim.Tick += delegate { Invalidate(); };
            themeChanged = delegate
            {
                Theme.Load();
                MakeFonts();
                ApplyTitleBar();
                Invalidate();
            };
            SystemEvents.UserPreferenceChanged += themeChanged;
        }

        void MakeFonts()
        {
            Body = new Font(Theme.Font, 14f * s, GraphicsUnit.Pixel);
            Small = new Font(Theme.Font, 12f * s, GraphicsUnit.Pixel);
            Strong = new Font(Theme.Display, 14f * s, GraphicsUnit.Pixel);
            Title = new Font(Theme.Display, 22f * s, GraphicsUnit.Pixel);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { SystemEvents.UserPreferenceChanged -= themeChanged; anim.Dispose(); }
            base.Dispose(disposing);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTitleBar();
        }

        protected override void OnLoad(EventArgs e)
        {
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                float h = Draw(g, ClientSize.Width);
                hits.Clear();
                ClientSize = new Size(ClientSize.Width, (int)Math.Ceiling(h));
            }
            CenterToScreen();
            base.OnLoad(e);
        }

        void ApplyTitleBar()
        {
            BackColor = Theme.Bg;
            int dark = Theme.Dark ? 1 : 0;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); }     // dark title bar to match
            catch (DllNotFoundException) { }
        }

        /// Draw everything top-down, registering clickable areas; return the height used.
        protected abstract float Draw(Graphics g, float width);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Bg);
            hits.Clear();
            bool moving = false;
            float h = Draw(g, ClientSize.Width);
            foreach (var k in knobs) if (k.Value > 0.001f && k.Value < 0.999f) moving = true;
            if (moving) anim.Start(); else anim.Stop();
            int want = (int)Math.Ceiling(h);
            if (want != ClientSize.Height) ClientSize = new Size(ClientSize.Width, want);
        }

        protected void Clickable(RectangleF r, string id, Action click) { hits.Add(new Hit { R = r, Id = id, Click = click }); }

        Hit At(Point p)
        {
            for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(p)) return hits[i];
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var h = At(e.Location);
            string id = h != null ? h.Id : null;
            if (id != Hover) { Hover = id; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { if (Hover != null) { Hover = null; Invalidate(); } }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var h = At(e.Location);
            if (h != null) { h.Click(); if (!IsDisposed) Invalidate(); }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
            base.OnKeyDown(e);
        }

        // ------------------------------------------------ pieces

        protected float Words(Graphics g, string text, Font font, Color color, float x, float y, float width)
        {
            var size = g.MeasureString(text, font, (int)width);
            using (var b = new SolidBrush(color)) g.DrawString(text, font, b, new RectangleF(x, y, width, size.Height + 2));
            return size.Height;
        }

        /// A settings row: a card with a title, an optional line under it, and a switch at the right.
        /// The whole row toggles.
        protected float Row(Graphics g, float x, float y, float w, string id, string title, string detail, bool on, Action toggle)
        {
            float h = (detail != null ? 66 : 52) * s;
            var r = new RectangleF(x, y, w, h);
            Theme.Fill(g, r, 6 * s, Hover == id ? Theme.CardHover : Theme.Card, Theme.Stroke);
            float tx = x + 16 * s, tw = w - 90 * s;
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter })
            {
                using (var b = new SolidBrush(Theme.Text))
                    g.DrawString(title, Body, b, new RectangleF(tx, y + (detail != null ? 13 : 16) * s, tw, 20 * s), fmt);
                if (detail != null)
                    using (var b = new SolidBrush(Theme.TextDim))
                        g.DrawString(detail, Small, b, new RectangleF(tx, y + 35 * s, tw, 18 * s), fmt);
            }
            Switch(g, x + w - 56 * s, y + h / 2 - 10 * s, id, on);
            Clickable(r, id, toggle);
            return h;
        }

        /// The Windows 11 toggle switch; the knob slides.
        void Switch(Graphics g, float x, float y, string id, bool on)
        {
            float k;
            if (!knobs.TryGetValue(id, out k)) k = on ? 1 : 0;
            k += ((on ? 1f : 0f) - k) * 0.35f;
            if (Math.Abs(k - (on ? 1 : 0)) < 0.01f) k = on ? 1 : 0;
            knobs[id] = k;

            var r = new RectangleF(x, y, 40 * s, 20 * s);
            bool hot = Hover == id;
            if (on) Theme.Fill(g, r, 10 * s, hot ? Theme.AccentHover : Theme.Accent, Color.Empty);
            else
            {
                using (var path = Theme.Round(new RectangleF(x + 0.5f, y + 0.5f, r.Width - 1, r.Height - 1), 10 * s))
                using (var p = new Pen(Theme.Knob, 1f)) g.DrawPath(p, path);
            }
            float d = (hot ? 14 : 12) * s, cx = x + 10 * s + k * 20 * s, cy = y + 10 * s;
            using (var b = new SolidBrush(on ? Theme.OnAccent : Theme.Knob)) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
        }

        protected void Button(Graphics g, RectangleF r, string id, string text, bool primary, Action click)
        {
            bool hot = Hover == id;
            if (primary) Theme.Fill(g, r, 4 * s, hot ? Theme.AccentHover : Theme.Accent, Color.Empty);
            else Theme.Fill(g, r, 4 * s, hot ? Theme.CardHover : Theme.Card, Theme.Dark ? Color.FromArgb(0x3a, 0x3a, 0x3a) : Theme.Stroke);
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var b = new SolidBrush(primary ? Theme.OnAccent : Theme.Text))
                g.DrawString(text, Body, b, r, fmt);
            Clickable(r, id, click);
        }
    }

    // ---------------------------------------------------------------- setup

    /// What you see when you double-click the downloaded exe: one Install button.
    class SetupForm : Page
    {
        bool busy;

        public SetupForm() : base(460) { MinimizeBox = false; }

        protected override float Draw(Graphics g, float w)
        {
            float pad = 28 * s, y = pad, tw = w - 2 * pad;
            Look.DrawLogo(g, pad, y, 44 * s);
            y += 60 * s;
            y += Words(g, "Ghost Cursor", Title, Theme.Text, pad, y, tw) + 8 * s;
            y += Words(g, "Your touchpad gets its own cursor while a mouse is plugged in, so you can use both at once.",
                       Body, Theme.Text, pad, y, tw) + 12 * s;
            string note = Install.Installed
                ? "It's already installed. Installing again updates it and keeps your settings."
                : "Installs for your account only. No admin needed. You can remove it any time from Settings > Apps.";
            y += Words(g, note, Small, Theme.TextDim, pad, y, tw) + pad;

            // footer band with the buttons, like a Windows 11 dialog
            float fh = 80 * s;
            using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(0x1c, 0x1c, 0x1c) : Color.FromArgb(0xe9, 0xe9, 0xe9)))
                g.FillRectangle(b, 0, y, w, fh);
            float bw = 120 * s, bh = 32 * s, by = y + (fh - bh) / 2;
            Button(g, new RectangleF(w - pad - bw, by, bw, bh), "cancel", "Cancel", false, Close);
            Button(g, new RectangleF(w - pad - 2 * bw - 8 * s, by, bw, bh), "install", busy ? "Installing…" : "Install", true, DoInstall);
            return y + fh;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) DoInstall();
            base.OnKeyDown(e);
        }

        void DoInstall()
        {
            if (busy) return;
            busy = true;
            Refresh();
            Cursor = Cursors.WaitCursor;
            try
            {
                Install.Run();
                Process.Start(Install.Exe, "/welcome");
                Close();
            }
            catch (Exception e)
            {
                busy = false;
                Cursor = Cursors.Default;
                MessageBox.Show(this, "Ghost Cursor couldn't be installed. " + e.Message, "Ghost Cursor",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Invalidate();
            }
        }
    }

    // ---------------------------------------------------------------- settings

    /// Opened from the tray icon or the Start menu. Closing it leaves the app running in the tray.
    class SettingsForm : Page
    {
        readonly Engine engine;

        public SettingsForm(Engine engine) : base(480)
        {
            this.engine = engine;
            Action changed = delegate { if (!IsDisposed) Invalidate(); };
            engine.Changed += changed;
            FormClosed += delegate { engine.Changed -= changed; };
        }

        protected override float Draw(Graphics g, float w)
        {
            float pad = 24 * s, y = 22 * s, cw = w - 2 * pad;

            Look.DrawLogo(g, pad, y + 2 * s, 30 * s);
            Words(g, "Ghost Cursor", Title, Theme.Text, pad + 42 * s, y + 1 * s, cw);
            y += 54 * s;

            string status;
            if (engine.Paused) status = "Off";
            else if (!engine.HasTouchpad) status = "No precision touchpad found on this PC";
            else if (engine.Active) status = "On: " + engine.ActiveMouse + " is plugged in";
            else status = "Waiting for a mouse you've turned on below";
            y += Row(g, pad, y, cw, "master", "Touchpad cursor", status, !engine.Paused,
                     delegate { engine.SetPaused(!engine.Paused); }) + 22 * s;

            y += Words(g, "Mice", Strong, Theme.Text, pad, y, cw) + 2 * s;
            y += Words(g, "Turn a mouse on and the touchpad gets its own cursor while that mouse is plugged in.",
                       Small, Theme.TextDim, pad, y, cw) + 8 * s;
            var mice = engine.Mice();
            if (mice.Count == 0)
            {
                var r = new RectangleF(pad, y, cw, 52 * s);
                Theme.Fill(g, r, 6 * s, Theme.Card, Theme.Stroke);
                Words(g, "Plug in a mouse and it shows up here.", Body, Theme.TextDim, pad + 16 * s, y + 16 * s, cw - 32 * s);
                y += r.Height + 4 * s;
            }
            foreach (var m in mice)
            {
                var row = m;
                y += Row(g, pad, y, cw, "mouse:" + row.Key, row.Name, row.Plugged ? "Plugged in" : "Not plugged in",
                         row.Yes, delegate { engine.SetYes(row.Key, !row.Yes); }) + 4 * s;
            }
            y += 18 * s;

            y += Row(g, pad, y, cw, "autostart", "Start with Windows", "Waits quietly in the tray", Install.Autostart,
                     delegate { Install.Autostart = !Install.Autostart; }) + 22 * s;

            // uninstall link, version
            using (var f = new Font(Body, Hover == "uninstall" ? FontStyle.Underline : FontStyle.Regular))
            {
                var size = g.MeasureString("Uninstall", f);
                using (var b = new SolidBrush(Theme.Danger)) g.DrawString("Uninstall", f, b, pad, y);
                Clickable(new RectangleF(pad, y, size.Width, size.Height), "uninstall", engine.Uninstall);
                string v = "Version " + Install.Version;
                var vs = g.MeasureString(v, Small);
                using (var b = new SolidBrush(Theme.TextDim)) g.DrawString(v, Small, b, w - pad - vs.Width, y + 2 * s);
                y += size.Height;
            }
            return y + pad;
        }
    }

    // ---------------------------------------------------------------- the question

    /// "Logitech G305 / Give the touchpad its own cursor?  [No] [Yes]": a card that drops in
    /// at the top of the screen, never takes focus, and has an accent line running out with
    /// the time left. Ignore it and it goes away without remembering anything.
    class Ask : Layered
    {
        public event Action<string, string> Answered;     // key, "yes" | "no" | "skip"
        readonly Queue<KeyValuePair<string, string>> queue = new Queue<KeyValuePair<string, string>>();
        string key, title;
        int shownAt, leftAt = -1;
        string leaving;                                    // verdict being sent while it fades out
        readonly float s = Native.Scale();
        Font nameFont, askFont, buttonFont;
        RectangleF noBox, yesBox;
        int hover;                                         // 0 none, 1 no, 2 yes
        int x0, y0;
        readonly Timer tick = new Timer();
        const string AskText = "Give the touchpad its own cursor?";

        public Ask()
        {
            tick.Interval = 16;
            tick.Tick += delegate { Step(); };
        }

        public void Enqueue(string k, string name)
        {
            if (k == key) return;
            foreach (var item in queue) if (item.Key == k) return;
            queue.Enqueue(new KeyValuePair<string, string>(k, name));
            if (key == null && leaving == null) Next();
        }

        public void Cancel(string k)
        {
            var keep = new List<KeyValuePair<string, string>>();
            foreach (var item in queue) if (item.Key != k) keep.Add(item);
            queue.Clear();
            foreach (var item in keep) queue.Enqueue(item);
            if (k == key && leaving == null) { leaving = ""; leftAt = Environment.TickCount; }
        }

        void Next()
        {
            leaving = null; leftAt = -1;
            if (queue.Count == 0) { key = null; tick.Stop(); Hide(); return; }
            var item = queue.Dequeue();
            key = item.Key; title = item.Value;
            Measure();
            shownAt = Environment.TickCount;
            hover = 0;
            if (!Visible) Show();
            KeepOnTop();
            tick.Start();
            Render();
        }

        void Reply(string verdict)
        {
            if (key == null || leaving != null) return;
            leaving = verdict;
            leftAt = Environment.TickCount;
        }

        void Step()
        {
            if (key == null) return;
            int now = Environment.TickCount;
            if (leaving == null && now - shownAt >= Feel.AskTimeoutMs) Reply("skip");
            if (leaving != null && now - leftAt >= 160)
            {
                string k = key, verdict = leaving;
                key = null;
                if (verdict != "" && Answered != null) Answered(k, verdict);
                Next();
                return;
            }
            Render();
        }

        void Measure()
        {
            nameFont = new Font(Theme.Display, 14f * s, GraphicsUnit.Pixel);
            askFont = new Font(Theme.Font, 12f * s, GraphicsUnit.Pixel);
            buttonFont = new Font(Theme.Font, 13f * s, GraphicsUnit.Pixel);
            float textW;
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
                textW = Math.Max(Math.Min(g.MeasureString(title, nameFont).Width, 260 * s), g.MeasureString(AskText, askFont).Width);
            float pad = 16 * s, logo = 28 * s, bw = 64 * s, bh = 30 * s, gap = 8 * s;
            int w = (int)(pad + logo + 12 * s + textW + 20 * s + bw + gap + bw + pad);
            int h = (int)(64 * s);
            var work = Screen.PrimaryScreen.WorkingArea;
            x0 = work.Left + (work.Width - w) / 2;
            y0 = work.Top + (int)(12 * s);
            Size = new Size(w, h);
            float ty = (h - bh) / 2;
            yesBox = new RectangleF(w - pad - bw, ty, bw, bh);
            noBox = new RectangleF(yesBox.X - gap - bw, ty, bw, bh);
        }

        static float OutBack(float k, float sh)
        {
            k -= 1;
            return 1 + (sh + 1) * k * k * k + sh * k * k;
        }

        void Render()
        {
            int now = Environment.TickCount;
            float drop = -16 * s * (1 - OutBack(Math.Min(1f, (now - shownAt) / 460f), 1.15f));
            float alpha = Math.Min(1f, (now - shownAt) / 160f);
            if (leaving != null) alpha = Math.Max(0f, 1f - (now - leftAt) / 160f);

            int w = Width, h = Height;
            using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    DrawCard(g, w, h, now);
                }
                Blit(bmp, x0, y0 + (int)drop, alpha);
            }
        }

        void DrawCard(Graphics g, int w, int h, int now)
        {
            float radius = 8 * s;
            Theme.Fill(g, new RectangleF(0.5f, 0.5f, w - 1, h - 1), radius, Theme.Flyout,
                       Theme.Dark ? Color.FromArgb(0x45, 0x45, 0x45) : Color.FromArgb(0xd0, 0xd0, 0xd0));

            float pad = 16 * s, x = pad;
            Look.DrawLogo(g, x, (h - 28 * s) / 2, 28 * s);
            x += 40 * s;
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter })
            {
                float tw = noBox.X - 20 * s - x;
                using (var b = new SolidBrush(Theme.Text))
                    g.DrawString(title, nameFont, b, new RectangleF(x, 12 * s, tw, 20 * s), fmt);
                using (var b = new SolidBrush(Theme.TextDim))
                    g.DrawString(AskText, askFont, b, new RectangleF(x, 34 * s, tw, 18 * s), fmt);
            }

            DrawButton(g, noBox, "No", false, hover == 1);
            DrawButton(g, yesBox, "Yes", true, hover == 2);

            // time left
            float left = 1f - Math.Min(1f, (now - shownAt) / (float)Feel.AskTimeoutMs);
            if (left > 0)
                using (var p = new Pen(Theme.Accent, 2f * s))
                    g.DrawLine(p, radius, h - 1.5f * s, radius + (w - 2 * radius) * left, h - 1.5f * s);
        }

        void DrawButton(Graphics g, RectangleF r, string text, bool primary, bool hot)
        {
            if (primary) Theme.Fill(g, r, 4 * s, hot ? Theme.AccentHover : Theme.Accent, Color.Empty);
            else Theme.Fill(g, r, 4 * s, hot ? Theme.CardHover : Theme.Card, Theme.Dark ? Color.FromArgb(0x3a, 0x3a, 0x3a) : Theme.Stroke);
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var b = new SolidBrush(primary ? Theme.OnAccent : Theme.Text))
                g.DrawString(text, buttonFont, b, r, fmt);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = yesBox.Contains(e.Location) ? 2 : noBox.Contains(e.Location) ? 1 : 0;
            if (h != hover) { hover = h; Render(); }
        }

        protected override void OnMouseLeave(EventArgs e) { if (hover != 0) { hover = 0; Render(); } }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (yesBox.Contains(e.Location)) Reply("yes");
            else if (noBox.Contains(e.Location)) Reply("no");
        }
    }
}
