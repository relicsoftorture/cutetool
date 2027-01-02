// PUPPYTOOL-Bench.cs - frame-time metrics, saved sessions and honest A/B comparisons (C# 5).
// Extends the match report (PresentMon) - it is not a second recorder.
//
// How every number is calculated (also shown on the Compare page):
//   Average FPS      1000 x frames / sum of frame times (not the average of FPS values)
//   P50/P95/P99/P99.9  nearest-rank percentile of the frame times
//   1% low           1000 / P99 frame time        0.1% low   1000 / P99.9 frame time (needs 10,000 frames)
//   1% low (mean)    1000 / average of the slowest 1% of frames
//   Pacing           average difference between one frame time and the next, in ms
//   Stutters         frames over 2.5x the median and over 8 ms, per minute
//   Confidence       95% interval from Student's t: paired blocks in one match, Welch between matches
// "Input latency" is PresentMon's software estimate (input event to the frame leaving for the display). It is not a
// measurement from the mouse sensor to light on the screen; that needs a hardware tool such as LDAT.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed class Frame { public long Qpc; public double Ms, CpuBusy = double.NaN, GpuBusy = double.NaN, GpuLatency = double.NaN, UntilDisplayed = double.NaN, Input = double.NaN, Click = double.NaN; public bool Dropped; }

static class FrameCsv
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static int Col(string[] h, params string[] names) { foreach (string n in names) for (int i = 0; i < h.Length; i++) if (string.Equals(h[i].Trim().TrimStart('\uFEFF'), n, StringComparison.OrdinalIgnoreCase)) return i; return -1; }
    static double Num(string[] f, int c) { double v; return c >= 0 && c < f.Length && double.TryParse(f[c], NumberStyles.Float, Inv, out v) ? v : double.NaN; }
    // PresentMon 1.x, 2.x default and --v2_metrics names. Rows of the busiest swap chain only: launchers, overlays and
    // loading windows of the same program would otherwise be mixed into the game's numbers.
    public static List<Frame> Read(TextReader r)
    {
        List<Frame> best = new List<Frame>(); string head = r.ReadLine(); if (head == null) return best; string[] h = head.Split(',');
        int ms = Col(h, "MsBetweenPresents", "FrameTime"), chain = Col(h, "SwapChainAddress"), qpc = Col(h, "TimeInQPC", "CPUStartQPC", "QPCTime"), cb = Col(h, "MsCPUBusy", "CPUBusy"), gb = Col(h, "MsGPUBusy", "GPUBusy", "msGPUActive"),
            gl = Col(h, "MsGPULatency", "GPULatency"), ud = Col(h, "MsUntilDisplayed", "DisplayLatency"), inp = Col(h, "MsAllInputToPhotonLatency", "AllInputToPhotonLatency", "msSinceInput"), cl = Col(h, "MsClickToPhotonLatency", "ClickToPhotonLatency"), dr = Col(h, "Dropped"), pid = Col(h, "ProcessID");
        if (ms < 0) return best;
        Dictionary<string, List<Frame>> by = new Dictionary<string, List<Frame>>(); string line;
        while ((line = r.ReadLine()) != null)
        {
            string[] f = line.Split(','); Frame x = new Frame(); x.Ms = Num(f, ms); if (double.IsNaN(x.Ms) || x.Ms <= 0 || x.Ms >= 1000) continue;
            if (qpc >= 0 && qpc < f.Length) long.TryParse(f[qpc], NumberStyles.Integer, Inv, out x.Qpc);
            x.CpuBusy = Num(f, cb); x.GpuBusy = Num(f, gb); x.GpuLatency = Num(f, gl); x.UntilDisplayed = Num(f, ud);
            double v = Num(f, inp); if (v > 0 && v < 500) x.Input = v; v = Num(f, cl); if (v > 0 && v < 500) x.Click = v;
            x.Dropped = dr >= 0 ? Num(f, dr) == 1 : ud >= 0 && double.IsNaN(x.UntilDisplayed);
            string key = (pid >= 0 && pid < f.Length ? f[pid] : "") + "|" + (chain >= 0 && chain < f.Length ? f[chain] : ""); List<Frame> l; if (!by.TryGetValue(key, out l)) { l = new List<Frame>(); by[key] = l; } l.Add(x);
        }
        foreach (List<Frame> l in by.Values) if (l.Count > best.Count) best = l;
        return best;
    }
    public static List<Frame> Load(string file) { if (!File.Exists(file)) return new List<Frame>(); using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) using (StreamReader sr = new StreamReader(fs)) return Read(sr); }
}

