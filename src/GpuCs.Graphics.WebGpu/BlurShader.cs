namespace GpuCs.Graphics.WebGpu;

internal static class BlurShader
{
    // Passes that make a glass backdrop: halve the size (one bilinear tap at the corner four texels share is
    // their exact average), then a separable Gaussian along x and along y. Each draw is one triangle over the
    // target, cut to the region under glass by the scissor; its parameters are passes[instance].
    public const string Source = """
struct Pass {
    inv_src: vec2f, // 1 / source size in texels
    dir: vec2f,     // blur direction (one texel along x or y); unused when halving
    sigma: f32,     // Gaussian sigma in texels; 0 = halve the size
    radius: f32,    // taps each side
    max_uv: vec2f,  // the middle of the last texel that is the window's: the texture may be bigger
};

@group(0) @binding(0) var src: texture_2d<f32>;
@group(0) @binding(1) var samp: sampler;
@group(0) @binding(2) var<storage, read> passes: array<Pass>;

struct VsOut {
    @builtin(position) position: vec4f,
    @location(0) @interpolate(flat) pass_index: u32,
};

@vertex
fn vs_main(@builtin(vertex_index) vi: u32, @builtin(instance_index) ii: u32) -> VsOut {
    let uv = vec2f(f32((vi << 1u) & 2u), f32(vi & 2u));
    var out: VsOut;
    out.position = vec4f(uv * 2.0 - 1.0, 0.0, 1.0);
    out.pass_index = ii;
    return out;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4f {
    let p = passes[in.pass_index];
    if (p.sigma <= 0.0) {
        return textureSampleLevel(src, samp, min(in.position.xy * 2.0 * p.inv_src, p.max_uv), 0.0);
    }

    let uv = in.position.xy * p.inv_src;
    let step = p.dir * p.inv_src;
    let k = -0.5 / (p.sigma * p.sigma);
    var sum = textureSampleLevel(src, samp, min(uv, p.max_uv), 0.0);
    var total = 1.0;
    // Pairs of taps in one bilinear read each, at the weighted point between them.
    for (var i = 1.0; i <= p.radius; i += 2.0) {
        let w0 = exp(i * i * k);
        let w1 = exp((i + 1.0) * (i + 1.0) * k);
        let w = w0 + w1;
        let o = (i * w0 + (i + 1.0) * w1) / w;
        sum += (textureSampleLevel(src, samp, min(uv + step * o, p.max_uv), 0.0)
            + textureSampleLevel(src, samp, min(uv - step * o, p.max_uv), 0.0)) * w;
        total += 2.0 * w;
    }

    return sum / total;
}

""";
}
