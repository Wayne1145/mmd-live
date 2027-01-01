using System.Drawing.Imaging;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.DXGI.DXGI;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace MmdLive.Rendering;

internal readonly record struct Pane(
    RectangleF Box,
    float Radius,
    float Corner,
    Vector4 Tint,
    float Press = 0,
    float Glow = 0,
    Vector2 Flow = default
);

// A drawn part of the interface: where it goes, how far stretched and how opaque. Fading parts lose their
// ends where they run under the edge of the window.
internal readonly record struct SheetPlace(
    RectangleF Box,
    float Wide = 1,
    float Tall = 1,
    float Alpha = 1,
    bool Fades = false
);

// Everything the console shows in one frame, in pixels of its client area.
internal sealed class ConsoleScene
{
    public RectangleF Picture,
        Card,
        CardCrop,
        Plate;
    public readonly List<Pane> Glass = [];
    public readonly List<Pane> Lenses = [];
    public readonly List<(int Id, SheetPlace Place)> Sheets = [];
    public PointF Pointer;
    public float Scale = 1,
        FadeTop,
        FadeBottom;
    public bool Dark,
        Solid;
}

// Tells when a window can take another frame, so that nobody has to wait for that inside Present
// while holding the graphics device.
internal sealed class FrameTurn : IDisposable
{
    readonly nint handle;

    public FrameTurn(IDXGISwapChain1 chain)
    {
        using var latest = chain.QueryInterface<IDXGISwapChain2>();
        latest.MaximumFrameLatency = 1;
        handle = latest.FrameLatencyWaitableObject;
    }

    bool mine;

    // Taken once per frame: a turn that was not used is still there the next time.
    public bool Wait(uint ms) => mine = mine || WaitForSingleObject(handle, ms) == 0;

    public void Used() => mine = false;

    public void Dispose() => CloseHandle(handle);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(nint handle, uint ms);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(nint handle);
}

