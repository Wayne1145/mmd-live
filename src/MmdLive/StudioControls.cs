using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MmdLive;

// The look of the console, after Apple's Human Interface Guidelines for macOS 27: controls and
// settings float on Liquid Glass above the picture, fills on the glass are translucent, the accent
// colour is kept for the one primary action and for values, and corners are concentric. Light and
// dark follow the system. Sizes are 96-DPI pixels, which match macOS points.
internal static class Theme
{
    static readonly List<Action> bound = [];

    public static bool Dark { get; private set; } = Setting("AppsUseLightTheme") is 0;

    // Windows' "transparency effects" switch: when off, glass becomes a solid surface.
    public static bool Solid { get; private set; } = Setting("EnableTransparency") is 0;

    static Color Pick(int light, int dark) => Color.FromArgb(unchecked((int)0xff000000) | (Dark ? dark : light));

    public static Color Window => Pick(0xF5F5F7, 0x1E1E20);
    // Translucent black on light glass, translucent white on dark glass.
    static Color Veil(int light, int dark) => Dark ? Color.FromArgb(dark, Color.White) : Color.FromArgb(light, Color.Black);

    public static Color Over(Color veil, Color back)
    {
        int Mix(int a, int b) => (a * veil.A + b * (255 - veil.A)) / 255;
        return Color.FromArgb(Mix(veil.R, back.R), Mix(veil.G, back.G), Mix(veil.B, back.B));
    }

    public static Color Group => Pick(0xFFFFFF, 0x2A2A2D);
    public static Color Control => Veil(20, 34);
    public static Color Hover => Veil(34, 54);
    public static Color Track => Veil(18, 26);
    public static Color Selected => Dark ? Color.FromArgb(74, Color.White) : Color.White;
    public static Color Separator => Veil(24, 24);
    public static Color Label => Pick(0x1D1D1F, 0xF0F0F2);
    public static Color Secondary => Pick(0x55555A, 0xBDBDC2);
    public static Color Accent => Pick(0x1E6EF4, 0x1E6EF4);
    public static Color AccentHover => Pick(0x1A62DB, 0x3B82F6);
    public static Color OnAccent => Color.White;
    public static Color Value => Pick(0x1E6EF4, 0x0091FF);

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
        bool dark = Setting("AppsUseLightTheme") is 0,
            solid = Setting("EnableTransparency") is 0;
        if (dark == Dark && solid == Solid)
            return false;
        (Dark, Solid) = (dark, solid);
        foreach (var apply in bound.ToArray())
            apply();
        return true;
    }

    static object? Setting(string name) =>
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            name,
            1
        );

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

    // Lets the system round the corners of a window that has no frame of its own.
    public static void RoundWindow(nint window)
    {
        int round = 2;
        DwmSetWindowAttribute(window, 33, ref round, 4);
    }

    // The list of a drop-down that the system draws itself.
    public static void RoundList(ComboBox menu)
    {
        var info = new ListInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<ListInfo>() };
        if (GetComboBoxInfo(menu.Handle, ref info))
            RoundWindow(info.List);
    }

    struct ListInfo
    {
        public int Size;
        public Rectangle Item,
            Button;
        public int State;
        public nint Combo,
            Edit,
            List;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetComboBoxInfo(nint combo, ref ListInfo info);

    public static void RoundRegion(Control c, float radius)
    {
        using var path = Round(new(0, 0, c.Width, c.Height), radius * Dpi(c));
        c.Region = new Region(path);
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

    public static readonly float SystemDpi = ScreenDpi();

    static float ScreenDpi()
    {
        using var g = Graphics.FromHwnd(0);
        return g.DpiX;
    }

    static readonly Graphics scratch = Scratch();

    static Graphics Scratch()
    {
        var pixel = new Bitmap(1, 1);
        pixel.SetResolution(SystemDpi, SystemDpi);
        return Graphics.FromImage(pixel);
    }

    static StringFormat Format(StringAlignment across, StringAlignment down, bool wrap) =>
        new(StringFormat.GenericTypographic)
        {
            Alignment = across,
            LineAlignment = down,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = wrap ? 0 : StringFormatFlags.NoWrap,
        };

    static readonly StringFormat left = Format(StringAlignment.Near, StringAlignment.Center, false),
        middle = Format(StringAlignment.Center, StringAlignment.Center, false),
        right = Format(StringAlignment.Far, StringAlignment.Center, false),
        wrapped = Format(StringAlignment.Near, StringAlignment.Near, true);

    static void Text(Graphics g, string text, Font font, RectangleF box, Color color, StringFormat format)
    {
        // Greyscale smoothing is the only kind that works on a transparent layer.
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, box, format);
    }

    public static void Text(
        Graphics g,
        string text,
        Font font,
        Rectangle box,
        Color color,
        TextFormatFlags align = TextFormatFlags.HorizontalCenter
    ) =>
        Text(
            g,
            text,
            font,
            box,
            color,
            align == TextFormatFlags.Left ? left : align == TextFormatFlags.Right ? right : middle
        );

    // Labels and the bone list, which the system would draw with a background.
    public static void Paragraph(Graphics g, Control c)
    {
        bool lines = c is TextBox || c.AutoSize && c.MaximumSize.Width > 0;
        float inset = LabelInset * Dpi(c);
        Text(g, c.Text, c.Font, new(inset, 0, c.Width - inset, c.Height), c.ForeColor, lines ? wrapped : left);
    }

    public static int Measure(string text, Font font) =>
        (int)MathF.Ceiling(scratch.MeasureString(text, font, 9999, left).Width);

    public static Color Behind(Control c) => c.Parent?.BackColor ?? Window;
}

