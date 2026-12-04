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
    origin: vec2f,   // physical px from the surface's corner to the scene's (a window's own shadow margin)
    _pad2: vec2f,
};

struct Quad {
    bounds: vec4f,       // logical x, y, w, h
    radii: vec4f,        // tl, tr, br, bl
    background: vec4f,   // straight rgba
    border_color: vec4f, // straight rgba
    clip: vec4f,         // logical x, y, w, h
    // params: border width (rects with sides: top), opacity, kind (0 rect, 1 glyph, 2 colour glyph, 3 image,
    // 4 shadow, 5 gradient, 6 glass, 7 liquid, 8 plot, 9 layer, 10 arc), glyph scale (0 = 1:1); rects: border line
    // (0 uniform solid, 1 sided solid, 2 dashed, 3 dotted).
    params: vec4f,
    // extra: transform index (0 = none), glass index (liquid: -1 when not glass), liquid first shape, count;
    // rects with a border line: right, bottom, left border widths.
    extra: vec4f,
    clip_radii: vec4f,   // the clip's corners rounded (tl, tr, br, bl; logical px), 0 = square
};

// A transform: screen = local.x * linear.xy + local.y * linear.zw + translation.xy (logical px). With one, a quad's
// bounds and clip are in its own space and the transform's screen clip applies too.
struct Transform {
    linear: vec4f,
    translation: vec4f,  // xy; z = window px per local px (anti-aliasing width)
    screen_clip: vec4f,
};

@group(0) @binding(0) var<uniform> globals: Globals;
@group(0) @binding(1) var<storage, read> quads: array<Quad>;
// R8 glyph coverage atlas; for glyph quads radii = atlas x, y, w, h in texels.
@group(0) @binding(2) var atlas: texture_2d<f32>;
// Premultiplied BGRA colour glyph atlas (emoji), same addressing.
@group(0) @binding(3) var color_atlas: texture_2d<f32>;
// Premultiplied RGBA image atlas; for image quads border_color = source rect in texels.
@group(0) @binding(4) var image_atlas: texture_2d<f32>;
@group(0) @binding(5) var<storage, read> transforms: array<Transform>;

// Glass: what was drawn under it, blurred at half the window's size, one layer per backdrop.
struct Glass {
    lens: vec4f,  // blur, lens depth, lens width (logical px), chroma split
    look: vec4f,  // saturation, minimum contrast, backdrop layer (-1: none), magnification
    text: vec4f,  // colour of text on it (straight rgba)
    rim: vec4f,   // rim light colour (straight rgb, strength)
    surface: vec4f, // haze, texture strength (logical px), texture scale (logical px), grain
};
@group(0) @binding(6) var backdrop: texture_2d_array<f32>;
@group(0) @binding(7) var backdrop_sampler: sampler;
@group(0) @binding(8) var<storage, read> glasses: array<Glass>;

// One shape of a liquid group (logical px, the quad's own space).
struct Liquid {
    rect: vec4f,    // x, y, w, h
    fill: vec4f,    // straight rgba
    params: vec4f,  // corner radius, opacity, unused, unused
};
@group(0) @binding(9) var<storage, read> liquids: array<Liquid>;
// What the layers drawn into this target drew (premultiplied, the target's size): a layer quad draws it.
@group(0) @binding(10) var layer: texture_2d<f32>;

struct VsOut {
    @builtin(position) position: vec4f,
    @location(0) pixel: vec2f,
    @location(1) @interpolate(flat) instance: u32,
    // Physical px in the quad's own space: the window pixel without a transform, else mapped back through it.
    @location(2) local: vec2f,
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
    var fringe = select(1.0, 0.0, glyph);
    if (q.params.z > 3.5 && q.params.z < 4.5) {
        fringe = ceil(3.0 * q.params.x * s) + 1.0; // a shadow reaches 3 sigma past its shape
    }

