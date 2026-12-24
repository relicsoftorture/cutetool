// PUPPYTOOL-Tweaks.cs - Windows tweaks list (status, switch, undo), tweak history and dashboard cards (C# 5).
// Every tweak here is a plain Windows registry value (policies, Explorer and sign-in options, service start types).
// Nothing here touches a game process or anti-cheat. HKCU values are written directly; HKLM values go through
// one elevated reg.exe call after a Windows permission prompt. The old value of every change is saved in
// ProgramData\PUPPYOS\tweak-history.tsv so a whole batch can be undone.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// ---------------------------------------------------------------  data model
sealed class TwReg
{
    public string Hive = "HKLM", Path = "", Name = "", Kind = "dword", Data = "";
    public string OffData;          // value that means "off" when there is no history for it; null = remove the value
    public bool NeedKey;            // only when the key already exists (service entries): never creates a key
    public string Show { get { return Hive + "\\" + Path + "  " + Name + " = " + Data; } }
}

sealed class Tweak
{
    public string Id = "", Name = "", Category = "", Risk = "low", Restart = "none", Desc = "", Drawback = "";
    public bool Playbook;           // CuteOS sets it
    public bool Optional;           // not set by CuteOS; off unless you choose it
    public List<TwReg> Regs = new List<TwReg>();
    public bool Recommended { get { return Playbook && !Optional; } }
    public string RiskText { get { return Risk == "advanced" ? "Advanced" : Risk == "moderate" ? "Moderate" : "Safe"; } }
    public string RestartText { get { return Restart == "reboot" ? "Restart" : Restart == "signout" ? "Sign out" : Restart == "explorer" ? "Explorer" : "-"; } }
}

enum TwState { Applied, Partly, NotApplied, Unavailable }

sealed class TwChange { public Tweak T; public TwReg R; public string Action = "on", OldKind = "none", OldData = "", NewKind = "none", NewData = ""; }

sealed class TwLogEntry
{
    public string Ts = "", Batch = "", Action = "", Of = "", TweakId = "", Hive = "", Path = "", Name = "", OldKind = "none", OldData = "", NewKind = "none", NewData = "";
}

// ---------------------------------------------------------------  the catalog
static class TweakCatalog
{
    static List<Tweak> all;
    public static List<Tweak> All { get { if (all == null) all = Build(); return all; } }
    public static Tweak Find(string id) { foreach (Tweak t in All) if (t.Id == id) return t; return null; }

    static TwReg Split(string hive, string key, string name, string kind, string data)
    {
        TwReg r = new TwReg(); r.Hive = hive; r.Path = key; r.Name = name; r.Kind = kind; r.Data = data; return r;
    }
    static TwReg D(string hive, string key, string name, int data) { return Split(hive, key, name, "dword", data.ToString()); }
    static TwReg S(string hive, string key, string name, string data) { return Split(hive, key, name, "string", data); }
    static TwReg Svc(string service, string offStart)
    {
        TwReg r = D("HKLM", "SYSTEM\\CurrentControlSet\\Services\\" + service, "Start", 4); r.NeedKey = true; r.OffData = offStart; return r;
    }
    static Tweak T(string id, string name, string cat, string risk, string restart, bool playbook, bool optional, string desc, string drawback, params TwReg[] regs)
    {
        Tweak t = new Tweak(); t.Id = id; t.Name = name; t.Category = cat; t.Risk = risk; t.Restart = restart; t.Playbook = playbook; t.Optional = optional;
        t.Desc = desc; t.Drawback = drawback; t.Regs.AddRange(regs); return t;
    }

