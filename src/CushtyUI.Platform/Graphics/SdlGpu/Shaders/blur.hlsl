// Passes that make a glass backdrop: halve the size (one bilinear tap at the corner four texels share is
// their exact average), then a separable Gaussian along x and along y. Each draw is one triangle over the
// target, cut to the region under glass by the scissor; its parameters are pushed as fragment uniform slot 0.

struct BlurPass {
    float2 inv_src; // 1 / source size in texels
    float2 dir;     // blur direction (one texel along x or y); unused when halving
    float sigma;    // Gaussian sigma in texels; 0 = halve the size
    float radius;   // taps each side
    float2 max_uv;  // the middle of the last texel that is the window's: the texture may be bigger
};

struct VsOut {
    float4 position : SV_Position;
};

#ifdef VERTEX

VsOut vs_main(uint vi : SV_VertexID) {
    float2 uv = float2(float((vi << 1u) & 2u), float(vi & 2u));
    VsOut output;
    output.position = float4(uv * 2.0 - 1.0, 0.0, 1.0);
    return output;
}

#endif // VERTEX

#ifdef __spirv__
#define VK_BIND(b, s) [[vk::binding(b, s)]]
#define VK_COMBINED(b, s) [[vk::combinedImageSampler]][[vk::binding(b, s)]]
#else
#define VK_BIND(b, s)
#define VK_COMBINED(b, s)
#endif

#ifdef FRAGMENT

VK_BIND(0, 3)
cbuffer PassBuf : register(b0, space3) {
    BlurPass pass_data;
};

VK_COMBINED(0, 2) Texture2D<float4> src : register(t0, space2);
VK_COMBINED(0, 2) SamplerState samp : register(s0, space2);

float4 fs_main(VsOut input) : SV_Target0 {
    BlurPass p = pass_data;
    if (p.sigma <= 0.0) {
        return src.SampleLevel(samp, min(input.position.xy * 2.0 * p.inv_src, p.max_uv), 0.0);
    }

    float2 uv = input.position.xy * p.inv_src;
    float2 step_uv = p.dir * p.inv_src;
    float k = -0.5 / (p.sigma * p.sigma);
    float4 sum = src.SampleLevel(samp, min(uv, p.max_uv), 0.0);
    float total = 1.0;
    for (float i = 1.0; i <= p.radius; i += 2.0) {
        float w0 = exp(i * i * k);
        float w1 = exp((i + 1.0) * (i + 1.0) * k);
        float w = w0 + w1;
        float o = (i * w0 + (i + 1.0) * w1) / w;
        sum += (src.SampleLevel(samp, min(uv + step_uv * o, p.max_uv), 0.0)
            + src.SampleLevel(samp, min(uv - step_uv * o, p.max_uv), 0.0)) * w;
        total += 2.0 * w;
    }

    return sum / total;
}

#endif // FRAGMENT
