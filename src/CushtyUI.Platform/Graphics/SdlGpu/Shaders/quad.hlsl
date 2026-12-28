// One instanced "uber quad": analytic rounded-rect SDF with per-corner radii, border and clip.
// Shading happens in physical pixels so anti-aliasing is exactly ~1 device pixel wide at any DPI.
// Output is premultiplied alpha.
// Compiled offline with -DVERTEX (vs_6_0) and -DFRAGMENT (ps_6_0) into DXIL, SPIR-V, and MSL.

struct Globals {
    float2 viewport; // physical pixels
    float scale;     // physical px per logical px
    uint first_quad; // base quad index for this pass (avoids D3D12 vs Vulkan SV_InstanceID divergence)
    float2 origin;   // physical px from the surface's corner to the scene's (window shadow margin)
    float2 _pad2;
};

struct Quad {
    float4 bounds;       // logical x, y, w, h
    float4 radii;        // tl, tr, br, bl
    float4 background;   // straight rgba
    float4 border_color; // straight rgba
    float4 clip;         // logical x, y, w, h
    float4 params;       // border width (sided: top), opacity, kind (0..10), glyph scale / border line
    float4 extra;        // transform index, glass index, liquid start, liquid count (or sided right/bottom/left)
    float4 clip_radii;   // rounded clip corners (tl, tr, br, bl; logical px), 0 = square
};

struct Transform {
    float4 linear_part;
    float4 translation;  // xy; z = window px per local px (anti-aliasing width)
    float4 screen_clip;
};

struct Glass {
    float4 lens;    // blur, lens depth, lens width (logical px), chroma split
    float4 look;    // saturation, minimum contrast, backdrop layer (-1: none), magnification
    float4 text;    // colour of text on it (straight rgba)
    float4 rim;     // rim light colour (straight rgb, strength)
    float4 surface; // haze, texture strength (logical px), texture scale (logical px), grain
};

struct Liquid {
    float4 rect;   // x, y, w, h
    float4 fill;   // straight rgba
    float4 params; // corner radius, opacity, unused, unused
};

struct VsOut {
    float4 position : SV_Position;
    float2 pixel : TEXCOORD0;
    nointerpolation uint instance : TEXCOORD1;
    float2 local : TEXCOORD2;
    nointerpolation float4 plain_area : TEXCOORD3;  // where every pixel is plain_color (left, top, right, bottom)
    nointerpolation float4 plain_color : TEXCOORD4; // premultiplied
};

#ifdef __spirv__
#define VK_BIND(b, s) [[vk::binding(b, s)]]
#define VK_COMBINED(b, s) [[vk::combinedImageSampler]][[vk::binding(b, s)]]
#else
#define VK_BIND(b, s)
#define VK_COMBINED(b, s)
#endif

#ifdef VERTEX

VK_BIND(0, 1)
cbuffer GlobalsBuf : register(b0, space1) {
    Globals globals;
};

VK_BIND(0, 0)
StructuredBuffer<Quad> quads : register(t0, space0);

VK_BIND(1, 0)
StructuredBuffer<Transform> transforms : register(t1, space0);

// Where a box is only its fill: half a pixel or more inside its edges, border and clip, and clear of rounded corners
// by whole columns (a wide box) or whole rows (a tall one). Most of a window's pixels are in one, and the fragment
// shader has nothing to work out for them. Empty, right before left, where there is no such part.
float4 plain_area_of(float4 bounds, float4 radii, float4 border, float4 clip, float4 clip_radii, float s) {
    float2 along = (bounds.z > bounds.w) ? float2(1.0, 0.0) : float2(0.0, 1.0);
    float corner = max(max(radii.x, radii.y), max(radii.z, radii.w));
    float2 corners = min(corner, min(bounds.z, bounds.w) * 0.5) * along;
    float2 start = max(max(border.wx, corners), float2(0.0, 0.0)) * s + 0.5;
    float2 end = max(max(border.yz, corners), float2(0.0, 0.0)) * s + 0.5;

    float clip_corner = max(max(clip_radii.x, clip_radii.y), max(clip_radii.z, clip_radii.w));
    float2 clip_start = float2(0.0, 0.0);
    float2 clip_end = float2(0.01, 0.01); // the clip's far edge is outside it
    if (clip_corner > 0.0) {
        clip_start = min(clip_corner, min(clip.z, clip.w) * 0.5) * along * s + 0.5;
        clip_end = clip_start;
    }

    return float4(
        max(bounds.xy * s + start, clip.xy * s + clip_start),
        min((bounds.xy + bounds.zw) * s - end, (clip.xy + clip.zw) * s - clip_end));
}

