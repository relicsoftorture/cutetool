// PUPPYTOOL.cs - PUPPYOS tray tool + HUD (C# 5, built on your PC by Windows' own .NET compiler)
// Left-click the tray icon: HUD. Right-click: quick menu.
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
        if (low.Contains("vain") || (pathLower ?? "").Contains(@"ain")) return true;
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
    public bool MonitorOn = false; public List<string> MonDesk = new List<string>(), MonGame = new List<string>();   // DDC/CI looks, "E6=3"
    public bool FootstepEq = true;    // Equalizer APO footstep preset while a game runs (only if Equalizer APO is installed)   // 100-ns units, 0 = no gain found   // games PUPPYTOOL gave High priority (IFEO), removed when Thread boost is switched off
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
            c.MonitorOn = Flag(d, "monitorOn", false); c.FootstepEq = Flag(d, "footstepEq", true);
            if (d.ContainsKey("monDesk") && d["monDesk"] is ArrayList) c.MonDesk = Names(d["monDesk"]);
            if (d.ContainsKey("monGame") && d["monGame"] is ArrayList) c.MonGame = Names(d["monGame"]);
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
            d["closeApps"] = CloseApps; d["closeList"] = CloseList; d["reopenApps"] = ReopenApps; d["matchReport"] = MatchReport; d["threadBoost"] = ThreadBoost; d["highGames"] = HighGames; d["notGames"] = NotGames; d["timerOn"] = TimerOn; d["timerTested"] = TimerTested; d["timerRes"] = TimerRes; d["core0Owned"] = Core0Owned; d["monitorOn"] = MonitorOn; d["monDesk"] = MonDesk; d["monGame"] = MonGame; d["footstepEq"] = FootstepEq;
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
    public static string LastMatch = "";
}

