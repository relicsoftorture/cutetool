// PUPPYTOOL-Rpc.cs - Discord Rich Presence extras (C# 5): away status, rotating lines, profiles, conflict helper.
// Presence only talks to the Discord client's local pipe; nothing here reads or touches a game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class RpcProfiles
{
    static string FilePath { get { return Path.Combine(Config.Root, "discord-rpc-profiles.json"); } }
    static readonly string[] Fields = new string[] { "details", "state", "gameDetails", "gameState", "largeImage", "largeText", "smallImage", "smallText", "type", "timer", "b1Label", "b1Url", "b2Label", "b2Url", "rotate", "rotateSeconds", "hideInGame" };
    static Dictionary<string, Dictionary<string, object>> Read()
    {
        try { if (File.Exists(FilePath)) return new JavaScriptSerializer().Deserialize<Dictionary<string, Dictionary<string, object>>>(File.ReadAllText(FilePath)); } catch { }
        Dictionary<string, Dictionary<string, object>> d = new Dictionary<string, Dictionary<string, object>>();
        d["Gaming"] = P("Ready to play", "{plan}", "Playing {game}", "{playtime} in • {plan}", 0, 2, "");
        d["Coding"] = P("Coding", "{spotify}", "Playing {game}", "{playtime} in", 0, 1, "");
        d["Chill"] = P("Chilling", "{spotify}", "Playing {game}", "{playtime} in", 2, 1, "");
        return d;
    }
    static Dictionary<string, object> P(string det, string st, string gd, string gs, int type, int timer, string rot)
    {
        Dictionary<string, object> p = new Dictionary<string, object>(); p["details"] = det; p["state"] = st; p["gameDetails"] = gd; p["gameState"] = gs; p["type"] = type; p["timer"] = timer; p["rotate"] = rot; return p;
    }
    static void Write(Dictionary<string, Dictionary<string, object>> d) { try { Directory.CreateDirectory(Config.Root); File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d)); } catch { } }
    public static List<string> Names() { return new List<string>(Read().Keys); }
    public static void Save(RpcSettings r, string name)
    {
        Dictionary<string, Dictionary<string, object>> all = Read(); Dictionary<string, object> p = new Dictionary<string, object>();
        p["details"] = r.Details; p["state"] = r.State; p["gameDetails"] = r.GameDetails; p["gameState"] = r.GameState; p["largeImage"] = r.LargeImage; p["largeText"] = r.LargeText; p["smallImage"] = r.SmallImage; p["smallText"] = r.SmallText;
        p["type"] = r.Type; p["timer"] = r.Timer; p["b1Label"] = r.B1Label; p["b1Url"] = r.B1Url; p["b2Label"] = r.B2Label; p["b2Url"] = r.B2Url; p["rotate"] = r.Rotate; p["rotateSeconds"] = r.RotateSeconds; p["hideInGame"] = r.HideInGame;
        all[name] = p; Write(all);
    }
    public static void Delete(string name) { Dictionary<string, Dictionary<string, object>> all = Read(); if (all.Remove(name)) Write(all); }
    static string S(Dictionary<string, object> p, string k, string def) { return p.ContainsKey(k) && p[k] != null ? p[k].ToString() : def; }
    static int I(Dictionary<string, object> p, string k, int def) { try { return p.ContainsKey(k) && p[k] != null ? Convert.ToInt32(p[k]) : def; } catch { return def; } }
    // the Discord application id, image keys left as they are unless the profile names its own
    public static void Apply(RpcSettings r, string name)
    {
        Dictionary<string, Dictionary<string, object>> all = Read(); Dictionary<string, object> p; if (!all.TryGetValue(name, out p)) return;
        r.Details = S(p, "details", r.Details); r.State = S(p, "state", r.State); r.GameDetails = S(p, "gameDetails", r.GameDetails); r.GameState = S(p, "gameState", r.GameState);
        r.LargeImage = S(p, "largeImage", r.LargeImage); r.LargeText = S(p, "largeText", r.LargeText); r.SmallImage = S(p, "smallImage", r.SmallImage); r.SmallText = S(p, "smallText", r.SmallText);
        r.Type = I(p, "type", r.Type); r.Timer = I(p, "timer", r.Timer); r.B1Label = S(p, "b1Label", r.B1Label); r.B1Url = S(p, "b1Url", r.B1Url); r.B2Label = S(p, "b2Label", r.B2Label); r.B2Url = S(p, "b2Url", r.B2Url);
        r.Rotate = S(p, "rotate", ""); r.RotateSeconds = Math.Max(30, I(p, "rotateSeconds", 30)); r.HideInGame = S(p, "hideInGame", "False") == "True"; r.Profile = name;
    }
}

