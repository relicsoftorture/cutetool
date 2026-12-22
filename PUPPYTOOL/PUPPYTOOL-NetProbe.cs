// PUPPYTOOL-NetProbe.cs - UDP echo test for the network page and CuteOS-NetTest.ps1 (C# 5, no other dependency).
// A ping only measures ICMP. This sends numbered UDP packets at a steady rate - like a game does - to a second PC in the
// same home network that runs the echo side, so the numbers contain the adapter and the switch, not the internet.
//   other PC:  PUPPYTOOL.exe --netecho        this PC: the Network page, or CuteOS-NetTest.ps1 -Endpoint <address>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

public sealed class UdpResult { public int Sent, Received, Lost, Reordered, Duplicate; public double MedianMs = double.NaN, P99Ms = double.NaN, MaxMs = double.NaN, JitterMs = double.NaN; public string Error = ""; public double LossPct { get { return Sent == 0 ? 0 : 100.0 * Lost / Sent; } } }

public static class NetProbe
{
    public const int Port = 47811; const uint Magic = 0x43555445;   // "CUTE": the echo side answers nothing else
    // answers only packets that carry the mark, only to private addresses, same size back (no amplification)
    public static void Echo(int port, ManualResetEvent stop)
    {
        using (UdpClient u = new UdpClient(new IPEndPoint(IPAddress.Any, port)))
        {
            u.Client.ReceiveTimeout = 500;
            while (!stop.WaitOne(0))
            {
                try { IPEndPoint from = new IPEndPoint(IPAddress.Any, 0); byte[] b = u.Receive(ref from); if (b.Length >= 16 && b.Length <= 1200 && BitConverter.ToUInt32(b, 0) == Magic && Private(from.Address)) u.Send(b, b.Length, from); }
                catch (SocketException) { }
            }
        }
    }
    public static bool Private(IPAddress a) { if (IPAddress.IsLoopback(a)) return true; byte[] b = a.GetAddressBytes(); return b.Length == 4 && (b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 169 && b[1] == 254)); }

    public static UdpResult Run(string host, int port, int count, int perSecond)
    {
        UdpResult r = new UdpResult(); IPAddress ip; if (!IPAddress.TryParse(host, out ip) || !Private(ip)) { r.Error = "enter the local IPv4 address of the other PC"; return r; }
        double[] rtt = new double[count]; for (int i = 0; i < count; i++) rtt[i] = double.NaN; long[] at = new long[count]; double f = Stopwatch.Frequency / 1000.0;
        using (UdpClient u = new UdpClient())
        {
            u.Connect(ip, port); u.Client.ReceiveTimeout = 500; bool done = false; int high = -1; object g = new object();
            Thread rx = new Thread(delegate()
            {
                IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                while (!done)
                {
                    try
                    {
                        byte[] b = u.Receive(ref from); long now = Stopwatch.GetTimestamp(); if (b.Length < 16 || BitConverter.ToUInt32(b, 0) != Magic) continue; int n = BitConverter.ToInt32(b, 4); if (n < 0 || n >= count) continue;
                        lock (g) { if (!double.IsNaN(rtt[n])) { r.Duplicate++; continue; } rtt[n] = (now - at[n]) / f; r.Received++; if (n < high) r.Reordered++; else high = n; }
                    }
                    catch (SocketException) { } catch (ObjectDisposedException) { return; }
                }
            });
            rx.IsBackground = true; rx.Priority = ThreadPriority.AboveNormal; rx.Start(); byte[] p = new byte[100]; BitConverter.GetBytes(Magic).CopyTo(p, 0); long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                long due = start + (long)(i * (double)Stopwatch.Frequency / perSecond); while (true) { double left = (due - Stopwatch.GetTimestamp()) / f; if (left <= 0) break; if (left > 2) Thread.Sleep(1); else Thread.SpinWait(50); }
                BitConverter.GetBytes(i).CopyTo(p, 4); at[i] = Stopwatch.GetTimestamp(); try { u.Send(p, p.Length); } catch (SocketException) { } r.Sent++;
            }
            Thread.Sleep(600); done = true; rx.Join(1000);
        }
        List<double> l = new List<double>(); double j = 0; int jn = 0; for (int i = 0; i < count; i++) { if (double.IsNaN(rtt[i])) continue; l.Add(rtt[i]); if (i > 0 && !double.IsNaN(rtt[i - 1])) { j += Math.Abs(rtt[i] - rtt[i - 1]); jn++; } }
        r.Lost = r.Sent - r.Received; if (l.Count == 0) { r.Error = "no answer - start the echo side on the other PC and allow it in its firewall"; return r; }
        l.Sort(); r.MedianMs = l[l.Count / 2]; r.P99Ms = l[Math.Min(l.Count - 1, (int)(l.Count * .99))]; r.MaxMs = l[l.Count - 1]; r.JitterMs = jn == 0 ? 0 : j / jn; return r;
    }
}
