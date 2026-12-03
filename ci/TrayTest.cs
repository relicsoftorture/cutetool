// CI only: the tray parts that run without a real desktop (sensors, battery scan, HeadsetControl
// download + hash pin, settings round trip, the hover card drawing).
// Compiled with PUPPYTOOL.cs: csc /main:TrayTest ... PUPPYTOOL\PUPPYTOOL.cs ci\TrayTest.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;

static class TrayTest
{
    [STAThread]
    static int Main()
    {
        int fail = 0;
        SensorData a = Sensors.ReadOnce(); Thread.Sleep(1200); SensorData d = Sensors.ReadOnce();
        Console.WriteLine("cpu " + d.Cpu + " %, ram " + d.Ram + " % (" + d.RamUsed + " / " + d.RamTotal + " GB), gpu " + d.Gpu + ", ssd " + d.Ssd + ", down " + d.Down + " Mbps, cpu temp note: " + d.CpuTempNote);
        if (double.IsNaN(d.Cpu) || d.Cpu < 0 || d.Cpu > 100) { Console.WriteLine("FAIL: CPU load"); fail++; }
        if (double.IsNaN(d.Ram) || d.RamTotal < 1) { Console.WriteLine("FAIL: RAM"); fail++; }
        if (double.IsNaN(d.Down)) { Console.WriteLine("FAIL: network"); fail++; }

        Batteries.S = new TraySettings();
        List<BatteryDevice> found = Batteries.ScanOnce();
        Console.WriteLine("battery devices: " + found.Count);
        if (!File.Exists(Batteries.HcPath)) { Console.WriteLine("FAIL: HeadsetControl was not downloaded / its hash did not match"); fail++; }

        TraySettings s = new TraySettings(); s.Rows = 1; s.BattLow = 25; s.SNet = true; s.Save();
        TraySettings l = TraySettings.Load();
        if (l.Rows != 1 || l.BattLow != 25 || !l.SNet) { Console.WriteLine("FAIL: settings round trip"); fail++; }
        File.Delete(TraySettings.FilePath);

        using (HoverCard c = new HoverCard())
        {
            BatteryDevice b = new BatteryDevice(); b.Key = "test"; b.Name = "Test mouse"; b.Level = 42; b.Source = "test"; b.Seen = DateTime.Now;
            c.Fill(d, new List<BatteryDevice> { b }, 0);
            using (Bitmap bmp = new Bitmap(c.Width, c.Height)) c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
        }
        Console.WriteLine("mic state: " + Mic.State());
        Console.WriteLine(fail == 0 ? "tray check OK" : fail + " check(s) failed");
        return fail == 0 ? 0 : 1;
    }
}
