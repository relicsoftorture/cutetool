// PUPPYTOOL-FileTools.cs - file tools as pages (C# 5): hash, unblock, bulk rename, images, file locks, move and link,
// folder views and navigation pane, right-click menu entries, space map, duplicate finder.
// Only documented Windows features: Restart Manager, alternate data streams, junctions, shell registry verbs, the image codecs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// ---- shared base: a scrolling page with a status line and a UI-thread post
class ToolPage : Panel
{
    protected readonly FlowPage Flow = new FlowPage();
    protected readonly Label Status = LookUi.Note("");
    protected ToolPage() { BackColor = Theme.Bg; Controls.Add(Flow); }
    protected void Say(string s) { Status.Text = s; }
    protected void Post(MethodInvoker a)
    {
        try
        {
            if (IsDisposed) return;
            if (IsHandleCreated) { BeginInvoke(a); return; }
            EventHandler h = null; h = delegate { HandleCreated -= h; try { BeginInvoke(a); } catch { } };   // the page is not on screen yet: run it once it is
            HandleCreated += h;
        }
        catch { }
    }
    protected void Run(MethodInvoker work) { Thread t = new Thread(delegate() { try { work(); } catch (Exception e) { Post(delegate { Say("Failed: " + e.Message); }); } }); t.IsBackground = true; t.Start(); }
    protected void Finish()
    {
        // the card that only holds the result line takes no room while there is nothing to say
        FlowCard c = Status.Parent as FlowCard; if (c != null && c.Controls.Count == 1) { c.SetShown(Status.Text.Length > 0); Status.TextChanged += delegate { bool on = Status.Text.Length > 0; if (on == c.Hidden) { c.SetShown(on); Flow.Relayout(); } }; }
        Flow.Relayout();
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Flow.SetBounds(0, 0, Width, Height); }
    public static string FileLabel(long bytes) { string[] u = new string[] { "B", "KB", "MB", "GB", "TB" }; double v = bytes; int i = 0; while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; } return v.ToString(i == 0 ? "0" : "0.0") + " " + u[i]; }
    // pick files / a folder
    public static string[] PickFiles(string filter) { using (OpenFileDialog d = new OpenFileDialog()) { d.Multiselect = true; d.Filter = filter; return d.ShowDialog() == DialogResult.OK ? d.FileNames : new string[0]; } }
    public static string PickFolder() { using (FolderBrowserDialog d = new FolderBrowserDialog()) return d.ShowDialog() == DialogResult.OK ? d.SelectedPath : null; }
}

