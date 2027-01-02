// CI: ThreadBoost 2.0 and the benchmark maths. Pure checks run anywhere ("--pure"); the rest needs real Windows.
//   csc /main:SchedTest ... PUPPYTOOL\*.cs ci\SchedTest.cs      SchedTest.exe --game = a stand-in game process
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

static class SchedTest
{
    static int fail; static void Ok(bool c, string w) { Console.WriteLine((c ? "ok   " : "FAIL ") + w); if (!c) fail++; }
    static bool Near(double a, double b, double e) { return Math.Abs(a - b) <= e; }

    // ---- synthetic Windows buffers
    static void W(byte[] b, int o, byte[] v) { Array.Copy(v, 0, b, o, v.Length); }
    static byte[] Sets(int p, int e, bool ht, int groups)
    {
        List<byte> all = new List<byte>(); uint id = 256;
        for (int g = 0; g < groups; g++)
        {
            int lp = 0;
            for (int c = 0; c < p + e; c++)
            {
                int n = c < p && ht ? 2 : 1, core = lp;
                for (int k = 0; k < n; k++) { byte[] r = new byte[32]; W(r, 0, BitConverter.GetBytes(32)); W(r, 8, BitConverter.GetBytes(id++)); W(r, 12, BitConverter.GetBytes((ushort)g)); r[14] = (byte)lp; r[15] = (byte)core; r[18] = (byte)(c < p ? 1 : 0); all.AddRange(r); lp++; }
            }
        }
        return all.ToArray();
    }
    static byte[] Cores(CpuTopology t, bool lie)
    {
        List<byte> all = new List<byte>(); Dictionary<string, List<CpuLp>> by = new Dictionary<string, List<CpuLp>>(); foreach (CpuLp l in t.Lps) { List<CpuLp> x; if (!by.TryGetValue(l.CoreKey, out x)) { x = new List<CpuLp>(); by[l.CoreKey] = x; } x.Add(l); }
        foreach (List<CpuLp> c in by.Values) { byte[] r = new byte[48]; W(r, 4, BitConverter.GetBytes(48)); r[9] = (byte)(lie ? 1 - c[0].Eff : c[0].Eff); W(r, 30, BitConverter.GetBytes((ushort)1)); ulong m = 0; foreach (CpuLp l in c) m |= 1UL << l.Number; W(r, 32, BitConverter.GetBytes(m)); W(r, 40, BitConverter.GetBytes((ushort)c[0].Group)); all.AddRange(r); }
        return all.ToArray();
    }
    static CorePressure Load(CpuTopology t, Dictionary<int, double[]> special)
    {
        CorePressure p = new CorePressure(); long[,] acc = new long[64, 5];
        for (int s = 0; s < 6; s++)
        {
            byte[] b = new byte[48 * 64];
            for (int i = 0; i < 64; i++)
            {
                double[] v; if (!special.TryGetValue(i, out v)) v = new double[] { 10, 0.1, 0.1 }; long T = 20000000; acc[i, 0] += (long)(T * (100 - v[0]) / 100); acc[i, 1] += T / 2 > (long)(T * (100 - v[0]) / 100) ? T / 2 : (long)(T * (100 - v[0]) / 100); acc[i, 2] = acc[i, 2] + T - (T / 2 > (long)(T * (100 - v[0]) / 100) ? T / 2 : (long)(T * (100 - v[0]) / 100)); acc[i, 3] += (long)(T * v[1] / 100); acc[i, 4] += (long)(T * v[2] / 100);
                for (int k = 0; k < 5; k++) W(b, i * 48 + k * 8, BitConverter.GetBytes(acc[i, k]));
            }
            p.Feed(0, b, b.Length); p.Samples++;
        }
        return p;
    }
    static ThreadInfo Th(int tid, string name, double cpu, bool win) { ThreadInfo t = new ThreadInfo(); t.Tid = tid; t.CreateTime = tid * 10; t.Name = name; t.OwnsWindow = win; t.BasePriority = 8; t.SwitchesPerSec = 200; for (int i = 0; i < 6; i++) t.Add(cpu); return t; }

