namespace Glowline.Rendering.Stage;

static class StageShaders
{
    public const string Scene = @"
cbuffer Data : register(b0)
{
    row_major float4x4 World; row_major float4x4 ViewProj; row_major float4x4 LightViewProj;
    float4 Cam;        // xyz place, w shadow texel (0 without shadows)
    float4 Light;      // xyz direction it travels, w power
    float4 LightColor;
    float4 BaseMetal;
    float4 Surface;    // roughness, glow, opacity, 1 = glass
    float4 Wear;       // x wears the cover, y how lit, z where the light ends along x, w how sharp (its sign is the way it runs)
    float4 Sky; float4 Ground; float4 Key; float4 Side; float4 Rim;
    float4 KeyDir; float4 SideDir; float4 RimDir;
    float4 Sung;       // rgb colour of the lit part, w its own glow
    float4 Skin;       // x 1 = a model with a picture, 2 = only what the picture cuts away; y 1 = cut, 2 = see-through; z where it is cut; w light of its own colour
    float4 Shine;      // rgb light a model gives off, w uses the colours of its corners
};
Texture2D<float> Shadow : register(t0);
Texture2D Cover : register(t1);
SamplerComparisonState ShadowSampler : register(s0);
SamplerState CoverSampler : register(s1);
struct VSIn { float3 p : POSITION; float3 n : NORMAL; float3 uv : TEXCOORD0; float4 c : COLOR0; };
struct PSIn { float4 sv : SV_Position; float3 w : TEXCOORD0; float3 n : TEXCOORD1; float3 uv : TEXCOORD2; float x : TEXCOORD3; float4 c : COLOR0; };
PSIn VS(VSIn i)
{
    PSIn o;
    float4 w = mul(float4(i.p, 1), World);
    o.w = w.xyz; o.sv = mul(w, ViewProj); o.n = mul(float4(i.n, 0), World).xyz; o.uv = i.uv; o.x = i.p.x;
    o.c = Shine.w > 0 ? float4(i.c.rgb * i.c.rgb, i.c.a) : 1;
    return o;
}
float4 ShadowVS(VSIn i) : SV_Position { return mul(mul(float4(i.p, 1), World), LightViewProj); }
PSIn ShadowCutVS(VSIn i) { PSIn o = VS(i); o.sv = mul(float4(o.w, 1), LightViewProj); return o; }
void ShadowCutPS(PSIn i) { clip(Cover.Sample(CoverSampler, i.uv.xy).a * i.c.a - Skin.z); }

// The floor of the editor: thin lines every unit, stronger every five, and the two axes in their colors.
PSIn GridVS(uint id : SV_VertexID)
{
    PSIn o = (PSIn)0;
    float2 c = float2(id == 1 || id == 2 || id == 4 ? 1 : -1, id == 2 || id == 4 || id == 5 ? 1 : -1) * Wear.w + Wear.xy;
    float4 w = mul(float4(c.x, 0, c.y, 1), World);
    o.w = w.xyz; o.sv = mul(w, ViewProj); o.uv = float3(c, 0);
    return o;
}
float4 GridPS(PSIn i) : SV_Target
{
    float2 g = i.uv.xy, f = max(fwidth(g), 1e-5);
    float2 a = abs(frac(g - 0.5) - 0.5) / f, b = abs(frac(g / 5 - 0.5) - 0.5) * 5 / f;
    float dense = saturate(1.2 - max(f.x, f.y) * 5);
    float thin = saturate(1.1 - min(a.x, a.y)) * 0.34 * dense, strong = saturate(1.1 - min(b.x, b.y)) * 0.6;
    float3 color = float3(0.16, 0.165, 0.18);
    float alpha = max(thin, strong);
    float alongX = saturate(1.5 - abs(g.y) / f.y), alongZ = saturate(1.5 - abs(g.x) / f.x);
    color = lerp(color, Sung.rgb, alongX); color = lerp(color, Shine.rgb, alongZ);
    alpha = max(alpha, max(alongX, alongZ) * 0.95);
    alpha *= pow(saturate(1 - length(g - Wear.xy) / Wear.z), 0.7);
    return float4(color * alpha, alpha);
}
float4 MaskPS(PSIn i) : SV_Target { if (Skin.y == 1) clip(Cover.Sample(CoverSampler, i.uv.xy).a - Skin.z); return 1; }

// A made-up photo studio: a dark room, two soft boxes and a coloured rim.
float3 Env(float3 d, float rough)
{
    float e = lerp(0.04, 0.6, rough);
    float3 c = lerp(Ground.rgb, Sky.rgb, saturate(d.y * 0.5 + 0.5));
    c += smoothstep(0.55 - e, 0.55 + e, dot(d, KeyDir.xyz)) * Key.rgb;
    c += smoothstep(0.75 - e, 0.75 + e, dot(d, SideDir.xyz)) * Side.rgb;
    c += smoothstep(0.70 - e, 0.70 + e, dot(d, RimDir.xyz)) * Rim.rgb;
    return c;
}
float ShadowAt(float3 w)
{
    if (Cam.w <= 0) return 1;
    float4 l = mul(float4(w, 1), LightViewProj);
    float2 uv = l.xy * float2(0.5, -0.5) + 0.5;
    if (any(uv != saturate(uv)) || l.z > 1) return 1;
    float s = 0;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
        s += Shadow.SampleCmpLevelZero(ShadowSampler, uv + float2(x, y) * Cam.w, l.z - 0.0025);
    return s / 9;
}
float4 PS(PSIn i) : SV_Target
{
    float3 n = normalize(i.n), v = normalize(Cam.xyz - i.w), l = normalize(-Light.xyz), h = normalize(v + l);
    if (dot(n, v) < 0) n = -n;
    float3 base = BaseMetal.rgb * i.c.rgb; float metal = BaseMetal.a, rough = max(0.05, Surface.x), solid = 1;
    float4 worn4 = Wear.x + Skin.x > 0 ? Cover.Sample(CoverSampler, i.uv.xy) : 1;
    float worn = Wear.x * i.uv.z;
    if (Skin.x == 1) base *= worn4.rgb;
    if (Skin.y > 0)
    {
        solid = worn4.a * i.c.a;
        if (Skin.y == 1) { clip(solid - Skin.z); solid = 1; }
    }
    else worn *= worn4.a; // where a picture has holes, what is behind it is the body's own colour
    if (worn > 0) { base = lerp(base, worn4.rgb, worn); metal *= 1 - 0.75 * worn; rough = lerp(rough, max(rough, 0.3), worn); }
    float glow = Surface.y + Skin.w, lit = 0;
    if (Wear.y > 0) { lit = Wear.y * saturate((Wear.z - i.x) * Wear.w + 0.5); base = lerp(base, Sung.rgb, lit); glow += Sung.a * lit; }
    float nv = saturate(dot(n, v)) + 1e-4, nl = saturate(dot(n, l)), nh = saturate(dot(n, h)), vh = saturate(dot(v, h));
    float3 f0 = lerp(0.04, base, metal);
    float a2 = pow(rough, 4), dd = nh * nh * (a2 - 1) + 1;
    float k = (rough + 1) * (rough + 1) / 8;
    float3 F = f0 + (1 - f0) * pow(1 - vh, 5);
    float3 spec = a2 / (3.14159 * dd * dd) * F / (4 * (nv * (1 - k) + k) * (nl * (1 - k) + k));
    float3 sun = nl * ShadowAt(i.w) * Light.w * LightColor.rgb;
    float3 Fa = f0 + (max(1 - rough, f0) - f0) * pow(1 - nv, 5);
    float3 shine = spec * sun + Env(reflect(-v, n), rough) * Fa;
    float3 body = (1 - F) * (1 - metal) * base / 3.14159 * sun + Env(n, 1) * base * (1 - metal) * 0.5 + base * glow + Shine.rgb;
    float alpha = 1;
    if (Surface.w > 0)
    {
        // Glass: see-through in the middle, solid at the edges, and its reflections stay bright.
        float edge = pow(1 - nv, 2.5);
        shine *= 2.2;
        float g = max(shine.r, max(shine.g, shine.b));
        alpha = saturate(max(max(0.16 + 0.7 * edge, g), lit * 0.8)); // a sung word fills with light
        body = body * alpha + base * edge * 0.35;
    }
    return float4(body + shine, alpha) * (Surface.z * solid);
}";

