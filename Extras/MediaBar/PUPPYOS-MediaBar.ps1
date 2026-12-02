<#
    PUPPYOS-MediaBar.ps1 - PUPPYOS

    A standalone media bar for the middle of the taskbar: previous / play-pause / next, song and
    artist (white with a dark outline, readable on any wallpaper). No album art.
    Fully transparent: only the icons and the text are drawn. Everything else is alpha 1/255 (invisible, but it still takes clicks, so the gaps between buttons don't
    fall through to the taskbar).

    Why not a Windhawk mod: Windhawk 2.0 only builds modified mods with its optional development
    tools, and every DWM background (acrylic / accent) renders as a solid colour because Vain turns
    Windows' transparency effects off - that is the white and the black panel you saw. This draws
    its own per-pixel-alpha window (UpdateLayeredWindow), which is not affected by that setting.

    Not injected into anything: it is its own window owned by this PowerShell process, so no game
    or anti-cheat process is touched.
    3.20: the bar is docked INTO the taskbar (child window of Shell_TrayWnd, like TrafficMonitor),
    so it is shown and hidden by Windows together with the taskbar - zero delay on alt-tab, it can
    never draw over a fullscreen game. If docking is not possible (e.g. layered child windows
    refused), it falls back to the old floating mode, where the fullscreen check now runs directly
    inside the focus hook (no PowerShell round trip). Track info is polled every 500 ms.

    Media info: Windows' media sessions (GlobalSystemMediaTransportControls), the same source as
    the volume flyout. Spotify (also with SpotX) shows up there.

    Starts at logon from the all-users Startup folder (PUPPYOS Media Bar.lnk -> PUPPYOS-MediaBar.vbs,
    which starts this hidden, no console flash). One instance only.
    Mouse wheel over the bar = volume up / down.
    3.24.4: hidden from UI Automation's control view - TraySense scans the taskbar with UI
    Automation and used to treat the bar as the start of the tray area, so it jumped from the tray
    to the middle of the taskbar. (3.24.6: the background is see-through again - 3.24.4's painted
    taskbar colour was sampled from the screen and flickered over the wallpaper.)
    Log (errors only): C:\ProgramData\PUPPYOS\media-bar.log
#>
$ErrorActionPreference = 'Stop'
$LogPath = Join-Path $env:ProgramData 'PUPPYOS\media-bar.log'
function Log([string]$m) {
    try { Add-Content -LiteralPath $LogPath -Value ('{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m) } catch { }
}

# ---------------------------------------------------------------- one instance
$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\PUPPYOS-MediaBar', [ref]$created)
if (-not $created) { exit 0 }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Runtime.WindowsRuntime

# ---------------------------------------------------------------- the window (C# 5 - compiled by Windows' own .NET)
$src = @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
#if !NOUIA
using System.Windows.Automation.Provider;

// Tells UI Automation "not a control, not content, off-screen", so taskbar scanners that walk the
// control view (TraySense) skip the bar. Screen readers and clicks are unaffected otherwise.
public class PuppyUiaHide : IRawElementProviderSimple
{
    readonly IntPtr hwnd;
    public PuppyUiaHide(IntPtr h) { hwnd = h; }
    public ProviderOptions ProviderOptions { get { return ProviderOptions.ServerSideProvider; } }
    public object GetPatternProvider(int patternId) { return null; }
    public object GetPropertyValue(int id)
    {
        if (id == 30016 || id == 30017) return false;    // IsControlElement, IsContentElement
        if (id == 30022) return true;                    // IsOffscreen
        return null;
    }
    public IRawElementProviderSimple HostRawElementProvider { get { return AutomationInteropProvider.HostProviderFromHandle(hwnd); } }
}
#endif

public class PuppyMediaBar : Form
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    public bool Docked = false;          // child of the taskbar
    public IntPtr DockedTo = IntPtr.Zero;
    public bool WantVisible = false;     // set from PowerShell: something is playing
#if !NOUIA
    PuppyUiaHide uia;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x003D && (int)(long)m.LParam == -25)                 // WM_GETOBJECT, UiaRootObjectId
        {
            if (uia == null) uia = new PuppyUiaHide(Handle);
            m.Result = AutomationInteropProvider.ReturnRawElementProvider(Handle, m.WParam, m.LParam, uia);
            return;
        }
        base.WndProc(ref m);
    }