// One section of the inspector: its title and rows lie directly on the glass, below a hairline.
internal sealed class FormGroup : TableLayoutPanel, IDrawn
{
    public FormGroup(params Control[] rows)
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        ColumnCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(4, 12, 4, 10);
        Margin = Padding.Empty;
        foreach (var row in rows)
        {
            row.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            row.Margin = Padding.Empty;
            Controls.Add(row);
        }
        Theme.Bind(this, () => BackColor = Theme.Window);
    }

    // The first section needs no line above it.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Ruled { get; set; }

    public void Draw(Graphics g)
    {
        if (!Ruled)
            return;
        float k = Theme.Dpi(this);
        g.SmoothingMode = SmoothingMode.None;
        using var line = new SolidBrush(Theme.Separator);
        g.FillRectangle(line, 7 * k, 0, Width - 14 * k, Math.Max(1, MathF.Round(k / 2)));
    }
}

internal sealed class PushButton : Button, IDrawn
{
    string symbol = "";
    bool prominent,
        over,
        down;
    readonly Font symbols = Theme.Symbols(9f);
    readonly Spring press = new(0, 560, 24),
        light = new(0, 260, 30),
        filled = new(0, 260, 30);
    readonly Pull pull = new(5);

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
            filled.To(value ? 1 : 0, Invalidate);
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Glass { get; set; }

    // For buttons of glass, which the surface draws: how far pressed, lit and tinted.
    internal Pull Pull => pull;
    internal float Pressed => press.Value;
    internal float Lit => light.Value;
    internal float Filled => Math.Clamp(filled.Value, 0, 1);

