// PUPPYTOOL-SysUtils.cs - Windows utilities as pages (C# 5): restart options and timers, keep awake, sign-in, PATH and variables,
// hosts, port owners, registry jump, Windows features, restore points, snap, notifications, tray icons, taskbar previews, recents.
// Documented Windows settings and tools only. Anything machine-wide asks Windows for permission through a UAC prompt.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// ---- a tile bound to a registry DWORD
static class RegUi
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr w, string l, uint flags, uint timeout, out UIntPtr res);
    public static void BroadcastSetting(string area) { try { UIntPtr r; SendMessageTimeout((IntPtr)0xFFFF, 0x1A, UIntPtr.Zero, area, 2, 3000, out r); } catch { } }
    public static int Get(string path, string name, int def) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path)) { object v = k == null ? null : k.GetValue(name); return v == null ? def : Convert.ToInt32(v); } } catch { return def; } }
    public static void Set(string path, string name, int v) { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(path)) k.SetValue(name, v, RegistryValueKind.DWord); }
    // a switch tile; on = value `onVal` (anything else counts as off); a missing value counts as `defOn`
    public static VButton Tile(string text, string sub, string path, string name, int onVal, int offVal, bool defOn, string broadcast)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub; b.Toggle = true;
        Func<bool> read = delegate { int v = Get(path, name, defOn ? onVal : offVal); return v == onVal; };
        b.On = read();
        b.Click += delegate { Set(path, name, read() ? offVal : onVal); b.On = read(); b.Invalidate(); if (broadcast != null) BroadcastSetting(broadcast); };
        return b;
    }
}

// ---- a timer for sleep / shutdown / restart, and keep awake; both live in the tray process
static class PowerTimer
{
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);
    [DllImport("user32.dll")] static extern bool LockWorkStation();
    static System.Windows.Forms.Timer timer; static DateTime when = DateTime.MinValue; static string action = "";
    static DateTime awakeUntil = DateTime.MinValue; static bool awake;
    public static string Pending { get { return when == DateTime.MinValue ? "" : action + " at " + when.ToString("HH:mm"); } }
    public static bool KeepingAwake { get { return awake; } }
    public static string AwakeText { get { return !awake ? "" : (awakeUntil == DateTime.MaxValue ? "until you turn it off" : "until " + awakeUntil.ToString("HH:mm")); } }
    public static event EventHandler Changed;
    static void Ensure()
    {
        if (timer != null) return;
        timer = new System.Windows.Forms.Timer(); timer.Interval = 15000;
        timer.Tick += delegate
        {
            if (when != DateTime.MinValue && DateTime.Now >= when) Fire();
            if (awake && awakeUntil != DateTime.MaxValue && DateTime.Now >= awakeUntil) AwakeOff();
        };
        timer.Start();
    }
    public static void Schedule(string what, DateTime at) { Ensure(); action = what; when = at; if (Changed != null) Changed(null, EventArgs.Empty); }
    public static void Cancel() { when = DateTime.MinValue; action = ""; if (Changed != null) Changed(null, EventArgs.Empty); }
    static void Fire()
    {
        string a = action; Cancel();
        try
        {
            if (a == "Sleep") SetSuspendState(false, false, false);
            else if (a == "Lock") LockWorkStation();
            else if (a == "Restart") Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
            else Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch { }
    }
    // keep awake: stops sleep and the screen turning off for a while, without touching the power plan
    public static void AwakeOn(int minutes) { Ensure(); awake = true; awakeUntil = minutes <= 0 ? DateTime.MaxValue : DateTime.Now.AddMinutes(minutes); SetThreadExecutionState(0x80000000 | 0x1 | 0x2); if (Changed != null) Changed(null, EventArgs.Empty); }
    public static void AwakeOff() { awake = false; awakeUntil = DateTime.MinValue; SetThreadExecutionState(0x80000000); if (Changed != null) Changed(null, EventArgs.Empty); }
    public static void Reboot(string args) { try { Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false }); } catch { } }
}

