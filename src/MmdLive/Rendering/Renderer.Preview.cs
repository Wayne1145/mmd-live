using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace MmdLive.Rendering;

// What the console needs to show the avatar. The picture never leaves the graphics card.
internal sealed unsafe partial class Renderer
{
    public Matrix4x4 ViewProjection { get; private set; }
    public Size Size => new(width, height);
    internal ID3D11Device Device => device;
    internal ID3D11DeviceContext Context => context;

    internal void CopyTo(ID3D11Texture2D texture) =>
        context.ResolveSubresource(texture, 0, canvas, 0, Format.B8G8R8A8_UNorm);
}