#endif
    bool lastPushOk = true;
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    public string Title = "";
    public string Artist = "";
    public bool Playing = false;
    public int LastCommand = 0;
    public event EventHandler CommandRequested;

    int hover = 0;
    int barW = 360, barH = 40;
    int zPrevL, zPrevR, zPlayR, zNextR;

    // "Segoe UI Variable" is a variable font GDI+ cannot load - it silently fell back to the old
    // bitmap font (the low-quality text). Plain Segoe UI / Segoe UI Semibold ship with every Windows.
    static string TitleFont
    {
        get
        {
            try { using (FontFamily f = new FontFamily("Segoe UI Semibold")) { return f.Name; } }
            catch { return "Segoe UI"; }
        }
    }

    public static void MakeDpiAware() { try { SetProcessDPIAware(); } catch { } }

    public PuppyMediaBar()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "PUPPYOS Media Bar";
        Size = new Size(barW, barH);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000;              // LAYERED | TOOLWINDOW | NOACTIVATE
            if (!TryDock) cp.ExStyle |= 0x00000008;                           // TOPMOST only in floating mode
            return cp;
        }
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    public static bool TryDock = true;

    // Dock into the taskbar: WS_CHILD of Shell_TrayWnd. Returns false (and stays floating) if the
    // taskbar is missing or a layered child window can't be drawn.
    public bool DockToTaskbar()
    {
        IntPtr tb = FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero) return false;
        long style = GetWindowLongPtr(Handle, -16).ToInt64();
        style = (style & ~0x80000000L) | 0x40000000L;                            // -WS_POPUP +WS_CHILD
        SetWindowLongPtr(Handle, -16, new IntPtr(style));
        SetParent(Handle, tb);
        DockedTo = tb; Docked = true;
        Place();
        Render();
        if (!lastPushOk || GetParent(Handle) != tb) { Undock(); return false; }
        return true;
    }
    public void Undock()
    {
        SetParent(Handle, IntPtr.Zero);
        long style = GetWindowLongPtr(Handle, -16).ToInt64();
        style = (style & ~0x40000000L) | 0x80000000L;
        SetWindowLongPtr(Handle, -16, new IntPtr(style));
        long ex = GetWindowLongPtr(Handle, -20).ToInt64() | 0x00000008L;           // back to TOPMOST
        SetWindowLongPtr(Handle, -20, new IntPtr(ex));
        Docked = false; DockedTo = IntPtr.Zero;
    }
    // Explorer restarted -> our taskbar parent is gone.
    public bool DockLost() { return Docked && (!IsWindow(DockedTo) || FindWindow("Shell_TrayWnd", null) != DockedTo); }

    // Floating mode only: decide visibility right here in the hook callback (no PowerShell hop).
    public void ApplyVisibilityFast()
    {
        bool show = WantVisible && (Docked || !FullscreenActive());
        ShowWindow(Handle, show ? 8 : 0);                                          // SW_SHOWNA / SW_HIDE
    }

    // Fullscreen app/game in front (busy, D3D fullscreen, presentation mode)
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);

    // Fullscreen = the foreground window covers its whole monitor (borderless or exclusive), or the
    // shell reports a D3D-fullscreen / presentation state. Checked directly, no shell delay.
    public static bool FullscreenActive()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(64);
            GetClassName(fg, sb, 64);
            string c = sb.ToString();
            if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd")
            {
                RECT r;
                MONITORINFO mi = new MONITORINFO(); mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (GetWindowRect(fg, out r) && GetMonitorInfo(MonitorFromWindow(fg, 2), ref mi) &&
                    r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
                    r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom) return true;
            }
        }
        int s;
        if (SHQueryUserNotificationState(out s) != 0) return false;
        return s == 3 || s == 4;
    }

    // Instant reaction to alt-tab / focus changes instead of waiting for the next poll.
    public event EventHandler ForegroundChanged;
    static WinEventProc hookProc;          // kept alive for the process lifetime
    public void HookForeground()
    {
        hookProc = new WinEventProc(delegate(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (!Docked && WantVisible) ApplyVisibilityFast();
            EventHandler h = ForegroundChanged;
            if (h != null) h(this, EventArgs.Empty);
        });
        // out-of-context hooks, delivered on this UI thread:
        SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, hookProc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND
        SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, hookProc, 0, 0, 0);   // EVENT_SYSTEM_MINIMIZESTART / END
    }

    // Centre on the taskbar, keep above it. Returns false when there is no taskbar.
    public bool Place()
    {
        IntPtr tb = FindWindow("Shell_TrayWnd", null);
        RECT r;
        if (tb == IntPtr.Zero || !GetWindowRect(tb, out r)) return false;
        int tbH = r.Bottom - r.Top, tbW = r.Right - r.Left;
        if (tbH <= 0 || tbW <= 0 || tbH > tbW) return false;           // vertical taskbar: not handled
        int h = Math.Max(24, tbH - 8);
        int w = Math.Max(240, (int)(h * 8.0));
        int x = (tbW - w) / 2, y = (tbH - h) / 2;                       // relative to the taskbar
        if (!Docked) { x += r.Left; y += r.Top; }                        // floating: screen coordinates
        bool resized = (w != barW || h != barH);
        barW = w; barH = h;
        SetWindowPos(Handle, Docked ? IntPtr.Zero : new IntPtr(-1), x, y, w, h, 0x0010);   // HWND_TOP (docked) / HWND_TOPMOST, SWP_NOACTIVATE
        if (resized) Render();
        return true;
    }

    public void Render()
    {
        int w = barW, h = barH;
        using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(1, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                float s = h / 40f;
                float cy = h / 2f;
                float gap = 30f * s;
                float r0 = 13f * s;
                float pad = 6f * s;

                using (FontFamily famT = new FontFamily(TitleFont))
                using (FontFamily famA = new FontFamily("Segoe UI"))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.LineAlignment = StringAlignment.Center;
                    float sizeT = Math.Max(11f, 14.5f * s), sizeA = Math.Max(10f, 12.5f * s);

                    // centre the whole group (buttons + text) inside the bar
                    float ctrlW = gap * 2 + r0 * 2;
                    float textMax = w - ctrlW - 14f * s - pad * 2;
                    float textW;
                    using (Font ft = new Font(famT, sizeT, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (Font fa = new Font(famA, sizeA, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        textW = g.MeasureString(Title, ft).Width;
                        if (Artist.Length > 0) textW = Math.Max(textW, g.MeasureString(Artist, fa).Width);
                    }
                    textW = Math.Min(textW + 4f, textMax);
                    float x0 = (w - (ctrlW + 14f * s + textW)) / 2f + r0;
                    float[] cx = new float[] { x0, x0 + gap, x0 + gap * 2 };
                    zPrevL = (int)(cx[0] - r0); zPrevR = (int)(cx[0] + gap / 2); zPlayR = (int)(cx[1] + gap / 2); zNextR = (int)(cx[2] + r0);

                    // hover circle
                    if (hover > 0)
                        using (SolidBrush hb = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
                            g.FillEllipse(hb, cx[hover - 1] - r0, cy - r0, r0 * 2, r0 * 2);

                    // everything visible goes into one path: icons + text
                    using (GraphicsPath fgPath = new GraphicsPath())
                    {
                        float iw = 7f * s, ih = 11f * s;
                        fgPath.AddRectangle(new RectangleF(cx[0] - iw / 2 - 2f * s, cy - ih / 2, 2f * s, ih));
                        fgPath.AddPolygon(new PointF[] { new PointF(cx[0] + iw / 2, cy - ih / 2), new PointF(cx[0] + iw / 2, cy + ih / 2), new PointF(cx[0] - iw / 2, cy) });
                        if (Playing)
                        {
                            float bw = 3f * s, bh = 13f * s;
                            fgPath.AddRectangle(new RectangleF(cx[1] - bw - 1.5f * s, cy - bh / 2, bw, bh));
                            fgPath.AddRectangle(new RectangleF(cx[1] + 1.5f * s, cy - bh / 2, bw, bh));
                        }
                        else
                        {
                            float pw = 10f * s, ph = 14f * s;
                            fgPath.AddPolygon(new PointF[] { new PointF(cx[1] - pw / 2 + 1f * s, cy - ph / 2), new PointF(cx[1] - pw / 2 + 1f * s, cy + ph / 2), new PointF(cx[1] + pw / 2 + 1f * s, cy) });
                        }
                        fgPath.AddPolygon(new PointF[] { new PointF(cx[2] - iw / 2, cy - ih / 2), new PointF(cx[2] - iw / 2, cy + ih / 2), new PointF(cx[2] + iw / 2, cy) });
                        fgPath.AddRectangle(new RectangleF(cx[2] + iw / 2, cy - ih / 2, 2f * s, ih));

                        float tx = cx[2] + r0 + 14f * s;
                        if (Artist.Length > 0)
                        {
                            fgPath.AddString(Title, famT, (int)FontStyle.Regular, sizeT, new RectangleF(tx, 0, textW, h * 0.54f), sf);
                            fgPath.AddString(Artist, famA, (int)FontStyle.Regular, sizeA, new RectangleF(tx, h * 0.46f, textW, h * 0.54f), sf);
                        }
                        else fgPath.AddString(Title, famT, (int)FontStyle.Regular, sizeT, new RectangleF(tx, 0, textW, h), sf);

                        // dark outline (soft outer + tighter inner) so white stays readable on any
                        // wallpaper, then the white fill on top. The background itself stays clear.
                        using (Pen outer = new Pen(Color.FromArgb(70, 0, 0, 0), 5f * s))
                        using (Pen inner = new Pen(Color.FromArgb(190, 0, 0, 0), 2.6f * s))
                        using (SolidBrush fill = new SolidBrush(Color.White))
                        {
                            outer.LineJoin = LineJoin.Round; inner.LineJoin = LineJoin.Round;
                            g.DrawPath(outer, fgPath);
                            g.DrawPath(inner, fgPath);
                            g.FillPath(fill, fgPath);
                        }
                    }
                }
            }
            Push(bmp);
        }
    }

    static GraphicsPath Rounded(Rectangle r, int rad)
    {
        int d = rad * 2;
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // Per-pixel alpha: independent of DWM, acrylic and Windows' transparency-effects setting.
    void Push(Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr hb = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hb = bmp.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(mem, hb);
            SIZE sz = new SIZE(); sz.CX = bmp.Width; sz.CY = bmp.Height;
            POINT src = new POINT();
            BLENDFUNCTION bf = new BLENDFUNCTION(); bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = 255; bf.AlphaFormat = 1;
            lastPushOk = UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref sz, mem, ref src, 0, ref bf, 2); // ULW_ALPHA
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (hb != IntPtr.Zero) DeleteObject(hb);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    int Zone(int x)
    {
        if (x >= zPrevL && x < zPrevR) return 1;
        if (x >= zPrevR && x < zPlayR) return 2;
        if (x >= zPlayR && x < zNextR) return 3;
        return 0;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int z = Zone(e.X);
        if (z != hover) { hover = z; Render(); }
        Cursor = z > 0 ? Cursors.Hand : Cursors.Default;
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        if (hover != 0) { hover = 0; Render(); }
        base.OnMouseLeave(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        int z = Zone(e.X);
        if (e.Button == MouseButtons.Left && z > 0)
        {
            LastCommand = z;
            if (z == 2) { Playing = !Playing; Render(); }                    // instant feedback
            EventHandler h = CommandRequested;
            if (h != null) h(this, EventArgs.Empty);
        }
        base.OnMouseUp(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        byte vk = (byte)(e.Delta > 0 ? 0xAF : 0xAE);                          // VK_VOLUME_UP / DOWN
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        base.OnMouseWheel(e);
    }
}
'@
$uiaRefs = 'UIAutomationProvider, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35',
           'UIAutomationTypes, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35'
try { Add-Type -TypeDefinition $src -ReferencedAssemblies (@('System.Windows.Forms', 'System.Drawing') + $uiaRefs) -ErrorAction Stop }
catch {
    # without the UI Automation part (TraySense may then move again, everything else works)
    Log ('UI Automation part failed to compile, building without it: ' + $_.Exception.Message)
    try { Add-Type -TypeDefinition ("#define NOUIA`r`n" + $src) -ReferencedAssemblies System.Windows.Forms, System.Drawing -ErrorAction Stop }
    catch { Log ('window code failed to compile: ' + $_.Exception.Message); exit 1 }
}

# ---------------------------------------------------------------- media sessions (WinRT)
[void][Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager,Windows.Media.Control,ContentType=WindowsRuntime]
[void][Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties,Windows.Media.Control,ContentType=WindowsRuntime]
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
})[0]
function Await($op, [Type]$type) {
    $task = $asTaskGeneric.MakeGenericMethod($type).Invoke($null, @($op))
    [void]$task.Wait(3000)
    if ($task.IsCompleted -and -not $task.IsFaulted) { return $task.Result }
    return $null
}

try {
    $mgr = Await ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager]::RequestAsync()) ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager])
} catch { $mgr = $null }
if (-not $mgr) { Log 'media session manager not available - exiting'; exit 1 }