class PowerPage : ToolPage
{
    readonly Label pending = LookUi.Note(""); readonly PInput mins, clock; PSeg act; VButton awakeBtn;
    public PowerPage()
    {
        FlowCard r = Flow.Card("RESTART OPTIONS");
        r.Add(46, Shell.Button("Restart into the BIOS / UEFI setup", true, delegate { if (Confirm("Restart now into the firmware setup? Save your work first.")) PowerTimer.Reboot("/r /fw /t 3"); }), Shell.Button("Restart into Advanced startup", false, delegate { if (Confirm("Restart now into the Advanced startup menu? Save your work first.")) PowerTimer.Reboot("/r /o /t 3"); }));
        r.Add(30, LookUi.Note("Restart to BIOS needs a UEFI PC; on older BIOS-mode systems Windows refuses it. Handy while you tune BIOS settings."));
        FlowCard t = Flow.Card("TIMER");
        act = new PSeg(null, new string[] { "Sleep", "Shut down", "Restart", "Lock" }, 0, 0, 0, 100); t.Add(38, act);
        mins = new PInput(null, "30", 0, 0, 100, 38, false); mins.Cue = "Minutes from now";
        t.Add(44, mins, Shell.Button("Start", true, delegate { int m; if (!int.TryParse(mins.Text.Trim(), out m) || m < 1 || m > 1440) { Say("Enter minutes between 1 and 1440."); return; } PowerTimer.Schedule(Act(), DateTime.Now.AddMinutes(m)); }));
        clock = new PInput(null, "03:00", 0, 0, 100, 38, false); clock.Cue = "At HH:MM";
        t.Add(44, clock, Shell.Button("At that time", true, delegate { DateTime d; if (!DateTime.TryParse(clock.Text.Trim(), out d)) { Say("Enter a time like 03:00."); return; } if (d <= DateTime.Now) d = d.AddDays(1); PowerTimer.Schedule(Act(), d); }));
        t.Add(46, Shell.Button("Cancel the timer", false, delegate { PowerTimer.Cancel(); }));
        t.Add(30, pending);
        FlowCard k = Flow.Card("KEEP AWAKE");
        awakeBtn = new VButton(); awakeBtn.Text = "Keep the PC awake"; awakeBtn.Sub = "no sleep or screen-off; your power plan is not changed"; awakeBtn.Toggle = true; awakeBtn.On = PowerTimer.KeepingAwake;
        awakeBtn.Click += delegate { if (PowerTimer.KeepingAwake) PowerTimer.AwakeOff(); else PowerTimer.AwakeOn(0); };
        k.Add(52, awakeBtn);
        k.Add(46, Shell.Button("For 30 minutes", false, delegate { PowerTimer.AwakeOn(30); }), Shell.Button("For 2 hours", false, delegate { PowerTimer.AwakeOn(120); }), Shell.Button("For 8 hours", false, delegate { PowerTimer.AwakeOn(480); }));
        Flow.Card("STATE").Add(30, Status); Finish();
        PowerTimer.Changed += Refresh_; Disposed += delegate { PowerTimer.Changed -= Refresh_; }; Refresh_(null, null);
    }
    void Refresh_(object s, EventArgs e) { pending.Text = PowerTimer.Pending.Length > 0 ? "Planned: " + PowerTimer.Pending + "." : "No timer is set."; awakeBtn.On = PowerTimer.KeepingAwake; awakeBtn.Sub = PowerTimer.KeepingAwake ? "awake " + PowerTimer.AwakeText : "no sleep or screen-off; your power plan is not changed"; awakeBtn.Invalidate(); }
    string Act() { return new string[] { "Sleep", "Shutdown", "Restart", "Lock" }[act.Selected]; }
    bool Confirm(string m) { return MessageBox.Show(FindForm(), m, "CuteTool", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK; }
}

// =====================================================================  sign-in options (G3)
class SignInPage : ToolPage
{
    public SignInPage()
    {
        FlowCard c = Flow.Card("SIGN-IN");
        VButton lk = new VButton(); lk.Text = "Skip the lock screen"; lk.Sub = "goes straight to the password box; asks Windows for permission"; lk.Toggle = true; lk.On = NoLock();
        lk.Click += delegate { string err = NoLock() ? Elevated.Reg(@"delete ""HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization"" /v NoLockScreen /f") : Elevated.Reg(@"add ""HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization"" /v NoLockScreen /t REG_DWORD /d 1 /f"); lk.On = NoLock(); lk.Invalidate(); Say(err.Length > 0 ? err : (lk.On ? "The lock screen is skipped." : "The lock screen is back.")); };
        c.Add(52, lk);
        c.Add(46, Shell.Button("Open Windows' automatic sign-in settings", false, delegate { try { Process.Start("netplwiz.exe"); } catch { } }));
        c.Add(30, LookUi.Note("Automatic sign-in lets anyone who starts the PC straight in. CuteTool never stores your password itself, so it opens Windows' own page for that choice (untick \"Users must enter a user name and password\")."));
        Flow.Card("STATE").Add(30, Status); Finish();
    }
    static bool NoLock() { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Personalization")) { object v = k == null ? null : k.GetValue("NoLockScreen"); return v != null && Convert.ToInt32(v) == 1; } } catch { return false; } }
}

// =====================================================================  PATH and variables (G4)
class EnvPage : ToolPage
{
    readonly RowList user, sys, vars; List<string> userPaths = new List<string>(), sysPaths = new List<string>();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint ExpandEnvironmentStringsW(string s, StringBuilder o, uint n);
    public EnvPage()
    {
        user = new RowList(new string[] { "Folder", "Status" }, new int[] { 0, 130 }); user.EmptyText = "Empty.";
        FlowCard u = Flow.Card("YOUR PATH");
        u.Add(200, user);
        u.Add(46, Shell.Button("Move up", false, delegate { Move(user, userPaths, -1); }), Shell.Button("Move down", false, delegate { Move(user, userPaths, 1); }), Shell.Button("Add a folder...", false, delegate { string d = PickFolder(); if (d != null) { userPaths.Add(d); Fill(); } }));
        u.Add(46, Shell.Button("Remove selected", false, delegate { Del(user, userPaths); }), Shell.Button("Remove missing and duplicate folders", false, delegate { Clean(userPaths); Fill(); }), Shell.Button("Save my path", true, delegate { SaveUser(); }));
        sys = new RowList(new string[] { "Folder", "Status" }, new int[] { 0, 130 }); sys.EmptyText = "Empty.";
        FlowCard s = Flow.Card("SYSTEM PATH (all users)");
        s.Add(200, sys);
        s.Add(46, Shell.Button("Move up", false, delegate { Move(sys, sysPaths, -1); }), Shell.Button("Move down", false, delegate { Move(sys, sysPaths, 1); }), Shell.Button("Add a folder...", false, delegate { string d = PickFolder(); if (d != null) { sysPaths.Add(d); Fill(); } }));
        s.Add(46, Shell.Button("Remove selected", false, delegate { Del(sys, sysPaths); }), Shell.Button("Remove missing and duplicate folders", false, delegate { Clean(sysPaths); Fill(); }), Shell.Button("Save system path (asks permission)", true, delegate { SaveSys(); }));
        s.Add(30, LookUi.Note("A backup of both lists is written to your CuteOS folder before every save. Programs already open keep the old path until they are restarted."));
        vars = new RowList(new string[] { "Variable", "Value" }, new int[] { 200, 0 }); vars.EmptyText = "No user variables.";
        FlowCard v = Flow.Card("YOUR VARIABLES");
        v.Add(150, vars);
        PInput n = new PInput(null, "", 0, 0, 100, 38, false); n.Cue = "Name"; PInput val = new PInput(null, "", 0, 0, 100, 38, false); val.Cue = "Value";
        v.Add(44, n, val);
        v.Add(46, Shell.Button("Add or change", true, delegate { SetVar(n.Text.Trim(), val.Text); FillVars(); }), Shell.Button("Delete selected", false, delegate { RowItem r = vars.Selected; if (r != null) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Environment", true)) k.DeleteValue((string)r.Tag, false); RegUi.BroadcastSetting("Environment"); } catch { } FillVars(); } }));
        Flow.Card("STATE").Add(30, Status); Finish(); Load(); Fill(); FillVars();
    }
    static string Raw(RegistryKey root, string sub) { try { using (RegistryKey k = root.OpenSubKey(sub)) return k == null ? "" : (k.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? ""); } catch { return ""; } }
    static List<string> Split(string p) { List<string> l = new List<string>(); foreach (string x in p.Split(';')) if (x.Trim().Length > 0) l.Add(x.Trim()); return l; }
    void Load() { userPaths = Split(Raw(Registry.CurrentUser, "Environment")); sysPaths = Split(Raw(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment")); }
    static string Expand(string s) { StringBuilder sb = new StringBuilder(2048); ExpandEnvironmentStringsW(s, sb, 2048); return sb.ToString(); }
    static string State(List<string> all, int i) { string e = Expand(all[i]).TrimEnd('\\'); for (int j = 0; j < i; j++) if (string.Equals(Expand(all[j]).TrimEnd('\\'), e, StringComparison.OrdinalIgnoreCase)) return "duplicate"; return Directory.Exists(e) ? "ok" : "missing"; }
    void Fill() { Fill1(user, userPaths); Fill1(sys, sysPaths); }
    static void Fill1(RowList l, List<string> p) { List<RowItem> rows = new List<RowItem>(); for (int i = 0; i < p.Count; i++) rows.Add(new RowItem(i, p[i], State(p, i))); l.SetItems(rows); }
    static void Move(RowList l, List<string> p, int d) { RowItem r = l.Selected; if (r == null) return; int i = (int)r.Tag, j = i + d; if (j < 0 || j >= p.Count) return; string t = p[i]; p[i] = p[j]; p[j] = t; Fill1(l, p); l.SelectedIndex = j; }
    static void Del(RowList l, List<string> p) { RowItem r = l.Selected; if (r == null) return; p.RemoveAt((int)r.Tag); Fill1(l, p); }
    static void Clean(List<string> p) { List<string> keep = new List<string>(); for (int i = 0; i < p.Count; i++) if (State(p, i) == "ok") keep.Add(p[i]); p.Clear(); p.AddRange(keep); }
    static void Backup() { try { Directory.CreateDirectory(CuteIni.Dir); File.WriteAllText(Path.Combine(CuteIni.Dir, "path-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt"), "USER=" + Raw(Registry.CurrentUser, "Environment") + "\r\nSYSTEM=" + Raw(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment") + "\r\n"); } catch { } }
    void SaveUser()
    {
        Backup(); try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Environment", true)) k.SetValue("Path", string.Join(";", userPaths.ToArray()), RegistryValueKind.ExpandString); RegUi.BroadcastSetting("Environment"); Say("Your path is saved."); } catch (Exception e) { Say("Could not save: " + e.Message); }
    }
    void SaveSys()
    {
        if (sysPaths.Count == 0) { Say("The system path is empty; not saved."); return; }
        Backup(); string err = Elevated.Reg(@"add ""HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment"" /v Path /t REG_EXPAND_SZ /d """ + string.Join(";", sysPaths.ToArray()) + @""" /f");
        RegUi.BroadcastSetting("Environment"); Say(err.Length > 0 ? err : "The system path is saved.");
    }
    void FillVars()
    {
        List<RowItem> rows = new List<RowItem>();
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Environment")) foreach (string n in k.GetValueNames()) { if (n.Equals("Path", StringComparison.OrdinalIgnoreCase)) continue; rows.Add(new RowItem(n, n, Convert.ToString(k.GetValue(n, "", RegistryValueOptions.DoNotExpandEnvironmentNames)))); } } catch { }
        vars.SetItems(rows);
    }
    void SetVar(string n, string v) { if (n.Length == 0 || n.Contains("=")) { Say("Type a variable name first."); return; } try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Environment", true)) k.SetValue(n, v, v.Contains("%") ? RegistryValueKind.ExpandString : RegistryValueKind.String); RegUi.BroadcastSetting("Environment"); Say(n + " is set."); } catch (Exception e) { Say("Could not set it: " + e.Message); } }
}

// =====================================================================  hosts editor (G5)
class HostsPage : ToolPage
{
    static string HostsFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts"); } }
    readonly RowList list; readonly PInput ip, host, note; List<string[]> entries = new List<string[]>(); List<string> head = new List<string>();   // entry: on, ip, host, comment
    public HostsPage()
    {
        list = new RowList(new string[] { "Address", "Name", "Note" }, new int[] { 170, 0, 220 }); list.Boxes = true; list.EmptyText = "The hosts file has no entries.";
        FlowCard c = Flow.Card("ENTRIES (ticked = active)");
        c.Add(260, list);
        ip = new PInput(null, "127.0.0.1", 0, 0, 100, 38, false); ip.Cue = "Address"; host = new PInput(null, "", 0, 0, 100, 38, false); host.Cue = "Name, e.g. example.com"; note = new PInput(null, "", 0, 0, 100, 38, false); note.Cue = "Note (optional)";
        c.Add(44, ip, host, note);
        c.Add(46, Shell.Button("Add entry", false, delegate { Add(); }), Shell.Button("Remove selected", false, delegate { Remove(); }), Shell.Button("Save (asks Windows for permission)", true, delegate { Save(); }));
        c.Add(46, Shell.Button("Reload from disk", false, delegate { Load(); }), Shell.Button("Open backups folder", false, delegate { try { Process.Start("explorer.exe", "\"" + BackDir + "\""); } catch { } }));
        c.Add(30, LookUi.Note("A copy of the file is saved before every change. Comments and lines this editor does not understand are kept exactly as they are."));
        Flow.Card("STATE").Add(30, Status); Finish(); Load();
    }
    static string BackDir { get { string d = Path.Combine(CuteIni.Dir, "hosts-backups"); try { Directory.CreateDirectory(d); } catch { } return d; } }
    List<string> raw = new List<string>();
    // each file line is either a kept raw line or an entry (index into entries)
    void Load()
    {
        raw.Clear(); entries.Clear();
        try
        {
            foreach (string l in File.ReadAllLines(HostsFile))
            {
                Match m = Regex.Match(l, @"^\s*(#\s*)?((?:\d{1,3}\.){3}\d{1,3}|[0-9a-fA-F:]+:[0-9a-fA-F:]*)\s+([^\s#]+)\s*(?:#\s*(.*))?$");
                if (m.Success && (m.Groups[1].Success ? Regex.IsMatch(l, @"^\s*#\s*[0-9a-fA-F.:]+\s+[A-Za-z0-9_.-]+") : true)) { raw.Add("\u0001" + entries.Count); entries.Add(new string[] { m.Groups[1].Success ? "0" : "1", m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value.Trim() }); }
                else raw.Add(l);
            }
        }
        catch (Exception e) { Say("Could not read the hosts file: " + e.Message); }
        Fill();
    }
    void Fill() { List<RowItem> rows = new List<RowItem>(); for (int i = 0; i < entries.Count; i++) { RowItem r = new RowItem(i, entries[i][1], entries[i][2], entries[i][3]); r.Checked = entries[i][0] == "1"; rows.Add(r); } list.SetItems(rows); }
    void Add() { string h = host.Text.Trim(); if (h.Length == 0 || ip.Text.Trim().Length == 0) { Say("Enter an address and a name."); return; } sync(); raw.Add("\u0001" + entries.Count); entries.Add(new string[] { "1", ip.Text.Trim(), h, note.Text.Trim() }); Fill(); Say("Entry added (not saved yet)."); }
    void Remove() { RowItem r = list.Selected; if (r == null) { Say("Select an entry first."); return; } sync(); int i = (int)r.Tag; raw.Remove("\u0001" + i); for (int k = 0; k < raw.Count; k++) if (raw[k].StartsWith("\u0001")) { int n = int.Parse(raw[k].Substring(1)); if (n > i) raw[k] = "\u0001" + (n - 1); } entries.RemoveAt(i); Fill(); Say("Entry removed (not saved yet)."); }
    void sync() { foreach (RowItem r in list.Items) entries[(int)r.Tag][0] = r.Checked ? "1" : "0"; }
    string Build()
    {
        sync(); StringBuilder sb = new StringBuilder();
        foreach (string l in raw) { if (l.StartsWith("\u0001")) { string[] e = entries[int.Parse(l.Substring(1))]; sb.Append((e[0] == "1" ? "" : "# ") + e[1] + "    " + e[2] + (e[3].Length > 0 ? "    # " + e[3] : "") + "\r\n"); } else sb.Append(l + "\r\n"); }
        return sb.ToString();
    }
    void Save()
    {
        try
        {
            string tmp = Path.Combine(Path.GetTempPath(), "cute-hosts-" + Guid.NewGuid().ToString("N")); File.WriteAllText(tmp, Build(), new UTF8Encoding(false));
            try { File.Copy(HostsFile, Path.Combine(BackDir, "hosts-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")), true); } catch { }
            string err = Elevated.Run("copy /y \"" + tmp + "\" \"" + HostsFile + "\" >nul", "ipconfig /flushdns >nul", "del \"" + tmp + "\"");
            Say(err.Length > 0 ? err : "Saved. The DNS cache was flushed.");
        }
        catch (Exception e) { Say("Could not save: " + e.Message); }
    }
}

// =====================================================================  port owners (G6)
class PortsPage : ToolPage
{
    readonly RowList list; readonly PInput filter; List<string[]> all = new List<string[]>();
    public PortsPage()
    {
        filter = new PInput(null, "", 0, 0, 100, 38, false); filter.Cue = "Filter by port, address or program"; filter.Box.TextChanged += delegate { Fill(); };
        list = new RowList(new string[] { "Program", "Port", "Address", "Protocol", "Process id" }, new int[] { 0, 80, 190, 90, 100 }); list.EmptyText = "Press Refresh.";
        FlowCard c = Flow.Card("LISTENING PORTS");
        c.Add(44, filter, Shell.Button("Refresh", true, delegate { Scan(); }));
        c.Add(340, list);
        c.Add(46, Shell.Button("End the selected program", false, delegate { End(); }), Shell.Button("Open its folder", false, delegate { Open(); }));
        c.Add(30, LookUi.Note("Shows every program waiting for connections (TCP) or listening (UDP), from Windows' own network table. Games are never ended from here."));
        Flow.Card("STATE").Add(30, Status); Finish(); Scan();
    }
    void Scan()
    {
        Run(delegate
        {
            List<string[]> rows = new List<string[]>();
            ProcessStartInfo i = new ProcessStartInfo("netstat.exe", "-ano"); i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardOutput = true;
            string o; using (Process p = Process.Start(i)) { o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
            Dictionary<int, string> names = new Dictionary<int, string>();
            foreach (string l in o.Split('\n'))
            {
                string[] t = l.Split(new char[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries); if (t.Length < 4) continue;
                bool tcp = t[0] == "TCP", udp = t[0] == "UDP"; if (!tcp && !udp) continue;
                if (tcp && t.Length >= 5 && t[3] != "LISTENING") continue;
                string local = t[1]; int pid; if (!int.TryParse(t[t.Length - 1], out pid)) continue;
                int c = local.LastIndexOf(':'); if (c < 0) continue;
                string name; if (!names.TryGetValue(pid, out name)) { try { name = pid == 0 ? "System Idle" : Process.GetProcessById(pid).ProcessName; } catch { name = "?"; } names[pid] = name; }
                rows.Add(new string[] { name, local.Substring(c + 1), local.Substring(0, c), t[0], pid.ToString() });
            }
            rows.Sort(delegate(string[] a, string[] b) { int x, y; int.TryParse(a[1], out x); int.TryParse(b[1], out y); return x.CompareTo(y); });
            Post(delegate { all = rows; Fill(); Say(rows.Count + " listeners."); });
        });
    }
    void Fill() { string f = filter.Text.Trim().ToLowerInvariant(); List<RowItem> rows = new List<RowItem>(); foreach (string[] r in all) if (f.Length == 0 || (r[0] + " " + r[1] + " " + r[2]).ToLowerInvariant().Contains(f)) rows.Add(new RowItem(int.Parse(r[4]), r)); list.SetItems(rows); }
    void End()
    {
        RowItem r = list.Selected; if (r == null) { Say("Select a row first."); return; } int pid = (int)r.Tag;
        if (pid <= 4) { Say("That is part of Windows itself."); return; }
        if (GameGuard.IsGame(pid)) { Say("That looks like a game; it is never ended from here."); return; }
        if (MessageBox.Show(FindForm(), "End " + r.Cells[0] + " (process " + pid + ")?", "End program", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        try { Process.GetProcessById(pid).Kill(); Say(r.Cells[0] + " ended."); Scan(); } catch (Exception e) { Say("Could not end it: " + e.Message); }
    }
    void Open() { RowItem r = list.Selected; if (r == null) { Say("Select a row first."); return; } try { string p = GameDetect.PathOf((int)r.Tag); if (p.Length > 0) Process.Start("explorer.exe", "/select,\"" + p + "\""); else Say("Windows does not allow reading that program's folder."); } catch { } }
}

// =====================================================================  registry jump and favourites (G7)
class RegistryPage : ToolPage
{
    readonly PInput path; readonly RowList favs; static string FavFile { get { return Path.Combine(CuteIni.Dir, "registry-favourites.txt"); } }
    public RegistryPage()
    {
        FlowCard c = Flow.Card("OPEN REGEDIT AT A KEY");
        path = new PInput(null, "", 0, 0, 100, 38, false); path.Cue = @"Paste a path, e.g. HKEY_CURRENT_USER\Software\Microsoft";
        c.Add(44, path, Shell.Button("Open in Registry Editor", true, delegate { Jump(path.Text); }));
        c.Add(46, Shell.Button("Add to favourites", false, delegate { AddFav(); }), Shell.Button("Copy the key as a .reg file...", false, delegate { Export(); }));
        c.Add(30, LookUi.Note("Registry Editor asks Windows for permission itself. If it is already open it keeps its window; close it first so it opens at the new key."));
        favs = new RowList(new string[] { "Favourite keys" }, new int[] { 0 }); favs.EmptyText = "No favourites yet.";
        FlowCard f = Flow.Card("FAVOURITES");
        f.Add(200, favs);
        f.Add(46, Shell.Button("Open the selected", true, delegate { RowItem r = favs.Selected; if (r != null) Jump((string)r.Tag); }), Shell.Button("Remove the selected", false, delegate { RowItem r = favs.Selected; if (r != null) { List<string> l = Read(); l.Remove((string)r.Tag); Write(l); Fill(); } }));
        Flow.Card("STATE").Add(30, Status); Finish(); Fill();
    }
    static List<string> Read() { try { return File.Exists(FavFile) ? new List<string>(File.ReadAllLines(FavFile)) : new List<string>(); } catch { return new List<string>(); } }
    static void Write(List<string> l) { try { Directory.CreateDirectory(CuteIni.Dir); File.WriteAllLines(FavFile, l.ToArray()); } catch { } }
    void Fill() { List<RowItem> rows = new List<RowItem>(); foreach (string l in Read()) rows.Add(new RowItem(l, l)); favs.SetItems(rows); }
    static string Norm(string p)
    {
        p = p.Trim().Trim('"').Replace("HKCU\\", "HKEY_CURRENT_USER\\").Replace("HKLM\\", "HKEY_LOCAL_MACHINE\\").Replace("HKCR\\", "HKEY_CLASSES_ROOT\\").Replace("HKU\\", "HKEY_USERS\\");
        if (p.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase)) p = p.Substring(9); if (p.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase)) p = p.Substring(10); return p.TrimEnd('\\');
    }
    void Jump(string p)
    {
        p = Norm(p); if (!Regex.IsMatch(p, @"^HKEY_(CURRENT_USER|LOCAL_MACHINE|CLASSES_ROOT|USERS|CURRENT_CONFIG)", RegexOptions.IgnoreCase)) { Say("Start the path with HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE or another root key."); return; }
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit")) k.SetValue("LastKey", "Computer\\" + p);
            ProcessStartInfo i = new ProcessStartInfo("regedit.exe"); i.UseShellExecute = true; Process.Start(i); Say("Opening Registry Editor.");
        }
        catch (Exception e) { Say("Could not open it: " + e.Message); }
    }
    void AddFav() { string p = Norm(path.Text); if (p.Length == 0) { Say("Type a key path first."); return; } List<string> l = Read(); if (!l.Contains(p)) { l.Add(p); Write(l); } Fill(); Say("Added."); }
    void Export()
    {
        string p = Norm(path.Text); if (p.Length == 0) { Say("Type a key path first."); return; }
        using (SaveFileDialog d = new SaveFileDialog()) { d.Filter = "Registration file (*.reg)|*.reg"; d.FileName = "key.reg"; if (d.ShowDialog() != DialogResult.OK) return; try { ProcessStartInfo i = new ProcessStartInfo("reg.exe", "export \"" + p + "\" \"" + d.FileName + "\" /y"); i.UseShellExecute = false; i.CreateNoWindow = true; using (Process pr = Process.Start(i)) { pr.WaitForExit(); Say(pr.ExitCode == 0 ? "Exported." : "Windows could not export that key (does it exist?)."); } } catch (Exception e) { Say("Could not export: " + e.Message); } }
    }
}

// =====================================================================  Windows features (G8)
class FeaturesPage : ToolPage
{
    readonly RowList list; readonly PInput filter; List<string[]> all = new List<string[]>();
    public FeaturesPage()
    {
        filter = new PInput(null, "", 0, 0, 100, 38, false); filter.Cue = "Filter"; filter.Box.TextChanged += delegate { Fill(); };
        list = new RowList(new string[] { "Feature", "State" }, new int[] { 0, 140 }); list.EmptyText = "Press Load features. Windows asks for permission because it reads the system image.";
        FlowCard c = Flow.Card("OPTIONAL WINDOWS FEATURES");
        c.Add(44, filter, Shell.Button("Load features", true, delegate { Load(); }));
        c.Add(340, list);
        c.Add(46, Shell.Button("Turn on the selected", false, delegate { Change(true); }), Shell.Button("Turn off the selected", false, delegate { Change(false); }));
        c.Add(30, LookUi.Note("Uses Windows' own DISM servicing, the same as Turn Windows features on or off. Some features are not available on Windows 11 Home, and some need a restart."));
        Flow.Card("STATE").Add(30, Status); Finish();
    }
    void Load()
    {
        Say("Reading the feature list... (this takes a moment)"); string outFile = Path.Combine(Path.GetTempPath(), "cute-features-" + Guid.NewGuid().ToString("N") + ".csv");
        Run(delegate
        {
            string err = Elevated.Run("powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"Get-WindowsOptionalFeature -Online | Select-Object FeatureName,State | ConvertTo-Csv -NoTypeInformation | Out-File -Encoding utf8 '" + outFile + "'\"");
            List<string[]> rows = new List<string[]>();
            try { if (File.Exists(outFile)) { foreach (string l in File.ReadAllLines(outFile)) { string[] p = l.Replace("\"", "").Split(','); if (p.Length >= 2 && p[0] != "FeatureName") rows.Add(new string[] { p[0], p[1] }); } File.Delete(outFile); } } catch { }
            rows.Sort(delegate(string[] a, string[] b) { return string.Compare(a[0], b[0], StringComparison.OrdinalIgnoreCase); });
            Post(delegate { all = rows; Fill(); Say(err.Length > 0 ? err : rows.Count + " features."); });
        });
    }
    void Fill() { string f = filter.Text.Trim().ToLowerInvariant(); List<RowItem> rows = new List<RowItem>(); foreach (string[] r in all) if (f.Length == 0 || r[0].ToLowerInvariant().Contains(f)) rows.Add(new RowItem(r[0], r[0], r[1])); list.SetItems(rows); }
    void Change(bool on)
    {
        RowItem r = list.Selected; if (r == null) { Say("Select a feature first."); return; } string n = (string)r.Tag;
        if (!Regex.IsMatch(n, @"^[A-Za-z0-9._-]+$")) { Say("That feature name looks odd; not changed."); return; }
        Say((on ? "Turning on " : "Turning off ") + n + "...");
        Run(delegate
        {
            string err = Elevated.Run("dism.exe /online /" + (on ? "enable" : "disable") + "-feature /featurename:" + n + (on ? " /all" : "") + " /norestart >nul 2>&1");
            Post(delegate { r.Cells[1] = on ? "Enabled" : "Disabled"; list.Invalidate(); Say(err.Length > 0 ? err : n + (on ? " is on" : " is off") + ". A restart may be needed to finish."); });
        });
    }
}

// =====================================================================  restore points (G9)
class RestorePage : ToolPage
{
    readonly RowList list; readonly PInput desc;
    public RestorePage()
    {
        list = new RowList(new string[] { "Restore point", "Created" }, new int[] { 0, 180 }); list.EmptyText = "Press Load restore points (Windows asks for permission).";
        FlowCard c = Flow.Card("RESTORE POINTS");
        c.Add(240, list);
        c.Add(46, Shell.Button("Load restore points", false, delegate { Load(); }), Shell.Button("Open System Restore to roll back", true, delegate { try { Process.Start("rstrui.exe"); } catch (Exception e) { Say("Could not open it: " + e.Message); } }));
        desc = new PInput(null, "Before a CuteTool change", 0, 0, 100, 38, false); desc.Cue = "Name for the new restore point";
        c.Add(44, desc, Shell.Button("Create a restore point now", true, delegate { Create(); }));
        c.Add(30, LookUi.Note("Rolling back runs in Windows' own System Restore wizard, which shows exactly what will change. System Restore must be turned on for the system drive (CuteOS may have left it off); Windows normally allows one new point per day."));
        Flow.Card("STATE").Add(30, Status); Finish();
    }
    void Load()
    {
        Say("Reading restore points..."); string outFile = Path.Combine(Path.GetTempPath(), "cute-rp-" + Guid.NewGuid().ToString("N") + ".csv");
        Run(delegate
        {
            string err = Elevated.Run("powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"Get-ComputerRestorePoint | Select-Object Description,@{n='T';e={$_.ConvertToDateTime($_.CreationTime).ToString('yyyy-MM-dd HH:mm')}} | ConvertTo-Csv -NoTypeInformation | Out-File -Encoding utf8 '" + outFile + "'\"");
            List<RowItem> rows = new List<RowItem>();
            try { if (File.Exists(outFile)) { foreach (string l in File.ReadAllLines(outFile)) { string[] p = l.Split(new string[] { "\",\"" }, StringSplitOptions.None); if (p.Length >= 2 && !l.StartsWith("\"Description")) rows.Add(new RowItem(null, p[0].Trim('"'), p[1].Trim('"'))); } File.Delete(outFile); } } catch { }
            rows.Reverse();
            Post(delegate { list.SetItems(rows); Say(err.Length > 0 ? err : (rows.Count == 0 ? "No restore points found (System Restore may be off)." : rows.Count + " restore points.")); });
        });
    }
    void Create()
    {
        string n = desc.Text.Trim().Replace("'", "").Replace("\"", ""); if (n.Length == 0) n = "CuteTool";
        Say("Creating the restore point...");
        Run(delegate
        {
            string err = Elevated.Run("reg.exe add \"HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\SystemRestore\" /v SystemRestorePointCreationFrequency /t REG_DWORD /d 0 /f >nul 2>&1", "powershell.exe -NoProfile -ExecutionPolicy Bypass -Command \"Checkpoint-Computer -Description '" + n + "' -RestorePointType MODIFY_SETTINGS\"");
            Post(delegate { Say(err.Length > 0 ? err : "Done, if System Restore is on for the system drive. Press Load restore points to confirm."); });
        });
    }
}

// =====================================================================  snap, recents, previews (D7, B6, B12)
class WindowBehaviourPage : ToolPage
{
    const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    public WindowBehaviourPage()
    {
        FlowCard s = Flow.Card("SNAP");
        s.Add(52, RegUi.Tile("Snap windows to edges", "drag a window to a screen edge to tile it", @"Control Panel\Desktop", "WindowArrangementActive", 1, 0, true, null), RegUi.Tile("Snap layouts on the maximise button", "the layout box when you hover it", Adv, "EnableSnapAssistFlyout", 1, 0, true, null));
        s.Add(52, RegUi.Tile("Snap assist suggestions", "offers other windows to fill the free space", Adv, "SnapAssist", 1, 0, true, null), RegUi.Tile("Snap bar when dragging to the top", "layout strip at the top of the screen", Adv, "EnableSnapBar", 1, 0, true, null));
        s.Add(52, RegUi.Tile("Shake to minimise", "shake a window's title bar to minimise the rest", Adv, "DisallowShaking", 0, 1, false, null));
        s.Add(30, LookUi.Note("Windows reads some of these at sign-in; sign out and in once if a change does not show."));
        FlowCard r = Flow.Card("RECENT ITEMS AND JUMP LISTS");
        r.Add(52, RegUi.Tile("Remember recent files", "recent files in Start, File Explorer and jump lists", Adv, "Start_TrackDocs", 1, 0, true, null), RegUi.Tile("Remember most used apps", "the app list in Start", Adv, "Start_TrackProgs", 1, 0, true, null));
        PSeg count = new PSeg(null, new string[] { "5", "10", "15", "20" }, Idx(RegUi.Get(Adv, "JumpListItems_Maximum", 10)), 0, 0, 100);
        count.Changed += delegate { RegUi.Set(Adv, "JumpListItems_Maximum", new int[] { 5, 10, 15, 20 }[count.Selected]); Say("Jump lists show up to " + new int[] { 5, 10, 15, 20 }[count.Selected] + " items."); };
        r.Add(38, count);
        r.Add(46, Shell.Button("Clear recent items and jump lists now", false, delegate { ClearRecents(); }));
        FlowCard t = Flow.Card("TASKBAR PREVIEWS");
        PSeg delay = new PSeg(null, new string[] { "Instant", "Quick", "Windows default", "Slow", "Almost never" }, DelayIdx(RegUi.Get(Adv, "ExtendedUIHoverTime", 400)), 0, 0, 100);
        int[] ms = new int[] { 0, 150, 400, 900, 20000 };
        delay.Changed += delegate { RegUi.Set(Adv, "ExtendedUIHoverTime", ms[delay.Selected]); Say("Thumbnail delay set; it applies after Explorer restarts or you sign in again."); };
        t.Add(38, delay);
        t.Add(30, LookUi.Note("How long the pointer rests on a taskbar button before its thumbnail appears. Almost never hides thumbnails in practice."));
        Flow.Card("STATE").Add(30, Status); Finish();
    }
    static int Idx(int v) { return v <= 5 ? 0 : v <= 10 ? 1 : v <= 15 ? 2 : 3; }
    static int DelayIdx(int v) { return v <= 50 ? 0 : v <= 250 ? 1 : v <= 600 ? 2 : v <= 3000 ? 3 : 4; }
    void ClearRecents()
    {
        int n = 0; string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (string d in new string[] { Path.Combine(app, @"Microsoft\Windows\Recent"), Path.Combine(app, @"Microsoft\Windows\Recent\AutomaticDestinations"), Path.Combine(app, @"Microsoft\Windows\Recent\CustomDestinations") })
            try { foreach (string f in Directory.GetFiles(d)) { try { File.Delete(f); n++; } catch { } } } catch { }
        Say(n + " recent entries cleared. Open jump lists refill as you use apps.");
    }
}

// =====================================================================  notification rules (D8)
class NotificationsPage : ToolPage
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    readonly RowList list; readonly PInput filter; List<string[]> all = new List<string[]>();
    public NotificationsPage()
    {
        filter = new PInput(null, "", 0, 0, 100, 38, false); filter.Cue = "Filter apps"; filter.Box.TextChanged += delegate { Fill(); };
        list = new RowList(new string[] { "App", "Notifications" }, new int[] { 0, 150 }); list.EmptyText = "No app has asked to show notifications yet.";
        FlowCard c = Flow.Card("EVERY APP THAT CAN NOTIFY");
        c.Add(44, filter);
        c.Add(340, list);
        c.Add(46, Shell.Button("Normal", false, delegate { Set("normal"); }), Shell.Button("Silent (no banner)", false, delegate { Set("silent"); }), Shell.Button("Off", false, delegate { Set("off"); }));
        c.Add(30, LookUi.Note("Normal shows banners and sounds. Silent keeps them in the notification centre without pop-ups. Off blocks the app. This is the same setting as Windows Settings > Notifications."));
        Flow.Card("STATE").Add(30, Status); Finish(); Load();
    }
    static string Pretty(string id) { string s = id; int bang = s.IndexOf('!'); if (bang > 0) s = s.Substring(0, bang); int us = s.IndexOf("_8wekyb3d8bbwe"); if (us > 0) s = s.Substring(0, us); if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4); int slash = s.LastIndexOf('\\'); if (slash >= 0) s = s.Substring(slash + 1); return s.Replace("Microsoft.", "").Replace("_", " "); }
    void Load()
    {
        all.Clear();
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Root)) if (k != null) foreach (string n in k.GetSubKeyNames()) using (RegistryKey a = k.OpenSubKey(n)) { int en = Convert.ToInt32(a.GetValue("Enabled", 1)), banner = Convert.ToInt32(a.GetValue("ShowBanner", 1)); all.Add(new string[] { n, Pretty(n), en == 0 ? "Off" : banner == 0 ? "Silent" : "Normal" }); } } catch { }
        all.Sort(delegate(string[] x, string[] y) { return string.Compare(x[1], y[1], StringComparison.OrdinalIgnoreCase); }); Fill();
    }
    void Fill() { string f = filter.Text.Trim().ToLowerInvariant(); List<RowItem> rows = new List<RowItem>(); foreach (string[] a in all) if (f.Length == 0 || a[1].ToLowerInvariant().Contains(f)) rows.Add(new RowItem(a, a[1], a[2])); list.SetItems(rows); }
    void Set(string mode)
    {
        RowItem r = list.Selected; if (r == null) { Say("Select an app first."); return; } string[] a = (string[])r.Tag;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Root + "\\" + a[0]))
            {
                k.SetValue("Enabled", mode == "off" ? 0 : 1, RegistryValueKind.DWord);
                k.SetValue("ShowBanner", mode == "normal" ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("SoundFile", "", RegistryValueKind.String); if (mode != "normal") k.SetValue("SoundFile", "", RegistryValueKind.String); else k.DeleteValue("SoundFile", false);
            }
            a[2] = mode == "off" ? "Off" : mode == "silent" ? "Silent" : "Normal"; r.Cells[1] = a[2]; list.Invalidate(); Say(a[1] + ": " + a[2] + ".");
        }
        catch (Exception e) { Say("Could not change it: " + e.Message); }
    }
}

// =====================================================================  tray icon manager (B4)
class TrayIconsPage : ToolPage
{
    const string Root = @"Control Panel\NotifyIconSettings";
    readonly RowList list;
    public TrayIconsPage()
    {
        list = new RowList(new string[] { "Icon", "Program", "Shown on the taskbar" }, new int[] { 0, 260, 160 }); list.EmptyText = "Windows has not recorded any tray icons (this needs Windows 11).";
        FlowCard c = Flow.Card("TASKBAR CORNER ICONS");
        c.Add(340, list);
        c.Add(46, Shell.Button("Show on the taskbar", false, delegate { Set(true); }), Shell.Button("Hide in the overflow", false, delegate { Set(false); }), Shell.Button("Reload", false, delegate { Load(); }));
        c.Add(30, LookUi.Note("The same per-icon switch as Windows Settings > Personalization > Taskbar > Other system tray icons. Hidden icons are still running; they sit behind the overflow arrow."));
        Flow.Card("STATE").Add(30, Status); Finish(); Load();
    }
    void Load()
    {
        List<RowItem> rows = new List<RowItem>();
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Root)) if (k != null) foreach (string n in k.GetSubKeyNames()) using (RegistryKey a = k.OpenSubKey(n))
            {
                string exe = a.GetValue("ExecutablePath") as string ?? "", tip = a.GetValue("InitialTooltip") as string ?? "", name = tip.Length > 0 ? tip : Path.GetFileNameWithoutExtension(exe); if (name.Length == 0) continue;
                rows.Add(new RowItem(n, name, Path.GetFileName(exe), Convert.ToInt32(a.GetValue("IsPromoted", 0)) == 1 ? "shown" : "hidden"));
            }
        }
        catch { }
        rows.Sort(delegate(RowItem a, RowItem b) { return string.Compare(a.Cells[0], b.Cells[0], StringComparison.OrdinalIgnoreCase); }); list.SetItems(rows);
    }
    void Set(bool show)
    {
        RowItem r = list.Selected; if (r == null) { Say("Select an icon first."); return; }
        try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Root + "\\" + (string)r.Tag)) k.SetValue("IsPromoted", show ? 1 : 0, RegistryValueKind.DWord); r.Cells[2] = show ? "shown" : "hidden"; list.Invalidate(); Say(r.Cells[0] + (show ? " is shown." : " is hidden.")); }
        catch (Exception e) { Say("Could not change it: " + e.Message); }
    }
}

// ---- folders that were open before Explorer restarts (C15): captured through the shell's window list, reopened afterwards
static class ExplorerFolders
{
    public static List<string> Capture()
    {
        List<string> l = new List<string>();
        Thread t = new Thread(delegate()
        {
            try
            {
                Type ty = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")); object shell = Activator.CreateInstance(ty);
                int n = Convert.ToInt32(shell.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, shell, null));
                for (int i = 0; i < n && l.Count < 12; i++)
                    try
                    {
                        object w = shell.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { i }); if (w == null) continue;
                        string full = Convert.ToString(w.GetType().InvokeMember("FullName", System.Reflection.BindingFlags.GetProperty, null, w, null));
                        if (full.IndexOf("explorer.exe", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        string url = Convert.ToString(w.GetType().InvokeMember("LocationURL", System.Reflection.BindingFlags.GetProperty, null, w, null));
                        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) { string p = new Uri(url).LocalPath; if (Directory.Exists(p) && !l.Contains(p)) l.Add(p); }
                    }
                    catch { }
            }
            catch { }
        });
        t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); t.Join(4000);
        return l;
    }
    public static void Reopen(List<string> folders)
    {
        if (folders == null || folders.Count == 0) return;
        Thread.Sleep(3500);   // let the new Explorer come up
        foreach (string f in folders) try { Process.Start("explorer.exe", "\"" + f + "\""); Thread.Sleep(350); } catch { }
    }
}

// ---- taskbar settings Windows keeps in the registry (size, seconds, corner, badges, clock format)
static class CuteTaskbarPin
{
    public static bool Requesting { get; private set; }
    // Resolve WinRT dynamically so the inbox Framework compiler needs no Windows SDK.
    static System.Threading.Tasks.Task<bool> AsTask(object operation)
    {
        var runtime = System.Reflection.Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
        foreach (var m in runtime.GetType("System.WindowsRuntimeSystemExtensions", true).GetMethods()) {
            var p = m.GetParameters();
            if (m.Name == "AsTask" && p.Length == 1 && p[0].ParameterType.Name == "IAsyncOperation`1")
                return (System.Threading.Tasks.Task<bool>)m.MakeGenericMethod(typeof(bool)).Invoke(null, new object[] { operation });
        }
        throw new NotSupportedException();
    }

    public static VButton Button()
    {
        return Shell.Button("Pin CuteTool to taskbar", true, async delegate(object sender, EventArgs e) {
            Control button = (Control)sender;
            Form owner = button.FindForm();
            if (Requesting || owner == null || Form.ActiveForm != owner) return;
            Requesting = true;
            button.Enabled = false;
            try {
                Type type = Type.GetType("Windows.UI.Shell.TaskbarManager, Windows.UI.Shell, ContentType=WindowsRuntime", true);
                object manager = type.GetMethod("GetDefault").Invoke(null, null);
                if (await AsTask(type.GetMethod("IsCurrentAppPinnedAsync").Invoke(manager, null))) {
                    if (!owner.IsDisposed) MessageBox.Show(owner, "CuteTool is already pinned.", "Taskbar");
                    return;
                }
                if (button.IsDisposed || !button.Visible || Form.ActiveForm != owner) return;
                if (!(bool)type.GetProperty("IsPinningAllowed").GetValue(manager, null)) throw new NotSupportedException();
                await AsTask(type.GetMethod("RequestPinCurrentAppAsync").Invoke(manager, null));
            } catch (Exception ex) {
                Log.W("Taskbar pin unavailable: " + ex.GetBaseException().Message);
                if (!owner.IsDisposed) MessageBox.Show(owner, "Right-click the CuteTool icon on the taskbar and select Pin to taskbar. You can also search Start for CuteTool and right-click it.", "Pin CuteTool");
            } finally { Requesting = false; if (!button.IsDisposed) button.Enabled = true; }
        });
    }
}

class TaskbarPage : ToolPage
{
    const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Intl = @"Control Panel\International";
    static string BackupFile { get { return Path.Combine(Config.Root, "clock-format-backup.txt"); } }
    readonly PInput timeFmt, dateFmt;
    public TaskbarPage()
    {
        if (!Look.Busy && !Look.Dirty) Look.Reload();
        if (Look.Sync == null || Look.Sync.IsDisposed) Look.Sync = this;
        Flow.Card("CUTETOOL SHORTCUT")
            .Add(42, CuteTaskbarPin.Button())
            .Add(42, LookUi.Note("Closing the window keeps CuteTool in the tray. Click the pinned icon to reopen it. Right-click the tray icon to exit."));
        Flow.Card("TASKBAR LAYOUT")
            .Add(44, new SegRow("App alignment", "taskbar.alignment", new string[] { "center", "left", "keep" }, new string[] { "Center", "Left", "Keep" }))
            .Add(42, LookUi.Note("Center leaves space on the left for the media bar. Apply saves all pending Design changes. Right-click the media bar to reset its position."))
            .Add(42, new ApplyBar())
            .Add(42, Shell.Button("Center apps and reset media to left", false, delegate {
                if (Look.Busy || Look.Dirty) {
                    MessageBox.Show("Apply or discard pending Design changes first.", "Taskbar");
                    return;
                }
                Look.Apply("Taskbar layout", true);
            }));
        FlowCard s = Flow.Card("SIZE AND BUTTONS");
        PSeg size = new PSeg(null, new string[] { "Small", "Default", "Large" }, Math.Max(0, Math.Min(2, RegUi.Get(Adv, "TaskbarSi", 1))), 0, 0, 100);
        size.Changed += delegate { RegUi.Set(Adv, "TaskbarSi", size.Selected); Say("Size saved. The taskbar changes after Explorer restarts (Maintenance > Restart Explorer) or after you sign out."); };
        s.Add(38, size);
        s.Add(52, RegUi.Tile("Show seconds in the clock", "the taskbar clock counts seconds", Adv, "ShowSecondsInSystemClock", 1, 0, false, null), RegUi.Tile("Show desktop corner", "the thin button at the far right", Adv, "TaskbarSD", 1, 0, false, null));
        s.Add(52, RegUi.Tile("Badges on taskbar buttons", "unread counts and flashing", Adv, "TaskbarBadges", 1, 0, true, null));
        s.Add(30, LookUi.Note("Small and Large taskbar sizes and seconds in the clock are honoured by Windows 11 22H2 and newer."));

        FlowCard c = Flow.Card("CLOCK FORMAT");
        timeFmt = new PInput(null, Read("sShortTime", "HH:mm"), 0, 0, 100, 38, false); timeFmt.Cue = "Time, e.g. HH:mm or HH:mm:ss";
        dateFmt = new PInput(null, Read("sShortDate", "dd/MM/yyyy"), 0, 0, 100, 38, false); dateFmt.Cue = "Date, e.g. ddd d MMM";
        c.Add(44, timeFmt, dateFmt);
        c.Add(46, Shell.Button("Use 24-hour time", false, delegate { timeFmt.Text = "HH:mm"; }), Shell.Button("Date like Wed 16", false, delegate { dateFmt.Text = "ddd d"; }), Shell.Button("Date like 16 Dec 2026", false, delegate { dateFmt.Text = "d MMM yyyy"; }));
        c.Add(46, Shell.Button("Apply to Windows", true, delegate { Apply(); }), Shell.Button("Put the old format back", false, delegate { Restore(); }));
        c.Add(54, LookUi.Note("The taskbar clock uses Windows' short time and short date formats, so this also changes how File Explorer and many programs show times and dates. Letters: HH hours, mm minutes, ss seconds, ddd weekday, d day, MMM month, yyyy year. A second time-zone line is not possible on the taskbar; Windows keeps extra clocks in the calendar pop-up."));
        Flow.Card("STATE").Add(30, Status); Finish();
    }
    static string Read(string name, string def) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Intl)) { string v = k == null ? null : k.GetValue(name) as string; return string.IsNullOrEmpty(v) ? def : v; } } catch { return def; } }
    void Apply()
    {
        string t = timeFmt.Text.Trim(), d = dateFmt.Text.Trim();
        if (t.Length == 0 || d.Length == 0 || t.Length > 40 || d.Length > 40 || t.IndexOf('"') >= 0 || d.IndexOf('"') >= 0) { Say("Both formats are needed (up to 40 characters, no double quotes)."); return; }
        try
        {
            if (!File.Exists(BackupFile)) { Directory.CreateDirectory(Config.Root); File.WriteAllLines(BackupFile, new string[] { Read("sShortTime", "HH:mm"), Read("sShortDate", "dd/MM/yyyy") }); }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Intl)) { k.SetValue("sShortTime", t); k.SetValue("sShortDate", d); }
            RegUi.BroadcastSetting("intl"); Say("Applied. The clock updates within a moment; programs already open may keep the old format until restarted.");
        }
        catch (Exception e) { Say("Could not apply: " + e.Message); }
    }
    void Restore()
    {
        try
        {
            if (!File.Exists(BackupFile)) { Say("No earlier format was saved."); return; }
            string[] l = File.ReadAllLines(BackupFile); if (l.Length < 2) return;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Intl)) { k.SetValue("sShortTime", l[0]); k.SetValue("sShortDate", l[1]); }
            File.Delete(BackupFile); timeFmt.Text = l[0]; dateFmt.Text = l[1]; RegUi.BroadcastSetting("intl"); Say("The earlier format is back.");
        }
        catch (Exception e) { Say("Could not restore: " + e.Message); }
    }
}
