// PUPPYTOOL-Studios.cs - Appearance wave two (C# 5): colour picker, sounds, cursors, icons, lock screen, look schedule.
// Everything uses documented Windows settings in the user's own registry hive (HKCU) or Windows' own APIs. The few settings that
// live in HKLM (startup sound, sign-in blur, per-drive icons) are written by an elevated reg.exe that Windows asks the user to allow.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Elevated
{
    // runs the given cmd lines in one elevated cmd.exe after a Windows permission prompt; returns "" on success
    public static string Run(params string[] lines)
    {
        try
        {
            string bat = Path.Combine(Path.GetTempPath(), "cuteos-admin-" + Guid.NewGuid().ToString("N") + ".cmd");
            StringBuilder sb = new StringBuilder("@echo off\r\n");
            foreach (string a in lines) sb.Append(a + "\r\n");
            File.WriteAllText(bat, sb.ToString());
            ProcessStartInfo i = new ProcessStartInfo("cmd.exe", "/c \"" + bat + "\""); i.Verb = "runas"; i.UseShellExecute = true; i.WindowStyle = ProcessWindowStyle.Hidden;
            using (Process p = Process.Start(i)) { p.WaitForExit(120000); }
            try { File.Delete(bat); } catch { }
            return "";
        }
        catch (Exception e) { return e.Message.Contains("canceled") ? "You cancelled the Windows permission prompt." : e.Message; }
    }
    // reg.exe arguments (a percent sign is kept literally)
    public static string Reg(params string[] argLines)
    {
        string[] l = new string[argLines.Length]; for (int i = 0; i < l.Length; i++) l[i] = "reg.exe " + argLines[i].Replace("%", "%%") + " >nul 2>&1";
        return Run(l);
    }
}

static class Win
{
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SystemParametersInfo(uint a, uint b, IntPtr c, uint d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadCursorFromFile(string file);
    [DllImport("user32.dll")] public static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("user32.dll")] public static extern bool DestroyCursor(IntPtr h);
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(int evt, int flags, IntPtr a, IntPtr b);
    public static void RefreshIcons() { try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { } }
    public static void RefreshCursors() { try { SystemParametersInfo(0x57, 0, IntPtr.Zero, 3); } catch { } }
}

// =====================================================================  colour picker (A16)
sealed class ScreenPicker : Form
{
    readonly Bitmap shot; readonly Rectangle vs; Point cur; public Color Picked; public bool Chosen;
    public ScreenPicker()
    {
        vs = SystemInformation.VirtualScreen;
        shot = new Bitmap(vs.Width, vs.Height);
        using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(vs.Location, Point.Empty, vs.Size);
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Bounds = vs; TopMost = true; ShowInTaskbar = false; Cursor = Cursors.Cross; DoubleBuffered = true;
        KeyPreview = true; KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        MouseMove += delegate(object s, MouseEventArgs e) { cur = e.Location; Invalidate(); };
        MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left && cur.X >= 0 && cur.X < shot.Width && cur.Y >= 0 && cur.Y < shot.Height) { Picked = shot.GetPixel(cur.X, cur.Y); Chosen = true; } Close(); };
        FormClosed += delegate { shot.Dispose(); };
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.DrawImageUnscaled(shot, 0, 0);
        if (cur.X < 0 || cur.X >= shot.Width || cur.Y < 0 || cur.Y >= shot.Height) return;
        int n = 13, z = 11, box = n * z, x = cur.X + 24, y = cur.Y + 24;
        if (x + box + 4 > Width) x = cur.X - box - 24; if (y + box + 44 > Height) y = cur.Y - box - 60;
        g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(shot, new Rectangle(x, y, box, box), new Rectangle(cur.X - n / 2, cur.Y - n / 2, n, n), GraphicsUnit.Pixel);
        using (Pen p = new Pen(Color.White, 2f)) g.DrawRectangle(p, x, y, box, box);
        using (Pen p = new Pen(Color.Black, 1f)) g.DrawRectangle(p, x + n / 2 * z, y + n / 2 * z, z, z);
        Color c = shot.GetPixel(cur.X, cur.Y);
        using (SolidBrush b = new SolidBrush(Color.FromArgb(230, 12, 11, 16))) g.FillRectangle(b, x, y + box + 2, box, 30);
        using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, x + 4, y + box + 6, 22, 22);
        using (Font f = new Font("Segoe UI", 10f)) g.DrawString(Look.Hex(c) + "   click to pick, Esc to cancel", f, Brushes.White, x + 32, y + box + 8);
    }
}

static class Contrast
{
    static double Lin(double v) { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
    static double Lum(Color c) { return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B); }
    public static double Ratio(Color a, Color b) { double x = Lum(a), y = Lum(b); double hi = Math.Max(x, y), lo = Math.Min(x, y); return (hi + 0.05) / (lo + 0.05); }
}

