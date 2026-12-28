// Made by eng/gles-shaders.cs from the shaders' HLSL; don't edit.
// The WebGL 2 programs, the same GLSL ES 3.00 the desktop OpenGL ES renderer compiles.

export const GLES_QUAD_VERT = `#version 300 es
// Made by eng/gles-shaders.cs from quad.hlsl; run it again after a change there, rather than edit this.
// sha256 fee1b506f478c3cd2409099bf4a29044bd76e7a27c6dd8dddf4b3c9699a9b5eb
precision highp float;
precision highp int;
precision highp sampler2D;
precision highp sampler2DArray;

// Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
// down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
uniform vec2 gles_window;

ivec2 data_texel(uint index) {
    return ivec2(int(index % 1024u), int(index / 1024u));
}

float hlsl_fmod(float a, float b) {
    return a - b * trunc(a / b);
}

vec4 window_position(vec4 position) {
    return vec4(position.x, gles_window.x > 0.5 ? position.y : -position.y, position.zw);
}

// One instanced "uber quad": analytic rounded-rect SDF with per-corner radii, border and clip.
// Shading happens in physical pixels so anti-aliasing is exactly ~1 device pixel wide at any DPI.
// Output is premultiplied alpha.
// Compiled offline with -DVERTEX (vs_6_0) and -DFRAGMENT (ps_6_0) into DXIL, SPIR-V, and MSL.

struct Globals {
    vec2 viewport; // physical pixels
    float scale;     // physical px per logical px
    uint first_quad; // base quad index for this pass (avoids D3D12 vs Vulkan SV_InstanceID divergence)
    vec2 origin;   // physical px from the surface's corner to the scene's (window shadow margin)
    vec2 _pad2;
};

struct Quad {
    vec4 bounds;       // logical x, y, w, h
    vec4 radii;        // tl, tr, br, bl
    vec4 background;   // straight rgba
    vec4 border_color; // straight rgba
    vec4 clip;         // logical x, y, w, h
    vec4 params;       // border width (sided: top), opacity, kind (0..10), glyph scale / border line
    vec4 extra;        // transform index, glass index, liquid start, liquid count (or sided right/bottom/left)
    vec4 clip_radii;   // rounded clip corners (tl, tr, br, bl; logical px), 0 = square
};

struct Transform {
    vec4 linear_part;
    vec4 translation;  // xy; z = window px per local px (anti-aliasing width)
    vec4 screen_clip;
};

struct Glass {
    vec4 lens;    // blur, lens depth, lens width (logical px), chroma split
    vec4 look;    // saturation, minimum contrast, backdrop layer (-1: none), magnification
    vec4 text;    // colour of text on it (straight rgba)
    vec4 rim;     // rim light colour (straight rgb, strength)
    vec4 surface; // haze, texture strength (logical px), texture scale (logical px), grain
};

struct Liquid {
    vec4 rect;   // x, y, w, h
    vec4 fill;   // straight rgba
    vec4 params; // corner radius, opacity, unused, unused
};

struct VsOut {
    vec4 position;
    vec2 pixel;
    uint instance;
    vec2 local;
    vec4 plain_area;  // where every pixel is plain_color (left, top, right, bottom)
    vec4 plain_color; // premultiplied
};

uniform Globals globals;

#ifdef CUSHTY_DATA_BUFFERS
layout(std430, binding = 0) readonly buffer quads_buffer {
    Quad quads_items[];
};

Quad quads_at(uint index) {
    return quads_items[index];
}
#else
uniform highp sampler2D quads;

Quad quads_at(uint index) {
    Quad item;
    uint base = index * 8u;
    item.bounds = texelFetch(quads, data_texel(base + 0u), 0);
    item.radii = texelFetch(quads, data_texel(base + 1u), 0);
    item.background = texelFetch(quads, data_texel(base + 2u), 0);
    item.border_color = texelFetch(quads, data_texel(base + 3u), 0);
    item.clip = texelFetch(quads, data_texel(base + 4u), 0);
    item.params = texelFetch(quads, data_texel(base + 5u), 0);
    item.extra = texelFetch(quads, data_texel(base + 6u), 0);
    item.clip_radii = texelFetch(quads, data_texel(base + 7u), 0);
    return item;
}
#endif

#ifdef CUSHTY_DATA_BUFFERS
layout(std430, binding = 1) readonly buffer transforms_buffer {
    Transform transforms_items[];
};

Transform transforms_at(uint index) {
    return transforms_items[index];
}
#else
uniform highp sampler2D transforms;

Transform transforms_at(uint index) {
    Transform item;
    uint base = index * 3u;
    item.linear_part = texelFetch(transforms, data_texel(base + 0u), 0);
    item.translation = texelFetch(transforms, data_texel(base + 1u), 0);
    item.screen_clip = texelFetch(transforms, data_texel(base + 2u), 0);
    return item;
}
#endif

// Where a box is only its fill: half a pixel or more inside its edges, border and clip, and clear of rounded corners
// by whole columns (a wide box) or whole rows (a tall one). Most of a window's pixels are in one, and the fragment
// shader has nothing to work out for them. Empty, right before left, where there is no such part.
vec4 plain_area_of(vec4 bounds, vec4 radii, vec4 border, vec4 clip, vec4 clip_radii, float s) {
    vec2 along = (bounds.z > bounds.w) ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
    float corner = max(max(radii.x, radii.y), max(radii.z, radii.w));
    vec2 corners = min(corner, min(bounds.z, bounds.w) * 0.5) * along;
    vec2 start = max(max(border.wx, corners), vec2(0.0, 0.0)) * s + 0.5;
    vec2 end = max(max(border.yz, corners), vec2(0.0, 0.0)) * s + 0.5;

    float clip_corner = max(max(clip_radii.x, clip_radii.y), max(clip_radii.z, clip_radii.w));
    vec2 clip_start = vec2(0.0, 0.0);
    vec2 clip_end = vec2(0.01, 0.01); // the clip's far edge is outside it
    if (clip_corner > 0.0) {
        clip_start = min(clip_corner, min(clip.z, clip.w) * 0.5) * along * s + 0.5;
        clip_end = clip_start;
    }

    return vec4(
        max(bounds.xy * s + start, clip.xy * s + clip_start),
        min((bounds.xy + bounds.zw) * s - end, (clip.xy + clip.zw) * s - clip_end));
}

VsOut vs_main(uint vi, uint ii) {
    uint qi = globals.first_quad + ii;
    Quad q = quads_at(uint(qi));
    float s = globals.scale;
    vec2 corner = vec2(float(vi & 1u), float(vi >> 1u));
    bool glyph = q.params.z > 0.5 && q.params.z < 2.5 && q.params.w == 0.0;
    float fringe = glyph ? 0.0 : 1.0;
    if (q.params.z > 3.5 && q.params.z < 4.5) {
        fringe = ceil(3.0 * q.params.x * s) + 1.0;
    }

    uint ti = uint(q.extra.x);
    VsOut vs_out;
    vec2 pixel;
    if (ti == 0u) {
        vec2 p0 = (glyph ? round(q.bounds.xy * s) : q.bounds.xy * s) - vec2(fringe, fringe);
        vec2 p1 = p0 + (glyph ? round(q.bounds.zw * s) : q.bounds.zw * s) + vec2(2.0 * fringe, 2.0 * fringe);
        vec2 c0 = floor(q.clip.xy * s);
        vec2 c1 = ceil((q.clip.xy + q.clip.zw) * s);
        p0 = max(p0, c0);
        p1 = max(p0, min(p1, c1));
        pixel = mix(p0, p1, corner);
        vs_out.local = pixel;
    } else {
        Transform t = transforms_at(uint(ti));
        vec2 stretch = max(vec2(length(t.linear_part.xy), length(t.linear_part.zw)), vec2(1e-4, 1e-4));
        vec2 reach = vec2(0.0, 0.0);
        if (q.params.z > 3.5 && q.params.z < 4.5) {
            float r = ceil(3.0 * q.params.x * s);
            reach = vec2(r, r);
        }

        vec2 f = reach + vec2(1.0, 1.0) / stretch;
        vec2 local = q.bounds.xy * s - f + corner * (q.bounds.zw * s + 2.0 * f);
        vec2 l = local / s;
        pixel = (l.x * t.linear_part.xy + l.y * t.linear_part.zw + t.translation.xy) * s;
        vs_out.local = local;
    }

    vec2 ndc = (pixel + globals.origin) / globals.viewport * 2.0 - 1.0;
    vs_out.position = vec4(ndc.x, -ndc.y, 0.0, 1.0);
    vs_out.pixel = pixel;
    vs_out.instance = qi;
    vs_out.plain_area = vec4(1.0, 1.0, 0.0, 0.0);
    vs_out.plain_color = vec4(0.0, 0.0, 0.0, 0.0);
    if (ti == 0u && q.params.z < 0.5) {
        vec4 border = (q.params.w > 0.5) ? vec4(q.params.x, q.extra.yzw) : q.params.xxxx;
        vs_out.plain_area = plain_area_of(q.bounds, q.radii, border, q.clip, q.clip_radii, s);
        vs_out.plain_color = vec4(q.background.rgb * q.background.a, q.background.a) * q.params.y;
    } else if (ti == 0u && q.params.z > 3.5 && q.params.z < 4.5) {
        // A shadow draws nothing under its box.
        float spread = q.border_color.z;
        vec4 box = vec4(q.bounds.xy + spread - q.border_color.xy, max(q.bounds.zw - 2.0 * spread, vec2(0.0, 0.0)));
        vec4 square = vec4(0.0, 0.0, 0.0, 0.0);
        vs_out.plain_area = plain_area_of(box, q.radii - spread, square, q.clip, q.clip_radii, s);
    }

    return vs_out;
}

out vec2 v_pixel;
flat out uint v_instance;
out vec2 v_local;
flat out vec4 v_plain_area;
flat out vec4 v_plain_color;

void main() {
    VsOut result = vs_main(uint(gl_VertexID), uint(gl_InstanceID));
    gl_Position = window_position(result.position);
    v_pixel = result.pixel;
    v_instance = result.instance;
    v_local = result.local;
    v_plain_area = result.plain_area;
    v_plain_color = result.plain_color;
}
`;

