// Provider-agnostic WebGPU + Canvas2D + DOM host for gpu-cs (GpuCs.Web).
// Works with any WASM provider (.NET 10 browser-wasm [JSImport], NetWasm.Sdk, NativeAOT-LLVM, etc.).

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
    params: vec4<f32>,     // borderWidth (sided: top), opacity, kind (0..10), glyphScale / borderLine
    extra: vec4<f32>,      // transform, glass (sided: right), liquidStart (sided: bottom), liquidCount (sided: left)
    clip_radii: vec4<f32>,
};

struct Transform {
    linear_part: vec4<f32>,
    translation: vec4<f32>,
    screen_clip: vec4<f32>,
};

struct VsOut {
    @builtin(position) position: vec4<f32>,
    @location(0) pixel: vec2<f32>,
    @location(1) @interpolate(flat) instance: u32,
    @location(2) local: vec2<f32>,
};

@group(0) @binding(0) var<uniform> globals: Globals;
@group(0) @binding(1) var<storage, read> quads: array<Quad>;
@group(0) @binding(2) var<storage, read> transforms: array<Transform>;
@group(0) @binding(3) var gray_atlas: texture_2d<f32>;
@group(0) @binding(4) var color_atlas: texture_2d<f32>;
@group(0) @binding(5) var linear_sampler: sampler;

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
    if (sweep >= tau || angle <= sweep) {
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

    // KindArc (10)
    if (q.params.z > 9.5) {
        return shade_arc(q, at, aa, s);
    }

    // KindLayer (9) - offscreen layer compositing not yet enabled in WebGPU pass
    if (q.params.z > 8.5) {
        discard;
    }

    // KindPlot (8)
    if (q.params.z > 7.5) {
        let a_pt = q.radii.xy * s;
        let b_pt = q.radii.zw * s;
        let ab = b_pt - a_pt;
        let ab_len2 = max(dot(ab, ab), 1e-4);
        let t_seg = clamp(dot(at - a_pt, ab) / ab_len2, 0.0, 1.0);
        let d_line = length(at - (a_pt + ab * t_seg)) - max(q.params.x * s * 0.5, 0.5);
        let line_cov = clamp(0.5 - d_line * aa, 0.0, 1.0);
        let line_a = q.background.a * line_cov * q.params.y;
        if (line_a > 0.0) {
            return vec4<f32>(q.background.rgb * line_a, line_a);
        }
        discard;
    }

    // KindGlass (6) / KindLiquid (7): translucent frosted tint + border fallback
    if (q.params.z > 5.5) {
        let half_size = q.bounds.zw * s * 0.5;
        let p = at - (q.bounds.xy * s + half_size);
        let r = corner_radius(q, p, half_size, s);
        let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, r) * aa, 0.0, 1.0);
        if (coverage <= 0.0) {
            discard;
        }
        let alpha = max(q.background.a, 0.25);
        var color = vec4<f32>(q.background.rgb * alpha, alpha);
        let bw = q.params.x * s;
        if (bw > 0.0) {
            let inner = rounded_box_sdf(p, half_size - vec2<f32>(bw), max(r - bw, 0.0));
            let bt = clamp(0.5 + inner * aa, 0.0, 1.0);
            let border = vec4<f32>(q.border_color.rgb * q.border_color.a, q.border_color.a) * bt;
            color = border + color * (1.0 - border.a);
        }
        return color * (coverage * q.params.y);
    }

    // KindGradient (5) and KindShadow (4)
    if (q.params.z > 3.5) {
        let half_size = q.bounds.zw * s * 0.5;
        let p = at - (q.bounds.xy * s + half_size);
        if (q.params.z > 4.5) {
            let coverage = clamp(0.5 - rounded_box_sdf(p, half_size, corner_radius(q, p, half_size, s)) * aa, 0.0, 1.0);
            if (coverage <= 0.0) {
                discard;
            }

            var t: f32;
            if (q.params.w < -0.1) {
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
            let c = mix(a, b, tc);
            return c * (coverage * q.params.y);
        }

        // KindShadow (4)
        let corner = corner_radius(q, p, half_size, s);
        let spread = q.border_color.z * s;
        let box_half = max(half_size - vec2<f32>(spread), vec2<f32>(0.0));
        let bp = p + q.border_color.xy * s;
        let box_corner = max(corner - spread, 0.0);
        let inside = clamp(0.5 - rounded_box_sdf(bp, box_half, min(box_corner, min(box_half.x, box_half.y))) * aa, 0.0, 1.0);
        if (inside >= 1.0) {
            discard;
        }
        let sigma = q.params.x * s;
        let a_raw = select(box_shadow(p, half_size, sigma, corner), clamp(0.5 - rounded_box_sdf(p, half_size, corner) * aa, 0.0, 1.0), sigma < 0.05);
        let a = a_raw * (1.0 - inside) * q.background.a * q.params.y;
        if (a <= 0.0) {
            discard;
        }
        return vec4<f32>(q.background.rgb * a, a);
    }

    // KindImage (3) - placeholder until image atlas upload is wired
    if (q.params.z > 2.5) {
        discard;
    }

    // KindGlyph (1) & KindColorGlyph (2)
    if (q.params.z > 0.5) {
        if (q.params.w != 0.0 || ti != 0u) {
            let uv_local = (at - q.bounds.xy * s) / max(q.bounds.zw * s, vec2<f32>(1.0));
            if (any(uv_local < vec2<f32>(0.0)) || any(uv_local > vec2<f32>(1.0))) {
                discard;
            }
            if (q.params.z > 1.5) {
                let dims = vec2<f32>(textureDimensions(color_atlas));
                let tex = textureSampleLevel(color_atlas, linear_sampler, (q.radii.xy + uv_local * q.radii.zw) / dims, 0.0).bgra;
                let c = tex * (q.background.a * q.params.y);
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
    if (coverage <= 0.0) {
        discard;
    }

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
    if (coverage <= 0.0) {
        discard;
    }
    return color * coverage;
}
`;

export class GpuCsWebRuntime {
    constructor(canvas) {
        this.canvas = canvas;
        this.device = null;
        this.context = null;
        this.format = "bgra8unorm";
        this.adapterName = "WebGPU";
        this.pipeline = null;
        this.globalsBuffer = null;
        this.quadBuffer = null;
        this.quadCapacity = 0;
        this.transformBuffer = null;
        this.transformCapacity = 0;
        this.grayAtlas = null;
        this.grayAtlasSize = 0;
        this.colorAtlas = null;
        this.colorAtlasSize = 0;
        this.sampler = null;
        this.bindGroup = null;
        this.bindGroupDirty = true;

        // OffscreenCanvas for zero-bloat browser text shaping & glyph rasterization
        this.textCanvas = typeof OffscreenCanvas !== "undefined"
            ? new OffscreenCanvas(256, 256)
            : document.createElement("canvas");
        this.textCanvas.width = 256;
        this.textCanvas.height = 256;
        this.textCtx = this.textCanvas.getContext("2d", { willReadFrequently: true });
    }

    async init(pixelWidth, pixelHeight) {
        if (!navigator.gpu) {
            return false;
        }

        const adapter = await navigator.gpu.requestAdapter();
        if (!adapter) {
            return false;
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
            alphaMode: "premultiplied",
        });

        const module = this.device.createShaderModule({ code: QUAD_WGSL });
        this.pipeline = this.device.createRenderPipeline({
            layout: "auto",
            vertex: { module, entryPoint: "vs_main" },
            fragment: {
                module,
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

        this.globalsBuffer = this.device.createBuffer({
            size: 32,
            usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST,
        });
        this.sampler = this.device.createSampler({ magFilter: "linear", minFilter: "linear" });
        this.ensureQuadBuffer(512 * 128);
        this.ensureTransformBuffer(64 * 48);
        this.ensureGrayAtlas(512);
        this.ensureColorAtlas(64);
        return true;
    }

    resizeSurface(pixelWidth, pixelHeight) {
        this.canvas.width = Math.max(1, pixelWidth);
        this.canvas.height = Math.max(1, pixelHeight);
    }

    ensureQuadBuffer(byteLength) {
        const needed = Math.max(128, byteLength);
        if (this.quadCapacity >= needed) {
            return;
        }

        this.quadBuffer?.destroy();
        this.quadCapacity = Math.max(needed, this.quadCapacity * 2);
        this.quadBuffer = this.device.createBuffer({
            size: this.quadCapacity,
            usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    ensureTransformBuffer(byteLength) {
        const needed = Math.max(48, byteLength);
        if (this.transformCapacity >= needed) {
            return;
        }

        this.transformBuffer?.destroy();
        this.transformCapacity = Math.max(needed, this.transformCapacity * 2);
        this.transformBuffer = this.device.createBuffer({
            size: this.transformCapacity,
            usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    ensureGrayAtlas(size) {
        if (this.grayAtlasSize === size && this.grayAtlas) {
            return;
        }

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
        if (this.colorAtlasSize === size && this.colorAtlas) {
            return;
        }

        this.colorAtlas?.destroy();
        this.colorAtlasSize = size;
        this.colorAtlas = this.device.createTexture({
            size: [size, size, 1],
            format: "rgba8unorm",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        this.bindGroupDirty = true;
    }

    uploadGrayAtlas(atlasSize, x, y, width, height, pixels) {
        this.ensureGrayAtlas(atlasSize);
        this.device.queue.writeTexture(
            { texture: this.grayAtlas, origin: { x, y, z: 0 } },
            pixels,
            { bytesPerRow: width, rowsPerImage: height },
            { width, height, depthOrArrayLayers: 1 });
    }

    uploadColorAtlas(atlasSize, x, y, width, height, pixels) {
        this.ensureColorAtlas(atlasSize);
        this.device.queue.writeTexture(
            { texture: this.colorAtlas, origin: { x, y, z: 0 } },
            pixels,
            { bytesPerRow: width * 4, rowsPerImage: height },
            { width, height, depthOrArrayLayers: 1 });
    }

    drawFrame(pixelWidth, pixelHeight, scale, r, g, b, a, quadCount, quadBytes, transformBytes) {
        if (!this.device || !this.context) {
            return;
        }

        const globals = new Float32Array([pixelWidth, pixelHeight, scale, 0, 0, 0, 0, 0]);
        this.device.queue.writeBuffer(this.globalsBuffer, 0, globals);

        if (quadBytes.byteLength > 0) {
            this.ensureQuadBuffer(quadBytes.byteLength);
            this.device.queue.writeBuffer(this.quadBuffer, 0, quadBytes);
        }

        if (transformBytes.byteLength > 0) {
            this.ensureTransformBuffer(transformBytes.byteLength);
            this.device.queue.writeBuffer(this.transformBuffer, 0, transformBytes);
        }

        if (this.bindGroupDirty) {
            this.bindGroup = this.device.createBindGroup({
                layout: this.pipeline.getBindGroupLayout(0),
                entries: [
                    { binding: 0, resource: { buffer: this.globalsBuffer } },
                    { binding: 1, resource: { buffer: this.quadBuffer } },
                    { binding: 2, resource: { buffer: this.transformBuffer } },
                    { binding: 3, resource: this.grayAtlas.createView() },
                    { binding: 4, resource: this.colorAtlas.createView() },
                    { binding: 5, resource: this.sampler },
                ],
            });
            this.bindGroupDirty = false;
        }

        const encoder = this.device.createCommandEncoder();
        const pass = encoder.beginRenderPass({
            colorAttachments: [{
                view: this.context.getCurrentTexture().createView(),
                loadOp: "clear",
                storeOp: "store",
                clearValue: { r: r * a, g: g * a, b: b * a, a },
            }],
        });

        if (quadCount > 0) {
            pass.setPipeline(this.pipeline);
            pass.setBindGroup(0, this.bindGroup);
            pass.draw(4, quadCount, 0, 0);
        }

        pass.end();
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
