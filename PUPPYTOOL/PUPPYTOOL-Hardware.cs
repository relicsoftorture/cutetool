// PUPPYTOOL-Hardware.cs - Hardware Hub: read-only hardware discovery, health checks and BIOS advisor (C# 5).
// Nothing in this file writes hardware state. Sources: registry, WMI, SetupAPI, powrprof, DXGI/NVML, DisplayConfig,
// DDC/CI, storage IOCTLs, the event log, and (when installed) PawnIO's signed IntelMSR module for MSR *reads*.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Web.Script.Serialization;

// ---------------------------------------------------------------- data model
enum HwState { Ok, Unavailable, Unsupported, Error }
enum HwSev { Good, Info, Warn, Bad }

class HwField
{
    public string Name = "", Value = "", Note = "";
    public HwState State;
}
class HwGroup
{
    public string Title = "";
    public List<HwField> Fields = new List<HwField>();
    public HwGroup(string title) { Title = title; }
    public void Add(string name, string value) { HwField f = new HwField(); f.Name = name; f.Value = value ?? ""; f.State = HwState.Ok; Fields.Add(f); }
    public void Na(string name, HwState st, string note) { HwField f = new HwField(); f.Name = name; f.State = st; f.Note = note ?? ""; f.Value = HwText.State(st) + (f.Note.Length > 0 ? " - " + f.Note : ""); Fields.Add(f); }
}
class HwFinding
{
    public string Id = "", Area = "", Title = "", Detail = "", Fix = "", Where = "", BiosFix = "";
    public HwSev Sev; public bool Firmware;
    public HwFinding(string id, HwSev sev, string area, string title, string detail) { Id = id; Sev = sev; Area = area; Title = title; Detail = detail; }
}
class HwDimm { public string Locator = "", Maker = "", Part = ""; public double CapGB; public int RatedMTs, ConfiguredMTs, Type, VoltMv, Rank; }
class HwDisk
{
    public string Name = "", Bus = "", Firmware = "", Health = "", SmartNote = ""; public int Number; public double SizeGB; public bool Nvme, SmartOk;
    public int CritWarn, TempC, SparePct, SpareThresh, UsedPct, WarnTempMin, CritTempMin; public long PowerOnHours, UnsafeShutdowns, MediaErrors, PowerCycles; public double TBWritten;
}
class HwPci { public string Name = "", Id = "", Class = ""; public int CurSpeed, CurWidth, MaxSpeed, MaxWidth; }
class HwUsb { public string Name = "", Id = "", Class = "", Wake = ""; }
class HwDisplay
{
    public string Name = "", Gdi = "", Output = ""; public int W, H, Bpp, Bpc; public double Hz, MaxHz;
    public int HdrSupported = -1, HdrOn = -1, DdcOk = -1, Brightness = -1;
}
class HwSnapshot
{
    public DateTime Taken = DateTime.Now; public bool Admin; public bool Mock { get; set; }
    // OS
    public string OsName = "", OsVersion = "", Edition = ""; public int Build, Ubr; public int Vbs = -1, Hvci = -1;
    // CPU
    public string CpuName = "", CpuVendor = ""; public int Family, Model, Stepping; public uint Microcode;
    public int PCores, ECores, Logical, L2KB, L3KB, MaxMHz; public bool Smt; public string Isa = "";
    public int PawnIo;                          // Ts.pioState: 1 ok, 2 not installed, 4 needs admin, other = not usable
    public bool MsrPl, MsrIcc, MsrLimits, MsrTherm, MsrRatios, MsrPlatform;
    public double Pl1W, Pl2W, TauS, IccMaxA; public bool Pl1On, Pl2On, PlLocked, IccLocked;
    public uint LimitBits; public ulong PkgTherm; public int TjMax, BaseRatio; public int[] TurboRatios = new int[0];
    // RAM
    public List<HwDimm> Dimms = new List<HwDimm>(); public double RamTotalGB;
    // GPU
    public string GpuName = "", GpuBoard = "", GpuDriver = "", GpuVbios = ""; public uint GpuVendorId; public bool Nvml; public string NvmlNote = "";
    public double VramMB, Bar1MB; public int PcieGenCur, PcieGenMax, PcieWidthCur, PcieWidthMax;
    public double PowerW, PowerDefW, PowerMinW, PowerMaxW; public int TempC = -1, TempSlowdown = -1, TempShutdown = -1, FanPct = -1, PState = -1;
    public int MaxCoreMHz, MaxMemMHz, CoreMHz, MemMHz; public bool ThrottleOk; public ulong Throttle;
    public bool OffsetsOk; public int CoreOff, MemOff, CoreOffMin, CoreOffMax, MemOffMin, MemOffMax;
    // Board
    public string BoardMaker = "", BoardModel = "", BoardRev = "", BiosVer = "", BiosDate = "", Chipset = "";
    // Storage / buses / displays
    public List<HwDisk> Disks = new List<HwDisk>(); public List<HwPci> Pci = new List<HwPci>(); public List<HwUsb> Usb = new List<HwUsb>();
    public List<HwDisplay> Displays = new List<HwDisplay>();
    // Power plan (AC values; -1 unknown)
    public string Plan = ""; public int Boost = -1, MinState = -1, MaxState = -1, Epp = -1, Aspm = -1, UsbSuspend = -1;
    // Event log, last 30 days (-1 unknown)
    public int Whea = -1, WheaMce = -1, WheaPcie = -1, WheaFatal = -1, Kp41 = -1, Tdr = -1, SysEvents = -1;
    public List<string> Errors = new List<string>();
}

// ---------------------------------------------------------------- built-in spec table (offline; no web lookups)
class HwSpec
{
    public string Match; public int PTurbo, MaxTurbo, Pl1, Pl2, Icc;
    public HwSpec(string m, int pt, int mt, int pl1, int pl2, int icc) { Match = m; PTurbo = pt; MaxTurbo = mt; Pl1 = pl1; Pl2 = pl2; Icc = icc; }
    // PTurbo/MaxTurbo: ratio (x100 MHz) - P-core max turbo and the highest single-core turbo (Turbo Boost Max 3.0 / TVB).
    // Pl1/Pl2/Icc: Intel Default Settings, "Performance" power delivery profile (W, W, A).
    static readonly HwSpec[] Table = new HwSpec[] {
        new HwSpec("i9-14900KS", 0, 0, 0, 0, 0),               // KS: no entry - different limits, don't guess
        new HwSpec("i9-14900K", 57, 60, 253, 253, 307),
        new HwSpec("i7-14700K", 55, 56, 253, 253, 307),
        new HwSpec("i5-14600K", 53, 53, 181, 181, 200),
        new HwSpec("i9-13900KS", 0, 0, 0, 0, 0),
        new HwSpec("i9-13900K", 54, 58, 253, 253, 307),
        new HwSpec("i7-13700K", 53, 54, 253, 253, 307),
        new HwSpec("i5-13600K", 51, 51, 181, 181, 200) };
    public static HwSpec Find(string cpuName)
    {
        if (string.IsNullOrEmpty(cpuName)) return null;
        foreach (HwSpec s in Table) if (cpuName.IndexOf(s.Match, StringComparison.OrdinalIgnoreCase) >= 0) return s.PTurbo == 0 ? null : s;
        return null;
    }
}

// ---------------------------------------------------------------- pure decoders (unit-tested in ci/HardwareTest.cs)
static class HwDecode
{
    // MSR 0x606 + 0x610: PL1/PL2 in W, tau in s
    public static void PowerLimits(ulong unitRaw, ulong plRaw, out double pl1, out double pl2, out double tau, out bool pl1On, out bool pl2On, out bool locked)
    {
        double pu = 1.0 / (1UL << (int)(unitRaw & 0xF)), tu = 1.0 / (1UL << (int)((unitRaw >> 16) & 0xF));
        pl1 = (plRaw & 0x7FFF) * pu; pl1On = ((plRaw >> 15) & 1) != 0;
        int y = (int)((plRaw >> 17) & 0x1F), z = (int)((plRaw >> 22) & 0x3);
        tau = Math.Pow(2, y) * (1.0 + z / 4.0) * tu;
        pl2 = ((plRaw >> 32) & 0x7FFF) * pu; pl2On = ((plRaw >> 47) & 1) != 0;
        locked = ((plRaw >> 63) & 1) != 0;
    }
    // MSR 0x601 VR_CURRENT_CONFIG: current limit in 1/8 A
    public static double IccMax(ulong raw, out bool locked) { locked = ((raw >> 31) & 1) != 0; return (raw & 0x1FFF) / 8.0; }
    // MSR 0x64F CORE_PERF_LIMIT_REASONS: low 16 bits = now, high 16 = logged since cleared
    static readonly string[] LimitNames = { "PROCHOT", "Thermal", "", "", "Residency state regulation", "Average thermal limit", "VR thermal alert",
        "VR current (TDC)", "Electrical design point / ICCMax", "", "Package power limit PL1", "Package power limit PL2", "Max turbo limit (active cores)",
        "Turbo transition attenuation", "", "" };
    public static string LimitText(uint bits, bool logged)
    {
        List<string> o = new List<string>(); int sh = logged ? 16 : 0;
        for (int i = 0; i < 16; i++) if (((bits >> (i + sh)) & 1) != 0 && LimitNames[i].Length > 0) o.Add(LimitNames[i]);
        return o.Count == 0 ? "none" : string.Join(", ", o.ToArray());
    }
    public static bool LimitLogged(uint bits, int bit) { return ((bits >> (bit + 16)) & 1) != 0; }
    // NVMe SMART / Health Information log page (02h), 512 bytes
    public static bool NvmeSmart(byte[] b, int off, HwDisk d)
    {
        if (b == null || b.Length < off + 512) return false;
        d.CritWarn = b[off]; int k = BitConverter.ToUInt16(b, off + 1); d.TempC = k > 0 ? k - 273 : -1;
        d.SparePct = b[off + 3]; d.SpareThresh = b[off + 4]; d.UsedPct = b[off + 5];
        ulong written = BitConverter.ToUInt64(b, off + 48); d.TBWritten = written * 512000.0 / 1e12;
        d.PowerCycles = (long)BitConverter.ToUInt64(b, off + 112);
        d.PowerOnHours = (long)BitConverter.ToUInt64(b, off + 128);
        d.UnsafeShutdowns = (long)BitConverter.ToUInt64(b, off + 144);
        d.MediaErrors = (long)BitConverter.ToUInt64(b, off + 160);
        d.WarnTempMin = (int)BitConverter.ToUInt32(b, off + 192); d.CritTempMin = (int)BitConverter.ToUInt32(b, off + 196);
        d.SmartOk = true; return true;
    }
    public static string PcieSpeed(int s) { return s == 1 ? "Gen1 (2.5 GT/s)" : s == 2 ? "Gen2 (5 GT/s)" : s == 3 ? "Gen3 (8 GT/s)" : s == 4 ? "Gen4 (16 GT/s)" : s == 5 ? "Gen5 (32 GT/s)" : s == 6 ? "Gen6 (64 GT/s)" : "?"; }
    public static bool ValidWidth(int w) { return w == 1 || w == 2 || w == 4 || w == 8 || w == 12 || w == 16 || w == 32; }
    public static string GpuThrottle(ulong r)
    {
        List<string> o = new List<string>();
        if ((r & 0x1) != 0) o.Add("idle"); if ((r & 0x2) != 0) o.Add("application clocks"); if ((r & 0x4) != 0) o.Add("power limit");
        if ((r & 0x8) != 0) o.Add("hardware slowdown"); if ((r & 0x20) != 0) o.Add("driver thermal limit"); if ((r & 0x40) != 0) o.Add("hardware thermal limit");
        if ((r & 0x80) != 0) o.Add("PSU power brake"); if ((r & 0x100) != 0) o.Add("display clock");
        return o.Count == 0 ? "none" : string.Join(", ", o.ToArray());
    }
    public static string BoardVendor(string subsys)
    {
        // PCI subsystem vendor ID (last 4 hex digits of SUBSYS_xxxxVVVV)
        switch ((subsys ?? "").ToUpperInvariant())
        {
            case "1043": return "ASUS"; case "1458": return "Gigabyte"; case "1462": return "MSI"; case "3842": return "EVGA"; case "19DA": return "Zotac";
            case "196E": return "PNY"; case "10DE": return "NVIDIA (Founders Edition)"; case "1569": return "Palit"; case "10B0": return "Gainward"; case "1B4C": return "Galax / KFA2";
            case "7377": return "Colorful"; case "1682": return "XFX"; case "148C": return "PowerColor"; case "1DA2": return "Sapphire"; case "1849": return "ASRock"; case "1002": return "AMD";
            case "8086": return "Intel"; case "1DA3": return "Inno3D";
        }
        return "";
    }
}

static class HwText
{
    public static string State(HwState s) { return s == HwState.Unavailable ? "Unavailable" : s == HwState.Unsupported ? "Unsupported" : s == HwState.Error ? "Error" : "OK"; }
    public static string Sev(HwSev s) { return s == HwSev.Good ? "OK" : s == HwSev.Info ? "Info" : s == HwSev.Warn ? "Check" : "Fix"; }
    public static string Gb(double gb) { return gb >= 1000 ? (gb / 1000).ToString("0.0#") + " TB" : gb.ToString("0") + " GB"; }
    public static string PioNote(int st)
    {
        return st == 2 ? "PawnIO isn't installed (System Monitor installs it when CPU temperature is turned on)" : st == 4 ? "needs CuteTool running as administrator" :
               st == 3 ? "PawnIO module missing or changed - reinstall CuteTool" : st == 6 ? "CPU register reads are only implemented for Intel CPUs" : "PawnIO isn't usable right now";
    }
}

