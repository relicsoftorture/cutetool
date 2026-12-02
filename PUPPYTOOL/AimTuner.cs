// PUPPYOS Aim Tuner - finds the best Raw Accel curve for you by testing them, blind.
//
// How it works:
//   1. warm-up with your current curve (not scored)
//   2. survey: your current curve, Raw Accel OFF (flat, same base sensitivity) and every saved curve
//      (Manual\RawAccel\Alternatives) - each one gets the same 3 drills:
//        Tracking   - a target that speeds up, slows down, stops dead for ~1 s and reverses
//                     (sometimes after slowing down): measures time on target, how well you match its
//                     speed, and how far you overshoot when it stops / turns
//        Switching  - flick to the highlighted target and settle on it: acquire time, settle time,
//                     overshoot
//        Clicking   - one moving, direction-changing target, click it: time to kill, misses
//   3. search: changes one curve setting at a time (smooth, gamma, motivity, sync speed) around the
//      best curve, keeps a change only if it scores at least 3% better; your best curve is re-tested
//      every 5 tests so getting warmed up / tired doesn't fool the result
//   4. confirm: best vs your original, twice each (A B B A). The new curve only wins if it is still
//      3% better there - otherwise your original stays.
//   The winner is applied and saved as the PUPPYOS curve (applied at every logon); your old one is
//   backed up. Curves are never named during the test (blind), so you can't be biased.
//
// Raw Accel is driven with its own writer.exe. Quitting early puts your original curve back.
// Log / results: C:\ProgramData\PUPPYOS\aimtuner-results.csv, aimtuner-summary.txt
// Compiled on the PC by Install-PUPPYTOOL.ps1 (C# 5, .NET Framework 4).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class P
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PUPPYOS");
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string F(double v, string fmt) { return v.ToString(fmt, Inv); }
    public static void Log(string m)
    {
        try { File.AppendAllText(Path.Combine(Root, "aimtuner.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + "\r\n"); } catch { }
    }
}

// ------------------------------------------------------------------ curves + Raw Accel
class Curve
{
    public string Label = "";
    public string Mode = "synchronous";
    public double Gamma = 1, Motivity = 1.2, Sync = 4, Smooth = 0.5, OutDpi = 1000;
    public Curve Copy() { Curve c = (Curve)MemberwiseClone(); return c; }
    public bool Flat { get { return Mode == "noaccel"; } }
    public string Key()
    {
        if (Flat) return "flat@" + P.F(OutDpi, "0.#");
        if (Mode != "synchronous") return Mode + "@" + Label;
        return string.Format(P.Inv, "sync{0:0.###}/mot{1:0.###}/gam{2:0.###}/smo{3:0.###}/dpi{4:0.#}", Sync, Motivity, Gamma, Smooth, OutDpi);
    }
    public string Describe()
    {
        if (Flat) return string.Format(P.Inv, "Raw Accel off (flat {0:0.00}x)", OutDpi / 1000);
        if (Mode != "synchronous") return Mode + " curve";
        return string.Format(P.Inv, "{0:0.00}x - {1:0.00}x | sync speed {2:0.##} | motivity {3:0.###} | gamma {4:0.###} | smooth {5:0.##}",
            OutDpi / 1000 / Motivity, OutDpi / 1000 * Motivity, Sync, Motivity, Gamma, Smooth);
    }
}

static class RA
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RawAccel");
    public static readonly string Master = Path.Combine(P.Root, "rawaccel-settings.json");
    static string templateText;

    static string SourceFile() { return File.Exists(Master) ? Master : Path.Combine(Dir, "settings.json"); }
    public static bool Load(out string err)
    {
        err = "";
        if (!File.Exists(Path.Combine(Dir, "writer.exe"))) { err = "Raw Accel is not installed (" + Dir + "\\writer.exe missing)."; return false; }
        string src = SourceFile();
        if (!File.Exists(src)) { err = "No Raw Accel settings.json found."; return false; }
        templateText = File.ReadAllText(src);
        return true;
    }
    static Dictionary<string, object> Parse(string text) { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text); }
    static Dictionary<string, object> Profile(Dictionary<string, object> d) { return (Dictionary<string, object>)((object[])d["profiles"])[0]; }
    static double Num(Dictionary<string, object> d, string k, double def)
    {
        object o; if (!d.TryGetValue(k, out o) || o == null) return def;
        try { return Convert.ToDouble(o, P.Inv); } catch { return def; }
    }
    public static Curve FromText(string text, string label)
    {
        Dictionary<string, object> p = Profile(Parse(text));
        Dictionary<string, object> a = (Dictionary<string, object>)p["Whole or horizontal accel parameters"];
        Curve c = new Curve(); c.Label = label;
        c.Mode = Convert.ToString(a["mode"]);
        c.Gamma = Num(a, "gamma", 1); c.Motivity = Num(a, "motivity", 1.2); c.Sync = Num(a, "syncSpeed", 4); c.Smooth = Num(a, "smooth", 0.5);
        c.OutDpi = Num(p, "Output DPI", 1000);
        return c;
    }
    public static Curve Original() { return FromText(templateText, "your current curve"); }
    public static string ToJson(Curve c)
    {
        Dictionary<string, object> d = Parse(templateText);
        Dictionary<string, object> p = Profile(d);
        foreach (string k in new string[] { "Whole or horizontal accel parameters", "Vertical accel parameters" })
        {
            Dictionary<string, object> a = (Dictionary<string, object>)p[k];
            a["mode"] = c.Mode; a["gamma"] = c.Gamma; a["motivity"] = c.Motivity; a["syncSpeed"] = c.Sync; a["smooth"] = c.Smooth;
        }
        p["Output DPI"] = c.OutDpi;
        return new JavaScriptSerializer().Serialize(d);
    }
    static bool Write(string file, out string err)
    {
        err = "";
        try
        {
            foreach (Process gui in Process.GetProcessesByName("rawaccel")) { try { gui.Kill(); } catch { } }
            ProcessStartInfo si = new ProcessStartInfo(Path.Combine(Dir, "writer.exe"), "\"" + file + "\"");
            si.UseShellExecute = false; si.CreateNoWindow = true; si.RedirectStandardOutput = true; si.RedirectStandardError = true;
            Process pr = Process.Start(si);
            string o = pr.StandardOutput.ReadToEnd() + pr.StandardError.ReadToEnd();
            if (!pr.WaitForExit(15000)) { err = "writer.exe did not finish"; return false; }
            if (o.Trim().Length > 0) { err = o.Trim(); return false; }   // writer prints only on errors
            return true;
        }
        catch (Exception ex) { err = ex.Message; return false; }
    }
    public static bool Apply(Curve c, out string err)
    {
        string f = Path.Combine(P.Root, "aimtuner-current.json");
        File.WriteAllText(f, ToJson(c));
        return Write(f, out err);
    }
    public static void RestoreOriginal()
    {
        string err; string f = SourceFile();
        if (File.Exists(f)) { Write(f, out err); P.Log("original curve restored" + (err.Length > 0 ? " (writer: " + err + ")" : "")); }
    }
    // saves the winner as the PUPPYOS curve (applied at every logon) - the old one is backed up
    public static string SaveWinner(Curve c)
    {
        string json = ToJson(c);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        try { if (File.Exists(Master)) File.Copy(Master, Path.Combine(P.Root, "rawaccel-settings.before-tuner-" + stamp + ".json"), true); } catch { }
        File.WriteAllText(Master, json);
        try { File.WriteAllText(Path.Combine(Dir, "settings.json"), json); } catch { }
        string alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), @"PUPPYOS Manual\RawAccel\Alternatives");
        if (Directory.Exists(alt)) { try { File.WriteAllText(Path.Combine(alt, "curve-T-tuned-" + stamp + ".json"), json); } catch { } }
        string err; Apply(c, out err);
        return stamp;
    }
    public static List<Curve> SavedCurves()
    {
        List<Curve> l = new List<Curve>();
        string alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), @"PUPPYOS Manual\RawAccel\Alternatives");
        if (!Directory.Exists(alt)) return l;
        string[] files = Directory.GetFiles(alt, "curve-*.json"); Array.Sort(files);
        foreach (string f in files)
        {
            try { Curve c = FromText(File.ReadAllText(f), Path.GetFileNameWithoutExtension(f)); if (c.Mode == "synchronous" || c.Mode == "noaccel") l.Add(c); } catch { }
        }
        return l;
    }
}