    sealed class Fake : IThreadApi
    {
        public int Pid = 77, OpenErr, SetErr; public bool Sticky = true; public string Own = ""; public Dictionary<int, ProcessorNumber> Ideal = new Dictionary<int, ProcessorNumber>(); public Dictionary<int, long> Born = new Dictionary<int, long>(); public int Sets, Opens;
        public IntPtr Open(int tid, bool set, out int err) { Opens++; err = OpenErr; if (OpenErr != 0) return IntPtr.Zero; if (!Ideal.ContainsKey(tid)) { err = 87; return IntPtr.Zero; } return new IntPtr(tid); }
        public void Close(IntPtr h) { } public int Owner(IntPtr h) { return Pid; } public bool Created(IntPtr h, out long t) { return Born.TryGetValue(h.ToInt32(), out t); }
        public bool GetIdeal(IntPtr h, out ProcessorNumber p, out int e) { e = 0; p = Ideal[h.ToInt32()]; return true; }
        public bool SetIdeal(IntPtr h, ProcessorNumber p, out ProcessorNumber prev, out int e) { Sets++; e = SetErr; prev = Ideal[h.ToInt32()]; if (SetErr != 0) return false; if (Sticky) Ideal[h.ToInt32()] = p; return true; }
        public bool Restricted(IntPtr h, CpuTopology t, out string w) { w = Own; return Own.Length > 0; } public string Name(IntPtr h) { return ""; } public ulong Cycles(IntPtr h) { return 1; }
    }

    static void Pure()
    {
        // 1. the layout bug: size was right, the fields were not
        Ok(Marshal.SizeOf(typeof(ProcessorNumber)) == 4, "PROCESSOR_NUMBER is 4 bytes");
        Ok((int)Marshal.OffsetOf(typeof(ProcessorNumber), "Group") == 0 && (int)Marshal.OffsetOf(typeof(ProcessorNumber), "Number") == 2 && (int)Marshal.OffsetOf(typeof(ProcessorNumber), "Reserved") == 3, "PROCESSOR_NUMBER field offsets 0 / 2 / 3");
        bool threw = false; try { ProcessorNumber.Of(0, 300); } catch (OverflowException) { threw = true; } Ok(threw, "a processor number that does not fit is refused, not cut off");
        Ok(WinThreadApi.SET == 0x20 && WinThreadApi.QUERY == 0x800, "thread rights: THREAD_SET_INFORMATION and QUERY_LIMITED only");

        // 2. topology
        byte[] b = Sets(8, 12, false, 1); CpuTopology t = CpuTopology.Parse(b, b.Length); t.CrossCheck(Cores(t, false), Cores(t, false).Length);
        Ok(t.Lps.Count == 20 && t.PCores == 8 && t.ECores == 12 && t.Hybrid && t.Trusted && t.PCoreHeads().Count == 8, "i7-14700KF, Hyper-Threading off: " + t.Summary());
        b = Sets(8, 12, true, 1); CpuTopology h = CpuTopology.Parse(b, b.Length); Ok(h.Lps.Count == 28 && h.PCores == 8 && h.PCoreHeads().Count == 8 && h.Find(0, 1).SmtIndex == 1 && h.Find(0, 0).CoreKey == h.Find(0, 1).CoreKey, "Hyper-Threading on: siblings found, one entry per core");
        b = Sets(32, 0, true, 2); CpuTopology g = CpuTopology.Parse(b, b.Length); Ok(g.Groups == 2 && g.Lps.Count == 128 && !g.Hybrid && g.Find(1, 5) != null && g.Find(1, 5).Flat == 69 && g.Find(2, 0) == null, "two processor groups");
        CpuTopology l = CpuTopology.Parse(Sets(8, 12, false, 1), 640); l.CrossCheck(Cores(l, true), Cores(l, true).Length); Ok(!l.Trusted, "disagreeing topology calls: no hints (" + l.Why + ")");
        byte[] bad = Sets(8, 12, false, 1); W(bad, 32, BitConverter.GetBytes(100000)); Ok(CpuTopology.Parse(bad, bad.Length).Lps.Count == 1, "a damaged record cannot run past the buffer"); Ok(CpuTopology.Parse(new byte[0], 0).Lps.Count == 0 && !CpuTopology.Parse(new byte[0], 0).Trusted, "empty topology is not trusted");
        List<int> bits = IrqPins.Bits(new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0x80, 0xFF }); Ok(bits.Count == 2 && bits[0] == 4 && bits[1] == 63, "affinity mask: bit 63 works, bits past 64 are ignored");

