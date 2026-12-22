// PUPPYTOOL-Driver.cs - what the driver manager knows about an NVIDIA package (C# 5, no other CuteTool file needed, so
// PUPPYTOOL-DriverModder.ps1 can load it with Add-Type). It only reads: package manifests, INF files, catalogs, Windows'
// driver store. It never changes a driver file; the install itself is NVIDIA's own setup.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

public sealed class NvPackage { public string Name = "", Folder = "", Version = ""; public bool Hidden, HasDriver; public List<string> Requires = new List<string>(); }
public sealed class NvPlan { public List<string> Selected = new List<string>(), Added = new List<string>(), Missing = new List<string>(), Left = new List<string>(); public Dictionary<string, string> Because = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); public bool Ok { get { return Missing.Count == 0; } } }
public sealed class InfMatch { public bool Ok; public string Inf = "", HardwareId = "", Section = "", Why = "", DriverVer = "", Catalog = ""; public int MinBuild; public bool Exact; }
public sealed class CatalogResult { public bool Ok; public string Why = "", Signer = ""; public int Checked, Failed, NotChecked; public List<string> Bad = new List<string>(); }
public sealed class DriverNeed { public string Package = "", Title = "", Reason = ""; public bool Needed, Known = true; }
public sealed class DriverFootprint { public string Version = "", When = "", StoreFolder = ""; public double StoreMb, WorkingSetMb, CpuMsPerMinute; public int Files, Services, Processes, KernelModules; public List<string> ServiceNames = new List<string>(), ProcessNames = new List<string>(), ModuleNames = new List<string>(); }

public static class DriverLib
{
    static readonly StringComparer NoCase = StringComparer.OrdinalIgnoreCase;

    // ---------------------------------------------------------------- where the package comes from
    public static string CheckUrl(string url)
    {
        Uri u; if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return "not a web address"; if (u.Scheme != "https") return "not an encrypted (https) address";
        string h = u.Host.ToLowerInvariant(); if (!(h == "nvidia.com" || h.EndsWith(".nvidia.com"))) return "not an NVIDIA server: " + h; if (u.UserInfo.Length > 0 || !u.IsDefaultPort) return "unusual address";
        return u.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? "" : "not an installer";
    }
    // the signature itself is checked with Get-AuthenticodeSignature; this reads who signed: the O= part must be NVIDIA exactly
    public static bool IsNvidiaSubject(string subject) { return Regex.IsMatch(subject ?? "", "(^|,\\s*)O=\"?NVIDIA Corporation\"?\\s*(,|$)", RegexOptions.IgnoreCase); }

