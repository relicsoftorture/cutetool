// PUPPYTOOL-Widgets.cs - what CuteTool puts on the taskbar (C# 5).
//   BarSpace       - finds free room from the real position of everything on the taskbar. No Windows calls, so CI can test it.
//   TrayHost       - owns System Monitor (TsBar, a port of TraySense) and Now Playing (NowBar) on every taskbar.
//   MonitorFlyout  - the window that opens from System Monitor.
//   MonitorPage, NowPlayingPage - their settings, with a preview drawn by the same code as the taskbar.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class BarSpace
{
    /// The stretches of [left, right] that nothing in `used` covers, left to right. Things closer than `join` pixels count as one.
    public static List<int[]> Free(int left, int right, List<Rectangle> used, int join)
    {
        List<int[]> o = new List<int[]>(); List<Rectangle> u = new List<Rectangle>(); foreach (Rectangle r in used) if (r.Width > 0 && r.Right > left && r.Left < right) u.Add(r);
        u.Sort(delegate(Rectangle a, Rectangle b) { return a.Left.CompareTo(b.Left); }); int at = left;
        foreach (Rectangle r in u) { if (r.Left - at > join) o.Add(new int[] { at, r.Left }); if (r.Right > at) at = r.Right; }
        if (right - at > join) o.Add(new int[] { at, right }); return o;
    }
    /// Which stretch: pos 0 = next to the tray, 1 = after the apps, 2 = left of the apps. If that one is too narrow, the widest that fits; -1 = none.
    public static int Choose(List<int[]> g, int pos, int appsAt, int need)
    {
        if (g.Count == 0) return -1; int pick = -1;
        if (pos == 2) { for (int i = 0; i < g.Count; i++) if (g[i][0] < appsAt && (pick < 0 || W(g[i]) > W(g[pick]))) pick = i; }
        else for (int i = g.Count - 1; i >= 0; i--) if (g[i][0] >= appsAt) { pick = i; break; }
        if (pick >= 0 && W(g[pick]) >= need) return pick;
        int best = -1; for (int i = 0; i < g.Count; i++) if (W(g[i]) >= need && (best < 0 || W(g[i]) > W(g[best]))) best = i; return best;
    }
    static int W(int[] g) { return g[1] - g[0]; }
    /// Cut a taken stretch out.
    public static List<int[]> Without(List<int[]> g, Rectangle taken, int pad)
    {
        if (taken.Width <= 0) return g; List<int[]> o = new List<int[]>();
        foreach (int[] a in g) { int l = taken.Left - pad, r = taken.Right + pad; if (r <= a[0] || l >= a[1]) { o.Add(a); continue; } if (l > a[0]) o.Add(new int[] { a[0], l }); if (r < a[1]) o.Add(new int[] { r, a[1] }); }
        return o;
    }
    /// Room for Now Playing: zone 0 = wherever there is most, 1 = left of the apps, 2 = right of them.
    public static int[] Zone(List<int[]> g, int zone, int appsAt)
    {
        int[] b = null; foreach (int[] a in g) { if (zone == 1 && a[0] >= appsAt || zone == 2 && a[0] < appsAt) continue; if (b == null || W(a) > W(b)) b = a; } return b;
    }
}

