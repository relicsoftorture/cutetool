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
    sealed class Anim { public long T0; public int Ms; public Action<float> Step; public Action Done; }
    static readonly List<Anim> live = new List<Anim>();
    static System.Windows.Forms.Timer clock;
    public static float Ease(float t) { if (t <= 0f) return 0f; if (t >= 1f) return 1f; float u = 1f - t; return 1f - u * u * u; }
    public static bool Off { get { try { return !AtelierPrefs.Animations || (Suppress != null && Suppress()); } catch { return false; } } }
    public static void Run(int ms, Action<float> step, Action done)
    {
        if (ms <= 0 || Off) { step(1f); if (done != null) done(); return; }
        Anim a = new Anim(); a.T0 = System.Diagnostics.Stopwatch.GetTimestamp(); a.Ms = ms; a.Step = step; a.Done = done;
        live.Add(a);
        if (clock == null) { clock = new System.Windows.Forms.Timer(); clock.Interval = 16; clock.Tick += delegate { Pump(); }; }
        if (!clock.Enabled) clock.Start();
    }
    static void Pump()
    {
        Anim[] now = live.ToArray();
        foreach (Anim a in now)
        {
            float t = Off ? 1f : (float)((System.Diagnostics.Stopwatch.GetTimestamp()-a.T0)*1000.0/System.Diagnostics.Stopwatch.Frequency/a.Ms);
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
    public bool Half;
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
        int pad = Shell.S(16), gap = Shell.S(8);
        int y = Title.Length > 0 ? Shell.S(44) : pad;
        foreach (FRow r in rows)
        {
            int n = r.Items.Length, rh = Shell.S(r.H);
            int per = Half ? Math.Max(1,Math.Min(n,(w-2*pad+gap)/Shell.S(147))) : n;
            int iw = Math.Max(1,(w - 2 * pad - gap * (per - 1)) / per);
            if (r.MaxW > 0 && n == 1) iw = Math.Min(iw, Shell.S(r.MaxW));
            for (int i = 0; i < n; i++) r.Items[i].SetBounds(pad + (i%per) * (iw + gap), y+(i/per)*(rh+gap), iw, rh);
            y += ((n+per-1)/per)*(rh+gap);
        }
        SetBounds(Left, Top, w, Math.Max(Shell.S(60), y - gap + pad));
    }
}

