// PUPPYTOOL-WinActions.cs - window actions from the tray menu and a page (C# 5).
// Keep on top (with an accent outline), picture-in-picture (DWM thumbnail), per-app opacity rules, force close.
// No input hooks and no injection: every action is a normal window call on a window you pick, and a game window
// (GameGuard) or a fullscreen window is never touched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

sealed class WinInfo
{
    public IntPtr Hwnd; public string Title = "", Exe = ""; public int Pid;
    public string Label { get { return (Title.Length > 46 ? Title.Substring(0, 45) + "…" : Title) + "  •  " + Exe; } }
}

static class WinTools
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    const int GWL_EXSTYLE = -20, WS_EX_TOPMOST = 8, WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80;
    static readonly IntPtr TOP = new IntPtr(-1), NOTOP = new IntPtr(-2);
    // programs that are never closed from here
    static readonly string[] Never = new string[] { "explorer", "dwm", "winlogon", "csrss", "services", "lsass", "svchost", "system", "smss", "wininit", "fontdrvhost", "sihost", "taskmgr", "puppytool", "cuteshell" };

    public static List<WinInfo> Windows()
    {
        List<WinInfo> list = new List<WinInfo>(); int self = Process.GetCurrentProcess().Id;
        try { EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            try
            {
                if (!IsWindowVisible(h)) return true;
                int len = GetWindowTextLength(h); if (len == 0) return true;
                if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;   // windows on other virtual desktops, suspended apps
                int pid; GetWindowThreadProcessId(h, out pid); if (pid == self) return true;
                StringBuilder sb = new StringBuilder(len + 2); GetWindowText(h, sb, sb.Capacity);
                WinInfo w = new WinInfo(); w.Hwnd = h; w.Title = sb.ToString(); w.Pid = pid; w.Exe = ExeOf(pid);
                if (w.Exe.Length > 0 && w.Title != "Program Manager") list.Add(w);
            }
            catch { }
            return true;
        }, IntPtr.Zero); }
        catch { }
        return list;
    }
    public static string ExeOf(int pid) { try { using (Process p = Process.GetProcessById(pid)) return p.ProcessName; } catch { return ""; } }
    // null when the window may be changed, otherwise the reason it may not
    public static string Refuse(WinInfo w)
    {
        if (!IsWindow(w.Hwnd)) return "That window is gone.";
        if (GameGuard.IsGame(w.Pid)) return "That is a game. CuteTool never touches a game's window.";
        RECT r; if (GetWindowRect(w.Hwnd, out r))
        {
            Screen s = Screen.FromHandle(w.Hwnd);
            if (r.L <= s.Bounds.Left && r.T <= s.Bounds.Top && r.R >= s.Bounds.Right && r.B >= s.Bounds.Bottom && !IsIconic(w.Hwnd) && !w.Exe.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "That window is fullscreen, so it is left alone.";
        }
        return null;
    }
    public static bool IsTopMost(IntPtr h) { return (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0; }
    public static bool SetTopMost(IntPtr h, bool on) { return SetWindowPos(h, on ? TOP : NOTOP, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }   // no size, no move, no activate

    static readonly Dictionary<long, bool> addedLayer = new Dictionary<long, bool>();
    // 100 = normal; others 20..99
    public static bool SetOpacity(IntPtr h, int pct)
    {
        try
        {
            int ex = GetWindowLong(h, GWL_EXSTYLE); long key = h.ToInt64();
            if (pct >= 100)
            {
                SetLayeredWindowAttributes(h, 0, 255, 2);
                bool added; if (addedLayer.TryGetValue(key, out added) && added) SetWindowLong(h, GWL_EXSTYLE, ex & ~WS_EX_LAYERED);
                addedLayer.Remove(key); return true;
            }
            if ((ex & WS_EX_LAYERED) == 0) { if (!addedLayer.ContainsKey(key)) addedLayer[key] = true; SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED); }
            else if (!addedLayer.ContainsKey(key)) addedLayer[key] = false;
            return SetLayeredWindowAttributes(h, 0, (byte)(Math.Max(20, pct) * 255 / 100), 2);
        }
        catch { return false; }
    }
    // ask the window to close first, then end the program; returns a sentence for the status line
    public static string ForceClose(WinInfo w)
    {
        string why = Refuse(w); if (why != null) return why;
        foreach (string n in Never) if (w.Exe.Equals(n, StringComparison.OrdinalIgnoreCase)) return w.Exe + " is a system program and is not ended from here.";
        try
        {
            using (Process p = Process.GetProcessById(w.Pid))
            {
                if (p.HasExited) return "Already closed.";
                p.Kill(); return "Ended " + w.Exe + ".";
            }
        }
        catch (Exception e) { return "Could not end " + w.Exe + ": " + e.Message + (e is System.ComponentModel.Win32Exception ? " (it may be running as administrator)" : ""); }
    }
}

// the accent outline round a pinned window; click-through and never takes focus
sealed class PinOutline : Form
{
    readonly IntPtr target; readonly Timer t = new Timer();
    public PinOutline(IntPtr target)
    {
        this.target = target;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
        BackColor = Color.Magenta; TransparencyKey = Color.Magenta; Opacity = 0.9;
        t.Interval = 120; t.Tick += delegate { Follow(); }; t.Start();
    }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x20 | 0x80 | 0x08000000 | 0x80000; return cp; } }   // transparent, toolwindow, noactivate, layered
    protected override bool ShowWithoutActivation { get { return true; } }
    void Follow()
    {
        WinTools.RECT r;
        if (!WinTools.GetWindowRect(target, out r) || !WinTools.IsTopMost(target)) { Close(); return; }
        Rectangle b = Rectangle.FromLTRB(r.L - 3, r.T - 3, r.R + 3, r.B + 3);
        if (b != Bounds) Bounds = b;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (Pen p = new Pen(Theme.Accent, 3f)) e.Graphics.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
    }
    protected override void OnFormClosed(FormClosedEventArgs e) { t.Stop(); t.Dispose(); base.OnFormClosed(e); }
}

