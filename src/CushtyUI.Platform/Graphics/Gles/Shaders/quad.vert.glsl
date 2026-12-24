#version 300 es
// Made by eng/gles-shaders.cs from quad.hlsl; run it again after a change there, rather than edit this.
// sha256 92df3bb0cf8609bd95aff6ff728ecf14a3330a3231233c33788a7f815e35e3fc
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
