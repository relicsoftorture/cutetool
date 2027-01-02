// PUPPYTOOL.cs - CuteOS tray tool + HUD (C# 5, built on your PC by Windows' own .NET compiler)
// Left- or right-click the tray icon: HUD (tabs Home / Config / Tools / RPC). HUD > Tools > More...: quick menu.
// Power plan: CuteOS 14700KF profile (P-core min 100%, E-core min 5%); Auto switches on game state.
// Games / mode: C:\ProgramData\PUPPYOS\puppytool.json
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Net;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Per-user, app-only appearance preferences. They do not modify Windows or other CuteOS themes.
static class AtelierPrefs
{
    static readonly string FilePath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CuteOS","atelier-ui.json");
    static readonly Dictionary<string,string> data=Load();
    static Dictionary<string,string> Load(){
        try{if(File.Exists(FilePath))return new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(FilePath))??new Dictionary<string,string>();}catch{}
        return new Dictionary<string,string>();
    }
    public static bool Animations {get{return Get("motion")!="off";}}
    public static bool Ambient {get{return Get("ambient")!="off";}}
    public static string Get(string key){string value;return data.TryGetValue(key,out value)?value:"";}
    public static void Set(string key,string value){
        string previous=Get(key);
        if(String.IsNullOrEmpty(value))data.Remove(key);else data[key]=value;
        string tmp=FilePath+".tmp";
        try{Directory.CreateDirectory(Path.GetDirectoryName(FilePath));File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(data));
            if(File.Exists(FilePath))File.Replace(tmp,FilePath,null);else File.Move(tmp,FilePath);
        }catch{if(previous.Length==0)data.Remove(key);else data[key]=previous;try{File.Delete(tmp);}catch{}throw;}
    }
    public static Color ReadColor(string key,Color fallback){try{string v=Get(key);if(v.Length==7&&v[0]=='#')return ColorTranslator.FromHtml(v);}catch{}return fallback;}
    public static double Contrast(Color a,Color b){double x=Luminance(a),y=Luminance(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}
    static double Luminance(Color c){return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);}
    static double Channel(int c){double v=c/255.0;return v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);}
    public static string Hex(Color c){return "#"+c.R.ToString("X2")+c.G.ToString("X2")+c.B.ToString("X2");}
}

static class Theme
{
    public static Color Bg, Panel, PanelHi, Accent, Accent2, Text, Muted, Low, Desk, Card, Line, CardTop;
    public static readonly Color Good = Color.FromArgb(128,226,170), Warn = Color.FromArgb(244,200,110), Bad = Color.FromArgb(246,128,140);
    public static string Style { get; private set; }
    static Theme()
    {
        string name;
        CuteIni.ReadAll().TryGetValue("cutetool.style", out name);
        SelectStyle(name);
    }
    public static void SelectStyle(string name)
    {
        Style = name == "Cappie" || name == "Phoenix" || name == "Hu Tao" ? name : "Seaside";
        string palette = Style == "Seaside" ? "171923 262939 39334A FFB9CD A9C9EF FFF4F6 C5C3D0 FFB9CD A9C9EF 20222E 484257 2B2C40" :
                         Style == "Cappie" ? "1B1829 2D2840 473754 FF9CD6 C2B6FF FFF6FE C8BFD8 FF9CD6 A2B9FF 242034 51445F 342940" :
                         Style == "Phoenix" ? "141D2C 243247 394A63 F4D48C AFC9ED FFF9ED C4D7EA F4D48C 95C7FF 1C2739 43556D 2A394E" :
                         "211617 352526 503236 FF957F FFCF92 FFF0D9 E8C1B7 FF957F FFCF92 2B1D1F 644047 3B272A";
        Color[] c = Array.ConvertAll(palette.Split(' '), delegate(string hex) { return ColorTranslator.FromHtml("#" + hex); });
        Bg = c[0]; Panel = c[1]; PanelHi = c[2]; Accent = c[3]; Accent2 = c[4]; Text = c[5]; Muted = c[6]; Low = c[7]; Desk = c[8]; Card = c[9]; Line = c[10]; CardTop = c[11];
        Color customBg=AtelierPrefs.ReadColor(Style+".background",Bg);
        if(customBg.GetBrightness()<=.24f&&AtelierPrefs.Contrast(customBg,Accent)>=4.5&&customBg!=Bg){
            Bg=customBg;Card=Shell.Mix(Bg,Text,.045f);CardTop=Shell.Mix(Bg,Text,.09f);Panel=Shell.Mix(Bg,Text,.085f);PanelHi=Shell.Mix(Bg,Accent,.17f);Line=Shell.Mix(Bg,Muted,.27f);
        }
        Color customAccent=AtelierPrefs.ReadColor(Style+".accent",Accent);
        if(AtelierPrefs.Contrast(customAccent,Bg)>=4.5)Accent=customAccent;

    }
    public static Bitmap TrayBitmap(int size, Color tint)
    {
        Bitmap bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        using (SolidBrush brush = new SolidBrush(tint))
        using (SolidBrush ear = new SolidBrush(Color.FromArgb(245, 215, 230)))
        using (Pen power = new Pen(tint.GetBrightness() > .65f ? Color.FromArgb(38, 29, 55) : Color.FromArgb(255, 242, 235), 35f))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 512f, size / 512f);
            using (GraphicsPath body = Round(new RectangleF(62, 155, 388, 305), 100)) g.FillPath(brush, body);
            g.FillPolygon(brush, new PointF[] {new PointF(62,230),new PointF(63,100),new PointF(81,51),new PointF(112,56),new PointF(210,155)});
            g.FillPolygon(brush, new PointF[] {new PointF(450,230),new PointF(449,100),new PointF(431,51),new PointF(400,56),new PointF(302,155)});
            g.FillPolygon(ear, new PointF[] {new PointF(89,138),new PointF(98,82),new PointF(112,86),new PointF(167,139)});
            g.FillPolygon(ear, new PointF[] {new PointF(423,138),new PointF(414,82),new PointF(400,86),new PointF(345,139)});
            power.StartCap = power.EndCap = LineCap.Round;
            g.DrawArc(power, 149, 205, 214, 214, -45, 270);
            g.DrawLine(power, 256, 192, 256, 268);
        }
        return bitmap;
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    public static Icon AppIcon(int size, Color tint)
    {
        using (Bitmap b = TrayBitmap(size, tint)) {
            IntPtr h = b.GetHicon();
            try { using (Icon borrowed = Icon.FromHandle(h)) return (Icon)borrowed.Clone(); }
            finally { DestroyIcon(h); }
        }
    }
    // Resolution-independent replacement for the old raster hero image.
    public static void FillGradient(Graphics g, Rectangle r, float angle)
    {
        if (r.Width < 1 || r.Height < 1) return;
        using (LinearGradientBrush baseBrush = new LinearGradientBrush(r, Bg, PanelHi, angle))
            g.FillRectangle(baseBrush, r);
        using (GraphicsPath glow = new GraphicsPath())
        {
            glow.AddEllipse(r.X + r.Width * .28f, r.Y - r.Height * .72f, r.Width * .82f, r.Height * 1.65f);
            using (PathGradientBrush pb = new PathGradientBrush(glow))
            {
                pb.CenterColor = Color.FromArgb(58, Accent);
                pb.SurroundColors = new Color[] { Color.FromArgb(0, Accent) };
                g.FillPath(pb, glow);
            }
        }
        using (LinearGradientBrush shade = new LinearGradientBrush(r, Color.FromArgb(0, Bg), Color.FromArgb(82, Bg), angle + 90f))
            g.FillRectangle(shade, r);
    }

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        rad = Math.Max(.1f, Math.Min(rad, Math.Min(r.Width, r.Height) / 2f)); float d = rad * 2; GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}

static class Power
{
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
    public const string LowGuid = "77777777-7777-7777-7777-777777777777";
    public const string DeskGuid = "77777777-7777-7777-7777-777777777778";
    public static string Get()
    {
        IntPtr p; if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return "";
        Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid)); LocalFree(p); return g.ToString();
    }
    public static bool Set(string s) { Guid g = new Guid(s); return PowerSetActiveScheme(IntPtr.Zero, ref g) == 0; }
    [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buf, uint size);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDescription(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buf, uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadDescription(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
    // the name you chose for the low-latency plan (3.25.0). The .pow carries an older name, and on some
    // installs the playbook's rename step didn't stick - PUPPYTOOL puts it back at start.
    public const string LowName = "YURI", LowDesc = "";
    const string LegacyLowDesc = "For all the good boys.";
    public static string Name(string s)
    {
        try
        {
            Guid g = new Guid(s); uint n = 0;
            if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref n) != 0 || n == 0) return "";
            byte[] b = new byte[n];
            if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, b, ref n) != 0) return "";
            return Encoding.Unicode.GetString(b, 0, (int)n).TrimEnd('\0');
        }
        catch { return ""; }
    }
    static string Description(string s)
    {
        try
        {
            Guid g = new Guid(s); uint n = 0;
            if (PowerReadDescription(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref n) != 0 || n == 0) return "";
            byte[] b = new byte[n];
            if (PowerReadDescription(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, b, ref n) != 0) return "";
            return Encoding.Unicode.GetString(b, 0, (int)n).TrimEnd('\0');
        }
        catch { return ""; }
    }
    public static void EnsureLowName()
    {
        try
        {
            if (!Exists(LowGuid)) return;
            Guid g = new Guid(LowGuid);
            string cur = Name(LowGuid), desc = Description(LowGuid);
            // One-time migration of the previous CuteOS plan. The description is a version marker;
            // after this succeeds, later launches preserve edits made in the power-plan editor.
            if (desc == LegacyLowDesc)
            {
                bool eMinOk = false, pMinOk = false, schedOk = false, shortSchedOk = false, overUtilOk = false;
                Guid cpu = new Guid("54533251-82be-4824-96c1-47b60b740d00");
                Guid eMin = new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c");
                Guid pMin = new Guid("893dee8e-2bef-41e0-89c6-b55d0929964d");
                Guid sched = new Guid("93b8b6dc-0698-4d1c-9ee4-0644e900c85d");
                Guid shortSched = new Guid("bae08b81-2d5e-4688-ad6a-13243356654b");
                Guid overUtil = new Guid("943c8cb6-6f93-4227-ad87-e9a3feec08d1");
                foreach (PowerCfg.PSub sub in PowerCfg.Read(g))
                {
                    if (sub.Id != cpu) continue;
                    foreach (PowerCfg.PSetting setting in sub.Settings)
                    {
                        if (setting.Id == eMin)
                            eMinOk = PowerCfg.Write(g, setting, true, 5) && PowerCfg.Write(g, setting, false, 5);
                        else if (setting.Id == pMin)
                            pMinOk = PowerCfg.Write(g, setting, true, 100) && PowerCfg.Write(g, setting, false, 100);
                        else if (setting.Id == sched)
                            schedOk = PowerCfg.Write(g, setting, true, 2) && PowerCfg.Write(g, setting, false, 2);
                        else if (setting.Id == shortSched)
                            shortSchedOk = PowerCfg.Write(g, setting, true, 2) && PowerCfg.Write(g, setting, false, 2);
                        else if (setting.Id == overUtil)
                            overUtilOk = PowerCfg.Write(g, setting, true, 5) && PowerCfg.Write(g, setting, false, 5);
                    }
                }
                if (eMinOk && pMinOk && schedOk && shortSchedOk && overUtilOk)
                {
                    byte[] d = Encoding.Unicode.GetBytes(LowDesc + "\0");
                    uint r = PowerWriteDescription(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, d, (uint)d.Length);
                    Log.W("power plan migrated to 14700KF profile (E/P min 5/100%, scheduler 2/2, parking threshold 5): " + r);
                }
                else Log.W("power plan migration incomplete; will retry next launch");
            }
            if (desc != LegacyLowDesc && !String.IsNullOrEmpty(desc))
            {
                byte[] blank = Encoding.Unicode.GetBytes("\0");
                uint result = PowerWriteDescription(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, blank, (uint)blank.Length);
                if (result != 0) Log.W("YURI description reset failed: " + result);
            }
            if (cur != LowName)
            {
                byte[] n = Encoding.Unicode.GetBytes(LowName + "\0");
                uint r = PowerWriteFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, n, (uint)n.Length);
                Log.W("power plan renamed: '" + cur + "' -> '" + LowName + "'" + (r != 0 ? " (failed: " + r + ")" : ""));
            }
        }
        catch (Exception e) { Log.W("power plan profile update: " + e.Message); }
    }
    public static void Rename(Guid g, string name, string desc)
    {
        try
        {
            Guid gg = g;
            byte[] n = Encoding.Unicode.GetBytes((name ?? "") + "\0"), d = Encoding.Unicode.GetBytes((desc ?? "") + "\0");
            PowerWriteFriendlyName(IntPtr.Zero, ref gg, IntPtr.Zero, IntPtr.Zero, n, (uint)n.Length);
            PowerWriteDescription(IntPtr.Zero, ref gg, IntPtr.Zero, IntPtr.Zero, d, (uint)d.Length);
        }
        catch (Exception e) { Log.W("rename plan: " + e.Message); }
    }
    public static bool Exists(string s)
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\" + s))
                return k != null;
        }
        catch { return false; }
    }
}

// Finds games that are not in the list: the foreground program counts as a game if it lives in a
// game library folder (Steam, Epic, Riot, Xbox, GOG, EA, Ubisoft, ...\Games\) or runs fullscreen,
// and is not a known launcher / browser / player. Checked on the foreground window only (cheap).

// Launcher dependency evidence: exact process families, library path, known games, parents and loaded SDK names.
// An unknown custom location is not proof of independence; do not close a launcher when evidence is unavailable.
static class LauncherDependency
{
    static string Norm(string n) { n=(n??"").Trim().ToLowerInvariant(); return n.EndsWith(".exe")?n.Substring(0,n.Length-4):n; }
    public static string Family(string name)
    {
        string n=Norm(name);
        if(n=="steam"||n=="steamwebhelper"||n=="steamservice"||n=="steamerrorreporter"||n=="steamerrorreporter64"||n=="gameoverlayui")return "steam";
        if(n=="epicgameslauncher"||n=="epicwebhelper"||n=="epiconlineservicesuserhelper"||n=="epiconlineservices")return "epic";
        if(n.StartsWith("riotclient")||n=="vgc"||n=="vgtray")return "riot";
        if(n=="ea desktop"||n=="eadesktop"||n=="eabackgroundservice"||n=="ealauncher"||n=="origin"||n=="originwebhelperservice")return "ea";
        if(n=="upc"||n=="uplay"||n=="ubisoftconnect"||n=="ubisoftgamelauncher"||n=="ubisoftgamelauncher64"||n=="upcwebcore")return "ubisoft";
        if(n=="battle.net"||n=="battle.net helper"||n=="agent"||n=="blizzardbrowser")return "blizzard";
        if(n=="galaxyclient"||n=="galaxyclientservice"||n=="galaxycommunication")return "gog";
        if(n=="gamingservices"||n=="gamingservicesnet"||n=="xboxpcapp")return "xbox";
        if(n=="wargaming.net.gamecenter"||n=="wgc"||n=="wgc_api")return "wargaming";
        if(n=="rockstarservice"||n=="launcher"||n=="socialclubhelper"||n=="rockstarlauncher")return "rockstar";
        return "";
    }
    public static HashSet<string> Evidence(string game,string path,IEnumerable<string> parents,IEnumerable<string> modules)
    {
        HashSet<string> result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string g=Norm(game),p=(path??"").ToLowerInvariant().Replace('/','\\');
        if(p.Contains(@"\steamapps\")||g.StartsWith("fpsaimtrainer")||g.StartsWith("kovaak")||g=="cs2"||g=="dota2")result.Add("steam");
        if(p.Contains(@"\epic games\")||g.StartsWith("fortnite"))result.Add("epic");
        if(p.Contains(@"\riot games\")||g.StartsWith("valorant")||g=="league of legends"||g=="leagueclient")result.Add("riot");
        if(p.Contains(@"\ea games\")||p.Contains(@"\electronic arts\"))result.Add("ea");
        if(p.Contains(@"\ubisoft\")||p.Contains(@"\ubisoft game launcher\"))result.Add("ubisoft");
        if(p.Contains(@"\battle.net\")||p.Contains(@"\blizzard\"))result.Add("blizzard");
        if(p.Contains(@"\gog galaxy\")||p.Contains(@"\gog games\"))result.Add("gog");
        if(p.Contains(@"\xboxgames\")||p.Contains(@"\windowsapps\"))result.Add("xbox");
        if(p.Contains(@"\wargaming.net\")||g=="worldoftanks"||g=="worldoftanks64")result.Add("wargaming");
        if(p.Contains(@"\rockstar games\")||g=="gta5"||g=="rdr2")result.Add("rockstar");
        if(parents!=null)foreach(string n in parents){string f=Family(n);if(f.Length>0)result.Add(f);}
        if(modules!=null)foreach(string name in modules)
        {
            string n=Norm(name);
            if(n=="steam_api.dll"||n=="steam_api64.dll"||n=="steamclient.dll"||n=="steamclient64.dll")result.Add("steam");
            if(n.StartsWith("eossdk-")||n=="eosoverlayrenderer-win64-shipping.dll")result.Add("epic");
            if(n=="uplay_r1_loader.dll"||n=="uplay_r1_loader64.dll"||n=="upc_r2_loader64.dll")result.Add("ubisoft");
            if(n=="galaxy.dll"||n=="galaxy64.dll")result.Add("gog");
            if(n=="socialclub.dll"||n=="socialclub64.dll")result.Add("rockstar");
        }
        return result;
    }
    // Roblox desktop is a known standalone client; never require a store simply because its anti-cheat prevents module enumeration.
    public static bool KnownStandalone(string game,string path)
    {
        string p=(path??"").Replace('/','\\').ToLowerInvariant();return Norm(game)=="robloxplayerbeta"&&p.Contains(@"\roblox\versions\");
    }
    public static bool Keep(string app,HashSet<string> evidence,bool uncertain)
    {
        string f=Family(app);return f.Length>0&&(uncertain||evidence.Contains(f));
    }
    public static HashSet<string> Inspect(string game,string path,int pid,out bool uncertain)
    {
        List<string> parents=new List<string>(),modules=new List<string>();uncertain=String.IsNullOrEmpty(path)||pid<=0;
        // Creation-time check prevents following an exited parent's reused PID.
        try
        {
            Dictionary<int,int> ids=new Dictionary<int,int>();
            using(ManagementObjectSearcher q=new ManagementObjectSearcher("SELECT ProcessId,ParentProcessId FROM Win32_Process"))
            using(ManagementObjectCollection rows=q.Get())foreach(ManagementObject row in rows)using(row)ids[Convert.ToInt32(row["ProcessId"])]=Convert.ToInt32(row["ParentProcessId"]);
            int current=pid; for(int i=0;i<8;i++)
            {
                int parent;if(!ids.TryGetValue(current,out parent)||parent<=0||parent==current)break;
                using(Process p=Process.GetProcessById(parent))using(Process child=Process.GetProcessById(current))
                {if(p.StartTime>child.StartTime)break;parents.Add(p.ProcessName);}
                current=parent;
            }
        }catch{}
        HashSet<string> e=Evidence(game,path,parents,null);
        // Never request module access from an anti-cheat protected game. Its store/name/parent evidence still works.
        if(AntiCheat.Of(game).Length==0)
            try {using(Process p=Process.GetProcessById(pid))foreach(ProcessModule m in p.Modules)modules.Add(m.ModuleName);}
            catch{if(e.Count==0)uncertain=true;}
        else if(e.Count==0&&!KnownStandalone(game,path))uncertain=true;
        e.UnionWith(Evidence(game,path,null,modules));return e;
    }
}

static class GameDetect
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int n);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cb; public RECT mon; public RECT work; public uint flags; }

    static readonly string[] Libraries = new string[] { @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\xboxgames\", @"\gog galaxy\games\", @"\gog games\", @"\ea games\", @"\electronic arts\", @"\ubisoft game launcher\games\", @"\battle.net\", @"\games\" };
    static readonly string[] NotGames = new string[] { "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "epiconlineservicesuserhelper", "riotclientservices", "riotclientux", "riotclientuxrender", "riot client", "unrealcefsubprocess", "crashreportclient", "easyanticheat", "easyanticheat_eos", "beservice", "vgtray", "battle.net", "agent", "eadesktop", "upc", "galaxyclient",
        "explorer", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "vlc", "mpc-hc64", "mpc-be64", "potplayermini64", "mpv", "spotify", "discord", "obs64", "applicationframehost", "textinputhost", "searchhost", "startmenuexperiencehost", "shellexperiencehost", "lockapp", "powershell", "cmd", "windowsterminal", "code", "devenv", "notepad", "puppytool", "msiafterburner", "taskmgr", "systemsettings" };

    // never games: CuteOS's own tools, plus the user's "Never a game" list from settings
    public static List<string> UserIgnore = new List<string>();
    static readonly string[] WinRustDirs = { "topbar", "winrust", "rust-explorer", "rs-search", "rust-search", "rtaskmgr", "rust-settings", "rust-shortcuts", "winrust-files", "winrust-disk", "wintools", "wiztree", "photoview", "purge", "debloat", "rs-launcher" };
    public static bool FromWinRust(string path)
    {
        if (String.IsNullOrEmpty(path)) return false;
        foreach (string root in new string[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles"), Path.Combine(Config.Root, "Tools") })
        {
            if (String.IsNullOrEmpty(root)) continue;
            foreach (string dir in WinRustDirs)
                if (path.StartsWith(Path.Combine(root, dir) + @"\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
    public static bool Ignored(string name, string pathLower)
    {
        if (FromWinRust(pathLower)) return true;
        string low = (name ?? "").ToLowerInvariant();
        if (low.Contains("puppytool") || low.Contains("cutetool") || low.Contains("cuteshell")) return true;
        foreach (string u in UserIgnore) if (string.Equals(u, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public static int ForegroundPid() { uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return (int)pid; }
    public static string PathOf(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, (uint)pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        try { System.Text.StringBuilder sb = new System.Text.StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : ""; }
        finally { CloseHandle(h); }
    }
    static bool Fullscreen(IntPtr w)
    {
        if (IsZoomed(w)) return false;
        System.Text.StringBuilder sb = new System.Text.StringBuilder(64); GetClassName(w, sb, 64);
        string c = sb.ToString(); if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return false;
        RECT r; MONITORINFO mi = new MONITORINFO(); mi.cb = Marshal.SizeOf(typeof(MONITORINFO));
        return GetWindowRect(w, out r) && GetMonitorInfo(MonitorFromWindow(w, 2), ref mi) && r.L <= mi.mon.L && r.T <= mi.mon.T && r.R >= mi.mon.R && r.B >= mi.mon.B;
    }
    // returns "name|pid" of a detected game, or ""
    public static string Detect()
    {
        IntPtr w = GetForegroundWindow(); if (w == IntPtr.Zero) return "";
        uint pid; GetWindowThreadProcessId(w, out pid); if (pid == 0) return "";
        string path = PathOf((int)pid); if (path.Length == 0) return "";
        string name = Path.GetFileNameWithoutExtension(path), low = name.ToLowerInvariant(), lp = path.ToLowerInvariant();
        if (Array.IndexOf(NotGames, low) >= 0 || low.StartsWith("easyanticheat") || low.StartsWith("riotclient") || lp.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant()) || Ignored(name, lp)) return "";
        bool lib = false; foreach (string l in Libraries) if (lp.Contains(l)) { lib = true; break; }
        if (lib || Fullscreen(w)) return name + "|" + pid;
        return "";
    }
}

class Config
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PUPPYOS");
    public static readonly string FilePath = Path.Combine(Root, "puppytool.json");
    public string Mode = "LowLatency";
    public List<string> Games = new List<string>(new string[] { "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping", "javaw" });
    public int SwitchBack = 30;
    public bool CloseApps = false;
    public bool ReopenApps = false;
    public List<string> CloseList = new List<string>(new string[] { "EpicGamesLauncher", "EpicWebHelper", "steam", "steamwebhelper" });
    public bool MatchReport = false;
    public bool ThreadBoost = true;
    public bool DiscordInBoost = true;   // part of Thread boost: Discord's input thread is paused at all times while Thread boost is on (see PUPPYTOOL-DiscordInput.cs)
    public int DiscordMode { get { return ThreadBoost && DiscordInBoost ? 2 : 0; } }   // engine mode: 0 off, 2 always
    public List<string> HighGames = new List<string>();
    public List<string> NotGames = new List<string>();     // "Never a game": auto-detect skips these
    public bool TimerOn = false; public bool TimerTested = false; public int TimerRes = 0;
    public bool FocusBoost = true, AvoidPins = false, WakeupBoost = false;
    public List<string> PerformanceGames = new List<string>();
    public List<string> BoostExclusions = new List<string>();
    public int BoostMode = SchedMode.Adaptive; public bool BoostAntiCheat = false, ReserveCore0 = false;   // ThreadBoost 2.0 (Tune > ThreadBoost)
    public bool Core0Owned = false;   // PUPPYTOOL set the core-0 reservation (so it may remove it again)
    public bool MusicEq = true;       // Equalizer APO music preset, active at all times (desktop and games); only if Equalizer APO is installed   // 100-ns units, 0 = no gain found   // games PUPPYTOOL gave High priority (IFEO), removed when Thread boost is switched off
    public string TrinityDir = "";    // PUPPYTRINITY folder when it isn't the default (%LOCALAPPDATA%\Programs\PUPPYTRINITY)
    public bool GhAsked = false;      // GitHub token window shown once after install
    public DateTime Stamp = DateTime.MinValue;
    static List<string> Names(object o)
    {
        List<string> l = new List<string>();
        ArrayList a = o as ArrayList; if (a == null) return l;
        foreach (object x in a) if (x != null && x.ToString().Trim().Length > 0) l.Add(x.ToString().Trim().Replace(".exe", ""));
        return l;
    }
    static bool Flag(Dictionary<string, object> d, string k, bool def) { return d.ContainsKey(k) && d[k] != null ? Convert.ToBoolean(d[k]) : def; }

    public static Config Load()
    {
        Config c = new Config();
        try
        {
            if (!File.Exists(FilePath)) return c;
            c.Stamp = File.GetLastWriteTimeUtc(FilePath);
            Dictionary<string, object> d = Read(FilePath);
            if (d == null) { d = Read(FilePath + ".bak"); if (d != null) Log.W("config: puppytool.json was unreadable - loaded the last good copy (puppytool.json.bak)"); else return c; }
            if (d.ContainsKey("mode") && d["mode"] != null) c.Mode = d["mode"].ToString();
            if (d.ContainsKey("switchBackSeconds") && d["switchBackSeconds"] != null) c.SwitchBack = Convert.ToInt32(d["switchBackSeconds"]);
            if (d.ContainsKey("games") && d["games"] is ArrayList) c.Games = Names(d["games"]);
            if (d.ContainsKey("closeList") && d["closeList"] is ArrayList) c.CloseList = Names(d["closeList"]);
            c.CloseApps = Flag(d, "closeApps", false); c.ReopenApps = Flag(d, "reopenApps", false); c.MatchReport = Flag(d, "matchReport", false); c.ThreadBoost = Flag(d, "threadBoost", true);
            c.DiscordInBoost = Flag(d, "discordInBoost", true);
            if (d.ContainsKey("highGames") && d["highGames"] is ArrayList) c.HighGames = Names(d["highGames"]);
            if (d.ContainsKey("notGames") && d["notGames"] is ArrayList) c.NotGames = Names(d["notGames"]);
            c.TimerOn = Flag(d, "timerOn", false); c.TimerTested = Flag(d, "timerTested", false); c.Core0Owned = Flag(d, "core0Owned", false);
            c.BoostAntiCheat = Flag(d, "boostAntiCheat", false); c.ReserveCore0 = Flag(d, "reserveCore0", c.Core0Owned);   // an existing core-0 reservation is kept
            c.FocusBoost = Flag(d, "focusBoost", true); c.AvoidPins = Flag(d, "avoidPins", false); c.WakeupBoost=Flag(d,"wakeupBoost",false);
            if (d.ContainsKey("performanceGames")) c.PerformanceGames = Names(d["performanceGames"]);
            if (d.ContainsKey("boostExclusions")) c.BoostExclusions = Names(d["boostExclusions"]);
            try { if (d.ContainsKey("boostMode")) c.BoostMode = Math.Max(0, Math.Min(3, Convert.ToInt32(d["boostMode"]))); } catch { }
            c.MusicEq = Flag(d, "musicEq", true); c.GhAsked = Flag(d, "ghAsked", false);
            if (d.ContainsKey("trinityDir") && d["trinityDir"] != null) c.TrinityDir = d["trinityDir"].ToString();
            if (d.ContainsKey("timerRes") && d["timerRes"] != null) c.TimerRes = Convert.ToInt32(d["timerRes"]);
        }
        catch { }
        return c;
    }
    // a key only the scripts use (e.g. windowsPin); "" when missing
    public static string Extra(string key)
    {
        Dictionary<string, object> d = Read(FilePath);
        object v; return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
    }
    static Dictionary<string, object> Read(string f)
    {
        try { return File.Exists(f) ? new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f).TrimStart('\uFEFF')) : null; } catch { return null; }
    }
    // 3.40.49: writes CuteTool's keys INTO the existing file (keys written by the scripts or a newer version - e.g.
    // windowsPin - survive), through a temp file that must parse before it replaces the real one; the previous file
    // stays as puppytool.json.bak for Load() to fall back on.
    public void Save()
    {
        try
        {
            Dictionary<string, object> d = Read(FilePath);
            bool damaged = d == null && File.Exists(FilePath);   // keep the good .bak instead of rotating a damaged file into it
            if (d == null) d = Read(FilePath + ".bak") ?? new Dictionary<string, object>();
            d["mode"] = Mode; d["games"] = Games; d["switchBackSeconds"] = SwitchBack;
            d["focusBoost"] = FocusBoost; d["avoidPins"] = AvoidPins; d["wakeupBoost"]=WakeupBoost; d["performanceGames"] = PerformanceGames; d["boostExclusions"] = BoostExclusions;
            d["closeApps"] = CloseApps; d["closeList"] = CloseList; d["reopenApps"] = ReopenApps; d["matchReport"] = MatchReport; d["threadBoost"] = ThreadBoost; d["boostMode"] = BoostMode; d["boostAntiCheat"] = BoostAntiCheat; d["reserveCore0"] = ReserveCore0; d["discordInBoost"] = DiscordInBoost; d["highGames"] = HighGames; d["notGames"] = NotGames; d["timerOn"] = TimerOn; d["timerTested"] = TimerTested; d["timerRes"] = TimerRes; d["core0Owned"] = Core0Owned;  d["musicEq"] = MusicEq;
            d["trinityDir"] = TrinityDir; d["ghAsked"] = GhAsked;
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(d));
            if (Read(tmp) == null) throw new Exception("serialized config doesn't parse");
            if (damaged) { File.Copy(FilePath, FilePath + ".damaged", true); File.Delete(FilePath); }
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak"); else File.Move(tmp, FilePath);
            Stamp = File.GetLastWriteTimeUtc(FilePath);
        }
        catch { }
    }
    public static string CleanSummary()
    {
        try
        {
            string f = Path.Combine(Root, "puppytool-clean.json");
            if (!File.Exists(f)) return "Cleaner: not run yet";
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f).TrimStart('\uFEFF'));
            return "Last clean: " + d["last"] + "  \u2022  " + d["freedMB"] + " MB freed";
        }
        catch { return "Cleaner: -"; }
    }
    public static string LastMatch = "", LastFps = "";
}

static class Log
{
    public static void W(string m)
    {
        try { File.AppendAllText(Path.Combine(Config.Root, "puppytool.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + Environment.NewLine); } catch { }
    }
}

// A single console-free runner for UI-triggered PowerShell work. The native
// process is already elevated; never invoke RunAs or a visible console here.
static class ScriptRunner
{
    internal sealed class Result { public int Code=-1; public string File="",Error=""; }
    internal static ProcessStartInfo Info(string script,string args)
    {
        string exe=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        return new ProcessStartInfo(exe,"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \""+script+"\" "+args){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(script)};
    }
    internal static string ActionLogFolder(){string personal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"CuteOS Manual");string shared=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),"CuteOS Manual");return Path.Combine(Directory.Exists(personal)||!Directory.Exists(shared)?personal:shared,"logs");}
    static string LogPath(string script)
    {
        string dir=ActionLogFolder();
        string name=DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Path.GetFileNameWithoutExtension(script)+"-"+Guid.NewGuid().ToString("N").Substring(0,8)+".log";
        try{Directory.CreateDirectory(dir);return Path.Combine(dir,name);}
        catch{dir=Path.Combine(Config.Root,"logs");Directory.CreateDirectory(dir);return Path.Combine(dir,name);}
    }
    public static Result Run(string script,string args)
    {
        Result r=new Result();
        try{
            r.File=LogPath(script);
            using(StreamWriter log=new StreamWriter(r.File,false,new UTF8Encoding(false))){
                log.AutoFlush=true;object gate=new object();
                log.WriteLine(DateTime.Now.ToString("o")+"  "+Path.GetFileName(script)+" "+args);
                try{
                    if(!File.Exists(script))throw new FileNotFoundException("Script is missing.",script);
                    using(Process p=new Process()){
                        p.StartInfo=Info(script,args);
                        p.StartInfo.EnvironmentVariables["CUTETOOL_BACKGROUND"]="1";p.StartInfo.EnvironmentVariables["CUTETOOL_ACTION_LOG"]=r.File;
                        p.OutputDataReceived+=delegate(object o,DataReceivedEventArgs e){if(e.Data!=null)lock(gate)log.WriteLine(e.Data);};
                        p.ErrorDataReceived+=delegate(object o,DataReceivedEventArgs e){if(e.Data!=null)lock(gate){log.WriteLine("STDERR: "+e.Data);r.Error=e.Data;}};
                        if(!p.Start())throw new InvalidOperationException("PowerShell did not start.");
                        p.BeginOutputReadLine();p.BeginErrorReadLine();
                        p.WaitForExit();r.Code=p.ExitCode;
                    }
                }catch(Exception ex){r.Error=ex.Message;log.WriteLine("ERROR: "+ex.Message);}
                log.WriteLine(DateTime.Now.ToString("o")+"  "+(r.Code==0?"SUCCESS":"ERROR")+"  Exit code: "+r.Code);
            }
        }catch(Exception ex){r.Error=ex.Message;Log.W("Script log failure: "+ex.Message);r.Code=-1;}
        Log.W(Path.GetFileName(script)+" exit "+r.Code+" log: "+r.File);return r;
    }
}

// ---------------------------------------------------------------- HUD controls
// 3.30.0: cleaner HUD - tabs Home / Config / Tools / RPC, switches for on/off settings, puppy theme
class VButton : Control
{
    public bool Selected; public string Sub = ""; public Color Dot = Color.Empty;
    public bool Toggle, Tab, Primary, Compact;
    bool hover, down, on; float hot, togglePos; int hoverSerial, toggleSerial;
    public bool On { get { return on; } set {
        if (on == value) return; on = value;
        float start = togglePos, end = on ? 1f : 0f; int serial = ++toggleSerial;
        Motion.Run(Visible && IsHandleCreated && Toggle ? 135 : 0, delegate(float t) {
            if (IsDisposed || serial != toggleSerial) return; togglePos = start + (end-start)*t; Invalidate();
        }, null);
    } }
    public VButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent; Cursor = Cursors.Hand; TabStop = true; AccessibleRole = AccessibleRole.PushButton;
    }
    void HoverTo(bool value) {
        hover = value; float from = hot, to = value ? 1f : 0f; int serial = ++hoverSerial;
        Motion.Run(Visible ? 130 : 0, delegate(float t) { if (!IsDisposed && serial==hoverSerial) { hot=from+(to-from)*t; Invalidate(); } }, null);
    }
    protected override void OnMouseEnter(EventArgs e) { HoverTo(true); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { down=false; HoverTo(false); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if(e.Button==MouseButtons.Left){down=true; Focus(); Invalidate();} base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down=false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { down=false; base.OnLostFocus(e); Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter){down=true;Invalidate();e.Handled=true;} base.OnKeyDown(e); }
    protected override void OnKeyUp(KeyEventArgs e) { if(down&&(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter)){down=false;Invalidate();if(Enabled)OnClick(EventArgs.Empty);e.Handled=true;} base.OnKeyUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { AccessibleName=Text; Invalidate(); base.OnTextChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<6||Height<6)return;
        Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=TextRenderingHint.ClearTypeGridFit;
        float k=Ui.K(g), inset=down?2*k:1*k;
        RectangleF r=new RectangleF(inset,inset,Width-2*inset,Height-2*inset);
        bool active=Primary||Selected&&!Tab;
        Color surface=active&&Enabled?Shell.Mix(Theme.Accent,Theme.Text,hot*.12f):Shell.Mix(Theme.Panel,Theme.PanelHi,down?1f:hot);
        if(!Enabled)surface=Shell.Mix(Theme.Card,Theme.Panel,.3f);
        if(Tab&&!Selected&&hot<.01f)surface=Theme.Card;
        using(GraphicsPath path=Theme.Round(r,Math.Min(4*k,r.Height/2f)))
        using(LinearGradientBrush brush=new LinearGradientBrush(r,Shell.Mix(surface,Theme.Text,active?.05f:.018f),surface,90f))
        {
            g.FillPath(brush,path);
            Color line=Focused?Theme.Accent:active?Shell.Mix(Theme.Accent,Theme.Text,.3f):Shell.Mix(Theme.Line,Theme.Accent,hot*.65f);
            using(Pen pen=new Pen(line,Focused?1.6f:1f))g.DrawPath(pen,path);
        }
        Color ink=active&&Enabled?Theme.Bg:Enabled?Theme.Text:Theme.Muted;
        Color subInk=active&&Enabled?Theme.Card:Theme.Muted;
        float x=(Compact||Primary||Tab?4:12)*k,right=Toggle?48*k:(Compact||Primary||Tab?4:9)*k;
        if(Dot!=Color.Empty){using(SolidBrush dot=new SolidBrush(Dot))g.FillEllipse(dot,x,Height/2f-4*k,8*k,8*k);x+=14*k;}
        using(StringFormat sf=new StringFormat(StringFormatFlags.NoWrap))
        using(Font f=Ui.Semi(9.5f))using(Font small=Ui.Reg(8f))
        using(SolidBrush tb=new SolidBrush(ink))using(SolidBrush sb=new SolidBrush(subInk))
        {
            sf.Trimming=StringTrimming.EllipsisCharacter;sf.LineAlignment=StringAlignment.Center;
            if(Compact||Primary||Tab)sf.Alignment=StringAlignment.Center;
            float ww=Math.Max(1f,Width-x-right);
            if(!Compact&&!Primary&&!Tab&&Sub.Length>0&&Height>=30*k){
                g.DrawString(Text,f,tb,new RectangleF(x,2*k,ww,Height/2f),sf);
                g.DrawString(Sub,small,sb,new RectangleF(x,Height/2f-2*k,ww,Height/2f),sf);
            }else g.DrawString(Text,f,tb,new RectangleF(x,0,ww,Height),sf);
        }
        if(Toggle&&Width>50*k){
            float w=33*k,h=18*k;RectangleF tr=new RectangleF(Width-w-12*k,(Height-h)/2,w,h);
            using(GraphicsPath tp=Theme.Round(tr,h/2))using(SolidBrush track=new SolidBrush(Shell.Mix(Theme.Bg,Theme.Accent2,togglePos)))g.FillPath(track,tp);
            float knob=12*k;using(SolidBrush kb=new SolidBrush(Shell.Mix(Theme.Muted,Theme.Bg,togglePos)))g.FillEllipse(kb,tr.X+3*k+(w-knob-6*k)*togglePos,tr.Y+3*k,knob,knob);
        }
    }
}

// section title with the CuteTool blob mark and a hairline
class SectionTitle : Control
{
    public SectionTitle(string t, int x, int y, int w)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Text = t; Location = new Point(x, y); Size = new Size(w, 18);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float u = Height / 18f;
        using (Font f = new Font("Segoe UI Semibold", 7.5f)) using (SolidBrush b = new SolidBrush(Theme.Accent2))
        {
            g.DrawString(Text, f, b, 0, 2 * u);
            float w = g.MeasureString(Text, f).Width + 6 * u;
            using (Pen p = new Pen(Theme.Line, 1f)) g.DrawLine(p, w, Height / 2f + 1, Width - 2, Height / 2f + 1);
        }
    }
}

// status card on Home
// what Discord will show (roughly) - updated every 2 s
class RpcPreview : Control
{
    public string Details = "", State = "", Status = ""; public DateTime Start = DateTime.MinValue; public int Type; public bool Shown;
    public RpcPreview() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true); BackColor = Color.Transparent; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float u = Height / 132f;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath p = Theme.Round(r, 12 * u))
        {
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        string head = Type == 2 ? "LISTENING TO" : Type == 3 ? "WATCHING" : Type == 5 ? "COMPETING IN" : "PLAYING";
        using (Font hf = new Font("Segoe UI Semibold", 7.5f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(Shown ? head : "NOTHING SHOWN", hf, mb, 14 * u, 10 * u);
        float x = 14 * u, w = Width - x - 12 * u;
        StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font tf = new Font("Segoe UI Semibold", 10f)) using (Font f = new Font("Segoe UI", 8.5f))
        using (SolidBrush tb = new SolidBrush(Theme.Text)) using (SolidBrush mb = new SolidBrush(Theme.Muted))
        {
            g.DrawString("CuteOS", tf, tb, new RectangleF(x, 34 * u, w, 20 * u), sf);
            if (!Shown) { g.DrawString(Status, f, mb, new RectangleF(x, 56 * u, w, 50 * u)); return; }
            g.DrawString(Details, f, tb, new RectangleF(x, 56 * u, w, 18 * u), sf);
            g.DrawString(State, f, tb, new RectangleF(x, 74 * u, w, 18 * u), sf);
            if (Start != DateTime.MinValue)
            {
                TimeSpan t = DateTime.Now - Start; if (t.TotalSeconds < 0) t = TimeSpan.Zero;
                string el = (t.TotalHours >= 1 ? ((int)t.TotalHours).ToString() + ":" + t.Minutes.ToString("00") : t.Minutes.ToString()) + ":" + t.Seconds.ToString("00") + " elapsed";
                g.DrawString(el, f, mb, new RectangleF(x, 92 * u, w, 18 * u), sf);
            }
        }
    }
}

// ---------------------------------------------------------------- UI kit (3.34.0): PUPPYTOOL-styled windows, inputs, switches, menus
interface IWheelOwner { bool WantsWheel(int delta); }   // a control that scrolls itself: the page behind it must leave the mouse wheel alone while it can still move
static class Ui
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> darkDone = new System.Runtime.CompilerServices.ConditionalWeakTable<Control, object>();
    // Native scrollbars (lists, tables, text boxes, scrolling panels) are white by default. This gives them Windows' dark scrollbar theme, for every
    // control already there and every control added later. A no-op where the theme is not available.
    public static void Darken(Control root)
    {
        try { DarkenCore(root); } catch { }   // theming is cosmetic: it must never be able to take a page down
    }
    static void DarkenCore(Control root)
    {
        if (root == null) return;
        object seen; if (darkDone.TryGetValue(root, out seen)) return; darkDone.Add(root, "x");
        // Never the pages and tool bodies themselves (SmoothScrollPanel and everything built on it): they hide the native bars on purpose and
        // draw their own scrolling, and re-theming them is what broke scrolling (and Hardware) in 3.46.0.
        bool native = root is ListBox || root is ListView || root is TreeView || root is TextBoxBase || root is DataGridView;
        if (native)
        {
            if (root.IsHandleCreated) ApplyDark(root);
            root.HandleCreated += delegate { ApplyDark(root); };
        }
        foreach (Control c in root.Controls) DarkenCore(c);
        root.ControlAdded += delegate(object s, ControlEventArgs e) { Darken(e.Control); };
    }
    static void ApplyDark(Control c) { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
    // card titles are written in capitals in the code; show them in plain sentence case, keeping known acronyms
    static readonly string[] acro = new string[] { "CRU", "EDID", "GPU", "NVIDIA", "BIOS", "DPC", "ISR", "MSI", "RPC", "CPU", "HDR", "DNS", "USB", "PCI", "DPI", "RAM", "NVMe", "SSD", "IPv4", "IPv6", "DWM", "UI", "OS", "PC", "GitHub", "Discord", "Windows", "CuteTool", "CuteShell", "CuteOS", "Hz", "AC", "DC" };
    public static string Nice(string t)
    {
        if (string.IsNullOrEmpty(t) || t != t.ToUpperInvariant()) return t;
        string[] w = t.ToLowerInvariant().Split(' ');
        for (int i = 0; i < w.Length; i++)
        {
            foreach (string a in acro) if (string.Equals(w[i].Trim('(', ')', ',', ':'), a, StringComparison.OrdinalIgnoreCase)) { w[i] = w[i].ToLowerInvariant().Replace(a.ToLowerInvariant(), a); break; }
        }
        string r = string.Join(" ", w); return r.Length > 0 ? char.ToUpperInvariant(r[0]) + r.Substring(1) : r;
    }
    // does this control scroll itself in the direction of this wheel turn?
    [StructLayout(LayoutKind.Sequential)] struct SCROLLINFO { public uint cbSize, fMask; public int nMin, nMax; public uint nPage; public int nPos, nTrackPos; }
    [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si);
    public static bool OwnsWheel(Control c, int delta)
    {
        try
        {
            IWheelOwner w = c as IWheelOwner; if (w != null) return w.WantsWheel(delta);
            if (!(c is ListBox || c is ListView || c is TreeView || c is TextBoxBase) || !c.IsHandleCreated) return false;
            // only a control whose own vertical scrollbar can still move in this direction keeps the wheel
            SCROLLINFO si = new SCROLLINFO(); si.cbSize = (uint)Marshal.SizeOf(typeof(SCROLLINFO)); si.fMask = 0x17;   // SIF_RANGE | SIF_PAGE | SIF_POS
            if (!GetScrollInfo(c.Handle, 1, ref si)) return false;
            if (si.nMax - si.nMin + 1 <= (int)si.nPage) return false;
            return delta > 0 ? si.nPos > si.nMin : si.nPos < si.nMax - (int)si.nPage + 1;
        }
        catch { return false; }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    // Windows 11: rounded corners (2 = round, 3 = small round) and a violet window border. False on Windows 10.
    public static bool Round(IntPtr h, bool small)
    {
        try
        {
            int v = small ? 3 : 2;
            if (DwmSetWindowAttribute(h, 33, ref v, 4) != 0) return false;
            int c = (Theme.Accent.B << 16) | (Theme.Accent.G << 8) | Theme.Accent.R;   // COLORREF
            DwmSetWindowAttribute(h, 34, ref c, 4);
            return true;
        }
        catch { return false; }
    }
    public static void DarkScroll(Control c)
    {
        try
        {
            if (c == null || !c.IsHandleCreated) return;
            SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            SetWindowTheme(c.Handle, "DarkMode_ItemsView", null);
            c.Invalidate();
        }
        catch { }
    }
    public static Font Semi(float pt) { return new Font("Segoe UI Semibold", pt); }
    public static Font Reg(float pt) { return new Font("Segoe UI", pt); }
    public static float K(Graphics g) { return Math.Max(1f, g.DpiX / 96f); }
    public static Label Text(Control parent, string t, int x, int y, Color c, float pt, bool semi)
    {
        Label l = new Label(); l.Text = t; l.Location = new Point(x, y); l.AutoSize = true; l.ForeColor = c; l.BackColor = Color.Transparent;
        l.Font = semi ? Semi(pt) : Reg(pt); parent.Controls.Add(l); return l;
    }
    public static Label Wrap(Control parent, string t, int x, int y, int w, int h, Color c, float pt)
    {
        Label l = new Label(); l.Text = t; l.Location = new Point(x, y); l.AutoSize = false; l.Size = new Size(w, h); l.ForeColor = c; l.BackColor = Color.Transparent;
        l.Font = Reg(pt); parent.Controls.Add(l); return l;
    }
    public static VButton Button(Control parent, string t, int x, int y, int w, int h, bool primary, EventHandler click)
    {
        VButton b = new VButton(); b.Text = t; b.Location = new Point(x, y); b.Size = new Size(w, h); b.Primary = primary; b.Compact = true;
        if (click != null) b.Click += click; parent.Controls.Add(b); return b;
    }
    // menus: rounded dark list, pink-violet hover pill, gradient check boxes (tray icon, sensor bar)
    public static void StyleMenu(ToolStripDropDown m)
    {
        m.Renderer = new PawMenu(); m.Font = new Font("Consolas",10f,FontStyle.Bold); m.BackColor = Theme.Card; m.Padding = new Padding(3, 5, 3, 5);
        m.HandleCreated += delegate { Round(m.Handle, true); };
        if (m.IsHandleCreated) Round(m.Handle, true);
        foreach (ToolStripItem it in m.Items)
        {
            it.ForeColor = Theme.Text;
            ToolStripMenuItem mi = it as ToolStripMenuItem;
            if (mi == null) continue;
            mi.Padding = new Padding(2, 4, 2, 4);
            if (mi.DropDownItems.Count > 0) StyleMenu(mi.DropDown);
        }
    }
}

class PawMenu : ToolStripRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using (SolidBrush b = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(b, e.AffectedBounds);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        // Windows 11 draws the rounded violet border itself (Ui.Round); this is the Windows 10 look
        using (Pen p = new Pen(Theme.Accent, 2f)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2);
        using (GraphicsPath p = Theme.Round(r, 7))
        {
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width + 1, r.Height), Theme.PanelHi, Theme.Panel, 0f)) g.FillPath(lb, p);
            using (Pen pen = new Pen(Color.FromArgb(120, Theme.Low), 1f)) g.DrawPath(pen, p);
        }
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? Color.FromArgb(150, Theme.Muted) : e.Item.Selected ? Color.White : Theme.Text;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = e.ImageRectangle; float s = Math.Min(r.Width, r.Height) - 2;
        RectangleF b = new RectangleF(r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2, s, s);
        using (GraphicsPath p = Theme.Round(b, s * 0.3f)) using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(b.X, b.Y, b.Width + 1, b.Height + 1), Theme.Low, Theme.Accent, 45f)) g.FillPath(lb, p);
        using (Pen pen = new Pen(Color.White, Math.Max(1.6f, s / 9f)))
        {
            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
            g.DrawLines(pen, new PointF[] { new PointF(b.X + b.Width * 0.25f, b.Y + b.Height * 0.52f), new PointF(b.X + b.Width * 0.43f, b.Y + b.Height * 0.7f), new PointF(b.X + b.Width * 0.76f, b.Y + b.Height * 0.32f) });
        }
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using (Pen p = new Pen(Theme.Line, 1f)) e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = e.Item != null && e.Item.Selected ? Color.White : Theme.Accent2; base.OnRenderArrow(e); }
}

// borderless CuteTool window: blob + title + subtitle header, close (and minimise) button, drag by the header,
// gradient top edge, rounded corners on Windows 11. Content starts at y = HeadH (96-dpi layout, Finish() scales it).
class PWindow : Form
{
    public const int HeadH = 72;
    readonly string title, sub; readonly bool canMin; bool dwmRound;
    [ThreadStatic] static bool embedding;
    public static PWindow CreateEmbedded(Func<PWindow> make) { bool prev=embedding; embedding=true; try{return make();}finally{embedding=prev;} }
    int hoverBtn = 0;   // 1 close, 2 minimise
    public PWindow(string title, string sub, int w, int h, bool minimise)
    {
        this.title = title; this.sub = sub; canMin = minimise;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen; ShowInTaskbar = !embedding; if(embedding){Embedded=true;TopLevel=false;} KeyPreview = true;
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Ui.Reg(9f); ClientSize = new Size(w, h); Text = "CUTETOOL - " + title;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        try { Icon = Theme.AppIcon(64, Theme.Accent); } catch { }
    }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; if (canMin) cp.Style |= 0x00020000; return cp; }   // WS_MINIMIZEBOX: taskbar click minimises
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (!Embedded) dwmRound = Ui.Round(Handle, false); }
    // One-window mode (3.42): the CuteTool window hosts this form as a page. The title bar is scrolled out of view,
    // Close / Escape tell the host to go back, and Complete() replaces DialogResult for forms that used ShowDialog.
    public bool Embedded; public DialogResult Result = DialogResult.None; public event EventHandler Completed;
    public int ChromeHeight { get { return (int)(HeadH * Dpi); } }
    Size design;   // unscaled client size captured before the form is embedded
    float embeddedScale = 1f; // horizontal fit factor; keeps labels readable while preventing right-edge clipping
    public float EmbeddedScale { get { return embeddedScale; } }
    public Size DesignContent { get { return new Size(design.Width, Math.Max(100, design.Height - ChromeHeight)); } }
    public void EmbedInto(Control host)
    {
        design = ClientSize;
        TopMost = false;   // an embedded page is a child window: a TopMost flag left from its own constructor stole the focus from the HUD while it was opening
        Embedded = true; TopLevel = false; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        host.Controls.Add(this); Fit(host); Visible = true;
    }
    public void Fit(Control host)
    {
        if (host == null || design.Width <= 0) return;
        int off = ChromeHeight, hw = Math.Max(1, host.ClientSize.Width);
        // Embedded pages used to retain their design width even when the HUD was capped by the monitor's
        // working area. WinForms then clipped the entire right-hand side. Scale the page horizontally as
        // one unit when it cannot fit; this applies to every embedded tool, not just Power Plans.
        float target = Math.Min(1f, hw / (float)design.Width);
        SuspendLayout();
        if (Math.Abs(target - embeddedScale) > 0.001f)
        {
            Scale(new SizeF(target / embeddedScale, 1f));
            embeddedScale = target;
        }
        int fw = Math.Min(hw, Math.Max(1, (int)Math.Round(design.Width * embeddedScale)));
        int fh = Math.Max(design.Height, host.ClientSize.Height + off);
        Rectangle want = new Rectangle(Math.Max(0, (hw - fw) / 2), -off, fw, fh);
        if (Bounds != want) SetBounds(want.X, want.Y, want.Width, want.Height);   // no relayout when nothing changed
        ResumeLayout(false);
    }
    public void Complete(DialogResult r) { if (Embedded) { Result = r; Close(); } else DialogResult = r; }
    protected override void OnFormClosed(FormClosedEventArgs e) { base.OnFormClosed(e); if (Embedded && Completed != null) Completed(this, EventArgs.Empty); }
    // call at the end of the constructor: the layout is in 96-dpi pixels, fonts already scale
    protected void Finish() { Ui.Darken(this); float k = 1f; using (Graphics g = CreateGraphics()) k = g.DpiX / 96f; if (k > 1.01f) Scale(new SizeF(k, k)); }
    float dpi = 0; protected float Dpi { get { if (dpi == 0) using (Graphics g = CreateGraphics()) dpi = Math.Max(1f, g.DpiX / 96f); return dpi; } }
    Rectangle CloseRect { get { float k = Dpi; int s = (int)(30 * k); return new Rectangle(ClientSize.Width - s - (int)(16 * k), (int)(18 * k), s, s); } }
    Rectangle MinRect { get { Rectangle c = CloseRect; return new Rectangle(c.X - c.Width - (int)(4 * Dpi), c.Y, c.Width, c.Height); } }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float k = Dpi; int W = ClientSize.Width, H = ClientSize.Height;
        // restrained lavender glow behind the mark; keep window chrome neutral
        using (GraphicsPath gp = new GraphicsPath())
        {
            gp.AddEllipse(-70 * k, -90 * k, 280 * k, 200 * k);
            using (PathGradientBrush pb = new PathGradientBrush(gp)) { pb.CenterColor = Color.FromArgb(7, Theme.Low); pb.SurroundColors = new Color[] { Color.FromArgb(0, Theme.Low) }; g.FillPath(pb, gp); }
        }
        using (SolidBrush top = new SolidBrush(Theme.Line)) g.FillRectangle(top, 0, 0, W, Math.Max(1, 1 * k));
        using (Font f = Ui.Semi(14f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString(title, f, b, 20 * k, 12 * k);
        using (Font f = Ui.Reg(8.5f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(sub, f, b, 22 * k, 41 * k);
        using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(20 * k, 0, W - 40 * k + 1, 2), Color.FromArgb(70, Theme.Accent), Color.FromArgb(0, Theme.Accent), 0f))
        using (Pen p = new Pen(Theme.Line, 1f)) g.DrawLine(p, 20 * k, (HeadH - 4) * k, W - 20 * k, (HeadH - 4) * k);
        DrawBtn(g, CloseRect, hoverBtn == 1, true);
        if (canMin) DrawBtn(g, MinRect, hoverBtn == 2, false);
        if (!dwmRound) using (Pen p = new Pen(Color.FromArgb(70, Theme.Accent), 1f)) g.DrawRectangle(p, 0, 0, W - 1, H - 1);
    }
    void DrawBtn(Graphics g, Rectangle r, bool hot, bool close)
    {
        if (hot) using (GraphicsPath p = Theme.Round(r, r.Height / 2f)) using (SolidBrush b = new SolidBrush(close ? Color.FromArgb(220, Theme.Low) : Theme.PanelHi)) g.FillPath(b, p);
        float c = r.Width * 0.32f, cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using (Pen pen = new Pen(hot ? Color.White : Theme.Muted, 1.6f * Dpi))
        {
            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
            if (close) { g.DrawLine(pen, cx - c / 2, cy - c / 2, cx + c / 2, cy + c / 2); g.DrawLine(pen, cx + c / 2, cy - c / 2, cx - c / 2, cy + c / 2); }
            else g.DrawLine(pen, cx - c / 2, cy, cx + c / 2, cy);
        }
    }
    int HitBtn(Point p) { return CloseRect.Contains(p) ? 1 : canMin && MinRect.Contains(p) ? 2 : 0; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitBtn(e.Location);
        if (h != hoverBtn) { hoverBtn = h; Invalidate(new Rectangle(0, 0, ClientSize.Width, (int)(HeadH * Dpi))); }
        Cursor = h > 0 ? Cursors.Hand : Cursors.Default;
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { if (hoverBtn != 0) { hoverBtn = 0; Invalidate(); } base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && HitBtn(e.Location) == 0 && e.Y < HeadH * Dpi)
        { Ui.ReleaseCapture(); Ui.SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero); }   // WM_NCLBUTTONDOWN on the caption: drag the window
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        int h = e.Button == MouseButtons.Left ? HitBtn(e.Location) : 0;
        if (h == 1) Dismiss();
        else if (h == 2) WindowState = FormWindowState.Minimized;
        base.OnMouseUp(e);
    }
    protected void Dismiss() { if (Modal) DialogResult = DialogResult.Cancel; else Close(); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Dismiss(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

// rounded card that groups settings; its title uses the same blob mark as the HUD
class PCard : Panel
{
    public string Title = "", Hint = "";
    public const int Head = 36;
    public PCard(Control parent, string title, int x, int y, int w, int h)
    {
        Title = title; Location = new Point(x, y); Size = new Size(w, h); BackColor = Theme.Bg;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        if (parent != null) parent.Controls.Add(this);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 4 || Height < 4) return;   // a gradient brush cannot be made for an empty rectangle
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float k = Ui.K(g);
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath p = Theme.Round(r, 5 * k))
        {
            using (LinearGradientBrush fill = new LinearGradientBrush(r, Shell.Mix(Theme.Card,Theme.CardTop,.45f),Theme.Card,90f)) g.FillPath(fill, p);
            using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        if (Title.Length == 0) return;
        string t = Ui.Nice(Title); float tw;
        using (Font f = Ui.Semi(11f)) using (SolidBrush b = new SolidBrush(Theme.Accent2)) { g.DrawString(t, f, b, 14 * k, 9 * k); tw = g.MeasureString(t, f).Width; }
        if (Hint.Length > 0) using (Font f = Ui.Reg(8.5f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(Hint, f, b, 20 * k + tw, 12 * k);
        using (Pen rule = new Pen(Color.FromArgb(70, Theme.Line), 1f)) g.DrawLine(rule, 14 * k, 36 * k, Width - 14 * k, 36 * k);
    }
}

// text box in a rounded field; the border lights up pink-violet while you type in it
class PInput : Control
{
    public readonly TextBox Box = new TextBox(); bool focus; string cue = "";
    public PInput(Control parent, string value, int x, int y, int w, int h, bool multi)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Location = new Point(x, y); Size = new Size(w, h); Cursor = Cursors.IBeam;
        Box.BorderStyle = BorderStyle.None; Box.BackColor = Theme.Panel; Box.ForeColor = Theme.Text; Box.Font = Ui.Reg(9.5f); Box.Text = value ?? "";
        Box.Multiline = multi; if (multi) { Box.ScrollBars = ScrollBars.Vertical; Box.AcceptsReturn = true; }
        Box.GotFocus += delegate { focus = true; Invalidate(); }; Box.LostFocus += delegate { focus = false; Invalidate(); };
        Box.HandleCreated += delegate { if (Box.Multiline) Ui.DarkScroll(Box); if (cue.Length > 0) ApplyCue(); };
        Controls.Add(Box); Lay();
        if (parent != null) parent.Controls.Add(this);
    }
    // grey hint shown while the field is empty (EM_SETCUEBANNER, single-line only)
    public string Cue { set { cue = value ?? ""; if (Box.IsHandleCreated) ApplyCue(); } }
    void ApplyCue() { try { Ui.SendMessage(Box.Handle, 0x1501, new IntPtr(1), cue); } catch { } }
    public override string Text { get { return Box.Text; } set { Box.Text = value; } }
    public bool ReadOnly { set { Box.ReadOnly = value; Box.BackColor = Theme.Panel; Box.ForeColor = value ? Theme.Muted : Theme.Text; } }
    void Lay()
    {
        int px = Box.Multiline ? 10 : Math.Max(10, Height * 10 / 34);
        if (Box.Multiline) Box.SetBounds(px, 7, Width - px - 3, Height - 12);
        else Box.SetBounds(px, (Height - Box.PreferredHeight) / 2 + 1, Width - px * 2, Box.PreferredHeight);
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Lay(); }
    protected override void OnMouseDown(MouseEventArgs e) { Box.Focus(); base.OnMouseDown(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.75f, 0.75f, Width - 2f, Height - 2f);
        using (GraphicsPath p = Theme.Round(r, 8 * Ui.K(g)))
        {
            using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p);
            if (focus) using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(0, 0, Width + 1, Height), Theme.Low, Theme.Accent, 0f)) using (Pen pen = new Pen(lb, 1.5f)) g.DrawPath(pen, p);
            else using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p);
        }
    }
}

// label + switch on one line (replaces the plain check boxes)
class PSwitch : Control
{
    bool on, hover; float pos; int gen;
    public event EventHandler Changed;
    public PSwitch(Control parent, string text, bool value, int x, int y, int w)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Text = text; on = value; pos=value?1f:0f; Location = new Point(x, y); Size = new Size(w, 28); Cursor = Cursors.Hand;
        if (parent != null) parent.Controls.Add(this);
    }
    public bool Checked { get { return on; } set { if (on == value) return; on = value; Animate(); if (Changed != null) Changed(this, EventArgs.Empty); } }
    // set without raising Changed (used to undo a change that isn't allowed)
    public void Force(bool v) { on = v; Animate(); }
    void Animate(){float start=pos,end=on?1f:0f;int serial=++gen;Motion.Run(Visible&&IsHandleCreated?135:0,delegate(float t){if(!IsDisposed&&serial==gen){pos=start+(end-start)*t;Invalidate();}},null);}
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location)) Checked = !on; base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float k = Ui.K(g);
        RectangleF tr = new RectangleF(1, Height / 2f - 9 * k, 34 * k, 18 * k);
        using (GraphicsPath tp = Theme.Round(tr, 9 * k))
        {
            using (SolidBrush lb=new SolidBrush(Enabled?Shell.Mix(hover?Theme.PanelHi:Theme.Bg,Theme.Accent,pos):Theme.Panel))g.FillPath(lb,tp);
        }
        float kn = 14 * k;
        using (SolidBrush kb = new SolidBrush(on && Enabled ? Theme.Bg : Theme.Muted)) g.FillEllipse(kb, tr.X+2*k+(tr.Width-kn-4*k)*pos, tr.Y + 2 * k, kn, kn);
        using(StringFormat sf = new StringFormat()) { sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font f = Ui.Reg(9.5f)) using (SolidBrush b = new SolidBrush(!Enabled ? Color.FromArgb(130, Theme.Muted) : hover ? Color.White : Theme.Text))
            g.DrawString(Text, f, b, new RectangleF(tr.Right + 10 * k, 0, Width - tr.Right - 10 * k, Height), sf); }
    }
}

// segmented choice: a pill track, the chosen option filled with the PUPPYTOOL gradient (replaces drop-down lists)
class PSeg : Control
{
    readonly string[] items; int sel, hover = -1;
    public event EventHandler Changed;
    public PSeg(Control parent, string[] items, int selected, int x, int y, int w)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; this.items = items; sel = Math.Max(0, Math.Min(items.Length - 1, selected)); Location = new Point(x, y); Size = new Size(w, 32); Cursor = Cursors.Hand;
        if (parent != null) parent.Controls.Add(this);
    }
    public int Selected { get { return sel; } set { value = Math.Max(0, Math.Min(items.Length - 1, value)); if (value == sel) return; sel = value; Invalidate(); if (Changed != null) Changed(this, EventArgs.Empty); } }
    int At(int x) { return Math.Max(0, Math.Min(items.Length - 1, (int)((x - 3) / ((Width - 6) / (float)items.Length)))); }
    protected override void OnMouseMove(MouseEventArgs e) { int h = At(e.X); if (h != hover) { hover = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location)) Selected = At(e.X); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath p = Theme.Round(r, r.Height / 2)) { using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p); using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p); }
        float w = (Width - 6) / (float)items.Length;
        StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        for (int i = 0; i < items.Length; i++)
        {
            RectangleF c = new RectangleF(3 + i * w, 3, w, Height - 7);
            if (i == sel) using (GraphicsPath p = Theme.Round(c, c.Height / 2)) using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(c.X, c.Y, c.Width + 1, c.Height), Enabled ? Theme.Low : Theme.PanelHi, Enabled ? Theme.Accent : Theme.PanelHi, 0f)) g.FillPath(lb, p);
            else if (i == hover && Enabled) using (GraphicsPath p = Theme.Round(c, c.Height / 2)) using (SolidBrush hb = new SolidBrush(Theme.PanelHi)) g.FillPath(hb, p);
            Color tc = !Enabled ? Color.FromArgb(130, Theme.Muted) : i == sel ? Theme.Bg : i == hover ? Theme.Text : Theme.Muted;
            using (Font f = i == sel ? Ui.Semi(9f) : Ui.Reg(9f)) using (SolidBrush b = new SolidBrush(tc)) g.DrawString(items[i], f, b, c, sf);
        }
    }
}

// Native WinForms scroll host with animated wheel movement and a custom muted scrollbar.
// Wheel-only scroll host. Native Win32 scrollbars are disabled at the window-style
// level; scrolling remains available through the mouse wheel over any child control.
class SmoothScrollPanel : Panel
{
    readonly System.Windows.Forms.Timer motion = new System.Windows.Forms.Timer();
    int targetY;
    int wheelRemainder;
    const int WM_SIZE = 0x0005, WM_STYLECHANGED = 0x007D, WM_NCPAINT = 0x0085, WM_WINDOWPOSCHANGED = 0x0047;
    const int SB_BOTH = 3, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
    [DllImport("user32.dll")] static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool show);

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            // Keep the native scroll styles so WinForms can maintain the virtual display rectangle.
            // Hide non-client bars after layout rather than disabling the scrolling engine.
            cp.Style |= WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
            return cp;
        }
    }
    public SmoothScrollPanel()
    {
        AutoScroll = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        motion.Interval = 12;
        motion.Tick += delegate
        {
            int current = Math.Max(0, -AutoScrollPosition.Y);
            targetY = Math.Max(0, Math.Min(MaxScroll, targetY));
            int delta = targetY - current;
            if (Math.Abs(delta) <= 1 || Motion.Off)
            {
                AutoScrollPosition = new Point(0, targetY);
                motion.Stop();
            }
            else
            {
                int step = Math.Max(1, (int)(Math.Abs(delta) * .32f));
                AutoScrollPosition = new Point(0, current + step * Math.Sign(delta));
            }
            HideNativeBars();
        };
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        HideNativeBars();
    }
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        HideNativeBars();
    }
    protected override void WndProc(ref Message m)
    {
        // This host has no border or other non-client chrome. Suppress the native non-client
        // paint altogether; ShowScrollBar(false) alone allows Windows to briefly repaint the
        // vertical bar during the wheel animation before our post-paint hide runs.
        if (m.Msg == WM_NCPAINT)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == WM_SIZE || m.Msg == WM_STYLECHANGED || m.Msg == WM_WINDOWPOSCHANGED)
            HideNativeBars();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) motion.Dispose();
        base.Dispose(disposing);
    }
    void HideNativeBars()
    {
        if (!IsHandleCreated) return;
        try { ShowScrollBar(Handle, SB_BOTH, false); } catch { }
    }
    int MaxScroll { get { return Math.Max(0, DisplayRectangle.Height - ClientSize.Height); } }
    public bool CanScroll { get { return MaxScroll > 0; } }
    // for the Hud's scroll rail: where the view is (0..1), how much of the content it shows (0..1), jump / step
    public float ScrollRatio { get { int m = MaxScroll; return m <= 0 ? 0f : Math.Max(0f, Math.Min(1f, -AutoScrollPosition.Y / (float)m)); } }
    public float ViewFraction { get { int d = Math.Max(1, DisplayRectangle.Height); return Math.Max(0.05f, Math.Min(1f, ClientSize.Height / (float)d)); } }
    public void ScrollToRatio(float r)
    {
        int y = (int)Math.Round(Math.Max(0f, Math.Min(1f, r)) * MaxScroll);
        motion.Stop(); targetY = y; AutoScrollPosition = new Point(0, y); HideNativeBars();
    }
    public void ScrollByPixels(int px)
    {
        int cur = Math.Max(0, -AutoScrollPosition.Y); if (!motion.Enabled) targetY = cur;
        int next = Math.Max(0, Math.Min(MaxScroll, targetY + px)); if (next == targetY) return;
        targetY = next; if (Motion.Off) { motion.Stop(); AutoScrollPosition = new Point(0, next); HideNativeBars(); } else motion.Start();
    }

    // Called by the HUD-level wheel router, regardless of which nested child owns focus.
    public void ScrollByWheel(int delta)
    {
        if (delta == 0 || !Visible) return;
        if (!motion.Enabled) targetY = Math.Max(0, -AutoScrollPosition.Y);
        wheelRemainder += delta;
        int notches = wheelRemainder / 120;
        wheelRemainder -= notches * 120;
        if (notches == 0) return;
        int next = Math.Max(0, Math.Min(MaxScroll, targetY - notches * 84));
        if (next == targetY) return;
        targetY = next;
        motion.Start();
    }
}


class SettingsForm : PWindow
{
    PInput games, apps, notGames; PSwitch reopen;
    string autoGame;
    public SettingsForm(Config c, string lastAuto) : base("Games & apps", "Which programs are games, what closes while you play, and what never counts as a game.", 720, 728, false)
    {
        autoGame = lastAuto ?? ""; TopMost = true;
        string au = autoGame.Length > 16 ? autoGame.Substring(0, 16) + "\u2026" : autoGame;

        PCard cg = new PCard(this, "Games", 20, 84, 680, 182); cg.Hint = "process name, one per line";
        Ui.Wrap(cg, "Power plan, app closer and match report follow these. Games in Steam / Epic / Riot / Xbox / GOG / EA / Ubisoft folders or running fullscreen are found on their own.", 14, 34, 452, 34, Theme.Muted, 8f);
        games = new PInput(cg, string.Join(Environment.NewLine, c.Games.ToArray()), 14, 72, 452, 96, true);
        Ui.Button(cg, "Add running game\u2026", 480, 72, 186, 32, false, delegate { PickRunning(); });
        Ui.Button(cg, "Add .exe file\u2026", 480, 110, 186, 32, false, delegate { PickExe(); });
        if (autoGame.Length > 0) Ui.Button(cg, "Add " + au, 480, 148, 186, 32, false, delegate { AddTo(games, autoGame); });

        PCard ca = new PCard(this, "Close while a game runs", 20, 276, 680, 236); ca.Hint = "process name, one per line";
        apps = new PInput(ca, string.Join(Environment.NewLine, c.CloseList.ToArray()), 14, 40, 452, 100, true);
        Ui.Button(ca, "Add running app\u2026", 480, 40, 186, 32, false, delegate { PickRunningApp(); });
        Ui.Button(ca, "Add .exe file\u2026", 480, 78, 186, 32, false, delegate { PickExeApp(); });
        Ui.Wrap(ca, "Ideas: EADesktop, Battle.net, upc (Ubisoft), GalaxyClient, OneDrive, Widgets. Required launchers stay open using game, store, parent and SDK evidence. Uncertain dependencies are preserved; other listed apps close.", 14, 146, 652, 40, Theme.Muted, 8f);
        reopen = new PSwitch(ca, "Reopen the closed apps (minimised) after the game", c.ReopenApps, 14, 194, 652);

        PCard cn = new PCard(this, "Never a game", 20, 522, 680, 138);
        Ui.Wrap(cn, "Auto-detect skips these (CuteOS apps are always skipped).", 14, 34, 452, 20, Theme.Muted, 8f);
        notGames = new PInput(cn, string.Join(Environment.NewLine, c.NotGames.ToArray()), 14, 58, 452, 66, true);
        if (autoGame.Length > 0) Ui.Button(cn, "Ignore " + au, 480, 58, 186, 32, false, delegate { AddTo(notGames, autoGame); });

        Ui.Button(this, "Cancel", 474, 676, 104, 36, false, delegate { Complete(DialogResult.Cancel); });
        Ui.Button(this, "Save", 586, 676, 114, 36, true, delegate { Complete(DialogResult.OK); });
        Finish();
    }
    static void AddTo(PInput box, string n)
    {
        n = n.Trim().Replace(".exe", ""); if (n.Length == 0) return;
        foreach (string l in Lines(box)) if (string.Equals(l, n, StringComparison.OrdinalIgnoreCase)) return;
        box.Text = (box.Text.TrimEnd() + Environment.NewLine + n).Trim();
    }
    void PickExe() { PickExeInto(games, "Pick the game's .exe"); }
    void PickExeApp() { PickExeInto(apps, "Pick the app's .exe"); }
    void PickExeInto(PInput box, string title)
    {
        using (OpenFileDialog d = new OpenFileDialog())
        {
            d.Filter = "Program (*.exe)|*.exe"; d.Title = title;
            if (d.ShowDialog(this) == DialogResult.OK) AddTo(box, Path.GetFileNameWithoutExtension(d.FileName));
        }
    }
    // list of running programs with a window - pick the game
    void PickRunning()
    {
        List<string> names = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0 && !names.Contains(p.ProcessName)) names.Add(p.ProcessName); } catch { }
            p.Dispose();
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        using (PickForm f = new PickForm(names, "Pick the running game", "Programs that have a window right now."))
            if (f.ShowDialog(this) == DialogResult.OK && f.Picked.Length > 0) AddTo(games, f.Picked);
    }
    // programs to close while a game runs: everything with a window, plus background / tray programs of this
    // sign-in that are not Windows itself (OneDrive, Discord in the tray, launchers) - those have no window
    void PickRunningApp()
    {
        List<string> names = new List<string>();
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
        int me = Process.GetCurrentProcess().SessionId, self = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                string n = p.ProcessName, low = n.ToLowerInvariant();
                if (p.Id != self && p.SessionId == me && !names.Contains(n) && low != "explorer" && !low.Contains("puppytool") && !low.Contains("cutetool") && !low.Contains("cuteshell"))
                {
                    bool windowed = p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0;
                    string path = windowed ? "" : GameDetect.PathOf(p.Id).ToLowerInvariant();
                    if (windowed || (path.Length > 0 && !path.StartsWith(win))) names.Add(n);
                }
            }
            catch { }
            p.Dispose();
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        using (PickForm f = new PickForm(names, "Pick a running app", "Programs running in your session right now."))
            if (f.ShowDialog(this) == DialogResult.OK && f.Picked.Length > 0) AddTo(apps, f.Picked);
    }
    static List<string> Lines(PInput b)
    {
        List<string> l = new List<string>();
        foreach (string x in b.Text.Split(new char[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries)) { string n = x.Trim().Replace(".exe", ""); if (n.Length > 0 && !l.Contains(n)) l.Add(n); }
        return l;
    }
    public void ApplyTo(Config c)
    {
        c.Games = Lines(games); c.CloseList = Lines(apps); c.ReopenApps = reopen.Checked; c.NotGames = Lines(notGames);
        List<string> ng = c.NotGames;
        c.Games.RemoveAll(delegate(string g) { foreach (string n in ng) if (string.Equals(n, g, StringComparison.OrdinalIgnoreCase)) return true; return false; });
    }
}

// "Add running game...": the programs that have a window, in a PUPPYTOOL list
class PickForm : PWindow
{
    public string Picked = "";
    readonly ListBox lb = new ListBox(); int hot = -1;
    public PickForm(List<string> names, string title, string sub) : base(title, sub, 380, 478, false)
    {
        TopMost = true; StartPosition = FormStartPosition.CenterParent;
        PCard card = new PCard(this, "", 20, 84, 340, 330);
        lb.BorderStyle = BorderStyle.None; lb.BackColor = Theme.Card; lb.ForeColor = Theme.Text; lb.Font = Ui.Reg(9.5f);
        lb.DrawMode = DrawMode.OwnerDrawFixed; lb.ItemHeight = 30; lb.IntegralHeight = false; lb.SetBounds(8, 8, 324, 314);
        lb.Items.AddRange(names.ToArray());
        lb.HandleCreated += delegate { Ui.DarkScroll(lb); };
        lb.DrawItem += delegate(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (SolidBrush bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);
            bool sel = (e.State & DrawItemState.Selected) != 0;
            RectangleF r = new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4);
            if (sel) using (GraphicsPath p = Theme.Round(r, 8)) using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width + 1, r.Height), Theme.Low, Theme.Accent, 0f)) g.FillPath(b, p);
            else if (e.Index == hot) using (GraphicsPath p = Theme.Round(r, 8)) using (SolidBrush b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
            StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            using (SolidBrush tb = new SolidBrush(sel ? Color.White : Theme.Text)) g.DrawString(lb.Items[e.Index].ToString(), lb.Font, tb, new RectangleF(r.X + 10, r.Y, r.Width - 16, r.Height), sf);
        };
        lb.MouseMove += delegate(object s, MouseEventArgs e) { int i = lb.IndexFromPoint(e.Location); if (i != hot) { hot = i; lb.Invalidate(); } };
        lb.MouseLeave += delegate { hot = -1; lb.Invalidate(); };
        lb.DoubleClick += delegate { if (lb.SelectedItem != null) { Picked = lb.SelectedItem.ToString(); DialogResult = DialogResult.OK; } };
        card.Controls.Add(lb);
        if (names.Count == 0) Ui.Wrap(card, "No matching program is running.", 16, 16, 300, 40, Theme.Muted, 9f);
        Ui.Button(this, "Cancel", 136, 426, 104, 36, false, delegate { DialogResult = DialogResult.Cancel; });
        Ui.Button(this, "Add", 248, 426, 112, 36, true, delegate { if (lb.SelectedItem != null) { Picked = lb.SelectedItem.ToString(); DialogResult = DialogResult.OK; } });
        Finish();
        lb.ItemHeight = (int)(30 * Dpi);
    }
}

// ---------------------------------------------------------------- Discord Rich Presence
// Talks to the Discord app on this PC through its local pipe (\\.\pipe\discord-ipc-N), the same way
// every game's "Playing ..." status does. Needs your own (free) Discord application: its ID, and an
// art asset named "paw" for the picture. Nothing goes over the internet from PUPPYTOOL, no token,
// no self-bot - Discord shows it as normal Rich Presence. Never touches a game process.
class RpcSettings
{
    public static readonly string FilePath = Path.Combine(Config.Root, "discord-rpc.json");
    public bool On = false;
    public string AppId = "";
    public string Details = "Enjoying CuteOS", State = "Chilling on CuteOS";
    public string GameDetails = "Playing {game}", GameState = "CuteOS \u2022 {plan}";
    public bool HideInGame = false;
    public string LargeImage = "paw", LargeText = "CUTEOS {version}", SmallImage = "", SmallText = "";
    public int Type = 3;     // 0 Playing, 2 Listening to, 3 Watching, 5 Competing in
    public int Timer = 2;    // 0 off, 1 since CuteTool started, 2 per game (desktop: since CuteTool started), 3 since midnight, 4 custom
    public string TimerText = "0:00";   // custom: the clock reading Discord shows at the moment you save, then it counts up (H, H:MM or H:MM:SS)
    public long TimerAnchor = 0;        // custom: Unix seconds the custom clock counts from (set when saved)
    public string B1Label = "", B1Url = "", B2Label = "", B2Url = "";
    public string SpotifyClientId = "";
    public int AfkMinutes = 0; public string AfkDetails = "Away from keyboard", AfkState = "Back soon";   // 0 = off
    public string Rotate = ""; public int RotateSeconds = 30;                                           // one "details | state" line each
    public string Profile = "";                                                                          // name of the last applied profile
    public RpcSettings Copy() { return (RpcSettings)MemberwiseClone(); }
    static string S(Dictionary<string, object> d, string k, string def) { return d.ContainsKey(k) && d[k] != null ? d[k].ToString() : def; }
    public static RpcSettings Load()
    {
        RpcSettings s = new RpcSettings();
        try
        {
            if (!File.Exists(FilePath)) return s;
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath));
            s.On = d.ContainsKey("on") && d["on"] != null && Convert.ToBoolean(d["on"]);
            s.AppId = S(d, "appId", ""); s.Details = S(d, "details", s.Details); s.State = S(d, "state", s.State);
            s.GameDetails = S(d, "gameDetails", s.GameDetails); s.GameState = S(d, "gameState", s.GameState);
            s.HideInGame = d.ContainsKey("hideInGame") && d["hideInGame"] != null && Convert.ToBoolean(d["hideInGame"]);
            s.LargeImage = S(d, "largeImage", s.LargeImage); s.LargeText = S(d, "largeText", s.LargeText);
            s.SmallImage = S(d, "smallImage", ""); s.SmallText = S(d, "smallText", "");
            if (d.ContainsKey("type") && d["type"] != null) s.Type = Convert.ToInt32(d["type"]);
            if (d.ContainsKey("timer") && d["timer"] != null) s.Timer = Convert.ToInt32(d["timer"]);
            s.TimerText = S(d, "timerText", "0:00"); if (d.ContainsKey("timerAnchor") && d["timerAnchor"] != null) s.TimerAnchor = Convert.ToInt64(d["timerAnchor"]);
            s.B1Label = S(d, "b1Label", ""); s.B1Url = S(d, "b1Url", ""); s.B2Label = S(d, "b2Label", ""); s.B2Url = S(d, "b2Url", "");
            s.SpotifyClientId = S(d, "spotifyClientId", "");
            if (d.ContainsKey("afkMinutes") && d["afkMinutes"] != null) s.AfkMinutes = Convert.ToInt32(d["afkMinutes"]);
            s.AfkDetails = S(d, "afkDetails", s.AfkDetails); s.AfkState = S(d, "afkState", s.AfkState); s.Rotate = S(d, "rotate", ""); s.Profile = S(d, "profile", "");
            if (d.ContainsKey("rotateSeconds") && d["rotateSeconds"] != null) s.RotateSeconds = Math.Max(30, Convert.ToInt32(d["rotateSeconds"]));
        }
        catch (Exception ex) { Log.W("discord rpc settings: " + ex.Message); }
        return s;
    }
    public void Save()
    {
        try
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["on"] = On; d["appId"] = AppId; d["details"] = Details; d["state"] = State; d["gameDetails"] = GameDetails; d["gameState"] = GameState;
            d["hideInGame"] = HideInGame; d["largeImage"] = LargeImage; d["largeText"] = LargeText; d["smallImage"] = SmallImage; d["smallText"] = SmallText;
            d["type"] = Type; d["timer"] = Timer; d["timerText"] = TimerText; d["timerAnchor"] = TimerAnchor; d["b1Label"] = B1Label; d["b1Url"] = B1Url; d["b2Label"] = B2Label; d["afkMinutes"] = AfkMinutes; d["afkDetails"] = AfkDetails; d["afkState"] = AfkState; d["rotate"] = Rotate; d["rotateSeconds"] = RotateSeconds; d["profile"] = Profile; d["b2Url"] = B2Url; d["spotifyClientId"] = SpotifyClientId;
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d));
        }
        catch (Exception ex) { Log.W("discord rpc settings: " + ex.Message); }
    }
    /// "14", "14:30" or "14:30:15" (hours:minutes:seconds) -> seconds. -1 when it is not a time.
    public static long ParseClock(string t)
    {
        t = (t ?? "").Trim(); if (t.Length == 0) return -1;
        string[] p = t.Split(':'); if (p.Length > 3) return -1;
        long total = 0; long[] mul = { 3600, 60, 1 };
        for (int i = 0; i < p.Length; i++) { int v; if (!Int32.TryParse(p[i].Trim(), out v) || v < 0 || (i > 0 && v > 59) || v > 99999) return -1; total += v * mul[i]; }
        return total;
    }
    public static bool ValidId(string id) { if (id == null || id.Length < 15 || id.Length > 21) return false; foreach (char ch in id) if (ch < '0' || ch > '9') return false; return true; }
    static string Clip(string t, int max) { t = (t ?? "").Trim(); return t.Length > max ? t.Substring(0, max - 1) + "\u2026" : t; }
    static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    // the activity JSON for right now, or null = show nothing. out: what the preview shows
    public string Activity(bool inGame, Func<string, string> fill, DateTime appStart, DateTime gameStart, out string details, out string state, out DateTime start)
    {
        details = ""; state = ""; start = DateTime.MinValue;
        if (inGame && HideInGame) return null;
        Dictionary<string, object> a = new Dictionary<string, object>();
        if (Type == 2 || Type == 3 || Type == 5) a["type"] = Type;                  // first: removed again if Discord refuses it
        details = Clip(fill(inGame ? GameDetails : Details), 128); state = Clip(fill(inGame ? GameState : State), 128);
        if (details.Length >= 2) a["details"] = details; else details = "";
        if (state.Length >= 2) a["state"] = state; else state = "";
        if (Timer == 1 || Timer == 2) start = Timer == 2 && inGame ? gameStart : appStart;
        else if (Timer == 3) start = DateTime.Today;   // since midnight: at 14:00 Discord shows 14:00:00 and counts up
        else if (Timer == 4 && TimerAnchor > 0) start = Epoch.AddSeconds(TimerAnchor).ToLocalTime();
        if (start != DateTime.MinValue)
        {
            Dictionary<string, object> ts = new Dictionary<string, object>();
            ts["start"] = (long)(start.ToUniversalTime() - Epoch).TotalSeconds; a["timestamps"] = ts;
        }
        Dictionary<string, object> art = new Dictionary<string, object>();
        string li = (LargeImage ?? "").Trim(), lt = Clip(fill(LargeText), 128), si = (SmallImage ?? "").Trim(), st = Clip(fill(SmallText), 128);
        // Image hover labels belong only to Discord's asset tooltips. Never duplicate one
        // into the visible activity state line if a saved setting happens to match it.
        if (state.Length > 0 && (String.Equals(state, lt, StringComparison.Ordinal) || String.Equals(state, st, StringComparison.Ordinal)))
        {
            state = "";
            a.Remove("state");
        }
        if (li.Length > 0) { art["large_image"] = li; if (lt.Length >= 2) art["large_text"] = lt; }
        if (si.Length > 0) { art["small_image"] = si; if (st.Length >= 2) art["small_text"] = st; }
        if (art.Count > 0) a["assets"] = art;
        List<object> buttons = new List<object>();
        string[][] bs = { new string[] { B1Label, B1Url }, new string[] { B2Label, B2Url } };
        foreach (string[] b in bs)
        {
            string l = Clip(fill(b[0]), 32), u = (b[1] ?? "").Trim();
            if (l.Length == 0 || !(u.StartsWith("https://") || u.StartsWith("http://"))) continue;
            Dictionary<string, object> bd = new Dictionary<string, object>(); bd["label"] = l; bd["url"] = u.Length > 512 ? u.Substring(0, 512) : u; buttons.Add(bd);
        }
        if (buttons.Count > 0) a["buttons"] = buttons;
        return new JavaScriptSerializer().Serialize(a);
    }
}

static class DiscordRpc
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WaitNamedPipe(string name, uint timeout);
    static readonly object gate = new object();
    static bool wantOn; static string wantId = "", wantJson = null;
    static string sentId = "", sentJson = "\u0001", badId = "";
    static Thread worker; static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static System.IO.Pipes.NamedPipeClientStream pipe;
    static DateTime lastSend = DateTime.MinValue;
    static DateTime lastRefresh = DateTime.MinValue;
    static bool typeRefused = false;
    public static volatile string Status = "Off";
    static readonly int Pid = Process.GetCurrentProcess().Id;

    // called every 2 s with what should be shown; the worker thread does the talking
    public static void Set(bool on, string appId, string json)
    {
        bool changed;
        lock (gate) { changed = on != wantOn || appId != wantId || json != wantJson; wantOn = on; wantId = appId ?? ""; wantJson = json; }
        if (worker == null)
        {
            worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Discord RPC"; worker.Start();
        }
        if (changed) wake.Set();
    }
    public static void Shutdown() { lock (gate) { try { if (pipe != null) pipe.Dispose(); } catch { } pipe = null; } }
    static void Loop()
    {
        while (true)
        {
            wake.WaitOne(15000);
            bool on; string id, json;
            lock (gate) { on = wantOn; id = wantId; json = wantJson; }
            try
            {
                if (!on) { if (pipe != null) { Close(); Log.W("discord rpc: off"); } Status = "Off"; continue; }
                if (!RpcSettings.ValidId(id)) { Close(); Status = "Add your Discord Application ID (Customize)."; continue; }
                if (id == badId) continue;
                if (pipe != null && sentId != id) Close();
                if (pipe == null) { if (!Connect(id)) continue; sentJson = "\u0001"; typeRefused = false; }
                // Reassert unchanged presence every 30 s. Discord can drop an external RPC update
                // when a detected game starts; this helps restore it without flooding the IPC rate limit.
                if (json == sentJson && (DateTime.Now - lastRefresh).TotalSeconds < 30) continue;
                double wait = 4500 - (DateTime.Now - lastSend).TotalMilliseconds;    // Discord: 5 updates per 20 s
                if (wait > 0) Thread.Sleep((int)wait);
                lock (gate) { json = wantJson; }
                string send = json;
                if (send != null && typeRefused) send = System.Text.RegularExpressions.Regex.Replace(send, "^\\{\"type\":\\d+,?", "{");
                string err = Send(send);
                if (err.Length > 0 && send != null && !typeRefused && send.StartsWith("{\"type\":"))
                {
                    typeRefused = true;
                    send = System.Text.RegularExpressions.Regex.Replace(send, "^\\{\"type\":\\d+,?", "{");
                    err = Send(send);
                    if (err.Length == 0) Log.W("discord rpc: Discord refused the activity type - shown as Playing");
                }
                sentJson = json;
                if (err.Length == 0) lastRefresh = DateTime.Now;
                if (err.Length > 0) { Status = "Discord rejected it: " + err; Log.W("discord rpc: " + err); }
                else Status = "Connected" + (user.Length > 0 ? " as " + user : "") + (json == null ? " - nothing shown right now" : " - showing on your profile") + (typeRefused ? " (as Playing)" : "");
            }
            catch (Exception ex) { Close(); Status = "Lost Discord - retrying every 15 s"; Log.W("discord rpc: " + ex.Message); }
        }
    }
    static string user = "";
    static bool Connect(string id)
    {
        bool any = false;
        for (int i = 0; i < 10; i++)
        {
            string name = "discord-ipc-" + i;
            if (!WaitNamedPipe(@"\\.\pipe\" + name, 20) && Marshal.GetLastWin32Error() == 2) continue;   // no such pipe
            any = true;
            System.IO.Pipes.NamedPipeClientStream p = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            try { p.Connect(1000); } catch { p.Dispose(); continue; }
            lock (gate) pipe = p;
            try
            {
                Write(0, "{\"v\":1,\"client_id\":\"" + id + "\"}");
                int op; string r = Read(out op);
                if (op == 1 && r.Contains("\"READY\""))
                {
                    sentId = id; user = Field(r, "global_name"); if (user.Length == 0) user = Field(r, "username");
                    Status = "Connected" + (user.Length > 0 ? " as " + user : ""); Log.W("discord rpc: connected (" + name + ")");
                    return true;
                }
                string msg = Field(r, "message");
                Close(); badId = id;
                Status = "Discord refused the Application ID" + (msg.Length > 0 ? ": " + msg : "") + " - check it in Customize.";
                Log.W("discord rpc: " + Status);
                return false;
            }
            catch (Exception ex) { Close(); Log.W("discord rpc: " + name + ": " + ex.Message); }
        }
        Status = any ? "Discord didn't answer - retrying every 15 s" : "Waiting for Discord (it isn't running)";
        return false;
    }
    static void Close() { lock (gate) { try { if (pipe != null) pipe.Dispose(); } catch { } pipe = null; } sentId = ""; }
    // "" = done, otherwise Discord's error message
    static string Send(string activity)
    {
        string nonce = Guid.NewGuid().ToString("N");
        Write(1, "{\"cmd\":\"SET_ACTIVITY\",\"args\":{\"pid\":" + Pid + ",\"activity\":" + (activity ?? "null") + "},\"nonce\":\"" + nonce + "\"}");
        lastSend = DateTime.Now;
        for (int i = 0; i < 8; i++)
        {
            int op; string r = Read(out op);
            if (op == 3) { Write(4, r); continue; }                                    // ping -> pong
            if (op == 2) throw new IOException("Discord closed the connection " + Field(r, "message"));
            if (r.Contains(nonce)) return r.Contains("\"evt\":\"ERROR\"") ? (Field(r, "message").Length > 0 ? Field(r, "message") : "error") : "";
        }
        return "";
    }
    static void Write(int op, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] buf = new byte[8 + body.Length];
        BitConverter.GetBytes(op).CopyTo(buf, 0); BitConverter.GetBytes(body.Length).CopyTo(buf, 4); body.CopyTo(buf, 8);
        System.IO.Pipes.NamedPipeClientStream p = pipe; if (p == null) throw new IOException("not connected");
        p.Write(buf, 0, buf.Length); p.Flush();
    }
    static string Read(out int op)
    {
        byte[] h = ReadN(8); op = BitConverter.ToInt32(h, 0); int len = BitConverter.ToInt32(h, 4);
        if (len < 0 || len > (1 << 20)) throw new IOException("bad frame from Discord");
        return Encoding.UTF8.GetString(ReadN(len));
    }
    // reads with a 6 s limit, so a Discord that hangs can't freeze the worker
    static byte[] ReadN(int n)
    {
        byte[] b = new byte[n]; int o = 0;
        System.IO.Pipes.NamedPipeClientStream p = pipe; if (p == null) throw new IOException("not connected");
        while (o < n)
        {
            IAsyncResult ar = p.BeginRead(b, o, n - o, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(6000)) { Close(); throw new IOException("Discord didn't answer"); }
            int r = p.EndRead(ar); if (r <= 0) throw new IOException("Discord closed the connection");
            o += r;
        }
        return b;
    }
    static string Field(string json, string key)
    {
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(json ?? "", "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return m.Success ? System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value) : "";
    }
}

// Optional - Spotify's Web API only works for Spotify Premium accounts. Without it, Windows' media
// sessions (above) are used. Spotify account login (your own free Spotify developer app, PKCE - no client secret, no password
// in PUPPYTOOL). Reads only "what's playing" (user-read-currently-playing) every 5 s while the RPC
// uses <spotify>. Refresh token saved encrypted for your Windows account (DPAPI).
static class SpotifyApi
{
    public const string Redirect = "http://127.0.0.1:43821/callback";
    static readonly string TokenFile = Path.Combine(Config.Root, "spotify-token.bin");
    static readonly object gate = new object();
    static string access = "", refresh = "", song = "", artist = ""; static DateTime expires = DateTime.MinValue, fresh = DateTime.MinValue;
    static bool loaded = false;
    static Thread poller; static volatile bool wantPoll; static volatile string clientId = "";
    public static volatile string Status = "";
    public static bool LoggedIn { get { Load(); lock (gate) return refresh.Length > 0; } }
    static void Load()
    {
        lock (gate)
        {
            if (loaded) return; loaded = true;
            try { refresh = Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)).Trim(); } catch { }
        }
    }
    static void SaveRefresh()
    {
        try { File.WriteAllBytes(TokenFile, System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(refresh), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
        catch (Exception ex) { Log.W("spotify: token not saved: " + ex.Message); }
    }
    public static void Logout()
    {
        lock (gate) { access = ""; refresh = ""; song = ""; artist = ""; expires = DateTime.MinValue; fresh = DateTime.MinValue; loaded = true; }
        try { File.Delete(TokenFile); } catch { }
        Status = "Logged out"; Log.W("spotify: logged out");
    }
    // true = the account answered in the last 30 s (song "" = nothing playing)
    public static bool Current(out string so, out string ar)
    {
        lock (gate) { so = song; ar = artist; return (DateTime.Now - fresh).TotalSeconds < 30; }
    }
    static string Rand(int n)
    {
        const string abc = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        byte[] b = new byte[n]; using (System.Security.Cryptography.RNGCryptoServiceProvider r = new System.Security.Cryptography.RNGCryptoServiceProvider()) r.GetBytes(b);
        StringBuilder sb = new StringBuilder(); foreach (byte x in b) sb.Append(abc[x % abc.Length]); return sb.ToString();
    }
    static Dictionary<string, object> Json(string t) { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(t); }
    static Dictionary<string, object> Token(string form)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://accounts.spotify.com/api/token");
        r.Method = "POST"; r.ContentType = "application/x-www-form-urlencoded"; r.UserAgent = "CuteTool"; r.Timeout = 20000;
        byte[] b = Encoding.ASCII.GetBytes(form); r.ContentLength = b.Length;
        using (Stream st = r.GetRequestStream()) st.Write(b, 0, b.Length);
        try { using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) using (StreamReader sr = new StreamReader(resp.GetResponseStream())) return Json(sr.ReadToEnd()); }
        catch (WebException ex)
        {
            string body = ""; try { using (StreamReader sr = new StreamReader(ex.Response.GetResponseStream())) body = sr.ReadToEnd(); } catch { }
            throw new Exception("Spotify login: " + (body.Length > 0 ? body : ex.Message));
        }
    }
    static void Take(Dictionary<string, object> r)
    {
        lock (gate)
        {
            access = Convert.ToString(r["access_token"]);
            expires = DateTime.UtcNow.AddSeconds((r.ContainsKey("expires_in") ? Convert.ToDouble(r["expires_in"]) : 3600) - 60);
            if (r.ContainsKey("refresh_token") && r["refresh_token"] != null) { refresh = Convert.ToString(r["refresh_token"]); SaveRefresh(); }
        }
    }
    // opens the Spotify login in your browser; done("") = logged in, otherwise the problem.
    // 3.30.1: a tiny loopback-only listener (127.0.0.1:43821) instead of Windows' HttpListener, which
    // refused with "conflicts with an existing registration" when a login was already waiting -
    // a new login now always replaces the one before it.
    static System.Net.Sockets.TcpListener loginListener;
    public static void Login(string cid, Action<string> done)
    {
        System.Net.Sockets.TcpListener l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 43821);
        lock (gate)
        {
            if (loginListener != null) { try { loginListener.Stop(); } catch { } loginListener = null; Thread.Sleep(300); }
            loginListener = l;
        }
        Thread t = new Thread(delegate()
        {
            string err = "";
            try
            {
                try { l.Start(); }
                catch (System.Net.Sockets.SocketException) { throw new Exception("port 43821 is used by another program - reboot, then try again"); }
                string verifier = Rand(64), state = Rand(16), challenge;
                using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                    challenge = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                string url = "https://accounts.spotify.com/authorize?client_id=" + Uri.EscapeDataString(cid) + "&response_type=code&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                             "&code_challenge_method=S256&code_challenge=" + challenge + "&state=" + state + "&scope=" + Uri.EscapeDataString("user-read-currently-playing user-read-playback-state");
                Process.Start("explorer.exe", "\"" + url + "\"");
                DateTime end = DateTime.Now.AddMinutes(3);
                bool done2 = false; string fail = "";
                while (!done2)
                {
                    if (DateTime.Now > end) throw new Exception("no answer from the Spotify login within 3 minutes - try again");
                    bool pending;
                    try { pending = l.Pending(); } catch (InvalidOperationException) { throw new Exception("replaced by a newer login"); }
                    if (!pending) { Thread.Sleep(200); continue; }
                    // 3.30.2: one connection failing (browsers open empty "pre-connections") no longer ends the login
                    try
                    {
                        using (System.Net.Sockets.TcpClient c = l.AcceptTcpClient())
                        {
                            c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                            System.Net.Sockets.NetworkStream ns = c.GetStream();
                            StreamReader sr = new StreamReader(ns, Encoding.ASCII);
                            string first = sr.ReadLine() ?? "", line;
                            while ((line = sr.ReadLine()) != null && line.Length > 0) { }      // rest of the request headers
                            string[] parts = first.Split(' ');
                            string path = parts.Length > 1 ? parts[1] : "";
                            bool cb = path.StartsWith("/callback");
                            string title = "", detail = "";
                            if (cb)
                            {
                                Dictionary<string, string> q = new Dictionary<string, string>();
                                int qi = path.IndexOf('?');
                                if (qi >= 0)
                                    foreach (string kv in path.Substring(qi + 1).Split('&'))
                                    {
                                        int eq = kv.IndexOf('='); if (eq <= 0) continue;
                                        q[kv.Substring(0, eq)] = Uri.UnescapeDataString(kv.Substring(eq + 1).Replace('+', ' '));
                                    }
                                string code, st, e;
                                q.TryGetValue("code", out code); q.TryGetValue("state", out st); q.TryGetValue("error", out e);
                                Log.W("spotify login: callback " + (code != null ? "with a code" : "without a code") + ", state " + (st == state ? "matches" : "from another login") + (e != null ? ", error " + e : ""));
                                if (st != state)
                                {
                                    // a tab from an older Log in click - keep waiting for the newest one
                                    title = "This tab is from an older login"; detail = "Close it and use the tab from your latest Log in click (or click Log in again).";
                                }
                                else if (e != null || code == null)
                                {
                                    title = "Spotify login didn't work"; detail = "Spotify said: " + (e ?? "no code returned"); fail = detail; done2 = true;
                                }
                                else
                                {
                                    try
                                    {
                                        Take(Token("grant_type=authorization_code&code=" + Uri.EscapeDataString(code) + "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                                                   "&client_id=" + Uri.EscapeDataString(cid) + "&code_verifier=" + verifier));
                                        title = "CuteTool is connected to Spotify"; detail = "You can close this tab.";
                                    }
                                    catch (Exception tex) { title = "Spotify login didn't work"; detail = tex.Message; fail = tex.Message; }
                                    done2 = true;
                                }
                            }
                            byte[] page = Encoding.UTF8.GetBytes(!cb ? "not found" : "<html><body style='background:#120a1f;color:#ede7ff;font-family:Segoe UI,sans-serif;text-align:center;padding:90px 40px'><h2>" +
                                System.Net.WebUtility.HtmlEncode(title) + "</h2><p>" + System.Net.WebUtility.HtmlEncode(detail) + "</p></body></html>");
                            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (cb ? "200 OK" : "404 Not Found") + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + page.Length + "\r\nConnection: close\r\n\r\n");
                            ns.Write(head, 0, head.Length); ns.Write(page, 0, page.Length); ns.Flush();
                        }
                    }
                    catch (IOException) { }
                    catch (System.Net.Sockets.SocketException) { }
                }
                if (fail.Length > 0) throw new Exception(fail);
                lock (gate) loaded = true;
                clientId = cid; Status = "Logged in"; Log.W("spotify: logged in");
            }
            catch (Exception ex) { err = ex.Message; Log.W("spotify login: " + ex.Message); }
            finally { try { l.Stop(); } catch { } lock (gate) { if (loginListener == l) loginListener = null; } }
            if (err != "replaced by a newer login") done(err);
        });
        t.IsBackground = true; t.Start();
    }
    public static void Poll(bool want, string cid)
    {
        wantPoll = want; clientId = cid ?? "";
        if (want && poller == null) { poller = new Thread(Loop); poller.IsBackground = true; poller.Name = "Spotify"; poller.Start(); }
    }
    static void Loop()
    {
        int wait = 1000;
        while (true)
        {
            Thread.Sleep(wait); wait = 5000;
            if (!wantPoll || clientId.Length == 0 || !LoggedIn) continue;
            try
            {
                string tok, rf; DateTime ex0; lock (gate) { tok = access; rf = refresh; ex0 = expires; }
                if (tok.Length == 0 || DateTime.UtcNow > ex0)
                {
                    Take(Token("grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(rf) + "&client_id=" + Uri.EscapeDataString(clientId)));
                    lock (gate) tok = access;
                }
                HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://api.spotify.com/v1/me/player/currently-playing?additional_types=episode");
                r.UserAgent = "CuteTool"; r.Timeout = 15000; r.Headers["Authorization"] = "Bearer " + tok;
                string so = "", ar = "";
                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
                {
                    if ((int)resp.StatusCode == 200)
                    {
                        string body; using (StreamReader sr = new StreamReader(resp.GetResponseStream())) body = sr.ReadToEnd();
                        Dictionary<string, object> j = body.Trim().Length > 0 ? Json(body) : new Dictionary<string, object>();
                        bool playing = j.ContainsKey("is_playing") && j["is_playing"] != null && Convert.ToBoolean(j["is_playing"]);
                        Dictionary<string, object> item = j.ContainsKey("item") ? j["item"] as Dictionary<string, object> : null;
                        if (playing && item != null)
                        {
                            so = Convert.ToString(item.ContainsKey("name") ? item["name"] : "");
                            List<string> names = new List<string>();
                            object[] arts = item.ContainsKey("artists") ? item["artists"] as object[] : null;
                            if (arts != null) foreach (object o in arts) { Dictionary<string, object> d = o as Dictionary<string, object>; if (d != null && d.ContainsKey("name")) names.Add(Convert.ToString(d["name"])); }
                            Dictionary<string, object> show = item.ContainsKey("show") ? item["show"] as Dictionary<string, object> : null;
                            if (names.Count == 0 && show != null && show.ContainsKey("name")) names.Add(Convert.ToString(show["name"]));
                            ar = string.Join(", ", names.ToArray());
                        }
                    }
                }
                lock (gate) { song = so; artist = ar; fresh = DateTime.Now; }
                Status = "Logged in";
            }
            catch (WebException ex)
            {
                HttpWebResponse h = ex.Response as HttpWebResponse; int code = h != null ? (int)h.StatusCode : 0;
                if (code == 401) { lock (gate) access = ""; wait = 1000; }
                else if (code == 429) { int ra = 30; try { ra = int.Parse(h.Headers["Retry-After"]); } catch { } wait = Math.Min(300, Math.Max(5, ra)) * 1000; Status = "Spotify asked to slow down - waiting " + (wait / 1000) + " s"; }
                else if (code == 403) { Status = "Spotify refused (403) - is your account added to the app (Dashboard > User Management)?"; wait = 60000; }
                else { Status = "Spotify: " + ex.Message; wait = 15000; }
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("invalid_grant")) { Logout(); Status = "Spotify login expired - log in again (RPC > Customize)"; }
                else { Status = "Spotify: " + ex.Message; wait = 15000; }
            }
        }
    }
}

// What Spotify plays, from Windows' media sessions (GlobalSystemMediaTransportControls) - the same
// source as the volume flyout and the CuteOS media bar. Works with Spotify Free / SpotX, no login.
// WinRT is reached by reflection (like the media bar's PowerShell does), so nothing extra to compile.
// Polled every 3 s on its own thread while the RPC uses <spotify>.
static class MediaSession
{
    static readonly object gate = new object();
    static object mgr; static bool tried; static System.Reflection.MethodInfo asTask; static Type tMgr, tProps;
    static string song = "", artist = ""; static DateTime fresh = DateTime.MinValue;
    static Thread worker; static volatile bool want;
    public static volatile string Status = "";
    // 3.32.0: the media bar (any app, not only Spotify) - polled every 500 ms while the bar is on
    public static volatile bool BarWanted;
    static string bTitle = "", bArtist = ""; static bool bPlaying, bHas; static DateTime bFresh = DateTime.MinValue, bMissingSince = DateTime.MinValue, rpcAt = DateTime.MinValue;
    static object bSession;
    static DateTime lastBarError = DateTime.MinValue; static int barErrors;
    public static bool KeepBar(bool has, DateTime fresh, DateTime missing, DateTime now)
    {
        return has && (now-fresh).TotalSeconds < 12 && (missing == DateTime.MinValue || (now-missing).TotalSeconds < 6);
    }
    static readonly object initGate = new object();
    public static bool Bar(out string t, out string a, out bool p)
    {
        if (BarWanted && worker == null) Poll(false);
        lock (gate) { t = bTitle; a = bArtist; p = bPlaying; return KeepBar(bHas, bFresh, bMissingSince, DateTime.UtcNow); }
    }
    public static void Command(int z)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (!Init()) return;
                object se; lock (gate) { se = KeepBar(bHas, bFresh, bMissingSince, DateTime.UtcNow) ? bSession : null; }
                if (se == null) return;
                M(se, z == 1 ? "TrySkipPreviousAsync" : z == 2 ? "TryTogglePlayPauseAsync" : "TrySkipNextAsync");
            }
            catch (Exception ex) { Log.W("media bar: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
        });
    }
    static void MarkMissing()
    {
        lock (gate) { if (bMissingSince == DateTime.MinValue) bMissingSince = DateTime.UtcNow; }
    }
    static void BarPoll()
    {
        object se = M(mgr, "GetCurrentSession");
        if (se == null) { MarkMissing(); return; }
        object props = Await(M(se, "TryGetMediaPropertiesAsync"), tProps);
        if (props == null) return; // Windows timed out; do not erase the last good session.
        string t = Convert.ToString(P(props, "Title")).Trim();
        if (t.Length == 0) { MarkMissing(); return; }
        string a = Convert.ToString(P(props, "Artist")).Trim();
        bool pl = Convert.ToString(P(M(se, "GetPlaybackInfo"), "PlaybackStatus")) == "Playing";
        lock (gate) {
            bTitle = t; bArtist = a; bPlaying = pl; bHas = true; bSession = se;
            bFresh = DateTime.UtcNow; bMissingSince = DateTime.MinValue;
        }
    }
    public static void Poll(bool on)
    {
        want = on;
        if ((on || BarWanted) && worker == null) { worker = new Thread(Loop); worker.IsBackground = true; worker.Name = "Media session"; worker.Start(); }
    }
    // true = Windows answered in the last 15 s (song "" = Spotify isn't playing)
    public static bool Current(out string so, out string ar) { lock (gate) { so = song; ar = artist; return (DateTime.Now - fresh).TotalSeconds < 15; } }
    static object P(object o, string name) { return o == null ? null : o.GetType().GetProperty(name).GetValue(o, null); }
    static object M(object o, string name) { return o == null ? null : o.GetType().GetMethod(name, Type.EmptyTypes).Invoke(o, null); }
    static object Await(object op, Type t)
    {
        System.Threading.Tasks.Task task = (System.Threading.Tasks.Task)asTask.MakeGenericMethod(t).Invoke(null, new object[] { op });
        if (!task.Wait(3000) || task.IsFaulted) return null;
        return task.GetType().GetProperty("Result").GetValue(task, null);
    }
    static bool Init() { lock (initGate) return InitLocked(); }
    static bool InitLocked()
    {
        if (tried) return mgr != null;
        tried = true;
        try
        {
            tMgr = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime", true);
            tProps = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties, Windows.Media.Control, ContentType=WindowsRuntime", true);
            System.Reflection.Assembly wr = System.Reflection.Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            foreach (System.Reflection.MethodInfo m in wr.GetType("System.WindowsRuntimeSystemExtensions", true).GetMethods())
            {
                System.Reflection.ParameterInfo[] ps = m.GetParameters();
                if (m.Name == "AsTask" && ps.Length == 1 && ps[0].ParameterType.Name == "IAsyncOperation`1") { asTask = m; break; }
            }
            if (asTask == null) throw new Exception("AsTask not found");
            mgr = Await(tMgr.GetMethod("RequestAsync").Invoke(null, null), tMgr);
            if (mgr == null) throw new Exception("Windows didn't hand out the media session manager");
            Log.W("media session: ready");
        }
        catch (Exception ex) { mgr = null; Status = "Windows media sessions unavailable"; Log.W("media session: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); }
        return mgr != null;
    }
    static void Loop()
    {
        while (true)
        {
            Thread.Sleep(BarWanted ? 500 : 3000);
            if (!want && !BarWanted) continue;
            if (!Init()) { Thread.Sleep(BarWanted ? 3000 : 60000); lock (initGate) { tried = false; } continue; }
            try { if (BarWanted) { BarPoll(); barErrors = 0; } }
            catch (Exception ex) {
                if (++barErrors >= 3) { lock (initGate) { mgr = null; tried = false; } barErrors = 0; }
                if ((DateTime.UtcNow - lastBarError).TotalSeconds >= 15) {
                    lastBarError = DateTime.UtcNow; Log.W("media bar: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message));
                }
            }
            if (!want || (DateTime.Now - rpcAt).TotalMilliseconds < 2900) continue;
            rpcAt = DateTime.Now;
            try
            {
                string so = "", ar = "";
                object sessions = M(mgr, "GetSessions");
                foreach (object se in (System.Collections.IEnumerable)sessions)
                {
                    string app = Convert.ToString(P(se, "SourceAppUserModelId"));
                    if (app.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    object info = M(se, "GetPlaybackInfo");
                    if (Convert.ToString(P(info, "PlaybackStatus")) != "Playing") break;
                    object props = Await(M(se, "TryGetMediaPropertiesAsync"), tProps);
                    so = Convert.ToString(P(props, "Title")).Trim(); ar = Convert.ToString(P(props, "Artist")).Trim();
                    break;
                }
                lock (gate) { song = so; artist = ar; fresh = DateTime.Now; }
                Status = "ok";
            }
            catch (Exception ex) { Status = "media session: " + ex.Message; Log.W("media session: " + (ex.InnerException != null ? ex.InnerException.Message : ex.Message)); if (!BarWanted) Thread.Sleep(10000); }
        }
    }
}

// What Spotify is playing, read from the Spotify app's own window title ("Artist - Song") - no login,
// no Spotify API. Fallback when you're not logged in (or the account doesn't answer). Paused / ads / closed = nothing.
static class Spotify
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    public static void Now(out string song, out string artist)
    {
        string so = "", ar = "";
        HashSet<uint> pids = new HashSet<uint>();
        foreach (Process p in Process.GetProcessesByName("Spotify")) { pids.Add((uint)p.Id); p.Dispose(); }
        if (pids.Count > 0)
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                int n = GetWindowTextLength(h); if (n < 4) return true;
                StringBuilder sb = new StringBuilder(n + 1); GetWindowText(h, sb, n + 1);
                string t = sb.ToString(); int i = t.IndexOf(" - ");
                if (i <= 0 || t.StartsWith("Spotify") || t == "Advertisement") return true;
                ar = t.Substring(0, i).Trim(); so = t.Substring(i + 3).Trim();
                return false;
            }, IntPtr.Zero);
        song = so; artist = ar;
    }
    public static bool Used(RpcSettings r)
    {
        string all = (r.Details + r.State + r.GameDetails + r.GameState + r.LargeText + r.SmallText + r.B1Label + r.B2Label).ToLowerInvariant();
        return all.Contains("spotify>") || all.Contains("spotify}") || all.Contains("song>") || all.Contains("song}") || all.Contains("artist>") || all.Contains("artist}");
    }
}

class RpcForm : PWindow
{
    readonly RpcSettings s;
    PInput appId, det, sta, gdet, gsta, limg, ltxt, simg, stxt, b1l, b1u, b2l, b2u, spCid, timerTxt; PSwitch hide; PSeg type, timer, tabs, pvMode; Label err, spSt;
    readonly Panel[] pages = new Panel[4]; RpcPreview pv;
    static readonly int[] Types = { 0, 2, 3, 5 };
    public static string ExeStamp() { try { return File.GetLastWriteTime(System.Windows.Forms.Application.ExecutablePath).ToString("yyyy-MM-dd HH:mm"); } catch { return "?"; } }
    public RpcForm(RpcSettings settings) : base("Discord RPC", "What your Discord profile shows while CUTETOOL runs (Rich Presence, through the Discord app).   v" + TrayApp.VersionText + " \u2022 built " + RpcForm.ExeStamp(), 880, 612, false)
    {
        s = settings; TopMost = true;
        tabs = new PSeg(this, new string[] { "Status", "Pictures", "Buttons", "Spotify" }, 0, 20, 84, 520);
        for (int i = 0; i < pages.Length; i++) { pages[i] = new Panel(); pages[i].BackColor = Theme.Bg; pages[i].SetBounds(20, 128, 520, 420); pages[i].Visible = i == 0; Controls.Add(pages[i]); }
        tabs.Changed += delegate { for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == tabs.Selected; };

        // ---- Status
        Panel p = pages[0];
        PCard ca = new PCard(p, "Discord application", 0, 0, 520, 112);
        appId = new PInput(ca, s.AppId, 14, 38, 492, 34, false); appId.Cue = "Application ID (numbers only)";
        Ui.Text(ca, "Activity type", 14, 82, Theme.Muted, 8f, false);
        type = new PSeg(ca, new string[] { "Playing", "Listening", "Watching", "Competing" }, s.Type == 2 ? 1 : s.Type == 3 ? 2 : s.Type == 5 ? 3 : 0, 112, 76, 394);
        PCard cd = new PCard(p, "On the desktop", 0, 122, 520, 104);
        det = Field(cd, "Line 1", s.Details, 14, 240); sta = Field(cd, "Line 2", s.State, 266, 240);
        PCard cgm = new PCard(p, "While a game runs", 0, 236, 520, 140);
        gdet = Field(cgm, "Line 1", s.GameDetails, 14, 240); gsta = Field(cgm, "Line 2", s.GameState, 266, 240);
        hide = new PSwitch(cgm, "Show nothing while a game runs (only the game's own status)", s.HideInGame, 14, 100, 492);
        Ui.Wrap(p, "Placeholders: {game} {plan} {version} {lastfps}. Song: <spotify>, <song>, <artist>.", 4, 380, 512, 36, Theme.Muted, 8f);

        // ---- Pictures
        p = pages[1];
        PCard cl = new PCard(p, "Big picture", 0, 0, 520, 104);
        limg = Field(cl, "Art asset name or https:// image link", s.LargeImage, 14, 240); ltxt = Field(cl, "Hover text", s.LargeText, 266, 240);
        PCard cs = new PCard(p, "Small picture", 0, 114, 520, 104); cs.Hint = "the little badge on the big one";
        simg = Field(cs, "Art asset name or https:// image link", s.SmallImage, 14, 240); stxt = Field(cs, "Hover text", s.SmallText, 266, 240);
        Ui.Wrap(p, "Art assets: discord.com/developers \u203a your app \u203a Rich Presence \u203a Art Assets \u2013 type the name you gave the picture. A new upload can take a few minutes to show up.", 4, 228, 512, 40, Theme.Muted, 8f);

        // ---- Buttons
        p = pages[2];
        PCard c1 = new PCard(p, "Button 1", 0, 0, 520, 104);
        b1l = Field(c1, "Label (max 32)", s.B1Label, 14, 170); b1u = Field(c1, "Link", s.B1Url, 196, 310); b1u.Cue = "https://";
        PCard c2 = new PCard(p, "Button 2", 0, 114, 520, 104);
        b2l = Field(c2, "Label (max 32)", s.B2Label, 14, 170); b2u = Field(c2, "Link", s.B2Url, 196, 310); b2u.Cue = "https://";
        Ui.Wrap(p, "Leave a label empty for no button. Placeholders work in labels too. Discord shows the buttons to other people \u2013 not always on your own profile.", 4, 228, 512, 40, Theme.Muted, 8f);

        // ---- Spotify
        p = pages[3];
        PCard csp = new PCard(p, "Spotify account", 0, 0, 520, 262); csp.Hint = "optional \u2013 needs Spotify Premium";
        Ui.Text(csp, "Client ID", 14, 36, Theme.Muted, 8f, false);
        spCid = new PInput(csp, s.SpotifyClientId, 14, 54, 492, 34, false); spCid.Cue = "developer.spotify.com/dashboard \u203a Create app (Web API) \u203a Client ID";
        Ui.Text(csp, "Redirect URI \u2013 add exactly this to the Spotify app, then log in", 14, 96, Theme.Muted, 8f, false);
        PInput ru = new PInput(csp, SpotifyApi.Redirect, 14, 114, 384, 34, false); ru.ReadOnly = true;
        VButton cp = Ui.Button(csp, "Copy", 406, 115, 100, 32, false, null);
        cp.Click += delegate { try { Clipboard.SetText(SpotifyApi.Redirect); cp.Text = "Copied"; cp.Invalidate(); } catch { } };
        VButton spIn = Ui.Button(csp, "Log in to Spotify", 14, 162, 160, 36, true, null);
        Ui.Button(csp, "Log out", 182, 162, 100, 36, false, delegate { SpotifyApi.Logout(); spSt.Text = "Logged out \u2013 the song comes from Windows' media info."; });
        Ui.Button(csp, "Spotify dashboard", 290, 162, 160, 36, false, delegate { try { Process.Start("explorer.exe", "\"https://developer.spotify.com/dashboard\""); } catch { } });
        spSt = Ui.Wrap(csp, SpotifyApi.LoggedIn ? "Logged in \u2013 your song comes from your Spotify account." : "Not logged in \u2013 the song comes from Windows' media info.", 14, 210, 492, 40, Theme.Muted, 8.5f);
        Ui.Wrap(p, "Without a login the song is read from Windows' media info, which works with Spotify Free and most players. The account only makes it more reliable.", 4, 272, 512, 40, Theme.Muted, 8f);
        spIn.Click += delegate
        {
            string cid = spCid.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(cid, "^[0-9a-fA-F]{32}$")) { spSt.Text = "The Client ID is 32 letters/numbers (Spotify dashboard \u203a your app \u203a Settings)."; return; }
            spSt.Text = "Log in in the browser tab that opened (up to 3 minutes)\u2026"; spIn.Enabled = false;
            SpotifyApi.Login(cid, delegate(string e)
            {
                if (IsDisposed || !IsHandleCreated) { if (e.Length == 0) { s.SpotifyClientId = cid; s.Save(); } return; }
                BeginInvoke((MethodInvoker)delegate
                {
                    spIn.Enabled = true;
                    if (e.Length == 0) { s.SpotifyClientId = cid; s.Save(); spSt.Text = "Logged in \u2013 your song comes from your Spotify account."; }
                    else spSt.Text = e.Length > 120 ? e.Substring(0, 120) + "\u2026" : e;
                });
            });
        };

        // ---- right: live preview + activity
        PCard cv = new PCard(this, "Preview", 560, 84, 300, 236);
        pvMode = new PSeg(cv, new string[] { "Desktop", "In a game" }, 0, 14, 40, 272);
        pv = new RpcPreview(); pv.SetBounds(14, 84, 272, 136); cv.Controls.Add(pv);
        PCard cx = new PCard(this, "Activity", 560, 330, 300, 218);
        Ui.Text(cx, "Timer", 14, 36, Theme.Muted, 8f, false);
        timer = new PSeg(cx, new string[] { "Off", "Start", "Game", "Day", "Custom" }, Math.Max(0, Math.Min(4, s.Timer)), 14, 54, 272);
        Ui.Text(cx, "Custom time (H:MM), counts up from the moment you save", 14, 94, Theme.Muted, 8f, false);
        timerTxt = new PInput(cx, s.TimerText, 14, 112, 120, 34, false);
        Ui.Wrap(cx, "Start = since CuteTool started. Game = since the game started. Day = since midnight (at 2 pm it shows 14:00:00). Custom = the time you type. Off sends no time; Discord then draws its own.", 14, 152, 272, 60, Theme.Muted, 8f);

        cv.BringToFront(); cx.BringToFront();   // never hidden behind the artwork rail
        // ---- footer
        err = Ui.Wrap(this, "", 20, 562, 420, 36, Theme.Low, 8.5f);
        Ui.Button(this, "Defaults", 518, 560, 104, 36, false, delegate { Defaults(); });
        Ui.Button(this, "Cancel", 630, 560, 104, 36, false, delegate { Complete(DialogResult.Cancel); });
        Ui.Button(this, "Save", 742, 560, 118, 36, true, delegate { if (Apply()) Complete(DialogResult.OK); });

        foreach (PInput i in new PInput[] { det, sta, gdet, gsta }) i.Box.TextChanged += delegate { Preview(); };
        hide.Changed += delegate { Preview(); }; type.Changed += delegate { Preview(); }; timer.Changed += delegate { Preview(); }; pvMode.Changed += delegate { Preview(); };
        gdet.Box.GotFocus += delegate { pvMode.Selected = 1; }; gsta.Box.GotFocus += delegate { pvMode.Selected = 1; };
        det.Box.GotFocus += delegate { pvMode.Selected = 0; }; sta.Box.GotFocus += delegate { pvMode.Selected = 0; };
        Preview();
        Finish();
    }
    PInput Field(Control card, string label, string value, int x, int w)
    {
        Ui.Text(card, label, x, 36, Theme.Muted, 8f, false);
        return new PInput(card, value, x, 54, w, 34, false);
    }
    // sample values, so the preview reads like the real thing
    static string Sample(string t)
    {
        t = t ?? "";
        foreach (string[] kv in new string[][] { new string[] { "spotify", "Song name - Artist" }, new string[] { "song", "Song name" }, new string[] { "artist", "Artist" },
            new string[] { "game", "Fortnite" }, new string[] { "plan", "Low Latency" }, new string[] { "version", TrayApp.VersionText }, new string[] { "lastfps", "240 FPS" } })
            t = System.Text.RegularExpressions.Regex.Replace(t, "[<{]" + kv[0] + "[>}]", kv[1].Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return t;
    }
    void Preview()
    {
        bool game = pvMode.Selected == 1;
        pv.Shown = !(game && hide.Checked);
        pv.Status = "Only the game's own status shows while a game runs.";
        pv.Details = Sample(game ? gdet.Text : det.Text); pv.State = Sample(game ? gsta.Text : sta.Text);
        pv.Type = Types[type.Selected];
        pv.Start = timer.Selected == 0 ? DateTime.MinValue : DateTime.Now - (game && timer.Selected == 2 ? new TimeSpan(0, 23, 41) : new TimeSpan(1, 12, 5));
        pv.Invalidate();
    }
    void Defaults()
    {
        RpcSettings d = new RpcSettings();
        det.Text = d.Details; sta.Text = d.State; gdet.Text = d.GameDetails; gsta.Text = d.GameState; hide.Checked = d.HideInGame;
        limg.Text = d.LargeImage; ltxt.Text = d.LargeText; simg.Text = d.SmallImage; stxt.Text = d.SmallText; type.Selected = 0; timer.Selected = d.Timer; timerTxt.Text = d.TimerText;
        b1l.Text = ""; b1u.Text = ""; b2l.Text = ""; b2u.Text = "";
        err.Text = "";
    }
    bool Apply()
    {
        string id = appId.Text.Trim();
        if (id.Length > 0 && !RpcSettings.ValidId(id)) { err.Text = "The Application ID is a long number (17-20 digits)."; tabs.Selected = 0; return false; }
        foreach (PInput u in new PInput[] { b1u, b2u }) { string t = u.Text.Trim(); if (t.Length > 0 && !(t.StartsWith("https://") || t.StartsWith("http://"))) { err.Text = "Button links must start with https://"; tabs.Selected = 2; return false; } }
        s.AppId = id; s.Details = det.Text; s.State = sta.Text; s.GameDetails = gdet.Text; s.GameState = gsta.Text; s.HideInGame = hide.Checked;
        s.LargeImage = limg.Text.Trim(); s.LargeText = ltxt.Text; s.SmallImage = simg.Text.Trim(); s.SmallText = stxt.Text;
        int prevTimer = s.Timer; string prevText = s.TimerText;
        s.Type = Types[type.Selected]; s.Timer = timer.Selected;
        long secs = RpcSettings.ParseClock(timerTxt.Text);
        if (timer.Selected == 4 && secs < 0) { err.Text = "Custom time: type hours or hours:minutes, like 14 or 5:30."; return false; }
        if (secs >= 0 && timer.Selected == 4 && (timerTxt.Text.Trim() != prevText || s.TimerAnchor == 0 || prevTimer != 4))
            s.TimerAnchor = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds - secs;   // the clock reads the typed time right now, then counts up
        s.TimerText = timerTxt.Text.Trim().Length > 0 ? timerTxt.Text.Trim() : "0:00";
        s.B1Label = b1l.Text.Trim(); s.B1Url = b1u.Text.Trim(); s.B2Label = b2l.Text.Trim(); s.B2Url = b2u.Text.Trim();
        s.SpotifyClientId = spCid.Text.Trim();
        return true;
    }
}

// ---------------------------------------------------------------- latency check (DPC / ISR / ready time, ETW)
// ---------------------------------------------------------------- Latency check (DPC / ISR + scheduling)
// What xperf -a dpcisr ("Away Latency") does, built in: a short Windows kernel trace (ETW, the "NT
// Kernel Logger") of every DPC and interrupt (ISR), timed per driver, plus - from the scheduling guide -
// how long the game's threads sat READY waiting for a CPU (ready time), which says more than CPU %.
// System-wide trace only: no game process is opened or touched. Needs admin (PUPPYTOOL has it).
class LatencyDriver { public string Name; public bool Isr; public long Count; public double SumUs, MaxUs; public long Over100, Over500, Over1000;
    // quarter-octave histogram from 0.1 us: percentiles without keeping every event (within 19%)
    public readonly long[] Hist = new long[96];
    public static int Bin(double us) { return us <= 0.1 ? 0 : Math.Min(95, 1 + (int)(4 * Math.Log(us / 0.1, 2))); }
    public double Pct(double p) { long n = 0, want = (long)Math.Ceiling(Count * p); for (int i = 0; i < Hist.Length; i++) { n += Hist[i]; if (n >= want && n > 0) return Math.Min(MaxUs, 0.1 * Math.Pow(2, i / 4.0)); } return MaxUs; }
}
class WakeupEvidence { public int Tid, Cpu; public long Created, Count; public double MeanUs; }
class LatencyThread { public uint Tid; public long Switches, Migrations; public double RunUs; public string Core = ""; }
class LatencyProc { public int Pid; public string Name = ""; public long Waits; public double SumUs, MaxUs; }
class LatencyReport
{
    public string Error = ""; public int Seconds; public DateTime When = DateTime.Now; public long EventsLost;
    public List<LatencyDriver> Drivers = new List<LatencyDriver>();
    public double[] CpuDpcUs = new double[0];          // DPC + ISR time per logical processor
    public long DpcCount, IsrCount; public double MaxDpcUs, MaxIsrUs; public string MaxDpcDriver = "", MaxIsrDriver = "";
    public bool Sched; public string GameName = ""; public int GamePid;
    public long GameWaits; public double GameAvgUs, GameP95Us, GameP99Us, GameMaxUs;
    public List<LatencyProc> TopReady = new List<LatencyProc>();
    public long GameSwitches, GameMigrations; public List<LatencyThread> GameThreads = new List<LatencyThread>();
    public List<WakeupEvidence> Wakeups = new List<WakeupEvidence>();
    public string Verdict()
    {
        double m = Math.Max(MaxDpcUs, MaxIsrUs);
        return m < 250 ? "No long DPC/ISR observed" : m < 1000 ? "Short DPC/ISR spikes observed" : m < 2000 ? "Long DPC/ISR spike - investigate" : "Very long DPC/ISR - investigate " + (MaxDpcUs >= MaxIsrUs ? MaxDpcDriver : MaxIsrDriver);
    }
    public string Text()
    {
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("CUTETOOL latency check - " + When.ToString("yyyy-MM-dd HH:mm") + ", " + Seconds + " s");
        if (Error.Length > 0) { sb.AppendLine("ERROR: " + Error); return sb.ToString(); }
        sb.AppendLine("Verdict: " + Verdict());
        if(Sched&&GamePid>0)sb.AppendLine("Verified wakeup thread/core samples: "+Wakeups.Count);
        sb.AppendLine(string.Format(ci, "Highest DPC {0:0} us ({1}), highest ISR {2:0} us ({3})", MaxDpcUs, MaxDpcDriver, MaxIsrUs, MaxIsrDriver));
        sb.AppendLine(string.Format(ci, "{0:N0} DPCs, {1:N0} interrupts, {2} events lost", DpcCount, IsrCount, EventsLost));
        double totalDriverUs = 0; foreach (LatencyDriver d in Drivers) totalDriverUs += d.SumUs;
        sb.AppendLine(string.Format(ci, "Observed driver DPC/ISR execution total: {0:0.0} ms (sum of recorded routine durations; not total system latency).", totalDriverUs / 1000.0));
        sb.AppendLine();
        sb.AppendLine("Driver                      Type   Count      Max us   Avg us   P99 us    Total ms  Share   >100us  >500us  >1ms");
        foreach (LatencyDriver d in Drivers)
            sb.AppendLine(string.Format(ci, "{0,-27} {1,-5} {2,9:N0} {3,9:0.0} {4,8:0.0} {10,8:0.0} {5,10:0.0} {6,6:0.0}% {7,8:N0} {8,7:N0} {9,5:N0}", d.Name.Length > 27 ? d.Name.Substring(0, 27) : d.Name, d.Isr ? "ISR" : "DPC", d.Count, d.MaxUs, d.Count > 0 ? d.SumUs / d.Count : 0, d.SumUs / 1000.0, totalDriverUs > 0 ? d.SumUs * 100.0 / totalDriverUs : 0, d.Over100, d.Over500, d.Over1000, d.Pct(.99)));
        sb.AppendLine();
        sb.AppendLine("Per-driver total/share helps distinguish frequent short callbacks from fewer long callbacks. ETW duration is not the same as end-to-end frame latency.");
        sb.AppendLine("DPC + ISR time per CPU (ms):");
        for (int i = 0; i < CpuDpcUs.Length; i++) sb.AppendLine(string.Format(ci, "  CPU {0,2}: {1,8:0.0}", i, CpuDpcUs[i] / 1000));
        if (Sched)
        {
            sb.AppendLine();
            if (GamePid > 0)
                sb.AppendLine(string.Format(ci, "Ready time of {0} (time its threads waited for a free CPU): avg {1:0.0} us, p95 {2:0.0} us, p99 {3:0.0} us, max {4:0} us over {5:N0} waits", GameName, GameAvgUs, GameP95Us, GameP99Us, GameMaxUs, GameWaits));
            else sb.AppendLine("No game was running - ready time measured for all apps.");
            if (GameSwitches > 0)
            {
                sb.AppendLine(string.Format(ci, "{0}: {1:N0} context switches per second, {2:N0} core changes per second", GameName, GameSwitches / (double)Math.Max(1, Seconds), GameMigrations / (double)Math.Max(1, Seconds)));
                foreach (LatencyThread t in GameThreads) sb.AppendLine(string.Format(ci, "  TID {0,-7} {1,5:0}% of a CPU  {2,8:N0} switches/s  {3,7:N0} core changes/s  mostly on {4}", t.Tid, t.RunUs / 10000.0 / Math.Max(1, Seconds), t.Switches / (double)Math.Max(1, Seconds), t.Migrations / (double)Math.Max(1, Seconds), t.Core));
            }
            sb.AppendLine("Most ready time (waiting for a CPU):");
            foreach (LatencyProc p in TopReady) sb.AppendLine(string.Format(ci, "  {0,-28} {1,10:0.0} ms total, avg {2,7:0.0} us, max {3,7:0} us", p.Name, p.SumUs / 1000, p.Waits > 0 ? p.SumUs / p.Waits : 0, p.MaxUs));
        }
        return sb.ToString();
    }
}

static class LatencyTrace
{
    const string Logger = "NT Kernel Logger";
    static readonly Guid SystemTrace = new Guid("9e814aad-3204-11d2-9a82-006008a86939");
    static readonly Guid PerfInfo = new Guid("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    static readonly Guid ThreadG = new Guid("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint StartTraceW(out ulong handle, string name, IntPtr props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint ControlTraceW(ulong handle, string name, IntPtr props, uint code);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern ulong OpenTraceW(IntPtr logfile);
    [DllImport("advapi32.dll")] static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong handle);
    [DllImport("kernel32.dll")] static extern bool QueryPerformanceFrequency(out long f);
    [DllImport("psapi.dll", SetLastError = true)] static extern bool EnumDeviceDrivers([Out] IntPtr[] bases, uint cb, out uint needed);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] static extern uint GetDeviceDriverBaseNameW(IntPtr b, StringBuilder name, uint size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void RecordCb(IntPtr rec);

    public static volatile bool Running;
    static int traceGate;
    static readonly string Marker = Path.Combine(Config.Root, "latency-trace.running");

    static IntPtr Props(uint flags)
    {
        int size = 120 + 1024 * 2;
        IntPtr p = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
        Marshal.WriteInt32(p, 0, size);
        Marshal.Copy(SystemTrace.ToByteArray(), 0, new IntPtr(p.ToInt64() + 24), 16);
        Marshal.WriteInt32(p, 40, 1);              // ClientContext: QPC time stamps
        Marshal.WriteInt32(p, 44, 0x00020000);     // WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 48, 256);            // buffer KB
        Marshal.WriteInt32(p, 52, 64);             // min buffers
        Marshal.WriteInt32(p, 56, 512);            // max buffers
        Marshal.WriteInt32(p, 64, 0x00000100);     // EVENT_TRACE_REAL_TIME_MODE
        Marshal.WriteInt32(p, 68, 1);              // flush every second
        Marshal.WriteInt32(p, 72, (int)flags);
        Marshal.WriteInt32(p, 116, 120);           // LoggerNameOffset
        return p;
    }
    static void Stop(IntPtr p,ulong session) { if (p != IntPtr.Zero && session!=0) ControlTraceW(session, null, p, 1); }

    // ------- per-run state (one trace at a time)
    static long qpf; static Dictionary<ulong, LatencyDriver> byRoutine; static List<KeyValuePair<ulong, string>> modules;
    static Dictionary<string, LatencyDriver> drivers; static double[] cpu;
    static bool sched; static Dictionary<uint, int> threadPid; static Dictionary<uint, long> readyAt; static Dictionary<int, LatencyProc> procs;
    sealed class GThread { public long Sw, Mig, RunTicks; public int LastCpu = -1; public readonly Dictionary<int, long> On = new Dictionary<int, long>(); }
    static Dictionary<uint, GThread> gThreads; static long[] cpuSince; static uint[] cpuTid;
    static int gamePid; static List<float> gameWaits;
    static Dictionary<uint,long> wakeAt;
    static Dictionary<uint,Dictionary<int,WakeupEvidence>> wakeByCpu;
    static Dictionary<uint,long> initialThreads; static long dpcs, isrs;
    static long PerfLo, PerfHi, ThrLo, ThrHi;

    static void LoadModules()
    {
        modules = new List<KeyValuePair<ulong, string>>();
        try { Process.EnterDebugMode(); } catch { }
        uint need; IntPtr[] b = new IntPtr[2048];
        if (!EnumDeviceDrivers(b, (uint)(b.Length * IntPtr.Size), out need)) return;
        int n = (int)(need / IntPtr.Size);
        for (int i = 0; i < n && i < b.Length; i++)
        {
            StringBuilder sb = new StringBuilder(260);
            if (GetDeviceDriverBaseNameW(b[i], sb, 260) > 0) modules.Add(new KeyValuePair<ulong, string>((ulong)b[i].ToInt64(), sb.ToString()));
        }
        modules.Sort(delegate(KeyValuePair<ulong, string> x, KeyValuePair<ulong, string> y) { return x.Key.CompareTo(y.Key); });
    }
    static string ModuleOf(ulong a)
    {
        int lo = 0, hi = modules.Count - 1, best = -1;
        while (lo <= hi) { int mid = (lo + hi) / 2; if (modules[mid].Key <= a) { best = mid; lo = mid + 1; } else hi = mid - 1; }
        return best >= 0 ? modules[best].Value : (a == 0 ? "unknown" : "0x" + a.ToString("x"));
    }
    static void OnRecord(IntPtr r)
    {
        try
        {
            long g0 = Marshal.ReadInt64(r, 24), g1 = Marshal.ReadInt64(r, 32);
            int op = Marshal.ReadByte(r, 45);
            long ts = Marshal.ReadInt64(r, 16);
            IntPtr ud = Marshal.ReadIntPtr(r, 96); int ulen = Marshal.ReadInt16(r, 86) & 0xFFFF;
            if (g0 == PerfLo && g1 == PerfHi)
            {
                bool isr = op == 67 || op == 50;
                if (!(isr || op == 66 || op == 68 || op == 69) || ulen < 16) return;
                long start = Marshal.ReadInt64(ud, 0); ulong routine = (ulong)Marshal.ReadInt64(ud, 8);
                double us = (ts - start) * 1000000.0 / qpf;
                if (us < 0 || us > 1000000) return;
                LatencyDriver d;
                ulong key = routine ^ (isr ? 1UL : 0UL);
                if (!byRoutine.TryGetValue(key, out d))
                {
                    string m = ModuleOf(routine) + (isr ? "|isr" : "|dpc");
                    if (!drivers.TryGetValue(m, out d)) { d = new LatencyDriver(); d.Name = m.Substring(0, m.Length - 4); d.Isr = isr; drivers[m] = d; }
                    byRoutine[key] = d;
                }
                d.Count++; d.SumUs += us; d.Hist[LatencyDriver.Bin(us)]++; if (us > d.MaxUs) d.MaxUs = us;
                if (us > 100) d.Over100++; if (us > 500) d.Over500++; if (us > 1000) d.Over1000++;
                if (isr) isrs++; else dpcs++;
                int c = Marshal.ReadByte(r, 80); if (c < cpu.Length) cpu[c] += us;
                return;
            }
            if (!sched || g0 != ThrLo || g1 != ThrHi) return;
            if (op == 36 && ulen >= 16)          // CSwitch
            {
                uint nt = (uint)Marshal.ReadInt32(ud, 0), ot = (uint)Marshal.ReadInt32(ud, 4);
                int ostate = Marshal.ReadByte(ud, 14);
                long t0; int cp = Marshal.ReadByte(r, 80), tp;
                if (gamePid > 0 && cp < cpuTid.Length)
                {
                    GThread gt; if (cpuTid[cp] == ot && cpuSince[cp] > 0 && gThreads.TryGetValue(ot, out gt)) { gt.RunTicks += ts - cpuSince[cp]; long on; gt.On.TryGetValue(cp, out on); gt.On[cp] = on + ts - cpuSince[cp]; }
                    cpuTid[cp] = nt; cpuSince[cp] = ts;
                    if (threadPid.TryGetValue(nt, out tp) && tp == gamePid) { if (!gThreads.TryGetValue(nt, out gt)) { gt = new GThread(); gThreads[nt] = gt; } gt.Sw++; if (gt.LastCpu >= 0 && gt.LastCpu != cp) gt.Mig++; gt.LastCpu = cp; }
                }
                if (readyAt.TryGetValue(nt, out t0))
                {
                    readyAt.Remove(nt);
                    double us = (ts - t0) * 1000000.0 / qpf;
                    int pid; if (us >= 0 && us < 1000000 && threadPid.TryGetValue(nt, out pid) && pid != 0)
                    {
                        LatencyProc p; if (!procs.TryGetValue(pid, out p)) { p = new LatencyProc(); p.Pid = pid; procs[pid] = p; }
                        p.Waits++; p.SumUs += us; if (us > p.MaxUs) p.MaxUs = us;
                        if (pid == gamePid && gameWaits.Count < 4000000) gameWaits.Add((float)us);
                    }
                }
                long woke; if(wakeAt.TryGetValue(nt,out woke)) {
                    wakeAt.Remove(nt); long born; int owner; double wait=(ts-woke)*1000000.0/qpf;
                    if(wait>=0&&wait<1000000&&initialThreads.TryGetValue(nt,out born)&&threadPid.TryGetValue(nt,out owner)&&owner==gamePid&&cp<cpu.Length) {
                        Dictionary<int,WakeupEvidence> per; if(!wakeByCpu.TryGetValue(nt,out per)){per=new Dictionary<int,WakeupEvidence>();wakeByCpu[nt]=per;}
                        WakeupEvidence e;if(!per.TryGetValue(cp,out e)){e=new WakeupEvidence{Tid=(int)nt,Cpu=cp,Created=born};per[cp]=e;}e.Count++;e.MeanUs+=(wait-e.MeanUs)/e.Count;
                    }
                }
                if (ostate == 1 || ostate == 7) readyAt[ot] = ts;     // preempted: Ready / DeferredReady
            }
            else if (op == 50 && ulen >= 4)      // ReadyThread
            {
                uint t = (uint)Marshal.ReadInt32(ud, 0); if (!readyAt.ContainsKey(t)) readyAt[t] = ts;
                if(initialThreads.ContainsKey(t)&&!wakeAt.ContainsKey(t))wakeAt[t]=ts;
            }
            else if ((op == 1 || op == 3) && ulen >= 8)   // Thread start / rundown: ProcessId, ThreadId
            {
                uint id=(uint)Marshal.ReadInt32(ud,4); threadPid[id]=Marshal.ReadInt32(ud,0);
                if(op==1){initialThreads.Remove(id);wakeAt.Remove(id);wakeByCpu.Remove(id);}
            }
            else if(op==2&&ulen>=8){uint id=(uint)Marshal.ReadInt32(ud,4);threadPid.Remove(id);readyAt.Remove(id);initialThreads.Remove(id);wakeAt.Remove(id);wakeByCpu.Remove(id);}
        }
        catch { }
    }

    // blocks for `seconds` (call it on a worker thread). progress(0..100)
    public static LatencyReport Run(int seconds, bool withSched, int game, string gameName, Action<int> progress, Func<bool> cancel = null)
    {
        LatencyReport rep = new LatencyReport(); rep.Seconds = seconds; rep.Sched = withSched; rep.GamePid = game; rep.GameName = gameName;
        if (Interlocked.CompareExchange(ref traceGate,1,0)!=0) { rep.Error = "a check is already running"; return rep; }
        Running = true;
        IntPtr props = IntPtr.Zero, lf = IntPtr.Zero, name = IntPtr.Zero; ulong session = 0, h = ulong.MaxValue;
        RecordCb cb = OnRecord; bool owns=false; Thread pt=null; uint processResult=0;
        try
        {
            QueryPerformanceFrequency(out qpf);
            byte[] pg = PerfInfo.ToByteArray(), tg = ThreadG.ToByteArray();
            PerfLo = BitConverter.ToInt64(pg, 0); PerfHi = BitConverter.ToInt64(pg, 8); ThrLo = BitConverter.ToInt64(tg, 0); ThrHi = BitConverter.ToInt64(tg, 8);
            byRoutine = new Dictionary<ulong, LatencyDriver>(); drivers = new Dictionary<string, LatencyDriver>(); cpu = new double[Environment.ProcessorCount];
            sched = withSched; threadPid = new Dictionary<uint, int>(); readyAt = new Dictionary<uint, long>(); procs = new Dictionary<int, LatencyProc>();
            gThreads = new Dictionary<uint, GThread>(); cpuSince = new long[Math.Max(64, Environment.ProcessorCount)]; cpuTid = new uint[cpuSince.Length];
            gamePid = game; gameWaits = new List<float>(); dpcs = 0; isrs = 0;
            wakeAt=new Dictionary<uint,long>(); wakeByCpu=new Dictionary<uint,Dictionary<int,WakeupEvidence>>(); initialThreads=new Dictionary<uint,long>();
            if(withSched&&game>0)foreach(ThreadStat t in ThreadSnapshot.Of(game)){initialThreads[(uint)t.Tid]=t.CreateTime;threadPid[(uint)t.Tid]=game;}
            LoadModules();
            uint flags = 0x20 | 0x40;                         // DPC + INTERRUPT
            if (withSched) flags |= 0x10 | 0x800 | 0x02;      // CSWITCH + DISPATCHER (ReadyThread) + THREAD (thread -> process)
            props = Props(flags);
            uint err = StartTraceW(out session, Logger, props);
            if (err == 183) { rep.Error = "another program is using the Windows kernel trace (LatencyMon, WPR, Process Hacker?) - close it and try again"; return rep; }
            if (err != 0) { rep.Error = "could not start the kernel trace (error " + err + ")"; return rep; }
            owns=true; try { File.WriteAllText(Marker, DateTime.Now.ToString("o")); } catch { }
            lf = Marshal.AllocHGlobal(448); for (int i = 0; i < 448; i++) Marshal.WriteByte(lf, i, 0);
            name = Marshal.StringToHGlobalUni(Logger);
            Marshal.WriteIntPtr(lf, 8, name);
            Marshal.WriteInt32(lf, 28, 0x00000100 | 0x10000000 | 0x00001000);   // real time | event record | raw (QPC) time stamps
            Marshal.WriteIntPtr(lf, 424, Marshal.GetFunctionPointerForDelegate(cb));
            h = OpenTraceW(lf);
            if (h == ulong.MaxValue) { rep.Error = "could not open the kernel trace (error " + Marshal.GetLastWin32Error() + ")"; Stop(props,session); return rep; }
            ulong[] hs = new ulong[] { h };
            pt = new Thread(delegate() { processResult=ProcessTrace(hs,1,IntPtr.Zero,IntPtr.Zero); });
            pt.IsBackground = true; pt.Start();
            for (int i = 0; i < seconds * 10; i++) { Thread.Sleep(100); if(cancel!=null&&cancel()){rep.Error="trace cancelled";break;} if (progress != null && i % 5 == 0) progress(i * 10 / seconds); }
            Stop(props,session);
            rep.EventsLost = (long)(uint)Marshal.ReadInt32(props,88)+(uint)Marshal.ReadInt32(props,96)+(uint)Marshal.ReadInt32(props,100);
            if(!pt.Join(5000)){CloseTrace(h);h=ulong.MaxValue;pt.Join();rep.Error="trace consumer timeout";}
            if(h!=ulong.MaxValue){CloseTrace(h);h=ulong.MaxValue;}
            if(processResult!=0 && processResult!=1223)rep.Error="trace consumer error "+processResult;
            if(rep.Error.Length>0)return rep;
            // ---- results
            rep.DpcCount = dpcs; rep.IsrCount = isrs; rep.CpuDpcUs = cpu;
            rep.Drivers.AddRange(drivers.Values);
            rep.Drivers.Sort(delegate(LatencyDriver a, LatencyDriver b) { return b.MaxUs.CompareTo(a.MaxUs); });
            foreach (LatencyDriver d in rep.Drivers)
            {
                if (d.Isr && d.MaxUs > rep.MaxIsrUs) { rep.MaxIsrUs = d.MaxUs; rep.MaxIsrDriver = d.Name; }
                if (!d.Isr && d.MaxUs > rep.MaxDpcUs) { rep.MaxDpcUs = d.MaxUs; rep.MaxDpcDriver = d.Name; }
            }
            if (withSched)
            {
                Dictionary<int, string> names = new Dictionary<int, string>();
                foreach (Process p in Process.GetProcesses()) { try { names[p.Id] = p.ProcessName; } catch { } p.Dispose(); }
                List<LatencyProc> all = new List<LatencyProc>(procs.Values);
                foreach (LatencyProc p in all) { string n; p.Name = names.TryGetValue(p.Pid, out n) ? n : "pid " + p.Pid; }
                all.Sort(delegate(LatencyProc a, LatencyProc b) { return b.SumUs.CompareTo(a.SumUs); });
                for (int i = 0; i < all.Count && i < 8; i++) rep.TopReady.Add(all[i]);
                foreach (KeyValuePair<uint, GThread> k in gThreads)
                {
                    LatencyThread lt = new LatencyThread(); lt.Tid = k.Key; lt.Switches = k.Value.Sw; lt.Migrations = k.Value.Mig; lt.RunUs = k.Value.RunTicks * 1000000.0 / qpf; long bst = 0; foreach (KeyValuePair<int, long> o in k.Value.On) if (o.Value > bst) { bst = o.Value; lt.Core = "LP" + o.Key; }
                    rep.GameSwitches += lt.Switches; rep.GameMigrations += lt.Migrations; rep.GameThreads.Add(lt);
                }
                rep.GameThreads.Sort(delegate(LatencyThread a, LatencyThread b) { return b.RunUs.CompareTo(a.RunUs); }); if (rep.GameThreads.Count > 6) rep.GameThreads.RemoveRange(6, rep.GameThreads.Count - 6);
                if(rep.EventsLost==0&&game>0){Dictionary<int,long> live=new Dictionary<int,long>();foreach(ThreadStat t in ThreadSnapshot.Of(game))live[t.Tid]=t.CreateTime;foreach(var per in wakeByCpu.Values)foreach(WakeupEvidence e in per.Values){long born;if(live.TryGetValue(e.Tid,out born)&&born==e.Created)rep.Wakeups.Add(e);}}
                if (gameWaits.Count > 0)
                {
                    gameWaits.Sort(); double s = 0; foreach (float f in gameWaits) s += f;
                    rep.GameWaits = gameWaits.Count; rep.GameAvgUs = s / gameWaits.Count;
                    rep.GameP95Us = gameWaits[(int)(gameWaits.Count * 0.95)]; rep.GameP99Us = gameWaits[(int)(gameWaits.Count * 0.99)]; rep.GameMaxUs = gameWaits[gameWaits.Count - 1];
                }
            }
            if (progress != null) progress(100);
            return rep;
        }
        catch (Exception ex) { rep.Error = ex.Message; return rep; }
        finally
        {
            if(owns&&props!=IntPtr.Zero&&rep.Error.Length>0)Stop(props,session);
            if (h != ulong.MaxValue) CloseTrace(h);
            if(pt!=null&&pt.IsAlive)pt.Join();
            if (props != IntPtr.Zero) Marshal.FreeHGlobal(props);
            if (lf != IntPtr.Zero) Marshal.FreeHGlobal(lf);
            if (name != IntPtr.Zero) Marshal.FreeHGlobal(name);
            if(owns)try { File.Delete(Marker); } catch { }
            GC.KeepAlive(cb);
            byRoutine = null; drivers = null; threadPid = null; readyAt = null; procs = null; gameWaits = null;
            Running = false; Interlocked.Exchange(ref traceGate,0);
        }
    }
}

// summary cards + per-CPU bars of a latency report
class LatencyView : Control
{
    public LatencyReport Rep; public int Progress = -1; public string Status = "Pick a length and press Start. Play normally while it runs - alt-tab into your game.";
    public LatencyView() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = Theme.Bg; }
    static Color Grade(double us) { return us < 250 ? Color.FromArgb(90, 210, 140) : us < 1000 ? Color.FromArgb(240, 200, 80) : Theme.Low; }
    void Card(Graphics g, RectangleF r, string head, string big, string small, Color dot)
    {
        using (GraphicsPath p = Theme.Round(r, 10)) { using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p); using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p); }
        StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font hf = new Font("Segoe UI Semibold", 8f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(head, hf, mb, new RectangleF(r.X + 12, r.Y + 9, r.Width - 20, 16), sf);
        if (dot != Color.Empty) using (SolidBrush db = new SolidBrush(dot)) g.FillEllipse(db, r.X + 12, r.Y + 37, 9, 9);
        float x = r.X + (dot != Color.Empty ? 27 : 12);
        using (Font bf = new Font("Segoe UI Semibold", 14f)) using (SolidBrush tb = new SolidBrush(Theme.Text)) g.DrawString(big, bf, tb, new RectangleF(x, r.Y + 26, r.Right - x - 8, 28), sf);
        using (Font sfnt = new Font("Segoe UI", 8f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(small, sfnt, mb, new RectangleF(r.X + 12, r.Y + 58, r.Width - 20, 18), sf);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        float w = Width;
        if (Progress >= 0 && Progress < 100)
        {
            RectangleF tr = new RectangleF(0, 4, w - 1, 12);
            using (GraphicsPath p = Theme.Round(tr, 6)) using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p);
            RectangleF fr = new RectangleF(0, 4, Math.Max(12, (w - 1) * Progress / 100f), 12);
            using (GraphicsPath p = Theme.Round(fr, 6)) using (LinearGradientBrush lb = new LinearGradientBrush(tr, Theme.Low, Theme.Accent, 0f)) g.FillPath(lb, p);
        }
        using (Font f = new Font("Segoe UI", 9f)) using (SolidBrush mb = new SolidBrush(Theme.Muted)) g.DrawString(Status, f, mb, new RectangleF(0, 22, w, 20));
        if (Rep == null) return;
        if (Rep.Error.Length > 0) { using (Font f = new Font("Segoe UI Semibold", 10f)) using (SolidBrush rb = new SolidBrush(Theme.Low)) g.DrawString(Rep.Error, f, rb, new RectangleF(0, 48, w, 60)); return; }
        float cw = (w - 3 * 10) / 4f, y = 48;
        double worst = Math.Max(Rep.MaxDpcUs, Rep.MaxIsrUs);
        string vd = Rep.Verdict(); int dash = vd.IndexOf(" - ");
        Card(g, new RectangleF(0, y, cw, 84), "VERDICT", dash > 0 ? vd.Substring(0, dash) : vd, dash > 0 ? vd.Substring(dash + 3) : "", Grade(worst));
        Card(g, new RectangleF(cw + 10, y, cw, 84), "HIGHEST DPC", Rep.MaxDpcUs.ToString("0", ci) + " \u00b5s", Rep.MaxDpcDriver, Grade(Rep.MaxDpcUs));
        Card(g, new RectangleF(2 * (cw + 10), y, cw, 84), "HIGHEST ISR", Rep.MaxIsrUs.ToString("0", ci) + " \u00b5s", Rep.MaxIsrDriver, Grade(Rep.MaxIsrUs));
        if (!Rep.Sched) Card(g, new RectangleF(3 * (cw + 10), y, cw, 84), "GAME READY TIME", "off", "turn on 'Game ready time'", Color.Empty);
        else if (Rep.GamePid > 0 && Rep.GameWaits > 0) Card(g, new RectangleF(3 * (cw + 10), y, cw, 84), "READY TIME - " + Rep.GameName.ToUpperInvariant(), Rep.GameAvgUs.ToString("0.0", ci) + " \u00b5s avg", "p99 " + Rep.GameP99Us.ToString("0", ci) + " \u00b5s, max " + Rep.GameMaxUs.ToString("0", ci) + " \u00b5s", Rep.GameP99Us < 200 ? Color.FromArgb(90, 210, 140) : Rep.GameP99Us < 1000 ? Color.FromArgb(240, 200, 80) : Theme.Low);
        else Card(g, new RectangleF(3 * (cw + 10), y, cw, 84), "READY TIME", "no game", "measured for all apps (list below)", Color.Empty);
        // per-CPU DPC/ISR time: shows where the GPU and NIC interrupts land (core 0 = your GPU core)
        y += 100;
        using (Font hf = new Font("Segoe UI Semibold", 8f)) using (SolidBrush mb = new SolidBrush(Theme.Accent2)) g.DrawString("DPC + ISR TIME PER CPU", hf, mb, 0, y);
        double mx = 1; foreach (double v in Rep.CpuDpcUs) if (v > mx) mx = v;
        int n = Rep.CpuDpcUs.Length; if (n == 0) return;
        float bw = (w - (n - 1) * 4) / n, bh = 58, by = y + 20;
        using (Font lf = new Font("Segoe UI", 7f)) using (SolidBrush mb = new SolidBrush(Theme.Muted))
            for (int i = 0; i < n; i++)
            {
                float x = i * (bw + 4), h = (float)(Rep.CpuDpcUs[i] / mx * bh);
                using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, x, by, bw, bh);
                RectangleF br = new RectangleF(x, by + bh - Math.Max(1, h), bw, Math.Max(1, h));
                using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(x, by, bw, bh + 1), Theme.Accent, i == 0 ? Theme.Low : Theme.Accent2, 90f)) g.FillRectangle(lb, br);
                StringFormat c = new StringFormat(); c.Alignment = StringAlignment.Center;
                g.DrawString(i.ToString(), lf, mb, new RectangleF(x - 4, by + bh + 2, bw + 8, 14), c);
            }
    }
}

class LatencyForm : PWindow
{
    readonly TrayApp app; readonly LatencyView view = new LatencyView(); readonly ListView list = new ListView();
    readonly VButton b10, b30, b60, bSched, bStart, bSave, bFolder; int secs = 30; LatencyReport last;
    static readonly string Dir = Path.Combine(Config.Root, "latency");
    public LatencyForm(TrayApp a) : base("Latency check", "DPC / ISR time of every driver, and how long your game waits for a CPU. Sniffs out what makes it stutter.", 740, 690, true)
    {
        app = a;
        b10 = Btn("10 s", "quick look", 20, 86, 110); b30 = Btn("30 s", "recommended", 138, 86, 110); b60 = Btn("60 s", "a full fight", 256, 86, 110);
        b10.Click += delegate { Pick(10); }; b30.Click += delegate { Pick(30); }; b60.Click += delegate { Pick(60); };
        bSched = Btn("Game ready time", "scheduling check", 374, 86, 170); bSched.Toggle = true; bSched.On = true;
        bSched.Click += delegate { bSched.On = !bSched.On; bSched.Invalidate(); };
        bStart = Btn("Start", "", 552, 86, 168); bStart.Primary = true; bStart.Click += delegate { Start(); };
        view.Location = new Point(20, 146); view.Size = new Size(700, 270); Controls.Add(view);
        PCard lc = new PCard(this, "Drivers", 20, 424, 700, 200); lc.Hint = "and, with Game ready time on, the apps that waited longest for a CPU";
        list.Location = new Point(10, 34); list.Size = new Size(680, 156); list.View = View.Details; list.FullRowSelect = true; list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        list.BackColor = Theme.Card; list.ForeColor = Theme.Text; list.BorderStyle = BorderStyle.None; list.OwnerDraw = true; list.Font = new Font("Segoe UI", 9f);
        list.HandleCreated += delegate { Ui.DarkScroll(list); };
        list.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            using (Pen ln = new Pen(Theme.Line)) e.Graphics.DrawLine(ln, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, new Font("Segoe UI Semibold", 8.5f), new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), Theme.Accent2, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        };
        list.DrawItem += delegate(object s, DrawListViewItemEventArgs e) { };
        list.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
        {
            Color fg = Theme.Text;
            if (e.ColumnIndex == 3) { double v; if (double.TryParse(e.SubItem.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v)) fg = v < 250 ? Theme.Text : v < 1000 ? Color.FromArgb(240, 200, 80) : Theme.Low; }
            using (SolidBrush b = new SolidBrush(e.ItemIndex % 2 == 0 ? Theme.Card : Color.FromArgb(25, 23, 30))) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 8, e.Bounds.Height), fg, TextFormatFlags.VerticalCenter | (e.ColumnIndex >= 2 ? TextFormatFlags.Right : TextFormatFlags.Left) | TextFormatFlags.EndEllipsis);
        };
        foreach (string[] c in new string[][] { new string[] { "Driver", "190" }, new string[] { "Type", "60" }, new string[] { "Count", "80" }, new string[] { "Max \u00b5s", "80" }, new string[] { "Avg \u00b5s", "70" }, new string[] { ">100 \u00b5s", "70" }, new string[] { ">500 \u00b5s", "70" }, new string[] { ">1 ms", "60" } })
            list.Columns.Add(c[0], int.Parse(c[1]));
        lc.Controls.Add(list);
        bSave = Btn("Copy report", "to the clipboard", 20, 632, 170); bSave.Click += delegate { if (last != null) { try { Clipboard.SetText(last.Text()); view.Status = "Report copied."; view.Invalidate(); } catch { } } };
        bFolder = Btn("Reports folder", "every check is saved", 198, 632, 170); bFolder.Click += delegate { try { Directory.CreateDirectory(Dir); Process.Start("explorer.exe", "\"" + Dir + "\""); } catch { } };
        VButton bDirector = Btn("Thread Director", "current assignments", 376, 632, 170);
        bDirector.Click += delegate { MessageBox.Show(Booster.DirectorStatus(), "CuteTool - Thread Director", MessageBoxButtons.OK, MessageBoxIcon.Information); };
        Pick(30);
        Finish();
    }
    VButton Btn(string t, string sub, int x, int y, int w) { VButton b = new VButton(); b.Text = t; b.Sub = sub; b.Location = new Point(x, y); b.Size = new Size(w, 46); Controls.Add(b); return b; }
    void Pick(int s) { secs = s; b10.Selected = s == 10; b30.Selected = s == 30; b60.Selected = s == 60; b10.Invalidate(); b30.Invalidate(); b60.Invalidate(); }
    void Start()
    {
        if (LatencyTrace.Running) return;
        int gp = app.ActivePid; string gn = app.ActiveGame;
        bool sch = bSched.On;
        foreach (VButton b in new VButton[] { b10, b30, b60, bSched, bStart }) b.Enabled = false;
        list.Items.Clear(); view.Rep = null; view.Progress = 0;
        view.Status = "Recording " + secs + " s" + (gn.Length > 0 ? " - " + gn + " is running" : " - start a game now if you want its ready time") + ". Keep playing.";
        view.Invalidate();
        int s = secs;
        ThreadPool.QueueUserWorkItem(delegate
        {
            // the game may be started during the countdown - picked up at the start of the trace
            int pid = app.ActivePid; string name = app.ActiveGame;
            LatencyReport r = LatencyTrace.Run(s, sch, pid, name, delegate(int p) { try { BeginInvoke((MethodInvoker)delegate { view.Progress = p; view.Invalidate(); }); } catch { } });
            string file = "";
            try { Directory.CreateDirectory(Dir); file = Path.Combine(Dir, "latency-" + r.When.ToString("yyyyMMdd-HHmmss") + ".txt"); File.WriteAllText(file, r.Text()); } catch { }
            Log.W("latency check: " + (r.Error.Length > 0 ? r.Error : r.Verdict()));
            try { BeginInvoke((MethodInvoker)delegate { Show2(r); }); } catch { }
            app.Notify(r.Error.Length > 0 ? "Latency check failed: " + r.Error : "Latency check done: " + r.Verdict());
        });
    }
    void Show2(LatencyReport r)
    {
        last = r; view.Rep = r; view.Progress = -1;
        view.Status = r.Error.Length > 0 ? "The check did not run." : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:N0} DPCs and {1:N0} interrupts in {2} s{3}. Saved in the reports folder.", r.DpcCount, r.IsrCount, r.Seconds, r.EventsLost > 0 ? " (" + r.EventsLost + " events lost)" : "");
        list.BeginUpdate();
        foreach (LatencyDriver d in r.Drivers)
        {
            System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
            ListViewItem it = new ListViewItem(d.Name);
            it.SubItems.Add(d.Isr ? "ISR" : "DPC"); it.SubItems.Add(d.Count.ToString("N0", ci)); it.SubItems.Add(d.MaxUs.ToString("0.0", ci));
            it.SubItems.Add((d.Count > 0 ? d.SumUs / d.Count : 0).ToString("0.0", ci)); it.SubItems.Add(d.Over100.ToString("N0", ci)); it.SubItems.Add(d.Over500.ToString("N0", ci)); it.SubItems.Add(d.Over1000.ToString("N0", ci));
            list.Items.Add(it);
        }
        if (r.Sched && r.TopReady.Count > 0)
        {
            ListViewItem sep = new ListViewItem("\u2014 waiting for a CPU (ready time) \u2014"); for (int i = 0; i < 7; i++) sep.SubItems.Add(""); list.Items.Add(sep);
            foreach (LatencyProc p in r.TopReady)
            {
                System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
                ListViewItem it = new ListViewItem(p.Name); it.SubItems.Add("ready"); it.SubItems.Add(p.Waits.ToString("N0", ci)); it.SubItems.Add(p.MaxUs.ToString("0.0", ci));
                it.SubItems.Add((p.Waits > 0 ? p.SumUs / p.Waits : 0).ToString("0.0", ci)); it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add((p.SumUs / 1000).ToString("0.0", ci) + " ms");
                list.Items.Add(it);
            }
        }
        list.EndUpdate();
        foreach (VButton b in new VButton[] { b10, b30, b60, bSched, bStart }) b.Enabled = true;
        view.Invalidate();
    }
}

// ================================================================ CuteTool Intelligence (read-only diagnostics)
static class PuppyIntelligence
{
    sealed class ProcSample { public int Pid; public string Name; public TimeSpan Cpu; public long StartTicks; public double TotalPct, OneCorePct; }
    static string[] FirstRow(string query, string[] fields)
    {
        string[] values = new string[fields.Length];
        try
        {
            using (ManagementObjectSearcher q = new ManagementObjectSearcher(query))
            using (ManagementObjectCollection rows = q.Get())
                foreach (ManagementObject m in rows)
                {
                    try { for (int i = 0; i < fields.Length; i++) { object v = m[fields[i]]; values[i] = v == null ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); } }
                    finally { m.Dispose(); }
                    break;
                }
        }
        catch { }
        return values;
    }
    static List<string[]> Rows(string query, string[] fields, int limit)
    {
        List<string[]> result = new List<string[]>();
        try
        {
            using (ManagementObjectSearcher q = new ManagementObjectSearcher(query))
            using (ManagementObjectCollection rows = q.Get())
                foreach (ManagementObject m in rows)
                {
                    try
                    {
                        string[] values = new string[fields.Length];
                        for (int i = 0; i < fields.Length; i++) { object v = m[fields[i]]; values[i] = v == null ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }
                        result.Add(values);
                    }
                    finally { m.Dispose(); }
                    if (result.Count >= limit) break;
                }
        }
        catch { }
        return result;
    }
    static List<ProcSample> TopCpu()
    {
        Dictionary<int, ProcSample> before = new Dictionary<int, ProcSample>();
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                ProcSample x = new ProcSample(); x.Pid = p.Id; x.Name = p.ProcessName; x.Cpu = p.TotalProcessorTime;
                try { x.StartTicks = p.StartTime.ToUniversalTime().Ticks; } catch { x.StartTicks = 0; }
                before[x.Pid] = x;
            }
            catch { }
            finally { p.Dispose(); }
        }
        Stopwatch sw = Stopwatch.StartNew(); Thread.Sleep(1200); sw.Stop();
        double elapsed = Math.Max(1, sw.Elapsed.TotalMilliseconds);
        List<ProcSample> hot = new List<ProcSample>();
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                ProcSample old;
                if (!before.TryGetValue(p.Id, out old) || (old.Name.Equals("PUPPYTOOL", StringComparison.OrdinalIgnoreCase) || old.Name.Equals("CuteTool", StringComparison.OrdinalIgnoreCase))) continue;
                TimeSpan delta = p.TotalProcessorTime - old.Cpu;
                if (delta.TotalMilliseconds <= 0) continue;
                long start = 0; try { start = p.StartTime.ToUniversalTime().Ticks; } catch { }
                if (old.StartTicks != 0 && start != 0 && old.StartTicks != start) continue;
                ProcSample x = new ProcSample(); x.Pid = p.Id; x.Name = p.ProcessName;
                x.OneCorePct = delta.TotalMilliseconds * 100.0 / elapsed;
                x.TotalPct = x.OneCorePct / Math.Max(1, Environment.ProcessorCount);
                hot.Add(x);
            }
            catch { }
            finally { p.Dispose(); }
        }
        hot.Sort(delegate(ProcSample a, ProcSample b) { return b.TotalPct.CompareTo(a.TotalPct); });
        if (hot.Count > 6) hot.RemoveRange(6, hot.Count - 6);
        return hot;
    }
    static string LatestLatency(out string verdict)
    {
        verdict = "";
        try
        {
            string dir = Path.Combine(Config.Root, "latency");
            if (!Directory.Exists(dir)) return "No saved latency report yet. Run DPC / ISR latency while gaming to establish a baseline.";
            string[] files = Directory.GetFiles(dir, "latency-*.txt");
            if (files.Length == 0) return "No saved latency report yet. Run DPC / ISR latency while gaming to establish a baseline.";
            Array.Sort(files, delegate(string a, string b) { return File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)); });
            string[] lines = File.ReadAllLines(files[0]);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Path.GetFileName(files[0]) + " · " + File.GetLastWriteTime(files[0]).ToString("yyyy-MM-dd HH:mm"));
            foreach (string line in lines)
            {
                if (line.StartsWith("Verdict:", StringComparison.OrdinalIgnoreCase)) { verdict = line.Substring("Verdict:".Length).Trim(); sb.AppendLine(line); }
                else if (line.StartsWith("Highest DPC", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Ready time of", StringComparison.OrdinalIgnoreCase) || line.IndexOf("events lost", StringComparison.OrdinalIgnoreCase) >= 0) sb.AppendLine(line);
            }
            return sb.ToString().Trim();
        }
        catch (Exception ex) { return "Could not read the last latency report: " + ex.Message; }
    }
    public static string Scan(TrayApp app)
    {
        StringBuilder sb = new StringBuilder();
        List<string> recommendations = new List<string>();
        sb.AppendLine("CUTETOOL INTELLIGENCE");
        sb.AppendLine("Read-only system scan · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("No settings, priorities, affinities, services or drivers were changed.");
        sb.AppendLine();
        string[] os = FirstRow("SELECT Caption,Version,BuildNumber FROM Win32_OperatingSystem", new string[] { "Caption", "Version", "BuildNumber" });
        sb.AppendLine("WINDOWS");
        sb.AppendLine("  " + (os[0].Length > 0 ? os[0] : "Windows details unavailable") + (os[1].Length > 0 ? " · " + os[1] : "") + (os[2].Length > 0 ? " (build " + os[2] + ")" : ""));
        string[] cpu = FirstRow("SELECT Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor", new string[] { "Name", "NumberOfCores", "NumberOfLogicalProcessors" });
        sb.AppendLine();
        sb.AppendLine("CPU TOPOLOGY");
        sb.AppendLine("  " + (cpu[0].Length > 0 ? cpu[0].Trim() : "CPU name unavailable"));
        sb.AppendLine("  Physical cores: " + (cpu[1].Length > 0 ? cpu[1] : "unknown") + " · WMI logical processors: " + (cpu[2].Length > 0 ? cpu[2] : "unknown") + " · Windows-visible: " + Environment.ProcessorCount);
        string[] mem = FirstRow("SELECT TotalVisibleMemorySize,FreePhysicalMemory FROM Win32_OperatingSystem", new string[] { "TotalVisibleMemorySize", "FreePhysicalMemory" });
        double totalMb = 0, freeMb = 0;
        double.TryParse(mem[0], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out totalMb);
        double.TryParse(mem[1], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out freeMb);
        if (totalMb > 0) sb.AppendLine("  Memory: " + (totalMb / 1024.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " MB total · " + (freeMb / 1024.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " MB available (" + (freeMb * 100.0 / totalMb).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "% free)");
        sb.AppendLine();
        sb.AppendLine("GRAPHICS");
        List<string[]> gpus = Rows("SELECT Name,DriverVersion FROM Win32_VideoController", new string[] { "Name", "DriverVersion" }, 6);
        if (gpus.Count == 0) sb.AppendLine("  GPU information unavailable");
        foreach (string[] g in gpus) sb.AppendLine("  " + g[0] + (g[1].Length > 0 ? " · driver " + g[1] : ""));
        sb.AppendLine();
        sb.AppendLine("DEVICE HEALTH");
        List<string[]> errors = Rows("SELECT Name,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0", new string[] { "Name", "ConfigManagerErrorCode" }, 12);
        if (errors.Count == 0) sb.AppendLine("  No Plug and Play device error codes were reported by WMI (or this query was unavailable).");
        else
        {
            sb.AppendLine("  " + errors.Count + " device(s) reported a non-zero configuration code:");
            foreach (string[] e in errors) sb.AppendLine("  • " + e[0] + " · code " + e[1]);
            recommendations.Add("Review the listed device errors in Device Manager. PuppyTool will not reinstall or disable devices automatically.");
        }
        sb.AppendLine();
        sb.AppendLine("CURRENT SESSION");
        string plan = ""; try { plan = Power.Name(Power.Get()); } catch { }
        sb.AppendLine("  Power plan: " + (plan.Length > 0 ? plan : "could not be read"));
        sb.AppendLine("  Game: " + (app != null && app.ActiveGame.Length > 0 ? app.ActiveGame + " (PID " + app.ActivePid + ")" : "no game currently detected"));
        sb.AppendLine("  Thread Boost setting: " + (app != null && app.ThreadBoostEnabled ? "enabled" : app == null ? "not available in this test view" : "disabled") + " · runtime: " + (Booster.Active ? "active" : "idle"));
        sb.AppendLine();
        sb.AppendLine("BACKGROUND CPU SAMPLE");
        sb.AppendLine("  1.2-second process CPU sample · percentages normalized to all logical processors");
        List<ProcSample> hot = TopCpu();
        if (hot.Count == 0) sb.AppendLine("  No measurable process CPU activity in the sample.");
        foreach (ProcSample p in hot)
        {
            sb.AppendLine("  " + p.Name + " (PID " + p.Pid + "): " + p.TotalPct.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "% total CPU · " + p.OneCorePct.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "% of one logical processor");
            if (p.TotalPct >= 10.0) recommendations.Add(p.Name + " used " + p.TotalPct.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "% of total CPU during this short sample. Check whether it is expected before changing its priority.");
        }
        sb.AppendLine();
        sb.AppendLine("LATEST DPC / ISR EVIDENCE");
        string verdict;
        sb.AppendLine("  " + LatestLatency(out verdict).Replace("\n", "\n  "));
        if (verdict.Length == 0) recommendations.Add("Capture a 30–60 second DPC / ISR report while reproducing the game workload. The scan itself does not start an ETW trace.");
        else if (verdict.IndexOf("investigate", StringComparison.OrdinalIgnoreCase) >= 0) recommendations.Add("The last ETW report flagged long DPC/ISR execution. Inspect its per-driver totals and repeat the trace under the same workload before changing drivers.");
        sb.AppendLine();
        sb.AppendLine("THREAD DIRECTOR");
        string director = Booster.DirectorStatus();
        foreach (string line in director.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) sb.AppendLine("  " + line);
        if (app != null && app.ActiveGame.Length == 0) recommendations.Add("Run another scan with your game open to capture its active scheduling and background-process context.");
        sb.AppendLine();
        sb.AppendLine("RECOMMENDATIONS");
        if (recommendations.Count == 0) sb.AppendLine("  No actionable issue was identified by these checks. This is not a guarantee of zero latency or perfect driver health.");
        else for (int i = 0; i < recommendations.Count; i++) sb.AppendLine("  " + (i + 1) + ". " + recommendations[i]);
        sb.AppendLine();
        sb.AppendLine("Interpretation: this is a lightweight snapshot, not a gaming benchmark. DPC/ISR duration is not end-to-end frame latency; compare repeatable ETW captures and in-game frametime data before keeping a tweak.");
        return sb.ToString();
    }
}

class IntelligenceForm : PWindow
{
    readonly TrayApp app;
    readonly TextBox report = new TextBox();
    readonly VButton scan, latency, copy, save;
    public IntelligenceForm(TrayApp a) : base("CuteTool Intelligence", "Evidence-led diagnostics and recommendations · read-only scan", 820, 760, true)
    {
        app = a;
        PCard intro = new PCard(this, "SYSTEM INTELLIGENCE", 20, 82, 780, 66);
        Label note = new Label(); note.Text = "Scan hardware, device health, active processes, power mode and the latest latency evidence. Nothing is changed."; note.Location = new Point(14, 38); note.Size = new Size(748, 22); note.ForeColor = Theme.Muted; note.BackColor = Color.Transparent; note.Font = Ui.Reg(8.5f); intro.Controls.Add(note);
        report.Location = new Point(20, 160); report.Size = new Size(780, 510); report.Multiline = true; report.ReadOnly = true; report.WordWrap = true; report.ScrollBars = ScrollBars.Vertical;
        report.BackColor = Theme.Card; report.ForeColor = Theme.Text; report.BorderStyle = BorderStyle.FixedSingle; report.Font = Ui.Reg(8.5f); report.TabStop = false;
        report.Text = "Select Run scan to collect a lightweight system snapshot. The scan is read-only and takes approximately 1–3 seconds.";
        report.HandleCreated += delegate { Ui.DarkScroll(report); }; Controls.Add(report);
        scan = Btn("Run scan", "collect fresh evidence", 20, 682, 184); scan.Primary = true; scan.Click += delegate { RunScan(); };
        latency = Btn("DPC / ISR check", "measure during a game", 216, 682, 184); latency.Click += delegate { if (app == null) MessageBox.Show(this, "The latency check is unavailable in this UI preview.", "CuteTool"); else app.OpenPage("latency"); };
        copy = Btn("Copy report", "clipboard", 412, 682, 184); copy.Click += delegate { try { Clipboard.SetText(report.Text); } catch { } };
        save = Btn("Save report", "text file", 608, 682, 192); save.Click += delegate { SaveReport(); };
        Finish();
    }
    VButton Btn(string t, string sub, int x, int y, int w)
    {
        VButton b = new VButton(); b.Text = t; b.Sub = sub; b.Location = new Point(x, y); b.Size = new Size(w, 46); Controls.Add(b); return b;
    }
    void RunScan()
    {
        scan.Enabled = false; report.Text = "Scanning Windows hardware, device status and process activity...\r\nNo changes will be made.";
        ThreadPool.QueueUserWorkItem(delegate
        {
            string result;
            try { result = PuppyIntelligence.Scan(app); }
            catch (Exception ex) { result = "CuteTool Intelligence scan failed:\r\n" + ex.Message; Log.W("intelligence scan: " + ex); }
            try { BeginInvoke((MethodInvoker)delegate { report.Text = result; scan.Enabled = true; }); } catch { }
        });
    }
    void SaveReport()
    {
        using (SaveFileDialog d = new SaveFileDialog())
        {
            d.Title = "Save CuteTool Intelligence report"; d.Filter = "Text report|*.txt"; d.DefaultExt = "txt"; d.FileName = "PUPPYTOOL-Intelligence.txt";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try { File.WriteAllText(d.FileName, report.Text, Encoding.UTF8); }
            catch (Exception ex) { MessageBox.Show(this, "Could not save report:\r\n" + ex.Message, "CuteTool"); }
        }
    }
}

// ================================================================ tray customization (3.33.0)
// The media bar and TraySense, built into PUPPYTOOL. The sensor bar is a C# port of TraySense 1.2
// (github.com/DMTWEAKS/traysense, AGPL-3.0, by DMTWEAKS): same readings, same drawing (GDI text in
// Segoe UI Variable, Segoe Fluent Icons glyphs, 4x supersampled), same layout, graph, positions and
// speed test. PUPPYTOOL stays private - the AGPL asks for the source to be published if a modified
// version is ever shared, and TraySense's author asks for permission for closed-source use.
// Differences on purpose: text is always white, and nothing is read while a game runs.
class TraySettings
{
    public static readonly string FilePath = Path.Combine(Config.Root, "tray.json");
    public bool MediaOn = true, MediaArtist = true, MediaOnWinRustTaskbar = true;
    public int MediaPosition = 0, MediaSize = 1; // normalized position 0..1000; compact/normal/wide
    public bool SensorsOn = true;
    // TraySense's own settings (same meaning, same defaults)
    public int Mask = 95, Interval = Ts.RefreshMs, Mode = 0, Shift = 0, ShowOn = 0, Position = 0, Layout = 0;
    public bool SpeedTestOk = false;

    public static TraySettings Load()
    {
        TraySettings s = new TraySettings();
        try
        {
            if (File.Exists(FilePath))
            {
                Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(FilePath));
                foreach (System.Reflection.FieldInfo f in typeof(TraySettings).GetFields())
                {
                    if (f.IsStatic || !d.ContainsKey(f.Name) || d[f.Name] == null) continue;
                    try
                    {
                        if (f.FieldType == typeof(bool)) f.SetValue(s, Convert.ToBoolean(d[f.Name]));
                        else if (f.FieldType == typeof(int)) f.SetValue(s, Convert.ToInt32(d[f.Name]));
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex) { Log.W("tray settings: " + ex.Message); }
        s.MediaPosition = Math.Max(0, Math.Min(1000, s.MediaPosition));
        s.MediaSize = Math.Max(0, Math.Min(2, s.MediaSize));
        s.Mask &= (1 << Ts.N) - 1; if (s.Mask == 0) s.Mask = 95;
        s.Interval = Ts.RefreshMs; // migrate old per-user rates to the fixed 3-second cadence
        if (s.Mode < 0 || s.Mode > 1) s.Mode = 0;
        if (s.ShowOn < 0 || s.ShowOn > 2) s.ShowOn = 0;
        if (s.Position < 0 || s.Position > 2) s.Position = 0;
        if (s.Layout < 0 || s.Layout > 2) s.Layout = 0;
        return s;
    }
    public void Save()
    {
        try
        {
            Interval = Ts.RefreshMs;
            Dictionary<string, object> d = new Dictionary<string, object>();
            foreach (System.Reflection.FieldInfo f in typeof(TraySettings).GetFields()) if (!f.IsStatic) d[f.Name] = f.GetValue(this);
            Directory.CreateDirectory(Config.Root);
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d));
        }
        catch (Exception ex) { Log.W("tray settings save: " + ex.Message); }
    }
}

// A borderless per-pixel-alpha window docked into the taskbar. Subclasses draw a bitmap and say
// where it goes; this class does the docking, the placement and the push to the screen.
class TaskbarWidget : Form
{
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] protected static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll")] protected static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] protected static extern bool GetWindowRect(IntPtr hWnd, out WRECT r);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref WSIZE psize, IntPtr hdcSrc, ref WPOINT pptSrc, int crKey, ref BLEND pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONINFO mi);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [StructLayout(LayoutKind.Sequential)] public struct WRECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct WPOINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct WSIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] struct MONINFO { public int cbSize; public WRECT rcMonitor; public WRECT rcWork; public uint dwFlags; }

    public bool Docked, Floating; IntPtr dockedTo; bool pushOk = true;
    protected int BarW = 10, BarH = 10;
    public TaskbarWidget(string title)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Text = title; Size = new Size(10, 10);
    }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; return cp; }   // LAYERED | TOOLWINDOW | NOACTIVATE
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    public static IntPtr Taskbar() { return FindWindow("Shell_TrayWnd", null); }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static bool IsRustAnchor(IntPtr h)
    {
        if(h==IntPtr.Zero||!IsWindow(h))return false;
        StringBuilder cls=new StringBuilder(64);GetClassName(h,cls,cls.Capacity);
        if(!cls.ToString().Equals("topbar",StringComparison.OrdinalIgnoreCase))return false;
        uint pid;GetWindowThreadProcessId(h,out pid);
        try { using(Process p=Process.GetProcessById((int)pid))return p.ProcessName.Equals("topbar",StringComparison.OrdinalIgnoreCase); }catch{return false;}
    }
    public static IntPtr MediaAnchor()
    {
        IntPtr rust=FindWindow("topbar",null);
        if(IsRustAnchor(rust))return rust;
        return Look.RustActive?IntPtr.Zero:Taskbar();
    }
    protected virtual IntPtr Anchor() { return Taskbar(); }
    public bool DockIn()
    {
        IntPtr tb = Anchor();
        if (tb == IntPtr.Zero) return false;
        dockedTo = tb;
        // WinRust has a layered top-level bar; do not reparent into it.
        if (IsRustAnchor(tb) && this is MediaWidget) { Floating = true; TopMost = true; return true; }
        long style = GetWindowLongPtr(Handle, -16).ToInt64();
        style = (style & ~0x80000000L) | 0x40000000L;                  // -WS_POPUP +WS_CHILD
        SetWindowLongPtr(Handle, -16, new IntPtr(style));
        SetParent(Handle, tb);
        dockedTo = tb; Docked = GetParent(Handle) == tb;
        if (!Docked && this is MediaWidget) { Undock(); return true; }
        return Docked;
    }
    // Explorer or WinRust restarted, or ownership changed.
    public bool DockLost() { IntPtr anchor = Anchor(); return (Docked || Floating) && (!IsWindow(dockedTo) || (anchor != IntPtr.Zero && anchor != dockedTo)); }
    public bool TaskbarVisible() { IntPtr tb = Anchor(); return tb != IntPtr.Zero && IsWindowVisible(tb); }

    // taskbar size; false for a vertical or missing taskbar
    public static bool TaskbarSize(out int w, out int h)
    {
        w = 0; h = 0; WRECT r;
        IntPtr tb = Taskbar();
        if (tb == IntPtr.Zero || !GetWindowRect(tb, out r)) return false;
        w = r.Right - r.Left; h = r.Bottom - r.Top;
        return w > 0 && h > 0 && h < w;
    }
    protected bool AnchorSize(out int w, out int h)
    {
        w = h = 0; WRECT r;
        IntPtr tb = Anchor();
        if (tb == IntPtr.Zero || !IsWindowVisible(tb) || !GetWindowRect(tb, out r)) return false;
        w = r.Right-r.Left; h = r.Bottom-r.Top;
        return w > 0 && h >= 22 && h < w;
    }
    // left edge of the notification area, in taskbar coordinates (-1 = unknown)
    public static int NotifyLeft()
    {
        IntPtr tb = Taskbar(); WRECT t, n;
        if (tb == IntPtr.Zero || !GetWindowRect(tb, out t)) return -1;
        IntPtr nw = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
        if (nw == IntPtr.Zero || !GetWindowRect(nw, out n) || n.Right <= n.Left) return -1;
        int x = n.Left - t.Left;
        return x > 0 && x < t.Right - t.Left ? x : -1;
    }
    protected void MoveTo(int x, int y, int w, int h)
    {
        bool resized = w != BarW || h != BarH;
        BarW = w; BarH = h;
        if (Floating)
        {
            WRECT t; IntPtr tb = Anchor();
            if (tb != IntPtr.Zero && GetWindowRect(tb, out t)) { x += t.Left; y += t.Top; }
            WRECT prior;
            bool moved=!Visible || !GetWindowRect(Handle,out prior) || prior.Left!=x || prior.Top!=y || prior.Right-prior.Left!=w || prior.Bottom-prior.Top!=h;
            if(moved)SetWindowPos(Handle,new IntPtr(-1),x,y,w,h,0x0010); // TOPMOST, NOACTIVATE
            else if(tb!=IntPtr.Zero&&IsRustAnchor(tb)){
                // Keep the media on the bar even if WinRust raises its own window, without forcing a z-order update every poll.
                IntPtr above=GetWindow(Handle,3);
                for(int n=0;above!=IntPtr.Zero&&n<128;n++,above=GetWindow(above,3)){
                    if(above==tb){SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x0010|0x0001|0x0002);break;}
                }
            }
        }
        else SetWindowPos(Handle, IntPtr.Zero, x, y, w, h, 0x0010 | 0x0004);   // NOACTIVATE | NOZORDER
        if (resized) Render();
    }
    // Windows refused a layered child window: float above the taskbar instead (hidden for fullscreen apps)
    void Undock()
    {
        SetParent(Handle, IntPtr.Zero);
        long style = GetWindowLongPtr(Handle, -16).ToInt64();
        style = (style & ~0x40000000L) | 0x80000000L;
        SetWindowLongPtr(Handle, -16, new IntPtr(style));
        long ex = GetWindowLongPtr(Handle, -20).ToInt64() | 0x00000008L;
        SetWindowLongPtr(Handle, -20, new IntPtr(ex));
        Docked = false; Floating = true; dockedTo = Anchor();
        Log.W("tray: " + Text + " can't be docked into the taskbar - floating above it instead");
    }
    // floating only: hidden while something is fullscreen (docked bars are hidden by Windows itself)
    public bool BlockedByFullscreen() { return Floating && (IsRustAnchor(Anchor()) ? RustFullscreen(Anchor()) : FullscreenActive()); }
    // WinRust appbars can cause Explorer's global notification state to report fullscreen while desktop apps open.
    // Hide only when a real foreground window covers this bar's monitor; never overlay a running game.
    static bool RustFullscreen(IntPtr anchor)
    {
        IntPtr fg=GetForegroundWindow(); if(fg==IntPtr.Zero||fg==anchor||IsZoomed(fg))return false;
        StringBuilder c=new StringBuilder(64); GetClassName(fg,c,c.Capacity);
        if(c.ToString()=="Progman"||c.ToString()=="WorkerW"||c.ToString()=="Shell_TrayWnd"||IsRustAnchor(fg))return false;
        IntPtr mon=MonitorFromWindow(anchor,2); if(mon==IntPtr.Zero||MonitorFromWindow(fg,2)!=mon)return false;
        WRECT r;MONINFO mi=new MONINFO();mi.cbSize=Marshal.SizeOf(typeof(MONINFO));
        if(!GetWindowRect(fg,out r)||!GetMonitorInfo(mon,ref mi))return false;
        return r.Left<=mi.rcMonitor.Left+1&&r.Top<=mi.rcMonitor.Top+1&&r.Right>=mi.rcMonitor.Right-1&&r.Bottom>=mi.rcMonitor.Bottom-1;
    }
    public virtual void Render() { }
    public virtual bool Place() { return false; }

    protected void Push(Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hb = bmp.GetHbitmap(Color.FromArgb(0)); old = SelectObject(mem, hb);
            WSIZE sz = new WSIZE(); sz.CX = bmp.Width; sz.CY = bmp.Height; WPOINT src = new WPOINT();
            BLEND bf = new BLEND(); bf.SourceConstantAlpha = 255; bf.AlphaFormat = 1;
            pushOk = UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref sz, mem, ref src, 0, ref bf, 2);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (hb != IntPtr.Zero) DeleteObject(hb);
            DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
        }
        if (!pushOk && Docked) { Undock(); Place(); }
    }
    public bool PushOk { get { return pushOk; } }

    // a fullscreen app / game in front (used to pause the sensor and battery reads)
    public static bool FullscreenActive()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            StringBuilder sb = new StringBuilder(64); GetClassName(fg, sb, 64); string c = sb.ToString();
            if (c == "topbar") return false;
            if (!IsZoomed(fg) && c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd")
            {
                WRECT r; MONINFO mi = new MONINFO(); mi.cbSize = Marshal.SizeOf(typeof(MONINFO));
                if (GetWindowRect(fg, out r) && GetMonitorInfo(MonitorFromWindow(fg, 2), ref mi) &&
                    r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom)
                {
                    uint pid; GetWindowThreadProcessId(fg, out pid);
                    return !GameDetect.FromWinRust(GameDetect.PathOf((int)pid));
                }
            }
        }
        int s; if (SHQueryUserNotificationState(out s) != 0) return false;
        return s == 3 || s == 4;
    }

    // white text / icons with a dark outline: readable on any wallpaper and taskbar colour
    public static void Outlined(Graphics g, GraphicsPath p, float s, Color fill)
    {
        using (Pen outer = new Pen(Color.FromArgb(70, 0, 0, 0), 5f * s))
        using (Pen inner = new Pen(Color.FromArgb(190, 0, 0, 0), 2.6f * s))
        using (SolidBrush b = new SolidBrush(fill))
        {
            outer.LineJoin = LineJoin.Round; inner.LineJoin = LineJoin.Round;
            g.DrawPath(outer, p); g.DrawPath(inner, p); g.FillPath(b, p);
        }
    }
    public static string FontName(string want, string fallback)
    {
        try { using (FontFamily f = new FontFamily(want)) return f.Name; } catch { return fallback; }
    }
}

// ---------------------------------------------------------------- media bar (was CuteOS-MediaBar.ps1)
class MediaWidget : TaskbarWidget
{
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public TraySettings S;
    string title = "", artist = ""; bool playing, has;
    int hover, zPrevL, zPrevR, zPlayR, zNextR;
    bool dragging; int dragGrab; bool rustPill; // true while drawn inline on WinRust
    protected override IntPtr Anchor() { return MediaAnchor(); }
    // Choose the closest valid position without covering occupied sections.
    public static bool FitMedia(int tw, int desired, int width, int minWidth, List<Rectangle> slots, out int x, out int w)
    {
        x = w = 0; int best = int.MaxValue;
        foreach (Rectangle r in slots) {
            int left = Math.Max(0, r.Left), right = Math.Min(tw, r.Right);
            int fit = Math.Min(width, right-left);
            if (fit < minWidth) continue;
            int at = Math.Max(left, Math.Min(right-fit, desired));
            int dist = Math.Abs(at-desired);
            if (dist < best || (dist == best && fit > w)) { best = dist; x = at; w = fit; }
        }
        return w > 0;
    }
    readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
    public MediaWidget(TraySettings s) : base("CUTETOOL Media Bar")
    {
        S = s;
        t.Interval = 500; t.Tick += delegate { Poll(); };
    }
    public void Begin() { MediaSession.BarWanted = true; t.Start(); Poll(); }
    protected override void Dispose(bool disposing) { if (disposing) { t.Stop(); t.Dispose(); MediaSession.BarWanted = false; } base.Dispose(disposing); }
    void Poll()
    {
        string ti, ar; bool pl;
        bool h = MediaSession.Bar(out ti, out ar, out pl);
        bool changed = h != has || ti != title || ar != artist || pl != playing;
        has = h; title = ti; artist = ar; playing = pl;
        if (has && TaskbarVisible() && Place()) { if (changed || !Visible) Render(); if (!Visible) Show(); }
        else if (Visible) Hide();
    }
    // Geometry is relative to the real bar and monitor, including negative secondary-screen coordinates.
    // Inline is the default. Adjacent placement remains a manual fallback if a user's custom bar is crowded.
    public static bool RustPlacement(Rectangle bar, Rectangle screen, int desired, int width, int height, bool inline, out Rectangle result)
    {
        result=Rectangle.Empty;
        if(bar.Width<bar.Height||bar.Height<22||width<145||height<22||screen.Width<145)return false;
        Rectangle visible=Rectangle.Intersect(bar,screen);
        if(visible.Height<bar.Height/2||visible.Width<145)return false;
        int left=Math.Max(bar.Left,screen.Left)+4, right=Math.Min(bar.Right,screen.Right)-4;
        int w=Math.Min(width,right-left);if(w<145)return false;
        int x=Math.Max(left,Math.Min(right-w,bar.Left+desired)), y;
        if(inline){
            if(height>visible.Height)return false;
            y=bar.Top+(bar.Height-height)/2;
            if(y<visible.Top||y+height>visible.Bottom)return false;
        }else{
            bool lower=bar.Top+bar.Height/2>=screen.Top+screen.Height/2;
            y=lower?bar.Top-height-4:bar.Bottom+4;
        }
        if(y<screen.Top||y+height>screen.Bottom)return false;
        result=new Rectangle(x-bar.Left,y-bar.Top,w,height);return true;
    }
    public static bool BesideRust(Rectangle bar, Rectangle screen, int desired, int width, int height, out Rectangle result)
    {
        return RustPlacement(bar,screen,desired,width,height,false,out result);
    }
    public override bool Place()
    {
        int tw,th; if(!AnchorSize(out tw,out th)||TrayHost.GameRunning||BlockedByFullscreen())return false;
        IntPtr anchor=Anchor();WRECT tr;if(!GetWindowRect(anchor,out tr))return false;
        int h=Math.Max(22,th-4),target=Math.Max(170,h*(S.MediaSize==0?5:S.MediaSize==2?10:8));
        int desired=dragging?System.Windows.Forms.Cursor.Position.X-tr.Left-dragGrab:(int)((long)Math.Max(0,tw-target)*S.MediaPosition/1000);
        bool rust=IsRustAnchor(anchor);
        if(rust){
            Rectangle bar=Rectangle.FromLTRB(tr.Left,tr.Top,tr.Right,tr.Bottom), screen=Screen.FromHandle(anchor).Bounds, r;
            if(!RustPlacement(bar,screen,desired,target,h,S.MediaOnWinRustTaskbar,out r))return false;
            bool changed=rustPill!=S.MediaOnWinRustTaskbar;rustPill=S.MediaOnWinRustTaskbar;
            MoveTo(r.X,r.Y,r.Width,r.Height);if(changed)Render();return true;
        }
        rustPill=false;
        List<Rectangle> slots=TrayHost.MediaSlots(anchor,tw,th,false);int x,w;
        if(!FitMedia(tw,desired,target,Math.Max(145,h*4),slots,out x,out w))return false;
        MoveTo(x,(th-h)/2,w,h);return true;
    }
    public override void Render()
    {
        int w = BarW, h = BarH; if (w < 20 || h < 10) return;
        using (Bitmap bmp = Picture(w, h)) Push(bmp);
    }
    public void TestSet(string ti, string ar, bool pl, bool rust = false) { title = ti; artist = ar; playing = pl; has = true; rustPill=rust; }   // CI
    // crisp text on a transparent layered bitmap: hinted grayscale anti-aliasing, whole-pixel positions, 1 px shadow
    // 3.40.51: Windows' own hinted text (GDI, like the taskbar) instead of GDI+ grayscale. GDI can't draw onto a
    // see-through bitmap, so the text is drawn white-on-black once, its coverage becomes exact per-pixel alpha,
    // and it is laid over the bar with a thin crisp halo + soft 1 px shadow (the old GDI+ rim made the edges muddy).
    static void CrispText(Bitmap dst, Graphics g, string text, Font f, RectangleF r, StringFormat sf, int alpha)
    {
        if (string.IsNullOrEmpty(text)) return;
        Rectangle rr = Rectangle.Round(r); rr.Intersect(new Rectangle(0, 0, dst.Width, dst.Height));
        if (rr.Width <= 0 || rr.Height <= 1) return;
        int w = rr.Width, h = rr.Height; byte[] cov = new byte[w * h];
        using (Bitmap m = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        {
            using (Graphics mg = Graphics.FromImage(m))
            {
                mg.Clear(Color.Black);
                TextFormatFlags fl = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                fl |= sf.Alignment == StringAlignment.Center ? TextFormatFlags.HorizontalCenter : sf.Alignment == StringAlignment.Far ? TextFormatFlags.Right : TextFormatFlags.Left;
                TextRenderer.DrawText(mg, text, f, new Rectangle(0, 0, w, h), Color.White, Color.Black, fl);
            }
            System.Drawing.Imaging.BitmapData d = m.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            byte[] raw = new byte[d.Stride * h]; Marshal.Copy(d.Scan0, raw, 0, raw.Length); m.UnlockBits(d);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * d.Stride + x * 3;
                    int c = Math.Max(raw[i], Math.Max(raw[i + 1], raw[i + 2]));   // ClearType sub-pixels -> strongest channel = full stem coverage
                    cov[y * w + x] = (byte)c;
                }
        }
        g.Flush(FlushIntention.Sync);
        System.Drawing.Imaging.BitmapData t = dst.LockBits(rr, System.Drawing.Imaging.ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        byte[] px = new byte[t.Stride * h]; Marshal.Copy(t.Scan0, px, 0, px.Length);
        float ta = alpha / 255f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * t.Stride + x * 4;
                // thin crisp halo (strongest neighbour, 1 px around) keeps white text readable over light wallpapers;
                // plus a soft 1 px drop shadow. Both come from the hinted glyph shape, so the edges stay sharp.
                int halo = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int yy = y + dy, xx = x + dx;
                        if (yy >= 0 && yy < h && xx >= 0 && xx < w && cov[yy * w + xx] > halo) halo = cov[yy * w + xx];
                    }
                int drop = y > 0 ? cov[(y - 1) * w + x] : 0;
                Over(px, i, 0, Math.Max(halo / 255f * 0.40f, drop / 255f * 0.50f) * ta);
                Over(px, i, 255, cov[y * w + x] / 255f * ta);
            }
        Marshal.Copy(px, 0, t.Scan0, px.Length); dst.UnlockBits(t);
    }
    // straight-alpha "source over" of a grey level v with opacity a
    static void Over(byte[] p, int i, int v, float a)
    {
        if (a <= 0f) return;
        float da = p[i + 3] / 255f, oa = a + da * (1f - a);
        for (int c = 0; c < 3; c++) p[i + c] = (byte)Math.Min(255f, (v * a + p[i + c] * da * (1f - a)) / oa + 0.5f);
        p[i + 3] = (byte)Math.Min(255f, oa * 255f + 0.5f);
    }
    public Bitmap Picture(int w, int h)
    {
        Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                // Inline WinRust leaves unused space genuinely click-through, so a long transparent
                // rectangle cannot swallow clicks on nearby taskbar buttons. Only the media hit targets
                // receive an imperceptible 1/255 alpha; other engines retain the existing drag surface.
                g.Clear(Color.FromArgb(rustPill?0:1, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float s = h / 40f, cy = h / 2f, gap = 30f * s, r0 = 13f * s, pad = 6f * s;
                string ar = S.MediaArtist ? artist : "";
                using (FontFamily famT = new FontFamily(FontName("Segoe UI Semibold", "Segoe UI")))
                using (FontFamily famA = new FontFamily("Segoe UI"))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    sf.Trimming = StringTrimming.EllipsisCharacter; sf.LineAlignment = StringAlignment.Center;
                    float sizeT = (float)Math.Round(Math.Max(12f, 14.5f * s)), sizeA = (float)Math.Round(Math.Max(10.5f, 12f * s));   // ~15% smaller, whole pixel sizes
                    float ctrlW = gap * 2 + r0 * 2, textMax = w - ctrlW - 14f * s - pad * 2, textW;
                    using (Font ft = new Font(famT, sizeT, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (Font fa = new Font(famA, sizeA, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        TextFormatFlags mf = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;   // same renderer as CrispText
                        textW = TextRenderer.MeasureText(title, ft, Size.Empty, mf).Width;
                        if (ar.Length > 0) textW = Math.Max(textW, TextRenderer.MeasureText(ar, fa, Size.Empty, mf).Width);
                    }
                    textW = Math.Max(1f, Math.Min(textW + 4f, textMax));
                    float x0 = pad + r0;
                    float[] cx = new float[] { x0, x0 + gap, x0 + gap * 2 };
                    zPrevL = (int)(cx[0] - r0); zPrevR = (int)(cx[0] + gap / 2); zPlayR = (int)(cx[1] + gap / 2); zNextR = (int)(cx[2] + r0);
                    if(rustPill)using(SolidBrush hit=new SolidBrush(Color.FromArgb(1,0,0,0))){
                        g.FillRectangle(hit,zPrevL,0,zNextR-zPrevL,h);
                        float textX=cx[2]+r0+14f*s;g.FillRectangle(hit,textX,0,Math.Max(0,Math.Min(textW,w-textX)),h);
                    }
                    if (hover > 0) using (SolidBrush hb = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(hb, cx[hover - 1] - r0, cy - r0, r0 * 2, r0 * 2);
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        float iw = 7f * s, ih = 11f * s;
                        p.AddRectangle(new RectangleF(cx[0] - iw / 2 - 2f * s, cy - ih / 2, 2f * s, ih));
                        p.AddPolygon(new PointF[] { new PointF(cx[0] + iw / 2, cy - ih / 2), new PointF(cx[0] + iw / 2, cy + ih / 2), new PointF(cx[0] - iw / 2, cy) });
                        if (playing)
                        {
                            float bw = 3f * s, bh = 13f * s;
                            p.AddRectangle(new RectangleF(cx[1] - bw - 1.5f * s, cy - bh / 2, bw, bh));
                            p.AddRectangle(new RectangleF(cx[1] + 1.5f * s, cy - bh / 2, bw, bh));
                        }
                        else
                        {
                            float pw = 10f * s, ph = 14f * s;
                            p.AddPolygon(new PointF[] { new PointF(cx[1] - pw / 2 + 1f * s, cy - ph / 2), new PointF(cx[1] - pw / 2 + 1f * s, cy + ph / 2), new PointF(cx[1] + pw / 2 + 1f * s, cy) });
                        }
                        p.AddPolygon(new PointF[] { new PointF(cx[2] - iw / 2, cy - ih / 2), new PointF(cx[2] - iw / 2, cy + ih / 2), new PointF(cx[2] + iw / 2, cy) });
                        p.AddRectangle(new RectangleF(cx[2] + iw / 2, cy - ih / 2, 2f * s, ih));
                        float tx = cx[2] + r0 + 14f * s;
                        Outlined(g, p, s, Color.White);   // play / skip glyphs keep their outline
                        using (Font ft = new Font(famT, sizeT, FontStyle.Regular, GraphicsUnit.Pixel))
                        using (Font fa = new Font(famA, sizeA, FontStyle.Regular, GraphicsUnit.Pixel))
                        {
                            if (ar.Length > 0)
                            {
                                float lt = ft.GetHeight(g), la = fa.GetHeight(g), top = (h - lt - la + 1f) / 2f;
                                CrispText(bmp, g, title, ft, new RectangleF(tx, top, textW, lt), sf, 255);
                                CrispText(bmp, g, ar, fa, new RectangleF(tx, top + lt - 1f, textW, la), sf, 215);
                            }
                            else CrispText(bmp, g, title, ft, new RectangleF(tx, 0, textW, h), sf, 255);
                        }
                    }
                }
            }
        }
        return bmp;
    }
    int Zone(int x) { if (x >= zPrevL && x < zPrevR) return 1; if (x >= zPrevR && x < zPlayR) return 2; if (x >= zPlayR && x < zNextR) return 3; return 0; }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && (Zone(e.X) == 0 || (ModifierKeys & Keys.Alt) != 0)) {
            dragging = true; dragGrab = e.X; Capture = true;
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        if (dragging) { Place(); Cursor = Cursors.SizeWE; return; }
        int z = Zone(e.X); if (z != hover) { hover = z; Render(); }
        Cursor = z > 0 ? Cursors.Hand : Cursors.SizeWE; base.OnMouseMove(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) dragging = false; base.OnMouseCaptureChanged(e); }
    protected override void OnMouseLeave(EventArgs e) { if (hover != 0) { hover = 0; Render(); } base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (dragging) {
            WRECT tr; int tw,th;
            if (AnchorSize(out tw,out th) && GetWindowRect(Anchor(),out tr)) {
                int target = Math.Max(170, Math.Max(22,th-4)*(S.MediaSize == 0 ? 5 : S.MediaSize == 2 ? 10 : 8));
                long offset = (long)System.Windows.Forms.Cursor.Position.X-tr.Left-dragGrab;
                S.MediaPosition = (int)Math.Max(0L, Math.Min(1000L, offset*1000/Math.Max(1,tw-target)));
            }
            dragging = false; Capture = false; S.Save(); Place(); return;
        }
        if (e.Button == MouseButtons.Right) {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Reset to left", null, delegate { S.MediaPosition = 0; S.Save(); Place(); });
            if(IsRustAnchor(Anchor())){
                ToolStripMenuItem onBar=new ToolStripMenuItem("On WinRust taskbar");
                onBar.Checked=S.MediaOnWinRustTaskbar;
                onBar.Click+=delegate {S.MediaOnWinRustTaskbar=!S.MediaOnWinRustTaskbar;S.Save();Place();Render();};
                menu.Items.Add(onBar);
            }
            string[] sizes = {"Compact","Normal","Wide"};
            for (int i=0;i<sizes.Length;i++) { int n=i; ToolStripMenuItem item = new ToolStripMenuItem(sizes[i]); item.Checked=S.MediaSize==n; item.Click+=delegate { S.MediaSize=n; S.Save(); Place(); }; menu.Items.Add(item); }
            menu.Closed += delegate { menu.Dispose(); }; menu.Show(System.Windows.Forms.Cursor.Position); return;
        }
        int z = Zone(e.X);
        if (e.Button == MouseButtons.Left && z > 0) { if (z == 2) { playing = !playing; Render(); } MediaSession.Command(z); }
        base.OnMouseUp(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        byte vk = (byte)(e.Delta > 0 ? 0xAF : 0xAE);   // volume up / down
        keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero);
        base.OnMouseWheel(e);
    }
}

// ---------------------------------------------------------------- TraySense readings (port of traysense.c sample())
static class Ts
{
    public const int CPU = 0, CPUT = 1, RAM = 2, GPU = 3, GPUT = 4, VRAM = 5, DISKT = 6, CPUW = 7, GPUW = 8, DISKA = 9, GPUCLK = 10, MEMCLK = 11, N = 12, TRAYN = 7;
    public static readonly string[] Names = { "CPU usage", "CPU temperature", "RAM usage", "GPU usage", "GPU temperature", "VRAM usage", "SSD temperature",
                                              "CPU power", "GPU power", "Storage utilization", "GPU clock", "VRAM clock" };
    public static readonly double[] Val = new double[N];
    public static readonly bool[] Ok = new bool[N];
    public static double RamUsed, RamTotal, VramUsed; public static ulong VramTotal; public static string GpuName = "";
    public static bool GpuPowerPct, HasGpu;
    public const int RefreshMs = 3000;
    public static volatile int Mask = 95;
    public static volatile bool Wanted;
    public static Action Sampled;                                  // called on the sampler thread
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static volatile bool rebuild = true;
    static Thread th;

    // history for the hover graph (150 samples)
    public const int HIST = 150;
    public static readonly float[,] Hist = new float[N, HIST];
    public static readonly bool[,] HistOk = new bool[N, HIST];
    public static int HPos, HCount;
    public static void HistPush()
    {
        for (int m = 0; m < N; m++) { Hist[m, HPos] = (float)Val[m]; HistOk[m, HPos] = Ok[m]; }
        HPos = (HPos + 1) % HIST; if (HCount < HIST) HCount++;
    }

    public static void Start()
    {
        if (th != null) return;
        th = new Thread(Loop); th.IsBackground = true; th.Name = "TraySense sampler"; th.Priority = ThreadPriority.BelowNormal; th.Start();
    }
    public static void Wake(bool rebuildQuery) { if (rebuildQuery) rebuild = true; wake.Set(); }
    static void Loop()
    {
        try { InitGpu(); } catch (Exception ex) { Log.W("traysense: gpu init: " + ex.Message); }
        try { InitDisk(); } catch { }
        try { PioInit(); } catch (Exception ex) { Log.W("traysense: PawnIO: " + ex.Message); }
        ReadCpu();
        Stopwatch cadence = Stopwatch.StartNew();
        long last = -RefreshMs;
        while (true)
        {
            try
            {
                if (Wanted && RemainingDelay(cadence.ElapsedMilliseconds, last) == 0)
                {
                    last = cadence.ElapsedMilliseconds;
                    if (rebuild) { rebuild = false; BuildQuery(); }
                    Sample();
                    Action a = Sampled; if (a != null) a();
                }
            }
            catch (Exception ex) { Log.W("traysense: " + ex.Message); }
            // Configuration wakes may rebuild the query but cannot trigger a faster sensor sample.
            wake.WaitOne(Wanted ? RemainingDelay(cadence.ElapsedMilliseconds, last) : 5000);
        }
    }
    internal static int RemainingDelay(long now, long last) { return (int)Math.Max(0, Math.Min(RefreshMs, RefreshMs - (now - last))); }
    static bool On(int m) { return ((Mask >> m) & 1) != 0; }
    static ulong NowMs() { return (ulong)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000)); }
    public static void SampleOnce() { if (rebuild) { rebuild = false; BuildQuery(); } Sample(); }   // CI test
    public static void InitOnce() { InitGpu(); InitDisk(); PioInit(); ReadCpu(); }

    static void Sample()
    {
        if (On(CPU)) ReadCpu();
        if (On(RAM)) ReadRam();
        if (q != IntPtr.Zero && PdhCollectQueryData(q) == 0)
        {
            if (cTherm != IntPtr.Zero) ReadTherm();
            if (cEng != IntPtr.Zero) ReadGpuUsage();
            if (cMem != IntPtr.Zero) ReadVram();
            if (cDisk != IntPtr.Zero) ReadDiskActivity();
        }
        if (On(GPUT)) ReadGpuTemp();
        if (On(CPUT)) { double t; if (PioTemp(out t)) { Val[CPUT] = t; Ok[CPUT] = true; } else if (cTherm == IntPtr.Zero) Ok[CPUT] = false; }
        if (On(DISKT)) { if (diskK++ % 5 == 0 || !Ok[DISKT]) ReadDisk(); }
        if (On(CPUW)) ReadCpuPower();
        if (On(GPUW)) ReadGpuPower();
        if (On(GPUCLK) || On(MEMCLK)) ReadGpuClocks();
    }
    static uint diskK;

    // ---- CPU / RAM
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)] struct MEMSTAT { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);
    static long pIdle, pTot;
    static void ReadCpu()
    {
        long i, k, u; if (!GetSystemTimes(out i, out k, out u)) return;
        long tot = k + u;
        if (pTot != 0 && tot > pTot) { Val[CPU] = 100.0 * (1.0 - (double)(i - pIdle) / (double)(tot - pTot)); Ok[CPU] = true; }
        pIdle = i; pTot = tot;
    }
    static void ReadRam()
    {
        MEMSTAT m = new MEMSTAT(); m.Length = (uint)Marshal.SizeOf(typeof(MEMSTAT));
        if (!GlobalMemoryStatusEx(ref m)) return;
        RamTotal = m.Total / 1073741824.0; RamUsed = (m.Total - m.Avail) / 1073741824.0;
        Val[RAM] = 100.0 * (m.Total - m.Avail) / m.Total; Ok[RAM] = true;
    }

    // ---- PDH: thermal zones (CPU temp without PawnIO), GPU engines, GPU memory, disk idle time
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);
    static IntPtr q, cTherm, cEng, cMem, cDisk, pbuf; static uint pbufSz;
    static void BuildQuery()
    {
        if (q != IntPtr.Zero) { PdhCloseQuery(q); q = IntPtr.Zero; }
        cTherm = cEng = cMem = cDisk = IntPtr.Zero;
        if ((Mask & ((1 << CPUT) | (1 << GPU) | (1 << VRAM) | (1 << DISKA))) == 0) return;
        if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) { q = IntPtr.Zero; return; }
        if (On(CPUT) && pioState != 1 && PdhAddEnglishCounterW(q, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out cTherm) != 0) cTherm = IntPtr.Zero;
        if (HasGpu && On(GPU) && PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out cEng) != 0) cEng = IntPtr.Zero;
        if (HasGpu && On(VRAM) && PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out cMem) != 0) cMem = IntPtr.Zero;
        if (On(DISKA) && PdhAddEnglishCounterW(q, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out cDisk) != 0) cDisk = IntPtr.Zero;
        PdhCollectQueryData(q);
    }
    struct PItem { public string Name; public bool Good; public double V; }
    static List<PItem> Items(IntPtr c)
    {
        List<PItem> l = new List<PItem>();
        if (c == IntPtr.Zero) return l;
        uint sz = pbufSz, n;
        int s = PdhGetFormattedCounterArrayW(c, 0x200 | 0x8000, ref sz, out n, pbuf);
        if ((uint)s == 0x800007D2)
        {
            if (pbuf != IntPtr.Zero) Marshal.FreeHGlobal(pbuf);
            pbuf = Marshal.AllocHGlobal((int)sz); pbufSz = sz;
            s = PdhGetFormattedCounterArrayW(c, 0x200 | 0x8000, ref sz, out n, pbuf);
        }
        if (s != 0) return l;
        int step = IntPtr.Size == 8 ? 24 : 16, vo = IntPtr.Size == 8 ? 16 : 8, so = IntPtr.Size;
        for (int i = 0; i < n; i++)
        {
            PItem it = new PItem();
            it.Name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pbuf, i * step)) ?? "";
            int st = Marshal.ReadInt32(pbuf, i * step + so); it.Good = st == 0 || st == 1;
            it.V = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(pbuf, i * step + vo));
            l.Add(it);
        }
        return l;
    }
    static void ReadTherm()
    {
        double mx = 0; Ok[CPUT] = false;
        foreach (PItem it in Items(cTherm)) if (it.Good && it.V > mx) mx = it.V;
        if (mx > 200.0) { Val[CPUT] = mx - 273.15; Ok[CPUT] = true; }
    }
    static string luidStr = "";
    static bool HasLuid(string s) { return luidStr.Length > 0 && s.IndexOf(luidStr, StringComparison.OrdinalIgnoreCase) >= 0; }
    static void ReadGpuUsage()
    {
        double[] eng = new double[64]; double mx = 0; Ok[GPU] = false;
        List<PItem> items = Items(cEng);
        if (items.Count == 0) return;
        foreach (PItem it in items)
        {
            if (!it.Good || !HasLuid(it.Name)) continue;
            int e = it.Name.IndexOf("_eng_"); if (e < 0) continue;
            int k = 0, j = e + 5; while (j < it.Name.Length && char.IsDigit(it.Name[j])) { k = k * 10 + (it.Name[j] - '0'); j++; }
            if (k >= 0 && k < 64) eng[k] += it.V;
        }
        for (int k = 0; k < 64; k++) if (eng[k] > mx) mx = eng[k];
        Val[GPU] = mx > 100 ? 100 : mx; Ok[GPU] = true;
    }
    static void ReadVram()
    {
        double used = 0; bool found = false; Ok[VRAM] = false;
        if (VramTotal == 0) return;
        foreach (PItem it in Items(cMem)) if (it.Good && HasLuid(it.Name)) { used += it.V; found = true; }
        if (!found) return;
        VramUsed = used / 1073741824.0; Val[VRAM] = 100.0 * used / VramTotal; Ok[VRAM] = true;
    }
    static void ReadDiskActivity()
    {
        string drive = Environment.GetFolderPath(Environment.SpecialFolder.Windows).Substring(0, 2);
        Ok[DISKA] = false;
        foreach (PItem it in Items(cDisk))
        {
            if (!it.Good || it.Name.IndexOf(drive, StringComparison.OrdinalIgnoreCase) < 0) continue;
            double busy = 100.0 - it.V; Val[DISKA] = busy < 0 ? 0 : busy > 100 ? 100 : busy; Ok[DISKA] = true; return;
        }
    }

    // ---- GPU: DXGI (which adapter), D3DKMT (temperature, clocks, power), NVML (NVIDIA)
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr f);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumAdapters1Fn(IntPtr self, uint i, out IntPtr a);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetDesc1Fn(IntPtr self, IntPtr desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ReleaseFn(IntPtr self);
    static T Vt<T>(IntPtr obj, int slot) where T : class { return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size), typeof(T)) as T; }
    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(byte[] p);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref KMTQAI q);
    [StructLayout(LayoutKind.Sequential)] struct KMTQAI { public uint hAdapter; public uint Type; public IntPtr pData; public uint Size; }
    static uint kmt; static uint gpuVendor; static bool kmtPower;
    static void InitGpu()
    {
        Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); IntPtr f;
        uint luidLo = 0; int luidHi = 0;
        if (CreateDXGIFactory1(ref iid, out f) == 0 && f != IntPtr.Zero)
        {
            EnumAdapters1Fn en = Vt<EnumAdapters1Fn>(f, 12);
            IntPtr desc = Marshal.AllocHGlobal(320);
            try
            {
                IntPtr a;
                for (uint i = 0; en(f, i, out a) == 0 && a != IntPtr.Zero; i++)
                {
                    if (Vt<GetDesc1Fn>(a, 10)(a, desc) == 0)
                    {
                        uint vendor = (uint)Marshal.ReadInt32(desc, 256), flags = (uint)Marshal.ReadInt32(desc, 304);
                        ulong ded = (ulong)Marshal.ReadInt64(desc, 272);
                        if ((flags & 2) == 0 && vendor != 0x1414 && (!HasGpu || ded > VramTotal))
                        {
                            VramTotal = ded; gpuVendor = vendor; HasGpu = true;
                            luidLo = (uint)Marshal.ReadInt32(desc, 296); luidHi = Marshal.ReadInt32(desc, 300);
                            GpuName = Marshal.PtrToStringUni(desc, 128).TrimEnd('\0');
                        }
                    }
                    Vt<ReleaseFn>(a, 2)(a);
                }
            }
            finally { Marshal.FreeHGlobal(desc); Vt<ReleaseFn>(f, 2)(f); }
        }
        if (!HasGpu) return;
        luidStr = string.Format("luid_0x{0:X8}_0x{1:X8}", (uint)luidHi, luidLo);
        byte[] o = new byte[12]; BitConverter.GetBytes(luidLo).CopyTo(o, 0); BitConverter.GetBytes(luidHi).CopyTo(o, 4);
        try { if (D3DKMTOpenAdapterFromLuid(o) == 0) kmt = BitConverter.ToUInt32(o, 8); } catch { }
        byte[] kp; kmtPower = KmtPerf(out kp) && BitConverter.ToUInt32(kp, 52) > 0;
        double t;
        if (!KmtTemp(out t) || gpuVendor == 0x10DE) InitNvml();
        Log.W("traysense: GPU " + GpuName + (nvDev != IntPtr.Zero ? " (NVML)" : "") + (kmt != 0 ? " (D3DKMT)" : ""));
    }
    static bool KmtQuery(uint type, byte[] data)
    {
        if (kmt == 0) return false;
        GCHandle h = GCHandle.Alloc(data, GCHandleType.Pinned);
        try { KMTQAI qa = new KMTQAI(); qa.hAdapter = kmt; qa.Type = type; qa.pData = h.AddrOfPinnedObject(); qa.Size = (uint)data.Length; return D3DKMTQueryAdapterInfo(ref qa) == 0; }
        catch { return false; }
        finally { h.Free(); }
    }
    static bool KmtPerf(out byte[] p) { p = new byte[64]; return KmtQuery(62, p); }   // ADAPTERPERFDATA: MemFreq @8, Power @52, Temperature @56
    static bool KmtTemp(out double t)
    {
        byte[] p; t = 0;
        if (!KmtPerf(out p)) return false;
        uint v = BitConverter.ToUInt32(p, 56); if (v == 0) return false;
        t = v / 10.0; return true;
    }
    static void ReadGpuTemp()
    {
        double t; uint nt; Ok[GPUT] = false;
        if (KmtTemp(out t)) { Val[GPUT] = t; Ok[GPUT] = true; }
        else if (nvTemp != null && nvTemp(nvDev, 0, out nt) == 0) { Val[GPUT] = nt; Ok[GPUT] = true; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string path, IntPtr f, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvHandle(uint i, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvU32(IntPtr dev, int a, out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvPower(IntPtr dev, out uint mw);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnergy(IntPtr dev, out ulong mj);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvFields(IntPtr dev, int n, byte[] f);
    static IntPtr nvDev; static NvU32 nvTemp, nvClock; static NvPower nvPower; static NvEnergy nvEnergy; static NvFields nvFields; static uint nvField;
    static T Fn<T>(IntPtr m, string n) where T : class { IntPtr p = GetProcAddress(m, n); return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T; }
    static void InitNvml()
    {
        IntPtr nv = LoadLibraryExW(Path.Combine(Environment.SystemDirectory, "nvml.dll"), IntPtr.Zero, 0x100 | 0x800);
        if (nv == IntPtr.Zero && kmt != 0)
        {
            byte[] u = new byte[4 + 520]; BitConverter.GetBytes(2).CopyTo(u, 0);
            if (KmtQuery(1, u))
            {
                string p = Encoding.Unicode.GetString(u, 4, 520); int z = p.IndexOf('\0'); if (z >= 0) p = p.Substring(0, z);
                int cut = p.LastIndexOf('\\');
                if (cut > 0 && p.StartsWith(@"C:\Windows\System32\DriverStore\", StringComparison.OrdinalIgnoreCase))
                    nv = LoadLibraryExW(p.Substring(0, cut + 1) + "nvml.dll", IntPtr.Zero, 0x100 | 0x800);
            }
        }
        if (nv == IntPtr.Zero) nv = LoadLibraryExW(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll"), IntPtr.Zero, 0x100 | 0x800);
        if (nv == IntPtr.Zero) return;
        NvInit init = Fn<NvInit>(nv, "nvmlInit_v2"); NvHandle hnd = Fn<NvHandle>(nv, "nvmlDeviceGetHandleByIndex_v2"); NvU32 tp = Fn<NvU32>(nv, "nvmlDeviceGetTemperature");
        if (init == null || hnd == null || tp == null || init() != 0) return;
        if (hnd(0, out nvDev) != 0) { nvDev = IntPtr.Zero; return; }
        nvTemp = tp; nvClock = Fn<NvU32>(nv, "nvmlDeviceGetClockInfo");
        uint mw; ulong mj;
        nvPower = Fn<NvPower>(nv, "nvmlDeviceGetPowerUsage"); if (nvPower != null && nvPower(nvDev, out mw) != 0) nvPower = null;
        if (nvPower == null) { nvEnergy = Fn<NvEnergy>(nv, "nvmlDeviceGetTotalEnergyConsumption"); if (nvEnergy != null && nvEnergy(nvDev, out mj) != 0) nvEnergy = null; }
        if (nvPower == null && nvEnergy == null)
        {
            double w; nvFields = Fn<NvFields>(nv, "nvmlDeviceGetFieldValues"); nvField = 186;
            if (!NvFieldPower(out w)) { nvField = 185; if (!NvFieldPower(out w)) nvFields = null; }
        }
    }
    static bool NvFieldPower(out double w)
    {
        w = 0; if (nvFields == null) return false;
        byte[] f = new byte[40]; BitConverter.GetBytes(nvField).CopyTo(f, 0);
        if (nvFields(nvDev, 1, f) != 0 || BitConverter.ToInt32(f, 28) != 0) return false;
        uint v = BitConverter.ToUInt32(f, 32); if (v == 0) return false;
        w = v / 1000.0; return true;
    }
    public static bool GpuPowerSupported { get { return nvPower != null || nvEnergy != null || nvFields != null || kmtPower; } }
    static ulong lastMj, lastMjT;
    static void ReadGpuPower()
    {
        uint mw; ulong mj; double w; byte[] p;
        Ok[GPUW] = false;
        if (nvPower != null && nvPower(nvDev, out mw) == 0) { Val[GPUW] = mw / 1000.0; GpuPowerPct = false; Ok[GPUW] = true; }
        else if (NvFieldPower(out w)) { Val[GPUW] = w; GpuPowerPct = false; Ok[GPUW] = true; }
        else if (nvEnergy != null && nvEnergy(nvDev, out mj) == 0)
        {
            ulong now = NowMs();
            if (lastMjT != 0 && now > lastMjT && mj >= lastMj) { Val[GPUW] = (double)(mj - lastMj) / (now - lastMjT); GpuPowerPct = false; Ok[GPUW] = true; }
            lastMj = mj; lastMjT = now;
        }
        else if (kmtPower && KmtPerf(out p)) { uint v = BitConverter.ToUInt32(p, 52); if (v > 0 && v <= 2000) { Val[GPUW] = v / 10.0; GpuPowerPct = true; Ok[GPUW] = true; } }
    }
    static void ReadGpuClocks()
    {
        uint mhz; bool wc = On(GPUCLK), wm = On(MEMCLK);
        Ok[GPUCLK] = Ok[MEMCLK] = false;
        if (nvClock != null)
        {
            if (wc && nvClock(nvDev, 0, out mhz) == 0 && mhz != 0) { Val[GPUCLK] = mhz; Ok[GPUCLK] = true; }
            if (wm && nvClock(nvDev, 2, out mhz) == 0 && mhz != 0) { Val[MEMCLK] = mhz; Ok[MEMCLK] = true; }
        }
        if (wc && !Ok[GPUCLK]) { byte[] nd = new byte[56]; if (KmtQuery(61, nd)) { ulong fq = BitConverter.ToUInt64(nd, 8); if (fq >= 1000000) { Val[GPUCLK] = fq / 1e6; Ok[GPUCLK] = true; } } }
        if (wm && !Ok[MEMCLK]) { byte[] p; if (KmtPerf(out p)) { ulong fq = BitConverter.ToUInt64(p, 8); if (fq >= 1000000) { Val[MEMCLK] = fq / 1e6; Ok[MEMCLK] = true; } } }
    }

    // ---- CPU temperature / power through PawnIO (the driver's own IOCTLs, TraySense's signed modules)
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, byte[] inb, int inSize, byte[] outb, int outSize, out int ret, IntPtr ov);
    public static int pioState;   // 0 untried, 1 ok, 2 no driver, 3 no module, 4 no admin, 5 failed, 6 unsupported
    static Microsoft.Win32.SafeHandles.SafeFileHandle pio; static int cpuVendor, tjMax = 100; static Mutex pciMutex;
    static readonly object pioGate = new object();
    const string IntelSha = "5bfda87500160076158befc77300f81a388d72b11df2c794a3939ebe66777098";
    const string AmdSha = "099dc01d6db97ea997fec4a461e191cc64b9d7ce47c9d2153c451c56c2adcf50";
    static string Sha(byte[] b) { using (System.Security.Cryptography.SHA256 s = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(s.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }
    public static void PioInit()
    {
        lock (pioGate)
        {
            if (pio != null) { pio.Dispose(); pio = null; }
            string v = "";
            try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) if (k != null) v = Convert.ToString(k.GetValue("VendorIdentifier")); } catch { }
            cpuVendor = v == "GenuineIntel" ? 1 : v == "AuthenticAMD" ? 2 : 0;
            if (cpuVendor == 0) { pioState = 6; return; }
            Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) { pioState = Marshal.GetLastWin32Error() == 5 ? 4 : 2; h.Dispose(); return; }
            string mod = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), cpuVendor == 1 ? @"pawnio\IntelMSR.bin" : @"pawnio\AMDFamily17.bin");
            byte[] blob = File.Exists(mod) ? File.ReadAllBytes(mod) : null;
            int got;
            if (blob == null || Sha(blob) != (cpuVendor == 1 ? IntelSha : AmdSha)) { pioState = 3; h.Dispose(); Log.W("traysense: PawnIO module missing or changed: " + mod); return; }
            if (!DeviceIoControl(h, 0xA1B22084, blob, blob.Length, null, 0, out got, IntPtr.Zero)) { pioState = 5; h.Dispose(); return; }
            pio = h; pioState = 1;
            ulong r;
            if (cpuVendor == 1) { tjMax = PioExec("ioctl_read_msr", 0x1A2, out r) ? (int)((r >> 16) & 0xFF) : 0; if (tjMax < 60 || tjMax > 130) tjMax = 100; }
            else if (pciMutex == null) { try { pciMutex = new Mutex(false, @"Global\Access_PCI"); } catch { } }
            Log.W("traysense: PawnIO ready" + (cpuVendor == 1 ? ", TjMax " + tjMax : ""));
        }
    }
    static bool PioExec(string fn, ulong inp, out ulong outp)
    {
        outp = 0;
        byte[] b = new byte[40]; byte[] nm = Encoding.ASCII.GetBytes(fn); Array.Copy(nm, b, Math.Min(31, nm.Length));
        BitConverter.GetBytes(inp).CopyTo(b, 32);
        byte[] o = new byte[8]; int got;
        if (!DeviceIoControl(pio, 0xA1B22104, b, 40, o, 8, out got, IntPtr.Zero) || got < 8) return false;
        outp = BitConverter.ToUInt64(o, 0); return true;
    }
    // Hardware Hub: read one MSR through the same PawnIO session (reads only - the IntelMSR module is never asked to write)
    public static int PawnIoState { get { return pioState; } }
    public static bool ReadMsr(uint msr, out ulong v)
    {
        v = 0;
        if (pioState == 0) { try { PioInit(); } catch (Exception ex) { Log.W("traysense: PawnIO: " + ex.Message); } }
        if (pioState != 1 || cpuVendor != 1) return false;
        lock (pioGate) { return pio != null && PioExec("ioctl_read_msr", msr, out v); }
    }
    static bool PioTemp(out double t)
    {
        t = 0; ulong v; bool ok = false;
        if (pioState != 1) return false;
        lock (pioGate)
        {
            if (pio == null) return false;
            if (cpuVendor == 1) { if (PioExec("ioctl_read_msr", 0x1B1, out v)) { t = tjMax - (double)((v >> 16) & 0x7F); ok = true; } }
            else
            {
                bool own = false;
                try { own = pciMutex == null || pciMutex.WaitOne(20); } catch (AbandonedMutexException) { own = true; }
                if (own)
                {
                    try { if (PioExec("ioctl_read_smn", 0x00059800, out v)) { double c = ((v >> 21) & 0x7FF) / 8.0; if ((v & 0x80000) != 0) c -= 49.0; t = c; ok = true; } }
                    finally { if (pciMutex != null) try { pciMutex.ReleaseMutex(); } catch { } }
                }
            }
        }
        return ok && t > 0 && t < 125;
    }
    static ulong lastE, lastT; static double unit;
    static void ReadCpuPower()
    {
        ulong v = 0; bool ok = false;
        if (pioState != 1) { Ok[CPUW] = false; return; }
        lock (pioGate)
        {
            if (pio != null)
            {
                bool intel = cpuVendor == 1;
                if (unit == 0 && PioExec("ioctl_read_msr", intel ? 0x606u : 0xC0010299u, out v)) unit = 1.0 / (1UL << (int)((v >> 8) & 0x1F));
                if (unit != 0 && PioExec("ioctl_read_msr", intel ? 0x611u : 0xC001029Bu, out v)) ok = true;
            }
        }
        if (!ok) { Ok[CPUW] = false; return; }
        ulong e = v & 0xFFFFFFFFUL, now = NowMs();
        if (lastT != 0 && now > lastT)
        {
            double w = (double)((e - lastE) & 0xFFFFFFFFUL) * unit / ((now - lastT) / 1000.0);
            if (w >= 0 && w < 1000) { Val[CPUW] = w; Ok[CPUW] = true; }
        }
        lastE = e; lastT = now;
    }
    // PawnIO 2.2.0, the official installer, only run when its SHA-256 matches (the same check TraySense does)
    public static string InstallPawnIo()
    {
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            byte[] bin;
            using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "CuteTool"; bin = wc.DownloadData("https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"); }
            if (Sha(bin) != "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032") return "The downloaded PawnIO installer didn't match its known checksum, so it was not run.";
            string exe = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe"); File.WriteAllBytes(exe, bin);
            ProcessStartInfo si = new ProcessStartInfo(exe, "-install -silent"); si.UseShellExecute = false; si.CreateNoWindow = true;
            int code; using (Process p = Process.Start(si)) { p.WaitForExit(180000); code = p.HasExited ? p.ExitCode : 1; }
            try { File.Delete(exe); } catch { }
            if (code != 0 && code != 3010) return "The PawnIO installer reported an error (" + code + ").";
            PioInit(); Wake(true);
            Log.W("traysense: PawnIO installed");
            return "";
        }
        catch (Exception ex) { return ex.Message; }
    }

    // ---- SSD temperature: the disk that holds Windows (volume -> disk number), Windows' storage temperature query
    static Microsoft.Win32.SafeHandles.SafeFileHandle disk;
    static void InitDisk()
    {
        uint num = 0; int got;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        using (Microsoft.Win32.SafeHandles.SafeFileHandle v = CreateFile(@"\\.\" + win.Substring(0, 2), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            byte[] b = new byte[256];
            if (!v.IsInvalid && DeviceIoControl(v, 0x00560000, null, 0, b, b.Length, out got, IntPtr.Zero)) num = BitConverter.ToUInt32(b, 8);
        }
        disk = CreateFile(@"\\.\PhysicalDrive" + num, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (disk.IsInvalid) Log.W("traysense: could not open PhysicalDrive" + num);
    }
    static void ReadDisk()
    {
        Ok[DISKT] = false;
        if (disk == null || disk.IsInvalid) return;
        byte[] qy = new byte[12]; BitConverter.GetBytes(10).CopyTo(qy, 0);   // StorageDeviceTemperatureProperty, PropertyStandardQuery
        byte[] b = new byte[512]; int got;
        if (!DeviceIoControl(disk, 0x002D1400, qy, qy.Length, b, b.Length, out got, IntPtr.Zero)) return;
        if (got < 40) return;
        int cnt = BitConverter.ToUInt16(b, 12); if (cnt == 0) return;
        int mx = -1000;
        for (int i = 0; i < cnt; i++)
        {
            if (24 + (i + 1) * 16 > got) break;
            int t = BitConverter.ToInt16(b, 24 + i * 16 + 2);
            if (t > mx) mx = t;
        }
        if (mx > 0 && mx < 150) { Val[DISKT] = mx; Ok[DISKT] = true; }
    }

    // ---- speed test (speed.cloudflare.com, 4 connections, 8 s down then 8 s up)
    public static volatile bool StRunning, StFailed; public static double StDown, StUp; public static DateTime StShowUntil = DateTime.MinValue;
    static long stBytes, stFirst; static DateTime stDeadline;
    public static void SpeedTest(Action done)
    {
        if (StRunning) return;
        StRunning = true; StFailed = false;
        Thread t = new Thread(delegate()
        {
            double d = 0, u = 0;
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 8); d = Phase(false); if (d > 0) u = Phase(true); }
            catch (Exception ex) { Log.W("speed test: " + ex.Message); }
            StDown = d; StUp = u; StFailed = d <= 0; StRunning = false;
            StShowUntil = DateTime.Now.AddSeconds(d > 0 ? 60 : 10);
            if (done != null) done();
        });
        t.IsBackground = true; t.Start();
    }
    static double Phase(bool up)
    {
        stBytes = 0; stFirst = 0; stDeadline = DateTime.Now.AddSeconds(8);
        List<Thread> ts = new List<Thread>();
        for (int i = 0; i < 4; i++)
        {
            Thread w = new Thread(delegate()
            {
                try
                {
                    byte[] buf = new byte[65536];
                    HttpWebRequest r = (HttpWebRequest)WebRequest.Create(up ? "https://speed.cloudflare.com/__up" : "https://speed.cloudflare.com/__down?bytes=60000000");
                    r.UserAgent = "CuteTool"; r.Timeout = 15000; r.ReadWriteTimeout = 15000;
                    if (up)
                    {
                        long total = 25000000, doneB = 0;
                        r.Method = "POST"; r.ContentType = "application/octet-stream"; r.ContentLength = total; r.AllowWriteStreamBuffering = false;
                        using (Stream s = r.GetRequestStream())
                            while (doneB < total && DateTime.Now < stDeadline)
                            {
                                int n = (int)Math.Min(buf.Length, total - doneB); s.Write(buf, 0, n);
                                Interlocked.CompareExchange(ref stFirst, DateTime.Now.Ticks, 0); Interlocked.Add(ref stBytes, n); doneB += n;
                            }
                        try { r.Abort(); } catch { }
                    }
                    else
                        using (WebResponse resp = r.GetResponse()) using (Stream s = resp.GetResponseStream())
                        {
                            int n;
                            while (DateTime.Now < stDeadline && (n = s.Read(buf, 0, buf.Length)) > 0)
                            { Interlocked.CompareExchange(ref stFirst, DateTime.Now.Ticks, 0); Interlocked.Add(ref stBytes, n); }
                            r.Abort();
                        }
                }
                catch { }
            });
            w.IsBackground = true; w.Start(); ts.Add(w);
        }
        foreach (Thread w in ts) w.Join(15000);
        long first = Interlocked.Read(ref stFirst); DateTime end = DateTime.Now;
        if (first == 0 || stBytes < 100000) return 0;
        double secs = (end.Ticks - first) / 1e7; if (secs <= 0) return 0;
        return stBytes * 8.0 / secs;
    }
}

// ---------------------------------------------------------------- GDI (TraySense draws with GDI, 4x supersampled)
static class G
{
    [StructLayout(LayoutKind.Sequential)] public struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TEXTMETRIC { public int tmHeight, tmAscent, tmDescent, tmInternalLeading, tmExternalLeading, tmAveCharWidth, tmMaxCharWidth, tmWeight, tmOverhang, tmDigitizedAspectX, tmDigitizedAspectY; public char tmFirstChar, tmLastChar, tmDefaultChar, tmBreakChar; public byte tmItalic, tmUnderlined, tmStruckOut, tmPitchAndFamily, tmCharSet; }
    [StructLayout(LayoutKind.Sequential)] public struct GLYPHMETRICS { public uint gmBlackBoxX, gmBlackBoxY; public int gmptGlyphOriginX, gmptGlyphOriginY; public short gmCellIncX, gmCellIncY; }
    [StructLayout(LayoutKind.Sequential)] public struct MAT2 { public short f11, v11, f12, v12, f21, v21, f22, v22; }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; public POINT(int a, int b) { x = a; y = b; } }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; public RECT(int l, int t, int r, int b) { left = l; top = t; right = r; bottom = b; } }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte op, flags, alpha, format; }
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr sec, uint off);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateFontW(int h, int w, int esc, int ori, int weight, uint it, uint ul, uint so, uint cs, uint op, uint cp, uint q, uint pf, string face);
    [DllImport("gdi32.dll")] public static extern int SetBkMode(IntPtr dc, int m);
    [DllImport("gdi32.dll")] public static extern uint SetTextColor(IntPtr dc, int c);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool TextOutW(IntPtr dc, int x, int y, string s, int n);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool GetTextExtentPoint32W(IntPtr dc, string s, int n, out SIZE sz);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool GetTextMetricsW(IntPtr dc, out TEXTMETRIC tm);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern uint GetGlyphOutlineW(IntPtr dc, uint ch, uint fmt, out GLYPHMETRICS gm, uint n, IntPtr buf, ref MAT2 m);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern int GetTextFaceW(IntPtr dc, int n, StringBuilder sb);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern uint GetGlyphIndicesW(IntPtr dc, string s, int n, ushort[] gi, uint fl);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
    [DllImport("gdi32.dll")] public static extern bool RoundRect(IntPtr dc, int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] public static extern bool Ellipse(IntPtr dc, int l, int t, int r, int b);
    [DllImport("gdi32.dll")] public static extern bool Polyline(IntPtr dc, POINT[] p, int n);
    [DllImport("gdi32.dll")] public static extern IntPtr CreatePen(int style, int w, int c);
    [DllImport("gdi32.dll")] public static extern IntPtr GetStockObject(int i);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bpp, byte[] bits);
    [DllImport("user32.dll")] public static extern int FillRect(IntPtr dc, ref RECT r, IntPtr br);
    [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pDst, ref SIZE sz, IntPtr src, ref POINT pSrc, int key, ref BLEND bl, int fl);
    [StructLayout(LayoutKind.Sequential)] public struct ICONINFO { public bool fIcon; public int x, y; public IntPtr mask, color; }
    [DllImport("user32.dll")] public static extern IntPtr CreateIconIndirect(ref ICONINFO ii);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    public const int WHITE = 0, BLACK = 4, NULLBRUSH = 5, NULLPEN = 8, DEFGUI = 17;
    public static IntPtr Dib(IntPtr dc, int w, int h, out IntPtr bits)
    {
        BITMAPINFOHEADER bi = new BITMAPINFOHEADER(); bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
        return CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
    }
    public static int RGB(int r, int g, int b) { return r | (g << 8) | (b << 16); }
    public static int R(int c) { return c & 0xFF; } public static int Gc(int c) { return (c >> 8) & 0xFF; } public static int B(int c) { return (c >> 16) & 0xFF; }
    public static IntPtr MkFont(IntPtr dc, string face, int px, int weight)
    {
        IntPtr f = CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4, 0, face);
        StringBuilder got = new StringBuilder(64);
        IntPtr o = SelectObject(dc, f); GetTextFaceW(dc, 64, got); SelectObject(dc, o);
        if (!string.Equals(got.ToString(), face, StringComparison.OrdinalIgnoreCase)) { DeleteObject(f); return IntPtr.Zero; }
        return f;
    }
    public static int TextW(IntPtr dc, string t) { SIZE s; GetTextExtentPoint32W(dc, t, t.Length, out s); return s.cx; }
    // ink box of one character (how TraySense centres glyphs and digits)
    public static void Ink(IntPtr dc, char ch, out int top, out int h, out int left, out int w)
    {
        GLYPHMETRICS gm; TEXTMETRIC tm; MAT2 m = new MAT2(); m.v11 = 1; m.v22 = 1;
        GetTextMetricsW(dc, out tm);
        if (GetGlyphOutlineW(dc, ch, 0, out gm, 0, IntPtr.Zero, ref m) == 0xFFFFFFFF) { top = tm.tmInternalLeading; h = tm.tmAscent - tm.tmInternalLeading; left = 0; w = tm.tmAveCharWidth; return; }
        top = tm.tmAscent - gm.gmptGlyphOriginY; h = (int)gm.gmBlackBoxY; left = gm.gmptGlyphOriginX; w = (int)gm.gmBlackBoxX;
    }

    // TraySense's tray-icon / fallback shapes on a 16-unit grid (drawn white on black, used as coverage)
    public const int SH_CPU = 0, SH_RAM = 1, SH_GPU = 2;
    static int P(float v, int S) { return (int)(v * S / 16.0f + 0.5f); }
    static void Box(IntPtr dc, int S, float x0, float y0, float x1, float y1, bool on) { RECT r = new RECT(P(x0, S), P(y0, S), P(x1, S), P(y1, S)); FillRect(dc, ref r, GetStockObject(on ? WHITE : BLACK)); }
    static void RBox(IntPtr dc, int S, float x0, float y0, float x1, float y1, float rad, bool on)
    {
        SelectObject(dc, GetStockObject(on ? WHITE : BLACK)); SelectObject(dc, GetStockObject(NULLPEN));
        RoundRect(dc, P(x0, S), P(y0, S), P(x1, S) + 1, P(y1, S) + 1, P(rad * 2, S), P(rad * 2, S));
    }
    public static void Shape(IntPtr dc, int S, int sh, bool solid, float[] inn)
    {
        switch (sh)
        {
            case SH_CPU:
                for (int i = 0; i < 4; i++)
                {
                    float a = 3 + 3 * i;
                    Box(dc, S, a, 0, a + 1, 1.25f, true); Box(dc, S, a, 14.75f, a + 1, 16, true);
                    Box(dc, S, 0, a, 1.25f, a + 1, true); Box(dc, S, 14.75f, a, 16, a + 1, true);
                }
                RBox(dc, S, 1, 1, 15, 15, 1.5f, true);
                if (!solid) RBox(dc, S, 2, 2, 14, 14, 0.6f, false);
                inn[0] = 1.75f; inn[1] = 1.75f; inn[2] = 14.25f; inn[3] = 14.25f;
                break;
            case SH_RAM:
                float[] tx = { 1, 3, 5, 10, 12, 14 };
                for (int i = 0; i < 6; i++) Box(dc, S, tx[i], 13, tx[i] + 1, 15.5f, true);
                RBox(dc, S, 0, 0.5f, 16, 13.5f, 1, true);
                if (!solid) RBox(dc, S, 1, 1.5f, 15, 12.5f, 0.4f, false);
                inn[0] = 0.75f; inn[1] = 1.25f; inn[2] = 15.25f; inn[3] = 12.75f;
                break;
            default:
                Box(dc, S, 0, 0.5f, 1, 16, true); Box(dc, S, 0, 0.5f, 2, 1.5f, true);
                Box(dc, S, 5, 13, 9, 15.5f, true); Box(dc, S, 10, 13, 14, 15.5f, true);
                RBox(dc, S, 1.75f, 0.5f, 16, 13.5f, 1, true);
                if (!solid) RBox(dc, S, 2.75f, 1.5f, 15, 12.5f, 0.4f, false);
                inn[0] = 2.5f; inn[1] = 1.25f; inn[2] = 15.25f; inn[3] = 12.75f;
                break;
        }
    }
}

// one taskbar's sensor bar (port of TraySense's BAR + bar_draw / layout / bar_place)
class TsBar : Form
{
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr c, IntPtr p);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out G.RECT r);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref G.POINT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr p, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);

    public IntPtr Tb; public bool Primary, Child, Vert, Compact; public int W, H, WideW;
    int fontDpi; IntPtr font, small, ico; readonly bool[] icoOK = new bool[4];
    string sig = ""; G.RECT lastPos;
    public readonly List<Rectangle> Grc = new List<Rectangle>(); public readonly List<int> Gid = new List<int>();
    public Action<TsBar, int, int> Hover; public Action Leave; public Action<TsBar> Menu;
    int dpi = 96;
    public int Dpi { get { return dpi; } }
    const int SS = 4;
    public const int G_CPU = 0, G_RAM = 1, G_GPU = 2, G_DISK = 3, G_NET = 4;
    static readonly char[] IcoCh = { '\ueea1', '\ueea0', '\0', '\ueda2' };
    static readonly byte[] lut = new byte[256];
    static TsBar() { for (int i = 0; i < 256; i++) lut[i] = (byte)(255.0 * Math.Pow(i / 255.0, 0.8) + 0.5); }

    public TsBar(IntPtr tb, bool primary)
    {
        Tb = tb; Primary = primary;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Text = "CUTETOOL sensors"; Size = new Size(1, 1);
        IntPtr h = Handle;
        if (tb != IntPtr.Zero)
        {
            SetWindowLongPtr(h, -16, new IntPtr(0x40000000 | 0x04000000));          // WS_CHILD | WS_CLIPSIBLINGS
            if (SetParent(h, tb) != IntPtr.Zero) Child = true;
            else SetWindowLongPtr(h, -16, new IntPtr(unchecked((int)0x80000000)));
        }
    }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x00080000 | 0x00000080 | 0x08000000; return cp; } }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; }                   // WM_MOUSEACTIVATE -> MA_NOACTIVATE
        base.WndProc(ref m);
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (Hover != null) Hover(this, e.X, e.Y); base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { if (Leave != null) Leave(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (Leave != null) Leave();
        if (e.Button == MouseButtons.Right) { if (Menu != null) Menu(this); }
        else if (e.Button == MouseButtons.Left) { try { Process.Start(Path.Combine(Environment.SystemDirectory, "taskmgr.exe")); } catch { } }
        base.OnMouseUp(e);
    }
    protected override void Dispose(bool disposing)
    {
        if (font != IntPtr.Zero) G.DeleteObject(font); if (small != IntPtr.Zero) G.DeleteObject(small); if (ico != IntPtr.Zero) G.DeleteObject(ico);
        font = small = ico = IntPtr.Zero;
        base.Dispose(disposing);
    }
    public bool Alive { get { return IsHandleCreated && !IsDisposed && (Tb == IntPtr.Zero || IsWindow(Tb)); } }

    int SC(int v) { return v * dpi / 96; }
    void GetDpi()
    {
        uint d = 0;
        try { if (Tb != IntPtr.Zero) d = GetDpiForWindow(Tb); } catch { }
        if (d == 0) using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) d = (uint)g.DpiY;
        dpi = d < 96 ? 96 : (int)d;
    }
    void Fonts(IntPtr dc)
    {
        if (font != IntPtr.Zero && fontDpi == dpi) return;
        if (font != IntPtr.Zero) G.DeleteObject(font); if (small != IntPtr.Zero) G.DeleteObject(small); if (ico != IntPtr.Zero) G.DeleteObject(ico);
        int tp = SC(14) * SS, sp = SC(12) * SS, ip = SC(16) * SS;
        font = G.MkFont(dc, "Segoe UI Variable Text", tp, 400); if (font == IntPtr.Zero) font = G.MkFont(dc, "Segoe UI", tp, 400);
        if (font == IntPtr.Zero) font = G.CreateFontW(-tp, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Tahoma");
        small = G.MkFont(dc, "Segoe UI Variable Text", sp, 400); if (small == IntPtr.Zero) small = G.MkFont(dc, "Segoe UI", sp, 400);
        if (small == IntPtr.Zero) small = G.CreateFontW(-sp, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Tahoma");
        ico = G.MkFont(dc, "Segoe Fluent Icons", ip, 400); if (ico == IntPtr.Zero) ico = G.MkFont(dc, "Segoe MDL2 Assets", ip, 400);
        for (int k = 0; k < 4; k++)
        {
            icoOK[k] = false;
            if (ico == IntPtr.Zero || IcoCh[k] == '\0') continue;
            ushort[] gi = new ushort[1]; IntPtr o = G.SelectObject(dc, ico);
            if (G.GetGlyphIndicesW(dc, IcoCh[k].ToString(), 1, gi, 1) != 0xFFFFFFFF && gi[0] != 0xFFFF) icoOK[k] = true;
            G.SelectObject(dc, o);
        }
        fontDpi = dpi;
    }

    class Seg { public bool Glyph; public int Sh, X, Y, Wd, Ht, Al = 255; public bool F; public string T = ""; public int C; }
    static Seg Pct(int m) { Seg s = new Seg(); s.C = 0xFFFFFF; s.T = Ts.Ok[m] ? ((int)(Ts.Val[m] + 0.5)) + "%" : "--"; return s; }
    static Seg Temp(int m) { Seg s = new Seg(); s.C = 0xFFFFFF; s.T = Ts.Ok[m] ? ((int)(Ts.Val[m] + 0.5)) + "\u00b0" : "--\u00b0"; return s; }   // always white (TraySense tints hot temps)
    static Seg Label(string t) { Seg s = new Seg(); s.C = 0xFFFFFF; s.Al = 150; s.T = t; return s; }
    static Seg Mhz(int m) { Seg s = new Seg(); s.C = 0xFFFFFF; s.T = ((int)(Ts.Val[m] + 0.5)) + " MHz"; return s; }
    static Seg Watts(int m) { Seg s = new Seg(); s.C = 0xFFFFFF; s.T = ((int)(Ts.Val[m] + 0.5)) + "W"; return s; }
    static Seg Glyph(int sh) { Seg s = new Seg(); s.Glyph = true; s.Sh = sh; return s; }
    static bool On(int m) { return ((Ts.Mask >> m) & 1) != 0; }

    int Layout(IntPtr dc, List<Seg> sg, bool compact, int HB)
    {
        int gs = SC(16) * SS, top, h, d1, d2, X = SC(4) * SS; G.TEXTMETRIC tm;
        if (!compact)
        {
            G.SelectObject(dc, font); G.Ink(dc, '0', out top, out h, out d1, out d2); G.GetTextMetricsW(dc, out tm);
            for (int i = 0; i < sg.Count; i++)
            {
                if (sg[i].Glyph) { if (i > 0) X += SC(14) * SS; sg[i].Wd = sg[i].Ht = gs; sg[i].Y = HB / 2 - gs / 2; }
                else
                {
                    X += (sg[i - 1].Glyph ? SC(6) : sg[i].Al < 255 || sg[i].T[0] == '\u2191' ? SC(9) : sg[i - 1].Al < 255 ? SC(4) : SC(5)) * SS;
                    sg[i].Wd = G.TextW(dc, sg[i].T); sg[i].Ht = tm.tmHeight; sg[i].Y = HB / 2 - (top + h / 2); sg[i].F = false;
                }
                sg[i].X = X; X += sg[i].Wd;
            }
            return X + SC(4) * SS;
        }
        G.SelectObject(dc, small); G.Ink(dc, '0', out top, out h, out d1, out d2); G.GetTextMetricsW(dc, out tm);
        int gap = SC(3) * SS, yTop = HB / 2 - gap / 2 - h - top, yBot = HB / 2 + gap / 2 - top, yMid = HB / 2 - h / 2 - top;
        for (int i = 0; i < sg.Count; )
        {
            if (sg[i].Glyph) { if (i > 0) X += SC(10) * SS; sg[i].X = X; sg[i].Wd = sg[i].Ht = gs; sg[i].Y = HB / 2 - gs / 2; X += gs; i++; continue; }
            int a = i, b = (i + 1 < sg.Count && !sg[i + 1].Glyph && sg[i + 1].Al == 255) ? i + 1 : -1;
            X += (sg[a - 1].Glyph ? SC(5) : SC(7)) * SS;
            int wa = G.TextW(dc, sg[a].T), wb = b >= 0 ? G.TextW(dc, sg[b].T) : 0;
            sg[a].X = X; sg[a].Wd = wa; sg[a].F = true; sg[a].Ht = tm.tmHeight;
            if (b >= 0) { sg[a].Y = yTop; sg[b].X = X; sg[b].Wd = wb; sg[b].F = true; sg[b].Y = yBot; sg[b].Ht = tm.tmHeight; }
            else sg[a].Y = yMid;
            X += Math.Max(wa, wb);
            i = b >= 0 ? b + 1 : a + 1;
        }
        return X + SC(4) * SS;
    }
    int LayoutCol(IntPtr dc, List<Seg> sg, int WB)
    {
        int gs = SC(16) * SS, top, h, d1, d2, Y = SC(6) * SS; G.TEXTMETRIC tm;
        G.SelectObject(dc, small); G.Ink(dc, '0', out top, out h, out d1, out d2); G.GetTextMetricsW(dc, out tm);
        for (int i = 0; i < sg.Count; i++)
        {
            sg[i].F = true;
            if (sg[i].Glyph) { if (i > 0) Y += SC(10) * SS; sg[i].Wd = sg[i].Ht = gs; sg[i].X = (WB - gs) / 2; sg[i].Y = Y; Y += gs + SC(4) * SS; continue; }
            sg[i].Wd = G.TextW(dc, sg[i].T); sg[i].Ht = tm.tmHeight; sg[i].X = (WB - sg[i].Wd) / 2; sg[i].Y = Y - top; Y += h + SC(4) * SS;
        }
        return Y + SC(2) * SS;
    }
    void FindGroups(List<Seg> sg)
    {
        Grc.Clear(); Gid.Clear();
        for (int i = 0; i < sg.Count && Grc.Count < 8; i++)
        {
            if (!sg[i].Glyph) continue;
            int l = sg[i].X / SS, t = sg[i].Y / SS, r = (sg[i].X + sg[i].Wd) / SS, b = (sg[i].Y + sg[i].Ht) / SS;
            for (int k = i + 1; k < sg.Count && !sg[k].Glyph; k++)
            {
                l = Math.Min(l, sg[k].X / SS); t = Math.Min(t, sg[k].Y / SS);
                r = Math.Max(r, (sg[k].X + sg[k].Wd) / SS); b = Math.Max(b, (sg[k].Y + sg[k].Ht) / SS);
            }
            Grc.Add(Rectangle.FromLTRB(l - SC(5), t - SC(4), r + SC(5), b + SC(4))); Gid.Add(sg[i].Sh);
        }
    }
    static void DrawNet(IntPtr dc, int x0, int y0, int sz)
    {
        int pw = Math.Max(1, sz / 16);
        IntPtr pen = G.CreatePen(0, pw, 0xFFFFFF), op = G.SelectObject(dc, pen);
        G.Polyline(dc, new G.POINT[] { new G.POINT(x0 + sz * 5 / 16, y0 + sz * 2 / 16), new G.POINT(x0 + sz * 5 / 16, y0 + sz * 14 / 16) }, 2);
        G.Polyline(dc, new G.POINT[] { new G.POINT(x0 + sz * 2 / 16, y0 + sz * 11 / 16), new G.POINT(x0 + sz * 5 / 16, y0 + sz * 14 / 16), new G.POINT(x0 + sz * 8 / 16, y0 + sz * 11 / 16) }, 3);
        G.Polyline(dc, new G.POINT[] { new G.POINT(x0 + sz * 11 / 16, y0 + sz * 14 / 16), new G.POINT(x0 + sz * 11 / 16, y0 + sz * 2 / 16) }, 2);
        G.Polyline(dc, new G.POINT[] { new G.POINT(x0 + sz * 8 / 16, y0 + sz * 5 / 16), new G.POINT(x0 + sz * 11 / 16, y0 + sz * 2 / 16), new G.POINT(x0 + sz * 14 / 16, y0 + sz * 5 / 16) }, 3);
        G.SelectObject(dc, op); G.DeleteObject(pen);
    }
    static void DrawGpu(IntPtr dc, int x0, int y0, int sz)
    {
        Func<float, int> GX = delegate(float v) { return x0 + (int)(v * sz / 16.0f + 0.5f); };
        Func<float, int> GY = delegate(float v) { return y0 + (int)(v * sz / 16.0f + 0.5f); };
        int pw = Math.Max(1, sz / 16);
        IntPtr pen = G.CreatePen(0, pw, 0xFFFFFF), op = G.SelectObject(dc, pen), obr = G.SelectObject(dc, G.GetStockObject(G.NULLBRUSH));
        G.RoundRect(dc, GX(2.5f), GY(3.5f), GX(14.5f), GY(12.5f), GX(3) - GX(0), GY(3) - GY(0));
        G.Ellipse(dc, GX(6), GY(5.5f), GX(11), GY(10.5f));
        G.SelectObject(dc, G.GetStockObject(G.NULLPEN)); G.SelectObject(dc, G.GetStockObject(G.WHITE));
        G.Ellipse(dc, GX(7.7f), GY(7.2f), GX(9.3f) + 1, GY(8.8f) + 1);
        G.RECT r1 = new G.RECT(GX(0), GY(2), GX(1), GY(14.5f)), r2 = new G.RECT(GX(0), GY(2), GX(2.5f), GY(3)), r3 = new G.RECT(GX(5), GY(13), GX(11), GY(14.5f));
        G.FillRect(dc, ref r1, G.GetStockObject(G.WHITE)); G.FillRect(dc, ref r2, G.GetStockObject(G.WHITE)); G.FillRect(dc, ref r3, G.GetStockObject(G.WHITE));
        G.SelectObject(dc, op); G.SelectObject(dc, obr); G.DeleteObject(pen);
    }

    // rows: 0 auto, 1 one, 2 two
    public int Rows; public int Pos; public int Shift;
    public int[] LastPx;   // last frame, premultiplied ARGB (CI saves it as a picture)
    public void Draw(bool force)
    {
        if (!IsHandleCreated || IsDisposed) return;
        G.RECT tr = new G.RECT(0, 0, 1000, 48);                                        // no taskbar (test): a 48 px horizontal one
        if (Tb != IntPtr.Zero) GetWindowRect(Tb, out tr);
        bool vert = tr.bottom - tr.top > tr.right - tr.left;
        int Hh = vert ? 0 : tr.bottom - tr.top, VW = tr.right - tr.left;
        if (!vert && Hh < 16) Hh = 16; if (Hh > 400) Hh = 400; if (VW > 400) VW = 400;
        Vert = vert; GetDpi();
        int fg = 0xFFFFFF;                                                            // white, always (also on a light taskbar)

        List<Seg> sg = new List<Seg>();
        bool cpuT = On(Ts.CPUT) && Ts.Ok[Ts.CPUT], cpuW = On(Ts.CPUW) && Ts.Ok[Ts.CPUW];
        if (On(Ts.CPU) || cpuT || cpuW) { sg.Add(Glyph(G_CPU)); if (On(Ts.CPU)) sg.Add(Pct(Ts.CPU)); if (cpuT) sg.Add(Temp(Ts.CPUT)); if (cpuW) sg.Add(Watts(Ts.CPUW)); }
        if (On(Ts.RAM)) { sg.Add(Glyph(G_RAM)); sg.Add(Pct(Ts.RAM)); }
        bool gpuT = On(Ts.GPUT) && Ts.Ok[Ts.GPUT], gpuW = On(Ts.GPUW) && Ts.Ok[Ts.GPUW], gpuC = On(Ts.GPUCLK) && Ts.Ok[Ts.GPUCLK], memC = On(Ts.MEMCLK) && Ts.Ok[Ts.MEMCLK];
        if (On(Ts.GPU) || On(Ts.VRAM) || gpuT || gpuW || gpuC || memC)
        {
            sg.Add(Glyph(G_GPU));
            if (On(Ts.GPU)) sg.Add(Pct(Ts.GPU));
            if (gpuT) sg.Add(Temp(Ts.GPUT));
            if (gpuW && Ts.GpuPowerPct) { sg.Add(Label("TDP")); sg.Add(Pct(Ts.GPUW)); } else if (gpuW) sg.Add(Watts(Ts.GPUW));
            if (gpuC) sg.Add(Mhz(Ts.GPUCLK));
            if (On(Ts.VRAM)) { sg.Add(Label("VRAM")); sg.Add(Pct(Ts.VRAM)); }
            if (memC) { sg.Add(Label("Mem")); sg.Add(Mhz(Ts.MEMCLK)); }
        }
        if (Ts.StRunning || DateTime.Now < Ts.StShowUntil)
        {
            sg.Add(Glyph(G_NET));
            if (Ts.StRunning) sg.Add(Label("Testing..."));
            else if (Ts.StFailed) sg.Add(Label("Test failed"));
            else
            {
                Seg d = new Seg(), u = new Seg(); d.C = u.C = fg;
                d.T = "\u2193 " + (Ts.StDown / 1e6).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                u.T = "\u2191 " + (Ts.StUp / 1e6).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " Mbps";
                sg.Add(d); sg.Add(u);
            }
        }
        bool diskT = On(Ts.DISKT) && Ts.Ok[Ts.DISKT], diskA = On(Ts.DISKA) && Ts.Ok[Ts.DISKA];
        if (diskT || diskA) { sg.Add(Glyph(G_DISK)); if (diskA) sg.Add(Pct(Ts.DISKA)); if (diskT) sg.Add(Temp(Ts.DISKT)); }

        StringBuilder sb = new StringBuilder();
        sb.Append(vert ? VW : Hh).Append('|').Append(vert).Append('|').Append(dpi).Append('|').Append(sg.Count).Append('|').Append(Compact).Append('|');
        foreach (Seg x in sg) if (!x.Glyph) sb.Append(x.T).Append('|');
        string ns = sb.ToString();
        if (!force && ns == sig) { Place(); return; }
        sig = ns;
        if (sg.Count == 0) { ShowWindow(Handle, 0); return; }

        IntPtr mdc = G.CreateCompatibleDC(IntPtr.Zero);
        try
        {
            Fonts(mdc);
            IntPtr of = G.SelectObject(mdc, font);
            int Wd, HB;
            if (vert) { Wd = VW; Hh = Math.Min(1200, (LayoutCol(mdc, sg, Wd * SS) + SS - 1) / SS); HB = Hh * SS; WideW = Wd; }
            else
            {
                HB = Hh * SS;
                WideW = (Layout(mdc, sg, false, HB) + SS - 1) / SS;
                Wd = Compact ? (Layout(mdc, sg, true, HB) + SS - 1) / SS : WideW;
                if (Wd > 1024) Wd = 1024;
            }
            int WB = Wd * SS;
            FindGroups(sg);
            byte[] segmap = new byte[Wd * Hh];
            IntPtr bp; IntPtr big = G.Dib(mdc, WB, HB, out bp);
            IntPtr pxp; IntPtr bmp = G.Dib(mdc, Wd, Hh, out pxp);
            if (big == IntPtr.Zero || bmp == IntPtr.Zero) { if (big != IntPtr.Zero) G.DeleteObject(big); if (bmp != IntPtr.Zero) G.DeleteObject(bmp); G.SelectObject(mdc, of); return; }
            IntPtr ob = G.SelectObject(mdc, big);
            G.SetBkMode(mdc, 1); G.SetTextColor(mdc, 0xFFFFFF);
            for (int i = 0; i < sg.Count; i++)
            {
                if (sg[i].Glyph) continue;
                G.SelectObject(mdc, sg[i].F ? small : font);
                G.TextOutW(mdc, sg[i].X, sg[i].Y, sg[i].T, sg[i].T.Length);
                int x0 = sg[i].X / SS - 1, x1 = (sg[i].X + sg[i].Wd) / SS + 1, y0 = sg[i].Y / SS, y1 = (sg[i].Y + sg[i].Ht) / SS + 1;
                for (int y = Math.Max(0, y0); y < y1 && y < Hh; y++) for (int x = Math.Max(0, x0); x < x1 && x < Wd; x++) segmap[y * Wd + x] = (byte)(i + 1);
            }
            foreach (Seg s in sg) { if (s.Glyph && s.Sh == G_GPU) DrawGpu(mdc, s.X, s.Y, s.Wd); else if (s.Glyph && s.Sh == G_NET) DrawNet(mdc, s.X, s.Y, s.Wd); }
            G.SelectObject(mdc, ico != IntPtr.Zero ? ico : font);
            foreach (Seg s in sg)
            {
                if (!s.Glyph || s.Sh == G_GPU || s.Sh == G_NET || !icoOK[s.Sh]) continue;
                int top, h, left, w; G.Ink(mdc, IcoCh[s.Sh], out top, out h, out left, out w);
                G.TextOutW(mdc, s.X + (s.Wd - w) / 2 - left, s.Y + s.Ht / 2 - (top + h / 2), IcoCh[s.Sh].ToString(), 1);
            }
            G.GdiFlush();
            int[] bigPx = new int[WB * HB]; Marshal.Copy(bp, bigPx, 0, bigPx.Length);
            int[] px = new int[Wd * Hh];
            for (int y = 0; y < Hh; y++)
                for (int x = 0; x < Wd; x++)
                {
                    int sum = 0;
                    for (int j = 0; j < SS; j++) { int row = (y * SS + j) * WB + x * SS; for (int i = 0; i < SS; i++) sum += bigPx[row + i] & 0xFF; }
                    int k = segmap[y * Wd + x];
                    int a = lut[sum / (SS * SS)] * (k > 0 ? sg[k - 1].Al : 255) / 255;
                    int c = k > 0 ? sg[k - 1].C : fg;
                    px[y * Wd + x] = a > 0 ? (a << 24) | ((G.R(c) * a / 255) << 16) | ((G.Gc(c) * a / 255) << 8) | (G.B(c) * a / 255) : 0x01000000;
                }
            // icon fallback when no icon font has the glyph: TraySense's own vector shapes
            int gsz = Math.Min(64, SC(16));
            foreach (Seg s in sg)
            {
                if (!s.Glyph || s.Sh == G_GPU || s.Sh == G_NET || icoOK[s.Sh]) continue;
                byte[] cov = Coverage(s.Sh == G_CPU ? G.SH_CPU : G.SH_RAM, gsz);
                int X0 = s.X / SS;
                for (int y = 0; y < gsz; y++) for (int xx = 0; xx < gsz; xx++)
                {
                    int a = cov[y * gsz + xx], Xp = X0 + xx, Y = s.Y / SS + y;
                    if (a == 0 || Xp >= Wd || Y < 0 || Y >= Hh) continue;
                    px[Y * Wd + Xp] = (a << 24) | (a << 16) | (a << 8) | a;
                }
            }
            Marshal.Copy(px, 0, pxp, px.Length);
            LastPx = px;
            G.SelectObject(mdc, bmp);
            G.SIZE sz = new G.SIZE(); sz.cx = Wd; sz.cy = Hh; G.POINT src = new G.POINT(0, 0);
            G.BLEND bf = new G.BLEND(); bf.alpha = 255; bf.format = 1;
            W = Wd; H = Hh;
            if (!G.UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, ref sz, mdc, ref src, 0, ref bf, 2) && Child)
            {
                ToPopup();
                G.UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, ref sz, mdc, ref src, 0, ref bf, 2);
            }
            G.SelectObject(mdc, ob); G.SelectObject(mdc, of);
            G.DeleteObject(big); G.DeleteObject(bmp);
        }
        finally { G.DeleteDC(mdc); }
        Place();
    }
    public static byte[] Coverage(int sh, int gs)
    {
        int S = gs * SS; byte[] outp = new byte[gs * gs];
        IntPtr dc = G.CreateCompatibleDC(IntPtr.Zero), bits; IntPtr big = G.Dib(dc, S, S, out bits);
        if (big != IntPtr.Zero)
        {
            IntPtr ob = G.SelectObject(dc, big);
            G.Shape(dc, S, sh, false, new float[4]); G.GdiFlush();
            int[] p = new int[S * S]; Marshal.Copy(bits, p, 0, p.Length);
            for (int y = 0; y < gs; y++) for (int x = 0; x < gs; x++)
            {
                int sum = 0; for (int j = 0; j < SS; j++) for (int i = 0; i < SS; i++) sum += p[(y * SS + j) * S + x * SS + i] & 0xFF;
                outp[y * gs + x] = (byte)(sum / (SS * SS));
            }
            G.SelectObject(dc, ob); G.DeleteObject(big);
        }
        G.DeleteDC(dc);
        return outp;
    }
    void ToPopup()
    {
        SetParent(Handle, IntPtr.Zero);
        SetWindowLongPtr(Handle, -16, new IntPtr(unchecked((int)0x80000000)));
        SetWindowLongPtr(Handle, -20, new IntPtr(GetWindowLongPtr(Handle, -20).ToInt64() | 0x8));
        Child = false; lastPos = new G.RECT();
        Log.W("traysense: the sensor bar can't be docked into the taskbar - floating above it");
    }
    public void ResetPos() { lastPos = new G.RECT(); }

    // scan result from UI Automation (TrayHost), -1 = none
    public int ScanTrayL = -1, ScanAppsR, ScanLeftL, ScanLeftR;
    public Action CompactChanged;
    public void Place()
    {
        if (!IsHandleCreated || IsDisposed) return;
        G.RECT tr, nr;
        if (Tb == IntPtr.Zero || !GetWindowRect(Tb, out tr) || (!Child && TaskbarWidget.FullscreenActive())) { ShowWindow(Handle, 0); return; }
        GetDpi();
        if (tr.bottom - tr.top > tr.right - tr.left)
        {
            IntPtr tn = FindWindowExW(Tb, IntPtr.Zero, Primary ? "TrayNotifyWnd" : "ClockButton", null);
            int bottom = tn != IntPtr.Zero && GetWindowRect(tn, out nr) && nr.bottom > nr.top ? nr.top : tr.bottom - SC(120);
            int vx = tr.left, vy = Math.Max(tr.top, bottom - SC(10) - H + SC(Shift));
            Apply(vx, vy, W, H);
            return;
        }
        int trayL, appsR, leftL = ScanLeftL, leftR = ScanLeftR; bool scan = ScanTrayL >= 0;
        if (scan) { trayL = ScanTrayL; appsR = ScanAppsR; }
        else
        {
            IntPtr tn = FindWindowExW(Tb, IntPtr.Zero, Primary ? "TrayNotifyWnd" : "ClockButton", null);
            if (tn != IntPtr.Zero && GetWindowRect(tn, out nr) && nr.right > nr.left) trayL = nr.left;
            else trayL = tr.right - (Primary ? SC(280) : SC(12));
            appsR = tr.left;
        }
        int pos = Pos;
        if (!scan && pos != 0) pos = 0;
        if (pos == 2 && leftR - leftL < SC(60)) pos = 0;
        int gapL = scan ? appsR + SC(10) : tr.left, gapR = trayL - SC(10);
        int avail = pos == 2 ? leftR - leftL - SC(20) : gapR - gapL;
        bool compact = Rows == 2 ? true : Rows == 1 ? false : Compact ? WideW > avail - SC(10) : WideW > avail;
        if (compact != Compact) { Compact = compact; sig = ""; if (CompactChanged != null) CompactChanged(); }
        if (pos != 0 && W > avail) pos = 0;
        int x = pos == 2 ? leftL + SC(10) : pos == 1 ? gapL : gapR - W;
        x += SC(Shift);
        Apply(x, tr.top, W, tr.bottom - tr.top);
    }
    void Apply(int x, int y, int w, int h)
    {
        if (Child) { G.POINT p = new G.POINT(x, y); ScreenToClient(Tb, ref p); x = p.x; y = p.y; }
        G.RECT want = new G.RECT(x, y, x + w, y + h);
        bool top = !Child || GetWindow(Tb, 5) == Handle;                                 // GW_CHILD: first (topmost) child
        if (want.left != lastPos.left || want.top != lastPos.top || want.right != lastPos.right || want.bottom != lastPos.bottom || !top || !IsWindowVisible(Handle))
        {
            SetWindowPos(Handle, Child ? IntPtr.Zero : new IntPtr(-1), x, y, w, h, 0x0010 | 0x0040);   // NOACTIVATE | SHOWWINDOW (HWND_TOP / TOPMOST)
            lastPos = want;
        }
        else if (!Child) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010);
    }
}

// hover graph: the last 150 readings of the group under the mouse (port of graph_draw)
class TsGraph : Form
{
    public TsBar Bar; public int Gid = -1;
    public TsGraph()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Size = new Size(1, 1);
        IntPtr h = Handle;
    }
    protected override CreateParams CreateParams { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x00080000 | 0x00000080 | 0x00000008 | 0x08000000 | 0x00000020; return cp; } }
    protected override bool ShowWithoutActivation { get { return true; } }
    class Series { public int M, Kind; public string Name; public Color Col; }
    static bool On(int m) { return ((Ts.Mask >> m) & 1) != 0; }
    static List<Series> GroupSeries(int gid)
    {
        List<Series> o = new List<Series>();
        Action<int, int, string, Color> add = delegate(int m, int k, string n, Color c) { if (On(m)) { Series s = new Series(); s.M = m; s.Kind = k; s.Name = n; s.Col = c; o.Add(s); } };
        Color hot = Theme.Desk, pw = Theme.Accent2, clk = Theme.Desk;
        if (gid == TsBar.G_CPU) { add(Ts.CPU, 0, "CPU usage", Theme.Accent); add(Ts.CPUT, 1, "CPU temperature", hot); add(Ts.CPUW, 2, "CPU power", pw); }
        else if (gid == TsBar.G_RAM) add(Ts.RAM, 0, "RAM usage", Theme.Low);
        else if (gid == TsBar.G_GPU)
        {
            add(Ts.GPU, 0, "GPU usage", Theme.Accent2); add(Ts.GPUT, 1, "GPU temperature", hot);
            add(Ts.GPUW, Ts.GpuPowerPct ? 0 : 2, Ts.GpuPowerPct ? "GPU power (TDP)" : "GPU power", pw); add(Ts.GPUCLK, 3, "GPU clock", clk);
            add(Ts.VRAM, 0, "VRAM usage", Theme.Accent2); add(Ts.MEMCLK, 3, "VRAM clock", clk);
        }
        else if (gid == TsBar.G_DISK) { add(Ts.DISKA, 0, "Storage utilization", Theme.Accent2); add(Ts.DISKT, 1, "SSD temperature", hot); }
        return o;
    }
    static string ValueText(int kind, double v)
    {
        int i = (int)(v + 0.5);
        return kind == 0 ? i + "%" : kind == 1 ? i + "\u00b0C" : kind == 2 ? i + " W" : i + " MHz";
    }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref G.POINT pDst, ref G.SIZE sz, IntPtr src, ref G.POINT pSrc, int key, ref G.BLEND bl, int fl);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out G.RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    public void Redraw()
    {
        if (Bar == null || Bar.IsDisposed || Gid < 0) { Hide(); return; }
        List<Series> sr = GroupSeries(Gid);
        if (sr.Count == 0) { Hide(); return; }
        float s = Bar.Dpi / 96f; if (s < 1) s = 1;
        int pad = (int)(10 * s), gw = (int)(240 * s), gh = (int)(30 * s), lh = (int)(17 * s), row = lh + gh + (int)(8 * s);
        int W = gw + 2 * pad, H = pad + sr.Count * row - (int)(8 * s) + pad;
        using (Bitmap bmp = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (GraphicsPath bg = Theme.Round(new RectangleF(0, 0, W, H), 8 * s)) using (SolidBrush bb = new SolidBrush(Color.FromArgb(38, 38, 38))) g.FillPath(bb, bg);
                using (Font fn = new Font("Segoe UI", 12 * s, FontStyle.Regular, GraphicsUnit.Pixel)) using (Font fb = new Font("Segoe UI Semibold", 12 * s, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush dim = new SolidBrush(Color.FromArgb(160, 160, 160))) using (SolidBrush fg = new SolidBrush(Color.FromArgb(240, 240, 240)))
                using (Pen grid = new Pen(Color.FromArgb(62, 62, 62)))
                {
                    int last = (Ts.HPos + Ts.HIST - 1) % Ts.HIST;
                    for (int k = 0; k < sr.Count; k++)
                    {
                        int y0 = pad + k * row, gy = y0 + lh;
                        string val = Ts.HCount > 0 && Ts.HistOk[sr[k].M, last] ? ValueText(sr[k].Kind, Ts.Hist[sr[k].M, last]) : "--";
                        g.DrawString(sr[k].Name, fn, dim, pad - 2, y0 - 2);
                        SizeF vs = g.MeasureString(val, fb);
                        g.DrawString(val, fb, fg, pad + gw - vs.Width + 2, y0 - 2);
                        g.DrawLine(grid, pad, gy + gh - 1, pad + gw, gy + gh - 1);
                        using (Pen dash = new Pen(Color.FromArgb(62, 62, 62))) { dash.DashPattern = new float[] { 3, 3 }; g.DrawLine(dash, pad, gy + gh / 2, pad + gw, gy + gh / 2); }
                        double mx = 0; int cnt = Ts.HCount;
                        for (int i = 0; i < cnt; i++) { int idx = (Ts.HPos + Ts.HIST - cnt + i) % Ts.HIST; if (Ts.HistOk[sr[k].M, idx] && Ts.Hist[sr[k].M, idx] > mx) mx = Ts.Hist[sr[k].M, idx]; }
                        double lo = 0, hi = sr[k].Kind == 0 ? 100 : sr[k].Kind == 1 ? Math.Max(100, mx) : (mx > 0 ? mx * 1.15 : 1);
                        List<PointF> pts = new List<PointF>();
                        for (int i = 0; i < cnt; i++)
                        {
                            int idx = (Ts.HPos + Ts.HIST - cnt + i) % Ts.HIST;
                            if (!Ts.HistOk[sr[k].M, idx]) continue;
                            double v = Math.Max(lo, Math.Min(hi, Ts.Hist[sr[k].M, idx]));
                            pts.Add(new PointF(pad + (float)((Ts.HIST - cnt + i) * (gw - 1.0) / (Ts.HIST - 1)), gy + 1 + (float)((gh - 2) * (1.0 - (v - lo) / (hi - lo)))));
                        }
                        if (pts.Count >= 2)
                        {
                            List<PointF> poly = new List<PointF>(pts); poly.Add(new PointF(pts[pts.Count - 1].X, gy + gh)); poly.Add(new PointF(pts[0].X, gy + gh));
                            using (SolidBrush fb2 = new SolidBrush(Color.FromArgb(60, sr[k].Col))) g.FillPolygon(fb2, poly.ToArray());
                            using (Pen lp = new Pen(sr[k].Col, 1.5f * s)) { lp.LineJoin = LineJoin.Round; g.DrawLines(lp, pts.ToArray()); }
                        }
                    }
                }
            }
            // place: centred over the hovered group, above (or below) the taskbar, inside the monitor
            Rectangle gr = Bar.Grc.Count > 0 ? Bar.Grc[0] : Rectangle.Empty;
            for (int i = 0; i < Bar.Gid.Count; i++) if (Bar.Gid[i] == Gid) gr = Bar.Grc[i];
            Point p0 = Bar.PointToScreen(gr.Location);
            G.RECT tr; GetWindowRect(Bar.Tb, out tr);
            Rectangle mr = Screen.FromHandle(Bar.Tb != IntPtr.Zero ? Bar.Tb : Bar.Handle).Bounds;
            int gap = (int)(8 * s), x, y;
            if (Bar.Vert) { y = p0.Y + gr.Height / 2 - H / 2; x = tr.left > (mr.Left + mr.Right) / 2 ? tr.left - W - gap : tr.right + gap; }
            else { x = p0.X + gr.Width / 2 - W / 2; y = tr.top > (mr.Top + mr.Bottom) / 2 ? tr.top - H - gap : tr.bottom + gap; }
            x = Math.Max(mr.Left + gap, Math.Min(x, mr.Right - gap - W)); y = Math.Max(mr.Top + gap, Math.Min(y, mr.Bottom - gap - H));
            IntPtr screen = IntPtr.Zero, mem = G.CreateCompatibleDC(IntPtr.Zero), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = G.SelectObject(mem, hb);
            G.SIZE sz = new G.SIZE(); sz.cx = W; sz.cy = H; G.POINT src = new G.POINT(0, 0), dst = new G.POINT(x, y);
            G.BLEND bf = new G.BLEND(); bf.alpha = 255; bf.format = 1;
            UpdateLayeredWindow(Handle, screen, ref dst, ref sz, mem, ref src, 0, ref bf, 2);
            G.SelectObject(mem, old); G.DeleteObject(hb); G.DeleteDC(mem);
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0010 | 0x0040);
        }
    }
}

// tray-icon mode ("Big labels on taskbar" off): one tray icon per reading, number inside a CPU / RAM / GPU shape
class TsTrayIcons : IDisposable
{
    readonly NotifyIcon[] icons = new NotifyIcon[Ts.TRAYN]; readonly string[] txt = new string[Ts.TRAYN]; readonly IntPtr[] hico = new IntPtr[Ts.TRAYN];
    public Action<Point> Menu;
    static readonly int[] SHAPE = { G.SH_CPU, G.SH_CPU, G.SH_RAM, G.SH_GPU, G.SH_GPU, G.SH_RAM, G.SH_RAM };
    static readonly bool[] ISTEMP = { false, true, false, false, true, false, true };
    static readonly int[] COL = { G.RGB(80, 190, 255), 0, G.RGB(185, 145, 255), G.RGB(118, 215, 90), 0, G.RGB(118, 215, 90), 0 };
    static int Heat(double t)
    {
        double[] T = { 35, 55, 70, 80, 90 };
        int[] C = { G.RGB(60, 170, 255), G.RGB(70, 210, 110), G.RGB(250, 205, 50), G.RGB(255, 135, 40), G.RGB(255, 45, 45) };
        if (t <= T[0]) return C[0];
        for (int i = 1; i < 5; i++)
            if (t < T[i])
            {
                double k = (t - T[i - 1]) / (T[i] - T[i - 1]); int a = C[i - 1], b = C[i];
                return G.RGB((int)(G.R(a) + (G.R(b) - G.R(a)) * k), (int)(G.Gc(a) + (G.Gc(b) - G.Gc(a)) * k), (int)(G.B(a) + (G.B(b) - G.B(a)) * k));
            }
        return C[4];
    }
    static void Over(ref double r, ref double g, ref double b, ref double a, int c, double ca)
    {
        double na = ca + a * (1 - ca); if (na <= 0) return;
        r = (G.R(c) * ca + r * a * (1 - ca)) / na; g = (G.Gc(c) * ca + g * a * (1 - ca)) / na; b = (G.B(c) * ca + b * a * (1 - ca)) / na; a = na;
    }
    static readonly Dictionary<string, IntPtr> fonts = new Dictionary<string, IntPtr>();
    static IntPtr FontFor(IntPtr dc, int sh, int len, int iw, int ih)
    {
        string key = sh + "|" + len + "|" + iw + "|" + ih; IntPtr f0;
        if (fonts.TryGetValue(key, out f0)) return f0;
        for (int h = ih * 3 / 2; h > 4; h -= 1 + h / 24)
        {
            IntPtr f = G.CreateFontW(-h, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 3, 0, "Bahnschrift SemiBold Condensed");
            IntPtr o = G.SelectObject(dc, f); G.SIZE s; G.TEXTMETRIC tm;
            G.GetTextExtentPoint32W(dc, "000", len, out s); G.GetTextMetricsW(dc, out tm); G.SelectObject(dc, o);
            if (s.cx <= iw && tm.tmAscent - tm.tmInternalLeading <= ih) { fonts[key] = f; return f; }
            G.DeleteObject(f);
        }
        IntPtr d = G.GetStockObject(G.DEFGUI); fonts[key] = d; return d;
    }
    static IntPtr MakeIcon(int m, string t)
    {
        int s = Math.Max(16, Math.Min(64, SystemInformation.SmallIconSize.Width)), SS = 4, S = s * SS, sh = SHAPE[m];
        bool solid = ISTEMP[m] && Ts.Ok[m];
        byte[][] cov = new byte[3][];
        IntPtr dc = G.CreateCompatibleDC(IntPtr.Zero), bits; IntPtr big = G.Dib(dc, S, S, out bits);
        IntPtr ob = G.SelectObject(dc, big);
        G.SetBkMode(dc, 1); G.SetTextColor(dc, 0xFFFFFF);
        float[] inn = new float[4];
        Func<float, int> P = delegate(float v) { return (int)(v * S / 16.0f + 0.5f); };
        int[] p = new int[S * S];
        for (int layer = 0; layer < 3; layer++)
        {
            G.RECT all = new G.RECT(0, 0, S, S); G.FillRect(dc, ref all, G.GetStockObject(G.BLACK));
            if (layer == 0) G.Shape(dc, S, sh, solid, inn);
            else if (layer == 1)
            {
                if (!ISTEMP[m] && Ts.Ok[m])
                {
                    double pc = Math.Max(0, Math.Min(100, Ts.Val[m])); float y = inn[3] - (inn[3] - inn[1]) * (float)pc / 100f;
                    if (pc > 0.5) { G.RECT r = new G.RECT(P(inn[0]), P(y), P(inn[2]), P(inn[3])); G.FillRect(dc, ref r, G.GetStockObject(G.WHITE)); }
                }
            }
            else
            {
                int ix = P(inn[0]), iy = P(inn[1]), iw = P(inn[2]) - ix, ih = P(inn[3]) - iy, pad = S / 64;
                IntPtr of = G.SelectObject(dc, FontFor(dc, sh, Math.Min(3, t.Length), iw - 2 * pad, ih - 2 * pad));
                G.TEXTMETRIC tm; G.SIZE ts; G.GetTextMetricsW(dc, out tm); G.GetTextExtentPoint32W(dc, t, t.Length, out ts);
                int cap = tm.tmAscent - tm.tmInternalLeading;
                G.TextOutW(dc, ix + (iw - ts.cx) / 2, iy + (ih - cap) / 2 - tm.tmInternalLeading, t, t.Length);
                G.SelectObject(dc, of);
            }
            G.GdiFlush(); Marshal.Copy(bits, p, 0, p.Length);
            cov[layer] = new byte[s * s];
            for (int y = 0; y < s; y++) for (int x = 0; x < s; x++)
            {
                int sum = 0; for (int j = 0; j < SS; j++) for (int i = 0; i < SS; i++) sum += p[(y * SS + j) * S + x * SS + i] & 0xFF;
                cov[layer][y * s + x] = (byte)(sum / (SS * SS));
            }
        }
        G.SelectObject(dc, ob); G.DeleteObject(big);
        int col = !Ts.Ok[m] ? G.RGB(140, 140, 140) : ISTEMP[m] ? Heat(Ts.Val[m]) : COL[m], fg = 0xFFFFFF;
        IntPtr cbits; IntPtr color = G.Dib(dc, s, s, out cbits);
        int[] o = new int[s * s];
        for (int i = 0; i < s * s; i++)
        {
            double F = cov[0][i] / 255.0, Bv = cov[1][i] / 255.0, T = cov[2][i] / 255.0, r = 0, g = 0, b = 0, a = 0;
            if (solid) Over(ref r, ref g, ref b, ref a, col, F * (1 - T));
            else { Over(ref r, ref g, ref b, ref a, col, Bv * 0.42); Over(ref r, ref g, ref b, ref a, col, F); Over(ref r, ref g, ref b, ref a, fg, T); }
            int A = (int)(a * 255 + 0.5);
            o[i] = A > 0 ? (A << 24) | ((int)(r + .5) << 16) | ((int)(g + .5) << 8) | (int)(b + .5) : 0;
        }
        Marshal.Copy(o, 0, cbits, o.Length);
        G.DeleteDC(dc);
        IntPtr mask = G.CreateBitmap(s, s, 1, 1, new byte[8 * 64]);
        G.ICONINFO ii = new G.ICONINFO(); ii.fIcon = true; ii.mask = mask; ii.color = color;
        IntPtr ic = G.CreateIconIndirect(ref ii);
        G.DeleteObject(mask); G.DeleteObject(color);
        return ic;
    }
    static string Tip(int m)
    {
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        if (!Ts.Ok[m]) return Ts.Names[m] + ": n/a";
        switch (m)
        {
            case Ts.RAM: return string.Format(ci, "RAM: {0:0}%  ({1:0.0} / {2:0.0} GB)", Ts.Val[m], Ts.RamUsed, Ts.RamTotal);
            case Ts.VRAM: return string.Format(ci, "VRAM: {0:0}%  ({1:0.0} / {2:0.0} GB)", Ts.Val[m], Ts.VramUsed, Ts.VramTotal / 1073741824.0);
            case Ts.GPU: { string t = string.Format(ci, "GPU: {0:0}%  {1}", Ts.Val[m], Ts.GpuName); return t.Length > 63 ? t.Substring(0, 63) : t; }
            case Ts.GPUT: return string.Format(ci, "GPU temp: {0:0}\u00b0C", Ts.Val[m]);
            case Ts.CPUT: return string.Format(ci, "CPU temp: {0:0}\u00b0C", Ts.Val[m]);
            case Ts.DISKT: return string.Format(ci, "SSD temp: {0:0}\u00b0C", Ts.Val[m]);
            default: return string.Format(ci, "CPU: {0:0}%", Ts.Val[m]);
        }
    }
    public void Refresh(bool on, bool force)
    {
        for (int m = 0; m < Ts.TRAYN; m++)
        {
            bool want = on && ((Ts.Mask >> m) & 1) != 0;
            if (!want) { if (icons[m] != null) { icons[m].Visible = false; icons[m].Dispose(); icons[m] = null; } if (hico[m] != IntPtr.Zero) { G.DestroyIcon(hico[m]); hico[m] = IntPtr.Zero; } continue; }
            string t = !Ts.Ok[m] ? "--" : Math.Max(0, Math.Min(999, (int)(Ts.Val[m] + 0.5))).ToString();
            if (!force && icons[m] != null && t == txt[m]) { icons[m].Text = Tip(m); continue; }
            txt[m] = t;
            IntPtr old = hico[m]; hico[m] = MakeIcon(m, t);
            if (icons[m] == null)
            {
                icons[m] = new NotifyIcon();
                icons[m].MouseUp += delegate(object s, MouseEventArgs e) { if (Menu != null) Menu(Cursor.Position); };
            }
            icons[m].Icon = Icon.FromHandle(hico[m]); icons[m].Text = Tip(m); icons[m].Visible = true;
            if (old != IntPtr.Zero) G.DestroyIcon(old);
        }
    }
    public void Dispose() { Refresh(false, true); }
}

// ---------------------------------------------------------------- tray host: media bar + TraySense bars, menus, UI Automation scan
static class TrayHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr p, IntPtr after, string cls, string name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out G.RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);

    public static TraySettings S;
    static TrayApp app; static SynchronizationContext ui;
    static MediaWidget media; static readonly List<TsBar> bars = new List<TsBar>(); static TsGraph graph; static TsTrayIcons trayIcons;
    static readonly System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
    static bool game; static DateTime retryAt = DateTime.MinValue;
    static TrayForm form; static WinEventProc hookProc;
    static volatile bool scanDirty = true, scanning; static DateTime lastScan = DateTime.MinValue; static int scanFailures;
    static readonly Dictionary<IntPtr, int[]> scan = new Dictionary<IntPtr, int[]>();
    static readonly Dictionary<IntPtr, G.RECT> scanBounds = new Dictionary<IntPtr, G.RECT>();
    static readonly Dictionary<IntPtr, DateTime> scanMissing = new Dictionary<IntPtr, DateTime>();
    public static bool KeepScan(DateTime since, DateTime now) { return (now-since).TotalSeconds < 5; }

    public static void Start(TrayApp a)
    {
        app = a; ui = SynchronizationContext.Current;
        S = TraySettings.Load();
        Cleanup332();
        Ts.Sampled = delegate { ui.Post(delegate { OnSampled(); }, null); };
        graph = new TsGraph();
        t.Interval = 1000; t.Tick += delegate { Check(); };
        // a window appeared / disappeared on the taskbar: scan the layout again (like TraySense)
        hookProc = new WinEventProc(delegate(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint th, uint time)
        {
            if (obj != 0 || child != 0 || hwnd == IntPtr.Zero || GetAncestor(hwnd, 2) != hwnd) return;
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            if ((ex & 0x40000) != 0 || ((ex & 0x80) == 0 && GetWindow(hwnd, 4) == IntPtr.Zero)) scanDirty = true;
        });
        SetWinEventHook(0x8002, 0x8003, IntPtr.Zero, hookProc, 0, 0, 0x0002);   // EVENT_OBJECT_SHOW..HIDE, skip own process
        Apply(); t.Start();
    }
    // 3.32.0 leftovers (battery reader removed in 3.33.0)
    static void Cleanup332()
    {
        foreach (string f in new string[] { Path.Combine(Config.Root, @"tools\headsetcontrol.exe"), Path.Combine(Config.Root, "battery-history.json"), Path.Combine(Config.Root, @"pawnio\IntelMSR.bin") })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
    }
    public static bool GameRunning { get { return game; } }
    public static List<Rectangle> MediaSlots(IntPtr tb, int tw, int th, bool rust)
    {
        List<Rectangle> result = new List<Rectangle>();
        if (rust) return result; // WinRust uses explicit draggable placement, not Explorer UIA slots.
        int[] a; G.RECT tr, prior; bool stale;
        if (!GetWindowRect(tb,out tr)) return result;
        lock(scan) {
            if (!scan.TryGetValue(tb,out a) || !scanBounds.TryGetValue(tb,out prior) || prior.left != tr.left || prior.top != tr.top || prior.right != tr.right || prior.bottom != tr.bottom) return result;
            DateTime since; stale = scanMissing.TryGetValue(tb,out since);
            if (stale && !KeepScan(since,DateTime.UtcNow)) return result;
        }
        // While Explorer is rearranging buttons, reserve an extra icon-width gap.
        int gap = Math.Max(4,th/8) + (stale ? th : 0);
        if(a[3]-a[2]>2*gap) result.Add(Rectangle.FromLTRB(a[2]-tr.left+gap,0,a[3]-tr.left-gap,th));
        if(a[0]-a[1]>2*gap) result.Add(Rectangle.FromLTRB(a[1]-tr.left+gap,0,a[0]-tr.left-gap,th));
        foreach (TsBar b in bars) {
            if (b.Tb != tb || !b.Alive || !b.Visible) continue;
            G.RECT br; if (!GetWindowRect(b.Handle,out br)) continue;
            int l=br.left-tr.left-gap,r=br.right-tr.left+gap;
            for(int i=result.Count-1;i>=0;i--) {
                Rectangle q=result[i]; if(l>=q.Right||r<=q.Left) continue;
                result.RemoveAt(i);
                if(l>q.Left) result.Add(Rectangle.FromLTRB(q.Left,0,l,th));
                if(r<q.Right) result.Add(Rectangle.FromLTRB(r,0,q.Right,th));
            }
        }
        return result;
    }
    public static void Game(bool running) { game = running; } // sampling continues at 3 s, without foreground overlays
    public static string Summary()
    {
        if (S == null) return "";
        List<string> on = new List<string>();
        if (S.MediaOn) on.Add("media bar"); if (S.SensorsOn) on.Add("sensors");
        return on.Count == 0 ? "all off" : string.Join(", ", on.ToArray());
    }
    public static void OpenForm()
    {
        if (form == null || form.IsDisposed) form = new TrayForm();
        form.Show(); form.Activate();
    }
    public static void Changed() { S.Save(); Apply(); }
    public static void RefreshAppearance(){if(media!=null&&!media.IsDisposed)media.Render();}

    public static void Apply()
    {
        try
        {
            Retire();
            Ts.Mask = S.Mask; Ts.Wanted = S.SensorsOn;
            if (S.SensorsOn) { Ts.Start(); Ts.Wake(true); }
            if (S.MediaOn && media == null && TaskbarWidget.MediaAnchor() != IntPtr.Zero)
            {
                media = new MediaWidget(S); IntPtr h = media.Handle;
                if (!media.DockIn()) { Log.W("tray: media bar could not dock into the taskbar"); media.Dispose(); media = null; } else media.Begin();
            }
            else if (!S.MediaOn && media != null) { media.Dispose(); media = null; }
            if (media != null) { media.S = S; media.Render(); }
            Refresh(true);
        }
        catch (Exception ex) { Log.W("tray: apply: " + ex.Message); }
    }
    static void OnSampled()
    {
        Ts.HistPush();
        Refresh(false);
        if (graph != null && graph.Visible) graph.Redraw();
        if (S.SensorsOn && S.Mode == 0 && !game && !TaskbarWidget.FullscreenActive() && !scanning && (scanDirty || (DateTime.Now - lastScan).TotalSeconds >= 15)) StartScan();
    }
    static List<IntPtr> Taskbars()
    {
        List<IntPtr> l = new List<IntPtr>();
        IntPtr p = FindWindowW("Shell_TrayWnd", null), s = IntPtr.Zero;
        if (p != IntPtr.Zero) l.Add(p);
        while (l.Count < 8 && (s = FindWindowExW(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) l.Add(s);
        return l;
    }
    static bool Wanted(IntPtr tb, IntPtr main, bool others)
    {
        if (S.ShowOn == 1) return true;
        if (S.ShowOn == 2 && others) return tb != main;
        return tb == main;
    }
    public static void Refresh(bool force)
    {
        if (S == null) return;
        bool sensors = S.SensorsOn;
        if (S.Mode == 1 && sensors) { if (trayIcons == null) { trayIcons = new TsTrayIcons(); trayIcons.Menu = delegate(Point p) { ShowMenu(null, p); }; } trayIcons.Refresh(true, force); }
        else if (trayIcons != null) { trayIcons.Dispose(); trayIcons = null; }
        if (!sensors || S.Mode != 0) { foreach (TsBar b in bars) b.Dispose(); bars.Clear(); if (graph != null) graph.Hide(); return; }
        List<IntPtr> tbs = Taskbars(); IntPtr main = tbs.Count > 0 ? tbs[0] : IntPtr.Zero;
        bool others = tbs.Count > (main != IntPtr.Zero ? 1 : 0);
        for (int i = bars.Count - 1; i >= 0; i--)
            if (!bars[i].Alive || !tbs.Contains(bars[i].Tb) || !Wanted(bars[i].Tb, main, others)) { if (graph.Bar == bars[i]) graph.Hide(); bars[i].Dispose(); bars.RemoveAt(i); }
        foreach (IntPtr tb in tbs)
        {
            if (!Wanted(tb, main, others)) continue;
            bool have = false; foreach (TsBar b in bars) if (b.Tb == tb) have = true;
            if (have) continue;
            TsBar nb = new TsBar(tb, tb == main);
            nb.Hover = Hover; nb.Leave = delegate { graph.Gid = -1; graph.Bar = null; graph.Hide(); };
            nb.Menu = delegate(TsBar b) { ShowMenu(b, Cursor.Position); };
            nb.CompactChanged = delegate { ui.Post(delegate { Refresh(true); }, null); };
            bars.Add(nb);
        }
        foreach (TsBar b in bars)
        {
            b.Rows = S.Layout; b.Pos = S.Position; b.Shift = S.Shift;
            int[] r; lock (scan) { if (!scan.TryGetValue(b.Tb, out r)) r = null; }
            if (r != null) { b.ScanTrayL = r[0]; b.ScanAppsR = r[1]; b.ScanLeftL = r[2]; b.ScanLeftR = r[3]; } else b.ScanTrayL = -1;
            try { b.Draw(force); } catch (Exception ex) { Log.W("traysense: draw: " + ex.Message); }
        }
    }
    static void Hover(TsBar b, int x, int y)
    {
        int gid = -1;
        for (int i = 0; i < b.Grc.Count; i++) if (b.Grc[i].Contains(x, y)) gid = b.Gid[i];
        if (gid < 0) { graph.Gid = -1; graph.Bar = null; graph.Hide(); return; }
        if (graph.Bar == b && graph.Gid == gid && graph.Visible) return;
        graph.Bar = b; graph.Gid = gid; graph.Redraw();
    }
    static void Check()
    {
        try
        {
            if (media != null && media.DockLost()) { Log.W("tray: desktop bar changed - attaching media again"); media.Dispose(); media = null; Apply(); return; }
            if (S.MediaOn && media == null && DateTime.Now > retryAt && TaskbarWidget.MediaAnchor() != IntPtr.Zero) { retryAt = DateTime.Now.AddSeconds(2); Apply(); return; }
            bool hidden = game || TaskbarWidget.FullscreenActive();
            if (S.MediaOn && !TaskbarWidget.IsRustAnchor(TaskbarWidget.MediaAnchor()) && !hidden && !scanning && (scanDirty || (DateTime.Now-lastScan).TotalSeconds >= 15)) StartScan();
            MediaSession.BarWanted = media != null && !game && !media.BlockedByFullscreen();
            if (S.SensorsOn && S.Mode == 0) foreach (TsBar b in bars) if (!b.Alive || !IsWindow(b.Tb)) { Refresh(true); break; }
        }
        catch (Exception ex) { Log.W("tray: " + ex.Message); }
    }

    // ---- UI Automation scan (where the app buttons end and the tray starts), on a worker thread
    static void StartScan()
    {
        scanning = true; scanDirty = false;
        List<IntPtr> tbs = Taskbars(); IntPtr main = tbs.Count > 0 ? tbs[0] : IntPtr.Zero;
        HashSet<IntPtr> ours = new HashSet<IntPtr>(); foreach (TsBar b in bars) if (b.IsHandleCreated) ours.Add(b.Handle); if (media != null && media.IsHandleCreated) ours.Add(media.Handle);
        Thread th = new Thread(delegate()
        {
            Dictionary<IntPtr, int[]> res = new Dictionary<IntPtr, int[]>();
            Dictionary<IntPtr, G.RECT> bounds = new Dictionary<IntPtr, G.RECT>();
            foreach (IntPtr tb in tbs)
            {
                int a, b, c, d;
                try {
                    G.RECT before, after;
                    if (GetWindowRect(tb,out before) && ScanOne(tb, tb == main, ours, out a, out b, out c, out d) &&
                        GetWindowRect(tb,out after) && before.left == after.left && before.top == after.top && before.right == after.right && before.bottom == after.bottom)
                    { res[tb] = new int[] { a,b,c,d }; bounds[tb] = after; }
                }
                catch (Exception ex) { Log.W("traysense: UI Automation scan: " + ex.Message); }
            }
            lock (scan)
            {
                DateTime now = DateTime.UtcNow;
                foreach (IntPtr old in new List<IntPtr>(scan.Keys))
                {
                    if (!tbs.Contains(old)) { scan.Remove(old); scanMissing.Remove(old); scanBounds.Remove(old); continue; }
                    if (res.ContainsKey(old)) { scanMissing.Remove(old); continue; }
                    DateTime since;
                    if (!scanMissing.TryGetValue(old,out since)) scanMissing[old] = since = now;
                    if (!KeepScan(since, now)) { scan.Remove(old); scanMissing.Remove(old); scanBounds.Remove(old); }
                }
                foreach (KeyValuePair<IntPtr,int[]> kv in res) { scan[kv.Key] = kv.Value; scanBounds[kv.Key] = bounds[kv.Key]; scanMissing.Remove(kv.Key); }
                if (res.Count < tbs.Count) { if (++scanFailures <= 5 || scanMissing.Count > 0) scanDirty = true; } else scanFailures = 0;
            }
            lastScan = DateTime.Now; scanning = false;
            ui.Post(delegate { Refresh(false); }, null);
        });
        th.IsBackground = true; th.SetApartmentState(ApartmentState.MTA); th.Start();
    }
    static bool ScanOne(IntPtr tb, bool primary, HashSet<IntPtr> ours, out int outTray, out int outApps, out int outLeftL, out int outLeftR)
    {
        outTray = outApps = outLeftL = outLeftR = 0;
#if UIA
        G.RECT tr;
        if (!GetWindowRect(tb, out tr) || FindWindowExW(tb, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null) == IntPtr.Zero) return false;
        System.Windows.Automation.AutomationElement root = System.Windows.Automation.AutomationElement.FromHandle(tb);
        System.Windows.Automation.CacheRequest cr = new System.Windows.Automation.CacheRequest();
        cr.Add(System.Windows.Automation.AutomationElement.ClassNameProperty);
        cr.Add(System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
        cr.Add(System.Windows.Automation.AutomationElement.IsOffscreenProperty);
        cr.Add(System.Windows.Automation.AutomationElement.NativeWindowHandleProperty);
        cr.AutomationElementMode = System.Windows.Automation.AutomationElementMode.None;
        System.Windows.Automation.AutomationElementCollection all;
        using (cr.Activate()) all = root.FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
        int tbw = tr.right - tr.left;
        List<Rectangle> rc = new List<Rectangle>(); List<bool> app = new List<bool>();
        foreach (System.Windows.Automation.AutomationElement e in all)
        {
            if (rc.Count >= 256) break;
            string cls = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.ClassNameProperty) as string;
            object ro = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.BoundingRectangleProperty);
            if (!(ro is System.Windows.Rect)) continue;
            System.Windows.Rect r = (System.Windows.Rect)ro; if (r.IsEmpty) continue;
            object oo = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.IsOffscreenProperty);
            bool off = oo is bool && (bool)oo;
            object ho = e.GetCachedPropertyValue(System.Windows.Automation.AutomationElement.NativeWindowHandleProperty);
            if (ho is int && ours.Contains(new IntPtr((int)ho))) continue;
            if (cls != null && cls.StartsWith("WindowsForms10.")) continue;                    // our own bars
            int l = (int)r.Left, t = (int)r.Top, rr = (int)r.Right, b = (int)r.Bottom, w = rr - l;
            if (!off && w > 0 && b > t && w < tbw / 3 && t < tr.bottom && b > tr.top)
            {
                rc.Add(Rectangle.FromLTRB(l, t, rr, b));
                app.Add(cls != null && (cls.StartsWith("Taskbar.") || cls.StartsWith("StartButton") || cls.StartsWith("SearchBox")));
            }
        }
        int appsR = tr.left, trayL = tr.right; bool apps = false;
        for (int i = 0; i < rc.Count; i++) if (app[i] && rc[i].Right > appsR) { appsR = rc[i].Right; apps = true; }
        for (int i = 0; i < rc.Count; i++) if (!app[i] && rc[i].Left >= appsR && rc[i].Left < trayL) trayL = rc[i].Left;
        IntPtr tn = FindWindowExW(tb, IntPtr.Zero, "TrayNotifyWnd", null); G.RECT nr;
        if (tn != IntPtr.Zero && GetWindowRect(tn, out nr) && nr.right > nr.left && nr.left < trayL) trayL = nr.left;
        if ((primary && !apps) || trayL <= appsR) return false;
        bool[] used = new bool[rc.Count];
        int cur = tr.left, mid = tr.left + tbw / 2, bestL = 0, bestR = 0;
        while (true)
        {
            int k = -1;
            for (int i = 0; i < rc.Count; i++) if (!used[i] && rc[i].Left < appsR && (k < 0 || rc[i].Left < rc[k].Left)) k = i;
            if (k < 0) break;
            used[k] = true;
            if (cur < mid && rc[k].Left - cur > bestR - bestL) { bestL = cur; bestR = rc[k].Left; }
            if (rc[k].Right > cur) cur = rc[k].Right;
        }
        outTray = trayL; outApps = appsR; outLeftL = bestL; outLeftR = bestR;
        return true;
#else
        return false;
#endif
    }

    // ---- TraySense's right-click menu (minus its own autostart / updates / exit - PUPPYTOOL does those)
    static ToolStripMenuItem Item(ToolStripItemCollection c, string text, bool chk, EventHandler click)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(text); i.Checked = chk; i.ForeColor = Theme.Text; if (click != null) i.Click += click; c.Add(i); return i;
    }
    public static void ShowMenu(TsBar b, Point at)
    {
        ContextMenuStrip m = new ContextMenuStrip(); m.ShowImageMargin = false; m.ShowCheckMargin = true;
        for (int i = 0; i < Ts.N; i++)
        {
            int mm = i;
            if (mm >= Ts.TRAYN && S.Mode == 1) continue;
            string lbl = Ts.Names[mm]; bool on = ((S.Mask >> mm) & 1) != 0;
            if (mm == Ts.CPUT && Ts.pioState == 1) lbl += "  (CPU sensor)";
            else if (mm == Ts.CPUW && Ts.pioState != 1) lbl += "  (needs CPU sensor)";
            else if (mm == Ts.GPUW && !Ts.GpuPowerSupported) { ToolStripMenuItem g = Item(m.Items, lbl + "  (not supported by this GPU)", false, null); g.Enabled = false; continue; }
            else if ((mm == Ts.CPUT || mm == Ts.GPUT || mm == Ts.DISKT) && on && !Ts.Ok[mm]) lbl += "  (no sensor found)";
            Item(m.Items, lbl, on, delegate
            {
                int nm = S.Mask ^ (1 << mm); if (nm == 0) return;
                S.Mask = nm;
                if (mm == Ts.CPUW && ((nm >> mm) & 1) != 0 && Ts.pioState != 1) CpuTempSetup();
                Changed();
            });
        }
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        if (Ts.StRunning) Item(m.Items, "Speed test running...", false, null).Enabled = false;
        else Item(m.Items, Ts.StDown > 0 ? "Run speed test  (last: \u2193" + Speed(Ts.StDown) + "  \u2191" + Speed(Ts.StUp) + ")" : "Run speed test", false, delegate { SpeedTest(); });
        if (Ts.pioState != 1 && Ts.pioState != 6) Item(m.Items, "Turn on CPU temperature...", false, delegate { CpuTempSetup(); });
        m.Items.Add(new ToolStripSeparator());
        Item(m.Items, "Big labels on taskbar", S.Mode == 0, delegate { S.Mode = S.Mode == 0 ? 1 : 0; Changed(); });
        if (S.Mode == 0)
        {
            ToolStripMenuItem on = Item(m.Items, "Show on", false, null);
            string[] wn = { "Main taskbar", "All taskbars", "Other monitors only" };
            for (int i = 0; i < 3; i++) { int v = i; Item(on.DropDownItems, wn[i], S.ShowOn == i, delegate { S.ShowOn = v; Changed(); }); }
            ToolStripMenuItem ps = Item(m.Items, "Position", false, null);
            string[] pn = { "Next to tray", "After apps", "Left side" };
            for (int i = 0; i < 3; i++) { int v = i; Item(ps.DropDownItems, pn[i], S.Position == i, delegate { S.Position = v; S.Shift = 0; Changed(); }); }
            ToolStripMenuItem rw = Item(m.Items, "Layout", false, null);
            string[] rn = { "Auto", "One row", "Two rows" };
            for (int i = 0; i < 3; i++) { int v = i; Item(rw.DropDownItems, rn[i], S.Layout == i, delegate { S.Layout = v; Changed(); }); }
            bool vert = false; foreach (TsBar x in bars) if (x.Vert) vert = true;
            Item(m.Items, vert ? "Move up" : "Move left", false, delegate { Move(-10); });
            Item(m.Items, vert ? "Move down" : "Move right", false, delegate { Move(10); });
            Item(m.Items, "Reset position", false, delegate { Move(0); });
        }
        Item(m.Items, "Refresh: every 3 seconds", true, null).Enabled = false;
        m.Items.Add(new ToolStripSeparator());
        Item(m.Items, "Tray customization...", false, delegate { OpenForm(); });
        Item(m.Items, "Hide the sensors", false, delegate { S.SensorsOn = false; Changed(); });
        foreach (ToolStripItem it in m.Items) { ToolStripMenuItem mi = it as ToolStripMenuItem; if (mi != null) foreach (ToolStripItem d in mi.DropDownItems) d.ForeColor = Theme.Text; }
        Ui.StyleMenu(m);
        m.Show(at);
    }
    static string Speed(double bits) { return bits >= 1e9 ? (bits / 1e9).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " Gbps" : (bits / 1e6).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " Mbps"; }
    static void Move(int d)
    {
        S.Shift = d == 0 ? 0 : S.Shift + d; S.Save();
        foreach (TsBar b in bars) { b.Shift = S.Shift; b.ResetPos(); b.Place(); }
    }
    public static void SpeedTest()
    {
        if (Ts.StRunning) return;
        if (!S.SpeedTestOk)
        {
            if (MessageBox.Show("The speed test downloads and uploads throwaway data from Cloudflare's speed test server (speed.cloudflare.com) for a few seconds." + Environment.NewLine + Environment.NewLine +
                "On a fast connection that can be a few hundred MB, and games or downloads will slow down while it runs." + Environment.NewLine + Environment.NewLine + "Run it now?",
                "CUTETOOL - Speed test", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            S.SpeedTestOk = true; S.Save();
        }
        Ts.SpeedTest(delegate { ui.Post(delegate { Refresh(false); }, null); });
        Refresh(false);
    }
    public static void CpuTempSetup()
    {
        Ts.PioInit(); Ts.Wake(true);
        switch (Ts.pioState)
        {
            case 1: MessageBox.Show("CPU temperature is on.", "CuteTool"); return;
            case 3: case 5: case 6: MessageBox.Show("CPU temperature isn't supported on this processor (Intel Core or AMD Ryzen / EPYC are supported).", "CuteTool"); return;
            case 4: MessageBox.Show("Reading the CPU temperature sensor needs administrator rights - restart CuteTool as administrator.", "CuteTool"); return;
        }
        if (MessageBox.Show("Show CPU temperature?" + Environment.NewLine + Environment.NewLine +
            "Windows doesn't let apps read the CPU's temperature sensor on its own, so CuteTool installs PawnIO: a small, signed, open-source driver (the one LibreHardwareMonitor uses). It's verified before it runs and can be removed any time from Settings > Apps.",
            "CUTETOOL - CPU temperature", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Thread th = new Thread(delegate()
        {
            string err = Ts.InstallPawnIo();
            ui.Post(delegate { if (err.Length > 0) MessageBox.Show(err, "CUTETOOL - CPU temperature", MessageBoxButtons.OK, MessageBoxIcon.Warning); else app.Notify("CPU temperature is on."); }, null);
        });
        th.IsBackground = true; th.Start();
    }

    // the standalone apps this replaces: stop and remove their autostart (their files stay; PawnIO stays installed)
    static bool rMedia, rSensors;
    static void Retire()
    {
        string startup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        try
        {
            if (S.MediaOn && !rMedia)
            {
                rMedia = true;
                string lnk = Path.Combine(startup, "PUPPYOS Media Bar.lnk");
                if (File.Exists(lnk)) { File.Delete(lnk); Log.W("tray: old media bar autostart removed"); }
                KillByCommandLine("PUPPYOS-MediaBar");
            }
            if (S.SensorsOn && !rSensors)
            {
                rSensors = true;
                string lnk = Path.Combine(startup, "TraySense.lnk");
                if (File.Exists(lnk)) { File.Delete(lnk); Log.W("tray: TraySense autostart removed"); }
                RemoveRun("TraySense");
                foreach (Process p in Process.GetProcessesByName("TraySense")) { try { p.Kill(); Log.W("tray: TraySense closed"); } catch { } p.Dispose(); }
                try { ProcessStartInfo si = new ProcessStartInfo("schtasks.exe", "/Delete /F /TN TraySense"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true; using (Process p = Process.Start(si)) p.WaitForExit(10000); } catch { }
            }
        }
        catch (Exception ex) { Log.W("tray: retire: " + ex.Message); }
    }
    static void RemoveRun(string match)
    {
        foreach (Microsoft.Win32.RegistryKey root in new Microsoft.Win32.RegistryKey[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            try
            {
                using (Microsoft.Win32.RegistryKey k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) continue;
                    foreach (string n in k.GetValueNames())
                        if (n.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0 || Convert.ToString(k.GetValue(n)).IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0)
                        { k.DeleteValue(n, false); Log.W("tray: autostart '" + n + "' removed"); }
                }
            }
            catch { }
    }
    static void KillByCommandLine(string part)
    {
        try
        {
            using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'powershell.exe' OR Name = 'wscript.exe'"))
                foreach (ManagementObject o in q.Get())
                {
                    string cl = Convert.ToString(o["CommandLine"]);
                    if (cl.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try { using (Process p = Process.GetProcessById(Convert.ToInt32(o["ProcessId"]))) p.Kill(); Log.W("tray: old media bar closed"); } catch { }
                }
        }
        catch { }
    }
}

// ---------------------------------------------------------------- Tray customization window
class TrayForm : PWindow
{
    readonly TraySettings s; Label pawn; VButton ip, st;
    readonly PSwitch[] sens = new PSwitch[Ts.N]; PSeg layout, position, showOn; VButton ml, mr, rp;
    public TrayForm() : base("Tray customization", "The media bar and the sensors (TraySense) on your taskbar. Changes apply right away.", 720, 678, true)
    {
        s = TrayHost.S ?? new TraySettings();
        // ---- left: media bar + sensors
        PCard cm = new PCard(this, "Media bar", 20, 84, 336, 112);
        if(TaskbarWidget.IsRustAnchor(TaskbarWidget.MediaAnchor()))cm.Hint=s.MediaOnWinRustTaskbar?"On WinRust":"Beside WinRust";
        Sw(cm, "Media bar (drag song title to move)", s.MediaOn, 14, 40, 308, delegate(bool v) { s.MediaOn = v; });
        Sw(cm, "Artist under the song", s.MediaArtist, 14, 72, 308, delegate(bool v) { s.MediaArtist = v; });

        PCard cs = new PCard(this, "Sensors", 20, 206, 336, 310); cs.Hint = "TraySense";
        PSwitch on = Sw(cs, "Show the sensors on the taskbar", s.SensorsOn, 14, 40, 308, delegate(bool v) { s.SensorsOn = v; });
        for (int i = 0; i < Ts.N; i++)
        {
            int m = i;
            PSwitch sw = new PSwitch(cs, Short(Ts.Names[m]), ((s.Mask >> m) & 1) != 0, i < 6 ? 14 : 172, 80 + (i % 6) * 28, 152);
            sw.Changed += delegate
            {
                int nm = sw.Checked ? s.Mask | (1 << m) : s.Mask & ~(1 << m);
                if (nm == 0) { sw.Force(true); return; }                      // at least one reading stays on
                s.Mask = nm;
                if (m == Ts.CPUW && sw.Checked && Ts.pioState != 1) TrayHost.CpuTempSetup();
                TrayHost.Changed();
            };
            sens[m] = sw;
        }
        Ui.Wrap(cs, "On the taskbar: hover a group for its graph, left-click opens Task Manager, right-click has the same options.", 14, 256, 308, 44, Theme.Muted, 8f);
        on.Changed += delegate { Enable(); };

        // ---- right: look + placement
        PCard cl = new PCard(this, "Look", 366, 84, 334, 218);
        Ui.Text(cl, "Show as", 14, 36, Theme.Muted, 8f, false);
        PSeg mode = Seg(cl, new string[] { "Big labels", "Tray icons" }, s.Mode, 54, delegate(int i) { s.Mode = i; });
        mode.Changed += delegate { Enable(); };
        Ui.Text(cl, "Layout", 14, 94, Theme.Muted, 8f, false);
        layout = Seg(cl, new string[] { "Auto", "One row", "Two rows" }, s.Layout, 112, delegate(int i) { s.Layout = i; });
        Ui.Text(cl, "Refresh", 14, 152, Theme.Muted, 8f, false);
        Ui.Text(cl, "Every 3 seconds, including games", 14, 176, Theme.Text, 9f, false);

        PCard cp = new PCard(this, "Placement", 366, 312, 334, 204);
        Ui.Text(cp, "Position", 14, 36, Theme.Muted, 8f, false);
        position = Seg(cp, new string[] { "Next to tray", "After apps", "Left side" }, s.Position, 54, delegate(int i) { s.Position = i; s.Shift = 0; });
        Ui.Text(cp, "Show on", 14, 94, Theme.Muted, 8f, false);
        showOn = Seg(cp, new string[] { "Main taskbar", "All taskbars", "Other screens" }, s.ShowOn, 112, delegate(int i) { s.ShowOn = i; });
        ml = Ui.Button(cp, "\u2190  Move", 14, 158, 98, 32, false, delegate { s.Shift -= 10; TrayHost.Changed(); });
        mr = Ui.Button(cp, "Move  \u2192", 118, 158, 98, 32, false, delegate { s.Shift += 10; TrayHost.Changed(); });
        rp = Ui.Button(cp, "Reset", 222, 158, 98, 32, false, delegate { s.Shift = 0; TrayHost.Changed(); });

        // ---- bottom: CPU sensor + speed test
        PCard cc = new PCard(this, "CPU sensor & speed test", 20, 526, 680, 86);
        pawn = Ui.Wrap(cc, "", 14, 36, 352, 40, Theme.Text, 8.5f);
        ip = Ui.Button(cc, "Turn on CPU temperature", 372, 38, 196, 34, true, delegate { TrayHost.CpuTempSetup(); });
        st = Ui.Button(cc, "Speed test", 576, 38, 90, 34, false, delegate { TrayHost.SpeedTest(); });

        Ui.Wrap(this, "Drag media title or Alt+drag; right-click to resize/reset. Readings pause in games.", 22, 634, 520, 20, Theme.Muted, 8f);
        Ui.Button(this, "Done", 588, 626, 112, 36, true, delegate { Close(); });
        Enable(); PawnText();
        System.Windows.Forms.Timer rt = new System.Windows.Forms.Timer(); rt.Interval = 2000; rt.Tick += delegate { PawnText(); }; rt.Start();
        FormClosed += delegate { rt.Dispose(); };
        Finish();
    }
    static string Short(string n) { return n == "Storage utilization" ? "Storage use" : n; }
    // tray icons only have the first readings; layout / position / screen are for the big labels
    void Enable()
    {
        bool big = s.Mode == 0;
        for (int i = 0; i < Ts.N; i++) sens[i].Enabled = s.SensorsOn && (big || i < Ts.TRAYN);
        foreach (Control c in new Control[] { layout, position, showOn, ml, mr, rp }) c.Enabled = s.SensorsOn && big;
    }
    void PawnText()
    {
        pawn.Text = Ts.pioState == 1 ? (Ts.Ok[Ts.CPUT] ? "CPU sensor working: " + ((int)(Ts.Val[Ts.CPUT] + 0.5)) + " \u00b0C" : "CPU sensor ready.") :
                    Ts.pioState == 2 ? "PawnIO isn't installed \u2013 CPU temperature uses Windows' thermal zone (often wrong)." :
                    Ts.pioState == 6 ? "This CPU isn't supported for the CPU sensor." : "CPU sensor not available (state " + Ts.pioState + ").";
        pawn.ForeColor = Ts.pioState == 1 ? Theme.Text : Theme.Muted;
        ip.Enabled = Ts.pioState != 1 && Ts.pioState != 6;
        st.Enabled = !Ts.StRunning;
    }
    PSwitch Sw(Control card, string text, bool v, int x, int y, int w, Action<bool> set)
    {
        PSwitch c = new PSwitch(card, text, v, x, y, w);
        c.Changed += delegate { set(c.Checked); TrayHost.Changed(); };
        return c;
    }
    PSeg Seg(Control card, string[] items, int sel, int y, Action<int> set)
    {
        PSeg c = new PSeg(card, items, sel, 14, y, 306);
        c.Changed += delegate { set(c.Selected); TrayHost.Changed(); };
        return c;
    }
}

// ---------------------------------------------------------------- tray app
// ---------------------------------------------------------------- thread optimizer
// While a game runs: the game gets High priority (through Windows' own IFEO PerfOptions, applied by
// Windows when the game starts; since 3.41.0 Thread boost also sets CPU sets / ideal processors on the
// game's threads through ordinary Windows scheduling calls - it never reads or writes the game's memory).
// v2 (3.31.0): background programs in your session that use CPU (plus known background
// apps) get the E-cores as a soft CPU set (a preference, not a hard affinity). Only while one is
// really busy is it also lowered (Below Normal CPU, low I/O, EcoQoS when it has no visible window);
// after ~16 s quiet it gets its priority back. Voice / music apps are only placed, never lowered.
// If the E-cores stay saturated, the set is widened to every core but core 0 (starvation guard).
// The moment you alt-tab to one of them it gets its normal settings back (focus hook, no delay);
// when it loses focus again it goes back to the E-cores. Everything is restored when the game closes.
// v3 (3.32.0): smart CPU reserving (a spill only lends idle P-cores - never core 0 or the game's two
// busiest), Windows' batch workers on the E-cores (E-core optimizer), DWM kept on the P-cores, and
// leftover Windows diagnostic ETW sessions stopped for the game.
// Never touched: Windows/system processes, audio, the shell, anti-cheat, overlays, recorders.
// Timer resolution, game time only. Same method as valleyofdoom's micro-adjust-benchmark
// (github.com/valleyofdoom/TimerResolution), written natively: request each resolution from
// 0.500 to 0.800 ms in 0.002 ms steps, measure how late Sleep(1) wakes up, keep the most precise.
// Needs GlobalTimerResolutionRequests=1 (CuteOS sets it) so the request counts for the game too.
static class TimerRes
{
    [DllImport("ntdll.dll")] static extern int NtSetTimerResolution(uint desired, bool set, out uint current);
    [DllImport("ntdll.dll")] static extern int NtQueryTimerResolution(out uint min, out uint max, out uint cur);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref PPT info, int size);
    [DllImport("kernel32.dll")] static extern void Sleep(uint ms);
    [StructLayout(LayoutKind.Sequential)] struct PPT { public uint Version, ControlMask, StateMask; }
    static uint held = 0;
    public static volatile int Progress = -1;                  // -1 = no test running
    public static readonly string Csv = Path.Combine(Config.Root, "timer-benchmark.csv");
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    public static string Ms(int units) { return (units / 10000.0).ToString("0.000", Inv); }

    // Windows 11 ignores timer requests from programs without a visible window (PUPPYTOOL lives in
    // the tray) unless they opt out - same as SetTimerResolution does
    static void NoIgnore() { PPT p = new PPT(); p.Version = 1; p.ControlMask = 4; p.StateMask = 0; SetProcessInformation(GetCurrentProcess(), 4, ref p, 12); }
    public static bool Apply(int units)
    {
        if (units <= 0) return false;
        NoIgnore(); uint cur;
        if (NtSetTimerResolution((uint)units, true, out cur) != 0) { Log.W("timer: request failed"); return false; }
        held = (uint)units; Log.W("timer: " + Ms(units) + " ms requested, now " + Ms((int)cur) + " ms"); return true;
    }
    public static void Release() { if (held == 0) return; uint cur; NtSetTimerResolution(held, false, out cur); held = 0; Log.W("timer: released (Windows default)"); }

    static void Measure(int samples, out double avg, out double sd)
    {
        double f = Stopwatch.Frequency; List<double> d = new List<double>();
        for (int i = 0; i <= samples; i++)
        {
            long a = Stopwatch.GetTimestamp(); Sleep(1); long b = Stopwatch.GetTimestamp();
            if (i > 0) d.Add((b - a) * 1000.0 / f - 1.0);           // first sample discarded
        }
        double s = 0; foreach (double x in d) s += x; avg = s / d.Count;
        double v = 0; foreach (double x in d) v += (x - avg) * (x - avg); sd = Math.Sqrt(v / (d.Count - 1));
    }
    // returns the best resolution in 100-ns units, 0 when nothing beats the 1 ms games already use,
    // -1 when abort() said stop (a game started)
    public static int Benchmark(Func<bool> abort)
    {
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        NoIgnore();
        uint mn, mx, cur; NtQueryTimerResolution(out mn, out mx, out cur);
        int lo = Math.Max(5000, (int)mx);
        List<int> steps = new List<int>(); steps.Add(10000); for (int u = lo; u <= 8000; u += 20) steps.Add(u);
        StringBuilder sb = new StringBuilder("RequestedMs,AvgDeltaMs,StdevMs,Score\r\n");
        double oneScore = double.MaxValue, bestScore = double.MaxValue; int best = 0;
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                if (abort()) { Log.W("timer: test stopped - a game started"); return -1; }
                Progress = i * 100 / steps.Count;
                uint got; NtSetTimerResolution((uint)steps[i], true, out got);
                Thread.Sleep(1000);                                  // settle, as the original script does
                double avg, sd; Measure(40, out avg, out sd);
                double score = avg + sd;                              // late AND jittery both count
                sb.AppendLine(string.Format(Inv, "{0:0.000},{1:0.0000},{2:0.0000},{3:0.0000}", steps[i] / 10000.0, avg, sd, score));
                if (steps[i] == 10000) oneScore = score; else if (score < bestScore) { bestScore = score; best = steps[i]; }
                NtSetTimerResolution((uint)steps[i], false, out got);
            }
        }
        finally { Progress = -1; try { File.WriteAllText(Csv, sb.ToString()); } catch { } }
        bool gain = best > 0 && bestScore < oneScore - 0.02;         // needs a real improvement over 1 ms
        Log.W(string.Format(Inv, "timer: test done - 1.000 ms score {0:0.000}, best {1:0.000} ms score {2:0.000} -> {3}", oneScore, best / 10000.0, bestScore, gain ? "use it" : "no gain, stays off"));
        return gain ? best : 0;
    }
}

// Core 0 isolation (part of Thread boost). Besides the per-process CPU-set rule on the game,
// core 0 is also reserved for the whole system, which works even where the game can't be reached
// (ReservedCpuSets): Windows schedules nothing there by default - games included - while
// interrupts that are explicitly pinned to it (your GPU, pinned by the CuteOS driver tool) still run there.
// Soft rule: a program that pins its own threads to core 0, or a full-CPU stress test, can still use it.
// Takes effect after a reboot. Only the core-0 bit is touched; other reserved cores are kept.
// ---------------------------------------------------------------- match diary
// Every match report is stamped with the settings that were active. After a few matches per
// combination you can see which one gave the best 1% lows and the lowest input latency.
static class Diary
{
    public static readonly string File_ = Path.Combine(Config.Root, "match-diary.csv");
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    public static void Add(string game, DateTime start, double minutes, double fps, double low1, double low01, int stutters, double inLat, double clickLat, string settings)
    {
        try
        {
            if (!File.Exists(File_)) File.WriteAllText(File_, "date,game,minutes,avgFps,low1,low01,stutters,inputLatencyMs,clickLatencyMs,settings\r\n");
            File.AppendAllText(File_, string.Format(Inv, "{0:yyyy-MM-dd HH:mm},{1},{2:0},{3:0},{4:0},{5:0},{6},{7},{8},\"{9}\"\r\n", start, game, minutes, fps, low1, low01, stutters,
                double.IsNaN(inLat) ? "" : inLat.ToString("0.0", Inv), double.IsNaN(clickLat) ? "" : clickLat.ToString("0.0", Inv), settings.Replace("\"", "'")));
        }
        catch { }
    }
    class Grp { public string Key; public int N; public double Fps, Low, Low01, Stutters, Lat; public int LatN; }
    // comparison of settings combinations for one game (or all games when game == null)
    public static string Summary(string game)
    {
        if (!File.Exists(File_)) return "";
        Dictionary<string, Grp> g = new Dictionary<string, Grp>();
        string[] lines = File.ReadAllLines(File_);
        for (int i = 1; i < lines.Length; i++)
        {
            string l = lines[i]; int q = l.IndexOf(",\""); if (q < 0) continue;
            string[] f = l.Substring(0, q).Split(','); string set = l.Substring(q + 2).TrimEnd('"');
            if (f.Length < 9 || (game != null && !string.Equals(f[1], game, StringComparison.OrdinalIgnoreCase))) continue;
            string key = (game == null ? f[1] + "  |  " : "") + set;
            Grp x; if (!g.TryGetValue(key, out x)) { x = new Grp(); x.Key = key; g[key] = x; }
            double fps, low, low01, stutters, lat;
            if (double.TryParse(f[3], System.Globalization.NumberStyles.Float, Inv, out fps)) x.Fps += fps;
            if (double.TryParse(f[4], System.Globalization.NumberStyles.Float, Inv, out low)) x.Low += low;
            if (f.Length > 5 && double.TryParse(f[5], System.Globalization.NumberStyles.Float, Inv, out low01)) x.Low01 += low01;
            if (f.Length > 6 && double.TryParse(f[6], System.Globalization.NumberStyles.Float, Inv, out stutters)) x.Stutters += stutters;
            if (double.TryParse(f[7], System.Globalization.NumberStyles.Float, Inv, out lat)) { x.Lat += lat; x.LatN++; }
            x.N++;
        }
        List<Grp> l2 = new List<Grp>(g.Values);
        if (l2.Count < 2) return "";
        l2.Sort(delegate(Grp a, Grp b)
        {
            double la = a.LatN > 0 ? a.Lat / a.LatN : 999, lb = b.LatN > 0 ? b.Lat / b.LatN : 999;
            if (Math.Abs(la - lb) > 0.5) return la.CompareTo(lb);
            return (b.Low / b.N).CompareTo(a.Low / a.N);
        });
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("Settings diary" + (game == null ? "" : " for " + game) + " (best first - lowest input latency, then best 1% low; 3+ matches each are worth trusting):");
        bool first = true;
        foreach (Grp x in l2)
        {
            sb.AppendLine(string.Format(Inv, "{0} {1,2} matches   {2,4:0} FPS   1% {3,4:0}   0.1% {4,4:0}   stutters {5,4:0.0}   input {6}   {7}", first ? "*" : " ", x.N, x.Fps / x.N, x.Low / x.N, x.Low01 / x.N, x.Stutters / x.N,
                x.LatN > 0 ? (x.Lat / x.LatN).ToString("0.0", Inv) + " ms" : "n/a", x.Key));
            first = false;
        }
        return sb.ToString();
    }
}

// ---------------------------------------------------------------- GitHub updates
// PUPPYTOOL (and Trinity) update themselves from their private GitHub repos (relicsoftorture/...).
// The repos are private, so a read-only GitHub token is needed - saved encrypted for this Windows
// user (DPAPI) in C:\ProgramData\PUPPYOS\github-token.bin, never in plain text.
// The updater installs only a published stable release archive, not a source checkout.
// The version, asset name, size and digest are validated before the elevated installer starts.
class GhApp
{
    public string Repo, Name, RepoVersion, Installer, VersionFile;
    public GhApp(string repo, string name, string repoVersion, string installer, string versionFile) { Repo = repo; Name = name; RepoVersion = repoVersion; Installer = installer; VersionFile = versionFile; }
}
sealed class GhRelease
{
    public Version Version;
    public string Notes, AssetId, Digest;
    public long Size;
}
static class GitHub
{
    public const string Owner = "relicsoftorture";
    static readonly string TokenFile = Path.Combine(Config.Root, "github-token.bin");
    public static readonly GhApp[] Apps = {
        new GhApp("cutetool", "CuteTool", "PUPPYTOOL/version.txt", @"PUPPYTOOL\Install-PUPPYTOOL.ps1", Path.Combine(Config.Root, @"PUPPYTOOL\version.txt")) };
    // PUPPYTRINITY (relicsoftorture/trinity) ships a prebuilt zip instead - see class Trinity
    public static volatile string Status = "";
    public static bool HasToken { get { return !string.IsNullOrEmpty(Token()); } }
    public static void SaveToken(string t)
    {
        byte[] enc = System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(t.Trim()), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Config.Root);
        string tmp = TokenFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(tmp, enc);
            if (File.Exists(TokenFile)) File.Replace(tmp, TokenFile, null); else File.Move(tmp, TokenFile);
        } finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    static string Token()
    {
        try { return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }
    static HttpWebResponse Get(string url, string accept, bool auth, bool redirect)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "CuteTool"; r.Accept = accept; r.Timeout = 30000; r.ReadWriteTimeout = 30000; r.AllowAutoRedirect = redirect;
        if (auth) { string t = Token(); if (t == null) throw new Exception("no GitHub token saved"); r.Headers["Authorization"] = "Bearer " + t; r.Headers["X-GitHub-Api-Version"] = "2022-11-28"; }
        try { return (HttpWebResponse)r.GetResponse(); }
        catch (WebException ex) { if (ex.Response != null && !redirect && (int)((HttpWebResponse)ex.Response).StatusCode / 100 == 3) return (HttpWebResponse)ex.Response; throw; }
    }
    // Validate access to every private repository used by the updater.
    // Previously this checked only PuppyTool, allowing a token that could not
    // read the private Trinity repo to appear valid and silently miss its build.
    static string TestRepo(string repo)
    {
        try
        {
            using (HttpWebResponse r = Get("https://api.github.com/repos/" + Owner + "/" + repo, "application/vnd.github+json", true, true)) return "";
        }
        catch (WebException ex)
        {
            HttpWebResponse h = ex.Response as HttpWebResponse;
            if (h != null && (int)h.StatusCode == 401) return "GitHub says the token is wrong or expired.";
            if (h != null && (int)h.StatusCode == 404) return "The token cannot access relicsoftorture/" + repo + ". Edit the fine-grained token and grant it access to this repository.";
            if (h != null && (int)h.StatusCode == 403) return "GitHub denied access to relicsoftorture/" + repo + ". Check token repository selection and the required Contents permission.";
            return ex.Message;
        }
        catch (Exception ex) { return ex.Message; }
    }
    static string TestContent(string repo, string path)
    {
        try
        {
            string url = "https://api.github.com/repos/" + Owner + "/" + repo + "/contents/" + path + "?ref=main";
            using (HttpWebResponse r = Get(url, "application/vnd.github+json", true, true)) return "";
        }
        catch (WebException ex)
        {
            HttpWebResponse h = ex.Response as HttpWebResponse;
            if (h != null && (int)h.StatusCode == 404)
                return "The token can see relicsoftorture/" + repo + " but cannot read " + path + ". Select this repository in your fine-grained token and grant Contents: Read-only.";
            if (h != null && (int)h.StatusCode == 403)
                return "GitHub denied access to " + repo + "/" + path + ". Grant Contents: Read-only to this repository.";
            return ex.Message;
        }
        catch (Exception ex) { return ex.Message; }
    }
    public static string Test()
    {
        // Only the CuteTool release matters for CuteTool updates. Trinity access is independent.
        string err = TestRepo("cutetool");
        if (err.Length > 0) return err;
        try { LatestRelease(Apps[0]); return ""; }
        catch (Exception ex) { return ex.Message; }
    }
    public static Version Ver(string s) { Version v; s = (s ?? "").Trim().TrimStart('v', 'V'); return Version.TryParse(s, out v) ? v : new Version(0, 0); }
    public static Version Installed(GhApp a) { try { return Ver(File.ReadAllText(a.VersionFile)); } catch { return new Version(0, 0); } }
    static string Text(string url, string accept)
    {
        using (HttpWebResponse r = Get(url, accept, true, true)) using (StreamReader sr = new StreamReader(r.GetResponseStream())) return sr.ReadToEnd();
    }
    public static GhRelease ParseRelease(string json)
    {
        Dictionary<string, object> d = J(json);
        Version ver = Ver(Sv(d, "tag_name"));
        if (ver <= new Version(0, 0) || Convert.ToBoolean(d["draft"]) || Convert.ToBoolean(d["prerelease"]))
            throw new InvalidDataException("No stable CuteTool release is available.");
        string name = "puppytool-" + ver + ".zip";
        object[] assets = d["assets"] as object[];
        if (assets != null) foreach (object o in assets)
        {
            if (!string.Equals(Sv(o,"name"), name, StringComparison.OrdinalIgnoreCase) || Sv(o,"state") != "uploaded") continue;
            long id, size;
            string digest = Sv(o,"digest");
            if (!long.TryParse(Sv(o,"id"), out id) || id <= 0 || !long.TryParse(Sv(o,"size"),out size) || size <= 0)
                throw new InvalidDataException("Release asset metadata is incomplete.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(digest, "^sha256:[0-9a-fA-F]{64}$"))
                throw new InvalidDataException("The published release has no valid SHA-256 digest.");
            return new GhRelease { Version=ver, Notes=Sv(d,"body"), AssetId=id.ToString(System.Globalization.CultureInfo.InvariantCulture), Size=size, Digest=digest.Substring(7) };
        }
        throw new InvalidDataException("Release v" + ver + " is not packaged yet. Try again later.");
    }
    public static GhRelease LatestRelease(GhApp a)
    {
        string api = "https://api.github.com/repos/" + Owner + "/" + a.Repo;
        try { return ParseRelease(Text(api + "/releases/latest", "application/vnd.github+json")); }
        catch (WebException ex)
        {
            using (HttpWebResponse h = ex.Response as HttpWebResponse)
            {
                if (h != null && (int)h.StatusCode == 401) throw new Exception("GitHub token expired or invalid. Save a new token.");
                if (h != null && (int)h.StatusCode == 404) throw new Exception("CuteTool release unavailable. Grant the saved token Contents: Read-only access to relicsoftorture/cutetool.");
                if (h != null && (int)h.StatusCode == 403) throw new Exception("GitHub denied or rate-limited the update request. Check token permissions or retry later.");
            }
            throw;
        }
    }
    public static void VerifyArchive(string zip, GhRelease release)
    {
        if (new FileInfo(zip).Length != release.Size) throw new InvalidDataException("Release download size mismatch.");
        using (var h = System.Security.Cryptography.SHA256.Create()) using (var f = File.OpenRead(zip))
        {
            string digest = BitConverter.ToString(h.ComputeHash(f)).Replace("-", "");
            if (!string.Equals(digest, release.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Release SHA-256 mismatch; nothing was installed.");
        }
    }
    public static string FetchRelease(GhApp a, GhRelease release)
    {
        string dir = Path.Combine(Path.GetTempPath(), "cutetool-update-" + Guid.NewGuid().ToString("N"));
        string zip = dir + ".zip";
        string url = "https://api.github.com/repos/" + Owner + "/" + a.Repo + "/releases/assets/" + release.AssetId;
        try
        {
            using (HttpWebResponse r = Get(url, "application/octet-stream", true, false))
            {
                if ((int)r.StatusCode / 100 == 3) url = r.Headers["Location"];
                else { Save(r, zip); url = null; }
            }
            if (url != null)
            {
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https")
                    throw new InvalidDataException("Unsafe asset download redirect.");
                // Do not forward the private GitHub token to the signed CDN URL.
                using (HttpWebResponse r = Get(url, "*/*", false, true)) Save(r, zip);
            }
            VerifyArchive(zip, release);
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, dir);
            string bad = VerifyStaged(dir, a, release.Version);
            if (bad.Length > 0) throw new InvalidDataException("Downloaded update rejected: " + bad);
            foreach (string f in new string[] { "cuteshell.exe", "cuteshell_tap.dll", "Look/CuteTool.ico", "PUPPYTOOL-Common.ps1", "PUPPYTOOL.manifest" })
            {
                string path = Path.Combine(dir, "PUPPYTOOL", f);
                if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new InvalidDataException("Release missing " + f);
            }
            return dir;
        }
        catch { try { if (Directory.Exists(dir)) Directory.Delete(dir,true); } catch { } throw; }
        finally { try { File.Delete(zip); } catch { } }
    }
    // the staged copy must be the version that was checked and contain the installer and every source it compiles
    public static string VerifyStaged(string root, GhApp a, Version ver)
    {
        string vf = Path.Combine(root, a.RepoVersion.Replace('/', '\\'));
        if (!File.Exists(vf)) return a.RepoVersion + " missing";
        Version got = Ver(File.ReadAllText(vf));
        if (got != ver) return "it contains version " + got + ", expected " + ver;
        string inst = Path.Combine(root, a.Installer);
        if (!File.Exists(inst)) return a.Installer + " missing";
        string text = File.ReadAllText(inst);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "'(PUPPYTOOL[A-Za-z-]*\\.cs)'"))
        {
            string f = Path.Combine(Path.GetDirectoryName(inst), m.Groups[1].Value);
            if (!File.Exists(f) || new FileInfo(f).Length == 0) return m.Groups[1].Value + " missing or empty";
        }
        return "";
    }
    // CuteShell binaries are built by CI into the release zip only - the source zipball the updater
    // fetches does not contain them. Downloads release v<ver>, copies them into dest. Returns null on success.
    public static readonly string[] RustFiles = { "cuteshell.exe", "cuteshell_tap.dll" };
    public static string FetchRust(string ver, string dest)
    {
        string api = "https://api.github.com/repos/" + Owner + "/cutetool";
        Dictionary<string, object> rel;
        try { rel = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(Text(api + "/releases/tags/v" + ver, "application/vnd.github+json")); }
        catch (WebException) { return "release v" + ver + " is not published yet"; }
        string id = null;
        foreach (object o in (object[])rel["assets"])
        {
            Dictionary<string, object> a = (Dictionary<string, object>)o;
            if (Convert.ToString(a["name"]).EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { id = Convert.ToString(a["id"]); break; }
        }
        if (id == null) return "release v" + ver + " has no zip yet";
        string zip = Path.Combine(Path.GetTempPath(), "cutetool-rust-" + ver + ".zip");
        string url = api + "/releases/assets/" + id;
        using (HttpWebResponse r = Get(url, "application/octet-stream", true, false))
        {
            if ((int)r.StatusCode / 100 == 3) url = r.Headers["Location"];
            else { Save(r, zip); url = null; }
        }
        if (url != null) using (HttpWebResponse r2 = Get(url, "*/*", false, true)) Save(r2, zip);
        try
        {
            using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                foreach (string f in RustFiles) if (za.GetEntry("PUPPYTOOL/" + f) == null) return "release zip has no " + f;
                foreach (Process p in Process.GetProcessesByName("cuteshell")) try { p.Kill(); p.WaitForExit(3000); } catch { }
                foreach (string f in RustFiles)
                {
                    string tmp = Path.Combine(dest, f + ".new");
                    using (Stream s = za.GetEntry("PUPPYTOOL/" + f).Open()) using (FileStream o = File.Create(tmp)) s.CopyTo(o);
                    File.Copy(tmp, Path.Combine(dest, f), true); File.Delete(tmp);
                }
            }
            File.WriteAllText(Path.Combine(dest, "rust-version.txt"), ver);
            return null;
        }
        finally { try { File.Delete(zip); } catch { } }
    }
    // one file from main (contents API, raw); big files answer with a redirect that must not get the token
    public static string RawText(string repo, string path)
    {
        string url = "https://api.github.com/repos/" + Owner + "/" + repo + "/contents/" + path + "?ref=main";
        try { return Text(url, "application/vnd.github.raw"); }
        catch (WebException ex)
        {
            HttpWebResponse h = ex.Response as HttpWebResponse;
            if (h != null && (int)h.StatusCode == 404)
                throw new Exception("GitHub returned 404 for " + repo + "/" + path + ". The saved token must include this private repository with Contents: Read-only access.", ex);
            throw;
        }
    }
    public static void RawFile(string repo, string path, string file)
    {
        string url = "https://api.github.com/repos/" + Owner + "/" + repo + "/contents/" + path + "?ref=main";
        try
        {
            using (HttpWebResponse r = Get(url, "application/vnd.github.raw", true, false))
            {
                if ((int)r.StatusCode / 100 != 3) { Save(r, file); return; }
                url = r.Headers["Location"];
            }
            using (HttpWebResponse r2 = Get(url, "*/*", false, true)) Save(r2, file);
        }
        catch (WebException ex)
        {
            HttpWebResponse h = ex.Response as HttpWebResponse;
            if (h != null && (int)h.StatusCode == 404)
                throw new Exception("GitHub returned 404 for " + repo + "/" + path + ". Confirm the saved token has Contents: Read-only access to this private repository.", ex);
            throw;
        }
    }
    // --- write side (power plan editor): a single commit on main via the Git Data API
    static string Req(string method, string url, string body)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.Method = method; r.UserAgent = "CuteTool"; r.Accept = "application/vnd.github+json"; r.Timeout = 60000;
        string t = Token(); if (t == null) throw new Exception("no GitHub token saved");
        r.Headers["Authorization"] = "Bearer " + t; r.Headers["X-GitHub-Api-Version"] = "2022-11-28";
        if (body != null) { r.ContentType = "application/json"; byte[] b = Encoding.UTF8.GetBytes(body); r.ContentLength = b.Length; using (Stream st = r.GetRequestStream()) st.Write(b, 0, b.Length); }
        using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) using (StreamReader sr = new StreamReader(resp.GetResponseStream())) return sr.ReadToEnd();
    }
    static Dictionary<string, object> J(string s) { return (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(s); }
    static string Sv(object o, params string[] keys) { foreach (string k in keys) { Dictionary<string, object> d = o as Dictionary<string, object>; if (d == null || !d.ContainsKey(k)) return ""; o = d[k]; } return Convert.ToString(o); }
    // commits several files in one commit on main; "" = ok, else a plain-words error
    public static string Commit(string repo, string[] paths, byte[][] blobs, string message)
    {
        try
        {
            System.Web.Script.Serialization.JavaScriptSerializer js = new System.Web.Script.Serialization.JavaScriptSerializer(); js.MaxJsonLength = 64 * 1024 * 1024;
            string api = "https://api.github.com/repos/" + Owner + "/" + repo;
            string headSha = Sv(J(Req("GET", api + "/git/ref/heads/main", null)), "object", "sha");
            if (headSha.Length == 0) return "GitHub: couldn't read the main branch.";
            string baseTree = Sv(J(Req("GET", api + "/git/commits/" + headSha, null)), "tree", "sha");
            List<object> tree = new List<object>();
            for (int i = 0; i < paths.Length; i++)
            {
                Dictionary<string, object> bb = new Dictionary<string, object>(); bb["content"] = Convert.ToBase64String(blobs[i]); bb["encoding"] = "base64";
                string blobSha = Sv(J(Req("POST", api + "/git/blobs", js.Serialize(bb))), "sha");
                Dictionary<string, object> te = new Dictionary<string, object>(); te["path"] = paths[i]; te["mode"] = "100644"; te["type"] = "blob"; te["sha"] = blobSha;
                tree.Add(te);
            }
            Dictionary<string, object> tb = new Dictionary<string, object>(); tb["base_tree"] = baseTree; tb["tree"] = tree;
            string newTree = Sv(J(Req("POST", api + "/git/trees", js.Serialize(tb))), "sha");
            Dictionary<string, object> cb = new Dictionary<string, object>(); cb["message"] = message; cb["tree"] = newTree; cb["parents"] = new object[] { headSha };
            string newCommit = Sv(J(Req("POST", api + "/git/commits", js.Serialize(cb))), "sha");
            if (newCommit.Length == 0) return "GitHub: commit failed.";
            Dictionary<string, object> pb = new Dictionary<string, object>(); pb["sha"] = newCommit;
            Req("PATCH", api + "/git/refs/heads/main", js.Serialize(pb));
            return "";
        }
        catch (WebException ex)
        {
            try { using (StreamReader sr = new StreamReader(ex.Response.GetResponseStream())) return "GitHub: " + Sv(J(sr.ReadToEnd()), "message"); } catch { return "GitHub: " + ex.Message; }
        }
        catch (Exception ex) { return ex.Message; }
    }
    static void Save(HttpWebResponse r, string file)
    {
        long n;
        using (Stream i = r.GetResponseStream()) using (FileStream o = File.Create(file)) { i.CopyTo(o); n = o.Length; }
        if (r.ContentLength > 0 && n != r.ContentLength) throw new Exception("download interrupted (" + n + " of " + r.ContentLength + " bytes)");
    }
}

// ---------------------------------------------------------------- PUPPYTRINITY (art finder)
// relicsoftorture/trinity keeps the Windows build in download/PUPPYTRINITY.zip and the exe's SHA-256 in
// download/SHA256.txt. A different hash than the installed exe = update. Installed per user in
// %LOCALAPPDATA%\Programs\PUPPYTRINITY (its data folder "PUPPYTRINITY" sits next to the exe and is never
// touched), only replaced while it isn't running, and started un-elevated through Explorer.
static class Trinity
{
    public static readonly string DefaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\PUPPYTRINITY");
    public static string Exe(Config c) { return Path.Combine(c.TrinityDir.Length > 0 ? c.TrinityDir : DefaultDir, "PUPPYTRINITY.exe"); }
    public static bool Running() { return Process.GetProcessesByName("PUPPYTRINITY").Length > 0; }
    // a copy already running from somewhere else (e.g. D:\PUPPYTRINITY) becomes the one that is updated
    public static void Adopt(Config c)
    {
        if (File.Exists(Exe(c))) return;
        foreach (Process p in Process.GetProcessesByName("PUPPYTRINITY"))
        {
            try { c.TrinityDir = Path.GetDirectoryName(p.MainModule.FileName); c.Save(); Log.W("PUPPYTRINITY: using " + c.TrinityDir); return; }
            catch { }
        }
    }
    static string Hash(string file)
    {
        using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
        using (FileStream f = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
    // "" = up to date or updated (changed tells which), otherwise why it waits
    public static string Update(Config c, bool gameRunning, out bool changed)
    {
        changed = false;
        string[] parts = GitHub.RawText("trinity", "download/SHA256.txt").Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string want = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        if (want.Length != 64) throw new Exception("download/SHA256.txt has no checksum");
        string exe = Exe(c);
        if (File.Exists(exe) && Hash(exe) == want) return "";
        if (gameRunning) return "waits until your game closes";
        if (Running()) return "waits until you close PUPPYTRINITY";
        string tag = want.Substring(0, 12);
        string zip = Path.Combine(Path.GetTempPath(), "PUPPYTRINITY-" + tag + ".zip");
        string tmp = Path.Combine(Path.GetTempPath(), "PUPPYTRINITY-" + tag);
        GitHub.RawFile("trinity", "download/PUPPYTRINITY.zip", zip);
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);
        File.Delete(zip);
        try
        {
            string[] found = Directory.GetFiles(tmp, "PUPPYTRINITY.exe", SearchOption.AllDirectories);
            if (found.Length == 0) throw new Exception("PUPPYTRINITY.exe is not in the zip");
            if (Hash(found[0]) != want) throw new Exception("checksum doesn't match SHA256.txt - not installed (retried at the next check)");
            Directory.CreateDirectory(Path.GetDirectoryName(exe));
            if (File.Exists(exe)) File.Copy(exe, Path.Combine(Path.GetDirectoryName(exe), "PUPPYTRINITY.prev.exe"), true);
            File.Copy(found[0], exe, true);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
        Shortcut(exe);
        changed = true;
        Log.W("PUPPYTRINITY updated (" + tag + ") in " + Path.GetDirectoryName(exe));
        return "";
    }
    // Start menu > PUPPYTRINITY
    static void Shortcut(string exe)
    {
        try
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PUPPYTRINITY.lnk");
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object l = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            Type lt = l.GetType();
            lt.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { exe });
            lt.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { Path.GetDirectoryName(exe) });
            lt.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, l, new object[] { "PUPPYTRINITY - art finder" });
            lt.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, l, null);
        }
        catch (Exception ex) { Log.W("PUPPYTRINITY shortcut: " + ex.Message); }
    }
    // PUPPYTOOL runs elevated; Explorer starts it with the normal (un-elevated) rights instead
    public static void Launch(Config c)
    {
        string exe = Exe(c);
        if (!File.Exists(exe)) throw new FileNotFoundException("PUPPYTRINITY.exe was not found", exe);
        string dir = Path.GetDirectoryName(exe);

        // A running Trinity server survives closing its browser tab. Reopen its
        // actual local URL instead of treating the background process as visible.
        if (Running())
        {
            string marker = Path.Combine(dir, "PUPPYTRINITY", "active_url.txt");
            string url = "";
            try { if (File.Exists(marker)) url = File.ReadAllText(marker).Trim(); }
            catch (Exception ex) { Log.W("PUPPYTRINITY active URL read: " + ex.Message); }
            if (!url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
                url = "http://127.0.0.1:7870";
            Log.W("PUPPYTRINITY already running; reopening " + url);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return;
        }

        Log.W("PUPPYTRINITY launch requested: " + exe);
        // PuppyTool normally runs elevated. Ask desktop Explorer to launch Trinity
        // with the user's normal desktop token.
        try
        {
            ProcessStartInfo shell = new ProcessStartInfo();
            shell.FileName = "explorer.exe";
            shell.Arguments = "\"" + exe + "\"";
            shell.UseShellExecute = true;
            Process.Start(shell);
        }
        catch (Exception ex)
        {
            Log.W("PUPPYTRINITY Explorer launch failed: " + ex.Message);
            // Last-resort fallback. This may inherit PuppyTool's elevation.
            ProcessStartInfo direct = new ProcessStartInfo(exe);
            direct.WorkingDirectory = dir;
            direct.UseShellExecute = true;
            Process.Start(direct);
        }

        DateTime until = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < until)
        {
            if (Running())
            {
                Log.W("PUPPYTRINITY process detected after launch.");
                return;
            }
            System.Threading.Thread.Sleep(150);
        }

        Log.W("PUPPYTRINITY did not appear after Explorer launch; retrying directly.");
        ProcessStartInfo retry = new ProcessStartInfo(exe);
        retry.WorkingDirectory = dir;
        retry.UseShellExecute = true;
        Process.Start(retry);
    }
}

sealed class UpdatesPanel : Panel
{
    PInput tok; Label st, installed; readonly TrayApp app;
    VButton save, check;
    public UpdatesPanel(TrayApp a)
    {
        app = a;
        BackColor=Theme.Bg; ForeColor=Theme.Text; Font=Ui.Reg(9f);
        AutoScroll=true;
        Panel body=new Panel{BackColor=Theme.Bg,Size=new Size(640,398)};
        Controls.Add(body);
        PCard access = new PCard(body, "UPDATE ACCESS", 20, 12, 600, 174);
        Ui.Wrap(access, "Use a GitHub fine-grained token with Contents: Read-only for relicsoftorture/cutetool. Trinity and power-plan publishing use their own repository permissions. Your token is encrypted for this Windows account.", 16, 36, 566, 58, Theme.Muted, 8.5f);
        Ui.Text(access, "GitHub token", 16, 97, Theme.Text, 8.5f, true);
        tok = new PInput(access, "", 16, 118, 566, 38, false); tok.Box.UseSystemPasswordChar = true;
        PCard update = new PCard(body, "RELEASE STATUS", 20, 198, 600, 122);
        installed = Ui.Text(update, "Installed: " + GitHub.Installed(GitHub.Apps[0]), 16, 32, Theme.Text, 9.5f, true);
        st = Ui.Wrap(update, "", 16, 55, 566, 59, Theme.Muted, 9f);
        Ui.Button(body, "Token settings", 20, 337, 130, 40, false, delegate { if (app != null) app.OpenUrl("https://github.com/settings/personal-access-tokens"); });
        save = Ui.Button(body, "Save token", 158, 337, 116, 40, false, delegate
        {
            if (tok.Text.Trim().Length < 20) { GitHub.Status = "Enter a valid GitHub token."; RefreshStatus(); return; }
            try { GitHub.SaveToken(tok.Text); tok.Text = ""; GitHub.Status = "Token saved. Checking CuteTool release..."; if (app != null) app.CheckUpdates(true); }
            catch (Exception ex) { GitHub.Status = "Could not save token: " + ex.Message; }
            RefreshStatus();
        });
        check = Ui.Button(body, "Check & update", 282, 337, 148, 40, true, delegate { if (app != null) app.CheckUpdates(true); RefreshStatus(); });
        Ui.Button(body, "View releases", 438, 337, 182, 40, false, delegate { if (app != null) app.OpenUrl("https://github.com/relicsoftorture/cutetool/releases"); });
        System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer();
        statusTimer.Interval = 400;
        statusTimer.Tick += delegate { RefreshStatus(); };
        statusTimer.Start();
        Disposed += delegate { statusTimer.Stop(); statusTimer.Dispose(); };
        RefreshStatus();
        if(Shell.K>1.01f)body.Scale(new SizeF(Shell.K,Shell.K));
        Action position=delegate{
            body.Left=Math.Max(0,(ClientSize.Width-body.Width)/2)+AutoScrollPosition.X;
        };
        Resize+=delegate{position();};position();
    }
    void RefreshStatus()
    {
        bool busy = app != null && app.UpdateBusy;
        save.Enabled = !busy; check.Enabled = !busy;
        check.Text = busy ? "Updating..." : "Check & update";
        string status = GitHub.Status;
        if (string.IsNullOrEmpty(status))
        {
            try { status = File.ReadAllText(Path.Combine(Config.Root, "update-result.txt")).Trim(); } catch { }
            if (string.IsNullOrEmpty(status)) status = GitHub.HasToken ? "Token saved. Check for the latest stable release." : "No usable token saved. Enter your GitHub token above.";
        }
        if (st.Text != status) st.Text = status;
    }
}
static class Core0
{
    const string Key = @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemCpuSetInformation(IntPtr info, uint len, out uint ret, IntPtr proc, uint flags);
    static ulong Mask()
    {
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key))
            {
                byte[] b = k == null ? null : k.GetValue("ReservedCpuSets") as byte[];
                if (b == null || b.Length == 0) return 0;
                byte[] p = new byte[8]; Array.Copy(b, p, Math.Min(8, b.Length)); return BitConverter.ToUInt64(p, 0);
            }
        }
        catch { return 0; }
    }
    public static bool Set { get { return (Mask() & 1UL) != 0; } }
    // true = changed (reboot needed)
    public static bool Apply(bool on)
    {
        ulong m = Mask(), n = on ? (m | 1UL) : (m & ~1UL);
        if (n == m) return false;
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(Key))
            {
                if (n == 0) k.DeleteValue("ReservedCpuSets", false);
                else k.SetValue("ReservedCpuSets", BitConverter.GetBytes(n), Microsoft.Win32.RegistryValueKind.Binary);
            }
            Log.W("core 0 isolation " + (on ? "set" : "removed") + " (ReservedCpuSets) - active after a reboot");
            return true;
        }
        catch (Exception ex) { Log.W("core 0 isolation: " + ex.Message); return false; }
    }
    // is core 0 reserved right now (this boot)?
    public static bool Active()
    {
        uint len; GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
        if (len == 0) return false;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return false;
            int off = 0;
            while (off < len)
            {
                int size = Marshal.ReadInt32(buf, off); if (size <= 0) break;
                if (Marshal.ReadInt32(buf, off + 4) == 0 && Marshal.ReadByte(buf, off + 14) == 0) return (Marshal.ReadByte(buf, off + 19) & 0x08) != 0;   // RealTime = reserved
                off += size;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return false;
    }
    // core 0 load while a game runs - logged when it ends, so you can see it really stayed free
    static PerformanceCounter pc; static double sum; static float peak; static int n;
    public static void ResetLoad()
    {
        sum = 0; peak = 0; n = 0;
        try { if (pc == null) { pc = new PerformanceCounter("Processor", "% Processor Time", "0", true); } pc.NextValue(); } catch { pc = null; }
    }
    public static void Sample() { if (pc == null) return; try { float v = pc.NextValue(); sum += v; n++; if (v > peak) peak = v; } catch { } }
    public static string LoadText() { return n == 0 ? "" : string.Format(System.Globalization.CultureInfo.InvariantCulture, "core 0 load during the game: average {0:0}%, peak {1:0}% ({2})", sum / n, peak, Active() ? "core 0 reserved" : "core 0 NOT reserved"); }
}

static class Booster
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemCpuSetInformation(IntPtr info, uint len, out uint ret, IntPtr proc, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessAffinityMask(IntPtr h, out UIntPtr process, out UIntPtr system);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessDefaultCpuSets(IntPtr h, uint[] ids, uint count);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessDefaultCpuSets(IntPtr h, uint[] ids, uint count, out uint required);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetPriorityClass(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool SetPriorityClass(IntPtr h, uint c);
    [DllImport("ntdll.dll")] static extern int NtSetInformationProcess(IntPtr h, int cls, ref int info, int len);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, out int info, int len, out int ret);
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref PPTS info, int size);
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr h, int cls, ref PPTS info, int size);
    [StructLayout(LayoutKind.Sequential)] struct PPTS { public uint Version, ControlMask, StateMask; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct PE32
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PE32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PE32 e);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
    [DllImport("dwmapi.dll", PreserveSig = true)] static extern int DwmEnableMMCSS(bool enable);

    class PInfo { public int Parent; public string Name; }
    // pid -> parent pid + exe name (lowercase, no .exe), one cheap kernel snapshot
    static Dictionary<int, PInfo> Snapshot()
    {
        Dictionary<int, PInfo> d = new Dictionary<int, PInfo>();
        IntPtr sn = CreateToolhelp32Snapshot(2, 0);
        if (sn == IntPtr.Zero || sn == new IntPtr(-1)) return d;
        try
        {
            PE32 e = new PE32(); e.dwSize = (uint)Marshal.SizeOf(typeof(PE32));
            if (Process32FirstW(sn, ref e))
                do
                {
                    string n = (e.szExeFile ?? "").ToLowerInvariant(); if (n.EndsWith(".exe")) n = n.Substring(0, n.Length - 4);
                    PInfo pi = new PInfo(); pi.Parent = (int)e.th32ParentProcessID; pi.Name = n; d[(int)e.th32ProcessID] = pi;
                } while (Process32NextW(sn, ref e));
        }
        finally { CloseHandle(sn); }
        return d;
    }
    // Is pid part of the app you're looking at? Same exe (Discord/Chrome/Spotify run many copies of
    // themselves) or a child / grandchild of it (steamwebhelper under steam, EpicWebHelper under the
    // Epic launcher, RiotClientUxRender, WebView2 windows) - those processes draw the app's window,
    // so they must get their speed back together, or the window you alt-tab to stutters.
    static bool Family(int pid, int fgPid, string fgName, Dictionary<int, PInfo> snap)
    {
        if (pid == fgPid) return true;
        PInfo pi; if (!snap.TryGetValue(pid, out pi)) return false;
        if (fgName.Length > 0 && pi.Name == fgName) return true;
        int cur = pid;
        for (int i = 0; i < 4; i++)
        {
            if (!snap.TryGetValue(cur, out pi) || pi.Parent == 0 || pi.Parent == cur) return false;
            cur = pi.Parent; if (cur == fgPid) return true;
            PInfo pp; if (snap.TryGetValue(cur, out pp) && fgName.Length > 0 && pp.Name == fgName) return true;
        }
        return false;
    }
    // processes with a window you can actually see (not minimized / hidden / on another virtual desktop)
    static HashSet<int> VisiblePids()
    {
        HashSet<int> v = new HashSet<int>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (IsWindowVisible(h) && !IsIconic(h))
            {
                int cloaked; if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint pid; GetWindowThreadProcessId(h, out pid); v.Add((int)pid);
            }
            return true;
        }, IntPtr.Zero);
        return v;
    }
    static int Fg() { return GameDetect.ForegroundPid(); }

    const uint BELOW_NORMAL = 0x4000, NORMAL = 0x20, ABOVE_NORMAL = 0x8000;
    // Normal and Above Normal are lowered (Chromium apps - Discord, Spotify, browsers - raise some of
    // their own helpers to Above Normal). High / Realtime are left alone: those are set on purpose.
    static bool Lowerable(uint pc) { return pc == NORMAL || pc == ABOVE_NORMAL; }
    // 3.31.0 (rebuilt from the scheduling guide): two tiers.
    //  Placed  - the soft CPU set (E-cores) for every background app: a preference, not a hard affinity,
    //            so the scheduler keeps its freedom and nothing is forced.
    //  Demoted - priority / I/O / EcoQoS only while the app really wants CPU. A waiting thread does not
    //            compete with the game, and lowering an idle app only risks priority inversion (the game
    //            or the audio engine waiting on a lock that app holds) for no gain.
    class Saved { public string Name; public DateTime StartUtc; public bool IdentityKnown; public uint Prio; public int Io; public bool IoCaptured; public PPTS OriginalEco; public bool EcoCaptured; public uint[] OriginalCpuSets, AppliedCpuSets; public bool CpuSetsCaptured; public bool Restrained; public bool Demoted; public bool Eco; public bool Denied; public int IdleTicks; public int BusyTicks; public bool Wide; public int Ver; public bool Sys; }
    // game threads: see PUPPYTOOL-Sched.cs (Director). One per game session.
    static Director director; static CorePressure pressure = new CorePressure(); static readonly Core0Rule core0Rule = new Core0Rule();
    static DateTime lastDirectorUtc = DateTime.MinValue; static PerformanceCounter limitPc; static bool throttled; static DateTime limitUtc = DateTime.MinValue;
    static readonly List<string> irqText = new List<string>(); static double tickCostMs; static int ticks; static string hintsOffWhy = "";
    // set by the tray app from the config (SchedMode); AllowAntiCheat = the user's own switch
    public static int Mode = SchedMode.Adaptive; public static bool AllowAntiCheat, Diagnostics;
    static readonly Dictionary<int, Saved> saved = new Dictionary<int, Saved>();
    static readonly Dictionary<int, TimeSpan> lastCpu = new Dictionary<int, TimeSpan>();
    static readonly object gate = new object();
    static uint[] eCores = null, wideCores = null, gameSets = null; static int[] eLps = null, allLps = null; static string[] allCoreKeys = null; static bool topoDone = false;
    static int hotTicks, coolTicks; static bool spill;
    // P-core candidates exclude every logical processor belonging to physical core 0.
    static uint[] pIds = null; static int[] pLps = null; static string[] pCoreKeys = null;
    static uint[] spillSet = null; static int setVer = 0, spillCount = 0, sysCount = 0; static List<string> etwStopped = new List<string>();
    static readonly Dictionary<int, uint[]> dwmOriginalCpuSets = new Dictionary<int, uint[]>(), dwmAppliedCpuSets = new Dictionary<int, uint[]>();
    static readonly Dictionary<int, DateTime> dwmStartTimes = new Dictionary<int, DateTime>();
    static bool dwmMmcssEnabled = false;
    static uint[] gameOriginalCpuSets = null; static bool gameCpuSetsCaptured = false; static int gameCpuPid = 0; static DateTime gameCpuStartUtc = DateTime.MinValue;
    static int gamePid = 0; static string gameName = "", gameKey = ""; static DateTime lastTick = DateTime.MinValue;
    static int mySession = -1; static DateTime lastDpcDiagUtc = DateTime.MinValue;
    public static bool Active { get { return gameName.Length > 0; } }
    public static int RestrainedCount { get { lock (gate) { int n = 0; foreach (Saved v in saved.Values) if (v.Restrained) n++; return n; } } }
    public static int DemotedCount { get { lock (gate) { int n = 0; foreach (Saved v in saved.Values) if (v.Restrained && v.Demoted) n++; return n; } } }
    public static bool Spilling { get { return spill; } }
    // voice / music apps: placed on the E-cores, never lowered (a lowered voice app under load crackles,
    // and the audio engine waits on it - classic priority inversion)
    static readonly string[] PlaceOnly = new string[] { "discord", "spotify", "teams", "ms-teams", "slack", "zoom", "voicemeeter", "voicemeeterpro", "voicemeeter8", "voicemeeter8x64", "telegram", "whatsapp", "signal", "viber" };

    static readonly string[] Never = new string[] { "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "dwm",
        "fontdrvhost", "audiodg", "explorer", "shellexperiencehost", "startmenuexperiencehost", "searchhost", "searchapp", "textinputhost", "ctfmon", "sihost", "taskhostw",
        "runtimebroker", "applicationframehost", "conhost", "dllhost", "wudfhost", "memory compression", "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
        "vgc", "vgtray", "vgk", "easyanticheat", "easyanticheat_eos", "beservice", "faceit", "faceitclient", "puppytool", "powershell", "pwsh",
        "msiafterburner", "rtss", "rtsshooksloader64", "encoderserver", "nvcontainer", "nvdisplay.container", "nvidia overlay", "nvidia share", "obs64", "obs32",
        "taskmgr", "lockapp", "logonui", "userinit", "presentmon", "nvidia-smi", "wscript", "cmd" };
    // E-core optimizer: Windows' own batch workers (session 0). They never serve the game, so while it
    // runs they get the E-cores, EcoQoS and low I/O, whether busy or not - Windows Update, indexing,
    // compatibility scans, defrag. Protected processes (Defender) refuse it and are skipped.
    static readonly string[] SysWorkers = new string[] { "searchindexer", "searchprotocolhost", "searchfilterhost", "tiworker", "trustedinstaller", "mousocoreworker",
        "usocoreworker", "wuauclt", "compattelrunner", "sihclient", "waasmedicagent", "musnotification", "musnotificationux", "mobsync", "defrag", "dfrgui", "cleanmgr",
        "dismhost", "devicecensus", "aggregatorhost", "sppsvc", "wsqmcons", "spoolsv", "msiexec", "tracerpt", "provtool", "omadmclient" };
    // Browsers are identified by their executable names (not their product labels or window titles).
    // Chromium helper processes use the same executable name, so every renderer/utility process is included.
    static readonly string[] BrowserProcesses = new string[] { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "chromium", "thorium", "yandex", "waterfox", "librewolf", "floorp", "zen", "opera_gx", "duckduckgo", "sidekick", "maxthon", "centbrowser", "iridium", "helium", "comet", "epicprivacybrowser", "midori", "seamonkey", "palemoon" };
    static bool IsBrowser(string processName) { return Array.IndexOf(BrowserProcesses, processName) >= 0; }
    // Known background apps get soft E-core placement even while idle. Priority is lowered only
    // after sustained CPU use while they are not the foreground app; active foreground apps are restored.
    static readonly string[] Known = new string[] { "discord", "spotify", "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper", "chrome", "msedge", "firefox",
        "brave", "opera", "vivaldi", "onedrive", "msedgewebview2", "everything", "riotclientservices", "riotclientux", "riotclientuxrender", "eadesktop", "battle.net",
        "upc", "galaxyclient", "flow.launcher", "sharex", "widgets", "phoneexperiencehost", "crossdeviceservice", "teams", "ms-teams", "slack", "telegram", "whatsapp",
        "ubisoftconnect", "goggalaxy", "googledrivesync", "dropbox", "notion", "obsidian", "signal", "viber" };

    static void Topology()
    {
        if (topoDone) return; topoDone = true;
        uint len; GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
        if (len == 0) return;
        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return;
            List<uint> ids = new List<uint>(); List<byte> cls = new List<byte>(); List<int> lps = new List<int>();
            List<string> coreKeys = new List<string>(); List<bool> coreZero = new List<bool>();
            int off = 0;
            while (off < len)
            {
                int size = Marshal.ReadInt32(buf, off); if (size <= 0) break;
                if (Marshal.ReadInt32(buf, off + 4) == 0)
                {
                    uint id = (uint)Marshal.ReadInt32(buf, off + 8);
                    ushort group = unchecked((ushort)Marshal.ReadInt16(buf, off + 12));
                    byte lp = Marshal.ReadByte(buf, off + 14), core = Marshal.ReadByte(buf, off + 15);
                    ids.Add(id); lps.Add(lp + 64 * group); cls.Add(Marshal.ReadByte(buf, off + 18));
                    coreKeys.Add(group + ":" + core);
                    // CoreIndex is shared by SMT siblings: exclude the whole physical core 0, not just LP 0.
                    coreZero.Add(group == 0 && core == 0);
                }
                off += size;
            }
            if (ids.Count == 0) return;
            allLps = lps.ToArray(); allCoreKeys = coreKeys.ToArray();
            List<uint> wide = new List<uint>(), game = new List<uint>();
            for (int i = 0; i < ids.Count; i++) if (!coreZero[i]) { wide.Add(ids[i]); game.Add(ids[i]); }
            wideCores = wide.ToArray(); gameSets = game.ToArray();
            byte min = 255, max = 0; foreach (byte c in cls) { if (c < min) min = c; if (c > max) max = c; }
            if (min == max) { Log.W("thread boost: CPU is not hybrid - background apps keep all available non-core-0 CPUs (priority/efficiency mode only)"); return; }
            List<uint> e = new List<uint>(); List<int> el = new List<int>();
            for (int i = 0; i < ids.Count; i++) if (cls[i] == min && !coreZero[i]) { e.Add(ids[i]); el.Add(lps[i]); }
            eCores = e.ToArray(); eLps = el.ToArray();
            List<uint> pi = new List<uint>(); List<int> pl = new List<int>(); List<string> pk = new List<string>();
            for (int i = 0; i < ids.Count; i++) if (cls[i] != min && !coreZero[i])
            {
                pi.Add(ids[i]); pl.Add(lps[i]); pk.Add(coreKeys[i]);
            }
            pIds = pi.ToArray(); pLps = pl.ToArray(); pCoreKeys = pk.ToArray();
            HashSet<string> physical = new HashSet<string>(coreKeys);
            Log.W("thread boost: topology detected " + ids.Count + " logical processors across " + physical.Count + " physical cores (" + eCores.Length + " E-core CPU Sets, " + pIds.Length + " non-core-0 P-core CPU Sets); core 0 excluded from game/spill sets");
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // on: writes High (3) only if the game has no CPU priority set yet - returns true when it wrote it.
    // off: removes it only if it is still PUPPYTOOL's High (3).
    public static bool SetGameHigh(string exeName, bool on)
    {
        try
        {
            string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\" + exeName + @".exe\PerfOptions";
            using (Microsoft.Win32.RegistryKey r = on ? Microsoft.Win32.Registry.LocalMachine.CreateSubKey(k) : Microsoft.Win32.Registry.LocalMachine.OpenSubKey(k, true))
            {
                if (r == null) return false;
                object cur = r.GetValue("CpuPriorityClass");
                if (on)
                {
                    if (cur != null) return false;
                    r.SetValue("CpuPriorityClass", 3, Microsoft.Win32.RegistryValueKind.DWord);
                    Log.W("thread boost: " + exeName + " set to High priority (applies from its next start)");
                    return true;
                }
                if (cur is int && (int)cur == 3) r.DeleteValue("CpuPriorityClass", false);
            }
        }
        catch (Exception ex) { Log.W("thread boost: IFEO " + exeName + ": " + ex.Message); }
        return false;
    }

    static readonly object session = new object();
    public static bool FocusBoost, AvoidPins, UsePerformance, WakeupBoost;
    static DateTime nextWakeupUtc; static int wakeBusy;
    public static HashSet<string> BackgroundExclusions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static volatile bool away;
    static uint[] preferred, appliedSets;
    public static volatile bool MapVisible;
    public static volatile List<RowItem> CoreMap = new List<RowItem>();
    static bool WantsSets() { return preferred != null || Mode == SchedMode.Existing || Mode == SchedMode.Corrected || core0Rule.Excluded; }
    static void Engage()
    {
        if (Mode == SchedMode.Native) return;
        if (WantsSets() && (director == null || !director.Paused)) GameCpuRule(true);
        DwmMmcssRule(true); DwmRule(true);
    }
    static bool CheckFocus()
    {
        bool suspend = DirectorPolicy.Away(FocusBoost, gamePid, Fg());
        if (suspend)
        {
            away = true;
            if (director != null) lock (director) director.Suspend();
            GameCpuRule(false); DwmRule(false); DwmMmcssRule(false);
            lock (gate) {
                foreach (int id in new List<int>(saved.Keys))
                    if (Restore(id, saved[id])) saved.Remove(id);
                lastCpu.Clear();
            }
            lastTick = DateTime.MinValue;
            return false;
        }
        if (away) { away = false; lastDirectorUtc = DateTime.MinValue; Engage(); }
        return true;
    }
    public static void Start(string game, int pid) { lock (session) StartSession(game, pid); }
    static void StartSession(string game, int pid)
    {
        ReleaseHints("new game");
        lock (gate)
        {
            gameName = game; gamePid = pid; lastCpu.Clear(); lastDpcDiagUtc = DateTime.MinValue; lastDirectorUtc = DateTime.MinValue; tickCostMs = 0; ticks = 0; lastTick = DateTime.MinValue; Core0.ResetLoad(); spill = false; hotTicks = 0; coolTicks = 0;
            // "FortniteClient-Win64-Shipping" -> "fortniteclient": the game's helper processes are left alone too
            string g = game.ToLowerInvariant(); int cut = g.IndexOfAny(new char[] { '-', '_', ' ', '.' }); gameKey = cut >= 4 ? g.Substring(0, cut) : g;
        }
        Topology();
        if (mySession < 0) using (Process me = Process.GetCurrentProcess()) mySession = me.SessionId;
        spillCount = 0; sysCount = 0; spillSet = null; setVer++;
        pressure = new CorePressure(); core0Rule.Reset(); throttled = false;
        CpuTopology topo = CpuTopology.Current; irqText.Clear(); Dictionary<string, int> pins = IrqPins.Read(topo, irqText);
        hintsOffWhy = ""; nextWakeupUtc=DateTime.UtcNow.AddSeconds(12); int m = Mode;
        if (m >= SchedMode.Corrected && !AllowAntiCheat) { string ac = AntiCheat.Of(game); if (ac.Length > 0) { hintsOffWhy = ac + " - its threads are left alone (Tune > ThreadBoost can change that)"; m = SchedMode.Existing; } }
        if (m >= SchedMode.Corrected && SchedStore.IsOff(game)) { hintsOffWhy = "turned off for this game: " + SchedStore.Why(game); m = SchedMode.Existing; }
        director = pid > 0 ? new Director(pid, m, topo, pressure, new WinThreadApi(), pins) : null;
        Log.W("thread boost: " + SchedMode.Name(Mode) + "; " + topo.Summary() + (topo.Trusted ? "" : " (" + topo.Why + ")") + (hintsOffWhy.Length > 0 ? "; thread hints off: " + hintsOffWhy : "") + (irqText.Count > 0 ? "; interrupt pins: " + string.Join("; ", irqText.ToArray()) : ""));
        preferred = UsePerformance && m == SchedMode.Adaptive ? DirectorPolicy.Preferred(topo, pins, AvoidPins) : null;
        if (director != null) director.AvoidPins = AvoidPins;
        CoreMap = new List<RowItem>();
        away = DirectorPolicy.Away(FocusBoost, pid, Fg());
        if (!away) Engage();
        if (Mode == SchedMode.Native) return;
        // Do not stop system or third-party ETW sessions; sampling yields to an existing owner.
        Log.W("thread boost ON for " + game);
    }
    public static void Stop() { lock (session) StopSession(); }
    static void StopSession()
    {
        away = false; preferred = null; CoreMap = new List<RowItem>();
        Director d = director; if (d != null && d.Passes > 0) Log.W("thread boost: " + d.State + "; cost " + tickCostMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms per pass (thread hints " + d.CostMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms)");
        if (d != null && d.Hints.Guard.Tripped) SchedStore.TurnOff(gameName, d.Hints.Guard.Why);
        ReleaseHints("game ended");
        int n;
        lock (gate)
        {
            n = 0;
            List<int> restored = new List<int>();
            foreach (KeyValuePair<int, Saved> kv in saved)
                if (kv.Value.Restrained || kv.Value.Demoted) { if (Restore(kv.Key, kv.Value)) { n++; restored.Add(kv.Key); } }
            foreach (int pid in restored) saved.Remove(pid);
            lastCpu.Clear(); gameName = ""; gamePid = 0;
        }
        DwmRule(false);
        DwmMmcssRule(false);
        GameCpuRule(false);
        ThreadPool.QueueUserWorkItem(delegate { RetryRestoreAfterStop(); });
        Log.W("thread boost OFF - " + n + " processes restored; P-cores lent out " + spillCount + "x" + (etwStopped.Count > 0 ? ", " + etwStopped.Count + " ETW sessions were stopped" : ""));
        spill = false; spillSet = null;
        string c0 = Core0.LoadText(); if (c0.Length > 0) Log.W("thread boost: " + c0);
    }

    static void RetryRestoreAfterStop()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            Thread.Sleep(2000);
            lock (session) {
            if (Active) return; // a new game owns the current scheduler state now
            ReleaseHints("retry");
            lock (gate)
            {
                List<int> restored = new List<int>();
                foreach (KeyValuePair<int, Saved> kv in saved)
                    if (!kv.Value.Restrained && !kv.Value.Demoted) restored.Add(kv.Key);
                    else if (Restore(kv.Key, kv.Value)) restored.Add(kv.Key);
                foreach (int pid in restored) saved.Remove(pid);
            }
            DwmRule(false); GameCpuRule(false);
            bool pending = false;
            lock (gate) foreach (Saved sv in saved.Values) if (sv.Restrained || sv.Demoted) { pending = true; break; }
            if (!pending && dwmOriginalCpuSets.Count == 0 && !gameCpuSetsCaptured) return;
            Log.W("thread boost: restoration retry " + (attempt + 1) + "/5; pending background/DWM/game state remains");
            }
        }
        Log.W("thread boost: some original scheduler state could not be restored after five retries; see previous errors");
    }

    // tier 1: the soft CPU set only
    static bool Place(int pid, Saved sv)
    {
        if (!SameProcess(pid, sv)) return false;
        IntPtr h = OpenProcess(0x2000 | 0x1000, false, pid);   // set-limited + query-limited (required by GetProcessDefaultCpuSets)
        if (h == IntPtr.Zero) return false;
        try
        {
            uint[] set = spill && spillSet != null ? spillSet : eCores;
            if (set == null || set.Length == 0) return false;
            if (!sv.CpuSetsCaptured)
            {
                uint[] original;
                if (!CaptureDefaultCpuSets(h, out original)) return false;
                sv.OriginalCpuSets = original; sv.CpuSetsCaptured = true;
            }
            if (!SetProcessDefaultCpuSets(h, set, (uint)set.Length)) return false;
            sv.AppliedCpuSets = (uint[])set.Clone();
            sv.Wide = spill; sv.Ver = setVer; sv.Restrained = true; return true;
        }
        finally { CloseHandle(h); }
    }
    // tier 2: only while the app is busy - BelowNormal, low I/O, and EcoQoS (Windows' own "efficiency
    // work" hint that Thread Director follows) when it has no window you can see
    static void Demote(int pid, Saved sv, bool eco)
    {
        if (!SameProcess(pid, sv)) return;
        IntPtr h = OpenProcess(0x0200 | 0x1000 | 0x0400, false, pid);   // set-info, query-limited, query
        if (h == IntPtr.Zero) return;
        try
        {
            uint pc = GetPriorityClass(h); sv.Prio = pc;
            int io, r;
            sv.IoCaptured = NtQueryInformationProcess(h, 33, out io, 4, out r) == 0;
            if (sv.IoCaptured) sv.Io = io;
            if (Lowerable(pc)) SetPriorityClass(h, BELOW_NORMAL);
            if (sv.IoCaptured) { int low = 1; NtSetInformationProcess(h, 33, ref low, 4); }
            sv.Eco = false;
            if (eco)
            {
                PPTS prior = new PPTS();
                if (GetProcessInformation(h, 4, ref prior, 12))
                {
                    sv.OriginalEco = prior; sv.EcoCaptured = true;
                    PPTS st = new PPTS(); st.Version = 1; st.ControlMask = 1; st.StateMask = 1;
                    sv.Eco = SetProcessInformation(h, 4, ref st, 12);
                }
            }
            sv.Demoted = true; sv.IdleTicks = 0;
        }
        finally { CloseHandle(h); }
    }
    // undo tier 2 (the app went quiet, or it is restored completely)
    static bool Promote(int pid, Saved sv)
    {
        if (!sv.Demoted) return true;
        if (!SameProcess(pid, sv)) { Log.W("thread boost: PID " + pid + " changed identity; skipped stale priority restore"); sv.Demoted = false; sv.IoCaptured = false; sv.EcoCaptured = false; sv.Prio = 0; return true; }
        IntPtr h = OpenProcess(0x0200 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            bool ecoOk = !sv.EcoCaptured;
            if (sv.EcoCaptured)
            {
                PPTS currentEco = new PPTS();
                if (!sv.Eco || !GetProcessInformation(h, 4, ref currentEco, 12) || (currentEco.StateMask & 1) == 0)
                { sv.EcoCaptured = false; ecoOk = true; } // preserve a later external change
                else if (SetProcessInformation(h, 4, ref sv.OriginalEco, 12)) { sv.EcoCaptured = false; ecoOk = true; }
            }
            bool ioOk = !sv.IoCaptured;
            if (sv.IoCaptured)
            {
                int currentIo, returned;
                if (NtQueryInformationProcess(h, 33, out currentIo, 4, out returned) != 0 || currentIo != 1)
                { sv.IoCaptured = false; ioOk = true; } // preserve a later external change
                else { int io = sv.Io; if (NtSetInformationProcess(h, 33, ref io, 4) == 0) { sv.IoCaptured = false; ioOk = true; } }
            }
            bool prioOk = sv.Prio == 0;
            if (sv.Prio != 0)
            {
                uint current = GetPriorityClass(h);
                if (current != BELOW_NORMAL) prioOk = true;
                else if (SetPriorityClass(h, sv.Prio)) prioOk = true;
            }
            sv.Demoted = !(ecoOk && ioOk && prioOk);
            if (!sv.Demoted) { sv.Eco = false; sv.Prio = 0; }
            return !sv.Demoted;
        }
        finally { CloseHandle(h); }
    }
    // Chromium changes its helpers' priority by itself (tab hidden / shown, audio starts) - if a
    // demoted process was raised again, lower it again and remember the new value for the restore.
    static void Enforce(int pid, Saved sv)
    {
        if (!sv.Demoted || !SameProcess(pid, sv)) return;
        IntPtr h = OpenProcess(0x0200 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return;
        try { uint pc = GetPriorityClass(h); if (Lowerable(pc)) { sv.Prio = pc; SetPriorityClass(h, BELOW_NORMAL); } }
        finally { CloseHandle(h); }
    }
    static bool Restore(int pid, Saved sv)
    {
        if (!SameProcess(pid, sv)) { Log.W("thread boost: PID " + pid + " changed identity; skipped stale CPU-set restore"); sv.Restrained = false; sv.CpuSetsCaptured = false; sv.OriginalCpuSets = null; sv.AppliedCpuSets = null; sv.Demoted = false; return true; }
        bool promoted = Promote(pid, sv);
        if (!sv.Restrained) return promoted;
        IntPtr h = OpenProcess(0x2000 | 0x1000, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            if (sv.CpuSetsCaptured)
            {
                uint[] current;
                if (!CaptureDefaultCpuSets(h, out current)) return false;
                if (!SameSet(current, sv.AppliedCpuSets))
                {
                    Log.W("thread boost: PID " + pid + " CPU Sets changed externally; preserved external settings instead of overwriting them");
                    sv.CpuSetsCaptured = false; sv.OriginalCpuSets = null; sv.AppliedCpuSets = null; sv.Restrained = false;
                    return promoted;
                }
                if (!ApplyCpuSets(h, sv.OriginalCpuSets)) return false;
                sv.CpuSetsCaptured = false; sv.OriginalCpuSets = null; sv.AppliedCpuSets = null;
            }
            sv.Restrained = false;
            return promoted;
        }
        finally { CloseHandle(h); }
    }
    // Starvation guard: background apps must still get CPU. If the E-cores stay saturated, the soft
    // set is widened to every core but core 0 - the apps keep their lower priority, so the game still
    // wins any contended P-core - and narrowed again once the E-cores have room.
    // Starvation guard + smart CPU reserving (3.32.0). Background apps must still get CPU: if the
    // E-cores stay saturated, the soft set is widened - but only to the P-cores the game isn't using.
    // Core 0 (GPU interrupts) and the two busiest P-cores (the game's main / render threads) stay
    // reserved, and so does any P-core above 60 %. The set only changes when it has to (every
    // change migrates threads, which costs cache), and goes back to the E-cores once they have room.
    static CoreLoad Last(int flat) { CoreLoad c; return pressure.Now.TryGetValue(flat, out c) ? c : new CoreLoad(); }
    static CoreLoad At(int flat) { CoreLoad c; return pressure.Avg.TryGetValue(flat, out c) ? c : new CoreLoad(); }
    static uint[] CoolSet()
    {
        List<uint> set = new List<uint>(eCores);
        if (pIds == null || pCoreKeys == null || pressure.Samples == 0) return set.ToArray();
        HashSet<string> held = new HashSet<string>(); Director dr = director; if (dr != null) lock (dr) foreach (HintRule r in dr.Hints.Rules.Values) held.Add(r.State.Core);
        Dictionary<string, double> coreLoad = new Dictionary<string, double>();
        Dictionary<string, double> coreDpc = new Dictionary<string, double>();
        Dictionary<string, double> coreIrq = new Dictionary<string, double>();
        for (int i = 0; i < pCoreKeys.Length; i++)
        {
            string key = pCoreKeys[i]; double v;
            CoreLoad cl = At(pLps[i]);
            if (!coreLoad.TryGetValue(key, out v) || cl.Busy > v) coreLoad[key] = cl.Busy;
            if (!coreDpc.TryGetValue(key, out v) || cl.Dpc > v) coreDpc[key] = cl.Dpc;
            if (!coreIrq.TryGetValue(key, out v) || cl.Irq > v) coreIrq[key] = cl.Irq;
        }
        List<string> cores = new List<string>(coreLoad.Keys);
        cores.Sort(delegate(string a, string b) { return coreLoad[b].CompareTo(coreLoad[a]); });
        // Reserve the two busiest physical P-cores, including both SMT siblings.
        for (int k = 2; k < cores.Count; k++)
        {
            string key = cores[k]; double dv, iv;
            bool dpcHot = coreDpc.TryGetValue(key, out dv) && dv >= 5.0;
            bool irqHot = coreIrq.TryGetValue(key, out iv) && iv >= 2.0;
            if (coreLoad[key] >= 60 || dpcHot || irqHot || held.Contains(key)) continue;
            for (int i = 0; i < pCoreKeys.Length; i++) if (pCoreKeys[i] == key) set.Add(pIds[i]);
        }
        return set.ToArray();
    }
    static void SampleDpcDiagnostics()
    {
        if ((DateTime.UtcNow - lastDpcDiagUtc).TotalSeconds < 60 || allLps == null || pressure.Samples < 3) return;
        lastDpcDiagUtc = DateTime.UtcNow; System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        List<string> hot = new List<string>(); List<KeyValuePair<int, double>> busy = new List<KeyValuePair<int, double>>();
        foreach (int lp in allLps) { CoreLoad c = At(lp); busy.Add(new KeyValuePair<int, double>(lp, c.Busy)); if (c.Dpc >= 2.0 || c.Irq >= 1.0) hot.Add("LP" + lp + " DPC " + c.Dpc.ToString("F1", inv) + "% / ISR " + c.Irq.ToString("F1", inv) + "%"); }
        busy.Sort(delegate(KeyValuePair<int, double> a, KeyValuePair<int, double> b) { return b.Value.CompareTo(a.Value); });
        List<string> top = new List<string>(); for (int i = 0; i < Math.Min(5, busy.Count); i++) top.Add("LP" + busy[i].Key + " " + busy[i].Value.ToString("F0", inv) + "%");
        Log.W("thread boost: busiest logical processors: " + string.Join("; ", top.ToArray()) + (hot.Count > 0 ? " | interrupt work: " + string.Join("; ", hot.ToArray()) : "") + (throttled ? " | CPU power or heat limited" : ""));
    }
    static int hotPTicks;
    static void CheckSpill()
    {
        if (eLps == null || wideCores == null) return;
        try
        {
            if (pressure.Samples == 0) return;
            double sum = 0; foreach (int lp in eLps) sum += Last(lp).Busy;
            double avg = eLps.Length == 0 ? 0 : sum / eLps.Length;
            if (avg > 90) { hotTicks++; coolTicks = 0; } else if (avg < 65) { coolTicks++; hotTicks = 0; } else { hotTicks = 0; coolTicks = 0; }
            bool want = spill ? coolTicks < 3 : hotTicks >= 2;
            uint[] next = null;
            if (want && !spill) next = CoolSet();
            else if (want && spill && spillSet != null)
            {
                // a P-core we lent out got busy (the game moved there): take it back
                bool hot = false;
                foreach (uint id in spillSet) { int k = Array.IndexOf(pIds, id); if (k >= 0) { CoreLoad c = Last(pLps[k]); if (c.Busy > 85 || c.Dpc >= 5.0 || c.Irq >= 2.0) hot = true; } }
                hotPTicks = hot ? hotPTicks + 1 : 0;
                if (hotPTicks >= 2) { next = CoolSet(); hotPTicks = 0; }
            }
            if (want == spill && next == null) return;
            if (next != null && spillSet != null && next.Length == spillSet.Length && new HashSet<uint>(next).SetEquals(spillSet)) return;
            if (want && next != null && next.Length == eCores.Length) { if (!spill) return; }   // no cool P-core: stay on the E-cores
            spill = want; spillSet = want ? next ?? spillSet : null; setVer++;
            if (want) spillCount++;
            int n = 0;
            lock (gate)
                foreach (KeyValuePair<int, Saved> kv in saved)
                    if (kv.Value.Restrained && !kv.Value.Sys && kv.Value.Ver != setVer) { Place(kv.Key, kv.Value); n++; }
            Log.W(spill ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "thread boost: E-cores saturated ({0:0}%) - {1} background apps may also use {2} idle P-core(s), still at lower priority; core 0 and the game's busiest P-cores stay reserved", avg, n, spillSet.Length - eCores.Length)
                        : "thread boost: E-cores have room again - background back on the E-cores");
        }
        catch (Exception ex) { Log.W("thread boost: core load: " + ex.Message); eLps = null; }
    }

    // Fewer ETW sessions in game: Windows diagnostic trace sessions that are still running get stopped
    // (each one costs CPU cycles on every event it records). Only this list - never Event Log,
    // Defender, security, anti-cheat or anything unknown. They come back on the next boot if Windows
    // starts them; CuteOS already turns most of them off at boot (WMI Autologger).
    static readonly string[] EtwTrim = new string[] { "Circular Kernel Context Logger", "DiagLog", "Diagtrack-Listener", "WdiContextLog", "LwtNetLog", "WiFiSession",
        "NetCore", "RadioMgr", "SQMLogger", "ScreenOnPowerStudyTraceSession", "SleepStudyTraceSession", "UserNotPresentTraceSession", "Cellcore", "CloudExperienceHostOobe",
        "SpoolerLogger", "MSDTC_TRACE_SESSION", "Microsoft-Windows-Rdp-Graphics-RdpIdd-Trace", "WindowsUpdate_trace_log", "PerfDiag Logger", "TileStore", "ReadyBoot" };
    static void TrimEtw()
    {
        try
        {
            ProcessStartInfo si = new ProcessStartInfo("logman.exe", "query -ets"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true;
            string outp; using (Process p = Process.Start(si)) { outp = p.StandardOutput.ReadToEnd(); p.WaitForExit(15000); }
            List<string> running = new List<string>(), stopped = new List<string>();
            foreach (string line in outp.Split('\n'))
            {
                string l = line.TrimEnd('\r');
                int cut = l.IndexOf("   "); string name = (cut > 0 ? l.Substring(0, cut) : l).Trim();
                if (name.Length == 0 || name.StartsWith("---") || name.StartsWith("Data Collector") || name.StartsWith("The command")) continue;
                running.Add(name);
                foreach (string t in EtwTrim)
                    if (string.Equals(t, name, StringComparison.OrdinalIgnoreCase))
                    {
                        ProcessStartInfo st = new ProcessStartInfo("logman.exe", "stop \"" + name + "\" -ets"); st.UseShellExecute = false; st.CreateNoWindow = true; st.RedirectStandardOutput = true;
                        using (Process p = Process.Start(st)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); if (p.ExitCode == 0) stopped.Add(name); }
                    }
            }
            lock (gate) etwStopped = stopped;
            Log.W("thread boost: " + running.Count + " ETW sessions running" + (stopped.Count > 0 ? ", stopped for this game: " + string.Join(", ", stopped.ToArray()) : " - none on the stop list"));
        }
        catch (Exception ex) { Log.W("thread boost: ETW: " + ex.Message); }
    }

    static bool SameSet(uint[] a, uint[] b)
    {
        if (a == null || b == null) return a == b;
        if (a.Length != b.Length) return false;
        HashSet<uint> values = new HashSet<uint>(a); return values.SetEquals(b);
    }
    static bool SameProcess(int pid, Saved sv)
    {
        if (sv == null || !sv.IdentityKnown) return false;
        try { using (Process p = Process.GetProcessById(pid)) return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == sv.StartUtc.Ticks; }
        catch { return false; }
    }
    static Saved NewSaved(Process p, bool system)
    {
        Saved sv = new Saved(); sv.Name = p.ProcessName; sv.Sys = system;
        try { sv.StartUtc = p.StartTime.ToUniversalTime(); sv.IdentityKnown = true; }
        catch { sv.Denied = true; }
        return sv;
    }
    static bool CaptureDefaultCpuSets(IntPtr h, out uint[] original)
    {
        original = null; uint required = 0;
        bool queried = GetProcessDefaultCpuSets(h, null, 0, out required);
        int error = Marshal.GetLastWin32Error();
        if (!queried && error != 122) return false; // ERROR_INSUFFICIENT_BUFFER is expected for a non-empty list.
        uint[] ids = required == 0 ? new uint[0] : new uint[required];
        if (required > 0 && !GetProcessDefaultCpuSets(h, ids, required, out required)) return false;
        original = ids; return true;
    }
    static bool ApplyCpuSets(IntPtr h, uint[] ids)
    {
        return SetProcessDefaultCpuSets(h, ids == null || ids.Length == 0 ? null : ids, (uint)(ids == null ? 0 : ids.Length));
    }
    // Keep every game CPU available except physical core 0; this is a soft CPU-set preference, not hard affinity.
    static void GameCpuRule(bool on)
    {
        if (on)
        {
            if (gamePid <= 0 || gameSets == null || gameSets.Length == 0 || gameCpuSetsCaptured) return;
            try { using (Process gp = Process.GetProcessById(gamePid)) gameCpuStartUtc = gp.StartTime.ToUniversalTime(); }
            catch { Log.W("thread boost: game identity unavailable; Core 0 CPU-set rule skipped"); return; }
            IntPtr h = OpenProcess(0x2000 | 0x1000, false, gamePid);
            if (h == IntPtr.Zero) { Log.W("thread boost: game CPU rule: could not open game process"); return; }
            try
            {
                uint[] original;
                if (!CaptureDefaultCpuSets(h, out original)) { Log.W("thread boost: game CPU rule: original CPU Sets could not be queried; leaving game unchanged"); return; }
                if (original.Length > 0) { Log.W("thread boost: the game already has its own CPU sets - left as they are"); return; }
                UIntPtr pm, sm; if (GetProcessAffinityMask(h, out pm, out sm) && pm != sm && pm != UIntPtr.Zero) { Log.W("thread boost: the game already has its own affinity - left as it is"); return; }
                uint[] target = preferred ?? gameSets;
                if (!ApplyCpuSets(h, target)) { Log.W("thread boost: game CPU rule: could not apply non-core-0 CPU Sets"); return; }
                appliedSets = target; gameOriginalCpuSets = original; gameCpuSetsCaptured = true; gameCpuPid = gamePid;
                Log.W("thread boost: game assigned " + target.Length + (preferred != null ? " preferred P-core CPU sets" : " non-core-0 CPU sets"));
            }
            finally { CloseHandle(h); }
        }
        else if (gameCpuSetsCaptured)
        {
            bool sameGame = false;
            try { using (Process gp = Process.GetProcessById(gameCpuPid)) sameGame = !gp.HasExited && gp.StartTime.ToUniversalTime().Ticks == gameCpuStartUtc.Ticks; }
            catch (ArgumentException) { sameGame = false; }
            catch (Exception ex) { Log.W("game identity check deferred: " + ex.Message); return; }
            if (!sameGame) { gameCpuSetsCaptured = false; gameOriginalCpuSets = null; gameCpuPid = 0; gameCpuStartUtc = DateTime.MinValue; return; }
            IntPtr h = OpenProcess(0x2000 | 0x1000, false, gameCpuPid);
            if (h == IntPtr.Zero) { Log.W("thread boost: game CPU-set restore deferred; process handle unavailable"); return; }
            try
            {
                uint[] current;
                if (!CaptureDefaultCpuSets(h, out current)) { Log.W("thread boost: game CPU-set restore deferred; current state unavailable"); return; }
                if (!SameSet(current, appliedSets)) { Log.W("thread boost: game CPU Sets changed externally; preserving external settings"); gameCpuSetsCaptured = false; gameOriginalCpuSets = null; gameCpuPid = 0; gameCpuStartUtc = DateTime.MinValue; return; }
                if (ApplyCpuSets(h, gameOriginalCpuSets))
                {
                    Log.W("thread boost: original game CPU Sets restored");
                    gameCpuSetsCaptured = false; gameOriginalCpuSets = null; gameCpuPid = 0; gameCpuStartUtc = DateTime.MinValue;
                }
                else Log.W("thread boost: game CPU-set restore failed; original state retained for retry");
            }
            finally { CloseHandle(h); }
        }
    }
    // Ask Windows compositor to use MMCSS while Thread boost is active. This is the
    // documented DWM-specific scheduling path; do not force dwm.exe to High/Realtime.
    // Windows automatically drops this opt-in if PuppyTool exits unexpectedly.
    static void DwmMmcssRule(bool on)
    {
        try
        {
            if (on == dwmMmcssEnabled) return;
            int hr = DwmEnableMMCSS(on);
            if (hr >= 0)
            {
                dwmMmcssEnabled = on;
                Log.W("thread boost: DWM MMCSS scheduling " + (on ? "enabled" : "disabled"));
            }
            else Log.W("thread boost: DwmEnableMMCSS(" + on + ") failed: HRESULT 0x" + hr.ToString("X8"));
        }
        catch (Exception ex) { Log.W("thread boost: DWM MMCSS: " + ex.Message); }
    }

    // DWM is softly placed on P-cores except core 0; its original CPU-set state is restored afterwards.
    static void DwmRule(bool on)
    {
        if (pIds == null || pIds.Length == 0) return;
        try
        {
            if (on)
            {
                foreach (Process p in Process.GetProcessesByName("dwm"))
                {
                    try
                    {
                        if (p.SessionId != mySession && mySession >= 0) continue;
                        if (dwmOriginalCpuSets.ContainsKey(p.Id)) continue;
                        IntPtr h = OpenProcess(0x2000 | 0x1000, false, p.Id);
                        if (h == IntPtr.Zero) { Log.W("thread boost: DWM rule: access denied"); continue; }
                        try
                        {
                            uint[] original;
                            if (!CaptureDefaultCpuSets(h, out original)) { Log.W("thread boost: DWM rule: original CPU Sets unavailable; skipped"); continue; }
                            DateTime identity;
                            try { identity = p.StartTime.ToUniversalTime(); }
                            catch { Log.W("DWM identity unavailable, leaving CPU sets alone"); continue; }
                            if (SetProcessDefaultCpuSets(h, pIds, (uint)pIds.Length))
                            {
                                dwmOriginalCpuSets[p.Id] = original; dwmAppliedCpuSets[p.Id] = (uint[])pIds.Clone();
                                dwmStartTimes[p.Id] = identity;
                                Log.W("thread boost: DWM softly placed on " + pIds.Length + " P-core CPU Sets (physical core 0 and E-cores excluded)");
                            }
                        }
                        finally { CloseHandle(h); }
                    }
                    finally { p.Dispose(); }
                }
            }
            else
            {
                List<int> restored = new List<int>();
                foreach (KeyValuePair<int, uint[]> kv in dwmOriginalCpuSets)
                {
                    bool same = false;
                    try { using (Process dp = Process.GetProcessById(kv.Key)) { DateTime stamp; same = dwmStartTimes.TryGetValue(kv.Key, out stamp) && stamp != DateTime.MinValue && dp.StartTime.ToUniversalTime().Ticks == stamp.Ticks; } }
                    catch (ArgumentException) { same = false; }
                    catch (Exception ex) { Log.W("DWM identity check deferred: " + ex.Message); continue; }
                    if (!same) { restored.Add(kv.Key); continue; }
                    IntPtr h = OpenProcess(0x2000 | 0x1000, false, kv.Key);
                    if (h == IntPtr.Zero) { Log.W("thread boost: DWM CPU-set restore deferred for PID " + kv.Key); continue; }
                    try
                    {
                        uint[] current;
                        if (!CaptureDefaultCpuSets(h, out current)) continue;
                        uint[] applied; if (!dwmAppliedCpuSets.TryGetValue(kv.Key, out applied) || !SameSet(current, applied))
                        { Log.W("thread boost: DWM CPU Sets changed externally for PID " + kv.Key + "; preserving external settings"); restored.Add(kv.Key); continue; }
                        if (ApplyCpuSets(h, kv.Value)) restored.Add(kv.Key); else Log.W("thread boost: DWM CPU-set restore failed for PID " + kv.Key);
                    }
                    finally { CloseHandle(h); }
                }
                foreach (int pid in restored) { dwmOriginalCpuSets.Remove(pid); dwmAppliedCpuSets.Remove(pid); dwmStartTimes.Remove(pid); }
            }
        }
        catch (Exception ex) { Log.W("thread boost: DWM rule: " + ex.Message); }
    }

    static void ReleaseHints(string reason)
    {
        Director d = director; if (d == null) return;
        lock (d) { if (d.Hints.ReleaseAll(reason)) { if (!Active || reason == "new game") director = null; } }
    }
    // comparison runs switch the live parts on and off without ending the session
    public static void PauseHints(bool on) { lock (session) PauseSession(on); }
    static void PauseSession(bool on)
    {
        Director d = director; if (d == null) return;
        lock (d) { d.Paused = on; if (on) d.Hints.ReleaseAll("comparison run"); }
        if (on) GameCpuRule(false); else if (!away && WantsSets()) GameCpuRule(true);
    }
    public static bool HintsActive { get { Director d = director; return d != null && d.Hints.Rules.Count > 0; } }
    // frame times of the last window, from the match report's PresentMon
    public static void FrameWindow(double p99) { Director d = director; if (d == null || d.Paused || away) return; bool was = d.Hints.Guard.Tripped; d.Hints.Guard.Window(p99, d.Hints.Rules.Count > 0 || core0Rule.Excluded || preferred != null && gameCpuSetsCaptured); if (!was && d.Hints.Guard.Tripped) Log.W("thread boost: fallback - " + d.Hints.Guard.Why); }
    static bool Throttled()
    {
        // "% Performance Limit" below 100 = the firmware is holding the CPU back (power or temperature)
        if ((DateTime.UtcNow - limitUtc).TotalSeconds < 10) return throttled; limitUtc = DateTime.UtcNow;
        try { if (limitPc == null) limitPc = new PerformanceCounter("Processor Information", "% Performance Limit", "_Total", true); throttled = limitPc.NextValue() < 99.5f && limitPc.RawValue > 0; } catch { throttled = false; }
        return throttled;
    }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out WRect r);
    [StructLayout(LayoutKind.Sequential)] struct WRect { public int L, T, R, B; }
    static IntPtr BiggestWindow(int pid)
    {
        IntPtr best = IntPtr.Zero; long area = 0;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint p; GetWindowThreadProcessId(h, out p); WRect r;
            if (p == (uint)pid && IsWindowVisible(h) && GetWindowRect(h, out r)) { long a = (long)(r.R - r.L) * (r.B - r.T); if (a > area) { area = a; best = h; } }
            return true;
        }, IntPtr.Zero);
        return best;
    }
    static void DirectorTick()
    {
        Director d = director; if (d == null || gamePid <= 0 || (DateTime.UtcNow - lastDirectorUtc).TotalSeconds < 5) return;
        lastDirectorUtc = DateTime.UtcNow; d.Diagnostics = Diagnostics; bool hot = Throttled();
        if (d.Window == IntPtr.Zero || d.Passes % 12 == 0) d.Window = BiggestWindow(d.Pid);
        lock (d) { if (!ReferenceEquals(d, director)) return; d.Pass(ThreadSnapshot.Of(d.Pid), hot); }
        if(WakeupBoost && Mode==SchedMode.Adaptive && hintsOffWhy.Length==0 && !hot && !d.Paused && !d.Hints.Blocked && !d.Hints.Guard.Tripped && !LiveAB.Running && d.Topo.Trusted && d.Topo.Groups==1 && DateTime.UtcNow>=nextWakeupUtc && AntiCheat.Of(gameName).Length==0 && Interlocked.CompareExchange(ref wakeBusy,1,0)==0)
        {
            nextWakeupUtc=DateTime.UtcNow.AddSeconds(60); string g=gameName;
            ThreadPool.QueueUserWorkItem(delegate{try{
                LatencyReport r=LatencyTrace.Run(6,true,d.Pid,g,null,delegate{return !ReferenceEquals(d,director)||away||LiveAB.Running||Fg()!=d.Pid;});
                if(r.Error.Length==0&&r.EventsLost==0&&ReferenceEquals(d,director)){lock(d){d.Wakeups=r.Wakeups;d.WakeupAt=DateTime.UtcNow;}Log.W("ThreadBoost ETW wakeups: "+r.Wakeups.Count+" thread/core samples");}
                else Log.W("ThreadBoost ETW skipped: "+(r.Error.Length>0?r.Error:"lost events or changed game"));
            }catch(Exception e){Log.W("ThreadBoost ETW: "+e.Message);}finally{Interlocked.Exchange(ref wakeBusy,0);}});
        }
        if (d.Hints.Guard.Tripped || d.Hints.Blocked) { preferred = null; GameCpuRule(false); return; }
        if (preferred == null && Mode == SchedMode.Adaptive && hintsOffWhy.Length == 0 && !d.Paused && !Core0.Active() && pressure.Samples > 0 && core0Rule.Feed(pressure.Core(d.Topo, "0:0", false)))
        {
            Log.W("thread boost: core 0 interrupt load " + core0Rule.Pressure.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "% - the game " + (core0Rule.Excluded ? "prefers the other cores" : "may use core 0 again"));
            GameCpuRule(core0Rule.Excluded);
        }
    }
    public static List<DiagRow> DiagRows() { Director d = director; return d == null ? new List<DiagRow>() : d.Rows; }
    public static List<HintEvent> DiagEvents() { Director d = director; if (d == null) return new List<HintEvent>(); lock (d) return new List<HintEvent>(d.Hints.Events); }
    public static string StateText() { if (!Active) return "No game is running."; if (away) return "Game out of focus. Scheduling paused."; if (hintsOffWhy.Length > 0) return hintsOffWhy; Director d = director; return d == null ? "The game's process was not found." : d.State; }
    public static string CostText() { return ticks == 0 ? "" : tickCostMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms every 2 s"; }
    public static CorePressure Pressure { get { return pressure; } }
    public static string DirectorStatus()
    {
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture; StringBuilder sb = new StringBuilder(); CpuTopology t = CpuTopology.Current;
        sb.AppendLine("CUTETOOL Thread Director"); sb.AppendLine("Mode: " + SchedMode.Name(Mode) + ". Soft ideal-processor hints only; Windows and Intel Thread Director keep control.");
        sb.AppendLine("CPU: " + t.Summary() + (t.Trusted ? "" : " (" + t.Why + ")"));
        sb.AppendLine("Game: " + (Active ? gameName + " (PID " + gamePid + ")" : "not active")); sb.AppendLine("State: " + StateText());
        if (Active) { sb.AppendLine("Core 0: " + (Core0.Active() ? "reserved for the whole system" : gameCpuSetsCaptured ? "the game prefers other cores" : "available to the game") + ", interrupt load " + core0Rule.Pressure.ToString("0.0", inv) + "%"); if (CostText().Length > 0) sb.AppendLine("ThreadBoost's own cost: " + CostText()); }
        foreach (string s in irqText) sb.AppendLine("Interrupt pin: " + s);
        foreach (DiagRow r in DiagRows()) sb.AppendLine("  TID " + r.Tid + "  " + r.Role + "  " + r.Cpu.ToString("0", inv) + "% CPU  confidence " + r.Confidence + "%" + (r.Applied.Length > 0 ? "  " + r.Original + " -> " + r.Applied + "  moved " + r.Moves + "x" : "") + "  " + r.Reason);
        foreach (HintEvent e in DiagEvents()) sb.AppendLine("  " + e.When.ToString("HH:mm:ss") + "  TID " + e.Tid + "  " + e.What + "  " + e.Reason + (e.Error != 0 ? "  (error " + e.Error + ")" : ""));
        return sb.ToString();
    }

    // focus hook: the program you alt-tab to gets its normal settings back immediately
    public static void OnForeground(int pid) { lock (session) ForegroundSession(pid); }
    static void ForegroundSession(int pid)
    {
        if (Active && FocusBoost && !CheckFocus()) return;
        if (!Active) return;
        lock (gate)
        {
            bool any = false; foreach (Saved v in saved.Values) if (v.Restrained || v.Demoted) { any = true; break; }
            if (!any) return;
            Dictionary<int, PInfo> snap = Snapshot();
            PInfo fi; string fn = snap.TryGetValue(pid, out fi) ? fi.Name : "";
            int n = 0;
            foreach (KeyValuePair<int, Saved> kv in saved)
                if ((kv.Value.Restrained || kv.Value.Demoted) && Family(kv.Key, pid, fn, snap) && Restore(kv.Key, kv.Value)) n++;
            if (n > 0) Log.W("thread boost: " + fn + " in focus - " + n + " process(es) back to normal");
        }
    }

    // every 2 s while a game runs (called on a worker thread)
    public static void Tick(int foregroundPidUnused) { lock (session) TickSession(); }
    static void TickSession()
    {
        if (!Active || Mode == SchedMode.Native) return;
        bool focused = CheckFocus();
        long t0 = Stopwatch.GetTimestamp();
        Core0.Sample();
        if (!pressure.Sample(CpuTopology.Current) && pressure.Samples == 0 && pressure.Error.Length > 0 && ticks == 1) Log.W("thread boost: " + pressure.Error);
        if (focused) { CheckSpill(); SampleDpcDiagnostics(); DirectorTick(); }
        if (director != null && MapVisible) lock (director) CoreMap = director.CoreRows();
        if (!focused) return;
        DateTime now = DateTime.Now; double dt = lastTick == DateTime.MinValue ? 0 : (now - lastTick).TotalMilliseconds; lastTick = now;
        if (mySession < 0) using (Process me = Process.GetCurrentProcess()) mySession = me.SessionId;
        int cores = Environment.ProcessorCount;
        Dictionary<int, PInfo> snap = Snapshot();
        HashSet<int> visible = VisiblePids();
        HashSet<int> alive = new HashSet<int>();
        List<string> moved = new List<string>(), lowered = new List<string>(), raised = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                int pid = p.Id; alive.Add(pid);
                if (pid == gamePid) continue;
                string n = p.ProcessName.ToLowerInvariant();
                if (BackgroundExclusions.Contains(n))
                {
                    lock (gate) { Saved previous; if (saved.TryGetValue(pid, out previous) && Restore(pid,previous)) saved.Remove(pid); lastCpu.Remove(pid); }
                    continue;
                }
                if (Array.IndexOf(SysWorkers, n) >= 0)
                {
                    if (pid == Fg()) continue;   // an installer / cleanup window you're using right now
                    lock (gate)
                    {
                        Saved w;
                        if (!saved.TryGetValue(pid, out w) || (w.IdentityKnown && !SameProcess(pid, w))) { w = NewSaved(p, true); saved[pid] = w; }
                        if (!w.Denied && w.IdentityKnown && !w.Restrained)
                        {
                            if (Place(pid, w)) { Demote(pid, w, true); sysCount++; moved.Add(p.ProcessName); }
                            else w.Denied = true;
                        }
                    }
                    continue;
                }
                if (p.SessionId != mySession) continue;
                if (n == gameName.ToLowerInvariant() || (gameKey.Length >= 4 && n.StartsWith(gameKey)) || Array.IndexOf(Never, n) >= 0 || n.StartsWith("easyanticheat") || n.Contains("crashreport") || n.StartsWith("unrealcef") || n.StartsWith("vgc")) continue;
                if (Family(pid, gamePid, "", snap)) continue;   // the game's own child processes
                TimeSpan cpu = p.TotalProcessorTime, prev;
                bool busy = false;
                // A background app must be using >5% of one core for two consecutive samples before demotion.
                lock (gate) { if (lastCpu.TryGetValue(pid, out prev) && dt > 0) busy = (cpu - prev).TotalMilliseconds / dt > 0.05; lastCpu[pid] = cpu; }
                bool known = Array.IndexOf(Known, n) >= 0 || IsBrowser(n);
                if (!known && !busy) { lock (gate) { Saved q; if (saved.TryGetValue(pid, out q) && q.Demoted && ++q.IdleTicks >= 8 && Promote(pid, q)) raised.Add(p.ProcessName); } continue; }
                lock (gate)
                {
                    // the app you're using right now (and its helper processes) is never slowed down -
                    // foreground read again here so an alt-tab during this pass can't be undone by it
                    int fg = Fg(); PInfo fi; string fn = snap.TryGetValue(fg, out fi) ? fi.Name : "";
                    if (fg == gamePid) fn = "";
                    if (Family(pid, fg, fn, snap)) continue;
                    Saved sv;
                    if (!saved.TryGetValue(pid, out sv) || (sv.IdentityKnown && !SameProcess(pid, sv))) { sv = NewSaved(p, false); saved[pid] = sv; }
                    if (sv.Denied || !sv.IdentityKnown) continue;
                    if (!sv.Restrained) { if (Place(pid, sv)) moved.Add(p.ProcessName); else { sv.Denied = true; continue; } }
                    bool placeOnly = Array.IndexOf(PlaceOnly, n) >= 0;
                    sv.BusyTicks = busy ? Math.Min(3, sv.BusyTicks + 1) : 0;
                    if (busy)
                    {
                        sv.IdleTicks = 0;
                        if (sv.Demoted) Enforce(pid, sv);
                        else if (!placeOnly && sv.BusyTicks >= 2)
                        {
                            bool eco = !visible.Contains(pid); Demote(pid, sv, eco);
                            if (sv.Demoted) lowered.Add(p.ProcessName + (eco ? " (eco)" : ""));
                        }
                    }
                    else if (sv.Demoted && ++sv.IdleTicks >= 8 && Promote(pid, sv)) { raised.Add(p.ProcessName); }   // quiet for ~16 s: full priority back, still on the E-cores
                }
            }
            catch { }
            finally { p.Dispose(); }
        }
        lock (gate)
        {
            List<int> gone = new List<int>(); foreach (int k in saved.Keys) if (!alive.Contains(k)) gone.Add(k);
            foreach (int k in gone) { saved.Remove(k); lastCpu.Remove(k); }
        }
        if (moved.Count > 0) Log.W("thread boost: placed on the E-cores -> " + string.Join(", ", moved.ToArray()));
        if (lowered.Count > 0) Log.W("thread boost: busy, lowered (Below Normal, low I/O) -> " + string.Join(", ", lowered.ToArray()));
        if (raised.Count > 0) Log.W("thread boost: quiet again, priority back -> " + string.Join(", ", raised.ToArray()));
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency; ticks++; tickCostMs += (ms - tickCostMs) / Math.Min(30, ticks);
    }
}

// ================================================================ power plan editor (3.35.0): read EVERY setting
// Reads the full power-setting tree (subgroups -> settings -> possible values), hidden ones included,
// straight from Windows' own powrprof API - not from any third-party tool. Each setting and value
// carries Windows' own name/description; PDocs fills the gaps (labelled verified / inferred).
static class PowerCfg
{
    // POWER_DATA_ACCESSOR
    const int ACCESS_SCHEME = 16, ACCESS_SUBGROUP = 17, ACCESS_INDIVIDUAL_SETTING = 18;
    const uint ERROR_SUCCESS = 0, ERROR_MORE_DATA = 234, ERROR_NO_MORE_ITEMS = 259;

    [DllImport("powrprof.dll")] static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, int flags, uint index, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadDescription(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadPossibleFriendlyName(IntPtr root, IntPtr sub, IntPtr setting, uint index, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadPossibleDescription(IntPtr root, IntPtr sub, IntPtr setting, uint index, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadPossibleValue(IntPtr root, IntPtr sub, IntPtr setting, ref uint type, uint index, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadValueMin(IntPtr root, IntPtr sub, IntPtr setting, ref uint v);
    [DllImport("powrprof.dll")] static extern uint PowerReadValueMax(IntPtr root, IntPtr sub, IntPtr setting, ref uint v);
    [DllImport("powrprof.dll")] static extern uint PowerReadValueIncrement(IntPtr root, IntPtr sub, IntPtr setting, ref uint v);
    [DllImport("powrprof.dll")] static extern uint PowerReadValueUnitsSpecifier(IntPtr root, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadSettingAttributes(IntPtr sub, IntPtr setting);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, ref uint idx);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, ref uint idx);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, uint idx);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, uint idx);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    static IntPtr P(Guid g) { IntPtr p = Marshal.AllocHGlobal(16); Marshal.Copy(g.ToByteArray(), 0, p, 16); return p; }
    static void F(IntPtr p) { if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); }
    static string Str(byte[] b, uint len) { int n = (int)len; if (n > b.Length) n = b.Length; string s = Encoding.Unicode.GetString(b, 0, n); int z = s.IndexOf('\0'); return z >= 0 ? s.Substring(0, z) : s; }

    // one possible value of an enumerated setting
    public class PVal { public uint Value; public string Name = "", Desc = ""; }
    public class PSetting
    {
        public Guid Sub, Id; public string Name = "", Desc = "", Units = "";
        public bool Hidden, IsRange; public uint Min, Max, Inc, Ac, Dc;
        public List<PVal> Vals = new List<PVal>();
        // index (enum) or raw value (range) -> text for the bar/summary
        public string Units2 { get { return Units.Length > 0 ? " " + Units : ""; } }
        // a setting Windows lists as 0..N identical entries, or whose values share one label, is really a number
        public bool Numericish()
        {
            if (IsRange) return true;
            if (Vals.Count <= 8) return false;
            bool contig = true; for (int i = 0; i < Vals.Count; i++) if (Vals[i].Value != (uint)i) { contig = false; break; }
            if (contig) return true;
            Dictionary<string, bool> names = new Dictionary<string, bool>(); foreach (PVal v in Vals) names[v.Name] = true;
            return names.Count <= 2;
        }
        public uint RawOf(uint idx) { if (IsRange) return idx; int i = (int)idx; return i >= 0 && i < Vals.Count ? Vals[i].Value : idx; }
        public uint IndexFor(uint raw) { if (IsRange) return raw; int best = 0; long bd = long.MaxValue; for (int i = 0; i < Vals.Count; i++) { long d = Math.Abs((long)Vals[i].Value - raw); if (d < bd) { bd = d; best = i; } } return (uint)best; }
        public string Show(uint v)
        {
            if (IsRange) return v + Units2;
            if (Numericish()) { int i = (int)v; return ((i >= 0 && i < Vals.Count) ? Vals[i].Value : v) + Units2; }
            int j = (int)v; return j >= 0 && j < Vals.Count && Vals[j].Name.Length > 0 ? Vals[j].Name : "Value " + v;
        }
    }
    public class PSub { public Guid Id; public string Name = ""; public List<PSetting> Settings = new List<PSetting>(); }

    static byte[] ReadStr(StrFn fn) { byte[] b = new byte[2048]; uint n = (uint)b.Length; uint r = fn(b, ref n); if (r == ERROR_MORE_DATA) { b = new byte[n]; r = fn(b, ref n); } if (r != ERROR_SUCCESS) return null; byte[] o = new byte[n]; Array.Copy(b, o, (int)Math.Min(n, b.Length)); return o; }
    delegate uint StrFn(byte[] b, ref uint n);

    static List<Guid> Enum(Guid scheme, Guid? sub, int flags)
    {
        List<Guid> list = new List<Guid>(); IntPtr ps = P(scheme), pu = sub == null ? IntPtr.Zero : P(sub.Value);
        try
        {
            for (uint i = 0; ; i++)
            {
                byte[] b = new byte[16]; uint n = 16;
                uint r = PowerEnumerate(IntPtr.Zero, ps, pu, flags, i, b, ref n);
                if (r != ERROR_SUCCESS) break;
                list.Add(new Guid(b));
            }
        }
        finally { F(ps); F(pu); }
        return list;
    }

    static string Name(Guid sub, Guid? setting)
    {
        IntPtr pu = P(sub), pg = setting == null ? IntPtr.Zero : P(setting.Value);
        try { byte[] o = ReadStr(delegate(byte[] b, ref uint n) { return PowerReadFriendlyName(IntPtr.Zero, IntPtr.Zero, pu, pg, b, ref n); }); return o == null ? "" : Str(o, (uint)o.Length); }
        finally { F(pu); F(pg); }
    }
    static string Desc(Guid sub, Guid setting)
    {
        IntPtr pu = P(sub), pg = P(setting);
        try { byte[] o = ReadStr(delegate(byte[] b, ref uint n) { return PowerReadDescription(IntPtr.Zero, IntPtr.Zero, pu, pg, b, ref n); }); return o == null ? "" : Str(o, (uint)o.Length); }
        finally { F(pu); F(pg); }
    }

    // Names and descriptions come from resource strings, which is the slow part (~150 settings). They are read once per plan;
    // later opens only refresh the plugged-in / battery values. Safe to call from a worker thread.
    static readonly Dictionary<Guid, List<PSub>> modelCache = new Dictionary<Guid, List<PSub>>();
    public static List<PSub> Cached(Guid scheme) { lock (modelCache) { List<PSub> m; return modelCache.TryGetValue(scheme, out m) ? m : null; } }
    public static List<PSub> ReadCached(Guid scheme)
    {
        List<PSub> m = Cached(scheme);
        if (m == null) { m = Read(scheme); lock (modelCache) modelCache[scheme] = m; }
        else RefreshValues(scheme, m);
        return m;
    }
    public static void RefreshValues(Guid scheme, List<PSub> model)
    {
        IntPtr psc = P(scheme);
        try
        {
            foreach (PSub sub in model)
            {
                IntPtr pu = P(sub.Id);
                try
                {
                    foreach (PSetting s in sub.Settings)
                    {
                        IntPtr pg = P(s.Id);
                        try
                        {
                            uint ac = s.Ac, dc = s.Dc;
                            PowerReadACValueIndex(IntPtr.Zero, psc, pu, pg, ref ac); PowerReadDCValueIndex(IntPtr.Zero, psc, pu, pg, ref dc);
                            s.Ac = ac; s.Dc = dc;
                        }
                        finally { F(pg); }
                    }
                }
                finally { F(pu); }
            }
        }
        finally { F(psc); }
    }

    public static List<PSub> Read(Guid scheme)
    {
        List<PSub> subs = new List<PSub>();
        foreach (Guid sg in Enum(scheme, null, ACCESS_SUBGROUP))
        {
            PSub sub = new PSub(); sub.Id = sg; sub.Name = Name(sg, null); if (sub.Name.Length == 0) sub.Name = "(group " + Short(sg) + ")";
            foreach (Guid st in Enum(scheme, sg, ACCESS_INDIVIDUAL_SETTING))
            {
                PSetting s = new PSetting(); s.Sub = sg; s.Id = st; s.Name = Name(sg, st); s.Desc = Desc(sg, st);
                if (s.Name.Length == 0) s.Name = "(setting " + Short(st) + ")";
                IntPtr pu = P(sg), pg = P(st);
                s.Hidden = (PowerReadSettingAttributes(pu, pg) & 1) != 0;
                try
                {
                    // possible values -> enumerated; none -> range
                    for (uint i = 0; ; i++)
                    {
                        byte[] vb = new byte[8]; uint vn = 8, type = 0;
                        if (PowerReadPossibleValue(IntPtr.Zero, pu, pg, ref type, i, vb, ref vn) != ERROR_SUCCESS) break;
                        PVal pv = new PVal(); pv.Value = vn >= 4 ? BitConverter.ToUInt32(vb, 0) : 0;
                        byte[] nm = ReadStr(delegate(byte[] b, ref uint n) { return PowerReadPossibleFriendlyName(IntPtr.Zero, pu, pg, i, b, ref n); });
                        byte[] ds = ReadStr(delegate(byte[] b, ref uint n) { return PowerReadPossibleDescription(IntPtr.Zero, pu, pg, i, b, ref n); });
                        pv.Name = nm == null ? "" : Str(nm, (uint)nm.Length); pv.Desc = ds == null ? "" : Str(ds, (uint)ds.Length);
                        s.Vals.Add(pv);
                        if (i > 256) break;
                    }
                    if (s.Vals.Count == 0)
                    {
                        s.IsRange = true;
                        uint mn = 0, mx = 0, inc = 0; PowerReadValueMin(IntPtr.Zero, pu, pg, ref mn); PowerReadValueMax(IntPtr.Zero, pu, pg, ref mx); PowerReadValueIncrement(IntPtr.Zero, pu, pg, ref inc);
                        s.Min = mn; s.Max = mx; s.Inc = inc == 0 ? 1 : inc;
                        byte[] u = ReadStr(delegate(byte[] b, ref uint n) { return PowerReadValueUnitsSpecifier(IntPtr.Zero, pu, pg, b, ref n); });
                        s.Units = u == null ? "" : Str(u, (uint)u.Length);
                    }
                    uint ac = 0, dc = 0;
                    IntPtr psc = P(scheme);
                    try { PowerReadACValueIndex(IntPtr.Zero, psc, pu, pg, ref ac); PowerReadDCValueIndex(IntPtr.Zero, psc, pu, pg, ref dc); }
                    finally { F(psc); }
                    s.Ac = ac; s.Dc = dc;
                }
                finally { F(pu); F(pg); }
                sub.Settings.Add(s);
            }
            subs.Add(sub);
        }
        return subs;
    }

    public static bool Write(Guid scheme, PSetting s, bool ac, uint v)
    {
        IntPtr psc = P(scheme), pu = P(s.Sub), pg = P(s.Id);
        try
        {
            uint r = ac ? PowerWriteACValueIndex(IntPtr.Zero, psc, pu, pg, v) : PowerWriteDCValueIndex(IntPtr.Zero, psc, pu, pg, v);
            if (r != ERROR_SUCCESS) return false;
            // re-assert the scheme so a change to the active plan takes effect now
            IntPtr cur; if (PowerGetActiveScheme(IntPtr.Zero, out cur) == ERROR_SUCCESS) { Guid g = (Guid)Marshal.PtrToStructure(cur, typeof(Guid)); LocalFree(cur); if (g == scheme) { IntPtr a = P(scheme); try { PowerSetActiveScheme(IntPtr.Zero, a); } finally { F(a); } } }
            return true;
        }
        finally { F(psc); F(pu); F(pg); }
    }

    // powercfg handles create / export / delete / rename cleanly, and we already shell it elsewhere
    public static Guid Duplicate(Guid source)
    {
        string outp = Run("/duplicatescheme " + source.ToString("D"));
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(outp, "[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");
        return m.Success ? new Guid(m.Value) : Guid.Empty;
    }
    public static bool Export(Guid scheme, string path) { Run("/export \"" + path + "\" " + scheme.ToString("D")); return File.Exists(path); }
    public static void Delete(Guid scheme) { Run("/delete " + scheme.ToString("D")); }
    public static List<Guid> List()
    {
        List<Guid> g = new List<Guid>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(Run("/list"), "[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}")) g.Add(new Guid(m.Value));
        return g;
    }
    static string Run(string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("powercfg.exe", args); psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi)) { string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd(); p.WaitForExit(5000); return o; }
        }
        catch (Exception e) { Log.W("powercfg " + args + ": " + e.Message); return ""; }
    }
    public static string Short(Guid g) { string s = g.ToString(); return s.Substring(0, 8); }
}

// Plain-language explanations for power settings, keyed by the setting's GUID. Windows already ships a
// name + description for almost every setting (shown as "Technical"); this is the dead-simple version.
// Kind: 0 = plain rewrite of documented behaviour, 1 = my practical take (shown as "my note").
class PDoc
{
    public string Simple, Gaming; public int Kind;
    public PDoc(string s, int k, string g) { Simple = s; Kind = k; Gaming = g; }
}
static class PowerDocs
{
    static readonly Dictionary<Guid, PDoc> map = new Dictionary<Guid, PDoc>();
    static void A(string guid, int kind, string simple) { map[new Guid(guid)] = new PDoc(simple, kind, null); }
    static void A(string guid, int kind, string simple, string gaming) { map[new Guid(guid)] = new PDoc(simple, kind, gaming); }
    public static PDoc Get(Guid id) { PDoc d; return map.TryGetValue(id, out d) ? d : null; }

    static PowerDocs()
    {
        // ---- Processor power management
        A("893dee8e-2bef-41e0-89c6-b55d0929964c", 0, "How slow your CPU is allowed to run when it isn't busy, as a percent of full speed. Lower saves power and heat; higher keeps it ready to react instantly.", "Many set this to 100% so the CPU never downclocks mid-game. The trade-off is more heat and power use while idle.");
        A("bc5038f7-23e0-4960-96da-33abaf5935ec", 0, "The fastest your CPU is allowed to run, as a percent of full speed. 100% means no limit.", "Leave at 100%. Lowering it caps your CPU and costs FPS.");
        A("be337238-0d82-4146-a960-4f3749d470c7", 0, "Controls Turbo Boost - letting the CPU briefly run faster than its normal speed when something needs the power.", "Keep it on an 'Aggressive' mode for full speed. 'Disabled' locks out Turbo and loses performance.");
        A("45bcc044-d885-43e2-8605-ee0ec6e96b59", 0, "How eagerly the CPU reaches for Turbo Boost, from 0 (rarely) to 100 (whenever it can).", "100 for the snappiest response.");
        A("94d3a615-a899-4ac5-ae2b-e4d8f634367f", 0, "When the CPU gets hot: 'Active' speeds up the fans first, 'Passive' slows the CPU down first.", "'Active' keeps full speed and lets the fans deal with the heat.");
        A("5d76a2ca-e8c0-402f-a133-2158492d58ad", 1, "Stops the CPU cores from ever going into their low-power sleep states. Keeping them always awake can shave off tiny delays but runs much hotter and uses more power.", "Some chase latency by disabling idle, but it runs hot for little real gain. Leave enabled unless you're testing.");
        A("3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb", 0, "Lets the CPU slow itself down to save power or manage heat. Turning it off pushes it to hold full clocks.", "Off can help hold clocks, but the chip will still slow down if it gets too hot - that's a safety limit.");
        A("0cc5b647-c1df-4637-891a-dec35c318583", 0, "The fewest CPU cores Windows keeps awake. The rest can be 'parked' (put to sleep) when idle. 100% = never park any core.", "100% keeps every core awake so none has to wake up mid-game.");
        A("ea062031-0e34-4ff1-9b6d-eb1059334028", 0, "The most CPU cores Windows is allowed to keep awake. 100% = all of them.", "100% lets the game use every core.");
        A("06cadf0e-64ed-448a-8927-ce7bf90eb35d", 0, "How busy the CPU has to get before Windows ramps it up to a higher speed. Lower = speeds up sooner.");
        A("12a0ab44-fe28-4fa9-b3bd-4b64f44960a6", 0, "How quiet the CPU has to get before Windows slows it back down.");
        A("465e1f50-b610-473a-ab58-00d1077dc418", 1, "How Windows decides to raise CPU speed - 'Ideal' balances, 'Rocket' jumps straight to full speed.", "'Rocket' reaches full clocks fastest.");
        A("36687f9e-e3a5-4dbf-b1dc-15eb381c6863", 0, "Energy-vs-performance preference: 0 means go all-out for speed, 100 means save as much power as possible.", "Lower values favour performance.");
        A("75b0ae3f-bce0-45a7-8c89-c9611c25e100", 0, "A hard speed cap for the CPU, in MHz. 0 means no cap (full speed).", "Leave at 0 unless you're deliberately limiting the chip.");
        A("8baa4a8a-ea50-4b28-82d6-9e3b20d5a8e2", 1, "Lets the CPU manage its own speed in hardware instead of Windows steering it. Modern Intel/AMD chips do this well.", "Fine to leave on; your 14700KF handles its own boosting.");
        A("4b92d758-5811-4e3c-9f79-7f8e5a8b93f1", 1, "Deep tuning for how quickly the CPU drops into a lighter idle level. Almost no one needs to change this.");
        A("7b224883-b3cc-4d79-819f-8374152cbe7c", 1, "Deep tuning for how quickly the CPU climbs out of idle. Almost no one needs to change this.");
        A("7f2f5cfa-f10c-4823-b5e1-e93ae85f46b5", 1, "On chips with fast 'P' cores and efficient 'E' cores (like your 14700KF), this steers how work is shared between them.");
        A("93b8b6dc-0698-4d1c-9ee4-0644e900c85d", 1, "How Windows schedules work across your fast P-cores and efficient E-cores.");
        A("4d2b0152-7d5c-498b-88e2-34345392a2c5", 1, "How often (in ms) Windows re-checks whether to change CPU speed. Advanced; the default is fine.");

        // ---- Sleep
        A("29f6c1db-86da-48c5-9fdb-f2b67b1f44da", 0, "How long the PC sits with nothing happening before it goes to sleep. 0 = never sleep.");
        A("9d7815a6-7ee4-497e-8888-515a05f02364", 0, "How long before the PC saves everything to disk and fully powers down (hibernate). 0 = never.");
        A("94ac6d29-73ce-41a6-809f-6363ba21b47e", 0, "A sleep mode that also saves your work to disk, so nothing is lost if the power cuts out while asleep.");
        A("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d", 0, "Lets scheduled tasks (updates, maintenance) wake the PC from sleep on their own. Off = only you wake it.", "Off stops the PC waking itself up overnight.");
        A("7bc4a2f9-d8fc-4469-b07b-33eb785aaca0", 0, "After the PC wakes by itself (say, for an update), how long before it goes back to sleep.");
        A("abfc2519-3608-4c2a-94ea-171b0ed546ab", 0, "Whether sleep is allowed at all. Off removes Sleep completely.");

        // ---- USB
        A("48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 0, "Lets Windows quietly power down a USB device that looks idle to save energy. It can make a gaming mouse or keyboard briefly 'sleep' and cause a hitch.", "Turn OFF so your mouse and keyboard never nod off mid-game.");

        // ---- PCI Express
        A("ee12f906-d277-404b-b6da-e5fa1a576df5", 0, "Lets big parts like your graphics card and SSD drop into a low-power mode when idle. 'Off' keeps them fully awake for the lowest latency; the saving modes can add tiny delays.", "'Off' for the lowest latency.");

        // ---- Hard disk
        A("6738e2c4-e8a5-4a42-b16a-e040e769756e", 0, "Powers a drive down after it's been unused for this many minutes. 0 = never.", "0 avoids a drive spinning back up mid-session. Matters for hard drives, not SSDs.");
        A("0b2d69d7-a2a1-449c-9680-f91c70521c60", 0, "How hard SATA drives (SSD/HDD) try to save power when idle. 'Active' means no power saving and the quickest response.", "'Active' keeps SATA drives fully awake.");
        A("dab60367-53fe-4fbc-825e-521d069d2456", 1, "A gentler version of the SATA power-saving above, letting the drive ease into low-power states.");
        A("d639518a-e56f-4119-abfc-55b1eeca4e3e", 1, "How long your main NVMe SSD waits before dropping into a deeper sleep to save power. Higher (or 0) keeps it awake and quickest to respond.");
        A("d3d55efd-c1ff-424e-9dc3-441be7833010", 1, "Same idea as the primary NVMe timeout, for an even deeper sleep level.");

        // ---- Display
        A("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e", 0, "Turns the monitor off after this many idle minutes. 0 = never.");
        A("17aaa29b-8b43-4b94-aafe-35f64daaf1ee", 0, "Dims the screen after this many idle minutes to save power, before fully turning it off.");
        A("aded5e82-b909-4619-9949-f5d71dac0bcb", 0, "Screen brightness level.");
        A("fbd9aa66-9553-4097-ba44-ed6e9d65eab8", 0, "Lets a light sensor auto-adjust brightness to the room. Off = fixed brightness.");

        // ---- Power buttons and lid
        A("7648efa3-dd9c-4e3e-b566-50f929386280", 0, "What pressing the physical power button does - shut down, sleep, hibernate, or nothing.");
        A("96996bc0-ad50-47ec-923b-6f41874dd9eb", 0, "What pressing a dedicated sleep button does.");
        A("5ca83367-6e45-459f-a27b-476b1d01c936", 0, "On a laptop, what closing the lid does.");
        A("a7066653-8d6c-40a8-910e-a1f54b84c7e5", 0, "What the Start-menu power button is set to do by default.");

        // ---- Multimedia
        A("10778347-1370-4ee0-8bbd-33bdacaade49", 0, "While playing video, lean toward better picture quality or toward saving power.");
        A("03680956-93bc-4294-bba6-4e0f09bb717f", 0, "Whether the PC is allowed to sleep while other devices are streaming media from it.");
        A("34c7b99f-9a6d-4b3c-8dc7-b6693b78cef4", 0, "How the PC optimises video playback when it's running on battery vs plugged in.");

        // ---- Wireless
        A("12bbebe6-58d6-4636-95bb-3217ef867c1a", 0, "How much the Wi-Fi card saves power. 'Maximum Performance' keeps it fully awake for the lowest latency.", "'Maximum Performance' if you ever game on Wi-Fi.");

        // ---- Idle Resiliency
        A("d502f7ee-1dc7-4efd-a55d-f04b6f5c0545", 1, "A very deep low-power idle state. CuteOS turns this off so the system doesn't take a moment to 'wake up'.");

        // ---- Graphics
        A("dd848b2a-6b6e-41bd-a7e4-33cf0b6c8f6c", 1, "Which GPU Windows prefers for apps by default on systems with more than one.");

        // ---- Battery (laptops)
        A("637ea02f-bbcb-4015-8e2c-a1c7b9c0b546", 0, "What the PC does when the battery hits the critical level - sleep, hibernate or shut down.");
        A("8183ba9a-e910-48da-8769-14ae6dc1170a", 0, "The battery percent Windows treats as 'low' and warns you.");
        A("9a66d8d7-4ff7-4ef9-b5a2-5a326ca2a469", 0, "The battery percent Windows treats as 'critical' and takes action.");
    }
}

// one selectable row in the settings list: name (+ hidden badge) and the current value
class PRow : Control
{
    public readonly PowerCfg.PSetting S; bool sel, hover; public bool Ac = true;
    public event EventHandler Picked;
    public PRow(PowerCfg.PSetting s, int w)
    {
        S = s; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(w, 42); BackColor = Theme.Card; Cursor = Cursors.Hand;
    }
    public bool Selected { get { return sel; } set { sel = value; Invalidate(); } }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { if (Picked != null) Picked(this, EventArgs.Empty); base.OnClick(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        RectangleF r = new RectangleF(2, 2, Width - 4, Height - 4);
        using (GraphicsPath p = Theme.Round(r, 7))
        {
            if (sel) using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width + 1, r.Height), Color.FromArgb(70, Theme.Low), Color.FromArgb(70, Theme.Accent), 0f)) g.FillPath(b, p);
            else if (hover) using (SolidBrush b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
        }
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font f = Ui.Reg(9.5f)) using (SolidBrush b = new SolidBrush(sel ? Color.White : Theme.Text)) g.DrawString(S.Name, f, b, new RectangleF(12, 0, Width - 150, Height), sf);
        if (S.Hidden) using (Font f = Ui.Reg(7f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString("hidden", f, b, 12, Height - 15);
        string val = S.Show(Ac ? S.Ac : S.Dc);
        sf.Alignment = StringAlignment.Far;
        using (Font f = Ui.Semi(9f)) using (SolidBrush b = new SolidBrush(sel ? Color.White : Theme.Accent2)) g.DrawString(val, f, b, new RectangleF(Width - 150, 0, 138, Height), sf);
    }
}

class PowerForm : PWindow
{
    Guid scheme; string role; bool isNew, ac = true; string newName = "";
    List<PowerCfg.PSub> model; PowerCfg.PSub grp; PowerCfg.PSetting sel;
    readonly ListBox groups = new ListBox(); readonly Panel rows = new Panel();
    PSeg planSeg, acSeg; Label title, src, simple, gaming, tech, techHdr; Panel editHost; VButton enumBtn; PInput numBox; Label numHint, valDesc; Label statusL;
    int gHover = -1;

    public PowerForm() : this(PickInitial(), InitRole()) { }
    static Guid PickInitial() { if (Power.Exists(Power.LowGuid)) return new Guid(Power.LowGuid); IntPtr p; if (Power_GetActive(out p)) { Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid)); return g; } return new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"); }
    static string InitRole() { return Power.Exists(Power.LowGuid) ? "gaming" : "other"; }
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    static bool Power_GetActive(out IntPtr p) { return PowerGetActiveScheme(IntPtr.Zero, out p) == 0; }

    public PowerForm(Guid initial, string initialRole) : base("Power plans", "Every Windows power setting in plain words. Edits apply to the chosen plan straight away.", 1040, 728, true)
    {
        scheme = initial; role = initialRole;
        // top strip
        Ui.Text(this, "Plan", 22, 86, Theme.Muted, 8f, false);
        planSeg = new PSeg(this, new string[] { "YURI", "New\u2026" }, 0, 20, 104, 300);
        planSeg.Changed += delegate { PlanPick(); };
        Ui.Text(this, "Power source", 360, 86, Theme.Muted, 8f, false);
        acSeg = new PSeg(this, new string[] { "Plugged in", "On battery" }, 0, 358, 104, 240);
        acSeg.Changed += delegate { ac = acSeg.Selected == 0; foreach (Control c in rows.Controls) { PRow pr = c as PRow; if (pr != null) { pr.Ac = ac; pr.Invalidate(); } } if (sel != null) ShowSetting(sel); };
        statusL = Ui.Wrap(this, PlanName(), 612, 92, 300, 40, Theme.Muted, 8.5f);

        // groups (left)
        PCard lc = new PCard(this, "", 20, 150, 232, 500);
        groups.BorderStyle = BorderStyle.None; groups.BackColor = Theme.Card; groups.ForeColor = Theme.Text; groups.Font = Ui.Reg(9.5f);
        groups.DrawMode = DrawMode.OwnerDrawFixed; groups.ItemHeight = 34; groups.IntegralHeight = false; groups.SetBounds(8, 8, 216, 484);
        groups.DrawItem += DrawGroup; groups.SelectedIndexChanged += delegate { if (groups.SelectedIndex >= 0 && model != null) ShowGroup(model[groups.SelectedIndex]); };
        groups.MouseMove += delegate(object s, MouseEventArgs e) { int i = groups.IndexFromPoint(e.Location); if (i != gHover) { gHover = i; groups.Invalidate(); } };
        groups.MouseLeave += delegate { gHover = -1; groups.Invalidate(); };
        groups.HandleCreated += delegate { Ui.DarkScroll(groups); };
        lc.Controls.Add(groups);

        // settings (centre)
        PCard cc = new PCard(this, "Settings", 264, 150, 456, 500);
        rows.SetBounds(8, 34, 440, 458); rows.BackColor = Theme.Card; rows.AutoScroll = true;
        rows.HandleCreated += delegate { Ui.DarkScroll(rows); };
        cc.Controls.Add(rows);

        // docs + editor (right)
        PCard rc = new PCard(this, "What it does", 732, 150, 288, 500);
        title = Ui.Wrap(rc, "", 16, 40, 256, 44, Theme.Text, 11f); title.Font = Ui.Semi(11f);
        src = Ui.Text(rc, "", 16, 86, Theme.Accent2, 7.5f, true);
        simple = Ui.Wrap(rc, "", 16, 108, 258, 92, Theme.Text, 9.5f);
        gaming = Ui.Wrap(rc, "", 16, 206, 258, 60, Theme.Low, 9f);
        editHost = new Panel(); editHost.SetBounds(16, 270, 258, 86); editHost.BackColor = Theme.Card; rc.Controls.Add(editHost);
        valDesc = Ui.Wrap(rc, "", 16, 360, 258, 54, Theme.Muted, 8.5f);
        techHdr = Ui.Text(rc, "Technical (Windows)", 16, 418, Theme.Muted, 7.5f, true);
        tech = Ui.Wrap(rc, "", 16, 436, 258, 54, Theme.Muted, 8.5f);
        enumBtn = new VButton(); enumBtn.Compact = true; enumBtn.SetBounds(0, 26, 258, 34); enumBtn.Click += delegate { EnumMenu(); }; editHost.Controls.Add(enumBtn);
        numBox = new PInput(editHost, "", 0, 26, 150, 34, false); numBox.Box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { CommitNum(); e.SuppressKeyPress = true; } }; numBox.Box.LostFocus += delegate { CommitNum(); };
        numHint = Ui.Text(editHost, "", 160, 36, Theme.Muted, 8.5f, false);
        Ui.Text(editHost, "Value", 0, 6, Theme.Muted, 8f, false);

        // footer
        Ui.Button(this, "Export .pow\u2026", 20, 666, 150, 38, false, delegate { DoExport(); });
        Ui.Button(this, "Send to GitHub\u2026", 180, 666, 170, 38, false, delegate { DoSend(); });
        Ui.Button(this, "Done", 916, 666, 104, 38, true, delegate { Close(); });

        Load += delegate { LoadModel(); };
        Finish();
        groups.ItemHeight = (int)(34 * Dpi);
    }

    string PlanName() { string n = Power.Name(scheme.ToString("D")); return (n.Length > 0 ? n : "plan") + "  \u00b7  " + scheme.ToString("D").Substring(0, 8); }
    // warms the settings list in the background so the page opens instantly (called once after CuteTool starts)
    public static void Prewarm() { try { PowerCfg.ReadCached(PickInitial()); } catch { } }
    int loadTok;
    void LoadModel()
    {
        int tok = ++loadTok; Guid sch = scheme;
        List<PowerCfg.PSub> have = PowerCfg.Cached(sch);
        if (have != null) { try { PowerCfg.RefreshValues(sch, have); } catch { } ApplyModel(have); return; }
        statusL.Text = "Reading power settings...";
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            List<PowerCfg.PSub> r = null;
            try { r = PowerCfg.ReadCached(sch); } catch { }
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke((MethodInvoker)delegate { if (tok == loadTok && !IsDisposed) ApplyModel(r ?? new List<PowerCfg.PSub>()); }); } catch { }
        });
    }
    void ApplyModel(List<PowerCfg.PSub> m)
    {
        model = m;
        groups.BeginUpdate(); groups.Items.Clear();
        foreach (PowerCfg.PSub s in model) groups.Items.Add(s.Name);
        groups.EndUpdate();
        statusL.Text = PlanName();
        if (model.Count > 0) { groups.SelectedIndex = 0; }
    }
    void PlanPick()
    {
        int i = planSeg.Selected;
        if (i == 0) { if (!Power.Exists(Power.LowGuid)) { statusL.Text = "No CuteOS gaming plan on this PC."; return; } scheme = new Guid(Power.LowGuid); role = "gaming"; isNew = false; }
        else { NewPlan(); return; }
        LoadModel();
    }
    void NewPlan()
    {
        using (NameForm nf = new NameForm())
            if (nf.ShowDialog(this) == DialogResult.OK && nf.Value.Length > 0)
            {
                Guid baseG = Power.Exists(Power.LowGuid) ? new Guid(Power.LowGuid) : scheme;
                Guid g = PowerCfg.Duplicate(baseG);
                if (g == Guid.Empty) { statusL.Text = "Couldn't create the plan."; return; }
                Power.Rename(g, nf.Value, "Made in CuteTool");
                scheme = g; role = "new"; isNew = true; newName = nf.Value; LoadModel();
            }
            else planSeg.Selected = 0;
    }
    void DrawGroup(object s, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (SolidBrush bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);
        bool sl = (e.State & DrawItemState.Selected) != 0;
        RectangleF r = new RectangleF(e.Bounds.X + 3, e.Bounds.Y + 2, e.Bounds.Width - 6, e.Bounds.Height - 4);
        if (sl) using (GraphicsPath p = Theme.Round(r, 7)) using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width + 1, r.Height), Theme.Low, Theme.Accent, 0f)) g.FillPath(b, p);
        else if (e.Index == gHover) using (GraphicsPath p = Theme.Round(r, 7)) using (SolidBrush b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (SolidBrush tb = new SolidBrush(sl ? Color.White : Theme.Text)) g.DrawString(groups.Items[e.Index].ToString(), groups.Font, tb, new RectangleF(r.X + 10, r.Y, r.Width - 14, r.Height), sf);
    }
    void ShowGroup(PowerCfg.PSub sub)
    {
        grp = sub; rows.SuspendLayout(); rows.Controls.Clear();
        int y = 0, w = rows.ClientSize.Width - 4;
        foreach (PowerCfg.PSetting s in sub.Settings)
        {
            PRow row = new PRow(s, w); row.Ac = ac; row.Location = new Point(0, y); row.Picked += delegate(object o, EventArgs e) { Select((PRow)o); };
            rows.Controls.Add(row); y += 44;
        }
        rows.ResumeLayout(); rows.AutoScrollPosition = new Point(0, 0);
        if (sub.Settings.Count > 0) { Select((PRow)rows.Controls[0]); }
    }
    void Select(PRow row) { foreach (Control c in rows.Controls) { PRow pr = c as PRow; if (pr != null) pr.Selected = pr == row; } sel = row.S; ShowSetting(sel); }

    void ShowSetting(PowerCfg.PSetting s)
    {
        title.Text = s.Name;
        PDoc d = PowerDocs.Get(s.Id);
        if (d != null) { simple.Text = d.Simple; src.Text = d.Kind == 0 ? "PLAIN LANGUAGE" : "MY NOTE"; }
        else if (s.Desc.Length > 0) { simple.Text = s.Desc; src.Text = "FROM WINDOWS"; }
        else { simple.Text = "No description is available for this setting. It's an advanced one most people never change."; src.Text = "UNDOCUMENTED"; }
        gaming.Text = d != null && d.Gaming != null ? "For gaming: " + d.Gaming : "";
        tech.Text = s.Desc; techHdr.Visible = s.Desc.Length > 0;
        uint cur = ac ? s.Ac : s.Dc;
        if (s.Numericish())
        {
            enumBtn.Visible = false; numBox.Visible = true; numHint.Visible = true;
            uint min = s.IsRange ? s.Min : (s.Vals.Count > 0 ? s.Vals[0].Value : 0);
            uint max = s.IsRange ? s.Max : (s.Vals.Count > 0 ? s.Vals[s.Vals.Count - 1].Value : 0);
            numBox.Text = s.RawOf(cur).ToString(); numHint.Text = min + " - " + max + s.Units2;
            valDesc.Text = "";
        }
        else
        {
            enumBtn.Visible = true; numBox.Visible = false; numHint.Visible = false;
            int idx = (int)cur; enumBtn.Text = (idx >= 0 && idx < s.Vals.Count ? s.Vals[idx].Name : "Value " + cur) + "   \u25be";
            valDesc.Text = idx >= 0 && idx < s.Vals.Count ? s.Vals[idx].Desc : "";
        }
    }
    void EnumMenu()
    {
        if (sel == null) return;
        ContextMenuStrip m = new ContextMenuStrip(); m.ShowImageMargin = false; m.ShowCheckMargin = true;
        uint cur = ac ? sel.Ac : sel.Dc;
        for (int i = 0; i < sel.Vals.Count; i++)
        {
            int idx = i; ToolStripMenuItem it = new ToolStripMenuItem(sel.Vals[i].Name.Length > 0 ? sel.Vals[i].Name : "Value " + sel.Vals[i].Value);
            it.Checked = i == (int)cur; it.Click += delegate { SetValue((uint)idx); };
            m.Items.Add(it);
        }
        Ui.StyleMenu(m); m.Show(enumBtn, new Point(0, enumBtn.Height));
    }
    void CommitNum()
    {
        if (sel == null || !numBox.Visible) return;
        uint v; if (!uint.TryParse(numBox.Text.Trim(), out v)) { ShowSetting(sel); return; }
        if (sel.IsRange) { if (v < sel.Min) v = sel.Min; if (v > sel.Max) v = sel.Max; SetValue(v); }
        else SetValue(sel.IndexFor(v));
    }
    void SetValue(uint v)
    {
        if (!PowerCfg.Write(scheme, sel, ac, v)) { statusL.Text = "Couldn't write that value."; return; }
        if (ac) sel.Ac = v; else sel.Dc = v;
        ShowSetting(sel);
        foreach (Control c in rows.Controls) { PRow pr = c as PRow; if (pr != null && pr.S == sel) pr.Invalidate(); }
        statusL.Text = "Saved. " + PlanName();
    }
    void DoExport()
    {
        using (SaveFileDialog sfd = new SaveFileDialog())
        {
            sfd.Filter = "Power plan (*.pow)|*.pow"; sfd.FileName = SafeName() + ".pow";
            if (sfd.ShowDialog(this) == DialogResult.OK) statusL.Text = PowerCfg.Export(scheme, sfd.FileName) ? "Exported." : "Export failed.";
        }
    }
    string SafeName() { string n = Power.Name(scheme.ToString("D")); if (n.Length == 0) n = "plan"; foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '-'); return n; }
    void DoSend()
    {
        using (SendForm sf = new SendForm(role, SafeName()))
            if (sf.ShowDialog(this) == DialogResult.OK)
            {
                statusL.Text = "Sending to GitHub\u2026";
                string err = GitHubPlans.Send(scheme, sf.Target, sf.PlanTitle, sf.Note);
                statusL.Text = err.Length == 0 ? "Sent - a new CuteOS release is building on GitHub." : err;
            }
    }
}

// tiny themed prompt for a new plan's name
class NameForm : PWindow
{
    PInput box; public string Value = "";
    public NameForm() : base("New power plan", "It starts as a copy of your gaming plan.", 420, 230, false)
    {
        box = new PInput(this, "", 24, 96, 372, 36, false); box.Cue = "Name for the new plan";
        Ui.Button(this, "Cancel", 190, 170, 100, 36, false, delegate { DialogResult = DialogResult.Cancel; });
        Ui.Button(this, "Create", 300, 170, 96, 36, true, delegate { Value = box.Text.Trim(); DialogResult = DialogResult.OK; });
        Finish();
    }
}

// builds the GitHub commit that ships an edited/created plan into CuteOS (one commit on main -> the
// repo's release workflow then publishes the new version). Can't be exercised in CI (it writes to the
// real repo), so it's defensive and reports every failure in plain words.
static class GitHubPlans
{
    public static string Send(Guid scheme, string target, string title, string note)
    {
        try
        {
            if (!GitHub.HasToken) return "No GitHub token saved yet - add one in GitHub updates first.";
            string tmp = Path.Combine(Path.GetTempPath(), "cuteos-send.pow");
            if (File.Exists(tmp)) File.Delete(tmp);
            if (!PowerCfg.Export(scheme, tmp)) return "Couldn't export the plan to a .pow file.";
            byte[] pow = File.ReadAllBytes(tmp); File.Delete(tmp);

            string conf = GitHub.RawText("cuteos", "playbook.conf");
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(conf, "<Version>(\\d+)\\.(\\d+)\\.(\\d+)</Version>");
            if (!m.Success) return "Couldn't read the CuteOS version from playbook.conf.";
            string ver = m.Groups[1].Value + "." + m.Groups[2].Value + "." + (int.Parse(m.Groups[3].Value) + 1);
            string newConf = conf.Substring(0, m.Index) + "<Version>" + ver + "</Version>" + conf.Substring(m.Index + m.Length);

            string path, role;
            if (target == "gaming") { path = "Executables/CuteOS_Low_Latency.pow"; role = "gaming (Low Latency) plan"; }
            else if (target == "desktop") { path = "Executables/CuteOS_Desktop.pow"; role = "desktop (Quiet) plan"; }
            else { path = "Executables/plans/" + Slug(title) + ".pow"; role = "extra plan \"" + title + "\""; }

            string log = "# CuteOS " + ver + "\r\n\r\n- Power plan: " + (target == "alongside" ? "added the " : "updated the ") + role + " from CuteTool's power plan editor.\r\n";
            if (note.Length > 0) log += "- " + note + "\r\n";

            string[] paths = { path, "playbook.conf", "Executables/PUPPYTOOL/version.txt", "Documentation/CHANGELOG-" + ver + ".md" };
            byte[][] blobs = { pow, Encoding.UTF8.GetBytes(newConf), Encoding.UTF8.GetBytes(ver + "\n"), Encoding.UTF8.GetBytes(log) };
            string msg = "CuteOS " + ver + ": " + (target == "alongside" ? ("add power plan \"" + title + "\"") : ("update " + role)) + " (CuteTool editor)";
            return GitHub.Commit("cuteos", paths, blobs, msg);
        }
        catch (Exception ex) { Log.W("send plan: " + ex); return ex.Message; }
    }
    static string Slug(string s)
    {
        StringBuilder sb = new StringBuilder();
        foreach (char c in (s ?? "").ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) ? c : '-');
        string o = sb.ToString(); while (o.Contains("--")) o = o.Replace("--", "-"); o = o.Trim('-');
        return o.Length > 0 ? o : "plan";
    }
}

// asks where the plan should go, then warns it will cut a release
class SendForm : PWindow
{
    readonly string[] map; PSeg seg; PInput tb, nb;
    public string Target = "alongside", PlanTitle = "", Note = "";
    public SendForm(string role, string defaultTitle) : base("Send to GitHub", "Commits to the CuteOS repo (main) and publishes a new CuteOS release.", 470, 360, false)
    {
        TopMost = true;
        string[] opts;
        if (role == "gaming") { opts = new string[] { "Replace the gaming plan", "Add as a new plan" }; map = new string[] { "gaming", "alongside" }; }
        else if (role == "desktop") { opts = new string[] { "Replace the desktop plan", "Add as a new plan" }; map = new string[] { "desktop", "alongside" }; }
        else { opts = new string[] { "Add as a new plan", "Replace gaming", "Replace desktop" }; map = new string[] { "alongside", "gaming", "desktop" }; }
        Ui.Text(this, "What to do", 24, 86, Theme.Muted, 8f, false);
        seg = new PSeg(this, opts, 0, 24, 104, 422);
        Ui.Text(this, "Plan name on GitHub", 24, 150, Theme.Muted, 8f, false);
        tb = new PInput(this, defaultTitle, 24, 168, 422, 34, false);
        Ui.Text(this, "Changelog note (optional)", 24, 210, Theme.Muted, 8f, false);
        nb = new PInput(this, "", 24, 228, 422, 34, false); nb.Cue = "e.g. lowered idle timeouts for less latency";
        Ui.Wrap(this, "New installs of CuteOS will use this plan. A new version is published right after.", 24, 272, 422, 34, Theme.Low, 8.5f);
        Ui.Button(this, "Cancel", 230, 312, 100, 36, false, delegate { DialogResult = DialogResult.Cancel; });
        Ui.Button(this, "Send & release", 338, 312, 108, 36, true, delegate { Target = map[seg.Selected]; PlanTitle = tb.Text.Trim(); Note = nb.Text.Trim(); DialogResult = DialogResult.OK; });
        Finish();
    }
}

// Native, on-demand screenshot capture with direct clipboard output. No resident worker or external runtime.
static class PuppyScreenshot
{
    const int WM_HOTKEY = 0x0312, WM_CAPTURE = 0x8001, HOTKEY_ID = 0x5050;
    const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    const int VK_S = 0x53, VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008, MOD_NOREPEAT = 0x4000;
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr GetModuleHandle(string moduleName);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public UIntPtr extraInfo;
    }
    delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    public sealed class Hotkey : NativeWindow, IDisposable
    {
        readonly Action callback;
        readonly LowLevelKeyboardProc hookCallback;
        IntPtr keyboardHook;
        bool sDown;
        public bool Registered { get; private set; }
        public bool UsingKeyboardHook { get; private set; }

        public Hotkey(Action action)
        {
            callback = action;
            CreateHandle(new CreateParams());
            Registered = RegisterHotKey(Handle, HOTKEY_ID, MOD_WIN | MOD_SHIFT | MOD_NOREPEAT, (uint)Keys.S);
            if (!Registered)
            {
                // Windows reserves Win+Shift+S for Snipping Tool on many systems.
                // If RegisterHotKey loses that registration race, intercept only this
                // exact chord with a low-level hook and leave every other key untouched.
                hookCallback = HookProc;
                keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, hookCallback, GetModuleHandle(null), 0);
                UsingKeyboardHook = keyboardHook != IntPtr.Zero;
                Registered = UsingKeyboardHook;
            }
        }

        IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int message = wParam.ToInt32();
                KBDLLHOOKSTRUCT key = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if (message == WM_KEYUP || message == WM_SYSKEYUP)
                {
                    if (key.vkCode == VK_S) sDown = false;
                }
                else if (message == WM_KEYDOWN || message == WM_SYSKEYDOWN)
                {
                    if (key.vkCode == VK_S &&
                        (((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0) ||
                         ((GetAsyncKeyState(VK_RWIN) & 0x8000) != 0)))
                    {
                        bool shift = (GetAsyncKeyState(VK_LSHIFT) & 0x8000) != 0 ||
                                     (GetAsyncKeyState(VK_RSHIFT) & 0x8000) != 0;
                        if (shift)
                        {
                            if (!sDown)
                            {
                                sDown = true;
                                PostMessage(Handle, WM_CAPTURE, IntPtr.Zero, IntPtr.Zero);
                            }
                            return (IntPtr)1; // prevent the Windows Snipping Tool from also opening
                        }
                    }
                }
            }
            return CallNextHookEx(keyboardHook, code, wParam, lParam);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CAPTURE)
            {
                if (callback != null) callback();
                return;
            }
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (callback != null) callback();
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                if (Registered && !UsingKeyboardHook) UnregisterHotKey(Handle, HOTKEY_ID);
                if (keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(keyboardHook);
                keyboardHook = IntPtr.Zero;
                Registered = false;
                DestroyHandle();
            }
        }
    }

    public static void Capture()
    {
        try
        {
            Rectangle bounds = SystemInformation.VirtualScreen;
            if (bounds.Width < 2 || bounds.Height < 2) return;
            Bitmap shot = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(shot))
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            new SelectForm(shot).Show();
        }
        catch (Exception ex) { MessageBox.Show("CuteTool could not capture the screen:\\r\\n" + ex.Message, "CUTETOOL Screenshot", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    sealed class SelectForm : Form
    {
        readonly Bitmap shot;
        Point start, current;
        bool dragging;
        public SelectForm(Bitmap image)
        {
            shot = image;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            ShowInTaskbar = false; TopMost = true; Cursor = Cursors.Cross; KeyPreview = true;
            DoubleBuffered = true;
            KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                start = e.Location; current = e.Location; dragging = true; Invalidate();
            };
            MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!dragging) return; current = e.Location; Invalidate();
            };
            MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (!dragging || e.Button != MouseButtons.Left) return;
                dragging = false; current = e.Location;
                Rectangle r = Rect(start, current);
                if (r.Width < 4 || r.Height < 4) { Invalidate(); return; }
                Bitmap crop = shot.Clone(r, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                Hide(); Close();
                try
                {
                    Clipboard.SetImage(crop);
                    Log.W("screenshot: selected capture copied directly to clipboard (" + crop.Width + "x" + crop.Height + ")");
                }
                catch (Exception ex)
                {
                    Log.W("screenshot clipboard: " + ex.Message);
                    MessageBox.Show("CuteTool could not copy the screenshot to the clipboard:\r\n" + ex.Message, "CUTETOOL Screenshot", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally { crop.Dispose(); }
            };
            FormClosed += delegate { if (shot != null) shot.Dispose(); };
        }
        static Rectangle Rect(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X,b.X), Math.Min(a.Y,b.Y), Math.Max(a.X,b.X), Math.Max(a.Y,b.Y));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImageUnscaled(shot, 0, 0);
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(105, 0, 0, 0))) e.Graphics.FillRectangle(shade, ClientRectangle);
            if (dragging)
            {
                Rectangle r = Rect(start, current);
                if (r.Width > 0 && r.Height > 0)
                {
                    e.Graphics.DrawImage(shot, r, r, GraphicsUnit.Pixel);
                    using (Pen p = new Pen(Color.FromArgb(190, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B), 2)) e.Graphics.DrawRectangle(p, r);
                    using (SolidBrush b = new SolidBrush(Color.White))
                        e.Graphics.DrawString(r.Width + " × " + r.Height, Font, b, r.Left, Math.Max(0, r.Top - 22));
                }
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Color.White))
                using (Font f = new Font("Segoe UI", 13, FontStyle.Regular))
                    e.Graphics.DrawString("Drag to capture  •  Esc to cancel", f, b, 24, 24);
            }
            base.OnPaint(e);
        }
    }


}

class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray = new NotifyIcon();
    PuppyScreenshot.Hotkey screenshotHotkey;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    Config cfg = Config.Load();
    RpcSettings rpc = RpcSettings.Load();
    readonly DateTime appStart = DateTime.Now;
    Hud hud;
    Icon icoLow, icoDesk;
    ContextMenuStrip menu;
    public void ShowMenu() { if (menu != null) menu.Show(Cursor.Position); }
    DateTime lastGame = DateTime.MinValue;
    volatile bool plansReady;   // 3.40.51: no plan switching until both plans are checked / created at start
    ToolStripMenuItem mLow, mStatus;
    static readonly string Dir = Path.Combine(Config.Root, "PUPPYTOOL");

    public void ReloadAppearance(bool force,string page)
    {
        string style=Look.Get("cutetool.style","Seaside");
        if(hud==null||hud.IsDisposed||(!force&&Theme.Style==style))return;
        try{hud.BeginInvoke((MethodInvoker)delegate{
            if(hud==null||hud.IsDisposed)return;Hud previous=hud;
            Theme.SelectStyle(style);TrayHost.RefreshAppearance();
            Icon oldLow=icoLow,oldDesk=icoDesk;icoLow=MakeIcon(Theme.Low);icoDesk=MakeIcon(Theme.Desk);
            if(tray!=null)tray.Icon=tray.Icon==oldDesk?icoDesk:icoLow;
            oldLow.Dispose();oldDesk.Dispose();
            hud=new Hud(this);hud.Bounds=previous.Bounds;
            bool show=previous.Visible;previous.Hide();previous.Dispose();
            if(show){hud.Show();hud.Go(page);lock(scriptGate){if(scriptMessage.Length>0)hud.ScriptStatus(scriptMessage,scriptLogPath,scriptError);}}
        });}catch(InvalidOperationException){}
    }

    public TrayApp()
    {
        // 3.24.7: undo the High priority Thread boost gave to something that isn't a game (not a game)
        GameDetect.UserIgnore = cfg.NotGames;
        List<string> wrong = new List<string>();
        foreach (string g in cfg.HighGames) if (GameDetect.Ignored(g, "")) { Booster.SetGameHigh(g, false); wrong.Add(g); Log.W("thread boost: High priority removed from " + g + " (not a game)"); }
        if (wrong.Count > 0) { foreach (string g in wrong) cfg.HighGames.Remove(g); cfg.Save(); }
        cfg.Mode = "LowLatency";
        Power.EnsureLowName();
        icoLow = MakeIcon(Theme.Low); icoDesk = MakeIcon(Theme.Desk);
        Motion.Suppress = delegate { return activeGame.Length > 0 || (hud != null && (!hud.Visible || hud.WindowState == FormWindowState.Minimized || !Hud.OwnWindowInFront())); };
        hud = new Hud(this);
        Look.Applied += delegate { ReloadAppearance(false,"look"); };
        // Hardware Hub: re-apply validated GPU tuning (or undo it after a crash), then watch it while it's being tested
        SynchronizationContext hwUi = SynchronizationContext.Current;
        HwGpu.Startup(delegate(string msg) { if (hwUi != null) hwUi.Post(delegate { Balloon(msg); }, null); }, delegate { return activeGame.Length > 0; });
        // update health check: the installer waits for this line (version|time) after an update and rolls back without it
        healthTimer = new System.Threading.Timer(delegate
        {
            try { File.WriteAllText(Path.Combine(Config.Root, "health.txt"), File.ReadAllText(Path.Combine(Dir, "version.txt")).Trim() + "|" + DateTime.UtcNow.ToString("o")); } catch (Exception ex) { Log.W("health marker: " + ex.Message); }
        }, null, 15000, Timeout.Infinite);
        HwRamTuner.Startup(delegate(string msg) { if (hwUi != null) hwUi.Post(delegate { Balloon(msg); }, null); }, delegate { return activeGame.Length > 0; });
        ContextMenuStrip m = new ContextMenuStrip();
        m.ForeColor = Theme.Text; m.ShowImageMargin = false; m.ShowCheckMargin = true;   // the tick shows the current mode
        mStatus = Item(m, "CUTETOOL", null); mStatus.Enabled = false;
        m.Items.Add(new ToolStripSeparator());
        mLow = Item(m, "YURI", delegate { SetMode("LowLatency"); });
        m.Items.Add(new ToolStripSeparator());
        Item(m, "Power plans...", delegate { hud.ShowTool("power"); });
        m.Items.Add(new ToolStripSeparator());
        Item(m, "Open CUTETOOL", delegate { ShowHud(); });
        Item(m, "Screenshot  (Win + Shift + S)", delegate { PuppyScreenshot.Capture(); });
        Item(m, "Repair CuteOS", delegate { Action("repair"); });
        Item(m, "Re-test timer resolution", delegate { RunTimerTest(); });
        Item(m, "Network test - lowest-latency adapter values (10-20 min)", delegate { RunNetTest(false); });
        Item(m, "GitHub updates...", delegate { hud.ShowTool("updates"); });
        Item(m, "Roll back CuteTool", delegate
        {
            string prev = Path.Combine(Config.Root, @"PUPPYTOOL.prev\Install-PUPPYTOOL.ps1");
            if (!File.Exists(prev)) { Balloon("No previous version saved yet."); return; }
            Ps(prev, "-FromUpdate -Rollback", false);
        });
        Item(m, "Clean now", delegate { Action("clean"); });
        ToolStripMenuItem profMenu = new ToolStripMenuItem("Discord presence profile"); profMenu.ForeColor = Theme.Text;
        profMenu.DropDownOpening += delegate
        {
            profMenu.DropDownItems.Clear();
            foreach (string pn in RpcProfiles.Names()) { string name = pn; ToolStripMenuItem it = new ToolStripMenuItem(name, null, delegate { RpcProfiles.Apply(rpc, name); SaveRpc(); Balloon("Presence profile: " + name); }); it.Checked = rpc.Profile == name; it.ForeColor = Theme.Text; profMenu.DropDownItems.Add(it); }
            if (profMenu.DropDownItems.Count == 0) { ToolStripMenuItem none = new ToolStripMenuItem("No profiles yet (Discord > Presence extras)"); none.Enabled = false; profMenu.DropDownItems.Add(none); }
            Ui.StyleMenu(profMenu.DropDown);
        };
        m.Items.Add(profMenu);
        ToolStripMenuItem strm = new ToolStripMenuItem("Streamer privacy mode", null, delegate { Balloon(Streamer.Set(!Streamer.On)); }); strm.ForeColor = Theme.Text; m.Opening += delegate { strm.Checked = Streamer.On; }; m.Items.Add(strm);
        m.Items.Add(WinMenu.Build(this, delegate(string t) { Balloon(t); }));
        ToolStripMenuItem awakeItem = Item(m, "Keep awake (no sleep)", delegate { if (PowerTimer.KeepingAwake) PowerTimer.AwakeOff(); else PowerTimer.AwakeOn(0); });
        m.Opening += delegate { awakeItem.Checked = PowerTimer.KeepingAwake; };
        // Windows feature-update lock (3.40.49): stays on the installed version by default; a lock CuteTool didn't set is never changed
        ToolStripMenuItem pin = new ToolStripMenuItem("Windows version lock");
        ToolStripMenuItem pinOn = new ToolStripMenuItem("Stay on the installed version", null, delegate { Ps(Path.Combine(Dir, "PUPPYTOOL-Repair.ps1"), "-FeaturePin installed", false); });
        ToolStripMenuItem pinOff = new ToolStripMenuItem("Off - allow feature updates", null, delegate { Ps(Path.Combine(Dir, "PUPPYTOOL-Repair.ps1"), "-FeaturePin off", false); });
        pin.DropDownItems.Add(pinOn); pin.DropDownItems.Add(pinOff);
        pin.DropDownOpening += delegate { string v = Config.Extra("windowsPin"); bool off = v == "off"; pinOff.Checked = off; pinOn.Checked = !off; };
        m.Items.Add(pin); Ui.StyleMenu(pin.DropDown);
        m.Items.Add(new ToolStripSeparator());
        Item(m, "Exit CUTETOOL until next sign-in", delegate { Program.IntentionalExit = true; if (Booster.Active) Booster.Stop(); tray.Visible = false; Application.Exit(); });
        Application.ApplicationExit += delegate { if (screenshotHotkey != null) screenshotHotkey.Dispose(); if (Booster.Active) Booster.Stop(); DiscordInput.Shutdown(); DiscordRpc.Shutdown(); };
        HookForeground();
        EnsurePlans();
        Ui.StyleMenu(m);
        menu = m; tray.ContextMenuStrip = m;
        tray.Icon = icoLow; tray.Text = "CUTETOOL"; tray.Visible = true;
        MusicEq(false);   // apply the music EQ (on whenever enabled)
        WallpaperEngine.Start(delegate { return activeGame.Length > 0; });
        DiscordInput.Start(cfg.DiscordMode, delegate { return activeGame != null && activeGame.Length > 0; }); OpacityRules.Paused = delegate { return activeGame != null && activeGame.Length > 0; }; OpacityRules.Start(); DesktopLayout.Delayed(4000, delegate { if (!Welcome.Shown) { Welcome.MarkShown(); hud.ShowTool("welcome"); } }); DesktopLayout.Start(delegate { return activeGame != null && activeGame.Length > 0; }); LookSchedule.Start(delegate { return activeGame.Length > 0; });
        StartShell();   // CuteShell always (without it the taskbar Start button shows Windows' error)
        // 3.40.51: first start after an install / update -> network test first, nothing else launched meanwhile;
        // afterwards the CuteOS cleanup runs, then the remaining program updates
        if (!RunNetTest(true)) { EnsureRust(); }
        ShowUpdateNotes();
        ReopenHudAfterUpdate();
        updTimer.Interval = 60000; updTimer.Tick += delegate { UpdateTick(); }; updTimer.Start();
        tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleHud(); };
        timer.Interval = 2000; timer.Tick += delegate { Tick(); }; timer.Start();
        try { screenshotHotkey = new PuppyScreenshot.Hotkey(delegate { PuppyScreenshot.Capture(); }); if (!screenshotHotkey.Registered) Log.W("screenshot: unable to register Win+Shift+S or install keyboard fallback"); else if (screenshotHotkey.UsingKeyboardHook) Log.W("screenshot: using low-level fallback because Windows reserved Win+Shift+S"); } catch (Exception ex) { Log.W("screenshot hotkey: " + ex.Message); }
        try { TrayHost.Start(this); } catch (Exception ex) { Log.W("tray: start: " + ex.Message); }
        Log.W("CuteTool (native) started, mode " + cfg.Mode);
        Tick();
    }
    static ToolStripMenuItem Item(ContextMenuStrip m, string text, EventHandler click)
    {
        ToolStripMenuItem i = new ToolStripMenuItem(text); i.ForeColor = Theme.Text; if (click != null) i.Click += click; m.Items.Add(i); return i;
    }
    // tray icon: solid power-mode indicator
    static Icon MakeIcon(Color c) { return Theme.AppIcon(32, c); }
    void ToggleHud() { if (hud.Visible && !hud.Minimised) hud.Hide(); else if (hud.Minimised || (DateTime.Now - hud.HiddenAt).TotalMilliseconds > 400) ShowHud(); }
    public void ShowHud() { hud.ShowNearTray(); lock(scriptGate){if(scriptMessage.Length>0)hud.ScriptStatus(scriptMessage,scriptLogPath,scriptError);} }

    // ---- Discord Rich Presence
    public void ToggleRpc()
    {
        rpc.On = !rpc.On; rpc.Save();
        Log.W("discord rpc " + (rpc.On ? "on" : "off"));
        if (rpc.On && !RpcSettings.ValidId(rpc.AppId)) { Balloon("Discord RPC needs your Discord Application ID once - Customize opens."); OpenRpcForm(); return; }
        Tick();
    }
    // 3.42: Customize and Games & apps open as pages inside the CuteTool window
    public PWindow NewRpcEditor()
    {
        RpcForm f = new RpcForm(rpc);
        f.Completed += delegate
        {
            if (f.Result == DialogResult.OK) { rpc.Save(); Log.W("discord rpc: settings saved"); Balloon(rpc.On ? "Discord RPC updated - it changes within a few seconds." : "Saved. Turn Discord RPC on to show it."); }
            Tick();
        };
        return f;
    }
    public PWindow NewGamesEditor()
    {
        SettingsForm f = new SettingsForm(cfg, LastAutoGame);
        f.Completed += delegate
        {
            if (f.Result == DialogResult.OK) { f.ApplyTo(cfg); cfg.Save(); Log.W("settings saved: " + cfg.Games.Count + " games, " + cfg.CloseList.Count + " apps to close"); Tick(); }
        };
        return f;
    }
    public void OpenRpcForm() { hud.ShowTool("rpc-edit"); }
    public void OpenPage(string id) { hud.ShowTool(id); }
    public void ExportBlob()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CuteTool-icon.png");
            using (Bitmap b = Theme.TrayBitmap(1024, Theme.Accent)) b.Save(f, System.Drawing.Imaging.ImageFormat.Png);
            hud.Hide();
            Process.Start("explorer.exe", "/select,\"" + f + "\"");
            Balloon("CuteTool-icon.png saved on your desktop - upload it in your Discord app (Rich Presence > Art Assets) using your chosen image key.");
        }
        catch (Exception ex) { Balloon("Could not save the blob image: " + ex.Message); }
    }
    // PUPPYTOOL runs elevated: Explorer opens links with your normal rights
    public void OpenUrl(string url) { hud.Hide(); try { Process.Start("explorer.exe", "\"" + url + "\""); } catch { } }
    static string GameTitle(string p)
    {
        string l = (p ?? "").ToLowerInvariant();
        if (l.StartsWith("fortnite")) return "Fortnite";
        if (l.StartsWith("valorant")) return "VALORANT";
        if (l == "javaw" || l == "java" || l.Contains("minecraft")) return "Minecraft";
        return (p ?? "").Replace("-Win64-Shipping", "").Replace("-Win64", "").Replace("_", " ");
    }
    static string versionText = null;
    public static string VersionText { get { return versionText ?? ""; } }
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);
    // seconds since the last key or mouse input (a normal Windows query, not a hook)
    static int IdleSeconds() { try { LASTINPUTINFO l = new LASTINPUTINFO(); l.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)); if (!GetLastInputInfo(ref l)) return 0; return (int)((uint)Environment.TickCount - l.dwTime) / 1000; } catch { return 0; } }
    string PlayTime(bool inGame) { TimeSpan t = DateTime.Now - (inGame ? gameStart : appStart); return t.TotalHours >= 1 ? (int)t.TotalHours + "h " + t.Minutes + "m" : Math.Max(1, t.Minutes) + "m"; }
    public RpcSettings Rpc { get { if (rpc == null) rpc = RpcSettings.Load(); return rpc; } }
    public void SaveRpc() { rpc.Save(); Tick(); }
    void UpdateRpc(string plan, bool inGame)
    {
        if (versionText == null) { try { versionText = File.ReadAllText(Path.Combine(Dir, "version.txt")).Trim(); } catch { versionText = ""; } }
        string game = GameTitle(activeGame);
        string song = "", artist = "", spSrc = "";
        bool useSp = rpc.On && Spotify.Used(rpc);
        bool acct = useSp && rpc.SpotifyClientId.Length > 0 && SpotifyApi.LoggedIn;
        SpotifyApi.Poll(acct, rpc.SpotifyClientId);
        MediaSession.Poll(useSp);
        if (useSp)
        {
            if (acct && SpotifyApi.Current(out song, out artist)) spSrc = "account";
            else if (MediaSession.Current(out song, out artist)) spSrc = "Windows media";
            else { try { Spotify.Now(out song, out artist); } catch { } spSrc = "app window"; }
        }
        string now = song.Length > 0 ? song + " - " + artist : "";
        Func<string, string> fill = delegate(string t)
        {
            t = t ?? "";
            string tl = t.ToLowerInvariant();
            bool sp = tl.Contains("<spotify>") || tl.Contains("{spotify}") || tl.Contains("<song>") || tl.Contains("{song}") || tl.Contains("<artist>") || tl.Contains("{artist}");
            if (sp && song.Length == 0) return "";            // nothing playing: the line is left out
            foreach (string[] kv in new string[][] { new string[] { "spotify", now }, new string[] { "song", song }, new string[] { "artist", artist },
                new string[] { "game", game }, new string[] { "plan", plan }, new string[] { "version", versionText }, new string[] { "playtime", PlayTime(inGame) }, new string[] { "time", DateTime.Now.ToString("HH:mm") },
                new string[] { "lastfps", Config.LastFps.Length > 0 ? Config.LastFps + " FPS" : "" } })
            {
                t = System.Text.RegularExpressions.Regex.Replace(t, "[<{]" + kv[0] + "[>}]", kv[1].Replace("$", "$$"), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }
            return t;
        };
        string d, st; DateTime start;
        RpcSettings shown = rpc;
        if (Streamer.On) { shown = rpc.Copy(); Streamer.Mask(shown); }
        else
        if (rpc.AfkMinutes > 0 && !inGame && IdleSeconds() >= rpc.AfkMinutes * 60)
        { shown = rpc.Copy(); shown.Details = rpc.AfkDetails; shown.State = rpc.AfkState; shown.Timer = 0; shown.Rotate = ""; }   // away: the timer is left out, so it stops counting
        else if (rpc.Rotate.Trim().Length > 0)
        {
            string[] lines = rpc.Rotate.Replace("\r", "").Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries); List<string> ok = new List<string>(); foreach (string l in lines) if (l.Trim().Length > 0) ok.Add(l.Trim());
            if (ok.Count > 0)
            {
                string cur = ok[(int)((DateTime.UtcNow - new DateTime(2020, 1, 1)).TotalSeconds / Math.Max(30, rpc.RotateSeconds)) % ok.Count]; int bar = cur.IndexOf('|');
                shown = rpc.Copy(); string dt = bar >= 0 ? cur.Substring(0, bar).Trim() : cur, sl = bar >= 0 ? cur.Substring(bar + 1).Trim() : "";
                if (inGame) { shown.GameDetails = dt; if (sl.Length > 0) shown.GameState = sl; } else { shown.Details = dt; if (sl.Length > 0) shown.State = sl; }
            }
        }
        string json = shown.Activity(inGame, fill, appStart, gameStart, out d, out st, out start);
        DiscordRpc.Set(rpc.On, rpc.AppId.Trim(), json);
        string spLine = !useSp ? "" : Environment.NewLine + "Spotify (" + spSrc + "): " + (now.Length > 0 ? now : "nothing playing") +
                        (spSrc == "app window" && rpc.SpotifyClientId.Length > 0 && SpotifyApi.Status.Length > 0 && SpotifyApi.Status != "Logged in" ? "  \u2022  " + SpotifyApi.Status : "");
        hud.RefreshRpc(rpc.On, DiscordRpc.Status + spLine, json != null, d, st, start, rpc.Type);
    }
    void Balloon(string t) { tray.ShowBalloonTip(2500, "CUTETOOL", t, ToolTipIcon.Info); }
    public void Notify(string t) { Balloon(t); }
    // the Thread boost lines of puppytool.log, newest last
    void OpenBoostLog()
    {
        try
        {
            string src = Path.Combine(Config.Root, "puppytool.log");
            List<string> keep = new List<string>();
            if (File.Exists(src))
                foreach (string l in File.ReadAllLines(src))
                    if (l.IndexOf("thread boost", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOf("core 0", StringComparison.OrdinalIgnoreCase) >= 0) keep.Add(l);
            if (keep.Count > 400) keep.RemoveRange(0, keep.Count - 400);
            if (keep.Count == 0) keep.Add("Nothing yet - Thread boost writes here while a game runs.");
            keep.Add(""); keep.Add(Booster.DirectorStatus());
            string dst = Path.Combine(Config.Root, "thread-boost-log.txt");
            File.WriteAllLines(dst, keep.ToArray());
            Process.Start("notepad.exe", "\"" + dst + "\"");
        }
        catch (Exception ex) { Balloon("Could not open the log: " + ex.Message); }
    }
    public bool ThreadBoostEnabled { get { return cfg.ThreadBoost; } }
    public int ActivePid { get { return activePid; } }
    public string ActiveGame { get { return activeGame; } }

    public void SetMode(string m) { cfg.Mode = "LowLatency"; cfg.Save(); Log.W("mode -> " + m); Tick(); }

    // ------------------------------------------------ game mode: close apps, match report
    string activeGame = "", playPath = "";
    DateTime gameStart;
    readonly List<string> closedPaths = new List<string>();
    Process pmProc, smiProc;
    string pmCsv = "", smiCsv = "";
    static readonly string PmExe = Path.Combine(Dir, @"PresentMon\PresentMon.exe");

    // ---- thread boost
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    static WinEventProc fgProc;   // kept alive
    bool boostBusy = false;
    void HookForeground()
    {
        fgProc = new WinEventProc(delegate(IntPtr hk, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (!Booster.Active) return;
            uint pid; GetWindowThreadProcessId(hwnd, out pid);
            if (pid != 0) Booster.OnForeground((int)pid);
        });
        SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, fgProc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND, out of context
    }
    void BoostTick()
    {
        if (!Booster.Active || boostBusy) return;
        boostBusy = true;
        int fg = GameDetect.ForegroundPid();
        ThreadPool.QueueUserWorkItem(delegate { try { Booster.Tick(fg); } catch (Exception ex) { Log.W("boost: " + ex.Message); } finally { boostBusy = false; } });
    }
    void BoostGame(string g, int pid)
    {
        // Remove legacy PuppyTool-created High-priority IFEO rules. Normal priority is the safe default;
        // Windows already boosts foreground and I/O-woken threads dynamically.
        foreach (string oldGame in cfg.HighGames) Booster.SetGameHigh(oldGame, false);
        if (cfg.HighGames.Count > 0) { cfg.HighGames.Clear(); cfg.Save(); }
        Booster.FocusBoost = cfg.FocusBoost; Booster.AvoidPins = cfg.AvoidPins; Booster.WakeupBoost=cfg.WakeupBoost;
        Booster.BackgroundExclusions = new HashSet<string>(cfg.BoostExclusions, StringComparer.OrdinalIgnoreCase);
        Booster.UsePerformance = cfg.PerformanceGames.Exists(delegate(string n) { return string.Equals(n, g, StringComparison.OrdinalIgnoreCase); });
        Booster.Mode = cfg.BoostMode; Booster.AllowAntiCheat = cfg.BoostAntiCheat;
        if (cfg.BoostMode == SchedMode.Native) { Log.W("thread boost: mode is 'Windows only' - nothing is changed for " + g); return; }
        Booster.Start(g, pid);
    }
    public void ToggleBoost()
    {
        cfg.ThreadBoost = !cfg.ThreadBoost;
        if (cfg.ThreadBoost)
        {
            SyncCore0();
            if (activeGame.Length > 0) BoostGame(activeGame, activePid);
            Balloon("ThreadBoost ON (" + SchedMode.Name(cfg.BoostMode) + "): background apps go to the E-cores while you play. Options: Tune > ThreadBoost.");
        }
        else
        {
            if (Booster.Active) Booster.Stop();
            foreach (string g in cfg.HighGames) Booster.SetGameHigh(g, false);
            cfg.HighGames.Clear();
            SyncCore0(); // remove a core-0 reservation created by an older PuppyTool version, if owned
            Balloon("Thread boost OFF: everything back to Windows defaults.");
        }
        DiscordInput.Mode = cfg.DiscordMode;   // Discord's input thread follows Thread boost (the engine loop pauses or resumes it within 3 s)
        cfg.Save(); Tick();
    }

    // ---- timer resolution (game time only)
    public void ToggleTimer()
    {
        if (TimerRes.Progress >= 0) { Balloon("Timer test is running - " + TimerRes.Progress + "%."); return; }
        if (!cfg.TimerTested) { RunTimerTest(); return; }
        if (cfg.TimerRes == 0) { Balloon("The test found no gain over the 1 ms your games already use, so it stays off. Tray menu > Re-test timer resolution to test again."); return; }
        cfg.TimerOn = !cfg.TimerOn; cfg.Save();
        if (activeGame.Length > 0) { if (cfg.TimerOn) TimerRes.Apply(cfg.TimerRes); else TimerRes.Release(); }
        Balloon(cfg.TimerOn ? "Timer resolution ON: " + TimerRes.Ms(cfg.TimerRes) + " ms while a game runs. Compare a match with it on and off (match report)." : "Timer resolution OFF: Windows default.");
        Tick();
    }
    public void RunTimerTest()
    {
        if (TimerRes.Progress >= 0) return;
        if (activeGame.Length > 0) { Balloon("Close the game first - the timer test needs an idle PC (about 3 minutes)."); return; }
        Balloon("Timer test started (about 3 minutes). Leave the PC idle - it stops by itself if a game starts.");
        TimerRes.Progress = 0;
        SynchronizationContext ui = SynchronizationContext.Current;
        Thread t = new Thread(delegate()
        {
            int best = -1;
            try { best = TimerRes.Benchmark(delegate { return activeGame.Length > 0; }); } catch (Exception ex) { Log.W("timer: test failed: " + ex.Message); }
            SendOrPostCallback done = delegate(object o)
            {
                if (best < 0) { Balloon("Timer test stopped (a game started or it failed - see puppytool.log). Run it again when the PC is idle."); Tick(); return; }
                cfg.TimerTested = true; cfg.TimerRes = best; if (best == 0) cfg.TimerOn = false; cfg.Save();
                Balloon(best > 0 ? "Timer test done: best is " + TimerRes.Ms(best) + " ms. Click Timer res in the HUD to use it while gaming. Results: timer-benchmark.csv"
                                 : "Timer test done: nothing beat the 1 ms your games already use, so it stays off. Results: timer-benchmark.csv");
                Tick();
            };
            if (ui != null) ui.Post(done, null); else done(null);
        });
        t.IsBackground = true; t.Start();
    }

    // ---- GitHub updates
    readonly System.Windows.Forms.Timer updTimer = new System.Windows.Forms.Timer();
    int updMinutes = 0; bool updBusy = false;
    void UpdateTick()
    {
        if (netTestRunning) return;   // no downloads while the network test measures
        updMinutes++;
        // 3.29.0: right after a CuteOS install there is no token yet - ask once, so the newest
        // PUPPYTOOL / PUPPYTRINITY come straight from GitHub instead of the copy in the playbook
        if (updMinutes == 1 && !GitHub.HasToken && !cfg.GhAsked) { cfg.GhAsked = true; cfg.Save(); Balloon("Open Settings > Updates to save your GitHub token."); }
        if (updMinutes == 1 && EqInstalled && cfg.MusicEq && EqDetached())
            Balloon("Music EQ isn't attached to your playback device (new device or driver?) - HUD > Music EQ to re-attach.");
        if (updMinutes == 2 || updMinutes % 360 == 0) CheckUpdates(false);       // 2 min after start, then every 6 h
    }
    System.Threading.Timer healthTimer;
    public bool UpdateBusy { get { return updBusy; } }
    public void CheckUpdates(bool manual)
    {
        if (updBusy) return;
        if (!GitHub.HasToken) { GitHub.Status = "No usable GitHub token. Save a token in Updates first."; if (manual) Balloon(GitHub.Status); return; }
        if (netTestRunning) { GitHub.Status = "Finish the network test before updating."; return; }
        updBusy = true;
        GitHub.Status = "Checking published CuteTool release...";
        SynchronizationContext ui = SynchronizationContext.Current;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string staging = null;
            try
            {
                GhApp a = GitHub.Apps[0];
                GhRelease release = GitHub.LatestRelease(a);
                Version latest = release.Version, mine = GitHub.Installed(a);
                if (latest > mine)
                {
                    string blocked = ""; try { blocked = File.ReadAllText(Path.Combine(Config.Root, "update-blocked.txt")).Trim(); } catch { }
                    if (!manual && GitHub.Ver(blocked) == latest) { GitHub.Status = "CuteTool " + latest + " was rolled back. Check manually to retry."; return; }
                    // Game detection is deliberately not an update prerequisite.
                    GitHub.Status = "Downloading CuteTool " + latest + " and verifying SHA-256...";
                    staging = GitHub.FetchRelease(a, release);
                    if (netTestRunning) { GitHub.Status = "Update downloaded but deferred because a network test started. Finish the network test and check again."; return; }
                    string inst = Path.Combine(staging, a.Installer);
                    GitHub.Status = "Installing CuteTool " + latest + ". CuteTool will restart automatically.";
                    Log.W("update: " + mine + " -> " + latest + " verified published release");
                    try { File.WriteAllText(Path.Combine(Config.Root, "reopen-hud.txt"), "updates"); } catch { }
                    var si = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \""+inst+"\" -FromUpdate");
                    si.UseShellExecute = false; si.CreateNoWindow = true;
                    using (Process child = Process.Start(si))
                    {
                        if (child == null) throw new Exception("Installer failed to launch.");
                        // Keep the busy state until the installer has taken over (it normally stops this process).
                        child.WaitForExit();
                        if (child.ExitCode != 0) throw new Exception("Installer exited with code " + child.ExitCode + ". See puppytool.log.");
                    }
                    GitHub.Status = "Installer finished. Check installed version and puppytool.log.";
                    return;
                }
                GitHub.Status = "CuteTool " + mine + " is up to date (" + DateTime.Now.ToString("HH:mm") + ").";
                // Trinity never blocks CuteTool update discovery or installation.
                try
                {
                    Trinity.Adopt(cfg);
                    bool changed; string reason = Trinity.Update(cfg, activeGame.Length > 0, out changed);
                    if (changed) GitHub.Status += " Trinity updated.";
                    else if (reason.Length > 0) Log.W("Trinity update: " + reason);
                }
                catch (Exception ex) { Log.W("Trinity update: " + ex.Message); }
            }
            catch (Exception ex) { Log.W("update: " + ex.Message); GitHub.Status = "Update failed: " + ex.Message; }
            finally
            {
                if (staging != null) try { Directory.Delete(staging,true); } catch { }
                SendOrPostCallback done = delegate(object o) { updBusy = false; if (manual) Balloon(GitHub.Status); };
                if (ui != null) ui.Post(done, null); else done(null);
            }
        });
    }
    // an update restarts CuteTool; reopen the HUD on the page the update was started from (within 5 minutes of the restart)
    void ReopenHudAfterUpdate()
    {
        try
        {
            string f = Path.Combine(Config.Root, "reopen-hud.txt"); if (!File.Exists(f)) return;
            bool fresh = (DateTime.Now - File.GetLastWriteTime(f)).TotalMinutes < 5; string id = File.ReadAllText(f).Trim(); File.Delete(f);
            if (!fresh || id.Length == 0) return;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 2500;
            t.Tick += delegate { t.Stop(); t.Dispose(); try { hud.ShowTool(id); } catch { } }; t.Start();
        }
        catch { }
    }
    void ShowUpdateNotes()
    {
        try
        {
            foreach (string f in Directory.GetFiles(Config.Root, "update-notes-*.txt"))
            {
                string t = File.ReadAllText(f); File.Delete(f);
                string first = t.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)[0];
                Balloon(first + " - details: CuteOS Manual changelog / GitHub release.");
            }
        }
        catch { }
    }

    // ---- music EQ (Equalizer APO): active at all times
    static readonly string EqDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"EqualizerAPO\config");
    static bool EqInstalled { get { return File.Exists(Path.Combine(EqDir, "puppyos-music.txt")); } }
    public static bool EqReady { get { return EqInstalled; } }
    public static bool EqNeedsAttach { get { return EqInstalled && EqDetached(); } }
    string ShellExe { get { return Path.Combine(Dir, "cuteshell.exe"); } }
    // CuteTool runs elevated; CuteShell must not (apps it opens would be elevated too).
    // Explorer starts the program as the normal signed-in user.
    static void StartUnelevated(string exe) { Process.Start("explorer.exe", "\"" + exe + "\""); }
    // CuteShell binaries matching this CuteTool version (see GitHub.FetchRust); retries while the release builds
    void EnsureRust()
    {
        string want = "";
        try { want = File.ReadAllText(Path.Combine(Dir, "version.txt")).Trim(); } catch { return; }
        string stamp = Path.Combine(Dir, "rust-version.txt");
        bool ok = true;
        foreach (string f in GitHub.RustFiles) if (!File.Exists(Path.Combine(Dir, f))) ok = false;
        try { if (ok && File.Exists(stamp) && File.ReadAllText(stamp).Trim() != want) ok = false; } catch { }
        if (ok) { string wv = want; ThreadPool.QueueUserWorkItem(delegate { EnsureWinver(wv); }); return; }
        if (!GitHub.HasToken) return;
        Thread t = new Thread(delegate()
        {
            for (int i = 0; i < 8; i++)
            {
                try
                {
                    rustBusy = true;
                    string err;
                    try { err = GitHub.FetchRust(want, Dir); } finally { rustBusy = false; }
                    if (err == null) { Log.W("CuteShell " + want + " downloaded from the release"); EnsureWinver(want); StartShell(); return; }
                    Log.W("CuteShell: " + err);
                }
                catch (Exception ex) { Log.W("CuteShell download: " + ex.Message); }
                Thread.Sleep(300000);   // the release zip is built a few minutes after an update
            }
        });
        t.IsBackground = true; t.Start();
    }
    // winver -> CuteOS About window. The redirect needs the NEW cuteshell.exe, which only arrives after the look script ran, so it is (re)done here once per version.
    void EnsureWinver(string ver)
    {
        if (WinRustHandoff && !WinRustThemeActive) return;
        try
        {
            if (!File.Exists(ShellExe)) return;
            string stamp = Path.Combine(Dir, "winver-version.txt");
            if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == ver) return;
            ProcessStartInfo si = new ProcessStartInfo(ShellExe, "winver on");
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true;
            using (Process p = Process.Start(si))
            {
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                Log.W("cuteshell winver on -> exit " + p.ExitCode + " " + o.Trim().Replace("\r", " ").Replace("\n", " "));
                if (p.ExitCode == 0) File.WriteAllText(stamp, ver);
            }
        }
        catch (Exception ex) { Log.W("cuteshell winver: " + ex.Message); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
    // the agent (Start menu, taskbar) and the theme helper are both cuteshell.exe, so "is it running" asks for the agent's window
    static bool ShellAgentRunning() { return FindWindowW("CuteShellAgent", null) != IntPtr.Zero; }
    [DllImport("user32.dll", EntryPoint="PostMessageW")] static extern bool PostShellMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    static void StopCompetingShell() {
        IntPtr hwnd=FindWindowW("CuteShellAgent", null);
        if(hwnd!=IntPtr.Zero) PostShellMessage(hwnd,0x0010,IntPtr.Zero,IntPtr.Zero);
    }
    static bool WinRustHandoff { get { return File.Exists(Path.Combine(Config.Root, "winrust-desktop.active")); } }
    static bool WinRustThemeActive { get { try { return File.ReadAllText(Path.Combine(Config.Root, "winrust-desktop.active")).Trim() == "active"; } catch { return false; } } }
    void StartShell()
    {
        if (WinRustHandoff) { StopCompetingShell(); if (WinRustThemeActive) StartThemer(); return; }
        if (!File.Exists(ShellExe)) return;
        // a second agent exits at once (mutex), so a start race is harmless
        try { if (!ShellAgentRunning()) StartUnelevated(ShellExe); }
        catch (Exception ex) { Log.W("cuteshell: " + ex.Message); }
        StartThemer();
    }
    static bool IsElevated()
    {
        try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }
    // Windows blocks a normal-rights CuteShell from colouring windows that run as administrator (Registry Editor, admin Terminal...).
    // CuteTool is elevated, so it starts the theme-only helper (`cuteshell.exe themer`) with its own rights. The Start menu and
    // taskbar stay in the normal agent so apps opened from them are not elevated.
    void StartThemer()
    {
        if (WinRustHandoff && !WinRustThemeActive) return;
        try
        {
            if (!File.Exists(ShellExe) || !IsElevated() || FindWindowW("CuteShellThemer", null) != IntPtr.Zero) return;
            ProcessStartInfo si = new ProcessStartInfo(ShellExe, "themer"); si.UseShellExecute = false; si.CreateNoWindow = true; si.WorkingDirectory = Dir;
            using (Process p = Process.Start(si)) { }
        }
        catch (Exception ex) { Log.W("cuteshell theme helper: " + ex.Message); }
    }
    void OrbitEq(string choice)
    {
        try {
            if (!EqInstalled) {MessageBox.Show("Run Music EQ setup first.","Moondrop LAN");return;}
            string path=Path.Combine(EqDir,"puppyos-music.txt"), backup=path+".orbit.bak";
            string source=choice=="Restore" ? backup : Path.Combine(Dir,"LAN-"+choice+".txt");
            if (!File.Exists(source)) throw new IOException("Profile or backup unavailable.");
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.Copy(source,tmp);
                File.Replace(tmp,path,backup);
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
            Balloon("LAN: "+choice+(cfg.MusicEq ? " - EQ on" : " - EQ off"));
        } catch(Exception ex) {MessageBox.Show(ex.Message,"Moondrop LAN");}
    }
    void MusicEq(bool game)
    {
        if (!EqInstalled) return;
        try { File.WriteAllText(Path.Combine(EqDir, "puppyos-switch.txt"), cfg.MusicEq ? "# CuteOS: music EQ on\r\nInclude: puppyos-music.txt\r\n" : "# CuteOS: music EQ off\r\n"); }
        catch (Exception ex) { Log.W("music EQ: " + ex.Message); }
    }
    // written at every boot by the SYSTEM task "CuteOS Music EQ" (PUPPYTOOL-MusicEQ.ps1 -Enforce)
    static bool EqDetached()
    {
        try { return File.ReadAllText(Path.Combine(Config.Root, "music-eq-status.txt")).StartsWith("NOT ATTACHED"); }
        catch { return false; }
    }
    // ---- settings stamp for the match diary
    string SettingsStamp()
    {
        return "boost " + (cfg.ThreadBoost ? SchedMode.Name(cfg.BoostMode).ToLowerInvariant() + (Core0Active() ? "+core0" : "") : "off") +
               " | timer " + (cfg.TimerOn && cfg.TimerRes > 0 ? TimerRes.Ms(cfg.TimerRes) : "off") +
               " | eq " + (EqInstalled && cfg.MusicEq ? "on" : "off") + HwGpu.Stamp();
    }
    static bool c0Checked = false, c0Active = false;
    static bool Core0Active() { if (!c0Checked) { c0Checked = true; c0Active = Core0.Active(); } return c0Active; }

    // comparison inside the running match; returns why it can't start, or ""
    public string StartCompare(int kind)
    {
        if (LiveAB.Running) return "A comparison is already running.";
        if (activeGame.Length == 0) return "Start your game first, then start the comparison.";
        if (pmProc == null) return "Turn on Match report on the home page, then restart the game. The comparison needs its frame data.";
        if (kind == 0 && !Booster.Active) return "Turn on ThreadBoost first.";
        if (kind == 1 && cfg.TimerRes <= 0) return "Run the timer test first. It found no better value yet.";
        int res = cfg.TimerRes;
        LiveAB.Start(kind, kind == 0 ? (Action<bool>)delegate(bool on) { Booster.PauseHints(!on); } : delegate(bool on) { if (on) TimerRes.Apply(res); else TimerRes.Release(); },
            delegate { if (kind == 0) Booster.PauseHints(false); else if (activeGame.Length > 0 && cfg.TimerOn) TimerRes.Apply(res); else TimerRes.Release(); });
        return "";
    }
    // ThreadBoost page: apply a new choice; a running game picks it up at once
    public void SetBoost(int mode, bool antiCheat, bool reserve)
    {
        cfg.BoostMode = mode; cfg.BoostAntiCheat = antiCheat; cfg.ReserveCore0 = reserve; cfg.Save(); SyncCore0();
        if (cfg.ThreadBoost && activeGame.Length > 0) { if (Booster.Active) Booster.Stop(); BoostGame(activeGame, activePid); }
    }
    // core 0 reserved (reboot to apply) only when the user asks for it; removed again only if PUPPYTOOL set it
    void SyncCore0()
    {
        if (cfg.ThreadBoost && cfg.ReserveCore0)
        {
            if (!Core0.Set && Core0.Apply(true)) { cfg.Core0Owned = true; cfg.Save(); Balloon("Core 0 is reserved for interrupts after the next restart."); }
        }
        else if (cfg.Core0Owned && Core0.Set && !(cfg.ThreadBoost && cfg.ReserveCore0))
        {
            if (Core0.Apply(false)) { cfg.Core0Owned = false; cfg.Save(); Balloon("Core 0 is a normal core again after the next reboot."); }
        }
    }

    public void ToggleClose()
    {
        cfg.CloseApps = !cfg.CloseApps; if(!cfg.CloseApps)Interlocked.Increment(ref closeGeneration); cfg.Save();
        Balloon(cfg.CloseApps ? "Game mode: " + string.Join(", ", cfg.CloseList.ToArray()) + " will be closed while a game runs." : "Game mode: apps stay open.");
        Tick();
    }
    public void ToggleReport()
    {
        cfg.MatchReport = !cfg.MatchReport; cfg.Save();
        if (cfg.MatchReport && !File.Exists(PmExe))
        {
            Balloon("Downloading Intel PresentMon (one time)...");
            Ps(Path.Combine(Dir, "PUPPYTOOL-PresentMon.ps1"), "", false);
        }
        else Balloon(cfg.MatchReport ? "Match report ON: frame times are recorded while a game runs." : "Match report OFF: nothing is recorded.");
        Tick();
    }

    // Each close worker owns one session. Never force-close a required launcher, even for old ! entries.
    int closeGeneration;
    readonly object closeGate = new object();
    bool CloseSession(int generation,int pid,long born)
    {
        if (generation!=Interlocked.CompareExchange(ref closeGeneration,0,0)||pid<=0||born==0) return false;
        try {using(Process p=Process.GetProcessById(pid))return !p.HasExited&&p.StartTime.ToUniversalTime().Ticks==born;}catch{return false;}
    }
    static long Born(int pid){try{using(Process p=Process.GetProcessById(pid))return p.StartTime.ToUniversalTime().Ticks;}catch{return 0;}}

    int activePid = 0; long activeBorn; bool activeAuto = false;
    public string LastAutoGame = "";
    void GameStarted(string g, int pid, bool auto)
    {
        if (pid == 0) { Process[] gp = Process.GetProcessesByName(g); if (gp.Length > 0) pid = gp[0].Id; foreach (Process x in gp) x.Dispose(); }   // 3.30.0: Thread boost needs it to spare the game's helpers
        try { DesktopLayout.GameStarting(); } catch { }
        activeGame = g; activePid = pid; activeBorn=Born(pid); activeAuto = auto; gameStart = DateTime.Now; playPath = pid > 0 ? GameDetect.PathOf(pid) : "";
        TrayHost.Game(true);   // keep sensor reads active; defer expensive layout scans
        if (auto) LastAutoGame = g;
        Log.W("game started: " + g + (auto ? " (auto-detected, pid " + pid + ")" : ""));
        if (cfg.CloseApps)
        {
            List<string> list = new List<string>(cfg.CloseList); string game = g;
            int gpid = pid;
            string gpath = gpid > 0 ? GameDetect.PathOf(gpid) : "";
            SynchronizationContext uiCtx = SynchronizationContext.Current;
            int generation=Interlocked.Increment(ref closeGeneration); long born=Born(gpid); List<string> knownGames=new List<string>(cfg.Games);
            ThreadPool.QueueUserWorkItem(delegate { lock(closeGate) CloseApps(game,list,gpath,gpid,born,generation,knownGames,uiCtx); });
        }
        if (cfg.MatchReport) StartReport(g);
        if (cfg.ThreadBoost) BoostGame(g, pid);
        if (cfg.TimerOn && cfg.TimerRes > 0) TimerRes.Apply(cfg.TimerRes);
        MusicEq(true);
    }
    void GameEnded()
    {
        Interlocked.Increment(ref closeGeneration);
        string g = activeGame; activeGame = ""; activePid = 0; activeAuto = false;
        TrayHost.Game(false);
        if (Booster.Active) Booster.Stop();
        TimerRes.Release();
        MusicEq(false);
        Log.W("game ended: " + g);
        try { DesktopLayout.GameEnded(); } catch { }
        try { TimeSpan pl = DateTime.Now - gameStart; string rec = PlayStats.Record(g, playPath, pl); if (rec.Length > 0 && pl.TotalMinutes >= 5) Balloon("Played " + GameTitle(g) + " for " + rec + (Config.LastFps.Length > 0 ? "  \u2022  last match " + Config.LastFps + " FPS" : "")); } catch { }
        if (pmProc != null || smiProc != null) FinishReport(g);
        if (cfg.ReopenApps)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> paths; lock(closeGate){lock(closedPaths){paths=new List<string>(closedPaths);closedPaths.Clear();}}
                if(paths.Count==0)return; Thread.Sleep(3000);
                if (activeGame.Length > 0) { lock (closedPaths) foreach (string x in paths) if (!closedPaths.Contains(x)) closedPaths.Add(x); return; }   // another game started: keep them closed
                foreach (string pth in paths)
                    try
                    {
                        string n = Path.GetFileNameWithoutExtension(pth).ToLowerInvariant();
                        if(activeGame.Length>0){lock(closedPaths)if(!closedPaths.Contains(pth))closedPaths.Add(pth);continue;}
                        if (AnyProcess(Path.GetFileNameWithoutExtension(pth))) continue;
                        Process.Start(pth, n == "steam" ? "-silent" : (n == "epicgameslauncher" ? "-silent" : ""));
                        Log.W("reopened " + pth);
                    }
                    catch (Exception ex) { Log.W("reopen " + pth + ": " + ex.Message); }
            });
        }
    }
    static bool AnyProcess(string name){Process[] ps=Process.GetProcessesByName(name);try{return ps.Length>0;}finally{foreach(Process p in ps)p.Dispose();}}
    // Recheck other known games and any foreground game before closing a launcher. Never depend on ! to override safety.
    bool OtherNeeds(string app,int pid,List<string> knownGames)
    {
        if(LauncherDependency.Family(app)=="")return false;
        HashSet<int> other=new HashSet<int>();
        foreach(string n in knownGames){Process[] ps=Process.GetProcessesByName(n);foreach(Process p in ps){try{if(p.Id!=pid)other.Add(p.Id);}finally{p.Dispose();}}}
        string fg=GameDetect.Detect(); int fp;
        if(fg.Length>0&&int.TryParse(fg.Substring(fg.LastIndexOf('|')+1),out fp)&&fp!=pid)other.Add(fp);
        foreach(int id in other)try{using(Process p=Process.GetProcessById(id)){bool unknown;HashSet<string> e=LauncherDependency.Inspect(p.ProcessName,GameDetect.PathOf(id),id,out unknown);if(LauncherDependency.Keep(app,e,unknown))return true;}}catch{return true;}
        return false;
    }
    internal static bool ProtectedCloseTarget(string name) { return String.Equals(name,"puppytool",StringComparison.OrdinalIgnoreCase)||String.Equals(name,"cutetool",StringComparison.OrdinalIgnoreCase)||String.Equals(name,"cuteshell",StringComparison.OrdinalIgnoreCase); }
    internal static bool CanCloseSession(int candidate,int own,int game) { return candidate==own && candidate==game; }
    void CloseApps(string game,List<string> list,string gamePath,int pid,long born,int generation,List<string> knownGames,SynchronizationContext ui)
    {
        List<string> closed=new List<string>(),kept=new List<string>(),notRunning=new List<string>();
        // Allow the loader to initialize its store SDK, then gather dependency evidence.
        Thread.Sleep(2500);if(!CloseSession(generation,pid,born))return;
        bool uncertain;HashSet<string> needed=LauncherDependency.Inspect(game,gamePath,pid,out uncertain);
        Log.W("launcher evidence for "+game+": "+string.Join(", ",new List<string>(needed).ToArray())+(uncertain?" (uncertain - preserve launchers)":""));
        int ownSession, gameSession;
        try { using(Process own=Process.GetCurrentProcess()) ownSession=own.SessionId; using(Process gp=Process.GetProcessById(pid)) gameSession=gp.SessionId; } catch { return; }
        if (ownSession!=gameSession) return;
        foreach(string entry in list)
        {
            if(!CloseSession(generation,pid,born))break;
            string name=entry.TrimStart('!').Trim();if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
            if(name.Length==0||name.Equals(game,StringComparison.OrdinalIgnoreCase))continue;
            if(ProtectedCloseTarget(name)){kept.Add(name);continue;}
            if(LauncherDependency.Keep(name,needed,uncertain)||OtherNeeds(name,pid,knownGames)){kept.Add(name);Log.W("kept "+name+" (launcher dependency or uncertain evidence)");continue;}
            Process[] ps=Process.GetProcessesByName(name);
            if(ps.Length==0){notRunning.Add(name);continue;}
            string path="";bool acted=false;
            try
            {
                foreach(Process p in ps)
                {
                    if(p.Id==pid||!CloseSession(generation,pid,born)||OtherNeeds(name,pid,knownGames)||!CloseSession(generation,pid,born))continue;
                    try{
                        if(!CanCloseSession(p.SessionId,ownSession,gameSession))continue;
                        long created=p.StartTime.ToUniversalTime().Ticks;
                        if(path.Length==0)path=GameDetect.PathOf(p.Id);
                        if(name.Equals("steam",StringComparison.OrdinalIgnoreCase)&&path.Length>0)
                        {using(Process shutdown=Process.Start(path,"-shutdown")){} acted=true;}
                        else {p.CloseMainWindow();acted=true;}
                        // Recheck original process identity, game session and other game dependencies. No new process is killed.
                        if(!p.WaitForExit(name.Equals("steam",StringComparison.OrdinalIgnoreCase)?10000:1500)&&CloseSession(generation,pid,born)&&
                            !OtherNeeds(name,pid,knownGames)&&CloseSession(generation,pid,born)&&Born(p.Id)==created)
                        {p.Kill();p.WaitForExit(2000);}
                    }catch(Exception ex){Log.W("could not close "+name+": "+ex.Message);}
                }
            }
            finally{foreach(Process p in ps)p.Dispose();}
            if(!acted||AnyProcess(name)){kept.Add(name+" (still running)");continue;}
            if(path.Length>0&&!name.Equals("steamwebhelper",StringComparison.OrdinalIgnoreCase)&&!name.Equals("epicwebhelper",StringComparison.OrdinalIgnoreCase))lock(closedPaths)if(!closedPaths.Contains(path))closedPaths.Add(path);
            Log.W("closed "+name+" (game: "+game+")");closed.Add(name);
        }
        Log.W("close apps for "+game+": closed ["+string.Join(", ",closed.ToArray())+"] kept ["+string.Join(", ",kept.ToArray())+"] not running ["+string.Join(", ",notRunning.ToArray())+"]");
        if(closed.Count==0&&kept.Count==0)return;
        string msg="Game mode: "+(closed.Count>0?"closed "+string.Join(", ",closed.ToArray()):"nothing closed");
        if(kept.Count>0)msg+=". Kept "+string.Join(", ",kept.ToArray())+" (dependency, uncertainty or still running)";
        if(ui!=null)ui.Post(delegate{Balloon(msg);},null);else Balloon(msg);
    }

    string reportSettings = ""; Dictionary<string, object> reportEnv; FrameTail tail;
    void StartReport(string g)
    {
        reportSettings = SettingsStamp(); tail = null;
        reportEnv = SessionStore.Environment_(cfg.ThreadBoost ? SchedMode.Name(cfg.BoostMode) : "off", cfg.TimerOn && cfg.TimerRes > 0 ? TimerRes.Ms(cfg.TimerRes) + " ms" : "off");
        if (!File.Exists(PmExe)) { Log.W("match report: PresentMon not installed yet"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "CuteTool");
        try
        {
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            pmCsv = Path.Combine(dir, "pm-" + stamp + ".csv"); smiCsv = Path.Combine(dir, "gpu-" + stamp + ".csv");
            ProcessStartInfo si = new ProcessStartInfo(PmExe, "--process_name " + g + ".exe --output_file \"" + pmCsv + "\" --terminate_on_proc_exit --stop_existing_session --session_name PUPPYTOOL --no_console_stats --qpc_time");
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardError = true;
            pmProc = Process.Start(si);
            try { pmProc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            tail = new FrameTail(pmCsv);
            string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (File.Exists(smi))
            {
                ProcessStartInfo s2 = new ProcessStartInfo(smi, "--query-gpu=temperature.gpu,utilization.gpu,power.draw,clocks.gr --format=csv,noheader,nounits -l 2 -f \"" + smiCsv + "\"");
                s2.UseShellExecute = false; s2.CreateNoWindow = true;
                smiProc = Process.Start(s2);
            }
            Log.W("match report: recording " + g);
        }
        catch (Exception ex) { Log.W("match report start: " + ex.Message); pmProc = null; }
    }

    void FinishReport(string g)
    {
        Process pm = pmProc, smi = smiProc; pmProc = null; smiProc = null;
        string csv = pmCsv, gcsv = smiCsv; DateTime start = gameStart; DateTime end = DateTime.Now; string settings = reportSettings; Dictionary<string, object> env = reportEnv; tail = null; LiveAB.Stop();
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                if (smi != null) try { if (!smi.HasExited) smi.Kill(); } catch { }
                if (pm != null) try { if (!pm.WaitForExit(8000)) pm.Kill(); } catch { }
                if (pm != null) try { string err = pm.StandardError.ReadToEnd().Trim(); if (err.Length > 0) Log.W("PresentMon: " + (err.Length > 400 ? err.Substring(0, 400) : err)); } catch { }
                Thread.Sleep(500);
                string report = BuildReport(g, csv, gcsv, start, end, settings, env);
                string outDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CuteOS Match Reports");
                Directory.CreateDirectory(outDir);
                string file = Path.Combine(outDir, start.ToString("yyyy-MM-dd_HHmm") + "_" + g + ".txt");
                File.WriteAllText(file, report);
                try { File.Delete(csv); File.Delete(gcsv); } catch { }
                Log.W("match report saved: " + file);
            }
            catch (Exception ex) { Log.W("match report: " + ex.Message); }
        });
    }

    public static string BuildReport(string g, string csv, string gcsv, DateTime start, DateTime end, string settings, Dictionary<string, object> env)
    {
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture; System.Text.StringBuilder r = new System.Text.StringBuilder();
        r.AppendLine("CuteOS match report - " + g);
        r.AppendLine(start.ToString("yyyy-MM-dd HH:mm") + " - " + end.ToString("HH:mm") + "  (" + (int)(end - start).TotalMinutes + " min)");
        r.AppendLine();
        Dictionary<string, object> gpu = new Dictionary<string, object>(); string gpuText = GpuPart(gcsv, gpu);
        List<Frame> frames = FrameCsv.Load(csv); FrameStats s = FrameStats.Of(frames);
        if (s.N > 100)
        {
            r.AppendLine("Frames recorded    " + s.N.ToString("N0", inv));
            r.AppendLine("Average FPS        " + s.Fps.ToString("F0", inv));
            r.AppendLine("1% low FPS         " + s.Low1.ToString("F0", inv) + "   (average of the slowest 1%: " + s.Low1Mean.ToString("F0", inv) + ")");
            r.AppendLine("0.1% low FPS       " + s.Low01.ToString("F0", inv) + (s.Enough01 ? "" : "   (under 10,000 frames, not reliable)"));
            r.AppendLine("Frame time         median " + s.P50.ToString("F2", inv) + ", P95 " + s.P95.ToString("F2", inv) + ", P99 " + s.P99.ToString("F2", inv) + ", P99.9 " + s.P999.ToString("F2", inv) + ", worst " + s.Max.ToString("F1", inv) + " ms");
            r.AppendLine("Evenness           standard deviation " + s.Sd.ToString("F2", inv) + " ms, frame-to-frame change " + s.Pacing.ToString("F2", inv) + " ms");
            r.AppendLine("Stutters           " + s.Stutters + "  (frames over 2.5x the median and 8 ms; " + s.StuttersPerMin.ToString("F1", inv) + " per minute)");
            if (!double.IsNaN(s.CpuBusy) && !double.IsNaN(s.GpuBusy)) r.AppendLine("CPU / GPU busy     " + s.CpuBusy.ToString("F2", inv) + " / " + s.GpuBusy.ToString("F2", inv) + " ms per frame" + (s.Limit().Length > 0 ? "  (" + s.Limit() + ")" : ""));
            Config.LastFps = s.Fps.ToString("F0", inv);
            Config.LastMatch = "Last match: " + g + "  \u2022  " + s.Fps.ToString("F0", inv) + " FPS avg, " + s.Low1.ToString("F0", inv) + " 1% low";
            r.AppendLine();
            r.AppendLine(double.IsNaN(s.Input) ? "Input estimate     not available (PresentMon saw too little input)" : "Input estimate     median " + s.Input.ToString("F1", inv) + " ms  (mouse/keys -> frame leaves for the screen)");
            if (!double.IsNaN(s.Click)) r.AppendLine("Click estimate     median " + s.Click.ToString("F1", inv) + " ms");
            r.AppendLine("This is a software estimate, not mouse-to-light latency.");
            r.AppendLine();
            r.AppendLine("Settings           " + settings);
            Diary.Add(g, start, (end - start).TotalMinutes, s.Fps, s.Low1, s.Low01, s.Stutters, s.Input, s.Click, settings);
            if (env != null) SessionStore.Add(g, start, s, env, gpu);
            string ab = LiveAB.Analyse(frames); if (ab.Length > 0) { r.AppendLine(); r.Append(ab); }
            string sum2 = Diary.Summary(g);
            if (sum2.Length > 0) { r.AppendLine(); r.Append(sum2); }
        }
        else r.AppendLine("No frame data (game too short, or PresentMon was blocked).");
        r.Append(gpuText);
        return r.ToString();
    }
    // nvidia-smi: temperature, utilisation, power, core clock
    static string GpuPart(string gcsv, Dictionary<string, object> d)
    {
        if (!File.Exists(gcsv)) return ""; System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        double[] sum = new double[4], max = new double[4]; double minClock = double.MaxValue; int n = 0;
        foreach (string line in File.ReadAllLines(gcsv))
        {
            string[] f = line.Split(','); if (f.Length < 4) continue; double[] v = new double[4]; bool ok = true;
            for (int i = 0; i < 4; i++) if (!double.TryParse(f[i].Trim(), System.Globalization.NumberStyles.Float, inv, out v[i])) ok = false;
            if (!ok) continue; n++; for (int i = 0; i < 4; i++) { sum[i] += v[i]; max[i] = Math.Max(max[i], v[i]); } minClock = Math.Min(minClock, v[3]);
        }
        if (n == 0) return "";
        d["gpuTemp"] = Math.Round(sum[0] / n, 1); d["gpuUtil"] = Math.Round(sum[1] / n, 1); d["gpuWatts"] = Math.Round(sum[2] / n, 1); d["gpuClock"] = Math.Round(sum[3] / n);
        return "\r\nGPU temperature    avg " + (sum[0] / n).ToString("F0", inv) + " C, max " + max[0].ToString("F0", inv) + " C\r\nGPU load           avg " + (sum[1] / n).ToString("F0", inv) + "%\r\nGPU power          avg " + (sum[2] / n).ToString("F0", inv) + " W, max " + max[2].ToString("F0", inv) + " W\r\nGPU core clock     avg " + (sum[3] / n).ToString("F0", inv) + " MHz, lowest " + minClock.ToString("F0", inv) + " MHz\r\n";
    }

    // 3.32.0: the OS side of this release (your ticked checklist items, ThreadDpcEnable / PowerThrottlingOff
    // back to default) on an already-installed CuteOS - once, 2 minutes after start, never during a game
    int osUpd = 0; DateTime started = DateTime.Now;
    void OsUpdate()
    {
        string marker = Path.Combine(Config.Root, "os-update-3.32.done"), script = Path.Combine(Dir, "PUPPYOS-Update-3.32.ps1");
        if (osUpd == 0)
        {
            if (File.Exists(marker) || !File.Exists(script)) { osUpd = 2; return; }
            if (activeGame.Length > 0 || (DateTime.Now - started).TotalSeconds < 120) return;
            osUpd = 1; Log.W("CuteOS 3.32.0 OS update started (os-update.log)");
            Balloon("Applying the CuteOS 3.32.0 changes (your checklist picks) in the background...");
            Ps(script, "", false);
        }
        else if (osUpd == 1 && File.Exists(marker)) { osUpd = 2; Balloon("CuteOS 3.32.0 changes applied - reboot once to finish (services, boot, VBS, HDCP)."); }
    }
    DateTime shellCheck = DateTime.Now;
    volatile bool rustBusy;   // EnsureRust is replacing the programs - the watchdog waits
    void Tick()
    {
        try { CliCommands.Poll(this); } catch { }
        try { OsUpdate(); } catch (Exception ex) { Log.W("os update: " + ex.Message); osUpd = 2; }
        // watchdog: CuteShell (Start menu, Start button, taskbar look) must always run - restart it if it stopped
        if ((DateTime.Now - shellCheck).TotalSeconds >= 30)
        {
            shellCheck = DateTime.Now;
            try { if (!WinRustHandoff && !rustBusy && File.Exists(ShellExe)) { if (!ShellAgentRunning()) { Log.W("CuteShell was not running - restarted"); StartShell(); } else StartThemer(); } else if (WinRustHandoff && !rustBusy) { StopCompetingShell(); if (WinRustThemeActive) StartThemer(); } } catch { }
        }
        try
        {
            if (File.Exists(Config.FilePath) && File.GetLastWriteTimeUtc(Config.FilePath) != cfg.Stamp) cfg = Config.Load();
            string running = "";
            if (activeGame.Length > 0)
            {
                // a game is active: it stays active until ITS process has exited (alt-tab doesn't end it)
                bool alive = false;
                if (activePid > 0) { try { using (Process p = Process.GetProcessById(activePid)) alive = !p.HasExited && (activeBorn==0 || p.StartTime.ToUniversalTime().Ticks==activeBorn); } catch { alive = false; } }
                else { Process[] ps = Process.GetProcessesByName(activeGame); alive = ps.Length > 0; foreach (Process p in ps) p.Dispose(); }
                if (alive) running = activeGame; else GameEnded();
            }
            if (running.Length == 0)
            {
                foreach (string n in cfg.Games)
                {
                    Process[] ps = Process.GetProcessesByName(n);
                    bool any = ps.Length > 0; foreach (Process p in ps) p.Dispose();
                    if (any) { running = n; GameStarted(n, 0, false); break; }
                }
            }
            if (running.Length == 0)
            {
                GameDetect.UserIgnore = cfg.NotGames;
                string d = GameDetect.Detect();
                if (d.Length > 0) { string[] parts = d.Split('|'); running = parts[0]; GameStarted(parts[0], Convert.ToInt32(parts[1]), true); }
            }
            if (running.Length > 0) lastGame = DateTime.Now;
            string want = Power.LowGuid;
            string cur = Power.Get();
            if (plansReady && cur != want && Power.Set(want)) { Log.W("plan -> " + "YURI" + (running.Length > 0 ? " (game: " + running + ")" : " (mode " + cfg.Mode + ")")); cur = Power.Get(); }
            bool low = cur == Power.LowGuid;
            string plan = low ? "YURI" : "Other plan";
            string why = running.Length > 0 ? "Game running: " + running + (activeAuto ? " (auto-detected)" : "") : (cfg.Mode == "Auto" ? (low ? "Game just closed - switching soon" : "No game running") : "Fixed mode");
            tray.Icon = low ? icoLow : icoDesk;
            string tip = "CUTETOOL: " + plan; if (tip.Length > 63) tip = tip.Substring(0, 63); tray.Text = tip;
            mStatus.Text = "CUTETOOL - " + plan;
            mLow.Checked = low;
            BoostTick();
            LiveAB.Tick(); { FrameTail ft = tail; if (ft != null && activeGame.Length > 0 && !LiveAB.Running) ThreadPool.QueueUserWorkItem(delegate { double p = ft.Next(); if (!double.IsNaN(p)) Booster.FrameWindow(p); }); }
            hud.Refresh2(plan, why, low, cfg);
            UpdateRpc(plan, running.Length > 0);
        }
        catch (Exception ex) { Log.W("tick: " + ex.Message); }
    }

    volatile bool netTestRunning;
    public bool NetTest() { return RunNetTest(false); }
    // returns true when the test was started (the caller then leaves the launches to it)
    bool RunNetTest(bool firstStart)
    {
        string ps = Path.Combine(Dir, "CuteOS-NetTest.ps1");
        if (!File.Exists(ps) || netTestRunning) return false;
        if (firstStart && File.Exists(Path.Combine(Config.Root, "nic-test.done"))) return false;
        if (firstStart)
        {
            // only after a restart that followed the network settings (adapter values apply at boot; during the
            // CuteOS install CuteTool already starts before the network step)
            string net = Path.Combine(Config.Root, "network-2.done");
            if (!File.Exists(net)) return false;
            DateTime boot = DateTime.Now - TimeSpan.FromSeconds((double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
            if (File.GetLastWriteTime(net) > boot) return false;
        }
        if (activeGame.Length > 0 || GameDetect.Detect().Length > 0) { if (!firstStart) Balloon("Close the game first - the network test restarts the adapter."); return false; }
        netTestRunning = true;
        Balloon("Network test running (10 to 20 minutes): finding the lowest-latency adapter values. The connection drops for a few seconds now and then - please don't game or download until it's done.");
        SynchronizationContext ui = SynchronizationContext.Current;
        Thread t = new Thread(delegate()
        {
            string summary = "";
            try
            {
                ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps + "\" -Auto");
                si.UseShellExecute = false; si.CreateNoWindow = true;
                using (Process p = Process.Start(si)) { if (!p.WaitForExit(30 * 60000)) { try { p.Kill(); } catch { } Log.W("network test: stopped after 30 min, adapter snapshot put back: " + PerfUi.Script("CuteOS-Network.ps1", "-Recover", 120)); } }
                string rep = Path.Combine(Config.Root, "nic-test.txt");
                if (File.Exists(rep)) { string[] lines = File.ReadAllLines(rep); if (lines.Length > 0) summary = lines[lines.Length - 1]; }
            }
            catch (Exception ex) { Log.W("network test: " + ex.Message); }
            if (firstStart)
            {
                // the CuteOS cleanup that normally runs at sign-in waited for the test - run it now, then launch
                try
                {
                    string clean = Path.Combine(Dir, "PUPPYTOOL-Clean.ps1");
                    if (File.Exists(clean))
                    {
                        ProcessStartInfo ci = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + clean + "\" -Now");
                        ci.UseShellExecute = false; ci.CreateNoWindow = true;
                        using (Process c = Process.Start(ci)) c.WaitForExit(180000);
                    }
                }
                catch (Exception ex) { Log.W("clean after network test: " + ex.Message); }
            }
            netTestRunning = false;
            string msg = "Network test done" + (summary.Length > 0 ? ": " + summary : "") + ". Details: C:\\ProgramData\\PUPPYOS\\nic-test.txt";
            if (ui != null) ui.Post(delegate { if (firstStart) { EnsureRust(); } Balloon(msg); }, null);
        });
        t.IsBackground = true; t.Start();
        return true;
    }
    // every start: make sure BOTH CuteOS plans exist (creates a missing one), then pick by mode in Tick()
    void EnsurePlans()
    {
        SynchronizationContext ui = SynchronizationContext.Current;
        Thread t = new Thread(delegate()
        {
            try
            {
                string ps = Path.Combine(Dir, "CuteOS-PowerPlans.ps1");
                if (File.Exists(ps))
                {
                    ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps + "\"");
                    si.UseShellExecute = false; si.CreateNoWindow = true;
                    using (Process p = Process.Start(si)) { if (!p.WaitForExit(90000)) Log.W("power plans: check still running after 90 s"); else Log.W("power plans checked (exit " + p.ExitCode + ")"); }
                }
            }
            catch (Exception ex) { Log.W("power plans: " + ex.Message); }
            if (ui != null) ui.Post(delegate { plansReady = true; }, null);
            else plansReady = true;
        });
        t.IsBackground = true; t.Start();
    }
    // 3.46.4: Check / Repair used to hide CuteTool and run a hidden script - if the script was missing or failed,
    // nothing happened at all. Now CuteTool stays open, says what is running, and reports a failure.
    readonly object scriptGate=new object();
    readonly HashSet<string> scriptJobs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string scriptMessage="",scriptLogPath="";bool scriptError;
    void ScriptNotice(string message,string log,bool error)
    {
        lock(scriptGate){scriptMessage=message;scriptLogPath=log;scriptError=error;}
        try{
            if(hud!=null&&hud.IsHandleCreated&&!hud.IsDisposed)hud.BeginInvoke((MethodInvoker)delegate{
                if(!hud.IsDisposed){hud.ScriptStatus(scriptMessage,scriptLogPath,scriptError);if(!hud.Visible)Balloon(scriptMessage);}
            });
        }catch(InvalidOperationException){}
    }
    public void RunScript(string label,string script,string args)
    {
        string key=script+"|"+args;
        lock(scriptGate){if(!scriptJobs.Add(key)){ScriptNotice(label+" is already running.","",false);return;}}
        ScriptNotice(label+" — running in background…","",false);
        ThreadPool.QueueUserWorkItem(delegate{
            try{
                ScriptRunner.Result r=ScriptRunner.Run(script,args);
                ScriptNotice(label+(r.Code==0?" — completed":" — ERROR (exit "+r.Code+")"),r.File,r.Code!=0);
            }finally{lock(scriptGate)scriptJobs.Remove(key);}
        });
    }
    void RunReport(string label,string script,string args,string doneMsg){RunScript(label,script,args);}
    void Ps(string script,string args,bool visible){RunScript(Path.GetFileNameWithoutExtension(script),script,args);}
    public Config Cfg { get { return cfg; } }
    public void Tool(string id)
    {
        if (id == "displaymanager" || id == "displayundo") { hud.ShowTool("display"); return; }
        if ((id == "restart64" || id == "displaymanager" || id == "displayundo") && activeGame.Length > 0) { Balloon("Close the game first - restarting the graphics driver would crash it."); return; }
        if (id == "trinity") { OpenTrinity(); return; }
        if (id == "explorerglass" && MessageBox.Show("Install the optional ExplorerBlurMica extension? It changes File Explorer only. Disable Explorer glass to undo it. Windows compatibility has not been verified on this PC.", "Explorer glass preview", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        RunScript(id=="nvprofile"?"NVIDIA profile":id,Path.Combine(Dir,"PUPPYTOOL-Tools.ps1"),"-Tool "+id+" -Quiet");
    }
    // update check first (when a token is saved), then open - like the other tools
    void OpenTrinity()
    {
        Trinity.Adopt(cfg);
        Balloon("Starting Trinity... first launch may take a little longer while it prepares its runtime.");
        bool have = File.Exists(Trinity.Exe(cfg));
        if (!GitHub.HasToken)
        {
            if (have) { try { Trinity.Launch(cfg); } catch (Exception ex) { Balloon("PUPPYTRINITY could not start: " + ex.Message); } }
            else { Balloon("Trinity downloads from your private GitHub repo - save a token first."); hud.ShowTool("updates"); }
            return;
        }
        Balloon(have ? "Trinity: checking for an update..." : "Downloading Trinity...");
        SynchronizationContext ui = SynchronizationContext.Current;
        bool gameNow = activeGame.Length > 0;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg = "";
            try { bool ch; string why = Trinity.Update(cfg, gameNow, out ch); if (ch) msg = "Trinity updated."; else if (why.Length > 0) msg = "Trinity update " + why + "."; }
            catch (Exception ex) { msg = "Trinity update check failed: " + ex.Message; Log.W(msg); }
            SendOrPostCallback go = delegate(object o)
            {
                if (msg.Length > 0) Balloon(msg);
                if (!File.Exists(Trinity.Exe(cfg))) return;
                try { Trinity.Launch(cfg); } catch (Exception ex) { Balloon("PUPPYTRINITY could not start: " + ex.Message); }
            };
            if (ui != null) ui.Post(go, null); else go(null);
        });
    }


    // Manual Trinity-only update check. Uses the same SHA-256 verified package path as automatic updates,
    // but does not launch Trinity afterwards; the user can open it when ready.
    void CheckTrinityUpdates()
    {
        Trinity.Adopt(cfg);
        if (!GitHub.HasToken)
        {
            Balloon("Save a GitHub read-only token first to check for Trinity updates.");
            hud.ShowTool("updates");
            return;
        }
        if (updBusy) { Balloon("An update check is already running."); return; }
        updBusy = true;
        SynchronizationContext ui = SynchronizationContext.Current;
        bool gameNow = activeGame.Length > 0;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg;
            try
            {
                bool changed;
                string why = Trinity.Update(cfg, gameNow, out changed);
                if (changed) msg = "Trinity downloaded and updated. Reopen it to use the new version.";
                else if (why.Length > 0) msg = "Trinity update deferred: " + why + ".";
                else msg = "Trinity is already up to date.";
            }
            catch (Exception ex)
            {
                msg = "Trinity update check failed: " + ex.Message;
                Log.W(msg);
            }
            SendOrPostCallback done = delegate(object o)
            {
                updBusy = false;
                Balloon(msg);
            };
            if (ui != null) ui.Post(done, null); else done(null);
        });
    }

    public void Action(string id)
    {
        string pub = Environment.GetEnvironmentVariable("PUBLIC");
        string manual = Path.Combine(pub, @"Desktop\CuteOS Manual");
        switch (id)
        {
            case "repair": RunReport("Repair CuteOS", Path.Combine(Dir, "PUPPYTOOL-Repair.ps1"), "", ""); break;
            case "health-stability": RunReport("Stability report", Path.Combine(Dir, "CuteOS-Health.ps1"), "-Action Stability", ""); break;
            case "health-snapshot": RunReport("Configuration snapshot", Path.Combine(Dir, "CuteOS-Health.ps1"), "-Action Snapshot", ""); break;
            case "health-compare": RunReport("Compare configuration", Path.Combine(Dir, "CuteOS-Health.ps1"), "-Action Compare", ""); break;
            case "health-drivers": RunReport("Driver-store audit", Path.Combine(Dir, "CuteOS-Health.ps1"), "-Action Drivers", ""); break;
            case "health-clean": Ps(Path.Combine(Dir, "CuteOS-Health.ps1"), "-Action DriverClean -Gui", false); break;
            case "health-experiment": Ps(Path.Combine(Dir, "CuteOS-Health.ps1"), "-Action Menu -Gui", false); break;
            case "clean": Balloon("Cleaning temp files and caches in the background..."); Ps(Path.Combine(Dir, "PUPPYTOOL-Clean.ps1"), "-Now", false); break;
            case "backup": Ps(Path.Combine(Dir, "PUPPYTOOL-Backup.ps1"), "-Backup -Gui", false); break;
            case "restore": Ps(Path.Combine(Dir, "PUPPYTOOL-Backup.ps1"), "-Restore -Gui", false); break;
            case "check":
                {
                    string chk = Path.Combine(Config.Root, "Check-CuteOS.ps1");
                    if (!File.Exists(chk)) foreach (string alt in new string[] { Path.Combine(Dir, "Check-CuteOS.ps1"), Path.Combine(Dir, @"..\Check-CuteOS.ps1"), Path.Combine(Dir, @"..\Extras\Check-CuteOS.ps1") }) if (File.Exists(alt)) { chk = alt; break; }
                    RunReport("CuteOS check", chk, "", "");
                }
                break;
            case "dns":
                try { ProcessStartInfo si = new ProcessStartInfo("ipconfig.exe", "/flushdns"); si.CreateNoWindow = true; si.UseShellExecute = false; Process.Start(si).WaitForExit(5000); Balloon("DNS cache flushed."); } catch { }
                break;
            case "tray": hud.ShowTool("tray"); break;
            case "logs": try { string logs = ScriptRunner.ActionLogFolder(); Directory.CreateDirectory(logs); Process.Start("explorer.exe", "\"" + logs + "\""); } catch { } break;
            case "manual": hud.Hide(); try { Process.Start("explorer.exe", "\"" + manual + "\""); } catch { } break;
            case "github": hud.ShowTool("updates"); break;
            
            case "more": ShowMenu(); break;
            case "eq":
                if (!EqInstalled || EqDetached()) { Ps(Path.Combine(Dir, "PUPPYTOOL-MusicEQ.ps1"), "-Install", false); }   // install, or re-attach in the Configurator
                else { cfg.MusicEq = !cfg.MusicEq; cfg.Save(); MusicEq(activeGame.Length > 0); Balloon(cfg.MusicEq ? "Music EQ ON - active at all times." : "Music EQ OFF."); }
                break;
            case "eqclarity": OrbitEq("Clarity"); break;
            case "eqair": OrbitEq("Air"); break;
            case "eqlegacy": OrbitEq("Legacy"); break;
            case "eqrestore": OrbitEq("Restore"); break;
            case "eqsetup": Ps(Path.Combine(Dir, "PUPPYTOOL-MusicEQ.ps1"), "-Install", false); break;
            case "timertest": hud.Hide(); RunTimerTest(); break;
            case "intelligence": hud.ShowTool("intelligence"); break;
            case "latency": hud.ShowTool("latency"); break;
            case "powerplans": hud.ShowTool("power"); break;
            case "hardware": hud.ShowTool("hardware"); break;
            case "uninstaller": hud.ShowTool("uninstaller"); break;
            case "autoruns": hud.ShowTool("startup"); break;
            case "cuteshell": hud.ShowTool("winrust"); break;
            case "cutelook": Ps(Path.Combine(Dir, "CuteOS-Look.ps1"), "", false); Balloon("Applying the CuteOS look (wallpaper, cursors, sounds, accent) - sign out once if Start/taskbar colours lag."); break;
            case "screenshot": hud.Hide(); PuppyScreenshot.Capture(); break;
            case "scheduler": hud.ShowTool("scheduler"); break;
            case "interrupts": hud.ShowTool("interrupts"); break;
            case "boostlog": hud.Hide(); OpenBoostLog(); break;
            case "driver": Ps(Path.Combine(Dir, "PUPPYTOOL-DriverModder.ps1"), "", false); break;
            case "diary":
                {
                    string sm = Diary.Summary(null);
                    string f = Path.Combine(Config.Root, "match-diary.txt");
                    try { File.WriteAllText(f, sm.Length > 0 ? sm + "\r\nAll matches: " + Diary.File_ : "Not enough matches yet - turn on Match report and play a few games with different settings.\r\n"); Process.Start("notepad.exe", "\"" + f + "\""); } catch { }
                }
                break;
            case "games":
                hud.ShowTool("games");
                break;
        }
    }
}

static class Program
{
    internal static volatile bool IntentionalExit;
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main(string[] args)
    {
        if (CopyPath.Handle(args)) return;   // right-click "Copy path as"
        if (CliCommands.Handle(args)) return;   // PUPPYTOOL.exe --cmd rpc on
        if (args.Length > 0 && args[0] == "--netecho") { NetProbe.Echo(NetProbe.Port, new ManualResetEvent(false)); return; }   // other side of the UDP test, runs until closed
        // A normal Start/taskbar launch opens the existing window. Logon and maintenance stay quiet.
        bool interactive = args.Length == 0 || args[0] == "--show";
        bool created;
        using (EventWaitHandle open = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CuteTool.OpenDashboard"))
        using (Mutex mx = new Mutex(true, @"Global\PUPPYTOOL", out created))
        {
            if (!created) {
                if (interactive) open.Set();
                return;
            }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Microsoft.Win32.SystemEvents.SessionEnding += delegate { IntentionalExit = true; };
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.W("error: " + e.Exception.Message + " | " + (e.Exception.StackTrace ?? "").Replace("\r\n", " > ")); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.W("CRASH: " + e.ExceptionObject); };
            using (TrayApp app = new TrayApp())
            using (Control dispatch = new Control())
            {
                dispatch.CreateControl();
                // The dispatcher survives HUD recreation when switching themes. No polling timer.
                RegisteredWaitHandle listener = ThreadPool.RegisterWaitForSingleObject(open, delegate {
                    try { dispatch.BeginInvoke((MethodInvoker)app.ShowHud); }
                    catch (InvalidOperationException) { /* Message loop has exited. */ }
                }, null, Timeout.Infinite, false);
                try {
                    if (interactive) dispatch.BeginInvoke((MethodInvoker)app.ShowHud);
                    Application.Run(app);
                } finally { listener.Unregister(null); }
            }
            if (!IntentionalExit) { Log.W("Unexpected dashboard message-loop exit; request task recovery."); Environment.ExitCode = 1; }
        }
    }
}

// CuteShell settings (taskbar, Start, Explorer, right-click menu). The engine is the separate Rust program
// cuteshell.exe; this window only edits %LOCALAPPDATA%\CuteOS\cuteshell.ini through its command line.
class CuteShellForm : PWindow
{
    static string Exe { get { return Path.Combine(Path.Combine(Config.Root, "PUPPYTOOL"), "cuteshell.exe"); } }
    static string Ini { get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuteOS"), "cuteshell.ini"); } }
    readonly Dictionary<string, string> cur = new Dictionary<string, string>();
    readonly Dictionary<string, string> changed = new Dictionary<string, string>();
    Label status; VButton applyBtn; bool busy;

    public CuteShellForm() : base("CuteShell", "Taskbar, Start menu, Explorer and right-click menu. Keep = leave Windows' own setting alone.", 1000, 772, true)
    {
        if (!File.Exists(Ini)) Run("status");
        LoadIni();
        PCard tb = new PCard(this, "Taskbar", 20, 86, 470, 512); tb.Hint = "  look needs the Windows 11 taskbar";
        int y = 42;
        Seg(tb, "Look", "taskbar.style", new string[] { "windows", "glass", "clear", "tint" }, new string[] { "Windows", "Glass", "Clear", "Tint" }, ref y);
        Seg(tb, "Opacity (glass / tint)", "taskbar.opacity", new string[] { "20", "35", "50", "75" }, new string[] { "20%", "35%", "50%", "75%" }, ref y);
        Seg(tb, "Alignment", "taskbar.alignment", new string[] { "keep", "left", "center" }, new string[] { "Keep", "Left", "Center" }, ref y);
        Seg(tb, "App names", "taskbar.labels", new string[] { "keep", "combine", "when_full", "never" }, new string[] { "Keep", "Icons only", "When full", "Always" }, ref y);
        Seg(tb, "Auto-hide", "taskbar.autohide", new string[] { "keep", "on", "off" }, new string[] { "Keep", "On", "Off" }, ref y);
        Seg(tb, "Other monitors", "taskbar.multimon", new string[] { "keep", "off", "all", "open" }, new string[] { "Keep", "Off", "All apps", "Where open" }, ref y);
        PSwitch line = new PSwitch(tb, "Hide the thin line on top of the taskbar", On("taskbar.hide_line"), 16, y + 2, 430);
        line.Changed += delegate { Mark("taskbar.hide_line", line.Checked ? "1" : "0"); };
        Ui.Wrap(tb, "Icon size, icon spacing and moving the taskbar to the top are not offered: Windows 11 lays those out in native code, so they would need Explorer to be patched.", 18, y + 44, 430, 52, Theme.Muted, 8.5f);

        PCard st = new PCard(this, "Start menu", 510, 86, 470, 160);
        PSwitch se = new PSwitch(st, "CuteShell Start (Windows key opens it)", On("start.enabled"), 16, 44, 430);
        se.Changed += delegate { Mark("start.enabled", se.Checked ? "1" : "0"); };
        Ui.Wrap(st, "The key hook pauses while a fullscreen game runs. Windows' own Start stays installed; turn this off to use it again.", 18, 76, 430, 36, Theme.Muted, 8.5f);
        VButton pin = new VButton(); pin.Text = "Edit pinned apps"; pin.Sub = "opens cuteshell.ini"; pin.SetBounds(16, 112, 220, 40); pin.Compact = true; st.Controls.Add(pin);
        pin.Click += delegate { try { Process.Start("notepad.exe", "\"" + Ini + "\""); } catch { } };

        PCard ex = new PCard(this, "Explorer & right-click menu", 510, 258, 470, 340);
        y = 42;
        Seg(ex, "Right-click menu", "explorer.context_menu", new string[] { "keep", "classic", "modern" }, new string[] { "Keep", "Classic", "Windows 11" }, ref y);
        Seg(ex, "File extensions", "explorer.extensions", new string[] { "keep", "show", "hide" }, new string[] { "Keep", "Show", "Hide" }, ref y);
        Seg(ex, "Hidden files", "explorer.hidden_files", new string[] { "keep", "show", "hide" }, new string[] { "Keep", "Show", "Hide" }, ref y);
        Seg(ex, "Compact view", "explorer.compact", new string[] { "keep", "on", "off" }, new string[] { "Keep", "On", "Off" }, ref y);
        Seg(ex, "Opens to", "explorer.launch_to", new string[] { "keep", "thispc", "home" }, new string[] { "Keep", "This PC", "Home" }, ref y);
        Seg(ex, "Gallery in sidebar", "explorer.gallery", new string[] { "keep", "show", "hide" }, new string[] { "Keep", "Show", "Hide" }, ref y);

        PCard ap = new PCard(this, "Appearance & safety", 20, 610, 960, 96);
        Button2(ap, "CuteOS look", "wallpaper, colours, cursors, sounds", 16, delegate { Ps(Path.Combine(Path.Combine(Config.Root, "PUPPYTOOL"), "CuteOS-Look.ps1")); Say("Applying the CuteOS look..."); });
        Button2(ap, "Check support", "what this Windows build can do", 252, delegate { RunAsync("status", null); });
        Button2(ap, "Restart Explorer", "finish menu / sidebar changes", 488, delegate { RunAsync("apply --restart-explorer", null); });
        Button2(ap, "Undo everything", "back to Windows' settings", 724, delegate {
            if (MessageBox.Show(this, "Put every Windows setting CuteShell changed back the way it was and remove the taskbar look? Explorer restarts (open folders close).", "CuteShell", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) RunAsync("restore --hard", null);
        });

        applyBtn = new VButton(); applyBtn.Text = "Apply"; applyBtn.Primary = true; applyBtn.SetBounds(820, 718, 160, 42); Controls.Add(applyBtn);
        applyBtn.Click += delegate { ApplyChanges(); };
        status = Ui.Wrap(this, File.Exists(Exe) ? "Pick settings, then Apply. Every change can be undone." : "CuteShell is still downloading (CuteTool fetches it from the release after an update - needs the GitHub token). Try again in a few minutes.", 22, 722, 780, 40, Theme.Muted, 8.5f);
        Finish();
    }

    void LoadIni()
    {
        cur.Clear();
        try
        {
            string sec = "";
            foreach (string raw in File.ReadAllLines(Ini))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith(";") || l.StartsWith("#")) continue;
                if (l.StartsWith("[") && l.EndsWith("]")) { sec = l.Substring(1, l.Length - 2).Trim().ToLowerInvariant(); continue; }
                int eq = l.IndexOf('='); if (eq <= 0) continue;
                cur[sec + "." + l.Substring(0, eq).Trim().ToLowerInvariant()] = l.Substring(eq + 1).Trim();
            }
        }
        catch { }
    }
    string Get(string k, string def) { string v; return cur.TryGetValue(k, out v) ? v.ToLowerInvariant() : def; }
    bool On(string k) { string v = Get(k, "0"); return v == "1" || v == "on" || v == "true"; }
    void Mark(string k, string v) { changed[k] = v; Say("Changed - press Apply."); }

    void Seg(Control p, string label, string key, string[] values, string[] names, ref int y)
    {
        Ui.Text(p, label, 18, y + 8, Theme.Text, 9f, false);
        int sel = Array.IndexOf(values, Get(key, values[0])); if (sel < 0) sel = 0;
        PSeg s = new PSeg(p, names, sel, 186, y, p.Width - 204);
        s.Changed += delegate { Mark(key, values[s.Selected]); };
        y += 40;
    }

    void Button2(Control p, string text, string sub, int x, EventHandler click)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub; b.SetBounds(x, 40, 220, 46); b.Click += click; p.Controls.Add(b);
    }

    void Say(string t) { if (status != null) status.Text = t; }

    static void Ps(string script)
    {
        try { ProcessStartInfo i = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\""); i.CreateNoWindow = true; i.UseShellExecute = false; Process.Start(i); } catch { }
    }

    static string Run(string args)
    {
        if (File.Exists(Path.Combine(Config.Root, "winrust-desktop.active"))) return "WinRust is active. Return to CuteShell from Desktop > WinRust first.";
        try
        {
            if (!File.Exists(Exe)) return "cuteshell.exe is missing";
            ProcessStartInfo i = new ProcessStartInfo(Exe, args); i.UseShellExecute = false; i.CreateNoWindow = true;
            using (Process p = Process.Start(i)) { p.WaitForExit(60000); }
            string last = Path.Combine(Path.GetDirectoryName(Ini), "cuteshell-last.txt");
            return File.Exists(last) ? File.ReadAllText(last).Trim() : "";
        }
        catch (Exception e) { return e.Message; }
    }

    void RunAsync(string args, Dictionary<string, string> sets)
    {
        if (busy) return; busy = true; Say("Working...");
        Thread t = new Thread(delegate()
        {
            if (sets != null) foreach (KeyValuePair<string, string> kv in sets) Run("set " + kv.Key + " " + kv.Value);
            bool restarting = args.IndexOf("--restart-explorer", StringComparison.Ordinal) >= 0;
            List<string> openFolders = restarting ? ExplorerFolders.Capture() : null;   // reopened after Explorer is back
            string r = Run(args);
            if (restarting) ExplorerFolders.Reopen(openFolders);
            bool restartHint = r.IndexOf("RESTART_EXPLORER_RECOMMENDED", StringComparison.Ordinal) >= 0;
            string shown = r.Replace("RESTART_EXPLORER_RECOMMENDED", "Restart Explorer to finish").Replace("\r\n", "  -  ");
            if (shown.Length > 420) shown = shown.Substring(0, 420) + "...";
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    busy = false; LoadIni(); Say(shown.Length > 0 ? shown : "Done.");
                    if (restartHint && MessageBox.Show(this, "The right-click menu / sidebar change finishes after Explorer restarts (your open folders close). Restart Explorer now?", "CuteShell", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        RunAsync("apply --restart-explorer", null);
                });
            }
            catch { busy = false; }
        });
        t.IsBackground = true; t.Start();
    }

    void ApplyChanges()
    {
        Dictionary<string, string> sets = new Dictionary<string, string>(changed);
        changed.Clear();
        RunAsync("apply", sets);
    }
}