static class TrayHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr p, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out G.RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);

    sealed class Spots { public List<int[]> Gaps = new List<int[]>(); public int AppsAt; public bool Real; public string Sig = ""; }
    public static TraySettings S;
    static TrayApp app; static SynchronizationContext ui;
    static readonly List<NowBar> media = new List<NowBar>(); static readonly List<TsBar> bars = new List<TsBar>(); static TsGraph graph; static TsTrayIcons trayIcons;
    static readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(), soon = new System.Windows.Forms.Timer();
    static bool game, light; static WinEventProc hookProc, foreProc; static TaskFlyout flyout;
    static volatile bool scanDirty = true, scanning; static DateTime lastScan = DateTime.MinValue, retryAt = DateTime.MinValue;
    static readonly Dictionary<IntPtr, Spots> scan = new Dictionary<IntPtr, Spots>();

    public static void Start(TrayApp a)
    {
        app = a; ui = SynchronizationContext.Current;
        S = TraySettings.Load();
        Cleanup332();
        Ts.Sampled = delegate { ui.Post(delegate { OnSampled(); }, null); };
        graph = new TsGraph();
        MediaSession.Changed += delegate { ui.Post(delegate { Follow(); }, null); }; NowArt.Ready += delegate { ui.Post(delegate { foreach (NowBar b in media) if (b.Visible) b.Render(); }, null); };
        // Windows says when something appears on the taskbar and when another window comes to the front. The slow timer is only a safety net.
        hookProc = new WinEventProc(delegate(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint th, uint time)
        {
            if (obj != 0 || child != 0 || hwnd == IntPtr.Zero || GetAncestor(hwnd, 2) != hwnd) return;
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            if ((ex & 0x40000) != 0 || ((ex & 0x80) == 0 && GetWindow(hwnd, 4) == IntPtr.Zero)) { scanDirty = true; soon.Stop(); soon.Start(); }
        });
        foreProc = new WinEventProc(delegate { soon.Stop(); soon.Start(); });
        SetWinEventHook(0x8002, 0x8003, IntPtr.Zero, hookProc, 0, 0, 0x0002);   // EVENT_OBJECT_SHOW..HIDE, skip own process
        SetWinEventHook(3, 3, IntPtr.Zero, foreProc, 0, 0, 0x0002);             // EVENT_SYSTEM_FOREGROUND
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate { ui.Post(delegate { scanDirty = true; soon.Stop(); soon.Start(); }, null); };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += delegate(object o, Microsoft.Win32.UserPreferenceChangedEventArgs e) { if (e.Category == Microsoft.Win32.UserPreferenceCategory.General || e.Category == Microsoft.Win32.UserPreferenceCategory.VisualStyle) ui.Post(delegate { ReadLight(); scanDirty = true; Refresh(true); }, null); };
        soon.Interval = 350; soon.Tick += delegate { soon.Stop(); Check(); };
        t.Interval = 5000; t.Tick += delegate { Check(); };
        ReadLight(); Apply(); t.Start();
    }
    // 3.32.0 leftovers (battery reader removed in 3.33.0)
    static void Cleanup332()
    {
        foreach (string f in new string[] { Path.Combine(Config.Root, @"tools\headsetcontrol.exe"), Path.Combine(Config.Root, "battery-history.json"), Path.Combine(Config.Root, @"pawnio\IntelMSR.bin") })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
    }
    // dark text only where the taskbar really is light: Windows in light mode and no CuteShell colour on the taskbar
    static void ReadLight()
    {
        try
        {
            object v = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0); bool l = v is int && (int)v == 1;
            if (l) { Dictionary<string, string> c = CuteIni.ReadAll(); string st; if (c.TryGetValue("taskbar.style", out st) && st.ToLowerInvariant() != "windows" && MediaShellRunning()) l = false; } light = l;
        }
        catch { light = false; }
    }
    static bool MediaShellRunning() { return FindWindowW("CuteShellAgent", null) != IntPtr.Zero; }
    public static void Game(bool running) { game = running; Check(); }
    public static string Summary()
    {
        if (S == null) return "";
        List<string> on = new List<string>();
        if (S.SensorsOn) on.Add("System Monitor"); if (S.MediaOn) on.Add("Now Playing");
        return on.Count == 0 ? "all off" : string.Join(", ", on.ToArray());
    }
    static void OpenPage(string id) { if (app != null) app.Page(id); }
    public static bool Changed() { bool ok = S.Save(); Apply(); return ok; }

    public static void Apply()
    {
        try
        {
            Retire();
            Ts.BarMask = S.Mask; Ts.Interval = S.Interval; Ts.PingHost = S.PingHost; Ts.Need("bar", S.SensorsOn ? S.Mask : 0);
            MediaSession.Pinned = S.MediaPin; Docks(); Refresh(true); Check(); if (scanDirty || scan.Count == 0) StartScan();
        }
        catch (Exception ex) { Log.W("tray: apply: " + ex.Message); }
    }
    // one Now Playing bar for every taskbar that should have one
    static void Docks()
    {
        List<IntPtr> tbs = Taskbars(); IntPtr main = tbs.Count > 0 ? tbs[0] : IntPtr.Zero; bool others = tbs.Count > 1;
        for (int i = media.Count - 1; i >= 0; i--) if (!S.MediaOn || !tbs.Contains(media[i].Tb) || media[i].DockLost() || media[i].IsDisposed || !Wanted(media[i].Tb, main, others, S.MediaShowOn)) { media[i].Dispose(); media.RemoveAt(i); }
        if (S.MediaOn && DateTime.Now > retryAt) foreach (IntPtr tb in tbs)
        {
            if (!Wanted(tb, main, others, S.MediaShowOn)) continue; bool have = false; foreach (NowBar b in media) if (b.Tb == tb) have = true; if (have) continue;
            NowBar n = new NowBar(S, tb); IntPtr h = n.Handle;
            if (!n.DockIn()) { Log.W("tray: Now Playing could not dock into the taskbar"); n.Dispose(); retryAt = DateTime.Now.AddSeconds(15); continue; }
            n.Menu = delegate { NowMenu(Cursor.Position); };
            n.Open = delegate(NowBar b) { Toggle(delegate { return new NowFlyout(S, Dpi(b.Tb) / 96f, OpenPage); }, b.RectangleToScreen(b.ClientRectangle)); }; media.Add(n);
        }
        foreach (NowBar b in media) b.S = S;
        MediaSession.Want(media.Count > 0 && !Hidden || flyout is NowFlyout); Follow();
    }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    static int Dpi(IntPtr h) { uint d = 0; try { d = GetDpiForWindow(h); } catch { } return d < 96 ? 96 : (int)d; }
    static void Follow() { NowState n = Hidden ? null : MediaSession.Shown(); foreach (NowBar b in media) try { if (!b.BlockedByFullscreen()) b.Follow(n); else b.Hide(); } catch (Exception ex) { Log.W("now playing: draw: " + ex.Message); } }
    // a click on the widget that opened the window closes it again
    static void Toggle(Func<TaskFlyout> make, Rectangle at)
    {
        if ((DateTime.Now - TaskFlyout.Closed).TotalMilliseconds < 250) return; if (flyout != null && !flyout.IsDisposed) flyout.Close();
        TaskFlyout f = make(); flyout = f; f.FormClosed += delegate { if (flyout == f) flyout = null; Ts.Need("flyout", 0); f.Dispose(); }; f.OpenAt(at);
    }
    static void OnSampled()
    {
        Ts.HistPush();
        Refresh(false);
        if (graph != null && graph.Visible) graph.Redraw();
        MonitorFlyout mf = flyout as MonitorFlyout; if (mf != null) mf.Invalidate();
    }
    static List<IntPtr> Taskbars()
    {
        List<IntPtr> l = new List<IntPtr>();
        IntPtr p = FindWindowW("Shell_TrayWnd", null), s = IntPtr.Zero;
        if (p != IntPtr.Zero) l.Add(p);
        while (l.Count < 8 && (s = FindWindowExW(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) l.Add(s);
        return l;
    }
    static bool Wanted(IntPtr tb, IntPtr main, bool others, int where) { return where == 1 || (where == 2 && others ? tb != main : tb == main); }
    static Spots SpotsOf(IntPtr tb)
    {
        Spots s; lock (scan) if (scan.TryGetValue(tb, out s)) return s;
        // no Windows 11 taskbar (Windows 10, a replacement): only the clock area is known
        s = new Spots(); G.RECT tr, nr; if (!GetWindowRect(tb, out tr)) return s; IntPtr tn = FindWindowExW(tb, IntPtr.Zero, "TrayNotifyWnd", null); if (tn == IntPtr.Zero) tn = FindWindowExW(tb, IntPtr.Zero, "ClockButton", null);
        int r = tn != IntPtr.Zero && GetWindowRect(tn, out nr) && nr.right > nr.left ? nr.left : tr.right - 280; s.Gaps.Add(new int[] { tr.left + (tr.right - tr.left) / 2, r }); s.AppsAt = tr.left; return s;
    }
    public static void Refresh(bool force)
    {
        if (S == null) return;
        bool sensors = S.SensorsOn;
        if (S.Mode == 1 && sensors) { if (trayIcons == null) { trayIcons = new TsTrayIcons(); trayIcons.Menu = delegate(Point p) { ShowMenu(null, p); }; } trayIcons.Refresh(true, force); }
        else if (trayIcons != null) { trayIcons.Dispose(); trayIcons = null; }
        List<IntPtr> tbs = Taskbars(); IntPtr main = tbs.Count > 0 ? tbs[0] : IntPtr.Zero; bool others = tbs.Count > 1;
        if (!sensors || S.Mode != 0) { foreach (TsBar b in bars) b.Dispose(); bars.Clear(); if (graph != null) graph.Hide(); }
        else
        {
            for (int i = bars.Count - 1; i >= 0; i--)
                if (!bars[i].Alive || !tbs.Contains(bars[i].Tb) || !Wanted(bars[i].Tb, main, others, S.ShowOn)) { if (graph.Bar == bars[i]) graph.Hide(); bars[i].Dispose(); bars.RemoveAt(i); }
            foreach (IntPtr tb in tbs)
            {
                if (!Wanted(tb, main, others, S.ShowOn)) continue;
                bool have = false; foreach (TsBar b in bars) if (b.Tb == tb) have = true;
                if (have) continue;
                TsBar nb = new TsBar(tb, tb == main);
                nb.Hover = Hover; nb.Leave = delegate { graph.Gid = -1; graph.Bar = null; graph.Hide(); };
                nb.Menu = delegate(TsBar b) { ShowMenu(b, Cursor.Position); };
                nb.Open = delegate(TsBar b) { Toggle(delegate { Ts.Need("flyout", S.Mask); return new MonitorFlyout(S, b.Dpi / 96f, OpenPage); }, b.RectangleToScreen(b.ClientRectangle)); };
                nb.CompactChanged = delegate { ui.Post(delegate { Refresh(true); }, null); };
                bars.Add(nb);
            }
            foreach (TsBar b in bars)
            {
                b.S = S; b.Rows = S.Layout; b.Pos = S.Position; b.Shift = S.Shift; b.Light = light; Spots z = SpotsOf(b.Tb); b.Gaps = z.Gaps; b.AppsAt = z.AppsAt;
                try { b.Draw(force); } catch (Exception ex) { Log.W("traysense: draw: " + ex.Message); }
            }
        }
        // Now Playing gets what is left, so the two never cover each other
        foreach (NowBar m in media)
        {
            G.RECT tr; if (!GetWindowRect(m.Tb, out tr)) continue; Spots z = SpotsOf(m.Tb); List<int[]> g = z.Gaps; foreach (TsBar b in bars) if (b.Tb == m.Tb) g = BarSpace.Without(g, b.Taken, 4);
            int[] a = BarSpace.Zone(g, z.Real ? S.MediaZone : 0, z.AppsAt); if (a == null) m.Room(0, 0); else m.Room(a[0] - tr.left, a[1] - tr.left);
        }
    }
    static void Hover(TsBar b, int x, int y)
    {
        if (flyout != null) return; int gid = -1;
        for (int i = 0; i < b.Grc.Count; i++) if (b.Grc[i].Contains(x, y)) gid = b.Gid[i];
        if (gid < 0) { graph.Gid = -1; graph.Bar = null; graph.Hide(); return; }
        if (graph.Bar == b && graph.Gid == gid && graph.Visible) return;
        graph.Bar = b; graph.Gid = gid; graph.Redraw();
    }
    static bool Hidden;
    // an auto-hidden taskbar is only a line at the screen edge
    static bool SlidAway(IntPtr tb) { G.RECT r; if (tb == IntPtr.Zero || !GetWindowRect(tb, out r)) return true; Rectangle q = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom), m = Screen.FromRectangle(q).Bounds; m.Intersect(q); return Math.Min(m.Width, m.Height) <= 6; }
    static void Check()
    {
        try
        {
            bool h = game || TaskbarWidget.FullscreenActive(), away = SlidAway(FindWindowW("Shell_TrayWnd", null));
            Ts.Paused = h || away && flyout == null;
            if (h != Hidden) { Hidden = h; MediaSession.Want(media.Count > 0 && !h || flyout is NowFlyout); Follow(); if (!h) scanDirty = true; }
            foreach (NowBar b in media) if (b.DockLost()) { Log.W("tray: Explorer restarted - docking again"); scanDirty = true; lock (scan) scan.Clear(); Docks(); break; }
            if (S.MediaOn && media.Count == 0 || media.Count != Count(S.MediaOn, S.MediaShowOn)) Docks();
            if (S.SensorsOn && S.Mode == 0) { bool lost = bars.Count != Count(true, S.ShowOn); foreach (TsBar b in bars) if (!b.Alive || !IsWindow(b.Tb)) lost = true; if (lost) Refresh(true); }
            if (!h && !scanning && (scanDirty && (DateTime.Now - lastScan).TotalMilliseconds > 900 || (DateTime.Now - lastScan).TotalSeconds >= 60)) StartScan(); else if (!h && scanDirty) { soon.Stop(); soon.Start(); }
        }
        catch (Exception ex) { Log.W("tray: " + ex.Message); }
    }
    static int Count(bool on, int where) { if (!on) return 0; List<IntPtr> tbs = Taskbars(); int n = 0; foreach (IntPtr tb in tbs) if (Wanted(tb, tbs[0], tbs.Count > 1, where)) n++; return n; }

    // ---- UI Automation: where every button, icon and clock on the taskbar really is. On a worker thread, only after something changed.
    static void StartScan()
    {
        if (media.Count == 0 && bars.Count == 0) { scanDirty = true; return; }
        scanning = true; scanDirty = false; lastScan = DateTime.Now;
        List<IntPtr> tbs = Taskbars(); HashSet<IntPtr> ours = new HashSet<IntPtr>(); foreach (TsBar b in bars) if (b.IsHandleCreated) ours.Add(b.Handle); foreach (NowBar b in media) if (b.IsHandleCreated) ours.Add(b.Handle);
        Thread th = new Thread(delegate()
        {
            bool diff = false;
            try
            {
                Dictionary<IntPtr, Spots> res = new Dictionary<IntPtr, Spots>();
                foreach (IntPtr tb in tbs) try { Spots z = ScanOne(tb, ours); if (z != null) res[tb] = z; } catch (Exception ex) { Log.W("traysense: UI Automation scan: " + ex.Message); }
                lock (scan) { diff = res.Count != scan.Count; foreach (KeyValuePair<IntPtr, Spots> kv in res) { Spots o; if (!scan.TryGetValue(kv.Key, out o) || o.Sig != kv.Value.Sig) diff = true; } scan.Clear(); foreach (KeyValuePair<IntPtr, Spots> kv in res) scan[kv.Key] = kv.Value; }
            }
            finally { lastScan = DateTime.Now; scanning = false; }
            if (diff) ui.Post(delegate { Refresh(false); }, null);
        });
        th.IsBackground = true; th.SetApartmentState(ApartmentState.MTA); th.Start();
    }
    static Spots ScanOne(IntPtr tb, HashSet<IntPtr> ours)
    {
#if UIA
        G.RECT tr;
        if (!GetWindowRect(tb, out tr) || FindWindowExW(tb, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) == IntPtr.Zero) return null;
        System.Windows.Automation.AutomationElement root = System.Windows.Automation.AutomationElement.FromHandle(tb);
        System.Windows.Automation.CacheRequest cr = new System.Windows.Automation.CacheRequest();
        cr.Add(System.Windows.Automation.AutomationElement.ClassNameProperty);
        cr.Add(System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
        cr.Add(System.Windows.Automation.AutomationElement.IsOffscreenProperty);
        cr.Add(System.Windows.Automation.AutomationElement.NativeWindowHandleProperty);
        cr.AutomationElementMode = System.Windows.Automation.AutomationElementMode.None;
        System.Windows.Automation.AutomationElementCollection all;
        using (cr.Activate()) all = root.FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
        int tbw = tr.right - tr.left, n = 0, appsAt = tr.right; List<Rectangle> rc = new List<Rectangle>();
        foreach (System.Windows.Automation.AutomationElement e in all)
        {
            if (n++ >= 400) break;
            string cls = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.ClassNameProperty) as string;
            object ro = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
            if (!(ro is System.Windows.Rect)) continue;
            System.Windows.Rect r = (System.Windows.Rect)ro; if (r.IsEmpty) continue;
            object oo = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.IsOffscreenProperty); if (oo is bool && (bool)oo) continue;
            object ho = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.NativeWindowHandleProperty);
            if (ho is int && ours.Contains(new IntPtr((int)ho))) continue;
            if (cls != null && cls.StartsWith("WindowsForms10.")) continue;                    // our own bars
            int l = (int)r.Left, t2 = (int)r.Top, rr = (int)Math.Ceiling(r.Right), b = (int)r.Bottom, w = rr - l;
            if (w <= 0 || b <= t2 || w >= tbw / 3 || t2 >= tr.bottom || b <= tr.top) continue;   // wide elements are containers
            rc.Add(Rectangle.FromLTRB(l, t2, rr, b));
            if (cls != null && (cls.StartsWith("Taskbar.") || cls.StartsWith("StartButton") || cls.StartsWith("SearchBox")) && l < appsAt) appsAt = l;
        }
        if (rc.Count == 0) return null;
        foreach (string c in new string[] { "TrayNotifyWnd", "ClockButton" }) { IntPtr tn = FindWindowExW(tb, IntPtr.Zero, c, null); G.RECT nr; if (tn != IntPtr.Zero && GetWindowRect(tn, out nr) && nr.right > nr.left && nr.right - nr.left < tbw / 2) rc.Add(Rectangle.FromLTRB(nr.left, nr.top, nr.right, nr.bottom)); }
        Spots z = new Spots(); z.Real = true; z.AppsAt = appsAt; z.Gaps = BarSpace.Free(tr.left, tr.right, rc, 24); StringBuilder sb = new StringBuilder(); sb.Append(appsAt); foreach (int[] g in z.Gaps) sb.Append(',').Append(g[0]).Append('-').Append(g[1]); z.Sig = sb.ToString();
        return z;
