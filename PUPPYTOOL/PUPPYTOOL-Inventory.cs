// PUPPYTOOL-Inventory.cs - every performance setting CuteOS touches, with its evidence, its real value on this PC, what
// it was before, and settings that work against each other (C# 5). The facts are in optimizations.json (also readable by
// other programs); this file reads the PC and adds the live half. Nothing here writes: changes go through TweakEngine.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

sealed class OptReg { public string Hive = "HKLM", Path = "", Name = "", Kind = "dword", Cute = "", Default; }
sealed class OptItem
{
    public string Id = "", Area = "", Name = "", Level = "", Evidence = "", Effect = "", Mechanism = "", Advice = "", Risk = "low", Restart = "none", Hardware = "", Builds = "", Verify = "", Rollback = "", File = "", SetBy = ""; public bool Experiment;
    public readonly List<OptReg> Regs = new List<OptReg>();
    public string AdviceText { get { return Advice == "keep" ? "Keep the CuteOS value" : Advice == "default" ? "Use the Windows default" : "Test it on this PC"; } }
    public string RestartText { get { return Restart == "reboot" ? "Restart Windows" : Restart == "signout" ? "Sign out" : "None"; } }
}
sealed class OptConflict { public string Title = "", Why = "", Fix = "", OptId = ""; public bool Serious; }

