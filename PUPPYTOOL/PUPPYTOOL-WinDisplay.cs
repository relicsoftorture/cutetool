// PUPPYTOOL-WinDisplay.cs - Windows display settings page (C# 5): resolution, refresh rate, orientation, primary display,
// scaling (DPI) and the graphics driver's scaling mode, next to the EDID editor. Uses the documented Win32 display calls;
// the DPI call is the undocumented DisplayConfig request that Windows' own Settings app uses, so it falls back to Settings.
// Nothing here touches a game: the page refuses to change anything while a game is running.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class WinScreen
{
    public string Gdi = "", Name = ""; public bool Primary; public int X, Y, W, H, Hz, Orient; public byte[] Path;
    public int DpiMin = -1, DpiCur = -1, DpiMax = -1, DpiRec = -1;   // indexes into WinDisp.Dpi (-1 = unknown)
    public override string ToString() { return (Name.Length > 0 ? Name : Gdi) + (Primary ? " (primary)" : ""); }
}

static class WinDisp
{
    public static readonly int[] Dpi = new int[] { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] pathArr, ref uint modes, byte[] modeArr, IntPtr topo);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] packet);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string dev, int mode, byte[] devmode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string dev, byte[] devmode, IntPtr hwnd, uint flags, IntPtr lParam);

    static string WStr(byte[] b, int off, int chars) { string x = Encoding.Unicode.GetString(b, off, chars * 2); int z = x.IndexOf('\0'); return z >= 0 ? x.Substring(0, z) : x; }
    static byte[] Pkt(int type, int size, byte[] path, int adapterOff, int idOff)
    {
        byte[] p = new byte[size];
        BitConverter.GetBytes(type).CopyTo(p, 0); BitConverter.GetBytes((uint)size).CopyTo(p, 4);
        Array.Copy(path, adapterOff, p, 8, 8); Array.Copy(path, idOff, p, 16, 4);
        return p;
    }
    public static byte[] NewMode() { byte[] dm = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(dm, 68); return dm; }
    public static int I(byte[] b, int off) { return BitConverter.ToInt32(b, off); }
    public static void Put(byte[] b, int off, int v) { BitConverter.GetBytes(v).CopyTo(b, off); }

    // DEVMODE (UTF-16) byte offsets: fields 72, position 76/80, orientation 84, bits 168, width 172, height 176, refresh 184
    public static byte[] Current(string gdi) { byte[] dm = NewMode(); return EnumDisplaySettingsW(gdi, -1, dm) ? dm : null; }

    public static List<WinScreen> Screens()
    {
        List<WinScreen> list = new List<WinScreen>();
        try
        {
            uint np, nm;
            if (GetDisplayConfigBufferSizes(2, out np, out nm) != 0 || np == 0) return list;
            byte[] paths = new byte[np * 72], modes = new byte[nm * 64];
            if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return list;
            for (int i = 0; i < np; i++)
            {
                byte[] path = new byte[72]; Array.Copy(paths, i * 72, path, 0, 72);
                WinScreen s = new WinScreen(); s.Path = path;
                byte[] sn = Pkt(1, 84, path, 0, 8); if (DisplayConfigGetDeviceInfo(sn) == 0) s.Gdi = WStr(sn, 20, 32);
                byte[] tn = Pkt(2, 420, path, 20, 28); if (DisplayConfigGetDeviceInfo(tn) == 0) s.Name = WStr(tn, 36, 64);
                if (s.Gdi.Length == 0) continue;
                if (s.Name.Length == 0) s.Name = "Display " + (list.Count + 1);
                byte[] dm = Current(s.Gdi);
                if (dm != null) { s.W = I(dm, 172); s.H = I(dm, 176); s.Hz = I(dm, 184); s.X = I(dm, 76); s.Y = I(dm, 80); s.Orient = I(dm, 84); s.Primary = s.X == 0 && s.Y == 0; }
                ReadDpi(s);
                list.Add(s);
            }
        }
        catch { }
        return list;
    }

    // every 32-bit mode the driver offers for this display: width, height, refresh
    public static List<int[]> Modes(string gdi)
    {
        List<int[]> l = new List<int[]>();
        try
        {
            for (int m = 0; m < 4000; m++)
            {
                byte[] x = NewMode(); if (!EnumDisplaySettingsW(gdi, m, x)) break;
                if (I(x, 168) != 32) continue;
                int w = I(x, 172), h = I(x, 176), hz = I(x, 184); bool have = false;
                foreach (int[] e in l) if (e[0] == w && e[1] == h && e[2] == hz) { have = true; break; }
                if (!have) l.Add(new int[] { w, h, hz });
            }
        }
        catch { }
        return l;
    }

    // ---- mode changes (documented ChangeDisplaySettingsEx: test first, then save to the registry)
    public static string SetMode(string gdi, int w, int h, int hz, int orient, byte[] baseMode)
    {
        byte[] dm = (byte[])baseMode.Clone();
        Put(dm, 172, w); Put(dm, 176, h); Put(dm, 184, hz); Put(dm, 84, orient);
        Put(dm, 72, 0x80000 | 0x100000 | 0x400000 | 0x80 | 0x20 | 0x40000);   // width, height, refresh, orientation, position, bits
        int t = ChangeDisplaySettingsExW(gdi, dm, IntPtr.Zero, 2, IntPtr.Zero);
        if (t != 0) return "Windows says this mode is not supported (code " + t + ").";
        int r = ChangeDisplaySettingsExW(gdi, dm, IntPtr.Zero, 1, IntPtr.Zero);
        return r == 0 ? "" : (r == 1 ? "Windows needs a restart to apply this mode." : "Windows could not apply this mode (code " + r + ").");
    }
    public static int Restore(string gdi, byte[] dm)
    {
        try { Put(dm, 72, I(dm, 72) | 0x80000 | 0x100000 | 0x400000 | 0x80 | 0x20 | 0x40000); return ChangeDisplaySettingsExW(gdi, dm, IntPtr.Zero, 1, IntPtr.Zero); } catch { return -1; }
    }
    public static string MakePrimary(WinScreen target, List<WinScreen> all)
    {
        int px = target.X, py = target.Y;
        foreach (WinScreen s in all)
        {
            byte[] dm = Current(s.Gdi); if (dm == null) continue;
            Put(dm, 72, I(dm, 72) | 0x20); Put(dm, 76, I(dm, 76) - px); Put(dm, 80, I(dm, 80) - py);
            uint flags = 0x1 | 0x10000000 | (s == target ? 0x10u : 0u);   // update registry, no reset yet, set primary
            int r = ChangeDisplaySettingsExW(s.Gdi, dm, IntPtr.Zero, flags, IntPtr.Zero);
            if (r != 0) return "Windows refused to move " + s + " (code " + r + ").";
        }
        int fin = ChangeDisplaySettingsExW(null, null, IntPtr.Zero, 0, IntPtr.Zero);
        return fin == 0 ? "" : "Windows could not apply the new layout (code " + fin + ").";
    }

    // ---- scaling (DPI). Request types -3 / -4 are the undocumented get/set DPI scale of Windows 10 and 11.
    public static void ReadDpi(WinScreen s)
    {
        try
        {
            byte[] p = Pkt(-3, 32, s.Path, 0, 8);
            if (DisplayConfigGetDeviceInfo(p) != 0) return;
            int min = BitConverter.ToInt32(p, 20), cur = BitConverter.ToInt32(p, 24), max = BitConverter.ToInt32(p, 28);
            int rec = -min; if (rec < 0 || rec >= Dpi.Length) return;
            s.DpiRec = rec; s.DpiMin = 0; s.DpiCur = rec + cur; s.DpiMax = Math.Min(Dpi.Length - 1, rec + max);
            if (s.DpiCur < 0 || s.DpiCur >= Dpi.Length) { s.DpiRec = s.DpiCur = s.DpiMax = s.DpiMin = -1; }
        }
        catch { }
    }
    public static string SetDpi(WinScreen s, int index)
    {
        try
        {
            if (s.DpiRec < 0) return "Windows did not report scaling for this display; use Windows display settings.";
            byte[] p = Pkt(-4, 24, s.Path, 0, 8); BitConverter.GetBytes(index - s.DpiRec).CopyTo(p, 20);
            int r = DisplayConfigSetDeviceInfo(p);
            return r == 0 ? "" : "Windows refused the scaling change (code " + r + "); use Windows display settings.";
        }
        catch (Exception ex) { return "Scaling could not be changed here (" + ex.Message + "); use Windows display settings."; }
    }

    // ---- graphics driver scaling mode (per monitor configuration)
    public const string ConfigRoot = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers\Configuration";
    public static readonly string[] ScalingNames = new string[] { "Identity", "Centred (no scaling)", "Full screen (stretch)", "Keep aspect ratio" };
    public static readonly int[] ScalingValues = new int[] { 1, 2, 3, 4 };
    public static List<string[]> ScalingConfigs()
    {
        List<string[]> l = new List<string[]>();
        try
        {
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(ConfigRoot))
            {
                if (root == null) return l;
                foreach (string id in root.GetSubKeyNames())
                    using (RegistryKey k = root.OpenSubKey(id + @"\00\00"))
                    {
                        if (k == null) continue;
                        object v = k.GetValue("Scaling"); if (!(v is int)) continue;
                        l.Add(new string[] { id, ((int)v).ToString(CultureInfo.InvariantCulture) });
                    }
            }
        }
        catch { }
        return l;
    }
    public static string ScalingName(int v) { for (int i = 0; i < ScalingValues.Length; i++) if (ScalingValues[i] == v) return ScalingNames[i]; return "Value " + v; }
    public static string SetScaling(string id, int value)
    {
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(ConfigRoot + "\\" + id + @"\00\00", true))
                if (k != null) { k.SetValue("Scaling", value, RegistryValueKind.DWord); return ""; }
        }
        catch { }
        string e = Elevated.Run("reg add \"HKLM\\" + ConfigRoot + "\\" + id + "\\00\\00\" /v Scaling /t REG_DWORD /d " + value + " /f");
        return e;
    }
}