#else
        return null;
#endif
    }

    // ---- right-click menus
    static ToolStripMenuItem Item(ToolStripItemCollection c, string text, bool chk, EventHandler click)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(text); i.Checked = chk; i.ForeColor = Theme.Text; if (click != null) i.Click += click; c.Add(i); return i;
    }
    static void Pop(ContextMenuStrip m, Point at) { foreach (ToolStripItem it in m.Items) { ToolStripMenuItem mi = it as ToolStripMenuItem; if (mi != null) foreach (ToolStripItem d in mi.DropDownItems) d.ForeColor = Theme.Text; } Ui.StyleMenu(m); m.Closed += delegate { ui.Post(delegate { m.Dispose(); }, null); }; m.Show(at); }
    static void NowMenu(Point at)
    {
        ContextMenuStrip m = new ContextMenuStrip(); m.ShowImageMargin = false; m.ShowCheckMargin = true; NowState now = MediaSession.Shown();
        if (now != null) Item(m.Items, "Open " + now.App, false, delegate { MediaSession.Activate(now.Id); });
        List<NowState> all = MediaSession.All();
        if (all.Count > 1) { ToolStripMenuItem w = Item(m.Items, "Show", false, null); Item(w.DropDownItems, "Automatic", S.MediaPin.Length == 0 && MediaSession.Chosen.Length == 0, delegate { S.MediaPin = ""; MediaSession.Choose(""); Changed(); }); foreach (NowState n in all) { string id = n.Id; Item(w.DropDownItems, n.App + (n.Title.Length > 0 ? ": " + (n.Title.Length > 40 ? n.Title.Substring(0, 40) + "\u2026" : n.Title) : ""), now != null && now.Id == id, delegate { MediaSession.Choose(id); }); } }
        ToolStripMenuItem l = Item(m.Items, "Layout", false, null); string[] ln = { "Automatic", "Minimal", "Compact", "Expanded" }; for (int i = 0; i < 4; i++) { int v = i; Item(l.DropDownItems, ln[i], S.MediaLayout == i, delegate { S.MediaLayout = v; Changed(); }); }
        m.Items.Add(new ToolStripSeparator()); Item(m.Items, "Settings", false, delegate { OpenPage("nowplaying"); }); Item(m.Items, "Hide Now Playing", false, delegate { S.MediaOn = false; Changed(); }); Pop(m, at);
    }
    public static void ShowMenu(TsBar b, Point at)
    {
        ContextMenuStrip m = new ContextMenuStrip(); m.ShowImageMargin = false; m.ShowCheckMargin = true;
        ToolStripMenuItem rd = Item(m.Items, "Readings", false, null);
        foreach (int i in Ts.DefaultOrder)
        {
            int mm = i;
            if (mm >= Ts.TRAYN && S.Mode == 1) continue;
            string why = Ts.Why(mm); bool on = ((S.Mask >> mm) & 1) != 0;
            Item(rd.DropDownItems, Ts.Names[mm] + (on && why.Length > 0 ? "  (" + why + ")" : ""), on, delegate
            {
                int nm = S.Mask ^ (1 << mm); if (nm == 0) return;
                S.Mask = nm; Changed();
                if (mm == Ts.CPUW && ((nm >> mm) & 1) != 0 && Ts.pioState != 1) CpuTempSetup();
            });
        }
        if (Ts.StRunning) Item(m.Items, "Speed test running...", false, null).Enabled = false;
        else Item(m.Items, Ts.StDown > 0 ? "Speed test  (last: \u2193" + Speed(Ts.StDown) + "  \u2191" + Speed(Ts.StUp) + ")" : "Speed test", false, delegate { SpeedTest(); });
        if (Ts.pioState != 1 && Ts.pioState != 6) Item(m.Items, "Turn on CPU temperature...", false, delegate { CpuTempSetup(); });
        Item(m.Items, "Task Manager", false, delegate { try { Process.Start(Path.Combine(Environment.SystemDirectory, "taskmgr.exe")); } catch { } });
        m.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem sa = Item(m.Items, "Show as", false, null); string[] sn = { "Labels on the taskbar", "Icons in the tray" }; for (int i = 0; i < 2; i++) { int v = i; Item(sa.DropDownItems, sn[i], S.Mode == i, delegate { S.Mode = v; Changed(); }); }
        if (S.Mode == 0)
        {
            ToolStripMenuItem on = Item(m.Items, "Show on", false, null);
            string[] wn = { "Main taskbar", "All taskbars", "Other monitors only" };
            for (int i = 0; i < 3; i++) { int v = i; Item(on.DropDownItems, wn[i], S.ShowOn == i, delegate { S.ShowOn = v; Changed(); }); }
            ToolStripMenuItem ps = Item(m.Items, "Position", false, null);
            string[] pn = { "Next to the clock", "After the apps", "Left side" };
            for (int i = 0; i < 3; i++) { int v = i; Item(ps.DropDownItems, pn[i], S.Position == i, delegate { S.Position = v; S.Shift = 0; Changed(); }); }
            bool vert = false; foreach (TsBar x in bars) if (x.Vert) vert = true;
            ps.DropDownItems.Add(new ToolStripSeparator()); Item(ps.DropDownItems, vert ? "Move up" : "Move left", false, delegate { Move(-10); }); Item(ps.DropDownItems, vert ? "Move down" : "Move right", false, delegate { Move(10); }); Item(ps.DropDownItems, "Reset", false, delegate { Move(0); });
            ToolStripMenuItem rw = Item(m.Items, "Rows", false, null);
            string[] rn = { "Automatic", "One row", "Two rows" };
            for (int i = 0; i < 3; i++) { int v = i; Item(rw.DropDownItems, rn[i], S.Layout == i, delegate { S.Layout = v; Changed(); }); }
        }
        ToolStripMenuItem rr = Item(m.Items, "Update", false, null);
        string[] ivn = { "Efficient (5 s)", "Normal (2 s)", "Detailed (1 s)" }; int[] iv = { 5000, 2000, 1000 };
        for (int i = 0; i < 3; i++) { int v = i; Item(rr.DropDownItems, ivn[i], S.Sampling == v, delegate { S.Sampling = v; S.Interval = iv[v]; Changed(); }); }
        m.Items.Add(new ToolStripSeparator());
        Item(m.Items, "Settings", false, delegate { OpenPage("monitor"); });
        Item(m.Items, "Hide System Monitor", false, delegate { S.SensorsOn = false; Changed(); });
        Pop(m, at);
    }
    public static string Speed(double bits) { return bits >= 1e9 ? (bits / 1e9).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " Gbps" : (bits / 1e6).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " Mbps"; }
    public static void Move(int d)
    {
        S.Shift = d == 0 ? 0 : S.Shift + d; S.Save();
        foreach (TsBar b in bars) { b.Shift = S.Shift; b.ResetPos(); b.Place(); } Refresh(false);
    }
    public static void SpeedTest()
    {
        if (Ts.StRunning) return;
        if (!S.SpeedTestOk)
        {
            if (MessageBox.Show("The speed test downloads and uploads throwaway data from Cloudflare's speed test server (speed.cloudflare.com) for a few seconds." + Environment.NewLine + Environment.NewLine +
                "On a fast connection that can be a few hundred MB, and games or downloads will slow down while it runs." + Environment.NewLine + Environment.NewLine + "Run it now?",
                "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            S.SpeedTestOk = true; S.Save();
        }
        Ts.SpeedTest(delegate { ui.Post(delegate { Refresh(false); }, null); });
        Refresh(false);
    }
    public static void CpuTempSetup()
    {
        Ts.PioInit(); Ts.Wake(true);
        switch (Ts.pioState)
        {
            case 1: MessageBox.Show("CPU temperature is on.", "CuteTool"); return;
            case 3: case 5: case 6: MessageBox.Show("CPU temperature isn't supported on this processor (Intel Core or AMD Ryzen / EPYC are supported).", "CuteTool"); return;
            case 4: MessageBox.Show("Reading the CPU temperature sensor needs administrator rights - restart CuteTool as administrator.", "CuteTool"); return;
        }
        if (MessageBox.Show("Show CPU temperature?" + Environment.NewLine + Environment.NewLine +
            "Windows doesn't let apps read the CPU's temperature sensor on its own, so CuteTool installs PawnIO: a small, signed, open-source driver (the one LibreHardwareMonitor uses). It's verified before it runs and can be removed any time from Settings > Apps." + Environment.NewLine + Environment.NewLine + "Install it now?",
            "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Thread th = new Thread(delegate()
        {
            string err = Ts.InstallPawnIo();
            ui.Post(delegate { if (err.Length > 0) MessageBox.Show(err, "CuteTool", MessageBoxButtons.OK, MessageBoxIcon.Warning); else app.Notify("CPU temperature is on."); }, null);
        });
        th.IsBackground = true; th.Start();
    }
    // the standalone apps this replaces: stop and remove their autostart (their files stay; PawnIO stays installed)
    static bool rMedia, rSensors;
    static void Retire()
    {
        string startup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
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

// ---------------------------------------------------------------- the window behind System Monitor: now, lowest, highest, the last minutes
class MonitorFlyout : TaskFlyout
{
    readonly TraySettings o; readonly Action<string> go; readonly List<int> rows = new List<int>(); int hover = -1; string[] btn = { "Reset", "Hardware", "Task Manager", "Settings" };
    public MonitorFlyout(TraySettings s, float k, Action<string> open) : base("System Monitor")
    {
        o = s; K = k; go = open; Width = S(420); foreach (int m in s.Ordered()) if (((s.Mask >> m) & 1) != 0 && Ts.Usable(m) && rows.Count < 14) rows.Add(m);
        Height = S(50 + Math.Max(1, rows.Count) * 40 + 54);
    }
    RectangleF Btn(int i) { float w = (Width - S(32) - 3 * S(8)) / 4f; return new RectangleF(S(16) + i * (w + S(8)), Height - S(46), w, S(32)); }
    static string Source(int m)
    {
        switch (m) { case Ts.CPUT: return Ts.PawnIoState == 1 ? "CPU sensor" : "Windows thermal zone"; case Ts.CPUW: return "CPU sensor"; case Ts.GPUT: case Ts.GPUW: case Ts.GPUCLK: case Ts.MEMCLK: return "Graphics driver"; case Ts.PING: return Ts.PingHost; case Ts.DISKT: return "Drive"; case Ts.FPS: return "Match report"; case Ts.BATT: return "Battery"; default: return "Windows"; }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card);
        Font mid = NowDraw.F("Segoe UI", 13.5f * K), semi = NowDraw.F("Segoe UI Semibold", 14 * K), small = NowDraw.F("Segoe UI", 11.5f * K);
        NowDraw.Text(g, "System Monitor", semi, Theme.Text, new RectangleF(S(16), S(10), S(160), S(24)), 0);
        float cv = S(184), cmn = S(262), cmx = S(332); NowDraw.Text(g, "Now", small, Theme.Muted, new RectangleF(cv, S(12), S(70), S(20)), 0); NowDraw.Text(g, "Lowest", small, Theme.Muted, new RectangleF(cmn, S(12), S(70), S(20)), 0); NowDraw.Text(g, "Highest", small, Theme.Muted, new RectangleF(cmx, S(12), S(80), S(20)), 0);
        if (rows.Count == 0) NowDraw.Text(g, "No readings yet. Choose them in Settings.", mid, Theme.Muted, new RectangleF(S(16), S(48), Width - S(32), S(30)), 0);
        for (int i = 0; i < rows.Count; i++)
        {
            int m = rows[i]; float y = S(42 + i * 40); RectangleF r = new RectangleF(S(8), y, Width - S(16), S(38)); Fill(g, r, 8 * K, Theme.Panel);
            // the last readings behind the row
            int n = Ts.HCount; List<PointF> p = new List<PointF>(); double mx = Ts.Kind(m) == 0 ? 100 : 1; for (int j = 0; j < n; j++) { int ix = (Ts.HPos + Ts.HIST - n + j) % Ts.HIST; if (Ts.HistOk[m, ix]) mx = Math.Max(mx, Ts.Hist[m, ix] * (Ts.Kind(m) == 0 ? 1 : 1.15)); }
            for (int j = 0; j < n; j++) { int ix = (Ts.HPos + Ts.HIST - n + j) % Ts.HIST; if (Ts.HistOk[m, ix]) p.Add(new PointF(r.X + 2 + (Ts.HIST - n + j) * (r.Width - 4) / (Ts.HIST - 1), r.Bottom - 3 * K - (float)(Ts.Hist[m, ix] / mx) * (r.Height - 8 * K))); }
            if (p.Count > 1) { List<PointF> q = new List<PointF>(p); q.Add(new PointF(p[p.Count - 1].X, r.Bottom - 1)); q.Add(new PointF(p[0].X, r.Bottom - 1)); using (SolidBrush b = new SolidBrush(Color.FromArgb(34, Theme.Accent))) g.FillPolygon(b, q.ToArray()); using (Pen l = new Pen(Color.FromArgb(120, Theme.Accent), 1.3f * K)) g.DrawLines(l, p.ToArray()); }
            NowDraw.Text(g, Ts.Names[m], mid, Theme.Text, new RectangleF(r.X + S(10), y + S(2), cv - r.X - S(16), S(20)), 0); NowDraw.Text(g, Source(m), small, Theme.Muted, new RectangleF(r.X + S(10), y + S(19), cv - r.X - S(16), S(16)), 0);
            NowDraw.Text(g, Ts.Usable(m) ? Ts.Text(m, Ts.Val[m], o.Fahrenheit) : "Not now", semi, Ts.Ok[m] ? Theme.Accent2 : Theme.Muted, new RectangleF(cv, y, cmn - cv - S(4), S(38)), 0);
            if (Ts.Seen[m]) { NowDraw.Text(g, Ts.Text(m, Ts.Min[m], o.Fahrenheit), mid, Theme.Muted, new RectangleF(cmn, y, cmx - cmn - S(4), S(38)), 0); NowDraw.Text(g, Ts.Text(m, Ts.Max[m], o.Fahrenheit), mid, Theme.Muted, new RectangleF(cmx, y, r.Right - cmx - S(4), S(38)), 0); }
        }
        for (int i = 0; i < 4; i++) { RectangleF r = Btn(i); Fill(g, r, 8 * K, i == hover ? Theme.PanelHi : Theme.Panel); float w = Math.Min(r.Width - 6, g.MeasureString(btn[i], mid).Width); NowDraw.Text(g, btn[i], mid, Theme.Text, new RectangleF(r.X + (r.Width - w) / 2 + 2, r.Y, w, r.Height), 0); }
    }
    protected override void OnMouseMove(MouseEventArgs e) { int h = -1; for (int i = 0; i < 4; i++) if (Btn(i).Contains(e.Location)) h = i; if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { if (hover >= 0) { hover = -1; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left && hover >= 0) Do(hover); }
    void Do(int i) { if (i == 0) { Ts.ResetRange(); Invalidate(); return; } Close(); if (i == 1) go("hardware"); else if (i == 3) go("monitor"); else try { Process.Start(Path.Combine(Environment.SystemDirectory, "taskmgr.exe")); } catch { } }
    protected override bool ProcessCmdKey(ref Message m, Keys k)
    {
        if (k == Keys.Tab || k == Keys.Right || k == (Keys.Tab | Keys.Shift) || k == Keys.Left) { hover = (hover + (k == Keys.Tab || k == Keys.Right ? 1 : 3) + (hover < 0 && k != Keys.Tab && k != Keys.Right ? 1 : 0)) % 4; Invalidate(); return true; }
        if ((k == Keys.Enter || k == Keys.Space) && hover >= 0) { Do(hover); return true; } return base.ProcessCmdKey(ref m, k);
    }
}

// ---------------------------------------------------------------- settings
/// Every reading: drag (or Alt+Up / Alt+Down) to order, click (or Space) to show. Says why a reading is missing.
class MetricList : Control
{
    readonly TraySettings s; readonly Action changed; List<int> order; int hover = -1, sel = 0, drag = -1, dragY; readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
    public MetricList(TraySettings set, Action onChange)
    {
        s = set; changed = onChange; order = s.Ordered(); SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; TabStop = true; AccessibleName = "Readings"; t.Interval = 2000; t.Tick += delegate { if (Visible) Invalidate(); }; t.Start(); Disposed += delegate { t.Dispose(); };
    }
    public static int NeedH { get { return Ts.N * 34; } }
    int RowH { get { return Shell.S(34); } }
    public void Reload() { order = s.Ordered(); Invalidate(); }
    int At(int y) { int i = y / RowH; return i >= 0 && i < order.Count ? i : -1; }
    void Save() { List<string> l = new List<string>(); foreach (int m in order) l.Add(m.ToString()); s.Order = string.Join(",", l.ToArray()); changed(); Invalidate(); }
    void Flip(int i) { int m = order[i], nm = s.Mask ^ (1 << m); if (nm == 0) return; s.Mask = nm; changed(); Invalidate(); if (m == Ts.CPUW && ((nm >> m) & 1) != 0 && Ts.pioState != 1) TrayHost.CpuTempSetup(); }
    void Move_(int from, int to) { if (to < 0 || to >= order.Count || from == to) return; int m = order[from]; order.RemoveAt(from); order.Insert(to, m); sel = to; Save(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (drag >= 0) { int to = Math.Max(0, Math.Min(order.Count - 1, e.Y / RowH)); if (to != drag) { int m = order[drag]; order.RemoveAt(drag); order.Insert(to, m); drag = sel = to; } dragY = e.Y; Invalidate(); return; }
        int h = At(e.Y); if (h != hover) { hover = h; Invalidate(); } Cursor = e.X < Shell.S(28) ? Cursors.SizeNS : Cursors.Hand; base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); int i = At(e.Y); if (i >= 0 && e.Button == MouseButtons.Left) { sel = i; if (e.X < Shell.S(28)) { drag = i; dragY = e.Y; Capture = true; } Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (drag >= 0) { drag = -1; Capture = false; Save(); } else { int i = At(e.Y); if (i >= 0 && e.Button == MouseButtons.Left && i == sel) Flip(i); } base.OnMouseUp(e); }
    protected override bool IsInputKey(Keys k) { Keys c = k & Keys.KeyCode; return c == Keys.Up || c == Keys.Down || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int d = e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : 0; if (d != 0) { if (e.Alt) Move_(sel, sel + d); else { sel = Math.Max(0, Math.Min(order.Count - 1, sel + d)); Invalidate(); } e.Handled = true; }
        else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(sel); e.Handled = true; } base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); } protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; float k = Shell.K;
        using (StringFormat sf = new StringFormat()) using (Font f = Ui.Reg(9.5f), f2 = Ui.Reg(8.75f)) using (SolidBrush tb = new SolidBrush(Theme.Text), mb = new SolidBrush(Theme.Muted), ab = new SolidBrush(Theme.Accent2))
        {
            sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            for (int i = 0; i < order.Count; i++)
            {
                int m = order[i]; bool on = ((s.Mask >> m) & 1) != 0; RectangleF r = new RectangleF(1, i * RowH + 1, Width - 3, RowH - 3);
                if (i == drag || i == hover || i == sel && Focused) using (GraphicsPath p = Theme.Round(r, 7 * k)) { using (SolidBrush b = new SolidBrush(i == drag ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p); if (i == sel && Focused) using (Pen q = new Pen(Theme.Accent2, 1.6f * k)) g.DrawPath(q, p); }
                for (int a = 0; a < 3; a++) for (int b = 0; b < 2; b++) g.FillEllipse(mb, 9 * k + b * 6 * k, r.Y + r.Height / 2 - 7 * k + a * 5.4f * k, 2.6f * k, 2.6f * k);
                Ui.DrawToggle(g, new RectangleF(28 * k, r.Y + r.Height / 2 - 9 * k, 34 * k, 18 * k), on, true, i == hover);
                g.DrawString(Ts.Names[m], f, on ? tb : mb, new RectangleF(72 * k, r.Y, 170 * k, r.Height), sf);
                string why = on ? Ts.Why(m) : ""; bool has = on && why.Length == 0; string v = has ? Ts.Text(m, Ts.Val[m], s.Fahrenheit) + (Ts.Stale(m) ? "  (old)" : "") : why;
                if (on) g.DrawString(v, has ? f : f2, has ? ab : mb, new RectangleF(246 * k, r.Y, Math.Max(20, Width - 256 * k), r.Height), sf);
            }
        }
    }
}
/// The widget on a piece of taskbar, dark and light, drawn by the code that draws the real one.
class BarPreview : Control
{
    public Func<bool, Bitmap> Draw; public string Empty = "";
    public BarPreview() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); BackColor = Theme.Card; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Theme.Card); int gap = Shell.S(8), h = (Height - gap) / 2;
        for (int i = 0; i < 2; i++)
        {
            bool lt = i == 1; Rectangle r = new Rectangle(0, i * (h + gap), Width - 1, h - 1); using (GraphicsPath p = Theme.Round(r, 8 * Shell.K)) using (SolidBrush b = new SolidBrush(lt ? Color.FromArgb(238, 232, 230) : Theme.Bg)) { g.FillPath(b, p); using (Pen q = new Pen(Theme.Line)) g.DrawPath(q, p); }
            Bitmap w = null; try { if (Draw != null) w = Draw(lt); } catch (Exception ex) { Log.W("preview: " + ex.Message); }
            if (w != null) using (w) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; float z = Math.Min(1f, Math.Min((r.Width - 16f) / w.Width, (float)r.Height / w.Height)); g.DrawImage(w, r.X + (r.Width - w.Width * z) / 2, r.Y + (r.Height - w.Height * z) / 2, w.Width * z, w.Height * z); }
            else using (Font f = Ui.Reg(9f)) using (SolidBrush b = new SolidBrush(lt ? Theme.Bg : Theme.Muted)) using (StringFormat sf = new StringFormat()) { sf.Alignment = sf.LineAlignment = StringAlignment.Center; g.DrawString(Empty, f, b, r, sf); }
        }
    }
}
/// A line with a name on the left and choices on the right.
class ChoiceRow : Control
{
    readonly string label; public readonly PSeg Seg;
    public ChoiceRow(string text, string[] names, int sel, Action<int> set)
    {
        label = text; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent;
        Seg = new PSeg(this, names, sel, 0, 0, 100); Seg.AccessibleName = text; Seg.Changed += delegate { set(Seg.Selected); };
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); int w = Math.Min(Width * 6 / 10, Shell.S(420)); Seg.SetBounds(Width - w, (Height - Shell.S(32)) / 2, w, Shell.S(32)); }
    protected override void OnPaint(PaintEventArgs e) { e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; using (StringFormat sf = new StringFormat()) using (Font f = Ui.Reg(9.5f)) using (SolidBrush b = new SolidBrush(Enabled ? Theme.Text : Theme.Muted)) { sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap; e.Graphics.DrawString(label, f, b, new RectangleF(Shell.S(2), 0, Seg.Left - Shell.S(10), Height), sf); } }
}