class PalettePage : Panel
{
    readonly FlowPage flow = new FlowPage(); readonly List<string> palette = new List<string>(); int sel = -1;
    readonly PInput hex, fg, bg; readonly Label result = LookUi.Note(""); readonly Panel swatches = new Panel(); readonly SampleBox sample = new SampleBox();
    static string File_ { get { return Path.Combine(CuteIni.Dir, "palette.txt"); } }
    sealed class SampleBox : Control
    {
        public Color Fg = Color.White, Bg = Color.Black; public string Info = "";
        public SampleBox() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (GraphicsPath p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10f)) { using (SolidBrush b = new SolidBrush(Bg)) g.FillPath(b, p); using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p); }
            using (Font f = new Font("Segoe UI", 15f, FontStyle.Bold)) g.DrawString("Sample heading", f, new SolidBrush(Fg), 16, 10);
            using (Font f = new Font("Segoe UI", 10f)) g.DrawString("Body text sits on this background. " + Info, f, new SolidBrush(Fg), 16, 46);
        }
    }
    public PalettePage(Hud hud)
    {
        BackColor = Theme.Bg; Controls.Add(flow);
        try { if (File.Exists(File_)) foreach (string l in File.ReadAllLines(File_)) { Color c; if (Look.TryColor(l.Trim().ToUpperInvariant(), out c)) palette.Add(Look.Hex(c)); } } catch { }
        FlowCard pc = flow.Card("Pick from the screen");
        hex = new PInput(null, "", 0, 0, 100, 38, false); hex.Cue = "#RRGGBB";
        pc.Add(46, Shell.Button("Pick a colour on screen", true, delegate { PickScreen(); }), hex, Shell.Button("Add to palette", false, delegate { AddHex(); }));
        pc.Add(30, LookUi.Note("The picker takes a snapshot of your screen and lets you click a pixel. It never reads or touches any program."));
        FlowCard pal = flow.Card("Palette");
        swatches.BackColor = Theme.Card; swatches.Paint += PaintSwatches; swatches.MouseUp += SwatchClick; swatches.Cursor = Cursors.Hand;
        pal.Add(120, swatches);
        pal.Add(46, Shell.Button("Use as accent", false, delegate { Use("accent.color"); }), Shell.Button("Use as title bar", false, delegate { Use("theme.caption"); }), Shell.Button("Use as border", false, delegate { Use("theme.border"); }));
        pal.Add(46, Shell.Button("Use as title text", false, delegate { Use("theme.text"); }), Shell.Button("Use as Explorer pane", false, delegate { Use("theme.explorer_bg_color"); }), Shell.Button("Remove from palette", false, delegate { Remove(); }));
        pal.Add(30, LookUi.Note("\"Use as\" fills the colour on the Appearance pages. Nothing changes in Windows until you press Apply there."));
        FlowCard cc = flow.Card("Contrast check");
        fg = new PInput(null, "#FFF1D9", 0, 0, 100, 38, false); fg.Cue = "Text #RRGGBB"; bg = new PInput(null, "#160F11", 0, 0, 100, 38, false); bg.Cue = "Background #RRGGBB";
        fg.Box.TextChanged += delegate { Check(); }; bg.Box.TextChanged += delegate { Check(); };
        cc.Add(44, fg, bg, Shell.Button("Use the selected swatch as text", false, delegate { if (sel >= 0) fg.Text = palette[sel]; }));
        cc.Add(44, Shell.Button("Use the selected swatch as background", false, delegate { if (sel >= 0) bg.Text = palette[sel]; }), Shell.Button("Swap", false, delegate { string t = fg.Text; fg.Text = bg.Text; bg.Text = t; }));
        cc.Add(78, sample); cc.Add(30, result);
        flow.Relayout(); Check();
    }
    void PickScreen()
    {
        Form f = FindForm(); if (f != null) f.Opacity = 0; Application.DoEvents(); Thread.Sleep(200);
        ScreenPicker sp = new ScreenPicker(); sp.ShowDialog(); if (f != null) f.Opacity = 1;
        if (sp.Chosen) { hex.Text = Look.Hex(sp.Picked); Add(Look.Hex(sp.Picked)); }
    }
    void AddHex() { Color c; if (Look.TryColor(hex.Text.Trim().ToUpperInvariant(), out c)) Add(Look.Hex(c)); else result.Text = "Type a colour like #FF796D first."; }
    void Add(string h) { if (!palette.Contains(h)) palette.Add(h); if (palette.Count > 24) palette.RemoveAt(0); sel = palette.IndexOf(h); Save(); swatches.Invalidate(); }
    void Remove() { if (sel >= 0 && sel < palette.Count) { palette.RemoveAt(sel); sel = -1; Save(); swatches.Invalidate(); } }
    void Save() { try { Directory.CreateDirectory(CuteIni.Dir); File.WriteAllLines(File_, palette.ToArray()); } catch { } }
    void Use(string key) { if (sel < 0 || sel >= palette.Count) { result.Text = "Select a colour in the palette first."; return; } Look.Set(key, palette[sel]); result.Text = palette[sel] + " is set for " + key.Substring(key.IndexOf('.') + 1) + " on the Appearance pages (not applied yet)."; }
    Rectangle Cell(int i) { int s = Shell.S(44), g = Shell.S(8); int cols = Math.Max(1, (swatches.Width - g) / (s + g)); return new Rectangle(g + (i % cols) * (s + g), g + (i / cols) * (s + g), s, s); }
    void PaintSwatches(object sd, PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        if (palette.Count == 0) { using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString("Pick a colour to start a palette.", Font, new SolidBrush(Theme.Muted), swatches.ClientRectangle, sf); return; }
        for (int i = 0; i < palette.Count; i++)
        {
            Color c; Look.TryColor(palette[i], out c); Rectangle r = Cell(i);
            using (GraphicsPath p = Theme.Round(r, 8f)) { using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p); using (Pen pen = new Pen(i == sel ? Theme.Accent : Theme.Line, i == sel ? 2.5f : 1f)) g.DrawPath(pen, p); }
        }
        if (sel >= 0 && sel < palette.Count) using (Font f = new Font("Segoe UI", 9f)) g.DrawString(palette[sel], f, new SolidBrush(Theme.Muted), Shell.S(8), swatches.Height - Shell.S(24));
    }
    void SwatchClick(object s, MouseEventArgs e) { for (int i = 0; i < palette.Count; i++) if (Cell(i).Contains(e.Location)) { sel = i; hex.Text = palette[i]; swatches.Invalidate(); return; } }
    void Check()
    {
        Color a, b; if (!Look.TryColor(fg.Text.Trim().ToUpperInvariant(), out a) || !Look.TryColor(bg.Text.Trim().ToUpperInvariant(), out b)) { result.Text = "Enter two colours like #FFF1D9."; return; }
        double r = Contrast.Ratio(a, b); sample.Fg = a; sample.Bg = b; sample.Info = r.ToString("0.0") + " : 1"; sample.Invalidate();
        result.Text = "Contrast " + r.ToString("0.0") + " : 1.  Body text " + (r >= 7 ? "passes AAA" : r >= 4.5 ? "passes AA" : "fails AA (needs 4.5)") + "; large text " + (r >= 4.5 ? "passes AAA" : r >= 3 ? "passes AA" : "fails (needs 3)") + ".";
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); flow.SetBounds(0, 0, Width, Height); }
}