    static List<Tweak> Build()
    {
        List<Tweak> l = new List<Tweak>();
        string pol = "SOFTWARE\\Policies\\Microsoft\\Windows\\";
        string office = "SOFTWARE\\Policies\\Microsoft\\Office\\16.0\\OSM\\";

        // ---- privacy and AI
        l.Add(T("ai-policy", "Turn off generative AI and AI data analysis", "Privacy & AI", "low", "none", true, false,
            "Policies that switch off Windows generative AI features and AI analysis of your data. Windows 11 24H2 and newer read them; older builds ignore them.",
            "Settings shows \"some settings are managed by your organization\" for these options.",
            D("HKLM", pol + "WindowsAI", "AllowGenerativeAI", 0), D("HKLM", pol + "WindowsAI", "TurnOffAIDataAnalysis", 1)));
        l.Add(T("appcompat-trace", "Turn off compatibility tracing", "Privacy & AI", "low", "none", true, false,
            "Stops Windows recording API samples, application footprints, install tracing and Win32 app backups for compatibility fixes.",
            "Windows has less data to suggest compatibility fixes for old programs.",
            D("HKLM", pol + "AppCompat", "DisableAPISamping", 1), D("HKLM", pol + "AppCompat", "DisableApplicationFootprint", 1),
            D("HKLM", pol + "AppCompat", "DisableInstallTracing", 1), D("HKLM", pol + "AppCompat", "DisableWin32AppBackup", 1)));
        l.Add(T("mrt-report", "No infection reports from the malware removal tool", "Privacy & AI", "low", "none", true, false,
            "The monthly Malicious Software Removal Tool no longer sends infection information to Microsoft.",
            "None. Defender and the removal tool itself are not changed.",
            D("HKLM", "SOFTWARE\\Policies\\Microsoft\\MRT", "DontReportInfectionInformation", 1)));
        l.Add(T("resume-off", "Turn off phone app Resume", "Privacy & AI", "low", "none", true, false,
            "Settings > Apps > Resume off: no continuing phone activity on this PC.", "None unless you use Resume.",
            D("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\CrossDeviceResume\\Configuration", "IsResumeAllowed", 0)));
        l.Add(T("ink-suggestions", "No app suggestions in Ink Workspace", "Privacy & AI", "low", "none", true, false,
            "Turns off suggested apps in the pen workspace.", "None.",
            D("HKLM", "SOFTWARE\\Policies\\Microsoft\\WindowsInkWorkspace", "AllowSuggestedAppsInWindowsInkWorkspace", 0)));
        List<TwReg> o = new List<TwReg>();
        foreach (string n in new string[] { "accesssolution", "olksolution", "onenotesolution", "pptsolution", "projectsolution", "publishersolution", "visiosolution", "wdsolution", "xlsolution" })
            o.Add(D("HKCU", office + "preventedapplications", n, 1));
        foreach (string n in new string[] { "agave", "appaddins", "comaddins", "documentfiles", "templatefiles" })
            o.Add(D("HKCU", office + "preventedsolutiontypes", n, 1));
        l.Add(T("office-telemetry", "Block Office add-in telemetry", "Privacy & AI", "low", "none", true, false,
            "Stops the Office telemetry agent collecting add-in and document-solution data. Does nothing when Office is not installed.",
            "The Office Telemetry Dashboard stops receiving data (only used in companies).", o.ToArray()));
        List<TwReg> ap = new List<TwReg>();
        foreach (string n in new string[] { "LetAppsAccessContacts", "LetAppsAccessCalendar", "LetAppsAccessCallHistory", "LetAppsAccessEmail", "LetAppsAccessMessaging",
            "LetAppsAccessPhone", "LetAppsAccessTasks", "LetAppsGetDiagnosticInfo", "LetAppsAccessMotion", "LetAppsAccessTrustedDevices", "LetAppsSyncWithDevices" })
            ap.Add(D("HKLM", pol + "AppPrivacy", n, 2));
        l.Add(T("app-privacy", "Deny apps access to contacts, calendar, mail, phone and more", "Privacy & AI", "moderate", "none", false, true,
            "Forces \"deny\" for contacts, calendar, call history, email, messaging, phone, tasks, other apps' diagnostics, motion, trusted and unpaired devices.",
            "Breaks Mail, Calendar, People and Phone Link, and any app that needs one of these. Not set by CuteOS.", ap.ToArray()));

        // ---- Explorer and menus
        l.Add(T("shell-ext", "Block Share, Give access to, Include in library and Ask Copilot menu entries", "Explorer", "low", "explorer", true, false,
            "Blocks four right-click menu handlers. They are blocked, not deleted.", "Those four entries no longer appear in the right-click menu.",
            S("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Blocked", "{e2bf9676-5f8f-435c-97eb-11607a5bedf7}", ""),
            S("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Blocked", "{f81e9010-6ea4-11ce-a7ff-00aa003ca9f6}", ""),
            S("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Blocked", "{3dad6c5d-2167-4cae-9914-f99e41c12cfa}", ""),
            S("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Blocked", "{CB3B0003-8088-4EDE-8769-8B354AB2FF8C}", "")));
        l.Add(T("network-thumbs", "No thumbnails on network folders", "Explorer", "low", "explorer", true, false,
            "Explorer shows icons instead of thumbnails in network folders and does not write Thumbs.db there.", "Network folders show icons, not previews.",
            D("HKCU", "SOFTWARE\\Policies\\Microsoft\\Windows\\Explorer", "DisableThumbnailsOnNetworkFolders", 1),
            D("HKCU", "SOFTWARE\\Policies\\Microsoft\\Windows\\Explorer", "DisableThumbsDBOnNetworkFolders", 1)));
        l.Add(T("startup-no-wait", "Startup apps do not wait for idle", "Explorer", "low", "signout", true, false,
            "Programs in your startup list start without waiting for the desktop to settle.", "A very long startup list can make the desktop busy for a moment right after sign-in.",
            D("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Serialize", "WaitForIdleState", 0)));
        l.Add(T("backup-reminders", "No Windows Backup reminders", "Explorer", "low", "none", true, false,
            "Hides the Windows Backup nag notifications.", "None. Backups themselves are not affected.",
            D("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\Explorer", "NoWinBackupNotifications", 1)));
        l.Add(T("show-all-tray", "Always show every tray icon", "Explorer", "low", "explorer", false, true,
            "Turns off tray auto-hide (EnableAutoTray = 0) so no icon hides in the overflow.", "A crowded tray. Not set by CuteOS.",
            D("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer", "EnableAutoTray", 0)));

        // ---- sign-in and lock screen
        l.Add(T("restart-apps", "Do not reopen apps after a restart", "Sign-in", "low", "signout", true, false,
            "Settings > Accounts > Sign-in options: \"Automatically save my restartable apps\" off.", "Apps you had open do not come back after a restart.",
            D("HKCU", "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon", "RestartApps", 0)));
        l.Add(T("lock-toast", "No notification pop-ups on the lock screen", "Sign-in", "low", "none", true, false,
            "Notifications are not shown on the lock screen (PushNotifications > LockScreenToastEnabled = 0).", "Nothing shows on the lock screen. CuteOS already turns the notification service off, so this only matters if you turn that back on.",
            D("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\PushNotifications", "LockScreenToastEnabled", 0)));
        l.Add(T("logon-animation", "No first sign-in animation", "Sign-in", "low", "none", true, false,
            "Skips the \"Hi / we're getting things ready\" animation on a user's first sign-in.", "None.",
            D("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\System", "EnableFirstLogonAnimation", 0)));
        l.Add(T("lock-extras", "No lock screen slideshow or widgets", "Sign-in", "low", "none", true, false,
            "Turns off the lock screen slideshow and the widgets on the lock screen.", "A plain lock screen.",
            D("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager", "SlideshowEnabled", 0),
            D("HKLM", "SOFTWARE\\Policies\\Microsoft\\Dsh", "DisableWidgetsOnLockScreen", 1)));

        // ---- background work
        l.Add(T("dynamic-lighting", "Dynamic Lighting off", "Background", "low", "none", true, false,
            "Windows does not take over RGB lighting on your devices, so your own RGB software stays in charge.", "Windows can't control RGB lighting.",
            D("HKCU", "SOFTWARE\\Microsoft\\Lighting", "AmbientLightingEnabled", 0)));
        l.Add(T("maintenance-wake", "Automatic Maintenance does not wake the PC", "Background", "low", "none", true, false,
            "Maintenance waits until the PC is awake instead of waking it from sleep.", "None.",
            D("HKLM", "SOFTWARE\\Policies\\Microsoft\\Windows\\Task Scheduler\\Maintenance", "WakeUp", 0)));
        l.Add(T("whesvc", "Windows Health and Optimized Experiences service off", "Background", "low", "reboot", true, false,
            "Disables the service that collects local performance, power and thermal traces. CuteOS also disables the ProgramDataUpdater task. Does not exist on every build.",
            "Fewer local diagnostics. Undo puts back the saved value; without history it sets Manual (my assumption of the Windows default).",
            Svc("whesvc", "3")));
        l.Add(T("clipboard-service", "Clipboard history service off", "Background", "moderate", "reboot", false, true,
            "Disables the per-user Clipboard service.", "Win+V clipboard history and cloud clipboard stop working. Not set by CuteOS. Undo without history sets Automatic (assumed default).",
            Svc("cbdhsvc", "2")));
        l.Add(T("ip-helper", "IP Helper service off", "Background", "moderate", "reboot", false, true,
            "Disables IPv6-transition and tunnelling support.", "Teredo tunnelling stops, which can break Xbox network features and some VPNs. Not set by CuteOS. Undo without history sets Automatic (assumed default).",
            Svc("iphlpsvc", "2")));

        // ---- network
        l.Add(T("prefer-ipv4", "Prefer IPv4 over IPv6", "Network", "moderate", "reboot", true, false,
            "Sets DisabledComponents = 32: Windows tries IPv4 first. IPv6 itself stays on.", "A few IPv6-only services connect a little slower. Restart needed.",
            D("HKLM", "SYSTEM\\CurrentControlSet\\Services\\Tcpip6\\Parameters", "DisabledComponents", 32)));

        // ---- display (the same values CuteOS sets; resolution, refresh rate and EDID live under the Display menu)
        l.Add(T("hags", "Hardware-accelerated GPU scheduling on", "Display", "low", "reboot", true, false,
            "The GPU schedules its own work (HwSchMode = 2). Needed for DLSS frame generation.", "A few older drivers or capture tools stutter with it; switch it off if a game does.",
            D("HKLM", "SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers", "HwSchMode", 2)));
        l.Add(T("windowed-opt", "Optimizations for windowed games", "Display", "low", "none", true, false,
            "Windowed and borderless games use the modern flip presentation path (SwapEffectUpgradeEnable).", "None known. Games that already use flip model are not affected.",
            S("HKCU", "SOFTWARE\\Microsoft\\DirectX\\UserGpuPreferences", "DirectXUserGlobalSettings", "SwapEffectUpgradeEnable=1;")));
        l.Add(T("fullscreen-opt", "Fullscreen optimizations off", "Display", "low", "none", true, false,
            "Games run in true exclusive fullscreen when they ask for it instead of Windows' borderless emulation (GameConfigStore FSE values).", "Alt-Tab from an exclusive fullscreen game is a little slower, and the Game Bar overlay may not draw over it.",
            D("HKCU", "System\\GameConfigStore", "GameDVR_DSEBehavior", 2), D("HKCU", "System\\GameConfigStore", "GameDVR_DXGIHonorFSEWindowsCompatible", 0),
            D("HKCU", "System\\GameConfigStore", "GameDVR_FSEBehavior", 2), D("HKCU", "System\\GameConfigStore", "GameDVR_FSEBehaviorMode", 1),
            D("HKCU", "System\\GameConfigStore", "GameDVR_HonorUserFSEBehaviorMode", 1)));
        l.Add(T("dpi-100", "Fixed 100% display scaling base", "Display", "low", "signout", true, false,
            "Sets the DPI base to 96 and uses the Windows 8 scaling mode (LogPixels = 96, Win8DpiScaling = 1).", "Per-monitor scaling set under Display > Scaling & modes still works, but the base for old apps is always 96 DPI.",
            D("HKCU", "Control Panel\\Desktop", "LogPixels", 96), D("HKCU", "Control Panel\\Desktop", "Win8DpiScaling", 1)));
        l.Add(T("tdr-delay", "Longer wait before Windows resets a stuck GPU", "Display", "low", "reboot", true, false,
            "TdrDelay = 8 seconds (default 2) so a heavy shader compile does not trigger a driver reset.", "A real GPU hang takes up to 8 seconds to recover instead of 2.",
            D("HKLM", "SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers", "TdrDelay", 8)));
        l.Add(T("miracast-off", "Wireless display (Miracast) off", "Display", "low", "reboot", true, false,
            "Stops Windows offering wireless projection (MiracastForceDisable = 1).", "You cannot cast the screen to a wireless display or TV from Windows.",
            D("HKLM", "SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers", "MiracastForceDisable", 1)));
        return l;
    }
}