// ---- never act on a game: used by every tool that ends or changes another program
static class GameGuard
{
    static readonly string[] Libs = new string[] { @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\xboxgames\", @"\gog galaxy\games\", @"\gog games\", @"\ea games\", @"\ubisoft game launcher\games\" };
    public static bool IsGame(int pid)
    {
        try
        {
            string path = GameDetect.PathOf(pid).ToLowerInvariant(); if (path.Length == 0) return false;
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.StartsWith("easyanticheat") || name.StartsWith("vgc") || name.StartsWith("vanguard") || name.StartsWith("beservice") || name.StartsWith("battleye")) return true;
            foreach (string l in Libs) if (path.Contains(l)) return true;
            foreach (string g in Config.Load().Games) if (string.Equals(g, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        catch { }
        return false;
    }
}

// =====================================================================  hash and unblock (C7, C8)
class HashPage : ToolPage
{
    readonly RowList files; readonly PInput expect; readonly Label result = LookUi.Note("");
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DeleteFileW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFileAttributesW(string name);
    public HashPage()
    {
        AllowDrop = true; DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object s, DragEventArgs e) { AddFiles((string[])e.Data.GetData(DataFormats.FileDrop)); };
        files = new RowList(new string[] { "File", "Size", "Blocked" }, new int[] { 0, 100, 90 }); files.EmptyText = "Drop files here or press Add files.";
        FlowCard c = Flow.Card("Files");
        c.Add(240, files);
        c.Add(46, Shell.Button("Add files...", true, delegate { AddFiles(PickFiles("All files|*.*")); }), Shell.Button("Clear list", false, delegate { files.SetItems(new RowItem[0]); }));
        FlowCard h = Flow.Card("Check a download");
        expect = new PInput(null, "", 0, 0, 100, 38, false); expect.Cue = "Paste the hash the download page shows";
        h.Add(44, expect, Shell.Button("Check selected file", true, delegate { Check(); }));
        h.Add(46, Shell.Button("Show SHA-256, SHA-1 and MD5", false, delegate { ShowHashes(); }));
        h.Add(60, result);
        FlowCard u = Flow.Card("Unblock downloads");
        u.Add(46, Shell.Button("Unblock the files in the list", false, delegate { Unblock(); }), Shell.Button("Unblock a whole folder...", false, delegate { UnblockFolder(); }));
        u.Add(30, LookUi.Note("Removes the \"downloaded from the internet\" mark (Zone.Identifier) so scripts and DLLs stop being refused. Only unblock files you trust."));
        Flow.Card("Result").Add(30, Status); Finish();
    }
    // the mark is an alternate data stream; File.Exists refuses paths with ':' so ask Windows directly
    internal static bool Blocked(string f) { try { return GetFileAttributesW(f + ":Zone.Identifier") != 0xFFFFFFFF; } catch { return false; } }
    internal static bool UnblockFile(string f) { return Blocked(f) && DeleteFileW(f + ":Zone.Identifier"); }
    void AddFiles(string[] fs)
    {
        List<RowItem> rows = new List<RowItem>(files.Items);
        foreach (string f in fs) { if (!File.Exists(f)) continue; bool dup = false; foreach (RowItem r in rows) if ((string)r.Tag == f) dup = true; if (dup) continue; rows.Add(new RowItem(f, Path.GetFileName(f), FileLabel(new FileInfo(f).Length), Blocked(f) ? "yes" : "no")); }
        files.SetItems(rows);
    }
    internal static string Hash(string file, HashAlgorithm a) { using (FileStream s = File.OpenRead(file)) { byte[] h = a.ComputeHash(s); StringBuilder sb = new StringBuilder(); foreach (byte b in h) sb.Append(b.ToString("x2")); return sb.ToString(); } }
    void Check()
    {
        RowItem r = files.Selected; if (r == null) { result.Text = "Select a file in the list first."; return; }
        string want = expect.Text.Trim().ToLowerInvariant().Replace(" ", ""); if (want.Length == 0) { result.Text = "Paste the expected hash first."; return; }
        string f = (string)r.Tag; result.Text = "Calculating...";
        Run(delegate
        {
            HashAlgorithm a = want.Length == 32 ? (HashAlgorithm)MD5.Create() : want.Length == 40 ? (HashAlgorithm)SHA1.Create() : want.Length == 128 ? (HashAlgorithm)SHA512.Create() : (HashAlgorithm)SHA256.Create();
            string got = Hash(f, a);
            Post(delegate { result.Text = got == want ? "Match. The file is exactly what the publisher published." : "DOES NOT MATCH. Do not run this file.\r\nExpected " + want + "\r\nCalculated " + got; });
        });
    }
    void ShowHashes()
    {
        RowItem r = files.Selected; if (r == null) { result.Text = "Select a file in the list first."; return; }
        string f = (string)r.Tag; result.Text = "Calculating...";
        Run(delegate { string a = Hash(f, SHA256.Create()), b = Hash(f, SHA1.Create()), c = Hash(f, MD5.Create()); Post(delegate { result.Text = "SHA-256  " + a + "\r\nSHA-1    " + b + "\r\nMD5      " + c; }); });
    }
    void Unblock()
    {
        int n = 0; foreach (RowItem r in files.Items) { string f = (string)r.Tag; if (UnblockFile(f)) { n++; r.Cells[2] = "no"; } }
        files.Invalidate(); Say(n + " files unblocked.");
    }
    void UnblockFolder()
    {
        string d = PickFolder(); if (d == null) return; Say("Working...");
        Run(delegate { int n = 0; try { foreach (string f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) if (UnblockFile(f)) n++; } catch { } Post(delegate { Say(n + " files unblocked in that folder."); }); });
    }
}

// =====================================================================  bulk rename (C5)
class RenamePage : ToolPage
{
    readonly RowList list; readonly PInput find, repl, prefix, suffix, start; PSeg caseSeg; VButton regexSw, numberSw; List<string> paths = new List<string>(); List<KeyValuePair<string, string>> undo = new List<KeyValuePair<string, string>>();
    public RenamePage()
    {
        AllowDrop = true; DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object s, DragEventArgs e) { Add((string[])e.Data.GetData(DataFormats.FileDrop)); };
        list = new RowList(new string[] { "Before", "After" }, new int[] { 0, 0 }); list.EmptyText = "Drop files here or press Add files.";
        FlowCard c = Flow.Card("Files");
        c.Add(260, list);
        c.Add(46, Shell.Button("Add files...", true, delegate { Add(PickFiles("All files|*.*")); }), Shell.Button("Add a folder's files...", false, delegate { string d = PickFolder(); if (d != null) Add(Directory.GetFiles(d)); }), Shell.Button("Clear", false, delegate { paths.Clear(); Preview(); }));
        FlowCard r = Flow.Card("Rules");
        find = new PInput(null, "", 0, 0, 100, 38, false); find.Cue = "Find"; repl = new PInput(null, "", 0, 0, 100, 38, false); repl.Cue = "Replace with";
        r.Add(44, find, repl);
        regexSw = new VButton(); regexSw.Text = "Regular expression"; regexSw.Sub = "Find is a pattern, Replace can use $1"; regexSw.Toggle = true; regexSw.Click += delegate { regexSw.On = !regexSw.On; regexSw.Invalidate(); Preview(); };
        r.Add(52, regexSw);
        prefix = new PInput(null, "", 0, 0, 100, 38, false); prefix.Cue = "Add before the name"; suffix = new PInput(null, "", 0, 0, 100, 38, false); suffix.Cue = "Add after the name (before .ext)";
        r.Add(44, prefix, suffix);
        caseSeg = new PSeg(null, new string[] { "Keep case", "lower", "UPPER", "Title Case" }, 0, 0, 0, 100); caseSeg.Changed += delegate { Preview(); };
        r.Add(38, caseSeg);
        numberSw = new VButton(); numberSw.Text = "Number the files"; numberSw.Sub = "adds 001, 002 ... after the name"; numberSw.Toggle = true; numberSw.Click += delegate { numberSw.On = !numberSw.On; numberSw.Invalidate(); Preview(); };
        start = new PInput(null, "1", 0, 0, 100, 38, false); start.Cue = "Start at";
        r.Add(52, numberSw, start);
        foreach (PInput p in new PInput[] { find, repl, prefix, suffix, start }) p.Box.TextChanged += delegate { Preview(); };
        r.Add(46, Shell.Button("Rename now", true, delegate { Do(); }), Shell.Button("Undo last rename", false, delegate { Undo(); }));
        Flow.Card("Result").Add(30, Status); Finish();
    }
    void Add(string[] fs) { foreach (string f in fs) if (File.Exists(f) && !paths.Contains(f)) paths.Add(f); Preview(); }
    string NewName(string f, int index)
    {
        string name = Path.GetFileNameWithoutExtension(f), ext = Path.GetExtension(f);
        try
        {
            if (find.Text.Length > 0) name = regexSw.On ? Regex.Replace(name, find.Text, repl.Text) : name.Replace(find.Text, repl.Text);
        }
        catch { }
        name = prefix.Text + name + suffix.Text;
        if (numberSw.On) { int s; if (!int.TryParse(start.Text, out s)) s = 1; name += (s + index).ToString("000"); }
        if (caseSeg.Selected == 1) name = name.ToLowerInvariant(); else if (caseSeg.Selected == 2) name = name.ToUpperInvariant();
        else if (caseSeg.Selected == 3) name = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch.ToString(), "");
        return name + ext;
    }
    void Preview()
    {
        List<RowItem> rows = new List<RowItem>();
        for (int i = 0; i < paths.Count; i++) { string nn = NewName(paths[i], i); rows.Add(new RowItem(paths[i], Path.GetFileName(paths[i]), nn == Path.GetFileName(paths[i]) ? "(unchanged)" : nn)); }
        list.SetItems(rows);
    }
    void Do()
    {
        undo.Clear(); int n = 0, bad = 0; List<string> done = new List<string>();
        for (int i = 0; i < paths.Count; i++)
        {
            string f = paths[i], nn = NewName(f, i), dest = Path.Combine(Path.GetDirectoryName(f), nn);
            if (nn == Path.GetFileName(f)) { done.Add(f); continue; }
            if (File.Exists(dest)) { bad++; done.Add(f); continue; }
            try { File.Move(f, dest); undo.Add(new KeyValuePair<string, string>(dest, f)); done.Add(dest); n++; } catch { bad++; done.Add(f); }
        }
        paths = done; Preview(); Say(n + " renamed" + (bad > 0 ? ", " + bad + " skipped (name already exists or the file is in use)" : "") + ".");
    }
    void Undo()
    {
        int n = 0; for (int i = undo.Count - 1; i >= 0; i--) { try { if (!File.Exists(undo[i].Value)) { File.Move(undo[i].Key, undo[i].Value); n++; } } catch { } }
        for (int i = 0; i < paths.Count; i++) foreach (KeyValuePair<string, string> u in undo) if (paths[i] == u.Key) paths[i] = u.Value;
        undo.Clear(); Preview(); Say(n + " files put back.");
    }
}

