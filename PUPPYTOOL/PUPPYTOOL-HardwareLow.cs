// PUPPYTOOL-HardwareLow.cs - Hardware Hub, part 3 (C# 5): memory timings (PawnIO IntelMCHBAR), motherboard sensors
// (PawnIO LpcIO, ITE Super I/O) and the network adapter page. Everything here only READS hardware, except
// "Re-apply CuteOS network settings", which runs CuteOS's own network script.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// ---------------------------------------------------------------- one PawnIO session per module (module is unloaded on Dispose)
class HwPawn : IDisposable
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, byte[] inb, int inSize, byte[] outb, int outSize, out int ret, IntPtr ov);
    Microsoft.Win32.SafeHandles.SafeFileHandle h;
    public string Error = "";
    public static string Sha(byte[] b) { using (System.Security.Cryptography.SHA256 s = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(s.ComputeHash(b)).Replace("-", "").ToLowerInvariant(); }
    // sha = null: no pin (downloaded module - PawnIO itself refuses anything not signed by its author)
    public HwPawn(string file, string sha)
    {
        if (!File.Exists(file)) { Error = "module file missing: " + Path.GetFileName(file); return; }
        byte[] blob = File.ReadAllBytes(file);
        if (sha != null && Sha(blob) != sha) { Error = Path.GetFileName(file) + " doesn't match its known checksum - reinstall CuteTool"; return; }
        h = CreateFile(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); Error = e == 5 ? "PawnIO needs CuteTool running as administrator" : "PawnIO isn't installed (System Monitor installs it when CPU temperature is on)"; h.Dispose(); h = null; return; }
        int got;
        if (!DeviceIoControl(h, 0xA1B22084, blob, blob.Length, null, 0, out got, IntPtr.Zero))
        { Error = "PawnIO refused the module (error " + Marshal.GetLastWin32Error() + ") - PawnIO may be too old for it; updating PawnIO usually fixes this"; h.Dispose(); h = null; }
    }
    public bool Ok { get { return h != null; } }
    public bool Exec(string fn, ulong[] args, int outN, out ulong[] result)
    {
        result = new ulong[outN];
        if (h == null) return false;
        byte[] b = new byte[32 + 8 * args.Length]; byte[] nm = Encoding.ASCII.GetBytes(fn); Array.Copy(nm, b, Math.Min(31, nm.Length));
        for (int i = 0; i < args.Length; i++) BitConverter.GetBytes(args[i]).CopyTo(b, 32 + 8 * i);
        byte[] o = new byte[Math.Max(8, 8 * outN)]; int got;
        if (!DeviceIoControl(h, 0xA1B22104, b, b.Length, o, o.Length, out got, IntPtr.Zero) || got < 8 * outN) return false;
        for (int i = 0; i < outN; i++) result[i] = BitConverter.ToUInt64(o, 8 * i);
        return true;
    }
    public bool Exec1(string fn, ulong arg, out ulong v) { ulong[] r; bool ok = Exec(fn, new ulong[] { arg }, 1, out r); v = r[0]; return ok; }
    public void Dispose() { if (h != null) { h.Dispose(); h = null; } }
}

