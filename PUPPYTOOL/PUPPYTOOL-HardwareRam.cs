// PUPPYTOOL-HardwareRam.cs - Hardware Hub, part 4 (C# 5): DIMM temperatures, memory stress test, memory benchmark and
// the RAM auto-tuner. The tuner tightens one timing at a time through SCEWIN, restarts, checks the BIOS kept it (and the
// memory controller really runs it), stress-tests it, and keeps it only if nothing failed. It never touches voltages or
// the memory frequency, and a failed step goes back to the last value that passed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// ---------------------------------------------------------------- DDR5 module temperatures (SPD5118 hub, SMBus read-word only)
static class HwDimmTemp
{
    const string SmbSha = "a0f7d066e7efda28c0e754c1f52dbd8dc280d388ba8575b514a80cb67490530c";
    // MR49:MR50 = temperature, 0.25 C per step in bits 12:2, two's complement (JESD300-5 / Linux spd5118)
    public static double Decode(int word) { int v = (word >> 2) & 0x7FF; if ((v & 0x400) != 0) v -= 0x800; return v * 0.25; }
    public static string Read(out List<double> temps)
    {
        temps = new List<double>();
        string mod = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), @"pawnio\SmbusI801.bin");
        Mutex m = null; bool own = false;
        try
        {
            try { m = new Mutex(false, @"Global\Access_SMBUS.HTP.Method"); own = m.WaitOne(500); } catch (AbandonedMutexException) { own = true; }
            if (!own) return "another program is using the SMBus right now";
            using (HwPawn p = new HwPawn(mod, SmbSha))
            {
                if (!p.Ok) return p.Error;
                for (ulong a = 0x50; a <= 0x57; a++)
                {
                    ulong[] r;
                    if (!p.Exec("ioctl_smbus_xfer", new ulong[] { a, 1, 0x31, 3 }, 1, out r)) continue;   // read, MR49, word
                    double t = Decode((int)(r[0] & 0xFFFF));
                    if (t > 5 && t < 110) temps.Add(t);
                }
            }
        }
        catch (Exception ex) { return ex.Message; }
        finally { if (m != null) { if (own) try { m.ReleaseMutex(); } catch { } m.Dispose(); } }
        return temps.Count == 0 ? "no DDR5 temperature sensors answered" : "";
    }
    public static double Max() { List<double> t; return Read(out t).Length == 0 ? Max(t) : -1; }
    static double Max(List<double> t) { double m = -1; foreach (double x in t) if (x > m) m = x; return m; }
}

// ---------------------------------------------------------------- memory stress test (in-app, multithreaded)
static class HwMemTest
{
    [StructLayout(LayoutKind.Sequential)] struct MEMSTAT { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);
    public class Result { public bool Passed; public long Errors; public double GB, Minutes; public int Passes; public string Note = ""; public double MaxDimmC = -1; }
    static ulong Mix(ulong x) { x ^= x >> 33; x *= 0xff51afd7ed558ccdUL; x ^= x >> 33; x *= 0xc4ceb9fe1a85ec53UL; x ^= x >> 33; return x; }
    // fills most free RAM with 4 rotating patterns (random, inverted random, address, checkerboard) and verifies them
    public static Result Run(double minutes, Func<bool> stop, Action<string> progress, double maxDimmC)
    {
        Result res = new Result(); Stopwatch sw = Stopwatch.StartNew();
        MEMSTAT ms = new MEMSTAT(); ms.Length = (uint)Marshal.SizeOf(typeof(MEMSTAT)); GlobalMemoryStatusEx(ref ms);
        long target = (long)(ms.Avail * 0.85) - (768L << 20);
        const int chunkLen = 16 << 20;   // 16M ulongs = 128 MB
        List<ulong[]> chunks = new List<ulong[]>();
        try { while ((long)chunks.Count * chunkLen * 8 < target) chunks.Add(new ulong[chunkLen]); } catch (OutOfMemoryException) { }
        res.GB = chunks.Count * 0.125;
        if (chunks.Count == 0) { res.Note = "couldn't allocate memory to test"; return res; }
        int threads = Math.Max(1, Environment.ProcessorCount - 1); long errors = 0; int pass = 0; bool aborted = false;
        try
        {
            while (sw.Elapsed.TotalMinutes < minutes && errors == 0 && !aborted)
            {
                int mode = pass % 4; ulong seed = (ulong)(pass + 1) * 0x9E3779B97F4A7C15UL;
                for (int phase = 0; phase < 2 && errors == 0; phase++)   // 0 = write, 1 = verify
                {
                    Thread[] th = new Thread[threads];
                    for (int t = 0; t < threads; t++)
                    {
                        int ti = t, ph = phase;
                        th[t] = new Thread(delegate()
                        {
                            for (int c = ti; c < chunks.Count; c += threads)
                            {
                                ulong[] a = chunks[c]; ulong cs = seed ^ ((ulong)c << 40);
                                for (int i = 0; i < a.Length; i++)
                                {
                                    ulong v = mode == 0 ? Mix(cs + (ulong)i) : mode == 1 ? ~Mix(cs + (ulong)i) : mode == 2 ? ((ulong)c << 32) | (uint)i : ((i & 1) == 0 ? 0x5555555555555555UL : 0xAAAAAAAAAAAAAAAAUL) ^ (ulong)pass;
                                    if (ph == 0) a[i] = v; else if (a[i] != v) Interlocked.Increment(ref errors);
                                }
                            }
                        });
                        th[t].IsBackground = true; th[t].Start();
                    }
                    foreach (Thread x in th) x.Join();
                }
                pass++;
                if (maxDimmC > 0 && pass % 2 == 0) { double t = HwDimmTemp.Max(); if (t > res.MaxDimmC) res.MaxDimmC = t; if (t >= maxDimmC) { res.Note = "RAM reached " + t.ToString("0") + " C (limit " + maxDimmC.ToString("0") + " C)"; aborted = true; break; } }
                if (progress != null) progress("pass " + pass + ", " + res.GB.ToString("0") + " GB, " + sw.Elapsed.TotalMinutes.ToString("0") + "/" + minutes.ToString("0") + " min, " + errors + " errors");
                if (stop != null && stop()) { aborted = true; res.Note = "stopped"; }
            }
        }
        finally { chunks.Clear(); GC.Collect(); }
        res.Errors = errors; res.Passes = pass; res.Minutes = sw.Elapsed.TotalMinutes;
        res.Passed = errors == 0 && !aborted && res.Minutes >= minutes * 0.98;
        if (errors > 0) res.Note = errors + " memory error(s)";
        return res;
    }
}