    public const string Post = @"
Texture2D Src : register(t0); Texture2D Glow : register(t1); SamplerState Lin : register(s0);
cbuffer Post : register(b0) { float4 Step; };
struct V { float4 sv : SV_Position; float2 uv : TEXCOORD0; };
V VS(uint id : SV_VertexID) { V o; o.uv = float2((id << 1) & 2, id & 2); o.sv = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1); return o; }
float4 Bright(V i) : SV_Target { float3 c = min(Src.Sample(Lin, i.uv).rgb, 12); float m = max(c.r, max(c.g, c.b)); return float4(c * saturate((m - 1.0) / max(m, 1e-3)), 1); }
float4 Blur(V i) : SV_Target
{
    float4 s = 0, t = 0;
    for (int k = -8; k <= 8; k++) { float w = exp(-k * k / 11.0); s += Src.Sample(Lin, i.uv + Step.xy * k) * w; t += w; }
    return s / t;
}
// A line around what is selected, outside of its shape.
float4 Outline(V i) : SV_Target
{
    float inside = Src.Sample(Lin, i.uv).r, around = 0;
    for (int k = 0; k < 16; k++)
    {
        float2 d = float2(cos(k * 0.3927), sin(k * 0.3927));
        around = max(around, max(Src.SampleLevel(Lin, i.uv + d * Step.xy, 0).r, Src.SampleLevel(Lin, i.uv + d * Step.xy * 0.5, 0).r));
    }
    float a = saturate(around - inside);
    return float4(float3(1, 0.58, 0.16) * a, a);
}
float3 Tone(float3 x) { x = saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14)); return pow(x, 1 / 2.2); }
float4 Final(V i) : SV_Target
{
    float4 c = Src.Sample(Lin, i.uv);                       // premultiplied, linear
    float a = saturate(c.a);
    float3 rgb = a > 0 ? Tone(c.rgb / max(a, 1e-4)) * a : 0; // WPF blends gamma-coded premultiplied colour
    if (Step.x > 0) { float3 g = 1 - exp(-Glow.Sample(Lin, i.uv).rgb * Step.x); rgb = rgb + g * (1 - rgb); }
    return float4(rgb, max(a, max(rgb.r, max(rgb.g, rgb.b)))); // colour never above alpha: valid for WPF
}";
}