[PuppyMediaBar]::MakeDpiAware()
$bar = New-Object PuppyMediaBar
[void]$bar.Handle                      # create the window now
$script:docked = $false
try { $script:docked = $bar.DockToTaskbar() } catch { Log ('dock: ' + $_.Exception.Message) }
if (-not $script:docked) { Log 'docking into the taskbar not possible - floating mode (fullscreen check in the focus hook)' }
$script:lastKey = $null
$script:visible = $false

$script:hasMedia = $false

# Fast part: show / hide / keep above the taskbar. Runs on every focus change (alt-tab, minimise,
# restore) and after every media poll - no waiting.
function Update-Visibility {
    try {
        if ($bar.DockLost()) {
            # Explorer was restarted: start a fresh copy that docks into the new taskbar
            Log 'taskbar was recreated - restarting the media bar'
            $mutex.ReleaseMutex()
            Start-Process wscript.exe ('"' + (Join-Path $env:ProgramData 'PUPPYOS\PUPPYOS-MediaBar.vbs') + '"')
            [System.Environment]::Exit(0)
        }
        $bar.WantVisible = $script:hasMedia
        # docked: Windows hides it with the taskbar, so only "is something playing" matters
        $show = $script:hasMedia -and ($bar.Docked -or -not [PuppyMediaBar]::FullscreenActive())
        if ($show -and -not $bar.Place()) { $show = $false }
        if ($show -ne $script:visible) {
            $script:visible = $show
            if ($show) { $bar.Render(); $bar.Show(); [void]$bar.Place() } else { $bar.Hide() }
        }
    } catch { Log ('visibility: ' + $_.Exception.Message) }
}