// ---------------------------------------------------------------- memory benchmark: latency (pointer chase) + read bandwidth
static class HwMemBench
{
    public static void Run(out double latencyNs, out double bandwidthGBs)
    {
        // latency: random single cycle (Sattolo) over 512 MB, so nearly every step misses cache and TLB the same way each run
        int n = 128 << 20; int[] next = new int[n]; for (int i = 0; i < n; i++) next[i] = i;
        Random rnd = new Random(12345);
        for (int i = n - 1; i > 0; i--) { int j = rnd.Next(i); int t = next[i]; next[i] = next[j]; next[j] = t; }
        double best = double.MaxValue;
        for (int r = 0; r < 3; r++)
        {
            int p = 0, steps = 20000000; Stopwatch sw = Stopwatch.StartNew();
            for (int s = 0; s < steps; s++) p = next[p];
            sw.Stop(); double ns = sw.Elapsed.TotalMilliseconds * 1e6 / steps; if (ns < best) best = ns;
            if (p == -1) Console.Write("");
        }
        latencyNs = best; next = null; GC.Collect();
        // bandwidth: all cores summing 2 GB
        int threads = Environment.ProcessorCount; long per = (64L << 20) / 8; long[][] bufs = new long[threads][];
        for (int t = 0; t < threads; t++) { bufs[t] = new long[per]; for (long i = 0; i < per; i += 512) bufs[t][i] = i; }
        double bestBw = 0;
        for (int r = 0; r < 3; r++)
        {
            Thread[] th = new Thread[threads]; Stopwatch sw = Stopwatch.StartNew(); long sink = 0;
            for (int t = 0; t < threads; t++) { long[] b = bufs[t]; th[t] = new Thread(delegate() { long s0 = 0, s1 = 0, s2 = 0, s3 = 0; for (long i = 0; i < b.Length; i += 4) { s0 += b[i]; s1 += b[i + 1]; s2 += b[i + 2]; s3 += b[i + 3]; } Interlocked.Add(ref sink, s0 + s1 + s2 + s3); }); th[t].Start(); }
            foreach (Thread x in th) x.Join(); sw.Stop();
            double gbs = threads * per * 8 / 1e9 / sw.Elapsed.TotalSeconds; if (gbs > bestBw) bestBw = gbs;
        }
        bandwidthGBs = bestBw; bufs = null; GC.Collect();
    }
}

// ---------------------------------------------------------------- the tuner
class HwRamTiming { public string Name = ""; public List<string> Questions = new List<string>(); public int Original, Start, Best, Floor, Ceil, Step; public bool Up, Done, FromController; public int Fails; public string Note = ""; }
class HwRamLog { public string When = "", Name = ""; public int From, To; public string Result = ""; public double LatNs, BwGBs; }
class HwRamPlan
{
    public bool Active, Auto; public double TestMinutes = 20, FinalHours = 2;
    public string Phase = "";              // await-reboot | testing | revert-reboot | final | done | stopped
    public int Index; public int Pending; public DateTime PendingUtc; public string ModeQ = "", ModeTo = "", ModeFrom = "";
    public double BaseLat, BaseBw, MaxDimmC = 55; public bool HasDimmTemp;
    public List<HwRamTiming> Timings = new List<HwRamTiming>(); public List<HwRamLog> Steps = new List<HwRamLog>(); public string Note = "";
    public static string FilePath = Path.Combine(Config.Root, "ram-tuner.json");
    public static HwRamPlan Load()
    {
        try { if (File.Exists(FilePath)) { HwRamPlan p = new JavaScriptSerializer().Deserialize<HwRamPlan>(File.ReadAllText(FilePath)); if (p != null) { if (p.Timings == null) p.Timings = new List<HwRamTiming>(); if (p.Steps == null) p.Steps = new List<HwRamLog>(); if (p.Phase == null) p.Phase = ""; if (p.Note == null) p.Note = ""; return p; } } }
        catch (Exception ex) { Log.W("ram tuner: state unreadable: " + ex.Message); }
        return new HwRamPlan();
    }
    public void Save() { try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this)); } catch (Exception ex) { Log.W("ram tuner: save failed: " + ex.Message); } }
    public DateTime TestStartUtc;
    public HwRamTiming CurT() { return Index >= 0 && Index < Timings.Count ? Timings[Index] : null; }
}

static class HwRamTuner
{
    // name, BIOS name patterns (normalized; the question must equal or end with one), direction, step, limit rule
    class Def { public string Name; public string[] Pat; public bool Up; public int Step; public double FloorFrac; public int FloorAbs; public string Ctl; }
    static Def D(string name, string[] pat, bool up, int step, double floorFrac, int floorAbs, string ctl) { Def d = new Def(); d.Name = name; d.Pat = pat; d.Up = up; d.Step = step; d.FloorFrac = floorFrac; d.FloorAbs = floorAbs; d.Ctl = ctl; return d; }
    // order: biggest 1%-low gains and lowest risk first; primaries last
    static readonly Def[] Defs = {
        D("tREFI", new string[] { "trefi", "refreshinterval" }, true, 0, 0, 0, "tREFI"),
        D("tRFC", new string[] { "trfc", "trfc1", "refreshcycletime" }, false, 0, 0.55, 200, "tRFC"),
        D("tRRD_L", new string[] { "trrdl" }, false, 1, 0.6, 8, ""), D("tRRD_S", new string[] { "trrds" }, false, 1, 0.6, 8, ""),
        D("tFAW", new string[] { "tfaw" }, false, 4, 0.6, 16, ""),
        D("tWTR_L", new string[] { "twtrl" }, false, 1, 0.6, 12, ""), D("tWTR_S", new string[] { "twtrs" }, false, 1, 0.6, 4, ""),
        D("tRTP", new string[] { "trtp" }, false, 1, 0.7, 12, "tRTP"),
        D("tWR", new string[] { "twr" }, false, 6, 0.6, 48, "tWR"),
        D("tRAS", new string[] { "tras" }, false, 4, 0.75, 32, "tRAS"),
        D("tRP", new string[] { "trp" }, false, 2, 0.8, 30, "tRP"), D("tRCD", new string[] { "trcd" }, false, 2, 0.8, 30, "tRCD"),
        D("tCL", new string[] { "tcl", "caslatency" }, false, 2, 0.8, 28, "tCL") };