VsOut vs_main(uint vi : SV_VertexID, uint ii : SV_InstanceID) {
    uint qi = globals.first_quad + ii;
    Quad q = quads[qi];
    float s = globals.scale;
    float2 corner = float2(float(vi & 1u), float(vi >> 1u));
    bool glyph = q.params.z > 0.5 && q.params.z < 2.5 && q.params.w == 0.0;
    float fringe = glyph ? 0.0 : 1.0;
    if (q.params.z > 3.5 && q.params.z < 4.5) {
        fringe = ceil(3.0 * q.params.x * s) + 1.0;
    }

    uint ti = uint(q.extra.x);
    VsOut output;
    float2 pixel;
    if (ti == 0u) {
        float2 p0 = (glyph ? round(q.bounds.xy * s) : q.bounds.xy * s) - float2(fringe, fringe);
        float2 p1 = p0 + (glyph ? round(q.bounds.zw * s) : q.bounds.zw * s) + float2(2.0 * fringe, 2.0 * fringe);
        float2 c0 = floor(q.clip.xy * s);
        float2 c1 = ceil((q.clip.xy + q.clip.zw) * s);
        p0 = max(p0, c0);
        p1 = max(p0, min(p1, c1));
        pixel = lerp(p0, p1, corner);
        output.local = pixel;
    } else {
        Transform t = transforms[ti];
        float2 stretch = max(float2(length(t.linear_part.xy), length(t.linear_part.zw)), float2(1e-4, 1e-4));
        float2 reach = float2(0.0, 0.0);
        if (q.params.z > 3.5 && q.params.z < 4.5) {
            float r = ceil(3.0 * q.params.x * s);
            reach = float2(r, r);
        }

        float2 f = reach + float2(1.0, 1.0) / stretch;
        float2 local = q.bounds.xy * s - f + corner * (q.bounds.zw * s + 2.0 * f);
        float2 l = local / s;
        pixel = (l.x * t.linear_part.xy + l.y * t.linear_part.zw + t.translation.xy) * s;
        output.local = local;
    }

    float2 ndc = (pixel + globals.origin) / globals.viewport * 2.0 - 1.0;
    output.position = float4(ndc.x, -ndc.y, 0.0, 1.0);
    output.pixel = pixel;
    output.instance = qi;
    output.plain_area = float4(1.0, 1.0, 0.0, 0.0);
    output.plain_color = float4(0.0, 0.0, 0.0, 0.0);
    if (ti == 0u && q.params.z < 0.5) {
        float4 border = (q.params.w > 0.5) ? float4(q.params.x, q.extra.yzw) : q.params.xxxx;
        output.plain_area = plain_area_of(q.bounds, q.radii, border, q.clip, q.clip_radii, s);
        output.plain_color = float4(q.background.rgb * q.background.a, q.background.a) * q.params.y;
    } else if (ti == 0u && q.params.z > 3.5 && q.params.z < 4.5) {
        // A shadow draws nothing under its box.
        float spread = q.border_color.z;
        float4 box = float4(q.bounds.xy + spread - q.border_color.xy, max(q.bounds.zw - 2.0 * spread, float2(0.0, 0.0)));
        float4 square = float4(0.0, 0.0, 0.0, 0.0);
        output.plain_area = plain_area_of(box, q.radii - spread, square, q.clip, q.clip_radii, s);
    }

    return output;
}

#endif // VERTEX

#ifdef FRAGMENT

VK_BIND(0, 3)
cbuffer GlobalsBuf : register(b0, space3) {
    Globals globals;
};

VK_COMBINED(0, 2) Texture2D<float4> atlas : register(t0, space2);
VK_COMBINED(0, 2) SamplerState atlas_sampler : register(s0, space2);

VK_COMBINED(1, 2) Texture2D<float4> color_atlas : register(t1, space2);
VK_COMBINED(1, 2) SamplerState color_atlas_sampler : register(s1, space2);

VK_COMBINED(2, 2) Texture2D<float4> image_atlas : register(t2, space2);
VK_COMBINED(2, 2) SamplerState image_atlas_sampler : register(s2, space2);

VK_COMBINED(3, 2) Texture2DArray<float4> backdrop : register(t3, space2);
VK_COMBINED(3, 2) SamplerState backdrop_sampler : register(s3, space2);

VK_COMBINED(4, 2) Texture2D<float4> layer_tex : register(t4, space2);
VK_COMBINED(4, 2) SamplerState layer_sampler : register(s4, space2);

VK_BIND(5, 2) StructuredBuffer<Quad> quads : register(t5, space2);
VK_BIND(6, 2) StructuredBuffer<Transform> transforms : register(t6, space2);
VK_BIND(7, 2) StructuredBuffer<Glass> glasses : register(t7, space2);
VK_BIND(8, 2) StructuredBuffer<Liquid> liquids : register(t8, space2);

float rounded_box_sdf(float2 p, float2 half_size, float radius) {
    float2 d = abs(p) - half_size + float2(radius, radius);
    return length(max(d, float2(0.0, 0.0))) + min(max(d.x, d.y), 0.0) - radius;
}

