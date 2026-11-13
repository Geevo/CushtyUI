namespace GpuCs.Graphics.WebGpu;

internal static class QuadShader
{
    // One instanced "uber quad": analytic rounded-rect SDF with per-corner radii, border and clip.
    // Shading happens in physical pixels so anti-aliasing is exactly ~1 device pixel wide at any DPI.
    // Output is premultiplied alpha.
    public const string Source = """
struct Globals {
    viewport: vec2f, // physical pixels
    scale: f32,      // physical px per logical px
    _pad: f32,
};

struct Quad {
    bounds: vec4f,       // logical x, y, w, h
    radii: vec4f,        // tl, tr, br, bl
    background: vec4f,   // straight rgba
    border_color: vec4f, // straight rgba
    clip: vec4f,         // logical x, y, w, h
    params: vec4f,       // border width, opacity, kind (0 rect, 1 glyph, 2 colour glyph, 3 image), glyph scale (0 = 1:1)
};

@group(0) @binding(0) var<uniform> globals: Globals;
@group(0) @binding(1) var<storage, read> quads: array<Quad>;
// R8 glyph coverage atlas; for glyph quads radii = atlas x, y, w, h in texels.
@group(0) @binding(2) var atlas: texture_2d<f32>;
// Premultiplied BGRA colour glyph atlas (emoji), same addressing.
@group(0) @binding(3) var color_atlas: texture_2d<f32>;
// Premultiplied RGBA image atlas; for image quads border_color = source rect in texels.
@group(0) @binding(4) var image_atlas: texture_2d<f32>;

struct VsOut {
    @builtin(position) position: vec4f,
    @location(0) pixel: vec2f,
    @location(1) @interpolate(flat) instance: u32,
};

@vertex
fn vs_main(@builtin(vertex_index) vi: u32, @builtin(instance_index) ii: u32) -> VsOut {
    let q = quads[ii];
    let s = globals.scale;
    // Triangle strip corners: (0,0) (1,0) (0,1) (1,1). Rects expand by 1px so the AA fringe isn't cut
    // off; glyph quads are already pixel-aligned bitmaps.
    let corner = vec2f(f32(vi & 1u), f32(vi >> 1u));
    // 1:1 glyphs are pixel-aligned bitmaps; resampled glyphs (animating size) need the fringe like rects.
    let glyph = q.params.z > 0.5 && q.params.z < 2.5 && q.params.w == 0.0;
    let fringe = select(1.0, 0.0, glyph);
    // Glyph origins were snapped to whole physical pixels on the CPU; bounds * scale only recovers that
    // up to float error, so round it back (the fragment stage indexes texels from the same value).
    let origin = select(q.bounds.xy * s, round(q.bounds.xy * s), glyph) - vec2f(fringe);
    let size = select(q.bounds.zw * s, round(q.bounds.zw * s), glyph) + vec2f(2.0 * fringe);
    let pixel = origin + corner * size;
    let ndc = pixel / globals.viewport * 2.0 - 1.0;
    var out: VsOut;
    out.position = vec4f(ndc.x, -ndc.y, 0.0, 1.0);
    out.pixel = pixel;
    out.instance = ii;
    return out;
}

fn rounded_box_sdf(p: vec2f, half_size: vec2f, radius: f32) -> f32 {
    let d = abs(p) - half_size + vec2f(radius);
    return length(max(d, vec2f(0.0))) + min(max(d.x, d.y), 0.0) - radius;
}

// Bilinear read of a glyph image at texel-space position uv (texel centres at +0.5); texels outside
// the image count as transparent, which gives resampled edges their anti-aliasing.
fn glyph_texel(t: texture_2d<f32>, base: vec2i, size: vec2i, i: vec2i) -> vec4f {
    if (any(i < vec2i(0)) || any(i >= size)) {
        return vec4f(0.0);
    }
    return textureLoad(t, base + i, 0);
}

fn glyph_bilinear(t: texture_2d<f32>, base: vec2i, size: vec2i, uv: vec2f) -> vec4f {
    let p = uv - vec2f(0.5);
    let i = vec2i(floor(p));
    let f = p - floor(p);
    let top = mix(glyph_texel(t, base, size, i), glyph_texel(t, base, size, i + vec2i(1, 0)), f.x);
    let bottom = mix(glyph_texel(t, base, size, i + vec2i(0, 1)), glyph_texel(t, base, size, i + vec2i(1, 1)), f.x);
    return mix(top, bottom, f.y);
}

// Corner radius for the quadrant p (relative to the centre) is in, clamped to the box.
fn corner_radius(q: Quad, p: vec2f, half_size: vec2f, s: f32) -> f32 {
    var r = select(q.radii.w, q.radii.z, p.x >= 0.0);   // bottom: bl / br
    if (p.y < 0.0) {
        r = select(q.radii.x, q.radii.y, p.x >= 0.0);   // top: tl / tr
    }
    return min(r * s, min(half_size.x, half_size.y));
}

// Bilinear read of the image atlas at texel-space uv, clamped to the source rect so neighbours never bleed in
// (its edges repeat, and the rounded-rect coverage does the anti-aliasing).
fn image_sample(src: vec4f, uv: vec2f) -> vec4f {
    let lo = src.xy + vec2f(0.5);
    let hi = max(lo, src.xy + src.zw - vec2f(0.5));
    let p = clamp(uv, lo, hi) - vec2f(0.5);
    let i = vec2i(floor(p));
    let f = p - floor(p);
    let last = vec2i(floor(hi - vec2f(0.5)));
    let j = min(i + vec2i(1), last);
    let top = mix(textureLoad(image_atlas, i, 0), textureLoad(image_atlas, vec2i(j.x, i.y), 0), f.x);
    let bottom = mix(textureLoad(image_atlas, vec2i(i.x, j.y), 0), textureLoad(image_atlas, j, 0), f.x);
    return mix(top, bottom, f.y);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4f {
    let q = quads[in.instance];
    let s = globals.scale;

    let clip_min = q.clip.xy * s;
    let clip_max = clip_min + q.clip.zw * s;
    if (any(in.pixel < clip_min) || any(in.pixel >= clip_max)) {
        discard;
    }

    if (q.params.z > 2.5) {
        // Image: the source rect stretched over the bounds, rounded like a rect.
        let half_size = q.bounds.zw * s * 0.5;
        let p = in.pixel - (q.bounds.xy * s + half_size);
        let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)), 0.0, 1.0);
        if (coverage <= 0.0) {
            discard;
        }
        let t = (in.pixel - q.bounds.xy * s) / (q.bounds.zw * s);
        let c = image_sample(q.border_color, q.border_color.xy + t * q.border_color.zw);
        return c * (coverage * q.params.y * q.background.a);
    }

    if (q.params.z > 0.5 && q.params.w != 0.0) {
        // Glyph rasterized at a nearby size bucket while its size animates: resample it to the quad.
        let uv = (in.position.xy - q.bounds.xy * s) * q.radii.zw / (q.bounds.zw * s);
        let base = vec2i(q.radii.xy);
        let size = vec2i(q.radii.zw);
        if (q.params.z > 1.5) {
            let c = glyph_bilinear(color_atlas, base, size, uv) * (q.background.a * q.params.y);
            if (c.a <= 0.0) {
                discard;
            }
            return c;
        }
        let a = glyph_bilinear(atlas, base, size, uv).r * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }
        return vec4f(q.background.rgb * a, a);
    }

    if (q.params.z > 0.5) {
        // Glyph: one atlas texel per physical pixel. Index from the fragment's own pixel (the exact
        // centre, x.5) minus the rounded origin, all in integers: an interpolated varying can land just
        // below a texel boundary and floor() would then read the neighbouring atlas column.
        let local = clamp(vec2i(in.position.xy) - vec2i(round(q.bounds.xy * s)), vec2i(0), vec2i(q.radii.zw) - vec2i(1));
        if (q.params.z > 1.5) {
            // Colour glyph: its own colours, faded by the text alpha and opacity.
            let c = textureLoad(color_atlas, vec2i(q.radii.xy) + local, 0) * (q.background.a * q.params.y);
            if (c.a <= 0.0) {
                discard;
            }
            return c;
        }
        let a = textureLoad(atlas, vec2i(q.radii.xy) + local, 0).r * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }
        return vec4f(q.background.rgb * a, a);
    }

    let half_size = q.bounds.zw * s * 0.5;
    let p = in.pixel - (q.bounds.xy * s + half_size);

    let r = corner_radius(q, p, half_size, s);

    let outer = rounded_box_sdf(p, half_size, r);
    let coverage = clamp(0.5 - outer, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    var color = vec4f(q.background.rgb * q.background.a, q.background.a);
    let border_width = q.params.x * s;
    if (border_width > 0.0) {
        let inner = rounded_box_sdf(p, half_size - vec2f(border_width), max(r - border_width, 0.0));
        let border_t = clamp(0.5 + inner, 0.0, 1.0);
        let border = vec4f(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    return color * (coverage * q.params.y);
}
""";
}