// Draws the console on the avatar's device, so both pictures stay on the graphics card.
internal sealed unsafe class GlassSurface : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    record struct Pass(
        Vector4 Rect,
        Vector4 Screen,
        Vector4 Shape,
        Vector4 Tint,
        Vector4 Fx,
        Vector4 Touch,
        Vector4 Source,
        Vector4 Flow
    );

    sealed class Layer(
        ID3D11Texture2D texture,
        ID3D11ShaderResourceView view,
        ID3D11RenderTargetView? target,
        Size size
    ) : IDisposable
    {
        public ID3D11Texture2D Texture => texture;
        public ID3D11ShaderResourceView View => view;
        public ID3D11RenderTargetView? Target => target;
        public Size Size => size;

        public void Dispose()
        {
            target?.Dispose();
            view.Dispose();
            texture.Dispose();
        }
    }

    const int WallSteps = 4,
        Blurs = 5;
    readonly List<IDisposable> owned = [];
    readonly List<Layer> sized = [];
    readonly Renderer renderer;
    readonly ID3D11Device device;
    readonly ID3D11DeviceContext1 context;
    readonly ID3DDeviceContextState state;
    readonly IDXGISwapChain1 chain;
    readonly FrameTurn ready;
    readonly ID3D11Buffer constants;
    readonly ID3D11BlendState over;
    readonly Dictionary<string, ID3D11PixelShader> shaders = [];
    Layer? picture,
        marks,
        cardMarks;
    readonly Layer avatar;
    readonly Dictionary<int, Layer> sheets = [];
    Layer composed = null!,
        scene = null!,
        under = null!,
        wall = null!;
    readonly Layer[] wallDown = new Layer[WallSteps],
        wallUp = new Layer[WallSteps],
        down = new Layer[Blurs],
        up = new Layer[Blurs];
    Layer slight = null!;
    Size size;

    public GlassSurface(Renderer renderer, nint window, Size size)
    {
        this.renderer = renderer;
        device = renderer.Device;
        context = Own(renderer.Context.QueryInterface<ID3D11DeviceContext1>());
        // The avatar's pipeline is set once and never again, so this one is kept apart.
        using (var device1 = device.QueryInterface<ID3D11Device1>())
            state = Own(
                device1.CreateDeviceContextState<ID3D11Device1>(
                    CreateDeviceContextStateFlags.None,
                    [FeatureLevel.Level_11_0],
                    out _
                )
            );
        using (var factory = CreateDXGIFactory1<IDXGIFactory2>())
        {
            chain = Own(
                factory.CreateSwapChainForHwnd(
                    device,
                    window,
                    new SwapChainDescription1
                    {
                        Width = (uint)size.Width,
                        Height = (uint)size.Height,
                        Format = Format.B8G8R8A8_UNorm,
                        BufferCount = 2,
                        BufferUsage = Usage.RenderTargetOutput,
                        SampleDescription = SampleDescription.Default,
                        Scaling = Scaling.None,
                        SwapEffect = SwapEffect.FlipDiscard,
                        AlphaMode = AlphaMode.Ignore,
                        Flags = SwapChainFlags.FrameLatencyWaitableObject,
                    }
                )
            );
            factory.MakeWindowAssociation(window, WindowAssociationFlags.IgnoreAll);
            ready = Own(new FrameTurn(chain));
        }
        using var stream = Assembly
            .GetExecutingAssembly()
            .GetManifestResourceStream("MmdLive.Rendering.Glass.hlsl")!;
        using var read = new StreamReader(stream);
        var source = read.ReadToEnd();
        ReadOnlyMemory<byte> Compile(string entry, string profile) =>
            Vortice.D3DCompiler.Compiler.Compile(source, entry, "Glass.hlsl", profile);
        var quad = Own(device.CreateVertexShader(Compile("VSQuad", "vs_5_0").Span));
        foreach (
            var entry in new[]
            {
                "PSExtend", "PSWall", "PSDown", "PSUp", "PSBackdrop", "PSPicture", "PSPlate", "PSLayer", "PSGlass",
            }
        )
            shaders[entry] = Own(device.CreatePixelShader(Compile(entry, "ps_5_0").Span));
        constants = Own(device.CreateBuffer((uint)sizeof(Pass), BindFlags.ConstantBuffer));
        var blend = BlendDescription.AlphaBlend;
        blend.RenderTarget[0].SourceBlend = blend.RenderTarget[0].SourceBlendAlpha = Blend.One;
        blend.RenderTarget[0].DestinationBlend = blend.RenderTarget[0].DestinationBlendAlpha =
            Blend.InverseSourceAlpha;
        over = Own(device.CreateBlendState(blend));
        var still = Own(device.CreateDepthStencilState(DepthStencilDescription.None));
        var flat = Own(device.CreateRasterizerState(RasterizerDescription.CullNone));
        var clamp = Own(device.CreateSamplerState(SamplerDescription.LinearClamp));
        var mirror = Own(device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Mirror)));
        avatar = Own(Create(renderer.Size, true, true));
        Isolated(() =>
        {
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            context.VSSetShader(quad);
            context.VSSetConstantBuffer(0, constants);
            context.PSSetConstantBuffer(0, constants);
            context.PSSetSampler(0, clamp);
            context.PSSetSampler(1, mirror);
            context.OMSetDepthStencilState(still);
            context.RSSetState(flat);
        });
        Allocate(size);
    }

    void Isolated(Action work)
    {
        var before = context.SwapDeviceContextState(state);
        try
        {
            work();
        }
        finally
        {
            context.SwapDeviceContextState(before).Dispose();
            before.Dispose();
        }
    }

    T Own<T>(T value)
        where T : IDisposable
    {
        owned.Add(value);
        return value;
    }

    Layer Create(Size s, bool draws, bool mips = false)
    {
        var use = BindFlags.ShaderResource | (draws || mips ? BindFlags.RenderTarget : 0);
        var texture = device.CreateTexture2D(
            Format.B8G8R8A8_UNorm,
            (uint)s.Width,
            (uint)s.Height,
            mipLevels: mips ? 0u : 1u,
            bindFlags: use,
            miscFlags: mips ? ResourceOptionFlags.GenerateMips : ResourceOptionFlags.None
        );
        return new(
            texture,
            device.CreateShaderResourceView(texture),
            draws && !mips ? device.CreateRenderTargetView(texture) : null,
            s
        );
    }

    Layer Sized(Size s, bool draws = true)
    {
        var layer = Create(new(Math.Max(1, s.Width), Math.Max(1, s.Height)), draws);
        sized.Add(layer);
        return layer;
    }

    void Allocate(Size to)
    {
        size = to;
        composed = Sized(to);
        scene = Sized(to);
        under = Sized(to);
        changes++;
        wall = Sized(to / 4);
        for (int i = 0; i < WallSteps; i++)
        {
            wallDown[i] = Sized(wall.Size / (2 << i));
            wallUp[i] = Sized(wall.Size / (2 << i));
        }
        for (int i = 0; i < Blurs; i++)
        {
            down[i] = Sized(to / (2 << i));
            up[i] = Sized(to / (2 << i));
        }
        slight = Sized(to / 2);
    }

    public void Resize(Size to)
    {
        if (to == size)
            return;
        foreach (var layer in sized)
            layer.Dispose();
        sized.Clear();
        Isolated(() => context.OMSetRenderTargets((ID3D11RenderTargetView?)null!));
        context.Flush();
        chain.ResizeBuffers(0, (uint)to.Width, (uint)to.Height, Format.Unknown, SwapChainFlags.FrameLatencyWaitableObject).CheckError();
        Allocate(to);
    }

    void Upload(Layer layer, Bitmap bitmap, Rectangle part)
    {
        var bits = bitmap.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            context.UpdateSubresource(
                layer.Texture,
                0,
                new Box(part.Left, part.Top, 0, part.Right, part.Bottom, 1),
                bits.Scan0,
                (uint)bits.Stride,
                0
            );
        }
        finally
        {
            bitmap.UnlockBits(bits);
        }
    }

    public void SetPicture(Bitmap bitmap)
    {
        changes++;
        Fitted(ref picture, bitmap, true);
        context.GenerateMips(picture!.View);
    }

    // Skeletons over the input picture and over the avatar.
    public void SetMarks(Bitmap? input, Bitmap? card)
    {
        changes++;
        Fitted(ref marks, input, false);
        Fitted(ref cardMarks, card, false);
    }

    void Fitted(ref Layer? layer, Bitmap? bitmap, bool mips)
    {
        if (bitmap == null || layer?.Size != bitmap.Size)
        {
            layer?.Dispose();
            layer = bitmap == null ? null : Create(bitmap.Size, false, mips);
        }
        if (bitmap != null)
            Upload(layer!, bitmap, new(Point.Empty, bitmap.Size));
    }

    public Size Holds(int sheet) => sheets.TryGetValue(sheet, out var layer) ? layer.Size : Size.Empty;

    public void SetSheet(int id, Bitmap bitmap, Rectangle part)
    {
        if (Holds(id) != bitmap.Size)
        {
            sheets.Remove(id, out var old);
            old?.Dispose();
            sheets[id] = Create(bitmap.Size, false);
            part = new(Point.Empty, bitmap.Size);
        }
        Upload(sheets[id], bitmap, part);
    }

    public void TakeAvatar()
    {
        changes++;
        renderer.CopyTo(avatar.Texture);
        context.GenerateMips(avatar.View);
    }

    static readonly Vector4 Opaque = new(0, 0, 0, 1);

    static Vector4 V(RectangleF r) => new(r.X, r.Y, r.Width, r.Height);

    static Vector4 V(Color c, float amount) => new(c.R / 255f, c.G / 255f, c.B / 255f, amount);

    void Draw(string shader, Layer to, in Pass pass, params Layer?[] from)
    {
        context.PSUnsetShaderResources(0, 3);
        context.OMSetRenderTargets(to.Target!);
        context.RSSetViewport(new Viewport(to.Size.Width, to.Size.Height));
        for (int i = 0; i < from.Length; i++)
            if (from[i] is { } layer)
                context.PSSetShaderResource((uint)i, layer.View);
        context.UpdateSubresource(pass, constants);
        context.PSSetShader(shaders[shader]);
        context.Draw(4, 0);
    }

    Pass Whole(Layer to, float scale = 1) =>
        new()
        {
            Rect = new(0, 0, to.Size.Width, to.Size.Height),
            Screen = new(to.Size.Width, to.Size.Height, scale, 0),
        };

    // Dual Kawase: a wide blur for the price of a few small quads.
    void Blur(Layer from, Layer[] downs, Layer[] ups)
    {
        for (int i = 0; i < downs.Length; i++)
            Draw("PSDown", downs[i], Whole(downs[i]), i == 0 ? from : downs[i - 1]);
        for (int i = downs.Length - 2; i >= 0; i--)
            Draw("PSUp", ups[i], Whole(ups[i]), i == downs.Length - 2 ? downs[i + 1] : ups[i + 1]);
    }

    public bool Ready => ready.Wait(0);

    public void Render(ConsoleScene s)
    {
        Isolated(() => Compose(s));
        using var back = chain.GetBuffer<ID3D11Texture2D>(0);
        context.CopyResource(back, composed.Texture);
        chain.Present(0, PresentFlags.None).CheckError();
        ready.Used();
    }

    // The picture and its blurs change far less often than the glass in front of them moves.
    int changes;
    object? drawn;

    void Compose(ConsoleScene s)
    {
        var wanted = (changes, s.Picture, s.Card, s.CardCrop, s.Scale, s.Dark);
        if (!wanted.Equals(drawn))
            Backdrop(s);
        drawn = wanted;
        Front(s);
    }

    void Backdrop(ConsoleScene s)
    {
        float k = s.Scale;
        var dim = s.Dark ? V(Color.FromArgb(0x10, 0x10, 0x14), .5f) : V(Color.FromArgb(0xF2, 0xF2, 0xF6), .42f);
        context.OMSetBlendState(null);
        bool live = s.Picture.Width > 0 && picture != null;
        if (live)
            Draw("PSExtend", wall, Whole(wall, 4) with { Source = V(s.Picture) }, picture);
        else
            Draw(
                "PSWall",
                wall,
                Whole(wall) with
                {
                    Tint = s.Dark ? new(.07f, .075f, .1f, 1) : new(.80f, .84f, .90f, 1),
                    Touch = s.Dark ? new(.16f, .22f, .42f, 0) : new(.16f, .12f, .06f, 0),
                    Source = s.Dark ? new(.30f, .14f, .26f, 0) : new(.14f, .02f, .05f, 0),
                }
            );
        Blur(wall, wallDown, wallUp);
        Draw("PSBackdrop", scene, Whole(scene) with { Tint = live ? dim : default }, wallUp[0]);
        context.OMSetBlendState(over);
        var full = Whole(scene, k);
        if (live)
        {
            Draw(
                "PSPicture",
                scene,
                full with
                {
                    Rect = V(s.Picture),
                    Screen = full.Screen with { W = 30 * k },
                    Shape = new(18 * k, 2.4f, 1, 1),
                    Fx = new(0, 0, .22f, 0),
                    Source = new(0, 0, 1, 1),
                },
                picture
            );
            if (marks != null)
                Draw("PSLayer", scene, full with { Rect = V(s.Picture), Tint = Opaque }, marks);
        }
        if (s.Card.Width > 0)
        {
            bool plain = !live;
            Draw(
                "PSPicture",
                scene,
                full with
                {
                    Rect = V(s.Card),
                    Screen = full.Screen with { W = plain ? 0 : 30 * k },
                    Shape = new(plain ? 0 : 18 * k, 2.4f, 1, 1),
                    Tint = plain ? default
                        : s.Dark ? V(Color.FromArgb(0x26, 0x27, 0x2B), 1)
                        : V(Color.FromArgb(0xE4, 0xE7, 0xEC), 1),
                    Fx = new(0, 0, plain ? 0 : .3f, 0),
                    Source = V(s.CardCrop),
                },
                avatar
            );
            if (cardMarks != null && live)
                Draw("PSLayer", scene, full with { Rect = V(s.Card), Tint = Opaque }, cardMarks);
        }
        context.OMSetBlendState(null);
        Blur(scene, down, up);
        Draw("PSUp", slight, Whole(slight), down[1]);
    }

    void Front(ConsoleScene s)
    {
        float k = s.Scale;
        var full = Whole(scene, k);
        context.CopyResource(composed.Texture, scene.Texture);
        context.OMSetBlendState(over);
        if (s.Plate.Width > 0)
            Draw(
                "PSPlate",
                composed,
                full with
                {
                    Rect = V(s.Plate),
                    Shape = new(18 * k, 2.4f, 1, 1),
                    Tint = s.Dark ? V(Color.FromArgb(0x1C, 0x1C, 0x20), .62f) : V(Color.White, .62f),
                },
                scene,
                slight,
                up[0]
            );
        foreach (var pane in s.Glass)
        {
            var box = pane.Box;
            float bezel = Math.Min(Math.Min(box.Width, box.Height) * .42f, 24 * k);
            Draw(
                "PSGlass",
                composed,
                full with
                {
                    Rect = V(box),
                    Screen = full.Screen with { W = 34 * k },
                    Shape = new(Math.Min(pane.Radius, box.Height / 2), pane.Corner, bezel, s.Solid ? .01f : bezel * .95f),
                    Tint = s.Solid ? pane.Tint with { W = 1 } : pane.Tint,
                    Fx = new(1, (s.Dark ? .5f : .75f) * (pane.Radius < 2 ? .3f : 1), s.Dark ? .42f : .2f, .07f),
                    Touch = new(s.Pointer.X, s.Pointer.Y, pane.Glow, 0),
                    Flow = new(pane.Flow, 0, 0),
                },
                scene,
                slight,
                up[0]
            );
        }
        foreach (var (id, place) in s.Sheets)
        {
            var box = place.Box;
            box.Inflate(box.Width * (place.Wide - 1) / 2, box.Height * (place.Tall - 1) / 2);
            Draw(
                "PSLayer",
                composed,
                full with
                {
                    Rect = V(box),
                    Tint = new(0, 0, 0, place.Alpha),
                    Source = place.Fades ? new(0, 0, s.FadeTop, s.FadeBottom) : default,
                },
                sheets[id]
            );
        }
        if (s.Lenses.Count == 0)
            return;
        // A lifted knob is clear glass: it magnifies the control it slides over.
        context.CopyResource(under.Texture, composed.Texture);
        foreach (var lens in s.Lenses)
            Draw(
                "PSGlass",
                composed,
                full with
                {
                    Rect = V(lens.Box),
                    Screen = full.Screen with { W = 18 * k },
                    Shape = new(lens.Radius, lens.Corner, lens.Box.Height * .46f, lens.Box.Height * .3f * lens.Press),
                    Tint = lens.Tint,
                    Fx = new(0, .7f * lens.Press, .26f, .05f),
                    Flow = new(lens.Flow, 0, 0),
                },
                under
            );
    }

    // What is on screen, for the checks.
    public Bitmap Capture()
    {
        using var copy = device.CreateTexture2D(
            Format.B8G8R8A8_UNorm,
            (uint)size.Width,
            (uint)size.Height,
            bindFlags: BindFlags.None,
            usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read
        );
        context.CopyResource(copy, composed.Texture);
        var map = context.Map(copy, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            using var view = new Bitmap(size.Width, size.Height, (int)map.RowPitch, PixelFormat.Format32bppRgb, map.DataPointer);
            return view.Clone(new Rectangle(Point.Empty, size), PixelFormat.Format32bppRgb);
        }
        finally
        {
            context.Unmap(copy, 0);
        }
    }

    public void Dispose()
    {
        foreach (var layer in sized)
            layer.Dispose();
        foreach (var layer in sheets.Values)
            layer.Dispose();
        picture?.Dispose();
        marks?.Dispose();
        cardMarks?.Dispose();
        for (int i = owned.Count - 1; i >= 0; i--)
            owned[i].Dispose();
    }
}
