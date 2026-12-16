// PUPPYTOOL-Edid.cs - EDID / CTA-861 / DisplayID model for the display editor (C# 5, no UI).
// Parses a monitor EDID into editable parts (detailed, standard and established resolutions, range limits, CTA data blocks,
// DisplayID timings) and builds it back byte for byte. Formats follow the public VESA EDID 1.4, CTA-861 and DisplayID 1.3/2.0
// layouts. Nothing here talks to the hardware.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// One display timing (a DTD, a DisplayID Type I or a Type VII entry).
sealed class Timing
{
    public long ClockKHz;                       // pixel clock in kHz
    public int HActive, HFront, HSync, HBack;
    public int VActive, VFront, VSync, VBack;
    public bool Interlaced, HPos, VPos;
    public int HBorder, VBorder, ImageW, ImageH;   // DTD only (mm)
    public byte Flags17 = 0x1E;                 // DTD flags byte (digital separate sync); sync bits are rewritten on build
    public byte Options = 0;                    // DisplayID timing options byte (preferred, stereo, aspect); interlace bit rewritten on build

    public int HTotal { get { return HActive + HFront + HSync + HBack; } }
    public int VTotal { get { return VActive + VFront + VSync + VBack; } }
    public int HBlank { get { return HFront + HSync + HBack; } }
    public int VBlank { get { return VFront + VSync + VBack; } }
    public double HFreqKHz { get { return HTotal > 0 ? (double)ClockKHz / HTotal : 0; } }
    // frames per second (an interlaced timing sends two fields per frame; the refresh shown is the field rate like Windows lists it)
    public double RefreshHz { get { double t = (double)HTotal * VTotal; if (t <= 0) return 0; double f = ClockKHz * 1000.0 / t; return Interlaced ? f * 2 : f; } }
    public Timing Clone() { return (Timing)MemberwiseClone(); }
    public bool Valid { get { return ClockKHz > 0 && HActive > 0 && VActive > 0 && HTotal > 0 && VTotal > 0; } }
    public override string ToString()
    {
        return string.Format(CultureInfo.InvariantCulture, "{0}x{1}{2} @ {3:0.000} Hz", HActive, VActive, Interlaced ? "i" : "", RefreshHz);
    }
    public string Detail()
    {
        return string.Format(CultureInfo.InvariantCulture, "total {0}x{1}, clock {2:0.000} MHz, H {3:0.000} kHz, H front/sync/back {4}/{5}/{6}, V front/sync/back {7}/{8}/{9}",
            HTotal, VTotal, ClockKHz / 1000.0, HFreqKHz, HFront, HSync, HBack, VFront, VSync, VBack);
    }

    // ---- 18-byte detailed timing descriptor (EDID base block and CTA-861)
    public static Timing FromDtd(byte[] b, int p)
    {
        Timing t = new Timing();
        t.ClockKHz = (b[p] + b[p + 1] * 256) * 10L;
        t.HActive = b[p + 2] + ((b[p + 4] >> 4) << 8); int hb = b[p + 3] + ((b[p + 4] & 15) << 8);
        t.VActive = b[p + 5] + ((b[p + 7] >> 4) << 8); int vb = b[p + 6] + ((b[p + 7] & 15) << 8);
        t.HFront = b[p + 8] + (((b[p + 11] >> 6) & 3) << 8); t.HSync = b[p + 9] + (((b[p + 11] >> 4) & 3) << 8);
        t.VFront = (b[p + 10] >> 4) + (((b[p + 11] >> 2) & 3) << 4); t.VSync = (b[p + 10] & 15) + ((b[p + 11] & 3) << 4);
        t.HBack = hb - t.HFront - t.HSync; t.VBack = vb - t.VFront - t.VSync;
        t.ImageW = b[p + 12] + ((b[p + 14] >> 4) << 8); t.ImageH = b[p + 13] + ((b[p + 14] & 15) << 8);
        t.HBorder = b[p + 15]; t.VBorder = b[p + 16];
        t.Flags17 = b[p + 17]; t.Interlaced = (b[p + 17] & 0x80) != 0; t.HPos = (b[p + 17] & 2) != 0; t.VPos = (b[p + 17] & 4) != 0;
        return t;
    }
    public byte[] ToDtd()
    {
        byte[] d = new byte[18];
        long c = ClockKHz / 10; if (c > 65535) c = 65535; if (c < 1) c = 1;
        d[0] = (byte)(c & 255); d[1] = (byte)(c >> 8);
        int hb = HBlank, vb = VBlank;
        d[2] = (byte)(HActive & 255); d[3] = (byte)(hb & 255); d[4] = (byte)(((HActive >> 8) << 4) | ((hb >> 8) & 15));
        d[5] = (byte)(VActive & 255); d[6] = (byte)(vb & 255); d[7] = (byte)(((VActive >> 8) << 4) | ((vb >> 8) & 15));
        d[8] = (byte)(HFront & 255); d[9] = (byte)(HSync & 255); d[10] = (byte)(((VFront & 15) << 4) | (VSync & 15));
        d[11] = (byte)(((HFront >> 8) & 3) << 6 | ((HSync >> 8) & 3) << 4 | ((VFront >> 4) & 3) << 2 | ((VSync >> 4) & 3));
        d[12] = (byte)(ImageW & 255); d[13] = (byte)(ImageH & 255); d[14] = (byte)(((ImageW >> 8) << 4) | ((ImageH >> 8) & 15));
        d[15] = (byte)HBorder; d[16] = (byte)VBorder;
        int f = Flags17 & ~(0x80 | 0x06 | 0x18); f |= 0x18;                    // digital separate sync
        if (Interlaced) f |= 0x80; if (HPos) f |= 2; if (VPos) f |= 4;
        d[17] = (byte)f;
        return d;
    }
    // ---- 20-byte DisplayID detailed timing (Type I: 10 kHz units, Type VII: 1 kHz units)
    public static Timing FromDisplayId(byte[] b, int p, bool typeVII)
    {
        Timing t = new Timing();
        long raw = 1L + b[p] + b[p + 1] * 256 + b[p + 2] * 65536;
        t.ClockKHz = typeVII ? raw : raw * 10;
        t.Options = b[p + 3]; t.Interlaced = (b[p + 3] & 0x10) != 0;
        t.HActive = 1 + b[p + 4] + b[p + 5] * 256; int hb = 1 + b[p + 6] + b[p + 7] * 256;
        t.HFront = 1 + b[p + 8] + ((b[p + 9] & 127) * 256); t.HPos = (b[p + 9] & 128) != 0; t.HSync = 1 + b[p + 10] + b[p + 11] * 256;
        t.VActive = 1 + b[p + 12] + b[p + 13] * 256; int vb = 1 + b[p + 14] + b[p + 15] * 256;
        t.VFront = 1 + b[p + 16] + ((b[p + 17] & 127) * 256); t.VPos = (b[p + 17] & 128) != 0; t.VSync = 1 + b[p + 18] + b[p + 19] * 256;
        t.HBack = hb - t.HFront - t.HSync; t.VBack = vb - t.VFront - t.VSync;
        return t;
    }
    public byte[] ToDisplayId(bool typeVII)
    {
        byte[] d = new byte[20];
        long raw = (typeVII ? ClockKHz : ClockKHz / 10) - 1; if (raw < 0) raw = 0; if (raw > 0xFFFFFF) raw = 0xFFFFFF;
        d[0] = (byte)(raw & 255); d[1] = (byte)((raw >> 8) & 255); d[2] = (byte)((raw >> 16) & 255);
        d[3] = (byte)((Options & ~0x10) | (Interlaced ? 0x10 : 0));
        Put(d, 4, HActive - 1); Put(d, 6, HBlank - 1);
        Put(d, 8, (HFront - 1) & 0x7FFF); if (HPos) d[9] |= 0x80; Put(d, 10, HSync - 1);
        Put(d, 12, VActive - 1); Put(d, 14, VBlank - 1);
        Put(d, 16, (VFront - 1) & 0x7FFF); if (VPos) d[17] |= 0x80; Put(d, 18, VSync - 1);
        return d;
    }
    static void Put(byte[] d, int p, int v) { d[p] = (byte)(v & 255); d[p + 1] = (byte)((v >> 8) & 255); }
}

