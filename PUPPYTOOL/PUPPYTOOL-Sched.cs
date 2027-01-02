// PUPPYTOOL-Sched.cs - ThreadBoost 2.0: CPU topology, thread telemetry, thread classification, hint planning (C# 5).
//
// What it does: gives a game's main / render thread a soft "ideal processor" hint, and only when there is evidence that
// the core Windows picked is a bad one (an E-core, a core busy with interrupts, a core shared with the other critical
// thread). Everything else is left to Windows and Intel Thread Director.
//
// What it never does: read, write or inject into a game's memory; hard affinity; realtime priority; retry against a
// protected process. The first "access denied" on a game ends thread hints for that whole session. Games that run with
// an anti-cheat are skipped unless the user switches them on.
//
// Everything that decides something is a pure class (CpuTopology.Parse, ThreadClassifier, HintPlanner, Core0Rule,
// RegressionGuard) so ci/SchedTest.cs can check it without a game. The Windows calls sit behind IThreadApi.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// ================================================================ native layouts
// winnt.h: typedef struct _PROCESSOR_NUMBER { WORD Group; BYTE Number; BYTE Reserved; }
// Until 3.47.1 this was declared as byte Group, byte Number, ushort Reserved. Same size, wrong fields: LP 4 was sent as
// "group 1024, LP 0" (refused by Windows) and every read came back as LP 0. ci/SchedTest.cs checks size and offsets.
[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct ProcessorNumber
{
    public ushort Group; public byte Number; public byte Reserved;
    public static ProcessorNumber Of(int group, int number) { ProcessorNumber p = new ProcessorNumber(); p.Group = checked((ushort)group); p.Number = checked((byte)number); return p; }
    public bool Same(ProcessorNumber o) { return Group == o.Group && Number == o.Number; }
    public override string ToString() { return Group == 0 ? "LP" + Number : "G" + Group + "/LP" + Number; }
}

// ================================================================ topology
sealed class CpuLp
{
    public uint SetId; public int Group, Number, Core, Llc, Numa, Eff; public bool Parked, Allocated, Reserved;
    public int SmtIndex, SmtCount = 1;                       // 0 = first thread of its core
    public string CoreKey { get { return Group + ":" + Core; } }
    public int Flat { get { return Group * 64 + Number; } }  // index used in logs; never used to build a mask
}

sealed class CpuTopology
{
    public readonly List<CpuLp> Lps = new List<CpuLp>();
    public bool Hybrid, Trusted; public string Why = ""; public int MaxEff, MinEff, Groups = 1, Cores, PCores, ECores;

    // buffer returned by GetSystemCpuSetInformation (SYSTEM_CPU_SET_INFORMATION records)
    public static CpuTopology Parse(byte[] b, int len)
    {
        CpuTopology t = new CpuTopology(); int off = 0;
        while (off + 20 <= len)
        {
            int size = BitConverter.ToInt32(b, off);
            if (size < 20 || off + size > len) break;                       // never trust a record that runs past the buffer
            if (BitConverter.ToInt32(b, off + 4) == 0)
            {
                CpuLp l = new CpuLp(); l.SetId = BitConverter.ToUInt32(b, off + 8); l.Group = BitConverter.ToUInt16(b, off + 12);
                l.Number = b[off + 14]; l.Core = b[off + 15]; l.Llc = b[off + 16]; l.Numa = b[off + 17]; l.Eff = b[off + 18];
                byte f = b[off + 19]; l.Parked = (f & 1) != 0; l.Allocated = (f & 2) != 0; l.Reserved = (f & 8) != 0;
                if (l.Number < 64) t.Lps.Add(l);
            }
            off += size;
        }
        t.Finish(); return t;
    }
    void Finish()
    {
        if (Lps.Count == 0) { Why = "Windows returned no CPU sets"; return; }
        Dictionary<string, List<CpuLp>> cores = new Dictionary<string, List<CpuLp>>(); HashSet<int> groups = new HashSet<int>();
        MaxEff = -1; MinEff = 256;
        foreach (CpuLp l in Lps)
        {
            List<CpuLp> c; if (!cores.TryGetValue(l.CoreKey, out c)) { c = new List<CpuLp>(); cores[l.CoreKey] = c; }
            c.Add(l); groups.Add(l.Group); MaxEff = Math.Max(MaxEff, l.Eff); MinEff = Math.Min(MinEff, l.Eff);
        }
        Hybrid = MaxEff != MinEff; Groups = groups.Count; Cores = cores.Count;
        foreach (List<CpuLp> c in cores.Values)
        {
            c.Sort(delegate(CpuLp x, CpuLp y) { return x.Number.CompareTo(y.Number); });
            for (int i = 0; i < c.Count; i++) { c[i].SmtIndex = i; c[i].SmtCount = c.Count; }
            if (c[0].Eff == MaxEff) PCores++; else ECores++;
        }
        Trusted = true;
    }
    // Second opinion from GetLogicalProcessorInformationEx(RelationProcessorCore): both must agree on which logical
    // processors share a core, or no hint is given on this PC.
    public void CrossCheck(byte[] b, int len)
    {
        int off = 0, seen = 0;
        while (off + 32 <= len)
        {
            int rel = BitConverter.ToInt32(b, off), size = BitConverter.ToInt32(b, off + 4);
            if (size < 32 || off + size > len) break;
            if (rel == 0)
            {
                int eff = b[off + 9], gc = BitConverter.ToUInt16(b, off + 30); string key = null;
                for (int g = 0; g < gc && off + 32 + g * 16 + 16 <= off + size; g++)
                {
                    ulong mask = BitConverter.ToUInt64(b, off + 32 + g * 16); int group = BitConverter.ToUInt16(b, off + 40 + g * 16);
                    for (int n = 0; n < 64; n++)
                    {
                        if ((mask & (1UL << n)) == 0) continue;
                        CpuLp l = Find(group, n); if (l == null) { Trusted = false; Why = "the two Windows topology calls list different processors"; return; }
                        seen++;
                        if (key == null) key = l.CoreKey; else if (key != l.CoreKey) { Trusted = false; Why = "the two Windows topology calls disagree about SMT siblings"; return; }
                        if (l.Eff != eff) { Trusted = false; Why = "the two Windows topology calls disagree about P-cores and E-cores"; return; }
                    }
                }
            }
            off += size;
        }
        if (seen != Lps.Count) { Trusted = false; Why = "the two Windows topology calls list a different number of processors"; }
    }
    public CpuLp Find(int group, int number) { foreach (CpuLp l in Lps) if (l.Group == group && l.Number == number) return l; return null; }
    public CpuLp Find(ProcessorNumber p) { return Find(p.Group, p.Number); }
    public bool IsP(CpuLp l) { return l.Eff == MaxEff; }
    // one entry per physical P-core: its first logical processor (hints go there, never to an SMT sibling)
    public List<CpuLp> PCoreHeads() { List<CpuLp> o = new List<CpuLp>(); foreach (CpuLp l in Lps) if (IsP(l) && l.SmtIndex == 0) o.Add(l); return o; }
    public string Summary()
    {
        if (Lps.Count == 0) return "unknown";
        bool smt = false; foreach (CpuLp l in Lps) if (l.SmtCount > 1) smt = true;
        return (Hybrid ? PCores + " P-cores + " + ECores + " E-cores" : Cores + " cores") + ", " + Lps.Count + " logical processors, " + (smt ? "Hyper-Threading on" : "Hyper-Threading off") + (Groups > 1 ? ", " + Groups + " processor groups" : "");
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemCpuSetInformation(byte[] info, uint len, out uint ret, IntPtr proc, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetLogicalProcessorInformationEx(int rel, byte[] info, ref uint len);
    static CpuTopology cur; static readonly object gate = new object();
    public static CpuTopology Current { get { lock (gate) { if (cur == null) cur = Read(); return cur; } } }
    public static CpuTopology Read()
    {
        try
        {
            uint len; GetSystemCpuSetInformation(null, 0, out len, IntPtr.Zero, 0);
            if (len == 0) { CpuTopology none = new CpuTopology(); none.Why = "GetSystemCpuSetInformation is not available"; return none; }
            byte[] b = new byte[len]; if (!GetSystemCpuSetInformation(b, len, out len, IntPtr.Zero, 0)) { CpuTopology none = new CpuTopology(); none.Why = "GetSystemCpuSetInformation failed (" + Marshal.GetLastWin32Error() + ")"; return none; }
            CpuTopology t = Parse(b, (int)Math.Min(len, (uint)b.Length));
            uint l2 = 0; GetLogicalProcessorInformationEx(0, null, ref l2);
            if (l2 > 0) { byte[] c = new byte[l2]; if (GetLogicalProcessorInformationEx(0, c, ref l2)) t.CrossCheck(c, (int)Math.Min(l2, (uint)c.Length)); }
            return t;
        }
        catch (Exception ex) { CpuTopology none = new CpuTopology(); none.Why = ex.Message; return none; }
    }
}

// ================================================================ per-core load, DPC and interrupt time
// One NtQuerySystemInformation call for all logical processors. Replaces about 100 performance counters (each NextValue
// collects the whole "Processor Information" category), which was the most expensive thing ThreadBoost did in a game.
sealed class CoreLoad { public double Busy, Dpc, Irq; }
sealed class CorePressure
{
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, byte[] buf, int len, out int ret);
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformationEx(int cls, ref ushort group, int inLen, byte[] buf, int len, out int ret);
    public const int Window = 12;
    readonly Dictionary<int, long[]> last = new Dictionary<int, long[]>();
    readonly Dictionary<int, Queue<CoreLoad>> hist = new Dictionary<int, Queue<CoreLoad>>();
    public readonly Dictionary<int, CoreLoad> Now = new Dictionary<int, CoreLoad>(), Avg = new Dictionary<int, CoreLoad>();
    public int Samples; public string Error = "";

    public bool Sample(CpuTopology t)
    {
        bool any = false; HashSet<int> groups = new HashSet<int>(); foreach (CpuLp l in t.Lps) groups.Add(l.Group);
        foreach (int g in groups)
        {
            byte[] b = new byte[48 * 64]; int ret, st;
            if (t.Groups <= 1) st = NtQuerySystemInformation(8, b, b.Length, out ret);
            else { ushort gg = (ushort)g; st = NtQuerySystemInformationEx(8, ref gg, 2, b, b.Length, out ret); }
            if (st != 0) { Error = "per-core times unavailable (0x" + st.ToString("X8") + ")"; continue; }
            if (Feed(g, b, ret)) any = true;
        }
        if (any) Samples++;
        return any;
    }
    // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION: idle, kernel (includes idle), user, dpc, interrupt (100 ns), count
    public bool Feed(int group, byte[] b, int len)
    {
        bool any = false;
        for (int i = 0; i * 48 + 48 <= len && i < 64; i++)
        {
            long[] v = new long[5]; for (int k = 0; k < 5; k++) v[k] = BitConverter.ToInt64(b, i * 48 + k * 8);
            int id = group * 64 + i; long[] p;
            if (last.TryGetValue(id, out p))
            {
                double total = (v[1] - p[1]) + (v[2] - p[2]);
                if (total > 0)
                {
                    CoreLoad c = new CoreLoad();
                    c.Busy = Clamp(100.0 * (total - (v[0] - p[0])) / total); c.Dpc = Clamp(100.0 * (v[3] - p[3]) / total); c.Irq = Clamp(100.0 * (v[4] - p[4]) / total);
                    Now[id] = c; Queue<CoreLoad> q; if (!hist.TryGetValue(id, out q)) { q = new Queue<CoreLoad>(); hist[id] = q; }
                    q.Enqueue(c); while (q.Count > Window) q.Dequeue();
                    CoreLoad a = new CoreLoad(); foreach (CoreLoad x in q) { a.Busy += x.Busy / q.Count; a.Dpc += x.Dpc / q.Count; a.Irq += x.Irq / q.Count; }
                    Avg[id] = a; any = true;
                }
            }
            last[id] = v;
        }
        return any;
    }
    static double Clamp(double v) { return v < 0 ? 0 : v > 100 ? 100 : v; }
    // worst sibling counts: a thread shares its core with whatever runs on the other half
    public CoreLoad Core(CpuTopology t, string key, bool avg)
    {
        CoreLoad m = new CoreLoad(); Dictionary<int, CoreLoad> d = avg ? Avg : Now;
        foreach (CpuLp l in t.Lps) { CoreLoad c; if (l.CoreKey == key && d.TryGetValue(l.Flat, out c)) { m.Busy = Math.Max(m.Busy, c.Busy); m.Dpc = Math.Max(m.Dpc, c.Dpc); m.Irq = Math.Max(m.Irq, c.Irq); } }
        return m;
    }
}

// ================================================================ thread telemetry without opening the game
// SystemProcessInformation: CPU time, creation time, context switches and priority of every thread, no handle needed.
// (The old code used .NET's ProcessThread, which opened a query handle to every thread of the game every 5 seconds.)
sealed class ThreadStat { public int Tid, Pid, Priority, BasePriority; public long CpuTicks, CreateTime, ProcessCreateTime; public uint Switches; }
static class ThreadSnapshot
{
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, byte[] buf, int len, out int ret);
    static byte[] buf = new byte[1 << 20];
    public static List<ThreadStat> Of(int pid)
    {
        lock (typeof(ThreadSnapshot))
        {
            for (int i = 0; i < 6; i++)
            {
                int ret, st = NtQuerySystemInformation(5, buf, buf.Length, out ret);
                if (st == unchecked((int)0xC0000004)) { buf = new byte[Math.Max(buf.Length * 2, ret + 65536)]; continue; }
                return st == 0 ? Parse(buf, ret, pid) : new List<ThreadStat>();
            }
            return new List<ThreadStat>();
        }
    }
    // x64 offsets: SYSTEM_PROCESS_INFORMATION is 256 bytes, then 80 bytes per thread
    public static List<ThreadStat> Parse(byte[] b, int len, int pid)
    {
        List<ThreadStat> o = new List<ThreadStat>(); int off = 0;
        while (off + 256 <= len)
        {
            int next = BitConverter.ToInt32(b, off), n = BitConverter.ToInt32(b, off + 4); long id = BitConverter.ToInt64(b, off + 0x50);
            if (id == pid)
            {
                long pc = BitConverter.ToInt64(b, off + 0x20);
                for (int i = 0; i < n && off + 256 + i * 80 + 80 <= len; i++)
                {
                    int p = off + 256 + i * 80; ThreadStat s = new ThreadStat(); s.Pid = pid; s.ProcessCreateTime = pc;
                    s.CpuTicks = BitConverter.ToInt64(b, p) + BitConverter.ToInt64(b, p + 8); s.CreateTime = BitConverter.ToInt64(b, p + 16);
                    s.Tid = (int)BitConverter.ToInt64(b, p + 48); s.Priority = BitConverter.ToInt32(b, p + 56); s.BasePriority = BitConverter.ToInt32(b, p + 60); s.Switches = BitConverter.ToUInt32(b, p + 64);
                    o.Add(s);
                }
                return o;
            }
            if (next <= 0) break; off += next;
        }
        return o;
    }
}

// ================================================================ classification
enum ThreadRole { Unknown, Main, Render, Worker, Background, Audio }
sealed class ThreadInfo
{
    public int Tid; public long CreateTime; public string Name = ""; public bool OwnsWindow; public int BasePriority;
    public readonly Queue<double> Cpu = new Queue<double>();   // % of one logical processor, newest last
    public double SwitchesPerSec; public ulong Cycles, CycleDelta;
    public List<WakeupEvidence> Wakeups = new List<WakeupEvidence>();
    public ThreadRole Role = ThreadRole.Unknown; public int Confidence; public string Evidence = "";
    public const int Window = 12;
    public void Add(double pct) { Cpu.Enqueue(pct); while (Cpu.Count > Window) Cpu.Dequeue(); }
    public double Mean { get { if (Cpu.Count == 0) return 0; double s = 0; foreach (double d in Cpu) s += d; return s / Cpu.Count; } }
    public double Last { get { double r = 0; foreach (double d in Cpu) r = d; return r; } }
    public int BusySamples(double min) { int n = 0; foreach (double d in Cpu) if (d >= min) n++; return n; }
}
static class ThreadClassifier
{
    // CPU use alone never names a thread: without a thread name or the game's window the score stops at 45, below the
    // 60 a hint needs. Names come from GetThreadDescription (a kernel attribute the engine sets itself).
    public const int UnprovenCap = 45, Needed = 60;
    static readonly string[] MainN = { "gamethread", "mainthread", "main thread", "unitymain", "game thread", "main" };
    static readonly string[] RenderN = { "renderthread", "render thread", "rhithread", "rhi thread", "rhisubmission", "rhi submission", "unitygfxdeviceworker", "d3d submission", "submission thread", "gfx", "render" };
    static readonly string[] AudioN = { "audio", "xaudio", "wasapi", "fmod", "wwise", "sound", "mmdevice" };
    static readonly string[] BackN = { "background", "async", "stream", "loading", "pool", "http", "log", "crash", "telemetry", "network", "watchdog", "io " };
    static readonly string[] WorkN = { "worker", "taskgraph", "task graph", "job", "foreground" };
    static bool Any(string n, string[] l) { foreach (string x in l) if (n.IndexOf(x, StringComparison.Ordinal) >= 0) return true; return false; }

    public static void Classify(List<ThreadInfo> all)
    {
        List<ThreadInfo> byLoad = new List<ThreadInfo>(all); byLoad.Sort(delegate(ThreadInfo a, ThreadInfo b) { return b.Mean.CompareTo(a.Mean); });
        for (int i = 0; i < byLoad.Count; i++) One(byLoad[i], i);
        // only one main thread: a named one beats the window owner (Unreal's GameThread owns the window as well)
        ThreadInfo best = null; foreach (ThreadInfo t in all) if (t.Role == ThreadRole.Main && (best == null || t.Confidence > best.Confidence || (t.Confidence == best.Confidence && t.Mean > best.Mean))) best = t;
        foreach (ThreadInfo t in all) if (t.Role == ThreadRole.Main && t != best) { t.Role = ThreadRole.Unknown; t.Confidence = Math.Min(t.Confidence, UnprovenCap); t.Evidence += "; another thread is the better match for the main thread"; }
    }
    static void One(ThreadInfo t, int rank)
    {
        string n = (t.Name ?? "").ToLowerInvariant(); List<string> ev = new List<string>(); int score = 0; ThreadRole r = ThreadRole.Unknown;
        // audio and background first: "AudioMixerRenderThread" and "BackgroundWorker" contain other keywords too
        if (n.Length > 0 && Any(n, AudioN)) { r = ThreadRole.Audio; score = 80; ev.Add("named '" + t.Name + "'"); }
        else if (n.Length > 0 && Any(n, BackN)) { r = ThreadRole.Background; score = 70; ev.Add("named '" + t.Name + "'"); }
        else if (n.Length > 0 && Any(n, RenderN)) { r = ThreadRole.Render; score = 60; ev.Add("named '" + t.Name + "'"); }
        else if (n.Length > 0 && Any(n, WorkN)) { r = ThreadRole.Worker; score = 60; ev.Add("named '" + t.Name + "'"); }
        else if (n.Length > 0 && Any(n, MainN)) { r = ThreadRole.Main; score = 60; ev.Add("named '" + t.Name + "'"); }
        if (t.OwnsWindow && (r == ThreadRole.Unknown || r == ThreadRole.Main)) { r = ThreadRole.Main; score += score > 0 ? 15 : 60; ev.Add("owns the game window"); }
        bool named = score > 0; int sustained = t.BusySamples(10);
        if (sustained >= 3) { score += 10; ev.Add("busy in " + sustained + " of " + t.Cpu.Count + " samples"); }
        if (rank < 3 && t.Mean >= 10) { score += 8; ev.Add("one of the 3 busiest threads"); }
        if (t.SwitchesPerSec >= 30 && t.SwitchesPerSec <= 4000 && t.Mean >= 5) { score += 4; ev.Add("wakes " + t.SwitchesPerSec.ToString("0", CultureInfo.InvariantCulture) + "x/s"); }
        if (t.BasePriority >= 15) { r = r == ThreadRole.Unknown ? ThreadRole.Audio : r; ev.Add("time-critical priority " + t.BasePriority); if (r == ThreadRole.Audio) score = Math.Max(score, 60); }
        if (!named && r != ThreadRole.Audio) { score = Math.Min(score, UnprovenCap); if (ev.Count > 0) ev.Add("no name and no window, so its job is not proven"); }
        t.Role = r; t.Confidence = Math.Max(0, Math.Min(98, score)); t.Evidence = ev.Count == 0 ? "idle" : string.Join(", ", ev.ToArray());
    }
    // main and render only. Workers are meant to float: pinning one takes a choice away from Intel Thread Director.
    public static bool Eligible(ThreadInfo t) { return (t.Role == ThreadRole.Main || t.Role == ThreadRole.Render) && t.Confidence >= Needed && t.BasePriority < 15 && t.BusySamples(5) >= 3; }
}

// ================================================================ planning
sealed class HintState { public int Tid; public string Core = ""; public double AppliedAt = -1e9; public int Moves, BadSamples; }
sealed class HintDecision { public int Tid; public string Action = "leave"; public CpuLp Target; public string Reason = ""; }
static class HintPlanner
{
    public const double DpcHot = 5, IrqHot = 3, Advantage = 25, MovePenalty = 15, CooldownSec = 30; public const int BadNeeded = 2, MaxHints = 2;
    // lower is better. Averages, not one noisy sample. pinned = devices whose interrupts are fixed to that core.
    // Core 0 only loses a tie: Windows runs part of its own housekeeping there.
    public static double Score(CorePressure p, CpuTopology t, string key, int pinned) { CoreLoad c = p.Core(t, key, true); return c.Busy * 0.6 + c.Dpc * 8 + c.Irq * 10 + pinned * 12 + (key == "0:0" ? 5 : 0); }
    public static bool WakeDelayed(ThreadInfo thread,CpuTopology topo,string core)
    {
        long n=0;double sum=0;foreach(WakeupEvidence e in thread.Wakeups){CpuLp lp=topo.Find(0,e.Cpu);if(e.Tid!=thread.Tid||e.Created!=thread.CreateTime||lp==null||lp.CoreKey!=core||e.Count<=0)continue;n+=e.Count;sum+=e.MeanUs*e.Count;}
        return n>=30&&sum/n>=500; // conservative candidate: actual ready-to-run delay, not input latency
    }
    static bool Bad(CorePressure p, CpuTopology t, string key, out string why)
    {
        CoreLoad a = p.Core(t, key, true); why = "";
        if (a.Dpc >= DpcHot) why = "driver work (DPC " + a.Dpc.ToString("0.0", CultureInfo.InvariantCulture) + "%)";
        else if (a.Irq >= IrqHot) why = "interrupts (" + a.Irq.ToString("0.0", CultureInfo.InvariantCulture) + "%)";
        return why.Length > 0;
    }
    // ideal: what Windows has now for each eligible thread. held: hints we applied. now: seconds. frozen: throttling.
    public static List<HintDecision> Plan(CpuTopology t, CorePressure p, List<ThreadInfo> threads, Dictionary<int, ProcessorNumber> ideal, Dictionary<int, HintState> held, Dictionary<string, int> pinned, double now, bool frozen, bool avoidPins = false)
    {
        List<HintDecision> o = new List<HintDecision>();
        List<ThreadInfo> el = new List<ThreadInfo>(); foreach (ThreadInfo x in threads) if (ThreadClassifier.Eligible(x) && ideal.ContainsKey(x.Tid)) el.Add(x);
        el.Sort(delegate(ThreadInfo a, ThreadInfo b) { int c = (a.Role == ThreadRole.Main ? 0 : 1).CompareTo(b.Role == ThreadRole.Main ? 0 : 1); return c != 0 ? c : b.Mean.CompareTo(a.Mean); });
        if (el.Count > MaxHints) el.RemoveRange(MaxHints, el.Count - MaxHints);
        HashSet<int> keep = new HashSet<int>(); foreach (ThreadInfo x in el) keep.Add(x.Tid);
        foreach (HintState h in held.Values) if (!keep.Contains(h.Tid)) o.Add(Dec(h.Tid, "release", null, "no longer a busy main or render thread"));
        HashSet<string> taken = new HashSet<string>();
        foreach (ThreadInfo x in el)
        {
            CpuLp at = t.Find(ideal[x.Tid]); HintState h; held.TryGetValue(x.Tid, out h); string why = "";
            if (at == null) { o.Add(Dec(x.Tid, "leave", null, "Windows reports a processor this PC does not have")); continue; }
            bool bad = false;
            if (t.Hybrid && !t.IsP(at)) { bad = true; why = "its ideal processor is an E-core"; }
            else if (at.Reserved) { bad = true; why = "its ideal core is reserved"; }
            else if (avoidPins && pinned.ContainsKey(at.CoreKey)) { bad = true; why = "its core has a configured device interrupt"; }
            else if (taken.Contains(at.CoreKey)) { bad = true; why = "it shares a core with the main thread"; }
            else if (Bad(p, t, at.CoreKey, out why)) { bad = true; why = "its core is busy with " + why; }
            else if(WakeDelayed(x,t,at.CoreKey)&& p.Core(t,at.CoreKey,true).Busy>=55){bad=true;why="ETW measured repeated ready-to-run delay on this busy core";}
            if (!bad) { if (h != null) h.BadSamples = 0; taken.Add(at.CoreKey); o.Add(Dec(x.Tid, h == null ? "leave" : "keep", null, h == null ? "Windows already uses a healthy P-core" : "hint still good")); continue; }
            if (h == null) { h = new HintState(); h.Tid = x.Tid; }
            if (frozen) { taken.Add(at.CoreKey); o.Add(Dec(x.Tid, "wait", null, why + ", but the CPU is power or heat limited - load readings are not reliable")); continue; }
            if (now - h.AppliedAt < CooldownSec) { taken.Add(at.CoreKey); o.Add(Dec(x.Tid, "wait", null, why + ", moved less than " + CooldownSec.ToString("0") + " s ago")); continue; }
            CpuLp best = null; double bs = 1e9;
            foreach (CpuLp c in t.PCoreHeads())
            {
                string w; if (c.Reserved || c.Allocated || c.Parked || (avoidPins && pinned.ContainsKey(c.CoreKey)) || taken.Contains(c.CoreKey) || c.CoreKey == at.CoreKey || Bad(p, t, c.CoreKey, out w)) continue;
                int pin; pinned.TryGetValue(c.CoreKey, out pin); double s = Score(p, t, c.CoreKey, pin); if (s < bs) { bs = s; best = c; }
            }
            int ap; pinned.TryGetValue(at.CoreKey, out ap); double cur = Score(p, t, at.CoreKey, ap) + (t.Hybrid && !t.IsP(at) ? 60 : 0) + (taken.Contains(at.CoreKey) ? 40 : 0);
            if (avoidPins && ap > 0) cur += Advantage;
            // a move costs warm L1/L2 caches: it has to win by more than that, and more so each time
            double need = Advantage + MovePenalty * Math.Min(4, h.Moves);
            if (best == null) { taken.Add(at.CoreKey); o.Add(Dec(x.Tid, "leave", null, why + ", no healthy P-core is free")); }
            else if (cur - bs < need) { taken.Add(at.CoreKey); o.Add(Dec(x.Tid, "leave", null, why + ", but no other core is clearly better")); }
            else { taken.Add(best.CoreKey); o.Add(Dec(x.Tid, "apply", best, why)); }
        }
        return o;
    }
    static HintDecision Dec(int tid, string a, CpuLp t, string r) { HintDecision d = new HintDecision(); d.Tid = tid; d.Action = a; d.Target = t; d.Reason = r; return d; }
}

// Core 0 is taken away from the game only while it is really busy with interrupts, and given back afterwards.
sealed class Core0Rule
{
    public const double On = 5, Off = 2; public const int OnSamples = 4, OffSamples = 8;
    int hi, lo; public bool Excluded; public double Pressure;
    // returns true when the state changed
    public bool Feed(CoreLoad c)
    {
        Pressure = c.Dpc + c.Irq;
        if (Pressure >= On) { hi++; lo = 0; } else if (Pressure <= Off) { lo++; hi = 0; } else { hi = 0; lo = 0; }
        if (!Excluded && hi >= OnSamples) { Excluded = true; hi = 0; return true; }
        if (Excluded && lo >= OffSamples) { Excluded = false; lo = 0; return true; }
        return false;
    }
    public void Reset() { hi = 0; lo = 0; Excluded = false; Pressure = 0; }
}

// Frame-time guard. The first windows of a match run without hints and are the baseline; after that a sustained worse
// p99 turns hints off for this game. Needs Match report (PresentMon) - without frame data only API failures count.
sealed class RegressionGuard
{
    public const int BaselineWindows = 4, BadWindows = 4; public const double Worse = 1.12, WorseMs = 0.5; public const int MaxFailures = 3;
    readonly List<double> basis = new List<double>(); int bad; public int Failures; public bool Tripped; public string Why = "";
    public bool NeedsBaseline { get { return basis.Count < BaselineWindows; } }
    public double Baseline { get { if (basis.Count == 0) return 0; List<double> s = new List<double>(basis); s.Sort(); return (s[(s.Count - 1) / 2] + s[s.Count / 2]) / 2; } }
    public void Window(double p99Ms, bool hintsOn)
    {
        if (Tripped || double.IsNaN(p99Ms) || p99Ms <= 0) return;
        if (!hintsOn) { if (basis.Count < 12) basis.Add(p99Ms); bad = 0; return; }
        if (NeedsBaseline) return;
        double b = Baseline; if (p99Ms > b * Worse && p99Ms > b + WorseMs) bad++; else bad = 0;
        if (bad >= BadWindows) { Tripped = true; Why = "p99 frame time stayed above " + (b * Worse).ToString("0.00", CultureInfo.InvariantCulture) + " ms (baseline " + b.ToString("0.00", CultureInfo.InvariantCulture) + " ms) for " + BadWindows + " windows"; }
    }
    public void Failure(string what) { Failures++; if (Failures >= MaxFailures && !Tripped) { Tripped = true; Why = Failures + " scheduling calls failed (" + what + ")"; } }
}

// ================================================================ the Windows calls
interface IThreadApi
{
    IntPtr Open(int tid, bool set, out int err); void Close(IntPtr h);
    int Owner(IntPtr h); bool Created(IntPtr h, out long time);
    bool GetIdeal(IntPtr h, out ProcessorNumber p, out int err); bool SetIdeal(IntPtr h, ProcessorNumber p, out ProcessorNumber previous, out int err);
    bool Restricted(IntPtr h, CpuTopology t, out string why); string Name(IntPtr h); ulong Cycles(IntPtr h);
}
sealed class WinThreadApi : IThreadApi
{
    // Minimum documented rights: SetThreadIdealProcessorEx needs THREAD_SET_INFORMATION (0x0020); the reads (ideal
    // processor, times, owner, name, cycles, CPU sets) need THREAD_QUERY_LIMITED_INFORMATION (0x0800).
    public const uint QUERY = 0x0800, SET = 0x0020;
    [StructLayout(LayoutKind.Sequential)] struct GroupAffinity { public UIntPtr Mask; public ushort Group; public ushort R0, R1, R2; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint GetProcessIdOfThread(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetThreadTimes(IntPtr h, out long c, out long e, out long k, out long u);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetThreadIdealProcessorEx(IntPtr h, out ProcessorNumber p);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetThreadIdealProcessorEx(IntPtr h, ref ProcessorNumber p, out ProcessorNumber prev);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetThreadGroupAffinity(IntPtr h, out GroupAffinity a);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetThreadSelectedCpuSets(IntPtr h, uint[] ids, uint count, out uint required);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryThreadCycleTime(IntPtr h, out ulong c);
    [DllImport("kernel32.dll")] static extern int GetThreadDescription(IntPtr h, out IntPtr s);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    public IntPtr Open(int tid, bool set, out int err) { IntPtr h = OpenThread(set ? QUERY | SET : QUERY, false, (uint)tid); err = h == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0; return h; }
    public void Close(IntPtr h) { if (h != IntPtr.Zero) CloseHandle(h); }
    public int Owner(IntPtr h) { return (int)GetProcessIdOfThread(h); }
    public bool Created(IntPtr h, out long time) { long e, k, u; return GetThreadTimes(h, out time, out e, out k, out u); }
    public bool GetIdeal(IntPtr h, out ProcessorNumber p, out int err) { bool ok = GetThreadIdealProcessorEx(h, out p); err = ok ? 0 : Marshal.GetLastWin32Error(); return ok; }
    public bool SetIdeal(IntPtr h, ProcessorNumber p, out ProcessorNumber previous, out int err) { bool ok = SetThreadIdealProcessorEx(h, ref p, out previous); err = ok ? 0 : Marshal.GetLastWin32Error(); return ok; }
    // the game (or the user) already chose processors for this thread: that choice wins
    public bool Restricted(IntPtr h, CpuTopology t, out string why)
    {
        why = ""; uint need; bool q = GetThreadSelectedCpuSets(h, null, 0, out need);
        if ((q || Marshal.GetLastWin32Error() == 122) && need > 0) { why = "the game assigned its own CPU sets to this thread"; return true; }
        GroupAffinity a; if (GetThreadGroupAffinity(h, out a)) { int n = 0; ulong m = a.Mask.ToUInt64(); foreach (CpuLp l in t.Lps) if (l.Group == a.Group && (m & (1UL << l.Number)) == 0) n++; if (n > 0) { why = "this thread already has its own affinity"; return true; } }
        return false;
    }
    public string Name(IntPtr h) { try { IntPtr s; if (GetThreadDescription(h, out s) < 0 || s == IntPtr.Zero) return ""; string r = Marshal.PtrToStringUni(s); LocalFree(s); return r ?? ""; } catch (EntryPointNotFoundException) { return ""; } }
    public ulong Cycles(IntPtr h) { ulong c; return QueryThreadCycleTime(h, out c) ? c : 0; }
}

sealed class HintRule { public int Tid, Pid; public long Created; public ProcessorNumber Original, Applied; public HintState State = new HintState(); public string Reason = ""; }
sealed class HintEvent { public DateTime When = DateTime.Now; public int Tid; public string What = "", Reason = ""; public int Error; }

// applies and undoes hints. Every change: check the handle is still the same thread of the same process, set, read back.
sealed class HintSession
{
    public readonly int Pid; readonly IThreadApi api; readonly CpuTopology topo;
    public readonly Dictionary<int, HintRule> Rules = new Dictionary<int, HintRule>();
    public readonly List<HintEvent> Events = new List<HintEvent>(); public bool Blocked; public string BlockedWhy = "";
    public readonly RegressionGuard Guard = new RegressionGuard();
    public HintSession(int pid, CpuTopology t, IThreadApi a) { Pid = pid; topo = t; api = a; }
    void Note(int tid, string what, string reason, int err)
    {
        HintEvent e = new HintEvent(); e.Tid = tid; e.What = what; e.Reason = reason; e.Error = err; Events.Add(e); if (Events.Count > 200) Events.RemoveAt(0);
    }
    void Fail(int tid, string call, int err)
    {
        Note(tid, "failed", call, err);
        if (err == 5) { Blocked = true; BlockedWhy = "Windows refused access to this game's threads (" + call + ", error 5). It is protected, so ThreadBoost leaves its threads alone for this session."; }
        else Guard.Failure(call + ", error " + err);
    }
    // null = the thread is gone or is not the one we meant (TID reuse)
    IntPtr OpenChecked(int tid, long created, bool set, out bool gone)
    {
        gone = false; int err; IntPtr h = api.Open(tid, set, out err);
        if (h == IntPtr.Zero) { if (err == 87) gone = true; else Fail(tid, "OpenThread", err); return IntPtr.Zero; }
        long c; if (api.Owner(h) != Pid || !api.Created(h, out c) || (created != 0 && c != created)) { api.Close(h); gone = true; return IntPtr.Zero; }
        return h;
    }
    // name, cycles and current ideal processor of one thread; false = not readable
    public bool Inspect(ThreadInfo t, out ProcessorNumber ideal, out string restricted)
    {
        ideal = new ProcessorNumber(); restricted = ""; if (Blocked) return false;
        bool gone; IntPtr h = OpenChecked(t.Tid, t.CreateTime, false, out gone); if (h == IntPtr.Zero) return false;
        try
        {
            if (t.Name.Length == 0) t.Name = api.Name(h);
            ulong c = api.Cycles(h); if (c > 0) { t.CycleDelta = t.Cycles > 0 && c >= t.Cycles ? c - t.Cycles : 0; t.Cycles = c; }
            int err; if (!api.GetIdeal(h, out ideal, out err)) { Fail(t.Tid, "GetThreadIdealProcessorEx", err); return false; }
            api.Restricted(h, topo, out restricted); return true;
        }
        finally { api.Close(h); }
    }
    public bool Apply(ThreadInfo t, CpuLp target, string reason, double now)
    {
        if (Blocked || Guard.Tripped || target == null || topo.Find(target.Group, target.Number) == null) return false;
        bool gone; IntPtr h = OpenChecked(t.Tid, t.CreateTime, true, out gone); if (h == IntPtr.Zero) return false;
        try
        {
            string own; if (api.Restricted(h, topo, out own)) { Note(t.Tid, "left alone", own, 0); return false; }
            ProcessorNumber prev, want = ProcessorNumber.Of(target.Group, target.Number), back; int err;
            if (!api.SetIdeal(h, want, out prev, out err)) { Fail(t.Tid, "SetThreadIdealProcessorEx", err); return false; }
            if (!api.GetIdeal(h, out back, out err) || !back.Same(want))
            {   // accepted but not in force: put it back and never report it as applied
                ProcessorNumber x; int e2; api.SetIdeal(h, prev, out x, out e2); Note(t.Tid, "not applied", "Windows did not keep the value (read back " + back + ")", err); Guard.Failure("read-back"); return false;
            }
            HintRule r;
            if (!Rules.TryGetValue(t.Tid, out r) || r.Created != t.CreateTime) { r = new HintRule(); r.Tid = t.Tid; r.Pid = Pid; r.Created = t.CreateTime; r.Original = prev; r.State.Tid = t.Tid; Rules[t.Tid] = r; }   // Original = what Windows returned, not a guess
            else r.State.Moves++;
            r.Applied = want; r.Reason = reason; r.State.Core = target.CoreKey; r.State.AppliedAt = now; r.State.BadSamples = 0;
            Note(t.Tid, prev + " -> " + want, reason, 0); return true;
        }
        finally { api.Close(h); }
    }
    // true = nothing left to undo
    public bool Release(int tid, string reason)
    {
        HintRule r; if (!Rules.TryGetValue(tid, out r)) return true;
        bool gone; IntPtr h = OpenChecked(r.Tid, r.Created, true, out gone);
        if (gone) { Rules.Remove(tid); return true; }
        if (h == IntPtr.Zero) return false;
        try
        {
            ProcessorNumber cur, prev, back; int err;
            if (!api.GetIdeal(h, out cur, out err)) { Fail(tid, "GetThreadIdealProcessorEx", err); return false; }
            if (!cur.Same(r.Applied)) { Rules.Remove(tid); Note(tid, "released", "something else changed it since, kept as it is", 0); return true; }
            if (topo.Find(r.Original) == null) { Rules.Remove(tid); Note(tid, "released", "the original processor is not valid any more", 0); return true; }
            if (!api.SetIdeal(h, r.Original, out prev, out err)) { Fail(tid, "SetThreadIdealProcessorEx (restore)", err); return false; }
            bool ok = api.GetIdeal(h, out back, out err) && back.Same(r.Original);
            if (ok) { Rules.Remove(tid); Note(tid, r.Applied + " -> " + r.Original, reason, 0); } else Note(tid, "restore not confirmed", reason, err);
            return ok;
        }
        finally { api.Close(h); }
    }
    public bool ReleaseAll(string reason) { bool all = true; foreach (int tid in new List<int>(Rules.Keys)) if (!Release(tid, reason)) all = false; return all; }
    // a hint something else changed is not ours any more
    public void DropForeign(Dictionary<int, ProcessorNumber> ideal)
    {
        foreach (int tid in new List<int>(Rules.Keys)) { ProcessorNumber p; if (ideal.TryGetValue(tid, out p) && !p.Same(Rules[tid].Applied)) { Rules.Remove(tid); Note(tid, "handed back", "Windows or another program chose " + p, 0); } }
    }
}

// ================================================================ the director: one per game session
static class DirectorPolicy
{
    public static bool Away(bool enabled, int game, int foreground)
    {
        return enabled && game > 0 && foreground != game;
    }
    public static uint[] Preferred(CpuTopology t, Dictionary<string,int> pinned, bool avoid)
    {
        if (!t.Trusted || !t.Hybrid || t.Groups != 1) return null;
        List<uint> ids = new List<uint>();
        HashSet<string> cores = new HashSet<string>();
        foreach (CpuLp lp in t.Lps)
        {
            if (!t.IsP(lp) || lp.Reserved || lp.Allocated || lp.Parked || lp.CoreKey == "0:0") continue;
            if (avoid && pinned.ContainsKey(lp.CoreKey)) continue;
            ids.Add(lp.SetId); cores.Add(lp.CoreKey);
        }
        return cores.Count >= 2 ? ids.ToArray() : null;
    }
}
static class SchedMode { public const int Native = 0, Existing = 1, Corrected = 2, Adaptive = 3; public static readonly string[] Names = { "Windows only", "ThreadBoost 1 (as shipped)", "ThreadBoost 1 (repaired)", "Adaptive" }; public static string Name(int m) { return m >= 0 && m < Names.Length ? Names[m] : "?"; } }
sealed class DiagRow { public int Tid; public string Role = "", Name = "", Core = "", Original = "", Applied = "", Reason = "", Pressure = ""; public double Cpu; public int Confidence, Moves; }

sealed class Director
{
    public readonly int Pid; public readonly CpuTopology Topo; public readonly CorePressure Load; public readonly HintSession Hints; readonly int mode; public IntPtr Window = IntPtr.Zero;
    readonly Dictionary<int, ThreadInfo> threads = new Dictionary<int, ThreadInfo>(); readonly Dictionary<int, ThreadStat> prev = new Dictionary<int, ThreadStat>(); readonly Dictionary<int, int> confirm = new Dictionary<int, int>();
    readonly Stopwatch clock = Stopwatch.StartNew(); double lastSec = -1; long processCreated; readonly Dictionary<string, int> pinned;
    public List<DiagRow> Rows = new List<DiagRow>(); public string State = "starting"; public bool Diagnostics; public double CostMs; public int Passes; public bool Paused;
    public List<WakeupEvidence> Wakeups=new List<WakeupEvidence>(); public DateTime WakeupAt=DateTime.MinValue;
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    public bool AvoidPins;
    public void Suspend()
    {
        Hints.ReleaseAll("game lost focus");
        confirm.Clear(); prev.Clear(); threads.Clear(); lastSec = -1;
        Rows = new List<DiagRow>();
    }
    public List<RowItem> CoreRows()
    {
        List<RowItem> rows = new List<RowItem>();
        foreach (CpuLp lp in Topo.Lps)
        {
            if (lp.SmtIndex != 0) continue;
            CoreLoad c = Load.Core(Topo, lp.CoreKey, true);
            string role = lp.Reserved ? "Reserved" : lp.Parked ? "Parked" : "";
            foreach (HintRule rule in Hints.Rules.Values)
                if (rule.State.Core == lp.CoreKey) role = "Hint TID " + rule.Tid;
            List<string> ids = new List<string>();
            foreach (CpuLp sibling in Topo.Lps) if (sibling.CoreKey == lp.CoreKey) ids.Add(sibling.Flat.ToString());
            rows.Add(new RowItem(null, (Topo.Hybrid ? (Topo.IsP(lp) ? "P " : "E ") : "") + lp.CoreKey,
                string.Join(", ", ids.ToArray()), Load.Samples > 0 ? c.Busy.ToString("0") + "%" : "-",
                Load.Samples > 0 ? (c.Dpc + c.Irq).ToString("0.0") + "%" : "-",
                pinned.ContainsKey(lp.CoreKey) ? pinned[lp.CoreKey].ToString() : "-", role));
        }
        return rows;
    }
    public Director(int pid, int m, CpuTopology t, CorePressure load, IThreadApi api, Dictionary<string, int> pins) { Pid = pid; mode = m; Topo = t; Load = load; Hints = new HintSession(pid, t, api); pinned = pins ?? new Dictionary<string, int>(); }

    // every 5 s from ThreadBoost's worker thread
    public void Pass(List<ThreadStat> stats, bool throttled)
    {
        long c0 = Stopwatch.GetTimestamp();
        try { Step(stats, throttled); } catch (Exception ex) { State = "stopped: " + ex.Message; Hints.Guard.Failure(ex.GetType().Name); }
        double ms = (Stopwatch.GetTimestamp() - c0) * 1000.0 / Stopwatch.Frequency; Passes++; CostMs += (ms - CostMs) / Math.Min(20, Passes);
    }
    void Step(List<ThreadStat> stats, bool throttled)
    {
        double now = clock.Elapsed.TotalSeconds, dt = lastSec < 0 ? 0 : now - lastSec; lastSec = now;
        if (stats.Count == 0) { State = "the game's threads are not visible"; return; }
        if (processCreated == 0) processCreated = stats[0].ProcessCreateTime;
        else if (processCreated != stats[0].ProcessCreateTime) { State = "the process ID now belongs to another program"; Hints.Rules.Clear(); threads.Clear(); prev.Clear(); return; }   // PID reuse: our threads are gone
        int owner = 0; if (Window != IntPtr.Zero) { uint wp; owner = (int)GetWindowThreadProcessId(Window, out wp); if (wp != (uint)Pid) owner = 0; }
        HashSet<int> alive = new HashSet<int>();
        foreach (ThreadStat s in stats)
        {
            alive.Add(s.Tid); ThreadInfo t; ThreadStat p;
            if (!threads.TryGetValue(s.Tid, out t) || t.CreateTime != s.CreateTime) { t = new ThreadInfo(); t.Tid = s.Tid; t.CreateTime = s.CreateTime; threads[s.Tid] = t; prev.Remove(s.Tid); confirm.Remove(s.Tid); }
            t.BasePriority = s.BasePriority; t.OwnsWindow = s.Tid == owner;
            if (dt > 0.5 && prev.TryGetValue(s.Tid, out p)) { t.Add(Math.Max(0, (s.CpuTicks - p.CpuTicks) / 10000.0 / dt / 10.0)); t.SwitchesPerSec = unchecked(s.Switches - p.Switches) / dt; }
            prev[s.Tid] = s;
        }
        foreach (int tid in new List<int>(threads.Keys)) if (!alive.Contains(tid)) { threads.Remove(tid); prev.Remove(tid); confirm.Remove(tid); Hints.Rules.Remove(tid); }
        if (mode == SchedMode.Native || mode == SchedMode.Existing) { State = "thread hints are off in this mode"; Report(new List<ThreadInfo>(), null, null); return; }
        if (!Topo.Trusted) { State = "no hints: " + Topo.Why; return; }
        if (Hints.Blocked) { State = Hints.BlockedWhy; return; }
        if (Hints.Guard.Tripped) { if (Hints.Rules.Count > 0) Hints.ReleaseAll("fallback"); State = "hints are off for this session: " + Hints.Guard.Why; Report(new List<ThreadInfo>(), null, null); return; }
        if (Paused) { if (Hints.Rules.Count > 0) Hints.ReleaseAll("comparison run"); State = "paused for a comparison run"; }
        // look closer only at the few threads that matter: busy ones and the window's owner
        List<ThreadInfo> busy = new List<ThreadInfo>(); foreach (ThreadInfo t in threads.Values) if (t.OwnsWindow || t.Mean >= 4) busy.Add(t);
        busy.Sort(delegate(ThreadInfo a, ThreadInfo b) { return (b.Mean + (b.OwnsWindow ? 1000 : 0)).CompareTo(a.Mean + (a.OwnsWindow ? 1000 : 0)); }); if (busy.Count > 8) busy.RemoveRange(8, busy.Count - 8);
        Dictionary<int, ProcessorNumber> ideal = new Dictionary<int, ProcessorNumber>(); Dictionary<int, string> own = new Dictionary<int, string>();
        foreach (ThreadInfo t in busy) { ProcessorNumber p; string r; if (Hints.Inspect(t, out p, out r)) { if (r.Length == 0) ideal[t.Tid] = p; else own[t.Tid] = r; } if (Hints.Blocked) { State = Hints.BlockedWhy; return; } }
        foreach(ThreadInfo t in busy){t.Wakeups.Clear();if((DateTime.UtcNow-WakeupAt).TotalSeconds<45)foreach(WakeupEvidence e in Wakeups)if(e.Tid==t.Tid&&e.Created==t.CreateTime)t.Wakeups.Add(e);}
        ThreadClassifier.Classify(busy); Hints.DropForeign(ideal);
        List<HintDecision> plan = mode == SchedMode.Corrected ? Legacy(busy, ideal) : HintPlanner.Plan(Topo, Load, busy, ideal, States(), pinned, now, throttled, AvoidPins);
        if (!Paused)
        {
            foreach (HintDecision d in plan)
            {
                if (d.Action == "release") { Hints.Release(d.Tid, d.Reason); continue; }
                if (d.Action != "apply") { confirm.Remove(d.Tid); continue; }
                int n; confirm.TryGetValue(d.Tid, out n); n++; confirm[d.Tid] = n;
                if (n < HintPlanner.BadNeeded) { d.Action = "wait"; d.Reason += ", checking again before moving it"; continue; }
                ThreadInfo t = threads[d.Tid]; Hints.Apply(t, d.Target, d.Reason, now); confirm.Remove(d.Tid);
            }
            State = Hints.Rules.Count > 0 ? Hints.Rules.Count + " thread hint" + (Hints.Rules.Count == 1 ? "" : "s") + " active" : "watching - Windows' own placement is fine";
        }
        Report(busy, plan, own);
    }
    Dictionary<int, HintState> States() { Dictionary<int, HintState> s = new Dictionary<int, HintState>(); foreach (HintRule r in Hints.Rules.Values) s[r.Tid] = r.State; return s; }
    // ThreadBoost 1's rule with the broken calls repaired: the four busiest threads each get the calmest P-core.
    // Kept only so it can be compared; it picks threads by CPU use alone.
    List<HintDecision> Legacy(List<ThreadInfo> busy, Dictionary<int, ProcessorNumber> ideal)
    {
        List<HintDecision> o = new List<HintDecision>(); HashSet<string> used = new HashSet<string>(); foreach (HintRule r in Hints.Rules.Values) used.Add(r.State.Core);
        List<CpuLp> cores = Topo.PCoreHeads(); cores.Sort(delegate(CpuLp a, CpuLp b) { return HintPlanner.Score(Load, Topo, a.CoreKey, 0).CompareTo(HintPlanner.Score(Load, Topo, b.CoreKey, 0)); });
        int n = 0;
        foreach (ThreadInfo t in busy)
        {
            if (n++ >= 4) break; HintDecision d = new HintDecision(); d.Tid = t.Tid; o.Add(d);
            if (Hints.Rules.ContainsKey(t.Tid)) { d.Action = "keep"; continue; } if (!ideal.ContainsKey(t.Tid) || t.Last < 2.5) continue;
            foreach (CpuLp c in cores) if (!c.Reserved && !used.Contains(c.CoreKey) && c.CoreKey != "0:0") { d.Action = "apply"; d.Target = c; d.Reason = "one of the 4 busiest threads"; used.Add(c.CoreKey); break; }
        }
        return o;
    }
    void Report(List<ThreadInfo> busy, List<HintDecision> plan, Dictionary<int, string> own)
    {
        if (!Diagnostics && Hints.Rules.Count == 0) { Rows = new List<DiagRow>(); return; }
        List<DiagRow> rows = new List<DiagRow>();
        foreach (ThreadInfo t in busy)
        {
            DiagRow r = new DiagRow(); r.Tid = t.Tid; r.Role = t.Role.ToString(); r.Name = t.Name; r.Cpu = t.Mean; r.Confidence = t.Confidence; string why = "";
            HintRule h; if (Hints.Rules.TryGetValue(t.Tid, out h)) { r.Original = h.Original.ToString(); r.Applied = h.Applied.ToString(); r.Core = h.State.Core; r.Moves = h.State.Moves; why = h.Reason; CoreLoad c = Load.Core(Topo, h.State.Core, true); r.Pressure = c.Dpc.ToString("0.0", CultureInfo.InvariantCulture) + " / " + c.Irq.ToString("0.0", CultureInfo.InvariantCulture) + "%"; }
            if (plan != null) foreach (HintDecision d in plan) if (d.Tid == t.Tid) why = d.Reason;
            string o; if (own != null && own.TryGetValue(t.Tid, out o)) why = o;
            if (why.Length == 0) why = ThreadClassifier.Eligible(t) ? "" : t.Role == ThreadRole.Unknown ? "not sure what this thread does, left alone" : t.Role + " thread, left alone";
            r.Reason = why + (Diagnostics && t.Evidence.Length > 0 ? "  [" + t.Evidence + "]" : ""); rows.Add(r);
        }
        Rows = rows;
    }
}

// Devices whose interrupts are fixed to a processor by an affinity policy (GPU, network, USB, audio ...): core -> count
static class IrqPins
{
    public static Dictionary<string, int> Read(CpuTopology t, List<string> text)
    {
        Dictionary<string, int> o = new Dictionary<string, int>();
        try
        {
            using (Microsoft.Win32.RegistryKey pci = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI"))
                if (pci != null) foreach (string dev in pci.GetSubKeyNames()) using (Microsoft.Win32.RegistryKey d = pci.OpenSubKey(dev)) if (d != null) foreach (string inst in d.GetSubKeyNames())
                    using (Microsoft.Win32.RegistryKey k = d.OpenSubKey(inst + @"\Device Parameters\Interrupt Management\Affinity Policy"))
                    {
                        if (k == null || Convert.ToInt32(k.GetValue("DevicePolicy", 0)) != 4) continue;
                        byte[] m = k.GetValue("AssignmentSetOverride") as byte[]; if (m == null) continue;
                        List<int> lps = Bits(m); HashSet<string> cores = new HashSet<string>(); foreach (int n in lps) { CpuLp l = t.Find(0, n); if (l != null) cores.Add(l.CoreKey); }
                        if (cores.Count > 2) continue;   // spread over many cores: not a pin
                        foreach (string c in cores) { int v; o.TryGetValue(c, out v); o[c] = v + 1; }
                        if (text != null) text.Add(dev + " -> " + string.Join(", ", lps.ConvertAll<string>(delegate(int x) { return "LP" + x; }).ToArray()));
                    }
        }
        catch { }
        return o;
    }
    public static List<int> Bits(byte[] m) { List<int> o = new List<int>(); for (int i = 0; i < Math.Min(64, m.Length * 8); i++) if ((m[i / 8] & (1 << (i % 8))) != 0) o.Add(i); return o; }
}

// Is an anti-cheat watching this game? Then its threads are left alone unless the user asked for it.
static class AntiCheat
{
    static readonly string[] Games = { "fortniteclient", "valorant", "roblox", "r5apex", "rainbowsix", "pubg", "tslgame", "eft", "escapefromtarkov", "destiny2", "leagueclient", "league of legends", "rustclient", "deadbydaylight", "battlefield", "bf", "cod", "overwatch", "marvel-win64", "thefinals", "discovery", "cs2" };
    static readonly string[] Procs = { "easyanticheat", "easyanticheat_eos", "beservice", "vgc", "faceitclient", "faceit", "eaanticheat.gameservice", "acewatchdog" };
    public static string Of(string game)
    {
        string g = (game ?? "").ToLowerInvariant(); foreach (string x in Games) if (g.StartsWith(x)) return "this game uses an anti-cheat";
        if (g.StartsWith("fpsaimtrainer") || g.StartsWith("kovaak") || g.StartsWith("javaw")) return "";
        foreach (string p in Procs) { Process[] l = new Process[0]; try { l = Process.GetProcessesByName(p); if (l.Length > 0) return p + " is running"; } catch { } finally { foreach (Process x in l) x.Dispose(); } }
        return "";
    }
}

// Games where the frame-time guard switched thread hints off. Stays until the user resets it (Tune > ThreadBoost).
static class SchedStore
{
    static string FilePath { get { return Path.Combine(Config.Root, "threadboost-off.tsv"); } }
    static Dictionary<string, string> Read()
    {
        Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try { if (File.Exists(FilePath)) foreach (string l in File.ReadAllLines(FilePath)) { string[] f = l.Split('\t'); if (f.Length >= 3) d[f[0]] = f[1] + " (" + f[2] + ")"; } } catch { }
        return d;
    }
    public static bool IsOff(string game) { return Read().ContainsKey(game ?? ""); }
    public static string Why(string game) { string w; return Read().TryGetValue(game ?? "", out w) ? w : ""; }
    public static List<string> All() { List<string> o = new List<string>(); foreach (KeyValuePair<string, string> k in Read()) o.Add(k.Key + ": " + k.Value); return o; }
    public static void TurnOff(string game, string why)
    {
        if (string.IsNullOrEmpty(game) || IsOff(game)) return;
        try { File.AppendAllText(FilePath, game + "\t" + why.Replace('\t', ' ') + "\t" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\n"); Log.W("thread boost: thread hints are off for " + game + " from now on: " + why); } catch { }
    }
    public static void Reset() { try { File.Delete(FilePath); } catch { } }
}
