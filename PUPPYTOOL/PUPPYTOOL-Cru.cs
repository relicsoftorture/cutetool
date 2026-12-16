// PUPPYTOOL-Cru.cs - CRU-style display editor page (C# 5).
// Edits a monitor's EDID (detailed / standard / established resolutions, range limits, CTA-861 and DisplayID blocks, device ID),
// then installs it as the EDID_OVERRIDE through DisplayCore (backup, graphics driver restart, 20 s automatic revert).
// Nothing here touches a game: the page refuses to apply while a game is running.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

sealed class ExtRef { public int Ext, Block; }

class CruPage : FlowPage
{
    readonly Hud hud; readonly TrayApp app;
    List<DisplayMonitor> monitors = new List<DisplayMonitor>(); int monIx = -1, srcSel;
    EdidModel model; string sourceLabel = "";
    int view;                       // 0 main, 1 timing editor, 2 block editor
    int mode, left;                 // 0 idle, 1 asking, 2 counting down, 3 unconfirmed change found, 4 working
    System.Windows.Forms.Timer clock;
    SynchronizationContext ui = SynchronizationContext.Current;
    byte[] pendingBytes; string pendingName = "";

    // shared
    Label status, confirmText; VButton bYes, bNo; FlowCard confirm;
    // main view
    ChoiceList lbMon; PSeg source; PInput iMfg, iProd, iSerial, iName, iYear, iWeek, iW, iH;
    RowList rlDet, rlStd, rlEst, rlExt; TextBox summary;
    PInput rVmin, rVmax, rHmin, rHmax, rClk, sW, sHz, vicIn, fsMin, fsMax; PSeg sAsp;
    // timing view
    EdidModel.TimingRef editRef; Timing tw;
    PInput fW, fH, fHz, hA, hF, hS, hB, vA, vF, vS, vB, fClk; PSwitch sHp, sVp, sIl; PSeg calc, storeAs; Label readout;
    // block view
    ExtRef blockRef; PInput hexBox;

    public CruPage(Hud h, TrayApp a)
    {
        hud = h; app = a;
        try { monitors = DisplayCore.Monitors(); } catch { monitors = new List<DisplayMonitor>(); }
        if (monitors.Count > 0) monIx = 0;
        LoadSource(false);
        BuildMain();
        if (DisplayCore.HasPending)
        {
            mode = 3; ShowConfirm("An unconfirmed display change" + (DisplayCore.PendingProfile().Length > 0 ? " (" + DisplayCore.PendingProfile() + ")" : "") + " is still pending. Restore the previous monitor configuration?", "Restore previous", "Keep this one");
        }
    }

    // ------------------------------------------------------------------ helpers
    static string Inv(string f, params object[] a) { return string.Format(CultureInfo.InvariantCulture, f, a); }
    static Label Small(string t) { Label l = LookUi.Note(t); return l; }
    PInput Field(string cue, string text) { PInput p = new PInput(null, text, 0, 0, 100, 38, false); p.Cue = cue; return p; }
    void Fields(FlowCard c, string[] labels, params PInput[] inputs)
    {
        Control[] l = new Control[labels.Length]; for (int i = 0; i < labels.Length; i++) l[i] = Small(labels[i]);
        c.Add(18, l); c.Add(40, inputs);
    }
    void Post(Action a) { if (IsDisposed) return; if (IsHandleCreated) BeginInvoke(a); else if (ui != null) ui.Post(delegate { a(); }, null); }
    bool GameRunning() { return app != null && app.ActiveGame.Length > 0; }
    void Say(string s) { if (status != null) status.Text = s; }
    DisplayMonitor Mon { get { return monIx >= 0 && monIx < monitors.Count ? monitors[monIx] : null; } }

