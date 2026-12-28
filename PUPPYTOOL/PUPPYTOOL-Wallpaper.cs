// PUPPYTOOL-Wallpaper.cs - Wallpaper Studio (C# 5).
// Per-monitor wallpaper through Windows' own IDesktopWallpaper interface, plus a slideshow and a time-of-day set that the
// long-lived tray process runs on a timer. Nothing here touches a game: the schedule simply waits while a game is active.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

// ---- Windows' desktop wallpaper COM interface (Windows 8 and later)
[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
    uint GetMonitorDevicePathCount();
    void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out WpRect displayRect);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(int position);
    int GetPosition();
    void SetSlideshow(IntPtr items);
    IntPtr GetSlideshow();
    void SetSlideshowOptions(int options, uint slideshowTick);
    void GetSlideshowOptions(out int options, out uint slideshowTick);
    void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorID, int direction);
    int GetStatus();
    void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
}
[StructLayout(LayoutKind.Sequential)] struct WpRect { public int Left, Top, Right, Bottom; }

sealed class WpMonitor { public string Id = ""; public Rectangle Bounds; public string Image = ""; public int Index; }

static class WallpaperCore
{
    public static readonly string[] Fits = new string[] { "fill", "fit", "stretch", "tile", "center", "span" };
    static readonly int[] FitCode = new int[] { 4, 3, 2, 1, 0, 5 };   // DESKTOP_WALLPAPER_POSITION
    public static readonly string[] Exts = new string[] { ".jpg", ".jpeg", ".png", ".bmp" };

    static IDesktopWallpaper Make()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) throw new InvalidOperationException("Windows only");
        Type t = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"));
        return (IDesktopWallpaper)Activator.CreateInstance(t);
    }
    public static List<WpMonitor> Monitors()
    {
        List<WpMonitor> list = new List<WpMonitor>();
        try
        {
            IDesktopWallpaper w = Make();
            uint n = w.GetMonitorDevicePathCount();
            for (uint i = 0; i < n; i++)
            {
                WpMonitor m = new WpMonitor(); m.Index = (int)i;
                try
                {
                    m.Id = w.GetMonitorDevicePathAt(i) ?? "";
                    if (m.Id.Length == 0) continue;           // a monitor that is not attached has an empty path
                    WpRect r; w.GetMonitorRECT(m.Id, out r); m.Bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    m.Image = w.GetWallpaper(m.Id) ?? "";
                }
                catch { }
                if (m.Id.Length > 0) list.Add(m);
            }
            Marshal.ReleaseComObject(w);
        }
        catch { }
        return list;
    }
    // id = "" sets every monitor
    public static string CurrentFit()
    {
        try {
            IDesktopWallpaper w = Make();
            try { return Fits[Array.IndexOf(FitCode, w.GetPosition())]; }
            finally { Marshal.ReleaseComObject(w); }
        } catch { return "fill"; }
    }
    public static string Set(string monitorId, string file, string fit)
    {
        try
        {
            if (!File.Exists(file)) return "That image does not exist.";
            IDesktopWallpaper w = Make();
            int pos = Array.IndexOf(Fits, fit); if (pos < 0) pos = 0;
            w.SetPosition(FitCode[pos]);
            w.SetWallpaper(monitorId.Length == 0 ? null : monitorId, file);
            Marshal.ReleaseComObject(w);
            return "";
        }
        catch (Exception e) { return e.Message; }
    }
    public static List<string> Images(string folder)
    {
        List<string> files = new List<string>();
        try
        {
            if (!Directory.Exists(folder)) return files;
            foreach (string f in Directory.GetFiles(folder)) if (Array.IndexOf(Exts, Path.GetExtension(f).ToLowerInvariant()) >= 0) files.Add(f);
            files.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return files;
    }
}

