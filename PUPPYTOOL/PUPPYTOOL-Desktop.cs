// PUPPYTOOL-Desktop.cs - desktop icon layout saver (C# 5).
// Reads and sets icon positions through Explorer's documented IFolderView interface (the same one the desktop uses).
// No injection, no memory reads in another program, nothing touches a game.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

static class DesktopLayout
{
    [StructLayout(LayoutKind.Sequential)] public struct PT { public int X, Y; }
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj); }
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellWindows
    {
        void d0(); void d1(); void d2(); void d3();    // IDispatch
        void get_Count(); void Item(); void NewEnum(); void Register(); void RegisterPending(); void Revoke(); void OnNavigate(); void OnActivated();
        [PreserveSig] int FindWindowSW(ref object loc, ref object locRoot, int swClass, out int hwnd, int options, [MarshalAs(UnmanagedType.IDispatch)] out object disp);
    }
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB();
        void BrowseObject(); void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }
    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        void GetCurrentViewMode(); void SetCurrentViewMode();
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        void Items(); void GetSelectionMarkedItem(); void GetFocusedItem();
        [PreserveSig] int GetItemPosition(IntPtr pidl, out PT pt);
        void GetSpacing(); void GetDefaultSpacing(); void GetAutoArrange(); void SelectItem();
        [PreserveSig] int SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] pidls, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] PT[] pts, uint flags);
    }
    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder { }
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { void BindToHandler(); void GetParent(); [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name); }
    [DllImport("shell32.dll")] static extern int SHCreateItemWithParent(IntPtr pidlParent, IShellFolder psf, IntPtr pidl, ref Guid riid, out IntPtr ppv);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);

    static IFolderView View(out object keep)
    {
        keep = null;
        object sw = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
        IShellWindows shells = (IShellWindows)sw; object loc = 0, root = null; int hwnd; object disp;
        if (shells.FindWindowSW(ref loc, ref root, 8, out hwnd, 1, out disp) != 0 || disp == null) return null;   // SWC_DESKTOP, SWFO_NEEDDISPATCH
        IServiceProvider sp = (IServiceProvider)disp; Guid top = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), ib = new Guid("000214E2-0000-0000-C000-000000000046"); IntPtr pb;
        if (sp.QueryService(ref top, ref ib, out pb) != 0 || pb == IntPtr.Zero) return null;
        IShellBrowser b = (IShellBrowser)Marshal.GetObjectForIUnknown(pb); object view;
        if (b.QueryActiveShellView(out view) != 0 || view == null) return null;
        keep = view; return (IFolderView)view;
    }
    static string NameOf(IShellFolder folder, IntPtr pidl)
    {
        Guid iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"); IntPtr p;
        if (SHCreateItemWithParent(IntPtr.Zero, folder, pidl, ref iid, out p) != 0 || p == IntPtr.Zero) return "";
        try { IShellItem si = (IShellItem)Marshal.GetObjectForIUnknown(p); IntPtr n; if (si.GetDisplayName(0x80018001, out n) != 0 || n == IntPtr.Zero) return ""; string s = Marshal.PtrToStringUni(n); CoTaskMemFree(n); return s; }
        finally { Marshal.Release(p); }
    }
    public static string Dir { get { return Path.Combine(Config.Root, "desktop-layouts"); } }
    public static string Res() { Rectangle b = SystemInformation.VirtualScreen; return b.Width + "x" + b.Height; }
    static string SafeName(string n) { foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_'); return n.Trim(); }
    public static List<string> Names() { List<string> l = new List<string>(); try { if (Directory.Exists(Dir)) foreach (string f in Directory.GetFiles(Dir, "*.txt")) l.Add(Path.GetFileNameWithoutExtension(f)); } catch { } l.Sort(StringComparer.OrdinalIgnoreCase); return l; }
    public static bool Exists(string name) { return File.Exists(Path.Combine(Dir, SafeName(name) + ".txt")); }
    public static void Delete(string name) { try { File.Delete(Path.Combine(Dir, SafeName(name) + ".txt")); } catch { } }
    public static string Info(string name)
    {
        try { string[] l = File.ReadAllLines(Path.Combine(Dir, SafeName(name) + ".txt")); return (l.Length > 0 && l[0].StartsWith("#") ? l[0].Substring(1) : "") + ", " + Math.Max(0, l.Length - 1) + " icons"; } catch { return ""; }
    }
    // returns the number of icons saved, or -1 when Explorer's desktop could not be reached
    public static int Save(string name)
    {
        object keep = null; try { IFolderView v = View(out keep); if (v == null) return -1;
            Guid sf = new Guid("000214E6-0000-0000-C000-000000000046"); IntPtr pf; if (v.GetFolder(ref sf, out pf) != 0) return -1; IShellFolder folder = (IShellFolder)Marshal.GetObjectForIUnknown(pf);
            int n; if (v.ItemCount(2, out n) != 0) return -1; List<string> lines = new List<string>(); lines.Add("#" + Res());
            for (int i = 0; i < n; i++)
            {
                IntPtr pidl; if (v.Item(i, out pidl) != 0) continue;
                try { PT pt; string nm = NameOf(folder, pidl); if (nm.Length > 0 && v.GetItemPosition(pidl, out pt) == 0) lines.Add(nm.Replace("|", "") + "|" + pt.X + "|" + pt.Y); }
                finally { CoTaskMemFree(pidl); }
            }
            Directory.CreateDirectory(Dir); File.WriteAllLines(Path.Combine(Dir, SafeName(name) + ".txt"), lines.ToArray()); return lines.Count - 1; }
        catch { return -1; }
    }
    // returns the number of icons moved, or -1
    public static int Restore(string name)
    {
        string file = Path.Combine(Dir, SafeName(name) + ".txt"); if (!File.Exists(file)) return -1;
        Dictionary<string, PT> saved = new Dictionary<string, PT>(StringComparer.OrdinalIgnoreCase);
        foreach (string l in File.ReadAllLines(file)) { if (l.StartsWith("#")) continue; string[] p = l.Split('|'); int x, y; if (p.Length == 3 && int.TryParse(p[1], out x) && int.TryParse(p[2], out y)) { PT pt = new PT(); pt.X = x; pt.Y = y; saved[p[0]] = pt; } }
        object keep = null; List<IntPtr> pidls = new List<IntPtr>(); List<PT> pts = new List<PT>();
        try
        {
            IFolderView v = View(out keep); if (v == null) return -1;
            Guid sf = new Guid("000214E6-0000-0000-C000-000000000046"); IntPtr pf; if (v.GetFolder(ref sf, out pf) != 0) return -1; IShellFolder folder = (IShellFolder)Marshal.GetObjectForIUnknown(pf);
            int n; if (v.ItemCount(2, out n) != 0) return -1;
            for (int i = 0; i < n; i++)
            {
                IntPtr pidl; if (v.Item(i, out pidl) != 0) continue; PT want;
                if (saved.TryGetValue(NameOf(folder, pidl), out want)) { pidls.Add(pidl); pts.Add(want); } else CoTaskMemFree(pidl);
            }
            if (pidls.Count == 0) return 0;
            return v.SelectAndPositionItems((uint)pidls.Count, pidls.ToArray(), pts.ToArray(), 0x80) == 0 ? pidls.Count : -1;   // SVSI_POSITIONITEM
        }
        catch { return -1; }
        finally { foreach (IntPtr p in pidls) CoTaskMemFree(p); }
    }

    // ---- optional automatic behaviour
    static string FlagFile { get { return Path.Combine(Config.Root, "desktop-auto.txt"); } }
    public static bool Auto { get { return File.Exists(FlagFile); } set { try { if (value) { Directory.CreateDirectory(Config.Root); File.WriteAllText(FlagFile, "1"); } else File.Delete(FlagFile); } catch { } } }
    static Timer timer; static DateTime quietUntil = DateTime.MinValue; static Func<bool> game;
    public static void Start(Func<bool> gameActive)
    {
        game = gameActive; if (timer != null) return;
        timer = new Timer(); timer.Interval = 300000;   // every 5 minutes while the resolution is stable
        timer.Tick += delegate { try { if (Auto && DateTime.Now > quietUntil && !(game != null && game())) Save("auto-" + Res()); } catch { } };
        timer.Start();
        try { SystemEvents.DisplaySettingsChanged += delegate { quietUntil = DateTime.Now.AddSeconds(90); Delayed(4000, delegate { if (Auto && !(game != null && game()) && Exists("auto-" + Res())) Restore("auto-" + Res()); }); }; } catch { }
    }
    public static void Delayed(int ms, MethodInvoker a) { Timer t = new Timer(); t.Interval = ms; t.Tick += delegate { t.Stop(); t.Dispose(); try { a(); } catch { } }; t.Start(); }
    // around a game: save the layout when it starts, put it back a few seconds after it ends
    public static void GameStarting() { if (Auto) { Save("before-game"); } }
    public static void GameEnded() { if (Auto && Exists("before-game")) Delayed(5000, delegate { Restore("before-game"); }); }
}

