// CI only: opens the PUPPYTOOL windows (settings, Discord RPC, tray customization, latency check, the
// menus) on the runner's desktop and prints screenshots as base64 PNG lines, so the look can be checked.
// Compiled with PUPPYTOOL.cs: csc /main:UiTest ... PUPPYTOOL\PUPPYTOOL.cs ci\UiTest.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

static class UiTest
{
    static void Pump(int ms) { DateTime end = DateTime.Now.AddMilliseconds(ms); while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(15); } }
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
    [STAThread]
    static int Main()
    {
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
        }
        catch (Exception e) { Console.WriteLine("FAIL display manager self-check: " + e); fail++; }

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
            TrayHost.S = new TraySettings(); TrayHost.S.MediaOn = true; TrayHost.S.SensorsOn = true;
            using (TrayForm f = new TrayForm()) Snap(f, "tray.png", null);

            using (LatencyForm f = new LatencyForm(null)) Snap(f, "latency.png", null);
            string intelligenceReport = PuppyIntelligence.Scan(null);
            if (String.IsNullOrEmpty(intelligenceReport) || intelligenceReport.IndexOf("CUTETOOL INTELLIGENCE", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("CuteTool Intelligence scan did not return a valid report.");
            using (Hud f = new Hud(null))
            {
                Snap(f, "hud.png", null);
                // every page builds, Back returns, search opens; a few are photographed for review
                string[] ids = new string[] { "perf", "power", "scheduler", "interrupts", "diagnostics", "latency", "intelligence", "hardware", "display", "gpu", "firmware", "audio",
                    "display", "startup", "apps", "uninstaller", "maintenance", "cuteshell", "look", "colours", "wallpaper", "cursors", "sounds", "icons", "picker", "lock", "fonts", "rpc", "cutetool", "tray", "updates" };
                string[] photo = new string[] { "diagnostics", "display", "gpu", "rpc", "cutetool", "hardware", "startup", "cuteshell", "uninstaller", "scheduler", "interrupts", "look", "colours", "fonts", "wallpaper", "cursors", "sounds", "icons", "picker", "lock" };
                foreach (string id in ids)
                {
                    f.LastError = ""; f.Go(id); Pump(450);
                    if (f.LastError.Length > 0) { Console.WriteLine("FAIL page " + f.LastError); fail++; }
                    if (Array.IndexOf(photo, id) >= 0) Shot(new Rectangle(f.Location, f.Size), "shell-" + id + ".png");
                }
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
            ToolStripMenuItem t = new ToolStripMenuItem("PUPPYTOOL 3.34.0 - Auto"); t.Enabled = false; m.Items.Add(t);
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem a = new ToolStripMenuItem("Auto - Low Latency while a game runs"); a.Checked = true; m.Items.Add(a);
            m.Items.Add(new ToolStripMenuItem("Always Low Latency"));
            ToolStripMenuItem sub = new ToolStripMenuItem("Position"); sub.DropDownItems.Add(new ToolStripMenuItem("Next to tray")); m.Items.Add(sub);
            m.Items.Add(new ToolStripSeparator()); m.Items.Add(new ToolStripMenuItem("Exit PUPPYTOOL"));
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
