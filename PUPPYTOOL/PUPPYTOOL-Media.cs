// PUPPYTOOL-Media.cs - Now Playing (C# 5): what plays on this PC, the taskbar bar, the flyout.
//   MediaSession - Windows' media sessions (the source behind the volume flyout). Listens to Windows' events; nothing is polled
//                  while a song simply plays. Commands go to the session that is shown, their answer is checked, and the real
//                  state is read back afterwards. Also feeds Discord Status, which has its own state and is not touched by the
//                  choice made in the bar.
//   NowArt       - covers: loaded in the background, at most 16 kept, never shown for another song.
//   NowBar       - the bar on the taskbar. NowFlyout - the window that opens from it.
// WinRT is reached by reflection, as before, so nothing extra is compiled.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

/// One media session as Windows reported it. Never changed after it was made, so any thread may read it.
sealed class NowState
{
    public string Id = "", App = "", Title = "", Artist = "", Album = "", Status = "";
    public bool Prev, Next, Play, Pause, Toggle, Seek, Shuffle, Repeat, ShuffleOn; public int RepeatMode;   // 0 off, 1 track, 2 list
    public double Position, Length, Rate = 1; public DateTime At = DateTime.UtcNow;                          // Position was true at At
    public bool Playing { get { return Status == "Playing"; } }
    public bool HasTime { get { return Length > 1; } }
    public double Now { get { double p = Position + (Playing ? (DateTime.UtcNow - At).TotalSeconds * Rate : 0); return Math.Max(0, Length > 0 ? Math.Min(Length, p) : p); } }
    public string ArtKey { get { return Id + "\n" + Title + "\n" + Artist + "\n" + Album; } }
    public bool Same(NowState o)
    {
        return o != null && Id == o.Id && Title == o.Title && Artist == o.Artist && Album == o.Album && Status == o.Status && Prev == o.Prev && Next == o.Next && Play == o.Play && Pause == o.Pause && Toggle == o.Toggle
            && Seek == o.Seek && Shuffle == o.Shuffle && Repeat == o.Repeat && ShuffleOn == o.ShuffleOn && RepeatMode == o.RepeatMode && Math.Abs(Length - o.Length) < 0.5 && Math.Abs(Now - o.Now) < 2;
    }
    public static string Clock(double s) { if (s < 0 || double.IsNaN(s) || s > 360000) s = 0; int t = (int)s; return t >= 3600 ? (t / 3600) + ":" + ((t / 60) % 60).ToString("00") + ":" + (t % 60).ToString("00") : (t / 60) + ":" + (t % 60).ToString("00"); }
    // "Spotify.exe", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "308046B0AF4A39CB" -> a name people know
    public static string AppName(string id)
    {
        string l = (id ?? "").ToLowerInvariant();
        string[,] known = { { "spotify", "Spotify" }, { "zunemusic", "Media Player" }, { "zunevideo", "Films & TV" }, { "msedge", "Edge" }, { "microsoftedge", "Edge" }, { "chrome", "Chrome" }, { "308046b0af4a39cb", "Firefox" }, { "firefox", "Firefox" }, { "brave", "Brave" }, { "opera", "Opera" }, { "vivaldi", "Vivaldi" },
            { "vlc", "VLC" }, { "foobar", "foobar2000" }, { "musicbee", "MusicBee" }, { "aimp", "AIMP" }, { "itunes", "iTunes" }, { "applemusic", "Apple Music" }, { "tidal", "TIDAL" }, { "deezer", "Deezer" }, { "amazonmusic", "Amazon Music" }, { "discord", "Discord" }, { "youtube", "YouTube Music" }, { "cider", "Cider" }, { "mpv", "mpv" }, { "potplayer", "PotPlayer" } };
        for (int i = 0; i < known.GetLength(0); i++) if (l.Contains(known[i, 0])) return known[i, 1];
        string n = MediaSession.Base(id); int k = n.IndexOf('!'); if (k > 0) n = n.Substring(0, k); k = n.IndexOf('_'); if (k > 0) n = n.Substring(0, k);
        k = n.LastIndexOf('\\'); if (k >= 0) n = n.Substring(k + 1); if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4); k = n.LastIndexOf('.'); if (k >= 0 && k < n.Length - 1) n = n.Substring(k + 1);
        return n.Length == 0 ? "Media" : n;
    }
}

static class MediaSession
{
    // ---- what others use
    public static volatile string Status = "";
    public static volatile bool BarWanted;                 // the bar or the flyout is on screen
    public static event Action Changed;                    // on a worker thread
    public static string Pinned = "";                      // app id chosen for good (settings); "" = automatic
    static string chosen = "";                             // app id chosen until that app stops
    static readonly object gate = new object();
    static List<NowState> list = new List<NowState>(); static string systemId = "";
    static string song = "", artist = ""; static DateTime fresh = DateTime.MinValue;   // Discord Status: Spotify only, never the bar's choice
    static volatile bool rpcWanted; static Thread worker; static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static readonly Queue<Action> work = new Queue<Action>(); static volatile bool dirty = true;
    public static int Reads;                               // how often Windows was asked (tests, diagnostics)

    public static void Poll(bool on) { rpcWanted = on; if (on || BarWanted) Ensure(); }
    public static void Want(bool on) { if (BarWanted == on) return; BarWanted = on; if (on) Ensure(); dirty = true; wake.Set(); }
    /// true = Windows answered recently (song "" = Spotify is not playing). Discord Status asks this.
    public static bool Current(out string so, out string ar) { lock (gate) { so = song; ar = artist; return (DateTime.Now - fresh).TotalSeconds < 45; } }
    public static List<NowState> All() { lock (gate) return new List<NowState>(list); }
    /// The session the bar shows: the pinned app, the app picked for now, or the one Windows itself would control.
    public static NowState Shown() { lock (gate) return Pick(list, Pinned, chosen, systemId); }
    public static NowState Pick(List<NowState> all, string pinned, string picked, string system)
    {
        foreach (string want in new string[] { pinned, picked }) if (!string.IsNullOrEmpty(want)) foreach (NowState s in all) if (s.Id == want && s.Title.Length > 0) return s;
        if (!string.IsNullOrEmpty(pinned)) return null;    // a pinned app that is closed: show nothing rather than another app
        NowState sys = null, playing = null, any = null;
        foreach (NowState s in all) { if (s.Title.Length == 0) continue; if (s.Id == system && sys == null) sys = s; if (s.Playing && playing == null) playing = s; if (any == null) any = s; }
        if (sys != null && (sys.Playing || playing == null)) return sys;
        return playing ?? sys ?? any;
    }
    public static void Test(NowState n) { lock (gate) { list = new List<NowState>(); if (n != null) list.Add(n); systemId = n == null ? "" : n.Id; } }   // CI
    public static string Chosen { get { return chosen; } }
    public static void Choose(string id) { chosen = id ?? ""; Raise(); }
    static void Raise() { Action a = Changed; if (a != null) try { a(); } catch (Exception e) { Log.W("now playing: " + e.Message); } }