// ---------------------------------------------------------------  registry reading, planning, applying, history
static class TweakEngine
{
    static readonly object logLock = new object();
    public static string LogFile { get { return System.IO.Path.Combine(Config.Root, "tweak-history.tsv"); } }

    static RegistryKey Base(string hive) { return RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64); }

    // kind "none" = value missing
    public static void Read(string hive, string path, string name, out string kind, out string data)
    {
        kind = "none"; data = "";
        try
        {
            using (RegistryKey b = Base(hive)) using (RegistryKey k = b.OpenSubKey(path))
            {
                if (k == null) return;
                object v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); if (v == null) return;
                RegistryValueKind rk = k.GetValueKind(name);
                if (rk == RegistryValueKind.DWord) { kind = "dword"; data = ((int)v).ToString(); }
                else if (rk == RegistryValueKind.String) { kind = "string"; data = v.ToString(); }
                else kind = "other";
            }
        }
        catch { }
    }
    public static bool KeyExists(TwReg r)
    {
        try { using (RegistryKey b = Base(r.Hive)) using (RegistryKey k = b.OpenSubKey(r.Path)) return k != null; } catch { return false; }
    }
    static bool Same(string k1, string d1, string k2, string d2)
    {
        if (k1 != k2) return false;
        return k1 == "none" || string.Equals(d1, d2, StringComparison.OrdinalIgnoreCase);
    }
    public static bool IsOn(TwReg r) { string k, d; Read(r.Hive, r.Path, r.Name, out k, out d); return Same(k, d, r.Kind, r.Data); }
    public static string NowText(TwReg r) { string k, d; Read(r.Hive, r.Path, r.Name, out k, out d); return k == "none" ? "not set" : k == "other" ? "other type" : d; }

    public static TwState State(Tweak t)
    {
        int n = 0, on = 0;
        foreach (TwReg r in t.Regs) { if (r.NeedKey && !KeyExists(r)) continue; n++; if (IsOn(r)) on++; }
        if (n == 0) return TwState.Unavailable;
        return on == n ? TwState.Applied : on == 0 ? TwState.NotApplied : TwState.Partly;
    }
    public static string StateText(TwState s) { return s == TwState.Applied ? "Applied" : s == TwState.Partly ? "Partly applied" : s == TwState.Unavailable ? "Not on this PC" : "Not applied"; }

    // what "off" means for one value: the old value saved when CuteTool turned it on (if that was different), else the catalog default
    static void OffTarget(TwReg r, List<TwLogEntry> hist, out string kind, out string data)
    {
        for (int i = hist.Count - 1; i >= 0; i--)
        {
            TwLogEntry e = hist[i];
            if (e.Action != "on" || e.Hive != r.Hive || e.Name != r.Name || !string.Equals(e.Path, r.Path, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Same(e.OldKind, e.OldData, r.Kind, r.Data)) { kind = e.OldKind; data = e.OldData; return; }
            break;
        }
        if (r.OffData == null) { kind = "none"; data = ""; } else { kind = r.Kind; data = r.OffData; }
    }

    public static List<TwChange> Plan(List<Tweak> on, List<Tweak> off)
    {
        List<TwChange> l = new List<TwChange>(); List<TwLogEntry> hist = ReadLog();
        foreach (Tweak t in on)
            foreach (TwReg r in t.Regs)
            {
                if (r.NeedKey && !KeyExists(r)) continue;
                TwChange c = new TwChange(); c.T = t; c.R = r; Read(r.Hive, r.Path, r.Name, out c.OldKind, out c.OldData);
                if (Same(c.OldKind, c.OldData, r.Kind, r.Data)) continue;
                c.Action = "on"; c.NewKind = r.Kind; c.NewData = r.Data; l.Add(c);
            }
        foreach (Tweak t in off)
            foreach (TwReg r in t.Regs)
            {
                if (r.NeedKey && !KeyExists(r)) continue;
                TwChange c = new TwChange(); c.T = t; c.R = r; Read(r.Hive, r.Path, r.Name, out c.OldKind, out c.OldData);
                if (!Same(c.OldKind, c.OldData, r.Kind, r.Data)) continue;   // not on, nothing to turn off
                c.Action = "off"; OffTarget(r, hist, out c.NewKind, out c.NewData); l.Add(c);
            }
        return l;
    }

    static string SetHkcu(TwChange c)
    {
        try
        {
            if (c.NewKind == "none") { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(c.R.Path, true)) { if (k != null) k.DeleteValue(c.R.Name, false); } }
            else using (RegistryKey k = Registry.CurrentUser.CreateSubKey(c.R.Path))
            {
                if (c.NewKind == "dword") k.SetValue(c.R.Name, int.Parse(c.NewData), RegistryValueKind.DWord); else k.SetValue(c.R.Name, c.NewData, RegistryValueKind.String);
            }
            return "";
        }
        catch (Exception e) { return e.Message; }
    }
    internal static string RegLine(TwChange c)
    {
        string key = "\"HKLM\\" + c.R.Path + "\" /v \"" + c.R.Name + "\"";
        if (c.NewKind == "none") return "delete " + key + " /f /reg:64";
        if (c.NewKind == "dword")
        {
            // RegistryKey returns signed Int32 DWORDs. reg.exe accepts the unsigned bit pattern.
            int signed; string data = c.NewData;
            if (int.TryParse(data, out signed) && signed < 0) data = "0x" + unchecked((uint)signed).ToString("X8");
            return "add " + key + " /t REG_DWORD /d " + data + " /f /reg:64";
        }
        return "add " + key + " /t REG_SZ /d \"" + c.NewData + "\" /f /reg:64";
    }

    // writes the changes (one permission prompt for all HKLM ones), checks each value afterwards, logs the ones that worked
    public static string Write(List<TwChange> changes, string of, string batch, out int okCount)
    {
        okCount = 0; if (changes.Count == 0) return "Nothing to change.";
        List<string> lines = new List<string>(); string prompt = "";
        foreach (TwChange c in changes) { if (c.R.Hive == "HKCU") SetHkcu(c); else lines.Add(RegLine(c)); }
        if (lines.Count > 0) prompt = Elevated.Reg(lines.ToArray());
        List<TwLogEntry> done = new List<TwLogEntry>(); int failed = 0;
        foreach (TwChange c in changes)
        {
            string k, d; Read(c.R.Hive, c.R.Path, c.R.Name, out k, out d);
            if (!Same(k, d, c.NewKind, c.NewData)) { failed++; continue; }
            TwLogEntry e = new TwLogEntry(); e.Ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"); e.Batch = batch; e.Action = c.Action; e.Of = of; e.TweakId = c.T == null ? "" : c.T.Id;
            e.Hive = c.R.Hive; e.Path = c.R.Path; e.Name = c.R.Name; e.OldKind = c.OldKind; e.OldData = c.OldData; e.NewKind = c.NewKind; e.NewData = c.NewData; done.Add(e);
        }
        AppendLog(done); okCount = done.Count;
        if (failed == 0) return "";
        return prompt.Length > 0 ? prompt : failed + " value" + (failed == 1 ? "" : "s") + " did not change (the permission prompt may have been cancelled).";
    }

    static int batchSeq;
    // unique even when two batches start in the same millisecond (CI caught two batches sharing an id, which made undo replay both)
    public static string NewBatch() { return DateTime.Now.ToString("yyyyMMddHHmmssfff") + "-" + Interlocked.Increment(ref batchSeq); }

    public static string Apply(List<Tweak> on, List<Tweak> off)
    {
        List<TwChange> plan = Plan(on, off); if (plan.Count == 0) return "Nothing to change.";
        int ok; string err = Write(plan, "", NewBatch(), out ok);
        string level = "";
        foreach (TwChange c in plan) { if (c.T.Restart == "reboot") level = "reboot"; else if (c.T.Restart == "signout" && level != "reboot") level = "signout"; else if (c.T.Restart == "explorer" && level.Length == 0) level = "explorer"; }
        string msg = "Changed " + ok + " value" + (ok == 1 ? "" : "s") + ".";
        if (err.Length > 0) msg = err + " " + msg;
        if (ok > 0 && level == "reboot") msg += " Restart Windows for all of it to take effect.";
        else if (ok > 0 && level == "signout") msg += " Sign out and back in to finish.";
        else if (ok > 0 && level == "explorer") msg += " Restart Explorer (or sign out) to see it.";
        return msg;
    }

    public static void RunAsync(Control ui, List<Tweak> on, List<Tweak> off, Action<string> done)
    {
        Thread t = new Thread(delegate()
        {
            string r; try { r = Apply(on, off); } catch (Exception e) { r = "Failed: " + e.Message; }
            try { if (ui != null && !ui.IsDisposed && ui.IsHandleCreated) ui.BeginInvoke((MethodInvoker)delegate { done(r); }); } catch { }
        });
        t.IsBackground = true; t.Start();
    }

    // ---- history
    static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
    static void AppendLog(List<TwLogEntry> l)
    {
        if (l.Count == 0) return;
        try
        {
            StringBuilder sb = new StringBuilder();
            foreach (TwLogEntry e in l)
                sb.Append(string.Join("\t", new string[] { e.Ts, e.Batch, e.Action, e.Of, e.TweakId, e.Hive, Clean(e.Path), Clean(e.Name), e.OldKind, Clean(e.OldData), e.NewKind, Clean(e.NewData) })).Append("\r\n");
            lock (logLock) { Directory.CreateDirectory(Config.Root); File.AppendAllText(LogFile, sb.ToString(), Encoding.UTF8); }
        }
        catch { }
    }
    public static List<TwLogEntry> ReadLog()
    {
        List<TwLogEntry> l = new List<TwLogEntry>();
        try
        {
            if (!File.Exists(LogFile)) return l;
            string[] lines; lock (logLock) lines = File.ReadAllLines(LogFile, Encoding.UTF8);
            foreach (string line in lines)
            {
                string[] f = line.Split('\t'); if (f.Length < 12) continue;
                TwLogEntry e = new TwLogEntry(); e.Ts = f[0]; e.Batch = f[1]; e.Action = f[2]; e.Of = f[3]; e.TweakId = f[4]; e.Hive = f[5]; e.Path = f[6]; e.Name = f[7];
                e.OldKind = f[8]; e.OldData = f[9]; e.NewKind = f[10]; e.NewData = f[11]; l.Add(e);
            }
        }
        catch { }
        return l;
    }
    public static bool IsUndone(List<TwLogEntry> hist, string batch) { foreach (TwLogEntry e in hist) if (e.Action == "undo" && e.Of == batch) return true; return false; }

    // puts every value of one batch back to what it was before
    public static string Undo(string batch)
    {
        List<TwLogEntry> hist = ReadLog(); List<TwChange> l = new List<TwChange>();
        for (int i = hist.Count - 1; i >= 0; i--)
        {
            TwLogEntry e = hist[i]; if (e.Batch != batch || e.Action == "undo") continue;
            TwReg r = new TwReg(); r.Hive = e.Hive; r.Path = e.Path; r.Name = e.Name; r.Kind = e.OldKind == "none" ? e.NewKind : e.OldKind;
            TwChange c = new TwChange(); c.T = TweakCatalog.Find(e.TweakId); if (c.T == null) { c.T = new Tweak(); c.T.Id = e.TweakId; } c.R = r;
            Read(r.Hive, r.Path, r.Name, out c.OldKind, out c.OldData); c.Action = "undo"; c.NewKind = e.OldKind; c.NewData = e.OldData;
            if (c.NewKind == "other") continue;
            l.Add(c);
        }
        if (l.Count == 0) return "Nothing to undo.";
        int ok; string err = Write(l, batch, NewBatch(), out ok);
        return (err.Length > 0 ? err + " " : "") + "Put back " + ok + " value" + (ok == 1 ? "" : "s") + ".";
    }
}