    static string N(string s) { StringBuilder b = new StringBuilder(); foreach (char c in (s ?? "").ToLowerInvariant()) if (char.IsLetterOrDigit(c)) b.Append(c); return b.ToString(); }
    static List<HwBiosQ> Find(HwBiosDump d, string[] pats)
    {
        return d.Qs.FindAll(delegate(HwBiosQ q)
        {
            if (q.Value == null || q.Opts.Count > 0) return false;
            string n = N(q.Question); foreach (string p in pats) if (n == p || n.EndsWith(p)) return !HwBios.IsProtected(q.Question);
            return false;
        });
    }
    static int Num(string v) { int x; v = (v ?? "").Trim(); if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { int.TryParse(v.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out x); return x; } int.TryParse(v, out x); return x; }
    static int Ctl(HwMemChannel c, string name)
    {
        switch (name)
        {
            case "tREFI": return c.tREFI; case "tRFC": return c.tRFC; case "tRTP": return c.tRDPRE; case "tWR": return c.tWRPRE - c.tCWL - 8;
            case "tRAS": return c.tRAS; case "tRP": return c.tRP; case "tRCD": return c.tRCD; case "tCL": return c.tCL;
        }
        return 0;
    }

    // ---- build a plan from the current BIOS export + (if available) what the memory controller runs
    public static string Plan(HwBiosDump d, List<HwMemChannel> ctl, bool hasTemp, out HwRamPlan plan)
    {
        plan = new HwRamPlan(); plan.HasDimmTemp = hasTemp;
        HwMemChannel c0 = ctl != null && ctl.Count > 0 && ctl[0].Sane ? ctl[0] : null;
        List<string> skipped = new List<string>();
        // the "timing mode" switch has to be Manual for typed timings to apply
        HwBiosQ mode = d.Qs.Find(delegate(HwBiosQ q) { string n = N(q.Question); return q.Opts.Count > 0 && (n == "memorytimingmode" || n == "timingmode"); });
        if (mode != null)
        {
            HwBiosOpt manual = mode.Opts.Find(delegate(HwBiosOpt o) { return N(o.Label) == "advancedmanual"; }) ?? mode.Opts.Find(delegate(HwBiosOpt o) { return N(o.Label) == "manual"; });
            if (manual == null) return "found '" + mode.Question + "' but it has no Manual option";
            plan.ModeQ = mode.Question; plan.ModeFrom = mode.Current; plan.ModeTo = manual.Label;
        }
        foreach (Def def in Defs)
        {
            List<HwBiosQ> qs = Find(d, def.Pat);
            if (qs.Count == 0) { skipped.Add(def.Name + " (not in the BIOS export)"); continue; }
            int bios = Num(qs[0].Value); bool allSame = qs.TrueForAll(delegate(HwBiosQ q) { return Num(q.Value) == bios; });
            if (!allSame) { skipped.Add(def.Name + " (channels set differently)"); continue; }
            int start = bios; bool fromCtl = false;
            if (start == 0) { int v = c0 != null && def.Ctl.Length > 0 ? Ctl(c0, def.Ctl) : 0; if (v > 0) { start = v; fromCtl = true; } }
            if (start <= 0) { skipped.Add(def.Name + " (on Auto and the memory controller value isn't readable)"); continue; }
            HwRamTiming t = new HwRamTiming(); t.Name = def.Name; t.Original = bios; t.Start = start; t.Best = start; t.Up = def.Up; t.FromController = fromCtl;
            foreach (HwBiosQ q in qs) t.Questions.Add(q.Question);
            if (def.Name == "tREFI") { t.Ceil = hasTemp ? 65535 : 32768; t.Step = 0; if (start >= t.Ceil) { skipped.Add("tREFI (already " + start + ")"); continue; } }
            else
            {
                t.Step = def.Step > 0 ? def.Step : Math.Max(8, (int)(start * 0.07));
                t.Floor = Math.Max(def.FloorAbs, (int)Math.Ceiling(start * def.FloorFrac));
                if (start - t.Step < t.Floor) { skipped.Add(def.Name + " (already near its limit)"); continue; }
            }
            plan.Timings.Add(t);
        }
        plan.Note = skipped.Count > 0 ? "Not tuned: " + string.Join("; ", skipped.ToArray()) + "." : "";
        if (plan.Timings.Count == 0) return "no timing the tuner can change was found. " + plan.Note;
        return "";
    }
    public static int NextValue(HwRamTiming t) { return t.Up ? Math.Min(t.Ceil, t.Best < 16384 ? Math.Max(t.Best * 2, 16384) : t.Best * 2) : t.Best - t.Step; }
    static bool HasNext(HwRamTiming t) { return t.Up ? t.Best < t.Ceil : t.Best - t.Step >= t.Floor; }

