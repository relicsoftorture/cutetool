// PUPPYTOOL.cs - PUPPYOS tray tool + HUD (C# 5, built on your PC by Windows' own .NET compiler)
// Left- or right-click the tray icon: HUD (tabs Home / Config / Tools / RPC). HUD > Tools > More...: quick menu.
// Power plan: Auto (PUPPYOS Low Latency while a game runs, PUPPYOS Desktop otherwise), always
// Low Latency, always Desktop. Games / mode: C:\ProgramData\PUPPYOS\puppytool.json
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Net;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(18, 10, 31);
    public static readonly Color Panel = Color.FromArgb(30, 17, 50);
    public static readonly Color PanelHi = Color.FromArgb(46, 26, 76);
    public static readonly Color Accent = Color.FromArgb(155, 92, 255);
    public static readonly Color Accent2 = Color.FromArgb(214, 120, 255);
    public static readonly Color Text = Color.FromArgb(237, 231, 255);
    public static readonly Color Muted = Color.FromArgb(156, 143, 184);
    public static readonly Color Low = Color.FromArgb(255, 90, 160);
    public static readonly Color Desk = Color.FromArgb(110, 150, 255);
    public static readonly Color Card = Color.FromArgb(24, 13, 41);
    public static readonly Color Line = Color.FromArgb(52, 32, 84);
    // the PUPPYTOOL paw (tray icon, HUD, Discord picture) - vectors, so it's sharp at any size
    public static void Paw(Graphics g, RectangleF box, Color c1, Color c2, bool edge)
    {
        float s = Math.Min(box.Width, box.Height) / 32f; if (s <= 0) return;
        float ox = box.X + (box.Width - 32 * s) / 2f, oy = box.Y + (box.Height - 32 * s) / 2f;
        RectangleF[] parts = {
            new RectangleF(8.5f, 14.5f, 15f, 13.5f),   // main pad
            new RectangleF(2.5f, 10f, 7f, 8.5f),       // outer toes
            new RectangleF(22.5f, 10f, 7f, 8.5f),
            new RectangleF(8f, 3f, 7f, 9f),            // inner toes
            new RectangleF(17f, 3f, 7f, 9f) };
        SmoothingMode old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(ox, oy, 32 * s, 32 * s), c1, c2, 60f))
        using (Pen pen = new Pen(Color.FromArgb(150, 20, 10, 35), 1.2f * s))
            foreach (RectangleF r in parts)
            {
                RectangleF q = new RectangleF(ox + r.X * s, oy + r.Y * s, r.Width * s, r.Height * s);
                g.FillEllipse(b, q); if (edge) g.DrawEllipse(pen, q);
            }
        g.SmoothingMode = old;
    }
    public static Bitmap PawBitmap(int size, Color c1, Color c2)
    {
        Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp)) { g.Clear(Color.Transparent); Paw(g, new RectangleF(size * 0.02f, size * 0.02f, size * 0.96f, size * 0.96f), c1, c2, true); }
        return bmp;
    }
    public static GraphicsPath Round(RectangleF r, float rad)
    {
        float d = rad * 2; GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}

static class Power
{
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
    public const string LowGuid = "77777777-7777-7777-7777-777777777777";
    public const string DeskGuid = "77777777-7777-7777-7777-777777777778";
    public static string Get()
    {
        IntPtr p; if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return "";
        Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid)); LocalFree(p); return g.ToString();
    }
    public static bool Set(string s) { Guid g = new Guid(s); return PowerSetActiveScheme(IntPtr.Zero, ref g) == 0; }
    public static bool Exists(string s)
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\" + s))
                return k != null;
        }
        catch { return false; }
    }
}

// Finds games that are not in the list: the foreground program counts as a game if it lives in a
// game library folder (Steam, Epic, Riot, Xbox, GOG, EA, Ubisoft, ...\Games\) or runs fullscreen,
// and is not a known launcher / browser / player. Checked on the foreground window only (cheap).
static class GameDetect
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cb; public RECT mon; public RECT work; public uint flags; }

    static readonly string[] Libraries = new string[] { @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\xboxgames\", @"\gog galaxy\games\", @"\gog games\", @"\ea games\", @"\electronic arts\", @"\ubisoft game launcher\games\", @"\battle.net\", @"\games\" };
    static readonly string[] NotGames = new string[] { "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "epiconlineservicesuserhelper", "riotclientservices", "riotclientux", "riotclientuxrender", "riot client", "unrealcefsubprocess", "crashreportclient", "easyanticheat", "easyanticheat_eos", "beservice", "vgtray", "battle.net", "agent", "eadesktop", "upc", "galaxyclient",
        "explorer", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "vlc", "mpc-hc64", "mpc-be64", "potplayermini64", "mpv", "spotify", "discord", "obs64", "applicationframehost", "textinputhost", "searchhost", "startmenuexperiencehost", "shellexperiencehost", "lockapp", "powershell", "cmd", "windowsterminal", "code", "devenv", "notepad", "puppytool", "msiafterburner", "rawaccel", "taskmgr", "systemsettings" };

    // never games: anything from Vain (Vain Tools / Toolbox / Governor - their window can cover the
    // whole screen and looked "fullscreen"), plus the user's "Never a game" list from settings
    public static List<string> UserIgnore = new List<string>();
    public static bool Ignored(string name, string pathLower)
    {
        string low = (name ?? "").ToLowerInvariant();
        if (low.Contains("vain") || (pathLower ?? "").Contains(@"\vain")) return true;   // 3.30.0: the path check never matched (a stray control character)
        foreach (string u in UserIgnore) if (string.Equals(u, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public static int ForegroundPid() { uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return (int)pid; }
    public static string PathOf(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, (uint)pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        try { System.Text.StringBuilder sb = new System.Text.StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : ""; }
        finally { CloseHandle(h); }
    }
    static bool Fullscreen(IntPtr w)
    {
        System.Text.StringBuilder sb = new System.Text.StringBuilder(64); GetClassName(w, sb, 64);
        string c = sb.ToString(); if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return false;
        RECT r; MONITORINFO mi = new MONITORINFO(); mi.cb = Marshal.SizeOf(typeof(MONITORINFO));
        return GetWindowRect(w, out r) && GetMonitorInfo(MonitorFromWindow(w, 2), ref mi) && r.L <= mi.mon.L && r.T <= mi.mon.T && r.R >= mi.mon.R && r.B >= mi.mon.B;
    }
    // returns "name|pid" of a detected game, or ""
    public static string Detect()
    {
        IntPtr w = GetForegroundWindow(); if (w == IntPtr.Zero) return "";
        uint pid; GetWindowThreadProcessId(w, out pid); if (pid == 0) return "";
        string path = PathOf((int)pid); if (path.Length == 0) return "";
        string name = Path.GetFileNameWithoutExtension(path), low = name.ToLowerInvariant(), lp = path.ToLowerInvariant();
        if (Array.IndexOf(NotGames, low) >= 0 || low.StartsWith("easyanticheat") || low.StartsWith("riotclient") || lp.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant()) || Ignored(name, lp)) return "";
        bool lib = false; foreach (string l in Libraries) if (lp.Contains(l)) { lib = true; break; }
        if (lib || Fullscreen(w)) return name + "|" + pid;
        return "";
    }
}

class Config
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PUPPYOS");
    public static readonly string FilePath = Path.Combine(Root, "puppytool.json");
    public string Mode = "Auto";
    public List<string> Games = new List<string>(new string[] { "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping", "javaw" });
    public int SwitchBack = 30;
    public bool CloseApps = false;
    public bool ReopenApps = false;
    public List<string> CloseList = new List<string>(new string[] { "EpicGamesLauncher", "EpicWebHelper", "steam", "steamwebhelper" });
    public bool MatchReport = false;
    public bool ThreadBoost = true;
    public List<string> HighGames = new List<string>();
    public List<string> NotGames = new List<string>();     // "Never a game": auto-detect skips these
    public bool TimerOn = false; public bool TimerTested = false; public int TimerRes = 0;
    public bool Core0Owned = false;   // PUPPYTOOL set the core-0 reservation (so it may remove it again)
    public bool FootstepEq = true;    // Equalizer APO footstep preset while a game runs (only if Equalizer APO is installed)   // 100-ns units, 0 = no gain found   // games PUPPYTOOL gave High priority (IFEO), removed when Thread boost is switched off
    public string TrinityDir = "";    // PUPPYTRINITY folder when it isn't the default (%LOCALAPPDATA%\Programs\PUPPYTRINITY)
    public bool GhAsked = false;      // GitHub token window shown once after install
    public DateTime Stamp = DateTime.MinValue;
    static List<string> Names(object o)
    {
        List<string> l = new List<string>();
        ArrayList a = o as ArrayList; if (a == null) return l;
        foreach (object x in a) if (x != null && x.ToString().Trim().Length > 0) l.Add(x.ToString().Trim().Replace(".exe", ""));
        return l;
    }
    static bool Flag(Dictionary<string, object> d, string k, bool def) { return d.ContainsKey(k) && d[k] != null ? Convert.ToBoolean(d[k]) : def; }

    public static Config Load()
    {
        Config c = new Config();
        try
        {
            if (!File.Exists(FilePath)) return c;
            c.Stamp = File.GetLastWriteTimeUtc(FilePath);
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath));
            if (d.ContainsKey("mode") && d["mode"] != null) c.Mode = d["mode"].ToString();
            if (d.ContainsKey("switchBackSeconds") && d["switchBackSeconds"] != null) c.SwitchBack = Convert.ToInt32(d["switchBackSeconds"]);
            if (d.ContainsKey("games") && d["games"] is ArrayList) c.Games = Names(d["games"]);
            if (d.ContainsKey("closeList") && d["closeList"] is ArrayList) c.CloseList = Names(d["closeList"]);
            c.CloseApps = Flag(d, "closeApps", false); c.ReopenApps = Flag(d, "reopenApps", false); c.MatchReport = Flag(d, "matchReport", false); c.ThreadBoost = Flag(d, "threadBoost", true);
            if (d.ContainsKey("highGames") && d["highGames"] is ArrayList) c.HighGames = Names(d["highGames"]);
            if (d.ContainsKey("notGames") && d["notGames"] is ArrayList) c.NotGames = Names(d["notGames"]);
            c.TimerOn = Flag(d, "timerOn", false); c.TimerTested = Flag(d, "timerTested", false); c.Core0Owned = Flag(d, "core0Owned", false);
            c.FootstepEq = Flag(d, "footstepEq", true); c.GhAsked = Flag(d, "ghAsked", false);
            if (d.ContainsKey("trinityDir") && d["trinityDir"] != null) c.TrinityDir = d["trinityDir"].ToString();
            if (d.ContainsKey("timerRes") && d["timerRes"] != null) c.TimerRes = Convert.ToInt32(d["timerRes"]);
        }
        catch { }
        return c;
    }
    public void Save()
    {
        try
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["mode"] = Mode; d["games"] = Games; d["switchBackSeconds"] = SwitchBack;
            d["closeApps"] = CloseApps; d["closeList"] = CloseList; d["reopenApps"] = ReopenApps; d["matchReport"] = MatchReport; d["threadBoost"] = ThreadBoost; d["highGames"] = HighGames; d["notGames"] = NotGames; d["timerOn"] = TimerOn; d["timerTested"] = TimerTested; d["timerRes"] = TimerRes; d["core0Owned"] = Core0Owned;  d["footstepEq"] = FootstepEq;
            d["trinityDir"] = TrinityDir; d["ghAsked"] = GhAsked;
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d));
            Stamp = File.GetLastWriteTimeUtc(FilePath);
        }
        catch { }
    }
    public static string CleanSummary()
    {
        try
        {
            string f = Path.Combine(Root, "puppytool-clean.json");
            if (!File.Exists(f)) return "Cleaner: not run yet";
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f).TrimStart('\uFEFF'));
            return "Last clean: " + d["last"] + "  \u2022  " + d["freedMB"] + " MB freed";
        }
        catch { return "Cleaner: -"; }
    }
    public static string LastMatch = "", LastFps = "";
}

static class Log
{
    public static void W(string m)
    {
        try { File.AppendAllText(Path.Combine(Config.Root, "puppytool.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + Environment.NewLine); } catch { }
    }
}

// ---------------------------------------------------------------- HUD controls
// 3.30.0: cleaner HUD - tabs Home / Config / Tools / RPC, switches for on/off settings, puppy theme
class VButton : Control
{
    public bool Selected; public string Sub = ""; public Color Dot = Color.Empty;
    public bool Toggle; public bool On;     // on/off setting: a switch on the right
    public bool Tab;                        // tab bar: a pill when selected
    bool hover, down;
    public VButton() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; Cursor = Cursors.Hand; }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        if (Tab)
        {
            if (Selected) using (GraphicsPath p = Theme.Round(r, Height / 2f - 1)) using (LinearGradientBrush lb = new LinearGradientBrush(r, Theme.Low, Theme.Accent, 0f)) g.FillPath(lb, p);
            else if (hover) using (GraphicsPath p = Theme.Round(r, Height / 2f - 1)) using (SolidBrush hb = new SolidBrush(Theme.PanelHi)) g.FillPath(hb, p);
            sf.Alignment = StringAlignment.Center;
            using (Font f = new Font("Segoe UI Semibold", 9f)) using (SolidBrush tb = new SolidBrush(Selected ? Color.White : (hover ? Theme.Text : Theme.Muted)))
                g.DrawString(Text, f, tb, new RectangleF(0, 0, Width, Height), sf);
            return;
        }
        bool hi = Selected || (Toggle && On);
        using (GraphicsPath p = Theme.Round(r, 10))
        {
            Color fill = down ? Theme.PanelHi : (hover ? Color.FromArgb(38, 22, 63) : Theme.Panel);
            if (Selected && !down) fill = Color.FromArgb(56, 30, 96);
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            if (hi) using (LinearGradientBrush lb = new LinearGradientBrush(r, Theme.Low, Theme.Accent, 0f)) using (Pen pen = new Pen(lb, 1.4f)) g.DrawPath(pen, p);
            else using (Pen pen = new Pen(hover ? Color.FromArgb(110, Theme.Accent) : Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        float x = 13;
        if (Dot != Color.Empty) { using (SolidBrush db = new SolidBrush(Dot)) g.FillEllipse(db, x, Height / 2f - 4, 8, 8); x += 15; }
        float right = Toggle ? 50 : 10;
        using (Font f = new Font("Segoe UI Semibold", 9.5f))
        using (Font fs = new Font("Segoe UI", 8f))
        using (SolidBrush tb = new SolidBrush(Theme.Text))
        using (SolidBrush mb = new SolidBrush(Theme.Muted))
        {
            if (Sub.Length > 0)
            {
                g.DrawString(Text, f, tb, new RectangleF(x, 3, Width - x - right, Height / 2f), sf);
                g.DrawString(Sub, fs, mb, new RectangleF(x, Height / 2f - 3, Width - x - right, Height / 2f), sf);
            }
            else g.DrawString(Text, f, tb, new RectangleF(x, 0, Width - x - right, Height), sf);
        }
        if (Toggle)
        {
            RectangleF tr = new RectangleF(Width - 44, Height / 2f - 8, 32, 16);
            using (GraphicsPath tp = Theme.Round(tr, 8))
            {
                if (On) using (LinearGradientBrush lb = new LinearGradientBrush(tr, Theme.Low, Theme.Accent2, 0f)) g.FillPath(lb, tp);
                else using (SolidBrush ob = new SolidBrush(Color.FromArgb(64, 44, 96))) g.FillPath(ob, tp);
            }
            using (SolidBrush kb = new SolidBrush(On ? Color.White : Theme.Muted)) g.FillEllipse(kb, On ? tr.Right - 14 : tr.X + 2, tr.Y + 2, 12, 12);
        }
    }
}

// section title with a little paw and a hairline
class SectionTitle : Control
{
    public SectionTitle(string t, int x, int y, int w)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Text = t; Location = new Point(x, y); Size = new Size(w, 18);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float u = Height / 18f;
        Theme.Paw(g, new RectangleF(1, 3 * u, 11 * u, 11 * u), Theme.Low, Theme.Accent, false);
        using (Font f = new Font("Segoe UI Semibold", 7.5f)) using (SolidBrush b = new SolidBrush(Theme.Accent2))
        {
            g.DrawString(Text, f, b, 16 * u, 2 * u);
            float w = g.MeasureString(Text, f).Width + 22 * u;
            using (Pen p = new Pen(Theme.Line, 1f)) g.DrawLine(p, w, Height / 2f + 1, Width - 2, Height / 2f + 1);
        }
    }
}

// status card on Home
class StatusCard : Control
{
    public string Title = "", Detail = ""; public Color DotColor = Theme.Low;
    public StatusCard() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true); BackColor = Color.Transparent; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float u = Height / 62f;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath p = Theme.Round(r, 12 * u))
        {
            using (LinearGradientBrush lb = new LinearGradientBrush(r, Color.FromArgb(48, 20, 62), Theme.Panel, 0f)) g.FillPath(lb, p);
            using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        using (SolidBrush glow = new SolidBrush(Color.FromArgb(60, DotColor))) g.FillEllipse(glow, 11 * u, 13 * u, 16 * u, 16 * u);
        using (SolidBrush db = new SolidBrush(DotColor)) g.FillEllipse(db, 15 * u, 17 * u, 8 * u, 8 * u);
        using (Font f = new Font("Segoe UI Semibold", 12f)) using (SolidBrush tb = new SolidBrush(Theme.Text)) g.DrawString(Title, f, tb, 32 * u, 8 * u);
        StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font f = new Font("Segoe UI", 8.5f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(Detail, f, mb, new RectangleF(33 * u, 36 * u, Width - 44 * u, 18 * u), sf);
        Theme.Paw(g, new RectangleF(Width - 46 * u, 12 * u, 36 * u, 36 * u), Color.FromArgb(70, Theme.Low), Color.FromArgb(70, Theme.Accent), false);
    }
}

// what Discord will show (roughly) - updated every 2 s
class RpcPreview : Control
{
    public string Details = "", State = "", Status = ""; public DateTime Start = DateTime.MinValue; public int Type; public bool Shown;
    public RpcPreview() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true); BackColor = Color.Transparent; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float u = Height / 132f;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath p = Theme.Round(r, 12 * u))
        {
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        string head = Type == 2 ? "LISTENING TO" : Type == 3 ? "WATCHING" : Type == 5 ? "COMPETING IN" : "PLAYING";
        using (Font hf = new Font("Segoe UI Semibold", 7.5f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(Shown ? head : "NOTHING SHOWN", hf, mb, 14 * u, 10 * u);
        RectangleF img = new RectangleF(14 * u, 32 * u, 76 * u, 76 * u);
        using (GraphicsPath ip = Theme.Round(img, 10 * u)) using (SolidBrush ib = new SolidBrush(Theme.PanelHi)) g.FillPath(ib, ip);
        Theme.Paw(g, new RectangleF(img.X + 10 * u, img.Y + 10 * u, img.Width - 20 * u, img.Height - 20 * u), Theme.Low, Theme.Accent, true);
        float x = 104 * u, w = Width - x - 12 * u;
        StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font tf = new Font("Segoe UI Semibold", 10f)) using (Font f = new Font("Segoe UI", 8.5f))
        using (SolidBrush tb = new SolidBrush(Theme.Text)) using (SolidBrush mb = new SolidBrush(Theme.Muted))
        {
            g.DrawString("PUPPYOS", tf, tb, new RectangleF(x, 34 * u, w, 20 * u), sf);
            if (!Shown) { g.DrawString(Status, f, mb, new RectangleF(x, 56 * u, w, 50 * u)); return; }
            g.DrawString(Details, f, tb, new RectangleF(x, 56 * u, w, 18 * u), sf);
            g.DrawString(State, f, tb, new RectangleF(x, 74 * u, w, 18 * u), sf);
            if (Start != DateTime.MinValue)
            {
                TimeSpan t = DateTime.Now - Start; if (t.TotalSeconds < 0) t = TimeSpan.Zero;
                string el = (t.TotalHours >= 1 ? ((int)t.TotalHours).ToString() + ":" + t.Minutes.ToString("00") : t.Minutes.ToString()) + ":" + t.Seconds.ToString("00") + " elapsed";
                g.DrawString(el, f, mb, new RectangleF(x, 92 * u, w, 18 * u), sf);
            }
        }
    }
}

class Hud : Form
{
    readonly TrayApp app;
    VButton bAuto, bLow, bDesk, bClose, bReport, bBoost, bTimer, bEq, bRpcHome, bRpcTab, bTray;
    StatusCard card; RpcPreview preview; Label footer, rpcStatus;
    readonly VButton[] tabs = new VButton[4];
    readonly Panel[] pages = new Panel[4];
    readonly Dictionary<string, VButton> toolBtns = new Dictionary<string, VButton>();
    string version = "";
    public DateTime HiddenAt = DateTime.MinValue;
    public Hud(TrayApp a)
    {
        app = a;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Size = new Size(380, 706); KeyPreview = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        try { version = File.ReadAllText(Path.Combine(Config.Root, @"PUPPYTOOL\version.txt")).Trim(); } catch { }

        Label title = new Label(); title.Text = "PUPPYTOOL"; title.Font = new Font("Segoe UI Semibold", 16f); title.ForeColor = Theme.Text; title.BackColor = Color.Transparent; title.AutoSize = true; title.Location = new Point(58, 12);
        Label sub = new Label(); sub.Text = (version.Length > 0 ? "v" + version + "  \u2022  " : "") + "who's a good boy?"; sub.Font = new Font("Segoe UI", 8.5f); sub.ForeColor = Theme.Muted; sub.BackColor = Color.Transparent; sub.AutoSize = true; sub.Location = new Point(61, 42);
        Controls.Add(title); Controls.Add(sub);

        string[] names = { "Home", "Config", "Tools", "RPC" };
        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            VButton t = new VButton(); t.Tab = true; t.Text = names[i]; t.Location = new Point(20 + i * 86, 73); t.Size = new Size(82, 28);
            t.Click += delegate { ShowTab(idx); };
            Controls.Add(t); tabs[i] = t;
            Panel p = new Panel(); p.Location = new Point(0, 116); p.Size = new Size(380, 530); p.BackColor = Theme.Bg; p.Visible = i == 0;
            Controls.Add(p); pages[i] = p;
        }

        // ---- Home: status, power plan, game mode, quick actions
        Panel h = pages[0];
        card = new StatusCard(); card.Location = new Point(16, 0); card.Size = new Size(348, 62); h.Controls.Add(card);
        Sec(h, "POWER PLAN", 74);
        bAuto = Btn(h, "Auto", "game mode", 16, 94, 110, 46, delegate { app.SetMode("Auto"); });
        bLow = Btn(h, "Low Latency", "always", 135, 94, 110, 46, delegate { app.SetMode("LowLatency"); });
        bDesk = Btn(h, "Quiet", "desktop plan", 254, 94, 110, 46, delegate { app.SetMode("Desktop"); });
        bLow.Dot = Theme.Low; bDesk.Dot = Theme.Desk;
        Sec(h, "GAME MODE", 152);
        bBoost = Sw(h, "Thread boost", 16, 172, delegate { app.ToggleBoost(); });
        bClose = Sw(h, "Close apps", 194, 172, delegate { app.ToggleClose(); });
        bReport = Sw(h, "Match report", 16, 224, delegate { app.ToggleReport(); });
        bTimer = Sw(h, "Timer res", 194, 224, delegate { app.ToggleTimer(); });
        bEq = Sw(h, "Footstep EQ", 16, 276, delegate { app.Action("eq"); });
        bRpcHome = Sw(h, "Discord RPC", 194, 276, delegate { app.ToggleRpc(); });
        Sec(h, "QUICK", 334);
        Act(h, "Clean now", "temp + caches", "clean", 16, 354);
        Act(h, "Flush DNS", "network", "dns", 194, 354);
        Act(h, "Check PUPPYOS", "what is applied", "check", 16, 406);
        Act(h, "Repair PUPPYOS", "re-apply tweaks", "repair", 194, 406);
        Sec(h, "TASKBAR", 462);
        bTray = Btn(h, "Tray customization", "media bar, sensors, batteries", 16, 482, 348, 44, delegate { app.Action("tray"); });

        // ---- Config: everything that tunes the PC (display, NVIDIA, BIOS, input, audio)
        Panel c = pages[1];
        Sec(c, "DISPLAY", 0);
        Tl(c, "cru", "CRU", "fastscan profile", 16, 20);
        Tl(c, "restart64", "Restart64", "apply CRU, no reboot", 194, 20);
        Sec(c, "NVIDIA", 76);
        Tl(c, "nvprofile", "NVIDIA profile", "re-import PUPPYOS", 16, 96);
        Tl(c, "nvpi", "Profile Inspector", "NVIDIA profiles", 194, 96);
        Tl(c, "nvtoolkit", "NvToolKit", "NVIDIA driver (lxeoz)", 16, 148);
        Tl(c, "nvclean", "NVCleanstall", "driver installer", 194, 148);
        Act(c, "Driver modder", "barebone NVIDIA driver", "driver", 16, 200);
        Tl(c, "afterburner", "Afterburner", "GPU tune + fans", 194, 200);
        Sec(c, "BIOS", 256);
        Tl(c, "biosedit", "BiosEditor", "BIOS settings (lxeoz)", 16, 276);
        Tl(c, "scewin", "SCEWIN export", "hidden BIOS dump", 194, 276);
        Sec(c, "INPUT & AUDIO", 332);
        Tl(c, "rawaccel", "Raw Accel", "mouse curve", 16, 352);
        Act(c, "Mouse tuner", "finds your best curve", "curves", 194, 352);
        Act(c, "Footstep EQ setup", "install / re-attach", "eqsetup", 16, 404);
        Act(c, "Timer test", "find the best resolution", "timertest", 194, 404);
        Note(c, "Tools check their official page for a newer version first, then open." + Environment.NewLine + "New lxeoz versions open their VirusTotal report first.", 462);

        // ---- Tools: apps, backups, PUPPYTOOL itself
        Panel t2 = pages[2];
        Sec(t2, "APPS", 0);
        Tl(t2, "hwinfo", "HWiNFO", "sensors", 16, 20);
        Tl(t2, "trinity", "PUPPYTRINITY", "art finder", 194, 20);
        Act(t2, "PUPPYOS Manual", "open folder", "manual", 16, 72);
        Act(t2, "Logs", "PUPPYOS data folder", "logs", 194, 72);
        Sec(t2, "BACKUP & DATA", 128);
        Act(t2, "Back up", "BIOS, curves, GPU", "backup", 16, 148);
        Act(t2, "Restore", "from last backup", "restore", 194, 148);
        Act(t2, "Match diary", "best settings so far", "diary", 16, 200);
        Act(t2, "Settings", "games, apps to close", "games", 194, 200);
        Sec(t2, "PUPPYTOOL", 256);
        Act(t2, "GitHub updates", "token, check now", "github", 16, 276);
        Act(t2, "More...", "rollback, exit", "more", 194, 276);
        Sec(t2, "DIAGNOSTICS", 332);
        Act(t2, "Latency check", "DPC / ISR, drivers", "latency", 16, 352);
        Act(t2, "Thread boost log", "what it moved, why", "boostlog", 194, 352);

        // ---- RPC: Discord Rich Presence
        Panel rp = pages[3];
        Sec(rp, "DISCORD RICH PRESENCE", 0);
        bRpcTab = new VButton(); bRpcTab.Toggle = true; bRpcTab.Text = "Discord RPC"; bRpcTab.Location = new Point(16, 20); bRpcTab.Size = new Size(228, 50);
        bRpcTab.Click += delegate { app.ToggleRpc(); }; rp.Controls.Add(bRpcTab);
        VButton cust = new VButton(); cust.Text = "Customize"; cust.Sub = "what it says"; cust.Location = new Point(252, 20); cust.Size = new Size(112, 50);
        cust.Click += delegate { app.OpenRpcForm(); }; rp.Controls.Add(cust);
        rpcStatus = new Label(); rpcStatus.Font = new Font("Segoe UI", 8.5f); rpcStatus.ForeColor = Theme.Muted; rpcStatus.BackColor = Color.Transparent; rpcStatus.AutoSize = false; rpcStatus.Size = new Size(348, 34); rpcStatus.Location = new Point(18, 78);
        rp.Controls.Add(rpcStatus);
        Sec(rp, "PREVIEW", 118);
        preview = new RpcPreview(); preview.Location = new Point(16, 138); preview.Size = new Size(348, 132); rp.Controls.Add(preview);
        Sec(rp, "SETUP", 284);
        VButton exp = Btn(rp, "Save paw image", "1024 px, for Discord", 16, 304, 170, 46, delegate { app.ExportPaw(); });
        VButton dev = Btn(rp, "Discord apps", "developer portal", 194, 304, 170, 46, delegate { app.OpenUrl("https://discord.com/developers/applications"); });
        Note(rp, "One time: Discord Developer Portal > New Application (name it PUPPYOS - that name is" + Environment.NewLine +
                 "the title). Copy its Application ID into Customize. Rich Presence > Art Assets:" + Environment.NewLine +
                 "upload the paw image named  paw . Discord > Settings > Activity Privacy: share" + Environment.NewLine +
                 "your activity. Buttons show for others, never on your own profile.", 360);

        footer = new Label(); footer.Font = new Font("Segoe UI", 8f); footer.ForeColor = Theme.Muted; footer.AutoSize = false; footer.Size = new Size(344, 36); footer.Location = new Point(18, 662); footer.BackColor = Color.Transparent;
        Controls.Add(footer);
        Deactivate += delegate { HiddenAt = DateTime.Now; Hide(); };
        KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Hide(); };
        ShowTab(0);

        // DPI: the layout is in 96-dpi pixels; fonts (points) already scale, so scale positions/sizes
        float k = 1f;
        using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
        if (k > 1.01f) Scale(new SizeF(k, k));
        Region = new Region(Theme.Round(new RectangleF(0, 0, Width, Height), 16 * k));
    }
    void Sec(Panel p, string text, int y) { p.Controls.Add(new SectionTitle(text, 18, y, 346)); }
    VButton Btn(Panel p, string text, string sub, int x, int y, int w, int h, EventHandler click)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub; b.Location = new Point(x, y); b.Size = new Size(w, h); b.Click += click;
        p.Controls.Add(b); return b;
    }
    VButton Sw(Panel p, string text, int x, int y, EventHandler click) { VButton b = Btn(p, text, "", x, y, 170, 46, click); b.Toggle = true; return b; }
    void Act(Panel p, string text, string sub, string id, int x, int y) { Btn(p, text, sub, x, y, 170, 46, delegate { app.Action(id); }); }
    void Tl(Panel p, string id, string text, string sub, int x, int y) { VButton b = Btn(p, text, sub, x, y, 170, 46, delegate { app.Tool(id); }); b.Tag = sub; toolBtns[id] = b; }
    void Note(Panel p, string text, int y)
    {
        Label l = new Label(); l.Text = text; l.Font = new Font("Segoe UI", 8f); l.ForeColor = Theme.Muted; l.BackColor = Color.Transparent; l.AutoSize = true; l.Location = new Point(18, y);
        p.Controls.Add(l);
    }
    static readonly string[] Updatable = new string[] { "biosedit", "nvtoolkit", "nvpi", "nvclean", "cru", "hwinfo" };
    void ShowTab(int i)
    {
        for (int j = 0; j < 4; j++) { tabs[j].Selected = j == i; tabs[j].Invalidate(); pages[j].Visible = j == i; }
        if (i == 1 || i == 2)
        {
            string tr = Path.Combine(Config.Root, "Tools");
            foreach (KeyValuePair<string, VButton> kv in toolBtns)
            {
                string id = kv.Key, v = "";
                if (id == "trinity") { kv.Value.Sub = File.Exists(Trinity.Exe(app.Cfg)) ? "art finder  \u2022  auto-update" : "downloads on first click"; kv.Value.Invalidate(); continue; }
                if (Array.IndexOf(Updatable, id) < 0) continue;
                try { string f = Path.Combine(Path.Combine(tr, id), "version.txt"); if (File.Exists(f)) v = File.ReadAllText(f).Trim(); } catch { }
                kv.Value.Sub = v.Length > 0 ? (v.StartsWith("v") ? v : "v" + v) + "  \u2022  auto-update" : "downloads on first click";
                kv.Value.Invalidate();
            }
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpiScale();
        using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, 0, Width, 4), Theme.Low, Theme.Accent, 0f)) g.FillRectangle(lb, 0, 0, Width, (int)(4 * k));
        Theme.Paw(g, new RectangleF(16 * k, 14 * k, 36 * k, 36 * k), Theme.Low, Theme.Accent, true);
        // tab bar
        using (GraphicsPath tp = Theme.Round(new RectangleF(16 * k, 69 * k, 348 * k, 36 * k), 18 * k)) using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, tp);
        using (Pen p = new Pen(Theme.Line, 1f)) g.DrawLine(p, 18 * k, 652 * k, Width - 18 * k, 652 * k);
        using (Pen p = new Pen(Color.FromArgb(80, Theme.Accent), 1.5f)) using (GraphicsPath gp = Theme.Round(new RectangleF(0.75f, 0.75f, Width - 2.5f, Height - 2.5f), 16 * k)) g.DrawPath(p, gp);
    }
    float DeviceDpiScale() { using (Graphics g = CreateGraphics()) return g.DpiX / 96f; }
    static bool core0Checked = false, core0Active = false;
    static bool Core0Active { get { if (!core0Checked) { core0Checked = true; core0Active = Core0.Active(); } return core0Active; } }
    public void Refresh2(string plan, string why, bool low, Config c)
    {
        string mode = c.Mode;
        card.Title = plan; card.Detail = why; card.DotColor = low ? Theme.Low : Theme.Desk; card.Invalidate();
        bAuto.Selected = mode == "Auto"; bLow.Selected = mode == "LowLatency"; bDesk.Selected = mode == "Desktop";
        bClose.On = c.CloseApps; bClose.Sub = c.CloseList.Count + " apps closed in games";
        bReport.On = c.MatchReport; bReport.Sub = c.MatchReport ? "recording games" : "frame times + latency";
        bBoost.On = c.ThreadBoost; bBoost.Sub = !c.ThreadBoost ? "P-cores for the game" : (Booster.Active ? Booster.RestrainedCount + " placed, " + Booster.DemotedCount + " lowered" + (Booster.Spilling ? " (wide)" : "") : (Core0.Set && !Core0Active ? "reboot for core 0" : "core 0 free"));
        bTimer.On = c.TimerOn && c.TimerRes > 0;
        bTimer.Sub = TimerRes.Progress >= 0 ? "testing " + TimerRes.Progress + "%" : !c.TimerTested ? "click to test (3 min)" : c.TimerRes == 0 ? "no gain - stays off" : TimerRes.Ms(c.TimerRes) + " ms in games";
        if (bTray != null) bTray.Sub = "media bar, sensors, batteries  \u2022  " + TrayHost.Summary();
        bEq.On = TrayApp.EqReady && c.FootstepEq; bEq.Sub = !TrayApp.EqReady ? "click to set up" : (TrayApp.EqNeedsAttach ? "re-attach (Config)" : "Moondrop Lan, in games");
        foreach (VButton b in new VButton[] { bAuto, bLow, bDesk, bClose, bReport, bBoost, bTimer, bEq }) b.Invalidate();
        footer.Text = "\u2022 " + Config.CleanSummary() + (Config.LastMatch.Length > 0 ? Environment.NewLine + "\u2022 " + Config.LastMatch : "");
    }
    public void RefreshRpc(bool on, string status, bool shown, string details, string state, DateTime start, int type)
    {
        bRpcHome.On = on; bRpcTab.On = on;
        bRpcHome.Sub = on ? (status.StartsWith("Connected") ? "showing on Discord" : "waiting for Discord") : "show PUPPYOS on Discord";
        bRpcTab.Sub = on ? status.Split('\n')[0].Trim() : "off";
        rpcStatus.Text = on ? status : "Off - your Discord profile shows nothing from PUPPYTOOL.";
        preview.Shown = on && shown; preview.Status = on ? "Hidden while a game runs (your setting)." : "Turn it on to show this on your profile.";
        if (on && !shown) preview.Shown = false;
        preview.Details = details; preview.State = state; preview.Start = start; preview.Type = type;
        bRpcHome.Invalidate(); bRpcTab.Invalidate(); preview.Invalidate();
    }
    public void ShowNearTray()
    {
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Right - Width - 12, wa.Bottom - Height - 12);
        Show(); Activate();
    }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80; return cp; } } // TOOLWINDOW
}

class SettingsForm : Form
{
    TextBox games, apps, notGames; CheckBox reopen;
    string autoGame;
    public SettingsForm(Config c, string lastAuto)
    {
        autoGame = lastAuto;
        Text = "PUPPYTOOL settings"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(440, 566); TopMost = true;
        Controls.Add(Lbl("Games (power plan, app closer, match report) - process name, one per line.", 14, 12));
        Controls.Add(Lbl("Games in Steam/Epic/Riot/Xbox/GOG/EA/Ubisoft folders or running fullscreen are found automatically.", 14, 30, Theme.Muted));
        games = Box(14, 52, 300, 92, c.Games);
        Button addRun = SmallBtn("Add running game...", 322, 52); addRun.Click += delegate { PickRunning(); };
        Button addExe = SmallBtn("Add .exe file...", 322, 84); addExe.Click += delegate { PickExe(); };
        if (autoGame.Length > 0) { Button addAuto = SmallBtn("Add " + (autoGame.Length > 14 ? autoGame.Substring(0, 14) : autoGame), 322, 116); addAuto.Click += delegate { AddGame(autoGame); }; }
        Controls.Add(Lbl("Apps to close while a game runs - process name, one per line:", 14, 156));
        apps = Box(14, 178, 412, 150, c.CloseList);
        Controls.Add(Lbl("Ideas: EADesktop, Battle.net, upc (Ubisoft), GalaxyClient, OneDrive, Widgets", 14, 334, Theme.Muted));
        Controls.Add(Lbl("Launchers a running game needs are never closed (Epic for Fortnite, Riot for Valorant).", 14, 354, Theme.Muted));
        reopen = new CheckBox(); reopen.Text = "Reopen the closed apps (minimised) after the game"; reopen.Checked = c.ReopenApps;
        reopen.Location = new Point(14, 384); reopen.AutoSize = true; reopen.ForeColor = Theme.Text; Controls.Add(reopen);
        Controls.Add(Lbl("Never a game (auto-detect skips these; Vain apps are always skipped):", 14, 418));
        notGames = Box(14, 440, 300, 68, c.NotGames);
        if (autoGame.Length > 0) { Button ign = SmallBtn("Ignore " + (autoGame.Length > 11 ? autoGame.Substring(0, 11) : autoGame), 322, 440); ign.Click += delegate { AddTo(notGames, autoGame); }; }
        Button ok = new Button(); ok.Text = "Save"; ok.DialogResult = DialogResult.OK; ok.Location = new Point(250, 522); ok.Size = new Size(84, 30);
        Button no = new Button(); no.Text = "Cancel"; no.DialogResult = DialogResult.Cancel; no.Location = new Point(342, 522); no.Size = new Size(84, 30);
        foreach (Button b in new Button[] { ok, no }) { b.FlatStyle = FlatStyle.Flat; b.BackColor = Theme.PanelHi; b.ForeColor = Theme.Text; b.FlatAppearance.BorderColor = Theme.Accent; Controls.Add(b); }
        AcceptButton = ok; CancelButton = no;
    }
    Button SmallBtn(string t, int x, int y)
    {
        Button b = new Button(); b.Text = t; b.Location = new Point(x, y); b.Size = new Size(104, 28); b.FlatStyle = FlatStyle.Flat;
        b.BackColor = Theme.PanelHi; b.ForeColor = Theme.Text; b.FlatAppearance.BorderColor = Theme.Accent; b.Font = new Font("Segoe UI", 8f);
        Controls.Add(b); return b;
    }
    void AddGame(string n) { AddTo(games, n); }
    static void AddTo(TextBox box, string n)
    {
        n = n.Trim().Replace(".exe", ""); if (n.Length == 0) return;
        foreach (string l in Lines(box)) if (string.Equals(l, n, StringComparison.OrdinalIgnoreCase)) return;
        box.Text = (box.Text.TrimEnd() + Environment.NewLine + n).Trim();
    }
    void PickExe()
    {
        using (OpenFileDialog d = new OpenFileDialog())
        {
            d.Filter = "Game (*.exe)|*.exe"; d.Title = "Pick the game's .exe";
            if (d.ShowDialog(this) == DialogResult.OK) AddGame(Path.GetFileNameWithoutExtension(d.FileName));
        }
    }
    // list of running programs with a window - pick the game
    void PickRunning()
    {
        List<string> names = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0 && !names.Contains(p.ProcessName)) names.Add(p.ProcessName); } catch { }
            p.Dispose();
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        using (Form f = new Form())
        {
            f.Text = "Pick the running game"; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
            f.ClientSize = new Size(300, 340); f.BackColor = Theme.Bg; f.ForeColor = Theme.Text; f.MaximizeBox = false; f.MinimizeBox = false; f.TopMost = true;
            ListBox lb = new ListBox(); lb.Location = new Point(10, 10); lb.Size = new Size(280, 280); lb.BackColor = Theme.Panel; lb.ForeColor = Theme.Text; lb.BorderStyle = BorderStyle.FixedSingle;
            lb.Items.AddRange(names.ToArray());
            Button ok = new Button(); ok.Text = "Add"; ok.DialogResult = DialogResult.OK; ok.Location = new Point(206, 300); ok.Size = new Size(84, 30); ok.FlatStyle = FlatStyle.Flat; ok.BackColor = Theme.PanelHi;
            lb.DoubleClick += delegate { f.DialogResult = DialogResult.OK; f.Close(); };
            f.Controls.Add(lb); f.Controls.Add(ok); f.AcceptButton = ok;
            if (f.ShowDialog(this) == DialogResult.OK && lb.SelectedItem != null) AddGame(lb.SelectedItem.ToString());
        }
    }
    static Label Lbl(string t, int x, int y) { return Lbl(t, x, y, Theme.Text); }
    static Label Lbl(string t, int x, int y, Color col) { Label l = new Label(); l.Text = t; l.Location = new Point(x, y); l.AutoSize = true; l.ForeColor = col; return l; }
    TextBox Box(int x, int y, int w, int h, List<string> items)
    {
        TextBox b = new TextBox(); b.Multiline = true; b.ScrollBars = ScrollBars.Vertical; b.Location = new Point(x, y); b.Size = new Size(w, h);
        b.BackColor = Theme.Panel; b.ForeColor = Theme.Text; b.BorderStyle = BorderStyle.FixedSingle; b.Text = string.Join(Environment.NewLine, items.ToArray());
        Controls.Add(b); return b;
    }
    static List<string> Lines(TextBox b)
    {
        List<string> l = new List<string>();
        foreach (string x in b.Text.Split(new char[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries)) { string n = x.Trim().Replace(".exe", ""); if (n.Length > 0 && !l.Contains(n)) l.Add(n); }
        return l;
    }
    public void ApplyTo(Config c)
    {
        c.Games = Lines(games); c.CloseList = Lines(apps); c.ReopenApps = reopen.Checked; c.NotGames = Lines(notGames);
        List<string> ng = c.NotGames;
        c.Games.RemoveAll(delegate(string g) { foreach (string n in ng) if (string.Equals(n, g, StringComparison.OrdinalIgnoreCase)) return true; return false; });
    }
}

class DarkColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return Theme.Bg; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Bg; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Bg; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Bg; } }
    public override Color MenuBorder { get { return Theme.Accent; } }
    public override Color MenuItemBorder { get { return Theme.Accent; } }
    public override Color MenuItemSelected { get { return Theme.PanelHi; } }
    public override Color SeparatorDark { get { return Theme.PanelHi; } }
    public override Color SeparatorLight { get { return Theme.Bg; } }
    public override Color CheckBackground { get { return Theme.PanelHi; } }
    public override Color CheckSelectedBackground { get { return Theme.Accent; } }
    public override Color CheckPressedBackground { get { return Theme.Accent; } }
}

// ---------------------------------------------------------------- Discord Rich Presence
// Talks to the Discord app on this PC through its local pipe (\\.\pipe\discord-ipc-N), the same way
// every game's "Playing ..." status does. Needs your own (free) Discord application: its ID, and an
// art asset named "paw" for the picture. Nothing goes over the internet from PUPPYTOOL, no token,
// no self-bot - Discord shows it as normal Rich Presence. Never touches a game process.
class RpcSettings
{
    public static readonly string FilePath = Path.Combine(Config.Root, "discord-rpc.json");
    public bool On = false;
    public string AppId = "";
    public string Details = "Who's a good boy?", State = "Chilling on PUPPYOS";
    public string GameDetails = "Playing {game}", GameState = "PUPPYOS \u2022 {plan}";
    public bool HideInGame = false;
    public string LargeImage = "paw", LargeText = "PUPPYOS {version}", SmallImage = "", SmallText = "";
    public int Type = 0;     // 0 Playing, 2 Listening to, 3 Watching, 5 Competing in
    public int Timer = 2;    // 0 off, 1 since PUPPYTOOL started, 2 per game (desktop: since PUPPYTOOL started)
    public string B1Label = "", B1Url = "", B2Label = "", B2Url = "";
    public string SpotifyClientId = "";
    static string S(Dictionary<string, object> d, string k, string def) { return d.ContainsKey(k) && d[k] != null ? d[k].ToString() : def; }
    public static RpcSettings Load()
    {
        RpcSettings s = new RpcSettings();
        try
        {
            if (!File.Exists(FilePath)) return s;
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath));
            s.On = d.ContainsKey("on") && d["on"] != null && Convert.ToBoolean(d["on"]);
            s.AppId = S(d, "appId", ""); s.Details = S(d, "details", s.Details); s.State = S(d, "state", s.State);
            s.GameDetails = S(d, "gameDetails", s.GameDetails); s.GameState = S(d, "gameState", s.GameState);
            s.HideInGame = d.ContainsKey("hideInGame") && d["hideInGame"] != null && Convert.ToBoolean(d["hideInGame"]);
            s.LargeImage = S(d, "largeImage", s.LargeImage); s.LargeText = S(d, "largeText", s.LargeText);
            s.SmallImage = S(d, "smallImage", ""); s.SmallText = S(d, "smallText", "");
            if (d.ContainsKey("type") && d["type"] != null) s.Type = Convert.ToInt32(d["type"]);
            if (d.ContainsKey("timer") && d["timer"] != null) s.Timer = Convert.ToInt32(d["timer"]);
            s.B1Label = S(d, "b1Label", ""); s.B1Url = S(d, "b1Url", ""); s.B2Label = S(d, "b2Label", ""); s.B2Url = S(d, "b2Url", "");
            s.SpotifyClientId = S(d, "spotifyClientId", "");
        }
        catch (Exception ex) { Log.W("discord rpc settings: " + ex.Message); }
        return s;
    }
    public void Save()
    {
        try
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["on"] = On; d["appId"] = AppId; d["details"] = Details; d["state"] = State; d["gameDetails"] = GameDetails; d["gameState"] = GameState;
            d["hideInGame"] = HideInGame; d["largeImage"] = LargeImage; d["largeText"] = LargeText; d["smallImage"] = SmallImage; d["smallText"] = SmallText;
            d["type"] = Type; d["timer"] = Timer; d["b1Label"] = B1Label; d["b1Url"] = B1Url; d["b2Label"] = B2Label; d["b2Url"] = B2Url; d["spotifyClientId"] = SpotifyClientId;
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d));
        }
        catch (Exception ex) { Log.W("discord rpc settings: " + ex.Message); }
    }
    public static bool ValidId(string id) { if (id == null || id.Length < 15 || id.Length > 21) return false; foreach (char ch in id) if (ch < '0' || ch > '9') return false; return true; }
    static string Clip(string t, int max) { t = (t ?? "").Trim(); return t.Length > max ? t.Substring(0, max - 1) + "\u2026" : t; }
    static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    // the activity JSON for right now, or null = show nothing. out: what the preview shows
    public string Activity(bool inGame, Func<string, string> fill, DateTime appStart, DateTime gameStart, out string details, out string state, out DateTime start)
    {
        details = ""; state = ""; start = DateTime.MinValue;
        if (inGame && HideInGame) return null;
        Dictionary<string, object> a = new Dictionary<string, object>();
        if (Type == 2 || Type == 3 || Type == 5) a["type"] = Type;                  // first: removed again if Discord refuses it
        details = Clip(fill(inGame ? GameDetails : Details), 128); state = Clip(fill(inGame ? GameState : State), 128);
        if (details.Length >= 2) a["details"] = details; else details = "";
        if (state.Length >= 2) a["state"] = state; else state = "";
        if (Timer == 1 || Timer == 2) start = Timer == 2 && inGame ? gameStart : appStart;
        if (start != DateTime.MinValue)
        {
            Dictionary<string, object> ts = new Dictionary<string, object>();
            ts["start"] = (long)(start.ToUniversalTime() - Epoch).TotalSeconds; a["timestamps"] = ts;
        }
        Dictionary<string, object> art = new Dictionary<string, object>();
        string li = (LargeImage ?? "").Trim(), lt = Clip(fill(LargeText), 128), si = (SmallImage ?? "").Trim(), st = Clip(fill(SmallText), 128);
        if (li.Length > 0) { art["large_image"] = li; if (lt.Length >= 2) art["large_text"] = lt; }
        if (si.Length > 0) { art["small_image"] = si; if (st.Length >= 2) art["small_text"] = st; }
        if (art.Count > 0) a["assets"] = art;
        List<object> buttons = new List<object>();
        string[][] bs = { new string[] { B1Label, B1Url }, new string[] { B2Label, B2Url } };
        foreach (string[] b in bs)
        {
            string l = Clip(fill(b[0]), 32), u = (b[1] ?? "").Trim();
            if (l.Length == 0 || !(u.StartsWith("https://") || u.StartsWith("http://"))) continue;
            Dictionary<string, object> bd = new Dictionary<string, object>(); bd["label"] = l; bd["url"] = u.Length > 512 ? u.Substring(0, 512) : u; buttons.Add(bd);
        }
        if (buttons.Count > 0) a["buttons"] = buttons;
        return new JavaScriptSerializer().Serialize(a);
    }
}

static class DiscordRpc
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WaitNamedPipe(string name, uint timeout);
    static readonly object gate = new object();
    static bool wantOn; static string wantId = "", wantJson = null;
    static string sentId = "", sentJson = "\u0001", badId = "";
    static Thread worker; static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static System.IO.Pipes.NamedPipeClientStream pipe;
    static DateTime lastSend = DateTime.MinValue;
    static bool typeRefused = false;
    public static volatile string Status = "Off";
    static readonly int Pid = Process.GetCurrentProcess().Id;

    // called every 2 s with what should be shown; the worker thread does the talking
    public static void Set(bool on, string appId, string json)
    {
        bool changed;
        lock (gate) { changed = on != wantOn || appId != wantId || json != wantJson; wantOn = on; wantId = appId ?? ""; wantJson = json; }
        if (worker == null)
        {
            worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Discord RPC"; worker.Start();
        }
        if (changed) wake.Set();
    }
    public static void Shutdown() { lock (gate) { try { if (pipe != null) pipe.Dispose(); } catch { } pipe = null; } }
    static void Loop()
    {
        while (true)
        {
            wake.WaitOne(15000);
            bool on; string id, json;
            lock (gate) { on = wantOn; id = wantId; json = wantJson; }
            try
            {
                if (!on) { if (pipe != null) { Close(); Log.W("discord rpc: off"); } Status = "Off"; continue; }
                if (!RpcSettings.ValidId(id)) { Close(); Status = "Add your Discord Application ID (Customize)."; continue; }
                if (id == badId) continue;
                if (pipe != null && sentId != id) Close();
                if (pipe == null) { if (!Connect(id)) continue; sentJson = "\u0001"; typeRefused = false; }
                if (json == sentJson) continue;
                double wait = 4500 - (DateTime.Now - lastSend).TotalMilliseconds;    // Discord: 5 updates per 20 s
                if (wait > 0) Thread.Sleep((int)wait);
                lock (gate) { json = wantJson; }
                string send = json;
                if (send != null && typeRefused) send = System.Text.RegularExpressions.Regex.Replace(send, "^\\{\"type\":\\d+,?", "{");
                string err = Send(send);
                if (err.Length > 0 && send != null && !typeRefused && send.StartsWith("{\"type\":"))
                {
                    typeRefused = true;
                    send = System.Text.RegularExpressions.Regex.Replace(send, "^\\{\"type\":\\d+,?", "{");
                    err = Send(send);
                    if (err.Length == 0) Log.W("discord rpc: Discord refused the activity type - shown as Playing");
                }
                sentJson = json;
                if (err.Length > 0) { Status = "Discord rejected it: " + err; Log.W("discord rpc: " + err); }
                else Status = "Connected" + (user.Length > 0 ? " as " + user : "") + (json == null ? " - nothing shown right now" : " - showing on your profile") + (typeRefused ? " (as Playing)" : "");
            }
            catch (Exception ex) { Close(); Status = "Lost Discord - retrying every 15 s"; Log.W("discord rpc: " + ex.Message); }
        }
    }
    static string user = "";
    static bool Connect(string id)
    {
        bool any = false;
        for (int i = 0; i < 10; i++)
        {
            string name = "discord-ipc-" + i;
            if (!WaitNamedPipe(@"\\.\pipe\" + name, 20) && Marshal.GetLastWin32Error() == 2) continue;   // no such pipe
            any = true;
            System.IO.Pipes.NamedPipeClientStream p = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            try { p.Connect(1000); } catch { p.Dispose(); continue; }
            lock (gate) pipe = p;
            try
            {
                Write(0, "{\"v\":1,\"client_id\":\"" + id + "\"}");
                int op; string r = Read(out op);
                if (op == 1 && r.Contains("\"READY\""))
                {
                    sentId = id; user = Field(r, "global_name"); if (user.Length == 0) user = Field(r, "username");
                    Status = "Connected" + (user.Length > 0 ? " as " + user : ""); Log.W("discord rpc: connected (" + name + ")");
                    return true;
                }
                string msg = Field(r, "message");
                Close(); badId = id;
                Status = "Discord refused the Application ID" + (msg.Length > 0 ? ": " + msg : "") + " - check it in Customize.";
                Log.W("discord rpc: " + Status);
                return false;
            }
            catch (Exception ex) { Close(); Log.W("discord rpc: " + name + ": " + ex.Message); }
        }
        Status = any ? "Discord didn't answer - retrying every 15 s" : "Waiting for Discord (it isn't running)";
        return false;
    }
    static void Close() { lock (gate) { try { if (pipe != null) pipe.Dispose(); } catch { } pipe = null; } sentId = ""; }
    // "" = done, otherwise Discord's error message
    static string Send(string activity)
    {
        string nonce = Guid.NewGuid().ToString("N");
        Write(1, "{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":" + Pid + ",\"activity\":" + (activity ?? "null") + "},\"nonce\":\"" + nonce + "\"}");
        lastSend = DateTime.Now;
        for (int i = 0; i < 8; i++)
        {
            int op; string r = Read(out op);
            if (op == 3) { Write(4, r); continue; }                                    // ping -> pong
            if (op == 2) throw new IOException("Discord closed the connection " + Field(r, "message"));
            if (r.Contains(nonce)) return r.Contains("\"evt\":\"ERROR\"") ? (Field(r, "message").Length > 0 ? Field(r, "message") : "error") : "";
        }
        return "";
    }
    static void Write(int op, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] buf = new byte[8 + body.Length];
        BitConverter.GetBytes(op).CopyTo(buf, 0); BitConverter.GetBytes(body.Length).CopyTo(buf, 4); body.CopyTo(buf, 8);
        System.IO.Pipes.NamedPipeClientStream p = pipe; if (p == null) throw new IOException("not connected");
        p.Write(buf, 0, buf.Length); p.Flush();
    }
    static string Read(out int op)
    {
        byte[] h = ReadN(8); op = BitConverter.ToInt32(h, 0); int len = BitConverter.ToInt32(h, 4);
        if (len < 0 || len > (1 << 20)) throw new IOException("bad frame from Discord");
        return Encoding.UTF8.GetString(ReadN(len));
    }
    // reads with a 6 s limit, so a Discord that hangs can't freeze the worker
    static byte[] ReadN(int n)
    {
        byte[] b = new byte[n]; int o = 0;
        System.IO.Pipes.NamedPipeClientStream p = pipe; if (p == null) throw new IOException("not connected");
        while (o < n)
        {
            IAsyncResult ar = p.BeginRead(b, o, n - o, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(6000)) { Close(); throw new IOException("Discord didn't answer"); }
            int r = p.EndRead(ar); if (r <= 0) throw new IOException("Discord closed the connection");
            o += r;
        }
        return b;
    }
    static string Field(string json, string key)
    {
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(json ?? "", "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return m.Success ? System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value) : "";
    }
}

// Optional - Spotify's Web API only works for Spotify Premium accounts. Without it, Windows' media
// sessions (above) are used. Spotify account login (your own free Spotify developer app, PKCE - no client secret, no password
// in PUPPYTOOL). Reads only "what's playing" (user-read-currently-playing) every 5 s while the RPC
// uses <spotify>. Refresh token saved encrypted for your Windows account (DPAPI).
static class SpotifyApi
{
    public const string Redirect = "http://127.0.0.1:43821/callback";
    static readonly string TokenFile = Path.Combine(Config.Root, "spotify-token.bin");
    static readonly object gate = new object();
    static string access = "", refresh = "", song = "", artist = ""; static DateTime expires = DateTime.MinValue, fresh = DateTime.MinValue;
    static bool loaded = false;
    static Thread poller; static volatile bool wantPoll; static volatile string clientId = "";
    public static volatile string Status = "";
    public static bool LoggedIn { get { Load(); lock (gate) return refresh.Length > 0; } }
    static void Load()
    {
        lock (gate)
        {
            if (loaded) return; loaded = true;
            try { refresh = Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)).Trim(); } catch { }
        }
    }
    static void SaveRefresh()
    {
        try { File.WriteAllBytes(TokenFile, System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(refresh), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
        catch (Exception ex) { Log.W("spotify: token not saved: " + ex.Message); }
    }
    public static void Logout()
    {
        lock (gate) { access = ""; refresh = ""; song = ""; artist = ""; expires = DateTime.MinValue; fresh = DateTime.MinValue; loaded = true; }
        try { File.Delete(TokenFile); } catch { }
        Status = "Logged out"; Log.W("spotify: logged out");
    }
    // true = the account answered in the last 30 s (song "" = nothing playing)
    public static bool Current(out string so, out string ar)
    {
        lock (gate) { so = song; ar = artist; return (DateTime.Now - fresh).TotalSeconds < 30; }
    }
    static string Rand(int n)
    {
        const string abc = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        byte[] b = new byte[n]; using (System.Security.Cryptography.RNGCryptoServiceProvider r = new System.Security.Cryptography.RNGCryptoServiceProvider()) r.GetBytes(b);
        StringBuilder sb = new StringBuilder(); foreach (byte x in b) sb.Append(abc[x % abc.Length]); return sb.ToString();
    }
    static Dictionary<string, object> Json(string t) { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(t); }
    static Dictionary<string, object> Token(string form)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://accounts.spotify.com/api/token");
        r.Method = "POST"; r.ContentType = "application/x-www-form-urlencoded"; r.UserAgent = "PUPPYTOOL"; r.Timeout = 20000;
        byte[] b = Encoding.ASCII.GetBytes(form); r.ContentLength = b.Length;
        using (Stream st = r.GetRequestStream()) st.Write(b, 0, b.Length);
        try { using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) using (StreamReader sr = new StreamReader(resp.GetResponseStream())) return Json(sr.ReadToEnd()); }
        catch (WebException ex)
        {
            string body = ""; try { using (StreamReader sr = new StreamReader(ex.Response.GetResponseStream())) body = sr.ReadToEnd(); } catch { }
            throw new Exception("Spotify login: " + (body.Length > 0 ? body : ex.Message));
        }
    }
    static void Take(Dictionary<string, object> r)
    {
        lock (gate)
        {
            access = Convert.ToString(r["access_token"]);
            expires = DateTime.UtcNow.AddSeconds((r.ContainsKey("expires_in") ? Convert.ToDouble(r["expires_in"]) : 3600) - 60);
            if (r.ContainsKey("refresh_token") && r["refresh_token"] != null) { refresh = Convert.ToString(r["refresh_token"]); SaveRefresh(); }
        }
    }
    // opens the Spotify login in your browser; done("") = logged in, otherwise the problem.
    // 3.30.1: a tiny loopback-only listener (127.0.0.1:43821) instead of Windows' HttpListener, which
    // refused with "conflicts with an existing registration" when a login was already waiting -
    // a new login now always replaces the one before it.
    static System.Net.Sockets.TcpListener loginListener;
    public static void Login(string cid, Action<string> done)
    {
        System.Net.Sockets.TcpListener l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 43821);
        lock (gate)
        {
            if (loginListener != null) { try { loginListener.Stop(); } catch { } loginListener = null; Thread.Sleep(300); }
            loginListener = l;
        }
        Thread t = new Thread(delegate()
        {
            string err = "";
            try
            {
                try { l.Start(); }
                catch (System.Net.Sockets.SocketException) { throw new Exception("port 43821 is used by another program - reboot, then try again"); }
                string verifier = Rand(64), state = Rand(16), challenge;
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                    challenge = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                string url = "https://accounts.spotify.com/authorize?client_id=" + Uri.EscapeDataString(cid) + "&response_type=code&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                             "&code_challenge_method=S256&code_challenge=" + challenge + "&state=" + state + "&scope=" + Uri.EscapeDataString("user-read-currently-playing user-read-playback-state");
                Process.Start("explorer.exe", "\"" + url + "\"");
                DateTime end = DateTime.Now.AddMinutes(3);
                bool done2 = false; string fail = "";
                while (!done2)
                {
                    if (DateTime.Now > end) throw new Exception("no answer from the Spotify login within 3 minutes - try again");
                    bool pending;
                    try { pending = l.Pending(); } catch (InvalidOperationException) { throw new Exception("replaced by a newer login"); }
                    if (!pending) { Thread.Sleep(200); continue; }
                    // 3.30.2: one connection failing (browsers open empty "pre-connections") no longer ends the login
                    try
                    {
                        using (System.Net.Sockets.TcpClient c = l.AcceptTcpClient())
                        {
                            c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                            System.Net.Sockets.NetworkStream ns = c.GetStream();
                            StreamReader sr = new StreamReader(ns, Encoding.ASCII);
                            string first = sr.ReadLine() ?? "", line;
                            while ((line = sr.ReadLine()) != null && line.Length > 0) { }      // rest of the request headers
                            string[] parts = first.Split(' ');
                            string path = parts.Length > 1 ? parts[1] : "";
                            bool cb = path.StartsWith("/callback");
                            string title = "", detail = "";
                            if (cb)
                            {
                                Dictionary<string, string> q = new Dictionary<string, string>();
                                int qi = path.IndexOf('?');
                                if (qi >= 0)
                                    foreach (string kv in path.Substring(qi + 1).Split('&'))
                                    {
                                        int eq = kv.IndexOf('='); if (eq <= 0) continue;
                                        q[kv.Substring(0, eq)] = Uri.UnescapeDataString(kv.Substring(eq + 1).Replace('+', ' '));
                                    }
                                string code, st, e;
                                q.TryGetValue("code", out code); q.TryGetValue("state", out st); q.TryGetValue("error", out e);
                                Log.W("spotify login: callback " + (code != null ? "with a code" : "without a code") + ", state " + (st == state ? "matches" : "from another login") + (e != null ? ", error " + e : ""));
                                if (st != state)
                                {
                                    // a tab from an older Log in click - keep waiting for the newest one
                                    title = "This tab is from an older login"; detail = "Close it and use the tab from your latest Log in click (or click Log in again).";
                                }
                                else if (e != null || code == null)
                                {
                                    title = "Spotify login didn't work"; detail = "Spotify said: " + (e ?? "no code returned"); fail = detail; done2 = true;
                                }
                                else
                                {
                                    try
                                    {
                                        Take(Token("grant_type=authorization_code&code=" + Uri.EscapeDataString(code) + "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                                                   "&client_id=" + Uri.EscapeDataString(cid) + "&code_verifier=" + verifier));
                                        title = "PUPPYTOOL is connected to Spotify"; detail = "You can close this tab.";
                                    }
                                    catch (Exception tex) { title = "Spotify login didn't work"; detail = tex.Message; fail = tex.Message; }
                                    done2 = true;
                                }
                            }
                            byte[] page = Encoding.UTF8.GetBytes(!cb ? "not found" : "<html><body style='background:#120a1f;color:#ede7ff;font-family:Segoe UI,sans-serif;text-align:center;padding:90px 40px'><h2>" +
                                System.Net.WebUtility.HtmlEncode(title) + "</h2><p>" + System.Net.WebUtility.HtmlEncode(detail) + "</p></body></html>");
                            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (cb ? "200 OK" : "404 Not Found") + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + page.Length + "\r\nConnection: close\r\n\r\n");
                            ns.Write(head, 0, head.Length); ns.Write(page, 0, page.Length); ns.Flush();
                        }
                    }
                    catch (IOException) { }
                    catch (System.Net.Sockets.SocketException) { }
                }
                if (fail.Length > 0) throw new Exception(fail);
                lock (gate) loaded = true;
                clientId = cid; Status = "Logged in"; Log.W("spotify: logged in");
            }
            catch (Exception ex) { err = ex.Message; Log.W("spotify login: " + ex.Message); }
            finally { try { l.Stop(); } catch { } lock (gate) { if (loginListener == l) loginListener = null; } }
            if (err != "replaced by a newer login") done(err);
        });
        t.IsBackground = true; t.Start();
    }
    public static void Poll(bool want, string cid)
    {
        wantPoll = want; clientId = cid ?? "";
        if (want && poller == null) { poller = new Thread(Loop); poller.IsBackground = true; poller.Name = "Spotify"; poller.Start(); }
    }
    static void Loop()
    {
        int wait = 1000;
        while (true)
        {
            Thread.Sleep(wait); wait = 5000;
            if (!wantPoll || clientId.Length == 0 || !LoggedIn) continue;
            try
            {
                string tok, rf; DateTime ex0; lock (gate) { tok = access; rf = refresh; ex0 = expires; }
                if (tok.Length == 0 || DateTime.UtcNow > ex0)
                {
                    Take(Token("grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(rf) + "&client_id=" + Uri.EscapeDataString(clientId)));
                    lock (gate) tok = access;
                }
                HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://api.spotify.com/v1/me/player/currently-playing?additional_types=episode");
                r.UserAgent = "PUPPYTOOL"; r.Timeout = 15000; r.Headers["Authorization"] = "Bearer " + tok;
                string so = "", ar = "";
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
                {
                    if ((int)resp.StatusCode == 200)
                    {
                        string body; using (StreamReader sr = new StreamReader(resp.GetResponseStream())) body = sr.ReadToEnd();
                        Dictionary<string, object> j = body.Trim().Length > 0 ? Json(body) : new Dictionary<string, object>();
                        bool playing = j.ContainsKey("is_playing") && j["is_playing"] != null && Convert.ToBoolean(j["is_playing"]);
                        Dictionary<string, object> item = j.ContainsKey("item") ? j["item"] as Dictionary<string, object> : null;
                        if (playing && item != null)
                        {
                            so = Convert.ToString(item.ContainsKey("name") ? item["name"] : "");
                            List<string> names = new List<string>();
                            object[] arts = item.ContainsKey("artists") ? item["artists"] as object[] : null;
                            if (arts != null) foreach (object o in arts) { Dictionary<string, object> d = o as Dictionary<string, object>; if (d != null && d.ContainsKey("name")) names.Add(Convert.ToString(d["name"])); }
                            Dictionary<string, object> show = item.ContainsKey("show") ? item["show"] as Dictionary<string, object> : null;
                            if (names.Count == 0 && show != null && show.ContainsKey("name")) names.Add(Convert.ToString(show["name"]));
                            ar = string.Join(", ", names.ToArray());
                        }
                    }
                }
                lock (gate) { song = so; artist = ar; fresh = DateTime.Now; }
                Status = "Logged in";
            }
            catch (WebException ex)
            {
                HttpWebResponse h = ex.Response as HttpWebResponse; int code = h != null ? (int)h.StatusCode : 0;
                if (code == 401) { lock (gate) access = ""; wait = 1000; }
                else if (code == 429) { int ra = 30; try { ra = int.Parse(h.Headers["Retry-After"]); } catch { } wait = Math.Min(300, Math.Max(5, ra)) * 1000; Status = "Spotify asked to slow down - waiting " + (wait / 1000) + " s"; }
                else if (code == 403) { Status = "Spotify refused (403) - is your account added to the app (Dashboard > User Management)?"; wait = 60000; }
                else { Status = "Spotify: " + ex.Message; wait = 15000; }
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("invalid_grant")) { Logout(); Status = "Spotify login expired - log in again (RPC > Customize)"; }
                else { Status = "Spotify: " + ex.Message; wait = 15000; }
            }
        }
    }
}

// What Spotify plays, from Windows' media sessions (GlobalSystemMediaTransportControls) - the same
// source as the volume flyout and the PUPPYOS media bar. Works with Spotify Free / SpotX, no login.
// WinRT is reached by reflection (like the media bar's PowerShell does), so nothing extra to compile.
// Polled every 3 s on its own thread while the RPC uses <spotify>.
static class MediaSession
{
    static readonly object gate = new object();
    static object mgr; static bool tried; static System.Reflection.MethodInfo asTask; static Type tMgr, tProps;
    static string song = "", artist = ""; static DateTime fresh = DateTime.MinValue;
    static Thread worker; static volatile bool want;
    public static volatile string Status = "";
    // 3.32.0: the media bar (any app, not only Spotify) - polled every 500 ms while the bar is on
    public static volatile bool BarWanted;
    static string bTitle = "", bArtist = ""; static bool bPlaying, bHas; static DateTime bFresh = DateTime.MinValue, rpcAt = DateTime.MinValue;
    static readonly object initGate = new object();
    public static bool Bar(out string t, out string a, out bool p)
    {
        if (BarWanted && worker == null) Poll(false);
        lock (gate) { t = bTitle; a = bArtist; p = bPlaying; return bHas && (DateTime.Now - bFresh).TotalSeconds < 5; }
    }
    public static void Command(int z)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (!Init()) return;
                object se = M(mgr, "GetCurrentSession"); if (se == null) return;
                M(se, z == 1 ? "TrySkipPreviousAsync" : z == 2 ? "TryTogglePlayPauseAsync" : "TrySkipNextAsync");
            }
            catch (Exception ex) { Log.W("media bar: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
        });
    }
    static void BarPoll()
    {
        string t = "", a = ""; bool pl = false, has = false;
        object se = M(mgr, "GetCurrentSession");
        if (se != null)
        {
            object props = Await(M(se, "TryGetMediaPropertiesAsync"), tProps);
            if (props != null)
            {
                t = Convert.ToString(P(props, "Title")).Trim(); a = Convert.ToString(P(props, "Artist")).Trim();
                pl = Convert.ToString(P(M(se, "GetPlaybackInfo"), "PlaybackStatus")) == "Playing";
                has = t.Length > 0;
            }
        }
        lock (gate) { bTitle = t; bArtist = a; bPlaying = pl; bHas = has; bFresh = DateTime.Now; }
    }
    public static void Poll(bool on)
    {
        want = on;
        if ((on || BarWanted) && worker == null) { worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Media session"; worker.Start(); }
    }
    // true = Windows answered in the last 15 s (song "" = Spotify isn't playing)
    public static bool Current(out string so, out string ar) { lock (gate) { so = song; ar = artist; return (DateTime.Now - fresh).TotalSeconds < 15; } }
    static object P(object o, string name) { return o == null ? null : o.GetType().GetProperty(name).GetValue(o, null); }
    static object M(object o, string name) { return o == null ? null : o.GetType().GetMethod(name, Type.EmptyTypes).Invoke(o, null); }
    static object Await(object op, Type t)
    {
        System.Threading.Tasks.Task task = (System.Threading.Tasks.Task)asTask.MakeGenericMethod(t).Invoke(null, new object[] { op });
        if (!task.Wait(3000) || task.IsFaulted) return null;
        return task.GetType().GetProperty("Result").GetValue(task, null);
    }
    static bool Init() { lock (initGate) return InitLocked(); }
    static bool InitLocked()
    {
        if (tried) return mgr != null;
        tried = true;
        try
        {
            tMgr = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime", true);
            tProps = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties, Windows.Media.Control, ContentType=WindowsRuntime", true);
            System.Reflection.Assembly wr = System.Reflection.Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            foreach (System.Reflection.MethodInfo m in wr.GetType("System.WindowsRuntimeSystemExtensions", true).GetMethods())
            {
                System.Reflection.ParameterInfo[] ps = m.GetParameters();
                if (m.Name == "AsTask" && ps.Length == 1 && ps[0].ParameterType.Name == "IAsyncOperation`1") { asTask = m; break; }
            }
            if (asTask == null) throw new Exception("AsTask not found");
            mgr = Await(tMgr.GetMethod("RequestAsync").Invoke(null, null), tMgr);
            if (mgr == null) throw new Exception("Windows didn't hand out the media session manager");
            Log.W("media session: ready");
        }
        catch (Exception ex) { mgr = null; Status = "Windows media sessions unavailable"; Log.W("media session: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
        return mgr != null;
    }
    static void Loop()
    {
        while (true)
        {
            Thread.Sleep(BarWanted ? 500 : 3000);
            if (!want && !BarWanted) continue;
            if (!Init()) { Thread.Sleep(60000); tried = false; continue; }   // try again in a minute
            try { if (BarWanted) BarPoll(); }
            catch (Exception ex) { Log.W("media bar: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); Thread.Sleep(5000); }
            if (!want || (DateTime.Now - rpcAt).TotalMilliseconds < 2900) continue;
            rpcAt = DateTime.Now;
            try
            {
                string so = "", ar = "";
                object sessions = M(mgr, "GetSessions");
                foreach (object se in (System.Collections.IEnumerable)sessions)
                {
                    string app = Convert.ToString(P(se, "SourceAppUserModelId"));
                    if (app.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    object info = M(se, "GetPlaybackInfo");
                    if (Convert.ToString(P(info, "PlaybackStatus")) != "Playing") break;
                    object props = Await(M(se, "TryGetMediaPropertiesAsync"), tProps);
                    so = Convert.ToString(P(props, "Title")).Trim(); ar = Convert.ToString(P(props, "Artist")).Trim();
                    break;
                }
                lock (gate) { song = so; artist = ar; fresh = DateTime.Now; }
                Status = "ok";
            }
            catch (Exception ex) { Status = "media session: " + ex.Message; Log.W("media session: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); Thread.Sleep(10000); }
        }
    }
}

// What Spotify is playing, read from the Spotify app's own window title ("Artist - Song") - no login,
// no Spotify API. Fallback when you're not logged in (or the account doesn't answer). Paused / ads / closed = nothing.
static class Spotify
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    public static void Now(out string song, out string artist)
    {
        string so = "", ar = "";
        HashSet<uint> pids = new HashSet<uint>();
        foreach (Process p in Process.GetProcessesByName("Spotify")) { pids.Add((uint)p.Id); p.Dispose(); }
        if (pids.Count > 0)
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                int n = GetWindowTextLength(h); if (n < 4) return true;
                StringBuilder sb = new StringBuilder(n + 1); GetWindowText(h, sb, n + 1);
                string t = sb.ToString(); int i = t.IndexOf(" - ");
                if (i <= 0 || t.StartsWith("Spotify") || t == "Advertisement") return true;
                ar = t.Substring(0, i).Trim(); so = t.Substring(i + 3).Trim();
                return false;
            }, IntPtr.Zero);
        song = so; artist = ar;
    }
    public static bool Used(RpcSettings r)
    {
        string all = (r.Details + r.State + r.GameDetails + r.GameState + r.LargeText + r.SmallText + r.B1Label + r.B2Label).ToLowerInvariant();
        return all.Contains("spotify>") || all.Contains("spotify}") || all.Contains("song>") || all.Contains("song}") || all.Contains("artist>") || all.Contains("artist}");
    }
}

class RpcForm : Form
{
    readonly RpcSettings s;
    TextBox appId, det, sta, gdet, gsta, limg, ltxt, simg, stxt, b1l, b1u, b2l, b2u, spCid; CheckBox hide; ComboBox type, timer; Label err, spSt;
    public RpcForm(RpcSettings settings)
    {
        s = settings;
        Text = "PUPPYTOOL - Discord RPC"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; TopMost = true;
        StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(560, 618);
        int y = 12;
        Head("Discord application", ref y);
        appId = Field("Application ID", s.AppId, ref y, "discord.com/developers > your app > Application ID (numbers only)");
        Head("On the desktop", ref y);
        det = Field("Line 1", s.Details, ref y, null); sta = Field("Line 2", s.State, ref y, null);
        Head("While a game runs", ref y);
        gdet = Field("Line 1", s.GameDetails, ref y, null); gsta = Field("Line 2", s.GameState, ref y, null);
        hide = new CheckBox(); hide.Text = "Show nothing while a game runs (only the game's own status)"; hide.Checked = s.HideInGame; hide.AutoSize = true; hide.Location = new Point(130, y); hide.ForeColor = Theme.Text; Controls.Add(hide); y += 28;
        Head("Pictures (an art asset name from your app, or an https:// image link)", ref y);
        limg = Field("Big picture", s.LargeImage, ref y, null); ltxt = Field("Big hover text", s.LargeText, ref y, null);
        simg = Field("Small picture", s.SmallImage, ref y, null); stxt = Field("Small hover text", s.SmallText, ref y, null);
        Head("Spotify account - optional, needs Spotify Premium (without it Windows' media info is used)", ref y);
        spCid = Field("Client ID", s.SpotifyClientId, ref y, "developer.spotify.com/dashboard > Create app (Web API) > Client ID");
        Lbl("Redirect URI", 14, y + 3);
        TextBox ru = Box(130, y, 300, SpotifyApi.Redirect); ru.ReadOnly = true; y += 24;
        Lbl("add exactly this as the app's Redirect URI, then Log in", 130, y, Theme.Muted); y += 22;
        Button spIn = new Button(); spIn.Text = "Log in to Spotify"; spIn.Location = new Point(130, y); spIn.Size = new Size(130, 28);
        Button spOut = new Button(); spOut.Text = "Log out"; spOut.Location = new Point(266, y); spOut.Size = new Size(80, 28);
        Button spDash = new Button(); spDash.Text = "Spotify dashboard"; spDash.Location = new Point(352, y); spDash.Size = new Size(130, 28);
        foreach (Button b in new Button[] { spIn, spOut, spDash }) { b.FlatStyle = FlatStyle.Flat; b.BackColor = Theme.PanelHi; b.ForeColor = Theme.Text; b.FlatAppearance.BorderColor = Theme.Accent; Controls.Add(b); }
        y += 32;
        spSt = Lbl(SpotifyApi.LoggedIn ? "Logged in - your song comes from your Spotify account." : "Not logged in - the song comes from Windows' media info (works with Free).", 130, y, Theme.Muted); y += 26;
        spDash.Click += delegate { try { Process.Start("explorer.exe", "\"https://developer.spotify.com/dashboard\""); } catch { } };
        spOut.Click += delegate { SpotifyApi.Logout(); spSt.Text = "Logged out - the song comes from Windows' media info."; };
        spIn.Click += delegate
        {
            string cid = spCid.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(cid, "^[0-9a-fA-F]{32}$")) { spSt.Text = "The Client ID is 32 letters/numbers (Spotify dashboard > your app > Settings)."; return; }
            spSt.Text = "Log in in the browser tab that opened (up to 3 minutes)..."; spIn.Enabled = false;
            SpotifyApi.Login(cid, delegate(string e)
            {
                if (IsDisposed || !IsHandleCreated) { if (e.Length == 0) { s.SpotifyClientId = cid; s.Save(); } return; }
                BeginInvoke((MethodInvoker)delegate
                {
                    spIn.Enabled = true;
                    if (e.Length == 0) { s.SpotifyClientId = cid; s.Save(); spSt.Text = "Logged in - your song comes from your Spotify account."; }
                    else spSt.Text = e.Length > 90 ? e.Substring(0, 90) + "..." : e;
                });
            });
        };
        Head("Extras", ref y);
        type = Combo("Activity", new string[] { "Playing", "Listening to", "Watching", "Competing in" }, s.Type == 2 ? 1 : s.Type == 3 ? 2 : s.Type == 5 ? 3 : 0, ref y);
        timer = Combo("Timer", new string[] { "Off", "Since PUPPYTOOL started", "Per game (desktop: since PUPPYTOOL started)" }, Math.Max(0, Math.Min(2, s.Timer)), ref y);
        Label bl = Lbl("Button 1", 14, y + 3); b1l = Box(130, y, 130, s.B1Label); b1u = Box(266, y, 280, s.B1Url); y += 30;
        Label bl2 = Lbl("Button 2", 14, y + 3); b2l = Box(130, y, 130, s.B2Label); b2u = Box(266, y, 280, s.B2Url); y += 30;
        Lbl("Button: label (max 32) + https:// link. Placeholders: {game} {plan} {version} {lastfps}", 14, y, Theme.Muted); y += 18;
        Lbl("Spotify: <spotify> = song - artists, or <song> / <artist>. A line with them is left out while", 14, y, Theme.Muted); y += 18;
        Lbl("nothing plays. Read from Windows' media info (Spotify Free works) - no login needed.", 14, y, Theme.Muted); y += 26;
        err = Lbl("", 14, y, Theme.Low); err.AutoSize = false; err.Size = new Size(254, 34);
        Button ok = new Button(); ok.Text = "Save"; ok.Location = new Point(276, y); ok.Size = new Size(84, 30);
        Button def = new Button(); def.Text = "Defaults"; def.Location = new Point(368, y); def.Size = new Size(84, 30);
        Button no = new Button(); no.Text = "Cancel"; no.DialogResult = DialogResult.Cancel; no.Location = new Point(460, y); no.Size = new Size(84, 30);
        foreach (Button b in new Button[] { ok, def, no }) { b.FlatStyle = FlatStyle.Flat; b.BackColor = Theme.PanelHi; b.ForeColor = Theme.Text; b.FlatAppearance.BorderColor = Theme.Accent; Controls.Add(b); }
        ok.Click += delegate { if (Apply()) { DialogResult = DialogResult.OK; Close(); } };
        def.Click += delegate
        {
            RpcSettings d = new RpcSettings();
            det.Text = d.Details; sta.Text = d.State; gdet.Text = d.GameDetails; gsta.Text = d.GameState; hide.Checked = d.HideInGame;
            limg.Text = d.LargeImage; ltxt.Text = d.LargeText; simg.Text = d.SmallImage; stxt.Text = d.SmallText; type.SelectedIndex = 0; timer.SelectedIndex = d.Timer;
            b1l.Text = ""; b1u.Text = ""; b2l.Text = ""; b2u.Text = "";
        };
        CancelButton = no;
        ClientSize = new Size(560, y + 44);
    }
    bool Apply()
    {
        string id = appId.Text.Trim();
        if (id.Length > 0 && !RpcSettings.ValidId(id)) { err.Text = "The Application ID is a long number (17-20 digits)."; return false; }
        foreach (TextBox u in new TextBox[] { b1u, b2u }) { string t = u.Text.Trim(); if (t.Length > 0 && !(t.StartsWith("https://") || t.StartsWith("http://"))) { err.Text = "Button links must start with https://"; return false; } }
        s.AppId = id; s.Details = det.Text; s.State = sta.Text; s.GameDetails = gdet.Text; s.GameState = gsta.Text; s.HideInGame = hide.Checked;
        s.LargeImage = limg.Text.Trim(); s.LargeText = ltxt.Text; s.SmallImage = simg.Text.Trim(); s.SmallText = stxt.Text;
        int[] types = { 0, 2, 3, 5 }; s.Type = types[Math.Max(0, type.SelectedIndex)]; s.Timer = Math.Max(0, timer.SelectedIndex);
        s.B1Label = b1l.Text.Trim(); s.B1Url = b1u.Text.Trim(); s.B2Label = b2l.Text.Trim(); s.B2Url = b2u.Text.Trim();
        s.SpotifyClientId = spCid.Text.Trim();
        return true;
    }
    void Head(string t, ref int y) { y += 4; Label l = Lbl(t, 14, y, Theme.Accent2); l.Font = new Font("Segoe UI Semibold", 8.5f); y += 22; }
    TextBox Field(string label, string value, ref int y, string hint)
    {
        Lbl(label, 14, y + 3); TextBox b = Box(130, y, 416, value); y += 28;
        if (hint != null) { Lbl(hint, 130, y - 2, Theme.Muted); y += 20; }
        return b;
    }
    ComboBox Combo(string label, string[] items, int sel, ref int y)
    {
        Lbl(label, 14, y + 3);
        ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.Items.AddRange(items); c.SelectedIndex = sel; c.Location = new Point(130, y); c.Width = 300;
        c.BackColor = Theme.Panel; c.ForeColor = Theme.Text; c.FlatStyle = FlatStyle.Flat; Controls.Add(c); y += 30; return c;
    }
    TextBox Box(int x, int y, int w, string v)
    {
        TextBox b = new TextBox(); b.Location = new Point(x, y); b.Width = w; b.Text = v ?? ""; b.BackColor = Theme.Panel; b.ForeColor = Theme.Text; b.BorderStyle = BorderStyle.FixedSingle;
        Controls.Add(b); return b;
    }
    Label Lbl(string t, int x, int y) { return Lbl(t, x, y, Theme.Text); }
    Label Lbl(string t, int x, int y, Color c) { Label l = new Label(); l.Text = t; l.Location = new Point(x, y); l.AutoSize = true; l.ForeColor = c; Controls.Add(l); return l; }
}

// ---------------------------------------------------------------- latency check (DPC / ISR / ready time, ETW)
// ---------------------------------------------------------------- Latency check (DPC / ISR + scheduling)
// What xperf -a dpcisr ("Away Latency") does, built in: a short Windows kernel trace (ETW, the "NT
// Kernel Logger") of every DPC and interrupt (ISR), timed per driver, plus - from the scheduling guide -
// how long the game's threads sat READY waiting for a CPU (ready time), which says more than CPU %.
// System-wide trace only: no game process is opened or touched. Needs admin (PUPPYTOOL has it).
class LatencyDriver { public string Name; public bool Isr; public long Count; public double SumUs, MaxUs; public long Over100, Over500, Over1000; }
class LatencyProc { public int Pid; public string Name = ""; public long Waits; public double SumUs, MaxUs; }
class LatencyReport
{
    public string Error = ""; public int Seconds; public DateTime When = DateTime.Now; public long EventsLost;
    public List<LatencyDriver> Drivers = new List<LatencyDriver>();
    public double[] CpuDpcUs = new double[0];          // DPC + ISR time per logical processor
    public long DpcCount, IsrCount; public double MaxDpcUs, MaxIsrUs; public string MaxDpcDriver = "", MaxIsrDriver = "";
    public bool Sched; public string GameName = ""; public int GamePid;
    public long GameWaits; public double GameAvgUs, GameP95Us, GameP99Us, GameMaxUs;
    public List<LatencyProc> TopReady = new List<LatencyProc>();
    public string Verdict()
    {
        double m = Math.Max(MaxDpcUs, MaxIsrUs);
        return m < 250 ? "Good - nothing will cause stutter or input lag" : m < 1000 ? "OK - short spikes, rarely noticeable" : m < 2000 ? "High - may cause stutters / audio crackle" : "Bad - a driver is blocking the CPU (" + (MaxDpcUs >= MaxIsrUs ? MaxDpcDriver : MaxIsrDriver) + ")";
    }
    public string Text()
    {
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("PUPPYTOOL latency check - " + When.ToString("yyyy-MM-dd HH:mm") + ", " + Seconds + " s");
        if (Error.Length > 0) { sb.AppendLine("ERROR: " + Error); return sb.ToString(); }
        sb.AppendLine("Verdict: " + Verdict());
        sb.AppendLine(string.Format(ci, "Highest DPC {0:0} us ({1}), highest ISR {2:0} us ({3})", MaxDpcUs, MaxDpcDriver, MaxIsrUs, MaxIsrDriver));
        sb.AppendLine(string.Format(ci, "{0:N0} DPCs, {1:N0} interrupts, {2} events lost", DpcCount, IsrCount, EventsLost));
        sb.AppendLine();
        sb.AppendLine("Driver                      Type   Count      Max us   Avg us   >100us  >500us  >1ms");
        foreach (LatencyDriver d in Drivers)
            sb.AppendLine(string.Format(ci, "{0,-27} {1,-5} {2,9:N0} {3,9:0.0} {4,8:0.0} {5,8:N0} {6,7:N0} {7,5:N0}", d.Name.Length > 27 ? d.Name.Substring(0, 27) : d.Name, d.Isr ? "ISR" : "DPC", d.Count, d.MaxUs, d.Count > 0 ? d.SumUs / d.Count : 0, d.Over100, d.Over500, d.Over1000));
        sb.AppendLine();
        sb.AppendLine("DPC + ISR time per CPU (ms):");
        for (int i = 0; i < CpuDpcUs.Length; i++) sb.AppendLine(string.Format(ci, "  CPU {0,2}: {1,8:0.0}", i, CpuDpcUs[i] / 1000));
        if (Sched)
        {
            sb.AppendLine();
            if (GamePid > 0)
                sb.AppendLine(string.Format(ci, "Ready time of {0} (time its threads waited for a free CPU): avg {1:0.0} us, p95 {2:0.0} us, p99 {3:0.0} us, max {4:0} us over {5:N0} waits", GameName, GameAvgUs, GameP95Us, GameP99Us, GameMaxUs, GameWaits));
            else sb.AppendLine("No game was running - ready time measured for all apps.");
            sb.AppendLine("Most ready time (waiting for a CPU):");
            foreach (LatencyProc p in TopReady) sb.AppendLine(string.Format(ci, "  {0,-28} {1,10:0.0} ms total, avg {2,7:0.0} us, max {3,7:0} us", p.Name, p.SumUs / 1000, p.Waits > 0 ? p.SumUs / p.Waits : 0, p.MaxUs));
        }
        return sb.ToString();
    }
}

static class LatencyTrace
{
    const string Logger = "NT Kernel Logger";
    static readonly Guid SystemTrace = new Guid("9e814aad-3204-11d2-9a82-006008a86939");
    static readonly Guid PerfInfo = new Guid("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    static readonly Guid ThreadG = new Guid("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint StartTraceW(out ulong handle, string name, IntPtr props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint ControlTraceW(ulong handle, string name, IntPtr props, uint code);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern ulong OpenTraceW(IntPtr logfile);
    [DllImport("advapi32.dll")] static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong handle);
    [DllImport("kernel32.dll")] static extern bool QueryPerformanceFrequency(out long f);
    [DllImport("psapi.dll", SetLastError = true)] static extern bool EnumDeviceDrivers([Out] IntPtr[] bases, uint cb, out uint needed);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] static extern uint GetDeviceDriverBaseNameW(IntPtr b, StringBuilder name, uint size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RecordCb(IntPtr rec);

    public static volatile bool Running;
    static readonly string Marker = Path.Combine(Config.Root, "latency-trace.running");

    static IntPtr Props(uint flags)
    {
        int size = 120 + 1024 * 2;
        IntPtr p = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
        Marshal.WriteInt32(p, 0, size);
        Marshal.Copy(SystemTrace.ToByteArray(), 0, new IntPtr(p.ToInt64() + 24), 16);
        Marshal.WriteInt32(p, 40, 1);              // ClientContext: QPC time stamps
        Marshal.WriteInt32(p, 44, 0x00020000);     // WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 48, 256);            // buffer KB
        Marshal.WriteInt32(p, 52, 64);             // min buffers
        Marshal.WriteInt32(p, 56, 512);            // max buffers
        Marshal.WriteInt32(p, 64, 0x00000100);     // EVENT_TRACE_REAL_TIME_MODE
        Marshal.WriteInt32(p, 68, 1);              // flush every second
        Marshal.WriteInt32(p, 72, (int)flags);
        Marshal.WriteInt32(p, 116, 120);           // LoggerNameOffset
        return p;
    }
    static void Stop(IntPtr p) { if (p != IntPtr.Zero) ControlTraceW(0, Logger, p, 1); }

    // ------- per-run state (one trace at a time)
    static long qpf; static Dictionary<ulong, LatencyDriver> byRoutine; static List<KeyValuePair<ulong, string>> modules;
    static Dictionary<string, LatencyDriver> drivers; static double[] cpu;
    static bool sched; static Dictionary<uint, int> threadPid; static Dictionary<uint, long> readyAt; static Dictionary<int, LatencyProc> procs;
    static int gamePid; static List<float> gameWaits; static long dpcs, isrs;
    static long PerfLo, PerfHi, ThrLo, ThrHi;

    static void LoadModules()
    {
        modules = new List<KeyValuePair<ulong, string>>();
        try { Process.EnterDebugMode(); } catch { }
        uint need; IntPtr[] b = new IntPtr[2048];
        if (!EnumDeviceDrivers(b, (uint)(b.Length * IntPtr.Size), out need)) return;
        int n = (int)(need / IntPtr.Size);
        for (int i = 0; i < n && i < b.Length; i++)
        {
            StringBuilder sb = new StringBuilder(260);
            if (GetDeviceDriverBaseNameW(b[i], sb, 260) > 0) modules.Add(new KeyValuePair<ulong, string>((ulong)b[i].ToInt64(), sb.ToString()));
        }
        modules.Sort(delegate(KeyValuePair<ulong, string> x, KeyValuePair<ulong, string> y) { return x.Key.CompareTo(y.Key); });
    }
    static string ModuleOf(ulong a)
    {
        int lo = 0, hi = modules.Count - 1, best = -1;
        while (lo <= hi) { int mid = (lo + hi) / 2; if (modules[mid].Key <= a) { best = mid; lo = mid + 1; } else hi = mid - 1; }
        return best >= 0 ? modules[best].Value : (a == 0 ? "unknown" : "0x" + a.ToString("x"));
    }
    static void OnRecord(IntPtr r)
    {
        try
        {
            long g0 = Marshal.ReadInt64(r, 24), g1 = Marshal.ReadInt64(r, 32);
            int op = Marshal.ReadByte(r, 45);
            long ts = Marshal.ReadInt64(r, 16);
            IntPtr ud = Marshal.ReadIntPtr(r, 96); int ulen = Marshal.ReadInt16(r, 86) & 0xFFFF;
            if (g0 == PerfLo && g1 == PerfHi)
            {
                bool isr = op == 67 || op == 50;
                if (!(isr || op == 66 || op == 68 || op == 69) || ulen < 16) return;
                long start = Marshal.ReadInt64(ud, 0); ulong routine = (ulong)Marshal.ReadInt64(ud, 8);
                double us = (ts - start) * 1000000.0 / qpf;
                if (us < 0 || us > 1000000) return;
                LatencyDriver d;
                ulong key = routine ^ (isr ? 1UL : 0UL);
                if (!byRoutine.TryGetValue(key, out d))
                {
                    string m = ModuleOf(routine) + (isr ? "|isr" : "|dpc");
                    if (!drivers.TryGetValue(m, out d)) { d = new LatencyDriver(); d.Name = m.Substring(0, m.Length - 4); d.Isr = isr; drivers[m] = d; }
                    byRoutine[key] = d;
                }
                d.Count++; d.SumUs += us; if (us > d.MaxUs) d.MaxUs = us;
                if (us > 100) d.Over100++; if (us > 500) d.Over500++; if (us > 1000) d.Over1000++;
                if (isr) isrs++; else dpcs++;
                int c = Marshal.ReadByte(r, 80); if (c < cpu.Length) cpu[c] += us;
                return;
            }
            if (!sched || g0 != ThrLo || g1 != ThrHi) return;
            if (op == 36 && ulen >= 16)          // CSwitch
            {
                uint nt = (uint)Marshal.ReadInt32(ud, 0), ot = (uint)Marshal.ReadInt32(ud, 4);
                int ostate = Marshal.ReadByte(ud, 14);
                long t0;
                if (readyAt.TryGetValue(nt, out t0))
                {
                    readyAt.Remove(nt);
                    double us = (ts - t0) * 1000000.0 / qpf;
                    int pid; if (us >= 0 && us < 1000000 && threadPid.TryGetValue(nt, out pid) && pid != 0)
                    {
                        LatencyProc p; if (!procs.TryGetValue(pid, out p)) { p = new LatencyProc(); p.Pid = pid; procs[pid] = p; }
                        p.Waits++; p.SumUs += us; if (us > p.MaxUs) p.MaxUs = us;
                        if (pid == gamePid && gameWaits.Count < 4000000) gameWaits.Add((float)us);
                    }
                }
                if (ostate == 1 || ostate == 7) readyAt[ot] = ts;     // preempted: Ready / DeferredReady
            }
            else if (op == 50 && ulen >= 4)      // ReadyThread
            {
                uint t = (uint)Marshal.ReadInt32(ud, 0); if (!readyAt.ContainsKey(t)) readyAt[t] = ts;
            }
            else if ((op == 1 || op == 3) && ulen >= 8)   // Thread start / rundown: ProcessId, ThreadId
            {
                threadPid[(uint)Marshal.ReadInt32(ud, 4)] = Marshal.ReadInt32(ud, 0);
            }
        }
        catch { }
    }

    // blocks for `seconds` (call it on a worker thread). progress(0..100)
    public static LatencyReport Run(int seconds, bool withSched, int game, string gameName, Action<int> progress)
    {
        LatencyReport rep = new LatencyReport(); rep.Seconds = seconds; rep.Sched = withSched; rep.GamePid = game; rep.GameName = gameName;
        if (Running) { rep.Error = "a check is already running"; return rep; }
        Running = true;
        IntPtr props = IntPtr.Zero, lf = IntPtr.Zero, name = IntPtr.Zero; ulong session = 0, h = ulong.MaxValue;
        RecordCb cb = OnRecord;
        try
        {
            QueryPerformanceFrequency(out qpf);
            byte[] pg = PerfInfo.ToByteArray(), tg = ThreadG.ToByteArray();
            PerfLo = BitConverter.ToInt64(pg, 0); PerfHi = BitConverter.ToInt64(pg, 8); ThrLo = BitConverter.ToInt64(tg, 0); ThrHi = BitConverter.ToInt64(tg, 8);
            byRoutine = new Dictionary<ulong, LatencyDriver>(); drivers = new Dictionary<string, LatencyDriver>(); cpu = new double[Environment.ProcessorCount];
            sched = withSched; threadPid = new Dictionary<uint, int>(); readyAt = new Dictionary<uint, long>(); procs = new Dictionary<int, LatencyProc>();
            gamePid = game; gameWaits = new List<float>(); dpcs = 0; isrs = 0;
            LoadModules();
            uint flags = 0x20 | 0x40;                         // DPC + INTERRUPT
            if (withSched) flags |= 0x10 | 0x800 | 0x02;      // CSWITCH + DISPATCHER (ReadyThread) + THREAD (thread -> process)
            props = Props(flags);
            uint err = StartTraceW(out session, Logger, props);
            if (err == 183 && File.Exists(Marker)) { Stop(props); Marshal.FreeHGlobal(props); props = Props(flags); err = StartTraceW(out session, Logger, props); }   // left over from a crash of ours
            if (err == 183) { rep.Error = "another program is using the Windows kernel trace (LatencyMon, WPR, Process Hacker?) - close it and try again"; return rep; }
            if (err != 0) { rep.Error = "could not start the kernel trace (error " + err + ")"; return rep; }
            try { File.WriteAllText(Marker, DateTime.Now.ToString("o")); } catch { }
            lf = Marshal.AllocHGlobal(448); for (int i = 0; i < 448; i++) Marshal.WriteByte(lf, i, 0);
            name = Marshal.StringToHGlobalUni(Logger);
            Marshal.WriteIntPtr(lf, 8, name);
            Marshal.WriteInt32(lf, 28, 0x00000100 | 0x10000000 | 0x00001000);   // real time | event record | raw (QPC) time stamps
            Marshal.WriteIntPtr(lf, 424, Marshal.GetFunctionPointerForDelegate(cb));
            h = OpenTraceW(lf);
            if (h == ulong.MaxValue) { rep.Error = "could not open the kernel trace (error " + Marshal.GetLastWin32Error() + ")"; Stop(props); return rep; }
            ulong[] hs = new ulong[] { h };
            Thread pt = new Thread(delegate() { ProcessTrace(hs, 1, IntPtr.Zero, IntPtr.Zero); });
            pt.IsBackground = true; pt.Start();
            for (int i = 0; i < seconds * 10; i++) { Thread.Sleep(100); if (progress != null && i % 5 == 0) progress(i * 10 / seconds); }
            Stop(props);
            rep.EventsLost = Marshal.ReadInt32(props, 88);
            pt.Join(5000);
            CloseTrace(h); h = ulong.MaxValue;
            // ---- results
            rep.DpcCount = dpcs; rep.IsrCount = isrs; rep.CpuDpcUs = cpu;
            rep.Drivers.AddRange(drivers.Values);
            rep.Drivers.Sort(delegate(LatencyDriver a, LatencyDriver b) { return b.MaxUs.CompareTo(a.MaxUs); });
            foreach (LatencyDriver d in rep.Drivers)
            {
                if (d.Isr && d.MaxUs > rep.MaxIsrUs) { rep.MaxIsrUs = d.MaxUs; rep.MaxIsrDriver = d.Name; }
                if (!d.Isr && d.MaxUs > rep.MaxDpcUs) { rep.MaxDpcUs = d.MaxUs; rep.MaxDpcDriver = d.Name; }
            }
            if (withSched)
            {
                Dictionary<int, string> names = new Dictionary<int, string>();
                foreach (Process p in Process.GetProcesses()) { try { names[p.Id] = p.ProcessName; } catch { } p.Dispose(); }
                List<LatencyProc> all = new List<LatencyProc>(procs.Values);
                foreach (LatencyProc p in all) { string n; p.Name = names.TryGetValue(p.Pid, out n) ? n : "pid " + p.Pid; }
                all.Sort(delegate(LatencyProc a, LatencyProc b) { return b.SumUs.CompareTo(a.SumUs); });
                for (int i = 0; i < all.Count && i < 8; i++) rep.TopReady.Add(all[i]);
                if (gameWaits.Count > 0)
                {
                    gameWaits.Sort(); double s = 0; foreach (float f in gameWaits) s += f;
                    rep.GameWaits = gameWaits.Count; rep.GameAvgUs = s / gameWaits.Count;
                    rep.GameP95Us = gameWaits[(int)(gameWaits.Count * 0.95)]; rep.GameP99Us = gameWaits[(int)(gameWaits.Count * 0.99)]; rep.GameMaxUs = gameWaits[gameWaits.Count - 1];
                }
            }
            if (progress != null) progress(100);
            return rep;
        }
        catch (Exception ex) { rep.Error = ex.Message; return rep; }
        finally
        {
            if (h != ulong.MaxValue) CloseTrace(h);
            if (props != IntPtr.Zero) { if (rep.Error.Length > 0) Stop(props); Marshal.FreeHGlobal(props); }
            if (lf != IntPtr.Zero) Marshal.FreeHGlobal(lf);
            if (name != IntPtr.Zero) Marshal.FreeHGlobal(name);
            try { File.Delete(Marker); } catch { }
            GC.KeepAlive(cb);
            byRoutine = null; drivers = null; threadPid = null; readyAt = null; procs = null; gameWaits = null;
            Running = false;
        }
    }
}

// summary cards + per-CPU bars of a latency report
class LatencyView : Control
{
    public LatencyReport Rep; public int Progress = -1; public string Status = "Pick a length and press Start. Play normally while it runs - alt-tab into your game.";
    public LatencyView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = Theme.Bg; }
    static Color Grade(double us) { return us < 250 ? Color.FromArgb(90, 210, 140) : us < 1000 ? Color.FromArgb(240, 200, 80) : Theme.Low; }
    void Card(Graphics g, RectangleF r, string head, string big, string small, Color dot)
    {
        using (GraphicsPath p = Theme.Round(r, 10)) { using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p); using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p); }
        StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font hf = new Font("Segoe UI Semibold", 8f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(head, hf, mb, new RectangleF(r.X + 12, r.Y + 9, r.Width - 20, 16), sf);
        if (dot != Color.Empty) using (SolidBrush db = new SolidBrush(dot)) g.FillEllipse(db, r.X + 12, r.Y + 37, 9, 9);
        float x = r.X + (dot != Color.Empty ? 27 : 12);
        using (Font bf = new Font("Segoe UI Semibold", 14f)) using (SolidBrush tb = new SolidBrush(Theme.Text)) g.DrawString(big, bf, tb, new RectangleF(x, r.Y + 26, r.Right - x - 8, 28), sf);
        using (Font sfnt = new Font("Segoe UI", 8f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(small, sfnt, mb, new RectangleF(r.X + 12, r.Y + 58, r.Width - 20, 18), sf);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        float w = Width;
        if (Progress >= 0 && Progress < 100)
        {
            RectangleF tr = new RectangleF(0, 4, w - 1, 12);
            using (GraphicsPath p = Theme.Round(tr, 6)) using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p);
            RectangleF fr = new RectangleF(0, 4, Math.Max(12, (w - 1) * Progress / 100f), 12);
            using (GraphicsPath p = Theme.Round(fr, 6)) using (LinearGradientBrush lb = new LinearGradientBrush(tr, Theme.Low, Theme.Accent, 0f)) g.FillPath(lb, p);
            Theme.Paw(g, new RectangleF(fr.Right - 6, 0, 20, 20), Theme.Low, Theme.Accent, true);
        }
        using (Font f = new Font("Segoe UI", 9f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(Status, f, mb, new RectangleF(0, 22, w, 20));
        if (Rep == null) return;
        if (Rep.Error.Length > 0) { using (Font f = new Font("Segoe UI Semibold", 10f)) using (SolidBrush rb = new SolidBrush(Theme.Low)) g.DrawString(Rep.Error, f, rb, new RectangleF(0, 48, w, 60)); return; }
        float cw = (w - 3 * 10) / 4f, y = 48;
        double worst = Math.Max(Rep.MaxDpcUs, Rep.MaxIsrUs);
        string vd = Rep.Verdict(); int dash = vd.IndexOf(" - ");
        Card(g, new RectangleF(0, y, cw, 84), "VERDICT", dash > 0 ? vd.Substring(0, dash) : vd, dash > 0 ? vd.Substring(dash + 3) : "", Grade(worst));
        Card(g, new RectangleF(cw + 10, y, cw, 84), "HIGHEST DPC", Rep.MaxDpcUs.ToString("0", ci) + " \u00b5s", Rep.MaxDpcDriver, Grade(Rep.MaxDpcUs));
        Card(g, new RectangleF(2 * (cw + 10), y, cw, 84), "HIGHEST ISR", Rep.MaxIsrUs.ToString("0", ci) + " \u00b5s", Rep.MaxIsrDriver, Grade(Rep.MaxIsrUs));
        if (!Rep.Sched) Card(g, new RectangleF(3 * (cw + 10), y, cw, 84), "GAME READY TIME", "off", "turn on 'Game ready time'", Color.Empty);
        else if (Rep.GamePid > 0 && Rep.GameWaits > 0) Card(g, new RectangleF(3 * (cw + 10), y, cw, 84), "READY TIME - " + Rep.GameName.ToUpperInvariant(), Rep.GameAvgUs.ToString("0.0", ci) + " \u00b5s avg", "p99 " + Rep.GameP99Us.ToString("0", ci) + " \u00b5s, max " + Rep.GameMaxUs.ToString("0", ci) + " \u00b5s", Rep.GameP99Us < 200 ? Color.FromArgb(90, 210, 140) : Rep.GameP99Us < 1000 ? Color.FromArgb(240, 200, 80) : Theme.Low);
        else Card(g, new RectangleF(3 * (cw + 10), y, cw, 84), "READY TIME", "no game", "measured for all apps (list below)", Color.Empty);
        // per-CPU DPC/ISR time: shows where the GPU and NIC interrupts land (core 0 = your GPU core)
        y += 100;
        using (Font hf = new Font("Segoe UI Semibold", 8f)) using (SolidBrush mb = new SolidBrush(Theme.Accent2)) g.DrawString("DPC + ISR TIME PER CPU", hf, mb, 0, y);
        double mx = 1; foreach (double v in Rep.CpuDpcUs) if (v > mx) mx = v;
        int n = Rep.CpuDpcUs.Length; if (n == 0) return;
        float bw = (w - (n - 1) * 4) / n, bh = 58, by = y + 20;
        using (Font lf = new Font("Segoe UI", 7f)) using (SolidBrush mb = new SolidBrush(Theme.Muted))
            for (int i = 0; i < n; i++)
            {
                float x = i * (bw + 4), h = (float)(Rep.CpuDpcUs[i] / mx * bh);
                using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, x, by, bw, bh);
                RectangleF br = new RectangleF(x, by + bh - Math.Max(1, h), bw, Math.Max(1, h));
                using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(x, by, bw, bh + 1), Theme.Accent, i == 0 ? Theme.Low : Theme.Accent2, 90f)) g.FillRectangle(lb, br);
                StringFormat c = new StringFormat(); c.Alignment = StringAlignment.Center;
                g.DrawString(i.ToString(), lf, mb, new RectangleF(x - 4, by + bh + 2, bw + 8, 14), c);
            }
    }
}

class LatencyForm : Form
{
    readonly TrayApp app; readonly LatencyView view = new LatencyView(); readonly ListView list = new ListView();
    readonly VButton b10, b30, b60, bSched, bStart, bSave, bFolder; int secs = 30; LatencyReport last;
    static readonly string Dir = Path.Combine(Config.Root, "latency");
    public LatencyForm(TrayApp a)
    {
        app = a;
        Text = "PUPPYTOOL - Latency check"; FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9f); ClientSize = new Size(740, 660); ShowInTaskbar = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        try { Icon = Icon.FromHandle(Theme.PawBitmap(64, Theme.Low, Theme.Accent).GetHicon()); } catch { }
        b10 = Btn("10 s", "quick look", 20, 76, 110); b30 = Btn("30 s", "recommended", 138, 76, 110); b60 = Btn("60 s", "a full fight", 256, 76, 110);
        b10.Click += delegate { Pick(10); }; b30.Click += delegate { Pick(30); }; b60.Click += delegate { Pick(60); };
        bSched = Btn("Game ready time", "scheduling check", 374, 76, 170); bSched.Toggle = true; bSched.On = true;
        bSched.Click += delegate { bSched.On = !bSched.On; bSched.Invalidate(); };
        bStart = Btn("Start", "", 552, 76, 168); bStart.Selected = true; bStart.Click += delegate { Start(); };
        view.Location = new Point(20, 134); view.Size = new Size(700, 270); Controls.Add(view);
        list.Location = new Point(20, 410); list.Size = new Size(700, 190); list.View = View.Details; list.FullRowSelect = true; list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.BackColor = Theme.Panel; list.ForeColor = Theme.Text; list.BorderStyle = BorderStyle.None; list.OwnerDraw = true;
        list.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.PanelHi)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, new Font("Segoe UI Semibold", 8.5f), new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), Theme.Accent2, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
        list.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { };
        list.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
        {
            Color fg = Theme.Text;
            if (e.ColumnIndex == 3) { double v; if (double.TryParse(e.SubItem.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v)) fg = v < 250 ? Theme.Text : v < 1000 ? Color.FromArgb(240, 200, 80) : Theme.Low; }
            using (SolidBrush b = new SolidBrush(e.ItemIndex % 2 == 0 ? Theme.Panel : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), fg, TextFormatFlags.VerticalCenter | (e.ColumnIndex >= 2 ? TextFormatFlags.Right : TextFormatFlags.Left) | TextFormatFlags.EndEllipsis);
        };
        foreach (string[] c in new string[][] { new string[] { "Driver", "200" }, new string[] { "Type", "60" }, new string[] { "Count", "80" }, new string[] { "Max \u00b5s", "80" }, new string[] { "Avg \u00b5s", "70" }, new string[] { ">100 \u00b5s", "70" }, new string[] { ">500 \u00b5s", "70" }, new string[] { ">1 ms", "60" } })
            list.Columns.Add(c[0], int.Parse(c[1]));
        Controls.Add(list);
        bSave = Btn("Copy report", "to the clipboard", 20, 608, 170); bSave.Click += delegate { if (last != null) { try { Clipboard.SetText(last.Text()); view.Status = "Report copied."; view.Invalidate(); } catch { } } };
        bFolder = Btn("Reports folder", "every check is saved", 198, 608, 170); bFolder.Click += delegate { try { Directory.CreateDirectory(Dir); Process.Start("explorer.exe", "\"" + Dir + "\""); } catch { } };
        Pick(30);
        float k = 1f; using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
        if (k > 1.01f) Scale(new SizeF(k, k));
    }
    VButton Btn(string t, string sub, int x, int y, int w) { VButton b = new VButton(); b.Text = t; b.Sub = sub; b.Location = new Point(x, y); b.Size = new Size(w, 46); Controls.Add(b); return b; }
    void Pick(int s) { secs = s; b10.Selected = s == 10; b30.Selected = s == 30; b60.Selected = s == 60; b10.Invalidate(); b30.Invalidate(); b60.Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float k = e.Graphics.DpiX / 96f;
        using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, 0, Width, 4), Theme.Low, Theme.Accent, 0f)) g.FillRectangle(lb, 0, 0, Width, 4 * k);
        Theme.Paw(g, new RectangleF(20 * k, 16 * k, 40 * k, 40 * k), Theme.Low, Theme.Accent, true);
        using (Font f = new Font("Segoe UI Semibold", 15f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString("Latency check", f, b, 68 * k, 14 * k);
        using (Font f = new Font("Segoe UI", 8.5f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString("DPC / ISR time of every driver, and how long your game waits for a CPU. Sniffs out what makes it stutter.", f, b, 70 * k, 44 * k);
    }
    void Start()
    {
        if (LatencyTrace.Running) return;
        int gp = app.ActivePid; string gn = app.ActiveGame;
        bool sch = bSched.On;
        foreach (VButton b in new VButton[] { b10, b30, b60, bSched, bStart }) b.Enabled = false;
        list.Items.Clear(); view.Rep = null; view.Progress = 0;
        view.Status = "Recording " + secs + " s" + (gn.Length > 0 ? " - " + gn + " is running" : " - start a game now if you want its ready time") + ". Keep playing.";
        view.Invalidate();
        int s = secs;
        ThreadPool.QueueUserWorkItem(delegate
        {
            // the game may be started during the countdown - picked up at the start of the trace
            int pid = app.ActivePid; string name = app.ActiveGame;
            LatencyReport r = LatencyTrace.Run(s, sch, pid, name, delegate(int p) { try { BeginInvoke((MethodInvoker)delegate { view.Progress = p; view.Invalidate(); }); } catch { } });
            string file = "";
            try { Directory.CreateDirectory(Dir); file = Path.Combine(Dir, "latency-" + r.When.ToString("yyyyMMdd-HHmmss") + ".txt"); File.WriteAllText(file, r.Text()); } catch { }
            Log.W("latency check: " + (r.Error.Length > 0 ? r.Error : r.Verdict()));
            try { BeginInvoke((MethodInvoker)delegate { Show2(r); }); } catch { }
            app.Notify(r.Error.Length > 0 ? "Latency check failed: " + r.Error : "Latency check done: " + r.Verdict());
        });
    }
    void Show2(LatencyReport r)
    {
        last = r; view.Rep = r; view.Progress = -1;
        view.Status = r.Error.Length > 0 ? "The check did not run." : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:N0} DPCs and {1:N0} interrupts in {2} s{3}. Saved in the reports folder.", r.DpcCount, r.IsrCount, r.Seconds, r.EventsLost > 0 ? " (" + r.EventsLost + " events lost)" : "");
        list.BeginUpdate();
        foreach (LatencyDriver d in r.Drivers)
        {
            System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
            ListViewItem it = new ListViewItem(d.Name);
            it.SubItems.Add(d.Isr ? "ISR" : "DPC"); it.SubItems.Add(d.Count.ToString("N0", ci)); it.SubItems.Add(d.MaxUs.ToString("0.0", ci));
            it.SubItems.Add((d.Count > 0 ? d.SumUs / d.Count : 0).ToString("0.0", ci)); it.SubItems.Add(d.Over100.ToString("N0", ci)); it.SubItems.Add(d.Over500.ToString("N0", ci)); it.SubItems.Add(d.Over1000.ToString("N0", ci));
            list.Items.Add(it);
        }
        if (r.Sched && r.TopReady.Count > 0)
        {
            ListViewItem sep = new ListViewItem("\u2014 waiting for a CPU (ready time) \u2014"); for (int i = 0; i < 7; i++) sep.SubItems.Add(""); list.Items.Add(sep);
            foreach (LatencyProc p in r.TopReady)
            {
                System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
                ListViewItem it = new ListViewItem(p.Name); it.SubItems.Add("ready"); it.SubItems.Add(p.Waits.ToString("N0", ci)); it.SubItems.Add(p.MaxUs.ToString("0.0", ci));
                it.SubItems.Add((p.Waits > 0 ? p.SumUs / p.Waits : 0).ToString("0.0", ci)); it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add((p.SumUs / 1000).ToString("0.0", ci) + " ms");
                list.Items.Add(it);
            }
        }
        list.EndUpdate();
        foreach (VButton b in new VButton[] { b10, b30, b60, bSched, bStart }) b.Enabled = true;
        view.Invalidate();
    }
}

// ================================================================ tray customization (3.32.0)
// The media bar, TraySense and BatteryHub, rebuilt inside PUPPYTOOL. Two small windows docked INTO
// the taskbar (child windows of Shell_TrayWnd, per-pixel alpha), so Windows shows and hides them
// with the taskbar - they can never draw over a fullscreen game. Nothing is injected anywhere, and
// every sensor / battery read pauses while a game runs (anti-cheat, and no extra driver calls or
// USB traffic in game).
class TraySettings
{
    public static readonly string FilePath = Path.Combine(Config.Root, "tray.json");
    // media bar
    public bool MediaOn = true, MediaArtist = true;
    // sensors (TraySense)
    public bool SensorsOn = true;
    public bool SCpu = true, SCpuTemp = true, SCpuPower = false, SGpu = true, SGpuTemp = true, SGpuClock = false, SGpuPower = false, SVram = false, SRam = true, SSsd = false, SNet = false;
    public int Rows = 2, Interval = 2000;
    // batteries (BatteryHub)
    public bool BattOn = true, BattPct = true, BattAlerts = true, BattHistory = true, BattTimeLeft = false, BattAsleep = true;
    public bool BattBluetooth = true, BattHid = true, BattHeadset = true;
    public int BattLow = 15, BattCharged = 0, BattEvery = 60;
    // microphone
    public bool MicShow = true, MicKey = false;
    // where: pixels between the widget and the notification area (negative = closer)
    public int Offset = 0;
    public bool SensorsFirst = true;
    public bool Migrated = false;

    public static TraySettings Load()
    {
        TraySettings s = new TraySettings();
        try
        {
            if (!File.Exists(FilePath)) return s;
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath));
            foreach (System.Reflection.FieldInfo f in typeof(TraySettings).GetFields())
            {
                if (f.IsStatic || !d.ContainsKey(f.Name) || d[f.Name] == null) continue;
                try
                {
                    if (f.FieldType == typeof(bool)) f.SetValue(s, Convert.ToBoolean(d[f.Name]));
                    else if (f.FieldType == typeof(int)) f.SetValue(s, Convert.ToInt32(d[f.Name]));
                    else if (f.FieldType == typeof(string)) f.SetValue(s, Convert.ToString(d[f.Name]));
                }
                catch { }
            }
        }
        catch (Exception ex) { Log.W("tray settings: " + ex.Message); }
        if (s.Rows != 1) s.Rows = 2;
        if (s.Interval < 1000) s.Interval = 1000; if (s.Interval > 5000) s.Interval = 5000;
        if (s.BattEvery < 30) s.BattEvery = 30;
        if (s.BattLow < 5 || s.BattLow > 50) s.BattLow = 15;
        return s;
    }
    public void Save()
    {
        try
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            foreach (System.Reflection.FieldInfo f in typeof(TraySettings).GetFields()) if (!f.IsStatic) d[f.Name] = f.GetValue(this);
            Directory.CreateDirectory(Config.Root);
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d));
        }
        catch (Exception ex) { Log.W("tray settings save: " + ex.Message); }
    }
}

// A borderless per-pixel-alpha window docked into the taskbar. Subclasses draw a bitmap and say
// where it goes; this class does the docking, the placement and the push to the screen.
class TaskbarWidget : Form
{
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] protected static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll")] protected static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] protected static extern bool GetWindowRect(IntPtr hWnd, out WRECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref WSIZE psize, IntPtr hdcSrc, ref WPOINT pptSrc, int crKey, ref BLEND pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONINFO mi);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [StructLayout(LayoutKind.Sequential)] public struct WRECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct WPOINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct WSIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] struct MONINFO { public int cbSize; public WRECT rcMonitor; public WRECT rcWork; public uint dwFlags; }

    public bool Docked, Floating; IntPtr dockedTo; bool pushOk = true;
    protected int BarW = 10, BarH = 10;
    public TaskbarWidget(string title)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Text = title; Size = new Size(10, 10);
    }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; return cp; }   // LAYERED | TOOLWINDOW | NOACTIVATE
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    public static IntPtr Taskbar() { return FindWindow("Shell_TrayWnd", null); }
    public bool DockIn()
    {
        IntPtr tb = Taskbar();
        if (tb == IntPtr.Zero) return false;
        long style = GetWindowLongPtr(Handle, -16).ToInt64();
        style = (style & ~0x80000000L) | 0x40000000L;                  // -WS_POPUP +WS_CHILD
        SetWindowLongPtr(Handle, -16, new IntPtr(style));
        SetParent(Handle, tb);
        dockedTo = tb; Docked = GetParent(Handle) == tb;
        return Docked;
    }
    // Explorer restarted: our taskbar parent is gone
    public bool DockLost() { return Docked && (!IsWindow(dockedTo) || Taskbar() != dockedTo); }
    public bool TaskbarVisible() { IntPtr tb = Taskbar(); return tb != IntPtr.Zero && IsWindowVisible(tb); }

    // taskbar size; false for a vertical or missing taskbar
    public static bool TaskbarSize(out int w, out int h)
    {
        w = 0; h = 0; WRECT r;
        IntPtr tb = Taskbar();
        if (tb == IntPtr.Zero || !GetWindowRect(tb, out r)) return false;
        w = r.Right - r.Left; h = r.Bottom - r.Top;
        return w > 0 && h > 0 && h < w;
    }
    // left edge of the notification area, in taskbar coordinates (-1 = unknown)
    public static int NotifyLeft()
    {
        IntPtr tb = Taskbar(); WRECT t, n;
        if (tb == IntPtr.Zero || !GetWindowRect(tb, out t)) return -1;
        IntPtr nw = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
        if (nw == IntPtr.Zero || !GetWindowRect(nw, out n) || n.Right <= n.Left) return -1;
        int x = n.Left - t.Left;
        return x > 0 && x < t.Right - t.Left ? x : -1;
    }
    protected void MoveTo(int x, int y, int w, int h)
    {
        bool resized = w != BarW || h != BarH;
        BarW = w; BarH = h;
        if (Floating)
        {
            WRECT t; IntPtr tb = Taskbar();
            if (tb != IntPtr.Zero && GetWindowRect(tb, out t)) { x += t.Left; y += t.Top; }
            SetWindowPos(Handle, new IntPtr(-1), x, y, w, h, 0x0010);         // TOPMOST, NOACTIVATE
        }
        else SetWindowPos(Handle, IntPtr.Zero, x, y, w, h, 0x0010 | 0x0004);   // NOACTIVATE | NOZORDER
        if (resized) Render();
    }
    // Windows refused a layered child window: float above the taskbar instead (hidden for fullscreen apps)
    void Undock()
    {
        SetParent(Handle, IntPtr.Zero);
        long style = GetWindowLongPtr(Handle, -16).ToInt64();
        style = (style & ~0x40000000L) | 0x80000000L;
        SetWindowLongPtr(Handle, -16, new IntPtr(style));
        long ex = GetWindowLongPtr(Handle, -20).ToInt64() | 0x00000008L;
        SetWindowLongPtr(Handle, -20, new IntPtr(ex));
        Docked = false; Floating = true; dockedTo = IntPtr.Zero;
        Log.W("tray: " + Text + " can't be docked into the taskbar - floating above it instead");
    }
    // floating only: hidden while something is fullscreen (docked bars are hidden by Windows itself)
    public bool BlockedByFullscreen() { return Floating && FullscreenActive(); }
    public virtual void Render() { }
    public virtual bool Place() { return false; }

    protected void Push(Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hb = bmp.GetHbitmap(Color.FromArgb(0)); old = SelectObject(mem, hb);
            WSIZE sz = new WSIZE(); sz.CX = bmp.Width; sz.CY = bmp.Height; WPOINT src = new WPOINT();
            BLEND bf = new BLEND(); bf.SourceConstantAlpha = 255; bf.AlphaFormat = 1;
            pushOk = UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref sz, mem, ref src, 0, ref bf, 2);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (hb != IntPtr.Zero) DeleteObject(hb);
            DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
        }
        if (!pushOk && Docked) { Undock(); Place(); }
    }
    public bool PushOk { get { return pushOk; } }

    // a fullscreen app / game in front (used to pause the sensor and battery reads)
    public static bool FullscreenActive()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            StringBuilder sb = new StringBuilder(64); GetClassName(fg, sb, 64); string c = sb.ToString();
            if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd")
            {
                WRECT r; MONINFO mi = new MONINFO(); mi.cbSize = Marshal.SizeOf(typeof(MONINFO));
                if (GetWindowRect(fg, out r) && GetMonitorInfo(MonitorFromWindow(fg, 2), ref mi) &&
                    r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom) return true;
            }
        }
        int s; if (SHQueryUserNotificationState(out s) != 0) return false;
        return s == 3 || s == 4;
    }

    // white text / icons with a dark outline: readable on any wallpaper and taskbar colour
    public static void Outlined(Graphics g, GraphicsPath p, float s, Color fill)
    {
        using (Pen outer = new Pen(Color.FromArgb(70, 0, 0, 0), 5f * s))
        using (Pen inner = new Pen(Color.FromArgb(190, 0, 0, 0), 2.6f * s))
        using (SolidBrush b = new SolidBrush(fill))
        {
            outer.LineJoin = LineJoin.Round; inner.LineJoin = LineJoin.Round;
            g.DrawPath(outer, p); g.DrawPath(inner, p); g.FillPath(b, p);
        }
    }
    public static string FontName(string want, string fallback)
    {
        try { using (FontFamily f = new FontFamily(want)) return f.Name; } catch { return fallback; }
    }
}

// ---------------------------------------------------------------- media bar (was PUPPYOS-MediaBar.ps1)
class MediaWidget : TaskbarWidget
{
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public TraySettings S;
    string title = "", artist = ""; bool playing, has;
    int hover, zPrevL, zPrevR, zPlayR, zNextR;
    readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
    public MediaWidget(TraySettings s) : base("PUPPYTOOL Media Bar")
    {
        S = s;
        t.Interval = 500; t.Tick += delegate { Poll(); };
    }
    public void Begin() { MediaSession.BarWanted = true; t.Start(); Poll(); }
    protected override void Dispose(bool disposing) { if (disposing) { t.Stop(); t.Dispose(); MediaSession.BarWanted = false; } base.Dispose(disposing); }
    void Poll()
    {
        string ti, ar; bool pl;
        bool h = MediaSession.Bar(out ti, out ar, out pl);
        bool changed = h != has || ti != title || ar != artist || pl != playing;
        has = h; title = ti; artist = ar; playing = pl;
        if (has && !BlockedByFullscreen() && Place()) { if (changed) Render(); if (!Visible) Show(); }
        else if (Visible) Hide();
    }
    public override bool Place()
    {
        int tw, th; if (!TaskbarSize(out tw, out th)) return false;
        int h = Math.Max(24, th - 8), w = Math.Max(240, h * 8);
        MoveTo((tw - w) / 2, (th - h) / 2, w, h);
        return true;
    }
    public override void Render()
    {
        int w = BarW, h = BarH; if (w < 20 || h < 10) return;
        using (Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(1, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float s = h / 40f, cy = h / 2f, gap = 30f * s, r0 = 13f * s, pad = 6f * s;
                string ar = S.MediaArtist ? artist : "";
                using (FontFamily famT = new FontFamily(FontName("Segoe UI Semibold", "Segoe UI")))
                using (FontFamily famA = new FontFamily("Segoe UI"))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    sf.Trimming = StringTrimming.EllipsisCharacter; sf.LineAlignment = StringAlignment.Center;
                    float sizeT = Math.Max(11f, 14.5f * s), sizeA = Math.Max(10f, 12.5f * s);
                    float ctrlW = gap * 2 + r0 * 2, textMax = w - ctrlW - 14f * s - pad * 2, textW;
                    using (Font ft = new Font(famT, sizeT, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (Font fa = new Font(famA, sizeA, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        textW = g.MeasureString(title, ft).Width;
                        if (ar.Length > 0) textW = Math.Max(textW, g.MeasureString(ar, fa).Width);
                    }
                    textW = Math.Min(textW + 4f, textMax);
                    float x0 = (w - (ctrlW + 14f * s + textW)) / 2f + r0;
                    float[] cx = new float[] { x0, x0 + gap, x0 + gap * 2 };
                    zPrevL = (int)(cx[0] - r0); zPrevR = (int)(cx[0] + gap / 2); zPlayR = (int)(cx[1] + gap / 2); zNextR = (int)(cx[2] + r0);
                    if (hover > 0) using (SolidBrush hb = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(hb, cx[hover - 1] - r0, cy - r0, r0 * 2, r0 * 2);
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        float iw = 7f * s, ih = 11f * s;
                        p.AddRectangle(new RectangleF(cx[0] - iw / 2 - 2f * s, cy - ih / 2, 2f * s, ih));
                        p.AddPolygon(new PointF[] { new PointF(cx[0] + iw / 2, cy - ih / 2), new PointF(cx[0] + iw / 2, cy + ih / 2), new PointF(cx[0] - iw / 2, cy) });
                        if (playing)
                        {
                            float bw = 3f * s, bh = 13f * s;
                            p.AddRectangle(new RectangleF(cx[1] - bw - 1.5f * s, cy - bh / 2, bw, bh));
                            p.AddRectangle(new RectangleF(cx[1] + 1.5f * s, cy - bh / 2, bw, bh));
                        }
                        else
                        {
                            float pw = 10f * s, ph = 14f * s;
                            p.AddPolygon(new PointF[] { new PointF(cx[1] - pw / 2 + 1f * s, cy - ph / 2), new PointF(cx[1] - pw / 2 + 1f * s, cy + ph / 2), new PointF(cx[1] + pw / 2 + 1f * s, cy) });
                        }
                        p.AddPolygon(new PointF[] { new PointF(cx[2] - iw / 2, cy - ih / 2), new PointF(cx[2] - iw / 2, cy + ih / 2), new PointF(cx[2] + iw / 2, cy) });
                        p.AddRectangle(new RectangleF(cx[2] + iw / 2, cy - ih / 2, 2f * s, ih));
                        float tx = cx[2] + r0 + 14f * s;
                        if (ar.Length > 0)
                        {
                            p.AddString(title, famT, (int)FontStyle.Regular, sizeT, new RectangleF(tx, 0, textW, h * 0.54f), sf);
                            p.AddString(ar, famA, (int)FontStyle.Regular, sizeA, new RectangleF(tx, h * 0.46f, textW, h * 0.54f), sf);
                        }
                        else p.AddString(title, famT, (int)FontStyle.Regular, sizeT, new RectangleF(tx, 0, textW, h), sf);
                        Outlined(g, p, s, Color.White);
                    }
                }
            }
            Push(bmp);
        }
    }
    int Zone(int x) { if (x >= zPrevL && x < zPrevR) return 1; if (x >= zPrevR && x < zPlayR) return 2; if (x >= zPlayR && x < zNextR) return 3; return 0; }
    protected override void OnMouseMove(MouseEventArgs e) { int z = Zone(e.X); if (z != hover) { hover = z; Render(); } Cursor = z > 0 ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { if (hover != 0) { hover = 0; Render(); } base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        int z = Zone(e.X);
        if (e.Button == MouseButtons.Left && z > 0) { if (z == 2) { playing = !playing; Render(); } MediaSession.Command(z); }
        base.OnMouseUp(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        byte vk = (byte)(e.Delta > 0 ? 0xAF : 0xAE);   // volume up / down
        keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero);
        base.OnMouseWheel(e);
    }
}

// ---------------------------------------------------------------- sensors (was TraySense)
// CPU load (GetSystemTimes), RAM (GlobalMemoryStatusEx), NVIDIA GPU (NVML, part of the driver),
// SSD temperature (Windows' own storage query), network speed. CPU temperature and package power
// need PawnIO - the signed, open-source driver LibreHardwareMonitor uses, already installed by
// PUPPYOS for TraySense - and its IntelMSR module (official namazso/PawnIO.Modules release from
// GitHub). Only MSRs are READ (temperature, TjMax, energy counter); nothing is ever written.
class SensorData
{
    public double Cpu = double.NaN, CpuTemp = double.NaN, CpuPower = double.NaN, Gpu = double.NaN, GpuTemp = double.NaN, GpuClock = double.NaN, GpuPower = double.NaN;
    public double VramUsed = double.NaN, VramTotal = double.NaN, Ram = double.NaN, RamUsed = double.NaN, RamTotal = double.NaN, Ssd = double.NaN, Down = double.NaN, Up = double.NaN;
    public string CpuTempNote = "";
}

static class Sensors
{
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)] struct MEMSTAT { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, byte[] inb, int inSize, byte[] outb, int outSize, out int ret, IntPtr ov);

    [StructLayout(LayoutKind.Sequential)] struct NvUtil { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct NvMem { public ulong Total, Free, Used; }
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvUtil u);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr dev, int type, out uint mhz);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out NvMem m);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int PioOpen(out IntPtr h);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int PioLoad(IntPtr h, byte[] blob, IntPtr size);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int PioExec(IntPtr h, [MarshalAs(UnmanagedType.LPStr)] string name, ulong[] inp, IntPtr inSize, [Out] ulong[] outp, IntPtr outSize, out IntPtr ret);

    public static volatile bool Wanted, Paused;
    public static int IntervalMs = 2000;
    public static volatile bool WantCpuTemp = true;
    static SensorData last = new SensorData();
    static readonly object gate = new object();
    static Thread worker;
    public static SensorData Last { get { lock (gate) return last; } }

    public static void Start()
    {
        if (worker != null) return;
        worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Sensors"; worker.Priority = ThreadPriority.BelowNormal; worker.Start();
    }
    static long pIdle, pKern, pUser; static long pDown = -1, pUp = -1; static DateTime pNet;
    static void Loop()
    {
        while (true)
        {
            Thread.Sleep(Math.Max(1000, IntervalMs));
            if (!Wanted || Paused) continue;
            try
            {
                SensorData d = ReadOnce();
                lock (gate) last = d;
            }
            catch (Exception ex) { Log.W("sensors: " + ex.Message); Thread.Sleep(10000); }
        }
    }
    public static SensorData ReadOnce()
    {
                SensorData d = new SensorData();
                long i, k, u;
                if (GetSystemTimes(out i, out k, out u))
                {
                    long di = i - pIdle, dt = (k - pKern) + (u - pUser);
                    if (pKern != 0 && dt > 0) d.Cpu = Math.Max(0, Math.Min(100, 100.0 * (dt - di) / dt));
                    pIdle = i; pKern = k; pUser = u;
                }
                MEMSTAT m = new MEMSTAT(); m.Length = (uint)Marshal.SizeOf(typeof(MEMSTAT));
                if (GlobalMemoryStatusEx(ref m)) { d.Ram = m.Load; d.RamTotal = m.Total / 1073741824.0; d.RamUsed = (m.Total - m.Avail) / 1073741824.0; }
                Gpu(d);
                if (WantCpuTemp) Cpu(d);
                d.Ssd = SsdTemp();
                Net(d);
                return d;
    }

    // ---- NVIDIA (NVML ships with the driver; a stripped driver may not have it)
    static int nvState; static IntPtr nvDev;
    static void Gpu(SensorData d)
    {
        if (nvState == 0)
        {
            nvState = -1;
            try
            {
                string path = NvmlPath();
                if (path.Length == 0) { Log.W("sensors: nvml.dll not found - no GPU values (stripped driver?)"); return; }
                if (LoadLibrary(path) == IntPtr.Zero) { Log.W("sensors: could not load " + path); return; }
                int r = nvmlInit_v2(); if (r != 0) { Log.W("sensors: NVML init error " + r); return; }
                if (nvmlDeviceGetHandleByIndex_v2(0, out nvDev) != 0) return;
                nvState = 1; Log.W("sensors: NVML ready (" + path + ")");
            }
            catch (Exception ex) { Log.W("sensors: NVML: " + ex.Message); }
        }
        if (nvState != 1) return;
        uint v; NvUtil ut; NvMem mm;
        if (nvmlDeviceGetTemperature(nvDev, 0, out v) == 0) d.GpuTemp = v;
        if (nvmlDeviceGetUtilizationRates(nvDev, out ut) == 0) d.Gpu = ut.Gpu;
        if (nvmlDeviceGetClockInfo(nvDev, 0, out v) == 0) d.GpuClock = v;
        if (nvmlDeviceGetPowerUsage(nvDev, out v) == 0) d.GpuPower = v / 1000.0;
        if (nvmlDeviceGetMemoryInfo(nvDev, out mm) == 0 && mm.Total > 0) { d.VramUsed = mm.Used / 1073741824.0; d.VramTotal = mm.Total / 1073741824.0; }
    }
    static string NvmlPath()
    {
        string sys = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        if (File.Exists(sys)) return sys;
        try
        {
            string repo = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
            string best = ""; DateTime bt = DateTime.MinValue;
            foreach (string dir in Directory.GetDirectories(repo, "nv*"))
            {
                string f = Path.Combine(dir, "nvml.dll");
                if (File.Exists(f) && File.GetLastWriteTime(f) > bt) { best = f; bt = File.GetLastWriteTime(f); }
            }
            if (best.Length > 0) return best;
        }
        catch { }
        string smi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll");
        return File.Exists(smi) ? smi : "";
    }

    // ---- CPU temperature + package power through PawnIO (read-only MSR access)
    static int pioState; static IntPtr pio; static PioExec pioExec;
    static int tjMax = 100; static double energyUnit; static long pEnergy = -1; static DateTime pEnergyAt;
    public static string PawnIoDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO"); } }
    public static bool PawnIoInstalled { get { return File.Exists(Path.Combine(PawnIoDir, "PawnIOLib.dll")); } }
    static string ModulePath { get { return Path.Combine(Config.Root, @"pawnio\IntelMSR.bin"); } }
    static DateTime pioRetry = DateTime.MinValue;
    public static string CpuNote = "";
    static bool Intel()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                return k != null && Convert.ToString(k.GetValue("VendorIdentifier")) == "GenuineIntel";
        }
        catch { return false; }
    }
    static void Cpu(SensorData d)
    {
        if (pioState == 0 || (pioState == -1 && DateTime.Now > pioRetry))
        {
            pioState = -1; pioRetry = DateTime.Now.AddMinutes(10);
            try
            {
                if (!Intel()) { CpuNote = "CPU temperature: Intel CPUs only"; pioRetry = DateTime.MaxValue; return; }
                if (!PawnIoInstalled) { CpuNote = "CPU temperature needs PawnIO (Tray customization > Sensors > Install PawnIO)"; return; }
                if (!File.Exists(ModulePath) && !FetchModule()) { CpuNote = "CPU temperature: the PawnIO module could not be downloaded (see puppytool.log)"; return; }
                IntPtr lib = LoadLibrary(Path.Combine(PawnIoDir, "PawnIOLib.dll"));
                if (lib == IntPtr.Zero) { CpuNote = "CPU temperature: PawnIOLib.dll did not load"; return; }
                PioOpen open = (PioOpen)Marshal.GetDelegateForFunctionPointer(GetProcAddress(lib, "pawnio_open"), typeof(PioOpen));
                PioLoad load = (PioLoad)Marshal.GetDelegateForFunctionPointer(GetProcAddress(lib, "pawnio_load"), typeof(PioLoad));
                pioExec = (PioExec)Marshal.GetDelegateForFunctionPointer(GetProcAddress(lib, "pawnio_execute"), typeof(PioExec));
                int hr = open(out pio); if (hr < 0) { CpuNote = "CPU temperature: PawnIO did not open (0x" + hr.ToString("X8") + ")"; return; }
                byte[] blob = File.ReadAllBytes(ModulePath);
                hr = load(pio, blob, new IntPtr(blob.Length));
                if (hr < 0) { CpuNote = "CPU temperature: PawnIO refused the module (0x" + hr.ToString("X8") + ")"; File.Delete(ModulePath); return; }
                ulong v;
                if (Msr(0x1A2, out v)) { int t = (int)((v >> 16) & 0xFF); if (t >= 70 && t <= 115) tjMax = t; }
                if (Msr(0x606, out v)) energyUnit = 1.0 / Math.Pow(2, (v >> 8) & 0x1F);
                pioState = 1; CpuNote = ""; Log.W("sensors: PawnIO ready, TjMax " + tjMax);
            }
            catch (Exception ex) { CpuNote = "CPU temperature: " + ex.Message; Log.W("sensors: PawnIO: " + ex.Message); }
        }
        if (pioState != 1) { d.CpuTempNote = CpuNote; return; }
        ulong r;
        if (Msr(0x1B1, out r)) d.CpuTemp = tjMax - (int)((r >> 16) & 0x7F);       // IA32_PACKAGE_THERM_STATUS: degrees below TjMax
        if (energyUnit > 0 && Msr(0x611, out r))                                    // MSR_PKG_ENERGY_STATUS (32-bit counter)
        {
            long e = (long)(r & 0xFFFFFFFF); DateTime now = DateTime.Now;
            if (pEnergy >= 0)
            {
                long de = e - pEnergy; if (de < 0) de += 0x100000000L;
                double s = (now - pEnergyAt).TotalSeconds; if (s > 0.2) d.CpuPower = de * energyUnit / s;
            }
            pEnergy = e; pEnergyAt = now;
        }
    }
    static bool Msr(uint index, out ulong value)
    {
        value = 0;
        ulong[] inp = new ulong[] { index }, outp = new ulong[1]; IntPtr ret;
        int hr = pioExec(pio, "ioctl_read_msr", inp, new IntPtr(1), outp, new IntPtr(1), out ret);
        if (hr < 0) return false;
        value = outp[0]; return true;
    }
    // the official module release (namazso/PawnIO.Modules) - the PawnIO driver checks the module's signature itself
    static bool FetchModule()
    {
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            string api;
            using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "PUPPYTOOL"; api = wc.DownloadString("https://api.github.com/repos/namazso/PawnIO.Modules/releases/latest"); }
            Dictionary<string, object> rel = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(api);
            string url = "";
            foreach (object o in (System.Collections.IEnumerable)rel["assets"])
            {
                Dictionary<string, object> a = (Dictionary<string, object>)o;
                string n = Convert.ToString(a["name"]);
                if (n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { url = Convert.ToString(a["browser_download_url"]); break; }
            }
            if (!url.StartsWith("https://github.com/namazso/PawnIO.Modules/")) { Log.W("sensors: no module zip in the PawnIO.Modules release"); return false; }
            string zip = Path.Combine(Path.GetTempPath(), "pawnio-modules.zip");
            using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "PUPPYTOOL"; wc.DownloadFile(url, zip); }
            using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(zip))
                foreach (System.IO.Compression.ZipArchiveEntry en in za.Entries)
                    if (en.Name.Equals("IntelMSR.bin", StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(ModulePath));
                        System.IO.Compression.ZipFileExtensions.ExtractToFile(en, ModulePath, true);
                        string h; using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create()) h = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(ModulePath))).Replace("-", "").ToLowerInvariant();
                        Log.W("sensors: PawnIO IntelMSR module from " + url + " (SHA-256 " + h + ")");
                        break;
                    }
            try { File.Delete(zip); } catch { }
            return File.Exists(ModulePath);
        }
        catch (Exception ex) { Log.W("sensors: PawnIO module download: " + ex.Message); return false; }
    }

    // ---- SSD temperature: Windows' storage temperature query (NVMe / SATA), no driver needed
    static int ssdState;
    static double SsdTemp()
    {
        if (ssdState < 0) return double.NaN;
        foreach (string dev in new string[] { @"\\.\" + Environment.GetEnvironmentVariable("SystemDrive"), @"\\.\PhysicalDrive0" })
        {
            try
            {
                using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(dev, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) continue;
                    byte[] q = new byte[12]; BitConverter.GetBytes(10).CopyTo(q, 0);           // StorageDeviceTemperatureProperty, standard query
                    byte[] o = new byte[256]; int ret;
                    if (!DeviceIoControl(h, 0x002D1400, q, q.Length, o, o.Length, out ret, IntPtr.Zero) || ret < 32) continue;
                    if (BitConverter.ToUInt16(o, 12) == 0) continue;                           // InfoCount
                    short t = BitConverter.ToInt16(o, 26);                                      // InfoDesc[0].Temperature (Celsius)
                    if (t > -40 && t < 150) { ssdState = 1; return t; }
                }
            }
            catch { }
        }
        if (ssdState == 0) { ssdState = -1; Log.W("sensors: the system drive reports no temperature"); }
        return double.NaN;
    }

    // ---- network: bytes per second over the connected adapters
    static void Net(SensorData d)
    {
        long down = 0, up = 0;
        foreach (System.Net.NetworkInformation.NetworkInterface n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            if (n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback || n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
            System.Net.NetworkInformation.IPInterfaceStatistics st = n.GetIPStatistics();
            down += st.BytesReceived; up += st.BytesSent;
        }
        DateTime now = DateTime.Now;
        if (pDown >= 0) { double s = (now - pNet).TotalSeconds; if (s > 0.2) { d.Down = Math.Max(0, (down - pDown) * 8 / s / 1e6); d.Up = Math.Max(0, (up - pUp) * 8 / s / 1e6); } }
        pDown = down; pUp = up; pNet = now;
    }

    // ---- PawnIO setup (same official installer + signature check as PUPPYOS' Install-Extras.ps1)
    public static void InstallPawnIo(Action<string> done)
    {
        Thread t = new Thread(delegate()
        {
            string res;
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                string exe = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe");
                using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "PUPPYTOOL"; wc.DownloadFile("https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe", exe); }
                // Authenticode must be Valid (WinVerifyTrust via PowerShell); the signer is logged
                ProcessStartInfo ps = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"$s = Get-AuthenticodeSignature -LiteralPath '" + exe + "'; [string]$s.Status + '|' + $s.SignerCertificate.Subject\"");
                ps.UseShellExecute = false; ps.CreateNoWindow = true; ps.RedirectStandardOutput = true;
                string sig; using (Process p0 = Process.Start(ps)) { sig = p0.StandardOutput.ReadToEnd().Trim(); p0.WaitForExit(30000); }
                string subj = sig.Contains("|") ? sig.Substring(sig.IndexOf('|') + 1) : "";
                if (!sig.StartsWith("Valid|")) { try { File.Delete(exe); } catch { } throw new Exception("the installer's signature is not valid (" + sig + ")"); }
                ProcessStartInfo si = new ProcessStartInfo(exe, "-install -silent"); si.UseShellExecute = false; si.CreateNoWindow = true;
                using (Process p = Process.Start(si)) p.WaitForExit(120000);
                res = PawnIoInstalled ? "" : "the installer finished but PawnIO isn't there";
                if (res.Length == 0) { pioState = 0; pioRetry = DateTime.MinValue; Log.W("sensors: PawnIO installed (" + subj + ")"); }
            }
            catch (Exception ex) { res = ex.Message; Log.W("sensors: PawnIO install: " + ex.Message); }
            if (done != null) done(res);
        });
        t.IsBackground = true; t.Start();
    }
}

// ---------------------------------------------------------------- batteries (was BatteryHub)
// Sources: Bluetooth devices (Windows' own battery property), Logitech receivers / devices
// (HID++ battery features), Razer mice and dongles (Razer's battery query), wireless headsets
// (HeadsetControl 4.3.0, the official GPL binary, SHA-256 pinned - the same file BatteryHub ships).
// Everything is a read-only query. Nothing is polled while a game runs - the last reading stays on
// screen - so a 4 kHz mouse never sees extra USB traffic in game.
class BatteryDevice
{
    public string Key = "", Name = "", Kind = "other", Source = "";
    public int Level = -1; public bool Charging, Asleep;
    public DateTime Seen = DateTime.MinValue;
    public double HoursLeft = double.NaN;
    public bool AlertedLow, AlertedCharged;
    public BatteryDevice Copy() { return (BatteryDevice)MemberwiseClone(); }
}

static class Batteries
{
    // ---- SetupAPI / HID
    [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID, ProductID, VersionNumber; }
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NLinkCollectionNodes, NInputButtonCaps, NInputValueCaps, NInputDataIndices, NOutputButtonCaps, NOutputValueCaps, NOutputDataIndices, NFeatureButtonCaps, NFeatureValueCaps, NFeatureDataIndices;
    }
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevsAll(IntPtr classGuid, string enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevsIf(ref Guid classGuid, string enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, int idx, ref SP_DEVINFO_DATA d);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA d, ref DEVPROPKEY key, out uint type, byte[] buf, int size, out int req, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int req, IntPtr devInfo);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(Microsoft.Win32.SafeHandles.SafeFileHandle h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(Microsoft.Win32.SafeHandles.SafeFileHandle h, out IntPtr pd);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pd);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pd, out HIDP_CAPS caps);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] b, int len);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(Microsoft.Win32.SafeHandles.SafeFileHandle h, StringBuilder sb, int bytes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(Microsoft.Win32.SafeHandles.SafeFileHandle h, IntPtr ov);

    public static volatile bool Wanted, Paused;
    public static TraySettings S = new TraySettings();
    public static Action<string> Notify;
    static readonly object gate = new object();
    static readonly Dictionary<string, BatteryDevice> devs = new Dictionary<string, BatteryDevice>();
    static Thread worker; static readonly AutoResetEvent kick = new AutoResetEvent(false);
    public static volatile string Status = "";

    public static void Start()
    {
        if (worker != null) return;
        LoadHistory();
        worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Batteries"; worker.Priority = ThreadPriority.BelowNormal; worker.Start();
    }
    public static void RefreshNow() { kick.Set(); }
    public static List<BatteryDevice> List()
    {
        lock (gate)
        {
            List<BatteryDevice> l = new List<BatteryDevice>();
            foreach (BatteryDevice d in devs.Values)
            {
                bool fresh = (DateTime.Now - d.Seen).TotalMinutes < Math.Max(5, S.BattEvery * 3 / 60.0);
                if (!fresh && !(S.BattAsleep && d.Level >= 0)) continue;
                BatteryDevice c = d.Copy(); c.Asleep = !fresh;
                l.Add(c);
            }
            l.Sort(delegate(BatteryDevice a, BatteryDevice b) { return string.Compare(a.Kind + a.Name, b.Kind + b.Name, StringComparison.OrdinalIgnoreCase); });
            return l;
        }
    }
    static void Loop()
    {
        Thread.Sleep(4000);
        while (true)
        {
            try
            {
                if (Wanted && !Paused) Merge(ScanOnce());
            }
            catch (Exception ex) { Log.W("batteries: " + ex.Message); }
            kick.WaitOne(Math.Max(30, S.BattEvery) * 1000);
        }
    }

    public static List<BatteryDevice> ScanOnce()
    {
        List<BatteryDevice> found = new List<BatteryDevice>();
        if (S.BattHid) { try { Hid(found); } catch (Exception ex) { Log.W("batteries: HID: " + ex.Message); } }
        if (S.BattBluetooth) { try { Bluetooth(found); } catch (Exception ex) { Log.W("batteries: Bluetooth: " + ex.Message); } }
        if (S.BattHeadset) { try { Headsets(found); } catch (Exception ex) { Log.W("batteries: HeadsetControl: " + ex.Message); } }
        return found;
    }
    static void Merge(List<BatteryDevice> found)
    {
        List<string> say = new List<string>();
        lock (gate)
        {
            foreach (BatteryDevice f in found)
            {
                // the same device reported twice (Bluetooth + HID): keep the HID reading
                bool dup = false;
                foreach (BatteryDevice o in found) if (o != f && o.Source != f.Source && f.Source == "Bluetooth" && Similar(o.Name, f.Name)) dup = true;
                if (dup) continue;
                BatteryDevice d;
                if (!devs.TryGetValue(f.Key, out d)) { d = f; devs[f.Key] = d; Log.W("batteries: found " + f.Name + " (" + f.Source + ") " + f.Level + "%"); }
                else { d.Name = f.Name; d.Kind = f.Kind; d.Level = f.Level; d.Charging = f.Charging; }
                d.Seen = DateTime.Now; d.Asleep = false;
                Record(d);
                d.HoursLeft = S.BattHistory ? Forecast(d.Key, d.Level, d.Charging) : double.NaN;
                if (S.BattAlerts)
                {
                    if (!d.Charging && d.Level >= 0 && d.Level <= S.BattLow) { if (!d.AlertedLow) { d.AlertedLow = true; say.Add(d.Name + " is at " + d.Level + "%"); } }
                    else if (d.Charging || d.Level > S.BattLow + 5) d.AlertedLow = false;
                    if (S.BattCharged > 0 && d.Charging && d.Level >= S.BattCharged) { if (!d.AlertedCharged) { d.AlertedCharged = true; say.Add(d.Name + " is charged to " + d.Level + "% - unplug it here to help the battery last longer"); } }
                    else if (!d.Charging) d.AlertedCharged = false;
                }
            }
        }
        SaveHistorySometimes();
        Action<string> n = Notify;
        if (n != null) foreach (string m in say) n(m);
    }
    static bool Similar(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        return a.Length > 3 && b.Length > 3 && (a.Contains(b) || b.Contains(a));
    }
    public static string KindOf(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("mouse") || n.Contains("viper") || n.Contains("deathadder") || n.Contains("basilisk") || n.Contains("superlight") || n.Contains("g pro") || n.Contains("g502") || n.Contains("g305") || n.Contains("mx master") || n.Contains("pulsar") || n.Contains("lamzu")) return "mouse";
        if (n.Contains("headset") || n.Contains("headphone") || n.Contains("buds") || n.Contains("airpods") || n.Contains("earbud") || n.Contains("arctis") || n.Contains("cloud") || n.Contains("blackshark") || n.Contains("barracuda") || n.Contains("kraken")) return "headset";
        if (n.Contains("keyboard") || n.Contains("keychron") || n.Contains("huntsman")) return "keyboard";
        if (n.Contains("controller") || n.Contains("gamepad") || n.Contains("dualsense") || n.Contains("xbox")) return "gamepad";
        return "other";
    }

    // ---- Bluetooth: DEVPKEY_Bluetooth_Battery on the device node
    static void Bluetooth(List<BatteryDevice> found)
    {
        DEVPROPKEY batt = new DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        DEVPROPKEY friendly = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
        DEVPROPKEY desc = new DEVPROPKEY("A45C254E-DF1C-4EFD-8020-67D146A850E0", 2);
        DEVPROPKEY container = new DEVPROPKEY("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
        IntPtr set = SetupDiGetClassDevsAll(IntPtr.Zero, null, IntPtr.Zero, 0x2 | 0x4);   // PRESENT | ALLCLASSES
        if (set == new IntPtr(-1)) return;
        try
        {
            Dictionary<string, BatteryDevice> byContainer = new Dictionary<string, BatteryDevice>();
            SP_DEVINFO_DATA d = new SP_DEVINFO_DATA(); d.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
            byte[] buf = new byte[512];
            for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref d); i++)
            {
                uint type; int req;
                if (!SetupDiGetDevicePropertyW(set, ref d, ref batt, out type, buf, buf.Length, out req, 0) || type != 3 || req < 1) continue;   // DEVPROP_TYPE_BYTE
                int level = buf[0]; if (level > 100) continue;
                string name = "";
                if (SetupDiGetDevicePropertyW(set, ref d, ref friendly, out type, buf, buf.Length, out req, 0) && type == 0x12) name = Encoding.Unicode.GetString(buf, 0, Math.Max(0, req - 2));
                if (name.Length == 0 && SetupDiGetDevicePropertyW(set, ref d, ref desc, out type, buf, buf.Length, out req, 0) && type == 0x12) name = Encoding.Unicode.GetString(buf, 0, Math.Max(0, req - 2));
                string key = "bt:" + name;
                if (SetupDiGetDevicePropertyW(set, ref d, ref container, out type, buf, 16, out req, 0) && type == 0xD) { byte[] gb = new byte[16]; Array.Copy(buf, gb, 16); key = "bt:" + new Guid(gb).ToString(); }
                name = name.Replace("Hands-Free AG Audio", "").Replace("Hands-Free", "").Replace("Avrcp Transport", "").Trim();
                if (name.Length == 0) name = "Bluetooth device";
                BatteryDevice b;
                if (byContainer.TryGetValue(key, out b)) { if (name.Length < b.Name.Length) b.Name = name; continue; }
                b = new BatteryDevice(); b.Key = key; b.Name = name; b.Level = level; b.Source = "Bluetooth"; b.Kind = KindOf(name);
                byContainer[key] = b; found.Add(b);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    // ---- HID devices (Logitech HID++, Razer)
    class HidIf { public string Path; public ushort Vid, Pid, Page, Usage, InLen, OutLen, FeatLen; public string Product = ""; }
    static List<HidIf> HidInterfaces(ushort onlyVid1, ushort onlyVid2)
    {
        List<HidIf> l = new List<HidIf>();
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevsIf(ref g, null, IntPtr.Zero, 0x2 | 0x10);   // PRESENT | DEVICEINTERFACE
        if (set == new IntPtr(-1)) return l;
        try
        {
            SP_DEVICE_INTERFACE_DATA d = new SP_DEVICE_INTERFACE_DATA(); d.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d); i++)
            {
                int req; SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr det = Marshal.AllocHGlobal(req);
                string path;
                try
                {
                    Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, det, req, out req, IntPtr.Zero)) continue;
                    path = Marshal.PtrToStringUni(new IntPtr(det.ToInt64() + 4));
                }
                finally { Marshal.FreeHGlobal(det); }
                string pl = path.ToLowerInvariant();
                if (!pl.Contains("vid_" + onlyVid1.ToString("x4")) && !pl.Contains("vid_" + onlyVid2.ToString("x4")) && !pl.Contains("vid&0002" + onlyVid1.ToString("x4")) && !pl.Contains("vid&0002" + onlyVid2.ToString("x4"))) continue;
                using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) continue;
                    HidIf f = new HidIf(); f.Path = path;
                    HIDD_ATTRIBUTES a = new HIDD_ATTRIBUTES(); a.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                    if (HidD_GetAttributes(h, ref a)) { f.Vid = a.VendorID; f.Pid = a.ProductID; }
                    IntPtr pd;
                    if (HidD_GetPreparsedData(h, out pd))
                    {
                        HIDP_CAPS c; HidP_GetCaps(pd, out c); HidD_FreePreparsedData(pd);
                        f.Page = c.UsagePage; f.Usage = c.Usage; f.InLen = c.InputReportByteLength; f.OutLen = c.OutputReportByteLength; f.FeatLen = c.FeatureReportByteLength;
                    }
                    StringBuilder sb = new StringBuilder(128);
                    if (HidD_GetProductString(h, sb, 256)) f.Product = sb.ToString().Trim();
                    l.Add(f);
                }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return l;
    }
    static void Hid(List<BatteryDevice> found)
    {
        List<HidIf> ifs = HidInterfaces(0x046D, 0x1532);
        HashSet<string> razerDone = new HashSet<string>();
        foreach (HidIf f in ifs)
        {
            if (f.Vid == 0x046D && ((f.Page == 0xFF00 && f.Usage == 0x0002) || (f.Page == 0xFF43 && f.Usage == 0x0202)) && f.InLen >= 20 && f.OutLen >= 20) Logitech(f, found);
            else if (f.Vid == 0x1532 && f.FeatLen == 91)
            {
                string id = f.Vid.ToString("X4") + ":" + f.Pid.ToString("X4");
                if (razerDone.Contains(id)) continue;
                if (Razer(f, found)) razerDone.Add(id);
            }
        }
    }

    // Logitech HID++ 2.0 over the long-report collection (20 bytes)
    const byte SW = 0x0B;
    static byte[] Hpp(FileStream fs, Microsoft.Win32.SafeHandles.SafeFileHandle h, int inLen, int outLen, byte dev, byte feat, byte func, byte[] args, int ms)
    {
        byte[] o = new byte[outLen]; o[0] = 0x11; o[1] = dev; o[2] = feat; o[3] = (byte)((func << 4) | SW);
        if (args != null) Array.Copy(args, 0, o, 4, Math.Min(args.Length, outLen - 4));
        IAsyncResult w = fs.BeginWrite(o, 0, outLen, null, null);
        if (!w.AsyncWaitHandle.WaitOne(ms)) { CancelIoEx(h, IntPtr.Zero); try { fs.EndWrite(w); } catch { } return null; }
        fs.EndWrite(w);
        DateTime end = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < end)
        {
            byte[] r = new byte[inLen];
            IAsyncResult ar = fs.BeginRead(r, 0, inLen, null, null);
            int left = (int)Math.Max(1, (end - DateTime.Now).TotalMilliseconds);
            if (!ar.AsyncWaitHandle.WaitOne(left)) { CancelIoEx(h, IntPtr.Zero); try { fs.EndRead(ar); } catch { } return null; }
            int n; try { n = fs.EndRead(ar); } catch { return null; }
            if (n < 7 || r[1] != dev) continue;
            if (r[2] == 0xFF && r[3] == feat && r[4] == o[3]) return null;               // HID++ 2.0 error
            if (r[0] == 0x10 && r[2] == 0x8F) return null;                                // HID++ 1.0 error (no such device)
            if ((r[0] == 0x11 || r[0] == 0x12) && r[2] == feat && r[3] == o[3]) return r;
        }
        return null;
    }
    static void Logitech(HidIf f, List<BatteryDevice> found)
    {
        using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(f.Path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))   // read/write, overlapped
        {
            if (h.IsInvalid) return;
            using (FileStream fs = new FileStream(h, FileAccess.ReadWrite, 1, true))
            {
                bool receiver = f.Product.IndexOf("receiver", StringComparison.OrdinalIgnoreCase) >= 0;
                byte[] idxs = receiver ? new byte[] { 1, 2, 3, 4, 5, 6 } : new byte[] { 0xFF };
                foreach (byte dev in idxs)
                {
                    Func<ushort, byte> feat = delegate(ushort id)
                    {
                        byte[] r = Hpp(fs, h, f.InLen, f.OutLen, dev, 0, 0, new byte[] { (byte)(id >> 8), (byte)id }, 250);
                        return r == null ? (byte)0 : r[4];
                    };
                    int level = -1; bool chg = false;
                    byte ub = feat(0x1004);
                    if (ub != 0)
                    {
                        byte[] r = Hpp(fs, h, f.InLen, f.OutLen, dev, ub, 1, null, 300);
                        if (r != null) { level = r[4]; chg = r[6] == 1 || r[6] == 2; if (r[6] == 3) level = Math.Max(level, 100); }
                    }
                    else
                    {
                        byte b0 = feat(0x1000);
                        if (b0 != 0)
                        {
                            byte[] r = Hpp(fs, h, f.InLen, f.OutLen, dev, b0, 0, null, 300);
                            if (r != null) { level = r[4]; chg = r[6] == 1 || r[6] == 2 || r[6] == 4; if (r[6] == 3) level = 100; }
                        }
                        else
                        {
                            byte bv = feat(0x1001);
                            if (bv != 0)
                            {
                                byte[] r = Hpp(fs, h, f.InLen, f.OutLen, dev, bv, 0, null, 300);
                                if (r != null) { int mv = (r[4] << 8) | r[5]; chg = (r[6] & 0x80) != 0; level = VoltPct(mv); }
                            }
                        }
                    }
                    if (level < 0 || level > 100) continue;
                    string name = f.Product; string kind = "other";
                    byte nf = feat(0x0005);
                    if (nf != 0)
                    {
                        byte[] r = Hpp(fs, h, f.InLen, f.OutLen, dev, nf, 0, null, 250);
                        int len = r == null ? 0 : r[4];
                        StringBuilder sb = new StringBuilder();
                        while (len > 0 && sb.Length < len)
                        {
                            byte[] c = Hpp(fs, h, f.InLen, f.OutLen, dev, nf, 1, new byte[] { (byte)sb.Length }, 250);
                            if (c == null) break;
                            int take = Math.Min(len - sb.Length, f.InLen - 4); int before = sb.Length;
                            for (int i = 0; i < take; i++) if (c[4 + i] != 0) sb.Append((char)c[4 + i]);
                            if (sb.Length == before) break;
                        }
                        if (sb.Length > 0) name = "Logitech " + sb.ToString().Trim();
                        byte[] t = Hpp(fs, h, f.InLen, f.OutLen, dev, nf, 2, null, 250);
                        if (t != null) { int ty = t[4]; kind = ty == 3 || ty == 4 || ty == 5 ? "mouse" : ty == 0 || ty == 2 ? "keyboard" : ty == 8 ? "headset" : ty == 12 ? "gamepad" : KindOf(name); }
                    }
                    if (kind == "other") kind = KindOf(name);
                    BatteryDevice b = new BatteryDevice(); b.Key = "logi:" + f.Pid.ToString("X4") + ":" + dev; b.Name = name; b.Kind = kind; b.Level = level; b.Charging = chg; b.Source = "Logitech";
                    found.Add(b);
                }
            }
        }
    }
    static int VoltPct(int mv)
    {
        int[] v = { 4186, 4067, 3989, 3922, 3859, 3811, 3778, 3751, 3717, 3647, 3500 };   // 100% .. 0% in 10% steps (Li-ion)
        if (mv >= v[0]) return 100; if (mv <= v[10]) return 0;
        for (int i = 1; i < v.Length; i++) if (mv >= v[i]) return 100 - i * 10 + (int)(10.0 * (mv - v[i]) / (v[i - 1] - v[i]));
        return 0;
    }

    // Razer: 90-byte feature report, command class 0x07 id 0x80 (battery) / 0x84 (charging)
    static bool Razer(HidIf f, List<BatteryDevice> found)
    {
        using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(f.Path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))   // feature reports only need no access rights
        {
            if (h.IsInvalid) return false;
            foreach (byte tid in new byte[] { 0x1F, 0x3F, 0xFF, 0x9F })
            {
                int lvl = RazerCmd(h, tid, 0x80);
                if (lvl < 0) continue;
                int c = RazerCmd(h, tid, 0x84);
                BatteryDevice b = new BatteryDevice(); b.Key = "razer:" + f.Pid.ToString("X4"); b.Name = f.Product.Length > 0 ? f.Product : "Razer device";
                b.Kind = KindOf(b.Name) == "other" ? "mouse" : KindOf(b.Name); b.Level = (int)Math.Round(lvl * 100.0 / 255); b.Charging = c == 1; b.Source = "Razer";
                found.Add(b);
                return true;
            }
        }
        return false;
    }
    static int RazerCmd(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte tid, byte id)
    {
        byte[] b = new byte[91];
        b[2] = tid; b[6] = 0x02; b[7] = 0x07; b[8] = id;
        byte crc = 0; for (int i = 3; i < 89; i++) crc ^= b[i]; b[89] = crc;
        if (!HidD_SetFeature(h, b, 91)) return -1;
        for (int tries = 0; tries < 6; tries++)
        {
            Thread.Sleep(40);
            byte[] r = new byte[91];
            if (!HidD_GetFeature(h, r, 91)) return -1;
            if (r[1] == 0x01) continue;                                  // busy: ask again
            if (r[1] == 0x02 && r[7] == 0x07 && r[8] == id) return r[10];
            return -1;                                                   // not supported / no answer (asleep)
        }
        return -1;
    }

    // ---- wireless headsets: HeadsetControl (official 4.3.0 binary, hash pinned)
    const string HcUrl = "https://github.com/Sapd/HeadsetControl/releases/download/4.3.0/headsetcontrol-windows-x86_64.exe";
    const string HcSha = "e371da043710ddb8fc70af77f2ccad1cd03f8c6f49ba423e08764ad7a94a3c40";
    static DateTime hcRetry = DateTime.MinValue;
    public static string HcPath { get { return Path.Combine(Config.Root, @"tools\headsetcontrol.exe"); } }
    static string Sha(string file) { using (System.Security.Cryptography.SHA256 s = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(s.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant(); }
    static bool EnsureHc()
    {
        if (File.Exists(HcPath)) return true;
        if (DateTime.Now < hcRetry) return false;
        hcRetry = DateTime.Now.AddHours(6);
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            Directory.CreateDirectory(Path.GetDirectoryName(HcPath));
            string tmp = HcPath + ".download";
            using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "PUPPYTOOL"; wc.DownloadFile(HcUrl, tmp); }
            string h = Sha(tmp);
            if (h != HcSha) { File.Delete(tmp); Log.W("batteries: HeadsetControl hash mismatch (" + h + ") - not used"); return false; }
            File.Move(tmp, HcPath);
            Log.W("batteries: HeadsetControl 4.3.0 downloaded (SHA-256 verified, GPL-3.0, github.com/Sapd/HeadsetControl)");
            return true;
        }
        catch (Exception ex) { Log.W("batteries: HeadsetControl download: " + ex.Message); return false; }
    }
    static void Headsets(List<BatteryDevice> found)
    {
        if (!EnsureHc()) return;
        if (Sha(HcPath) != HcSha) { Log.W("batteries: headsetcontrol.exe changed on disk - deleted"); try { File.Delete(HcPath); } catch { } return; }
        ProcessStartInfo si = new ProcessStartInfo(HcPath, "-b -o json"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true;
        string json;
        using (Process p = Process.Start(si))
        {
            json = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return; }
        }
        int at = json.IndexOf('{'); if (at < 0) return;
        Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json.Substring(at));
        if (!d.ContainsKey("devices") || d["devices"] == null) return;
        foreach (object o in (IEnumerable)d["devices"])
        {
            Dictionary<string, object> dev = o as Dictionary<string, object>;
            if (dev == null || !dev.ContainsKey("battery")) continue;
            Dictionary<string, object> bat = dev["battery"] as Dictionary<string, object>;
            if (bat == null) continue;
            string st = bat.ContainsKey("status") ? Convert.ToString(bat["status"]) : "";
            int lvl = bat.ContainsKey("level") && bat["level"] != null ? Convert.ToInt32(bat["level"]) : -1;
            if (st != "BATTERY_AVAILABLE" && st != "BATTERY_CHARGING") continue;
            string name = dev.ContainsKey("device") ? Convert.ToString(dev["device"]) : "Headset";
            BatteryDevice b = new BatteryDevice(); b.Key = "hc:" + name; b.Name = name; b.Kind = "headset"; b.Source = "HeadsetControl";
            b.Charging = st == "BATTERY_CHARGING"; b.Level = lvl < 0 ? -1 : Math.Min(100, lvl);
            if (b.Level < 0 && !b.Charging) continue;
            found.Add(b);
        }
    }

    // ---- history + forecast (time to empty)
    static Dictionary<string, List<long[]>> hist = new Dictionary<string, List<long[]>>();   // key -> [unix minute, level, charging]
    static string HistPath { get { return Path.Combine(Config.Root, "battery-history.json"); } }
    static DateTime histSaved = DateTime.MinValue; static bool histDirty;
    static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMinutes; }
    static void LoadHistory()
    {
        try
        {
            if (!File.Exists(HistPath)) return;
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(HistPath));
            foreach (KeyValuePair<string, object> kv in d)
            {
                List<long[]> l = new List<long[]>();
                foreach (object o in (IEnumerable)kv.Value)
                {
                    List<long> v = new List<long>(); foreach (object x in (IEnumerable)o) v.Add(Convert.ToInt64(x));
                    if (v.Count == 3) l.Add(v.ToArray());
                }
                hist[kv.Key] = l;
            }
        }
        catch (Exception ex) { Log.W("batteries: history: " + ex.Message); }
    }
    static void Record(BatteryDevice d)
    {
        if (!S.BattHistory || d.Level < 0) return;
        List<long[]> l; if (!hist.TryGetValue(d.Key, out l)) { l = new List<long[]>(); hist[d.Key] = l; }
        long now = Now();
        if (l.Count > 0) { long[] p = l[l.Count - 1]; if (p[1] == d.Level && p[2] == (d.Charging ? 1 : 0) && now - p[0] < 10) return; }
        l.Add(new long[] { now, d.Level, d.Charging ? 1 : 0 });
        while (l.Count > 0 && now - l[0][0] > 30 * 24 * 60) l.RemoveAt(0);
        histDirty = true;
    }
    static void SaveHistorySometimes()
    {
        if (!histDirty || (DateTime.Now - histSaved).TotalMinutes < 10) return;
        try { lock (gate) File.WriteAllText(HistPath, new JavaScriptSerializer().Serialize(hist)); histSaved = DateTime.Now; histDirty = false; }
        catch (Exception ex) { Log.W("batteries: history save: " + ex.Message); }
    }
    public static List<long[]> History(string key) { lock (gate) { List<long[]> l; return hist.TryGetValue(key, out l) ? new List<long[]>(l) : new List<long[]>(); } }
    public static void ClearHistory(string key) { lock (gate) { hist.Remove(key); histDirty = true; histSaved = DateTime.MinValue; } SaveHistorySometimes(); }
    // least squares over the current discharge: needs 4 readings, 2 hours and 3 points of decline
    static double Forecast(string key, int level, bool charging)
    {
        if (charging || level < 0) return double.NaN;
        List<long[]> l; if (!hist.TryGetValue(key, out l) || l.Count < 4) return double.NaN;
        int start = l.Count - 1;
        while (start > 0 && l[start - 1][2] == 0 && l[start - 1][1] >= l[start][1]) start--;
        int n = l.Count - start; if (n < 4) return double.NaN;
        double span = (l[l.Count - 1][0] - l[start][0]) / 60.0; if (span < 2) return double.NaN;
        if (l[start][1] - l[l.Count - 1][1] < 3) return double.NaN;
        double sx = 0, sy = 0, sxx = 0, sxy = 0; long x0 = l[start][0];
        for (int i = start; i < l.Count; i++) { double x = (l[i][0] - x0) / 60.0, y = l[i][1]; sx += x; sy += y; sxx += x * x; sxy += x * y; }
        double slope = (n * sxy - sx * sy) / (n * sxx - sx * sx);   // % per hour (negative)
        if (slope >= -0.05) return double.NaN;
        return level / -slope;
    }
}

// ---------------------------------------------------------------- microphone (default capture device, Core Audio)
static class Mic
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice dev);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr prm, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
        [PreserveSig] int GetChannelCount(out uint c);
        [PreserveSig] int SetMasterVolumeLevel(float l, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float l, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float l);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float l);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float l, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float l, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float l);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float l);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    static IAudioEndpointVolume Endpoint()
    {
        try
        {
            IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            IMMDevice dev;
            if (en.GetDefaultAudioEndpoint(1, 0, out dev) != 0 || dev == null) return null;   // capture, console role
            Guid iid = typeof(IAudioEndpointVolume).GUID; object o;
            if (dev.Activate(ref iid, 0x17, IntPtr.Zero, out o) != 0) return null;          // CLSCTX_ALL
            return (IAudioEndpointVolume)o;
        }
        catch { return null; }
    }
    // -1 no microphone, 0 on, 1 muted
    public static int State()
    {
        IAudioEndpointVolume v = Endpoint(); if (v == null) return -1;
        try { bool m; return v.GetMute(out m) == 0 ? (m ? 1 : 0) : -1; }
        finally { Marshal.ReleaseComObject(v); }
    }
    public static int Toggle()
    {
        IAudioEndpointVolume v = Endpoint(); if (v == null) return -1;
        try { bool m; if (v.GetMute(out m) != 0) return -1; Guid g = Guid.Empty; v.SetMute(!m, ref g); return m ? 0 : 1; }
        finally { Marshal.ReleaseComObject(v); }
    }
}

// global hotkey Ctrl+Alt+M (mute / unmute the default microphone)
class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    public Action Pressed; bool reg;
    public HotkeyWindow() { CreateHandle(new CreateParams()); }
    public bool Register() { if (!reg) reg = RegisterHotKey(Handle, 1, 0x0002 | 0x0001 | 0x4000, 0x4D); return reg; }   // CONTROL | ALT | NOREPEAT, M
    public void Unregister() { if (reg) { UnregisterHotKey(Handle, 1); reg = false; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && Pressed != null) Pressed();   // WM_HOTKEY
        base.WndProc(ref m);
    }
    public void Dispose() { Unregister(); DestroyHandle(); }
}

// ---------------------------------------------------------------- sensors + batteries + mic, next to the notification area
class InfoWidget : TaskbarWidget
{
    class Seg { public string Label = "", Value = ""; public Color Col = Color.White; public string Icon = ""; public int Level = -1; public bool Charging, Dim, Mic; public float X, W; }
    public TraySettings S;
    public Action OpenSettings;
    List<Seg> segs = new List<Seg>(); string sig = "";
    HoverCard card; readonly System.Windows.Forms.Timer hoverT = new System.Windows.Forms.Timer();
    public int MicState = -1;
    public InfoWidget(TraySettings s) : base("PUPPYTOOL Taskbar Info")
    {
        S = s;
        hoverT.Interval = 450; hoverT.Tick += delegate { hoverT.Stop(); ShowCard(); };
    }
    protected override void Dispose(bool disposing) { if (disposing) { hoverT.Dispose(); if (card != null) card.Dispose(); } base.Dispose(disposing); }

    static string F(double v, string fmt) { return double.IsNaN(v) ? "-" : v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture); }
    // rebuild the segments; re-render only when something visible changed
    public void Refresh(SensorData d, List<BatteryDevice> bats)
    {
        List<Seg> sens = new List<Seg>(), bat = new List<Seg>();
        if (S.SensorsOn && d != null)
        {
            List<string> cpu = new List<string>(), gpu = new List<string>();
            if (S.SCpu) cpu.Add(F(d.Cpu, "0") + "%"); if (S.SCpuTemp) cpu.Add(F(d.CpuTemp, "0") + "\u00b0"); if (S.SCpuPower) cpu.Add(F(d.CpuPower, "0") + "W");
            if (S.SGpu) gpu.Add(F(d.Gpu, "0") + "%"); if (S.SGpuTemp) gpu.Add(F(d.GpuTemp, "0") + "\u00b0"); if (S.SGpuClock) gpu.Add(F(d.GpuClock, "0")); if (S.SGpuPower) gpu.Add(F(d.GpuPower, "0") + "W");
            if (cpu.Count > 0) sens.Add(Make("CPU", string.Join(" ", cpu.ToArray()), Color.White));
            if (gpu.Count > 0) sens.Add(Make("GPU", string.Join(" ", gpu.ToArray()), Color.White));
            if (S.SVram) sens.Add(Make("VRAM", F(d.VramUsed, "0.0") + "G", Color.White));
            if (S.SRam) sens.Add(Make("RAM", F(d.Ram, "0") + "%", Color.White));
            if (S.SSsd) sens.Add(Make("SSD", F(d.Ssd, "0") + "\u00b0", Color.White));
            if (S.SNet) sens.Add(Make("NET", "\u2193" + F(d.Down, d.Down < 10 ? "0.0" : "0") + " \u2191" + F(d.Up, d.Up < 10 ? "0.0" : "0"), Color.White));
        }
        if (S.BattOn && bats != null)
            foreach (BatteryDevice b in bats)
            {
                Seg x = new Seg(); x.Icon = b.Kind; x.Level = b.Level; x.Charging = b.Charging; x.Dim = b.Asleep;
                string v = b.Level < 0 ? "?" : b.Level + (S.BattPct ? "%" : "");
                if (S.BattTimeLeft && !double.IsNaN(b.HoursLeft) && !b.Charging) v = b.HoursLeft >= 24 ? Math.Round(b.HoursLeft / 24) + "d" : Math.Max(1, Math.Round(b.HoursLeft)) + "h";
                x.Value = v;
                x.Col = b.Charging ? Color.FromArgb(120, 230, 150) : (b.Level >= 0 && b.Level <= S.BattLow ? Theme.Low : Color.White);
                if (b.Asleep) x.Col = Color.FromArgb(200, 200, 200);
                bat.Add(x);
            }
        List<Seg> all = new List<Seg>();
        if (S.SensorsFirst) { all.AddRange(sens); all.AddRange(bat); } else { all.AddRange(bat); all.AddRange(sens); }
        if (S.MicShow && MicState >= 0) { Seg m = new Seg(); m.Mic = true; m.Icon = "mic"; m.Level = MicState; m.Col = MicState == 1 ? Theme.Low : Color.White; m.Value = MicState == 1 ? "off" : ""; all.Add(m); }
        StringBuilder sb = new StringBuilder();
        foreach (Seg x in all) sb.Append(x.Label).Append('|').Append(x.Value).Append('|').Append(x.Icon).Append(x.Level).Append(x.Charging).Append(x.Dim).Append(x.Col.ToArgb()).Append(';');
        string ns = sb.ToString() + S.Rows + S.Offset;
        segs = all;
        if (ns != sig) { sig = ns; if (Place()) Render(); }
        else Place();   // the notification area grows / shrinks with its icons: follow it
        if (card != null && card.Visible) card.Fill(d, bats, MicState);
    }
    static Seg Make(string l, string v, Color c) { Seg s = new Seg(); s.Label = l; s.Value = v; s.Col = c; return s; }

    // layout: columns of 1 or 2 segments; width follows the content
    float scale = 1; List<float> colW = new List<float>();
    float Measure(Graphics g, Seg x, float lh)
    {
        using (Font fl = new Font(FontName("Segoe UI Semibold", "Segoe UI"), lh * 0.62f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font fv = new Font(FontName("Segoe UI Semibold", "Segoe UI"), lh * 0.78f, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            float w = 0;
            if (x.Icon.Length > 0) w += lh * 1.05f;
            if (x.Label.Length > 0) w += g.MeasureString(x.Label, fl, 400, StringFormat.GenericTypographic).Width + lh * 0.25f;
            if (x.Value.Length > 0) w += g.MeasureString(x.Value, fv, 400, StringFormat.GenericTypographic).Width;
            return w + lh * 0.2f;
        }
    }
    public override bool Place()
    {
        int tw, th; if (!TaskbarSize(out tw, out th) || segs.Count == 0 || BlockedByFullscreen()) { if (Visible) Hide(); return false; }
        scale = th / 48f;
        int rows = S.Rows == 1 ? 1 : 2; float lh = rows == 1 ? th * 0.42f : th * 0.36f;
        colW.Clear(); float total = 0, gap = 12f * scale;
        using (Bitmap b = new Bitmap(4, 4)) using (Graphics g = Graphics.FromImage(b))
            for (int i = 0; i < segs.Count; i += rows)
            {
                float w = Measure(g, segs[i], lh);
                if (rows == 2 && i + 1 < segs.Count) w = Math.Max(w, Measure(g, segs[i + 1], lh));
                colW.Add(w); total += w + gap;
            }
        int width = (int)Math.Ceiling(total + 6 * scale), height = th;
        int nl = NotifyLeft(); int right = nl > 0 ? nl - (int)(4 * scale) : tw - (int)(th * 6.5);
        int x = right - width - S.Offset;
        if (x < 0) x = 0;
        MoveTo(x, 0, Math.Max(8, width), height);
        if (!Visible) Show();
        return true;
    }
    public override void Render()
    {
        int w = BarW, h = BarH; if (w < 8 || h < 8 || segs.Count == 0) return;
        int rows = S.Rows == 1 ? 1 : 2; float lh = rows == 1 ? h * 0.42f : h * 0.36f;
        using (Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(1, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                string fn = FontName("Segoe UI Semibold", "Segoe UI");
                using (FontFamily fam = new FontFamily(fn))
                {
                    float x = 3 * scale, gap = 12f * scale; int col = 0;
                    for (int i = 0; i < segs.Count; i += rows, col++)
                    {
                        for (int r = 0; r < rows && i + r < segs.Count; r++)
                        {
                            float cy = rows == 1 ? h / 2f : (r == 0 ? h * 0.29f : h * 0.71f);
                            if (rows == 2 && i + 1 >= segs.Count) cy = h / 2f;
                            Seg sg = segs[i + r]; sg.X = x; sg.W = colW[col];
                            DrawSeg(g, fam, sg, x, cy, lh);
                        }
                        x += colW[col] + gap;
                    }
                }
            }
            Push(bmp);
        }
    }
    void DrawSeg(Graphics g, FontFamily fam, Seg sg, float x, float cy, float lh)
    {
        float s = lh / 17f;
        using (GraphicsPath p = new GraphicsPath())
        using (GraphicsPath lab = new GraphicsPath())
        using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
        {
            sf.LineAlignment = StringAlignment.Center; sf.FormatFlags |= StringFormatFlags.NoWrap;
            float cx = x;
            if (sg.Icon.Length > 0) { DrawIcon(p, sg, cx, cy, lh); cx += lh * 1.05f; }
            if (sg.Label.Length > 0)
            {
                lab.AddString(sg.Label, fam, (int)FontStyle.Regular, lh * 0.62f, new RectangleF(cx, cy - lh, 400, lh * 2), sf);
                using (Graphics mg = Graphics.FromImage(new Bitmap(1, 1))) using (Font fl = new Font(fam, lh * 0.62f, FontStyle.Regular, GraphicsUnit.Pixel))
                    cx += mg.MeasureString(sg.Label, fl, 400, StringFormat.GenericTypographic).Width + lh * 0.25f;
            }
            if (sg.Value.Length > 0) p.AddString(sg.Value, fam, (int)FontStyle.Regular, lh * 0.78f, new RectangleF(cx, cy - lh, 400, lh * 2), sf);
            if (sg.Label.Length > 0) Outlined(g, lab, s * 0.8f, Color.FromArgb(sg.Dim ? 150 : 215, 210, 195, 255));
            Outlined(g, p, s * 0.8f, sg.Dim ? Color.FromArgb(170, sg.Col) : sg.Col);
        }
    }
    // small vector icons: mouse, headset, keyboard, gamepad, battery, microphone
    static void DrawIcon(GraphicsPath p, Seg sg, float x, float cy, float lh)
    {
        float u = lh * 0.9f, t = Math.Max(1.4f, u * 0.11f);
        RectangleF b = new RectangleF(x, cy - u / 2, u, u);
        using (Pen pen = new Pen(Color.Black, t))
        using (GraphicsPath o = new GraphicsPath())
        {
            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
            switch (sg.Icon)
            {
                case "mouse":
                    o.AddPath(Theme.Round(new RectangleF(b.X + u * 0.22f, b.Y + u * 0.02f, u * 0.56f, u * 0.96f), u * 0.27f), false);
                    o.StartFigure(); o.AddLine(b.X + u * 0.5f, b.Y + u * 0.1f, b.X + u * 0.5f, b.Y + u * 0.36f);
                    break;
                case "headset":
                    o.AddArc(b.X + u * 0.1f, b.Y + u * 0.04f, u * 0.8f, u * 0.8f, 180, 180);
                    p.AddPath(Theme.Round(new RectangleF(b.X + u * 0.04f, b.Y + u * 0.45f, u * 0.24f, u * 0.45f), u * 0.08f), false);
                    p.AddPath(Theme.Round(new RectangleF(b.X + u * 0.72f, b.Y + u * 0.45f, u * 0.24f, u * 0.45f), u * 0.08f), false);
                    break;
                case "keyboard":
                    o.AddPath(Theme.Round(new RectangleF(b.X, b.Y + u * 0.2f, u, u * 0.6f), u * 0.1f), false);
                    o.StartFigure(); o.AddLine(b.X + u * 0.25f, b.Y + u * 0.62f, b.X + u * 0.75f, b.Y + u * 0.62f);
                    break;
                case "gamepad":
                    o.AddPath(Theme.Round(new RectangleF(b.X, b.Y + u * 0.22f, u, u * 0.56f), u * 0.26f), false);
                    o.StartFigure(); o.AddLine(b.X + u * 0.22f, b.Y + u * 0.5f, b.X + u * 0.42f, b.Y + u * 0.5f);
                    o.StartFigure(); o.AddLine(b.X + u * 0.32f, b.Y + u * 0.4f, b.X + u * 0.32f, b.Y + u * 0.6f);
                    break;
                case "mic":
                    o.AddPath(Theme.Round(new RectangleF(b.X + u * 0.34f, b.Y, u * 0.32f, u * 0.6f), u * 0.16f), false);
                    o.StartFigure(); o.AddArc(b.X + u * 0.2f, b.Y + u * 0.22f, u * 0.6f, u * 0.5f, 0, 180);
                    o.StartFigure(); o.AddLine(b.X + u * 0.5f, b.Y + u * 0.72f, b.X + u * 0.5f, b.Y + u * 0.95f);
                    if (sg.Level == 1) { o.StartFigure(); o.AddLine(b.X + u * 0.12f, b.Y + u * 0.05f, b.X + u * 0.88f, b.Y + u * 0.95f); }
                    break;
                default:
                    o.AddPath(Theme.Round(new RectangleF(b.X, b.Y + u * 0.25f, u * 0.86f, u * 0.5f), u * 0.08f), false);
                    p.AddRectangle(new RectangleF(b.X + u * 0.88f, b.Y + u * 0.4f, u * 0.1f, u * 0.2f));
                    if (sg.Level >= 0) p.AddRectangle(new RectangleF(b.X + u * 0.12f, b.Y + u * 0.36f, u * 0.62f * Math.Max(0.08f, sg.Level / 100f), u * 0.28f));
                    break;
            }
            if (sg.Charging) { o.StartFigure(); o.AddLines(new PointF[] { new PointF(b.Right - u * 0.05f, b.Y + u * 0.02f), new PointF(b.Right - u * 0.22f, b.Y + u * 0.2f), new PointF(b.Right - u * 0.08f, b.Y + u * 0.2f), new PointF(b.Right - u * 0.25f, b.Y + u * 0.4f) }); }
            if (o.PointCount > 0) { o.Widen(pen); p.AddPath(o, false); }
        }
    }

    // mouse: click = settings, click on the microphone = mute / unmute, rest = details card
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            foreach (Seg sg in segs)
                if (sg.Mic && e.X >= sg.X && e.X <= sg.X + sg.W) { MicState = Mic.Toggle(); sig = ""; Refresh(Sensors.Last, S.BattOn ? Batteries.List() : null); return; }
            if (card != null) card.Hide();
            if (OpenSettings != null) OpenSettings();
        }
        base.OnMouseUp(e);
    }
    protected override void OnMouseEnter(EventArgs e) { hoverT.Stop(); hoverT.Start(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverT.Stop(); if (card != null) card.Hide(); base.OnMouseLeave(e); }
    void ShowCard()
    {
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) return;
        if (card == null || card.IsDisposed) card = new HoverCard();
        card.Fill(Sensors.Last, S.BattOn ? Batteries.List() : null, MicState);
        Point p = PointToScreen(Point.Empty);
        int x = Math.Max(0, Math.Min(p.X + Width - card.Width, Screen.FromPoint(p).WorkingArea.Right - card.Width - 4));
        card.Location = new Point(x, p.Y - card.Height - 8);
        if (!card.Visible) card.Show();
    }
}

// details on hover: every sensor, every battery with source, age, time left and the last 24 hours
class HoverCard : Form
{
    List<string[]> lines = new List<string[]>(); List<BatteryDevice> bats = new List<BatteryDevice>();
    public HoverCard()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
        BackColor = Theme.Card; DoubleBuffered = true; Width = 320;
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008; return cp; } }
    static string F(double v, string fmt, string unit) { return double.IsNaN(v) ? "n/a" : v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture) + unit; }
    static string Age(DateTime t) { double m = (DateTime.Now - t).TotalMinutes; return m < 1 ? "now" : m < 60 ? (int)m + " min ago" : (int)(m / 60) + " h ago"; }
    public void Fill(SensorData d, List<BatteryDevice> b, int mic)
    {
        lines.Clear(); bats = b ?? new List<BatteryDevice>();
        if (d != null)
        {
            lines.Add(new string[] { "CPU", F(d.Cpu, "0", " %") + "   " + F(d.CpuTemp, "0", " \u00b0C") + "   " + F(d.CpuPower, "0", " W") });
            if (d.CpuTempNote.Length > 0) lines.Add(new string[] { "", d.CpuTempNote });
            lines.Add(new string[] { "GPU", F(d.Gpu, "0", " %") + "   " + F(d.GpuTemp, "0", " \u00b0C") + "   " + F(d.GpuClock, "0", " MHz") + "   " + F(d.GpuPower, "0", " W") });
            lines.Add(new string[] { "VRAM", F(d.VramUsed, "0.0", "") + " / " + F(d.VramTotal, "0.0", " GB") });
            lines.Add(new string[] { "RAM", F(d.Ram, "0", " %") + "   " + F(d.RamUsed, "0.0", "") + " / " + F(d.RamTotal, "0.0", " GB") });
            lines.Add(new string[] { "SSD", F(d.Ssd, "0", " \u00b0C") });
            lines.Add(new string[] { "Network", "\u2193 " + F(d.Down, "0.0", " Mbps") + "   \u2191 " + F(d.Up, "0.0", " Mbps") });
        }
        if (mic >= 0) lines.Add(new string[] { "Microphone", mic == 1 ? "muted (click the mic or Ctrl+Alt+M)" : "on" });
        Height = 16 + lines.Count * 20 + bats.Count * 62 + (bats.Count > 0 ? 8 : 0);
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (Pen bp = new Pen(Theme.Line)) g.DrawRectangle(bp, 0, 0, Width - 1, Height - 1);
        int y = 8;
        using (Font fl = new Font("Segoe UI Semibold", 8.5f)) using (Font fv = new Font("Segoe UI", 8.5f))
        using (SolidBrush mb = new SolidBrush(Theme.Muted)) using (SolidBrush tb = new SolidBrush(Theme.Text))
        {
            foreach (string[] l in lines) { g.DrawString(l[0], fl, mb, 10, y); g.DrawString(l[1], fv, tb, 86, y); y += 20; }
            if (bats.Count > 0) y += 8;
            foreach (BatteryDevice b in bats)
            {
                string st = b.Level < 0 ? "charging" : b.Level + " %" + (b.Charging ? ", charging" : "");
                if (!double.IsNaN(b.HoursLeft) && !b.Charging) st += ", ~" + (b.HoursLeft >= 24 ? (b.HoursLeft / 24).ToString("0.0") + " days" : b.HoursLeft.ToString("0") + " h") + " left";
                g.DrawString(b.Name, fl, tb, 10, y);
                g.DrawString(st + "   (" + b.Source + ", " + (b.Asleep ? "asleep, last " : "") + Age(b.Seen) + ")", fv, mb, 10, y + 16);
                Spark(g, b, new RectangleF(10, y + 36, Width - 20, 18));
                y += 62;
            }
        }
    }
    // last 24 h of readings: violet line, green where it was charging
    static void Spark(Graphics g, BatteryDevice b, RectangleF r)
    {
        List<long[]> h = Batteries.History(b.Key);
        long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMinutes, from = now - 24 * 60;
        using (SolidBrush bg = new SolidBrush(Theme.Panel)) g.FillRectangle(bg, r);
        PointF? prev = null;
        foreach (long[] p in h)
        {
            if (p[0] < from) continue;
            PointF pt = new PointF(r.X + r.Width * (p[0] - from) / (24f * 60), r.Bottom - r.Height * p[1] / 100f);
            if (prev.HasValue) using (Pen pen = new Pen(p[2] == 1 ? Color.FromArgb(120, 230, 150) : Theme.Accent2, 1.6f)) g.DrawLine(pen, prev.Value, pt);
            prev = pt;
        }
        if (!prev.HasValue) using (Font f = new Font("Segoe UI", 7.5f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString("no readings in the last 24 hours yet", f, mb, r.X + 4, r.Y + 2);
    }
}

// ---------------------------------------------------------------- tray host: creates / removes the widgets, pauses reads in game
static class TrayHost
{
    public static TraySettings S;
    static TrayApp app; static SynchronizationContext ui;
    static MediaWidget media; static InfoWidget info; static HotkeyWindow hk;
    static readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
    static bool game; static DateTime lastInfo = DateTime.MinValue, retryAt = DateTime.MinValue;
    static TrayForm form;

    public static void Start(TrayApp a)
    {
        app = a; ui = SynchronizationContext.Current;
        S = TraySettings.Load();
        Batteries.Notify = delegate(string m) { ui.Post(delegate { app.Notify(m); }, null); };
        t.Interval = 1000; t.Tick += delegate { Check(); };
        Apply(); t.Start();
    }
    public static void Game(bool running)
    {
        game = running;
        Sensors.Paused = running; Batteries.Paused = running;
        if (!running) Batteries.RefreshNow();
    }
    public static string Summary()
    {
        if (S == null) return "";
        List<string> on = new List<string>();
        if (S.MediaOn) on.Add("media"); if (S.SensorsOn) on.Add("sensors"); if (S.BattOn) on.Add("batteries");
        return on.Count == 0 ? "all off" : string.Join(", ", on.ToArray());
    }
    public static void OpenForm()
    {
        if (form == null || form.IsDisposed) form = new TrayForm();
        form.Show(); form.Activate();
    }

    public static void Apply()
    {
        try
        {
            Retire();
            Sensors.IntervalMs = S.Interval; Sensors.WantCpuTemp = S.SCpuTemp || S.SCpuPower; Sensors.Wanted = S.SensorsOn;
            if (S.SensorsOn) Sensors.Start();
            Batteries.S = S; Batteries.Wanted = S.BattOn;
            if (S.BattOn) { Batteries.Start(); Batteries.RefreshNow(); }
            if (S.MediaOn && media == null && TaskbarWidget.Taskbar() != IntPtr.Zero) { media = new MediaWidget(S); IntPtr h = media.Handle; if (!media.DockIn()) { Log.W("tray: media bar could not dock into the taskbar"); media.Dispose(); media = null; } else media.Begin(); }
            else if (!S.MediaOn && media != null) { media.Dispose(); media = null; }
            if (media != null) { media.S = S; media.Render(); }
            bool wantInfo = S.SensorsOn || S.BattOn || S.MicShow;
            if (wantInfo && info == null && TaskbarWidget.Taskbar() != IntPtr.Zero) { info = new InfoWidget(S); IntPtr h = info.Handle; if (!info.DockIn()) { Log.W("tray: sensors/batteries could not dock into the taskbar"); info.Dispose(); info = null; } else info.OpenSettings = OpenForm; }
            else if (!wantInfo && info != null) { info.Dispose(); info = null; }
            if (info != null) { info.S = S; lastInfo = DateTime.MinValue; }
            if (S.MicKey)
            {
                if (hk == null) { hk = new HotkeyWindow(); hk.Pressed = delegate { int st = Mic.Toggle(); if (st >= 0) app.Notify(st == 1 ? "Microphone muted" : "Microphone on"); lastInfo = DateTime.MinValue; }; }
                if (!hk.Register()) app.Notify("Ctrl+Alt+M is already used by another app - the mic hotkey is off.");
            }
            else if (hk != null) { hk.Dispose(); hk = null; }
            Check();
        }
        catch (Exception ex) { Log.W("tray: apply: " + ex.Message); }
    }
    static void Check()
    {
        try
        {
            bool lost = (media != null && media.DockLost()) || (info != null && info.DockLost());
            if (lost)
            {
                Log.W("tray: the taskbar was recreated (Explorer restart) - docking again");
                if (media != null) { media.Dispose(); media = null; }
                if (info != null) { info.Dispose(); info = null; }
                Apply(); return;
            }
            if (((S.MediaOn && media == null) || ((S.SensorsOn || S.BattOn || S.MicShow) && info == null)) && DateTime.Now > retryAt && TaskbarWidget.Taskbar() != IntPtr.Zero)
            { retryAt = DateTime.Now.AddSeconds(15); Apply(); return; }
            bool hidden = game || TaskbarWidget.FullscreenActive();
            Sensors.Paused = hidden;
            MediaSession.BarWanted = media != null && !hidden;
            if (info != null && !hidden && (DateTime.Now - lastInfo).TotalMilliseconds >= Math.Min(S.Interval, 2000) - 50)
            {
                lastInfo = DateTime.Now;
                if (S.MicShow) info.MicState = Mic.State(); else info.MicState = -1;
                info.Refresh(S.SensorsOn ? Sensors.Last : null, S.BattOn ? Batteries.List() : null);
            }
        }
        catch (Exception ex) { Log.W("tray: " + ex.Message); }
    }

    // the standalone apps this replaces: stop and remove their autostart (their files stay; PawnIO stays installed)
    static bool rMedia, rSensors, rBatt;
    static void Retire()
    {
        string startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "");
        try
        {
            if (S.MediaOn && !rMedia)
            {
                rMedia = true;
                string lnk = Path.Combine(startup, "PUPPYOS Media Bar.lnk");
                if (File.Exists(lnk)) { File.Delete(lnk); Log.W("tray: old media bar autostart removed"); }
                KillByCommandLine("PUPPYOS-MediaBar");
            }
            if (S.SensorsOn && !rSensors)
            {
                rSensors = true;
                string lnk = Path.Combine(startup, "TraySense.lnk");
                if (File.Exists(lnk)) { File.Delete(lnk); Log.W("tray: TraySense autostart removed"); }
                RemoveRun("TraySense");
                foreach (Process p in Process.GetProcessesByName("TraySense")) { try { p.Kill(); Log.W("tray: TraySense closed"); } catch { } p.Dispose(); }
                try { ProcessStartInfo si = new ProcessStartInfo("schtasks.exe", "/Delete /F /TN TraySense"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true; using (Process p = Process.Start(si)) p.WaitForExit(10000); } catch { }
            }
            if (S.BattOn && !rBatt)
            {
                rBatt = true;
                RemoveRun("BatteryHub");
                foreach (Process p in Process.GetProcessesByName("BatteryHub")) { try { p.Kill(); Log.W("tray: BatteryHub closed"); } catch { } p.Dispose(); }
            }
        }
        catch (Exception ex) { Log.W("tray: retire: " + ex.Message); }
    }
    static void RemoveRun(string match)
    {
        foreach (Microsoft.Win32.RegistryKey root in new Microsoft.Win32.RegistryKey[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            try
            {
                using (Microsoft.Win32.RegistryKey k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) continue;
                    foreach (string n in k.GetValueNames())
                        if (n.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0 || Convert.ToString(k.GetValue(n)).IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0)
                        { k.DeleteValue(n, false); Log.W("tray: autostart '" + n + "' removed"); }
                }
            }
            catch { }
    }
    static void KillByCommandLine(string part)
    {
        try
        {
            using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'powershell.exe' OR Name = 'wscript.exe'"))
                foreach (ManagementObject o in q.Get())
                {
                    string cl = Convert.ToString(o["CommandLine"]);
                    if (cl.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try { using (Process p = Process.GetProcessById(Convert.ToInt32(o["ProcessId"]))) p.Kill(); Log.W("tray: old media bar closed"); } catch { }
                }
        }
        catch { }
    }
}

// ---------------------------------------------------------------- Tray customization window
class TrayForm : Form
{
    readonly TraySettings s;
    readonly Panel[] pages = new Panel[4]; readonly VButton[] tabs = new VButton[4];
    ListBox devList; Label pawn;
    public TrayForm()
    {
        s = TrayHost.S;
        Text = "PUPPYTOOL - Tray customization"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(480, 560);
        string[] names = { "Media bar", "Sensors", "Batteries", "Taskbar" };
        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            VButton tb = new VButton(); tb.Tab = true; tb.Text = names[i]; tb.Location = new Point(12 + i * 114, 10); tb.Size = new Size(110, 30); tb.Selected = i == 0;
            tb.Click += delegate { for (int j = 0; j < 4; j++) { tabs[j].Selected = j == idx; tabs[j].Invalidate(); pages[j].Visible = j == idx; } };
            Controls.Add(tb); tabs[i] = tb;
            Panel p = new Panel(); p.Location = new Point(0, 50); p.Size = new Size(480, 510); p.BackColor = Theme.Bg; p.Visible = i == 0; Controls.Add(p); pages[i] = p;
        }
        int y;
        // ---- media bar
        Panel m = pages[0]; y = 8;
        Chk(m, "Show the media bar in the middle of the taskbar", s.MediaOn, ref y, delegate(bool v) { s.MediaOn = v; });
        Chk(m, "Show the artist under the song", s.MediaArtist, ref y, delegate(bool v) { s.MediaArtist = v; });
        Note(m, "Previous / play-pause / next for whatever Windows' media info shows (Spotify incl. SpotX," + Environment.NewLine +
                "browsers, ...). Mouse wheel over the bar = volume. Hidden when nothing is playing.", ref y);
        // ---- sensors
        Panel se = pages[1]; y = 8;
        Chk(se, "Show sensors next to the notification area (was TraySense)", s.SensorsOn, ref y, delegate(bool v) { s.SensorsOn = v; });
        y += 4; Head(se, "Values", ref y);
        int y0 = y;
        Chk2(se, "CPU load", s.SCpu, 16, ref y, delegate(bool v) { s.SCpu = v; });
        Chk2(se, "CPU temperature", s.SCpuTemp, 16, ref y, delegate(bool v) { s.SCpuTemp = v; });
        Chk2(se, "CPU power", s.SCpuPower, 16, ref y, delegate(bool v) { s.SCpuPower = v; });
        Chk2(se, "RAM", s.SRam, 16, ref y, delegate(bool v) { s.SRam = v; });
        Chk2(se, "SSD temperature", s.SSsd, 16, ref y, delegate(bool v) { s.SSsd = v; });
        Chk2(se, "Network speed", s.SNet, 16, ref y, delegate(bool v) { s.SNet = v; });
        int y1 = y; y = y0;
        Chk2(se, "GPU load", s.SGpu, 250, ref y, delegate(bool v) { s.SGpu = v; });
        Chk2(se, "GPU temperature", s.SGpuTemp, 250, ref y, delegate(bool v) { s.SGpuTemp = v; });
        Chk2(se, "GPU clock", s.SGpuClock, 250, ref y, delegate(bool v) { s.SGpuClock = v; });
        Chk2(se, "GPU power", s.SGpuPower, 250, ref y, delegate(bool v) { s.SGpuPower = v; });
        Chk2(se, "VRAM used", s.SVram, 250, ref y, delegate(bool v) { s.SVram = v; });
        y = Math.Max(y, y1) + 6;
        Combo(se, "Layout", new string[] { "One row", "Two rows" }, s.Rows == 1 ? 0 : 1, ref y, delegate(int i) { s.Rows = i == 0 ? 1 : 2; });
        Combo(se, "Refresh", new string[] { "every second", "every 2 seconds", "every 5 seconds (lowest load)" }, s.Interval <= 1000 ? 0 : s.Interval <= 2000 ? 1 : 2, ref y, delegate(int i) { s.Interval = i == 0 ? 1000 : i == 1 ? 2000 : 5000; });
        y += 6; Head(se, "CPU temperature / power", ref y);
        pawn = new Label(); pawn.AutoSize = false; pawn.Size = new Size(440, 36); pawn.Location = new Point(18, y); pawn.ForeColor = Theme.Muted; se.Controls.Add(pawn); y += 38;
        Button ip = Btn(se, "Install PawnIO", 18, y, 140);
        ip.Click += delegate
        {
            ip.Enabled = false; pawn.Text = "Downloading the official PawnIO installer and checking its signature...";
            Sensors.InstallPawnIo(delegate(string err) { if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { ip.Enabled = true; pawn.Text = err.Length == 0 ? "PawnIO installed - the temperature shows within a few seconds." : "PawnIO install failed: " + err; }); });
        };
        y += 34;
        Note(se, "Values pause while a game or anything fullscreen runs (no extra driver calls in game)." + Environment.NewLine +
                 "PawnIO is the signed open-source driver LibreHardwareMonitor uses; MSRs are only read.", ref y);
        // ---- batteries
        Panel b = pages[2]; y = 8;
        Chk(b, "Show device batteries next to the notification area (was BatteryHub)", s.BattOn, ref y, delegate(bool v) { s.BattOn = v; });
        int yb = y;
        Chk2(b, "Percent sign", s.BattPct, 16, ref y, delegate(bool v) { s.BattPct = v; });
        Chk2(b, "Keep last level of sleeping devices", s.BattAsleep, 16, ref y, delegate(bool v) { s.BattAsleep = v; });
        Chk2(b, "Record battery history", s.BattHistory, 16, ref y, delegate(bool v) { s.BattHistory = v; });
        Chk2(b, "Show time left instead of %", s.BattTimeLeft, 16, ref y, delegate(bool v) { s.BattTimeLeft = v; });
        int yb1 = y; y = yb;
        Chk2(b, "Bluetooth devices", s.BattBluetooth, 250, ref y, delegate(bool v) { s.BattBluetooth = v; });
        Chk2(b, "Logitech / Razer (USB)", s.BattHid, 250, ref y, delegate(bool v) { s.BattHid = v; });
        Chk2(b, "Wireless headsets", s.BattHeadset, 250, ref y, delegate(bool v) { s.BattHeadset = v; });
        Chk2(b, "Battery alerts", s.BattAlerts, 250, ref y, delegate(bool v) { s.BattAlerts = v; });
        y = Math.Max(y, yb1) + 4;
        Combo(b, "Low battery at", new string[] { "10 %", "15 %", "20 %", "25 %", "30 %" }, Math.Max(0, Math.Min(4, s.BattLow / 5 - 2)), ref y, delegate(int i) { s.BattLow = (i + 2) * 5; });
        Combo(b, "Tell me when charged to", new string[] { "off", "80 %", "85 %", "90 %", "95 %", "100 %" }, s.BattCharged == 0 ? 0 : Math.Max(1, Math.Min(5, (s.BattCharged - 75) / 5)), ref y, delegate(int i) { s.BattCharged = i == 0 ? 0 : 75 + i * 5; });
        Combo(b, "Check every", new string[] { "30 seconds", "minute", "2 minutes", "5 minutes" }, s.BattEvery <= 30 ? 0 : s.BattEvery <= 60 ? 1 : s.BattEvery <= 120 ? 2 : 3, ref y, delegate(int i) { s.BattEvery = i == 0 ? 30 : i == 1 ? 60 : i == 2 ? 120 : 300; });
        devList = new ListBox(); devList.Location = new Point(18, y + 4); devList.Size = new Size(440, 92); devList.BackColor = Theme.Panel; devList.ForeColor = Theme.Text; devList.BorderStyle = BorderStyle.None; b.Controls.Add(devList);
        y += 102;
        Button rf = Btn(b, "Refresh now", 18, y, 110); rf.Click += delegate { Batteries.RefreshNow(); devList.Items.Clear(); devList.Items.Add("Scanning your devices..."); };
        Button ch = Btn(b, "Clear history", 134, y, 110);
        ch.Click += delegate
        {
            List<BatteryDevice> l = Batteries.List();
            if (devList.SelectedIndex < 0 || devList.SelectedIndex >= l.Count) { MessageBox.Show(this, "Pick a device in the list first.", "PUPPYTOOL"); return; }
            Batteries.ClearHistory(l[devList.SelectedIndex].Key); FillDevices();
        };
        y += 36;
        Note(b, "Read-only battery queries, never while a game runs. Headsets use HeadsetControl 4.3.0 (official" + Environment.NewLine +
                "GPL-3.0 binary from github.com/Sapd/HeadsetControl, downloaded once, SHA-256 checked).", ref y);
        // ---- taskbar
        Panel tk = pages[3]; y = 8;
        Combo(tk, "Distance from the clock", new string[] { "-40 px (closer)", "-20 px", "0 px", "20 px", "40 px", "80 px", "120 px", "200 px" }, Array.IndexOf(new int[] { -40, -20, 0, 20, 40, 80, 120, 200 }, s.Offset) < 0 ? 2 : Array.IndexOf(new int[] { -40, -20, 0, 20, 40, 80, 120, 200 }, s.Offset), ref y,
              delegate(int i) { s.Offset = new int[] { -40, -20, 0, 20, 40, 80, 120, 200 }[i]; });
        Chk(tk, "Sensors before the batteries", s.SensorsFirst, ref y, delegate(bool v) { s.SensorsFirst = v; });
        Chk(tk, "Show the microphone (click it to mute / unmute)", s.MicShow, ref y, delegate(bool v) { s.MicShow = v; });
        Chk(tk, "Ctrl+Alt+M mutes / unmutes the microphone everywhere", s.MicKey, ref y, delegate(bool v) { s.MicKey = v; });
        Note(tk, "Both bars are docked into the taskbar itself, so Windows hides them with the taskbar - they" + Environment.NewLine +
                 "never draw over a fullscreen game. Hover the sensors / batteries for details, click for this window.", ref y);
        FillDevices(); PawnText();
        System.Windows.Forms.Timer rt = new System.Windows.Forms.Timer(); rt.Interval = 2000; rt.Tick += delegate { FillDevices(); PawnText(); }; rt.Start();
        FormClosed += delegate { rt.Dispose(); };
    }
    void PawnText()
    {
        if (pawn == null || !ip0()) return;
        SensorData d = Sensors.Last;
        pawn.Text = !Sensors.PawnIoInstalled ? "PawnIO isn't installed - CPU temperature and power need it." :
                    !double.IsNaN(d.CpuTemp) ? "Working: CPU " + d.CpuTemp.ToString("0") + " \u00b0C" + (double.IsNaN(d.CpuPower) ? "" : ", " + d.CpuPower.ToString("0") + " W") + "." :
                    Sensors.CpuNote.Length > 0 ? Sensors.CpuNote : "PawnIO is installed - waiting for the first reading.";
    }
    bool ip0() { return IsHandleCreated && !IsDisposed; }
    void FillDevices()
    {
        if (devList == null || !ip0()) return;
        List<BatteryDevice> l = Batteries.List();
        int sel = devList.SelectedIndex;
        devList.BeginUpdate(); devList.Items.Clear();
        foreach (BatteryDevice d in l) devList.Items.Add(d.Name + "  -  " + (d.Level < 0 ? "?" : d.Level + " %") + (d.Charging ? ", charging" : "") + (d.Asleep ? ", asleep" : "") + "  (" + d.Source + ")");
        if (l.Count == 0) devList.Items.Add(s.BattOn ? "No devices with battery info found yet." : "Batteries are off.");
        if (sel >= 0 && sel < devList.Items.Count) devList.SelectedIndex = sel;
        devList.EndUpdate();
    }
    void Changed() { s.Save(); TrayHost.Apply(); }
    void Chk(Panel p, string text, bool on, ref int y, Action<bool> set)
    {
        CheckBox c = new CheckBox(); c.Text = text; c.Checked = on; c.AutoSize = true; c.Location = new Point(16, y); c.ForeColor = Theme.Text;
        c.CheckedChanged += delegate { set(c.Checked); Changed(); };
        p.Controls.Add(c); y += 28;
    }
    void Chk2(Panel p, string text, bool on, int x, ref int y, Action<bool> set)
    {
        CheckBox c = new CheckBox(); c.Text = text; c.Checked = on; c.AutoSize = true; c.Location = new Point(x, y); c.ForeColor = Theme.Text;
        c.CheckedChanged += delegate { set(c.Checked); Changed(); };
        p.Controls.Add(c); y += 26;
    }
    void Combo(Panel p, string label, string[] items, int sel, ref int y, Action<int> set)
    {
        Label l = new Label(); l.Text = label; l.AutoSize = true; l.Location = new Point(16, y + 4); l.ForeColor = Theme.Text; p.Controls.Add(l);
        ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.FlatStyle = FlatStyle.Flat; c.BackColor = Theme.Panel; c.ForeColor = Theme.Text;
        c.Items.AddRange(items); c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, sel)); c.Location = new Point(200, y); c.Width = 250;
        c.SelectedIndexChanged += delegate { set(c.SelectedIndex); Changed(); };
        p.Controls.Add(c); y += 32;
    }
    void Head(Panel p, string text, ref int y)
    {
        Label l = new Label(); l.Text = text.ToUpperInvariant(); l.Font = new Font("Segoe UI Semibold", 8f); l.AutoSize = true; l.Location = new Point(16, y); l.ForeColor = Theme.Accent2; p.Controls.Add(l); y += 22;
    }
    void Note(Panel p, string text, ref int y)
    {
        Label l = new Label(); l.Text = text; l.AutoSize = true; l.Location = new Point(16, y + 6); l.ForeColor = Theme.Muted; p.Controls.Add(l); y += 48;
    }
    static Button Btn(Panel p, string text, int x, int y, int w)
    {
        Button b = new Button(); b.Text = text; b.Location = new Point(x, y); b.Size = new Size(w, 28); b.FlatStyle = FlatStyle.Flat; b.BackColor = Theme.PanelHi; b.ForeColor = Theme.Text; b.FlatAppearance.BorderColor = Theme.Accent;
        p.Controls.Add(b); return b;
    }
}

// ---------------------------------------------------------------- tray app
// ---------------------------------------------------------------- thread optimizer
// While a game runs: the game gets High priority (through Windows' own IFEO PerfOptions, applied by
// Windows when the game starts - PUPPYTOOL never opens the game process, so anti-cheat isn't
// involved). v2 (3.31.0): background programs in your session that use CPU (plus known background
// apps) get the E-cores as a soft CPU set (a preference, not a hard affinity). Only while one is
// really busy is it also lowered (Below Normal CPU, low I/O, EcoQoS when it has no visible window);
// after ~16 s quiet it gets its priority back. Voice / music apps are only placed, never lowered.
// If the E-cores stay saturated, the set is widened to every core but core 0 (starvation guard).
// The moment you alt-tab to one of them it gets its normal settings back (focus hook, no delay);
// when it loses focus again it goes back to the E-cores. Everything is restored when the game closes.
// v3 (3.32.0): smart CPU reserving (a spill only lends idle P-cores - never core 0 or the game's two
// busiest), Windows' batch workers on the E-cores (E-core optimizer), DWM kept on the P-cores, and
// leftover Windows diagnostic ETW sessions stopped for the game.
// Never touched: Windows/system processes, audio, the shell, anti-cheat, overlays, recorders.
// Timer resolution, game time only. Same method as valleyofdoom's micro-adjust-benchmark
// (github.com/valleyofdoom/TimerResolution), written natively: request each resolution from
// 0.500 to 0.800 ms in 0.002 ms steps, measure how late Sleep(1) wakes up, keep the most precise.
// Needs GlobalTimerResolutionRequests=1 (Vain sets it) so the request counts for the game too.
static class TimerRes
{
    [DllImport("ntdll.dll")] static extern int NtSetTimerResolution(uint desired, bool set, out uint current);
    [DllImport("ntdll.dll")] static extern int NtQueryTimerResolution(out uint min, out uint max, out uint cur);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref PPT info, int size);
    [DllImport("kernel32.dll")] static extern void Sleep(uint ms);
    [StructLayout(LayoutKind.Sequential)] struct PPT { public uint Version, ControlMask, StateMask; }
    static uint held = 0;
    public static volatile int Progress = -1;                  // -1 = no test running
    public static readonly string Csv = Path.Combine(Config.Root, "timer-benchmark.csv");
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    public static string Ms(int units) { return (units / 10000.0).ToString("0.000", Inv); }

    // Windows 11 ignores timer requests from programs without a visible window (PUPPYTOOL lives in
    // the tray) unless they opt out - same as SetTimerResolution does
    static void NoIgnore() { PPT p = new PPT(); p.Version = 1; p.ControlMask = 4; p.StateMask = 0; SetProcessInformation(GetCurrentProcess(), 4, ref p, 12); }
    public static bool Apply(int units)
    {
        if (units <= 0) return false;
        NoIgnore(); uint cur;
        if (NtSetTimerResolution((uint)units, true, out cur) != 0) { Log.W("timer: request failed"); return false; }
        held = (uint)units; Log.W("timer: " + Ms(units) + " ms requested, now " + Ms((int)cur) + " ms"); return true;
    }
    public static void Release() { if (held == 0) return; uint cur; NtSetTimerResolution(held, false, out cur); held = 0; Log.W("timer: released (Windows default)"); }

    static void Measure(int samples, out double avg, out double sd)
    {
        double f = Stopwatch.Frequency; List<double> d = new List<double>();
        for (int i = 0; i <= samples; i++)
        {
            long a = Stopwatch.GetTimestamp(); Sleep(1); long b = Stopwatch.GetTimestamp();
            if (i > 0) d.Add((b - a) * 1000.0 / f - 1.0);           // first sample discarded
        }
        double s = 0; foreach (double x in d) s += x; avg = s / d.Count;
        double v = 0; foreach (double x in d) v += (x - avg) * (x - avg); sd = Math.Sqrt(v / (d.Count - 1));
    }
    // returns the best resolution in 100-ns units, 0 when nothing beats the 1 ms games already use,
    // -1 when abort() said stop (a game started)
    public static int Benchmark(Func<bool> abort)
    {
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        NoIgnore();
        uint mn, mx, cur; NtQueryTimerResolution(out mn, out mx, out cur);
        int lo = Math.Max(5000, (int)mx);
        List<int> steps = new List<int>(); steps.Add(10000); for (int u = lo; u <= 8000; u += 20) steps.Add(u);
        StringBuilder sb = new StringBuilder("RequestedMs,AvgDeltaMs,StdevMs,Score\r\n");
        double oneScore = double.MaxValue, bestScore = double.MaxValue; int best = 0;
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (abort()) { Log.W("timer: test stopped - a game started"); return -1; }
                Progress = i * 100 / steps.Count;
                uint got; NtSetTimerResolution((uint)steps[i], true, out got);
                Thread.Sleep(1000);                                  // settle, as the original script does
                double avg, sd; Measure(40, out avg, out sd);
                double score = avg + sd;                              // late AND jittery both count
                sb.AppendLine(string.Format(Inv, "{0:0.000},{1:0.0000},{2:0.0000},{3:0.0000}", steps[i] / 10000.0, avg, sd, score));
                if (steps[i] == 10000) oneScore = score; else if (score < bestScore) { bestScore = score; best = steps[i]; }
                NtSetTimerResolution((uint)steps[i], false, out got);
            }
        }
        finally { Progress = -1; try { File.WriteAllText(Csv, sb.ToString()); } catch { } }
        bool gain = best > 0 && bestScore < oneScore - 0.02;         // needs a real improvement over 1 ms
        Log.W(string.Format(Inv, "timer: test done - 1.000 ms score {0:0.000}, best {1:0.000} ms score {2:0.000} -> {3}", oneScore, best / 10000.0, bestScore, gain ? "use it" : "no gain, stays off"));
        return gain ? best : 0;
    }
}

// Core 0 isolation (part of Thread boost). PUPPYTOOL never touches a game process (anti-cheat), so
// the game can't be moved off core 0 directly. Instead core 0 is reserved for the whole system
// (ReservedCpuSets): Windows schedules nothing there by default - games included - while
// interrupts that are explicitly pinned to it (your GPU, set by Vain Toolbox) still run there.
// Soft rule: a program that pins its own threads to core 0, or a full-CPU stress test, can still use it.
// Takes effect after a reboot. Only the core-0 bit is touched; other reserved cores are kept.
// ---------------------------------------------------------------- match diary
// Every match report is stamped with the settings that were active. After a few matches per
// combination you can see which one gave the best 1% lows and the lowest input latency.
static class Diary
{
    public static readonly string File_ = Path.Combine(Config.Root, "match-diary.csv");
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    public static void Add(string game, DateTime start, double minutes, double fps, double low1, double low01, int stutters, double inLat, double clickLat, string settings)
    {
        try
        {
            if (!File.Exists(File_)) File.WriteAllText(File_, "date,game,minutes,avgFps,low1,low01,stutters,inputLatencyMs,clickLatencyMs,settings\r\n");
            File.AppendAllText(File_, string.Format(Inv, "{0:yyyy-MM-dd HH:mm},{1},{2:0},{3:0},{4:0},{5:0},{6},{7},{8},\"{9}\"\r\n", start, game, minutes, fps, low1, low01, stutters,
                double.IsNaN(inLat) ? "" : inLat.ToString("0.0", Inv), double.IsNaN(clickLat) ? "" : clickLat.ToString("0.0", Inv), settings.Replace("\"", "'")));
        }
        catch { }
    }
    class Grp { public string Key; public int N; public double Fps, Low, Lat; public int LatN; }
    // comparison of settings combinations for one game (or all games when game == null)
    public static string Summary(string game)
    {
        if (!File.Exists(File_)) return "";
        Dictionary<string, Grp> g = new Dictionary<string, Grp>();
        string[] lines = File.ReadAllLines(File_);
        for (int i = 1; i < lines.Length; i++)
        {
            string l = lines[i]; int q = l.IndexOf(",\""); if (q < 0) continue;
            string[] f = l.Substring(0, q).Split(','); string set = l.Substring(q + 2).TrimEnd('"');
            if (f.Length < 9 || (game != null && !string.Equals(f[1], game, StringComparison.OrdinalIgnoreCase))) continue;
            string key = (game == null ? f[1] + "  |  " : "") + set;
            Grp x; if (!g.TryGetValue(key, out x)) { x = new Grp(); x.Key = key; g[key] = x; }
            double fps, low, lat;
            if (double.TryParse(f[3], System.Globalization.NumberStyles.Float, Inv, out fps)) x.Fps += fps;
            if (double.TryParse(f[4], System.Globalization.NumberStyles.Float, Inv, out low)) x.Low += low;
            if (double.TryParse(f[7], System.Globalization.NumberStyles.Float, Inv, out lat)) { x.Lat += lat; x.LatN++; }
            x.N++;
        }
        List<Grp> l2 = new List<Grp>(g.Values);
        if (l2.Count < 2) return "";
        l2.Sort(delegate(Grp a, Grp b)
        {
            double la = a.LatN > 0 ? a.Lat / a.LatN : 999, lb = b.LatN > 0 ? b.Lat / b.LatN : 999;
            if (Math.Abs(la - lb) > 0.5) return la.CompareTo(lb);
            return (b.Low / b.N).CompareTo(a.Low / a.N);
        });
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("Settings diary" + (game == null ? "" : " for " + game) + " (best first - lowest input latency, then best 1% low; 3+ matches each are worth trusting):");
        bool first = true;
        foreach (Grp x in l2)
        {
            sb.AppendLine(string.Format(Inv, "{0} {1,2} matches   {2,4:0} FPS   1% low {3,4:0}   input latency {4}   {5}", first ? "*" : " ", x.N, x.Fps / x.N, x.Low / x.N,
                x.LatN > 0 ? (x.Lat / x.LatN).ToString("0.0", Inv) + " ms" : "  n/a  ", x.Key));
            first = false;
        }
        return sb.ToString();
    }
}

// ---------------------------------------------------------------- GitHub updates
// PUPPYTOOL (and Trinity) update themselves from their private GitHub repos (relicsoftorture/...).
// The repos are private, so a read-only GitHub token is needed - saved encrypted for this Windows
// user (DPAPI) in C:\ProgramData\PUPPYOS\github-token.bin, never in plain text.
// A push to the repo's main branch IS the update: PUPPYTOOL reads <repo>/<version file>, and when it
// is newer than the installed one it downloads the repo (zipball of main) and runs the install script
// inside it, elevated. Never while a game runs. PUPPYTOOL keeps the previous version for rollback.
class GhApp
{
    public string Repo, Name, RepoVersion, Installer, VersionFile;
    public GhApp(string repo, string name, string repoVersion, string installer, string versionFile) { Repo = repo; Name = name; RepoVersion = repoVersion; Installer = installer; VersionFile = versionFile; }
}
static class GitHub
{
    public const string Owner = "relicsoftorture";
    static readonly string TokenFile = Path.Combine(Config.Root, "github-token.bin");
    public static readonly GhApp[] Apps = {
        new GhApp("puppytool", "PUPPYTOOL", "PUPPYTOOL/version.txt", @"PUPPYTOOL\Install-PUPPYTOOL.ps1", Path.Combine(Config.Root, @"PUPPYTOOL\version.txt")) };
    // PUPPYTRINITY (relicsoftorture/trinity) ships a prebuilt zip instead - see class Trinity
    public static string Status = "";
    public static bool HasToken { get { return File.Exists(TokenFile); } }
    public static void SaveToken(string t)
    {
        byte[] enc = System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(t.Trim()), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(TokenFile, enc);
    }
    static string Token()
    {
        try { return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }
    static HttpWebResponse Get(string url, string accept, bool auth, bool redirect)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "PUPPYTOOL"; r.Accept = accept; r.Timeout = 30000; r.AllowAutoRedirect = redirect;
        if (auth) { string t = Token(); if (t == null) throw new Exception("no GitHub token saved"); r.Headers["Authorization"] = "Bearer " + t; r.Headers["X-GitHub-Api-Version"] = "2022-11-28"; }
        try { return (HttpWebResponse)r.GetResponse(); }
        catch (WebException ex) { if (ex.Response != null && !redirect && (int)((HttpWebResponse)ex.Response).StatusCode / 100 == 3) return (HttpWebResponse)ex.Response; throw; }
    }
    // checks the token against one repo - "" = fine, otherwise the problem
    public static string Test()
    {
        try { using (HttpWebResponse r = Get("https://api.github.com/repos/" + Owner + "/puppytool", "application/vnd.github+json", true, true)) return ""; }
        catch (WebException ex)
        {
            HttpWebResponse h = ex.Response as HttpWebResponse;
            if (h != null && (int)h.StatusCode == 401) return "GitHub says the token is wrong or expired.";
            if (h != null && (int)h.StatusCode == 404) return "The token can't see relicsoftorture/puppytool - give it access to the repos.";
            return ex.Message;
        }
        catch (Exception ex) { return ex.Message; }
    }
    public static Version Ver(string s) { Version v; s = (s ?? "").Trim().TrimStart('v', 'V'); return Version.TryParse(s, out v) ? v : new Version(0, 0); }
    public static Version Installed(GhApp a) { try { return Ver(File.ReadAllText(a.VersionFile)); } catch { return new Version(0, 0); } }
    static string Text(string url, string accept)
    {
        using (HttpWebResponse r = Get(url, accept, true, true)) using (StreamReader sr = new StreamReader(r.GetResponseStream())) return sr.ReadToEnd();
    }
    // newest version on main + the last commit message as notes; false when the repo has no version file yet
    public static bool Latest(GhApp a, out Version ver, out string notes)
    {
        ver = new Version(0, 0); notes = "";
        string api = "https://api.github.com/repos/" + Owner + "/" + a.Repo;
        try { ver = Ver(Text(api + "/contents/" + a.RepoVersion + "?ref=main", "application/vnd.github.raw")); }
        catch (WebException ex)
        {
            HttpWebResponse h = ex.Response as HttpWebResponse;
            if (h != null && (int)h.StatusCode == 404) return false;   // repo empty / no version file yet
            throw;
        }
        try
        {
            Dictionary<string, object> c = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(Text(api + "/commits/main", "application/vnd.github+json"));
            notes = Convert.ToString(((Dictionary<string, object>)c["commit"])["message"]);
            int cut = notes.IndexOf("Co-Authored-By", StringComparison.OrdinalIgnoreCase); if (cut > 0) notes = notes.Substring(0, cut).Trim();
        }
        catch { }
        return ver > new Version(0, 0);
    }
    // downloads main as a zip and unpacks it; returns the repo root folder inside
    public static string Fetch(GhApp a, Version ver)
    {
        string zip = Path.Combine(Path.GetTempPath(), a.Repo + "-" + ver + ".zip");
        string dir = Path.Combine(Path.GetTempPath(), a.Repo + "-update-" + ver);
        string url = "https://api.github.com/repos/" + Owner + "/" + a.Repo + "/zipball/main";
        // GitHub answers with a redirect to a one-time download link - that one must not get the token
        using (HttpWebResponse r = Get(url, "application/vnd.github+json", true, false))
        {
            if ((int)r.StatusCode / 100 == 3) url = r.Headers["Location"];
            else { Save(r, zip); url = null; }
        }
        if (url != null) using (HttpWebResponse r2 = Get(url, "*/*", false, true)) Save(r2, zip);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, dir);
        File.Delete(zip);
        string[] sub = Directory.GetDirectories(dir);
        return sub.Length == 1 && Directory.GetFiles(dir).Length == 0 ? sub[0] : dir;
    }
    // one file from main (contents API, raw); big files answer with a redirect that must not get the token
    public static string RawText(string repo, string path)
    {
        return Text("https://api.github.com/repos/" + Owner + "/" + repo + "/contents/" + path + "?ref=main", "application/vnd.github.raw");
    }
    public static void RawFile(string repo, string path, string file)
    {
        string url = "https://api.github.com/repos/" + Owner + "/" + repo + "/contents/" + path + "?ref=main";
        using (HttpWebResponse r = Get(url, "application/vnd.github.raw", true, false))
        {
            if ((int)r.StatusCode / 100 != 3) { Save(r, file); return; }
            url = r.Headers["Location"];
        }
        using (HttpWebResponse r2 = Get(url, "*/*", false, true)) Save(r2, file);
    }
    static void Save(HttpWebResponse r, string file)
    {
        using (Stream i = r.GetResponseStream()) using (FileStream o = File.Create(file)) i.CopyTo(o);
    }
}

// ---------------------------------------------------------------- PUPPYTRINITY (art finder)
// relicsoftorture/trinity keeps the Windows build in download/PUPPYTRINITY.zip and the exe's SHA-256 in
// download/SHA256.txt. A different hash than the installed exe = update. Installed per user in
// %LOCALAPPDATA%\Programs\PUPPYTRINITY (its data folder "PUPPYTRINITY" sits next to the exe and is never
// touched), only replaced while it isn't running, and started un-elevated through Explorer.
static class Trinity
{
    public static readonly string DefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\PUPPYTRINITY");
    public static string Exe(Config c) { return Path.Combine(c.TrinityDir.Length > 0 ? c.TrinityDir : DefaultDir, "PUPPYTRINITY.exe"); }
    public static bool Running() { return Process.GetProcessesByName("PUPPYTRINITY").Length > 0; }
    // a copy already running from somewhere else (e.g. D:\PUPPYTRINITY) becomes the one that is updated
    public static void Adopt(Config c)
    {
        if (File.Exists(Exe(c))) return;
        foreach (Process p in Process.GetProcessesByName("PUPPYTRINITY"))
        {
            try { c.TrinityDir = Path.GetDirectoryName(p.MainModule.FileName); c.Save(); Log.W("PUPPYTRINITY: using " + c.TrinityDir); return; }
            catch { }
        }
    }
    static string Hash(string file)
    {
        using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
        using (FileStream f = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
    // "" = up to date or updated (changed tells which), otherwise why it waits
    public static string Update(Config c, bool gameRunning, out bool changed)
    {
        changed = false;
        string[] parts = GitHub.RawText("trinity", "download/SHA256.txt").Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string want = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        if (want.Length != 64) throw new Exception("download/SHA256.txt has no checksum");
        string exe = Exe(c);
        if (File.Exists(exe) && Hash(exe) == want) return "";
        if (gameRunning) return "waits until your game closes";
        if (Running()) return "waits until you close PUPPYTRINITY";
        string tag = want.Substring(0, 12);
        string zip = Path.Combine(Path.GetTempPath(), "PUPPYTRINITY-" + tag + ".zip");
        string tmp = Path.Combine(Path.GetTempPath(), "PUPPYTRINITY-" + tag);
        GitHub.RawFile("trinity", "download/PUPPYTRINITY.zip", zip);
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);
        File.Delete(zip);
        try
        {
            string[] found = Directory.GetFiles(tmp, "PUPPYTRINITY.exe", SearchOption.AllDirectories);
            if (found.Length == 0) throw new Exception("PUPPYTRINITY.exe is not in the zip");
            if (Hash(found[0]) != want) throw new Exception("checksum doesn't match SHA256.txt - not installed (retried at the next check)");
            Directory.CreateDirectory(Path.GetDirectoryName(exe));
            if (File.Exists(exe)) File.Copy(exe, Path.Combine(Path.GetDirectoryName(exe), "PUPPYTRINITY.prev.exe"), true);
            File.Copy(found[0], exe, true);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
        Shortcut(exe);
        changed = true;
        Log.W("PUPPYTRINITY updated (" + tag + ") in " + Path.GetDirectoryName(exe));
        return "";
    }
    // Start menu > PUPPYTRINITY
    static void Shortcut(string exe)
    {
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PUPPYTRINITY.lnk");
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object l = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            Type lt = l.GetType();
            lt.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { exe });
            lt.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { Path.GetDirectoryName(exe) });
            lt.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { "PUPPYTRINITY - art finder" });
            lt.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, l, null);
        }
        catch (Exception ex) { Log.W("PUPPYTRINITY shortcut: " + ex.Message); }
    }
    // PUPPYTOOL runs elevated; Explorer starts it with the normal (un-elevated) rights instead
    public static void Launch(Config c)
    {
        string exe = Exe(c);
        Process.Start("explorer.exe", "\"" + exe + "\"");
    }
}

class GitHubForm : Form
{
    TextBox tok; Label st; readonly TrayApp app;
    public GitHubForm(TrayApp a)
    {
        app = a; Text = "PUPPYTOOL - GitHub updates"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; TopMost = true;
        StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(500, 270); BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9.5f);
        Label l = new Label(); l.Location = new Point(14, 12); l.Size = new Size(472, 96);
        l.Text = "PUPPYTOOL and PUPPYTRINITY install and update themselves from your private GitHub repos (relicsoftorture). Paste a read-only token:\r\n" +
                 "github.com > Settings > Developer settings > Fine-grained tokens > Generate.\r\n" +
                 "Repository access: only puppytool, trinity, puppyos.  Permissions > Contents: Read-only.\r\n" +
                 "It's stored encrypted for your Windows account - never in plain text.";
        Controls.Add(l);
        tok = new TextBox(); tok.Location = new Point(14, 114); tok.Width = 472; tok.UseSystemPasswordChar = true; Controls.Add(tok);
        st = new Label(); st.Location = new Point(14, 146); st.Size = new Size(472, 60); st.ForeColor = Theme.Muted;
        st.Text = (GitHub.HasToken ? "A token is saved. " : "No token saved yet. ") + GitHub.Status; Controls.Add(st);
        VButton save = new VButton(); save.Text = "Save token"; save.Location = new Point(14, 214); save.Size = new Size(150, 42); Controls.Add(save);
        VButton chk = new VButton(); chk.Text = "Check for updates"; chk.Location = new Point(172, 214); chk.Size = new Size(170, 42); Controls.Add(chk);
        VButton cls = new VButton(); cls.Text = "Close"; cls.Location = new Point(350, 214); cls.Size = new Size(136, 42); cls.Click += delegate { Close(); }; Controls.Add(cls);
        save.Click += delegate
        {
            if (tok.Text.Trim().Length < 20) { st.Text = "That doesn't look like a GitHub token."; return; }
            GitHub.SaveToken(tok.Text); tok.Text = "";
            string err = GitHub.Test();
            st.Text = err.Length == 0 ? "Token saved and working - getting the newest versions now (then at start and every 6 hours)." : "Saved, but: " + err;
            if (err.Length == 0) app.CheckUpdates(true);
        };
        chk.Click += delegate { st.Text = "Checking..."; app.CheckUpdates(true); };
    }
}

static class Core0
{
    const string Key = @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemCpuSetInformation(IntPtr info, uint len, out uint ret, IntPtr proc, uint flags);
    static ulong Mask()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key))
            {
                byte[] b = k == null ? null : k.GetValue("ReservedCpuSets") as byte[];
                if (b == null || b.Length == 0) return 0;
                byte[] p = new byte[8]; Array.Copy(b, p, Math.Min(8, b.Length)); return BitConverter.ToUInt64(p, 0);
            }
        }
        catch { return 0; }
    }
    public static bool Set { get { return (Mask() & 1UL) != 0; } }
    // true = changed (reboot needed)
    public static bool Apply(bool on)
    {
        ulong m = Mask(), n = on ? (m | 1UL) : (m & ~1UL);
        if (n == m) return false;
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(Key))
            {
                if (n == 0) k.DeleteValue("ReservedCpuSets", false);
                else k.SetValue("ReservedCpuSets", BitConverter.GetBytes(n), Microsoft.Win32.RegistryValueKind.Binary);
            }
            Log.W("core 0 isolation " + (on ? "set" : "removed") + " (ReservedCpuSets) - active after a reboot");
            return true;
        }
        catch (Exception ex) { Log.W("core 0 isolation: " + ex.Message); return false; }
    }
    // is core 0 reserved right now (this boot)?
    public static bool Active()
    {
        uint len; GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
        if (len == 0) return false;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return false;
            int off = 0;
            while (off < len)
            {
                int size = Marshal.ReadInt32(buf, off); if (size <= 0) break;
                if (Marshal.ReadInt32(buf, off + 4) == 0 && Marshal.ReadByte(buf, off + 14) == 0) return (Marshal.ReadByte(buf, off + 19) & 0x08) != 0;   // RealTime = reserved
                off += size;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return false;
    }
    // core 0 load while a game runs - logged when it ends, so you can see it really stayed free
    static PerformanceCounter pc; static double sum; static float peak; static int n;
    public static void ResetLoad()
    {
        sum = 0; peak = 0; n = 0;
        try { if (pc == null) { pc = new PerformanceCounter("Processor", "% Processor Time", "0", true); } pc.NextValue(); } catch { pc = null; }
    }
    public static void Sample() { if (pc == null) return; try { float v = pc.NextValue(); sum += v; n++; if (v > peak) peak = v; } catch { } }
    public static string LoadText() { return n == 0 ? "" : string.Format(System.Globalization.CultureInfo.InvariantCulture, "core 0 load during the game: average {0:0}%, peak {1:0}% ({2})", sum / n, peak, Active() ? "core 0 reserved" : "core 0 NOT reserved"); }
}

static class Booster
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemCpuSetInformation(IntPtr info, uint len, out uint ret, IntPtr proc, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessDefaultCpuSets(IntPtr h, uint[] ids, uint count);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetPriorityClass(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr h, uint c);
    [DllImport("ntdll.dll")] static extern int NtSetInformationProcess(IntPtr h, int cls, ref int info, int len);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, out int info, int len, out int ret);
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref PPTS info, int size);
    [StructLayout(LayoutKind.Sequential)] struct PPTS { public uint Version, ControlMask, StateMask; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct PE32
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PE32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PE32 e);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);

    class PInfo { public int Parent; public string Name; }
    // pid -> parent pid + exe name (lowercase, no .exe), one cheap kernel snapshot
    static Dictionary<int, PInfo> Snapshot()
    {
        Dictionary<int, PInfo> d = new Dictionary<int, PInfo>();
        IntPtr sn = CreateToolhelp32Snapshot(2, 0);
        if (sn == IntPtr.Zero || sn == new IntPtr(-1)) return d;
        try
        {
            PE32 e = new PE32(); e.dwSize = (uint)Marshal.SizeOf(typeof(PE32));
            if (Process32FirstW(sn, ref e))
                do
                {
                    string n = (e.szExeFile ?? "").ToLowerInvariant(); if (n.EndsWith(".exe")) n = n.Substring(0, n.Length - 4);
                    PInfo pi = new PInfo(); pi.Parent = (int)e.th32ParentProcessID; pi.Name = n; d[(int)e.th32ProcessID] = pi;
                } while (Process32NextW(sn, ref e));
        }
        finally { CloseHandle(sn); }
        return d;
    }
    // Is pid part of the app you're looking at? Same exe (Discord/Chrome/Spotify run many copies of
    // themselves) or a child / grandchild of it (steamwebhelper under steam, EpicWebHelper under the
    // Epic launcher, RiotClientUxRender, WebView2 windows) - those processes draw the app's window,
    // so they must get their speed back together, or the window you alt-tab to stutters.
    static bool Family(int pid, int fgPid, string fgName, Dictionary<int, PInfo> snap)
    {
        if (pid == fgPid) return true;
        PInfo pi; if (!snap.TryGetValue(pid, out pi)) return false;
        if (fgName.Length > 0 && pi.Name == fgName) return true;
        int cur = pid;
        for (int i = 0; i < 4; i++)
        {
            if (!snap.TryGetValue(cur, out pi) || pi.Parent == 0 || pi.Parent == cur) return false;
            cur = pi.Parent; if (cur == fgPid) return true;
            PInfo pp; if (snap.TryGetValue(cur, out pp) && fgName.Length > 0 && pp.Name == fgName) return true;
        }
        return false;
    }
    // processes with a window you can actually see (not minimized / hidden / on another virtual desktop)
    static HashSet<int> VisiblePids()
    {
        HashSet<int> v = new HashSet<int>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (IsWindowVisible(h) && !IsIconic(h))
            {
                int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint pid; GetWindowThreadProcessId(h, out pid); v.Add((int)pid);
            }
            return true;
        }, IntPtr.Zero);
        return v;
    }
    static int Fg() { return GameDetect.ForegroundPid(); }

    const uint BELOW_NORMAL = 0x4000, NORMAL = 0x20, ABOVE_NORMAL = 0x8000;
    // Normal and Above Normal are lowered (Chromium apps - Discord, Spotify, browsers - raise some of
    // their own helpers to Above Normal). High / Realtime are left alone: those are set on purpose.
    static bool Lowerable(uint pc) { return pc == NORMAL || pc == ABOVE_NORMAL; }
    // 3.31.0 (rebuilt from the scheduling guide): two tiers.
    //  Placed  - the soft CPU set (E-cores) for every background app: a preference, not a hard affinity,
    //            so the scheduler keeps its freedom and nothing is forced.
    //  Demoted - priority / I/O / EcoQoS only while the app really wants CPU. A waiting thread does not
    //            compete with the game, and lowering an idle app only risks priority inversion (the game
    //            or the audio engine waiting on a lock that app holds) for no gain.
    class Saved { public string Name; public uint Prio; public int Io; public bool Restrained; public bool Demoted; public bool Eco; public bool Denied; public int IdleTicks; public bool Wide; public int Ver; public bool Sys; }
    static readonly Dictionary<int, Saved> saved = new Dictionary<int, Saved>();
    static readonly Dictionary<int, TimeSpan> lastCpu = new Dictionary<int, TimeSpan>();
    static readonly object gate = new object();
    static uint[] eCores = null, wideCores = null; static int[] eLps = null; static bool topoDone = false;
    static PerformanceCounter[] eLoad; static int hotTicks, coolTicks; static bool spill;
    // 3.32.0: P-cores (without core 0) for the smart spill and the DWM rule
    static uint[] pIds = null; static int[] pLps = null; static PerformanceCounter[] pLoad;
    static uint[] spillSet = null; static int setVer = 0, spillCount = 0, sysCount = 0; static List<string> etwStopped = new List<string>();
    static readonly List<int> dwmPids = new List<int>();
    static int gamePid = 0; static string gameName = "", gameKey = ""; static DateTime lastTick = DateTime.MinValue;
    static int mySession = -1;
    public static bool Active { get { return gameName.Length > 0; } }
    public static int RestrainedCount { get { lock (gate) { int n = 0; foreach (Saved v in saved.Values) if (v.Restrained) n++; return n; } } }
    public static int DemotedCount { get { lock (gate) { int n = 0; foreach (Saved v in saved.Values) if (v.Restrained && v.Demoted) n++; return n; } } }
    public static bool Spilling { get { return spill; } }
    // voice / music apps: placed on the E-cores, never lowered (a lowered voice app under load crackles,
    // and the audio engine waits on it - classic priority inversion)
    static readonly string[] PlaceOnly = new string[] { "discord", "spotify", "teams", "ms-teams", "slack", "zoom", "voicemeeter", "voicemeeterpro", "voicemeeter8", "voicemeeter8x64", "telegram", "whatsapp" };

    static readonly string[] Never = new string[] { "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm",
        "fontdrvhost", "audiodg", "explorer", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp", "textinputhost", "ctfmon", "sihost", "taskhostw",
        "runtimebroker", "applicationframehost", "conhost", "dllhost", "wudfhost", "memory compression", "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
        "vgc", "vgtray", "vgk", "easyanticheat", "easyanticheat_eos", "beservice", "faceit", "faceitclient", "puppytool", "powershell", "pwsh", "rawaccel", "writer",
        "msiafterburner", "rtss", "rtsshooksloader64", "encoderserver", "nvcontainer", "nvdisplay.container", "nvidia overlay", "nvidia share", "obs64", "obs32",
        "taskmgr", "lockapp", "logonui", "userinit", "presentmon", "nvidia-smi", "wscript", "cmd" };
    // E-core optimizer: Windows' own batch workers (session 0). They never serve the game, so while it
    // runs they get the E-cores, EcoQoS and low I/O, whether busy or not - Windows Update, indexing,
    // compatibility scans, defrag. Protected processes (Defender) refuse it and are skipped.
    static readonly string[] SysWorkers = new string[] { "searchindexer", "searchprotocolhost", "searchfilterhost", "tiworker", "trustedinstaller", "mousocoreworker",
        "usocoreworker", "wuauclt", "compattelrunner", "sihclient", "waasmedicagent", "musnotification", "musnotificationux", "mobsync", "defrag", "dfrgui", "cleanmgr",
        "dismhost", "devicecensus", "aggregatorhost", "sppsvc", "wsqmcons", "spoolsv", "msiexec", "tracerpt", "provtool", "omadmclient" };
    static readonly string[] Known = new string[] { "discord", "spotify", "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "chrome", "msedge", "firefox",
        "brave", "opera", "vivaldi", "onedrive", "msedgewebview2", "everything", "riotclientservices", "riotclientux", "riotclientuxrender", "eadesktop", "battle.net",
        "upc", "galaxyclient", "flow.launcher", "sharex", "widgets", "phoneexperiencehost", "crossdeviceservice", "teams", "ms-teams", "slack", "telegram", "whatsapp" };

    static void Topology()
    {
        if (topoDone) return; topoDone = true;
        uint len; GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
        if (len == 0) return;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return;
            List<uint> ids = new List<uint>(); List<byte> cls = new List<byte>(); List<int> lps = new List<int>();
            int off = 0;
            while (off < len)
            {
                int size = Marshal.ReadInt32(buf, off); if (size <= 0) break;
                if (Marshal.ReadInt32(buf, off + 4) == 0) { ids.Add((uint)Marshal.ReadInt32(buf, off + 8)); lps.Add(Marshal.ReadByte(buf, off + 14) + 64 * Marshal.ReadInt16(buf, off + 12)); cls.Add(Marshal.ReadByte(buf, off + 18)); }
                off += size;
            }
            List<uint> wide = new List<uint>(); for (int i = 0; i < ids.Count; i++) if (lps[i] != 0) wide.Add(ids[i]);
            wideCores = wide.ToArray();
            byte min = 255, max = 0; foreach (byte c in cls) { if (c < min) min = c; if (c > max) max = c; }
            if (ids.Count == 0 || min == max) { Log.W("thread boost: CPU is not hybrid - background apps keep all cores (priority/efficiency mode only)"); return; }
            List<uint> e = new List<uint>(); List<int> el = new List<int>(); for (int i = 0; i < ids.Count; i++) if (cls[i] == min) { e.Add(ids[i]); el.Add(lps[i]); }
            eCores = e.ToArray(); eLps = el.ToArray();
            List<uint> pi = new List<uint>(); List<int> pl = new List<int>(); for (int i = 0; i < ids.Count; i++) if (cls[i] != min && lps[i] != 0) { pi.Add(ids[i]); pl.Add(lps[i]); }
            pIds = pi.ToArray(); pLps = pl.ToArray();
            Log.W("thread boost: " + eCores.Length + " E-cores used for background apps, " + (ids.Count - eCores.Length) + " P-cores kept for the game");
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // on: writes High (3) only if the game has no CPU priority set yet - returns true when it wrote it.
    // off: removes it only if it is still PUPPYTOOL's High (3).
    public static bool SetGameHigh(string exeName, bool on)
    {
        try
        {
            string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\" + exeName + @".exe\PerfOptions";
            using (Microsoft.Win32.RegistryKey r = on ? Microsoft.Win32.Registry.LocalMachine.CreateSubKey(k) : Microsoft.Win32.Registry.LocalMachine.OpenSubKey(k, true))
            {
                if (r == null) return false;
                object cur = r.GetValue("CpuPriorityClass");
                if (on)
                {
                    if (cur != null) return false;
                    r.SetValue("CpuPriorityClass", 3, Microsoft.Win32.RegistryValueKind.DWord);
                    Log.W("thread boost: " + exeName + " set to High priority (applies from its next start)");
                    return true;
                }
                if (cur is int && (int)cur == 3) r.DeleteValue("CpuPriorityClass", false);
            }
        }
        catch (Exception ex) { Log.W("thread boost: IFEO " + exeName + ": " + ex.Message); }
        return false;
    }

    public static void Start(string game, int pid)
    {
        lock (gate)
        {
            gameName = game; gamePid = pid; lastCpu.Clear(); lastTick = DateTime.MinValue; Core0.ResetLoad(); spill = false; hotTicks = 0; coolTicks = 0;
            // "FortniteClient-Win64-Shipping" -> "fortniteclient": the game's helper processes are left alone too
            string g = game.ToLowerInvariant(); int cut = g.IndexOfAny(new char[] { '-', '_', ' ', '.' }); gameKey = cut >= 4 ? g.Substring(0, cut) : g;
        }
        Topology();
        if (mySession < 0) using (Process me = Process.GetCurrentProcess()) mySession = me.SessionId;
        spillCount = 0; sysCount = 0; spillSet = null; setVer++;
        DwmRule(true);
        ThreadPool.QueueUserWorkItem(delegate { TrimEtw(); });
        Log.W("thread boost ON for " + game);
    }
    public static void Stop()
    {
        int n;
        lock (gate)
        {
            n = 0;
            foreach (KeyValuePair<int, Saved> kv in saved) if (kv.Value.Restrained) { Restore(kv.Key, kv.Value); n++; }
            saved.Clear(); lastCpu.Clear(); gameName = ""; gamePid = 0;
        }
        DwmRule(false);
        Log.W("thread boost OFF - " + n + " processes restored (" + sysCount + " Windows workers on the E-cores), P-cores lent out " + spillCount + "x" + (etwStopped.Count > 0 ? ", " + etwStopped.Count + " ETW sessions were stopped" : ""));
        spill = false; spillSet = null; eLoad = null; pLoad = null;
        string c0 = Core0.LoadText(); if (c0.Length > 0) Log.W("thread boost: " + c0);
    }

    // tier 1: the soft CPU set only
    static bool Place(int pid, Saved sv)
    {
        IntPtr h = OpenProcess(0x2000 | 0x0400, false, pid);   // set-limited, query
        if (h == IntPtr.Zero) return false;
        try
        {
            uint[] set = spill && spillSet != null ? spillSet : eCores;
            if (set != null) SetProcessDefaultCpuSets(h, set, (uint)set.Length);
            sv.Wide = spill; sv.Ver = setVer; sv.Restrained = true; return true;
        }
        finally { CloseHandle(h); }
    }
    // tier 2: only while the app is busy - BelowNormal, low I/O, and EcoQoS (Windows' own "efficiency
    // work" hint that Thread Director follows) when it has no window you can see
    static void Demote(int pid, Saved sv, bool eco)
    {
        IntPtr h = OpenProcess(0x0200 | 0x1000 | 0x0400, false, pid);   // set-info, query-limited, query
        if (h == IntPtr.Zero) return;
        try
        {
            uint pc = GetPriorityClass(h); sv.Prio = pc;
            int io, r; sv.Io = NtQueryInformationProcess(h, 33, out io, 4, out r) == 0 ? io : 2;
            if (Lowerable(pc)) SetPriorityClass(h, BELOW_NORMAL);
            int low = 1; NtSetInformationProcess(h, 33, ref low, 4);
            if (eco) { PPTS st = new PPTS(); st.Version = 1; st.ControlMask = 1; st.StateMask = 1; SetProcessInformation(h, 4, ref st, 12); }
            sv.Eco = eco; sv.Demoted = true; sv.IdleTicks = 0;
        }
        finally { CloseHandle(h); }
    }
    // undo tier 2 (the app went quiet, or it is restored completely)
    static void Promote(int pid, Saved sv)
    {
        if (!sv.Demoted) return;
        IntPtr h = OpenProcess(0x0200 | 0x1000, false, pid);
        sv.Demoted = false;
        if (h == IntPtr.Zero) return;
        try
        {
            if (sv.Eco) { PPTS st = new PPTS(); st.Version = 1; st.ControlMask = 0; st.StateMask = 0; SetProcessInformation(h, 4, ref st, 12); }   // Windows decides again
            int io = sv.Io; NtSetInformationProcess(h, 33, ref io, 4);
            if (sv.Prio != 0 && GetPriorityClass(h) == BELOW_NORMAL) SetPriorityClass(h, sv.Prio);
        }
        finally { CloseHandle(h); sv.Eco = false; }
    }
    // Chromium changes its helpers' priority by itself (tab hidden / shown, audio starts) - if a
    // demoted process was raised again, lower it again and remember the new value for the restore.
    static void Enforce(int pid, Saved sv)
    {
        if (!sv.Demoted) return;
        IntPtr h = OpenProcess(0x0200 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return;
        try { uint pc = GetPriorityClass(h); if (Lowerable(pc)) { sv.Prio = pc; SetPriorityClass(h, BELOW_NORMAL); } }
        finally { CloseHandle(h); }
    }
    static void Restore(int pid, Saved sv)
    {
        Promote(pid, sv);
        IntPtr h = OpenProcess(0x2000, false, pid);
        if (h == IntPtr.Zero) { sv.Restrained = false; return; }
        try { if (eCores != null) SetProcessDefaultCpuSets(h, null, 0); }
        finally { CloseHandle(h); sv.Restrained = false; }
    }
    // Starvation guard: background apps must still get CPU. If the E-cores stay saturated, the soft
    // set is widened to every core but core 0 - the apps keep their lower priority, so the game still
    // wins any contended P-core - and narrowed again once the E-cores have room.
    // Starvation guard + smart CPU reserving (3.32.0). Background apps must still get CPU: if the
    // E-cores stay saturated, the soft set is widened - but only to the P-cores the game isn't using.
    // Core 0 (GPU interrupts) and the two busiest P-cores (the game's main / render threads) stay
    // reserved, and so does any P-core above 60 %. The set only changes when it has to (every
    // change migrates threads, which costs cache), and goes back to the E-cores once they have room.
    static PerformanceCounter[] Counters(int[] lps)
    {
        PerformanceCounter[] c = new PerformanceCounter[lps.Length];
        for (int i = 0; i < lps.Length; i++) { c[i] = new PerformanceCounter("Processor Information", "% Processor Time", (lps[i] / 64) + "," + (lps[i] % 64), true); c[i].NextValue(); }
        return c;
    }
    static uint[] CoolSet(double[] pl)
    {
        List<uint> set = new List<uint>(eCores);
        if (pIds == null || pl == null) return set.ToArray();
        int[] order = new int[pl.Length]; for (int i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, delegate(int x, int y) { return pl[y].CompareTo(pl[x]); });
        for (int k = 2; k < order.Length; k++) if (pl[order[k]] < 60) set.Add(pIds[order[k]]);
        return set.ToArray();
    }
    static int hotPTicks;
    static void CheckSpill()
    {
        if (eLps == null || wideCores == null) return;
        try
        {
            if (eLoad == null) { eLoad = Counters(eLps); if (pLps != null) pLoad = Counters(pLps); return; }
            double sum = 0; foreach (PerformanceCounter c in eLoad) sum += c.NextValue();
            double avg = sum / eLoad.Length;
            double[] pl = null;
            if (pLoad != null) { pl = new double[pLoad.Length]; for (int i = 0; i < pl.Length; i++) pl[i] = pLoad[i].NextValue(); }
            if (avg > 90) { hotTicks++; coolTicks = 0; } else if (avg < 65) { coolTicks++; hotTicks = 0; } else { hotTicks = 0; coolTicks = 0; }
            bool want = spill ? coolTicks < 3 : hotTicks >= 2;
            uint[] next = null;
            if (want && !spill) next = CoolSet(pl);
            else if (want && spill && pl != null && spillSet != null)
            {
                // a P-core we lent out got busy (the game moved there): take it back
                bool hot = false;
                foreach (uint id in spillSet) { int k = Array.IndexOf(pIds, id); if (k >= 0 && pl[k] > 85) hot = true; }
                hotPTicks = hot ? hotPTicks + 1 : 0;
                if (hotPTicks >= 2) { next = CoolSet(pl); hotPTicks = 0; }
            }
            if (want == spill && next == null) return;
            if (next != null && spillSet != null && next.Length == spillSet.Length && new HashSet<uint>(next).SetEquals(spillSet)) return;
            if (want && next != null && next.Length == eCores.Length) { if (!spill) return; }   // no cool P-core: stay on the E-cores
            spill = want; spillSet = want ? next ?? spillSet : null; setVer++;
            if (want) spillCount++;
            int n = 0;
            lock (gate)
                foreach (KeyValuePair<int, Saved> kv in saved)
                    if (kv.Value.Restrained && !kv.Value.Sys && kv.Value.Ver != setVer) { Place(kv.Key, kv.Value); n++; }
            Log.W(spill ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "thread boost: E-cores saturated ({0:0}%) - {1} background apps may also use {2} idle P-core(s), still at lower priority; core 0 and the game's busiest P-cores stay reserved", avg, n, spillSet.Length - eCores.Length)
                        : "thread boost: E-cores have room again - background back on the E-cores");
        }
        catch (Exception ex) { Log.W("thread boost: core load: " + ex.Message); eLps = null; }
    }

    // Fewer ETW sessions in game: Windows diagnostic trace sessions that are still running get stopped
    // (each one costs CPU cycles on every event it records). Only this list - never Event Log,
    // Defender, security, anti-cheat or anything unknown. They come back on the next boot if Windows
    // starts them; PUPPYOS already turns most of them off at boot (WMI Autologger).
    static readonly string[] EtwTrim = new string[] { "Circular Kernel Context Logger", "DiagLog", "Diagtrack-Listener", "WdiContextLog", "LwtNetLog", "WiFiSession",
        "NetCore", "RadioMgr", "SQMLogger", "ScreenOnPowerStudyTraceSession", "SleepStudyTraceSession", "UserNotPresentTraceSession", "Cellcore", "CloudExperienceHostOobe",
        "SpoolerLogger", "MSDTC_TRACE_SESSION", "Microsoft-Windows-Rdp-Graphics-RdpIdd-Trace", "WindowsUpdate_trace_log", "PerfDiag Logger", "TileStore", "ReadyBoot" };
    static void TrimEtw()
    {
        try
        {
            ProcessStartInfo si = new ProcessStartInfo("logman.exe", "query -ets"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true;
            string outp; using (Process p = Process.Start(si)) { outp = p.StandardOutput.ReadToEnd(); p.WaitForExit(15000); }
            List<string> running = new List<string>(), stopped = new List<string>();
            foreach (string line in outp.Split('\n'))
            {
                string l = line.TrimEnd('\r');
                int cut = l.IndexOf("   "); string name = (cut > 0 ? l.Substring(0, cut) : l).Trim();
                if (name.Length == 0 || name.StartsWith("---") || name.StartsWith("Data Collector") || name.StartsWith("The command")) continue;
                running.Add(name);
                foreach (string t in EtwTrim)
                    if (string.Equals(t, name, StringComparison.OrdinalIgnoreCase))
                    {
                        ProcessStartInfo st = new ProcessStartInfo("logman.exe", "stop \"" + name + "\" -ets"); st.UseShellExecute = false; st.CreateNoWindow = true; st.RedirectStandardOutput = true;
                        using (Process p = Process.Start(st)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); if (p.ExitCode == 0) stopped.Add(name); }
                    }
            }
            lock (gate) etwStopped = stopped;
            Log.W("thread boost: " + running.Count + " ETW sessions running" + (stopped.Count > 0 ? ", stopped for this game: " + string.Join(", ", stopped.ToArray()) : " - none on the stop list"));
        }
        catch (Exception ex) { Log.W("thread boost: ETW: " + ex.Message); }
    }

    // DWM rule: the compositor keeps all P-cores except core 0 as its soft CPU set while a game runs -
    // never an E-core under load, never next to the GPU's interrupts. Priority untouched (DWM sets its own).
    static void DwmRule(bool on)
    {
        if (pIds == null || pIds.Length == 0) return;
        try
        {
            if (on)
            {
                foreach (Process p in Process.GetProcessesByName("dwm"))
                {
                    try
                    {
                        if (p.SessionId != mySession && mySession >= 0) continue;
                        IntPtr h = OpenProcess(0x2000, false, p.Id);
                        if (h == IntPtr.Zero) { Log.W("thread boost: DWM rule: access denied"); continue; }
                        try { if (SetProcessDefaultCpuSets(h, pIds, (uint)pIds.Length)) { dwmPids.Add(p.Id); Log.W("thread boost: DWM kept on " + pIds.Length + " P-cores (not core 0, not the E-cores)"); } }
                        finally { CloseHandle(h); }
                    }
                    finally { p.Dispose(); }
                }
            }
            else
            {
                foreach (int pid in dwmPids) { IntPtr h = OpenProcess(0x2000, false, pid); if (h != IntPtr.Zero) { SetProcessDefaultCpuSets(h, null, 0); CloseHandle(h); } }
                dwmPids.Clear();
            }
        }
        catch (Exception ex) { Log.W("thread boost: DWM rule: " + ex.Message); }
    }

    // focus hook: the program you alt-tab to gets its normal settings back immediately
    public static void OnForeground(int pid)
    {
        if (!Active) return;
        lock (gate)
        {
            bool any = false; foreach (Saved v in saved.Values) if (v.Restrained) { any = true; break; }
            if (!any) return;
            Dictionary<int, PInfo> snap = Snapshot();
            PInfo fi; string fn = snap.TryGetValue(pid, out fi) ? fi.Name : "";
            int n = 0;
            foreach (KeyValuePair<int, Saved> kv in saved)
                if (kv.Value.Restrained && Family(kv.Key, pid, fn, snap)) { Restore(kv.Key, kv.Value); n++; }
            if (n > 0) Log.W("thread boost: " + fn + " in focus - " + n + " process(es) back to normal");
        }
    }

    // every 2 s while a game runs (called on a worker thread)
    public static void Tick(int foregroundPidUnused)
    {
        if (!Active) return;
        Core0.Sample();
        CheckSpill();
        DateTime now = DateTime.Now; double dt = lastTick == DateTime.MinValue ? 0 : (now - lastTick).TotalMilliseconds; lastTick = now;
        if (mySession < 0) using (Process me = Process.GetCurrentProcess()) mySession = me.SessionId;
        int cores = Environment.ProcessorCount;
        Dictionary<int, PInfo> snap = Snapshot();
        HashSet<int> visible = VisiblePids();
        HashSet<int> alive = new HashSet<int>();
        List<string> moved = new List<string>(), lowered = new List<string>(), raised = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                int pid = p.Id; alive.Add(pid);
                if (pid == gamePid) continue;
                string n = p.ProcessName.ToLowerInvariant();
                if (Array.IndexOf(SysWorkers, n) >= 0)
                {
                    if (pid == Fg()) continue;   // an installer / cleanup window you're using right now
                    lock (gate)
                    {
                        Saved w;
                        if (!saved.TryGetValue(pid, out w)) { w = new Saved(); w.Name = p.ProcessName; w.Sys = true; saved[pid] = w; }
                        if (!w.Denied && !w.Restrained)
                        {
                            if (Place(pid, w)) { Demote(pid, w, true); sysCount++; moved.Add(p.ProcessName); }
                            else w.Denied = true;
                        }
                    }
                    continue;
                }
                if (p.SessionId != mySession) continue;
                if (n == gameName.ToLowerInvariant() || (gameKey.Length >= 4 && n.StartsWith(gameKey)) || Array.IndexOf(Never, n) >= 0 || n.StartsWith("easyanticheat") || n.Contains("crashreport") || n.StartsWith("unrealcef") || n.StartsWith("vgc")) continue;
                if (Family(pid, gamePid, "", snap)) continue;   // the game's own child processes
                TimeSpan cpu = p.TotalProcessorTime, prev;
                bool busy = false;
                // busy = more than 2 % of one core since the last pass: it is really competing for a CPU
                lock (gate) { if (lastCpu.TryGetValue(pid, out prev) && dt > 0) busy = (cpu - prev).TotalMilliseconds / dt > 0.02; lastCpu[pid] = cpu; }
                bool known = Array.IndexOf(Known, n) >= 0;
                if (!known && !busy) { lock (gate) { Saved q; if (saved.TryGetValue(pid, out q) && q.Demoted && ++q.IdleTicks >= 8) { Promote(pid, q); raised.Add(p.ProcessName); } } continue; }
                lock (gate)
                {
                    // the app you're using right now (and its helper processes) is never slowed down -
                    // foreground read again here so an alt-tab during this pass can't be undone by it
                    int fg = Fg(); PInfo fi; string fn = snap.TryGetValue(fg, out fi) ? fi.Name : "";
                    if (fg == gamePid) fn = "";
                    if (Family(pid, fg, fn, snap)) continue;
                    Saved sv;
                    if (!saved.TryGetValue(pid, out sv)) { sv = new Saved(); sv.Name = p.ProcessName; saved[pid] = sv; }
                    if (sv.Denied) continue;
                    if (!sv.Restrained) { if (Place(pid, sv)) moved.Add(p.ProcessName); else { sv.Denied = true; continue; } }
                    bool placeOnly = Array.IndexOf(PlaceOnly, n) >= 0;
                    if (busy && !placeOnly)
                    {
                        if (sv.Demoted) { Enforce(pid, sv); sv.IdleTicks = 0; }
                        else { bool eco = !visible.Contains(pid); Demote(pid, sv, eco); if (sv.Demoted) lowered.Add(p.ProcessName + (eco ? " (eco)" : "")); }
                    }
                    else if (sv.Demoted && ++sv.IdleTicks >= 8) { Promote(pid, sv); raised.Add(p.ProcessName); }   // quiet for ~16 s: full priority back, still on the E-cores
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
        lock (gate)
        {
            List<int> gone = new List<int>(); foreach (int k in saved.Keys) if (!alive.Contains(k)) gone.Add(k);
            foreach (int k in gone) { saved.Remove(k); lastCpu.Remove(k); }
        }
        if (moved.Count > 0) Log.W("thread boost: placed on the E-cores -> " + string.Join(", ", moved.ToArray()));
        if (lowered.Count > 0) Log.W("thread boost: busy, lowered (Below Normal, low I/O) -> " + string.Join(", ", lowered.ToArray()));
        if (raised.Count > 0) Log.W("thread boost: quiet again, priority back -> " + string.Join(", ", raised.ToArray()));
    }
}

class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    Config cfg = Config.Load();
    RpcSettings rpc = RpcSettings.Load();
    readonly DateTime appStart = DateTime.Now;
    Hud hud;
    Icon icoLow, icoDesk;
    ContextMenuStrip menu;
    public void ShowMenu() { if (menu != null) menu.Show(Cursor.Position); }
    DateTime lastGame = DateTime.MinValue;
    bool hasDesk;
    ToolStripMenuItem mAuto, mLow, mDesk, mStatus;
    static readonly string Dir = Path.Combine(Config.Root, "PUPPYTOOL");

    public TrayApp()
    {
        // 3.24.7: undo the High priority Thread boost gave to something that isn't a game (Vain Tools)
        GameDetect.UserIgnore = cfg.NotGames;
        List<string> wrong = new List<string>();
        foreach (string g in cfg.HighGames) if (GameDetect.Ignored(g, "")) { Booster.SetGameHigh(g, false); wrong.Add(g); Log.W("thread boost: High priority removed from " + g + " (not a game)"); }
        if (wrong.Count > 0) { foreach (string g in wrong) cfg.HighGames.Remove(g); cfg.Save(); }
        hasDesk = Power.Exists(Power.DeskGuid);
        icoLow = MakeIcon(Theme.Low); icoDesk = MakeIcon(Theme.Desk);
        hud = new Hud(this);
        ContextMenuStrip m = new ContextMenuStrip();
        m.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
        m.ForeColor = Theme.Text; m.ShowImageMargin = false;
        mStatus = Item(m, "PUPPYTOOL", null); mStatus.Enabled = false;
        m.Items.Add(new ToolStripSeparator());
        mAuto = Item(m, "Auto - Low Latency while a game runs", delegate { SetMode("Auto"); });
        mLow = Item(m, "Always Low Latency", delegate { SetMode("LowLatency"); });
        mDesk = Item(m, "Always Quiet (Desktop plan)", delegate { SetMode("Desktop"); });
        m.Items.Add(new ToolStripSeparator());
        Item(m, "Open PUPPYTOOL", delegate { ShowHud(); });
        Item(m, "Repair PUPPYOS", delegate { Action("repair"); });
        Item(m, "Re-test timer resolution", delegate { RunTimerTest(); });
        Item(m, "GitHub updates...", delegate { new GitHubForm(this).Show(); });
        Item(m, "Roll back PUPPYTOOL", delegate
        {
            string prev = Path.Combine(Config.Root, @"PUPPYTOOL.prev\Install-PUPPYTOOL.ps1");
            if (!File.Exists(prev)) { Balloon("No previous version saved yet."); return; }
            Ps(prev, "-FromUpdate -Rollback", false);
        });
        Item(m, "Clean now", delegate { Action("clean"); });
        m.Items.Add(new ToolStripSeparator());
        Item(m, "Exit PUPPYTOOL", delegate { if (Booster.Active) Booster.Stop(); tray.Visible = false; Application.Exit(); });
        Application.ApplicationExit += delegate { if (Booster.Active) Booster.Stop(); DiscordRpc.Shutdown(); };
        HookForeground();
        if (!hasDesk) { mAuto.Enabled = false; mDesk.Enabled = false; }
        menu = m;   // opened from HUD > More... (right-click now opens the HUD, like before)
        tray.Icon = icoLow; tray.Text = "PUPPYTOOL"; tray.Visible = true;
        SyncCore0();
        FootstepEq(false);   // 3.28.3: never left on after a crash / reboot mid-game (a running game switches it back on)
        ShowUpdateNotes();
        updTimer.Interval = 60000; updTimer.Tick += delegate { UpdateTick(); }; updTimer.Start();
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right) ToggleHud(); };
        timer.Interval = 2000; timer.Tick += delegate { Tick(); }; timer.Start();
        try { TrayHost.Start(this); } catch (Exception ex) { Log.W("tray: start: " + ex.Message); }
        Log.W("PUPPYTOOL (native) started, mode " + cfg.Mode + ", desktop plan " + hasDesk);
        Tick();
    }
    static ToolStripMenuItem Item(ContextMenuStrip m, string text, EventHandler click)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(text); i.ForeColor = Theme.Text; if (click != null) i.Click += click; m.Items.Add(i); return i;
    }
    // tray icon: a paw (PUPPYtool) - mode colour blended into the PUPPYOS violet
    static Icon MakeIcon(Color c)
    {
        // drawn at 256 px and scaled down: smoother edges than drawing at 32 px
        using (Bitmap big = Theme.PawBitmap(256, c, Theme.Accent))
        {
            Bitmap bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(big, new Rectangle(0, 0, 32, 32)); }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
    void ToggleHud() { if (hud.Visible) hud.Hide(); else if ((DateTime.Now - hud.HiddenAt).TotalMilliseconds > 400) ShowHud(); }
    void ShowHud() { Tick(); hud.ShowNearTray(); }

    // ---- Discord Rich Presence
    public void ToggleRpc()
    {
        rpc.On = !rpc.On; rpc.Save();
        Log.W("discord rpc " + (rpc.On ? "on" : "off"));
        if (rpc.On && !RpcSettings.ValidId(rpc.AppId)) { Balloon("Discord RPC needs your Discord Application ID once - Customize opens."); OpenRpcForm(); return; }
        Tick();
    }
    public void OpenRpcForm()
    {
        hud.Hide();
        using (RpcForm f = new RpcForm(rpc))
            if (f.ShowDialog() == DialogResult.OK) { rpc.Save(); Log.W("discord rpc: settings saved"); Balloon(rpc.On ? "Discord RPC updated - it changes within a few seconds." : "Saved. Turn Discord RPC on in the HUD (RPC tab) to show it."); }
        Tick();
    }
    public void ExportPaw()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PUPPYOS-paw.png");
            using (Bitmap b = Theme.PawBitmap(1024, Theme.Low, Theme.Accent)) b.Save(f, System.Drawing.Imaging.ImageFormat.Png);
            hud.Hide();
            Process.Start("explorer.exe", "/select,\"" + f + "\"");
            Balloon("PUPPYOS-paw.png saved on your desktop - upload it in your Discord app (Rich Presence > Art Assets) named paw.");
        }
        catch (Exception ex) { Balloon("Could not save the paw image: " + ex.Message); }
    }
    // PUPPYTOOL runs elevated: Explorer opens links with your normal rights
    public void OpenUrl(string url) { hud.Hide(); try { Process.Start("explorer.exe", "\"" + url + "\""); } catch { } }
    static string GameTitle(string p)
    {
        string l = (p ?? "").ToLowerInvariant();
        if (l.StartsWith("fortnite")) return "Fortnite";
        if (l.StartsWith("valorant")) return "VALORANT";
        if (l == "javaw" || l == "java" || l.Contains("minecraft")) return "Minecraft";
        if (l == "puppyos-aimtuner") return "Aim Tuner";
        return (p ?? "").Replace("-Win64-Shipping", "").Replace("-Win64", "").Replace("_", " ");
    }
    static string versionText = null;
    void UpdateRpc(string plan, bool inGame)
    {
        if (versionText == null) { try { versionText = File.ReadAllText(Path.Combine(Dir, "version.txt")).Trim(); } catch { versionText = ""; } }
        string game = GameTitle(activeGame);
        string song = "", artist = "", spSrc = "";
        bool useSp = rpc.On && Spotify.Used(rpc);
        bool acct = useSp && rpc.SpotifyClientId.Length > 0 && SpotifyApi.LoggedIn;
        SpotifyApi.Poll(acct, rpc.SpotifyClientId);
        MediaSession.Poll(useSp);
        if (useSp)
        {
            if (acct && SpotifyApi.Current(out song, out artist)) spSrc = "account";
            else if (MediaSession.Current(out song, out artist)) spSrc = "Windows media";
            else { try { Spotify.Now(out song, out artist); } catch { } spSrc = "app window"; }
        }
        string now = song.Length > 0 ? song + " - " + artist : "";
        Func<string, string> fill = delegate(string t)
        {
            t = t ?? "";
            string tl = t.ToLowerInvariant();
            bool sp = tl.Contains("<spotify>") || tl.Contains("{spotify}") || tl.Contains("<song>") || tl.Contains("{song}") || tl.Contains("<artist>") || tl.Contains("{artist}");
            if (sp && song.Length == 0) return "";            // nothing playing: the line is left out
            foreach (string[] kv in new string[][] { new string[] { "spotify", now }, new string[] { "song", song }, new string[] { "artist", artist },
                new string[] { "game", game }, new string[] { "plan", plan }, new string[] { "version", versionText },
                new string[] { "lastfps", Config.LastFps.Length > 0 ? Config.LastFps + " FPS" : "" } })
            {
                t = System.Text.RegularExpressions.Regex.Replace(t, "[<{]" + kv[0] + "[>}]", kv[1].Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            return t;
        };
        string d, st; DateTime start;
        string json = rpc.Activity(inGame, fill, appStart, gameStart, out d, out st, out start);
        DiscordRpc.Set(rpc.On, rpc.AppId.Trim(), json);
        string spLine = !useSp ? "" : Environment.NewLine + "Spotify (" + spSrc + "): " + (now.Length > 0 ? now : "nothing playing") +
                        (spSrc == "app window" && rpc.SpotifyClientId.Length > 0 && SpotifyApi.Status.Length > 0 && SpotifyApi.Status != "Logged in" ? "  \u2022  " + SpotifyApi.Status : "");
        hud.RefreshRpc(rpc.On, DiscordRpc.Status + spLine, json != null, d, st, start, rpc.Type);
    }
    void Balloon(string t) { tray.ShowBalloonTip(2500, "PUPPYTOOL", t, ToolTipIcon.Info); }
    public void Notify(string t) { Balloon(t); }
    // the Thread boost lines of puppytool.log, newest last
    void OpenBoostLog()
    {
        try
        {
            string src = Path.Combine(Config.Root, "puppytool.log");
            List<string> keep = new List<string>();
            if (File.Exists(src))
                foreach (string l in File.ReadAllLines(src))
                    if (l.IndexOf("thread boost", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf("core 0", StringComparison.OrdinalIgnoreCase) >= 0) keep.Add(l);
            if (keep.Count > 400) keep.RemoveRange(0, keep.Count - 400);
            if (keep.Count == 0) keep.Add("Nothing yet - Thread boost writes here while a game runs.");
            string dst = Path.Combine(Config.Root, "thread-boost-log.txt");
            File.WriteAllLines(dst, keep.ToArray());
            Process.Start("notepad.exe", "\"" + dst + "\"");
        }
        catch (Exception ex) { Balloon("Could not open the log: " + ex.Message); }
    }
    public int ActivePid { get { return activePid; } }
    public string ActiveGame { get { return activeGame; } }

    public void SetMode(string m) { cfg.Mode = m; cfg.Save(); Log.W("mode -> " + m); Tick(); }

    // ------------------------------------------------ game mode: close apps, match report
    string activeGame = "";
    DateTime gameStart;
    readonly List<string> closedPaths = new List<string>();
    Process pmProc, smiProc;
    string pmCsv = "", smiCsv = "";
    static readonly string PmExe = Path.Combine(Dir, @"PresentMon\PresentMon.exe");

    // ---- thread boost
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    static WinEventProc fgProc;   // kept alive
    bool boostBusy = false;
    void HookForeground()
    {
        fgProc = new WinEventProc(delegate(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (!Booster.Active) return;
            uint pid; GetWindowThreadProcessId(hwnd, out pid);
            if (pid != 0) Booster.OnForeground((int)pid);
        });
        SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, fgProc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND, out of context
    }
    void BoostTick()
    {
        if (!Booster.Active || boostBusy) return;
        boostBusy = true;
        int fg = GameDetect.ForegroundPid();
        ThreadPool.QueueUserWorkItem(delegate { try { Booster.Tick(fg); } catch (Exception ex) { Log.W("boost: " + ex.Message); } finally { boostBusy = false; } });
    }
    void BoostGame(string g, int pid)
    {
        if (Booster.SetGameHigh(g, true) && !cfg.HighGames.Contains(g)) { cfg.HighGames.Add(g); cfg.Save(); }
        Booster.Start(g, pid);
    }
    public void ToggleBoost()
    {
        cfg.ThreadBoost = !cfg.ThreadBoost;
        if (cfg.ThreadBoost)
        {
            SyncCore0();
            if (activeGame.Length > 0) BoostGame(activeGame, activePid);
            Balloon("Thread boost ON: while a game runs, background apps move to the E-cores and the game gets High priority (from its next start).");
        }
        else
        {
            if (Booster.Active) Booster.Stop();
            foreach (string g in cfg.HighGames) Booster.SetGameHigh(g, false);
            cfg.HighGames.Clear();
            SyncCore0();
            Balloon("Thread boost OFF: everything back to Windows defaults.");
        }
        cfg.Save(); Tick();
    }

    // ---- timer resolution (game time only)
    public void ToggleTimer()
    {
        if (TimerRes.Progress >= 0) { Balloon("Timer test is running - " + TimerRes.Progress + "%."); return; }
        if (!cfg.TimerTested) { RunTimerTest(); return; }
        if (cfg.TimerRes == 0) { Balloon("The test found no gain over the 1 ms your games already use, so it stays off. Tray menu > Re-test timer resolution to test again."); return; }
        cfg.TimerOn = !cfg.TimerOn; cfg.Save();
        if (activeGame.Length > 0) { if (cfg.TimerOn) TimerRes.Apply(cfg.TimerRes); else TimerRes.Release(); }
        Balloon(cfg.TimerOn ? "Timer resolution ON: " + TimerRes.Ms(cfg.TimerRes) + " ms while a game runs. Compare a match with it on and off (match report)." : "Timer resolution OFF: Windows default.");
        Tick();
    }
    public void RunTimerTest()
    {
        if (TimerRes.Progress >= 0) return;
        if (activeGame.Length > 0) { Balloon("Close the game first - the timer test needs an idle PC (about 3 minutes)."); return; }
        Balloon("Timer test started (about 3 minutes). Leave the PC idle - it stops by itself if a game starts.");
        TimerRes.Progress = 0;
        SynchronizationContext ui = SynchronizationContext.Current;
        Thread t = new Thread(delegate()
        {
            int best = -1;
            try { best = TimerRes.Benchmark(delegate { return activeGame.Length > 0; }); } catch (Exception ex) { Log.W("timer: test failed: " + ex.Message); }
            SendOrPostCallback done = delegate(object o)
            {
                if (best < 0) { Balloon("Timer test stopped (a game started or it failed - see puppytool.log). Run it again when the PC is idle."); Tick(); return; }
                cfg.TimerTested = true; cfg.TimerRes = best; if (best == 0) cfg.TimerOn = false; cfg.Save();
                Balloon(best > 0 ? "Timer test done: best is " + TimerRes.Ms(best) + " ms. Click Timer res in the HUD to use it while gaming. Results: timer-benchmark.csv"
                                 : "Timer test done: nothing beat the 1 ms your games already use, so it stays off. Results: timer-benchmark.csv");
                Tick();
            };
            if (ui != null) ui.Post(done, null); else done(null);
        });
        t.IsBackground = true; t.Start();
    }

    // ---- GitHub updates
    readonly System.Windows.Forms.Timer updTimer = new System.Windows.Forms.Timer();
    int updMinutes = 0; bool updBusy = false;
    void UpdateTick()
    {
        updMinutes++;
        // 3.29.0: right after a PUPPYOS install there is no token yet - ask once, so the newest
        // PUPPYTOOL / PUPPYTRINITY come straight from GitHub instead of the copy in the playbook
        if (updMinutes == 1 && !GitHub.HasToken && !cfg.GhAsked) { cfg.GhAsked = true; cfg.Save(); new GitHubForm(this).Show(); }
        if (updMinutes == 1 && EqInstalled && cfg.FootstepEq && EqDetached())
            Balloon("Footstep EQ isn't attached to your playback device (new device or driver?) - HUD > Footstep EQ to re-attach.");
        if (updMinutes == 2 || updMinutes % 360 == 0) CheckUpdates(false);       // 2 min after start, then every 6 h
    }
    public void CheckUpdates(bool manual)
    {
        if (updBusy) return;
        if (!GitHub.HasToken) { if (manual) Balloon("No GitHub token saved - tray menu > GitHub updates."); return; }
        updBusy = true;
        SynchronizationContext ui = SynchronizationContext.Current;
        Trinity.Adopt(cfg);
        bool gameNow = activeGame.Length > 0;
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<string> found = new List<string>();
            GitHub.Status = "";   // 3.29.0: one failed check no longer sticks as "Last check failed" forever
            // 3.30.0: PUPPYTRINITY first - the PUPPYTOOL installer below stops this process
            try
            {
                bool ch; string why = Trinity.Update(cfg, gameNow, out ch);
                if (ch) found.Add("PUPPYTRINITY (done)");
                else if (why.Length > 0) { Log.W("PUPPYTRINITY update " + why); if (manual) found.Add("PUPPYTRINITY update " + why); }
            }
            catch (Exception ex) { Log.W("update PUPPYTRINITY: " + ex.Message); GitHub.Status = "Last check failed: PUPPYTRINITY: " + ex.Message; }
            foreach (GhApp a in GitHub.Apps)
            {
                try
                {
                    Version latest; string notes;
                    if (!GitHub.Latest(a, out latest, out notes)) continue;
                    Version mine = GitHub.Installed(a);
                    if (latest <= mine) continue;
                    if (gameNow || activeGame.Length > 0) { found.Add(a.Name + " " + latest + " waits until your game closes"); continue; }
                    Log.W("update: " + a.Name + " " + mine + " -> " + latest);
                    string dir = GitHub.Fetch(a, latest);
                    string inst = Path.Combine(dir, a.Installer);
                    if (!File.Exists(inst)) { Log.W("update: " + a.Installer + " missing in the release zip"); continue; }
                    try { File.WriteAllText(Path.Combine(Config.Root, "update-notes-" + a.Repo + ".txt"), a.Name + " updated to " + latest + "\r\n\r\n" + notes); } catch { }
                    found.Add(a.Name + " " + latest);
                    ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + inst + "\" -FromUpdate");
                    si.UseShellExecute = false; si.CreateNoWindow = true;
                    Process.Start(si);                                     // the PUPPYTOOL installer restarts PUPPYTOOL itself
                }
                catch (Exception ex) { Log.W("update " + a.Name + ": " + ex.Message); GitHub.Status = "Last check failed: " + ex.Message; }
            }
            if (found.Count == 0 && GitHub.Status.StartsWith("Last check failed") == false) GitHub.Status = "Last check " + DateTime.Now.ToString("HH:mm") + ": up to date.";
            SendOrPostCallback done = delegate(object o)
            {
                updBusy = false;
                if (found.Count > 0) Balloon("Updating: " + string.Join(", ", found.ToArray()));
                else if (manual) Balloon(GitHub.Status);
            };
            if (ui != null) ui.Post(done, null); else done(null);
        });
    }
    void ShowUpdateNotes()
    {
        try
        {
            foreach (string f in Directory.GetFiles(Config.Root, "update-notes-*.txt"))
            {
                string t = File.ReadAllText(f); File.Delete(f);
                string first = t.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)[0];
                Balloon(first + " - details: PUPPYOS Manual changelog / GitHub release.");
            }
        }
        catch { }
    }

    // ---- footstep EQ (Equalizer APO)
    static readonly string EqDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"EqualizerAPO\config");
    static bool EqInstalled { get { return File.Exists(Path.Combine(EqDir, "puppyos-footsteps.txt")); } }
    public static bool EqReady { get { return EqInstalled; } }
    public static bool EqNeedsAttach { get { return EqInstalled && EqDetached(); } }
    void FootstepEq(bool game)
    {
        if (!EqInstalled) return;
        try { File.WriteAllText(Path.Combine(EqDir, "puppyos-switch.txt"), game && cfg.FootstepEq ? "Include: puppyos-footsteps.txt\r\n" : "# PUPPYOS: footstep EQ off (desktop)\r\n"); }
        catch (Exception ex) { Log.W("footstep EQ: " + ex.Message); }
    }
    // 3.28.3: written at every boot by the SYSTEM task "PUPPYOS Footstep EQ" (PUPPYTOOL-FootstepEQ.ps1 -Enforce)
    static bool EqDetached()
    {
        try { return File.ReadAllText(Path.Combine(Config.Root, "footstep-eq-status.txt")).StartsWith("NOT ATTACHED"); }
        catch { return false; }
    }
    // ---- settings stamp for the match diary
    static string CurveKey()
    {
        try
        {
            string t = File.ReadAllText(Path.Combine(Config.Root, "rawaccel-settings.json"));
            Func<string, string> num = delegate(string k)
            {
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(t, "\"" + k + "\"\\s*:\\s*([-0-9.]+)");
                return m.Success ? m.Groups[1].Value : "?";
            };
            System.Text.RegularExpressions.Match md = System.Text.RegularExpressions.Regex.Match(t, "\"mode\"\\s*:\\s*\"(\\w+)\"");
            string mode = md.Success ? md.Groups[1].Value : "?";
            if (mode == "noaccel") return "off";
            return "sync " + num("syncSpeed") + "/mot " + num("motivity") + "/gam " + num("gamma") + "/smo " + num("smooth");
        }
        catch { return "?"; }
    }
    string SettingsStamp()
    {
        return "boost " + (cfg.ThreadBoost ? "on" + (Core0Active() ? "+core0" : "") : "off") +
               " | timer " + (cfg.TimerOn && cfg.TimerRes > 0 ? TimerRes.Ms(cfg.TimerRes) : "off") +
               " | curve " + CurveKey() +
               " | eq " + (EqInstalled && cfg.FootstepEq ? "on" : "off");
    }
    static bool c0Checked = false, c0Active = false;
    static bool Core0Active() { if (!c0Checked) { c0Checked = true; c0Active = Core0.Active(); } return c0Active; }

    // core 0 reserved while Thread boost is on (reboot to apply); removed again only if PUPPYTOOL set it
    void SyncCore0()
    {
        if (cfg.ThreadBoost)
        {
            if (!Core0.Set && Core0.Apply(true)) { cfg.Core0Owned = true; cfg.Save(); Balloon("Thread boost now keeps core 0 free for your GPU (only its interrupts run there). Reboot once to activate it."); }
        }
        else if (cfg.Core0Owned && Core0.Set)
        {
            if (Core0.Apply(false)) { cfg.Core0Owned = false; cfg.Save(); Balloon("Core 0 is a normal core again after the next reboot."); }
        }
    }

    public void ToggleClose()
    {
        cfg.CloseApps = !cfg.CloseApps; cfg.Save();
        Balloon(cfg.CloseApps ? "Game mode: " + string.Join(", ", cfg.CloseList.ToArray()) + " will be closed while a game runs." : "Game mode: apps stay open.");
        Tick();
    }
    public void ToggleReport()
    {
        cfg.MatchReport = !cfg.MatchReport; cfg.Save();
        if (cfg.MatchReport && !File.Exists(PmExe))
        {
            Balloon("Downloading Intel PresentMon (one time)...");
            Ps(Path.Combine(Dir, "PUPPYTOOL-PresentMon.ps1"), "", false);
        }
        else Balloon(cfg.MatchReport ? "Match report ON: frame times are recorded while a game runs." : "Match report OFF: nothing is recorded.");
        Tick();
    }

    // launchers a game needs - never closed while that game runs
    static bool Needed(string game, string app, string gamePath)
    {
        string g = game.ToLowerInvariant(), a = app.ToLowerInvariant(), gp = gamePath.ToLowerInvariant();
        // a game from a store library needs that store's launcher (DRM / login)
        if (gp.Contains(@"\steamapps\") && a.StartsWith("steam")) return true;
        if (gp.Contains(@"\epic games\") && (a.StartsWith("epicgames") || a.StartsWith("epicweb") || a.StartsWith("epiconline"))) return true;
        if (gp.Contains(@"\riot games\") && (a.StartsWith("riot") || a.StartsWith("vgc") || a.StartsWith("vgtray"))) return true;
        if ((gp.Contains(@"\ea games\") || gp.Contains(@"\electronic arts\")) && (a.StartsWith("ea") || a.StartsWith("origin"))) return true;
        if (gp.Contains("ubisoft") && (a.StartsWith("upc") || a.StartsWith("ubisoft"))) return true;
        if ((gp.Contains("battle.net") || gp.Contains("blizzard")) && (a.StartsWith("battle.net") || a == "agent")) return true;
        if (g.StartsWith("fortnite") && (a.StartsWith("epicgames") || a.StartsWith("epicweb") || a.StartsWith("epiconline"))) return true;
        if (g.StartsWith("valorant") && (a.StartsWith("riot") || a.StartsWith("vgc") || a.StartsWith("vgtray"))) return true;
        return false;
    }

    int activePid = 0; bool activeAuto = false;
    public string LastAutoGame = "";
    void GameStarted(string g, int pid, bool auto)
    {
        if (pid == 0) { Process[] gp = Process.GetProcessesByName(g); if (gp.Length > 0) pid = gp[0].Id; foreach (Process x in gp) x.Dispose(); }   // 3.30.0: Thread boost needs it to spare the game's helpers
        activeGame = g; activePid = pid; activeAuto = auto; gameStart = DateTime.Now;
        TrayHost.Game(true);   // sensor / battery reads pause for the whole game
        if (auto) LastAutoGame = g;
        Log.W("game started: " + g + (auto ? " (auto-detected, pid " + pid + ")" : ""));
        if (string.Equals(g, "PUPPYOS-AimTuner", StringComparison.OrdinalIgnoreCase))
        {
            // Aim Tuner: game conditions (PUPPYOS plan, background apps moved, timer, monitor) - nothing closed or recorded
            if (cfg.ThreadBoost) Booster.Start(g, pid);
            if (cfg.TimerOn && cfg.TimerRes > 0) TimerRes.Apply(cfg.TimerRes);
            return;
        }
        if (cfg.CloseApps)
        {
            List<string> list = new List<string>(cfg.CloseList); string game = g;
            int gpid = pid;
            string gpath = gpid > 0 ? GameDetect.PathOf(gpid) : "";
            ThreadPool.QueueUserWorkItem(delegate { CloseApps(game, list, gpath); });
        }
        if (cfg.MatchReport) StartReport(g);
        if (cfg.ThreadBoost) BoostGame(g, pid);
        if (cfg.TimerOn && cfg.TimerRes > 0) TimerRes.Apply(cfg.TimerRes);
        FootstepEq(true);
    }
    void GameEnded()
    {
        string g = activeGame; activeGame = ""; activePid = 0; activeAuto = false;
        TrayHost.Game(false);
        if (Booster.Active) Booster.Stop();
        TimerRes.Release();
        FootstepEq(false);
        Log.W("game ended: " + g);
        if (pmProc != null || smiProc != null) FinishReport(g);
        if (cfg.ReopenApps && closedPaths.Count > 0)
        {
            List<string> paths = new List<string>(closedPaths); closedPaths.Clear();
            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(3000);
                if (activeGame.Length > 0) { lock (closedPaths) foreach (string x in paths) if (!closedPaths.Contains(x)) closedPaths.Add(x); return; }   // another game started: keep them closed
                foreach (string pth in paths)
                    try
                    {
                        string n = Path.GetFileNameWithoutExtension(pth).ToLowerInvariant();
                        if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(pth)).Length > 0) continue;
                        Process.Start(pth, n == "steam" ? "-silent" : (n == "epicgameslauncher" ? "-silent" : ""));
                        Log.W("reopened " + pth);
                    }
                    catch (Exception ex) { Log.W("reopen " + pth + ": " + ex.Message); }
            });
        }
    }
    void CloseApps(string game, List<string> list, string gamePath)
    {
        foreach (string name in list)
        {
            if (Needed(game, name, gamePath)) { Log.W("kept " + name + " (needed by " + game + ")"); continue; }
            Process[] ps = Process.GetProcessesByName(name);
            if (ps.Length == 0) continue;
            string path = "";
            try { path = ps[0].MainModule.FileName; } catch { }
            string lower = name.ToLowerInvariant();
            if (lower == "steam" && path.Length > 0)
            {
                // Steam: proper shutdown (keeps its files consistent), then make sure it is gone
                try { Process.Start(path, "-shutdown"); } catch { }
                for (int i = 0; i < 20 && Process.GetProcessesByName("steam").Length > 0; i++) Thread.Sleep(500);
            }
            else foreach (Process p in ps) try { p.CloseMainWindow(); } catch { }
            Thread.Sleep(1500);
            foreach (Process p in Process.GetProcessesByName(name)) try { p.Kill(); } catch { }
            if (path.Length > 0 && lower != "steamwebhelper" && lower != "epicwebhelper" && !closedPaths.Contains(path)) lock (closedPaths) closedPaths.Add(path);
            Log.W("closed " + name + " (game: " + game + ")");
        }
    }

    string reportSettings = "";
    void StartReport(string g)
    {
        reportSettings = SettingsStamp();
        if (!File.Exists(PmExe)) { Log.W("match report: PresentMon not installed yet"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "PUPPYTOOL");
        try
        {
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            pmCsv = Path.Combine(dir, "pm-" + stamp + ".csv"); smiCsv = Path.Combine(dir, "gpu-" + stamp + ".csv");
            ProcessStartInfo si = new ProcessStartInfo(PmExe, "--process_name " + g + ".exe --output_file \"" + pmCsv + "\" --terminate_on_proc_exit --stop_existing_session --session_name PUPPYTOOL --no_console_stats");
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardError = true;
            pmProc = Process.Start(si);
            try { pmProc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (File.Exists(smi))
            {
                ProcessStartInfo s2 = new ProcessStartInfo(smi, "--query-gpu=temperature.gpu,utilization.gpu,power.draw,clocks.gr --format=csv,noheader,nounits -l 2 -f \"" + smiCsv + "\"");
                s2.UseShellExecute = false; s2.CreateNoWindow = true;
                smiProc = Process.Start(s2);
            }
            Log.W("match report: recording " + g);
        }
        catch (Exception ex) { Log.W("match report start: " + ex.Message); pmProc = null; }
    }

    void FinishReport(string g)
    {
        Process pm = pmProc, smi = smiProc; pmProc = null; smiProc = null;
        string csv = pmCsv, gcsv = smiCsv; DateTime start = gameStart; DateTime end = DateTime.Now; string settings = reportSettings;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (smi != null) try { if (!smi.HasExited) smi.Kill(); } catch { }
                if (pm != null) try { if (!pm.WaitForExit(8000)) pm.Kill(); } catch { }
                if (pm != null) try { string err = pm.StandardError.ReadToEnd().Trim(); if (err.Length > 0) Log.W("PresentMon: " + (err.Length > 400 ? err.Substring(0, 400) : err)); } catch { }
                Thread.Sleep(500);
                string report = BuildReport(g, csv, gcsv, start, end, settings);
                string outDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PUPPYOS Match Reports");
                Directory.CreateDirectory(outDir);
                string file = Path.Combine(outDir, start.ToString("yyyy-MM-dd_HHmm") + "_" + g + ".txt");
                File.WriteAllText(file, report);
                try { File.Delete(csv); File.Delete(gcsv); } catch { }
                Log.W("match report saved: " + file);
            }
            catch (Exception ex) { Log.W("match report: " + ex.Message); }
        });
    }

    static double Pct(List<double> l, double p) { if (l.Count == 0) return double.NaN; List<double> s = new List<double>(l); s.Sort(); return s[Math.Min(s.Count - 1, (int)(s.Count * p))]; }
    static string BuildReport(string g, string csv, string gcsv, DateTime start, DateTime end, string settings)
    {
        List<double> inLat = new List<double>(), clickLat = new List<double>();
        System.Text.StringBuilder r = new System.Text.StringBuilder();
        r.AppendLine("PUPPYOS match report - " + g);
        r.AppendLine(start.ToString("yyyy-MM-dd HH:mm") + " - " + end.ToString("HH:mm") + "  (" + (int)(end - start).TotalMinutes + " min)");
        r.AppendLine();
        List<double> ft = new List<double>();
        if (File.Exists(csv))
        {
            using (StreamReader sr = new StreamReader(csv))
            {
                string head = sr.ReadLine(); int col = -1, cIn = -1, cClick = -1;
                if (head != null)
                {
                    string[] h = head.Split(',');
                    for (int i = 0; i < h.Length; i++)
                    {
                        string n = h[i].Trim();
                        if (col < 0 && (n == "MsBetweenPresents" || n == "FrameTime" || n == "msBetweenPresents")) col = i;
                        if (n == "MsAllInputToPhotonLatency") cIn = i;            // any mouse/keyboard input -> on screen
                        if (n == "MsClickToPhotonLatency") cClick = i;            // mouse click -> on screen
                    }
                }
                string line; System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
                while (col >= 0 && (line = sr.ReadLine()) != null)
                {
                    string[] f = line.Split(','); double v;
                    if (f.Length > col && double.TryParse(f[col], System.Globalization.NumberStyles.Float, inv, out v) && v > 0 && v < 1000) ft.Add(v);
                    if (cIn >= 0 && f.Length > cIn && double.TryParse(f[cIn], System.Globalization.NumberStyles.Float, inv, out v) && v > 0 && v < 500) inLat.Add(v);
                    if (cClick >= 0 && f.Length > cClick && double.TryParse(f[cClick], System.Globalization.NumberStyles.Float, inv, out v) && v > 0 && v < 500) clickLat.Add(v);
                }
            }
        }
        if (ft.Count > 100)
        {
            double sum = 0; foreach (double v in ft) sum += v;
            List<double> sorted = new List<double>(ft); sorted.Sort();
            double p99 = sorted[(int)(sorted.Count * 0.99)], p999 = sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.999))], med = sorted[sorted.Count / 2];
            int stutter = 0; foreach (double v in ft) if (v > med * 2.5 && v > 8) stutter++;
            r.AppendLine("Frames recorded    " + ft.Count.ToString("N0"));
            r.AppendLine("Average FPS        " + (1000.0 * ft.Count / sum).ToString("F0"));
            r.AppendLine("1% low FPS         " + (1000.0 / p99).ToString("F0"));
            r.AppendLine("0.1% low FPS       " + (1000.0 / p999).ToString("F0"));
            r.AppendLine("Median frame time  " + med.ToString("F2") + " ms");
            r.AppendLine("Worst frame time   " + sorted[sorted.Count - 1].ToString("F1") + " ms");
            r.AppendLine("Stutters           " + stutter + "  (frames over 2.5x the median)");
            Config.LastFps = (1000.0 * ft.Count / sum).ToString("F0");
            Config.LastMatch = "Last match: " + g + "  \u2022  " + (1000.0 * ft.Count / sum).ToString("F0") + " FPS avg, " + (1000.0 / p99).ToString("F0") + " 1% low";
            double inMed = Pct(inLat, 0.5), clMed = Pct(clickLat, 0.5);
            r.AppendLine();
            if (inLat.Count > 50) r.AppendLine("Input latency      median " + inMed.ToString("F1") + " ms, 90% under " + Pct(inLat, 0.9).ToString("F1") + " ms  (mouse/keys -> screen)");
            else r.AppendLine("Input latency      not measured (PresentMon saw too little input)");
            if (clickLat.Count > 20) r.AppendLine("Click latency      median " + clMed.ToString("F1") + " ms, 90% under " + Pct(clickLat, 0.9).ToString("F1") + " ms  (click -> screen)");
            r.AppendLine("Measured by PresentMon from input to the frame reaching the display (no display/panel time).");
            r.AppendLine();
            r.AppendLine("Settings           " + settings);
            Diary.Add(g, start, (end - start).TotalMinutes, 1000.0 * ft.Count / sum, 1000.0 / p99, 1000.0 / p999, stutter, inLat.Count > 50 ? inMed : double.NaN, clickLat.Count > 20 ? clMed : double.NaN, settings);
            string sum2 = Diary.Summary(g);
            if (sum2.Length > 0) { r.AppendLine(); r.Append(sum2); }
        }
        else r.AppendLine("No frame data (game too short, or PresentMon was blocked).");
        if (File.Exists(gcsv))
        {
            double tMax = 0, tSum = 0, pMax = 0; int n = 0;
            foreach (string line in File.ReadAllLines(gcsv))
            {
                string[] f = line.Split(','); double t, pw;
                if (f.Length < 3 || !double.TryParse(f[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t)) continue;
                tMax = Math.Max(tMax, t); tSum += t; n++;
                if (double.TryParse(f[2].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pw)) pMax = Math.Max(pMax, pw);
            }
            if (n > 0)
            {
                r.AppendLine();
                r.AppendLine("GPU temperature    avg " + (tSum / n).ToString("F0") + " C, max " + tMax.ToString("F0") + " C");
                r.AppendLine("GPU power          max " + pMax.ToString("F0") + " W");
            }
        }
        return r.ToString();
    }

    // 3.32.0: the OS side of this release (your ticked checklist items, ThreadDpcEnable / PowerThrottlingOff
    // back to default) on an already-installed PUPPYOS - once, 2 minutes after start, never during a game
    int osUpd = 0; DateTime started = DateTime.Now;
    void OsUpdate()
    {
        string marker = Path.Combine(Config.Root, "os-update-3.32.done"), script = Path.Combine(Dir, "PUPPYOS-Update-3.32.ps1");
        if (osUpd == 0)
        {
            if (File.Exists(marker) || !File.Exists(script)) { osUpd = 2; return; }
            if (activeGame.Length > 0 || (DateTime.Now - started).TotalSeconds < 120) return;
            osUpd = 1; Log.W("PUPPYOS 3.32.0 OS update started (os-update.log)");
            Balloon("Applying the PUPPYOS 3.32.0 changes (your checklist picks) in the background...");
            Ps(script, "", false);
        }
        else if (osUpd == 1 && File.Exists(marker)) { osUpd = 2; Balloon("PUPPYOS 3.32.0 changes applied - reboot once to finish (services, boot, VBS, HDCP)."); }
    }
    void Tick()
    {
        try { OsUpdate(); } catch (Exception ex) { Log.W("os update: " + ex.Message); osUpd = 2; }
        try
        {
            if (File.Exists(Config.FilePath) && File.GetLastWriteTimeUtc(Config.FilePath) != cfg.Stamp) cfg = Config.Load();
            string running = "";
            if (activeGame.Length > 0)
            {
                // a game is active: it stays active until ITS process has exited (alt-tab doesn't end it)
                bool alive = false;
                if (activePid > 0) { try { using (Process p = Process.GetProcessById(activePid)) alive = !p.HasExited; } catch { alive = false; } }
                else { Process[] ps = Process.GetProcessesByName(activeGame); alive = ps.Length > 0; foreach (Process p in ps) p.Dispose(); }
                if (alive) running = activeGame; else GameEnded();
            }
            if (running.Length == 0)
            {
                foreach (string n in cfg.Games)
                {
                    Process[] ps = Process.GetProcessesByName(n);
                    bool any = ps.Length > 0; foreach (Process p in ps) p.Dispose();
                    if (any) { running = n; GameStarted(n, 0, false); break; }
                }
            }
            if (running.Length == 0)
            {
                GameDetect.UserIgnore = cfg.NotGames;
                string d = GameDetect.Detect();
                if (d.Length > 0) { string[] parts = d.Split('|'); running = parts[0]; GameStarted(parts[0], Convert.ToInt32(parts[1]), true); }
            }
            if (running.Length > 0) lastGame = DateTime.Now;
            string want = Power.LowGuid;
            if (cfg.Mode == "Desktop") want = Power.DeskGuid;
            else if (cfg.Mode == "Auto" && running.Length == 0 && (DateTime.Now - lastGame).TotalSeconds > cfg.SwitchBack) want = Power.DeskGuid;
            if (TimerRes.Progress >= 0) want = Power.LowGuid;   // the timer test measures under the plan games run on
            if (!hasDesk) want = Power.LowGuid;
            string cur = Power.Get();
            if (cur != want && Power.Set(want)) { Log.W("plan -> " + (want == Power.LowGuid ? "Low Latency" : "Desktop") + (running.Length > 0 ? " (game: " + running + ")" : " (mode " + cfg.Mode + ")")); cur = Power.Get(); }
            bool low = cur == Power.LowGuid;
            string plan = low ? "Low Latency" : (cur == Power.DeskGuid ? "Quiet Desktop" : "Other plan");
            string why = running.Length > 0 ? "Game running: " + running + (activeAuto ? " (auto-detected)" : "") : (cfg.Mode == "Auto" ? (low ? "Game just closed - switching soon" : "No game running") : "Fixed mode");
            tray.Icon = low ? icoLow : icoDesk;
            string tip = "PUPPYTOOL: " + plan; if (tip.Length > 63) tip = tip.Substring(0, 63); tray.Text = tip;
            mStatus.Text = "PUPPYTOOL - " + plan;
            mAuto.Checked = cfg.Mode == "Auto"; mLow.Checked = cfg.Mode == "LowLatency"; mDesk.Checked = cfg.Mode == "Desktop";
            BoostTick();
            hud.Refresh2(plan, why, low, cfg);
            UpdateRpc(plan, running.Length > 0);
        }
        catch (Exception ex) { Log.W("tick: " + ex.Message); }
    }

    static void Ps(string script, string args, bool visible)
    {
        if (!File.Exists(script)) return;
        ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass " + (visible ? "" : "-WindowStyle Hidden ") + "-File \"" + script + "\" " + args);
        si.UseShellExecute = false; si.CreateNoWindow = !visible;
        try { Process.Start(si); } catch (Exception ex) { Log.W("start " + script + ": " + ex.Message); }
    }
    public Config Cfg { get { return cfg; } }
    public void Tool(string id)
    {
        hud.Hide();
        if (id == "restart64" && activeGame.Length > 0) { Balloon("Close the game first - restarting the graphics driver would crash it."); return; }
        if (id == "trinity") { OpenTrinity(); return; }
        Ps(Path.Combine(Dir, "PUPPYTOOL-Tools.ps1"), "-Tool " + id, true);
    }
    // update check first (when a token is saved), then open - like the other tools
    void OpenTrinity()
    {
        Trinity.Adopt(cfg);
        bool have = File.Exists(Trinity.Exe(cfg));
        if (!GitHub.HasToken)
        {
            if (have) { try { Trinity.Launch(cfg); } catch (Exception ex) { Balloon("PUPPYTRINITY could not start: " + ex.Message); } }
            else { Balloon("PUPPYTRINITY downloads from your private GitHub repo - save a token first."); new GitHubForm(this).Show(); }
            return;
        }
        Balloon(have ? "PUPPYTRINITY: checking for an update..." : "Downloading PUPPYTRINITY...");
        SynchronizationContext ui = SynchronizationContext.Current;
        bool gameNow = activeGame.Length > 0;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg = "";
            try { bool ch; string why = Trinity.Update(cfg, gameNow, out ch); if (ch) msg = "PUPPYTRINITY updated."; else if (why.Length > 0) msg = "PUPPYTRINITY update " + why + "."; }
            catch (Exception ex) { msg = "PUPPYTRINITY update check failed: " + ex.Message; Log.W(msg); }
            SendOrPostCallback go = delegate(object o)
            {
                if (msg.Length > 0) Balloon(msg);
                if (Trinity.Running()) return;   // already open (its window is in the taskbar)
                if (!File.Exists(Trinity.Exe(cfg))) return;
                try { Trinity.Launch(cfg); } catch (Exception ex) { Balloon("PUPPYTRINITY could not start: " + ex.Message); }
            };
            if (ui != null) ui.Post(go, null); else go(null);
        });
    }
    public void Action(string id)
    {
        string pub = Environment.GetEnvironmentVariable("PUBLIC");
        string manual = Path.Combine(pub, @"Desktop\PUPPYOS Manual");
        switch (id)
        {
            case "repair": hud.Hide(); Balloon("Repairing PUPPYOS... the check report opens when done."); Ps(Path.Combine(Dir, "PUPPYTOOL-Repair.ps1"), "", false); break;
            case "clean": Balloon("Cleaning temp files and caches in the background..."); Ps(Path.Combine(Dir, "PUPPYTOOL-Clean.ps1"), "-Now", false); break;
            case "backup": hud.Hide(); Ps(Path.Combine(Dir, "PUPPYTOOL-Backup.ps1"), "-Backup", true); break;
            case "restore": hud.Hide(); Ps(Path.Combine(Dir, "PUPPYTOOL-Backup.ps1"), "-Restore", true); break;
            case "check": hud.Hide(); Ps(Path.Combine(Config.Root, "Check-PUPPYOS.ps1"), "", false); break;
            case "curves":
                hud.Hide();
                {
                    string tuner = Path.Combine(Dir, "PUPPYOS-AimTuner.exe");
                    if (File.Exists(tuner)) { try { Process.Start(tuner); } catch (Exception ex) { Balloon("Aim Tuner could not start: " + ex.Message); } }
                    else Ps(Path.Combine(manual, @"RawAccel\Alternatives\Use-Curve.ps1"), "", true);
                }
                break;
            case "dns":
                try { ProcessStartInfo si = new ProcessStartInfo("ipconfig.exe", "/flushdns"); si.CreateNoWindow = true; si.UseShellExecute = false; Process.Start(si).WaitForExit(5000); Balloon("DNS cache flushed."); } catch { }
                break;
            case "tray": hud.Hide(); TrayHost.OpenForm(); break;
            case "logs": hud.Hide(); try { Process.Start("explorer.exe", "\"" + Config.Root + "\""); } catch { } break;
            case "manual": hud.Hide(); try { Process.Start("explorer.exe", "\"" + manual + "\""); } catch { } break;
            case "github": hud.Hide(); new GitHubForm(this).Show(); break;
            case "more": ShowMenu(); break;
            case "eq":
                if (!EqInstalled || EqDetached()) { hud.Hide(); Ps(Path.Combine(Dir, "PUPPYTOOL-FootstepEQ.ps1"), "-Install", true); }   // install, or re-attach in the Configurator
                else { cfg.FootstepEq = !cfg.FootstepEq; cfg.Save(); FootstepEq(activeGame.Length > 0); Balloon(cfg.FootstepEq ? "Footstep EQ ON - active while a game runs." : "Footstep EQ OFF."); }
                break;
            case "eqsetup": hud.Hide(); Ps(Path.Combine(Dir, "PUPPYTOOL-FootstepEQ.ps1"), "-Install", true); break;
            case "timertest": hud.Hide(); RunTimerTest(); break;
            case "latency": hud.Hide(); new LatencyForm(this).Show(); break;
            case "boostlog": hud.Hide(); OpenBoostLog(); break;
            case "driver": hud.Hide(); Ps(Path.Combine(Dir, "PUPPYTOOL-DriverModder.ps1"), "", false); break;
            case "diary":
                {
                    string sm = Diary.Summary(null);
                    string f = Path.Combine(Config.Root, "match-diary.txt");
                    try { File.WriteAllText(f, sm.Length > 0 ? sm + "\r\nAll matches: " + Diary.File_ : "Not enough matches yet - turn on Match report and play a few games with different settings.\r\n"); Process.Start("notepad.exe", "\"" + f + "\""); } catch { }
                }
                break;
            case "games":
                hud.Hide();
                using (SettingsForm f = new SettingsForm(cfg, LastAutoGame))
                    if (f.ShowDialog() == DialogResult.OK) { f.ApplyTo(cfg); cfg.Save(); Log.W("settings saved: " + cfg.Games.Count + " games, " + cfg.CloseList.Count + " apps to close"); Tick(); }
                break;
        }
    }
}

static class Program
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main()
    {
        bool created;
        using (Mutex mx = new Mutex(true, @"Global\PUPPYTOOL", out created))
        {
            if (!created) return;
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.W("error: " + e.Exception.Message); };
            Application.Run(new TrayApp());
        }
    }
}
