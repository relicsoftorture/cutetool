// Discord input helper (3.45).
//
// Discord's native module discord_utils.node runs a background thread that watches the keyboard and mouse (global keybinds,
// push-to-talk, overlay input). Pausing that single thread stops the extra input polling while a game runs. This is the
// publicly known "Discord input thread" technique, written from scratch for CuteTool.
//
// Rules this file keeps:
//  - only threads of Discord's own client process are opened (Discord, DiscordPTB, DiscordCanary, DiscordDevelopment, from a Discord folder);
//  - a game process is never opened, listed or touched (GameGuard.IsGame is checked for every process);
//  - nothing is injected, no file or memory of Discord is changed; a thread is only suspended and resumed;
//  - every paused thread is resumed when the setting goes to Off, when Discord closes, and when CuteTool exits.
//
// C# 5 only (the installed csc is the one that ships with Windows).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

sealed class DiscordInputState
{
    public int Processes;                 // Discord client processes found
    public bool ModuleFound;              // discord_utils.node is loaded in one of them
    public int Matched;                   // threads whose start address is inside discord_utils.node
    public int Paused;                    // threads CuteTool is holding paused right now
    public string Note = "";
}

static class DiscordInput
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetProcessIdOfThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationThread(IntPtr h, int infoClass, out IntPtr info, int len, IntPtr ret);

    const uint THREAD_SUSPEND_RESUME = 0x0002, THREAD_QUERY_INFORMATION = 0x0040;
    const int ThreadQuerySetWin32StartAddress = 9;
    const string ModuleName = "discord_utils.node";
    static readonly string[] ClientNames = new string[] { "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment" };

    public static volatile int Mode;      // 0 off, 1 only while a game runs, 2 always (CuteTool sets 2 whenever Thread boost is on)
    static Func<bool> gameRunning;
    static bool started;
    static readonly object gate = new object();
    static readonly Dictionary<uint, int> paused = new Dictionary<uint, int>();           // thread id -> process id
    static readonly HashSet<string> recovered = new HashSet<string>();                    // "pid:start" already checked for a stale suspend count

    sealed class Target { public Process P; public List<uint> Threads = new List<uint>(); }

    // ---- finding the threads
    static bool IsDiscordClient(Process p)
    {
        try
        {
            string path = p.MainModule.FileName.ToLowerInvariant();
            if (!path.Contains("\\discord")) return false;             // %LOCALAPPDATA%\Discord\app-x\Discord.exe and the PTB / Canary folders
            if (GameGuard.IsGame(p.Id)) return false;                  // never anything that looks like a game
            return true;
        }
        catch { return false; }
    }
    static bool StartsInside(uint tid, long lo, long hi)
    {
        IntPtr h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_QUERY_INFORMATION, false, tid);
        if (h == IntPtr.Zero) return false;
        try
        {
            IntPtr start;
            if (NtQueryInformationThread(h, ThreadQuerySetWin32StartAddress, out start, IntPtr.Size, IntPtr.Zero) != 0) return false;
            long a = start.ToInt64(); return a >= lo && a < hi;
        }
        finally { CloseHandle(h); }
    }
    static List<Target> Find(DiscordInputState st)
    {
        List<Target> found = new List<Target>();
        foreach (string n in ClientNames)
        {
            Process[] ps; try { ps = Process.GetProcessesByName(n); } catch { continue; }
            foreach (Process p in ps)
            {
                if (!IsDiscordClient(p)) { p.Dispose(); continue; }
                st.Processes++;
                Target t = new Target(); t.P = p;
                try
                {
                    long lo = 0, hi = 0;
                    foreach (ProcessModule m in p.Modules)
                        if (string.Equals(m.ModuleName, ModuleName, StringComparison.OrdinalIgnoreCase)) { lo = m.BaseAddress.ToInt64(); hi = lo + m.ModuleMemorySize; break; }
                    if (hi > lo)
                    {
                        st.ModuleFound = true;
                        foreach (ProcessThread th in p.Threads) if (StartsInside((uint)th.Id, lo, hi)) t.Threads.Add((uint)th.Id);
                        st.Matched += t.Threads.Count;
                    }
                }
                catch (Win32Exception) { st.Note = "Windows would not let CuteTool list Discord's modules (is Discord running as administrator?)."; }
                catch (InvalidOperationException) { }
                catch (Exception ex) { st.Note = ex.Message; }
                found.Add(t);
            }
        }
        return found;
    }
    static void Release(List<Target> ts) { foreach (Target t in ts) { try { t.P.Dispose(); } catch { } } }
    static string StartKey(Process p) { try { return p.Id + ":" + p.StartTime.Ticks; } catch { return p.Id + ":?"; } }

    // ---- public actions (all safe to call from any thread)
    public static DiscordInputState Scan()
    {
        DiscordInputState st = new DiscordInputState();
        lock (gate)
        {
            List<Target> ts = Find(st); Release(ts);
            st.Paused = paused.Count;
        }
        if (st.Processes == 0) st.Note = "Discord is not running.";
        else if (!st.ModuleFound && st.Note.Length == 0) st.Note = "Discord is running, but " + ModuleName + " is not loaded in it (nothing to pause).";
        else if (st.ModuleFound && st.Matched == 0 && st.Note.Length == 0) st.Note = "Found " + ModuleName + ", but no thread started from it, so this Discord version cannot be handled and nothing is changed.";
        return st;
    }
    public static int Pause()
    {
        int count = 0;
        lock (gate)
        {
            DiscordInputState st = new DiscordInputState();
            List<Target> ts = Find(st);
            try
            {
                foreach (Target t in ts)
                {
                    string key = StartKey(t.P);
                    bool first = recovered.Add(key);
                    foreach (uint tid in t.Threads)
                    {
                        if (paused.ContainsKey(tid)) { count++; continue; }
                        IntPtr h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_QUERY_INFORMATION, false, tid);
                        if (h == IntPtr.Zero) continue;
                        try
                        {
                            // a thread left suspended by an earlier CuteTool run (crash, kill) would otherwise end up suspended twice
                            if (first) for (int i = 0; i < 8; i++) { uint prev = ResumeThread(h); if (prev == 0 || prev == uint.MaxValue || prev == 1) break; }
                            if (SuspendThread(h) != uint.MaxValue) { paused[tid] = t.P.Id; count++; }
                        }
                        finally { CloseHandle(h); }
                    }
                }
            }
            finally { Release(ts); }
        }
        return count;
    }
    public static int ResumeAll()
    {
        int n = 0;
        lock (gate)
        {
            foreach (KeyValuePair<uint, int> kv in paused)
            {
                IntPtr h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_QUERY_INFORMATION, false, kv.Key);
                if (h == IntPtr.Zero) continue;   // the thread is gone (Discord closed)
                try { if ((int)GetProcessIdOfThread(h) == kv.Value && ResumeThread(h) != uint.MaxValue) n++; }
                finally { CloseHandle(h); }
            }
            paused.Clear();
        }
        return n;
    }
    public static int PausedCount { get { lock (gate) return paused.Count; } }
    static bool AllPausedAlive()
    {
        lock (gate)
        {
            foreach (KeyValuePair<uint, int> kv in paused)
            {
                try { using (Process p = Process.GetProcessById(kv.Value)) { if (p.HasExited) return false; } } catch { return false; }
            }
            return true;
        }
    }

    // ---- the background loop (started once by the tray app)
    public static void Start(int mode, Func<bool> gameIsRunning)
    {
        Mode = mode; gameRunning = gameIsRunning;
        if (started) return; started = true;
        Thread t = new Thread(Loop); t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Name = "discord-input"; t.Start();
    }
    static void Loop()
    {
        while (true)
        {
            try
            {
                int m = Mode;
                bool want = m == 2 || (m == 1 && gameRunning != null && gameRunning());
                if (want) { if (PausedCount == 0 || !AllPausedAlive()) { if (PausedCount > 0) ResumeAll(); Pause(); } }
                else if (PausedCount > 0) ResumeAll();
            }
            catch { }
            Thread.Sleep(3000);
        }
    }
    public static void Shutdown() { try { ResumeAll(); } catch { } }
}