        // 3. classification
        List<ThreadInfo> all = new List<ThreadInfo>(new ThreadInfo[] { Th(1, "", 95, false), Th(2, "GameThread", 60, true), Th(3, "RenderThread 1", 40, false), Th(4, "AudioMixerRenderThread(1)", 15, false), Th(5, "Foreground Worker #2", 50, false), Th(6, "Background Worker #1", 70, false) });
        ThreadClassifier.Classify(all);
        Ok(all[0].Role == ThreadRole.Unknown && all[0].Confidence <= 45 && !ThreadClassifier.Eligible(all[0]), "the busiest thread alone proves nothing: " + all[0].Evidence);
        Ok(all[1].Role == ThreadRole.Main && ThreadClassifier.Eligible(all[1]) && all[2].Role == ThreadRole.Render && ThreadClassifier.Eligible(all[2]), "named main and render threads: " + all[1].Confidence + "% / " + all[2].Confidence + "%");
        Ok(all[3].Role == ThreadRole.Audio && all[4].Role == ThreadRole.Worker && all[5].Role == ThreadRole.Background && !ThreadClassifier.Eligible(all[3]) && !ThreadClassifier.Eligible(all[4]) && !ThreadClassifier.Eligible(all[5]), "audio, worker and background threads are never moved");
        List<ThreadInfo> w = new List<ThreadInfo>(new ThreadInfo[] { Th(1, "", 80, true), Th(2, "", 70, false) }); ThreadClassifier.Classify(w); Ok(w[0].Role == ThreadRole.Main && ThreadClassifier.Eligible(w[0]) && !ThreadClassifier.Eligible(w[1]), "without names: only the busy window owner counts as main");
        ThreadInfo idle = Th(1, "GameThread", 0.5, true); ThreadClassifier.Classify(new List<ThreadInfo>(new ThreadInfo[] { idle })); Ok(!ThreadClassifier.Eligible(idle), "an idle main thread gets no hint");