    void Animate()
    {
        press.To(down ? 1 : 0, Invalidate);
        light.To(down ? 1 : over && Enabled ? .5f : 0, Invalidate);
    }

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
        Animate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        over = down = false;
        pull.Up(Invalidate);
        base.OnMouseLeave(e);
        Animate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        down = e.Button == MouseButtons.Left;
        if (down)
            pull.Down(e.Location);
        base.OnMouseDown(e);
        Animate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        pull.Move(e.Location, Theme.Dpi(this), Invalidate);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        down = false;
        pull.Up(Invalidate);
        base.OnMouseUp(e);
        Animate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Behind(this));
        Draw(e.Graphics);
    }

    public void Draw(Graphics g)
    {
        float k = Theme.Dpi(this),
            radius = Height / 2f;
        // Glass buttons are drawn by the surface behind their text.
        if (!Glass)
        {
            float scale = 1 - .07f * press.Value;
            var shape = pull.Shape(ClientRectangle, k);
            g.TranslateTransform(shape.X + shape.Width / 2, shape.Y + shape.Height / 2);
            g.ScaleTransform(shape.Width / Width * scale, shape.Height / Height * scale);
            g.TranslateTransform(-Width / 2f, -Height / 2f);
            Theme.Fill(
                g,
                ClientRectangle,
                radius,
                prominent ? (over || down ? Theme.AccentHover : Theme.Accent)
                    : over || down ? Theme.Hover
                    : Theme.Control
            );
        }
        var ink = !Enabled ? Theme.Secondary : prominent ? Theme.OnAccent : Theme.Label;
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
internal sealed class ColorWell : Button, IDrawn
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
        e.Graphics.Clear(Theme.Behind(this));
        Draw(e.Graphics);
    }

    public void Draw(Graphics g)
    {
        float k = Theme.Dpi(this);
        Theme.Fill(g, ClientRectangle, Height / 2f, Theme.Control);
        // Concentric with the frame: its radius less the 3 px inset.
        var inner = RectangleF.Inflate(ClientRectangle, -3 * k, -3 * k);
        Theme.Fill(g, inner, inner.Height / 2, Chosen);
        Theme.Ring(g, inner, inner.Height / 2, Color.FromArgb(50, Theme.Label), k);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, ClientRectangle, Height / 2f, Theme.Value, 2 * k);
    }
}

// A row of mutually exclusive buttons with a ComboBox-like SelectedIndex. The thumb slides.
internal sealed class Segmented : TableLayoutPanel, IDrawn, ILensed
{
    sealed class Segment : RadioButton, IDrawn
    {
        public Segment() =>
            SetStyle(
                ControlStyles.UserPaint
                    | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer,
                true
            );