// Automatic timing formulas (VESA CVT 1.2 normal and reduced blanking, CVT-RB v2). Results are starting points: check pixel clock,
// refresh and the monitor's own limits before keeping them.
static class TimingCalc
{
    public static readonly string[] Modes = new string[] { "Manual", "CVT standard", "CVT reduced blanking", "CVT reduced blanking v2" };
    static int VSyncFor(int h, int v)
    {
        // aspect ratio decides the vertical sync width in CVT
        double r = (double)h / v;
        if (Math.Abs(r - 4.0 / 3) < 0.02) return 4; if (Math.Abs(r - 16.0 / 9) < 0.02) return 5; if (Math.Abs(r - 16.0 / 10) < 0.02) return 6;
        if (Math.Abs(r - 5.0 / 4) < 0.02) return 7; if (Math.Abs(r - 15.0 / 9) < 0.02) return 7; return 10;
    }
    public static Timing Make(int mode, int hActive, int vActive, double hz, bool interlaced)
    {
        Timing t = new Timing(); if (hActive < 8 || vActive < 8 || hz < 1 || mode <= 0 || mode > 3) return t;
        int h = (hActive / 8) * 8;
        int vLines = interlaced ? vActive / 2 : vActive;
        double frameHz = interlaced ? hz / 2 : hz, framePeriodUs = 1e6 / frameHz;
        int vSyncW = mode == 3 ? 8 : VSyncFor(h, vActive);
        const int minVBPorch = 6, minVPorchRnd = 3;
        double clockMHz; int hBlank, hSync, hFront, vFront, vBack;
        if (mode == 1)
        {
            double perUs = (framePeriodUs - 550.0) / (vLines + minVPorchRnd);
            int vSyncBp = (int)(550.0 / perUs) + 1; if (vSyncBp < vSyncW + minVBPorch) vSyncBp = vSyncW + minVBPorch;
            vBack = vSyncBp - vSyncW; vFront = minVPorchRnd;
            double duty = 30.0 - (300.0 * perUs / 1000.0); if (duty < 20) duty = 20;
            hBlank = (int)(h * duty / (100.0 - duty) / 16.0) * 16;
            int total = h + hBlank; clockMHz = 0.25 * Math.Floor((total / perUs) / 0.25);
            hSync = (int)(0.08 * total / 8.0) * 8; hFront = hBlank / 2 - hSync;
            t.HPos = false; t.VPos = true;
        }
        else
        {
            bool v2 = mode == 3;
            double perUs = (framePeriodUs - 460.0) / vLines;
            int vbi = (int)(460.0 / perUs) + 1; vFront = v2 ? 1 : 3;
            int minVbi = vFront + vSyncW + minVBPorch; if (vbi < minVbi) vbi = minVbi;
            vBack = vbi - vFront - vSyncW;
            hBlank = v2 ? 80 : 160; hSync = 32; hFront = v2 ? 8 : 48;
            int total = h + hBlank; int totalV = vLines + vbi;
            double freq = frameHz * totalV * total / 1e6;
            clockMHz = v2 ? 0.001 * Math.Ceiling(freq / 0.001 - 1e-6) : 0.25 * Math.Floor(freq / 0.25);
            t.HPos = true; t.VPos = false;
        }
        t.ClockKHz = (long)Math.Round(clockMHz * 1000.0); t.Interlaced = interlaced;
        t.HActive = hActive; t.HFront = hFront; t.HSync = hSync; t.HBack = hBlank - hFront - hSync;
        t.VActive = vLines; t.VFront = vFront; t.VSync = vSyncW; t.VBack = vBack;
        if (interlaced) t.VActive = vActive / 2;
        return t;
    }
    // sets the pixel clock so the refresh rate comes out at exactly hz with the porches left as they are
    public static void FitClock(Timing t, double hz, bool typeVII)
    {
        double total = (double)t.HTotal * t.VTotal; if (total <= 0) return;
        double khz = total * (t.Interlaced ? hz / 2 : hz) / 1000.0;
        t.ClockKHz = typeVII ? (long)Math.Round(khz) : (long)Math.Round(khz / 10.0) * 10;
    }
}

