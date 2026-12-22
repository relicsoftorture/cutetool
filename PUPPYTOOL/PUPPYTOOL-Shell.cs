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
    public static bool Off { get { try { return !SystemInformation.IsMenuAnimationEnabled || (Suppress != null && Suppress()); } catch { return false; } } }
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

// ---- forgiving text search: exact, start of title, start of a word, anywhere, old names and descriptions, then one or two typing errors
static class Find
{
    public const int Typo = 60;
    /// Lower is better, -1 = no match.
    public static int Score(string title, string more, string q)
    {
        string t = title.ToLowerInvariant(), m = more.ToLowerInvariant(); if (t == q) return 0; if (t.StartsWith(q)) return 5; if ((" " + t).Contains(" " + q)) return 10;
        string[] w = q.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); bool all = w.Length > 0, inTitle = all; foreach (string x in w) { if ((t + " " + m).IndexOf(x, StringComparison.Ordinal) < 0) all = false; if (t.IndexOf(x, StringComparison.Ordinal) < 0) inTitle = false; }
        if (inTitle) return 20; if (all) return (" " + m).Contains(" " + q) ? 30 : 40; if (q.Length < 3) return -1;
        int max = q.Length <= 5 ? 1 : 2, best = 99; foreach (string x in (t + " " + m).Split(new char[] { ' ', ',', '/', '&' }, StringSplitOptions.RemoveEmptyEntries)) if (x[0] == q[0] || q.Length > 4) best = Math.Min(best, Distance(q, x, max)); return best <= max ? Typo + best * 5 : -1;
    }
    // edits that turn q into the beginning of w; swapping two neighbours counts as one
    public static int Distance(string q, string w, int max)
    {
        if (w.Length + max < q.Length) return 99; if (w.Length > q.Length + max) w = w.Substring(0, q.Length + max); int[,] d = new int[q.Length + 1, w.Length + 1]; for (int j = 0; j <= w.Length; j++) d[0, j] = j;
        for (int i = 1; i <= q.Length; i++) { d[i, 0] = i; for (int j = 1; j <= w.Length; j++) { int v = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (q[i - 1] == w[j - 1] ? 0 : 1)); if (i > 1 && j > 1 && q[i - 1] == w[j - 2] && q[i - 2] == w[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1); d[i, j] = v; } }
        int best = 99; for (int j = 0; j <= w.Length; j++) best = Math.Min(best, d[q.Length, j]); return best;
    }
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
        int pad = Shell.S(12), gap = Shell.S(9);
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
    public event Action<NavPage> PageClick; public event Action<NavGroup> GroupClick; public event Action SearchClick; public event Action<NavPage> PageMenu; public Func<string, bool> IsFav;
    sealed class Hit { public Rectangle R; public NavGroup G; public NavPage P; public int Kind; }
    readonly List<Hit> hits = new List<Hit>(); Hit hover;
    public ShellNav()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card; Cursor = Cursors.Default;
    }
    public NavGroup GroupOf(string pageId) { foreach (NavGroup g in Groups) foreach (NavPage p in g.Pages) if (p.Id == pageId) return g; return null; }
    static readonly string[] glyph = { "\uE80F","\uE7FC","\uE9D9","\uE7F4","\uE790","\uE7F8","\uE767","\uE8B7","\uE713" };
    int generation;
    float marker;
    public void Expand(NavGroup target, bool animate)
    {
        int serial=++generation;
        float start=marker, end=Groups.IndexOf(target);
        Motion.Run(animate ? 165 : 0, delegate(float t) {
            if (generation!=serial || IsDisposed) return;
            marker=start+(end-start)*t; Invalidate();
        }, null);
    }
    Hit At(Point pt) { foreach (Hit h in hits) if(h.R.Contains(pt)) return h; return null; }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        Hit h=At(e.Location);
        if(h!=hover) { hover=h; Cursor=h==null?Cursors.Default:Cursors.Hand; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hover=null; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        Hit h=At(e.Location);
        if (e.Button==MouseButtons.Right && h!=null && h.P!=null && PageMenu!=null) PageMenu(h.P);
        if (e.Button==MouseButtons.Left && h!=null) {
            if (h.P!=null) { if(PageClick!=null) PageClick(h.P); }
            else if(h.G!=null) { if(GroupClick!=null) GroupClick(h.G); }
            else if(SearchClick!=null) SearchClick();
        }
        base.OnMouseUp(e);
    }
    static void Fill(Graphics g,Rectangle r,Color color,int radius)
    {
        if (r.Width<2 || r.Height<2) return;
        using(GraphicsPath path=Theme.Round(r,Math.Min(radius,r.Height/2f)))
        using(SolidBrush b=new SolidBrush(color)) g.FillPath(b,path);
    }
    static void Caption(Graphics g,Rectangle r,string text,Font font,Color color,bool center)
    {
        if(r.Width<2||r.Height<2)return;
        TextRenderer.DrawText(g,text,font,r,color,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|(center?TextFormatFlags.HorizontalCenter:TextFormatFlags.Left));
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g=e.Graphics; g.Clear(Theme.Card); g.SmoothingMode=SmoothingMode.AntiAlias;
        int rail=Shell.S(79), pad=Shell.S(8), top=Shell.S(65);
        int row=Math.Max(1,Math.Min(Shell.S(62),(Height-top-pad)/Math.Max(1,Groups.Count)));
        NavGroup current=GroupOf(Selected);
        if(current==null && Groups.Count>0) current=Groups[0];
        hits.Clear();
        using(SolidBrush b=new SolidBrush(Color.FromArgb(16,10,12)))g.FillRectangle(b,0,0,rail,Height);
        Theme.Sparkle(g,new RectangleF((rail-Shell.S(35))/2,Shell.S(13),Shell.S(35),Shell.S(35)),Theme.Low,Theme.Accent,true);
        using(Font brand=Ui.Semi(13f))using(Font micro=Ui.Semi(7.5f))using(Font label=Ui.Reg(9f))using(Font bold=Ui.Semi(9f))
        using(Font icon=new Font("Segoe MDL2 Assets",13f))using(Font star=new Font("Segoe MDL2 Assets",8f))
        {
            Caption(g,new Rectangle(rail+pad,Shell.S(10),Width-rail-pad,Shell.S(25)),"CuteTool",brand,Theme.Text,false);
            Caption(g,new Rectangle(rail+pad,Shell.S(34),Width-rail-pad,Shell.S(18)),String.IsNullOrEmpty(Version)?"Orbit":"Orbit "+Version,micro,Theme.Muted,false);
            Fill(g,new Rectangle(pad,top+(int)(row*marker)+2,rail-pad*2,row-4),Theme.Accent,Shell.S(13));
            for(int i=0;i<Groups.Count;i++) {
                NavGroup group=Groups[i]; bool sel=group==current;
                Rectangle r=new Rectangle(pad,top+i*row+2,rail-pad*2,row-4);
                hits.Add(new Hit{G=group,R=r});
                if(!sel && hover!=null && hover.G==group)Fill(g,r,Theme.PanelHi,Shell.S(13));
                Color ink=Math.Abs(marker-i)<.46f?Theme.Bg:sel?Theme.Text:Theme.Muted;
                bool tall=row>=Shell.S(45);
                if(tall)Caption(g,new Rectangle(r.X,r.Y+Shell.S(3),r.Width,r.Height/2),glyph[i%glyph.Length],icon,ink,true);
                Caption(g,new Rectangle(r.X,tall?r.Y+r.Height/2:r.Y,r.Width,tall?r.Height/2:r.Height),group.Title,micro,ink,true);
            }
            int x=rail+pad,w=Width-rail-2*pad;
            Rectangle sr=new Rectangle(x,top,w,Shell.S(38));
            hits.Add(new Hit{R=sr});
            Fill(g,sr,hover!=null&&hover.R==sr?Theme.PanelHi:Theme.Panel,Shell.S(10));
            Caption(g,new Rectangle(x+pad,top,w-Shell.S(50),sr.Height),"Search",label,Theme.Text,false);
            Caption(g,new Rectangle(sr.Right-Shell.S(51),top,Shell.S(48),sr.Height),"Ctrl K",micro,Theme.Accent,true);
            if(current==null)return;
            int y=sr.Bottom+Shell.S(20);
            Caption(g,new Rectangle(x+4,y,w,Shell.S(18)),current.Title,micro,Theme.Accent2,false);
            y+=Shell.S(26);
            int step=Math.Min(Shell.S(39),Math.Max(1,(Height-y-Shell.S(8))/Math.Max(1,current.Pages.Count)));
            foreach(NavPage p in current.Pages) {
                Rectangle r=new Rectangle(x,y,w,step-2); bool active=p.Id==Selected;
                hits.Add(new Hit{P=p,R=r});
                if(active || (hover!=null&&hover.P==p))Fill(g,r,active?Theme.PanelHi:Theme.Panel,Shell.S(9));
                if(active)Fill(g,new Rectangle(x,y+r.Height/4,Shell.S(3),r.Height/2),Theme.Accent,2);
                int badge=p.Badge.Length==0?0:Shell.S(43);
                Caption(g,new Rectangle(x+pad,y,w-pad-3-badge,r.Height),p.Title,active?bold:label,active?Theme.Text:Theme.Muted,false);
                if (IsFav!=null && IsFav(p.Id)) Caption(g,new Rectangle(r.Right-badge-Shell.S(24),y,Shell.S(20),r.Height),"\uE735",star,Theme.Accent2,true);
                if (badge>0) Caption(g,new Rectangle(r.Right-badge,y,badge,r.Height),p.Badge,micro,Theme.Accent,true);
                y+=step;
            }
        }
    }
}