sealed class FrameStats
{
    public int N; public double Fps = double.NaN, P50 = double.NaN, P95 = double.NaN, P99 = double.NaN, P999 = double.NaN, Low1 = double.NaN, Low01 = double.NaN, Low1Mean = double.NaN, Sd = double.NaN, Pacing = double.NaN, StuttersPerMin = double.NaN, Max = double.NaN,
        CpuBusy = double.NaN, GpuBusy = double.NaN, GpuLatency = double.NaN, Input = double.NaN, Click = double.NaN, DroppedPct = double.NaN, Minutes;
    public int Stutters; public bool Enough01 { get { return N >= 10000; } }
    // nearest rank: the smallest value with at least p of all values at or below it
    public static double Pct(List<double> sorted, double p) { if (sorted.Count == 0) return double.NaN; int i = (int)Math.Ceiling(p * sorted.Count - 1e-9) - 1; return sorted[Math.Max(0, Math.Min(sorted.Count - 1, i))]; }
    static double Median(List<double> l) { if (l.Count == 0) return double.NaN; l.Sort(); return (l[(l.Count - 1) / 2] + l[l.Count / 2]) / 2; }
    public static FrameStats Of(List<Frame> f)
    {
        FrameStats s = new FrameStats(); s.N = f.Count; if (f.Count < 2) return s;
        List<double> v = new List<double>(f.Count), cb = new List<double>(), gb = new List<double>(), gl = new List<double>(), inp = new List<double>(), cl = new List<double>(); double sum = 0, diff = 0; int drop = 0;
        for (int i = 0; i < f.Count; i++)
        {
            Frame x = f[i]; v.Add(x.Ms); sum += x.Ms; if (i > 0) diff += Math.Abs(x.Ms - f[i - 1].Ms); if (x.Dropped) drop++;
            if (!double.IsNaN(x.CpuBusy)) cb.Add(x.CpuBusy); if (!double.IsNaN(x.GpuBusy)) gb.Add(x.GpuBusy); if (!double.IsNaN(x.GpuLatency)) gl.Add(x.GpuLatency); if (!double.IsNaN(x.Input)) inp.Add(x.Input); if (!double.IsNaN(x.Click)) cl.Add(x.Click);
        }
        double mean = sum / f.Count, var = 0; foreach (double d in v) var += (d - mean) * (d - mean);
        v.Sort(); s.Fps = 1000.0 / mean; s.P50 = Pct(v, .5); s.P95 = Pct(v, .95); s.P99 = Pct(v, .99); s.P999 = Pct(v, .999); s.Max = v[v.Count - 1]; s.Low1 = 1000 / s.P99; s.Low01 = 1000 / s.P999;
        int tail = Math.Max(1, (int)Math.Ceiling(v.Count * .01)); double ts = 0; for (int i = v.Count - tail; i < v.Count; i++) ts += v[i]; s.Low1Mean = 1000 / (ts / tail);
        s.Sd = Math.Sqrt(var / (f.Count - 1)); s.Pacing = diff / (f.Count - 1); s.Minutes = sum / 60000; foreach (double d in v) if (d > s.P50 * 2.5 && d > 8) s.Stutters++; s.StuttersPerMin = s.Stutters / Math.Max(1e-6, s.Minutes);
        s.CpuBusy = Median(cb); s.GpuBusy = Median(gb); s.GpuLatency = Median(gl); if (inp.Count > 50) s.Input = Median(inp); if (cl.Count > 20) s.Click = Median(cl); s.DroppedPct = 100.0 * drop / f.Count; return s;
    }
    // which side limits the frame rate; "mixed" when neither is clearly longer
    public string Limit() { if (double.IsNaN(CpuBusy) || double.IsNaN(GpuBusy)) return ""; return GpuBusy > P50 * .9 && GpuBusy > CpuBusy * 1.1 ? "GPU-limited" : CpuBusy > P50 * .9 && CpuBusy > GpuBusy * 1.1 ? "CPU-limited" : Math.Max(CpuBusy, GpuBusy) < P50 * .75 ? "frame cap or waiting" : "mixed"; }
}

