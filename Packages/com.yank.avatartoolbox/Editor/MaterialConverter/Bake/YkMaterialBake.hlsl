// The bake passes. Needs no shader package and no render pipeline.
// ToneCorrection, the gradation map and the first four blend modes are ported from lilToon (MIT, Copyright (c) 2020-present lilxyzw), see THIRD_PARTY_NOTICES.md.
#ifndef YK_MATERIAL_BAKE_INCLUDED
#define YK_MATERIAL_BAKE_INCLUDED
#include "UnityCG.cginc"

struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
v2f vert(float4 vertex : POSITION, float2 uv : TEXCOORD0) { v2f o; o.pos = UnityObjectToClipPos(vertex); o.uv = uv; return o; }

sampler2D _Acc;                       // result so far (half float, in the color space of the project)
sampler2D _T0, _T1, _T2, _T3;         // inputs
float4 _M0[2], _M1[2], _M2[2], _M3[2];// output uv -> input uv, 2x3
float4 _Clip0;                        // 1 = outside 0-1 is empty, per input
float4 _Lacks[4];                     // 1 = a channel of the file that the imported texture does not have, per input
float _IsLinear;                      // 1 = linear project

float2 Xf(float4 m[2], float2 uv) { return float2(dot(m[0].xyz, float3(uv, 1)), dot(m[1].xyz, float3(uv, 1))); }
float Inside(float2 uv) { return all(uv >= 0) && all(uv <= 1) ? 1.0 : 0.0; }
float4 Seen(float4 c, float4 lacks) { return c * (1 - lacks) + float4(0, 0, 0, lacks.a); }
float4 Tap(sampler2D t, float4 m[2], float2 uv, float clipIt, float4 lacks) { float2 p = Xf(m, uv); return Seen(tex2D(t, p), lacks) * lerp(1.0, Inside(p), clipIt); }

float3 ToSRGB(float3 c) { c = max(c, 0); return lerp(c * 12.92, 1.055 * pow(c, 1.0 / 2.4) - 0.055, step(0.0031308, c)); }
float3 ToLinear(float3 c) { c = max(c, 0); return lerp(c / 12.92, pow((c + 0.055) / 1.055, 2.4), step(0.04045, c)); }

// ── pack ──
float4 _W[4], _WK;                    // channel weights, constant added before the curve
float4 _Scale, _Offset, _Curve;       // per output channel
float4 _Scale2, _Offset2;
float _BaseLuma;                      // average luminance of the base color, only for curve 5
float4 _Keep;                         // 1 = this channel stays as it is in _Acc
float Curve(float x, float k)
{
    x = max(x, 0);
    if (k > 4.5)                                  // albedo multiplier -> red channel of the HDRP detail map
        return x <= 1 ? 0.5 - 0.5 * sqrt(1 - sqrt(x)) : 0.5 + 0.5 * min(1, sqrt(sqrt(_BaseLuma) * (sqrt(x) - 1) / max(1 - sqrt(_BaseLuma), 1e-4)));
    x = min(x, 1);
    if (k < 0.5) return x;
    if (k < 1.5) return sqrt(x);                 // roughness^2 -> roughness
    if (k < 2.5) return x * x;
    if (k < 3.5) return ToLinear(x.xxx).x;       // [Gamma] value stored in a texture
    return ToSRGB(x.xxx).x;
}
float4 fragPack(v2f i) : SV_Target
{
    float4 raw = float4(dot(Tap(_T0, _M0, i.uv, _Clip0.x, _Lacks[0]), _W[0]), dot(Tap(_T1, _M1, i.uv, _Clip0.y, _Lacks[1]), _W[1]),
                        dot(Tap(_T2, _M2, i.uv, _Clip0.z, _Lacks[2]), _W[2]), dot(Tap(_T3, _M3, i.uv, _Clip0.w, _Lacks[3]), _W[3])) + _WK;
    raw = raw * _Scale + _Offset;
    raw = float4(Curve(raw.x, _Curve.x), Curve(raw.y, _Curve.y), Curve(raw.z, _Curve.z), Curve(raw.w, _Curve.w));
    return lerp(saturate(raw * _Scale2 + _Offset2), tex2D(_Acc, i.uv), _Keep);
}