// ---------------------------------------------------------------- RAM: active timings from the memory controller (read-only)
class HwMemChannel { public int Mc, Ch; public int tCL, tCWL, tRCD, tRP, tRAS, tRFC, tREFI, tWRPRE, tRDPRE, RdRdSg, RdRdDg, RdRdDr, RdRdDd; public int Gear; public bool Sane; }
static class HwMemTimings
{
    public static readonly string ModFile = Path.Combine(Config.Root, @"pawnio\IntelMCHBAR.bin");
    public static string Note = "";
    // downloads the signed module from the official PawnIO.Modules release (only when the user asks)
    public static string Download()
    {
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            string json;
            using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "CuteTool"; json = wc.DownloadString("https://api.github.com/repos/namazso/PawnIO.Modules/releases"); }
            object[] rels = new JavaScriptSerializer().DeserializeObject(json) as object[];
            if (rels == null) return "couldn't read the PawnIO.Modules release list";
            foreach (object ro in rels)
            {
                Dictionary<string, object> r = ro as Dictionary<string, object>; if (r == null) continue;
                object[] assets = r.ContainsKey("assets") ? r["assets"] as object[] : null; if (assets == null) continue;
                foreach (object ao in assets)
                {
                    Dictionary<string, object> a = ao as Dictionary<string, object>; if (a == null) continue;
                    string url = Convert.ToString(a["browser_download_url"]);
                    if (!url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !url.EndsWith("IntelMCHBAR.bin", StringComparison.OrdinalIgnoreCase)) continue;
                    byte[] data; using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "CuteTool"; data = wc.DownloadData(url); }
                    byte[] mod = null;
                    if (url.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) mod = data;
                    else
                        using (ZipArchive z = new ZipArchive(new MemoryStream(data)))
                            foreach (ZipArchiveEntry e in z.Entries)
                                if (e.Name.Equals("IntelMCHBAR.bin", StringComparison.OrdinalIgnoreCase)) { using (MemoryStream ms = new MemoryStream()) { using (Stream s = e.Open()) s.CopyTo(ms); mod = ms.ToArray(); } break; }
                    if (mod == null) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(ModFile));
                    File.WriteAllBytes(ModFile, mod);
                    Log.W("hardware hub: IntelMCHBAR.bin from PawnIO.Modules " + Convert.ToString(r["tag_name"]) + ", SHA-256 " + HwPawn.Sha(mod));
                    return "";
                }
                break;   // only the newest release that has assets
            }
            return "the newest PawnIO.Modules release doesn't include IntelMCHBAR yet (it's in the source, not in a signed release). Try again after its next release.";
        }
        catch (Exception ex) { return "download failed: " + ex.Message; }
    }
    static int F(ulong v, int hi, int lo) { return (int)((v >> lo) & ((1UL << (hi - lo + 1)) - 1)); }
    // register layout: 12th/13th gen datasheet vol. 2 (TC_PRE E000, TC_RDRD E00C, TC_ODT E070, SC_GS_CFG E088, TC_RFTP E43C)
    public static List<HwMemChannel> Decode(Func<int, ulong> rd)
    {
        List<HwMemChannel> o = new List<HwMemChannel>();
        for (int mc = 0; mc < 2; mc++)
            for (int ch = 0; ch < 2; ch++)
            {
                int b = 0xE000 + 0x10000 * mc + 0x800 * ch;
                ulong pre = rd(b), rdrd = rd(b + 0x8) >> 32, odt = rd(b + 0x70), gs = rd(b + 0x88), rftp = rd(b + 0x438) >> 32;
                if (pre == 0 || pre == 0xFFFFFFFFFFFFFFFFUL) continue;
                HwMemChannel c = new HwMemChannel(); c.Mc = mc; c.Ch = ch;
                c.tRP = F(pre, 7, 0); c.tRDPRE = F(pre, 19, 13); c.tWRPRE = F(pre, 41, 32); c.tRAS = F(pre, 50, 42); c.tRCD = F(pre, 58, 51);
                c.RdRdSg = F(rdrd, 6, 0); c.RdRdDg = F(rdrd, 14, 8); c.RdRdDr = F(rdrd, 23, 16); c.RdRdDd = F(rdrd, 31, 24);
                c.tCL = F(odt, 22, 16); c.tCWL = F(odt, 31, 24);
                c.Gear = ((gs >> 15) & 1) != 0 ? 4 : ((gs >> 31) & 1) != 0 ? 2 : 1;
                c.tREFI = F(rftp, 17, 0); c.tRFC = F(rftp, 30, 18);
                c.Sane = c.tCL >= 8 && c.tCL <= 90 && c.tRCD >= 8 && c.tRCD <= 150 && c.tRP >= 8 && c.tRP <= 150 && c.tRAS >= 16 && c.tRAS <= 300 && c.tRFC >= 50 && c.tREFI >= 1000;
                o.Add(c);
            }
        return o;
    }
    public static string Read(out List<HwMemChannel> chans)
    {
        chans = new List<HwMemChannel>();
        if (!File.Exists(ModFile)) return "needs the IntelMCHBAR module";
        using (HwPawn p = new HwPawn(ModFile, null))
        {
            if (!p.Ok) return p.Error;
            // qword reads only at 8-byte aligned offsets; TC_RDRD (E00C) and TC_RFTP (E43C) are the high halves of E008 / E438
            Func<int, ulong> rd = delegate(int off) { ulong v; return p.Exec1("ioctl_read_qword", (ulong)off, out v) ? v : 0; };
            chans = Decode(rd);
        }
        if (chans.Count == 0) return "the memory controller returned no populated channels";
        return "";
    }
    public static List<HwFinding> Advice(List<HwMemChannel> ch, int mts)
    {
        List<HwFinding> f = new List<HwFinding>();
        if (ch.Count == 0) return f;
        HwMemChannel c = ch[0];
        double tck = mts > 0 ? 2000.0 / mts : 0;   // ns per DRAM clock
        if (tck > 0 && c.tREFI > 0)
        {
            double refi = c.tREFI * tck / 1000.0;
            if (c.tREFI < 20000)
            { HwFinding x = new HwFinding("ram.trefi", HwSev.Info, "Memory", "tREFI is " + c.tREFI + " (" + refi.ToString("0.0") + " us)", "How often the RAM pauses to refresh. A higher tREFI means fewer pauses, which is one of the biggest RAM gains for 1% lows. Raise it in the BIOS in steps (e.g. 32768, then 65535), testing each step; DDR5 needs more frequent refresh when hot, so keep the sticks under ~50 C (airflow over the DIMMs)."); x.Firmware = true; x.Where = "Gigabyte: Tweaker > Advanced Memory Settings > Memory Sub Timings > tREFI."; f.Add(x); }
        }
        if (tck > 0 && c.tRFC > 0)
        {
            double rfc = c.tRFC * tck;
            if (rfc > 400) { HwFinding x = new HwFinding("ram.trfc", HwSev.Info, "Memory", "tRFC is " + c.tRFC + " (" + rfc.ToString("0") + " ns)", "The refresh duration. Hynix DDR5 usually runs tighter (often ~160-300 ns) when tuned; lower it in steps with full memory testing after each. Which value is safe depends on the memory chips and temperature."); x.Firmware = true; x.Where = "Gigabyte: Tweaker > Advanced Memory Settings > Memory Sub Timings > tRFC."; f.Add(x); }
        }
        if (c.Gear == 4) f.Add(new HwFinding("ram.gear4", HwSev.Info, "Memory", "Memory controller runs in Gear 4", "Gear 4 halves the controller clock again vs Gear 2 - it allows very high MT/s but adds latency. At the same latency budget Gear 2 usually gives better 1% lows."));
        bool same = true; foreach (HwMemChannel x in ch) if (x.tCL != c.tCL || x.tRCD != c.tRCD || x.tRFC != c.tRFC || x.tREFI != c.tREFI) same = false;
        if (!same) f.Add(new HwFinding("ram.mismatch", HwSev.Warn, "Memory", "Channels run different timings", "The BIOS trained the channels differently. That can happen with mixed or marginal settings - worth checking with a memory test."));
        return f;
    }
}

