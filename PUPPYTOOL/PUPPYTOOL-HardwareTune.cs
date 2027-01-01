// PUPPYTOOL-HardwareTune.cs - Hardware Hub, part 2: the changes it can make (C# 5).
// Every change is recorded (hardware-hub.json), read back to confirm it took effect, and reversible:
//  - GPU power limit / clock offsets through NVML: runtime only (a reboot resets them). New settings start in "testing";
//    a GPU driver reset, hardware error or crash undoes them automatically; 2 h of gaming without one marks them validated.
//    Hold Shift while CuteTool starts to skip re-applying them.
//  - "Allow the computer to turn off this device" for USB input devices (MSPower_DeviceEnable), original values backed up.
//  - BIOS: read through SCEWIN (already in the CuteOS Manual). Writes only an allow-list of on/off options (XMP profile,
//    Above 4G, Re-Size BAR, CSM), as a partial script, after a fresh full export kept as backup. Never voltages, ratios,
//    current limits or protections (thermal monitor, PROCHOT, machine check, TPM, Secure Boot...).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// ---------------------------------------------------------------- persistent state + change history
class HwGpuProfile { public string Name = ""; public double PowerW; public int Core, Mem; }
class HwWake { public string Id = "", Name = ""; public bool Original; }
class HwBiosPending { public string Question = "", From = "", To = ""; }
class HwStore
{
    public string Fingerprint = "";
    public bool OrigSaved; public double OrigPowerW; public int OrigCore, OrigMem;
    public bool Applied; public string Profile = ""; public double PowerW; public int Core, Mem;
    public string State = "";                 // testing | validated | reverted | hardware changed
    public DateTime AppliedUtc; public double TestedMin; public string Note = "";
    public List<HwGpuProfile> Profiles = new List<HwGpuProfile>();
    public List<HwWake> Wake = new List<HwWake>();
    public List<HwBiosPending> BiosPending = new List<HwBiosPending>(); public DateTime BiosAppliedUtc;
    public List<string> History = new List<string>();

    public static string FilePath = Path.Combine(Config.Root, "hardware-hub.json");
    static readonly object gate = new object();
    public static HwStore Load()
    {
        lock (gate)
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    HwStore s = new JavaScriptSerializer().Deserialize<HwStore>(File.ReadAllText(FilePath));
                    if (s != null)
                    {
                        if (s.Profiles == null) s.Profiles = new List<HwGpuProfile>(); if (s.Wake == null) s.Wake = new List<HwWake>();
                        if (s.BiosPending == null) s.BiosPending = new List<HwBiosPending>(); if (s.History == null) s.History = new List<string>();
                        if (s.Fingerprint == null) s.Fingerprint = ""; if (s.State == null) s.State = ""; if (s.Note == null) s.Note = ""; if (s.Profile == null) s.Profile = "";
                        return s;
                    }
                }
            }
            catch (Exception ex) { Log.W("hardware hub: state file unreadable, starting fresh: " + ex.Message); }
            return new HwStore();
        }
    }
    public void Save()
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch (Exception ex) { Log.W("hardware hub: could not save state: " + ex.Message); }
        }
    }
    public void Record(string area, string what)
    {
        History.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  |  " + area + "  |  " + what);
        while (History.Count > 300) History.RemoveAt(0);
        try { Log.W("hardware hub: " + area + ": " + what); } catch { }
    }
}

// ---------------------------------------------------------------- what went wrong since a point in time (event log)
static class HwEvents
{
    static int Count(string xpath)
    {
        int n = 0;
        try
        {
            System.Diagnostics.Eventing.Reader.EventLogQuery q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, xpath);
            using (System.Diagnostics.Eventing.Reader.EventLogReader r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                for (System.Diagnostics.Eventing.Reader.EventRecord e = r.ReadEvent(); e != null && n < 100; e = r.ReadEvent()) { e.Dispose(); n++; }
        }
        catch { }
        return n;
    }
    // true if a GPU driver reset, hardware error (not corrected PCIe) or unexpected shutdown happened after utc
    public static bool Since(DateTime utc, out string what)
    {
        string t = " and TimeCreated[@SystemTime>='" + utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fff") + "Z']";
        int tdr = Count("*[System[Provider[@Name='Display'] and (EventID=4101)" + t + "]]");
        int whea = Count("*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=1 or EventID=18 or EventID=19 or EventID=47)" + t + "]]");
        int kp = Count("*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41)" + t + "]]");
        List<string> o = new List<string>();
        if (tdr > 0) o.Add(tdr + " GPU driver reset(s)"); if (whea > 0) o.Add(whea + " hardware error(s)"); if (kp > 0) o.Add("an unexpected shutdown");
        what = string.Join(", ", o.ToArray());
        return o.Count > 0;
    }
}