// ---- settings: %LOCALAPPDATA%\CuteOS\wallpaper.ini  (key = value)
static class WallpaperSettings
{
    static string Path_ { get { return Path.Combine(CuteIni.Dir, "wallpaper.ini"); } }
    static Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static bool loaded;
    public static void Load()
    {
        map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); loaded = true;
        try
        {
            if (!File.Exists(Path_)) return;
            foreach (string raw in File.ReadAllLines(Path_)) { int eq = raw.IndexOf('='); if (eq > 0 && !raw.TrimStart().StartsWith(";")) map[raw.Substring(0, eq).Trim()] = raw.Substring(eq + 1).Trim(); }
        }
        catch { }
    }
    public static string Get(string k, string def) { if (!loaded) Load(); string v; return map.TryGetValue(k, out v) && v.Length > 0 ? v : def; }
    public static int Int(string k, int def) { int v; return int.TryParse(Get(k, ""), out v) ? v : def; }
    public static void Set(string k, string v)
    {
        if (!loaded) Load(); map[k] = v;
        try
        {
            Directory.CreateDirectory(CuteIni.Dir);
            StringBuilder sb = new StringBuilder("; CuteOS wallpaper studio\r\n");
            foreach (KeyValuePair<string, string> p in map) sb.Append(p.Key + " = " + p.Value + "\r\n");
            File.WriteAllText(Path_, sb.ToString());
        }
        catch { }
    }
}

// ---- the schedule, run by the tray process
static class WallpaperEngine
{
    static System.Windows.Forms.Timer timer;
    static Func<bool> gameActive;
    static DateTime nextShow = DateTime.MinValue;
    static string lastTimeSlot = "";
    static readonly Random rnd = new Random();
    public static string Status = "";
    public static void Start(Func<bool> game)
    {
        gameActive = game;
        timer = new System.Windows.Forms.Timer(); timer.Interval = 30000;
        timer.Tick += delegate { try { Tick(false); } catch { } };
        timer.Start();
    }
    public static void Reset() { nextShow = DateTime.MinValue; lastTimeSlot = ""; }
    public static string Mode { get { return WallpaperSettings.Get("mode", "off"); } }

    // force = the user pressed "Next now"
    public static void Tick(bool force)
    {
        string mode = Mode; if (mode == "off" && !force) return;
        if (!force && gameActive != null && gameActive()) { Status = "waiting until your game closes"; return; }
        string fit = WallpaperSettings.Get("fit", "fill");
        if (mode == "slideshow")
        {
            if (!force && DateTime.Now < nextShow) return;
            List<string> files = WallpaperCore.Images(WallpaperSettings.Get("folder", ""));
            if (files.Count == 0) { Status = "the slideshow folder has no images"; return; }
            string cur = WallpaperSettings.Get("lastImage", "");
            string pick;
            if (WallpaperSettings.Get("shuffle", "1") == "1" && files.Count > 1) { do { pick = files[rnd.Next(files.Count)]; } while (pick == cur); }
            else { int i = files.IndexOf(cur); pick = files[(i + 1) % files.Count]; }
            string err = WallpaperCore.Set("", pick, fit);
            if (err.Length == 0) { WallpaperSettings.Set("lastImage", pick); Status = "showing " + Path.GetFileName(pick); }
            else Status = err;
            nextShow = DateTime.Now.AddMinutes(Math.Max(1, WallpaperSettings.Int("minutes", 30)));
        }
        else if (mode == "timeofday")
        {
            int h = DateTime.Now.Hour;
            int dayFrom = WallpaperSettings.Int("dayHour", 11), eveFrom = WallpaperSettings.Int("nightHour", 19), morFrom = WallpaperSettings.Int("morningHour", 6);
            string slot = (h >= eveFrom || h < morFrom) ? "night" : (h >= dayFrom ? "day" : "morning");
            if (!force && slot == lastTimeSlot) return;
            string file = WallpaperSettings.Get(slot, "");
            if (file.Length == 0) { Status = "no image chosen for " + slot; return; }
            string err = WallpaperCore.Set("", file, fit);
            if (err.Length == 0) { lastTimeSlot = slot; Status = slot + " image shown"; } else Status = err;
        }
    }
}