// ---------------------------------------------------------------  the Windows tweaks page
class TweaksPage : ToolPage
{
    readonly Action<string> go;
    List<Tweak> shown = new List<Tweak>();
    readonly Dictionary<string, TwState> states = new Dictionary<string, TwState>();
    readonly Dictionary<string, bool> want = new Dictionary<string, bool>();
    string filterText = ""; int filterIdx;
    RowList list; Label details; VButton applyBtn, discardBtn; PInput search; bool busy;

    public TweaksPage(Action<string> go) { this.go = go; Reload(true); Rebuild(); }

    void Reload(bool resetWant)
    {
        states.Clear();
        foreach (Tweak t in TweakCatalog.All) { TwState s = TweakEngine.State(t); states[t.Id] = s; if (resetWant || !want.ContainsKey(t.Id)) want[t.Id] = s == TwState.Applied; }
    }
    static string[] Chips(List<Tweak> all, Dictionary<string, TwState> st, out int[] counts)
    {
        counts = new int[5];
        foreach (Tweak t in all)
        {
            counts[0]++; if (st[t.Id] == TwState.Applied) counts[1]++; else if (st[t.Id] != TwState.Unavailable) counts[2]++;
            if (t.Recommended) counts[3]++; if (t.Optional) counts[4]++;
        }
        return new string[] { "All " + counts[0], "Applied " + counts[1], "Not applied " + counts[2], "Recommended " + counts[3], "Optional " + counts[4] };
    }
    bool Matches(Tweak t, string text, int idx)
    {
        TwState s = states[t.Id];
        if (idx == 1 && s != TwState.Applied) return false;
        if (idx == 2 && (s == TwState.Applied || s == TwState.Unavailable)) return false;
        if (idx == 3 && !t.Recommended) return false;
        if (idx == 4 && !t.Optional) return false;
        if (text.Length == 0) return true;
        string hay = (t.Name + " " + t.Category + " " + t.Desc).ToLowerInvariant();
        foreach (string w in text.ToLowerInvariant().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) if (hay.IndexOf(w) < 0) return false;
        return true;
    }
    int Pending()
    {
        int n = 0; foreach (Tweak t in TweakCatalog.All) if (states[t.Id] != TwState.Unavailable && want[t.Id] != (states[t.Id] == TwState.Applied)) n++;
        return n;
    }
    void FillRows()
    {
        shown.Clear(); List<RowItem> rows = new List<RowItem>();
        foreach (Tweak t in TweakCatalog.All)
        {
            if (!Matches(t, filterText, filterIdx)) continue; shown.Add(t);
            RowItem r = new RowItem(t, t.Name + (t.Optional ? "  (optional)" : ""), t.Category, TweakEngine.StateText(states[t.Id]), t.RiskText, t.RestartText);
            r.Checked = want[t.Id]; rows.Add(r);
        }
        list.SetItems(rows); UpdateBar(); ShowDetails(null);
    }
    void UpdateBar()
    {
        int n = Pending();
        applyBtn.Text = n == 0 ? "Apply changes" : "Apply " + n + " change" + (n == 1 ? "" : "s"); applyBtn.Enabled = n > 0 && !busy; applyBtn.Invalidate();
        discardBtn.Enabled = n > 0 && !busy; discardBtn.Invalidate();
    }
    void ShowDetails(Tweak t)
    {
        if (t == null) { details.Text = "Select a tweak to see what it changes. Tick the box to turn it on, untick it to turn it off, then press Apply."; return; }
        StringBuilder sb = new StringBuilder();
        sb.Append(t.Name).Append("\r\n").Append(t.Category).Append("  |  ").Append(t.RiskText).Append(" risk  |  Restart: ").Append(t.Restart == "none" ? "not needed" : t.RestartText)
          .Append(t.Playbook ? "  |  Set by CuteOS" : t.Optional ? "  |  Optional, not set by CuteOS" : "").Append("\r\n\r\n");
        sb.Append(t.Desc).Append("\r\nDownside: ").Append(t.Drawback).Append("\r\n\r\nRegistry (wanted value, current value):\r\n");
        int n = 0;
        foreach (TwReg r in t.Regs)
        {
            if (n == 8) { sb.Append("  ... and ").Append(t.Regs.Count - 8).Append(" more\r\n"); break; }
            sb.Append("  ").Append(r.Show).Append("   [now: ").Append(r.NeedKey && !TweakEngine.KeyExists(r) ? "not on this PC" : TweakEngine.NowText(r)).Append("]\r\n"); n++;
        }
        if (t.Regs.Count > 0 && t.Regs[0].NeedKey && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PUPPYOS\\Backup\\Original\\services.reg")))
            sb.Append("\r\nThe original service settings are saved in ProgramData\\PUPPYOS\\Backup\\Original.");
        details.Text = sb.ToString();
    }

    void Rebuild()
    {
        if (Status.Parent != null) Status.Parent.Controls.Remove(Status);
        Flow.Clear();
        int[] counts; string[] chips = Chips(TweakCatalog.All, states, out counts);
        FlowCard top = Flow.Card("WINDOWS TWEAKS");
        top.Add(40, LookUi.Note("Plain Windows settings, each with its status on this PC. Everything CuteOS sets is here, so you can check it, turn it off or put it back. Games and anti-cheat are never touched."));
        search = new PInput(null, filterText, 0, 0, 100, 34, false); search.Cue = "Search tweaks";
        PSeg seg = new PSeg(null, chips, filterIdx, 0, 0, 100);
        search.Box.TextChanged += delegate { filterText = search.Text.Trim(); FillRows(); };
        seg.Changed += delegate { filterIdx = seg.Selected; FillRows(); };
        top.Add(36, search); top.Add(36, seg);

        list = new RowList(new string[] { "Tweak", "Area", "Status", "Risk", "Restart" }, new int[] { 0, 120, 120, 90, 80 }); list.Boxes = true;
        list.SelectionChanged += delegate { Tweak t = list.Selected == null ? null : list.Selected.Tag as Tweak; ShowDetails(t); };
        list.CheckChanged += delegate
        {
            foreach (RowItem r in list.Items)
            {
                Tweak t = (Tweak)r.Tag;
                if (states[t.Id] == TwState.Unavailable) { r.Checked = false; continue; }
                want[t.Id] = r.Checked;
            }
            list.Invalidate(); UpdateBar();
        };
        Flow.Card("LIST").Add(430, list);

        details = LookUi.Note(""); details.Font = Ui.Reg(8.75f); details.ForeColor = Theme.Text;
        Flow.Card("DETAILS").Add(230, details);

        applyBtn = Shell.Button("Apply changes", true, delegate { ApplyNow(); });
        discardBtn = Shell.Button("Discard", false, delegate { Reload(true); Rebuild(); });
        FlowCard bar = Flow.Card("CHANGES");
        bar.Add(46, applyBtn, discardBtn, Shell.Button("History and undo", false, delegate { go("tweak-history"); }));
        bar.Add(30, Status);
        FillRows(); Finish();
    }

    void ApplyNow()
    {
        if (busy) return;
        List<Tweak> on = new List<Tweak>(), off = new List<Tweak>();
        foreach (Tweak t in TweakCatalog.All)
        {
            if (states[t.Id] == TwState.Unavailable) continue;
            bool applied = states[t.Id] == TwState.Applied; if (want[t.Id] == applied) continue;
            if (want[t.Id]) on.Add(t); else off.Add(t);
        }
        if (on.Count + off.Count == 0) return;
        busy = true; UpdateBar(); Say("Applying. Windows may ask for permission once.");
        TweakEngine.RunAsync(this, on, off, delegate(string msg) { busy = false; Reload(true); Rebuild(); Say(msg); });
    }
}

// ---------------------------------------------------------------  history page
class TweakHistoryPage : ToolPage
{
    RowList list; Label details; VButton undoBtn;
    readonly List<string> batches = new List<string>();
    public TweakHistoryPage() { Rebuild(); }

