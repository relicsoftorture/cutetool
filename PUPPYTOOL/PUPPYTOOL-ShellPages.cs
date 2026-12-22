// PUPPYTOOL-ShellPages.cs - CuteShell inside CuteTool (C# 5): keeping it running, and its pages.
//   ShellGuard     - starts the agent and its elevated helper again when they stop. Windows reports the end of a process, so nothing is polled.
//   ShellOps       - repair, report, recovery, Explorer restart.
//   ShellPage, StartPage, TaskbarLookPage, ExplorerPage - settings, all in the same session as the other appearance pages (one Apply, one Undo).
//   AppThemesPage  - one row per app: what CuteShell really reached in its windows, and its own colours.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class ShellGuard
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static volatile bool Hold;          // an update is replacing the files
    public static string State = "";           // for the CuteShell page
    public static Action<string> Tell;         // a message for the user
    static readonly object gate = new object(); static readonly Dictionary<string, Process> watched = new Dictionary<string, Process>(); static readonly Dictionary<string, List<DateTime>> ends = new Dictionary<string, List<DateTime>>();
    /// Pause before the next start after n ends in ten minutes; -1 = give up (something is wrong that a restart does not fix).
    public static int Pause(int n) { int[] w = { 300, 1000, 3000, 10000, 30000 }; return n < 1 ? 0 : n > w.Length ? -1 : w[n - 1]; }
    static int Pid(string cls) { uint p = 0; try { IntPtr h = FindWindowW(cls, null); if (h != IntPtr.Zero) GetWindowThreadProcessId(h, out p); } catch { } return (int)p; }
    public static bool Running(string cls) { return Pid(cls) != 0; }
    /// Watch the process behind a window class; start() is called when it ends.
    public static void Watch(string cls, Action start)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            int pid = 0; for (int i = 0; i < 60 && pid == 0 && !Hold; i++) { pid = Pid(cls); if (pid == 0) Thread.Sleep(250); }
            if (Hold) return; if (pid == 0) { Ended(cls, start, "did not start"); return; }
            try
            {
                Process p = Process.GetProcessById(pid);
                lock (gate) { Process o; if (watched.TryGetValue(cls, out o)) { if (o.Id == pid && !o.HasExited) { p.Dispose(); return; } o.Dispose(); } watched[cls] = p; }
                p.EnableRaisingEvents = true; p.Exited += delegate { string code = "?"; try { code = p.ExitCode.ToString("X"); } catch { } Ended(cls, start, "ended (code " + code + ")"); };
                if (p.HasExited) Ended(cls, start, "ended"); else State = "";
            }
            catch (Exception e) { Log.W("CuteShell guard: " + e.Message); }
        });
    }
    static readonly HashSet<string> busy = new HashSet<string>();
    static void Ended(string cls, Action start, string why)
    {
        lock (gate) { if (!busy.Add(cls)) return; }
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (Hold) return; Thread.Sleep(300);
                if (Running(cls)) { Watch(cls, start); return; }     // recovery or the user started a new one already
                int n; lock (gate) { List<DateTime> l; if (!ends.TryGetValue(cls, out l)) ends[cls] = l = new List<DateTime>(); l.Add(DateTime.Now); l.RemoveAll(delegate(DateTime t) { return (DateTime.Now - t).TotalMinutes > 10; }); n = l.Count; }
                int wait = Pause(n); string who = cls == "CuteShellAgent" ? "CuteShell" : "CuteShell helper"; Log.W(who + " " + why + (wait < 0 ? " - not started again" : " - starting again"));
                if (wait < 0) { State = who + " stopped " + n + " times in 10 minutes and is not started again. Windows' own Start has the Windows key now."; if (Tell != null) Tell(State + " CuteTool > CuteShell has a report."); return; }
                Thread.Sleep(wait); if (!Hold && !Running(cls)) start();
            }
            finally { lock (gate) busy.Remove(cls); }
            if (!Hold && Pause(1) >= 0) { int k; lock (gate) { List<DateTime> l; k = ends.TryGetValue(cls, out l) ? l.Count : 0; } if (Pause(k) >= 0) Watch(cls, start); }
        });
    }
    public static void Forget() { lock (gate) ends.Clear(); State = ""; }
}

static class ShellOps
{
    /// Restart Explorer and open the folders again that were open.
    public static void RestartExplorer()
    {
        if (Look.Busy) return; Look.Busy = true; Look.Status = "Restarting Explorer\u2026"; Look.Touch();
        Thread t = new Thread(delegate()
        {
            int c; string r; List<string> open = ExplorerFolders.Capture(); r = CuteIni.Run("apply --restart-explorer", 90, out c); ExplorerFolders.Reopen(open);
            Look.Done(delegate { Look.Busy = false; Look.Failed = c != 0 && c != 2; if (!Look.Failed) Look.NeedsExplorer = false; Look.Status = Look.Failed ? r : "Explorer was restarted."; Look.Touch(); });
        });
        t.IsBackground = true; t.Start();
    }
    public static void Background(string say, string args, int seconds, Action<int, string> done)
    {
        if (Look.Busy) return; Look.Busy = true; Look.Failed = false; Look.Status = say; Look.Touch();
        Thread t = new Thread(delegate() { int c; string r = CuteIni.Run(args, seconds, out c); Look.Done(delegate { Look.Busy = false; Look.Failed = c != 0; done(c, r); Look.Touch(); }); }); t.IsBackground = true; t.Start();
    }
    /// The report with what only CuteTool knows: crash entries from the Windows event log.
    public static string Report()
    {
        int c; StringBuilder sb = new StringBuilder(); sb.Append(CuteIni.Run("diag", 30, out c)); sb.Append("\r\n\r\n== Crashes in the last 14 days (Windows event log)\r\n");
        try
        {
            string q = "*[System[(EventID=1000 or EventID=1002) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]"; int n = 0;
            using (System.Diagnostics.Eventing.Reader.EventLogReader r = new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery("Application", System.Diagnostics.Eventing.Reader.PathType.LogName, q) { ReverseDirection = true }))
                for (System.Diagnostics.Eventing.Reader.EventRecord e = r.ReadEvent(); e != null && n < 20; e = r.ReadEvent()) using (e)
                { string all = ""; foreach (System.Diagnostics.Eventing.Reader.EventProperty p in e.Properties) all += p.Value + " | "; string l = all.ToLowerInvariant(); if (!l.Contains("cuteshell") && !l.Contains("explorer.exe") && !l.Contains("startmenuexperiencehost") && !l.Contains("shellexperiencehost")) continue; n++; sb.Append(e.TimeCreated + "  " + (all.Length > 220 ? all.Substring(0, 220) : all) + "\r\n"); }
            if (n == 0) sb.Append("none for CuteShell, Explorer or Windows' Start\r\n");
        }
        catch (Exception e) { sb.Append("not readable: " + e.Message + "\r\n"); }
        return sb.ToString();
    }
}