// =====================================================================  sound studio (A10)
sealed class SoundEvent { public string Label, Key; public SoundEvent(string l, string k) { Label = l; Key = k; } }
static class SoundCore
{
    public static readonly SoundEvent[] Events = new SoundEvent[] {
        new SoundEvent("Default beep", @".Default\.Default"), new SoundEvent("Asterisk", @".Default\SystemAsterisk"), new SoundEvent("Exclamation", @".Default\SystemExclamation"),
        new SoundEvent("Critical stop", @".Default\SystemHand"), new SoundEvent("Question", @".Default\SystemQuestion"), new SoundEvent("Notification", @".Default\Notification.Default"),
        new SoundEvent("Mail", @".Default\MailBeep"), new SoundEvent("Reminder", @".Default\Notification.Reminder"), new SoundEvent("Instant message", @".Default\Notification.IM"),
        new SoundEvent("Text message", @".Default\Notification.SMS"), new SoundEvent("Device connect", @".Default\DeviceConnect"), new SoundEvent("Device disconnect", @".Default\DeviceDisconnect"),
        new SoundEvent("Device failed", @".Default\DeviceFail"), new SoundEvent("Low battery", @".Default\LowBatteryAlarm"), new SoundEvent("Critical battery", @".Default\CriticalBatteryAlarm"),
        new SoundEvent("Windows logon", @".Default\WindowsLogon"), new SoundEvent("Windows logoff", @".Default\WindowsLogoff"), new SoundEvent("Windows unlock", @".Default\WindowsUnlock"),
        new SoundEvent("Close program", @".Default\Close"), new SoundEvent("Open program", @".Default\Open"), new SoundEvent("Minimise", @".Default\Minimize"), new SoundEvent("Maximise", @".Default\Maximize"),
        new SoundEvent("Restore up", @".Default\RestoreUp"), new SoundEvent("Restore down", @".Default\RestoreDown"), new SoundEvent("Menu popup", @".Default\MenuPopup"), new SoundEvent("Menu command", @".Default\MenuCommand"),
        new SoundEvent("Print complete", @".Default\PrintComplete"), new SoundEvent("Empty Recycle Bin", @"Explorer\EmptyRecycleBin"), new SoundEvent("Navigation start", @"Explorer\Navigating"),
        new SoundEvent("Move menu item", @"Explorer\MoveMenuItem"), new SoundEvent("Show toolbar band", @"Explorer\ShowBand"), new SoundEvent("Select", @"Explorer\SelectMenuItem") };
    const string Root = @"AppEvents\Schemes\Apps\";
    public static string BackupFile { get { return Path.Combine(CuteIni.Dir, "sounds-backup.ini"); } }
    public static string Get(SoundEvent e)
    {
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Root + e.Key + @"\.Current")) { if (k == null) return null; return k.GetValue("") as string ?? ""; } }
        catch { return null; }
    }
    static void Backup()
    {
        try
        {
            if (File.Exists(BackupFile)) return;
            Directory.CreateDirectory(CuteIni.Dir);
            StringBuilder sb = new StringBuilder("; original sound scheme\r\n");
            foreach (SoundEvent e in Events) { string v = Get(e); if (v != null) sb.Append(e.Key + " = " + v + "\r\n"); }
            File.WriteAllText(BackupFile, sb.ToString());
        }
        catch { }
    }
    public static bool Set(SoundEvent e, string file)
    {
        try
        {
            Backup();
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Root + e.Key + @"\.Current")) { k.SetValue("", file ?? "", RegistryValueKind.ExpandString); }
            return true;
        }
        catch { return false; }
    }
    public static int RestoreAll()
    {
        int n = 0;
        try
        {
            if (!File.Exists(BackupFile)) return 0;
            foreach (string l in File.ReadAllLines(BackupFile)) { int eq = l.IndexOf(" = "); if (eq <= 0 || l.StartsWith(";")) continue; string key = l.Substring(0, eq), v = l.Substring(eq + 3); foreach (SoundEvent e in Events) if (e.Key == key && Set(e, v)) n++; }
        }
        catch { }
        return n;
    }
    public static void Play(string file)
    {
        try { string f = Environment.ExpandEnvironmentVariables(file ?? ""); if (File.Exists(f)) { SoundPlayer p = new SoundPlayer(f); p.Play(); } } catch { }
    }
    public static bool StartupMuted()
    {
        try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\BootAnimation")) { object v = k == null ? null : k.GetValue("DisableStartupSound"); return v != null && Convert.ToInt32(v) == 1; } }
        catch { return false; }
    }
}

class SoundPage : Panel
{
    readonly FlowPage flow = new FlowPage(); readonly RowList list; readonly Label status = LookUi.Note(""); VButton startup;
    public SoundPage(Hud hud)
    {
        BackColor = Theme.Bg; Controls.Add(flow);
        list = new RowList(new string[] { "Event", "Sound" }, new int[] { 230, 0 }); list.EmptyText = "No sound events found.";
        flow.Card("Windows sounds").Add(330, list).Add(30, status);
        FlowCard act = flow.Card("Change");
        act.Add(46, Shell.Button("Play", false, delegate { PlaySel(); }), Shell.Button("Choose .wav...", true, delegate { Choose(); }), Shell.Button("Silence it", false, delegate { SetSel(""); }));
        act.Add(46, Shell.Button("Mute everything except the selected one", false, delegate { MuteExcept(); }), Shell.Button("Restore my original sounds", false, delegate { int n = SoundCore.RestoreAll(); status.Text = n > 0 ? "Restored " + n + " sounds." : "There is no backup yet (nothing was changed)."; Fill(); }));
        act.Add(46, Shell.Button("Import a sound pack folder...", false, delegate { Pack(); }));
        act.Add(30, LookUi.Note("Your original scheme is saved the first time you change anything. A pack folder fills events from files named like the event (for example Notification.wav, Close.wav)."));
        FlowCard st = flow.Card("Startup sound");
        startup = new VButton(); startup.Text = "Windows startup sound"; startup.Sub = "plays before sign-in; changing it asks Windows for permission"; startup.Toggle = true; startup.On = !SoundCore.StartupMuted();
        startup.Click += delegate
        {
            bool nowOn = !startup.On; string err = Elevated.Reg(@"add ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\BootAnimation"" /v DisableStartupSound /t REG_DWORD /d " + (nowOn ? 0 : 1) + " /f");
            startup.On = !SoundCore.StartupMuted(); startup.Invalidate(); status.Text = err.Length > 0 ? err : (startup.On ? "Startup sound is on." : "Startup sound is off.");
        };
        st.Add(52, startup);
        flow.Relayout(); Fill();
    }
    void Fill()
    {
        List<RowItem> rows = new List<RowItem>();
        foreach (SoundEvent e in SoundCore.Events) { string v = SoundCore.Get(e); if (v == null) continue; rows.Add(new RowItem(e, e.Label, v.Length == 0 ? "(none)" : Path.GetFileName(Environment.ExpandEnvironmentVariables(v)))); }
        list.SetItems(rows);
    }
    SoundEvent Sel() { RowItem r = list.Selected; return r == null ? null : (SoundEvent)r.Tag; }
    void PlaySel() { SoundEvent e = Sel(); if (e == null) { status.Text = "Select an event first."; return; } SoundCore.Play(SoundCore.Get(e)); }
    void Choose()
    {
        SoundEvent e = Sel(); if (e == null) { status.Text = "Select an event first."; return; }
        using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Sound (*.wav)|*.wav"; d.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\Media"; if (d.ShowDialog() == DialogResult.OK) { SoundCore.Set(e, d.FileName); SoundCore.Play(d.FileName); Fill(); status.Text = e.Label + " now uses " + Path.GetFileName(d.FileName) + "."; } }
    }
    void SetSel(string v) { SoundEvent e = Sel(); if (e == null) { status.Text = "Select an event first."; return; } SoundCore.Set(e, v); Fill(); status.Text = e.Label + " is silent."; }
    void MuteExcept()
    {
        SoundEvent keep = Sel(); if (keep == null) { status.Text = "Select the event to keep first."; return; }
        int n = 0; foreach (SoundEvent e in SoundCore.Events) if (e != keep && SoundCore.Get(e) != null) { SoundCore.Set(e, ""); n++; }
        Fill(); status.Text = "Muted " + n + " events; only \"" + keep.Label + "\" still plays. Use Restore to get them back.";
    }
    void Pack()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            if (d.ShowDialog() != DialogResult.OK) return;
            string dest = Path.Combine(Path.Combine(CuteIni.Dir, "Sounds"), Path.GetFileName(d.SelectedPath)); int n = 0;
            try
            {
                Directory.CreateDirectory(dest);
                foreach (string f in Directory.GetFiles(d.SelectedPath, "*.wav")) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
                foreach (SoundEvent e in SoundCore.Events)
                {
                    string leaf = e.Key.Substring(e.Key.LastIndexOf('\\') + 1); string hit = null;
                    foreach (string f in Directory.GetFiles(dest, "*.wav")) { string nm = Path.GetFileNameWithoutExtension(f); if (nm.Equals(leaf, StringComparison.OrdinalIgnoreCase) || nm.Equals(e.Label, StringComparison.OrdinalIgnoreCase) || nm.Equals(e.Label.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) { hit = f; break; } }
                    if (hit != null && SoundCore.Set(e, hit)) n++;
                }
                status.Text = n > 0 ? "Pack imported: " + n + " events now use it." : "No file in that folder is named like a Windows event.";
            }
            catch (Exception ex) { status.Text = "Could not import: " + ex.Message; }
            Fill();
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); flow.SetBounds(0, 0, Width, Height); }
}