// ---- thumbnails of every monitor with its current image
class WallThumbs : Control
{
    List<WpMonitor> mons = new List<WpMonitor>(); readonly Dictionary<string, Image> thumbs = new Dictionary<string, Image>();
    public int Selected = -1;       // -1 = all monitors
    public event EventHandler SelectionChanged;
    readonly List<Rectangle> hits = new List<Rectangle>();
    public WallThumbs() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Reload(); Disposed += delegate { Clear(); }; }
    void Clear() { foreach (Image i in thumbs.Values) i.Dispose(); thumbs.Clear(); }
    public List<WpMonitor> Monitors { get { return mons; } }
    public void Reload()
    {
        Clear(); mons = WallpaperCore.Monitors();
        foreach (WpMonitor m in mons)
        {
            try
            {
                if (m.Image.Length == 0 || !File.Exists(m.Image)) continue;
                using (Image src = Image.FromFile(m.Image)) { Bitmap b = new Bitmap(320, 180); using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, 320, 180); } thumbs[m.Id] = b; }
            }
            catch { }
        }
        Invalidate();
    }
    public string SelectedId { get { return Selected >= 0 && Selected < mons.Count ? mons[Selected].Id : ""; } }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        for (int i = 0; i < hits.Count; i++) if (hits[i].Contains(e.Location)) { Selected = Selected == i ? -1 : i; Invalidate(); if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty); return; }
        Selected = -1; Invalidate(); if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card);
        hits.Clear();
        if (mons.Count == 0) { using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString("No monitors found.", Font, new SolidBrush(Theme.Muted), ClientRectangle, sf); return; }
        int pad = Shell.S(8), gap = Shell.S(14), n = mons.Count;
        // lay the monitors out in their real arrangement, scaled to fit
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (WpMonitor m in mons) { minX = Math.Min(minX, m.Bounds.Left); minY = Math.Min(minY, m.Bounds.Top); maxX = Math.Max(maxX, m.Bounds.Right); maxY = Math.Max(maxY, m.Bounds.Bottom); }
        float sw = (float)(maxX - minX), sh = (float)(maxY - minY); if (sw < 1) sw = 1; if (sh < 1) sh = 1;
        float k = Math.Min((Width - pad * 2 - gap * (n - 1)) / sw, (Height - pad * 2 - Shell.S(22)) / sh);
        float ox = (Width - sw * k) / 2f, oy = pad;
        for (int i = 0; i < n; i++)
        {
            WpMonitor m = mons[i];
            RectangleF r = new RectangleF(ox + (m.Bounds.Left - minX) * k + (n > 1 ? i * 0 : 0), oy + (m.Bounds.Top - minY) * k, m.Bounds.Width * k, m.Bounds.Height * k);
            Rectangle hit = Rectangle.Round(r); hits.Add(hit);
            using (GraphicsPath p = Theme.Round(r, 6f))
            {
                Image img; if (thumbs.TryGetValue(m.Id, out img)) { g.SetClip(p); g.DrawImage(img, r); g.ResetClip(); } else using (SolidBrush b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
                bool sel = Selected == i;
                using (Pen pen = new Pen(sel ? Theme.Accent : Theme.Line, sel ? 2.5f : 1f)) g.DrawPath(pen, p);
            }
            using (Font f = Ui.Reg(8.5f)) g.DrawString((i + 1) + "  " + m.Bounds.Width + " x " + m.Bounds.Height, f, new SolidBrush(Theme.Muted), r.X, r.Bottom + 3);
        }
    }
}