// ---------------------------------------------------------------- health checks and BIOS advisor (pure: snapshot in, findings out)
static class HwAdvisor
{
    const string GB = "Gigabyte menu names, may differ by BIOS version: ";
    public static bool IsRaptorLakeS(HwSnapshot s) { return s.CpuVendor == "GenuineIntel" && s.Family == 6 && (s.Model == 0xB7 || s.Model == 0xBF); }
    public static List<HwFinding> Analyze(HwSnapshot s)
    {
        List<HwFinding> f = new List<HwFinding>();
        HwSpec spec = HwSpec.Find(s.CpuName);
        bool gigabyte = s.BoardMaker.IndexOf("Gigabyte", StringComparison.OrdinalIgnoreCase) >= 0;
        string gb = gigabyte ? GB : "Menu names from Gigabyte boards, yours may differ: ";

        // ---- CPU: Vmin Shift microcode
        if (IsRaptorLakeS(s) && s.Microcode != 0)
        {
            if (s.Model == 0xB7)
            {
                if (s.Microcode < 0x12F) { HwFinding x = new HwFinding("cpu.microcode.old", HwSev.Bad, "CPU", "CPU microcode is older than 0x12F", "Running 0x" + s.Microcode.ToString("X") + ". Intel's Vmin Shift fix for 13th/14th gen desktop CPUs is microcode 0x12F (with 0x12B before it). Older microcode lets the CPU request voltages that can degrade it over time."); x.Firmware = true; x.Fix = "Update the BIOS to a version that lists microcode 0x12F (or newer) in its release notes."; x.Where = gb + "Q-Flash (F8 in BIOS), BIOS file from the board's support page."; f.Add(x); }
                else f.Add(new HwFinding("cpu.microcode.ok", HwSev.Good, "CPU", "Microcode 0x" + s.Microcode.ToString("X") + " includes the Vmin Shift fix", "0x12F or newer is loaded."));
            }
            else f.Add(new HwFinding("cpu.microcode.check", HwSev.Info, "CPU", "Microcode 0x" + s.Microcode.ToString("X"), "Make sure the BIOS includes Intel's latest Raptor Lake microcode update (released alongside 0x12F)."));
        }

        // ---- CPU: power limits vs Intel Default Settings
        if (s.MsrPl && spec != null)
        {
            bool unlimited = s.Pl1W >= 4000 || s.Pl2W >= 4000;
            bool over = s.Pl1W > spec.Pl1 + 1 || s.Pl2W > spec.Pl2 + 1 || (s.MsrIcc && s.IccMaxA > spec.Icc + 1);
            if (unlimited || over)
            {
                HwFinding x = new HwFinding("cpu.limits.above", unlimited ? HwSev.Bad : HwSev.Warn, "CPU", unlimited ? "CPU power limits are unlimited" : "CPU limits are above Intel Default Settings",
                    "Now: PL1 " + s.Pl1W.ToString("0") + " W, PL2 " + s.Pl2W.ToString("0") + " W" + (s.MsrIcc ? ", ICCMax " + s.IccMaxA.ToString("0") + " A" : "") +
                    ". Intel Default Settings (Performance) for this CPU: PL1 = PL2 = " + spec.Pl1 + " W, ICCMax " + spec.Icc + " A. Intel recommends these limits plus the latest microcode to avoid Vmin Shift degradation. In games the difference is small; in all-core loads it mostly adds heat.");
                x.Firmware = true; x.Fix = "Select the Intel Default Settings profile (Performance), or set PL1 = PL2 = " + spec.Pl1 + " W and ICCMax = " + spec.Icc + " A."; x.Where = gb + "Tweaker > Advanced CPU Settings (power limit / IccMax), or the Intel Default Settings option."; f.Add(x);
            }
            else f.Add(new HwFinding("cpu.limits.ok", HwSev.Good, "CPU", "CPU limits are within Intel Default Settings", "PL1 " + s.Pl1W.ToString("0") + " W, PL2 " + s.Pl2W.ToString("0") + " W" + (s.MsrIcc ? ", ICCMax " + s.IccMaxA.ToString("0") + " A" : "") + "."));
        }
        else if (!s.MsrPl && IsRaptorLakeS(s) && !s.Mock)
            f.Add(new HwFinding("cpu.limits.unknown", HwSev.Info, "CPU", "CPU power limits can't be read", HwText.PioNote(s.PawnIo) + ". Without them the Hub can't confirm Intel Default Settings."));

        // ---- CPU: ratio limits above spec
        if (s.MsrRatios && spec != null && s.TurboRatios.Length > 0)
        {
            int top = 0, last = 0; foreach (int r in s.TurboRatios) { if (r > top) top = r; if (r > 0) last = r; }
            if (top > spec.MaxTurbo)
            { HwFinding x = new HwFinding("cpu.ratio.oc", HwSev.Warn, "CPU", "CPU turbo ratio is overclocked", "Highest turbo ratio limit is " + top + " (" + (top / 10.0).ToString("0.0") + " GHz); this CPU's rated maximum is " + spec.MaxTurbo + ". On 13th/14th gen this raises voltage requests and Vmin Shift risk."); x.Firmware = true; x.Fix = "Return the P-core ratio to Auto/stock."; x.Where = gb + "Tweaker > CPU Upgrade / Advanced CPU Settings > ratio settings."; f.Add(x); }
            else if (last > spec.PTurbo)
            { HwFinding x = new HwFinding("cpu.ratio.allcore", HwSev.Info, "CPU", "All-core P-core ratio is above Intel's rated P-core turbo", "With the most cores active the limit is " + last + " (" + (last / 10.0).ToString("0.0") + " GHz); Intel rates the P-cores at " + (spec.PTurbo / 10.0).ToString("0.0") + " GHz max turbo. This is an all-core overclock. If you ever see crashes or WHEA errors, this is the first setting to return to stock."); x.Firmware = true; x.Where = gb + "Tweaker > Advanced CPU Settings > ratio settings."; f.Add(x); }
        }

        // ---- CPU: what limited clocks since boot
        if (s.MsrLimits)
        {
            uint b = s.LimitBits;
            if (HwDecode.LimitLogged(b, 1) || HwDecode.LimitLogged(b, 0))
            { HwFinding x = new HwFinding("cpu.throttle.thermal", HwSev.Warn, "CPU", "CPU hit its temperature limit", "The CPU logged thermal or PROCHOT throttling since it was last cleared (boot, or a tool like HWiNFO/ThrottleStop clearing the log). Cooling is the bottleneck when this happens - raising power limits won't help."); x.Fix = "Check the AIO pump is running, the cooler's mounting pressure and paste, and fan curves. An undervolt (BIOS) lowers heat the most."; f.Add(x); }
            else f.Add(new HwFinding("cpu.throttle.nothermal", HwSev.Good, "CPU", "No thermal throttling logged", "The CPU hasn't hit its temperature limit since the log was last cleared."));
            if (HwDecode.LimitLogged(b, 10) || HwDecode.LimitLogged(b, 11))
                f.Add(new HwFinding("cpu.throttle.power", HwSev.Info, "CPU", "CPU was power-limited at some point", "PL1/PL2 limited clocks (normal in all-core loads at Intel Default Settings; rare in games). Logged: " + HwDecode.LimitText(b, true) + "."));
            if (HwDecode.LimitLogged(b, 8) || HwDecode.LimitLogged(b, 7))
                f.Add(new HwFinding("cpu.throttle.current", HwSev.Info, "CPU", "CPU was current-limited at some point", "The ICCMax / VR current limit capped clocks. Expected under heavy all-core loads with Intel's limits."));
        }

        // ---- RAM
        if (s.Dimms.Count > 0)
        {
            HwDimm d0 = s.Dimms[0];
            bool ddr5 = d0.Type == 34;
            if (ddr5 && d0.ConfiguredMTs > 0 && d0.ConfiguredMTs <= 4800)
            { HwFinding x = new HwFinding("ram.xmp.off", HwSev.Warn, "Memory", "RAM is running at the JEDEC default speed", "Configured speed is " + d0.ConfiguredMTs + " MT/s, the DDR5 fallback. XMP is probably off (or the BIOS was reset)."); x.Firmware = true; x.Fix = "Enable XMP profile 1, then run a memory test before trusting it."; x.Where = gb + "Tweaker > Extreme Memory Profile (X.M.P.)."; x.BiosFix = "xmp"; f.Add(x); }
            else if (d0.ConfiguredMTs > 0) f.Add(new HwFinding("ram.speed", HwSev.Good, "Memory", "RAM is running at " + d0.ConfiguredMTs + " MT/s", ddr5 ? "Above the JEDEC default, so XMP (or a manual overclock) is active." : ""));
            Dictionary<string, int> parts = new Dictionary<string, int>();
            foreach (HwDimm d in s.Dimms) { string k = d.Part.Trim().ToUpperInvariant(); parts[k] = parts.ContainsKey(k) ? parts[k] + 1 : 1; }
            if (parts.Count > 1) f.Add(new HwFinding("ram.mixed", HwSev.Warn, "Memory", "Mixed RAM kits", "Modules have different part numbers. Mixed kits often won't run their XMP speed stably."));
            if (s.Dimms.Count == 1) f.Add(new HwFinding("ram.single", HwSev.Warn, "Memory", "Only one RAM module", "One module runs in a single channel (on DDR5: 2 x 32-bit subchannels, but still half the bandwidth of two modules)."));
            if (s.Dimms.Count == 3) f.Add(new HwFinding("ram.three", HwSev.Info, "Memory", "Three RAM modules", "An odd number of modules runs partly single-channel."));
        }

        // ---- GPU
        if (s.Nvml)
        {
            if (s.Bar1MB > 0 && s.VramMB > 0)
            {
                if (s.Bar1MB <= 256.5)
                { HwFinding x = new HwFinding("gpu.rebar.off", HwSev.Info, "GPU", "Resizable BAR is off", "The CPU can map only " + s.Bar1MB.ToString("0") + " MB of VRAM at once. NVIDIA enables ReBAR per game from its own whitelist, so gains are game-dependent (often 0-5%)."); x.Firmware = true; x.Fix = "Enable Above 4G Decoding and Re-Size BAR Support (needs CSM off / UEFI boot)."; x.Where = gb + "Settings > IO Ports > Above 4G Decoding, Re-Size BAR Support; Boot > CSM Support: Disabled."; x.BiosFix = "rebar"; f.Add(x); }
                else if (s.Bar1MB >= s.VramMB * 0.9) f.Add(new HwFinding("gpu.rebar.on", HwSev.Good, "GPU", "Resizable BAR is on", "BAR1 covers " + s.Bar1MB.ToString("0") + " MB."));
            }
            if (s.PcieWidthCur > 0 && s.PcieWidthMax > 0 && s.PcieWidthCur < s.PcieWidthMax)
            { HwFinding x = new HwFinding("gpu.pcie.width", HwSev.Warn, "GPU", "GPU is running at x" + s.PcieWidthCur + " instead of x" + s.PcieWidthMax, "Fewer PCIe lanes than the card supports. Usually the wrong slot, a riser, bifurcation, or a lane shared with an M.2 slot."); x.Fix = "Use the top PCIe x16 slot (from the CPU), reseat the card, check whether an M.2 slot shares its lanes."; x.Firmware = true; x.Where = gb + "Settings > IO Ports > PCIEX16 Bifurcation (should be Auto / x16)."; f.Add(x); }
            else if (s.PcieWidthCur > 0 && s.PcieWidthCur == s.PcieWidthMax) f.Add(new HwFinding("gpu.pcie.ok", HwSev.Good, "GPU", "GPU link width x" + s.PcieWidthCur, "Full width. (The link speed drops to Gen1 at idle to save power - that's normal.)"));
            if (s.ThrottleOk && (s.Throttle & (0x8 | 0x40 | 0x80)) != 0)
                f.Add(new HwFinding("gpu.throttle.hw", HwSev.Warn, "GPU", "GPU hardware slowdown is active", "Reason: " + HwDecode.GpuThrottle(s.Throttle) + ". Usually a temperature or power-delivery problem (PSU, cables)."));
            if (s.PowerMaxW > 0 && s.PowerW > 0 && s.PowerMaxW > s.PowerW + 1)
                f.Add(new HwFinding("gpu.power.headroom", HwSev.Info, "GPU", "GPU power limit can go up to " + s.PowerMaxW.ToString("0") + " W", "Now " + s.PowerW.ToString("0") + " W (default " + s.PowerDefW.ToString("0") + " W). Only helps when the GPU is power-limited in games. GPU tuning will come in a later CuteTool version; for now use Afterburner."));
        }

        // ---- storage
        foreach (HwDisk d in s.Disks)
        {
            if (!d.SmartOk) continue;
            if (d.CritWarn != 0)
            { HwFinding x = new HwFinding("disk.critical", HwSev.Bad, "Storage", d.Name + " reports a critical warning", "NVMe critical warning flags: 0x" + d.CritWarn.ToString("X2") + ((d.CritWarn & 1) != 0 ? " (spare below threshold)" : "") + ((d.CritWarn & 2) != 0 ? " (temperature)" : "") + ((d.CritWarn & 4) != 0 ? " (reliability degraded)" : "") + ((d.CritWarn & 8) != 0 ? " (read-only)" : "") + ". Back up this drive now."); f.Add(x); }
            if (d.UsedPct >= 90) f.Add(new HwFinding("disk.wear", HwSev.Bad, "Storage", d.Name + " is " + d.UsedPct + "% worn", "Rated endurance is nearly used up. Plan a replacement and keep backups."));
            else if (d.UsedPct >= 70) f.Add(new HwFinding("disk.wear", HwSev.Warn, "Storage", d.Name + " is " + d.UsedPct + "% worn", "Past most of its rated endurance."));
            if (d.MediaErrors > 0) f.Add(new HwFinding("disk.media", HwSev.Warn, "Storage", d.Name + " has " + d.MediaErrors + " media errors", "Unrecovered data integrity errors were logged. Back up and watch whether the number grows."));
            if (d.CritTempMin > 0 || d.WarnTempMin > 10) f.Add(new HwFinding("disk.hot", HwSev.Info, "Storage", d.Name + " has run hot", d.WarnTempMin + " min above its warning temperature, " + d.CritTempMin + " min above critical. It may have throttled. A heatsink or airflow helps."));
            if (d.CritWarn == 0 && d.UsedPct < 70 && d.MediaErrors == 0) f.Add(new HwFinding("disk.ok", HwSev.Good, "Storage", d.Name + " is healthy", d.UsedPct + "% worn, " + d.TempC + " C, " + d.PowerOnHours + " h powered on."));
        }

        // ---- event log
        if (s.Whea > 0)
        {
            bool cpu = s.WheaMce > 0;
            HwFinding x = new HwFinding("events.whea", cpu ? HwSev.Bad : HwSev.Warn, "Stability", s.Whea + " hardware error(s) (WHEA) in the last 30 days",
                (s.WheaMce > 0 ? s.WheaMce + " machine-check (CPU/cache/memory). " : "") + (s.WheaPcie > 0 ? s.WheaPcie + " PCIe. " : "") + (s.WheaFatal > 0 ? s.WheaFatal + " fatal. " : "") +
                (cpu ? "Corrected machine checks on a 13th/14th gen CPU are an early sign of instability: overclock, undervolt, RAM overclock, or Vmin Shift. Undo the newest BIOS change first." : "PCIe errors are often a riser, slot, or ASPM issue."));
            x.Fix = "Open Event Viewer > Windows Logs > System, filter source WHEA-Logger to see which component."; f.Add(x);
        }
        else if (s.Whea == 0 && s.SysEvents == 0) f.Add(new HwFinding("events.unavailable", HwSev.Info, "Stability", "Hardware errors can't be checked: the System event log is empty", "Logging is switched off (CuteOS does that), so no WHEA, unexpected-shutdown or GPU-reset events are recorded. A clean result here would mean nothing. Run Restore-Logging.ps1 if you want crashes recorded."));
        else if (s.Whea == 0) f.Add(new HwFinding("events.whea.none", HwSev.Good, "Stability", "No hardware errors (WHEA) in 30 days", "No corrected or fatal hardware errors logged."));
        if (s.Kp41 > 0) f.Add(new HwFinding("events.kp41", HwSev.Warn, "Stability", s.Kp41 + " unexpected shutdown(s) in 30 days", "Kernel-Power 41: Windows didn't shut down cleanly (crash, freeze, power loss or a hard reset)."));
        if (s.Tdr > 0) f.Add(new HwFinding("events.tdr", HwSev.Warn, "Stability", s.Tdr + " GPU driver reset(s) in 30 days", "Display event 4101: the GPU stopped responding and the driver recovered. Common causes: GPU overclock, driver issue, or power delivery."));

        // ---- displays
        foreach (HwDisplay d in s.Displays)
            if (d.Hz > 0 && d.MaxHz > d.Hz + 1.5)
            { HwFinding x = new HwFinding("display.refresh", HwSev.Warn, "Display", d.Name + " is at " + d.Hz.ToString("0.##") + " Hz", "It supports " + d.MaxHz.ToString("0.##") + " Hz at " + d.W + "x" + d.H + "."); x.Fix = "Settings > System > Display > Advanced display > refresh rate."; f.Add(x); }

        // ---- Windows
        if (s.Hvci == 1) f.Add(new HwFinding("os.hvci", HwSev.Info, "Windows", "Memory integrity (HVCI) is on", "Costs a little CPU performance in some games and blocks runtime CPU tuning tools. It's a real security feature - turning it off is your call."));

        // ---- always-on BIOS safety notes and the undervolt path
        if (IsRaptorLakeS(s) && s.CpuName.IndexOf("K", StringComparison.Ordinal) >= 0)
        {
            HwFinding x = new HwFinding("bios.undervolt", HwSev.Info, "CPU", "Undervolting is a BIOS change on this platform", "Windows tools (XTU, ThrottleStop) are blocked by Undervolt Protection and memory integrity. Do it in the BIOS in small steps, and after each step play normally for a few days and recheck this Hub's hardware error (WHEA) count."); x.Firmware = true; x.Where = gb + "Tweaker > Advanced Voltage Settings (CPU Vcore mode / offset, or AC/DC load line)."; f.Add(x);
        }
        return f;
    }
    // BIOS advisor = firmware findings that aren't "Good", plus the two safety steps
    public static List<HwFinding> Bios(List<HwFinding> all)
    {
        List<HwFinding> o = new List<HwFinding>();
        HwFinding save = new HwFinding("bios.save", HwSev.Info, "Before you start", "Save your current BIOS settings to a profile", "So you can get back with one click if something doesn't boot or isn't stable."); save.Where = "Gigabyte: Save & Exit > Save Profiles (also to a USB stick)."; o.Add(save);
        foreach (HwFinding f in all) if (f.Firmware && f.Sev != HwSev.Good) o.Add(f);
        HwFinding cmos = new HwFinding("bios.cmos", HwSev.Info, "If it doesn't boot", "Clear CMOS, then load the saved profile", "CuteTool can't undo BIOS changes if Windows doesn't start. Clear CMOS with the board's CLR_CMOS jumper or by removing the coin battery for a minute (PC unplugged), then load your profile."); o.Add(cmos);
        return o;
    }
}