// =====================================================================  image quick actions (C6)
class ImagePage : ToolPage
{
    readonly RowList list; PSeg fmt, scale; VButton strip; readonly PInput maxw; PSeg sizeSeg;
    public ImagePage()
    {
        AllowDrop = true; DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object s, DragEventArgs e) { Add((string[])e.Data.GetData(DataFormats.FileDrop)); };
        list = new RowList(new string[] { "Image", "Size" }, new int[] { 0, 110 }); list.Boxes = true; list.EmptyText = "Drop images here or press Add images.";
        FlowCard c = Flow.Card("Images");
        c.Add(220, list);
        c.Add(46, Shell.Button("Add images...", true, delegate { Add(PickFiles("Images|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif")); }), Shell.Button("Clear", false, delegate { list.SetItems(new RowItem[0]); }));
        FlowCard o = Flow.Card("What to do");
        fmt = new PSeg(null, new string[] { "Keep format", "PNG", "JPG", "BMP", "TIFF" }, 0, 0, 0, 100); o.Add(38, fmt);
        sizeSeg = new PSeg(null, new string[] { "Original size", "Max 1920 wide", "Max 1280 wide", "Max 800 wide", "Custom" }, 0, 0, 0, 100); o.Add(38, sizeSeg);
        maxw = new PInput(null, "", 0, 0, 100, 38, false); maxw.Cue = "Custom maximum width in pixels"; o.Add(44, maxw);
        strip = new VButton(); strip.Text = "Remove metadata"; strip.Sub = "camera info, location and other tags are not copied"; strip.Toggle = true; strip.On = true; strip.Click += delegate { strip.On = !strip.On; strip.Invalidate(); }; o.Add(52, strip);
        o.Add(46, Shell.Button("Save copies next to the originals", true, delegate { Go(); }));
        o.Add(30, LookUi.Note("Originals are never changed; each result is saved as a new file with \"-cute\" added to its name. Re-saving always drops the metadata."));
        Flow.Card("Result").Add(30, Status); Finish();
    }
    void Add(string[] fs) { List<RowItem> rows = new List<RowItem>(list.Items); foreach (string f in fs) { if (!File.Exists(f)) continue; bool dup = false; foreach (RowItem r in rows) if ((string)r.Tag == f) dup = true; if (!dup) { RowItem ri = new RowItem(f, Path.GetFileName(f), FileLabel(new FileInfo(f).Length)); ri.Checked = true; rows.Add(ri); } } list.SetItems(rows); }
    void Go()
    {
        List<string> todo = new List<string>(); foreach (RowItem r in list.Items) if (r.Checked) todo.Add((string)r.Tag);
        if (todo.Count == 0) { Say("Tick at least one image."); return; }
        int widthCap = 0; if (sizeSeg.Selected == 1) widthCap = 1920; else if (sizeSeg.Selected == 2) widthCap = 1280; else if (sizeSeg.Selected == 3) widthCap = 800; else if (sizeSeg.Selected == 4) int.TryParse(maxw.Text.Trim(), out widthCap);
        int f = fmt.Selected; Say("Working...");
        Run(delegate
        {
            int ok = 0, bad = 0;
            foreach (string src in todo)
            {
                try
                {
                    using (Image img = Image.FromFile(src))
                    {
                        Image outImg = img; bool made = false;
                        if (widthCap > 0 && img.Width > widthCap) { int h = (int)Math.Round(img.Height * (widthCap / (double)img.Width)); Bitmap b = new Bitmap(widthCap, h); using (Graphics g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(img, 0, 0, widthCap, h); } outImg = b; made = true; }
                        else { Bitmap b = new Bitmap(img.Width, img.Height); using (Graphics g = Graphics.FromImage(b)) g.DrawImage(img, 0, 0, img.Width, img.Height); outImg = b; made = true; }   // re-drawing drops all metadata
                        string ext = Path.GetExtension(src).ToLowerInvariant(); ImageFormat fm = ext == ".png" ? ImageFormat.Png : ext == ".bmp" ? ImageFormat.Bmp : ext == ".gif" ? ImageFormat.Gif : (ext == ".tif" || ext == ".tiff") ? ImageFormat.Tiff : ImageFormat.Jpeg; string newExt = ext;
                        if (f == 1) { fm = ImageFormat.Png; newExt = ".png"; } else if (f == 2) { fm = ImageFormat.Jpeg; newExt = ".jpg"; } else if (f == 3) { fm = ImageFormat.Bmp; newExt = ".bmp"; } else if (f == 4) { fm = ImageFormat.Tiff; newExt = ".tif"; }
                        string dest = Path.Combine(Path.GetDirectoryName(src), Path.GetFileNameWithoutExtension(src) + "-cute" + newExt);
                        if (fm == ImageFormat.Jpeg) { ImageCodecInfo codec = null; foreach (ImageCodecInfo ci in ImageCodecInfo.GetImageEncoders()) if (ci.FormatID == ImageFormat.Jpeg.Guid) codec = ci; EncoderParameters ep = new EncoderParameters(1); ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L); outImg.Save(dest, codec, ep); }
                        else outImg.Save(dest, fm);
                        if (made) outImg.Dispose(); ok++;
                    }
                }
                catch { bad++; }
            }
            Post(delegate { Say(ok + " images saved" + (bad > 0 ? ", " + bad + " failed" : "") + "."); });
        });
    }
}