class DesktopIconsPage : ToolPage
{
    readonly RowList list; readonly PInput name; readonly VButton auto;
    public DesktopIconsPage()
    {
        FlowCard c = Flow.Card("Saved layouts");
        list = new RowList(new string[] { "Layout", "Saved with" }, new int[] { 0, 220 }); list.EmptyText = "No layouts saved yet."; c.Add(190, list);
        c.Add(46, Shell.Button("Put the selected layout back", true, delegate { RowItem it = list.Selected; if (it == null) { Say("Select a layout first."); return; } int n = DesktopLayout.Restore((string)it.Tag); Say(n < 0 ? "Could not reach the desktop." : n + " icons moved back."); }),
            Shell.Button("Delete", false, delegate { RowItem it = list.Selected; if (it != null) { DesktopLayout.Delete((string)it.Tag); Fill(); } }));
        name = new PInput(null, "My layout", 0, 0, 100, 38, false); name.Cue = "Name";
        c.Add(44, name, Shell.Button("Save the icons as they are now", false, delegate { string n = name.Text.Trim(); if (n.Length == 0) { Say("Type a name first."); return; } int k = DesktopLayout.Save(n); Say(k < 0 ? "Could not reach the desktop (Explorer must be running)." : "Saved " + k + " icon positions as " + n + "."); Fill(); }));
        FlowCard a = Flow.Card("Automatic");
        auto = new VButton(); auto.Text = "Keep icons in place"; auto.Sub = "after a game or a resolution change"; auto.Toggle = true; auto.On = DesktopLayout.Auto; auto.Click += delegate { DesktopLayout.Auto = !DesktopLayout.Auto; auto.On = DesktopLayout.Auto; auto.Invalidate(); };
        a.Add(64, auto);
        a.Add(70, LookUi.Note("When on: the layout is saved when a game starts and put back a few seconds after it ends, and a layout is remembered for each resolution (saved every 5 minutes while the resolution is steady, put back after you change it). Icons added after saving are left where Windows put them."));
        Flow.Card("Result").Add(30, Status); Finish(); Fill();
    }
    void Fill() { List<RowItem> rows = new List<RowItem>(); foreach (string n in DesktopLayout.Names()) rows.Add(new RowItem(n, n, DesktopLayout.Info(n))); list.SetItems(rows); }
}