sealed class EdidDesc
{
    public const int Unused = 0, Dtd = 1, Name = 2, Range = 3, Serial = 4, Text = 5, Other = 6;
    public int Kind; public byte[] Raw = new byte[18]; public Timing T; public string Str = "", OrigStr = "";
    // range limits
    public int MinV, MaxV, MinH, MaxH, MaxClockMHz; public bool VOff255Max, VOff255Min, HOff255Max, HOff255Min;
    public static EdidDesc Parse(byte[] b, int p)
    {
        EdidDesc d = new EdidDesc(); Array.Copy(b, p, d.Raw, 0, 18);
        if (b[p] != 0 || b[p + 1] != 0) { d.Kind = Dtd; d.T = Timing.FromDtd(b, p); return d; }
        if (b[p + 2] != 0) { d.Kind = Other; return d; }
        switch (b[p + 3])
        {
            case 0xFC: d.Kind = Name; d.Str = d.OrigStr = AsciiText(b, p + 5); break;
            case 0xFF: d.Kind = Serial; d.Str = d.OrigStr = AsciiText(b, p + 5); break;
            case 0xFE: d.Kind = Text; d.Str = d.OrigStr = AsciiText(b, p + 5); break;
            case 0xFD:
                d.Kind = Range; int o = b[p + 4];
                d.VOff255Max = (o & 3) == 2 || (o & 3) == 3; d.VOff255Min = (o & 3) == 3; d.HOff255Max = ((o >> 2) & 3) == 2 || ((o >> 2) & 3) == 3; d.HOff255Min = ((o >> 2) & 3) == 3;
                d.MinV = b[p + 5] + (d.VOff255Min ? 255 : 0); d.MaxV = b[p + 6] + (d.VOff255Max ? 255 : 0);
                d.MinH = b[p + 7] + (d.HOff255Min ? 255 : 0); d.MaxH = b[p + 8] + (d.HOff255Max ? 255 : 0); d.MaxClockMHz = b[p + 9] * 10; break;
            default:
                bool allZero = true; for (int i = 0; i < 18; i++) if (b[p + i] != 0) allZero = false;
                d.Kind = allZero ? Unused : Other; break;
        }
        return d;
    }
    static string AsciiText(byte[] b, int p)
    {
        StringBuilder s = new StringBuilder();
        for (int i = 0; i < 13; i++) { byte c = b[p + i]; if (c == 0x0A || c == 0) break; s.Append((char)c); }
        return s.ToString().TrimEnd();
    }
    public byte[] Build()
    {
        switch (Kind)
        {
            case Dtd: return T.ToDtd();
            case Name: case Serial: case Text: if (Str == OrigStr && Raw[3] != 0) return (byte[])Raw.Clone(); return TextDesc(Kind == Name ? 0xFC : (Kind == Serial ? 0xFF : 0xFE), Str);
            case Range:
                byte[] d = (byte[])Raw.Clone(); d[0] = 0; d[1] = 0; d[2] = 0; d[3] = 0xFD;
                int vmin = MinV, vmax = MaxV, hmin = MinH, hmax = MaxH, off = 0;
                if (vmax > 255) { off |= 2; vmax -= 255; if (vmin > 255) { off |= 1; vmin -= 255; } }
                if (hmax > 255) { off |= 8; hmax -= 255; if (hmin > 255) { off |= 4; hmin -= 255; } }
                d[4] = (byte)off; d[5] = (byte)vmin; d[6] = (byte)vmax; d[7] = (byte)hmin; d[8] = (byte)hmax; d[9] = (byte)((MaxClockMHz + 9) / 10);
                return d;
            case Unused: return new byte[18];
            default: return (byte[])Raw.Clone();
        }
    }
    public static byte[] TextDesc(int tag, string s)
    {
        byte[] d = new byte[18]; d[3] = (byte)tag;
        if (s == null) s = ""; if (s.Length > 13) s = s.Substring(0, 13);
        int i = 0; for (; i < s.Length; i++) d[5 + i] = (byte)(s[i] < 32 || s[i] > 126 ? '?' : s[i]);
        if (i < 13) { d[5 + i] = 0x0A; for (int k = i + 1; k < 13; k++) d[5 + k] = 0x20; }
        return d;
    }
    public string Summary()
    {
        switch (Kind)
        {
            case Dtd: return T.ToString();
            case Name: return "Monitor name: " + Str;
            case Serial: return "Serial text: " + Str;
            case Text: return "Text: " + Str;
            case Range: return string.Format(CultureInfo.InvariantCulture, "Range limits: {0}-{1} Hz, {2}-{3} kHz, max {4} MHz", MinV, MaxV, MinH, MaxH, MaxClockMHz);
            case Unused: return "(empty)";
            default: return "Other descriptor 0x" + Raw[3].ToString("X2");
        }
    }
}

sealed class EdidStd { public int X, Aspect, Hz; public int Y { get { return Aspect == 0 ? X * 10 / 16 : (Aspect == 1 ? X * 3 / 4 : (Aspect == 2 ? X * 4 / 5 : X * 9 / 16)); } }
    public override string ToString() { return X + "x" + Y + " @ " + Hz + " Hz"; } }

