// Draws the console: the picture, its blurred extension, and the glass that floats above both.
cbuffer Drawing : register(b0)
{
    float4 Rect;   // x, y, width, height of the shape in pixels
    float4 Screen; // target width, height, pixels per point, margin drawn around Rect
    float4 Shape;  // corner radius, corner exponent, bezel width, glass thickness
    float4 Tint;   // colour, amount
    float4 Fx;     // blur, rim light, shadow, dispersion
    float4 Touch;  // pointer x, y, glow
    float4 Source; // what part of the texture to show, or a pass-specific range
    float4 Flow;   // direction of movement, from -1 to 1
};
Texture2D A : register(t0);
Texture2D B : register(t1);
Texture2D C : register(t2);
SamplerState Clamped : register(s0);
SamplerState Mirrored : register(s1);
SamplerState Exact : register(s2);

float4 VSQuad(uint id : SV_VertexID) : SV_Position
{
    float2 corner = float2(id & 1, id >> 1);
    // The shadow falls a little lower, so it needs more room than its own width.
    float room = Screen.w > 0 ? Screen.w + 6 * Screen.z : 0;
    float2 p = Rect.xy - room + corner * (Rect.zw + 2 * room);
    return float4(p.x / Screen.x * 2 - 1, 1 - p.y / Screen.y * 2, 0, 1);
}

// Exponent 2 gives circular ends for capsules; a little more gives the continuous corners of panels.
// Moving glass is a drop: full at the front, drawn out towards the back.
float Distance(float2 p)
{
    float2 middle = Rect.xy + Rect.zw / 2, along = clamp((p - middle) / (Rect.zw / 2), -1.2, 1.2);
    float2 drop = 1 + .17 * Flow.xy * along + .13 * abs(Flow.xy) * (.5 - along * along);
    p = middle + (p - middle) / drop.yx;
    float2 q = abs(p - Rect.xy - Rect.zw / 2) - Rect.zw / 2 + Shape.x;
    float2 o = max(q, 1e-4);
    float corner = pow(pow(o.x, Shape.y) + pow(o.y, Shape.y), 1 / Shape.y);
    return min(max(q.x, q.y), 0) + corner - Shape.x;
}

float2 Outward(float2 p)
{
    float2 g = float2(
        Distance(p + float2(1, 0)) - Distance(p - float2(1, 0)),
        Distance(p + float2(0, 1)) - Distance(p - float2(0, 1)));
    return g / max(length(g), 1e-4);
}

float Shadow(float2 p)
{
    float d = max(Distance(p - float2(0, 5 * Screen.z)), 0) / (Screen.w + 1e-4);
    float fall = saturate(1 - d * 1.15);
    return Fx.z * fall * fall * fall;
}

float Noise(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453) - .5; }

// The picture mirrored at its edges, so that it seems to continue under the glass.
float4 PSExtend(float4 at : SV_Position) : SV_Target
{
    float2 p = at.xy * Screen.z;
    return float4(A.SampleLevel(Mirrored, (p - Source.xy) / Source.zw, 3).rgb, 1);
}

// A studio wall with two soft lights, for when there is no picture.
float4 PSWall(float4 at : SV_Position) : SV_Target
{
    float2 p = at.xy / Screen.xy;
    float a = exp(-6 * dot(p - float2(.22, .18), p - float2(.22, .18)));
    float b = exp(-5 * dot(p - float2(.86, .74), p - float2(.86, .74)));
    return float4(Tint.rgb + a * Touch.rgb + b * Source.rgb, 1);
}

float4 PSDown(float4 at : SV_Position) : SV_Target
{
    float2 uv = at.xy / Screen.xy, h = .5 / Screen.xy;
    float3 c = A.SampleLevel(Clamped, uv, 0).rgb * 4;
    c += A.SampleLevel(Clamped, uv - h, 0).rgb + A.SampleLevel(Clamped, uv + h, 0).rgb;
    c += A.SampleLevel(Clamped, uv + float2(h.x, -h.y), 0).rgb + A.SampleLevel(Clamped, uv - float2(h.x, -h.y), 0).rgb;
    return float4(c / 8, 1);
}

float4 PSUp(float4 at : SV_Position) : SV_Target
{
    float2 uv = at.xy / Screen.xy, h = 1 / Screen.xy;
    float3 c = 0;
    c += A.SampleLevel(Clamped, uv + float2(-2, 0) * h, 0).rgb + A.SampleLevel(Clamped, uv + float2(2, 0) * h, 0).rgb;
    c += A.SampleLevel(Clamped, uv + float2(0, -2) * h, 0).rgb + A.SampleLevel(Clamped, uv + float2(0, 2) * h, 0).rgb;
    c += 2 * (A.SampleLevel(Clamped, uv + float2(-1, 1) * h, 0).rgb + A.SampleLevel(Clamped, uv + float2(1, 1) * h, 0).rgb);
    c += 2 * (A.SampleLevel(Clamped, uv + float2(-1, -1) * h, 0).rgb + A.SampleLevel(Clamped, uv + float2(1, -1) * h, 0).rgb);
    return float4(c / 12, 1);
}

