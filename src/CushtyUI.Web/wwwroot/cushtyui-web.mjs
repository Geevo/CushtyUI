// Provider-agnostic WebGPU + Canvas2D + DOM host for CushtyUI (CushtyUI.Web).
// Works with any WASM provider (.NET 10 browser-wasm [JSImport], NetWasm.Sdk, NativeAOT-LLVM, etc.).

const BLUR_WGSL = /* wgsl */ `
struct BlurPass {
    inv_src: vec2<f32>,
    dir: vec2<f32>,
    sigma: f32,
    radius: f32,
    max_uv: vec2<f32>,
};

@group(0) @binding(0) var<uniform> pass_data: BlurPass;
@group(0) @binding(1) var src_tex: texture_2d<f32>;
@group(0) @binding(2) var samp: sampler;

@vertex
fn vs_main(@builtin(vertex_index) vi: u32) -> @builtin(position) vec4<f32> {
    let uv = vec2<f32>(f32((vi << 1u) & 2u), f32(vi & 2u));
    return vec4<f32>(uv * 2.0 - 1.0, 0.0, 1.0);
}

@fragment
fn fs_main(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let p = pass_data;
    if (p.sigma <= 0.0) {
        return textureSampleLevel(src_tex, samp, min(pos.xy * 2.0 * p.inv_src, p.max_uv), 0.0);
    }

    let uv = pos.xy * p.inv_src;
    let step_uv = p.dir * p.inv_src;
    let k = -0.5 / (p.sigma * p.sigma);
    var sum = textureSampleLevel(src_tex, samp, min(uv, p.max_uv), 0.0);
    var total = 1.0;
    var i = 1.0;
    loop {
        if (i > p.radius) {
            break;
        }
        let w0 = exp(i * i * k);
        let w1 = exp((i + 1.0) * (i + 1.0) * k);
        let w = w0 + w1;
        let o = (i * w0 + (i + 1.0) * w1) / w;
        sum += (textureSampleLevel(src_tex, samp, min(uv + step_uv * o, p.max_uv), 0.0)
            + textureSampleLevel(src_tex, samp, min(uv - step_uv * o, p.max_uv), 0.0)) * w;
        total += 2.0 * w;
        i += 2.0;
    }
    return sum / total;
}
`;