sealed class CtaBlock
{
    public int Tag, ExtTag = -1; public byte[] Data = new byte[0];   // Data = payload without the header (and without the extended tag byte)
    public string Name() { return Cta.BlockName(Tag, ExtTag, Data); }
    public byte[] Build()
    {
        int n = Data.Length + (Tag == 7 ? 1 : 0); if (n > 31) n = 31;
        byte[] d = new byte[1 + n]; d[0] = (byte)((Tag << 5) | n);
        int p = 1; if (Tag == 7) d[p++] = (byte)ExtTag;
        Array.Copy(Data, 0, d, p, Math.Min(Data.Length, n - (Tag == 7 ? 1 : 0)));
        return d;
    }
}
sealed class DidBlock { public int Tag, Rev; public byte[] Data = new byte[0]; }

sealed class EdidExt
{
    public const int Cta = 0, DisplayId = 1, Raw = 2;
    public int Kind; public byte[] RawBytes;                          // Raw: the 128 bytes untouched
    public int Rev = 3, CtaFlags;                                      // CTA: revision and byte 3 (underscan, audio, YCbCr, native DTD count)
    public List<CtaBlock> Blocks = new List<CtaBlock>(); public List<Timing> Dtds = new List<Timing>();
    public int DidVersion = 0x20, DidProduct = 0, DidExt = 0; public List<DidBlock> DidBlocks = new List<DidBlock>();
    public string Title { get { return Kind == Cta ? "CTA-861 extension (revision " + Rev + ")" : (Kind == DisplayId ? "DisplayID " + ((DidVersion >> 4) & 15) + "." + (DidVersion & 15) + " extension" : "Extension 0x" + RawBytes[0].ToString("X2")); } }
    public int NativeDtds { get { return CtaFlags & 15; } }
}

sealed class EdidModel
{
    public byte[] Original; public bool Dirty;
    public string Mfg = "AAA"; public int Product, Week, Year = 2020, Version = 1, Revision = 4; public long Serial;
    public byte Input = 0xA5, Gamma = 120, Features = 0x0A; public int HCm, VCm; public byte[] Chroma = new byte[10]; public byte[] Est = new byte[3];
    public EdidStd[] Std = new EdidStd[8]; public EdidDesc[] Desc = new EdidDesc[4]; public List<EdidExt> Ext = new List<EdidExt>();

    public static readonly string[] EstNames = new string[] {
        "720x400 @ 70 Hz", "720x400 @ 88 Hz", "640x480 @ 60 Hz", "640x480 @ 67 Hz", "640x480 @ 72 Hz", "640x480 @ 75 Hz", "800x600 @ 56 Hz", "800x600 @ 60 Hz",
        "800x600 @ 72 Hz", "800x600 @ 75 Hz", "832x624 @ 75 Hz", "1024x768 @ 87 Hz interlaced", "1024x768 @ 60 Hz", "1024x768 @ 70 Hz", "1024x768 @ 75 Hz", "1280x1024 @ 75 Hz", "1152x870 @ 75 Hz" };
    public bool GetEst(int i) { int byteIx = i < 8 ? 0 : (i < 16 ? 1 : 2), bit = i < 8 ? 7 - i : (i < 16 ? 7 - (i - 8) : 7); return (Est[byteIx] & (1 << bit)) != 0; }
    public void SetEst(int i, bool on) { int byteIx = i < 8 ? 0 : (i < 16 ? 1 : 2), bit = i < 8 ? 7 - i : (i < 16 ? 7 - (i - 8) : 7); if (on) Est[byteIx] |= (byte)(1 << bit); else Est[byteIx] &= (byte)~(1 << bit); Dirty = true; }

    public string MonitorName { get { foreach (EdidDesc d in Desc) if (d != null && d.Kind == EdidDesc.Name) return d.Str; return ""; } }
    public string DeviceId { get { return Mfg + Product.ToString("X4"); } }

    // a minimal valid EDID (1920x1080 @ 60 Hz) to start from when a monitor's own EDID cannot be read
    public static EdidModel Blank()
    {
        EdidModel m = new EdidModel(); m.Mfg = "CTL"; m.Product = 1; m.Year = 2024; m.HCm = 53; m.VCm = 30;
        EdidDesc a = new EdidDesc(); a.Kind = EdidDesc.Dtd; a.T = TimingCalc.Make(3, 1920, 1080, 60, false); m.Desc[0] = a;
        EdidDesc n = new EdidDesc(); n.Kind = EdidDesc.Name; n.Str = "Monitor"; m.Desc[1] = n;
        EdidDesc r = new EdidDesc(); r.Kind = EdidDesc.Range; r.MinV = 48; r.MaxV = 75; r.MinH = 30; r.MaxH = 150; r.MaxClockMHz = 200; m.Desc[2] = r;
        EdidDesc u = new EdidDesc(); u.Kind = EdidDesc.Unused; m.Desc[3] = u;
        return m;
    }
    public static bool IsHeader(byte[] b) { return b != null && b.Length >= 128 && b[0] == 0 && b[1] == 0xFF && b[2] == 0xFF && b[3] == 0xFF && b[4] == 0xFF && b[5] == 0xFF && b[6] == 0xFF && b[7] == 0; }
    public static bool ChecksumOk(byte[] b, int blockStart) { int s = 0; for (int i = 0; i < 128; i++) s += b[blockStart + i]; return (s & 255) == 0; }