float4 PSBackdrop(float4 at : SV_Position) : SV_Target
{
    float3 c = A.SampleLevel(Clamped, at.xy / Screen.xy, 0).rgb;
    return float4(lerp(c, Tint.rgb, Tint.a) + Noise(at.xy) / 255, 1);
}

// A picture with rounded corners on an optional plate. Textures are premultiplied.
float4 PSPicture(float4 at : SV_Position) : SV_Target
{
    float cover = Shape.x > 0 ? saturate(.5 - Distance(at.xy)) : 1;
    float2 uv = Source.xy + (at.xy - Rect.xy) / Rect.zw * Source.zw;
    float4 c = A.Sample(Clamped, uv);
    c += float4(Tint.rgb, 1) * Tint.a * (1 - c.a);
    c *= cover;
    return c + float4(0, 0, 0, Fx.z > 0 ? Shadow(at.xy) * (1 - cover) : 0);
}

// A blurred plate for text beside the picture: content, so it neither bends nor catches light.
float4 PSPlate(float4 at : SV_Position) : SV_Target
{
    float cover = saturate(.5 - Distance(at.xy));
    return float4(lerp(C.SampleLevel(Clamped, at.xy / Screen.xy, 0).rgb, Tint.rgb, Tint.a), 1) * cover;
}

// Controls and skeletons, drawn beforehand. Content that scrolls fades out at the window's ends.
float4 PSLayer(float4 at : SV_Position) : SV_Target
{
    float reach = 30 * Screen.z;
    float4 c = A.SampleLevel(Clamped, (at.xy - Rect.xy) / Rect.zw, 0) * Tint.a;
    c *= lerp(1, smoothstep(0, reach, at.y), Source.z);
    return c * lerp(1, smoothstep(0, reach, Screen.y - at.y), Source.w);
}

float3 Behind(float2 p, float blur)
{
    float2 uv = p / Screen.xy;
    if (Fx.x <= 0)
        return A.SampleLevel(Clamped, uv, 0).rgb;
    return lerp(B.SampleLevel(Clamped, uv, 0).rgb, C.SampleLevel(Clamped, uv, 0).rgb, blur * Fx.x);
}

// A slab of glass whose rim is rounded like a lens. Light from the picture is refracted at the
// rim by Snell's law, scattered by blur, tinted for legibility and lit from the top left.
float4 PSGlass(float4 at : SV_Position) : SV_Target
{
    float2 p = at.xy;
    float d = Distance(p), cover = saturate(.5 - d), shade = Shadow(p) * (1 - cover);
    if (cover <= 0)
        return float4(0, 0, 0, shade);
    float2 outward = Outward(p);
    float depth = max(-d, 0), t = saturate(depth / Shape.z), u = 1 - t, u4 = u * u * u * u;
    float height = pow(max(1 - u4, 1e-4), .25);
    float slope = min(u * u * u / pow(max(1 - u4, 1e-3), .75), 5) * Shape.w / Shape.z;
    float3 ray = refract(float3(0, 0, -1), normalize(float3(outward * slope, 1)), 1 / 1.5);
    float2 bend = ray.xy / -ray.z * Shape.w * (1 + height);
    float blur = smoothstep(0, 1, t);
    float3 c = float3(
        Behind(p + bend * (1 - Fx.w), blur).r,
        Behind(p + bend, blur).g,
        Behind(p + bend * (1 + Fx.w), blur).b);
    float light = dot(c, float3(.2126, .7152, .0722));
    c = lerp(light.xxx, c, 1.45);
    c = lerp(c, Tint.rgb, Tint.a * lerp(.45, 1, smoothstep(0, 1, t)));
    float facing = dot(outward, normalize(float2(-.55, -.83)));
    float lit = pow(abs(facing), 1.6) * (facing > 0 ? 1 : .55) + .1;
    float k = Screen.z, edge = (depth - .7 * k) / (.75 * k);
    c += Fx.y * lit * (exp(-edge * edge) + .16 * exp(-depth / (Shape.z * .4)));
    float2 away = (p - Touch.xy) / (46 * k);
    c += Touch.z * .22 * exp(-dot(away, away));
    c += Noise(p) / 255;
    return float4(saturate(c) * cover, cover + shade);
}
