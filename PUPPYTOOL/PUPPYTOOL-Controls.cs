// PUPPYTOOL-Controls.cs - themed drop-ins for the native combo box and number box (C# 5).
// Same names and events as the Windows controls, so the older tool pages only change their types.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// a closed box with a chevron; clicking it opens a themed menu
class DarkCombo : Control
{
    public readonly List<object> Items = new List<object>();
    public ComboBoxStyle DropDownStyle { get; set; }   // kept so existing code compiles: it is always a list
    int sel = -1; bool hover;
    public event EventHandler SelectedIndexChanged;
    public DarkCombo()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Panel; ForeColor = Theme.Text; Font = Ui.Reg(9.5f); Cursor = Cursors.Hand; Size = new Size(200, 34);
    }
    public int SelectedIndex { get { return sel; } set { if (value < -1 || value >= Items.Count) value = -1; if (value == sel) return; sel = value; Invalidate(); if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty); } }
    public object SelectedItem { get { return sel >= 0 && sel < Items.Count ? Items[sel] : null; } }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseWheel(MouseEventArgs e) { }   // never changes by accident while scrolling the page
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || Items.Count == 0) return;
        ContextMenuStrip m = new ContextMenuStrip(); Ui.StyleMenu(m);
        for (int i = 0; i < Items.Count; i++)
        {
            int k = i; ToolStripMenuItem it = new ToolStripMenuItem(Convert.ToString(Items[i]), null, delegate { SelectedIndex = k; }); it.ForeColor = Theme.Text; it.Checked = i == sel; m.Items.Add(it);
        }
        m.MinimumSize = new Size(Width, 0); m.Show(this, new Point(0, Height + 2));
        base.OnMouseUp(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        RectangleF r = new RectangleF(0.75f, 0.75f, Width - 2f, Height - 2f);
        using (GraphicsPath p = Theme.Round(r, 8 * Ui.K(g)))
        {
            using (SolidBrush b = new SolidBrush(hover ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, p);
            using (Pen pen = new Pen(hover ? Theme.Low : Theme.Line, 1f)) g.DrawPath(pen, p);
        }
        string t = SelectedItem == null ? "" : Convert.ToString(SelectedItem);
        using (Brush br = new SolidBrush(Theme.Text)) { StringFormat sf = new StringFormat(); sf.LineAlignment = StringAlignment.Center; sf.Trimming = StringTrimming.EllipsisCharacter; sf.FormatFlags = StringFormatFlags.NoWrap; g.DrawString(t, Font, br, new RectangleF(12, 0, Width - 38, Height), sf); }
        float cx = Width - 18, cy = Height / 2f; using (Pen pen = new Pen(Theme.Muted, 1.6f)) { g.DrawLine(pen, cx - 4, cy - 2, cx, cy + 2); g.DrawLine(pen, cx, cy + 2, cx + 4, cy - 2); }
    }
}

// a number with minus and plus buttons; typing digits works too
class DarkSpin : Control
{
    decimal val = 1, min = 0, max = 100, inc = 1; int hot = -1; string typing = null;
    public event EventHandler ValueChanged;
    public DarkSpin()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Panel; ForeColor = Theme.Text; Font = Ui.Reg(9.5f); Size = new Size(120, 34); TabStop = true;
    }
    public decimal Minimum { get { return min; } set { min = value; if (val < min) Value = min; } }
    public decimal Maximum { get { return max; } set { max = value; if (val > max) Value = max; } }
    public decimal Increment { get { return inc; } set { inc = value; } }
    public decimal Value { get { return val; } set { value = Math.Max(min, Math.Min(max, value)); typing = null; if (value == val) { Invalidate(); return; } val = value; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); } }
    int Zone(int x) { return x < 34 ? 0 : (x > Width - 34 ? 2 : 1); }
    protected override void OnMouseMove(MouseEventArgs e) { int z = Zone(e.X); if (z != hot) { hot = z; Cursor = z == 1 ? Cursors.IBeam : Cursors.Hand; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); int z = Zone(e.X); if (z == 0) Value = val - inc; else if (z == 2) Value = val + inc; base.OnMouseDown(e); }
    protected override void OnMouseWheel(MouseEventArgs e) { }
    protected override bool IsInputChar(char c) { return true; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Up) { Value = val + inc; e.Handled = true; } else if (e.KeyCode == Keys.Down) { Value = val - inc; e.Handled = true; }
        else if (e.KeyCode == Keys.Back && typing != null && typing.Length > 0) { typing = typing.Substring(0, typing.Length - 1); Invalidate(); }
        else if (e.KeyCode == Keys.Enter) Commit();
        base.OnKeyDown(e);
    }
    protected override void OnKeyPress(KeyPressEventArgs e) { if (e.KeyChar >= '0' && e.KeyChar <= '9' && (typing == null || typing.Length < 6)) { typing = (typing ?? "") + e.KeyChar; Invalidate(); e.Handled = true; } base.OnKeyPress(e); }
    protected override void OnLostFocus(EventArgs e) { Commit(); base.OnLostFocus(e); }
    void Commit() { if (typing == null) return; decimal v; string t = typing; typing = null; if (decimal.TryParse(t, out v)) Value = v; else Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        RectangleF r = new RectangleF(0.75f, 0.75f, Width - 2f, Height - 2f);
        using (GraphicsPath p = Theme.Round(r, 8 * Ui.K(g)))
        {
            using (SolidBrush b = new SolidBrush(Theme.Panel)) g.FillPath(b, p);
            using (Pen pen = new Pen(Focused ? Theme.Accent : Theme.Line, Focused ? 1.5f : 1f)) g.DrawPath(pen, p);
        }
        using (Pen pen = new Pen(hot == 0 ? Theme.Text : Theme.Muted, 1.6f)) g.DrawLine(pen, 12, Height / 2f, 22, Height / 2f);
        using (Pen pen = new Pen(hot == 2 ? Theme.Text : Theme.Muted, 1.6f)) { float x = Width - 17; g.DrawLine(pen, x - 5, Height / 2f, x + 5, Height / 2f); g.DrawLine(pen, x, Height / 2f - 5, x, Height / 2f + 5); }
        StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
        using (Brush br = new SolidBrush(typing != null ? Theme.Accent : Theme.Text)) g.DrawString(typing ?? val.ToString(), Font, br, new RectangleF(30, 0, Width - 60, Height), sf);
    }
}