        // Without glass the segment is opaque, so it repeats the part of the track behind it.
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Behind(this));
            var saved = e.Graphics.Save();
            e.Graphics.TranslateTransform(-Left, -Top);
            ((Segmented)Parent!).Draw(e.Graphics);
            e.Graphics.Restore(saved);
            Draw(e.Graphics);
        }

        public void Draw(Graphics g)
        {
            // macOS 27 marks a selection with heavier text as well.
            Theme.Text(g, Text, Checked ? bold : Font, ClientRectangle, Theme.Label);
            if (Focused && ShowFocusCues)
                Theme.Ring(g, ClientRectangle, Height / 2f, Theme.Value, 2 * Theme.Dpi(this));
        }
    }

    static readonly Font bold = Theme.Headline();
    readonly Spring thumb = new(0, 420, 24),
        lift = new(0, 480, 26);
    readonly Jelly jelly = new();
    readonly Throw thrown = new();
    bool held,
        dragged;
    int from;

    float Step => (Width - Padding.Horizontal) / (float)items.Count;

    // The thumb is glass while it is held or under way, and sets when it arrives.
    void Moved()
    {
        bool away = Math.Abs(thumb.Value - thumb.Target) > .06f;
        lift.To(held ? 1 : away ? .8f : 0, Repaint);
        jelly.Follow(thumb.Speed * Step / Theme.Dpi(this), Repaint);
        Repaint();
    }

    void Repaint() => Invalidate(true);

    RectangleF Thumb =>
        jelly.Shape(
            new(Padding.Left + Step * thumb.Value, Padding.Top, Step, Height - Padding.Vertical)
        );

    public Knob? Lens => lift.Value > .02f ? new(Thumb, lift.Value, jelly.Flow) : null;

    void Grab(int x, int index)
    {
        (held, dragged, from) = (true, false, x);
        thrown.Start(x);
        thumb.Settle(index, Moved);
        Moved();
    }

    void Drag(int x)
    {
        if (!held || !dragged && Math.Abs(x - from) < 4 * Theme.Dpi(this))
            return;
        dragged = true;
        thrown.Add(x);
        float at = (x - Padding.Left) / Step - .5f,
            last = items.Count - 1,
            inside = Math.Clamp(at, 0, last);
        // Past an end it gives way a little.
        thumb.Hold(inside + .1f * MathF.Tanh(at - inside), Moved);
    }

    void Release()
    {
        held = false;
        // A flick is enough to reach the next one.
        float speed = dragged ? thrown.Speed / Step : 0;
        if (dragged)
            SelectedIndex = (int)MathF.Round(Math.Clamp(thumb.Value + Math.Clamp(speed * .08f, -.5f, .5f), 0, items.Count - 1));
        thumb.Settle(SelectedIndex, Moved, 9);
        Moved();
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
                if (!item.Checked)
                    return;
                thumb.Settle(items.IndexOf(item), Moved, 9);
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            };
            item.MouseDown += (_, e) => Grab(item.Left + e.X, items.IndexOf(item));
            item.MouseMove += (_, e) => Drag(item.Left + e.X);
            item.MouseUp += (_, _) => Release();
            Controls.Add(item, items.Count, 0);
            items.Add(item);
        }
        items[0].Checked = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Behind(this));
        Draw(e.Graphics);
    }

    public void Draw(Graphics g)
    {
        float k = Theme.Dpi(this);
        Theme.Fill(g, ClientRectangle, Height / 2f, Theme.Track);
        if (Lens != null)
            return;
        var box = Thumb;
        Theme.Fill(g, new(box.X, box.Y + k, box.Width, box.Height), box.Height / 2, Color.FromArgb(22, Color.Black));
        Theme.Fill(g, box, box.Height / 2, Theme.Selected);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => items.FindIndex(r => r.Checked);
        set => items[Math.Clamp(value, 0, items.Count - 1)].Checked = true;
    }
}

// A form row: title, slider, live value.
internal sealed class Slider : Control, IDrawn, ILensed
{
    const int TitleWidth = 64,
        ValueWidth = 44;
    readonly string unit;
    readonly int min,
        max,
        rest;
    int value;
    bool dragging,
        caught;
    float grip;
    readonly Throw thrown = new();
    bool coasting;
    readonly Spring lift = new(0, 480, 18),
        at = new(0, 900, 42, .0005f);
    readonly Jelly jelly = new();
    public event EventHandler? ValueChanged;