// ---------------------------------------------------------------- motherboard sensors: ITE Super I/O through PawnIO LpcIO (read-only)
class HwSio { public string Chip = ""; public int[] Fans = new int[6]; public int[] Temps = new int[6]; public double Vcore; public bool Ok; }
static class HwSensors
{
    const string LpcSha = "b3896a1cab0d808fca31fe2ebcae045d59dac690da87b17c858bb8da357eb45e";
    static readonly byte[] FanLo = { 0x0d, 0x0e, 0x0f, 0x80, 0x82, 0x4c }, FanHi = { 0x18, 0x19, 0x1a, 0x81, 0x83, 0x4d };
    public static string Read(out HwSio s)
    {
        s = new HwSio();
        string mod = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), @"pawnio\LpcIO.bin");
        Mutex m = null; bool own = false;
        try
        {
            try { m = new Mutex(false, @"Global\Access_ISABUS.HTP.Method"); own = m.WaitOne(500); } catch (AbandonedMutexException) { own = true; }
            if (!own) return "another program is using the sensor chip right now - try again";
            using (HwPawn p = new HwPawn(mod, LpcSha))
            {
                if (!p.Ok) return p.Error;
                ulong v; ulong[] r;
                if (!p.Exec("ioctl_select_slot", new ulong[] { 0 }, 0, out r)) return "couldn't select the Super I/O port";
                foreach (byte x in new byte[] { 0x87, 0x01, 0x55, 0x55 }) p.Exec("ioctl_pio_outb", new ulong[] { 0x2E, x }, 0, out r);   // ITE config mode
                if (!p.Exec1("ioctl_superio_inw", 0x20, out v)) return "couldn't read the chip ID";
                int id = (int)(v & 0xFFFF);
                if ((id >> 8) != 0x86 && (id >> 8) != 0x87) { Exit(p); return "no ITE sensor chip found (chip ID 0x" + id.ToString("X4") + ") - only ITE chips (Gigabyte boards) are supported"; }
                s.Chip = "ITE IT" + id.ToString("X4");
                p.Exec("ioctl_superio_outb", new ulong[] { 0x07, 0x04 }, 0, out r);              // logical device 4: environment controller
                p.Exec1("ioctl_superio_inw", 0x60, out v); int baseA = (int)(v & 0xFFFF);
                p.Exec("ioctl_find_bars", new ulong[0], 0, out r);
                Exit(p);
                if (baseA < 0x100 || (baseA & 0xF007) != 0) return "the sensor chip reported an invalid address (0x" + baseA.ToString("X") + ")";
                Func<byte, int> reg = delegate(byte rg) { ulong[] q; ulong d; p.Exec("ioctl_pio_outb", new ulong[] { (ulong)(baseA + 5), rg }, 0, out q); return p.Exec1("ioctl_pio_inb", (ulong)(baseA + 6), out d) ? (int)(d & 0xFF) : -1; };
                int vendor = reg(0x58); if (vendor != 0x90 && vendor != 0x7F) return s.Chip + " didn't answer like an ITE chip (vendor 0x" + vendor.ToString("X2") + ")";
                for (int i = 0; i < 6; i++)
                {
                    int t = reg((byte)(0x29 + i)); s.Temps[i] = t < 0 ? -1 : (sbyte)t;
                    int lo = reg(FanLo[i]), hi = reg(FanHi[i]); int c = lo < 0 || hi < 0 ? -1 : lo | (hi << 8);
                    s.Fans[i] = c < 0 ? -1 : c > 0x3f && c < 0xffff ? (int)(1.35e6 / (c * 2)) : 0;
                }
                int vc = reg(0x20); s.Vcore = vc < 0 ? 0 : vc * 0.012;
                s.Ok = true;
            }
        }
        catch (Exception ex) { return ex.Message; }
        finally { if (m != null) { if (own) try { m.ReleaseMutex(); } catch { } m.Dispose(); } }
        return "";
    }
    static void Exit(HwPawn p) { ulong[] r; p.Exec("ioctl_superio_outb", new ulong[] { 0x02, 0x02 }, 0, out r); }
}

