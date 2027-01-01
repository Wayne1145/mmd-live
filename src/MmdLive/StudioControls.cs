using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MmdLive;

// The look of the control window, after Apple's Human Interface Guidelines: semantic colours for
// a light and a dark appearance that follow the system, accent colour kept for the one primary
// action and for values, rounded rectangles for compact controls and a capsule for the large one.
// Text keeps at least 4.5:1 contrast. Sizes are 96-DPI pixels, which match macOS points.
internal static class Theme
{
    static readonly List<Action> bound = [];

    public static bool Dark { get; private set; } = SystemIsDark();

    static Color Pick(int light, int dark) => Color.FromArgb(unchecked((int)0xff000000) | (Dark ? dark : light));

    public static Color Window => Pick(0xF5F5F7, 0x1E1E20);
    public static Color Group => Pick(0xFFFFFF, 0x2A2A2D);
    public static Color Control => Pick(0xE9E9EB, 0x444448);
    public static Color Hover => Pick(0xDEDEE1, 0x525257);
    public static Color Track => Pick(0xE4E4E7, 0x3A3A3E);
    public static Color Selected => Pick(0xFFFFFF, 0x6C6C70);
    public static Color Separator => Pick(0xE3E3E6, 0x3C3C40);
    public static Color Label => Pick(0x1D1D1F, 0xF0F0F2);
    public static Color Secondary => Pick(0x66666B, 0xAEAEB2);
    public static Color Accent => Pick(0x1E6EF4, 0x1E6EF4);
    public static Color AccentHover => Pick(0x1A62DB, 0x3B82F6);
    public static Color OnAccent => Color.White;
    public static Color Value => Pick(0x1E6EF4, 0x0091FF);
    public static Color Seen => Pick(0x34C759, 0x30D158);

    // The picture sits on black in both appearances, like any video.
    public static readonly Color Stage = Color.Black;
    public static readonly Color OnStage = Color.FromArgb(0xAE, 0xAE, 0xB2);

    // Text styles of macOS (body 13, title 15, subheadline 11) in a serif. Running text takes the
    // medium weight to keep thin strokes legible; SimSun covers systems without the Noto fonts.
    static readonly string Strong = Installed("Noto Serif SC") ? "Noto Serif SC" : "SimSun",
        Family = Installed("Noto Serif SC Medium") ? "Noto Serif SC Medium" : Strong;

    static bool Installed(string family)
    {
        using var font = new Font(family, 9);
        return font.Name == family;
    }

    public static Font Body() => new(Family, 9.75f);

    public static Font Headline() => new(Strong, 9.75f, FontStyle.Bold);

    public static Font Title() => new(Strong, 11.25f, FontStyle.Bold);

    public static Font Subheadline() => new(Family, 8.5f);

    // Symbols that ship with Windows 10 and 11.
    public static Font Symbols(float size) => new("Segoe MDL2 Assets", size);

    // Applies colours now and again whenever the system appearance changes.
    public static void Bind(Control owner, Action apply)
    {
        apply();
        bound.Add(apply);
        owner.Disposed += (_, _) => bound.Remove(apply);
    }

    // True when the system switched between light and dark since the last call.
    public static bool Refresh()
    {
        if (SystemIsDark() == Dark)
            return false;
        Dark = !Dark;
        foreach (var apply in bound.ToArray())
            apply();
        return true;
    }

