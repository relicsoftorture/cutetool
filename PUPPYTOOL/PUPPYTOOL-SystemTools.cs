// PUPPYTOOL-SystemTools.cs - themed Autoruns, CPU scheduler and device interrupt affinity tools. Windows build validation enabled.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Linq;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class FormScrollPanel : SmoothScrollPanel, IMessageFilter
{
    bool filterInstalled;
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!filterInstalled) { Application.AddMessageFilter(this); filterInstalled = true; }
    }
    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (filterInstalled) { Application.RemoveMessageFilter(this); filterInstalled = false; }
        base.OnHandleDestroyed(e);
    }
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A || !Visible || !IsHandleCreated) return false;
        Point cursor = Control.MousePosition;
        if (!RectangleToScreen(ClientRectangle).Contains(cursor)) return false;
        Control target = Control.FromHandle(m.HWnd);
        while (target != null && target != this)
        {
            if (target is ComboBox || target is NumericUpDown || target is DateTimePicker || target is TrackBar)
                return false;
            target = target.Parent;
        }
        int delta = unchecked((short)((m.WParam.ToInt64() >> 16) & 0xffff));
        if (delta == 0) return false;
        // a list that can still scroll itself in this direction gets the wheel (before, the panel took every wheel turn and such lists could not be scrolled)
        for (Control t2 = Control.FromHandle(m.HWnd); t2 != null && t2 != this; t2 = t2.Parent) if (Ui.OwnsWheel(t2, delta)) return false;
        ScrollByWheel(delta);
        m.Result = IntPtr.Zero;
        return true;
    }
}

sealed class NoWheelComboBox : ComboBox
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x020A) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }
}