abstract class ShellSettingsPage : AppearanceHost
{
    protected static SegRow Seg(string text, string key, string values, string names) { return new SegRow(text, key, values.Split(','), names.Split(',')); }
    protected static VButton Sw(string text, string sub, string key) { return LookUi.Switch(text, sub, key); }
    protected static Label Note(string t) { return LookUi.Note(t); }
    protected static VButton Btn(string t, EventHandler h) { return Shell.Button(t, false, h); }
}

// ---------------------------------------------------------------- CuteShell: is it healthy, and what to do when it is not
class ShellPage : ShellSettingsPage
{
    readonly Action<string> go; readonly Label start, agent, helper; readonly VButton repair; readonly Label note;
    public ShellPage(Action<string> open)
    {
        go = open; FlowCard c = Flow.Card("Status"); start = Note("Checking\u2026"); agent = Note(""); helper = Note(""); c.Add(20, agent).Add(34, helper).Add(34, start);
        repair = Shell.Button("Repair Windows Start", true, delegate { ShellOps.Background("Repairing Windows' own Start\u2026", "repair-start", 150, delegate(int k, string r) { Look.Status = r; Check(); }); }); repair.Enabled = false;
        c.Add(38, repair, Btn("Restart CuteShell", delegate { ShellGuard.Forget(); ShellOps.Background("Restarting CuteShell\u2026", "recover", 30, delegate(int k, string r) { Look.Status = k == 0 ? "CuteShell runs again." : r; Check(); }); }), Btn("Save a report", delegate { Save(); }));
        note = Note("If the Windows key or the Start button ever does nothing, press Ctrl+Alt+F12: CuteShell restarts, and if it cannot, Windows gets its own Start back."); c.Add(34, note);
        c = Flow.Card("Parts"); c.Add(52, Sw("CuteShell Start", "The Windows key and Start button open it", "start.enabled"), Sw("Run box", "CuteShell's own window for Win+R", "system.run_box")); c.Add(52, Sw("App colours", "Title bars and borders of every app", "theme.windows"), Sw("Clear line above the taskbar", "Hides Windows' thin line", "taskbar.hide_line"));
        c = Flow.Card("Settings"); c.Add(50, Tile("Start Menu", "Pinned apps, search, behaviour", delegate { go("startmenu"); }), Tile("Taskbar", "Look, position, buttons", delegate { go("taskbar-look"); })); c.Add(50, Tile("Explorer", "Right-click menu, folders, sidebar", delegate { go("explorer"); }), Tile("App Themes", "Colours for each app", delegate { go("appthemes"); }));
        c = Flow.Card("Start over"); c.Add(38, Btn("Restart Explorer", delegate { ShellOps.RestartExplorer(); }), Btn("Undo all CuteShell changes", delegate { Undo(); }));
        c.Add(34, Note("Undo puts every Windows setting CuteShell changed back to what it was before, and removes the taskbar look. Explorer restarts."));
        Flow.Relayout(); Check(); VisibleChanged += delegate { if (Visible) Check(); };
    }
    void Check()
    {
        agent.Text = CuteIni.Missing ? "CuteShell is not installed yet. CuteTool downloads it after an update." : ShellGuard.Running("CuteShellAgent") ? "CuteShell is running." : ShellGuard.State.Length > 0 ? ShellGuard.State : "CuteShell is not running."; agent.ForeColor = ShellGuard.Running("CuteShellAgent") ? Theme.Good : Theme.Bad;
        helper.Text = ShellGuard.Running("CuteShellThemer") ? "The helper for administrator windows is running." : "The helper for administrator windows is not running: the Windows key opens Windows' own Start while such a window is in front.";
        Thread t = new Thread(delegate()
        {
            int c; string s = CuteIni.Run("status", 30, out c), l = ""; foreach (string x in s.Split('\n')) if (x.StartsWith("Windows' own Start: ")) l = x.Substring(20).Trim();
            Look.Done(delegate { if (IsDisposed) return; bool miss = l.StartsWith("not registered"); repair.Enabled = miss; start.ForeColor = miss || l.StartsWith("removed") ? Theme.Warn : Theme.Muted;
                start.Text = l.Length == 0 ? "" : l == "installed" ? "Windows' own Start is installed, so it can take over when CuteShell is off." : miss ? "Windows' own Start is not registered. This is what causes its \"Critical Error\" message. Repair registers it again." : l.StartsWith("removed") ? "Windows' own Start was removed from this PC. If it is ever opened, Windows shows a \"Critical Error\". Keep CuteShell Start on; a repair install of Windows brings it back." : l; });
        }); t.IsBackground = true; t.Start();
    }
    void Save()
    {
        using (SaveFileDialog d = new SaveFileDialog())
        {
            d.Filter = "Text|*.txt"; d.FileName = "CuteShell report.txt"; if (d.ShowDialog(FindForm()) != DialogResult.OK) return; string f = d.FileName; Look.Status = "Writing the report\u2026"; Look.Touch();
            Thread t = new Thread(delegate() { string e = ""; try { File.WriteAllText(f, ShellOps.Report()); } catch (Exception x) { e = x.Message; } Look.Done(delegate { Look.Failed = e.Length > 0; Look.Status = e.Length > 0 ? "The report was not saved: " + e : "Report saved. It holds settings, states and log lines, no personal files."; Look.Touch(); }); }); t.IsBackground = true; t.Start();
        }
    }
    void Undo()
    {
        if (MessageBox.Show(FindForm(), "Put every Windows setting CuteShell changed back the way it was, and remove the taskbar look?" + Environment.NewLine + Environment.NewLine + "Explorer restarts; open folders are opened again.", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        List<string> open = null; Look.Status = ""; ThreadPool.QueueUserWorkItem(delegate { open = ExplorerFolders.Capture(); Look.Done(delegate { ShellOps.Background("Undoing everything\u2026", "restore --hard", 120, delegate(int c, string r) { if (open != null) ThreadPool.QueueUserWorkItem(delegate { ExplorerFolders.Reopen(open); }); Look.NeedsExplorer = false; Look.Status = c == 0 ? "Everything is back to Windows' settings." : r; Check(); }); }); });
    }
}

// ---------------------------------------------------------------- Start Menu
sealed class PinEntry { public string Name = "", Target = "", Args = "", Folder = ""; }
/// The pinned apps as a list: drag to order, one row per app, folders by name. No settings file to edit.
class PinEditor : Panel
{
    readonly RowList list; readonly PInput name, target, folder; readonly VButton add, addFile, web, remove, up, down; List<PinEntry> pins = new List<PinEntry>(); bool filling, writing; readonly Label hint;
    static readonly Dictionary<string, Image> icons = new Dictionary<string, Image>();
    public PinEditor()
    {
        BackColor = Theme.Card; list = new RowList(new string[] { "Name", "Folder in Start", "Opens" }, new int[] { 0, 170, 280 }); list.EmptyText = "Nothing is pinned. Add an app or a file."; list.Sortable = true;
        name = Box("Name"); target = Box("Program, file, folder or web address"); folder = Box("Folder (empty = none)"); hint = LookUi.Note("");
        add = Shell.Button("Add app\u2026", true, delegate { PickApp(); }); addFile = Shell.Button("Add file\u2026", false, delegate { PickFile(); }); web = Shell.Button("Add address", false, delegate { PinEntry p = new PinEntry(); p.Name = "New"; p.Target = "https://"; pins.Add(p); Store(pins.Count - 1); target.Box.Focus(); });
        up = Shell.Button("Up", false, delegate { Shift(-1); }); down = Shell.Button("Down", false, delegate { Shift(1); }); remove = Shell.Button("Remove", false, delegate { int i = list.SelectedIndex; if (i >= 0 && i < pins.Count) { pins.RemoveAt(i); Store(Math.Min(i, pins.Count - 1)); } });
        foreach (Control c in new Control[] { list, name, target, folder, hint, add, addFile, web, remove, up, down }) Controls.Add(c);
        list.SelectionChanged += delegate { Show_(); }; list.Moved += delegate(int from, int to) { PinEntry p = pins[from]; pins.RemoveAt(from); pins.Insert(to, p); Store(to); };
        foreach (PInput b in new PInput[] { name, target, folder }) b.Box.TextChanged += delegate { if (filling) return; int i = list.SelectedIndex; if (i < 0 || i >= pins.Count) return; pins[i].Name = name.Text.Trim(); if (target.Text.Trim() != pins[i].Target) { pins[i].Target = target.Text.Trim(); pins[i].Args = ""; } pins[i].Folder = folder.Text.Trim(); Store(-2); };
        Look.Changed += OnLook; Disposed += delegate { Look.Changed -= OnLook; }; Load_();
    }
    static PInput Box(string cue) { PInput p = new PInput(null, "", 0, 0, 100, 36, false); p.Cue = cue; return p; }
    void OnLook(object s, EventArgs e) { if (!writing) Load_(); }
    public static List<PinEntry> Parse(string v)
    {
        List<PinEntry> l = new List<PinEntry>(); foreach (string e in (v ?? "").Split(';')) { string[] p = e.Split('|'); if (p.Length < 2 || p[0].Trim().Length == 0 || p[1].Trim().Length == 0) continue; PinEntry n = new PinEntry(); n.Name = p[0].Trim(); n.Target = p[1].Trim(); n.Args = p.Length > 2 ? p[2].Trim() : ""; n.Folder = p.Length > 3 ? p[3].Trim() : ""; l.Add(n); } return l;
    }
    static string Clean(string s) { return (s ?? "").Replace(';', ' ').Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }
    public static string Join(List<PinEntry> l)
    {
        List<string> o = new List<string>(); foreach (PinEntry p in l) { if (Clean(p.Name).Length == 0 || Clean(p.Target).Length == 0) continue; string s = Clean(p.Name) + " | " + Clean(p.Target); if (Clean(p.Args).Length > 0 || Clean(p.Folder).Length > 0) s += " | " + Clean(p.Args); if (Clean(p.Folder).Length > 0) s += " | " + Clean(p.Folder); o.Add(s); } return string.Join(" ; ", o.ToArray());
    }
    void Load_() { string v = Look.Get("start.pinned", ""); if (v == Join(pins) && list.Items.Count == pins.Count) return; int i = list.SelectedIndex; pins = Parse(v); Fill(i); }
    void Fill(int select)
    {
        filling = true; List<RowItem> r = new List<RowItem>(); foreach (PinEntry p in pins) { RowItem i = new RowItem(p, p.Name, p.Folder, Shown(p)); i.Icon = IconOf(p.Target); r.Add(i); } list.SetItems(r); filling = false;
        list.SelectedIndex = Math.Min(select, pins.Count - 1); Show_(); hint.Text = pins.Count == 0 ? "" : pins.Count + (pins.Count == 1 ? " app" : " apps") + ". You can also drag them in the Start menu itself, and drop one on another to make a folder.";
    }
    static string Shown(PinEntry p) { return p.Target.StartsWith("shell:AppsFolder") ? "Installed app" : p.Target.StartsWith("ms-settings:") ? "Windows setting" : p.Target; }
    static Image IconOf(string t)
    {
        string f = Environment.ExpandEnvironmentVariables(t); Image i; if (icons.TryGetValue(f, out i)) return i; if (icons.Count > 200) icons.Clear();
        try { if (File.Exists(f)) using (Icon ic = Icon.ExtractAssociatedIcon(f)) i = ic.ToBitmap(); } catch { } icons[f] = i; return i;
    }
    void Store(int select) { writing = true; Look.Set("start.pinned", Join(pins)); writing = false; if (select == -2) { int i = list.SelectedIndex; if (i >= 0 && i < list.Items.Count) { list.Items[i].Cells[0] = pins[i].Name; list.Items[i].Cells[1] = pins[i].Folder; list.Items[i].Cells[2] = Shown(pins[i]); list.Invalidate(); } } else Fill(select); }
    void Shift(int d) { int i = list.SelectedIndex, j = i + d; if (i < 0 || j < 0 || j >= pins.Count) return; PinEntry p = pins[i]; pins.RemoveAt(i); pins.Insert(j, p); Store(j); }
    void Show_() { if (filling) return; filling = true; int i = list.SelectedIndex; bool on = i >= 0 && i < pins.Count; name.Text = on ? pins[i].Name : ""; target.Text = on ? pins[i].Target : ""; folder.Text = on ? pins[i].Folder : ""; foreach (Control c in new Control[] { name, target, folder, remove, up, down }) c.Enabled = on; filling = false; }
    void PickFile() { string[] f = ToolPage.PickFiles("Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd;*.url;*.msc|All files|*.*"); foreach (string x in f) { PinEntry p = new PinEntry(); p.Name = Path.GetFileNameWithoutExtension(x); p.Target = x; pins.Add(p); } if (f.Length > 0) Store(pins.Count - 1); }
    void PickApp() { using (AppPicker d = new AppPicker()) if (d.ShowDialog(FindForm()) == DialogResult.OK && d.Result != null) { pins.Add(d.Result); Store(pins.Count - 1); } }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e); if (list == null) return; int g = Shell.S(8), h = Shell.S(36), w = Width, y = Height - h; int bw = (w - 5 * g) / 6, x = 0; foreach (Control c in new Control[] { add, addFile, web, up, down, remove }) { c.SetBounds(x, y, bw, h); x += bw + g; }
        y -= h + g; int t = (w - 2 * g) / 3; name.SetBounds(0, y, t, h); folder.SetBounds(t + g, y, t, h); target.SetBounds(2 * (t + g), y, w - 2 * (t + g), h); y -= Shell.S(24); hint.SetBounds(0, y, w, Shell.S(20)); list.SetBounds(0, 0, w, Math.Max(40, y - g));
    }
}
/// Every installed app, with search. The same list Windows' own Start uses.
class AppPicker : PWindow
{
    public PinEntry Result; readonly RowList list; readonly PInput q; List<PinEntry> all = new List<PinEntry>();
    public AppPicker() : base("Add app", "Choose an installed app", 560, 560, true)
    {
        q = new PInput(this, "", 20, 86, 520, 36, false); q.Cue = "Search"; list = new RowList(new string[] { "App" }, new int[] { 0 }); list.SetBounds(20, 130, 520, 370); list.EmptyText = "Reading your apps\u2026"; Controls.Add(list);
        VButton ok = Ui.Button(this, "Add", 420, 512, 120, 36, true, delegate { Take(); }), no = Ui.Button(this, "Cancel", 292, 512, 120, 36, false, delegate { DialogResult = DialogResult.Cancel; Close(); });
        list.RowActivated += delegate { Take(); }; q.Box.TextChanged += delegate { Fill(); }; Finish(); Shown += delegate { q.Box.Focus(); Thread t = new Thread(delegate() { List<PinEntry> l = Installed(); try { BeginInvoke((MethodInvoker)delegate { all = l; list.EmptyText = "No app matches."; Fill(); }); } catch { } }); t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); };
    }
    void Fill() { string s = q.Text.Trim().ToLowerInvariant(); List<RowItem> r = new List<RowItem>(); foreach (PinEntry p in all) if (s.Length == 0 || p.Name.ToLowerInvariant().Contains(s)) r.Add(new RowItem(p, p.Name)); list.SetItems(r); if (r.Count > 0) list.SelectedIndex = 0; }
    void Take() { if (list.Selected == null) return; Result = (PinEntry)list.Selected.Tag; DialogResult = DialogResult.OK; Close(); }
    public static List<PinEntry> Installed()
    {
        List<PinEntry> l = new List<PinEntry>();
        try
        {
            Type t = Type.GetTypeFromProgID("Shell.Application"); object sh = Activator.CreateInstance(t), f = t.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { "shell:AppsFolder" }), items = f.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, f, null);
            foreach (object i in (System.Collections.IEnumerable)items) { PinEntry p = new PinEntry(); p.Name = Convert.ToString(i.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, i, null)); p.Target = "shell:AppsFolder\\" + Convert.ToString(i.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, i, null)); if (p.Name.Length > 0) l.Add(p); }
        }
        catch (Exception e) { Log.W("app list: " + e.Message); }
        l.Sort(delegate(PinEntry a, PinEntry b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); }); return l;
    }
}
class StartPage : ShellSettingsPage
{
    public StartPage(Action<string> go)
    {
        FlowCard c = Flow.Card("Pinned apps"); c.Hint = "drag to order"; c.Add(420, new PinEditor());
        c = Flow.Card("Open with"); c.Add(52, Sw("CuteShell Start", "Off gives Windows its own Start back", "start.enabled"), Sw("Windows key", "Also Ctrl+Esc", "start.win_key")); c.Add(52, Sw("Start button", "On every taskbar; right-click stays Windows' menu", "start.taskbar_button"), Sw("Run box", "CuteShell's own window for Win+R", "system.run_box")); c.Add(40, Seg("Start button picture", "start.button_icon", "plum,windows", "Plum blossom,Windows logo"));
        c = Flow.Card("Search"); c.Add(52, Sw("Files and folders", "Names only, on this PC; no Windows Search needed", "start.search_files"), Sw("Windows tools and settings", "Such as cmd, services or display", "start.search_tools")); c.Add(52, Sw("Calculator", "Type 12*4 or 15% of 80", "start.calculator"), Sw("Recent apps", "What you opened from CuteShell Start", "start.recent"));
        c.Add(34, Note("File names are read once, 20 seconds after sign-in, and never while a game is in front. The list of recent apps stays on this PC."));
        c = Flow.Card("Movement"); c.Add(40, Seg("Fade in and out", "start.animation", "auto,on,off", "Automatic,On,Off")); c.Add(20, Note("Automatic follows Windows' animation setting and stays still while a game runs."));
        Flow.Relayout();
    }
}
class TaskbarLookPage : ShellSettingsPage
{
    public TaskbarLookPage(Action<string> go)
    {
        FlowCard c = Flow.Card("Preview"); c.Add(220, new PreviewDesk());
        c = Flow.Card("Look"); c.Add(40, Seg("Background", "taskbar.style", "windows,glass,clear,tint", "Windows,Glass,Clear,Colour")); c.Add(40, Seg("Strength", "taskbar.opacity", "20,35,50,75,86,100", "20%,35%,50%,75%,86%,100%")); c.Add(40, new ColorField("Colour", "taskbar.tint", false), new ColorField("Line under open apps", "taskbar.indicator", false));
        c.Add(40, Seg("Shape", "taskbar.shape", "full,floating", "Full width,Floating")); c.Add(52, Sw("Hide the thin line on top", "Windows draws it above every taskbar", "taskbar.hide_line")); c.Add(20, Note("Glass, colour and shape need the Windows 11 taskbar. On other taskbars they are skipped, the rest still works."));
        c = Flow.Card("Layout"); c.Add(40, Seg("Buttons", "taskbar.alignment", "keep,left,center", "Keep,Left,Centred")); c.Add(40, Seg("App names", "taskbar.labels", "keep,combine,when_full,never", "Keep,Icons only,Until full,Always")); c.Add(40, Seg("Hide when not used", "taskbar.autohide", "keep,on,off", "Keep,On,Off")); c.Add(40, Seg("Other monitors", "taskbar.multimon", "keep,off,all,main_and_open,open", "Keep,Off,All apps,Main + open,Where open"));
        c = Flow.Card("Buttons"); c.Add(40, Seg("Search", "taskbar.search", "keep,hidden,icon,box", "Keep,Hidden,Icon,Box")); c.Add(40, Seg("Task View", "taskbar.taskview", "keep,on,off", "Keep,On,Off")); c.Add(20, Note("Keep leaves Windows' own setting alone."));
        c = Flow.Card("More"); c.Add(50, Tile("Clock", "Seconds, date and time format, size", delegate { go("taskbar"); }), Tile("Tray Icons", "Show or hide each icon", delegate { go("trayicons"); })); c.Add(50, Tile("System Monitor", "Sensors on the taskbar", delegate { go("monitor"); }), Tile("Now Playing", "Music on the taskbar", delegate { go("nowplaying"); }));
        c.Add(38, Btn("Restore defaults", delegate { string[] kv = { "taskbar.style", "tint", "taskbar.tint", "#160F11", "taskbar.opacity", "86", "taskbar.hide_line", "1", "taskbar.shape", "full", "taskbar.indicator", "keep", "taskbar.alignment", "keep", "taskbar.labels", "keep", "taskbar.autohide", "keep", "taskbar.multimon", "keep", "taskbar.search", "keep", "taskbar.taskview", "keep" }; for (int i = 0; i < kv.Length; i += 2) Look.Set(kv[i], kv[i + 1]); }));
        c.Add(34, Note("Moving the taskbar to another edge and changing icon spacing are not offered: Windows 11 fixes both inside Explorer.")); Flow.Relayout();
    }
}
class ExplorerPage : ShellSettingsPage
{
    public ExplorerPage(Action<string> go)
    {
        FlowCard c = Flow.Card("Windows Explorer"); c.Add(40, Seg("Right-click menu", "explorer.context_menu", "keep,classic,modern", "Keep,Classic,Windows 11")); c.Add(40, Seg("Opens with", "explorer.launch_to", "keep,thispc,home", "Keep,This PC,Home")); c.Add(40, Seg("File name endings", "explorer.extensions", "keep,show,hide", "Keep,Show,Hide")); c.Add(40, Seg("Hidden files", "explorer.hidden_files", "keep,show,hide", "Keep,Show,Hide"));
        c.Add(40, Seg("Tight rows", "explorer.compact", "keep,on,off", "Keep,On,Off")); c.Add(40, Seg("Full path in the title", "explorer.full_path_title", "keep,on,off", "Keep,On,Off"));
        c = Flow.Card("Sidebar"); c.Add(40, Seg("Home", "explorer.home", "keep,show,hide", "Keep,Show,Hide")); c.Add(40, Seg("Gallery", "explorer.gallery", "keep,show,hide", "Keep,Show,Hide")); c.Add(52, Sw("Colour the folder tree", "Explorer's left side", "theme.explorer_bg")); c.Add(40, new ColorField("Folder tree colour", "theme.explorer_bg_color", false)); c.Add(20, Note("The right-click menu and the sidebar change after Explorer restarts. A button for it appears below."));
        c = Flow.Card("More"); c.Add(50, Tile("Folder Views", "One view for every folder", delegate { go("folders"); }), Tile("Context Menu", "Extra right-click entries", delegate { go("context"); })); Flow.Relayout();
    }
}

