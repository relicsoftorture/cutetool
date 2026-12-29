// PUPPYTOOL-Appearance.cs - Appearance Studio plumbing and shared controls (C# 5).
// Every appearance setting lives in cuteshell.ini; CuteShell applies it with documented Windows settings. This file holds:
//   CuteIni  - edits cuteshell.ini in place and runs "cuteshell.exe apply"
//   Look     - the session: pending values (what the preview shows), Apply, Undo, presets and .cutelook files
//   ColorField / SegRow / TextRow / switches - controls bound to a key
//   PreviewDesk - the mock desktop that redraws as values change
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class CuteIni
{
    public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuteOS"); } }
    public static string Ini { get { return Path.Combine(Dir, "cuteshell.ini"); } }
    public static string Exe { get { return Path.Combine(Path.Combine(Config.Root, "PUPPYTOOL"), "cuteshell.exe"); } }

    public static string Run(string args)
    {
        try
        {
            if (!File.Exists(Exe)) return "cuteshell.exe is missing";
            ProcessStartInfo i = new ProcessStartInfo(Exe, args); i.UseShellExecute = false; i.CreateNoWindow = true;
            using (Process p = Process.Start(i)) { p.WaitForExit(60000); }
            string last = Path.Combine(Dir, "cuteshell-last.txt");
            return File.Exists(last) ? File.ReadAllText(last).Trim() : "";
        }
        catch (Exception e) { return e.Message; }
    }
    public static void Ensure() { try { if (!File.Exists(Ini)) Run("status"); } catch { } }

    // "section.key" (lower case) -> raw value
    public static Dictionary<string, string> ReadAll()
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        try
        {
            string sec = "";
            foreach (string raw in File.ReadAllLines(Ini))
            {
                string l = raw.Trim().TrimStart('﻿');
                if (l.Length == 0 || l.StartsWith(";") || l.StartsWith("#")) continue;
                if (l.StartsWith("[") && l.EndsWith("]")) { sec = l.Substring(1, l.Length - 2).Trim().ToLowerInvariant(); continue; }
                int eq = l.IndexOf('='); if (eq <= 0) continue;
                d[sec + "." + l.Substring(0, eq).Trim().ToLowerInvariant()] = l.Substring(eq + 1).Trim();
            }
        }
        catch { }
        return d;
    }

    // write several keys at once; a null value deletes the line (used for rules)
    public static void SetMany(Dictionary<string, string> kv)
    {
        try { Directory.CreateDirectory(Dir); } catch { }
        Ensure();
        List<string> lines = new List<string>();
        try { lines.AddRange(File.ReadAllLines(Ini)); } catch { }
        foreach (KeyValuePair<string, string> p in kv)
        {
            int dot = p.Key.IndexOf('.'); if (dot < 0) continue;
            string sec = p.Key.Substring(0, dot).ToLowerInvariant(), name = p.Key.Substring(dot + 1).ToLowerInvariant();
            int secStart = -1, secEnd = lines.Count, found = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string l = lines[i].Trim();
                if (l.StartsWith("[") && l.EndsWith("]"))
                {
                    string cur = l.Substring(1, l.Length - 2).Trim().ToLowerInvariant();
                    if (secStart >= 0) { secEnd = i; break; }
                    if (cur == sec) secStart = i;
                    continue;
                }
                if (secStart >= 0 && !l.StartsWith(";") && !l.StartsWith("#"))
                {
                    int eq = l.IndexOf('=');
                    if (eq > 0 && l.Substring(0, eq).Trim().ToLowerInvariant() == name) { found = i; }
                }
            }
            if (p.Value == null) { if (found >= 0) lines.RemoveAt(found); continue; }
            string line = name + " = " + p.Value;
            if (found >= 0) lines[found] = line;
            else if (secStart >= 0)
            {
                int at = secEnd; while (at > secStart + 1 && lines[at - 1].Trim().Length == 0) at--;
                lines.Insert(at, line);
            }
            else { if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0) lines.Add(""); lines.Add("[" + sec + "]"); lines.Add(line); }
        }
        File.WriteAllText(Ini, string.Join("\r\n", lines.ToArray()) + "\r\n");
    }
}

// ---- the appearance session: pending values, apply and undo, looks
static class Look
{
    public static Dictionary<string, string> Saved = new Dictionary<string, string>();
    public static Dictionary<string, string> Pending = new Dictionary<string, string>();
    static Dictionary<string, string> undo;           // the values before the last Apply (null = key did not exist)
    static Dictionary<string, string> undoNull = new Dictionary<string, string>();
    public static event EventHandler Changed;         // pending values changed (the preview and the controls redraw)
    public static event EventHandler Applied;         // an Apply or Undo finished
    public static string Status = "";
    public static bool Busy;
    public static bool CanUndo { get { return undo != null && undo.Count > 0; } }

    public static void Reload()
    {
        CuteIni.Ensure();
        Saved = CuteIni.ReadAll();
        Pending = new Dictionary<string, string>(Saved);
        Fire();
    }
    static void Fire() { if (Changed != null) Changed(null, EventArgs.Empty); }

    public static string Get(string key, string def) { string v; if (Pending.TryGetValue(key, out v) && v.Length > 0) return v; return def; }
    public static bool On(string key) { string v = Get(key, "0").ToLowerInvariant(); return v == "1" || v == "on" || v == "true" || v == "yes"; }
    public static void Set(string key, string value)
    {
        key = key.ToLowerInvariant();
        string cur; if (Pending.TryGetValue(key, out cur) && cur == value) return;
        if (value == null) Pending.Remove(key); else Pending[key] = value;
        Fire();
    }
    public static bool Dirty
    {
        get
        {
            foreach (KeyValuePair<string, string> p in Pending) { string s; if (!Saved.TryGetValue(p.Key, out s) || s != p.Value) return true; }
            foreach (KeyValuePair<string, string> p in Saved) if (!Pending.ContainsKey(p.Key)) return true;
            return false;
        }
    }
    public static void Discard() { Pending = new Dictionary<string, string>(Saved); Fire(); }