// ---------------------------------------------------------------- network adapter (wired): driver, link, errors, CuteOS values
class HwNic
{
    public string Name = "", Desc = "", Pnp = "", Key = "", Driver = "", Provider = "", Inf = ""; public bool Cx, Up, FullDuplex; public long LinkMbps, MaxMbps;
    public long RxPk, RxErr, RxDisc, TxPk, TxErr, TxDisc; public int Msi = -1;
    public List<string[]> Audit = new List<string[]>();   // name, now, CuteOS value
}
static class HwNet
{
    const string NetClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
    // the values CuteOS-Network.ps1 writes (only where the driver has the setting; the network test can change some)
    public static readonly string[] Cute = { "*ReceiveBuffers=2048", "*TransmitBuffers=2048", "*EEE=0", "*FlowControl=0", "*InterruptModeration=0", "ITR=0", "*RSS=1", "*NumRssQueues=1",
        "EnableGreenEthernet=0", "PowerSavingMode=0", "AutoPowerSaveModeEnabled=0", "EEELinkAdvertisement=0", "EeePhyEnable=0", "GigaLite=0", "PowerDownPll=0", "ReduceSpeedOnPowerDown=0",
        "*SelectiveSuspend=0", "*DeviceSleepOnDisconnect=0", "*WakeOnMagicPacket=0", "*WakeOnPattern=0", "S5WakeOnLan=0", "WakeOnLink=0", "EnableAspm=0", "LatencyToleranceReporting=0",
        "*RscIPv4=0", "*RscIPv6=0", "*UdpRsc=0", "*UsoIPv4=0", "*UsoIPv6=0", "*LsoV2IPv4=0", "*LsoV2IPv6=0", "*TCPUDPChecksumOffloadIPv4=3", "*TCPUDPChecksumOffloadIPv6=3", "*IPChecksumOffloadIPv4=3" };
    static string S(ManagementBaseObject o, string n) { try { object v = o[n]; return v == null ? "" : Convert.ToString(v); } catch { return ""; } }
    static long L(ManagementBaseObject o, string n) { try { object v = o[n]; return v == null ? 0 : Convert.ToInt64(v); } catch { return 0; } }
    public static List<HwNic> Read()
    {
        List<HwNic> o = new List<HwNic>();
        using (ManagementObjectSearcher q = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT * FROM MSFT_NetAdapter WHERE ConnectorPresent = TRUE"))
            foreach (ManagementObject a in q.Get())
            {
                if (L(a, "NdisPhysicalMedium") != 14) continue;   // 802.3 (wired)
                HwNic n = new HwNic(); n.Name = S(a, "Name"); n.Desc = S(a, "InterfaceDescription"); n.Pnp = S(a, "PnPDeviceID");
                n.Up = L(a, "MediaConnectState") == 1; n.LinkMbps = L(a, "Speed") / 1000000; n.FullDuplex = S(a, "FullDuplex") == "True";
                string guid = S(a, "DeviceID");
                n.MaxMbps = n.Desc.IndexOf("10G", StringComparison.OrdinalIgnoreCase) >= 0 ? 10000 : n.Desc.IndexOf("5G", StringComparison.OrdinalIgnoreCase) >= 0 && n.Desc.IndexOf("2.5G", StringComparison.OrdinalIgnoreCase) < 0 ? 5000 :
                            n.Desc.IndexOf("2.5G", StringComparison.OrdinalIgnoreCase) >= 0 ? 2500 : 1000;
                try
                {
                    using (RegistryKey cls = Registry.LocalMachine.OpenSubKey(NetClass))
                        if (cls != null)
                            foreach (string sub in cls.GetSubKeyNames())
                                using (RegistryKey k = cls.OpenSubKey(sub))
                                {
                                    if (k == null || !guid.Equals(Convert.ToString(k.GetValue("NetCfgInstanceId", "")), StringComparison.OrdinalIgnoreCase)) continue;
                                    n.Key = NetClass + "\\" + sub; n.Driver = Convert.ToString(k.GetValue("DriverVersion", "")); n.Provider = Convert.ToString(k.GetValue("ProviderName", "")); n.Inf = Convert.ToString(k.GetValue("InfPath", ""));
                                    int major; int.TryParse(n.Driver.Split('.')[0], out major); n.Cx = major >= 11;
                                    // only settings this driver offers count, and only with a value it accepts (3.48)
                                    Dictionary<string, NicCap> caps = new Dictionary<string, NicCap>(StringComparer.OrdinalIgnoreCase); foreach (NicCap c in NicCaps.Read(n.Key)) caps[c.Name] = c;
                                    foreach (string kv in Cute)
                                    {
                                        int eq = kv.IndexOf('='); string name = kv.Substring(0, eq), want = kv.Substring(eq + 1);
                                        object now = k.GetValue(name); if (now == null) continue;
                                        NicCap cap; if (caps.Count > 0) { if (!caps.TryGetValue(name, out cap)) continue; want = cap.Fit(want); if (want == null) continue; }
                                        n.Audit.Add(new string[] { name, Convert.ToString(now), want });
                                    }
                                    break;
                                }
                }
                catch { }
                try
                {
                    using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + n.Pnp + @"\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties"))
                        if (k != null) n.Msi = Convert.ToInt32(k.GetValue("MSISupported", 0));
                }
                catch { }
                try
                {
                    using (ManagementObjectSearcher qs = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT * FROM MSFT_NetAdapterStatisticsSettingData WHERE Name = '" + n.Name.Replace("'", "''") + "'"))
                        foreach (ManagementObject st in qs.Get())
                        {
                            n.RxPk = L(st, "ReceivedUnicastPackets") + L(st, "ReceivedMulticastPackets") + L(st, "ReceivedBroadcastPackets");
                            n.TxPk = L(st, "SentUnicastPackets") + L(st, "SentMulticastPackets") + L(st, "SentBroadcastPackets");
                            n.RxErr = L(st, "ReceivedPacketErrors"); n.RxDisc = L(st, "ReceivedDiscardedPackets"); n.TxErr = L(st, "OutboundPacketErrors"); n.TxDisc = L(st, "OutboundDiscardedPackets");
                        }
                }
                catch { }
                o.Add(n);
            }
        return o;
    }
    public static List<HwFinding> Advice(HwNic n)
    {
        List<HwFinding> f = new List<HwFinding>();
        if (!n.Up) { f.Add(new HwFinding("nic.down", HwSev.Info, "Network", n.Name + " has no link", "No cable, or the other end is off.")); return f; }
        if (n.LinkMbps > 0 && n.LinkMbps <= 100) { HwFinding x = new HwFinding("nic.slow", HwSev.Warn, "Network", "Link is only " + n.LinkMbps + " Mb/s", "A gigabit-or-faster port running at 100 Mb/s almost always means a cable problem: a damaged cable, a Cat5 (not 5e) cable, a bad connector, or only 4 of the 8 wires connected."); x.Fix = "Swap the cable (Cat5e or Cat6, short and undamaged), try another router port."; f.Add(x); }
        else if (n.LinkMbps > 0 && n.LinkMbps < n.MaxMbps) f.Add(new HwFinding("nic.partial", HwSev.Info, "Network", "Link is " + (n.LinkMbps >= 1000 ? (n.LinkMbps / 1000.0).ToString("0.#") + " Gb/s" : n.LinkMbps + " Mb/s") + " (port supports " + (n.MaxMbps / 1000.0).ToString("0.#") + " Gb/s)", "Normal if your router or switch is gigabit. If it's 2.5 Gb/s too, the cable may be Cat5e at its limit - Cat6 fixes that. Link speed doesn't affect ping, only bandwidth."));
        if (!n.FullDuplex && n.LinkMbps > 0) f.Add(new HwFinding("nic.halfduplex", HwSev.Warn, "Network", "Half duplex", "The link negotiated half duplex - usually a cable or port fault. Expect collisions and latency spikes."));
        long pk = n.RxPk + n.TxPk, err = n.RxErr + n.TxErr;
        if (err > 0 && pk > 0) { double pct = 100.0 * err / pk; f.Add(new HwFinding("nic.errors", pct > 0.01 ? HwSev.Warn : HwSev.Info, "Network", err + " packet errors since the adapter started", "That's " + pct.ToString("0.####") + "% of packets. Errors on a wired link usually point at the cable or connector (CRC errors). A few is harmless; a growing number isn't.")); }
        else if (pk > 10000) f.Add(new HwFinding("nic.clean", HwSev.Good, "Network", "No packet errors", pk + " packets since the adapter started, none with errors."));
        int off = 0; foreach (string[] a in n.Audit) if (a[1] != a[2]) off++;
        if (off > 0) f.Add(new HwFinding("nic.audit", HwSev.Warn, "Network", off + " adapter setting(s) differ from CuteOS", "A driver update or reinstall resets them. 'Re-apply CuteOS network settings' below puts them back."));
        if (n.Msi == 0) f.Add(new HwFinding("nic.msi", HwSev.Info, "Network", "The adapter uses line-based interrupts", "MSI is usually lower latency. The Interrupt affinity tool (Configuration) can switch it."));
        return f;
    }
    public static string Reapply()
    {
        string ps = Path.Combine(Path.Combine(Config.Root, "PUPPYTOOL"), "CuteOS-Network.ps1");
        if (!File.Exists(ps)) return "CuteOS's network script isn't in " + Config.Root;
        foreach (string g in new string[] { "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping" }) { Process[] p = Process.GetProcessesByName(g); bool any = p.Length > 0; foreach (Process x in p) x.Dispose(); if (any) return "close the game first (the connection drops for a few seconds)"; }
        ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps + "\" -Deferred");
        si.UseShellExecute = false; si.CreateNoWindow = true;
        using (Process p = Process.Start(si)) { if (!p.WaitForExit(120000)) return "the network script is still running after 2 minutes"; }
        HwStore st = HwStore.Load(); st.Record("Network", "re-applied CuteOS network settings (CuteOS-Network.ps1)"); st.Save();
        return "";
    }
    public class Ping { public string Target = ""; public int Sent, Lost; public double Avg, Jitter, Max; }
    public static Ping Test(string host, int n)
    {
        Ping r = new Ping(); r.Target = host; List<double> t = new List<double>();
        using (System.Net.NetworkInformation.Ping p = new System.Net.NetworkInformation.Ping())
            for (int i = 0; i < n; i++)
            {
                r.Sent++;
                try { Stopwatch sw = Stopwatch.StartNew(); PingReply rep = p.Send(host, 1000); sw.Stop(); if (rep.Status == IPStatus.Success) t.Add(sw.Elapsed.TotalMilliseconds); else r.Lost++; }
                catch { r.Lost++; }
                Thread.Sleep(50);
            }
        if (t.Count > 0)
        {
            double s = 0, j = 0; foreach (double x in t) { s += x; if (x > r.Max) r.Max = x; }
            r.Avg = s / t.Count; for (int i = 1; i < t.Count; i++) j += Math.Abs(t[i] - t[i - 1]); r.Jitter = t.Count > 1 ? j / (t.Count - 1) : 0;
        }
        return r;
    }
    public static string Gateway()
    {
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            if (ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                foreach (GatewayIPAddressInformation g in ni.GetIPProperties().GatewayAddresses)
                    if (g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) return g.Address.ToString();
        return "";
    }
}