// ---- the page (Discord group)
class DiscordInputPage : ToolPage
{
    readonly PSeg mode; readonly Label state = LookUi.Note("");
    readonly TrayApp app;
    public DiscordInputPage(TrayApp a)
    {
        app = a;
        FlowCard c = Flow.Card("DISCORD INPUT THREAD (PART OF THREAD BOOST)");
        c.Add(56, LookUi.Note("Discord's keybind and overlay module (discord_utils.node) keeps a thread watching your keyboard and mouse. Pausing that one thread stops the extra input polling while you play. Only Discord's own process is touched: no game process is ever opened, nothing is injected and no Discord file is changed."));
        mode = new PSeg(null, new string[] { "Off", "On with Thread boost" }, a != null && !a.Cfg.DiscordInBoost ? 0 : 1, 0, 0, 100);
        mode.Changed += delegate { SetMode(mode.Selected); };
        c.Add(38, mode);
        c.Add(56, LookUi.Note("While it is paused, push-to-talk, Discord's global keybinds and the overlay's keyboard and mouse handling do not work. Use voice activity instead, or leave this Off. Every paused thread is resumed when you choose Off, when Discord closes and when CuteTool exits."));
        FlowCard s = Flow.Card("STATUS");
        s.Add(44, state);
        s.Add(46, Shell.Button("Scan Discord", false, delegate { ScanNow(); }), Shell.Button("Test: pause for 5 seconds", false, delegate { TestPause(); }));
        s.Add(50, LookUi.Note("Not made or endorsed by Discord, and pausing parts of a running client is not something Discord supports, so it is your choice and risk. It does not touch the game, so it does not interact with anti-cheat, but that is not something CuteTool can guarantee for every game."));
        Flow.Card("STATE").Add(30, Status); Finish();
        ScanNow();
    }
    void SetMode(int m)
    {
        if (app != null) { app.Cfg.DiscordInBoost = m == 1; DiscordInput.Mode = app.Cfg.DiscordMode; app.Cfg.Save(); }
        if (m == 0) Run(delegate { DiscordInput.ResumeAll(); Post(delegate { ScanNow(); }); });
        Say(m == 0 ? "Off. Discord's input thread keeps running as normal." : app != null && !app.Cfg.ThreadBoost ? "On, but Thread boost is off: switch Thread boost on (Home) and it pauses at once." : "On: paused all the time while Thread boost is on.");
    }
    void ScanNow()
    {
        state.Text = "Looking for Discord...";
        Run(delegate
        {
            DiscordInputState st = DiscordInput.Scan();
            string t = st.Processes == 0 ? st.Note : st.Processes + " Discord process" + (st.Processes == 1 ? "" : "es") + ", " + st.Matched + " input thread" + (st.Matched == 1 ? "" : "s") + " found, " + st.Paused + " paused now." + (st.Note.Length > 0 ? "\r\n" + st.Note : "");
            Post(delegate { state.Text = t; });
        });
    }
    void TestPause()
    {
        Say("Pausing for 5 seconds: Discord's keybinds should stop working, then come back.");
        Run(delegate
        {
            int n = DiscordInput.Pause();
            Thread.Sleep(5000);
            if (DiscordInput.Mode == 0) DiscordInput.ResumeAll();
            Post(delegate { Say(n > 0 ? "Paused " + n + " thread(s) for 5 seconds and resumed them." : "Nothing to pause: no input thread was found in this Discord."); ScanNow(); });
        });
    }
}