    static Dictionary<string, string> Diff()
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        foreach (KeyValuePair<string, string> p in Pending) { string s; if (!Saved.TryGetValue(p.Key, out s) || s != p.Value) d[p.Key] = p.Value; }
        foreach (KeyValuePair<string, string> p in Saved) if (!Pending.ContainsKey(p.Key)) d[p.Key] = null;
        return d;
    }

    public static bool RustActive { get { return File.Exists(Path.Combine(Config.Root, "winrust-desktop.active")); } }
    public static bool WinRustInstalled {
        get {
            string root = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            try { return RustActive && File.ReadAllText(Path.Combine(Config.Root, "winrust-desktop.active")).Trim() == "active" &&
                File.Exists(Path.Combine(root, "topbar", "topbar.exe")); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
    static bool rustUndo;
    static string ApplyRust(string action, string style)
    {
        string script = Path.Combine(Config.Root, "PUPPYTOOL", "CuteOS-WinRustTheme.ps1");
        if (!File.Exists(script)) throw new FileNotFoundException("WinRust appearance helper missing.", script);
        string args = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" -Action " + action;
        if (style == "Cappie" || style == "Phoenix" || style == "Hu Tao" || style == "Seaside") args += " -Style \"" + style + "\"";
        ProcessStartInfo info = new ProcessStartInfo("powershell.exe", args);
        info.UseShellExecute = false; info.CreateNoWindow = true; info.RedirectStandardOutput = true; info.RedirectStandardError = true;
        using (Process p = Process.Start(info)) {
            StringBuilder errors = new StringBuilder();
            p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) errors.AppendLine(e.Data); };
            p.BeginErrorReadLine();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException(errors.Length > 0 ? errors.ToString() : "WinRust theme failed with exit code " + p.ExitCode);
            return output.Trim();
        }
    }
    static List<WpMonitor> previousWalls;
    static string previousFit;
    public static string Artwork(string style)
    {
        string file = style == "Hu Tao" ? "HuTao.png" : style == "Cappie" || style == "Phoenix" ? style + ".jpg" : "CuteOS-Wallpaper.png";
        return Path.Combine(Config.Root, "PUPPYTOOL", "Look", file);
    }
    public static void StageStyle(string name, string accent, string bg, string card, string text)
    {
        if (Busy) return;
        Pending["cutetool.style"] = name;
        Pending["accent.color"] = Pending["theme.border"] = Pending["focus.active_border"] = accent;
        Pending["accent.taskbar"] = "0";
        Pending["accent.sync_border"] = Pending["theme.windows"] = Pending["theme.dark"] = "1";
        Pending["theme.caption"] = Pending["focus.inactive_border"] = card;
        Pending["theme.text"] = text;
        Pending["effects.system_dark"] = "on";
        Pending["theme.explorer_bg"] = "1";
        Pending["theme.explorer_bg_color"] = Pending["taskbar.tint"] = bg;
        Pending["taskbar.style"] = "clear";
        if (!Pending.ContainsKey("taskbar.alignment")) Pending["taskbar.alignment"] = "center";
        // Classic apps may paint their own light surfaces; do not globally force white text.
        Pending["theme.classic_colors"] = Pending["theme.old_tools"] = "0";
        Pending["theme.old_tools_bg"] = card;
        Pending["cutetool.wallpaper_revision"] = "seaside-1";
        Pending["taskbar.hide_line"] = "1";
        Fire();
    }

    // write the pending values and let CuteShell apply them
    public static void Apply(string label, bool resetLayout = false)
    {
        if (Busy) return;
        Dictionary<string, string> diff = Diff();
        // Reapply even if the INI says center but Explorer was changed independently.
        if (resetLayout) diff["taskbar.alignment"] = "center";
        if (diff.Count == 0) { Status = "Nothing to apply."; if (Applied != null) Applied(null, EventArgs.Empty); return; }
        previousWalls = null;
        string style;
        if (diff.ContainsKey("cutetool.wallpaper_revision") || diff.ContainsKey("cutetool.style"))
        {
            style = Get("cutetool.style", "Seaside");
            previousWalls = WallpaperCore.Monitors();
            previousFit = WallpaperCore.CurrentFit();
            string error = WallpaperCore.Set("", Artwork(style), "fill");
            if (error.Length > 0) { previousWalls = null; MessageBox.Show(error, "CuteTool wallpaper"); return; }
        }
        Busy = true; Status = "Applying...";
        Dictionary<string, string> before = new Dictionary<string, string>();
        foreach (KeyValuePair<string, string> p in diff) { string s; before[p.Key] = Saved.TryGetValue(p.Key, out s) ? s : null; }
        Thread t = new Thread(delegate()
        {
            string r = "";
            bool ok = false;
            rustUndo = false;
            try {
                CuteIni.SetMany(diff);
                if (RustActive) {
                    if (WinRustInstalled && (diff.ContainsKey("cutetool.style") || diff.ContainsKey("taskbar.alignment") || diff.ContainsKey("taskbar.style"))) {
                        r = ApplyRust("Apply", Get("cutetool.style", "Seaside")); rustUndo = true;
                    }
                    r += " " + CuteIni.Run("apply-look");
                } else r = CuteIni.Run("apply");
                ok = true;
            } catch (Exception e) {
                r = e.Message;
                try { CuteIni.SetMany(before); } catch { }
            }
            bool succeeded = ok;
            if (!succeeded && previousWalls != null) {
                foreach (WpMonitor m in previousWalls) if (File.Exists(m.Image)) WallpaperCore.Set(m.Id, m.Image, previousFit);
                previousWalls = null;
            }
            string shown = r.Replace("RESTART_EXPLORER_RECOMMENDED", "").Replace("\r\n", "  -  ").Trim(' ', '-');
            if (shown.Length > 300) shown = shown.Substring(0, 300) + "...";
            Finish(delegate {
                if (succeeded && resetLayout && TrayHost.S != null) {
                    TrayHost.S.MediaPosition = 0;
                    TrayHost.S.MediaOn = true;
                    TrayHost.S.Save();
                    TrayHost.Refresh(true);
                }
                undo = succeeded ? before : null; Busy = false; Saved = CuteIni.ReadAll(); Pending = new Dictionary<string, string>(Saved); Status = (succeeded ? (label.Length > 0 ? label + " applied. " : "Applied. ") : "Apply failed: ") + shown; Fire(); if (Applied != null) Applied(null, EventArgs.Empty); });
        });
        t.IsBackground = true; t.Start();
    }
    public static void UndoLast()
    {
        if (Busy || !CanUndo) return;
        if (previousWalls != null)
        {
            foreach (WpMonitor m in previousWalls)
                if (File.Exists(m.Image)) WallpaperCore.Set(m.Id, m.Image, previousFit);
            previousWalls = null;
        }
        Busy = true; Status = "Undoing...";
        Dictionary<string, string> back = undo; undo = null;
        Thread t = new Thread(delegate()
        {
            string r = "";
            bool ok = false;
            try {
                if (RustActive && rustUndo) r = ApplyRust("Undo", "");
                CuteIni.SetMany(back);
                r += " " + CuteIni.Run(RustActive ? "apply-look" : "apply");
                ok = true; rustUndo = false;
            } catch (Exception e) { r = e.Message; }
            bool succeeded = ok;
            Finish(delegate { Busy = false; Saved = CuteIni.ReadAll(); Pending = new Dictionary<string, string>(Saved); Status = succeeded ? "Undone." : "Undo failed: " + r; if (!succeeded) undo = back; Fire(); if (Applied != null) Applied(null, EventArgs.Empty); });
        });
        t.IsBackground = true; t.Start();
    }
    public static Control Sync;   // any control of the UI thread; set by the pages
    static void Finish(MethodInvoker a)
    {
        try { if (Sync != null && Sync.IsHandleCreated && !Sync.IsDisposed) Sync.BeginInvoke(a); else a(); } catch { }
    }

    // ---- looks
    // every key a look controls
    public static readonly string[] Sections = new string[] { "accent.", "focus.", "effects.", "fonts.", "syscolors.", "terminal.", "rules." };
    public static readonly string[] ThemeKeys = new string[] { "theme.windows", "theme.caption", "theme.border", "theme.text", "theme.dark", "theme.classic_colors", "theme.explorer_bg", "theme.explorer_bg_color", "theme.old_tools", "theme.old_tools_bg", "effects.system_dark",
        "taskbar.style", "taskbar.tint", "taskbar.opacity", "taskbar.hide_line" };
    public static bool InLook(string key)
    {
        foreach (string s in Sections) if (key.StartsWith(s)) return true;
        return Array.IndexOf(ThemeKeys, key) >= 0;
    }

    sealed class Preset { public string Name, Sub; public string[] Kv; }
    static readonly Preset[] Builtin = new Preset[] {
        P("CuteOS Lavender", "Original lavender", "accent.color=#BEA9C7", "accent.highlight=1", "accent.taskbar=0", "accent.sync_border=1", "theme.windows=1", "theme.dark=1", "theme.caption=#201315", "theme.border=#BEA9C7", "theme.text=#F1EDF3",
            "theme.classic_colors=1", "theme.explorer_bg=1", "theme.explorer_bg_color=#0C0B10", "theme.old_tools=1", "effects.system_dark=on", "taskbar.style=clear", "taskbar.hide_line=1", "taskbar.tint=#0C0B10", "focus.active_border=#BEA9C7", "focus.inactive_border=#2A2530"),
        P("CuteOS Graphite", "quiet grey, less colour", "accent.color=#8A8794", "accent.highlight=1", "accent.sync_border=1", "theme.windows=1", "theme.dark=1", "theme.caption=#17161A", "theme.border=#8A8794", "theme.text=#E8E6EA",
            "theme.classic_colors=1", "theme.explorer_bg=1", "theme.explorer_bg_color=#0F0F12", "theme.old_tools=1", "effects.system_dark=on", "taskbar.style=clear", "taskbar.hide_line=1", "taskbar.tint=#0F0F12", "focus.active_border=#8A8794", "focus.inactive_border=#26252B"),
        P("CuteOS Mono", "black and white", "accent.color=#E6E6E6", "accent.highlight=1", "accent.sync_border=1", "theme.windows=1", "theme.dark=1", "theme.caption=#101010", "theme.border=#E6E6E6", "theme.text=#F2F2F2",
            "theme.classic_colors=1", "theme.explorer_bg=1", "theme.explorer_bg_color=#000000", "theme.old_tools=1", "effects.system_dark=on", "taskbar.style=clear", "taskbar.hide_line=1", "taskbar.tint=#000000", "focus.active_border=#E6E6E6", "focus.inactive_border=#2A2A2A"),
        P("Windows default", "Windows colours, clear taskbar", "accent.color=keep", "accent.highlight=0", "accent.taskbar=0", "theme.windows=0", "theme.classic_colors=0", "theme.explorer_bg=0", "theme.old_tools=0", "effects.system_dark=keep", "taskbar.style=clear", "taskbar.hide_line=1",
            "focus.active_border=keep", "focus.inactive_border=keep", "terminal.scheme=0", "terminal.default_terminal=0", "terminal.console_colors=0"),
        P("Orbit", "Plum and lantern gold", "accent.color=#FF796D", "accent.highlight=1", "accent.taskbar=0", "accent.sync_border=1", "theme.windows=1", "theme.dark=1", "theme.caption=#241719", "theme.border=#FF796D", "theme.text=#FFF1D9",
            "theme.classic_colors=1", "theme.explorer_bg=1", "theme.explorer_bg_color=#160F11", "theme.old_tools=1", "theme.old_tools_bg=#241719", "terminal.scheme=1", "terminal.console_colors=1", "effects.system_dark=on", "taskbar.style=clear", "taskbar.hide_line=1", "taskbar.tint=#160F11", "focus.active_border=#FF796D", "focus.inactive_border=#48282A"),
    };
    static Preset P(string name, string sub, params string[] kv) { Preset p = new Preset(); p.Name = name; p.Sub = sub; p.Kv = kv; return p; }
    public static string[] BuiltinNames() { string[] n = new string[Builtin.Length]; for (int i = 0; i < n.Length; i++) n[i] = Builtin[i].Name; return n; }
    public static string BuiltinSub(int i) { return Builtin[i].Sub; }
    public static void ApplyBuiltin(int i)
    {
        foreach (string kv in Builtin[i].Kv) { int eq = kv.IndexOf('='); Pending[kv.Substring(0, eq)] = kv.Substring(eq + 1); }
        Fire();
    }

    // a look as plain values (for the schedule: nothing touches the session)
    public static Dictionary<string, string> BuiltinMap(int i)
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        foreach (string kv in Builtin[i].Kv) { int eq = kv.IndexOf('='); d[kv.Substring(0, eq)] = kv.Substring(eq + 1); }
        return d;
    }
    public static Dictionary<string, string> FileMap(string path)
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        try
        {
            foreach (string raw in File.ReadAllLines(path))
            {
                string l = raw.Trim(); if (l.Length == 0 || l.StartsWith(";") || l.StartsWith("#")) continue;
                int eq = l.IndexOf('='); if (eq <= 0) continue;
                string k = l.Substring(0, eq).Trim().ToLowerInvariant(), v = l.Substring(eq + 1).Trim();
                if (InLook(k)) d[k] = v;
            }
        }
        catch { }
        if (d.Count != 0) { d["taskbar.style"] = "clear"; d["taskbar.hide_line"] = "1"; }
        return d;
    }
    public static string LooksDir { get { string d = Path.Combine(Config.Root, "Looks"); try { Directory.CreateDirectory(d); } catch { } return d; } }
    public static string[] UserLooks() { try { string[] f = Directory.GetFiles(LooksDir, "*.cutelook"); Array.Sort(f); return f; } catch { return new string[0]; } }

    // a .cutelook file: "name = ..." then "section.key = value" lines
    public static void Export(string path, string name)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("; CuteOS look\r\nname = " + name + "\r\n");
        List<string> keys = new List<string>(Pending.Keys); keys.Sort();
        foreach (string k in keys) if (InLook(k) && Pending[k].Length > 0) sb.Append(k + " = " + Pending[k] + "\r\n");
        File.WriteAllText(path, sb.ToString());
    }
    public static string Import(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        foreach (string raw in File.ReadAllLines(path))
        {
            string l = raw.Trim(); if (l.Length == 0 || l.StartsWith(";") || l.StartsWith("#")) continue;
            int eq = l.IndexOf('='); if (eq <= 0) continue;
            string k = l.Substring(0, eq).Trim().ToLowerInvariant(), v = l.Substring(eq + 1).Trim();
            if (k == "name") { name = v; continue; }
            if (InLook(k)) Pending[k] = v;
        }
        Pending["taskbar.style"] = "clear";
        Pending["taskbar.hide_line"] = "1";
        Fire();
        return name;
    }
    public static string SafeName(string s)
    {
        StringBuilder sb = new StringBuilder();
        foreach (char c in s) if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.') sb.Append(c);
        string r = sb.ToString().Trim(); return r.Length == 0 ? "My look" : r;
    }

    // colour helpers
    public static bool TryColor(string v, out Color c)
    {
        c = Color.Empty; if (v == null) return false; v = v.Trim();
        if (v.Length != 7 || v[0] != '#') return false;
        try { c = Color.FromArgb(Convert.ToInt32(v.Substring(1, 2), 16), Convert.ToInt32(v.Substring(3, 2), 16), Convert.ToInt32(v.Substring(5, 2), 16)); return true; } catch { return false; }
    }
    public static Color ColorOf(string key, Color def) { Color c; return TryColor(Get(key, ""), out c) ? c : def; }
    public static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
}

