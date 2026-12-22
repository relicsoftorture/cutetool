// CI only: NVIDIA package logic on made-up manifests / INFs, catalog membership on a real driver of this Windows.
// csc /main:DriverTest PUPPYTOOL\PUPPYTOOL-Driver.cs ci\DriverTest.cs
using System;
using System.Collections.Generic;
using System.IO;

static class DriverTest
{
    static int fail; static void Ok(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fail++; }
    static string root;
    static void Nvi(string dir, string name, string strings, params string[] deps) { string d = Path.Combine(root, dir); Directory.CreateDirectory(d); string x = ""; foreach (string p in deps) x += "<package type=\"" + p.Split(':')[0] + "\" package=\"" + p.Split(':')[1] + "\"/>"; File.WriteAllText(Path.Combine(d, name.Replace("$", "").Replace("{", "").Replace("}", "") + dir + ".nvi"), "<?xml version=\"1.0\"?><nvi name=\"" + name + "\" version=\"1.0\"><strings>" + strings + "</strings><dependencies>" + x + "</dependencies></nvi>"); }
    static string S(List<string> l) { return string.Join(" ", l.ToArray()); }
    static void Pure()
    {
        Ok(DriverLib.CheckUrl("https://us.download.nvidia.com/Windows/621.47/621.47-desktop-win10-win11-64bit-international-dch-whql.exe") == "", "NVIDIA download address accepted");
        foreach (string u in new string[] { "http://us.download.nvidia.com/a.exe", "https://nvidia.com.evil.example/a.exe", "https://evilnvidia.com/a.exe", "https://user@us.download.nvidia.com/a.exe", "https://us.download.nvidia.com/a.zip", "file:///c:/a.exe", "" }) Ok(DriverLib.CheckUrl(u) != "", "refused: " + u);
        Ok(DriverLib.IsNvidiaSubject("CN=NVIDIA Corporation, OU=IT, O=NVIDIA Corporation, L=Santa Clara, C=US") && !DriverLib.IsNvidiaSubject("CN=NVIDIA Corporation, O=Somebody Else, C=US") && !DriverLib.IsNvidiaSubject("CN=x, O=NVIDIA Corporation Fans, C=US"), "signer: organisation must be NVIDIA Corporation exactly");
        root = Path.Combine(Path.GetTempPath(), "drvtest-" + Guid.NewGuid().ToString("N"));
        Nvi("Display.Driver", "Display.Driver", ""); Nvi("Box", "${{PackageId}}", "<string name=\"PackageId\" value=\"NvContainer\"/>"); Nvi("Box2", "${{PackageId}}", "<string name=\"PackageId\" value=\"NvContainer.LocalSystem\"/><string name=\"RequiredPackage\" value=\"NvContainer\"/>", "requires:${{RequiredPackage}}");
        Nvi("Cpl", "Display.NvApp.NvCPL", "", "requires:NvContainer.LocalSystem"); Nvi("HDAudio", "HDAudio.Driver", "", "after:Display.Driver", "after:Display.ControlPanel"); Nvi("App", "Display.NvApp", "", "requires:NotShipped", "requires:Display.NvApp.NvCPL"); Nvi("Loop", "LoopA", "", "requires:LoopA");
        Dictionary<string, NvPackage> all = DriverLib.Packages(root); Ok(all.Count == 7 && all.ContainsKey("NvContainer.LocalSystem"), "manifests read, placeholders in names filled in");
        NvPlan p = DriverLib.Plan(all, new string[0]); Ok(p.Ok && S(p.Selected) == "Display.Driver" && p.Added.Count == 0 && p.Left.Count == 6, "MINIMAL is the display driver alone");
        p = DriverLib.Plan(all, new string[] { "Display.NvApp.NvCPL" }); Ok(p.Ok && S(p.Added) == "NvContainer.LocalSystem NvContainer" && p.Because["NvContainer"] == "needed by NvContainer.LocalSystem", "Control Panel brings its containers: " + S(p.Added));
        p = DriverLib.Plan(all, new string[] { "Display.ControlPanel" }); Ok(!p.Ok && S(p.Missing) == "Display.ControlPanel", "a package name that does not exist is an error (the old Control Panel box)"); Ok(DriverLib.ControlPanelPackage(all) == "Display.NvApp.NvCPL", "the Control Panel's current package name is found");
        p = DriverLib.Plan(all, new string[] { "Display.NvApp" }); Ok(!p.Ok && S(p.Missing) == "NotShipped", "a missing dependency stops the plan"); p = DriverLib.Plan(all, new string[] { "HDAudio.Driver", "LoopA" }); Ok(p.Ok && p.Added.Count == 0, "'after' is order, not a dependency; a loop ends");
        List<DriverNeed> needs = new List<DriverNeed>(); DriverNeed n = new DriverNeed(); n.Package = "HDAudio.Driver"; n.Needed = true; needs.Add(n); n = new DriverNeed(); n.Package = "USBC"; n.Needed = true; needs.Add(n); Ok(string.Join(" ", DriverLib.Preset("GAMING", all, needs)) == "Display.Driver Display.NvApp.NvCPL HDAudio.Driver", "GAMING adds what is used and exists");
        Ok(DriverLib.ShortVersion("32.0.16.2147") == "621.47" && DriverLib.ShortVersion("") == "", "Windows driver number to NVIDIA number");

        string inf = Path.Combine(root, "t.inf"); File.WriteAllText(inf, "; PCI\\VEN_10DE&DEV_9999 only in a comment\r\n[Version]\r\nCatalogFile = T.CAT\r\nDriverVer = 11/28/2026, 32.0.16.2147\r\n[Manufacturer]\r\n%N% = Dev,NTamd64.10.0...17134,NTamd64.10.0...26200,NTarm64.10.0...22000\r\n[Dev.NTamd64.10.0...17134]\r\n%a% = Sec1, PCI\\VEN_10DE&DEV_2489\r\n[Dev.NTamd64.10.0...26200]\r\n%a% = Sec2, PCI\\VEN_10DE&DEV_2489\r\n%b% = Sec3, PCI\\VEN_10DE&DEV_2489&SUBSYS_40741458\r\n%c% = Sec4, PCI\\VEN_10DE&DEV_7777\r\n[Dev.NTarm64.10.0...22000]\r\n%c% = Sec5, PCI\\VEN_10DE&DEV_5555\r\n[Notes]\r\ntext = PCI\\VEN_10DE&DEV_8888\r\n");
        string[] id = { "PCI\\VEN_10DE&DEV_2489&SUBSYS_40741458&REV_A1", "PCI\\VEN_10DE&DEV_2489&SUBSYS_40741458", "PCI\\VEN_10DE&DEV_2489&CC_030000", "PCI\\VEN_10DE&DEV_2489" };
        InfMatch m = DriverLib.MatchInf(inf, id, 22631, "amd64"); Ok(m.Ok && m.Section == "Sec1" && !m.Exact && m.MinBuild == 17134, "Windows 11 23H2 gets the older section"); m = DriverLib.MatchInf(inf, id, 26200, "amd64"); Ok(m.Ok && m.Section == "Sec3" && m.Exact, "build 26200 gets its own section, the board's own ID wins"); m = DriverLib.MatchInf(inf, new string[] { "PCI\\VEN_10DE&DEV_2489" }, 26200, "amd64"); Ok(m.Section == "Sec2", "without the board ID: the general entry");
        m = DriverLib.MatchInf(inf, new string[] { "PCI\\VEN_10DE&DEV_7777" }, 22631, "amd64"); Ok(!m.Ok && m.Why.StartsWith("needs Windows build 26200"), "too old Windows: " + m.Why); foreach (string x in new string[] { "9999", "8888", "5555" }) Ok(!DriverLib.MatchInf(inf, new string[] { "PCI\\VEN_10DE&DEV_" + x }, 26200, "amd64").Ok, "DEV_" + x + " only appears in a comment / note / ARM list: not supported");
        Directory.Delete(root, true);
    }
    static void Real()
    {
        // any third-party driver in the driver store that still has its catalog next to it
        string repo = Path.Combine(Environment.SystemDirectory, @"DriverStore\FileRepository"); string pick = null;
        foreach (string d in Directory.GetDirectories(repo, "*amd64*")) { string[] c = Directory.GetFiles(d, "*.cat"), i = Directory.GetFiles(d, "*.inf"), s = Directory.GetFiles(d, "*.sys"); if (c.Length != 1 || i.Length != 1 || s.Length == 0) continue; CatalogResult r = DriverLib.CheckPackage(i[0], true, null); Console.WriteLine("     " + Path.GetFileName(d) + ": ok=" + r.Ok + " checked=" + r.Checked + " " + r.Why); if (r.Ok) { pick = d; break; } }
        if (pick == null) { Ok(false, "no driver with its own catalog on this Windows"); return; } Ok(true, "every file of a real driver is in its signed catalog");
        string t = Path.Combine(Path.GetTempPath(), "drvcat-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(t); foreach (string f in Directory.GetFiles(pick)) File.Copy(f, Path.Combine(t, Path.GetFileName(f))); string inf = Directory.GetFiles(t, "*.inf")[0], sys = Directory.GetFiles(t, "*.sys")[0];
        Ok(DriverLib.CheckPackage(inf, true, null).Ok, "a plain copy still passes"); byte[] b = File.ReadAllBytes(sys); b[b.Length / 2] ^= 1; File.SetAttributes(sys, FileAttributes.Normal); File.WriteAllBytes(sys, b); CatalogResult x = DriverLib.CheckPackage(inf, false, null); Ok(!x.Ok && x.Failed == 1, "one changed bit in the .sys file is caught: " + x.Why);
        File.SetAttributes(inf, FileAttributes.Normal); File.AppendAllText(inf, "\r\n; edited\r\n"); x = DriverLib.CheckPackage(inf, false, null); Ok(x.Failed == 2, "an edited INF is caught too"); File.SetAttributes(Directory.GetFiles(t, "*.cat")[0], FileAttributes.Normal); File.Delete(Directory.GetFiles(t, "*.cat")[0]); Ok(!DriverLib.CheckPackage(inf, false, null).Ok, "missing catalog is an error");
        foreach (string f in Directory.GetFiles(t)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(t, true);
        DriverFootprint fp = DriverLib.Footprint(0); Ok(fp.When.Length > 0, "footprint reads without an NVIDIA card (services " + fp.Services + ", modules " + fp.KernelModules + ")"); foreach (DriverNeed n in DriverLib.Needs()) Console.WriteLine("     need " + n.Package + ": " + n.Needed + " - " + n.Reason);
    }
    static int Main(string[] a) { if (a.Length > 1 && a[0] == "--pkg") { foreach (NvPackage p in DriverLib.Packages(a[1]).Values) Console.WriteLine(p.Name + " <- " + S(p.Requires)); NvPlan q = DriverLib.Plan(DriverLib.Packages(a[1]), new string[] { "Display.NvApp.NvCPL", "HDAudio.Driver" }); Console.WriteLine("+ " + S(q.Added) + " | missing " + S(q.Missing) + " | left " + S(q.Left)); InfMatch m = DriverLib.FindInf(Path.Combine(a[1], "Display.Driver"), new string[] { "PCI\\VEN_10DE&DEV_2489" }, 22631, "amd64"); Console.WriteLine(m.Ok + " " + m.Inf + " " + m.Section + " " + m.Why); return 0; } try { Pure(); if (!(a.Length > 0 && a[0] == "--pure")) Real(); } catch (Exception ex) { Console.WriteLine("FAIL " + ex); fail++; } Console.WriteLine(fail == 0 ? "driver tests OK" : fail + " failed"); return fail == 0 ? 0 : 1; }
}