export const GLES_QUAD_FRAG = `#version 300 es
// Made by eng/gles-shaders.cs from quad.hlsl; run it again after a change there, rather than edit this.
// sha256 fee1b506f478c3cd2409099bf4a29044bd76e7a27c6dd8dddf4b3c9699a9b5eb
precision highp float;
precision highp int;
precision highp sampler2D;
precision highp sampler2DArray;

// Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
// down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
uniform vec2 gles_window;

ivec2 data_texel(uint index) {
    return ivec2(int(index % 1024u), int(index / 1024u));
}

float hlsl_fmod(float a, float b) {
    return a - b * trunc(a / b);
}

vec4 frag_position() {
    float y = gles_window.x > 0.5 ? gles_window.y - gl_FragCoord.y : gl_FragCoord.y;
    return vec4(gl_FragCoord.x, y, gl_FragCoord.zw);
}

// One instanced "uber quad": analytic rounded-rect SDF with per-corner radii, border and clip.
// Shading happens in physical pixels so anti-aliasing is exactly ~1 device pixel wide at any DPI.
// Output is premultiplied alpha.
// Compiled offline with -DVERTEX (vs_6_0) and -DFRAGMENT (ps_6_0) into DXIL, SPIR-V, and MSL.

struct Globals {
    vec2 viewport; // physical pixels
    float scale;     // physical px per logical px
    uint first_quad; // base quad index for this pass (avoids D3D12 vs Vulkan SV_InstanceID divergence)
    vec2 origin;   // physical px from the surface's corner to the scene's (window shadow margin)
    vec2 _pad2;
};

struct Quad {
    vec4 bounds;       // logical x, y, w, h
    vec4 radii;        // tl, tr, br, bl
    vec4 background;   // straight rgba
    vec4 border_color; // straight rgba
    vec4 clip;         // logical x, y, w, h
    vec4 params;       // border width (sided: top), opacity, kind (0..10), glyph scale / border line
    vec4 extra;        // transform index, glass index, liquid start, liquid count (or sided right/bottom/left)
    vec4 clip_radii;   // rounded clip corners (tl, tr, br, bl; logical px), 0 = square
};

struct Transform {
    vec4 linear_part;
    vec4 translation;  // xy; z = window px per local px (anti-aliasing width)
    vec4 screen_clip;
};

struct Glass {
    vec4 lens;    // blur, lens depth, lens width (logical px), chroma split
    vec4 look;    // saturation, minimum contrast, backdrop layer (-1: none), magnification
    vec4 text;    // colour of text on it (straight rgba)
    vec4 rim;     // rim light colour (straight rgb, strength)
    vec4 surface; // haze, texture strength (logical px), texture scale (logical px), grain
};

struct Liquid {
    vec4 rect;   // x, y, w, h
    vec4 fill;   // straight rgba
    vec4 params; // corner radius, opacity, unused, unused
};

struct VsOut {
    vec4 position;
    vec2 pixel;
    uint instance;
    vec2 local;
    vec4 plain_area;  // where every pixel is plain_color (left, top, right, bottom)
    vec4 plain_color; // premultiplied
};

uniform Globals globals;

uniform highp sampler2D atlas;

uniform highp sampler2D color_atlas;

uniform highp sampler2D image_atlas;

uniform highp sampler2DArray backdrop;

uniform highp sampler2D layer_tex;

#ifdef CUSHTY_DATA_BUFFERS
layout(std430, binding = 0) readonly buffer quads_buffer {
    Quad quads_items[];
};

Quad quads_at(uint index) {
    return quads_items[index];
}
#else
uniform highp sampler2D quads;

Quad quads_at(uint index) {
    Quad item;
    uint base = index * 8u;
    item.bounds = texelFetch(quads, data_texel(base + 0u), 0);
    item.radii = texelFetch(quads, data_texel(base + 1u), 0);
    item.background = texelFetch(quads, data_texel(base + 2u), 0);
    item.border_color = texelFetch(quads, data_texel(base + 3u), 0);
    item.clip = texelFetch(quads, data_texel(base + 4u), 0);
    item.params = texelFetch(quads, data_texel(base + 5u), 0);
    item.extra = texelFetch(quads, data_texel(base + 6u), 0);
    item.clip_radii = texelFetch(quads, data_texel(base + 7u), 0);
    return item;
}
#endif
#ifdef CUSHTY_DATA_BUFFERS
layout(std430, binding = 1) readonly buffer transforms_buffer {
    Transform transforms_items[];
};

Transform transforms_at(uint index) {
    return transforms_items[index];
}
#else
uniform highp sampler2D transforms;

Transform transforms_at(uint index) {
    Transform item;
    uint base = index * 3u;
    item.linear_part = texelFetch(transforms, data_texel(base + 0u), 0);
    item.translation = texelFetch(transforms, data_texel(base + 1u), 0);
    item.screen_clip = texelFetch(transforms, data_texel(base + 2u), 0);
    return item;
}
#endif
#ifdef CUSHTY_DATA_BUFFERS
layout(std430, binding = 2) readonly buffer glasses_buffer {
    Glass glasses_items[];
};

Glass glasses_at(uint index) {
    return glasses_items[index];
}
#else
uniform highp sampler2D glasses;

Glass glasses_at(uint index) {
    Glass item;
    uint base = index * 5u;
    item.lens = texelFetch(glasses, data_texel(base + 0u), 0);
    item.look = texelFetch(glasses, data_texel(base + 1u), 0);
    item.text = texelFetch(glasses, data_texel(base + 2u), 0);
    item.rim = texelFetch(glasses, data_texel(base + 3u), 0);
    item.surface = texelFetch(glasses, data_texel(base + 4u), 0);
    return item;
}
#endif
#ifdef CUSHTY_DATA_BUFFERS
layout(std430, binding = 3) readonly buffer liquids_buffer {
    Liquid liquids_items[];
};

Liquid liquids_at(uint index) {
    return liquids_items[index];
}
#else
uniform highp sampler2D liquids;

Liquid liquids_at(uint index) {
    Liquid item;
    uint base = index * 3u;
    item.rect = texelFetch(liquids, data_texel(base + 0u), 0);
    item.fill = texelFetch(liquids, data_texel(base + 1u), 0);
    item.params = texelFetch(liquids, data_texel(base + 2u), 0);
    return item;
}
#endif

float rounded_box_sdf(vec2 p, vec2 half_size, float radius) {
    vec2 d = abs(p) - half_size + vec2(radius, radius);
    return length(max(d, vec2(0.0, 0.0))) + min(max(d.x, d.y), 0.0) - radius;
}

vec4 glyph_texel(highp sampler2D t, ivec2 base_coord, ivec2 size, ivec2 i) {
    if (any(lessThan(i, ivec2(0, 0))) || any(greaterThanEqual(i, size))) {
        return vec4(0.0, 0.0, 0.0, 0.0);
    }

    return texelFetch(t, base_coord + i, 0);
}

vec4 glyph_bilinear(highp sampler2D t, ivec2 base_coord, ivec2 size, vec2 uv) {
    vec2 p = uv - vec2(0.5, 0.5);
    ivec2 i = ivec2(floor(p));
    vec2 f = p - floor(p);
    vec4 top = mix(glyph_texel(t, base_coord, size, i), glyph_texel(t, base_coord, size, i + ivec2(1, 0)), f.x);
    vec4 bottom = mix(glyph_texel(t, base_coord, size, i + ivec2(0, 1)), glyph_texel(t, base_coord, size, i + ivec2(1, 1)), f.x);
    return mix(top, bottom, f.y);
}

float corner_radius(Quad q, vec2 p, vec2 half_size, float s) {
    float r = (p.x >= 0.0) ? q.radii.z : q.radii.w; // bottom: br / bl
    if (p.y < 0.0) {
        r = (p.x >= 0.0) ? q.radii.y : q.radii.x;   // top: tr / tl
    }

    return min(r * s, min(half_size.x, half_size.y));
}

// A compressed picture is a texture of its own, which hasn't been through the atlas: colour still to be multiplied by
// alpha is multiplied before it's smoothed, or a transparent texel's colour bleeds into the edge beside it.
vec4 block_pixel(ivec2 p, bool straight) {
    vec4 c = texelFetch(image_atlas, p, 0);
    return straight ? vec4(c.rgb * c.a, c.a) : c;
}

vec4 block_linear(vec4 src, vec2 uv, bool straight) {
    vec2 lo = src.xy + vec2(0.5, 0.5);
    vec2 hi = max(lo, src.xy + src.zw - vec2(0.5, 0.5));
    vec2 p = clamp(uv, lo, hi) - vec2(0.5, 0.5);
    ivec2 i = ivec2(floor(p));
    vec2 f = p - floor(p);
    ivec2 j = min(i + ivec2(1, 1), ivec2(floor(hi - vec2(0.5, 0.5))));
    vec4 top = mix(block_pixel(i, straight), block_pixel(ivec2(j.x, i.y), straight), f.x);
    vec4 bottom = mix(block_pixel(ivec2(i.x, j.y), straight), block_pixel(j, straight), f.x);
    return mix(top, bottom, f.y);
}

// footprint is how many texels a device pixel covers. It has no smaller sizes, so past one and a half it's read in
// four places, or fine lines would come out as stripes.
vec4 block_sample(vec4 src, vec2 uv, vec2 footprint, bool straight) {
    if (max(footprint.x, footprint.y) < 1.6) {
        return block_linear(src, uv, straight);
    }

    vec2 d = max(vec2(0.0, 0.0), min(footprint * 0.25, (footprint - vec2(1.0, 1.0)) * 0.5));
    vec2 e = vec2(d.x, -d.y);
    return 0.25 * (block_linear(src, uv + d, straight) + block_linear(src, uv - d, straight)
                   + block_linear(src, uv + e, straight) + block_linear(src, uv - e, straight));
}

vec4 image_sample(vec4 src, vec2 uv) {
    vec2 lo = src.xy + vec2(0.5, 0.5);
    vec2 hi = max(lo, src.xy + src.zw - vec2(0.5, 0.5));
    vec2 p = clamp(uv, lo, hi) - vec2(0.5, 0.5);
    ivec2 i = ivec2(floor(p));
    vec2 f = p - floor(p);
    ivec2 last = ivec2(floor(hi - vec2(0.5, 0.5)));
    ivec2 j = min(i + ivec2(1, 1), last);
    vec4 top = mix(texelFetch(image_atlas, i, 0), texelFetch(image_atlas, ivec2(j.x, i.y), 0), f.x);
    vec4 bottom = mix(texelFetch(image_atlas, ivec2(i.x, j.y), 0), texelFetch(image_atlas, j, 0), f.x);
    return mix(top, bottom, f.y);
}

// An image drawn larger than it is with its pixels shown, not smoothed: each is one colour to its edges, which blend
// over the one device pixel they cross. px is how many device pixels a texel covers.
vec4 image_sample_sharp(vec4 src, vec2 uv, vec2 px) {
    vec2 lo = floor(src.xy + vec2(0.001, 0.001)) + vec2(0.5, 0.5);
    vec2 hi = max(lo, ceil(src.xy + src.zw - vec2(0.001, 0.001)) - vec2(0.5, 0.5));
    vec2 p = clamp(uv, lo, hi) - vec2(0.5, 0.5);
    ivec2 i = ivec2(floor(p));
    vec2 f = clamp((p - floor(p) - vec2(0.5, 0.5)) * max(px, vec2(1.0, 1.0)) + vec2(0.5, 0.5), 0.0, 1.0);
    ivec2 j = min(i + ivec2(1, 1), ivec2(floor(hi - vec2(0.5, 0.5))));
    vec4 top = mix(texelFetch(image_atlas, i, 0), texelFetch(image_atlas, ivec2(j.x, i.y), 0), f.x);
    vec4 bottom = mix(texelFetch(image_atlas, ivec2(i.x, j.y), 0), texelFetch(image_atlas, j, 0), f.x);
    return mix(top, bottom, f.y);
}

vec2 erf2(vec2 x) {
    vec2 s = sign(x);
    vec2 a = abs(x);
    vec2 r = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
    r = r * r;
    return s - s / (r * r);
}

float gaussian(float x, float sigma) {
    return exp(-(x * x) / (2.0 * sigma * sigma)) / (2.50662827 * sigma);
}

float shadow_x(float x, float y, float sigma, float corner, vec2 half_size) {
    float delta = min(half_size.y - corner - abs(y), 0.0);
    float curved = half_size.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    vec2 integral = 0.5 + 0.5 * erf2((x + vec2(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}

float box_shadow(vec2 p, vec2 half_size, float sigma, float corner) {
    vec2 d = abs(p);
    float margin = corner + 3.0 * sigma;
    if (d.x + margin < half_size.x || d.y + margin < half_size.y) {
        float inv = 0.70710678 / sigma;
        vec2 ix = 0.5 + 0.5 * erf2((p.x + vec2(-half_size.x, half_size.x)) * inv);
        vec2 iy = 0.5 + 0.5 * erf2((p.y + vec2(-half_size.y, half_size.y)) * inv);
        return (ix.y - ix.x) * (iy.y - iy.x);
    }

    float low = p.y - half_size.y;
    float high = p.y + half_size.y;
    float start = clamp(-3.0 * sigma, low, high);
    float end_y = clamp(3.0 * sigma, low, high);
    float step_size = (end_y - start) / 6.0;
    float y = start + step_size * 0.5;
    float value = 0.0;
    for (int i = 0; i < 6; i++) {
        value += shadow_x(p.x, p.y - y, sigma, corner, half_size) * gaussian(y, sigma) * step_size;
        y += step_size;
    }

    return value;
}

float dither(vec2 pixel) {
    return (fract(52.9829189 * fract(dot(floor(pixel), vec2(0.06711056, 0.00583715)))) - 0.5) / 255.0;
}

vec3 to_linear(vec3 c) {
    vec3 lo = c / 12.92;
    vec3 hi = pow(max((c + vec3(0.055, 0.055, 0.055)) / 1.055, vec3(0.0, 0.0, 0.0)), vec3(2.4, 2.4, 2.4));
    return mix(lo, hi, greaterThan(c, vec3(0.04045, 0.04045, 0.04045)));
}

vec3 to_srgb(vec3 c) {
    vec3 lo = c * 12.92;
    vec3 hi = 1.055 * pow(max(c, vec3(0.0, 0.0, 0.0)), vec3(1.0 / 2.4, 1.0 / 2.4, 1.0 / 2.4)) - vec3(0.055, 0.055, 0.055);
    return mix(lo, hi, greaterThan(c, vec3(0.0031308, 0.0031308, 0.0031308)));
}

float luminance(vec3 lin) {
    return dot(lin, vec3(0.2126, 0.7152, 0.0722));
}

// A glyph's coverage made into its alpha. FreeType's coverage is the share of a pixel the outline covers, and a
// stem about a pixel wide lands across two pixels half covered each, which drawn as is reads grey and soft at body
// sizes. Partly covered pixels are strengthened (contrast: a(k+1)/(ak+1), which keeps 0 and 1), and more for light
// text (gamma, by the text's luminance), which blending in the swapchain's sRGB-encoded values thins where it
// thickens dark text; dark text is never thinned. Chosen by eye from Inter at 12 to 16 px, light and dark.
const float TextContrast = 0.5;
const float TextGamma = 1.6;

float text_coverage(float a, vec3 color) {
    a = a * (TextContrast + 1.0) / (a * TextContrast + 1.0);
    float light = luminance(to_linear(color));
    return pow(a, 1.0 / mix(1.0, TextGamma, light));
}

// A glyph's alpha between atlas texels, for text drawn off whole pixels (moving, or transformed): each texel's
// coverage is corrected before they are blended, so the ink moves with the text by exactly its offset.
float glyph_coverage_bilinear(ivec2 base_coord, ivec2 size, vec2 uv, vec3 color) {
    vec2 p = uv - vec2(0.5, 0.5);
    ivec2 i = ivec2(floor(p));
    vec2 f = p - floor(p);
    float a00 = text_coverage(glyph_texel(atlas, base_coord, size, i).r, color);
    float a10 = text_coverage(glyph_texel(atlas, base_coord, size, i + ivec2(1, 0)).r, color);
    float a01 = text_coverage(glyph_texel(atlas, base_coord, size, i + ivec2(0, 1)).r, color);
    float a11 = text_coverage(glyph_texel(atlas, base_coord, size, i + ivec2(1, 1)).r, color);
    return mix(mix(a00, a10, f.x), mix(a01, a11, f.x), f.y);
}

vec4 sample_backdrop(vec2 window_px, int layer_idx) {
    uint bw, bh, bl;
    ivec3 backdrop_size = textureSize(backdrop, 0); bw = uint(backdrop_size.x); bh = uint(backdrop_size.y); bl = uint(backdrop_size.z);
    vec2 size = vec2(bw, bh);
    vec2 last = (ceil(globals.viewport * 0.5) - 0.5) / size;
    vec2 uv = min((window_px + globals.origin) / (2.0 * size), last);
    return textureLod(backdrop, vec3(uv, float(layer_idx)), 0.0);
}

float bump_hash(vec2 p) {
    vec2 q = fract(p * vec2(123.34, 456.21));
    q += dot(q, q + 45.32);
    return fract(q.x * q.y);
}

float bump_noise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(bump_hash(i), bump_hash(i + vec2(1.0, 0.0)), u.x),
        mix(bump_hash(i + vec2(0.0, 1.0)), bump_hash(i + vec2(1.0, 1.0)), u.x),
        u.y);
}

float bump_height(vec2 p) {
    return bump_noise(p) * 0.65 + bump_noise(p * 2.3 + vec2(17.0, 9.0)) * 0.35;
}

vec4 glass_body(
    Glass g, vec4 tint, vec2 pixel, float dist, vec2 n, vec2 from_centre, float s, uint ti) {
    float inside = max(-dist, 0.0);
    float x = clamp(1.0 - inside / max(g.lens.z * s, 1.0), 0.0, 1.0);
    float bend = g.lens.y * s * (1.0 - sqrt(max(1.0 - x * x, 0.0)));
    float slope = x / sqrt(max(1.0 - x * x, 0.04));
    vec3 normal3 = normalize(vec3(n * slope, 1.0));
    vec2 off = n * bend - from_centre * g.look.w;
    if (ti != 0u) {
        Transform t = transforms_at(uint(ti));
        off = off.x * t.linear_part.xy + off.y * t.linear_part.zw;
    }

    float facet = 0.0;
    if (g.surface.y > 0.0) {
        vec2 bp = pixel / max(g.surface.z * s, 2.0);
        float e = 0.3;
        vec2 slope2 = vec2(
            bump_height(bp + vec2(e, 0.0)) - bump_height(bp - vec2(e, 0.0)),
            bump_height(bp + vec2(0.0, e)) - bump_height(bp - vec2(0.0, e))) / (2.0 * e);
        off += slope2 * g.surface.y * s;
        vec3 bump_normal = normalize(vec3(-slope2 * 1.2, 1.0));
        facet = pow(max(dot(bump_normal, normalize(vec3(-0.45, -0.45, 0.77))), 0.0), 16.0);
    }

    vec4 b;
    int layer_idx = int(g.look.z);
    if (layer_idx < 0) {
        b = vec4(0.0, 0.0, 0.0, 0.0);
    } else if (g.lens.w > 0.0 && bend > 0.01) {
        vec2 split = off * g.lens.w;
        vec4 red = sample_backdrop(pixel + off + split, layer_idx);
        vec4 green = sample_backdrop(pixel + off, layer_idx);
        vec4 blue = sample_backdrop(pixel + off - split, layer_idx);
        b = vec4(red.r, green.g, blue.b, green.a);
    } else {
        b = sample_backdrop(pixel + off, layer_idx);
    }

    float lum = dot(b.rgb, vec3(0.2126, 0.7152, 0.0722));
    b = vec4(clamp(mix(vec3(lum, lum, lum), b.rgb, g.look.x), vec3(0.0, 0.0, 0.0), vec3(b.a, b.a, b.a)), b.a);
    b = vec4(mix(b.rgb, g.rim.rgb * b.a, g.surface.x), b.a);
    vec4 color = tint + b * (1.0 - tint.a);
    if (layer_idx < 0) {
        color = vec4(tint.rgb / max(tint.a, 1e-4), 1.0);
    }

    if (g.surface.y > 0.0) {
        color = vec4(mix(color.rgb, g.rim.rgb * color.a, clamp(facet * 0.45 * g.rim.a, 0.0, 1.0)), color.a);
    }

    if (g.surface.w > 0.0) {
        float grain = (bump_hash(pixel + vec2(7.0, 3.0)) - 0.5) * g.surface.w;
        color = vec4(clamp(color.rgb + vec3(grain, grain, grain) * color.a, vec3(0.0, 0.0, 0.0), vec3(color.a, color.a, color.a)), color.a);
    }

    float facing = dot(n, vec2(-0.70710678, -0.70710678));
    float corner = pow(abs(facing), 6.0);
    vec3 half_v = vec3(-0.343, -0.343, 0.874);
    float spec = pow(max(dot(normal3, half_v), 0.0), 24.0);
    float back = pow(max(dot(normal3 * vec3(-1.0, -1.0, 1.0), half_v), 0.0), 24.0) * 0.5;
    float sheen = g.rim.a * (0.9 * (spec + back) * corner * x + 0.22 * x * x * x);
    color = vec4(mix(color.rgb, g.rim.rgb * color.a, clamp(sheen, 0.0, 1.0)), color.a);

    float keep = (g.lens.y > 0.0) ? smoothstep(2.0 * s, 10.0 * s, inside) : 1.0;
    if (g.look.y > 0.0 && g.text.a > 0.0 && color.a > 0.0 && keep > 0.0) {
        vec4 before = color;
        float tl = luminance(to_linear(g.text.rgb));
        vec3 lin = to_linear(color.rgb / color.a);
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
                lin = vec3(1.0, 1.0, 1.0) - (vec3(1.0, 1.0, 1.0) - lin) * ((1.0 - lmin) / max(1.0 - l, 1e-4));
            }
        }

        color = mix(before, vec4(to_srgb(clamp(lin, vec3(0.0, 0.0, 0.0), vec3(1.0, 1.0, 1.0))) * color.a, color.a), keep);
    }

    float rim_t = clamp(1.0 - inside / (1.25 * s), 0.0, 1.0);
    float rim = g.rim.a * rim_t * rim_t * (0.3 + 0.7 * corner);
    return vec4(mix(color.rgb, g.rim.rgb * color.a, clamp(rim, 0.0, 1.0)), color.a);
}

vec4 shade_glass(Quad q, vec2 pixel, vec2 at, float aa, float s, uint ti) {
    vec2 half_size = q.bounds.zw * s * 0.5;
    vec2 p = at - (q.bounds.xy * s + half_size);
    float r = corner_radius(q, p, half_size, s);
    float dist = rounded_box_sdf(p, half_size, r);
    float coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    Glass g = glasses_at(uint(uint(q.extra.y)));
    float e = 0.5;
    vec2 grad = vec2(
        rounded_box_sdf(p + vec2(e, 0.0), half_size, r) - rounded_box_sdf(p - vec2(e, 0.0), half_size, r),
        rounded_box_sdf(p + vec2(0.0, e), half_size, r) - rounded_box_sdf(p - vec2(0.0, e), half_size, r));
    vec2 n = grad / max(length(grad), 1e-6);
    vec4 tint = vec4(q.background.rgb * q.background.a, q.background.a);
    vec4 color = glass_body(g, tint, pixel, dist, n, p, s, ti);

    float border_width = q.params.x * s;
    if (border_width > 0.0) {
        float inner = rounded_box_sdf(p, half_size - vec2(border_width, border_width), max(r - border_width, 0.0));
        float border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        vec4 border = vec4(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    float d = dither(pixel);
    color = vec4(clamp(color.rgb + vec3(d, d, d) * color.a, vec3(0.0, 0.0, 0.0), vec3(color.a, color.a, color.a)), color.a);
    return color * (coverage * q.params.y);
}

float smin(float a, float b, float k) {
    if (k <= 0.0) {
        return min(a, b);
    }

    float h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * k * 0.25;
}

float liquid_shape_sdf(Liquid l, vec2 at, float s) {
    vec2 half_size = l.rect.zw * s * 0.5;
    float r = min(l.params.x * s, min(half_size.x, half_size.y));
    return rounded_box_sdf(at - (l.rect.xy * s + half_size), half_size, r);
}

float liquid_sdf(Quad q, vec2 at, float s) {
    uint start = uint(q.extra.z);
    uint count = uint(q.extra.w);
    float k = q.radii.x * s;
    float d = liquid_shape_sdf(liquids_at(uint(start)), at, s);
    for (uint i = 1u; i < count; i++) {
        d = smin(d, liquid_shape_sdf(liquids_at(uint(start + i)), at, s), k);
    }

    return d;
}

vec4 shade_liquid(Quad q, vec2 pixel, vec2 at, float aa, float s, uint ti) {
    uint start = uint(q.extra.z);
    uint count = uint(q.extra.w);
    float k = q.radii.x * s;
    float d = 1e9;
    float dmin = 1e9;
    for (uint i = 0u; i < count; i++) {
        float di = liquid_shape_sdf(liquids_at(uint(start + i)), at, s);
        d = (i == 0u) ? di : smin(d, di, k);
        dmin = min(dmin, di);
    }

    float coverage = clamp(0.5 - d * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    float falloff = max(k * 0.3, s);
    vec4 fill = vec4(0.0, 0.0, 0.0, 0.0);
    float total = 0.0;
    for (uint i = 0u; i < count; i++) {
        Liquid l = liquids_at(uint(start + i));
        float w = exp2(-(liquid_shape_sdf(l, at, s) - dmin) / falloff);
        float a = l.fill.a * l.params.y;
        fill += vec4(l.fill.rgb * a, a) * w;
        total += w;
    }

    fill = fill / max(total, 1e-6);
    vec4 color = fill;
    if (q.extra.y >= 0.0) {
        float e = 0.5;
        vec2 grad = vec2(
            liquid_sdf(q, at + vec2(e, 0.0), s) - liquid_sdf(q, at - vec2(e, 0.0), s),
            liquid_sdf(q, at + vec2(0.0, e), s) - liquid_sdf(q, at - vec2(0.0, e), s));
        vec2 n = grad / max(length(grad), 1e-6);
        color = glass_body(glasses_at(uint(uint(q.extra.y))), fill, pixel, d, n, vec2(0.0, 0.0), s, ti);
    }

    float dth = dither(pixel);
    color = vec4(clamp(color.rgb + vec3(dth, dth, dth) * color.a, vec3(0.0, 0.0, 0.0), vec3(color.a, color.a, color.a)), color.a);
    return color * (coverage * q.params.y);
}

vec4 shade_plot(Quad q, vec2 at, float aa, float s) {
    vec2 a = q.radii.xy * s;
    vec2 b = q.radii.zw * s;
    vec2 ab = b - a;
    float h = clamp(dot(at - a, ab) / max(dot(ab, ab), 1e-6), 0.0, 1.0);
    float d = length(at - a - ab * h) - q.params.x * s * 0.5;
    float line_cov = clamp(0.5 - d * aa, 0.0, 1.0) * q.background.a;
    float area = 0.0;
    float column = floor(at.x);
    if (q.border_color.a > 0.0 && column >= ceil(a.x - 0.5) && column < ceil(b.x - 0.5)) {
        float y = mix(a.y, b.y, (at.x - a.x) / max(ab.x, 1e-6));
        float base_y = q.extra.y * s;
        float under = clamp((at.y - y) * aa + 0.5, 0.0, 1.0) * clamp((base_y - at.y) * aa + 0.5, 0.0, 1.0);
        float fade = clamp((base_y - at.y) / max(base_y - q.params.w * s, 1e-4), 0.0, 1.0);
        area = under * fade * q.border_color.a;
    }

    vec4 c = vec4(q.background.rgb * line_cov, line_cov) + vec4(q.border_color.rgb * area, area) * (1.0 - line_cov);
    if (c.a <= 0.0) {
        discard;
    }

    return c * q.params.y;
}

vec4 shade_arc(Quad q, vec2 at, float aa, float s, vec2 pixel) {
    const float tau = 6.28318531;
    vec2 half_size = q.bounds.zw * s * 0.5;
    vec2 p = at - (q.bounds.xy * s + half_size);
    float width = min(q.params.x * s, min(half_size.x, half_size.y));
    float radius = min(half_size.x, half_size.y) - width * 0.5;
    float sweep = q.radii.y;
    float angle = atan(p.x, -p.y) - q.radii.x;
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
            float before = -dot(p, vec2(cos(q.radii.x), sin(q.radii.x)));
            float after = dot(p, vec2(cos(last), sin(last))) - 0.5 / aa;
            dist = max(dist, (sweep > tau * 0.5) ? min(before, after) : max(before, after));
        }

        t = angle / max(sweep, 1e-4);
    } else if (sweep >= tau || angle <= sweep) {
        dist = abs(length(p) - radius) - width * 0.5;
        t = angle / max(sweep, 1e-4);
    } else {
        vec2 start_pt = vec2(sin(q.radii.x), -cos(q.radii.x)) * radius;
        vec2 end_pt = vec2(sin(q.radii.x + sweep), -cos(q.radii.x + sweep)) * radius;
        float to_start = length(p - start_pt);
        float to_end = length(p - end_pt);
        dist = min(to_start, to_end) - width * 0.5;
        t = (to_end < to_start) ? 1.0 : 0.0;
    }

    float coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    vec4 a = vec4(q.background.rgb * q.background.a, q.background.a);
    vec4 b = vec4(q.border_color.rgb * q.border_color.a, q.border_color.a);
    vec4 c = mix(a, b, clamp(t, 0.0, 1.0));
    float dth = dither(pixel);
    c = vec4(clamp(c.rgb + vec3(dth, dth, dth) * c.a, vec3(0.0, 0.0, 0.0), vec3(c.a, c.a, c.a)), c.a);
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
float round_pattern(vec2 p, vec2 half_size, float r, float width, float line_kind) {
    float rc = max(r - width * 0.5, 0.0);
    vec2 straight = max(half_size - vec2(r, r), vec2(0.0, 0.0));
    vec2 centre = sign(p) * straight;
    vec2 v = p - centre;
    bool in_corner = abs(p.x) > straight.x && abs(p.y) > straight.y;
    float quarter = 1.5707963 * rc;
    // Which side's run the point is on (0 top, 1 right, 2 bottom, 3 left) and how far along it, from the middle of
    // the corner it starts at.
    int side;
    float along;
    if (in_corner) {
        float angle = atan(abs(v.y), abs(v.x)); // 0 along the x axis, a quarter turn along the y axis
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
    float f = fract(along / period) * period;
    float off_centre = min(f, period - f); // from the nearest dash's or dot's middle
    if (line_kind < 2.5) {
        return clamp(period * 0.25 - off_centre + 0.5, 0.0, 1.0);
    }

    float across = abs(rounded_box_sdf(p, half_size - vec2(width, width) * 0.5, rc));
    float dist = length(vec2(off_centre, across));
    return clamp(min(period * 0.5, width) * 0.5 - dist + 0.5, 0.0, 1.0);
}

float sided_border(Quad q, vec2 p, vec2 half_size, float r, float s, float aa) {
    vec4 w = vec4(q.params.x, q.extra.y, q.extra.z, q.extra.w) * s;
    vec4 e = vec4(
        w.x <= 0.0 ? -1.0 : w.x,
        w.y <= 0.0 ? -1.0 : w.y,
        w.z <= 0.0 ? -1.0 : w.z,
        w.w <= 0.0 ? -1.0 : w.w);
    vec2 inner_half = max(half_size - vec2((e.w + e.y) * 0.5, (e.x + e.z) * 0.5), vec2(0.0, 0.0));
    vec2 inner_centre = vec2((e.w - e.y) * 0.5, (e.x - e.z) * 0.5);
    float inner_r = max(r - max(max(w.x, w.z), max(w.y, w.w)), 0.0);
    float inner = rounded_box_sdf(p - inner_centre, inner_half, inner_r);
    float t = clamp(0.5 + inner * aa, 0.0, 1.0);
    float line_kind = q.params.w;
    if (line_kind < 1.5 || t <= 0.0) {
        return t;
    }

    bool even_widths = all(equal(w, w.xxxx));
    bool even_corners = all(equal(q.radii, q.radii.xxxx));
    if (even_widths && even_corners && r > 0.0) {
        return t * round_pattern(p, half_size, r, w.x, line_kind);
    }

    vec4 d = vec4(p.y + half_size.y, half_size.x - p.x, half_size.y - p.y, p.x + half_size.x);
    vec4 k = vec4(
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
    float f = fract(along / period) * period;
    float half_period = period * 0.5;
    if (line_kind < 2.5) {
        return t * clamp(min(f, half_period - f) + 0.5, 0.0, 1.0);
    }

    float across = d_side - width * 0.5;
    float dist = length(vec2(f - half_period * 0.5, across));
    return t * clamp(min(half_period, width) * 0.5 - dist + 0.5, 0.0, 1.0);
}

vec4 shade(VsOut frag_in) {
    Quad q = quads_at(uint(frag_in.instance));
    float s = globals.scale;
    uint ti = uint(q.extra.x);
    vec2 at = frag_in.local;
    float aa = 1.0;

    vec2 clip_min = q.clip.xy * s;
    vec2 clip_max = clip_min + q.clip.zw * s;
    if (any(lessThan(at, clip_min)) || any(greaterThanEqual(at, clip_max))) {
        discard;
    }

    if (ti != 0u) {
        Transform t = transforms_at(uint(ti));
        aa = t.translation.z;
        vec2 screen_min = t.screen_clip.xy * s;
        vec2 screen_max = screen_min + t.screen_clip.zw * s;
        if (any(lessThan(frag_in.pixel, screen_min)) || any(greaterThanEqual(frag_in.pixel, screen_max))) {
            discard;
        }
    }

    if (q.params.z > 9.5) {
        return shade_arc(q, at, aa, s, frag_in.pixel);
    }

    if (q.params.z > 8.5) {
        return texelFetch(layer_tex, ivec2(frag_in.position.xy), 0) * q.params.y;
    }

    if (q.params.z > 7.5) {
        return shade_plot(q, at, aa, s);
    }

    if (q.params.z > 6.5) {
        return shade_liquid(q, frag_in.pixel, at, aa, s, ti);
    }

    if (q.params.z > 5.5) {
        return shade_glass(q, frag_in.pixel, at, aa, s, ti);
    }

    if (q.params.z > 3.5) {
        vec2 half_size = q.bounds.zw * s * 0.5;
        vec2 p = at - (q.bounds.xy * s + half_size);
        if (q.params.z > 4.5) {
            float coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
            if (coverage <= 0.0) {
                discard;
            }

            float t;
            if (q.params.w < -0.1 && q.params.x > 0.0) {
                float cell = -q.params.w * s;
                vec2 from_dot = (fract((p + half_size) / cell) - vec2(0.5, 0.5)) * cell;
                t = 0.5 + (length(from_dot) - q.params.x * s) * aa;
            } else if (q.params.w < -0.1) {
                vec2 cell = floor((p + half_size) / (-q.params.w * s));
                t = (abs(hlsl_fmod(cell.x + cell.y, 2.0)) > 0.5) ? 1.0 : 0.0;
            } else if (q.params.w > 2.5) {
                vec2 dir = vec2(sin(q.params.x), -cos(q.params.x));
                float from_start = dot(p, dir) + abs(half_size.x * dir.x) + abs(half_size.y * dir.y);
                float band = (q.params.w - 2.0) * s;
                t = (hlsl_fmod(floor(from_start / band), 2.0) > 0.5) ? 1.0 : 0.0;
            } else if (q.params.w > 0.5) {
                float scale_rad = (q.params.w > 1.5) ? 1.0 : 1.41421356;
                t = length(p / max(half_size * scale_rad, vec2(1e-4, 1e-4)));
            } else {
                vec2 dir = vec2(sin(q.params.x), -cos(q.params.x));
                float len = abs(2.0 * half_size.x * dir.x) + abs(2.0 * half_size.y * dir.y);
                t = dot(p, dir) / max(len, 1e-4) + 0.5;
            }

            t = clamp(t, 0.0, 1.0);
            vec4 a = vec4(q.background.rgb * q.background.a, q.background.a);
            vec4 b = vec4(q.border_color.rgb * q.border_color.a, q.border_color.a);
            vec4 c = mix(a, b, t);
            float dth = dither(frag_in.pixel);
            c = vec4(clamp(c.rgb + vec3(dth, dth, dth) * c.a, vec3(0.0, 0.0, 0.0), vec3(c.a, c.a, c.a)), c.a);
            return c * (coverage * q.params.y);
        }

        float corner = corner_radius(q, p, half_size, s);
        float spread = q.border_color.z * s;
        vec2 box_half = max(half_size - vec2(spread, spread), vec2(0.0, 0.0));
        vec2 bp = p + q.border_color.xy * s;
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

        return vec4(q.background.rgb * a, a);
    }

    if (q.params.z > 2.5) {
        vec2 half_size = q.bounds.zw * s * 0.5;
        vec2 p = at - (q.bounds.xy * s + half_size);
        float coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
        if (coverage <= 0.0) {
            discard;
        }

        vec2 t = (at - q.bounds.xy * s) / (q.bounds.zw * s);
        vec2 uv = q.border_color.xy + t * q.border_color.zw;
        if (q.background.x != 1.0) {
            // A compressed picture, not the atlas: 0 where its colour is still to be multiplied by alpha, 2 where not.
            vec2 footprint = q.border_color.zw / (q.bounds.zw * s);
            vec4 src = q.border_color;
            if (q.params.w > 0.0) {
                // Pixelated, with the same one-device-pixel transition as image_sample_sharp.
                vec2 texel = floor(uv - vec2(0.5, 0.5));
                vec2 px = max(vec2(1.0, 1.0), q.params.w / footprint);
                vec2 across = (uv - texel - vec2(1.0, 1.0)) * px + vec2(0.5, 0.5);
                uv = texel + vec2(0.5, 0.5) + clamp(across, 0.0, 1.0);
                vec2 origin = floor(src.xy + vec2(0.001, 0.001));
                src = vec4(origin, ceil(src.xy + src.zw - vec2(0.001, 0.001)) - origin);
                footprint = vec2(1.0, 1.0);
            }

            vec4 sampled = block_sample(src, uv, footprint, q.background.x == 0.0);
            return sampled * (coverage * q.params.y * q.background.a);
        }

        vec4 c;
        if (q.params.w > 0.0) {
            c = image_sample_sharp(q.border_color, uv, q.bounds.zw * s * q.params.w / q.border_color.zw);
        } else {
            c = image_sample(q.border_color, uv);
        }

        return c * (coverage * q.params.y * q.background.a);
    }

    if (q.params.z > 0.5 && (q.params.w != 0.0 || ti != 0u)) {
        vec2 uv = (at - q.bounds.xy * s) * q.radii.zw / (q.bounds.zw * s);
        ivec2 base_coord = ivec2(q.radii.xy);
        ivec2 size = ivec2(q.radii.zw);
        if (q.params.z > 1.5) {
            vec4 c = glyph_bilinear(color_atlas, base_coord, size, uv) * (q.background.a * q.params.y);
            if (c.a <= 0.0) {
                discard;
            }

            return c;
        }

        float a = glyph_coverage_bilinear(base_coord, size, uv, q.background.rgb) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }

        return vec4(q.background.rgb * a, a);
    }

    if (q.params.z > 0.5) {
        ivec2 local_coord = clamp(
            ivec2(frag_in.position.xy) - ivec2(round(globals.origin)) - ivec2(round(q.bounds.xy * s)),
            ivec2(0, 0),
            ivec2(q.radii.zw) - ivec2(1, 1));
        if (q.params.z > 1.5) {
            vec4 c = texelFetch(color_atlas, ivec2(q.radii.xy) + local_coord, 0) * (q.background.a * q.params.y);
            if (c.a <= 0.0) {
                discard;
            }

            return c;
        }

        float a = text_coverage(texelFetch(atlas, ivec2(q.radii.xy) + local_coord, 0).r, q.background.rgb) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }

        return vec4(q.background.rgb * a, a);
    }

    vec2 half_size = q.bounds.zw * s * 0.5;
    vec2 p = at - (q.bounds.xy * s + half_size);
    float r = corner_radius(q, p, half_size, s);
    float outer = rounded_box_sdf(p, half_size, r) * aa;
    float coverage = clamp(0.5 - outer, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    vec4 color = vec4(q.background.rgb * q.background.a, q.background.a);
    if (q.params.w > 0.5) {
        float border_t = sided_border(q, p, half_size, r, s, aa);
        vec4 border = vec4(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
        return color * (coverage * q.params.y);
    }

    float border_width = q.params.x * s;
    if (border_width > 0.0) {
        float inner = rounded_box_sdf(p, half_size - vec2(border_width, border_width), max(r - border_width, 0.0));
        float border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        vec4 border = vec4(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    return color * (coverage * q.params.y);
}

vec4 fs_main(VsOut frag_in) {
    if (all(greaterThanEqual(frag_in.local, frag_in.plain_area.xy)) && all(lessThanEqual(frag_in.local, frag_in.plain_area.zw))) {
        return frag_in.plain_color;
    }

    vec4 color = shade(frag_in);
    Quad q = quads_at(uint(frag_in.instance));
    if (all(equal(q.clip_radii, vec4(0.0, 0.0, 0.0, 0.0)))) {
        return color;
    }

    float s = globals.scale;
    float aa = 1.0;
    uint ti = uint(q.extra.x);
    if (ti != 0u) {
        aa = transforms_at(uint(ti)).translation.z;
    }

    vec2 half_size = q.clip.zw * s * 0.5;
    vec2 p = frag_in.local - (q.clip.xy * s + half_size);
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

in vec2 v_pixel;
flat in uint v_instance;
in vec2 v_local;
flat in vec4 v_plain_area;
flat in vec4 v_plain_color;
out vec4 frag_color;

void main() {
    VsOut frag_in;
    frag_in.position = frag_position();
    frag_in.pixel = v_pixel;
    frag_in.instance = v_instance;
    frag_in.local = v_local;
    frag_in.plain_area = v_plain_area;
    frag_in.plain_color = v_plain_color;
    frag_color = fs_main(frag_in);
}
`;

