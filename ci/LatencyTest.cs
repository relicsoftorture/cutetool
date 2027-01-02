// CI only: runs the latency check for real on the Windows runner (kernel ETW trace, admin).
// Compiled together with PUPPYTOOL.cs: csc /main:LatencyTest ... PUPPYTOOL\PUPPYTOOL.cs ci\LatencyTest.cs
using System;
using System.Diagnostics;
using System.Threading;

static class LatencyTest
{
    static int Main()
    {
        // some CPU work on a few threads so there is scheduling to measure
        for (int i = 0; i < 4; i++) { Thread t = new Thread(delegate() { DateTime end = DateTime.Now.AddSeconds(6); double x = 0; while (DateTime.Now < end) { x += Math.Sqrt(x + 1); Thread.Sleep(0); } }); t.IsBackground = true; t.Start(); }
        LatencyReport r = LatencyTrace.Run(5, true, 0, "", null);
        Console.WriteLine(r.Text());
        int fail = 0;
        if (r.Error.Length > 0) { Console.WriteLine("FAIL: error " + r.Error); fail++; }
        if (r.DpcCount <= 0) { Console.WriteLine("FAIL: no DPCs recorded"); fail++; }
        if (r.MaxDpcUs <= 0 || r.MaxDpcUs > 100000) { Console.WriteLine("FAIL: implausible highest DPC " + r.MaxDpcUs); fail++; }
        if (r.Drivers.Count == 0) { Console.WriteLine("FAIL: no drivers mapped"); fail++; }
        int named = 0; foreach (LatencyDriver d in r.Drivers) if (d.Name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)) named++;
        if (named == 0) { Console.WriteLine("FAIL: no DPC routine mapped to a .sys driver"); fail++; }
        if (r.TopReady.Count == 0) { Console.WriteLine("FAIL: no ready-time data"); fail++; }
        // the match report's part: this process stands in for the game
        int me = Process.GetCurrentProcess().Id; for (int i = 0; i < 3; i++) { Thread w = new Thread(delegate() { DateTime e2 = DateTime.Now.AddSeconds(5); double y = 0; while (DateTime.Now < e2) { y += Math.Sqrt(y + 1); if (((long)y & 1023) == 0) Thread.Sleep(1); } }); w.IsBackground = true; w.Start(); }
        ManualResetEvent awake=new ManualResetEvent(false);Thread sleeper=new Thread(delegate(){awake.Set();DateTime end=DateTime.Now.AddSeconds(5);while(DateTime.Now<end)Thread.Sleep(10);});sleeper.IsBackground=true;sleeper.Start();awake.WaitOne();
        LatencyReport g = LatencyTrace.Run(3, true, me, "LatencyTest", null); Console.WriteLine(g.Text());
        if (g.Error.Length > 0 || g.GameThreads.Count == 0) { Console.WriteLine("FAIL: no thread table for the traced process " + g.Error); fail++; }
        if(g.EventsLost==0&&g.Wakeups.Count==0){Console.WriteLine("FAIL: no verified dispatcher wakeups for traced process");fail++;}
        // a second run must start cleanly (the session from the first one is gone)
        LatencyReport r2 = LatencyTrace.Run(2, false, 0, "", null);
        if (r2.Error.Length > 0) { Console.WriteLine("FAIL: second run: " + r2.Error); fail++; }
        Console.WriteLine(fail == 0 ? "latency check OK" : fail + " check(s) failed");
        return fail == 0 ? 0 : 1;
    }
}