class WinDisplayPage : ToolPage
{
    readonly Hud hud; readonly TrayApp app;
    List<WinScreen> screens = new List<WinScreen>();
    ChoiceList lbScreen; DarkCombo cRes, cHz, cDpi, cScale; PSeg orient; RowList rlScale;
    List<int[]> modes = new List<int[]>(); List<int> resIx = new List<int>();   // resolution list: indexes into modes
    FlowCard confirm; Label confirmText; VButton bYes, bNo; int left; System.Windows.Forms.Timer clock;
    WinScreen revertScreen; byte[] revertMode; bool loading;

    public WinDisplayPage(Hud h, TrayApp a)
    {
        hud = h; app = a;
        screens = WinDisp.Screens();
        confirm = Flow.Card("Confirm"); confirm.SetShown(false);
        confirmText = new Label(); confirmText.Font = Ui.Reg(9.25f); confirmText.ForeColor = Theme.Text; confirmText.BackColor = Color.Transparent; confirmText.AutoSize = false;
        bYes = Shell.Button("Keep changes", true, delegate { Keep(); }); bNo = Shell.Button("Revert now", false, delegate { Revert(); });
        confirm.Add(64, confirmText).Add(40, bYes, bNo);

        lbScreen = new ChoiceList();
        foreach (WinScreen s in screens) lbScreen.Items.Add(new string[] { s.ToString(), s.Gdi + "  ·  " + s.W + " x " + s.H + " @ " + s.Hz + " Hz" + (s.DpiCur >= 0 ? "  ·  " + WinDisp.Dpi[s.DpiCur] + "% scale" : "") });
        FlowCard dc = Flow.Card("Display");
        dc.Add(Math.Max(1, Math.Min(3, screens.Count)) * 60 - 6, lbScreen);
        if (screens.Count == 0) dc.Add(30, LookUi.Note("Windows did not report any active display."));

        cRes = new DarkCombo(); cHz = new DarkCombo(); orient = new PSeg(null, new string[] { "Landscape", "Portrait", "Landscape (flipped)", "Portrait (flipped)" }, 0, 0, 0, 100);
        FlowCard mc = Flow.Card("Resolution, refresh rate and orientation");
        mc.Add(18, LookUi.Note("Resolution"), LookUi.Note("Refresh rate")); mc.Add(38, cRes, cHz); mc.Add(38, orient);
        mc.Add(40, Shell.Button("Apply mode", true, delegate { ApplyMode(); }), Shell.Button("Make this the primary display", false, delegate { MakePrimary(); }));
        mc.Add(46, LookUi.Note("Only modes the graphics driver offers are listed, and the driver builds that list from the monitor's EDID. To add a mode, use the Display Editor, then come back here. Every change is tested first and reverts by itself after 15 seconds unless you keep it."));

        cDpi = new DarkCombo();
        FlowCard sc = Flow.Card("Scaling");
        sc.Add(18, LookUi.Note("Text, apps and other items")); sc.Add(38, cDpi);
        sc.Add(40, Shell.Button("Apply scaling", true, delegate { ApplyDpi(); }), Shell.Button("Windows display settings", false, delegate { Open("ms-settings:display"); }), Shell.Button("Advanced display", false, delegate { Open("ms-settings:display-advanced"); }));
        sc.Add(46, LookUi.Note("Uses the same request as Windows' Settings app (undocumented), so it is untested here: if it is refused, use Windows display settings. Some apps need to be restarted or you need to sign out to pick up a new scale."));

        FlowCard gc = Flow.Card("Graphics driver scaling");
        rlScale = new RowList(new string[] { "Monitor configuration", "Scaling" }, new int[] { 0, 190 });
        gc.Add(120, rlScale);
        cScale = new DarkCombo(); foreach (string n in WinDisp.ScalingNames) cScale.Items.Add(n); cScale.SelectedIndex = 2;
        gc.Add(38, cScale);
        gc.Add(40, Shell.Button("Set for the selected row", true, delegate { SetScaling(false); }), Shell.Button("Set for all", false, delegate { SetScaling(true); }));
        gc.Add(60, LookUi.Note("This is how the GPU fits a lower resolution onto the panel (stretch, keep aspect, or centre with bars). It is stored per monitor configuration and takes effect after the next mode change or restart. NVIDIA's own 'perform scaling on GPU / display' switch lives in the NVIDIA Control Panel."));
        Flow.Card("Result").Add(30, Status); Finish();

        lbScreen.SelectedChanged += delegate { FillMode(); };
        RefreshScaling();
        if (screens.Count > 0) lbScreen.Selected = 0;
        if (DisplayCore.HasPending) Say("A display-editor change is still waiting for confirmation: open Display > Display editor to keep or revert it.");
        else Say(screens.Count + " display(s).");
    }
    WinScreen Sel { get { int i = lbScreen.Selected; return i >= 0 && i < screens.Count ? screens[i] : null; } }
    bool GameRunning() { return app != null && app.ActiveGame.Length > 0; }
    static void Open(string uri) { try { System.Diagnostics.Process.Start(uri); } catch { } }

