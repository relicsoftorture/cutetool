// PUPPYTOOL-Pages.cs - tools that used to be PowerShell windows, rebuilt as pages of the CuteTool window (C# 5).
// Advanced Uninstaller: runs the app's registered uninstaller, then offers a reviewable list of leftovers.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class AppEntry { public string Name = "", Version = "", Publisher = "", InstallLocation = "", UninstallString = "", QuietUninstallString = ""; }
sealed class Leftover { public string Kind = "", Target = "", Description = ""; }

static class UninstallerCore
{
    static readonly string[] Roots = new string[] {
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" };
    static readonly string[] RunRoots = new string[] {
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" };

    // "HKLM\path" -> key (read-only or writable)
    static RegistryKey Open(string full, bool write)
    {
        int i = full.IndexOf('\\'); if (i < 0) return null;
        string hive = full.Substring(0, i), sub = full.Substring(i + 1);
        RegistryKey root = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
        return root.OpenSubKey(sub, write);
    }
    static string V(RegistryKey k, string name) { object o = k.GetValue(name); return o == null ? "" : Convert.ToString(o); }
    public static string Norm(string s) { return Regex.Replace(s ?? "", "[^A-Za-z0-9]", "").ToLowerInvariant(); }

    public static List<AppEntry> TestApps;   // test hook (screenshots / CI)
    public static List<AppEntry> Apps()
    {
        if (TestApps != null) return new List<AppEntry>(TestApps);
        List<AppEntry> list = new List<AppEntry>(); List<string> seen = new List<string>();
        foreach (string root in Roots)
        {
            try
            {
                using (RegistryKey rk = Open(root, false))
                {
                    if (rk == null) continue;
                    foreach (string name in rk.GetSubKeyNames())
                        try
                        {
                            using (RegistryKey k = rk.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                string dn = V(k, "DisplayName"); if (dn.Length == 0) continue;
                                if (V(k, "SystemComponent") == "1" || k.GetValue("ParentKeyName") != null) continue;
                                AppEntry a = new AppEntry(); a.Name = dn; a.Version = V(k, "DisplayVersion"); a.Publisher = V(k, "Publisher"); a.InstallLocation = V(k, "InstallLocation");
                                a.UninstallString = V(k, "UninstallString"); a.QuietUninstallString = V(k, "QuietUninstallString");
                                string key = (a.Name + "|" + a.Version).ToLowerInvariant();
                                if (seen.Contains(key)) continue; seen.Add(key); list.Add(a);
                            }
                        }
                        catch { }
                }
            }
            catch { }
        }
        list.Sort(delegate(AppEntry x, AppEntry y) { int c = string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase); return c != 0 ? c : string.Compare(x.Version, y.Version, StringComparison.OrdinalIgnoreCase); });
        return list;
    }

    // the registered command; msiexec /I becomes /X
    public static bool Command(AppEntry a, out string exe, out string args)
    {
        exe = ""; args = "";
        string line = !string.IsNullOrEmpty(a.QuietUninstallString.Trim()) ? a.QuietUninstallString : a.UninstallString;
        if (string.IsNullOrEmpty((line ?? "").Trim())) return false;
        line = Environment.ExpandEnvironmentVariables(line.Trim());
        Match m = Regex.Match(line, "^\\s*\"([^\"]+)\"\\s*(.*)$");
        if (!m.Success) m = Regex.Match(line, @"^\s*(\S+)\s*(.*)$");
        if (!m.Success) return false;
        exe = m.Groups[1].Value; args = m.Groups[2].Value;
        if (Regex.IsMatch(exe, @"^msiexec(\.exe)?$", RegexOptions.IgnoreCase) && Regex.IsMatch(args, @"/I\s*(\{[0-9A-F-]+\})", RegexOptions.IgnoreCase)) args = Regex.Replace(args, "/I", "/X", RegexOptions.IgnoreCase);
        return true;
    }
    public static bool Run(string exe, string args)
    {
        ProcessStartInfo si = new ProcessStartInfo(exe, args); si.UseShellExecute = true;
        using (Process p = Process.Start(si)) { p.WaitForExit(); return p.ExitCode == 0 || p.ExitCode == 3010 || p.ExitCode == 1641; }
    }

    public static List<Leftover> FindLeftovers(AppEntry app)
    {
        string name = app.Name.Trim(), n = Norm(name);
        List<Leftover> found = new List<Leftover>(); List<string> seen = new List<string>();
        Action<string, string, string> add = delegate(string kind, string target, string desc)
        {
            if (string.IsNullOrEmpty((target ?? "").Trim())) return;
            string key = (kind + "|" + target).ToLowerInvariant(); if (seen.Contains(key)) return; seen.Add(key);
            Leftover l = new Leftover(); l.Kind = kind; l.Target = target; l.Description = desc; found.Add(l);
        };
        string la = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
        List<string> roots = new List<string>();
        foreach (string r in new string[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramData"), Environment.GetEnvironmentVariable("APPDATA"), la, la.Length > 0 ? Path.Combine(la, "Programs") : "" })
            if (!string.IsNullOrEmpty(r) && Directory.Exists(r) && !roots.Contains(r)) roots.Add(r);
        foreach (string root in roots)
            try { foreach (string d in Directory.GetDirectories(root)) if (Norm(Path.GetFileName(d)) == n && n.Length > 0) add("Folder", d, "Exact app-name folder candidate"); } catch { }
        try
        {
            if (app.InstallLocation.Length > 0 && Directory.Exists(app.InstallLocation) && string.Equals(Path.GetFileName(app.InstallLocation.TrimEnd('\\')), name, StringComparison.OrdinalIgnoreCase))
                add("Folder", app.InstallLocation, "Registered installation directory");
        }
        catch { }
        foreach (string root in Roots)
            try
            {
                using (RegistryKey rk = Open(root, false))
                {
                    if (rk == null) continue;
                    foreach (string sk in rk.GetSubKeyNames())
                        using (RegistryKey k = rk.OpenSubKey(sk))
                            if (k != null && string.Equals(V(k, "DisplayName"), name, StringComparison.OrdinalIgnoreCase)) add("Registry", root + "\\" + sk, "Application uninstall registration");
                }
            }
            catch { }
        try
        {
            if (n.Length >= 5)
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, DisplayName FROM Win32_Service"))
                    foreach (ManagementObject mo in s.Get())
                        if (Norm(Convert.ToString(mo["Name"])) == n || Norm(Convert.ToString(mo["DisplayName"])) == n) add("Service", Convert.ToString(mo["Name"]), "Service: " + Convert.ToString(mo["DisplayName"]));
        }
        catch { }
        foreach (string rr in RunRoots)
            try
            {
                using (RegistryKey k = Open(rr, false))
                {
                    if (k == null) continue;
                    foreach (string vn in k.GetValueNames())
                    {
                        string val = k.GetValue(vn) as string; if (val == null) continue;
                        if (n.Length >= 5 && Norm(val).Contains(n)) add("RunValue", rr + "|" + vn, "Application startup registry value");
                    }
                }
            }
            catch { }
        foreach (string sr in new string[] { Path.Combine(Environment.GetEnvironmentVariable("APPDATA") ?? "", @"Microsoft\Windows\Start Menu\Programs\Startup"), Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? "", @"Microsoft\Windows\Start Menu\Programs\Startup") })
            try { if (Directory.Exists(sr)) foreach (string f in Directory.GetFiles(sr)) if (Norm(Path.GetFileNameWithoutExtension(f)) == n && n.Length > 0) add("StartupFile", f, "Application startup shortcut/file"); } catch { }
        try
        {
            if (n.Length >= 5)
            {
                ProcessStartInfo si = new ProcessStartInfo("schtasks.exe", "/Query /FO CSV /NH"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true;
                using (Process p = Process.Start(si))
                {
                    string output = p.StandardOutput.ReadToEnd(); p.WaitForExit(20000);
                    foreach (string line in output.Split('\n'))
                    {
                        Match m = Regex.Match(line, "^\"([^\"]+)\"");
                        if (!m.Success) continue;
                        string full = m.Groups[1].Value; string leaf = full.Substring(full.LastIndexOf('\\') + 1);
                        if (Norm(leaf) == n) add("Task", full, "Scheduled task candidate");
                    }
                }
            }
        }
        catch { }
        return found;
    }
    static void Sc(string args)
    {
        ProcessStartInfo si = new ProcessStartInfo("sc.exe", args); si.UseShellExecute = false; si.CreateNoWindow = true;
        using (Process p = Process.Start(si)) p.WaitForExit(20000);
    }
    // throws when the item could not be removed
    public static void Remove(Leftover item)
    {
        switch (item.Kind)
        {
            case "Folder": if (Directory.Exists(item.Target)) Directory.Delete(item.Target, true); break;
            case "StartupFile": if (File.Exists(item.Target)) File.Delete(item.Target); break;
            case "Registry":
                {
                    int i = item.Target.IndexOf('\\'); RegistryKey root = item.Target.Substring(0, i) == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                    root.DeleteSubKeyTree(item.Target.Substring(i + 1), false); break;
                }
            case "RunValue":
                {
                    string[] parts = item.Target.Split(new char[] { '|' }, 2);
                    using (RegistryKey k = Open(parts[0], true)) if (k != null) k.DeleteValue(parts[1], false);
                    break;
                }
            case "Service": Sc("stop \"" + item.Target + "\""); Sc("delete \"" + item.Target + "\""); break;
            case "Task":
                {
                    ProcessStartInfo si = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + item.Target + "\" /F"); si.UseShellExecute = false; si.CreateNoWindow = true;
                    using (Process p = Process.Start(si)) { p.WaitForExit(20000); if (p.ExitCode != 0) throw new IOException("schtasks could not delete the task."); }
                    break;
                }
        }
    }
}

// dark, owner-drawn list used by the pages (rows are cards, no white header)
class DarkList : ListView
{
    public bool Boxes;
    public DarkList(string[] cols, int[] widths)
    {
        View = View.Details; FullRowSelect = true; HideSelection = false; BorderStyle = BorderStyle.None; HeaderStyle = ColumnHeaderStyle.Nonclickable; MultiSelect = false;
        BackColor = Theme.Card; ForeColor = Theme.Text; Font = Ui.Reg(9.5f); OwnerDraw = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        for (int i = 0; i < cols.Length; i++) Columns.Add(cols[i], widths[i]);
        ImageList rowHeight = new ImageList(); rowHeight.ImageSize = new Size(1, 38); SmallImageList = rowHeight;   // sets the row height
        HandleCreated += delegate { Ui.DarkScroll(this); };
        DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
        {
            e.Graphics.FillRectangle(new SolidBrush(Theme.Panel), e.Bounds);
            StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center;
            using (Font f = Ui.Semi(8.25f)) e.Graphics.DrawString(e.Header.Text.ToUpperInvariant(), f, new SolidBrush(Theme.Muted), new RectangleF(e.Bounds.X + 12, e.Bounds.Y, e.Bounds.Width - 14, e.Bounds.Height), sf);
        };
        DrawItem += delegate(object s, DrawListViewItemEventArgs e) { };
        DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.SmoothingMode = SmoothingMode.AntiAlias;
            bool sel = e.Item.Selected; Rectangle rowRect = new Rectangle(0, e.Item.Bounds.Y, ClientSize.Width, e.Item.Bounds.Height);
            if (e.ColumnIndex == 0)
            {
                g.FillRectangle(new SolidBrush(sel ? Theme.PanelHi : Theme.Card), e.Bounds);
                if (sel) g.FillRectangle(new SolidBrush(Theme.Accent2), e.Bounds.X, e.Bounds.Y + 6, 3, e.Bounds.Height - 12);
            }
            else g.FillRectangle(new SolidBrush(sel ? Theme.PanelHi : Theme.Card), e.Bounds);
            using (Pen line = new Pen(Color.FromArgb(40, Theme.Line))) g.DrawLine(line, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            int x = e.Bounds.X + 12;
            if (e.ColumnIndex == 0 && Boxes)
            {
                Rectangle cb = new Rectangle(e.Bounds.X + 10, e.Bounds.Y + (e.Bounds.Height - 16) / 2, 16, 16);
                using (GraphicsPath p = Theme.Round(cb, 4)) { using (SolidBrush b = new SolidBrush(e.Item.Checked ? Theme.Accent2 : Theme.Panel)) g.FillPath(b, p); using (Pen pen = new Pen(e.Item.Checked ? Theme.Accent2 : Theme.Line)) g.DrawPath(pen, p); }
                if (e.Item.Checked) using (Pen tick = new Pen(Color.FromArgb(30, 25, 32), 2f)) g.DrawLines(tick, new Point[] { new Point(cb.X + 4, cb.Y + 8), new Point(cb.X + 7, cb.Y + 11), new Point(cb.X + 12, cb.Y + 5) });
                x = cb.Right + 10;
            }
            StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            Color tc = e.ColumnIndex == 0 ? Theme.Text : Theme.Muted;
            g.DrawString(e.SubItem.Text, Font, new SolidBrush(tc), new RectangleF(x, e.Bounds.Y, e.Bounds.Right - x - 6, e.Bounds.Height), sf);
        };
    }
}

class UninstallerPage : Panel
{
    readonly Hud hud; readonly TrayApp app;
    List<AppEntry> apps = new List<AppEntry>(); AppEntry current; List<Leftover> leftovers = new List<Leftover>();
    PInput search; DarkList list, review; Label status, title; FlowCard strip; Label stripText; VButton bYes, bNo, bMain, bRefresh, bDone;
    int mode;   // 0 apps, 1 confirm uninstall, 2 running, 3 leftovers, 4 confirm removal
    readonly SynchronizationContext ui = SynchronizationContext.Current;
    string pendingExe = "", pendingArgs = "";

    public UninstallerPage(Hud h, TrayApp a)
    {
        hud = h; app = a; BackColor = Theme.Bg;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        search = new PInput(null, "", 0, 0, 300, 38, false); search.Cue = "Search applications"; search.Box.TextChanged += delegate { Fill(); };
        title = new Label(); title.Font = Ui.Semi(10f); title.ForeColor = Theme.Text; title.BackColor = Color.Transparent; title.AutoSize = false; title.Visible = false;
        list = new DarkList(new string[] { "Application", "Version", "Publisher" }, new int[] { 380, 120, 300 });
        review = new DarkList(new string[] { "Type", "Candidate" }, new int[] { 110, 700 }); review.Boxes = true; review.CheckBoxes = true; review.Visible = false;
        status = new Label(); status.Font = Ui.Reg(8.75f); status.ForeColor = Theme.Muted; status.BackColor = Color.Transparent; status.AutoSize = false;
        bMain = Shell.Button("Uninstall", true, delegate { Ask(); }); bRefresh = Shell.Button("Refresh", false, delegate { Load(); });
        bDone = Shell.Button("Done", false, delegate { BackToApps(); }); bDone.Visible = false;
        strip = new FlowCard(""); stripText = new Label(); stripText.Font = Ui.Reg(9.25f); stripText.ForeColor = Theme.Text; stripText.BackColor = Color.Transparent; stripText.AutoSize = false;
        bYes = Shell.Button("Run uninstaller", true, delegate { Yes(); }); bNo = Shell.Button("Cancel", false, delegate { No(); });
        strip.Add(64, stripText).Add(40, bYes, bNo); strip.Visible = false;
        list.DoubleClick += delegate { Ask(); };
        Controls.Add(search); Controls.Add(title); Controls.Add(list); Controls.Add(review); Controls.Add(status); Controls.Add(bMain); Controls.Add(bRefresh); Controls.Add(bDone); Controls.Add(strip);
        Load();
    }
    void Load()
    {
        status.Text = "Reading installed applications...";
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<AppEntry> got = UninstallerCore.Apps();
            Post(delegate { apps = got; Fill(); });
        });
    }
    void Fill()
    {
        string f = search.Text.Trim(); list.BeginUpdate(); list.Items.Clear();
        foreach (AppEntry a in apps)
        {
            if (f.Length > 0 && a.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0 && a.Publisher.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
            ListViewItem row = new ListViewItem(a.Name); row.SubItems.Add(a.Version); row.SubItems.Add(a.Publisher); row.Tag = a; list.Items.Add(row);
        }
        list.EndUpdate();
        if (mode == 0) status.Text = apps.Count + " installed applications" + (f.Length > 0 ? ", " + list.Items.Count + " shown." : ".");
    }
    void Show(int m)
    {
        mode = m;
        bool appsView = m <= 2, strips = m == 1 || m == 4;
        search.Visible = appsView; list.Visible = appsView; title.Visible = !appsView; review.Visible = !appsView;
        bMain.Visible = m == 0 || m == 3; bRefresh.Visible = m == 0; bDone.Visible = m == 3;
        bMain.Text = m == 3 ? "Remove selected" : "Uninstall"; bMain.Enabled = m != 2;
        strip.Visible = strips; LayoutPage(); Invalidate(true);
    }
    void BackToApps() { Show(0); current = null; Load(); }
    bool GameRunning() { return app != null && app.ActiveGame.Length > 0; }

    void Ask()
    {
        if (mode == 3) { AskRemove(); return; }
        if (mode != 0 || list.SelectedItems.Count == 0) { if (mode == 0) status.Text = "Select an application first."; return; }
        current = (AppEntry)list.SelectedItems[0].Tag;
        if (!UninstallerCore.Command(current, out pendingExe, out pendingArgs)) { status.Text = "Windows has no registered uninstall command for " + current.Name + "."; return; }
        stripText.Text = "Run the registered uninstaller for " + current.Name + "?\n" + pendingExe + " " + pendingArgs; bYes.Text = "Run uninstaller"; bNo.Text = "Cancel";
        Show(1);
    }
    void AskRemove()
    {
        int n = review.CheckedItems.Count;
        if (n == 0) { status.Text = "Tick the leftovers you want removed first."; return; }
        stripText.Text = "Permanently remove " + n + " selected candidate(s)? This cannot be undone."; bYes.Text = "Remove"; bNo.Text = "Cancel";
        Show(4);
    }
    void No() { if (mode == 1) Show(0); else if (mode == 4) Show(3); }
    void Yes()
    {
        if (mode == 1) RunUninstall(); else if (mode == 4) RemoveChecked();
    }
    void RunUninstall()
    {
        AppEntry a = current; string exe = pendingExe, args = pendingArgs;
        Show(2); status.Text = "Running the uninstaller for " + a.Name + "...";
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool ok = false; string err = "";
            try { ok = UninstallerCore.Run(exe, args); } catch (Exception ex) { err = ex.Message; }
            List<Leftover> left = new List<Leftover>();
            if (ok) { try { left = UninstallerCore.FindLeftovers(a); } catch (Exception ex) { Log.W("uninstaller leftovers: " + ex.Message); } }
            Post(delegate
            {
                if (err.Length > 0) { Show(0); status.Text = "Could not start the uninstaller: " + err; return; }
                if (!ok) { Show(0); status.Text = "Uninstall cancelled, failed, or returned a non-success exit code."; return; }
                if (left.Count == 0) { Show(0); status.Text = "Uninstaller finished. No obvious app-specific leftovers were found for " + a.Name + "."; Load(); return; }
                leftovers = left; review.Items.Clear();
                foreach (Leftover l in left) { ListViewItem row = new ListViewItem(l.Kind); row.SubItems.Add(l.Target); row.Tag = l; review.Items.Add(row); }
                title.Text = "Leftovers of " + a.Name + " - only the ticked items are removed; shared components are never targeted automatically.";
                Show(3); status.Text = left.Count + " candidate(s) to review.";
            });
        });
    }
    void RemoveChecked()
    {
        List<ListViewItem> rows = new List<ListViewItem>(); foreach (ListViewItem r in review.CheckedItems) rows.Add(r);
        Show(2); status.Text = "Removing " + rows.Count + " item(s)...";
        List<Leftover> items = new List<Leftover>(); foreach (ListViewItem r in rows) items.Add((Leftover)r.Tag);
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<Leftover> done = new List<Leftover>(); List<string> failed = new List<string>();
            foreach (Leftover l in items) { try { UninstallerCore.Remove(l); done.Add(l); } catch (Exception ex) { failed.Add(l.Target + ": " + ex.Message); } }
            Post(delegate
            {
                foreach (ListViewItem r in rows) if (done.Contains((Leftover)r.Tag)) review.Items.Remove(r);
                Show(3); bMain.Enabled = true;
                status.Text = "Removed " + done.Count + " item(s)." + (failed.Count > 0 ? " Skipped " + failed.Count + ": " + failed[0] : "");
                if (review.Items.Count == 0) { Show(0); Load(); }
            });
        });
    }

    void LayoutPage()
    {
        int w = ClientSize.Width, h = ClientSize.Height; if (w < 100 || h < 100) return;
        int gap = Shell.S(12), btnH = Shell.S(40), barY = h - btnH, top = 0;
        search.SetBounds(0, 0, w, Shell.S(40)); title.SetBounds(0, 0, w, Shell.S(36));
        int listTop = Shell.S(52);
        int stripH = 0;
        if (strip.Visible) { strip.LayoutTo(w); strip.Location = new Point(0, barY - gap - strip.Height); stripH = strip.Height + gap; }
        Rectangle lr = new Rectangle(0, mode <= 2 ? listTop : Shell.S(40), w, Math.Max(60, barY - gap - stripH - (mode <= 2 ? listTop : Shell.S(40))));
        list.Bounds = lr; review.Bounds = lr;
        int bw = Shell.S(150);
        bMain.SetBounds(w - bw, barY, bw, btnH);
        bRefresh.SetBounds(w - bw * 2 - gap, barY, bw, btnH); bDone.SetBounds(w - bw * 2 - gap, barY, bw, btnH);
        status.SetBounds(0, barY, Math.Max(100, w - bw * 2 - gap * 3), btnH);
        status.TextAlign = ContentAlignment.MiddleLeft;
        // column widths follow the window
        if (list.Columns.Count == 3) { int pub = Math.Max(160, w / 4), ver = Shell.S(120); list.Columns[0].Width = Math.Max(160, w - pub - ver - 6); list.Columns[1].Width = ver; list.Columns[2].Width = pub; }
        if (review.Columns.Count == 2) { review.Columns[0].Width = Shell.S(110); review.Columns[1].Width = Math.Max(160, w - Shell.S(110) - 6); }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutPage(); }
    void Post(Action a) { if (IsDisposed) return; if (IsHandleCreated) BeginInvoke(a); else if (ui != null) ui.Post(delegate { a(); }, null); }
}