class RpcExtrasPage : ToolPage
{
    readonly TrayApp app; readonly RpcSettings fallback = RpcSettings.Load(); RpcSettings Cur { get { return app != null ? app.Rpc : fallback; } } void Save() { if (app != null) app.SaveRpc(); else Cur.Save(); }
    readonly PSeg afk, rotSec; readonly PInput afkD, afkS, rotate, profName; readonly RowList profiles; bool loading;
    static readonly int[] Afk = new int[] { 0, 5, 10, 20 }; static readonly int[] Rot = new int[] { 30, 60, 300 };
    public RpcExtrasPage(TrayApp a)
    {
        app = a; RpcSettings r = Cur; loading = true;
        FlowCard af = Flow.Card("Away status");
        afk = new PSeg(null, new string[] { "Off", "After 5 min", "After 10 min", "After 20 min" }, Math.Max(0, Array.IndexOf(Afk, r.AfkMinutes)), 0, 0, 100); afk.Changed += delegate { if (!loading) { Cur.AfkMinutes = Afk[afk.Selected]; Save(); } };
        af.Add(38, afk);
        afkD = new PInput(null, r.AfkDetails, 0, 0, 100, 38, false); afkD.Cue = "Details while away"; afkS = new PInput(null, r.AfkState, 0, 0, 100, 38, false); afkS.Cue = "State while away";
        afkD.Box.Leave += delegate { Cur.AfkDetails = afkD.Text.Trim(); Save(); }; afkS.Box.Leave += delegate { Cur.AfkState = afkS.Text.Trim(); Save(); };
        af.Add(44, afkD, afkS);
        af.Add(30, LookUi.Note("After no keyboard or mouse input for that long, the presence switches to the away lines and the timer stops. It comes back at your next input. Not used while a game is running."));

        FlowCard ro = Flow.Card("Rotating lines");
        rotate = new PInput(null, r.Rotate.Replace("\r", "").Replace("\n", "\r\n"), 0, 0, 100, 120, true); rotate.Cue = "One line each:  details | state";
        rotate.Box.Leave += delegate { Cur.Rotate = rotate.Text; Save(); };
        ro.Add(120, rotate);
        rotSec = new PSeg(null, new string[] { "Every 30 s", "Every minute", "Every 5 minutes" }, Math.Max(0, Array.IndexOf(Rot, r.RotateSeconds)), 0, 0, 100); rotSec.Changed += delegate { if (!loading) { Cur.RotateSeconds = Rot[rotSec.Selected]; Save(); } };
        ro.Add(38, rotSec);
        ro.Add(30, LookUi.Note("Lines cycle in order. Leave the box empty to turn this off. 30 seconds is the fastest, which stays within Discord's update limit."));

        FlowCard pr = Flow.Card("Profiles");
        profiles = new RowList(new string[] { "Profile" }, new int[] { 0 }); profiles.EmptyText = "No profiles."; pr.Add(130, profiles);
        pr.Add(46, Shell.Button("Switch to the selected", true, delegate { RowItem it = profiles.Selected; if (it == null) { Say("Select a profile first."); return; } RpcProfiles.Apply(Cur, (string)it.Tag); Save(); Say("Presence profile: " + (string)it.Tag + "."); Load(); }), Shell.Button("Delete the selected", false, delegate { RowItem it = profiles.Selected; if (it != null) { RpcProfiles.Delete((string)it.Tag); FillProfiles(); } }));
        profName = new PInput(null, "", 0, 0, 100, 38, false); profName.Cue = "Name for the current presence";
        pr.Add(44, profName, Shell.Button("Save current as a profile", false, delegate { string n = profName.Text.Trim(); if (n.Length == 0) { Say("Type a name first."); return; } RpcProfiles.Save(Cur, n); Cur.Profile = n; Save(); FillProfiles(); Say("Saved profile " + n + "."); }));
        pr.Add(30, LookUi.Note("A profile keeps the text, timer, buttons and rotating lines. Switch profiles from the tray menu too. Your Discord application id and token stay as they are."));

        FlowCard ph = Flow.Card("Placeholders");
        ph.Add(60, LookUi.Note("{game}  {plan}  {version}  {song}  {artist}  {spotify}  {playtime}  {time}  {lastfps}\r\nA line that uses {song}, {artist} or {spotify} is left out while nothing is playing. {playtime} is the time in the current game, or since CuteTool started on the desktop."));

        FlowCard cf = Flow.Card("Discord conflict helper");
        cf.Add(96, LookUi.Note("Discord can show its own detected game next to, or instead of, this presence. Discord has no switch that lets another program win, so these are the settings that remove the conflict:\r\n1. Discord > Settings > Registered Games: remove the game, or turn off \"Display current game as a status message\" for it.\r\n2. Discord > Settings > Connections > Riot Games: turn off the toggle that shows Riot activity on your profile.\r\n3. Discord > Settings > Activity Privacy: keep \"Share my activity\" on (this presence is also an activity)."));
        cf.Add(46, Shell.Button("Open Discord", false, delegate { try { Process.Start(new ProcessStartInfo("discord://") { UseShellExecute = true }); } catch { Say("Discord does not seem to be installed."); } }), Shell.Button("Check that Discord is running", false, delegate { Process[] p = Process.GetProcessesByName("Discord"); Say(p.Length > 0 ? "Discord is running; presence needs Discord open on this PC." : "Discord is not running, so no presence can be shown."); foreach (Process x in p) x.Dispose(); }));
        cf.Add(30, LookUi.Note("Scripts or client mods that force the status would break Discord's terms, so none are used. Everything above is done inside Discord's own settings."));
        Flow.Card("Result").Add(30, Status); Finish(); FillProfiles(); loading = false;
    }
    void Load() { loading = true; RpcSettings r = Cur; rotate.Text = r.Rotate.Replace("\r", "").Replace("\n", "\r\n"); loading = false; }
    void FillProfiles() { List<RowItem> rows = new List<RowItem>(); foreach (string n in RpcProfiles.Names()) rows.Add(new RowItem(n, n == Cur.Profile ? n + "   (current)" : n)); profiles.SetItems(rows); }
}