class OrbitBanner : Control
{
    string mode="Automatic", detail="Switch power plans when a game starts";
    public OrbitBanner() { DoubleBuffered=true; ResizeRedraw=true; BackColor=Theme.Card; }
    public void SetMode(string title,string hint)
    {
        if(title==mode && detail==hint)return;
        mode=title; detail=hint; Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<4 || Height<4)return;
        Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        float k=Shell.K;
        using(GraphicsPath clip=Theme.Round(new RectangleF(0,0,Width,Height),14*k))
        using(LinearGradientBrush bg=new LinearGradientBrush(ClientRectangle,Color.FromArgb(90,28,30),Color.FromArgb(36,17,18),20f))
        {
            g.SetClip(clip);g.FillPath(bg,clip);
            GraphicsState state=g.Save();
            g.TranslateTransform(Width,0);
            g.ScaleTransform(k,k);
            using(Pen branch=new Pen(Color.FromArgb(21,10,12),5f)){
                g.DrawBezier(branch,5,0,-103,57,-113,1,-208,58);
                branch.Width=2;
                g.DrawBezier(branch,-119,28,-139,28,-166,9,-202,15);
            }
            using(Pen silk=new Pen(Theme.Accent2,1.3f)){
                g.DrawLine(silk,-69,0,-69,95);
                using(LinearGradientBrush lamp=new LinearGradientBrush(new Rectangle(-94,26,50,48),Color.DarkRed,Theme.Accent2,0f)){
                    lamp.SetBlendTriangularShape(.5f);
                    g.FillEllipse(lamp,-94,26,50,48);
                }
                g.DrawEllipse(silk,-84,26,30,48);
                g.DrawEllipse(silk,-74,26,10,48);
                silk.Width=4;
                g.DrawLine(silk,-81,27,-57,27);
                g.DrawLine(silk,-81,73,-57,73);
                g.DrawLine(silk,-69,82,-69,96);
            }
            foreach(RectangleF flower in new RectangleF[]{new RectangleF(-176,16,34,34),new RectangleF(-201,6,18,18),new RectangleF(-130,18,21,21),new RectangleF(-47,1,29,29),new RectangleF(-214,47,19,19)})
                Theme.Sparkle(g,flower,flower.Width>25?Theme.Accent:Color.Firebrick,Theme.Accent2,true);
            g.Restore(state);
            int width=Math.Max(1,Width-Shell.S(256));
            using(Font f=Ui.Semi(8f))using(Font h=Ui.Semi(18f))using(Font v=Ui.Reg(9f))
            {
                TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
                TextRenderer.DrawText(g,"POWER MODE",f,new Rectangle(Shell.S(16),Shell.S(8),width,Shell.S(20)),Theme.Accent2,flags);
                TextRenderer.DrawText(g,mode,h,new Rectangle(Shell.S(14),Shell.S(27),width,Shell.S(38)),Theme.Text,flags);
                TextRenderer.DrawText(g,detail,v,new Rectangle(Shell.S(16),Shell.S(67),width,Shell.S(22)),Theme.Text,flags);
            }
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
        if (Crumb.Length > 0) using (Font f = Ui.Semi(7.75f)) using (SolidBrush b = new SolidBrush(Theme.Accent2)) g.DrawString(Crumb, f, b, tx, 13 * k);
        using (Font f = Ui.Semi(15.5f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString(Title, f, b, tx - 1, 26 * k);
        if (Sub.Length > 0) using (Font f = Ui.Reg(8.75f))
            TextRenderer.DrawText(g,Sub,f,new Rectangle((int)tx,Shell.S(54),Math.Max(1,Width-(int)tx-Shell.S(28)),Shell.S(24)),Theme.Muted,TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter);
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
        int slide = Shell.S(12);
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
    public List<SearchEntry> Begin = new List<SearchEntry>();   // shown while nothing is typed
    void Filter()
    {
        string q = box.Text.Trim().ToLowerInvariant(); found = new List<SearchEntry>(); sel = 0;
        if (q.Length == 0) { found.AddRange(Begin); foreach (SearchEntry s in all) { if (found.Count >= 8) break; bool have = false; foreach (SearchEntry f in found) if (f.Title == s.Title) have = true; if (!have) found.Add(s); } }
        else
        {
            List<KeyValuePair<int, SearchEntry>> l = new List<KeyValuePair<int, SearchEntry>>(); bool good = false;
            foreach (SearchEntry s in all) { int r = Find.Score(s.Title, s.Keys + " " + s.Hint, q); if (r >= 0) { l.Add(new KeyValuePair<int, SearchEntry>(r * 1000 + l.Count, s)); if (r < Find.Typo) good = true; } }
            l.Sort(delegate(KeyValuePair<int, SearchEntry> x, KeyValuePair<int, SearchEntry> y) { return x.Key.CompareTo(y.Key); }); foreach (KeyValuePair<int, SearchEntry> k in l) if (found.Count < 8 && (!good || k.Key < Find.Typo * 1000)) found.Add(k.Value);
        }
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
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = true; StartPosition = FormStartPosition.Manual; Text = "CuteTool";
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
        nav.IsFav = IsFavourite; nav.PageMenu += delegate(NavPage p) { ContextMenuStrip m = new ContextMenuStrip(); m.ShowImageMargin = false; ToolStripMenuItem i = new ToolStripMenuItem(IsFavourite(p.Id) ? "Remove from favourites" : "Add to favourites"); i.ForeColor = Theme.Text; i.Click += delegate { Favourite(p.Id); }; m.Items.Add(i); Ui.StyleMenu(m); m.Closed += delegate { BeginInvoke((MethodInvoker)delegate { m.Dispose(); }); }; m.Show(Cursor.Position); };
        nav.GroupClick += delegate(NavGroup gr) { if (nav.GroupOf(currentId) != gr || gr.Pages[0].Id != currentId) { NavPage first = gr.Pages.Count > 0 ? gr.Pages[0] : null; if (first != null) Go(first.Id); } else nav.Expand(gr, true); };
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
            else if (!search.Visible && e.Modifiers==Keys.Control && e.KeyValue>=(int)Keys.D1 && e.KeyValue<=(int)Keys.D9) {
                int i=e.KeyValue-(int)Keys.D1;
                if(i<groups.Count) { Go(groups[i].Pages[0].Id); e.SuppressKeyPress=true; }
            }
            else if (e.Alt && e.KeyCode == Keys.Left) { Back(); e.Handled = true; }
            else if (e.Alt && e.KeyCode == Keys.Right) { Forward(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.D && currentId.Length > 0) { Favourite(currentId); e.Handled = true; e.SuppressKeyPress = true; }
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
        NavPage p = Page(g, id, title, hint, keys, null); p.Embedded = true; p.Hidden = false; p.Parent = parent;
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
        NavGroup area0 = Group("home", "Home");
        Page(area0, "home", "Overview", "Modes, shortcuts and automation", "controls modes thread boost timer music eq Dashboard Power, shortcuts and game automation", BuildHome);
        Tool(area0, "intelligence", "System Scan", "Checks this PC and suggests fixes", "scan advice CuteTool Intelligence System scan and recommendations", delegate { return new IntelligenceForm(app); }, "diagnostics");
        Tool(area0, "updates", "Updates", "Version and update check", "update token GitHub updates Version, token and update check", delegate { return new GitHubForm(app); }, "cutetool");
        Page(area0, "cutetool", "Settings", "CuteTool itself", "update github rollback exit Settings & updates Games, tray, GitHub updates, rollback", BuildCuteTool);
        Page(area0, "packs", "Settings Packs", "Your own switches from a file", "packs json registry tweaks custom settings Add your own switches from a JSON file", delegate { return new PacksPage(); }).NoCache = true;
        Page(area0, "welcome", "Welcome", "Four steps to set up CuteTool", "welcome setup first run start look games discord Four steps to set up CuteTool", delegate { return new WelcomePage(delegate(string id) { Go(id); }); }).NoCache = true;
        NavGroup area1 = Group("play", "Play");
        Tool(area1, "games", "Games", "Which programs are games, what closes while you play", "games close list Games & apps Game rules Which programs are games, what closes while you play", delegate { return app==null ? new SettingsForm(new Config(),"") : app.NewGamesEditor(); }, "cutetool");
        Page(area1, "library", "Game Library", "Launch games, play time", "games library steam epic riot prism minecraft launch play time sessions recap Steam, Epic, Riot and Prism games, play time", delegate { return new GameLibraryPage(); }).NoCache = true;
        Page(area1, "gameprofiles", "Game Settings", "Fortnite, Roblox and KovaaK's", "graphics competitive balanced import orbit southtowne roblox fortnite kovaaks Game profiles Fortnite, Roblox and KovaaK's", OrbitGames);
        Page(area1, "threadboost", "ThreadBoost", "How game threads are placed", "thread boost scheduler e-cores core 0 adaptive thread director game threads diagnostics How game threads are placed, live view, anti-cheat choice", delegate { return new ThreadBoostPage(app, delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area1, "compare", "Benchmarks", "Test a setting in a match, compare matches", "benchmark compare ab test presentmon regression history frame times 1% low Compare Test a setting in a match, compare matches, history", delegate { return new ComparePage(app); }).NoCache = true;
        Page(area1, "clips", "Clips", "Sort recordings by game", "clips medal nvidia shadowplay game bar recordings sort organize Clip organizer Sort NVIDIA, Medal and Game Bar clips by game", delegate { return new ClipPage(); }).NoCache = true;
        Page(area1, "streamer", "Stream Privacy", "Hide icons, popups and Discord details", "streamer privacy stream obs share screen hide icons notifications Streamer privacy mode Hide icons, silence popups and mask Discord", delegate { return new StreamerPage(); }).NoCache = true;
        Page(area1, "discord-input", "Discord Input", "Pause Discord's key watcher while you play", "discord input thread keybind overlay push to talk suspend pause polling Part of Thread boost: pause Discord's keyboard and mouse watcher thread while you play", delegate { return new DiscordInputPage(app); }).NoCache = true;
        NavGroup area2 = Group("tune", "Tune");
        Page(area2, "diagnostics", "Diagnostics", "Latency, timer, match history", "dpc isr latency intelligence thread director timer diary Latency, scan, thread log, timer test, match history", BuildDiagnostics);
        Page(area2, "optimizations", "Optimizations", "Every setting, its evidence and its undo", "optimizations inventory evidence conflicts registry tweak audit restore default Every performance setting: evidence, conflicts, restore", delegate { return new OptimizationsPage(); }).NoCache = true;
        Tool(area2, "power", "Power Plans", "Windows power settings in plain words", "power plan cpu boost Every Windows power setting in plain words", delegate { return new PowerForm(); }, "");
        Page(area2, "network", "Network", "Adapter settings, tests, recovery", "network ethernet realtek nic interrupt moderation rss buffers latency jitter udp Network tuning Adapter settings, tests, recovery", delegate { return new NetworkPage(app); }).NoCache = true;
        Tool(area2, "latency", "Driver Latency", "Which driver takes how long", "dpc isr stutter DPC / ISR latency Per-driver execution time and CPU map", delegate { return new LatencyForm(app); }, "diagnostics");
        Tool(area2, "interrupts", "Interrupts", "Which CPU handles which device", "msi irq device affinity Interrupt affinity MSI and device CPU policy", delegate { return SystemTools.NewInterrupts(); }, "");
        Tool(area2, "scheduler", "CPU Scheduler", "Which cores programs use", "cores e-cores affinity cpu set Processor sets and masks", delegate { return SystemTools.NewScheduler(); }, "");
        Page(area2, "tweaks", "Windows Tweaks", "Privacy, background and Explorer switches", "tweaks optimize privacy telemetry ai copilot services registry policies status undo recommended Privacy, Explorer, sign-in and background settings: status, switch, undo", delegate { return new TweaksPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area2, "tweak-history", "Tweak History", "Every change, with undo", "history undo revert tweaks batch log Every change from the tweaks list, with undo", delegate { return new TweakHistoryPage(); }).NoCache = true;
        NavGroup area3 = Group("devices", "Devices");
        Tool(area3, "hardware", "Hardware", "Specs, health, tuning, BIOS advice", "gpu ram cpu temps bios advisor Hardware Hub Specs, health checks, tuning, BIOS advisor", delegate { HardwareForm.RunTool = delegate(string t) { app.Tool(t); }; return new HardwareForm(); }, "");
        Page(area3, "gpu", "GPU", "NVIDIA profiles and tools", "nvidia driver afterburner nvcleanstall inspector NVIDIA & GPU Profiles, driver installer, Afterburner", BuildGpu);
        Page(area3, "gputune", "GPU Tuning", "Clocks, scheduling, low latency", "gpu tuning hags preemption pstate clocks reflex low latency shader cache Clocks, scheduling, preemption, low latency", delegate { return new GpuTunePage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area3, "drivers", "Drivers", "Install, compare and go back", "nvidia driver install rollback physx hd audio control panel dependencies footprint Driver manager Install, compare and go back", delegate { return new DriverPage(app); }).NoCache = true;
        Page(area3, "windisplay", "Display", "Resolution, refresh rate, scaling", "scaling dpi resolution refresh rate orientation primary monitor gpu scaling aspect stretch windows display Scaling & modes Screen modes Windows display settings: resolution, refresh rate, scaling, orientation, primary display, GPU scaling", delegate { return new WinDisplayPage(this, app); }).NoCache = true;
        Page(area3, "display", "Display Presets", "Ready-made monitor profiles with rollback", "monitor resolution refresh edid displayid cru manager Display profiles Display profiles: ready-made EDID / DisplayID profiles with automatic rollback", delegate { return new DisplayPage(this, app); }).NoCache = true;
        Page(area3, "cru", "Display Editor", "Resolutions, timings, FreeSync", "cru custom resolution refresh rate edid displayid timing freesync hdmi range limits editor CRU-style editor: resolutions, refresh rates, range limits, FreeSync and HDMI blocks", delegate { return new CruPage(this, app); }).NoCache = true;
        Page(area3, "devicemap", "Device Map", "What depends on what", "device map topology interrupts msi msi-x usb controller parent affinity dependencies Interrupts, controllers and what depends on what", delegate { return new DeviceMapPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area3, "firmware", "Firmware", "BIOS editor and hidden settings", "bios scewin BIOS & firmware BIOS editor and hidden settings export", BuildFirmware);
        NavGroup area4 = Group("design", "Design");
        Page(area4, "look", "Themes", "Presets, preview, accent colour", "appearance theme look preset accent colour color preview Looks Presets, live preview and accent colour", delegate { return new LooksPage(this, app); }).NoCache = true;
        Page(area4, "appthemes", "App Themes", "Colours for every app, and for each one", "window colours border focus rules terminal console regedit dark caption corner mica title bar app theme exclude Window colours Colours and windows", delegate { return new AppThemesPage(); }).NoCache = true;
        Page(area4, "wallpaper", "Wallpaper", "Per monitor, slideshow, time of day", "wallpaper background slideshow monitor image morning night Per-monitor wallpaper, slideshow and time-of-day sets", delegate { return new WallpaperPage(this); }).NoCache = true;
        Page(area4, "lock", "Lock Screen", "Picture and sign-in blur", "lock screen sign in blur picture Lock screen picture and sign-in blur", delegate { return new LockPage(this); });
        Page(area4, "cursors", "Cursors", "Packs, single files, size", "cursor pointer mouse pack ani cur size Cursor packs, per-cursor files and pointer size", delegate { return new CursorPage(this); }).NoCache = true;
        Page(area4, "icons", "Icons", "Desktop, folders, file types, drives", "icon ico recycle bin this pc folder drive pack Desktop, folder, file-type and drive icons", delegate { return new IconPage(this); }).NoCache = true;
        Page(area4, "fonts", "Text & Effects", "Fonts, animations, system colours", "font scrollbar animation transparency effects system colours cleartype Fonts and effects Fonts, animations, transparency and the 31 system colours", delegate { return new FontsPage(); });
        Page(area4, "sounds", "Sounds", "Windows event sounds", "sound wav startup mute notification pack Every Windows event sound, packs, startup sound", delegate { return new SoundPage(this); }).NoCache = true;
        Page(area4, "picker", "Colour Picker", "From the screen, with contrast check", "eyedropper colour color palette contrast hex Pick colours from the screen, palette and contrast check", delegate { return new PalettePage(this); });
        NavGroup area5 = Group("desktop", "Desktop");
        Page(area5, "cuteshell", "CuteShell", "Status, repair and start over", "start taskbar explorer shell repair critical error windows key recovery report undo Start & Run CuteShell", delegate { return new ShellPage(delegate(string id) { Go(id); }); });
        Page(area5, "startmenu", "Start Menu", "Pinned apps, search, behaviour", "start menu pinned apps pins search run box windows key Start & Run", delegate { return new StartPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area5, "taskbar-look", "Taskbar", "Look, position, buttons", "taskbar transparent glass tint colour floating alignment labels auto-hide multi monitor search task view CuteShell", delegate { return new TaskbarLookPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area5, "monitor", "System Monitor", "Sensors on the taskbar", "taskbar widget sensors cpu gpu temperature TraySense Tray customization widgets tray", delegate { return new MonitorPage(); });
        Page(area5, "explorer", "Explorer", "Right-click menu, files, sidebar", "file explorer right-click menu extensions hidden files compact gallery home sidebar CuteShell", delegate { return new ExplorerPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area5, "taskbar", "Clock", "Seconds, time format, taskbar size", "taskbar size small large clock seconds format date time corner badges Taskbar Size, seconds, clock format, show-desktop corner", delegate { return new TaskbarPage(); }).NoCache = true;
        Page(area5, "trayicons", "Tray Icons", "Show or hide each icon", "tray icons overflow notification area hide show Show or hide each taskbar corner icon", delegate { return new TrayIconsPage(); }).NoCache = true;
        Page(area5, "notify", "Notifications", "Rules for each app", "notifications banner silent off apps toast Per-app notification rules", delegate { return new NotificationsPage(); }).NoCache = true;
        Page(area5, "behaviour", "Window Layout", "Snapping, previews, recent items", "snap layouts recent jump list thumbnail preview shake Snap, recents and previews Snap & previews Window snapping, recent items, taskbar previews", delegate { return new WindowBehaviourPage(); }).NoCache = true;
        Page(area5, "winactions", "Window Actions", "Keep on top, opacity, close", "window pin top opacity transparent picture pip force close kill frozen Keep on top, opacity, picture-in-picture, force close", delegate { return new WinActionsPage(); }).NoCache = true;
        Page(area5, "folders", "Folder Views", "One view for every folder", "explorer view details navigation pane onedrive network linux One view everywhere, navigation pane cleanup", delegate { return new FoldersPage(); }).NoCache = true;
        Page(area5, "context", "Context Menu", "Extra right-click entries", "context menu copy path terminal new template send to Right-click menu Copy path, Terminal here, New templates, Send to", delegate { return new ContextPage(); }).NoCache = true;
        Page(area5, "desktopicons", "Desktop Icons", "Save and restore positions", "desktop icons layout positions save restore resolution game scrambled Save and restore icon positions", delegate { return new DesktopIconsPage(); }).NoCache = true;
        NavGroup area6 = Group("media", "Media");
        Page(area6, "nowplaying", "Now Playing", "Music on the taskbar", "media music spotify bar song taskbar widget Media bar widgets tray", delegate { return new NowPlayingPage(); }).NoCache = true;
        Page(area6, "audio", "Audio", "Equalizer and music transfer", "equalizer apo eq music transfer soundcloud spotify liked songs Audio Music & EQ Moondrop LAN and Spotify transfer", BuildAudio);
        Page(area6, "rpc", "Discord Status", "What your profile shows", "discord rpc presence Rich Presence Status, preview and one-time setup", BuildRpc);
        Tool(area6, "rpc-edit", "Edit Status", "Text, timer, pictures, buttons", "discord application id timer Customize presence Edit presence Title, details, timer and buttons", delegate { return app==null ? new RpcForm(new RpcSettings()) : app.NewRpcEditor(); }, "rpc");
        Page(area6, "rpc-extras", "Status Options", "Away, rotating lines, profiles", "discord rpc afk away rotate profile placeholder conflict riot Presence extras Away status, rotating lines, profiles, conflict helper", delegate { return new RpcExtrasPage(app); }).NoCache = true;
        NavGroup area7 = Group("storage", "Storage");
        Page(area7, "space", "Disk Usage", "What takes the space", "disk space treemap largest folders Space map Storage map A map of what takes the space on a drive", delegate { return new SpacePage(); }).NoCache = true;
        Page(area7, "dupes", "Duplicates", "Identical files", "duplicate files copies hash recycle Duplicate finder Find identical files, keep the newest", delegate { return new DuplicatePage(); }).NoCache = true;
        Page(area7, "downloads", "Downloads", "Clear the Downloads folder", "downloads old archive move clean empty desktop folder Archive downloads Move everything in Downloads to a folder named old on the Desktop", delegate { return new DownloadsArchivePage(); }).NoCache = true;
        Page(area7, "movelink", "Move & Link", "Move a folder, keep its path", "move folder junction link drive game cache Move and link Move a big folder to another drive and leave a link", delegate { return new MoveLinkPage(); }).NoCache = true;
        Page(area7, "rename", "Bulk Rename", "Find, replace, number", "rename regex number files batch Find and replace, regex, numbering, case, with a live preview", delegate { return new RenamePage(); }).NoCache = true;
        Page(area7, "images", "Images", "Resize, convert, clean", "image resize convert png jpg metadata exif Resize, convert and strip metadata", delegate { return new ImagePage(); }).NoCache = true;
        Page(area7, "hash", "File Check", "Hash and unblock downloads", "hash sha256 md5 verify unblock zone identifier download Hash and unblock Check a download's hash, remove the internet mark", delegate { return new HashPage(); }).NoCache = true;
        Page(area7, "filelock", "Locked Files", "What keeps a file open", "locked file in use restart manager handle What is using this file Which programs hold a file open", delegate { return new LockPage2(); }).NoCache = true;
        NavGroup area8 = Group("system", "System");
        Tool(area8, "startup", "Startup", "What starts with Windows", "autoruns Choose what starts with Windows", delegate { return SystemTools.NewAutoruns(); }, "");
        Page(area8, "maintenance", "Maintenance", "Clean, check, repair, backup", "clean dns repair backup restore logs manual Clean, check, repair, backup and logs", BuildMaintenance);
        Page(area8, "restore", "Restore Points", "Create and roll back", "restore point system restore rollback Create and roll back restore points", delegate { return new RestorePage(); }).NoCache = true;
        Page(area8, "apps", "Apps & Tools", "HWiNFO, Trinity", "uninstall hwinfo trinity Uninstaller, HWiNFO, Trinity", BuildApps);
        Page(area8, "uninstaller", "Uninstaller", "Remove apps and their leftovers", "uninstall remove apps leftovers cleanup Remove apps with the registered uninstaller, then review leftovers", delegate { return new UninstallerPage(this, app); }).NoCache = true;
        Page(area8, "features", "Windows Features", "Optional parts such as .NET 3.5", "dism optional features wsl dotnet hyper-v sandbox Optional features such as .NET 3.5 and WSL", delegate { return new FeaturesPage(); }).NoCache = true;
        Page(area8, "power-timer", "Sleep Timers", "Sleep, shut down, stay awake", "bios uefi advanced startup sleep shutdown timer keep awake Timers and keep awake Restart to BIOS, sleep and shutdown timer, keep awake", delegate { return new PowerPage(); });
        Page(area8, "signin", "Sign-in", "Lock screen, automatic sign-in", "sign in lock screen autologon password Lock screen and automatic sign-in", delegate { return new SignInPage(); }).NoCache = true;
        Page(area8, "env", "Environment", "PATH and variables", "path environment variables env Path and variables Edit PATH and your environment variables safely", delegate { return new EnvPage(); }).NoCache = true;
        Page(area8, "hosts", "Hosts File", "Entries with switches", "hosts dns block Entries with switches and backups", delegate { return new HostsPage(); }).NoCache = true;
        Page(area8, "ports", "Ports", "Which program listens where", "port netstat listening tcp udp Port owners Which program listens on which port", delegate { return new PortsPage(); }).NoCache = true;
        Page(area8, "regjump", "Registry", "Open a key, favourites, export", "registry regedit favourites jump reg Registry jump Open Registry Editor at a key, favourites, export", delegate { return new RegistryPage(); }).NoCache = true;
        // names from before 3.49, still used by saved links and commands
        alias["tray"] = "monitor"; alias["colours"] = "appthemes"; alias["widgets"] = "monitor"; alias["overview"] = "home"; alias["settings"] = "cutetool";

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
            new string[] { "boostlog", "ThreadBoost log", "what it did in each match", "thread boost director" },
            new string[] { "diary", "Match History", "results of your matches", "match diary benchmark fps" },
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

    OrbitBanner banner;
    Control BuildHome()
    {
        FlowPage p = new FlowPage();
        bAuto = Tile("Automatic", "Switch with games", delegate { app.SetMode("Auto"); }); bAuto.Selected = true;
        bLow = Tile("Low latency", "Stay in game mode", delegate { app.SetMode("LowLatency"); });
        bDesk = Tile("Desktop", "Everyday use", delegate { app.SetMode("Desktop"); });
        bLow.Dot = Theme.Low; bDesk.Dot = Theme.Desk;
        banner=new OrbitBanner();
        p.Card("").Add(100,banner).Add(55,bAuto,bLow,bDesk);
        p.Card("Quick access").Add(58,Link("Game Settings","Fortnite and Roblox","gameprofiles"), Link("Driver Latency","Which driver is slow","latency"),Link("Audio","Moondrop LAN","audio"))
            .Add(58,Link("Game Library","Launch a game","library"),Link("System Scan","Review your PC","intelligence"),Link("Themes","Change your look","look"));
        bBoost = Sw("ThreadBoost", "Schedule game threads", delegate { app.ToggleBoost(); });
        bClose = Sw("Background apps", "close / lower apps", delegate { app.ToggleClose(); });
        bReport = Sw("Match report", "measure every match", delegate { app.ToggleReport(); });
        bTimer = Sw("Timer resolution", "game timer", delegate { app.ToggleTimer(); });
        bEq = Sw("Equalizer", "for everything you hear", delegate { app.Action("eq"); });
        bRpcHome = Sw("Discord Status", "shown on your profile", delegate { app.ToggleRpc(); });
        p.Card("When a game starts").Add(52, bBoost, bClose).Add(52, bReport, bTimer);
        p.Card("Desktop and games").Add(52, bEq, bRpcHome);
        TweakDash.AddCards(p, delegate(string id) { Go(id); });
        p.Card("Maintenance").Add(50, Act("Clean temporary files", "temporary files and caches", "clean"), Act("Flush DNS cache", "network name cache", "dns"))
            .Add(50, Act("Check CuteOS", "verify applied configuration", "check"), Act("Repair CuteOS", "re-apply supported settings", "repair"));
        bTray = Tile("System Monitor", "sensors on the taskbar", delegate { Go("monitor"); });
        p.Card("On the taskbar").Add(50, bTray, Link("Now Playing", "music on the taskbar", "nowplaying"));
        footer = new Label(); footer.Font = Ui.Reg(8.5f); footer.ForeColor = Theme.Muted; footer.BackColor = Color.Transparent; footer.AutoSize = false;
        p.Card("Last activity").Add(36, footer);
        return p;
    }
    Control BuildDiagnostics()
    {
        FlowPage p = new FlowPage();
        p.Card("Compare & check").Add(50, Link("Benchmarks", "test a setting in a match", "compare"), Link("Optimization conflicts", "evidence, conflicts, restore", "optimizations"))
            .Add(50, Link("Drivers", "size, services, versions", "drivers"), Link("Device Map", "interrupts and controllers", "devicemap"));
        p.Card("Latency & scan").Add(50, Link("Driver Latency", "which driver takes how long", "latency"), Link("System Scan", "checks and suggestions", "intelligence"));
        p.Card("Game behaviour").Add(50, Act("ThreadBoost log", "what it did in each match", "boostlog"), Act("Timer test", "measure timer behaviour", "timertest"))
            .Add(50, Act("Match History", "results of your matches", "diary"), Link("Games", "games and background apps", "games"));
        return p;
    }
    Control BuildGpu()
    {
        FlowPage p = new FlowPage();
        p.Card("Profiles").Add(50, Tl("nvprofile", "NVIDIA profile", "re-import CuteOS profile"), Tl("nvpi", "Profile Inspector", "advanced driver profiles"), Tl("nvtoolkit", "NvToolKit", "driver utilities"));
        p.Card("Driver & tuning").Add(50, Tl("nvclean", "NVCleanstall", "custom driver installer"), Link("Driver manager", "install, compare, go back", "drivers"), Link("GPU tuning", "clocks, scheduling, evidence", "gputune"), Tl("afterburner", "Afterburner", "GPU tuning and fan curves"));
        return p;
    }
    Control BuildFirmware()
    {
        FlowPage p = new FlowPage();
        p.Card("BIOS & firmware").Add(50, Tl("biosedit", "BIOS Editor", "firmware settings utility"), Tl("scewin", "SCEWIN export", "export hidden BIOS settings"));
        return p;
    }
    Control OrbitGames()
    {
        FlowPage p = new FlowPage();
        p.Card("Fortnite").Add(54,Tile("Competitive", "Lowest supported effects", delegate { OrbitEdit("Competitive",true); }),
            Tile("Balanced", "Low effects and shadows", delegate { OrbitEdit("Balanced",true); }))
            .Add(52,Tile("Import profile", "Graphics keys only", delegate { OrbitEdit("Import",true); }),Tile("Restore", "Undo last save", delegate { OrbitEdit("Restore",true); }));
        p.Card("Roblox").Add(55,Tile("Competitive", "Quality 1", delegate { OrbitRoblox(1); }),Tile("Balanced", "Quality 5", delegate { OrbitRoblox(5); }),Tile("Restore", "Previous quality", delegate { OrbitRoblox(-1); }));
        p.Card("KovaaK's").Add(58,Tile("Orbit theme", "Ivory targets and crimson sky", delegate { OrbitHelper("Kovaaks.py","orbit"); }),
            Tile("Southtowne", "Full asset import", delegate { OrbitHelper("Kovaaks.py","full"); }),
            Tile("Undo import", "Choose backup", delegate { OrbitHelper("Kovaaks.py","undo"); }));
        p.Card("Other supported games").Add(48, Note("Close the game. Choose its existing GameUserSettings.ini (Unreal) or options.txt (Minecraft Java). Review the changes before saving."))
            .Add(58, Tile("Competitive", "Reduce effects and shadows", delegate { OrbitEdit("Competitive"); }),
                     Tile("Balanced", "Keep more visual detail", delegate { OrbitEdit("Balanced"); }))
            .Add(54, Tile("Import settings", "Copy supported graphics keys", delegate { OrbitEdit("Import"); }),
                     Tile("Restore previous", "Swap with the last backup", delegate { OrbitEdit("Restore"); }));
        p.Card("Before playing").Add(52, Link("Driver latency", "Check DPC and ISR", "latency"), Link("Match history", "Compare captures", "diagnostics"))
            .Add(52, Link("Display modes", "Resolution and refresh rate", "windisplay"), Link("Games and apps", "Manage background apps", "games"));
        p.Card("Windows shortcuts").Add(54, OrbitSetting("Capture settings", "gaming-gamedvr"), OrbitSetting("Notifications", "notifications"))
            .Add(54, OrbitSetting("Volume mixer", "apps-volume"), OrbitSetting("Game Mode", "gaming-gamemode"));
        return p;
    }
    VButton OrbitSetting(string title, string name)
    {
        return Tile(title, "Open Windows settings", delegate {
            try { System.Diagnostics.Process.Start("ms-settings:" + name); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, title); }
        });
    }
    static string OrbitRead(string path)
    {
        FileInfo f = new FileInfo(path);
        if (!f.Exists || f.Length > 2097152 || (f.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose a local settings file under 2 MB.");
        byte[] raw = File.ReadAllBytes(path);
        string text = new System.Text.UTF8Encoding(false, true).GetString(raw);
        if (text.IndexOf('\0') >= 0) throw new IOException("Expected UTF-8 game settings.");
        return text;
    }
    static Dictionary<string, int> OrbitKeys(string[] lines, bool mc)
    {
        Dictionary<string, int> keys = new Dictionary<string, int>(StringComparer.Ordinal);
        bool inGroup = mc;
        for (int i=0;i<lines.Length;i++)
        {
            string l = lines[i].TrimStart('\uFEFF').Trim();
            if (!mc && l.StartsWith("[")) inGroup = l.Equals("[ScalabilityGroups]", StringComparison.OrdinalIgnoreCase);
            if (!inGroup) continue;
            int k = l.IndexOf(mc ? ':' : '=');
            if (k < 1) continue;
            string name=l.Substring(0,k).Trim();
            if (keys.ContainsKey(name)) keys[name]=-1; else keys[name]=i;
        }
        return keys;
    }
    void OrbitEdit(string mode, bool fortnite=false)
    {
        try {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter="Supported game settings|GameUserSettings.ini;options.txt";
                dlg.Title="Choose the game's current settings (close the game first)";
                string path;
                if (fortnite) {
                    if (System.Diagnostics.Process.GetProcessesByName("FortniteClient-Win64-Shipping").Length>0) throw new IOException("Close Fortnite first.");
                    path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"FortniteGame\Saved\Config\WindowsClient\GameUserSettings.ini");
                } else {
                    if (dlg.ShowDialog(this)!=DialogResult.OK) return;
                    path=dlg.FileName;
                }
                string name=Path.GetFileName(path);
                bool mc=name.Equals("options.txt",StringComparison.OrdinalIgnoreCase);
                if (!mc && !name.Equals("GameUserSettings.ini",StringComparison.OrdinalIgnoreCase)) throw new IOException("Unsupported settings file.");
                string before=OrbitRead(path), backup=path+".orbit.bak", after;
                string[] lines=before.Split('\n');
                Dictionary<string,int> keys=OrbitKeys(lines,mc);
                if (mc && (!keys.ContainsKey("version") || !keys.ContainsKey("renderDistance"))) throw new IOException("This is not a supported Minecraft Java options file.");
                if (!mc && !keys.ContainsKey("sg.ShadowQuality")) throw new IOException("Missing Unreal scalability settings.");
                List<string> changes=new List<string>();
                string source=null;
                if (mode=="Restore")
                {
                    if (!File.Exists(backup) || !File.Exists(path+".orbit.state")) throw new IOException("No Orbit backup for this file.");
                    after=OrbitRead(backup);
                    if (File.ReadAllText(path+".orbit.state")!=OrbitStamp(before,after)) throw new IOException("Settings changed since the last save. Compare the .orbit.bak manually to keep newer edits.");
                    changes.Add("Restore the complete previous file. A second restore reverses this.");
                }
                else
                {
                    string[] src=null;
                    Dictionary<string,int> srcKeys=null;
                    if (mode=="Import")
                    {
                        dlg.Title="Select a reference config for the same game"; dlg.FileName="";
                        dlg.Filter=mc ? "Minecraft settings|*.txt" : "Unreal settings|*.ini";
                        if (dlg.ShowDialog(this)!=DialogResult.OK) return;
                        source=dlg.FileName;
                        src=OrbitRead(source).Split('\n'); srcKeys=OrbitKeys(src,mc);
                    }
                    char sep=mc?':':'=';
                    string[] spec=mc ? new string[]{"renderDistance 8 12 2 32","simulationDistance 5 8 5 32","particles 2 1 0 2","biomeBlendRadius 0 2 0 7","entityShadows false true bool"} :
                        new string[]{"sg.ShadowQuality 0 1 0 4","sg.PostProcessQuality 0 1 0 4","sg.EffectsQuality 0 1 0 4","sg.FoliageQuality 0 1 0 4","sg.ReflectionQuality 0 1 0 4","sg.GlobalIlluminationQuality 0 1 0 4"};
                    foreach (string rule in spec)
                    {
                        string[] r=rule.Split(' '); string key=r[0]; int i;
                        if (!keys.TryGetValue(key,out i) || i<0) continue;
                        string value=r[mode=="Balanced"?2:1];
                        if (src!=null) {
                            int j; if (!srcKeys.TryGetValue(key,out j) || j<0) continue;
                            value=src[j].Substring(src[j].IndexOf(sep)+1).Trim();
                        }
                        int pos=lines[i].IndexOf(sep)+1;
                        string old=lines[i].Substring(pos).Trim();
                        if (!OrbitValue(r,old) || !OrbitValue(r,value) || old==value) continue;
                        changes.Add(key+"    "+old+"  ->  "+value);
                        lines[i]=lines[i].Substring(0,pos)+value+(lines[i].EndsWith("\r")?"\r":"");
                    }
                    after=String.Join("\n",lines);
                }
                if (changes.Count==0) {MessageBox.Show(this,"No supported values need changing.","Game profiles");return;}
                if (MessageBox.Show(this,path+"\r\n\r\n"+String.Join("\r\n",changes.ToArray())+"\r\n\r\nSave and replace the previous Orbit backup?","Game profiles",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
                string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    File.WriteAllText(tmp,after,new System.Text.UTF8Encoding(false,true));
                    if (OrbitRead(path)!=before) throw new IOException("Game settings changed. Retry.");
                    if (File.Exists(backup) && (File.GetAttributes(backup)&FileAttributes.ReparsePoint)!=0) throw new IOException("Linked backup rejected.");
                    File.Replace(tmp,path,backup);
                    string state=path+".orbit.state";
                    if (File.Exists(state)) File.Delete(state);
                    using (FileStream fs=new FileStream(state,FileMode.CreateNew,FileAccess.Write))
                    using (StreamWriter writer=new StreamWriter(fs)) writer.Write(OrbitStamp(after,before));
                } finally { if (File.Exists(tmp)) File.Delete(tmp); }
                MessageBox.Show(this,"Saved. Backup: "+backup,"Game profiles");
            }
        } catch(Exception ex) {MessageBox.Show(this,ex.Message,"Game profiles");}
    }
    static bool OrbitValue(string[] rule,string v)
    {
        if (rule[3]=="bool") return v=="true" || v=="false";
        int n; return int.TryParse(v,out n) && v==n.ToString() && n>=int.Parse(rule[3]) && n<=int.Parse(rule[4]);
    }
    static string OrbitStamp(string a,string b)
    {
        using (var h=System.Security.Cryptography.SHA256.Create())
            return Convert.ToBase64String(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(a+"\0"+b)));
    }
    void OrbitHelper(string script, string action)
    {
        try {
            string path=Path.Combine(Config.Root,"PUPPYTOOL",script);
            if (!File.Exists(path)) throw new IOException("Missing helper. Install the complete Orbit package.");
            string python=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"py.exe");
            string flags="-3 -I ";
            if (!File.Exists(python)) {
                python=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Python","Launcher","py.exe");
                if (!File.Exists(python)) {
                    using (OpenFileDialog d=new OpenFileDialog()) {
                        d.Title="Choose your trusted Python 3.10+ interpreter"; d.Filter="Python|python.exe";
                        if (d.ShowDialog(this)!=DialogResult.OK || !Path.GetFileName(d.FileName).Equals("python.exe",StringComparison.OrdinalIgnoreCase)) return;
                        python=d.FileName; flags="-I ";
                    }
                }
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python,flags+"\""+path+"\" "+action){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path)});
        } catch(Exception ex) {MessageBox.Show(this,ex.Message,"Orbit");}
    }
    void OrbitRoblox(int quality)
    {
        try {
            if (System.Diagnostics.Process.GetProcessesByName("RobloxPlayerBeta").Length!=0) throw new IOException("Close Roblox first.");
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Roblox","GlobalBasicSettings_13.xml");
            string before=OrbitRead(path);
            var re=new System.Text.RegularExpressions.Regex(@"(<token\s+name=""SavedQualityLevel""\s*>\s*)(10|[0-9])(\s*</token>)");
            if (re.Matches(before).Count!=1) throw new IOException("Unknown Roblox format. Use Esc > Settings > Graphics Quality.");
            string prev=re.Match(before).Groups[2].Value;
            string marker=path+".orbit-quality";
            if (quality<0) {
                if (!File.Exists(marker)) throw new IOException("No saved quality level.");
                string[] vals=File.ReadAllText(marker).Split(',');
                if (vals.Length!=2 || vals[1]!=prev || !int.TryParse(vals[0],out quality) || quality<0 || quality>10)
                    throw new IOException("Quality has changed since the last edit. No changes made.");
            }
            if (quality.ToString()==prev) { MessageBox.Show(this,"Already set.","Roblox"); return; }
            if (MessageBox.Show(this,"Saved graphics quality: "+prev+" -> "+quality+" (0 = automatic).\r\nRoblox may reset this value. Apply?","Roblox",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(tmp,re.Replace(before,"${1}"+quality+"${3}"),new System.Text.UTF8Encoding(false,true));
                if (OrbitRead(path)!=before) throw new IOException("Roblox settings changed.");
                if (File.Exists(marker)) File.Delete(marker);
                using (FileStream fs=new FileStream(marker,FileMode.CreateNew,FileAccess.Write))
                using (StreamWriter w=new StreamWriter(fs)) w.Write(prev+","+quality);
                File.Replace(tmp,path,null);
                MessageBox.Show(this,"Saved. Verify in Roblox > Settings.","Roblox");
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
        } catch(Exception ex) { MessageBox.Show(this,ex.Message,"Roblox"); }
    }
    Control BuildAudio()
    {
        FlowPage p = new FlowPage();
        p.Card("Moondrop LAN").Add(56, Act("Clarity", "Bass-boosted mixes", "eqclarity"),Act("Air", "Bladee and Ecco2k", "eqair"))
            .Add(52,Act("Original", "Previous bundled tuning", "eqlegacy"),Act("Restore", "Undo profile change", "eqrestore"))
            .Add(44,Note("System-wide while Music EQ is enabled. Start at low volume. Profile selection leaves the on/off switch unchanged."));
        p.Card("Spotify").Add(56,Tile("Transfer liked songs", "Review public SoundCloud likes before saving",delegate { OrbitHelper("TransferLikes.py",""); }))
            .Add(48,Note("Requires Python, SoundCloud API credentials and a Spotify developer app. No passwords. Only confirmed matches are added."));
        p.Card("Music EQ").Add(50, Act("Music EQ setup", "install or re-attach audio profile", "eqsetup"));
        return p;
    }
    Control BuildApps()
    {
        FlowPage p = new FlowPage();
        p.Card("Applications").Add(50, Tl("hwinfo", "HWiNFO", "hardware sensors"), Tl("trinity", "Trinity", "art finder"), Link("Uninstaller", "remove apps and review leftovers", "uninstaller"));
        return p;
    }
    Control BuildMaintenance()
    {
        FlowPage p = new FlowPage();
        p.Card("Clean & repair").Add(50, Act("Clean temporary files", "temporary files and caches", "clean"), Act("Flush DNS cache", "network name cache", "dns"))
            .Add(50, Act("Check CuteOS", "verify applied configuration", "check"), Act("Repair CuteOS", "re-apply supported settings", "repair"));
        p.Card("Backup").Add(50, Act("Create backup", "settings, Hub, curves, GPU, plans, BIOS", "backup"), Act("Restore backup", "checked, pick what to restore", "restore"));
        p.Card("Data & help").Add(50, Act("Logs & data", "open CuteOS data folder", "logs"), Act("CuteOS Manual", "open documentation folder", "manual"));
        return p;
    }
    Control BuildRpc()
    {
        FlowPage p = new FlowPage();
        bRpcTab = Sw("Discord Status", "show it on your profile", delegate { app.ToggleRpc(); });
        rpcStatus = Note("Not connected.");
        p.Card("Discord Status").Add(58, bRpcTab, Link("Edit Status", "text, timer and buttons", "rpc-edit"), Link("Status Options", "away, rotating lines, profiles", "rpc-extras")).Add(30, rpcStatus);
        preview = new RpcPreview();
        p.Card("Live preview").AddCapped(132, 560, preview);
        Label setup = Note("Create a Discord application named CuteOS, copy its Application ID into Customize,\nupload the sparkle artwork using your configured image key, and enable activity sharing in Discord privacy settings.");
        p.Card("One-time setup").Add(54, Tile("Save Orbit artwork", "1024 px Discord image", delegate { app.ExportBlob(); }), Tile("Discord developer portal", "create or manage your application", delegate { app.OpenUrl("https://discord.com/developers/applications"); })).Add(44, setup);
        return p;
    }
    Control BuildCuteTool()
    {
        FlowPage p = new FlowPage();
        p.Card("Settings").Add(50, Link("Games", "games and background apps", "games"), Link("System Monitor", "sensors on the taskbar", "monitor"), Link("Now Playing", "music on the taskbar", "nowplaying"));
        p.Card("Updates").Add(50, Link("Updates", "version and update check", "updates"), Act("More options", "rollback, exit and utilities", "more"));
        return p;
    }

    // ---- navigation
    public void Go(string id) { Go(id, true); }
    void Go(string id, bool push)
    {
        string real; if (id != null && alias.TryGetValue(id, out real)) id = real;
        NavPage p; if (id == null || !pages.TryGetValue(id, out p)) return;
        if (currentId == id) { if (!Visible) ShowNearTray(); return; }
        if (push && currentId.Length > 0) { PushHistory(currentId); forward.Clear(); }
        Open(p, push ? 1 : -1);
    }
    readonly Dictionary<string, string> alias = new Dictionary<string, string>(); readonly Stack<string> forward = new Stack<string>(); readonly Dictionary<string, int> scrolls = new Dictionary<string, int>();
    public void Forward() { if (forward.Count == 0) return; string id = forward.Pop(); NavPage p; if (!pages.TryGetValue(id, out p)) return; if (currentId.Length > 0) PushHistory(currentId); forwardMove = true; try { Open(p, 1); } finally { forwardMove = false; } }
    bool forwardMove;
    // recently opened pages and favourites, kept in one small file
    static string NavFile { get { return Path.Combine(Config.Root, "navigation.txt"); } }
    readonly List<string> recent = new List<string>(), favs = new List<string>(); bool navLoaded;
    void LoadNav() { if (navLoaded) return; navLoaded = true; try { foreach (string l in File.ReadAllLines(NavFile)) { string id = l.Length > 2 ? l.Substring(2) : ""; if (!pages.ContainsKey(id)) continue; List<string> t = l[0] == '*' ? favs : recent; if (!t.Contains(id)) t.Add(id); } } catch { } }
    void SaveNav() { try { List<string> l = new List<string>(); foreach (string f in favs) l.Add("* " + f); foreach (string r in recent) l.Add("- " + r); Directory.CreateDirectory(Config.Root); File.WriteAllLines(NavFile, l.ToArray()); } catch { } }
    void Visited(string id) { LoadNav(); if (id == "home" || recent.Count > 0 && recent[0] == id) return; recent.Remove(id); recent.Insert(0, id); if (recent.Count > 8) recent.RemoveRange(8, recent.Count - 8); navDirty = true; }
    bool navDirty;
    public bool IsFavourite(string id) { LoadNav(); return favs.Contains(id); }
    public void Favourite(string id) { LoadNav(); if (!favs.Remove(id)) favs.Add(id); SaveNav(); nav.Invalidate(); }
    /// What an empty search shows: favourites, then the pages opened last.
    List<SearchEntry> Start_() { LoadNav(); List<SearchEntry> l = new List<SearchEntry>(); foreach (string id in favs) Put(l, id, "Favourite"); foreach (string id in recent) if (id != currentId && !favs.Contains(id)) Put(l, id, "Recent"); return l; }
    void Put(List<SearchEntry> l, string id, string kind) { NavPage p; if (!pages.TryGetValue(id, out p)) return; SearchEntry e = new SearchEntry(); e.Title = p.Title; e.Hint = kind + "  \u00b7  " + p.Group; e.Run = delegate { Go(id); }; l.Add(e); }
    void PushHistory(string id)
    {
        history.Push(id);
        if (history.Count > 40) { string[] arr = history.ToArray(); history.Clear(); for (int i = 29; i >= 0; i--) history.Push(arr[i]); }
    }
    public void Back()
    {
        if (history.Count == 0) return;
        string id = history.Pop(); NavPage p; if (currentId.Length > 0) forward.Push(currentId);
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
        SmoothScrollPanel was = FindScroller(old); if (was != null && oldId.Length > 0) scrolls[oldId] = -was.AutoScrollPosition.Y;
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
        // back and forward return to the place where the page was left
        int at; SmoothScrollPanel sp = dir < 0 || forwardMove ? FindScroller(next) : null; if (sp != null && scrolls.TryGetValue(p.Id, out at) && at > 0) sp.AutoScrollPosition = new Point(0, at);
        Visited(p.Id);
        if (old == null) { next.BringToFront(); layer.SendToBack(); return; }
        if (animate && from != null)
        {
            Bitmap to = Snap(next);
            if (to != null)
            {
                layer.From = from; layer.To = to; layer.Dir = dir; layer.T = 0f; layer.Bounds = host.ClientRectangle; layer.Visible = true; layer.BringToFront();
                old.Visible = false; next.Visible = false;
                Motion.Run(165, delegate(float t) { layer.T = t; layer.Invalidate(); }, delegate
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
    void OpenSearch() { search.Begin = Start_(); search.Open(ClientRectangle); }
    void HideHud() { HiddenAt = DateTime.Now; search.Close(); if (navDirty) { navDirty = false; SaveNav(); } Hide(); }

    // ---- layout
    void LayoutShell()
    {
        if (nav == null) return;
        int cw = ClientSize.Width, ch = ClientSize.Height;
        if (IsHandleCreated && WindowState != FormWindowState.Minimized) { try { RECT r; if (GetClientRect(Handle, out r) && r.R - r.L > 200 && r.B - r.T > 200) { cw = r.R - r.L; ch = r.B - r.T; } } catch { } }   // what Windows really gave the window
        int navW = Shell.S(254), barH = Shell.S(86), mx = Shell.S(28);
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
        if (m.Msg == 0x020C && ((m.WParam.ToInt64() >> 16) & 0xffff) == 2) { Forward(); return; }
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
        if (banner!=null) banner.SetMode(mode=="Auto"?"Automatic":mode=="LowLatency"?"Low latency":"Desktop",(String.IsNullOrEmpty(plan)?why:plan) ?? "");
        bAuto.Selected = mode == "Auto"; bLow.Selected = mode == "LowLatency"; bDesk.Selected = mode == "Desktop";
        bClose.On = c.CloseApps; bClose.Sub = c.CloseList.Count + " apps in close list";
        bReport.On = c.MatchReport; bReport.Sub = c.MatchReport ? "recording match data" : "match capture disabled";
        bBoost.On = c.ThreadBoost; bBoost.Sub = !c.ThreadBoost ? "game thread scheduling off" : (Booster.Active ? Booster.RestrainedCount + " placed · " + Booster.DemotedCount + " lowered" + (Booster.Spilling ? " · wide spill" : "") + (DiscordInput.PausedCount > 0 ? " · Discord input paused" : "") : (Core0.Set && !Core0Active ? "reboot needed for core 0" : "ready for a game"));
        bTimer.On = c.TimerOn && c.TimerRes > 0;
        bTimer.Sub = TimerRes.Progress >= 0 ? "testing " + TimerRes.Progress + "%" : !c.TimerTested ? "run the timer test first" : c.TimerRes == 0 ? "no measurable gain" : TimerRes.Ms(c.TimerRes) + " ms while gaming";
        if (bTray != null) bTray.Sub = TrayHost.S == null ? "" : TrayHost.S.SensorsOn ? "on" : "off";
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