const QUAD_WGSL = /* wgsl */ `
struct Globals {
    viewport: vec2<f32>,
    scale: f32,
    first_quad: u32,
    origin: vec2<f32>,
    _pad: vec2<f32>,
};

struct Quad {
    bounds: vec4<f32>,
    radii: vec4<f32>,
    background: vec4<f32>,
    border_color: vec4<f32>,
    clip: vec4<f32>,
    params: vec4<f32>,
    extra: vec4<f32>,
    clip_radii: vec4<f32>,
};

struct Transform {
    linear_part: vec4<f32>,
    translation: vec4<f32>,
    screen_clip: vec4<f32>,
};

struct Glass {
    lens: vec4<f32>,    // blur, lens depth, lens width (logical px), chroma split
    look: vec4<f32>,    // saturation, minimum contrast, backdrop layer (-1: none), magnification
    text: vec4<f32>,    // colour of text on it
    rim: vec4<f32>,     // rim light colour (rgb, strength)
    surface: vec4<f32>, // haze, texture strength, texture scale, grain
};

struct Liquid {
    rect: vec4<f32>,    // x, y, w, h
    fill: vec4<f32>,    // straight rgba
    params: vec4<f32>,  // corner radius, opacity, unused, unused
};

struct VsOut {
    @builtin(position) position: vec4<f32>,
    @location(0) pixel: vec2<f32>,
    @location(1) @interpolate(flat) instance: u32,
    @location(2) local: vec2<f32>,
    @location(3) @interpolate(flat) plain_area: vec4<f32>,  // where every pixel is plain_color (left, top, right, bottom)
    @location(4) @interpolate(flat) plain_color: vec4<f32>, // premultiplied
};

@group(0) @binding(0) var<uniform> globals: Globals;
@group(0) @binding(1) var<storage, read> quads: array<Quad>;
@group(0) @binding(2) var<storage, read> transforms: array<Transform>;
@group(0) @binding(3) var gray_atlas: texture_2d<f32>;
@group(0) @binding(4) var color_atlas: texture_2d<f32>;
@group(0) @binding(5) var linear_sampler: sampler;
@group(0) @binding(6) var image_atlas: texture_2d<f32>;
@group(0) @binding(7) var<storage, read> glasses: array<Glass>;
@group(0) @binding(8) var<storage, read> liquids: array<Liquid>;
@group(0) @binding(9) var backdrop: texture_2d<f32>;

// Where a box is only its fill, as plain_area_of in quad.hlsl: half a pixel or more inside its edges, border and clip,
// and clear of rounded corners by whole columns (a wide box) or whole rows (a tall one). Empty, right before left,
// where there is no such part.
fn plain_area_of(
    bounds: vec4<f32>, radii: vec4<f32>, border: vec4<f32>, clip: vec4<f32>, clip_radii: vec4<f32>, s: f32) -> vec4<f32> {
    let along = select(vec2<f32>(0.0, 1.0), vec2<f32>(1.0, 0.0), bounds.z > bounds.w);
    let corner = max(max(radii.x, radii.y), max(radii.z, radii.w));
    let corners = min(corner, min(bounds.z, bounds.w) * 0.5) * along;
    let start = max(max(border.wx, corners), vec2<f32>(0.0)) * s + 0.5;
    let end = max(max(border.yz, corners), vec2<f32>(0.0)) * s + 0.5;

    let clip_corner = max(max(clip_radii.x, clip_radii.y), max(clip_radii.z, clip_radii.w));
    var clip_start = vec2<f32>(0.0);
    var clip_end = vec2<f32>(0.01); // the clip's far edge is outside it
    if (clip_corner > 0.0) {
        clip_start = min(clip_corner, min(clip.z, clip.w) * 0.5) * along * s + 0.5;
        clip_end = clip_start;
    }

    return vec4<f32>(
        max(bounds.xy * s + start, clip.xy * s + clip_start),
        min((bounds.xy + bounds.zw) * s - end, (clip.xy + clip.zw) * s - clip_end));
}

@vertex
fn vs_main(@builtin(vertex_index) vi: u32, @builtin(instance_index) ii: u32) -> VsOut {
    let qi = globals.first_quad + ii;
    let q = quads[qi];
    let s = globals.scale;
    let corner = vec2<f32>(f32(vi & 1u), f32(vi >> 1u));
    let is_glyph = q.params.z > 0.5 && q.params.z < 2.5 && q.params.w == 0.0;
    var fringe = select(1.0, 0.0, is_glyph);
    if (q.params.z > 3.5 && q.params.z < 4.5) {
        fringe = ceil(3.0 * q.params.x * s) + 1.0;
    }

    let ti = u32(q.extra.x);
    var out: VsOut;
    var pixel: vec2<f32>;
    if (ti == 0u) {
        var p0 = select(q.bounds.xy * s, round(q.bounds.xy * s), is_glyph) - vec2<f32>(fringe);
        var p1 = p0 + select(q.bounds.zw * s, round(q.bounds.zw * s), is_glyph) + vec2<f32>(2.0 * fringe);
        let c0 = floor(q.clip.xy * s);
        let c1 = ceil((q.clip.xy + q.clip.zw) * s);
        p0 = max(p0, c0);
        p1 = max(p0, min(p1, c1));
        pixel = mix(p0, p1, corner);
        out.local = pixel;
    } else {
        let t = transforms[ti];
        let stretch = max(vec2<f32>(length(t.linear_part.xy), length(t.linear_part.zw)), vec2<f32>(1e-4));
        var reach = vec2<f32>(0.0);
        if (q.params.z > 3.5 && q.params.z < 4.5) {
            reach = vec2<f32>(ceil(3.0 * q.params.x * s));
        }
        let f = reach + vec2<f32>(1.0) / stretch;
        let local = q.bounds.xy * s - f + corner * (q.bounds.zw * s + 2.0 * f);
        let l = local / s;
        pixel = (l.x * t.linear_part.xy + l.y * t.linear_part.zw + t.translation.xy) * s;
        out.local = local;
    }

    let ndc = (pixel + globals.origin) / globals.viewport * 2.0 - 1.0;
    out.position = vec4<f32>(ndc.x, -ndc.y, 0.0, 1.0);
    out.pixel = pixel;
    out.instance = qi;
    out.plain_area = vec4<f32>(1.0, 1.0, 0.0, 0.0);
    out.plain_color = vec4<f32>(0.0);
    if (ti == 0u && q.params.z < 0.5) {
        let border = select(q.params.xxxx, vec4<f32>(q.params.x, q.extra.yzw), q.params.w > 0.5);
        out.plain_area = plain_area_of(q.bounds, q.radii, border, q.clip, q.clip_radii, s);
        out.plain_color = vec4<f32>(q.background.rgb * q.background.a, q.background.a) * q.params.y;
    } else if (ti == 0u && q.params.z > 3.5 && q.params.z < 4.5) {
        // A shadow draws nothing under its box.
        let spread = q.border_color.z;
        let box = vec4<f32>(
            q.bounds.xy + spread - q.border_color.xy, max(q.bounds.zw - 2.0 * spread, vec2<f32>(0.0)));
        out.plain_area = plain_area_of(box, q.radii - spread, vec4<f32>(0.0), q.clip, q.clip_radii, s);
    }

    return out;
}

fn rounded_box_sdf(p: vec2<f32>, half_size: vec2<f32>, radius: f32) -> f32 {
    let d = abs(p) - half_size + vec2<f32>(radius);
    return length(max(d, vec2<f32>(0.0))) + min(max(d.x, d.y), 0.0) - radius;
}

fn corner_radius(q: Quad, p: vec2<f32>, half_size: vec2<f32>, s: f32) -> f32 {
    var r = select(q.radii.w, q.radii.z, p.x >= 0.0);
    if (p.y < 0.0) {
        r = select(q.radii.x, q.radii.y, p.x >= 0.0);
    }
    return min(r * s, min(half_size.x, half_size.y));
}

fn dither(pixel: vec2<f32>) -> f32 {
    return (fract(52.9829189 * fract(dot(floor(pixel), vec2<f32>(0.06711056, 0.00583715)))) - 0.5) / 255.0;
}

fn to_linear(c: vec3<f32>) -> vec3<f32> {
    let lo = c / 12.92;
    let hi = pow(max((c + vec3<f32>(0.055)) / 1.055, vec3<f32>(0.0)), vec3<f32>(2.4));
    return select(lo, hi, c > vec3<f32>(0.04045));
}

fn to_srgb(c: vec3<f32>) -> vec3<f32> {
    let lo = c * 12.92;
    let hi = 1.055 * pow(max(c, vec3<f32>(0.0)), vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    return select(lo, hi, c > vec3<f32>(0.0031308));
}

fn luminance(lin: vec3<f32>) -> f32 {
    return dot(lin, vec3<f32>(0.2126, 0.7152, 0.0722));
}

fn bump_hash(p: vec2<f32>) -> f32 {
    var q = fract(p * vec2<f32>(123.34, 456.21));
    q += vec2<f32>(dot(q, q + vec2<f32>(45.32)));
    return fract(q.x * q.y);
}

fn bump_noise(p: vec2<f32>) -> f32 {
    let i = floor(p);
    let f = fract(p);
    let u = f * f * (vec2<f32>(3.0) - 2.0 * f);
    return mix(
        mix(bump_hash(i), bump_hash(i + vec2<f32>(1.0, 0.0)), u.x),
        mix(bump_hash(i + vec2<f32>(0.0, 1.0)), bump_hash(i + vec2<f32>(1.0, 1.0)), u.x),
        u.y);
}

fn bump_height(p: vec2<f32>) -> f32 {
    return bump_noise(p) * 0.65 + bump_noise(p * 2.3 + vec2<f32>(17.0, 9.0)) * 0.35;
}

fn sample_backdrop(window_px: vec2<f32>) -> vec4<f32> {
    let size = vec2<f32>(textureDimensions(backdrop));
    let last = (size - vec2<f32>(0.5)) / size;
    let uv = clamp((window_px + globals.origin) / size, vec2<f32>(0.0), last);
    return textureSampleLevel(backdrop, linear_sampler, uv, 0.0);
}

fn glass_body(g: Glass, tint: vec4<f32>, pixel: vec2<f32>, dist: f32, n: vec2<f32>, from_centre: vec2<f32>, s: f32, ti: u32) -> vec4<f32> {
    let inside = max(-dist, 0.0);
    let x = clamp(1.0 - inside / max(g.lens.z * s, 1.0), 0.0, 1.0);
    let bend = g.lens.y * s * (1.0 - sqrt(max(1.0 - x * x, 0.0)));
    let slope = x / sqrt(max(1.0 - x * x, 0.04));
    let normal3 = normalize(vec3<f32>(n * slope, 1.0));
    var off = n * bend - from_centre * g.look.w;
    if (ti != 0u) {
        let t = transforms[ti];
        off = off.x * t.linear_part.xy + off.y * t.linear_part.zw;
    }

    var facet = 0.0;
    if (g.surface.y > 0.0) {
        let bp = pixel / max(g.surface.z * s, 2.0);
        let e = 0.3;
        let slope2 = vec2<f32>(
            bump_height(bp + vec2<f32>(e, 0.0)) - bump_height(bp - vec2<f32>(e, 0.0)),
            bump_height(bp + vec2<f32>(0.0, e)) - bump_height(bp - vec2<f32>(0.0, e))) / (2.0 * e);
        off += slope2 * g.surface.y * s;
        let bump_normal = normalize(vec3<f32>(-slope2 * 1.2, 1.0));
        facet = pow(max(dot(bump_normal, normalize(vec3<f32>(-0.45, -0.45, 0.77))), 0.0), 16.0);
    }

    var b: vec4<f32>;
    let layer_idx = i32(g.look.z);
    if (layer_idx < 0) {
        b = vec4<f32>(0.0);
    } else if (g.lens.w > 0.0 && bend > 0.01) {
        let split = off * g.lens.w;
        let red = sample_backdrop(pixel + off + split);
        let green = sample_backdrop(pixel + off);
        let blue = sample_backdrop(pixel + off - split);
        b = vec4<f32>(red.r, green.g, blue.b, green.a);
    } else {
        b = sample_backdrop(pixel + off);
    }

    let lum = dot(b.rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    b = vec4<f32>(clamp(mix(vec3<f32>(lum), b.rgb, g.look.x), vec3<f32>(0.0), vec3<f32>(b.a)), b.a);
    b = vec4<f32>(mix(b.rgb, g.rim.rgb * b.a, g.surface.x), b.a);
    var color = tint + b * (1.0 - tint.a);
    if (layer_idx < 0) {
        color = vec4<f32>(tint.rgb / max(tint.a, 1e-4), 1.0);
    }

    if (g.surface.y > 0.0) {
        color = vec4<f32>(mix(color.rgb, g.rim.rgb * color.a, clamp(facet * 0.45 * g.rim.a, 0.0, 1.0)), color.a);
    }

    if (g.surface.w > 0.0) {
        let grain = (bump_hash(pixel + vec2<f32>(7.0, 3.0)) - 0.5) * g.surface.w;
        color = vec4<f32>(clamp(color.rgb + vec3<f32>(grain) * color.a, vec3<f32>(0.0), vec3<f32>(color.a)), color.a);
    }

    let facing = dot(n, vec2<f32>(-0.70710678, -0.70710678));
    let corner = pow(abs(facing), 6.0);
    let half_v = vec3<f32>(-0.343, -0.343, 0.874);
    let spec = pow(max(dot(normal3, half_v), 0.0), 24.0);
    let back = pow(max(dot(normal3 * vec3<f32>(-1.0, -1.0, 1.0), half_v), 0.0), 24.0) * 0.5;
    let sheen = g.rim.a * (0.9 * (spec + back) * corner * x + 0.22 * x * x * x);
    color = vec4<f32>(mix(color.rgb, g.rim.rgb * color.a, clamp(sheen, 0.0, 1.0)), color.a);

    let keep = select(1.0, smoothstep(2.0 * s, 10.0 * s, inside), g.lens.y > 0.0);
    if (g.look.y > 0.0 && g.text.a > 0.0 && color.a > 0.0 && keep > 0.0) {
        let before = color;
        let tl = luminance(to_linear(g.text.rgb));
        var lin = to_linear(color.rgb / color.a);
        let l = luminance(lin);
        let k = g.look.y * 1.02;
        if ((tl + 0.05) / 0.05 >= 1.05 / (tl + 0.05)) {
            let lmax = max((tl + 0.05) / k - 0.05, 0.0);
            if (l > lmax) {
                lin = lin * (lmax / l);
            }
        } else {
            let lmin = min((tl + 0.05) * k - 0.05, 1.0);
            if (l < lmin) {
                lin = vec3<f32>(1.0) - (vec3<f32>(1.0) - lin) * ((1.0 - lmin) / max(1.0 - l, 1e-4));
            }
        }
        color = mix(before, vec4<f32>(to_srgb(clamp(lin, vec3<f32>(0.0), vec3<f32>(1.0))) * color.a, color.a), keep);
    }

    let rim_t = clamp(1.0 - inside / (1.25 * s), 0.0, 1.0);
    let rim = g.rim.a * rim_t * rim_t * (0.3 + 0.7 * corner);
    return vec4<f32>(mix(color.rgb, g.rim.rgb * color.a, clamp(rim, 0.0, 1.0)), color.a);
}

fn shade_glass(q: Quad, pixel: vec2<f32>, at: vec2<f32>, aa: f32, s: f32, ti: u32) -> vec4<f32> {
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
    let grad = vec2<f32>(
        rounded_box_sdf(p + vec2<f32>(e, 0.0), half_size, r) - rounded_box_sdf(p - vec2<f32>(e, 0.0), half_size, r),
        rounded_box_sdf(p + vec2<f32>(0.0, e), half_size, r) - rounded_box_sdf(p - vec2<f32>(0.0, e), half_size, r));
    let n = grad / max(length(grad), 1e-6);
    let tint = vec4<f32>(q.background.rgb * q.background.a, q.background.a);
    var color = glass_body(g, tint, pixel, dist, n, p, s, ti);

    let border_width = q.params.x * s;
    if (border_width > 0.0) {
        let inner = rounded_box_sdf(p, half_size - vec2<f32>(border_width), max(r - border_width, 0.0));
        let border_t = clamp(0.5 + inner * aa, 0.0, 1.0);
        let border = vec4<f32>(q.border_color.rgb * q.border_color.a, q.border_color.a) * border_t;
        color = border + color * (1.0 - border.a);
    }

    let d = dither(pixel);
    color = vec4<f32>(clamp(color.rgb + vec3<f32>(d) * color.a, vec3<f32>(0.0), vec3<f32>(color.a)), color.a);
    return color * (coverage * q.params.y);
}

fn smin(a: f32, b: f32, k: f32) -> f32 {
    if (k <= 0.0) {
        return min(a, b);
    }
    let h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * k * 0.25;
}

fn liquid_shape_sdf(l: Liquid, at: vec2<f32>, s: f32) -> f32 {
    let half_size = l.rect.zw * s * 0.5;
    let r = min(l.params.x * s, min(half_size.x, half_size.y));
    return rounded_box_sdf(at - (l.rect.xy * s + half_size), half_size, r);
}

fn liquid_sdf(q: Quad, at: vec2<f32>, s: f32) -> f32 {
    let start = u32(q.extra.z);
    let count = u32(q.extra.w);
    let k = q.radii.x * s;
    var d = liquid_shape_sdf(liquids[start], at, s);
    for (var i = 1u; i < count; i++) {
        d = smin(d, liquid_shape_sdf(liquids[start + i], at, s), k);
    }
    return d;
}

fn shade_liquid(q: Quad, pixel: vec2<f32>, at: vec2<f32>, aa: f32, s: f32, ti: u32) -> vec4<f32> {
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

    let falloff = max(k * 0.3, s);
    var fill = vec4<f32>(0.0);
    var total = 0.0;
    for (var i = 0u; i < count; i++) {
        let l = liquids[start + i];
        let w = exp2(-(liquid_shape_sdf(l, at, s) - dmin) / falloff);
        let a = l.fill.a * l.params.y;
        fill += vec4<f32>(l.fill.rgb * a, a) * w;
        total += w;
    }

    fill = fill / max(total, 1e-6);
    var color = fill;
    if (q.extra.y >= 0.0) {
        let e = 0.5;
        let grad = vec2<f32>(
            liquid_sdf(q, at + vec2<f32>(e, 0.0), s) - liquid_sdf(q, at - vec2<f32>(e, 0.0), s),
            liquid_sdf(q, at + vec2<f32>(0.0, e), s) - liquid_sdf(q, at - vec2<f32>(0.0, e), s));
        let n = grad / max(length(grad), 1e-6);
        color = glass_body(glasses[u32(q.extra.y)], fill, pixel, d, n, vec2<f32>(0.0), s, ti);
    }

    let dth = dither(pixel);
    color = vec4<f32>(clamp(color.rgb + vec3<f32>(dth) * color.a, vec3<f32>(0.0), vec3<f32>(color.a)), color.a);
    return color * (coverage * q.params.y);
}

fn erf2(x: vec2<f32>) -> vec2<f32> {
    let s = sign(x);
    let a = abs(x);
    var r = vec2<f32>(1.0) + (vec2<f32>(0.278393) + (vec2<f32>(0.230389) + vec2<f32>(0.078108) * (a * a)) * a) * a;
    r = r * r;
    return s - s / (r * r);
}

fn gaussian(x: f32, sigma: f32) -> f32 {
    return exp(-(x * x) / (2.0 * sigma * sigma)) / (2.50662827 * sigma);
}

fn shadow_x(x: f32, y: f32, sigma: f32, corner: f32, half_size: vec2<f32>) -> f32 {
    let delta = min(half_size.y - corner - abs(y), 0.0);
    let curved = half_size.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    let integral = vec2<f32>(0.5) + vec2<f32>(0.5) * erf2((vec2<f32>(x) + vec2<f32>(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}

fn box_shadow(p: vec2<f32>, half_size: vec2<f32>, sigma: f32, corner: f32) -> f32 {
    let d = abs(p);
    let margin = corner + 3.0 * sigma;
    if (d.x + margin < half_size.x || d.y + margin < half_size.y) {
        let inv = 0.70710678 / sigma;
        let ix = vec2<f32>(0.5) + vec2<f32>(0.5) * erf2((vec2<f32>(p.x) + vec2<f32>(-half_size.x, half_size.x)) * inv);
        let iy = vec2<f32>(0.5) + vec2<f32>(0.5) * erf2((vec2<f32>(p.y) + vec2<f32>(-half_size.y, half_size.y)) * inv);
        return (ix.y - ix.x) * (iy.y - iy.x);
    }

    let low = p.y - half_size.y;
    let high = p.y + half_size.y;
    let start = clamp(-3.0 * sigma, low, high);
    let end_y = clamp(3.0 * sigma, low, high);
    let step_y = (end_y - start) / 6.0;
    var y = start + step_y * 0.5;
    var value = 0.0;
    for (var i = 0; i < 6; i++) {
        value += shadow_x(p.x, p.y - y, sigma, corner, half_size) * gaussian(y, sigma) * step_y;
        y += step_y;
    }
    return value;
}

fn sided_border(q: Quad, p: vec2<f32>, half_size: vec2<f32>, r: f32, s: f32, aa: f32) -> f32 {
    let w = vec4<f32>(q.params.x, q.extra.y, q.extra.z, q.extra.w) * s;
    let e = vec4<f32>(
        select(w.x, -1.0, w.x <= 0.0),
        select(w.y, -1.0, w.y <= 0.0),
        select(w.z, -1.0, w.z <= 0.0),
        select(w.w, -1.0, w.w <= 0.0));
    let inner_half = max(half_size - vec2<f32>((e.w + e.y) * 0.5, (e.x + e.z) * 0.5), vec2<f32>(0.0));
    let inner_centre = vec2<f32>((e.w - e.y) * 0.5, (e.x - e.z) * 0.5);
    let inner_r = max(r - max(max(w.x, w.z), max(w.y, w.w)), 0.0);
    let inner = rounded_box_sdf(p - inner_centre, inner_half, inner_r);
    return clamp(0.5 + inner * aa, 0.0, 1.0);
}

fn shade_arc(q: Quad, at: vec2<f32>, aa: f32, s: f32) -> vec4<f32> {
    let tau = 6.28318531;
    let half_size = q.bounds.zw * s * 0.5;
    let p = at - (q.bounds.xy * s + half_size);
    let width = min(q.params.x * s, min(half_size.x, half_size.y));
    let radius = min(half_size.x, half_size.y) - width * 0.5;
    let sweep = q.radii.y;
    var angle = atan2(p.x, -p.y) - q.radii.x;
    angle = angle - floor(angle / tau) * tau;
    var dist: f32;
    var t: f32;
    if (q.radii.z > 0.5) {
        // A slice, cut square at both ends. Its end reaches half a pixel on, so the next one's soft edge covers it and
        // no line shows between them. One as thick as the ring is wide has no hole: a pie's.
        let from_centre = length(p);
        let hole = radius - width * 0.5;
        dist = from_centre - radius - width * 0.5;
        if (hole > 0.01) {
            dist = max(dist, hole - from_centre);
        }

        if (sweep < tau) {
            let last = q.radii.x + sweep;
            let before = -dot(p, vec2<f32>(cos(q.radii.x), sin(q.radii.x)));
            let after = dot(p, vec2<f32>(cos(last), sin(last))) - 0.5 / aa;
            dist = max(dist, select(max(before, after), min(before, after), sweep > tau * 0.5));
        }

        t = angle / max(sweep, 1e-4);
    } else if (sweep >= tau || angle <= sweep) {
        dist = abs(length(p) - radius) - width * 0.5;
        t = angle / max(sweep, 1e-4);
    } else {
        let start_pt = vec2<f32>(sin(q.radii.x), -cos(q.radii.x)) * radius;
        let end_pt = vec2<f32>(sin(q.radii.x + sweep), -cos(q.radii.x + sweep)) * radius;
        let to_start = length(p - start_pt);
        let to_end = length(p - end_pt);
        dist = min(to_start, to_end) - width * 0.5;
        t = select(0.0, 1.0, to_end < to_start);
    }

    let coverage = clamp(0.5 - dist * aa, 0.0, 1.0);
    if (coverage <= 0.0) {
        discard;
    }

    let a = vec4<f32>(q.background.rgb * q.background.a, q.background.a);
    let b = vec4<f32>(q.border_color.rgb * q.border_color.a, q.border_color.a);
    let c = mix(a, b, clamp(t, 0.0, 1.0));
    return c * (coverage * q.params.y);
}

fn shade_plot(q: Quad, at: vec2<f32>, aa: f32, s: f32) -> vec4<f32> {
    let a = q.radii.xy * s;
    let b = q.radii.zw * s;
    let ab = b - a;
    let h = clamp(dot(at - a, ab) / max(dot(ab, ab), 1e-6), 0.0, 1.0);
    let d = length(at - a - ab * h) - q.params.x * s * 0.5;
    let line_cov = clamp(0.5 - d * aa, 0.0, 1.0) * q.background.a;
    var area = 0.0;
    let column = floor(at.x);
    if (q.border_color.a > 0.0 && column >= ceil(a.x - 0.5) && column < ceil(b.x - 0.5)) {
        let y = mix(a.y, b.y, (at.x - a.x) / max(ab.x, 1e-6));
        let base_y = q.extra.y * s;
        let under = clamp((at.y - y) * aa + 0.5, 0.0, 1.0) * clamp((base_y - at.y) * aa + 0.5, 0.0, 1.0);
        let fade = clamp((base_y - at.y) / max(base_y - q.params.w * s, 1e-4), 0.0, 1.0);
        area = under * fade * q.border_color.a;
    }

    let c = vec4<f32>(q.background.rgb * line_cov, line_cov) + vec4<f32>(q.border_color.rgb * area, area) * (1.0 - line_cov);
    if (c.a <= 0.0) {
        discard;
    }
    return c * q.params.y;
}

fn image_sample(src: vec4<f32>, uv: vec2<f32>) -> vec4<f32> {
    let dims = vec2<f32>(textureDimensions(image_atlas));
    let lo = src.xy + vec2<f32>(0.5);
    let hi = max(lo, src.xy + src.zw - vec2<f32>(0.5));
    let p = clamp(uv, lo, hi);
    return textureSampleLevel(image_atlas, linear_sampler, p / dims, 0.0);
}

// Each pixel of an enlarged image one colour to its edges, which blend over the one device pixel they cross.
fn image_sample_sharp(src: vec4<f32>, uv: vec2<f32>, px: vec2<f32>) -> vec4<f32> {
    let dims = vec2<f32>(textureDimensions(image_atlas));
    let lo = floor(src.xy + vec2<f32>(0.001)) + vec2<f32>(0.5);
    let hi = max(lo, ceil(src.xy + src.zw - vec2<f32>(0.001)) - vec2<f32>(0.5));
    let p = clamp(uv, lo, hi) - vec2<f32>(0.5);
    let f = clamp((fract(p) - vec2<f32>(0.5)) * max(px, vec2<f32>(1.0)) + vec2<f32>(0.5), vec2<f32>(0.0), vec2<f32>(1.0));
    let at = clamp(floor(p) + f + vec2<f32>(0.5), lo, hi);
    return textureSampleLevel(image_atlas, linear_sampler, at / dims, 0.0);
}

fn shade(in: VsOut) -> vec4<f32> {
    let q = quads[in.instance];
    let s = globals.scale;
    let ti = u32(q.extra.x);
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

    if (q.params.z > 9.5) { return shade_arc(q, at, aa, s); }
    if (q.params.z > 8.5) { discard; } // KindLayer flattened by WebGpuRenderer
    if (q.params.z > 7.5) { return shade_plot(q, at, aa, s); }
    if (q.params.z > 6.5) { return shade_liquid(q, in.pixel, at, aa, s, ti); }
    if (q.params.z > 5.5) { return shade_glass(q, in.pixel, at, aa, s, ti); }

    if (q.params.z > 3.5) {
        let half_size = q.bounds.zw * s * 0.5;
        let p = at - (q.bounds.xy * s + half_size);
        if (q.params.z > 4.5) {
            let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
            if (coverage <= 0.0) { discard; }

            var t: f32;
            if (q.params.w < -0.1 && q.params.x > 0.0) {
                let cell = -q.params.w * s;
                let from_dot = (fract((p + half_size) / cell) - vec2<f32>(0.5, 0.5)) * cell;
                t = 0.5 + (length(from_dot) - q.params.x * s) * aa;
            } else if (q.params.w < -0.1) {
                let cell = floor((p + half_size) / (-q.params.w * s));
                t = select(0.0, 1.0, (abs(cell.x + cell.y) % 2.0) > 0.5);
            } else if (q.params.w > 2.5) {
                let dir = vec2<f32>(sin(q.params.x), -cos(q.params.x));
                let from_start = dot(p, dir) + abs(half_size.x * dir.x) + abs(half_size.y * dir.y);
                let band = (q.params.w - 2.0) * s;
                t = select(0.0, 1.0, (floor(from_start / band) % 2.0) > 0.5);
            } else if (q.params.w > 0.5) {
                let scale_rad = select(1.41421356, 1.0, q.params.w > 1.5);
                t = length(p / max(half_size * scale_rad, vec2<f32>(1e-4)));
            } else {
                let dir = vec2<f32>(sin(q.params.x), -cos(q.params.x));
                let len = abs(2.0 * half_size.x * dir.x) + abs(2.0 * half_size.y * dir.y);
                t = dot(p, dir) / max(len, 1e-4) + 0.5;
            }

            let tc = clamp(t, 0.0, 1.0);
            let a = vec4<f32>(q.background.rgb * q.background.a, q.background.a);
            let b = vec4<f32>(q.border_color.rgb * q.border_color.a, q.border_color.a);
            return mix(a, b, tc) * (coverage * q.params.y);
        }

        let corner = corner_radius(q, p, half_size, s);
        let spread = q.border_color.z * s;
        let box_half = max(half_size - vec2<f32>(spread), vec2<f32>(0.0));
        let bp = p + q.border_color.xy * s;
        let box_corner = max(corner - spread, 0.0);
        let inside = clamp(0.5 - rounded_box_sdf(bp, box_half, min(box_corner, min(box_half.x, box_half.y))) * aa, 0.0, 1.0);
        if (inside >= 1.0) { discard; }
        let sigma = q.params.x * s;
        let a_raw = select(box_shadow(p, half_size, sigma, corner), clamp(0.5 - rounded_box_sdf(p, half_size, corner) * aa, 0.0, 1.0), sigma < 0.05);
        let a = a_raw * (1.0 - inside) * q.background.a * q.params.y;
        if (a <= 0.0) { discard; }
        return vec4<f32>(q.background.rgb * a, a);
    }

    // KindImage (3)
    if (q.params.z > 2.5) {
        let half_size = q.bounds.zw * s * 0.5;
        let p = at - (q.bounds.xy * s + half_size);
        let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
        if (coverage <= 0.0) { discard; }
        let t = (at - q.bounds.xy * s) / max(q.bounds.zw * s, vec2<f32>(1.0));
        let uv = q.border_color.xy + t * q.border_color.zw;
        var c: vec4<f32>;
        if (q.params.w > 0.0) {
            c = image_sample_sharp(q.border_color, uv, q.bounds.zw * s * q.params.w / q.border_color.zw);
        } else {
            c = image_sample(q.border_color, uv);
        }

        return c * (coverage * q.params.y * q.background.a);
    }

    // KindGlyph (1) & KindColorGlyph (2)
    if (q.params.z > 0.5) {
        if (q.params.w != 0.0 || ti != 0u) {
            let uv_local = (at - q.bounds.xy * s) / max(q.bounds.zw * s, vec2<f32>(1.0));
            if (any(uv_local < vec2<f32>(0.0)) || any(uv_local > vec2<f32>(1.0))) { discard; }
            if (q.params.z > 1.5) {
                let dims = vec2<f32>(textureDimensions(color_atlas));
                let c = textureSampleLevel(color_atlas, linear_sampler, (q.radii.xy + uv_local * q.radii.zw) / dims, 0.0).bgra * (q.background.a * q.params.y);
                if (c.a <= 0.0) { discard; }
                return c;
            }
            let dims = vec2<f32>(textureDimensions(gray_atlas));
            let a = textureSampleLevel(gray_atlas, linear_sampler, (q.radii.xy + uv_local * q.radii.zw) / dims, 0.0).r * q.background.a * q.params.y;
            if (a <= 0.0) { discard; }
            return vec4<f32>(q.background.rgb * a, a);
        }

        let local_coord = clamp(
            vec2<i32>(in.position.xy) - vec2<i32>(round(globals.origin)) - vec2<i32>(round(q.bounds.xy * s)),
            vec2<i32>(0),
            vec2<i32>(q.radii.zw) - vec2<i32>(1));
        if (q.params.z > 1.5) {
            let c = textureLoad(color_atlas, vec2<i32>(q.radii.xy) + local_coord, 0).bgra * (q.background.a * q.params.y);
            if (c.a <= 0.0) { discard; }
            return c;
        }
        let a = textureLoad(gray_atlas, vec2<i32>(q.radii.xy) + local_coord, 0).r * q.background.a * q.params.y;
        if (a <= 0.0) { discard; }
        return vec4<f32>(q.background.rgb * a, a);
    }

    // KindRect (0)
    let half_size = q.bounds.zw * s * 0.5;
    let p = at - (q.bounds.xy * s + half_size);
    let r = corner_radius(q, p, half_size, s);
    let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, r) * aa, 0.0, 1.0);
    if (coverage <= 0.0) { discard; }

    var color = vec4<f32>(q.background.rgb * q.background.a, q.background.a);
    if (q.params.w > 0.5) {
        let bt = sided_border(q, p, half_size, r, s, aa);
        let border = vec4<f32>(q.border_color.rgb * q.border_color.a, q.border_color.a) * bt;
        color = border + color * (1.0 - border.a);
        return color * (coverage * q.params.y);
    }

    let bw = q.params.x * s;
    if (bw > 0.0) {
        let inner = rounded_box_sdf(p, half_size - vec2<f32>(bw), max(r - bw, 0.0));
        let bt = clamp(0.5 + inner * aa, 0.0, 1.0);
        let border = vec4<f32>(q.border_color.rgb * q.border_color.a, q.border_color.a) * bt;
        color = border + color * (1.0 - border.a);
    }
    return color * (coverage * q.params.y);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    if (all(in.local >= in.plain_area.xy) && all(in.local <= in.plain_area.zw)) {
        return in.plain_color;
    }

    let color = shade(in);
    let q = quads[in.instance];
    if (all(q.clip_radii == vec4<f32>(0.0))) {
        return color;
    }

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
    if (coverage <= 0.0) { discard; }
    return color * coverage;
}
`;

