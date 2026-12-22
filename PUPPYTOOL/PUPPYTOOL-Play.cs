// PUPPYTOOL-Play.cs - game library, play stats and recap, clip organizer, streamer privacy mode (C# 5).
// Nothing here touches a game: the library only reads launcher files and starts the launcher, stats come from
// CuteTool's own start and end records, and streamer mode changes Windows and Discord presence settings only.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// ---- play time and sessions (CuteTool's own records)
static class PlayStats
{
    static string StatsFile { get { return Path.Combine(Config.Root, "play-stats.txt"); } }
    static string SessionFile { get { return Path.Combine(Config.Root, "play-sessions.txt"); } }
    public sealed class Entry { public string Exe = "", Path = ""; public long Seconds; public DateTime Last; public int Sessions; }
    public static Dictionary<string, Entry> All()
    {
        Dictionary<string, Entry> d = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(StatsFile)) foreach (string l in File.ReadAllLines(StatsFile))
            {
                string[] p = l.Split('|'); if (p.Length < 5) continue; Entry e = new Entry(); e.Exe = p[0]; e.Path = p[1];
                long.TryParse(p[2], out e.Seconds); long t; if (long.TryParse(p[3], out t)) e.Last = new DateTime(t); int.TryParse(p[4], out e.Sessions); d[e.Exe] = e;
            }
        }
        catch { }
        return d;
    }
    // returns the recap sentence
    public static string Record(string exe, string path, TimeSpan played)
    {
        if (string.IsNullOrEmpty(exe) || played.TotalSeconds < 20) return "";
        try
        {
            Directory.CreateDirectory(Config.Root);
            Dictionary<string, Entry> d = All(); Entry e; if (!d.TryGetValue(exe, out e)) { e = new Entry(); e.Exe = exe; d[exe] = e; }
            if (!string.IsNullOrEmpty(path)) e.Path = path; e.Seconds += (long)played.TotalSeconds; e.Last = DateTime.Now; e.Sessions++;
            List<string> l = new List<string>(); foreach (Entry x in d.Values) l.Add(x.Exe + "|" + x.Path.Replace("|", "") + "|" + x.Seconds + "|" + x.Last.Ticks + "|" + x.Sessions);
            File.WriteAllLines(StatsFile, l.ToArray());
            List<string> s = new List<string>(); if (File.Exists(SessionFile)) s.AddRange(File.ReadAllLines(SessionFile));
            s.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "|" + exe + "|" + (long)played.TotalSeconds); if (s.Count > 200) s.RemoveRange(0, s.Count - 200);
            File.WriteAllLines(SessionFile, s.ToArray());
        }
        catch { }
        return Duration((long)played.TotalSeconds);
    }
    public static List<string[]> Sessions(int max)
    {
        List<string[]> r = new List<string[]>();
        try { if (File.Exists(SessionFile)) { string[] l = File.ReadAllLines(SessionFile); for (int i = l.Length - 1; i >= 0 && r.Count < max; i--) { string[] p = l[i].Split('|'); long s; if (p.Length == 3 && long.TryParse(p[2], out s)) r.Add(new string[] { p[0], p[1], Duration(s) }); } } } catch { }
        return r;
    }
    public static string Duration(long s) { long h = s / 3600, m = (s % 3600) / 60; return h > 0 ? h + " h " + m + " min" : Math.Max(1, m) + " min"; }
}

// ---- library scan: Steam, Epic, Riot, Prism
sealed class LibGame
{
    public string Name = "", Launcher = "", Folder = "", Cover = "", LaunchExe = "", LaunchArgs = "", LaunchUri = "";
}