// ---- colour flyout: swatches, hex field, Keep / None
sealed class ColorFlyout : Form
{
    public string Result; public bool Chosen;
    readonly bool allowNone; PInput hex;
    static readonly string[] Swatches = new string[] {
        "#BEA9C7", "#D3AECA", "#E58FA3", "#F2A9BA", "#E8D5A0", "#A8D5A2", "#8FD5D5", "#8FA8E5",
        "#8A8794", "#5C5666", "#2A2530", "#201315", "#0C0B10", "#000000", "#F1EDF3", "#FFFFFF",
        "#C586C0", "#B48EAD", "#EBCB8B", "#A3BE8C", "#88C0D0", "#81A1C1", "#D08770", "#BF616A" };
    public ColorFlyout(string current, bool none)
    {
        allowNone = none;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true; BackColor = Theme.Panel;
        int sw = Shell.S(30), gap = Shell.S(6), pad = Shell.S(12);
        int w = pad * 2 + 8 * sw + 7 * gap, h = pad * 2 + 3 * sw + 2 * gap + Shell.S(8) + Shell.S(36) + Shell.S(8) + Shell.S(34);
        ClientSize = new Size(w, h);
        hex = new PInput(this, current != null && current.StartsWith("#") ? current : "", pad, pad + 3 * (sw + gap) + Shell.S(4), w - pad * 2, Shell.S(36), false); hex.Cue = "#RRGGBB";
        hex.Box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { Color c; if (Look.TryColor(hex.Text, out c)) Pick(Look.Hex(c)); e.SuppressKeyPress = true; } if (e.KeyCode == Keys.Escape) Close(); };
        int by = h - pad - Shell.S(34), bw = (w - pad * 2 - gap * 2) / 3;
        Add(Shell.Button("Keep", false, delegate { Pick("keep"); }), pad, by, bw);
        VButton n = Shell.Button("None", false, delegate { Pick("none"); }); n.Enabled = allowNone; Add(n, pad + bw + gap, by, bw);
        Add(Shell.Button("Custom...", false, delegate { using (ColorDialog d = new ColorDialog()) { d.FullOpen = true; Color c; if (Look.TryColor(current, out c)) d.Color = c; if (d.ShowDialog(this) == DialogResult.OK) Pick(Look.Hex(d.Color)); } }), pad + (bw + gap) * 2, by, bw);
        for (int i = 0; i < Swatches.Length; i++)
        {
            string hx = Swatches[i]; Color c; Look.TryColor(hx, out c);
            Panel p = new Panel(); p.BackColor = c; p.Cursor = Cursors.Hand; p.SetBounds(pad + (i % 8) * (sw + gap), pad + (i / 8) * (sw + gap), sw, sw);
            p.Click += delegate { Pick(hx); }; Controls.Add(p);
            p.Paint += delegate(object s, PaintEventArgs e) { using (Pen pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1); };
        }
        Deactivate += delegate { if (!Chosen && Visible) Close(); };
        Paint += delegate(object s, PaintEventArgs e) { using (Pen pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1); };
    }
    void Add(VButton b, int x, int y, int w) { b.SetBounds(x, y, w, Shell.S(34)); Controls.Add(b); }
    void Pick(string v) { Result = v; Chosen = true; Close(); }
    protected override bool ShowWithoutActivation { get { return false; } }
}