// ---------------------------------------------------------------- the window's pages for these
partial class HardwareForm
{
    List<HwMemChannel> memCh; string memMsg = ""; HwSio sio; string sioMsg = ""; List<HwNic> nics; string pingMsg = "";

    bool CustomLow(string name, ref int y, int W, float k)
    {
        if (name == "RAM Tuning") { y = MemPage(y, W, k); y = TunerPage(y, W, k); return true; }
        if (name == "Sensors") { y = SensorPage(y, W, k); return true; }
        if (name == "Network") { y = NetPage(y, W, k); return true; }
        return false;
    }
    int Findings(List<HwFinding> f, int y, int W, float k) { foreach (HwFinding x in f) y = FindingCard(x, y, W, k); return y; }

    int MemPage(int y, int W, float k)
    {
        PCard c = new PCard(body, "Active memory timings", 0, y, W, 10); int ry = (int)(42 * k);
        ry = Para(c, "Read straight from the CPU's memory controller (what the RAM is really running, not the XMP label). Uses PawnIO's IntelMCHBAR module, which can only read these registers. Changing timings stays in the BIOS - memory has to be retrained at boot.", ry, W, k, Theme.Muted);
        if (memMsg.Length > 0) ry = Para(c, memMsg, ry, W, k, CWarn);
        bool have = File.Exists(HwMemTimings.ModFile);
        Ui.Button(c, have ? "Read timings" : "Download module and read timings", (int)(16 * k), ry, (int)((have ? 150 : 290) * k), (int)(34 * k), true, delegate
        {
            if (!File.Exists(HwMemTimings.ModFile) && !Ask("Download PawnIO's IntelMCHBAR module from its official GitHub release (namazso/PawnIO.Modules)? PawnIO only loads modules signed by its author, and this one can only read memory-controller registers.")) return;
            Busy("Reading the memory controller...", delegate
            {
                if (!File.Exists(HwMemTimings.ModFile)) { string d = HwMemTimings.Download(); if (d.Length > 0) { memMsg = d; return d; } }
                List<HwMemChannel> ch; string e = HwMemTimings.Read(out ch); memCh = ch; memMsg = e; return e;
            }, "Timings read.");
        });
        ry += (int)(46 * k);
        c.Height = ry; y += c.Height + (int)(12 * k);
        if (memCh != null && memCh.Count > 0)
        {
            int mts = snap.Dimms.Count > 0 ? snap.Dimms[0].ConfiguredMTs : 0;
            foreach (HwMemChannel m in memCh)
            {
                HwGroup g = new HwGroup("Controller " + m.Mc + ", channel " + m.Ch + (m.Sane ? "" : "  (values look unusual - compare with the BIOS)"));
                g.Add("Primary", m.tCL + "-" + m.tRCD + "-" + m.tRP + "-" + m.tRAS + "  (tCL-tRCD-tRP-tRAS)");
                g.Add("tCWL", m.tCWL.ToString()); g.Add("tRFC", m.tRFC + (mts > 0 ? "  (" + (m.tRFC * 2000.0 / mts).ToString("0") + " ns)" : ""));
                g.Add("tREFI", m.tREFI + (mts > 0 ? "  (" + (m.tREFI * 2.0 / mts).ToString("0.0") + " us)" : ""));
                g.Add("tWR (from tWRPRE)", (m.tWRPRE - m.tCWL - 8) + "  (tWRPRE " + m.tWRPRE + ")"); g.Add("tRTP (tRDPRE)", m.tRDPRE.ToString());
                g.Add("tRDRD sg / dg / dr / dd", m.RdRdSg + " / " + m.RdRdDg + " / " + m.RdRdDr + " / " + m.RdRdDd);
                g.Add("Gear", m.Gear.ToString() + (mts > 0 ? " (memory controller at " + (mts / 2 / m.Gear) + " MHz)" : ""));
                y = GroupCard(g, y, W, k);
            }
            y = Findings(HwMemTimings.Advice(memCh, mts), y, W, k);
        }
        return y;
    }

