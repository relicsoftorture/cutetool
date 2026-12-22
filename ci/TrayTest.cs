// CI only: System Monitor and Now Playing without a real desktop - readings, drawing, free space on the taskbar,
// which player is shown, long texts, missing sensors, handle use, settings, restart pauses, coverage badges.
// Compiled with PUPPYTOOL.cs: csc /main:TrayTest ... PUPPYTOOL\PUPPYTOOL.cs ci\TrayTest.cs
using System;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

static class TrayTest
{
    // the bar over a dark Windows 11 taskbar colour, 3x zoom
    static void Save(TsBar b, string name)
    {
        if (b.LastPx == null) return;
        int W = b.W, H = b.H, Z = 3;
        using (Bitmap bmp = new Bitmap(W * Z, H * Z))
        {
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int p = b.LastPx[y * W + x], a = (p >> 24) & 0xFF;
                int r = ((p >> 16) & 0xFF) + 28 * (255 - a) / 255, g = ((p >> 8) & 0xFF) + 28 * (255 - a) / 255, bl = (p & 0xFF) + 34 * (255 - a) / 255;
                Color c = Color.FromArgb(Math.Min(255, r), Math.Min(255, g), Math.Min(255, bl));
                for (int j = 0; j < Z; j++) for (int i = 0; i < Z; i++) bmp.SetPixel(x * Z + i, y * Z + j, c);
            }
            Directory.CreateDirectory("shots"); bmp.Save(Path.Combine("shots", name));
            Console.WriteLine("PNG " + name + " " + Convert.ToBase64String(File.ReadAllBytes(Path.Combine("shots", name))));
        }
    }
    static void SaveOn(TsBar b, string name, bool light)
    {
        if (b.LastPx == null) return; using (Bitmap bmp = new Bitmap(b.W, b.H)) { for (int y = 0; y < b.H; y++) for (int x = 0; x < b.W; x++) { int p = b.LastPx[y * b.W + x], a = 255 - ((p >> 24) & 255), k = light ? 238 : 24; bmp.SetPixel(x, y, Color.FromArgb(Math.Min(255, ((p >> 16) & 255) + k * a / 255), Math.Min(255, ((p >> 8) & 255) + k * a / 255), Math.Min(255, (p & 255) + k * a / 255))); } Directory.CreateDirectory("shots"); bmp.Save(Path.Combine("shots", name)); }
    }
    static NowState State(string id, string title, string status) { NowState n = new NowState(); n.Id = id; n.App = id; n.Title = title; n.Status = status; n.Prev = n.Next = n.Toggle = n.Seek = true; n.Length = 254; n.Position = 90; n.Rate = 0; return n; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p, int what);
    static int Gui(int what) { using (System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess()) return GetGuiResources(p.Handle, what); }
    static int bad; static void Check(bool c, string what) { Console.WriteLine((c ? "ok   " : "FAIL ") + what); if (!c) bad++; }
    [STAThread]
    static int Main()
    {
        int fail = 0;
        Ts.Mask = Ts.BarMask = (1 << Ts.N) - 1;
        Ts.InitOnce(); Ts.SampleOnce(); Thread.Sleep(1200); Ts.SampleOnce(); Ts.HistPush(); Ts.SampleOnce(); Ts.HistPush();
        for (int m = 0; m < Ts.N; m++) Console.WriteLine(Ts.Names[m] + ": " + (Ts.Ok[m] ? Ts.Val[m].ToString("0.0") : "n/a"));
        Console.WriteLine("GPU: " + Ts.GpuName + ", PawnIO state " + Ts.pioState);
        if (!Ts.Ok[Ts.CPU] || Ts.Val[Ts.CPU] < 0 || Ts.Val[Ts.CPU] > 100) { Console.WriteLine("FAIL: CPU usage"); fail++; }
        if (!Ts.Ok[Ts.RAM]) { Console.WriteLine("FAIL: RAM"); fail++; }
        if (!Ts.Ok[Ts.DISKA]) { Console.WriteLine("FAIL: storage utilization"); fail++; }

        // the bar without a taskbar (TraySense draws at 40 px then), one row and two rows
        using (TsBar b = new TsBar(IntPtr.Zero, true))
        {
            b.Rows = 1; b.Draw(true); Save(b, "bar-one-row.png");
            Console.WriteLine("bar one row: " + b.W + " x " + b.H + ", groups " + b.Grc.Count);
            if (b.W < 40 || b.H < 16 || b.Grc.Count < 3) // CPU, RAM, storage exist everywhere
                { Console.WriteLine("FAIL: bar drawing"); fail++; }
            int one = b.W;
            b.Compact = true; b.Draw(true); Save(b, "bar-two-rows.png");
            Console.WriteLine("bar two rows: " + b.W + " x " + b.H);
            if (b.W >= one) { Console.WriteLine("FAIL: two rows not narrower"); fail++; }
            using (TsGraph g = new TsGraph()) { g.Bar = b; g.Gid = TsBar.G_CPU; g.Redraw(); }
        }
        using (TsTrayIcons ti = new TsTrayIcons()) ti.Refresh(true, true);

        // ---- System Monitor: a sensor this PC does not have is never drawn as "--"
        using (TsBar b = new TsBar(IntPtr.Zero, true))
        {
            bool[] ok = (bool[])Ts.Ok.Clone(), seen = (bool[])Ts.Seen.Clone(); int all = Ts.Mask;
            for (int m = 0; m < Ts.N; m++) { Ts.Ok[m] = m == Ts.CPU; Ts.Seen[m] = m == Ts.CPU; } b.Rows = 1; b.Draw(true); int alone = b.W, groups = b.Grc.Count;
            Check(groups == 1 && alone > 20, "only the CPU reading is drawn when nothing else exists (" + alone + " px, " + groups + " group)");
            Ts.Ok[Ts.CPU] = Ts.Seen[Ts.CPU] = false; b.Draw(true); Check(b.W == 0, "no readings: nothing is drawn");
            Array.Copy(ok, Ts.Ok, ok.Length); Array.Copy(seen, Ts.Seen, seen.Length); Ts.Mask = all;
            // every look, with a graph, on dark and light
            foreach (int show in new int[] { 0, 1, 2 }) foreach (bool graphs in new bool[] { false, true }) foreach (bool light in new bool[] { false, true })
            { b.S.Show = show; b.S.Graphs = graphs; b.Light = light; b.Compact = false; b.Draw(true); if (b.W < 20 || b.W > 1024) Check(false, "look " + show + graphs + light + " is " + b.W + " px wide"); if (show == 0) SaveOn(b, "monitor-" + (graphs ? "graphs-" : "") + (light ? "light" : "dark") + ".png", light); }
            b.Light = false; b.S.Show = 0; b.S.Graphs = false;
            // cost of one redraw, and nothing is redrawn when no number changed
            System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 40; i++) b.Draw(true); double full = w.Elapsed.TotalMilliseconds / 40; w.Restart(); for (int i = 0; i < 400; i++) b.Draw(false); double same = w.Elapsed.TotalMilliseconds / 400;
            Console.WriteLine("RENDER system monitor: redraw " + full.ToString("0.00") + " ms, unchanged " + same.ToString("0.000") + " ms"); Check(same < full / 3, "unchanged readings are not redrawn");
            for (int m = 0; m < Ts.N; m++) if (Ts.Names[m].Length == 0 || Ts.Short[m].Length == 0 || !Ts.Ok[m] && Ts.Why(m).Length == 0) Check(false, "reading " + m + " has a name and says why it is missing");
            Check(Ts.Text(Ts.CPUT, 50, true).StartsWith("122"), "50 C is 122 F: " + Ts.Text(Ts.CPUT, 50, true));
        }
        // ---- consumers: nobody looks = nothing is measured
        Ts.Need("test", 1 << Ts.CPU); int with = Ts.Mask; Ts.Need("test", 0); Check((with & (1 << Ts.CPU)) != 0, "a consumer turns its reading on");

        // ---- free space on the taskbar
        List<Rectangle> used = new List<Rectangle>(new Rectangle[] { new Rectangle(0, 0, 150, 48), new Rectangle(800, 0, 400, 48), new Rectangle(1600, 0, 320, 48) });   // widgets, centred apps, tray
        List<int[]> gap = BarSpace.Free(0, 1920, used, 8); Check(gap.Count == 2 && gap[0][0] == 150 && gap[0][1] == 800 && gap[1][0] == 1200 && gap[1][1] == 1600, "two free stretches beside centred apps");
        Check(BarSpace.Choose(gap, 0, 800, 300) == 1 && BarSpace.Choose(gap, 2, 800, 300) == 0, "next to the tray, or left of the apps"); Check(BarSpace.Choose(gap, 0, 800, 500) == 0, "too narrow there: the other side"); Check(BarSpace.Choose(gap, 0, 800, 700) == -1, "no room anywhere: hidden");
        int[] zone = BarSpace.Zone(gap, 0, 800); Check(zone[0] == 150, "most room is on the left"); Check(BarSpace.Zone(gap, 2, 800)[0] == 1200, "right of the apps");
        List<int[]> rest = BarSpace.Without(gap, new Rectangle(1290, 0, 300, 48), 6); foreach (int[] g in rest) Check(g[1] <= 1284 || g[0] >= 1596, "Now Playing never gets the monitor's place"); Check(BarSpace.Free(0, 1920, new List<Rectangle>(new Rectangle[] { new Rectangle(0, 0, 1920, 48) }), 8).Count == 0, "full taskbar: no space");
        Random rnd = new Random(7); bool clean = true;
        for (int r = 0; r < 3000 && clean; r++) { List<Rectangle> u = new List<Rectangle>(); for (int i = rnd.Next(9); i > 0; i--) u.Add(new Rectangle(rnd.Next(-50, 1950), 0, rnd.Next(1, 500), 48)); foreach (int[] g in BarSpace.Free(0, 1920, u, rnd.Next(1, 30))) { if (g[0] < 0 || g[1] > 1920 || g[1] <= g[0]) clean = false; foreach (Rectangle q in u) if (q.Left < g[1] && q.Right > g[0]) clean = false; } } Check(clean, "3000 random taskbars: a free stretch never touches an icon");

        // ---- Now Playing: which app
        NowState a1 = State("Spotify.exe", "Song", "Paused"), b1 = State("chrome", "Video", "Playing"), empty = State("x", "", "Playing"); List<NowState> two = new List<NowState>(new NowState[] { empty, a1, b1 });
        Check(MediaSession.Pick(two, "", "", "Spotify.exe") == b1, "a playing app wins over the paused current one"); Check(MediaSession.Pick(two, "", "Spotify.exe", "chrome") == a1, "the app chosen by hand stays"); Check(MediaSession.Pick(two, "vlc.exe", "", "chrome") == null, "a pinned app that is closed shows nothing");
        b1.Status = "Paused"; Check(MediaSession.Pick(two, "", "", "Spotify.exe") == a1, "all paused: Windows' current app"); Check(MediaSession.Pick(new List<NowState>(), "", "", "") == null, "no player"); Check(NowState.Clock(3725) == "1:02:05" && NowState.Clock(65) == "1:05" && NowState.Clock(-4) == "0:00", "times");
        Check(MediaSession.Base("chrome\t1") == "chrome", "two tabs of one browser keep the browser's name");
        Check(NowDraw.LayoutFor(400, 2) == 2 && NowDraw.LayoutFor(250, 2) == 1 && NowDraw.LayoutFor(130, 2) == 0 && NowDraw.LayoutFor(90, 2) == -1, "less room: smaller, then hidden");

        // ---- Now Playing: every layout, on dark and light, with long, foreign and missing texts
        TraySettings ms = new TraySettings(); ms.MediaSource = true; Bitmap art = new Bitmap(64, 64); using (Graphics g = Graphics.FromImage(art)) using (System.Drawing.Drawing2D.LinearGradientBrush lb = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 64, 64), Theme.Accent, Theme.Accent2, 45f)) g.FillRectangle(lb, 0, 0, 64, 64);
        NowState[] states = { State("Spotify.exe", "Butterfly Lanterns", "Playing"), State("chrome", "A very long title that can never fit into the small space on a taskbar, whatever the layout", "Paused"), State("vlc.exe", "\u8776\u706f \u2013 \u591c\u306e\u5e83\u5834", "Playing"), State("odd.app", "No artist", "Playing") };
        states[0].Artist = "Example artist"; states[1].Artist = "Someone with a rather long name as well"; states[2].Artist = "\u80e1\u6843"; states[3].Prev = states[3].Next = false;
        foreach (float k in new float[] { 1f, 1.5f, 2f })
        {
            int h = (int)(48 * k), W = (int)((NowDraw.WidthOf(0) + NowDraw.WidthOf(1) + NowDraw.WidthOf(2) + 40) * k); using (Bitmap sheet = new Bitmap(W, h * states.Length * 2)) using (Graphics g = Graphics.FromImage(sheet))
            {
                for (int l = 0; l < 2; l++) for (int s1 = 0; s1 < states.Length; s1++)
                {
                    int y = (l * states.Length + s1) * h; using (SolidBrush back = new SolidBrush(l == 0 ? Theme.Bg : Color.FromArgb(238, 238, 242))) g.FillRectangle(back, 0, y, W, h); float x = 10 * k;
                    for (int lay = 0; lay < 3; lay++)
                    {
                        NowDraw.Zones z = new NowDraw.Zones(); float over; int w = (int)(NowDraw.WidthOf(lay) * k); using (Bitmap one = NowDraw.Bar(states[s1], s1 == 0 ? art : null, w, h, k, lay, ms, 0, 0, s1 == 3, z, out over)) g.DrawImageUnscaled(one, (int)x, y); x += w + 10 * k;
                        foreach (RectangleF q in new RectangleF[] { z.Prev, z.Play, z.Next, z.Text, z.Art }) if (!q.IsEmpty && (q.Left < 0 || q.Right > w + 0.5f || q.Top < 0 || q.Bottom > h + 0.5f)) Check(false, "part outside the bar at " + k + " layout " + lay);
                        if (!z.Play.IsEmpty && z.Text.Right > z.Play.Left + 0.5f && z.Prev.IsEmpty) Check(false, "text under the buttons"); if (s1 == 3 && (!z.Prev.IsEmpty || !z.Next.IsEmpty)) Check(false, "a button for something the app cannot do");
                        if (s1 == 1 && over <= 0) Check(false, "the long title is reported as cut off");
                    }
                }
                Directory.CreateDirectory("shots"); sheet.Save(Path.Combine("shots", "now-playing-" + (int)(k * 100) + ".png"));
            }
        }
        { NowDraw.Zones z = new NowDraw.Zones(); float over; System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 200; i++) using (Bitmap one = NowDraw.Bar(states[0], art, 336, 48, 1f, 2, ms, 0, 0, false, z, out over)) { } Console.WriteLine("RENDER now playing: " + (w.Elapsed.TotalMilliseconds / 200).ToString("0.00") + " ms per redraw"); }
        art.Dispose();

        // ---- a widget made and closed again and again leaves nothing behind
        int g0 = 0, u0 = 0; for (int i = 0; i < 60; i++)
        {
            using (TsBar b = new TsBar(IntPtr.Zero, true)) { b.Rows = 1; b.Draw(true); } using (NowBar b = new NowBar(ms, IntPtr.Zero)) { b.Room(0, 600); b.Follow(states[i % 4]); b.Follow(null); }
            using (TaskFlyout f = new NowFlyout(ms, 1f, delegate(string s0) { })) { IntPtr hh = f.Handle; } using (TaskFlyout f = new MonitorFlyout(ms, 1f, delegate(string s0) { })) { IntPtr hh = f.Handle; }
            if (i == 19) { GC.Collect(); GC.WaitForPendingFinalizers(); g0 = Gui(0); u0 = Gui(1); }
        }
        GC.Collect(); GC.WaitForPendingFinalizers(); int g1 = Gui(0), u1 = Gui(1); Console.WriteLine("HANDLES after 20 rounds: GDI " + g0 + ", USER " + u0 + "; after 60: GDI " + g1 + ", USER " + u1); Check(g1 <= g0 + 8 && u1 <= u0 + 8, "no handle leak");

        // ---- settings: everything survives, an old file still works, a broken one is not fatal, wrong values are corrected
        string tf = Path.Combine(Path.GetTempPath(), "cute-tray-" + Guid.NewGuid().ToString("N") + ".json");
        TraySettings s = new TraySettings(); s.Layout = 2; s.Position = 1; s.Mask = 5; s.Order = "4,3,0"; s.Show = 1; s.Graphs = true; s.Fahrenheit = true; s.WarnTemp = 80; s.PingHost = "example.org"; s.MediaLayout = 2; s.MediaPin = "Spotify.exe"; Check(s.Save(tf), "saved");
        TraySettings l1 = TraySettings.Load(tf); foreach (System.Reflection.FieldInfo f in typeof(TraySettings).GetFields()) if (!f.IsStatic && f.Name != "Interval" && !Equals(f.GetValue(s), f.GetValue(l1))) Check(false, "setting " + f.Name + " survives");
        List<int> ord = l1.Ordered(); Check(ord.Count == Ts.N && ord[0] == 4 && ord[1] == 3 && ord[2] == 0, "order survives and has every reading once");
        File.WriteAllText(tf, "{\"MediaOn\":false,\"SensorsOn\":true,\"Mask\":95,\"Interval\":5000,\"Position\":2}"); l1 = TraySettings.Load(tf); Check(!l1.MediaOn && l1.Sampling == 0 && l1.Interval == 5000 && l1.Position == 2 && l1.MediaArt, "settings from 3.48 are kept");
        File.WriteAllText(tf, "{\"Mask\":"); l1 = TraySettings.Load(tf); Check(l1.Mask == 95 && l1.SensorsOn, "broken file: defaults"); File.WriteAllText(tf, "{\"FontPct\":9000,\"Position\":-3,\"Show\":77,\"PingHost\":\"\"}"); l1 = TraySettings.Load(tf); Check(l1.FontPct == 125 && l1.Position == 0 && l1.Show == 2 && l1.PingHost == "1.1.1.1", "wrong values are corrected"); File.Delete(tf);
        // ---- CuteShell guard: pauses grow, then it stops trying
        Check(ShellGuard.Pause(1) == 300 && ShellGuard.Pause(5) == 30000 && ShellGuard.Pause(6) == -1, "restart pauses"); 
        // ---- App Themes: what the badge says
        List<string> never = new List<string>(); List<AppWin> aw = ThemeCover.Parse("on=1\tcontrast=0\tnever=fortnite,valorant\nregedit.exe\t1\tA\tRegEdit\tstd\tdark=ok,caption=ok,border=ok,text=ok\t4\t0\nnotepad.exe\t2\tB\tNotepad\tstd\tdark=ok,caption=ok,border=ok,text=ok\t0\t0\nchrome.exe\t3\tC\tChrome\town\tdark=ok,caption=ok,border=ok,text=ok\t0\t0\nodd.exe\t4\tD\tOdd\tstd\tdark=no,caption=no,border=no,text=no\t0\t0\n", never); string got = "";
        foreach (AppWin w in aw) { AppRow r = new AppRow(); r.Exe = w.Exe; r.Open = true; r.Wins.Add(w); got += ThemeCover.Badge(r, false, false, true) + ","; } Check(got == "Full theme,Window frame,Partial theme,Unsupported,", "badges: " + got); Check(ThemeCover.Never("fortniteclient-win64-shipping.exe", never) && !ThemeCover.Never("notepad.exe", never), "games stay excluded");

        fail += bad;
        Console.WriteLine(fail == 0 ? "tray check OK" : fail + " check(s) failed");
        return fail == 0 ? 0 : 1;
    }
}