export const GLES_BLUR_VERT = `#version 300 es
// Made by eng/gles-shaders.cs from blur.hlsl; run it again after a change there, rather than edit this.
// sha256 f19992a64b2fcc3f535338427eb432e94ff7706766430bb0c58ee337b2c7d035
precision highp float;
precision highp int;
precision highp sampler2D;
precision highp sampler2DArray;

// Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
// down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
uniform vec2 gles_window;

ivec2 data_texel(uint index) {
    return ivec2(int(index % 1024u), int(index / 1024u));
}

float hlsl_fmod(float a, float b) {
    return a - b * trunc(a / b);
}

vec4 window_position(vec4 position) {
    return vec4(position.x, gles_window.x > 0.5 ? position.y : -position.y, position.zw);
}

// Passes that make a glass backdrop: halve the size (one bilinear tap at the corner four texels share is
// their exact average), then a separable Gaussian along x and along y. Each draw is one triangle over the
// target, cut to the region under glass by the scissor; its parameters are pushed as fragment uniform slot 0.

struct BlurPass {
    vec2 inv_src; // 1 / source size in texels
    vec2 dir;     // blur direction (one texel along x or y); unused when halving
    float sigma;    // Gaussian sigma in texels; 0 = halve the size
    float radius;   // taps each side
    vec2 max_uv;  // the middle of the last texel that is the window's: the texture may be bigger
};

struct VsOut {
    vec4 position;
};

VsOut vs_main(uint vi) {
    vec2 uv = vec2(float((vi << 1u) & 2u), float(vi & 2u));
    VsOut vs_out;
    vs_out.position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
    return vs_out;
}

void main() {
    VsOut result = vs_main(uint(gl_VertexID));
    gl_Position = window_position(result.position);
}
`;

