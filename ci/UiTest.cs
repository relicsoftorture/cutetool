// CI only: opens the PUPPYTOOL windows (settings, Discord RPC, tray customization, latency check, the
// menus) on the runner's desktop and prints screenshots as base64 PNG lines, so the look can be checked.
// Compiled with PUPPYTOOL.cs: csc /main:UiTest ... PUPPYTOOL\PUPPYTOOL.cs ci\UiTest.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class UiTest
{
    static void Pump(int ms) { DateTime end = DateTime.Now.AddMilliseconds(ms); while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(15); } }
    static FlowPage FindFlow(Control c, int depth) { FlowPage r = c as FlowPage; if (r != null && r.Visible && r.Width > 200) return r; foreach (Control k in c.Controls) { r = FindFlow(k, depth + 1); if (r != null) return r; } return null; }
    static void Shot(Rectangle r, string name)
    {
        using (Bitmap b = new Bitmap(r.Width, r.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            Directory.CreateDirectory("shots"); string f = Path.Combine("shots", name); b.Save(f, ImageFormat.Png);
            // the log drops very long lines, so the picture goes out in pieces
            string b64 = Convert.ToBase64String(File.ReadAllBytes(f));
            for (int i = 0, n = 0; i < b64.Length; i += 16000, n++) Console.WriteLine("PNGPART " + name + " " + n + " " + b64.Substring(i, Math.Min(16000, b64.Length - i)));
        }
    }
    static void Snap(Form f, string name, Action before)
    {
        f.StartPosition = FormStartPosition.Manual; f.Location = new Point(20, 20); f.TopMost = true;
        f.Show(); Pump(400);
        if (before != null) { before(); Pump(250); }
        Shot(new Rectangle(f.Location, f.Size), name);
        Console.WriteLine(name + ": " + f.Width + " x " + f.Height);
    }
    static void Field(object o, string n, object v) { o.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(o, v); }
    static T Get<T>(object o, string n) { return (T)o.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o); }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string d, int n, byte[] dm);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int ChangeDisplaySettingsW(byte[] dm, uint f);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p, int what);
    static int Gui(int what) { using (System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess()) return GetGuiResources(p.Handle, what); }
    // every page on another screen size: pictures, how long a page takes to open, and whether opening everything twice leaves handles behind
    static int Wide(int w, int h, string tag)
    {
        Program_Dpi(); byte[] dm = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(dm, 68); bool set = false;
        for (int i = 0; EnumDisplaySettingsW(null, i, dm); i++) if (BitConverter.ToInt32(dm, 172) == w && BitConverter.ToInt32(dm, 176) == h && BitConverter.ToInt32(dm, 168) == 32) { set = ChangeDisplaySettingsW(dm, 0) == 0; break; }
        if (!set) { Console.WriteLine("screen " + w + " x " + h + " is not offered on this machine: skipped"); return 0; }
        System.Threading.Thread.Sleep(1500); Application.EnableVisualStyles(); int fail = 0; List<double> ms = new List<double>(); TrayHost.S = new TraySettings();
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        using (Hud f = new Hud(null))
        {
            f.Show(); Pump(600); Console.WriteLine("window built and shown in " + (sw.ElapsedMilliseconds - 600) + " ms, " + f.Width + " x " + f.Height); ShellNav nav = Get<ShellNav>(f, "nav"); int g1 = 0, u1 = 0; string slowest = ""; double worst = 0;
            for (int round = 0; round < 3; round++)
            {
                foreach (NavGroup g in nav.Groups) foreach (NavPage p in g.Pages)
                {
                    f.LastError = ""; System.Diagnostics.Stopwatch one = System.Diagnostics.Stopwatch.StartNew(); f.Go(p.Id); Application.DoEvents(); double t = one.Elapsed.TotalMilliseconds; if (round == 1) { ms.Add(t); if (t > worst) { worst = t; slowest = p.Id; } } Pump(round == 0 ? p.Id == "hardware" || p.Id == "gputune" || p.Id == "optimizations" || p.Id == "drivers" ? 5000 : 500 : 60);
                    if (f.LastError.Length > 0) { Console.WriteLine("FAIL page " + f.LastError); fail++; }
                    if (round == 0) { Shot(new Rectangle(f.Location, f.Size), tag + "-" + p.Id + ".png"); foreach (string cut in Cut(f)) Console.WriteLine("CUT " + p.Id + ": " + cut); }
                }
                GC.Collect(); GC.WaitForPendingFinalizers(); Pump(300); Console.WriteLine("after round " + (round + 1) + ": GDI " + Gui(0) + ", USER " + Gui(1)); if (round == 1) { g1 = Gui(0); u1 = Gui(1); }
            }
            ms.Sort(); Console.WriteLine("page opens: median " + ms[ms.Count / 2].ToString("0") + " ms, worst " + worst.ToString("0") + " ms (" + slowest + ")");
            if (Gui(0) > g1 + 60 || Gui(1) > u1 + 60) { Console.WriteLine("FAIL handles grow with every visit"); fail++; }
        }
        ChangeDisplaySettingsW(null, 0); return fail == 0 ? 0 : 1;
    }
    // texts that do not fit their button
    static List<string> Cut(Control root)
    {
        List<string> o = new List<string>(); foreach (Control c in root.Controls)
        {
            if (!c.Visible) continue; if (c is VButton && c.Text.Length > 0) { VButton b = (VButton)c; int need = TextRenderer.MeasureText(c.Text, Ui.Semi(9f)).Width; if (need > c.Width - (b.Toggle ? 50 : 6)) o.Add("button \"" + c.Text + "\" " + c.Width + " < " + need); }
            Control host = c.Parent; if (host != null && c.Right > host.Width + 2 && c.Left < host.Width && c.Width > 20 && host.Width > 60) o.Add(c.GetType().Name + " \"" + (c.Text.Length > 30 ? c.Text.Substring(0, 30) : c.Text) + "\" passes the right edge of " + host.GetType().Name + " by " + (c.Right - host.Width));
            o.AddRange(Cut(c));
        } return o;
    }
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0) return Wide(int.Parse(args[0]), int.Parse(args[1]), args[2]);
        Program_Dpi();
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e) { Console.WriteLine("FAIL thread: " + e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += delegate(object o, UnhandledExceptionEventArgs e) { Console.WriteLine("FAIL unhandled: " + e.ExceptionObject); };
        AppDomain.CurrentDomain.ProcessExit += delegate { Console.WriteLine("process exit"); };
        int fail = 0;
        // Regression guard: wheel input must move a scroll host while its native bars stay hidden.
        try
        {
            using (Form scrollWindow = new Form())
            {
                scrollWindow.StartPosition = FormStartPosition.Manual;
                scrollWindow.Location = new Point(10, 10);
                scrollWindow.Size = new Size(430, 280);
                SmoothScrollPanel scroll = new SmoothScrollPanel();
                scroll.Location = new Point(0, 0); scroll.Size = new Size(400, 210);
                scroll.AutoScrollMinSize = new Size(0, 620);
                scrollWindow.Controls.Add(scroll);
                scrollWindow.Show(); Pump(200);
                int range = scroll.DisplayRectangle.Height - scroll.ClientSize.Height;
                scroll.ScrollByWheel(-120); Pump(420);
                int moved = -scroll.AutoScrollPosition.Y;
                Console.WriteLine("hidden-scroll regression: range=" + range + " moved=" + moved);
                if (range < 100 || moved <= 0) { Console.WriteLine("FAIL: hidden wheel scrolling"); fail++; }
                scroll.ScrollByWheel(120); Pump(420);
                int returned = -scroll.AutoScrollPosition.Y;
                if (returned > 1) { Console.WriteLine("FAIL: wheel did not scroll back to top: " + returned); fail++; }
                scrollWindow.Close();
            }
        }
        catch (Exception e) { Console.WriteLine("FAIL hidden-scroll test: " + e); fail++; }
        // Window layout regression (3.42 one-window shell): the home page must lay out cards with room for title and subtitle.
        try
        {
            using (Hud hud = new Hud(null))
            {
                hud.StartPosition = FormStartPosition.Manual; hud.Location = new Point(20, 20); hud.Show(); Pump(500);
                VButton trayButton = Get<VButton>(hud, "bTray");
                Console.WriteLine("tray customization layout: button=" + trayButton.Width + "x" + trayButton.Height +
                                  " card=" + trayButton.Parent.Width + "x" + trayButton.Parent.Height);
                if (trayButton.Height < 44 || trayButton.Parent.Height < 94 || trayButton.Width < 200)
                {
                    Console.WriteLine("FAIL: tray customization button is cramped");
                    fail++;
                }
                hud.Hide();
            }
        }
        catch (Exception e) { Console.WriteLine("FAIL tray customization layout: " + e); fail++; }

        // 3.42.1: the window follows its real size, every page scrolls with the wheel, and a minimised window comes back
        try
        {
            using (Hud hud = new Hud(null))
            {
                hud.StartPosition = FormStartPosition.Manual; hud.Location = new Point(20, 20); hud.Show(); Pump(400);
                hud.ClientSize = new Size(1342, 840); Pump(300);
                ShellBar sbar = null; ShellNav snav = null;
                foreach (Control c in hud.Controls) { if (c is ShellBar) sbar = (ShellBar)c; if (c is ShellNav) snav = (ShellNav)c; }
                Rectangle scr = Screen.PrimaryScreen.Bounds; bool small = hud.ClientSize.Width > scr.Width || hud.ClientSize.Height > scr.Height;   // Windows never gives a window more than the screen
                bool fits = sbar != null && snav != null && ((sbar.Right == hud.ClientSize.Width && snav.Height == hud.ClientSize.Height) || (small && sbar.Right > 300 && snav.Height > 300 && sbar.Right < hud.ClientSize.Width && snav.Height < hud.ClientSize.Height));
                Console.WriteLine((fits ? "ok   " : "FAIL ") + "window layout follows the resized window" + (sbar != null && snav != null ? " (bar right " + sbar.Right + ", client " + hud.ClientSize + ", nav height " + snav.Height + ")" : " (parts not found)"));
                if (!fits) fail++;
                hud.ClientSize = new Size(1180, 640); Pump(300);
                foreach (string pid in new string[] { "wallpaper", "taskbar", "look" })
                {
                    hud.Go(pid); Pump(700);
                    bool moved = false; Point at = hud.PointToScreen(new Point(hud.ClientSize.Width / 2, hud.ClientSize.Height / 2));
                    for (int k = 0; k < 3; k++) { if (hud.Wheel(at, -120)) moved = true; Pump(300); }
                    Console.WriteLine((moved ? "ok   " : "FAIL ") + "page " + pid + " scrolls with the mouse wheel");
                    if (!moved) fail++;
                }
                hud.WindowState = FormWindowState.Minimized; Pump(500);
                bool stillThere = hud.Visible;
                hud.ShowNearTray(); Pump(500);
                bool back = hud.Visible && hud.WindowState == FormWindowState.Normal;
                Console.WriteLine((stillThere && back ? "ok   " : "FAIL ") + "minimised window stays and comes back (visible " + stillThere + ", restored " + back + ")");
                if (!(stillThere && back)) fail++;
                hud.Hide();
            }
        }
        catch (Exception e) { Console.WriteLine("FAIL window scroll/restore test: " + e); fail++; }

        // Embedded tool forms must fit the host width and recover their original layout when space returns.
        try
        {
            using (Panel host = new Panel())
            using (PowerForm form = new PowerForm())
            {
                host.Size = new Size(760, 620);
                form.EmbedInto(host);
                bool fitted = form.EmbeddedScale < 0.99f && form.Width <= host.ClientSize.Width;
                int right = 0;
                foreach (Control c in form.Controls) right = Math.Max(right, c.Right);
                fitted = fitted && right <= form.ClientSize.Width + 1;
                host.Size = new Size(1100, 620); form.Fit(host);
                bool restored = Math.Abs(form.EmbeddedScale - 1f) < 0.01f && form.Width == 1040;
                bool responsive = fitted && restored;
                Console.WriteLine((responsive ? "ok   " : "FAIL ") + "embedded tool UI scales to narrow hosts and restores at full width (scale " + form.EmbeddedScale.ToString("0.00") + ")");
                if (!responsive) fail++;
            }
        }
        catch (Exception e) { Console.WriteLine("FAIL embedded UI fit test: " + e); fail++; }

        // Native Display Manager (C#): every bundled EDID / DisplayID profile parses and decodes (240.000 Hz), all file formats round-trip
        try
        {
            DisplayCore.ExtraFolders.Add(Path.GetFullPath("CRU"));
            UninstallerCore.TestApps = new List<AppEntry>();
            foreach (string nm in new string[] { "7-Zip 24.08 (x64)", "Discord", "HWiNFO64", "MSI Afterburner 4.6.6", "NVIDIA Graphics Driver", "Steam", "Windows Terminal" })
            { AppEntry ae = new AppEntry(); ae.Name = nm; ae.Version = "1.0"; ae.Publisher = "Demo Publisher"; ae.UninstallString = "x"; UninstallerCore.TestApps.Add(ae); }
            List<string> problems = DisplayCore.SelfCheck();
            foreach (string pr in problems) { Console.WriteLine("FAIL display manager: " + pr); fail++; }
            Console.WriteLine("display manager self-check: " + (problems.Count == 0 ? "OK" : problems.Count + " problem(s)"));
            List<byte[]> edids = new List<byte[]>(); DisplayProfile hyyote = null;
            foreach (DisplayProfile dp in DisplayCore.Profiles()) { edids.Add(dp.Bytes); if (dp.Name.ToLowerInvariant().IndexOf("hyyote") >= 0) hyyote = dp; }
            List<string> ep = EdidCheck.Run(edids);
            if (hyyote == null) ep.Add("the Hyyote profile was not found in the CRU folder");
            else
            {
                List<EdidModel.TimingRef> ht = EdidModel.Parse(hyyote.Bytes).AllTimings();
                if (ht.Count != 1 || ht[0].T.HActive != 1920 || ht[0].T.VActive != 1080 || Math.Abs(ht[0].T.RefreshHz - 240.0) > 0.0005) ep.Add("Hyyote did not decode to one 1920x1080 @ 240.000 Hz timing");
            }
            foreach (string pr in ep) { Console.WriteLine("FAIL edid codec: " + pr); fail++; }
            Console.WriteLine("edid codec check: " + (ep.Count == 0 ? "OK (" + edids.Count + " profiles round-trip)" : ep.Count + " problem(s)"));
        }
        catch (Exception e) { Console.WriteLine("FAIL display manager self-check: " + e); fail++; }

        try { List<string> tp = ToolsCheck.Run(); foreach (string x in tp) { Console.WriteLine("FAIL tools: " + x); fail++; } Console.WriteLine("tools check: " + (tp.Count == 0 ? "OK" : tp.Count + " problem(s)")); }
        catch (Exception e) { Console.WriteLine("FAIL tools check: " + e); fail++; }

        // Simple system-tool UI smoke tests: both windows must construct and render cleanly.
        try
        {
            Type autorunsType = typeof(SystemTools).GetNestedType("AutorunsForm", BindingFlags.NonPublic);
            Type affinityType = typeof(SystemTools).GetNestedType("InterruptForm", BindingFlags.NonPublic);
            if (autorunsType == null || affinityType == null) throw new InvalidOperationException("System tool forms were not found.");
            using (Form f = (Form)Activator.CreateInstance(autorunsType, true)) Snap(f, "autoruns.png", null);
            using (Form f = (Form)Activator.CreateInstance(affinityType, true)) Snap(f, "affinity.png", null);
        }
        catch (Exception e) { Console.WriteLine("FAIL system-tool UI: " + e); fail++; }

        // 3.34.2: the low-latency plan gets its name back ("PUPPYOS")
        try
        {
            Run("powercfg", "/duplicatescheme 381b4222-f694-41f0-9685-ff5bb260df2e " + Power.LowGuid);
            Run("powercfg", "/changename " + Power.LowGuid + " \"PUPPYOS LOW LATENCY (old)\" \"old\"");
            Console.WriteLine("plan name before: " + Power.Name(Power.LowGuid));
            Power.EnsureLowName();
            string n = Power.Name(Power.LowGuid); Console.WriteLine("plan name after: " + n);
            if (n != Power.LowName) { Console.WriteLine("FAIL: plan name"); fail++; }
            Run("powercfg", "/delete " + Power.LowGuid);
        }
        catch (Exception e) { Console.WriteLine("FAIL plan name: " + e.Message); fail++; }
        try
        {
            Config c = new Config();
            c.Games = new List<string>(new string[] { "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping", "javaw" });
            c.CloseList = new List<string>(new string[] { "EADesktop", "OneDrive" });
            using (SettingsForm f = new SettingsForm(c, "RobloxPlayerBeta")) Snap(f, "settings.png", null);

            Console.WriteLine("rpc form...");
            RpcSettings rs = new RpcSettings(); rs.AppId = "1234567890123456789";
            using (RpcForm f = new RpcForm(rs))
            {
                Console.WriteLine("rpc form built");
                Snap(f, "rpc-status.png", null);
                PSeg tabs = Get<PSeg>(f, "tabs");
                tabs.Selected = 1; Pump(200); Shot(new Rectangle(f.Location, f.Size), "rpc-pictures.png");
                tabs.Selected = 3; Pump(200); Shot(new Rectangle(f.Location, f.Size), "rpc-spotify.png");
                Get<PSeg>(f, "pvMode").Selected = 1; tabs.Selected = 2; Pump(200); Shot(new Rectangle(f.Location, f.Size), "rpc-buttons-ingame.png");
            }

            Console.WriteLine("tray form...");
            // one palette: CuteTool and CuteShell use the same colours
            string rs1 = File.ReadAllText(@"cuteshell\shell\src\palette.rs"); foreach (KeyValuePair<string, Color> pc in new Dictionary<string, Color> { { "BG", Theme.Bg }, { "CARD", Theme.Card }, { "PANEL", Theme.Panel }, { "HOVER", Theme.PanelHi }, { "ACCENT", Theme.Accent }, { "ACCENT2", Theme.Accent2 }, { "TEXT", Theme.Text }, { "MUTED", Theme.Muted }, { "BORDER", Theme.Line }, { "SUCCESS", Theme.Good }, { "WARNING", Theme.Warn }, { "ERROR", Theme.Bad } })
                if (rs1.IndexOf("const " + pc.Key + ": u32 = 0x" + (pc.Value.ToArgb() & 0xFFFFFF).ToString("X6")) < 0) { Console.WriteLine("FAIL palette: " + pc.Key + " differs from CuteShell"); fail++; }
            TrayHost.S = new TraySettings(); TrayHost.S.MediaOn = true; TrayHost.S.SensorsOn = true;
            NowState ns = new NowState(); ns.Id = "Spotify.exe"; ns.App = "Spotify"; ns.Title = "Butterfly Lanterns over a very long river with a very long name that does not fit anywhere"; ns.Artist = "Example artist, Another artist"; ns.Album = "Lantern Festival"; ns.Status = "Playing"; ns.Prev = ns.Next = ns.Toggle = ns.Seek = ns.Shuffle = ns.Repeat = true; ns.Length = 254; ns.Position = 83; ns.Rate = 0;
            MediaSession.Test(ns);

            using (LatencyForm f = new LatencyForm(null)) Snap(f, "latency.png", null);
            string intelligenceReport = PuppyIntelligence.Scan(null);
            if (String.IsNullOrEmpty(intelligenceReport) || intelligenceReport.IndexOf("CUTETOOL INTELLIGENCE", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("CuteTool Intelligence scan did not return a valid report.");
            using (Hud f = new Hud(null))
            {
                Snap(f, "hud.png", null);
                using (CruPage cp = new CruPage(f, null)) { List<string> cb = cp.SelfTest(); foreach (string x in cb) { Console.WriteLine("FAIL display editor: " + x); fail++; } Console.WriteLine("display editor self-test: " + (cb.Count == 0 ? "OK" : cb.Count + " problem(s)")); }
                // every page builds, Back returns, search opens; a few are photographed for review
                ShellNav navigator=Get<ShellNav>(f,"nav");
                List<string> routes=new List<string>();
                foreach(NavGroup section in navigator.Groups) foreach(NavPage item in section.Pages) {
                    if(routes.Contains(item.Id)) throw new Exception("Duplicate page "+item.Id);
                    routes.Add(item.Id);
                }
                if(navigator.Groups.Count!=9 || routes.Count!=79) throw new Exception("Unexpected Orbit navigation count " + routes.Count);
                string[] ids=routes.ToArray();
                string[] slow = new string[] { "threadboost", "compare", "optimizations", "gputune", "drivers", "network", "devicemap", "hardware" };   // 3.48: they read the PC in the background
                try { StringBuilder sb = new StringBuilder(); for (int i = 0; i < 12; i++) sb.Append("{\"date\":\"2026-01-" + (i + 10) + " 12:00\",\"game\":\"CI-SAMPLE\",\"frames\":60000,\"fps\":" + (230 + i % 3) + ",\"low1\":" + (170 + i % 4) + ",\"low01\":" + (120 + i % 5) + ",\"p99\":" + (i < 6 ? "5.8" : "5.9") + i % 3 + ",\"p95\":5.1,\"pacing\":0.4,\"boost\":\"" + (i % 2 == 0 ? "Adaptive" : "Windows only") + "\",\"timer\":\"0.5 ms\",\"gpuDriver\":\"32.0.16.2147\"}\n"); File.WriteAllText(Path.Combine(Config.Root, "match-sessions.jsonl"), sb.ToString()); } catch (Exception ex) { Console.WriteLine("sample matches: " + ex.Message); }
                string[] photo = ids;   // every page
                foreach (string id in ids)
                {
                    f.LastError = ""; f.Go(id); Pump(Array.IndexOf(slow, id) >= 0 ? 6000 : 450);
                    if (navigator.Selected != id) { Console.WriteLine("FAIL navigation: " + id); fail++; }
                    if (f.LastError.Length > 0) { Console.WriteLine("FAIL page " + f.LastError); fail++; }
                    if (Array.IndexOf(slow, id) >= 0)
                    {
                        Shot(new Rectangle(f.Location, f.Size), "perf-" + id + ".png"); FlowPage fp = FindFlow(f, 0);
                        if (fp != null) for (int part = 2; part <= 3; part++) { int before = fp.AutoScrollPosition.Y; for (int w = 0; w < 5; w++) typeof(Control).GetMethod("OnMouseWheel", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(fp, new object[] { new MouseEventArgs(MouseButtons.None, 0, 10, 10, -120) }); Pump(900); if (fp.AutoScrollPosition.Y == before) break; Shot(new Rectangle(f.Location, f.Size), "perf-" + id + "-" + part + ".png"); }
                    }
                    if (Array.IndexOf(photo, id) >= 0) Shot(new Rectangle(f.Location, f.Size), "shell-" + id + ".png");
                }
                // back, forward and the place on the page
                f.Go("monitor"); Pump(600); FlowPage mp = FindFlow(f, 0); if (mp != null) { mp.AutoScrollPosition = new Point(0, 300); Pump(100); } f.Go("fonts"); Pump(400); f.Back(); Pump(500); mp = FindFlow(f, 0);
                if (navigator.Selected != "monitor" || mp == null || -mp.AutoScrollPosition.Y < 200) { Console.WriteLine("FAIL back restores the scroll position: " + navigator.Selected + " " + (mp == null ? -1 : -mp.AutoScrollPosition.Y)); fail++; } else Console.WriteLine("ok   back restores the scroll position");
                f.Forward(); Pump(400); if (navigator.Selected != "fonts") { Console.WriteLine("FAIL forward: " + navigator.Selected); fail++; } else Console.WriteLine("ok   forward");
                f.Go("tray"); Pump(300); if (navigator.Selected != "monitor") { Console.WriteLine("FAIL old page name tray"); fail++; } f.Go("colours"); Pump(300); if (navigator.Selected != "appthemes") { Console.WriteLine("FAIL old page name colours"); fail++; }
                foreach (string[] q in new string[][] { new string[] { "tray customization", "System Monitor" }, new string[] { "traysense", "System Monitor" }, new string[] { "media bar", "Now Playing" }, new string[] { "window colours", "App Themes" }, new string[] { "rich presence", "Discord Status" }, new string[] { "hardware hub", "Hardware" }, new string[] { "duplicate finder", "Duplicates" }, new string[] { "start & run", "CuteShell" }, new string[] { "interupts", "Interrupts" }, new string[] { "equalizr", "Audio" }, new string[] { "presence extras", "Status Options" }, new string[] { "display profiles", "Display Presets" }, new string[] { "wallpapr", "Wallpaper" } })
                {
                    string best = ""; int bs = 9999; foreach (SearchEntry se in Get<List<SearchEntry>>(f, "entries")) { int r = Find.Score(se.Title, se.Keys + " " + se.Hint, q[0]); if (r >= 0 && r < bs) { bs = r; best = se.Title; } }
                    bool okq = best == q[1]; foreach (SearchEntry se in Get<List<SearchEntry>>(f, "entries")) if (se.Title == q[1] && Find.Score(se.Title, se.Keys + " " + se.Hint, q[0]) == bs) okq = true; Console.WriteLine((okq ? "ok   " : "FAIL ") + "search \"" + q[0] + "\" -> " + best); if (!okq) fail++;
                }
                using (TaskFlyout w = new NowFlyout(TrayHost.S, 1f, delegate(string s2) { })) { w.StartPosition = FormStartPosition.Manual; w.Location = new Point(300, 100); w.Show(); Pump(300); Shot(new Rectangle(w.Location, w.Size), "flyout-now-playing.png"); }
                Ts.Need("ci", (1 << Ts.N) - 1); for (int i = 0; i < 6; i++) { Pump(1000); Ts.HistPush(); } TrayHost.S.Mask = (1 << Ts.N) - 1; foreach (float k in new float[] { 1f, 1.5f }) using (TaskFlyout w = new MonitorFlyout(TrayHost.S, k, delegate(string s2) { })) { w.StartPosition = FormStartPosition.Manual; w.Location = new Point(300, 60); w.Show(); Pump(300); Shot(new Rectangle(w.Location, w.Size), "flyout-monitor-" + (int)(k * 100) + ".png"); }
                f.Go("monitor"); Pump(2500); Shot(new Rectangle(f.Location, f.Size), "shell-monitor-live.png"); Ts.Need("ci", 0);
                f.Back(); Pump(450); f.Back(); Pump(450);
                typeof(Hud).GetMethod("OpenSearch", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f, null); Pump(300);
                Shot(new Rectangle(f.Location, f.Size), "shell-search.png");
                Console.WriteLine("shell walk done: " + ids.Length + " pages");
            }
            using (IntelligenceForm f = new IntelligenceForm(null)) Snap(f, "intelligence.png", null);

            Console.WriteLine("power form...");
            using (PowerForm f = new PowerForm()) Snap(f, "power.png", null);
            using (NameForm f = new NameForm()) Snap(f, "nameform.png", null);
            using (SendForm f = new SendForm("gaming", "PUPPYOS")) Snap(f, "sendform.png", null);

            ContextMenuStrip m = new ContextMenuStrip(); m.ShowImageMargin = false; m.ShowCheckMargin = true;
            ToolStripMenuItem t = new ToolStripMenuItem("CuteTool - Auto"); t.Enabled = false; m.Items.Add(t);
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem a = new ToolStripMenuItem("Auto - Low Latency while a game runs"); a.Checked = true; m.Items.Add(a);
            m.Items.Add(new ToolStripMenuItem("Always Low Latency"));
            ToolStripMenuItem sub = new ToolStripMenuItem("Position"); sub.DropDownItems.Add(new ToolStripMenuItem("Next to tray")); m.Items.Add(sub);
            m.Items.Add(new ToolStripSeparator()); m.Items.Add(new ToolStripMenuItem("Exit CuteTool"));
            Ui.StyleMenu(m);
            m.Show(new Point(40, 40)); Pump(300);
            m.Items[3].Select(); Pump(200);
            Shot(new Rectangle(m.Bounds.X - 4, m.Bounds.Y - 4, m.Bounds.Width + 8, m.Bounds.Height + 8), "menu.png");
            m.Close();
        }
        catch (Exception e) { Console.WriteLine("FAIL: " + e); fail++; }
        Console.WriteLine(fail == 0 ? "ui check OK" : fail + " ui check(s) failed");
        return fail == 0 ? 0 : 1;
    }
    static void Run(string f, string a) { using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f, a) { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(); }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    static void Program_Dpi() { try { SetProcessDPIAware(); } catch { } }
}

// Real-Windows checks of the tool cores (registry, alternate streams, junctions, Restart Manager, wallpaper COM)
static class ToolsCheck
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern uint GetFileAttributesW(string n);
    static List<string> bad = new List<string>();
    static void Ok(bool c, string what) { Console.WriteLine((c ? "ok   " : "FAIL ") + what); if (!c) bad.Add(what); }
    public static List<string> Run()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "cute-tools-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(tmp);
        try
        {
            // hash
            string f = Path.Combine(tmp, "a.txt"); File.WriteAllText(f, "abc");
            Ok(HashPage.Hash(f, System.Security.Cryptography.SHA256.Create()) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "SHA-256 of abc");
            // unblock
            Ok(!HashPage.Blocked(f), "fresh file is not blocked");
            UiTestRun("cmd.exe", "/c echo [ZoneTransfer]> \"" + f + ":Zone.Identifier\"");
            Ok(HashPage.Blocked(f), "download mark detected");
            Ok(HashPage.UnblockFile(f) && !HashPage.Blocked(f), "download mark removed");
            // junction (move and link)
            string real = Path.Combine(tmp, "real"); Directory.CreateDirectory(real); File.WriteAllText(Path.Combine(real, "x.txt"), "x");
            string link = Path.Combine(tmp, "link");
            string err = MoveLinkPage.Cmd("mklink /J \"" + link + "\" \"" + real + "\"");
            Ok(err.Length == 0 && File.Exists(Path.Combine(link, "x.txt")), "junction made and readable " + err);
            Ok((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "junction is a reparse point");
            Directory.Delete(link, false); Ok(File.Exists(Path.Combine(real, "x.txt")), "removing the junction keeps the real files");
            string rc = MoveLinkPage.Cmd("robocopy \"" + real + "\" \"" + Path.Combine(tmp, "moved") + "\" /E /MOVE /R:1 /W:1 /NFL /NDL /NJH /NJS /NP >nul & if errorlevel 8 (exit /b 1) else (exit /b 0)");
            Ok(rc.Length == 0 && File.Exists(Path.Combine(tmp, "moved", "x.txt")) && !File.Exists(Path.Combine(real, "x.txt")), "robocopy move " + rc);
            // restart manager
            string held = Path.Combine(tmp, "held.txt"); File.WriteAllText(held, "x");
            using (FileStream fs = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                List<KeyValuePair<int, string>> h = LockPage2.Holders(held); bool me = false; if (h != null) foreach (KeyValuePair<int, string> k in h) if (k.Key == System.Diagnostics.Process.GetCurrentProcess().Id) me = true;
                Ok(h != null && me, "Restart Manager lists this program as holding the file");
            }
            // right-click verbs
            ContextPage.Add("CuteTerminalHere", "Open Terminal here"); Ok(ContextPage.Exists("CuteTerminalHere"), "Terminal here verb added"); ContextPage.Remove("CuteTerminalHere"); Ok(!ContextPage.Exists("CuteTerminalHere"), "Terminal here verb removed");
            ContextPage.Add("CuteCopyPath", "Copy path"); Ok(ContextPage.Exists("CuteCopyPath"), "Copy path verb added");
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\*\shell\CuteCopyPath\shell\1quoted\command")) Ok(k != null && ((string)k.GetValue("")).Contains("--copypath quoted"), "Copy path sub-command written");
            ContextPage.Remove("CuteCopyPath"); Ok(!ContextPage.Exists("CuteCopyPath"), "Copy path verb removed");
            // navigation pane and folder view
            bool was = FoldersPage.Pinned("{018D5C66-4533-4307-9B53-224DE2ED1FE6}"); FoldersPage.SetPinned("{018D5C66-4533-4307-9B53-224DE2ED1FE6}", false); Ok(!FoldersPage.Pinned("{018D5C66-4533-4307-9B53-224DE2ED1FE6}"), "OneDrive hidden in the navigation pane"); FoldersPage.SetPinned("{018D5C66-4533-4307-9B53-224DE2ED1FE6}", was);
            FoldersPage.SetDetails(true); Ok(FoldersPage.DetailsOn(), "details view everywhere on"); FoldersPage.SetDetails(false); Ok(!FoldersPage.DetailsOn(), "details view everywhere off");
            // sounds and cursors
            SoundEvent ev = SoundCore.Events[0]; string orig = SoundCore.Get(ev);
            if (orig != null) { Ok(SoundCore.Set(ev, @"C:\cute-test.wav") && SoundCore.Get(ev) == @"C:\cute-test.wav", "sound event changed"); SoundCore.RestoreAll(); Ok(SoundCore.Get(ev) == orig, "sound event restored"); }
            else Console.WriteLine("skip sound test: no sound scheme on this machine");
            try { File.Delete(SoundCore.BackupFile); } catch { }
            string co = CursorCore.Get("Arrow"); CursorCore.Set("Arrow", @"C:\cute-test.cur"); Ok(CursorCore.Get("Arrow") == @"C:\cute-test.cur", "cursor changed"); CursorCore.Restore(false); Ok(CursorCore.Get("Arrow") == co, "cursor restored");
            try { File.Delete(CursorCore.BackupFile); } catch { }
            // cuteshell.ini editing
            CuteIni.Ensure();
            Dictionary<string, string> kv = new Dictionary<string, string>(); kv["zztest.one"] = "1"; kv["accent.zztest"] = "2"; CuteIni.SetMany(kv);
            Dictionary<string, string> rd = CuteIni.ReadAll(); Ok(rd.ContainsKey("zztest.one") && rd["zztest.one"] == "1" && rd["accent.zztest"] == "2", "ini keys written in a new and an existing section");
            kv["zztest.one"] = null; kv["accent.zztest"] = null; CuteIni.SetMany(kv); rd = CuteIni.ReadAll(); Ok(!rd.ContainsKey("zztest.one") && !rd.ContainsKey("accent.zztest"), "ini keys removed");
            // look file round trip
            string lf = Path.Combine(tmp, "t.cutelook"); Look.Reload(); Look.ApplyBuiltin(1); Look.Export(lf, "t"); Look.Discard(); Look.Import(lf); Ok(Look.Get("accent.color", "") == "#8A8794", "look file exported and imported"); Look.Discard();
            // registry tiles
            RegUi.Set(@"Software\CuteOS-Test", "v", 1); Ok(RegUi.Get(@"Software\CuteOS-Test", "v", 0) == 1, "registry value written and read"); try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\CuteOS-Test", false); } catch { }
            // hosts parse keeps every line
            using (HostsPage hp = new HostsPage())
            {
                string built = (string)typeof(HostsPage).GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(hp, null);
                string hostsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
                Ok(built.Split(new string[] { "\r\n" }, StringSplitOptions.None).Length == File.ReadAllLines(hostsFile).Length + 1, "hosts editor rebuilds the same number of lines");
            }
            // power timer
            PowerTimer.Schedule("Sleep", DateTime.Now.AddHours(1)); Ok(PowerTimer.Pending.StartsWith("Sleep"), "timer scheduled"); PowerTimer.Cancel(); Ok(PowerTimer.Pending.Length == 0, "timer cancelled");
            PowerTimer.AwakeOn(5); Ok(PowerTimer.KeepingAwake, "keep awake on"); PowerTimer.AwakeOff(); Ok(!PowerTimer.KeepingAwake, "keep awake off");
            // wallpaper COM (vtable order is only right if this works)
            List<WpMonitor> mons = WallpaperCore.Monitors(); Console.WriteLine("wallpaper: " + mons.Count + " monitor(s)");
            if (mons.Count > 0)
            {
                string old = mons[0].Image; string png = Path.Combine(tmp, "w.png"); using (Bitmap b = new Bitmap(64, 64)) b.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                string e1 = WallpaperCore.Set("", png, "fill"); Ok(e1.Length == 0, "wallpaper set through IDesktopWallpaper " + e1);
                List<WpMonitor> after = WallpaperCore.Monitors(); Ok(after.Count > 0 && string.Equals(after[0].Image, png, StringComparison.OrdinalIgnoreCase) || after.Count > 0 && after[0].Image.Length > 0, "wallpaper read back");
                if (old.Length > 0 && File.Exists(old)) WallpaperCore.Set("", old, "fill");
            }
            {
                RpcSettings r = new RpcSettings(); r.Details = "Coding hard"; r.Rotate = "A | B\nC"; r.RotateSeconds = 60; r.AfkMinutes = 10;
                string pname = "ci-" + Guid.NewGuid().ToString("N").Substring(0, 6); RpcProfiles.Save(r, pname);
                RpcSettings back = new RpcSettings(); RpcProfiles.Apply(back, pname);
                Ok(back.Details == "Coding hard" && back.Rotate == "A | B\nC" && back.RotateSeconds == 60 && back.Profile == pname, "presence profile save and apply");
                Ok(RpcProfiles.Names().Contains(pname), "presence profile listed");
                RpcProfiles.Delete(pname); Ok(!RpcProfiles.Names().Contains(pname), "presence profile delete");
            }
            {
                using (Form wf = new Form()) { wf.Text = "cute-win-test"; wf.ShowInTaskbar = true; wf.Show(); Application.DoEvents();
                    Ok(WinTools.SetTopMost(wf.Handle, true) && WinTools.IsTopMost(wf.Handle), "window keep on top");
                    Ok(WinTools.SetOpacity(wf.Handle, 50), "window opacity 50%");
                    Ok(WinTools.SetOpacity(wf.Handle, 100), "window opacity back to normal");
                    WinTools.SetTopMost(wf.Handle, false); Ok(!WinTools.IsTopMost(wf.Handle), "window unpin"); }
                OpacityRules.Set("cute-ci-app", 80); Ok(OpacityRules.All().ContainsKey("cute-ci-app") && OpacityRules.All()["cute-ci-app"] == 80, "opacity rule saved");
                OpacityRules.Set("cute-ci-app", 100); Ok(!OpacityRules.All().ContainsKey("cute-ci-app"), "opacity rule removed");
                Ok(WinTools.Windows() != null, "window list");
            }
            {
                // tweaks: catalog sanity, then a real HKCU apply / turn off / undo round trip on this Windows
                System.Collections.Generic.Dictionary<string, bool> seenIds = new System.Collections.Generic.Dictionary<string, bool>(); bool idsOk = TweakCatalog.All.Count > 10;
                foreach (Tweak tw in TweakCatalog.All) { if (seenIds.ContainsKey(tw.Id) || tw.Regs.Count == 0) idsOk = false; seenIds[tw.Id] = true; TweakEngine.State(tw); }
                Ok(idsOk, "tweak catalog ids are unique and every tweak has values (" + TweakCatalog.All.Count + ")");
                Tweak probe = new Tweak(); probe.Id = "ci-probe"; probe.Name = "CI probe"; probe.Category = "CI";
                TwReg r1 = new TwReg(); r1.Hive = "HKCU"; r1.Path = "SOFTWARE\\CuteToolCI\\Tweaks"; r1.Name = "A"; r1.Kind = "dword"; r1.Data = "1";
                TwReg r2 = new TwReg(); r2.Hive = "HKCU"; r2.Path = "SOFTWARE\\CuteToolCI\\Tweaks"; r2.Name = "B"; r2.Kind = "string"; r2.Data = "x y";
                probe.Regs.Add(r1); probe.Regs.Add(r2);
                try
                {
                    Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree("SOFTWARE\\CuteToolCI", false);
                    Ok(TweakEngine.State(probe) == TwState.NotApplied, "tweak state: not applied at first");
                    System.Collections.Generic.List<Tweak> onL = new System.Collections.Generic.List<Tweak>(); onL.Add(probe);
                    string m1 = TweakEngine.Apply(onL, new System.Collections.Generic.List<Tweak>());
                    Ok(TweakEngine.State(probe) == TwState.Applied, "tweak apply writes both values (" + m1 + ")");
                    string m2 = TweakEngine.Apply(new System.Collections.Generic.List<Tweak>(), onL);
                    Ok(TweakEngine.State(probe) == TwState.NotApplied, "tweak turn off removes them (" + m2 + ")");
                    TweakEngine.Apply(onL, new System.Collections.Generic.List<Tweak>());
                    System.Collections.Generic.List<TwLogEntry> hist = TweakEngine.ReadLog(); string lastBatch = "";
                    for (int i = hist.Count - 1; i >= 0; i--) if (hist[i].TweakId == "ci-probe" && hist[i].Action == "on") { lastBatch = hist[i].Batch; break; }
                    string m3 = TweakEngine.Undo(lastBatch);
                    Ok(lastBatch.Length > 0 && TweakEngine.State(probe) == TwState.NotApplied && TweakEngine.IsUndone(TweakEngine.ReadLog(), lastBatch), "tweak undo puts the old values back (" + m3 + ")");
                }
                finally { try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree("SOFTWARE\\CuteToolCI", false); } catch { } }
            }
            {
                string rec = PlayStats.Record("cute-ci-game", @"C:\Games\ci\ci.exe", TimeSpan.FromMinutes(75));
                Ok(rec == "1 h 15 min" && PlayStats.All().ContainsKey("cute-ci-game") && PlayStats.All()["cute-ci-game"].Seconds >= 4500, "play stats record (" + rec + ")");
                Ok(GameLibrary.Scan() != null, "game library scan runs");
            }
            {
                CliCommands.Handle(new string[] { "--cmd", "rpc", "on" });
                string cd = Path.Combine(Config.Root, "commands"); Ok(Directory.Exists(cd) && Directory.GetFiles(cd, "*.cmd").Length > 0, "command line drops a command file");
                foreach (string cf in Directory.GetFiles(cd, "*.cmd")) File.Delete(cf);
            }
            {
                int saved = DesktopLayout.Save("cute-ci"); Console.WriteLine("info desktop layout: saved " + saved + " icon positions (-1 means no Explorer desktop on this runner)");
                if (saved >= 0) { int moved = DesktopLayout.Restore("cute-ci"); Ok(moved >= 0, "desktop layout restore (" + moved + " icons)"); }
                DesktopLayout.Delete("cute-ci");
            }
            {
                SettingsPacks.Pack sp = SettingsPacks.Parse("x.json", SettingsPacks.Sample);
                Ok(sp.Items.Count == 1 && sp.Items[0].Error.Length == 0 && sp.Items[0].Hive == "HKCU", "settings pack parses");
                SettingsPacks.Item test = new SettingsPacks.Item(); test.Hive = "HKCU"; test.Path = @"Software\CuteOS\CiPackTest"; test.Value = "Flag"; test.On = 1; test.Off = 0;
                Ok(SettingsPacks.Set(test, true).Length == 0 && SettingsPacks.IsOn(test), "settings pack switch on");
                Ok(SettingsPacks.Set(test, false).Length == 0 && !SettingsPacks.IsOn(test), "settings pack switch off");
                try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\CuteOS\CiPackTest", false); } catch { }
            }
        }
        catch (Exception e) { Ok(false, "tools check threw " + e); }
        finally { try { Directory.Delete(tmp, true); } catch { } }
        return bad;
    }
    static void UiTestRun(string f, string a) { System.Diagnostics.ProcessStartInfo i = new System.Diagnostics.ProcessStartInfo(f, a); i.UseShellExecute = false; i.CreateNoWindow = true; using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(i)) p.WaitForExit(); }
}