static class GameLibrary
{
    static string PF86 { get { return Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)"; } }
    public static List<LibGame> Scan()
    {
        List<LibGame> l = new List<LibGame>();
        try { Steam(l); } catch { }
        try { Epic(l); } catch { }
        try { Riot(l); } catch { }
        try { Prism(l); } catch { }
        l.Sort(delegate(LibGame a, LibGame b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
        return l;
    }
    static string Val(string line) { Match m = Regex.Match(line, "\"[^\"]*\"\\s+\"([^\"]*)\""); return m.Success ? m.Groups[1].Value.Replace(@"\\", @"\") : ""; }
    static void Steam(List<LibGame> l)
    {
        string root = null;
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) if (k != null) root = (k.GetValue("SteamPath") as string ?? "").Replace('/', '\\'); } catch { }
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) root = Path.Combine(PF86, "Steam");
        if (!Directory.Exists(root)) return;
        List<string> libs = new List<string>(); libs.Add(root);
        string vdf = Path.Combine(root, @"steamapps\libraryfolders.vdf");
        if (File.Exists(vdf)) foreach (string ln in File.ReadAllLines(vdf)) if (ln.Contains("\"path\"")) { string p = Val(ln); if (p.Length > 0 && !libs.Contains(p)) libs.Add(p); }
        string cache = Path.Combine(root, @"appcache\librarycache");
        foreach (string lib in libs)
        {
            string apps = Path.Combine(lib, "steamapps"); if (!Directory.Exists(apps)) continue;
            foreach (string acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
            {
                string id = "", name = "", dir = "";
                foreach (string ln in File.ReadAllLines(acf)) { if (ln.Contains("\"appid\"")) id = Val(ln); else if (ln.Contains("\"name\"") && name.Length == 0) name = Val(ln); else if (ln.Contains("\"installdir\"")) dir = Val(ln); }
                if (id.Length == 0 || name.Length == 0 || id == "228980" || name.StartsWith("Steam Linux Runtime") || name.StartsWith("Proton") || name.StartsWith("Steamworks")) continue;
                LibGame g = new LibGame(); g.Name = name; g.Launcher = "Steam"; g.Folder = Path.Combine(Path.Combine(apps, "common"), dir); g.LaunchUri = "steam://rungameid/" + id;
                string c = Path.Combine(cache, id + "_library_600x900.jpg");
                if (!File.Exists(c)) { string sub = Path.Combine(cache, id); if (Directory.Exists(sub)) { string[] f = Directory.GetFiles(sub, "library_600x900*.jpg", SearchOption.AllDirectories); if (f.Length > 0) c = f[0]; } }
                if (File.Exists(c)) g.Cover = c; l.Add(g);
            }
        }
    }
    static void Epic(List<LibGame> l)
    {
        string dir = Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", @"Epic\EpicGamesLauncher\Data\Manifests"); if (!Directory.Exists(dir)) return;
        JavaScriptSerializer js = new JavaScriptSerializer();
        foreach (string f in Directory.GetFiles(dir, "*.item"))
            try
            {
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                string name = d.ContainsKey("DisplayName") ? d["DisplayName"] as string : null, app = d.ContainsKey("AppName") ? d["AppName"] as string : null, loc = d.ContainsKey("InstallLocation") ? d["InstallLocation"] as string : "";
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(app)) continue;
                LibGame g = new LibGame(); g.Name = name; g.Launcher = "Epic"; g.Folder = loc ?? ""; g.LaunchUri = "com.epicgames.launcher://apps/" + app + "?action=launch&silent=true"; l.Add(g);
            }
            catch { }
    }
    static void Riot(List<LibGame> l)
    {
        string rc = null;
        try
        {
            string j = Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", @"Riot Games\RiotClientInstalls.json");
            if (File.Exists(j)) { Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(j)); if (d.ContainsKey("rc_default")) rc = d["rc_default"] as string; }
        }
        catch { }
        if (string.IsNullOrEmpty(rc) || !File.Exists(rc)) rc = @"C:\Riot Games\Riot Client\RiotClientServices.exe";
        if (!File.Exists(rc)) return;
        string parent = Path.GetDirectoryName(Path.GetDirectoryName(rc));
        string[][] games = new string[][] { new string[] { "VALORANT", "VALORANT", "valorant" }, new string[] { "League of Legends", "League of Legends", "league_of_legends" }, new string[] { "Legends of Runeterra", "LoR", "bacon" } };
        foreach (string[] g in games)
        {
            string folder = Path.Combine(parent, g[1]); if (!Directory.Exists(folder)) continue;
            LibGame x = new LibGame(); x.Name = g[0]; x.Launcher = "Riot"; x.Folder = folder; x.LaunchExe = rc; x.LaunchArgs = "--launch-product=" + g[2] + " --launch-patchline=live"; l.Add(x);
        }
    }
    static void Prism(List<LibGame> l)
    {
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string exe = null; foreach (string c in new string[] { Path.Combine(local, @"Programs\PrismLauncher\prismlauncher.exe"), @"C:\Program Files\PrismLauncher\prismlauncher.exe", Path.Combine(local, @"Programs\Prism Launcher\prismlauncher.exe") }) if (File.Exists(c)) { exe = c; break; }
        string inst = Path.Combine(roaming, @"PrismLauncher\instances"); if (!Directory.Exists(inst)) return;
        foreach (string d in Directory.GetDirectories(inst))
        {
            string cfg = Path.Combine(d, "instance.cfg"); if (!File.Exists(cfg)) continue; string name = Path.GetFileName(d);
            foreach (string ln in File.ReadAllLines(cfg)) if (ln.StartsWith("name=")) { name = ln.Substring(5).Trim(); break; }
            LibGame g = new LibGame(); g.Name = name; g.Launcher = "Prism (Minecraft)"; g.Folder = d; if (exe != null) { g.LaunchExe = exe; g.LaunchArgs = "--launch \"" + Path.GetFileName(d) + "\""; } l.Add(g);
        }
    }
    public static string Launch(LibGame g)
    {
        try
        {
            if (g.LaunchUri.Length > 0) { Process.Start(new ProcessStartInfo(g.LaunchUri) { UseShellExecute = true }); return "Starting " + g.Name + " through " + g.Launcher + "."; }
            if (g.LaunchExe.Length > 0) { Process.Start(new ProcessStartInfo(g.LaunchExe, g.LaunchArgs) { UseShellExecute = false }); return "Starting " + g.Name + "."; }
            return "No way to start " + g.Name + " from here (launcher not found).";
        }
        catch (Exception e) { return "Could not start " + g.Name + ": " + e.Message; }
    }
}

sealed class CoverBox : Control
{
    Image img;
    public CoverBox() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); BackColor = Theme.Card; }
    public string Letter = "";
    public void Show(string file, string letter)
    {
        if (img != null) { img.Dispose(); img = null; }
        Letter = letter ?? "";
        try { if (!string.IsNullOrEmpty(file) && File.Exists(file)) using (Image t = Image.FromFile(file)) img = new Bitmap(t); } catch { }
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.Clear(Theme.Card);
        if (img != null) { float k = Math.Min(Width / (float)img.Width, Height / (float)img.Height); int w = (int)(img.Width * k), h = (int)(img.Height * k); g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(img, (Width - w) / 2, (Height - h) / 2, w, h); return; }
        using (Font f = new Font("Segoe UI", 38f, FontStyle.Bold)) using (Brush b = new SolidBrush(Theme.Low)) { StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center; g.DrawString(Letter, f, b, new RectangleF(0, 0, Width, Height), sf); }
    }
    protected override void Dispose(bool d) { if (d && img != null) img.Dispose(); base.Dispose(d); }
}