static class Log
{
    public static void W(string m)
    {
        try { File.AppendAllText(Path.Combine(Config.Root, "puppytool.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + Environment.NewLine); } catch { }
    }
}

// ---------------------------------------------------------------- HUD controls
class VButton : Control
{
    public bool Selected; public string Sub = ""; public Color Dot = Color.Empty;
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
        using (GraphicsPath p = Theme.Round(r, 9))
        {
            Color fill = Selected ? Color.FromArgb(70, 38, 120) : (down ? Theme.PanelHi : (hover ? Color.FromArgb(40, 23, 66) : Theme.Panel));
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            if (Selected) using (LinearGradientBrush lb = new LinearGradientBrush(r, Theme.Accent, Theme.Accent2, 0f)) using (Pen pen = new Pen(lb, 1.6f)) g.DrawPath(pen, p);
            else if (hover) using (Pen pen = new Pen(Color.FromArgb(90, Theme.Accent), 1f)) g.DrawPath(pen, p);
        }
        float x = 12;
        if (Dot != Color.Empty) { using (SolidBrush db = new SolidBrush(Dot)) g.FillEllipse(db, x, Height / 2f - 4, 8, 8); x += 16; }
        using (Font f = new Font("Segoe UI Semibold", 9.5f))
        using (Font fs = new Font("Segoe UI", 8f))
        using (SolidBrush tb = new SolidBrush(Theme.Text))
        using (SolidBrush mb = new SolidBrush(Theme.Muted))
        {
            StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            if (Sub.Length > 0)
            {
                g.DrawString(Text, f, tb, new RectangleF(x, 4, Width - x - 8, Height / 2f), sf);
                g.DrawString(Sub, fs, mb, new RectangleF(x, Height / 2f - 2, Width - x - 8, Height / 2f), sf);
            }
            else g.DrawString(Text, f, tb, new RectangleF(x, 0, Width - x - 8, Height), sf);
        }
    }
}

class Hud : Form
{
    readonly TrayApp app;
    VButton bAuto, bLow, bDesk, bClose, bReport, bBoost, bTimer;
    Label status, detail, footer;
    Panel dot;
    public Hud(TrayApp a)
    {
        app = a;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Size = new Size(372, 812); KeyPreview = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

        Label title = new Label(); title.Text = "PUPPYTOOL"; title.Font = new Font("Segoe UI Semibold", 17f); title.ForeColor = Theme.Text; title.BackColor = Color.Transparent; title.AutoSize = true; title.Location = new Point(18, 14);
        Label sub = new Label(); sub.Text = "PUPPYOS control center"; sub.Font = new Font("Segoe UI", 8.5f); sub.ForeColor = Theme.Muted; sub.BackColor = Color.Transparent; sub.AutoSize = true; sub.Location = new Point(21, 46);
        Controls.Add(title); Controls.Add(sub);

        Panel card = new Panel(); card.Location = new Point(16, 74); card.Size = new Size(340, 64); card.BackColor = Theme.Panel;
        card.Paint += delegate(object s, PaintEventArgs e) { };
        dot = new Panel(); dot.Size = new Size(10, 10); dot.Location = new Point(14, 18); dot.BackColor = Theme.Low;
        status = new Label(); status.Font = new Font("Segoe UI Semibold", 12f); status.ForeColor = Theme.Text; status.AutoSize = true; status.Location = new Point(30, 9);
        detail = new Label(); detail.Font = new Font("Segoe UI", 8.5f); detail.ForeColor = Theme.Muted; detail.AutoSize = true; detail.Location = new Point(31, 36);
        card.Controls.Add(dot); card.Controls.Add(status); card.Controls.Add(detail);
        Controls.Add(card);
        cardRef = card;

        Section("POWER PLAN", 150);
        bAuto = Btn("Auto", "game mode", 16, 172, 108, 46, delegate { app.SetMode("Auto"); });
        bLow = Btn("Low Latency", "always", 132, 172, 108, 46, delegate { app.SetMode("LowLatency"); });
        bDesk = Btn("Quiet", "Desktop plan", 248, 172, 108, 46, delegate { app.SetMode("Desktop"); });
        bLow.Dot = Theme.Low; bDesk.Dot = Theme.Desk;

        Section("GAME MODE", 232);
        bBoost = Btn("Thread boost", "", 16, 254, 166, 44, delegate { app.ToggleBoost(); });
        bClose = Btn("Close apps", "", 190, 254, 166, 44, delegate { app.ToggleClose(); });
        bReport = Btn("Match report", "", 16, 304, 166, 44, delegate { app.ToggleReport(); });
        bTimer = Btn("Timer res", "", 190, 304, 166, 44, delegate { app.ToggleTimer(); });

        Section("TOOLS", 354);
        string[][] t = new string[][] {
            new string[] { "Repair PUPPYOS", "re-apply tweaks", "repair" }, new string[] { "Clean now", "temp + caches", "clean" },
            new string[] { "Back up", "BIOS, curves, GPU", "backup" }, new string[] { "Restore", "from last backup", "restore" },
            new string[] { "Check PUPPYOS", "what is applied", "check" }, new string[] { "Mouse tuner", "finds your best curve", "curves" },
            new string[] { "Flush DNS", "network", "dns" }, new string[] { "Media bar", "restart", "media" },
            new string[] { "PUPPYOS Manual", "open folder", "manual" }, new string[] { "Settings", "games, apps to close", "games" },
            new string[] { "Monitor profile", "PureXP in games", "monitor" }, new string[] { "Footstep EQ", "Moondrop Lan preset", "eq" },
            new string[] { "Driver modder", "barebone NVIDIA driver", "driver" }, new string[] { "Match diary", "best settings so far", "diary" },
            new string[] { "GitHub updates", "token, check now", "github" }, new string[] { "More...", "rollback, timer test, exit", "more" } };
        for (int i = 0; i < t.Length; i++)
        {
            string id = t[i][2];
            Btn(t[i][0], t[i][1], 16 + (i % 2) * 174, 376 + (i / 2) * 50, 166, 44, delegate { app.Action(id); });
        }
        footer = new Label(); footer.Font = new Font("Segoe UI", 8f); footer.ForeColor = Theme.Muted; footer.AutoSize = false; footer.Size = new Size(340, 34); footer.Location = new Point(18, 776); footer.BackColor = Color.Transparent;
        Controls.Add(footer);
        Deactivate += delegate { HiddenAt = DateTime.Now; Hide(); };
        KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Hide(); };

        // ---- tabs: Home / Tools
        tabHome = new VButton(); tabHome.Text = "Home"; tabHome.Location = new Point(206, 20); tabHome.Size = new Size(70, 30); tabHome.Selected = true;
        tabTools = new VButton(); tabTools.Text = "Tools"; tabTools.Location = new Point(284, 20); tabTools.Size = new Size(72, 30);
        tabHome.Click += delegate { ShowTab(false); }; tabTools.Click += delegate { ShowTab(true); };
        Controls.Add(tabHome); Controls.Add(tabTools);
        toolsPanel = new Panel(); toolsPanel.Location = new Point(0, 68); toolsPanel.Size = new Size(Width, Height - 72); toolsPanel.BackColor = Theme.Bg; toolsPanel.Visible = false;
        Label tl = new Label(); tl.Text = "TOOLS  \u2022  update check first, then open"; tl.Font = new Font("Segoe UI Semibold", 7.5f); tl.ForeColor = Theme.Accent; tl.AutoSize = true; tl.Location = new Point(19, 10);
        toolsPanel.Controls.Add(tl);
        for (int i = 0; i < ToolDefs.Length; i++)
        {
            string tid = ToolDefs[i][0];
            VButton b = new VButton(); b.Text = ToolDefs[i][1]; b.Sub = ToolDefs[i][2]; b.Location = new Point(16 + (i % 2) * 174, 32 + (i / 2) * 50); b.Size = new Size(166, 44);
            b.Click += delegate { app.Tool(tid); };
            toolsPanel.Controls.Add(b); toolButtons.Add(b);
        }
        Label note = new Label(); note.Text = "Downloads come from each tool's official page (GitHub, TechPowerUp, ToastyX, HWiNFO)." + Environment.NewLine + "New lxeoz versions open their VirusTotal report first."; note.Font = new Font("Segoe UI", 8f); note.ForeColor = Theme.Muted; note.AutoSize = true; note.Location = new Point(18, 32 + 5 * 50 + 6);
        toolsPanel.Controls.Add(note);
        Controls.Add(toolsPanel); toolsPanel.BringToFront(); tabHome.BringToFront(); tabTools.BringToFront();

        // DPI: the layout is in 96-dpi pixels; fonts (points) already scale, so scale positions/sizes
        float k = 1f;
        using (Graphics g = CreateGraphics()) k = g.DpiX / 96f;
        if (k > 1.01f) Scale(new SizeF(k, k));
        Region = new Region(Theme.Round(new RectangleF(0, 0, Width, Height), 16 * k));
        cardRef.Region = new Region(Theme.Round(new RectangleF(0, 0, cardRef.Width, cardRef.Height), 10 * k));
        using (GraphicsPath gp = new GraphicsPath()) { gp.AddEllipse(0, 0, dot.Width, dot.Height); dot.Region = new Region(gp); }
    }
    Panel cardRef;
    Panel toolsPanel;
    VButton tabHome, tabTools;
    readonly List<VButton> toolButtons = new List<VButton>();
    // id, title, description (description shown when the tool has no version yet / no updates)
    public static readonly string[][] ToolDefs = new string[][] {
        new string[] { "biosedit", "BiosEditor", "BIOS settings (lxeoz)" }, new string[] { "nvtoolkit", "NvToolKit", "NVIDIA driver (lxeoz)" },
        new string[] { "nvpi", "Profile Inspector", "NVIDIA profiles" }, new string[] { "nvprofile", "NVIDIA profile", "re-import PUPPYOS" },
        new string[] { "nvclean", "NVCleanstall", "driver installer" }, new string[] { "cru", "CRU", "fastscan profile" },
        new string[] { "hwinfo", "HWiNFO", "sensors" }, new string[] { "afterburner", "Afterburner", "GPU tune + fans" },
        new string[] { "rawaccel", "Raw Accel", "mouse curve" }, new string[] { "scewin", "SCEWIN export", "hidden BIOS dump" } };
    static readonly string[] Updatable = new string[] { "biosedit", "nvtoolkit", "nvpi", "nvclean", "cru", "hwinfo" };
    void ShowTab(bool tools)
    {
        tabHome.Selected = !tools; tabTools.Selected = tools; tabHome.Invalidate(); tabTools.Invalidate();
        if (tools)
        {
            string tr = Path.Combine(Config.Root, "Tools");
            for (int i = 0; i < ToolDefs.Length; i++)
            {
                string id = ToolDefs[i][0], v = "";
                try { string f = Path.Combine(Path.Combine(tr, id), "version.txt"); if (File.Exists(f)) v = File.ReadAllText(f).Trim(); } catch { }
                bool up = Array.IndexOf(Updatable, id) >= 0;
                toolButtons[i].Sub = up ? (v.Length > 0 ? (v.StartsWith("v") ? v : "v" + v) + "  \u2022  auto-update" : "downloads on first click") : ToolDefs[i][2];
                toolButtons[i].Invalidate();
            }
        }
        toolsPanel.Visible = tools;
        if (tools) { toolsPanel.BringToFront(); tabHome.BringToFront(); tabTools.BringToFront(); }
    }
    public DateTime HiddenAt = DateTime.MinValue;
    Label Section(string text, int y)
    {
        Label l = new Label(); l.Text = text; l.Font = new Font("Segoe UI Semibold", 7.5f); l.ForeColor = Theme.Accent; l.BackColor = Color.Transparent; l.AutoSize = true; l.Location = new Point(19, y);
        Controls.Add(l); return l;
    }
    VButton Btn(string text, string sub, int x, int y, int w, int h, EventHandler click)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub; b.Location = new Point(x, y); b.Size = new Size(w, h); b.Click += click;
        Controls.Add(b); return b;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, 0, Width, 4), Theme.Accent, Theme.Accent2, 0f)) g.FillRectangle(lb, 0, 0, Width, 4);
        float k = DeviceDpiScale();
        using (Pen p = new Pen(Color.FromArgb(70, Theme.Accent), 1.5f)) using (GraphicsPath gp = Theme.Round(new RectangleF(0.75f, 0.75f, Width - 2.5f, Height - 2.5f), 16 * k)) g.DrawPath(p, gp);
    }
    float DeviceDpiScale() { using (Graphics g = CreateGraphics()) return g.DpiX / 96f; }
    static bool core0Checked = false, core0Active = false;
    static bool Core0Active { get { if (!core0Checked) { core0Checked = true; core0Active = Core0.Active(); } return core0Active; } }
    public void Refresh2(string plan, string why, bool low, Config c)
    {
        string mode = c.Mode;
        status.Text = plan; detail.Text = why; dot.BackColor = low ? Theme.Low : Theme.Desk;
        bAuto.Selected = mode == "Auto"; bLow.Selected = mode == "LowLatency"; bDesk.Selected = mode == "Desktop";
        bClose.Selected = c.CloseApps; bClose.Sub = (c.CloseApps ? "ON" : "OFF") + " \u2022 " + c.CloseList.Count + " apps";
        bReport.Selected = c.MatchReport; bReport.Sub = c.MatchReport ? "ON" : "OFF";
        bBoost.Selected = c.ThreadBoost; bBoost.Sub = !c.ThreadBoost ? "OFF" : (Booster.Active ? "ON \u2022 " + Booster.RestrainedCount + " moved" : (Core0.Set && !Core0Active ? "ON \u2022 reboot for core 0" : "ON \u2022 core 0 free"));
        bTimer.Selected = c.TimerOn && c.TimerRes > 0;
        bTimer.Sub = TimerRes.Progress >= 0 ? "testing " + TimerRes.Progress + "%" : !c.TimerTested ? "click to test (3 min)" : c.TimerRes == 0 ? "no gain - off" :
            (c.TimerOn ? "ON \u2022 " : "OFF \u2022 ") + TimerRes.Ms(c.TimerRes) + " ms";
        bAuto.Invalidate(); bLow.Invalidate(); bDesk.Invalidate(); bClose.Invalidate(); bReport.Invalidate(); bBoost.Invalidate(); bTimer.Invalidate();
        footer.Text = Config.CleanSummary() + (Config.LastMatch.Length > 0 ? Environment.NewLine + Config.LastMatch : "");
    }
    public void ShowNearTray()
    {
        ShowTab(false);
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

// ---------------------------------------------------------------- tray app
// ---------------------------------------------------------------- thread optimizer
// While a game runs: the game gets High priority (through Windows' own IFEO PerfOptions, applied by
// Windows when the game starts - PUPPYTOOL never opens the game process, so anti-cheat isn't
// involved). Background programs in your session that use CPU (plus known background apps) are
// moved to the E-cores (CPU sets), set to Below Normal CPU and Low I/O priority and Windows'
// efficiency mode (EcoQoS) - so the P-cores stay free for the game. The moment you alt-tab to one
// of them it gets its normal settings back (focus hook, no delay), so nothing lags or tears; when
// it loses focus again it goes back to the E-cores. Everything is restored when the game closes.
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
// ---------------------------------------------------------------- monitor profile (DDC/CI)
// Your monitor's own settings switched over the display cable: the "desktop look" and the "game
// look" are learned once (you set them in the monitor menu, PUPPYTOOL reads what changed), then
// applied when a game starts / ends. Settings the monitor doesn't expose over DDC/CI simply stay
// as set in its menu.
static class Ddc
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct PHYSICAL_MONITOR { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string desc; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint n);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint n, [Out] PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint cur, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint val);
    [DllImport("dxva2.dll")] static extern bool GetCapabilitiesStringLength(IntPtr h, out uint len);
    [DllImport("dxva2.dll", CharSet = CharSet.Ansi)] static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr h, StringBuilder s, uint len);
    static readonly object gate = new object();
    // never read-and-replayed: commands, input source, power, OSD/language, audio, timing info
    static readonly byte[] Skip = { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x08, 0x0B, 0x0C, 0x52, 0x60, 0x62, 0x8D, 0xAC, 0xAE, 0xB2, 0xB6, 0xC0, 0xC6, 0xC8, 0xC9, 0xCA, 0xCC, 0xD6, 0xDF };
    public static string Name(byte c)
    {
        switch (c)
        {
            case 0x10: return "brightness"; case 0x12: return "contrast"; case 0x14: return "color preset";
            case 0x16: return "red gain"; case 0x18: return "green gain"; case 0x1A: return "blue gain";
            case 0x87: return "sharpness"; case 0x8A: return "saturation"; case 0x72: return "gamma"; case 0xDC: return "picture mode";
        }
        return "setting 0x" + c.ToString("X2") + (c >= 0xE0 ? " (ViewSonic-specific: PureXP / response time / black stabilization)" : "");
    }
    static PHYSICAL_MONITOR[] Open(out uint n)
    {
        POINT pt; pt.x = 0; pt.y = 0;
        IntPtr hm = MonitorFromPoint(pt, 1);
        n = 0; if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out n) || n == 0) return null;
        PHYSICAL_MONITOR[] a = new PHYSICAL_MONITOR[n];
        if (!GetPhysicalMonitorsFromHMONITOR(hm, n, a)) return null;
        return a;
    }
    public static string Caps(out string name)
    {
        name = "";
        lock (gate)
        {
            uint n; PHYSICAL_MONITOR[] a = Open(out n); if (a == null) return null;
            try
            {
                name = a[0].desc; uint len;
                if (!GetCapabilitiesStringLength(a[0].h, out len) || len == 0) return null;
                StringBuilder sb = new StringBuilder((int)len + 1);
                if (!CapabilitiesRequestAndCapabilitiesReply(a[0].h, sb, len)) return null;
                return sb.ToString();
            }
            finally { DestroyPhysicalMonitors(n, a); }
        }
    }
    // the top-level codes inside vcp( ... ) of the capabilities string
    public static List<byte> Codes(string caps)
    {
        List<byte> l = new List<byte>();
        int i = caps.IndexOf("vcp(", StringComparison.OrdinalIgnoreCase); if (i < 0) return l;
        i += 4; int depth = 1; StringBuilder tok = new StringBuilder();
        for (; i < caps.Length && depth > 0; i++)
        {
            char ch = caps[i];
            if (ch == '(') { if (depth == 1) Flush(tok, l); depth++; }
            else if (ch == ')') { if (depth == 1) Flush(tok, l); depth--; }
            else if (depth == 1) { if (char.IsWhiteSpace(ch)) Flush(tok, l); else tok.Append(ch); }
        }
        return l;
    }
    static void Flush(StringBuilder t, List<byte> l)
    {
        if (t.Length == 0) return; byte b;
        if (byte.TryParse(t.ToString(), System.Globalization.NumberStyles.HexNumber, null, out b) && Array.IndexOf(Skip, b) < 0 && !l.Contains(b)) l.Add(b);
        t.Length = 0;
    }
    public static Dictionary<byte, uint> Read(List<byte> codes)
    {
        Dictionary<byte, uint> d = new Dictionary<byte, uint>();
        lock (gate)
        {
            uint n; PHYSICAL_MONITOR[] a = Open(out n); if (a == null) return d;
            try
            {
                foreach (byte c in codes)
                {
                    uint cur, max;
                    if (GetVCPFeatureAndVCPFeatureReply(a[0].h, c, IntPtr.Zero, out cur, out max)) d[c] = cur;
                    Thread.Sleep(50);                                      // DDC/CI needs a pause between commands
                }
            }
            finally { DestroyPhysicalMonitors(n, a); }
        }
        return d;
    }
    // "E6=3" strings <-> values; returns how many were confirmed by reading back
    public static int Apply(List<string> set, string what)
    {
        if (set == null || set.Count == 0) return 0;
        int ok = 0; List<string> failed = new List<string>();
        lock (gate)
        {
            uint n; PHYSICAL_MONITOR[] a = Open(out n); if (a == null) { Log.W("monitor: no DDC/CI connection"); return 0; }
            try
            {
                foreach (string e in set)
                {
                    string[] kv = e.Split('='); byte c; uint v;
                    if (kv.Length != 2 || !byte.TryParse(kv[0], System.Globalization.NumberStyles.HexNumber, null, out c) || !uint.TryParse(kv[1], out v)) continue;
                    SetVCPFeature(a[0].h, c, v); Thread.Sleep(80);
                    uint cur, max;
                    if (GetVCPFeatureAndVCPFeatureReply(a[0].h, c, IntPtr.Zero, out cur, out max) && cur == v) ok++; else failed.Add(Name(c));
                    Thread.Sleep(50);
                }
            }
            finally { DestroyPhysicalMonitors(n, a); }
        }
        Log.W("monitor: " + what + " look - " + ok + "/" + set.Count + " settings confirmed" + (failed.Count > 0 ? ", not taken: " + string.Join(", ", failed.ToArray()) : ""));
        return ok;
    }
}