// =====================================================================  cursor studio (A9)
sealed class CursorRole { public string Name, Label; public string[] Hints; public CursorRole(string n, string l, params string[] h) { Name = n; Label = l; Hints = h; } }
static class CursorCore
{
    public static readonly CursorRole[] Roles = new CursorRole[] {
        new CursorRole("Arrow", "Normal select", "arrow", "normal", "pointer", "default"), new CursorRole("Help", "Help select", "help"), new CursorRole("AppStarting", "Working in background", "working", "appstarting", "progress", "work"),
        new CursorRole("Wait", "Busy", "busy", "wait"), new CursorRole("Crosshair", "Precision select", "cross", "precision"), new CursorRole("IBeam", "Text select", "text", "ibeam", "beam"),
        new CursorRole("NWPen", "Handwriting", "pen", "handwriting"), new CursorRole("No", "Unavailable", "unavailable", "no", "forbidden"), new CursorRole("SizeNS", "Vertical resize", "vert", "size_ns", "ns", "vertical"),
        new CursorRole("SizeWE", "Horizontal resize", "horz", "size_we", "we", "horizontal"), new CursorRole("SizeNWSE", "Diagonal resize 1", "dgn1", "nwse", "diag1"), new CursorRole("SizeNESW", "Diagonal resize 2", "dgn2", "nesw", "diag2"),
        new CursorRole("SizeAll", "Move", "move", "size_all", "all"), new CursorRole("UpArrow", "Alternate select", "alternate", "uparrow", "up"), new CursorRole("Hand", "Link select", "link", "hand") };
    const string Key = @"Control Panel\Cursors";
    public static string BackupFile { get { return Path.Combine(CuteIni.Dir, "cursors-backup.ini"); } }
    public static string Get(string role) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key)) { return k == null ? "" : (k.GetValue(role) as string ?? ""); } } catch { return ""; } }
    static void Backup()
    {
        try
        {
            if (File.Exists(BackupFile)) return; Directory.CreateDirectory(CuteIni.Dir);
            StringBuilder sb = new StringBuilder("; original cursors\r\n"); foreach (CursorRole r in Roles) sb.Append(r.Name + " = " + Get(r.Name) + "\r\n"); File.WriteAllText(BackupFile, sb.ToString());
        }
        catch { }
    }
    public static void Set(string role, string path)
    {
        Backup();
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) { k.SetValue(role, path ?? "", RegistryValueKind.ExpandString); k.SetValue("", "Custom"); k.SetValue("Scheme Source", 1, RegistryValueKind.DWord); }
    }
    public static void Restore(bool factory)
    {
        if (factory) { foreach (CursorRole r in Roles) Set(r.Name, ""); }
        else if (File.Exists(BackupFile)) foreach (string l in File.ReadAllLines(BackupFile)) { int eq = l.IndexOf(" = "); if (eq > 0 && !l.StartsWith(";")) Set(l.Substring(0, eq), l.Substring(eq + 3)); }
        Win.RefreshCursors();
    }
    // a pack folder: map by the scheme line in an .inf when there is one, otherwise by file names
    public static int ImportPack(string folder, string destName)
    {
        string dest = Path.Combine(Path.Combine(CuteIni.Dir, "Cursors"), destName); Directory.CreateDirectory(dest);
        foreach (string f in Directory.GetFiles(folder)) { string ext = Path.GetExtension(f).ToLowerInvariant(); if (ext == ".cur" || ext == ".ani" || ext == ".inf") File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true); }
        string[] winOrder = new string[] { "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No", "SizeNS", "SizeWE", "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand" };
        Dictionary<string, string> map = new Dictionary<string, string>();
        foreach (string inf in Directory.GetFiles(dest, "*.inf"))
        {
            foreach (string l in File.ReadAllLines(inf))
            {
                if (l.IndexOf(@"Cursors\Schemes", StringComparison.OrdinalIgnoreCase) < 0) continue;
                int q = l.LastIndexOf('"'), q0 = q > 0 ? l.LastIndexOf('"', q - 1) : -1; if (q0 < 0) continue;
                string[] parts = l.Substring(q0 + 1, q - q0 - 1).Split(',');
                for (int i = 0; i < parts.Length && i < winOrder.Length; i++) { string fn = Path.GetFileName(parts[i].Trim().Replace('/', '\\')); if (fn.Length > 0 && File.Exists(Path.Combine(dest, fn))) map[winOrder[i]] = Path.Combine(dest, fn); }
            }
            if (map.Count > 0) break;
        }
        if (map.Count == 0)
            foreach (CursorRole r in Roles)
                foreach (string f in Directory.GetFiles(dest))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant(); if (ext != ".cur" && ext != ".ani") continue;
                    string nm = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(); bool hit = false;
                    foreach (string h in r.Hints) if (nm == h || nm.Replace("_", "").Replace("-", "").Replace(" ", "").EndsWith(h)) { hit = true; break; }
                    if (hit) { map[r.Name] = f; break; }
                }
        foreach (KeyValuePair<string, string> p in map) Set(p.Key, p.Value);
        Win.RefreshCursors();
        return map.Count;
    }
    public static int Size() { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Accessibility")) { object v = k == null ? null : k.GetValue("CursorSize"); return v == null ? 1 : Convert.ToInt32(v); } } catch { return 1; } }
    public static void SetSize(int size)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Accessibility")) { k.SetValue("CursorSize", size, RegistryValueKind.DWord); }
        Win.RefreshCursors();
    }
}