float4 glyph_texel(Texture2D<float4> t, int2 base_coord, int2 size, int2 i) {
    if (any(i < int2(0, 0)) || any(i >= size)) {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    return t.Load(int3(base_coord + i, 0));
}

float4 glyph_bilinear(Texture2D<float4> t, int2 base_coord, int2 size, float2 uv) {
    float2 p = uv - float2(0.5, 0.5);
    int2 i = int2(floor(p));
    float2 f = p - floor(p);
    float4 top = lerp(glyph_texel(t, base_coord, size, i), glyph_texel(t, base_coord, size, i + int2(1, 0)), f.x);
    float4 bottom = lerp(glyph_texel(t, base_coord, size, i + int2(0, 1)), glyph_texel(t, base_coord, size, i + int2(1, 1)), f.x);
    return lerp(top, bottom, f.y);
}

float corner_radius(Quad q, float2 p, float2 half_size, float s) {
    float r = (p.x >= 0.0) ? q.radii.z : q.radii.w; // bottom: br / bl
    if (p.y < 0.0) {
        r = (p.x >= 0.0) ? q.radii.y : q.radii.x;   // top: tr / tl
    }

    return min(r * s, min(half_size.x, half_size.y));
}

// A compressed picture is a texture of its own, which hasn't been through the atlas: colour still to be multiplied by
// alpha is multiplied before it's smoothed, or a transparent texel's colour bleeds into the edge beside it.
float4 block_pixel(int2 p, bool straight) {
    float4 c = image_atlas.Load(int3(p, 0));
    return straight ? float4(c.rgb * c.a, c.a) : c;
}

float4 block_linear(float4 src, float2 uv, bool straight) {
    float2 lo = src.xy + float2(0.5, 0.5);
    float2 hi = max(lo, src.xy + src.zw - float2(0.5, 0.5));
    float2 p = clamp(uv, lo, hi) - float2(0.5, 0.5);
    int2 i = int2(floor(p));
    float2 f = p - floor(p);
    int2 j = min(i + int2(1, 1), int2(floor(hi - float2(0.5, 0.5))));
    float4 top = lerp(block_pixel(i, straight), block_pixel(int2(j.x, i.y), straight), f.x);
    float4 bottom = lerp(block_pixel(int2(i.x, j.y), straight), block_pixel(j, straight), f.x);
    return lerp(top, bottom, f.y);
}

// footprint is how many texels a device pixel covers. It has no smaller sizes, so past one and a half it's read in
// four places, or fine lines would come out as stripes.
float4 block_sample(float4 src, float2 uv, float2 footprint, bool straight) {
    if (max(footprint.x, footprint.y) < 1.6) {
        return block_linear(src, uv, straight);
    }

    float2 d = max(float2(0.0, 0.0), min(footprint * 0.25, (footprint - float2(1.0, 1.0)) * 0.5));
    float2 e = float2(d.x, -d.y);
    return 0.25 * (block_linear(src, uv + d, straight) + block_linear(src, uv - d, straight)
                   + block_linear(src, uv + e, straight) + block_linear(src, uv - e, straight));
}

float4 image_sample(float4 src, float2 uv) {
    float2 lo = src.xy + float2(0.5, 0.5);
    float2 hi = max(lo, src.xy + src.zw - float2(0.5, 0.5));
    float2 p = clamp(uv, lo, hi) - float2(0.5, 0.5);
    int2 i = int2(floor(p));
    float2 f = p - floor(p);
    int2 last = int2(floor(hi - float2(0.5, 0.5)));
    int2 j = min(i + int2(1, 1), last);
    float4 top = lerp(image_atlas.Load(int3(i, 0)), image_atlas.Load(int3(j.x, i.y, 0)), f.x);
    float4 bottom = lerp(image_atlas.Load(int3(i.x, j.y, 0)), image_atlas.Load(int3(j, 0)), f.x);
    return lerp(top, bottom, f.y);
}

// An image drawn larger than it is with its pixels shown, not smoothed: each is one colour to its edges, which blend
// over the one device pixel they cross. px is how many device pixels a texel covers.
float4 image_sample_sharp(float4 src, float2 uv, float2 px) {
    float2 lo = floor(src.xy + float2(0.001, 0.001)) + float2(0.5, 0.5);
    float2 hi = max(lo, ceil(src.xy + src.zw - float2(0.001, 0.001)) - float2(0.5, 0.5));
    float2 p = clamp(uv, lo, hi) - float2(0.5, 0.5);
    int2 i = int2(floor(p));
    float2 f = clamp((p - floor(p) - float2(0.5, 0.5)) * max(px, float2(1.0, 1.0)) + float2(0.5, 0.5), 0.0, 1.0);
    int2 j = min(i + int2(1, 1), int2(floor(hi - float2(0.5, 0.5))));
    float4 top = lerp(image_atlas.Load(int3(i, 0)), image_atlas.Load(int3(j.x, i.y, 0)), f.x);
    float4 bottom = lerp(image_atlas.Load(int3(i.x, j.y, 0)), image_atlas.Load(int3(j, 0)), f.x);
    return lerp(top, bottom, f.y);
}

float2 erf2(float2 x) {
    float2 s = sign(x);
    float2 a = abs(x);
    float2 r = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
    r = r * r;
    return s - s / (r * r);
}

float gaussian(float x, float sigma) {
    return exp(-(x * x) / (2.0 * sigma * sigma)) / (2.50662827 * sigma);
}

float shadow_x(float x, float y, float sigma, float corner, float2 half_size) {
    float delta = min(half_size.y - corner - abs(y), 0.0);
    float curved = half_size.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    float2 integral = 0.5 + 0.5 * erf2((x + float2(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}

float box_shadow(float2 p, float2 half_size, float sigma, float corner) {
    float2 d = abs(p);
    float margin = corner + 3.0 * sigma;
    if (d.x + margin < half_size.x || d.y + margin < half_size.y) {
        float inv = 0.70710678 / sigma;
        float2 ix = 0.5 + 0.5 * erf2((p.x + float2(-half_size.x, half_size.x)) * inv);
        float2 iy = 0.5 + 0.5 * erf2((p.y + float2(-half_size.y, half_size.y)) * inv);
        return (ix.y - ix.x) * (iy.y - iy.x);
    }

    float low = p.y - half_size.y;
    float high = p.y + half_size.y;
    float start = clamp(-3.0 * sigma, low, high);
    float end_y = clamp(3.0 * sigma, low, high);
    float step = (end_y - start) / 6.0;
    float y = start + step * 0.5;
    float value = 0.0;
    for (int i = 0; i < 6; i++) {
        value += shadow_x(p.x, p.y - y, sigma, corner, half_size) * gaussian(y, sigma) * step;
        y += step;
    }

    return value;
}

float dither(float2 pixel) {
    return (frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715)))) - 0.5) / 255.0;
}

float3 to_linear(float3 c) {
    float3 lo = c / 12.92;
    float3 hi = pow(max((c + float3(0.055, 0.055, 0.055)) / 1.055, float3(0.0, 0.0, 0.0)), float3(2.4, 2.4, 2.4));
    return select(c > float3(0.04045, 0.04045, 0.04045), hi, lo);
}

float3 to_srgb(float3 c) {
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, float3(0.0, 0.0, 0.0)), float3(1.0 / 2.4, 1.0 / 2.4, 1.0 / 2.4)) - float3(0.055, 0.055, 0.055);
    return select(c > float3(0.0031308, 0.0031308, 0.0031308), hi, lo);
}

float luminance(float3 lin) {
    return dot(lin, float3(0.2126, 0.7152, 0.0722));
}

// A glyph's coverage made into its alpha. FreeType's coverage is the share of a pixel the outline covers, and a
// stem about a pixel wide lands across two pixels half covered each, which drawn as is reads grey and soft at body
// sizes. Partly covered pixels are strengthened (contrast: a(k+1)/(ak+1), which keeps 0 and 1), and more for light
// text (gamma, by the text's luminance), which blending in the swapchain's sRGB-encoded values thins where it
// thickens dark text; dark text is never thinned. Chosen by eye from Inter at 12 to 16 px, light and dark.
static const float TextContrast = 0.5;
static const float TextGamma = 1.6;

float text_coverage(float a, float3 color) {
    a = a * (TextContrast + 1.0) / (a * TextContrast + 1.0);
    float light = luminance(to_linear(color));
    return pow(a, 1.0 / lerp(1.0, TextGamma, light));
}

