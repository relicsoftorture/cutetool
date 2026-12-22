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

// chip grid for choosing CPUs (replaces the white CheckedListBox): one rounded chip per logical processor
class CoreGrid : Control
{
    public sealed class ItemSet
    {
        readonly CoreGrid g; public ItemSet(CoreGrid grid) { g = grid; }
        public int Count { get { return g.labels.Count; } }
        public void Add(string label) { Add(label, false); }
        public void Add(string label, bool on) { g.labels.Add(label); g.on.Add(on); g.Relayout(); g.Invalidate(); }
    }
    public readonly ItemSet Items;
    readonly List<string> labels = new List<string>(); readonly List<bool> on = new List<bool>();
    public event EventHandler Toggled;
    int hover = -1, scroll;
    public CoreGrid()
    {
        Items = new ItemSet(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Card; Font = Ui.Reg(9f);
    }
    public bool Loading;   // set while code fills the grid (no Toggled event)
    public void SetItemChecked(int i, bool v) { if (i >= 0 && i < on.Count && on[i] != v) { on[i] = v; Invalidate(); } }
    public bool GetItemChecked(int i) { return i >= 0 && i < on.Count && on[i]; }
    public int CheckedCount { get { int n = 0; foreach (bool b in on) if (b) n++; return n; } }
    public int ChipWidth = 112, ChipHeight = 32, Spacing = 8;   // unscaled px
    public bool AutoHeight;   // grow to show every row: no inner scrollbar (the page around it scrolls instead)
    bool adjusting;
    public bool Fit;   // shrink the chips (down to a minimum) so every P-core row and E-core row fits on one line
    int ChipW
    {
        get
        {
            int w = Shell.S(ChipWidth);
            if (!Fit || labels.Count == 0 || Width < 100) return w;
            int p = 0, e = 0, o = 0; for (int i = 0; i < labels.Count; i++) { int k = Cls(i); if (k == 0) p++; else if (k == 1) e++; else o++; }
            int n = Math.Max(1, Math.Max(p, Math.Max(e, o)));
            int fit = (Width - Gap) / n - Gap;
            return Math.Max(Math.Min(w, Shell.S(70)), Math.Min(w, fit));
        }
    }
    int ChipH { get { return Shell.S(ChipHeight); } }
    int Gap { get { return Shell.S(Spacing); } }
    int Cols { get { return Math.Max(1, (Width - Gap) / (ChipW + Gap)); } }
    // P-cores and E-cores (read from the labels) each start on their own row
    readonly List<Point> cells = new List<Point>(); int rowCount;
    int Cls(int i) { string l = labels[i]; return l.Contains("E-core") ? 1 : (l.Contains("P-core") ? 0 : -1); }
    void Relayout()
    {
        cells.Clear(); int c = 0, r = 0, prev = int.MinValue, cols = Cols;
        for (int i = 0; i < labels.Count; i++) { int k = Cls(i); if (i > 0 && k != prev && c > 0) { c = 0; r++; } if (c >= cols) { c = 0; r++; } cells.Add(new Point(c, r)); c++; prev = k; }
        rowCount = cells.Count == 0 ? 0 : cells[cells.Count - 1].Y + 1;
        if (AutoHeight && !adjusting && rowCount > 0)
        {
            int want = Gap + rowCount * (ChipH + Gap);
            if (Height != want) { adjusting = true; try { Height = want; } finally { adjusting = false; } }
        }
    }
    public void FitNow() { Relayout(); Invalidate(); }
    int Rows { get { if (cells.Count != labels.Count) Relayout(); return rowCount; } }
    int Content { get { return Gap + Rows * (ChipH + Gap); } }
    int MaxScroll { get { return Math.Max(0, Content - Height); } }
    Rectangle Chip(int i) { if (cells.Count != labels.Count) Relayout(); int c = cells[i].X, r = cells[i].Y; return new Rectangle(Gap + c * (ChipW + Gap), Gap + r * (ChipH + Gap) - scroll, ChipW, ChipH); }
    int At(Point p) { for (int i = 0; i < labels.Count; i++) if (Chip(i).Contains(p)) return i; return -1; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card);
        StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center; sf.FormatFlags = StringFormatFlags.NoWrap; sf.Trimming = StringTrimming.EllipsisCharacter;
        for (int i = 0; i < labels.Count; i++)
        {
            Rectangle r = Chip(i); if (r.Bottom < 0 || r.Y > Height) continue;
            using (GraphicsPath p = Theme.Round(new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), 8 * Ui.K(g)))
            {
                if (on[i]) { using (SolidBrush b = new SolidBrush(Color.FromArgb(i == hover ? 255 : 235, Theme.Accent))) g.FillPath(b, p); }
                else { using (SolidBrush b = new SolidBrush(i == hover ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p); using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p); }
            }
            int cls = Cls(i);
            if (cls >= 0) using (SolidBrush dot = new SolidBrush(on[i] ? Theme.Bg : (cls == 0 ? Theme.Accent : Theme.Low))) g.FillEllipse(dot, r.Right - Shell.S(12), r.Y + Shell.S(6), Shell.S(5), Shell.S(5));   // P-core: accent dot, E-core: muted dot
            using (Font cf = (Fit && ChipW < Shell.S(94)) ? Ui.Reg(8f) : null) g.DrawString(labels[i], cf ?? Font, new SolidBrush(on[i] ? Theme.Bg : Theme.Text), r, sf);
        }
        if (MaxScroll > 0) { int h = Math.Max(Shell.S(24), Height * Height / Content); int y = (int)((long)(Height - h) * scroll / MaxScroll); using (GraphicsPath p = Theme.Round(new RectangleF(Width - Shell.S(7), y + 2, Shell.S(4), h - 4), Shell.S(2))) g.FillPath(new SolidBrush(Color.FromArgb(110, Theme.Accent)), p); }
    }
    protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.Location); if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseWheel(MouseEventArgs e) { scroll = Math.Max(0, Math.Min(MaxScroll, scroll - Math.Sign(e.Delta) * (ChipH + Gap))); Invalidate(); base.OnMouseWheel(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus(); int i = At(e.Location);
        if (i >= 0) { on[i] = !on[i]; Invalidate(); if (!Loading && Toggled != null) Toggled(this, EventArgs.Empty); }
        base.OnMouseDown(e);
    }
    protected override void OnResize(EventArgs e) { Relayout(); scroll = Math.Max(0, Math.Min(scroll, MaxScroll)); base.OnResize(e); }
}

