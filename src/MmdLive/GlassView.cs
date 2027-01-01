using System.Diagnostics;
using System.Drawing.Imaging;
using MmdLive.Rendering;

namespace MmdLive;

// A control that can draw itself without a background, so that glass shows behind it.
internal interface IDrawn
{
    void Draw(Graphics g);
}

// A knob that turns into clear glass while it is held or moving, in its control's coordinates.
internal readonly record struct Knob(RectangleF Box, float Lift, float Flow = 0);

internal interface ILensed
{
    Knob? Lens { get; }
}

// A damped spring. Below critical damping it passes its goal and swings back, which is what makes
// a control feel springy; the defaults overshoot by about a fifth and settle in under half a second.
internal sealed class Spring(float value, float stiffness = 420, float damping = 19, float rest = .002f)
{
    static readonly Dictionary<Spring, Action> moving = [];
    static readonly System.Windows.Forms.Timer timer = new() { Interval = 8 };
    static long last;
    readonly float rest = rest;
    float target = value;
    public float Value { get; private set; } = value;
    public float Speed { get; private set; }
    public float Target => target;

    static Spring() => timer.Tick += (_, _) => Advance();

    public static bool Moving => moving.Count > 0;

    static bool Animates => SystemInformation.UIEffectsEnabled && SystemInformation.IsMenuAnimationEnabled;

    // Under the finger: as good as rigid, yet it still has a speed.
    public void Hold(float goal, Action changed)
    {
        (stiffness, damping) = (5600, 140);
        To(goal, changed);
    }

    // How long friction takes to use up most of a throw, in seconds.
    public const float Friction = .1f;

    // Thrown: friction slows it evenly from the speed it had under the finger. A critically damped
    // spring does exactly that when its goal lies where the throw would run out.
    public void Coast(float speed, float goal, Action changed)
    {
        (stiffness, damping) = (1 / (Friction * Friction), 2 / Friction);
        Speed = speed;
        To(goal, changed);
    }

    // Let go: what is left of the speed swings it a little past its place, once.
    public void Settle(float goal, Action changed, float fastest = 2.5f)
    {
        (stiffness, damping) = (480, 29);
        Speed = Math.Clamp(Speed, -fastest, fastest);
        To(goal, changed);
    }

    public void To(float goal, Action changed)
    {
        target = goal;
        if (!Animates)
        {
            Jump(goal);
            changed();
        }
        else if (Value != goal || Speed != 0)
            Start(changed);
    }

    public void Jump(float to)
    {
        Value = target = to;
        Speed = 0;
    }

    public void Kick(float speed, Action changed)
    {
        if (!Animates)
            return;
        Speed += speed;
        Start(changed);
    }

    void Start(Action changed)
    {
        moving[this] = changed;
        if (timer.Enabled)
            return;
        last = Stopwatch.GetTimestamp();
        timer.Start();
    }

    // The console calls this right before it draws; the timer serves windows without glass.
    public static void Advance()
    {
        if (moving.Count == 0)
            return;
        long now = Stopwatch.GetTimestamp();
        float time = Math.Min(.05f, (float)Stopwatch.GetElapsedTime(last, now).TotalSeconds);
        last = now;
        foreach (var (spring, changed) in moving.ToArray())
        {
            for (float left = time; left > 0; left -= .002f)
                spring.Step(Math.Min(left, .002f));
            if (Math.Abs(spring.target - spring.Value) < spring.rest && Math.Abs(spring.Speed) < spring.rest * 12)
            {
                spring.Jump(spring.target);
                moving.Remove(spring);
            }
            changed();
        }
        if (moving.Count == 0)
            timer.Stop();
    }

    void Step(float dt)
    {
        Speed += ((target - Value) * stiffness - Speed * damping) * dt;
        Value += Speed * dt;
    }
}

// What movement does to a soft body. It is drawn out along its way and fuller in front; when it
// stops, its own inertia swings the shape through to the other side once.
internal sealed class Jelly
{
    readonly Spring stretch = new(0, 430, 21),
        flow = new(0, 400, 23);

    // Speed in points per second.
    public void Follow(float speed, Action changed)
    {
        float fast = MathF.Tanh(speed / 620);
        stretch.To(Math.Abs(fast) * .4f, changed);
        flow.To(fast, changed);
    }

    public float Flow => Math.Clamp(flow.Value, -1.1f, 1.1f);

    // Keeps the area: what the body gains in length it loses in height.
    public RectangleF Shape(RectangleF box)
    {
        float along = Math.Clamp(stretch.Value, -.28f, .75f),
            wide = box.Height * 1.5f * along,
            tall = box.Height * (1 / MathF.Pow(1 + along, .6f) - 1);
        box.Inflate(wide / 2, tall / 2);
        return box;
    }
}

// The speed of the pointer over its last few movements. A rest before letting go leaves none.
internal sealed class Throw
{
    readonly Queue<(long Time, float At)> trail = new();

    public void Start(float at)
    {
        trail.Clear();
        Add(at);
    }

