using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using MmdLive.Rig;
using MmdLive.Tracking;

namespace MmdLive;

// Lays out the pictures of the console and draws the skeletons over them. The pictures themselves
// are drawn by GlassSurface. The OBS swap chain never receives input pixels or debug drawing.
internal sealed class TrackingPreview : Control
{
    static readonly Color RawColor = Color.FromArgb(59, 237, 215),
        RigColor = Color.FromArgb(255, 176, 66);
    readonly Pen rawPen = new(RawColor, 2.2f),
        rigPen = new(RigColor, 2.8f);
    readonly SolidBrush rawDot = new(RawColor),
        rigDot = new(RigColor);
    readonly List<(PointF Point, string Name)> hits = [];
    Bitmap? inputMarks,
        cardMarks;
    RigSnapshot? pose;
    Matrix4x4 projection;
    bool fullBody;
    Point? pointer;
    bool showBones;
    Size pictureSize;

    [System.ComponentModel.DefaultValue(false)]
    internal bool ShowBones
    {
        get => showBones;
        set
        {
            showBones = value;
            pose = null;
            pointer = null;
            hits.Clear();
        }
    }
    public InputSample Sample { get; private set; } = InputSample.Empty;

    public TrackingPreview()
    {
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        AccessibleName = "追踪预览画面";
    }

    // The part of the window that the inspector leaves free.
    Rectangle Stage => new(0, 0, Math.Max(1, Width - Covered), Height);

    [System.ComponentModel.DefaultValue(0)]
    internal int Covered { get; set; }

    // How far the bone view has opened, for the movement between the two layouts.
    [System.ComponentModel.DefaultValue(0f)]
    internal float Opened { get; set; }

    public void SetInput(InputSample sample, Size size)
    {
        pictureSize = size;
        Sample = sample;
        pose = null;
    }

    public void ClearFrame()
    {
        pictureSize = Size.Empty;
        Sample = InputSample.Empty;
        pose = null;
        pointer = null;
        hits.Clear();
    }

    public void SetPose(RigSnapshot snapshot, Matrix4x4 viewProjection, bool full)
    {
        pose = snapshot;
        projection = viewProjection;
        fullBody = full;
    }

    // Images that arrive at the size they are shown at stay sharp.
    internal Size InputSize => Size.Truncate(Frame.Size);

    // The stage less the margin around the picture.
    RectangleF Frame => RectangleF.Inflate(Stage, -Points(12), -Points(12));

    float Points(float n) => n * Theme.Dpi(this);

    internal Rectangle Picture
    {
        get
        {
            if (pictureSize.IsEmpty)
                return Rectangle.Empty;
            var fit = Fit(new(Frame.Location, InputSize), pictureSize.Width, pictureSize.Height);
            int w = (int)MathF.Round(fit.Width),
                h = (int)MathF.Round(fit.Height),
                spare = Height - h;
            // Bones need room below the picture; its top edge then slips under the toolbar.
            float closed = spare / 2f,
                open = Math.Min(spare, Points(38));
            return new((Stage.Width - w) / 2, (int)MathF.Round(closed + (open - closed) * Opened), w, h);
        }
    }

    // The avatar fills the stage while there is no input, and sits in the corner beside the bones.
    internal Rectangle Card
    {
        get
        {
            if (pictureSize.IsEmpty)
                return Stage;
            if (Opened <= .01f)
                return Rectangle.Empty;
            int margin = (int)Points(12),
                below = Height - Picture.Height - (int)Points(38),
                h = (int)Math.Min(Math.Max(below + Picture.Height * .16f, Points(210)), Height * .5f),
                w = (int)(h * .8f);
            return new(Stage.Right - margin - w, Height - margin - h + Slide(h + margin), w, h);
        }
    }

    // The bone view rises from below the window.
    int Slide(int distance) => (int)MathF.Round((1 - Opened) * distance * 1.1f);

    // Which part of the wide broadcast frame the card shows, as fractions of it.
    internal RectangleF CardCrop(Size avatar)
    {
        var card = Card;
        float share = Math.Min(1, (float)avatar.Height / avatar.Width * card.Width / Math.Max(1, card.Height));
        float tall = Math.Min(1, (float)avatar.Width / avatar.Height * card.Height / Math.Max(1, card.Width));
        // Wider than the frame: show it whole in width and continue the empty wall above it.
        return share < 1 || tall >= 1 ? new((1 - share) / 2, 0, share, 1) : new(0, 1 - tall, 1, tall);
    }

