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