    // ---- commands: "prev", "next", "toggle", "seek" (value = seconds), "shuffle" (0/1), "repeat" (0/1/2)
    /// Sends a command to one session, checks Windows' answer and reads the state back. done(true) only when the app took it.
    public static void Command(string id, string what, double value, Action<bool> done)
    {
        Ensure();
        lock (work) work.Enqueue(delegate
        {
            bool ok = false; string why = "";
            try
            {
                Session s = Find(id);
                if (s == null) why = "the app is closed";
                else
                {
                    object op = what == "prev" ? M(s.O, "TrySkipPreviousAsync") : what == "next" ? M(s.O, "TrySkipNextAsync") : what == "toggle" ? M(s.O, "TryTogglePlayPauseAsync")
                        : what == "seek" ? M(s.O, "TryChangePlaybackPositionAsync", (long)(Math.Max(0, value) * 1e7)) : what == "shuffle" ? M(s.O, "TryChangeShuffleActiveAsync", value > 0)
                        : what == "repeat" ? M(s.O, "TryChangeAutoRepeatModeAsync", Enum.ToObject(tRepeat, (int)value)) : null;
                    object r = op == null ? null : Await(op, typeof(bool)); ok = r is bool && (bool)r; if (!ok) why = r == null ? "no answer" : "the app refused";
                }
            }
            catch (Exception e) { why = Inner(e); }
            if (!ok) Log.W("now playing: " + what + ": " + why);
            dirty = true;                                       // the real state, whatever the answer was
            if (done != null) try { done(ok); } catch { }
            // most apps change a moment after they answer
            System.Threading.Timer t = null; t = new System.Threading.Timer(delegate { dirty = true; wake.Set(); t.Dispose(); }, null, 350, Timeout.Infinite);
        });
        wake.Set();
    }