    public void Add(float at)
    {
        trail.Enqueue((Stopwatch.GetTimestamp(), at));
        while (trail.Count > 2 && Stopwatch.GetElapsedTime(trail.Peek().Time).TotalMilliseconds > 90)
            trail.Dequeue();
    }

    // In the unit of the positions, per second.
    public float Speed
    {
        get
        {
            if (trail.Count < 2)
                return 0;
            var (first, last) = (trail.First(), trail.Last());
            double time = Stopwatch.GetElapsedTime(first.Time, last.Time).TotalSeconds;
            return time < .004 || Stopwatch.GetElapsedTime(last.Time).TotalMilliseconds > 60
                ? 0
                : (float)((last.At - first.At) / time);
        }
    }
}

// Glass that is held gives way to the finger like rubber and springs back when let go.
internal sealed class Pull(float most)
{
    readonly Spring x = new(0, 400, 20),
        y = new(0, 400, 20);
    Point from;
    public bool Held { get; private set; }

    public void Down(Point at) => (from, Held) = (at, true);

    public void Move(Point at, float scale, Action changed)
    {
        if (!Held)
            return;
        x.To(MathF.Tanh((at.X - from.X) / (110 * scale)), changed);
        y.To(MathF.Tanh((at.Y - from.Y) / (110 * scale)), changed);
    }

    public void Up(Action changed)
    {
        Held = false;
        x.To(0, changed);
        y.To(0, changed);
    }

    public System.Numerics.Vector2 Flow => new(x.Value, y.Value);

    public RectangleF Shape(RectangleF box, float scale)
    {
        float dx = x.Value * most * scale,
            dy = y.Value * most * scale,
            ax = Math.Abs(dx),
            ay = Math.Abs(dy);
        box.Offset(dx, dy);
        box.Inflate((ax - ay * .45f) / 2, (ay * .8f - ax * .3f) / 2);
        return box;
    }
}

// Covers the console's client area and shows it through the graphics card. The real controls stay
// underneath: clicks fall through to them, and the keyboard and screen readers use them as usual.
internal sealed class GlassView : Control
{
    // One part of the interface, kept as a picture on the graphics card. Moving, scaling or
    // scrolling it costs nothing; only a control that changed is drawn again.
    internal sealed class Sheet(Control root, int id)
    {
        public readonly Control Root = root;
        public readonly int Id = id;
        public Bitmap? Image;
        public readonly List<Rectangle> Dirty = [];

        // Where the content begins, and how large it is, when the root scrolls.
        public Point Origin => Root is ScrollableControl { AutoScroll: true } s ? s.AutoScrollPosition : default;
        public Size Extent =>
            Root is ScrollableControl { AutoScroll: true } s
                ? new(s.ClientSize.Width, Math.Max(s.Height, s.DisplayRectangle.Height + s.Padding.Vertical))
                : Root.Size;

        // Parts that do not touch stay apart, so that two small changes do not redraw all between.
        public void Change(Rectangle area)
        {
            for (int i = Dirty.Count - 1; i >= 0; i--)
                if (Dirty[i].IntersectsWith(area))
                {
                    area = Rectangle.Union(area, Dirty[i]);
                    Dirty.RemoveAt(i);
                }
            Dirty.Add(area);
        }
    }

    // How far a control that springs back may draw past its own edges.
    const int Spill = 24;
    readonly List<Sheet> sheets = [];
    GlassSurface? surface;
    object gate = new();

    public GlassView()
    {
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
    }

    public GlassSurface? Surface => surface;
    public bool Dirty { get; private set; } = true;

    // The graphics device is shared with the avatar's thread, so it is used only inside the gate.
    public void Attach(Renderer renderer, object gate)
    {
        this.gate = gate;
        surface = new GlassSurface(renderer, Handle, new(Math.Max(1, Width), Math.Max(1, Height)));
    }

    public void Detach()
    {
        surface?.Dispose();
        surface = null;
        Redraw();
    }

    // What the console shows at this moment, for the checks.
    internal Bitmap Pixels()
    {
        lock (gate)
            return surface!.Capture();
    }

    public void Redraw()
    {
        foreach (var sheet in sheets)
            sheet.Change(new(Point.Empty, sheet.Extent));
        Dirty = true;
    }