static class SystemTools
{
    static bool Admin()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }
    static void RequireAdmin(IWin32Window owner)
    {
        if (!Admin()) MessageBox.Show(owner, "Run CUTETOOL as administrator to change system startup, CPU scheduler or device settings.", "Administrator required", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
    static Label Label(Control p, string s, int x, int y, int w, int h, Color? color)
    {
        Label l = new Label(); l.Text = s; l.Location = new Point(x,y); l.Size = new Size(w,h); l.ForeColor = color ?? Theme.Text; l.BackColor = Color.Transparent; l.Font = Ui.Reg(8.5f); p.Controls.Add(l); return l;
    }
    static DataGridView Grid(Control p, int x, int y, int w, int h)
    {
        DataGridView g = new DataGridView(); g.Location=new Point(x,y); g.Size=new Size(w,h); g.BackgroundColor=Theme.Bg; g.BorderStyle=BorderStyle.None;
        g.GridColor=Color.FromArgb(65,35,38); g.EnableHeadersVisualStyles=false; g.ColumnHeadersDefaultCellStyle.BackColor=Theme.Panel; g.ColumnHeadersDefaultCellStyle.ForeColor=Theme.Text;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor=Theme.PanelHi; g.DefaultCellStyle.BackColor=Theme.Card; g.DefaultCellStyle.ForeColor=Theme.Text;
        g.DefaultCellStyle.SelectionBackColor=Color.FromArgb(114,47,53); g.DefaultCellStyle.SelectionForeColor=Theme.Text; g.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(24,21,35); g.RowHeadersVisible=false;
        g.AllowUserToAddRows=false; g.AllowUserToDeleteRows=false; g.ReadOnly=true; g.MultiSelect=false; g.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        g.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill; g.Font=Ui.Reg(8.5f); g.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal; g.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None; g.ColumnHeadersHeight=34; g.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing; g.ColumnHeadersDefaultCellStyle.ForeColor=Theme.Accent2; g.ColumnHeadersDefaultCellStyle.Font=Ui.Semi(8.5f); g.ColumnHeadersDefaultCellStyle.Padding=new Padding(12,0,0,0); g.DefaultCellStyle.Padding=new Padding(12,0,0,0); g.RowTemplate.Height=36; g.DefaultCellStyle.SelectionForeColor=Theme.Text; try{ typeof(DataGridView).GetProperty("DoubleBuffered",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(g,true,null); }catch{}
            // status words get a colour so a table reads at a glance
            g.CellFormatting+=delegate(object o,DataGridViewCellFormattingEventArgs e){
                string v=e.Value as string; if(v==null||e.ColumnIndex==0)return;
                string l=v.ToLowerInvariant();
                if(l=="on"||l=="yes"||l=="enabled"||l.IndexOf("verified")>=0&&l.IndexOf("unverified")<0)e.CellStyle.ForeColor=Theme.Good;
                else if(l=="off"||l=="no"||l=="disabled"||l.IndexOf("failed")>=0)e.CellStyle.ForeColor=l=="off"||l=="no"||l=="disabled"?Theme.Muted:Theme.Bad;
                else if(l.IndexOf("unverified")>=0||l.IndexOf("line only")>=0)e.CellStyle.ForeColor=Theme.Warn;
            };
            p.Controls.Add(g); Ui.DarkScroll(g); return g;
    }
    // 3.40.51: "CPU 3 · P-core" / "CPU 12 · E-core" (EfficiencyClass from Windows' CPU sets; no hybrid CPU -> just "CPU n")
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetSystemCpuSetInformation(IntPtr info,uint len,out uint ret,IntPtr proc,uint flags);
    static int[] CpuClasses()
    {
        int n=Math.Min(64,Environment.ProcessorCount); int[] cls=new int[n];
        try {
            uint len; GetSystemCpuSetInformation(IntPtr.Zero,0,out len,IntPtr.Zero,0); if(len==0)return cls;
            IntPtr buf=Marshal.AllocHGlobal((int)len);
            try {
                if(!GetSystemCpuSetInformation(buf,len,out len,IntPtr.Zero,0))return cls;
                int off=0;
                while(off<len){ int size=Marshal.ReadInt32(buf,off); if(size<=0)break;
                    if(Marshal.ReadInt32(buf,off+4)==0&&Marshal.ReadInt16(buf,off+12)==0){ int lp=Marshal.ReadByte(buf,off+14); if(lp<n)cls[lp]=Marshal.ReadByte(buf,off+18); }
                    off+=size; }
            } finally { Marshal.FreeHGlobal(buf); }
        } catch { }
        return cls;
    }
    static string[] CpuLabels()
    {
        int[] c=CpuClasses(); int max=0,min=255; foreach(int v in c){if(v>max)max=v;if(v<min)min=v;}
        string[] l=new string[c.Length];
        for(int i=0;i<c.Length;i++) l[i]="CPU "+i+(max==min?"":(c[i]==max?" · P-core":" · E-core"));
        return l;
    }
    static bool[] ECores(){int[] c=CpuClasses();int max=0;foreach(int v in c)if(v>max)max=v;bool[] e=new bool[c.Length];for(int i=0;i<c.Length;i++)e[i]=max>0&&c[i]<max;return e;}
    static void AddCol(DataGridView g,string name,string header,int fill=100) { g.Columns.Add(name,header); g.Columns[name].FillWeight=fill; }
    static void BackupValue(string id, RegistryKey key, string name)
    {
        try {
            string root=@"Software\PUPPYOS\SystemToolsBackup\"+id;
            using(RegistryKey b=Registry.LocalMachine.CreateSubKey(root)) {
                if(b.GetValue(name+"__MISSING")!=null || b.GetValue(name+"__KIND")!=null) return;   // the first backup is the original: a second Apply must not replace it
                object val=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(val==null) { b.SetValue(name+"__MISSING",1,RegistryValueKind.DWord); return; }
                RegistryValueKind kind=key.GetValueKind(name);
                b.SetValue(name+"__KIND",(int)kind,RegistryValueKind.DWord);
                if(kind==RegistryValueKind.Binary) b.SetValue(name,(byte[])val,RegistryValueKind.Binary);
                else if(kind==RegistryValueKind.MultiString) b.SetValue(name,(string[])val,RegistryValueKind.MultiString);
                else if(kind==RegistryValueKind.DWord || kind==RegistryValueKind.QWord) b.SetValue(name,val,kind);
                else b.SetValue(name,Convert.ToString(val),RegistryValueKind.String);
            }
        } catch { }
    }
    static void RestoreValue(string id, RegistryKey key, string name)
    {
        try {
            using(RegistryKey b=Registry.LocalMachine.OpenSubKey(@"Software\PUPPYOS\SystemToolsBackup\"+id,true)) {
                if(b==null) return;
                if(b.GetValue(name+"__MISSING")!=null) { key.DeleteValue(name,false); b.DeleteValue(name+"__MISSING",false); return; }
                int k=Convert.ToInt32(b.GetValue(name+"__KIND",1));
                RegistryValueKind kind=(RegistryValueKind)k; object val=b.GetValue(name);
                if(val!=null) { key.SetValue(name,val,kind); b.DeleteValue(name,false); b.DeleteValue(name+"__KIND",false); }
            }
        } catch { }
    }
    // 3.42: the CuteTool window hosts these as pages (NewX), the dialogs remain for any other caller
    // device map: every interrupt setting changed with CuteTool goes back to what it was. Returns how many devices.
    public static string DeviceKey(string s){using(System.Security.Cryptography.SHA256 h=System.Security.Cryptography.SHA256.Create()){byte[] b=h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s));return BitConverter.ToString(b).Replace("-","").Substring(0,16);}}
    public static int RestoreAllInterrupts()
    {
        int n=0; string root=@"Software\PUPPYOS\SystemToolsBackup"; List<string> have=new List<string>(); using(RegistryKey b=Registry.LocalMachine.OpenSubKey(root)) if(b!=null) foreach(string s in b.GetSubKeyNames()) using(RegistryKey k=b.OpenSubKey(s)) if(k.ValueCount>0) have.Add(s);
        using(RegistryKey pci=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI")) if(pci!=null) foreach(string dev in pci.GetSubKeyNames()) using(RegistryKey d=pci.OpenSubKey(dev)) foreach(string inst in d.GetSubKeyNames())
        {
            string id="PCI\\"+dev+"\\"+inst, key=DeviceKey(id), p=@"SYSTEM\CurrentControlSet\Enum\"+id+@"\Device Parameters\Interrupt Management"; bool irq=have.Contains("IRQ-"+key), msi=have.Contains("MSI-"+key); if(!irq&&!msi) continue; n++;
            if(irq) using(RegistryKey k=Registry.LocalMachine.CreateSubKey(p+@"\Affinity Policy")){RestoreValue("IRQ-"+key,k,"DevicePolicy");RestoreValue("IRQ-"+key,k,"AssignmentSetOverride");}
            if(msi) using(RegistryKey k=Registry.LocalMachine.CreateSubKey(p+@"\MessageSignaledInterruptProperties")){RestoreValue("MSI-"+key,k,"MSISupported");RestoreValue("MSI-"+key,k,"MessageNumberLimit");}
        }
        return n;
    }
    public static PWindow NewAutoruns() { return new AutorunsForm(); }
    public static PWindow NewScheduler() { return new SchedulerForm(); }
    public static PWindow NewInterrupts() { return new InterruptForm(); }
    public static void Prewarm() { InterruptForm.Prewarm(); }
    public static void OpenAutoruns() { using(AutorunsForm f=new AutorunsForm()) f.ShowDialog(); }
    public static void OpenScheduler() { using(SchedulerForm f=new SchedulerForm()) f.ShowDialog(); }
    public static void OpenInterrupts() { using(InterruptForm f=new InterruptForm()) f.ShowDialog(); }

    sealed class AutorunItem
    {
        public string Category, Name, Command, Location, Kind, KeyPath, FilePath, ValueName, TaskName, OriginalState;
        public bool Disabled, CanDisable;
        public RegistryHive Hive; public RegistryView View;
        public override string ToString(){return Name;}
    }
    sealed class AutorunsForm : PWindow
    {
        DataGridView grid; FormScrollPanel taskViewport; List<AutorunItem> items=new List<AutorunItem>(); DarkCombo category; PInput search; Label status;
        VButton toggleAction, openAction;
        static readonly string[] Categories=new string[]{"Apps that start with Windows","Tasks that run at sign-in","Advanced: program redirects","Everything"};
        const string DisabledSuffix=" [CuteTool disabled]";
        public AutorunsForm():base("Autoruns","Choose what starts with Windows. Double-click an app to turn it on or off.",1120,760,true)
        {
            category=new DarkCombo(); category.Location=new Point(20,84); category.Size=new Size(210,38);
            category.Items.AddRange(Categories); category.SelectedIndex=0;
            category.BackColor=Theme.Panel; category.ForeColor=Theme.Text; category.Font=Ui.Reg(9.5f); Controls.Add(category);
            category.SelectedIndexChanged+=delegate{RenderRows();};
            search=new PInput(this,"",242,84,858,38,false); search.Cue="Search apps or commands";
            search.Box.TextChanged+=delegate{RenderRows();};
            taskViewport=new FormScrollPanel(); taskViewport.SetBounds(20,136,1080,448); taskViewport.BackColor=Theme.Bg; Controls.Add(taskViewport);
            grid=Grid(taskViewport,0,0,1080,448); grid.ScrollBars=ScrollBars.None; grid.RowTemplate.Height=36;
            AddCol(grid,"name","App",270); AddCol(grid,"publisher","Publisher",170); AddCol(grid,"command","Runs",330); AddCol(grid,"category","Where",120); AddCol(grid,"state","At startup",90);
            grid.CellDoubleClick+=delegate(object o,DataGridViewCellEventArgs e){ if(e.RowIndex>=0)ToggleSelected(); };
            status=Label(this,"Scanning...",20,594,1080,24,Theme.Muted);
            grid.SelectionChanged+=delegate{UpdateActionButtons();};
            Ui.Button(this,"Refresh",20,646,112,40,false,delegate{LoadRows();});
            toggleAction=Ui.Button(this,"Turn off",144,646,150,40,true,delegate{ToggleSelected();});
            openAction=Ui.Button(this,"Open location",306,646,150,40,false,delegate{OpenLocation();});
            Ui.Button(this,"Done",996,646,104,40,true,delegate{Close();});
            LoadSeen(); Disposed+=delegate{MarkSeen();}; LoadRows(); if(!seenLoaded)MarkSeen(); Finish();
        }
        static string HiveName(RegistryHive h){return h==RegistryHive.CurrentUser?"HKCU":h==RegistryHive.LocalMachine?"HKLM":h==RegistryHive.Users?"HKU":h.ToString();}
        void AddReg(RegistryHive hive,RegistryView view,string path,string cat,bool canDisable)
        {
            if(!canDisable)return;
            try { using(RegistryKey b=RegistryKey.OpenBaseKey(hive,view)) using(RegistryKey k=b.OpenSubKey(path,false)) {
                if(k==null)return;
                foreach(string n in k.GetValueNames()) {
                    object v=k.GetValue(n,null,RegistryValueOptions.DoNotExpandEnvironmentNames); if(v==null)continue;
                    string valueName=n; bool disabled=n.EndsWith(DisabledSuffix,StringComparison.OrdinalIgnoreCase);
                    if(disabled)valueName=n.Substring(0,n.Length-DisabledSuffix.Length);
                    AutorunItem it=new AutorunItem(); it.Category=cat; it.Name=String.IsNullOrEmpty(valueName)?"(Default)":valueName; it.ValueName=n; it.Disabled=disabled;
                    it.Command=FormatRegistryValue(v); it.Location=HiveName(hive)+"\\"+path; it.Kind="reg"; it.KeyPath=path; it.Hive=hive; it.View=view; it.CanDisable=canDisable;
                    items.Add(it);
                }
            }} catch{}
        }
        static string FormatRegistryValue(object v)
        {
            if(v is string[])return String.Join("; ",(string[])v);
            if(v is byte[])return "Binary data ("+((byte[])v).Length+" bytes)";
            return Convert.ToString(v);
        }
        void AddRegTree(RegistryHive hive,RegistryView view,string path,string cat,int depth,bool canDisable)
        {
            if(!canDisable)return;
            AddReg(hive,view,path,cat,canDisable);
            if(depth<=0)return;
            try { using(RegistryKey b=RegistryKey.OpenBaseKey(hive,view)) using(RegistryKey k=b.OpenSubKey(path,false)) {
                if(k==null)return;
                foreach(string sub in k.GetSubKeyNames()) AddRegTree(hive,view,path+"\\"+sub,cat,depth-1,canDisable);
            }}catch{}
        }
        void AddUserHives(RegistryView view,string path,string cat,bool canDisable)
        {
            if(!canDisable)return;
            try { using(RegistryKey b=RegistryKey.OpenBaseKey(RegistryHive.Users,view)) {
                foreach(string sid in b.GetSubKeyNames()) {
                    if(!sid.StartsWith("S-1-5-21-",StringComparison.OrdinalIgnoreCase)||sid.EndsWith("_Classes",StringComparison.OrdinalIgnoreCase))continue;
                    AddReg(RegistryHive.Users,view,sid+"\\"+path,cat,canDisable);
                }
            }}catch{}
        }
        void AddFolder(string path)
        {
            try { if(!Directory.Exists(path))return; foreach(string f in Directory.GetFiles(path)) {
                bool disabled=f.EndsWith(".puppy-disabled",StringComparison.OrdinalIgnoreCase);
                string original=disabled?f.Substring(0,f.Length-".puppy-disabled".Length):f;
                string ext=Path.GetExtension(original).ToLowerInvariant(); if(ext!=".lnk"&&ext!=".url"&&ext!=".bat"&&ext!=".cmd"&&ext!=".exe"&&ext!=".ps1"&&ext!=".vbs"&&ext!=".js")continue;
                AutorunItem it=new AutorunItem(); it.Category="Startup folders"; it.Name=Path.GetFileName(original); it.Disabled=disabled; it.Command=original; it.Location=path; it.Kind="file"; it.FilePath=original; it.CanDisable=true; items.Add(it);
            }}catch{}
        }
        void AddServices(bool drivers)
        {
            try {
                string query=drivers?"SELECT Name,DisplayName,PathName,StartMode,State FROM Win32_SystemDriver":"SELECT Name,DisplayName,PathName,StartMode,State FROM Win32_Service";
                using(ManagementObjectSearcher q=new ManagementObjectSearcher(query)) using(ManagementObjectCollection rows=q.Get()) {
                    foreach(ManagementObject m in rows) {
                        string mode=Convert.ToString(m["StartMode"]);
                        if(!drivers&&!String.Equals(mode,"Auto",StringComparison.OrdinalIgnoreCase))continue;
                        if(drivers&&!(String.Equals(mode,"Boot",StringComparison.OrdinalIgnoreCase)||String.Equals(mode,"System",StringComparison.OrdinalIgnoreCase)||String.Equals(mode,"Auto",StringComparison.OrdinalIgnoreCase)))continue;
                        AutorunItem it=new AutorunItem(); it.Category=drivers?"Drivers":"Services"; it.Name=Convert.ToString(m["DisplayName"]); if(String.IsNullOrEmpty(it.Name))it.Name=Convert.ToString(m["Name"]);
                        it.Command=Convert.ToString(m["PathName"]); it.Location=(drivers?"Driver service: ":"Service: ")+Convert.ToString(m["Name"]);
                        it.Kind="readonly"; it.OriginalState=mode+" / "+Convert.ToString(m["State"]); it.CanDisable=false; items.Add(it);
                    }
                }
            }catch{}
        }
        static string XmlText(System.Xml.XmlNode node,string xpath)
        {
            try { System.Xml.XmlNode n=node.SelectSingleNode(xpath); return n==null?"":n.InnerText; }catch{return "";}
        }
        void AddScheduledTasks()
        {
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"System32\Tasks");
            if(!Directory.Exists(root))return;
            try {
                foreach(string file in Directory.GetFiles(root,"*",SearchOption.AllDirectories)) {
                    try {
                        System.Xml.XmlDocument doc=new System.Xml.XmlDocument(); doc.Load(file);
                        System.Xml.XmlNode boot=doc.SelectSingleNode("//*[local-name()='BootTrigger']");
                        System.Xml.XmlNode logon=doc.SelectSingleNode("//*[local-name()='LogonTrigger']");
                        if(boot==null&&logon==null)continue;
                        string taskName="\\"+file.Substring(root.Length).TrimStart('\\').Replace('/','\\');
                        string command=XmlText(doc,"//*[local-name()='Actions']/*[local-name()='Exec']/*[local-name()='Command']");
                        string args=XmlText(doc,"//*[local-name()='Actions']/*[local-name()='Exec']/*[local-name()='Arguments']");
                        if(!String.IsNullOrEmpty(args))command+=" "+args;
                        if(String.IsNullOrEmpty(command))command="Task action (COM handler or non-Exec action)";
                        string enabled=XmlText(doc,"//*[local-name()='Settings']/*[local-name()='Enabled']");
                        AutorunItem it=new AutorunItem(); it.Category="Scheduled Tasks"; it.Name=taskName; it.Command=command; it.Location=file; it.Kind="task"; it.TaskName=taskName;
                        it.Disabled=String.Equals(enabled,"false",StringComparison.OrdinalIgnoreCase); it.CanDisable=true; items.Add(it);
                    }catch{}
                }
            }catch{}
        }
        void AddWmiSubscriptions()
        {
            try {
                string[] classes=new string[]{"CommandLineEventConsumer","ActiveScriptEventConsumer"};
                foreach(string cls in classes) using(ManagementObjectSearcher q=new ManagementObjectSearcher(@"root\subscription","SELECT * FROM "+cls)) using(ManagementObjectCollection rows=q.Get()) {
                    foreach(ManagementObject m in rows) {
                        string name=Convert.ToString(m["Name"]); string cmd=Convert.ToString(m["CommandLineTemplate"]);
                        if(String.IsNullOrEmpty(cmd))cmd=Convert.ToString(m["ScriptText"]);
                        AutorunItem it=new AutorunItem(); it.Category="WMI"; it.Name=name; it.Command=String.IsNullOrEmpty(cmd)?"WMI event consumer":cmd; it.Location=@"root\subscription\"+cls; it.Kind="readonly"; it.CanDisable=false; items.Add(it);
                    }
                }
            }catch{}
        }
        void ScanAll()
        {
            items.Clear();
            RegistryView[] views=new RegistryView[]{RegistryView.Registry64,RegistryView.Registry32};
            foreach(RegistryView view in views) {
                bool is64=view==RegistryView.Registry64;
                // Standard logon and policy launch points, for current and loaded user profiles.
                AddReg(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\CurrentVersion\Run","Logon",true);
                AddReg(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\CurrentVersion\RunOnce","Logon",true);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Run","Logon",true);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\RunOnce","Logon",true);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\RunServices","Logon",true);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\RunServicesOnce","Logon",true);
                AddReg(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\CurrentVersion\RunServices","Logon",true);
                AddReg(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\CurrentVersion\RunServicesOnce","Logon",true);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\RunOnceEx","Logon",2,true);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows NT\CurrentVersion\Terminal Server\Wds\rdpwd\StartupPrograms","Logon",false);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run","Logon",true);
                AddReg(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run","Logon",true);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\RunOnceEx","Logon",true);
                AddUserHives(view,@"Software\Microsoft\Windows\CurrentVersion\Run","Logon",true);
                AddUserHives(view,@"Software\Microsoft\Windows\CurrentVersion\RunOnce","Logon",true);
                // Winlogon values are shown but intentionally read-only: disabling them can prevent sign-in.
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows NT\CurrentVersion\Winlogon","Winlogon",false);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Policies\System","Winlogon",false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Group Policy\Scripts","Logon",3,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Policies\Microsoft\Windows\System\Scripts","Logon",3,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows NT\CurrentVersion\Winlogon\Notify","Winlogon",1,false);
                AddReg(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows NT\CurrentVersion\Windows","AppInit",false);
                AddReg(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Control\Session Manager","Boot Execute",false);
                AddReg(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Control\Session Manager\KnownDLLs","KnownDLLs",false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows NT\CurrentVersion\Image File Execution Options","Image Hijacks",1,true);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers","Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved","Explorer",0,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Classes\*\shellex","Explorer",2,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Classes\Directory\shellex","Explorer",2,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Classes\Directory\Background\shellex","Explorer",2,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Classes\AllFileSystemObjects\shellex","Explorer",2,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\Browser Helper Objects","Internet Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\SharedTaskScheduler","Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\ShellExecuteHooks","Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\ShellServiceObjectDelayLoad","Explorer",1,false);
                AddRegTree(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Extensions\Approved","Explorer",0,false);
                AddRegTree(RegistryHive.CurrentUser,view,@"Software\Classes\*\shellex","Explorer",2,false);
                AddRegTree(RegistryHive.CurrentUser,view,@"Software\Classes\Directory\shellex","Explorer",2,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\Browser Helper Objects","Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Internet Explorer\Extensions","Internet Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Internet Explorer\Toolbar","Internet Explorer",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows\CurrentVersion\Explorer\CodePages","Codecs",1,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Windows NT\CurrentVersion\Drivers32","Codecs",0,false);
                AddReg(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Control\Print\Monitors","Print Monitors",false);
                AddReg(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Control\Lsa","LSA Providers",false);
                AddReg(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Control\NetworkProvider\Order","Network Providers",false);
                AddRegTree(RegistryHive.LocalMachine,view,@"Software\Microsoft\Office","Office",3,false);
                AddRegTree(RegistryHive.CurrentUser,view,@"Software\Microsoft\Office","Office",3,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Services\WinSock2\Parameters\Protocol_Catalog9","Winsock Providers",2,false);
                AddRegTree(RegistryHive.LocalMachine,view,@"SYSTEM\CurrentControlSet\Services\WinSock2\Parameters\NameSpace_Catalog5","Winsock Providers",2,false);
                if(is64) { /* avoid duplicate enumeration of shared system locations in the 32-bit view */ }
            }
            AddFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
            AddFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            try {
                string usersRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),@"..\..\Users");
                if(Directory.Exists(usersRoot))foreach(string profile in Directory.GetDirectories(usersRoot)) {
                    string startup=Path.Combine(profile,@"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup");
                    AddFolder(startup);
                }
            }catch{} 
            AddScheduledTasks();
            // Services, drivers and WMI consumers are excluded: this tool does not expose supported edit operations for them.
        }
        void LoadRows(){ScanAll();RenderRows();}
        // "Discord" instead of "Discord" + an Update.exe command line: the program's own description when there is one
        static readonly Dictionary<string,string> nameCache=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        static string FriendlyName(AutorunItem it)
        {
            string name=it.Name;
            if(it.Kind=="task"){int i=name.LastIndexOf('\\');if(i>=0)name=name.Substring(i+1);}
            if(it.Kind=="file")name=Path.GetFileNameWithoutExtension(name);
            try {
                string cmd=Environment.ExpandEnvironmentVariables(it.Command??"").Trim(); string exe=null;
                if(cmd.StartsWith("\"")){int e=cmd.IndexOf('"',1);if(e>1)exe=cmd.Substring(1,e-1);}
                else {Match m=Regex.Match(cmd,@"^(.+?\.(exe|com|bat|cmd))(\s|$)",RegexOptions.IgnoreCase);if(m.Success)exe=m.Groups[1].Value;}
                if(exe!=null&&File.Exists(exe)){
                    string d; if(!nameCache.TryGetValue(exe,out d)){FileVersionInfo v=FileVersionInfo.GetVersionInfo(exe);d=(v.FileDescription??"").Trim();if(d.Length==0)d=(v.ProductName??"").Trim();nameCache[exe]=d;}
                    if(d.Length>0&&d.IndexOf(name,StringComparison.OrdinalIgnoreCase)<0&&name.IndexOf(d,StringComparison.OrdinalIgnoreCase)<0)return d+"  ("+name+")";
                    if(d.Length>name.Length)return d;
                }
            } catch { }
            return name;
        }
        // "new since you last looked": every entry is remembered when this page is closed
        readonly HashSet<string> seen=new HashSet<string>(); bool seenLoaded;
        static string SeenFile{get{return Path.Combine(Config.Root,"autoruns-seen.txt");}}
        static string SeenKey(AutorunItem it){return it.Category+"|"+it.Name+"|"+it.Command;}
        void LoadSeen(){ try{ if(File.Exists(SeenFile)){ foreach(string l in File.ReadAllLines(SeenFile))seen.Add(l); seenLoaded=true; } }catch{} }
        void MarkSeen(){ try{ if(items.Count==0)return; Directory.CreateDirectory(Config.Root); List<string> l=new List<string>(); foreach(AutorunItem it in items)l.Add(SeenKey(it)); File.WriteAllLines(SeenFile,l.ToArray()); }catch{} }
        protected override void OnFormClosed(FormClosedEventArgs e){ MarkSeen(); base.OnFormClosed(e); }
        static readonly Dictionary<string,string> pubCache=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        static string Publisher(string command)
        {
            if(string.IsNullOrEmpty(command))return ""; string v; if(pubCache.TryGetValue(command,out v))return v; v="";
            try{
                System.Text.RegularExpressions.Match m=System.Text.RegularExpressions.Regex.Match(command.Trim(),"^\"?(.+?\\.(?:exe|dll|bat|cmd|com|scr))",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if(m.Success){ string p=Environment.ExpandEnvironmentVariables(m.Groups[1].Value); if(File.Exists(p)) v=(System.Diagnostics.FileVersionInfo.GetVersionInfo(p).CompanyName??"").Trim(); }
            }catch{}
            pubCache[command]=v; return v;
        }
        void RenderRows()
        {
            grid.Rows.Clear();
            int view=category.SelectedIndex<0?0:category.SelectedIndex;
            string query=search==null?"":search.Text.Trim();
            foreach(AutorunItem it in items) {
                if(view==0&&it.Category!="Logon"&&it.Category!="Startup folders")continue;
                if(view==1&&it.Category!="Scheduled Tasks")continue;
                if(view==2&&it.Category!="Image Hijacks")continue;
                if(query.Length>0) {
                    string haystack=String.Join("\\n",new string[]{it.Category,it.Name,it.Command,it.Location,it.OriginalState,it.ValueName,it.TaskName,it.FilePath});
                    if(haystack.IndexOf(query,StringComparison.OrdinalIgnoreCase)<0)continue;
                }
                string state=it.Disabled?"Off":"On";
                string where=it.Category=="Logon"?"Run key":it.Category=="Startup folders"?"Startup folder":it.Category=="Scheduled Tasks"?"Task":it.Category;
                bool isNew=seenLoaded&&!seen.Contains(SeenKey(it));
                int n=grid.Rows.Add((isNew?"NEW  ":"")+FriendlyName(it),Publisher(it.Command),it.Command,where,state);
                if(isNew)grid.Rows[n].DefaultCellStyle.ForeColor=Theme.Accent;
                grid.Rows[n].Tag=it;
            }
            int visible=grid.Rows.Count;
            int contentHeight=grid.ColumnHeadersHeight+4;
            foreach(DataGridViewRow row in grid.Rows)contentHeight+=row.Height;
            grid.Height=Math.Max(taskViewport.ClientSize.Height,contentHeight);
            grid.Width=taskViewport.ClientSize.Width;
            taskViewport.PerformLayout();
            status.Text=visible+" shown · double-click an app to turn it on or off · changes apply at the next sign-in";
            UpdateActionButtons();
        }
        AutorunItem Selected(){return grid.SelectedRows.Count>0?grid.SelectedRows[0].Tag as AutorunItem:null;}
        void UpdateActionButtons()
        {
            AutorunItem it=Selected();
            if(toggleAction!=null){toggleAction.Text=it!=null&&it.Disabled?"Turn on":"Turn off";toggleAction.Enabled=it!=null&&it.CanDisable;}
            if(openAction!=null)openAction.Enabled=it!=null;
        }
        void ToggleSelected()
        {
            AutorunItem it=Selected();
            if(it!=null)Toggle(it.Disabled);
        }
        void Toggle(bool restore)
        {
            AutorunItem it=Selected(); if(it==null)return;
            if(!it.CanDisable){MessageBox.Show(this,"This entry is not modifiable through CuteTool and is therefore hidden from the actionable inventory.","Read-only entry",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}
            if(restore&&!it.Disabled){status.Text="The selected entry is already enabled.";return;}
            if(!restore&&it.Disabled){status.Text="The selected entry is already disabled.";return;}
            if(it.Kind=="reg") {
                try { using(RegistryKey b=RegistryKey.OpenBaseKey(it.Hive,it.View)) using(RegistryKey k=b.OpenSubKey(it.KeyPath,true)) {
                    if(k==null)return;
                    string target=it.ValueName;
                    if(restore) {
                        string disabled=target;
                        if(!disabled.EndsWith(DisabledSuffix,StringComparison.OrdinalIgnoreCase))disabled=disabled+DisabledSuffix;
                        if(k.GetValue(disabled)!=null){object v=k.GetValue(disabled,null,RegistryValueOptions.DoNotExpandEnvironmentNames);RegistryValueKind kind=k.GetValueKind(disabled);k.SetValue(it.Name=="(Default)"?"":it.Name,v,kind);k.DeleteValue(disabled,false);}
                    } else if(k.GetValue(target)!=null) {
                        object v=k.GetValue(target,null,RegistryValueOptions.DoNotExpandEnvironmentNames); RegistryValueKind kind=k.GetValueKind(target);
                        k.SetValue(target+DisabledSuffix,v,kind); k.DeleteValue(target,false);
                    }
                }}
                catch(Exception ex){MessageBox.Show(this,ex.Message,"Autoruns",MessageBoxButtons.OK,MessageBoxIcon.Error);}
            } else if(it.Kind=="file") {
                try { string dest=it.FilePath+".puppy-disabled"; if(restore){if(File.Exists(dest))File.Move(dest,it.FilePath);} else if(File.Exists(it.FilePath))File.Move(it.FilePath,dest); }
                catch(Exception ex){MessageBox.Show(this,ex.Message,"Autoruns",MessageBoxButtons.OK,MessageBoxIcon.Error);}
            } else if(it.Kind=="task") {
                try { string action=restore?"/Enable":"/Disable"; ProcessStartInfo psi=new ProcessStartInfo("schtasks.exe","/Change /TN \""+it.TaskName+"\" "+action); psi.UseShellExecute=false;psi.CreateNoWindow=true;Process p=Process.Start(psi);p.WaitForExit();if(p.ExitCode!=0)throw new InvalidOperationException("Task Scheduler rejected the change. Run CuteTool as administrator."); }
                catch(Exception ex){MessageBox.Show(this,ex.Message,"Autoruns",MessageBoxButtons.OK,MessageBoxIcon.Error);}
            }
            LoadRows();
        }
        void OpenLocation()
        {
            AutorunItem it=Selected();if(it==null)return;
            try{
                if(it.Kind=="file")Process.Start("explorer.exe","/select,\""+it.FilePath+"\"");
                else if(it.Kind=="task")Process.Start("taskschd.msc");
                else if(it.Kind=="reg")Process.Start("regedit.exe");
                else if(!String.IsNullOrEmpty(it.Location)&&File.Exists(it.Location))Process.Start("explorer.exe","/select,\""+it.Location+"\"");
                else if(!String.IsNullOrEmpty(it.Location)&&Directory.Exists(it.Location))Process.Start("explorer.exe","\""+it.Location+"\"");
            }catch{}
        }
    }

    sealed class SchedulerForm : PWindow
    {
        CoreGrid reserved, small; Label info; FormScrollPanel content; string key=@"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
        public SchedulerForm():base("CPU scheduler","Which cores Windows keeps free, and which cores it treats as small (E) cores. Applies after a restart.",1040,700,true)
        {
            int n=Math.Min(64,Environment.ProcessorCount);
            content=new FormScrollPanel(); content.SetBounds(20,82,990,520); content.BackColor=Theme.Bg; Controls.Add(content);
            string[] names=CpuLabels(); bool[] ecore=ECores();
            Label h1=Label(content,"KEEP THESE CORES FREE (ReservedCpuSets)",10,0,520,22,Theme.Text);
            Label(content,"Windows keeps normal programs off the ticked cores. Programs you pin there yourself still run on them. Leave empty for normal behaviour.",10,26,730,34,Theme.Muted);
            Ui.Button(content,"None",880,22,90,30,false,delegate{for(int i=0;i<reserved.Items.Count;i++)reserved.SetItemChecked(i,false);Advice();});
            Ui.Button(content,"Only E-cores",760,22,110,30,false,delegate{for(int i=0;i<reserved.Items.Count;i++)reserved.SetItemChecked(i,i<ecore.Length&&ecore[i]);Advice();});
            reserved=new CoreGrid(); reserved.AutoHeight=true; reserved.Location=new Point(10,60); reserved.Size=new Size(960,150);
            ulong reservedMask=ReadReserved(); for(int i=0;i<n;i++)reserved.Items.Add(i<names.Length?names[i]:"CPU "+i,MaskHas(reservedMask,i)); content.Controls.Add(reserved);
            Label h2=Label(content,"SMALL CORES (SmallProcessorMask)",10,230,520,22,Theme.Text);
            Label d2=Label(content,"Tells Windows which cores are the small efficiency cores. \"Match E-cores\" ticks exactly your E-cores (read from the CPU).",10,256,600,36,Theme.Muted);
            Control m1=Ui.Button(content,"Match E-cores",770,252,110,30,true,delegate{for(int i=0;i<small.Items.Count;i++)small.SetItemChecked(i,i<ecore.Length&&ecore[i]);info.Text="E-cores ticked - press Apply.";});
            Control m2=Ui.Button(content,"None",890,252,80,30,false,delegate{for(int i=0;i<small.Items.Count;i++)small.SetItemChecked(i,false);});
            small=new CoreGrid(); small.AutoHeight=true; small.Location=new Point(10,300); small.Size=new Size(960,150);
            uint mask=ReadSmall();
            for(int i=0;i<n&&i<32;i++)small.Items.Add(i<names.Length?names[i]:"CPU "+i,((mask>>i)&1)!=0); content.Controls.Add(small);
            info=Label(content,"Current settings are read from the registry. Applying changes requires administrator rights and a restart.",10,466,960,38,Theme.Muted);
            // every row of both grids is shown (no inner scrollbars): the second block and the summary follow the first grid's real height
            Action stack=delegate
            {
                int y=reserved.Bottom+20; h2.Top=y; d2.Top=y+26; m1.Top=y+22; m2.Top=y+22; small.Top=y+70; info.Top=small.Bottom+16;
            };
            reserved.SizeChanged+=delegate{stack();}; small.SizeChanged+=delegate{stack();};
            reserved.FitNow(); small.FitNow(); stack();
            ecores=ecore; reserved.Toggled+=delegate{Advice();}; small.Toggled+=delegate{Advice();}; Advice();
            Ui.Button(this,"Refresh",30,620,110,36,false,delegate{RefreshValues();});
            Ui.Button(this,"Apply (reboot)",150,620,160,36,true,delegate{Apply();});
            Ui.Button(this,"Restore previous",320,620,150,36,false,delegate{Restore();});
            Ui.Button(this,"Done",906,620,104,36,true,delegate{Close();});
            Finish();
        }
        bool[] ecores=new bool[0];
        // plain-language summary with guard rails
        void Advice()
        {
            int n=reserved.Items.Count, r=reserved.CheckedCount, e=0, p=0, eAll=0, pAll=0, sm=small.CheckedCount; bool smallOk=true;
            for(int i=0;i<n;i++){ bool isE=i<ecores.Length&&ecores[i]; if(isE)eAll++; else pAll++; if(reserved.GetItemChecked(i)){ if(isE)e++; else p++; } }
            for(int i=0;i<small.Items.Count;i++){ bool isE=i<ecores.Length&&ecores[i]; if(small.GetItemChecked(i)!=isE) smallOk=false; }
            string t="Keeping "+r+" of "+n+" cores free"+(r>0&&eAll>0?" ("+p+" P-core"+(p==1?"":"s")+", "+e+" E-core"+(e==1?"":"s")+")":"")+(r==0?" - Windows uses every core normally.":".");
            Color c=Theme.Muted;
            if(n>0&&r==n){ t+="  Every core is kept free: ordinary programs would have nowhere to run."; c=Color.FromArgb(230,120,120); }
            else if(n>0&&r*2>n){ t+="  More than half of the cores are kept free; the rest will be crowded."; c=Color.FromArgb(230,190,110); }
            else if(eAll>0&&pAll>0&&p==pAll&&r>0){ t+="  All P-cores are kept free, so ordinary programs run only on E-cores."; c=Color.FromArgb(230,190,110); }
            if(eAll>0&&pAll>0&&sm>0&&!smallOk){ t+="\nSmall-core mask does not match your actual E-cores (use Match E-cores)."; if(c==Theme.Muted)c=Color.FromArgb(230,190,110); }
            info.Text=t; info.ForeColor=c;
        }
        static bool MaskHas(ulong m,int i){return i<64 && ((m>>i)&1UL)!=0;}
        ulong ReadReserved(){try{using(RegistryKey k=Registry.LocalMachine.OpenSubKey(key,false)){byte[] b=k==null?null:k.GetValue("ReservedCpuSets") as byte[];if(b!=null&&b.Length>=8)return BitConverter.ToUInt64(b,0);}}catch{}return 0;}
        uint ReadSmall(){try{using(RegistryKey k=Registry.LocalMachine.OpenSubKey(key+@"\KGroups\00",false)){object v=k==null?null:k.GetValue("SmallProcessorMask");if(v!=null)return Convert.ToUInt32(v);}}catch{}return 0;}
        void RefreshValues(){ulong r=ReadReserved();uint s=ReadSmall();for(int i=0;i<reserved.Items.Count;i++)reserved.SetItemChecked(i,MaskHas(r,i));for(int i=0;i<small.Items.Count;i++)small.SetItemChecked(i,((s>>i)&1)!=0);info.Text="Refreshed current registry values.";}
        void Apply()
        {
            if(!Admin()){RequireAdmin(this);return;}
            if(MessageBox.Show(this,"These kernel scheduler masks are advanced, hardware-dependent settings. Incorrect masks can reduce performance or affect boot scheduling. Create a restore point/backup and reboot after applying. Continue?","Confirm scheduler changes",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
            try {
                ulong r=0; for(int i=0;i<reserved.Items.Count;i++)if(reserved.GetItemChecked(i))r|=(1UL<<i);
                uint s=0; for(int i=0;i<small.Items.Count&&i<32;i++)if(small.GetItemChecked(i))s|=(1U<<i);
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(key)) { BackupValue("Scheduler",k,"ReservedCpuSets"); k.SetValue("ReservedCpuSets",BitConverter.GetBytes(r),RegistryValueKind.Binary); }
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(key+@"\KGroups\00")) { BackupValue("SmallMask",k,"SmallProcessorMask"); k.SetValue("SmallProcessorMask",s,RegistryValueKind.DWord); }
                info.Text="Saved. Restart Windows for the kernel scheduler settings to be re-read.";
            } catch(Exception ex){MessageBox.Show(this,ex.Message,"Apply failed",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
        void Restore()
        {
            if(!Admin()){RequireAdmin(this);return;}
            try {
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(key))RestoreValue("Scheduler",k,"ReservedCpuSets");
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(key+@"\KGroups\00"))RestoreValue("SmallMask",k,"SmallProcessorMask");
                RefreshValues(); info.Text="Previous registry values restored. Reboot to finish.";
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Restore failed",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
    }

    sealed class DeviceRow
    {
        public string Name,Id,Path,HardwareStatus,InputDevices; public bool IsImportant; public int Priority; public bool Msi; public int Limit,Policy,HardwareMax; public bool HardwareMaxKnown,HardwareMsix,HardwareMsiActive,HardwareEligible;
    }
    sealed class InterruptForm : PWindow
    {
        DataGridView grid; FormScrollPanel content; PCard editCard; List<DeviceRow> devices=new List<DeviceRow>(); PSwitch msi; DarkSpin limit; DarkCombo policy; CoreGrid cpus; Label info; PSwitch showAll; PInput filter; bool loading;
        static bool Important(string n){return Regex.IsMatch(n??"",@"(?i)NVIDIA|Radeon|\bAMD\b|Intel.*(Arc|Graphics)|Ethernet|Network|Realtek|Wi-?Fi|Wireless|USB|xHCI|NVM|Audio|Thunderbolt");}
        public InterruptForm():base("Device affinity","Pick a device, tick the CPU it should use, press Apply. (Restart afterwards.)",1120,760,true)
        {
            content=new FormScrollPanel(); content.SetBounds(20,82,1080,484); content.BackColor=Theme.Bg; Controls.Add(content);
            grid=Grid(content,0,0,1080,238); grid.ScrollBars=ScrollBars.None; grid.RowTemplate.Height=26;
            AddCol(grid,"device","Device",250); AddCol(grid,"msi","MSI",58); AddCol(grid,"limit","Limit",70); AddCol(grid,"hwmax","HW max",75); AddCol(grid,"policy","CPU policy",120); AddCol(grid,"hwstatus","Support",135); AddCol(grid,"inputs","Connected input",230);
            grid.SelectionChanged+=delegate{LoadSelected();};

            editCard=new PCard(content,"SELECTED DEVICE",0,254,1080,224);
            msi=new PSwitch(editCard,"Enable MSI",false,16,52,190);
            Label(editCard,"Message limit",230,42,150,18,Theme.Muted);
            limit=new DarkSpin();limit.Location=new Point(230,64);limit.Size=new Size(120,34);limit.Minimum=1;limit.Maximum=2048;limit.Increment=1;editCard.Controls.Add(limit);
            Label(editCard,"CPU policy",390,42,150,18,Theme.Muted);
            policy=new DarkCombo();policy.Location=new Point(390,64);policy.Size=new Size(430,34);
            policy.Items.AddRange(new object[]{"Machine default","All close processors","One close processor","All processors","Specified processors","Spread messages"});
            editCard.Controls.Add(policy);
            Label(editCard,"Logical processors",16,106,180,18,Theme.Muted);
            cpus=new CoreGrid();cpus.Fit=true;cpus.ChipWidth=98;cpus.ChipHeight=26;cpus.Spacing=6;cpus.Location=new Point(16,128);cpus.Size=new Size(1048,76);
            string[] cpuNames=CpuLabels();
            for(int i=0;i<Math.Min(64,Environment.ProcessorCount);i++)cpus.Items.Add(i<cpuNames.Length?cpuNames[i]:"CPU "+i);editCard.Controls.Add(cpus);
            // ticking a CPU means "use this CPU" - switch the policy to Specified processors automatically
            cpus.Toggled+=delegate{ if(!loading&&cpus.CheckedCount>0&&policy.SelectedIndex!=4)policy.SelectedIndex=4; };
            info=Label(this,"Select a device.",20,572,1080,36,Theme.Muted);
            Ui.Button(this,"Rescan",20,646,112,40,false,delegate{Scan(true);});
            Ui.Button(this,"Safe max",144,646,130,40,true,delegate{SetVerifiedMaximums();});
            Ui.Button(this,"Apply",286,646,120,40,false,delegate{Apply();});
            Ui.Button(this,"Restore",418,646,120,40,false,delegate{Restore();});
            showAll=new PSwitch(this,"Show all PCI devices",false,560,652,240);
            showAll.Changed+=delegate{FillGrid(lastScanError);};
            filter=new PInput(this,"",810,650,174,32,false);filter.Cue="Find device";filter.Box.TextChanged+=delegate{FillGrid(lastScanError);};
            Ui.Button(this,"Done",996,646,104,40,true,delegate{Close();});
            Finish();Load+=delegate{Scan();};
        }
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
        [DllImport("cfgmgr32.dll",ExactSpelling=true)]
        static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);
        static string FindPciParent(string endpoint)
        {
            uint node,parent;
            if(CM_Locate_DevNodeW(out node,endpoint,0)!=0)return null;
            bool usb=false;
            for(int depth=0;depth<32&&CM_Get_Parent(out parent,node,0)==0;depth++){
                node=parent;
                StringBuilder id=new StringBuilder(1024);
                if(CM_Get_Device_IDW(node,id,(uint)id.Capacity,0)!=0)return null;
                string value=id.ToString();
                if(value.StartsWith("USB\\",StringComparison.OrdinalIgnoreCase))usb=true;
                if(value.StartsWith("PCI\\",StringComparison.OrdinalIgnoreCase))return usb?value:null;
            }
            return null;
        }
        internal static bool IsUsbController(string name,string[] compatible)
        {
            return Regex.IsMatch(name??"",@"(?i)USB|xHCI|eHCI|oHCI|uHCI") ||
                (compatible!=null&&compatible.Any(x=>x.StartsWith(@"PCI\CC_0C03",StringComparison.OrdinalIgnoreCase)));
        }
        static string PciLocationKey(string location)
        {
            if(String.IsNullOrEmpty(location))return null;
            Match m=Regex.Match(location,@"PCI bus\s*(\d+)\s*,\s*device\s*(\d+)\s*,\s*function\s*(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            if(!m.Success)return null;
            return "0:"+m.Groups[1].Value+":"+m.Groups[2].Value+":"+m.Groups[3].Value;
        }
        static bool ValidHardwareMaximum(int value,bool msix)
        {
            if(msix)return value>=1&&value<=2048;
            return value==1||value==2||value==4||value==8||value==16;
        }
        sealed class HardwareInfo
        {
            public int ReportedMax; public bool Verified,Msix,Active,NoInterrupt; public string Status;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        static extern IntPtr SetupDiGetClassDevsW(IntPtr ClassGuid,string Enumerator,IntPtr hwndParent,uint Flags);
        [DllImport("setupapi.dll", ExactSpelling=true, SetLastError=true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet,uint MemberIndex,ref SP_DEVINFO_DATA DeviceInfoData);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        static extern bool SetupDiGetDeviceInstanceIdW(IntPtr DeviceInfoSet,ref SP_DEVINFO_DATA DeviceInfoData,StringBuilder DeviceInstanceId,int DeviceInstanceIdSize,out int RequiredSize);
        [DllImport("setupapi.dll", ExactSpelling=true, SetLastError=true)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr DeviceInfoSet,ref SP_DEVINFO_DATA DeviceInfoData,ref DEVPROPKEY PropertyKey,out uint PropertyType,[Out] byte[] PropertyBuffer,uint PropertyBufferSize,out uint RequiredSize,uint Flags);
        [DllImport("setupapi.dll", ExactSpelling=true, SetLastError=true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        static bool TryGetPciPropertyUInt32(IntPtr set,ref SP_DEVINFO_DATA device,uint propertyId,out uint value)
        {
            value=0;
            DEVPROPKEY key=new DEVPROPKEY();
            key.fmtid=new Guid("3AB22E31-8264-4B4E-9AF5-A8D2D8E33E62");
            key.pid=propertyId;
            byte[] data=new byte[4];
            uint type,required;
            if(!SetupDiGetDevicePropertyW(set,ref device,ref key,out type,data,4,out required,0))return false;
            const uint DEVPROP_TYPE_UINT32=0x00000007;
            if(type!=DEVPROP_TYPE_UINT32||required<4)return false;
            value=BitConverter.ToUInt32(data,0);
            return true;
        }
        Dictionary<string,HardwareInfo> ReadPciHardwareMaximums()
        {
            Dictionary<string,HardwareInfo> found=new Dictionary<string,HardwareInfo>(StringComparer.OrdinalIgnoreCase);
            // pciprop.h: DEVPKEY_PciDevice_InterruptSupport (PID 14) is a bitmask:
            // line-based=1, MSI=2, MSI-X=4. PID 15 is the hardware message maximum.
            // These are generic PCI properties, unlike MSFT_NetAdapterHardwareInfoSettingData,
            // which only describes network adapters.
            IntPtr set=SetupDiGetClassDevsW(IntPtr.Zero,"PCI",IntPtr.Zero,0x00000002|0x00000004);
            if(set==new IntPtr(-1))return found;
            try {
                for(uint index=0;;index++) {
                    SP_DEVINFO_DATA device=new SP_DEVINFO_DATA();
                    device.cbSize=(uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    if(!SetupDiEnumDeviceInfo(set,index,ref device))break;
                    StringBuilder instanceId=new StringBuilder(1024);
                    int required;
                    if(!SetupDiGetDeviceInstanceIdW(set,ref device,instanceId,instanceId.Capacity,out required))continue;
                    string id=instanceId.ToString();
                    if(String.IsNullOrEmpty(id))continue;
                    uint interruptSupport,maximum;
                    if(!TryGetPciPropertyUInt32(set,ref device,14,out interruptSupport)||
                       !TryGetPciPropertyUInt32(set,ref device,15,out maximum))continue;
                    bool msi=(interruptSupport&2)!=0;
                    bool msix=(interruptSupport&4)!=0;
                    HardwareInfo info=new HardwareInfo();
                    info.ReportedMax=(int)maximum;
                    info.Msix=msix;
                    if(!msi&&!msix)
                        info.Status="Hardware reports line-based interrupts only";
                    else if(!ValidHardwareMaximum((int)maximum,msix))
                        info.Status="Windows did not report a valid hardware message maximum";
                    else {
                        info.Verified=true;
                        info.Status=msix?"Verified MSI-X hardware maximum":"Verified MSI hardware maximum";
                    }
                    found[id]=info;
                }
            } finally {
                SetupDiDestroyDeviceInfoList(set);
            }
            return found;
        }
        internal static string SimplifyDeviceName(string name)
        {
            if(String.IsNullOrWhiteSpace(name))return "Unknown PCI device";
            string value=name.Trim();
            if(value.IndexOf("NVIDIA",StringComparison.OrdinalIgnoreCase)>=0) {
                Match m=Regex.Match(value,@"(?i)\b(?:RTX|GTX)\s*(\d{3,4})\s*(Ti|SUPER)?");
                if(m.Success)return "NVIDIA "+m.Groups[1].Value+(String.IsNullOrEmpty(m.Groups[2].Value)?"":" "+m.Groups[2].Value.ToUpperInvariant());
                return value;
            }
            if(value.IndexOf("AMD",StringComparison.OrdinalIgnoreCase)>=0||value.IndexOf("Radeon",StringComparison.OrdinalIgnoreCase)>=0) {
                Match m=Regex.Match(value,@"(?i)\b(RX\s*\d{3,4}\s*(?:XT|XTX)?)");
                return m.Success?"AMD "+Regex.Replace(m.Groups[1].Value,@"\s+"," ").ToUpperInvariant():value;
            }
            if(value.IndexOf("Intel",StringComparison.OrdinalIgnoreCase)>=0) {
                Match m=Regex.Match(value,@"(?i)\b(Arc\s+[A-Z]?\d{3,4})");
                return m.Success?"Intel "+m.Groups[1].Value:value;
            }
            // DeviceDesc can be an indirect resource token rather than a display name.
            if(value.StartsWith("@",StringComparison.Ordinal))return "PCI device";
            return value;
        }
        List<DeviceRow> scanned=new List<DeviceRow>(); int scanToken; string pendingMsg, lastScanError;
        // the scan (WMI + PCI registry + setupapi) runs on a worker thread so the page opens at once
        void Scan(){Scan(false);}
        void Scan(bool refreshNames)
        {
            int token=++scanToken;
            info.Text="Scanning devices...";
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                List<DeviceRow> found=new List<DeviceRow>(); string err=null;
                try{err=CollectDevices(found,refreshNames);}catch(Exception ex){err="Device scan failed ("+ex.GetType().Name+"): "+ex.Message;}
                try{ if(!IsDisposed&&IsHandleCreated) BeginInvoke((MethodInvoker)delegate{ if(token!=scanToken||IsDisposed)return; scanned=found; FillGrid(err); }); }catch{}
            });
        }
        // PnP / video names come from WMI, which takes seconds: read once and keep them (Rescan fetches them again)
        static Dictionary<string,string> pnpCache,videoCache; static Dictionary<string,string> inputCache=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase); static readonly object nameLock=new object();
        static string nameError="";
        // WMI lookups (seconds): fills the static caches once. Worker thread only.
        public static void EnsureNames(bool refresh,out Dictionary<string,string> pnpNames,out Dictionary<string,string> videoNames,out string err)
        {
            lock(nameLock)
            {
                if(refresh){pnpCache=null;videoCache=null;nameError="";}
                if(pnpCache==null||videoCache==null)
                {
                    inputCache=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    pnpNames=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    videoNames=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    err=null;
                    // Resolve concise friendly names from PnP instead of raw registry resource tokens.
                    try {
                        using(ManagementObjectSearcher q=new ManagementObjectSearcher("SELECT Name, PNPDeviceID, PNPClass FROM Win32_PnPEntity")) {
                            using(ManagementObjectCollection rows=q.Get()) {
                                foreach(ManagementObject m in rows) {
                                    try {
                                        string id=Convert.ToString(m["PNPDeviceID"]);
                                        if(String.IsNullOrEmpty(id))continue;
                                        string name=Convert.ToString(m["Name"]);
                                        string cls=Convert.ToString(m["PNPClass"]);
                                        if(id.StartsWith("PCI\\",StringComparison.OrdinalIgnoreCase)&&!String.IsNullOrWhiteSpace(name))pnpNames[id]=name;
                                        if(String.Equals(cls,"Mouse",StringComparison.OrdinalIgnoreCase)||String.Equals(cls,"Keyboard",StringComparison.OrdinalIgnoreCase)) {
                                            string controller=FindPciParent(id);
                                            if(controller!=null) {
                                                string label=String.IsNullOrWhiteSpace(name)?cls:name;
                                                string previous;
                                                inputCache.TryGetValue(controller,out previous);
                                                if(String.IsNullOrEmpty(previous))inputCache[controller]=label;
                                                else if(!previous.Split(new string[]{"; "},StringSplitOptions.None).Contains(label,StringComparer.OrdinalIgnoreCase))inputCache[controller]=previous+"; "+label;
                                            }
                                        }
                                    } finally { m.Dispose(); }
                                }
                            }
                        }
                    } catch(Exception ex) {
                        err="PnP friendly-name lookup unavailable ("+ex.GetType().Name+"). ";
                    }
                    // VideoController gives the cleanest source name for GPUs.
                    try {
                        using(ManagementObjectSearcher q=new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController")) {
                            using(ManagementObjectCollection rows=q.Get()) {
                                foreach(ManagementObject m in rows) {
                                    try {
                                        string id=Convert.ToString(m["PNPDeviceID"]);
                                        string name=Convert.ToString(m["Name"]);
                                        if(!String.IsNullOrWhiteSpace(id)&&!String.IsNullOrWhiteSpace(name))videoNames[id]=name;
                                    } finally { m.Dispose(); }
                                }
                            }
                        }
                    } catch { }
                    nameError=err??"";
                    pnpCache=pnpNames;videoCache=videoNames;
                }
                pnpNames=pnpCache;videoNames=videoCache;err=nameError.Length>0?nameError:null;
            }
        }
        // called once after start-up so the Interrupt affinity page does not wait for WMI
        public static void Prewarm(){ try{ Dictionary<string,string> a,b; string e; EnsureNames(false,out a,out b,out e); }catch{} }
        // worker thread: reads every PCI device. Touches no controls.
        string CollectDevices(List<DeviceRow> into,bool refreshNames)
        {
            Dictionary<string,HardwareInfo> hardware=ReadPciHardwareMaximums();
            Dictionary<string,string> pnpNames,videoNames; string scanError;
            EnsureNames(refreshNames,out pnpNames,out videoNames,out scanError);
            try {
                List<Tuple<string,string,string>> pnpRows=new List<Tuple<string,string,string>>();
                using(RegistryKey pciRoot=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI",false)) {
                    if(pciRoot!=null) {
                        foreach(string hardwareId in pciRoot.GetSubKeyNames()) {
                            using(RegistryKey hardwareKey=pciRoot.OpenSubKey(hardwareId,false)) {
                                if(hardwareKey==null)continue;
                                foreach(string instanceName in hardwareKey.GetSubKeyNames()) {
                                    using(RegistryKey instance=hardwareKey.OpenSubKey(instanceName,false)) {
                                        if(instance==null)continue;
                                        string id=@"PCI\"+hardwareId+@"\"+instanceName;
                                        string name=Convert.ToString(instance.GetValue("FriendlyName",instance.GetValue("DeviceDesc",hardwareId)));
                                        string location=Convert.ToString(instance.GetValue("LocationInformation",""));
                                        if(!String.IsNullOrEmpty(id))pnpRows.Add(Tuple.Create(name,id,location));
                                    }
                                }
                            }
                        }
                    }
                }
                // WMI enumeration is a fallback if the PCI registry cannot be read.
                if(pnpRows.Count==0) {
                    foreach(KeyValuePair<string,string> item in pnpNames)
                        pnpRows.Add(Tuple.Create(item.Value,item.Key,""));
                }
                foreach(Tuple<string,string,string> row in pnpRows) {
                    string id=row.Item2;if(String.IsNullOrEmpty(id))continue;
                    string p=@"SYSTEM\CurrentControlSet\Enum\"+id+@"\Device Parameters\Interrupt Management";
                    bool on=false;int lim=0,pol=0,priority=0;
                    try{using(RegistryKey k=Registry.LocalMachine.OpenSubKey(p+@"\MessageSignaledInterruptProperties",false)){if(k!=null){on=Convert.ToInt32(k.GetValue("MSISupported",0))==1;lim=Convert.ToInt32(k.GetValue("MessageNumberLimit",0));}}}catch{}
                    try{using(RegistryKey k=Registry.LocalMachine.OpenSubKey(p+@"\Affinity Policy",false)){if(k!=null){pol=Convert.ToInt32(k.GetValue("DevicePolicy",0));priority=Convert.ToInt32(k.GetValue("DevicePriority",0));}}}catch{}
                    string rawName=videoNames.ContainsKey(id)?videoNames[id]:(pnpNames.ContainsKey(id)?pnpNames[id]:row.Item1);
                    DeviceRow d=new DeviceRow();d.Name=SimplifyDeviceName(rawName);d.Id=id;d.Path=p;d.Msi=on;d.Limit=lim;d.Policy=pol;d.Priority=priority;
                    string[] compatible=null;
                    try{using(RegistryKey k=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\"+id,false)){if(k!=null)compatible=k.GetValue("CompatibleIDs") as string[];}}catch{}
                    lock(nameLock){string inputs;if(inputCache.TryGetValue(id,out inputs))d.InputDevices=inputs;}
                    d.IsImportant=Important(rawName)||IsUsbController(rawName,compatible)||!String.IsNullOrEmpty(d.InputDevices);
                    HardwareInfo hw;
                    if(hardware.TryGetValue(id,out hw)) {
                        d.HardwareMax=hw.ReportedMax;d.HardwareMsix=hw.Msix;d.HardwareMaxKnown=hw.Verified;
                        d.HardwareStatus=hw.Status;
                        if(hw.Verified)d.HardwareEligible=true;
                    } else d.HardwareStatus="No verified Windows PCI interrupt maximum";
                    into.Add(d);
                }
            } catch(Exception ex) {
                scanError+="Device scan failed ("+ex.GetType().Name+"): "+ex.Message;
            }
            return scanError;
        }
        // UI thread: puts the scanned devices in the grid
        void FillGrid(string scanError)
        {
            DeviceRow prior=Selected(); string selectedId=prior==null?null:prior.Id;
            devices=scanned;lastScanError=scanError;grid.Rows.Clear();
            int verified=0,eligible=0;
            foreach(DeviceRow d in devices) {
                if(showAll!=null&&!showAll.Checked&&!d.IsImportant)continue;
                string query=filter==null?"":filter.Text.Trim();if(query.Length>0&&(d.Name+" "+d.Id+" "+d.InputDevices).IndexOf(query,StringComparison.OrdinalIgnoreCase)<0)continue;   // bridges, SMBus, etc. hidden unless asked
                if(d.HardwareMaxKnown)verified++;
                if(d.HardwareEligible)eligible++;
                string maxText=d.HardwareMax>0?(d.HardwareMaxKnown?d.HardwareMax.ToString():d.HardwareMax+" (unverified)"):"—";
                string policyText=d.Policy>=0&&d.Policy<6?new string[]{"Default","All close","One close","All CPUs","Specified","Spread"}[d.Policy]:"Default";
                string supportText=d.HardwareMaxKnown?(d.HardwareMsix?"MSI-X verified":"MSI verified"):(d.HardwareStatus.IndexOf("line-based",StringComparison.OrdinalIgnoreCase)>=0?"Line only":"Unverified");
                int n=grid.Rows.Add(d.Name,d.Msi?"On":"Off",d.Limit>0?d.Limit.ToString():"Default",maxText,policyText,supportText,d.InputDevices??"—");
                grid.Rows[n].Tag=d;
                if(!String.IsNullOrEmpty(d.InputDevices)){grid.Rows[n].Cells[6].ToolTipText=d.InputDevices+"\nThese devices share the controller interrupt.";}
                grid.Rows[n].Cells[4].ToolTipText="Interrupt priority: "+PriorityText(d.Priority);
            }
            int gridHeight=grid.ColumnHeadersHeight+4;
            foreach(DataGridViewRow row in grid.Rows)gridHeight+=row.Height;
            grid.Height=Math.Max(238,gridHeight);
            grid.Width=content.ClientSize.Width;
            editCard.Location=new Point(0,grid.Bottom+16);
            content.PerformLayout();
            if(!String.IsNullOrEmpty(scanError))
                info.Text=devices.Count+" devices loaded · "+eligible+" safe-max eligible · "+scanError.Trim();
            else if(devices.Count==0)
                info.Text="No PCI devices found.";
            else if(grid.Rows.Count==0)
                info.Text="No matching devices. Clear search or show all PCI devices.";
            else
                info.Text=devices.Count+" devices · "+verified+" verified limits · "+eligible+" safe-max eligible";
            if(grid.Rows.Count>0){DataGridViewRow target=grid.Rows[0];foreach(DataGridViewRow r in grid.Rows){DeviceRow item=r.Tag as DeviceRow;if(item!=null&&item.Id==selectedId){target=r;break;}}grid.ClearSelection();grid.CurrentCell=target.Cells[0];target.Selected=true;LoadSelected();}
            if(pendingMsg!=null){info.Text=pendingMsg;pendingMsg=null;}
        }
        void SetVerifiedMaximums()
        {
            if(!Admin()){RequireAdmin(this);return;}
            List<DeviceRow> targets=devices.Where(d=>d.HardwareEligible).ToList();
            int skipped=devices.Count-targets.Count;
            if(targets.Count==0){info.Text="No verified hardware maximum available · no changes made.";return;}
            if(MessageBox.Show(this,"Set MessageNumberLimit to the verified hardware maximum for "+targets.Count+" device(s)?\n\nOnly devices with an unambiguous hardware-reported maximum are included. Windows PCI hardware properties are used for every supported PCI device; devices without a verified hardware maximum are skipped. MSI/MSI-X will NOT be enabled, and CPU affinity will NOT be changed. A reboot may be required.","Confirm verified maximum",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
            int changed=0,unchanged=0,failed=0;
            foreach(DeviceRow d in targets){
                if(d.HardwareMax==d.Limit){unchanged++;continue;}
                try{
                    using(RegistryKey k=Registry.LocalMachine.CreateSubKey(d.Path+@"\MessageSignaledInterruptProperties")){
                        if(k==null){skipped++;continue;}
                        BackupValue("MSI-"+Safe(d.Id),k,"MessageNumberLimit");
                        k.SetValue("MessageNumberLimit",d.HardwareMax,RegistryValueKind.DWord);
                    }
                    changed++;
                }catch{failed++;}
            }
            pendingMsg="Safe max · "+changed+" updated · "+unchanged+" unchanged · "+skipped+" skipped · "+failed+" failed";
            Scan();
        }
        static string PriorityText(int p){return p==1?"Low":p==2?"Normal":p==3?"High":"Default";}
        DeviceRow Selected(){return grid.SelectedRows.Count>0?grid.SelectedRows[0].Tag as DeviceRow:null;}
        void LoadSelected()
        {
            DeviceRow d=Selected();if(d==null)return;
            loading=true; try {
            msi.Checked=d.Msi;limit.Value=Math.Max(1,Math.Min(2048,d.Limit>0?d.Limit:1));policy.SelectedIndex=Math.Max(0,Math.Min(5,d.Policy));
            info.Text=d.Name+" · "+d.HardwareStatus+" · priority "+PriorityText(d.Priority)+(String.IsNullOrEmpty(d.InputDevices)?"":"\nConnected input: "+d.InputDevices);
            for(int i=0;i<cpus.Items.Count;i++)cpus.SetItemChecked(i,false);
            try{using(RegistryKey k=Registry.LocalMachine.OpenSubKey(d.Path+@"\Affinity Policy",false)){object mask=k==null?null:k.GetValue("AssignmentSetOverride");byte[] b=mask as byte[];if(mask is int)b=BitConverter.GetBytes((int)mask);else if(mask is long)b=BitConverter.GetBytes((long)mask);if(b!=null)for(int i=0;i<cpus.Items.Count&&i<b.Length*8;i++)cpus.SetItemChecked(i,((b[i/8]>>(i%8))&1)!=0);}}catch{}
            } finally { loading=false; }
        }
        void Apply()
        {
            DeviceRow d=Selected();if(d==null)return;if(!Admin()){RequireAdmin(this);return;}
            if(policy.SelectedIndex<0){MessageBox.Show(this,"Choose a CPU policy.");return;}
            if(policy.SelectedIndex==4 && cpus.CheckedCount==0){MessageBox.Show(this,"Choose at least one CPU for Specified processors.");return;}
            if(msi.Checked && !d.Msi && MessageBox.Show(this,"This driver currently does not report MSI as enabled. Forcing MSI can cause a device to stop working if its driver or hardware does not support it. Continue?","MSI compatibility warning",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
            try{
                int n=(int)limit.Value;
                bool changeMsi=msi.Checked!=d.Msi, changeLimit=n!=(d.Limit>0?d.Limit:1);
                if(changeLimit){
                    if(d.HardwareMaxKnown&&!ValidHardwareMaximum(n,d.HardwareMsix))throw new InvalidOperationException("Invalid MSI message limit.");
                    if(d.HardwareMaxKnown&&n>d.HardwareMax)throw new InvalidOperationException("The selected limit exceeds the verified hardware maximum.");
                    if(!d.HardwareMaxKnown&&!ValidHardwareMaximum(n,false))throw new InvalidOperationException("Unverified MSI limits must be 1, 2, 4, 8 or 16.");
                }
                if(changeMsi||changeLimit)using(RegistryKey k=Registry.LocalMachine.CreateSubKey(d.Path+@"\MessageSignaledInterruptProperties")){
                    if(changeMsi){BackupValue("MSI-"+Safe(d.Id),k,"MSISupported");k.SetValue("MSISupported",msi.Checked?1:0,RegistryValueKind.DWord);}
                    if(changeLimit){BackupValue("MSI-"+Safe(d.Id),k,"MessageNumberLimit");k.SetValue("MessageNumberLimit",n,RegistryValueKind.DWord);}
                }
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(d.Path+@"\Affinity Policy")){
                    BackupValue("IRQ-"+Safe(d.Id),k,"DevicePolicy");BackupValue("IRQ-"+Safe(d.Id),k,"AssignmentSetOverride");
                    int pol=policy.SelectedIndex;k.SetValue("DevicePolicy",pol,RegistryValueKind.DWord);
                    if(pol==4){byte[] b=new byte[8];bool any=false;for(int i=0;i<cpus.Items.Count&&i<64;i++)if(cpus.GetItemChecked(i)){b[i/8]|=(byte)(1<<(i%8));any=true;}if(!any)throw new InvalidOperationException("Choose at least one CPU for Specified processors.");k.SetValue("AssignmentSetOverride",b,RegistryValueKind.Binary);}
                    else k.DeleteValue("AssignmentSetOverride",false);
                }
                pendingMsg="Saved for "+d.Name+" · restart Windows to apply";
                // network adapter: RSS (receive processing) follows the interrupt pin
                if(Regex.IsMatch(d.Name??"",@"(?i)Ethernet|Network|Realtek|Intel.*I2[0-9]{2}|Killer")){
                    try{string ps=Path.Combine(Path.Combine(Config.Root,"PUPPYTOOL"),"CuteOS-Network.ps1");
                        if(File.Exists(ps)){ProcessStartInfo si=new ProcessStartInfo("powershell.exe","-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \""+ps+"\" -RssPin");si.UseShellExecute=false;si.CreateNoWindow=true;using(Process p=Process.Start(si)){if(p.WaitForExit(30000)&&p.ExitCode==0)pendingMsg+=" · network RSS pin updated";}}}catch{}
                }
                Scan();
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Apply failed",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
        static string Safe(string s){using(System.Security.Cryptography.SHA256 h=System.Security.Cryptography.SHA256.Create()){byte[] b=h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s));return BitConverter.ToString(b).Replace("-","").Substring(0,16);}}
        void Restore()
        {
            DeviceRow d=Selected();if(d==null||!Admin()){RequireAdmin(this);return;}
            try{
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(d.Path+@"\MessageSignaledInterruptProperties")){RestoreValue("MSI-"+Safe(d.Id),k,"MSISupported");RestoreValue("MSI-"+Safe(d.Id),k,"MessageNumberLimit");}
                using(RegistryKey k=Registry.LocalMachine.CreateSubKey(d.Path+@"\Affinity Policy")){RestoreValue("IRQ-"+Safe(d.Id),k,"DevicePolicy");RestoreValue("IRQ-"+Safe(d.Id),k,"AssignmentSetOverride");}
                pendingMsg="Restored for "+d.Name+" · restart device or Windows to apply"; Scan();
            }catch(Exception ex){MessageBox.Show(this,ex.Message,"Restore failed",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
    }
}