// =====================================================================  what is using this file (C4)
class LockPage2 : ToolPage
{
    [StructLayout(LayoutKind.Sequential)] struct RM_UNIQUE_PROCESS { public int dwProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct RM_PROCESS_INFO { public RM_UNIQUE_PROCESS Process; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName; public int ApplicationType; public uint AppStatus; public uint TSSessionId; [MarshalAs(UnmanagedType.Bool)] public bool bRestartable; }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint h, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint h);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint h, uint nFiles, string[] files, uint nApps, RM_UNIQUE_PROCESS[] apps, uint nSvc, string[] svc);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint h, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[] info, out uint reasons);
    readonly PInput path; readonly RowList list;
    public LockPage2()
    {
        AllowDrop = true; DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object s, DragEventArgs e) { string[] f = (string[])e.Data.GetData(DataFormats.FileDrop); if (f.Length > 0) { path.Text = f[0]; Find(); } };
        FlowCard c = Flow.Card("File or folder");
        path = new PInput(null, "", 0, 0, 100, 38, false); path.Cue = "Path (or drop a file here)";
        c.Add(44, path, Shell.Button("Browse...", false, delegate { string[] f = PickFiles("All files|*.*"); if (f.Length > 0) path.Text = f[0]; }), Shell.Button("Who is using it?", true, delegate { Find(); }));
        list = new RowList(new string[] { "Program", "Process id" }, new int[] { 0, 110 }); list.EmptyText = "Nothing listed yet.";
        FlowCard r = Flow.Card("Programs holding it");
        r.Add(180, list);
        r.Add(46, Shell.Button("End the selected program", false, delegate { End(); }), Shell.Button("Open its folder", false, delegate { Folder(); }));
        r.Add(30, LookUi.Note("Uses Windows' Restart Manager, the same list Windows shows in \"file is open in another program\". Games are never ended from here."));
        Flow.Card("Result").Add(30, Status); Finish();
    }
    // programs that hold a file open (Windows Restart Manager); null = Windows could not check
    internal static List<KeyValuePair<int, string>> Holders(string f)
    {
        List<KeyValuePair<int, string>> res = new List<KeyValuePair<int, string>>();
        uint h; StringBuilder key = new StringBuilder(33);
        if (RmStartSession(out h, 0, key) != 0) return null;
        try
        {
            if (RmRegisterResources(h, 1, new string[] { f }, 0, null, 0, null) != 0) return null;
            uint needed = 0, count = 0, reasons; int rc = RmGetList(h, out needed, ref count, null, out reasons);
            if (rc == 234 && needed > 0) { count = needed; RM_PROCESS_INFO[] info = new RM_PROCESS_INFO[count]; rc = RmGetList(h, out needed, ref count, info, out reasons); if (rc == 0) for (int i = 0; i < count; i++) res.Add(new KeyValuePair<int, string>(info[i].Process.dwProcessId, info[i].strAppName)); }
        }
        finally { RmEndSession(h); }
        return res;
    }
    void Find()
    {
        string f = path.Text.Trim().Trim('"'); if (!File.Exists(f)) { Say("Type or drop a file path first."); return; }
        List<KeyValuePair<int, string>> held = Holders(f); if (held == null) { Say("Windows could not check that file."); return; }
        List<RowItem> rows = new List<RowItem>(); foreach (KeyValuePair<int, string> k in held) rows.Add(new RowItem(k.Key, k.Value, k.Key.ToString()));
        list.SetItems(rows); Say(rows.Count == 0 ? "No program is holding that file." : rows.Count + " program(s) are using it.");
    }
    void End()
    {
        RowItem r = list.Selected; if (r == null) { Say("Select a program first."); return; }
        int pid = (int)r.Tag;
        if (GameGuard.IsGame(pid)) { Say("That looks like a game; it is never ended from here."); return; }
        if (MessageBox.Show(FindForm(), "End " + r.Cells[0] + "? Unsaved work in it is lost.", "End program", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        try { Process.GetProcessById(pid).Kill(); Say(r.Cells[0] + " ended."); Find(); } catch (Exception e) { Say("Could not end it: " + e.Message); }
    }
    void Folder() { RowItem r = list.Selected; if (r == null) { Say("Select a program first."); return; } try { string p = GameDetect.PathOf((int)r.Tag); if (p.Length > 0) Process.Start("explorer.exe", "/select,\"" + p + "\""); } catch { } }
}

// =====================================================================  move and link (C9)
class MoveLinkPage : ToolPage
{
    readonly PInput src, dst; readonly RowList log;
    static string LogFile { get { return Path.Combine(CuteIni.Dir, "moved-folders.txt"); } }
    public MoveLinkPage()
    {
        FlowCard c = Flow.Card("Move a folder and leave a link");
        src = new PInput(null, "", 0, 0, 100, 38, false); src.Cue = "Folder to move (a game, a cache)";
        dst = new PInput(null, "", 0, 0, 100, 38, false); dst.Cue = "Destination folder on the other drive";
        c.Add(44, src, Shell.Button("Browse...", false, delegate { string d = PickFolder(); if (d != null) src.Text = d; }));
        c.Add(44, dst, Shell.Button("Browse...", false, delegate { string d = PickFolder(); if (d != null) dst.Text = d; }));
        c.Add(46, Shell.Button("Move and leave a link", true, delegate { Move(); }));
        c.Add(30, LookUi.Note("Launchers keep finding the game at the old path because a junction points there. No admin rights are needed. Not for anti-cheat folders such as Riot Vanguard, Easy Anti-Cheat or BattlEye: those refuse to run through links."));
        log = new RowList(new string[] { "Original place", "Now stored in" }, new int[] { 0, 0 }); log.EmptyText = "Nothing moved yet.";
        FlowCard m = Flow.Card("Moved folders");
        m.Add(170, log);
        m.Add(46, Shell.Button("Move the selected folder back", false, delegate { Back(); }));
        Flow.Card("Result").Add(30, Status); Finish(); Load();
    }
    void Load()
    {
        List<RowItem> rows = new List<RowItem>();
        try { if (File.Exists(LogFile)) foreach (string l in File.ReadAllLines(LogFile)) { string[] p = l.Split('|'); if (p.Length == 2 && Directory.Exists(p[1])) rows.Add(new RowItem(p, p[0], p[1])); } } catch { }
        log.SetItems(rows);
    }
    void Save() { try { Directory.CreateDirectory(CuteIni.Dir); List<string> l = new List<string>(); foreach (RowItem r in log.Items) l.Add(((string[])r.Tag)[0] + "|" + ((string[])r.Tag)[1]); File.WriteAllLines(LogFile, l.ToArray()); } catch { } }
    static bool Blocked(string p)
    {
        string l = p.ToLowerInvariant();
        return l.Contains("vanguard") || l.Contains("easyanticheat") || l.Contains("battleye") || l.Contains("riot vanguard") || l.Equals(Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant()) || l.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant() + "\\");
    }
    internal static string Cmd(string args) { ProcessStartInfo i = new ProcessStartInfo("cmd.exe", "/c " + args); i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardOutput = true; i.RedirectStandardError = true; using (Process p = Process.Start(i)) { string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd(); p.WaitForExit(); return p.ExitCode == 0 ? "" : o.Trim(); } }
    void Move()
    {
        string s = src.Text.Trim().TrimEnd('\\'), d = dst.Text.Trim().TrimEnd('\\');
        if (!Directory.Exists(s)) { Say("The folder to move does not exist."); return; }
        if (d.Length == 0) { Say("Choose a destination folder."); return; }
        if (Blocked(s)) { Say("That folder is an anti-cheat or Windows folder and is not moved."); return; }
        if (Path.GetPathRoot(s).Equals(Path.GetPathRoot(d), StringComparison.OrdinalIgnoreCase)) { Say("Pick a destination on another drive; the same drive gains nothing."); return; }
        string target = Path.Combine(d, Path.GetFileName(s)); if (Directory.Exists(target)) { Say("The destination already has a folder with that name."); return; }
        Say("Moving... this can take a while for big folders.");
        Run(delegate
        {
            try
            {
                Directory.CreateDirectory(d);
                string err = Cmd("robocopy \"" + s + "\" \"" + target + "\" /E /MOVE /R:1 /W:1 /NFL /NDL /NJH /NJS /NP >nul & if errorlevel 8 (exit /b 1) else (exit /b 0)");
                if (err.Length > 0 || !Directory.Exists(target)) { Post(delegate { Say("The copy did not finish; the original is untouched where it was not moved."); }); return; }
                try { if (Directory.Exists(s)) Directory.Delete(s, true); } catch { }
                string link = Cmd("mklink /J \"" + s + "\" \"" + target + "\"");
                if (link.Length > 0) { Post(delegate { Say("Moved, but the link failed: " + link + ". Use Move back."); }); }
                Post(delegate { List<RowItem> rows = new List<RowItem>(log.Items); rows.Add(new RowItem(new string[] { s, target }, s, target)); log.SetItems(rows); Save(); if (link.Length == 0) Say("Moved. " + s + " now points to " + target + "."); });
            }
            catch (Exception e) { Post(delegate { Say("Failed: " + e.Message); }); }
        });
    }
    void Back()
    {
        RowItem r = log.Selected; if (r == null) { Say("Select a moved folder first."); return; }
        string[] p = (string[])r.Tag; Say("Moving back...");
        Run(delegate
        {
            try
            {
                if (Directory.Exists(p[0])) { FileAttributes a = File.GetAttributes(p[0]); if ((a & FileAttributes.ReparsePoint) != 0) Directory.Delete(p[0], false); else { Post(delegate { Say("The original place has real files in it; not touched."); }); return; } }
                string err = Cmd("robocopy \"" + p[1] + "\" \"" + p[0] + "\" /E /MOVE /R:1 /W:1 /NFL /NDL /NJH /NJS /NP >nul & if errorlevel 8 (exit /b 1) else (exit /b 0)");
                Post(delegate { if (err.Length == 0) { log.RemoveItem(r); Save(); Say("Moved back to " + p[0] + "."); } else Say("Could not move it all back; files stay in " + p[1] + "."); });
            }
            catch (Exception e) { Post(delegate { Say("Failed: " + e.Message); }); }
        });
    }
}