// ---------------------------------------------------------------- NVML writes (power limit, clock offsets) + read-back
static partial class HwNvml
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FSetU(IntPtr dev, uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FSetI(IntPtr dev, int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FOff(IntPtr dev, byte[] st);
    static IntPtr dev; static bool inited;
    static readonly object gate = new object();
    public static bool Open(out string why)
    {
        why = "";
        lock (gate)
        {
            if (inited && dev != IntPtr.Zero) return true;
            if (!Load()) { why = "NVML (part of the NVIDIA driver) wasn't found"; return false; }
            FInit init = Fn<FInit>("nvmlInit_v2"); FHandle hnd = Fn<FHandle>("nvmlDeviceGetHandleByIndex_v2");
            if (init == null || hnd == null || init() != 0) { why = "NVML didn't start"; return false; }
            if (hnd(0, out dev) != 0) { dev = IntPtr.Zero; why = "NVML found no GPU"; return false; }
            inited = true; return true;
        }
    }
    public static string Err(int code) { return code == 3 ? "not supported by this GPU/driver" : code == 4 ? "no permission (run CuteTool as administrator)" : code == 2 ? "value out of range" : "NVML error " + code; }
    public class Now { public double PowerW, MinW, MaxW, DefW; public int Core, Mem, CoreMin, CoreMax, MemMin, MemMax; public bool Offsets; public string Name = "", Vbios = ""; }
    public static Now ReadNow()
    {
        string why; if (!Open(out why)) return null;
        Now n = new Now(); uint u, u2; int a, b;
        lock (gate)
        {
            FU f = Fn<FU>("nvmlDeviceGetPowerManagementLimit"); if (f != null && f(dev, out u) == 0) n.PowerW = u / 1000.0;
            f = Fn<FU>("nvmlDeviceGetPowerManagementDefaultLimit"); if (f != null && f(dev, out u) == 0) n.DefW = u / 1000.0;
            FUU c = Fn<FUU>("nvmlDeviceGetPowerManagementLimitConstraints"); if (c != null && c(dev, out u, out u2) == 0) { n.MinW = u / 1000.0; n.MaxW = u2 / 1000.0; }
            FI g = Fn<FI>("nvmlDeviceGetGpcClkVfOffset"), m = Fn<FI>("nvmlDeviceGetMemClkVfOffset");
            FII gr = Fn<FII>("nvmlDeviceGetGpcClkMinMaxVfOffset"), mr = Fn<FII>("nvmlDeviceGetMemClkMinMaxVfOffset");
            if (g != null && m != null && gr != null && mr != null && g(dev, out a) == 0 && m(dev, out b) == 0 && gr(dev, out n.CoreMin, out n.CoreMax) == 0 && mr(dev, out n.MemMin, out n.MemMax) == 0)
            { n.Core = a; n.Mem = b; n.Offsets = true; }
            byte[] s = new byte[96]; FStr nm = Fn<FStr>("nvmlDeviceGetName"); if (nm != null && nm(dev, s, (uint)s.Length) == 0) n.Name = Ascii(s);
            s = new byte[96]; FStr vb = Fn<FStr>("nvmlDeviceGetVbiosVersion"); if (vb != null && vb(dev, s, (uint)s.Length) == 0) n.Vbios = Ascii(s);
        }
        return n;
    }
    public static int SetPower(double w)
    {
        lock (gate) { FSetU f = Fn<FSetU>("nvmlDeviceSetPowerManagementLimit"); return f == null ? 3 : f(dev, (uint)Math.Round(w * 1000)); }
    }
    // clock type 0 = graphics, 2 = memory; old per-domain calls first, nvmlDeviceSetClockOffsets (R555+) as fallback
    public static int SetOffset(bool memory, int mhz)
    {
        lock (gate)
        {
            FSetI f = Fn<FSetI>(memory ? "nvmlDeviceSetMemClkVfOffset" : "nvmlDeviceSetGpcClkVfOffset");
            if (f != null) { int r = f(dev, mhz); if (r != 13) return r; }   // 13 = function not found in this driver
            FOff o = Fn<FOff>("nvmlDeviceSetClockOffsets"); if (o == null) return 3;
            byte[] st = new byte[24];
            BitConverter.GetBytes(24u | (1u << 24)).CopyTo(st, 0); BitConverter.GetBytes(memory ? 2 : 0).CopyTo(st, 4);
            BitConverter.GetBytes(0).CopyTo(st, 8); BitConverter.GetBytes(mhz).CopyTo(st, 12);
            return o(dev, st);
        }
    }
}

// ---------------------------------------------------------------- GPU tuning with testing -> validated, automatic undo
static class HwGpu
{
    public const double ValidateMinutes = 120;
    static System.Threading.Timer watch;
    static Func<bool> gaming; static Action<string> notify;
    public static bool AfterburnerRunning() { try { return Process.GetProcessesByName("MSIAfterburner").Length > 0; } catch { return false; } }
    static string Fp(HwNvml.Now n) { return n.Name + "|" + n.Vbios; }

    // apply + verify; returns "" on success, otherwise why (and the previous values are put back)
    public static string Apply(double w, int core, int mem, string profile, string reason)
    {
        string why; if (!HwNvml.Open(out why)) return why;
        HwNvml.Now n = HwNvml.ReadNow(); if (n == null) return "couldn't read the GPU";
        if (n.MaxW > 0 && (w < n.MinW - 0.5 || w > n.MaxW + 0.5)) return "power limit must be " + n.MinW.ToString("0") + "-" + n.MaxW.ToString("0") + " W";
        if (core != n.Core || mem != n.Mem)
        {
            if (!n.Offsets) return "this driver doesn't allow clock offsets through NVML";
            if (core < n.CoreMin || core > n.CoreMax) return "core offset must be " + n.CoreMin + " to " + n.CoreMax + " MHz";
            if (mem < n.MemMin || mem > n.MemMax) return "memory offset must be " + n.MemMin + " to " + n.MemMax + " MHz";
        }
        HwStore st = HwStore.Load();
        if (!st.OrigSaved) { st.OrigSaved = true; st.OrigPowerW = n.PowerW; st.OrigCore = n.Core; st.OrigMem = n.Mem; st.Fingerprint = Fp(n); st.Record("GPU", "saved the original settings: " + n.PowerW.ToString("0") + " W, core " + n.Core + ", memory " + n.Mem); }
        int r;
        if (Math.Abs(w - n.PowerW) > 0.5 && (r = HwNvml.SetPower(w)) != 0) { st.Save(); return "power limit: " + HwNvml.Err(r); }
        if (core != n.Core && (r = HwNvml.SetOffset(false, core)) != 0) { Back(n); st.Save(); return "core offset: " + HwNvml.Err(r); }
        if (mem != n.Mem && (r = HwNvml.SetOffset(true, mem)) != 0) { Back(n); st.Save(); return "memory offset: " + HwNvml.Err(r); }
        HwNvml.Now a = HwNvml.ReadNow();
        bool ok = a != null && Math.Abs(a.PowerW - w) < 1.5 && (!a.Offsets || (a.Core == core && a.Mem == mem));
        if (!ok) { Back(n); st.Save(); return "the driver didn't keep the new values (read back " + (a == null ? "nothing" : a.PowerW.ToString("0") + " W, " + a.Core + ", " + a.Mem) + ") - put the old ones back"; }
        bool orig = Math.Abs(w - st.OrigPowerW) < 0.5 && core == st.OrigCore && mem == st.OrigMem;
        st.Applied = !orig; st.PowerW = w; st.Core = core; st.Mem = mem; st.Profile = orig ? "" : profile;
        st.State = orig ? "" : "testing"; st.AppliedUtc = DateTime.UtcNow; st.TestedMin = 0; st.Note = ""; st.Fingerprint = Fp(a);
        st.Record("GPU", (orig ? "restored defaults" : "applied" + (profile.Length > 0 ? " '" + profile + "'" : "")) + ": " + n.PowerW.ToString("0") + " -> " + w.ToString("0") + " W, core " + n.Core + " -> " + core + ", memory " + n.Mem + " -> " + mem + " (verified)" + (reason.Length > 0 ? " - " + reason : ""));
        st.Save();
        return "";
    }
    static void Back(HwNvml.Now n)
    {
        try { HwNvml.SetPower(n.PowerW); if (n.Offsets) { HwNvml.SetOffset(false, n.Core); HwNvml.SetOffset(true, n.Mem); } } catch { }
    }
    public static string Restore(string reason)
    {
        HwStore st = HwStore.Load();
        if (!st.OrigSaved) return "";
        string e = Apply(st.OrigPowerW, st.OrigCore, st.OrigMem, "", reason);
        if (e.Length == 0) { st = HwStore.Load(); st.Applied = false; st.State = ""; st.Profile = ""; st.Save(); }
        return e;
    }

    // CuteTool start: re-apply validated/testing settings unless something went wrong since they were applied
    public static void Startup(Action<string> note, Func<bool> isGaming)
    {
        notify = note; gaming = isGaming;
        Thread t = new Thread(delegate()
        {
            try
            {
                Thread.Sleep(20000);
                HwStore st = HwStore.Load();
                if (st.Applied)
                {
                    if ((Control.ModifierKeys & Keys.Shift) != 0) { st.Record("GPU", "Shift held at start: tuning not re-applied this session"); st.Save(); Say("Hardware Hub: GPU tuning skipped this session (Shift held)."); }
                    else
                    {
                        string why; HwNvml.Now n = HwNvml.Open(out why) ? HwNvml.ReadNow() : null;
                        if (n == null) { st.Record("GPU", "not re-applied: " + why); st.Save(); }
                        else if (Fp(n) != st.Fingerprint) { st.Applied = false; st.State = "hardware changed"; st.Record("GPU", "not re-applied: the GPU or its VBIOS changed (" + st.Fingerprint + " -> " + Fp(n) + ")"); st.Save(); Say("Hardware Hub: GPU tuning was not applied because the GPU changed. Check it in the Hardware Hub."); }
                        else if (st.State == "testing" && HwEvents.Since(st.AppliedUtc, out why))
                        { st.Applied = false; st.State = "reverted"; st.Note = why; st.Record("GPU", "undone automatically while testing: " + why); st.Save(); Say("Hardware Hub: GPU tuning was undone - " + why + " happened while it was being tested."); }
                        else
                        {
                            string e = Apply(st.PowerW, st.Core, st.Mem, st.Profile, "re-applied at start");
                            if (e.Length > 0) Say("Hardware Hub: couldn't re-apply GPU tuning: " + e);
                            else if (st.State == "testing") { HwStore s2 = HwStore.Load(); s2.State = "testing"; s2.AppliedUtc = st.AppliedUtc; s2.TestedMin = st.TestedMin; s2.Save(); }
                            else { HwStore s2 = HwStore.Load(); s2.State = st.State; s2.Save(); }
                        }
                    }
                }
            }
            catch (Exception ex) { Log.W("hardware hub: startup: " + ex.Message); }
            if (watch == null) watch = new System.Threading.Timer(delegate { Tick(); }, null, 300000, 300000);
        });
        t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Name = "Hardware Hub startup"; t.Start();
    }
    static void Say(string m) { Action<string> n = notify; if (n != null) try { n(m); } catch { } }
    // every 5 min: while testing, undo on a driver reset / hardware error; count gaming minutes towards "validated"
    static void Tick()
    {
        try
        {
            HwStore st = HwStore.Load();
            if (!st.Applied || st.State != "testing") return;
            string why;
            if (HwEvents.Since(st.AppliedUtc, out why))
            {
                string e = Restore("undone automatically: " + why);
                st = HwStore.Load(); st.State = "reverted"; st.Note = why; st.Save();
                Say("Hardware Hub: GPU tuning undone - " + why + (e.Length > 0 ? " (restore failed: " + e + "; a reboot resets it)" : "."));
                return;
            }
            Func<bool> g = gaming;
            if (g != null && g()) st.TestedMin += 5;
            if (st.TestedMin >= ValidateMinutes) { st.State = "validated"; st.Record("GPU", "validated after " + st.TestedMin.ToString("0") + " min of gaming with no driver reset or hardware error"); Say("Hardware Hub: GPU tuning passed testing and is now validated."); }
            st.Save();
        }
        catch (Exception ex) { Log.W("hardware hub: watch: " + ex.Message); }
    }
    public static string Stamp()
    {
        try { HwStore st = HwStore.Load(); return st.Applied ? " | gpu " + (st.Profile.Length > 0 ? st.Profile : st.PowerW.ToString("0") + "W " + st.Core + "/" + st.Mem) : " | gpu stock"; }
        catch { return ""; }
    }
}

// ---------------------------------------------------------------- "Allow the computer to turn off this device" for USB input devices
static class HwWakeTune
{
    public class Dev { public string Id = "", Name = "", Class = ""; public bool CanSleep; }
    public static List<Dev> Inputs(HwSnapshot s)
    {
        List<Dev> o = new List<Dev>(); HashSet<string> vidpid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (HwUsb u in s.Usb)
            if (u.Class == "HIDClass" || u.Class == "Mouse" || u.Class == "Keyboard") { string v = VidPid(u.Id); if (v.Length > 0) vidpid.Add(v); }
        foreach (HwUsb u in s.Usb)
        {
            if (u.Wake.Length == 0) continue;
            bool input = u.Class == "HIDClass" || u.Class == "Mouse" || u.Class == "Keyboard" || (u.Class == "USB" && vidpid.Contains(VidPid(u.Id)));
            if (!input) continue;
            Dev d = new Dev(); d.Id = u.Id; d.Name = u.Name; d.Class = u.Class; d.CanSleep = u.Wake.StartsWith("Windows may"); o.Add(d);
        }
        return o;
    }
    static string VidPid(string id) { Match m = Regex.Match(id ?? "", @"VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase); return m.Success ? m.Value.ToUpperInvariant() : ""; }
    static bool Set(string id, bool enable, out bool was)
    {
        was = false;
        using (ManagementObjectSearcher q = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM MSPower_DeviceEnable"))
            foreach (ManagementObject o in q.Get())
            {
                string inst = Convert.ToString(o["InstanceName"]); int us = inst.LastIndexOf('_');
                if (us <= 0 || !inst.Substring(0, us).Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
                was = Convert.ToBoolean(o["Enable"]);
                if (was != enable) { o["Enable"] = enable; o.Put(); }
                o.Get(); return Convert.ToBoolean(o["Enable"]) == enable;
            }
        return false;
    }
    public static string KeepAwake(HwSnapshot s)
    {
        HwStore st = HwStore.Load(); int n = 0; List<string> bad = new List<string>();
        foreach (Dev d in Inputs(s))
        {
            if (!d.CanSleep) continue;
            bool was;
            try
            {
                bool ok = Set(d.Id, false, out was);
                if (ok)
                {
                    if (!st.Wake.Exists(delegate(HwWake w) { return w.Id.Equals(d.Id, StringComparison.OrdinalIgnoreCase); })) { HwWake w = new HwWake(); w.Id = d.Id; w.Name = d.Name; w.Original = was; st.Wake.Add(w); }
                    n++;
                }
                else bad.Add(d.Name);
            }
            catch (Exception ex) { bad.Add(d.Name + " (" + ex.Message + ")"); }
        }
        if (n > 0) st.Record("Devices", n + " USB input device(s): Windows may no longer turn them off to save power (verified)");
        st.Save();
        return bad.Count == 0 ? "" : "couldn't change: " + string.Join(", ", bad.ToArray());
    }
    public static string Restore()
    {
        HwStore st = HwStore.Load(); List<string> bad = new List<string>(); int n = 0;
        foreach (HwWake w in st.Wake.ToArray())
        {
            bool was;
            try { if (Set(w.Id, w.Original, out was)) { st.Wake.Remove(w); n++; } else bad.Add(w.Name + " (not present)"); }
            catch (Exception ex) { bad.Add(w.Name + " (" + ex.Message + ")"); }
        }
        if (n > 0) st.Record("Devices", "restored the original power setting of " + n + " USB input device(s)");
        st.Save();
        return bad.Count == 0 ? "" : "couldn't restore: " + string.Join(", ", bad.ToArray());
    }
}

// ---------------------------------------------------------------- BIOS through SCEWIN (read; narrow, verified writes)
class HwBiosOpt { public string Hex = "", Label = ""; public int Line; public bool Sel; }
class HwBiosQ
{
    public string Question = "", Token = "", Offset = ""; public List<string> Lines = new List<string>();
    public List<HwBiosOpt> Opts = new List<HwBiosOpt>(); public string Value;   // Value = numeric/string setting
    public string Current { get { foreach (HwBiosOpt o in Opts) if (o.Sel) return o.Label; return Value ?? ""; } }
}
class HwBiosDump { public string Header = "", File = ""; public DateTime Taken; public List<HwBiosQ> Qs = new List<HwBiosQ>(); }
class HwBiosChange { public HwBiosQ Q; public HwBiosOpt To; public string Fix = ""; }

static class HwBios
{
    public static readonly string Dir = Path.Combine(Config.Root, "bios");
    public static string Latest { get { return Path.Combine(Dir, "nvram-latest.txt"); } }
    public static string Exe()
    {
        try
        {
            string manual = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public", @"Desktop\CuteOS Manual");
            if (Directory.Exists(manual))
                foreach (string d in Directory.GetDirectories(manual, "SCEWIN*")) { string e = Path.Combine(d, "SCEWIN_64.exe"); if (File.Exists(e)) return e; }
        }
        catch { }
        return "";
    }
    static string N(string s) { StringBuilder b = new StringBuilder(); foreach (char c in (s ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) b.Append(c); return b.ToString(); }

    // never written by CuteTool, whatever the request
    static readonly string[] Protected = { "thermalmonitor", "prochot", "machinecheck", "securitydevice", "tpm", "secureboot", "password", "flash", "bioslock",
        "voltage", "vcore", "loadline", "llc", "iccmax", "currentlimit", "ratio", "powerlimit", "tdp", "undervolt", "overclock" };
    public static bool IsProtected(string q) { string n = N(q); foreach (string p in Protected) if (n.Contains(p)) return true; return false; }

    // ---- parse an SCEWIN script
    static readonly Regex OptRx = new Regex(@"^(\s*(?:Options\s*=)?\s*)(\*?)\[([0-9A-Fa-f]+)\]([^\t/]*)", RegexOptions.Compiled);
    public static HwBiosDump Parse(string text)
    {
        HwBiosDump d = new HwBiosDump();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        int i = 0; StringBuilder head = new StringBuilder();
        while (i < lines.Length && !lines[i].StartsWith("Setup Question")) { head.Append(lines[i]).Append("\r\n"); i++; }
        d.Header = head.ToString();
        HwBiosQ q = null; bool inOpts = false;
        for (; i < lines.Length; i++)
        {
            string l = lines[i];
            if (l.StartsWith("Setup Question"))
            {
                q = new HwBiosQ(); d.Qs.Add(q); inOpts = false;
                int eq = l.IndexOf('='); q.Question = eq >= 0 ? l.Substring(eq + 1).Trim() : "";
            }
            if (q == null) continue;
            q.Lines.Add(l);
            int at = q.Lines.Count - 1;
            if (l.StartsWith("Token")) q.Token = Field(l);
            else if (l.StartsWith("Offset")) q.Offset = Field(l);
            else if (l.StartsWith("Value"))
            {
                int eq = l.IndexOf('='); string v = eq >= 0 ? l.Substring(eq + 1) : ""; int c = v.IndexOf("//"); if (c >= 0) v = v.Substring(0, c);
                q.Value = v.Trim().Trim('<', '>', '"'); inOpts = false;
            }
            else if (l.StartsWith("Options")) inOpts = true;
            else if (l.Trim().Length == 0) inOpts = false;
            if (inOpts)
            {
                Match m = OptRx.Match(l);
                if (m.Success) { HwBiosOpt o = new HwBiosOpt(); o.Sel = m.Groups[2].Value == "*"; o.Hex = m.Groups[3].Value; o.Label = m.Groups[4].Value.Trim(); o.Line = at; q.Opts.Add(o); }
            }
        }
        return d;
    }
    static string Field(string l) { int eq = l.IndexOf('='); string v = eq >= 0 ? l.Substring(eq + 1) : ""; int c = v.IndexOf("//"); if (c >= 0) v = v.Substring(0, c); return v.Trim(); }

    // ---- run SCEWIN (needs administrator; CuteTool normally runs elevated)
    static string Run(string args, out string output, string verifiedPath = null)
    {
        output = ""; string exe = verifiedPath ?? Exe();
        if (exe.Length == 0) return "SCEWIN isn't in the CuteOS Manual folder";
        if (!new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            return "reading the BIOS needs CuteTool running as administrator";
        string game = GameRunning(); if (game.Length > 0) return "close " + game + " first (SCEWIN loads a driver, and anti-cheat shouldn't see that mid-game)";
        ProcessStartInfo si = new ProcessStartInfo(exe, args); si.WorkingDirectory = Path.GetDirectoryName(exe);
        si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true;
        using (Process p = Process.Start(si))
        {
            var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(180000)) { try { p.Kill(); } catch { } return "SCEWIN didn't finish in 3 minutes"; }
            output = (stdout.Result + "\n" + stderr.Result).Trim();
            if (p.ExitCode != 0) return "SCEWIN failed (exit " + p.ExitCode + "): " + Last(output);
        }
        return "";
    }
    static readonly string[] Games = { "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "javaw" };
    static string GameRunning()
    {
        foreach (string g in Games) { Process[] p = Process.GetProcessesByName(g); bool any = p.Length > 0; foreach (Process x in p) x.Dispose(); if (any) return g == "javaw" ? "Minecraft" : g.Split('-')[0]; }
        return "";
    }
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    static TimeSpan Uptime() { return TimeSpan.FromMilliseconds(GetTickCount64()); }
    public static string RunScewin(string args, out string output) { return Run(args, out output); }
    static string Last(string s) { string[] l = s.Split('\n'); for (int i = l.Length - 1; i >= 0; i--) if (l[i].Trim().Length > 0) return l[i].Trim(); return ""; }
    public static string Export(string file, out HwBiosDump dump, string verifiedPath = null)
    {
        dump = null; Directory.CreateDirectory(Dir);
        try { if (File.Exists(file)) File.Delete(file); } catch { }
        string outp, e = Run("/o /s \"" + file + "\"", out outp, verifiedPath);
        if (e.Length > 0) return e;
        if (!File.Exists(file)) return "SCEWIN didn't write the export: " + Last(outp);
        dump = Parse(File.ReadAllText(file, Encoding.Default)); dump.File = file; dump.Taken = DateTime.Now;
        if (dump.Qs.Count < 10) { dump = null; return "the export looks empty: " + Last(outp); }
        string orig = Path.Combine(Dir, "nvram-original.txt");
        if (!File.Exists(orig)) try { File.Copy(file, orig); } catch { }
        return "";
    }
    public static HwBiosDump LoadLatest()
    {
        try { if (File.Exists(Latest)) { HwBiosDump d = Parse(File.ReadAllText(Latest, Encoding.Default)); d.File = Latest; d.Taken = File.GetLastWriteTime(Latest); return d.Qs.Count > 0 ? d : null; } }
        catch { }
        return null;
    }
    // read the BIOS and check any pending change against it
    public static string Read(out HwBiosDump d, out string verify)
    {
        verify = "";
        string e = Export(Latest, out d);
        if (e.Length > 0 || d == null) return e;
        HwStore st = HwStore.Load();
        if (st.BiosPending.Count > 0)
        {
            List<string> ok = new List<string>(), bad = new List<string>();
            foreach (HwBiosPending p in st.BiosPending)
            {
                HwBiosQ q = d.Qs.Find(delegate(HwBiosQ x) { return x.Question == p.Question; });
                if (q != null && q.Current == p.To) ok.Add(p.Question + " = " + p.To); else bad.Add(p.Question + " is " + (q == null ? "missing" : q.Current) + ", expected " + p.To);
            }
            bool rebooted = Uptime() < DateTime.UtcNow - st.BiosAppliedUtc;
            if (!rebooted) verify = "BIOS changes are written and waiting for a restart.";
            else if (bad.Count == 0) { st.Record("BIOS", "verified after restart: " + string.Join("; ", ok.ToArray())); st.BiosPending.Clear(); verify = "BIOS changes verified after the restart: " + string.Join("; ", ok.ToArray()) + ". Rescan to see the effect in Windows (RAM speed, Resizable BAR)."; }
            else { st.Record("BIOS", "after restart, not as written (the BIOS may have reverted them, e.g. failed memory training): " + string.Join("; ", bad.ToArray())); st.BiosPending.Clear(); verify = "Some BIOS changes didn't survive the restart: " + string.Join("; ", bad.ToArray()) + ". The BIOS probably reverted them (for XMP: memory training failed at that speed)."; }
            st.Save();
        }
        return "";
    }

    // ---- does the export contain the ordinary menu settings too? (8 that every Z790 BIOS shows)
    public static string Completeness(HwBiosDump d, out int seen)
    {
        string[][] menu = { new string[] { "XMP", "extremememoryprofile", "xmpprofile" }, new string[] { "CSM", "csmsupport" }, new string[] { "Above 4G", "above4gdecoding" },
            new string[] { "Re-Size BAR", "resizebar" }, new string[] { "Fast Boot", "fastboot" }, new string[] { "Secure Boot", "secureboot" }, new string[] { "C-States", "cstate" }, new string[] { "Hyper-Threading", "hyperthreading" } };
        seen = 0; List<string> miss = new List<string>();
        foreach (string[] m in menu)
        {
            bool f = false;
            for (int i = 1; i < m.Length && !f; i++) { string pat = m[i]; f = d.Qs.Exists(delegate(HwBiosQ q) { return N(q.Question).Contains(pat); }); }
            if (f) seen++; else miss.Add(m[0]);
        }
        return string.Join(", ", miss.ToArray());
    }
    // ---- the allow-listed fixes
    public static readonly string[] FixKeys = { "xmp", "rebar" };
    public static string FixTitle(string key) { return key == "xmp" ? "Turn on XMP (profile 1)" : key == "rebar" ? "Turn on Resizable BAR (Above 4G + Re-Size BAR, CSM off)" : key; }
    static HwBiosQ One(HwBiosDump d, Func<string, bool> match, List<string> problems, string what)
    {
        List<HwBiosQ> f = d.Qs.FindAll(delegate(HwBiosQ q) { return q.Opts.Count > 0 && match(N(q.Question)); });
        if (f.Count == 0) { problems.Add(what + " wasn't found in this BIOS"); return null; }
        if (f.Count > 1) { problems.Add(what + " appears " + f.Count + " times - change it in the BIOS menu instead"); return null; }
        return f[0];
    }
    static HwBiosOpt Opt(HwBiosQ q, params string[] wanted)
    {
        foreach (string w in wanted) foreach (HwBiosOpt o in q.Opts) if (N(o.Label) == w || (w.EndsWith("*") && N(o.Label).StartsWith(w.TrimEnd('*')))) return o;
        return null;
    }
    [DllImport("kernel32.dll")] static extern bool GetFirmwareType(out int type);
    public static bool Uefi() { int t; try { return GetFirmwareType(out t) && t == 2; } catch { return false; } }
    public static List<HwBiosChange> Plan(HwBiosDump d, string key, out string problem)
    {
        List<HwBiosChange> o = new List<HwBiosChange>(); List<string> p = new List<string>();
        if (key == "xmp")
        {
            HwBiosQ q = One(d, delegate(string n) { return n.Contains("extremememoryprofile") || n == "xmp" || n.StartsWith("xmpprofile"); }, p, "the XMP setting");
            if (q != null) { HwBiosOpt t = Opt(q, "profile1", "xmpprofile1", "profile1*"); if (t == null) p.Add("XMP has no 'Profile 1' option (" + Labels(q) + ")"); else Add(o, q, t, key); }
        }
        else if (key == "rebar")
        {
            if (!Uefi()) p.Add("Windows isn't booted in UEFI mode, so CSM can't be turned off safely");
            else
            {
                HwBiosQ a = One(d, delegate(string n) { return n.Contains("above4gdecoding") || n.Contains("above4gmmio"); }, p, "Above 4G Decoding");
                HwBiosQ r = One(d, delegate(string n) { return n.Contains("resizebar") || n.Contains("resizablebar"); }, p, "Re-Size BAR Support");
                HwBiosQ c = One(d, delegate(string n) { return n == "csmsupport" || n == "csm"; }, p, "CSM Support");
                if (a != null) { HwBiosOpt t = Opt(a, "enabled"); if (t == null) p.Add("Above 4G has no 'Enabled' option"); else Add(o, a, t, key); }
                if (r != null) { HwBiosOpt t = Opt(r, "auto", "enabled"); if (t == null) p.Add("Re-Size BAR has no 'Auto'/'Enabled' option"); else Add(o, r, t, key); }
                if (c != null) { HwBiosOpt t = Opt(c, "disabled"); if (t == null) p.Add("CSM has no 'Disabled' option"); else Add(o, c, t, key); }
            }
        }
        else p.Add("unknown fix " + key);
        problem = string.Join("; ", p.ToArray());
        if (p.Count > 0) o.Clear();          // all or nothing
        return o;
    }
    static string Labels(HwBiosQ q) { List<string> l = new List<string>(); foreach (HwBiosOpt o in q.Opts) l.Add(o.Label); return string.Join(", ", l.ToArray()); }
    static void Add(List<HwBiosChange> o, HwBiosQ q, HwBiosOpt t, string fix)
    {
        if (t.Sel || IsProtected(q.Question)) return;
        HwBiosChange c = new HwBiosChange(); c.Q = q; c.To = t; c.Fix = fix; o.Add(c);
    }
    // partial script: original header (with its HII CRC) + only the changed questions
    public static string Script(HwBiosDump d, List<HwBiosChange> changes)
    {
        StringBuilder b = new StringBuilder(d.Header);
        foreach (HwBiosChange c in changes)
        {
            List<string> lines = new List<string>(c.Q.Lines);
            foreach (HwBiosOpt o in c.Q.Opts)
            {
                string l = lines[o.Line]; Match m = OptRx.Match(l); if (!m.Success) continue;
                string star = o == c.To ? "*" : "";
                lines[o.Line] = m.Groups[1].Value + star + l.Substring(m.Groups[2].Index + m.Groups[2].Length);
            }
            while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            foreach (string l in lines) b.Append(l).Append("\r\n");
            b.Append("\r\n");
        }
        return b.ToString();
    }
    // fresh export (kept as the backup) -> plan -> partial import. Returns "" and the change list, or why not.
    public static string Apply(string key, out List<HwBiosChange> done)
    {
        done = new List<HwBiosChange>();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss"), backup = Path.Combine(Dir, "nvram-before-" + stamp + ".txt");
        HwBiosDump d; string e = Export(backup, out d);
        if (e.Length > 0) return e;
        string problem; List<HwBiosChange> plan = Plan(d, key, out problem);
        if (problem.Length > 0) return problem;
        if (plan.Count == 0) return "already set - nothing to change";
        foreach (HwBiosChange c in plan) if (IsProtected(c.Q.Question)) return "refused: " + c.Q.Question + " is a protected setting";
        string script = Path.Combine(Dir, "import-" + stamp + ".txt");
        File.WriteAllText(script, Script(d, plan), Encoding.Default);
        string outp; string ie = Run("/i /s \"" + script + "\"", out outp);
        if (ie.Length == 0 && outp.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0) ie = "SCEWIN reported: " + Last(outp);
        // read back immediately: SCEWIN reads the stored setup variable, so the new value shows before the reboot
        HwBiosDump after; string e2 = Export(Path.Combine(Dir, "nvram-after-" + stamp + ".txt"), out after);
        HwStore st = HwStore.Load();
        List<string> what = new List<string>(); int stuckN = 0;
        foreach (HwBiosChange c in plan)
        {
            bool stuck = after != null && after.Qs.Exists(delegate(HwBiosQ q) { return q.Question == c.Q.Question && q.Current == c.To.Label; });
            if (stuck) { stuckN++; HwBiosPending p = new HwBiosPending(); p.Question = c.Q.Question; p.From = c.Q.Current; p.To = c.To.Label; st.BiosPending.Add(p); }
            what.Add(c.Q.Question + ": " + c.Q.Current + " -> " + c.To.Label + (stuck ? " (written, verified)" : e2.Length > 0 ? " (written, read-back failed)" : " (written, NOT in read-back)"));
        }
        if (stuckN > 0) st.BiosAppliedUtc = DateTime.UtcNow;
        st.Record("BIOS", FixTitle(key) + ": " + string.Join("; ", what.ToArray()) + (ie.Length > 0 ? " - " + ie : "") + ". Backup: " + backup + (stuckN > 0 ? ". Takes effect after a restart." : ""));
        st.Save(); done = plan;
        if (stuckN < plan.Count) return (ie.Length > 0 ? ie + ". " : "") + (plan.Count - stuckN) + " of " + plan.Count + " setting(s) didn't change (see History). Backup: " + backup;
        return "";
    }
    // the settings worth showing (whatever this BIOS calls them)
    static readonly string[][] Shown = {
        new string[] { "XMP", "extremememoryprofile", "xmpprofile" }, new string[] { "Above 4G Decoding", "above4gdecoding" }, new string[] { "Re-Size BAR", "resizebar" },
        new string[] { "CSM", "csmsupport" }, new string[] { "Intel Default Settings", "inteldefaultsettings" }, new string[] { "Undervolt Protection", "undervoltprotection" },
        new string[] { "Package power limit 1", "packagepowerlimit1", "powerlimit1" }, new string[] { "Package power limit 2", "packagepowerlimit2", "powerlimit2" },
        new string[] { "IccMax", "iccmax", "corecurrentlimit" }, new string[] { "Hyper-Threading", "hyperthreading" }, new string[] { "C-States", "cstatescontrol", "cpucstates" },
        new string[] { "C1E", "enhancedhaltstate", "c1e" }, new string[] { "Speed Shift", "speedshift" }, new string[] { "Turbo Boost", "turbomode", "turboboost" },
        new string[] { "VT-d", "vtd" }, new string[] { "Native ASPM", "nativeaspm" }, new string[] { "CPU Thermal Monitor (protected)", "thermalmonitor" },
        new string[] { "PROCHOT (protected)", "prochot" }, new string[] { "TPM / Security Device (protected)", "securitydevicesupport" } };
    public static List<string[]> Known(HwBiosDump d)
    {
        List<string[]> o = new List<string[]>();
        foreach (string[] s in Shown)
            for (int i = 1; i < s.Length; i++)
            {
                HwBiosQ q = d.Qs.Find(delegate(HwBiosQ x) { return N(x.Question).Contains(s[i]); });
                if (q != null) { o.Add(new string[] { s[0], q.Question, q.Current.Length > 0 ? q.Current : "?" }); break; }
            }
        return o;
    }
}

// ---------------------------------------------------------------- the window's tuning pages
partial class HardwareForm
{
    public static Action<string> RunTool;
    HwBiosDump bios; string biosMsg = "";

    bool Custom(string name, ref int y, int W, float k)
    {
        if (name == "GPU tuning") { y = GpuPage(y, W, k); return true; }
        if (name == "Device power") { y = DevicePage(y, W, k); return true; }
        if (name == "BIOS settings") { y = BiosPage(y, W, k); return true; }
        if (name == "History") { y = HistoryPage(y, W, k); return true; }
        return CustomLow(name, ref y, W, k);
    }
    int Para(PCard c, string t, int ry, int W, float k, Color col)
    {
        int w = W - (int)(32 * k), h = TextRenderer.MeasureText(t, Ui.Reg(9f), new Size(w, 0), TextFormatFlags.WordBreak).Height + (int)(2 * k);
        Ui.Wrap(c, t, (int)(16 * k), ry, w, h, col, 9f); return ry + h + (int)(6 * k);
    }
    void Busy(string msg, Func<string> work, string okMsg)
    {
        status.Text = msg;
        Thread t = new Thread(delegate()
        {
            string e; try { e = work(); } catch (Exception ex) { e = ex.Message; }
            Post(delegate { status.Text = e.Length > 0 ? "Not done: " + e : okMsg; if (e.Length > 0) MessageBox.Show(this, e, "Hardware Hub", MessageBoxButtons.OK, MessageBoxIcon.Warning); ShowSection(current); });
        });
        t.IsBackground = true; t.Start();
    }
    bool Ask(string text) { return MessageBox.Show(this, text, "Hardware Hub", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes; }

    // ---- GPU
    int GpuPage(int y, int W, float k)
    {
        string why; HwNvml.Now n = HwNvml.Open(out why) ? HwNvml.ReadNow() : null;
        HwStore st = HwStore.Load();
        PCard c = new PCard(body, "GPU tuning", 0, y, W, 10); int ry = (int)(42 * k);
        if (n == null) { ry = Para(c, "Not available: " + why + ".", ry, W, k, Theme.Muted); c.Height = ry + (int)(8 * k); return y + c.Height + (int)(12 * k); }
        ry = Para(c, n.Name + " - now: power limit " + n.PowerW.ToString("0") + " W (range " + n.MinW.ToString("0") + "-" + n.MaxW.ToString("0") + ", default " + n.DefW.ToString("0") + ")" +
                     (n.Offsets ? ", core offset " + n.Core + " MHz (" + n.CoreMin + " to " + n.CoreMax + "), memory offset " + n.Mem + " MHz (" + n.MemMin + " to " + n.MemMax + ")" : ", clock offsets not available through NVML"), ry, W, k, Theme.Text);
        string state = !st.Applied ? (st.State == "reverted" ? "Last tuning was undone automatically: " + st.Note + "." : st.State == "hardware changed" ? "Tuning paused: the GPU or its VBIOS changed." : "Stock settings.") :
                       st.State == "testing" ? "Testing: " + st.TestedMin.ToString("0") + " of " + HwGpu.ValidateMinutes.ToString("0") + " gaming minutes. A driver reset, hardware error or crash undoes it automatically." :
                       "Validated - re-applied every time CuteTool starts. Hold Shift while CuteTool starts to skip it.";
        ry = Para(c, state, ry, W, k, st.State == "reverted" ? CWarn : Theme.Accent2);
        if (HwGpu.AfterburnerRunning()) ry = Para(c, "MSI Afterburner is running. If it applies its own overclock at startup it will overwrite these values - use one or the other.", ry, W, k, CWarn);
        int lx = (int)(16 * k), fw = (int)(120 * k);
        Ui.Text(c, "Power limit (W)", lx, ry, Theme.Muted, 9f, false); Ui.Text(c, "Core offset (MHz)", lx + (int)(140 * k), ry, Theme.Muted, 9f, false); Ui.Text(c, "Memory offset (MHz)", lx + (int)(280 * k), ry, Theme.Muted, 9f, false);
        ry += (int)(22 * k);
        PInput pw = new PInput(c, n.PowerW.ToString("0"), lx, ry, fw, (int)(34 * k), false);
        PInput pc = new PInput(c, n.Core.ToString(), lx + (int)(140 * k), ry, fw, (int)(34 * k), false);
        PInput pm = new PInput(c, n.Mem.ToString(), lx + (int)(280 * k), ry, fw, (int)(34 * k), false);
        if (!n.Offsets) { pc.Enabled = false; pm.Enabled = false; }
        Ui.Button(c, "Apply", lx + (int)(420 * k), ry, (int)(90 * k), (int)(34 * k), true, delegate
        {
            double w; int co, me;
            if (!double.TryParse(pw.Box.Text, out w) || !int.TryParse(pc.Box.Text, out co) || !int.TryParse(pm.Box.Text, out me)) { status.Text = "Enter whole numbers."; return; }
            if ((co > 150 || me > 1000) && !Ask("Core +" + co + " / memory +" + me + " MHz is a real overclock. If it's unstable you may see a driver reset or a crash; CuteTool then undoes it automatically. Apply?")) return;
            Busy("Applying...", delegate { return HwGpu.Apply(w, co, me, "manual", "applied from the Hub"); }, "Applied and verified - now testing.");
        });
        Ui.Button(c, "Restore defaults", lx + (int)(520 * k), ry, (int)(140 * k), (int)(34 * k), false, delegate { Busy("Restoring...", delegate { return HwGpu.Restore("restored from the Hub"); }, "Back to the original settings."); });
        ry += (int)(46 * k);
        if (n.MaxW > n.PowerW + 1)
        {
            Ui.Button(c, "Max power limit (" + n.MaxW.ToString("0") + " W)", lx, ry, (int)(220 * k), (int)(34 * k), false, delegate
            { Busy("Applying...", delegate { return HwGpu.Apply(n.MaxW, n.Core, n.Mem, "max power", "power limit to the card's maximum"); }, "Power limit raised and verified - now testing."); });
            ry = Para(c, "", ry + (int)(40 * k), W, k, Theme.Muted);
        }
        ry = Para(c, "Only the limits the driver allows. Settings reset on reboot; CuteTool re-applies them at start. Changing the voltage curve and flashing the VBIOS aren't possible here by design.", ry, W, k, Theme.Muted);
        c.Height = ry + (int)(6 * k); y += c.Height + (int)(12 * k);

        PCard pr = new PCard(body, "Profiles", 0, y, W, 10); ry = (int)(42 * k);
        foreach (HwGpuProfile p in st.Profiles)
        {
            HwGpuProfile pp = p;
            Ui.Wrap(pr, p.Name + " - " + p.PowerW.ToString("0") + " W, core " + p.Core + ", memory " + p.Mem + (st.Applied && st.Profile == p.Name ? "  (active)" : ""), lx, ry + (int)(6 * k), (int)(500 * k), (int)(22 * k), Theme.Text, 9f);
            Ui.Button(pr, "Apply", lx + (int)(520 * k), ry, (int)(80 * k), (int)(30 * k), false, delegate { Busy("Applying " + pp.Name + "...", delegate { return HwGpu.Apply(pp.PowerW, pp.Core, pp.Mem, pp.Name, "profile"); }, pp.Name + " applied and verified - now testing."); });
            Ui.Button(pr, "Delete", lx + (int)(608 * k), ry, (int)(80 * k), (int)(30 * k), false, delegate { HwStore s2 = HwStore.Load(); s2.Profiles.RemoveAll(delegate(HwGpuProfile x) { return x.Name == pp.Name; }); s2.Record("GPU", "deleted profile '" + pp.Name + "'"); s2.Save(); ShowSection(current); });
            ry += (int)(38 * k);
        }
        if (st.Profiles.Count == 0) ry = Para(pr, "No saved profiles yet.", ry, W, k, Theme.Muted);
        Ui.Button(pr, "Save current as profile", lx, ry, (int)(200 * k), (int)(34 * k), false, delegate
        {
            HwNvml.Now cur = HwNvml.ReadNow(); if (cur == null) return;
            using (HwNameForm f = new HwNameForm())
                if (f.ShowDialog(this) == DialogResult.OK && f.Value.Length > 0)
                {
                    HwStore s2 = HwStore.Load(); s2.Profiles.RemoveAll(delegate(HwGpuProfile x) { return x.Name == f.Value; });
                    HwGpuProfile p = new HwGpuProfile(); p.Name = f.Value; p.PowerW = cur.PowerW; p.Core = cur.Core; p.Mem = cur.Mem; s2.Profiles.Add(p);
                    s2.Record("GPU", "saved profile '" + p.Name + "': " + p.PowerW.ToString("0") + " W, core " + p.Core + ", memory " + p.Mem); s2.Save(); ShowSection(current);
                }
        });
        ry += (int)(46 * k);
        ry = Para(pr, "The active profile is written into Match report results, so the Match diary compares games played with and without it.", ry, W, k, Theme.Muted);
        pr.Height = ry + (int)(6 * k);
        return y + pr.Height + (int)(12 * k);
    }

    // ---- devices
    int DevicePage(int y, int W, float k)
    {
        PCard c = new PCard(body, "USB input devices - power saving", 0, y, W, 10); int ry = (int)(42 * k);
        ry = Para(c, "Windows can turn USB devices off to save power. For a mouse, keyboard or receiver that can add a wake-up delay. This changes only input devices, not the whole system, and keeps the original setting so it can be put back.", ry, W, k, Theme.Muted);
        List<HwWakeTune.Dev> ds = HwWakeTune.Inputs(snap);
        foreach (HwWakeTune.Dev d in ds) ry = Para(c, d.Name + " (" + d.Class + "): " + (d.CanSleep ? "Windows may turn it off" : "always on"), ry, W, k, d.CanSleep ? CWarn : Theme.Text);
        if (ds.Count == 0) ry = Para(c, "No USB input devices with this setting were found.", ry, W, k, Theme.Muted);
        int sleepers = ds.FindAll(delegate(HwWakeTune.Dev d) { return d.CanSleep; }).Count;
        if (sleepers > 0) Ui.Button(c, "Keep input devices always on", (int)(16 * k), ry, (int)(240 * k), (int)(34 * k), true, delegate { HwSnapshot s = snap; Busy("Changing...", delegate { string e = HwWakeTune.KeepAwake(s); last = HwDiscovery.Run(null); snap = last; findings = HwAdvisor.Analyze(snap); return e; }, "Done and verified."); });
        if (HwStore.Load().Wake.Count > 0) Ui.Button(c, "Put the original settings back", (int)(266 * k), ry, (int)(240 * k), (int)(34 * k), false, delegate { Busy("Restoring...", delegate { string e = HwWakeTune.Restore(); last = HwDiscovery.Run(null); snap = last; findings = HwAdvisor.Analyze(snap); return e; }, "Restored."); });
        ry += (int)(46 * k);
        c.Height = ry + (int)(6 * k);
        return y + c.Height + (int)(12 * k);
    }

    // ---- BIOS
    int BiosPage(int y, int W, float k)
    {
        if (bios == null) bios = HwBios.LoadLatest();
        PCard c = new PCard(body, "BIOS settings (read with SCEWIN)", 0, y, W, 10); int ry = (int)(42 * k);
        string exe = HwBios.Exe();
        if (exe.Length == 0) { ry = Para(c, "SCEWIN wasn't found in the CuteOS Manual folder, so the BIOS can't be read from Windows. The BIOS advisor still lists what to change by hand.", ry, W, k, Theme.Muted); c.Height = ry; return y + c.Height + (int)(12 * k); }
        ry = Para(c, "SCEWIN (AMI's tool, already in your CuteOS Manual) reads the BIOS settings - including hidden ones - straight from the firmware. CuteTool reads everything, but writes only a short allow-list of on/off options (XMP, Resizable BAR), after saving a full backup. Voltages, ratios, power and current limits, and protections like Thermal Monitor, PROCHOT, Machine Check, TPM and Secure Boot are never written.", ry, W, k, Theme.Muted);
        if (biosMsg.Length > 0) ry = Para(c, biosMsg, ry, W, k, Theme.Accent2);
        HwStore st = HwStore.Load();
        if (st.BiosPending.Count > 0) ry = Para(c, "Written " + st.BiosAppliedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ", waiting for a restart: " + string.Join("; ", st.BiosPending.ConvertAll<string>(delegate(HwBiosPending p) { return p.Question + " -> " + p.To; }).ToArray()) + ". After restarting, press Read BIOS settings to verify.", ry, W, k, CWarn);
        Ui.Button(c, "Read BIOS settings", (int)(16 * k), ry, (int)(180 * k), (int)(34 * k), true, delegate
        {
            Busy("Reading the BIOS (SCEWIN, up to a minute)...", delegate { HwBiosDump d; string v; string e = HwBios.Read(out d, out v); if (d != null) { bios = d; biosMsg = v; } return e; }, "BIOS read.");
        });
        Ui.Button(c, "Open BIOS Editor", (int)(206 * k), ry, (int)(170 * k), (int)(34 * k), false, delegate { Action<string> t = RunTool; if (t != null) t("biosedit"); });
        ry += (int)(44 * k);
        ry = Para(c, "For anything else (undervolt, power limits, fan curves), use the BIOS menu or BIOS Editor. Backups are in " + HwBios.Dir + ".", ry, W, k, Theme.Muted);
        c.Height = ry + (int)(6 * k); y += c.Height + (int)(12 * k);
        if (bios != null)
        {
            HwGroup g = new HwGroup("Current values (read " + bios.Taken.ToString("yyyy-MM-dd HH:mm") + ", " + bios.Qs.Count + " settings)");
            foreach (string[] r in HwBios.Known(bios)) g.Add(r[0], r[2] + "   (\"" + r[1] + "\")");
            if (g.Fields.Count == 0) g.Na("Settings", HwState.Unavailable, "none of the usual settings were recognised in this export");
            int seen; string miss = HwBios.Completeness(bios, out seen);
            g.Add("Complete export?", seen >= 6 ? "Yes - " + bios.Qs.Count + " settings, including the normal menu ones (" + seen + " of 8 checked: XMP, CSM, Above 4G, Re-Size BAR, Fast Boot, Secure Boot, C-States, Hyper-Threading). SCEWIN reads menu settings and hidden ones alike." :
                  "Partial - only " + seen + " of 8 normal menu settings were found (missing: " + miss + "). SCEWIN may not see every settings store on this BIOS; anything missing can only be changed in the BIOS menu.");
            y = GroupCard(g, y, W, k);
            PCard fx = new PCard(body, "One-click BIOS fixes", 0, y, W, 10); ry = (int)(42 * k);
            foreach (string key in HwBios.FixKeys)
            {
                string kk = key, problem; List<HwBiosChange> plan = HwBios.Plan(bios, key, out problem);
                string line = HwBios.FixTitle(key) + ": " + (problem.Length > 0 ? "not available - " + problem : plan.Count == 0 ? "already set" : string.Join("; ", plan.ConvertAll<string>(delegate(HwBiosChange ch) { return ch.Q.Question + " " + ch.Q.Current + " -> " + ch.To.Label; }).ToArray()));
                ry = Para(fx, line, ry, W, k, problem.Length == 0 && plan.Count > 0 ? Theme.Text : Theme.Muted);
                if (problem.Length == 0 && plan.Count > 0)
                { Ui.Button(fx, "Apply (restart needed)", (int)(16 * k), ry, (int)(200 * k), (int)(32 * k), false, delegate { BiosFix(kk); }); ry += (int)(42 * k); }
            }
            fx.Height = ry + (int)(6 * k); y += fx.Height + (int)(12 * k);
        }
        return y;
    }
    void BiosFix(string key)
    {
        if (!Ask(HwBios.FixTitle(key) + "\n\nCuteTool will:\n1. Read the whole BIOS again and save it as a backup.\n2. Write only these on/off options.\n3. Read them back.\n\nThey take effect after you restart. If the PC doesn't start: clear CMOS (CLR_CMOS jumper, or remove the coin battery with the PC unplugged), then load your saved BIOS profile.\n\nContinue?")) return;
        Busy("Writing BIOS settings (SCEWIN)...", delegate
        {
            List<HwBiosChange> done; string e = HwBios.Apply(key, out done);
            if (e.Length == 0) { bios = HwBios.LoadLatest(); biosMsg = "Written and read back. Restart to apply, then press Read BIOS settings."; }
            return e;
        }, "Written - restart to apply.");
    }

    // ---- history
    int HistoryPage(int y, int W, float k)
    {
        HwStore st = HwStore.Load();
        PCard c = new PCard(body, "Changes made by the Hardware Hub", 0, y, W, 10); int ry = (int)(42 * k);
        if (st.OrigSaved) ry = Para(c, "Original GPU settings (what Restore defaults goes back to): " + st.OrigPowerW.ToString("0") + " W, core " + st.OrigCore + ", memory " + st.OrigMem + ".", ry, W, k, Theme.Accent2);
        for (int i = st.History.Count - 1; i >= 0; i--) ry = Para(c, st.History[i], ry, W, k, Theme.Text);
        if (st.History.Count == 0) ry = Para(c, "Nothing changed yet.", ry, W, k, Theme.Muted);
        ry = Para(c, "Stored in " + HwStore.FilePath + ".", ry, W, k, Theme.Muted);
        c.Height = ry + (int)(6 * k);
        return y + c.Height + (int)(12 * k);
    }

    // ---- one-click Windows-side optimization (Overview)
    int OptimizeCard(int y, int W, float k)
    {
        List<string> plan = new List<string>();
        HwNvml.Now n = null; string why;
        HwStore st = HwStore.Load();
        if (snap.Nvml && HwNvml.Open(out why)) n = HwNvml.ReadNow();
        bool gpu = n != null && n.MaxW > n.PowerW + 1 && !st.Applied;
        if (gpu) plan.Add("GPU power limit " + n.PowerW.ToString("0") + " -> " + n.MaxW.ToString("0") + " W (the card's own maximum; more heat and fan noise, clocks hold higher when power-limited). Tested for 2 h of gaming, undone automatically on a driver reset.");
        int sleepers = HwWakeTune.Inputs(snap).FindAll(delegate(HwWakeTune.Dev d) { return d.CanSleep; }).Count;
        if (sleepers > 0) plan.Add(sleepers + " USB input device(s): stop Windows turning them off to save power.");
        int biosFixes = 0; foreach (HwFinding f in findings) if (f.BiosFix.Length > 0) biosFixes++;
        PCard c = new PCard(body, "Optimize", 0, y, W, 10); int ry = (int)(42 * k);
        if (plan.Count == 0) ry = Para(c, "Nothing to optimize from Windows right now." + (biosFixes > 0 ? " " + biosFixes + " BIOS fix(es) are in the BIOS advisor." : ""), ry, W, k, Theme.Muted);
        else
        {
            foreach (string p in plan) ry = Para(c, "- " + p, ry, W, k, Theme.Text);
            if (biosFixes > 0) ry = Para(c, biosFixes + " more fix(es) need the BIOS - see BIOS advisor.", ry, W, k, Theme.Muted);
            HwSnapshot s = snap; double max = n != null ? n.MaxW : 0; int core = n != null ? n.Core : 0, mem = n != null ? n.Mem : 0;
            Ui.Button(c, "Apply these", (int)(16 * k), ry, (int)(140 * k), (int)(34 * k), true, delegate
            {
                if (!Ask("Apply:\n\n" + string.Join("\n\n", plan.ToArray()) + "\n\nEverything is recorded in History and can be undone.")) return;
                Busy("Optimizing...", delegate
                {
                    List<string> e = new List<string>();
                    if (gpu) { string r = HwGpu.Apply(max, core, mem, "max power", "one-click optimize"); if (r.Length > 0) e.Add("GPU: " + r); }
                    if (sleepers > 0) { string r = HwWakeTune.KeepAwake(s); if (r.Length > 0) e.Add("devices: " + r); }
                    last = HwDiscovery.Run(null); snap = last; findings = HwAdvisor.Analyze(snap);
                    return string.Join("; ", e.ToArray());
                }, "Optimized and verified. See History for details.");
            });
            ry += (int)(44 * k);
        }
        c.Height = ry + (int)(6 * k);
        return y + c.Height + (int)(12 * k);
    }
}

class HwNameForm : PWindow
{
    PInput box; public string Value = "";
    public HwNameForm() : base("Save profile", "A name for the current GPU settings.", 420, 230, false)
    {
        box = new PInput(this, "", 24, 96, 372, 36, false); box.Cue = "e.g. Fortnite";
        Ui.Button(this, "Cancel", 190, 170, 100, 36, false, delegate { DialogResult = DialogResult.Cancel; });
        Ui.Button(this, "Save", 300, 170, 96, 36, true, delegate { Value = box.Box.Text.Trim(); DialogResult = DialogResult.OK; });
        Finish();
    }
}