        // 4. planning
        Dictionary<string, int> noPins = new Dictionary<string, int>(); List<ThreadInfo> mr = new List<ThreadInfo>(new ThreadInfo[] { Th(2, "GameThread", 60, true), Th(3, "RenderThread 1", 40, false) }); ThreadClassifier.Classify(mr);
        Dictionary<int, double[]> sp = new Dictionary<int, double[]>(); sp[2] = new double[] { 60, .2, .1 }; sp[4] = new double[] { 40, .2, .1 }; CorePressure ok = Load(t, sp);
        Dictionary<int, ProcessorNumber> id = new Dictionary<int, ProcessorNumber>(); id[2] = ProcessorNumber.Of(0, 2); id[3] = ProcessorNumber.Of(0, 4);
        List<HintDecision> d = HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), noPins, 100, false); Ok(d.Count == 2 && d[0].Action == "leave" && d[1].Action == "leave", "healthy placement is left to Windows and Thread Director");
        Dictionary<string,int> driverPins = new Dictionary<string,int>(); driverPins["0:2"] = 1;
        Ok(DirectorPolicy.Away(true, 12, 14) && !DirectorPolicy.Away(true, 12, 12) && !DirectorPolicy.Away(false, 12, 14), "focus restore and opt out");
        uint[] targets = DirectorPolicy.Preferred(t, driverPins, true);
        Ok(targets != null && targets.Length == 6 && Array.IndexOf(targets, t.Find(0,2).SetId) < 0, "avoid reserved core zero, E-cores and driver core");
        Ok(HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), driverPins, 100, false)[0].Action == "leave", "pin avoidance is opt-in");
        HintDecision shift = HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), driverPins, 100, false, true)[0];
        Ok(shift.Action == "apply" && shift.Target.CoreKey != "0:2", "avoid a pinned driver even before a spike");
        for (int i = 1; i < 8; i++) driverPins["0:" + i] = 1;
        Ok(DirectorPolicy.Preferred(t, driverPins, true) == null, "insufficient cores keeps Windows placement");
        id[2] = ProcessorNumber.Of(0, 12); d = HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), noPins, 100, false); Ok(d[0].Action == "apply" && t.IsP(d[0].Target) && d[0].Target.CoreKey != "0:4", "main thread on an E-core: moved to " + (d[0].Target == null ? "?" : "LP" + d[0].Target.Number) + " (" + d[0].Reason + ")");
        d = HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), noPins, 100, true); Ok(d[0].Action == "wait", "no moves while the CPU is power or heat limited");
        sp[2] = new double[] { 90, 9, 2 }; CorePressure hot = Load(t, sp); id[2] = ProcessorNumber.Of(0, 2); d = HintPlanner.Plan(t, hot, mr, id, new Dictionary<int, HintState>(), noPins, 100, false); Ok(d[0].Action == "apply" && d[0].Target.Number != 2, "core busy with driver work: " + d[0].Reason);
        HintState hs = new HintState(); hs.Tid = 2; hs.AppliedAt = 90; Dictionary<int, HintState> held = new Dictionary<int, HintState>(); held[2] = hs; d = HintPlanner.Plan(t, hot, mr, id, held, noPins, 100, false); Ok(d[0].Action == "wait", "cooldown: not moved again within 30 s");
        sp[2] = new double[] { 20, 5.5, .1 }; CorePressure mild = Load(t, sp); hs.AppliedAt = 0; hs.Moves = 0; string a0 = HintPlanner.Plan(t, mild, mr, id, held, noPins, 100, false)[0].Action; hs.Moves = 4; string a4 = HintPlanner.Plan(t, mild, mr, id, held, noPins, 100, false)[0].Action;
        Ok(a0 == "apply" && a4 == "leave", "every earlier move raises the bar for the next one: " + a0 + " / " + a4);
        id[2] = ProcessorNumber.Of(0, 5); id[3] = ProcessorNumber.Of(0, 5); d = HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), noPins, 100, false); Ok(d[0].Action == "leave" && d[1].Action == "apply" && d[1].Target.Number != 5, "main and render on one core: only render moves");
        Dictionary<string, int> pins = new Dictionary<string, int>(); for (int i = 0; i < 8; i++) if (i != 6) pins["0:" + i] = 1; id[3] = ProcessorNumber.Of(0, 13); id[2] = ProcessorNumber.Of(0, 2); d = HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), pins, 100, false); Ok(d[1].Action == "apply" && d[1].Target.Number == 6, "cores with pinned device interrupts are avoided");
        d = HintPlanner.Plan(t, ok, mr, new Dictionary<int, ProcessorNumber>(), held, noPins, 100, false); Ok(d.Count == 1 && d[0].Action == "release", "a hint is released when its thread stops qualifying");
        id[2] = ProcessorNumber.Of(3, 9); Ok(HintPlanner.Plan(t, ok, mr, id, new Dictionary<int, HintState>(), noPins, 100, false)[0].Action == "leave", "an unknown processor group is never acted on");

        // 5. applying and undoing
        Fake f = new Fake(); f.Ideal[2] = ProcessorNumber.Of(0, 12); f.Born[2] = 20; HintSession s = new HintSession(77, t, f); ThreadInfo m = mr[0];
        Ok(s.Apply(m, t.Find(0, 6), "test", 0) && s.Rules[2].Original.Number == 12 && f.Ideal[2].Number == 6, "applied, read back, and the original is what Windows returned"); s.Apply(m, t.Find(0, 7), "again", 40); Ok(s.Rules[2].Original.Number == 12 && s.Rules[2].State.Moves == 1, "a second move keeps the first original");
        Ok(s.ReleaseAll("end") && f.Ideal[2].Number == 12 && s.Rules.Count == 0, "restored to the original");
        s.Apply(m, t.Find(0, 6), "x", 0); f.Ideal[2] = ProcessorNumber.Of(0, 3); Ok(s.ReleaseAll("end") && f.Ideal[2].Number == 3, "a value another program set later is kept");
        s.Apply(m, t.Find(0, 6), "x", 0); f.Born[2] = 999; int sets = f.Sets; Ok(s.ReleaseAll("end") && f.Sets == sets, "TID reuse: the new thread is not touched"); f.Born[2] = 20;
        f.Pid = 78; Ok(!s.Apply(m, t.Find(0, 6), "x", 0) && f.Sets == sets, "PID mismatch: nothing is set"); f.Pid = 77;
        f.Sticky = false; Ok(!s.Apply(m, t.Find(0, 5), "x", 0) && s.Rules.Count == 0 && s.Guard.Failures == 1, "set without effect is reported as a failure, never as success"); f.Sticky = true;
        f.Own = "own CPU sets"; Ok(!s.Apply(m, t.Find(0, 5), "x", 0) && s.Rules.Count == 0, "a thread with its own affinity is respected"); f.Own = "";
        s = new HintSession(77, t, f); f.OpenErr = 5; int o1 = f.Opens; s.Apply(m, t.Find(0, 5), "x", 0); s.Apply(m, t.Find(0, 5), "x", 0); ProcessorNumber q; string qq; s.Inspect(m, out q, out qq); Ok(s.Blocked && f.Opens == o1 + 1, "access denied once: no second attempt this session"); f.OpenErr = 0;
        s = new HintSession(77, t, f); f.SetErr = 87; for (int i = 0; i < 3; i++) s.Apply(m, t.Find(0, 5), "x", 0); Ok(s.Guard.Tripped && !s.Blocked, "three failed calls: fallback to Windows"); f.SetErr = 0;

        // 6. core 0 and the frame-time guard
        Core0Rule c0 = new Core0Rule(); CoreLoad quiet = new CoreLoad(); quiet.Dpc = .5; CoreLoad busy = new CoreLoad(); busy.Dpc = 7; bool any = false; for (int i = 0; i < 20; i++) any |= c0.Feed(quiet); Ok(!any && !c0.Excluded, "quiet core 0 stays available to the game");
        for (int i = 0; i < 3; i++) c0.Feed(busy); Ok(!c0.Excluded, "three busy samples are not enough"); c0.Feed(busy); Ok(c0.Excluded, "sustained interrupt load: core 0 is avoided"); for (int i = 0; i < 8; i++) c0.Feed(quiet); Ok(!c0.Excluded, "and given back when it is quiet again");
        RegressionGuard rg = new RegressionGuard(); for (int i = 0; i < 4; i++) rg.Window(6, false); for (int i = 0; i < 10; i++) rg.Window(i % 2 == 0 ? 9 : 6, true); Ok(!rg.Tripped, "single slow windows do not trip the guard"); for (int i = 0; i < 4; i++) rg.Window(8, true); Ok(rg.Tripped, "sustained worse frame times do: " + rg.Why);
        rg = new RegressionGuard(); for (int i = 0; i < 9; i++) rg.Window(20, true); Ok(!rg.Tripped, "no baseline, no verdict");

        Ok(KernelTrial.Settings.Length == 8 && KernelTrial.Valid(KernelTrial.Find("quantum"), "42") && !KernelTrial.Valid(KernelTrial.Find("quantum"), "99"), "kernel trial allowlist");
        KernelTrial.Journal trial = new KernelTrial.Journal { Id="mmcssLazy", Old="default", Target="1" }; Ok(KernelTrial.CanRestore(trial,"1") && KernelTrial.CanRestore(trial,"default") && !KernelTrial.CanRestore(trial,"2"), "trial restore only touches owned or original state");
        Ok(KernelTrial.Supported("26100") && !KernelTrial.Supported("99999"), "trial build allowlist");
        HashSet<string> deps=LauncherDependency.Evidence("FPSAimTrainer-Win64-Shipping",@"D:\Games\Kovaak\FPSAimTrainer.exe",null,null);
        Ok(LauncherDependency.Keep("steam",deps,false)&&LauncherDependency.Keep("steamwebhelper",deps,false)&&!LauncherDependency.Keep("EpicGamesLauncher",deps,false),"Kovaak protects Steam even outside a Steam library");
        deps=LauncherDependency.Evidence("FortniteClient-Win64-Shipping",@"D:\Custom\Fortnite.exe",null,null);Ok(LauncherDependency.Keep("EpicWebHelper",deps,false)&&!LauncherDependency.Keep("steam",deps,false),"Fortnite preserves Epic but not unrelated Steam");
        deps=LauncherDependency.Evidence("CustomGame",@"D:\Games\Game.exe",new string[]{"upc"},new string[]{"steam_api64.dll"});Ok(LauncherDependency.Keep("steam",deps,false)&&LauncherDependency.Keep("upc",deps,false)&&!LauncherDependency.Keep("EA Desktop",deps,false),"multiple launcher evidence from parent and SDK");
        Ok(LauncherDependency.Keep("steam",new HashSet<string>(),true)&&!LauncherDependency.Keep("notepad",new HashSet<string>(),true),"uncertain dependency keeps launcher, not arbitrary app");
        Ok(LauncherDependency.KnownStandalone("RobloxPlayerBeta",@"C:\Users\user\AppData\Local\Roblox\Versions\version-1\RobloxPlayerBeta.exe")&&!LauncherDependency.KnownStandalone("UnknownGame",@"C:\Games\UnknownGame.exe"),"known standalone Roblox is not mistaken for a store game");
        ThreadInfo wakeThread=Th(777,"GameThread",60,true); CpuLp wakeLp=t.Lps[0]; wakeThread.Wakeups.Add(new WakeupEvidence{Tid=777,Created=wakeThread.CreateTime,Cpu=wakeLp.Number,Count=40,MeanUs=900});
        Ok(HintPlanner.WakeDelayed(wakeThread,t,wakeLp.CoreKey),"ETW repeated ready delay accepted on matching core"); wakeThread.Wakeups[0].Created++;Ok(!HintPlanner.WakeDelayed(wakeThread,t,wakeLp.CoreKey),"ETW recycled thread identity rejected");
        CorePressure irqSample=new CorePressure();irqSample.Samples=12;foreach(CpuLp lp in t.Lps)irqSample.Avg[lp.Flat]=new CoreLoad{Busy=5,Dpc=0.1,Irq=0.1};
        // The helper is deliberately separate from Windows write operations. Incomplete counters never choose a target.
        Ok(!SystemTools.TryMeasureIrqForTest(t,new CorePressure(),1,0),"IRQ placement rejects incomplete sampling");
        Ok(SystemTools.TryMeasureIrqForTest(t,irqSample,1,0),"IRQ placement selects a quiet core on measured topology");
        // 7. metrics
        List<double> v = new List<double>(); for (int i = 1; i <= 1000; i++) v.Add(i); Ok(FrameStats.Pct(v, .99) == 990 && FrameStats.Pct(v, .5) == 500 && FrameStats.Pct(v, .999) == 999 && FrameStats.Pct(v, 1) == 1000, "nearest-rank percentiles");
        List<Frame> fr = new List<Frame>(); for (int i = 0; i < 1000; i++) { Frame x = new Frame(); x.Ms = i < 990 ? 4 : 20; fr.Add(x); } FrameStats fs = FrameStats.Of(fr); Ok(Near(fs.Fps, 1000 / 4.16, .01) && fs.P50 == 4 && fs.Stutters == 10 && Near(fs.Low1Mean, 50, .01) && !fs.Enough01, "average FPS, stutters, slowest 1%");
        string csv = "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInQPC,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,CPUStartQPC,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait,MsAnimationError,AnimationTime,MsFlipDelay,MsAllInputToPhotonLatency,MsClickToPhotonLatency\n";
        for (int i = 0; i < 6; i++) csv += "g.exe,5,0xA,DXGI,0,0,1,Hardware: Independent Flip," + (1000 + i) + ",NA,4.0,4,0.1,1,6.5,1,4,2.5,1.5,1,3,3.5,0,0,1,0," + (i == 0 ? "NA" : "12.5") + ",NA\n"; csv += "g.exe,5,0xB,DXGI,1,0,1,Composed: Flip,1009,NA,16.6,4,0.1,1,NA,1,4,2.5,1.5,1,3,3.5,0,0,1,0,NA,NA\nbroken line\n";
        List<Frame> pf = FrameCsv.Read(new StringReader(csv)); Ok(pf.Count == 6 && pf[0].Qpc == 1000 && pf[0].GpuBusy == 3.5 && double.IsNaN(pf[0].Input) && pf[1].Input == 12.5, "PresentMon 2.6 columns, busiest swap chain only");
        Ok(FrameCsv.Read(new StringReader("Application,ProcessID,SwapChainAddress,CPUStartTime,FrameTime,CPUBusy,CPUWait,GPULatency,GPUTime,GPUBusy,GPUWait,DisplayLatency,AllInputToPhotonLatency,ClickToPhotonLatency\ng,1,0xA,0,5,3,1,1,4,4,0,8,20,NA\n")).Count == 1 && FrameCsv.Read(new StringReader("x,y\n1,2\n")).Count == 0 && FrameCsv.Read(new StringReader("")).Count == 0, "--v2_metrics names, unknown files and empty files");
        List<double> A = new List<double>(new double[] { 10, 11, 10, 12, 11, 10 }), B = new List<double>(new double[] { 9, 10, 9.1, 10.9, 10, 9 }); Comparison cp = Stats.Paired(A, B, true); Ok(cp.Verdict == "B is better" && Near(cp.Diff, -1, .02) && cp.Hi < 0, "paired comparison " + cp.Lo.ToString("0.00") + ".." + cp.Hi.ToString("0.00"));
        Ok(Stats.Paired(A.GetRange(0, 3), B.GetRange(0, 3), true).Verdict.StartsWith("not enough"), "three runs are never called a result"); Ok(Stats.Welch(A, new List<double>(new double[] { 10.2, 10.9, 10.3, 11.6, 10.8 }), true).Verdict == "no clear difference", "noise is called noise");
        bool[] od = Stats.Order(8, 5); bool bal = od.Length == 16; for (int i = 0; i < 16; i += 2) if (od[i] == od[i + 1]) bal = false; Ok(bal, "random order is balanced in pairs"); Ok(LatencyDriver.Bin(0) == 0 && LatencyDriver.Bin(1e9) == 95, "latency histogram bounds");
    }

    // ---- the old declaration, kept here to prove what it did
    [StructLayout(LayoutKind.Sequential)] struct OldPn { public byte Group, Number; public ushort Reserved; }
    [DllImport("kernel32.dll", EntryPoint = "SetThreadIdealProcessorEx", SetLastError = true)] static extern bool OldSet(IntPtr h, ref OldPn p, out OldPn prev);
    [DllImport("kernel32.dll", EntryPoint = "SetThreadIdealProcessorEx", SetLastError = true)] static extern bool NewSet(IntPtr h, ref ProcessorNumber p, out ProcessorNumber prev);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint a, bool i, uint t); [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h); [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern int SetThreadDescription(IntPtr h, [MarshalAs(UnmanagedType.LPWStr)] string s); [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    static void Game()
    {
        string[] n = { "GameThread", "RenderThread 1", "", "Background Worker" }; DateTime end = DateTime.Now.AddSeconds(90);
        for (int i = 0; i < n.Length; i++) { string nm = n[i]; int k = i; Thread t = new Thread(delegate() { if (nm.Length > 0) SetThreadDescription(GetCurrentThread(), nm); double x = 0; while (DateTime.Now < end) { long q = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000 * (3 + k); while (Stopwatch.GetTimestamp() < q) x += Math.Sqrt(q); Thread.Sleep(5); } }); t.IsBackground = true; t.Start(); }
        Console.WriteLine("game up"); Thread.Sleep(90000);
    }
    static void Real()
    {
        CpuTopology t = CpuTopology.Read(); Console.WriteLine("this PC: " + t.Summary() + (t.Trusted ? "" : " NOT TRUSTED " + t.Why)); Ok(t.Trusted && t.Lps.Count == Environment.ProcessorCount, "real topology: both calls agree and match the processor count");
        uint tid = GetCurrentThreadId(); Thread.BeginThreadAffinity(); int last = t.Lps[t.Lps.Count - 1].Number;
        IntPtr old = OpenThread(0x0400 | 0x0800, false, tid), good = OpenThread(0x0020 | 0x0800, false, tid);
        OldPn op = new OldPn(); op.Number = (byte)last; OldPn oprev; bool r1 = OldSet(good, ref op, out oprev); int e1 = Marshal.GetLastWin32Error(); Ok(!r1 && e1 == 87, "old struct layout: Windows refuses it (error " + e1 + ")");
        ProcessorNumber np = ProcessorNumber.Of(0, last), nprev; bool r2 = NewSet(old, ref np, out nprev); int e2 = Marshal.GetLastWin32Error(); Ok(!r2 && e2 == 5, "old access rights 0x0C00: Windows refuses them (error " + e2 + ")");
        CloseHandle(old); CloseHandle(good);
        WinThreadApi api = new WinThreadApi(); int err; IntPtr h = api.Open((int)tid, true, out err); ProcessorNumber was, prev, back; string why; long born;
        Ok(h != IntPtr.Zero && api.Owner(h) == Process.GetCurrentProcess().Id && api.Created(h, out born) && born > 0, "minimum rights allow owner and creation time"); Ok(api.GetIdeal(h, out was, out err) && api.SetIdeal(h, np, out prev, out err) && api.GetIdeal(h, out back, out err) && back.Same(np) && prev.Same(was), "set, previous value and read-back: " + was + " -> " + np);
        Ok(api.SetIdeal(h, was, out prev, out err) && prev.Same(np), "restored"); Ok(!api.Restricted(h, t, out why), "a normal thread is not restricted " + why); SetThreadDescription(GetCurrentThread(), "GameThread"); Ok(api.Name(h) == "GameThread" && api.Cycles(h) > 0, "thread name and cycles readable with limited rights"); api.Close(h);
        List<ThreadStat> mine = ThreadSnapshot.Of(Process.GetCurrentProcess().Id); long start = Process.GetCurrentProcess().StartTime.ToFileTimeUtc(); bool found = false; foreach (ThreadStat s in mine) if (s.Tid == (int)tid) found = true;
        Ok(found && Math.Abs(mine.Count - Process.GetCurrentProcess().Threads.Count) <= 3 && Math.Abs(mine[0].ProcessCreateTime - start) < 10000, "thread snapshot without handles matches .NET (" + mine.Count + " threads)");

        // cost: one system call against the performance counters the old code read
        CorePressure p = new CorePressure(); p.Sample(t); Thread.Sleep(300); Stopwatch sw = Stopwatch.StartNew(); for (int i = 0; i < 20; i++) p.Sample(t); double a = sw.Elapsed.TotalMilliseconds / 20; Ok(p.Samples > 0 && p.Now.Count == t.Lps.Count, "per-core load, DPC and interrupt time");
        try
        {
            List<PerformanceCounter> pcs = new List<PerformanceCounter>(); foreach (string c in new string[] { "% Processor Time", "% DPC Time", "% Interrupt Time" }) for (int i = 0; i < t.Lps.Count; i++) { PerformanceCounter pc = new PerformanceCounter("Processor Information", c, "0," + t.Lps[i].Number, true); pc.NextValue(); pcs.Add(pc); }
            sw.Restart(); for (int i = 0; i < 3; i++) foreach (PerformanceCounter pc in pcs) pc.NextValue(); double b = sw.Elapsed.TotalMilliseconds / 3; Console.WriteLine("MEASURED per-core sampling on this runner (" + t.Lps.Count + " processors): " + a.ToString("0.000") + " ms now, " + b.ToString("0.0") + " ms with " + pcs.Count + " performance counters before");
        }
        catch (Exception ex) { Console.WriteLine("performance counters not available here: " + ex.Message); }

        // a stand-in game: named busy threads, one of them forced onto the most interrupt-loaded choice by us
        ProcessStartInfo si = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--game"); si.UseShellExecute = false; si.RedirectStandardOutput = true; si.CreateNoWindow = true;
        using (Process g = Process.Start(si))
        {
            g.StandardOutput.ReadLine(); CorePressure cp = new CorePressure(); Director d = new Director(g.Id, SchedMode.Adaptive, t, cp, api, null); d.Diagnostics = true;
            // put main and render on the same core so there is something to fix
            int main = 0, ren = 0; for(int attempt=0;attempt<20&&(main==0||ren==0);attempt++){ Thread.Sleep(500); List<ThreadStat> st = ThreadSnapshot.Of(g.Id); foreach (ThreadStat s in st) { IntPtr x = api.Open(s.Tid, true, out err); if (x == IntPtr.Zero) continue; string n = api.Name(x); if (n == "GameThread") main = s.Tid; if (n.StartsWith("Render")) ren = s.Tid; if (n == "GameThread" || n.StartsWith("Render")) { ProcessorNumber z; api.SetIdeal(x, ProcessorNumber.Of(0, 0), out z, out err); } api.Close(x); }}
            bool roles = false, rr = false;
            for (int i = 0; i < 20; i++) { cp.Sample(t); d.Pass(ThreadSnapshot.Of(g.Id), false); foreach(DiagRow row in d.Rows) { if(row.Tid==main&&row.Role=="Main")roles=true; if(row.Tid==ren&&row.Role=="Render")rr=true; } if(i>=8&&roles&&rr)break; Thread.Sleep(1500); }
            Console.WriteLine("director: " + d.State + ", " + d.CostMs.ToString("0.00") + " ms per pass"); foreach (DiagRow r in d.Rows) Console.WriteLine("   " + r.Tid + " " + r.Role + " '" + r.Name + "' " + r.Cpu.ToString("0") + "% conf " + r.Confidence + " " + r.Original + "->" + r.Applied + " " + r.Reason); foreach (HintEvent e in d.Hints.Events) Console.WriteLine("   event " + e.Tid + " " + e.What + " " + e.Reason + " " + e.Error);
            Ok(main!=0 && ren!=0 && roles && rr, "a real process: main and render thread recognised by name"); Ok(!d.Hints.Blocked && d.Hints.Guard.Failures == 0, "no failed calls");
            bool had = d.Hints.Rules.Count > 0; Ok(d.Hints.ReleaseAll("test end") && d.Hints.Rules.Count == 0, "everything released (" + (had ? "a hint was active" : "Windows' placement was good enough") + ")");
            // whole ThreadBoost session including the CPU-set rules
            Booster.Mode = SchedMode.Corrected; Booster.Diagnostics = true; Booster.Start(g.ProcessName, g.Id); for (int i = 0; i < 9; i++) { Booster.Tick(0); Thread.Sleep(1000); } Console.WriteLine(Booster.DirectorStatus()); Ok(Booster.CostText().Length > 0, "ThreadBoost's own cost: " + Booster.CostText()); Booster.PauseHints(true); Ok(!Booster.HintsActive, "comparison pause releases every hint"); Booster.PauseHints(false); Booster.Stop(); Ok(!Booster.Active && !Booster.HintsActive, "stopped and restored");
            try { g.Kill(); } catch { }
        }
        List<ThreadStat> gone = ThreadSnapshot.Of(999999); Ok(gone.Count == 0, "an unknown process gives no threads");
    }
    static int Main(string[] a)
    {
        if (a.Length > 0 && a[0] == "--game") { Game(); return 0; }
        try { Pure(); if (!(a.Length > 0 && a[0] == "--pure")) Real(); } catch (Exception ex) { Console.WriteLine("FAIL " + ex); fail++; }
        Console.WriteLine(fail == 0 ? "scheduler tests OK" : fail + " test(s) failed"); return fail == 0 ? 0 : 1;
    }
}