// =====================================================================  right-click menu entries (C10, C11, C12, G10)
class ContextPage : ToolPage
{
    const string Shell_ = @"Software\Classes\Directory\Background\shell\";
    readonly RowList sendTo; readonly RowList templates;
    static string SendToDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.SendTo); } }
    public ContextPage()
    {
        FlowCard cp = Flow.Card("Copy path");
        VButton v = Verb("Copy path variants", "quoted, forward slashes, name only, folder", "CuteCopyPath");
        cp.Add(52, v);
        FlowCard tm = Flow.Card("Terminal here");
        tm.Add(52, VerbTile("Open Terminal here", "folder background and folders", "CuteTerminalHere"), VerbTile("Open Terminal here as administrator", "asks Windows for permission", "CuteTerminalAdmin"));
        tm.Add(30, LookUi.Note("These are normal shell entries in your own user settings. In the Windows 11 menu they sit under Show more options (Shift + right-click shows them directly)."));
        templates = new RowList(new string[] { "New file type", "Template" }, new int[] { 160, 0 }); templates.EmptyText = "No templates yet.";
        FlowCard nt = Flow.Card("New file templates");
        nt.Add(150, templates);
        nt.Add(46, Shell.Button("Add a template file...", true, delegate { AddTemplate(); }), Shell.Button("Remove selected", false, delegate { RemoveTemplate(); }), Shell.Button("Open templates folder", false, delegate { try { Process.Start("explorer.exe", "\"" + TemplateDir + "\""); } catch { } }));
        nt.Add(30, LookUi.Note("Each template appears in the right-click New menu with its file extension (a .ps1, a .md or any file you keep as a starting point)."));
        sendTo = new RowList(new string[] { "Send to entry", "Points to" }, new int[] { 220, 0 }); sendTo.EmptyText = "Empty.";
        FlowCard st = Flow.Card("Send to");
        st.Add(180, sendTo);
        st.Add(46, Shell.Button("Add a program or folder...", true, delegate { AddSendTo(); }), Shell.Button("Remove selected", false, delegate { RemoveSendTo(); }));
        Flow.Card("Result").Add(30, Status); Finish(); FillTemplates(); FillSendTo();
    }
    static string Exe { get { return Process.GetCurrentProcess().MainModule.FileName; } }
    VButton Verb(string t, string sub, string name) { return VerbTile(t, sub, name); }
    // each verb is a registry key with a command; a tile toggles it
    VButton VerbTile(string text, string sub, string name)
    {
        VButton b = new VButton(); b.Text = text; b.Sub = sub; b.Toggle = true; b.On = Exists(name);
        b.Click += delegate { if (Exists(name)) Remove(name); else Add(name, text); b.On = Exists(name); b.Invalidate(); Say(b.On ? text + " added." : text + " removed."); };
        return b;
    }
    internal static bool Exists(string name)
    {
        foreach (string root in new string[] { Shell_, @"Software\Classes\Directory\shell\", @"Software\Classes\*\shell\" })
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(root + name)) if (k != null) return true; } catch { }
        return false;
    }
    internal static void Remove(string name) { foreach (string root in new string[] { Shell_, @"Software\Classes\Directory\shell\", @"Software\Classes\*\shell\" }) try { Registry.CurrentUser.DeleteSubKeyTree(root + name, false); } catch { } }
    internal static void Add(string name, string text)
    {
        if (name == "CuteCopyPath")
        {
            foreach (string root in new string[] { @"Software\Classes\*\shell\", @"Software\Classes\Directory\shell\" })
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + name))
                {
                    k.SetValue("MUIVerb", "Copy path as"); k.SetValue("SubCommands", "");
                    string[][] items = new string[][] { new string[] { "1quoted", "Quoted path", "quoted" }, new string[] { "2slash", "Forward slashes", "slash" }, new string[] { "3name", "File name only", "name" }, new string[] { "4folder", "Folder path", "folder" } };
                    foreach (string[] it in items) using (RegistryKey s = k.CreateSubKey(@"shell\" + it[0])) { s.SetValue("MUIVerb", it[1]); using (RegistryKey c = s.CreateSubKey("command")) c.SetValue("", "\"" + Exe + "\" --copypath " + it[2] + " \"%1\""); }
                }
            return;
        }
        bool admin = name == "CuteTerminalAdmin";
        foreach (string root in new string[] { Shell_, @"Software\Classes\Directory\shell\" })
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + name))
            {
                k.SetValue("", text); k.SetValue("Icon", "wt.exe");
                if (admin) k.SetValue("HasLUAShield", "");
                string dir = root == Shell_ ? "%V" : "%1";
                using (RegistryKey c = k.CreateSubKey("command")) c.SetValue("", admin ? "powershell.exe -NoProfile -WindowStyle Hidden -Command \"Start-Process wt.exe -ArgumentList '-d','" + dir + "' -Verb RunAs\"" : "wt.exe -d \"" + dir + "\"");
            }
    }
    // ---- templates: %SystemRoot%-free ShellNew with FileName
    static string TemplateDir { get { string d = Path.Combine(CuteIni.Dir, "Templates"); try { Directory.CreateDirectory(d); } catch { } return d; } }
    void FillTemplates()
    {
        List<RowItem> rows = new List<RowItem>();
        try { foreach (string f in Directory.GetFiles(TemplateDir)) rows.Add(new RowItem(f, Path.GetExtension(f), Path.GetFileName(f))); } catch { }
        templates.SetItems(rows);
    }
    void AddTemplate()
    {
        string[] fs = PickFiles("All files|*.*");
        foreach (string f in fs)
        {
            try
            {
                string ext = Path.GetExtension(f); if (ext.Length == 0) continue; string dest = Path.Combine(TemplateDir, Path.GetFileName(f)); File.Copy(f, dest, true);
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\ShellNew")) { k.SetValue("FileName", dest); }
            }
            catch (Exception e) { Say("Could not add it: " + e.Message); }
        }
        FillTemplates(); Say("Template added. It shows under New in the right-click menu.");
    }
    void RemoveTemplate()
    {
        RowItem r = templates.Selected; if (r == null) { Say("Select a template first."); return; }
        try { string f = (string)r.Tag; Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + Path.GetExtension(f) + @"\ShellNew", false); File.Delete(f); } catch { }
        FillTemplates(); Say("Template removed.");
    }
    // ---- send to
    void FillSendTo()
    {
        List<RowItem> rows = new List<RowItem>();
        try { foreach (string f in Directory.GetFiles(SendToDir)) { if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue; rows.Add(new RowItem(f, Path.GetFileNameWithoutExtension(f), Path.GetExtension(f).ToLowerInvariant() == ".lnk" ? "shortcut" : "file")); } } catch { }
        sendTo.SetItems(rows);
    }
    void AddSendTo()
    {
        using (OpenFileDialog d = new OpenFileDialog())
        {
            d.Filter = "Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd|All files|*.*"; if (d.ShowDialog() != DialogResult.OK) return;
            try
            {
                string lnk = Path.Combine(SendToDir, Path.GetFileNameWithoutExtension(d.FileName) + ".lnk");
                Type t = Type.GetTypeFromProgID("WScript.Shell"); object sh = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { d.FileName });
                sc.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
                FillSendTo(); Say("Added to Send to.");
            }
            catch (Exception e) { Say("Could not add it: " + e.Message); }
        }
    }
    void RemoveSendTo() { RowItem r = sendTo.Selected; if (r == null) { Say("Select an entry first."); return; } try { File.Delete((string)r.Tag); } catch (Exception e) { Say("Could not remove it: " + e.Message); } FillSendTo(); }
}

// the clipboard action behind "Copy path as" (PUPPYTOOL.exe --copypath mode path)
static class CopyPath
{
    public static bool Handle(string[] args)
    {
        if (args.Length < 3 || args[0] != "--copypath") return false;
        string mode = args[1], p = args[2], text = p;
        if (mode == "quoted") text = "\"" + p + "\""; else if (mode == "slash") text = p.Replace('\\', '/'); else if (mode == "name") text = Path.GetFileName(p.TrimEnd('\\')); else if (mode == "folder") text = Directory.Exists(p) ? p : Path.GetDirectoryName(p);
        try { Clipboard.SetText(text); } catch { }
        return true;
    }
}

// =====================================================================  folder views and navigation pane (C1, C2)
class FoldersPage : ToolPage
{
    static readonly string[][] Nav = new string[][] {
        new string[] { "OneDrive", "{018D5C66-4533-4307-9B53-224DE2ED1FE6}", "OneDrive entry in the navigation pane" },
        new string[] { "Network", "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", "Network entry" },
        new string[] { "Linux", "{B2B4A4D1-2754-4140-A2EB-9A76D9D7CDC6}", "Linux (WSL) entry" },
        new string[] { "Libraries", "{031E4825-7B94-4DC3-B131-E946B44C8DD5}", "Libraries entry" } };
    const string Bags = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\";
    public FoldersPage()
    {
        FlowCard v = Flow.Card("One folder view everywhere");
        VButton det = new VButton(); det.Text = "Details view in every folder"; det.Sub = "turns off folder-type guessing so big folders open faster"; det.Toggle = true; det.On = DetailsOn();
        det.Click += delegate { SetDetails(!det.On); det.On = DetailsOn(); det.Invalidate(); };
        v.Add(52, det);
        v.Add(46, Shell.Button("Forget all remembered folder views", false, delegate { Forget(); }));
        v.Add(30, LookUi.Note("Changes apply to Explorer windows opened afterwards. Forgetting views resets every folder to the choice above; per-folder sort and column choices are lost."));
        FlowCard n = Flow.Card("Navigation pane");
        foreach (string[] it in Nav) { string[] item = it; VButton b = new VButton(); b.Text = "Show " + item[0]; b.Sub = item[2]; b.Toggle = true; b.On = Pinned(item[1]); b.Click += delegate { SetPinned(item[1], !b.On); b.On = Pinned(item[1]); b.Invalidate(); Say(item[0] + (b.On ? " shown" : " hidden") + " (reopen Explorer to see it)."); }; n.Add(52, b); }
        Flow.Card("Result").Add(30, Status); Finish();
    }
    internal static bool DetailsOn() { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Bags + @"Bags\AllFolders\Shell")) { return k != null && Convert.ToInt32(k.GetValue("Mode", 0)) == 4 && (k.GetValue("FolderType") as string) == "NotSpecified"; } } catch { return false; } }
    internal static void SetDetails(bool on)
    {
        if (on) { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Bags + @"Bags\AllFolders\Shell")) { k.SetValue("FolderType", "NotSpecified"); k.SetValue("Mode", 4, RegistryValueKind.DWord); k.SetValue("LogicalViewMode", 1, RegistryValueKind.DWord); } Forget(); }
        else { try { Registry.CurrentUser.DeleteSubKeyTree(Bags + @"Bags\AllFolders", false); } catch { } Forget(); }
    }
    static void Forget() { foreach (string s in new string[] { "Bags", "BagMRU" }) { if (s == "Bags") { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Bags + "Bags", true)) { if (k != null) foreach (string n in k.GetSubKeyNames()) if (n != "AllFolders") k.DeleteSubKeyTree(n, false); } } catch { } } else { try { Registry.CurrentUser.DeleteSubKeyTree(Bags + "BagMRU", false); } catch { } } } Win.RefreshIcons(); }
    internal static bool Pinned(string clsid) { try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\" + clsid)) { object v = k == null ? null : k.GetValue("System.IsPinnedToNameSpaceTree"); return v == null || Convert.ToInt32(v) != 0; } } catch { return true; } }
    internal static void SetPinned(string clsid, bool on) { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + clsid)) { k.SetValue("System.IsPinnedToNameSpaceTree", on ? 1 : 0, RegistryValueKind.DWord); } }
}