class CursorGrid : Control
{
    public event EventHandler SelectionChanged; public int Selected = -1; readonly Dictionary<string, IntPtr> handles = new Dictionary<string, IntPtr>(); readonly List<Rectangle> hits = new List<Rectangle>();
    public CursorGrid() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Disposed += delegate { Free(); }; }
    void Free() { foreach (IntPtr h in handles.Values) if (h != IntPtr.Zero) try { Win.DestroyCursor(h); } catch { } handles.Clear(); }
    public void Reload() { Free(); Invalidate(); }
    IntPtr Handle_(string role)
    {
        IntPtr h; if (handles.TryGetValue(role, out h)) return h;
        h = IntPtr.Zero;
        try { string p = Environment.ExpandEnvironmentVariables(CursorCore.Get(role)); if (p.Length > 0 && File.Exists(p) && Environment.OSVersion.Platform == PlatformID.Win32NT) h = Win.LoadCursorFromFile(p); } catch { }
        handles[role] = h; return h;
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); for (int i = 0; i < hits.Count; i++) if (hits[i].Contains(e.Location)) { Selected = i; Invalidate(); if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty); return; } }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card); hits.Clear();
        int pad = Shell.S(8), gap = Shell.S(8), cw = Shell.S(150), ch = Shell.S(78); int cols = Math.Max(1, (Width - pad) / (cw + gap));
        for (int i = 0; i < CursorCore.Roles.Length; i++)
        {
            Rectangle r = new Rectangle(pad + (i % cols) * (cw + gap), pad + (i / cols) * (ch + gap), cw, ch); hits.Add(r);
            using (GraphicsPath p = Theme.Round(r, 8f)) { using (SolidBrush b = new SolidBrush(i == Selected ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p); using (Pen pen = new Pen(i == Selected ? Theme.Accent : Theme.Line, i == Selected ? 2f : 1f)) g.DrawPath(pen, p); }
            IntPtr h = Handle_(CursorCore.Roles[i].Name); IntPtr hdc = g.GetHdc();
            try { if (h != IntPtr.Zero) Win.DrawIconEx(hdc, r.X + (cw - 32) / 2, r.Y + Shell.S(8), h, 32, 32, 0, IntPtr.Zero, 3); } catch { } finally { g.ReleaseHdc(hdc); }
            if (h == IntPtr.Zero) using (Font f = Ui.Reg(8f)) g.DrawString(CursorCore.Get(CursorCore.Roles[i].Name).Length == 0 ? "Windows default" : "(not found)", f, new SolidBrush(Theme.Muted), r.X + Shell.S(10), r.Y + Shell.S(14));
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center }) using (Font f = Ui.Reg(8.5f)) g.DrawString(CursorCore.Roles[i].Label, f, new SolidBrush(Theme.Text), new RectangleF(r.X, r.Bottom - Shell.S(24), r.Width, Shell.S(20)), sf);
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
}

class CursorPage : Panel
{
    readonly FlowPage flow = new FlowPage(); readonly CursorGrid grid = new CursorGrid(); readonly Label status = LookUi.Note(""); readonly PSeg size;
    public CursorPage(Hud hud)
    {
        BackColor = Theme.Bg; Controls.Add(flow);
        FlowCard c = flow.Card("Cursors");
        c.Add(Shell.S(86) * 4 + Shell.S(20), grid);
        c.Add(46, Shell.Button("Choose a file for the selected cursor...", true, delegate { Choose(); }), Shell.Button("Windows default for this one", false, delegate { Reset1(); }));
        c.Add(46, Shell.Button("Install a cursor pack folder...", false, delegate { Pack(); }), Shell.Button("Back to my original cursors", false, delegate { CursorCore.Restore(false); grid.Reload(); status.Text = "Your original cursors are back."; }), Shell.Button("Windows default scheme", false, delegate { CursorCore.Restore(true); grid.Reload(); status.Text = "Windows default cursors."; }));
        c.Add(30, LookUi.Note("A pack can be a folder of .cur and .ani files, with or without an .inf file. Packs are copied to your own profile, so nothing in Windows' folders is changed."));
        FlowCard sz = flow.Card("Pointer size");
        int s = Math.Max(1, Math.Min(15, CursorCore.Size()));
        size = new PSeg(null, new string[] { "Small", "Medium", "Large", "Larger", "Huge" }, s <= 1 ? 0 : s <= 3 ? 1 : s <= 6 ? 2 : s <= 10 ? 3 : 4, 0, 0, 100);
        int[] sizes = new int[] { 1, 3, 6, 10, 15 };
        size.Changed += delegate { CursorCore.SetSize(sizes[size.Selected]); status.Text = "Pointer size set (some programs pick it up after you sign in again)."; grid.Reload(); };
        sz.Add(38, size); sz.Add(30, LookUi.Note("This is the same pointer size Windows Settings > Accessibility changes."));
        flow.Card("Result").Add(30, status);
        flow.Relayout();
    }
    CursorRole Sel() { return grid.Selected >= 0 ? CursorCore.Roles[grid.Selected] : null; }
    void Choose()
    {
        CursorRole r = Sel(); if (r == null) { status.Text = "Click a cursor tile first."; return; }
        using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Cursors (*.cur;*.ani)|*.cur;*.ani"; if (d.ShowDialog() == DialogResult.OK) { string dest = Path.Combine(Path.Combine(CuteIni.Dir, "Cursors"), "Mine"); Directory.CreateDirectory(dest); string f = Path.Combine(dest, Path.GetFileName(d.FileName)); try { File.Copy(d.FileName, f, true); } catch { f = d.FileName; } CursorCore.Set(r.Name, f); Win.RefreshCursors(); grid.Reload(); status.Text = r.Label + " updated."; } }
    }
    void Reset1() { CursorRole r = Sel(); if (r == null) { status.Text = "Click a cursor tile first."; return; } CursorCore.Set(r.Name, ""); Win.RefreshCursors(); grid.Reload(); status.Text = r.Label + " is back to the Windows default."; }
    void Pack()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
            if (d.ShowDialog() == DialogResult.OK)
            {
                try { int n = CursorCore.ImportPack(d.SelectedPath, Path.GetFileName(d.SelectedPath)); status.Text = n > 0 ? "Pack installed: " + n + " cursors set." : "No cursor in that folder matched a Windows cursor role; choose them one by one."; grid.Reload(); }
                catch (Exception ex) { status.Text = "Could not install: " + ex.Message; }
            }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); flow.SetBounds(0, 0, Width, Height); }
}