    void FillMode()
    {
        WinScreen s = Sel; if (s == null) return;
        loading = true;
        modes = WinDisp.Modes(s.Gdi); resIx.Clear(); cRes.Items.Clear();
        List<int[]> sorted = new List<int[]>(modes);
        sorted.Sort(delegate(int[] a, int[] b) { int c = (b[0] * b[1]).CompareTo(a[0] * a[1]); return c != 0 ? c : b[2].CompareTo(a[2]); });
        List<string> seen = new List<string>(); int selRes = -1;
        foreach (int[] m in sorted)
        {
            string key = m[0] + " x " + m[1]; if (seen.Contains(key)) continue; seen.Add(key); cRes.Items.Add(key);
            if (m[0] == s.W && m[1] == s.H) selRes = seen.Count - 1;
            if (m[0] == s.H && m[1] == s.W && selRes < 0) selRes = seen.Count - 1;
        }
        if (cRes.Items.Count > 0) cRes.SelectedIndex = selRes >= 0 ? selRes : 0;
        cRes.SelectedIndexChanged -= ResChanged; cRes.SelectedIndexChanged += ResChanged;
        FillHz(s.Hz);
        orient.Selected = Math.Max(0, Math.Min(3, s.Orient));
        cDpi.Items.Clear();
        if (s.DpiRec >= 0) { for (int i = s.DpiMin; i <= s.DpiMax; i++) cDpi.Items.Add(WinDisp.Dpi[i] + "%" + (i == s.DpiRec ? " (recommended)" : "")); cDpi.SelectedIndex = s.DpiCur - s.DpiMin; }
        else cDpi.Items.Add("Not reported by Windows");
        loading = false;
    }
    void ResChanged(object o, EventArgs e) { if (!loading) FillHz(0); }
    void FillHz(int prefer)
    {
        cHz.Items.Clear(); if (cRes.SelectedItem == null) return;
        string[] p = ((string)cRes.SelectedItem).Split(new string[] { " x " }, StringSplitOptions.None); int w = int.Parse(p[0]), h = int.Parse(p[1]);
        List<int> hz = new List<int>(); foreach (int[] m in modes) if (m[0] == w && m[1] == h && !hz.Contains(m[2])) hz.Add(m[2]);
        hz.Sort(delegate(int a, int b) { return b.CompareTo(a); });
        int sel = 0; for (int i = 0; i < hz.Count; i++) { cHz.Items.Add(hz[i] + " Hz"); if (hz[i] == prefer) sel = i; }
        if (cHz.Items.Count > 0) cHz.SelectedIndex = sel;
    }

