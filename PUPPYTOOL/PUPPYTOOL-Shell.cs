// PUPPYTOOL-Shell.cs - the single CuteTool window (C# 5): sidebar with categories, top bar with Back arrow,
// page transitions, Ctrl+K search, and every built-in tool hosted as a page instead of its own window.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// One 12 ms animation clock for the whole window. It only runs while something is moving, and animations
// snap to their end state while a game runs or the window is hidden (nothing may cost frames in a match).
static class Motion
{
    public static Func<bool> Suppress;
    sealed class Anim { public DateTime T0; public int Ms; public Action<float> Step; public Action Done; }
    static readonly List<Anim> live = new List<Anim>();
    static System.Windows.Forms.Timer clock;
    public static float Ease(float t) { if (t <= 0f) return 0f; if (t >= 1f) return 1f; float u = 1f - t; return 1f - u * u * u; }
    public static bool Off { get { try { return Suppress != null && Suppress(); } catch { return false; } } }
    public static void Run(int ms, Action<float> step, Action done)
    {
        if (ms <= 0 || Off) { step(1f); if (done != null) done(); return; }
        Anim a = new Anim(); a.T0 = DateTime.UtcNow; a.Ms = ms; a.Step = step; a.Done = done;
        live.Add(a);
        if (clock == null) { clock = new System.Windows.Forms.Timer(); clock.Interval = 12; clock.Tick += delegate { Pump(); }; }
        if (!clock.Enabled) clock.Start();
    }
    static void Pump()
    {
        Anim[] now = live.ToArray();
        foreach (Anim a in now)
        {
            float t = (float)((DateTime.UtcNow - a.T0).TotalMilliseconds / a.Ms);
            bool end = t >= 1f;
            try { a.Step(Motion.Ease(end ? 1f : t)); } catch (Exception ex) { Log.W("animation: " + ex.Message); end = true; }
            if (end) { live.Remove(a); try { if (a.Done != null) a.Done(); } catch (Exception ex) { Log.W("animation: " + ex.Message); } }
        }
        if (live.Count == 0) clock.Stop();
    }
}

static class Shell
{
    public static float K = 1f;   // DPI scale of the window (1.0 = 96 dpi)
    public static int S(int v) { return (int)Math.Round(v * K); }
    public static float F(float v) { return v * K; }
    public static void Alpha(Graphics g, Bitmap b, int x, int y, float a)
    {
        if (b == null || a <= 0.003f) return;
        using (ImageAttributes ia = new ImageAttributes())
        {
            ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = Math.Min(1f, a); ia.SetColorMatrix(cm);
            g.DrawImage(b, new Rectangle(x, y, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia);
        }
    }
    public static VButton Button(string text, bool primary, EventHandler click)
    {
        VButton b = new VButton(); b.Text = text; b.Primary = primary; b.Compact = true; if (click != null) b.Click += click; return b;
    }
    public static Color Mix(Color a, Color b, float t) { return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t)); }
}

// ---- page layout kit: a card holds rows, a row holds one or more controls sharing the width
class FlowCard : PCard
{
    sealed class FRow { public Control[] Items; public int H; public int MaxW; }
    readonly List<FRow> rows = new List<FRow>();
    public bool Hidden;   // not laid out while true (a Control's own Visible is false for every card of a page that is not on screen)
    public FlowCard(string title) : base(null, title, 0, 0, 200, 100) { }
    public void SetShown(bool on) { Hidden = !on; Visible = on; }
    public FlowCard Add(int h, params Control[] items) { return AddCapped(h, 0, items); }
    public FlowCard AddCapped(int h, int maxW, params Control[] items)
    {
        FRow r = new FRow(); r.Items = items; r.H = h; r.MaxW = maxW; rows.Add(r);
        foreach (Control c in items) Controls.Add(c);
        return this;
    }
    public void LayoutTo(int w)
    {
        int pad = Shell.S(14), gap = Shell.S(10);
        int y = Title.Length > 0 ? Shell.S(44) : pad;
        foreach (FRow r in rows)
        {
            int n = r.Items.Length, rh = Shell.S(r.H);
            int iw = (w - 2 * pad - gap * (n - 1)) / n;
            if (r.MaxW > 0 && n == 1) iw = Math.Min(iw, Shell.S(r.MaxW));
            for (int i = 0; i < n; i++) r.Items[i].SetBounds(pad + i * (iw + gap), y, iw, rh);
            y += rh + gap;
        }
        SetBounds(Left, Top, w, Math.Max(Shell.S(60), y - gap + pad));
    }
}

class FlowPage : SmoothScrollPanel
{
    readonly List<FlowCard> cards = new List<FlowCard>();
    public FlowPage() { BackColor = Theme.Bg; AutoScrollMargin = new Size(0, Shell.S(20)); }
    public FlowCard Card(string title) { FlowCard c = new FlowCard(title); cards.Add(c); Controls.Add(c); return c; }
    public void Clear() { foreach (FlowCard c in cards) { Controls.Remove(c); c.Dispose(); } cards.Clear(); }
    public void Relayout()
    {
        if (cards.Count == 0 || ClientSize.Width < 120) return;
        int w = ClientSize.Width - Shell.S(4), gap = Shell.S(14), y = 0, off = AutoScrollPosition.Y;
        foreach (FlowCard c in cards) { if (c.Hidden) continue; c.LayoutTo(w); c.Location = new Point(0, y + off); y += c.Height + gap; }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }
}

// ---- navigation model
sealed class NavPage
{
    public string Id = "", Title = "", Hint = "", Group = "", Parent = "", Keys = "";
    public string Badge = "";      // small text at the right of the sidebar entry (for example "17/19")
    public bool Hidden;            // reachable (search, tiles, Back) but not listed in the sidebar
    public bool Embedded;          // built from a PWindow form, rebuilt each visit
    public bool NoCache;           // a normal page that is rebuilt on every visit (it reads live state)
    public Func<Control> Build;
}
sealed class NavGroup { public string Title = ""; public string Id = ""; public List<NavPage> Pages = new List<NavPage>(); public float Open; }
sealed class SearchEntry { public string Title = "", Hint = "", Keys = ""; public Action Run; }

// Hosts one embedded tool form; follows the window size.
class EmbedHost : SmoothScrollPanel
{
    readonly PWindow form;
    public PWindow Form { get { return form; } }
    public EmbedHost(PWindow f)
    {
        form = f; BackColor = Theme.Bg; SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        // Build at the form's design size first. Open() assigns the real host bounds immediately afterwards;
        // starting at Panel's default 150x150 size would needlessly scale the form down and back up.
        Size = f.Size;
        // SmoothScrollPanel scrolls with the wheel and hides the white native bars (only matters on a screen too small for the tool)
        f.EmbedInto(this);
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); if (form != null && !form.IsDisposed) form.Fit(this); }
}