// ---- controls bound to a key in the session
class ColorField : Control
{
    readonly string label, key; readonly bool allowNone; bool hover;
    public ColorField(string text, string iniKey, bool none)
    {
        label = text; key = iniKey; allowNone = none;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Cursor = Cursors.Hand; Look.Changed += OnLook; Disposed += delegate { Look.Changed -= OnLook; };
    }
    void OnLook(object s, EventArgs e) { Invalidate(); }
    public string Value { get { string v = Look.Get(key, "keep"); return v.Length == 0 ? "keep" : v; } }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right) { Look.Set(key, "keep"); return; }
        ColorFlyout f = new ColorFlyout(Value, allowNone);
        Point p = PointToScreen(new Point(Width - f.Width, Height + 4));
        Screen sc = Screen.FromControl(this); if (p.Y + f.Height > sc.WorkingArea.Bottom) p.Y = PointToScreen(Point.Empty).Y - f.Height - 4;
        f.Location = p;
        f.FormClosed += delegate { if (f.Chosen) Look.Set(key, f.Result); };
        f.Show(FindForm());
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (GraphicsPath p = Theme.Round(r, 9 * Ui.K(g)))
        {
            using (SolidBrush b = new SolidBrush(hover ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p);
            using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
        }
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
        int sw = Shell.S(26), sh = Shell.S(18), pad = Shell.S(12);
        string v = Value; Color c; bool has = Look.TryColor(v, out c);
        g.DrawString(label, Font, new SolidBrush(Theme.Text), new RectangleF(pad, 0, Width - pad * 3 - sw - Shell.S(80), Height), sf);
        Rectangle sr = new Rectangle(Width - pad - sw, (Height - sh) / 2, sw, sh);
        using (GraphicsPath p = Theme.Round(sr, 5 * Ui.K(g)))
        {
            if (has) { using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p); }
            else { using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillPath(b, p); using (Pen d = new Pen(Theme.Muted)) { d.DashStyle = DashStyle.Dot; g.DrawPath(d, p); } }
            using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, p);
        }
        StringFormat rf = new StringFormat(); rf.Alignment = StringAlignment.Far; rf.LineAlignment = StringAlignment.Center;
        using (Font f = Ui.Reg(8.75f)) g.DrawString(has ? v.ToUpperInvariant() : v, f, new SolidBrush(Theme.Muted), new RectangleF(Width - pad - sw - Shell.S(88), 0, Shell.S(80), Height), rf);
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Invalidate(); }
}

class SegRow : Control
{
    readonly string label, key; readonly string[] values; PSeg seg; bool sync;
    public SegRow(string text, string iniKey, string[] vals, string[] names)
    {
        label = text; key = iniKey; values = vals;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        seg = new PSeg(null, names, Index(), 0, 0, 100); Controls.Add(seg);
        seg.Changed += delegate { if (!sync) Look.Set(key, values[seg.Selected]); };
        Look.Changed += OnLook; Disposed += delegate { Look.Changed -= OnLook; };
    }
    int Index() { int i = Array.IndexOf(values, Look.Get(key, values[0]).ToLowerInvariant()); return i < 0 ? 0 : i; }
    void OnLook(object s, EventArgs e) { sync = true; seg.Selected = Index(); sync = false; }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e); int w = Math.Min(Width / 2 + Shell.S(40), Shell.S(330));
        seg.SetBounds(Width - w, (Height - Shell.S(32)) / 2, w, Shell.S(32));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center;
        e.Graphics.DrawString(label, Font, new SolidBrush(Theme.Text), new RectangleF(Shell.S(2), 0, Width / 2, Height), sf);
    }
}

class TextRow : Control
{
    readonly string label, key; readonly PInput box; bool sync;
    public TextRow(string text, string iniKey, string cue)
    {
        label = text; key = iniKey;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        box = new PInput(null, Shown(), 0, 0, 100, 38, false); box.Cue = cue; Controls.Add(box);
        box.Box.TextChanged += delegate { if (!sync) { string t = box.Text.Trim(); Look.Set(key, t.Length == 0 ? "keep" : t); } };
        Look.Changed += OnLook; Disposed += delegate { Look.Changed -= OnLook; };
    }
    string Shown() { string v = Look.Get(key, "keep"); return v == "keep" || v == "0" ? "" : v; }
    void OnLook(object s, EventArgs e) { string v = Shown(); if (box.Text != v) { sync = true; box.Text = v; sync = false; } }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e); int w = Math.Min(Width / 2 + Shell.S(40), Shell.S(330));
        box.SetBounds(Width - w, (Height - Shell.S(38)) / 2, w, Shell.S(38));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center;
        e.Graphics.DrawString(label, Font, new SolidBrush(Theme.Text), new RectangleF(Shell.S(2), 0, Width / 2, Height), sf);
    }
}

static class LookUi
{
    // a switch tile bound to a 1/0 key (or on/off values)
    public static VButton Switch(string text, string sub, string key)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub ?? ""; b.Toggle = true; b.On = Look.On(key);
        b.Click += delegate { Look.Set(key, Look.On(key) ? "0" : "1"); };
        EventHandler sync = delegate { bool on = Look.On(key); if (b.On != on) { b.On = on; b.Invalidate(); } };
        Look.Changed += sync; b.Disposed += delegate { Look.Changed -= sync; };
        return b;
    }
    public static Label Note(string text)
    {
        Label l = new Label(); l.Text = text; l.Font = Ui.Reg(8.75f); l.ForeColor = Theme.Muted; l.BackColor = Color.Transparent; l.AutoSize = false; return l;
    }
}