    static bool SystemIsDark() =>
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",
            1
        )
            is 0;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    // The title bar takes the window colour, so it reads as one surface with the toolbar.
    public static void TitleBar(Form form)
    {
        int dark = Dark ? 1 : 0,
            caption = ColorTranslator.ToWin32(Window);
        DwmSetWindowAttribute(form.Handle, 20, ref dark, 4);
        DwmSetWindowAttribute(form.Handle, 35, ref caption, 4);
    }

    // System labels indent their text by this much; drawn titles line up with them.
    public const int LabelInset = 3;

    public static float Dpi(Control c) => c.DeviceDpi / 96f;

    public static void Fill(Graphics g, RectangleF r, float radius, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        using var path = Round(r, radius);
        g.FillPath(brush, path);
    }

    public static void Ring(Graphics g, RectangleF r, float radius, Color color, float width)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        r.Inflate(-width / 2, -width / 2);
        using var pen = new Pen(color, width);
        using var path = Round(r, radius - width / 2);
        g.DrawPath(pen, path);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = Math.Max(.1f, Math.Min(2 * radius, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Text(
        Graphics g,
        string text,
        Font font,
        Rectangle box,
        Color color,
        TextFormatFlags align = TextFormatFlags.HorizontalCenter
    ) =>
        TextRenderer.DrawText(
            g,
            text,
            font,
            box,
            color,
            align
                | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix
                | TextFormatFlags.NoPadding
        );

    public static int Measure(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;

    public static Color Behind(Control c) => c.Parent?.BackColor ?? Window;
}

// A grouped form: rows in one rounded box, separated by inset hairlines.
internal sealed class FormGroup : TableLayoutPanel
{
    public FormGroup(params Control[] rows)
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        ColumnCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12, 1, 12, 1);
        Margin = new Padding(0, 0, 0, 6);
        foreach (var row in rows)
        {
            row.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            // Room for the hairline above the row.
            row.Margin = new Padding(0, 1, 0, 0);
            Controls.Add(row);
        }
        Theme.Bind(this, () => BackColor = Theme.Group);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = Theme.Dpi(this);
        g.Clear(Theme.Behind(this));
        Theme.Fill(g, ClientRectangle, 10 * k, BackColor);
        Theme.Ring(g, ClientRectangle, 10 * k, Theme.Separator, k);
        bool first = true;
        g.SmoothingMode = SmoothingMode.None;
        using var line = new SolidBrush(Theme.Separator);
        foreach (Control row in Controls)
        {
            if (!row.Visible)
                continue;
            if (!first)
                g.FillRectangle(line, Padding.Left, row.Top - row.Margin.Top, Width - Padding.Horizontal, k);
            first = false;
        }
    }
}

internal sealed class PushButton : Button
{
    string symbol = "";
    bool prominent,
        over,
        down;
    readonly Font symbols = Theme.Symbols(9f);

    public PushButton()
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer,
            true
        );
        Height = 28;
    }

    // The single most likely action of the window. Large, so it takes the capsule shape.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Prominent
    {
        get => prominent;
        set
        {
            prominent = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Capsule { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Symbol
    {
        get => symbol;
        set
        {
            symbol = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        over = true;
        base.OnMouseEnter(e);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        over = down = false;
        base.OnMouseLeave(e);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        down = e.Button == MouseButtons.Left;
        base.OnMouseDown(e);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        down = false;
        base.OnMouseUp(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = Theme.Dpi(this),
            radius = Capsule ? Height / 2f : 6 * k;
        g.Clear(Theme.Behind(this));
        bool lit = over && Enabled;
        var fill = prominent
            ? lit || down ? Theme.AccentHover : Theme.Accent
            : lit || down ? Theme.Hover : Theme.Control;
        var ink = !Enabled ? Theme.Secondary : prominent ? Theme.OnAccent : Theme.Label;
        Theme.Fill(g, ClientRectangle, radius, fill);
        int text = Text.Length > 0 && symbol != Text ? Theme.Measure(Text, Font) : 0,
            mark = symbol.Length > 0 ? Theme.Measure(symbol, symbols) : 0,
            gap = text > 0 && mark > 0 ? (int)(6 * k) : 0;
        int x = Math.Max((int)(6 * k), (Width - text - mark - gap) / 2);
        if (mark > 0)
            Theme.Text(g, symbol, symbols, new(x, 0, mark + 2, Height), ink, TextFormatFlags.Left);
        if (text > 0)
            Theme.Text(g, Text, Font, new(x + mark + gap, 0, Width - x - mark - gap, Height), ink, TextFormatFlags.Left);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, ClientRectangle, radius, prominent ? Theme.Label : Theme.Value, 2 * k);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            symbols.Dispose();
        base.Dispose(disposing);
    }
}

// Shows the chosen colour and opens the system colour picker.
internal sealed class ColorWell : Button
{
    public ColorWell()
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer,
            true
        );
        Size = new Size(44, 24);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Chosen
    {
        get => field;
        set
        {
            field = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = Theme.Dpi(this);
        g.Clear(Theme.Behind(this));
        Theme.Fill(g, ClientRectangle, 6 * k, Theme.Control);
        // Concentric with the frame: its radius less the 3 px inset.
        var inner = RectangleF.Inflate(ClientRectangle, -3 * k, -3 * k);
        Theme.Fill(g, inner, 3 * k, Chosen);
        Theme.Ring(g, inner, 3 * k, Color.FromArgb(50, Theme.Label), k);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, ClientRectangle, 6 * k, Theme.Value, 2 * k);
    }
}

// A row of mutually exclusive buttons with a ComboBox-like SelectedIndex.
internal sealed class Segmented : TableLayoutPanel
{
    sealed class Segment : RadioButton
    {
        public Segment() =>
            SetStyle(
                ControlStyles.UserPaint
                    | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer,
                true
            );

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float k = Theme.Dpi(this);
            g.Clear(Theme.Track);
            if (Checked)
            {
                // Concentric with the track: its radius less the 2 px inset.
                Theme.Fill(g, ClientRectangle, 5 * k, Theme.Selected);
                Theme.Ring(g, ClientRectangle, 5 * k, Color.FromArgb(28, Color.Black), k);
            }
            Theme.Text(g, Text, Font, ClientRectangle, Theme.Label);
            if (Focused && ShowFocusCues)
                Theme.Ring(g, ClientRectangle, 5 * k, Theme.Value, 2 * k);
        }
    }

    readonly List<Segment> items = [];
    public event EventHandler? SelectedIndexChanged;

    public Segmented(params string[] labels)
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        ColumnCount = labels.Length;
        RowCount = 1;
        Height = 28;
        Padding = new Padding(2);
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var label in labels)
        {
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / labels.Length));
            var item = new Segment
            {
                Text = label,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
            };
            item.CheckedChanged += (_, _) =>
            {
                item.Invalidate();
                if (item.Checked)
                    SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            };
            Controls.Add(item, items.Count, 0);
            items.Add(item);
        }
        items[0].Checked = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Behind(this));
        Theme.Fill(e.Graphics, ClientRectangle, 7 * Theme.Dpi(this), Theme.Track);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => items.FindIndex(r => r.Checked);
        set => items[Math.Clamp(value, 0, items.Count - 1)].Checked = true;
    }
}