    // ---- write timing values through SCEWIN (only the timing questions of the plan, plus the timing-mode switch)
    public static string Write(HwRamPlan p, Dictionary<string, int> values)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss"), backup = Path.Combine(HwBios.Dir, "nvram-ramtuner-" + stamp + ".txt");
        HwBiosDump d; string e = HwBios.Export(backup, out d); if (e.Length > 0) return e;
        StringBuilder b = new StringBuilder(d.Header); int n = 0;
        if (p.ModeQ.Length > 0)
        {
            HwBiosQ mq = d.Qs.Find(delegate(HwBiosQ q) { return q.Question == p.ModeQ; });
            HwBiosOpt to = mq == null ? null : mq.Opts.Find(delegate(HwBiosOpt o) { return o.Label == p.ModeTo; });
            if (to != null && !to.Sel) { List<HwBiosChange> ch = new List<HwBiosChange>(); HwBiosChange c = new HwBiosChange(); c.Q = mq; c.To = to; ch.Add(c); string s = HwBios.Script(new HwBiosDump(), ch); b.Append(s); n++; }
        }
        foreach (KeyValuePair<string, int> kv in values)
            foreach (HwBiosQ q in d.Qs)
            {
                if (q.Question != kv.Key || q.Value == null) continue;
                if (HwBios.IsProtected(q.Question)) return "refused: " + q.Question + " is protected";
                foreach (string l0 in q.Lines)
                {
                    string l = l0;
                    if (l.StartsWith("Value"))
                    {
                        int lt = l.IndexOf('<'), gt = l.IndexOf('>', lt + 1);
                        if (lt < 0 || gt < 0) return "unexpected value format for " + q.Question;
                        string old = l.Substring(lt + 1, gt - lt - 1).Trim();
                        string nv = old.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? "0x" + kv.Value.ToString("X") : kv.Value.ToString();
                        l = l.Substring(0, lt + 1) + nv + l.Substring(gt);
                    }
                    if (l.Trim().Length > 0) b.Append(l).Append("\r\n");
                }
                b.Append("\r\n"); n++;
            }
        if (n == 0) return "";
        string script = Path.Combine(HwBios.Dir, "ramtuner-" + stamp + ".txt"); File.WriteAllText(script, b.ToString(), Encoding.Default);
        string outp; e = HwBios.RunScewin("/i /s \"" + script + "\"", out outp); if (e.Length > 0) return e;
        HwBiosDump after; e = HwBios.Export(Path.Combine(HwBios.Dir, "nvram-ramtuner-after-" + stamp + ".txt"), out after); if (e.Length > 0) return "written, but the read-back failed: " + e;
        foreach (KeyValuePair<string, int> kv in values)
            foreach (HwBiosQ q in after.Qs) if (q.Question == kv.Key && q.Value != null && Num(q.Value) != kv.Value) return q.Question + " didn't take the new value (read back " + q.Value + ")";
        return "";
    }
    static Dictionary<string, int> Vals(HwRamTiming t, int v) { Dictionary<string, int> d = new Dictionary<string, int>(); foreach (string q in t.Questions) d[q] = v; return d; }

    // ---- start: plan exists and the user approved it
    public static string Begin(HwRamPlan p, bool auto)
    {
        string recent; if (HwEvents.Since(DateTime.UtcNow.AddDays(-1), out recent) && recent.Contains("hardware")) return "there were hardware errors in the last 24 h (" + recent + ") - the RAM isn't stable now, so tuning would give wrong results. Fix that first (run a memory test).";
        p.Active = true; p.Auto = auto; p.Index = 0; p.Phase = ""; p.Steps.Clear();
        double lat, bw; HwMemBench.Run(out lat, out bw); p.BaseLat = lat; p.BaseBw = bw;
        Record(p, "start", 0, 0, "baseline: " + lat.ToString("0.0") + " ns, " + bw.ToString("0.0") + " GB/s", lat, bw);
        HwStore st = HwStore.Load(); st.Record("RAM tuner", "started (" + p.Timings.Count + " timings, " + p.TestMinutes + " min test per step" + (auto ? ", automatic restarts" : "") + ")"); st.Save();
        return Step(p);
    }
    // writes the next candidate value of the current timing (or moves on), then asks for / does the restart
    static string Step(HwRamPlan p)
    {
        while (p.CurT() != null && (p.CurT().Done || !HasNext(p.CurT()))) { p.CurT().Done = true; p.Index++; }
        if (p.CurT() == null) { p.Phase = "final"; p.Save(); return ""; }
        HwRamTiming t = p.CurT(); int v = NextValue(t);
        string e = Write(p, Vals(t, v));
        if (e.Length > 0) { p.Phase = "stopped"; p.Note = "Couldn't write " + t.Name + ": " + e; p.Save(); return e; }
        p.Pending = v; p.PendingUtc = DateTime.UtcNow; p.Phase = "await-reboot"; p.Save();
        Record(p, t.Name, t.Best, v, "written, waiting for restart", 0, 0);
        return "";
    }
    static void Record(HwRamPlan p, string name, int from, int to, string result, double lat, double bw)
    {
        HwRamLog l = new HwRamLog(); l.When = DateTime.Now.ToString("MM-dd HH:mm"); l.Name = name; l.From = from; l.To = to; l.Result = result; l.LatNs = lat; l.BwGBs = bw; p.Steps.Add(l);
        while (p.Steps.Count > 400) p.Steps.RemoveAt(0); p.Save();
    }
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    static bool RebootedSince(DateTime utc) { return TimeSpan.FromMilliseconds(GetTickCount64()) < DateTime.UtcNow - utc; }
    public static void Restart(string why) { try { Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 60 /c \"CuteTool RAM tuner: " + why + " Run 'shutdown /a' to cancel.\"") { UseShellExecute = false, CreateNoWindow = true }); } catch { } }

    // ---- called by CuteTool after every start (and by the Hub's Continue button)
    static volatile bool busy; public static volatile bool StopRequested; public static string Live = "";
    static Action<string> notify; static Func<bool> gaming;
    public static void Startup(Action<string> note, Func<bool> isGaming)
    {
        notify = note; gaming = isGaming;
        HwRamPlan p = HwRamPlan.Load(); if (!p.Active) return;
        Thread t = new Thread(delegate() { Thread.Sleep(90000); Continue(); }); t.IsBackground = true; t.Name = "RAM tuner"; t.Start();
    }
    static void Say(string m) { Action<string> n = notify; if (n != null) try { n(m); } catch { } Live = m; }
    public static void Continue()
    {
        if (busy) return; busy = true; StopRequested = false;
        try { Advance(); }
        catch (Exception ex) { Log.W("ram tuner: " + ex.Message); Say("RAM tuner error: " + ex.Message); }
        finally { busy = false; }
    }
    static void Advance()
    {
        HwRamPlan p = HwRamPlan.Load(); if (!p.Active) return;
        Func<bool> g = gaming;
        if ((p.Phase == "testing" || p.Phase == "final") && p.TestStartUtc > DateTime.MinValue.AddYears(1) && RebootedSince(p.TestStartUtc) && (p.CurT() != null || p.Phase == "final"))
        {
            string crash; HwEvents.Since(p.TestStartUtc, out crash);
            Fail(p, p.CurT(), "the PC crashed or restarted during the test" + (crash.Length > 0 ? " (" + crash + ")" : ""));
            return;
        }
        if (p.Phase == "await-reboot" || p.Phase == "revert-reboot")
        {
            if (!RebootedSince(p.PendingUtc)) { Say("RAM tuner: restart to test " + (p.CurT() != null ? p.CurT().Name + " " + p.Pending : "the change") + "."); return; }
            HwRamTiming t = p.CurT();
            // did the BIOS keep it? (a failed memory training makes Gigabyte boards fall back to defaults)
            HwBiosDump d; string e = HwBios.Export(HwBios.Latest, out d);
            if (e.Length > 0) { Say("RAM tuner paused: can't read the BIOS (" + e + ")."); return; }
            int expect = p.Phase == "revert-reboot" ? t.Best : p.Pending;
            HwBiosQ q = t == null ? null : d.Qs.Find(delegate(HwBiosQ x) { return x.Question == t.Questions[0]; });
            int now = q == null ? -1 : Num(q.Value);
            bool othersKept = true;
            foreach (HwRamTiming o in p.Timings) if (o != t && o.Best != o.Start) { HwBiosQ oq = d.Qs.Find(delegate(HwBiosQ x) { return x.Question == o.Questions[0]; }); if (oq == null || Num(oq.Value) != o.Best) othersKept = false; }
            if (!othersKept || now != expect)
            {
                p.Active = false; p.Phase = "stopped";
                p.Note = "The BIOS no longer has the tuned values - it probably reset after a failed memory training (or CMOS was cleared). " + (t != null ? t.Name + " " + p.Pending + " counts as failed. " : "") + "Press 'Resume' to write back the values that passed and continue, or 'Restore original timings'.";
                if (t != null) { t.Fails++; t.Done = true; Record(p, t.Name, t.Best, p.Pending, "BIOS reset (no boot / training failed)", 0, 0); }
                p.Save(); Say("RAM tuner stopped: the BIOS reset its memory settings. Open the Hardware page."); return;
            }
            if (p.Phase == "revert-reboot") { t.Done = true; Record(p, t.Name, p.Pending, t.Best, "back on " + t.Best, 0, 0); p.Index++; string se = Step(p); if (se.Length > 0) { Say("RAM tuner stopped: " + se); return; } if (p.Phase == "await-reboot") { if (p.Auto) Restart("next step."); else Say("RAM tuner: restart to continue."); } return; }
            // does the memory controller actually run it?
            if (t.FromController || t.Name == "tREFI" || t.Name == "tRFC")
            {
                List<HwMemChannel> ch; if (HwMemTimings.Read(out ch).Length == 0)
                {
                    int real = Ctl(ch[0], t.Name);
                    if (real > 0 && real != p.Pending)
                    {
                        p.Active = false; p.Phase = "stopped"; p.Note = t.Name + " was set to " + p.Pending + " but the memory controller runs " + real + ". " + (real * 2 == p.Pending || p.Pending * 2 == real ? "That's a factor of 2 - the BIOS uses different units. " : "") + "The tuner stopped to be safe; restore the original timings or check the BIOS.";
                        p.Save(); Say("RAM tuner stopped: the memory controller doesn't run the written value."); return;
                    }
                }
            }
            p.Phase = "testing"; p.Save();
        }
        if (p.Phase == "testing" || p.Phase == "final")
        {
            bool final = p.Phase == "final"; HwRamTiming t = p.CurT();
            double mins = final ? p.FinalHours * 60 : p.TestMinutes;
            if (g != null && g()) { Say("RAM tuner waits: a game is running."); return; }
            string evt; DateTime since = DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64());
            p.TestStartUtc = DateTime.UtcNow; p.Save();
            Say("RAM tuner: testing " + (final ? "the final result" : t.Name + " " + p.Pending) + " for " + mins.ToString("0") + " min - don't game meanwhile.");
            HwMemTest.Result r = HwMemTest.Run(mins, delegate { return StopRequested || (g != null && g()); }, delegate(string s) { Live = "RAM tuner: " + (final ? "final test" : t.Name + " " + p.Pending) + " - " + s; }, p.HasDimmTemp ? p.MaxDimmC : 0);
            bool whea = HwEvents.Since(since, out evt) && evt.Contains("hardware");
            if (r.Note == "stopped") { Say("RAM tuner paused (" + (StopRequested ? "stopped" : "a game started") + "). It continues at the next start or with Continue."); return; }
            bool pass = r.Passed && !whea;
            string why = !r.Passed ? r.Note : whea ? "a hardware error (WHEA) was logged" : "";
            if (final)
            {
                p.Phase = pass ? "done" : "stopped"; p.Active = false;
                double lat, bw; HwMemBench.Run(out lat, out bw);
                p.Note = pass ? "Done. " + p.FinalHours + " h final test passed. Latency " + p.BaseLat.ToString("0.0") + " -> " + lat.ToString("0.0") + " ns, bandwidth " + p.BaseBw.ToString("0.0") + " -> " + bw.ToString("0.0") + " GB/s. Run TestMem5 or Karhu overnight once more before trusting it fully."
                              : "The final " + p.FinalHours + " h test failed (" + why + "). One of the tightened timings is marginal: restore the original timings, or loosen the last ones in the BIOS.";
                Record(p, "final", 0, 0, pass ? "passed" : "FAILED: " + why, lat, bw);
                HwStore st = HwStore.Load(); st.Record("RAM tuner", p.Note); st.Save(); Say("RAM tuner: " + (pass ? "finished" : "final test failed") + " - open the Hardware page."); return;
            }
            if (pass)
            {
                double lat, bw; HwMemBench.Run(out lat, out bw);
                Record(p, t.Name, t.Best, p.Pending, "passed " + r.Minutes.ToString("0") + " min, " + r.GB.ToString("0") + " GB" + (r.MaxDimmC > 0 ? ", RAM " + r.MaxDimmC.ToString("0") + " C" : ""), lat, bw);
                t.Best = p.Pending;
                string se = Step(p); if (se.Length > 0) { Say("RAM tuner stopped: " + se); return; }
                if (p.Phase == "final") { Say("RAM tuner: all steps done - final " + p.FinalHours + " h test starts now."); Advance(); return; }
                if (p.Auto) { Say("RAM tuner: " + t.Name + " passed. Restarting in 60 s for the next step."); Restart(t.Name + " passed, next step."); } else Say("RAM tuner: " + t.Name + " passed. Restart to test the next step.");
            }
            else Fail(p, t, why);
        }
    }
    static void Fail(HwRamPlan p, HwRamTiming t, string why)
    {
        p.TestStartUtc = DateTime.MinValue;
        if (p.Phase == "final") { p.Phase = "stopped"; p.Active = false; p.Note = "The final test failed (" + why + "). One of the tightened timings is marginal: restore the original timings, or loosen the last ones in the BIOS."; p.Save(); Say("RAM tuner: final test failed - open the Hardware page."); return; }
        Record(p, t.Name, t.Best, p.Pending, "FAILED: " + why, 0, 0); t.Fails++;
        string e = Write(p, Vals(t, t.Best));
        if (e.Length > 0) { p.Phase = "stopped"; p.Active = false; p.Note = "Couldn't put " + t.Name + " back to " + t.Best + ": " + e + ". Set it in the BIOS by hand."; p.Save(); Say("RAM tuner stopped - open the Hardware page."); return; }
        p.Phase = "revert-reboot"; p.PendingUtc = DateTime.UtcNow; p.Save();
        if (p.Auto) Restart(t.Name + " failed, going back to " + t.Best + "."); else Say("RAM tuner: " + t.Name + " " + p.Pending + " failed. Restart to go back to " + t.Best + ".");
    }
    // writes back everything that passed (after a BIOS reset) and continues with the next timing
    public static string Resume()
    {
        HwRamPlan p = HwRamPlan.Load(); Dictionary<string, int> v = new Dictionary<string, int>();
        foreach (HwRamTiming t in p.Timings) if (t.Best != t.Start || t.Original != 0) foreach (string q in t.Questions) v[q] = t.Best;
        string e = Write(p, v); if (e.Length > 0) return e;
        p.Active = true; p.Phase = ""; p.Note = ""; p.Save();
        return Step(p);
    }
    public static string RestoreOriginal()
    {
        HwRamPlan p = HwRamPlan.Load(); Dictionary<string, int> v = new Dictionary<string, int>();
        foreach (HwRamTiming t in p.Timings) foreach (string q in t.Questions) v[q] = t.Original;
        string savedMode = p.ModeQ; p.ModeQ = "";   // keep the timing mode as is when going back (0 = Auto values)
        string e = Write(p, v); p.ModeQ = savedMode;
        if (e.Length > 0) return e;
        p.Active = false; p.Phase = "stopped"; p.Note = "Original timings written - restart to apply."; p.Save();
        HwStore st = HwStore.Load(); st.Record("RAM tuner", "restored the original timings"); st.Save();
        return "";
    }
}