// ---- the mock desktop
class PreviewDesk : Control
{
    Image wall; bool wallTried;
    public PreviewDesk()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Look.Changed += OnLook; Disposed += delegate { Look.Changed -= OnLook; if (wall != null) wall.Dispose(); };
    }
    void OnLook(object s, EventArgs e) { wallTried = false; if (wall != null) { wall.Dispose(); wall = null; } Invalidate(); }
    void LoadWall()
    {
        wallTried = true;
        try
        {
            string p = Convert.ToString(Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", ""));
            string requested = Look.Get("cutetool.style", "");
            if (requested.Length > 0 && requested != Theme.Style) p = Look.Artwork(requested);
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) { using (Image i = Image.FromFile(p)) { Bitmap b = new Bitmap(480, 270); using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(i, 0, 0, 480, 270); } wall = b; } }
        }
        catch { }
    }
    static Color Alpha(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        if (!wallTried) LoadWall();
        float u = Math.Min(Width / 640f, Height / 330f); if (u < 0.5f) u = 0.5f;
        RectangleF full = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        bool themed = Look.On("theme.windows");
        Color accent = Look.ColorOf("accent.color", Theme.Accent);
        Color caption = themed ? Look.ColorOf("theme.caption", Theme.Panel) : Color.White;
        Color capText = themed ? Look.ColorOf("theme.text", Theme.Text) : Color.Black;
        Color border = themed ? Look.ColorOf("theme.border", Theme.Accent) : Color.FromArgb(120, 120, 120);
        if (themed && Look.On("accent.sync_border") && Look.ColorOf("accent.color", Color.Empty) != Color.Empty) border = accent;
        string fa = Look.Get("focus.active_border", "keep"), fi = Look.Get("focus.inactive_border", "keep");
        Color active = border, inactive = border; bool activeNone = false, inactiveNone = false;
        Color tc;
        if (fa == "none") activeNone = true; else if (Look.TryColor(fa, out tc)) active = tc;
        if (fi == "none") inactiveNone = true; else if (Look.TryColor(fi, out tc)) inactive = tc;
        Color back = Look.On("theme.classic_colors") && themed ? Color.FromArgb(32,19,21) : Color.White;
        Color listText = Look.On("theme.classic_colors") && themed ? Theme.Text : Color.Black;
        Color navBg = Look.On("theme.explorer_bg") && themed ? Look.ColorOf("theme.explorer_bg_color", Theme.Bg) : Color.FromArgb(243, 243, 243);

        using (GraphicsPath clip = Theme.Round(full, 12 * u))
        {
            g.SetClip(clip);
            if (wall != null) g.DrawImage(wall, new Rectangle(0, 0, Width, Height));
            else using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Color.FromArgb(46, 34, 64), Color.FromArgb(14, 12, 24), 35f)) g.FillRectangle(lb, 0, 0, Width, Height);
            // inactive window (behind)
            RectangleF w2 = new RectangleF(Width * 0.07f, Height * 0.09f, Width * 0.44f, Height * 0.56f);
            DrawWindow(g, w2, "Settings", caption, capText, inactive, inactiveNone, back, listText, navBg, false, accent, u, themed);
            // active window (front)
            RectangleF w1 = new RectangleF(Width * 0.26f, Height * 0.2f, Width * 0.5f, Height * 0.56f);
            DrawWindow(g, w1, "File Explorer", caption, capText, active, activeNone, back, listText, navBg, true, accent, u, themed);
            // context menu
            RectangleF m = new RectangleF(Width * 0.62f, Height * 0.42f, Width * 0.2f, Height * 0.27f);
            Color menuBg = Look.ColorOf("syscolors.menu", themed ? Color.FromArgb(32, 30, 38) : Color.White);
            using (GraphicsPath p = Theme.Round(m, 7 * u)) { using (SolidBrush b = new SolidBrush(menuBg)) g.FillPath(b, p); using (Pen pen = new Pen(Alpha(Color.Gray, 120))) g.DrawPath(pen, p); }
            string[] mi = new string[] { "Open", "Copy", "Rename", "Properties" };
            for (int i = 0; i < mi.Length; i++)
            {
                RectangleF ir = new RectangleF(m.X + 6 * u, m.Y + 6 * u + i * m.Height / 4.3f, m.Width - 12 * u, m.Height / 4.3f - 2 * u);
                if (i == 1) using (GraphicsPath p = Theme.Round(ir, 4 * u)) using (SolidBrush b = new SolidBrush(Look.On("accent.highlight") ? Alpha(accent, 200) : Alpha(Color.Gray, 70))) g.FillPath(b, p);
                using (Font f = Ui.Reg(7.5f * u)) g.DrawString(mi[i], f, new SolidBrush(themed ? Theme.Text : Color.Black), ir.X + 6 * u, ir.Y + 1 * u);
            }
            // taskbar
            string style = Look.Get("taskbar.style", "windows").ToLowerInvariant();
            RectangleF tb = new RectangleF(0, Height - 28 * u, Width, 28 * u);
            Color tint = Look.ColorOf("taskbar.tint", Color.FromArgb(12, 11, 16));
            int op = 35; int.TryParse(Look.Get("taskbar.opacity", "35"), out op);
            if (style == "windows") using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 28, 28, 34))) g.FillRectangle(b, tb);
            else if (style == "glass") using (SolidBrush b = new SolidBrush(Alpha(tint, 60 + op * 2))) g.FillRectangle(b, tb);
            else if (style == "tint") using (SolidBrush b = new SolidBrush(Alpha(tint, 255 * op / 100))) g.FillRectangle(b, tb);
            bool left = Look.Get("taskbar.alignment", "center") == "left";
            float ix = left ? 10 * u : Width / 2f - 52 * u;
            Color icon = Look.On("accent.taskbar") ? accent : Color.FromArgb(200, 200, 210);
            using (SolidBrush start = new SolidBrush(Color.FromArgb(110, 178, 255)))
                for (int row = 0; row < 2; row++) for (int col = 0; col < 2; col++)
                    g.FillRectangle(start, ix + col * 8.5f * u, tb.Y + (6 + row * 8.5f) * u, 7 * u, 7 * u);
            for (int i = 1; i < 5; i++)
                using (GraphicsPath p = Theme.Round(new RectangleF(ix + i * 22 * u, tb.Y + 6 * u, 16 * u, 16 * u), 4 * u)) using (SolidBrush b = new SolidBrush(Alpha(icon, 150))) g.FillPath(b, p);
            if (!left && ix > 82*u) using (SolidBrush b = new SolidBrush(Color.White)) {
                using (Font f = Ui.Reg(7f*u)) g.DrawString("◀  ▷  ▶   Media", f, b, 5*u, tb.Y+8*u);
            }
            using (Font f = Ui.Reg(7f * u)) g.DrawString("14:32", f, new SolidBrush(Color.FromArgb(220, 220, 230)), Width - 40 * u, tb.Y + 8 * u);
            g.ResetClip();
            using (Pen pen = new Pen(Theme.Line)) g.DrawPath(pen, clip);
        }
    }
    void DrawWindow(Graphics g, RectangleF r, string title, Color cap, Color capText, Color border, bool noBorder, Color back, Color listText, Color navBg, bool front, Color accent, float u, bool themed)
    {
        float cap_h = 22 * u;
        using (GraphicsPath shadow = Theme.Round(new RectangleF(r.X - 1, r.Y + 3 * u, r.Width + 2, r.Height + 2), 9 * u)) using (SolidBrush b = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillPath(b, shadow);
        using (GraphicsPath p = Theme.Round(r, 8 * u))
        {
            using (SolidBrush b = new SolidBrush(back)) g.FillPath(b, p);
            g.SetClip(p, CombineMode.Intersect);
            using (SolidBrush b = new SolidBrush(cap)) g.FillRectangle(b, r.X, r.Y, r.Width, cap_h);
            using (SolidBrush b = new SolidBrush(navBg)) g.FillRectangle(b, r.X, r.Y + cap_h, r.Width * 0.28f, r.Height - cap_h);
            using (Font f = Ui.Reg(7.5f * u)) g.DrawString(title, f, new SolidBrush(capText), r.X + 10 * u, r.Y + 4 * u);
            for (int i = 0; i < 3; i++) using (SolidBrush b = new SolidBrush(Color.FromArgb(front ? 190 : 110, capText))) g.FillEllipse(b, r.Right - (14 + i * 14) * u, r.Y + 8 * u, 6 * u, 6 * u);
            for (int i = 0; i < 4; i++)
            {
                RectangleF row = new RectangleF(r.X + r.Width * 0.3f, r.Y + cap_h + 8 * u + i * 20 * u, r.Width * 0.66f, 16 * u);
                if (i == 1) using (GraphicsPath rp = Theme.Round(row, 4 * u)) using (SolidBrush b = new SolidBrush(Look.On("accent.highlight") ? Color.FromArgb(front ? 200 : 110, accent) : Color.FromArgb(70, 128, 128, 128))) g.FillPath(b, rp);
                using (Font f = Ui.Reg(7.25f * u)) g.DrawString(i == 0 ? "Documents" : i == 1 ? "Pictures" : i == 2 ? "Games" : "Downloads", f, new SolidBrush(listText), row.X + 8 * u, row.Y + 1.5f * u);
            }
            for (int i = 0; i < 4; i++) using (SolidBrush b = new SolidBrush(Color.FromArgb(90, listText))) g.FillRectangle(b, r.X + 10 * u, r.Y + cap_h + 12 * u + i * 16 * u, r.Width * 0.18f, 5 * u);
            g.ResetClip();
            if (!noBorder) using (Pen pen = new Pen(border, Math.Max(1.5f, 2f * u))) g.DrawPath(pen, p);
        }
    }
}