abstract class WidgetPage : ToolPage
{
    protected TraySettings S; protected BarPreview Pv; bool filling;
    protected void Changed() { if (filling) return; bool ok = TrayHost.Changed(); Say(ok ? "Saved." : "Could not save the settings file. The change is lost when CuteTool closes."); if (Pv != null) Pv.Invalidate(); }
    protected VButton Switch(string text, string sub, Func<bool> get, Action<bool> set) { VButton b = new VButton(); b.Text = text; b.Sub = sub; b.Toggle = true; b.On = get(); b.Click += delegate { set(!get()); b.On = get(); b.Invalidate(); Changed(); After(); }; return b; }
    protected virtual void After() { }
    protected ChoiceRow Choice(string text, string[] names, int sel, Action<int> set) { return new ChoiceRow(text, names, sel, delegate(int i) { set(i); Changed(); After(); }); }
    protected void Replace(TraySettings n, bool monitor)   // import and reset: only this widget's own settings
    {
        foreach (System.Reflection.FieldInfo f in typeof(TraySettings).GetFields()) if (!f.IsStatic && f.Name.StartsWith("Media") != monitor && f.Name != "SpeedTestOk") f.SetValue(S, f.GetValue(n));
    }
    protected void Export(bool monitor) { using (SaveFileDialog d = new SaveFileDialog()) { d.Filter = "Widget layout (*.cutewidget)|*.cutewidget"; d.FileName = monitor ? "System Monitor.cutewidget" : "Now Playing.cutewidget"; if (d.ShowDialog(FindForm()) == DialogResult.OK) Say(S.Save(d.FileName) ? "Layout saved to " + Path.GetFileName(d.FileName) + "." : "The file could not be written."); } }
    protected void Import(bool monitor, Action rebuild) { using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Widget layout (*.cutewidget)|*.cutewidget|All files|*.*"; if (d.ShowDialog(FindForm()) != DialogResult.OK) return; string t = ""; try { t = File.ReadAllText(d.FileName); } catch { } if (!t.Contains("\"SensorsOn\"")) { Say("That file is not a widget layout."); return; } Replace(TraySettings.Load(d.FileName), monitor); rebuild(); Changed(); } }
}

