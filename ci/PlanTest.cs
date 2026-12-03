// CI only: proves the power-plan engine on a clean Windows - reads the whole setting tree (hidden
// included), reports how many settings/values Windows documents, and runs create -> write -> export
// -> delete on a throwaway plan. Compiled with PUPPYTOOL.cs: csc /main:PlanTest ... PUPPYTOOL.cs ci\PlanTest.cs
using System;
using System.Collections.Generic;
using System.IO;

static class PlanTest
{
    static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
    static int Main()
    {
        int fail = 0;
        IntPtr act; PowerGetActiveScheme(IntPtr.Zero, out act);
        Guid scheme = (Guid)System.Runtime.InteropServices.Marshal.PtrToStructure(act, typeof(Guid));
        Console.WriteLine("active scheme " + scheme);

        List<PowerCfg.PSub> subs = PowerCfg.Read(scheme);
        int settings = 0, hidden = 0, range = 0, vals = 0, sDoc = 0, vDoc = 0, undoc = 0, plain = 0;
        foreach (PowerCfg.PSub sub in subs)
        {
            Console.WriteLine("== " + sub.Name + "  {" + PowerCfg.Short(sub.Id) + "}  (" + sub.Settings.Count + ")");
            foreach (PowerCfg.PSetting s in sub.Settings)
            {
                settings++; if (s.Hidden) hidden++; if (s.IsRange) range++;
                if (s.Desc.Length > 0) sDoc++; else undoc++;
                bool hasPlain = PowerDocs.Get(s.Id) != null; if (hasPlain) plain++;
                string line = "   " + (s.Hidden ? "[H] " : "    ") + (hasPlain ? "[DOC] " : "      ") + s.Name + "  {" + s.Id.ToString("D") + "}  ";
                line += s.IsRange ? ("range " + s.Min + ".." + s.Max + " " + s.Units + "  AC=" + s.Ac + " DC=" + s.Dc)
                                  : ("AC=" + s.Show(s.Ac) + " | DC=" + s.Show(s.Dc));
                Console.WriteLine(line);
                foreach (PowerCfg.PVal v in s.Vals) { vals++; if (v.Desc.Length > 0) vDoc++; }
                // show value docs only where Windows has them, to keep the log short
                foreach (PowerCfg.PVal v in s.Vals) if (v.Desc.Length > 0) Console.WriteLine("        - " + v.Name + " = " + v.Value + " : " + Trim(v.Desc));
            }
        }
        Console.WriteLine(string.Format("TOTALS subgroups={0} settings={1} hidden={2} range={3} values={4} | windows-doc settings={5} undoc={6} value-doc={7}",
            subs.Count, settings, hidden, range, vals, sDoc, undoc, vDoc) + " plain-language=" + plain);
        if (subs.Count < 5) { Console.WriteLine("FAIL: too few subgroups"); fail++; }
        if (settings < 30) { Console.WriteLine("FAIL: too few settings"); fail++; }
        if (hidden < 1) { Console.WriteLine("FAIL: no hidden settings found (hidden read broken)"); fail++; }

        // create -> write -> read back -> export -> delete
        Guid dup = PowerCfg.Duplicate(Balanced);
        Console.WriteLine("duplicate -> " + dup);
        if (dup == Guid.Empty) { Console.WriteLine("FAIL: duplicate"); fail++; }
        else
        {
            PowerCfg.PSetting target = Find(PowerCfg.Read(dup), "54533251", "893dee8e");   // processor minimum state (range 0..100)
            if (target == null) { Console.WriteLine("note: min processor state not found, trying any range setting"); target = FirstRange(PowerCfg.Read(dup)); }
            if (target == null) { Console.WriteLine("FAIL: no range setting to write"); fail++; }
            else
            {
                uint want = target.Min + (target.Max - target.Min) / 3;
                bool w = PowerCfg.Write(dup, target, true, want);
                PowerCfg.PSetting after = Find(PowerCfg.Read(dup), PowerCfg.Short(target.Sub), PowerCfg.Short(target.Id));
                Console.WriteLine("wrote " + target.Name + " AC=" + want + " -> readback " + (after == null ? "?" : after.Ac.ToString()) + " (write " + w + ")");
                if (!w || after == null || after.Ac != want) { Console.WriteLine("FAIL: write/readback"); fail++; }
            }
            string pow = Path.Combine(Path.GetTempPath(), "puppyos-test.pow");
            if (File.Exists(pow)) File.Delete(pow);
            bool ex = PowerCfg.Export(dup, pow);
            Console.WriteLine("export -> " + ex + " (" + (ex ? new FileInfo(pow).Length + " bytes" : "none") + ")");
            if (!ex) { Console.WriteLine("FAIL: export"); fail++; }
            PowerCfg.Delete(dup);
            if (File.Exists(pow)) File.Delete(pow);
        }
        Console.WriteLine(fail == 0 ? "plan check OK" : fail + " plan check(s) failed");
        return fail == 0 ? 0 : 1;
    }
    static string Trim(string s) { s = s.Replace("\r", " ").Replace("\n", " "); return s.Length > 110 ? s.Substring(0, 110) + "..." : s; }
    static PowerCfg.PSetting Find(List<PowerCfg.PSub> subs, string subPfx, string setPfx)
    {
        foreach (PowerCfg.PSub sub in subs) if (PowerCfg.Short(sub.Id).StartsWith(subPfx.Substring(0, Math.Min(8, subPfx.Length))))
            foreach (PowerCfg.PSetting s in sub.Settings) if (PowerCfg.Short(s.Id).StartsWith(setPfx.Substring(0, Math.Min(8, setPfx.Length)))) return s;
        return null;
    }
    static PowerCfg.PSetting FirstRange(List<PowerCfg.PSub> subs)
    {
        foreach (PowerCfg.PSub sub in subs) foreach (PowerCfg.PSetting s in sub.Settings) if (s.IsRange && s.Max > s.Min) return s;
        return null;
    }
    [System.Runtime.InteropServices.DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
}
