// PUPPYTOOL-Display.cs - Native Display Manager as a page of the CuteTool window (C# 5).
// Same behaviour as the old DisplayManager.ps1: EDID / DisplayID profiles are written byte-for-byte to the monitor's
// EDID_OVERRIDE registry key, the previous override is backed up first, the monitor is restarted through Plug and Play,
// and the change reverts by itself after 20 seconds unless it is confirmed.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class DisplayMonitor { public string Name = "", InstanceId = "", Status = ""; }
sealed class DisplayProfile
{
    public string Path = "", Name = "", Manufacturer = ""; public byte[] Bytes; public int Blocks, Product, Length; public string[] Timings = new string[0];
}
sealed class DisplayBackup { public string InstanceId = "", Backup = "", Profile = ""; public bool HadOverride; }

static class DisplayCore
{
    public static List<string> ExtraFolders = new List<string>();       // tests / portable use
    public static List<DisplayMonitor> TestMonitors;                    // tests: stand-in for Plug and Play
    public static string DataRoot { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"CuteOS\DisplayManager"); } }
    static string PendingPath { get { return System.IO.Path.Combine(DataRoot, "pending.json"); } }
    static string LastPath { get { return System.IO.Path.Combine(DataRoot, "last-backup.json"); } }

    public static void Log(string m)
    {
        try { Directory.CreateDirectory(DataRoot); File.AppendAllText(System.IO.Path.Combine(DataRoot, "display-manager.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + Environment.NewLine); } catch { }
    }

    public static List<string> ProfileFolders()
    {
        string pub = Environment.GetEnvironmentVariable("PUBLIC") ?? "", pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string app = System.IO.Path.Combine(Config.Root, "PUPPYTOOL");
        List<string> raw = new List<string>();
        raw.Add(System.IO.Path.Combine(pub, @"Desktop\CuteOS Manual\CRU")); raw.Add(System.IO.Path.Combine(pub, @"Desktop\PUPPYOS Manual\CRU"));
        raw.Add(System.IO.Path.Combine(pd, @"CuteOS\CRU")); raw.Add(System.IO.Path.Combine(pd, @"PUPPYOS\CRU"));
        raw.Add(System.IO.Path.Combine(app, @"..\CRU")); raw.Add(System.IO.Path.Combine(app, @"..\Manual\CRU"));
        raw.Add(System.IO.Path.Combine(app, @"..\..\Executables\Manual\CRU")); raw.Add(System.IO.Path.Combine(app, @"..\..\Manual\CRU"));
        raw.AddRange(ExtraFolders);
        List<string> found = new List<string>();
        foreach (string r in raw)
        {
            try { string full = System.IO.Path.GetFullPath(r); if (Directory.Exists(full) && !found.Contains(full)) found.Add(full); } catch { }
        }
        return found;
    }

    // ---- monitors
    public static List<DisplayMonitor> Monitors()
    {
        if (TestMonitors != null) return TestMonitors;
        List<DisplayMonitor> list = new List<DisplayMonitor>();
        try
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, Status, Present FROM Win32_PnPEntity WHERE PNPClass='Monitor'"))
                foreach (ManagementObject mo in s.Get())
                {
                    string id = Convert.ToString(mo["PNPDeviceID"]);
                    object present = mo["Present"];
                    if (present is bool && !(bool)present) continue;
                    if (id == null || !id.StartsWith("DISPLAY\\", StringComparison.OrdinalIgnoreCase)) continue;
                    DisplayMonitor m = new DisplayMonitor(); m.InstanceId = id; m.Name = Convert.ToString(mo["Name"]); m.Status = Convert.ToString(mo["Status"]);
                    if (string.IsNullOrEmpty(m.Name)) m.Name = id;
                    list.Add(m);
                }
        }
        catch (Exception ex) { Log("monitor query failed: " + ex.Message); }
        return list;
    }

    // ---- raw EDID access (used by the CRU-style editor)
    // overrideOnly: the EDID_OVERRIDE the driver is using now; otherwise the EDID Windows stored for the monitor.
    public static byte[] ReadEdid(string instanceId, bool overrideOnly)
    {
        try
        {
            if (overrideOnly)
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(RegSub(instanceId)))
                {
                    if (k == null) return null;
                    List<byte> all = new List<byte>();
                    for (int n = 0; n < 16; n++) { byte[] blk = k.GetValue(n.ToString(CultureInfo.InvariantCulture)) as byte[]; if (blk == null || blk.Length != 128) break; all.AddRange(blk); }
                    return all.Count >= 128 ? all.ToArray() : null;
                }
            }
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId + @"\Device Parameters"))
            { byte[] b = k == null ? null : k.GetValue("EDID") as byte[]; return b != null && b.Length >= 128 ? b : null; }
        }
        catch (Exception ex) { Log("read EDID failed: " + ex.Message); return null; }
    }
    public static bool HasOverride(string instanceId) { try { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(RegSub(instanceId))) return k != null; } catch { return false; } }
    // Applies edited EDID bytes exactly like a profile file (backup first, driver restart, 20 s revert guard).
    public static bool ApplyBytes(DisplayMonitor m, string name, byte[] bytes, string mfg, int product)
    {
        DisplayProfile p = new DisplayProfile(); p.Name = name; p.Bytes = bytes; p.Length = bytes.Length; p.Blocks = bytes.Length / 128; p.Manufacturer = mfg; p.Product = product;
        return Apply(m, p);
    }
    // text of a .reg file that installs the same override on this monitor (for sharing or a manual import)
    public static string RegText(string instanceId, byte[] bytes)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_LOCAL_MACHINE\\" + RegSub(instanceId) + "]\r\n");
        for (int n = 0; n < bytes.Length / 128; n++)
        {
            sb.Append("\"" + n + "\"=hex:");
            for (int i = 0; i < 128; i++) { if (i > 0) sb.Append(','); sb.Append(bytes[n * 128 + i].ToString("x2")); }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    // ---- profile files
    static readonly Regex HexByte = new Regex(@"(?<![0-9a-f])(?:0x)?([0-9a-f]{2})(?![0-9a-f])", RegexOptions.IgnoreCase);
    static byte[] FromInf(string p)
    {
        string raw = File.ReadAllText(p);
        raw = Regex.Replace(raw, @"\\\s*\r?\n\s*", "");
        List<byte> list = new List<byte>();
        foreach (Match line in Regex.Matches(raw, @"^\s*HKR\s*,\s*EDID_OVERRIDE\s*,\s*\d+\s*,\s*(?:\d+|0x[0-9a-f]+)\s*,\s*([^\r\n;]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline))
            foreach (Match m in HexByte.Matches(line.Groups[1].Value)) list.Add(Convert.ToByte(m.Groups[1].Value, 16));
        if (list.Count == 0) throw new InvalidDataException("No HKR,EDID_OVERRIDE byte data found in this INF.");
        return list.ToArray();
    }
    static byte[] FromText(string p)
    {
        string raw = File.ReadAllText(p);
        StringBuilder sb = new StringBuilder();
        foreach (Match m in HexByte.Matches(raw)) sb.Append(m.Groups[1].Value);
        string hex = sb.ToString();
        if (hex.Length < 256)
        {
            Match run = Regex.Match(raw, @"(?<![0-9a-f])([0-9a-f]{256,})(?![0-9a-f])", RegexOptions.IgnoreCase);
            if (run.Success) hex = run.Groups[1].Value;
        }
        if (hex.Length < 256 || (hex.Length % 2) != 0) throw new InvalidDataException("TXT/CSV must contain a complete hexadecimal EDID byte sequence.");
        byte[] b = new byte[hex.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return b;
    }
    public static DisplayProfile ReadProfile(string p)
    {
        byte[] b;
        switch (System.IO.Path.GetExtension(p).ToLowerInvariant())
        {
            case ".bin": case ".dat": b = File.ReadAllBytes(p); break;
            case ".inf": b = FromInf(p); break;
            case ".txt": case ".csv": b = FromText(p); break;
            default: throw new InvalidDataException("Unsupported profile format.");
        }
        if (b.Length < 128 || (b.Length % 128) != 0) throw new InvalidDataException("EDID must contain complete 128-byte blocks.");
        byte[] header = new byte[] { 0, 255, 255, 255, 255, 255, 255, 0 };
        for (int i = 0; i < 8; i++) if (b[i] != header[i]) throw new InvalidDataException("Invalid EDID header.");
        int blocks = b[126] + 1;
        if (blocks != b.Length / 128) throw new InvalidDataException("Extension count expects " + blocks + " blocks; file contains " + (b.Length / 128) + ".");
        for (int n = 0; n < blocks; n++)
        {
            int sum = 0; for (int i = 0; i < 128; i++) sum = (sum + b[n * 128 + i]) % 256;
            if (sum != 0) throw new InvalidDataException("Block " + n + " checksum is invalid.");
        }
        DisplayProfile d = new DisplayProfile(); d.Path = p; d.Name = System.IO.Path.GetFileName(p); d.Bytes = b; d.Blocks = blocks; d.Length = b.Length;
        d.Manufacturer = new string(new char[] { (char)(64 + ((b[8] >> 2) & 31)), (char)(64 + (((b[8] & 3) << 3) | ((b[9] >> 5) & 7))), (char)(64 + (b[9] & 31)) });
        d.Product = BitConverter.ToUInt16(b, 10); d.Timings = TimingSummary(b);
        return d;
    }
    public static List<DisplayProfile> Profiles()
    {
        List<DisplayProfile> list = new List<DisplayProfile>(); List<string> seen = new List<string>();
        foreach (string folder in ProfileFolders())
        {
            string[] files; try { files = Directory.GetFiles(folder); } catch { continue; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".bin" && ext != ".dat" && ext != ".inf" && ext != ".txt" && ext != ".csv") continue;
                try
                {
                    string hash; using (SHA256 sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(f)));
                    if (seen.Contains(hash)) continue; seen.Add(hash);
                    list.Add(ReadProfile(f));
                }
                catch (Exception ex) { Log("Skipped " + System.IO.Path.GetFileName(f) + ": " + ex.Message); }
            }
        }
        return list;
    }
    static string Inv(string f, params object[] a) { return string.Format(CultureInfo.InvariantCulture, f, a); }
    static void AddDtd(List<string> o, byte[] d, int p, string source)
    {
        int clock = d[p] + d[p + 1] * 256; if (clock <= 0) return;
        int ha = d[p + 2] + (((d[p + 4] >> 4) & 15) * 256), hb = d[p + 3] + ((d[p + 4] & 15) * 256);
        int va = d[p + 5] + (((d[p + 7] >> 4) & 15) * 256), vb = d[p + 6] + ((d[p + 7] & 15) * 256);
        if (ha > 0 && va > 0 && (ha + hb) > 0 && (va + vb) > 0)
        {
            double hz = (clock * 10000.0) / ((double)(ha + hb) * (va + vb));
            o.Add(Inv("{0}: {1}x{2} @ {3:N3} Hz, total {4}x{5}, pixel clock {6:N2} MHz", source, ha, va, hz, ha + hb, va + vb, clock / 100.0));
        }
    }
    public static string[] TimingSummary(byte[] b)
    {
        List<string> o = new List<string>();
        for (int p = 54; p <= 108; p += 18) AddDtd(o, b, p, "Base EDID");
        for (int n = 1; n < b.Length / 128; n++)
        {
            int bs = n * 128, tag = b[bs];
            if (tag == 0x02)
            {
                o.Add(Inv("Extension block {0}: CTA-861", n));
                int start = b[bs + 2];
                if (start >= 4 && start <= 109) for (int p = start; p <= 109; p += 18) if ((p + 17) < 127) AddDtd(o, b, bs + p, "CTA DTD");
            }
            else if (tag == 0x70)
            {
                o.Add(Inv("Extension block {0}: DisplayID (revision 0x{1:X2})", n, b[bs + 1]));
                int end = Math.Min(127, 5 + b[bs + 2]), pos = 5;
                while ((pos + 2) < end)
                {
                    int type = b[bs + pos], len = b[bs + pos + 2];
                    if (len <= 0 || (pos + 3 + len) > end) break;
                    if (type == 0x03 || type == 0x22)
                    {
                        string typeName = type == 0x22 ? "Type VII" : "Type I"; int unit = type == 0x22 ? 1 : 10;
                        o.Add(Inv("  DisplayID {0} detailed timings: {1}", typeName, len / 20));
                        for (int d = 0; d + 19 < len; d += 20)
                        {
                            int q = bs + pos + 3 + d;
                            long clock = (long)unit * (1 + b[q] + b[q + 1] * 256 + b[q + 2] * 65536);
                            int ha = 1 + b[q + 4] + b[q + 5] * 256, hb = 1 + b[q + 6] + b[q + 7] * 256;
                            int hf = 1 + b[q + 8] + ((b[q + 9] & 127) * 256), hs = 1 + b[q + 10] + b[q + 11] * 256, hback = hb - hf - hs;
                            int va = 1 + b[q + 12] + b[q + 13] * 256, vb = 1 + b[q + 14] + b[q + 15] * 256;
                            int vf = 1 + b[q + 16] + ((b[q + 17] & 127) * 256), vs = 1 + b[q + 18] + b[q + 19] * 256, vback = vb - vf - vs;
                            if ((ha + hb) > 0 && (va + vb) > 0)
                            {
                                double hz = (clock * 1000.0) / ((double)(ha + hb) * (va + vb));
                                o.Add(Inv("  {0}x{1} @ {2:N3} Hz, total {3}x{4}, pixel clock {5:N3} MHz", ha, va, hz, ha + hb, va + vb, clock / 1000.0));
                                o.Add(Inv("    H front/sync/back: {0}/{1}/{2} px, V front/sync/back: {3}/{4}/{5} lines", hf, hs, hback, vf, vs, vback));
                            }
                        }
                    }
                    pos += 3 + len;
                }
            }
            else o.Add(Inv("Extension block {0}: tag 0x{1:X2}", n, tag));
        }
        if (o.Count == 0) o.Add("No detailed timing descriptors found in supported EDID blocks.");
        return o.ToArray();
    }
    public static string Mismatch(DisplayMonitor m, DisplayProfile p)
    {
        Match id = Regex.Match(m.InstanceId, @"^DISPLAY\\([A-Z0-9]{3})([A-Z0-9]{4})\\", RegexOptions.IgnoreCase);
        if (!id.Success) return "";
        string vendor = id.Groups[1].Value.ToUpperInvariant(); int product = Convert.ToInt32(id.Groups[2].Value, 16);
        if (vendor != p.Manufacturer || product != p.Product)
            return Inv("This profile identifies {0}/{1:X4}, but the selected monitor reports {2}/{3:X4}. Applying it may make the display unusable. Continue only if this profile is intended for that monitor.", p.Manufacturer, p.Product, vendor, product);
        return "";
    }

    // ---- registry + backups
    static string RegSub(string id) { return @"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters\EDID_OVERRIDE"; }
    static int Reg(string args)
    {
        using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("reg.exe", args) { UseShellExecute = false, CreateNoWindow = true }))
        { p.WaitForExit(20000); return p.ExitCode; }
    }
    static void WriteBackup(string path, DisplayBackup s)
    {
        Dictionary<string, object> d = new Dictionary<string, object>(); d["InstanceId"] = s.InstanceId; d["Backup"] = s.Backup; d["HadOverride"] = s.HadOverride; d["Profile"] = s.Profile;
        File.WriteAllText(path, new JavaScriptSerializer().Serialize(d), Encoding.UTF8);
    }
    static DisplayBackup ReadBackup(string path)
    {
        Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        DisplayBackup s = new DisplayBackup();
        object v; if (d.TryGetValue("InstanceId", out v)) s.InstanceId = Convert.ToString(v);
        if (d.TryGetValue("Backup", out v)) s.Backup = Convert.ToString(v);
        if (d.TryGetValue("HadOverride", out v) && v is bool) s.HadOverride = (bool)v;
        if (d.TryGetValue("Profile", out v)) s.Profile = Convert.ToString(v);
        return s;
    }
    static DisplayBackup SavePrevious(string id)
    {
        Directory.CreateDirectory(DataRoot);
        string safe = Regex.Replace(id, "[^A-Za-z0-9_-]", "_"), stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string file = System.IO.Path.Combine(DataRoot, safe + "-" + stamp + ".reg"), none = System.IO.Path.Combine(DataRoot, safe + "-" + stamp + ".none");
        DisplayBackup s = new DisplayBackup(); s.InstanceId = id;
        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(RegSub(id)))
        {
            if (k != null)
            {
                if (Reg("export \"HKLM\\" + RegSub(id) + "\" \"" + file + "\" /y") != 0 || !File.Exists(file)) throw new IOException("Could not back up the existing override; nothing was changed.");
                s.Backup = file; s.HadOverride = true;
            }
            else { File.WriteAllText(none, "No previous override.", Encoding.ASCII); s.Backup = none; s.HadOverride = false; }
        }
        WriteBackup(LastPath, s);
        return s;
    }
    static void RestoreBackup(DisplayBackup s)
    {
        try { Registry.LocalMachine.DeleteSubKeyTree(RegSub(s.InstanceId), false); } catch (Exception ex) { Log("remove override: " + ex.Message); }
        if (s.HadOverride && File.Exists(s.Backup))
            if (Reg("import \"" + s.Backup + "\"") != 0) throw new IOException("Registry backup import failed.");
        Log("Restored previous EDID override for " + s.InstanceId);
    }
    public static bool RestartMonitor(string id)
    {
        try
        {
            string pn = System.IO.Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            if (File.Exists(pn))
            {
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pn, "/restart-device \"" + id + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    p.StandardOutput.ReadToEnd(); p.WaitForExit(30000);
                    if (p.ExitCode == 0) { Log("PnP restarted " + id); return true; }
                    Log("PnP restart failed (exit " + p.ExitCode + ")");
                }
            }
            string ps = "Disable-PnpDevice -InstanceId '" + id.Replace("'", "''") + "' -Confirm:$false -ErrorAction Stop; Start-Sleep -Milliseconds 700; Enable-PnpDevice -InstanceId '" + id.Replace("'", "''") + "' -Confirm:$false -ErrorAction Stop";
            using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"") { UseShellExecute = false, CreateNoWindow = true }))
            { p.WaitForExit(40000); if (p.ExitCode == 0) { Log("PowerShell PnP restarted " + id); return true; } }
        }
        catch (Exception ex) { Log("restart failed: " + ex.Message); }
        return false;
    }

    // The EDID override is only picked up by the graphics driver when it loads: restarting the monitor device alone leaves the
    // driver with the old mode list (a screen with no resolution at all). CRU's own restart64.exe does exactly this restart.
    static string FindRestart64()
    {
        List<string> roots = new List<string>();
        roots.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"PUPPYOS\Tools\cru"));
        roots.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"CuteOS\Tools\cru"));
        foreach (string r in roots)
            try { if (Directory.Exists(r)) { string[] f = Directory.GetFiles(r, "restart64.exe", SearchOption.AllDirectories); if (f.Length > 0) return f[0]; } } catch { }
        return null;
    }
    static List<string> DisplayAdapters()
    {
        List<string> ids = new List<string>();
        try
        {
            using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_VideoController"))
                foreach (System.Management.ManagementBaseObject o in q.Get())
                {
                    string id = Convert.ToString(o["PNPDeviceID"]);
                    if (id.Length > 0 && id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase) && !ids.Contains(id)) ids.Add(id);   // real adapters only, not remote or virtual ones
                }
        }
        catch (Exception ex) { Log("adapter list failed: " + ex.Message); }
        return ids;
    }
    public static bool RestartGraphics()
    {
        try
        {
            string cru = FindRestart64();
            if (cru != null)
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cru) { UseShellExecute = false, CreateNoWindow = true }))
                { p.WaitForExit(60000); Log("graphics driver restarted with CRU restart64 (exit " + p.ExitCode + ")"); Thread.Sleep(2500); return true; }
            string pn = System.IO.Path.Combine(Environment.SystemDirectory, "pnputil.exe"); bool any = false;
            if (File.Exists(pn))
                foreach (string id in DisplayAdapters())
                    using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pn, "/restart-device \"" + id + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                    {
                        p.StandardOutput.ReadToEnd(); p.WaitForExit(60000);
                        Log("graphics adapter restart " + id + " exit " + p.ExitCode); if (p.ExitCode == 0) any = true;
                    }
            if (any) Thread.Sleep(2500);
            return any;
        }
        catch (Exception ex) { Log("graphics restart failed: " + ex.Message); return false; }
    }
    // makes Windows and the graphics driver read the monitor's EDID again
    static bool Reload(string monitorId)
    {
        bool ok = RestartGraphics();
        if (!ok) ok = RestartMonitor(monitorId);
        return ok;
    }

    // ---- apply / confirm / undo
    // Backstop: if nobody confirms (page closed, window hidden, black screen), the change still reverts by itself.
    static System.Threading.Timer guard;
    public static void ArmGuard(int seconds)
    {
        DisarmGuard();
        guard = new System.Threading.Timer(delegate
        {
            try { if (HasPending) { Log("no confirmation - reverting automatically"); Undo(); } } catch (Exception ex) { Log("auto revert failed: " + ex.Message); }
        }, null, (seconds + 2) * 1000, Timeout.Infinite);
    }
    public static void DisarmGuard() { if (guard != null) { guard.Dispose(); guard = null; } }
    public static bool HasPending { get { return File.Exists(PendingPath); } }
    public static bool HasBackup { get { return File.Exists(PendingPath) || File.Exists(LastPath); } }
    // Writes the profile and restarts the monitor. Returns false when Windows could not restart the monitor itself.
    public static bool Apply(DisplayMonitor m, DisplayProfile p)
    {
        DisplayBackup s = SavePrevious(m.InstanceId); s.Profile = p.Name; WriteBackup(PendingPath, s);
        try
        {
            try { Registry.LocalMachine.DeleteSubKeyTree(RegSub(m.InstanceId), false); } catch { }
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(RegSub(m.InstanceId)))
                for (int n = 0; n < p.Blocks; n++)
                {
                    byte[] blk = new byte[128]; Array.Copy(p.Bytes, n * 128, blk, 0, 128);
                    k.SetValue(n.ToString(CultureInfo.InvariantCulture), blk, RegistryValueKind.Binary);
                }
            Log("Applied " + p.Name + " (" + p.Blocks + " blocks) to " + m.InstanceId);
            ArmGuard(90);   // long enough for the graphics driver to restart; shortened to the confirmation time right after
            bool ok = Reload(m.InstanceId);
            ArmGuard(20);
            return ok;
        }
        catch
        {
            try { RestoreBackup(s); } catch (Exception ex) { Log("Emergency restore failed: " + ex.Message); }
            Clear(); throw;
        }
    }
    // Deletes the override so the monitor reports its own EDID again (backed up first, same revert guard as Apply).
    public static bool RemoveOverride(DisplayMonitor m)
    {
        DisplayBackup s = SavePrevious(m.InstanceId); s.Profile = "Remove override"; WriteBackup(PendingPath, s);
        try
        {
            try { Registry.LocalMachine.DeleteSubKeyTree(RegSub(m.InstanceId), false); } catch { }
            Log("Removed the EDID override of " + m.InstanceId);
            ArmGuard(90);
            bool ok = Reload(m.InstanceId);
            ArmGuard(20);
            return ok;
        }
        catch
        {
            try { RestoreBackup(s); } catch (Exception ex) { Log("Emergency restore failed: " + ex.Message); }
            Clear(); throw;
        }
    }
    static void Clear() { try { File.Delete(PendingPath); } catch { } try { File.Delete(LastPath); } catch { } }
    public static void Keep() { DisarmGuard(); try { File.Delete(PendingPath); } catch { } Log("User kept the change"); }
    // Puts the previous override back (pending change first, otherwise the last backup). Returns false when there was nothing saved.
    public static bool Undo()
    {
        DisarmGuard();
        string path = File.Exists(PendingPath) ? PendingPath : (File.Exists(LastPath) ? LastPath : null);
        if (path == null) return false;
        DisplayBackup s = ReadBackup(path);
        RestoreBackup(s); Reload(s.InstanceId); Clear();
        return true;
    }
    public static string PendingProfile() { try { return File.Exists(PendingPath) ? ReadBackup(PendingPath).Profile : ""; } catch { return ""; } }

    // ---- CI / self check: returns a list of problems (empty = fine)
    public static List<string> SelfCheck()
    {
        List<string> bad = new List<string>(); List<DisplayProfile> valid = Profiles();
        if (valid.Count < 4) { bad.Add("Expected the four bundled XG270 profiles; found " + valid.Count + "."); return bad; }
        foreach (DisplayProfile p in valid) if (p.Manufacturer != "VSC" || p.Product != 0xF638) bad.Add("Unexpected monitor identity in " + p.Name + ": " + p.Manufacturer + "/" + p.Product.ToString("X4") + ".");
        DisplayProfile hy = null; foreach (DisplayProfile p in valid) if (p.Name.ToLowerInvariant().IndexOf("hyyote") >= 0) { hy = p; break; }
        if (hy == null) { bad.Add("The Hyyote DisplayID profile was not discovered."); return bad; }
        string all = string.Join("\n", hy.Timings);
        if (!Regex.IsMatch(all, @"1920x1080 @ 240\.000 Hz")) bad.Add("The Hyyote profile did not decode to 1920x1080 at exactly 240.000 Hz.");
        if (all.IndexOf("DisplayID Type VII", StringComparison.Ordinal) < 0) bad.Add("The Hyyote DisplayID Type VII extension was not decoded.");
        DisplayMonitor same = new DisplayMonitor(); same.InstanceId = @"DISPLAY\VSCF638\00000000";
        DisplayMonitor other = new DisplayMonitor(); other.InstanceId = @"DISPLAY\DEL1234\00000000";
        if (Mismatch(same, hy).Length > 0) bad.Add("Monitor identity matching rejected the matching XG270 profile.");
        if (Mismatch(other, hy).Length == 0) bad.Add("Monitor identity matching failed to flag a different monitor.");
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CuteDisplayManager-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string[] hex = new string[hy.Bytes.Length]; for (int i = 0; i < hex.Length; i++) hex[i] = hy.Bytes[i].ToString("X2");
            string txt = System.IO.Path.Combine(dir, "profile.txt"), csv = System.IO.Path.Combine(dir, "profile.csv"), inf = System.IO.Path.Combine(dir, "profile.inf"), dat = System.IO.Path.Combine(dir, "profile.dat");
            File.WriteAllText(txt, string.Join(" ", hex)); File.WriteAllText(csv, string.Join(",", hex)); File.WriteAllBytes(dat, hy.Bytes);
            int half = hex.Length / 2;
            string first = string.Join(",", hex, 0, half), second = string.Join(",", hex, half, hex.Length - half);
            File.WriteAllText(inf, "[Version]" + Environment.NewLine + "[Device]" + Environment.NewLine + "HKR,EDID_OVERRIDE,0,0x00000001," + first + ",\\" + Environment.NewLine + "  " + second);
            foreach (string t in new string[] { txt, csv, inf, dat })
            {
                DisplayProfile parsed = ReadProfile(t); bool same2 = parsed.Length == hy.Length;
                if (same2) for (int i = 0; i < hy.Length; i++) if (parsed.Bytes[i] != hy.Bytes[i]) { same2 = false; break; }
                if (!same2) bad.Add("Profile parser did not preserve the bytes for " + System.IO.Path.GetExtension(t) + ".");
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return bad;
    }
}