    // Rest is the usual value, where the knob catches lightly when it comes near.
    public Slider(string title, int min, int max, int rest, string unit)
    {
        (this.min, this.max, this.rest, this.unit) = (min, max, rest, unit);
        value = Math.Clamp(0, min, max);
        at.Jump(Share);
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
            if (!dragging && !coasting)
                at.Settle(Share, Moved);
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

    float Share => (value - min) / (float)(max - min);
    float Rest => (rest - min) / (float)(max - min);

    RectangleF Grip
    {
        get
        {
            float k = Theme.Dpi(this);
            var rail = Rail;
            // Past an end it gives way like rubber, whether it was pulled there or thrown.
            float way = (rail.Width - 22 * k) * at.Value,
                inside = Math.Clamp(way, 0, rail.Width - 22 * k),
                give = 16 * k,
                x = rail.X + inside + give * MathF.Tanh((way - inside) / give);
            return jelly.Shape(new(x, (Height - 14 * k) / 2, 22 * k, 14 * k));
        }
    }

    public Knob? Lens => lift.Value > .02f ? new(Grip, lift.Value, jelly.Flow) : null;

    void Moved()
    {
        jelly.Follow(at.Speed * Rail.Width / Theme.Dpi(this), Invalidate);
        if (coasting)
        {
            bool end = at.Value is <= 0 or >= 1;
            Value = At(at.Value);
            coasting = !end && at.Speed != 0;
            // It runs into the end of the rail and bounces back once.
            if (end)
                at.Settle(Share, Moved, 5);
        }
        Invalidate();
    }

    int At(float share) => (int)MathF.Round(min + Math.Clamp(share, 0, 1) * (max - min));

    // Where on the rail the pointer is; below 0 and above 1 it lies past the ends.
    float Under(int x)
    {
        float k = Theme.Dpi(this);
        var rail = Rail;
        return (x - rail.X - 11 * k) / (rail.Width - 22 * k);
    }

    // Takes hold within 5 points of the usual value and lets go again at 8.
    float Caught(float share)
    {
        float reach = (caught ? 8 : 5) * Theme.Dpi(this) / (Rail.Width - 22 * Theme.Dpi(this));
        caught = Math.Abs(share - Rest) < reach;
        return caught ? Rest : share;
    }

    void Follow(int x)
    {
        float share = Under(x) - grip;
        thrown.Add(share);
        share = Caught(share);
        float inside = Math.Clamp(share, 0, 1);
        Value = At(inside);
        // The knob follows the pointer itself, not the whole numbers it passes.
        at.Hold(inside + .09f * MathF.Tanh((share - inside) * 2), Moved);
        Invalidate();
    }

    void Release()
    {
        dragging = false;
        float speed = Math.Clamp(thrown.Speed, -6, 6);
        // Placed with care, it stays where it was let go; thrown, it runs on.
        coasting = Math.Abs(speed) > .45f && at.Value is > 0 and < 1;
        if (coasting)
        {
            float end = at.Value + speed * Spring.Friction;
            at.Coast(speed, end is > 0 and < 1 ? Caught(end) : end, Moved);
        }
        else
            at.Settle(Share, Moved);
        lift.To(0, Invalidate);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.X < Rail.X - 12 * Theme.Dpi(this))
            return;
        Focus();
        dragging = true;
        coasting = false;
        // Held where it was taken, so the knob does not jump under the pointer.
        grip = RectangleF.Inflate(Grip, 4, Height).Contains(e.Location) ? Under(e.X) - at.Value : 0;
        caught = value == rest;
        thrown.Start(Under(e.X) - grip);
        lift.To(1, Invalidate);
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
        if (dragging)
            Release();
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
        coasting = false;
        Value = to;
        e.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Behind(this));
        Draw(e.Graphics);
    }

    public void Draw(Graphics g)
    {
        float k = Theme.Dpi(this);
        Theme.Text(g, Text, Font, new((int)(Theme.LabelInset * k), 0, (int)(TitleWidth * k), Height), Theme.Label, TextFormatFlags.Left);
        int box = (int)(ValueWidth * k);
        Theme.Text(g, value + unit, Font, new(Width - box, 0, box, Height), Theme.Secondary, TextFormatFlags.Right);
        var rail = Rail;
        Theme.Fill(g, rail, rail.Height / 2, Theme.Control);
        // A small notch shows where the knob catches.
        if (rest > min && rest < max)
            Theme.Fill(
                g,
                new(rail.X + 11 * k + (rail.Width - 22 * k) * Rest - k, rail.Y - 5 * k, 2 * k, 3 * k),
                k,
                Color.FromArgb(150, Theme.Secondary)
            );
        var knob = Grip;
        float to = knob.X + knob.Width / 2;
        // A range through zero fills from zero, so the sign is visible.
        float from = min >= 0 ? rail.X : rail.X + 11 * k + (rail.Width - 22 * k) * -min / (max - min);
        if (Math.Abs(to - from) > 1)
            Theme.Fill(
                g,
                new(Math.Min(to, from), rail.Y, Math.Abs(to - from), rail.Height),
                rail.Height / 2,
                Theme.Value
            );
        if (Lens != null)
            return;
        Theme.Fill(g, new(knob.X, knob.Y + k, knob.Width, knob.Height), knob.Height / 2, Color.FromArgb(36, Color.Black));
        Theme.Fill(g, knob, knob.Height / 2, Color.White);
        Theme.Ring(g, knob, knob.Height / 2, Color.FromArgb(38, Color.Black), k);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, RectangleF.Inflate(knob, 3 * k, 3 * k), 10 * k, Theme.Value, 2 * k);
    }
}