// ---- the bar at the bottom of an appearance page: status, Apply, Undo, Discard
class ApplyBar : Control
{
    readonly VButton bApply, bUndo, bDiscard; readonly Label status;
    public ApplyBar()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent;
        status = new Label(); status.Font = Ui.Reg(8.75f); status.ForeColor = Theme.Muted; status.BackColor = Color.Transparent; status.AutoSize = false; status.TextAlign = ContentAlignment.MiddleLeft;
        bApply = Shell.Button("Apply", true, delegate { Look.Apply(""); });
        bUndo = Shell.Button("Undo", false, delegate { Look.UndoLast(); });
        bDiscard = Shell.Button("Discard changes", false, delegate { Look.Discard(); });
        Controls.Add(status); Controls.Add(bApply); Controls.Add(bUndo); Controls.Add(bDiscard);
        Look.Changed += OnLook; Look.Applied += OnLook; Disposed += delegate { Look.Changed -= OnLook; Look.Applied -= OnLook; };
        OnLook(null, null);
    }
    void OnLook(object s, EventArgs e)
    {
        bool dirty = Look.Dirty;
        bApply.Enabled = dirty && !Look.Busy; bDiscard.Enabled = dirty; bUndo.Enabled = Look.CanUndo && !Look.Busy;
        status.Text = dirty ? "Changes are shown in the preview. Press Apply to change Windows." : Look.Status;
        bApply.Invalidate(); bUndo.Invalidate(); bDiscard.Invalidate();
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e); int gap = Shell.S(10), bw = Shell.S(150), h = Height;
        bApply.SetBounds(Width - bw, 0, bw, h); bUndo.SetBounds(Width - bw * 2 - gap, 0, bw, h); bDiscard.SetBounds(Width - bw * 3 - gap * 2, 0, Shell.S(170), h);
        bDiscard.Left = Width - bw * 2 - gap * 2 - Shell.S(170);
        status.SetBounds(0, 0, Math.Max(100, bDiscard.Left - gap), h);
    }
}

// ---- page host: scrolling cards on top, the Apply bar at the bottom
class AppearanceHost : Panel
{
    public readonly FlowPage Flow = new FlowPage();
    readonly ApplyBar bar = new ApplyBar();
    public AppearanceHost()
    {
        BackColor = Theme.Bg; SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        Controls.Add(Flow); Controls.Add(bar);
        if (Look.Sync == null || Look.Sync.IsDisposed) Look.Sync = this;
        HandleCreated += delegate { if (Look.Sync == null || Look.Sync.IsDisposed) Look.Sync = this; };
        if (!Look.Dirty) Look.Reload();
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e); int bh = Shell.S(40), gap = Shell.S(12);
        bar.SetBounds(0, Height - bh, Width, bh);
        Flow.SetBounds(0, 0, Width, Math.Max(50, Height - bh - gap));
    }
    protected static VButton Tile(string text, string sub, EventHandler click) { VButton b = new VButton(); b.Text = text; b.Sub = sub ?? ""; if (click != null) b.Click += click; return b; }
}