// ---------------------------------------------------------------- sidebar item: left-aligned, accent bar when selected, badge
class HwNavItem : Control
{
    public bool Selected; public Color Badge = Color.Empty; public string Count = ""; bool hover;
    public HwNavItem()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Cursor = Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float k = Ui.K(g); RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (Selected || hover)
            using (System.Drawing.Drawing2D.GraphicsPath p = Theme.Round(r, 8 * k)) using (SolidBrush b = new SolidBrush(Selected ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p);
        if (Selected) using (SolidBrush a = new SolidBrush(Theme.Accent2)) g.FillRectangle(a, 0, Height * 0.25f, 3 * k, Height * 0.5f);
        float right = Width - 10 * k;
        if (Badge != Color.Empty)
        {
            if (Count.Length > 0)
                using (Font f = Ui.Semi(7.5f))
                {
                    SizeF sz = g.MeasureString(Count, f); float w = Math.Max(sz.Width + 6 * k, 18 * k), h = 16 * k;
                    RectangleF br = new RectangleF(right - w, (Height - h) / 2, w, h);
                    using (System.Drawing.Drawing2D.GraphicsPath p = Theme.Round(br, h / 2)) using (SolidBrush b = new SolidBrush(Badge)) g.FillPath(b, p);
                    using (SolidBrush tb = new SolidBrush(Theme.Bg)) { StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center; g.DrawString(Count, f, tb, br, sf); }
                    right -= w + 6 * k;
                }
            else { using (SolidBrush b = new SolidBrush(Badge)) g.FillEllipse(b, right - 8 * k, Height / 2f - 4 * k, 8 * k, 8 * k); right -= 16 * k; }
        }
        using (Font f = Selected ? Ui.Semi(9.5f) : Ui.Reg(9.5f)) using (SolidBrush tb = new SolidBrush(Selected ? Color.White : hover ? Theme.Text : Theme.Muted))
        {
            StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawString(Text, f, tb, new RectangleF(14 * k, 0, right - 14 * k, Height), sf);
        }
    }
}