    // ---- the worker: the only thread that talks to Windows
    sealed class Session { public object O; public string Id; public List<KeyValuePair<EventInfo, object>> Tokens = new List<KeyValuePair<EventInfo, object>>(); public bool PropsDirty = true; public NowState Last; }
    static readonly List<Session> sessions = new List<Session>(); static readonly List<KeyValuePair<EventInfo, object>> mgrTokens = new List<KeyValuePair<EventInfo, object>>();
    static object mgr; static DateTime tryAt = DateTime.MinValue; static MethodInfo asTask; static Type tMgr, tProps, tStream, tRepeat; static MethodInfo toStream; static volatile bool sessionsDirty = true;
    static void Ensure() { lock (gate) { if (worker != null) return; worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Now playing"; worker.Start(); } }
    static string Inner(Exception e) { while (e.InnerException != null) e = e.InnerException; return e.Message; }
    static object P(object o, string name) { if (o == null) return null; PropertyInfo p = o.GetType().GetProperty(name); return p == null ? null : p.GetValue(o, null); }
    static object M(object o, string name, params object[] a)
    {
        if (o == null) return null; Type[] t = new Type[a.Length]; for (int i = 0; i < a.Length; i++) t[i] = a[i].GetType();
        MethodInfo m = o.GetType().GetMethod(name, t); return m == null ? null : m.Invoke(o, a);
    }
    static bool B(object o, string name) { object v = P(o, name); return v is bool && (bool)v; }
    static object Await(object op, Type t)
    {
        System.Threading.Tasks.Task task = (System.Threading.Tasks.Task)asTask.MakeGenericMethod(t).Invoke(null, new object[] { op });
        if (!task.Wait(3000) || task.IsFaulted || task.IsCanceled) return null;
        return task.GetType().GetProperty("Result").GetValue(task, null);
    }
    static bool Init()
    {
        if (mgr != null) return true;
        if (DateTime.Now < tryAt) return false;
        tryAt = DateTime.Now.AddSeconds(60);
        try
        {
            string ns = "Windows.Media.Control.GlobalSystemMediaTransportControls", tail = ", Windows.Media.Control, ContentType=WindowsRuntime";
            tMgr = Type.GetType(ns + "SessionManager" + tail, true); tProps = Type.GetType(ns + "SessionMediaProperties" + tail, true);
            tRepeat = Type.GetType("Windows.Media.MediaPlaybackAutoRepeatMode, Windows.Media, ContentType=WindowsRuntime", true);
            tStream = Type.GetType("Windows.Storage.Streams.IRandomAccessStreamWithContentType, Windows.Storage.Streams, ContentType=WindowsRuntime", true);
            Assembly wr = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            foreach (MethodInfo m in wr.GetType("System.WindowsRuntimeSystemExtensions", true).GetMethods())
            { ParameterInfo[] ps = m.GetParameters(); if (m.Name == "AsTask" && ps.Length == 1 && ps[0].ParameterType.Name == "IAsyncOperation`1") { asTask = m; break; } }
            foreach (MethodInfo m in wr.GetType("System.IO.WindowsRuntimeStreamExtensions", true).GetMethods()) if (m.Name == "AsStreamForRead" && m.GetParameters().Length == 1) toStream = m;
            if (asTask == null) throw new Exception("AsTask not found");
            mgr = Await(tMgr.GetMethod("RequestAsync").Invoke(null, null), tMgr);
            if (mgr == null) throw new Exception("Windows didn't hand out the media session manager");
            Hook(mgr, "SessionsChanged", mgrTokens, delegate { sessionsDirty = true; Dirty(); });
            Hook(mgr, "CurrentSessionChanged", mgrTokens, delegate { Dirty(); });
            Log.W("media session: ready");
        }
        catch (Exception e) { mgr = null; Status = "Windows media sessions unavailable"; Log.W("media session: " + Inner(e)); }
        return mgr != null;
    }
    public static string Base(string id) { int k = (id ?? "").IndexOf('\t'); return k < 0 ? id ?? "" : id.Substring(0, k); }
    static void Dirty() { dirty = true; wake.Set(); }
    // WinRT events cannot be added with EventInfo.AddEventHandler; their add method returns a token that removes them again
    sealed class Relay { public Action A; public void On(object sender, object args) { try { A(); } catch { } } }
    static void Hook(object o, string ev, List<KeyValuePair<EventInfo, object>> tokens, Action a)
    {
        EventInfo e = o.GetType().GetEvent(ev); if (e == null) return;
        Relay r = new Relay(); r.A = a;
        Delegate d = Delegate.CreateDelegate(e.EventHandlerType, r, typeof(Relay).GetMethod("On"));
        tokens.Add(new KeyValuePair<EventInfo, object>(e, e.GetAddMethod().Invoke(o, new object[] { d })));
    }
    static void Unhook(object o, List<KeyValuePair<EventInfo, object>> tokens) { foreach (KeyValuePair<EventInfo, object> t in tokens) try { t.Key.GetRemoveMethod().Invoke(o, new object[] { t.Value }); } catch { } tokens.Clear(); }
    static Session Find(string id) { if (!Init()) return null; if (sessionsDirty) ReadSessions(); foreach (Session s in sessions) if (s.Id == id) return s; return null; }

    static void ReadSessions()
    {
        sessionsDirty = false;
        foreach (Session s in sessions) Unhook(s.O, s.Tokens);   // sessions of closed apps must not be held
        List<Session> old = new List<Session>(sessions); sessions.Clear();
        System.Collections.IEnumerable all = M(mgr, "GetSessions") as System.Collections.IEnumerable; if (all == null) return;
        foreach (object o in all)
        {
            Session s = new Session(); s.O = o; s.Id = Convert.ToString(P(o, "SourceAppUserModelId")); Session me = s;
            Hook(o, "MediaPropertiesChanged", s.Tokens, delegate { me.PropsDirty = true; Dirty(); });
            Hook(o, "PlaybackInfoChanged", s.Tokens, delegate { Dirty(); });
            Hook(o, "TimelinePropertiesChanged", s.Tokens, delegate { Dirty(); });
            int twin = 0; foreach (Session p in sessions) if (Base(p.Id) == s.Id) twin++; if (twin > 0) s.Id += "\t" + twin;   // two tabs of one browser
            foreach (Session p in old) if (p.Id == s.Id) s.Last = p.Last;
            sessions.Add(s); if (sessions.Count >= 12) break;
        }
    }
    static NowState Read(Session s)
    {
        NowState n = new NowState(); n.Id = s.Id; n.App = NowState.AppName(s.Id);
        object info = M(s.O, "GetPlaybackInfo"), c = P(info, "Controls"); n.Status = Convert.ToString(P(info, "PlaybackStatus"));
        n.Prev = B(c, "IsPreviousEnabled"); n.Next = B(c, "IsNextEnabled"); n.Play = B(c, "IsPlayEnabled"); n.Pause = B(c, "IsPauseEnabled"); n.Toggle = B(c, "IsPlayPauseToggleEnabled") || n.Play || n.Pause;
        n.Seek = B(c, "IsPlaybackPositionEnabled"); n.Shuffle = B(c, "IsShuffleEnabled"); n.Repeat = B(c, "IsRepeatEnabled");
        object sh = P(info, "IsShuffleActive"), rp = P(info, "AutoRepeatMode"), ra = P(info, "PlaybackRate"); n.ShuffleOn = sh is bool && (bool)sh; if (rp != null) n.RepeatMode = Convert.ToInt32(rp); if (ra is double && (double)ra > 0) n.Rate = (double)ra;
        object t = M(s.O, "GetTimelineProperties");
        if (t != null)
        {
            TimeSpan a = (TimeSpan)P(t, "StartTime"), e = (TimeSpan)P(t, "EndTime"), p = (TimeSpan)P(t, "Position"); DateTimeOffset u = (DateTimeOffset)P(t, "LastUpdatedTime");
            n.Length = (e - a).TotalSeconds; n.Position = (p - a).TotalSeconds; n.At = u.Year > 2000 ? u.UtcDateTime : DateTime.UtcNow; if (n.At > DateTime.UtcNow) n.At = DateTime.UtcNow;
        }
        if (s.PropsDirty || s.Last == null || s.Last.Title.Length == 0)
        {
            object props = Await(M(s.O, "TryGetMediaPropertiesAsync"), tProps); s.PropsDirty = props == null;   // no answer (an app that is closing): asked again at the next event
            n.Title = Convert.ToString(P(props, "Title")).Trim(); n.Artist = Convert.ToString(P(props, "Artist")).Trim(); n.Album = Convert.ToString(P(props, "AlbumTitle")).Trim();
            if (props != null && n.Title.Length > 0 && BarWanted) NowArt.Load(n.ArtKey, P(props, "Thumbnail"), Fetch);
        }
        else { n.Title = s.Last.Title; n.Artist = s.Last.Artist; n.Album = s.Last.Album; }
        s.Last = n;
        return n;
    }
    static byte[] Fetch(object thumb)
    {
        object st = Await(M(thumb, "OpenReadAsync"), tStream); if (st == null || toStream == null) return null;
        try { using (Stream src = (Stream)toStream.Invoke(null, new object[] { st })) using (MemoryStream o = new MemoryStream()) { byte[] b = new byte[65536]; int n; while ((n = src.Read(b, 0, b.Length)) > 0) { o.Write(b, 0, n); if (o.Length > 12000000) return null; } return o.ToArray(); } }
        finally { IDisposable d = st as IDisposable; if (d != null) d.Dispose(); }
    }
    static void Loop()
    {
        while (true)
        {
            // events wake this thread. The long wait is only a safety net for apps that forget to report a change.
            bool live = BarWanted || rpcWanted;
            wake.WaitOne(live ? (mgr == null ? 15000 : 20000) : Timeout.Infinite);
            while (true) { Action a = null; lock (work) if (work.Count > 0) a = work.Dequeue(); if (a == null) break; a(); }
            if (!BarWanted && !rpcWanted) { if (mgr != null) Release(); continue; }
            Thread.Sleep(40);   // one song change raises several events: read once
            dirty = false;
            try
            {
                if (!Init()) continue;
                Interlocked.Increment(ref Reads);
                if (sessionsDirty) ReadSessions();
                List<NowState> l = new List<NowState>(); string so = "", ar = "";
                foreach (Session s in sessions.ToArray())
                {
                    try { NowState n = Read(s); l.Add(n); if (n.Playing && so.Length == 0 && s.Id.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0) { so = n.Title; ar = n.Artist; } }
                    catch (Exception e) { sessionsDirty = true; Log.W("media session: " + s.Id + ": " + Inner(e)); }   // the app closed between the two calls
                }
                object cur = M(mgr, "GetCurrentSession"); string sys = cur == null ? "" : Convert.ToString(P(cur, "SourceAppUserModelId")), one = sys;
                foreach (NowState n in l) if (Base(n.Id) == one && n.Playing) { sys = n.Id; break; }
                bool diff;
                lock (gate)
                {
                    diff = l.Count != list.Count || sys != systemId; if (!diff) for (int i = 0; i < l.Count; i++) if (!l[i].Same(list[i])) { diff = true; break; }
                    list = l; systemId = sys; song = so; artist = ar; fresh = DateTime.Now;
                    if (chosen.Length > 0) { bool there = false; foreach (NowState n in l) if (n.Id == chosen) there = true; if (!there) chosen = ""; }   // that app closed: back to automatic
                }
                Status = "ok";
                if (diff) Raise();
            }
            catch (Exception e) { Status = "media session: " + Inner(e); Log.W("media session: " + Inner(e)); sessionsDirty = true; Thread.Sleep(1000); }
        }
    }
    static void Release()
    {
        foreach (Session s in sessions) Unhook(s.O, s.Tokens); sessions.Clear(); Unhook(mgr, mgrTokens); mgr = null; tryAt = DateTime.MinValue; sessionsDirty = true;
        lock (gate) { list = new List<NowState>(); song = artist = ""; fresh = DateTime.MinValue; }
        NowArt.Clear();
    }

    // ---- the app behind a session
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    public static string ProcessOf(string id)
    {
        string l = Base(id).ToLowerInvariant();
        foreach (string n in new string[] { "spotify", "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "vlc", "foobar2000", "musicbee", "aimp", "itunes", "applemusic", "tidal", "deezer", "cider", "mpv", "discord" }) if (l.Contains(n)) return n;
        if (l == "308046b0af4a39cb") return "firefox";
        int k = l.LastIndexOf('\\'); if (k >= 0) l = l.Substring(k + 1); return l.EndsWith(".exe") ? l.Substring(0, l.Length - 4) : "";
    }
    public static void Activate(string id)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                string pn = ProcessOf(id);
                if (pn.Length > 0) foreach (Process p in Process.GetProcessesByName(pn)) using (p) { IntPtr h = p.MainWindowHandle; if (h == IntPtr.Zero) continue; if (IsIconic(h)) ShowWindow(h, 9); SetForegroundWindow(h); return; }
                if (!string.IsNullOrEmpty(id)) Process.Start("explorer.exe", "shell:AppsFolder\\" + Base(id));   // a Store app, or one that is only in the tray
            }
            catch (Exception e) { Log.W("now playing: open app: " + e.Message); }
        });
    }
}