// ------------------------------------------------------------------ settings (sensitivity)
class TunerCfg
{
    public string Game = "valorant";   // valorant | cm360
    public double ValSens = 0.3;
    public double Cm360 = 40;          // cm/360 at 2400 DPI as a converter shows it (Raw Accel not counted)
    public double Dpi = 2400;
    public double Fov = 103;           // horizontal, only changes how big things look
    public bool Quick = false;
    static string FileName { get { return Path.Combine(P.Root, "aimtuner.json"); } }
    public double DegPerCount()
    {
        if (Game == "valorant") return 0.07 * ValSens;
        return 360.0 / (Cm360 / 2.54 * Dpi);
    }
    public double EffCm360() { return 360.0 / DegPerCount() / Dpi * 2.54; }
    public static TunerCfg Load()
    {
        try { if (File.Exists(FileName)) return new JavaScriptSerializer().Deserialize<TunerCfg>(File.ReadAllText(FileName)); } catch { }
        return null;
    }
    public void Save() { try { File.WriteAllText(FileName, new JavaScriptSerializer().Serialize(this)); } catch { } }
}

class SetupForm : Form
{
    RadioButton rVal, rCm; TextBox tVal, tCm, tFov;
    public TunerCfg Cfg;
    static TextBox Box(Control parent, int x, int y, string v) { TextBox t = new TextBox(); t.Location = new Point(x, y); t.Width = 90; t.Text = v; parent.Controls.Add(t); return t; }
    static Label Lbl(Control parent, int x, int y, string s) { Label l = new Label(); l.Location = new Point(x, y); l.AutoSize = true; l.Text = s; parent.Controls.Add(l); return l; }
    public SetupForm(TunerCfg c)
    {
        Cfg = c; Text = "PUPPYOS Aim Tuner - your sensitivity"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(470, 250); TopMost = true;
        BackColor = Color.FromArgb(18, 10, 31); ForeColor = Color.White; Font = new Font("Segoe UI", 9.5f);
        Lbl(this, 14, 12, "The drills turn like your game does, so enter your in-game sensitivity.\r\nMouse: 2400 DPI. Raw Accel's own scaling is applied on top automatically.");
        rVal = new RadioButton(); rVal.Text = "Valorant sensitivity:"; rVal.Location = new Point(14, 62); rVal.AutoSize = true; Controls.Add(rVal);
        tVal = Box(this, 220, 60, P.F(c.ValSens, "0.###"));
        rCm = new RadioButton(); rCm.Text = "Other game - cm/360 at 2400 DPI:"; rCm.Location = new Point(14, 96); rCm.AutoSize = true; Controls.Add(rCm);
        tCm = Box(this, 250, 94, P.F(c.Cm360, "0.#"));
        Lbl(this, 32, 122, "(Fortnite: put your sens into a converter such as mouse-sensitivity.com)");
        Lbl(this, 14, 156, "Horizontal FOV (Valorant 103) - only changes target size on screen:");
        tFov = Box(this, 380, 154, P.F(c.Fov, "0"));
        if (c.Game == "valorant") rVal.Checked = true; else rCm.Checked = true;
        Button ok = new Button(); ok.Text = "Start"; ok.Location = new Point(270, 200); ok.Size = new Size(90, 32); ok.FlatStyle = FlatStyle.Flat; ok.DialogResult = DialogResult.OK;
        Button no = new Button(); no.Text = "Cancel"; no.Location = new Point(366, 200); no.Size = new Size(90, 32); no.FlatStyle = FlatStyle.Flat; no.DialogResult = DialogResult.Cancel;
        Controls.Add(ok); Controls.Add(no); AcceptButton = ok; CancelButton = no;
        FormClosing += delegate(object s, FormClosingEventArgs e)
        {
            if (DialogResult != DialogResult.OK) return;
            double v, cm, fov;
            bool okv = double.TryParse(tVal.Text.Replace(',', '.'), NumberStyles.Float, P.Inv, out v);
            bool okc = double.TryParse(tCm.Text.Replace(',', '.'), NumberStyles.Float, P.Inv, out cm);
            bool okf = double.TryParse(tFov.Text.Replace(',', '.'), NumberStyles.Float, P.Inv, out fov);
            if ((rVal.Checked && (!okv || v <= 0)) || (rCm.Checked && (!okc || cm <= 0)) || !okf || fov < 50 || fov > 140)
            { MessageBox.Show(this, "Please check the numbers."); e.Cancel = true; return; }
            Cfg.Game = rVal.Checked ? "valorant" : "cm360"; if (okv) Cfg.ValSens = v; if (okc) Cfg.Cm360 = cm; Cfg.Fov = fov;
        };
    }
}