export const GLES_BLUR_FRAG = `#version 300 es
// Made by eng/gles-shaders.cs from blur.hlsl; run it again after a change there, rather than edit this.
// sha256 f19992a64b2fcc3f535338427eb432e94ff7706766430bb0c58ee337b2c7d035
precision highp float;
precision highp int;
precision highp sampler2D;
precision highp sampler2DArray;

// Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
// down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
uniform vec2 gles_window;

ivec2 data_texel(uint index) {
    return ivec2(int(index % 1024u), int(index / 1024u));
}

float hlsl_fmod(float a, float b) {
    return a - b * trunc(a / b);
}

vec4 frag_position() {
    float y = gles_window.x > 0.5 ? gles_window.y - gl_FragCoord.y : gl_FragCoord.y;
    return vec4(gl_FragCoord.x, y, gl_FragCoord.zw);
}

// Passes that make a glass backdrop: halve the size (one bilinear tap at the corner four texels share is
// their exact average), then a separable Gaussian along x and along y. Each draw is one triangle over the
// target, cut to the region under glass by the scissor; its parameters are pushed as fragment uniform slot 0.

struct BlurPass {
    vec2 inv_src; // 1 / source size in texels
    vec2 dir;     // blur direction (one texel along x or y); unused when halving
    float sigma;    // Gaussian sigma in texels; 0 = halve the size
    float radius;   // taps each side
    vec2 max_uv;  // the middle of the last texel that is the window's: the texture may be bigger
};

struct VsOut {
    vec4 position;
};

uniform BlurPass pass_data;

uniform highp sampler2D src;

vec4 fs_main(VsOut frag_in) {
    BlurPass p = pass_data;
    if (p.sigma <= 0.0) {
        return textureLod(src, min(frag_in.position.xy * 2.0 * p.inv_src, p.max_uv), 0.0);
    }

    vec2 uv = frag_in.position.xy * p.inv_src;
    vec2 step_uv = p.dir * p.inv_src;
    float k = -0.5 / (p.sigma * p.sigma);
    vec4 sum = textureLod(src, min(uv, p.max_uv), 0.0);
    float total = 1.0;
    for (float i = 1.0; i <= p.radius; i += 2.0) {
        float w0 = exp(i * i * k);
        float w1 = exp((i + 1.0) * (i + 1.0) * k);
        float w = w0 + w1;
        float o = (i * w0 + (i + 1.0) * w1) / w;
        sum += (textureLod(src, min(uv + step_uv * o, p.max_uv), 0.0)
            + textureLod(src, min(uv - step_uv * o, p.max_uv), 0.0)) * w;
        total += 2.0 * w;
    }

    return sum / total;
}

out vec4 frag_color;

void main() {
    VsOut frag_in;
    frag_in.position = frag_position();
    frag_color = fs_main(frag_in);
}
`;