export class CushtyWebRuntime {
    constructor(canvas) {
        this.canvas = canvas;
        this.device = null;
        this.context = null;
        this.format = "bgra8unorm";
        this.adapterName = "WebGPU";
        this.pipeline = null;
        this.blurPipeline = null;
        this.globalsBuffer = null;
        this.globalsBuffer2 = null;
        this.blurUniformBufA = null;
        this.blurUniformBufB = null;
        this.blurUniformBufC = null;
        this.quadBuffer = null;
        this.quadCapacity = 0;
        this.transformBuffer = null;
        this.transformCapacity = 0;
        this.glassBuffer = null;
        this.glassCapacity = 0;
        this.liquidBuffer = null;
        this.liquidCapacity = 0;
        this.grayAtlas = null;
        this.grayAtlasSize = 0;
        this.colorAtlas = null;
        this.colorAtlasSize = 0;
        this.imageAtlas = null;
        this.imageAtlasSize = 0;
        this.sceneTex = null;
        this.blurHalfA = null;
        this.blurHalfB = null;
        this.backdropTex = null;
        this.offscreenW = 0;
        this.offscreenH = 0;
        this.sampler = null;
        this.bindGroup = null;
        this.bindGroup2 = null;
        this.bindGroupDirty = true;
        this.webgl = null; // where WebGPU can't start, WebGL 2 draws (cushtyui-webgl.mjs)

        this.textCanvas = typeof OffscreenCanvas !== "undefined"
            ? new OffscreenCanvas(256, 256)
            : document.createElement("canvas");
        this.textCanvas.width = 256;
        this.textCanvas.height = 256;
        this.textCtx = this.textCanvas.getContext("2d", { willReadFrequently: true });
    }