// Looks: preview, presets, accent
class LooksPage : AppearanceHost
{
    readonly Hud hud; readonly TrayApp app; PInput nameBox;
    public LooksPage(Hud h, TrayApp a)
    {
        hud = h; app = a;
        Flow.Card("CUTEOS + CUTETOOL").Add(56,
            Tile("Seaside", "Default", delegate { Look.StageStyle("Seaside", "#F29BAF", "#191B2A", "#26293D", "#FFF3F5"); }),
            Tile("Hu Tao", "Original", delegate { Look.StageStyle("Hu Tao", "#FF9277", "#22111C", "#331926", "#FFF0D9"); }))
            .Add(56, Tile("Cappie", "Cloud Nine", delegate { Look.StageStyle("Cappie", "#FF81C5", "#0C1230", "#151F46", "#FFF6FE"); }),
            Tile("Phoenix", "Daybreak", delegate { Look.StageStyle("Phoenix", "#FFD477", "#09162C", "#122341", "#FFF9ED"); }))
            .Add(42, LookUi.Note("Apply changes the palette and wallpaper on all monitors. WinRust uses matching shared themes when active. Active wallpaper schedules still run."));
        PreviewDesk pv = new PreviewDesk();
        Flow.Card("PREVIEW").Add(280, pv).Add(28, LookUi.Note("This is a mock desktop. It follows every change on these pages before anything is applied to Windows."));
        FlowCard lk = Flow.Card("LOOKS");
        string[] names = Look.BuiltinNames();
        for (int i = 0; i < names.Length; i += 2)
        {
            int a1 = i, a2 = i + 1;
            VButton t1 = Tile(names[a1], Look.BuiltinSub(a1), delegate { Look.ApplyBuiltin(a1); });
            if (a2 < names.Length) lk.Add(50, t1, Tile(names[a2], Look.BuiltinSub(a2), delegate { Look.ApplyBuiltin(a2); })); else lk.Add(50, t1);
        }
        string[] mine = Look.UserLooks();
        for (int i = 0; i < mine.Length; i += 2)
        {
            string f1 = mine[i], f2 = i + 1 < mine.Length ? mine[i + 1] : null;
            VButton t1 = Tile(Path.GetFileNameWithoutExtension(f1), "your look", delegate { Load(f1); });
            if (f2 != null) lk.Add(50, t1, Tile(Path.GetFileNameWithoutExtension(f2), "your look", delegate { Load(f2); })); else lk.Add(50, t1);
        }
        nameBox = new PInput(null, "", 0, 0, 100, 40, false); nameBox.Cue = "Name this look to save it";
        lk.Add(44, nameBox, Shell.Button("Save current look", false, delegate { Save(); }));
        lk.Add(44, Shell.Button("Import .cutelook...", false, delegate { Import(); }), Shell.Button("Export .cutelook...", false, delegate { Export(); }), Shell.Button("Open looks folder", false, delegate { try { Process.Start("explorer.exe", "\"" + Look.LooksDir + "\""); } catch { } }));

        FlowCard ac = Flow.Card("ACCENT");
        ac.Add(40, new ColorField("Accent colour", "accent.color", false));
        ac.Add(52, LookUi.Switch("Start and taskbar use it", "Windows accent for Start and the taskbar", "accent.taskbar"), LookUi.Switch("Selection colours", "highlight in lists and classic programs", "accent.highlight"));
        ac.Add(52, LookUi.Switch("Window border follows it", "CuteShell window border = accent", "accent.sync_border"));
        ac.Add(30, LookUi.Note("Right-click a colour field to set it back to Keep (Windows' own value). Nothing is patched; every value can be undone with Undo or Windows default."));

        LookSchedulePanel.AddTo(Flow);
        FlowCard more = Flow.Card("CURSORS, SOUNDS AND WALLPAPER");
        more.Add(52, Tile("CuteOS cursors, sounds and wallpaper", "applies the CuteOS set (sign out once to finish)", delegate { if (app != null) app.Action("cutelook"); }), Tile("CuteShell", "taskbar, Start menu, Explorer", delegate { hud.Go("cuteshell"); }));
        FlowCard fm = Flow.Card("WINDOWS APPEARANCE");
        fm.Add(52, Tile("Explorer and Windows tools", "Folder tree, Registry Editor and consoles", delegate { if (hud != null) hud.Go("colours"); }),
            Tile("Orbit preset", "Preview before applying", delegate { Look.ApplyBuiltin(Array.IndexOf(Look.BuiltinNames(), "Orbit")); }));
        fm.Add(40, LookUi.Note("Win+E uses Windows Explorer after migration. Apps with their own interface may only follow the window frame colour."));
        Flow.Relayout();
    }
    void Save()
    {
        try { string n = Look.SafeName(nameBox.Text); Look.Export(Path.Combine(Look.LooksDir, n + ".cutelook"), n); Look.Status = "Saved look \"" + n + "\"."; hud.Reload("look"); } catch (Exception e) { Look.Status = "Could not save: " + e.Message; }
    }
    void Load(string path) { try { Look.Import(path); } catch (Exception e) { Look.Status = "Could not open the look: " + e.Message; } }
    void Import()
    {
        using (OpenFileDialog d = new OpenFileDialog()) { d.Filter = "CuteOS look (*.cutelook)|*.cutelook"; if (d.ShowDialog() == DialogResult.OK) Load(d.FileName); }
    }
    void Export()
    {
        using (SaveFileDialog d = new SaveFileDialog()) { d.Filter = "CuteOS look (*.cutelook)|*.cutelook"; d.FileName = "My look.cutelook"; if (d.ShowDialog() == DialogResult.OK) { try { Look.Export(d.FileName, Path.GetFileNameWithoutExtension(d.FileName)); Look.Status = "Exported."; } catch (Exception e) { Look.Status = "Could not export: " + e.Message; } } }
    }
}