// ---- a vertical list of choices drawn as cards (used where a drop-down would look foreign)
class ChoiceList : Control
{
    public List<string[]> Items = new List<string[]>();   // { title, subtitle }
    int sel = -1, hot = -1;
    public event EventHandler SelectedChanged;
    public ChoiceList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Cursor = Cursors.Hand;
    }
    public int Selected { get { return sel; } set { if (value == sel) return; sel = value; Invalidate(); if (SelectedChanged != null) SelectedChanged(this, EventArgs.Empty); } }
    public static int RowHeight { get { return Shell.S(54); } }
    int RowAt(Point p) { int i = p.Y / (RowHeight + Shell.S(6)); return i >= 0 && i < Items.Count ? i : -1; }
    protected override void OnMouseMove(MouseEventArgs e) { int i = RowAt(e.Location); if (i != hot) { hot = i; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseUp(MouseEventArgs e) { int i = e.Button == MouseButtons.Left ? RowAt(e.Location) : -1; if (i >= 0) Selected = i; base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; float k = Shell.K;
        if (Items.Count == 0) { using (Font f = Ui.Reg(9f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString("Nothing found.", f, b, 4 * k, 6 * k); return; }
        int rh = RowHeight, gap = Shell.S(6);
        for (int i = 0; i < Items.Count; i++)
        {
            RectangleF r = new RectangleF(0.5f, i * (rh + gap) + 0.5f, Width - 1.5f, rh - 1f);
            bool on = i == sel, h = i == hot;
            using (GraphicsPath p = Theme.Round(r, 10 * k))
            {
                using (SolidBrush b = new SolidBrush(on ? Theme.PanelHi : (h ? Color.FromArgb(38, 35, 44) : Theme.Panel))) g.FillPath(b, p);
                using (Pen pen = new Pen(on ? Theme.Accent2 : (h ? Color.FromArgb(150, Theme.Accent) : Theme.Line), on ? 1.3f : 1f)) g.DrawPath(pen, p);
            }
            // radio dot
            float cx = r.X + 20 * k, cy = r.Y + r.Height / 2f;
            using (Pen pen = new Pen(on ? Theme.Accent2 : Theme.Muted, 1.5f * k)) g.DrawEllipse(pen, cx - 6 * k, cy - 6 * k, 12 * k, 12 * k);
            if (on) using (SolidBrush b = new SolidBrush(Theme.Accent2)) g.FillEllipse(b, cx - 3 * k, cy - 3 * k, 6 * k, 6 * k);
            StringFormat sf = new StringFormat(); sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap;
            using (Font f = Ui.Semi(9.5f)) using (SolidBrush b = new SolidBrush(Theme.Text)) g.DrawString(Items[i][0], f, b, new RectangleF(r.X + 40 * k, r.Y + 8 * k, r.Width - 52 * k, 20 * k), sf);
            using (Font f = Ui.Reg(8f)) using (SolidBrush b = new SolidBrush(Theme.Muted)) g.DrawString(Items[i][1], f, b, new RectangleF(r.X + 40 * k, r.Y + 29 * k, r.Width - 52 * k, 18 * k), sf);
        }
    }
}

// ---- the page
class DisplayPage : FlowPage
{
    readonly Hud hud; readonly TrayApp app;
    List<DisplayMonitor> monitors = new List<DisplayMonitor>(); List<DisplayProfile> profiles = new List<DisplayProfile>();
    ChoiceList lbMon, lbProf; TextBox details; Label status, confirmText;
    VButton bApply, bYes, bNo;
    FlowCard confirm;
    int mode;   // 0 idle, 1 asking, 2 counting down, 3 unconfirmed change found, 4 working
    int left; System.Windows.Forms.Timer clock;
    SynchronizationContext ui = SynchronizationContext.Current;

    public DisplayPage(Hud h, TrayApp a)
    {
        hud = h; app = a;
        monitors = DisplayCore.Monitors(); profiles = DisplayCore.Profiles();
        confirm = Card("CONFIRM"); confirm.SetShown(false);
        confirmText = new Label(); confirmText.Font = Ui.Reg(9.25f); confirmText.ForeColor = Theme.Text; confirmText.BackColor = Color.Transparent; confirmText.AutoSize = false;
        bYes = Shell.Button("Apply", true, delegate { Yes(); }); bNo = Shell.Button("Cancel", false, delegate { No(); });
        confirm.Add(64, confirmText).Add(40, bYes, bNo);

        lbMon = new ChoiceList(); foreach (DisplayMonitor m in monitors) lbMon.Items.Add(new string[] { m.Name, m.InstanceId });
        lbProf = new ChoiceList(); foreach (DisplayProfile p in profiles) lbProf.Items.Add(new string[] { p.Name, p.Blocks + " block(s), " + p.Length + " bytes  ·  " + p.Manufacturer + "/" + p.Product.ToString("X4") });
        int mh = Math.Max(1, Math.Min(4, monitors.Count)) * 60 - 6, ph = Math.Max(1, Math.Min(5, profiles.Count)) * 60 - 6;
        Card("MONITOR").Add(mh, lbMon);
        Card("PROFILE").Add(ph, lbProf);
        details = new TextBox(); details.Multiline = true; details.ReadOnly = true; details.ScrollBars = ScrollBars.Vertical; details.BorderStyle = BorderStyle.None;
        details.BackColor = Theme.Panel; details.ForeColor = Theme.Text; details.Font = new Font("Consolas", 9f);
        details.HandleCreated += delegate { Ui.DarkScroll(details); };
        Card("PROFILE DETAILS").Add(150, details);
        bApply = Shell.Button("Apply profile", true, delegate { Ask(); });
        VButton bUndo = Shell.Button("Restore backup", false, delegate { UndoClick(); });
        VButton bFolder = Shell.Button("Open profile folder", false, delegate { OpenFolder(); });
        VButton bRefresh = Shell.Button("Refresh", false, delegate { hud.Reload("display"); });
        Card("").Add(40, bApply, bUndo, bFolder, bRefresh);
        status = new Label(); status.Font = Ui.Reg(8.75f); status.ForeColor = Theme.Muted; status.BackColor = Color.Transparent; status.AutoSize = false;
        Card("").Add(30, status);

        lbProf.SelectedChanged += delegate { ShowDetails(); };
        if (monitors.Count > 0) lbMon.Selected = 0;
        if (profiles.Count > 0) lbProf.Selected = 0; else details.Text = "No valid profiles found. Searched:" + Environment.NewLine + string.Join(Environment.NewLine, DisplayCore.ProfileFolders().ToArray());
        status.Text = monitors.Count + " monitor(s), " + profiles.Count + " valid profile(s). Apply restarts the monitor; it reverts by itself after 20 seconds unless you keep it.";
        if (DisplayCore.HasPending) { mode = 3; ShowConfirm("An unconfirmed display change" + (DisplayCore.PendingProfile().Length > 0 ? " (" + DisplayCore.PendingProfile() + ")" : "") + " is still pending. Restore the previous monitor configuration now?", "Restore now", "Keep it"); }
    }
    void ShowDetails()
    {
        int i = lbProf.Selected; if (i < 0 || i >= profiles.Count) return; DisplayProfile p = profiles[i];
        List<string> lines = new List<string>(); lines.Add("File: " + p.Path); lines.Add("Blocks: " + p.Blocks + " including CTA / DisplayID extensions");
        lines.Add("Identity: " + p.Manufacturer + "/" + p.Product.ToString("X4")); lines.AddRange(p.Timings);
        details.Text = string.Join(Environment.NewLine, lines.ToArray());
    }
    void ShowConfirm(string text, string yes, string no)
    {
        confirmText.Text = text; bYes.Text = yes; bNo.Text = no; bYes.Visible = yes.Length > 0; bNo.Visible = no.Length > 0; confirm.SetShown(true); Relayout();
        bYes.Invalidate(); bNo.Invalidate();
    }
    void HideConfirm() { confirm.SetShown(false); mode = 0; Relayout(); }
    bool GameRunning() { return app != null && app.ActiveGame.Length > 0; }

    void Ask()
    {
        if (mode == 4) return;
        if (GameRunning()) { status.Text = "Close the game first - restarting the graphics driver would crash it."; return; }
        if (lbMon.Selected < 0 || lbMon.Selected >= monitors.Count) { status.Text = "Connect or enable a monitor first."; return; }
        if (lbProf.Selected < 0 || lbProf.Selected >= profiles.Count) { status.Text = "Place profiles in CuteOS Manual\\CRU first, then press Refresh."; return; }
        DisplayMonitor m = monitors[lbMon.Selected]; DisplayProfile p = profiles[lbProf.Selected];
        string warn = DisplayCore.Mismatch(m, p);
        mode = 1;
        ShowConfirm("Apply " + p.Name + " to " + m.Name + "? Your current override is backed up first. If the picture is wrong, it reverts after 20 seconds." + (warn.Length > 0 ? "\n\n" + warn : ""), warn.Length > 0 ? "Apply anyway" : "Apply", "Cancel");
    }
    void No()
    {
        if (mode == 2) { Revert(); return; }
        if (mode == 3) { DisplayCore.Keep(); status.Text = "Kept the current monitor configuration."; HideConfirm(); return; }
        HideConfirm();
    }
    void Yes()
    {
        if (mode == 1) { Run(); return; }
        if (mode == 2) { StopClock(); DisplayCore.Keep(); status.Text = "Kept. The display change is permanent until you restore the backup."; HideConfirm(); return; }
        if (mode == 3) { Revert(); return; }
    }
    void Run()
    {
        DisplayMonitor m = monitors[lbMon.Selected]; DisplayProfile p = profiles[lbProf.Selected];
        mode = 4; status.Text = "Applying " + p.Name + " - the graphics driver restarts, the screen goes dark for a few seconds..."; confirm.SetShown(false); Relayout(); bApply.Enabled = false;
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool restarted = false; string err = "";
            try { restarted = DisplayCore.Apply(m, p); } catch (Exception ex) { err = ex.Message; DisplayCore.Log("apply failed: " + ex.Message); }
            Post(delegate
            {
                bApply.Enabled = true;
                if (err.Length > 0) { mode = 0; status.Text = "Display Manager error: " + err; return; }
                if (!restarted) { mode = 0; status.Text = "The override was written, but Windows could not restart the graphics driver or this monitor. Reboot to apply it; the backup is kept (Restore backup)."; return; }
                hud.ShowTool("display");   // make sure the prompt is on screen
                mode = 2; left = 20; ShowConfirm(CountText(p.Name), "Keep changes", "Revert now"); StartClock(p.Name);
            });
        });
    }
    string CountText(string name) { return "Applied " + name + ". If the picture is correct, keep the changes. Otherwise they revert automatically.\n\nAutomatic rollback in " + left + " seconds."; }
    void StartClock(string name)
    {
        StopClock(); clock = new System.Windows.Forms.Timer(); clock.Interval = 1000;
        clock.Tick += delegate
        {
            left--;
            if (left <= 0) { Revert(); return; }
            confirmText.Text = CountText(name); confirmText.Invalidate();
        };
        clock.Start();
    }
    void StopClock() { if (clock != null) { clock.Stop(); clock.Dispose(); clock = null; } }
    void Revert()
    {
        StopClock(); mode = 4; status.Text = "Restoring the previous monitor configuration..."; confirm.SetShown(false); Relayout();
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool ok = false; try { ok = DisplayCore.Undo(); } catch (Exception ex) { DisplayCore.Log("revert failed: " + ex.Message); }
            Post(delegate { mode = 0; status.Text = ok ? "Reverted: the previous monitor configuration is back." : "Nothing to restore, or the restore failed - see display-manager.log."; });
        });
    }
    void UndoClick()
    {
        if (mode == 4) return;
        if (GameRunning()) { status.Text = "Close the game first - restarting the graphics driver would crash it."; return; }
        if (!DisplayCore.HasBackup) { status.Text = "No saved display backup is available."; return; }
        Revert();
    }
    void OpenFolder()
    {
        try
        {
            List<string> f = DisplayCore.ProfileFolders(); string dir;
            if (f.Count > 0) dir = f[0]; else { dir = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? "", @"Desktop\CuteOS Manual\CRU"); Directory.CreateDirectory(dir); }
            System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
        }
        catch (Exception ex) { status.Text = "Could not open the folder: " + ex.Message; }
    }
    void Post(Action a) { if (IsDisposed) return; if (IsHandleCreated) BeginInvoke(a); else if (ui != null) ui.Post(delegate { a(); }, null); }
    protected override void Dispose(bool disposing) { if (disposing) StopClock(); base.Dispose(disposing); }
}