sealed class Comparison { public int Na, Nb; public double A, B, Diff, Lo, Hi; public bool Enough; public string Verdict = ""; }
static class Stats
{
    // two-sided 95% Student t, df 1-30, then the usual anchors
    static readonly double[] T = { 12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131, 2.120, 2.110, 2.101, 2.093, 2.086, 2.080, 2.074, 2.069, 2.064, 2.060, 2.056, 2.052, 2.048, 2.045, 2.042 };
    public static double Crit(double df) { if (df < 1) return double.PositiveInfinity; int d = (int)Math.Floor(df); return d <= 30 ? T[d - 1] : d < 40 ? 2.040 : d < 60 ? 2.021 : d < 120 ? 2.000 : 1.980; }
    public static double Mean(List<double> l) { double s = 0; foreach (double d in l) s += d; return l.Count == 0 ? double.NaN : s / l.Count; }
    public static double Var(List<double> l) { double m = Mean(l), v = 0; foreach (double d in l) v += (d - m) * (d - m); return l.Count < 2 ? double.NaN : v / (l.Count - 1); }
    static void Judge(Comparison c, bool lowerIsBetter)
    {
        if (!c.Enough) { c.Verdict = "not enough data (5 of each needed, have " + c.Na + " and " + c.Nb + ")"; return; }
        if (c.Lo <= 0 && c.Hi >= 0) c.Verdict = "no clear difference"; else c.Verdict = (c.Diff < 0) == lowerIsBetter ? "B is better" : "B is worse";
    }
    public static Comparison Paired(List<double> a, List<double> b, bool lowerIsBetter)
    {
        Comparison c = new Comparison(); int n = Math.Min(a.Count, b.Count); c.Na = n; c.Nb = n; List<double> d = new List<double>(); for (int i = 0; i < n; i++) d.Add(b[i] - a[i]);
        c.A = Mean(a.GetRange(0, n)); c.B = Mean(b.GetRange(0, n)); c.Diff = Mean(d); double h = n < 2 ? double.PositiveInfinity : Crit(n - 1) * Math.Sqrt(Var(d) / n); c.Lo = c.Diff - h; c.Hi = c.Diff + h; c.Enough = n >= 5; Judge(c, lowerIsBetter); return c;
    }
    public static Comparison Welch(List<double> a, List<double> b, bool lowerIsBetter)
    {
        Comparison c = new Comparison(); c.Na = a.Count; c.Nb = b.Count; c.A = Mean(a); c.B = Mean(b); c.Diff = c.B - c.A; c.Enough = a.Count >= 5 && b.Count >= 5; double h = double.PositiveInfinity;
        if (a.Count > 1 && b.Count > 1) { double va = Var(a) / a.Count, vb = Var(b) / b.Count, s = va + vb; double df = s <= 0 ? a.Count + b.Count - 2 : s * s / (va * va / (a.Count - 1) + vb * vb / (b.Count - 1)); h = s <= 0 ? 0 : Crit(df) * Math.Sqrt(s); }
        c.Lo = c.Diff - h; c.Hi = c.Diff + h; Judge(c, lowerIsBetter); return c;
    }
    // balanced random order: each pair holds A and B once, in random order
    public static bool[] Order(int pairs, int seed) { Random r = new Random(seed); bool[] o = new bool[pairs * 2]; for (int i = 0; i < pairs; i++) { bool f = r.Next(2) == 0; o[i * 2] = f; o[i * 2 + 1] = !f; } return o; }
}