// ------------------------------------------------------------------ target motion
// Moves in degrees. Cruise at varying speeds, ramps, dead stops (sometimes after slowing down) and
// reversals (sometimes after slowing down). Every stop / reversal is an "event" the drills score.
class Mover
{
    public double X, Y, VX, VY;
    public bool Holding;
    public List<double[]> Events = new List<double[]>();     // time, previous direction x, y
    readonly Random R;
    readonly double minS, maxS, segMin, segMax, stopP, revP, rangeX, rangeY;
    int type; double segT, segDur, rampDur, holdLeft; double v0x, v0y, v1x, v1y;
    public Mover(Random r, double minSpeed, double maxSpeed, double segMinS, double segMaxS, double stopProb, double revProb, double rx, double ry)
    {
        R = r; minS = minSpeed; maxS = maxSpeed; segMin = segMinS; segMax = segMaxS; stopP = stopProb; revP = revProb; rangeX = rx; rangeY = ry;
        Cruise(0, true);
    }
    double Rand(double a, double b) { return a + R.NextDouble() * (b - a); }
    void Seg(int t, double dur, double ramp, double tx, double ty)
    {
        type = t; segT = 0; segDur = dur; rampDur = Math.Max(0.001, ramp); v0x = VX; v0y = VY; v1x = tx; v1y = ty;
    }
    void Cruise(double now, bool fromStop)
    {
        double sp = Rand(minS, maxS);
        double ang = Rand(-0.45, 0.45);                        // mostly horizontal, like strafing players
        double sx = R.NextDouble() < 0.5 ? -1 : 1;
        if (X > rangeX * 0.6) sx = -1; else if (X < -rangeX * 0.6) sx = 1;
        double sy = Y > rangeY * 0.5 ? -1 : Y < -rangeY * 0.5 ? 1 : (R.NextDouble() < 0.5 ? -1 : 1);
        double tx = sx * Math.Cos(ang) * sp, ty = sy * Math.Abs(Math.Sin(ang)) * sp;
        // starting from a stop: ramps up like a player starting to strafe; otherwise a speed change
        Seg(0, Rand(segMin, segMax), fromStop ? Rand(0.12, 0.25) : (R.NextDouble() < 0.3 ? 0.01 : Rand(0.08, 0.22)), tx, ty);
    }
    void Event(double now) { double s = Math.Sqrt(v0x * v0x + v0y * v0y); if (s > 1) Events.Add(new double[] { now, v0x / s, v0y / s }); }
    void Plan(double now)
    {
        double sp = Math.Sqrt(VX * VX + VY * VY);
        double u = R.NextDouble();
        if (u < stopP && sp > 3)
        {
            if (R.NextDouble() < 0.6) Seg(1, Rand(0.22, 0.42), 0, 0, 0);                    // slow down, then stop
            else { v0x = VX; v0y = VY; Event(now); VX = 0; VY = 0; Holding = true; holdLeft = Rand(0.45, 1.1); type = 3; }   // dead stop
        }
        else if (u < stopP + revP && sp > 3)
        {
            if (R.NextDouble() < 0.5) Seg(2, Rand(0.18, 0.35), 0, VX * 0.3, VY * 0.3);       // slow down, then turn
            else Flip(now);
        }
        else Cruise(now, false);
    }
    void Flip(double now)
    {
        v0x = VX; v0y = VY; Event(now);
        double k = Rand(0.8, 1.3); VX = -VX * k; VY = -VY * k;
        double s = Math.Sqrt(VX * VX + VY * VY);
        if (s < minS) { VX *= minS / Math.Max(0.1, s); VY *= minS / Math.Max(0.1, s); }
        Seg(0, Rand(segMin, segMax), 0.001, VX, VY);
    }
    public void Update(double now, double dt)
    {
        if (Holding)
        {
            holdLeft -= dt;
            if (holdLeft <= 0) { Holding = false; Cruise(now, true); }
        }
        else
        {
            segT += dt;
            if (type == 1 || type == 2) { double k = Math.Min(1, segT / segDur); VX = v0x + (v1x - v0x) * k; VY = v0y + (v1y - v0y) * k; }
            else { double k = Math.Min(1, segT / rampDur); VX = v0x + (v1x - v0x) * k; VY = v0y + (v1y - v0y) * k; }
            if (segT >= segDur)
            {
                if (type == 1) { Event(now); VX = 0; VY = 0; Holding = true; holdLeft = Rand(0.5, 1.1); type = 3; }
                else if (type == 2)
                {
                    // slowed down, now turns: reverses from the slow speed and speeds up again
                    double ox = VX, oy = VY; v0x = ox; v0y = oy; Event(now);
                    double k = Rand(0.8, 1.3) / 0.3; VX = -ox; VY = -oy;
                    Seg(0, Rand(segMin, segMax), Rand(0.15, 0.3), -ox * k, -oy * k);
                }
                else Plan(now);
            }
        }
        X += VX * dt; Y += VY * dt;
        // walls: only the axis that hits the wall turns around (counts as a reversal)
        bool hx = (X > rangeX && VX > 0) || (X < -rangeX && VX < 0), hy = (Y > rangeY && VY > 0) || (Y < -rangeY && VY < 0);
        if ((hx || hy) && !Holding)
        {
            v0x = VX; v0y = VY; if (hx) Event(now);
            if (hx) VX = -VX; if (hy) VY = -VY;
            Seg(0, Rand(segMin, segMax), 0.001, VX, VY);
        }
    }
}

// ------------------------------------------------------------------ drills
abstract class Drill
{
    public string Name, Hint;
    public double Duration;
    public double Radius;
    public abstract void Update(double t, double dt, double camX, double camY, double camVX, double camVY);
    public abstract void Draw(Graphics g, Func<double, double, PointF> toScreen, float ppd);
    public virtual void Click(double t, double camX, double camY) { }
    public abstract void Finish(double[] m);
    protected static Brush Fill = new SolidBrush(Color.FromArgb(178, 120, 255));
    protected static Brush Dim = new SolidBrush(Color.FromArgb(70, 50, 110));
    protected static Pen Edge = new Pen(Color.FromArgb(235, 220, 255), 1.5f);
    protected static void Disc(Graphics g, PointF c, float r, Brush b, bool edge)
    {
        g.FillEllipse(b, c.X - r, c.Y - r, 2 * r, 2 * r);
        if (edge) g.DrawEllipse(Edge, c.X - r, c.Y - r, 2 * r, 2 * r);
    }
}