// =====================================================================  space map (C13)
sealed class SpaceNode { public string Name, Path; public long Size; public bool IsDir; public List<SpaceNode> Kids = new List<SpaceNode>(); public SpaceNode Parent; }
class SpaceMap : Control
{
    public SpaceNode Root, Shown; public event EventHandler Navigated; readonly List<KeyValuePair<Rectangle, SpaceNode>> cells = new List<KeyValuePair<Rectangle, SpaceNode>>(); public SpaceNode Selected;
    public SpaceMap() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; }
    SpaceNode At(Point p) { SpaceNode hit = null; foreach (KeyValuePair<Rectangle, SpaceNode> c in cells) if (c.Key.Contains(p)) hit = c.Value; return hit; }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); SpaceNode n = At(e.Location); if (e.Button == MouseButtons.Right) { if (Shown != null && Shown.Parent != null) { Shown = Shown.Parent; Selected = null; Invalidate(); if (Navigated != null) Navigated(this, EventArgs.Empty); } return; } Selected = n; Invalidate(); if (Navigated != null) Navigated(this, EventArgs.Empty); }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); SpaceNode n = At(e.Location); if (n != null && n.IsDir && n.Kids.Count > 0) { Shown = n; Selected = null; Invalidate(); if (Navigated != null) Navigated(this, EventArgs.Empty); } }
    static void Squarify(List<SpaceNode> items, RectangleF r, List<KeyValuePair<RectangleF, SpaceNode>> outp)
    {   // simple slice-and-dice by the longer side, sorted by size (readable and fast)
        if (items.Count == 0 || r.Width < 2 || r.Height < 2) return;
        long total = 0; foreach (SpaceNode n in items) total += Math.Max(1, n.Size);
        if (items.Count == 1) { outp.Add(new KeyValuePair<RectangleF, SpaceNode>(r, items[0])); return; }
        // split into two halves with similar totals
        long acc = 0, half = total / 2; int split = 0; for (int i = 0; i < items.Count; i++) { acc += Math.Max(1, items[i].Size); split = i + 1; if (acc >= half) break; }
        if (split >= items.Count) split = items.Count - 1;
        List<SpaceNode> a = items.GetRange(0, split), b = items.GetRange(split, items.Count - split); long ta = 0; foreach (SpaceNode n in a) ta += Math.Max(1, n.Size);
        float f = ta / (float)total; RectangleF ra, rb;
        if (r.Width >= r.Height) { ra = new RectangleF(r.X, r.Y, r.Width * f, r.Height); rb = new RectangleF(r.X + ra.Width, r.Y, r.Width - ra.Width, r.Height); }
        else { ra = new RectangleF(r.X, r.Y, r.Width, r.Height * f); rb = new RectangleF(r.X, r.Y + ra.Height, r.Width, r.Height - ra.Height); }
        Squarify(a, ra, outp); Squarify(b, rb, outp);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.Clear(Theme.Card); cells.Clear();
        if (Shown == null || Shown.Kids.Count == 0) { using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString("Scan a folder or drive to see what takes the space.", Font, new SolidBrush(Theme.Muted), ClientRectangle, sf); return; }
        List<SpaceNode> kids = new List<SpaceNode>(Shown.Kids); kids.Sort(delegate(SpaceNode x, SpaceNode y) { return y.Size.CompareTo(x.Size); });
        if (kids.Count > 120) kids = kids.GetRange(0, 120);
        List<KeyValuePair<RectangleF, SpaceNode>> rects = new List<KeyValuePair<RectangleF, SpaceNode>>(); Squarify(kids, new RectangleF(2, 2, Width - 4, Height - 4), rects);
        int i = 0;
        foreach (KeyValuePair<RectangleF, SpaceNode> kv in rects)
        {
            RectangleF r = RectangleF.Inflate(kv.Key, -1.5f, -1.5f); if (r.Width < 1 || r.Height < 1) continue; cells.Add(new KeyValuePair<Rectangle, SpaceNode>(Rectangle.Round(r), kv.Value));
            Color baseC = kv.Value.IsDir ? Theme.Accent : Theme.Low; float t = 0.15f + 0.1f * (i++ % 5);
            Color c = Shell.Mix(Theme.PanelHi, baseC, kv.Value == Selected ? 0.75f : t);
            using (GraphicsPath p = Theme.Round(r, Math.Min(6f, Math.Min(r.Width, r.Height) / 3f))) { using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p); if (kv.Value == Selected) using (Pen pen = new Pen(Theme.Text, 2f)) g.DrawPath(pen, p); }
            if (r.Width > 70 && r.Height > 34) using (Font f = Ui.Reg(8.5f)) { g.DrawString(kv.Value.Name, f, new SolidBrush(Theme.Text), new RectangleF(r.X + 6, r.Y + 4, r.Width - 8, r.Height - 6)); g.DrawString(ToolPage.FileLabel(kv.Value.Size), f, new SolidBrush(Theme.Muted), r.X + 6, r.Y + 20); }
        }
    }
}