// =====================================================================  icon studio (A11)
sealed class IconTarget { public string Label, Clsid; public bool Bin; public IconTarget(string l, string c, bool b) { Label = l; Clsid = c; Bin = b; } }
class IconPage : Panel
{
    static readonly IconTarget[] Targets = new IconTarget[] {
        new IconTarget("This PC", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}", false), new IconTarget("Recycle Bin (empty)", "{645FF040-5081-101B-9F08-00AA002F954E}", true),
        new IconTarget("Recycle Bin (full)", "{645FF040-5081-101B-9F08-00AA002F954E}", true), new IconTarget("Network", "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", false), new IconTarget("Your user folder", "{59031a47-3f72-44a7-89c5-5595fe6b30ee}", false) };
    readonly FlowPage flow = new FlowPage(); readonly RowList list; readonly Label status = LookUi.Note(""); PInput ext, drive;
    static string Base(IconTarget t) { return @"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\" + t.Clsid + @"\DefaultIcon"; }
    static string ValueName(IconTarget t) { return !t.Bin ? "" : (t.Label.IndexOf("full") >= 0 ? "full" : "empty"); }
    public IconPage(Hud hud)
    {
        BackColor = Theme.Bg; Controls.Add(flow);
        list = new RowList(new string[] { "Item", "Icon" }, new int[] { 220, 0 }); list.EmptyText = "";
        flow.Card("Desktop icons").Add(Shell.S(40) * 5 + Shell.S(40), list).Add(46, Shell.Button("Choose an .ico...", true, delegate { Choose(); }), Shell.Button("Reset this one", false, delegate { Reset(); }), Shell.Button("Import an icon pack folder...", false, delegate { Pack(); }));
        FlowCard fo = flow.Card("Folders, file types and drives");
        fo.Add(46, Shell.Button("Give a folder its own icon...", false, delegate { FolderIcon(false); }), Shell.Button("Remove a folder's custom icon...", false, delegate { FolderIcon(true); }));
        ext = new PInput(null, "", 0, 0, 100, 38, false); ext.Cue = "File type, e.g. .txt";
        fo.Add(46, ext, Shell.Button("Set icon for this file type...", false, delegate { FileTypeIcon(false); }), Shell.Button("Reset file type", false, delegate { FileTypeIcon(true); }));
        drive = new PInput(null, "", 0, 0, 100, 38, false); drive.Cue = "Drive letter, e.g. D";
        fo.Add(46, drive, Shell.Button("Set icon for this drive...", false, delegate { DriveIcon(false); }), Shell.Button("Reset drive", false, delegate { DriveIcon(true); }));
        fo.Add(30, LookUi.Note("Desktop, file-type and folder icons are saved in your own user settings. A drive icon is a machine-wide setting, so Windows asks for permission once. A few protected file types ignore custom icons."));
        flow.Card("Result").Add(46, Shell.Button("Refresh icons now", false, delegate { Win.RefreshIcons(); status.Text = "Icons refreshed."; })).Add(30, status);
        flow.Relayout(); Fill();
    }
    string Current(IconTarget t) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Base(t))) { string v = k == null ? null : k.GetValue(ValueName(t)) as string; return string.IsNullOrEmpty(v) ? "Windows default" : v; } } catch { return "Windows default"; } }
    void Fill() { List<RowItem> rows = new List<RowItem>(); foreach (IconTarget t in Targets) rows.Add(new RowItem(t, t.Label, Current(t))); list.SetItems(rows); }
    IconTarget Sel() { RowItem r = list.Selected; return r == null ? null : (IconTarget)r.Tag; }
    static string Ico() { using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Icons (*.ico;*.dll;*.exe)|*.ico;*.dll;*.exe"; return d.ShowDialog() == DialogResult.OK ? d.FileName : null; } }
    static string KeepIcon(string file)
    {
        try { string dest = Path.Combine(Path.Combine(CuteIni.Dir, "Icons"), "Mine"); Directory.CreateDirectory(dest); string f = Path.Combine(dest, Path.GetFileName(file)); File.Copy(file, f, true); return f; } catch { return file; }
    }
    void Choose()
    {
        IconTarget t = Sel(); if (t == null) { status.Text = "Select an item first."; return; }
        string f = Ico(); if (f == null) return; f = KeepIcon(f);
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Base(t)))
            {
                if (t.Bin)
                {   // keep the Recycle Bin's default value and both states consistent
                    if (k.GetValue("empty") == null) k.SetValue("empty", @"%SystemRoot%\System32\imageres.dll,-55", RegistryValueKind.ExpandString);
                    if (k.GetValue("full") == null) k.SetValue("full", @"%SystemRoot%\System32\imageres.dll,-54", RegistryValueKind.ExpandString);
                    k.SetValue("", k.GetValue("empty") as string, RegistryValueKind.ExpandString);
                }
                k.SetValue(ValueName(t), f.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? f : f + ",0", RegistryValueKind.ExpandString);
            }
            Win.RefreshIcons(); status.Text = t.Label + " icon changed."; Fill();
        }
        catch (Exception ex) { status.Text = "Could not change it: " + ex.Message; }
    }
    void Reset()
    {
        IconTarget t = Sel(); if (t == null) { status.Text = "Select an item first."; return; }
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Base(t), true)) { if (k != null) { if (t.Bin) k.DeleteValue(ValueName(t), false); else k.DeleteValue("", false); } } Win.RefreshIcons(); status.Text = t.Label + " is back to the default."; Fill(); }
        catch (Exception ex) { status.Text = "Could not reset: " + ex.Message; }
    }
    void Pack()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            if (d.ShowDialog() != DialogResult.OK) return; int n = 0;
            try
            {
                string dest = Path.Combine(Path.Combine(CuteIni.Dir, "Icons"), Path.GetFileName(d.SelectedPath)); Directory.CreateDirectory(dest);
                foreach (string f in Directory.GetFiles(d.SelectedPath, "*.ico")) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
                string[][] names = new string[][] { new string[] { "thispc", "this-pc", "computer", "pc" }, new string[] { "recyclebin-empty", "recycle-empty", "trash-empty", "recyclebin", "bin" }, new string[] { "recyclebin-full", "recycle-full", "trash-full" }, new string[] { "network" }, new string[] { "user", "userfolder", "home" } };
                for (int i = 0; i < Targets.Length; i++)
                {
                    string hit = null;
                    foreach (string f in Directory.GetFiles(dest, "*.ico")) { string nm = Path.GetFileNameWithoutExtension(f).ToLowerInvariant().Replace(" ", ""); if (Array.IndexOf(names[i], nm) >= 0) { hit = f; break; } }
                    if (hit == null) continue;
                    IconTarget t = Targets[i]; using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Base(t))) { if (t.Bin && k.GetValue("empty") == null) { k.SetValue("empty", @"%SystemRoot%\System32\imageres.dll,-55", RegistryValueKind.ExpandString); k.SetValue("full", @"%SystemRoot%\System32\imageres.dll,-54", RegistryValueKind.ExpandString); } k.SetValue(ValueName(t), hit, RegistryValueKind.ExpandString); n++; }
                }
                Win.RefreshIcons(); status.Text = n > 0 ? "Icon pack imported: " + n + " desktop icons set." : "No .ico file is named like one of the desktop icons (thispc, recyclebin-empty, recyclebin-full, network, user)."; Fill();
            }
            catch (Exception ex) { status.Text = "Could not import: " + ex.Message; }
        }
    }
    void FolderIcon(bool remove)
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog())
        {
            if (d.ShowDialog() != DialogResult.OK) return;
            try
            {
                string ini = Path.Combine(d.SelectedPath, "desktop.ini");
                if (remove) { if (File.Exists(ini)) { File.SetAttributes(ini, FileAttributes.Normal); File.Delete(ini); } status.Text = "Folder icon removed."; }
                else
                {
                    string f = Ico(); if (f == null) return; f = KeepIcon(f);
                    if (File.Exists(ini)) File.SetAttributes(ini, FileAttributes.Normal);
                    File.WriteAllText(ini, "[.ShellClassInfo]\r\nIconResource=" + f + ",0\r\n", Encoding.Unicode);
                    File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
                    File.SetAttributes(d.SelectedPath, File.GetAttributes(d.SelectedPath) | FileAttributes.ReadOnly);
                    status.Text = "Folder icon set.";
                }
                Win.RefreshIcons();
            }
            catch (Exception ex) { status.Text = "Could not change the folder: " + ex.Message; }
        }
    }
    void FileTypeIcon(bool reset)
    {
        string e = ext.Text.Trim().ToLowerInvariant(); if (e.Length == 0) { status.Text = "Type the file type first, for example .txt"; return; } if (!e.StartsWith(".")) e = "." + e;
        try
        {
            string prog = null; using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(e)) { if (k != null) prog = k.GetValue("") as string; }
            if (string.IsNullOrEmpty(prog)) prog = e.Substring(1) + "file";
            if (reset) { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + prog + @"\DefaultIcon", false); status.Text = e + " icon reset."; }
            else
            {
                string f = Ico(); if (f == null) return; f = KeepIcon(f);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + prog + @"\DefaultIcon")) { k.SetValue("", f.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? f : f + ",0"); }
                status.Text = e + " files (" + prog + ") now use that icon.";
            }
            Win.RefreshIcons();
        }
        catch (Exception ex) { status.Text = "Could not change it: " + ex.Message; }
    }
    void DriveIcon(bool reset)
    {
        string d = drive.Text.Trim().TrimEnd(':', '\\').ToUpperInvariant(); if (d.Length != 1 || !char.IsLetter(d[0])) { status.Text = "Type one drive letter, for example D"; return; }
        string key = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\DriveIcons\" + d;
        string err;
        if (reset) err = Elevated.Reg(@"delete """ + key + @""" /f");
        else { string f = Ico(); if (f == null) return; f = KeepIcon(f); err = Elevated.Reg(@"add """ + key + @"\DefaultIcon"" /ve /t REG_SZ /d """ + f + @""" /f"); }
        Win.RefreshIcons(); status.Text = err.Length > 0 ? err : (reset ? "Drive icon reset." : "Drive icon set (it may show after the drive is reconnected).");
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); flow.SetBounds(0, 0, Width, Height); }
}

// =====================================================================  lock and sign-in look (A15)
class LockPage : Panel
{
    readonly FlowPage flow = new FlowPage(); readonly Label status = LookUi.Note(""); readonly PInput img;
    public LockPage(Hud hud)
    {
        BackColor = Theme.Bg; Controls.Add(flow);
        FlowCard lk = flow.Card("Lock screen picture");
        img = new PInput(null, "", 0, 0, 100, 38, false); img.Cue = "Picture (.jpg or .png)";
        lk.Add(44, img, Shell.Button("Browse...", false, delegate { using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Images (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png"; if (d.ShowDialog() == DialogResult.OK) img.Text = d.FileName; } }));
        lk.Add(46, Shell.Button("Set as lock screen picture", true, delegate { SetLock(); }));
        lk.Add(30, LookUi.Note("Uses Windows' own per-user lock screen API (the same one Settings uses). If Windows Spotlight is on, switch the lock screen to Picture in Settings once first."));
        FlowCard so = flow.Card("Sign-in screen");
        VButton blur = new VButton(); blur.Text = "Blur the sign-in background"; blur.Sub = "off = the picture shows sharp; asks Windows for permission"; blur.Toggle = true; blur.On = !BlurOff();
        blur.Click += delegate
        {
            bool nowBlur = !blur.On; string err = nowBlur ? Elevated.Reg(@"delete ""HKLM\SOFTWARE\Policies\Microsoft\Windows\System"" /v DisableAcrylicBackgroundOnLogon /f") : Elevated.Reg(@"add ""HKLM\SOFTWARE\Policies\Microsoft\Windows\System"" /v DisableAcrylicBackgroundOnLogon /t REG_DWORD /d 1 /f");
            blur.On = !BlurOff(); blur.Invalidate(); status.Text = err.Length > 0 ? err : (blur.On ? "Sign-in blur is on." : "Sign-in blur is off.");
        };
        so.Add(52, blur);
        so.Add(30, LookUi.Note("Your account picture can only be changed in Windows Settings > Accounts > Your info; Windows has no supported way for other programs to set it."));
        flow.Card("Result").Add(30, status); flow.Relayout();
    }
    static bool BlurOff() { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System")) { object v = k == null ? null : k.GetValue("DisableAcrylicBackgroundOnLogon"); return v != null && Convert.ToInt32(v) == 1; } } catch { return false; } }
    void SetLock()
    {
        string f = img.Text.Trim(); if (!File.Exists(f)) { status.Text = "Choose a picture first."; return; }
        try
        {
            string dest = Path.Combine(CuteIni.Dir, "lockscreen" + Path.GetExtension(f).ToLowerInvariant()); Directory.CreateDirectory(CuteIni.Dir); File.Copy(f, dest, true);
            string script = Path.Combine(CuteIni.Dir, "set-lockscreen.ps1");
            File.WriteAllText(script,
                "param([string]$Path)\r\n" +
                "Add-Type -AssemblyName System.Runtime.WindowsRuntime\r\n" +
                "$null = [Windows.System.UserProfile.LockScreen, Windows.System.UserProfile, ContentType = WindowsRuntime]\r\n" +
                "$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]\r\n" +
                "$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]\r\n" +
                "$t = $asTask.MakeGenericMethod([Windows.Storage.StorageFile]).Invoke($null, @([Windows.Storage.StorageFile]::GetFileFromPathAsync($Path)))\r\n" +
                "$t.Wait(-1) | Out-Null\r\n" +
                "$a = [Windows.System.UserProfile.LockScreen]::SetImageFileAsync($t.Result)\r\n" +
                "$asAction = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]\r\n" +
                "$asAction.Invoke($null, @($a)).Wait(-1) | Out-Null\r\n");
            status.Text = "Setting the lock screen...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string r = "";
                try
                {
                    ProcessStartInfo i = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Path \"" + dest + "\""); i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardError = true;
                    using (Process p = Process.Start(i)) { r = p.StandardError.ReadToEnd(); p.WaitForExit(30000); if (p.ExitCode != 0 && r.Length == 0) r = "PowerShell exited with " + p.ExitCode; }
                }
                catch (Exception ex) { r = ex.Message; }
                string msg = r.Trim().Length == 0 ? "Lock screen picture set." : "Could not set it: " + r.Trim().Split('\n')[0];
                try { BeginInvoke((MethodInvoker)delegate { status.Text = msg; }); } catch { }
            });
        }
        catch (Exception ex) { status.Text = "Could not set it: " + ex.Message; }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); flow.SetBounds(0, 0, Width, Height); }
}

// =====================================================================  dark / light look schedule (A14)
static class LookSchedule
{
    static System.Windows.Forms.Timer timer; static Func<bool> game; static string lastSlot = "";
    public static string Get(string k, string d) { return WallpaperSettings.Get("sched." + k, d); }
    public static void Set(string k, string v) { WallpaperSettings.Set("sched." + k, v); lastSlot = ""; }
    public static bool Enabled { get { return Get("on", "0") == "1"; } }
    public static void Start(Func<bool> gameActive)
    {
        game = gameActive; timer = new System.Windows.Forms.Timer(); timer.Interval = 60000; timer.Tick += delegate { try { Tick(); } catch { } }; timer.Start();
    }
    // a look name: "builtin:N" or a .cutelook path
    static Dictionary<string, string> Resolve(string id)
    {
        if (id.StartsWith("builtin:")) { int i; if (int.TryParse(id.Substring(8), out i) && i >= 0 && i < Look.BuiltinNames().Length) return Look.BuiltinMap(i); return null; }
        return File.Exists(id) ? Look.FileMap(id) : null;
    }
    public static void Tick()
    {
        if (!Enabled || Look.Busy) return;
        if (game != null && game()) return;                  // never while a game is running
        int h = DateTime.Now.Hour, night = WallpaperSettings.Int("sched.nightHour", 20), day = WallpaperSettings.Int("sched.dayHour", 7);
        bool isNight = night > day ? (h >= night || h < day) : (h >= night && h < day);
        string slot = isNight ? "night" : "day"; if (slot == lastSlot) return;
        Dictionary<string, string> m = Resolve(Get(slot, "")); if (m == null || m.Count == 0) return;
        CuteIni.SetMany(m); CuteIni.Run("apply"); lastSlot = slot;
    }
}

class LookSchedulePanel
{
    // adds the schedule card to a FlowPage (Looks page)
    public static void AddTo(FlowPage flow)
    {
        FlowCard c = flow.Card("Day and night look");
        List<string> ids = new List<string>(), names = new List<string>();
        string[] b = Look.BuiltinNames(); for (int i = 0; i < b.Length; i++) { ids.Add("builtin:" + i); names.Add(b[i]); }
        foreach (string f in Look.UserLooks()) { ids.Add(f); names.Add(Path.GetFileNameWithoutExtension(f)); }
        VButton on = new VButton(); on.Text = "Switch looks by time"; on.Sub = "CuteShell re-applies the chosen look at those hours, never while a game runs"; on.Toggle = true; on.On = LookSchedule.Enabled;
        on.Click += delegate { LookSchedule.Set("on", LookSchedule.Enabled ? "0" : "1"); on.On = LookSchedule.Enabled; on.Invalidate(); if (LookSchedule.Enabled) LookSchedule.Tick(); };
        c.Add(52, on);
        Combo(c, "Day look", "day", ids, names); Combo(c, "Night look", "night", ids, names);
        PInput dh = new PInput(null, LookSchedule.Get("dayHour", "7"), 0, 0, 80, 38, false); dh.Cue = "Day starts (hour 0-23)";
        PInput nh = new PInput(null, LookSchedule.Get("nightHour", "20"), 0, 0, 80, 38, false); nh.Cue = "Night starts (hour 0-23)";
        dh.Box.Leave += delegate { int h; if (int.TryParse(dh.Text.Trim(), out h) && h >= 0 && h <= 23) LookSchedule.Set("dayHour", h.ToString()); else dh.Text = LookSchedule.Get("dayHour", "7"); };
        nh.Box.Leave += delegate { int h; if (int.TryParse(nh.Text.Trim(), out h) && h >= 0 && h <= 23) LookSchedule.Set("nightHour", h.ToString()); else nh.Text = LookSchedule.Get("nightHour", "20"); };
        c.Add(44, dh, nh);
    }
    // a tile that steps through the looks each click
    static void Combo(FlowCard c, string label, string slot, List<string> ids, List<string> names)
    {
        string cur = LookSchedule.Get(slot, ids.Count > 0 ? ids[slot == "day" ? 0 : Math.Min(2, ids.Count - 1)] : "");
        int idx = ids.IndexOf(cur); if (idx < 0) idx = 0;
        VButton b = new VButton(); b.Text = label; b.Sub = names.Count > 0 ? names[idx] + "   (click for the next look)" : "";
        b.Click += delegate { if (names.Count == 0) return; idx = (idx + 1) % names.Count; LookSchedule.Set(slot, ids[idx]); b.Sub = names[idx] + "   (click for the next look)"; b.Invalidate(); };
        c.Add(52, b);
    }
}
