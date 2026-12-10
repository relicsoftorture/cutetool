// CI only: the Hardware Hub. (1) A real, read-only scan on the Windows runner: every section builds, nothing
// throws, the report renders. (2) Decoders and health-check rules on mock hardware - including the user's own
// i7-14700KF / RTX 3060 Ti / Z790 EAGLE AX setup and broken variants of it. Compiled with PUPPYTOOL.cs:
// csc /main:HardwareTest ... PUPPYTOOL.cs PUPPYTOOL-SystemTools.cs PUPPYTOOL-Hardware.cs ci\HardwareTest.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;

static class HardwareTest
{
    static int fail;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fail++; }
    static bool Has(List<HwFinding> f, string id) { foreach (HwFinding x in f) if (x.Id == id) return true; return false; }
    static HwSev SevOf(List<HwFinding> f, string id) { foreach (HwFinding x in f) if (x.Id == id) return x.Sev; return (HwSev)(-1); }

    [STAThread]
    static int Main()
    {
        // ---- 1. real scan on this machine (a VM: expect no PawnIO, no NVIDIA, no NVMe SMART - but no crashes)
        Console.WriteLine("== real scan");
        Stopwatch sw = Stopwatch.StartNew();
        HwSnapshot real = HwDiscovery.Run(delegate(string p) { Console.WriteLine("  scanning " + p + " (" + sw.ElapsedMilliseconds + " ms)"); });
        Console.WriteLine("  took " + sw.ElapsedMilliseconds + " ms; scan problems: " + (real.Errors.Count == 0 ? "none" : string.Join(" | ", real.Errors.ToArray())));
        Check(sw.ElapsedMilliseconds < 60000, "scan finishes within 60 s");
        Check(real.CpuName.Length > 0, "CPU name read from the registry: " + real.CpuName);
        Check(real.Logical == Environment.ProcessorCount, "topology thread count (" + real.Logical + ") matches Environment.ProcessorCount (" + Environment.ProcessorCount + ")");
        Check(real.RamTotalGB > 0 || real.Errors.Exists(delegate(string e) { return e.StartsWith("memory"); }), "memory modules read (or the failure was recorded): " + real.RamTotalGB.ToString("0.#") + " GB");
        Check(real.Build >= 17763, "Windows build read: " + real.Build);
        Console.WriteLine("  PCI devices enumerated through SetupAPI: " + real.Pci.Count + " (a Hyper-V VM may have none)");
        Check(real.Whea >= 0 && real.Kp41 >= 0 && real.Tdr >= 0, "event log queries ran (WHEA " + real.Whea + ", Kernel-Power 41 " + real.Kp41 + ", TDR " + real.Tdr + ")");
        foreach (string n in HwSections.Names)
        {
            if (n == "Health & fixes" || n == "BIOS advisor") continue;
            bool ok = true;
            try { foreach (HwGroup g in HwSections.Build(real, n)) foreach (HwField f in g.Fields) if (f.Name == null || f.Value == null) ok = false; }
            catch (Exception ex) { ok = false; Console.WriteLine("    " + ex); }
            Check(ok, "section builds: " + n);
        }
        string report = "";
        try { report = HwSections.Report(real); } catch (Exception ex) { Console.WriteLine(ex); }
        Check(report.Length > 200, "text report renders (" + report.Length + " chars)");
        Console.WriteLine(report);
        // the real window lays out every section without throwing (built off-screen, never shown)
        try { using (HardwareForm f = new HardwareForm()) f.TestRender(real); Check(true, "window renders all sections"); }
        catch (Exception ex) { Console.WriteLine(ex); Check(false, "window renders all sections"); }

        // ---- 2. decoders
        Console.WriteLine("== decoders");
        double pl1, pl2, tau; bool on1, on2, lk;
        // units 0xA0E03: power 1/8 W, time 1/1024 s. PL1 253 W enabled, tau Y=10 Z=0 (1 s... x2^10/1024 = 1 s) ; PL2 253 W enabled; locked
        ulong pl = (1UL << 63) | (1UL << 47) | ((ulong)(253 * 8) << 32) | (10UL << 17) | (1UL << 15) | (ulong)(253 * 8);
        HwDecode.PowerLimits(0xA0E03, pl, out pl1, out pl2, out tau, out on1, out on2, out lk);
        Check(Math.Abs(pl1 - 253) < 0.01 && Math.Abs(pl2 - 253) < 0.01 && on1 && on2 && lk && Math.Abs(tau - 1.0) < 0.001, "PL1/PL2/tau/lock decode (" + pl1 + " W, " + pl2 + " W, " + tau + " s)");
        bool il; double icc = HwDecode.IccMax((1UL << 31) | 307 * 8, out il);
        Check(Math.Abs(icc - 307) < 0.01 && il, "ICCMax decode (" + icc + " A)");
        Check(HwDecode.LimitText((1u << 17) | (1u << 26), true) == "Thermal, Package power limit PL1", "limit-reason log decode: " + HwDecode.LimitText((1u << 17) | (1u << 26), true));
        byte[] smart = new byte[600]; int o = 50;
        smart[o] = 0; BitConverter.GetBytes((ushort)(273 + 41)).CopyTo(smart, o + 1); smart[o + 3] = 100; smart[o + 4] = 10; smart[o + 5] = 3;
        BitConverter.GetBytes(20000000UL).CopyTo(smart, o + 48); BitConverter.GetBytes(812UL).CopyTo(smart, o + 112); BitConverter.GetBytes(4321UL).CopyTo(smart, o + 128);
        BitConverter.GetBytes(17UL).CopyTo(smart, o + 144); BitConverter.GetBytes(0UL).CopyTo(smart, o + 160); BitConverter.GetBytes(5u).CopyTo(smart, o + 192);
        HwDisk dd = new HwDisk();
        Check(HwDecode.NvmeSmart(smart, o, dd) && dd.TempC == 41 && dd.UsedPct == 3 && dd.PowerOnHours == 4321 && dd.UnsafeShutdowns == 17 && dd.PowerCycles == 812 && Math.Abs(dd.TBWritten - 10.24) < 0.01 && dd.WarnTempMin == 5,
              "NVMe SMART log decode (" + dd.TempC + " C, " + dd.UsedPct + "%, " + dd.PowerOnHours + " h, " + dd.TBWritten.ToString("0.00") + " TB)");
        Check(!HwDecode.NvmeSmart(new byte[100], 0, new HwDisk()), "short SMART buffer is rejected");
        Check(HwDecode.BoardVendor("1458") == "Gigabyte" && HwDecode.BoardVendor("zzzz") == "", "GPU board partner lookup");
        Check(HwDecode.GpuThrottle(0x4 | 0x40) == "power limit, hardware thermal limit", "GPU limiter decode");
        Check(HwSpec.Find("Intel(R) Core(TM) i7-14700KF") != null && HwSpec.Find("Intel(R) Core(TM) i9-14900KS") == null && HwSpec.Find("AMD Ryzen 7 7800X3D") == null, "spec table: 14700KF found, KS and AMD not guessed");

        // ---- 3. rules on mock hardware
        Console.WriteLine("== health rules (mock hardware)");
        HwSnapshot good = UserPc();
        List<HwFinding> f0 = HwAdvisor.Analyze(good);
        foreach (HwFinding x in f0) Console.WriteLine("    [" + HwText.Sev(x.Sev) + "] " + x.Id + ": " + x.Title);
        Check(Has(f0, "cpu.microcode.ok") && !Has(f0, "cpu.microcode.old"), "current microcode passes");
        Check(Has(f0, "cpu.limits.ok"), "Intel Default limits pass");
        Check(Has(f0, "ram.speed") && !Has(f0, "ram.xmp.off"), "XMP speed recognised");
        Check(Has(f0, "gpu.rebar.on") && Has(f0, "gpu.pcie.ok"), "ReBAR on and x16 recognised");
        Check(Has(f0, "events.whea.none") && Has(f0, "disk.ok"), "clean event log and healthy NVMe recognised");
        Check(Has(f0, "cpu.ratio.allcore"), "5.6 GHz all-core ratio is flagged as an all-core overclock");
        Check(!Has(f0, "display.refresh"), "240 Hz monitor at 240 Hz passes");
        int bad0 = 0; foreach (HwFinding x in f0) if (x.Sev == HwSev.Bad) bad0++;
        Check(bad0 == 0, "no 'Fix' items on the healthy config");

        HwSnapshot b = UserPc(); b.Microcode = 0x129; b.Pl1W = 4095; b.Pl2W = 4095; b.IccMaxA = 511.75;
        b.Dimms[0].ConfiguredMTs = 4800; b.Dimms[1].ConfiguredMTs = 4800; b.Bar1MB = 256; b.PcieWidthCur = 8;
        b.Whea = 3; b.WheaMce = 3; b.Displays[0].Hz = 60; b.Disks[0].CritWarn = 4; b.Disks[0].UsedPct = 92; b.LimitBits = 1u << 17;
        b.TurboRatios = new int[] { 60, 60, 59, 58, 57, 57, 57, 57 };
        List<HwFinding> f1 = HwAdvisor.Analyze(b);
        foreach (HwFinding x in f1) Console.WriteLine("    [" + HwText.Sev(x.Sev) + "] " + x.Id + ": " + x.Title);
        Check(SevOf(f1, "cpu.microcode.old") == HwSev.Bad, "microcode 0x129 -> Fix");
        Check(SevOf(f1, "cpu.limits.above") == HwSev.Bad, "unlimited power limits -> Fix");
        Check(Has(f1, "cpu.ratio.oc"), "ratio 60 on a 14700KF -> overclock warning");
        Check(Has(f1, "ram.xmp.off"), "DDR5-4800 -> XMP off");
        Check(Has(f1, "gpu.rebar.off") && Has(f1, "gpu.pcie.width"), "256 MB BAR1 -> ReBAR off; x8 -> width warning");
        Check(SevOf(f1, "events.whea") == HwSev.Bad, "WHEA machine checks -> Fix");
        Check(Has(f1, "display.refresh"), "60 Hz on a 240 Hz monitor -> warning");
        Check(SevOf(f1, "disk.critical") == HwSev.Bad && SevOf(f1, "disk.wear") == HwSev.Bad, "NVMe critical warning and 92% wear -> Fix");
        Check(Has(f1, "cpu.throttle.thermal"), "thermal throttle log -> warning");
        List<HwFinding> bios = HwAdvisor.Bios(f1);
        Check(bios.Count >= 6 && bios[0].Id == "bios.save" && bios[bios.Count - 1].Id == "bios.cmos", "BIOS advisor: save profile first, CMOS recovery last (" + bios.Count + " items)");
        foreach (HwFinding x in bios) Check(x.Sev != HwSev.Good, "BIOS advisor has no 'OK' items: " + x.Id);

        HwSnapshot amd = new HwSnapshot(); amd.Mock = true; amd.CpuName = "AMD Ryzen 7 7800X3D 8-Core Processor"; amd.CpuVendor = "AuthenticAMD"; amd.Family = 25; amd.Model = 0x61;
        List<HwFinding> f2 = HwAdvisor.Analyze(amd);
        Check(!Has(f2, "cpu.microcode.old") && !Has(f2, "cpu.limits.above") && !Has(f2, "bios.undervolt"), "AMD CPU gets no Intel-specific advice");
        HwSnapshot empty = new HwSnapshot(); empty.Mock = true;
        try { HwAdvisor.Analyze(empty); foreach (string n in HwSections.Names) HwSections.Build(empty, n); HwSections.Report(empty); Check(true, "empty snapshot (everything unavailable) doesn't throw"); }
        catch (Exception ex) { Console.WriteLine(ex); Check(false, "empty snapshot (everything unavailable) doesn't throw"); }

        // ---- 4. tuning: SCEWIN script parsing / planning / partial script, protected settings, state file
        Console.WriteLine("== BIOS script (SCEWIN format, mock)");
        string nv = "// Script File Name : nvram.txt\r\n// AMISCE Utility. Ver 5.05\r\nHIICrc32= 1A2B3C4D\r\n\r\n" +
            "Setup Question\t= Extreme Memory Profile(X.M.P.)\r\nHelp String\t= Memory profile\r\nToken\t=12\t// Do NOT change this line\r\nOffset\t=34\r\nWidth\t=01\r\nBIOS Default\t=[00]Disabled\r\n" +
            "Options\t=*[00]Disabled\t// Move \"*\" to the desired Option\r\n         [01]Profile1\r\n         [02]Profile2\r\n\r\n" +
            "Setup Question\t= Above 4G Decoding\r\nToken\t=20\t// Do NOT change this line\r\nOffset\t=40\r\nWidth\t=01\r\nOptions\t=[00]Disabled\t// Move \"*\" to the desired Option\r\n         *[01]Enabled\r\n\r\n" +
            "Setup Question\t= CPU Thermal Monitor\r\nToken\t=30\t// Do NOT change this line\r\nOffset\t=50\r\nWidth\t=01\r\nOptions\t=*[01]Enabled\t// Move \"*\" to the desired Option\r\n         [00]Disabled\r\n\r\n" +
            "Setup Question\t= Package Power Limit1 - TDP (Watts)\r\nToken\t=40\t// Do NOT change this line\r\nOffset\t=60\r\nWidth\t=02\r\nValue\t=<253>\r\n";
        HwBiosDump bd = HwBios.Parse(nv);
        Check(bd.Qs.Count == 4 && bd.Header.Contains("HIICrc32"), "parsed 4 questions and kept the header (" + bd.Qs.Count + ")");
        Check(bd.Qs[0].Current == "Disabled" && bd.Qs[0].Opts.Count == 3 && bd.Qs[1].Current == "Enabled" && bd.Qs[3].Current == "253", "current values: XMP Disabled, Above 4G Enabled, PL1 253");
        string prob; List<HwBiosChange> plan = HwBios.Plan(bd, "xmp", out prob);
        Check(prob == "" && plan.Count == 1 && plan[0].To.Label == "Profile1", "XMP fix plans Disabled -> Profile1 " + prob);
        string script = HwBios.Script(bd, plan);
        Console.WriteLine(script);
        Check(script.Contains("HIICrc32= 1A2B3C4D") && script.Contains("*[01]Profile1") && !script.Contains("*[00]Disabled") && !script.Contains("Above 4G") && !script.Contains("Thermal"), "partial script: header + only the XMP question, star moved");
        HwBiosDump re = HwBios.Parse(script);
        Check(re.Qs.Count == 1 && re.Qs[0].Current == "Profile1", "partial script parses back to Profile1");
        Check(HwBios.IsProtected("CPU Thermal Monitor") && HwBios.IsProtected("Package Power Limit1 - TDP (Watts)") && HwBios.IsProtected("CPU Vcore Loadline Calibration") && HwBios.IsProtected("Security Device Support") && !HwBios.IsProtected("Extreme Memory Profile(X.M.P.)") && !HwBios.IsProtected("Re-Size BAR Support"), "protected settings are refused, allow-listed ones aren't");
        HwBiosDump dup = HwBios.Parse(nv + "\r\n" + nv.Substring(nv.IndexOf("Setup Question")));
        HwBios.Plan(dup, "xmp", out prob);
        Check(prob.Contains("appears 2 times"), "duplicate question -> no automatic change (" + prob + ")");
        HwBios.Plan(bd, "rebar", out prob);
        Check(prob.Length > 0, "ReBAR fix refuses when settings are missing (" + prob + ")");
        foreach (string[] kn in HwBios.Known(bd)) Console.WriteLine("    known: " + kn[0] + " = " + kn[2]);

        Console.WriteLine("== state file and event checks");
        HwStore.FilePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hwhub-test.json");
        try { System.IO.File.Delete(HwStore.FilePath); } catch { }
        HwStore st = HwStore.Load(); st.OrigSaved = true; st.OrigPowerW = 200; st.Applied = true; st.State = "testing"; st.AppliedUtc = DateTime.UtcNow.AddHours(-1);
        HwGpuProfile gp = new HwGpuProfile(); gp.Name = "Fortnite"; gp.PowerW = 220; gp.Core = 100; st.Profiles.Add(gp); st.Record("test", "hello"); st.Save();
        st.Save();   // second save goes through File.Replace
        HwStore st2 = HwStore.Load();
        Check(st2.Applied && st2.State == "testing" && st2.Profiles.Count == 1 && st2.Profiles[0].Core == 100 && st2.History.Count == 1 && Math.Abs((st2.AppliedUtc - st.AppliedUtc).TotalSeconds) < 2, "state file round-trips (profiles, history, dates)");
        string ev; bool any = HwEvents.Since(DateTime.UtcNow.AddMinutes(-1), out ev);
        Check(!any, "no driver reset / hardware error in the last minute on the runner (" + ev + ")");
        Check(HwGpu.Stamp().Contains("gpu"), "match-report stamp: " + HwGpu.Stamp());
        List<HwWakeTune.Dev> ins = HwWakeTune.Inputs(real); Console.WriteLine("  USB input devices with a power setting on the runner: " + ins.Count);

        // ---- 5. memory-controller decode, sensors / network on the runner, network advice
        Console.WriteLine("== memory timings decode (mock registers)");
        // channel 0 of controller 0: tCL 36, tCWL 34, tRCD 46, tRP 46, tRAS 70, tWRPRE 120, tRDPRE 14, tRFC 590, tREFI 8192, Gear 2
        Dictionary<int, ulong> regs = new Dictionary<int, ulong>();
        regs[0xE000] = (46UL << 51) | (70UL << 42) | (120UL << 32) | (14UL << 13) | 46UL;
        regs[0xE008] = ((ulong)((16 << 24) | (8 << 16) | (8 << 8) | 16)) << 32;
        regs[0xE070] = (34UL << 24) | (36UL << 16);
        regs[0xE088] = 1UL << 31;
        regs[0xE438] = ((ulong)((590 << 18) | 8192)) << 32;
        List<HwMemChannel> mc = HwMemTimings.Decode(delegate(int off) { ulong v; return regs.TryGetValue(off, out v) ? v : 0; });
        Check(mc.Count == 1 && mc[0].tCL == 36 && mc[0].tCWL == 34 && mc[0].tRCD == 46 && mc[0].tRP == 46 && mc[0].tRAS == 70 && mc[0].tRFC == 590 && mc[0].tREFI == 8192 && mc[0].Gear == 2 && mc[0].RdRdSg == 16 && mc[0].RdRdDd == 16 && mc[0].Sane,
              "decode: 36-46-46-70, tRFC 590, tREFI 8192, Gear 2, tRDRD 16/8/8/16 (unpopulated channels skipped)");
        List<HwFinding> mf = HwMemTimings.Advice(mc, 7400);
        Check(Has(mf, "ram.trefi") && !Has(mf, "ram.gear4"), "tREFI 8192 gets the refresh advice, Gear 2 doesn't get the Gear 4 note");
        Console.WriteLine("== sensors and network on the runner (no PawnIO here: expect a clean error, not a crash)");
        HwSio sio; string se = HwSensors.Read(out sio); Console.WriteLine("  sensors: " + (se.Length > 0 ? se : sio.Chip)); Check(se.Length > 0 || sio.Ok, "sensor read fails cleanly without PawnIO");
        List<HwMemChannel> rm; string me = HwMemTimings.Read(out rm); Check(me.Length > 0, "memory timings fail cleanly without the module: " + me);
        List<HwNic> nicList = null; try { nicList = HwNet.Read(); } catch (Exception ex) { Console.WriteLine(ex); }
        Check(nicList != null, "network adapters read: " + (nicList == null ? "-" : nicList.Count.ToString()));
        if (nicList != null) foreach (HwNic n0 in nicList) Console.WriteLine("    " + n0.Desc + " link " + n0.LinkMbps + " Mb/s driver " + n0.Driver + " audit " + n0.Audit.Count);
        HwNic nic = new HwNic(); nic.Name = "Ethernet"; nic.Desc = "Realtek Gaming 2.5GbE Family Controller"; nic.Up = true; nic.LinkMbps = 100; nic.MaxMbps = 2500; nic.FullDuplex = true; nic.RxPk = 100000; nic.RxErr = 500;
        nic.Audit.Add(new string[] { "*EEE", "1", "0" });
        List<HwFinding> nf = HwNet.Advice(nic);
        Check(Has(nf, "nic.slow") && SevOf(nf, "nic.errors") == HwSev.Warn && Has(nf, "nic.audit"), "100 Mb/s link, 0.5% errors and a reset driver setting are all flagged");
        HwNet.Ping pg = HwNet.Test("127.0.0.1", 5); Check(pg.Lost == 0 && pg.Sent == 5, "latency test runs (loopback avg " + pg.Avg.ToString("0.00") + " ms)");
        int seen; string miss = HwBios.Completeness(bd, out seen); Check(seen == 2 && miss.Contains("CSM"), "BIOS export completeness check counts menu settings (" + seen + "/8, missing " + miss + ")");

        // ---- 6. RAM tuner: plan from a mock BIOS + controller, temperature decode, stress test and benchmark on the runner
        Console.WriteLine("== RAM tuner (mock BIOS)");
        string rb = "HIICrc32= 1A2B3C4D\r\n\r\n" +
            "Setup Question\t= Memory Timing Mode\r\nToken\t=50\t// Do NOT change this line\r\nOffset\t=70\r\nWidth\t=01\r\nOptions\t=*[00]Auto\t// Move \"*\" to the desired Option\r\n         [01]Manual\r\n         [02]Advanced Manual\r\n\r\n";
        foreach (string[] tq in new string[][] { new string[] { "tCL", "0" }, new string[] { "tRCD", "0" }, new string[] { "tREFI", "0" }, new string[] { "tRFC", "0" }, new string[] { "tRRD_L", "12" }, new string[] { "tRRD_S", "8" }, new string[] { "tWR", "0" }, new string[] { "tCWL", "0" } })
            rb += "Setup Question\t= " + tq[0] + "\r\nToken\t=60\t// Do NOT change this line\r\nOffset\t=80\r\nWidth\t=02\r\nValue\t=<" + tq[1] + ">\r\n\r\n";
        HwBiosDump rd = HwBios.Parse(rb);
        HwMemChannel c0 = new HwMemChannel(); c0.tCL = 36; c0.tRCD = 46; c0.tRP = 46; c0.tRAS = 70; c0.tRFC = 590; c0.tREFI = 8192; c0.tWRPRE = 120; c0.tCWL = 34; c0.tRDPRE = 14; c0.Sane = true;
        HwRamPlan rp; string pe = HwRamTuner.Plan(rd, new List<HwMemChannel> { c0 }, false, out rp);
        foreach (HwRamTiming t in rp.Timings) Console.WriteLine("    " + t.Name + ": " + t.Start + (t.Up ? " up to " + t.Ceil : " floor " + t.Floor + " step " + t.Step) + (t.FromController ? " (from controller)" : ""));
        Console.WriteLine("    " + rp.Note);
        Func<string, HwRamTiming> T = delegate(string nm) { return rp.Timings.Find(delegate(HwRamTiming x) { return x.Name == nm; }); };
        Check(pe == "" && rp.ModeTo == "Advanced Manual", "plan made, timing mode -> Advanced Manual (" + pe + ")");
        Check(T("tREFI") != null && T("tREFI").Start == 8192 && T("tREFI").Ceil == 32768 && HwRamTuner.NextValue(T("tREFI")) == 16384, "tREFI: Auto -> 8192 from the controller, capped at 32768 without a RAM sensor, next 16384");
        Check(T("tRFC") != null && T("tRFC").Floor == 325 && T("tRFC").Step == 41, "tRFC 590: floor 325 (55%), step 41");
        Check(T("tWR") != null && T("tWR").Start == 78 && T("tWR").Step == 6, "tWR derived from tWRPRE - tCWL - 8 = 78, step 6");
        Check(T("tCL") != null && T("tCL").Floor == 29 && HwRamTuner.NextValue(T("tCL")) == 34, "tCL 36: floor 29, next 34");
        Check(T("tRRD_L") != null && T("tRRD_L").Start == 12 && !T("tRRD_L").FromController, "tRRD_L 12 taken from the BIOS value");
        Check(T("tRRD_S") == null && T("tCWL") == null && rp.Note.Contains("tRRD_S") && rp.Note.Contains("tRP"), "tRRD_S already at its floor and tRP missing are skipped and listed");
        List<string> order = rp.Timings.ConvertAll<string>(delegate(HwRamTiming x) { return x.Name; });
        Check(order.IndexOf("tREFI") == 0 && order.IndexOf("tCL") == order.Count - 1, "order: tREFI first, tCL last (" + string.Join(",", order.ToArray()) + ")");
        HwRamPlan rp2; HwRamTuner.Plan(HwBios.Parse(rb.Replace("Value\t=<0>", "Value\t=<0>")), null, true, out rp2);
        Check(rp2.Timings.Find(delegate(HwRamTiming x) { return x.Name == "tCL"; }) == null, "without the controller, timings on Auto are skipped (nothing to start from)");
        Check(Math.Abs(HwDimmTemp.Decode(0x02A0) - 42.0) < 0.01 && Math.Abs(HwDimmTemp.Decode(0x1FFC) - (-0.25)) < 0.01, "DIMM temperature decode (0x02A0 = 42.0 C, 0x1FFC = -0.25 C)");
        HwMemTest.Result mt = HwMemTest.Run(0.1, null, null, 0);
        Check(mt.Errors == 0 && mt.GB > 0 && mt.Passes > 0, "stress test runs: " + mt.Passes + " passes over " + mt.GB.ToString("0") + " GB in " + mt.Minutes.ToString("0.0") + " min, " + mt.Errors + " errors");
        double bl, bbw; HwMemBench.Run(out bl, out bbw);
        Check(bl > 1 && bl < 1000 && bbw > 0.5, "benchmark: " + bl.ToString("0.0") + " ns, " + bbw.ToString("0.0") + " GB/s");
        // pictures of every page (uploaded with the bar pictures)
        try { using (HardwareForm sf = new HardwareForm()) sf.Shots(UserPc(), "shots"); Check(System.IO.Directory.GetFiles("shots", "hub-*.png").Length == HwSections.Names.Length, "screenshots of every page"); }
        catch (Exception ex) { Console.WriteLine(ex); Check(false, "screenshots of every page"); }

        Console.WriteLine(fail == 0 ? "HARDWARE HUB OK" : fail + " FAILED");
        return fail == 0 ? 0 : 1;
    }

    // the user's PC as it should look when healthy (values from their setup; nothing here is read from hardware)
    static HwSnapshot UserPc()
    {
        HwSnapshot s = new HwSnapshot(); s.Mock = true; s.Admin = true;
        s.CpuName = "Intel(R) Core(TM) i7-14700KF"; s.CpuVendor = "GenuineIntel"; s.Family = 6; s.Model = 0xB7; s.Stepping = 1; s.Microcode = 0x12F;
        s.PCores = 8; s.ECores = 12; s.Logical = 20; s.PawnIo = 1;
        s.MsrPl = true; s.Pl1W = 253; s.Pl2W = 253; s.MsrIcc = true; s.IccMaxA = 307; s.MsrLimits = true; s.LimitBits = 1u << 28;
        s.MsrRatios = true; s.TurboRatios = new int[] { 56, 56, 56, 56, 56, 56, 56, 56 };
        s.BoardMaker = "Gigabyte Technology Co., Ltd."; s.BoardModel = "Z790 EAGLE AX";
        for (int i = 0; i < 2; i++) { HwDimm d = new HwDimm(); d.Part = "F5-7400J3646H16G"; d.CapGB = 16; d.Type = 34; d.ConfiguredMTs = 7400; d.RatedMTs = 4800; d.Locator = "DIMM" + i; s.Dimms.Add(d); s.RamTotalGB += 16; }
        s.Nvml = true; s.GpuName = "NVIDIA GeForce RTX 3060 Ti"; s.VramMB = 8192; s.Bar1MB = 8192; s.PcieWidthCur = 16; s.PcieWidthMax = 16; s.PowerW = 200; s.PowerDefW = 200; s.PowerMinW = 100; s.PowerMaxW = 200;
        HwDisk k = new HwDisk(); k.Name = "Samsung SSD 980 PRO 1TB"; k.Nvme = true; k.SmartOk = true; k.UsedPct = 2; k.TempC = 38; s.Disks.Add(k);
        HwDisplay m = new HwDisplay(); m.Name = "XG270"; m.W = 1920; m.H = 1080; m.Hz = 240; m.MaxHz = 240; s.Displays.Add(m);
        s.Whea = 0; s.WheaMce = 0; s.Kp41 = 0; s.Tdr = 0; s.Hvci = 0;
        return s;
    }
}