class Tracking : Drill
{
    Mover m; double on, total, sErr, sT, lastEvent = -9;
    class Ev { public double T0, DX, DY, ErrSum, Max; }
    List<Ev> active = new List<Ev>(); List<double> evScores = new List<double>(); int seen = 0;
    public Tracking(Random r, double dur)
    {
        Name = "TRACKING"; Hint = "Keep the crosshair on the target. It speeds up, stops dead and turns around."; Duration = dur; Radius = 1.25;
        m = new Mover(r, 10, 55, 0.45, 1.2, 0.28, 0.32, 30, 7);
        m.X = 6; m.Y = 0;
    }
    public override void Update(double t, double dt, double cx, double cy, double cvx, double cvy)
    {
        m.Update(t, dt);
        while (seen < m.Events.Count) { double[] e = m.Events[seen++]; Ev ev = new Ev(); ev.T0 = e[0]; ev.DX = e[1]; ev.DY = e[2]; active.Add(ev); lastEvent = e[0]; }
        double ex = cx - m.X, ey = cy - m.Y, d = Math.Sqrt(ex * ex + ey * ey);
        total += dt; if (d < Radius) on += dt;
        double vs = Math.Sqrt(m.VX * m.VX + m.VY * m.VY);
        if (!m.Holding && vs > 6 && t - lastEvent > 0.35 && t > 0.6)
        {
            double dvx = cvx - m.VX, dvy = cvy - m.VY;
            sErr += Math.Min(2, Math.Sqrt(dvx * dvx + dvy * dvy) / vs) * dt; sT += dt;
        }
        for (int i = active.Count - 1; i >= 0; i--)
        {
            Ev ev = active[i];
            if (t - ev.T0 <= 0.5) { ev.ErrSum += d / Radius * dt; ev.Max = Math.Max(ev.Max, ex * ev.DX + ey * ev.DY); }
            else { evScores.Add(ev.ErrSum / 0.5 + 0.5 * Math.Max(0, ev.Max) / Radius); active.RemoveAt(i); }
        }
    }
    public override void Draw(Graphics g, Func<double, double, PointF> s, float ppd) { Disc(g, s(m.X, m.Y), (float)(Radius * ppd), Fill, true); }
    public override void Finish(double[] mm)
    {
        mm[0] = total > 0 ? 1 - on / total : double.NaN;
        mm[1] = sT > 0.5 ? sErr / sT : double.NaN;
        double s = 0; foreach (double v in evScores) s += v; mm[2] = evScores.Count > 0 ? s / evScores.Count : double.NaN;
    }
}

class Switching : Drill
{
    Random R; double[] tx = new double[4], ty = new double[4]; int h; double tH, first = -1, hold, maxOver, dirX, dirY;
    List<double> acq = new List<double>(), settle = new List<double>(), over = new List<double>();
    double camX, camY;
    public Switching(Random r, double dur)
    {
        R = r; Name = "TARGET SWITCHING"; Hint = "Flick to the bright target and stop on it. Next one lights up when you hold it."; Duration = dur; Radius = 1.1;
        for (int i = 0; i < 4; i++) Place(i, 0, 0);
        h = 0; Begin(0, 0, 0);
    }
    void Place(int i, double cx, double cy)
    {
        for (int k = 0; k < 40; k++)
        {
            tx[i] = (R.NextDouble() * 2 - 1) * 28; ty[i] = (R.NextDouble() * 2 - 1) * 9;
            double dx = tx[i] - cx, dy = ty[i] - cy; if (Math.Sqrt(dx * dx + dy * dy) > 10) break;
        }
    }
    void Begin(double t, double cx, double cy)
    {
        tH = t; first = -1; hold = 0; maxOver = 0;
        double dx = tx[h] - cx, dy = ty[h] - cy, d = Math.Max(0.01, Math.Sqrt(dx * dx + dy * dy)); dirX = dx / d; dirY = dy / d;
    }
    public override void Update(double t, double dt, double cx, double cy, double cvx, double cvy)
    {
        camX = cx; camY = cy;
        double ex = cx - tx[h], ey = cy - ty[h], d = Math.Sqrt(ex * ex + ey * ey);
        if (d < Radius) { if (first < 0) { first = t; acq.Add(t - tH); } hold += dt; }
        else hold = 0;
        if (first >= 0) maxOver = Math.Max(maxOver, ex * dirX + ey * dirY);
        if (hold >= 0.12 || t - tH > 3)
        {
            if (first < 0) { acq.Add(3); settle.Add(1); over.Add(1); }
            else { settle.Add(Math.Max(0, t - first - 0.12)); over.Add(Math.Max(0, maxOver) / Radius); }
            int old = h; Place(old, cx, cy);
            int nh = h; while (nh == h) nh = R.Next(4); h = nh;
            Begin(t, cx, cy);
        }
    }
    public override void Draw(Graphics g, Func<double, double, PointF> s, float ppd)
    {
        for (int i = 0; i < 4; i++) if (i != h) Disc(g, s(tx[i], ty[i]), (float)(Radius * ppd), Dim, false);
        Disc(g, s(tx[h], ty[h]), (float)(Radius * ppd), Fill, true);
    }
    static double Avg(List<double> l) { if (l.Count == 0) return double.NaN; double s = 0; foreach (double v in l) s += v; return s / l.Count; }
    public override void Finish(double[] m) { m[3] = Avg(acq); m[4] = Avg(settle); m[5] = Avg(over); }
}

class Clicking : Drill
{
    Random R; Mover m; double spawn; int hits, misses; List<double> ttk = new List<double>();
    public Clicking(Random r, double dur)
    {
        R = r; Name = "DYNAMIC CLICKING"; Hint = "Click the moving target. It changes direction and stops - one click kills."; Duration = dur; Radius = 0.95;
        Spawn(0, 0, 0);
    }
    void Spawn(double t, double cx, double cy)
    {
        m = new Mover(R, 8, 38, 0.25, 0.7, 0.2, 0.35, 26, 7);
        double a = R.NextDouble() * Math.PI * 2, d = 8 + R.NextDouble() * 14;
        m.X = Math.Max(-24, Math.Min(24, cx + Math.Cos(a) * d)); m.Y = Math.Max(-6, Math.Min(6, cy + Math.Sin(a) * d * 0.4));
        spawn = t;
    }
    public override void Update(double t, double dt, double cx, double cy, double cvx, double cvy)
    {
        m.Update(t, dt);
        if (t - spawn > 4) { ttk.Add(4); Spawn(t, cx, cy); }
    }
    public override void Click(double t, double cx, double cy)
    {
        double ex = cx - m.X, ey = cy - m.Y;
        if (Math.Sqrt(ex * ex + ey * ey) < Radius) { hits++; ttk.Add(t - spawn); Spawn(t, cx, cy); }
        else misses++;
    }
    public override void Draw(Graphics g, Func<double, double, PointF> s, float ppd) { Disc(g, s(m.X, m.Y), (float)(Radius * ppd), Fill, true); }
    public override void Finish(double[] mm)
    {
        double s = 0; foreach (double v in ttk) s += v;
        mm[6] = ttk.Count > 0 ? s / ttk.Count : double.NaN;
        mm[7] = hits + misses > 0 ? (double)misses / (hits + misses) : double.NaN;
    }
}