class GameLibraryPage : ToolPage
{
    readonly RowList list, sessions; readonly CoverBox cover = new CoverBox(); List<LibGame> games = new List<LibGame>();
    public GameLibraryPage()
    {
        FlowCard c = Flow.Card("Library");
        list = new RowList(new string[] { "Game", "Launcher", "Last played", "Play time" }, new int[] { 0, 130, 120, 110 }); list.EmptyText = "Looking for games..."; c.Add(260, list);
        c.Add(46, Shell.Button("Start through its launcher", true, delegate { RowItem it = list.Selected; if (it == null) { Say("Select a game first."); return; } Say(GameLibrary.Launch((LibGame)it.Tag)); }),
            Shell.Button("Open install folder", false, delegate { RowItem it = list.Selected; if (it == null) return; string f = ((LibGame)it.Tag).Folder; if (Directory.Exists(f)) Process.Start("explorer.exe", "\"" + f + "\""); else Say("Folder not found."); }));
        c.Add(46, Shell.Button("Rescan", false, delegate { Scan(); }));
        c.Add(30, LookUi.Note("Games are read from Steam, Epic, Riot and Prism's own files. Start only opens the launcher or game; CuteTool never touches a running game. Play time is counted from when CuteTool saw the game start and end, so older play is not included."));
        Flow.Card("Cover").AddCapped(250, 190, cover);
        FlowCard s = Flow.Card("Recent sessions");
        sessions = new RowList(new string[] { "Date", "Game", "Length" }, new int[] { 150, 0, 110 }); sessions.EmptyText = "No sessions recorded yet."; s.Add(180, sessions);
        Flow.Card("State").Add(30, Status); Finish();
        list.SelectionChanged += delegate { RowItem it = list.Selected; if (it == null) { cover.Show(null, ""); return; } LibGame g = (LibGame)it.Tag; cover.Show(g.Cover, g.Name.Length > 0 ? g.Name.Substring(0, 1).ToUpperInvariant() : ""); };
        FillSessions(); Scan();
    }
    void Scan()
    {
        Say("Scanning..."); Run(delegate
        {
            List<LibGame> g = GameLibrary.Scan();
            Post(delegate { games = g; Fill(); Say(g.Count + " games found."); });
        });
    }
    void Fill()
    {
        Dictionary<string, PlayStats.Entry> st = PlayStats.All(); List<RowItem> rows = new List<RowItem>();
        foreach (LibGame g in games)
        {
            long secs = 0; DateTime last = DateTime.MinValue;
            if (g.Folder.Length > 0) foreach (PlayStats.Entry e in st.Values) if (e.Path.Length > 0 && e.Path.StartsWith(g.Folder, StringComparison.OrdinalIgnoreCase)) { secs += e.Seconds; if (e.Last > last) last = e.Last; }
            rows.Add(new RowItem(g, g.Name, g.Launcher, last == DateTime.MinValue ? "-" : last.ToString("d MMM yyyy"), secs > 0 ? PlayStats.Duration(secs) : "-"));
        }
        list.SetItems(rows);
    }
    void FillSessions() { List<RowItem> rows = new List<RowItem>(); foreach (string[] s in PlayStats.Sessions(15)) rows.Add(new RowItem(s, s[0], s[1], s[2])); sessions.SetItems(rows); }
}