static class Inventory
{
    static List<OptItem> all; public static string CheckedOn = "";
    static string S(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; }
    public static string FilePath { get { string dir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), a = Path.Combine(dir, "optimizations.json"), b = Path.Combine(Path.Combine(dir, "PUPPYTOOL"), "optimizations.json"); return File.Exists(a) ? a : File.Exists(b) ? b : Path.Combine(Path.Combine(Config.Root, "PUPPYTOOL"), "optimizations.json"); } }
    public static List<OptItem> All { get { if (all == null) try { all = Parse(File.ReadAllText(FilePath, Encoding.UTF8)); } catch (Exception ex) { Log.W("inventory: " + ex.Message); all = new List<OptItem>(); } return all; } }
    public static OptItem Find(string id) { foreach (OptItem o in All) if (o.Id == id) return o; return null; }
    public static List<OptItem> Parse(string json)
    {
        List<OptItem> l = new List<OptItem>(); Dictionary<string, object> root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        Dictionary<string, object> c = root["checked"] as Dictionary<string, object>; if (c != null) CheckedOn = "Windows " + S(c, "windows") + ", NVIDIA " + S(c, "nvidia") + ", Realtek " + S(c, "realtek");
        foreach (object x in (System.Collections.IEnumerable)root["items"])
        {
            Dictionary<string, object> d = (Dictionary<string, object>)x; OptItem o = new OptItem(); o.Id = S(d, "id"); o.Area = S(d, "area"); o.Name = S(d, "name"); o.Level = S(d, "level"); o.Evidence = S(d, "evidence"); o.Effect = S(d, "effect"); o.Mechanism = S(d, "mechanism"); o.Advice = S(d, "advice"); o.Risk = S(d, "risk"); o.Restart = S(d, "restart"); o.Hardware = S(d, "hardware"); o.Builds = S(d, "builds"); o.Verify = S(d, "verify"); o.Rollback = S(d, "rollback"); o.File = S(d, "file"); o.SetBy = S(d, "setby"); o.Experiment = S(d, "experiment") == "True";
            foreach (object y in (System.Collections.IEnumerable)d["regs"]) { Dictionary<string, object> q = (Dictionary<string, object>)y; OptReg r = new OptReg(); r.Hive = S(q, "hive"); r.Path = S(q, "path"); r.Name = S(q, "name"); r.Kind = S(q, "kind"); r.Cute = S(q, "cute"); r.Default = q.ContainsKey("default") && q["default"] != null ? S(q, "default") : null; o.Regs.Add(r); }
            l.Add(o);
        }
        return l;
    }

    // ---- live half
    static string gpuKey, tcpIf;
    public static string ClassKey(string cls, string provider)
    {
        string root = @"SYSTEM\CurrentControlSet\Control\Class\" + cls; try { using (RegistryKey c = Registry.LocalMachine.OpenSubKey(root)) if (c != null) foreach (string s in c.GetSubKeyNames()) { if (s.Length != 4) continue; try { using (RegistryKey k = c.OpenSubKey(s)) if (k != null && (k.GetValue("ProviderName") as string ?? "").IndexOf(provider, StringComparison.OrdinalIgnoreCase) >= 0) return root + "\\" + s; } catch { } } } catch { } return "";
    }
    public static string Resolve(string path)
    {
        if (path.StartsWith("{nvidia}", StringComparison.Ordinal)) { if (ClassKey("{4d36e968-e325-11ce-bfc1-08002be10318}", "NVIDIA").Length == 0) return ""; return path.Substring(8); }
        if (path == "{gpu}") { if (gpuKey == null) gpuKey = ClassKey("{4d36e968-e325-11ce-bfc1-08002be10318}", "NVIDIA"); return gpuKey; }
        if (path == "{tcpif}") { if (tcpIf == null) { tcpIf = ""; try { foreach (System.Net.NetworkInformation.NetworkInterface n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) if (n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0) { tcpIf = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + n.Id; break; } } catch { } } return tcpIf; }
        return path;
    }
    public static void Read(OptReg r, out string kind, out string data)
    {
        kind = "none"; data = ""; string p = Resolve(r.Path); if (p.Length == 0) { kind = "missing"; return; } TweakEngine.Read(r.Hive, p, r.Name, out kind, out data);
        if (kind == "other") try { using (RegistryKey b = RegistryKey.OpenBaseKey(r.Hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64)) using (RegistryKey k = b.OpenSubKey(p)) { byte[] v = k == null ? null : k.GetValue(r.Name) as byte[]; if (v != null) data = BitConverter.ToString(v).Replace("-", ""); } } catch { }
    }
    static bool IsCute(OptReg r, string kind, string data) { if (r.Kind == "binary") return kind == "other"; return kind == r.Kind && string.Equals(data, r.Cute, StringComparison.OrdinalIgnoreCase); }
    static bool IsDefault(OptReg r, string kind, string data) { return kind == "none" || (r.Default != null && data == r.Default); }
    public static string Current(OptItem o)
    {
        int cute = 0, def = 0, gone = 0; foreach (OptReg r in o.Regs) { string k, d; Read(r, out k, out d); if (k == "missing") { gone++; continue; } if (IsCute(r, k, d)) cute++; else if (IsDefault(r, k, d)) def++; }
        int n = o.Regs.Count; if (gone == n) return "Not on this PC"; if (cute == n) return o.SetBy == "playbook" ? "CuteOS value" : "Set"; if (def == n) return "Default"; return cute == 0 && def == 0 ? "Other value" : "Mixed";
    }
    public static string CurrentText(OptItem o)
    {
        StringBuilder sb = new StringBuilder(); foreach (OptReg r in o.Regs) { string k, d; Read(r, out k, out d); if (sb.Length > 0) sb.Append("; "); sb.Append(r.Name).Append(" = ").Append(k == "missing" ? "no such device" : k == "none" ? "not set" : d); } return sb.ToString();
    }
    // what was there before CuteTool changed it. Older changes (by the playbook) were not recorded: say so.
    public static string OriginalText(OptItem o, List<TwLogEntry> hist)
    {
        StringBuilder sb = new StringBuilder(); bool any = false;
        foreach (OptReg r in o.Regs) { string p = Resolve(r.Path), was = null; foreach (TwLogEntry e in hist) if (e.Hive == r.Hive && string.Equals(e.Path, p, StringComparison.OrdinalIgnoreCase) && string.Equals(e.Name, r.Name, StringComparison.OrdinalIgnoreCase)) { was = e.OldKind == "none" ? "not set" : e.OldData; break; } if (was != null) any = true; if (sb.Length > 0) sb.Append("; "); sb.Append(r.Name).Append(" = ").Append(was ?? "not recorded (Windows: " + (r.Default ?? "not set") + ")"); }
        if (!any && Current(o) != "CuteOS value") return "no change recorded. A fresh Windows has: " + Defaults(o); return any ? sb.ToString() : "Set during the CuteOS install, so the earlier value was not recorded. A fresh Windows has: " + Defaults(o);
    }
    static string Defaults(OptItem o) { List<string> l = new List<string>(); foreach (OptReg r in o.Regs) l.Add(r.Name + " " + (r.Default == null ? "not set" : "= " + r.Default)); return string.Join("; ", l.ToArray()); }
    public static Tweak AsTweak(OptItem o)
    {
        Tweak t = new Tweak(); t.Id = "opt." + o.Id; t.Name = o.Name; t.Category = "Performance"; t.Risk = o.Risk; t.Restart = o.Restart; if (!o.Experiment) return t; foreach (OptReg r in o.Regs) { string p = Resolve(r.Path); if (p.Length == 0 || r.Kind == "binary") continue; TwReg q = new TwReg(); q.Hive = r.Hive; q.Path = p; q.Name = r.Name; q.Kind = r.Kind; q.Data = r.Cute; q.OffData = r.Default; q.NeedKey = r.Path == "{gpu}" || r.Path.StartsWith("{nvidia}", StringComparison.Ordinal); t.Regs.Add(q); } return t;
    }
    // Restore = undo of the newest change made here that is not undone yet
    public static string LastBatch(OptItem o, List<TwLogEntry> hist) { for (int i = hist.Count - 1; i >= 0; i--) if (hist[i].TweakId == "opt." + o.Id && hist[i].Action != "undo" && !TweakEngine.IsUndone(hist, hist[i].Batch)) return hist[i].Batch; return ""; }

    // ---- is the name in the file that would have to read it? Absence is strong evidence, presence proves nothing about the effect.
    public static Dictionary<string, bool> NamesIn(string file, IEnumerable<string> names)
    {
        Dictionary<string, bool> o = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); List<string> want = new List<string>(names); foreach (string n in want) o[n] = false;
        List<byte[]>[] first = new List<byte[]>[256]; Dictionary<byte[], string> back = new Dictionary<byte[], string>(); int longest = 0;
        foreach (string n in want) foreach (Encoding e in new Encoding[] { Encoding.ASCII, Encoding.Unicode }) { byte[] p = e.GetBytes(n); if (p.Length == 0) continue; longest = Math.Max(longest, p.Length); if (first[p[0]] == null) first[p[0]] = new List<byte[]>(); first[p[0]].Add(p); back[p] = n; }
        using (FileStream f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
        {
            byte[] b = new byte[(4 << 20) + longest]; int keep = 0;
            while (true) { int n = f.Read(b, keep, b.Length - keep); if (n <= 0) break; int len = keep + n; for (int i = 0; i < len; i++) { List<byte[]> c = first[b[i]]; if (c == null) continue; foreach (byte[] p in c) { if (i + p.Length > len) continue; int k = 1; while (k < p.Length && b[i + k] == p[k]) k++; if (k == p.Length) o[back[p]] = true; } } keep = Math.Min(longest, len); Buffer.BlockCopy(b, len - keep, b, 0, keep); }
        }
        return o;
    }
    public static string FileFor(string name)
    {
        string sys = Environment.SystemDirectory; if (name == "nvlddmkm.sys") { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm")) { string p = k == null ? "" : k.GetValue("ImagePath") as string ?? ""; p = p.Replace(@"\SystemRoot", Environment.GetEnvironmentVariable("SystemRoot")); if (p.StartsWith("System32", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot"), p); if (p.Length > 0 && File.Exists(p)) return p; } } catch { } return ""; }
        foreach (string p in new string[] { Path.Combine(sys, name), Path.Combine(Path.Combine(sys, "drivers"), name) }) if (File.Exists(p)) return p; return "";
    }
    public static string CheckFile(OptItem o)
    {
        if (o.File.Length == 0) return "This setting has no single file that could be searched."; string f = FileFor(o.File); if (f.Length == 0) return o.File + " is not on this PC.";
        List<string> names = new List<string>(); foreach (OptReg r in o.Regs) if (!names.Contains(r.Name)) names.Add(r.Name); List<string> yes = new List<string>(), no = new List<string>(); foreach (KeyValuePair<string, bool> k in NamesIn(f, names)) (k.Value ? yes : no).Add(k.Key);
        string v = ""; try { v = " " + FileVersionInfo.GetVersionInfo(f).FileVersion; } catch { }
        return o.File + v + ": " + (yes.Count > 0 ? "contains " + string.Join(", ", yes.ToArray()) : "") + (yes.Count > 0 && no.Count > 0 ? ". " : "") + (no.Count > 0 ? "does not contain " + string.Join(", ", no.ToArray()) : "") + ". A name in the file does not prove an effect; a missing name means this file does not read it as text.";
    }

    // ---- settings that work against each other. Pure: takes a reader, so it can be tested.
    public delegate string Reader(string hive, string path, string name);
    static string Live(string hive, string path, string name) { OptReg r = new OptReg(); r.Hive = hive; r.Path = path; r.Name = name; string k, d; Read(r, out k, out d); return k == "none" || k == "missing" ? "" : d; }
    static void C(List<OptConflict> l, bool serious, string title, string why, string fix, string id) { OptConflict c = new OptConflict(); c.Serious = serious; c.Title = title; c.Why = why; c.Fix = fix; c.OptId = id; l.Add(c); }
    public static List<OptConflict> Conflicts() { return Conflicts(Live, Config.Load(), IrqPins.Read(CpuTopology.Current, null), DeviceMap.WiredWithoutRss()); }
    public static List<OptConflict> Conflicts(Reader rd, Config cfg, Dictionary<string, int> pins, string nicWithoutRss)
    {
        List<OptConflict> l = new List<OptConflict>(); const string GD = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", K = @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", GCS = @"System\GameConfigStore";
        string hags = rd("HKLM", GD, "HwSchMode"), pre = rd("HKLM", GD + @"\Scheduler", "EnablePreemption"); bool reserved = rd("HKLM", K, "ReservedCpuSets").Trim('0').Length > 0;
        if (hags == "2" && pre == "0") C(l, true, "Hardware GPU scheduling is on while GPU preemption is off", "Both change who decides what the graphics card does next. With both changed, a stutter cannot be traced to one of them.", "Put preemption back to the Windows default first, then test hardware scheduling alone.", "gpu.preempt-win");
        if (pre == "0" && rd("HKLM", @"SYSTEM\CurrentControlSet\Services\nvlddmkm", "DisablePreemption") == "1") C(l, false, "Preemption is switched off twice", "Once in Windows and once in the NVIDIA driver. Nobody has measured what the two do together.", "Test them one at a time.", "gpu.preempt-nv");
        if (reserved && cfg.ThreadBoost && cfg.BoostMode != SchedMode.Native) C(l, false, "Core 0 is taken away from games all the time", "ThreadBoost already avoids core 0 when interrupts keep it busy. The permanent reservation also applies when core 0 is free, so games lose a fast core.", "Turn off 'Always keep core 0 free' on the ThreadBoost page, restart, and compare.", "cpu.core0");
        if (rd("HKLM", @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode") == "5" && rd("HKCU", @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings").Contains("SwapEffectUpgradeEnable=1")) C(l, true, "Overlays are off but windowed optimizations are on", "The windowed optimization wants the direct display path. Without overlay planes Windows has to compose the picture again as soon as anything covers the game.", "Use the Windows default for multiplane overlay unless your monitor flickers.", "gpu.mpo");
        if (rd("HKCU", GCS, "GameDVR_FSEBehaviorMode").Length > 0 && rd("HKCU", GCS, "GameDVR_FSEBehavior") == "2" && rd("HKCU", @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings").Contains("SwapEffectUpgradeEnable=1")) C(l, false, "Two different display paths are preferred", "One setting asks for classic exclusive fullscreen, the other improves borderless windows. Each game uses only one of them.", "Fine as it is if you play in borderless. For fullscreen DirectX 11 games compare both.", "gpu.fse");
        if (rd("HKLM", K, "InterruptSteeringFlags") == "1" && pins.Count > 0) C(l, false, "Interrupts are fixed and steered at the same time", "Some devices are pinned to a core while Windows is told to move interrupts around by itself.", "Keep the pins and test without the steering value, or the other way round.", "cpu.steer");
        foreach (KeyValuePair<string, int> p in pins) if (p.Value >= 3) C(l, true, p.Value + " devices send their interrupts to one core", "Their driver work waits in one queue on that core (" + CoreName(p.Key) + ").", "Open the device map and leave at most two busy devices on one core.", "");
        if (nicWithoutRss.Length > 0) C(l, false, "Queue settings on a network driver without queues", nicWithoutRss + " has RSS values in the registry, but its driver does not offer RSS, so it never reads them.", "Re-apply the network settings on the Network page: they are cleaned up.", "");
        string dma = rd("HKLM", @"SYSTEM\CurrentControlSet\Services\nvlddmkm\Parameters", "DmaRemappingCompatible"); if (dma == "0") C(l, false, "A value from NVIDIA's own setup is overwritten", "The driver installs DmaRemappingCompatible = 3 and CuteOS changes it to 0.", "Use the default.", "gpu.dma");
        if (rd("HKLM", @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff") == "1" && cfg.ThreadBoost && cfg.BoostMode != SchedMode.Native) C(l, true, "Power throttling is off but ThreadBoost needs it", "ThreadBoost asks Windows to run background programs in efficiency mode. This switch cancels that.", "Use the default for power throttling.", "cpu.throttle");
        if (rd("HKLM", GD, "TdrDelay") == "8" && pre == "0") C(l, false, "A stuck graphics driver freezes the screen for 8 seconds", "Preemption is off, so a hang is more likely to block everything, and the timeout is four times as long.", "Use the default for the GPU timeout.", "gpu.tdr");
        return l;
    }
    static string CoreName(string key) { foreach (CpuLp x in CpuTopology.Current.Lps) if (x.CoreKey == key) return "logical processor " + x.Number; return "core " + key; }

    // full machine-readable copy with the live values: C:\ProgramData\PUPPYOS\optimization-inventory.json
    public static string Export()
    {
        List<TwLogEntry> hist = TweakEngine.ReadLog(); List<object> items = new List<object>(); int build = 0; try { build = Convert.ToInt32(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0")); } catch { }
        foreach (OptItem o in All) { Dictionary<string, object> d = new Dictionary<string, object>(); d["setting"] = o.Name; d["id"] = o.Id; d["area"] = o.Area; d["state"] = Current(o); d["currentValue"] = CurrentText(o); d["originalValue"] = OriginalText(o, hist); d["supportedHardware"] = o.Hardware; d["supportedWindowsBuilds"] = o.Builds; d["expectedMechanism"] = o.Mechanism; d["expectedEffect"] = o.Effect; d["evidenceLevel"] = o.Level; d["evidence"] = o.Evidence; d["risk"] = o.Risk; d["restartRequirement"] = o.RestartText; d["verificationMethod"] = o.Verify; d["rollbackMethod"] = o.Rollback; d["recommendation"] = o.AdviceText; items.Add(d); }
        List<object> con = new List<object>(); foreach (OptConflict c in Conflicts()) { Dictionary<string, object> d = new Dictionary<string, object>(); d["title"] = c.Title; d["why"] = c.Why; d["fix"] = c.Fix; con.Add(d); }
        Dictionary<string, object> root = new Dictionary<string, object>(); root["date"] = DateTime.Now.ToString("s"); root["windowsBuild"] = build; root["cpu"] = CpuTopology.Current.Summary(); root["settings"] = items; root["conflicts"] = con; JavaScriptSerializer js = new JavaScriptSerializer(); js.MaxJsonLength = int.MaxValue; string f = Path.Combine(Config.Root, "optimization-inventory.json"); File.WriteAllText(f, js.Serialize(root), new UTF8Encoding(false)); return f;
    }
}

// ---------------------------------------------------------------- devices, how they interrupt, and what they hang on
sealed class DevNode
{
    public string Id = "", Name = "", Kind = "", Parent = "", ParentName = "", Driver = ""; public int MsiSupport = -1, MsiOn = -1, Limit, MaxMessages, Policy; public List<int> Cpus = new List<int>(); public int IrqMsi, IrqLine; public bool Pci;
    public string InterruptText { get { if (!Pci) return "via controller"; string t = IrqMsi > 0 ? ((MsiSupport & 4) != 0 && MaxMessages > 1 && IrqMsi > 1 ? "MSI-X" : "MSI") + ", " + IrqMsi + (IrqMsi == 1 ? " message" : " messages") : IrqLine > 0 ? "line-based" : MsiOn == 1 ? "MSI allowed" : "none seen"; return t; } }
    public string PlaceText { get { return !Pci ? "" : Policy == 4 && Cpus.Count > 0 ? "fixed: LP " + string.Join(", ", Cpus.ConvertAll<string>(delegate(int x) { return x.ToString(); }).ToArray()) : Policy == 0 ? "Windows decides" : Policy == 5 ? "spread" : "policy " + Policy; } }
}
static class DeviceMap
{
    [StructLayout(LayoutKind.Sequential)] struct PKEY { public Guid F; public uint P; public PKEY(string g, uint p) { F = new Guid(g); P = p; } }
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint inst, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint inst, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint inst, StringBuilder b, uint len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint inst, ref PKEY key, out uint type, byte[] buf, ref uint size, uint flags);
    static PKEY kSupport = new PKEY("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62", 14), kMax = new PKEY("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62", 15), kName = new PKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14), kDesc = new PKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    static byte[] Prop(uint inst, PKEY k) { uint t, n = 0; CM_Get_DevNode_PropertyW(inst, ref k, out t, null, ref n, 0); if (n == 0) return null; byte[] b = new byte[n]; return CM_Get_DevNode_PropertyW(inst, ref k, out t, b, ref n, 0) == 0 ? b : null; }
    static int Num(uint inst, PKEY k) { byte[] b = Prop(inst, k); return b == null || b.Length < 4 ? -1 : BitConverter.ToInt32(b, 0); }
    static string Text(uint inst, PKEY k) { byte[] b = Prop(inst, k); return b == null ? "" : Encoding.Unicode.GetString(b).TrimEnd('\0'); }
    static string IdOf(uint inst) { StringBuilder b = new StringBuilder(400); return CM_Get_Device_IDW(inst, b, 400, 0) == 0 ? b.ToString() : ""; }
    static readonly string[][] Kinds = { new string[] { "Display", "Graphics card" }, new string[] { "Net", "Network" }, new string[] { "Bluetooth", "Bluetooth" }, new string[] { "USB", "USB controller" }, new string[] { "MEDIA", "Audio" }, new string[] { "SCSIAdapter", "Storage" }, new string[] { "HDC", "Storage" }, new string[] { "Mouse", "Mouse" }, new string[] { "Keyboard", "Keyboard" } };
    public static List<DevNode> Read()
    {
        List<DevNode> o = new List<DevNode>(); Dictionary<string, int[]> irq = Irqs();
        using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher("SELECT PNPDeviceID, Name, PNPClass, Service, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present = TRUE"))
            foreach (System.Management.ManagementObject m in q.Get())
            {
                string id = Convert.ToString(m["PNPDeviceID"]), cls = Convert.ToString(m["PNPClass"]), kind = ""; foreach (string[] k in Kinds) if (string.Equals(k[0], cls, StringComparison.OrdinalIgnoreCase)) kind = k[1]; if (kind.Length == 0) continue; bool pci = id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase), hid = kind == "Mouse" || kind == "Keyboard";
                if (!pci && !hid && kind != "Bluetooth" && kind != "Audio" && kind != "Network") continue; if (id.StartsWith("SW\\") || id.StartsWith("SWD\\") || id.StartsWith("ROOT\\") || id.StartsWith("BTH\\")) continue;
                DevNode d = new DevNode(); d.Id = id; d.Name = Convert.ToString(m["Name"]); d.Kind = kind; d.Driver = Convert.ToString(m["Service"]); d.Pci = pci; if (kind == "Network" && Regex.IsMatch(d.Name, "(?i)wi-?fi|wireless|802\\.11")) d.Kind = "Wi-Fi"; else if (kind == "Network") d.Kind = "Ethernet"; Fill(d); int[] c; if (irq.TryGetValue(id.ToUpperInvariant(), out c)) { d.IrqMsi = c[0]; d.IrqLine = c[1]; } o.Add(d);
            }
        o.Sort(delegate(DevNode a, DevNode b) { int x = Rank(a.Kind).CompareTo(Rank(b.Kind)); return x != 0 ? x : string.CompareOrdinal(a.Name, b.Name); }); return o;
    }
    static int Rank(string k) { int i = Array.IndexOf(new string[] { "Graphics card", "Ethernet", "Wi-Fi", "Bluetooth", "USB controller", "Mouse", "Keyboard", "Audio", "Storage" }, k); return i < 0 ? 99 : i; }
    static void Fill(DevNode d)
    {
        uint inst; if (CM_Locate_DevNodeW(out inst, d.Id, 0) != 0) return; if (d.Pci) { d.MsiSupport = Num(inst, kSupport); d.MaxMessages = Math.Max(0, Num(inst, kMax)); }
        uint cur = inst, par; for (int i = 0; i < 12 && CM_Get_Parent(out par, cur, 0) == 0; i++) { cur = par; string pid = IdOf(par); if (!pid.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) { if (d.Pci) break; continue; } d.Parent = pid; d.ParentName = Text(par, kName); if (d.ParentName.Length == 0) d.ParentName = Text(par, kDesc); break; }
        if (!d.Pci) return; string b = @"SYSTEM\CurrentControlSet\Enum\" + d.Id + @"\Device Parameters\Interrupt Management\";
        try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(b + "MessageSignaledInterruptProperties")) if (k != null) { d.MsiOn = Convert.ToInt32(k.GetValue("MSISupported", 0)); d.Limit = Convert.ToInt32(k.GetValue("MessageNumberLimit", 0)); } } catch { }
        try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(b + "Affinity Policy")) if (k != null) { d.Policy = Convert.ToInt32(k.GetValue("DevicePolicy", 0)); byte[] m = k.GetValue("AssignmentSetOverride") as byte[]; if (m != null) d.Cpus = IrqPins.Bits(m); } } catch { }
    }
    // message-signalled interrupts have negative numbers in Windows' resource list
    static Dictionary<string, int[]> Irqs()
    {
        Dictionary<string, int[]> o = new Dictionary<string, int[]>();
        try
        {
            using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher("SELECT Antecedent, Dependent FROM Win32_PnPAllocatedResource"))
                foreach (System.Management.ManagementObject m in q.Get()) { Match a = Regex.Match(Convert.ToString(m["Antecedent"]), "Win32_IRQResource\\.IRQNumber=(\\d+)"); if (!a.Success) continue; Match d = Regex.Match(Convert.ToString(m["Dependent"]), "DeviceID=\"(.+)\""); if (!d.Success) continue; string id = d.Groups[1].Value.Replace("\\\\", "\\").ToUpperInvariant(); int[] c; if (!o.TryGetValue(id, out c)) o[id] = c = new int[2]; c[ulong.Parse(a.Groups[1].Value) > 0x7FFFFFFF ? 0 : 1]++; }
        }
        catch { }
        return o;
    }
    // a wired adapter that has RSS values although its driver exposes no RSS setting
    public static string WiredWithoutRss()
    {
        try
        {
            string root = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}"; using (RegistryKey c = Registry.LocalMachine.OpenSubKey(root)) if (c != null) foreach (string s in c.GetSubKeyNames()) { if (s.Length != 4) continue; using (RegistryKey k = c.OpenSubKey(s)) { if (k == null || k.GetValue("*SpeedDuplex") == null) continue; using (RegistryKey p = c.OpenSubKey(s + @"\Ndi\params")) { if (p == null) continue; bool rss = false; foreach (string n in p.GetSubKeyNames()) if (n == "*RSS" || n == "*NumRssQueues") rss = true; if (!rss && (k.GetValue("*RssBaseProcNumber") != null || k.GetValue("*MaxRssProcessors") != null)) return k.GetValue("DriverDesc") as string ?? "The network adapter"; } } }
        }
        catch { }
        return "";
    }
}