    // Glyph origins were snapped to whole physical pixels on the CPU; bounds * scale only recovers that
    // up to float error, so round it back (the fragment stage indexes texels from the same value).
    let ti = u32(q.extra.x);
    var out: VsOut;
    var pixel: vec2f;
    if (ti == 0u) {
        let origin = select(q.bounds.xy * s, round(q.bounds.xy * s), glyph) - vec2f(fringe);
        let size = select(q.bounds.zw * s, round(q.bounds.zw * s), glyph) + vec2f(2.0 * fringe);
        pixel = origin + corner * size;
        out.local = pixel;
    } else {
        // Every quad under a transform is shaded in its own space, glyphs included (resampled): the fringe is one
        // window pixel along each axis, however the transform stretches it, plus a shadow's reach.
        let t = transforms[ti];
        let stretch = max(vec2f(length(t.linear.xy), length(t.linear.zw)), vec2f(1e-4));
        var reach = vec2f(0.0);
        if (q.params.z > 3.5 && q.params.z < 4.5) {
            reach = vec2f(ceil(3.0 * q.params.x * s));
        }

        let f = reach + vec2f(1.0) / stretch;
        let local = q.bounds.xy * s - f + corner * (q.bounds.zw * s + 2.0 * f);
        let l = local / s;
        pixel = (l.x * t.linear.xy + l.y * t.linear.zw + t.translation.xy) * s;
        out.local = local;
    }