    // ---------------------------------------------------------------- packages and their dependencies (.nvi manifests)
    static string Fill(string s, Dictionary<string, string> vars) { for (int i = 0; i < 4 && s.IndexOf("${{", StringComparison.Ordinal) >= 0; i++) s = Regex.Replace(s, "\\$\\{\\{([^}]+)\\}\\}", delegate(Match m) { string v; return vars.TryGetValue(m.Groups[1].Value, out v) ? v : "?" + m.Groups[1].Value; }); return s; }
    public static NvPackage ReadManifest(string file)
    {
        XmlReaderSettings st = new XmlReaderSettings(); st.DtdProcessing = DtdProcessing.Prohibit; st.XmlResolver = null; XmlDocument d = new XmlDocument(); d.XmlResolver = null;
        using (XmlReader r = XmlReader.Create(file, st)) d.Load(r);
        XmlElement root = d.DocumentElement; if (root == null || root.Name != "nvi") return null; Dictionary<string, string> vars = new Dictionary<string, string>();
        foreach (XmlElement e in d.GetElementsByTagName("string")) { string n = e.GetAttribute("name"); if (n.Length > 0 && !vars.ContainsKey(n)) vars[n] = e.GetAttribute("value"); }
        NvPackage p = new NvPackage(); p.Name = Fill(root.GetAttribute("name"), vars); p.Version = Fill(root.GetAttribute("version"), vars); p.Hidden = root.GetAttribute("hidden") == "true"; p.HasDriver = root.GetAttribute("hasDriver") == "true"; p.Folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(file)));
        foreach (XmlElement e in d.GetElementsByTagName("package")) if (e.GetAttribute("type") == "requires") { string n = Fill(e.GetAttribute("package"), vars); if (n.Length > 0 && !p.Requires.Contains(n)) p.Requires.Add(n); }
        return p;
    }
    public static Dictionary<string, NvPackage> Packages(string dir)
    {
        Dictionary<string, NvPackage> all = new Dictionary<string, NvPackage>(NoCase);
        foreach (string sub in Directory.GetDirectories(dir)) foreach (string f in Directory.GetFiles(sub, "*.nvi")) { NvPackage p; try { p = ReadManifest(f); } catch (XmlException) { continue; } if (p != null && p.Name.Length > 0 && !all.ContainsKey(p.Name)) all[p.Name] = p; }
        return all;
    }
    // what NVIDIA Setup will install for this choice: the packages themselves plus everything they require
    public static NvPlan Plan(Dictionary<string, NvPackage> all, string[] wanted)
    {
        NvPlan r = new NvPlan(); Queue<string> q = new Queue<string>(); HashSet<string> seen = new HashSet<string>(NoCase);
        List<string> want = new List<string>(); want.Add("Display.Driver"); foreach (string w in wanted) if (!want.Exists(delegate(string x) { return NoCase.Equals(x, w); })) want.Add(w);
        foreach (string w in want) { if (!all.ContainsKey(w)) { r.Missing.Add(w); r.Because[w] = "not in this package"; continue; } r.Selected.Add(all[w].Name); q.Enqueue(w); seen.Add(w); }
        while (q.Count > 0) { string n = q.Dequeue(); foreach (string d in all[n].Requires) { if (!seen.Add(d)) continue; if (!all.ContainsKey(d)) { r.Missing.Add(d); r.Because[d] = "needed by " + n + ", but not in this package"; continue; } r.Added.Add(all[d].Name); r.Because[d] = "needed by " + n; q.Enqueue(d); } }
        foreach (NvPackage p in all.Values) if (!seen.Contains(p.Name)) r.Left.Add(p.Name); r.Left.Sort(NoCase); return r;
    }
    // NVIDIA renamed parts over the years: the first name this package really contains
    public static string ControlPanelPackage(Dictionary<string, NvPackage> all) { foreach (string n in new string[] { "Display.ControlPanel", "Display.NvApp.NvCPL" }) if (all.ContainsKey(n)) return n; return ""; }
    public static string[] Preset(string name, Dictionary<string, NvPackage> all, List<DriverNeed> needs)
    {
        List<string> l = new List<string>(); l.Add("Display.Driver");
        if (name == "GAMING") { string c = ControlPanelPackage(all); if (c.Length > 0) l.Add(c); foreach (DriverNeed n in needs) if (n.Needed && all.ContainsKey(n.Package) && !l.Contains(n.Package)) l.Add(n.Package); }
        return l.ToArray();
    }

    // ---------------------------------------------------------------- INF: does it really support this card on this Windows?
    static Dictionary<string, List<string>> Sections(string file)
    {
        Dictionary<string, List<string>> s = new Dictionary<string, List<string>>(NoCase); List<string> cur = null;
        using (StreamReader r = new StreamReader(file, Encoding.Default, true)) { string l; while ((l = r.ReadLine()) != null) { int c = Comment(l); if (c >= 0) l = l.Substring(0, c); l = l.Trim(); if (l.Length == 0) continue; if (l[0] == '[') { int e = l.IndexOf(']'); if (e < 0) continue; string n = l.Substring(1, e - 1).Trim(); if (!s.TryGetValue(n, out cur)) s[n] = cur = new List<string>(); } else if (cur != null) cur.Add(l); } }
        return s;
    }
    static int Comment(string l) { bool q = false; for (int i = 0; i < l.Length; i++) { if (l[i] == '"') q = !q; else if (l[i] == ';' && !q) return i; } return -1; }
    static string Val(Dictionary<string, List<string>> s, string section, string key) { List<string> l; if (!s.TryGetValue(section, out l)) return ""; foreach (string x in l) { int i = x.IndexOf('='); if (i > 0 && NoCase.Equals(x.Substring(0, i).Trim(), key)) return x.Substring(i + 1).Trim().Trim('"'); } return ""; }
    // ids: the device's hardware IDs, most specific first (that is how Windows lists them). arch: amd64 / arm64
    public static InfMatch MatchInf(string inf, string[] ids, int build, string arch)
    {
        InfMatch r = new InfMatch(); r.Inf = inf; Dictionary<string, List<string>> s; try { s = Sections(inf); } catch (Exception ex) { r.Why = ex.Message; return r; }
        r.DriverVer = Val(s, "Version", "DriverVer"); r.Catalog = Val(s, "Version", "CatalogFile"); if (r.Catalog.Length == 0) r.Catalog = Val(s, "Version", "CatalogFile.NTamd64");
        List<string> man; if (!s.TryGetValue("Manufacturer", out man)) { r.Why = "no manufacturer list"; return r; }
        string best = ""; int bestBuild = -1, lowest = int.MaxValue; bool otherArch = false; int bestId = int.MaxValue;
        foreach (string line in man)
        {
            int eq = line.IndexOf('='); string[] p = (eq >= 0 ? line.Substring(eq + 1) : line).Split(','); string models = p[0].Trim().Trim('"');
            for (int i = 1; i < p.Length; i++)
            {
                Match m = Regex.Match(p[i].Trim(), "^NT(x86|ia64|amd64|arm64|arm)?(?:\\.(\\d*))?(?:\\.(\\d*))?(?:\\.(\\d*))?(?:\\.(\\d*))?(?:\\.(\\d*))?$", RegexOptions.IgnoreCase); if (!m.Success) continue;
                if (!NoCase.Equals(m.Groups[1].Value, arch)) { otherArch = true; continue; } int b = 0; int.TryParse(m.Groups[6].Value, out b); string name = models + "." + p[i].Trim(); List<string> dev; if (!s.TryGetValue(name, out dev)) continue;
                foreach (string d in dev) { int e2 = d.IndexOf('='); if (e2 < 0) continue; string[] f = d.Substring(e2 + 1).Split(','); for (int k = 1; k < f.Length; k++) { string id = f[k].Trim(); for (int n = 0; n < ids.Length; n++) if (NoCase.Equals(ids[n], id)) { lowest = Math.Min(lowest, b); if (b > build) continue; if (b > bestBuild || (b == bestBuild && n < bestId)) { bestBuild = b; bestId = n; best = f[0].Trim(); r.HardwareId = id; } } } }
            }
        }
        if (best.Length > 0) { r.Ok = true; r.Section = best; r.MinBuild = bestBuild; r.Exact = r.HardwareId.IndexOf("SUBSYS_", StringComparison.OrdinalIgnoreCase) >= 0; }
        else if (lowest != int.MaxValue) r.Why = "needs Windows build " + lowest + " or newer (this is " + build + ")"; else r.Why = otherArch ? "this card is not listed for " + arch : "this card is not listed"; return r;
    }
    public static InfMatch FindInf(string dir, string[] ids, int build, string arch)
    {
        InfMatch best = null; string note = ""; foreach (string f in Directory.GetFiles(dir, "*.inf")) { InfMatch m = MatchInf(f, ids, build, arch); if (!m.Ok) { if (m.Why.StartsWith("needs")) note = m.Why; continue; } if (best == null || (m.Exact && !best.Exact)) best = m; }
        if (best != null) return best; InfMatch n = new InfMatch(); n.Why = note.Length > 0 ? note : "no file in this driver lists this card"; return n;
    }
    public static string[] HardwareIds(string instanceId) { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId)) { string[] v = k == null ? null : k.GetValue("HardwareID") as string[]; return v ?? new string[0]; } }

    // ---------------------------------------------------------------- catalog: is every driver file really in the signed list?
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WTCatalog { public uint cb; public uint Version; public string Cat; public string Tag; public string File; public IntPtr hFile; public IntPtr Hash; public uint HashLen; public IntPtr Ctx; public IntPtr hCatAdmin; }
    [StructLayout(LayoutKind.Sequential)] struct WTData { public uint cb; public IntPtr Policy, Sip; public uint Ui, Revoke, Choice; public IntPtr Info; public uint State; public IntPtr hState, Url; public uint Flags, Context; public IntPtr SigSettings; }
    [DllImport("wintrust.dll", ExactSpelling = true)] static extern int WinVerifyTrust(IntPtr h, ref Guid action, ref WTData d);
    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CryptCATAdminAcquireContext2(out IntPtr h, IntPtr sub, string alg, IntPtr policy, uint flags);
    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)] static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref uint cb, byte[] hash, uint flags);
    [DllImport("wintrust.dll", ExactSpelling = true)] static extern bool CryptCATAdminReleaseContext(IntPtr h, uint flags);
    static Guid Generic = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    // 0 = the catalog is validly signed and contains exactly this file
    public static int VerifyMember(string cat, string file)
    {
        int last = -1;
        foreach (string alg in new string[] { "SHA256", "SHA1" })
        {
            IntPtr adm; if (!CryptCATAdminAcquireContext2(out adm, IntPtr.Zero, alg, IntPtr.Zero, 0)) { last = Marshal.GetLastWin32Error(); continue; } IntPtr pc = IntPtr.Zero, ph = IntPtr.Zero;
            try
            {
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    IntPtr h = fs.SafeFileHandle.DangerousGetHandle(); uint n = 0; CryptCATAdminCalcHashFromFileHandle2(adm, h, ref n, null, 0); if (n == 0) { last = Marshal.GetLastWin32Error(); continue; } byte[] hash = new byte[n]; if (!CryptCATAdminCalcHashFromFileHandle2(adm, h, ref n, hash, 0)) { last = Marshal.GetLastWin32Error(); continue; }
                    WTCatalog c = new WTCatalog(); c.cb = (uint)Marshal.SizeOf(typeof(WTCatalog)); c.Cat = cat; c.Tag = BitConverter.ToString(hash).Replace("-", ""); c.File = file; c.hFile = h; ph = Marshal.AllocHGlobal(hash.Length); Marshal.Copy(hash, 0, ph, hash.Length); c.Hash = ph; c.HashLen = n; c.hCatAdmin = adm;
                    pc = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WTCatalog))); Marshal.StructureToPtr(c, pc, false);
                    WTData d = new WTData(); d.cb = (uint)Marshal.SizeOf(typeof(WTData)); d.Ui = 2; d.Revoke = 0; d.Choice = 2; d.Info = pc; d.State = 1; d.Flags = 0x1000;   // no UI, catalog, cached revocation only
                    last = WinVerifyTrust(new IntPtr(-1), ref Generic, ref d); d.State = 2; WinVerifyTrust(new IntPtr(-1), ref Generic, ref d); if (last == 0) return 0;
                }
            }
            finally { if (pc != IntPtr.Zero) { Marshal.DestroyStructure(pc, typeof(WTCatalog)); Marshal.FreeHGlobal(pc); } if (ph != IntPtr.Zero) Marshal.FreeHGlobal(ph); CryptCATAdminReleaseContext(adm, 0); }
        }
        return last == 0 ? -1 : last;
    }
    static void Expand(string from, string to) { ProcessStartInfo si = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "expand.exe"), "\"" + from + "\" \"" + to + "\""); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; using (Process p = Process.Start(si)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); } }
    // checks the INF and every file it installs. everyFile = false: the INF and all .sys files (the part that runs in the kernel)
    public static CatalogResult CheckPackage(string inf, bool everyFile, Action<string> progress)
    {
        CatalogResult r = new CatalogResult(); string dir = Path.GetDirectoryName(inf); Dictionary<string, List<string>> s = Sections(inf); string cn = Val(s, "Version", "CatalogFile"); if (cn.Length == 0) cn = Val(s, "Version", "CatalogFile.NTamd64");
        if (cn.Length == 0) { r.Why = Path.GetFileName(inf) + " names no catalog"; return r; } string cat = Path.Combine(dir, Path.GetFileName(cn)); if (!File.Exists(cat)) { r.Why = "the catalog " + cn + " is missing"; return r; }
        try { r.Signer = X509Certificate.CreateFromSignedFile(cat).Subject; } catch { r.Why = "the catalog is not signed"; return r; }
        List<string> files = new List<string>(); files.Add(inf); List<string> src;
        foreach (string sec in new string[] { "SourceDisksFiles", "SourceDisksFiles.amd64" }) if (s.TryGetValue(sec, out src)) foreach (string l in src) { int i = l.IndexOf('='); if (i <= 0) continue; string name = l.Substring(0, i).Trim().Trim('"'); if (!everyFile && !name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)) continue; string[] f = l.Substring(i + 1).Split(','); string sub = f.Length > 1 ? f[1].Trim().Trim('"') : ""; files.Add(Path.Combine(Path.Combine(dir, sub), name)); }
        string tmp = Path.Combine(Path.GetTempPath(), "CuteOS-cat-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string f in files)
            {
                string use = f; if (!File.Exists(use)) { string packed = f.Substring(0, f.Length - 1) + "_"; if (!File.Exists(packed)) { r.NotChecked++; continue; } Directory.CreateDirectory(tmp); use = Path.Combine(tmp, Path.GetFileName(f)); Expand(packed, use); if (!File.Exists(use)) { r.NotChecked++; continue; } }
                if (progress != null) progress(Path.GetFileName(f)); r.Checked++; int rc = VerifyMember(cat, use); if (rc != 0) { r.Failed++; if (r.Bad.Count < 5) r.Bad.Add(Path.GetFileName(f) + " (0x" + rc.ToString("X8") + ")"); } if (use != f) File.Delete(use);
            }
        }
        finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }
        bool sys = false; foreach (string f in files) if (f.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)) sys = true;
        r.Ok = r.Failed == 0 && r.Checked > (sys ? 1 : 0); if (!r.Ok) r.Why = r.Failed > 0 ? "not in the signed catalog: " + string.Join(", ", r.Bad.ToArray()) : "the driver's .sys files were not found, so they could not be checked"; return r;
    }

    // ---------------------------------------------------------------- which optional parts this PC uses
    public static List<DriverNeed> Needs()
    {
        List<DriverNeed> l = new List<DriverNeed>(); DriverNeed n;
        n = new DriverNeed(); n.Package = "HDAudio.Driver"; n.Title = "Sound through HDMI / DisplayPort"; string audio = NvidiaAudioInUse(); n.Needed = audio.Length > 0; n.Reason = n.Needed ? "in use: " + audio : "no monitor or TV is playing sound through the graphics card"; l.Add(n);
        n = new DriverNeed(); n.Package = "USBC"; n.Title = "USB-C port on the graphics card"; n.Needed = PciPresent("VEN_10DE", "0c0330") || PciPresent("VEN_10DE", "0c8000"); n.Reason = n.Needed ? "the card has a USB-C controller" : "this card has none"; l.Add(n);
        n = new DriverNeed(); n.Package = "Display.PhysX"; n.Title = "PhysX runtime"; string g = PhysXGame(); n.Needed = g.Length > 0; n.Reason = n.Needed ? "found an older game that loads it: " + g : "no installed Steam game was found that loads it (only games from about 2006 to 2013 do)"; n.Known = false; l.Add(n);
        string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVIDIA App"); bool rec = Process.GetProcessesByName("nvsphelper64").Length > 0;
        n = new DriverNeed(); n.Package = "Display.NvApp"; n.Title = "NVIDIA App (overlay, recording, Instant Replay)"; n.Needed = Directory.Exists(app) && rec; n.Reason = rec ? "its recording helper is running now" : Directory.Exists(app) ? "installed, but its recording part is not running" : "not installed"; l.Add(n);
        bool bc = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVIDIA Broadcast")); n = new DriverNeed(); n.Package = "NVIDIA Broadcast"; n.Title = "NVIDIA Broadcast"; n.Needed = bc; n.Reason = bc ? "installed on its own - the driver install does not touch it" : "not installed"; l.Add(n); return l;
    }
    static string NvidiaAudioInUse()
    {
        try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render"))
                if (k != null) foreach (string id in k.GetSubKeyNames()) using (RegistryKey e = k.OpenSubKey(id)) using (RegistryKey p = k.OpenSubKey(id + @"\Properties")) { if (e == null || p == null) continue; object st = e.GetValue("DeviceState"); if (!(st is int) || ((int)st & 0xF) != 1) continue; string dev = p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string ?? "", name = p.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string ?? ""; if (dev.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) return name.Length > 0 ? name : dev; }
        }
        catch { }
        return "";
    }
    static bool PciPresent(string ven, string cls)
    {
        try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI")) if (k != null) foreach (string d in k.GetSubKeyNames()) { if (d.IndexOf(ven, StringComparison.OrdinalIgnoreCase) < 0) continue; using (RegistryKey i = k.OpenSubKey(d)) foreach (string x in i.GetSubKeyNames()) using (RegistryKey v = i.OpenSubKey(x)) { string[] c = v == null ? null : v.GetValue("CompatibleIDs") as string[]; if (c != null) foreach (string s in c) if (s.IndexOf("CC_" + cls, StringComparison.OrdinalIgnoreCase) >= 0) return true; } } } catch { } return false;
    }
    static string PhysXGame()
    {
        try
        {
            string steam = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string; if (steam == null) return ""; List<string> libs = new List<string>(); libs.Add(steam); string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf"); if (File.Exists(vdf)) foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"")) libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            foreach (string lib in libs) { string c = Path.Combine(lib, @"steamapps\common"); if (!Directory.Exists(c)) continue; foreach (string g in Directory.GetDirectories(c)) if (HasFile(g, 3)) return Path.GetFileName(g); }
        }
        catch { }
        return "";
    }
    static bool HasFile(string dir, int depth) { try { foreach (string f in new string[] { "PhysXLoader.dll", "PhysXLoader64.dll" }) if (File.Exists(Path.Combine(dir, f))) return true; if (depth > 0) foreach (string d in Directory.GetDirectories(dir)) if (HasFile(d, depth - 1)) return true; } catch { } return false; }

    // ---------------------------------------------------------------- what the installed driver costs
    public static string ShortVersion(string win) { string d = Regex.Replace(win ?? "", "[^0-9]", ""); return d.Length < 5 ? "" : d.Substring(d.Length - 5, 3) + "." + d.Substring(d.Length - 2); }
    [DllImport("psapi.dll")] static extern bool EnumDeviceDrivers([Out] IntPtr[] a, uint cb, out uint need);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] static extern uint GetDeviceDriverBaseNameW(IntPtr b, StringBuilder s, uint n);
    static bool IsNv(string n) { return Regex.IsMatch(n, "^(nv(idia|display|container|sphelper|telemetry|broadcast|lddmkm|vad|hda|vhci|pcf|module|streaming|app|topps|cpl)|NVIDIA )", RegexOptions.IgnoreCase); }
    public static DriverFootprint Footprint(int seconds)
    {
        DriverFootprint f = new DriverFootprint(); f.When = DateTime.Now.ToString("s");
        try
        {
            using (RegistryKey c = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}")) if (c != null) foreach (string k in c.GetSubKeyNames()) { if (k.Length != 4) continue; using (RegistryKey a = c.OpenSubKey(k)) { if (a == null || (a.GetValue("ProviderName") as string ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0) continue; f.Version = ShortVersion(a.GetValue("DriverVersion") as string); object um = a.GetValue("UserModeDriverName"); string[] ul = um as string[]; string u = ul != null && ul.Length > 0 ? ul[0] : um as string; if (u != null && u.IndexOf("FileRepository", StringComparison.OrdinalIgnoreCase) >= 0) f.StoreFolder = Path.GetDirectoryName(u); break; } }
            if (f.StoreFolder.Length > 0 && Directory.Exists(f.StoreFolder)) foreach (string x in Directory.GetFiles(f.StoreFolder, "*", SearchOption.AllDirectories)) { f.Files++; f.StoreMb += new FileInfo(x).Length / 1048576.0; }
        }
        catch { }
        try { using (RegistryKey s = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")) foreach (string n in s.GetSubKeyNames()) if (IsNv(n)) { f.Services++; f.ServiceNames.Add(n); } } catch { }
        Dictionary<int, double> cpu = new Dictionary<int, double>(); foreach (Process p in Process.GetProcesses()) { try { if (IsNv(p.ProcessName)) { f.Processes++; f.ProcessNames.Add(p.ProcessName); f.WorkingSetMb += p.WorkingSet64 / 1048576.0; cpu[p.Id] = p.TotalProcessorTime.TotalMilliseconds; } } catch { } p.Dispose(); }
        if (seconds > 0 && cpu.Count > 0) { System.Threading.Thread.Sleep(seconds * 1000); foreach (KeyValuePair<int, double> e in cpu) try { using (Process p = Process.GetProcessById(e.Key)) f.CpuMsPerMinute += (p.TotalProcessorTime.TotalMilliseconds - e.Value) * 60 / seconds; } catch { } }
        try { uint need; IntPtr[] a = new IntPtr[1024]; if (EnumDeviceDrivers(a, (uint)(a.Length * IntPtr.Size), out need)) for (int i = 0; i < Math.Min(a.Length, need / IntPtr.Size); i++) { StringBuilder b = new StringBuilder(260); if (GetDeviceDriverBaseNameW(a[i], b, 260) > 0 && IsNv(b.ToString())) { f.KernelModules++; f.ModuleNames.Add(b.ToString()); } } } catch { }
        return f;
    }
}