// A form row: title, slider, live value.
internal sealed class Slider : Control
{
    const int TitleWidth = 64,
        ValueWidth = 44;
    readonly string unit;
    readonly int min,
        max;
    int value;
    bool dragging;
    public event EventHandler? ValueChanged;

    public Slider(string title, int min, int max, string unit)
    {
        (this.min, this.max, this.unit) = (min, max, unit);
        value = Math.Clamp(0, min, max);
        SetStyle(
            ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.Selectable,
            true
        );
        Text = AccessibleName = title;
        AccessibleRole = AccessibleRole.Slider;
        TabStop = true;
        Height = 40;
        Margin = Padding.Empty;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => value;
        set
        {
            int next = Math.Clamp(value, min, max);
            if (next == this.value)
                return;
            this.value = next;
            AccessibleDescription = next + unit;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    RectangleF Rail
    {
        get
        {
            float k = Theme.Dpi(this),
                left = (TitleWidth + 12) * k;
            return new(left, Height / 2f - 2 * k, Math.Max(1, Width - left - (ValueWidth + 12) * k), 4 * k);
        }
    }

    void Follow(int x) =>
        Value = (int)MathF.Round(min + Math.Clamp((x - Rail.X) / Rail.Width, 0, 1) * (max - min));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.X < Rail.X - 12 * Theme.Dpi(this))
            return;
        Focus();
        dragging = true;
        Follow(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging)
            Follow(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragging = false;
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override bool IsInputKey(Keys key) =>
        key is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(key);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int page = Math.Max(1, (max - min) / 10);
        int? next = e.KeyCode switch
        {
            Keys.Left or Keys.Down => value - 1,
            Keys.Right or Keys.Up => value + 1,
            Keys.PageDown => value - page,
            Keys.PageUp => value + page,
            Keys.Home => min,
            Keys.End => max,
            _ => null,
        };
        if (next is not { } to)
            return;
        Value = to;
        e.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = Theme.Dpi(this);
        g.Clear(Theme.Behind(this));
        Theme.Text(g, Text, Font, new((int)(Theme.LabelInset * k), 0, (int)(TitleWidth * k), Height), Theme.Label, TextFormatFlags.Left);
        int box = (int)(ValueWidth * k);
        Theme.Text(g, value + unit, Font, new(Width - box, 0, box, Height), Theme.Secondary, TextFormatFlags.Right);
        var rail = Rail;
        Theme.Fill(g, rail, rail.Height / 2, Theme.Control);
        float at = rail.X + rail.Width * (value - min) / (max - min);
        // A range through zero fills from zero, so the sign is visible.
        float from = rail.X + rail.Width * (Math.Clamp(0, min, max) - min) / (max - min);
        if (Math.Abs(at - from) > 1)
            Theme.Fill(
                g,
                new(Math.Min(at, from), rail.Y, Math.Abs(at - from), rail.Height),
                rail.Height / 2,
                Theme.Value
            );
        var knob = new RectangleF(at - 10 * k, (Height - 14 * k) / 2, 20 * k, 14 * k);
        knob.X = Math.Clamp(knob.X, rail.X, rail.Right - knob.Width);
        Theme.Fill(g, new(knob.X, knob.Y + k, knob.Width, knob.Height), 7 * k, Color.FromArgb(36, Color.Black));
        Theme.Fill(g, knob, 7 * k, Color.White);
        Theme.Ring(g, knob, 7 * k, Color.FromArgb(38, Color.Black), k);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, RectangleF.Inflate(knob, 3 * k, 3 * k), 10 * k, Theme.Value, 2 * k);
    }
}