// a small live copy of another window (DWM thumbnail), with an optional crop
sealed class PipForm : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES p);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE s);
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct DWM_THUMBNAIL_PROPERTIES { public int Flags; public RC Dest, Source; public byte Opacity; public bool Visible, OnlyClientArea; }
    readonly IntPtr src; IntPtr thumb; int crop; readonly Timer t = new Timer();
    public static readonly string[] Crops = new string[] { "Whole window", "Top half", "Bottom half", "Left half", "Right half", "Centre" };
    public PipForm(WinInfo w, int crop)
    {
        src = w.Hwnd; this.crop = crop;
        FormBorderStyle = FormBorderStyle.SizableToolWindow; Text = w.Title; TopMost = true; ShowInTaskbar = false; BackColor = Theme.Bg;
        StartPosition = FormStartPosition.Manual; Size = new Size(Shell.S(420), Shell.S(260));
        Rectangle wa = Screen.PrimaryScreen.WorkingArea; Location = new Point(wa.Right - Width - 20, wa.Bottom - Height - 20);
        ContextMenuStrip cm = new ContextMenuStrip(); Ui.StyleMenu(cm);
        for (int i = 0; i < Crops.Length; i++) { int k = i; ToolStripMenuItem it = new ToolStripMenuItem(Crops[i], null, delegate { this.crop = k; Fit(); }); it.ForeColor = Theme.Text; cm.Items.Add(it); }
        ToolStripMenuItem thru = new ToolStripMenuItem("Click-through (until closed from the tray)", null, delegate { ToggleThrough(); }); thru.ForeColor = Theme.Text; cm.Items.Add(thru);
        ToolStripMenuItem cl = new ToolStripMenuItem("Close", null, delegate { Close(); }); cl.ForeColor = Theme.Text; cm.Items.Add(cl);
        ContextMenuStrip = cm; Resize += delegate { Fit(); };
        t.Interval = 1000; t.Tick += delegate { if (!WinToolsAlive()) Close(); }; t.Start();
    }
    bool through;
    void ToggleThrough() { through = !through; Opacity = through ? 0.85 : 1.0; }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; if (through) cp.ExStyle |= 0x20 | 0x80000; return cp; } }
    bool WinToolsAlive() { WinTools.RECT r; return WinTools.GetWindowRect(src, out r); }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (DwmRegisterThumbnail(Handle, src, out thumb) != 0) { thumb = IntPtr.Zero; BeginInvoke((MethodInvoker)Close); return; }
        Fit();
    }
    void Fit()
    {
        if (thumb == IntPtr.Zero) return;
        SIZE s; if (DwmQueryThumbnailSourceSize(thumb, out s) != 0 || s.W < 2 || s.H < 2) return;
        RC sr = new RC(); sr.L = 0; sr.T = 0; sr.R = s.W; sr.B = s.H;
        switch (crop) { case 1: sr.B = s.H / 2; break; case 2: sr.T = s.H / 2; break; case 3: sr.R = s.W / 2; break; case 4: sr.L = s.W / 2; break; case 5: sr.L = s.W / 4; sr.R = s.W * 3 / 4; sr.T = s.H / 4; sr.B = s.H * 3 / 4; break; }
        int sw = sr.R - sr.L, sh = sr.B - sr.T; float k = Math.Min(ClientSize.Width / (float)sw, ClientSize.Height / (float)sh);
        int dw = (int)(sw * k), dh = (int)(sh * k), dx = (ClientSize.Width - dw) / 2, dy = (ClientSize.Height - dh) / 2;
        DWM_THUMBNAIL_PROPERTIES p = new DWM_THUMBNAIL_PROPERTIES(); p.Flags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10; p.Dest = new RC(); p.Dest.L = dx; p.Dest.T = dy; p.Dest.R = dx + dw; p.Dest.B = dy + dh; p.Source = sr; p.Opacity = 255; p.Visible = true; p.OnlyClientArea = false;
        DwmUpdateThumbnailProperties(thumb, ref p);
    }
    protected override void OnFormClosed(FormClosedEventArgs e) { t.Stop(); t.Dispose(); if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb); base.OnFormClosed(e); }
}