// A glyph's alpha between atlas texels, for text drawn off whole pixels (moving, or transformed): each texel's
// coverage is corrected before they are blended, so the ink moves with the text by exactly its offset.
float glyph_coverage_bilinear(int2 base_coord, int2 size, float2 uv, float3 color) {
    float2 p = uv - float2(0.5, 0.5);
    int2 i = int2(floor(p));
    float2 f = p - floor(p);
    float a00 = text_coverage(glyph_texel(atlas, base_coord, size, i).r, color);
    float a10 = text_coverage(glyph_texel(atlas, base_coord, size, i + int2(1, 0)).r, color);
    float a01 = text_coverage(glyph_texel(atlas, base_coord, size, i + int2(0, 1)).r, color);
    float a11 = text_coverage(glyph_texel(atlas, base_coord, size, i + int2(1, 1)).r, color);
    return lerp(lerp(a00, a10, f.x), lerp(a01, a11, f.x), f.y);
}

float4 sample_backdrop(float2 window_px, int layer_idx) {
    uint bw, bh, bl;
    backdrop.GetDimensions(bw, bh, bl);
    float2 size = float2(bw, bh);
    float2 last = (ceil(globals.viewport * 0.5) - 0.5) / size;
    float2 uv = min((window_px + globals.origin) / (2.0 * size), last);
    return backdrop.SampleLevel(backdrop_sampler, float3(uv, float(layer_idx)), 0.0);
}

float bump_hash(float2 p) {
    float2 q = frac(p * float2(123.34, 456.21));
    q += dot(q, q + 45.32);
    return frac(q.x * q.y);
}

float bump_noise(float2 p) {
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(
        lerp(bump_hash(i), bump_hash(i + float2(1.0, 0.0)), u.x),
        lerp(bump_hash(i + float2(0.0, 1.0)), bump_hash(i + float2(1.0, 1.0)), u.x),
        u.y);
}

float bump_height(float2 p) {
    return bump_noise(p) * 0.65 + bump_noise(p * 2.3 + float2(17.0, 9.0)) * 0.35;
}

float4 glass_body(
    Glass g, float4 tint, float2 pixel, float dist, float2 n, float2 from_centre, float s, uint ti) {
    float inside = max(-dist, 0.0);
    float x = clamp(1.0 - inside / max(g.lens.z * s, 1.0), 0.0, 1.0);
    float bend = g.lens.y * s * (1.0 - sqrt(max(1.0 - x * x, 0.0)));
    float slope = x / sqrt(max(1.0 - x * x, 0.04));
    float3 normal3 = normalize(float3(n * slope, 1.0));
    float2 off = n * bend - from_centre * g.look.w;
    if (ti != 0u) {
        Transform t = transforms[ti];
        off = off.x * t.linear_part.xy + off.y * t.linear_part.zw;
    }

    float facet = 0.0;
    if (g.surface.y > 0.0) {
        float2 bp = pixel / max(g.surface.z * s, 2.0);
        float e = 0.3;
        float2 slope2 = float2(
            bump_height(bp + float2(e, 0.0)) - bump_height(bp - float2(e, 0.0)),
            bump_height(bp + float2(0.0, e)) - bump_height(bp - float2(0.0, e))) / (2.0 * e);
        off += slope2 * g.surface.y * s;
        float3 bump_normal = normalize(float3(-slope2 * 1.2, 1.0));
        facet = pow(max(dot(bump_normal, normalize(float3(-0.45, -0.45, 0.77))), 0.0), 16.0);
    }

    float4 b;
    int layer_idx = int(g.look.z);
    if (layer_idx < 0) {
        b = float4(0.0, 0.0, 0.0, 0.0);
    } else if (g.lens.w > 0.0 && bend > 0.01) {
        float2 split = off * g.lens.w;
        float4 red = sample_backdrop(pixel + off + split, layer_idx);
        float4 green = sample_backdrop(pixel + off, layer_idx);
        float4 blue = sample_backdrop(pixel + off - split, layer_idx);
        b = float4(red.r, green.g, blue.b, green.a);
    } else {
        b = sample_backdrop(pixel + off, layer_idx);
    }

    float lum = dot(b.rgb, float3(0.2126, 0.7152, 0.0722));
    b = float4(clamp(lerp(float3(lum, lum, lum), b.rgb, g.look.x), float3(0.0, 0.0, 0.0), float3(b.a, b.a, b.a)), b.a);
    b = float4(lerp(b.rgb, g.rim.rgb * b.a, g.surface.x), b.a);
    float4 color = tint + b * (1.0 - tint.a);
    if (layer_idx < 0) {
        color = float4(tint.rgb / max(tint.a, 1e-4), 1.0);
    }

    if (g.surface.y > 0.0) {
        color = float4(lerp(color.rgb, g.rim.rgb * color.a, clamp(facet * 0.45 * g.rim.a, 0.0, 1.0)), color.a);
    }

    if (g.surface.w > 0.0) {
        float grain = (bump_hash(pixel + float2(7.0, 3.0)) - 0.5) * g.surface.w;
        color = float4(clamp(color.rgb + float3(grain, grain, grain) * color.a, float3(0.0, 0.0, 0.0), float3(color.a, color.a, color.a)), color.a);
    }

    float facing = dot(n, float2(-0.70710678, -0.70710678));
    float corner = pow(abs(facing), 6.0);
    float3 half_v = float3(-0.343, -0.343, 0.874);
    float spec = pow(max(dot(normal3, half_v), 0.0), 24.0);
    float back = pow(max(dot(normal3 * float3(-1.0, -1.0, 1.0), half_v), 0.0), 24.0) * 0.5;
    float sheen = g.rim.a * (0.9 * (spec + back) * corner * x + 0.22 * x * x * x);
    color = float4(lerp(color.rgb, g.rim.rgb * color.a, clamp(sheen, 0.0, 1.0)), color.a);

    float keep = (g.lens.y > 0.0) ? smoothstep(2.0 * s, 10.0 * s, inside) : 1.0;
    if (g.look.y > 0.0 && g.text.a > 0.0 && color.a > 0.0 && keep > 0.0) {
        float4 before = color;
        float tl = luminance(to_linear(g.text.rgb));
        float3 lin = to_linear(color.rgb / color.a);
        float l = luminance(lin);
        float k = g.look.y * 1.02;
        if ((tl + 0.05) / 0.05 >= 1.05 / (tl + 0.05)) {
            float lmax = max((tl + 0.05) / k - 0.05, 0.0);
            if (l > lmax) {
                lin = lin * (lmax / l);
            }
        } else {
            float lmin = min((tl + 0.05) * k - 0.05, 1.0);
            if (l < lmin) {
                lin = float3(1.0, 1.0, 1.0) - (float3(1.0, 1.0, 1.0) - lin) * ((1.0 - lmin) / max(1.0 - l, 1e-4));
            }
        }

        color = lerp(before, float4(to_srgb(clamp(lin, float3(0.0, 0.0, 0.0), float3(1.0, 1.0, 1.0))) * color.a, color.a), keep);
    }

    float rim_t = clamp(1.0 - inside / (1.25 * s), 0.0, 1.0);
    float rim = g.rim.a * rim_t * rim_t * (0.3 + 0.7 * corner);
    return float4(lerp(color.rgb, g.rim.rgb * color.a, clamp(rim, 0.0, 1.0)), color.a);
}

