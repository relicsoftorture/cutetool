// CI only: the TraySense port without a real desktop - readings, the bar drawing (GDI, fonts, icon
// glyphs), the hover graph and the tray-icon drawing, the settings round trip.
// Compiled with PUPPYTOOL.cs: csc /main:TrayTest ... PUPPYTOOL\PUPPYTOOL.cs ci\TrayTest.cs
using System;
using System.IO;
using System.Drawing;
using System.Threading;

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

        TraySettings s = new TraySettings(); s.Layout = 2; s.Position = 1; s.Mask = 5; s.Save();
        TraySettings l = TraySettings.Load();
        if (l.Layout != 2 || l.Position != 1 || l.Mask != 5) { Console.WriteLine("FAIL: settings round trip"); fail++; }
        File.Delete(TraySettings.FilePath);
        Console.WriteLine(fail == 0 ? "tray check OK" : fail + " check(s) failed");
        return fail == 0 ? 0 : 1;
    }
}