# Slow part: what is playing (polled every 500 ms - Windows has no cheap change event for this here)
function Update-Media {
    try {
        $has = $false
        $session = $mgr.GetCurrentSession()
        if ($session) {
            $props = Await ($session.TryGetMediaPropertiesAsync()) ([Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties])
            $info = $session.GetPlaybackInfo()
            if ($props -and "$($props.Title)".Length) {
                $has = $true
                $key = '{0}|{1}|{2}' -f $session.SourceAppUserModelId, $props.Title, $props.Artist
                $playing = ("$($info.PlaybackStatus)" -eq 'Playing')
                $changed = $false
                if ($key -ne $script:lastKey) {
                    $script:lastKey = $key
                    $bar.Title = [string]$props.Title
                    $bar.Artist = [string]$props.Artist
                    $changed = $true
                }
                if ($bar.Playing -ne $playing) { $bar.Playing = $playing; $changed = $true }
                if ($changed -and $script:visible) { $bar.Render() }
            }
        }
        $script:hasMedia = $has
    } catch { Log ('media: ' + $_.Exception.Message) }
    Update-Visibility
}

if (-not $bar.Docked) {
    $bar.add_ForegroundChanged({ Update-Visibility })
    $bar.HookForeground()
}

$bar.add_CommandRequested({
    try {
        $s = $mgr.GetCurrentSession()
        if ($s) {
            switch ($bar.LastCommand) {
                1 { [void]$s.TrySkipPreviousAsync() }
                2 { [void]$s.TryTogglePlayPauseAsync() }
                3 { [void]$s.TrySkipNextAsync() }
            }
        }
    } catch { Log ('command: ' + $_.Exception.Message) }
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 500
$timer.add_Tick({ Update-Media })
$timer.Start()
Update-Media
[System.Windows.Forms.Application]::Run()