// ---- clip organizer
class ClipPage : ToolPage
{
    sealed class Move { public string From, To, Game; }
    readonly RowList list; readonly PInput dest; readonly List<string> sources = new List<string>();
    static string LogFile { get { return Path.Combine(Config.Root, "clip-moves.txt"); } }
    static readonly string[] Ext = new string[] { ".mp4", ".mkv", ".mov", ".webm", ".avi" };
    static readonly string[] Generic = new string[] { "videos", "captures", "clips", "medal", "nvidia", "desktop", "downloads", "shadowplay", "geforce experience", "recordings", "radeon", "screenshots" };
    public ClipPage()
    {
        string vid = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        foreach (string s in new string[] { Path.Combine(vid, "Captures"), Path.Combine(vid, "Medal"), Path.Combine(vid, @"Medal\Clips"), Path.Combine(vid, "NVIDIA"), Path.Combine(vid, "Desktop"), Path.Combine(vid, "Radeon ReLive") }) if (Directory.Exists(s)) sources.Add(s);
        FlowCard c = Flow.Card("Folders");
        c.Add(30, LookUi.Note("Looking in: " + (sources.Count == 0 ? "(no clip folders found)" : string.Join(",  ", sources.ToArray()))));
        dest = new PInput(null, Path.Combine(vid, "Sorted clips"), 0, 0, 100, 38, false); c.Add(44, dest, Shell.Button("Pick other folder to scan", false, delegate { string f = ToolPage.PickFolder(); if (f != null) { sources.Add(f); Preview(); } }));
        FlowCard p = Flow.Card("Preview");
        list = new RowList(new string[] { "Clip", "Game", "Goes to" }, new int[] { 0, 170, 200 }); list.Boxes = true; list.EmptyText = "Nothing to sort."; p.Add(260, list);
        p.Add(46, Shell.Button("Scan", false, delegate { Preview(); }), Shell.Button("Move the ticked clips", true, delegate { MoveTicked(); }), Shell.Button("Undo the last move", false, delegate { Undo(); }));
        p.Add(30, LookUi.Note("Clips go to <folder>\\<game>\\<year-month>. The game comes from the folder NVIDIA and Medal put it in, or from the name before the date in Game Bar clips. Nothing is overwritten, and clips changed in the last two minutes are skipped."));
        Flow.Card("State").Add(30, Status); Finish(); Preview();
    }
    static string GameOf(string file, string root)
    {
        string dir = Path.GetFileName(Path.GetDirectoryName(file) ?? "");
        if (dir.Length > 0 && !Path.GetDirectoryName(file).Equals(root, StringComparison.OrdinalIgnoreCase) && Array.IndexOf(Generic, dir.ToLowerInvariant()) < 0) return Clean(dir);
        Match m = Regex.Match(Path.GetFileNameWithoutExtension(file), @"^(.*?)[\s_\-\.]*(\d{4}[-.]\d{2}[-.]\d{2})");
        if (m.Success && m.Groups[1].Value.Trim().Length > 1) return Clean(m.Groups[1].Value);
        return "Unsorted";
    }
    static string Clean(string s) { foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, ' '); return s.Trim().TrimEnd('.'); }
    void Preview()
    {
        string root = dest.Text.Trim(); List<RowItem> rows = new List<RowItem>();
        foreach (string src in sources)
        {
            if (root.Length > 0 && src.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            string[] files; try { files = Directory.GetFiles(src, "*.*", SearchOption.AllDirectories); } catch { continue; }
            foreach (string f in files)
            {
                try
                {
                    if (Array.IndexOf(Ext, Path.GetExtension(f).ToLowerInvariant()) < 0) continue; if (root.Length > 0 && f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime t = File.GetLastWriteTime(f); if ((DateTime.Now - t).TotalMinutes < 2) continue;
                    string game = GameOf(f, src); Move m = new Move(); m.From = f; m.Game = game; m.To = Path.Combine(Path.Combine(Path.Combine(root, game), t.ToString("yyyy-MM")), Path.GetFileName(f));
                    RowItem it = new RowItem(m, Path.GetFileName(f), game, game + "\\" + t.ToString("yyyy-MM")); it.Checked = true; rows.Add(it);
                }
                catch { }
            }
        }
        list.SetItems(rows); Say(rows.Count + " clips found.");
    }
    void MoveTicked()
    {
        List<RowItem> sel = list.Checked(); if (sel.Count == 0) { Say("Tick some clips first."); return; }
        int ok = 0, fail = 0; List<string> log = new List<string>();
        foreach (RowItem it in sel)
        {
            Move m = (Move)it.Tag;
            try
            {
                if (!File.Exists(m.From)) continue; Directory.CreateDirectory(Path.GetDirectoryName(m.To)); string to = m.To; int n = 2;
                while (File.Exists(to)) { to = Path.Combine(Path.GetDirectoryName(m.To), Path.GetFileNameWithoutExtension(m.To) + " (" + n + ")" + Path.GetExtension(m.To)); n++; }
                File.Move(m.From, to); log.Add(m.From + "|" + to); ok++;
            }
            catch { fail++; }
        }
        try { Directory.CreateDirectory(Config.Root); File.WriteAllLines(LogFile, log.ToArray()); } catch { }
        Say("Moved " + ok + " clips" + (fail > 0 ? "; " + fail + " could not be moved (in use?)." : ".")); Preview();
    }
    void Undo()
    {
        try
        {
            if (!File.Exists(LogFile)) { Say("Nothing to undo."); return; } int n = 0;
            foreach (string l in File.ReadAllLines(LogFile)) { string[] p = l.Split('|'); if (p.Length == 2 && File.Exists(p[1]) && !File.Exists(p[0])) { Directory.CreateDirectory(Path.GetDirectoryName(p[0])); File.Move(p[1], p[0]); n++; } }
            File.Delete(LogFile); Say("Put " + n + " clips back."); Preview();
        }
        catch (Exception e) { Say("Undo failed: " + e.Message); }
    }
}

// ---- streamer privacy mode
static class Streamer
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    static string StateFile { get { return Path.Combine(Config.Root, "streamer-mode.txt"); } }
    const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Push = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    public static bool On { get { return File.Exists(StateFile); } }
    static int Get(string key, string name, int def) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) { object v = k == null ? null : k.GetValue(name); return v is int ? (int)v : def; } } catch { return def; } }
    static void Put(string key, string name, int v) { try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(name, v, RegistryValueKind.DWord); } catch { } }
    static IntPtr DefView()
    {
        IntPtr p = FindWindow("Progman", null), v = FindWindowEx(p, IntPtr.Zero, "SHELLDLL_DefView", null); if (v != IntPtr.Zero) return v;
        IntPtr w = IntPtr.Zero; while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero) { v = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null); if (v != IntPtr.Zero) return v; }
        return IntPtr.Zero;
    }
    static void DesktopIcons(bool show)
    {
        try { bool shown = Get(Adv, "HideIcons", 0) == 0; if (shown == show) return; IntPtr v = DefView(); if (v != IntPtr.Zero) SendMessage(v, 0x111, new IntPtr(0x7402), IntPtr.Zero); else Put(Adv, "HideIcons", show ? 0 : 1); } catch { }
    }
    public static string Set(bool on)
    {
        try
        {
            Directory.CreateDirectory(Config.Root);
            if (on && !On)
            {
                File.WriteAllText(StateFile, Get(Adv, "HideIcons", 0) + "|" + Get(Push, "ToastEnabled", 1));
                DesktopIcons(false); Put(Push, "ToastEnabled", 0);
            }
            else if (!on && On)
            {
                string[] p = File.ReadAllText(StateFile).Split('|'); int icons = 0, toast = 1; if (p.Length == 2) { int.TryParse(p[0], out icons); int.TryParse(p[1], out toast); }
                DesktopIcons(icons == 0); Put(Push, "ToastEnabled", toast); File.Delete(StateFile);
            }
        }
        catch (Exception e) { return "Streamer mode: " + e.Message; }
        return on ? "Streamer mode on: desktop icons hidden, notifications off, Discord details hidden." : "Streamer mode off: everything is back.";
    }
    // what Discord shows while it is on
    public static void Mask(RpcSettings r)
    {
        r.Details = "Online"; r.State = ""; r.GameDetails = "In a game"; r.GameState = ""; r.LargeText = ""; r.SmallText = ""; r.B1Label = ""; r.B1Url = ""; r.B2Label = ""; r.B2Url = ""; r.Timer = 0; r.Rotate = "";
    }
}