// ------------------------------------------------------------------ search
class Run { public string Key, Label, Kind; public Curve C; public double[] M; public double Cost = double.NaN; }

class Search
{
    // metric order: track miss, speed error, stop/turn error, switch acquire, switch settle, switch overshoot, time to kill, click misses
    public static readonly string[] Names = { "tracking miss", "speed matching", "stops/turns", "switch acquire", "switch settle", "switch overshoot", "time to kill", "click misses" };
    static readonly double[] W = { 0.15, 0.18, 0.25, 0.07, 0.08, 0.07, 0.12, 0.08 };
    static readonly double[] Floor = { 0.03, 0.05, 0.15, 0.12, 0.08, 0.10, 0.25, 0.03 };
    const double Margin = 0.97;

    public readonly List<Run> Runs = new List<Run>();
    public Curve Original, Champ, Winner;
    public string Phase = "warmup";
    readonly List<Curve> survey = new List<Curve>(); int si = 0;
    int pass = 1, pi = 0, dir = 1, sameDir = 0, sinceControl = 0, refineTests = 0;
    readonly bool quick;
    double[] mref;
    readonly List<Curve> confirm = new List<Curve>();
    readonly HashSet<string> tried = new HashSet<string>();

    public Search(Curve original, List<Curve> saved, bool quickMode)
    {
        quick = quickMode; Original = original; Champ = original;
        survey.Add(original);
        Curve flat = original.Copy(); flat.Mode = "noaccel"; flat.Label = "Raw Accel off"; survey.Add(flat);
        foreach (Curve c in saved) { bool dup = false; foreach (Curve s in survey) if (s.Key() == c.Key()) dup = true; if (!dup) survey.Add(c); }
    }
    public int EstimateLeft()
    {
        if (Phase == "warmup") return 1 + survey.Count + (quick ? 9 : 17) + 4;
        if (Phase == "survey") return survey.Count - si + (quick ? 9 : 17) + 4;
        if (Phase == "refine") return Math.Max(2, (quick ? 9 : 17) - refineTests) + 4;
        if (Phase == "confirm") return Math.Max(1, confirm.Count);
        return 0;
    }
    public string PhaseText()
    {
        if (Phase == "warmup") return "Warm-up (not scored)";
        if (Phase == "survey") return "Comparing your curves + Raw Accel off";
        if (Phase == "refine") return "Fine-tuning the best curve (pass " + pass + ")";
        if (Phase == "confirm") return "Confirming: best vs your original";
        return "Done";
    }

    public static double[] Avg(List<double[]> l)
    {
        double[] r = new double[8];
        for (int i = 0; i < 8; i++)
        {
            double s = 0; int n = 0;
            foreach (double[] m in l) if (!double.IsNaN(m[i])) { s += m[i]; n++; }
            r[i] = n > 0 ? s / n : double.NaN;
        }
        return r;
    }
    public static double Cost(double[] m, double[] refm)
    {
        double c = 0;
        for (int i = 0; i < 8; i++)
        {
            double ratio = 1;
            if (!double.IsNaN(m[i]) && refm != null && !double.IsNaN(refm[i])) ratio = Math.Min(3, Math.Max(Floor[i], m[i]) / Math.Max(Floor[i], refm[i]));
            c += W[i] * ratio;
        }
        return c;
    }
    List<double[]> RunsOf(string key, string kindFilter)
    {
        List<double[]> l = new List<double[]>();
        foreach (Run r in Runs) if (r.Key == key && r.Kind != "warmup" && (kindFilter == null || r.Kind == kindFilter)) l.Add(r.M);
        return l;
    }

    Curve Step(Curve c)
    {
        double h = pass == 1 ? 1 : 0.5;
        Curve n = c.Copy();
        switch (pi)
        {
            case 0: n.Smooth = Math.Round(c.Smooth + dir * 0.2 * h, 3); if (n.Smooth < 0.15 || n.Smooth > 1.0) return null; break;
            case 1: n.Gamma = Math.Round(c.Gamma * Math.Pow(1 + 0.35 * h, dir), 3); if (n.Gamma < 0.3 || n.Gamma > 4) return null; break;
            case 2: n.Motivity = Math.Round(c.Motivity + dir * 0.08 * h, 3); if (n.Motivity < 1.02 || n.Motivity > 1.6) return null; break;
            default: n.Sync = Math.Round(c.Sync * Math.Pow(1 + 0.6 * h, dir), 3); if (n.Sync < 0.8 || n.Sync > 16) return null; break;
        }
        n.Label = "variant"; return n;
    }
    void NextParam()
    {
        dir = 1; sameDir = 0; pi++;
        if (pi > 3) { if (pass == 1 && !quick) { pass = 2; pi = 0; } else StartConfirm(); }
    }
    void StartConfirm()
    {
        Phase = "confirm"; confirm.Clear();
        if (Champ.Key() == Original.Key()) { Winner = Original; Phase = "done"; return; }
        confirm.Add(Original); confirm.Add(Champ); confirm.Add(Champ); confirm.Add(Original);
    }

    public Curve Next(out string kind)
    {
        kind = Phase;
        if (Phase == "warmup") return Original;
        if (Phase == "survey") return survey[si];
        if (Phase == "refine")
        {
            if (sinceControl >= 5) { kind = "control"; return Champ; }
            int guard = 0;
            while (Phase == "refine" && guard++ < 20)
            {
                if (refineTests >= (quick ? 9 : 17)) { StartConfirm(); break; }
                Curve c = Step(Champ);
                if (c != null && !tried.Contains(c.Key())) { kind = "refine"; return c; }
                if (dir == 1) dir = -1; else NextParam();
            }
        }
        if (Phase == "confirm" && confirm.Count > 0) { kind = "confirm"; return confirm[0]; }
        return null;
    }

