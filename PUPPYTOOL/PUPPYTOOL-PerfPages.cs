// PUPPYTOOL-PerfPages.cs - the performance pages of the Orbit window (C# 5):
//   Tune: ThreadBoost, Compare, Optimizations      Devices: GPU tuning, Network, Driver manager, Device map
// They only show and start things; the work is in Sched, Bench, Inventory, Driver, the network scripts and TweakEngine.
// No page keeps running in the background: the live views refresh only while they are visible.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class PerfUi
{
    public static Label Text(string s) { Label l = LookUi.Note(s); l.Font = Ui.Reg(9.25f); return l; }
    public static bool GameRuns() { try { return Booster.Active || GameDetect.Detect().Length > 0; } catch { return false; } }
    public static string Script(string file, string args, int waitSec)
    {
        string ps = Path.Combine(Path.Combine(Config.Root, "PUPPYTOOL"), file); if (!File.Exists(ps)) return file + " is not installed.";
        ProcessStartInfo si = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps + "\" " + args); si.UseShellExecute = false; si.CreateNoWindow = true;
        using (Process p = Process.Start(si)) { if (!p.WaitForExit(waitSec * 1000)) return "Still running after " + waitSec + " seconds."; return p.ExitCode == 0 ? "" : "It ended with code " + p.ExitCode + ". See the log."; }
    }
}

// ================================================================= Tune > ThreadBoost
sealed class ThreadBoostPage : ToolPage
{
    readonly TrayApp app; readonly Label about, state, live; readonly RowList rows; readonly PSeg mode; readonly PSwitch anti, core0; readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer(); readonly FlowCard detail; readonly VButton more, reset; readonly Action<string> go; bool loading = true;
    static readonly string[] About = {
        "ThreadBoost does nothing. Windows and Intel Thread Director place every thread.",
        "Exactly what versions up to 3.47 did: background programs move to the E-cores and core 0 is avoided. Its guidance for single game threads never worked, because Windows refused every call.",
        "The same rules as before, with the guidance for single game threads repaired.",
        "Watches first and only acts when there is a reason: the main or render thread sits on an E-core, on a core busy with driver work, or both share one core. Everything else stays with Windows. If frame times get worse, it steps back by itself." };
    readonly RowList map;
    public ThreadBoostPage(TrayApp app, Action<string> go)
    {
        this.app = app; this.go = go; Config c = app == null ? new Config() : app.Cfg;
        FlowCard k = Flow.Card("How game threads are placed"); mode = new PSeg(null, new string[] { "Windows only", "Version 1", "Version 1 repaired", "Adaptive" }, c.BoostMode, 0, 0, 100); about = PerfUi.Text(About[c.BoostMode]);
        k.Add(34, mode).Add(56, about); mode.Changed += delegate { about.Text = About[mode.Selected]; Save(); };
        anti = new PSwitch(null, "Also guide single threads in games with an anti-cheat", c.BoostAntiCheat, 0, 0, 100); core0 = new PSwitch(null, "Always keep core 0 free (needs a restart)", c.ReserveCore0, 0, 0, 100);
        k.Add(30, anti).Add(52, PerfUi.Text("Off by default for Fortnite, Valorant and Roblox: guiding a thread needs a permission on the game's threads that some anti-cheats watch. It never reads or changes game memory, but nobody can promise how an anti-cheat reacts. Background programs still move away in every game."));
        k.Add(30, core0).Add(38, PerfUi.Text("Only for testing. Adaptive already keeps games off core 0 while interrupts are busy there, and gives it back afterwards."));
        anti.Changed += delegate { if (loading) return; if (anti.Checked && MessageBox.Show(FindForm(), "ThreadBoost will ask Windows for permission to set the preferred core of single game threads, also in games with an anti-cheat.\n\nIt does not touch game memory and does not go around protection: if Windows or the anti-cheat refuses, it stops at once. There is still a small risk that an anti-cheat dislikes it.\n\nTurn it on?", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { anti.Force(false); return; } Save(); };
        core0.Changed += delegate { Save(); };
        FlowCard rules = Flow.Card("Thread Director");
        PSwitch focus = new PSwitch(null, "Restore scheduling when the game loses focus", c.FocusBoost, 0, 0, 100);
        PSwitch irq = new PSwitch(null, "Adaptive: avoid cores with pinned device interrupts", c.AvoidPins, 0, 0, 100);
        PSwitch wake=new PSwitch(null,"ETW wakeup scheduling (experimental)",c.WakeupBoost,0,0,100);
        rules.Add(34, focus).Add(34, irq).Add(34,wake).Add(46,PerfUi.Text("Samples six seconds per minute while focused. Uses verified ready-to-run delays for soft main/render hints only; skips protected games and occupied trace sessions."));
        wake.Changed+=delegate{c.WakeupBoost=wake.Checked;Save();};
        focus.Changed += delegate { c.FocusBoost = focus.Checked; Save(); };
        irq.Changed += delegate { c.AvoidPins = irq.Checked; Save(); };
        PInput names = new PInput(null, string.Join(Environment.NewLine, c.PerformanceGames.ToArray()), 0, 0, 100, 60, true);
        rules.Add(56, PerfUi.Text("Optional P-core preference for detected games in Adaptive mode. One process name per line. Uses soft CPU sets on verified hybrid CPUs, excluding core 0. Remove a name to restore normal placement."))
             .Add(64, names).Add(36, Shell.Button("Save game rules", false, delegate {
                List<string> list = new List<string>();
                foreach (string line in names.Box.Lines)
                {
                    string name = line.Trim();
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                    if (name == "") continue;
                    if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Say("Enter a process name without its folder."); return; }
                    if (!list.Exists(delegate(string entry) { return entry.Equals(name, StringComparison.OrdinalIgnoreCase); })) list.Add(name);
                }
                c.PerformanceGames = list;
                names.Text = string.Join(Environment.NewLine, list.ToArray());
                Save();
             }));
        PInput excluded = new PInput(null, string.Join(Environment.NewLine, c.BoostExclusions.ToArray()), 0, 0, 100, 60, true);
        rules.Add(52, PerfUi.Text("Protected background processes: ThreadBoost will not alter priority, I/O, EcoQoS or CPU sets for these exact process names. Put latency-sensitive audio or peripheral software here if needed. One executable name per line.")).Add(64, excluded).Add(36, Shell.Button("SAVE EXCLUSIONS", false, delegate {
            List<string> list = new List<string>();
            foreach(string line in excluded.Box.Lines) {
                string name=line.Trim(); if(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name=name.Substring(0,name.Length-4);
                if(name=="" )continue;
                if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0){Say("Enter an executable name, not a path.");return;}
                if(!list.Exists(delegate(string entry){return entry.Equals(name,StringComparison.OrdinalIgnoreCase);}))list.Add(name);
            }
            c.BoostExclusions=list; excluded.Text=string.Join(Environment.NewLine,list.ToArray()); Save();
        }));
        map = new RowList(new string[]{"Core","Logical CPUs","Busy","DPC + IRQ","Pins","Placement"}, new int[]{76,112,65,90,54,0});
        map.EmptyText = "Waiting for a game and a ThreadBoost sample.";
        Flow.Card("Live core map").Add(220, map).Add(44, PerfUi.Text("P and E mark physical core types. Load shows the busiest sibling. Pins count configured PCI interrupt policies. A thread hint is a preference, not measured residency."));
        VisibleChanged += delegate { Booster.MapVisible = Visible; };
        Disposed += delegate { Booster.MapVisible = false; };
        FlowCard n = Flow.Card("Right now"); state = PerfUi.Text(""); live = PerfUi.Text(""); n.Add(40, state).Add(36, live);
        reset = Shell.Button("Try stopped games again", false, delegate { SchedStore.Reset(); Say("ThreadBoost will try again at the next game start."); Refresh2(); }); more = Shell.Button("Show thread details", false, delegate { ToggleDetail(); });
        n.Add(38, more, reset, Shell.Button("Compare on and off", true, delegate { go("compare"); })).Add(22, Status);
        detail = Flow.Card("Threads of the running game"); rows = new RowList(new string[] { "Thread", "Job", "CPU", "Sure", "Core", "What happens and why" }, new int[] { 130, 80, 50, 55, 90, 0 }); rows.EmptyText = "Start a game to see its busiest threads."; detail.Add(300, rows); detail.SetShown(false);
        timer.Interval = 2000; timer.Tick += delegate { if (Visible) Refresh2(); }; VisibleChanged += delegate { timer.Enabled = Visible; Booster.Diagnostics = Visible && !detail.Hidden; }; Disposed += delegate { timer.Dispose(); Booster.Diagnostics = false; };
        loading = false; Refresh2(); Finish();
    }
    void Save() { if (loading || app == null) return; app.SetBoost(mode.Selected, anti.Checked, core0.Checked); Say("Saved" + (core0.Checked && !Core0.Active() ? ". Core 0 is reserved after the next restart." : ".")); Refresh2(); }
    void ToggleDetail() { detail.SetShown(detail.Hidden); more.Text = detail.Hidden ? "Show thread details" : "Hide thread details"; more.Invalidate(); Booster.Diagnostics = !detail.Hidden; Flow.Relayout(); Refresh2(); }
    static double Irq0(CorePressure p, CpuTopology t) { CoreLoad c = p.Core(t, "0:0", false); return c == null ? 0 : c.Dpc + c.Irq; }
    void Refresh2()
    {
        CpuTopology t = CpuTopology.Current; List<string> off = SchedStore.All(); bool on = app == null || app.Cfg.ThreadBoost;
        state.Text = (on ? "" : "ThreadBoost is switched off on the Overview page. ") + Booster.StateText() + (off.Count > 0 ? " Switched off after worse frame times: " + string.Join("; ", off.ToArray()) : ""); reset.Enabled = off.Count > 0;
        CorePressure p = Booster.Pressure; string cost = Booster.CostText(); live.Text = "CPU: " + t.Summary() + (Booster.Active && p != null && p.Samples > 0 ? ". Interrupt load on core 0: " + Irq0(p, t).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "") + (cost.Length > 0 ? ". ThreadBoost itself uses " + cost + "." : ".");
        map.SetItems(Booster.CoreMap);
        if (detail.Hidden) return; List<RowItem> l = new List<RowItem>(); foreach (DiagRow r in Booster.DiagRows()) l.Add(new RowItem(r, r.Name.Length > 0 ? r.Name : "TID " + r.Tid, r.Role, r.Cpu.ToString("0") + "%", r.Confidence + "%", r.Applied.Length > 0 ? r.Original + " to " + r.Applied : r.Core, r.Reason + (r.Moves > 0 ? " (moved " + r.Moves + "x)" : ""))); rows.SetItems(l);
    }
}

// ================================================================= Tune > Compare (benchmarks, regression history)
sealed class ComparePage : ToolPage
{
    readonly TrayApp app; readonly Label live, result, regress; readonly PSeg game; readonly DarkCombo factor; readonly RowList rows; readonly List<Session> all; readonly List<string> games = new List<string>(); readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer(); FlowCard res;