// A form row with its title leading and a switch trailing.
internal sealed class Switch : CheckBox
{
    public Switch()
    {
        SetStyle(
            ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,
            true
        );
        Height = 40;
        Margin = Padding.Empty;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = Theme.Dpi(this);
        g.Clear(Theme.Behind(this));
        Theme.Text(g, Text, Font, new((int)(Theme.LabelInset * k), 0, Width - (int)(48 * k), Height), Theme.Label, TextFormatFlags.Left);
        var track = new RectangleF(Width - 36 * k, (Height - 20 * k) / 2, 36 * k, 20 * k);
        Theme.Fill(g, track, 10 * k, Checked ? Theme.Value : Theme.Hover);
        var knob = new RectangleF(Checked ? track.Right - 20 * k : track.X + 2 * k, track.Y + 2 * k, 18 * k, 16 * k);
        Theme.Fill(g, knob, 8 * k, Color.White);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, RectangleF.Inflate(track, 0, 0), 10 * k, Theme.Label, 2 * k);
    }
}

internal sealed class PopUpButton : ComboBox
{
    readonly Font symbols = Theme.Symbols(7f);

    public PopUpButton()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        Theme.Bind(
            this,
            () =>
            {
                BackColor = Theme.Group;
                ForeColor = Theme.Label;
            }
        );
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Owner-drawn lists take their height from the item, which does not scale by itself.
        ItemHeight = (int)(22 * Theme.Dpi(this));
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0)
            return;
        bool hot = (e.State & DrawItemState.Selected) != 0;
        using var back = new SolidBrush(hot ? Theme.Accent : Theme.Group);
        e.Graphics.FillRectangle(back, e.Bounds);
        int pad = (int)(8 * Theme.Dpi(this));
        var box = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - 2 * pad, e.Bounds.Height);
        Theme.Text(
            e.Graphics,
            GetItemText(Items[e.Index])!,
            Font,
            box,
            hot ? Theme.OnAccent : Theme.Label,
            TextFormatFlags.Left
        );
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0xF)
            return;
        // Paint the closed button over the system one.
        using var g = Graphics.FromHwnd(Handle);
        using var canvas = BufferedGraphicsManager.Current.Allocate(g, ClientRectangle);
        var c = canvas.Graphics;
        float k = Theme.Dpi(this);
        c.Clear(Theme.Behind(this));
        Theme.Fill(c, ClientRectangle, 6 * k, Theme.Control);
        int pad = (int)(10 * k),
            arrows = (int)(24 * k);
        Theme.Text(c, Text, Font, new(pad, 0, Width - pad - arrows, Height), Theme.Label, TextFormatFlags.Left);
        int half = Height / 2;
        Theme.Text(c, "\uE70E", symbols, new(Width - arrows, half - (int)(10 * k), arrows, (int)(10 * k)), Theme.Label);
        Theme.Text(c, "\uE70D", symbols, new(Width - arrows, half, arrows, (int)(10 * k)), Theme.Label);
        if (Focused && ShowFocusCues)
            Theme.Ring(c, ClientRectangle, 6 * k, Theme.Value, 2 * k);
        canvas.Render(g);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            symbols.Dispose();
        base.Dispose(disposing);
    }
}