    let ndc = (pixel + globals.origin) / globals.viewport * 2.0 - 1.0;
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

// Shadow of a rounded box (Evan Wallace's method): the Gaussian is integrated exactly along x with erf and
// sampled along y; p is relative to the box centre, everything in physical px.
fn erf2(x: vec2f) -> vec2f {
    let s = sign(x);
    let a = abs(x);
    var r = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
    r = r * r;
    return s - s / (r * r);
}

fn gaussian(x: f32, sigma: f32) -> f32 {
    return exp(-(x * x) / (2.0 * sigma * sigma)) / (2.50662827 * sigma);
}

fn shadow_x(x: f32, y: f32, sigma: f32, corner: f32, half_size: vec2f) -> f32 {
    let delta = min(half_size.y - corner - abs(y), 0.0);
    let curved = half_size.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    let integral = 0.5 + 0.5 * erf2((x + vec2f(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}

fn box_shadow(p: vec2f, half_size: vec2f, sigma: f32, corner: f32) -> f32 {
    let low = p.y - half_size.y;
    let high = p.y + half_size.y;
    let start = clamp(-3.0 * sigma, low, high);
    let end = clamp(3.0 * sigma, low, high);
    let step = (end - start) / 6.0;
    var y = start + step * 0.5;
    var value = 0.0;
    for (var i = 0; i < 6; i++) {
        value += shadow_x(p.x, p.y - y, sigma, corner, half_size) * gaussian(y, sigma) * step;
        y += step;
    }

    return value;
}

// Interleaved gradient noise in [-0.5, 0.5) / 255: dithers gradients so 8-bit output doesn't band.
fn dither(pixel: vec2f) -> f32 {
    return (fract(52.9829189 * fract(dot(floor(pixel), vec2f(0.06711056, 0.00583715)))) - 0.5) / 255.0;
}

fn to_linear(c: vec3f) -> vec3f {
    return select(c / 12.92, pow((c + vec3f(0.055)) / 1.055, vec3f(2.4)), c > vec3f(0.04045));
}

fn to_srgb(c: vec3f) -> vec3f {
    return select(c * 12.92, 1.055 * pow(c, vec3f(1.0 / 2.4)) - vec3f(0.055), c > vec3f(0.0031308));
}

fn luminance(linear: vec3f) -> f32 {
    return dot(linear, vec3f(0.2126, 0.7152, 0.0722));
}

fn sample_backdrop(window_px: vec2f, layer: i32) -> vec4f {
    // The texture may be bigger than half the window (it is kept while an edge is dragged): a read past the
    // window's last texel stops at it.
    let size = vec2f(textureDimensions(backdrop));
    let last = (ceil(globals.viewport * 0.5) - 0.5) / size;
    let uv = min((window_px + globals.origin) / (2.0 * size), last);
    return textureSampleLevel(backdrop, backdrop_sampler, uv, layer, 0.0);
}

// Glass: the backdrop under a shape, bent near the edge (read further out along the distance function's gradient),
// saturated and tinted, kept at a minimum contrast with the text on it, with a rim light along the edge. dist is the
// shape's distance at this pixel and n its outward normal (physical px); tint is premultiplied. Returns the
// premultiplied colour before border, dither and coverage.
fn bump_hash(p: vec2f) -> f32 {
    var q = fract(p * vec2f(123.34, 456.21));
    q += dot(q, q + 45.32);
    return fract(q.x * q.y);
}

fn bump_noise(p: vec2f) -> f32 {
    let i = floor(p);
    let f = fract(p);
    let u = f * f * (3.0 - 2.0 * f);
    return mix(mix(bump_hash(i), bump_hash(i + vec2f(1.0, 0.0)), u.x),
        mix(bump_hash(i + vec2f(0.0, 1.0)), bump_hash(i + vec2f(1.0, 1.0)), u.x), u.y);
}

// The height of a rough surface at a point (in bump units): two octaves of smooth noise.
fn bump_height(p: vec2f) -> f32 {
    return bump_noise(p) * 0.65 + bump_noise(p * 2.3 + vec2f(17.0, 9.0)) * 0.35;
}

fn glass_body(
    g: Glass, tint: vec4f, pixel: vec2f, dist: f32, n: vec2f, from_centre: vec2f, s: f32, ti: u32) -> vec4f {
    let inside = max(-dist, 0.0);
    // The edge is rounded like a thick slab of glass: flat inside the lens band, then falling away ever faster to
    // the edge (a quarter circle). Seen through it, what is behind is pushed outward by the slope, so what lies
    // around the glass is pulled into its rim, squeezed and curved, and the bend is greatest at the very edge.
    let x = clamp(1.0 - inside / max(g.lens.z * s, 1.0), 0.0, 1.0);
    let bend = g.lens.y * s * (1.0 - sqrt(max(1.0 - x * x, 0.0)));
    // The rim's surface normal: tilted outward by the slope of that quarter circle.
    let slope = x / sqrt(max(1.0 - x * x, 0.04));
    let normal3 = normalize(vec3f(n * slope, 1.0));
    // A lens magnifies: what is seen at a point is what lies a little nearer the middle (a liquid group has no one
    // middle, so none).
    var off = n * bend - from_centre * g.look.w;
    if (ti != 0u) {
        let t = transforms[ti];
        off = off.x * t.linear.xy + off.y * t.linear.zw;
    }

    // A rough surface: the slope of a bumpy height field bends what is behind, and each bump facing the light
    // catches it.
    var facet = 0.0;
    if (g.surface.y > 0.0) {
        let bp = pixel / max(g.surface.z * s, 2.0);
        let e = 0.3;
        let slope2 = vec2f(
            bump_height(bp + vec2f(e, 0.0)) - bump_height(bp - vec2f(e, 0.0)),
            bump_height(bp + vec2f(0.0, e)) - bump_height(bp - vec2f(0.0, e))) / (2.0 * e);
        off += slope2 * g.surface.y * s;
        let bump_normal = normalize(vec3f(-slope2 * 1.2, 1.0));
        facet = pow(max(dot(bump_normal, normalize(vec3f(-0.45, -0.45, 0.77))), 0.0), 16.0);
    }

    var b: vec4f;
    let layer = i32(g.look.z);
    if (layer < 0) {
        b = vec4f(0.0);
    } else if (g.lens.w > 0.0 && bend > 0.01) {
        let split = off * g.lens.w;
        let red = sample_backdrop(pixel + off + split, layer);
        let green = sample_backdrop(pixel + off, layer);
        let blue = sample_backdrop(pixel + off - split, layer);
        b = vec4f(red.r, green.g, blue.b, green.a);
    } else {
        b = sample_backdrop(pixel + off, layer);
    }

    let lum = dot(b.rgb, vec3f(0.2126, 0.7152, 0.0722));
    b = vec4f(clamp(mix(vec3f(lum), b.rgb, g.look.x), vec3f(0.0), vec3f(b.a)), b.a);
    // Haze: etched glass scatters light, so the backdrop is veiled towards white and loses its contrast.
    b = vec4f(mix(b.rgb, g.rim.rgb * b.a, g.surface.x), b.a);
    var color = tint + b * (1.0 - tint.a);
    if (layer < 0) {
        color = vec4f(tint.rgb / max(tint.a, 1e-4), 1.0); // no backdrop: the tint, opaque
    }

    if (g.surface.y > 0.0) {
        color = vec4f(mix(color.rgb, g.rim.rgb * color.a, clamp(facet * 0.45 * g.rim.a, 0.0, 1.0)), color.a);
    }

    // Grain: fine static noise, a matt surface's, per physical pixel.
    if (g.surface.w > 0.0) {
        let grain = (bump_hash(pixel + vec2f(7.0, 3.0)) - 0.5) * g.surface.w;
        color = vec4f(clamp(color.rgb + vec3f(grain) * color.a, vec3f(0.0), vec3f(color.a)), color.a);
    }

    // Light on the rounded rim, from the upper left: a specular glint where the rim faces it, a weaker one on the
    // far side (light that came through the glass), both gathered at the corners facing it and away from it, and a
    // sheen all round where the rim is steep (it reflects more there).
    let facing = dot(n, vec2f(-0.70710678, -0.70710678));
    let corner = pow(abs(facing), 6.0);
    let half_v = vec3f(-0.343, -0.343, 0.874);
    let spec = pow(max(dot(normal3, half_v), 0.0), 24.0);
    let back = pow(max(dot(normal3 * vec3f(-1.0, -1.0, 1.0), half_v), 0.0), 24.0) * 0.5;
    let sheen = g.rim.a * (0.9 * (spec + back) * corner * x + 0.22 * x * x * x);
    color = vec4f(mix(color.rgb, g.rim.rgb * color.a, clamp(sheen, 0.0, 1.0)), color.a);

    // Contrast minimum: darken (or lighten) towards the side the text contrasts with most. Text sits inside the
    // padding, not on the rim, so the outer few px keep the backdrop's own colours: the minimum fades out from
    // 10 px inside the edge to 2 px. Glass with no lens has no rim colours to keep: there a pale edge would be a halo.
    let keep = select(1.0, smoothstep(2.0 * s, 10.0 * s, inside), g.lens.y > 0.0);
    if (g.look.y > 0.0 && g.text.a > 0.0 && color.a > 0.0 && keep > 0.0) {
        let before = color;
        let tl = luminance(to_linear(g.text.rgb));
        var lin = to_linear(color.rgb / color.a);
        let l = luminance(lin);
        let k = g.look.y * 1.02; // a little over, so 8-bit rounding and dither keep it
        if ((tl + 0.05) / 0.05 >= 1.05 / (tl + 0.05)) {
            let lmax = max((tl + 0.05) / k - 0.05, 0.0);
            if (l > lmax) {
                lin = lin * (lmax / l);
            }
        } else {
            let lmin = min((tl + 0.05) * k - 0.05, 1.0);
            if (l < lmin) {
                lin = vec3f(1.0) - (vec3f(1.0) - lin) * ((1.0 - lmin) / max(1.0 - l, 1e-4));
            }
        }

        color = mix(before, vec4f(to_srgb(clamp(lin, vec3f(0.0), vec3f(1.0))) * color.a, color.a), keep);
    }

    // Rim light: a thin bright edge, strongest where it faces the light or faces away from it.
    let rim_t = clamp(1.0 - inside / (1.25 * s), 0.0, 1.0);
    let rim = g.rim.a * rim_t * rim_t * (0.3 + 0.7 * corner);
    return vec4f(mix(color.rgb, g.rim.rgb * color.a, clamp(rim, 0.0, 1.0)), color.a);
}

fn shade_glass(q: Quad, pixel: vec2f, at: vec2f, aa: f32, s: f32, ti: u32) -> vec4f {
    let half_size = q.bounds.zw * s * 0.5;
    let p = at - (q.bounds.xy * s + half_size);
    let r = corner_radius(q, p, half_size, s);
    let dist = rounded_box_sdf(p, half_size, r);
    let coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    let g = glasses[u32(q.extra.y)];
    let e = 0.5;
    let grad = vec2f(
        rounded_box_sdf(p + vec2f(e, 0.0), half_size, r) - rounded_box_sdf(p - vec2f(e, 0.0), half_size, r),
        rounded_box_sdf(p + vec2f(0.0, e), half_size, r) - rounded_box_sdf(p - vec2f(0.0, e), half_size, r));
    let n = grad / max(length(grad), 1e-6); // outward
    let tint = vec4f(q.background.rgb * q.background.a, q.background.a);
    var color = glass_body(g, tint, pixel, dist, n, p, s, ti);

    let border_width = q.params.x * s;
    if (border_width > 0.0) {
        let inner = rounded_box_sdf(p, half_size - vec2f(border_width), max(r - border_width, 0.0));
        let border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        let border = vec4f(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    color = vec4f(clamp(color.rgb + vec3f(dither(pixel)) * color.a, vec3f(0.0), vec3f(color.a)), color.a);
    return color * (coverage * q.params.y);
}

// Polynomial smooth minimum: like min, but within k of each other the two blend, which grows a neck between shapes.
fn smin(a: f32, b: f32, k: f32) -> f32 {
    if (k <= 0.0) {
        return min(a, b);
    }

    let h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * k * 0.25;
}

fn liquid_shape_sdf(l: Liquid, at: vec2f, s: f32) -> f32 {
    let half_size = l.rect.zw * s * 0.5;
    let r = min(l.params.x * s, min(half_size.x, half_size.y));
    return rounded_box_sdf(at - (l.rect.xy * s + half_size), half_size, r);
}

fn liquid_sdf(q: Quad, at: vec2f, s: f32) -> f32 {
    let start = u32(q.extra.z);
    let count = u32(q.extra.w);
    let k = q.radii.x * s;
    var d = liquid_shape_sdf(liquids[start], at, s);
    for (var i = 1u; i < count; i++) {
        d = smin(d, liquid_shape_sdf(liquids[start + i], at, s), k);
    }

    return d;
}

// A liquid group: its shapes drawn as one, their fills blended by nearness (or as glass, tinted the same way).
fn shade_liquid(q: Quad, pixel: vec2f, at: vec2f, aa: f32, s: f32, ti: u32) -> vec4f {
    let start = u32(q.extra.z);
    let count = u32(q.extra.w);
    let k = q.radii.x * s;
    var d = 1e9;
    var dmin = 1e9;
    for (var i = 0u; i < count; i++) {
        let di = liquid_shape_sdf(liquids[start + i], at, s);
        d = select(smin(d, di, k), di, i == 0u);
        dmin = min(dmin, di);
    }

    let coverage = clamp(0.5 - d * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    // Each shape's fill counts by how near it is, so a neck shades from one colour to the other.
    let falloff = max(k * 0.3, s);
    var fill = vec4f(0.0);
    var total = 0.0;
    for (var i = 0u; i < count; i++) {
        let l = liquids[start + i];
        let w = exp2(-(liquid_shape_sdf(l, at, s) - dmin) / falloff);
        let a = l.fill.a * l.params.y;
        fill += vec4f(l.fill.rgb * a, a) * w;
        total += w;
    }

    fill = fill / max(total, 1e-6);
    var color = fill;
    if (q.extra.y >= 0.0) {
        let e = 0.5;
        let grad = vec2f(
            liquid_sdf(q, at + vec2f(e, 0.0), s) - liquid_sdf(q, at - vec2f(e, 0.0), s),
            liquid_sdf(q, at + vec2f(0.0, e), s) - liquid_sdf(q, at - vec2f(0.0, e), s));
        let n = grad / max(length(grad), 1e-6);
        color = glass_body(glasses[u32(q.extra.y)], fill, pixel, d, n, vec2f(0.0), s, ti);
    }

    color = vec4f(clamp(color.rgb + vec3f(dither(pixel)) * color.a, vec3f(0.0), vec3f(color.a)), color.a);
    return color * (coverage * q.params.y);
}

// A plotted segment from radii.xy to radii.zw (logical px): the line (width params.x, colour background) with round
// ends, over the area under it from a.x up to b.x (colour border_color) down to the baseline extra.y, fading to
// nothing there from full at params.w. Neighbouring segments' areas meet edge to edge, so none is drawn twice.
fn shade_plot(q: Quad, at: vec2f, aa: f32, s: f32) -> vec4f {
    let a = q.radii.xy * s;
    let b = q.radii.zw * s;
    let ab = b - a;
    let h = clamp(dot(at - a, ab) / max(dot(ab, ab), 1e-6), 0.0, 1.0);
    let d = length(at - a - ab * h) - q.params.x * s * 0.5;
    let line = clamp(0.5 - d * aa, 0.0, 1.0) * q.background.a;
    var area = 0.0;
    // Each pixel column belongs to the one segment its centre falls in. Decided on whole columns: `at` comes from
    // each quad's own interpolation, and compared with an end that lands on a centre it could miss both segments.
    let column = floor(at.x);
    if (q.border_color.a > 0.0 && column >= ceil(a.x - 0.5) && column < ceil(b.x - 0.5)) {
        let y = mix(a.y, b.y, (at.x - a.x) / max(ab.x, 1e-6));
        let base = q.extra.y * s;
        let under = clamp((at.y - y) * aa + 0.5, 0.0, 1.0) * clamp((base - at.y) * aa + 0.5, 0.0, 1.0);
        let fade = clamp((base - at.y) / max(base - q.params.w * s, 1e-4), 0.0, 1.0);
        area = under * fade * q.border_color.a;
    }

    let c = vec4f(q.background.rgb * line, line) + vec4f(q.border_color.rgb * area, area) * (1.0 - line);
    if (c.a <= 0.0) {
        discard;
    }

    return c * q.params.y;
}

// An arc (see QuadPrimitive.KindArc): params.x wide along the inside of the largest centred square's edge, clockwise
// from radii.x radians past 12 o'clock through radii.y, with round ends, background to border_color along it.
fn shade_arc(q: Quad, at: vec2f, aa: f32, s: f32, pixel: vec2f) -> vec4f {
    let tau = 6.28318531;
    let half_size = q.bounds.zw * s * 0.5;
    let p = at - (q.bounds.xy * s + half_size);
    let width = min(q.params.x * s, min(half_size.x, half_size.y));
    let radius = min(half_size.x, half_size.y) - width * 0.5;
    let sweep = q.radii.y;
    // The angle clockwise from the start, 0 to tau (y grows down, so 12 o'clock is -y).
    var angle = atan2(p.x, -p.y) - q.radii.x;
    angle = angle - floor(angle / tau) * tau;
    var dist: f32;
    var t: f32;
    if (sweep >= tau || angle <= sweep) {
        dist = abs(length(p) - radius) - width * 0.5;
        t = angle / max(sweep, 1e-4);
    } else {
        // Past either end: the nearer round end.
        let start = vec2f(sin(q.radii.x), -cos(q.radii.x)) * radius;
        let end = vec2f(sin(q.radii.x + sweep), -cos(q.radii.x + sweep)) * radius;
        let to_start = length(p - start);
        let to_end = length(p - end);
        dist = min(to_start, to_end) - width * 0.5;
        t = select(0.0, 1.0, to_end < to_start);
    }

    let coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    let a = vec4f(q.background.rgb * q.background.a, q.background.a);
    let b = vec4f(q.border_color.rgb * q.border_color.a, q.border_color.a);
    var c = mix(a, b, clamp(t, 0.0, 1.0));
    c = vec4f(clamp(c.rgb + vec3f(dither(pixel)) * c.a, vec3f(0.0), vec3f(c.a)), c.a);
    return c * (coverage * q.params.y);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4f {
    let color = shade(in);
    let q = quads[in.instance];
    if (all(q.clip_radii == vec4f(0.0))) {
        return color;
    }

    // A rounded clip: cut to the rounded rect, anti-aliased like a box's own edge.
    let s = globals.scale;
    var aa = 1.0;
    let ti = u32(q.extra.x);
    if (ti != 0u) {
        aa = transforms[ti].translation.z;
    }

    let half_size = q.clip.zw * s * 0.5;
    let p = in.local - (q.clip.xy * s + half_size);
    var r = select(q.clip_radii.w, q.clip_radii.z, p.x >= 0.0);
    if (p.y < 0.0) {
        r = select(q.clip_radii.x, q.clip_radii.y, p.x >= 0.0);
    }

    r = min(r * s, min(half_size.x, half_size.y));
    let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, r) * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    return color * coverage;
}

fn shade(in: VsOut) -> vec4f {
    let q = quads[in.instance];
    let s = globals.scale;
    let ti = u32(q.extra.x);
    // Shading happens at `at` (physical px in the quad's own space); distances there are `aa` window px each.
    let at = in.local;
    var aa = 1.0;

    let clip_min = q.clip.xy * s;
    let clip_max = clip_min + q.clip.zw * s;
    if (any(at < clip_min) || any(at >= clip_max)) {
        discard;
    }

    if (ti != 0u) {
        let t = transforms[ti];
        aa = t.translation.z;
        let screen_min = t.screen_clip.xy * s;
        let screen_max = screen_min + t.screen_clip.zw * s;
        if (any(in.pixel < screen_min) || any(in.pixel >= screen_max)) {
            discard;
        }
    }

    if (q.params.z > 9.5) {
        return shade_arc(q, at, aa, s, in.pixel);
    }

    if (q.params.z > 8.5) {
        // A layer: its texture, texel for pixel, faded once.
        return textureLoad(layer, vec2i(in.position.xy), 0) * q.params.y;
    }

    if (q.params.z > 7.5) {
        return shade_plot(q, at, aa, s);
    }

    if (q.params.z > 6.5) {
        return shade_liquid(q, in.pixel, at, aa, s, ti);
    }

    if (q.params.z > 5.5) {
        return shade_glass(q, in.pixel, at, aa, s, ti);
    }

    if (q.params.z > 3.5) {
        let half_size = q.bounds.zw * s * 0.5;
        let p = at - (q.bounds.xy * s + half_size);
        if (q.params.z > 4.5) {
            // Gradient fill.
            let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
            if (coverage <= 0.0) {
                discard;
            }

            var t: f32;
            if (q.params.w < -0.1) {
                // Checker: squares of the two colours in turn, counted from the rect's top left.
                let cell = floor((p + half_size) / (-q.params.w * s));
                t = select(0.0, 1.0, abs((cell.x + cell.y) % 2.0) > 0.5);
            } else if (q.params.w > 2.5) {
                // Stripes: bands of the two colours in turn along the angle, counted from the rect's start edge.
                let dir = vec2f(sin(q.params.x), -cos(q.params.x));
                let from_start = dot(p, dir) + abs(half_size.x * dir.x) + abs(half_size.y * dir.y);
                let band = (q.params.w - 2.0) * s;
                t = select(0.0, 1.0, (floor(from_start / band) % 2.0) > 0.5);
            } else if (q.params.w > 0.5) {
                t = length(p / max(half_size * select(1.41421356, 1.0, q.params.w > 1.5), vec2f(1e-4)));
            } else {
                let dir = vec2f(sin(q.params.x), -cos(q.params.x));
                let len = abs(2.0 * half_size.x * dir.x) + abs(2.0 * half_size.y * dir.y);
                t = dot(p, dir) / max(len, 1e-4) + 0.5;
            }

            t = clamp(t, 0.0, 1.0);
            let a = vec4f(q.background.rgb * q.background.a, q.background.a);
            let b = vec4f(q.border_color.rgb * q.border_color.a, q.border_color.a);
            var c = mix(a, b, t);
            c = vec4f(clamp(c.rgb + vec3f(dither(in.pixel)) * c.a, vec3f(0.0), vec3f(c.a)), c.a);
            return c * (coverage * q.params.y);
        }

        // Shadow, cut out under the element's own box (the casting shape minus offset and spread).
        let sigma = q.params.x * s;
        let corner = corner_radius(q, p, half_size, s);
        var a: f32;
        if (sigma < 0.05) {
            a = clamp(0.5 - rounded_box_sdf(p, half_size, corner) * aa, 0.0, 1.0);
        } else {
            a = box_shadow(p, half_size, sigma, corner);
        }

        let spread = q.border_color.z * s;
        let box_half = max(half_size - vec2f(spread), vec2f(0.0));
        let bp = p + q.border_color.xy * s;
        let box_corner = max(corner - spread, 0.0);
        let inside = clamp(
            0.5 - rounded_box_sdf(bp, box_half, min(box_corner, min(box_half.x, box_half.y))) * aa,
            0.0,
            1.0);
        a = a * (1.0 - inside) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }

        return vec4f(q.background.rgb * a, a);
    }

    if (q.params.z > 2.5) {
        // Image: the source rect stretched over the bounds, rounded like a rect.
        let half_size = q.bounds.zw * s * 0.5;
        let p = at - (q.bounds.xy * s + half_size);
        let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
        if (coverage <= 0.0) {
            discard;
        }

        let t = (at - q.bounds.xy * s) / (q.bounds.zw * s);
        let c = image_sample(q.border_color, q.border_color.xy + t * q.border_color.zw);
        return c * (coverage * q.params.y * q.background.a);
    }

    if (q.params.z > 0.5 && (q.params.w != 0.0 || ti != 0u)) {
        // Glyph rasterized at another size (a size bucket while its size animates, or the size it appears at under a
        // transform): resample it to the quad.
        let uv = (at - q.bounds.xy * s) * q.radii.zw / (q.bounds.zw * s);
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
        let local = clamp(
            vec2i(in.position.xy) - vec2i(round(globals.origin)) - vec2i(round(q.bounds.xy * s)),
            vec2i(0),
            vec2i(q.radii.zw) - vec2i(1));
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
    let p = at - (q.bounds.xy * s + half_size);

    let r = corner_radius(q, p, half_size, s);

    let outer = rounded_box_sdf(p, half_size, r) * aa;
    let coverage = clamp(0.5 - outer, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    var color = vec4f(q.background.rgb * q.background.a, q.background.a);
    if (q.params.w > 0.5) {
        let border_t = sided_border(q, p, half_size, r, s, aa);
        let border = vec4f(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
        return color * (coverage * q.params.y);
    }

    let border_width = q.params.x * s;
    if (border_width > 0.0) {
        let inner = rounded_box_sdf(p, half_size - vec2f(border_width), max(r - border_width, 0.0));
        let border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        let border = vec4f(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    return color * (coverage * q.params.y);
}

// A rect's border with a width per side (params.x top, extra.y right, extra.z bottom, extra.w left; logical px) and
// a line in params.w (1 solid, 2 dashed, 3 dotted): how much of the pixel at p is border.
fn sided_border(q: Quad, p: vec2f, half_size: vec2f, r: f32, s: f32, aa: f32) -> f32 {
    let w = vec4f(q.params.x, q.extra.y, q.extra.z, q.extra.w) * s; // top, right, bottom, left
    // A side without a border pushes the inner box a pixel past the outer edge, so no hairline shows there.
    let e = select(w, vec4f(-1.0), w <= vec4f(0.0));
    let inner_half = max(half_size - vec2f((e.w + e.y) * 0.5, (e.x + e.z) * 0.5), vec2f(0.0));
    let inner_centre = vec2f((e.w - e.y) * 0.5, (e.x - e.z) * 0.5);
    let inner_r = max(r - max(max(w.x, w.z), max(w.y, w.w)), 0.0);
    let inner = rounded_box_sdf(p - inner_centre, inner_half, inner_r);
    var t = clamp(0.5 + inner * aa, 0.0, 1.0);
    let line = q.params.w;
    if (line < 1.5 || t <= 0.0) {
        return t;
    }

    // The side the pixel is on: the one it is deepest into, for its width.
    let d = vec4f(p.y + half_size.y, half_size.x - p.x, half_size.y - p.y, p.x + half_size.x); // from each edge
    let k = select(d / max(w, vec4f(1e-4)), vec4f(1e9), w <= vec4f(0.0));
    var side = 0;
    var depth = k.x;
    if (k.y < depth) { side = 1; depth = k.y; }
    if (k.z < depth) { side = 2; depth = k.z; }
    if (k.w < depth) { side = 3; }
    let width = w[side];
    let along = select(p.y + half_size.y, p.x + half_size.x, side == 0 || side == 2);
    let span = select(2.0 * half_size.y, 2.0 * half_size.x, side == 0 || side == 2);
    // Dashes 3 widths long (dots 1 width), gaps as long; n of them with n - 1 gaps, ending at each corner.
    let dash = select(width, 3.0 * width, line < 2.5);
    let n = max(1.0, round((span / dash + 1.0) * 0.5));
    let period = 2.0 * span / (2.0 * n - 1.0);
    let f = fract(along / period) * period; // into this period: the dash is its first half
    let half_period = period * 0.5;
    if (line < 2.5) {
        return t * clamp(min(f, half_period - f) + 0.5, 0.0, 1.0);
    }

    let across = d[side] - width * 0.5;
    let dist = length(vec2f(f - half_period * 0.5, across));
    return t * clamp(min(half_period, width) * 0.5 - dist + 0.5, 0.0, 1.0);
}

""";
}