    public ComparePage(TrayApp app)
    {
        this.app = app; all = SessionStore.All();
        FlowCard a = Flow.Card("Compare inside one match"); a.Add(56, PerfUi.Text("The strongest test: while you play, CuteTool switches one thing on and off in random order (8 pairs of 45 seconds) and compares the frame times. Takes about 14 minutes. Play normally and don't change game settings. The result appears here and in the match report."));
        a.Add(40, Shell.Button("Test ThreadBoost", true, delegate { StartLive(0); }), Shell.Button("Test the timer", false, delegate { StartLive(1); }), Shell.Button("Stop", false, delegate { LiveAB.Stop(); Say("Stopped."); })).Add(24, Status); live = PerfUi.Text(""); live.Font = new Font("Consolas", 9f); a.Add(LiveAB.LastText.Length > 0 ? 190 : 24, live);
        FlowCard b = Flow.Card("Compare matches"); foreach (Session s in all) { string g = s.S("game"); if (g.Length > 0 && !games.Contains(g)) games.Add(g); } if (games.Count > 4) games.RemoveRange(4, games.Count - 4);
        List<string> gn = new List<string>(); foreach (string g in games) gn.Add(Short(g)); if (gn.Count == 0) gn.Add("No matches yet"); game = new PSeg(null, gn.ToArray(), 0, 0, 0, 100); factor = new DarkCombo(); foreach (string name in SessionStore.FactorNames) factor.Items.Add(name); factor.SelectedIndex = 0;
        b.Add(46, PerfUi.Text("For settings that need a restart. Play at least 5 matches with each value, with the match report on. Matches differ by themselves, so small differences mean nothing: look at the range, not at the average.")).Add(34, game).Add(34, factor); result = PerfUi.Text(""); result.Font = new Font("Consolas", 9f); b.Add(all.Count > 0 ? 210 : 30, result); res = b;
        game.Changed += delegate { Fill(); }; factor.SelectedIndexChanged += delegate { Fill(); };
        FlowCard c = Flow.Card("History"); regress = PerfUi.Text(""); rows = new RowList(new string[] { "Match", "FPS", "1% low", "0.1% low", "p99 ms", "ThreadBoost", "GPU driver" }, new int[] { 0, 66, 76, 86, 76, 125, 95 }); rows.EmptyText = "Every match with the match report on is listed here."; c.Add(40, regress).Add(300, rows);
        timer.Interval = 2000; timer.Tick += delegate { if (Visible) Live(); }; VisibleChanged += delegate { timer.Enabled = Visible; }; Disposed += delegate { timer.Dispose(); }; Live(); Fill(); Finish();
    }
    static string Short(string g) { return g.StartsWith("Fortnite") ? "Fortnite" : g.StartsWith("Roblox") ? "Roblox" : g.StartsWith("FPSAim") ? "KovaaK's" : g.StartsWith("VALORANT") ? "Valorant" : g; }
    void StartLive(int k) { string e = app == null ? "Not available here." : app.StartCompare(k); Say(e.Length > 0 ? e : "Started. Keep playing, you can close this window."); Live(); }
    void Live() { string t = LiveAB.Running ? LiveAB.Status : LiveAB.LastText.Length > 0 ? LiveAB.LastText : "No comparison is running."; if (live.Text != t) live.Text = t; }
    void Fill()
    {
        string g = games.Count == 0 ? "" : games[Math.Min(game.Selected, games.Count - 1)]; int fi = Math.Max(0, factor.SelectedIndex); string f = SessionStore.Factors[fi]; Dictionary<string, int> n = new Dictionary<string, int>(); List<Session> mine = new List<Session>();
        foreach (Session s in all) if (s.S("game") == g) { mine.Add(s); string v = s.S(f); if (v.Length == 0 || v == "?") continue; int c; n.TryGetValue(v, out c); n[v] = c + 1; }
        List<string> v2 = new List<string>(n.Keys); v2.Sort(delegate(string x, string y) { return n[y].CompareTo(n[x]); });
        result.Text = mine.Count == 0 ? "No matches recorded yet. Turn on Match report on the Overview page and play." : v2.Count == 0 ? "No recorded values for this factor yet. Record new matches." : v2.Count < 2 ? "All recorded values (" + n[v2[0]] + " matches)" + " were the same: " + v2[0] + ".\nChange it, restart if needed, and play at least 5 more matches." : SessionStore.Compare(all, g, f, v2[0], v2[1]);
        regress.Text = Regression.Text(mine); List<RowItem> l = new List<RowItem>(); for (int i = mine.Count - 1; i >= 0 && l.Count < 200; i--) { Session s = mine[i]; l.Add(new RowItem(s, s.S("date"), N(s, "fps", "0"), N(s, "low1", "0"), N(s, "low01", "0"), N(s, "p99", "0.00"), s.S("boost"), Drv(s.S("gpuDriver")))); } rows.SetItems(l);
    }
    static string Drv(string v) { string d = DriverLib.ShortVersion(v); return d.Length > 0 ? d : v; }
    static string N(Session s, string k, string f) { double v = s.N(k); return double.IsNaN(v) ? "-" : v.ToString(f, CultureInfo.InvariantCulture); }
}
// did the last matches get worse than the ones before? Same statistics as every other comparison, and it names what changed.
static class Regression
{
    public static string Text(List<Session> m)
    {
        List<double> now = new List<double>(), before = new List<double>(); int cut = m.Count - 5; if (m.Count < 10) return "Needs 10 matches of one game to notice a change (now " + m.Count + ").";
        for (int i = Math.Max(0, cut - 15); i < m.Count; i++) { double v = m[i].N("p99"); if (double.IsNaN(v)) continue; (i >= cut ? now : before).Add(v); }
        Comparison c = Stats.Welch(before, now, true); bool big = Math.Abs(c.Diff) >= Math.Max(0.2, 0.03 * c.A); string sig = !c.Enough ? "" : c.Lo > 0 && big ? "Worse" : c.Hi < 0 && big ? "Better" : c.Lo > 0 || c.Hi < 0 ? "Too small to matter" : "No clear change"; if (sig.Length == 0) return "Not enough matches with frame data."; List<string> ch = new List<string>();
        for (int i = 0; i < SessionStore.Factors.Length; i++) if (m[m.Count - 1].S(SessionStore.Factors[i]) != m[cut - 1].S(SessionStore.Factors[i])) ch.Add(SessionStore.FactorNames[i] + ": " + m[cut - 1].S(SessionStore.Factors[i]) + " to " + m[m.Count - 1].S(SessionStore.Factors[i]));
        string r = string.Format(CultureInfo.InvariantCulture, "{0}: the slowest 1% of frames in the last 5 matches took {1:+0.00;-0.00} ms compared with the {2} before (95% range {3:+0.00;-0.00} to {4:+0.00;-0.00} ms).", sig, c.Diff, before.Count, c.Lo, c.Hi); return r + (ch.Count > 0 ? " Changed since then: " + string.Join("; ", ch.ToArray()) + "." : "");
    }
}

// ================================================================= Tune > Optimizations, and the same list on the GPU page
class OptPage : ToolPage
{
    protected readonly RowList Rows; readonly Label title, now, expect, facts, cmd; readonly VButton cute, def, restore, check; readonly PSeg filter; readonly string fixedArea; List<OptConflict> conflicts = new List<OptConflict>(); bool busy; protected FlowCard ListCard;
    static readonly string[] Areas = { "", "gpu", "cpu", "memory storage", "input display", "network" };
    public OptPage(string area)
    {
        fixedArea = area; Head();
        ListCard = Flow.Card(area == "gpu" ? "Graphics settings" : "Settings"); if (area.Length == 0) { filter = new PSeg(null, new string[] { "All", "Graphics", "CPU", "Memory and disk", "Input and display", "Network" }, 0, 0, 0, 100); filter.Changed += delegate { Fill(null); }; ListCard.Add(34, filter); }
        Rows = new RowList(new string[] { "Setting", "Now", "Advice", "Evidence" }, new int[] { 0, 120, 175, 180 }); Rows.EmptyText = "The list of settings is missing (optimizations.json)."; Rows.SelectionChanged += delegate { ShowItem(); }; ListCard.Add(area == "gpu" ? 330 : 380, Rows);
        FlowCard d = Flow.Card("Selected setting"); title = new Label(); title.Font = Ui.Semi(11f); title.ForeColor = Theme.Text; title.BackColor = Color.Transparent; now = PerfUi.Text(""); expect = PerfUi.Text(""); facts = PerfUi.Text(""); d.Add(24, title).Add(40, expect).Add(64, now).Add(64, facts);
        cute = Shell.Button("Use CuteOS value", false, delegate { Change(true); }); def = Shell.Button("Use Windows default", false, delegate { Change(false); }); restore = Shell.Button("Restore", false, delegate { Undo(); }); check = Shell.Button("Check installed file", false, delegate { CheckFile(); });
        d.Add(38, cute, def, restore, check).Add(40, Status); Tail(); Fill(null); Finish();
        Run(delegate { List<OptConflict> c = Inventory.Conflicts(); Post(delegate { conflicts = c; ShowConflicts(c); }); });
    }
    protected virtual void Head() { }
    protected virtual void Tail() { }
    protected virtual void ShowConflicts(List<OptConflict> c) { }
    protected void Pick(string id) { for (int i = 0; i < Rows.Items.Count; i++) if (((OptItem)Rows.Items[i].Tag).Id == id) { Rows.SelectedIndex = i; return; } if (filter != null && filter.Selected != 0) { filter.Selected = 0; Pick(id); } }
    void Fill(string keep)
    {
        string a = fixedArea.Length > 0 ? fixedArea : Areas[filter.Selected]; List<RowItem> l = new List<RowItem>(); int sel = 0; foreach (OptItem o in Inventory.All) { if (a.Length > 0 && Array.IndexOf(a.Split(' '), o.Area) < 0) continue; if (o.Id == keep) sel = l.Count; l.Add(new RowItem(o, o.Name, Inventory.Current(o), o.AdviceText, o.Level)); } Rows.SetItems(l); if (l.Count > 0) Rows.SelectedIndex = sel;
    }
    OptItem Sel { get { return Rows.Selected == null ? null : (OptItem)Rows.Selected.Tag; } }
    void ShowItem()
    {
        OptItem o = Sel; if (o == null) return; List<TwLogEntry> h = TweakEngine.ReadLog(); string st = Inventory.Current(o); title.Text = o.Name + ": " + char.ToLowerInvariant(o.AdviceText[0]) + o.AdviceText.Substring(1); expect.Text = "Expected effect: " + o.Effect + ". " + o.Mechanism + ".";
        now.Text = "Now: " + Cut(Inventory.CurrentText(o), 230) + "\nBefore: " + Cut(Inventory.OriginalText(o, h), 230); facts.Text = "Evidence: " + o.Level + ". " + o.Evidence + ".\nFor: " + o.Hardware + ", " + o.Builds + ". Risk: " + (o.Risk == "advanced" ? "high" : o.Risk) + ". Restart: " + o.RestartText.ToLowerInvariant() + ".";
        bool can = o.Experiment && st != "Not on this PC"; cute.Text = o.SetBy == "playbook" ? "Use CuteOS value" : "Turn on"; cute.Enabled = can && st != "CuteOS value" && st != "Set"; def.Enabled = can && st != "Default"; restore.Enabled = Inventory.LastBatch(o, h).Length > 0; check.Enabled = o.File.Length > 0; cute.Invalidate(); if (!o.Experiment) Say(o.Id == "cpu.core0" ? "Change this on the ThreadBoost page." : o.Id.StartsWith("gpu.nova-", StringComparison.Ordinal) ? "Reference only: Nova value " + o.Regs[0].Cute + ". Not applied." : "Security setting: change it in the CuteOS installer options, not here."); else Say("");
    }
    static string Cut(string s, int n) { return s.Length <= n ? s : s.Substring(0, n - 3) + "..."; }
    void Change(bool on)
    {
        OptItem o = Sel; if (o == null || busy || !o.Experiment || Inventory.Current(o) == "Not on this PC") return; if (PerfUi.GameRuns()) { Say("Close the game first, so a change can't disturb the match."); return; } if (on && o.Risk != "low" && MessageBox.Show(FindForm(), o.Name + "\n\n" + o.Effect + ".\n\nEvidence: " + o.Level + ". " + o.Evidence + ".\n\nUse this value? Restore puts the old one back.", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        busy = true; Tweak t = Inventory.AsTweak(o); List<Tweak> one = new List<Tweak>(), none = new List<Tweak>(); one.Add(t); string id = o.Id; TweakEngine.RunAsync(this, on ? one : none, on ? none : ForceOff(o, t), delegate(string r) { busy = false; Fill(id); Say(r + (o.Restart == "reboot" ? " Then play 5 matches and open Compare." : "")); });
    }
    // "default" must also work when the value is neither CuteOS' nor the default: plan against the value that is there now
    static List<Tweak> ForceOff(OptItem o, Tweak t) { foreach (TwReg r in t.Regs) { string k, d; TweakEngine.Read(r.Hive, r.Path, r.Name, out k, out d); if (k == r.Kind && d != r.OffData) r.Data = d; } List<Tweak> l = new List<Tweak>(); l.Add(t); return l; }
    void Undo() { OptItem o = Sel; if (o == null || busy) return; if (PerfUi.GameRuns()) { Say("Close the game first."); return; } string b = Inventory.LastBatch(o, TweakEngine.ReadLog()); if (b.Length == 0) return; busy = true; string id = o.Id; Run(delegate { string r = TweakEngine.Undo(b); Post(delegate { busy = false; Fill(id); Say(r + (o.Restart == "reboot" ? " Restart Windows to finish." : "")); }); }); }
    void CheckFile() { OptItem o = Sel; if (o == null || busy) return; busy = true; Say("Reading " + o.File + "..."); Run(delegate { string r; try { r = Inventory.CheckFile(o); } catch (Exception ex) { r = "Could not read it: " + ex.Message; } Post(delegate { busy = false; Say(r); }); }); }
}
sealed class OptimizationsPage : OptPage
{
    FlowCard card; RowList list; Label why;
    public OptimizationsPage() : base("") { }
    protected override void Head()
    {
        FlowCard i = Flow.Card("What is really changed on this PC"); i.Add(56, PerfUi.Text("Every performance setting CuteOS touches, with its honest evidence. \"Unknown\" means: the setting exists, but nobody has shown what it does for games. Nothing is removed for you. Change one thing, restart, play 5 matches, then look at Compare."));
        i.Add(38, Shell.Button("Save the full list as a file", false, delegate { Run(delegate { string f = Inventory.Export(); Post(delegate { Say("Saved: " + f); }); }); }));
        card = Flow.Card("Settings that work against each other"); list = new RowList(new string[] { "Problem", "Weight" }, new int[] { 0, 110 }); list.EmptyText = "Looking..."; why = PerfUi.Text(""); list.SelectionChanged += delegate { OptConflict c = list.Selected == null ? null : (OptConflict)list.Selected.Tag; if (c == null) return; why.Text = c.Why + "\nWhat to do: " + c.Fix; if (c.OptId.Length > 0 && Rows != null) Pick(c.OptId); }; card.Add(150, list).Add(52, why);
    }
    protected override void ShowConflicts(List<OptConflict> l) { List<RowItem> r = new List<RowItem>(); foreach (OptConflict c in l) r.Add(new RowItem(c, c.Title, c.Serious ? "Fix this" : "Worth a look")); list.EmptyText = "No conflicts found."; list.SetItems(r); why.Text = l.Count == 0 ? "" : "Pick a line to see why it matters and which setting to change."; }
}

// ================================================================= Devices > GPU tuning
sealed class GpuTunePage : OptPage
{
    readonly Action<string> go; Label clock, low;
    public GpuTunePage(Action<string> go) : base("gpu") { this.go = go; }
    protected override void Head()
    {
        FlowCard a = Flow.Card("Low latency: use one method"); low = PerfUi.Text("If the game has NVIDIA Reflex, turn on Reflex there (On or On + Boost). It replaces the driver's Low Latency Mode while the game runs. Use Ultra in the driver only for games without Reflex. Both together don't add up."); a.Add(56, low);
        FlowCard c = Flow.Card("Clock check"); clock = PerfUi.Text("Shows the real clock speed and power state for 5 seconds. Do it on the empty desktop: with constant clocks the memory clock stays high, otherwise it drops."); c.Add(56, clock).Add(38, Shell.Button("Check clocks", true, delegate { CheckClocks(); }), Shell.Button("Interrupt placement", false, delegate { go("devicemap"); }), Shell.Button("Shader cache", false, delegate { Shader(); }));
    }
    void CheckClocks()
    {
        clock.Text = "Measuring..."; Run(delegate { string t = Clocks(); Post(delegate { clock.Text = t; }); });
    }
    public static string Clocks()
    {
        string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"); if (!File.Exists(smi)) return "nvidia-smi is not here: no NVIDIA driver is installed."; double gr = 0, mem = 0, w = 0, util = 0; int n = 0; string ps = "";
        for (int i = 0; i < 5; i++)
        {
            ProcessStartInfo si = new ProcessStartInfo(smi, "--query-gpu=pstate,clocks.gr,clocks.mem,power.draw,utilization.gpu --format=csv,noheader,nounits"); si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; string o; using (Process p = Process.Start(si)) { o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
            string[] f = o.Split('\n')[0].Split(','); double a, b, c, d; if (f.Length < 5 || !D(f[1], out a) || !D(f[2], out b)) continue; D(f[3], out c); D(f[4], out d); ps = f[0].Trim(); gr += a; mem += b; w += c; util += d; n++; Thread.Sleep(1000);
        }
        if (n == 0) return "The driver gave no readings."; string set = SessionStore.DevReg("{4d36e968-e325-11ce-bfc1-08002be10318}", "NVIDIA", "DisableDynamicPstate"); bool high = ps == "P0" || ps == "P1" || ps == "P2" || ps == "P3";
        return string.Format(CultureInfo.InvariantCulture, "Power state {0}, core {1:0} MHz, memory {2:0} MHz, {3:0} W, {4:0}% busy. ", ps, gr / n, mem / n, w / n, util / n) + (util / n > 20 ? "The card is busy, so this says nothing about idle clocks. Close programs and check again." : set == "1" ? (high ? "Constant clocks are set and they work." : "Constant clocks are set, but the card still slows down: this driver ignores the setting, or Windows was not restarted yet.") : high ? "The card stays fast although constant clocks are not set. A high refresh rate, a second screen or an open program can do that." : "The card saves power on the desktop, as NVIDIA intends.");
    }
    static bool D(string s, out double v) { return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v); }
    void Shader()
    {
        clock.Text = "Counting..."; Run(delegate
        {
            long b = 0; int n = 0; string l = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); foreach (string d in new string[] { Path.Combine(l, @"NVIDIA\DXCache"), Path.Combine(l, @"NVIDIA\GLCache"), Path.Combine(l, "D3DSCache"), Path.Combine(l + "Low", @"NVIDIA\PerDriverVersion\DXCache") }) try { if (Directory.Exists(d)) foreach (string f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) { try { b += new FileInfo(f).Length; n++; } catch { } } } catch { }
            Post(delegate { clock.Text = "Shader cache: " + ToolPage.FileLabel(b) + " in " + n + " files. CuteTool never empties it: games would have to build every shader again, and that is exactly what stutters. Delete it only if a game shows broken graphics after a driver change."; });
        });
    }
}

// ================================================================= Devices > Network
sealed class NetworkPage : ToolPage
{
    readonly TrayApp app; readonly RowList rows; readonly Label head, detail, test; readonly PInput host; List<HwNic> nics = new List<HwNic>(); bool busy; readonly Label echoText; static ManualResetEvent echo;
    public NetworkPage(TrayApp app)
    {
        this.app = app; FlowCard a = Flow.Card("Wired adapter"); head = PerfUi.Text("Reading..."); a.Add(56, head).Add(40, Shell.Button("Find the best settings", true, delegate { Best(); }), Shell.Button("Use CuteOS values", false, delegate { Do("", "Restart the adapter and use the CuteOS values", "-Deferred"); }), Shell.Button("Use driver defaults", false, delegate { Do("", "Restart the adapter and use the driver's own defaults", "-Defaults -Deferred"); }), Shell.Button("Undo everything", false, delegate { Do("", "Put back every network value from before CuteOS", "-Undo"); })).Add(40, Status);
        FlowCard b = Flow.Card("What this driver offers"); rows = new RowList(new string[] { "Setting", "Now", "Driver default", "CuteOS" }, new int[] { 0, 120, 130, 130 }); rows.EmptyText = "No wired adapter with settings found."; detail = PerfUi.Text("Only settings from this list are ever changed. Values the driver doesn't offer are not written."); b.Add(340, rows).Add(40, detail);
        rows.SelectionChanged += delegate { if (rows.Selected != null) { NicCap c = (NicCap)rows.Selected.Tag; detail.Text = c.Name + ". Allowed: " + c.Allowed + ". " + Hint(c.Name); } };
        FlowCard t = Flow.Card("Test inside your home network"); t.Add(52, PerfUi.Text("Sends 250 numbered UDP packets per second, like a game, to a second PC in your home. Start the other side there with \"Answer tests on this PC\". Without a second PC only a ping to the router is possible, and routers answer pings slowly and unevenly."));
        host = new PInput(null, "", 0, 0, 100, 36, false); host.Cue = "Other PC: 192.168.1.20"; test = PerfUi.Text(""); echoText = PerfUi.Text(""); t.Add(38, host, Shell.Button("Start the test", true, delegate { Udp(); }), Shell.Button("Answer tests on this PC", false, delegate { Echo(); })).Add(56, test).Add(24, echoText);
        FlowCard r = Flow.Card("Last results"); string rep = Path.Combine(Config.Root, "nic-test.txt"); string txt = ""; try { if (File.Exists(rep)) { string[] l = File.ReadAllLines(rep); List<string> keep = new List<string>(); foreach (string x in l) if (!x.StartsWith("    ") && keep.Count < 16) keep.Add(x); txt = string.Join("\n", keep.ToArray()); } } catch { } Label last = PerfUi.Text(txt.Length > 0 ? txt : "\"Find the best settings\" has not run yet. It takes 10 to 20 minutes and the connection drops a few times."); r.Add(txt.Length > 0 ? 230 : 30, last);
        Load2(); Finish();
    }
    static string Hint(string n)
    {
        if (n.IndexOf("InterruptModeration") >= 0) return "Off: every packet interrupts the CPU at once. On: packets are bundled for a few microseconds. Off costs CPU time at high download speed."; if (n.IndexOf("FlowControl") >= 0) return "Lets the router pause this PC for a moment when a buffer is full."; if (n.IndexOf("Buffers") >= 0) return "Bigger buffers don't add delay by themselves; too small ones lose packets."; if (n.IndexOf("Lso") >= 0) return "The adapter cuts large TCP sends. Games over UDP don't use it."; if (n.IndexOf("EEE") >= 0 || n.IndexOf("Green") >= 0 || n.IndexOf("PowerSaving") >= 0) return "Power saving on the cable. Waking up takes a few microseconds."; if (n.IndexOf("Checksum") >= 0) return "The adapter checks packets instead of the CPU. Leave it on."; return "";
    }
    void Load2()
    {
        Run(delegate
        {
            List<HwNic> l = HwNet.Read(); List<NicCap> caps = l.Count > 0 ? NicCaps.Read(l[0].Key) : new List<NicCap>(); Dictionary<string, string> tested = Tested(); Post(delegate
            {
                nics = l; if (l.Count == 0) { head.Text = "No wired network adapter found."; return; } HwNic n = l[0]; bool rss = caps.Exists(delegate(NicCap c) { return c.Name == "*RSS" || c.Name == "*NumRssQueues"; });
                head.Text = n.Desc + ", driver " + n.Driver + ". " + (n.Up ? "Linked at " + (n.LinkMbps >= 1000 ? (n.LinkMbps / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " Gbit/s" : n.LinkMbps + " Mbit/s") : "No cable or no link") + ", discarded " + n.RxDisc + ", errors " + (n.RxErr + n.TxErr) + ".\n" + (rss ? "The driver can spread its work over several cores (RSS)." : "This driver has no RSS: all receive work runs on one core, so ThreadBoost keeps game threads away from that core when it gets busy.");
                List<RowItem> r = new List<RowItem>(); foreach (NicCap c in caps) { string want = null, t; foreach (string kv in HwNet.Cute) if (kv.StartsWith(c.Name + "=")) want = c.Fit(kv.Substring(c.Name.Length + 1)); if (tested.TryGetValue(c.Name, out t)) want = c.Fit(t); r.Add(new RowItem(c, c.Desc, c.Word(c.Now), c.Word(c.Default), want == null ? "left alone" : c.Word(want) + (tested.ContainsKey(c.Name) ? " (tested)" : ""))); } rows.SetItems(r);
            });
        });
    }
    static Dictionary<string, string> Tested() { Dictionary<string, string> o = new Dictionary<string, string>(); try { string f = Path.Combine(Config.Root, "nic-test.json"); if (File.Exists(f)) { Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(f)), v = d["values"] as Dictionary<string, object>; if (v != null) foreach (KeyValuePair<string, object> k in v) o[k.Key] = Convert.ToString(k.Value); } } catch { } return o; }
    void Best() { if (app == null) return; if (SystemInformation.TerminalServerSession) { Say("Not in a remote session: the connection would drop."); return; } if (MessageBox.Show(FindForm(), "The test restarts the network adapter many times and takes 10 to 20 minutes. The connection drops for a few seconds each time.\n\nIf the connection does not come back, the settings from before are put back by themselves. Start now?", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Say(app.NetTest() ? "Running. You get a message when it is done." : "It could not start: close games first."); }
    void Do(string unused, string what, string args)
    {
        if (busy) return; if (PerfUi.GameRuns()) { Say("Close the game first: the connection drops for a few seconds."); return; } if (MessageBox.Show(FindForm(), what + "?\n\nThe connection drops for a few seconds." + (SystemInformation.TerminalServerSession ? "\n\nYou are connected by Remote Desktop: you may lose the session." : ""), "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        busy = true; Say("Working..."); string a = args + (SystemInformation.TerminalServerSession ? " -Confirmed" : ""); Run(delegate { string r = PerfUi.Script("CuteOS-Network.ps1", a, 240); Post(delegate { busy = false; Say(r.Length > 0 ? r : args == "-Undo" ? "Done. Restart Windows to finish." : "Done."); Load2(); }); });
    }
    void Udp()
    {
        if (busy) return; string h = host.Box.Text.Trim(); busy = true; test.Text = "Testing for 12 seconds..."; Run(delegate { UdpResult r = NetProbe.Run(h, NetProbe.Port, 3000, 250); Post(delegate { busy = false; test.Text = r.Error.Length > 0 ? "No result: " + r.Error + "." : string.Format(CultureInfo.InvariantCulture, "{0} packets: middle {1:0.000} ms, slowest 1% above {2:0.000} ms, longest {3:0.00} ms, jitter {4:0.000} ms, lost {5} ({6:0.00}%), out of order {7}. Time there and back through both PCs and the switch.", r.Sent, r.MedianMs, r.P99Ms, r.MaxMs, r.JitterMs, r.Lost, r.LossPct, r.Reordered); }); });
    }
    void Echo()
    {
        if (echo != null) { echo.Set(); echo = null; echoText.Text = "Stopped answering."; return; }
        string ip = ""; try { foreach (System.Net.NetworkInformation.NetworkInterface n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) if (n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0) foreach (System.Net.NetworkInformation.UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses) if (NetProbe.Private(u.Address) && ip.Length == 0) ip = u.Address.ToString(); } catch { }
        ManualResetEvent stop = new ManualResetEvent(false); echo = stop; echoText.Text = "Answering. Enter " + ip + " on the other PC. Click again to stop. It also stops when CuteTool closes."; Run(delegate { try { NetProbe.Echo(NetProbe.Port, stop); } catch (Exception ex) { echo = null; Post(delegate { echoText.Text = "Could not start: " + ex.Message; }); } });
    }
}

// ================================================================= Devices > Driver manager
sealed class DriverPage : ToolPage
{
    readonly Label now, kept; readonly RowList needs, hist; bool busy;
    public DriverPage(TrayApp app)
    {
        FlowCard a = Flow.Card("NVIDIA driver"); now = PerfUi.Text("Reading..."); kept = PerfUi.Text(""); a.Add(56, now).Add(24, kept).Add(40, Shell.Button("Install or change the driver", true, delegate { if (app != null) app.Action("driver"); }), Shell.Button("Measure it now", false, delegate { Measure(true); })).Add(24, Status);
        FlowCard b = Flow.Card("Which parts this PC needs"); needs = new RowList(new string[] { "Part", "Needed", "Why" }, new int[] { 270, 100, 0 }); needs.EmptyText = "Reading..."; b.Add(235, needs).Add(40, PerfUi.Text("The display driver alone is enough for games. The Gaming choice in the installer adds the Control Panel and what is marked Yes here. Everything else can be added later without changing the driver version."));
        FlowCard c = Flow.Card("Compare driver versions"); hist = new RowList(new string[] { "When", "Event", "Driver", "Disk", "Services", "Memory", "CPU/min" }, new int[] { 130, 0, 70, 75, 75, 75, 75 }); hist.EmptyText = "Filled by every install, and by \"Measure it now\"."; c.Add(220, hist).Add(56, PerfUi.Text("This shows what a driver costs in the background. A newer, older or smaller driver is not better by itself: for the frame times of each version, open Compare and choose GPU driver (5 matches each)."));
        LoadHistory(); Measure(false); Run(delegate { List<DriverNeed> l = DriverLib.Needs(); Post(delegate { List<RowItem> r = new List<RowItem>(); foreach (DriverNeed n in l) r.Add(new RowItem(n, n.Title, n.Needed ? "Yes" : n.Known ? "No" : "Unlikely", n.Reason)); needs.SetItems(r); }); }); Finish();
    }
    static string Hist { get { return Path.Combine(Config.Root, "driver-history.jsonl"); } }
    static string Cell(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "-"; }
    void LoadHistory()
    {
        List<RowItem> r = new List<RowItem>(); try { if (File.Exists(Hist)) { string[] l = File.ReadAllLines(Hist); for (int i = l.Length - 1; i >= 0 && r.Count < 50; i--) { try { Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(l[i]); System.Collections.IList sv = d.ContainsKey("Services") ? d["Services"] as System.Collections.IList : null; string w = Cell(d, "Date").Replace('T', ' '); r.Add(new RowItem(d, w.Length > 16 ? w.Substring(0, 16) : w, Cell(d, "Event"), Cell(d, "Version"), Cell(d, "StoreMb") + " MB", sv == null ? "-" : sv.Count.ToString(), Cell(d, "WorkingSetMb") + " MB", Cell(d, "CpuMsPerMinute") + " ms")); } catch { } } } } catch { }
        hist.SetItems(r); string p = Path.Combine(Config.Root, @"Drivers\previous"); kept.Text = "No previous driver is kept yet. One is kept each time you install here."; try { if (Directory.Exists(p)) foreach (string d in Directory.GetDirectories(p)) if (File.Exists(Path.Combine(d, "ok.txt"))) kept.Text = "Driver " + Path.GetFileName(d) + " is kept as its signed package. Go back in the installer works without internet."; } catch { }
    }
    void Measure(bool save)
    {
        if (busy) return; busy = true; if (save) Say("Measuring for 10 seconds..."); Run(delegate
        {
            DriverFootprint f = DriverLib.Footprint(save ? 10 : 0); if (save && f.Version.Length > 0) { Dictionary<string, object> d = new Dictionary<string, object>(); d["Event"] = "measured"; d["Date"] = f.When; d["Version"] = f.Version; d["StoreMb"] = Math.Round(f.StoreMb); d["Files"] = f.Files; d["Services"] = f.ServiceNames; d["Processes"] = f.ProcessNames; d["WorkingSetMb"] = Math.Round(f.WorkingSetMb); d["CpuMsPerMinute"] = Math.Round(f.CpuMsPerMinute); d["KernelModules"] = f.ModuleNames; File.AppendAllText(Hist, new JavaScriptSerializer().Serialize(d) + "\n", new UTF8Encoding(false)); }
            Post(delegate { busy = false; now.Text = f.Version.Length == 0 ? "No NVIDIA driver is installed." : "Driver " + f.Version + ": " + f.StoreMb.ToString("0") + " MB in " + f.Files + " files, " + f.Services + " services, " + f.Processes + " programs using " + f.WorkingSetMb.ToString("0") + " MB, " + f.KernelModules + " kernel modules (" + string.Join(", ", f.ModuleNames.ToArray()) + ")."; if (save) { Say(f.Version.Length == 0 ? "" : "Saved."); LoadHistory(); } });
        });
    }
}

// ================================================================= Devices > Device map
sealed class DeviceMapPage : ToolPage
{
    readonly RowList rows; readonly Label detail, sum; readonly Action<string> go; bool busy;
    public DeviceMapPage(Action<string> go)
    {
        this.go = go; FlowCard a = Flow.Card("Devices and their interrupts"); sum = PerfUi.Text("Reading devices..."); rows = new RowList(new string[] { "Device", "Type", "Interrupts", "Goes to", "Connected to" }, new int[] { 0, 110, 150, 110, 190 }); rows.EmptyText = "Reading devices..."; detail = PerfUi.Text(""); a.Add(56, sum).Add(400, rows).Add(56, detail);
        a.Add(40, Shell.Button("Change placement", true, delegate { go("interrupts"); }), Shell.Button("Restore all", false, delegate { RestoreAll(); }), Shell.Button("Read again", false, delegate { Load2(); })).Add(24, Status);
        rows.SelectionChanged += delegate { DevNode d = rows.Selected == null ? null : (DevNode)rows.Selected.Tag; if (d == null) return; detail.Text = d.Name + ". Driver: " + (d.Driver.Length > 0 ? d.Driver : "none") + ". " + (d.Pci ? "The device supports " + Support(d) + (d.Limit > 0 ? ", limited to " + d.Limit + " by a setting" : "") + ". " : "It has no interrupts of its own: its controller does the work. ") + (d.ParentName.Length > 0 ? "Depends on: " + d.ParentName + "." : ""); };
        Load2(); Finish();
    }
    static string Support(DevNode d) { if (d.MsiSupport < 0) return "an unknown kind of interrupt"; List<string> l = new List<string>(); if ((d.MsiSupport & 1) != 0) l.Add("line-based"); if ((d.MsiSupport & 2) != 0) l.Add("MSI"); if ((d.MsiSupport & 4) != 0) l.Add("MSI-X"); return (l.Count == 0 ? "no interrupts" : string.Join(", ", l.ToArray())) + (d.MaxMessages > 0 ? " with up to " + d.MaxMessages + (d.MaxMessages == 1 ? " message" : " messages") : ""); }
    void Load2()
    {
        if (busy) return; busy = true; Run(delegate
        {
            List<DevNode> l = DeviceMap.Read(); Dictionary<string, int> pins = IrqPins.Read(CpuTopology.Current, null); Post(delegate
            {
                busy = false; List<RowItem> r = new List<RowItem>(); int line = 0, fix = 0; Dictionary<string, List<string>> usb = new Dictionary<string, List<string>>(); foreach (DevNode d in l) { r.Add(new RowItem(d, d.Name, d.Kind, d.InterruptText, d.PlaceText, d.ParentName)); if (d.Pci && d.IrqLine > 0 && d.IrqMsi == 0) line++; if (d.Policy == 4) fix++; if (d.Kind == "Mouse" && d.Parent.Length > 0) { if (!usb.ContainsKey(d.Parent)) usb[d.Parent] = new List<string>(); usb[d.Parent].Add(d.ParentName); } } rows.EmptyText = "No devices found."; rows.SetItems(r);
                string mouse = ""; foreach (KeyValuePair<string, List<string>> k in usb) { int others = 0; foreach (DevNode d in l) if (!d.Pci && d.Kind != "Mouse" && d.Kind != "Keyboard" && d.Parent == k.Key) others++; mouse = "Your mouse is on " + k.Value[0] + (others > 0 ? " together with " + others + " other device" + (others == 1 ? "" : "s") + ". For an 8000 Hz mouse a controller of its own is better." : "."); break; }
                int most = 0; foreach (int v in pins.Values) most = Math.Max(most, v); sum.Text = l.Count + " devices, " + fix + " fixed to a core" + (most >= 3 ? ". " + most + " of them share one core: spread them out" : "") + (line > 0 ? ". " + line + " use the older line-based interrupts" : "") + ". " + mouse + "\nStorage, USB controllers and network adapters are never switched off here. This page only changes where interrupts go, after you choose it.";
            });
        });
    }
    void RestoreAll()
    {
        if (busy) return; if (MessageBox.Show(FindForm(), "Put the interrupt settings of every device back to what they were before CuteTool changed them?\n\nNeeds a restart. Settings made by the CuteOS install stay.", "CuteTool", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        busy = true; Run(delegate { string m; try { int n = SystemTools.RestoreAllInterrupts(); m = n == 0 ? "CuteTool has not changed any device here." : n + (n == 1 ? " device" : " devices") + " put back. Restart Windows to finish."; } catch (Exception ex) { m = "Not done: " + ex.Message; } Post(delegate { busy = false; Say(m); Load2(); }); });
    }
}

// ================================================================= CPU > Performance lab
// Changes are intentionally not part of Repair or the automatic gaming baseline.
// One persisted trial at a time: its previous DWORD (or absence) is journaled before any write.
static class KernelTrial
{
    const string M = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    const string K = @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
    const string G = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    public sealed class Setting
    {
        public readonly string Id, Label, Path, Name, Note;
        public readonly string[] Values;
        public Setting(string id, string label, string path, string name, string note, params string[] values)
        { Id=id; Label=label; Path=path; Name=name; Note=note; Values=values; }
        public override string ToString() { return Label; }
    }
    public static readonly Setting[] Settings = {
        new Setting("mmcssResponse", "MMCSS responsiveness", M, "SystemResponsiveness", "CPU bandwidth reserved for lower-priority work. Compare 10 and 20; no universally fastest value.", "10", "20", "default"),
        new Setting("mmcssLazy", "MMCSS lazy mode", M, "NoLazyMode", "Undocumented on current builds. Test rather than assuming a latency gain.", "0", "1", "default"),
        new Setting("mmcssIdle", "MMCSS idle detection", M, "IdleDetectionCycles", "Undocumented; the effect may change between builds.", "1", "31", "default"),
        new Setting("readyQueue", "Shared ready queue", K, "MaximumSharedReadyQueueSize", "Undocumented scheduler override. Compare the installed value with no override.", "1", "default"),
        new Setting("globalTimer", "Global timer requests", K, "GlobalTimerResolutionRequests", "Experimental override; removing it may change timer behaviour in games.", "1", "default"),
        new Setting("hags", "GPU hardware scheduling (HAGS)", G, "HwSchMode", "Requires a supported GPU and driver. Results vary by game.", "1", "2", "default"),
        new Setting("preemption", "GPU preemption", G + @"\Scheduler", "EnablePreemption", "Undocumented driver / scheduler override. Prefer the normal default unless testing.", "default", "0"),
        new Setting("quantum", "Foreground CPU quantum", @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", "CuteOS keeps 0x2A (42). Test 0x1A (26) only as an alternative.", "42", "26")
    };
    public sealed class Journal { public string Id, Old, Target, Build; }
    static string JournalPath { get { return Path.Combine(Config.Root, "performance-trial.json"); } }
    static readonly object Gate = new object();
    public static bool Valid(Setting s, string target) { return s != null && Array.IndexOf(s.Values, target) >= 0; }
    public static Setting Find(string id) { foreach (Setting s in Settings) if (s.Id == id) return s; return null; }
    public static string Build()
    {
        using (Microsoft.Win32.RegistryKey b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
        using (Microsoft.Win32.RegistryKey k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            return k == null ? "" : Convert.ToString(k.GetValue("CurrentBuild"));
    }
    public static bool Supported(string build) { return build == "22631" || build == "26100" || build == "26200"; }
    // Never treat a registry access failure or an unexpected type as a missing value.
    public static string Read(Setting s)
    {
        using (Microsoft.Win32.RegistryKey b = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
        using (Microsoft.Win32.RegistryKey k = b.OpenSubKey(s.Path))
        {
            if (k == null) return "default";
            object v = k.GetValue(s.Name, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (v == null) return "default";
            if (k.GetValueKind(s.Name) != Microsoft.Win32.RegistryValueKind.DWord) throw new InvalidOperationException("Unexpected registry type: " + s.Name);
            return ((int)v).ToString(CultureInfo.InvariantCulture);
        }
    }
    static bool IsDwordOrAbsent(string v) { int n; return v == "default" || int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); }
    public static bool CanRestore(Journal j, string current)
    { return j != null && Valid(Find(j.Id), j.Target) && IsDwordOrAbsent(j.Old) && (current == j.Target || current == j.Old); }
    public static Journal Pending()
    {
        if (!File.Exists(JournalPath)) return null;
        Journal j = new JavaScriptSerializer().Deserialize<Journal>(File.ReadAllText(JournalPath));
        if (j == null || !Valid(Find(j.Id), j.Target) || !IsDwordOrAbsent(j.Old)) throw new InvalidDataException("Invalid performance trial journal; retain it for recovery.");
        return j;
    }
    static void Save(Journal j)
    {
        Directory.CreateDirectory(Config.Root); string tmp = JournalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(j));
            using (FileStream f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { f.Write(data, 0, data.Length); f.Flush(true); }
            File.Move(tmp, JournalPath);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    static void Write(Setting s, string old, string target, string action)
    {
        if (Read(s) != old) throw new InvalidOperationException("The setting changed outside CuteTool. Nothing written.");
        if (old == target) return;
        TwReg r = new TwReg { Hive="HKLM", Path=s.Path, Name=s.Name, Kind="dword", Data=target };
        Tweak t = new Tweak { Id="lab."+s.Id, Name=s.Label, Restart="reboot" };
        TwChange c = new TwChange { T=t, R=r, Action=action, OldKind=old=="default"?"none":"dword", OldData=old=="default"?"":old, NewKind=target=="default"?"none":"dword", NewData=target=="default"?"":target };
        int count; string error = TweakEngine.Write(new List<TwChange>{c}, "", TweakEngine.NewBatch(), out count);
        if (count != 1 || Read(s) != target) throw new InvalidOperationException("Write not verified: " + error);
        Log.W("performance lab: "+s.Name+" "+old+" -> "+target+" ("+action+")");
    }
    public static string Start(Setting s, string target)
    {
        lock (Gate)
        {
            if (Pending()!=null) throw new InvalidOperationException("Restore the existing trial first.");
            string build=Build(); if (!Supported(build)) throw new InvalidOperationException("This Windows build has not been included in the trial allowlist.");
            if (!Valid(s,target)) throw new InvalidOperationException("Invalid trial value.");
            string old=Read(s); if (old==target) return "Already set; no trial started.";
            Save(new Journal {Id=s.Id, Old=old, Target=target, Build=build});
            Write(s,old,target,"on");
            return "Applied and verified. Restart Windows, repeat the same workload, then compare.";
        }
    }
    public static string Restore()
    {
        lock (Gate)
        {
            Journal j=Pending(); if(j==null) return "No pending trial.";
            if(j.Build!=Build()) throw new InvalidOperationException("Windows build changed; review the saved journal before restoring.");
            Setting s=Find(j.Id); string current=Read(s);
            if(!CanRestore(j,current)) throw new InvalidOperationException("Value changed outside this trial. The journal was preserved; no external setting overwritten.");
            Write(s,current,j.Old,"restore");
            if(Read(s)!=j.Old) throw new InvalidOperationException("Restore not verified.");
            File.Delete(JournalPath);
            return "Original value restored and verified. Restart Windows.";
        }
    }
}
sealed class PerformanceLabPage : ToolPage
{
    readonly DarkCombo setting=new DarkCombo(), value=new DarkCombo();
    readonly Label current, detail, pending, irqNote;
    readonly VButton apply, restore, sample;
    readonly RowList irqRows;
    bool busy;
    public PerformanceLabPage(Action<string> go)
    {
        FlowCard trial=Flow.Card("Kernel trials");
        trial.Add(52,PerfUi.Text("Compare one change at a time. Nothing is applied automatically. Record the same game and scene with Match report before and after each restart."));
        foreach(KernelTrial.Setting s in KernelTrial.Settings) setting.Items.Add(s);
        current=PerfUi.Text(""); detail=PerfUi.Text(""); pending=PerfUi.Text("");
        apply=Shell.Button("APPLY",true,delegate { Change(false); }); restore=Shell.Button("Restore original",false,delegate { Change(true); });
        trial.Add(36,setting,value).Add(36,current).Add(52,detail).Add(35,apply,restore).Add(60,pending).Add(38,Shell.Button("Compare matches",false,delegate { go("compare"); })).Add(46,Status);
        setting.SelectedIndexChanged+=delegate { Populate(); }; value.SelectedIndexChanged+=delegate { Buttons(); };
        FlowCard irq=Flow.Card("Interrupt workload");
        irqNote=PerfUi.Text("Sample a repeatable workload for 12 seconds. Compare the measured DPC / ISR load per logical CPU before changing device affinity. This does not identify which device raised an interrupt or set any affinity.");
        sample=Shell.Button("SAMPLE",false,delegate { Measure(); });
        irqRows=new RowList(new string[]{"CPU","Core","Busy %","DPC %","ISR %"},new int[]{75,80,85,85,0});
        irqRows.EmptyText="No sample yet.";
        irq.Add(64,irqNote).Add(36,sample,Shell.Button("Device affinity",false,delegate { go("interrupts"); }),Shell.Button("ISR / DPC test",false,delegate { go("latency"); })).Add(300,irqRows);
        setting.SelectedIndex=0;
        Finish();
    }
    void Populate()
    {
        KernelTrial.Setting s=setting.SelectedItem as KernelTrial.Setting; if(s==null)return;
        value.Items.Clear(); value.SelectedIndex=-1; foreach(string v in s.Values)value.Items.Add(v);
        string now=""; try{now=KernelTrial.Read(s);current.Text="Registry value: "+now+"   |   Windows build "+KernelTrial.Build();}catch(Exception e){current.Text="ERROR: "+e.Message;}
        int n=Array.IndexOf(s.Values,now); value.SelectedIndex=n<0?0:n; detail.Text=s.Note; Buttons();
    }
    void Buttons()
    {
        if(apply==null)return;
        try
        {
            KernelTrial.Journal j=KernelTrial.Pending();
            pending.Text=j==null?"No active trial.":"Pending: "+j.Id+" ("+j.Old+" -> "+j.Target+"). Restore remains available after restarting CuteTool.";
            apply.Enabled=!busy && j==null && KernelTrial.Supported(KernelTrial.Build()) && value.SelectedIndex>=0;
            restore.Enabled=!busy && j!=null;
        }catch(Exception e){pending.Text="ERROR: "+e.Message;apply.Enabled=false;restore.Enabled=false;}
    }
    void Change(bool undo)
    {
        if(busy)return;
        if(PerfUi.GameRuns()){Say("Close the game before changing a reboot-dependent setting.");return;}
        KernelTrial.Setting s=setting.SelectedItem as KernelTrial.Setting; string v=Convert.ToString(value.SelectedItem);
        if(MessageBox.Show(FindForm(),undo?"Restore the recorded original value?":"Apply "+s.Label+" = "+v+"? A reboot is needed. This is a trial, not a proven optimization.","CuteTool",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        busy=true;Buttons();Say("Working...");
        Run(delegate {
            string msg;try{msg=undo?KernelTrial.Restore():KernelTrial.Start(s,v);}catch(Exception e){msg="ERROR: "+e.Message;Log.W("performance lab: "+msg);}
            Post(delegate {busy=false;Populate();Say(msg);});
        });
    }
    void Measure()
    {
        sample.Enabled=false; irqNote.Text="Sampling for 12 seconds...";
        Run(delegate {
            List<RowItem> rows=new List<RowItem>(); string msg;
            try {
                CpuTopology t=CpuTopology.Current; if(!t.Trusted)throw new InvalidOperationException("CPU topology is not trusted.");
                CorePressure p=new CorePressure();p.Sample(t);
                for(int i=0;i<12;i++){Thread.Sleep(1000);if(!p.Sample(t))throw new InvalidOperationException("Sampling failed: "+p.Error);}
                if(p.Avg.Count!=t.Lps.Count)throw new InvalidOperationException("Incomplete CPU counters.");
                List<CpuLp> lps=new List<CpuLp>(t.Lps);
                lps.Sort(delegate(CpuLp x,CpuLp y){return (p.Avg[y.Flat].Dpc+p.Avg[y.Flat].Irq).CompareTo(p.Avg[x.Flat].Dpc+p.Avg[x.Flat].Irq);});
                foreach(CpuLp l in lps){CoreLoad c=p.Avg[l.Flat];rows.Add(new RowItem(l,"G"+l.Group+"/LP"+l.Number,(t.Hybrid?(l.Eff==t.MaxEff?"P":"E"):"Core")+" "+l.Core,c.Busy.ToString("0.00"),c.Dpc.ToString("0.00"),c.Irq.ToString("0.00")));}
                msg="12 samples complete; sorted by DPC + ISR. These percentages are CPU time, not latency or device attribution.";
            }catch(Exception e){msg="ERROR: "+e.Message;}
            Log.W("interrupt workload: "+msg);
            Post(delegate {irqRows.SetItems(rows);irqNote.Text=msg;sample.Enabled=true;});
        });
    }
}