    protected override void WndProc(ref Message m)
    {
        const int hitTest = 0x84,
            transparent = -1;
        if (m.Msg == hitTest)
        {
            m.Result = transparent;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e) => Dirty = true;

    public void Touch() => Dirty = true;

    public Sheet Add(Control root)
    {
        var sheet = new Sheet(root, sheets.Count);
        sheets.Add(sheet);
        Watch(sheet, root);
        return sheet;
    }

    void Watch(Sheet sheet, Control c)
    {
        void Changed(object? sender, EventArgs e)
        {
            var at = Point.Empty;
            for (var n = c; n != null && n != sheet.Root; n = n.Parent)
                at.Offset(n.Location);
            if (c != sheet.Root)
                at.Offset(-sheet.Origin.X, -sheet.Origin.Y);
            // A little more, because a control that springs back passes its own edges.
            sheet.Change(
                Rectangle.Inflate(new(at, c == sheet.Root ? sheet.Extent : c.Size), Spill, Spill)
            );
            Dirty = true;
        }
        void Moved(object? sender, EventArgs e)
        {
            sheet.Change(new(Point.Empty, sheet.Extent));
            Dirty = true;
        }
        c.Invalidated += (_, e) => Changed(null, e);
        c.TextChanged += Changed;
        c.VisibleChanged += Moved;
        c.SizeChanged += Moved;
        // Scrolling moves the direct children of the root, which leaves the sheet as it is.
        if (c != sheet.Root && c.Parent != sheet.Root)
            c.LocationChanged += Moved;
        c.ControlAdded += (_, e) => Watch(sheet, e.Control!);
        foreach (Control child in c.Controls)
            Watch(sheet, child);
    }

    public void Show(ConsoleScene scene, IEnumerable<(Sheet Sheet, SheetPlace Place)> places)
    {
        if (surface == null || Width < 2 || Height < 2)
            return;
        // While the last frame is still on its way the next one can wait for newer input.
        if (!surface.Ready)
        {
            Dirty = true;
            return;
        }
        // Before drawing, so that a change that arrives meanwhile asks for another frame.
        Dirty = false;
        lock (gate)
            surface.Resize(Size);
        scene.Sheets.Clear();
        scene.Lenses.Clear();
        foreach (var (sheet, place) in places)
        {
            if (!sheet.Root.Visible || place.Alpha <= 0)
                continue;
            Update(sheet);
            if (sheet.Image is not { } image)
                continue;
            scene.Sheets.Add((sheet.Id, place with { Box = new(place.Box.Location, image.Size) }));
            var at = Point.Round(place.Box.Location);
            at.Offset(-sheet.Origin.X, -sheet.Origin.Y);
            Lenses(scene, sheet.Root, at);
        }
        lock (gate)
            surface.Render(scene);
    }

    void Update(Sheet sheet)
    {
        var size = sheet.Extent;
        if (size.Width < 1 || size.Height < 1)
            return;
        if (sheet.Image?.Size != size)
        {
            sheet.Image?.Dispose();
            sheet.Image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            sheet.Image.SetResolution(Theme.SystemDpi, Theme.SystemDpi);
            sheet.Change(new(Point.Empty, size));
        }
        else if (surface!.Holds(sheet.Id) != size)
            sheet.Change(new(Point.Empty, size));
        // Waiting for the gate lets Windows deliver messages, such as a new window size, that add
        // to the list. Those are left for the next frame.
        Rectangle[] areas = [.. sheet.Dirty];
        sheet.Dirty.Clear();
        foreach (var area in areas)
            if (Rectangle.Intersect(area, new(Point.Empty, size)) is { Width: > 0, Height: > 0 } part)
                Repaint(sheet, size, part);
    }

    void Repaint(Sheet sheet, Size size, Rectangle part)
    {
        using (var g = Graphics.FromImage(sheet.Image!))
        {
            g.SetClip(part);
            g.Clear(Color.Transparent);
            PaintTree(g, sheet.Root, new(-sheet.Origin.X, -sheet.Origin.Y), part, new(Point.Empty, size));
        }
        lock (gate)
            surface!.SetSheet(sheet.Id, sheet.Image!, part);
    }

    void PaintTree(Graphics g, Control c, Point at, Rectangle clip, Rectangle box)
    {
        if (!c.Visible || !clip.IntersectsWith(Rectangle.Inflate(box, Spill, Spill)))
            return;
        var saved = g.Save();
        g.TranslateTransform(box.X, box.Y);
        switch (c)
        {
            case IDrawn drawn:
                drawn.Draw(g);
                break;
            case Label or TextBox:
                Theme.Paragraph(g, c);
                break;
        }
        g.Restore(saved);
        // The first control is the topmost one.
        for (int i = c.Controls.Count - 1; i >= 0; i--)
        {
            var child = c.Controls[i];
            var place = new Point(at.X + child.Left, at.Y + child.Top);
            PaintTree(g, child, place, clip, new(place, child.Size));
        }
    }

    static void Lenses(ConsoleScene scene, Control c, Point at)
    {
        if (!c.Visible)
            return;
        if (c is ILensed { Lens: { } knob })
        {
            var box = knob.Box;
            box.Offset(at);
            float lift = Math.Max(0, knob.Lift),
                grow = box.Height * .24f * lift;
            box.Inflate(grow, grow);
            scene.Lenses.Add(
                new(
                    box,
                    box.Height / 2,
                    2,
                    new(1, 1, 1, 1 - .93f * Math.Min(lift, 1)),
                    Math.Min(lift, 1),
                    Flow: new(knob.Flow, 0)
                )
            );
        }
        foreach (Control child in c.Controls)
            Lenses(scene, child, new(at.X + child.Left, at.Y + child.Top));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            surface?.Dispose();
            foreach (var sheet in sheets)
                sheet.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