class MonitorPage : WidgetPage
{
    TsBar bar; MetricList list; VButton speed; Label sensor; VButton pawn; readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); DarkSpin every;
    public MonitorPage()
    {
        S = TrayHost.S ?? new TraySettings(); bar = new TsBar(IntPtr.Zero, true); Build();
        t.Interval = 2000; t.Tick += delegate { if (Visible) { Pv.Invalidate(); Sensor(); } }; t.Start(); Disposed += delegate { t.Dispose(); bar.Dispose(); };
    }
    Bitmap Picture(bool lt)
    {
        bar.S = S; bar.Light = lt; bar.Rows = S.Layout; bar.Compact = S.Layout == 2; int keep = Ts.BarMask; Ts.BarMask = S.Mask; try { bar.Draw(true); } finally { Ts.BarMask = keep; } return bar.LastPx == null ? null : Pixels(bar.LastPx, bar.W, bar.H);
    }
    public static Bitmap Pixels(int[] px, int w, int h)
    {
        Bitmap b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb); System.Drawing.Imaging.BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), w); b.UnlockBits(d); return b;
    }
    void Build()
    {
        Flow.Clear();
        Pv = new BarPreview(); Pv.Draw = Picture; Pv.Empty = "No readings yet";
        FlowCard c = Flow.Card("Preview"); c.Hint = "dark and light taskbar"; c.Add(104, Pv);
        c.Add(52, Switch("Show on the taskbar", "Click it for details, right-click for options", delegate { return S.SensorsOn; }, delegate(bool v) { S.SensorsOn = v; })); Say("Changes are used and saved at once."); c.Add(20, Status);
        list = new MetricList(S, Changed); c = Flow.Card("Readings"); c.Hint = "drag to order"; c.Add(MetricList.NeedH, list);
        c = Flow.Card("Look");
        c.Add(40, Choice("Show as", new string[] { "Labels", "Tray icons" }, S.Mode, delegate(int i) { S.Mode = i; })); c.Add(40, Choice("In front of the value", new string[] { "Icon", "Name", "Nothing" }, S.Show, delegate(int i) { S.Show = i; }));
        c.Add(40, Choice("Rows", new string[] { "Automatic", "One", "Two" }, S.Layout, delegate(int i) { S.Layout = i; })); int[] fs = { 88, 100, 112, 122 }; int fi = 1; for (int i = 0; i < 4; i++) if (Math.Abs(fs[i] - S.FontPct) < Math.Abs(fs[fi] - S.FontPct)) fi = i;
        c.Add(40, Choice("Text size", new string[] { "Small", "Normal", "Large", "Largest" }, fi, delegate(int i) { S.FontPct = fs[i]; })); c.Add(40, Choice("Spacing", new string[] { "Tight", "Normal", "Wide" }, S.Spacing, delegate(int i) { S.Spacing = i; }));
        c.Add(52, Switch("Small graphs", "A line of the last readings next to usage", delegate { return S.Graphs; }, delegate(bool v) { S.Graphs = v; }), Switch("Fahrenheit", "Otherwise Celsius", delegate { return S.Fahrenheit; }, delegate(bool v) { S.Fahrenheit = v; }));
        c = Flow.Card("Warnings"); c.Add(52, Switch("Colour high values", "Amber at the limit, red well above it", delegate { return S.Warn; }, delegate(bool v) { S.Warn = v; }));
        int[] wt = { 75, 80, 85, 90, 95 }, wu = { 80, 90, 95, 100 }; string[] tn = new string[5]; for (int i = 0; i < 5; i++) tn[i] = Ts.Text(Ts.CPUT, wt[i], S.Fahrenheit); c.Add(40, Choice("Temperature limit", tn, Math.Max(0, Array.IndexOf(wt, S.WarnTemp)), delegate(int i) { S.WarnTemp = wt[i]; })); c.Add(40, Choice("Usage limit", new string[] { "80%", "90%", "95%", "100%" }, Math.Max(0, Array.IndexOf(wu, S.WarnUse)), delegate(int i) { S.WarnUse = wu[i]; }));
        c = Flow.Card("Place"); c.Add(40, Choice("Position", new string[] { "By the clock", "After apps", "Left side" }, S.Position, delegate(int i) { S.Position = i; S.Shift = 0; })); c.Add(40, Choice("Taskbars", new string[] { "Main", "All", "Others" }, S.ShowOn, delegate(int i) { S.ShowOn = i; }));
        c.Add(40, Shell.Button("\u2190  Move", false, delegate { TrayHost.Move(-10); }), Shell.Button("Move  \u2192", false, delegate { TrayHost.Move(10); }), Shell.Button("Reset position", false, delegate { TrayHost.Move(0); }));
        c = Flow.Card("Updates"); c.Add(40, Choice("How often", new string[] { "Efficient", "Normal", "Detailed", "Custom" }, S.Sampling, delegate(int i) { S.Sampling = i; S.Interval = i == 0 ? 5000 : i == 1 ? 2000 : i == 2 ? 1000 : (int)(every.Value * 1000); every.Enabled = i == 3; }));
        every = new DarkSpin(); every.Minimum = 1; every.Maximum = 60; every.Value = Math.Max(1, Math.Min(60, S.Interval / 1000)); every.Enabled = S.Sampling == 3; every.ValueChanged += delegate { if (S.Sampling == 3) { S.Interval = (int)(every.Value * 1000); Changed(); } };
        PInput host = new PInput(null, S.PingHost, 0, 0, 100, 36, false); host.Cue = "Server for network latency"; host.Box.LostFocus += delegate { string v = host.Text.Trim(); if (v.Length > 0 && v != S.PingHost) { S.PingHost = v; Changed(); } };
        c.Add(20, LookUi.Note("Custom: seconds between readings"), LookUi.Note("Network latency: server to ask, every 10 seconds")); c.Add(38, every, host);
        c.Add(36, LookUi.Note("Efficient reads every 5 seconds, Normal every 2, Detailed every second. Nothing is read while a game or fullscreen app is in front, or while the taskbar is hidden. Readings stay in memory (the last 150) and are never written to disk."));
        c = Flow.Card("CPU sensor and speed test"); sensor = LookUi.Note(""); pawn = Shell.Button("Turn on CPU temperature", true, delegate { TrayHost.CpuTempSetup(); Sensor(); }); speed = Shell.Button("Speed test", false, delegate { TrayHost.SpeedTest(); }); c.Add(34, sensor); c.Add(38, pawn, speed);
        c = Flow.Card("Layout file"); c.Add(38, Shell.Button("Import", false, delegate { Import(true, Build); }), Shell.Button("Export", false, delegate { Export(true); }), Shell.Button("Restore defaults", false, delegate { bool on = S.SensorsOn; Replace(new TraySettings(), true); S.SensorsOn = on; Build(); Changed(); Say("System Monitor is back to its defaults."); }));
        c.Add(34, LookUi.Note("The readings and their drawing are based on TraySense 1.2 by DMTWEAKS (AGPL-3.0), github.com/DMTWEAKS/traysense."));
        Sensor(); Finish();
    }
    void Sensor()
    {
        sensor.Text = Ts.pioState == 1 ? (Ts.Ok[Ts.CPUT] ? "The CPU sensor works: " + Ts.Text(Ts.CPUT, Ts.Val[Ts.CPUT], S.Fahrenheit) + "." : "The CPU sensor is ready.") : Ts.pioState == 6 ? "This processor has no sensor CuteTool can read."
            : Ts.pioState == 0 ? "The CPU sensor is looked for when System Monitor is on." : "The CPU sensor needs PawnIO, a small signed driver. It is optional: without it, Windows' own value is used where there is one.";
        pawn.Enabled = Ts.pioState != 1 && Ts.pioState != 6; speed.Enabled = !Ts.StRunning; speed.Text = Ts.StRunning ? "Testing..." : Ts.StDown > 0 ? "Speed test  (\u2193 " + TrayHost.Speed(Ts.StDown) + ")" : "Speed test";
    }
    protected override void After() { if (list != null) list.Invalidate(); }
}