// "exe|percent" lines; applied again whenever the app's window shows up
static class OpacityRules
{
    static string FilePath { get { return Path.Combine(Config.Root, "window-opacity.txt"); } }
    static readonly Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    static bool loaded; static Timer timer; static readonly Dictionary<long, int> done = new Dictionary<long, int>();
    public static Func<bool> Paused;
    static void Load()
    {
        if (loaded) return; loaded = true; map.Clear();
        try { if (File.Exists(FilePath)) foreach (string l in File.ReadAllLines(FilePath)) { int b = l.IndexOf('|'); int v; if (b > 0 && int.TryParse(l.Substring(b + 1), out v)) map[l.Substring(0, b).Trim()] = Math.Max(20, Math.Min(100, v)); } } catch { }
    }
    static void Save() { try { Directory.CreateDirectory(Config.Root); List<string> l = new List<string>(); foreach (KeyValuePair<string, int> kv in map) l.Add(kv.Key + "|" + kv.Value); File.WriteAllLines(FilePath, l.ToArray()); } catch { } }
    public static Dictionary<string, int> All() { Load(); return new Dictionary<string, int>(map, StringComparer.OrdinalIgnoreCase); }
    public static void Set(string exe, int pct) { Load(); if (pct >= 100) map.Remove(exe); else map[exe] = pct; Save(); done.Clear(); }
    public static void Start()
    {
        if (timer != null) return; Load();
        timer = new Timer(); timer.Interval = 3000; timer.Tick += delegate { Apply(); }; timer.Start();
    }
    static void Apply()
    {
        if (map.Count == 0) return; try { if (Paused != null && Paused()) return; } catch { }
        foreach (WinInfo w in WinTools.Windows())
        {
            int pct; if (!map.TryGetValue(w.Exe, out pct)) continue;
            int was; if (done.TryGetValue(w.Hwnd.ToInt64(), out was) && was == pct) continue;
            if (WinTools.Refuse(w) != null) continue;
            if (WinTools.SetOpacity(w.Hwnd, pct)) done[w.Hwnd.ToInt64()] = pct;
        }
    }
}