// Colours and windows: title bars, focus border, per-program rules, consoles and old tools
class WindowsPage : AppearanceHost
{
    RowList rules; PInput rProg, rCap, rBorder; PSeg rCorner, rBack; bool loadingRule;
    static readonly string[] Corners = new string[] { "default", "round", "small", "square" };
    static readonly string[] Backdrops = new string[] { "default", "none", "mica", "acrylic", "tabbed" };
    public WindowsPage()
    {
        FlowCard wc = Flow.Card("WINDOW COLOURS");
        wc.Add(52, LookUi.Switch("Colour every window", "title bar, border and title text (Windows 11)", "theme.windows"), LookUi.Switch("Dark title bars", "asks Windows for dark caption buttons", "theme.dark"));
        wc.Add(40, new ColorField("Title bar", "theme.caption", false), new ColorField("Border", "theme.border", false), new ColorField("Title text", "theme.text", false));
        wc.Add(30, LookUi.Note("Done from outside with DWM window attributes. Games, launchers and anti-cheat programs are never touched, and nothing changes while a fullscreen app is in front."));

        FlowCard fb = Flow.Card("FOCUS BORDER");
        fb.Add(40, new ColorField("Focused window", "focus.active_border", true), new ColorField("Other windows", "focus.inactive_border", true));
        fb.Add(30, LookUi.Note("Pick None for no border at all. Keep uses the window border colour above."));

        FlowCard rc = Flow.Card("PER-PROGRAM RULES");
        rules = new RowList(new string[] { "Program", "Title bar", "Border", "Corners", "Backdrop" }, new int[] { 0, 110, 110, 100, 110 }); rules.EmptyText = "No rules yet.";
        rc.Add(190, rules);
        rProg = new PInput(null, "", 0, 0, 100, 38, false); rProg.Cue = "Program (discord)";
        rCap = new PInput(null, "", 0, 0, 100, 38, false); rCap.Cue = "Title bar #RRGGBB";
        rBorder = new PInput(null, "", 0, 0, 100, 38, false); rBorder.Cue = "Border #RRGGBB";
        rc.Add(44, rProg, rCap, rBorder);
        rCorner = new PSeg(null, new string[] { "Default", "Round", "Small", "Square" }, 0, 0, 0, 100);
        rBack = new PSeg(null, new string[] { "Default", "None", "Mica", "Acrylic", "Tabbed" }, 0, 0, 0, 100);
        rc.Add(36, rCorner, rBack);
        rc.Add(44, Shell.Button("Add or update rule", true, delegate { SaveRule(); }), Shell.Button("Remove selected rule", false, delegate { RemoveRule(); }));
        rc.Add(30, LookUi.Note("Lets Discord look different from Explorer. Backdrop shows fully only in apps with a transparent frame; others get it in the title bar."));
        rules.SelectionChanged += delegate { LoadRule(); };
        Look.Changed += OnLook; Disposed += delegate { Look.Changed -= OnLook; };

        FlowCard oc = Flow.Card("OLD PROGRAMS AND CONSOLES");
        oc.Add(52, LookUi.Switch("Dark panes in old tools", "Registry Editor, MMC, System Information: tree and list panes", "theme.old_tools"), LookUi.Switch("Dark classic colours", "Window, text and grey text system colours", "theme.classic_colors"));
        oc.Add(52, LookUi.Switch("Explorer folder tree", "background of the left pane", "theme.explorer_bg"), LookUi.Switch("Windows Terminal scheme", "Default profiles without a custom scheme", "terminal.scheme"));
        oc.Add(52, LookUi.Switch("Windows Terminal is the default", "cmd, PowerShell, WSL and console programs", "terminal.default_terminal"), LookUi.Switch("Classic console colours", "console windows that do not use Terminal", "terminal.console_colors"));
        oc.Add(30, LookUi.Note("Old tools are themed with normal window messages (not menus, scrollbars or column headers). A profile in Terminal that sets its own colour scheme keeps it."));
        Flow.Relayout(); Fill();
    }
    void OnLook(object s, EventArgs e) { Fill(); }
    static string Tok(string spec, string name)
    {
        foreach (string t in spec.Split(new char[] { ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)) { int eq = t.IndexOf('='); if (eq > 0 && t.Substring(0, eq).Trim().ToLowerInvariant() == name) return t.Substring(eq + 1).Trim(); }
        return "";
    }
    void Fill()
    {
        List<RowItem> rows = new List<RowItem>(); List<string> keys = new List<string>();
        foreach (string k in Look.Pending.Keys) if (k.StartsWith("rules.")) keys.Add(k);
        keys.Sort();
        foreach (string k in keys)
        {
            string spec = Look.Pending[k]; if (spec.Trim().Length == 0) continue;
            rows.Add(new RowItem(k.Substring(6), k.Substring(6), Tok(spec, "caption"), Tok(spec, "border"), Tok(spec, "corner"), Tok(spec, "backdrop")));
        }
        rules.SetItems(rows);
    }
    void LoadRule()
    {
        RowItem r = rules.Selected; if (r == null) return;
        loadingRule = true;
        rProg.Text = r.Cells[0]; rCap.Text = r.Cells[1]; rBorder.Text = r.Cells[2];
        int c = Array.IndexOf(Corners, r.Cells[3].ToLowerInvariant()); rCorner.Selected = c < 0 ? 0 : c;
        int b = Array.IndexOf(Backdrops, r.Cells[4].ToLowerInvariant()); rBack.Selected = b < 0 ? 0 : b;
        loadingRule = false;
    }
    static string Name(string s) { s = s.Trim().ToLowerInvariant(); if (s.EndsWith(".exe")) s = s.Substring(0, s.Length - 4); StringBuilder sb = new StringBuilder(); foreach (char c in s) if (char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.') sb.Append(c); return sb.ToString(); }
    void SaveRule()
    {
        string n = Name(rProg.Text); if (n.Length == 0) { Look.Status = "Type the program name first (without .exe)."; return; }
        List<string> parts = new List<string>(); Color c;
        if (Look.TryColor(rCap.Text.Trim().ToUpperInvariant(), out c)) parts.Add("caption=" + Look.Hex(c));
        if (Look.TryColor(rBorder.Text.Trim().ToUpperInvariant(), out c)) parts.Add("border=" + Look.Hex(c)); else if (rBorder.Text.Trim().ToLowerInvariant() == "none") parts.Add("border=none");
        if (rCorner.Selected > 0) parts.Add("corner=" + Corners[rCorner.Selected]);
        if (rBack.Selected > 0) parts.Add("backdrop=" + Backdrops[rBack.Selected]);
        if (parts.Count == 0) { Look.Status = "Give the rule at least one colour, corner style or backdrop."; return; }
        Look.Set("rules." + n, string.Join(" ", parts.ToArray()));
    }
    void RemoveRule()
    {
        RowItem r = rules.Selected; if (r == null) { Look.Status = "Select a rule in the list first."; return; }
        Look.Set("rules." + r.Cells[0], null);
    }
}

// Fonts, effects and the 31 system colours
class FontsPage : AppearanceHost
{
    static readonly string[] Tri = new string[] { "keep", "on", "off" };
    static readonly string[] TriNames = new string[] { "Keep", "On", "Off" };
    static readonly string[][] Effects = new string[][] {
        new string[] { "effects.window_animation", "Window animations" }, new string[] { "effects.menu_animation", "Menu animations" }, new string[] { "effects.tooltip_animation", "Tooltip animations" },
        new string[] { "effects.client_animation", "Control animations" }, new string[] { "effects.combo_animation", "Drop-down animations" }, new string[] { "effects.smooth_scroll", "Smooth list scrolling" },
        new string[] { "effects.selection_fade", "Selection fade" }, new string[] { "effects.drag_contents", "Show window contents while dragging" }, new string[] { "effects.transparency", "Transparency effects" }, new string[] { "effects.system_dark", "Windows dark mode (File Explorer list, menus, Settings)" } };
    public FontsPage()
    {
        FlowCard fc = Flow.Card("FONTS AND SIZES");
        fc.Add(44, new TextRow("Title bar font", "fonts.caption", "keep   e.g. Segoe UI Variable Text, 10"));
        fc.Add(44, new TextRow("Menu font", "fonts.menu", "keep"));
        fc.Add(44, new TextRow("Message box font", "fonts.message", "keep"));
        fc.Add(44, new TextRow("Status bar font", "fonts.status", "keep"));
        fc.Add(44, new TextRow("Icon label font", "fonts.icon", "keep"));
        fc.Add(44, new TextRow("Scrollbar width (px)", "fonts.scrollbar_width", "keep"));
        fc.Add(44, new TextRow("Title bar height (px)", "fonts.caption_height", "keep"));
        fc.Add(44, new TextRow("ClearType contrast (1000-2200)", "fonts.cleartype_contrast", "keep"));
        fc.Add(30, LookUi.Note("Format: font name, size in points. New Windows 11 apps (Settings, parts of Explorer) ignore these system fonts. Leave a field empty to keep Windows' own value."));

        FlowCard ef = Flow.Card("EFFECTS");
        foreach (string[] e in Effects) ef.Add(40, new SegRow(e[1], e[0], Tri, TriNames));
        ef.Add(44, Shell.Button("Snappy preset (all animations off)", false, delegate { foreach (string[] e in Effects) if (e[0] != "effects.transparency" && e[0] != "effects.drag_contents" && e[0] != "effects.system_dark") Look.Set(e[0], "off"); }),
            Shell.Button("Everything back to Keep", false, delegate { foreach (string[] e in Effects) Look.Set(e[0], "keep"); }));

        FlowCard sc = Flow.Card("SYSTEM COLOURS");
        string[] ks = new string[] { "scrollbar", "desktop", "active_title", "inactive_title", "menu", "window", "window_frame", "menu_text", "window_text", "title_text", "active_border", "inactive_border", "workspace", "highlight", "highlight_text",
            "button_face", "button_shadow", "gray_text", "button_text", "inactive_title_text", "button_highlight", "button_dark_shadow", "button_light", "info_text", "info_window", "button_alt_face", "hot_tracking", "gradient_active", "gradient_inactive", "menu_highlight", "menu_bar" };
        string[] nm = new string[] { "Scroll bar", "Desktop", "Active title bar", "Inactive title bar", "Menu", "Window", "Window frame", "Menu text", "Window text", "Title bar text", "Active border", "Inactive border", "Workspace", "Selection", "Selection text",
            "Button face", "Button shadow", "Grey text", "Button text", "Inactive title text", "Button highlight", "Button dark shadow", "Button light", "Tooltip text", "Tooltip background", "Button alternate face", "Hot-track link", "Active title gradient", "Inactive title gradient", "Menu selection", "Menu bar" };
        for (int i = 0; i < ks.Length; i += 2)
        {
            ColorField a = new ColorField(nm[i], "syscolors." + ks[i], false);
            if (i + 1 < ks.Length) sc.Add(40, a, new ColorField(nm[i + 1], "syscolors." + ks[i + 1], false)); else sc.Add(40, a);
        }
        sc.Add(30, LookUi.Note("All 31 classic colours. They fix the light leftovers in old dialogs. Keep means Windows' own colour; Undo puts back what was there before."));
        Flow.Relayout();
    }
}
