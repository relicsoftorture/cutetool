// CI: optimization list, conflicts, driver-offered values, apply / default / restore, old settings files, device map.
// Built with every PUPPYTOOL\*.cs: csc /main:InventoryTest
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Win32;

static class InventoryTest
{
    static int fail; static void Ok(bool c, string w) { Console.WriteLine((c ? "ok   " : "FAIL ") + w); if (!c) fail++; }
    static bool Has(List<OptConflict> l, string part) { foreach (OptConflict c in l) if (c.Title.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true; return false; }
    static int Main(string[] a)
    {
        try
        {
            string json = File.ReadAllText(a.Length > 0 ? a[0] : @"PUPPYTOOL\optimizations.json"); List<OptItem> all = Inventory.Parse(json); Ok(all.Count >= 45, all.Count + " settings in the list"); HashSet<string> ids = new HashSet<string>(), values = new HashSet<string>(); string bad = "";
            string[] levels = { "Documented", "Experimentally verified", "Driver-version dependent", "Unsupported", "Obsolete", "Unknown" };
            foreach (OptItem o in all) { if (!ids.Add(o.Id)) bad += " duplicate " + o.Id; if (Array.IndexOf(levels, o.Level) < 0) bad += " level " + o.Id; foreach (string s in new string[] { o.Name, o.Evidence, o.Effect, o.Mechanism, o.Advice, o.Risk, o.Restart, o.Hardware, o.Builds, o.Verify, o.Rollback }) if (s.Length == 0) bad += " empty field in " + o.Id; if (o.Regs.Count == 0) bad += " no values " + o.Id; foreach (OptReg r in o.Regs) if (!values.Add(r.Hive + r.Path + "|" + r.Name)) bad += " value listed twice " + r.Name; if ((o.Level == "Unsupported" || o.Level == "Obsolete") && o.Effect.IndexOf("None") < 0) bad += " promises an effect: " + o.Id; }
            Ok(bad.Length == 0, "every entry is complete, unique and claims nothing it can't" + bad);
            foreach (OptItem item in all) if (item.Id.StartsWith("gpu.nova-") && !item.Experiment) Ok(Inventory.AsTweak(item).Regs.Count == 0, "reference-only flag cannot be written: " + item.Id);

            Dictionary<string, string> reg = new Dictionary<string, string>(); Inventory.Reader rd = delegate(string hive_, string p_, string n) { string v; return reg.TryGetValue(n, out v) ? v : ""; }; Config cfg = new Config(); cfg.ThreadBoost = true; cfg.BoostMode = SchedMode.Adaptive; Dictionary<string, int> pins = new Dictionary<string, int>();
            Ok(Inventory.Conflicts(rd, cfg, pins, "").Count == 0, "a plain Windows has no conflicts"); reg["HwSchMode"] = "2"; reg["EnablePreemption"] = "0"; reg["TdrDelay"] = "8"; reg["ReservedCpuSets"] = "0100000000000000"; reg["PowerThrottlingOff"] = "1"; reg["OverlayTestMode"] = "5"; reg["DirectXUserGlobalSettings"] = "SwapEffectUpgradeEnable=1;"; pins["0:0"] = 3;
            List<OptConflict> c = Inventory.Conflicts(rd, cfg, pins, "Test NIC"); foreach (string s in new string[] { "preemption is off", "Core 0", "Power throttling", "Overlays", "3 devices", "without queues", "8 seconds" }) Ok(Has(c, s), "conflict found: " + s); cfg.BoostMode = SchedMode.Native; Ok(!Has(Inventory.Conflicts(rd, cfg, pins, ""), "Power throttling"), "no ThreadBoost conflict when ThreadBoost is not used"); reg["ReservedCpuSets"] = "0000"; cfg.BoostMode = SchedMode.Adaptive; Ok(!Has(Inventory.Conflicts(rd, cfg, pins, ""), "Core 0"), "an empty reservation is not a reservation");

            NicCap q = new NicCap(); q.Min = "32"; q.Max = "4096"; q.Step = 8; q.Type = "int"; Ok(q.Fit("9000") == "4096" && q.Fit("101") == "96" && q.Fit("x") == null, "adapter value: limits and steps"); q = new NicCap(); q.Values["0"] = "Off"; q.Values["3"] = "On"; Ok(q.Fit("1") == null && q.Fit("3") == "3" && q.Word("3") == "On", "adapter value: only what the driver lists");
            string t = Path.GetTempFileName(); using (FileStream f = File.OpenWrite(t)) { byte[] pad = new byte[(4 << 20) - 5]; f.Write(pad, 0, pad.Length); byte[] x = Encoding.Unicode.GetBytes("AcrossTheEdge"); f.Write(x, 0, x.Length); x = Encoding.ASCII.GetBytes("PlainName"); f.Write(x, 0, x.Length); } Dictionary<string, bool> nm = Inventory.NamesIn(t, new string[] { "AcrossTheEdge", "PlainName", "NotThere" }); Ok(nm["AcrossTheEdge"] && nm["PlainName"] && !nm["NotThere"], "name search, also across a block border"); File.Delete(t);
            if (a.Length > 1 && a[1] == "--pure") return End();

            // real registry, in a key of its own
            const string K = @"Software\CuteOSOptTest"; Registry.CurrentUser.DeleteSubKeyTree(K, false); OptItem oi = new OptItem(); oi.Id = "ci"; oi.Name = "ci"; oi.SetBy = "playbook"; oi.Experiment = true; OptReg r1 = new OptReg(); r1.Hive = "HKCU"; r1.Path = K; r1.Name = "A"; r1.Cute = "1"; oi.Regs.Add(r1); OptReg r2 = new OptReg(); r2.Hive = "HKCU"; r2.Path = K; r2.Name = "B"; r2.Cute = "2"; r2.Default = "20"; oi.Regs.Add(r2);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(K)) k.SetValue("B", 7); List<Tweak> none = new List<Tweak>(), one = new List<Tweak>(); one.Add(Inventory.AsTweak(oi)); Ok(Inventory.Current(oi) == "Mixed" || Inventory.Current(oi) == "Other value", "before: " + Inventory.CurrentText(oi)); TweakEngine.Apply(one, none); Ok(Inventory.Current(oi) == "CuteOS value", "CuteOS value applied and read back"); List<TwLogEntry> h = TweakEngine.ReadLog(); Ok(Inventory.OriginalText(oi, h).Contains("B = 7") && Inventory.OriginalText(oi, h).Contains("A = not set"), "original recorded: " + Inventory.OriginalText(oi, h));
            string b = Inventory.LastBatch(oi, h); Ok(b.Length > 0, "restore is offered"); TweakEngine.Undo(b); Ok(Inventory.CurrentText(oi) == "A = not set; B = 7", "restore brings back exactly what was there: " + Inventory.CurrentText(oi)); Ok(Inventory.LastBatch(oi, TweakEngine.ReadLog()).Length == 0, "nothing left to restore"); Registry.CurrentUser.DeleteSubKeyTree(K, false);

            // The profile is applied in a temporary HKCU key, never the real MMCSS or network keys.
            const string MK = @"Software\CuteOSMmcssOptTest";
            Registry.CurrentUser.DeleteSubKeyTree(MK, false);
            OptItem global = all.Find(delegate(OptItem o) { return o.Id == "cpu.mmcss"; });
            Ok(global != null && global.Regs.Count == 9, "MMCSS profile contains nine global DWORDs");
            OptItem mf = new OptItem { Id = "ci-mmcss", Name = "MMCSS fixture", SetBy = "playbook", Experiment = true };
            foreach (OptReg rr in global.Regs) mf.Regs.Add(new OptReg { Hive = "HKCU", Path = MK, Name = rr.Name, Kind = rr.Kind, Cute = rr.Cute, Default = rr.Default });
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(MK)) { k.SetValue("SystemResponsiveness", 10); k.SetValue("NetworkThrottlingIndex", 10); k.SetValue("NoLazyMode", 1); }
                List<Tweak> mt = new List<Tweak> { Inventory.AsTweak(mf) };
                TweakEngine.Apply(mt, new List<Tweak>());
                Ok(Inventory.Current(mf) == "CuteOS value", "all MMCSS values read back");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(MK)) Ok(k.GetValueKind("LazyModeTimeout") == RegistryValueKind.DWord && (int)k.GetValue("LazyModeTimeout") == -1, "full DWORD 0xFFFFFFFF");
                TwChange dword = new TwChange { R = new TwReg { Hive = "HKLM", Path = MK, Name = "LazyModeTimeout" }, NewKind = "dword", NewData = "-1" };
                Ok(TweakEngine.RegLine(dword).Contains("/d 0xFFFFFFFF "), "elevated reg.exe uses the unsigned DWORD bit pattern");
                string batch = Inventory.LastBatch(mf, TweakEngine.ReadLog()); Ok(batch.Length > 0, "MMCSS rollback exists"); TweakEngine.Undo(batch);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(MK)) Ok(k.ValueCount == 3 && (int)k.GetValue("SystemResponsiveness") == 10 && (int)k.GetValue("NoLazyMode") == 1 && (int)k.GetValue("NetworkThrottlingIndex") == 10, "exact observed baseline restored, including missing values");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(MK, false); }


            // Bulk interrupt priority: isolated registry fixture, never changes live device priorities.
            const string BR=@"Software\CuteOSBulkPriorityTest";
            const string EN=BR+@"\Enum", BK=BR+@"\Backup", IP=@"\Device Parameters\Interrupt Management", AP=IP+@"\Affinity Policy";
            Registry.CurrentUser.DeleteSubKeyTree(BR,false);
            try{
                string prefix=EN+@"\PCI\MOCK\";
                using(RegistryKey k=Registry.CurrentUser.CreateSubKey(prefix+"normal"+AP)){k.SetValue("DevicePriority",2,RegistryValueKind.DWord);k.SetValue("DevicePolicy",4,RegistryValueKind.DWord);}
                using(RegistryKey k=Registry.CurrentUser.CreateSubKey(prefix+"missing"+IP)){}
                using(RegistryKey k=Registry.CurrentUser.CreateSubKey(prefix+"already"+AP))k.SetValue("DevicePriority",3,RegistryValueKind.DWord);
                using(RegistryKey k=Registry.CurrentUser.CreateSubKey(prefix+"stale"+AP))k.SetValue("DevicePriority",1,RegistryValueKind.DWord);
                using(RegistryKey k=Registry.CurrentUser.CreateSubKey(prefix+"unsupported")){}
                using(RegistryKey k=Registry.CurrentUser.CreateSubKey(prefix+"malformed"+AP))k.SetValue("DevicePriority","driver value",RegistryValueKind.String);
                Func<string,bool> active=delegate(string id){return !id.EndsWith("\\stale",StringComparison.OrdinalIgnoreCase);};
                SystemTools.BulkPriorityResult bp=SystemTools.ApplyHighInterruptPriority(Registry.CurrentUser,EN,BK,active);
                Ok(bp.Changed==2&&bp.Unchanged==1&&bp.Skipped==3&&bp.Failed==0,"bulk priority applies only to present devices with policy");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"normal"+AP))Ok((int)k.GetValue("DevicePriority")==3&&(int)k.GetValue("DevicePolicy")==4,"bulk writes High and leaves affinity untouched");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"missing"+AP))Ok((int)k.GetValue("DevicePriority")==3,"bulk creates priority policy when interrupt key already exists");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"unsupported"+IP))Ok(k==null,"no interrupt key fabricated");
                bp=SystemTools.ApplyHighInterruptPriority(Registry.CurrentUser,EN,BK,active);
                Ok(bp.Changed==0&&bp.Unchanged==3&&bp.Failed==0,"bulk apply is idempotent");
                bp=SystemTools.RestoreHighInterruptPriority(Registry.CurrentUser,EN,BK);
                Ok(bp.Changed==2&&bp.Failed==0,"bulk priority restore reads back both originals");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"normal"+AP))Ok((int)k.GetValue("DevicePriority")==2&&(int)k.GetValue("DevicePolicy")==4,"original priority and affinity preserved");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"missing"+AP))Ok(k==null,"created empty affinity key removed on restore");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"already"+AP))Ok((int)k.GetValue("DevicePriority")==3,"already-high device untouched");
                using(RegistryKey k=Registry.CurrentUser.OpenSubKey(prefix+"stale"+AP))Ok((int)k.GetValue("DevicePriority")==1,"stale device untouched");
                bp=SystemTools.RestoreHighInterruptPriority(Registry.CurrentUser,EN,BK);Ok(bp.Changed==0&&bp.Failed==0,"restore is idempotent");
            }finally{Registry.CurrentUser.DeleteSubKeyTree(BR,false);}

            // a settings file from 3.47: an existing core-0 reservation stays, nothing risky turns on
            string cf = Path.Combine(Config.Root, "puppytool.json"), save = File.Exists(cf) ? File.ReadAllText(cf) : null; Directory.CreateDirectory(Config.Root); File.WriteAllText(cf, "{\"mode\":\"Auto\",\"threadBoost\":true,\"core0Owned\":true}"); Config old = Config.Load(); Ok(old.ThreadBoost && old.BoostMode == SchedMode.Adaptive && old.ReserveCore0 && !old.BoostAntiCheat, "3.47 settings: reservation kept, anti-cheat choice off"); File.WriteAllText(cf, "{\"mode\":\"Auto\",\"boostMode\":99,\"threadBoost\":true}"); old = Config.Load(); Ok(old.BoostMode <= 3 && !old.ReserveCore0, "a wrong mode number is limited"); if (save != null) File.WriteAllText(cf, save); else File.Delete(cf);

            OptItem kernel = Inventory.Find("cpu.timer-global") ?? all.Find(delegate(OptItem o) { return o.Id == "cpu.timer-global"; }); string cft = Inventory.CheckFile(kernel); Console.WriteLine("     " + cft); Ok(cft.Contains("contains GlobalTimerResolutionRequests"), "name found in this Windows' kernel"); foreach (OptItem o in all) if (o.File.Length > 0 && Inventory.FileFor(o.File).Length > 0) Console.WriteLine("     " + o.Id + ": " + Inventory.CheckFile(o).Split(new string[] { ". A name" }, StringSplitOptions.None)[0]);
            List<DevNode> dev = DeviceMap.Read(); foreach (DevNode d in dev) Console.WriteLine("     " + d.Kind + " | " + d.Name + " | " + d.InterruptText + " | " + d.PlaceText + " | on " + d.ParentName); Ok(dev.Count > 0, dev.Count + " devices mapped"); Ok(File.Exists(Inventory.Export()), "machine-readable list written");

            // interrupts: the first backup is the original, and restore uses it
            string pci = null; using (RegistryKey p = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI")) if (p != null) foreach (string x in p.GetSubKeyNames()) using (RegistryKey y = p.OpenSubKey(x)) foreach (string z in y.GetSubKeyNames()) if (pci == null) pci = "PCI\\" + x + "\\" + z; Console.WriteLine("     PCI: " + (pci ?? "none on this runner"));
        }
        catch (Exception ex) { Console.WriteLine("FAIL " + ex); fail++; }
        return End();
    }
    static int End() { Console.WriteLine(fail == 0 ? "inventory tests OK" : fail + " failed"); return fail == 0 ? 0 : 1; }
}