    /** Whether a device is drawing: WebGPU's, or WebGL 2's where WebGPU can't start. */
    get ready() {
        return this.device != null || this.webgl != null;
    }

    async init(pixelWidth, pixelHeight) {
        const adapter = navigator.gpu && !new URLSearchParams(location.search).has("webgl")
            ? await navigator.gpu.requestAdapter()
            : null;
        if (!adapter) {
            return this.initWebGl(pixelWidth, pixelHeight);
        }

        this.adapterName = adapter.info?.description || adapter.info?.device || "WebGPU Adapter";
        this.device = await adapter.requestDevice();
        this.context = this.canvas.getContext("webgpu");
        this.format = navigator.gpu.getPreferredCanvasFormat();

        this.canvas.width = Math.max(1, pixelWidth);
        this.canvas.height = Math.max(1, pixelHeight);
        this.context.configure({
            device: this.device,
            format: this.format,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_DST,
            alphaMode: "premultiplied",
        });

        const quadMod = this.device.createShaderModule({ code: QUAD_WGSL });
        this.pipeline = this.device.createRenderPipeline({
            layout: "auto",
            vertex: { module: quadMod, entryPoint: "vs_main" },
            fragment: {
                module: quadMod,
                entryPoint: "fs_main",
                targets: [{
                    format: this.format,
                    blend: {
                        color: { srcFactor: "one", dstFactor: "one-minus-src-alpha", operation: "add" },
                        alpha: { srcFactor: "one", dstFactor: "one-minus-src-alpha", operation: "add" },
                    },
                }],
            },
            primitive: { topology: "triangle-strip" },
        });

        const blurMod = this.device.createShaderModule({ code: BLUR_WGSL });
        this.blurPipeline = this.device.createRenderPipeline({
            layout: "auto",
            vertex: { module: blurMod, entryPoint: "vs_main" },
            fragment: {
                module: blurMod,
                entryPoint: "fs_main",
                targets: [{ format: this.format }],
            },
            primitive: { topology: "triangle-list" },
        });

        this.globalsBuffer = this.device.createBuffer({ size: 32, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST });
        this.blurUniformPool = [];
        this.sampler = this.device.createSampler({ magFilter: "linear", minFilter: "linear" });

        this.ensureQuadBuffer(512 * 128);
        this.ensureTransformBuffer(64 * 48);
        this.ensureGlassBuffer(16 * 80);
        this.ensureLiquidBuffer(64 * 48);
        this.ensureGrayAtlas(512);
        this.ensureColorAtlas(64);
        this.ensureImageAtlas(256);
        this.ensureOffscreenTargets(this.canvas.width, this.canvas.height);
        return true;
    }