// ---------------------------------------------------------------- RAM tuning page: quick tools + auto-tuner
partial class HardwareForm
{
    string dimmMsg = "", benchMsg = "", testMsg = "", tunerMsg = ""; HwRamPlan draft; Label liveLbl; System.Windows.Forms.Timer liveTimer;
    int TunerPage(int y, int W, float k)
    {
        int lx = (int)(16 * k);
        PCard q = new PCard(body, "Temperature, benchmark, stress test", 0, y, W, 10); int ry = (int)(42 * k);
        if (dimmMsg.Length > 0) ry = Para(q, dimmMsg, ry, W, k, Theme.Text);
        if (benchMsg.Length > 0) ry = Para(q, benchMsg, ry, W, k, Theme.Text);
        if (testMsg.Length > 0) ry = Para(q, testMsg, ry, W, k, testMsg.StartsWith("Passed") ? CGood : CWarn);
        Ui.Button(q, "RAM temperature", lx, ry, (int)(160 * k), (int)(34 * k), false, delegate
        { Busy("Reading the RAM sensors...", delegate { List<double> t; string e = HwDimmTemp.Read(out t); dimmMsg = e.Length > 0 ? "RAM temperature: " + e : "RAM temperature: " + string.Join(", ", t.ConvertAll<string>(delegate(double x) { return x.ToString("0.0") + " C"; }).ToArray()) + (t.Exists(delegate(double x) { return x >= 55; }) ? " - warm: DDR5 above ~55 C needs more frequent refresh, so keep tREFI lower or add airflow." : ""); return ""; }, "Done."); });
        Ui.Button(q, "Benchmark", lx + (int)(170 * k), ry, (int)(130 * k), (int)(34 * k), false, delegate
        { Busy("Benchmarking memory (about 20 s)...", delegate { double l, b; HwMemBench.Run(out l, out b); benchMsg = "Benchmark: latency " + l.ToString("0.0") + " ns, read bandwidth " + b.ToString("0.0") + " GB/s (CuteTool's own test - compare it only with itself, before and after a change)."; return ""; }, "Benchmark done."); });
        Ui.Button(q, "Stress test (30 min)", lx + (int)(310 * k), ry, (int)(180 * k), (int)(34 * k), false, delegate
        {
            if (!Ask("Test most of your free RAM for 30 minutes? The PC stays usable but slow; don't game meanwhile.")) return;
            Busy("Stress-testing RAM (30 min) - progress below...", delegate
            {
                HwMemTest.Result r = HwMemTest.Run(30, null, delegate(string s) { HwRamTuner.Live = "Stress test: " + s; }, 0);
                testMsg = (r.Passed ? "Passed: " : "Not passed: ") + r.Passes + " passes over " + r.GB.ToString("0") + " GB in " + r.Minutes.ToString("0") + " min" + (r.Note.Length > 0 ? " - " + r.Note : "") + ". A pass is a good sign, not proof: TestMem5 / Karhu for several hours is the real check."; return "";
            }, "Stress test finished.");
        });
        ry += (int)(46 * k);
        ry = Para(q, "CuteTool's stress test writes and checks 4 patterns over ~85% of free RAM on every core. It finds most unstable settings within minutes, but dedicated tools running for hours catch rarer errors.", ry, W, k, Theme.Muted);
        q.Height = ry; y += q.Height + (int)(12 * k);

        HwRamPlan p = HwRamPlan.Load();
        PCard c = new PCard(body, "RAM auto-tuner", 0, y, W, 10); ry = (int)(42 * k);
        ry = Para(c, "Tightens one timing at a time, in this order: tREFI, tRFC, tRRD, tFAW, tWTR, tRTP, tWR, tRAS, tRP, tRCD, tCL. Each step: write it to the BIOS (SCEWIN) -> restart -> check the BIOS kept it and the memory controller runs it -> stress-test -> keep it, or go back to the last value that passed. Voltages and the memory speed are never changed. At the end: a long final test and a before/after benchmark.", ry, W, k, Theme.Muted);
        ry = Para(c, "How long: about 20-40 steps x (restart + test) - with 20 min per step that's roughly a day of mostly unattended time, plus the final test. Unstable RAM can corrupt files that are being written, so back up anything important first, and don't use the PC for real work while it runs.", ry, W, k, CWarn);
        if (tunerMsg.Length > 0) ry = Para(c, tunerMsg, ry, W, k, Theme.Accent2);
        if (p.Active || p.Phase == "stopped" || p.Phase == "done")
        {
            HwRamTiming t = p.CurT();
            string ph = p.Phase == "await-reboot" ? "waiting for a restart to test " + (t != null ? t.Name + " " + p.Pending : "") : p.Phase == "revert-reboot" ? "waiting for a restart to go back to " + (t != null ? t.Name + " " + t.Best : "") :
                        p.Phase == "testing" ? "testing " + (t != null ? t.Name + " " + p.Pending : "") : p.Phase == "final" ? "final " + p.FinalHours + " h test" : p.Phase;
            ry = Para(c, "Status: " + ph + (p.Note.Length > 0 ? ". " + p.Note : ""), ry, W, k, p.Phase == "stopped" ? CWarn : Theme.Text);
            liveLbl = Ui.Wrap(c, HwRamTuner.Live, lx, ry, W - 2 * lx, (int)(22 * k), Theme.Accent2, 9f); ry += (int)(28 * k);
            if (liveTimer == null) { liveTimer = new System.Windows.Forms.Timer(); liveTimer.Interval = 2000; liveTimer.Tick += delegate { if (liveLbl != null && !liveLbl.IsDisposed) liveLbl.Text = HwRamTuner.Live; }; liveTimer.Start(); FormClosed += delegate { liveTimer.Dispose(); }; }
            int bx = lx;
            if (p.Active) { Ui.Button(c, "Continue now", bx, ry, (int)(140 * k), (int)(34 * k), true, delegate { Busy("RAM tuner working (see the status line)...", delegate { HwRamTuner.Continue(); return ""; }, "RAM tuner step done."); }); bx += (int)(150 * k); }
            if (p.Active) { Ui.Button(c, "Stop test", bx, ry, (int)(110 * k), (int)(34 * k), false, delegate { HwRamTuner.StopRequested = true; status.Text = "Stopping after the current pass..."; }); bx += (int)(120 * k); }
            if (p.Phase == "stopped" && p.Timings.Count > 0) { Ui.Button(c, "Resume", bx, ry, (int)(110 * k), (int)(34 * k), true, delegate { Busy("Writing the values that passed...", delegate { string e = HwRamTuner.Resume(); tunerMsg = e.Length > 0 ? "" : "Written - restart to continue."; return e; }, "Restart to continue."); }); bx += (int)(120 * k); }
            if (p.Timings.Count > 0) Ui.Button(c, "Restore original timings", bx, ry, (int)(210 * k), (int)(34 * k), false, delegate
            { if (!Ask("Write the timings you had before tuning back to the BIOS? Restart afterwards.")) return; Busy("Restoring...", delegate { HwRamTuner.StopRequested = true; string e = HwRamTuner.RestoreOriginal(); tunerMsg = e.Length > 0 ? "" : "Original timings written - restart to apply."; return e; }, "Restart to apply."); });
            ry += (int)(46 * k);
        }
        if (!p.Active)
        {
            Ui.Text(c, "Test per step", lx, ry + (int)(8 * k), Theme.Muted, 9f, false);
            NoWheelComboBox per = Combo(c, new string[] { "10 min", "20 min", "30 min", "60 min" }, 1, lx + (int)(100 * k), ry, (int)(100 * k), k);
            Ui.Text(c, "Final test", lx + (int)(220 * k), ry + (int)(8 * k), Theme.Muted, 9f, false);
            NoWheelComboBox fin = Combo(c, new string[] { "1 h", "2 h", "4 h", "8 h" }, 1, lx + (int)(300 * k), ry, (int)(80 * k), k);
            CheckBox auto = new CheckBox(); auto.Text = "Restart automatically between steps"; auto.ForeColor = Theme.Text; auto.BackColor = Color.Transparent; auto.Font = Ui.Reg(9f); auto.AutoSize = true; auto.Location = new Point(lx + (int)(400 * k), ry + (int)(6 * k)); c.Controls.Add(auto);
            ry += (int)(44 * k);
            Ui.Button(c, "Make a plan", lx, ry, (int)(140 * k), (int)(34 * k), false, delegate
            {
                Busy("Reading the BIOS and the memory controller...", delegate
                {
                    HwBiosDump d; string e = HwBios.Export(HwBios.Latest, out d); if (e.Length > 0) return e;
                    List<HwMemChannel> ch = null; if (File.Exists(HwMemTimings.ModFile)) HwMemTimings.Read(out ch);
                    List<double> temps; bool hasT = HwDimmTemp.Read(out temps).Length == 0;
                    HwRamPlan np; e = HwRamTuner.Plan(d, ch, hasT, out np); if (e.Length > 0) { draft = null; return e; }
                    draft = np; tunerMsg = ""; return "";
                }, "Plan ready - check it below.");
            });
            if (draft != null)
            {
                HwRamPlan dp = draft; NoWheelComboBox perC = per, finC = fin; CheckBox autoC = auto;
                Ui.Button(c, "Start tuning", lx + (int)(150 * k), ry, (int)(140 * k), (int)(34 * k), true, delegate
                {
                    dp.TestMinutes = new double[] { 10, 20, 30, 60 }[Math.Max(0, perC.SelectedIndex)]; dp.FinalHours = new double[] { 1, 2, 4, 8 }[Math.Max(0, finC.SelectedIndex)];
                    if (!Ask("Start the RAM auto-tuner?\n\n- " + dp.Timings.Count + " timings, " + dp.TestMinutes + " min stress test per step, " + dp.FinalHours + " h final test.\n- Each step needs a restart" + (autoC.Checked ? " (CuteTool restarts automatically, with a 60 s warning you can cancel with 'shutdown /a')." : ".") + "\n- If a step doesn't boot, the board falls back after a few tries, or clear CMOS; CuteTool notices and stops.\n- Unstable RAM can corrupt files being written: back up first, no real work while it runs.\n- Save a BIOS profile now (Save & Exit > Save Profiles).\n\nContinue?")) return;
                    Busy("Starting (baseline benchmark, then writing the first step)...", delegate { string e = HwRamTuner.Begin(dp, autoC.Checked); draft = null; if (e.Length == 0) { HwRamPlan s2 = HwRamPlan.Load(); if (s2.Phase == "await-reboot") { if (s2.Auto) HwRamTuner.Restart("first step written."); tunerMsg = s2.Auto ? "First step written - restarting in 60 s." : "First step written - restart to test it."; } } return e; }, "RAM tuner started.");
                });
            }
            ry += (int)(46 * k);
        }
        c.Height = ry + (int)(6 * k); y += c.Height + (int)(12 * k);
        HwRamPlan show = draft ?? (p.Timings.Count > 0 ? p : null);
        if (show != null)
        {
            HwGroup g = new HwGroup(show == draft ? "Plan (not started)" : "Timings");
            foreach (HwRamTiming t in show.Timings)
                g.Add(t.Name, (t.Original == 0 ? "Auto (" + t.Start + ")" : t.Start.ToString()) + (t.Best != t.Start ? " -> " + t.Best + " (passed)" : "") + "   " + (t.Up ? "up to " + t.Ceil : "down to at most " + t.Floor + " in steps of " + t.Step) + (t.Done ? "   done" + (t.Fails > 0 ? ", limit found" : "") : ""));
            if (show.ModeQ.Length > 0) g.Add(show.ModeQ, show.ModeFrom + " -> " + show.ModeTo + " (needed so typed timings apply)");
            if (show.Note.Length > 0 && show == draft) g.Add("Skipped", show.Note);
            if (show.HasDimmTemp) g.Add("Temperature guard", "a step fails if the RAM reaches " + show.MaxDimmC.ToString("0") + " C; tREFI up to 65535"); else g.Add("Temperature guard", "no RAM temperature sensor readable - tREFI is capped at 32768");
            y = GroupCard(g, y, W, k);
        }
        if (p.Steps.Count > 0)
        {
            HwGroup g = new HwGroup("Tuner log (newest first)");
            for (int i = p.Steps.Count - 1; i >= 0 && i >= p.Steps.Count - 40; i--) { HwRamLog l = p.Steps[i]; g.Add(l.When + "  " + l.Name, (l.To != 0 ? l.From + " -> " + l.To + ": " : "") + l.Result + (l.LatNs > 0 ? "  (" + l.LatNs.ToString("0.0") + " ns, " + l.BwGBs.ToString("0.0") + " GB/s)" : "")); }
            y = GroupCard(g, y, W, k);
        }
        return y;
    }
    NoWheelComboBox Combo(Control parent, string[] items, int sel, int x, int y, int w, float k)
    {
        NoWheelComboBox cb = new NoWheelComboBox(); cb.DropDownStyle = ComboBoxStyle.DropDownList; cb.Items.AddRange(items); cb.SelectedIndex = sel;
        cb.BackColor = Theme.Panel; cb.ForeColor = Theme.Text; cb.Font = Ui.Reg(9.5f); cb.Location = new Point(x, y); cb.Width = w; parent.Controls.Add(cb); return cb;
    }
}