    static string NameOf(string id) { Tweak t = TweakCatalog.Find(id); return t == null ? (id.Length == 0 ? "(unknown)" : id) : t.Name; }
    void Rebuild()
    {
        if (Status.Parent != null) Status.Parent.Controls.Remove(Status);
        Flow.Clear(); batches.Clear();
        FlowCard top = Flow.Card("TWEAK HISTORY");
        top.Add(40, LookUi.Note("Every change made from the Windows tweaks list, with the value it replaced. Undo puts one batch back exactly as it was."));
        List<TwLogEntry> hist = TweakEngine.ReadLog();
        List<RowItem> rows = new List<RowItem>(); Dictionary<string, List<TwLogEntry>> by = new Dictionary<string, List<TwLogEntry>>(); List<string> order = new List<string>();
        foreach (TwLogEntry e in hist) { if (!by.ContainsKey(e.Batch)) { by[e.Batch] = new List<TwLogEntry>(); order.Add(e.Batch); } by[e.Batch].Add(e); }
        for (int i = order.Count - 1; i >= 0; i--)
        {
            List<TwLogEntry> b = by[order[i]]; string act = b[0].Action;
            List<string> names = new List<string>(); foreach (TwLogEntry e in b) { string n = NameOf(e.TweakId); if (!names.Contains(n)) names.Add(n); }
            string what = names.Count <= 2 ? string.Join(", ", names.ToArray()) : names[0] + ", " + names[1] + " + " + (names.Count - 2) + " more";
            string state = act == "undo" ? "Undo" : TweakEngine.IsUndone(hist, order[i]) ? "Undone" : "Active";
            rows.Add(new RowItem(order[i], b[0].Ts, (act == "undo" ? "Undo: " : "") + what, b.Count.ToString(), state)); batches.Add(order[i]);
        }
        list = new RowList(new string[] { "When", "What", "Values", "State" }, new int[] { 150, 0, 70, 80 }); list.SetItems(rows);
        details = LookUi.Note(rows.Count == 0 ? "Nothing yet. Changes you apply from Windows tweaks show up here." : "Select a batch to see the values it changed."); details.ForeColor = Theme.Text;
        list.SelectionChanged += delegate { Show(list.Selected == null ? "" : (string)list.Selected.Tag, hist); };
        Flow.Card("BATCHES").Add(300, list);
        Flow.Card("DETAILS").Add(200, details);
        undoBtn = Shell.Button("Undo this batch", true, delegate { DoUndo(); });
        FlowCard bar = Flow.Card("ACTIONS");
        bar.Add(46, undoBtn, Shell.Button("Open the log file", false, delegate { try { if (File.Exists(TweakEngine.LogFile)) System.Diagnostics.Process.Start("notepad.exe", "\"" + TweakEngine.LogFile + "\""); } catch { } }));
        bar.Add(30, Status);
        Finish();
    }
    void Show(string batch, List<TwLogEntry> hist)
    {
        if (batch.Length == 0) return; StringBuilder sb = new StringBuilder(); int n = 0;
        foreach (TwLogEntry e in hist)
        {
            if (e.Batch != batch) continue; if (n++ == 14) { sb.Append("...\r\n"); break; }
            sb.Append(e.Hive).Append("\\").Append(e.Path).Append("  ").Append(e.Name).Append(":  ").Append(e.OldKind == "none" ? "not set" : e.OldData).Append("  ->  ").Append(e.NewKind == "none" ? "removed" : e.NewData).Append("\r\n");
        }
        details.Text = sb.ToString();
    }
    void DoUndo()
    {
        if (list.Selected == null) { Say("Select a batch first."); return; }
        string batch = (string)list.Selected.Tag; if (list.Selected.Cells[3] != "Active") { Say("That batch is already undone, or it is an undo itself."); return; }
        undoBtn.Enabled = false; undoBtn.Invalidate(); Say("Undoing. Windows may ask for permission once.");
        Thread t = new Thread(delegate()
        {
            string msg; try { msg = TweakEngine.Undo(batch); } catch (Exception e) { msg = "Failed: " + e.Message; }
            Post(delegate { Rebuild(); Say(msg); });
        });
        t.IsBackground = true; t.Start();
    }
}

// ---------------------------------------------------------------  dashboard cards
sealed class AreaBars : Control
{
    public sealed class Row { public string Name = ""; public int Done, Total; }
    public readonly List<Row> Rows = new List<Row>();
    public AreaBars()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        if (Rows.Count == 0) return;
        int rowH = Height / Rows.Count; int labelW = Math.Min(Shell.S(170), Width / 3); int numW = Shell.S(56);
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        using (Font f = Ui.Reg(9f))
            for (int i = 0; i < Rows.Count; i++)
            {
                Row r = Rows[i]; int y = i * rowH;
                using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString(r.Name, f, b, new RectangleF(0, y, labelW, rowH), sf);
                int bx = labelW + Shell.S(10), bw = Math.Max(10, Width - bx - numW - Shell.S(8)), bh = Shell.S(8), by = y + (rowH - bh) / 2;
                using (GraphicsPath p = Theme.Round(new RectangleF(bx, by, bw, bh), bh / 2f)) using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p);
                if (r.Total > 0 && r.Done > 0)
                {
                    float fw = Math.Max(bh, bw * r.Done / (float)r.Total);
                    using (GraphicsPath p = Theme.Round(new RectangleF(bx, by, fw, bh), bh / 2f)) using (SolidBrush b = new SolidBrush(r.Done == r.Total ? Theme.Accent : Theme.Accent2)) g.FillPath(b, p);
                }
                StringFormat rf = new StringFormat(sf); rf.Alignment = StringAlignment.Far;
                using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(r.Done + " / " + r.Total, f, b, new RectangleF(Width - numW, y, numW - Shell.S(8), rowH), rf);
            }
    }
}