    public void Report(Curve c, string kind, double[] m)
    {
        Run r = new Run(); r.C = c; r.Key = c.Key(); r.Label = c.Label; r.Kind = kind; r.M = m;
        tried.Add(r.Key);
        if (kind == "warmup") { Runs.Add(r); Phase = "survey"; return; }
        if (kind == "survey")
        {
            if (si == 0) mref = m;
            r.Cost = Cost(m, mref); Runs.Add(r); si++;
            if (si >= survey.Count)
            {
                Run best = null;
                foreach (Run x in Runs) if (x.Kind == "survey" && (best == null || x.Cost < best.Cost)) best = x;
                if (best != null && best.Key != Original.Key() && best.Cost < Margin) { Champ = best.C; mref = best.M; }
                P.Log("survey done - best: " + Champ.Describe());
                if (Champ.Flat) StartConfirm(); else { Phase = "refine"; sinceControl = 0; }
            }
            return;
        }
        if (kind == "control")
        {
            Runs.Add(r);
            List<double[]> mine = RunsOf(Champ.Key(), null);
            if (mine.Count > 2) mine = mine.GetRange(mine.Count - 2, 2);
            mref = Avg(mine); r.Cost = Cost(m, mref); sinceControl = 0;
            return;
        }
        if (kind == "refine")
        {
            r.Cost = Cost(m, mref); Runs.Add(r); refineTests++; sinceControl++;
            if (r.Cost < Margin)
            {
                P.Log("better (" + P.F(r.Cost, "0.000") + "): " + c.Describe());
                Champ = c; mref = m; sinceControl = Math.Max(sinceControl, 3);   // re-test the new best soon
                sameDir++; if (sameDir >= 2) NextParam();
            }
            else if (dir == 1 && sameDir == 0) dir = -1;
            else NextParam();
            return;
        }
        if (kind == "confirm")
        {
            Runs.Add(r); confirm.RemoveAt(0);
            if (confirm.Count == 0)
            {
                double[] o = Avg(RunsOf(Original.Key(), "confirm")), b = Avg(RunsOf(Champ.Key(), "confirm"));
                double cb = Cost(b, o);
                Winner = cb < Margin ? Champ : Original;
                P.Log("confirm: best scored " + P.F(cb, "0.000") + " vs original 1.000 -> " + (Winner == Champ ? "new curve wins" : "original stays"));
                Phase = "done";
            }
        }
    }
    public double ConfirmCost()
    {
        double[] o = Avg(RunsOf(Original.Key(), "confirm")), b = Avg(RunsOf(Champ.Key(), "confirm"));
        return Cost(b, o);
    }
    public double[] ConfirmMetrics(bool champ) { return Avg(RunsOf((champ ? Champ : Original).Key(), "confirm")); }
}