// ================================================================ comparison inside one match
// Switches one setting off (A) and on (B) in random order while you play, so the map, the shader cache, the temperature
// and the driver are the same for both. The first seconds after each switch are thrown away.
static class LiveAB
{
    public const int BlockSec = 45, SettleSec = 5, Pairs = 8, WarmupSec = 90; public static readonly string[] Kinds = { "ThreadBoost game threads", "Timer resolution" };
    sealed class Block { public bool On; public long From, To; }
    static readonly object gate = new object(); static List<Block> blocks = new List<Block>(); static bool[] order; static int at; static long next; static int kind = -1; static Action<bool> flip; static Action restore;
    public static string LastText = "";
    public static bool Running { get { lock (gate) return kind >= 0; } }
    public static string Status { get { lock (gate) return kind < 0 ? "" : at < 0 ? "Warm-up" : "Block " + (at + 1) + " of " + order.Length; } }
    public static void Start(int k, Action<bool> set, Action putBack)
    {
        lock (gate) { blocks = new List<Block>(); order = Stats.Order(Pairs, Environment.TickCount); at = -1; kind = k; flip = set; restore = putBack; next = Stopwatch.GetTimestamp() + WarmupSec * Stopwatch.Frequency; LastText = ""; }
        Log.W("comparison started: " + Kinds[k] + ", " + Pairs + " pairs of " + BlockSec + " s in random order");
    }
    // called from the tray's 2 s timer
    public static void Tick()
    {
        lock (gate)
        {
            if (kind < 0 || Stopwatch.GetTimestamp() < next) return; long now = Stopwatch.GetTimestamp();
            if (at >= 0) blocks[blocks.Count - 1].To = now;
            at++; if (at >= order.Length) { Done(); return; }
            try { flip(order[at]); } catch (Exception ex) { Log.W("comparison: " + ex.Message); Done(); return; }
            Block b = new Block(); b.On = order[at]; b.From = Stopwatch.GetTimestamp() + SettleSec * Stopwatch.Frequency; blocks.Add(b); next = Stopwatch.GetTimestamp() + BlockSec * Stopwatch.Frequency;
        }
    }
    static void Done() { Action f = restore; kind = -1; flip = null; restore = null; if (f != null) try { f(); } catch { } }
    public static void Stop() { lock (gate) { if (kind < 0) return; if (blocks.Count > 0 && blocks[blocks.Count - 1].To == 0) blocks[blocks.Count - 1].To = Stopwatch.GetTimestamp(); Done(); } }
    // after the match: cut the frames into the blocks and compare
    public static string Analyse(List<Frame> f)
    {
        List<Block> b; lock (gate) { b = blocks; blocks = new List<Block>(); }
        if (b.Count < 2) return ""; List<FrameStats> on = new List<FrameStats>(), off = new List<FrameStats>();
        for (int i = 0; i + 1 < b.Count; i += 2)
        {
            FrameStats x = Cut(f, b[i]), y = Cut(f, b[i + 1]); if (x.N < 500 || y.N < 500) continue;   // menu, loading screen or a lost capture: the whole pair goes
            on.Add(b[i].On ? x : y); off.Add(b[i].On ? y : x);
        }
        LastText = Table("COMPARISON IN THIS MATCH: off (A) against on (B)", off, on, true); return LastText;
    }
    static FrameStats Cut(List<Frame> f, Block b) { List<Frame> l = new List<Frame>(); foreach (Frame x in f) if (x.Qpc >= b.From && x.Qpc < b.To) l.Add(x); return FrameStats.Of(l); }
    public static string Table(string title, List<FrameStats> a, List<FrameStats> b, bool paired)
    {
        CultureInfo ci = CultureInfo.InvariantCulture; StringBuilder s = new StringBuilder(); s.AppendLine(title); s.AppendLine("Runs used: " + a.Count + " and " + b.Count + (paired ? " (pairs)" : ""));
        s.AppendLine(string.Format(ci, "{0,-22}{1,10}{2,10}{3,10}   {4}", "", "A", "B", "change", "95% interval, result"));
        string[] n = { "Average FPS", "1% low FPS", "0.1% low FPS", "P95 frame time ms", "P99 frame time ms", "Pacing ms", "Stutters per min", "Input estimate ms" }; bool[] low = { false, false, false, true, true, true, true, true };
        for (int i = 0; i < n.Length; i++)
        {
            List<double> va = new List<double>(), vb = new List<double>(); for (int k = 0; k < Math.Max(a.Count, b.Count); k++) { double x = k < a.Count ? Pick(a[k], i) : double.NaN, y = k < b.Count ? Pick(b[k], i) : double.NaN; if (paired && (double.IsNaN(x) || double.IsNaN(y))) continue; if (!double.IsNaN(x)) va.Add(x); if (!double.IsNaN(y)) vb.Add(y); }
            if (va.Count == 0 || vb.Count == 0) continue; Comparison c = paired ? Stats.Paired(va, vb, low[i]) : Stats.Welch(va, vb, low[i]); string iv = double.IsInfinity(c.Hi) ? "" : string.Format(ci, "{0:+0.00;-0.00} to {1:+0.00;-0.00}, ", c.Lo, c.Hi);
            string small = i == 2 && a.Count > 0 && !a[0].Enough01 ? " (under 10,000 frames per run: weak)" : "";
            s.AppendLine(string.Format(ci, "{0,-22}{1,10:0.00}{2,10:0.00}{3,10:+0.00;-0.00}   {4}{5}{6}", n[i], c.A, c.B, c.Diff, iv, c.Verdict, small));
        }
        return s.ToString();
    }
    static double Pick(FrameStats f, int i) { switch (i) { case 0: return f.Fps; case 1: return f.Low1; case 2: return f.Low01; case 3: return f.P95; case 4: return f.P99; case 5: return f.Pacing; case 6: return f.StuttersPerMin; default: return f.Input; } }
}