// A form row with its title leading and a switch trailing.
internal sealed class Switch : CheckBox, IDrawn, ILensed
{
    readonly Spring slide = new(0, 420, 24),
        lift = new(0, 480, 26);
    readonly Jelly jelly = new();
    readonly Throw thrown = new();
    bool held,
        dragged;
    int from;

    void Moved()
    {
        bool away = Math.Abs(slide.Value - slide.Target) > .08f;
        lift.To(held ? 1 : away ? .8f : 0, Invalidate);
        // A short way, so the same push shows at lower speeds.
        jelly.Follow(slide.Speed * 30, Invalidate);
        Invalidate();
    }

    RectangleF Track
    {
        get
        {
            float k = Theme.Dpi(this);
            return new(Width - 40 * k, (Height - 20 * k) / 2, 40 * k, 20 * k);
        }
    }

    RectangleF Grip
    {
        get
        {
            float k = Theme.Dpi(this);
            var track = Track;
            return jelly.Shape(new(track.X + (2 + 12 * slide.Value) * k, track.Y + 2 * k, 24 * k, 16 * k));
        }
    }

    public Knob? Lens => lift.Value > .02f ? new(Grip, lift.Value, jelly.Flow) : null;

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        slide.Settle(Checked ? 1 : 0, Moved, 9);
        Moved();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        (held, dragged, from) = (true, false, e.X);
        thrown.Start(Checked ? 1 : 0);
        Moved();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        float k = Theme.Dpi(this),
            way = (e.X - from) / (12 * k);
        if (!held || !dragged && Math.Abs(way) < .35f)
            return;
        dragged = true;
        float at = way + (Checked ? 1 : 0),
            inside = Math.Clamp(at, 0, 1);
        thrown.Add(at);
        slide.Hold(inside + .18f * MathF.Tanh(at - inside), Moved);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        held = false;
        // After a drag the knob's place decides, not the click.
        AutoCheck = !dragged;
        base.OnMouseUp(e);
        AutoCheck = true;
        if (dragged)
            Checked = slide.Value + thrown.Speed * .1f > .5f;
        slide.Settle(Checked ? 1 : 0, Moved, 9);
        Moved();
    }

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
        e.Graphics.Clear(Theme.Behind(this));
        Draw(e.Graphics);
    }

    public void Draw(Graphics g)
    {
        float k = Theme.Dpi(this);
        Theme.Text(g, Text, Font, new((int)(Theme.LabelInset * k), 0, Width - (int)(48 * k), Height), Theme.Label, TextFormatFlags.Left);
        var track = Track;
        float on = Math.Clamp(slide.Value, 0, 1);
        Theme.Fill(g, track, 10 * k, Theme.Hover);
        Theme.Fill(g, track, 10 * k, Color.FromArgb((int)(255 * on), Theme.Value));
        if (Lens == null)
            Theme.Fill(g, Grip, Grip.Height / 2, Color.White);
        if (Focused && ShowFocusCues)
            Theme.Ring(g, RectangleF.Inflate(track, 0, 0), 10 * k, Theme.Label, 2 * k);
    }
}