    internal Rectangle Plate
    {
        get
        {
            if (Opened <= .01f || pictureSize.IsEmpty)
                return Rectangle.Empty;
            int margin = (int)Points(12),
                h = (int)Points(104);
            return new(margin, Height - margin - h + Slide(h + margin), Math.Max(1, Card.Left - 2 * margin), h);
        }
    }

    internal static RectangleF Fit(RectangleF bounds, int w, int h)
    {
        float scale = Math.Min(bounds.Width / w, bounds.Height / h);
        return new(
            bounds.X + (bounds.Width - w * scale) / 2,
            bounds.Y + (bounds.Height - h * scale) / 2,
            w * scale,
            h * scale
        );
    }

    static PointF Pixel(RectangleF box, float x, float y, int w, int h) =>
        new(box.X + box.Width * x / w, box.Y + box.Height * y / h);

    static Graphics Blank(ref Bitmap? bitmap, Size size)
    {
        if (bitmap?.Size != size)
        {
            bitmap?.Dispose();
            bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        }
        var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        return g;
    }

    // Draws both skeletons on transparent layers, one for the picture and one for the card.
    public (Bitmap? Input, Bitmap? Card) Marks()
    {
        hits.Clear();
        var picture = Picture;
        if (!ShowBones || picture.IsEmpty)
            return (null, null);
        var m = Sample.Detected;
        using (var g = Blank(ref inputMarks, picture.Size))
        {
            var box = new RectangleF(PointF.Empty, picture.Size);
            ObservedSkeleton.Draw(g, m, box, fullBody, rawPen, rawDot);
            if (pose?.Alignment is { } align)
                DrawRig(g, picture, p =>
                {
                    var xy = align.Pixel(p);
                    return Pixel(box, xy.X, xy.Y, m.Width, m.Height);
                });
        }
        var card = Card;
        // The bone view has only just begun to open.
        if (card.IsEmpty)
            return (inputMarks, null);
        using (var g = Blank(ref cardMarks, card.Size))
            if (pose != null)
            {
                var crop = CardCrop(new(16, 9));
                DrawRig(g, card, p =>
                {
                    var v = Vector4.Transform(new Vector4(p, 1), projection);
                    return new PointF(
                        ((v.X / v.W + 1) * .5f - crop.X) / crop.Width * card.Width,
                        ((.5f - v.Y / v.W * .5f) - crop.Y) / crop.Height * card.Height
                    );
                });
            }
        return (inputMarks, cardMarks);
    }

    internal string Caption
    {
        get
        {
            if (BoneUnderPointer() is { } name)
                return name;
            if (pose == null || pose.Bones.Length == 0)
                return "当前帧没有可驱动的骨骼";
            string aligned = pose.Alignment is { } a ? $"按{a.Anchor}对齐" : "等待对齐点";
            return $"{pose.Bones.Length} 根驱动骨骼 · {aligned}";
        }
    }

    void DrawRig(Graphics g, Rectangle place, Func<Vector3, PointF> map)
    {
        if (pose == null)
            return;
        foreach (var bone in pose.Bones)
        {
            var a = map(bone.Start);
            var b = map(bone.End);
            if (!float.IsFinite(a.X + a.Y + b.X + b.Y))
                continue;
            g.DrawLine(rigPen, a, b);
            g.FillEllipse(rigDot, a.X - 3.2f, a.Y - 3.2f, 6.4f, 6.4f);
            var at = new PointF(a.X + place.X, a.Y + place.Y);
            if (place.Contains(Point.Round(at)))
                hits.Add((at, ChineseNames.Of(bone.Name)));
        }
    }

    string? BoneUnderPointer()
    {
        if (pointer is not { } cursor)
            return null;
        string? closest = null;
        float nearest = Points(9) * Points(9);
        foreach (var (point, name) in hits)
        {
            float dx = cursor.X - point.X,
                dy = cursor.Y - point.Y;
            float distance = dx * dx + dy * dy;
            if (distance < nearest)
            {
                nearest = distance;
                closest = name;
            }
        }
        return closest;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!ShowBones || pointer == e.Location)
            return;
        pointer = e.Location;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        pointer = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inputMarks?.Dispose();
            cardMarks?.Dispose();
            rawPen.Dispose();
            rigPen.Dispose();
            rawDot.Dispose();
            rigDot.Dispose();
        }
        base.Dispose(disposing);
    }
}