class MonitorWizard : Form
{
    Label info; VButton next, cancel; int step = 0; List<byte> codes; Dictionary<byte, uint> desk;
    readonly TrayApp app;
    public MonitorWizard(TrayApp a)
    {
        app = a; Text = "PUPPYOS monitor profile"; FormBorderStyle = FormBorderStyle.FixedToolWindow; TopMost = true; ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual; Location = new Point(24, 24); ClientSize = new Size(520, 300); BackColor = Theme.Bg; ForeColor = Theme.Text;
        info = new Label(); info.Location = new Point(16, 14); info.Size = new Size(488, 222); info.Font = new Font("Segoe UI", 10f); Controls.Add(info);
        next = new VButton(); next.Text = "Next"; next.Location = new Point(300, 246); next.Size = new Size(100, 40); next.Click += delegate { Next(); }; Controls.Add(next);
        cancel = new VButton(); cancel.Text = "Cancel"; cancel.Location = new Point(408, 246); cancel.Size = new Size(100, 40); cancel.Click += delegate { Close(); }; Controls.Add(cancel);
        info.Text = "Reading your monitor over DDC/CI...";
        next.Enabled = false;
        Shown += delegate { Work(delegate { return Start(); }); };
    }
    delegate string Job();
    void Work(Job j)
    {
        next.Enabled = false;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string t; try { t = j(); } catch (Exception ex) { t = "!" + ex.Message; }
            try { BeginInvoke(new MethodInvoker(delegate { if (t.StartsWith("!")) { info.Text = t.Substring(1); next.Text = "Close"; step = 99; } else info.Text = t; next.Enabled = true; next.Invalidate(); })); } catch { }
        });
    }
    string Start()
    {
        string name; string caps = Ddc.Caps(out name);
        if (caps == null) return "!Your monitor didn't answer over DDC/CI.\r\n\r\nTurn DDC/CI on in the monitor's menu (Setup Menu > DDC/CI: On) and run this again. If it's on, try the DisplayPort cable directly into the GPU (no adapter).";
        try { File.WriteAllText(Path.Combine(Config.Root, "monitor-caps.txt"), name + "\r\n" + caps); } catch { }
        codes = Ddc.Codes(caps);
        step = 1;
        return "1/2  DESKTOP LOOK\r\n\r\nOpen your monitor's menu and set it the way you want it for normal use:\r\n" +
               "   • PureXP: Off\r\n   • Response time (overdrive): Faster\r\n   • Brightness: what's comfortable for you\r\n\r\n" +
               "Close the menu, then click Next. (" + codes.Count + " settings readable on " + name + ")";
    }
    void Next()
    {
        if (step == 99 || step == 3) { Close(); return; }
        if (step == 1)
        {
            Work(delegate
            {
                desk = Ddc.Read(codes); step = 2;
                return "2/2  GAME LOOK - clearest motion\r\n\r\nNow set the monitor the way you want it in games:\r\n" +
                       "   • PureXP: Extreme   (Ultra = clearest motion but darkest; Light/Normal = brighter, less clear)\r\n" +
                       "   • Brightness: 100   (strobing makes the picture darker)\r\n" +
                       "   • Black Stabilization: 6 if dark corners are hard to see (optional)\r\n\r\n" +
                       "PureXP is clean only while your FPS stays at or above 240 - below that you see double images. It also turns G-Sync/FreeSync off.\r\n\r\nClose the menu, then click Next.";
            });
            return;
        }
        if (step == 2)
        {
            Work(delegate
            {
                Dictionary<byte, uint> game = Ddc.Read(codes);
                List<string> d = new List<string>(), g = new List<string>(); StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<byte, uint> kv in game)
                {
                    uint dv; if (!desk.TryGetValue(kv.Key, out dv) || dv == kv.Value) continue;
                    d.Add(kv.Key.ToString("X2") + "=" + dv); g.Add(kv.Key.ToString("X2") + "=" + kv.Value);
                    sb.AppendLine("   • " + Ddc.Name(kv.Key) + ":  " + dv + "  →  " + kv.Value);
                }
                step = 3;
                if (g.Count == 0) return "!Nothing changed that the monitor reports over DDC/CI, so PUPPYTOOL can't switch it.\r\n\r\nYou can still leave PureXP on in the monitor menu permanently (it then also strobes on the desktop).";
                Ddc.Apply(d, "desktop");                                     // back to the desktop look now
                app.SaveMonitorProfile(d, g);
                return "Saved - PUPPYTOOL switches these when a game starts and back when it ends:\r\n\r\n" + sb.ToString() +
                       "\r\nAnything you changed that isn't listed can't be controlled over the cable - it stays as set in the menu. The monitor is back on the desktop look now.";
            });
            next.Text = "Close";
        }
    }
}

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
        new GhApp("puppytool", "PUPPYTOOL", "PUPPYTOOL/version.txt", @"PUPPYTOOL\Install-PUPPYTOOL.ps1", Path.Combine(Config.Root, @"PUPPYTOOL\version.txt")),
        new GhApp("trinity", "Trinity", "version.txt", "Install-Trinity.ps1", Path.Combine(Config.Root, @"Trinity\version.txt")) };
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
    static void Save(HttpWebResponse r, string file)
    {
        using (Stream i = r.GetResponseStream()) using (FileStream o = File.Create(file)) i.CopyTo(o);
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
        l.Text = "PUPPYTOOL and Trinity update themselves from your private GitHub repos (relicsoftorture). Paste a read-only token:\r\n" +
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
            st.Text = err.Length == 0 ? "Token saved and working. Updates are checked at start and every 6 hours." : "Saved, but: " + err;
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
    class Saved { public string Name; public uint Prio; public int Io; public bool Restrained; public bool Eco; public bool Denied; }
    static readonly Dictionary<int, Saved> saved = new Dictionary<int, Saved>();
    static readonly Dictionary<int, TimeSpan> lastCpu = new Dictionary<int, TimeSpan>();
    static readonly object gate = new object();
    static uint[] eCores = null; static bool topoDone = false;
    static int gamePid = 0; static string gameName = "", gameKey = ""; static DateTime lastTick = DateTime.MinValue;
    static int mySession = -1;
    public static bool Active { get { return gameName.Length > 0; } }
    public static int RestrainedCount { get { lock (gate) { int n = 0; foreach (Saved v in saved.Values) if (v.Restrained) n++; return n; } } }

    static readonly string[] Never = new string[] { "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm",
        "fontdrvhost", "audiodg", "explorer", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp", "textinputhost", "ctfmon", "sihost", "taskhostw",
        "runtimebroker", "applicationframehost", "conhost", "dllhost", "wudfhost", "memory compression", "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
        "vgc", "vgtray", "vgk", "easyanticheat", "easyanticheat_eos", "beservice", "faceit", "faceitclient", "puppytool", "powershell", "pwsh", "rawaccel", "writer",
        "msiafterburner", "rtss", "rtsshooksloader64", "encoderserver", "nvcontainer", "nvdisplay.container", "nvidia overlay", "nvidia share", "obs64", "obs32",
        "taskmgr", "lockapp", "logonui", "userinit", "presentmon", "nvidia-smi", "wscript", "cmd" };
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
            List<uint> ids = new List<uint>(); List<byte> cls = new List<byte>();
            int off = 0;
            while (off < len)
            {
                int size = Marshal.ReadInt32(buf, off); if (size <= 0) break;
                if (Marshal.ReadInt32(buf, off + 4) == 0) { ids.Add((uint)Marshal.ReadInt32(buf, off + 8)); cls.Add(Marshal.ReadByte(buf, off + 18)); }
                off += size;
            }
            byte min = 255, max = 0; foreach (byte c in cls) { if (c < min) min = c; if (c > max) max = c; }
            if (ids.Count == 0 || min == max) { Log.W("thread boost: CPU is not hybrid - background apps keep all cores (priority/efficiency mode only)"); return; }
            List<uint> e = new List<uint>(); for (int i = 0; i < ids.Count; i++) if (cls[i] == min) e.Add(ids[i]);
            eCores = e.ToArray();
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
            gameName = game; gamePid = pid; lastCpu.Clear(); lastTick = DateTime.MinValue; Core0.ResetLoad();
            // "FortniteClient-Win64-Shipping" -> "fortniteclient": the game's helper processes are left alone too
            string g = game.ToLowerInvariant(); int cut = g.IndexOfAny(new char[] { '-', '_', ' ', '.' }); gameKey = cut >= 4 ? g.Substring(0, cut) : g;
        }
        Topology();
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
        Log.W("thread boost OFF - " + n + " background apps restored");
        string c0 = Core0.LoadText(); if (c0.Length > 0) Log.W("thread boost: " + c0);
    }

    static bool Restrain(int pid, Saved sv, bool eco)
    {
        IntPtr h = OpenProcess(0x2000 | 0x0200 | 0x1000 | 0x0400, false, pid);   // set-limited, set-info, query-limited, query
        if (h == IntPtr.Zero) return false;
        try
        {
            uint pc = GetPriorityClass(h); sv.Prio = pc;
            int io, r; sv.Io = NtQueryInformationProcess(h, 33, out io, 4, out r) == 0 ? io : 2;
            if (Lowerable(pc)) SetPriorityClass(h, BELOW_NORMAL);
            int low = 1; NtSetInformationProcess(h, 33, ref low, 4);
            // efficiency mode (EcoQoS) only for apps without a visible window - a Discord call or video
            // you can see on screen keeps full clock speed (it still runs on the E-cores)
            if (eco) { PPTS st = new PPTS(); st.Version = 1; st.ControlMask = 1; st.StateMask = 1; SetProcessInformation(h, 4, ref st, 12); }
            sv.Eco = eco;
            if (eCores != null) SetProcessDefaultCpuSets(h, eCores, (uint)eCores.Length);
            sv.Restrained = true; return true;
        }
        finally { CloseHandle(h); }
    }
    // Chromium changes its helpers' priority by itself (tab hidden / shown, audio starts) - if a
    // restrained process was raised again, lower it again and remember the new value for the restore.
    static void Enforce(int pid, Saved sv)
    {
        IntPtr h = OpenProcess(0x0200 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return;
        try { uint pc = GetPriorityClass(h); if (Lowerable(pc)) { sv.Prio = pc; SetPriorityClass(h, BELOW_NORMAL); } }
        finally { CloseHandle(h); }
    }
    static void Restore(int pid, Saved sv)
    {
        IntPtr h = OpenProcess(0x2000 | 0x0200 | 0x1000, false, pid);
        if (h == IntPtr.Zero) { sv.Restrained = false; return; }
        try
        {
            if (eCores != null) SetProcessDefaultCpuSets(h, null, 0);
            if (sv.Eco) { PPTS st = new PPTS(); st.Version = 1; st.ControlMask = 0; st.StateMask = 0; SetProcessInformation(h, 4, ref st, 12); }   // Windows decides again
            int io = sv.Io; NtSetInformationProcess(h, 33, ref io, 4);
            if (sv.Prio != 0 && GetPriorityClass(h) == BELOW_NORMAL) SetPriorityClass(h, sv.Prio);
        }
        finally { CloseHandle(h); sv.Restrained = false; }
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
        DateTime now = DateTime.Now; double dt = lastTick == DateTime.MinValue ? 0 : (now - lastTick).TotalMilliseconds; lastTick = now;
        if (mySession < 0) using (Process me = Process.GetCurrentProcess()) mySession = me.SessionId;
        int cores = Environment.ProcessorCount;
        Dictionary<int, PInfo> snap = Snapshot();
        HashSet<int> visible = VisiblePids();
        HashSet<int> alive = new HashSet<int>();
        List<string> moved = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                int pid = p.Id; alive.Add(pid);
                if (pid == gamePid || p.SessionId != mySession) continue;
                string n = p.ProcessName.ToLowerInvariant();
                if (n == gameName.ToLowerInvariant() || (gameKey.Length >= 4 && n.StartsWith(gameKey)) || Array.IndexOf(Never, n) >= 0 || n.StartsWith("easyanticheat") || n.Contains("crashreport") || n.StartsWith("unrealcef") || n.StartsWith("vgc")) continue;
                if (Family(pid, gamePid, "", snap)) continue;   // the game's own child processes
                TimeSpan cpu = p.TotalProcessorTime, prev;
                bool busy = false;
                lock (gate) { if (lastCpu.TryGetValue(pid, out prev) && dt > 0) busy = (cpu - prev).TotalMilliseconds / (dt * cores) > 0.01; lastCpu[pid] = cpu; }
                bool known = Array.IndexOf(Known, n) >= 0;
                if (!known && !busy) continue;
                lock (gate)
                {
                    // the app you're using right now (and its helper processes) is never slowed down -
                    // foreground read again here so an alt-tab during this pass can't be undone by it
                    int fg = Fg(); PInfo fi; string fn = snap.TryGetValue(fg, out fi) ? fi.Name : "";
                    if (fg == gamePid) fn = "";
                    if (Family(pid, fg, fn, snap)) continue;
                    Saved sv;
                    if (!saved.TryGetValue(pid, out sv)) { sv = new Saved(); sv.Name = p.ProcessName; saved[pid] = sv; }
                    if (sv.Restrained) Enforce(pid, sv);
                    else if (!sv.Denied) { if (Restrain(pid, sv, !visible.Contains(pid))) moved.Add(p.ProcessName); else sv.Denied = true; }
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
        if (moved.Count > 0) Log.W("thread boost: background -> " + string.Join(", ", moved.ToArray()));
    }
}

class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    Config cfg = Config.Load();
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
        Application.ApplicationExit += delegate { if (Booster.Active) Booster.Stop(); };
        HookForeground();
        if (!hasDesk) { mAuto.Enabled = false; mDesk.Enabled = false; }
        menu = m;   // opened from HUD > More... (right-click now opens the HUD, like before)
        tray.Icon = icoLow; tray.Text = "PUPPYTOOL"; tray.Visible = true;
        SyncCore0();
        ShowUpdateNotes();
        updTimer.Interval = 60000; updTimer.Tick += delegate { UpdateTick(); }; updTimer.Start();
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right) ToggleHud(); };
        timer.Interval = 2000; timer.Tick += delegate { Tick(); }; timer.Start();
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
        Bitmap bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), c, Theme.Accent, 60f))
            using (Pen edge = new Pen(Color.FromArgb(150, 20, 10, 35), 1.2f))
            {
                RectangleF[] parts = {
                    new RectangleF(8.5f, 14.5f, 15f, 13.5f),   // main pad
                    new RectangleF(2.5f, 10f, 7f, 8.5f),       // outer toes
                    new RectangleF(22.5f, 10f, 7f, 8.5f),
                    new RectangleF(8f, 3f, 7f, 9f),            // inner toes
                    new RectangleF(17f, 3f, 7f, 9f) };
                foreach (RectangleF r in parts) { g.FillEllipse(b, r); g.DrawEllipse(edge, r); }
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
    void ToggleHud() { if (hud.Visible) hud.Hide(); else if ((DateTime.Now - hud.HiddenAt).TotalMilliseconds > 400) ShowHud(); }
    void ShowHud() { Tick(); hud.ShowNearTray(); }
    void Balloon(string t) { tray.ShowBalloonTip(2500, "PUPPYTOOL", t, ToolTipIcon.Info); }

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
        if (updMinutes == 2 || updMinutes % 360 == 0) CheckUpdates(false);       // 2 min after start, then every 6 h
    }
    public void CheckUpdates(bool manual)
    {
        if (updBusy) return;
        if (!GitHub.HasToken) { if (manual) Balloon("No GitHub token saved - tray menu > GitHub updates."); return; }
        updBusy = true;
        SynchronizationContext ui = SynchronizationContext.Current;
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<string> found = new List<string>();
            foreach (GhApp a in GitHub.Apps)
            {
                try
                {
                    Version latest; string notes;
                    if (!GitHub.Latest(a, out latest, out notes)) continue;
                    Version mine = GitHub.Installed(a);
                    if (latest <= mine) continue;
                    if (activeGame.Length > 0) { found.Add(a.Name + " " + latest + " waits until your game closes"); continue; }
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

    // ---- monitor profile
    public void SaveMonitorProfile(List<string> desk, List<string> game)
    {
        cfg.MonDesk = desk; cfg.MonGame = game; cfg.MonitorOn = true; cfg.Save();
        Log.W("monitor profile saved: desktop " + string.Join(" ", desk.ToArray()) + " | game " + string.Join(" ", game.ToArray()));
    }
    void MonitorLook(bool game)
    {
        if (!cfg.MonitorOn) return;
        List<string> set = game ? cfg.MonGame : cfg.MonDesk;
        ThreadPool.QueueUserWorkItem(delegate { try { Ddc.Apply(set, game ? "game" : "desktop"); } catch (Exception ex) { Log.W("monitor: " + ex.Message); } });
    }
    // ---- footstep EQ (Equalizer APO)
    static readonly string EqDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"EqualizerAPO\config");
    static bool EqInstalled { get { return File.Exists(Path.Combine(EqDir, "puppyos-footsteps.txt")); } }
    void FootstepEq(bool game)
    {
        if (!EqInstalled) return;
        try { File.WriteAllText(Path.Combine(EqDir, "puppyos-switch.txt"), game && cfg.FootstepEq ? "Include: puppyos-footsteps.txt\r\n" : "# PUPPYOS: footstep EQ off (desktop)\r\n"); }
        catch (Exception ex) { Log.W("footstep EQ: " + ex.Message); }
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
               " | monitor " + (cfg.MonitorOn ? "game look" : "-") +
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
        activeGame = g; activePid = pid; activeAuto = auto; gameStart = DateTime.Now;
        if (auto) LastAutoGame = g;
        Log.W("game started: " + g + (auto ? " (auto-detected, pid " + pid + ")" : ""));
        if (string.Equals(g, "PUPPYOS-AimTuner", StringComparison.OrdinalIgnoreCase))
        {
            // Aim Tuner: game conditions (PUPPYOS plan, background apps moved, timer, monitor) - nothing closed or recorded
            if (cfg.ThreadBoost) Booster.Start(g, pid);
            MonitorLook(true);
            if (cfg.TimerOn && cfg.TimerRes > 0) TimerRes.Apply(cfg.TimerRes);
            return;
        }
        if (cfg.CloseApps)
        {
            List<string> list = new List<string>(cfg.CloseList); string game = g;
            int gpid = pid;
            if (gpid == 0) { Process[] gp = Process.GetProcessesByName(g); if (gp.Length > 0) gpid = gp[0].Id; foreach (Process x in gp) x.Dispose(); }
            string gpath = gpid > 0 ? GameDetect.PathOf(gpid) : "";
            ThreadPool.QueueUserWorkItem(delegate { CloseApps(game, list, gpath); });
        }
        if (cfg.MatchReport) StartReport(g);
        if (cfg.ThreadBoost) BoostGame(g, pid);
        if (cfg.TimerOn && cfg.TimerRes > 0) TimerRes.Apply(cfg.TimerRes);
        MonitorLook(true); FootstepEq(true);
    }
    void GameEnded()
    {
        string g = activeGame; activeGame = ""; activePid = 0; activeAuto = false;
        if (Booster.Active) Booster.Stop();
        TimerRes.Release();
        MonitorLook(false); FootstepEq(false);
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

    void Tick()
    {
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
    public void Tool(string id)
    {
        hud.Hide();
        Ps(Path.Combine(Dir, "PUPPYTOOL-Tools.ps1"), "-Tool " + id, true);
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
            case "media":
                try
                {
                    using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='powershell.exe'"))
                        foreach (ManagementObject o in q.Get())
                        {
                            object cl = o["CommandLine"];
                            if (cl != null && cl.ToString().IndexOf("PUPPYOS-MediaBar.ps1", StringComparison.OrdinalIgnoreCase) >= 0)
                                try { Process.GetProcessById(Convert.ToInt32(o["ProcessId"])).Kill(); } catch { }
                        }
                    Thread.Sleep(400);
                    Process.Start("wscript.exe", "\"" + Path.Combine(Config.Root, "PUPPYOS-MediaBar.vbs") + "\"");
                    Balloon("Media bar restarted.");
                }
                catch (Exception ex) { Log.W("media: " + ex.Message); }
                break;
            case "manual": hud.Hide(); try { Process.Start("explorer.exe", "\"" + manual + "\""); } catch { } break;
            case "monitor": hud.Hide(); new MonitorWizard(this).Show(); break;
            case "github": hud.Hide(); new GitHubForm(this).Show(); break;
            case "more": ShowMenu(); break;
            case "eq":
                if (!EqInstalled) { hud.Hide(); Ps(Path.Combine(Dir, "PUPPYTOOL-FootstepEQ.ps1"), "-Install", true); }
                else { cfg.FootstepEq = !cfg.FootstepEq; cfg.Save(); FootstepEq(activeGame.Length > 0); Balloon(cfg.FootstepEq ? "Footstep EQ ON - active while a game runs." : "Footstep EQ OFF."); }
                break;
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