// One tracked part in the toolbar. Information, not a control, so it has no button shape. The mark
// changes from a ring to a filled tick as well as in colour.
internal sealed class TrackingMark : Control
{
    bool on;

    public TrackingMark(string name)
    {
        SetStyle(
            ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer,
            true
        );
        Text = name;
        AutoSize = true;
        Margin = new Padding(0, 0, 14, 0);
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleDescription = "未追踪";
    }

    public override Size GetPreferredSize(Size proposed)
    {
        float k = Theme.Dpi(this);
        return new(Theme.Measure(Text, Font) + (int)(20 * k), (int)(28 * k));
    }

    public void Set(bool seen)
    {
        if (seen == on)
            return;
        on = seen;
        AccessibleDescription = on ? "已追踪" : "未追踪";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = Theme.Dpi(this),
            d = 13 * k;
        g.Clear(Theme.Behind(this));
        var mark = new RectangleF(0, (Height - d) / 2, d, d);
        if (on)
        {
            Theme.Fill(g, mark, d / 2, Theme.Seen);
            using var tick = new Pen(Theme.Dark ? Color.Black : Color.White, 1.6f * k)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(
                tick,
                [
                    new PointF(mark.X + 3.6f * k, mark.Y + 6.8f * k),
                    new PointF(mark.X + 5.7f * k, mark.Y + 8.9f * k),
                    new PointF(mark.X + 9.4f * k, mark.Y + 4.4f * k),
                ]
            );
        }
        else
            Theme.Ring(g, mark, d / 2, Theme.Secondary, 1.2f * k);
        int text = (int)(18 * k);
        Theme.Text(
            g,
            Text,
            Font,
            new(text, 0, Width - text, Height),
            on ? Theme.Label : Theme.Secondary,
            TextFormatFlags.Left
        );
    }
}

// Scrolls its column of groups with a slim overlay bar that only shows when there is more.
internal sealed class ScrollColumn : Panel
{
    readonly FlowLayoutPanel column = new()
    {
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Margin = Padding.Empty,
    };
    readonly Panel knob = new() { AccessibleName = "滚动条" };
    int grabbed = -1;

    public ScrollColumn(Padding padding)
    {
        column.Padding = padding;
        Controls.Add(knob);
        Controls.Add(column);
        column.Scroll += (_, _) => Place();
        column.MouseWheel += (_, _) => Place();
        column.Layout += (_, _) => Place();
        knob.Paint += (_, e) =>
        {
            e.Graphics.Clear(Theme.Window);
            Theme.Fill(e.Graphics, knob.ClientRectangle, knob.Width / 2f, Theme.Secondary);
        };
        knob.MouseDown += (_, e) => grabbed = e.Y;
        knob.MouseUp += (_, _) => grabbed = -1;
        knob.MouseMove += (_, e) =>
        {
            if (grabbed < 0)
                return;
            float share = (float)(knob.Top + e.Y - grabbed) / Math.Max(1, Height - knob.Height);
            column.AutoScrollPosition = new Point(
                0,
                (int)(Math.Clamp(share, 0, 1) * (column.DisplayRectangle.Height - column.ClientSize.Height))
            );
            Place();
        };
    }

    public ControlCollection Rows => column.Controls;

    public void ToTop() => column.AutoScrollPosition = Point.Empty;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // The system bar stays for the keyboard and assistive tools but lies outside the clip.
        column.Bounds = new(0, 0, Width + SystemInformation.VerticalScrollBarWidth * 2, Height);
        Place();
    }

    void Place()
    {
        int all = column.DisplayRectangle.Height;
        knob.Visible = all > Height + 1;
        if (!knob.Visible)
            return;
        float k = Theme.Dpi(this);
        int length = Math.Max((int)(36 * k), Height * Height / all);
        float share = -column.AutoScrollPosition.Y / (float)Math.Max(1, all - Height);
        knob.Bounds = new(
            Width - (int)(8 * k),
            (int)(4 * k + share * (Height - length - 8 * k)),
            (int)(5 * k),
            length
        );
    }
}