    int SensorPage(int y, int W, float k)
    {
        PCard c = new PCard(body, "Motherboard sensors (ITE Super I/O)", 0, y, W, 10); int ry = (int)(42 * k);
        ry = Para(c, "Fan speeds, board temperatures and Vcore from the motherboard's sensor chip, read through PawnIO's signed LpcIO module (the one LibreHardwareMonitor and FanControl use). Read-only.", ry, W, k, Theme.Muted);
        ry = Para(c, "Fan control isn't here on purpose: all your fans are on one hub on CPU_FAN, so Windows control could only move them together, and if CuteTool stopped or crashed they'd stay at whatever speed it set last. The BIOS curve (Smart Fan 6) keeps working even when Windows doesn't - set it there, based on CPU temperature.", ry, W, k, Theme.Muted);
        if (sioMsg.Length > 0) ry = Para(c, sioMsg, ry, W, k, CWarn);
        Ui.Button(c, "Read sensors", (int)(16 * k), ry, (int)(150 * k), (int)(34 * k), true, delegate
        { Busy("Reading the sensor chip...", delegate { HwSio s; string e = HwSensors.Read(out s); sio = s; sioMsg = e; return e; }, "Sensors read."); });
        ry += (int)(46 * k);
        c.Height = ry; y += c.Height + (int)(12 * k);
        if (sio != null && sio.Ok)
        {
            // names follow Gigabyte's usual IT8689E layout; if a value looks swapped, compare with HWiNFO
            string[] fan = { "CPU_FAN (your fan hub)", "SYS_FAN1", "SYS_FAN2", "SYS_FAN3", "CPU_OPT / pump", "SYS_FAN4" };
            string[] tmp = { "System", "PCH", "CPU socket", "PCIe x16", "VRM MOS", "VSoC MOS" };
            HwGroup g = new HwGroup(sio.Chip);
            for (int i = 0; i < 6; i++) if (sio.Fans[i] >= 0) g.Add(fan[i], sio.Fans[i] == 0 ? "0 RPM (stopped or nothing connected)" : sio.Fans[i] + " RPM");
            for (int i = 0; i < 6; i++) if (sio.Temps[i] > 0 && sio.Temps[i] < 120) g.Add(tmp[i] + " temperature", sio.Temps[i] + " C");
            if (sio.Vcore > 0.3) g.Add("Vcore", sio.Vcore.ToString("0.000") + " V");
            g.Add("Labels", "Gigabyte's usual header layout for this chip; if one looks swapped, compare with HWiNFO.");
            y = GroupCard(g, y, W, k);
            List<HwFinding> f = new List<HwFinding>();
            if (sio.Fans[0] == 0) f.Add(new HwFinding("fan.cpu0", HwSev.Bad, "Cooling", "CPU_FAN reads 0 RPM", "Your radiator and case fans all hang off the hub on CPU_FAN. If they really aren't spinning, the AIO can't dump heat - check the hub's power cable (SATA) and its connection to CPU_FAN."));
            if (sio.Temps[4] >= 90) f.Add(new HwFinding("vrm.hot", HwSev.Warn, "Cooling", "VRM is at " + sio.Temps[4] + " C", "The CPU's power stage is hot. Airflow over the area around the CPU socket helps; an AIO doesn't cool the VRM."));
            y = Findings(f, y, W, k);
        }
        return y;
    }