// ── color adjust (T0 = mask, T1 = gradation) ──
float4 _Hsvg, _MaskW, _CM[3];         // _CM = extra 3x4 color matrix (luma saturation, hue around the grey axis, brightness)
float _GradStrength;
float3 ToneCorrection(float3 c, float4 hsvg)
{
    c = pow(abs(c), hsvg.w);
    float4 p = (c.b > c.g) ? float4(c.bg, -1.0, 2.0 / 3.0) : float4(c.gb, 0.0, -1.0 / 3.0);
    float4 q = (p.x > c.r) ? float4(p.xyw, c.r) : float4(c.r, p.yzx);
    float d = q.x - min(q.w, q.y), e = 1.0e-10;
    float3 h = float3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
    h = float3(h.x + hsvg.x, saturate(h.y * hsvg.y), saturate(h.z * hsvg.z));
    return h.z - h.z * h.y + h.z * h.y * saturate(abs(frac(h.x + float3(1.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
}
float4 fragAdjust(v2f i) : SV_Target
{
    float4 a = tex2D(_Acc, i.uv);
    float3 c = ToneCorrection(a.rgb, _Hsvg);
    c = max(float3(dot(_CM[0], float4(c, 1)), dot(_CM[1], float4(c, 1)), dot(_CM[2], float4(c, 1))), 0);
    if (_GradStrength > 0)
    {
        float3 s = _IsLinear > 0.5 ? ToSRGB(c) : c;
        float3 g = float3(tex2Dlod(_T1, float4(s.r, .5, 0, 0)).r, tex2Dlod(_T1, float4(s.g, .5, 0, 0)).g, tex2Dlod(_T1, float4(s.b, .5, 0, 0)).b);
        c = lerp(c, _IsLinear > 0.5 ? ToLinear(g) : g, _GradStrength);
    }
    return float4(lerp(a.rgb, c, dot(Tap(_T0, _M0, i.uv, 0, _Lacks[0]), _MaskW)), a.a);
}

// ── layer (T0 = layer, T1 = mask) ──
float4 _Color, _MaskRemap;            // color in the working space; mask scale, offset, rgb mask on/off
float4 _SrcW;                         // used when _SrcGray is 1
float _Blend, _AlphaMode, _Strength, _FixedAlpha, _NoTexAlpha, _SrcGray, _Lod, _DetailScale;
float3 Blend(float3 b, float3 s, float m)
{
    if (m < 0.5) return s;                              // Normal
    if (m < 1.5) return b + s;                          // Add
    if (m < 2.5) return max(b + s - b * s, b);          // Screen (lilToon)
    if (m < 3.5) return b * s;                          // Multiply
    if (m < 4.5) return lerp(2 * b * s, 1 - 2 * (1 - b) * (1 - s), step(0.5, b)); // Overlay
    if (m < 5.5) return min(b, s);                      // Darken
    if (m < 6.5) return max(b, s);                      // Lighten
    if (m < 7.5) return max(b - s, 0);                  // Subtract
    if (m < 8.5) return b + b * s;                      // Mixed (Poiyomi)
    if (m < 9.5) return 1 - (1 - b) * (1 - s);          // Screen (plain)
    if (m < 10.5) return b;                             // Keep, for alpha only
    if (m < 11.5) return lerp(1, b / max(s, 1e-4), step(3e-4, s)); // Divide: absolute shade color -> multiplier
    float3 d = s * 2 - 1, k = saturate(abs(d) * _DetailScale);     // HDRP detail albedo
    float3 q = lerp(sqrt(max(b, 0)), step(0, d), k * k); return q * q;
}
float4 fragLayer(v2f i) : SV_Target
{
    float4 a = tex2D(_Acc, i.uv);
    float2 p = Xf(_M0, i.uv);
    float4 s = Seen(_Lod < 0 ? tex2D(_T0, p) : tex2Dlod(_T0, float4(p, 0, _Lod)), _Lacks[0]);
    if (_SrcGray > 0.5) s = float4(dot(s, _SrcW).xxx, 1);
    if (_NoTexAlpha > 0.5) s.a = 1;
    s.a *= lerp(1.0, Inside(p), _Clip0.x);              // only the alpha: with an alpha mode the rgb shows everywhere
    s *= _Color;
    float4 mt = Tap(_T1, _M1, i.uv, _Clip0.y, _Lacks[1]);
    float3 m = _MaskRemap.z > 0.5 ? mt.rgb : dot(mt, _MaskW).xxx;
    m = saturate(m * _MaskRemap.x + _MaskRemap.y) * _Strength;
    float la = s.a * m.x;
    if (_AlphaMode > 0.5)
    {
        a.a = _AlphaMode < 1.5 ? la : _AlphaMode < 2.5 ? a.a * la : _AlphaMode < 3.5 ? saturate(a.a + la) : saturate(a.a - la);
        if (_FixedAlpha > 0.5) { s.a = 1; m = 1; }       // lilToon: the rgb is fully blended after an alpha mode
    }
    a.rgb = lerp(a.rgb, Blend(a.rgb, s.rgb, _Blend), s.a * m);
    return a;
}

// ── normal (T0, T1 = maps, T2 = mask of the second) ──
float4 _Decode, _NScale;              // 0 RGB, 1 AG, 2 RG, 3 R*A,G ; scale per map, z = flip G of 0, w = flip G of 1
float _ZFirst, _NBlend, _NOut;        // _ZFirst 1 = SRP scale; blend -1 first map only, 0 whiteout, 1 RNM; out 0 RGB, 1 HDRP detail (G = y, A = x)
float _NMaskLerp;                     // the mask: 0 = multiplies the strength of the second map (lilToon), 1 = lerp after blending (Standard, URP, HDRP)
float3 Decode(float4 t, float mode, float scale, float flipG)
{
    float2 xy = mode < 0.5 ? t.rg : mode < 1.5 ? t.ag : mode < 2.5 ? t.rg : float2(t.r * t.a, t.g);
    xy = xy * 2 - 1;
    if (flipG > 0.5) xy.y = -xy.y;
    float z = sqrt(1 - saturate(dot(xy, xy)));
    xy *= scale;
    return float3(xy, _ZFirst > 0.5 ? z : sqrt(1 - saturate(dot(xy, xy))));
}
float4 fragNormal(v2f i) : SV_Target
{
    float m = saturate(dot(Tap(_T2, _M2, i.uv, _Clip0.z, _Lacks[2]), _MaskW));
    float3 a = Decode(Tap(_T0, _M0, i.uv, 0, _Lacks[0]), _Decode.x, _NScale.x, _NScale.z);
    float3 n = a;
    if (_NBlend > -0.5)
    {
        float3 b = Decode(Tap(_T1, _M1, i.uv, 0, _Lacks[1]), _Decode.y, _NMaskLerp > 0.5 ? _NScale.y : _NScale.y * m, _NScale.w);
        if (_ZFirst > 0.5) b = normalize(b);
        if (_NBlend < 0.5) n = normalize(float3(a.xy + b.xy, a.z * b.z));
        else { float3 t = a + float3(0, 0, 1), u = b * float3(-1, -1, 1); n = t / max(t.z, 1e-4) * dot(t, u) - u; }
        if (_NMaskLerp > 0.5) n = lerp(a, n, m);
    }
    n = normalize(n) * 0.5 + 0.5;
    return _NOut < 0.5 ? float4(n, 1) : float4(0.5, n.y, 0.5, n.x);
}

// ── workflow (T0 = diffuse or base, T1 = specular, or metallic in _MaskW) ──
float _Flow;                          // 0 base, 1 metallic from specular; 2 diffuse, 3 specular from metallic
float _F0;                            // reflectance of non-metals
float PLum(float3 c) { return sqrt(dot(c * c, float3(0.299, 0.587, 0.114))); }
float4 fragFlow(v2f i) : SV_Target
{
    float4 d = Tap(_T0, _M0, i.uv, 0, _Lacks[0]), s = Tap(_T1, _M1, i.uv, 0, _Lacks[1]);
    if (_Flow > 1.5)
    {
        float k = saturate(dot(s, _MaskW)); float3 f0 = lerp(_F0, d.rgb, k);
        return _Flow > 2.5 ? float4(f0, 1) : float4(d.rgb * (1 - k) * (1 - _F0) / max(1 - max(f0.r, max(f0.g, f0.b)), 1e-4), d.a);
    }
    float o = 1 - max(s.r, max(s.g, s.b)), ls = PLum(s.rgb), m = 0;
    if (ls >= _F0) { float b = PLum(d.rgb) * o / (1 - _F0) + ls - 2 * _F0, c = _F0 - ls; m = saturate((-b + sqrt(max(b * b - 4 * _F0 * c, 0))) / (2 * _F0)); }
    float3 fromD = d.rgb * o / ((1 - _F0) * max(1 - m, 1e-4)), fromS = (s.rgb - _F0 * (1 - m)) / max(m, 1e-4);
    return _Flow > 0.5 ? float4(m.xxx, 1) : float4(saturate(lerp(fromD, fromS, m * m)), d.a);
}

// ── lookup table, 256x16: sixteen slices for blue, red to the right, green downwards (T0 = base color, T1 = table) ──
float4 fragLut(v2f i) : SV_Target
{
    float3 c = Tap(_T0, _M0, i.uv, 0, _Lacks[0]).rgb;
    c = saturate(_IsLinear > 0.5 ? ToSRGB(c) : c);
    float slice = floor(min(c.b * 15, 14.999)), f = c.b * 15 - slice;
    float2 p = float2((c.r * 15 + 0.5) / 256 + slice / 16, 1 - (c.g * 15 + 0.5) / 16);
    return lerp(tex2Dlod(_T1, float4(p, 0, 0)), tex2Dlod(_T1, float4(p.x + 1.0 / 16, p.y, 0, 0)), f);
}

// ── encode: result -> bytes ──
float4 _Div;                          // HDR scale taken out per channel
float _OutSRGB;
float4 fragEncode(v2f i) : SV_Target
{
    float4 a = tex2D(_Acc, i.uv);
    a.rgb = max(a.rgb / max(_Div.rgb, 1e-6), 0);   // NaN becomes 0
    if (_OutSRGB > 0.5 && _IsLinear > 0.5) a.rgb = ToSRGB(a.rgb);
    return saturate(a);
}
#endif
