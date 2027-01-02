// CI only: the TraySense port without a real desktop - readings, the bar drawing (GDI, fonts, icon
// glyphs), the hover graph and the tray-icon drawing, the settings round trip.
// Compiled with PUPPYTOOL.cs: csc /main:TrayTest ... PUPPYTOOL\PUPPYTOOL.cs ci\TrayTest.cs
using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Collections.Generic;

static class TrayTest
{
    // the bar over a dark Windows 11 taskbar colour, 3x zoom
    static void Save(TsBar b, string name)
    {
        if (b.LastPx == null) return;
        int W = b.W, H = b.H, Z = 3;
        using (Bitmap bmp = new Bitmap(W * Z, H * Z))
        {
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                int p = b.LastPx[y * W + x], a = (p >> 24) & 0xFF;
                int r = ((p >> 16) & 0xFF) + 28 * (255 - a) / 255, g = ((p >> 8) & 0xFF) + 28 * (255 - a) / 255, bl = (p & 0xFF) + 34 * (255 - a) / 255;
                Color c = Color.FromArgb(Math.Min(255, r), Math.Min(255, g), Math.Min(255, bl));
                for (int j = 0; j < Z; j++) for (int i = 0; i < Z; i++) bmp.SetPixel(x * Z + i, y * Z + j, c);
            }
            Directory.CreateDirectory("shots"); bmp.Save(Path.Combine("shots", name));
            Console.WriteLine("PNG " + name + " " + Convert.ToBase64String(File.ReadAllBytes(Path.Combine("shots", name))));
        }
    }
    [STAThread]
    static int Main()
    {
        int fail = 0;
        Ts.Mask = (1 << Ts.N) - 1;
        Ts.InitOnce(); Ts.SampleOnce(); Thread.Sleep(1200); Ts.SampleOnce(); Ts.HistPush(); Ts.SampleOnce(); Ts.HistPush();
        for (int m = 0; m < Ts.N; m++) Console.WriteLine(Ts.Names[m] + ": " + (Ts.Ok[m] ? Ts.Val[m].ToString("0.0") : "n/a"));
        Console.WriteLine("GPU: " + Ts.GpuName + ", PawnIO state " + Ts.pioState);
        if (!Ts.Ok[Ts.CPU] || Ts.Val[Ts.CPU] < 0 || Ts.Val[Ts.CPU] > 100) { Console.WriteLine("FAIL: CPU usage"); fail++; }
        if (!Ts.Ok[Ts.RAM]) { Console.WriteLine("FAIL: RAM"); fail++; }
        if (!Ts.Ok[Ts.DISKA]) { Console.WriteLine("FAIL: storage utilization"); fail++; }

        // the bar without a taskbar (TraySense draws at 40 px then), one row and two rows
        using (TsBar b = new TsBar(IntPtr.Zero, true))
        {
            b.Rows = 1; b.Draw(true); Save(b, "bar-one-row.png");
            Console.WriteLine("bar one row: " + b.W + " x " + b.H + ", groups " + b.Grc.Count);
            if (b.W < 40 || b.H < 16 || b.Grc.Count < 3) { Console.WriteLine("FAIL: bar drawing"); fail++; }
            int one = b.W;
            b.Compact = true; b.Draw(true); Save(b, "bar-two-rows.png");
            Console.WriteLine("bar two rows: " + b.W + " x " + b.H);
            if (b.W >= one) { Console.WriteLine("FAIL: two rows not narrower"); fail++; }
            using (TsGraph g = new TsGraph()) { g.Bar = b; g.Gid = TsBar.G_CPU; g.Redraw(); }
        }
        using (TsTrayIcons ti = new TsTrayIcons()) ti.Refresh(true, true);

        // media bar text: over the CuteShell glass taskbar, a light wallpaper and a mid tone, 2x zoom
        TraySettings ms = new TraySettings(); ms.MediaArtist = true;
        using (MediaWidget mw = new MediaWidget(ms))
        {
            mw.TestSet("Midnight City (Extended Mix)", "M83", true);
            using (Bitmap pic = mw.Picture(352, 44))
            {
                Color[] backs = { Color.FromArgb(20, 18, 26), Color.FromArgb(214, 206, 222), Color.FromArgb(70, 96, 140) };
                int Z = 2;
                using (Bitmap o = new Bitmap(352 * Z, 44 * Z * backs.Length))
                {
                    for (int k = 0; k < backs.Length; k++) for (int y = 0; y < 44; y++) for (int x = 0; x < 352; x++)
                    {
                        Color c = pic.GetPixel(x, y); float a = c.A / 255f; Color bk = backs[k];
                        Color m = Color.FromArgb((int)(c.R * a + bk.R * (1 - a)), (int)(c.G * a + bk.G * (1 - a)), (int)(c.B * a + bk.B * (1 - a)));
                        for (int j = 0; j < Z; j++) for (int i = 0; i < Z; i++) o.SetPixel(x * Z + i, (k * 44 + y) * Z + j, m);
                    }
                    Directory.CreateDirectory("shots"); o.Save(Path.Combine("shots", "media-bar.png"));
                    Console.WriteLine("PNG media-bar.png " + Convert.ToBase64String(File.ReadAllBytes(Path.Combine("shots", "media-bar.png"))));
                }
            }
        }

        int mediaX,w;
        var slots = new List<Rectangle> { new Rectangle(8,0,350,48), new Rectangle(1050,0,340,48) };
        if (!MediaWidget.FitMedia(1920,0,300,150,slots,out mediaX,out w) || mediaX!=8 || w!=300) { Console.WriteLine("FAIL: media left default"); fail++; }
        if (!MediaWidget.FitMedia(1920,1200,300,150,slots,out mediaX,out w) || mediaX!=1090 || w!=300) { Console.WriteLine("FAIL: media drag right"); fail++; }
        if (MediaWidget.FitMedia(1920,0,300,150,new List<Rectangle>(),out mediaX,out w)) { Console.WriteLine("FAIL: media overlaps a filled bar"); fail++; }
        if (!MediaWidget.FitMedia(1920,0,300,150,new List<Rectangle>{new Rectangle(10,0,180,48)},out mediaX,out w)||w!=180) { Console.WriteLine("FAIL: media compact fit"); fail++; }
        Rectangle placed;
        if(!MediaWidget.BesideRust(new Rectangle(0,1032,1920,48),new Rectangle(0,0,1920,1080),0,352,44,out placed)||placed.X!=4||placed.Y!=-48){Console.WriteLine("FAIL: WinRust bottom bar");fail++;}
        if(!MediaWidget.BesideRust(new Rectangle(-1920,0,1920,48),new Rectangle(-1920,0,1920,1080),1700,352,44,out placed)||placed.Right>1920||placed.Y!=52){Console.WriteLine("FAIL: WinRust top secondary monitor");fail++;}
        if(MediaWidget.BesideRust(new Rectangle(0,1079,1920,48),new Rectangle(0,0,1920,1080),0,352,44,out placed)){Console.WriteLine("FAIL: hidden WinRust bar");fail++;}
        if(MediaWidget.BesideRust(new Rectangle(0,0,40,1080),new Rectangle(0,0,1920,1080),0,352,44,out placed)){Console.WriteLine("FAIL: vertical bar must not overlap");fail++;}
        if(!MediaWidget.RustPlacement(new Rectangle(0,1032,1920,48),new Rectangle(0,0,1920,1080),0,352,44,true,out placed)||placed.X!=4||placed.Y!=2||placed.Bottom>48){Console.WriteLine("FAIL: WinRust inline bottom bar");fail++;}
        if(!MediaWidget.RustPlacement(new Rectangle(-1920,0,1920,48),new Rectangle(-1920,0,1920,1080),1700,352,44,true,out placed)||placed.Right>1920||placed.Y!=2||placed.Bottom>48){Console.WriteLine("FAIL: WinRust inline top secondary monitor");fail++;}
        if(MediaWidget.RustPlacement(new Rectangle(0,1079,1920,48),new Rectangle(0,0,1920,1080),0,352,44,true,out placed)){Console.WriteLine("FAIL: hidden inline bar");fail++;}
        if(MediaWidget.RustPlacement(new Rectangle(0,1040,1920,48),new Rectangle(0,0,1920,1080),0,352,44,true,out placed)){Console.WriteLine("FAIL: partially hidden inline bar");fail++;}
        using(MediaWidget rust=new MediaWidget(new TraySettings())){
            rust.TestSet("Example track","Example artist",true,true);
            using(Bitmap img=rust.Picture(352,44)){
                Directory.CreateDirectory("shots");img.Save(Path.Combine("shots","winrust-media.png"));
                // Empty corners, trailing space and top/bottom edges must have no visible fill or border.
                if(img.GetPixel(0,0).A>1||img.GetPixel(351,43).A>1||img.GetPixel(300,22).A!=0||img.GetPixel(200,2).A>1||img.GetPixel(200,41).A>1){Console.WriteLine("FAIL: WinRust media background is visible");fail++;}
                int controls=0,labels=0;
                for(int y=0;y<img.Height;y++)for(int x=0;x<img.Width;x++)if(img.GetPixel(x,y).A>180){if(x<115)controls++;else labels++;}
                if(controls<20||labels<20||img.GetPixel(20,2).A==0||img.GetPixel(130,2).A==0){Console.WriteLine("FAIL: WinRust media controls or song text invisible");fail++;}
                // Visible ink is identical; unused inline background is click-through.
                rust.TestSet("Example track","Example artist",true,false);
                using(Bitmap standard=rust.Picture(352,44)){
                    bool same=true;for(int y=0;y<img.Height&&same;y++)for(int x=0;x<img.Width;x++){
                        Color a=img.GetPixel(x,y),b=standard.GetPixel(x,y);
                        // Compare premultiplied visible ink, permitting the one-alpha hit-test difference.
                        if(Math.Abs(a.A-b.A)>1||Math.Abs(a.R*a.A-b.R*b.A)>510||Math.Abs(a.G*a.A-b.G*b.A)>510||Math.Abs(a.B*a.A-b.B*b.A)>510){same=false;break;}
                    }
                    if(!same){Console.WriteLine("FAIL: WinRust and Explorer media rendering differs");fail++;}
                }
            }
        }
        using (Bitmap icon=Theme.TrayBitmap(64,Color.MediumPurple)) { if (icon.GetPixel(0,0).A!=0 || icon.GetPixel(32,32).A==0) { Console.WriteLine("FAIL: cat power icon alpha"); fail++; } icon.Save(Path.Combine("shots","cat-power.png")); }
        TraySettings s = new TraySettings(); if(!s.MediaOnWinRustTaskbar){Console.WriteLine("FAIL: WinRust media not inline by default");fail++;} s.MediaOnWinRustTaskbar=false; s.Layout = 2; s.Position = 1; s.Mask = 5; s.MediaPosition=650; s.MediaSize=2; s.Interval=1000; s.Save();
        TraySettings l = TraySettings.Load();
        if (l.Layout != 2 || l.Position != 1 || l.Mask != 5 || l.MediaPosition != 650 || l.MediaSize != 2 || l.MediaOnWinRustTaskbar || l.Interval!=3000) { Console.WriteLine("FAIL: settings round trip"); fail++; }
        File.Delete(TraySettings.FilePath);
        // Exercise the real low-priority worker while game mode is active, including redundant wake requests.
        Ts.Mask=(1<<Ts.CPU)|(1<<Ts.RAM);
        var readings=new List<long>();
        var sw=System.Diagnostics.Stopwatch.StartNew();
        using(var got=new ManualResetEvent(false)){
            Ts.Sampled=delegate { lock(readings) { readings.Add(sw.ElapsedMilliseconds); if(readings.Count>=3)got.Set(); } };
            TrayHost.Game(true); Ts.Wanted=true; Ts.Start();
            for(int i=0;i<80&&!got.WaitOne(150);i++)Ts.Wake(false);
            Ts.Wanted=false; TrayHost.Game(false);
            lock(readings) {
                if(readings.Count<3 || readings[1]-readings[0]<2800 || readings[2]-readings[1]<2800) { Console.WriteLine("FAIL: game-mode sensor cadence"); fail++; }
                else Console.WriteLine("Game-mode sensor worker cadence: "+(readings[1]-readings[0])+" / "+(readings[2]-readings[1])+" ms");
                Ts.Sampled=null;
            }
        }
        Console.WriteLine(fail == 0 ? "tray check OK" : fail + " check(s) failed");
        return fail == 0 ? 0 : 1;
    }
}