float4 shade_glass(Quad q, float2 pixel, float2 at, float aa, float s, uint ti) {
    float2 half_size = q.bounds.zw * s * 0.5;
    float2 p = at - (q.bounds.xy * s + half_size);
    float r = corner_radius(q, p, half_size, s);
    float dist = rounded_box_sdf(p, half_size, r);
    float coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    Glass g = glasses[uint(q.extra.y)];
    float e = 0.5;
    float2 grad = float2(
        rounded_box_sdf(p + float2(e, 0.0), half_size, r) - rounded_box_sdf(p - float2(e, 0.0), half_size, r),
        rounded_box_sdf(p + float2(0.0, e), half_size, r) - rounded_box_sdf(p - float2(0.0, e), half_size, r));
    float2 n = grad / max(length(grad), 1e-6);
    float4 tint = float4(q.background.rgb * q.background.a, q.background.a);
    float4 color = glass_body(g, tint, pixel, dist, n, p, s, ti);

    float border_width = q.params.x * s;
    if (border_width > 0.0) {
        float inner = rounded_box_sdf(p, half_size - float2(border_width, border_width), max(r - border_width, 0.0));
        float border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        float4 border = float4(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    float d = dither(pixel);
    color = float4(clamp(color.rgb + float3(d, d, d) * color.a, float3(0.0, 0.0, 0.0), float3(color.a, color.a, color.a)), color.a);
    return color * (coverage * q.params.y);
}

float smin(float a, float b, float k) {
    if (k <= 0.0) {
        return min(a, b);
    }

    float h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * k * 0.25;
}

float liquid_shape_sdf(Liquid l, float2 at, float s) {
    float2 half_size = l.rect.zw * s * 0.5;
    float r = min(l.params.x * s, min(half_size.x, half_size.y));
    return rounded_box_sdf(at - (l.rect.xy * s + half_size), half_size, r);
}

float liquid_sdf(Quad q, float2 at, float s) {
    uint start = uint(q.extra.z);
    uint count = uint(q.extra.w);
    float k = q.radii.x * s;
    float d = liquid_shape_sdf(liquids[start], at, s);
    for (uint i = 1u; i < count; i++) {
        d = smin(d, liquid_shape_sdf(liquids[start + i], at, s), k);
    }

    return d;
}

float4 shade_liquid(Quad q, float2 pixel, float2 at, float aa, float s, uint ti) {
    uint start = uint(q.extra.z);
    uint count = uint(q.extra.w);
    float k = q.radii.x * s;
    float d = 1e9;
    float dmin = 1e9;
    for (uint i = 0u; i < count; i++) {
        float di = liquid_shape_sdf(liquids[start + i], at, s);
        d = (i == 0u) ? di : smin(d, di, k);
        dmin = min(dmin, di);
    }

    float coverage = clamp(0.5 - d * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    float falloff = max(k * 0.3, s);
    float4 fill = float4(0.0, 0.0, 0.0, 0.0);
    float total = 0.0;
    for (uint i = 0u; i < count; i++) {
        Liquid l = liquids[start + i];
        float w = exp2(-(liquid_shape_sdf(l, at, s) - dmin) / falloff);
        float a = l.fill.a * l.params.y;
        fill += float4(l.fill.rgb * a, a) * w;
        total += w;
    }

    fill = fill / max(total, 1e-6);
    float4 color = fill;
    if (q.extra.y >= 0.0) {
        float e = 0.5;
        float2 grad = float2(
            liquid_sdf(q, at + float2(e, 0.0), s) - liquid_sdf(q, at - float2(e, 0.0), s),
            liquid_sdf(q, at + float2(0.0, e), s) - liquid_sdf(q, at - float2(0.0, e), s));
        float2 n = grad / max(length(grad), 1e-6);
        color = glass_body(glasses[uint(q.extra.y)], fill, pixel, d, n, float2(0.0, 0.0), s, ti);
    }

    float dth = dither(pixel);
    color = float4(clamp(color.rgb + float3(dth, dth, dth) * color.a, float3(0.0, 0.0, 0.0), float3(color.a, color.a, color.a)), color.a);
    return color * (coverage * q.params.y);
}

float4 shade_plot(Quad q, float2 at, float aa, float s) {
    float2 a = q.radii.xy * s;
    float2 b = q.radii.zw * s;
    float2 ab = b - a;
    float h = clamp(dot(at - a, ab) / max(dot(ab, ab), 1e-6), 0.0, 1.0);
    float d = length(at - a - ab * h) - q.params.x * s * 0.5;
    float line_cov = clamp(0.5 - d * aa, 0.0, 1.0) * q.background.a;
    float area = 0.0;
    float column = floor(at.x);
    if (q.border_color.a > 0.0 && column >= ceil(a.x - 0.5) && column < ceil(b.x - 0.5)) {
        float y = lerp(a.y, b.y, (at.x - a.x) / max(ab.x, 1e-6));
        float base_y = q.extra.y * s;
        float under = clamp((at.y - y) * aa + 0.5, 0.0, 1.0) * clamp((base_y - at.y) * aa + 0.5, 0.0, 1.0);
        float fade = clamp((base_y - at.y) / max(base_y - q.params.w * s, 1e-4), 0.0, 1.0);
        area = under * fade * q.border_color.a;
    }

    float4 c = float4(q.background.rgb * line_cov, line_cov) + float4(q.border_color.rgb * area, area) * (1.0 - line_cov);
    if (c.a <= 0.0) {
        discard;
    }

    return c * q.params.y;
}

float4 shade_arc(Quad q, float2 at, float aa, float s, float2 pixel) {
    const float tau = 6.28318531;
    float2 half_size = q.bounds.zw * s * 0.5;
    float2 p = at - (q.bounds.xy * s + half_size);
    float width = min(q.params.x * s, min(half_size.x, half_size.y));
    float radius = min(half_size.x, half_size.y) - width * 0.5;
    float sweep = q.radii.y;
    float angle = atan2(p.x, -p.y) - q.radii.x;
    angle = angle - floor(angle / tau) * tau;
    float dist;
    float t;
    if (q.radii.z > 0.5) {
        // A slice, cut square at both ends. Its end reaches half a pixel on, so the next one's soft edge covers it and
        // no line shows between them. One as thick as the ring is wide has no hole: a pie's.
        float from_centre = length(p);
        float hole = radius - width * 0.5;
        dist = from_centre - radius - width * 0.5;
        if (hole > 0.01) {
            dist = max(dist, hole - from_centre);
        }

        if (sweep < tau) {
            float last = q.radii.x + sweep;
            float before = -dot(p, float2(cos(q.radii.x), sin(q.radii.x)));
            float after = dot(p, float2(cos(last), sin(last))) - 0.5 / aa;
            dist = max(dist, (sweep > tau * 0.5) ? min(before, after) : max(before, after));
        }

        t = angle / max(sweep, 1e-4);
    } else if (sweep >= tau || angle <= sweep) {
        dist = abs(length(p) - radius) - width * 0.5;
        t = angle / max(sweep, 1e-4);
    } else {
        float2 start_pt = float2(sin(q.radii.x), -cos(q.radii.x)) * radius;
        float2 end_pt = float2(sin(q.radii.x + sweep), -cos(q.radii.x + sweep)) * radius;
        float to_start = length(p - start_pt);
        float to_end = length(p - end_pt);
        dist = min(to_start, to_end) - width * 0.5;
        t = (to_end < to_start) ? 1.0 : 0.0;
    }

    float coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    float4 a = float4(q.background.rgb * q.background.a, q.background.a);
    float4 b = float4(q.border_color.rgb * q.border_color.a, q.border_color.a);
    float4 c = lerp(a, b, clamp(t, 0.0, 1.0));
    float dth = dither(pixel);
    c = float4(clamp(c.rgb + float3(dth, dth, dth) * c.a, float3(0.0, 0.0, 0.0), float3(c.a, c.a, c.a)), c.a);
    return c * (coverage * q.params.y);
}

// How many dashes or dots fit, as a whole number. GPUs divide to slightly different results, so a count on the half
// could round up on one and down on another: a hair more takes it up on all of them.
float dash_count(float fitted) {
    return max(1.0, round(fitted + 0.001));
}

// How far along a dashed or dotted border round a box with even round corners a point is, and how much of its pattern
// covers it: the pattern follows the line down the middle of the border, round each corner as along each side. Each
// side runs from the middle of one corner to the middle of the next, its dashes fitted to its length with half a dash
// at each end, so every corner has a dash or a dot centred on it, as on a square box's.
float round_pattern(float2 p, float2 half_size, float r, float width, float line_kind) {
    float rc = max(r - width * 0.5, 0.0);
    float2 straight = max(half_size - float2(r, r), float2(0.0, 0.0));
    float2 centre = sign(p) * straight;
    float2 v = p - centre;
    bool in_corner = abs(p.x) > straight.x && abs(p.y) > straight.y;
    float quarter = 1.5707963 * rc;
    // Which side's run the point is on (0 top, 1 right, 2 bottom, 3 left) and how far along it, from the middle of
    // the corner it starts at.
    int side;
    float along;
    if (in_corner) {
        float angle = atan2(abs(v.y), abs(v.x)); // 0 along the x axis, a quarter turn along the y axis
        bool upper = angle > 0.78539816;
        float into = upper ? (angle - 0.78539816) : (0.78539816 - angle); // from the corner's middle, radians
        bool starts_here;
        float run;
        if (upper) {
            side = (p.y < 0.0) ? 0 : 2;
            starts_here = (side == 0) ? (p.x < 0.0) : (p.x > 0.0);
            run = quarter + 2.0 * straight.x;
        } else {
            side = (p.x > 0.0) ? 1 : 3;
            starts_here = (side == 1) ? (p.y < 0.0) : (p.y > 0.0);
            run = quarter + 2.0 * straight.y;
        }

        along = starts_here ? into * rc : run - into * rc;
    } else if (half_size.y - abs(p.y) < half_size.x - abs(p.x)) {
        side = (p.y < 0.0) ? 0 : 2;
        float from = (side == 0) ? (p.x + straight.x) : (straight.x - p.x);
        along = quarter * 0.5 + clamp(from, 0.0, 2.0 * straight.x);
    } else {
        side = (p.x > 0.0) ? 1 : 3;
        float from = (side == 1) ? (p.y + straight.y) : (straight.y - p.y);
        along = quarter * 0.5 + clamp(from, 0.0, 2.0 * straight.y);
    }

    float span = quarter + 2.0 * ((side == 0 || side == 2) ? straight.x : straight.y);
    float dash = (line_kind < 2.5) ? (3.0 * width) : width;
    float n = dash_count(span / (2.0 * dash));
    float period = span / n;
    float f = frac(along / period) * period;
    float off_centre = min(f, period - f); // from the nearest dash's or dot's middle
    if (line_kind < 2.5) {
        return clamp(period * 0.25 - off_centre + 0.5, 0.0, 1.0);
    }

    float across = abs(rounded_box_sdf(p, half_size - float2(width, width) * 0.5, rc));
    float dist = length(float2(off_centre, across));
    return clamp(min(period * 0.5, width) * 0.5 - dist + 0.5, 0.0, 1.0);
}

float sided_border(Quad q, float2 p, float2 half_size, float r, float s, float aa) {
    float4 w = float4(q.params.x, q.extra.y, q.extra.z, q.extra.w) * s;
    float4 e = float4(
        w.x <= 0.0 ? -1.0 : w.x,
        w.y <= 0.0 ? -1.0 : w.y,
        w.z <= 0.0 ? -1.0 : w.z,
        w.w <= 0.0 ? -1.0 : w.w);
    float2 inner_half = max(half_size - float2((e.w + e.y) * 0.5, (e.x + e.z) * 0.5), float2(0.0, 0.0));
    float2 inner_centre = float2((e.w - e.y) * 0.5, (e.x - e.z) * 0.5);
    float inner_r = max(r - max(max(w.x, w.z), max(w.y, w.w)), 0.0);
    float inner = rounded_box_sdf(p - inner_centre, inner_half, inner_r);
    float t = clamp(0.5 + inner * aa, 0.0, 1.0);
    float line_kind = q.params.w;
    if (line_kind < 1.5 || t <= 0.0) {
        return t;
    }

    bool even_widths = all(w == w.xxxx);
    bool even_corners = all(q.radii == q.radii.xxxx);
    if (even_widths && even_corners && r > 0.0) {
        return t * round_pattern(p, half_size, r, w.x, line_kind);
    }

    float4 d = float4(p.y + half_size.y, half_size.x - p.x, half_size.y - p.y, p.x + half_size.x);
    float4 k = float4(
        w.x <= 0.0 ? 1e9 : d.x / max(w.x, 1e-4),
        w.y <= 0.0 ? 1e9 : d.y / max(w.y, 1e-4),
        w.z <= 0.0 ? 1e9 : d.z / max(w.z, 1e-4),
        w.w <= 0.0 ? 1e9 : d.w / max(w.w, 1e-4));
    int side = 0;
    float depth = k.x;
    if (k.y < depth) { side = 1; depth = k.y; }
    if (k.z < depth) { side = 2; depth = k.z; }
    if (k.w < depth) { side = 3; }

    float width = (side == 0) ? w.x : ((side == 1) ? w.y : ((side == 2) ? w.z : w.w));
    float d_side = (side == 0) ? d.x : ((side == 1) ? d.y : ((side == 2) ? d.z : d.w));
    bool horizontal = (side == 0 || side == 2);
    float along = horizontal ? (p.x + half_size.x) : (p.y + half_size.y);
    float span = horizontal ? (2.0 * half_size.x) : (2.0 * half_size.y);
    float dash = (line_kind < 2.5) ? (3.0 * width) : width;
    float n = dash_count((span / dash + 1.0) * 0.5);
    float period = 2.0 * span / (2.0 * n - 1.0);
    float f = frac(along / period) * period;
    float half_period = period * 0.5;
    if (line_kind < 2.5) {
        return t * clamp(min(f, half_period - f) + 0.5, 0.0, 1.0);
    }

    float across = d_side - width * 0.5;
    float dist = length(float2(f - half_period * 0.5, across));
    return t * clamp(min(half_period, width) * 0.5 - dist + 0.5, 0.0, 1.0);
}

float4 shade(VsOut input) {
    Quad q = quads[input.instance];
    float s = globals.scale;
    uint ti = uint(q.extra.x);
    float2 at = input.local;
    float aa = 1.0;

    float2 clip_min = q.clip.xy * s;
    float2 clip_max = clip_min + q.clip.zw * s;
    if (any(at < clip_min) || any(at >= clip_max)) {
        discard;
    }

    if (ti != 0u) {
        Transform t = transforms[ti];
        aa = t.translation.z;
        float2 screen_min = t.screen_clip.xy * s;
        float2 screen_max = screen_min + t.screen_clip.zw * s;
        if (any(input.pixel < screen_min) || any(input.pixel >= screen_max)) {
            discard;
        }
    }

    if (q.params.z > 9.5) {
        return shade_arc(q, at, aa, s, input.pixel);
    }

    if (q.params.z > 8.5) {
        return layer_tex.Load(int3(int2(input.position.xy), 0)) * q.params.y;
    }

    if (q.params.z > 7.5) {
        return shade_plot(q, at, aa, s);
    }

    if (q.params.z > 6.5) {
        return shade_liquid(q, input.pixel, at, aa, s, ti);
    }

    if (q.params.z > 5.5) {
        return shade_glass(q, input.pixel, at, aa, s, ti);
    }

    if (q.params.z > 3.5) {
        float2 half_size = q.bounds.zw * s * 0.5;
        float2 p = at - (q.bounds.xy * s + half_size);
        if (q.params.z > 4.5) {
            float coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
            if (coverage <= 0.0) {
                discard;
            }

            float t;
            if (q.params.w < -0.1 && q.params.x > 0.0) {
                float cell = -q.params.w * s;
                float2 from_dot = (frac((p + half_size) / cell) - float2(0.5, 0.5)) * cell;
                t = 0.5 + (length(from_dot) - q.params.x * s) * aa;
            } else if (q.params.w < -0.1) {
                float2 cell = floor((p + half_size) / (-q.params.w * s));
                t = (abs(fmod(cell.x + cell.y, 2.0)) > 0.5) ? 1.0 : 0.0;
            } else if (q.params.w > 2.5) {
                float2 dir = float2(sin(q.params.x), -cos(q.params.x));
                float from_start = dot(p, dir) + abs(half_size.x * dir.x) + abs(half_size.y * dir.y);
                float band = (q.params.w - 2.0) * s;
                t = (fmod(floor(from_start / band), 2.0) > 0.5) ? 1.0 : 0.0;
            } else if (q.params.w > 0.5) {
                float scale_rad = (q.params.w > 1.5) ? 1.0 : 1.41421356;
                t = length(p / max(half_size * scale_rad, float2(1e-4, 1e-4)));
            } else {
                float2 dir = float2(sin(q.params.x), -cos(q.params.x));
                float len = abs(2.0 * half_size.x * dir.x) + abs(2.0 * half_size.y * dir.y);
                t = dot(p, dir) / max(len, 1e-4) + 0.5;
            }

            t = clamp(t, 0.0, 1.0);
            float4 a = float4(q.background.rgb * q.background.a, q.background.a);
            float4 b = float4(q.border_color.rgb * q.border_color.a, q.border_color.a);
            float4 c = lerp(a, b, t);
            float dth = dither(input.pixel);
            c = float4(clamp(c.rgb + float3(dth, dth, dth) * c.a, float3(0.0, 0.0, 0.0), float3(c.a, c.a, c.a)), c.a);
            return c * (coverage * q.params.y);
        }

        float corner = corner_radius(q, p, half_size, s);
        float spread = q.border_color.z * s;
        float2 box_half = max(half_size - float2(spread, spread), float2(0.0, 0.0));
        float2 bp = p + q.border_color.xy * s;
        float box_corner = max(corner - spread, 0.0);
        float inside = clamp(
            0.5 - rounded_box_sdf(bp, box_half, min(box_corner, min(box_half.x, box_half.y))) * aa,
            0.0,
            1.0);
        if (inside >= 1.0) {
            discard;
        }

        float sigma = q.params.x * s;
        float a;
        if (sigma < 0.05) {
            a = clamp(0.5 - rounded_box_sdf(p, half_size, corner) * aa, 0.0, 1.0);
        } else {
            a = box_shadow(p, half_size, sigma, corner);
        }

        a = a * (1.0 - inside) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }

        return float4(q.background.rgb * a, a);
    }

    if (q.params.z > 2.5) {
        float2 half_size = q.bounds.zw * s * 0.5;
        float2 p = at - (q.bounds.xy * s + half_size);
        float coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
        if (coverage <= 0.0) {
            discard;
        }

        float2 t = (at - q.bounds.xy * s) / (q.bounds.zw * s);
        float2 uv = q.border_color.xy + t * q.border_color.zw;
        if (q.background.x != 1.0) {
            // A compressed picture, not the atlas: 0 where its colour is still to be multiplied by alpha, 2 where not.
            float2 footprint = q.border_color.zw / (q.bounds.zw * s);
            float4 src = q.border_color;
            if (q.params.w > 0.0) {
                // Pixelated, with the same one-device-pixel transition as image_sample_sharp.
                float2 texel = floor(uv - float2(0.5, 0.5));
                float2 px = max(float2(1.0, 1.0), q.params.w / footprint);
                float2 across = (uv - texel - float2(1.0, 1.0)) * px + float2(0.5, 0.5);
                uv = texel + float2(0.5, 0.5) + clamp(across, 0.0, 1.0);
                float2 origin = floor(src.xy + float2(0.001, 0.001));
                src = float4(origin, ceil(src.xy + src.zw - float2(0.001, 0.001)) - origin);
                footprint = float2(1.0, 1.0);
            }

            float4 sampled = block_sample(src, uv, footprint, q.background.x == 0.0);
            return sampled * (coverage * q.params.y * q.background.a);
        }

        float4 c;
        if (q.params.w > 0.0) {
            c = image_sample_sharp(q.border_color, uv, q.bounds.zw * s * q.params.w / q.border_color.zw);
        } else {
            c = image_sample(q.border_color, uv);
        }

        return c * (coverage * q.params.y * q.background.a);
    }

    if (q.params.z > 0.5 && (q.params.w != 0.0 || ti != 0u)) {
        float2 uv = (at - q.bounds.xy * s) * q.radii.zw / (q.bounds.zw * s);
        int2 base_coord = int2(q.radii.xy);
        int2 size = int2(q.radii.zw);
        if (q.params.z > 1.5) {
            float4 c = glyph_bilinear(color_atlas, base_coord, size, uv) * (q.background.a * q.params.y);
            if (c.a <= 0.0) {
                discard;
            }

            return c;
        }

        float a = glyph_coverage_bilinear(base_coord, size, uv, q.background.rgb) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }

        return float4(q.background.rgb * a, a);
    }

    if (q.params.z > 0.5) {
        int2 local_coord = clamp(
            int2(input.position.xy) - int2(round(globals.origin)) - int2(round(q.bounds.xy * s)),
            int2(0, 0),
            int2(q.radii.zw) - int2(1, 1));
        if (q.params.z > 1.5) {
            float4 c = color_atlas.Load(int3(int2(q.radii.xy) + local_coord, 0)) * (q.background.a * q.params.y);
            if (c.a <= 0.0) {
                discard;
            }

            return c;
        }

        float a = text_coverage(atlas.Load(int3(int2(q.radii.xy) + local_coord, 0)).r, q.background.rgb) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }

        return float4(q.background.rgb * a, a);
    }

    float2 half_size = q.bounds.zw * s * 0.5;
    float2 p = at - (q.bounds.xy * s + half_size);
    float r = corner_radius(q, p, half_size, s);
    float outer = rounded_box_sdf(p, half_size, r) * aa;
    float coverage = clamp(0.5 - outer, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    float4 color = float4(q.background.rgb * q.background.a, q.background.a);
    if (q.params.w > 0.5) {
        float border_t = sided_border(q, p, half_size, r, s, aa);
        float4 border = float4(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
        return color * (coverage * q.params.y);
    }

    float border_width = q.params.x * s;
    if (border_width > 0.0) {
        float inner = rounded_box_sdf(p, half_size - float2(border_width, border_width), max(r - border_width, 0.0));
        float border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        float4 border = float4(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    return color * (coverage * q.params.y);
}

float4 fs_main(VsOut input) : SV_Target0 {
    [branch]
    if (all(input.local >= input.plain_area.xy) && all(input.local <= input.plain_area.zw)) {
        return input.plain_color;
    }

    float4 color = shade(input);
    Quad q = quads[input.instance];
    if (all(q.clip_radii == float4(0.0, 0.0, 0.0, 0.0))) {
        return color;
    }

    float s = globals.scale;
    float aa = 1.0;
    uint ti = uint(q.extra.x);
    if (ti != 0u) {
        aa = transforms[ti].translation.z;
    }

    float2 half_size = q.clip.zw * s * 0.5;
    float2 p = input.local - (q.clip.xy * s + half_size);
    float r = (p.x >= 0.0) ? q.clip_radii.z : q.clip_radii.w;
    if (p.y < 0.0) {
        r = (p.x >= 0.0) ? q.clip_radii.y : q.clip_radii.x;
    }

    r = min(r * s, min(half_size.x, half_size.y));
    float coverage = clamp(0.5 - rounded_box_sdf(p, half_size, r) * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    return color * coverage;
}

#endif // FRAGMENT