// reads the growing PresentMon file during the match and hands ThreadBoost a p99 every 15 s (its fallback guard)
sealed class FrameTail
{
    readonly string file; long pos; string head = "", rest = ""; DateTime last = DateTime.UtcNow; public FrameTail(string f) { file = f; }
    public double Next()
    {
        if ((DateTime.UtcNow - last).TotalSeconds < 15) return double.NaN; last = DateTime.UtcNow;
        try
        {
            using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (head.Length == 0) { using (StreamReader r = new StreamReader(fs, Encoding.UTF8, true, 4096, true)) head = r.ReadLine() ?? ""; pos = fs.Length; return double.NaN; }
                if (fs.Length <= pos) return double.NaN; int n = (int)Math.Min(8 << 20, fs.Length - pos); byte[] b = new byte[n]; fs.Seek(pos, SeekOrigin.Begin); n = fs.Read(b, 0, n); pos += n;
                string t = rest + Encoding.UTF8.GetString(b, 0, n); int nl = t.LastIndexOf('\n'); if (nl < 0) { rest = t; return double.NaN; } rest = t.Substring(nl + 1);
                List<Frame> f = FrameCsv.Read(new StringReader(head + "\n" + t.Substring(0, nl))); return f.Count < 600 ? double.NaN : FrameStats.Of(f).P99;   // fewer: menu or loading screen
            }
        }
        catch { return double.NaN; }
    }
}