class FlowPage : SmoothScrollPanel
{
    readonly List<FlowCard> cards = new List<FlowCard>();
    public FlowPage() { BackColor = Theme.Bg; AutoScrollMargin = new Size(0, Shell.S(20)); }
    public FlowCard Card(string title) { return Card(title,false); }
    public FlowCard Card(string title,bool half) { FlowCard c = new FlowCard(title); c.Half=half; cards.Add(c); Controls.Add(c); return c; }
    public void Clear() { foreach (FlowCard c in cards) { Controls.Remove(c); c.Dispose(); } cards.Clear(); }
    public void Relayout()
    {
        if (cards.Count == 0 || ClientSize.Width < 120) return;
        int w = ClientSize.Width - Shell.S(4), gap = Shell.S(14), y = 0, off = AutoScrollPosition.Y;
        for(int i=0;i<cards.Count;i++){
            FlowCard c=cards[i];if(c.Hidden)continue;
            if(w>=Shell.S(700)&&c.Half&&i+1<cards.Count&&cards[i+1].Half&&!cards[i+1].Hidden){
                FlowCard other=cards[++i];int first=(w-gap)/2; c.LayoutTo(first);other.LayoutTo(w-gap-first);
                c.Location=new Point(0,y+off);other.Location=new Point(first+gap,y+off);
                int h=Math.Max(c.Height,other.Height);c.Height=h;other.Height=h;y+=h+gap;
            }else{c.LayoutTo(w);c.Location=new Point(0,y+off);y+=c.Height+gap;}
        }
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
    public string ActiveSection=""; public string Selected = "", Version = "";
    public event Action<NavPage> PageClick; public event Action<NavGroup> GroupClick; public event Action SearchClick;
    sealed class Hit { public Rectangle R; public NavGroup G; public NavPage P; public int Kind; }
    readonly List<Hit> hits = new List<Hit>(); Hit hover; Bitmap logo; float groupMarker=-1; int markerIndex=-1;
    public ShellNav()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card; Cursor = Cursors.Default; logo=Theme.TrayBitmap(64,Theme.Accent);
    }
    public NavGroup GroupOf(string pageId) { foreach (NavGroup g in Groups) foreach (NavPage p in g.Pages) if (p.Id == pageId) return g; return null; }
    int generation;
    float keyPress;
    public void Expand(NavGroup target, bool animate)
    {
        int serial=++generation;
        if (target==null) return;
        int index=Groups.IndexOf(target);float from=groupMarker<0?index:groupMarker;markerIndex=index;
        Motion.Run(animate ? 165 : 0, delegate(float t) {
            if (generation!=serial || IsDisposed) return;
            keyPress=1f-t;groupMarker=from+(index-from)*t; Invalidate();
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
        Graphics g=e.Graphics; g.Clear(Theme.Bg); hits.Clear();
        int step=Math.Min(Shell.S(51),Math.Max(1,(Height-Shell.S(20))/Math.Max(1,Groups.Count)));
        string icons="⌂▦▣⌨▤◇♫▷▧⚙▥";
        using(Font label=Ui.Reg(8.5f))
        using(Font icon=new Font("Segoe UI Symbol",12))
        using(Pen border=new Pen(Theme.Line)){
            g.DrawLine(border,Width-1,0,Width-1,Height);
            for(int i=0;i<Groups.Count;i++){
                NavGroup group=Groups[i];
                Rectangle r=new Rectangle(Shell.S(8),Shell.S(10)+step*i,Width-Shell.S(16),step-2);
                hits.Add(new Hit{R=r,G=group});
                bool on=group.Pages[0].Id==ActiveSection;
                if(on || (hover!=null&&hover.G==group)) Fill(g,r,on?Theme.PanelHi:Theme.Panel,5);
                if(on)g.FillRectangle(Brushes.White,r.Left,r.Top+7,2,Math.Max(1,r.Height-14));
                Color ink=on?Theme.Text:Theme.Muted;
                Caption(g,new Rectangle(r.X,r.Y,Shell.S(39),r.Height),icons[i%icons.Length].ToString(),icon,ink,true);
                Caption(g,new Rectangle(r.X+Shell.S(41),r.Y,r.Width-Shell.S(41),r.Height),group.Title,label,ink,false);
            }
        }
    }
    protected override void Dispose(bool disposing){if(disposing&&logo!=null){logo.Dispose();logo=null;}base.Dispose(disposing);}
    static void DrawGlyph(Graphics g,int index,int x,int y,int z,Color color)
    {
        float a=z*.75f; using(Pen p=new Pen(color,Math.Max(1.5f,z*.155f))){
            p.StartCap=LineCap.Round;p.EndCap=LineCap.Round;p.LineJoin=LineJoin.Round;
            switch(index){
                case 0:g.DrawLines(p,new PointF[]{new PointF(x-a,y),new PointF(x,y-a),new PointF(x+a,y),new PointF(x+a*.7f,y),new PointF(x+a*.7f,y+a),new PointF(x-a*.7f,y+a),new PointF(x-a*.7f,y)});break;
                case 1:g.DrawArc(p,x-a,y-a*.5f,a*2,a*1.35f,180,180);g.DrawLines(p,new PointF[]{new PointF(x-a,y+a*.2f),new PointF(x-a*.42f,y+a*.65f),new PointF(x,y+a*.15f),new PointF(x+a*.42f,y+a*.65f),new PointF(x+a,y+a*.2f)});g.DrawLine(p,x-a*.5f,y,x-a*.1f,y);g.DrawLine(p,x-a*.3f,y-a*.2f,x-a*.3f,y+a*.2f);break;
                case 2:g.DrawLines(p,new PointF[]{new PointF(x-a,y+a*.5f),new PointF(x-a*.5f,y),new PointF(x,y+a*.25f),new PointF(x+a*.35f,y-a*.7f),new PointF(x+a,y-a*.45f)});break;
                case 3:g.DrawRectangle(p,x-a*.55f,y-a*.55f,a*1.1f,a*1.1f);for(int i=-1;i<=1;i++){float d=i*a*.35f;g.DrawLine(p,x+d,y-a*.55f,x+d,y-a);g.DrawLine(p,x+d,y+a*.55f,x+d,y+a);g.DrawLine(p,x-a*.55f,y+d,x-a,y+d);g.DrawLine(p,x+a*.55f,y+d,x+a,y+d);}break;
                case 4:g.DrawEllipse(p,x-a,y-a,a*2,a*2);g.DrawEllipse(p,x-a*.23f,y-a*.24f,a*.46f,a*.46f);g.DrawLine(p,x+a*.2f,y+a*.8f,x+a*.8f,y+a*.18f);break;
                case 5:g.DrawRectangle(p,x-a,y-a*.65f,a*2,a*1.25f);g.DrawLine(p,x,y+a*.6f,x,y+a);g.DrawLine(p,x-a*.45f,y+a,x+a*.45f,y+a);break;
                case 6:g.DrawLine(p,x-a*.25f,y+a*.3f,x-a*.25f,y-a*.7f);g.DrawLine(p,x-a*.25f,y-a*.7f,x+a*.6f,y-a);g.DrawLine(p,x+a*.6f,y-a,x+a*.6f,y+a*.05f);g.DrawEllipse(p,x-a*.75f,y+a*.1f,a*.5f,a*.5f);g.DrawEllipse(p,x+a*.1f,y-a*.15f,a*.5f,a*.5f);break;
                case 7:g.DrawRectangle(p,x-a,y-a*.6f,a*2,a*1.35f);g.DrawLine(p,x-a,y-a*.05f,x+a,y-a*.05f);break;
                default:g.DrawEllipse(p,x-a*.48f,y-a*.48f,a*.96f,a*.96f);for(int i=0;i<8;i++){double t=i*Math.PI/4;g.DrawLine(p,x+(float)Math.Cos(t)*a*.6f,y+(float)Math.Sin(t)*a*.6f,x+(float)Math.Cos(t)*a,y+(float)Math.Sin(t)*a);}break;
            }
        }
    }

}

static class Pocket
{
    static readonly string[] glyphs={"081c3e7f363636","003e7f6b774100","083e082a7f2a08","7f4141417f081c","0103070e1c3870","7f41417f081c00","0f09090b3b3800","007f41417f5500","2a1c7741771c2a","2030180c183020"};
    public static void Icon(Graphics g,int index,int x,int y,int u,Color color){
        string bits=glyphs[index%glyphs.Length];
        using(SolidBrush b=new SolidBrush(color))for(int j=0;j<7;j++){
            int n=Convert.ToInt32(bits.Substring(j*2,2),16);
            for(int i=0;i<7;i++)if((n&(64>>i))!=0)g.FillRectangle(b,x-7*u/2+i*u,y-7*u/2+j*u,u,u);
        }
    }
    static readonly string[] sprite={
        "..##.........##..","..#w#.......#w#..","..#wp#######pw#..",".#wwwwwwwwwwwww#.",
        ".#wwwwwwwwwwwww#.","#wwwwwwwwwwwwwww#","#www#wwwwwww#www#","#www#wwwwwww#www#",
        "#wppwww#w#wwwppw#",".#wwwwww#wwwwww#.","..##wwwwwwwww##..","...#rrrrryrrr#...",
        "...#wwwwwywww#..#","..#wwwwwwwwwww#.#","..#www#www#www##w","..#www#www#www##.","...###########..."};
    public static void Cat(Graphics g,int cx,int cy,int s,int mood){
        using(SolidBrush brush=new SolidBrush(Color.Black))
        for(int y=0;y<17;y++)for(int x=0;x<17;x++){
            char v=sprite[y][x];if(v=='.')continue;
            if((x==4||x==12)&&y==6&&mood!=0)v='w';
            if(mood==2&&y==7&&(x==3||x==5||x==11||x==13))v='#';
            brush.Color=v=='#'?Color.FromArgb(52,23,37):v=='p'?Color.FromArgb(255,157,144):v=='r'?Theme.Accent:v=='y'?Theme.Accent2:Theme.Text;
            if(Theme.Style=="Cappie" && y<6 && v!='#')brush.Color=y==5?Theme.Panel:Color.FromArgb(105,144,230);
            if(Theme.Style=="Phoenix" && y<3 && v!='#')brush.Color=Theme.Accent;
            g.FillRectangle(brush,cx-17*s/2+x*s,cy-17*s/2+y*s,s,s);
        }
    }
}

class OrbitBanner : Control
{
    string mode="Automatic",detail="Switch power plans when a game starts";
    readonly System.Windows.Forms.Timer pulse=new System.Windows.Forms.Timer();
    Bitmap[] frames; Bitmap logo; int tick,scene; long lastSample;
    double cpu=-1,ram=-1,gpu=-1;long previousIdle,previousTotal;
    [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [StructLayout(LayoutKind.Sequential)]struct Mem { public uint Size,Load;public ulong Total,Avail,Page,PageAvail,Virtual,VirtualAvail,Extended; }
    [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref Mem m);
    public OrbitBanner(){
        DoubleBuffered=true;ResizeRedraw=true;BackColor=Theme.Card;Cursor=Cursors.Hand;TabStop=true;AccessibleRole=AccessibleRole.PushButton;
        AccessibleName="Change ambient background";logo=Theme.TrayBitmap(128,Theme.Accent);
        pulse.Interval=90;pulse.Tick+=delegate{
            if(!CanAnimate){pulse.Stop();return;}
            tick=(tick+1)%240;Sample();
            Invalidate();
        };
    }
    bool CanAnimate {get{return Visible&&IsHandleCreated&&!IsDisposed&&!Motion.Off&&AtelierPrefs.Ambient&&Hud.OwnWindowInFront();}}
    public void Sync(){if(pulse!=null&&!IsDisposed){if(CanAnimate&&!pulse.Enabled){Sample();pulse.Start();}else if(!CanAnimate)pulse.Stop();}}
    public bool Animating {get{return pulse.Enabled;}}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);Sync();}
    protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);Sync();}
    protected override void Dispose(bool disposing){if(disposing){pulse.Dispose();FreeFrames();if(logo!=null)logo.Dispose();}base.Dispose(disposing);}
    void FreeFrames(){if(frames!=null){foreach(Bitmap b in frames)if(b!=null)b.Dispose();frames=null;}}
    protected override void OnClick(EventArgs e){scene=(scene+1)%3;tick=0;FreeFrames();Invalidate();base.OnClick(e);}
    protected override void OnKeyDown(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter){OnClick(EventArgs.Empty);e.Handled=true;}base.OnKeyDown(e);}
    public void SetMode(string title,string hint){Sync();if(Visible&&Hud.OwnWindowInFront()&&!Motion.Off)Sample();if(title==mode&&detail==hint){if(Visible&&!Animating)Invalidate();return;}mode=title;detail=hint;Invalidate();}
    void Sample(){
        long now=System.Diagnostics.Stopwatch.GetTimestamp();if(now-lastSample<System.Diagnostics.Stopwatch.Frequency)return;lastSample=now;
        long idle,kernel,user;if(GetSystemTimes(out idle,out kernel,out user)){
            long total=kernel+user;if(previousTotal>0&&total>previousTotal)cpu=Math.Max(0,Math.Min(100,100d*(1d-(double)(idle-previousIdle)/(total-previousTotal))));
            previousIdle=idle;previousTotal=total;
        }
        Mem m=new Mem();m.Size=(uint)Marshal.SizeOf(typeof(Mem));if(GlobalMemoryStatusEx(ref m))ram=m.Load;
        gpu=Ts.Wanted&&!Ts.Paused&&Ts.Ok[Ts.GPU]?Ts.Val[Ts.GPU]:-1;
    }
    void BuildFrames(){
        if(frames!=null)return;frames=new Bitmap[24];
        for(int i=0;i<frames.Length;i++){
            Bitmap b=new Bitmap(384,100);
            using(Graphics g=Graphics.FromImage(b)){
                Rectangle r=new Rectangle(0,0,b.Width,b.Height);g.Clear(Theme.Card);
                using(LinearGradientBrush bg=new LinearGradientBrush(r,Theme.Card,Shell.Mix(Theme.PanelHi,Theme.Bg,.2f),20f+scene*38f))g.FillRectangle(bg,r);
                double t=i*Math.PI*2/frames.Length;
                Color[] colors={Theme.Accent2,Theme.Accent};
                for(int j=0;j<2;j++){
                    float cx=(float)(b.Width*(.6+j*.25)+Math.Sin(t+j*2)*b.Width*.13);
                    float cy=(float)(b.Height*(.15+j*.6)+Math.Cos(t+j)*b.Height*.25);
                    using(GraphicsPath path=new GraphicsPath()){
                        path.AddEllipse(cx-155,cy-78,310,156);
                        using(PathGradientBrush glow=new PathGradientBrush(path)){glow.CenterColor=Color.FromArgb(j==0?105:82,colors[(j+scene)%2]);glow.SurroundColors=new Color[]{Color.FromArgb(0,colors[(j+scene)%2])};g.FillPath(glow,path);}
                    }
                }
            }
            frames[i]=b;
        }
    }
    static string Readout(double v){return v<0?"—":Math.Round(v)+"%";}
    void Metric(Graphics g,int x,int y,int w,string name,double value){
        using(Font label=Ui.Reg(8))using(Font num=Ui.Semi(13)){
            TextRenderer.DrawText(g,name,label,new Rectangle(x,y,w,Shell.S(17)),Theme.Muted,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g,Readout(value),num,new Rectangle(x,y+Shell.S(18),w,Shell.S(26)),Theme.Text,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
        }
        Rectangle r=new Rectangle(x,y+Shell.S(49),Math.Max(1,w-Shell.S(12)),Shell.S(4));
        using(SolidBrush bg=new SolidBrush(Theme.Line))g.FillRectangle(bg,r);
        if(value>=0)using(SolidBrush b=new SolidBrush(Theme.Accent2))g.FillRectangle(b,r.X,r.Y,(int)(r.Width*Math.Max(0,Math.Min(100,value))/100),r.Height);
    }
    protected override void OnPaint(PaintEventArgs e){
        if(Width<20||Height<20)return;
        Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.InterpolationMode=InterpolationMode.HighQualityBilinear;BuildFrames();
        Rectangle r=new Rectangle(1,1,Width-2,Height-2);
        using(GraphicsPath path=Theme.Round(r,Shell.S(17))){
            GraphicsState state=g.Save();g.SetClip(path);
            int i=(Motion.Off||!AtelierPrefs.Ambient)?0:tick/10;g.DrawImage(frames[i],r);
            if(!Motion.Off&&AtelierPrefs.Ambient&&tick%10!=0){
                using(ImageAttributes attr=new ImageAttributes()){ColorMatrix m=new ColorMatrix();m.Matrix33=(tick%10)/10f;attr.SetColorMatrix(m);g.DrawImage(frames[(i+1)%frames.Length],r,0,0,384,100,GraphicsUnit.Pixel,attr);}
            }
            int pad=Shell.S(22),right=Width>=Shell.S(610)?Width*49/100:Width*56/100;
            using(Font head=Ui.Semi(9))using(Font title=Ui.Semi(24))using(Font body=Ui.Reg(9)){
                TextFormatFlags f=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding;
                TextRenderer.DrawText(g,"Performance mode",head,new Rectangle(pad,Shell.S(17),right-pad,Shell.S(22)),Theme.Accent2,f);
                TextRenderer.DrawText(g,mode,title,new Rectangle(pad,Shell.S(43),right-pad,Shell.S(43)),Theme.Text,f);
                TextRenderer.DrawText(g,detail,body,new Rectangle(pad,Shell.S(91),right-pad,Shell.S(26)),Theme.Muted,f);
                TextRenderer.DrawText(g,new string[]{"Moonrise","Peach dusk","Dreamwave"}[scene]+"  ·  Click to change",body,new Rectangle(pad,Height-Shell.S(31),right-pad,Shell.S(20)),Theme.Accent,f);
            }
            int mw=(Width-right-Shell.S(13))/3;
            if(mw>Shell.S(45)){Metric(g,right,Shell.S(41),mw,"CPU",cpu);Metric(g,right+mw,Shell.S(41),mw,"RAM",ram);Metric(g,right+mw*2,Shell.S(41),mw,"GPU",gpu);}
            if(logo!=null&&Width>Shell.S(700))g.DrawImage(logo,new Rectangle(Width-Shell.S(49),Shell.S(10),Shell.S(29),Shell.S(29)));
            g.Restore(state);using(Pen pen=new Pen(Focused?Theme.Accent:Theme.Line))g.DrawPath(pen,path);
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
        float tx = Shell.S(48) + Shell.S(50) * back;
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
        using(Font f=Ui.Semi(10)) TextRenderer.DrawText(g,canBack?"CuteTool   /   "+Title:"CuteTool",f,new Rectangle((int)tx,0,Math.Max(1,Width-(int)tx-Shell.S(140)),Height),Theme.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        if(!canBack)using(Bitmap logo=Theme.TrayBitmap(24,Color.White))g.DrawImage(logo,Shell.S(15),Shell.S(12),Shell.S(24),Shell.S(24));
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
        int slide = Shell.S(34); float spring = 1f-(1f-T)*(float)Math.Cos(T*2.35);
        if (From != null) Shell.Alpha(g, From, (int)(-Dir * slide * 0.4f * T), 0, 1f - Math.Min(1f, T * 1.7f));
        if (To != null) Shell.Alpha(g, To, (int)(Dir * slide * (1f - spring)), 0, Math.Max(0f, (T - 0.15f) / 0.85f));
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
    Control current; string currentId = ""; Action finishTransition;
    string version = "";
    public DateTime HiddenAt = DateTime.MinValue;
    DateTime shownAt = DateTime.MinValue, lastNav = DateTime.MinValue; int navDepth;
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    public static bool OwnWindowInFront()
    {
        try { uint pid; IntPtr fg = GetForegroundWindow(); if (fg == IntPtr.Zero) return false; GetWindowThreadProcessId(fg, out pid); return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id; }
        catch { return false; }
    }
    public bool Minimised { get { return WindowState == FormWindowState.Minimized; } }
    public string LastError = "";   // set when a page could not be built (checked by the CI UI test)

    public Hud(TrayApp a)
    {
        app = a;
        MonoPanel.Palette();
        using (Graphics g0 = Graphics.FromHwnd(IntPtr.Zero)) Shell.K = Math.Max(1f, g0.DpiX / 96f);
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = true; StartPosition = FormStartPosition.Manual; Text = "CUTETOOL";
        BackColor = Theme.Bg; ForeColor = Theme.Text; KeyPreview = true; AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        try { version = File.ReadAllText(Path.Combine(Config.Root, @"PUPPYTOOL\version.txt")).Trim(); } catch { }
        try { Icon = Theme.AppIcon(64, Theme.Accent); } catch { }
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
        groups.Clear(); entries.Clear();
        Section("HOME","Overview","CuteOS and game automation","quickBoost|ThreadBoost|Game thread placement","quickDiscord|Discord input|Runs while ThreadBoost is on","!check|Check CuteOS|Verify installed configuration","!repair|Repair CuteOS|Reapply the installed baseline","gameprofiles","games","compare");
        Section("CPU","CPU","ThreadBoost and scheduling","threadboost","discord-input","scheduler","performance-lab","interrupts","latency|ISR / DPC test|Inspect driver execution times","!boostlog|Thread Director log|Review thread placement");
        Section("GPU","NVIDIA","Driver profiles and utilities","@nvprofile|Apply NVIDIA profile|Import the bundled CuteOS settings","@nvpi|Profile Inspector|Edit global and per-game driver settings","@nvtoolkit|NvToolKit|NVIDIA utilities","@nvclean|NVCleanstall|Customize driver components","@afterburner|Afterburner|Clock and fan controls");
        Section("INPUT","Input","Peripheral routing","pointer|Mouse|Pointer speed and scrolling","typing|Keyboard|Repeat speed and delay","devicemap|USB controllers|Inspect connected devices and controllers","interrupts|Interrupt affinity|Review device placement");
        Section("DISPLAY","Display","Monitor configuration","windisplay","display","cru");
        Section("DESKTOP","Desktop","Shell and taskbar","winrust","tray|Media bar and TraySense|Playback, placement and sensors","trayicons");
        Section("AUDIO","Audio","Playback and Discord","!eqsetup|Apply EQ profile|Set up Equalizer APO for Moondrop LAN","rpc","rpc-edit","rpc-extras");
        Section("STARTUP","Startup","Sign-in applications","startup");
        Section("APPS","Apps","Uninstall and review leftovers","uninstaller");
        Section("SETTINGS","Settings","CuteTool preferences","~tray|Minimize to tray|Keep ThreadBoost running","updates|Updates|Check for new releases","~motion|Reduced motion|Interface animations","!more|More options|Rollback, exit and utilities");
        Page(Group("monoBIOS","BIOS"),"monoBIOS","BIOS","Firmware export","scewin",delegate{return new FirmwareView(app!=null);}).NoCache=true;
        Page(new NavGroup{Title="INPUT"},"pointer","Mouse","Pointer and wheel","",delegate{return new InputWorkbench(true);}).NoCache=true;
        Page(new NavGroup{Title="INPUT"},"typing","Keyboard","Repeat and delay","",delegate{return new InputWorkbench(false);}).NoCache=true;
        sectionMap["pointer"]=sectionMap["typing"]="monoINPUT";
        entries.Add(new SearchEntry{Title="BIOS",Hint="Read firmware settings",Keys="scewin bios",Run=delegate{Go("monoBIOS");}});
        nav.Groups = groups;
        nav.PageClick += delegate(NavPage p) { Go(p.Id); };
        nav.GroupClick += delegate(NavGroup gr) { if (nav.GroupOf(currentId) != gr || gr.Pages[0].Id != currentId) { NavPage first = gr.Pages.Count > 0 ? gr.Pages[0] : null; if (first != null) Go(first.Id); } else nav.Expand(gr, true); };
        nav.SearchClick += delegate { OpenSearch(); };
        bar.BackClick += delegate { Back(); };
        bar.MinClick += delegate { WindowState = FormWindowState.Minimized; };
        bar.CloseClick += delegate { Close(); };
        search.SetEntries(entries);
        search.Chosen += delegate(SearchEntry s) { if (s.Run != null) s.Run(); };
        search.Closed += delegate { if (current != null) current.Focus(); };

        // The HUD hides when you click another program. It must NOT hide because one of CuteTool's own windows or dialogs took the focus
        // (a tool page being built, the GitHub-updates page, a message box): that was the "GitHub updates closes CuteTool" bug.
        Activated += delegate { if(banner!=null)banner.Sync(); };
        Deactivate += delegate { if(banner!=null)banner.Sync(); };
        KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.K) { OpenSearch(); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape && !search.Visible) { if (history.Count > 0) Back(); else HideHud(); e.Handled = true; }
            else if (!search.Visible && e.Modifiers==Keys.Control && e.KeyValue>=(int)Keys.D1 && e.KeyValue<=(int)Keys.D9) {
                int i=e.KeyValue-(int)Keys.D1;
                if(i<groups.Count) { Go(groups[i].Pages[0].Id); e.SuppressKeyPress=true; }
            }
            else if (e.Alt && e.KeyCode == Keys.Left) { Back(); e.Handled = true; }
            else if (!e.Control && !e.Alt && !(ActiveControl is TextBoxBase) && PageKey(e.KeyCode)) e.Handled = true;
        };
        cache["home"] = pages["home"].Build(); cache["rpc"] = pages["rpc"].Build();   // Refresh2 / RefreshRpc write to these
        LayoutShell();
        Go("monoHOME", false);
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
    readonly Dictionary<string,string> sectionMap=new Dictionary<string,string>();
    void Section(string title,string caption,string hint,params string[] rows)
    {
        string key="mono"+title;
        NavGroup group=Group(key,title);
        for(int i=0;i<rows.Length;i++){
            string id=rows[i].Split('|')[0];
            if(pages.ContainsKey(id)){
                if(!sectionMap.ContainsKey(id))sectionMap[id]=key;
                if(rows[i]==id)rows[i]+="|"+pages[id].Title+"|"+pages[id].Hint;
            }
        }
        Page(group,key,caption,hint,title,delegate{
            return new MonoPanel(caption,hint,rows,delegate(string id){
                if(id=="quickBoost"){if(app!=null)app.ToggleBoost();}
                else if(id=="quickDiscord"){
                    if(app==null)return;
                    app.Cfg.DiscordInBoost=!app.Cfg.DiscordInBoost;
                    DiscordInput.Mode=app.Cfg.DiscordMode;
                    app.Cfg.Save();
                }
                else if(id[0]=='!')app.Action(id.Substring(1));
                else if(id[0]=='@')app.Tool(id.Substring(1));
                else Go(id);
            },delegate(string id){return app!=null && (id=="quickBoost"?app.Cfg.ThreadBoost:app.Cfg.DiscordInBoost);});
        }).NoCache=true;
        entries.Add(new SearchEntry{Title=caption,Hint=hint,Keys=title+" "+String.Join(" ",rows),Run=delegate{Go(key);}});
    }
    void BuildPages()
    {
        NavGroup area0 = Group("home", "Home");
        Page(area0, "home", "Overview", "This PC, quick actions and game automation", "controls modes thread boost timer music eq Dashboard", BuildHome);
        Page(area0, "welcome", "Welcome", "Four steps to set up CuteTool", "welcome setup first run start look games discord", delegate { return new WelcomePage(delegate(string id) { Go(id); }); }).NoCache = true;
        Tool(area0, "intelligence", "System scan", "System scan and recommendations", "scan advice CuteTool Intelligence", delegate { return new IntelligenceForm(app); }, "diagnostics");
        Page(area0, "maintenance", "Maintenance", "Clean, check, repair, backup and logs", "clean dns repair backup restore logs manual", BuildMaintenance);
        Page(area0, "restore", "Restore points", "Create and roll back restore points", "restore point system restore rollback", delegate { return new RestorePage(); }).NoCache = true;
        Page(area0, "packs", "Settings packs", "Add your own switches from a JSON file", "packs json registry tweaks custom settings", delegate { return new PacksPage(); }).NoCache = true;
        Page(area0, "cutetool", "Settings", "Games, tray, GitHub updates, rollback", "update github rollback exit Settings & updates", BuildCuteTool);
        Page(area0, "updates", "Updates", "Version, token and update check", "update token GitHub updates", delegate { return new UpdatesPanel(app); }).NoCache=true;
        NavGroup area1 = Group("play", "Play");
        Page(area1, "gameprofiles", "Game profiles", "Fortnite, Roblox and KovaaK's", "graphics competitive balanced import orbit southtowne roblox fortnite kovaaks", OrbitGames);
        Page(area1, "library", "Game library", "Steam, Epic, Riot and Prism games, play time", "games library steam epic riot prism minecraft launch play time sessions recap", delegate { return new GameLibraryPage(); }).NoCache = true;
        Tool(area1, "games", "Game rules", "Which programs are games, what closes while you play", "games close list Games & apps", delegate { return app==null ? new SettingsForm(new Config(),"") : app.NewGamesEditor(); }, "cutetool");
        Page(area1, "clips", "Clip organizer", "Sort NVIDIA, Medal and Game Bar clips by game", "clips medal nvidia shadowplay game bar recordings sort organize", delegate { return new ClipPage(); }).NoCache = true;
        Page(area1, "streamer", "Stream privacy", "Hide icons, silence popups and mask Discord", "streamer privacy stream obs share screen hide icons notifications Streamer privacy mode", delegate { return new StreamerPage(); }).NoCache = true;
        Page(area1, "discord-input", "Discord input", "Part of Thread boost: pause Discord's keyboard and mouse watcher thread while you play", "discord input thread keybind overlay push to talk suspend pause polling", delegate { return new DiscordInputPage(app); }).NoCache = true;
        NavGroup area2 = Group("tune", "Tuner");
        Page(area2, "processes", "Processes", "CPU usage, memory and thread counts", "tuner process manager live priority threads affinity", BuildProcesses).NoCache=true;
        Page(area2, "diagnostics", "Diagnostics", "Latency, scan, thread log, timer test, match history", "dpc isr latency intelligence thread director timer diary", BuildDiagnostics);
        Page(area2, "threadboost", "ThreadBoost", "How game threads are placed, live view, anti-cheat choice", "thread boost scheduler e-cores core 0 adaptive thread director game threads diagnostics", delegate { return new ThreadBoostPage(app, delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area2, "performance-lab", "Performance lab", "Reversible kernel trials and interrupt workload", "mmcss kernel ready queue hags preemption quantum interrupt benchmark", delegate { return new PerformanceLabPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area2, "compare", "Compare", "Test a setting in a match, compare matches, history", "benchmark compare ab test presentmon regression history frame times 1% low", delegate { return new ComparePage(app); }).NoCache = true;
        Page(area2, "optimizations", "Optimizations", "Every performance setting: evidence, conflicts, restore", "optimizations inventory evidence conflicts registry tweak audit restore default", delegate { return new OptimizationsPage(); }).NoCache = true;
        Tool(area2, "latency", "Driver latency", "Per-driver execution time and CPU map", "dpc isr stutter DPC / ISR latency", delegate { return new LatencyForm(app); }, "diagnostics");
        Tool(area2, "power", "Power plans", "Every Windows power setting in plain words", "power plan cpu boost", delegate { return new PowerForm(); }, "");
        Tool(area2, "scheduler", "CPU scheduler", "Processor sets and masks", "cores e-cores affinity cpu set", delegate { return SystemTools.NewScheduler(); }, "");
        Tool(area2, "interrupts", "Interrupts", "MSI and device CPU policy", "msi irq device affinity Interrupt affinity", delegate { return SystemTools.NewInterrupts(); }, "");
        Page(area2, "tweaks", "Windows tweaks", "Privacy, Explorer, sign-in and background settings: status, switch, undo", "tweaks optimize privacy telemetry ai copilot services registry policies status undo recommended", delegate { return new TweaksPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area2, "tweak-history", "Tweak history", "Every change from the tweaks list, with undo", "history undo revert tweaks batch log", delegate { return new TweakHistoryPage(); }).NoCache = true;
        NavGroup area3 = Group("devices", "Devices");
        Tool(area3, "hardware", "Hardware Hub", "Specs, health checks, tuning, BIOS advisor", "gpu ram cpu temps bios advisor", delegate { HardwareForm.RunTool = delegate(string t) { app.Tool(t); }; return new HardwareForm(); }, "");
        Page(area3, "gpu", "NVIDIA & GPU", "Profiles, driver installer, Afterburner", "nvidia driver afterburner nvcleanstall inspector", BuildGpu);
        Page(area3, "gputune", "GPU tuning", "Clocks, scheduling, preemption, low latency", "gpu tuning hags preemption pstate clocks reflex low latency shader cache", delegate { return new GpuTunePage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area3, "device-check", "Driver status", "Check local devices and review updates", "missing drivers optional security updates", delegate{return BuildSystemList(true);}).NoCache=true;
        Page(area3, "drivers", "Driver manager", "Install, compare and go back", "nvidia driver install rollback physx hd audio control panel dependencies footprint", delegate { return new DriverPage(app); }).NoCache = true;
        Page(area3, "network", "Network tuning", "Adapter settings, tests, recovery", "network ethernet realtek nic interrupt moderation rss buffers latency jitter udp", delegate { return new NetworkPage(app); }).NoCache = true;
        Page(area3, "devicemap", "Device map", "Interrupts, controllers and what depends on what", "device map topology interrupts msi msi-x usb controller parent affinity dependencies", delegate { return new DeviceMapPage(delegate(string id) { Go(id); }); }).NoCache = true;
        Page(area3, "windisplay", "Screen modes", "Windows display settings: resolution, refresh rate, scaling, orientation, primary display, GPU scaling", "scaling dpi resolution refresh rate orientation primary monitor gpu scaling aspect stretch windows display Scaling & modes", delegate { return new WinDisplayPage(this, app); }).NoCache = true;
        Page(area3, "display", "Display profiles", "Display profiles: ready-made EDID / DisplayID profiles with automatic rollback", "monitor resolution refresh edid displayid cru manager", delegate { return new DisplayPage(this, app); }).NoCache = true;
        Page(area3, "cru", "Display editor", "CRU-style editor: resolutions, refresh rates, range limits, FreeSync and HDMI blocks", "cru custom resolution refresh rate edid displayid timing freesync hdmi range limits editor", delegate { return new CruPage(this, app); }).NoCache = true;
        Page(area3, "firmware", "Firmware", "BIOS editor and hidden settings export", "bios scewin BIOS & firmware", BuildFirmware);
        NavGroup area5 = Group("desktop", "Desktop");
        Page(area5, "wallpaper", "Wallpaper", "Per-monitor wallpaper, slideshow and time-of-day sets", "wallpaper background slideshow monitor image morning night", delegate { return new WallpaperPage(this); }).NoCache = true;
        Page(area5, "winrust", "WinRust", "Rust desktop and Windows tools", "rust shell explorer search task manager taskbar lightweight rollback", BuildWinRust).NoCache = true;
        Page(area5, "trayicons", "Tray icons", "Show or hide each taskbar corner icon", "tray icons overflow notification area hide show", delegate { return new TrayIconsPage(); }).NoCache = true;
        Tool(area5, "tray", "Media bar", "Media bar, sensors and placement", "taskbar widget sensors Tray customization", delegate { return new TrayForm(); }, "cutetool");
        Page(area5, "desktopicons", "Desktop icons", "Save and restore icon positions", "desktop icons layout positions save restore resolution game scrambled", delegate { return new DesktopIconsPage(); }).NoCache = true;
        Page(area5, "behaviour", "Snap & previews", "Window snapping, recent items, taskbar previews", "snap layouts recent jump list thumbnail preview shake Snap, recents and previews", delegate { return new WindowBehaviourPage(); }).NoCache = true;
        Page(area5, "winactions", "Window actions", "Keep on top, opacity, picture-in-picture, force close", "window pin top opacity transparent picture pip force close kill frozen", delegate { return new WinActionsPage(); }).NoCache = true;
        Page(area5, "folders", "Folder views", "One view everywhere, navigation pane cleanup", "explorer view details navigation pane onedrive network linux", delegate { return new FoldersPage(); }).NoCache = true;
        Page(area5, "context", "Context menu", "Copy path, Terminal here, New templates, Send to", "context menu copy path terminal new template send to Right-click menu", delegate { return new ContextPage(); }).NoCache = true;
        Page(area5, "notify", "Notifications", "Per-app notification rules", "notifications banner silent off apps toast", delegate { return new NotificationsPage(); }).NoCache = true;
        NavGroup area6 = Group("media", "Media");
        Page(area6, "audio", "Music & EQ", "Moondrop LAN and Spotify transfer", "equalizer apo eq music transfer soundcloud spotify liked songs Audio", BuildAudio);
        Page(area6, "rpc", "Rich Presence", "Status, preview and one-time setup", "discord rpc presence", BuildRpc);
        Tool(area6, "rpc-edit", "Edit presence", "Title, details, timer and buttons", "discord application id timer Customize presence", delegate { return app==null ? new RpcForm(new RpcSettings()) : app.NewRpcEditor(); }, "rpc");
        Page(area6, "rpc-extras", "Presence extras", "Away status, rotating lines, profiles, conflict helper", "discord rpc afk away rotate profile placeholder conflict riot", delegate { return new RpcExtrasPage(app); }).NoCache = true;
        NavGroup area7 = Group("storage", "Storage");
        Page(area7, "space", "Storage map", "A map of what takes the space on a drive", "disk space treemap largest folders Space map", delegate { return new SpacePage(); }).NoCache = true;
        Page(area7, "dupes", "Duplicate finder", "Find identical files, keep the newest", "duplicate files copies hash recycle", delegate { return new DuplicatePage(); }).NoCache = true;
        Page(area7, "downloads", "Downloads", "Move everything in Downloads to a folder named old on the Desktop", "downloads old archive move clean empty desktop folder Archive downloads", delegate { return new DownloadsArchivePage(); }).NoCache = true;
        Page(area7, "rename", "Bulk rename", "Find and replace, regex, numbering, case, with a live preview", "rename regex number files batch", delegate { return new RenamePage(); }).NoCache = true;
        Page(area7, "images", "Images", "Resize, convert and strip metadata", "image resize convert png jpg metadata exif", delegate { return new ImagePage(); }).NoCache = true;
        Page(area7, "hash", "Hash and unblock", "Check a download's hash, remove the internet mark", "hash sha256 md5 verify unblock zone identifier download", delegate { return new HashPage(); }).NoCache = true;
        Page(area7, "filelock", "Locked files", "Which programs hold a file open", "locked file in use restart manager handle What is using this file", delegate { return new LockPage2(); }).NoCache = true;
        Page(area7, "movelink", "Move & link", "Move a big folder to another drive and leave a link", "move folder junction link drive game cache Move and link", delegate { return new MoveLinkPage(); }).NoCache = true;
        NavGroup area8 = Group("system", "System");
        Page(area8, "services", "Services", "Filter by service, state or startup type", "services startup tasks windows service manager", delegate{return BuildSystemList(false);}).NoCache=true;
        Tool(area8, "startup", "Startup", "Choose what starts with Windows", "autoruns", delegate { return SystemTools.NewAutoruns(); }, "");
        Page(area8, "apps", "Apps & tools", "Install apps or manage existing software", "install browsers firefox chrome steam discord launchers winget uninstall hwinfo trinity", BuildApps);
        Page(area8, "uninstaller", "Uninstaller", "Remove apps with the registered uninstaller, then review leftovers", "uninstall remove apps leftovers cleanup", delegate { return new UninstallerPage(this, app); }).NoCache = true;
        Page(area8, "features", "Windows features", "Optional features such as .NET 3.5 and WSL", "dism optional features wsl dotnet hyper-v sandbox", delegate { return new FeaturesPage(); }).NoCache = true;
        Page(area8, "signin", "Sign-in", "Lock screen and automatic sign-in", "sign in lock screen autologon password", delegate { return new SignInPage(); }).NoCache = true;
        Page(area8, "power-timer", "Sleep timers", "Restart to BIOS, sleep and shutdown timer, keep awake", "bios uefi advanced startup sleep shutdown timer keep awake Timers and keep awake", delegate { return new PowerPage(); });
        Page(area8, "env", "Environment", "Edit PATH and your environment variables safely", "path environment variables env Path and variables", delegate { return new EnvPage(); }).NoCache = true;
        Page(area8, "hosts", "Hosts file", "Entries with switches and backups", "hosts dns block", delegate { return new HostsPage(); }).NoCache = true;
        Page(area8, "ports", "Port owners", "Which program listens on which port", "port netstat listening tcp udp", delegate { return new PortsPage(); }).NoCache = true;
        Page(area8, "regjump", "Registry jump", "Open Registry Editor at a key, favourites, export", "registry regedit favourites jump reg", delegate { return new RegistryPage(); }).NoCache = true;

        // quick actions in search (they run, they don't navigate)
        string[][] acts = new string[][] {
            new string[] { "clean", "Clean temporary files", "temporary files and caches", "temp cache junk" },
            new string[] { "dns", "Flush DNS cache", "network name cache", "network" },
            new string[] { "check", "Check CuteOS", "verify applied configuration", "verify" },
            new string[] { "repair", "Repair CuteOS", "reapply OS baseline and installed components", "fix" },
            new string[] { "health-stability", "Stability report", "WHEA, crash events and ZIP", "diagnostics health" },
            new string[] { "health-snapshot", "Configuration snapshot", "save current configuration", "diagnostics health" },
            new string[] { "health-compare", "Compare configuration", "changes since baseline", "diagnostics health" },
            new string[] { "health-drivers", "Driver-store audit", "older unbound packages", "diagnostics health" },
            new string[] { "health-clean", "Selective cleanup", "export before removal", "diagnostics health" },
            new string[] { "health-experiment", "Latency experiments", "scheduler and packet coalescing", "diagnostics health" },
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

    OrbitBanner banner;
    Control BuildHome()
    {
        FlowPage p = new FlowPage();
        bAuto = Tile("Automatic", "Switch with games", delegate { app.SetMode("Auto"); }); bAuto.Selected = true;
        bLow = Tile("YURI", "Low latency", delegate { app.SetMode("LowLatency"); });
        bDesk = Tile("Desktop", "Everyday use", delegate { app.SetMode("Desktop"); });
        bLow.Dot = Theme.Low; bDesk.Dot = Theme.Desk;
        banner=new OrbitBanner();
        p.Card("").Add(148,banner).Add(52,bLow);
        p.Card("Performance",true).Add(54,Link("CPU scheduler","Core masks","scheduler"),Link("Interrupts","Device affinity","interrupts"))
            .Add(54,Link("Latency","Driver timing","latency"),Link("Processes","Tuner","processes"))
            .Add(54,Link("Power","Plans","power"),Link("Compare","Frame times","compare"));
        p.Card("Desktop",true).Add(54,Link("Wallpaper","Backgrounds","wallpaper"),Link("WinRust","Desktop engine","winrust"))
            .Add(54,Link("Media bar","Playback and placement","tray"),Link("Music & EQ","Moondrop LAN","audio"))
            .Add(54,Link("Games","Profiles","gameprofiles"),Link("Game library","Launch a game","library"));
        Specs(p);
        p.Card("System tools",true).Add(50,Link("Apps","Install or remove","apps"),Link("Drivers","Scan and manage","device-check"))
            .Add(50,Link("Startup","Logon entries","startup"),Link("Services","State and startup","services"))
            .Add(50,Link("Network","Adapters","network"),Link("Firmware","BIOS tools","firmware"));
        p.Card("Utilities",true).Add(50,Link("System scan","Review your PC","intelligence"),Link("Optimizations","Evidence","optimizations"))
            .Add(50,Tile("Tasks","Task Scheduler",delegate{OpenUtility("taskschd.msc");}),Tile("Security updates","Windows Update",delegate{OpenUtility("ms-settings:windowsupdate");}))
            .Add(50,Tile("Snip","Screen capture",delegate{OpenUtility("ms-screenclip:");}),Link("Updates","CuteTool","updates"))
            .Add(50,Link("Repair","Maintenance","maintenance"),Link("Settings","CuteTool","cutetool"));
        bBoost = Sw("ThreadBoost", "Schedule game threads", delegate { app.ToggleBoost(); });
        bClose = Sw("Background apps", "close / lower apps", delegate { app.ToggleClose(); });
        bReport = Sw("Match report", "capture performance", delegate { app.ToggleReport(); });
        bTimer = Sw("Timer resolution", "game timer", delegate { app.ToggleTimer(); });
        bEq = Sw("Music EQ", "system-wide listening", delegate { app.Action("eq"); });
        bRpcHome = Sw("Discord presence", "CuteOS Rich Presence", delegate { app.ToggleRpc(); });
        p.Card("When a game starts",true).Add(54, bBoost, bClose).Add(54, bReport, bTimer);
        p.Card("Desktop and games",true).Add(54, bEq, bRpcHome);
        TweakDash.AddCards(p, delegate(string id) { Go(id); });
        p.Card("Maintenance").Add(50, Act("Clean temporary files", "temporary files and caches", "clean"), Act("Flush DNS cache", "network name cache", "dns"))
            .Add(50, Act("Check CuteOS", "verify applied configuration", "check"), Act("Repair CuteOS", "reapply OS baseline and installed components", "repair"));
        bTray = Tile("Tray customization", "media bar, sensors and placement", delegate { Go("tray"); });
        p.Card("Taskbar experience").Add(50, bTray);
        footer = new Label(); footer.Font = Ui.Reg(8.5f); footer.ForeColor = Theme.Muted; footer.BackColor = Color.Transparent; footer.AutoSize = false;
        p.Card("Recent activity").Add(44, footer).Add(50,Link("Tweak history","Review and undo applied tweaks","tweak-history"),Link("Restore points","Review recovery points","restore"),Act("Open logs","Operation logs and settings","logs"));
        return p;
    }
    Control BuildDiagnostics()
    {
        FlowPage p = new FlowPage();
        p.Card("COMPARE & CHECK").Add(50, Link("Compare", "test a setting in a match", "compare"), Link("Optimization conflicts", "evidence, conflicts, restore", "optimizations"))
            .Add(50, Link("Driver analysis", "size, services, versions", "drivers"), Link("Device map", "interrupts and controllers", "devicemap"));
        p.Card("LATENCY & SCAN").Add(50, Link("DPC / ISR latency", "per-driver execution and CPU map", "latency"), Link("CuteTool Intelligence", "system scan and recommendations", "intelligence"));
        p.Card("GAME BEHAVIOUR").Add(50, Act("Thread Director log", "thread placement and history", "boostlog"), Act("Timer test", "measure timer behaviour", "timertest"))
            .Add(50, Act("Match diary", "compare saved match results", "diary"), Link("Game settings", "games and background app rules", "games"));
        return p;
    }
    static volatile bool winRustInstalling;
    void WinRustCommand(string action)
    {
        try {
            string script=Path.Combine(Config.Root,"PUPPYTOOL","PUPPYTOOL-WinRust.ps1");
            if(!File.Exists(script)) throw new FileNotFoundException("Update CuteTool to install the WinRust controller.",script);
            if (action == "Theme" && !Look.WinRustInstalled) {
                if (MessageBox.Show(this, "Install the WinRust taskbar and apply your theme? This pauses CuteShell and keeps Windows Explorer and Search.", "WinRust", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                action = "QuickInstall";
            }
            if (action == "QuickInstall") {
                if (winRustInstalling) { MessageBox.Show("WinRust setup is already running.", "CuteTool"); return; }
                winRustInstalling = true;
                if (app != null) app.Notify("Setting up WinRust. Downloading and checking the installer if needed.");
                Thread worker = new Thread(delegate() {
                    string result;
                    try {
                        var info = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                            "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" -Action QuickInstall");
                        info.UseShellExecute = false; info.CreateNoWindow = true;
                        info.WorkingDirectory = Path.GetDirectoryName(script);
                        info.RedirectStandardError = true;
                        using (var proc = System.Diagnostics.Process.Start(info)) {
                            string error = proc.StandardError.ReadToEnd().Trim();
                            proc.WaitForExit();
                            if (proc.ExitCode != 0 || !Look.WinRustInstalled)
                                throw new InvalidOperationException(error.Length > 0 ? error : "Setup incomplete. Check Desktop > WinRust > Status.");
                        }
                        result = "WinRust taskbar installed or updated and theme synced.";
                    } catch (Exception ex) { result = ex.Message; Log.W("WinRust: " + result); }
                    finally { winRustInstalling = false; }
                    try { BeginInvoke((MethodInvoker)delegate {
                        MessageBox.Show(this, result, "WinRust");
                    }); } catch (InvalidOperationException) { }
                });
                worker.IsBackground = true;
                worker.Start();
                return;
            }
            string args="-NoLogo -NoProfile -NoExit -ExecutionPolicy Bypass -File \""+script+"\" -Action "+action;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",args){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(script)});
        } catch(Exception ex) { MessageBox.Show(ex.Message,"WinRust"); }
    }
    Control BuildWinRust()
    {
        FlowPage p=new FlowPage();
        bool active=Look.WinRustInstalled;
        p.Card("Desktop engine").Add(42,Note(active?"WinRust taskbar installed. CuteShell taskbar is paused; theme helper remains active.":"One click installs the WinRust taskbar and pauses CuteShell. Explorer and Windows Search stay installed."))
            .Add(58,Tile(active?"Update WinRust":"Install WinRust taskbar","Latest stable release, verified download and theme sync",delegate{WinRustCommand("QuickInstall");}))
            .Add(58,Tile("Rust taskbar + search","Keep Windows desktop",delegate{WinRustCommand("Taskbar");}),Tile("Full Rust desktop","Experimental Explorer replacement",delegate{WinRustCommand("Desktop");}))
            .Add(52,Note("Full desktop changes Explorer and Windows services. Try on a VM first. A sign-out or reboot may be needed."));
        p.Card("Appearance").Add(55,Tile(active?"Sync CuteOS theme":"Install and sync theme","Selected palette, alignment and transparent bar",delegate{WinRustCommand("Theme");}),Tile("Undo WinRust theme","Restore previous shared settings",delegate{WinRustCommand("UndoTheme");}))
            .Add(42,Note("Seaside, Hu Tao, Cappie and Phoenix are also saved as WinRust templates. WinRust owns the taskbar; CuteShell still themes Windows tools."));
        p.Card("Individual components")
            .Add(55,Tile("File manager","Standalone, keep Explorer",delegate{WinRustCommand("FileManager");}),Tile("File search","Rust NTFS search",delegate{WinRustCommand("Search");}),Tile("Task Manager","Replace Task Manager",delegate{WinRustCommand("TaskManager");}))
            .Add(55,Tile("Manage components","Official installer & settings",delegate{WinRustCommand("Manage");}),Tile("Status","Installed components",delegate{WinRustCommand("Status");}));
        p.Card("Media bar").Add(48,Link("Media bar settings","On the WinRust taskbar; drag to a free spot","tray")).Add(42,Note("Right-click the media bar to switch to beside-taskbar placement if app icons are crowded."));
        p.Card("Recovery").Add(55,Tile("Repair app launches","Restore Windows Task Manager and report launch compatibility",delegate{WinRustCommand("RepairLaunch");})).Add(55,Tile("Return to CuteShell","Uninstall WinRust and restore desktop",delegate{WinRustCommand("Rollback");}))
            .Add(62,Note("Uses the latest verified stable WinRust release. If the screen is blank, press Ctrl+Alt+Del, open Task Manager, run explorer.exe, then roll back WinRust."));
        return p;
    }
    Control BuildGpu()
    {
        FlowPage p = new FlowPage();
        p.Card("PROFILES").Add(50, Tl("nvprofile", "NVIDIA profile", "re-import CuteOS profile"), Tl("nvpi", "Profile Inspector", "advanced driver profiles"), Tl("nvtoolkit", "NvToolKit", "driver utilities"));
        p.Card("DRIVER & TUNING").Add(50, Tl("nvclean", "NVCleanstall", "custom driver installer"), Link("Driver manager", "install, compare, go back", "drivers"), Link("GPU tuning", "clocks, scheduling, evidence", "gputune"), Tl("afterburner", "Afterburner", "GPU tuning and fan curves"));
        return p;
    }
    Control BuildFirmware()
    {
        FlowPage p = new FlowPage();
        p.Card("BIOS & FIRMWARE").Add(50, Tl("biosedit", "BIOS Editor", "firmware settings utility"), Tl("scewin", "SCEWIN export", "export hidden BIOS settings"));
        return p;
    }
    Control OrbitGames()
    {
        FlowPage p = new FlowPage();
        p.Card("Fortnite").Add(54,Tile("Competitive", "Lowest supported effects", delegate { OrbitEdit("Competitive",true); }),
            Tile("Balanced", "Low effects and shadows", delegate { OrbitEdit("Balanced",true); }))
            .Add(52,Tile("Import profile", "Graphics keys only", delegate { OrbitEdit("Import",true); }),Tile("Restore", "Undo last save", delegate { OrbitEdit("Restore",true); }));
        p.Card("Roblox").Add(55,Tile("Competitive", "Quality 1", delegate { OrbitRoblox(1); }),Tile("Balanced", "Quality 5", delegate { OrbitRoblox(5); }),Tile("Restore", "Previous quality", delegate { OrbitRoblox(-1); }));
        p.Card("KovaaK's").Add(58,Tile("Orbit theme", "Ivory targets and crimson sky", delegate { KovaakImport.Run(this,"orbit"); }),
            Tile("Southtowne", "Full asset import", delegate { KovaakImport.Run(this,"full"); }),
            Tile("Undo import", "Choose backup", delegate { KovaakImport.Run(this,"undo"); }));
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
    void DependencyCommand(string action, string helper = "")
    {
        try {
            string path=Path.Combine(Config.Root,"PUPPYTOOL","PUPPYTOOL-Dependencies.ps1");
            if (!File.Exists(path)) throw new IOException("Missing dependency controller. Reinstall CuteTool.");
            string args="-NoLogo -NoProfile -NoExit -ExecutionPolicy Bypass -File \""+path+"\" -Action "+action;
            if (helper.Length!=0) args+=" -Helper "+helper;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",args){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(path)});
        } catch(Exception ex) {MessageBox.Show(this,ex.Message,"Dependencies");}
    }
    void RepairBaselineCommand(bool undo)
    {
        if (undo && MessageBox.Show(this,"Undo journaled registry, service and task changes from the last baseline repair? Other component repairs are not included.","Undo baseline repair",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes) return;
        try {
            string path=Path.Combine(Config.Root,"PUPPYTOOL","PUPPYTOOL-Repair.ps1");
            if (!File.Exists(path)) throw new IOException("Missing repair controller. Reinstall CuteTool.");
            string args="-NoLogo -NoProfile -NoExit -ExecutionPolicy Bypass -File \""+path+"\" "+(undo?"-UndoBaseline":"-Plan");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",args){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(path)});
        } catch(Exception ex) {MessageBox.Show(this,ex.Message,"Repair CuteOS");}
    }
    void OrbitHelper(string script, string action)
    {
        // Bundled helpers need only Python's standard library. The controller installs
        // a signed, isolated interpreter on demand, without PATH changes or pip.
        DependencyCommand("RunPythonHelper",script);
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
            .Add(48,Note("Python is installed automatically if needed. SoundCloud API credentials and a Spotify developer app are still required."));
        p.Card("MUSIC EQ").Add(50, Act("Music EQ setup", "install or re-attach audio profile", "eqsetup"));
        return p;
    }
    static string ReadSpec(string table,string field)
    {
        try {
            using(var query=new System.Management.ManagementObjectSearcher("SELECT "+field+" FROM "+table))
            using(var rows=query.Get()) {
                List<string> values=new List<string>();
                foreach(System.Management.ManagementObject row in rows) using(row) {
                    string value=Convert.ToString(row[field]).Trim();
                    if(value.Length==0)continue;
                    if(field=="TotalPhysicalMemory")value=(Convert.ToDouble(value)/1073741824).ToString("0.#")+" GB";
                    if(!values.Contains(value))values.Add(value);
                }
                if(values.Count>0)return String.Join(" / ",values.ToArray());
            }
        } catch { }
        return "Unavailable";
    }
    void Specs(FlowPage page)
    {
        VButton cpu=Link("Processor","Reading...","hardware"),gpu=Link("Graphics","Reading...","gpu"),
            ram=Link("Memory","Reading...","hardware"),board=Link("Motherboard","Reading...","firmware");
        page.Card("This PC").Add(48,cpu,gpu).Add(48,ram,board);
        ThreadPool.QueueUserWorkItem(delegate {
            string[] values={ReadSpec("Win32_Processor","Name"),ReadSpec("Win32_VideoController","Name"),
                ReadSpec("Win32_ComputerSystem","TotalPhysicalMemory"),ReadSpec("Win32_BaseBoard","Product")};
            try { BeginInvoke((MethodInvoker)delegate{
                if(page.IsDisposed)return;
                VButton[] keys={cpu,gpu,ram,board};
                for(int i=0;i<keys.Length;i++){keys[i].Sub=values[i];keys[i].AccessibleDescription=values[i];keys[i].Invalidate();}
            }); } catch(InvalidOperationException) {}
        });
    }
    void OpenUtility(string path)
    {
        try { System.Diagnostics.Process.Start(path); } catch(Exception e){MessageBox.Show(e.Message,"CuteTool");}
    }
    static TextBox ToolboxFilter(string name)
    {
        return new TextBox{AccessibleName=name,BackColor=Theme.Bg,ForeColor=Theme.Text,Font=Ui.Reg(11),BorderStyle=BorderStyle.FixedSingle};
    }
    Control BuildSystemList(bool drivers)
    {
        FlowPage p=new FlowPage();
        TextBox find=ToolboxFilter(drivers?"Filter devices":"Filter services");
        var list=new ListView{View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,BackColor=Theme.Bg,ForeColor=Theme.Text,BorderStyle=BorderStyle.None,Font=Ui.Reg(9)};
        list.Columns.Add(drivers?"Device":"Service",Shell.S(285));
        list.Columns.Add(drivers?"Driver status":"State",Shell.S(148));
        list.Columns.Add(drivers?"Class":"Startup",Shell.S(125));
        list.Columns.Add(drivers?"Code":"PID",Shell.S(63));
        Label info=Note("Reading Windows...");
        var rows=new List<string[]>();
        VButton filter=Tile(drivers?"Problems only":"Running only","All entries",null);
        filter.Toggle=true;
        Action render=delegate{
            list.BeginUpdate();
            try{
                list.Items.Clear();
                foreach(string[] row in rows){
                    if(filter.On && (drivers?row[3]=="0":row[1]!="Running"))continue;
                    if(String.Join(" ",row).IndexOf(find.Text.Trim(),StringComparison.OrdinalIgnoreCase)<0)continue;
                    var item=list.Items.Add(new ListViewItem(new string[]{row[0],row[1],row[2],row[3]}){Name=row[0]+"   /   "+row[4]});
                    if(drivers&&row[3]!="0")item.ForeColor=Theme.Accent2;
                }
                info.Text=list.Items.Count+" of "+rows.Count+(drivers?" devices   /   Code 28 means a driver is missing.":" services   /   Select a service to see its Windows name.");
            }finally{list.EndUpdate();}
        };
        bool failed=false;
        filter.Click+=delegate{filter.On=!filter.On;filter.Sub=filter.On?"Filtered":"All entries";filter.Invalidate();if(!failed)render();};
        find.TextChanged+=delegate{if(!failed)render();};
        list.SelectedIndexChanged+=delegate{
            if(list.SelectedItems.Count>0)info.Text=list.SelectedItems[0].Name;
        };
        VButton scan=Tile("Refresh","Scan this PC",null);
        Action scanAction=delegate{
            if(!scan.Enabled)return;
            scan.Enabled=false;info.Text="Reading Windows...";
            ThreadPool.QueueUserWorkItem(delegate{
                var results=new List<string[]>();string error=null;
                try{
                    string q=drivers?"SELECT Name,PNPClass,ConfigManagerErrorCode,DeviceID FROM Win32_PnPEntity":"SELECT DisplayName,Name,State,StartMode,ProcessId FROM Win32_Service";
                    using(var searcher=new System.Management.ManagementObjectSearcher(q))
                    using(var records=searcher.Get())foreach(System.Management.ManagementObject record in records)using(record){
                        if(drivers){
                            string code=Convert.ToString(record["ConfigManagerErrorCode"]);
                            string status=code=="28"?"Driver missing":code=="0"?"Detected":code=="22"?"Disabled":code==""?"Unknown":"Needs review";
                            results.Add(new string[]{Convert.ToString(record["Name"]),status,Convert.ToString(record["PNPClass"]),code,Convert.ToString(record["DeviceID"])});
                        }else results.Add(new string[]{Convert.ToString(record["DisplayName"]),Convert.ToString(record["State"]),Convert.ToString(record["StartMode"]),Convert.ToString(record["ProcessId"]),Convert.ToString(record["Name"])});
                    }
                    results.Sort(delegate(string[] a,string[] b){
                        int group=drivers?(a[3]=="28"?0:a[3]=="0"?2:1).CompareTo(b[3]=="28"?0:b[3]=="0"?2:1):0;
                        return group!=0?group:StringComparer.OrdinalIgnoreCase.Compare(a[0],b[0]);
                    });
                }catch(Exception e){error=e.Message;}
                try{BeginInvoke((MethodInvoker)delegate{
                    if(p.IsDisposed)return;scan.Enabled=true;rows=results;failed=error!=null;
                    render();if(failed)info.Text="Scan failed: "+error;
                });}catch(InvalidOperationException){}
            });
        };
        p.Card(drivers?"Find devices":"Find services").Add(26,find).Add(46,filter,scan,
            Tile(drivers?"Device Manager":"Services",drivers?"Review or roll back":"Manage startup type",delegate{OpenUtility(drivers?"devmgmt.msc":"services.msc");})).Add(262,list).Add(34,info);
        if(drivers)p.Card("Updates").Add(52,Link("NVIDIA","Install and compare","drivers"),Tile("Optional drivers","Windows Update",delegate{OpenUtility("ms-settings:windowsupdate-optionalupdates");}),Tile("Security updates","Windows Update",delegate{OpenUtility("ms-settings:windowsupdate");}))
            .Add(48,Link("Apps","Install and remove","apps"),Link("CuteTool","Version and rollback","updates"),Link("Hardware Hub","Device details","hardware"));
        else p.Card("Startup").Add(50,Link("Startup apps","Sign-in entries","startup"),Tile("Scheduled tasks","Task Scheduler",delegate{OpenUtility("taskschd.msc");}));
        scan.Click+=delegate{scanAction();};
        scanAction();
        return p;
    }
    Control BuildProcesses()
    {
        FlowPage p=new FlowPage();
        TextBox filter=ToolboxFilter("Filter processes");
        ListView list=new ListView{View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,BackColor=Theme.Bg,ForeColor=Theme.Text,BorderStyle=BorderStyle.None,Font=Ui.Reg(9)};
        string[] names={"Process","PID","CPU %","RAM (MB)","Threads","Priority"};
        int[] widths={205,65,68,85,75,92};
        for(int i=0;i<names.Length;i++)list.Columns.Add(names[i],Shell.S(widths[i]));
        Label summary=Note("Sampling...");
        p.Card("Filter processes").Add(28,filter).Add(325,list).Add(22,summary);
        p.Card("Tuner").Add(53,Link("Game rules","Per-app settings","games"),Link("ThreadBoost","Game scheduling","threadboost"),Link("CPU scheduler","Core reservations","scheduler"))
            .Add(48,Link("Affinity","Device interrupts","interrupts"),Link("GPU tuning","Clocks and power","gputune"),Link("Compare","Frame times","compare"));
        var timer=new System.Windows.Forms.Timer{Interval=2000};
        var prior=new Dictionary<int,double>();
        var watch=System.Diagnostics.Stopwatch.StartNew();
        double last=0;
        bool busy=false;
        List<string[]> rows=new List<string[]>();
        Action render=delegate{
            int top=list.Items.Count>0 && list.TopItem!=null?list.TopItem.Index:0;
            string selected=list.SelectedItems.Count>0?list.SelectedItems[0].SubItems[1].Text:"";
            list.BeginUpdate();
            try{
                list.Items.Clear();
                foreach(string[] row in rows){
                    if(row[0].IndexOf(filter.Text,StringComparison.OrdinalIgnoreCase)<0 && !row[1].Contains(filter.Text))continue;
                    var item=list.Items.Add(new ListViewItem(row));
                    item.Selected=row[1]==selected;
                }
                if(top>0&&top<list.Items.Count)list.TopItem=list.Items[top];
                summary.Text=list.Items.Count+" processes   /   Refreshes every 2 seconds while visible";
            }finally{list.EndUpdate();}
        };
        Action sample=delegate{
            if(busy||!p.Visible||WindowState==FormWindowState.Minimized||!p.IsHandleCreated)return;
            busy=true;
            ThreadPool.QueueUserWorkItem(delegate{
                var next=new Dictionary<int,double>();var snapshot=new List<string[]>();double now=watch.Elapsed.TotalMilliseconds;
                try{
                    foreach(var proc in System.Diagnostics.Process.GetProcesses())using(proc){
                        try{
                            int pid=proc.Id;if(pid==0)continue;
                            string name=proc.ProcessName,usage="-",priority="-";
                            try{
                                double t=proc.TotalProcessorTime.TotalMilliseconds,old;
                                next[pid]=t;
                                if(prior.TryGetValue(pid,out old)&&now>last&&t>=old)usage=Math.Min(100,(t-old)*100/(now-last)/Environment.ProcessorCount).ToString("0.0");
                            }catch{}
                            try{priority=proc.PriorityClass.ToString();}catch{}
                            snapshot.Add(new string[]{name,pid.ToString(),usage,(proc.WorkingSet64/1048576).ToString(),proc.Threads.Count.ToString(),priority});
                        }catch{}
                    }
                    snapshot.Sort(delegate(string[] x,string[] y){return StringComparer.OrdinalIgnoreCase.Compare(x[0],y[0]);});
                }catch{}
                try{BeginInvoke((MethodInvoker)delegate{
                    busy=false;if(p.IsDisposed)return;
                    prior=next;last=now;rows=snapshot;if(p.Visible)render();
                });}catch(InvalidOperationException){}
            });
        };
        filter.TextChanged+=delegate{render();};
        timer.Tick+=delegate{sample();};
        p.VisibleChanged+=delegate{if(p.IsDisposed||p.Disposing)return;timer.Enabled=p.Visible;if(p.Visible)sample();};
        p.HandleCreated+=delegate{timer.Start();sample();};
        p.Disposed+=delegate{timer.Dispose();};
        return p;
    }
    internal static readonly string[] Catalog={
        "Browsers|Firefox|Mozilla.Firefox","Browsers|Brave|Brave.Brave","Browsers|Chrome|Google.Chrome","Browsers|Vivaldi|Vivaldi.Vivaldi",
        "Games|Steam|Valve.Steam","Games|Epic Games Launcher|EpicGames.EpicGamesLauncher","Games|GOG Galaxy|GOG.Galaxy","Games|Prism Launcher|PrismLauncher.PrismLauncher",
        "Communication|Discord|Discord.Discord","Communication|Signal|OpenWhisperSystems.Signal","Communication|Telegram|Telegram.TelegramDesktop",
        "Media|OBS Studio|OBSProject.OBSStudio","Media|VLC|VideoLAN.VLC","Media|ShareX|ShareX.ShareX",
        "Utilities|7-Zip|7zip.7zip","Utilities|Notepad++|Notepad++.Notepad++","Utilities|PowerToys|Microsoft.PowerToys","Utilities|Visual Studio Code|Microsoft.VisualStudioCode"
    };
    void AppCatalog(FlowPage p)
    {
        var search=ToolboxFilter("Search apps or categories");
        var list=new CheckedListBox{CheckOnClick=true,BackColor=Theme.Bg,ForeColor=Theme.Text,BorderStyle=BorderStyle.None,Font=Ui.Reg(10),IntegralHeight=false};
        var picked=new HashSet<string>();
        var visible=new List<string>();
        VButton install=Tile("Install selected","Choose apps above",null);
        install.Primary=true;
        Action update=delegate{install.Enabled=picked.Count>0;install.Text="Install selected ("+picked.Count+")";install.Sub="Review before installing";install.Invalidate();};
        bool loading=false;
        Action refresh=delegate{
            loading=true;list.BeginUpdate();
            try{
                visible.Clear();list.Items.Clear();
                foreach(string entry in Catalog){
                    if(entry.IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)<0)continue;
                    string[] parts=entry.Split('|');visible.Add(parts[2]);
                    list.Items.Add(parts[1]+"    /    "+parts[0],picked.Contains(parts[2]));
                }
            }finally{list.EndUpdate();loading=false;update();}
        };
        list.ItemCheck+=delegate(object sender,ItemCheckEventArgs e){
            if(loading)return;
            if(e.NewValue==CheckState.Checked)picked.Add(visible[e.Index]);else picked.Remove(visible[e.Index]);update();
        };
        search.TextChanged+=delegate{refresh();};
        install.Click+=delegate{
            string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
            if(!File.Exists(exe)){MessageBox.Show("Install Microsoft App Installer to enable WinGet, then try again.","Apps");return;}
            var ids=new List<string>(picked);ids.Sort();
            if(ids.Count==0||MessageBox.Show("Install these packages from WinGet?\n\n"+String.Join("\n",ids.ToArray()),"Review apps",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            install.Enabled=false;list.Enabled=false;search.Enabled=false;install.Text="Installing...";
            ThreadPool.QueueUserWorkItem(delegate{
                var result=new List<string>();var done=new List<string>();
                foreach(string id in ids){
                    try{
                        using(var proc=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,"install --source winget --exact --id "+id){UseShellExecute=false})){
                            proc.WaitForExit();int code=proc.ExitCode;
                            if(code==0)done.Add(id);
                            result.Add(id+"   "+(code==0?"OK":"Exit 0x"+code.ToString("X8")));
                        }
                    }catch(Exception e){result.Add(id+"   "+e.Message);}
                }
                try{BeginInvoke((MethodInvoker)delegate{
                    if(p.IsDisposed)return;
                    foreach(string id in done)picked.Remove(id);
                    list.Enabled=true;search.Enabled=true;refresh();MessageBox.Show(String.Join("\n",result.ToArray()),"WinGet results");
                });}catch(InvalidOperationException){}
            });
        };
        refresh();
        p.Card("Search apps or categories").Add(30,search).Add(245,list).Add(50,install,Tile("Clear selection","All categories",delegate{if(list.Enabled){picked.Clear();refresh();}}),Link("Uninstall","Installed software","uninstaller"));
    }
    Control BuildApps()
    {
        FlowPage p = new FlowPage();
        AppCatalog(p);
        p.Card("APPLICATIONS").Add(50, Tl("hwinfo", "HWiNFO", "hardware sensors"), Tl("trinity", "Trinity", "art finder"), Link("Advanced Uninstaller", "remove apps and review leftovers", "uninstaller"));
        return p;
    }
    Control BuildMaintenance()
    {
        FlowPage p = new FlowPage();
        p.Card("CLEAN & REPAIR").Add(50, Act("Clean temporary files", "temporary files and caches", "clean"), Act("Flush DNS cache", "network name cache", "dns"))
            .Add(50, Act("Check CuteOS", "verify applied configuration", "check"), Act("Repair CuteOS", "reapply OS baseline and installed components", "repair"));
        p.Card("REPAIR BASELINE").Add(50,Tile("Preview repair scope","Registry, services and tasks",delegate{RepairBaselineCommand(false);}),Tile("Undo baseline repair","Restore last journaled baseline changes",delegate{RepairBaselineCommand(true);}));
        p.Card("DEPENDENCIES").Add(50,Tile("Prepare missing dependencies","Repair VC++ and cache verified WinRust",delegate{DependencyCommand("Prepare");}),Tile("Dependency status","Installed runtimes, Python and WinRust",delegate{DependencyCommand("Status");}));
        p.Card("STABILITY & CONFIGURATION").Add(50, Act("Stability report", "WHEA, crash events and ZIP", "health-stability"), Act("Configuration snapshot", "save current configuration", "health-snapshot"))
            .Add(50, Act("Compare configuration", "changes since baseline", "health-compare"), Act("Latency experiments", "scheduler and packet coalescing", "health-experiment"));
        p.Card("DRIVER STORE").Add(50, Act("Driver-store audit", "older unbound packages", "health-drivers"), Act("Selective cleanup", "export before removal", "health-clean"));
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
        Label setup = Note("Create a Discord application named CUTEOS, copy its Application ID into Customize,\nupload the exported icon using your configured image key, and enable activity sharing in Discord privacy settings.");
        p.Card("ONE-TIME SETUP").Add(54, Tile("Save Orbit artwork", "1024 px Discord image", delegate { app.ExportBlob(); }), Tile("Discord developer portal", "create or manage your application", delegate { app.OpenUrl("https://discord.com/developers/applications"); })).Add(44, setup);
        return p;
    }
    void PickAtelierColor(bool accent)
    {
        using(ColorDialog d=new ColorDialog()){
            d.FullOpen=true;d.Color=accent?Theme.Accent:Theme.Bg;
            if(d.ShowDialog(this)!=DialogResult.OK)return;
            if(accent?AtelierPrefs.Contrast(d.Color,Theme.Bg)<4.5:d.Color.GetBrightness()>.24f||AtelierPrefs.Contrast(d.Color,Theme.Accent)<4.5){
                MessageBox.Show(this,accent?"Choose a lighter accent for readable buttons.":"Choose a darker background for readable text.","CuteTool");return;
            }
            try{AtelierPrefs.Set(Theme.Style+(accent?".accent":".background"),AtelierPrefs.Hex(d.Color));if(app!=null)app.ReloadAppearance(true,"cutetool");}
            catch(Exception e){MessageBox.Show(this,e.Message,"CuteTool");}
        }
    }
    void ResetAtelier()
    {
        try{AtelierPrefs.Set(Theme.Style+".accent","");AtelierPrefs.Set(Theme.Style+".background","");if(app!=null)app.ReloadAppearance(true,"cutetool");}
        catch(Exception e){MessageBox.Show(this,e.Message,"CuteTool");}
    }
    VButton AtelierSwitch(string text,string hint,bool currentValue,string key)
    {
        VButton b=Tile(text,hint,null);b.Toggle=true;b.On=currentValue;b.Click+=delegate{
            try{AtelierPrefs.Set(key,b.On?"off":"on");b.On=!b.On;if(banner!=null)banner.Sync();}
            catch(Exception e){MessageBox.Show(this,e.Message,"CuteTool");}
        };return b;
    }
    Control BuildCuteTool()
    {
        FlowPage p = new FlowPage();
        p.Card("CuteTool appearance").Add(54,Tile("Accent color",AtelierPrefs.Hex(Theme.Accent),delegate{PickAtelierColor(true);}),Tile("Background color",AtelierPrefs.Hex(Theme.Bg),delegate{PickAtelierColor(false);}))
            .Add(54,AtelierSwitch("Animations","Navigation, buttons and switches",AtelierPrefs.Animations,"motion"),AtelierSwitch("Ambient background","Animated dashboard gradient",AtelierPrefs.Ambient,"ambient"))
            .Add(48,Tile("Reset custom colors","Restore the selected theme palette",delegate{ResetAtelier();}));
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
        if(finishTransition!=null)finishTransition();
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
        nav.Selected=sel; nav.ActiveSection = sectionMap.ContainsKey(sel)?sectionMap[sel]:sel;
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
                bool finished=false;
                Action complete=delegate {
                    if(finished)return;finished=true;finishTransition=null;
                    layer.Visible=false;layer.From=null;layer.To=null;from.Dispose();to.Dispose();
                    if(current==next&&!next.IsDisposed){next.Visible=true;next.BringToFront();}
                    layer.SendToBack();Retire(old,prev);
                };
                finishTransition=complete;
                Motion.Run(170,delegate(float t){if(!finished&&!IsDisposed){layer.T=t;layer.Invalidate();}},complete);
                return;
            }
        }
        if(from!=null)from.Dispose();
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
    public void ShowTool(string id) { Go(id); if (!Visible || Minimised) ShowNearTray(); else Activate(); }
    void OpenSearch() { search.Open(new Rectangle(Point.Empty, VisibleClientSize())); }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // X, Alt+F4 and taskbar Close hide the HUD. Let explicit Exit and Windows shutdown through.
        if (e.CloseReason == CloseReason.UserClosing) {
            e.Cancel = true;
            if(AtelierPrefs.Get("closeTray")=="off"){
                BeginInvoke((Action)delegate{if(Booster.Active)Booster.Stop();Application.Exit();});
            } else HideHud();
        }
        base.OnFormClosing(e);
    }

    void HideHud() { HiddenAt = DateTime.Now; if(finishTransition!=null)finishTransition(); search.Close(); Hide(); }

    // ---- layout
    // WinForms can report the requested size after Windows clamps the window, while a DPI-virtualized
    // native rectangle may be larger than the managed client. Use the tighter positive dimensions.
    internal Size VisibleClientSize()
    {
        Size size = ClientSize;
        if (IsHandleCreated && WindowState != FormWindowState.Minimized)
        {
            RECT native;
            if (GetClientRect(Handle, out native) && native.R - native.L > 0 && native.B - native.T > 0)
                size = new Size(Math.Min(size.Width, native.R - native.L), Math.Min(size.Height, native.B - native.T));
        }
        return size;
    }
    void LayoutShell()
    {
        if (nav == null) return;
        Size visible = VisibleClientSize();
        int cw = visible.Width, ch = visible.Height;
        if (cw < Shell.S(300) || ch < Shell.S(120)) return;
        int navW=Shell.S(148), barH=Shell.S(48), mx=Shell.S(24);
        nav.SetBounds(0, barH, navW, ch-barH);
        bar.SetBounds(0,0,cw,barH);
        host.SetBounds(navW + mx, barH + Shell.S(18), Math.Max(10, cw - navW - mx * 2), Math.Max(10, ch - barH - Shell.S(18) - Shell.S(18)));
        if (layer.Visible) layer.Bounds = host.ClientRectangle;
        if (rail != null) rail.SetBounds(host.Right + Shell.S(2), host.Top, Shell.S(12), host.Height);
        if (grip != null) { grip.SetBounds(cw - Shell.S(22), ch - Shell.S(22), Shell.S(22), Shell.S(22)); grip.BringToFront(); }
        if (search.Visible) search.Open(new Rectangle(Point.Empty, visible));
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
    protected override void Dispose(bool disposing){if(disposing&&finishTransition!=null)finishTransition();base.Dispose(disposing);}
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
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
            // Screen.WorkingArea, Bounds and SetBounds must use the same managed coordinate system.
            Rectangle b = Bounds;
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

// Native KovaaK's importer. Same pinned asset manifest and backup format as Kovaaks.py.
internal static class KovaakImport
{
    const string Url="https://codeload.github.com/southtowne/Kovaaks-Settings-Import/zip/3b43465677ebd2f1033af810c7ec64c75a8948f1";
    static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
    static readonly System.Web.Script.Serialization.JavaScriptSerializer Json=new System.Web.Script.Serialization.JavaScriptSerializer();
    static bool busy;
    static string Local { get {return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);} }
    internal static string Game(string dir)
    {
        if(String.IsNullOrEmpty(dir))return null;
        foreach(string p in new[]{Path.Combine(dir,"FPSAimTrainer"),dir})
            if(CI.Equals(Path.GetFileName(p),"FPSAimTrainer") && Directory.Exists(Path.Combine(p,"Content")) && Directory.Exists(Path.Combine(p,"Binaries")))
                return Path.GetFullPath(p);
        return null;
    }
    internal static List<string> Find(IEnumerable<string> installs)
    {
        var libs=new HashSet<string>(CI);
        foreach(string dir in installs) {
            if(String.IsNullOrEmpty(dir))continue;
            libs.Add(dir);
            foreach(string sub in new[]{"steamapps","config"})try {
                string vdf=Path.Combine(dir,sub,"libraryfolders.vdf");
                if(!File.Exists(vdf))continue;
                foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf),
                    @"""(?:path|[0-9]+)""\s*""([A-Za-z]:[\\/][^""]+)""",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    libs.Add(m.Groups[1].Value.Replace(@"\\",@"\"));
            } catch(IOException){} catch(UnauthorizedAccessException){}
        }
        var found=new List<string>();
        foreach(string dir in libs)try {
            string apps=Path.Combine(dir,"steamapps"), manifest=Path.Combine(apps,"appmanifest_824270.acf");
            string name="FPSAimTrainer";
            if(File.Exists(manifest)) {
                var m=System.Text.RegularExpressions.Regex.Match(File.ReadAllText(manifest),@"""installdir""\s*""([^""]+)""");
                if(m.Success && m.Groups[1].Value.IndexOfAny(Path.GetInvalidFileNameChars())<0 && !m.Groups[1].Value.Contains(".."))name=m.Groups[1].Value;
            }
            string game=Game(Path.Combine(apps,"common",name));
            if(game!=null && !found.Exists(p=>CI.Equals(p,game))) found.Add(game);
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
        return found;
    }
    static string Locate(Form owner)
    {
        var dirs=new List<string>{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam")};
        foreach(string key in new[]{@"HKEY_CURRENT_USER\Software\Valve\Steam",@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam"})
            foreach(string value in new[]{"SteamPath","InstallPath"})try {
                string s=Microsoft.Win32.Registry.GetValue(key,value,null) as string;
                if(!String.IsNullOrEmpty(s)) dirs.Add(s.Replace('/','\\'));
            }catch(System.Security.SecurityException){}
        var found=Find(dirs);
        if(found.Count==1)return found[0];
        using(var d=new FolderBrowserDialog()){
            d.Description=found.Count>1?"Multiple installs found. Choose the active FPSAimTrainer folder.":"Steam install not found. Choose the FPSAimTrainer folder.";
            if(found.Count>0)d.SelectedPath=found[0];
            if(d.ShowDialog(owner)!=DialogResult.OK)return null;
            var game=Game(d.SelectedPath);
            if(game==null)throw new IOException("That folder is missing FPSAimTrainer content or binaries.");
            return game;
        }
    }
    static string Hex(byte[] b){return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}
    static string Hash(byte[] b){if(b==null)return null;using(var h=System.Security.Cryptography.SHA256.Create())return Hex(h.ComputeHash(b));}
    static string Blob(byte[] b){
        using(var h=System.Security.Cryptography.SHA1.Create()){
            byte[] prefix=System.Text.Encoding.ASCII.GetBytes("blob "+b.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\0");
            h.TransformBlock(prefix,0,prefix.Length,prefix,0);h.TransformFinalBlock(b,0,b.Length);return Hex(h.Hash);
        }
    }
    internal static Dictionary<string,byte[]> Assets(Stream input,Dictionary<string,string> manifest)
    {
        var data=new Dictionary<string,byte[]>();
        using(var zip=new System.IO.Compression.ZipArchive(input,System.IO.Compression.ZipArchiveMode.Read)){
            foreach(var e in zip.Entries){
                string key=e.FullName.Substring(e.FullName.IndexOf('/')+1);
                if(!manifest.ContainsKey(key))continue;
                if(e.Length>8388608 || data.ContainsKey(key))throw new IOException("Invalid asset: "+key);
                byte[] b=new byte[(int)e.Length];
                using(var stream=e.Open()){
                    int i=0;
                    while(i<b.Length){int n=stream.Read(b,i,b.Length-i);if(n==0)throw new EndOfStreamException();i+=n;}
                    if(stream.ReadByte()!=-1 || Blob(b)!=manifest[key])throw new IOException("Asset verification failed: "+key);
                }
                data.Add(key,b);
            }
        }
        if(data.Count!=manifest.Count)throw new IOException("Incomplete Southtowne archive.");
        return data;
    }
    internal static Dictionary<string,byte[]> Plan(string root,string cfg,Dictionary<string,byte[]> assets,string engine,string palette,byte[] orbit)
    {
        var files=new Dictionary<string,byte[]>(CI);
        string themes=Path.Combine(root,@"Saved\SaveGames\Themes");
        foreach(var pair in assets){
            string key=pair.Key,name=Path.GetFileName(key),path;
            if(name=="." || name==".." || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new IOException("Invalid asset name");
            if(key.StartsWith("Assets/Themes/"))path=Path.Combine(themes,name);
            else if(key.StartsWith("Assets/crosshairs/"))path=Path.Combine(root,"crosshairs",name);
            else if(key.StartsWith("Assets/sounds/"))path=Path.Combine(root,"sounds",name);
            else if(key=="Engine/"+engine+"/Engine.ini" || key=="Assets/Palette/"+palette+"/Palette.ini")path=Path.Combine(cfg,name);
            else continue;
            files.Add(path,pair.Value);
        }
        files[Path.Combine(themes,"Orbit.json")]=orbit;
        return files;
    }
    static void Check(string p){
        for(string q=Path.GetFullPath(p);!String.IsNullOrEmpty(q);q=Path.GetDirectoryName(q))
            if((File.Exists(q)||Directory.Exists(q)) && (File.GetAttributes(q)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked path skipped: "+q);
    }
    static byte[] Read(string p){Check(p);return File.Exists(p)?File.ReadAllBytes(p):null;}
    static void Write(string p,byte[] b){
        Check(p);string dir=Path.GetDirectoryName(p);Directory.CreateDirectory(dir);
        string tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try{File.WriteAllBytes(tmp,b);if(File.Exists(p))File.Replace(tmp,p,null);else File.Move(tmp,p);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static int Apply(Dictionary<string,byte[]> files,string backup){
        Check(backup);
        if(Directory.Exists(backup))throw new IOException("Backup already exists.");
        var rows=new Dictionary<string,string[]>(CI);
        foreach(var f in files){
            var old=Read(f.Key);string key=rows.Count.ToString(), before=Hash(old), after=Hash(f.Value);
            if(before==after)continue;
            if(old!=null)Write(Path.Combine(backup,key),old);
            rows.Add(f.Key,new[]{after,old==null?null:key,before});
        }
        if(rows.Count==0)return 0;
        Write(Path.Combine(backup,"changes.json"),System.Text.Encoding.UTF8.GetBytes(Json.Serialize(rows)));
        try{
            foreach(var row in rows){
                if(Hash(Read(row.Key))!=row.Value[2])throw new IOException("File changed during import: "+row.Key);
                Write(row.Key,files[row.Key]);
            }
        }catch{Undo(backup,files);throw;}
        return rows.Count;
    }
    internal static int Undo(string dir,Dictionary<string,byte[]> allowed){
        var rows=Json.Deserialize<Dictionary<string,string[]>>(System.Text.Encoding.UTF8.GetString(Read(Path.Combine(dir,"changes.json"))));
        int skipped=0;
        foreach(var row in rows){
            var v=row.Value;
            if(!allowed.ContainsKey(row.Key)||v.Length!=3|| (v[1]!=null&&!System.Text.RegularExpressions.Regex.IsMatch(v[1],@"^[0-9]+$")))throw new IOException("Invalid backup for this installation.");
            string current=Hash(Read(row.Key));
            if(current==v[2])continue;
            if(current!=v[0] || current==null){skipped++;continue;}
            if(v[1]==null)File.Delete(row.Key);
            else{
                var old=Read(Path.Combine(dir,v[1]));
                if(old==null||Hash(old)!=v[2])throw new IOException("Backup is damaged.");
                Write(row.Key,old);
            }
        }
        return skipped;
    }
    static bool Options(Form owner,out string engine,out string palette){
        engine=palette="Keep";
        using(var f=new Form{Text="Southtowne import",ClientSize=new Size(370,164),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,BackColor=Theme.Bg,ForeColor=Theme.Text,AutoScaleMode=AutoScaleMode.Dpi}){
            var boxes=new ComboBox[2];
            for(int i=0;i<2;i++){
                f.Controls.Add(new Label{Text=i==0?"Engine.ini":"Palette.ini",Left=16,Top=20+i*37,Width=110});
                var box=boxes[i]=new ComboBox{Left=130,Top=16+i*37,Width=220,DropDownStyle=ComboBoxStyle.DropDownList};
                box.Items.AddRange(i==0?new string[]{"Keep","Performance","Quality","Input-Related"}:new string[]{"Keep","MattyOW","Plague","Sencky"});
                box.SelectedIndex=0;f.Controls.Add(box);
            }
            f.Controls.Add(new Label{Text="Keep leaves your existing settings untouched.",Left=16,Top=90,Width=340});
            var go=new Button{Text="Continue",Left=245,Top=118,Width=105,Height=30,DialogResult=DialogResult.OK,BackColor=Theme.Panel};
            f.Controls.Add(go);f.AcceptButton=go;
            if(f.ShowDialog(owner)!=DialogResult.OK)return false;
            engine=boxes[0].Text;palette=boxes[1].Text;return true;
        }
    }
    static void Closed(){
        foreach(var p in System.Diagnostics.Process.GetProcesses())using(p){
            if(p.ProcessName.StartsWith("FPSAimTrainer",StringComparison.OrdinalIgnoreCase))throw new IOException("Close KovaaK's first.");
        }
    }
    internal static async void Run(Form owner,string mode){
        if(busy)return;
        busy=true;
        try{
            Closed();
            string root=Locate(owner);if(root==null)return;
            string cfg=Path.Combine(Local,@"FPSAimTrainer\Saved\Config\WindowsNoEditor"), backups=Path.Combine(Local,@"CuteOS\Kovaaks");
            string dir=Path.Combine(Config.Root,"PUPPYTOOL");
            byte[] orbit=File.ReadAllBytes(Path.Combine(dir,"Orbit.json"));
            var data=new Dictionary<string,byte[]>();
            string engine="Keep",palette="Keep";
            if(mode!="orbit"){
                var manifest=Json.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(dir,"manifest.json")));
                if(mode=="undo"){
                    using(var d=new FolderBrowserDialog{Description="Choose a KovaaK's import backup",SelectedPath=backups}){
                        if(d.ShowDialog(owner)!=DialogResult.OK)return;
                        if(!CI.Equals(Path.GetDirectoryName(d.SelectedPath),backups))throw new IOException("Choose a backup inside "+backups);
                        foreach(string key in manifest.Keys)data.Add(key,null);
                        Closed();
                        int skipped=Undo(d.SelectedPath,Plan(root,cfg,data,"Performance","Plague",orbit));
                        MessageBox.Show(owner,"Restored. Later edits skipped: "+skipped,"KovaaK's");return;
                    }
                }
                if(!Options(owner,out engine,out palette))return;
                if(MessageBox.Show(owner,"Download Southtowne themes, sounds and crosshairs from GitHub and install with Orbit?\n"+root+"\nEngine: "+engine+"    Palette: "+palette+"\nExisting files will be backed up.","Southtowne",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                using(var client=new System.Net.WebClient()){
                    client.Headers["User-Agent"]="CuteTool";
                    var bytes=await client.DownloadDataTaskAsync(new Uri(Url));
                    data=Assets(new MemoryStream(bytes),manifest);
                }
            }
            if(owner.IsDisposed)return;
            Closed();
            string backup=Path.Combine(backups,Guid.NewGuid().ToString("N"));
            int count=Apply(Plan(root,cfg,data,engine,palette,orbit),backup);
            MessageBox.Show(owner,(count==0?"Already installed.":"Installed "+count+" files.\nBackup: "+backup)+"\nSelect Orbit in KovaaK's.","KovaaK's");
        }catch(Exception e){if(!owner.IsDisposed)MessageBox.Show(owner,e.Message,"KovaaK's import");}
        finally{busy=false;}
    }
}

sealed class MonoPanel : Panel
{
    public static void Palette()
    {
        Theme.Bg=Color.FromArgb(5,5,5); Theme.Panel=Color.FromArgb(16,16,16);
        Theme.Card=Color.FromArgb(10,10,10); Theme.CardTop=Theme.Panel;
        Theme.Line=Color.FromArgb(38,38,38); Theme.PanelHi=Color.FromArgb(28,28,28);
        Theme.Text=Theme.Accent=Color.WhiteSmoke; Theme.Muted=Color.DarkGray;
        Theme.Low=Theme.Desk=Theme.Accent2=Color.Gainsboro;
    }
    static int D(int n){return Shell.S(n);}
    static Label Caption(string text,bool muted){
        return new Label{Text=text,AutoEllipsis=true,UseMnemonic=false,BackColor=Color.Transparent,
            ForeColor=muted?Theme.Muted:Theme.Text,Font=muted?Ui.Reg(8.5f):Ui.Semi(10)};
    }
    class InkButton : Button
    {
        protected bool picker, expanded;
        bool hot, pressed;
        public InkButton(){
            FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            BackColor=Theme.Panel;ForeColor=Theme.Text;Font=Ui.Reg(9);
            Cursor=Cursors.Hand;DoubleBuffered=true;
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);pressed=true;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
        protected override void OnPaint(PaintEventArgs e){
            Graphics g=e.Graphics;
            g.Clear(Parent==null?Theme.Bg:Parent.BackColor);
            if(Width<3||Height<3)return;
            bool focus=expanded||(Focused&&ShowFocusCues);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            bool light=BackColor.GetBrightness()>.5f;
            Color fill=light?(hot?Color.Gainsboro:BackColor):pressed?Color.FromArgb(38,38,38):hot?Color.FromArgb(24,24,24):BackColor;
            using(GraphicsPath path=Theme.Round(new RectangleF(.5f,.5f,Width-1,Height-1),D(5)))
            using(Brush brush=new SolidBrush(fill))
            using(Pen edge=new Pen(focus?Color.Silver:hot?Color.DimGray:light?fill:Color.FromArgb(43,43,43))){
                g.FillPath(brush,path);g.DrawPath(edge,path);
            }
            Rectangle area=ClientRectangle;
            if(picker){
                area.X=D(16);area.Width-=D(40);
                int x=Width-D(11),y=Height/2,d=expanded?-D(2):D(2);
                using(Pen pen=new Pen(ForeColor,1.6f*Shell.K)){
                    pen.LineJoin=LineJoin.Round;
                    g.DrawLines(pen,new Point[]{new Point(x-D(4),y-d),new Point(x,y+d),new Point(x+D(4),y-d)});
                }
            }
            TextRenderer.DrawText(g,Text,Font,area,Enabled?ForeColor:Theme.Muted,TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|(picker?TextFormatFlags.Left:TextFormatFlags.HorizontalCenter));
        }
    }
    sealed class Picker : InkButton
    {
        readonly string[] labels;
        readonly ContextMenuStrip popup=new ContextMenuStrip();
        int index;
        public int SelectedIndex{get{return index;}set{index=value;Text=labels[value];AccessibleDescription=Text;Invalidate();}}
        public Picker(string[] options){
            picker=true;labels=options;SelectedIndex=0;
            AccessibleRole=AccessibleRole.ButtonDropDown;
            popup.ShowImageMargin=false;popup.BackColor=Theme.Panel;popup.ForeColor=Theme.Text;
            popup.Renderer=new DarkMenu();
            for(int i=0;i<labels.Length;i++){
                int choice=i;
                popup.Items.Add(labels[i],null,delegate{SelectedIndex=choice;});
            }
            popup.Closed+=delegate{expanded=false;Invalidate();};
        }
        protected override void OnClick(EventArgs e){
            base.OnClick(e);
            popup.MinimumSize=new Size(Width,0);
            expanded=true;Invalidate();popup.Show(this,new Point(0,Height+D(3)));popup.Items[index].Select();
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys key){
            if(key==Keys.F4||key==(Keys.Alt|Keys.Down)){PerformClick();return true;}
            if(key==Keys.Up||key==Keys.Down){SelectedIndex=key==Keys.Up?0:1;return true;}
            return base.ProcessCmdKey(ref msg,key);
        }
        protected override void Dispose(bool disposing){if(disposing)popup.Dispose();base.Dispose(disposing);}
        sealed class DarkMenu : ToolStripProfessionalRenderer
        {
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
                using(Brush brush=new SolidBrush(e.Item.Selected?Theme.PanelHi:Theme.Panel))e.Graphics.FillRectangle(brush,new Rectangle(Point.Empty,e.Item.Size));
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){e.TextColor=Theme.Text;base.OnRenderItemText(e);}
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
                using(Pen pen=new Pen(Theme.Line))e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
            }
        }
    }
    internal static Button Key(string label){return new InkButton{Text=label};}
    public MonoPanel(string title,string hint,string[] rows,Action<string> run,Func<string,bool> state=null)
    {
        BackColor=Theme.Bg;DoubleBuffered=true;
        Label heading=Caption(title,false), sub=Caption(hint,true),status=Caption("",true);
        heading.Font=Ui.Semi(17);
        TextBox find=new TextBox{Font=Ui.Reg(10),BackColor=Theme.Panel,ForeColor=Theme.Text,BorderStyle=BorderStyle.None,AccessibleName="Search settings"};
        Panel field=new Panel{BackColor=Theme.Panel};field.Controls.Add(find);
        Label cue=Caption("Search settings…",true);field.Controls.Add(cue);cue.BringToFront();
        cue.Click+=delegate{find.Focus();};find.Enter+=delegate{cue.Hide();};find.Leave+=delegate{cue.Visible=find.TextLength==0;};
        Button refresh=Key("↻"),reset=Key("Reset"),save=Key("Apply changes");
        refresh.AccessibleName="Reload saved preferences";
        save.BackColor=Theme.Text;save.ForeColor=Theme.Bg;
        Panel list=new Panel{AutoScroll=true,BackColor=Theme.Bg};
        Controls.AddRange(new Control[]{heading,sub,field,refresh,reset,list,status,save});
        Dictionary<string,Picker> choices=new Dictionary<string,Picker>();
        List<Panel> cards=new List<Panel>();
        foreach(string spec in rows){
            string[] parts=spec.Split('|');string id=parts[0];
            Panel row=new Panel{BackColor=Theme.Card,Tag=spec};
            Label name=Caption(parts[1],false),detail=Caption(parts[2],true);
            Control right;
            if(id=="quickBoost"||id=="quickDiscord"){
                Button toggle=Key("");
                Action sync=delegate{
                    bool on=state(id);
                    toggle.Text=on?"ON   /   TURN OFF":"OFF   /   TURN ON";
                    toggle.BackColor=on?Theme.Text:Theme.Panel;
                    toggle.ForeColor=on?Theme.Bg:Theme.Text;
                };
                toggle.Click+=delegate{run(id);sync();};
                refresh.Click+=delegate{sync();};VisibleChanged+=delegate{sync();};sync();right=toggle;
            }
            else if(id=="value"){Label v=Caption(parts[3],false);v.TextAlign=ContentAlignment.MiddleRight;right=v;}
            else if(id.StartsWith("~")){
                Picker c=new Picker(id=="~tray"?new string[]{"Enabled","Disabled"}:new string[]{"Off","On"});
                choices[id]=c;right=c;
            }else{
                Button b=Key(id=="!repair"||id=="!eqsetup"||id=="@nvprofile"?"APPLY":"OPEN");
                b.Click+=delegate{run(id);};right=b;
            }
            right.AccessibleName=parts[1];row.Controls.AddRange(new Control[]{name,detail,right});
            row.Resize+=delegate{
                int w=Math.Min(D(165),row.Width/3),x=row.Width-w-D(16);
                name.SetBounds(D(16),D(13),Math.Max(1,x-D(24)),D(21));
                detail.SetBounds(D(16),D(35),Math.Max(1,x-D(24)),D(23));
                right.SetBounds(x,D(16),w,D(34));

            };
            row.Paint+=delegate(object sender,PaintEventArgs e){using(Pen pen=new Pen(Theme.Line))e.Graphics.DrawRectangle(pen,0,0,row.Width-1,row.Height-1);};
            cards.Add(row);list.Controls.Add(row);
        }
        Action arrange=delegate{
            int w=ClientSize.Width,h=ClientSize.Height,y=0;
            heading.SetBounds(0,D(5),w,D(33));sub.SetBounds(0,D(40),w,D(22));
            field.SetBounds(0,D(77),Math.Max(1,w-D(110)),D(36));
            find.SetBounds(D(12),D(9),Math.Max(1,field.Width-D(24)),D(21));cue.Bounds=find.Bounds;
            refresh.SetBounds(w-D(101),D(77),D(36),D(36));reset.SetBounds(w-D(58),D(77),D(58),D(36));
            list.SetBounds(0,D(125),w,Math.Max(1,h-D(125)-(choices.Count>0?D(56):0)));
            list.SuspendLayout();list.AutoScrollPosition=Point.Empty;
            int count=0;
            foreach(Panel row in cards){
                row.Visible=((string)row.Tag).IndexOf(find.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0;
                if(((string)row.Tag).IndexOf(find.Text.Trim(),StringComparison.OrdinalIgnoreCase)<0)continue;
                row.SetBounds(0,y,Math.Max(1,w-SystemInformation.VerticalScrollBarWidth),D(67));y+=D(67);count++;
            }
            list.ResumeLayout(true);
            save.Visible=choices.Count>0;status.Visible=choices.Count>0||count==0;
            int bottom=Math.Min(h-D(38),D(142)+y);
            if(choices.Count>0||count==0)list.Height=Math.Max(1,bottom-list.Top-D(8));
            save.BringToFront();status.BringToFront();
            save.SetBounds(w-D(135),bottom,D(135),D(36));status.SetBounds(0,bottom+D(8),Math.Max(1,w-D(145)),D(25));
            if(count==0)status.Text="No matching settings";else if(status.Text=="No matching settings")status.Text="";
        };
        Action load=delegate{
            foreach(var pair in choices)pair.Value.SelectedIndex=AtelierPrefs.Get(pair.Key=="~tray"?"closeTray":"motion")=="off"?1:0;
            find.Clear();status.Text="";
        };
        refresh.Click+=delegate{load();};
        reset.Click+=delegate{find.Clear();foreach(var pair in choices)pair.Value.SelectedIndex=0;if(choices.Count>0)status.Text="Defaults staged";};
        save.Click+=delegate{
            try{foreach(var pair in choices)AtelierPrefs.Set(pair.Key=="~tray"?"closeTray":"motion",pair.Value.SelectedIndex==1?"off":"on");status.Text="Preferences saved";}
            catch(Exception ex){status.Text=ex.Message;}
        };
        find.TextChanged+=delegate{cue.Visible=find.TextLength==0&&!find.Focused;arrange();};Resize+=delegate{arrange();};load();arrange();
    }
}

sealed class FirmwareView : Panel
{
    static int busy;
    readonly TextBox query=new TextBox{BackColor=Theme.Panel,ForeColor=Theme.Text,BorderStyle=BorderStyle.FixedSingle,Font=Ui.Reg(10),AccessibleName="Search BIOS"};
    readonly Label status=new Label{ForeColor=Theme.Muted,Font=Ui.Reg(9),AutoEllipsis=true};
    readonly DataGridView table=new DataGridView();
    readonly Button read=MonoPanel.Key("EXPORT");
    HwBiosDump snapshot;
    public FirmwareView(bool live)
    {
        BackColor=Theme.Bg;
        Label title=new Label{Text="BIOS   /   Read only",Font=Ui.Semi(15),ForeColor=Theme.Text};
        table.EnableHeadersVisualStyles=false;table.BackgroundColor=Theme.Bg;table.GridColor=Theme.Line;
        table.BorderStyle=BorderStyle.None;table.RowHeadersVisible=false;table.AllowUserToAddRows=false;
        table.AllowUserToDeleteRows=false;table.ReadOnly=true;table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        table.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
        table.DefaultCellStyle=new DataGridViewCellStyle{BackColor=Theme.Card,ForeColor=Theme.Text,SelectionBackColor=Theme.PanelHi,SelectionForeColor=Theme.Text,Font=Ui.Reg(9)};
        table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=Theme.Panel,ForeColor=Theme.Muted,Font=Ui.Semi(9)};
        table.Columns.Add("question","SETTING");table.Columns.Add("value","CURRENT");table.Columns.Add("token","TOKEN");
        table.Columns[0].FillWeight=55;table.Columns[1].FillWeight=30;table.Columns[2].FillWeight=15;
        table.RowTemplate.Height=Shell.S(34);
        Controls.AddRange(new Control[]{title,query,read,table,status});
        Resize+=delegate{
            int w=ClientSize.Width,h=ClientSize.Height;
            title.SetBounds(0,0,w,Shell.S(35));status.SetBounds(0,Shell.S(38),w,Shell.S(40));
            query.SetBounds(0,Shell.S(82),Math.Max(1,w-Shell.S(130)),Shell.S(32));
            read.SetBounds(w-Shell.S(120),Shell.S(78),Shell.S(120),Shell.S(32));
            table.SetBounds(0,Shell.S(122),w,Math.Max(1,h-Shell.S(122)));
        };
        query.TextChanged+=delegate{RenderRows();};
        read.Enabled=live;read.Click+=delegate{Export();};
        status.Text="Search by name, value or token";
        bool started=false;
        HandleCreated+=delegate{if(live&&!started){started=true;BeginInvoke(new Action(Export));}};
    }
    void RenderRows(){
        table.Rows.Clear();if(snapshot==null)return;
        foreach(HwBiosQ q in snapshot.Qs)
            if((q.Question+" "+q.Current+" "+q.Token).IndexOf(query.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0)
                table.Rows.Add(q.Question,q.Current,q.Token);
    }
    static bool Verified(string exe){
        if(String.IsNullOrEmpty(exe))return false;
        string ps=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        string script="$s=Get-AuthenticodeSignature -LiteralPath $env:CUTE_SCE; if($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'O=\"?American Megatrends'){exit 1};exit 0";
        var si=new System.Diagnostics.ProcessStartInfo(ps,"-NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        si.UseShellExecute=false;si.CreateNoWindow=true;si.EnvironmentVariables["CUTE_SCE"]=exe;
        using(var p=System.Diagnostics.Process.Start(si)){return p.WaitForExit(20000)&&p.ExitCode==0;}
    }
    void Export(){
        if(IsDisposed)return;
        if(Interlocked.CompareExchange(ref busy,1,0)!=0){status.Text="Another export is running. Retry shortly.";return;}
        read.Enabled=false;status.Text="Reading firmware settings with SCEWIN…";
        ThreadPool.QueueUserWorkItem(delegate{
            HwBiosDump data=null;string error="";
            try{
                string exe=HwBios.Exe();
                if(!File.Exists(exe))error="SCEWIN missing from CuteOS Manual.";
                else using(FileStream held=File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(!Verified(exe))error="Cannot verify the AMI signature. Export skipped.";
                    else error=HwBios.Export(Path.Combine(HwBios.Dir,"settings-"+Guid.NewGuid().ToString("N")+".txt"),out data,exe);
                }
            }catch(Exception ex){error=ex.Message;}
            finally{Interlocked.Exchange(ref busy,0);}
            try{BeginInvoke(new Action(delegate{
                if(IsDisposed)return;read.Enabled=true;
                if(error.Length>0){status.Text=error;return;}
                snapshot=data;status.Text=data.Qs.Count+" settings   /   "+data.File;RenderRows();
            }));}catch(InvalidOperationException){}
        });
    }
}

sealed class InputWorkbench : Panel
{
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",SetLastError=true)]
    static extern bool Read(uint action,uint arg,out int result,uint flags);
    [DllImport("user32.dll",EntryPoint="SystemParametersInfoW",SetLastError=true)]
    static extern bool Write(uint action,uint arg,IntPtr data,uint flags);
    readonly FlowLayoutPanel rows=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
    readonly Label status=new Label{ForeColor=Theme.Muted,Font=Ui.Reg(9),Height=Shell.S(58)};
    public InputWorkbench(bool mouse){
        BackColor=Theme.Bg;Controls.Add(rows);
        rows.Controls.Add(new Label{Text=mouse?"Mouse":"Keyboard",Font=Ui.Semi(16),ForeColor=Theme.Text,Height=Shell.S(44)});
        rows.Controls.Add(status);
        status.Text=mouse?Detect()+"Windows pointer settings only. Raw input games may ignore these changes.":"Windows key repeat   /   Does not change switch actuation.";
        if(mouse){
            rows.Controls.Add(new IncaControl());
            Add("Pointer speed",0x70,0x71,1,20);
            Add("Lines per wheel step",0x68,0x69,0,100);
        }else{
            Add("Repeat speed   /   0 slow to 31 fast",10,11,0,31);
            Add("Repeat delay   /   0 short to 3 long",22,23,0,3);
        }
        rows.Resize+=delegate{foreach(Control c in rows.Controls)c.Width=Math.Max(1,rows.ClientSize.Width-Shell.S(30));};
        foreach(Control c in rows.Controls)c.Width=Math.Max(1,rows.ClientSize.Width-Shell.S(30));
    }
    // OpenMouse mouse-protocol/src/lamzu device identifiers. A receiver ID alone does not establish pairing.
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int CM_Locate_DevNodeW(out uint node,string id,uint flags);
    static string Detect(){
        try{using(var usb=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB")){
            foreach(string k in usb.GetSubKeyNames()){
                string kind=k=="VID_37B0&PID_0009"?"INCA wired":k=="VID_37B0&PID_000F"?"INCA 1K receiver":k=="VID_37B0&PID_0010"?"INCA 8K receiver":k=="VID_37B0&PID_005A"?"INCA V2 wired":null;
                if(kind==null)continue;
                using(var device=usb.OpenSubKey(k)){
                    if(device==null)continue;
                    foreach(string instance in device.GetSubKeyNames()){
                        uint node;
                        if(CM_Locate_DevNodeW(out node,@"USB\"+k+@"\"+instance,0)==0)
                            return "LAMZU   /   "+kind+"   /   "+k+"\n";
                    }
                }
            }
        }}catch(Exception){}
        return "";
    }
    void Add(string name,uint get,uint set,int min,int max){
        Panel row=new Panel{Height=Shell.S(88),BackColor=Theme.Card};
        Label title=new Label{Text=name,Font=Ui.Semi(10),ForeColor=Theme.Text};
        NumericUpDown number=new NumericUpDown{Minimum=min,Maximum=max,BackColor=Theme.Panel,ForeColor=Theme.Text,Font=Ui.Reg(10),AccessibleName=name};
        Button apply=MonoPanel.Key("APPLY");
        int value;
        if(!Read(get,0,out value,0)||value<min||value>max){number.Enabled=apply.Enabled=false;title.Text+="  (custom or unavailable)";}
        else number.Value=value;
        apply.Click+=delegate{
            int result,n=(int)number.Value;
            bool ok=Write(set,set==0x71?0u:(uint)n,set==0x71?new IntPtr(n):IntPtr.Zero,3);
            status.Text=ok&&Read(get,0,out result,0)&&result==n?"Applied and verified   /   "+name:"Could not verify "+name;
        };
        row.Controls.AddRange(new Control[]{title,number,apply});
        row.Resize+=delegate{
            title.SetBounds(Shell.S(14),Shell.S(9),row.Width-Shell.S(26),Shell.S(25));
            number.SetBounds(Shell.S(14),Shell.S(43),Math.Max(1,row.Width-Shell.S(170)),Shell.S(32));
            apply.SetBounds(row.Width-Shell.S(143),Shell.S(40),Shell.S(128),Shell.S(34));
        };
        rows.Controls.Add(row);
    }
}

// Protocol references: OpenMouse-Project/mouse-protocol docs/lamzu-inca-testing.md,
// src/drivers/lamzu/hid.ts and src/lamzu/index.ts. Only the normal INCA MI_02 channel.
// No bootloader, firmware flash, pairing commands or background polling.
sealed class IncaControl : Panel
{
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Get_Device_Interface_ListW(ref Guid type,string id,[Out] char[] paths,uint size,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint attrs,IntPtr template);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle h,[In,Out]byte[] bytes,int count);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle h,byte[] bytes,int count);
    static readonly byte[] codes={8,4,2,1,16,32,64,128};
    static readonly int[] hz={125,250,500,1000,1000,2000,4000,8000};
    static int busy;
    readonly Label summary=new Label{ForeColor=Theme.Text,Font=Ui.Reg(9),AutoEllipsis=true};
    readonly DarkCombo rates=new DarkCombo();
    readonly Button scan=MonoPanel.Key("READ"),apply=MonoPanel.Key("APPLY"),undo=MonoPanel.Key("UNDO");
    string detected;
    byte profile,original;
    public IncaControl(){
        BackColor=Theme.Card;Height=Shell.S(136);
        summary.Text="INCA 8K   /   Close other mouse configurators, then read the current polling rate.";
        Controls.AddRange(new Control[]{summary,rates,scan,apply,undo});
        rates.Enabled=apply.Enabled=undo.Enabled=false;
        Resize+=delegate{
            int w=Width-Shell.S(28),gap=Shell.S(6),b=Math.Min(w/5,Shell.S(103));
            summary.SetBounds(Shell.S(14),Shell.S(10),w,Shell.S(72));
            rates.SetBounds(Shell.S(14),Shell.S(86),Math.Max(1,w-3*(gap+b)),Shell.S(34));
            int x=Shell.S(14)+w-3*b-2*gap;
            foreach(Button key in new[]{scan,apply,undo}){key.SetBounds(x,Shell.S(86),b,Shell.S(34));x+=b+gap;}
        };
        scan.Click+=delegate{Operate(-1);};
        apply.Click+=delegate{
            if(rates.SelectedIndex<0)return;
            if(MessageBox.Show(this,"Change the active INCA profile polling rate? This is experimental. CuteTool will read it back and keep Undo available on this page.","INCA polling rate",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)==DialogResult.OK)
                Operate(Int32.Parse(rates.SelectedItem.ToString().Split(' ')[0]));
        };
        undo.Click+=delegate{Operate(0);};
    }
    static string Device(){
        Guid hid=new Guid("4d1e55b2-f16f-11cf-88cb-001111000030");
        char[] list=new char[131072];string found=null;
        if(CM_Get_Device_Interface_ListW(ref hid,null,list,(uint)list.Length,0)!=0)throw new IOException("HID enumeration failed.");
        foreach(string path in new string(list).Split('\0')){
            if(!path.StartsWith(@"\\?\hid#vid_37b0&pid_0009&mi_02#",StringComparison.OrdinalIgnoreCase)&&
               !path.StartsWith(@"\\?\hid#vid_37b0&pid_0010&mi_02#",StringComparison.OrdinalIgnoreCase))continue;
            if(found!=null)throw new IOException("Connect only one INCA interface (cable or 8K receiver).");
            found=path;
        }
        if(found==null)throw new IOException("INCA cable or 8K receiver not detected.");
        return found;
    }
    static byte[] Exchange(Microsoft.Win32.SafeHandles.SafeFileHandle h,byte target,byte page,byte cmd,byte length,params byte[] args){
        byte[] report=new byte[65];report[3]=target;report[4]=length;report[5]=page;report[6]=cmd;
        Array.Copy(args,0,report,7,args.Length);
        if(!HidD_SetFeature(h,report,65))throw new IOException("INCA request rejected.");
        for(int i=0;i<12;i++){
            Thread.Sleep(30);
            byte[] answer=new byte[65];
            if(!HidD_GetFeature(h,answer,65)||answer[1]==0xa2)throw new IOException("INCA read failed.");
            if(answer[1]!=0xa1||answer[3]!=target||answer[5]!=page||answer[6]!=cmd)continue;
            if(answer[4]>58)break;
            byte[] data=new byte[answer[4]];Array.Copy(answer,7,data,0,data.Length);return data;
        }
        throw new IOException("INCA did not confirm the command.");
    }
    static byte Rate(Microsoft.Win32.SafeHandles.SafeFileHandle h,byte p){
        byte[] r=Exchange(h,2,1,0x80,2,p);
        if(r.Length!=2||r[0]!=p||Array.IndexOf(codes,r[1])<0)throw new IOException("Unknown polling response.");
        return r[1];
    }
    static void Set(Microsoft.Win32.SafeHandles.SafeFileHandle h,byte p,byte v){
        Exchange(h,2,1,0,2,p,v);
        if(hz[Array.IndexOf(codes,Rate(h,p))]!=hz[Array.IndexOf(codes,v)])throw new IOException("Polling readback mismatch.");
    }
    internal static bool Compatible(byte[] mouse,byte[] dongle){
        return mouse.Length>=6&&mouse[0]==0&&mouse[1]==0&&mouse[2]==0&&mouse[3]==18&&mouse[4]==0&&mouse[5]==9&&
            (dongle==null||(dongle.Length>=9&&dongle[0]==0&&dongle[1]==0&&dongle[2]==0&&dongle[3]==18&&dongle[4]==0&&dongle[5]==0x37&&dongle[6]==0xb0&&dongle[7]==0&&dongle[8]==16));
    }
    void Operate(int request){
        if(Interlocked.CompareExchange(ref busy,1,0)!=0)return;
        apply.Enabled=undo.Enabled=scan.Enabled=rates.Enabled=false;summary.Text="Reading INCA…";
        ThreadPool.QueueUserWorkItem(delegate{
            string result="";bool verified=false,wireless=false;int current=0;
            try{
                string path=Device();wireless=path.IndexOf("pid_0010",StringComparison.OrdinalIgnoreCase)>=0;
                using(var h=CreateFileW(path,0xc0000000,3,IntPtr.Zero,3,0,IntPtr.Zero)){
                    if(h.IsInvalid)throw new IOException("Cannot open INCA. Close other mouse tools.");
                    byte[] m=Exchange(h,2,0,0x81,16),d=wireless?Exchange(h,0,0,0x81,16):null;
                    if(!Compatible(m,d))throw new IOException("Unverified INCA firmware. Writes require 0.18 on the mouse and connected receiver.");
                    byte[] a=Exchange(h,2,0,0x85,1);
                    if(a.Length!=1||a[0]<1||a[0]>5)throw new IOException("Unknown active profile.");
                    byte p=a[0],before=Rate(h,p);
                    if(request<0){
                        if(wireless?before==4||before==8:before>16)throw new IOException("Unexpected rate for this connection.");
                        if(path!=detected||profile!=p){detected=path;profile=p;original=before;}
                    }else{
                        if(path!=detected||profile!=p)throw new IOException("Device or profile changed. Read again.");
                        int index=Array.IndexOf(hz,request);
                        if(request!=0&&(index<0||(wireless?request<500:request>1000)))throw new IOException("Unsupported rate.");
                        byte next=request==0?original:codes[index];
                        if(next!=before){
                            try{Set(h,p,next);}
                            catch{
                                try{Set(h,p,before);}
                                catch{throw new IOException("Could not verify recovery. Check the rate in LAMZU Aurora.");}
                                throw new IOException("Change failed. Previous rate restored.");
                            }
                        }
                    }
                    current=hz[Array.IndexOf(codes,Rate(h,p))];verified=true;
                    result="INCA 8K   /   "+(wireless?"Receiver":"Wired")+"   /   Firmware 0.18   /   Profile "+p+"\nPolling rate   "+current+" Hz     ·     Undo restores "+hz[Array.IndexOf(codes,original)]+" Hz";
                }
            }catch(Exception e){result=e.Message;}
            finally{Interlocked.Exchange(ref busy,0);}
            try{BeginInvoke(new Action(delegate{
                if(IsDisposed)return;scan.Enabled=true;summary.Text=result;rates.SelectedIndex=-1;rates.Items.Clear();
                if(!verified)return;
                foreach(int value in new[]{125,250,500,1000,2000,4000,8000}){
                    if(wireless?value<500:value>1000)continue;
                    rates.Items.Add(value+" Hz");
                    if(value==current)rates.SelectedIndex=rates.Items.Count-1;
                }
                apply.Enabled=rates.Enabled=rates.SelectedIndex>=0;
                undo.Enabled=current!=hz[Array.IndexOf(codes,original)];
            }));}catch(InvalidOperationException){}
        });
    }
}
