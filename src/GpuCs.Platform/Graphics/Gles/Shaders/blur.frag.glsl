#version 300 es
// Made by translate.py from blur.hlsl; run it again after a change there, rather than edit this.
// sha256 f19992a64b2fcc3f535338427eb432e94ff7706766430bb0c58ee337b2c7d035
precision highp float;
precision highp int;
precision highp sampler2D;
precision highp sampler2DArray;

// Into the window (x = 1) the y axis is GL's, up from the bottom; into a texture (x = 0) the rows are drawn top
// down, so a texel's row is its y as D3D's and Vulkan's are. y is the target's height.
uniform vec2 gles_window;

vec4 window_position(vec4 position) {
    return vec4(position.x, gles_window.x > 0.5 ? position.y : -position.y, position.zw);
}

vec4 frag_position() {
    float y = gles_window.x > 0.5 ? gles_window.y - gl_FragCoord.y : gl_FragCoord.y;
    return vec4(gl_FragCoord.x, y, gl_FragCoord.zw);
}

ivec2 data_texel(uint index) {
    return ivec2(int(index % 1024u), int(index / 1024u));
}

float hlsl_fmod(float a, float b) {
    return a - b * trunc(a / b);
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