    static int ParseInt(string s, string name, int min, int max)
    {
        int v; string t = (s ?? "").Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { if (!int.TryParse(t.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) throw new FormatException(name + " is not a number."); }
        else if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) throw new FormatException(name + " must be a whole number.");
        if (v < min || v > max) throw new FormatException(name + " must be between " + min + " and " + max + ".");
        return v;
    }
    static double ParseNum(string s, string name, double min, double max)
    {
        double v; string t = (s ?? "").Trim().Replace(',', '.');
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) throw new FormatException(name + " must be a number.");
        if (v < min || v > max) throw new FormatException(name + " must be between " + min + " and " + max + ".");
        return v;
    }

    // ------------------------------------------------------------------ loading the EDID
    void LoadSource(bool refresh)
    {
        byte[] b = null; string label = srcSel == 1 ? "active override" : "monitor's own EDID";
        if (Mon != null) b = DisplayCore.ReadEdid(Mon.InstanceId, srcSel == 1);
        string note = "";
        if (b != null) { try { model = EdidModel.Parse(b); sourceLabel = label; } catch (Exception ex) { b = null; note = ex.Message; } }
        if (b == null)
        {
            model = EdidModel.Blank();
            sourceLabel = Mon == null ? "blank starting point (no monitor found: import a file or edit this one)" : "blank starting point (no " + label + " could be read" + (note.Length > 0 ? ": " + note : "") + ")";
        }
        if (refresh) RefreshAll();
    }

    // ------------------------------------------------------------------ main view
    void BuildMain()
    {
        view = 0; Clear();
        confirm = Card("CONFIRM"); confirm.SetShown(false);
        confirmText = new Label(); confirmText.Font = Ui.Reg(9.25f); confirmText.ForeColor = Theme.Text; confirmText.BackColor = Color.Transparent; confirmText.AutoSize = false;
        bYes = Shell.Button("Apply", true, delegate { Yes(); }); bNo = Shell.Button("Cancel", false, delegate { No(); });
        confirm.Add(90, confirmText).Add(40, bYes, bNo);

        lbMon = new ChoiceList(); foreach (DisplayMonitor m in monitors) lbMon.Items.Add(new string[] { m.Name, m.InstanceId });
        int mh = Math.Max(1, Math.Min(3, monitors.Count)) * 60 - 6;
        FlowCard c = Card("MONITOR"); c.Add(mh, lbMon);
        source = new PSeg(null, new string[] { "Monitor's own EDID", "Active override" }, srcSel, 0, 0, 100);
        c.Add(38, source);
        VButton bImport = Shell.Button("Import file", false, delegate { Import(); });
        VButton bLoad = null; bLoad = Shell.Button("Bundled profile", false, delegate { ProfileMenu(bLoad); });
        VButton bExport = Shell.Button("Export file", false, delegate { Export(); });
        c.Add(40, bImport, bLoad, bExport);
        Label src = Small(""); src.Tag = "src"; c.Add(32, src);

        FlowCard d = Card("DEVICE");
        iMfg = Field("Maker (3 letters)", ""); iProd = Field("Product ID (hex)", ""); iSerial = Field("Serial number", ""); iName = Field("Monitor name", "");
        Fields(d, new string[] { "Maker (3 letters)", "Product ID (hex)", "Serial number", "Monitor name (13 chars)" }, iMfg, iProd, iSerial, iName);
        iYear = Field("Year", ""); iWeek = Field("Week", ""); iW = Field("Width cm", ""); iH = Field("Height cm", "");
        Fields(d, new string[] { "Year", "Week", "Width (cm)", "Height (cm)" }, iYear, iWeek, iW, iH);
        d.Add(34, Small("Changing the maker or product ID makes Windows treat the monitor as a different model after a reinstall; leave them unless you know why."));

        FlowCard det = Card("DETAILED RESOLUTIONS");
        rlDet = new RowList(new string[] { "Resolution", "Refresh", "Pixel clock", "Stored in" }, new int[] { 0, 110, 110, 130 });
        det.Add(236, rlDet);
        det.Add(40, Shell.Button("Add", true, delegate { OpenTiming(null); }), Shell.Button("Edit", false, delegate { EditSelectedTiming(); }), Shell.Button("Duplicate", false, delegate { DuplicateTiming(); }));
        det.Add(40, Shell.Button("Remove", false, delegate { RemoveTiming(false); }), Shell.Button("Make first (preferred)", false, delegate { MakeFirst(); }), Shell.Button("Keep only this one", false, delegate { RemoveTiming(true); }));
        det.Add(48, Small("The first detailed resolution is the monitor's native mode. 'Keep only this one' is the single-timing method used by the Hyyote profile: it removes every other resolution so Windows offers just that mode."));
        rlDet.RowActivated += delegate { EditSelectedTiming(); };

        FlowCard std = Card("STANDARD RESOLUTIONS");
        rlStd = new RowList(new string[] { "Resolution", "Refresh" }, new int[] { 0, 110 });
        std.Add(150, rlStd);
        sW = Field("Width (256-2288, step 8)", "1920"); sHz = Field("Hz (60-123)", "60"); sAsp = new PSeg(null, new string[] { "16:10", "4:3", "5:4", "16:9" }, 3, 0, 0, 100);
        std.Add(40, sW, sAsp, sHz);
        std.Add(40, Shell.Button("Add", true, delegate { AddStd(); }), Shell.Button("Remove selected", false, delegate { RemoveStd(); }));

        FlowCard est = Card("ESTABLISHED RESOLUTIONS");
        rlEst = new RowList(new string[] { "Resolution" }, new int[] { 0 }); rlEst.Boxes = true;
        est.Add(330, rlEst);
        rlEst.CheckChanged += delegate { SyncEst(); };

        FlowCard rng = Card("RANGE LIMITS");
        rVmin = Field("Min Hz", ""); rVmax = Field("Max Hz", ""); rHmin = Field("Min kHz", ""); rHmax = Field("Max kHz", ""); rClk = Field("Max MHz", "");
        Fields(rng, new string[] { "Vertical min (Hz)", "Vertical max (Hz)", "Horizontal min (kHz)", "Horizontal max (kHz)", "Max pixel clock (MHz)" }, rVmin, rVmax, rHmin, rHmax, rClk);
        rng.Add(40, Shell.Button("Add range limits", false, delegate { AddRange(); }));
        rng.Add(34, Small("The driver ignores any resolution outside these limits. Raise the maximum refresh and pixel clock before adding a faster mode."));

        FlowCard ext = Card("EXTENSION BLOCKS");
        rlExt = new RowList(new string[] { "Block", "Details" }, new int[] { 240, 0 });
        ext.Add(250, rlExt);
        ext.Add(40, Shell.Button("Edit as hex", false, delegate { EditBlock(); }), Shell.Button("Remove", false, delegate { RemoveBlock(); }), Shell.Button("Add CTA extension", false, delegate { AddExt(true); }), Shell.Button("Add DisplayID 2.0", false, delegate { AddExt(false); }));
        vicIn = Field("VIC code, e.g. 63", ""); fsMin = Field("FreeSync min Hz", ""); fsMax = Field("FreeSync max Hz", "");
        ext.Add(40, vicIn, Shell.Button("Add video mode (VIC)", false, delegate { AddVic(); }));
        ext.Add(40, fsMin, fsMax, Shell.Button("Set FreeSync range", false, delegate { SetFreeSync(); }));
        ext.Add(48, Small("VIC codes are the CTA-861 video modes a TV-style HDMI/DisplayPort source can ask for, e.g. 16 = 1920x1080 60 Hz, 63 = 1920x1080 120 Hz, 97 = 3840x2160 60 Hz. Other blocks (audio, HDMI, HDR, colour) can be edited as hex."));
        rlExt.RowActivated += delegate { EditBlock(); };

        FlowCard sum = Card("DECODED EDID");
        summary = new TextBox(); summary.Multiline = true; summary.ReadOnly = true; summary.ScrollBars = ScrollBars.Vertical; summary.BorderStyle = BorderStyle.None;
        summary.BackColor = Theme.Panel; summary.ForeColor = Theme.Text; summary.Font = new Font("Consolas", 9f);
        summary.HandleCreated += delegate { Ui.DarkScroll(summary); };
        sum.Add(200, summary);

        FlowCard act = Card("APPLY");
        VButton bApply = Shell.Button("Apply to monitor", true, delegate { Ask(false); });
        act.Add(40, bApply, Shell.Button("Check", false, delegate { Check(); }), Shell.Button("Restore backup", false, delegate { UndoClick(); }));
        act.Add(40, Shell.Button("Reload from monitor", false, delegate { LoadSource(true); Say("Reloaded."); }), Shell.Button("Remove override", false, delegate { Ask(true); }), Shell.Button("Refresh monitors", false, delegate { hud.Reload("cru"); }));
        status = Small(""); Card("").Add(46, status);

        lbMon.SelectedChanged += delegate { if (lbMon.Selected != monIx) { monIx = lbMon.Selected; LoadSource(true); } };
        source.Changed += delegate { srcSel = source.Selected; LoadSource(true); };
        if (monIx >= 0) lbMon.Selected = monIx;
        RefreshAll();
        Say(monitors.Count + " monitor(s). Edit, then Apply: the graphics driver restarts and the change reverts by itself after 20 seconds unless you keep it.");
        Relayout();
    }

    void Header(string s) { foreach (FlowCard c in Cards()) foreach (Control x in c.Controls) if (x is Label && "src".Equals(x.Tag)) x.Text = s; }
    IEnumerable<FlowCard> Cards() { foreach (Control c in Controls) { FlowCard f = c as FlowCard; if (f != null) yield return f; } }

    void RefreshAll()
    {
        if (view != 0 || rlDet == null) return;
        Header("Editing: " + sourceLabel + (model.Dirty ? " (edited)" : ""));
        iMfg.Text = model.Mfg; iProd.Text = model.Product.ToString("X4"); iSerial.Text = model.Serial.ToString(CultureInfo.InvariantCulture); iName.Text = model.MonitorName;
        iYear.Text = model.Year.ToString(CultureInfo.InvariantCulture); iWeek.Text = model.Week.ToString(CultureInfo.InvariantCulture); iW.Text = model.HCm.ToString(CultureInfo.InvariantCulture); iH.Text = model.VCm.ToString(CultureInfo.InvariantCulture);
        EdidDesc r = Range();
        rVmin.Text = r == null ? "" : r.MinV.ToString(CultureInfo.InvariantCulture); rVmax.Text = r == null ? "" : r.MaxV.ToString(CultureInfo.InvariantCulture);
        rHmin.Text = r == null ? "" : r.MinH.ToString(CultureInfo.InvariantCulture); rHmax.Text = r == null ? "" : r.MaxH.ToString(CultureInfo.InvariantCulture); rClk.Text = r == null ? "" : r.MaxClockMHz.ToString(CultureInfo.InvariantCulture);
        RefreshLists();
    }
    void RefreshLists()
    {
        int sd = rlDet.SelectedIndex, ss = rlStd.SelectedIndex, se = rlExt.SelectedIndex;
        List<RowItem> det = new List<RowItem>();
        foreach (EdidModel.TimingRef t in model.AllTimings()) det.Add(new RowItem(t, t.T.HActive + " x " + t.T.VActive + (t.T.Interlaced ? " i" : ""), t.T.RefreshHz.ToString("0.000", CultureInfo.InvariantCulture) + " Hz", (t.T.ClockKHz / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + " MHz", t.Source));
        rlDet.SetItems(det); if (sd >= 0 && sd < det.Count) rlDet.SelectedIndex = sd;
        List<RowItem> std = new List<RowItem>();
        for (int i = 0; i < 8; i++) if (model.Std[i] != null) std.Add(new RowItem(i, model.Std[i].X + " x " + model.Std[i].Y, model.Std[i].Hz + " Hz"));
        rlStd.SetItems(std); if (ss >= 0 && ss < std.Count) rlStd.SelectedIndex = ss;
        List<RowItem> est = new List<RowItem>();
        for (int i = 0; i < EdidModel.EstNames.Length; i++) { RowItem it = new RowItem(i, EdidModel.EstNames[i]); it.Checked = model.GetEst(i); est.Add(it); }
        rlEst.SetItems(est);
        List<RowItem> ext = new List<RowItem>();
        for (int n = 0; n < model.Ext.Count; n++)
        {
            EdidExt e = model.Ext[n]; ExtRef er = new ExtRef(); er.Ext = n; er.Block = -1;
            ext.Add(new RowItem(er, "Extension " + (n + 1) + ": " + e.Title, e.Kind == EdidExt.Raw ? "128 bytes, not decoded" : ""));
            if (e.Kind == EdidExt.Cta)
            {
                for (int b = 0; b < e.Blocks.Count; b++) { ExtRef x = new ExtRef(); x.Ext = n; x.Block = b; ext.Add(new RowItem(x, "    " + e.Blocks[b].Name(), Cta.Summary(e.Blocks[b]))); }
                if (e.Dtds.Count > 0) { ExtRef x = new ExtRef(); x.Ext = n; x.Block = -2; ext.Add(new RowItem(x, "    Detailed timings", e.Dtds.Count + " (listed under Detailed resolutions)")); }
            }
            else if (e.Kind == EdidExt.DisplayId)
                for (int b = 0; b < e.DidBlocks.Count; b++)
                {
                    DidBlock db = e.DidBlocks[b]; ExtRef x = new ExtRef(); x.Ext = n; x.Block = b;
                    string name = db.Tag == 0x22 ? "Type VII detailed timings" : (db.Tag == 0x03 ? "Type I detailed timings" : "Block 0x" + db.Tag.ToString("X2"));
                    ext.Add(new RowItem(x, "    " + name, db.Tag == 0x22 || db.Tag == 0x03 ? (db.Data.Length / 20) + " timing(s)" : db.Data.Length + " bytes"));
                }
        }
        rlExt.SetItems(ext); if (se >= 0 && se < ext.Count) rlExt.SelectedIndex = se;
        UpdateSummary();
    }
    void UpdateSummary()
    {
        if (summary == null) return;
        List<string> l = new List<string>();
        l.Add("Source: " + sourceLabel);
        l.Add("Maker/product: " + model.Mfg + "/" + model.Product.ToString("X4") + "   Name: " + model.MonitorName + "   EDID " + model.Version + "." + model.Revision);
        foreach (EdidModel.TimingRef t in model.AllTimings()) l.Add("[" + t.Source + "] " + t.T + "  (" + t.T.Detail() + ")");
        foreach (EdidDesc d in model.Desc) if (d != null && d.Kind != EdidDesc.Dtd && d.Kind != EdidDesc.Unused) l.Add(d.Summary());
        byte[] b; try { b = model.Build(); l.Add("Size: " + b.Length + " bytes, " + (b.Length / 128) + " block(s)"); } catch (Exception ex) { l.Add("Cannot build: " + ex.Message); }
        List<string> w = model.Validate(); if (w.Count > 0) { l.Add(""); l.Add("Warnings:"); foreach (string s in w) l.Add(" - " + s); }
        summary.Text = string.Join(Environment.NewLine, l.ToArray());
    }
    EdidDesc Range() { foreach (EdidDesc d in model.Desc) if (d != null && d.Kind == EdidDesc.Range) return d; return null; }

    // ------------------------------------------------------------------ reading the fields back into the model
    string ReadFields()
    {
        try
        {
            string mf = (iMfg.Text ?? "").Trim().ToUpperInvariant();
            if (mf.Length != 3 || mf[0] < 'A' || mf[0] > 'Z' || mf[1] < 'A' || mf[1] > 'Z' || mf[2] < 'A' || mf[2] > 'Z') return "The maker code is three capital letters, e.g. VSC.";
            int prod = ParseInt("0x" + (iProd.Text ?? "").Trim().Replace("0x", ""), "Product ID", 0, 65535);
            long ser; if (!long.TryParse((iSerial.Text ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ser) || ser < 0 || ser > 4294967295L) return "Serial number must be a whole number up to 4294967295.";
            int year = ParseInt(iYear.Text, "Year", 1990, 2245), week = ParseInt(iWeek.Text, "Week", 0, 255), wc = ParseInt(iW.Text, "Width", 0, 255), hc = ParseInt(iH.Text, "Height", 0, 255);
            string nm = (iName.Text ?? "").Trim(); if (nm.Length > 13) return "The monitor name holds up to 13 characters.";
            if (model.Mfg != mf) { model.Mfg = mf; model.Dirty = true; }
            if (model.Product != prod) { model.Product = prod; model.Dirty = true; }
            if (model.Serial != ser) { model.Serial = ser; model.Dirty = true; }
            if (model.Year != year) { model.Year = year; model.Dirty = true; }
            if (model.Week != week) { model.Week = week; model.Dirty = true; }
            if (model.HCm != wc) { model.HCm = wc; model.Dirty = true; }
            if (model.VCm != hc) { model.VCm = hc; model.Dirty = true; }
            if (nm != model.MonitorName)
            {
                EdidDesc nd = null; foreach (EdidDesc d in model.Desc) if (d != null && d.Kind == EdidDesc.Name) { nd = d; break; }
                if (nd == null)
                {
                    for (int i = 0; i < 4 && nd == null; i++) if (model.Desc[i] == null || model.Desc[i].Kind == EdidDesc.Unused) { model.Desc[i] = new EdidDesc(); model.Desc[i].Kind = EdidDesc.Name; nd = model.Desc[i]; }
                    if (nd == null) return "All four descriptor slots are in use; remove a detailed resolution before adding a monitor name.";
                }
                nd.Str = nm; model.Dirty = true;
            }
            EdidDesc r = Range();
            if (r != null && (rVmin.Text ?? "").Trim().Length > 0)
            {
                int a = ParseInt(rVmin.Text, "Vertical min", 1, 510), b = ParseInt(rVmax.Text, "Vertical max", 1, 510), c = ParseInt(rHmin.Text, "Horizontal min", 1, 510), d2 = ParseInt(rHmax.Text, "Horizontal max", 1, 510), m = ParseInt(rClk.Text, "Max pixel clock", 10, 2550);
                if (b < a || d2 < c) return "A range maximum is lower than its minimum.";
                if (a != r.MinV || b != r.MaxV || c != r.MinH || d2 != r.MaxH || m != r.MaxClockMHz) { r.MinV = a; r.MaxV = b; r.MinH = c; r.MaxH = d2; r.MaxClockMHz = m; model.Dirty = true; }
            }
        }
        catch (FormatException ex) { return ex.Message; }
        return "";
    }

    // ------------------------------------------------------------------ files and profiles
    void Import()
    {
        if (mode != 0) return;
        try
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "EDID files|*.bin;*.dat;*.txt;*.csv;*.inf|All files|*.*"; d.Title = "Import an EDID";
                if (d.ShowDialog() != DialogResult.OK) return;
                LoadBytes(DisplayCore.ReadProfile(d.FileName).Bytes, Path.GetFileName(d.FileName));
            }
        }
        catch (Exception ex) { Say("Could not import: " + ex.Message); }
    }
    void LoadBytes(byte[] b, string label)
    {
        model = EdidModel.Parse(b); model.Dirty = false; sourceLabel = label; RefreshAll(); Say("Loaded " + label + ". Apply writes it to the selected monitor.");
    }
    void ProfileMenu(Control anchor)
    {
        List<DisplayProfile> ps = DisplayCore.Profiles();
        ContextMenuStrip m = new ContextMenuStrip();
        if (ps.Count == 0) { ToolStripItem none = m.Items.Add("No profiles found in the CRU folder"); none.Enabled = false; }
        foreach (DisplayProfile p in ps)
        {
            DisplayProfile pp = p; ToolStripItem it = m.Items.Add(p.Name);
            it.Click += delegate { try { LoadBytes(pp.Bytes, pp.Name); } catch (Exception ex) { Say("Could not load: " + ex.Message); } };
        }
        Ui.StyleMenu(m); m.Show(anchor, new Point(0, anchor.Height));
    }
    void Export()
    {
        string err = ReadFields(); if (err.Length > 0) { Say(err); return; }
        try
        {
            byte[] b = BuildBytes();
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "EDID binary (*.bin)|*.bin|Registry file for this monitor (*.reg)|*.reg"; d.FileName = (model.MonitorName.Length > 0 ? model.MonitorName : "monitor") + "-edid";
                if (d.ShowDialog() != DialogResult.OK) return;
                if (d.FileName.EndsWith(".reg", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(d.FileName, DisplayCore.RegText(Mon != null ? Mon.InstanceId : "DISPLAY\\UNKNOWN\\0", b), Encoding.ASCII);
                else File.WriteAllBytes(d.FileName, b);
                Say("Saved " + Path.GetFileName(d.FileName) + ".");
            }
        }
        catch (Exception ex) { Say("Could not export: " + ex.Message); }
    }
    byte[] BuildBytes()
    {
        byte[] b = model.Build(); bool ok = true;
        for (int n = 0; n < b.Length / 128; n++) if (!EdidModel.ChecksumOk(b, n * 128)) ok = false;
        return ok ? b : model.Build(true);
    }

    // ------------------------------------------------------------------ detailed resolutions
    EdidModel.TimingRef SelTiming() { RowItem r = rlDet.Selected; return r == null ? null : r.Tag as EdidModel.TimingRef; }
    void EditSelectedTiming() { EdidModel.TimingRef t = SelTiming(); if (t == null) { Say("Pick a detailed resolution first."); return; } OpenTiming(t); }
    void DuplicateTiming()
    {
        EdidModel.TimingRef t = SelTiming(); if (t == null) { Say("Pick a detailed resolution first."); return; }
        string err = ReadFields(); if (err.Length > 0) { Say(err); return; }
        Timing c = t.T.Clone(); bool ok = t.TypeVII ? model.AddDisplayIdTiming(c) : model.AddTiming(c);
        if (!ok) { Say("There is no room for another detailed resolution; remove one first."); return; }
        RefreshLists(); Say("Duplicated. Edit the copy to change it.");
    }
    void RemoveTiming(bool others)
    {
        EdidModel.TimingRef t = SelTiming(); if (t == null) { Say("Pick a detailed resolution first."); return; }
        if (others)
        {
            Timing keep = t.T.Clone(); bool vii = t.TypeVII;
            // drop everything: base descriptors that are timings, CTA timings, every DisplayID timing block
            for (int i = 0; i < 4; i++) if (model.Desc[i] != null && model.Desc[i].Kind == EdidDesc.Dtd) { model.Desc[i] = new EdidDesc(); model.Desc[i].Kind = EdidDesc.Unused; }
            foreach (EdidExt e in model.Ext)
            {
                if (e.Kind == EdidExt.Cta) e.Dtds.Clear();
                if (e.Kind == EdidExt.DisplayId) e.DidBlocks.RemoveAll(delegate(DidBlock b) { return b.Tag == 0x22 || b.Tag == 0x03; });
            }
            model.Ext.RemoveAll(delegate(EdidExt e) { return e.Kind == EdidExt.DisplayId && e.DidBlocks.Count == 0; });
            model.Dirty = true;
            if (vii) model.AddDisplayIdTiming(keep); else model.AddTiming(keep);
            // standard and established resolutions go too: they would reintroduce lower modes
            for (int i = 0; i < 8; i++) model.Std[i] = null; model.Est = new byte[3];
            RefreshLists(); Say("Only " + keep + " is left. Standard and established resolutions were cleared too.");
            return;
        }
        model.RemoveTiming(t); RefreshLists(); Say("Removed " + t.T + ".");
    }
    void MakeFirst()
    {
        EdidModel.TimingRef t = SelTiming(); if (t == null) { Say("Pick a detailed resolution first."); return; }
        if (t.Source != "Base") { Say("Only a base-block resolution can be made first. Edit it, or add a copy into the base block by removing another base entry."); return; }
        if (t.Index == 0) { Say("It is already first."); return; }
        EdidDesc a = model.Desc[0]; model.Desc[0] = model.Desc[t.Index]; model.Desc[t.Index] = a; model.Dirty = true; RefreshLists(); Say("Moved to the first position.");
    }

    // ------------------------------------------------------------------ standard and established resolutions
    void AddStd()
    {
        try
        {
            int x = ParseInt(sW.Text, "Width", 256, 2288), hz = ParseInt(sHz.Text, "Refresh", 60, 123); if (x % 8 != 0) throw new FormatException("Width must be a multiple of 8.");
            for (int i = 0; i < 8; i++) if (model.Std[i] == null)
                {
                    EdidStd s = new EdidStd(); s.X = x; s.Aspect = sAsp.Selected == 0 ? 0 : (sAsp.Selected == 1 ? 1 : (sAsp.Selected == 2 ? 2 : 3)); s.Hz = hz; model.Std[i] = s; model.Dirty = true; RefreshLists(); Say("Added " + s + "."); return;
                }
            Say("All 8 standard resolution slots are used; remove one first.");
        }
        catch (FormatException ex) { Say(ex.Message); }
    }
    void RemoveStd() { RowItem r = rlStd.Selected; if (r == null) { Say("Pick a standard resolution first."); return; } model.Std[(int)r.Tag] = null; model.Dirty = true; RefreshLists(); Say("Removed."); }
    void SyncEst() { for (int i = 0; i < rlEst.Items.Count; i++) if (model.GetEst(i) != rlEst.Items[i].Checked) model.SetEst(i, rlEst.Items[i].Checked); UpdateSummary(); }

    void AddRange()
    {
        if (Range() != null) { Say("Range limits already exist; edit the numbers above."); return; }
        for (int i = 0; i < 4; i++) if (model.Desc[i] == null || model.Desc[i].Kind == EdidDesc.Unused)
            {
                EdidDesc r = new EdidDesc(); r.Kind = EdidDesc.Range; r.MinV = 48; r.MaxV = 240; r.MinH = 30; r.MaxH = 300; r.MaxClockMHz = 600; model.Desc[i] = r; model.Dirty = true; RefreshAll(); Say("Added range limits; adjust them."); return;
            }
        Say("All four descriptor slots are in use; remove a detailed resolution first.");
    }

    // ------------------------------------------------------------------ extension blocks
    ExtRef SelExt() { RowItem r = rlExt.Selected; return r == null ? null : r.Tag as ExtRef; }
    void AddExt(bool cta)
    {
        if (model.Ext.Count >= 4) { Say("An EDID holds at most 4 extension blocks."); return; }
        EdidExt e = new EdidExt();
        if (cta) { e.Kind = EdidExt.Cta; e.Rev = 3; } else { e.Kind = EdidExt.DisplayId; e.DidVersion = 0x20; }
        model.Ext.Add(e); model.Dirty = true; RefreshLists(); Say("Added an empty " + e.Title + ".");
    }
    void RemoveBlock()
    {
        ExtRef x = SelExt(); if (x == null) { Say("Pick an extension or block first."); return; }
        EdidExt e = model.Ext[x.Ext];
        if (x.Block == -1) { model.Ext.RemoveAt(x.Ext); Say("Removed the whole extension."); }
        else if (x.Block == -2) { e.Dtds.Clear(); Say("Removed the detailed timings of that extension."); }
        else if (e.Kind == EdidExt.Cta) { e.Blocks.RemoveAt(x.Block); Say("Removed the block."); }
        else { e.DidBlocks.RemoveAt(x.Block); Say("Removed the block."); }
        model.Dirty = true; RefreshLists();
    }
    EdidExt FirstCta(bool create)
    {
        foreach (EdidExt e in model.Ext) if (e.Kind == EdidExt.Cta) return e;
        if (!create || model.Ext.Count >= 4) return null;
        EdidExt n = new EdidExt(); n.Kind = EdidExt.Cta; n.Rev = 3; model.Ext.Insert(0, n); return n;
    }
    void AddVic()
    {
        try
        {
            int vic = ParseInt(vicIn.Text, "VIC", 1, 255);
            EdidExt e = FirstCta(true); if (e == null) { Say("No room for a CTA extension."); return; }
            CtaBlock vb = null; foreach (CtaBlock b in e.Blocks) if (b.Tag == 2) { vb = b; break; }
            if (vb == null) { vb = new CtaBlock(); vb.Tag = 2; e.Blocks.Insert(0, vb); }
            foreach (byte x in vb.Data) if (Cta.VicCode(x) == vic) { Say("VIC " + vic + " is already listed."); return; }
            if (vb.Data.Length >= 31) { Say("A video block holds up to 31 modes."); return; }
            byte[] n = new byte[vb.Data.Length + 1]; Array.Copy(vb.Data, n, vb.Data.Length); n[n.Length - 1] = (byte)vic; vb.Data = n;
            model.Dirty = true; RefreshLists(); Say("Added " + Cta.VicName(vic) + ".");
        }
        catch (FormatException ex) { Say(ex.Message); }
    }
    void SetFreeSync()
    {
        try
        {
            int a = ParseInt(fsMin.Text, "FreeSync min", 1, 255), b = ParseInt(fsMax.Text, "FreeSync max", 1, 255); if (b <= a) throw new FormatException("FreeSync max must be above min.");
            EdidExt e = FirstCta(true); if (e == null) { Say("No room for a CTA extension."); return; }
            CtaBlock fs = null; foreach (CtaBlock c in e.Blocks) if (c.Tag == 3 && c.Data.Length >= 3 && c.Data[0] == 0x1A && c.Data[1] == 0 && c.Data[2] == 0) { fs = c; break; }
            if (fs == null) { fs = new CtaBlock(); fs.Tag = 3; e.Blocks.Add(fs); }
            fs.Data = new byte[] { 0x1A, 0x00, 0x00, 0x01, 0x01, (byte)a, (byte)b };
            model.Dirty = true; RefreshLists(); Say("FreeSync range set to " + a + "-" + b + " Hz. Adaptive sync also has to be on in the monitor and the GPU driver.");
        }
        catch (FormatException ex) { Say(ex.Message); }
    }

    // ------------------------------------------------------------------ timing editor view
    void OpenTiming(EdidModel.TimingRef r)
    {
        if (mode != 0) return;
        string err = ReadFields(); if (err.Length > 0) { Say(err); return; }
        editRef = r;
        if (r != null) tw = r.T.Clone();
        else { EdidModel.TimingRef s = SelTiming(); tw = s != null ? s.T.Clone() : TimingCalc.Make(3, 1920, 1080, 60, false); }
        BuildTiming();
    }
    void BuildTiming()
    {
        view = 1; Clear();
        calc = new PSeg(null, TimingCalc.Modes, 3, 0, 0, 100);
        fW = Field("Width", ""); fH = Field("Height", ""); fHz = Field("Refresh Hz", "");
        FlowCard c = Card(editRef == null ? "NEW DETAILED RESOLUTION" : "EDIT " + editRef.T.ToString().ToUpperInvariant());
        c.Add(38, calc);
        Fields(c, new string[] { "Width", "Height", "Refresh (Hz)" }, fW, fH, fHz);
        c.Add(40, Shell.Button("Calculate timing", true, delegate { Calculate(); }), Shell.Button("Fit clock to refresh", false, delegate { FitClock(); }), Shell.Button("Update readout", false, delegate { Readout(); }));
        c.Add(48, Small("Calculate fills every field below from the chosen formula. 'Fit clock to refresh' keeps the porches and sets the pixel clock so the refresh comes out at exactly that rate. The automatic formulas are starting points: check the readout against your monitor's limits."));
        hA = Field("Active", ""); hF = Field("Front porch", ""); hS = Field("Sync width", ""); hB = Field("Back porch", "");
        FlowCard hc = Card("HORIZONTAL (pixels)"); Fields(hc, new string[] { "Active", "Front porch", "Sync width", "Back porch" }, hA, hF, hS, hB);
        vA = Field("Active", ""); vF = Field("Front porch", ""); vS = Field("Sync width", ""); vB = Field("Back porch", "");
        FlowCard vc = Card("VERTICAL (lines)"); Fields(vc, new string[] { "Active", "Front porch", "Sync width", "Back porch" }, vA, vF, vS, vB);
        fClk = Field("Pixel clock MHz", "");
        FlowCard cc = Card("CLOCK AND SYNC");
        sHp = new PSwitch(null, "H sync +", false, 0, 0, 100); sVp = new PSwitch(null, "V sync +", false, 0, 0, 100); sIl = new PSwitch(null, "Interlaced", false, 0, 0, 100);
        Fields(cc, new string[] { "Pixel clock (MHz)" }, fClk); cc.Add(38, sHp, sVp, sIl);
        bool newTiming = editRef == null;
        if (newTiming) { storeAs = new PSeg(null, new string[] { "Standard detailed timing", "DisplayID Type VII (exact clock)" }, 1, 0, 0, 100); FlowCard sc = Card("STORE AS"); sc.Add(38, storeAs); sc.Add(34, Small("Standard timings hold clocks in 10 kHz steps and sizes up to 4095. Type VII keeps the clock to 1 kHz and has no size limit, which is what exact refresh rates like 240.000 Hz need.")); }
        readout = Small(""); Card("").Add(54, readout);
        status = Small(""); FlowCard act = Card(""); act.Add(40, Shell.Button("Save", true, delegate { SaveTiming(); }), Shell.Button("Cancel", false, delegate { BuildMain(); }));
        act.Add(30, status);
        LoadTimingFields(tw); Relayout();
    }
    void LoadTimingFields(Timing t)
    {
        fW.Text = t.HActive.ToString(CultureInfo.InvariantCulture); fH.Text = t.VActive.ToString(CultureInfo.InvariantCulture); fHz.Text = t.RefreshHz.ToString("0.###", CultureInfo.InvariantCulture);
        hA.Text = t.HActive.ToString(CultureInfo.InvariantCulture); hF.Text = t.HFront.ToString(CultureInfo.InvariantCulture); hS.Text = t.HSync.ToString(CultureInfo.InvariantCulture); hB.Text = t.HBack.ToString(CultureInfo.InvariantCulture);
        vA.Text = t.VActive.ToString(CultureInfo.InvariantCulture); vF.Text = t.VFront.ToString(CultureInfo.InvariantCulture); vS.Text = t.VSync.ToString(CultureInfo.InvariantCulture); vB.Text = t.VBack.ToString(CultureInfo.InvariantCulture);
        fClk.Text = (t.ClockKHz / 1000.0).ToString("0.###", CultureInfo.InvariantCulture); sHp.Force(t.HPos); sVp.Force(t.VPos); sIl.Force(t.Interlaced);
        Readout();
    }
    string ReadTiming(out Timing t)
    {
        t = tw.Clone();
        try
        {
            t.HActive = ParseInt(hA.Text, "Horizontal active", 8, 65536); t.HFront = ParseInt(hF.Text, "Horizontal front porch", 1, 32768); t.HSync = ParseInt(hS.Text, "Horizontal sync", 1, 65536); t.HBack = ParseInt(hB.Text, "Horizontal back porch", 0, 65536);
            t.VActive = ParseInt(vA.Text, "Vertical active", 8, 65536); t.VFront = ParseInt(vF.Text, "Vertical front porch", 1, 32768); t.VSync = ParseInt(vS.Text, "Vertical sync", 1, 65536); t.VBack = ParseInt(vB.Text, "Vertical back porch", 0, 65536);
            t.ClockKHz = (long)Math.Round(ParseNum(fClk.Text, "Pixel clock", 1, 4000) * 1000.0);
            t.HPos = sHp.Checked; t.VPos = sVp.Checked; t.Interlaced = sIl.Checked;
        }
        catch (FormatException ex) { return ex.Message; }
        return "";
    }
    void Readout()
    {
        Timing t; string err = ReadTiming(out t);
        if (err.Length > 0) { readout.Text = err; return; }
        readout.Text = t.ToString() + "   " + t.Detail();
    }
    void Calculate()
    {
        try
        {
            int w = ParseInt(fW.Text, "Width", 8, 16384), h = ParseInt(fH.Text, "Height", 8, 16384); double hz = ParseNum(fHz.Text, "Refresh", 1, 1000);
            if (calc.Selected == 0) { Post(delegate { readout.Text = "Pick a formula above, or type the timing by hand."; }); return; }
            Timing t = TimingCalc.Make(calc.Selected, w, h, hz, sIl.Checked);
            if (!t.Valid) { readout.Text = "That size and refresh cannot be calculated."; return; }
            LoadTimingFields(t);
        }
        catch (FormatException ex) { readout.Text = ex.Message; }
    }
    void FitClock()
    {
        Timing t; string err = ReadTiming(out t); if (err.Length > 0) { readout.Text = err; return; }
        try
        {
            double hz = ParseNum(fHz.Text, "Refresh", 1, 1000);
            bool vii = (editRef != null && editRef.TypeVII) || (editRef == null && storeAs != null && storeAs.Selected == 1);
            TimingCalc.FitClock(t, hz, vii); fClk.Text = (t.ClockKHz / 1000.0).ToString("0.###", CultureInfo.InvariantCulture); Readout();
        }
        catch (FormatException ex) { readout.Text = ex.Message; }
    }
    void SaveTiming()
    {
        Timing t; string err = ReadTiming(out t); if (err.Length > 0) { Say(err); return; }
        if (t.HBack < 0 || t.VBack < 0) { Say("The porches and sync leave a negative back porch."); return; }
        bool vii = (editRef != null && editRef.TypeVII) || (editRef == null && storeAs != null && storeAs.Selected == 1);
        bool typeI = editRef != null && editRef.TypeI;
        if (typeI) t.ClockKHz = t.ClockKHz / 10 * 10;
        if (!vii && !typeI)
        {
            t.ClockKHz = (long)Math.Round(t.ClockKHz / 10.0) * 10;
            if (t.HActive > 4095 || t.VActive > 4095 || t.HBlank > 4095 || t.VBlank > 4095 || t.HFront > 1023 || t.HSync > 1023 || t.VFront > 63 || t.VSync > 63 || t.ClockKHz > 655350)
            { Say("That does not fit a standard detailed timing (clock up to 655.35 MHz, sync and porch limits). Store it as DisplayID Type VII."); return; }
        }
        if (editRef != null) { t.ImageW = editRef.T.ImageW; t.ImageH = editRef.T.ImageH; t.Options = editRef.T.Options; t.Flags17 = editRef.T.Flags17; t.HBorder = editRef.T.HBorder; t.VBorder = editRef.T.VBorder; model.SetTiming(editRef, t); }
        else
        {
            if (!vii) { t.ImageW = model.HCm * 10; t.ImageH = model.VCm * 10; }
            bool ok = vii ? model.AddDisplayIdTiming(t) : model.AddTiming(t);
            if (!ok) { Say("There is no room for another detailed resolution; remove one first."); return; }
        }
        string msg = "Saved " + t + ".";
        BuildMain(); Say(msg + " The monitor's range limits must allow this refresh and pixel clock (see Check).");
    }

    // ------------------------------------------------------------------ block (hex) editor view
    void EditBlock()
    {
        if (mode != 0) return;
        ExtRef x = SelExt(); if (x == null) { Say("Pick an extension or block first."); return; }
        if (x.Block == -2) { Say("Edit detailed timings in the list above."); return; }
        string err = ReadFields(); if (err.Length > 0) { Say(err); return; }
        blockRef = x; BuildBlock();
    }
    void BuildBlock()
    {
        view = 2; Clear();
        EdidExt e = model.Ext[blockRef.Ext]; byte[] data; string title, note;
        if (blockRef.Block == -1)
        {
            if (e.Kind == EdidExt.Raw) { data = e.RawBytes; title = "EXTENSION " + (blockRef.Ext + 1) + " (RAW, 128 BYTES)"; note = "The checksum in the last byte is fixed automatically."; }
            else { Say("Edit the blocks inside this extension, or remove it."); BuildMain(); return; }
        }
        else if (e.Kind == EdidExt.Cta) { data = e.Blocks[blockRef.Block].Data; title = e.Blocks[blockRef.Block].Name().ToUpperInvariant(); note = "Only the payload is shown; the block header and length are rebuilt for you (up to 31 bytes)."; }
        else { data = e.DidBlocks[blockRef.Block].Data; title = "DISPLAYID BLOCK 0x" + e.DidBlocks[blockRef.Block].Tag.ToString("X2"); note = "Only the payload is shown; the block header and length are rebuilt for you."; }
        hexBox = new PInput(null, EdidModel.Hex(data), 0, 0, 100, 160, true);
        FlowCard c = Card(title); c.Add(160, hexBox); c.Add(36, Small(note + " Type hex bytes separated by spaces."));
        status = Small(""); FlowCard act = Card(""); act.Add(40, Shell.Button("Save", true, delegate { SaveBlock(); }), Shell.Button("Cancel", false, delegate { BuildMain(); })); act.Add(30, status);
        Relayout();
    }
    void SaveBlock()
    {
        try
        {
            byte[] d = EdidModel.ParseHex(hexBox.Text); EdidExt e = model.Ext[blockRef.Ext];
            if (blockRef.Block == -1) { if (d.Length != 128) throw new FormatException("A raw extension is exactly 128 bytes (you typed " + d.Length + ")."); int s = 0; for (int i = 0; i < 127; i++) s += d[i]; d[127] = (byte)((256 - (s & 255)) & 255); e.RawBytes = d; }
            else if (e.Kind == EdidExt.Cta) { if (d.Length > 31) throw new FormatException("A CTA block holds up to 31 bytes."); e.Blocks[blockRef.Block].Data = d; }
            else { if (d.Length > 120) throw new FormatException("A DisplayID block holds up to 120 bytes."); e.DidBlocks[blockRef.Block].Data = d; }
            model.Dirty = true; BuildMain(); Say("Block saved.");
        }
        catch (FormatException ex) { Say(ex.Message); }
    }

    // ------------------------------------------------------------------ checks, apply, revert
    void Check()
    {
        string err = ReadFields(); if (err.Length > 0) { Say(err); return; }
        UpdateSummary(); List<string> w = model.Validate();
        Say(w.Count == 0 ? "No problems found." : w.Count + " warning(s): " + w[0] + (w.Count > 1 ? " (see Decoded EDID)" : ""));
    }
    void ShowConfirm(string text, string yes, string no)
    {
        if (confirm == null) return;
        confirmText.Text = text; bYes.Text = yes; bNo.Text = no; bYes.Visible = yes.Length > 0; bNo.Visible = no.Length > 0; confirm.SetShown(true); Relayout(); bYes.Invalidate(); bNo.Invalidate();
    }
    void HideConfirm() { if (confirm != null) confirm.SetShown(false); mode = 0; Relayout(); }
    bool removing;
    void Ask(bool remove)
    {
        if (mode == 4 || mode == 1 || mode == 2) return;
        if (GameRunning()) { Say("Close the game first - restarting the graphics driver would crash it."); return; }
        if (Mon == null) { Say("No monitor was found. Connect or enable one, then press Refresh monitors."); return; }
        removing = remove;
        if (remove)
        {
            if (!DisplayCore.HasOverride(Mon.InstanceId)) { Say("This monitor has no override to remove."); return; }
            mode = 1; ShowConfirm("Remove the EDID override of " + Mon.Name + "? The monitor goes back to its own EDID. The current override is backed up and everything reverts after 20 seconds unless you keep it.", "Remove override", "Cancel"); return;
        }
        string err = ReadFields(); if (err.Length > 0) { Say(err); return; }
        byte[] b; try { b = BuildBytes(); } catch (Exception ex) { Say("The EDID cannot be built: " + ex.Message); return; }
        if (model.AllTimings().Count == 0) { Say("This EDID has no detailed resolution, so Windows would have no native mode. Add one first."); return; }
        if (b.Length > 128 * 5) { Say("More than 4 extension blocks: remove one first."); return; }
        pendingBytes = b; pendingName = "CRU editor (" + (model.MonitorName.Length > 0 ? model.MonitorName : model.Mfg) + ")";
        List<string> w = model.Validate(); StringBuilder t = new StringBuilder();
        t.Append("Apply this EDID to " + Mon.Name + "? Your current override is backed up first. The graphics driver restarts (the screen goes dark for a few seconds) and everything reverts after 20 seconds unless you keep it.");
        if (w.Count > 0) { t.Append("\n\nWarnings:"); for (int i = 0; i < w.Count && i < 3; i++) t.Append("\n - " + w[i]); }
        string mm = DisplayCore.Mismatch(Mon, MakeProfile(b)); if (mm.Length > 0) t.Append("\n\n" + mm);
        mode = 1; ShowConfirm(t.ToString(), w.Count > 0 || mm.Length > 0 ? "Apply anyway" : "Apply", "Cancel");
    }
    DisplayProfile MakeProfile(byte[] b) { DisplayProfile p = new DisplayProfile(); p.Name = pendingName; p.Bytes = b; p.Length = b.Length; p.Blocks = b.Length / 128; p.Manufacturer = model.Mfg; p.Product = model.Product; return p; }
    void No()
    {
        if (mode == 2) { Revert(); return; }
        if (mode == 3) { DisplayCore.Keep(); Say("Kept the current monitor configuration."); HideConfirm(); return; }
        HideConfirm();
    }
    void Yes()
    {
        if (mode == 1) { Run(); return; }
        if (mode == 2) { StopClock(); DisplayCore.Keep(); Say("Kept. The change is permanent until you restore the backup or remove the override."); HideConfirm(); return; }
        if (mode == 3) { Revert(); return; }
    }
    void Run()
    {
        DisplayMonitor m = Mon; if (m == null) { HideConfirm(); return; }
        byte[] b = pendingBytes; string name = removing ? "Remove override" : pendingName; bool remove = removing;
        mode = 4; Say("Applying - the graphics driver restarts, the screen goes dark for a few seconds..."); confirm.SetShown(false); Relayout();
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool restarted = false; string err = "";
            try { restarted = remove ? DisplayCore.RemoveOverride(m) : DisplayCore.ApplyBytes(m, name, b, model.Mfg, model.Product); } catch (Exception ex) { err = ex.Message; DisplayCore.Log("CRU apply failed: " + ex.Message); }
            Post(delegate
            {
                if (err.Length > 0) { mode = 0; Say("Display error: " + err); return; }
                if (!restarted) { mode = 0; Say("The change was written, but Windows could not restart the graphics driver or this monitor. Reboot to apply it; the backup is kept (Restore backup)."); return; }
                if (hud != null) hud.ShowTool("cru");
                mode = 2; left = 20; ShowConfirm(CountText(name), "Keep changes", "Revert now"); StartClock(name);
            });
        });
    }
    string CountText(string name) { return "Applied " + name + ". If the picture is correct, keep the changes. Otherwise they revert automatically.\n\nAutomatic rollback in " + left + " seconds."; }
    void StartClock(string name)
    {
        StopClock(); clock = new System.Windows.Forms.Timer(); clock.Interval = 1000;
        clock.Tick += delegate { left--; if (left <= 0) { Revert(); return; } confirmText.Text = CountText(name); confirmText.Invalidate(); };
        clock.Start();
    }
    void StopClock() { if (clock != null) { clock.Stop(); clock.Dispose(); clock = null; } }
    void Revert()
    {
        StopClock(); mode = 4; Say("Restoring the previous monitor configuration..."); if (confirm != null) confirm.SetShown(false); Relayout();
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool ok = false; try { ok = DisplayCore.Undo(); } catch (Exception ex) { DisplayCore.Log("revert failed: " + ex.Message); }
            Post(delegate { mode = 0; Say(ok ? "Reverted: the previous monitor configuration is back." : "Nothing to restore, or the restore failed - see display-manager.log."); });
        });
    }
    void UndoClick()
    {
        if (mode == 4) return;
        if (GameRunning()) { Say("Close the game first - restarting the graphics driver would crash it."); return; }
        if (!DisplayCore.HasBackup) { Say("No saved display backup is available."); return; }
        Revert();
    }
    // Runs the editor's own steps on a blank EDID (no monitor needed): add timings, VIC and FreeSync, hex edit, keep-only, rebuild.
    public List<string> SelfTest()
    {
        List<string> bad = new List<string>();
        try
        {
            model = EdidModel.Blank(); sourceLabel = "test"; BuildMain();
            editRef = null; tw = TimingCalc.Make(3, 1920, 1080, 240, false); BuildTiming(); Calculate();
            storeAs.Selected = 1; SaveTiming();
            if (view != 0) bad.Add("saving a timing did not return to the list");
            if (model.AllTimings().Count != 2) bad.Add("expected 2 detailed timings, found " + model.AllTimings().Count);
            vicIn.Text = "63"; AddVic(); fsMin.Text = "48"; fsMax.Text = "240"; SetFreeSync();
            sW.Text = "1280"; sHz.Text = "60"; AddStd();
            if (model.Std[0] == null) bad.Add("standard resolution was not added");
            rlEst.Items[7].Checked = true; SyncEst();
            blockRef = new ExtRef(); blockRef.Ext = 0; blockRef.Block = 0; BuildBlock(); hexBox.Text = EdidModel.Hex(model.Ext[0].Blocks[0].Data) + " 10"; SaveBlock();
            if (view != 0) bad.Add("saving a block did not return to the list");
            byte[] b = BuildBytes(); EdidModel again = EdidModel.Parse(b);
            if (again.AllTimings().Count != 2) bad.Add("timings changed after rebuild");
            if (again.Ext.Count != 2) bad.Add("expected a CTA and a DisplayID extension, found " + again.Ext.Count);
            else
            {
                EdidExt cta = again.Ext[0]; bool vic = false, fs = false;
                foreach (CtaBlock cb in cta.Blocks) { if (cb.Tag == 2) foreach (byte x in cb.Data) if (Cta.VicCode(x) == 63) vic = true; if (cb.Tag == 3 && cb.Data.Length >= 7 && cb.Data[5] == 48 && cb.Data[6] == 240) fs = true; }
                if (!vic) bad.Add("VIC 63 missing after rebuild"); if (!fs) bad.Add("FreeSync range missing after rebuild");
            }
            if (!again.GetEst(7)) bad.Add("established resolution tick lost");
            if (EdidCheck.Run(new byte[][] { b }).Count > 0) bad.Add("rebuilt EDID failed the round trip");
            rlDet.SelectedIndex = 1; RemoveTiming(true);
            if (model.AllTimings().Count != 1 || model.Std[0] != null) bad.Add("keep-only did not leave a single timing");
            OpenTiming(model.AllTimings()[0]); if (view != 1) bad.Add("timing editor did not open"); BuildMain();
        }
        catch (Exception e) { bad.Add(e.ToString()); }
        return bad;
    }
    protected override void Dispose(bool disposing) { if (disposing) StopClock(); base.Dispose(disposing); }
}