static class PinRegistry
{
    static readonly Dictionary<long, PinOutline> outlines = new Dictionary<long, PinOutline>();
    public static string Toggle(WinInfo w)
    {
        string why = WinTools.Refuse(w); if (why != null) return why;
        bool on = !WinTools.IsTopMost(w.Hwnd);
        if (!WinTools.SetTopMost(w.Hwnd, on)) return "Windows refused (the program may be running as administrator).";
        long k = w.Hwnd.ToInt64(); PinOutline o;
        if (on) { PinOutline po = new PinOutline(w.Hwnd); outlines[k] = po; po.FormClosed += delegate { outlines.Remove(k); }; po.Show(); }
        else if (outlines.TryGetValue(k, out o)) o.Close();
        return on ? "Pinned on top: " + w.Label : "Unpinned: " + w.Label;
    }
    public static string Pip(WinInfo w, int crop)
    {
        string why = WinTools.Refuse(w); if (why != null) return why;
        new PipForm(w, crop).Show(); return "Picture-in-picture opened. Right-click it for crops and click-through.";
    }
}

// window actions from the tray menu: lists the open windows, each with its actions
static class WinMenu
{
    public static ToolStripMenuItem Build(TrayApp app, Action<string> say)
    {
        ToolStripMenuItem root = new ToolStripMenuItem("Window actions"); root.ForeColor = Theme.Text;
        root.DropDownOpening += delegate
        {
            root.DropDownItems.Clear(); int n = 0;
            foreach (WinInfo w0 in WinTools.Windows())
            {
                if (n++ >= 18) break; WinInfo w = w0;
                ToolStripMenuItem it = new ToolStripMenuItem(w.Label); it.ForeColor = Theme.Text; it.Checked = WinTools.IsTopMost(w.Hwnd);
                it.DropDownItems.Add(Sub(it.Checked ? "Unpin from top" : "Keep on top", delegate { say(PinRegistry.Toggle(w)); }));
                foreach (int pct in new int[] { 100, 90, 75, 50 }) { int p = pct; it.DropDownItems.Add(Sub("Opacity " + p + "%", delegate { string why = WinTools.Refuse(w); say(why != null ? why : (WinTools.SetOpacity(w.Hwnd, p) ? "Opacity " + p + "%" : "Windows refused.")); })); }
                it.DropDownItems.Add(Sub("Picture-in-picture", delegate { say(PinRegistry.Pip(w, 0)); }));
                it.DropDownItems.Add(Sub("Force close…", delegate { if (MessageBox.Show("End " + w.Exe + "? Unsaved work in it is lost.", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) say(WinTools.ForceClose(w)); }));
                Ui.StyleMenu(it.DropDown); root.DropDownItems.Add(it);
            }
            if (root.DropDownItems.Count == 0) { ToolStripMenuItem none = new ToolStripMenuItem("No windows"); none.Enabled = false; root.DropDownItems.Add(none); }
            root.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem page = new ToolStripMenuItem("Open window actions page", null, delegate { app.OpenPage("winactions"); }); page.ForeColor = Theme.Text; root.DropDownItems.Add(page);
            Ui.StyleMenu(root.DropDown);
        };
        return root;
    }
    static ToolStripMenuItem Sub(string text, EventHandler h) { ToolStripMenuItem i = new ToolStripMenuItem(text, null, h); i.ForeColor = Theme.Text; return i; }
}

class WinActionsPage : ToolPage
{
    readonly RowList list, rules; readonly PSeg opacity, crop; static readonly int[] Pct = new int[] { 100, 90, 75, 50, 30 };
    public WinActionsPage()
    {
        FlowCard c = Flow.Card("Open Windows");
        list = new RowList(new string[] { "Window", "Program", "Pinned" }, new int[] { 0, 150, 80 }); list.EmptyText = "No windows."; c.Add(220, list);
        c.Add(46, Shell.Button("Refresh", false, delegate { Fill(); }), Shell.Button("Keep on top / unpin", true, delegate { With(delegate(WinInfo w) { Say(PinRegistry.Toggle(w)); Fill(); }); }));
        c.Add(46, Shell.Button("Force close…", false, delegate { With(delegate(WinInfo w) { if (MessageBox.Show("End " + w.Exe + "? Unsaved work in it is lost.", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) { Say(WinTools.ForceClose(w)); Fill(); } }); }));

        FlowCard o = Flow.Card("Opacity");
        opacity = new PSeg(null, new string[] { "100%", "90%", "75%", "50%", "30%" }, 1, 0, 0, 100); o.Add(38, opacity);
        o.Add(46, Shell.Button("Set on the selected window", false, delegate { With(delegate(WinInfo w) { string why = WinTools.Refuse(w); Say(why != null ? why : (WinTools.SetOpacity(w.Hwnd, Pct[opacity.Selected]) ? "Opacity set." : "Windows refused.")); }); }),
            Shell.Button("Always use it for this program", true, delegate { With(delegate(WinInfo w) { OpacityRules.Set(w.Exe, Pct[opacity.Selected]); Say(w.Exe + " opens at " + Pct[opacity.Selected] + "% from now on."); FillRules(); }); }));
        rules = new RowList(new string[] { "Program", "Opacity" }, new int[] { 0, 90 }); rules.EmptyText = "No rules yet."; o.Add(120, rules);
        o.Add(46, Shell.Button("Remove the selected rule", false, delegate { RowItem it = rules.Selected; if (it != null) { OpacityRules.Set((string)it.Tag, 100); FillRules(); Say("Rule removed. Windows already changed stay as they are until reopened."); } }));
        o.Add(30, LookUi.Note("A rule is applied again every few seconds to that program's windows, and is paused while a game is running."));

        FlowCard p = Flow.Card("Picture-in-picture");
        crop = new PSeg(null, new string[] { "Whole", "Top", "Bottom", "Left", "Right", "Centre" }, 0, 0, 0, 100); p.Add(38, crop);
        p.Add(46, Shell.Button("Float the selected window", true, delegate { With(delegate(WinInfo w) { Say(PinRegistry.Pip(w, crop.Selected)); }); }));
        p.Add(44, LookUi.Note("A small live copy of the window that stays on top. It uses Windows' own window previews, never the game. It works over borderless games, not exclusive fullscreen. Right-click it for crops and click-through."));
        Flow.Card("Result").Add(30, Status); Finish(); Fill(); FillRules();
    }
    void With(Action<WinInfo> a) { RowItem it = list.Selected; if (it == null) { Say("Select a window first."); return; } a((WinInfo)it.Tag); }
    void Fill()
    {
        List<RowItem> rows = new List<RowItem>();
        foreach (WinInfo w in WinTools.Windows()) rows.Add(new RowItem(w, w.Title, w.Exe, WinTools.IsTopMost(w.Hwnd) ? "yes" : ""));
        list.SetItems(rows);
    }
    void FillRules() { List<RowItem> rows = new List<RowItem>(); foreach (KeyValuePair<string, int> kv in OpacityRules.All()) rows.Add(new RowItem(kv.Key, kv.Key, kv.Value + "%")); rules.SetItems(rows); }
}