// ---- cover pictures: small copies, at most 16, one load at a time per song
static class NowArt
{
    const int Max = 16, Px = 320;
    static readonly object gate = new object(); static readonly Dictionary<string, Bitmap> have = new Dictionary<string, Bitmap>(); static readonly List<string> order = new List<string>(); static readonly HashSet<string> busy = new HashSet<string>();
    public static event Action Ready;
    /// The cover of exactly this song, or null. The caller must not dispose it.
    public static Bitmap Get(string key) { lock (gate) { Bitmap b; return key != null && have.TryGetValue(key, out b) ? b : null; } }
    public static int Count { get { lock (gate) return have.Count; } }
    public static void Load(string key, object thumb, Func<object, byte[]> fetch)
    {
        lock (gate) { if (have.ContainsKey(key) || busy.Contains(key)) return; if (thumb == null) { Put(key, null); return; } busy.Add(key); }
        ThreadPool.QueueUserWorkItem(delegate
        {
            Bitmap b = null;
            try { byte[] d = fetch(thumb); if (d != null && d.Length > 0) using (MemoryStream m = new MemoryStream(d)) using (Image i = Image.FromStream(m)) b = Fit(i); } catch { }
            lock (gate) { busy.Remove(key); if (b != null) Put(key, b); }   // no picture: the next change of this song asks again
            Action a = Ready; if (b != null && a != null) try { a(); } catch { }
        });
    }
    public static Bitmap Fit(Image i)
    {
        int s = Math.Min(i.Width, i.Height), p = Math.Min(Px, s); if (s < 1) return null;
        Bitmap b = new Bitmap(p, p, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(i, new Rectangle(0, 0, p, p), new Rectangle((i.Width - s) / 2, (i.Height - s) / 2, s, s), GraphicsUnit.Pixel); }
        return b;
    }
    static void Put(string key, Bitmap b) { have[key] = b; order.Remove(key); order.Add(key); while (order.Count > Max) { have.Remove(order[0]); order.RemoveAt(0); } }   // not disposed: a window may be drawing it; the collector frees it
    public static void Clear() { lock (gate) { have.Clear(); order.Clear(); } }
    public static void Test(string key, Bitmap b) { lock (gate) Put(key, b); }
}

// ---- drawing shared by the bar, the flyout and the settings preview
static class NowDraw
{
    public const int Minimal = 0, Compact = 1, Expanded = 2;
    public static readonly string[] Layouts = { "Minimal", "Compact", "Expanded" };
    public static float WidthOf(int layout) { return layout == Minimal ? 116 : layout == Compact ? 224 : 336; }   // at 96 dpi
    /// The largest layout that fits; -1 = there is no room (then the bar hides instead of covering something).
    public static int LayoutFor(float room, int want) { for (int l = want; l >= 0; l--) if (WidthOf(l) <= room) return l; return -1; }
    public sealed class Zones { public RectangleF Art, Text, Prev, Play, Next; }