// ================================================================ saved sessions (one JSON line per match)
sealed class Session { public Dictionary<string, object> D = new Dictionary<string, object>(); public string S(string k) { object o; return D.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : ""; } public double N(string k) { double v; return double.TryParse(S(k), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN; } }
static class SessionStore
{
    public static string FilePath { get { return Path.Combine(Config.Root, "match-sessions.jsonl"); } }
    static string Reg(string path, string name) { try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path)) { object v = k == null ? null : k.GetValue(name); return v == null ? "default" : Convert.ToString(v, CultureInfo.InvariantCulture); } } catch { return "?"; } }
    // the settings a later comparison may want to group by, as they were during the match
    public static readonly string[] Factors = { "boost", "timer", "hags", "preemption", "gpuClocks", "gpuDriver", "nicDriver", "windows", "mmcssResponse", "mmcssLazy", "mmcssIdle", "readyQueue", "globalTimer", "quantum" };
    public static readonly string[] FactorNames = { "ThreadBoost mode", "Timer resolution", "GPU scheduling (HAGS)", "GPU preemption", "GPU clocks fixed high", "NVIDIA driver", "Network driver", "Windows build", "MMCSS responsiveness", "MMCSS lazy mode", "MMCSS idle detection", "Shared ready queue", "Global timer requests", "Foreground CPU quantum" };
    public static Dictionary<string, object> Environment_(string boost, string timer)
    {
        Dictionary<string, object> d = new Dictionary<string, object>(); d["boost"] = boost; d["timer"] = timer; const string G = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        string h = Reg(G, "HwSchMode"); d["hags"] = h == "2" ? "on" : h == "1" ? "off" : h; d["preemption"] = Reg(G + @"\Scheduler", "EnablePreemption") == "0" ? "off" : "Windows default";
        d["gpuClocks"] = DevReg("{4d36e968-e325-11ce-bfc1-08002be10318}", "NVIDIA", "DisableDynamicPstate") == "1" ? "fixed high" : "NVIDIA default"; d["gpuDriver"] = DevReg("{4d36e968-e325-11ce-bfc1-08002be10318}", "NVIDIA", "DriverVersion"); d["nicDriver"] = DevReg("{4d36e972-e325-11ce-bfc1-08002be10318}", "Realtek", "DriverVersion");
        foreach (KernelTrial.Setting s in KernelTrial.Settings) if (s.Id != "hags" && s.Id != "preemption") { try { d[s.Id] = KernelTrial.Read(s); } catch { d[s.Id] = "?"; } }
        d["windows"] = Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild") + "." + Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR"); return d;
    }
    public static string DevReg(string cls, string provider, string value)
    {
        try { using (Microsoft.Win32.RegistryKey c = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + cls)) if (c != null) foreach (string s in c.GetSubKeyNames()) { if (s.Length != 4) continue; using (Microsoft.Win32.RegistryKey k = c.OpenSubKey(s)) if (k != null && Convert.ToString(k.GetValue("ProviderName", "")).IndexOf(provider, StringComparison.OrdinalIgnoreCase) >= 0) { object v = k.GetValue(value); return v == null ? "default" : Convert.ToString(v, CultureInfo.InvariantCulture); } } } catch { }
        return "none";
    }
    public static void Add(string game, DateTime start, FrameStats f, Dictionary<string, object> env, Dictionary<string, object> extra)
    {
        Dictionary<string, object> d = new Dictionary<string, object>(env); d["date"] = start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); d["game"] = game; d["frames"] = f.N; d["minutes"] = Math.Round(f.Minutes, 1);
        Put(d, "fps", f.Fps); Put(d, "low1", f.Low1); Put(d, "low01", f.Low01); Put(d, "low1mean", f.Low1Mean); Put(d, "p50", f.P50); Put(d, "p95", f.P95); Put(d, "p99", f.P99); Put(d, "p999", f.P999); Put(d, "sd", f.Sd); Put(d, "pacing", f.Pacing); Put(d, "stutters", f.StuttersPerMin); Put(d, "cpuBusy", f.CpuBusy); Put(d, "gpuBusy", f.GpuBusy); Put(d, "input", f.Input); Put(d, "click", f.Click); Put(d, "dropped", f.DroppedPct); d["limit"] = f.Limit();
        if (extra != null) foreach (KeyValuePair<string, object> k in extra) d[k.Key] = k.Value;
        try { File.AppendAllText(FilePath, new JavaScriptSerializer().Serialize(d) + "\n", new UTF8Encoding(false)); } catch (Exception ex) { Log.W("sessions: " + ex.Message); }
    }
    static void Put(Dictionary<string, object> d, string k, double v) { if (!double.IsNaN(v) && !double.IsInfinity(v)) d[k] = Math.Round(v, 3); }
    public static List<Session> All()
    {
        List<Session> o = new List<Session>(); JavaScriptSerializer js = new JavaScriptSerializer();
        try { if (File.Exists(FilePath)) foreach (string l in File.ReadAllLines(FilePath)) { try { Session s = new Session(); s.D = js.Deserialize<Dictionary<string, object>>(l); if (s.D != null) o.Add(s); } catch { } } } catch { }
        return o;
    }
    public static FrameStats Stats(Session s) { FrameStats f = new FrameStats(); f.N = (int)(double.IsNaN(s.N("frames")) ? 0 : s.N("frames")); f.Fps = s.N("fps"); f.Low1 = s.N("low1"); f.Low01 = s.N("low01"); f.P95 = s.N("p95"); f.P99 = s.N("p99"); f.Pacing = s.N("pacing"); f.StuttersPerMin = s.N("stutters"); f.Input = s.N("input"); return f; }
    // A against B for one factor. Other settings that changed as well are named: they could be the real reason.
    public static string Compare(List<Session> all, string game, string factor, string a, string b)
    {
        List<FrameStats> fa = new List<FrameStats>(), fb = new List<FrameStats>(); Dictionary<string, HashSet<string>> other = new Dictionary<string, HashSet<string>>();
        foreach (Session s in all)
        {
            if (game.Length > 0 && !string.Equals(s.S("game"), game, StringComparison.OrdinalIgnoreCase)) continue; string v = s.S(factor); if (v.Length == 0 || v == "?" || (v != a && v != b)) continue; if (double.IsNaN(s.N("frames")) || s.N("frames") < 3000) continue;
            (v == a ? fa : fb).Add(Stats(s)); foreach (string x in Factors) if (x != factor) { HashSet<string> h; if (!other.TryGetValue(x, out h)) { h = new HashSet<string>(); other[x] = h; } h.Add(s.S(x)); }
        }
        StringBuilder sb = new StringBuilder(LiveAB.Table(FactorNames[Array.IndexOf(Factors, factor)] + ": " + a + " (A) against " + b + " (B)", fa, fb, false)); List<string> mixed = new List<string>(); foreach (KeyValuePair<string, HashSet<string>> k in other) if (k.Value.Count > 1) mixed.Add(FactorNames[Array.IndexOf(Factors, k.Key)]);
        if (mixed.Count > 0) sb.AppendLine("Careful: these also changed between the matches: " + string.Join(", ", mixed.ToArray()) + ".");
        sb.AppendLine("Matches on other maps, modes and days differ by themselves. The comparison inside one match is the stronger test."); return sb.ToString();
    }
}