class StreamerPage : ToolPage
{
    readonly VButton tile;
    public StreamerPage()
    {
        FlowCard c = Flow.Card("Streamer privacy mode");
        tile = new VButton(); tile.Text = "Streamer privacy mode"; tile.Sub = "for screen sharing and streams"; tile.Toggle = true; tile.On = Streamer.On;
        tile.Click += delegate { Say(Streamer.Set(!Streamer.On)); tile.On = Streamer.On; tile.Invalidate(); };
        c.Add(64, tile);
        c.Add(120, LookUi.Note("While it is on:\r\n\u2022 Desktop icons are hidden.\r\n\u2022 Windows notification banners are turned off, so messages cannot pop up on stream.\r\n\u2022 Discord Discord Status shows only \"Online\" or \"In a game\": no title, no track, no buttons, no timer.\r\nTurning it off puts each of these back as it was. It does not touch any game or the capture software."));
        Flow.Card("State").Add(30, Status); Finish();
    }
}

// ---- command line: "PUPPYTOOL.exe --cmd rpc on" drops a small file that the running CuteTool picks up within a few seconds
static class CliCommands
{
    static string Dir { get { return Path.Combine(Config.Root, "commands"); } }
    public static bool Handle(string[] args)
    {
        if (args == null || args.Length < 2 || !string.Equals(args[0], "--cmd", StringComparison.OrdinalIgnoreCase)) return false;
        try { Directory.CreateDirectory(Dir); File.WriteAllText(Path.Combine(Dir, DateTime.Now.Ticks + ".cmd"), string.Join(" ", args, 1, args.Length - 1)); } catch { }
        // "open <page>" also starts CuteTool when it is not running; the page opens as soon as it is up
        if (args[1].ToLowerInvariant() == "open") { try { using (System.Threading.Mutex.OpenExisting(@"Global\PUPPYTOOL", System.Security.AccessControl.MutexRights.Synchronize)) { } } catch (System.Threading.WaitHandleCannotBeOpenedException) { return false; } catch { } }
        return true;
    }
    public static void Poll(TrayApp app)
    {
        string[] files; try { if (!Directory.Exists(Dir)) return; files = Directory.GetFiles(Dir, "*.cmd"); } catch { return; }
        Array.Sort(files);
        foreach (string f in files)
        {
            string line = ""; try { if ((DateTime.Now - File.GetLastWriteTime(f)).TotalDays > 1) { File.Delete(f); continue; } line = File.ReadAllText(f).Trim(); File.Delete(f); } catch { continue; }
            string msg; try { msg = Run(app, line); } catch (Exception e) { msg = "Command failed: " + e.Message; }
            if (msg.Length > 0) app.Notify(msg);
        }
    }
    static FileSystemWatcher watch;
    /// Commands run at once: Windows reports the new file (before: seen at the next tick).
    public static void Listen(TrayApp app, System.Windows.Forms.Control ui)
    {
        try { IntPtr made = ui.Handle;   // the window must exist, or the event would arrive on another thread
            Directory.CreateDirectory(Dir); watch = new FileSystemWatcher(Dir, "*.cmd"); watch.SynchronizingObject = ui; watch.NotifyFilter = NotifyFilters.LastWrite; watch.Changed += delegate { try { Poll(app); } catch { } }; watch.EnableRaisingEvents = true; } catch (Exception e) { Log.W("commands: " + e.Message); }
    }
    static string Run(TrayApp app, string line)
    {
        string[] a = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); if (a.Length == 0) return "";
        string c = a[0].ToLowerInvariant(), rest = a.Length > 1 ? string.Join(" ", a, 1, a.Length - 1) : "";
        string v = a.Length > 1 ? a[1].ToLowerInvariant() : "";
        switch (c)
        {
            case "rpc":
                if (v == "profile") { string n = a.Length > 2 ? string.Join(" ", a, 2, a.Length - 2) : ""; foreach (string p in RpcProfiles.Names()) if (string.Equals(p, n, StringComparison.OrdinalIgnoreCase)) { RpcProfiles.Apply(app.Rpc, p); app.SaveRpc(); return "Presence profile: " + p; } return "No presence profile called " + n + ".";
                }
                if (v == "on" || v == "off" || v == "toggle") { bool want = v == "toggle" ? !app.Rpc.On : v == "on"; if (app.Rpc.On != want) app.ToggleRpc(); return "Discord Status " + (app.Rpc.On ? "on" : "off") + "."; }
                return "Usage: rpc on|off|toggle|profile <name>";
            case "open": app.Page(v.Length == 0 ? "home" : v); return "";
            case "streamer":
                { bool want = v == "toggle" ? !Streamer.On : v == "on"; if (v != "on" && v != "off" && v != "toggle") return "Usage: streamer on|off|toggle"; return Streamer.Set(want); }
            case "awake":
                if (v == "on") { PowerTimer.AwakeOn(0); return "Keeping the PC awake."; }
                if (v == "off") { PowerTimer.AwakeOff(); return "Sleep is allowed again."; }
                return "Usage: awake on|off";
            case "look":
                {
                    if (rest.Length == 0) return "Usage: look <name>";
                    if (app.ActiveGame.Length > 0) return "A game is running: the look is not changed now.";
                    Dictionary<string, string> m = null; string[] names = Look.BuiltinNames();
                    for (int i = 0; i < names.Length; i++) if (string.Equals(names[i], rest, StringComparison.OrdinalIgnoreCase)) m = Look.BuiltinMap(i);
                    if (m == null) foreach (string f in Look.UserLooks()) if (string.Equals(Path.GetFileNameWithoutExtension(f), rest, StringComparison.OrdinalIgnoreCase)) m = Look.FileMap(f);
                    if (m == null || m.Count == 0) return "No look called " + rest + ".";
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate { CuteIni.SetMany(m); CuteIni.Run("apply"); });
                    return "Look: " + rest;
                }
        }
        return "Unknown command " + c + ". Try open, rpc, look, streamer or awake.";
    }
}

