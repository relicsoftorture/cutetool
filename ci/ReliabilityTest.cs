// CI only (3.40.49): config keeps unknown keys / atomic save / falls back to the last good copy; the updater rejects a
// staged download that isn't the checked version or misses a source file; the Hardware Hub writes its summary file.
// Compiled with PUPPYTOOL.cs: csc /main:ReliabilityTest ... ci\ReliabilityTest.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

static class ReliabilityTest
{
    static int fail = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) fail++; }
    static Dictionary<string, object> J(string f) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f).TrimStart('﻿')); }
    static int Main()
    {
        // Real hidden PowerShell fixture: no registry or hardware changes.
        string jobs = Path.Combine(Path.GetTempPath(), "CuteTool log test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(jobs);
        try {
            string script = Path.Combine(jobs, "fixture test.ps1"), output, log;
            File.WriteAllText(script, "Write-Output 'hello'; exit 0");
            string error = TrayApp.CaptureScript("fixture", script, "", out output, out log, jobs);
            Check(error == "" && output.Contains("hello") && File.ReadAllText(log).Contains("SUCCESS"), "script: successful action captured");
            File.WriteAllText(script, "Write-Output 'before'; [Console]::Error.WriteLine('failure detail'); exit 17");
            error = TrayApp.CaptureScript("fixture", script, "", out output, out log, jobs);
            string body = File.ReadAllText(log);
            Check(error.Contains("17") && body.Contains("failure detail") && body.Contains("before") && body.Contains("ERROR"), "script: nonzero exit and output streams captured");
            error = TrayApp.CaptureScript("missing", Path.Combine(jobs,"absent.ps1"), "", out output, out log, jobs);
            Check(error.Length > 0 && File.ReadAllText(log).Contains("ERROR"), "script: missing file logged");
        } finally { Directory.Delete(jobs, true); }
        Directory.CreateDirectory(Config.Root);
        string f = Config.FilePath, bak = f + ".bak";
        if (File.Exists(f)) File.Delete(f); if (File.Exists(bak)) File.Delete(bak);

        // 1. unknown keys survive a save
        File.WriteAllText(f, "{\"mode\":\"Desktop\",\"windowsPin\":\"off\",\"futureKey\":{\"a\":1},\"switchBackSeconds\":45}");
        Config c = Config.Load();
        Check(c.Mode == "Desktop" && c.SwitchBack == 45, "config: known keys load");
        c.Mode = "LowLatency"; c.Save();
        Dictionary<string, object> d = J(f);
        Check(Convert.ToString(d["mode"]) == "LowLatency", "config: save writes the change");
        Check(d.ContainsKey("windowsPin") && Convert.ToString(d["windowsPin"]) == "off", "config: script key windowsPin kept");
        Check(d.ContainsKey("futureKey"), "config: unknown nested key kept");
        Check(File.Exists(bak) && Convert.ToString(J(bak)["mode"]) == "Desktop", "config: previous file kept as .bak");
        Check(!File.Exists(f + ".tmp"), "config: no temp file left");
        Check(Config.Extra("windowsPin") == "off" && Config.Extra("nope") == "", "config: Extra() reads script keys");

        // 2. damaged file -> last good copy
        File.WriteAllText(f, "{\"mode\":\"Desk");   // truncated write
        Config c2 = Config.Load();
        Check(c2.Mode == "Desktop", "config: damaged file falls back to .bak (got " + c2.Mode + ")");
        File.WriteAllText(bak, "garbage"); File.WriteAllText(f, "also garbage");
        Check(Config.Load().Mode == "LowLatency", "config: both damaged -> defaults, no crash");
        File.Delete(f); File.Delete(bak);
        new Config().Save();
        Check(File.Exists(f) && !File.Exists(bak), "config: first save without an existing file");

        // 3. staged update verification
        GhApp a = GitHub.Apps[0];
        string root = Path.Combine(Path.GetTempPath(), "rel-test-" + Guid.NewGuid().ToString("N"));
        string pt = Path.Combine(root, "PUPPYTOOL");
        Directory.CreateDirectory(pt);
        File.WriteAllText(Path.Combine(pt, "version.txt"), "3.40.49\n");
        File.WriteAllText(Path.Combine(pt, "Install-PUPPYTOOL.ps1"), "foreach ($f in 'version.txt', 'PUPPYTOOL.cs', 'PUPPYTOOL-Hardware.cs', 'PUPPYTOOL.ps1') { }");
        File.WriteAllText(Path.Combine(pt, "PUPPYTOOL.cs"), "class A {}");
        File.WriteAllText(Path.Combine(pt, "PUPPYTOOL-Hardware.cs"), "class B {}");
        Check(GitHub.VerifyStaged(root, a, new Version(3, 40, 49)) == "", "update: complete staged copy accepted");
        string r = GitHub.VerifyStaged(root, a, new Version(3, 40, 50));
        Check(r.Contains("3.40.49") && r.Contains("3.40.50"), "update: version mismatch rejected (" + r + ")");
        File.WriteAllText(Path.Combine(pt, "PUPPYTOOL-Hardware.cs"), "");
        r = GitHub.VerifyStaged(root, a, new Version(3, 40, 49));
        Check(r.Contains("PUPPYTOOL-Hardware.cs"), "update: empty source rejected (" + r + ")");
        File.Delete(Path.Combine(pt, "PUPPYTOOL-Hardware.cs"));
        Check(GitHub.VerifyStaged(root, a, new Version(3, 40, 49)).Contains("missing"), "update: missing source rejected");
        File.Delete(Path.Combine(pt, "Install-PUPPYTOOL.ps1"));
        Check(GitHub.VerifyStaged(root, a, new Version(3, 40, 49)).Contains("Install-PUPPYTOOL.ps1"), "update: missing installer rejected");
        Directory.Delete(root, true);
        // the real installer in this repo passes its own check (every compiled source is in its file list)
        string repo = Path.GetFullPath(".");
        Version mine = GitHub.Ver(File.ReadAllText(Path.Combine(repo, @"PUPPYTOOL\version.txt")));
        r = GitHub.VerifyStaged(repo, a, mine);
        Check(r == "", "update: this checkout verifies as " + mine + (r.Length > 0 ? " (" + r + ")" : ""));

        // A false-positive game detector must never block CuteTool updates. Trinity's policy is separate.
        string source = File.ReadAllText(Path.Combine(repo, @"PUPPYTOOL\PUPPYTOOL.cs"));
        int updateStart = source.IndexOf("public void CheckUpdates(bool manual)", StringComparison.Ordinal);
        int trinityStart = source.IndexOf("// Trinity never blocks CuteTool update discovery or installation.", updateStart, StringComparison.Ordinal);
        string updateCode = source.Substring(updateStart, trinityStart - updateStart);
        Check(!updateCode.Contains("activeGame") && !updateCode.Contains("GameDetect") && !updateCode.Contains("gameNow"), "update: no game-detection prerequisite");
        Check(updateCode.Contains("if (netTestRunning)") && updateCode.Contains("Finish the network test"), "update: network-test safety preserved");

        // Published asset selection must not accept draft/prerelease, incomplete or source zip assets.
        string releaseJson = "{\"tag_name\":\"v3.48.15\",\"draft\":false,\"prerelease\":false,\"body\":\"notes\",\"assets\":[{\"name\":\"source.zip\",\"id\":1,\"state\":\"uploaded\",\"size\":3},{\"name\":\"puppytool-3.48.15.zip\",\"id\":2,\"state\":\"uploaded\",\"size\":3,\"digest\":\"sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\"}]}";
        GhRelease release = GitHub.ParseRelease(releaseJson);
        Check(release.Version == new Version(3,48,15) && release.AssetId == "2" && release.Size == 3, "update: selects exact published asset");
        foreach (string bad in new string[] { releaseJson.Replace("\"prerelease\":false","\"prerelease\":true"), releaseJson.Replace("puppytool-3.48.15.zip","other.zip"), releaseJson.Replace("sha256:","md5:"), releaseJson.Replace("\"state\":\"uploaded\"","\"state\":\"new\"") })
        {
            bool rejected = false; try { GitHub.ParseRelease(bad); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "update: rejects invalid release metadata");
        }
        string archive = Path.GetTempFileName();
        try {
            File.WriteAllBytes(archive, new byte[] {97,98,99});
            GitHub.VerifyArchive(archive, release); Check(true, "update: exact SHA-256 accepted");
            File.WriteAllBytes(archive, new byte[] {97,98,100});
            bool rejected = false; try { GitHub.VerifyArchive(archive, release); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "update: same-size corrupted archive rejected");
            File.WriteAllBytes(archive, new byte[] {97,98});
            rejected = false; try { GitHub.VerifyArchive(archive, release); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "update: truncated archive rejected");
        } finally { File.Delete(archive); }

        // A temporary GSMTC failure or transient disappearing taskbar scan must not flicker.
        DateTime now = DateTime.UtcNow;
        Check(MediaSession.KeepBar(true, now.AddSeconds(-5), DateTime.MinValue, now), "media: transient metadata timeout keeps bar");
        Check(MediaSession.KeepBar(true, now.AddSeconds(-5), now.AddSeconds(-5), now), "media: transient empty session keeps bar");
        Check(!MediaSession.KeepBar(true, now.AddSeconds(-8), now.AddSeconds(-6), now), "media: confirmed closed session hides");
        Check(!MediaSession.KeepBar(true, now.AddSeconds(-12), DateTime.MinValue, now), "media: stale metadata eventually hides");
        Check(!MediaSession.KeepBar(false, now, DateTime.MinValue, now), "media: no session never invents media");
        Check(TrayHost.KeepScan(now.AddSeconds(-4), now) && !TrayHost.KeepScan(now.AddSeconds(-5),now), "media: layout cache expires after bounded grace");
        
        string pf = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetEnvironmentVariable("ProgramFiles");
        Check(GameDetect.Ignored("topbar", Path.Combine(pf, @"topbar\topbar.exe")) && !GameDetect.Ignored("game", @"d:\games\topbar\game.exe"), "games: WinRust ignored, other paths not");
        // 4. Hardware Hub summary file
        string sum = HwDiscovery.SummaryPath; if (File.Exists(sum)) File.Delete(sum);
        HwDiscovery.Run(null);
        Check(File.Exists(sum), "hub: hardware-summary.json written by a scan");
        if (File.Exists(sum)) { Dictionary<string, object> s = J(sum); Console.WriteLine("     cpu=" + s["cpu"] + " board=" + s["board"] + " gpu=" + s["gpu"]); Check(Convert.ToString(s["cpu"]).Length > 0, "hub: summary has the CPU"); }

        Console.WriteLine(fail == 0 ? "RELIABILITY OK" : fail + " FAILED");
        return fail == 0 ? 0 : 1;
    }
}

