struct VertexInput {
    float3 position : POSITION;
    float3 normal : NORMAL;
    float2 uv : TEXCOORD0;
    int4 bones : BLENDINDICES;
    float4 weights : BLENDWEIGHT;
    uint2 morphRange : TEXCOORD1;
    float edge : TEXCOORD2;
};
struct VertexOutput { float4 position : SV_Position; centroid float3 normal : NORMAL; centroid float2 uv : TEXCOORD0; };
struct Transform { row_major float4x4 skinMatrix; };
struct Offset { float3 shift; uint morph; };
StructuredBuffer<Transform> transforms : register(t0);
StructuredBuffer<Offset> offsets : register(t1);
StructuredBuffer<float> weights : register(t2);
cbuffer Scene : register(b0) {
    row_major float4x4 viewProjection;
    float4 keyDirection, keyColor, fillDirection, fillColor, rimDirection, rimColor;
    float4 edgeUnit; // clip-space size of one edge unit
};
// ambient.w: 1 in the blended pass. style: sphere mode (0 none, 1 multiply, 2 add), toon on/off, edge width.
cbuffer Material : register(b1) { float4 tint; float4 ambient; float4 specular; float4 edgeColor; float4 style; };
Texture2D albedo : register(t0);
Texture2D sphere : register(t1);
Texture2D toon : register(t2);
SamplerState surfaceSampler : register(s0);
SamplerState clampSampler : register(s1);
VertexOutput VSMain(VertexInput v) {
    float3 p=v.position;
    for(uint i=0;i<v.morphRange.y;++i) { Offset d=offsets[v.morphRange.x+i]; p+=d.shift*weights[d.morph]; }
    float4 world=0;float3 normal=0;
    [unroll] for(int k=0;k<4;++k){ if(v.weights[k]>0){
        world+=v.weights[k]*mul(float4(p,1),transforms[v.bones[k]].skinMatrix);
        normal+=v.weights[k]*mul(v.normal,(float3x3)transforms[v.bones[k]].skinMatrix);
    }}
    VertexOutput o;o.position=mul(float4(world.xyz,1),viewProjection);o.normal=normalize(normal);o.uv=v.uv;return o;
}
// The outline is the back of the model, pushed outwards by a constant width on screen.
VertexOutput VSEdge(VertexInput v) {
    VertexOutput o=VSMain(v);
    float2 side=mul(float4(o.normal,0),viewProjection).xy/edgeUnit.xy;
    o.position.xy+=side/max(length(side),1e-5)*edgeUnit.xy*style.z*v.edge*o.position.w;
    return o;
}
float4 PSEdge(VertexOutput i) : SV_Target {
    clip(albedo.Sample(surfaceSampler,i.uv).a*tint.a-.5);
    return edgeColor;
}
float4 PSMain(VertexOutput i, bool front : SV_IsFrontFace) : SV_Target {
    float4 color=albedo.Sample(surfaceSampler,i.uv)*tint;
    clip(color.a-0.008);
    if(ambient.w<.5)clip(color.a-.995);else clip(.99499-color.a);
    // Both sides are drawn: the inside of a skirt or of hair is lit as the surface facing the camera.
    float3 n=normalize(front?i.normal:-i.normal);
    float facing=dot(n,keyDirection.xyz);
    float3 key=saturate(facing*.68+.32);
    if(style.y>.5)key=(key*.65+.35)*toon.SampleLevel(clampSampler,float2(.5,.5-facing*.5),0).rgb;
    float fill=saturate(dot(n,fillDirection.xyz)*.66+.34);
    float rim=pow(1-abs(n.z),2.8)*saturate(dot(n,rimDirection.xyz)*.68+.32);
    float3 lit=ambient.xyz*.22+.25+key*keyColor.rgb+fill*fillColor.rgb;
    // Roll bright light off towards 1.35, so light surfaces keep their shading instead of clipping to white.
    lit=lit<.85?lit:.85+.5*(1-exp((.85-lit)/.5));
    float3 shaded=color.rgb*lit;
    // The camera looks along +Z with +X on the left, so -x is right on screen.
    float3 ball=sphere.Sample(clampSampler,float2(.5-n.x*.5,.5-n.y*.5)).rgb;
    if(style.x>1.5)shaded+=ball;else if(style.x>.5)shaded*=ball;
    if(specular.w>0)shaded+=specular.rgb*keyColor.rgb*pow(saturate(dot(n,normalize(keyDirection.xyz+float3(0,0,-1)))),specular.w);
    return float4(saturate(shaded+rim*rimColor.rgb),saturate(color.a));
}