// ---- first-run welcome (H1): shown once, reachable from the sidebar afterwards
static class Welcome
{
    static string Flag { get { return Path.Combine(Config.Root, "welcome-shown.txt"); } }
    public static bool Shown { get { return File.Exists(Flag); } }
    public static void MarkShown() { try { Directory.CreateDirectory(Config.Root); File.WriteAllText(Flag, DateTime.Now.ToString("o")); } catch { } }
}

class WelcomePage : ToolPage
{
    public WelcomePage(Action<string> go)
    {
        FlowCard a = Flow.Card("1  pick a look");
        a.Add(30, LookUi.Note("This colours the taskbar, Start menu, windows and tools. You can change it any time under Design."));
        string[] names = Look.BuiltinNames();
        for (int row = 0; row < names.Length; row += 2)
        {
            List<Control> r = new List<Control>();
            for (int j = row; j < Math.Min(names.Length, row + 2); j++) { int i = j; r.Add(Shell.Button(names[i], false, delegate { Say("Applying " + names[i] + "..."); Run(delegate { CuteIni.SetMany(Look.BuiltinMap(i)); CuteIni.Run("apply"); Post(delegate { Say("Look applied: " + names[i] + "."); }); }); })); }
            a.Add(46, r.ToArray());
        }
        FlowCard b = Flow.Card("2  mark your games");
        b.Add(30, LookUi.Note("CuteTool treats a program as a game when it is fullscreen from a game library, and you can add or remove programs by hand."));
        b.Add(46, Shell.Button("Open Games and apps", false, delegate { go("games"); }), Shell.Button("Open Game library", false, delegate { go("library"); }));
        FlowCard c = Flow.Card("3  Discord rich presence");
        c.Add(30, LookUi.Note("Optional. Shows what you are playing on your Discord profile. Needs a Discord application id once."));
        c.Add(46, Shell.Button("Set up Discord Status", false, delegate { go("rpc-edit"); }));
        FlowCard d = Flow.Card("4  done");
        d.Add(30, LookUi.Note("The tray icon stays in the corner of the taskbar. Press Ctrl+K inside CuteTool to search every page and setting."));
        d.Add(46, Shell.Button("Go to the dashboard", true, delegate { go("home"); }));
        Flow.Card("State").Add(30, Status); Finish();
    }
}