sealed class RowItem { public string[] Cells; public object Tag; public bool Checked; public Image Icon; public Color Badge = Color.Empty; public int BadgeCol = -1; public RowItem(object tag, params string[] cells) { Tag = tag; Cells = cells; } }

// fully custom-painted list (header, rows, tick boxes, thin scrollbar): no native grid lines or white scrollbars
class RowList : Control, IWheelOwner
{
    public bool WantsWheel(int delta) { return MaxScroll > 0 && (delta > 0 ? scroll > 0 : scroll < MaxScroll); }
    public readonly List<RowItem> Items = new List<RowItem>();
    public bool Boxes, Sortable; public event Action<int, int> Moved; int grab = -1, grabTo = -1;   // Sortable: rows can be dragged to another place
    public event EventHandler SelectionChanged, RowActivated, CheckChanged;
    readonly string[] cols; readonly int[] fixedW;   // fixedW[i] > 0 = unscaled px, 0 = takes the rest (first such column)
    int sel = -1, hover = -1, scroll, dragY = -1, dragScroll;
    public RowList(string[] columns, int[] fixedWidths)
    {
        cols = columns; fixedW = fixedWidths;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Card; Font = Ui.Reg(9.5f); TabStop = true;
    }
    int RowH { get { return Shell.S(38); } }
    int HeadH { get { return Shell.S(34); } }
    int Content { get { return Items.Count * RowH; } }
    int View { get { return Math.Max(0, Height - HeadH); } }
    int MaxScroll { get { return Math.Max(0, Content - View); } }
    bool Bar { get { return MaxScroll > 0; } }
    public int SelectedIndex { get { return sel; } set { SetSel(value, true); } }
    public RowItem Selected { get { return sel >= 0 && sel < Items.Count ? Items[sel] : null; } }
    public List<RowItem> Checked() { List<RowItem> l = new List<RowItem>(); foreach (RowItem r in Items) if (r.Checked) l.Add(r); return l; }
    public void SetItems(IEnumerable<RowItem> items) { Items.Clear(); Items.AddRange(items); sel = -1; hover = -1; scroll = Math.Min(scroll, MaxScroll); Invalidate(); }
    public void RemoveItem(RowItem r) { Items.Remove(r); sel = -1; hover = -1; scroll = Math.Min(scroll, MaxScroll); Invalidate(); }
    void SetSel(int i, bool ensure)
    {
        if (i >= Items.Count) i = Items.Count - 1; if (i < -1) i = -1;
        sel = i;
        if (ensure && i >= 0 && View >= RowH) { int top = i * RowH, bot = top + RowH; if (top < scroll) scroll = top; else if (bot > scroll + View) scroll = bot - View; scroll = Math.Max(0, Math.Min(scroll, MaxScroll)); }
        Invalidate(); if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
    }
    int[] Widths(int w)
    {
        int[] r = new int[cols.Length]; int used = 0, flex = -1;
        for (int i = 0; i < cols.Length; i++) { if (fixedW[i] > 0) { r[i] = Shell.S(fixedW[i]); used += r[i]; } else if (flex < 0) flex = i; }
        if (flex < 0) return r;
        // a small window: every column gives up some width, so the last one is not cut off
        int need = Math.Max(Shell.S(150), w * 3 / 10); if (w - used < Shell.S(150) && used > 0 && w > need) { int left = w - need; for (int i = 0; i < r.Length; i++) if (i != flex) r[i] = (int)((long)r[i] * left / used); used = 0; for (int i = 0; i < r.Length; i++) if (i != flex) used += r[i]; }
        r[flex] = Math.Max(Shell.S(120), w - used);
        return r;
    }
    int RowAt(int y) { if (y < HeadH) return -1; int i = (y - HeadH + scroll) / RowH; return i >= 0 && i < Items.Count ? i : -1; }
    Rectangle Thumb()
    {
        int track = View - 8; int h = Math.Max(Shell.S(30), (int)((long)track * View / Math.Max(1, Content)));
        int y = HeadH + 4 + (MaxScroll == 0 ? 0 : (int)((long)(track - h) * scroll / MaxScroll));
        return new Rectangle(Width - Shell.S(9), y, Shell.S(5), h);
    }
    Rectangle BoxRect(int rowTop) { int s = Shell.S(16); return new Rectangle(Shell.S(12), rowTop + (RowH - s) / 2, s, s); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(Theme.Card);
        int w = Width - (Bar ? Shell.S(12) : 0); int[] cw = Widths(w);
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        g.SetClip(new Rectangle(0, HeadH, Width, Math.Max(0, Height - HeadH)));
        for (int i = 0; i < Items.Count; i++)
        {
            int y = HeadH + i * RowH - scroll; if (y + RowH < HeadH || y > Height) continue;
            RowItem it = Items[i]; Rectangle row = new Rectangle(0, y, w, RowH);
            if (i == sel) g.FillRectangle(new SolidBrush(Theme.PanelHi), row);
            else if (i == hover) g.FillRectangle(new SolidBrush(Color.FromArgb(70, Theme.PanelHi)), row);
            if (i == sel) g.FillRectangle(new SolidBrush(Theme.Accent), 0, y + Shell.S(7), Shell.S(3), RowH - Shell.S(14));
            using (Pen line = new Pen(Color.FromArgb(40, Theme.Line))) g.DrawLine(line, Shell.S(10), y + RowH - 1, w - Shell.S(10), y + RowH - 1);
            int x = 0;
            for (int c = 0; c < cols.Length; c++)
            {
                int tx = x + Shell.S(14);
                if (c == 0 && Boxes)
                {
                    Rectangle cb = BoxRect(y);
                    using (GraphicsPath p = Theme.Round(cb, 4 * Ui.K(g)))
                    {
                        using (SolidBrush b = new SolidBrush(it.Checked ? Theme.Accent : Theme.Panel)) g.FillPath(b, p);
                        using (Pen pen = new Pen(it.Checked ? Theme.Accent : Theme.Line)) g.DrawPath(pen, p);
                    }
                    if (it.Checked) using (Pen tick = new Pen(Theme.Bg, 2f)) g.DrawLines(tick, new PointF[] { new PointF(cb.X + cb.Width * 0.25f, cb.Y + cb.Height * 0.52f), new PointF(cb.X + cb.Width * 0.44f, cb.Y + cb.Height * 0.72f), new PointF(cb.X + cb.Width * 0.76f, cb.Y + cb.Height * 0.3f) });
                    tx = cb.Right + Shell.S(10);
                }
                if (c == 0 && it.Icon != null) { int q = Shell.S(20); g.DrawImage(it.Icon, new Rectangle(tx, y + (RowH - q) / 2, q, q)); tx += q + Shell.S(9); }
                string t = c < it.Cells.Length ? it.Cells[c] : "";
                if (c == it.BadgeCol) using (SolidBrush dot = new SolidBrush(it.Badge)) { float q = Shell.F(8); g.FillEllipse(dot, tx, y + (RowH - q) / 2f, q, q); tx += Shell.S(15); }
                g.DrawString(t, Font, new SolidBrush(c == 0 ? Theme.Text : Theme.Muted), new RectangleF(tx, y, Math.Max(10, x + cw[c] - tx - Shell.S(8)), RowH), sf);
                x += cw[c];
            }
        }
        if (grab >= 0 && grabTo >= 0) using (Pen ln = new Pen(Theme.Accent2, Shell.F(2))) { int ly = HeadH + grabTo * RowH - scroll + (grabTo > grab ? RowH : 0); g.DrawLine(ln, Shell.S(6), ly, w - Shell.S(6), ly); }
        g.ResetClip();
        // header
        g.FillRectangle(new SolidBrush(Theme.Panel), 0, 0, Width, HeadH);
        { int x = 0; using (Font hf = Ui.Semi(8f)) for (int c = 0; c < cols.Length; c++) { int tx = x + Shell.S(14) + (c == 0 && Boxes ? Shell.S(26) : 0); g.DrawString(cols[c], hf, new SolidBrush(Theme.Muted), new RectangleF(tx, 0, cw[c] - Shell.S(16), HeadH), sf); x += cw[c]; } }
        if (Items.Count == 0) { using (StringFormat c = new StringFormat()) { c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center; g.DrawString(EmptyText, Font, new SolidBrush(Theme.Muted), new RectangleF(0, HeadH, Width, Height - HeadH), c); } }
        if (Bar) { Rectangle t = Thumb(); using (GraphicsPath p = Theme.Round(t, t.Width / 2f)) g.FillPath(new SolidBrush(Color.FromArgb(dragY >= 0 ? 200 : 110, Theme.Accent)), p); }
    }
    public string EmptyText = "";
    protected override void OnMouseWheel(MouseEventArgs e) { scroll = Math.Max(0, Math.Min(MaxScroll, scroll - Math.Sign(e.Delta) * RowH * 2)); Invalidate(); base.OnMouseWheel(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragY >= 0) { int track = View - 8 - Thumb().Height; if (track > 0) { scroll = Math.Max(0, Math.Min(MaxScroll, dragScroll + (int)((long)(e.Y - dragY) * MaxScroll / track))); Invalidate(); } return; }
        if (grab >= 0 && e.Button == MouseButtons.Left) { int to = Math.Max(0, Math.Min(Items.Count - 1, (e.Y - HeadH + scroll) / RowH)); if (to != grabTo) { grabTo = to; Invalidate(); } return; }
        int h = e.X < Width - Shell.S(14) || !Bar ? RowAt(e.Y) : -1;
        if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (dragY >= 0) { dragY = -1; Invalidate(); } if (grab >= 0) { int f = grab, to = grabTo; grab = grabTo = -1; Invalidate(); if (to >= 0 && to != f && Moved != null) Moved(f, to); } base.OnMouseUp(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus(); if (Sortable && e.Button == MouseButtons.Left) grab = RowAt(e.Y);
        if (Bar && e.X >= Width - Shell.S(14) && e.Y >= HeadH) { Rectangle t = Thumb(); if (t.Contains(new Point(t.X, e.Y))) { dragY = e.Y; dragScroll = scroll; } else { scroll = Math.Max(0, Math.Min(MaxScroll, scroll + (e.Y < t.Y ? -View : View))); } Invalidate(); return; }
        int i = RowAt(e.Y);
        if (i >= 0)
        {
            if (Boxes && e.X < BoxRect(HeadH + i * RowH - scroll).Right + Shell.S(8)) { Items[i].Checked = !Items[i].Checked; Invalidate(); if (CheckChanged != null) CheckChanged(this, EventArgs.Empty); }
            SetSel(i, false);
        }
        base.OnMouseDown(e);
    }
    protected override void OnDoubleClick(EventArgs e) { if (sel >= 0 && !Boxes && RowActivated != null) RowActivated(this, EventArgs.Empty); base.OnDoubleClick(e); }
    protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.PageUp || k == Keys.PageDown || k == Keys.Home || k == Keys.End || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Down) SetSel(sel < 0 ? 0 : sel + 1, true);
        else if (e.KeyCode == Keys.Up) SetSel(sel < 0 ? 0 : sel - 1, true);
        else if (e.KeyCode == Keys.PageDown) SetSel(sel + Math.Max(1, View / RowH), true);
        else if (e.KeyCode == Keys.PageUp) SetSel(sel - Math.Max(1, View / RowH), true);
        else if (e.KeyCode == Keys.Home) SetSel(0, true);
        else if (e.KeyCode == Keys.End) SetSel(Items.Count - 1, true);
        else if (e.KeyCode == Keys.Space && Boxes && sel >= 0) { Items[sel].Checked = !Items[sel].Checked; Invalidate(); if (CheckChanged != null) CheckChanged(this, EventArgs.Empty); }
        else if (e.KeyCode == Keys.Enter && sel >= 0 && RowActivated != null) RowActivated(this, EventArgs.Empty);
        base.OnKeyDown(e);
    }
    protected override void OnResize(EventArgs e) { scroll = Math.Max(0, Math.Min(scroll, MaxScroll)); base.OnResize(e); }
}