// ---- sidebar: logo, search, and collapsible categories with their pages
class ShellNav : Control
{
    public List<NavGroup> Groups = new List<NavGroup>();
    public string Selected = "", Version = "";
    public event Action<NavPage> PageClick; public event Action<NavGroup> GroupClick; public event Action SearchClick;
    sealed class Hit { public Rectangle R; public NavGroup G; public NavPage P; public int Kind; }
    readonly List<Hit> hits = new List<Hit>(); Hit hover;
    public ShellNav()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card; Cursor = Cursors.Default;
    }
    public NavGroup GroupOf(string pageId) { foreach (NavGroup g in Groups) foreach (NavPage p in g.Pages) if (p.Id == pageId) return g; return null; }
    public void Expand(NavGroup target, bool animate)
    {
        float[] from = new float[Groups.Count], to = new float[Groups.Count];
        for (int i = 0; i < Groups.Count; i++) { from[i] = Groups[i].Open; to[i] = Groups[i] == target ? 1f : 0f; }
        Motion.Run(animate ? 240 : 0, delegate(float t) { for (int i = 0; i < Groups.Count; i++) Groups[i].Open = from[i] + (to[i] - from[i]) * t; Invalidate(); }, null);
    }
    Hit At(Point p) { for (int i = hits.Count - 1; i >= 0; i--) if (hits[i].R.Contains(p)) return hits[i]; return null; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        Hit h = At(e.Location);
        if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { if (hover != null) { hover = null; Invalidate(); } base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        Hit h = e.Button == MouseButtons.Left ? At(e.Location) : null;
        if (h != null)
        {
            if (h.Kind == 3) { if (SearchClick != null) SearchClick(); }
            else if (h.Kind == 1) { if (GroupClick != null) GroupClick(h.G); }
            else if (h.Kind == 2) { if (PageClick != null) PageClick(h.P); }
        }
        base.OnMouseUp(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float k = Shell.K; int w = Width; hits.Clear();
        g.Clear(Theme.Card);
        using (Pen line = new Pen(Theme.Line, 1f)) g.DrawLine(line, w - 1, 0, w - 1, Height);
        // logo
        Theme.Sparkle(g, new RectangleF(22 * k, 22 * k, 30 * k, 30 * k), Theme.Low, Theme.Accent, true);
        using (Font f = Ui.Semi(13f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString("CUTETOOL", f, b, 60 * k, 20 * k);
        using (Font f = Ui.Reg(8f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(Version.Length > 0 ? "v" + Version : "performance control", f, b, 62 * k, 43 * k);
        // search pill
        Rectangle sr = new Rectangle((int)(14 * k), (int)(70 * k), w - (int)(28 * k), (int)(36 * k));
        hits.Add(new Hit { R = sr, Kind = 3 });
        bool sh = hover != null && hover.Kind == 3;
        using (GraphicsPath p = Theme.Round(sr, 10 * k))
        {
            using (SolidBrush b = new SolidBrush(sh ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p);
            using (Pen pen = new Pen(sh ? Theme.Accent : Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        using (Pen mag = new Pen(Theme.Muted, 1.6f * k))
        {
            float mx = sr.X + 13 * k, my = sr.Y + sr.Height / 2f - 6 * k;
            g.DrawEllipse(mag, mx, my, 9 * k, 9 * k); g.DrawLine(mag, mx + 8 * k, my + 8 * k, mx + 12 * k, my + 12 * k);
        }
        using (Font f = Ui.Reg(9f)) using (SolidBrush b = new SolidBrush(Theme.Muted))
        {
            StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center;
            g.DrawString("Search", f, b, new RectangleF(sr.X + 32 * k, sr.Y, sr.Width, sr.Height), sf);
        }
        Rectangle chip = new Rectangle(sr.Right - (int)(52 * k), sr.Y + (int)(8 * k), (int)(42 * k), (int)(20 * k));
        using (GraphicsPath p = Theme.Round(chip, 6 * k)) using (Pen pen = new Pen(Theme.Line, 1f)) g.DrawPath(pen, p);
        using (Font f = Ui.Reg(7.5f)) using (SolidBrush b = new SolidBrush(Theme.Muted))
        {
            StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
            g.DrawString("Ctrl K", f, b, chip, sf);
        }
        // categories
        int y = (int)(122 * k), rowH = (int)(36 * k), itemH = (int)(32 * k);
        foreach (NavGroup grp in Groups)
        {
            bool active = GroupOf(Selected) == grp;
            Rectangle hr = new Rectangle((int)(10 * k), y, w - (int)(20 * k), rowH);
            hits.Add(new Hit { R = hr, G = grp, Kind = 1 });
            bool hh = hover != null && hover.Kind == 1 && hover.G == grp;
            if (active) using (GraphicsPath p = Theme.Round(hr, 9 * k)) using (SolidBrush b = new SolidBrush(Color.FromArgb(34, Theme.Accent))) g.FillPath(b, p);
            if (hh) using (GraphicsPath p = Theme.Round(hr, 9 * k)) using (SolidBrush b = new SolidBrush(Color.FromArgb(70, Theme.PanelHi))) g.FillPath(b, p);
            using (Font f = Ui.Semi(9.5f)) using (SolidBrush b = new SolidBrush(active ? Theme.Accent2 : (hh ? Theme.Text : Theme.Muted)))
            {
                StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center;
                g.DrawString(grp.Title, f, b, new RectangleF(hr.X + 14 * k, hr.Y, hr.Width - 40 * k, hr.Height), sf);
            }
            // chevron turns from right-pointing to down-pointing as the group opens
            float cx = hr.Right - 18 * k, cy = hr.Y + hr.Height / 2f, d = 3.6f * k;
            using (Pen cp = new Pen(active ? Theme.Accent2 : Theme.Muted, 1.6f * k))
            {
                cp.StartCap = LineCap.Round; cp.EndCap = LineCap.Round; cp.LineJoin = LineJoin.Round;
                GraphicsState cs = g.Save(); g.TranslateTransform(cx, cy); g.RotateTransform(90f * grp.Open);
                g.DrawLines(cp, new PointF[] { new PointF(-d * 0.5f, -d), new PointF(d * 0.5f, 0), new PointF(-d * 0.5f, d) });
                g.Restore(cs);
            }
            y += rowH;
            int count = 0; foreach (NavPage pg in grp.Pages) if (!pg.Hidden) count++;
            int vis = (int)(count * itemH * grp.Open);
            if (vis > 0)
            {
                GraphicsState st = g.Save(); g.SetClip(new Rectangle(0, y, w - 1, vis));
                int iy = y;
                foreach (NavPage pg in grp.Pages)
                {
                    if (pg.Hidden) continue;
                    Rectangle ir = new Rectangle((int)(20 * k), iy + (int)(1 * k), w - (int)(36 * k), itemH - (int)(2 * k));
                    if (grp.Open > 0.6f) hits.Add(new Hit { R = ir, P = pg, Kind = 2 });
                    bool sel = pg.Id == Selected;
                    bool ph = hover != null && hover.Kind == 2 && hover.P == pg;
                    if (sel)
                    {
                        using (GraphicsPath p = Theme.Round(ir, 8 * k)) using (SolidBrush b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
                        using (GraphicsPath bar = Theme.Round(new RectangleF(ir.X + 1 * k, ir.Y + 7 * k, 3 * k, ir.Height - 14 * k), 1.5f * k)) using (SolidBrush b = new SolidBrush(Theme.Accent2)) g.FillPath(b, bar);
                    }
                    else if (ph) using (GraphicsPath p = Theme.Round(ir, 8 * k)) using (SolidBrush b = new SolidBrush(Color.FromArgb(90, Theme.PanelHi))) g.FillPath(b, p);
                    int al = (int)(255 * Math.Min(1f, grp.Open * 1.4f));
                    using (Font f = Ui.Reg(9.25f)) using (SolidBrush b = new SolidBrush(Color.FromArgb(al, sel ? Theme.Text : (ph ? Theme.Text : Theme.Muted))))
                    {
                        StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
                        float bw = pg.Badge.Length > 0 ? 54 * k : 0;
                        g.DrawString(pg.Title, f, b, new RectangleF(ir.X + 16 * k, ir.Y, ir.Width - 20 * k - bw, ir.Height), sf);
                        if (pg.Badge.Length > 0)
                        {
                            StringFormat bf = new StringFormat(sf); bf.Alignment = StringAlignment.Far;
                            using (Font bfnt = Ui.Reg(8f)) using (SolidBrush bb = new SolidBrush(Color.FromArgb(al, Theme.Accent))) g.DrawString(pg.Badge, bfnt, bb, new RectangleF(ir.Right - 12 * k - 50 * k, ir.Y, 50 * k, ir.Height), bf);
                        }
                    }
                    iy += itemH;
                }
                g.Restore(st);
            }
            y += vis + (int)(2 * k);
        }
    }
}

// ---- top bar: Back arrow, breadcrumb, page title, window buttons
class ShellBar : Control
{
    public string Crumb = "", Title = "", Sub = "";
    float back;                      // 0..1: how far the Back arrow has slid in
    bool canBack; int hover;         // 1 back, 2 min, 3 close
    public event Action BackClick, MinClick, CloseClick;
    public ShellBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
    }
    public bool CanBack
    {
        get { return canBack; }
        set { if (value == canBack) return; canBack = value; float from = back, to = value ? 1f : 0f; Motion.Run(200, delegate(float t) { back = from + (to - from) * t; Invalidate(); }, null); }
    }
    Rectangle BackRect { get { int s = Shell.S(38); return new Rectangle(Shell.S(22), (Height - s) / 2, s, s); } }
    Rectangle CloseRect { get { int s = Shell.S(32); return new Rectangle(Width - s - Shell.S(18), (Height - s) / 2, s, s); } }
    Rectangle MinRect { get { Rectangle c = CloseRect; return new Rectangle(c.X - c.Width - Shell.S(4), c.Y, c.Width, c.Height); } }
    int Hit(Point p) { if (canBack && BackRect.Contains(p)) return 1; if (CloseRect.Contains(p)) return 3; if (MinRect.Contains(p)) return 2; return 0; }
    protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != hover) { hover = h; Cursor = h != 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { if (hover != 0) { hover = 0; Invalidate(); } base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Hit(e.Location) == 0)
        {
            Form f = FindForm();
            if (e.Clicks == 2 && f != null) { f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; return; }
            Ui.ReleaseCapture(); Ui.SendMessage(f.Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        int h = e.Button == MouseButtons.Left ? Hit(e.Location) : 0;
        if (h == 1 && BackClick != null) BackClick(); else if (h == 2 && MinClick != null) MinClick(); else if (h == 3 && CloseClick != null) CloseClick();
        base.OnMouseUp(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; float k = Shell.K;
        g.Clear(Theme.Bg);
        float tx = Shell.S(28) + Shell.S(50) * back;
        if (back > 0.01f)
        {
            Rectangle br = BackRect; int a = (int)(255 * back);
            using (GraphicsPath p = Theme.Round(br, 11 * k))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(a, hover == 1 ? Theme.PanelHi : Theme.Panel))) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(a, hover == 1 ? Theme.Accent : Theme.Line), 1f)) g.DrawPath(pen, p);
            }
            using (Pen ap = new Pen(Color.FromArgb(a, Theme.Text), 1.9f * k))
            {
                ap.StartCap = LineCap.Round; ap.EndCap = LineCap.Round; ap.LineJoin = LineJoin.Round;
                float cx = br.X + br.Width / 2f, cy = br.Y + br.Height / 2f, d = 6 * k;
                g.DrawLine(ap, cx + d, cy, cx - d, cy);
                g.DrawLines(ap, new PointF[] { new PointF(cx - d * 0.2f, cy - d * 0.8f), new PointF(cx - d, cy), new PointF(cx - d * 0.2f, cy + d * 0.8f) });
            }
        }
        if (Crumb.Length > 0) using (Font f = Ui.Semi(7.75f)) using (SolidBrush b = new SolidBrush(Theme.Accent2)) g.DrawString(Crumb.ToUpperInvariant(), f, b, tx, 13 * k);
        using (Font f = Ui.Semi(15.5f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString(Title, f, b, tx - 1, 26 * k);
        if (Sub.Length > 0) using (Font f = Ui.Reg(8.75f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(Sub, f, b, tx, 56 * k);
        DrawWin(g, MinRect, hover == 2, false); DrawWin(g, CloseRect, hover == 3, true);
        using (Pen line = new Pen(Theme.Line, 1f)) g.DrawLine(line, Shell.S(24), Height - 1, Width - Shell.S(24), Height - 1);
    }
    void DrawWin(Graphics g, Rectangle r, bool hot, bool close)
    {
        float k = Shell.K;
        if (hot) using (GraphicsPath p = Theme.Round(r, 9 * k)) using (SolidBrush b = new SolidBrush(close ? Color.FromArgb(150, 214, 96, 120) : Theme.PanelHi)) g.FillPath(b, p);
        using (Pen pen = new Pen(hot ? Theme.Text : Theme.Muted, 1.5f * k))
        {
            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, d = 4.5f * k;
            if (close) { g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d); g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d); }
            else g.DrawLine(pen, cx - d, cy + d * 0.6f, cx + d, cy + d * 0.6f);
        }
    }
}

// ---- page switch: a snapshot of the old and new page cross-fades while the new one slides in
class TransitionLayer : Control
{
    public Bitmap From, To; public float T; public int Dir = 1;
    public TransitionLayer() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); BackColor = Theme.Bg; Visible = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.Clear(Theme.Bg);
        int slide = Shell.S(18);
        if (From != null) Shell.Alpha(g, From, (int)(-Dir * slide * 0.4f * T), 0, 1f - Math.Min(1f, T * 1.7f));
        if (To != null) Shell.Alpha(g, To, (int)(Dir * slide * (1f - T)), 0, Math.Max(0f, (T - 0.15f) / 0.85f));
    }
}

// ---- Ctrl+K: jump to any page or run a common action
class SearchPane : Control
{
    readonly TextBox box = new TextBox();
    List<SearchEntry> all = new List<SearchEntry>(), found = new List<SearchEntry>(); int sel;
    public event Action<SearchEntry> Chosen; public event Action Closed;
    public SearchPane()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        BackColor = Theme.Card; Visible = false;
        box.BorderStyle = BorderStyle.None; box.BackColor = Theme.Panel; box.ForeColor = Theme.Text; box.Font = Ui.Reg(12f);
        box.TextChanged += delegate { Filter(); };
        box.KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { sel = Math.Min(found.Count - 1, sel + 1); Invalidate(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Up) { sel = Math.Max(0, sel - 1); Invalidate(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter) { Pick(sel); e.Handled = true; e.SuppressKeyPress = true; }
        };
        Controls.Add(box);
    }
    public void SetEntries(List<SearchEntry> e) { all = e; }
    public void Open(Rectangle area)
    {
        Visible = true; box.Text = ""; Filter(); Place(area); BringToFront(); box.Focus();
    }
    public void Close() { if (!Visible) return; Visible = false; if (Closed != null) Closed(); }
    void Place(Rectangle area)
    {
        int w = Math.Min(Shell.S(600), area.Width - Shell.S(40)), h = Shell.S(78) + Math.Max(1, Math.Min(8, found.Count)) * Shell.S(44) + Shell.S(10);
        SetBounds(area.X + (area.Width - w) / 2, area.Y + Shell.S(70), w, h);
        box.SetBounds(Shell.S(54), Shell.S(24), Width - Shell.S(78), Shell.S(28));
    }
    void Filter()
    {
        string q = box.Text.Trim().ToLowerInvariant(); found = new List<SearchEntry>(); sel = 0;
        string[] words = q.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        List<SearchEntry> starts = new List<SearchEntry>(), rest = new List<SearchEntry>();
        foreach (SearchEntry s in all)
        {
            string hay = (s.Title + " " + s.Hint + " " + s.Keys).ToLowerInvariant(); bool ok = true;
            foreach (string w in words) if (hay.IndexOf(w, StringComparison.Ordinal) < 0) { ok = false; break; }
            if (!ok) continue;
            if (words.Length == 0 || s.Title.ToLowerInvariant().StartsWith(words[0])) starts.Add(s); else rest.Add(s);
        }
        found.AddRange(starts); found.AddRange(rest);
        if (found.Count > 8) found.RemoveRange(8, found.Count - 8);
        if (Parent != null) Place(Parent.ClientRectangle);
        Invalidate();
    }
    void Pick(int i) { if (i < 0 || i >= found.Count) return; SearchEntry s = found[i]; Close(); if (Chosen != null) Chosen(s); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = (e.Y - Shell.S(78)) / Shell.S(44);
        if (e.Y >= Shell.S(78) && i >= 0 && i < found.Count && i != sel) { sel = i; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        int i = (e.Y - Shell.S(78)) / Shell.S(44);
        if (e.Button == MouseButtons.Left && e.Y >= Shell.S(78)) Pick(i);
        base.OnMouseUp(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; float k = Shell.K;
        g.Clear(Theme.Bg);
        using (GraphicsPath p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 14 * k))
        {
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            using (Pen pen = new Pen(Theme.Accent, 1.2f)) g.DrawPath(pen, p);
        }
        Rectangle ir = new Rectangle(Shell.S(14), Shell.S(14), Width - Shell.S(28), Shell.S(48));
        using (GraphicsPath p = Theme.Round(ir, 10 * k)) using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p);
        using (Pen mag = new Pen(Theme.Accent2, 1.7f * k)) { float mx = ir.X + 15 * k, my = ir.Y + ir.Height / 2f - 7 * k; g.DrawEllipse(mag, mx, my, 10 * k, 10 * k); g.DrawLine(mag, mx + 9 * k, my + 9 * k, mx + 13 * k, my + 13 * k); }
        if (found.Count == 0) using (Font f = Ui.Reg(9.5f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString("Nothing matches that.", f, b, Shell.S(24), Shell.S(84));
        for (int i = 0; i < found.Count; i++)
        {
            Rectangle r = new Rectangle(Shell.S(10), Shell.S(78) + i * Shell.S(44), Width - Shell.S(20), Shell.S(42));
            if (i == sel) using (GraphicsPath p = Theme.Round(r, 9 * k)) using (SolidBrush b = new SolidBrush(Theme.PanelHi)) g.FillPath(b, p);
            StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            using (Font f = Ui.Semi(9.75f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString(found[i].Title, f, b, new RectangleF(r.X + 14 * k, r.Y + 4 * k, r.Width - 120 * k, 20 * k), sf);
            using (Font f = Ui.Reg(8.25f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(found[i].Hint, f, b, new RectangleF(r.X + 14 * k, r.Y + 22 * k, r.Width - 28 * k, 18 * k), sf);
            if (i == sel) using (Font f = Ui.Reg(8f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) { StringFormat rs = new StringFormat(); rs.Alignment = StringAlignment.Far; g.DrawString("Enter", f, b, new RectangleF(r.X, r.Y + 4 * k, r.Width - 14 * k, 20 * k), rs); }
        }
    }
}

// ---- the window
class Hud : Form, IMessageFilter
{
    readonly TrayApp app;
    VButton bAuto, bLow, bDesk, bClose, bReport, bBoost, bTimer, bEq, bRpcHome, bRpcTab, bTray;
    RpcPreview preview; Label footer, rpcStatus;
    readonly Dictionary<string, VButton> toolBtns = new Dictionary<string, VButton>();
    readonly Dictionary<string, NavPage> pages = new Dictionary<string, NavPage>();
    readonly Dictionary<string, Control> cache = new Dictionary<string, Control>();
    readonly List<NavGroup> groups = new List<NavGroup>();
    readonly List<SearchEntry> entries = new List<SearchEntry>();
    readonly Stack<string> history = new Stack<string>();
    ShellNav nav; ShellBar bar; Panel host; TransitionLayer layer; SearchPane search; ScrollRail rail;
    Control current; string currentId = "";
    string version = "";
    public DateTime HiddenAt = DateTime.MinValue;
    DateTime shownAt = DateTime.MinValue, lastNav = DateTime.MinValue; int navDepth;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    static bool OwnWindowInFront()
    {
        try { uint pid; IntPtr fg = GetForegroundWindow(); if (fg == IntPtr.Zero) return false; GetWindowThreadProcessId(fg, out pid); return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id; }
        catch { return false; }
    }
    public bool Minimised { get { return WindowState == FormWindowState.Minimized; } }
    public string LastError = "";   // set when a page could not be built (checked by the CI UI test)

    public Hud(TrayApp a)
    {
        app = a;
        using (Graphics g0 = Graphics.FromHwnd(IntPtr.Zero)) Shell.K = Math.Max(1f, g0.DpiX / 96f);
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = true; StartPosition = FormStartPosition.Manual; Text = "CUTETOOL";
        BackColor = Theme.Bg; ForeColor = Theme.Text; KeyPreview = true; AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        try { version = File.ReadAllText(Path.Combine(Config.Root, @"PUPPYTOOL\version.txt")).Trim(); } catch { }
        try { Icon = Icon.FromHandle(Theme.SparkleBitmap(64, Theme.Low, Theme.Accent).GetHicon()); } catch { }
        Rectangle work = Screen.PrimaryScreen.WorkingArea;
        // wide enough for the widest embedded tool (Interrupt affinity, 1120 design px) so no page ever has to resize the window
        int w = Math.Min(Shell.S(1480), work.Width - 32), h = Math.Min(Shell.S(940), work.Height - 32);
        ClientSize = new Size(w, h); MinimumSize = new Size(Math.Min(Shell.S(940), w), Math.Min(Shell.S(620), h));

        nav = new ShellNav(); nav.Version = version; bar = new ShellBar(); host = new Panel(); host.BackColor = Theme.Bg;
        layer = new TransitionLayer(); search = new SearchPane();
        rail = new ScrollRail(); rail.Find = delegate { return FindScroller(current); };
        Controls.Add(host); Controls.Add(bar); Controls.Add(nav); Controls.Add(rail); Controls.Add(search);
        host.Controls.Add(layer); layer.BringToFront();

        grip = new Grip(); Controls.Add(grip); grip.BringToFront();
        BuildPages();
        nav.Groups = groups;
        nav.PageClick += delegate(NavPage p) { Go(p.Id); };
        nav.GroupClick += delegate(NavGroup gr) { if (nav.GroupOf(currentId) != gr) { NavPage first = gr.Pages.Count > 0 ? gr.Pages[0] : null; if (first != null) Go(first.Id); } else nav.Expand(gr, true); };
        nav.SearchClick += delegate { OpenSearch(); };
        bar.BackClick += delegate { Back(); };
        bar.MinClick += delegate { WindowState = FormWindowState.Minimized; };
        bar.CloseClick += delegate { HideHud(); };
        search.SetEntries(entries);
        search.Chosen += delegate(SearchEntry s) { if (s.Run != null) s.Run(); };
        search.Closed += delegate { if (current != null) current.Focus(); };

        // The HUD hides when you click another program. It must NOT hide because one of CuteTool's own windows or dialogs took the focus
        // (a tool page being built, the GitHub-updates page, a message box): that was the "GitHub updates closes CuteTool" bug.
        Deactivate += delegate { if (WindowState != FormWindowState.Minimized && !(current is EmbedHost) && !search.Visible && Visible && navDepth == 0 && (DateTime.Now - shownAt).TotalMilliseconds > 600 && (DateTime.Now - lastNav).TotalMilliseconds > 900 && !OwnWindowInFront()) HideHud(); };
        KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.K) { OpenSearch(); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape && !search.Visible) { if (history.Count > 0) Back(); else HideHud(); e.Handled = true; }
            else if (e.Alt && e.KeyCode == Keys.Left) { Back(); e.Handled = true; }
            else if (!e.Control && !e.Alt && !(ActiveControl is TextBoxBase) && PageKey(e.KeyCode)) e.Handled = true;
        };
        cache["home"] = pages["home"].Build(); cache["rpc"] = pages["rpc"].Build();   // Refresh2 / RefreshRpc write to these
        LayoutShell();
        Go("home", false);
        if (app != null) PrewarmPerformance();
    }
    // Reads the slow Performance-page data (power settings, WMI device names) once, in the background, a few seconds after start,
    // so those pages open without waiting. Runs at low priority and only once per process.
    static bool prewarmed;
    static void PrewarmPerformance()
    {
        if (prewarmed) return; prewarmed = true;
        try
        {
            Thread t = new Thread(delegate()
            {
                try { Thread.Sleep(4000); PowerForm.Prewarm(); SystemTools.Prewarm(); } catch { }
            });
            t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; t.Name = "perf-prewarm"; t.Start();
        }
        catch { }
    }

    // ---- page registry
    NavGroup Group(string id, string title) { NavGroup g = new NavGroup(); g.Id = id; g.Title = title; groups.Add(g); return g; }
    NavPage Page(NavGroup g, string id, string title, string hint, string keys, Func<Control> build)
    {
        NavPage p = new NavPage(); p.Id = id; p.Title = title; p.Hint = hint; p.Keys = keys; p.Build = build; p.Group = g.Title;
        g.Pages.Add(p); pages[id] = p; return p;
    }
    NavPage Tool(NavGroup g, string id, string title, string hint, string keys, Func<PWindow> make, string parent)
    {
        NavPage p = Page(g, id, title, hint, keys, null); p.Embedded = true; p.Hidden = parent.Length > 0; p.Parent = parent;
        p.Build = delegate
        {
            PWindow f = make(); EmbedHost eh = new EmbedHost(f);
            f.Completed += delegate { if (currentId == id) Back(); };
            return eh;
        };
        return p;
    }
    void BuildPages()
    {
        NavGroup home = Group("home", "Home");
        Page(home, "home", "Dashboard", "Power mode, game automation and quick actions", "controls modes thread boost timer music eq", BuildHome);
        Page(home, "welcome", "Welcome", "Four steps to set up CuteTool", "welcome setup first run start look games discord", delegate { return new WelcomePage(delegate(string id) { Go(id); }); }).NoCache = true;

        NavGroup opt = Group("optimize", "Optimize");
        Page(opt, "tweaks", "Windows tweaks", "Privacy, Explorer, sign-in and background settings: status, switch, undo", "tweaks optimize privacy telemetry ai copilot services registry policies status undo recommended", delegate { return new TweaksPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(opt, "tweak-history", "Tweak history", "Every change from the tweaks list, with undo", "history undo revert tweaks batch log", delegate { return new TweakHistoryPage(); }).NoCache = true;

        NavGroup perf = Group("perf", "Performance");
        Tool(perf, "power", "Power plans", "Every Windows power setting in plain words", "power plan cpu boost", delegate { return new PowerForm(); }, "");
        Tool(perf, "scheduler", "CPU scheduler", "Processor sets and masks", "cores e-cores affinity cpu set", delegate { return SystemTools.NewScheduler(); }, "");
        Tool(perf, "interrupts", "Interrupt affinity", "MSI and device CPU policy", "msi irq device affinity", delegate { return SystemTools.NewInterrupts(); }, "");
        Page(perf, "diagnostics", "Diagnostics", "Latency, scan, thread log, timer test, match history", "dpc isr latency intelligence thread director timer diary", BuildDiagnostics);
        Tool(perf, "latency", "DPC / ISR latency", "Per-driver execution time and CPU map", "dpc isr stutter", delegate { return new LatencyForm(app); }, "diagnostics");
        Tool(perf, "intelligence", "CuteTool Intelligence", "System scan and recommendations", "scan advice", delegate { return new IntelligenceForm(app); }, "diagnostics");

        NavGroup disp = Group("monitor", "Display");
        Page(disp, "display", "Display profiles", "Display profiles: ready-made EDID / DisplayID profiles with automatic rollback", "monitor resolution refresh edid displayid cru manager", delegate { return new DisplayPage(this, app); }).NoCache = true;
        Page(disp, "cru", "Display editor", "CRU-style editor: resolutions, refresh rates, range limits, FreeSync and HDMI blocks", "cru custom resolution refresh rate edid displayid timing freesync hdmi range limits editor", delegate { return new CruPage(this, app); }).NoCache = true;
        Page(disp, "windisplay", "Scaling & modes", "Windows display settings: resolution, refresh rate, scaling, orientation, primary display, GPU scaling", "scaling dpi resolution refresh rate orientation primary monitor gpu scaling aspect stretch windows display", delegate { return new WinDisplayPage(this, app); }).NoCache = true;
        Page(disp, "desktopicons", "Desktop icons", "Save and restore icon positions", "desktop icons layout positions save restore resolution game scrambled", delegate { return new DesktopIconsPage(); }).NoCache = true;

        NavGroup hw = Group("hw", "Hardware");
        Tool(hw, "hardware", "Hardware Hub", "Specs, health checks, tuning, BIOS advisor", "gpu ram cpu temps bios advisor", delegate { HardwareForm.RunTool = delegate(string t) { app.Tool(t); }; return new HardwareForm(); }, "");
        Page(hw, "gpu", "NVIDIA & GPU", "Profiles, driver installer, Afterburner", "nvidia driver afterburner nvcleanstall inspector", BuildGpu);
        Page(hw, "firmware", "BIOS & firmware", "BIOS editor and hidden settings export", "bios scewin", BuildFirmware);
        Page(hw, "audio", "Audio", "Music EQ profile", "equalizer apo eq music", BuildAudio);

        NavGroup ap = Group("appearance", "Appearance");
        Page(ap, "look", "Looks", "Presets, live preview and accent colour", "appearance theme look preset accent colour color preview", delegate { return new LooksPage(this, app); }).NoCache = true;
        Page(ap, "colours", "Colours and windows", "Title bars, focus border, per-program rules, consoles, old tools", "window border focus rules terminal console regedit dark caption corner mica", delegate { return new WindowsPage(); });
        Page(ap, "cursors", "Cursors", "Cursor packs, per-cursor files and pointer size", "cursor pointer mouse pack ani cur size", delegate { return new CursorPage(this); }).NoCache = true;
        Page(ap, "sounds", "Sounds", "Every Windows event sound, packs, startup sound", "sound wav startup mute notification pack", delegate { return new SoundPage(this); }).NoCache = true;
        Page(ap, "icons", "Icons", "Desktop, folder, file-type and drive icons", "icon ico recycle bin this pc folder drive pack", delegate { return new IconPage(this); }).NoCache = true;
        Page(ap, "picker", "Colour picker", "Pick colours from the screen, palette and contrast check", "eyedropper colour color palette contrast hex", delegate { return new PalettePage(this); });
        Page(ap, "fonts", "Fonts and effects", "Fonts, animations, transparency and the 31 system colours", "font scrollbar animation transparency effects system colours cleartype", delegate { return new FontsPage(); });
        Page(ap, "wallpaper", "Wallpaper", "Per-monitor wallpaper, slideshow and time-of-day sets", "wallpaper background slideshow monitor image morning night", delegate { return new WallpaperPage(this); }).NoCache = true;
        Page(ap, "lock", "Lock screen", "Lock screen picture and sign-in blur", "lock screen sign in blur picture", delegate { return new LockPage(this); });
        Page(ap, "taskbar", "Taskbar", "Size, seconds, clock format, show-desktop corner", "taskbar size small large clock seconds format date time corner badges", delegate { return new TaskbarPage(); }).NoCache = true;
        Page(ap, "trayicons", "Tray icons", "Show or hide each taskbar corner icon", "tray icons overflow notification area hide show", delegate { return new TrayIconsPage(); }).NoCache = true;
        Tool(ap, "cuteshell", "CuteShell", "Taskbar, Start menu, Explorer, right-click menu", "taskbar start explorer menu", delegate { return new CuteShellForm(); }, "");

        NavGroup files = Group("files", "Files");
        Page(files, "hash", "Hash and unblock", "Check a download's hash, remove the internet mark", "hash sha256 md5 verify unblock zone identifier download", delegate { return new HashPage(); }).NoCache = true;
        Page(files, "rename", "Bulk rename", "Find and replace, regex, numbering, case, with a live preview", "rename regex number files batch", delegate { return new RenamePage(); }).NoCache = true;
        Page(files, "images", "Images", "Resize, convert and strip metadata", "image resize convert png jpg metadata exif", delegate { return new ImagePage(); }).NoCache = true;
        Page(files, "filelock", "What is using this file", "Which programs hold a file open", "locked file in use restart manager handle", delegate { return new LockPage2(); }).NoCache = true;
        Page(files, "movelink", "Move and link", "Move a big folder to another drive and leave a link", "move folder junction link drive game cache", delegate { return new MoveLinkPage(); }).NoCache = true;
        Page(files, "folders", "Folder views", "One view everywhere, navigation pane cleanup", "explorer view details navigation pane onedrive network linux", delegate { return new FoldersPage(); }).NoCache = true;
        Page(files, "context", "Right-click menu", "Copy path, Terminal here, New templates, Send to", "context menu copy path terminal new template send to", delegate { return new ContextPage(); }).NoCache = true;
        Page(files, "space", "Space map", "A map of what takes the space on a drive", "disk space treemap largest folders", delegate { return new SpacePage(); }).NoCache = true;
        Page(files, "dupes", "Duplicate finder", "Find identical files, keep the newest", "duplicate files copies hash recycle", delegate { return new DuplicatePage(); }).NoCache = true;
        Page(files, "downloads", "Archive downloads", "Move everything in Downloads to a folder named old on the Desktop", "downloads old archive move clean empty desktop folder", delegate { return new DownloadsArchivePage(); }).NoCache = true;

        NavGroup win = Group("windows", "Windows");
        Page(win, "power-timer", "Timers and keep awake", "Restart to BIOS, sleep and shutdown timer, keep awake", "bios uefi advanced startup sleep shutdown timer keep awake", delegate { return new PowerPage(); });
        Page(win, "signin", "Sign-in", "Lock screen and automatic sign-in", "sign in lock screen autologon password", delegate { return new SignInPage(); }).NoCache = true;
        Page(win, "behaviour", "Snap, recents and previews", "Window snapping, recent items, taskbar previews", "snap layouts recent jump list thumbnail preview shake", delegate { return new WindowBehaviourPage(); }).NoCache = true;
        Page(win, "winactions", "Window actions", "Keep on top, opacity, picture-in-picture, force close", "window pin top opacity transparent picture pip force close kill frozen", delegate { return new WinActionsPage(); }).NoCache = true;
        Page(win, "notify", "Notifications", "Per-app notification rules", "notifications banner silent off apps toast", delegate { return new NotificationsPage(); }).NoCache = true;

        NavGroup sys = Group("sys", "System");
        Tool(sys, "startup", "Startup", "Choose what starts with Windows", "autoruns", delegate { return SystemTools.NewAutoruns(); }, "");
        Page(sys, "apps", "Apps & tools", "Uninstaller, HWiNFO, Trinity", "uninstall hwinfo trinity", BuildApps);
        Page(sys, "uninstaller", "Uninstaller", "Remove apps with the registered uninstaller, then review leftovers", "uninstall remove apps leftovers cleanup", delegate { return new UninstallerPage(this, app); }).NoCache = true;
        Page(sys, "maintenance", "Maintenance", "Clean, check, repair, backup and logs", "clean dns repair backup restore logs manual", BuildMaintenance);
        Page(sys, "restore", "Restore points", "Create and roll back restore points", "restore point system restore rollback", delegate { return new RestorePage(); }).NoCache = true;
        Page(sys, "features", "Windows features", "Optional features such as .NET 3.5 and WSL", "dism optional features wsl dotnet hyper-v sandbox", delegate { return new FeaturesPage(); }).NoCache = true;

        NavGroup dev = Group("dev", "Developer");
        Page(dev, "env", "Path and variables", "Edit PATH and your environment variables safely", "path environment variables env", delegate { return new EnvPage(); }).NoCache = true;
        Page(dev, "hosts", "Hosts file", "Entries with switches and backups", "hosts dns block", delegate { return new HostsPage(); }).NoCache = true;
        Page(dev, "ports", "Port owners", "Which program listens on which port", "port netstat listening tcp udp", delegate { return new PortsPage(); }).NoCache = true;
        Page(dev, "regjump", "Registry jump", "Open Registry Editor at a key, favourites, export", "registry regedit favourites jump reg", delegate { return new RegistryPage(); }).NoCache = true;

        NavGroup play = Group("play", "Play");
        Page(play, "library", "Game library", "Steam, Epic, Riot and Prism games, play time", "games library steam epic riot prism minecraft launch play time sessions recap", delegate { return new GameLibraryPage(); }).NoCache = true;
        Page(play, "clips", "Clip organizer", "Sort NVIDIA, Medal and Game Bar clips by game", "clips medal nvidia shadowplay game bar recordings sort organize", delegate { return new ClipPage(); }).NoCache = true;
        Page(play, "streamer", "Streamer privacy mode", "Hide icons, silence popups and mask Discord", "streamer privacy stream obs share screen hide icons notifications", delegate { return new StreamerPage(); }).NoCache = true;
        NavGroup dc = Group("discord", "Discord");
        Page(dc, "rpc-extras", "Presence extras", "Away status, rotating lines, profiles, conflict helper", "discord rpc afk away rotate profile placeholder conflict riot", delegate { return new RpcExtrasPage(app); }).NoCache = true;
        Page(dc, "discord-input", "Discord input", "Part of Thread boost: pause Discord's keyboard and mouse watcher thread while you play", "discord input thread keybind overlay push to talk suspend pause polling", delegate { return new DiscordInputPage(app); }).NoCache = true;
        Page(dc, "rpc", "Rich Presence", "Status, preview and one-time setup", "discord rpc presence", BuildRpc);
        Tool(dc, "rpc-edit", "Customize presence", "Title, details, timer and buttons", "discord application id timer", delegate { return app.NewRpcEditor(); }, "rpc");

        NavGroup ct = Group("cutetool", "CuteTool");
        Page(ct, "packs", "Settings packs", "Add your own switches from a JSON file", "packs json registry tweaks custom settings", delegate { return new PacksPage(); }).NoCache = true;
        Page(ct, "cutetool", "Settings & updates", "Games, tray, GitHub updates, rollback", "update github rollback exit", BuildCuteTool);
        Tool(ct, "games", "Games & apps", "Which programs are games, what closes while you play", "games close list", delegate { return app.NewGamesEditor(); }, "cutetool");
        Tool(ct, "tray", "Tray customization", "Media bar, sensors and placement", "taskbar widget sensors", delegate { return new TrayForm(); }, "cutetool");
        Tool(ct, "updates", "GitHub updates", "Version, token and update check", "update token", delegate { return new GitHubForm(app); }, "cutetool");

        // quick actions in search (they run, they don't navigate)
        string[][] acts = new string[][] {
            new string[] { "clean", "Clean temporary files", "temporary files and caches", "temp cache junk" },
            new string[] { "dns", "Flush DNS cache", "network name cache", "network" },
            new string[] { "check", "Check CuteOS", "verify applied configuration", "verify" },
            new string[] { "repair", "Repair CuteOS", "re-apply supported settings", "fix" },
            new string[] { "backup", "Create backup", "settings, Hub, curves, GPU, plans, BIOS", "" },
            new string[] { "restore", "Restore backup", "checked, pick what to restore", "" },
            new string[] { "screenshot", "Screenshot", "capture the screen", "snip" },
            new string[] { "timertest", "Timer test", "measure timer behaviour", "timer resolution" },
            new string[] { "boostlog", "Thread Director log", "thread placement and history", "thread boost" },
            new string[] { "logs", "Open CuteOS data folder", "logs and settings", "log" },
            new string[] { "manual", "Open CuteOS Manual", "documentation folder", "docs help" }
        };
        foreach (NavGroup g in groups)
            foreach (NavPage p in g.Pages)
            {
                SearchEntry se = new SearchEntry(); string pid = p.Id; se.Title = p.Title; se.Hint = g.Title + "  ·  " + p.Hint; se.Keys = p.Keys; se.Run = delegate { Go(pid); }; entries.Add(se);
            }
        foreach (string[] a in acts)
        {
            SearchEntry se = new SearchEntry(); string id = a[0]; se.Title = a[1]; se.Hint = "Action  ·  " + a[2]; se.Keys = a[3]; se.Run = delegate { app.Action(id); }; entries.Add(se);
        }
    }

    // ---- tiles
    VButton Tile(string text, string sub, EventHandler click)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub ?? ""; if (click != null) b.Click += click; return b;
    }
    VButton Sw(string text, string sub, EventHandler click) { VButton b = Tile(text, sub, click); b.Toggle = true; return b; }
    VButton Act(string text, string sub, string id) { return Tile(text, sub, delegate { app.Action(id); }); }
    VButton Tl(string id, string text, string sub) { VButton b = Tile(text, sub, delegate { app.Tool(id); }); b.Tag = sub; toolBtns[id] = b; return b; }
    VButton Link(string text, string sub, string pageId) { return Tile(text, sub, delegate { Go(pageId); }); }
    Label Note(string text) { Label l = new Label(); l.Text = text; l.Font = Ui.Reg(8.75f); l.ForeColor = Theme.Muted; l.BackColor = Color.Transparent; l.AutoSize = false; return l; }

    Control BuildHome()
    {
        FlowPage p = new FlowPage();
        bAuto = Tile("Automatic", "game-aware", delegate { app.SetMode("Auto"); });
        bLow = Tile("Low latency", "gaming", delegate { app.SetMode("LowLatency"); });
        bDesk = Tile("Desktop", "everyday", delegate { app.SetMode("Desktop"); });
        bLow.Dot = Theme.Low; bDesk.Dot = Theme.Desk;
        p.Card("POWER MODE").Add(104, bAuto, bLow, bDesk);
        TweakDash.AddCards(p, delegate(string id) { Go(id); });
        bBoost = Sw("Thread boost", "game scheduling", delegate { app.ToggleBoost(); });
        bClose = Sw("Background apps", "close / lower apps", delegate { app.ToggleClose(); });
        bReport = Sw("Match report", "capture performance", delegate { app.ToggleReport(); });
        bTimer = Sw("Timer resolution", "game timer", delegate { app.ToggleTimer(); });
        bEq = Sw("Music EQ", "desktop listening profile", delegate { app.Action("eq"); });
        bRpcHome = Sw("Discord presence", "CuteOS Rich Presence", delegate { app.ToggleRpc(); });
        p.Card("GAMING AUTOMATION").Add(52, bBoost, bClose).Add(52, bReport, bTimer).Add(52, bEq, bRpcHome);
        p.Card("QUICK ACTIONS").Add(50, Act("Clean temporary files", "temporary files and caches", "clean"), Act("Flush DNS cache", "network name cache", "dns"))
            .Add(50, Act("Check CuteOS", "verify applied configuration", "check"), Act("Repair CuteOS", "re-apply supported settings", "repair"));
        bTray = Tile("Tray customization", "media bar, sensors and placement", delegate { Go("tray"); });
        p.Card("TASKBAR EXPERIENCE").Add(50, bTray);
        footer = new Label(); footer.Font = Ui.Reg(8.5f); footer.ForeColor = Theme.Muted; footer.BackColor = Color.Transparent; footer.AutoSize = false;
        p.Card("LAST ACTIVITY").Add(36, footer);
        return p;
    }
    Control BuildDiagnostics()
    {
        FlowPage p = new FlowPage();
        p.Card("LATENCY & SCAN").Add(50, Link("DPC / ISR latency", "per-driver execution and CPU map", "latency"), Link("CuteTool Intelligence", "system scan and recommendations", "intelligence"));
        p.Card("GAME BEHAVIOUR").Add(50, Act("Thread Director log", "thread placement and history", "boostlog"), Act("Timer test", "measure timer behaviour", "timertest"))
            .Add(50, Act("Match diary", "compare saved match results", "diary"), Link("Game settings", "games and background app rules", "games"));
        return p;
    }
    Control BuildGpu()
    {
        FlowPage p = new FlowPage();
        p.Card("PROFILES").Add(50, Tl("nvprofile", "NVIDIA profile", "re-import CuteOS profile"), Tl("nvpi", "Profile Inspector", "advanced driver profiles"), Tl("nvtoolkit", "NvToolKit", "driver utilities"));
        p.Card("DRIVER & TUNING").Add(50, Tl("nvclean", "NVCleanstall", "custom driver installer"), Act("Bare driver installer", "lean NVIDIA display driver", "driver"), Tl("afterburner", "Afterburner", "GPU tuning and fan curves"));
        return p;
    }
    Control BuildFirmware()
    {
        FlowPage p = new FlowPage();
        p.Card("BIOS & FIRMWARE").Add(50, Tl("biosedit", "BIOS Editor", "firmware settings utility"), Tl("scewin", "SCEWIN export", "export hidden BIOS settings"));
        return p;
    }
    Control BuildAudio()
    {
        FlowPage p = new FlowPage();
        p.Card("MUSIC EQ").Add(50, Act("Music EQ setup", "install or re-attach audio profile", "eqsetup"));
        return p;
    }
    Control BuildApps()
    {
        FlowPage p = new FlowPage();
        p.Card("APPLICATIONS").Add(50, Tl("hwinfo", "HWiNFO", "hardware sensors"), Tl("trinity", "Trinity", "art finder"), Link("Advanced Uninstaller", "remove apps and review leftovers", "uninstaller"));
        return p;
    }
    Control BuildMaintenance()
    {
        FlowPage p = new FlowPage();
        p.Card("CLEAN & REPAIR").Add(50, Act("Clean temporary files", "temporary files and caches", "clean"), Act("Flush DNS cache", "network name cache", "dns"))
            .Add(50, Act("Check CuteOS", "verify applied configuration", "check"), Act("Repair CuteOS", "re-apply supported settings", "repair"));
        p.Card("BACKUP").Add(50, Act("Create backup", "settings, Hub, curves, GPU, plans, BIOS", "backup"), Act("Restore backup", "checked, pick what to restore", "restore"));
        p.Card("DATA & HELP").Add(50, Act("Logs & data", "open CuteOS data folder", "logs"), Act("CuteOS Manual", "open documentation folder", "manual"));
        return p;
    }
    Control BuildRpc()
    {
        FlowPage p = new FlowPage();
        bRpcTab = Sw("Discord RPC", "toggle your CUTEOS presence", delegate { app.ToggleRpc(); });
        rpcStatus = Note("Not connected.");
        p.Card("DISCORD RICH PRESENCE").Add(58, bRpcTab, Link("Customize", "edit title, details and buttons", "rpc-edit"), Link("Presence extras", "away, rotating lines, profiles", "rpc-extras")).Add(30, rpcStatus);
        preview = new RpcPreview();
        p.Card("LIVE PREVIEW").AddCapped(132, 560, preview);
        Label setup = Note("Create a Discord application named CUTEOS, copy its Application ID into Customize,\nupload the sparkle artwork using your configured image key, and enable activity sharing in Discord privacy settings.");
        p.Card("ONE-TIME SETUP").Add(54, Tile("Save sparkle artwork", "1024 px Discord image", delegate { app.ExportBlob(); }), Tile("Discord developer portal", "create or manage your application", delegate { app.OpenUrl("https://discord.com/developers/applications"); })).Add(44, setup);
        return p;
    }
    Control BuildCuteTool()
    {
        FlowPage p = new FlowPage();
        p.Card("SETTINGS").Add(50, Link("Games & apps", "games and background app rules", "games"), Link("Tray customization", "media bar, sensors and placement", "tray"));
        p.Card("UPDATES").Add(50, Link("GitHub updates", "version, token and update check", "updates"), Act("More options", "rollback, exit and utilities", "more"));
        return p;
    }

    // ---- navigation
    public void Go(string id) { Go(id, true); }
    void Go(string id, bool push)
    {
        NavPage p; if (!pages.TryGetValue(id, out p)) return;
        if (currentId == id) { if (!Visible) ShowNearTray(); return; }
        if (push && currentId.Length > 0) PushHistory(currentId);
        Open(p, push ? 1 : -1);
    }
    void PushHistory(string id)
    {
        history.Push(id);
        if (history.Count > 40) { string[] arr = history.ToArray(); history.Clear(); for (int i = 29; i >= 0; i--) history.Push(arr[i]); }
    }
    public void Back()
    {
        if (history.Count == 0) return;
        string id = history.Pop(); NavPage p;
        if (pages.TryGetValue(id, out p)) Open(p, -1);
    }
    Bitmap Snap(Control c)
    {
        try
        {
            if (c == null || c.Width < 2 || c.Height < 2) return null;
            Bitmap b = new Bitmap(c.Width, c.Height); c.DrawToBitmap(b, new Rectangle(0, 0, c.Width, c.Height)); return b;
        }
        catch { return null; }
    }
    // sidebar badge on "Windows tweaks": how many of the tweaks that apply to this PC are on
    DateTime badgeAt = DateTime.MinValue;
    void RefreshTweakBadge()
    {
        badgeAt = DateTime.Now;
        try
        {
            NavPage tp; if (!pages.TryGetValue("tweaks", out tp)) return;
            int on = 0, n = 0; foreach (Tweak t in TweakCatalog.All) { if (t.Optional) continue; TwState st = TweakEngine.State(t); if (st == TwState.Unavailable) continue; n++; if (st == TwState.Applied) on++; }
            tp.Badge = on + "/" + n;
        }
        catch { }
    }
    void Open(NavPage p, int dir)
    {
        navDepth++;
        try { OpenCore(p, dir); }
        finally { navDepth--; lastNav = DateTime.Now; }
    }
    void OpenCore(NavPage p, int dir)
    {
        Control next = null;
        if (!p.Embedded && !p.NoCache && cache.ContainsKey(p.Id)) next = cache[p.Id];
        else
        {
            try { next = p.Build(); }
            catch (Exception ex) { LastError = p.Id + ": " + ex.Message; Log.W("page " + p.Id + ": " + ex.Message); Label l = Note("This page could not be built: " + ex.Message); l.Dock = DockStyle.Top; l.Height = Shell.S(80); next = l; }
            if (!p.Embedded && !p.NoCache) cache[p.Id] = next;
        }
        Ui.Darken(next);
        Control old = current; string oldId = currentId;
        host.SuspendLayout();
        next.Bounds = host.ClientRectangle; next.Dock = DockStyle.Fill;
        // tool pages host a whole form: drawing it to a bitmap twice per page change is what made switching feel slow, so they swap at once
        bool animate = old != null && Visible && !Motion.Off && !(old is EmbedHost) && !(next is EmbedHost);
        Bitmap from = animate ? Snap(old) : null;
        if (next.Parent != host) host.Controls.Add(next);
        host.ResumeLayout(true);
        FlowPage fp = next as FlowPage; if (fp != null) fp.Relayout();
        NavPage prev = null; if (oldId.Length > 0) pages.TryGetValue(oldId, out prev);
        current = next; currentId = p.Id;
        string sel = p.Hidden && p.Parent.Length > 0 ? p.Parent : p.Id;
        nav.Selected = sel;
        NavGroup grp = nav.GroupOf(sel); if (grp != null) nav.Expand(grp, Visible);
        if ((DateTime.Now - badgeAt).TotalSeconds > 20 || oldId == "tweaks" || oldId == "tweak-history") RefreshTweakBadge();   // registry reads: not on every page change
        bar.Crumb = p.Group; bar.Title = p.Title; bar.Sub = p.Hint; bar.CanBack = history.Count > 0; bar.Invalidate(); nav.Invalidate();
        if (p.Id == "gpu" || p.Id == "firmware" || p.Id == "apps") RefreshToolSubs();
        next.Visible = true;
        if (old == null) { next.BringToFront(); layer.SendToBack(); return; }
        if (animate && from != null)
        {
            Bitmap to = Snap(next);
            if (to != null)
            {
                layer.From = from; layer.To = to; layer.Dir = dir; layer.T = 0f; layer.Bounds = host.ClientRectangle; layer.Visible = true; layer.BringToFront();
                old.Visible = false; next.Visible = false;
                Motion.Run(230, delegate(float t) { layer.T = t; layer.Invalidate(); }, delegate
                {
                    layer.Visible = false; layer.From = null; layer.To = null; from.Dispose(); to.Dispose();
                    if (current == next) { next.Visible = true; next.BringToFront(); }
                    layer.SendToBack(); Retire(old, prev);
                });
                return;
            }
        }
        old.Visible = false; next.BringToFront(); Retire(old, prev);
    }
    // embedded tool pages are rebuilt each visit, so the old one is closed and freed
    void Retire(Control old, NavPage page)
    {
        if (old == null || old == current) return;
        if (page != null && page.NoCache) { try { host.Controls.Remove(old); old.Dispose(); } catch { } return; }
        if (page != null && page.Embedded)
        {
            EmbedHost eh = old as EmbedHost;
            try { if (eh != null && !eh.Form.IsDisposed) { eh.Form.Embedded = false; eh.Form.Close(); } } catch { }
            try { host.Controls.Remove(old); old.Dispose(); } catch { }
        }
    }
    // rebuild the current page from scratch (it re-reads live state)
    public void Reload(string id)
    {
        NavPage p; if (!pages.TryGetValue(id, out p) || currentId != id) return;
        currentId = ""; Open(p, 0);
    }
    public void ShowTool(string id) { Go(id); if (!Visible) ShowNearTray(); else Activate(); }
    void OpenSearch() { search.Open(ClientRectangle); }
    void HideHud() { HiddenAt = DateTime.Now; search.Close(); Hide(); }

    // ---- layout
    void LayoutShell()
    {
        if (nav == null) return;
        int cw = ClientSize.Width, ch = ClientSize.Height;
        if (IsHandleCreated && WindowState != FormWindowState.Minimized) { try { RECT r; if (GetClientRect(Handle, out r) && r.R - r.L > 200 && r.B - r.T > 200) { cw = r.R - r.L; ch = r.B - r.T; } } catch { } }   // what Windows really gave the window
        int navW = Shell.S(248), barH = Shell.S(86), mx = Shell.S(28);
        nav.SetBounds(0, 0, navW, ch);
        bar.SetBounds(navW, 0, cw - navW, barH);
        host.SetBounds(navW + mx, barH + Shell.S(18), Math.Max(10, cw - navW - mx * 2 + Shell.S(8)), Math.Max(10, ch - barH - Shell.S(18) - Shell.S(18)));
        if (layer.Visible) layer.Bounds = host.ClientRectangle;
        if (rail != null) rail.SetBounds(host.Right + Shell.S(2), host.Top, Shell.S(12), host.Height);
        if (grip != null) { grip.SetBounds(cw - Shell.S(22), ch - Shell.S(22), Shell.S(22), Shell.S(22)); grip.BringToFront(); }
        if (search.Visible) search.Open(ClientRectangle);
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutShell(); if (!roundOk) ApplyRegion(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); LayoutShell(); Invalidate(true); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) { LayoutShell(); Invalidate(true); } }
    sealed class Grip : Control
    {
        public Grip() { SetStyle(ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; Cursor = Cursors.SizeNWSE; }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Ui.ReleaseCapture(); Ui.SendMessage(FindForm().Handle, 0xA1, new IntPtr(17), IntPtr.Zero); } base.OnMouseDown(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            using (Pen p = new Pen(Theme.Line, 1.2f)) { int w = Width, h = Height; e.Graphics.DrawLine(p, w - 3, h - 11, w - 11, h - 3); e.Graphics.DrawLine(p, w - 3, h - 6, w - 6, h - 3); }
        }
    }
    Grip grip;
    bool roundOk;
    void ApplyRegion() { try { if (Region != null) Region.Dispose(); Region = new Region(Theme.Round(new RectangleF(0, 0, Width, Height), 16 * Shell.K)); } catch { } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        roundOk = Ui.Round(Handle, false); if (!roundOk) ApplyRegion();
        Application.AddMessageFilter(this);
    }
    protected override void OnHandleDestroyed(EventArgs e) { Application.RemoveMessageFilter(this); base.OnHandleDestroyed(e); }
    // the window has no frame: a grip in the corner resizes it; the mouse "Back" button goes back
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x020C && ((m.WParam.ToInt64() >> 16) & 0xffff) == 1) { Back(); return; }   // WM_XBUTTONUP, XBUTTON1
        base.WndProc(ref m);
        if (m.Msg == 0x0047 && nav != null && IsHandleCreated && WindowState != FormWindowState.Minimized) LayoutShell();   // WM_WINDOWPOSCHANGED
    }
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A || !Visible || WindowState == FormWindowState.Minimized || search.Visible) return false;
        int delta = unchecked((short)((m.WParam.ToInt64() >> 16) & 0xffff));
        if (!Wheel(Control.MousePosition, delta)) return false;
        m.Result = IntPtr.Zero; return true;
    }
    public static SmoothScrollPanel FindScroller(Control c)
    {
        if (c == null || !c.Visible) return null;
        SmoothScrollPanel sp = c as SmoothScrollPanel; if (sp != null && sp.IsHandleCreated && sp.CanScroll) return sp;
        foreach (Control k in c.Controls) { SmoothScrollPanel f = FindScroller(k); if (f != null) return f; }
        return null;
    }
    bool PageKey(Keys k)
    {
        SmoothScrollPanel sp = FindScroller(current); if (sp == null) return false;
        int page = Math.Max(60, sp.ClientSize.Height * 9 / 10);
        switch (k)
        {
            case Keys.PageDown: sp.ScrollByPixels(page); return true;
            case Keys.PageUp: sp.ScrollByPixels(-page); return true;
            case Keys.Down: sp.ScrollByPixels(Shell.S(84)); return true;
            case Keys.Up: sp.ScrollByPixels(-Shell.S(84)); return true;
            case Keys.End: sp.ScrollToRatio(1f); return true;
            case Keys.Home: sp.ScrollToRatio(0f); return true;
        }
        return false;
    }
    // a thin always-visible scroll bar in the margin right of the page: drag it, click the track, or use the wheel
    sealed class ScrollRail : Control
    {
        public Func<SmoothScrollPanel> Find;
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
        SmoothScrollPanel t; float ratio, frac; bool drag; int dragOff;
        public ScrollRail()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg; TabStop = false;
            tick.Interval = 120; tick.Tick += delegate { Poll(); };
            VisibleChanged += delegate { if (Visible && IsHandleCreated) tick.Start(); else tick.Stop(); };
            HandleCreated += delegate { tick.Start(); };
        }
        void Poll()
        {
            if (IsDisposed || !IsHandleCreated || !FindParentVisible()) return;
            SmoothScrollPanel n = null; try { n = Find == null ? null : Find(); } catch { }
            float r = n == null ? 0 : n.ScrollRatio, f = n == null ? 1 : n.ViewFraction;
            if (n != t || Math.Abs(r - ratio) > 0.002f || Math.Abs(f - frac) > 0.002f) { t = n; ratio = r; frac = f; Invalidate(); }
        }
        bool FindParentVisible() { Control p = Parent; return p != null && p.Visible; }
        RectangleF Thumb()
        {
            float h = Math.Max(Shell.S(36), Height * frac); float y = (Height - h) * ratio;
            return new RectangleF(Shell.S(3), y, Width - Shell.S(6), h);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (t == null || frac >= 0.999f) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            RectangleF th = Thumb();
            using (SolidBrush tr = new SolidBrush(Color.FromArgb(40, Theme.Accent))) e.Graphics.FillRectangle(tr, Width / 2f - 1f, 0, 2f, Height);
            using (System.Drawing.Drawing2D.GraphicsPath gp = Theme.Round(th, th.Width / 2f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(drag ? 230 : 150, Theme.Accent))) e.Graphics.FillPath(b, gp);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (t == null || e.Button != MouseButtons.Left) return;
            RectangleF th = Thumb();
            if (th.Contains(e.Location)) { drag = true; dragOff = (int)(e.Y - th.Y); Capture = true; Invalidate(); }
            else t.ScrollByPixels((e.Y < th.Y ? -1 : 1) * Math.Max(60, t.ClientSize.Height * 9 / 10));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!drag || t == null) return;
            RectangleF th = Thumb(); float span = Math.Max(1f, Height - th.Height);
            t.ScrollToRatio((e.Y - dragOff) / span); ratio = t.ScrollRatio; Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e) { drag = false; Capture = false; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { if (t != null) t.ScrollByWheel(e.Delta); }
        protected override void Dispose(bool disposing) { if (disposing) tick.Dispose(); base.Dispose(disposing); }
    }
    // keeps the window inside the usable area of the screen it is on (a window larger than the screen hides its bottom edge)
    void FitToWorkArea()
    {
        try
        {
            if (!IsHandleCreated || WindowState != FormWindowState.Normal) return;
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea; RECT wr;
            Rectangle b = Bounds; if (GetWindowRect(Handle, out wr)) b = new Rectangle(wr.L, wr.T, wr.R - wr.L, wr.B - wr.T);
            int w = Math.Min(b.Width, wa.Width), h = Math.Min(b.Height, wa.Height);
            int x = Math.Max(wa.Left, Math.Min(b.Left, wa.Right - w)), y = Math.Max(wa.Top, Math.Min(b.Top, wa.Bottom - h));
            if (w != b.Width || h != b.Height || x != b.Left || y != b.Top) { SetBounds(x, y, w, h); LayoutShell(); Invalidate(true); }
            RECT cr; int ncw = 0, nch = 0; if (GetClientRect(Handle, out cr)) { ncw = cr.R - cr.L; nch = cr.B - cr.T; }
            Log.W("window geometry: window " + b.Width + "x" + b.Height + " at " + b.X + "," + b.Y + ", client(native) " + ncw + "x" + nch + ", client(WinForms) " + ClientSize.Width + "x" + ClientSize.Height + ", work area " + wa.Width + "x" + wa.Height + ", scale K=" + Shell.K.ToString("0.00") + ", system dpi scale " + DeviceDpiScale().ToString("0.00"));
        }
        catch (Exception ex) { Log.W("window fit: " + ex.Message); }
    }
    // scrolls the innermost scrollable area under a screen point (also used by the CI test)
    public bool Wheel(Point cursor, int delta)
    {
        if (delta == 0 || !Bounds.Contains(cursor) || current == null || !current.Visible) return false;
        // the innermost scrollable area under the pointer gets the wheel; lists and grids that scroll themselves keep it
        Control hit = current;
        try
        {
            while (true)
            {
                Control k = hit.GetChildAtPoint(hit.PointToClient(cursor), GetChildAtPointSkip.Invisible);
                if (k == null) break; hit = k;
            }
        }
        catch { }
        for (Control c = hit; c != null && c != host; c = c.Parent)
        {
            if (c is RowList || c is CoreGrid || c is DataGridView || c is ListView || c is ListBox) return false;
            TextBoxBase tb = c as TextBoxBase; if (tb != null && tb.Multiline) return false;
            SmoothScrollPanel sp = c as SmoothScrollPanel;
            if (sp != null && sp.IsHandleCreated && sp.CanScroll) { sp.ScrollByWheel(delta); return true; }
        }
        return false;
    }
    static readonly string[] Updatable = new string[] { "biosedit", "nvtoolkit", "nvpi", "nvclean", "hwinfo" };
    void RefreshToolSubs()
    {
        if (app == null) return;
        string tr = Path.Combine(Config.Root, "Tools");
        foreach (KeyValuePair<string, VButton> kv in toolBtns)
        {
            string id = kv.Key, v = "";
            if (id == "trinity") { kv.Value.Sub = File.Exists(Trinity.Exe(app.Cfg)) ? "art finder · update check available" : "downloads on first click"; kv.Value.Invalidate(); continue; }
            if (Array.IndexOf(Updatable, id) < 0) continue;
            try { string f = Path.Combine(Path.Combine(tr, id), "version.txt"); if (File.Exists(f)) v = File.ReadAllText(f).Trim(); } catch { }
            kv.Value.Sub = v.Length > 0 ? (v.StartsWith("v") ? v : "v" + v) + " · auto-update" : "downloads on first click";
            kv.Value.Invalidate();
        }
    }

    float DeviceDpiScale() { using (Graphics g = CreateGraphics()) return g.DpiX / 96f; }
    static bool core0Checked = false, core0Active = false;
    static bool Core0Active { get { if (!core0Checked) { core0Checked = true; core0Active = Core0.Active(); } return core0Active; } }
    public void Refresh2(string plan, string why, bool low, Config c)
    {
        string mode = c.Mode;
        bAuto.Selected = mode == "Auto"; bLow.Selected = mode == "LowLatency"; bDesk.Selected = mode == "Desktop";
        bClose.On = c.CloseApps; bClose.Sub = c.CloseList.Count + " apps in close list";
        bReport.On = c.MatchReport; bReport.Sub = c.MatchReport ? "recording match data" : "match capture disabled";
        bBoost.On = c.ThreadBoost; bBoost.Sub = !c.ThreadBoost ? "game thread scheduling off" : (Booster.Active ? Booster.RestrainedCount + " placed · " + Booster.DemotedCount + " lowered" + (Booster.Spilling ? " · wide spill" : "") + (DiscordInput.PausedCount > 0 ? " · Discord input paused" : "") : (Core0.Set && !Core0Active ? "reboot needed for core 0" : "ready for a game"));
        bTimer.On = c.TimerOn && c.TimerRes > 0;
        bTimer.Sub = TimerRes.Progress >= 0 ? "testing " + TimerRes.Progress + "%" : !c.TimerTested ? "run the timer test first" : c.TimerRes == 0 ? "no measurable gain" : TimerRes.Ms(c.TimerRes) + " ms while gaming";
        if (bTray != null) bTray.Sub = "media bar, sensors · " + TrayHost.Summary();
        bEq.On = TrayApp.EqReady && c.MusicEq; bEq.Sub = !TrayApp.EqReady ? "setup required" : (TrayApp.EqNeedsAttach ? "re-attach from Configuration" : "active at all times");
        foreach (VButton b in new VButton[] { bAuto, bLow, bDesk, bClose, bReport, bBoost, bTimer, bEq }) b.Invalidate();
        footer.Text = "• " + Config.CleanSummary() + (Config.LastMatch.Length > 0 ? Environment.NewLine + "• " + Config.LastMatch : "");
    }
    public void RefreshRpc(bool on, string status, bool shown, string details, string state, DateTime start, int type)
    {
        bRpcHome.On = on; bRpcTab.On = on;
        bRpcHome.Sub = on ? (status.StartsWith("Connected") ? "showing on Discord" : "waiting for Discord") : "show CUTEOS on Discord";
        bRpcTab.Sub = on ? status.Split('\n')[0].Trim() : "off";
        rpcStatus.Text = on ? status : "Off — your Discord profile shows nothing from CuteTool.";
        preview.Shown = on && shown; preview.Status = on ? "Hidden while a game runs (your setting)." : "Turn it on to show this on your profile.";
        if (on && !shown) preview.Shown = false;
        preview.Details = details; preview.State = state; preview.Start = start; preview.Type = type;
        bRpcHome.Invalidate(); bRpcTab.Invalidate(); preview.Invalidate();
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    public void ShowNearTray()
    {
        // Open on the display where the tray was clicked, centred in the usable area. A window that was minimised
        // (and then hidden by losing focus) must come back at its normal size, not as a taskbar button only.
        try
        {
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            int w = Math.Min(Width, wa.Width), h = Math.Min(Height, wa.Height);
            if (w != Width || h != Height) Size = new Size(w, h);
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            shownAt = DateTime.Now;
            Show();
            try { if (IsHandleCreated && IsIconic(Handle)) ShowWindow(Handle, 9); } catch { }   // SW_RESTORE
            LayoutShell(); Invalidate(true); FitToWorkArea();
            Activate();
            try { if (IsHandleCreated) SetForegroundWindow(Handle); } catch { }
            Log.W("window shown " + Bounds.Width + "x" + Bounds.Height + " at " + Bounds.X + "," + Bounds.Y + " state=" + WindowState);
        }
        catch (Exception ex) { Log.W("window show: " + ex.Message); try { Show(); Activate(); } catch { } }
    }
}