    public static EdidModel Parse(byte[] b)
    {
        if (b == null || b.Length < 128 || b.Length % 128 != 0 || !IsHeader(b)) throw new FormatException("This is not an EDID: it needs the 00 FF FF FF FF FF FF 00 header and whole 128-byte blocks.");
        EdidModel m = new EdidModel(); m.Original = (byte[])b.Clone();
        int v = (b[8] << 8) | b[9]; m.Mfg = "" + (char)('@' + ((v >> 10) & 31)) + (char)('@' + ((v >> 5) & 31)) + (char)('@' + (v & 31));
        m.Product = b[10] + b[11] * 256; m.Serial = b[12] + b[13] * 256L + b[14] * 65536L + b[15] * 16777216L; m.Week = b[16]; m.Year = 1990 + b[17];
        m.Version = b[18]; m.Revision = b[19]; m.Input = b[20]; m.HCm = b[21]; m.VCm = b[22]; m.Gamma = b[23]; m.Features = b[24];
        Array.Copy(b, 25, m.Chroma, 0, 10); Array.Copy(b, 35, m.Est, 0, 3);
        for (int i = 0; i < 8; i++)
        {
            int x = b[38 + i * 2], a = b[39 + i * 2]; if ((x == 1 && a == 1) || (x == 0 && a == 0)) continue;
            EdidStd s = new EdidStd(); s.X = (x + 31) * 8; s.Aspect = (a >> 6) & 3; s.Hz = (a & 63) + 60; m.Std[i] = s;
        }
        for (int i = 0; i < 4; i++) m.Desc[i] = EdidDesc.Parse(b, 54 + i * 18);
        int ext = b[126];
        for (int n = 1; n <= ext && (n + 1) * 128 <= b.Length; n++) m.Ext.Add(ParseExt(b, n * 128));
        // extra blocks beyond the declared count are kept as raw extensions
        for (int n = ext + 1; (n + 1) * 128 <= b.Length; n++) { EdidExt e = new EdidExt(); e.Kind = EdidExt.Raw; e.RawBytes = new byte[128]; Array.Copy(b, n * 128, e.RawBytes, 0, 128); m.Ext.Add(e); }
        return m;
    }
    static EdidExt RawExt(byte[] b, int s) { EdidExt e = new EdidExt(); e.Kind = EdidExt.Raw; e.RawBytes = new byte[128]; Array.Copy(b, s, e.RawBytes, 0, 128); return e; }
    static EdidExt ParseExt(byte[] b, int s)
    {
        try
        {
            if (b[s] == 0x02)
            {
                EdidExt e = new EdidExt(); e.Kind = EdidExt.Cta; e.Rev = b[s + 1]; e.CtaFlags = b[s + 3]; int d = b[s + 2];
                if (d != 0 && (d < 4 || d > 127)) return RawExt(b, s);
                int end = d == 0 ? 4 : d, p = 4;
                while (p < end)
                {
                    int tag = b[s + p] >> 5, len = b[s + p] & 31; if (p + 1 + len > end) return RawExt(b, s);
                    CtaBlock cb = new CtaBlock(); cb.Tag = tag;
                    if (tag == 7) { if (len < 1) return RawExt(b, s); cb.ExtTag = b[s + p + 1]; cb.Data = new byte[len - 1]; Array.Copy(b, s + p + 2, cb.Data, 0, len - 1); }
                    else { cb.Data = new byte[len]; Array.Copy(b, s + p + 1, cb.Data, 0, len); }
                    e.Blocks.Add(cb); p += 1 + len;
                }
                if (d != 0) for (int q = d; q + 18 <= 127; q += 18) { if (b[s + q] == 0 && b[s + q + 1] == 0) break; e.Dtds.Add(Timing.FromDtd(b, s + q)); }
                return e;
            }
            if (b[s] == 0x70)
            {
                EdidExt e = new EdidExt(); e.Kind = EdidExt.DisplayId; e.DidVersion = b[s + 1]; int len = b[s + 2]; e.DidProduct = b[s + 3]; e.DidExt = b[s + 4];
                if (len > 121) return RawExt(b, s);
                int p = 5, end = 5 + len;
                while (p + 3 <= end)
                {
                    DidBlock db = new DidBlock(); db.Tag = b[s + p]; db.Rev = b[s + p + 1]; int l = b[s + p + 2];
                    if (p + 3 + l > end) return RawExt(b, s);
                    db.Data = new byte[l]; Array.Copy(b, s + p + 3, db.Data, 0, l); e.DidBlocks.Add(db); p += 3 + l;
                }
                return e;
            }
        }
        catch (IndexOutOfRangeException) { }
        return RawExt(b, s);
    }

    // ---- build
    public byte[] Build() { return Build(false); }
    public byte[] Build(bool force)
    {
        if (!Dirty && !force && Original != null) return (byte[])Original.Clone();
        int blocks = 1 + Ext.Count; byte[] o = new byte[blocks * 128];
        o[1] = o[2] = o[3] = o[4] = o[5] = o[6] = 0xFF;
        string mf = (Mfg + "AAA").Substring(0, 3).ToUpperInvariant(); int v = (((mf[0] - '@') & 31) << 10) | (((mf[1] - '@') & 31) << 5) | ((mf[2] - '@') & 31);
        o[8] = (byte)(v >> 8); o[9] = (byte)(v & 255); o[10] = (byte)(Product & 255); o[11] = (byte)((Product >> 8) & 255);
        o[12] = (byte)(Serial & 255); o[13] = (byte)((Serial >> 8) & 255); o[14] = (byte)((Serial >> 16) & 255); o[15] = (byte)((Serial >> 24) & 255);
        o[16] = (byte)Week; o[17] = (byte)(Year - 1990); o[18] = (byte)Version; o[19] = (byte)Revision; o[20] = Input; o[21] = (byte)HCm; o[22] = (byte)VCm; o[23] = Gamma; o[24] = Features;
        Array.Copy(Chroma, 0, o, 25, 10); Array.Copy(Est, 0, o, 35, 3);
        for (int i = 0; i < 8; i++)
        {
            EdidStd s = Std[i];
            if (s == null) { o[38 + i * 2] = 1; o[39 + i * 2] = 1; continue; }
            o[38 + i * 2] = (byte)(s.X / 8 - 31); o[39 + i * 2] = (byte)((s.Aspect << 6) | ((s.Hz - 60) & 63));
        }
        for (int i = 0; i < 4; i++) { byte[] d = Desc[i] != null ? Desc[i].Build() : new byte[18]; Array.Copy(d, 0, o, 54 + i * 18, 18); }
        o[126] = (byte)Ext.Count; Fix(o, 0);
        for (int n = 0; n < Ext.Count; n++) { byte[] e = BuildExt(Ext[n]); Array.Copy(e, 0, o, (n + 1) * 128, 128); }
        return o;
    }
    static void Fix(byte[] o, int s) { int sum = 0; for (int i = 0; i < 127; i++) sum += o[s + i]; o[s + 127] = (byte)((256 - (sum & 255)) & 255); }
    static byte[] BuildExt(EdidExt e)
    {
        byte[] o = new byte[128];
        if (e.Kind == EdidExt.Raw) { Array.Copy(e.RawBytes, o, 128); return o; }
        if (e.Kind == EdidExt.Cta)
        {
            o[0] = 0x02; o[1] = (byte)e.Rev; int p = 4;
            foreach (CtaBlock b in e.Blocks) { byte[] d = b.Build(); if (p + d.Length > 127) break; Array.Copy(d, 0, o, p, d.Length); p += d.Length; }
            int dtdAt = p; int count = 0;
            foreach (Timing t in e.Dtds) { if (p + 18 > 127) break; Array.Copy(t.ToDtd(), 0, o, p, 18); p += 18; count++; }
            o[2] = (byte)dtdAt;
            int nat = Math.Min(e.NativeDtds, count); o[3] = (byte)((e.CtaFlags & 0xF0) | nat);
            Fix(o, 0); return o;
        }
        o[0] = 0x70; o[1] = (byte)e.DidVersion; o[3] = (byte)e.DidProduct; o[4] = (byte)e.DidExt; int q = 5;
        foreach (DidBlock b in e.DidBlocks) { if (q + 3 + b.Data.Length > 126) break; o[q] = (byte)b.Tag; o[q + 1] = (byte)b.Rev; o[q + 2] = (byte)b.Data.Length; Array.Copy(b.Data, 0, o, q + 3, b.Data.Length); q += 3 + b.Data.Length; }
        o[2] = (byte)(q - 5);
        int sum = 0; for (int i = 1; i < q; i++) sum += o[i]; o[q] = (byte)((256 - (sum & 255)) & 255);
        Fix(o, 0); return o;
    }