    void ApplyMode()
    {
        WinScreen s = Sel; if (s == null) { Say("Pick a display first."); return; }
        if (GameRunning()) { Say("Close the game first - changing the display mode can crash it."); return; }
        if (cRes.SelectedItem == null || cHz.SelectedItem == null) { Say("Pick a resolution and refresh rate."); return; }
        string[] p = ((string)cRes.SelectedItem).Split(new string[] { " x " }, StringSplitOptions.None); int w = int.Parse(p[0]), h = int.Parse(p[1]);
        int hz = int.Parse(((string)cHz.SelectedItem).Replace(" Hz", "")); int o = orient.Selected;
        bool swapNow = (s.Orient % 2) != (o % 2); if (swapNow) { int t = w; w = h; h = t; }
        byte[] now = WinDisp.Current(s.Gdi); if (now == null) { Say("Could not read the current mode."); return; }
        string err = WinDisp.SetMode(s.Gdi, w, h, hz, o, now);
        if (err.Length > 0) { Say(err); return; }
        revertScreen = s; revertMode = now; left = 15;
        confirmText.Text = CountText(); bYes.Visible = bNo.Visible = true; confirm.SetShown(true); Flow.Relayout();
        StopClock(); clock = new System.Windows.Forms.Timer(); clock.Interval = 1000;
        clock.Tick += delegate { left--; if (left <= 0) { Revert(); return; } confirmText.Text = CountText(); confirmText.Invalidate(); };
        clock.Start();
        Say("Applied " + w + " x " + h + " @ " + hz + " Hz.");
    }
    string CountText() { return "Applied the new mode. If the picture is fine, keep it. Otherwise it reverts automatically.\n\nReverting in " + left + " seconds."; }
    void StopClock() { if (clock != null) { clock.Stop(); clock.Dispose(); clock = null; } }
    void Keep() { StopClock(); confirm.SetShown(false); Flow.Relayout(); revertMode = null; Say("Kept."); RefreshAfterChange(); }
    void Revert()
    {
        StopClock(); confirm.SetShown(false); Flow.Relayout();
        if (revertMode != null && revertScreen != null)
        {
            int r = WinDisp.Restore(revertScreen.Gdi, revertMode); Say(r == 0 ? "Reverted to the previous mode." : "Could not revert automatically (code " + r + "); pick the old mode again.");
        }
        revertMode = null; RefreshAfterChange();
    }
    void RefreshAfterChange()
    {
        int keep = lbScreen.Selected; screens = WinDisp.Screens();
        lbScreen.Items.Clear(); foreach (WinScreen s in screens) lbScreen.Items.Add(new string[] { s.ToString(), s.Gdi + "  ·  " + s.W + " x " + s.H + " @ " + s.Hz + " Hz" + (s.DpiCur >= 0 ? "  ·  " + WinDisp.Dpi[s.DpiCur] + "% scale" : "") });
        lbScreen.Invalidate(); if (keep >= 0 && keep < screens.Count) FillMode();
    }
    void MakePrimary()
    {
        WinScreen s = Sel; if (s == null) { Say("Pick a display first."); return; }
        if (GameRunning()) { Say("Close the game first - moving displays can crash it."); return; }
        if (s.Primary) { Say("That display is already the primary one."); return; }
        string err = WinDisp.MakePrimary(s, screens); Say(err.Length > 0 ? err : s + " is now the primary display."); RefreshAfterChange();
    }
    void ApplyDpi()
    {
        WinScreen s = Sel; if (s == null) { Say("Pick a display first."); return; }
        if (s.DpiRec < 0 || cDpi.SelectedIndex < 0) { Say("Windows did not report scaling for this display; use Windows display settings."); return; }
        int idx = s.DpiMin + cDpi.SelectedIndex;
        string err = WinDisp.SetDpi(s, idx); Say(err.Length > 0 ? err : "Scaling set to " + WinDisp.Dpi[idx] + "%. Some apps need a restart or a sign-out to match."); RefreshAfterChange();
    }
    void RefreshScaling()
    {
        List<RowItem> l = new List<RowItem>();
        foreach (string[] c in WinDisp.ScalingConfigs()) l.Add(new RowItem(c[0], c[0], WinDisp.ScalingName(int.Parse(c[1], CultureInfo.InvariantCulture))));
        rlScale.SetItems(l); if (l.Count > 0) rlScale.SelectedIndex = 0;
    }
    void SetScaling(bool all)
    {
        if (cScale.SelectedIndex < 0) return;
        int v = WinDisp.ScalingValues[cScale.SelectedIndex]; List<string> ids = new List<string>();
        if (all) foreach (RowItem r in rlScale.Items) ids.Add((string)r.Tag); else if (rlScale.Selected != null) ids.Add((string)rlScale.Selected.Tag);
        if (ids.Count == 0) { Say("No monitor configuration was found in the registry yet. Change a display mode once and try again."); return; }
        string err = ""; foreach (string id in ids) { err = WinDisp.SetScaling(id, v); if (err.Length > 0) break; }
        Say(err.Length > 0 ? "Could not change it: " + err : "Scaling set to " + WinDisp.ScalingName(v) + " for " + ids.Count + " configuration(s). It applies after the next mode change or restart."); RefreshScaling();
    }
    protected override void Dispose(bool disposing) { if (disposing) StopClock(); base.Dispose(disposing); }
}