// ---------------------------------------------------------------- App Themes
sealed class AppWin { public string Exe, Cls; public int Pid; public string Handle; public bool Own; public string[] St = new string[6]; public int Panes, Refused; }
sealed class AppRow { public string Exe = "", Name = "", Path = ""; public bool Open; public List<AppWin> Wins = new List<AppWin>(); public Image Icon; }
static class ThemeCover
{
    public const string Full = "Full theme", Frame = "Window frame", Partial = "Partial theme", None = "Unsupported", Out = "Excluded", Closed = "Not open";
    static readonly string[] Names = { "dark", "caption", "border", "text", "corner", "backdrop" };
    /// The report of `cuteshell themes` (agent and elevated helper). The same window can be in both: the better result of each value counts.
    public static List<AppWin> Parse(string report, List<string> never)
    {
        Dictionary<string, AppWin> d = new Dictionary<string, AppWin>(); List<AppWin> o = new List<AppWin>();
        foreach (string raw in (report ?? "").Split('\n'))
        {
            string[] c = raw.TrimEnd('\r').Split('\t'); if (c[0].StartsWith("on=")) { foreach (string x in c) if (x.StartsWith("never=") && never != null && never.Count == 0) never.AddRange(x.Substring(6).Split(',')); continue; } if (c.Length < 8) continue;
            AppWin w = new AppWin(); w.Exe = c[0]; int.TryParse(c[1], out w.Pid); w.Handle = c[2]; w.Cls = c[3]; w.Own = c[4] == "own"; int.TryParse(c[6], out w.Panes); int.TryParse(c[7], out w.Refused);
            foreach (string kv in c[5].Split(',')) { int e = kv.IndexOf('='), i = e > 0 ? Array.IndexOf(Names, kv.Substring(0, e)) : -1; if (i >= 0) w.St[i] = kv.Substring(e + 1); }
            AppWin p; if (d.TryGetValue(w.Handle, out p)) { for (int i = 0; i < 6; i++) if (w.St[i] == "ok" || p.St[i] == null) p.St[i] = w.St[i]; if (w.Panes > p.Panes) { p.Panes = w.Panes; p.Refused = w.Refused; } } else { d[w.Handle] = w; o.Add(w); }
        }
        return o;
    }
    public static bool Never(string exe, List<string> never) { foreach (string n in never) if (n.Length > 0 && exe.StartsWith(n)) return true; return false; }
    public static string Badge(AppRow a, bool excluded, bool never, bool on)
    {
        if (never || excluded) return Out; if (!a.Open) return Closed; if (!on) return "Off"; if (a.Wins.Count == 0) return None; int full = 0, frame = 0, part = 0, none = 0;
        foreach (AppWin w in a.Wins)
        {
            int ok = 0; for (int i = 1; i <= 3; i++) if (w.St[i] == "ok") ok++; if (ok == 0) none++; else if (ok < 3 || w.Own || w.Refused > 0) part++; else if (w.Panes > 0) full++; else frame++;
        }
        if (none == a.Wins.Count) return None; if (part > 0 || none > 0) return Partial; return frame > 0 ? Frame : Full;
    }
    public static string Explain(string b, AppRow a, bool never)
    {
        switch (b)
        {
            case Full: return "Title bar, border and the lists and trees inside have the CuteOS colours."; case Frame: return "Title bar and border are coloured. The contents keep the app's own colours."; case Partial: return a.Wins.Count > 0 && a.Wins[0].Own ? "This app draws its own title bar, so only the border and corners can be changed." : "Windows accepted some of the colours for this app, but not all.";
            case None: return "This app has no window frame that Windows lets others colour."; case Out: return never ? "Games, launchers and anti-cheat programs are never touched." : "You excluded this app. It keeps Windows' own look."; case Closed: return "Open the app to see what can be coloured. Rules you set here are used from its first window on."; default: return "App colours are switched off.";
        }
    }
}
/// A small window in the colours the chosen app will get.
class AppPreview : Control
{
    public string Title = ""; public Color Cap, Bor, Txt; public int Corner; public bool Off;
    public AppPreview() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); BackColor = Theme.Card; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card); float k = Shell.K, rad = Corner == 3 ? 0.5f : Corner == 2 ? 4 * k : 8 * k; RectangleF r = new RectangleF(2 * k, 2 * k, Width - 5 * k, Height - 5 * k);
        using (GraphicsPath p = Theme.Round(r, rad))
        {
            using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillPath(b, p); GraphicsState s = g.Save(); g.SetClip(p); using (SolidBrush b = new SolidBrush(Cap)) g.FillRectangle(b, r.X, r.Y, r.Width, 30 * k); g.Restore(s); using (Pen q = new Pen(Bor, 1.4f * k)) g.DrawPath(q, p);
            using (SolidBrush b = new SolidBrush(Txt)) using (Font f = Ui.Reg(9f)) using (StringFormat sf = new StringFormat()) { sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap; g.DrawString(Title, f, b, new RectangleF(r.X + 10 * k, r.Y, r.Width - 90 * k, 30 * k), sf); }
            using (Pen q = new Pen(Txt, 1.2f * k)) { float x = r.Right - 20 * k, y = r.Y + 15 * k, d = 4.5f * k; g.DrawLine(q, x - d, y - d, x + d, y + d); g.DrawLine(q, x - d, y + d, x + d, y - d); g.DrawRectangle(q, x - 30 * k, y - d, 2 * d, 2 * d); g.DrawLine(q, x - 57 * k, y, x - 48 * k, y); }
            using (SolidBrush b = new SolidBrush(Theme.Panel)) for (int i = 0; i < 3; i++) g.FillRectangle(b, r.X + 12 * k, r.Y + (44 + i * 14) * k, (r.Width - 24 * k) * (i == 2 ? 0.5f : 0.9f - i * 0.12f), 6 * k);
        }
    }
}
class AppThemesPage : AppearanceHost
{
    readonly RowList list; readonly PInput find; readonly PSeg which; readonly Label head, why; readonly AppPreview pv; readonly ColorField cCap, cBor, cTxt; readonly PSeg corner, back; readonly VButton exclude, reset; readonly List<AppRow> apps = new List<AppRow>(); readonly List<string> never = new List<string>(); bool filling, scanning, on;
    static readonly string[] Corners = { "default", "round", "small", "square" }, Backs = { "default", "none", "mica", "acrylic", "tabbed" };
    public AppThemesPage()
    {
        FlowCard c = Flow.Card("All apps"); c.Add(52, LookUi.Switch("Colour app windows", "Title bar, border and title text", "theme.windows"), LookUi.Switch("Dark title bars", "Asks Windows for light buttons on dark", "theme.dark")); c.Add(40, new ColorField("Title bar", "theme.caption", false), new ColorField("Border", "theme.border", false), new ColorField("Title text", "theme.text", false));
        c.Add(34, LookUi.Note("Done from outside with Windows' own window settings; no code goes into any app. Games, launchers and anti-cheat programs are never touched, and nothing changes while a fullscreen app is in front."));
        c = Flow.Card("Each app"); find = new PInput(null, "", 0, 0, 100, 36, false); find.Cue = "Search apps"; which = new PSeg(null, new string[] { "Open", "Changed", "All" }, 0, 0, 0, 100); c.Add(36, find, which, Shell.Button("Refresh", false, delegate { Scan(); }));
        list = new RowList(new string[] { "App", "Coverage", "Colours" }, new int[] { 0, 150, 170 }); list.EmptyText = "Reading open windows\u2026"; c.Add(300, list); find.Box.TextChanged += delegate { Fill(); }; which.Changed += delegate { if (which.Selected == 2) LoadAll(); Fill(); }; list.SelectionChanged += delegate { Pick(); };
        head = new Label(); head.Font = Ui.Semi(11f); head.ForeColor = Theme.Text; head.BackColor = Color.Transparent; why = LookUi.Note(""); c.Add(26, head); c.Add(34, why); pv = new AppPreview(); c.Add(100, pv);
        cCap = Field("Title bar", "caption"); cBor = Field("Border", "border"); cTxt = Field("Title text", "text"); c.Add(40, cCap, cBor, cTxt);
        corner = new PSeg(null, new string[] { "Default", "Round", "Small", "Square" }, 0, 0, 0, 100); back = new PSeg(null, new string[] { "Default", "None", "Mica", "Acrylic", "Tabbed" }, 0, 0, 0, 100); c.Add(18, LookUi.Note("Corners"), LookUi.Note("Background effect")); c.Add(34, corner, back);
        corner.Changed += delegate { if (!filling) Put("corner", corner.Selected == 0 ? "" : Corners[corner.Selected]); }; back.Changed += delegate { if (!filling) Put("backdrop", back.Selected == 0 ? "" : Backs[back.Selected]); };
        reset = Shell.Button("Use the colours of all apps", false, delegate { AppRow a = Cur; if (a != null) Look.Set("rules." + a.Exe, null); }); exclude = Shell.Button("Exclude this app", false, delegate { Exclude(); }); c.Add(38, reset, exclude);
        c.Add(20, LookUi.Note("A colour on Keep follows the setting for all apps. Right-click a colour to set it back to Keep."));
        c = Flow.Card("Active window"); c.Add(40, new ColorField("Border in front", "focus.active_border", true), new ColorField("Border behind", "focus.inactive_border", true)); c.Add(20, LookUi.Note("Keep uses the border colour above. None removes the border."));
        c = Flow.Card("Windows tools and consoles"); c.Add(52, LookUi.Switch("Lists and trees in Windows tools", "Registry Editor, Device Manager, Services\u2026", "theme.old_tools"), LookUi.Switch("Dark classic colours", "Window and text colours of old programs", "theme.classic_colors")); c.Add(52, LookUi.Switch("Terminal colours", "CuteOS scheme for Windows Terminal", "terminal.scheme"), LookUi.Switch("Console colours", "Console windows outside Terminal", "terminal.console_colors")); c.Add(52, LookUi.Switch("Terminal is the default", "For cmd, PowerShell and WSL", "terminal.default_terminal"), LookUi.Switch("Explorer's folder tree", "The left side of Explorer", "theme.explorer_bg"));
        c.Add(34, LookUi.Note("Menus, scroll bars and column headers of old tools stay as Windows draws them. A Terminal profile with its own colours keeps them. High contrast mode switches all of this off."));
        Look.Changed += OnLook; Look.Applied += OnApplied; Disposed += delegate { Look.Changed -= OnLook; Look.Applied -= OnApplied; }; Pick(); Flow.Relayout(); Scan();
    }
    void OnLook(object s, EventArgs e) { if (!filling) { Fill(); } }
    void OnApplied(object s, EventArgs e) { System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 1200; t.Tick += delegate { t.Stop(); t.Dispose(); if (!IsDisposed) Scan(); }; t.Start(); }
    ColorField Field(string label, string token) { ColorField f = new ColorField(label, "", token == "border"); f.Read = delegate { AppRow a = Cur; string v = a == null ? "" : Tok(Look.Get("rules." + a.Exe, ""), token); return v.Length == 0 ? "keep" : v; }; f.Write = delegate(string v) { Put(token, v == "keep" ? "" : v); }; return f; }
    public static string Tok(string spec, string name) { foreach (string t in (spec ?? "").Split(new char[] { ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)) { int eq = t.IndexOf('='); if (eq > 0 && t.Substring(0, eq).Trim().ToLowerInvariant() == name) return t.Substring(eq + 1).Trim(); } return ""; }
    /// A rule with one part changed ("" removes it). Empty when nothing is left.
    public static string With(string spec, string name, string value) { List<string> l = new List<string>(); foreach (string n in new string[] { "caption", "border", "text", "corner", "backdrop" }) { string v = n == name ? value : Tok(spec, n); if (v.Length > 0 && v != "keep" && v != "default") l.Add(n + "=" + v); } return string.Join(" ", l.ToArray()); }
    AppRow Cur { get { return list == null || list.Selected == null ? null : (AppRow)list.Selected.Tag; } }
    void Put(string token, string v) { AppRow a = Cur; if (a == null) return; string n = With(Look.Get("rules." + a.Exe, ""), token, v); Look.Set("rules." + a.Exe, n.Length == 0 ? null : n); }
    static List<string> Skips() { List<string> l = new List<string>(); foreach (string s in Look.Get("theme.skip", "").Split(';')) { string t = s.Trim().ToLowerInvariant(); if (t.EndsWith(".exe")) t = t.Substring(0, t.Length - 4); if (t.Length > 0 && t != "keep") l.Add(t); } return l; }
    void Exclude() { AppRow a = Cur; if (a == null) return; List<string> l = Skips(); if (!l.Remove(a.Exe)) l.Add(a.Exe); Look.Set("theme.skip", string.Join(";", l.ToArray())); }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l); delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h); [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid); [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c); [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int cb);
    void Scan()
    {
        if (scanning) return; scanning = true;
        Thread t = new Thread(delegate()
        {
            List<AppRow> found = new List<AppRow>(); List<string> nv = new List<string>(); bool isOn = false;
            try
            {
                int c; string rep = CuteIni.Run("themes", 20, out c); isOn = rep.Contains("on=1"); List<AppWin> w = ThemeCover.Parse(rep, nv); Dictionary<string, AppRow> by = new Dictionary<string, AppRow>();
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    int cloak; if (!IsWindowVisible(h) || GetWindowTextLengthW(h) == 0 || GetWindow(h, 4) != IntPtr.Zero || DwmGetWindowAttribute(h, 14, out cloak, 4) == 0 && cloak != 0) return true; uint pid; GetWindowThreadProcessId(h, out pid);
                    try { using (Process p = Process.GetProcessById((int)pid)) { string n = p.ProcessName.ToLowerInvariant(); if (n == "cuteshell" || by.ContainsKey(n)) return true; AppRow a = new AppRow(); a.Exe = n; a.Open = true; bool nev = ThemeCover.Never(n, nv); a.Path = nev ? "" : GameDetect.PathOf((int)pid); Name(a, p.ProcessName); by[n] = a; found.Add(a); } } catch { } return true;
                }, IntPtr.Zero);
                foreach (AppWin x in w) { AppRow a; if (by.TryGetValue(x.Exe, out a)) a.Wins.Add(x); }
            }
            catch (Exception e) { Log.W("app themes: " + e.Message); }
            Look.Done(delegate { scanning = false; if (IsDisposed) return; on = isOn; if (nv.Count > 0) { never.Clear(); never.AddRange(nv); } string keep = Cur == null ? "" : Cur.Exe; apps.RemoveAll(delegate(AppRow a) { return a.Open; }); foreach (AppRow f in found) { apps.RemoveAll(delegate(AppRow a) { return a.Exe == f.Exe; }); apps.Add(f); } list.EmptyText = CuteIni.Missing ? "CuteShell is not installed yet." : "No app matches."; Fill(keep); });
        });
        t.IsBackground = true; t.Start();
    }
    static void Name(AppRow a, string fallback)
    {
        a.Name = fallback; if (a.Exe == "explorer") { a.Name = "Explorer"; } if (a.Exe == "applicationframehost") a.Name = "Windows apps (Settings, Calculator\u2026)";
        try { if (a.Path.Length > 0 && File.Exists(a.Path)) { if (a.Name == fallback) { string d = FileVersionInfo.GetVersionInfo(a.Path).FileDescription; if (!string.IsNullOrEmpty(d) && d.Trim().Length > 1 && d.Length < 60) a.Name = d.Trim(); } using (Icon i = Icon.ExtractAssociatedIcon(a.Path)) a.Icon = i.ToBitmap(); } } catch { }
    }
    bool loadedAll;
    // installed programs: what registers itself with Windows' "App Paths" and the uninstall list
    void LoadAll()
    {
        if (loadedAll) return; loadedAll = true;
        Thread t = new Thread(delegate()
        {
            Dictionary<string, AppRow> d = new Dictionary<string, AppRow>(); Action<string> add = delegate(string p) { try { p = Environment.ExpandEnvironmentVariables((p ?? "").Trim().Trim('"')); int c = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (c < 0) return; p = p.Substring(0, c + 4).Trim('"'); string n = Path.GetFileNameWithoutExtension(p).ToLowerInvariant(); if (d.ContainsKey(n) || n.StartsWith("unins") || n == "setup" || n == "msiexec" || !File.Exists(p)) return; AppRow a = new AppRow(); a.Exe = n; a.Path = p; Name(a, Path.GetFileNameWithoutExtension(p)); d[n] = a; } catch { } };
            foreach (RegistryKey root in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser }) foreach (string b in new string[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                try { using (RegistryKey k = root.OpenSubKey(b)) if (k != null) foreach (string s in k.GetSubKeyNames()) using (RegistryKey x = k.OpenSubKey(s)) if (x != null) add(Convert.ToString(x.GetValue(b.EndsWith("Paths") ? "" : "DisplayIcon"))); } catch { }
            foreach (string s in new string[] { "regedit.exe", @"System32\mmc.exe", @"System32\notepad.exe", @"System32\cmd.exe", @"System32\taskmgr.exe", @"System32\msinfo32.exe", @"System32\WindowsPowerShell\v1.0\powershell.exe" }) add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), s));
            Look.Done(delegate { if (IsDisposed) return; foreach (AppRow a in d.Values) { bool have = false; foreach (AppRow b in apps) if (b.Exe == a.Exe) have = true; if (!have) apps.Add(a); } Fill(); });
        });
        t.IsBackground = true; t.Start();
    }
    void Fill() { Fill(Cur == null ? "" : Cur.Exe); }
    void Fill(string keep)
    {
        filling = true; List<string> skip = Skips(); string q = find.Text.Trim().ToLowerInvariant();
        // rules for programs that are neither open nor in the installed list still have to be reachable
        foreach (string k in Look.Pending.Keys) if (k.StartsWith("rules.") && Look.Pending[k].Trim().Length > 0) { string n = k.Substring(6); bool have = false; foreach (AppRow a in apps) if (a.Exe == n) have = true; if (!have) { AppRow a = new AppRow(); a.Exe = n; a.Name = n; apps.Add(a); } }
        apps.Sort(delegate(AppRow a, AppRow b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); }); List<RowItem> r = new List<RowItem>(); int sel = -1;
        foreach (AppRow a in apps)
        {
            string rule = Look.Get("rules." + a.Exe, ""); bool ex = skip.Contains(a.Exe), nev = ThemeCover.Never(a.Exe, never), ch = rule.Trim().Length > 0 || ex; if (which.Selected == 0 && !a.Open || which.Selected == 1 && !ch || q.Length > 0 && !a.Name.ToLowerInvariant().Contains(q) && !a.Exe.Contains(q)) continue;
            string b = ThemeCover.Badge(a, ex, nev, on); RowItem i = new RowItem(a, a.Name, b, nev ? "Never changed" : ex ? "Windows' own" : rule.Trim().Length > 0 ? "Its own" : "As all apps"); i.Icon = a.Icon; i.Badge = b == ThemeCover.Full ? Theme.Good : b == ThemeCover.Frame ? Theme.Accent2 : b == ThemeCover.Partial ? Theme.Warn : b == ThemeCover.None ? Theme.Bad : Theme.Muted; i.BadgeCol = 1; if (a.Exe == keep) sel = r.Count; r.Add(i);
        }
        list.SetItems(r); list.SelectedIndex = sel < 0 && r.Count > 0 ? 0 : sel; filling = false; Pick();
    }
    void Pick()
    {
        if (filling) return; filling = true; AppRow a = Cur; bool nev = a != null && ThemeCover.Never(a.Exe, never), ex = a != null && Skips().Contains(a.Exe); string rule = a == null ? "" : Look.Get("rules." + a.Exe, "");
        head.Text = a == null ? "Choose an app" : a.Name; string b = a == null ? "" : ThemeCover.Badge(a, ex, nev, on); why.Text = a == null ? "" : b + ". " + ThemeCover.Explain(b, a, nev);
        corner.Selected = Math.Max(0, Array.IndexOf(Corners, Tok(rule, "corner"))); back.Selected = Math.Max(0, Array.IndexOf(Backs, Tok(rule, "backdrop"))); bool can = a != null && !nev && !ex; foreach (Control c in new Control[] { cCap, cBor, cTxt, corner, back }) { c.Enabled = can; c.Invalidate(); } reset.Enabled = can && rule.Length > 0; exclude.Enabled = a != null && !nev; exclude.Text = ex ? "Colour this app again" : "Exclude this app";
        Color x; bool plain = !can; pv.Title = a == null ? "" : a.Name; pv.Cap = plain ? Color.FromArgb(43, 43, 43) : Look.TryColor(Tok(rule, "caption"), out x) ? x : Look.ColorOf("theme.caption", Theme.Card); Color bd = Look.On("accent.sync_border") ? Look.ColorOf("accent.color", Theme.Accent) : Look.ColorOf("theme.border", Theme.Accent); pv.Bor = plain ? Color.FromArgb(80, 80, 80) : Tok(rule, "border") == "none" ? pv.Cap : Look.TryColor(Tok(rule, "border"), out x) ? x : bd; pv.Txt = plain ? Color.White : Look.TryColor(Tok(rule, "text"), out x) ? x : Look.ColorOf("theme.text", Theme.Text); pv.Corner = corner.Selected; pv.Invalidate(); filling = false;
        double cr = Contrast.Ratio(pv.Txt, pv.Cap); if (can && cr < 4.5) why.Text = "The title is hard to read on this title bar (contrast " + cr.ToString("0.0") + ", 4.5 or more is good)."; why.ForeColor = can && cr < 4.5 ? Theme.Warn : Theme.Muted;
    }
}