// ---- the page
class WallpaperPage : Panel
{
    readonly FlowPage flow = new FlowPage();
    readonly WallThumbs thumbs = new WallThumbs();
    readonly Label status = LookUi.Note("");
    PSeg modeSeg, fitSeg, minSeg; PInput folder, morning, day, night, mh, dh, nh;
    static readonly string[] Modes = new string[] { "off", "slideshow", "timeofday" };
    static readonly int[] Minutes = new int[] { 5, 15, 30, 60, 180 };
    bool loading;
    public WallpaperPage(Hud hud)
    {
        BackColor = Theme.Bg; Controls.Add(flow);
        WallpaperSettings.Load();
        FlowCard cur = flow.Card("MONITORS");
        cur.Add(150, thumbs);
        cur.Add(30, LookUi.Note("Click a monitor to give it its own image, or click empty space to set all of them."));
        fitSeg = new PSeg(null, new string[] { "Fill", "Fit", "Stretch", "Tile", "Center", "Span" }, Math.Max(0, Array.IndexOf(WallpaperCore.Fits, WallpaperSettings.Get("fit", "fill"))), 0, 0, 100);
        fitSeg.Changed += delegate { if (!loading) { WallpaperSettings.Set("fit", WallpaperCore.Fits[fitSeg.Selected]); } };
        cur.Add(38, fitSeg);
        cur.Add(46, Shell.Button("Choose image...", true, delegate { Choose(); }), Shell.Button("Windows default wallpaper folder", false, delegate { OpenPictures(); }));

        FlowCard pack = flow.Card("CAPPIE WALLPAPERS");
        string[] titles = { "Cloud Nine", "Strawberry Milk", "Snow Day", "Summer Sky", "Pixel Heart" };
        string[] files = { "Cappie.jpg", "Cappie-StrawberryMilk.jpg", "Cappie-SnowDay.jpg", "Cappie-SummerSky.jpg", "Cappie-PixelHeart.jpg" };
        for (int i = 0; i < titles.Length; i+=2) {
            List<Control> previews = new List<Control>(), buttons = new List<Control>();
            for(int j=i;j<Math.Min(i+2,titles.Length);j++) {
                string path = Path.Combine(Config.Root, "PUPPYTOOL", "Look", files[j]);
                Action apply = delegate {
                    string err = WallpaperCore.Set("", path, WallpaperCore.Fits[fitSeg.Selected]);
                    if (err.Length == 0) Refresh();
                    status.Text = err.Length == 0 ? "Wallpaper applied to all monitors. Active schedules may replace it." : err;
                };
                PictureBox preview = new PictureBox(); preview.SizeMode = PictureBoxSizeMode.Zoom; preview.Cursor = Cursors.Hand;
                try { using(Image photo = Image.FromFile(path)) preview.Image = new Bitmap(photo, 400, 225); } catch { }
                preview.Click += delegate { apply(); };
                preview.Disposed += delegate { if (preview.Image != null) preview.Image.Dispose(); };
                previews.Add(preview);
                buttons.Add(Shell.Button(titles[j], j == 0, delegate { apply(); }));
            }
            pack.Add(112, previews.ToArray());
            pack.Add(42, buttons.ToArray());
        }
        pack.Add(28, LookUi.Note("Cloud Nine is the default Cappie wallpaper. Choose an alternate at any time."));
        FlowCard sl = flow.Card("AUTOMATIC CHANGE");
        modeSeg = new PSeg(null, new string[] { "Off", "Slideshow", "Time of day" }, Math.Max(0, Array.IndexOf(Modes, WallpaperSettings.Get("mode", "off"))), 0, 0, 100);
        modeSeg.Changed += delegate { if (!loading) { WallpaperSettings.Set("mode", Modes[modeSeg.Selected]); WallpaperEngine.Reset(); WallpaperEngine.Tick(false); Refresh(); } };
        sl.Add(38, modeSeg);
        folder = new PInput(null, WallpaperSettings.Get("folder", ""), 0, 0, 100, 38, false); folder.Cue = "Slideshow folder";
        folder.Box.Leave += delegate { WallpaperSettings.Set("folder", folder.Text.Trim()); };
        sl.Add(44, folder, Shell.Button("Browse...", false, delegate { using (FolderBrowserDialog d = new FolderBrowserDialog()) { if (d.ShowDialog() == DialogResult.OK) { folder.Text = d.SelectedPath; WallpaperSettings.Set("folder", d.SelectedPath); WallpaperEngine.Reset(); } } }));
        int mi = Array.IndexOf(Minutes, WallpaperSettings.Int("minutes", 30)); if (mi < 0) mi = 2;
        minSeg = new PSeg(null, new string[] { "5 min", "15 min", "30 min", "1 hour", "3 hours" }, mi, 0, 0, 100);
        minSeg.Changed += delegate { if (!loading) { WallpaperSettings.Set("minutes", Minutes[minSeg.Selected].ToString()); WallpaperEngine.Reset(); } };
        sl.Add(38, minSeg);
        VButton shuf = new VButton(); shuf.Text = "Shuffle"; shuf.Sub = "random order instead of A-Z"; shuf.Toggle = true; shuf.On = WallpaperSettings.Get("shuffle", "1") == "1";
        shuf.Click += delegate { bool on = WallpaperSettings.Get("shuffle", "1") != "1"; WallpaperSettings.Set("shuffle", on ? "1" : "0"); shuf.On = on; shuf.Invalidate(); };
        sl.Add(52, shuf, Shell.Button("Next image now", false, delegate { WallpaperEngine.Tick(true); Refresh(); }));

        FlowCard td = flow.Card("TIME OF DAY");
        morning = Row(td, "Morning", "morning", "morningHour", "6", out mh);
        day = Row(td, "Day", "day", "dayHour", "11", out dh);
        night = Row(td, "Night", "night", "nightHour", "19", out nh);
        td.Add(30, LookUi.Note("The hour is when that image starts (0-23). It changes at that hour while Windows is running."));

        flow.Card("STATE").Add(34, status);
        status.Text = "Changes apply at once. The schedule waits while a game is running and never touches the game.";
        thumbs.SelectionChanged += delegate { };
        flow.Relayout();
    }
    PInput Row(FlowCard c, string label, string key, string hourKey, string defHour, out PInput hourBox)
    {
        PInput path = new PInput(null, WallpaperSettings.Get(key, ""), 0, 0, 100, 38, false); path.Cue = label + " image";
        path.Box.Leave += delegate { WallpaperSettings.Set(key, path.Text.Trim()); WallpaperEngine.Reset(); };
        PInput hr = new PInput(null, WallpaperSettings.Get(hourKey, defHour), 0, 0, 60, 38, false); hr.Cue = "Hour";
        hr.Box.Leave += delegate { int h; if (int.TryParse(hr.Text.Trim(), out h) && h >= 0 && h <= 23) { WallpaperSettings.Set(hourKey, h.ToString()); WallpaperEngine.Reset(); } else hr.Text = WallpaperSettings.Get(hourKey, defHour); };
        c.Add(44, hr, path, Shell.Button("Browse...", false, delegate { string f = PickImage(); if (f != null) { path.Text = f; WallpaperSettings.Set(key, f); WallpaperEngine.Reset(); } }));
        hourBox = hr; return path;
    }
    static string PickImage()
    {
        using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp"; d.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); return d.ShowDialog() == DialogResult.OK ? d.FileName : null; }
    }
    void Choose()
    {
        string f = PickImage(); if (f == null) return;
        string err = WallpaperCore.Set(thumbs.SelectedId, f, WallpaperCore.Fits[fitSeg.Selected]);
        status.Text = err.Length == 0 ? "Wallpaper set." : "Could not set it: " + err;
        thumbs.Reload();
    }
    static void OpenPictures() { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) + "\""); } catch { } }
    public override void Refresh() { status.Text = WallpaperEngine.Status.Length > 0 ? "Schedule: " + WallpaperEngine.Status + "." : status.Text; thumbs.Reload(); base.Refresh(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); flow.SetBounds(0, 0, Width, Height); }
}