internal sealed class PopUpButton : ComboBox, IDrawn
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
        float k = Theme.Dpi(this);
        using var back = new SolidBrush(Theme.Group);
        e.Graphics.FillRectangle(back, e.Bounds);
        if (hot)
            Theme.Fill(e.Graphics, RectangleF.Inflate(e.Bounds, -4 * k, -k), 6 * k, Theme.Accent);
        int pad = (int)(12 * k);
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

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint SendMessage(nint window, int message, nint w, nint l);

    protected override void WndProc(ref Message m)
    {
        // Turning the wheel over a closed menu scrolls the inspector instead of changing the choice.
        const int wheel = 0x20A;
        if (m.Msg == wheel && !DroppedDown && Parent != null)
        {
            SendMessage(Parent.Handle, m.Msg, m.WParam, m.LParam);
            return;
        }
        const int listColors = 0x134;
        if (m.Msg == listColors)
            Theme.RoundWindow(m.LParam);
        base.WndProc(ref m);
        if (m.Msg != 0xF)
            return;
        // Paint the closed button over the system one.
        using var g = Graphics.FromHwnd(Handle);
        using var canvas = BufferedGraphicsManager.Current.Allocate(g, ClientRectangle);
        var c = canvas.Graphics;
        c.Clear(Theme.Behind(this));
        Draw(c);
        canvas.Render(g);
    }

    public void Draw(Graphics c)
    {
        float k = Theme.Dpi(this);
        Theme.Fill(c, ClientRectangle, Height / 2f, Theme.Control);
        int pad = (int)(10 * k),
            arrows = (int)(24 * k);
        Theme.Text(c, Text, Font, new(pad, 0, Width - pad - arrows, Height), Theme.Label, TextFormatFlags.Left);
        int half = Height / 2;
        Theme.Text(c, "\uE70E", symbols, new(Width - arrows, half - (int)(10 * k), arrows, (int)(10 * k)), Theme.Label);
        Theme.Text(c, "\uE70D", symbols, new(Width - arrows, half, arrows, (int)(10 * k)), Theme.Label);
        if (Focused && ShowFocusCues)
            Theme.Ring(c, ClientRectangle, Height / 2f, Theme.Value, 2 * k);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            symbols.Dispose();
        base.Dispose(disposing);
    }
}

// One tracked part in the toolbar. Information, not a control, so it has no button shape. What is
// being tracked reads in bold ink, what is not in faint regular type.
internal sealed class TrackingMark : Control, IDrawn
{
    static readonly Font strong = Theme.Headline();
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
        return new(Theme.Measure(Text, strong) + (int)(2 * k), (int)(28 * k));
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
        e.Graphics.Clear(Theme.Behind(this));
        Draw(e.Graphics);
    }

    public void Draw(Graphics g) =>
        Theme.Text(
            g,
            Text,
            on ? strong : Font,
            ClientRectangle,
            on ? Theme.Label : Color.FromArgb(130, Theme.Secondary),
            TextFormatFlags.Left
        );
}

// Scrolls its column of sections smoothly and lets it bounce at either end. The slim bar shows
// only while scrolling or under the pointer.
internal sealed class ScrollColumn : Panel
{
    sealed class Column : FlowLayoutPanel
    {
        public event Action<int>? Wheel;

        protected override void WndProc(ref Message m)
        {
            const int wheel = 0x20A;
            if (m.Msg == wheel)
            {
                Wheel?.Invoke((short)((long)m.WParam >> 16));
                return;
            }
            base.WndProc(ref m);
        }
    }

    sealed class Bar : Control, IDrawn
    {
        public void Draw(Graphics g) =>
            Theme.Fill(g, ClientRectangle, Width / 2f, Color.FromArgb(150, Theme.Secondary));
    }

    readonly Column column = new()
    {
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true,
        Margin = Padding.Empty,
    };
    readonly Bar knob = new() { AccessibleName = "滚动条" };
    readonly Spring offset = new(0, 380, 36, .4f),
        shown = new(0, 200, 30, .01f);
    readonly System.Windows.Forms.Timer hide = new() { Interval = 900 };
    int grabbed = -1;
    bool own;

    public event Action? Changed;