class SpacePage : ToolPage
{
    readonly SpaceMap map = new SpaceMap(); readonly Label path = LookUi.Note(""); readonly PInput folder; volatile bool cancel;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    public SpacePage()
    {
        FlowCard c = Flow.Card("Scan");
        folder = new PInput(null, "", 0, 0, 100, 38, false); folder.Cue = "Drive or folder, e.g. D:\\";
        c.Add(44, folder, Shell.Button("Browse...", false, delegate { string d = PickFolder(); if (d != null) folder.Text = d; }), Shell.Button("Scan", true, delegate { Scan(); }));
        FlowCard m = Flow.Card("Map");
        m.Add(380, map); m.Add(24, path);
        m.Add(46, Shell.Button("Open the folder up (double-click)", false, delegate { if (map.Selected != null && map.Selected.IsDir && map.Selected.Kids.Count > 0) { map.Shown = map.Selected; map.Selected = null; map.Invalidate(); Nav(); } }), Shell.Button("Up one level (right-click)", false, delegate { if (map.Shown != null && map.Shown.Parent != null) { map.Shown = map.Shown.Parent; map.Selected = null; map.Invalidate(); Nav(); } }), Shell.Button("Show in Explorer", false, delegate { if (map.Selected != null) try { Process.Start("explorer.exe", "/select,\"" + map.Selected.Path + "\""); } catch { } }));
        m.Add(46, Shell.Button("Send the selected item to the Recycle Bin", false, delegate { Recycle(); }));
        m.Add(30, LookUi.Note("Deleting only sends to the Recycle Bin, so it can be restored. Large folders are shown by size; click a block to select, double-click to go inside."));
        Flow.Card("Result").Add(30, Status); Finish(); map.Navigated += delegate { Nav(); };
    }
    void Nav() { path.Text = map.Selected != null ? map.Selected.Path + "   " + FileLabel(map.Selected.Size) : (map.Shown != null ? map.Shown.Path + "   " + FileLabel(map.Shown.Size) : ""); }
    static SpaceNode Walk(string dir, SpaceNode parent, int depth, ref long counter, volatile_ cancelFlag)
    {
        SpaceNode n = new SpaceNode(); n.Name = parent == null ? dir : System.IO.Path.GetFileName(dir); n.Path = dir; n.IsDir = true; n.Parent = parent;
        try
        {
            foreach (string f in Directory.GetFiles(dir)) { if (cancelFlag.Value) break; try { FileInfo fi = new FileInfo(f); SpaceNode fn = new SpaceNode(); fn.Name = fi.Name; fn.Path = f; fn.Size = fi.Length; fn.Parent = n; n.Kids.Add(fn); n.Size += fi.Length; counter++; } catch { } }
            foreach (string d in Directory.GetDirectories(dir))
            {
                if (cancelFlag.Value) break;
                try { FileAttributes a = File.GetAttributes(d); if ((a & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                SpaceNode k = Walk(d, n, depth + 1, ref counter, cancelFlag); n.Kids.Add(k); n.Size += k.Size;
            }
        }
        catch { }
        return n;
    }
    sealed class volatile_ { public volatile bool Value; }
    void Scan()
    {
        string d = folder.Text.Trim().Trim('"'); if (!Directory.Exists(d)) { Say("Choose an existing drive or folder."); return; }
        Say("Scanning... this reads file sizes only."); volatile_ flag = new volatile_();
        Run(delegate { long cnt = 0; SpaceNode root = Walk(d, null, 0, ref cnt, flag); Post(delegate { map.Root = root; map.Shown = root; map.Selected = null; map.Invalidate(); Nav(); Say(cnt + " files, " + FileLabel(root.Size) + " in total."); }); });
    }
    void Recycle()
    {
        SpaceNode n = map.Selected; if (n == null) { Say("Click a block first."); return; }
        if (MessageBox.Show(FindForm(), "Send " + n.Path + " to the Recycle Bin?", "Recycle Bin", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        SHFILEOPSTRUCT op = new SHFILEOPSTRUCT(); op.wFunc = 3; op.pFrom = n.Path + "\0\0"; op.fFlags = 0x40 | 0x10;   // FOF_ALLOWUNDO | FOF_NOCONFIRMATION
        int rc = SHFileOperation(ref op);
        if (rc == 0 && !op.fAnyOperationsAborted) { SpaceNode p = n.Parent; if (p != null) { p.Kids.Remove(n); for (SpaceNode a = p; a != null; a = a.Parent) a.Size -= n.Size; } map.Selected = null; map.Invalidate(); Nav(); Say("Sent to the Recycle Bin."); } else Say("Windows did not remove it.");
    }
}

// =====================================================================  duplicate finder (C14)
class DuplicatePage : ToolPage
{
    readonly RowList list; readonly PInput folder;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SHFILEOPSTRUCT { public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo; public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
    public DuplicatePage()
    {
        FlowCard c = Flow.Card("Find duplicates");
        folder = new PInput(null, "", 0, 0, 100, 38, false); folder.Cue = "Folder to search (including subfolders)";
        c.Add(44, folder, Shell.Button("Browse...", false, delegate { string d = PickFolder(); if (d != null) folder.Text = d; }), Shell.Button("Search", true, delegate { Search(); }));
        list = new RowList(new string[] { "File", "Size", "Changed" }, new int[] { 0, 100, 150 }); list.Boxes = true; list.EmptyText = "No search yet.";
        FlowCard r = Flow.Card("Results");
        r.Add(300, list);
        r.Add(46, Shell.Button("Tick every copy except the newest", false, delegate { Newest(); }), Shell.Button("Send ticked files to the Recycle Bin", true, delegate { Trash(); }));
        r.Add(30, LookUi.Note("Files are grouped by size, then by a content hash, so only exact copies are listed. Nothing is deleted outright: ticked files go to the Recycle Bin."));
        Flow.Card("Result").Add(30, Status); Finish();
    }
    void Search()
    {
        string d = folder.Text.Trim().Trim('"'); if (!Directory.Exists(d)) { Say("Choose an existing folder."); return; }
        Say("Searching...");
        Run(delegate
        {
            Dictionary<long, List<string>> bySize = new Dictionary<long, List<string>>();
            Stack<string> dirs = new Stack<string>(); dirs.Push(d);
            while (dirs.Count > 0)
            {
                string cur = dirs.Pop();
                try { foreach (string f in Directory.GetFiles(cur)) { try { long s = new FileInfo(f).Length; if (s < 1024) continue; List<string> l; if (!bySize.TryGetValue(s, out l)) { l = new List<string>(); bySize[s] = l; } l.Add(f); } catch { } } foreach (string sub in Directory.GetDirectories(cur)) { try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) dirs.Push(sub); } catch { } } } catch { }
            }
            List<RowItem> rows = new List<RowItem>(); int groups = 0;
            foreach (KeyValuePair<long, List<string>> kv in bySize)
            {
                if (kv.Value.Count < 2) continue;
                Dictionary<string, List<string>> byHash = new Dictionary<string, List<string>>();
                foreach (string f in kv.Value) { try { string h; using (FileStream s = File.OpenRead(f)) h = BitConverter.ToString(SHA256.Create().ComputeHash(s)); List<string> l; if (!byHash.TryGetValue(h, out l)) { l = new List<string>(); byHash[h] = l; } l.Add(f); } catch { } }
                foreach (List<string> g in byHash.Values) { if (g.Count < 2) continue; groups++; RowItem head = new RowItem(null, "Group " + groups + " (" + g.Count + " copies)", FileLabel(kv.Key), ""); rows.Add(head); foreach (string f in g) rows.Add(new RowItem(f, "    " + f, FileLabel(kv.Key), File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm"))); }
            }
            Post(delegate { list.SetItems(rows); Say(groups == 0 ? "No exact duplicates found." : groups + " groups of identical files."); });
        });
    }
    void Newest()
    {
        List<RowItem> grp = new List<RowItem>();
        foreach (RowItem r in list.Items) r.Checked = false;
        for (int i = 0; i <= list.Items.Count; i++)
        {
            bool end = i == list.Items.Count || list.Items[i].Tag == null;
            if (end) { if (grp.Count > 1) { RowItem keep = grp[0]; foreach (RowItem g in grp) if (File.GetLastWriteTime((string)g.Tag) > File.GetLastWriteTime((string)keep.Tag)) keep = g; foreach (RowItem g in grp) g.Checked = g != keep; } grp.Clear(); }
            else grp.Add(list.Items[i]);
        }
        list.Invalidate(); Say("Ticked all but the newest copy in each group.");
    }
    void Trash()
    {
        List<string> files = new List<string>(); foreach (RowItem r in list.Items) if (r.Checked && r.Tag != null) files.Add((string)r.Tag);
        if (files.Count == 0) { Say("Tick the files to remove first."); return; }
        if (MessageBox.Show(FindForm(), "Send " + files.Count + " files to the Recycle Bin?", "Recycle Bin", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        SHFILEOPSTRUCT op = new SHFILEOPSTRUCT(); op.wFunc = 3; op.pFrom = string.Join("\0", files.ToArray()) + "\0\0"; op.fFlags = 0x40 | 0x10;
        int rc = SHFileOperation(ref op);
        if (rc == 0) { List<RowItem> keep = new List<RowItem>(); foreach (RowItem r in list.Items) if (!(r.Checked && r.Tag != null)) keep.Add(r); list.SetItems(keep); Say(files.Count + " files sent to the Recycle Bin."); } else Say("Windows did not remove them all.");
    }
}

// =====================================================================  archive downloads
// Moves everything in the Downloads folder into a folder named "old" on the Desktop (created on the first run, reused on every run after).
// Nothing is deleted for good: items are moved, a name that already exists in "old" gets " (2)", and the last run can be undone.
class DownloadsArchivePage : ToolPage
{
    readonly Label info = LookUi.Note("");
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    static string DownloadsDir()
    {
        try
        {
            IntPtr p; if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0 && p != IntPtr.Zero)
            { string s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); if (!string.IsNullOrEmpty(s)) return s; }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
    static string OldDir() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "old"); }
    static string LastFile { get { return Path.Combine(CuteIni.Dir, "downloads-last-move.txt"); } }
    // still being downloaded (browser temp files) or touched in the last half minute: left where it is
    static bool Unfinished(string path, bool isDir)
    {
        string n = Path.GetFileName(path).ToLowerInvariant();
        if (n == "desktop.ini") return true;
        if (!isDir)
        {
            foreach (string x in new string[] { ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload", ".!qb", ".aria2" }) if (n.EndsWith(x)) return true;
        }
        try { if ((DateTime.Now - (isDir ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path))).TotalSeconds < 30) return true; } catch { }
        return false;
    }
    static string Unique(string dir, string name, bool isDir)
    {
        string target = Path.Combine(dir, name); if (!File.Exists(target) && !Directory.Exists(target)) return target;
        string stem = isDir ? name : Path.GetFileNameWithoutExtension(name), ext = isDir ? "" : Path.GetExtension(name);
        for (int i = 2; i < 10000; i++) { target = Path.Combine(dir, stem + " (" + i + ")" + ext); if (!File.Exists(target) && !Directory.Exists(target)) return target; }
        return Path.Combine(dir, stem + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ")" + ext);
    }
    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), false);
        foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }
    // true = moved. A folder on another drive is copied first and only removed after the copy succeeded.
    static bool MoveOne(string src, string dst, bool isDir)
    {
        try
        {
            if (!isDir) { File.Move(src, dst); return true; }
            string a = Path.GetPathRoot(src), b = Path.GetPathRoot(dst);
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { Directory.Move(src, dst); return true; }
            try { CopyDir(src, dst); Directory.Delete(src, true); return true; }
            catch { try { if (Directory.Exists(dst)) Directory.Delete(dst, true); } catch { } return false; }
        }
        catch { return false; }
    }
    public DownloadsArchivePage()
    {
        FlowCard c = Flow.Card("Archive downloads");
        c.Add(50, LookUi.Note("Moves everything in your Downloads folder into a folder named \"old\" on your Desktop, so Downloads is empty again. The folder is created the first time and reused every time after. Nothing is deleted for good, and a name that already exists in old gets \" (2)\" added."));
        c.Add(60, info);
        c.Add(46, Shell.Button("Move downloads to old", true, delegate { Start(); }), Shell.Button("Undo the last move", false, delegate { Undo(); }), Shell.Button("Open old", false, delegate { OpenOld(); }), Shell.Button("Refresh", false, delegate { Scan(); }));
        c.Add(50, LookUi.Note("Files that are still downloading (.crdownload, .part, .tmp) and anything changed in the last 30 seconds stay where they are. A file another program has open is skipped and listed in the result. Only your own Downloads and Desktop folders are touched."));
        Flow.Card("Result").Add(30, Status); Finish(); Scan();
    }
    void Scan()
    {
        string dl = DownloadsDir(), old = OldDir();
        Run(delegate
        {
            int files = 0, dirs = 0; long bytes = 0;
            try
            {
                if (Directory.Exists(dl))
                {
                    foreach (string f in Directory.GetFiles(dl)) { if (Unfinished(f, false)) continue; files++; try { bytes += new FileInfo(f).Length; } catch { } }
                    foreach (string d in Directory.GetDirectories(dl)) { if (!Unfinished(d, true)) dirs++; }
                }
            }
            catch { }
            string t = "Downloads: " + dl + "\r\nold: " + old + (Directory.Exists(old) ? " (exists, it will be reused)" : " (created on the first run)") + "\r\nReady to move: " + files + " file" + (files == 1 ? "" : "s") + (files > 0 ? " (" + FileLabel(bytes) + ")" : "") + " and " + dirs + " folder" + (dirs == 1 ? "" : "s") + ".";
            Post(delegate { info.Text = t; });
        });
    }
    void Start()
    {
        string dl = DownloadsDir(), old = OldDir();
        if (!Directory.Exists(dl)) { Say("The Downloads folder was not found."); return; }
        string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.Equals(dl.TrimEnd('\\'), desk.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetPathRoot(dl), dl, StringComparison.OrdinalIgnoreCase)) { Say("Downloads points at the Desktop or a drive root here, so nothing was moved."); return; }
        if (MessageBox.Show(FindForm(), "Move everything in\r\n" + dl + "\r\nto\r\n" + old + " ?\r\n\r\nDownloads will be empty afterwards. You can undo the last move.", "Archive downloads", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Say("Moving...");
        Run(delegate
        {
            int moved = 0, skipped = 0, busy = 0; List<string> log = new List<string>(); List<string> busyNames = new List<string>();
            try { Directory.CreateDirectory(old); }
            catch (Exception e) { Post(delegate { Say("Could not create the old folder: " + e.Message); }); return; }
            List<string> items = new List<string>();
            try { items.AddRange(Directory.GetFileSystemEntries(dl)); } catch { }
            foreach (string src in items)
            {
                bool isDir = Directory.Exists(src);
                if (Unfinished(src, isDir)) { skipped++; continue; }
                string dst = Unique(old, Path.GetFileName(src), isDir);
                if (MoveOne(src, dst, isDir)) { moved++; log.Add(src + "|" + dst); }
                else { busy++; if (busyNames.Count < 3) busyNames.Add(Path.GetFileName(src)); }
            }
            try { Directory.CreateDirectory(CuteIni.Dir); File.WriteAllLines(LastFile, log.ToArray()); } catch { }
            Log.W("archive downloads: " + moved + " moved to " + old + ", " + skipped + " left (unfinished), " + busy + " could not be moved");
            string msg = moved + " item" + (moved == 1 ? "" : "s") + " moved to old." + (skipped > 0 ? " " + skipped + " still downloading or just changed: left in Downloads." : "") + (busy > 0 ? " " + busy + " could not be moved (in use?): " + string.Join(", ", busyNames.ToArray()) + (busy > busyNames.Count ? ", ..." : "") + "." : "");
            Post(delegate { Say(msg); Scan(); });
        });
    }
    void Undo()
    {
        if (!File.Exists(LastFile)) { Say("There is no earlier move to undo."); return; }
        string dl = DownloadsDir();
        Run(delegate
        {
            int back = 0, left = 0;
            try
            {
                Directory.CreateDirectory(dl);
                foreach (string l in File.ReadAllLines(LastFile))
                {
                    string[] p = l.Split('|'); if (p.Length != 2) continue;
                    bool isDir = Directory.Exists(p[1]);
                    if (!isDir && !File.Exists(p[1])) { left++; continue; }   // moved or deleted from old since
                    string dst = Unique(dl, Path.GetFileName(p[0]), isDir);
                    if (MoveOne(p[1], dst, isDir)) back++; else left++;
                }
                File.Delete(LastFile);
            }
            catch (Exception e) { Post(delegate { Say("Undo failed: " + e.Message); }); return; }
            Post(delegate { Say(back + " item" + (back == 1 ? "" : "s") + " moved back to Downloads." + (left > 0 ? " " + left + " were no longer in old." : "")); Scan(); });
        });
    }
    void OpenOld()
    {
        string old = OldDir();
        try { if (!Directory.Exists(old)) { Say("The old folder does not exist yet. It is created by the first move."); return; } Process.Start("explorer.exe", "\"" + old + "\""); }
        catch (Exception e) { Say("Could not open it: " + e.Message); }
    }
}