    // ---- views used by the editor
    // every detailed timing the monitor reports, in the order Windows sees them
    public sealed class TimingRef { public Timing T; public string Source; public int Ext = -1, Index; public bool TypeVII, TypeI; public int BlockIx = -1; }
    public List<TimingRef> AllTimings()
    {
        List<TimingRef> l = new List<TimingRef>();
        for (int i = 0; i < 4; i++) if (Desc[i] != null && Desc[i].Kind == EdidDesc.Dtd) { TimingRef r = new TimingRef(); r.T = Desc[i].T; r.Source = "Base"; r.Index = i; l.Add(r); }
        for (int n = 0; n < Ext.Count; n++)
        {
            EdidExt e = Ext[n];
            if (e.Kind == EdidExt.Cta) for (int i = 0; i < e.Dtds.Count; i++) { TimingRef r = new TimingRef(); r.T = e.Dtds[i]; r.Source = "CTA"; r.Ext = n; r.Index = i; l.Add(r); }
            if (e.Kind == EdidExt.DisplayId)
                for (int bi = 0; bi < e.DidBlocks.Count; bi++)
                {
                    DidBlock b = e.DidBlocks[bi]; if (b.Tag != 0x03 && b.Tag != 0x22) continue;
                    bool vii = b.Tag == 0x22;
                    for (int i = 0; i + 20 <= b.Data.Length; i += 20) { TimingRef r = new TimingRef(); r.T = Timing.FromDisplayId(b.Data, i, vii); r.Source = vii ? "DisplayID VII" : "DisplayID I"; r.Ext = n; r.BlockIx = bi; r.Index = i / 20; r.TypeVII = vii; r.TypeI = !vii; l.Add(r); }
                }
        }
        return l;
    }
    // writes an edited timing back to where it came from
    public void SetTiming(TimingRef r, Timing t)
    {
        if (r.Source == "Base") Desc[r.Index].T = t;
        else if (r.Source == "CTA") Ext[r.Ext].Dtds[r.Index] = t;
        else { DidBlock b = Ext[r.Ext].DidBlocks[r.BlockIx]; byte[] d = t.ToDisplayId(r.TypeVII); Array.Copy(d, 0, b.Data, r.Index * 20, 20); }
        Dirty = true;
    }
    public void RemoveTiming(TimingRef r)
    {
        if (r.Source == "Base") { Desc[r.Index] = new EdidDesc(); Desc[r.Index].Kind = EdidDesc.Unused; }
        else if (r.Source == "CTA") { Ext[r.Ext].Dtds.RemoveAt(r.Index); }
        else
        {
            DidBlock b = Ext[r.Ext].DidBlocks[r.BlockIx]; List<byte> keep = new List<byte>();
            for (int i = 0; i + 20 <= b.Data.Length; i += 20) if (i / 20 != r.Index) for (int k = 0; k < 20; k++) keep.Add(b.Data[i + k]);
            if (keep.Count == 0) Ext[r.Ext].DidBlocks.RemoveAt(r.BlockIx); else b.Data = keep.ToArray();
        }
        Dirty = true;
    }
    // adds a timing: first free base slot, otherwise the first CTA extension (created when needed)
    public bool AddTiming(Timing t)
    {
        for (int i = 0; i < 4; i++) if (Desc[i] == null || Desc[i].Kind == EdidDesc.Unused) { Desc[i] = new EdidDesc(); Desc[i].Kind = EdidDesc.Dtd; Desc[i].T = t; Dirty = true; return true; }
        EdidExt cta = null; foreach (EdidExt e in Ext) if (e.Kind == EdidExt.Cta) { cta = e; break; }
        if (cta == null) { cta = new EdidExt(); cta.Kind = EdidExt.Cta; cta.Rev = 3; Ext.Insert(0, cta); }
        int used = 4; foreach (CtaBlock b in cta.Blocks) used += 1 + b.Data.Length + (b.Tag == 7 ? 1 : 0);
        if (used + 18 * (cta.Dtds.Count + 1) > 127) return false;
        cta.Dtds.Add(t); Dirty = true; return true;
    }
    // adds a timing to a DisplayID Type VII block (exact pixel clock in 1 kHz steps, sizes up to 65536); creates the extension and block when needed
    public bool AddDisplayIdTiming(Timing t)
    {
        EdidExt did = null; foreach (EdidExt e in Ext) if (e.Kind == EdidExt.DisplayId) { did = e; break; }
        if (did == null)
        {
            if (Ext.Count >= 4) return false;
            did = new EdidExt(); did.Kind = EdidExt.DisplayId; did.DidVersion = 0x20; Ext.Add(did);
        }
        DidBlock blk = null; foreach (DidBlock b in did.DidBlocks) if (b.Tag == 0x22) { blk = b; break; }
        int used = 0; foreach (DidBlock b in did.DidBlocks) used += 3 + b.Data.Length;
        if (blk == null) { if (used + 3 + 20 > 121) return false; blk = new DidBlock(); blk.Tag = 0x22; did.DidBlocks.Add(blk); }
        else if (used + 20 > 121) return false;
        byte[] n = new byte[blk.Data.Length + 20]; Array.Copy(blk.Data, n, blk.Data.Length); Array.Copy(t.ToDisplayId(true), 0, n, blk.Data.Length, 20); blk.Data = n;
        Dirty = true; return true;
    }
    public List<string> Validate()
    {
        List<string> w = new List<string>();
        byte[] b; try { b = Build(true); } catch (Exception ex) { w.Add("The EDID cannot be built: " + ex.Message); return w; }
        if (b.Length > 128 * 5) w.Add("More than 4 extension blocks: many drivers ignore the rest.");
        List<TimingRef> all = AllTimings();
        foreach (TimingRef r in all)
        {
            Timing t = r.T;
            if (!t.Valid) { w.Add(r.Source + " timing is incomplete."); continue; }
            if (t.HBack < 0 || t.VBack < 0) w.Add(t.ToString() + ": the front porch and sync leave a negative back porch.");
            if (r.Source == "Base" || r.Source == "CTA") { if (t.ClockKHz > 655350) w.Add(t.ToString() + ": pixel clock above 655.35 MHz does not fit a detailed timing descriptor; put it in a DisplayID block."); if (t.HActive > 4095 || t.VActive > 4095) w.Add(t.ToString() + ": size does not fit a detailed timing descriptor."); }
            foreach (EdidDesc d in Desc) if (d != null && d.Kind == EdidDesc.Range)
            {
                if (t.RefreshHz > d.MaxV + 0.5 && d.MaxV > 0 && r.Source == "Base") w.Add(t.ToString() + " is above the range limit of " + d.MaxV + " Hz.");
                if (d.MaxClockMHz > 0 && t.ClockKHz / 1000.0 > d.MaxClockMHz + 0.5 && r.Source == "Base") w.Add(t.ToString() + " needs " + (t.ClockKHz / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " MHz, above the " + d.MaxClockMHz + " MHz range limit.");
            }
        }
        if (all.Count == 0) w.Add("No detailed resolution: the monitor will rely on standard or established resolutions only.");
        return w;
    }
    // hex text for a block (used by the raw editors and file export)
    public static string Hex(byte[] d) { StringBuilder s = new StringBuilder(); for (int i = 0; i < d.Length; i++) { if (i > 0) s.Append(' '); s.Append(d[i].ToString("X2")); } return s.ToString(); }
    public static byte[] ParseHex(string s)
    {
        List<byte> l = new List<byte>(); string t = (s ?? "").Replace("0x", " ").Replace("0X", " ").Replace(",", " ");
        foreach (string part in t.Split(new char[] { ' ', '\t', '\r', '\n', '-', ':' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int v; if (part.Length > 2 || !int.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) throw new FormatException("'" + part + "' is not a hex byte.");
            l.Add((byte)v);
        }
        return l.ToArray();
    }
}

// Names and one-line summaries for CTA-861 data blocks.
static class Cta
{
    static readonly Dictionary<int, string> Vics = Build();
    static Dictionary<int, string> Build()
    {
        Dictionary<int, string> d = new Dictionary<int, string>();
        string[] list = new string[] { "1:640x480p 60", "2:720x480p 60 4:3", "3:720x480p 60 16:9", "4:1280x720p 60", "5:1920x1080i 60", "6:720x480i 60 4:3", "7:720x480i 60 16:9", "16:1920x1080p 60", "17:720x576p 50 4:3", "18:720x576p 50 16:9", "19:1280x720p 50", "20:1920x1080i 50", "21:720x576i 50 4:3", "22:720x576i 50 16:9", "31:1920x1080p 50", "32:1920x1080p 24", "33:1920x1080p 25", "34:1920x1080p 30", "39:1920x1080i 50 (1250 total)", "40:1920x1080i 100", "41:1280x720p 100", "47:1280x720p 120", "63:1920x1080p 120", "64:1920x1080p 100", "93:3840x2160p 24", "94:3840x2160p 25", "95:3840x2160p 30", "96:3840x2160p 50", "97:3840x2160p 60", "98:4096x2160p 24", "99:4096x2160p 25", "100:4096x2160p 30", "101:4096x2160p 50", "102:4096x2160p 60", "114:3840x2160p 48", "115:4096x2160p 48", "117:3840x2160p 100", "118:3840x2160p 120", "193:5120x2160p 120", "194:7680x4320p 24", "195:7680x4320p 25", "196:7680x4320p 30", "197:7680x4320p 48", "198:7680x4320p 50", "199:7680x4320p 60" };
        foreach (string s in list) { int i = s.IndexOf(':'); d[int.Parse(s.Substring(0, i))] = s.Substring(i + 1); }
        return d;
    }
    public static string VicName(int vic) { string n; return Vics.TryGetValue(vic, out n) ? n : "VIC " + vic; }
    public static int VicCode(byte b) { return (b & 0x80) != 0 && (b & 127) <= 64 ? (b & 127) : b; }
    public static string BlockName(int tag, int ext, byte[] d)
    {
        switch (tag)
        {
            case 1: return "Audio data block";
            case 2: return "Video data block";
            case 4: return "Speaker allocation";
            case 3:
                if (d.Length >= 3) { int oui = d[0] | (d[1] << 8) | (d[2] << 16); if (oui == 0x000C03) return "HDMI vendor block"; if (oui == 0xC45DD8) return "HDMI Forum vendor block"; if (oui == 0x00001A) return "AMD FreeSync vendor block"; if (oui == 0x001A00) return "Vendor block 00-00-1A"; return "Vendor block " + d[2].ToString("X2") + "-" + d[1].ToString("X2") + "-" + d[0].ToString("X2"); }
                return "Vendor block";
            case 5: return "VESA display transfer";
            case 7:
                switch (ext)
                {
                    case 0: return "Video capability"; case 1: return "Vendor video block"; case 5: return "Colorimetry"; case 6: return "HDR static metadata"; case 7: return "HDR dynamic metadata";
                    case 13: return "Video format preference"; case 14: return "YCbCr 4:2:0 video"; case 15: return "YCbCr 4:2:0 capability map"; case 18: return "HDMI audio"; case 19: return "Room configuration";
                    case 32: return "InfoFrame"; case 34: return "HDMI 2.1 (HF-SCDB)"; case 120: return "HF-EEODB"; case 121: return "HF-SCDB"; default: return "Extended block " + ext;
                }
            default: return "Block tag " + tag;
        }
    }
    public static string Summary(CtaBlock b)
    {
        byte[] d = b.Data;
        try
        {
            if (b.Tag == 2) { List<string> l = new List<string>(); foreach (byte v in d) l.Add(VicName(VicCode(v)) + ((v & 0x80) != 0 && (v & 127) <= 64 ? "*" : "")); return string.Join(", ", l.ToArray()); }
            if (b.Tag == 3 && d.Length >= 3)
            {
                int oui = d[0] | (d[1] << 8) | (d[2] << 16);
                if (oui == 0x000C03 && d.Length >= 6) return "max TMDS " + (d.Length > 6 ? d[6] * 5 : 0) + " MHz, deep colour " + ((d[5] & 0x78) != 0 ? "yes" : "no");
                if (oui == 0xC45DD8 && d.Length >= 6) return "max TMDS character rate " + d[4] * 5 + " MHz" + ((d[5] & 0x80) != 0 ? ", SCDC" : "");
                if (oui == 0x00001A && d.Length >= 7) return "FreeSync " + d[5] + "-" + d[6] + " Hz";
            }
            if (b.Tag == 7 && b.ExtTag == 6 && d.Length >= 2) return "EOTF " + ((d[0] & 4) != 0 ? "PQ " : "") + ((d[0] & 8) != 0 ? "HLG " : "") + ((d[0] & 2) != 0 ? "HDR-gamma " : "") + ((d[0] & 1) != 0 ? "SDR" : "");
            if (b.Tag == 7 && b.ExtTag == 5 && d.Length >= 1) return "colorimetry 0x" + d[0].ToString("X2");
        }
        catch { }
        return d.Length + " bytes: " + EdidModel.Hex(d);
    }
}

// Checks that run without a monitor: every profile file must survive parse and rebuild byte for byte, and the calculators must be consistent.
static class EdidCheck
{
    public static List<string> Run(IEnumerable<byte[]> files)
    {
        List<string> bad = new List<string>();
        int n = 0;
        foreach (byte[] b in files)
        {
            n++;
            try
            {
                EdidModel m = EdidModel.Parse(b); byte[] r = m.Build(true);
                if (r.Length != b.Length) { bad.Add("EDID " + n + ": rebuilt length " + r.Length + " instead of " + b.Length); continue; }
                for (int i = 0; i < b.Length; i++) if (r[i] != b[i]) { bad.Add("EDID " + n + ": rebuild differs at byte " + i); break; }
                EdidModel again = EdidModel.Parse(r); if (again.AllTimings().Count != m.AllTimings().Count) bad.Add("EDID " + n + ": timing count changed after rebuild");
            }
            catch (Exception e) { bad.Add("EDID " + n + ": " + e.Message); }
        }
        Timing t = TimingCalc.Make(3, 1920, 1080, 240, false);
        if (Math.Abs(t.RefreshHz - 240.0) > 0.05) bad.Add("CVT-RB2 1920x1080@240 gave " + t.RefreshHz.ToString("0.000", CultureInfo.InvariantCulture) + " Hz");
        Timing d = Timing.FromDtd(TimingCalc.Make(2, 2560, 1440, 144, false).ToDtd(), 0);
        if (d.HActive != 2560 || d.VActive != 1440 || Math.Abs(d.RefreshHz - 144) > 0.1) bad.Add("DTD round trip of 2560x1440@144 gave " + d);
        Timing v = Timing.FromDisplayId(t.ToDisplayId(true), 0, true);
        if (v.ClockKHz != t.ClockKHz || v.HTotal != t.HTotal || v.VTotal != t.VTotal) bad.Add("DisplayID Type VII round trip changed the timing");
        Timing f = t.Clone(); TimingCalc.FitClock(f, 240.0, true);
        if (Math.Abs(f.RefreshHz - 240.0) > 0.001) bad.Add("FitClock gave " + f.RefreshHz.ToString("0.0000", CultureInfo.InvariantCulture) + " Hz");
        EdidModel blank = EdidModel.Blank(); byte[] bb = blank.Build();
        try { EdidModel back = EdidModel.Parse(bb); if (!EdidModel.ChecksumOk(bb, 0) || back.AllTimings().Count != 1) bad.Add("The blank EDID is not valid"); } catch (Exception e) { bad.Add("Blank EDID: " + e.Message); }
        return bad;
    }
}