class NowPlayingPage : WidgetPage
{
    Label now; readonly NowDraw.Zones z = new NowDraw.Zones(); DarkCombo app; List<string> ids = new List<string>(); bool fill;
    public NowPlayingPage()
    {
        S = TrayHost.S ?? new TraySettings(); Build(); MediaSession.Changed += Later; NowArt.Ready += Later; Disposed += delegate { MediaSession.Changed -= Later; NowArt.Ready -= Later; };
    }
    void Later() { Post(delegate { Pv.Invalidate(); Apps(); }); }
    static NowState Example() { NowState n = new NowState(); n.Id = "example"; n.App = "Spotify"; n.Title = "Butterfly Lanterns"; n.Artist = "Example artist"; n.Status = "Playing"; n.Prev = n.Next = n.Toggle = n.Seek = true; n.Length = 214; n.Position = 83; n.Rate = 0; return n; }
    Bitmap Picture(bool lt) { NowState n = MediaSession.Shown() ?? Example(); float k = Shell.K, over; int l = S.MediaLayout == 0 ? 2 : S.MediaLayout - 1; return NowDraw.Bar(n, NowArt.Get(n.ArtKey), (int)(NowDraw.WidthOf(l) * k), (int)(48 * k), k, l, S, 0, 0, false, z, out over); }
    void Build()
    {
        Flow.Clear(); Pv = new BarPreview(); Pv.Draw = Picture;
        FlowCard c = Flow.Card("Preview"); c.Hint = "dark and light taskbar"; c.Add(116, Pv); now = LookUi.Note(""); c.Add(20, now);
        c.Add(52, Switch("Show on the taskbar", "Appears when something plays", delegate { return S.MediaOn; }, delegate(bool v) { S.MediaOn = v; })); Say("Changes are used and saved at once."); c.Add(20, Status);
        c = Flow.Card("Look"); c.Add(40, Choice("Layout", new string[] { "Automatic", "Minimal", "Compact", "Expanded" }, S.MediaLayout, delegate(int i) { S.MediaLayout = i; }));
        c.Add(52, Switch("Cover", "The album picture", delegate { return S.MediaArt; }, delegate(bool v) { S.MediaArt = v; }), Switch("Artist", "A second line under the title", delegate { return S.MediaArtist; }, delegate(bool v) { S.MediaArtist = v; }));
        c.Add(52, Switch("Progress", "A thin line; redraws once a second", delegate { return S.MediaProgress; }, delegate(bool v) { S.MediaProgress = v; }), Switch("App name", "Next to the artist, in the Expanded layout", delegate { return S.MediaSource; }, delegate(bool v) { S.MediaSource = v; }));
        c.Add(52, Switch("Slide long titles", "While the mouse rests on them", delegate { return S.MediaScroll; }, delegate(bool v) { S.MediaScroll = v; }));
        c = Flow.Card("Place"); c.Add(40, Choice("Side", new string[] { "Most room", "Left of apps", "Right of apps" }, S.MediaZone, delegate(int i) { S.MediaZone = i; })); c.Add(40, Choice("In that space", new string[] { "Centred", "Left", "Right" }, S.MediaPlace, delegate(int i) { S.MediaPlace = i; })); c.Add(40, Choice("Taskbars", new string[] { "Main", "All", "Others" }, S.MediaShowOn, delegate(int i) { S.MediaShowOn = i; }));
        c.Add(20, LookUi.Note("It only uses free space: it gets smaller, then hides, before it covers anything."));
        c = Flow.Card("Which app"); app = new DarkCombo(); app.SelectedIndexChanged += delegate { if (fill || app.SelectedIndex < 0) return; S.MediaPin = ids[app.SelectedIndex]; Changed(); Later(); }; c.Add(36, app); c.Add(40, Choice("When paused", new string[] { "Hide in a minute", "Hide now", "Keep" }, S.MediaHide, delegate(int i) { S.MediaHide = i; }));
        c.Add(34, LookUi.Note("Automatic shows the app the media keys control. Discord Status always follows Spotify, whatever is chosen here."));
        c = Flow.Card("Layout file"); c.Add(38, Shell.Button("Import", false, delegate { Import(false, Build); }), Shell.Button("Export", false, delegate { Export(false); }), Shell.Button("Restore defaults", false, delegate { bool on = S.MediaOn; Replace(new TraySettings(), false); S.MediaOn = on; Build(); Changed(); Say("Now Playing is back to its defaults."); }));
        Apps(); Finish();
    }
    void Apps()
    {
        fill = true; ids.Clear(); app.Items.Clear(); ids.Add(""); app.Items.Add("Automatic"); foreach (NowState n in MediaSession.All()) if (!ids.Contains(n.Id)) { ids.Add(n.Id); app.Items.Add(n.App); }
        if (S.MediaPin.Length > 0 && !ids.Contains(S.MediaPin)) { ids.Add(S.MediaPin); app.Items.Add(NowState.AppName(S.MediaPin) + " (closed)"); } app.SelectedIndex = -1; app.SelectedIndex = Math.Max(0, ids.IndexOf(S.MediaPin)); fill = false;
        NowState s = MediaSession.Shown(); now.Text = s != null ? s.App + (s.Playing ? " is playing now." : " is paused.") : MediaSession.Status.StartsWith("Windows media") ? "Windows does not offer media sessions on this PC." : "Nothing is playing. The preview shows an example.";
    }
}