    int NetPage(int y, int W, float k)
    {
        if (nics == null) { try { nics = HwNet.Read(); } catch (Exception ex) { nics = new List<HwNic>(); pingMsg = "couldn't read adapters: " + ex.Message; } }
        foreach (HwNic n in nics)
        {
            HwGroup g = new HwGroup(n.Desc);
            g.Add("Link", !n.Up ? "no link" : (n.LinkMbps >= 1000 ? (n.LinkMbps / 1000.0).ToString("0.#") + " Gb/s" : n.LinkMbps + " Mb/s") + (n.FullDuplex ? ", full duplex" : ", half duplex"));
            g.Add("Driver", n.Driver + " (" + (n.Cx ? "NetAdapterCx" : "NDIS") + ", " + n.Provider + ")");
            g.Add("Interrupts", n.Msi < 0 ? "unknown" : n.Msi == 1 ? "MSI" : "line-based");
            g.Add("Packets / errors", (n.RxPk + n.TxPk) + " / " + (n.RxErr + n.TxErr) + " (discarded " + (n.RxDisc + n.TxDisc) + ")");
            y = GroupCard(g, y, W, k);
            if (n.Audit.Count > 0)
            {
                HwGroup a = new HwGroup("Adapter settings vs CuteOS");
                foreach (string[] s in n.Audit) { if (s[1] == s[2]) a.Add(s[0], s[1] + "  (as CuteOS sets it)"); else { HwField fl = new HwField(); fl.Name = s[0]; fl.Value = s[1] + "  -> CuteOS sets " + s[2]; fl.State = HwState.Error; a.Fields.Add(fl); } }
                y = GroupCard(a, y, W, k);
            }
            y = Findings(HwNet.Advice(n), y, W, k);
        }
        if (nics.Count == 0) { HwGroup g = new HwGroup("Wired network"); g.Na("Adapters", HwState.Unavailable, "no wired adapter with a connector found"); y = GroupCard(g, y, W, k); }
        PCard c = new PCard(body, "Tools", 0, y, W, 10); int ry = (int)(42 * k);
        if (pingMsg.Length > 0) ry = Para(c, pingMsg, ry, W, k, Theme.Text);
        Ui.Button(c, "Latency test (router + internet)", (int)(16 * k), ry, (int)(260 * k), (int)(34 * k), true, delegate
        {
            Busy("Pinging your router and 1.1.1.1 (about 10 seconds)...", delegate
            {
                StringBuilder sb = new StringBuilder(); string gw = HwNet.Gateway();
                foreach (string h in new string[] { gw, "1.1.1.1" })
                {
                    if (h.Length == 0) continue; HwNet.Ping p = HwNet.Test(h, 40);
                    sb.Append((h == gw ? "Router " : "Internet ") + h + ": avg " + p.Avg.ToString("0.0") + " ms, jitter " + p.Jitter.ToString("0.0") + " ms, worst " + p.Max.ToString("0") + " ms, lost " + p.Lost + "/" + p.Sent + ". ");
                    if (h == gw && p.Avg > 2) sb.Append("Over 2 ms to your own router on a cable is high - check the cable and router. ");
                }
                pingMsg = sb.ToString().Trim(); return "";
            }, "Latency test done.");
        });
        Ui.Button(c, "Re-apply CuteOS network settings", (int)(286 * k), ry, (int)(270 * k), (int)(34 * k), false, delegate
        {
            if (!Ask("Run CuteOS's network script again? The connection drops for a few seconds while the adapter restarts.")) return;
            Busy("Applying...", delegate { string e = HwNet.Reapply(); nics = null; return e; }, "CuteOS network settings re-applied.");
        });
        ry += (int)(46 * k);
        ry = Para(c, "About modified Realtek drivers: editing a driver's .inf breaks its Microsoft signature, so Windows only loads it with signature checks off or test signing on - which Fortnite's anti-cheat refuses, and CuteOS rules out. What those drivers 'unlock' are adapter settings in the registry, and CuteOS's network script already writes them directly (the list above). Your driver choice: Realtek's NetAdapterCx driver (11.x) is what CuteOS installs; the older NDIS driver (10.x) still supports RSS, which spreads network work across cores - game traffic is tiny, so that rarely changes anything.", ry, W, k, Theme.Muted);
        c.Height = ry + (int)(6 * k);
        return y + c.Height + (int)(12 * k);
    }
}