class UninstallerPage : Panel
{
    readonly Hud hud; readonly TrayApp app;
    List<AppEntry> apps = new List<AppEntry>(); AppEntry current; List<Leftover> leftovers = new List<Leftover>();
    PInput search; RowList list, review; Label status, title; FlowCard strip; Label stripText; VButton bYes, bNo, bMain, bRefresh, bDone;
    int mode;   // 0 apps, 1 confirm uninstall, 2 running, 3 leftovers, 4 confirm removal
    readonly SynchronizationContext ui = SynchronizationContext.Current;
    string pendingExe = "", pendingArgs = "";

    public UninstallerPage(Hud h, TrayApp a)
    {
        hud = h; app = a; BackColor = Theme.Bg;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        search = new PInput(null, "", 0, 0, 300, 38, false); search.Cue = "Search applications"; search.Box.TextChanged += delegate { Fill(); };
        title = new Label(); title.Font = Ui.Semi(10f); title.ForeColor = Theme.Text; title.BackColor = Color.Transparent; title.AutoSize = false; title.Visible = false;
        list = new RowList(new string[] { "Application", "Version", "Publisher" }, new int[] { 0, 130, 260 }); list.EmptyText = "Reading installed applications...";
        review = new RowList(new string[] { "Type", "Candidate" }, new int[] { 150, 0 }); review.Boxes = true; review.Visible = false;
        status = new Label(); status.Font = Ui.Reg(8.75f); status.ForeColor = Theme.Muted; status.BackColor = Color.Transparent; status.AutoSize = false;
        bMain = Shell.Button("Uninstall", true, delegate { Ask(); }); bRefresh = Shell.Button("Refresh", false, delegate { Load(); });
        bDone = Shell.Button("Done", false, delegate { BackToApps(); }); bDone.Visible = false;
        strip = new FlowCard(""); stripText = new Label(); stripText.Font = Ui.Reg(9.25f); stripText.ForeColor = Theme.Text; stripText.BackColor = Color.Transparent; stripText.AutoSize = false;
        bYes = Shell.Button("Run uninstaller", true, delegate { Yes(); }); bNo = Shell.Button("Cancel", false, delegate { No(); });
        strip.Add(64, stripText).Add(40, bYes, bNo); strip.Visible = false;
        list.RowActivated += delegate { Ask(); };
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
        string f = search.Text.Trim(); List<RowItem> rows = new List<RowItem>();
        foreach (AppEntry a in apps)
        {
            if (f.Length > 0 && a.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0 && a.Publisher.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
            rows.Add(new RowItem(a, a.Name, a.Version, a.Publisher));
        }
        list.EmptyText = apps.Count == 0 ? "No installed applications found." : "Nothing matches the search.";
        list.SetItems(rows);
        if (mode == 0) status.Text = apps.Count + " installed applications" + (f.Length > 0 ? ", " + rows.Count + " shown." : ".");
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
        if (mode != 0 || list.Selected == null) { if (mode == 0) status.Text = "Select an application first."; return; }
        current = (AppEntry)list.Selected.Tag;
        if (!UninstallerCore.Command(current, out pendingExe, out pendingArgs)) { status.Text = "Windows has no registered uninstall command for " + current.Name + "."; return; }
        stripText.Text = "Run the registered uninstaller for " + current.Name + "?\n" + pendingExe + " " + pendingArgs; bYes.Text = "Run uninstaller"; bNo.Text = "Cancel";
        Show(1);
    }
    void AskRemove()
    {
        int n = review.Checked().Count;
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
                leftovers = left; List<RowItem> lr = new List<RowItem>();
                foreach (Leftover l in left) lr.Add(new RowItem(l, l.Kind, l.Target));
                review.SetItems(lr);
                title.Text = "Leftovers of " + a.Name + " - only the ticked items are removed; shared components are never targeted automatically.";
                Show(3); status.Text = left.Count + " candidate(s) to review.";
            });
        });
    }
    void RemoveChecked()
    {
        List<RowItem> rows = review.Checked();
        Show(2); status.Text = "Removing " + rows.Count + " item(s)...";
        List<Leftover> items = new List<Leftover>(); foreach (RowItem r in rows) items.Add((Leftover)r.Tag);
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<Leftover> done = new List<Leftover>(); List<string> failed = new List<string>();
            foreach (Leftover l in items) { try { UninstallerCore.Remove(l); done.Add(l); } catch (Exception ex) { failed.Add(l.Target + ": " + ex.Message); } }
            Post(delegate
            {
                foreach (RowItem r in rows) if (done.Contains((Leftover)r.Tag)) review.RemoveItem(r);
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
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutPage(); }
    void Post(Action a) { if (IsDisposed) return; if (IsHandleCreated) BeginInvoke(a); else if (ui != null) ui.Post(delegate { a(); }, null); }
}