// ---------------------------------------------------------------- what a network driver really offers (Ndi\params)
sealed class NicCap { public string Name = "", Desc = "", Type = "", Default = "", Min = "", Max = "", Now; public int Step; public readonly Dictionary<string, string> Values = new Dictionary<string, string>();
    public string Allowed { get { if (Values.Count > 0) { List<string> l = new List<string>(); foreach (KeyValuePair<string, string> k in Values) l.Add(k.Key + " " + k.Value); return string.Join(", ", l.ToArray()); } return Max.Length > 0 ? Min + " to " + (Max.TrimStart('0').Length > 0 ? Max.TrimStart('0') : Max) : "free text"; } }
    public string Word(string v) { string w; return v == null ? "not set" : Values.TryGetValue(v, out w) && w.Length > 0 && w != v ? w : v; }
    // the value CuteOS wants, or the nearest one the driver accepts; null = the driver has no such value
    public string Fit(string v)
    {
        if (Values.Count > 0) return Values.ContainsKey(v) ? v : null; long n, a, b; if (!long.TryParse(v, out n)) return Type == "edit" ? v : null; bool lo = long.TryParse(Min, out a), hi = long.TryParse(Max, out b); if (lo && n < a) n = a; if (hi && n > b) n = b; if (Step > 1 && lo) n = a + (n - a) / Step * Step; return n.ToString(CultureInfo.InvariantCulture);
    }
}
static class NicCaps
{
    public static List<NicCap> Read(string classKey)
    {
        List<NicCap> o = new List<NicCap>(); try
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(classKey)) using (RegistryKey p = Registry.LocalMachine.OpenSubKey(classKey + @"\Ndi\params"))
                if (k != null && p != null) foreach (string n in p.GetSubKeyNames()) using (RegistryKey q = p.OpenSubKey(n))
                {
                    NicCap c = new NicCap(); c.Name = n; c.Desc = Convert.ToString(q.GetValue("ParamDesc", n)); c.Type = Convert.ToString(q.GetValue("type", "")).ToLowerInvariant(); c.Default = Convert.ToString(q.GetValue("default", "")); c.Min = Convert.ToString(q.GetValue("min", "")); c.Max = Convert.ToString(q.GetValue("max", "")); int.TryParse(Convert.ToString(q.GetValue("step", "")), out c.Step);
                    object now = k.GetValue(n); c.Now = now == null ? null : Convert.ToString(now); using (RegistryKey e = q.OpenSubKey("enum")) if (e != null) foreach (string v in e.GetValueNames()) if (v.Length > 0) c.Values[v] = Convert.ToString(e.GetValue(v)); o.Add(c);
                }
        }
        catch { }
        o.Sort(delegate(NicCap a, NicCap b) { return string.Compare(a.Desc, b.Desc, StringComparison.OrdinalIgnoreCase); }); return o;
    }
}