    public ScrollColumn(Padding padding)
    {
        column.Padding = padding;
        Controls.Add(knob);
        Controls.Add(column);
        column.Wheel += Turn;
        // The keyboard moves the column by itself when the focus leaves the visible part.
        column.Layout += (_, _) => Follow();
        column.LocationChanged += (_, _) => Follow();
        knob.MouseDown += (_, e) => grabbed = e.Y;
        knob.MouseUp += (_, _) => grabbed = -1;
        knob.MouseMove += (_, e) =>
        {
            Reveal();
            if (grabbed < 0)
                return;
            float share = (float)(knob.Top + e.Y - grabbed) / Math.Max(1, Height - knob.Height);
            offset.Jump(Math.Clamp(share, 0, 1) * Most);
            Slide();
        };
        hide.Tick += (_, _) =>
        {
            if (grabbed >= 0)
                return;
            hide.Stop();
            shown.To(0, () => Changed?.Invoke());
        };
    }

    public ControlCollection Rows => column.Controls;
    public Control Content => column;
    public Control Knob => knob;
    public float KnobAlpha => Math.Clamp(shown.Value, 0, 1);

    // Where the content is shown, which at the ends may be past them for a moment.
    public int Offset => (int)MathF.Round(offset.Value);

    int All => column.DisplayRectangle.Height + column.Padding.Vertical;
    int Most => Math.Max(0, All - Height);

    // How much of the column is hidden above and below, from 0 to 1.
    public (float Top, float Bottom) Hidden
    {
        get
        {
            float reach = 24 * Theme.Dpi(this);
            return (Math.Clamp(offset.Value / reach, 0, 1), Math.Clamp((Most - offset.Value) / reach, 0, 1));
        }
    }

    public void ToTop()
    {
        offset.Jump(0);
        Slide();
    }

    void Turn(int delta)
    {
        Reveal();
        float k = Theme.Dpi(this),
            to = offset.Target - delta * .7f * k;
        // At an end the rest of the push turns into a bounce.
        if ((to < 0 || to > Most) && Math.Abs(offset.Target - Math.Clamp(to, 0, Most)) < 1)
            offset.Kick(Math.Sign(-delta) * 900 * k, Slide);
        offset.To(Math.Clamp(to, 0, Most), Slide);
    }

    void Reveal()
    {
        hide.Stop();
        hide.Start();
        if (Most > 0)
            shown.To(1, () => Changed?.Invoke());
    }

    void Follow()
    {
        int real = -column.AutoScrollPosition.Y;
        if (own || Math.Abs(real - Math.Clamp(offset.Value, 0, Most)) < 2)
            return;
        offset.Jump(real);
        Slide();
    }

    // The real controls go along, so that clicks land where the picture shows them.
    void Slide()
    {
        int real = Math.Clamp(Offset, 0, Most);
        if (-column.AutoScrollPosition.Y != real)
        {
            own = true;
            column.AutoScrollPosition = new Point(0, real);
            own = false;
        }
        Place();
        Changed?.Invoke();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // The system bar stays for the keyboard and assistive tools but lies outside the clip.
        column.Bounds = new(0, 0, Width + SystemInformation.VerticalScrollBarWidth * 2, Height);
        Place();
    }

    void Place()
    {
        int all = All;
        knob.Visible = all > Height + 1;
        if (!knob.Visible)
            return;
        float k = Theme.Dpi(this),
            past = Math.Max(0, -offset.Value) + Math.Max(0, offset.Value - Most);
        int length = Math.Max((int)(18 * k), (int)(Math.Max(36 * k, Height * (float)Height / all) - past));
        float share = Math.Clamp(offset.Value / Math.Max(1, Most), 0, 1);
        knob.Bounds = new(
            Width - (int)(9 * k),
            (int)(4 * k + share * (Height - length - 8 * k)),
            (int)(5 * k),
            length
        );
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            hide.Dispose();
        base.Dispose(disposing);
    }
}