static class TweakDash
{
    public static int AreaCount()
    {
        List<string> c = new List<string>(); foreach (Tweak t in TweakCatalog.All) if (!t.Optional && !c.Contains(t.Category)) c.Add(t.Category); return c.Count;
    }
    // adds "Optimization by area" and "Recommended for this PC" to the dashboard; both refresh whenever the page is shown
    public static void AddCards(FlowPage p, Action<string> go)
    {
        AreaBars bars = new AreaBars();
        p.Card("OPTIMIZATION BY AREA").Add(AreaCount() * 30 + 6, bars);
        Label info = LookUi.Note("");
        RowList recs = new RowList(new string[] { "Tweak", "Area" }, new int[] { 0, 130 }); recs.Boxes = true;
        VButton apply = Shell.Button("Apply selected", true, null);
        Label result = LookUi.Note("");
        FlowCard c = p.Card("RECOMMENDED FOR THIS PC");
        c.Add(24, info); c.Add(34 + 38 * 5 + 6, recs); c.Add(46, apply, Shell.Button("Open Windows tweaks", false, delegate { go("tweaks"); })); c.Add(26, result);

        MethodInvoker reload = delegate
        {
            List<AreaBars.Row> rows = new List<AreaBars.Row>(); List<RowItem> items = new List<RowItem>(); int missing = 0;
            foreach (Tweak t in TweakCatalog.All)
            {
                TwState s = TweakEngine.State(t); if (t.Optional || s == TwState.Unavailable) continue;
                AreaBars.Row row = null; foreach (AreaBars.Row r in rows) if (r.Name == t.Category) row = r;
                if (row == null) { row = new AreaBars.Row(); row.Name = t.Category; rows.Add(row); }
                row.Total++; if (s == TwState.Applied) row.Done++;
                else { missing++; if (items.Count < 5) { RowItem it = new RowItem(t, t.Name, t.Category); it.Checked = true; items.Add(it); } }
            }
            bars.Rows.Clear(); bars.Rows.AddRange(rows); bars.Invalidate();
            recs.SetItems(items);
            info.Text = missing == 0 ? "Everything CuteOS recommends is in place on this PC." : missing + " recommended tweak" + (missing == 1 ? " is" : "s are") + " not applied on this PC. Untick any you don't want.";
            apply.Enabled = items.Count > 0; apply.Invalidate();
        };
        apply.Click += delegate
        {
            List<Tweak> on = new List<Tweak>(); foreach (RowItem r in recs.Items) if (r.Checked) on.Add((Tweak)r.Tag);
            if (on.Count == 0) return; apply.Enabled = false; apply.Invalidate(); result.Text = "Applying. Windows may ask for permission once.";
            TweakEngine.RunAsync(apply, on, new List<Tweak>(), delegate(string msg) { result.Text = msg; reload(); });
        };
        bars.VisibleChanged += delegate { if (bars.Visible) reload(); };
        reload();
    }
}