    public static void Glyph(Graphics g, int what, RectangleF r, Color c)   // 0 previous, 1 play, 2 pause, 3 next, 4 shuffle, 5 repeat, 6 repeat one, 7 speaker, 8 muted, 9 note
    {
        float x = r.X + r.Width / 2, y = r.Y + r.Height / 2, u = Math.Min(r.Width, r.Height) / 24f;
        using (SolidBrush b = new SolidBrush(c)) using (Pen p = new Pen(c, 1.8f * u)) using (GraphicsPath q = new GraphicsPath())
        {
            p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
            if (what == 0 || what == 3)
            {
                float d = what == 0 ? -1 : 1;
                q.AddPolygon(new PointF[] { new PointF(x - d * 6 * u, y - 6.5f * u), new PointF(x - d * 6 * u, y + 6.5f * u), new PointF(x + d * 4 * u, y) }); g.FillPath(b, q);
                using (Pen e = new Pen(c, 2.4f * u)) { e.StartCap = e.EndCap = LineCap.Round; g.DrawLine(e, x + d * 6 * u, y - 5.4f * u, x + d * 6 * u, y + 5.4f * u); }
            }
            else if (what == 1) { using (Pen e = new Pen(c, 2f * u)) { e.LineJoin = LineJoin.Round; q.AddPolygon(new PointF[] { new PointF(x - 4.5f * u, y - 7 * u), new PointF(x - 4.5f * u, y + 7 * u), new PointF(x + 7 * u, y) }); g.FillPath(b, q); g.DrawPath(e, q); } }
            else if (what == 2) { using (Pen e = new Pen(c, 4f * u)) { e.StartCap = e.EndCap = LineCap.Round; g.DrawLine(e, x - 4 * u, y - 5.5f * u, x - 4 * u, y + 5.5f * u); g.DrawLine(e, x + 4 * u, y - 5.5f * u, x + 4 * u, y + 5.5f * u); } }
            else if (what == 4) { g.DrawBezier(p, x - 8 * u, y - 5 * u, x - 1 * u, y - 5 * u, x, y + 5 * u, x + 7 * u, y + 5 * u); g.DrawBezier(p, x - 8 * u, y + 5 * u, x - 1 * u, y + 5 * u, x, y - 5 * u, x + 7 * u, y - 5 * u); foreach (int s in new int[] { -1, 1 }) g.DrawLines(p, new PointF[] { new PointF(x + 5 * u, y + s * 5 * u - 2.6f * u), new PointF(x + 8 * u, y + s * 5 * u), new PointF(x + 5 * u, y + s * 5 * u + 2.6f * u) }); }
            else if (what == 5 || what == 6)
            {
                g.DrawLines(p, new PointF[] { new PointF(x - 8 * u, y), new PointF(x - 8 * u, y - 5 * u), new PointF(x + 7 * u, y - 5 * u) }); g.DrawLines(p, new PointF[] { new PointF(x + 8 * u, y), new PointF(x + 8 * u, y + 5 * u), new PointF(x - 7 * u, y + 5 * u) });
                g.DrawLines(p, new PointF[] { new PointF(x + 5 * u, y - 7.6f * u), new PointF(x + 7.8f * u, y - 5 * u), new PointF(x + 5 * u, y - 2.4f * u) }); g.DrawLines(p, new PointF[] { new PointF(x - 5 * u, y + 7.6f * u), new PointF(x - 7.8f * u, y + 5 * u), new PointF(x - 5 * u, y + 2.4f * u) });
                if (what == 6) using (Font f = new Font("Segoe UI", 8.5f * u, FontStyle.Bold, GraphicsUnit.Pixel)) using (StringFormat sf = new StringFormat()) { sf.Alignment = sf.LineAlignment = StringAlignment.Center; g.DrawString("1", f, b, new RectangleF(x - 6 * u, y - 6 * u, 12 * u, 12.6f * u), sf); }
            }
            else if (what == 7 || what == 8)
            {
                q.AddPolygon(new PointF[] { new PointF(x - 8 * u, y - 3 * u), new PointF(x - 5 * u, y - 3 * u), new PointF(x - 0.5f * u, y - 6.5f * u), new PointF(x - 0.5f * u, y + 6.5f * u), new PointF(x - 5 * u, y + 3 * u), new PointF(x - 8 * u, y + 3 * u) }); g.FillPath(b, q);
                if (what == 7) { g.DrawArc(p, x - 2 * u, y - 4 * u, 7 * u, 8 * u, -55, 110); g.DrawArc(p, x - 3 * u, y - 7 * u, 12 * u, 14 * u, -50, 100); } else { g.DrawLine(p, x + 3 * u, y - 3 * u, x + 8.5f * u, y + 3 * u); g.DrawLine(p, x + 8.5f * u, y - 3 * u, x + 3 * u, y + 3 * u); }
            }
            else { g.DrawLine(p, x - 3 * u, y + 5 * u, x - 3 * u, y - 6 * u); g.DrawLine(p, x - 3 * u, y - 6 * u, x + 6 * u, y - 7.5f * u); g.DrawLine(p, x + 6 * u, y - 7.5f * u, x + 6 * u, y + 3.5f * u); g.FillEllipse(b, x - 7.6f * u, y + 2.6f * u, 5.6f * u, 4.8f * u); g.FillEllipse(b, x + 1.4f * u, y + 1f * u, 5.6f * u, 4.8f * u); }
        }
    }
    public static void Cover(Graphics g, Bitmap art, RectangleF r, float rad)
    {
        using (GraphicsPath p = Theme.Round(r, rad))
        {
            if (art != null)
            {
                try { using (TextureBrush t = new TextureBrush(art, WrapMode.Clamp)) { t.TranslateTransform(r.X, r.Y); t.ScaleTransform(r.Width / art.Width, r.Height / art.Height); InterpolationMode im = g.InterpolationMode; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.FillPath(t, p); g.InterpolationMode = im; return; } }
                catch { }
            }
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Theme.PanelHi, Theme.Panel, 60f)) g.FillPath(b, p);
            float q = Math.Min(r.Width, r.Height) * 0.62f; Glyph(g, 9, new RectangleF(r.X + (r.Width - q) / 2, r.Y + (r.Height - q) / 2, q, q), Theme.Accent2);
        }
    }
    // Text of any length: cut with dots, or slid by `slide` pixels while the mouse is over it. Drawn opaque on the bar's own background, so ClearType stays sharp.
    public static float Text(Graphics g, string t, Font f, Color c, RectangleF r, float slide)
    {
        if (string.IsNullOrEmpty(t) || r.Width < 6) return 0;
        if (t.Length > 300) t = t.Substring(0, 300);
        t = t.Replace('\r', ' ').Replace('\n', ' ');
        using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic)) using (SolidBrush b = new SolidBrush(c))
        {
            sf.FormatFlags = (sf.FormatFlags | StringFormatFlags.NoWrap) & ~StringFormatFlags.LineLimit;   // LineLimit drops a line that is a pixel too high for its box: the title vanished
            sf.LineAlignment = StringAlignment.Center; float full = g.MeasureString(t, f, 100000, sf).Width, over = full - r.Width;
            if (over <= 0 || slide <= 0) { sf.Trimming = StringTrimming.EllipsisCharacter; g.DrawString(t, f, b, r, sf); return Math.Max(0, over); }
            GraphicsState st = g.Save(); g.SetClip(r, CombineMode.Intersect); g.DrawString(t, f, b, new RectangleF(r.X - Math.Min(over, slide), r.Y, full + 4, r.Height), sf); g.Restore(st); return over;
        }
    }
    static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
    public static Font F(string face, float px) { px = (float)Math.Round(px * 2) / 2; string k = face + px; Font f; if (!fonts.TryGetValue(k, out f)) { if (fonts.Count > 24) fonts.Clear(); fonts[k] = f = new Font(TaskbarWidget.FontName(face, "Segoe UI"), px, FontStyle.Regular, GraphicsUnit.Pixel); } return f; }

    /// The bar as a picture. hover: 0 none, 1 previous, 2 play, 3 next, 4 cover, 5 text. k = scale (1 = 96 dpi).
    public static Bitmap Bar(NowState s, Bitmap art, int w, int h, float k, int layout, TraySettings o, int hover, float slide, bool failed, Zones z, out float over)
    {
        Bitmap bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), System.Drawing.Imaging.PixelFormat.Format32bppArgb); over = 0;
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(1, 0, 0, 0)); g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float ph = Math.Min(h - 4 * k, 42 * k), py = (h - ph) / 2f; RectangleF box = new RectangleF(0.5f, py + 0.5f, w - 1f, ph - 1f);
            using (GraphicsPath p = Theme.Round(box, 9 * k)) { using (SolidBrush b = new SolidBrush(hover >= 4 ? Theme.Panel : Theme.Card)) g.FillPath(b, p); using (Pen e = new Pen(failed ? Theme.Bad : Theme.Line, 1f)) g.DrawPath(e, p); }
            float pad = 5 * k, a = ph - 2 * pad, x = pad; bool two = ph >= 32 * k && o.MediaArtist && s.Artist.Length > 0 && layout > Minimal;
            z.Art = new RectangleF(x, py + pad, a, a); if (o.MediaArt) { Cover(g, art, z.Art, 5 * k); x += a + 8 * k; } else { z.Art = RectangleF.Empty; x += 6 * k; }
            // buttons on the right: only those the app has
            float bs = Math.Min(28 * k, ph - 6 * k), bx = w - pad - 2 * k; z.Prev = z.Play = z.Next = RectangleF.Empty;
            if (s.Next && layout > Minimal || layout == Minimal && s.Next && !o.MediaArt) { bx -= bs; z.Next = new RectangleF(bx, py + (ph - bs) / 2, bs, bs); }
            if (s.Toggle) { bx -= bs; z.Play = new RectangleF(bx, py + (ph - bs) / 2, bs, bs); }
            if (s.Prev && layout > Minimal) { bx -= bs; z.Prev = new RectangleF(bx, py + (ph - bs) / 2, bs, bs); }
            for (int i = 1; i <= 3; i++)
            {
                RectangleF r = i == 1 ? z.Prev : i == 2 ? z.Play : z.Next; if (r.IsEmpty) continue;
                if (hover == i) using (SolidBrush hb = new SolidBrush(Theme.PanelHi)) g.FillEllipse(hb, r);
                float q = bs * (i == 2 ? 0.74f : 0.66f); Glyph(g, i == 1 ? 0 : i == 2 ? (s.Playing ? 2 : 1) : 3, new RectangleF(r.X + (bs - q) / 2, r.Y + (bs - q) / 2, q, q), i == 2 ? Theme.Accent2 : hover == i ? Theme.Text : Theme.Muted);
            }
            z.Text = new RectangleF(x, py, Math.Max(0, bx - 6 * k - x), ph);
            Font ft = F("Segoe UI Semibold", 13 * k), fa = F("Segoe UI", 11.5f * k);
            if (two)
            {
                string sub = s.Artist + (o.MediaSource && layout == Expanded ? "  \u2013  " + s.App : ""); float mid = py + ph / 2f;
                over = Text(g, s.Title, ft, Theme.Text, new RectangleF(x, mid - 17 * k, z.Text.Width, 17 * k), slide); over = Math.Max(over, Text(g, sub, fa, Theme.Muted, new RectangleF(x, mid - 1 * k, z.Text.Width, 15 * k), slide));
            }
            else over = Text(g, s.Title, ft, Theme.Text, z.Text, slide);
            if (o.MediaProgress && s.HasTime)
            {
                float lx = box.X + 9 * k, lw = box.Width - 18 * k, ly = box.Bottom - 2.2f * k, f = (float)Math.Max(0, Math.Min(1, s.Now / s.Length));
                using (Pen e = new Pen(Theme.PanelHi, 1.6f * k)) using (Pen d = new Pen(Theme.Accent2, 1.6f * k)) { e.StartCap = e.EndCap = d.StartCap = d.EndCap = LineCap.Round; g.DrawLine(e, lx, ly, lx + lw, ly); if (f > 0.004f) g.DrawLine(d, lx, ly, lx + lw * f, ly); }
            }
        }
        return bmp;
    }
}