// ------------------------------------------------------------------ the window
class TunerForm : Form
{
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
    [DllImport("user32.dll")] static extern bool ClipCursor(ref RECT r);
    [DllImport("user32.dll", EntryPoint = "ClipCursor")] static extern bool ClipCursorNull(IntPtr r);
    [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint remove);
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint msg; public IntPtr w, l; public uint time; public int x, y; }

    readonly TunerCfg cfg; readonly Search search;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly byte[] rawBuf = new byte[64];
    readonly Random rng = new Random();
    BufferedGraphicsContext bgc = BufferedGraphicsManager.Current; BufferedGraphics bg;
    double degPerCount, camX, camY;
    // camera velocity over the last ~40 ms
    readonly Queue<double[]> camHist = new Queue<double[]>();

    // state: intro | ready | countdown | drill | done | error
    string state = "intro", message = "";
    Curve cur; string curKind; int testNo = 0;
    List<Drill> drills; int di; double drillStart, countdownEnd, lastT;
    double[] metrics;
    string lastLine = "";
    Font big = new Font("Segoe UI Semibold", 26f), mid = new Font("Segoe UI", 13f), small = new Font("Segoe UI", 10.5f);
    Brush text = new SolidBrush(Color.FromArgb(240, 235, 255)), muted = new SolidBrush(Color.FromArgb(150, 135, 185)), accent = new SolidBrush(Color.FromArgb(178, 120, 255));
    Pen grid = new Pen(Color.FromArgb(30, 22, 48)), cross = new Pen(Color.FromArgb(120, 255, 170), 2f);

    public TunerForm(TunerCfg c, Search s)
    {
        cfg = c; search = s; degPerCount = c.DegPerCount();
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Bounds = Screen.PrimaryScreen.Bounds; TopMost = true;
        BackColor = Color.FromArgb(12, 8, 20); KeyPreview = true; Text = "PUPPYOS Aim Tuner"; ShowInTaskbar = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
        Load += delegate
        {
            RAWINPUTDEVICE[] d = new RAWINPUTDEVICE[1]; d[0].Page = 1; d[0].Usage = 2; d[0].Flags = 0; d[0].Target = Handle;
            RegisterRawInputDevices(d, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
            Cursor.Hide(); Lock();
            bg = bgc.Allocate(CreateGraphics(), ClientRectangle);
            Application.Idle += Loop;
        };
        Activated += delegate { Lock(); };
        Deactivate += delegate { ClipCursorNull(IntPtr.Zero); if (state == "drill" || state == "countdown") Abort("Window lost focus - test thrown away. Space to redo it."); };
        FormClosed += delegate { ClipCursorNull(IntPtr.Zero); Cursor.Show(); };
        KeyDown += OnKey;
    }
    void Lock() { Rectangle b = Bounds; RECT r; r.L = b.Left + b.Width / 2; r.T = b.Top + b.Height / 2; r.R = r.L + 1; r.B = r.T + 1; ClipCursor(ref r); }

    double Now() { return clock.Elapsed.TotalSeconds; }
    bool Idle() { MSG m; return !PeekMessage(out m, IntPtr.Zero, 0, 0, 0); }
    void Loop(object s, EventArgs e)
    {
        while (Idle() && !IsDisposed)
        {
            Frame();
            if (state != "drill" && state != "countdown") Thread.Sleep(8);   // menus don't need 1000 fps
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF)   // WM_INPUT
        {
            uint size = (uint)rawBuf.Length; uint hdr = (uint)(8 + 2 * IntPtr.Size);
            if (GetRawInputData(m.LParam, 0x10000003, rawBuf, ref size, hdr) != uint.MaxValue && BitConverter.ToUInt32(rawBuf, 0) == 0)
            {
                int o = (int)hdr;
                ushort flags = BitConverter.ToUInt16(rawBuf, o);
                ushort btn = BitConverter.ToUInt16(rawBuf, o + 4);
                int dx = BitConverter.ToInt32(rawBuf, o + 12), dy = BitConverter.ToInt32(rawBuf, o + 16);
                if ((flags & 1) == 0 && state == "drill") { camX += dx * degPerCount; camY += dy * degPerCount; }
                if ((btn & 1) != 0 && state == "drill" && drills != null) drills[di].Click(Now() - drillStart, camX, camY);
            }
        }
        base.WndProc(ref m);
    }

    void OnKey(object s, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            if (state == "drill" || state == "countdown") { Abort("Test stopped - it is not counted. Space = redo it, Esc again = quit."); return; }
            Quit(); return;
        }
        if (e.KeyCode == Keys.F && state == "intro") { cfg.Quick = !cfg.Quick; cfg.Save(); return; }
        if (e.KeyCode == Keys.Space)
        {
            if (state == "intro") { PrepareNext(); return; }
            if (state == "ready") { StartTest(); return; }
            if (state == "done" || state == "error") { Close(); return; }
        }
    }
    void Quit()
    {
        if (state != "done") { RA.RestoreOriginal(); SaveResults(false); }
        Close();
    }
    void Abort(string why) { state = "ready"; message = why; drills = null; }

    void PrepareNext()
    {
        cur = search.Next(out curKind);
        if (cur == null || search.Phase == "done") { Finish(); return; }
        string err;
        if (!RA.Apply(cur, out err)) { state = "error"; message = "Raw Accel could not apply a test curve: " + err + "\r\nYour original curve was put back. Space to close."; RA.RestoreOriginal(); return; }
        P.Log("test " + (testNo + 1) + " [" + curKind + "] " + cur.Describe());
        state = "ready"; message = "";
    }
    void StartTest()
    {
        int seed = rng.Next();
        drills = new List<Drill>();
        drills.Add(new Tracking(new Random(seed), 15));
        drills.Add(new Switching(new Random(seed + 1), 12));
        drills.Add(new Clicking(new Random(seed + 2), 12));
        metrics = new double[8]; for (int i = 0; i < 8; i++) metrics[i] = double.NaN;
        di = 0; BeginDrill();
    }
    void BeginDrill() { state = "countdown"; countdownEnd = Now() + 2.2; camX = 0; camY = 0; camHist.Clear(); }

    void Frame()
    {
        double t = Now();
        if (state == "countdown" && t >= countdownEnd) { state = "drill"; drillStart = t; lastT = 0; camX = 0; camY = 0; camHist.Clear(); }
        if (state == "drill")
        {
            double dt_ = t - drillStart, dt = Math.Min(0.05, Math.Max(0, dt_ - lastT)); lastT = dt_;
            camHist.Enqueue(new double[] { dt_, camX, camY });
            while (camHist.Count > 2 && dt_ - camHist.Peek()[0] > 0.04) camHist.Dequeue();
            double[] o = camHist.Peek(); double span = dt_ - o[0];
            double vx = span > 0.005 ? (camX - o[1]) / span : 0, vy = span > 0.005 ? (camY - o[2]) / span : 0;
            Drill d = drills[di];
            d.Update(dt_, dt, camX, camY, vx, vy);
            if (dt_ >= d.Duration)
            {
                d.Finish(metrics);
                di++;
                if (di < drills.Count) BeginDrill();
                else TestDone();
            }
        }
        Render(t);
    }

    void TestDone()
    {
        testNo++;
        string kind = curKind; Curve c = cur;
        search.Report(c, kind, metrics);
        double cost = search.Runs.Count > 0 ? search.Runs[search.Runs.Count - 1].Cost : double.NaN;
        lastLine = kind == "warmup" ? "Warm-up done." : "Test " + testNo + " done" + (double.IsNaN(cost) ? "." : " - score " + P.F(cost, "0.000") + " vs your best so far (lower = better).");
        SaveResults(false);
        drills = null;
        if (search.Phase == "done") Finish(); else PrepareNext();
    }

    void Finish()
    {
        Curve w = search.Winner ?? search.Original;
        StringBuilder sb = new StringBuilder();
        if (w.Key() != search.Original.Key())
        {
            string stamp = RA.SaveWinner(w);
            double cc = search.ConfirmCost();
            sb.AppendLine("NEW CURVE APPLIED  (" + P.F((1 - cc) * 100, "0") + "% better than your original in the final A-B-B-A test)");
            sb.AppendLine(w.Describe());
            sb.AppendLine("Saved as the PUPPYOS curve (applied at every logon) and as curve-T-tuned-" + stamp + " in PUPPYOS Manual\\RawAccel\\Alternatives.");
            sb.AppendLine("Your old curve is backed up in C:\\ProgramData\\PUPPYOS.");
            double[] a = search.ConfirmMetrics(false), b = search.ConfirmMetrics(true);
            sb.AppendLine(); sb.AppendLine("Original -> new:");
            for (int i = 0; i < 8; i++) if (!double.IsNaN(a[i]) && !double.IsNaN(b[i])) sb.AppendLine("  " + Search.Names[i] + ": " + P.F(a[i], "0.000") + " -> " + P.F(b[i], "0.000") + (b[i] < a[i] ? "  (better)" : ""));
        }
        else
        {
            RA.RestoreOriginal();
            sb.AppendLine("YOUR CURRENT CURVE STAYS - nothing beat it by 3% or more.");
            sb.AppendLine(search.Original.Describe());
        }
        message = sb.ToString(); state = "done";
        SaveResults(true);
        P.Log("finished: " + w.Describe());
    }

    void SaveResults(bool final)
    {
        try
        {
            StringBuilder csv = new StringBuilder("test,kind,curve," + string.Join(",", Search.Names) + ",score\r\n");
            int n = 0;
            foreach (Run r in search.Runs)
            {
                n++; csv.Append(n + "," + r.Kind + ",\"" + r.C.Describe() + "\"");
                foreach (double v in r.M) csv.Append("," + (double.IsNaN(v) ? "" : P.F(v, "0.0000")));
                csv.Append("," + (double.IsNaN(r.Cost) ? "" : P.F(r.Cost, "0.0000")) + "\r\n");
            }
            File.WriteAllText(Path.Combine(P.Root, "aimtuner-results.csv"), csv.ToString());
            if (final)
            {
                string f = Path.Combine(P.Root, "aimtuner-summary.txt");
                File.WriteAllText(f, "PUPPYOS Aim Tuner - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\n\r\n" + message + "\r\n\r\nEvery test: aimtuner-results.csv\r\n");
            }
        }
        catch { }
    }

    // ---------------------------------------------------------- drawing
    void Center(Graphics g, string s, Font f, Brush b, float y)
    {
        SizeF z = g.MeasureString(s, f); g.DrawString(s, f, b, (Width - z.Width) / 2, y);
    }
    void Render(double t)
    {
        if (bg == null) return;
        Graphics g = bg.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(BackColor);
        float W = Width, H = Height, cxp = W / 2, cyp = H / 2;
        float ppd = (float)(cxp / Math.Tan(cfg.Fov * Math.PI / 360) * Math.PI / 180);
        if (state == "drill" || state == "countdown")
        {
            // world grid every 5 degrees, moves with your aim
            double x0 = Math.Floor((camX - cxp / ppd) / 5) * 5, y0 = Math.Floor((camY - cyp / ppd) / 5) * 5;
            for (double gx = x0; gx < camX + cxp / ppd + 5; gx += 5) { float x = cxp + (float)((gx - camX) * ppd); g.DrawLine(grid, x, 0, x, H); }
            for (double gy = y0; gy < camY + cyp / ppd + 5; gy += 5) { float y = cyp + (float)((gy - camY) * ppd); g.DrawLine(grid, 0, y, W, y); }
            Drill d = drills[di];
            if (state == "drill")
            {
                double cxw = camX, cyw = camY;
                d.Draw(g, delegate(double wx, double wy) { return new PointF(cxp + (float)((wx - cxw) * ppd), cyp + (float)((wy - cyw) * ppd)); }, ppd);
                double left = d.Duration - (t - drillStart);
                g.DrawString(d.Name + "   " + P.F(Math.Max(0, left), "0") + " s", small, muted, 24, 20);
            }
            else
            {
                Center(g, d.Name, big, text, cyp - 120);
                Center(g, d.Hint, mid, muted, cyp - 68);
                Center(g, P.F(Math.Ceiling(countdownEnd - t), "0"), big, accent, cyp + 40);
            }
            g.DrawLine(cross, cxp - 7, cyp, cxp + 7, cyp); g.DrawLine(cross, cxp, cyp - 7, cxp, cyp + 7);
            g.DrawString("test " + (testNo + 1) + "  \u2022  " + search.PhaseText(), small, muted, 24, H - 40);
        }
        else
        {
            Center(g, "PUPPYOS AIM TUNER", big, text, 90);
            float y = 160;
            if (state == "intro")
            {
                string[] lines = {
                    "Finds your best Raw Accel curve by testing curves blind - you never see which one is active.",
                    "Every test = 3 drills (~45 s): tracking with stops and turns, target switching, dynamic clicking.",
                    "1) warm-up   2) your curve vs Raw Accel OFF vs your saved curves   3) fine-tuning   4) A-B-B-A confirm",
                    "Raw Accel is switched for you. A new curve is only kept if it beats yours by 3%+ in the final test.",
                    "",
                    "Sensitivity: " + (cfg.Game == "valorant" ? "Valorant " + P.F(cfg.ValSens, "0.###") : P.F(cfg.Cm360, "0.#") + " cm/360") +
                        "  (" + P.F(cfg.EffCm360(), "0.#") + " cm/360 before Raw Accel)   FOV " + P.F(cfg.Fov, "0"),
                    "Length: " + (cfg.Quick ? "QUICK (~14 min)" : "FULL (~22 min)") + "   -  F switches,  run it again from PUPPYTOOL to change sensitivity",
                    "",
                    "Play it like a match. Rest between tests whenever you want - the next one waits for Space.",
                    "",
                    "SPACE = start        ESC = quit (your original curve is put back)" };
                foreach (string l in lines) { Center(g, l, l.StartsWith("SPACE") ? mid : small, l.StartsWith("SPACE") ? accent : (l.StartsWith("Sensitivity") || l.StartsWith("Length") ? text : muted), y); y += 34; }
            }
            else if (state == "ready")
            {
                Center(g, search.PhaseText(), mid, accent, y); y += 44;
                Center(g, "Next: test " + (testNo + 1) + "   \u2022   about " + search.EstimateLeft() + " tests left (~" + P.F(search.EstimateLeft() * 0.8, "0") + " min)", small, muted, y); y += 34;
                if (lastLine.Length > 0) { Center(g, lastLine, small, text, y); y += 34; }
                if (message.Length > 0) { Center(g, message, small, text, y); y += 34; }
                y += 30; Center(g, "SPACE = start next test        ESC = quit (original curve back)", mid, accent, y);
            }
            else
            {
                foreach (string l in message.Split(new string[] { "\r\n" }, StringSplitOptions.None)) { Center(g, l, small, l.StartsWith("NEW") || l.StartsWith("YOUR") ? accent : text, y); y += 28; }
                y += 24; Center(g, "SPACE = close", mid, accent, y);
            }
        }
        bg.Render();
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        bool first; Mutex mx = new Mutex(true, "Global\\PUPPYOS-AimTuner", out first);
        if (!first) return;
        Application.EnableVisualStyles();
        Directory.CreateDirectory(P.Root);
        string err;
        if (!RA.Load(out err)) { MessageBox.Show(err, "PUPPYOS Aim Tuner"); return; }
        TunerCfg cfg = TunerCfg.Load();
        if (cfg == null) cfg = new TunerCfg();
        // always confirm the sensitivity first (pre-filled with the last one)
        using (SetupForm f = new SetupForm(cfg)) { if (f.ShowDialog() != DialogResult.OK) return; }
        cfg.Save();
        Curve orig = RA.Original();
        Search s = new Search(orig, RA.SavedCurves(), cfg.Quick);
        P.Log("===== start | " + (cfg.Quick ? "quick" : "full") + " | " + P.F(cfg.EffCm360(), "0.#") + " cm/360 | original: " + orig.Describe());
        try { Application.Run(new TunerForm(cfg, s)); }
        catch (Exception ex) { P.Log("crash: " + ex); RA.RestoreOriginal(); MessageBox.Show("The tuner crashed - your original curve was put back.\r\n" + ex.Message, "PUPPYOS Aim Tuner"); }
        GC.KeepAlive(mx);
    }
}