// ---------------------------------------------------------------- discovery (read-only)
static class HwDiscovery
{
    static void Try(HwSnapshot s, string part, Action a)
    {
        try { a(); }
        catch (Exception ex) { s.Errors.Add(part + ": " + ex.Message); try { Log.W("hardware hub: " + part + ": " + ex.Message); } catch { } }
    }
    public static HwSnapshot Run(Action<string> progress)
    {
        HwSnapshot s = new HwSnapshot();
        Action<string> p = progress ?? (Action<string>)delegate(string x) { };
        try { s.Admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } catch { }
        p("Windows"); Try(s, "windows", delegate { Os(s); });
        p("CPU"); Try(s, "cpu", delegate { Cpu(s); }); Try(s, "cpu registers", delegate { Msr(s); });
        p("Memory"); Try(s, "memory", delegate { Ram(s); });
        p("Motherboard"); Try(s, "board", delegate { Board(s); });
        p("PCI devices"); Try(s, "pci", delegate { Pci(s); });
        p("GPU"); Try(s, "gpu", delegate { Gpu(s); });
        p("Storage"); Try(s, "storage", delegate { Storage(s); });
        p("USB"); Try(s, "usb", delegate { Usb(s); });
        p("Displays"); Try(s, "displays", delegate { Displays(s); });
        p("Power plan"); Try(s, "power", delegate { Power(s); });
        p("Event log"); Try(s, "events", delegate { Events(s); });
        SaveSummary(s);
        return s;
    }
    // 3.40.49: a short identity summary (hardware-summary.json) for other CuteTool parts - the backup manifest
    // records it so a restore can tell when the backup came from different hardware. Written on every scan.
    public static string SummaryPath = Path.Combine(Config.Root, "hardware-summary.json");
    static void SaveSummary(HwSnapshot s)
    {
        try
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["taken"] = s.Taken.ToUniversalTime().ToString("o");
            d["os"] = s.OsName; d["osVersion"] = s.OsVersion; d["build"] = s.Build + "." + s.Ubr;
            d["cpu"] = s.CpuName; d["microcode"] = s.Microcode == 0 ? "" : "0x" + s.Microcode.ToString("X");
            d["board"] = (s.BoardMaker + " " + s.BoardModel).Trim(); d["bios"] = s.BiosVer; d["biosDate"] = s.BiosDate;
            d["gpu"] = s.GpuName; d["gpuDriver"] = s.GpuDriver; d["gpuVbios"] = s.GpuVbios;
            d["ramGB"] = Math.Round(s.RamTotalGB, 1);
            List<object> dimms = new List<object>();
            foreach (HwDimm m in s.Dimms) { Dictionary<string, object> x = new Dictionary<string, object>(); x["slot"] = m.Locator; x["maker"] = m.Maker; x["part"] = m.Part; x["gb"] = m.CapGB; x["mts"] = m.ConfiguredMTs; dimms.Add(x); }
            d["dimms"] = dimms;
            string tmp = SummaryPath + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(d));
            if (File.Exists(SummaryPath)) File.Delete(SummaryPath);
            File.Move(tmp, SummaryPath);
        }
        catch (Exception ex) { s.Errors.Add("summary file: " + ex.Message); }
    }

    static ManagementObjectCollection Wmi(string scope, string q)
    {
        ManagementObjectSearcher m = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(q));
        m.Options.Timeout = TimeSpan.FromSeconds(10); m.Options.ReturnImmediately = false;
        return m.Get();
    }
    static string S(ManagementBaseObject o, string n) { try { object v = o[n]; return v == null ? "" : Convert.ToString(v).Trim(); } catch { return ""; } }
    static long L(ManagementBaseObject o, string n) { try { object v = o[n]; return v == null ? 0 : Convert.ToInt64(v); } catch { return 0; } }

    // ---- Windows
    static void Os(HwSnapshot s)
    {
        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            if (k != null)
            {
                int.TryParse(Convert.ToString(k.GetValue("CurrentBuild")), out s.Build);
                try { s.Ubr = Convert.ToInt32(k.GetValue("UBR", 0)); } catch { }
                s.OsVersion = Convert.ToString(k.GetValue("DisplayVersion", "")); s.Edition = Convert.ToString(k.GetValue("EditionID", ""));
                string pn = Convert.ToString(k.GetValue("ProductName", ""));
                s.OsName = s.Build >= 22000 ? pn.Replace("Windows 10", "Windows 11") : pn;
            }
        }
        try
        {
            foreach (ManagementObject o in Wmi(@"\\.\root\Microsoft\Windows\DeviceGuard", "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard"))
            {
                s.Vbs = (int)L(o, "VirtualizationBasedSecurityStatus") == 2 ? 1 : 0; s.Hvci = 0;
                uint[] run = o["SecurityServicesRunning"] as uint[];
                if (run != null) foreach (uint r in run) if (r == 2) s.Hvci = 1;
            }
        }
        catch (Exception ex) { s.Errors.Add("device guard: " + ex.Message); }
    }

    // ---- CPU (registry + topology + ISA)
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformationEx(int rel, IntPtr buf, ref uint len);
    [DllImport("kernel32.dll")] static extern bool IsProcessorFeaturePresent(uint f);
    static void Cpu(HwSnapshot s)
    {
        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            if (k == null) return;
            s.CpuName = Convert.ToString(k.GetValue("ProcessorNameString", "")).Trim();
            s.CpuVendor = Convert.ToString(k.GetValue("VendorIdentifier", ""));
            string id = Convert.ToString(k.GetValue("Identifier", ""));          // "Intel64 Family 6 Model 183 Stepping 1"
            string[] w = id.Split(' ');
            for (int i = 0; i + 1 < w.Length; i++)
            {
                if (w[i] == "Family") int.TryParse(w[i + 1], out s.Family);
                if (w[i] == "Model") int.TryParse(w[i + 1], out s.Model);
                if (w[i] == "Stepping") int.TryParse(w[i + 1], out s.Stepping);
            }
            byte[] rev = k.GetValue("Update Revision") as byte[];
            if (rev != null && rev.Length >= 8) s.Microcode = BitConverter.ToUInt32(rev, 4);
            try { s.MaxMHz = Convert.ToInt32(k.GetValue("~MHz", 0)); } catch { }
        }
        // topology: RelationProcessorCore (0) - EfficiencyClass splits P/E cores, the mask counts threads
        uint len = 0; GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);
        if (len > 0)
        {
            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (GetLogicalProcessorInformationEx(0, buf, ref len))
                {
                    List<int> cls = new List<int>(); List<int> thr = new List<int>(); int off = 0, maxCls = 0;
                    while (off < len)
                    {
                        IntPtr e = new IntPtr(buf.ToInt64() + off);
                        int size = Marshal.ReadInt32(e, 4);
                        int ec = Marshal.ReadByte(e, 9);
                        ulong mask = (ulong)Marshal.ReadInt64(e, 32);
                        int n = 0; for (int b = 0; b < 64; b++) if (((mask >> b) & 1) != 0) n++;
                        cls.Add(ec); thr.Add(n); if (ec > maxCls) maxCls = ec;
                        if (size <= 0) break; off += size;
                    }
                    for (int i = 0; i < cls.Count; i++)
                    {
                        s.Logical += thr[i]; if (thr[i] > 1) s.Smt = true;
                        if (maxCls > 0 && cls[i] == maxCls) s.PCores++; else if (maxCls > 0) s.ECores++; else s.PCores++;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        foreach (ManagementObject o in Wmi(@"\\.\root\cimv2", "SELECT L2CacheSize, L3CacheSize, MaxClockSpeed FROM Win32_Processor"))
        { s.L2KB = (int)L(o, "L2CacheSize"); s.L3KB = (int)L(o, "L3CacheSize"); int mx = (int)L(o, "MaxClockSpeed"); if (mx > 0) s.MaxMHz = mx; break; }
        List<string> isa = new List<string>();
        uint[] codes = { 36, 37, 38, 39, 40, 41 }; string[] names = { "SSSE3", "SSE4.1", "SSE4.2", "AVX", "AVX2", "AVX-512" };
        for (int i = 0; i < codes.Length; i++) if (IsProcessorFeaturePresent(codes[i])) isa.Add(names[i]);
        s.Isa = string.Join(" ", isa.ToArray());
    }

    // ---- MSR reads through PawnIO (read-only; pinned to a P-core that isn't core 0)
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr h, UIntPtr mask);
    static void Msr(HwSnapshot s)
    {
        if (s.CpuVendor != "GenuineIntel") { s.PawnIo = 6; return; }
        ulong v;
        Thread.BeginThreadAffinity();
        UIntPtr old = UIntPtr.Zero;
        try
        {
            if (s.Logical > 2) old = SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << 2));   // logical CPU 2: a P-core on hybrid Intel, never core 0
            bool any = Ts.ReadMsr(0x1A2, out v);
            s.PawnIo = Ts.PawnIoState;
            if (!any) return;
            s.TjMax = (int)((v >> 16) & 0xFF);
            ulong unit, pl;
            if (Ts.ReadMsr(0x606, out unit) && Ts.ReadMsr(0x610, out pl))
            { HwDecode.PowerLimits(unit, pl, out s.Pl1W, out s.Pl2W, out s.TauS, out s.Pl1On, out s.Pl2On, out s.PlLocked); s.MsrPl = true; }
            if (Ts.ReadMsr(0x601, out v)) { s.IccMaxA = HwDecode.IccMax(v, out s.IccLocked); s.MsrIcc = s.IccMaxA > 0; }
            if (Ts.ReadMsr(0x64F, out v)) { s.LimitBits = (uint)v; s.MsrLimits = true; }
            if (Ts.ReadMsr(0x1B1, out v)) { s.PkgTherm = v; s.MsrTherm = true; }
            if (Ts.ReadMsr(0xCE, out v)) { s.BaseRatio = (int)((v >> 8) & 0xFF); s.MsrPlatform = true; }
            if (Ts.ReadMsr(0x1AD, out v))
            {
                List<int> r = new List<int>();
                for (int i = 0; i < 8; i++) { int x = (int)((v >> (i * 8)) & 0xFF); if (x > 0) r.Add(x); }
                if (r.Count > 0 && r[0] >= 10 && r[0] <= 90) { s.TurboRatios = r.ToArray(); s.MsrRatios = true; }
            }
        }
        finally
        {
            if (old != UIntPtr.Zero) SetThreadAffinityMask(GetCurrentThread(), old);
            Thread.EndThreadAffinity();
        }
    }

    // ---- RAM (SMBIOS through WMI; active timings need a memory-controller read CuteTool doesn't do)
    static void Ram(HwSnapshot s)
    {
        foreach (ManagementObject o in Wmi(@"\\.\root\cimv2", "SELECT * FROM Win32_PhysicalMemory"))
        {
            HwDimm d = new HwDimm();
            d.Locator = S(o, "DeviceLocator"); d.Maker = S(o, "Manufacturer"); d.Part = S(o, "PartNumber");
            d.CapGB = L(o, "Capacity") / 1073741824.0; d.RatedMTs = (int)L(o, "Speed"); d.ConfiguredMTs = (int)L(o, "ConfiguredClockSpeed");
            d.Type = (int)L(o, "SMBIOSMemoryType"); d.VoltMv = (int)L(o, "ConfiguredVoltage"); d.Rank = (int)(L(o, "Attributes") & 0xF);
            s.Dimms.Add(d); s.RamTotalGB += d.CapGB;
        }
    }

    // ---- motherboard
    static void Board(HwSnapshot s)
    {
        foreach (ManagementObject o in Wmi(@"\\.\root\cimv2", "SELECT Manufacturer, Product, Version FROM Win32_BaseBoard"))
        { s.BoardMaker = S(o, "Manufacturer"); s.BoardModel = S(o, "Product"); s.BoardRev = S(o, "Version"); break; }
        foreach (ManagementObject o in Wmi(@"\\.\root\cimv2", "SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
        {
            s.BiosVer = S(o, "SMBIOSBIOSVersion"); string d = S(o, "ReleaseDate");
            if (d.Length >= 8) s.BiosDate = d.Substring(0, 4) + "-" + d.Substring(4, 2) + "-" + d.Substring(6, 2);
            break;
        }
    }

    // ---- SetupAPI: PCI devices with PCIe link state, USB devices
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(Guid g, uint p) { fmtid = g; pid = p; } }
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwnd, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint idx, ref SP_DEVINFO_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA d, ref DEVPROPKEY key, out uint type, byte[] buf, uint size, out uint req, uint flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA d, StringBuilder id, int size, out int req);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    static readonly Guid DevGeneral = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), PciProps = new Guid("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
    static string PropStr(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid)
    {
        DEVPROPKEY k = new DEVPROPKEY(g, pid); uint t, req; byte[] b = new byte[1024];
        if (!SetupDiGetDevicePropertyW(set, ref d, ref k, out t, b, (uint)b.Length, out req, 0) || t != 0x12) return "";
        string x = Encoding.Unicode.GetString(b, 0, (int)Math.Min(req, (uint)b.Length)); int z = x.IndexOf('\0'); return z >= 0 ? x.Substring(0, z) : x;
    }
    static int PropU32(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid)
    {
        DEVPROPKEY k = new DEVPROPKEY(g, pid); uint t, req; byte[] b = new byte[8];
        if (!SetupDiGetDevicePropertyW(set, ref d, ref k, out t, b, (uint)b.Length, out req, 0) || t != 0x7) return -1;
        return (int)BitConverter.ToUInt32(b, 0);
    }
    delegate void DevVisit(IntPtr set, ref SP_DEVINFO_DATA d, string id);
    static void Devices(string enumerator, DevVisit visit)
    {
        IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, 0x2 | 0x4);   // DIGCF_PRESENT | DIGCF_ALLCLASSES
        if (set == new IntPtr(-1)) return;
        try
        {
            SP_DEVINFO_DATA d = new SP_DEVINFO_DATA(); d.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref d) && i < 2000; i++)
            {
                StringBuilder sb = new StringBuilder(512); int req;
                string id = SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out req) ? sb.ToString() : "";
                visit(set, ref d, id);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
    static string DevName(IntPtr set, ref SP_DEVINFO_DATA d)
    {
        string n = PropStr(set, ref d, DevGeneral, 14); if (n.Length == 0) n = PropStr(set, ref d, DevGeneral, 2); return n;
    }
    static void Pci(HwSnapshot s)
    {
        Devices("PCI", delegate(IntPtr set, ref SP_DEVINFO_DATA d, string id)
        {
            HwPci p = new HwPci(); p.Id = id; p.Name = DevName(set, ref d); p.Class = PropStr(set, ref d, DevGeneral, 9);
            p.CurSpeed = PropU32(set, ref d, PciProps, 9); p.CurWidth = PropU32(set, ref d, PciProps, 10);
            p.MaxSpeed = PropU32(set, ref d, PciProps, 11); p.MaxWidth = PropU32(set, ref d, PciProps, 12);
            if (p.CurSpeed < 1 || p.CurSpeed > 6) p.CurSpeed = 0; if (p.MaxSpeed < 1 || p.MaxSpeed > 6) p.MaxSpeed = 0;
            if (!HwDecode.ValidWidth(p.CurWidth)) p.CurWidth = 0; if (!HwDecode.ValidWidth(p.MaxWidth)) p.MaxWidth = 0;
            s.Pci.Add(p);
            if (s.Chipset.Length == 0 && id.StartsWith(@"PCI\VEN_8086", StringComparison.OrdinalIgnoreCase) && (p.Name.IndexOf("LPC", StringComparison.OrdinalIgnoreCase) >= 0 || p.Name.IndexOf("eSPI", StringComparison.OrdinalIgnoreCase) >= 0))
                s.Chipset = p.Name;
        });
    }
    static void Usb(HwSnapshot s)
    {
        Dictionary<string, string> wake = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (ManagementObject o in Wmi(@"\\.\root\WMI", "SELECT InstanceName, Enable FROM MSPower_DeviceEnable"))
            {
                string inst = S(o, "InstanceName"); int us = inst.LastIndexOf('_'); if (us > 0) inst = inst.Substring(0, us);
                wake[inst] = S(o, "Enable").Equals("True", StringComparison.OrdinalIgnoreCase) ? "Windows may turn it off" : "always on";
            }
        }
        catch (Exception ex) { s.Errors.Add("usb power: " + ex.Message); }
        Devices("USB", delegate(IntPtr set, ref SP_DEVINFO_DATA d, string id)
        {
            HwUsb u = new HwUsb(); u.Id = id; u.Name = DevName(set, ref d); u.Class = PropStr(set, ref d, DevGeneral, 9);
            string w; u.Wake = wake.TryGetValue(id, out w) ? w : "";
            if (u.Name.Length > 0) s.Usb.Add(u);
        });
    }

    // ---- GPU: DXGI name/VRAM via TraySense's probe, board partner from PCI subsystem, details from NVML
    static void Gpu(HwSnapshot s)
    {
        foreach (HwPci p in s.Pci)
        {
            if (!p.Class.Equals("Display", StringComparison.OrdinalIgnoreCase)) continue;
            int v = p.Id.IndexOf("VEN_", StringComparison.OrdinalIgnoreCase); uint ven = 0;
            if (v >= 0 && p.Id.Length >= v + 8) uint.TryParse(p.Id.Substring(v + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out ven);
            if (ven == 0x1414) continue;
            if (s.GpuName.Length == 0 || ven == 0x10DE)
            {
                s.GpuName = p.Name; s.GpuVendorId = ven;
                int ss = p.Id.IndexOf("SUBSYS_", StringComparison.OrdinalIgnoreCase);
                if (ss >= 0 && p.Id.Length >= ss + 15) s.GpuBoard = HwDecode.BoardVendor(p.Id.Substring(ss + 11, 4));
                if (p.CurWidth > 0) { s.PcieWidthCur = p.CurWidth; s.PcieWidthMax = p.MaxWidth; s.PcieGenCur = p.CurSpeed; s.PcieGenMax = p.MaxSpeed; }
            }
        }
        if (s.GpuVendorId == 0x10DE) HwNvml.Read(s); else s.NvmlNote = s.GpuVendorId == 0 ? "no GPU found" : "not an NVIDIA GPU";
    }

    // ---- storage: Windows storage WMI + NVMe SMART log page
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, byte[] inb, int inSize, byte[] outb, int outSize, out int ret, IntPtr ov);
    static void Storage(HwSnapshot s)
    {
        foreach (ManagementObject o in Wmi(@"\\.\root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName, BusType, Size, FirmwareVersion, HealthStatus FROM MSFT_PhysicalDisk"))
        {
            HwDisk d = new HwDisk(); int.TryParse(S(o, "DeviceId"), out d.Number); d.Name = S(o, "FriendlyName"); d.Firmware = S(o, "FirmwareVersion");
            d.SizeGB = L(o, "Size") / 1e9; int bus = (int)L(o, "BusType"); d.Nvme = bus == 17;
            d.Bus = bus == 17 ? "NVMe" : bus == 11 ? "SATA" : bus == 7 ? "USB" : bus == 8 ? "RAID" : bus == 10 ? "SAS" : "bus " + bus;
            int h = (int)L(o, "HealthStatus"); d.Health = h == 0 ? "Healthy" : h == 1 ? "Warning" : h == 2 ? "Unhealthy" : "Unknown";
            if (d.Nvme) NvmeSmart(d, s.Admin); else d.SmartNote = "SATA/USB SMART isn't read in this version";
            s.Disks.Add(d);
        }
        s.Disks.Sort(delegate(HwDisk a, HwDisk b) { return a.Number.CompareTo(b.Number); });
    }
    static void NvmeSmart(HwDisk d, bool admin)
    {
        byte[] q = new byte[8 + 40 + 512];
        BitConverter.GetBytes(50).CopyTo(q, 0);          // StorageDeviceProtocolSpecificProperty
        BitConverter.GetBytes(0).CopyTo(q, 4);           // PropertyStandardQuery
        BitConverter.GetBytes(3).CopyTo(q, 8);           // ProtocolTypeNvme
        BitConverter.GetBytes(2).CopyTo(q, 12);          // NVMeDataTypeLogPage
        BitConverter.GetBytes(2).CopyTo(q, 16);          // log page 02h: SMART / Health Information
        BitConverter.GetBytes(0).CopyTo(q, 20);          // log page offset (low 32 bits)
        BitConverter.GetBytes(40).CopyTo(q, 24);         // ProtocolDataOffset (from the protocol-specific struct)
        BitConverter.GetBytes(512).CopyTo(q, 28);        // ProtocolDataLength
        foreach (uint access in new uint[] { 0, 0xC0000000 })
        {
            using (Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(@"\\.\PhysicalDrive" + d.Number, access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) continue;
                byte[] o = new byte[q.Length]; int got;
                if (DeviceIoControl(h, 0x002D1400, q, q.Length, o, o.Length, out got, IntPtr.Zero) && got >= 48 + 512)
                {
                    int off = 8 + BitConverter.ToInt32(o, 8 + 16);   // descriptor header + ProtocolDataOffset
                    if (HwDecode.NvmeSmart(o, off, d)) return;
                }
            }
        }
        d.SmartNote = admin ? "the drive or its driver didn't return the NVMe health log" : "needs CuteTool running as administrator";
    }

    // ---- displays: DisplayConfig (name, refresh, HDR, bit depth), EnumDisplaySettings (max refresh), DDC/CI brightness
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] pathArr, ref uint modes, byte[] modeArr, IntPtr topo);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string dev, int mode, byte[] devmode);
    delegate bool MonEnum(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonEnum cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr hMon, byte[] info);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint n);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint n, byte[] arr);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint cur, out uint max);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, byte[] arr);
    static byte[] Packet(uint type, int size, byte[] path, int adapterOff, int idOff)
    {
        byte[] p = new byte[size];
        BitConverter.GetBytes(type).CopyTo(p, 0); BitConverter.GetBytes((uint)size).CopyTo(p, 4);
        Array.Copy(path, adapterOff, p, 8, 8); Array.Copy(path, idOff, p, 16, 4);
        return p;
    }
    static string WStr(byte[] b, int off, int chars) { string x = Encoding.Unicode.GetString(b, off, chars * 2); int z = x.IndexOf('\0'); return z >= 0 ? x.Substring(0, z) : x; }
    static void Displays(HwSnapshot s)
    {
        uint np, nm;
        if (GetDisplayConfigBufferSizes(2, out np, out nm) != 0 || np == 0) return;   // QDC_ONLY_ACTIVE_PATHS
        byte[] paths = new byte[np * 72], modes = new byte[nm * 64];
        if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return;
        for (int i = 0; i < np; i++)
        {
            byte[] path = new byte[72]; Array.Copy(paths, i * 72, path, 0, 72);
            HwDisplay d = new HwDisplay();
            byte[] tn = Packet(2, 420, path, 20, 28);                  // target name
            if (DisplayConfigGetDeviceInfo(tn) == 0) d.Name = WStr(tn, 36, 64);
            int tech = BitConverter.ToInt32(path, 36);
            d.Output = tech == 5 ? "HDMI" : tech == 10 ? "DisplayPort" : tech == 11 ? "DisplayPort (internal)" : tech == 4 ? "DVI" : tech == 0 ? "VGA" : tech == 15 ? "Miracast (wireless)" : tech == 16 ? "Indirect (USB / dock)" : "other";
            uint num = BitConverter.ToUInt32(path, 48), den = BitConverter.ToUInt32(path, 52);
            if (den > 0) d.Hz = (double)num / den;
            byte[] sn = Packet(1, 84, path, 0, 8);                     // source GDI name
            if (DisplayConfigGetDeviceInfo(sn) == 0) d.Gdi = WStr(sn, 20, 32);
            byte[] ac = Packet(9, 32, path, 20, 28);                   // advanced color (HDR)
            if (DisplayConfigGetDeviceInfo(ac) == 0)
            { uint v = BitConverter.ToUInt32(ac, 20); d.HdrSupported = (v & 1) != 0 ? 1 : 0; d.HdrOn = (v & 2) != 0 ? 1 : 0; d.Bpc = (int)BitConverter.ToUInt32(ac, 28); }
            if (d.Gdi.Length > 0)
            {
                byte[] dm = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(dm, 68);
                if (EnumDisplaySettingsW(d.Gdi, -1, dm)) { d.Bpp = BitConverter.ToInt32(dm, 168); d.W = BitConverter.ToInt32(dm, 172); d.H = BitConverter.ToInt32(dm, 176); if (d.Hz == 0) d.Hz = BitConverter.ToInt32(dm, 184); }
                for (int m = 0; m < 2000; m++)
                {
                    byte[] x = new byte[220]; BitConverter.GetBytes((ushort)220).CopyTo(x, 68);
                    if (!EnumDisplaySettingsW(d.Gdi, m, x)) break;
                    if (BitConverter.ToInt32(x, 172) == d.W && BitConverter.ToInt32(x, 176) == d.H) { int hz = BitConverter.ToInt32(x, 184); if (hz > d.MaxHz) d.MaxHz = hz; }
                }
            }
            if (d.Name.Length == 0) d.Name = "Display " + (i + 1);
            s.Displays.Add(d);
        }
        // DDC/CI: one brightness read per monitor (read-only)
        List<IntPtr> mons = new List<IntPtr>();
        MonEnum cb = delegate(IntPtr h, IntPtr dc, IntPtr r, IntPtr data) { mons.Add(h); return true; };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero); GC.KeepAlive(cb);
        foreach (IntPtr hm in mons)
        {
            byte[] mi = new byte[104]; BitConverter.GetBytes(104).CopyTo(mi, 0);
            if (!GetMonitorInfoW(hm, mi)) continue;
            string gdi = WStr(mi, 40, 32);
            HwDisplay d = s.Displays.Find(delegate(HwDisplay x) { return x.Gdi.Equals(gdi, StringComparison.OrdinalIgnoreCase); });
            if (d == null) continue;
            uint n; if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out n) || n == 0 || n > 8) { d.DdcOk = 0; continue; }
            byte[] arr = new byte[n * (IntPtr.Size + 256)];
            if (!GetPhysicalMonitorsFromHMONITOR(hm, n, arr)) { d.DdcOk = 0; continue; }
            try
            {
                IntPtr ph = IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(arr, 0)) : new IntPtr(BitConverter.ToInt32(arr, 0));
                uint cur, max;
                if (GetVCPFeatureAndVCPFeatureReply(ph, 0x10, IntPtr.Zero, out cur, out max) && max > 0) { d.DdcOk = 1; d.Brightness = (int)(cur * 100 / max); } else d.DdcOk = 0;
            }
            finally { DestroyPhysicalMonitors(n, arr); }
        }
    }

    // ---- active power plan, the hardware-related AC values (read-only; the Power plan editor changes them)
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, byte[] buf, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, IntPtr sub, IntPtr setting, ref uint idx);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
    static int PowerVal(IntPtr scheme, string sub, string setting)
    {
        IntPtr a = Marshal.AllocHGlobal(16), b = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.Copy(new Guid(sub).ToByteArray(), 0, a, 16); Marshal.Copy(new Guid(setting).ToByteArray(), 0, b, 16);
            uint v = 0; return PowerReadACValueIndex(IntPtr.Zero, scheme, a, b, ref v) == 0 ? (int)v : -1;
        }
        finally { Marshal.FreeHGlobal(a); Marshal.FreeHGlobal(b); }
    }
    static void Power(HwSnapshot s)
    {
        IntPtr sc;
        if (PowerGetActiveScheme(IntPtr.Zero, out sc) != 0) return;
        try
        {
            byte[] buf = new byte[512]; uint sz = (uint)buf.Length;
            if (PowerReadFriendlyName(IntPtr.Zero, sc, IntPtr.Zero, IntPtr.Zero, buf, ref sz) == 0) s.Plan = WStr(buf, 0, (int)Math.Min(sz / 2, 256));
            const string P = "54533251-82be-4824-96c1-47b60b740d00";
            s.Boost = PowerVal(sc, P, "be337238-0d82-4146-a960-4f3749d470c7");
            s.MinState = PowerVal(sc, P, "893dee8e-2bef-41e0-89c6-b55d0929964c");
            s.MaxState = PowerVal(sc, P, "bc5038f7-23e0-4960-96da-33abaf5935ec");
            s.Epp = PowerVal(sc, P, "36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
            s.Aspm = PowerVal(sc, "501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5");
            s.UsbSuspend = PowerVal(sc, "2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
        }
        finally { LocalFree(sc); }
    }

    // ---- event log: hardware errors, unexpected shutdowns, GPU driver resets (last 30 days)
    static int Count(string xpath, Func<EventRecord, bool> each)
    {
        int n = 0;
        EventLogQuery q = new EventLogQuery("System", PathType.LogName, xpath); q.ReverseDirection = true;
        using (EventLogReader r = new EventLogReader(q))
        {
            for (EventRecord e = r.ReadEvent(); e != null && n < 1000; e = r.ReadEvent())
                using (e) { n++; if (each != null) each(e); }
        }
        return n;
    }
    static void Events(HwSnapshot s)
    {
        const string T = " and TimeCreated[timediff(@SystemTime) <= 2592000000]";
        // Any System-log event at all in 30 days? CuteOS switches logging off, and an empty log must not read as "no errors".
        s.SysEvents = Count("*[System[TimeCreated[timediff(@SystemTime) <= 2592000000]]]", null);
        int mce = 0, pcie = 0, fatal = 0;
        s.Whea = Count("*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger']" + T + "]]", delegate(EventRecord e)
        {
            int id = e.Id; if (id == 19 || id == 47) mce++; else if (id == 17) pcie++; else if (id == 18 || id == 1) fatal++;
            return true;
        });
        s.WheaMce = mce; s.WheaPcie = pcie; s.WheaFatal = fatal;
        s.Kp41 = Count("*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41)" + T + "]]", null);
        s.Tdr = Count("*[System[Provider[@Name='Display'] and (EventID=4101)" + T + "]]", null);
    }
}

// ---------------------------------------------------------------- NVML reads (no set* calls anywhere)
static partial class HwNvml
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string path, IntPtr f, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FHandle(uint i, out IntPtr dev);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FSys(byte[] buf, uint len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FStr(IntPtr dev, byte[] buf, uint len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FU(IntPtr dev, out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FI(IntPtr dev, out int v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FUA(IntPtr dev, int a, out uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FUU(IntPtr dev, out uint a, out uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FII(IntPtr dev, out int a, out int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FL(IntPtr dev, out ulong v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FMem(IntPtr dev, byte[] st);
    static IntPtr lib;
    static T Fn<T>(string n) where T : class { IntPtr p = GetProcAddress(lib, n); return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T; }
    static string Ascii(byte[] b) { int z = Array.IndexOf(b, (byte)0); return Encoding.ASCII.GetString(b, 0, z < 0 ? b.Length : z).Trim(); }
    static bool Load()
    {
        if (lib != IntPtr.Zero) return true;
        lib = LoadLibraryExW(Path.Combine(Environment.SystemDirectory, "nvml.dll"), IntPtr.Zero, 0x100 | 0x800);
        if (lib == IntPtr.Zero)
        {
            try
            {
                string repo = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository");
                string best = null; DateTime t = DateTime.MinValue;
                foreach (string dir in Directory.GetDirectories(repo, "nv*"))
                {
                    string f = Path.Combine(dir, "nvml.dll");
                    if (File.Exists(f) && File.GetLastWriteTimeUtc(f) > t) { best = f; t = File.GetLastWriteTimeUtc(f); }
                }
                if (best != null) lib = LoadLibraryExW(best, IntPtr.Zero, 0x100 | 0x800);
            }
            catch { }
        }
        return lib != IntPtr.Zero;
    }
    public static void Read(HwSnapshot s)
    {
        if (!Load()) { s.NvmlNote = "NVML (part of the NVIDIA driver) wasn't found"; return; }
        FInit init = Fn<FInit>("nvmlInit_v2"); FHandle hnd = Fn<FHandle>("nvmlDeviceGetHandleByIndex_v2");
        if (init == null || hnd == null || init() != 0) { s.NvmlNote = "NVML didn't start"; return; }
        IntPtr dev; if (hnd(0, out dev) != 0) { s.NvmlNote = "NVML found no GPU"; return; }
        s.Nvml = true;
        byte[] b = new byte[96];
        FSys drv = Fn<FSys>("nvmlSystemGetDriverVersion"); if (drv != null && drv(b, (uint)b.Length) == 0) s.GpuDriver = Ascii(b);
        b = new byte[96]; FStr nm = Fn<FStr>("nvmlDeviceGetName"); if (nm != null && nm(dev, b, (uint)b.Length) == 0) s.GpuName = Ascii(b);
        b = new byte[96]; FStr vb = Fn<FStr>("nvmlDeviceGetVbiosVersion"); if (vb != null && vb(dev, b, (uint)b.Length) == 0) s.GpuVbios = Ascii(b);
        byte[] mem = new byte[24];
        FMem mi = Fn<FMem>("nvmlDeviceGetMemoryInfo"); if (mi != null && mi(dev, mem) == 0) s.VramMB = BitConverter.ToUInt64(mem, 0) / 1048576.0;
        mem = new byte[24]; FMem bar = Fn<FMem>("nvmlDeviceGetBAR1MemoryInfo"); if (bar != null && bar(dev, mem) == 0) s.Bar1MB = BitConverter.ToUInt64(mem, 0) / 1048576.0;
        uint u, u2; int i1, i2;
        FU f;
        f = Fn<FU>("nvmlDeviceGetCurrPcieLinkGeneration"); if (f != null && f(dev, out u) == 0) s.PcieGenCur = (int)u;
        f = Fn<FU>("nvmlDeviceGetMaxPcieLinkGeneration"); if (f != null && f(dev, out u) == 0) s.PcieGenMax = (int)u;
        f = Fn<FU>("nvmlDeviceGetCurrPcieLinkWidth"); if (f != null && f(dev, out u) == 0) s.PcieWidthCur = (int)u;
        f = Fn<FU>("nvmlDeviceGetMaxPcieLinkWidth"); if (f != null && f(dev, out u) == 0) s.PcieWidthMax = (int)u;
        f = Fn<FU>("nvmlDeviceGetPowerManagementLimit"); if (f != null && f(dev, out u) == 0) s.PowerW = u / 1000.0;
        f = Fn<FU>("nvmlDeviceGetPowerManagementDefaultLimit"); if (f != null && f(dev, out u) == 0) s.PowerDefW = u / 1000.0;
        FUU c = Fn<FUU>("nvmlDeviceGetPowerManagementLimitConstraints"); if (c != null && c(dev, out u, out u2) == 0) { s.PowerMinW = u / 1000.0; s.PowerMaxW = u2 / 1000.0; }
        f = Fn<FU>("nvmlDeviceGetFanSpeed"); if (f != null && f(dev, out u) == 0) s.FanPct = (int)u;
        FI ps = Fn<FI>("nvmlDeviceGetPerformanceState"); if (ps != null && ps(dev, out i1) == 0) s.PState = i1;
        FUA ua = Fn<FUA>("nvmlDeviceGetTemperature"); if (ua != null && ua(dev, 0, out u) == 0) s.TempC = (int)u;
        ua = Fn<FUA>("nvmlDeviceGetTemperatureThreshold");
        if (ua != null) { if (ua(dev, 1, out u) == 0) s.TempSlowdown = (int)u; if (ua(dev, 0, out u) == 0) s.TempShutdown = (int)u; }
        ua = Fn<FUA>("nvmlDeviceGetMaxClockInfo"); if (ua != null) { if (ua(dev, 0, out u) == 0) s.MaxCoreMHz = (int)u; if (ua(dev, 2, out u) == 0) s.MaxMemMHz = (int)u; }
        ua = Fn<FUA>("nvmlDeviceGetClockInfo"); if (ua != null) { if (ua(dev, 0, out u) == 0) s.CoreMHz = (int)u; if (ua(dev, 2, out u) == 0) s.MemMHz = (int)u; }
        FL th = Fn<FL>("nvmlDeviceGetCurrentClocksEventReasons") ?? Fn<FL>("nvmlDeviceGetCurrentClocksThrottleReasons"); ulong r;
        if (th != null && th(dev, out r) == 0) { s.Throttle = r; s.ThrottleOk = true; }
        FI off = Fn<FI>("nvmlDeviceGetGpcClkVfOffset"); FII rng = Fn<FII>("nvmlDeviceGetGpcClkMinMaxVfOffset");
        if (off != null && rng != null && off(dev, out i1) == 0 && rng(dev, out s.CoreOffMin, out s.CoreOffMax) == 0)
        {
            s.CoreOff = i1; FI mo = Fn<FI>("nvmlDeviceGetMemClkVfOffset"); FII mr = Fn<FII>("nvmlDeviceGetMemClkMinMaxVfOffset");
            if (mo != null && mr != null && mo(dev, out i2) == 0 && mr(dev, out s.MemOffMin, out s.MemOffMax) == 0) { s.MemOff = i2; s.OffsetsOk = true; }
        }
        // nvmlShutdown is intentionally not called: TraySense keeps its own NVML session in this process.
    }
}

// ---------------------------------------------------------------- sections for the UI and the text report
static class HwSections
{
    public static readonly string[] Names = { "Overview", "Health & Fixes", "GPU Tuning", "RAM Tuning", "Device Power", "Network", "BIOS Advisor", "BIOS Settings", "CPU", "Memory", "GPU", "Motherboard", "Sensors", "Storage", "PCIe", "USB", "Displays", "Power & Windows", "History" };
    static string YesNo(int v) { return v < 0 ? "unknown" : v == 1 ? "yes" : "no"; }
    public static List<HwGroup> Build(HwSnapshot s, string name)
    {
        List<HwGroup> o = new List<HwGroup>(); HwGroup g;
        HwSpec spec = HwSpec.Find(s.CpuName);
        switch (name)
        {
            case "Overview":
                g = new HwGroup("This PC"); o.Add(g);
                g.Add("CPU", s.CpuName.Length > 0 ? s.CpuName + " (" + s.PCores + "P + " + s.ECores + "E, " + s.Logical + " threads)" : "?");
                g.Add("Memory", HwText.Gb(s.RamTotalGB) + (s.Dimms.Count > 0 ? " - " + s.Dimms.Count + " module(s)" + (s.Dimms[0].ConfiguredMTs > 0 ? " at " + s.Dimms[0].ConfiguredMTs + " MT/s" : "") : ""));
                g.Add("GPU", (s.GpuName.Length > 0 ? s.GpuName : "none found") + (s.GpuBoard.Length > 0 ? " (" + s.GpuBoard + ")" : "") + (s.VramMB > 0 ? ", " + (s.VramMB / 1024).ToString("0") + " GB" : ""));
                g.Add("Motherboard", (s.BoardMaker + " " + s.BoardModel).Trim() + (s.BoardRev.Length > 0 ? " rev " + s.BoardRev : "") + ", BIOS " + s.BiosVer + (s.BiosDate.Length > 0 ? " (" + s.BiosDate + ")" : ""));
                foreach (HwDisk d in s.Disks) g.Add("Drive " + d.Number, d.Name + " - " + HwText.Gb(d.SizeGB) + " " + d.Bus);
                foreach (HwDisplay d in s.Displays) g.Add("Display", d.Name + " - " + d.W + "x" + d.H + " @ " + d.Hz.ToString("0.##") + " Hz");
                g.Add("Windows", s.OsName + " " + s.OsVersion + " (build " + s.Build + "." + s.Ubr + ")");
                g = new HwGroup("About this page"); o.Add(g);
                g.Add("Mode", "Read-only. The Hub doesn't change any hardware or BIOS setting; fixes are listed for you to apply.");
                g.Add("Scanned", s.Taken.ToString("yyyy-MM-dd HH:mm:ss") + (s.Admin ? " as administrator" : " (not administrator: some readings are missing)"));
                g.Add("CPU registers", s.PawnIo == 1 ? "read through PawnIO (read-only)" : HwText.PioNote(s.PawnIo));
                if (s.Errors.Count > 0) g.Add("Scan problems", string.Join("; ", s.Errors.ToArray()));
                break;
            case "CPU":
                g = new HwGroup("Processor"); o.Add(g);
                g.Add("Name", s.CpuName); g.Add("Vendor", s.CpuVendor);
                g.Add("Family / model / stepping", s.Family + " / 0x" + s.Model.ToString("X") + " / " + s.Stepping + (HwAdvisor.IsRaptorLakeS(s) ? "  (Raptor Lake desktop)" : ""));
                if (s.Microcode != 0) g.Add("Microcode", "0x" + s.Microcode.ToString("X")); else g.Na("Microcode", HwState.Unavailable, "not in the registry");
                g.Add("Cores", s.PCores + " P-cores" + (s.ECores > 0 ? " + " + s.ECores + " E-cores" : "") + ", " + s.Logical + " threads, Hyper-Threading " + (s.Smt ? "on" : "off"));
                g.Add("Cache", "L2 " + (s.L2KB / 1024.0).ToString("0.#") + " MB, L3 " + (s.L3KB / 1024.0).ToString("0.#") + " MB");
                g.Add("Instruction sets", s.Isa);
                if (spec != null) g.Add("Rated turbo", "P-cores " + (spec.PTurbo / 10.0).ToString("0.0") + " GHz, single-core max " + (spec.MaxTurbo / 10.0).ToString("0.0") + " GHz (built-in table)");
                g = new HwGroup("Limits set by the BIOS (CPU registers)"); o.Add(g);
                if (s.PawnIo != 1) g.Na("Registers", HwState.Unavailable, HwText.PioNote(s.PawnIo));
                else
                {
                    if (s.MsrPl) { g.Add("PL1 (long)", s.Pl1W.ToString("0") + " W" + (s.Pl1On ? "" : " (disabled)") + ", tau " + s.TauS.ToString("0.#") + " s"); g.Add("PL2 (short)", s.Pl2W.ToString("0") + " W" + (s.Pl2On ? "" : " (disabled)")); g.Add("Power limit lock", s.PlLocked ? "locked by BIOS" : "unlocked"); }
                    else g.Na("Power limits", HwState.Unavailable, "the PawnIO module refused this register");
                    if (s.MsrIcc) g.Add("ICCMax", s.IccMaxA.ToString("0") + " A" + (s.IccLocked ? " (locked)" : "")); else g.Na("ICCMax", HwState.Unavailable, "register not readable");
                    if (spec != null) g.Add("Intel Default Settings", "PL1 = PL2 = " + spec.Pl1 + " W, ICCMax " + spec.Icc + " A (Performance profile)");
                    if (s.MsrPlatform) g.Add("Base ratio", s.BaseRatio + " (" + (s.BaseRatio / 10.0).ToString("0.0") + " GHz)");
                    if (s.MsrRatios) g.Add("Turbo ratio limits", string.Join(" / ", Array.ConvertAll<int, string>(s.TurboRatios, delegate(int x) { return x.ToString(); })) + "  (per active-core group, fewest cores first)");
                    if (s.TjMax > 0) g.Add("TjMax", s.TjMax + " C");
                    if (s.MsrLimits) { g.Add("Limiting clocks now", HwDecode.LimitText(s.LimitBits, false)); g.Add("Limited since log cleared", HwDecode.LimitText(s.LimitBits, true)); }
                    if (s.MsrTherm) g.Add("Package thermal log", ((s.PkgTherm & 2) != 0 ? "hit thermal limit" : "no thermal limit") + ", " + ((s.PkgTherm & 0x800) != 0 ? "hit power limit" : "no power-limit event") + " (since cleared)");
                }
                g = new HwGroup("Windows processor settings (active plan, AC)"); o.Add(g);
                g.Add("Plan", s.Plan);
                g.Add("Boost mode", s.Boost < 0 ? "unknown" : new string[] { "Disabled", "Enabled", "Aggressive", "Efficient enabled", "Efficient aggressive", "Aggressive at guaranteed", "Efficient aggressive at guaranteed" }[Math.Min(6, s.Boost)]);
                g.Add("Min / max processor state", (s.MinState < 0 ? "?" : s.MinState + "%") + " / " + (s.MaxState < 0 ? "?" : s.MaxState + "%"));
                g.Add("Energy performance preference", s.Epp < 0 ? "unknown" : s.Epp + " (0 = max performance)");
                g.Add("Change these", "Tools > Power plan editor (CuteTool's plan stays in charge)");
                break;
            case "Memory":
                g = new HwGroup("Installed"); o.Add(g);
                g.Add("Total", HwText.Gb(s.RamTotalGB));
                foreach (HwDimm d in s.Dimms)
                    g.Add(d.Locator, d.Maker + " " + d.Part + " - " + d.CapGB.ToString("0") + " GB " + (d.Type == 34 ? "DDR5" : d.Type == 26 ? "DDR4" : "type unknown") +
                          (d.ConfiguredMTs > 0 ? ", running " + d.ConfiguredMTs + " MT/s (module reports " + d.RatedMTs + ")" : ", speed not reported") + (d.VoltMv > 0 ? ", " + (d.VoltMv / 1000.0).ToString("0.00#") + " V" : "") + (d.Rank > 0 ? ", " + d.Rank + "R" : ""));
                g = new HwGroup("Timings and tuning"); o.Add(g);
                g.Na("Active timings", HwState.Unsupported, "need a memory-controller read that CuteTool doesn't do; use the BIOS or a tool like ASRock Timing Configurator / TestMem5 configs");
                g.Na("Change frequency / timings from Windows", HwState.Unsupported, "Firmware-only on this platform (no runtime memory API for Gigabyte boards)");
                g.Add("Stability check", "After any RAM change: run a full memory test, then watch this Hub's WHEA count for a few days");
                break;
            case "GPU":
                g = new HwGroup("Graphics card"); o.Add(g);
                g.Add("Name", s.GpuName.Length > 0 ? s.GpuName : "none found"); if (s.GpuBoard.Length > 0) g.Add("Board partner", s.GpuBoard);
                if (!s.Nvml) { g.Na("Driver details", HwState.Unavailable, s.NvmlNote); break; }
                g.Add("Driver", s.GpuDriver); g.Add("VBIOS", s.GpuVbios);
                g.Add("VRAM", (s.VramMB / 1024).ToString("0.#") + " GB");
                g.Add("Resizable BAR", s.Bar1MB <= 0 ? "unknown" : s.Bar1MB <= 256.5 ? "off (BAR1 " + s.Bar1MB.ToString("0") + " MB)" : "on (BAR1 " + (s.Bar1MB / 1024).ToString("0.#") + " GB)");
                g.Add("PCIe link", "x" + s.PcieWidthCur + " of x" + s.PcieWidthMax + ", " + HwDecode.PcieSpeed(s.PcieGenCur) + " of " + HwDecode.PcieSpeed(s.PcieGenMax) + " (drops at idle)");
                g = new HwGroup("Right now"); o.Add(g);
                g.Add("Temperature", s.TempC < 0 ? "?" : s.TempC + " C" + (s.TempSlowdown > 0 ? " (slows down at " + s.TempSlowdown + " C, shuts down at " + s.TempShutdown + " C)" : ""));
                g.Add("Clocks", s.CoreMHz + " / " + s.MemMHz + " MHz (max " + s.MaxCoreMHz + " / " + s.MaxMemMHz + ")");
                g.Add("Performance state", s.PState < 0 ? "?" : "P" + s.PState);
                g.Add("Fan", s.FanPct < 0 ? "not reported" : s.FanPct + "%");
                g.Add("Clock limiters", s.ThrottleOk ? HwDecode.GpuThrottle(s.Throttle) : "not reported");
                g = new HwGroup("Tuning range (read-only for now)"); o.Add(g);
                g.Add("Power limit", s.PowerW.ToString("0") + " W (default " + s.PowerDefW.ToString("0") + ", range " + s.PowerMinW.ToString("0") + "-" + s.PowerMaxW.ToString("0") + " W)");
                if (s.OffsetsOk) { g.Add("Core clock offset", s.CoreOff + " MHz (driver allows " + s.CoreOffMin + " to " + s.CoreOffMax + ")"); g.Add("Memory clock offset", s.MemOff + " MHz (driver allows " + s.MemOffMin + " to " + s.MemOffMax + ")"); }
                else g.Na("Clock offsets", HwState.Unavailable, "this driver doesn't report them through NVML");
                g.Add("Changing these", "Afterburner for now. Writes through NVML will come later, with automatic rollback.");
                break;
            case "Motherboard":
                g = new HwGroup("Board"); o.Add(g);
                g.Add("Maker", s.BoardMaker); g.Add("Model", s.BoardModel); g.Add("Revision", s.BoardRev.Length > 0 ? s.BoardRev : "not reported");
                g.Add("BIOS", s.BiosVer + (s.BiosDate.Length > 0 ? " (" + s.BiosDate + ")" : ""));
                if (s.Chipset.Length > 0) g.Add("Chipset", s.Chipset);
                g = new HwGroup("Sensors and fans"); o.Add(g);
                g.Na("Fan speeds / VRM temperature", HwState.Unsupported, "need a Super I/O reader CuteTool doesn't ship yet; fan curves stay in the BIOS (Smart Fan)");
                break;
            case "Storage":
                foreach (HwDisk d in s.Disks)
                {
                    g = new HwGroup("Drive " + d.Number + " - " + d.Name); o.Add(g);
                    g.Add("Type", d.Bus + ", " + HwText.Gb(d.SizeGB) + ", firmware " + d.Firmware); g.Add("Windows health", d.Health);
                    if (!d.SmartOk) { g.Na("Health log", HwState.Unavailable, d.SmartNote); continue; }
                    g.Add("Temperature", d.TempC + " C" + (d.WarnTempMin > 0 || d.CritTempMin > 0 ? " (" + d.WarnTempMin + " min above warning, " + d.CritTempMin + " min above critical, lifetime)" : ""));
                    g.Add("Wear", d.UsedPct + "% of rated endurance used, spare " + d.SparePct + "% (threshold " + d.SpareThresh + "%)");
                    g.Add("Written", d.TBWritten.ToString("0.0") + " TB"); g.Add("Powered on", d.PowerOnHours + " h, " + d.PowerCycles + " power cycles");
                    g.Add("Unsafe shutdowns", d.UnsafeShutdowns.ToString()); g.Add("Media errors", d.MediaErrors.ToString());
                    g.Add("Critical warning", d.CritWarn == 0 ? "none" : "0x" + d.CritWarn.ToString("X2"));
                }
                if (s.Disks.Count == 0) { g = new HwGroup("Drives"); g.Na("Drives", HwState.Unavailable, "Windows storage WMI returned nothing"); o.Add(g); }
                break;
            case "PCIe":
                g = new HwGroup("PCI Express links"); o.Add(g);
                foreach (HwPci p in s.Pci)
                {
                    if (p.MaxWidth == 0 && p.CurWidth == 0) continue;
                    string v = "x" + p.CurWidth + " of x" + p.MaxWidth + ", " + HwDecode.PcieSpeed(p.CurSpeed) + " of " + HwDecode.PcieSpeed(p.MaxSpeed);
                    if (p.CurWidth > 0 && p.CurWidth < p.MaxWidth) v += "  <- narrower than the device supports";
                    g.Add(p.Name.Length > 0 ? p.Name : p.Id, v);
                }
                if (g.Fields.Count == 0) g.Na("Links", HwState.Unavailable, "Windows didn't report PCIe link properties");
                g = new HwGroup("Link power management"); o.Add(g);
                g.Add("PCIe ASPM (active plan)", s.Aspm < 0 ? "unknown" : s.Aspm == 0 ? "Off" : s.Aspm == 1 ? "Moderate" : "Maximum savings");
                g.Add("Lane split / PCIe generation", "Firmware-only (BIOS). Windows can't change them.");
                break;
            case "USB":
                g = new HwGroup("USB power"); o.Add(g);
                g.Add("USB selective suspend (active plan)", s.UsbSuspend < 0 ? "unknown" : s.UsbSuspend == 0 ? "Disabled" : "Enabled");
                g = new HwGroup("Connected USB devices"); o.Add(g);
                HashSet<string> seen = new HashSet<string>();
                foreach (HwUsb u in s.Usb)
                {
                    string key = u.Name + "|" + u.Class; if (!seen.Add(key) && u.Wake.Length == 0) continue;
                    int vid = u.Id.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
                    g.Add(u.Name, (u.Class.Length > 0 ? u.Class : "device") + (vid >= 0 && u.Id.Length >= vid + 17 ? ", " + u.Id.Substring(vid, 17) : "") + (u.Wake.Length > 0 ? ", " + u.Wake : ""));
                }
                if (g.Fields.Count == 0) g.Na("Devices", HwState.Unavailable, "no USB devices reported");
                break;
            case "Displays":
                foreach (HwDisplay d in s.Displays)
                {
                    g = new HwGroup(d.Name); o.Add(g);
                    g.Add("Mode", d.W + "x" + d.H + " @ " + d.Hz.ToString("0.###") + " Hz" + (d.MaxHz > 0 ? " (max " + d.MaxHz + " Hz at this resolution)" : ""));
                    g.Add("Connection", d.Output);
                    g.Add("Color", (d.Bpc > 0 ? d.Bpc + "-bit per channel" : d.Bpp + "-bit desktop") + ", HDR supported " + YesNo(d.HdrSupported) + ", HDR on " + YesNo(d.HdrOn));
                    g.Add("DDC/CI", d.DdcOk == 1 ? "works (brightness " + d.Brightness + "%)" : d.DdcOk == 0 ? "not responding (off in the monitor's menu, or not supported)" : "unknown");
                }
                if (s.Displays.Count == 0) { g = new HwGroup("Displays"); g.Na("Displays", HwState.Unavailable, "no active display paths"); o.Add(g); }
                break;
            case "Power & Windows":
                g = new HwGroup("Windows"); o.Add(g);
                g.Add("Version", s.OsName + " " + s.OsVersion + ", build " + s.Build + "." + s.Ubr + " (" + s.Edition + ")");
                g.Add("Virtualization-based security", YesNo(s.Vbs)); g.Add("Memory integrity (HVCI)", YesNo(s.Hvci));
                g.Add("Running as administrator", s.Admin ? "yes" : "no");
                g = new HwGroup("Active power plan"); o.Add(g);
                g.Add("Plan", s.Plan); g.Add("PCIe ASPM", s.Aspm < 0 ? "unknown" : s.Aspm == 0 ? "Off" : s.Aspm == 1 ? "Moderate" : "Maximum");
                g.Add("USB selective suspend", s.UsbSuspend < 0 ? "unknown" : s.UsbSuspend == 0 ? "Disabled" : "Enabled");
                g = new HwGroup("Stability, last 30 days"); o.Add(g);
                g.Add("Hardware errors (WHEA)", s.Whea < 0 ? "unknown" : s.Whea + (s.Whea > 0 ? " (" + s.WheaMce + " machine check, " + s.WheaPcie + " PCIe, " + s.WheaFatal + " fatal)" : ""));
                g.Add("Unexpected shutdowns", s.Kp41 < 0 ? "unknown" : s.Kp41.ToString());
                g.Add("GPU driver resets", s.Tdr < 0 ? "unknown" : s.Tdr.ToString());
                break;
        }
        return o;
    }
    public static string Report(HwSnapshot s)
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("CuteTool Hardware report - " + s.Taken.ToString("yyyy-MM-dd HH:mm"));
        List<HwFinding> fs = HwAdvisor.Analyze(s);
        sb.AppendLine(); sb.AppendLine("== Health & fixes");
        foreach (HwFinding f in fs) { sb.AppendLine("[" + HwText.Sev(f.Sev) + "] " + f.Area + ": " + f.Title); if (f.Detail.Length > 0) sb.AppendLine("    " + f.Detail); if (f.Fix.Length > 0) sb.AppendLine("    Fix: " + f.Fix); if (f.Where.Length > 0) sb.AppendLine("    Where: " + f.Where); }
        foreach (string n in Names)
        {
            if (n == "Health & Fixes" || n == "BIOS Advisor") continue;
            foreach (HwGroup g in Build(s, n)) { sb.AppendLine(); sb.AppendLine("== " + n + " / " + g.Title); foreach (HwField f in g.Fields) sb.AppendLine("  " + f.Name + ": " + f.Value); }
        }
        return sb.ToString();
    }
}

// ---------------------------------------------------------------- the window
partial class HardwareForm : PWindow
{
    static HardwareForm open;
    static HwSnapshot last;
    public static void Open()
    {
        if (open != null && !open.IsDisposed) { open.WindowState = FormWindowState.Normal; open.Activate(); return; }
        open = new HardwareForm(); open.Show();
    }
    static readonly Color CGood = Color.FromArgb(150, 205, 170), CWarn = Color.FromArgb(232, 192, 122), CBad = Color.FromArgb(236, 122, 146);
    static Color SevColor(HwSev s) { return s == HwSev.Good ? CGood : s == HwSev.Warn ? CWarn : s == HwSev.Bad ? CBad : Theme.Accent; }

    readonly FormScrollPanel body; readonly Label status; readonly List<HwNavItem> nav = new List<HwNavItem>();
    string current = "Overview"; volatile bool scanning; HwSnapshot snap; List<HwFinding> findings = new List<HwFinding>();

    static readonly string[][] Groups = {
        new string[] { "START", "Overview", "Health & Fixes" },
        new string[] { "TUNE", "GPU Tuning", "RAM Tuning", "Device Power", "Network" },
        new string[] { "BIOS", "BIOS Advisor", "BIOS Settings" },
        new string[] { "HARDWARE", "CPU", "Memory", "GPU", "Motherboard", "Sensors", "Storage", "PCIe", "USB", "Displays", "Power & Windows" },
        new string[] { "LOG", "History" } };
    public HardwareForm() : base("Hardware", "Check, fix and tune this PC's hardware. Every change is recorded, verified and can be undone.", 1160, 840, true)
    {
        int y = 82;
        foreach (string[] grp in Groups)
        {
            Label h = Ui.Text(this, grp[0], 30, y, Theme.Muted, 7.5f, true); y += 20;
            for (int i = 1; i < grp.Length; i++)
            {
                string name = grp[i];
                HwNavItem b = new HwNavItem(); b.Text = name; b.Location = new Point(18, y); b.Size = new Size(196, 27);
                b.Click += delegate { ShowSection(name); }; Controls.Add(b); nav.Add(b); y += 28;
            }
            y += 6;
        }
        Ui.Button(this, "Rescan", 18, 756, 94, 32, true, delegate { Scan(); });
        Ui.Button(this, "Copy report", 118, 756, 96, 32, false, delegate { if (snap != null) try { Clipboard.SetText(HwSections.Report(snap)); status.Text = "Report copied to the clipboard."; } catch { } });
        status = Ui.Wrap(this, "", 18, 794, 196, 40, Theme.Muted, 8f);
        body = new FormScrollPanel(); body.Location = new Point(232, 82); body.Size = new Size(910, 746); body.BackColor = Theme.Bg; Controls.Add(body);
        Finish();
        FormClosed += delegate { open = null; };
        body.SizeChanged += delegate { if (IsHandleCreated && nav.Count > 0 && Math.Abs(body.Width - drawnW) > 8) Post(delegate { if (Math.Abs(body.Width - drawnW) > 8) ShowSection(current); }); };   // a narrower window: lay the cards out again
        Shown += delegate { if (last != null && (DateTime.Now - last.Taken).TotalMinutes < 10) { snap = last; findings = HwAdvisor.Analyze(snap); ShowSection(current); status.Text = "Scanned " + snap.Taken.ToString("HH:mm") + ". Rescan for fresh values."; } else Scan(); };
    }

    void Scan()
    {
        if (scanning) return;
        scanning = true; status.Text = "Scanning...";
        Thread t = new Thread(delegate()
        {
            HwSnapshot s = null;
            try { s = HwDiscovery.Run(delegate(string part) { Post(delegate { status.Text = "Scanning " + part + "..."; }); }); }
            catch (Exception ex) { Log.W("hardware hub: scan failed: " + ex.Message); }
            Post(delegate
            {
                scanning = false;
                if (s == null) { status.Text = "Scan failed - see the CuteTool log."; return; }
                snap = s; last = s; findings = HwAdvisor.Analyze(s);
                int bad = 0, warn = 0; foreach (HwFinding f in findings) { if (f.Sev == HwSev.Bad) bad++; else if (f.Sev == HwSev.Warn) warn++; }
                status.Text = "Scanned " + s.Taken.ToString("HH:mm") + ". " + (bad + warn == 0 ? "Nothing to fix." : (bad > 0 ? bad + " to fix, " : "") + warn + " to check.");
                ShowSection(current);
            });
        });
        t.IsBackground = true; t.Name = "Hardware scan"; t.Priority = ThreadPriority.BelowNormal; t.Start();
    }
    // CI: render every section from a given snapshot without showing the window
    public void TestRender(HwSnapshot s) { snap = s; findings = HwAdvisor.Analyze(s); foreach (string n in HwSections.Names) ShowSection(n); }
    void Post(MethodInvoker a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { } }

    int drawnW;
    void ShowSection(string name)
    {
        current = name;
        int bad = 0, warn = 0; foreach (HwFinding f0 in findings) { if (f0.Sev == HwSev.Bad) bad++; else if (f0.Sev == HwSev.Warn) warn++; }
        foreach (HwNavItem b in nav)
        {
            b.Selected = b.Text == name;
            if (b.Text == "Health & Fixes") { b.Count = bad + warn > 0 ? (bad + warn).ToString() : ""; b.Badge = bad > 0 ? CBad : warn > 0 ? CWarn : Color.Empty; }
            if (b.Text == "RAM Tuning") { HwRamPlan rp = HwRamPlan.Load(); b.Badge = rp.Active ? Theme.Accent2 : Color.Empty; b.Count = ""; }
            if (b.Text == "GPU Tuning") { HwStore gs = HwStore.Load(); b.Badge = gs.Applied ? (gs.State == "testing" ? CWarn : CGood) : Color.Empty; }
            b.Invalidate();
        }
        body.SuspendLayout();
        while (body.Controls.Count > 0) { Control c = body.Controls[0]; body.Controls.RemoveAt(0); c.Dispose(); }
        body.AutoScrollPosition = new Point(0, 0);
        float k = Dpi; int W = Math.Max((int)(440 * k), Math.Min((int)(890 * k), body.Width - (int)(16 * k))), y = 0; drawnW = body.Width;
        y = Header(name, y, W, k);
        if (snap == null) { Ui.Wrap(body, "Scanning your hardware - this takes a few seconds.", 0, y, W, (int)(40 * k), Theme.Muted, 9.5f); body.ResumeLayout(); return; }
        if (name == "Health & Fixes" || name == "BIOS Advisor")
        {
            List<HwFinding> list = name == "BIOS Advisor" ? HwAdvisor.Bios(findings) : Sorted(findings);
            if (name == "BIOS Advisor") y = Intro(body, "Changes only the BIOS can make, in the order to do them. XMP and Resizable BAR can be applied from here (BIOS settings); the rest is done in the BIOS menu. After restarting, press Rescan to check.", y, W, k);
            foreach (HwFinding f in list) y = FindingCard(f, y, W, k);
        }
        else if (!Custom(name, ref y, W, k))
        {
            if (name == "Overview") { y = Tiles(y, W, k); y = Summary(y, W, k); y = OptimizeCard(y, W, k); }
            else foreach (HwGroup g in HwSections.Build(snap, name)) y = GroupCard(g, y, W, k);
        }
        Panel pad = new Panel(); pad.Location = new Point(0, y); pad.Size = new Size(10, (int)(12 * k)); pad.BackColor = Theme.Bg; body.Controls.Add(pad);
        NoMnemonics(body);   // hardware IDs and names contain '&' (VID_046D&PID_...), which labels would otherwise eat
        body.ResumeLayout(); body.Invalidate(true);
    }
    static readonly Dictionary<string, string> About = new Dictionary<string, string> {
        { "Overview", "Your PC at a glance, what needs attention, and one-click optimizations." }, { "Health & Fixes", "Everything the Hub checked, worst first." },
        { "GPU Tuning", "Power limit and clock offsets. New settings are tested while you play and undone automatically if they cause a problem." },
        { "RAM Tuning", "The timings your RAM really runs, its temperature, a benchmark, a stress test, and the auto-tuner." },
        { "Device Power", "Keep Windows from powering down your mouse, keyboard and receiver." }, { "Network", "Link, cable errors, adapter settings and latency." },
        { "BIOS Advisor", "Fixes only the BIOS can make, in order." }, { "BIOS Settings", "Every BIOS setting read through SCEWIN, and the safe one-click fixes." },
        { "History", "Every change the Hub made, newest first." } };
    int Header(string name, int y, int W, float k)
    {
        Ui.Text(body, name, 0, y, Theme.Text, 15f, true).UseMnemonic = false;
        string a; if (!About.TryGetValue(name, out a)) a = "What Windows and the hardware report.";
        Ui.Wrap(body, a, (int)(2 * k), y + (int)(32 * k), W, (int)(22 * k), Theme.Muted, 9f);
        return y + (int)(64 * k);
    }
    static void NoMnemonics(Control c) { foreach (Control x in c.Controls) { Label l = x as Label; if (l != null) l.UseMnemonic = false; NoMnemonics(x); } }
    static List<HwFinding> Sorted(List<HwFinding> f)
    {
        List<HwFinding> o = new List<HwFinding>(f);
        int[] rank = { 3, 2, 1, 0 };   // Good, Info, Warn, Bad -> Bad first
        o.Sort(delegate(HwFinding a, HwFinding b) { int r = rank[(int)a.Sev].CompareTo(rank[(int)b.Sev]); return r != 0 ? r : f.IndexOf(a).CompareTo(f.IndexOf(b)); });
        return o;
    }
    int Intro(Control p, string text, int y, int W, float k)
    {
        int h = TextRenderer.MeasureText(text, Ui.Reg(9f), new Size(W, 0), TextFormatFlags.WordBreak).Height + (int)(8 * k);
        Ui.Wrap(p, text, 0, y, W, h, Theme.Muted, 9f); return y + h + (int)(8 * k);
    }
    int Tiles(int y, int W, float k)
    {
        HwSnapshot s = snap; int gap = (int)(12 * k), tw = (W - 2 * gap) / 3, th = (int)(108 * k);
        string ram = HwText.Gb(s.RamTotalGB) + (s.Dimms.Count > 0 ? " " + (s.Dimms[0].Type == 34 ? "DDR5" : "DDR4") : "");
        string[][] t = {
            new string[] { "CPU", s.CpuName.Replace("Intel(R) Core(TM) ", "").Replace("(R)", "").Replace("(TM)", ""), s.PCores + "P + " + s.ECores + "E, " + s.Logical + " threads", s.Microcode != 0 ? "microcode 0x" + s.Microcode.ToString("X") : "" },
            new string[] { "GPU", s.GpuName.Replace("NVIDIA GeForce ", ""), (s.GpuBoard.Length > 0 ? s.GpuBoard + ", " : "") + (s.VramMB > 0 ? (s.VramMB / 1024).ToString("0") + " GB" : ""), s.GpuDriver.Length > 0 ? "driver " + s.GpuDriver : "" },
            new string[] { "Memory", ram, s.Dimms.Count > 0 && s.Dimms[0].ConfiguredMTs > 0 ? s.Dimms.Count + " x " + s.Dimms[0].CapGB.ToString("0") + " GB at " + s.Dimms[0].ConfiguredMTs + " MT/s" : s.Dimms.Count + " module(s)", s.Dimms.Count > 0 ? s.Dimms[0].Part : "" },
            new string[] { "Motherboard", s.BoardModel, s.BoardMaker.Replace(" Technology Co., Ltd.", ""), "BIOS " + s.BiosVer },
            new string[] { "Storage", s.Disks.Count > 0 ? s.Disks[0].Name : "-", s.Disks.Count > 0 ? HwText.Gb(s.Disks[0].SizeGB) + " " + s.Disks[0].Bus + (s.Disks[0].SmartOk ? ", " + s.Disks[0].UsedPct + "% worn" : "") : "", s.Disks.Count > 1 ? "+" + (s.Disks.Count - 1) + " more" : "" },
            new string[] { "Display", s.Displays.Count > 0 ? s.Displays[0].Name : "-", s.Displays.Count > 0 ? s.Displays[0].W + "x" + s.Displays[0].H + " @ " + s.Displays[0].Hz.ToString("0") + " Hz" : "", s.OsName + " " + s.OsVersion } };
        for (int i = 0; i < t.Length; i++)
        {
            PCard c = new PCard(body, t[i][0], (i % 3) * (tw + gap), y + (i / 3) * (th + gap), tw, th);
            Label big = new Label(); big.Text = t[i][1]; big.Font = Ui.Semi(10.5f); big.ForeColor = Theme.Text; big.BackColor = Color.Transparent; big.AutoEllipsis = true;
            big.Location = new Point((int)(16 * k), (int)(38 * k)); big.Size = new Size(tw - (int)(28 * k), (int)(24 * k)); c.Controls.Add(big);
            for (int j = 2; j < 4; j++)
            {
                Label l = new Label(); l.Text = t[i][j]; l.Font = Ui.Reg(8.5f); l.ForeColor = Theme.Muted; l.BackColor = Color.Transparent; l.AutoEllipsis = true;
                l.Location = new Point((int)(16 * k), (int)((62 + (j - 2) * 18) * k)); l.Size = new Size(tw - (int)(28 * k), (int)(18 * k)); c.Controls.Add(l);
            }
        }
        return y + 2 * (th + gap);
    }
    // CI: render every section to PNG (the window is shown off to the side, then closed)
    public void Shots(HwSnapshot s, string dir)
    {
        Directory.CreateDirectory(dir); last = s; snap = s; findings = HwAdvisor.Analyze(s);
        StartPosition = FormStartPosition.Manual; Location = new Point(0, 0); Show(); Application.DoEvents();
        int i = 0;
        foreach (string n in HwSections.Names)
        {
            ShowSection(n); Application.DoEvents(); Thread.Sleep(50); Application.DoEvents();
            using (Bitmap b = new Bitmap(Width, Height)) { DrawToBitmap(b, new Rectangle(0, 0, Width, Height)); b.Save(Path.Combine(dir, "hub-" + (i++).ToString("00") + "-" + n.Replace(" ", "").Replace("&", "") + ".png")); }
        }
        Close();
    }
    int Summary(int y, int W, float k)
    {
        int bad = 0, warn = 0, good = 0;
        foreach (HwFinding f in findings) { if (f.Sev == HwSev.Bad) bad++; else if (f.Sev == HwSev.Warn) warn++; else if (f.Sev == HwSev.Good) good++; }
        PCard c = new PCard(body, "Health", 0, y, W, (int)(96 * k));
        string[] t = { bad.ToString(), warn.ToString(), good.ToString() }; string[] l = { "to fix", "to check", "look good" }; Color[] col = { CBad, CWarn, CGood };
        bool thin = W < 700 * k; int bw = thin ? 84 : 180; float step = Math.Min(150f, (W / k - 32 - bw) / 3f);
        for (int i = 0; i < 3; i++)
        {
            Label n = Ui.Text(c, t[i], (int)((16 + i * step) * k), (int)(40 * k), col[i], 18f, true);
            Ui.Text(c, l[i], (int)((16 + i * step) * k + n.PreferredWidth + 6 * k), (int)(52 * k), Theme.Muted, 9f, false);
        }
        Ui.Button(c, thin ? "Show" : "Open Health & Fixes", W - (int)((bw + 16) * k), (int)(44 * k), (int)(bw * k), (int)(36 * k), bad + warn > 0, delegate { ShowSection("Health & Fixes"); });
        return y + c.Height + (int)(12 * k);
    }
    int GroupCard(HwGroup g, int y, int W, float k)
    {
        PCard c = new PCard(body, g.Title, 0, y, W, 10);
        int ry = (int)(42 * k), nameW = (int)(230 * k), valW = W - nameW - (int)(40 * k);
        Font vf = Ui.Reg(9f);
        foreach (HwField f in g.Fields)
        {
            int h = Math.Max((int)(20 * k), TextRenderer.MeasureText(f.Value.Length > 0 ? f.Value : " ", vf, new Size(valW, 0), TextFormatFlags.WordBreak).Height);
            Ui.Wrap(c, f.Name, (int)(16 * k), ry, nameW - (int)(8 * k), h, Theme.Muted, 9f);
            Ui.Wrap(c, f.Value, (int)(16 * k) + nameW, ry, valW, h, f.State == HwState.Ok ? Theme.Text : f.State == HwState.Error ? CBad : Theme.Muted, 9f);
            ry += h + (int)(6 * k);
        }
        c.Height = ry + (int)(10 * k);
        return y + c.Height + (int)(12 * k);
    }
    int FindingCard(HwFinding f, int y, int W, float k)
    {
        PCard c = new PCard(body, f.Area + "  -  " + HwText.Sev(f.Sev), 0, y, W, 10);
        int x = (int)(16 * k), w = W - (int)(32 * k), ry = (int)(40 * k);
        Panel dot = new Panel(); dot.BackColor = SevColor(f.Sev); dot.Location = new Point(x, ry + (int)(5 * k)); dot.Size = new Size((int)(8 * k), (int)(8 * k)); c.Controls.Add(dot);
        int th = TextRenderer.MeasureText(f.Title, Ui.Semi(10f), new Size(w - (int)(16 * k), 0), TextFormatFlags.WordBreak).Height;
        Label t = new Label(); t.Text = f.Title; t.Font = Ui.Semi(10f); t.ForeColor = Theme.Text; t.BackColor = Color.Transparent; t.AutoSize = false;
        t.Location = new Point(x + (int)(16 * k), ry); t.Size = new Size(w - (int)(16 * k), th); c.Controls.Add(t);
        ry += th + (int)(4 * k);
        string[] parts = { f.Detail, f.Fix.Length > 0 ? "Fix: " + f.Fix : "", f.Where.Length > 0 ? "Where: " + f.Where : "" };
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            int h = TextRenderer.MeasureText(parts[i], Ui.Reg(9f), new Size(w, 0), TextFormatFlags.WordBreak).Height + (int)(2 * k);
            Ui.Wrap(c, parts[i], x, ry, w, h, i == 0 ? Theme.Muted : Theme.Accent2, 9f); ry += h + (int)(4 * k);
        }
        if (f.BiosFix.Length > 0 && HwBios.Exe().Length > 0)
        {
            string key = f.BiosFix;
            Ui.Button(c, "Fix it in the BIOS from here", x, ry + (int)(2 * k), (int)(230 * k), (int)(32 * k), false, delegate { BiosFix(key); });
            ry += (int)(42 * k);
        }
        c.Height = ry + (int)(10 * k);
        return y + c.Height + (int)(10 * k);
    }
}