// ---------------------------------------------------------------- the bar on the taskbar
class NowBar : TaskbarWidget
{
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public TraySettings S; NowState st; readonly NowDraw.Zones z = new NowDraw.Zones(); int hover, layout = -1, roomL, roomR; float slide, over; bool failed, gone; float k = 1;
    readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer(), slider = new System.Windows.Forms.Timer(), fail = new System.Windows.Forms.Timer(), idle = new System.Windows.Forms.Timer();
    public Action<NowBar> Menu, Open; public int Renders;
    public NowBar(TraySettings s, IntPtr tb) : base("CuteTool Now Playing")
    {
        S = s; Tb = tb;
        clock.Interval = 1000; clock.Tick += delegate { if (Visible && S.MediaProgress) Render(); };       // only while something plays and a progress line is shown
        slider.Interval = 33; slider.Tick += delegate { slide += 1.1f * k; if (hover != 5 || slide > over + 40 * k) { slider.Stop(); slide = 0; } Render(); };   // only while the mouse rests on a title that is too long
        fail.Interval = 1400; fail.Tick += delegate { fail.Stop(); failed = false; Render(); };
        idle.Interval = 60000; idle.Tick += delegate { idle.Stop(); gone = true; Follow(st); };
    }
    protected override void Dispose(bool d) { if (d) { clock.Dispose(); slider.Dispose(); fail.Dispose(); idle.Dispose(); } base.Dispose(d); }
    /// The state of the shown session (UI thread). null = nothing to show.
    public void Follow(NowState n)
    {
        bool other = n == null || st == null || n.ArtKey != st.ArtKey;
        if (other) { slide = 0; slider.Stop(); failed = false; }
        if (n == null || n.Playing || other) { gone = false; idle.Stop(); }
        if (n != null && !n.Playing && !gone && S.MediaHide != 2 && !idle.Enabled) idle.Start();             // paused: leave after a minute (or at once)
        st = n; bool show = n != null && (n.Playing || S.MediaHide == 2 || S.MediaHide == 0 && !gone);
        clock.Enabled = show && n.Playing && n.HasTime && S.MediaProgress;
        if (show && Place()) { Render(); if (!Visible) Show(); } else if (Visible) Hide();
    }
    /// Free pixels for the bar on its taskbar (from the scan), in taskbar coordinates.
    public void Room(int left, int right) { if (left == roomL && right == roomR) return; roomL = left; roomR = right; if (st != null) Follow(st); }
    public Rectangle Taken { get { return Visible ? new Rectangle(Left, 0, BarW, BarH) : Rectangle.Empty; } }
    public override bool Place()
    {
        int tw, th; if (!BarSize(out tw, out th)) return false;
        k = DpiOf() / 96f; float pad = 6 * k; int want = S.MediaLayout == 0 ? NowDraw.Expanded : S.MediaLayout - 1;
        layout = NowDraw.LayoutFor((roomR - roomL - 2 * pad) / k, want); if (layout < 0) return false;
        int w = (int)(NowDraw.WidthOf(layout) * k), x = S.MediaPlace == 1 ? (int)(roomL + pad) : S.MediaPlace == 2 ? (int)(roomR - pad - w) : Math.Max((int)(roomL + pad), Math.Min((int)(roomR - pad - w), (tw - w) / 2));
        MoveTo(x, 0, w, th); return true;
    }
    public override void Render() { if (st == null || layout < 0 || BarW < 20) return; Renders++; using (Bitmap b = NowDraw.Bar(st, NowArt.Get(st.ArtKey), BarW, BarH, k, layout, S, hover, slide, failed, z, out over)) Push(b); }
    int At(Point p) { if (z.Prev.Contains(p)) return 1; if (z.Play.Contains(p)) return 2; if (z.Next.Contains(p)) return 3; if (z.Art.Contains(p)) return 4; return z.Text.Contains(p) ? 5 : 0; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = At(e.Location); Cursor = h > 0 ? Cursors.Hand : Cursors.Default;
        if (h != hover) { hover = h; slide = 0; if (h == 5 && over > 0 && S.MediaScroll) slider.Start(); else slider.Stop(); Render(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { if (hover != 0) { hover = 0; slide = 0; slider.Stop(); Render(); } base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e); if (st == null) return;
        if (e.Button == MouseButtons.Right) { if (Menu != null) Menu(this); return; }
        if (e.Button != MouseButtons.Left) return;
        int h = At(e.Location);
        if (h >= 1 && h <= 3)
            // the picture changes when the app has changed, not before: a refused command shows as a red edge instead of a wrong symbol
            MediaSession.Command(st.Id, h == 1 ? "prev" : h == 2 ? "toggle" : "next", 0, delegate(bool ok) { if (!ok) try { BeginInvoke((MethodInvoker)delegate { failed = true; fail.Stop(); fail.Start(); Render(); }); } catch { } });
        else if (h == 4) MediaSession.Activate(st.Id);
        else if (Open != null) Open(this);
    }
    protected override void OnMouseWheel(MouseEventArgs e) { byte vk = (byte)(e.Delta > 0 ? 0xAF : 0xAE); keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); base.OnMouseWheel(e); }
    public void Test(NowState n, Rectangle room) { st = n; roomL = room.Left; roomR = room.Right; }
}

// ---------------------------------------------------------------- volume of one app (Core Audio, the values the Windows volume mixer shows)
static class AppVolume
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IEnum { [PreserveSig] int A(); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDev d); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IDev { [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IMgr { [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int GetSessionEnumerator(out ISes e); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ISes { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, out ICtl c); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICtl { [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int C(); [PreserveSig] int D(); [PreserveSig] int E(); [PreserveSig] int F(); [PreserveSig] int G(); [PreserveSig] int H(); [PreserveSig] int I(); [PreserveSig] int J(); [PreserveSig] int K(); [PreserveSig] int GetProcessId(out uint pid); }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVol { [PreserveSig] int SetMasterVolume(float v, ref Guid c); [PreserveSig] int GetMasterVolume(out float v); [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid c); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m); }
    static List<IVol> Of(string process)
    {
        List<IVol> l = new List<IVol>(); if (process.Length == 0) return l;
        HashSet<uint> ids = new HashSet<uint>(); foreach (Process p in Process.GetProcessesByName(process)) { ids.Add((uint)p.Id); p.Dispose(); } if (ids.Count == 0) return l;
        IDev d; object o; Guid iid = typeof(IMgr).GUID; IEnum en = (IEnum)new Enumerator(); if (en.GetDefaultAudioEndpoint(0, 1, out d) != 0 || d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return l;
        ISes s; int n; if (((IMgr)o).GetSessionEnumerator(out s) != 0 || s.GetCount(out n) != 0) return l;
        for (int i = 0; i < n; i++) { ICtl c; uint pid; if (s.GetSession(i, out c) == 0 && c.GetProcessId(out pid) >= 0 && ids.Contains(pid)) l.Add((IVol)c); }
        return l;
    }
    /// false = this app has no sound session of its own (then no volume control is shown)
    public static bool Get(string process, out float v, out bool mute) { v = 1; mute = false; try { List<IVol> l = Of(process); if (l.Count == 0) return false; l[0].GetMasterVolume(out v); l[0].GetMute(out mute); return true; } catch { return false; } }
    public static bool Set(string process, float v, bool mute) { try { Guid c = Guid.Empty; bool ok = false; foreach (IVol i in Of(process)) ok |= i.SetMasterVolume(Math.Max(0, Math.Min(1, v)), ref c) == 0 & i.SetMute(mute, ref c) == 0; return ok; } catch { return false; } }
}

// ---------------------------------------------------------------- small windows that open from the taskbar
class TaskFlyout : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int cb);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    protected float K = 1; public static DateTime Closed = DateTime.MinValue;
    protected TaskFlyout(string title)
    {
        Text = title; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true; KeyPreview = true; BackColor = Theme.Card; ForeColor = Theme.Text;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected int S(float v) { return (int)Math.Round(v * K); }
    protected override CreateParams CreateParams { get { CreateParams c = base.CreateParams; c.ExStyle |= 0x80; c.ClassStyle |= 0x20000; return c; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); try { int r = 2; DwmSetWindowAttribute(Handle, 33, ref r, 4); int c = Theme.Line.R | Theme.Line.G << 8 | Theme.Line.B << 16; DwmSetWindowAttribute(Handle, 34, ref c, 4); } catch { } }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Closed = DateTime.Now; Close(); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); } base.OnKeyDown(e); }
    /// Above (or below) the taskbar, centred on `anchor` (screen pixels), always inside the monitor.
    public void OpenAt(Rectangle anchor) { Location = Spot(anchor, Size, Screen.FromRectangle(anchor), S(10)); Show(); SetForegroundWindow(Handle); Activate(); }
    public static Point Spot(Rectangle a, Size z, Screen sc, int gap) { return Spot(a, z, sc.Bounds, gap); }
    public static Point Spot(Rectangle a, Size z, Rectangle m, int gap)
    {
        int x = a.Left + (a.Width - z.Width) / 2, y = a.Top + a.Height / 2 > m.Top + m.Height / 2 ? a.Top - z.Height - gap : a.Bottom + gap;
        return new Point(Math.Max(m.Left + gap, Math.Min(x, m.Right - z.Width - gap)), Math.Max(m.Top + gap, Math.Min(y, m.Bottom - z.Height - gap)));
    }
    protected static void Fill(Graphics g, RectangleF r, float rad, Color c) { using (GraphicsPath p = Theme.Round(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p); }
}

class NowFlyout : TaskFlyout
{
    NowState s; readonly TraySettings o; readonly Action<string> go; int hover = -1, focus = -1; string say = ""; bool seeking, vol, hasVol, mute; float seekTo, level; readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); readonly List<Hot> hot = new List<Hot>();
    sealed class Hot { public RectangleF R; public string What, Tip; public string Arg = ""; public bool Slider; }
    public NowFlyout(TraySettings set, float k, Action<string> open) : base("Now Playing")
    {
        o = set; K = k; go = open; Width = S(380); s = MediaSession.Shown(); Volume(); Build();
        t.Interval = 1000; t.Tick += delegate { if (s != null && s.Playing && !seeking) Invalidate(); }; t.Start();
        MediaSession.Changed += Later; NowArt.Ready += Later; Disposed += delegate { MediaSession.Changed -= Later; NowArt.Ready -= Later; t.Dispose(); };
    }
    void Later() { try { if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { NowState n = MediaSession.Shown(); bool other = n == null || s == null || n.Id != s.Id; s = n; if (other) Volume(); if (!seeking) { Build(); Invalidate(); } }); } catch { } }
    void Volume() { hasVol = s != null && AppVolume.Get(MediaSession.ProcessOf(s.Id), out level, out mute); }
    Hot Add(float x, float y, float w, float h, string what, string tip) { Hot q = new Hot(); q.R = new RectangleF(S(x), S(y), S(w), S(h)); q.What = what; q.Tip = tip; hot.Add(q); return q; }
    void Build()
    {
        hot.Clear(); float y = 16;
        if (s == null) { Height = S(120); Add(16, 76, 348, 32, "settings", "Now Playing settings"); return; }
        Add(16, y, 96, 96, "app", "Open " + s.App); y += 112;
        if (s.HasTime) { Hot q = Add(16, y, 348, 18, "seek", s.Seek ? "Position" : ""); q.Slider = s.Seek; y += 38; }
        List<string> b = new List<string>(); if (s.Shuffle) b.Add("shuffle"); if (s.Prev) b.Add("prev"); if (s.Toggle) b.Add("toggle"); if (s.Next) b.Add("next"); if (s.Repeat) b.Add("repeat");
        float bw = 44, x = (380 - b.Count * bw - Math.Max(0, b.Count - 1) * 10) / 2f; foreach (string w in b) { Add(x, y, bw, 44, w, w == "prev" ? "Previous" : w == "next" ? "Next" : w == "toggle" ? (s.Playing ? "Pause" : "Play") : w == "shuffle" ? (s.ShuffleOn ? "Shuffle is on" : "Shuffle is off") : s.RepeatMode == 0 ? "Repeat is off" : s.RepeatMode == 1 ? "Repeats this song" : "Repeats the list"); x += bw + 10; }
        if (b.Count > 0) y += 56;
        if (hasVol) { Add(16, y, 32, 32, "mute", mute ? "Sound is off" : "Mute " + s.App); Add(56, y + 7, 292, 18, "volume", s.App + " volume").Slider = true; y += 42; }
        List<NowState> all = MediaSession.All();
        if (all.Count > 1) { y += 6; foreach (NowState n in all) { if (n.Title.Length == 0) continue; Hot q = Add(12, y, 356, 34, "pick", ""); q.Arg = n.Id; y += 36; if (y > 560) break; } }
        y += 8; Add(12, y, 172, 34, "pin", MediaSession.Pinned.Length > 0 ? "Back to automatic choice" : "Always show " + s.App); Add(196, y, 172, 34, "settings", "Now Playing settings"); y += 46;
        if (MediaSession.ProcessOf(s.Id) == "spotify") { Add(12, y - 6, 356, 34, "discord", "Discord Status"); y += 36; }
        Height = S(y);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card);
        Font big = NowDraw.F("Segoe UI Semibold", 17 * K), mid = NowDraw.F("Segoe UI", 13.5f * K), small = NowDraw.F("Segoe UI", 12 * K);
        if (s == null) { NowDraw.Text(g, "Nothing is playing", big, Theme.Text, new RectangleF(S(16), S(16), Width - S(32), S(26)), 0); NowDraw.Text(g, "Start a song or a video and it appears here.", mid, Theme.Muted, new RectangleF(S(16), S(44), Width - S(32), S(22)), 0); }
        else
        {
            float tx = S(128), tw = Width - tx - S(16);
            using (StringFormat sf = new StringFormat()) using (SolidBrush b = new SolidBrush(Theme.Text)) { sf.Trimming = StringTrimming.EllipsisCharacter; string title = s.Title.Length > 200 ? s.Title.Substring(0, 200) : s.Title; float th = Math.Min(S(46), g.MeasureString(title, big, new SizeF(tw, S(46)), sf).Height); g.DrawString(title, big, b, new RectangleF(tx, S(12), tw, th + 1), sf); NowDraw.Text(g, s.Artist, mid, Theme.Text, new RectangleF(tx + S(2), S(13) + th, tw, S(18)), 0); NowDraw.Text(g, s.Album.Length > 0 && s.Album != s.Title ? s.Album : "", small, Theme.Muted, new RectangleF(tx + S(2), S(31) + th, tw, S(16)), 0); }
            NowDraw.Text(g, say.Length > 0 ? say : s.App + (s.Playing ? "" : ", paused"), small, say.Length > 0 ? Theme.Bad : Theme.Accent2, new RectangleF(tx + S(2), S(96), tw, S(17)), 0);
        }
        for (int i = 0; i < hot.Count; i++)
        {
            Hot q = hot[i]; bool on = i == hover || i == focus; RectangleF r = q.R;
            if (q.What == "app") { NowDraw.Cover(g, NowArt.Get(s.ArtKey), r, 10 * K); }
            else if (q.What == "seek" || q.What == "volume")
            {
                float f = q.What == "volume" ? (mute ? 0 : level) : seeking && !vol ? seekTo : (float)Math.Max(0, Math.Min(1, s.Now / s.Length)), cy = r.Y + r.Height / 2, th = 4 * K;
                Fill(g, new RectangleF(r.X, cy - th / 2, r.Width, th), th / 2, Theme.PanelHi); if (f * r.Width > th) Fill(g, new RectangleF(r.X, cy - th / 2, r.Width * f, th), th / 2, Theme.Accent2);
                if (q.Slider) using (SolidBrush b = new SolidBrush(on ? Theme.Text : Theme.Accent2)) { float d = (on ? 14 : 10) * K; g.FillEllipse(b, r.X + r.Width * f - d / 2, cy - d / 2, d, d); }
                if (q.What == "seek") { NowDraw.Text(g, NowState.Clock(seeking && !vol ? seekTo * s.Length : s.Now), small, Theme.Muted, new RectangleF(r.X, r.Bottom, S(80), S(16)), 0); string e2 = NowState.Clock(s.Length); float ew = g.MeasureString(e2, small).Width; NowDraw.Text(g, e2, small, Theme.Muted, new RectangleF(r.Right - ew + 4 * K, r.Bottom, ew, S(16)), 0); }
            }
            else if (q.What == "pick")
            {
                NowState n = null; foreach (NowState m in MediaSession.All()) if (m.Id == q.Arg) n = m; if (n == null) continue; bool me = n.Id == s.Id;
                if (on || me) Fill(g, r, 8 * K, on ? Theme.PanelHi : Theme.Panel); NowDraw.Glyph(g, n.Playing ? 1 : 2, new RectangleF(r.X + S(8), r.Y + S(9), S(16), S(16)), me ? Theme.Accent2 : Theme.Muted);
                float aw = Math.Min(S(90), g.MeasureString(n.App, small).Width); NowDraw.Text(g, n.Title, mid, Theme.Text, new RectangleF(r.X + S(34), r.Y, r.Width - S(50) - aw, r.Height), 0); NowDraw.Text(g, n.App, small, Theme.Muted, new RectangleF(r.Right - S(8) - aw, r.Y, aw, r.Height), 0);
            }
            else if (q.What == "pin" || q.What == "settings" || q.What == "discord")
            {
                Fill(g, r, 8 * K, on ? Theme.PanelHi : Theme.Panel); string c = q.What == "settings" ? "Settings" : q.What == "discord" ? "Discord Status" : q.Tip; SizeF z = g.MeasureString(c, mid); float w = Math.Min(z.Width, r.Width - S(12));
                NowDraw.Text(g, c, mid, Theme.Text, new RectangleF(r.X + (r.Width - w) / 2 + 2, r.Y, w, r.Height), 0);
            }
            else
            {
                bool act = q.What == "toggle", lit = q.What == "shuffle" && s.ShuffleOn || q.What == "repeat" && s.RepeatMode > 0;
                if (act) Fill(g, r, r.Height / 2, on ? Theme.Accent2 : Theme.Accent); else if (on) Fill(g, r, r.Height / 2, Theme.PanelHi);
                int w = q.What == "prev" ? 0 : q.What == "next" ? 3 : act ? (s.Playing ? 2 : 1) : q.What == "shuffle" ? 4 : q.What == "repeat" ? (s.RepeatMode == 1 ? 6 : 5) : mute ? 8 : 7; float p = S(act ? 24 : 20);
                NowDraw.Glyph(g, w, new RectangleF(r.X + (r.Width - p) / 2, r.Y + (r.Height - p) / 2, p, p), act ? Theme.Bg : lit ? Theme.Accent2 : on ? Theme.Text : Theme.Muted);
            }
            if (i == focus) using (GraphicsPath p = Theme.Round(new RectangleF(r.X - 2 * K, r.Y - 2 * K, r.Width + 4 * K, r.Height + 4 * K), 9 * K)) using (Pen n = new Pen(Theme.Accent2, 2 * K)) g.DrawPath(n, p);
        }
        // what the thing under the mouse does, in words
        string tip = hover >= 0 && hover < hot.Count ? hot[hover].Tip : focus >= 0 && focus < hot.Count ? hot[focus].Tip : ""; AccessibleDescription = tip;
        if (tip != tipText) { tipText = tip; tips.SetToolTip(this, tip); }
    }
    readonly ToolTip tips = new ToolTip(); string tipText = "";
    int At(Point p) { for (int i = 0; i < hot.Count; i++) { RectangleF r = hot[i].R; if (hot[i].Slider) r.Inflate(6 * K, 6 * K); if (r.Contains(p) && !(hot[i].What == "seek" && !hot[i].Slider)) return i; } return -1; }
    float Part(Hot q, int x) { return Math.Max(0, Math.Min(1, (x - q.R.X) / q.R.Width)); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (seeking && focusDrag != null) { seekTo = Part(focusDrag, e.X); if (vol) SetVolume(seekTo, false); Invalidate(); return; }
        int h = At(e.Location); if (h != hover) { hover = h; focus = -1; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { if (hover >= 0) { hover = -1; Invalidate(); } }
    Hot focusDrag; DateTime volAt = DateTime.MinValue;
    protected override void OnMouseDown(MouseEventArgs e) { int h = At(e.Location); if (h >= 0 && hot[h].Slider && e.Button == MouseButtons.Left) { focusDrag = hot[h]; vol = focusDrag.What == "volume"; seeking = true; seekTo = Part(focusDrag, e.X); Capture = true; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (seeking) { bool v = vol; seeking = vol = false; Capture = false; if (v) SetVolume(seekTo, true); else Send("seek", seekTo * s.Length); focusDrag = null; return; }
        int h = At(e.Location); if (h >= 0 && e.Button == MouseButtons.Left) Act(hot[h]);
    }
    protected override void OnMouseWheel(MouseEventArgs e) { if (hasVol) SetVolume(level + (e.Delta > 0 ? 0.04f : -0.04f), true); }
    void SetVolume(float v, bool last) { level = Math.Max(0, Math.Min(1, v)); mute = false; if (last || (DateTime.Now - volAt).TotalMilliseconds > 60) { volAt = DateTime.Now; if (!AppVolume.Set(MediaSession.ProcessOf(s.Id), level, false)) { hasVol = false; Build(); } } Invalidate(); }
    void Send(string what, double v) { string app = s.App; say = ""; MediaSession.Command(s.Id, what, v, delegate(bool ok) { if (ok) return; try { BeginInvoke((MethodInvoker)delegate { say = app + " did not accept that"; Invalidate(); }); } catch { } }); }
    void Act(Hot q)
    {
        switch (q.What)
        {
            case "app": MediaSession.Activate(s.Id); Close(); break;
            case "prev": case "next": case "toggle": Send(q.What, 0); break;
            case "shuffle": Send("shuffle", s.ShuffleOn ? 0 : 1); break; case "repeat": Send("repeat", s.RepeatMode == 0 ? 2 : s.RepeatMode == 2 ? 1 : 0); break;
            case "mute": if (AppVolume.Set(MediaSession.ProcessOf(s.Id), level, !mute)) mute = !mute; Build(); Invalidate(); break;
            case "pick": MediaSession.Choose(q.Arg); break;
            case "pin": MediaSession.Pinned = o.MediaPin = MediaSession.Pinned.Length > 0 ? "" : s.Id; o.Save(); MediaSession.Choose(""); Build(); Invalidate(); break;
            case "settings": Close(); go("nowplaying"); break; case "discord": Close(); go("rpc"); break;
        }
    }
    protected override bool IsInputKey(Keys k) { return true; }
    protected override bool ProcessCmdKey(ref Message m, Keys k)
    {
        if (k == Keys.Tab || k == (Keys.Tab | Keys.Shift) || k == Keys.Down || k == Keys.Up) { int d = k == Keys.Tab || k == Keys.Down ? 1 : -1; hover = -1; for (int i = 0; i < hot.Count; i++) { focus = ((focus < 0 && d < 0 ? 0 : focus) + d + hot.Count) % hot.Count; if (!(hot[focus].What == "seek" && !hot[focus].Slider)) break; } Invalidate(); return true; }
        Hot q = focus >= 0 && focus < hot.Count ? hot[focus] : null;
        if ((k == Keys.Left || k == Keys.Right) && q != null && q.Slider) { float d = k == Keys.Right ? 1 : -1; if (q.What == "volume") SetVolume(level + d * 0.05f, true); else Send("seek", Math.Max(0, Math.Min(s.Length, s.Now + d * 5))); return true; }
        if ((k == Keys.Enter || k == Keys.Space) && s != null) { if (q != null && !q.Slider) Act(q); else if (q == null && k == Keys.Space && s.Toggle) Send("toggle", 0); return true; }
        return base.ProcessCmdKey(ref m, k);
    }
}