// ---- settings packs (H6): a JSON file of registry switches becomes a page of toggles, no C# needed
static class SettingsPacks
{
    public static string Dir { get { return Path.Combine(Config.Root, "packs"); } }
    public const string Sample = "{\n  \"title\": \"Example pack\",\n  \"description\": \"Delete this file or edit it. Each item is a registry DWORD that is switched between two values.\",\n  \"items\": [\n    {\n      \"label\": \"Show file extensions\",\n      \"description\": \"File names show .txt, .png and so on\",\n      \"risk\": \"low\",\n      \"key\": \"HKCU\\\\Software\\\\Microsoft\\\\Windows\\\\CurrentVersion\\\\Explorer\\\\Advanced\",\n      \"value\": \"HideFileExt\",\n      \"on\": 0,\n      \"off\": 1\n    }\n  ]\n}\n";
    public sealed class Item { public string Label = "", Description = "", Risk = "low", Hive = "HKCU", Path = "", Value = ""; public int On, Off; public string Error = ""; }
    public sealed class Pack { public string File = "", Title = "", Description = ""; public List<Item> Items = new List<Item>(); }
    public static List<Pack> Load()
    {
        List<Pack> l = new List<Pack>(); try { Directory.CreateDirectory(Dir); if (Directory.GetFiles(Dir, "*.json").Length == 0) File.WriteAllText(Path.Combine(Dir, "example.json"), Sample); } catch { }
        try
        {
            foreach (string f in Directory.GetFiles(Dir, "*.json"))
                try { l.Add(Parse(f, File.ReadAllText(f))); }
                catch (Exception e) { Pack bad = new Pack(); bad.File = f; bad.Title = Path.GetFileNameWithoutExtension(f); bad.Description = "Could not read this pack: " + e.Message; l.Add(bad); }
        }
        catch { }
        return l;
    }
    static string S(Dictionary<string, object> d, string k, string def) { return d.ContainsKey(k) && d[k] != null ? d[k].ToString() : def; }
    public static Pack Parse(string file, string json)
    {
        Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); Pack p = new Pack(); p.File = file; p.Title = S(d, "title", Path.GetFileNameWithoutExtension(file)); p.Description = S(d, "description", "");
        System.Collections.IEnumerable items = d.ContainsKey("items") ? d["items"] as System.Collections.IEnumerable : null;
        if (items != null) foreach (object o in items)
        {
            Dictionary<string, object> e = o as Dictionary<string, object>; if (e == null) continue; Item it = new Item();
            it.Label = S(e, "label", "(no label)"); it.Description = S(e, "description", ""); it.Risk = S(e, "risk", "low").ToLowerInvariant(); it.Value = S(e, "value", "");
            string key = S(e, "key", ""); int sl = key.IndexOf('\\'); string hive = sl > 0 ? key.Substring(0, sl).ToUpperInvariant() : ""; it.Hive = hive; it.Path = sl > 0 ? key.Substring(sl + 1) : "";
            int on, off; if (!int.TryParse(S(e, "on", "1"), out on)) on = 1; if (!int.TryParse(S(e, "off", "0"), out off)) off = 0; it.On = on; it.Off = off;
            if (hive != "HKCU" && hive != "HKLM") it.Error = "Only HKCU and HKLM keys are allowed.";
            else if (it.Value.Length == 0 || it.Path.Length == 0) it.Error = "Needs a key and a value name.";
            else if (key.IndexOf('"') >= 0 || it.Value.IndexOf('"') >= 0 || key.IndexOf('%') >= 0 || it.Value.IndexOf('%') >= 0 || key.IndexOf('&') >= 0 || key.IndexOf('^') >= 0) it.Error = "The key or value name has characters that are not allowed.";
            p.Items.Add(it);
        }
        return p;
    }
    public static bool IsOn(Item it)
    {
        try { using (RegistryKey k = (it.Hive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(it.Path)) { object v = k == null ? null : k.GetValue(it.Value); return v is int && (int)v == it.On; } } catch { return false; }
    }
    // "" on success
    public static string Set(Item it, bool on)
    {
        int v = on ? it.On : it.Off;
        try
        {
            if (it.Hive == "HKCU") { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(it.Path)) k.SetValue(it.Value, v, RegistryValueKind.DWord); return ""; }
            return Elevated.Run("reg add \"HKLM\\" + it.Path + "\" /v \"" + it.Value + "\" /t REG_DWORD /d " + v + " /f >nul");
        }
        catch (Exception e) { return e.Message; }
    }
}