    // WebGL 2 where the browser has no WebGPU, or ?webgl is in the page's address.
    async initWebGl(pixelWidth, pixelHeight) {
        const { WebGl2Renderer } = await import("./cushtyui-webgl.mjs");
        this.webgl = WebGl2Renderer.create(this.canvas);
        if (!this.webgl) {
            return false;
        }

        this.adapterName = this.webgl.adapterName;
        this.format = this.webgl.format;
        this.webgl.resizeSurface(pixelWidth, pixelHeight);
        return true;
    }

    resizeSurface(pixelWidth, pixelHeight) {
        if (this.webgl) {
            this.webgl.resizeSurface(pixelWidth, pixelHeight);
            return;
        }

        this.canvas.width = Math.max(1, pixelWidth);
        this.canvas.height = Math.max(1, pixelHeight);
        this.ensureOffscreenTargets(this.canvas.width, this.canvas.height);
    }

    ensureOffscreenTargets(w, h) {
        const pw = Math.max(1, w);
        const ph = Math.max(1, h);
        if (this.offscreenW === pw && this.offscreenH === ph && this.sceneTex) {
            return;
        }

        this.sceneTex?.destroy();
        this.blurHalfA?.destroy();
        this.blurHalfB?.destroy();
        this.backdropTex?.destroy();
        this.offscreenW = pw;
        this.offscreenH = ph;
        const hw = Math.max(1, Math.ceil(pw / 2));
        const hh = Math.max(1, Math.ceil(ph / 2));

        this.sceneTex = this.device.createTexture({
            size: [pw, ph, 1],
            format: this.format,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_SRC,
        });
        this.blurHalfA = this.device.createTexture({
            size: [hw, hh, 1],
            format: this.format,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
        });
        this.blurHalfB = this.device.createTexture({
            size: [hw, hh, 1],
            format: this.format,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
        });
        this.backdropTex = this.device.createTexture({
            size: [pw, ph, 1],
            format: this.format,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    ensureQuadBuffer(byteLength) {
        const needed = Math.max(128, byteLength);
        if (this.quadCapacity >= needed) { return; }
        this.quadBuffer?.destroy();
        this.quadCapacity = Math.max(needed, this.quadCapacity * 2);
        this.quadBuffer = this.device.createBuffer({ size: this.quadCapacity, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST });
        this.bindGroupDirty = true;
    }

    ensureTransformBuffer(byteLength) {
        const needed = Math.max(48, byteLength);
        if (this.transformCapacity >= needed) { return; }
        this.transformBuffer?.destroy();
        this.transformCapacity = Math.max(needed, this.transformCapacity * 2);
        this.transformBuffer = this.device.createBuffer({ size: this.transformCapacity, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST });
        this.bindGroupDirty = true;
    }

    ensureGlassBuffer(byteLength) {
        const needed = Math.max(80, byteLength);
        if (this.glassCapacity >= needed) { return; }
        this.glassBuffer?.destroy();
        this.glassCapacity = Math.max(needed, this.glassCapacity * 2);
        this.glassBuffer = this.device.createBuffer({ size: this.glassCapacity, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST });
        this.bindGroupDirty = true;
    }

    ensureLiquidBuffer(byteLength) {
        const needed = Math.max(48, byteLength);
        if (this.liquidCapacity >= needed) { return; }
        this.liquidBuffer?.destroy();
        this.liquidCapacity = Math.max(needed, this.liquidCapacity * 2);
        this.liquidBuffer = this.device.createBuffer({ size: this.liquidCapacity, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST });
        this.bindGroupDirty = true;
    }

    ensureGrayAtlas(size) {
        if (this.grayAtlasSize === size && this.grayAtlas) { return; }
        this.grayAtlas?.destroy();
        this.grayAtlasSize = size;
        this.grayAtlas = this.device.createTexture({
            size: [size, size, 1],
            format: "r8unorm",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    ensureColorAtlas(size) {
        if (this.colorAtlasSize === size && this.colorAtlas) { return; }
        this.colorAtlas?.destroy();
        this.colorAtlasSize = size;
        this.colorAtlas = this.device.createTexture({
            size: [size, size, 1],
            format: "rgba8unorm",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    ensureImageAtlas(size) {
        if (this.imageAtlasSize === size && this.imageAtlas) { return; }
        this.imageAtlas?.destroy();
        this.imageAtlasSize = size;
        this.imageAtlas = this.device.createTexture({
            size: [size, size, 1],
            format: "rgba8unorm",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    uploadGrayAtlas(atlasSize, x, y, width, height, pixels) {
        if (this.webgl) {
            this.webgl.uploadGrayAtlas(atlasSize, x, y, width, height, pixels);
            return;
        }

        this.ensureGrayAtlas(atlasSize);
        this.device.queue.writeTexture(
            { texture: this.grayAtlas, origin: { x, y, z: 0 } },
            pixels,
            { bytesPerRow: width, rowsPerImage: height },
            { width, height, depthOrArrayLayers: 1 });
    }

    uploadColorAtlas(atlasSize, x, y, width, height, pixels) {
        if (this.webgl) {
            this.webgl.uploadColorAtlas(atlasSize, x, y, width, height, pixels);
            return;
        }

        this.ensureColorAtlas(atlasSize);
        this.device.queue.writeTexture(
            { texture: this.colorAtlas, origin: { x, y, z: 0 } },
            pixels,
            { bytesPerRow: width * 4, rowsPerImage: height },
            { width, height, depthOrArrayLayers: 1 });
    }

    uploadImageAtlas(atlasSize, x, y, width, height, pixels) {
        if (this.webgl) {
            this.webgl.uploadImageAtlas(atlasSize, x, y, width, height, pixels);
            return;
        }

        this.ensureImageAtlas(atlasSize);
        this.device.queue.writeTexture(
            { texture: this.imageAtlas, origin: { x, y, z: 0 } },
            pixels,
            { bytesPerRow: width * 4, rowsPerImage: height },
            { width, height, depthOrArrayLayers: 1 });
    }

    makeQuadBindGroup(globalsBuf) {
        return this.device.createBindGroup({
            layout: this.pipeline.getBindGroupLayout(0),
            entries: [
                { binding: 0, resource: { buffer: globalsBuf } },
                { binding: 1, resource: { buffer: this.quadBuffer } },
                { binding: 2, resource: { buffer: this.transformBuffer } },
                { binding: 3, resource: this.grayAtlas.createView() },
                { binding: 4, resource: this.colorAtlas.createView() },
                { binding: 5, resource: this.sampler },
                { binding: 6, resource: this.imageAtlas.createView() },
                { binding: 7, resource: { buffer: this.glassBuffer } },
                { binding: 8, resource: { buffer: this.liquidBuffer } },
                { binding: 9, resource: this.backdropTex.createView() },
            ],
        });
    }

    getBlurUniformBuf(index) {
        while (this.blurUniformPool.length <= index) {
            this.blurUniformPool.push(this.device.createBuffer({
                size: 32,
                usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST,
            }));
        }
        return this.blurUniformPool[index];
    }

    runBlurPass(encoder, uniformBuf, srcTex, dstTex, invX, invY, dirX, dirY, sigma, radius, maxU, maxV) {
        this.device.queue.writeBuffer(uniformBuf, 0, new Float32Array([invX, invY, dirX, dirY, sigma, radius, maxU, maxV]));
        const bg = this.device.createBindGroup({
            layout: this.blurPipeline.getBindGroupLayout(0),
            entries: [
                { binding: 0, resource: { buffer: uniformBuf } },
                { binding: 1, resource: srcTex.createView() },
                { binding: 2, resource: this.sampler },
            ],
        });
        const pass = encoder.beginRenderPass({
            colorAttachments: [{ view: dstTex.createView(), loadOp: "clear", storeOp: "store", clearValue: { r: 0, g: 0, b: 0, a: 0 } }],
        });
        pass.setPipeline(this.blurPipeline);
        pass.setBindGroup(0, bg);
        pass.draw(3, 1, 0, 0);
        pass.end();
    }

    drawFrame(
        pixelWidth, pixelHeight, scale, r, g, b, a, quadCount, quadBytes, transformBytes,
        glassCount, glassBytes, liquidCount, liquidBytes, firstGlassQuad) {
        if (this.webgl) {
            this.webgl.drawFrame(
                pixelWidth, pixelHeight, scale, r, g, b, a, quadCount, quadBytes, transformBytes,
                glassCount, glassBytes, liquidCount, liquidBytes, firstGlassQuad);
            return;
        }

        if (!this.device || !this.context) {
            return;
        }

        this.ensureOffscreenTargets(pixelWidth, pixelHeight);
        if (quadBytes.byteLength > 0) {
            this.ensureQuadBuffer(quadBytes.byteLength);
            this.device.queue.writeBuffer(this.quadBuffer, 0, quadBytes);
        }
        if (transformBytes.byteLength > 0) {
            this.ensureTransformBuffer(transformBytes.byteLength);
            this.device.queue.writeBuffer(this.transformBuffer, 0, transformBytes);
        }
        if (glassBytes && glassBytes.byteLength > 0) {
            this.ensureGlassBuffer(glassBytes.byteLength);
            this.device.queue.writeBuffer(this.glassBuffer, 0, glassBytes);
        }
        if (liquidBytes && liquidBytes.byteLength > 0) {
            this.ensureLiquidBuffer(liquidBytes.byteLength);
            this.device.queue.writeBuffer(this.liquidBuffer, 0, liquidBytes);
        }

        if (this.bindGroupDirty) {
            this.bindGroup = this.makeQuadBindGroup(this.globalsBuffer);
            this.bindGroupDirty = false;
        }

        const gBuf = new ArrayBuffer(32);
        const gf = new Float32Array(gBuf);
        const gu = new Uint32Array(gBuf);
        gf[0] = pixelWidth; gf[1] = pixelHeight; gf[2] = scale; gu[3] = 0; gf[4] = 0; gf[5] = 0;
        this.device.queue.writeBuffer(this.globalsBuffer, 0, gBuf);

        const swapTex = this.context.getCurrentTexture();
        const clearColor = { r: r * a, g: g * a, b: b * a, a };
        const encoder = this.device.createCommandEncoder();

        if (firstGlassQuad >= 0 && glassCount > 0 && quadCount > 0) {
            const qf = new Float32Array(quadBytes.buffer, quadBytes.byteOffset, quadCount * 32);
            const glf = new Float32Array(glassBytes.buffer, glassBytes.byteOffset, glassCount * 20);
            const segments = [];
            for (let i = firstGlassQuad; i < quadCount; i++) {
                const base = i * 32;
                const kind = qf[base + 22];
                const gIdx = qf[base + 25] | 0;
                if (!(kind === 6 || (kind === 7 && gIdx >= 0))) {
                    continue;
                }
                const blur = (gIdx >= 0 && gIdx < glassCount) ? glf[gIdx * 20] : 5.0;
                if (segments.length === 0) {
                    segments.push({ start: i, blur });
                    continue;
                }
                const cur = segments[segments.length - 1];
                let split = Math.abs(blur - cur.blur) > 1.0;
                if (!split) {
                    const ax0 = qf[base], ay0 = qf[base + 1];
                    const ax1 = ax0 + qf[base + 2], ay1 = ay0 + qf[base + 3];
                    const aTrans = qf[base + 24] !== 0;
                    for (let j = cur.start; j < i; j++) {
                        const jb = j * 32;
                        const jk = qf[jb + 22];
                        if (jk === 5 && j === i - 1) {
                            continue;
                        }
                        if (aTrans || qf[jb + 24] !== 0) {
                            split = true;
                            break;
                        }
                        const bx0 = qf[jb], by0 = qf[jb + 1];
                        const bx1 = bx0 + qf[jb + 2], by1 = by0 + qf[jb + 3];
                        if (bx1 > ax0 && bx0 < ax1 && by1 > ay0 && by0 < ay1) {
                            split = true;
                            break;
                        }
                    }
                }
                if (split) {
                    segments.push({ start: i, blur });
                }
            }

            const pw = this.offscreenW;
            const ph = this.offscreenH;
            const hw = Math.max(1, Math.ceil(pw / 2));
            const hh = Math.max(1, Math.ceil(ph / 2));
            let cursor = 0;

            for (let sIdx = 0; sIdx < segments.length; sIdx++) {
                const seg = segments[sIdx];
                const segPass = encoder.beginRenderPass({
                    colorAttachments: [{
                        view: this.sceneTex.createView(),
                        loadOp: sIdx === 0 ? "clear" : "load",
                        storeOp: "store",
                        clearValue: clearColor,
                    }],
                });
                if (seg.start > cursor) {
                    segPass.setPipeline(this.pipeline);
                    segPass.setBindGroup(0, this.bindGroup);
                    segPass.draw(4, seg.start - cursor, 0, cursor);
                    cursor = seg.start;
                }
                segPass.end();

                const sigmaHalf = Math.max(0.0, seg.blur * scale * 0.5);
                if (sigmaHalf <= 0.25) {
                    encoder.copyTextureToTexture(
                        { texture: this.sceneTex },
                        { texture: this.backdropTex },
                        { width: pw, height: ph, depthOrArrayLayers: 1 });
                } else {
                    const radius = Math.min(32.0, Math.ceil(sigmaHalf * 2.5));
                    this.runBlurPass(encoder, this.getBlurUniformBuf(sIdx * 3), this.sceneTex, this.blurHalfA,
                        1 / pw, 1 / ph, 0, 0, 0, 0, (pw - 0.5) / pw, (ph - 0.5) / ph);
                    this.runBlurPass(encoder, this.getBlurUniformBuf(sIdx * 3 + 1), this.blurHalfA, this.blurHalfB,
                        1 / hw, 1 / hh, 1, 0, sigmaHalf, radius, (hw - 0.5) / hw, (hh - 0.5) / hh);
                    this.runBlurPass(encoder, this.getBlurUniformBuf(sIdx * 3 + 2), this.blurHalfB, this.backdropTex,
                        1 / pw, 1 / ph, 0, 2, sigmaHalf, radius, (hw - 0.5) / hw, (hh - 0.5) / hh);
                }
            }

            if (quadCount > cursor) {
                const tailPass = encoder.beginRenderPass({
                    colorAttachments: [{
                        view: this.sceneTex.createView(),
                        loadOp: segments.length === 0 ? "clear" : "load",
                        storeOp: "store",
                        clearValue: clearColor,
                    }],
                });
                tailPass.setPipeline(this.pipeline);
                tailPass.setBindGroup(0, this.bindGroup);
                tailPass.draw(4, quadCount - cursor, 0, cursor);
                tailPass.end();
            }

            encoder.copyTextureToTexture(
                { texture: this.sceneTex },
                { texture: swapTex },
                { width: Math.min(pw, swapTex.width), height: Math.min(ph, swapTex.height), depthOrArrayLayers: 1 });
        } else {
            const pass = encoder.beginRenderPass({
                colorAttachments: [{ view: swapTex.createView(), loadOp: "clear", storeOp: "store", clearValue: clearColor }],
            });
            if (quadCount > 0) {
                pass.setPipeline(this.pipeline);
                pass.setBindGroup(0, this.bindGroup);
                pass.draw(4, quadCount, 0, 0);
            }
            pass.end();
        }

        this.device.queue.submit([encoder.finish()]);
    }

    cssFont(fontId, sizePx) {
        const bold = (fontId & 1) !== 0 ? "600 " : "400 ";
        const italic = (fontId & 2) !== 0 ? "italic " : "";
        const family = fontId >= 4
            ? "ui-monospace, SFMono-Regular, Menlo, Consolas, monospace"
            : "Inter, system-ui, -apple-system, Segoe UI, Roboto, sans-serif";
        return `${italic}${bold}${sizePx}px ${family}`;
    }

    measureFont(fontId, sizePx) {
        const ctx = this.textCtx;
        ctx.font = this.cssFont(fontId, sizePx);
        const m = ctx.measureText("Mg");
        const ascent = m.fontBoundingBoxAscent || sizePx * 0.8;
        const descent = m.fontBoundingBoxDescent || sizePx * 0.2;
        const lineGap = Math.max(0, sizePx * 1.2 - (ascent + descent));
        return [ascent, descent, lineGap];
    }

    measureCodepoint(fontId, sizePx, codepoint) {
        const ctx = this.textCtx;
        ctx.font = this.cssFont(fontId, sizePx);
        return ctx.measureText(String.fromCodePoint(codepoint)).width;
    }

    rasterizeCodepoint(fontId, codepoint, pixelSize, subpixelX, outBytes) {
        const ch = String.fromCodePoint(codepoint);
        if (ch.trim().length === 0) {
            return null;
        }

        const ctx = this.textCtx;
        ctx.font = this.cssFont(fontId, pixelSize);
        ctx.textBaseline = "alphabetic";
        const m = ctx.measureText(ch);
        const left = Math.floor(-(m.actualBoundingBoxLeft || 0)) - 1;
        const right = Math.ceil(m.actualBoundingBoxRight || m.width) + 2;
        const top = Math.ceil(m.actualBoundingBoxAscent || pixelSize * 0.85) + 1;
        const bottom = Math.ceil(m.actualBoundingBoxDescent || pixelSize * 0.25) + 1;
        const width = Math.max(1, right - left);
        const height = Math.max(1, top + bottom);

        if (width > this.textCanvas.width || height > this.textCanvas.height) {
            this.textCanvas.width = Math.max(this.textCanvas.width, width + 16);
            this.textCanvas.height = Math.max(this.textCanvas.height, height + 16);
            ctx.font = this.cssFont(fontId, pixelSize);
            ctx.textBaseline = "alphabetic";
        }

        ctx.clearRect(0, 0, width, height);
        ctx.fillStyle = "#ffffff";
        ctx.fillText(ch, -left + subpixelX, top);

        const img = ctx.getImageData(0, 0, width, height).data;
        const count = width * height;
        for (let i = 0; i < count; i++) {
            outBytes[i] = img[(i << 2) + 3];
        }

        return [width, height, left, top, 0];
    }
}

// Semantic state bits (CushtyUI.SemanticState).
const S_FOCUSABLE = 2;
const S_CHECKED = 4;
const S_PLACEHOLDER = 64;
const S_DISABLED = 128;
const S_BUSY = 256;
const S_INVALID = 512;
const S_SELECTED = 16384;
const S_EXPANDED = 32768;
const S_EXPANDABLE = 65536;
const S_MIXED = 262144;
const S_MODAL = 524288;

// Actions sent back (CushtyUI.Web.SemanticAction).
export const SemanticAction = Object.freeze({
    Focus: 0, Activate: 1, SetValue: 2, ReplaceText: 3, Select: 4, Expand: 5, Collapse: 6, ScrollIntoView: 7,
});

const CHECKABLE = new Set(["checkbox", "switch", "radio", "menuitemcheckbox"]);
const SELECTABLE = new Set(["tab", "option", "row", "treeitem", "gridcell"]);
const POPUP = new Set(["combobox", "menuitem", "button"]);

/**
 * The app's semantic tree as hidden DOM elements over the canvas (CushtyUI.Web.WebSemantics on the C# side), for the
 * browser's accessibility tree: each element keeps its DOM node while it lives, so the browser, a screen reader and
 * its place in the page are kept across changes, and only what changed is touched. The elements take no pointer
 * input (the canvas does) and draw nothing; the DOM focus follows the app's, and what the DOM is asked to do (a
 * click, a focus, a value set) goes back through `act(action, id, number, start, end, text)`.
 */
export class SemanticsMirror {
    constructor(canvas, callbacks) {
        this.canvas = canvas;
        this.act = callbacks.act;
        this.textEditing = callbacks.textEditing ?? (() => {});
        this.textInput = callbacks.textInput ?? (() => {});
        this.isOwnInput = callbacks.isOwnInput ?? (() => false);
        this.elements = new Map();
        this.focus = -1;
        this.focusing = false;
        this.composing = false;

        const layer = document.createElement("div");
        layer.setAttribute("data-cushtyui-semantics", "");
        layer.style.cssText = "position:fixed;left:0;top:0;width:0;height:0;overflow:visible;"
            + "pointer-events:none;z-index:0;";
        canvas.after(layer);
        this.layer = layer;

        // What appears and should be said without moving there (toasts, status, alerts).
        this.polite = this.liveRegion("polite");
        this.assertive = this.liveRegion("assertive");

        layer.addEventListener("click", (e) => {
            const el = this.owner(e.target);
            if (el) {
                e.preventDefault();
                this.act(SemanticAction.Activate, el._gid, 0, 0, 0, "");
            }
        });
        layer.addEventListener("focusin", (e) => {
            const el = this.owner(e.target);
            if (el && !this.focusing && el._gid !== this.focus) {
                this.act(SemanticAction.Focus, el._gid, 0, 0, 0, "");
            }
        });
        layer.addEventListener("input", (e) => this.onInput(e));
        layer.addEventListener("compositionstart", () => { this.composing = true; });
        layer.addEventListener("compositionupdate", (e) => {
            const text = e.data ?? "";
            this.textEditing(text, text.length);
        });
        layer.addEventListener("compositionend", (e) => {
            this.composing = false;
            this.textEditing("", 0);
            const el = this.owner(e.target);
            if (e.data) {
                this.textInput(e.data);
            }
            if (el) {
                el._model = el.value;
            }
        });
        document.addEventListener("selectionchange", () => this.onSelectionChange());
        this.place();
        new ResizeObserver(() => this.place()).observe(canvas);
        window.addEventListener("scroll", () => this.place(), { passive: true });
    }

    liveRegion(politeness) {
        const region = document.createElement("div");
        region.setAttribute("aria-live", politeness);
        region.setAttribute("aria-atomic", "true");
        region.style.cssText = "position:fixed;left:0;top:0;width:1px;height:1px;overflow:hidden;"
            + "clip-path:inset(50%);white-space:nowrap;";
        this.layer.after(region);
        return region;
    }

    // The layer sits over the canvas, in its logical px.
    place() {
        const r = this.canvas.getBoundingClientRect();
        this.layer.style.left = `${r.left}px`;
        this.layer.style.top = `${r.top}px`;
    }

    owner(target) {
        let el = target;
        while (el && el !== this.layer) {
            if (el._gid !== undefined) {
                return el;
            }
            el = el.parentNode;
        }
        return null;
    }

    /** Whether an element is one of the mirror's text fields (what typing goes into while it has the focus). */
    isTextTarget(el) {
        return !!el && el._gid !== undefined && el._text === true;
    }

    /** Focuses the mirrored text field the app has focused, if there is one; true when it did. */
    focusTextTarget() {
        const el = this.elements.get(this.focus);
        if (!el || !el._text) {
            return false;
        }
        this.focusing = true;
        el.focus({ preventScroll: true });
        this.focusing = false;
        return document.activeElement === el;
    }

    create(tag) {
        let el;
        switch (tag) {
            case "input":
            case "password":
                el = document.createElement("input");
                el.type = tag === "password" ? "password" : "text";
                el.setAttribute("autocomplete", "off");
                el.setAttribute("spellcheck", "false");
                el._text = true;
                break;
            case "textarea":
                el = document.createElement("textarea");
                el.setAttribute("spellcheck", "false");
                el._text = true;
                break;
            case "range":
                el = document.createElement("input");
                el.type = "range";
                break;
            case "span":
                el = document.createElement("span");
                break;
            default:
                el = document.createElement("div");
                break;
        }
        el._tag = tag;
        el.style.cssText = "position:absolute;margin:0;padding:0;border:0;opacity:0;overflow:hidden;"
            + "white-space:pre;font:12px sans-serif;color:transparent;background:transparent;outline:none;"
            + "caret-color:transparent;box-sizing:border-box;appearance:none;";
        return el;
    }

    /** Applies the changes the app sent (removed elements, changed nodes, the order, announcements and the focus). */
    update(json) {
        const changes = JSON.parse(json);
        for (const id of changes.removed ?? []) {
            const el = this.elements.get(id);
            if (el) {
                el.remove();
                this.elements.delete(id);
            }
        }

        for (const node of changes.nodes ?? []) {
            let el = this.elements.get(node.i);
            if (el && el._tag !== node.t) {
                // A role that needs another kind of element: it is made again, its children moved over.
                const made = this.create(node.t);
                while (el.firstChild) {
                    made.appendChild(el.firstChild);
                }
                el.replaceWith(made);
                el = made;
                this.elements.set(node.i, el);
            }
            if (!el) {
                el = this.create(node.t);
                this.elements.set(node.i, el);
            }
            el._gid = node.i;
            this.describe(el, node);
            el._x = node.x ?? 0;
            el._y = node.y ?? 0;
            el._w = node.w ?? 0;
            el._h = node.h ?? 0;
        }

        if (changes.order) {
            this.arrange(changes.order);
        }

        for (const node of changes.nodes ?? []) {
            const el = this.elements.get(node.i);
            if (el) {
                this.position(el);
            }
        }

        for (const said of changes.announce ?? []) {
            const region = said.assertive ? this.assertive : this.polite;
            region.textContent = "";
            setTimeout(() => { region.textContent = said.text; }, 50);
        }

        if (changes.focus !== undefined) {
            this.focus = changes.focus;
        }
        this.followFocus();
    }

    // Each element in its parent, in the tree's order. An element already in place isn't touched, so the DOM changes
    // (and the browser re-reads) only where the structure did.
    arrange(order) {
        const last = new Map();
        for (let i = 0; i < order.length; i += 2) {
            const el = this.elements.get(order[i]);
            if (!el) {
                continue;
            }
            const parentId = order[i + 1];
            const parent = parentId < 0 ? this.layer : (this.elements.get(parentId) ?? this.layer);
            const before = last.get(parent) ?? null;
            const wanted = before ? before.nextSibling : parent.firstChild;
            if (el.parentNode !== parent || wanted !== el) {
                parent.insertBefore(el, wanted);
            }
            last.set(parent, el);
        }
    }

    describe(el, node) {
        const role = node.r ?? null;
        if (role) {
            el.setAttribute("role", role);
        } else {
            el.removeAttribute("role");
        }

        const state = node.s ?? 0;
        const name = node.n ?? "";
        if (node.t === "span") {
            if (el.firstChild?.nodeType !== Node.TEXT_NODE || el.firstChild.data !== name) {
                // Text: its words are its content, read in browse mode.
                const text = el.firstChild?.nodeType === Node.TEXT_NODE ? el.firstChild : null;
                if (text) {
                    text.data = name;
                } else {
                    el.insertBefore(document.createTextNode(name), el.firstChild);
                }
            }
        } else if (el._text) {
            // A field's name is its label, or its placeholder while empty.
            const placeholder = (state & S_PLACEHOLDER) !== 0;
            setAttr(el, "aria-label", placeholder ? null : (name || null));
            setAttr(el, "placeholder", placeholder ? name : null);
        } else {
            setAttr(el, "aria-label", name || null);
        }

        setAttr(el, "aria-description", node.d || null);
        setAttr(el, "lang", node.lg || null);
        setAttr(el, "aria-level", node.l ? String(node.l) : null);
        setAttr(el, "aria-disabled", (state & S_DISABLED) ? "true" : null);
        setAttr(el, "aria-invalid", (state & S_INVALID) ? "true" : null);
        setAttr(el, "aria-busy", (state & S_BUSY) ? "true" : null);
        setAttr(el, "aria-modal", (state & S_MODAL) ? "true" : null);

        const checkable = role ? CHECKABLE.has(role) : false;
        const checked = (state & S_MIXED) ? "mixed" : ((state & S_CHECKED) ? "true" : "false");
        setAttr(el, "aria-checked", checkable ? checked : null);
        const selectable = role ? SELECTABLE.has(role) : false;
        setAttr(el, "aria-selected", selectable ? ((state & S_SELECTED) ? "true" : "false") : null);
        const expandable = (state & S_EXPANDABLE) !== 0 || node.p === true;
        setAttr(el, "aria-expanded", expandable ? ((state & S_EXPANDED) ? "true" : "false") : null);
        const popup = (state & S_EXPANDABLE) !== 0 && role && POPUP.has(role);
        setAttr(el, "aria-haspopup", popup ? (role === "combobox" ? "listbox" : "menu") : null);
        el._focusable = (state & S_FOCUSABLE) !== 0;
        setAttr(el, "tabindex", el._focusable || el._gid === this.focus ? "-1" : null);

        if (node.lo !== undefined) {
            const number = node.nu ?? null;
            if (node.t === "range") {
                el.min = String(node.lo ?? 0);
                el.max = String(node.hi ?? 100);
                el.step = node.st ? String(node.st) : "any";
                if (number !== null) {
                    el.value = String(number);
                }
            } else {
                setAttr(el, "aria-valuemin", node.lo !== null ? String(node.lo) : null);
                setAttr(el, "aria-valuemax", node.hi !== null ? String(node.hi) : null);
                setAttr(el, "aria-valuenow", number !== null ? String(number) : null);
            }
            const text = node.v ?? null;
            setAttr(el, "aria-valuetext", text !== null && text !== String(number) ? text : null);
        }

        if (el._text) {
            const value = (state & S_PLACEHOLDER) ? "" : (node.v ?? "");
            if (!this.composing && el.value !== value) {
                el.value = value;
            }
            if (!this.composing) {
                el._model = value;
            }
            if (node.c !== undefined) {
                el._caret = node.c;
                el._anchor = node.a ?? node.c;
                this.showSelection(el);
            }
        }
    }

    showSelection(el) {
        if (document.activeElement !== el || el._caret === undefined || this.composing) {
            return;
        }
        const start = Math.min(el._anchor, el._caret);
        const end = Math.max(el._anchor, el._caret);
        if (el.selectionStart !== start || el.selectionEnd !== end) {
            el.setSelectionRange(start, end, el._caret < el._anchor ? "backward" : "forward");
        }
        el._sel = [el.selectionStart, el.selectionEnd];
    }

    // Absolute positions inside the parent element (which is itself positioned), from window coordinates.
    position(el) {
        const parent = el.parentNode;
        const px = parent && parent._gid !== undefined ? parent._x : 0;
        const py = parent && parent._gid !== undefined ? parent._y : 0;
        el.style.left = `${el._x - px}px`;
        el.style.top = `${el._y - py}px`;
        el.style.width = `${Math.max(1, el._w)}px`;
        el.style.height = `${Math.max(1, el._h)}px`;
    }

    /** Elements that moved: per element a little-endian int id and four floats (x, y, width, height). */
    move(bytes) {
        const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
        const moved = [];
        for (let at = 0; at + 20 <= bytes.byteLength; at += 20) {
            const el = this.elements.get(view.getInt32(at, true));
            if (!el) {
                continue;
            }
            el._x = view.getFloat32(at + 4, true);
            el._y = view.getFloat32(at + 8, true);
            el._w = view.getFloat32(at + 12, true);
            el._h = view.getFloat32(at + 16, true);
            moved.push(el);
        }
        for (const el of moved) {
            this.position(el);
            for (const child of el.children) {
                if (child._gid !== undefined) {
                    this.position(child);
                }
            }
        }
    }

    // The DOM focus follows the app's while the page's focus is the app's (the canvas, the body, or the mirror).
    followFocus() {
        const active = document.activeElement;
        const ours = !active || active === document.body || active === this.canvas
            || this.layer.contains(active) || this.isOwnInput(active);
        if (!ours) {
            return;
        }
        if (this.focus < 0) {
            if (this.layer.contains(active)) {
                this.focusing = true;
                active.blur();
                this.focusing = false;
            }
            return;
        }
        const el = this.elements.get(this.focus);
        if (!el || active === el) {
            return;
        }
        el.setAttribute("tabindex", "-1");
        this.focusing = true;
        el.focus({ preventScroll: true });
        this.focusing = false;
        if (el._text) {
            this.showSelection(el);
        }
    }

    onInput(e) {
        const el = this.owner(e.target);
        if (!el) {
            return;
        }
        if (el._tag === "range") {
            this.act(SemanticAction.SetValue, el._gid, el.valueAsNumber, 0, 0, "");
            return;
        }
        if (!el._text || this.composing || e.isComposing) {
            return;
        }
        const type = e.inputType ?? "";
        if (type.includes("Composition")) {
            return;
        }
        // Keys that edit (deleting, undo, a new line) reach the app as keys: the browser's own edit is undone.
        if (type.startsWith("delete") || type.startsWith("history") || type.startsWith("format")
            || type === "insertLineBreak" || type === "insertParagraph" || type === "insertFromPaste") {
            el.value = el._model ?? "";
            return;
        }
        // Typing, and a value set by a screen reader or a script: the characters that changed, as one edit.
        const was = el._model ?? "";
        const now = el.value;
        let start = 0;
        while (start < was.length && start < now.length && was[start] === now[start]) {
            start++;
        }
        let suffix = 0;
        while (suffix < was.length - start && suffix < now.length - start
            && was[was.length - 1 - suffix] === now[now.length - 1 - suffix]) {
            suffix++;
        }
        el._model = now;
        el._sel = [el.selectionStart, el.selectionEnd];
        this.act(SemanticAction.ReplaceText, el._gid, 0, start, was.length - suffix,
            now.slice(start, now.length - suffix));
    }

    onSelectionChange() {
        const el = document.activeElement;
        if (!this.isTextTarget(el) || this.composing || el.selectionStart === null) {
            return;
        }
        const sel = [el.selectionStart, el.selectionEnd];
        if (el._sel && el._sel[0] === sel[0] && el._sel[1] === sel[1]) {
            return;
        }
        el._sel = sel;
        const backward = el.selectionDirection === "backward";
        const anchor = backward ? sel[1] : sel[0];
        const caret = backward ? sel[0] : sel[1];
        this.act(SemanticAction.Select, el._gid, 0, anchor, caret, "");
    }
}

function setAttr(el, name, value) {
    if (value === null || value === undefined) {
        if (el.hasAttribute(name)) {
            el.removeAttribute(name);
        }
    } else if (el.getAttribute(name) !== value) {
        el.setAttribute(name, value);
    }
}