class PacksPage : ToolPage
{
    public PacksPage() { Rebuild(); }
    void Rebuild()
    {
        // the whole page is built again so a pack added in the folder shows up
        Flow.Clear();
        FlowCard top = Flow.Card("Settings packs");
        top.Add(54, LookUi.Note("Drop a .json file into the packs folder and it shows up here as a page of switches. Each item changes one registry DWORD between two values (HKCU directly, HKLM after a Windows permission prompt). Nothing else can be run from a pack."));
        top.Add(46, Shell.Button("Open the packs folder", false, delegate { try { Directory.CreateDirectory(SettingsPacks.Dir); Process.Start("explorer.exe", "\"" + SettingsPacks.Dir + "\""); } catch { } }), Shell.Button("Reload", false, delegate { Rebuild(); }));
        foreach (SettingsPacks.Pack p in SettingsPacks.Load())
        {
            FlowCard c = Flow.Card(p.Title);
            if (p.Description.Length > 0) c.Add(40, LookUi.Note(p.Description));
            foreach (SettingsPacks.Item it0 in p.Items)
            {
                SettingsPacks.Item it = it0;
                VButton t = new VButton(); t.Text = it.Label; t.Sub = it.Error.Length > 0 ? it.Error : (it.Risk == "low" ? "" : "⚠ " + it.Risk + " risk. ") + it.Description + (it.Hive == "HKLM" ? "  (needs administrator)" : ""); t.Toggle = true;
                if (it.Error.Length > 0) { t.Enabled = false; }
                else
                {
                    t.On = SettingsPacks.IsOn(it);
                    t.Click += delegate { bool want = !SettingsPacks.IsOn(it); string err = SettingsPacks.Set(it, want); t.On = SettingsPacks.IsOn(it); t.Invalidate(); Say(err.Length > 0 ? "Could not change it: " + err : it.Label + (t.On ? ": on" : ": off") + ". Some settings apply after you sign in again."); };
                }
                c.Add(58, t);
            }
        }
        Flow.Card("State").Add(30, Status); Finish();
    }
}
