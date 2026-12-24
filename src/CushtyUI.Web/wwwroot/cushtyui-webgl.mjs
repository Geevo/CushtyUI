// WebGL 2, where the browser has no WebGPU: the same GLSL ES 3.00 programs the desktop OpenGL ES renderer compiles,
// made from the shaders' HLSL (cushtyui-gles-shaders.mjs). Loaded only when WebGPU can't start.
//
// What WebGL 2 lacks and how it's drawn without it:
// - storage buffers: the quads, transforms, glasses and liquids go in RGBA32F textures 1024 texels wide, a struct's
//   float4 fields a texel each, read with texelFetch;
// - a base instance: the first quad of a draw is a uniform (globals.first_quad);
// - BGRA textures and swizzles: the colour atlas, BGRA as the app writes it, is turned to RGBA as it's uploaded;
// - half-float targets without EXT_color_buffer_float: the blurs are drawn into RGBA8 instead.
// Textures are drawn top down, as D3D's and Vulkan's are; the canvas, GL's, bottom up: the programs turn their y
// over when drawing into it (gles_window), and a frame with glass, drawn into a texture, is copied in turned over.

import { GLES_BLUR_FRAG, GLES_BLUR_VERT, GLES_QUAD_FRAG, GLES_QUAD_VERT } from "./cushtyui-gles-shaders.mjs";

const DATA_WIDTH = 1024;
const QUAD_BYTES = 128;
const QUAD_FLOATS = QUAD_BYTES / 4;
const GLASS_FLOATS = 80 / 4;
const MAX_BLUR_RADIUS = 48;
const KIND_SHADOW = 5;
const KIND_GLASS = 6;
const KIND_LIQUID = 7;

// Texture units, as the desktop renderer binds them.
const ATLAS_UNIT = 0;
const COLOR_ATLAS_UNIT = 1;
const IMAGE_ATLAS_UNIT = 2;
const BACKDROP_UNIT = 3;
const LAYER_UNIT = 4;
const QUADS_UNIT = 5;
const TRANSFORMS_UNIT = 6;
const GLASSES_UNIT = 7;
const LIQUIDS_UNIT = 8;

export class WebGl2Renderer {
    static create(canvas) {
        const gl = canvas.getContext("webgl2", {
            alpha: true,
            premultipliedAlpha: true,
            antialias: false,
            depth: false,
            stencil: false,
        });
        return gl ? new WebGl2Renderer(canvas, gl) : null;
    }

    constructor(canvas, gl) {
        this.canvas = canvas;
        this.gl = gl;
        const info = gl.getExtension("WEBGL_debug_renderer_info");
        const renderer = info ? gl.getParameter(info.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
        this.adapterName = `${renderer} via WebGL 2`;
        this.format = "rgba8unorm";
        this.backdropFormat = gl.getExtension("EXT_color_buffer_float") ? gl.RGBA16F : gl.RGBA8;

        this.quadProgram = this.makeProgram("quad", GLES_QUAD_VERT, GLES_QUAD_FRAG);
        this.blurProgram = this.makeProgram("blur", GLES_BLUR_VERT, GLES_BLUR_FRAG);
        const quad = (name) => gl.getUniformLocation(this.quadProgram, name);
        this.quadUniforms = {
            viewport: quad("globals.viewport"),
            scale: quad("globals.scale"),
            firstQuad: quad("globals.first_quad"),
            origin: quad("globals.origin"),
            window: quad("gles_window"),
        };
        gl.useProgram(this.quadProgram);
        const units = [
            ["atlas", ATLAS_UNIT], ["color_atlas", COLOR_ATLAS_UNIT], ["image_atlas", IMAGE_ATLAS_UNIT],
            ["backdrop", BACKDROP_UNIT], ["layer_tex", LAYER_UNIT], ["quads", QUADS_UNIT],
            ["transforms", TRANSFORMS_UNIT], ["glasses", GLASSES_UNIT], ["liquids", LIQUIDS_UNIT],
        ];
        for (const [name, unit] of units) {
            gl.uniform1i(quad(name), unit);
        }

        const blur = (name) => gl.getUniformLocation(this.blurProgram, name);
        this.blurUniforms = {
            inverseSource: blur("pass_data.inv_src"),
            direction: blur("pass_data.dir"),
            sigma: blur("pass_data.sigma"),
            radius: blur("pass_data.radius"),
            maxUv: blur("pass_data.max_uv"),
            window: blur("gles_window"),
        };
        gl.useProgram(this.blurProgram);
        gl.uniform1i(blur("src"), 0);

        this.nearest = this.makeSampler(gl.NEAREST);
        this.linear = this.makeSampler(gl.LINEAR);
        this.vertexArray = gl.createVertexArray();

        this.atlases = {
            gray: { texture: null, size: 0, format: gl.R8, upload: gl.RED },
            color: { texture: null, size: 0, format: gl.RGBA8, upload: gl.RGBA },
            image: { texture: null, size: 0, format: gl.RGBA8, upload: gl.RGBA },
        };
        this.ensureAtlas(this.atlases.gray, 512);
        this.ensureAtlas(this.atlases.color, 64);
        this.ensureAtlas(this.atlases.image, 256);
        this.swapped = new Uint8Array(0);

        this.data = {
            quads: { texture: null, capacity: 0, texels: QUAD_BYTES / 16 },
            transforms: { texture: null, capacity: 0, texels: 48 / 16 },
            glasses: { texture: null, capacity: 0, texels: 80 / 16 },
            liquids: { texture: null, capacity: 0, texels: 48 / 16 },
        };
        this.aligned = new Float32Array(0);

        // A layer is drawn in place on the web (its opacity folded into its quads): nothing is read from this.
        this.noLayer = this.makeTexture(1, 1, gl.RGBA8);
        this.targetWidth = 0;
        this.targetHeight = 0;
    }

    makeProgram(name, vertexSource, fragmentSource) {
        const gl = this.gl;
        const program = gl.createProgram();
        gl.attachShader(program, this.compile(name, gl.VERTEX_SHADER, vertexSource));
        gl.attachShader(program, this.compile(name, gl.FRAGMENT_SHADER, fragmentSource));
        gl.linkProgram(program);
        if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
            throw new Error(`WebGL 2 couldn't link the ${name} program: ${gl.getProgramInfoLog(program)}`);
        }

        return program;
    }

    compile(name, stage, source) {
        const gl = this.gl;
        const shader = gl.createShader(stage);
        gl.shaderSource(shader, source);
        gl.compileShader(shader);
        if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
            throw new Error(`WebGL 2 couldn't compile the ${name} shader: ${gl.getShaderInfoLog(shader)}`);
        }

        return shader;
    }

    makeSampler(filter) {
        const gl = this.gl;
        const sampler = gl.createSampler();
        gl.samplerParameteri(sampler, gl.TEXTURE_MIN_FILTER, filter);
        gl.samplerParameteri(sampler, gl.TEXTURE_MAG_FILTER, filter);
        gl.samplerParameteri(sampler, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.samplerParameteri(sampler, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        gl.samplerParameteri(sampler, gl.TEXTURE_WRAP_R, gl.CLAMP_TO_EDGE);
        return sampler;
    }

    makeTexture(width, height, format) {
        const gl = this.gl;
        const texture = gl.createTexture();
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, texture);
        gl.texStorage2D(gl.TEXTURE_2D, 1, format, width, height);
        return texture;
    }

    // A texture to draw into, with its framebuffer; layers > 0 makes an array, a framebuffer for each layer.
    makeTarget(width, height, format, layers = 0) {
        const gl = this.gl;
        const texture = gl.createTexture();
        const kind = layers > 0 ? gl.TEXTURE_2D_ARRAY : gl.TEXTURE_2D;
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(kind, texture);
        if (layers > 0) {
            gl.texStorage3D(kind, 1, format, width, height, layers);
        } else {
            gl.texStorage2D(kind, 1, format, width, height);
        }

        const framebuffers = [];
        for (let layer = 0; layer < Math.max(1, layers); layer++) {
            const framebuffer = gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
            if (layers > 0) {
                gl.framebufferTextureLayer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, texture, 0, layer);
            } else {
                gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
            }

            framebuffers.push(framebuffer);
        }

        gl.bindFramebuffer(gl.FRAMEBUFFER, null);
        return { texture, framebuffers, width, height };
    }

    releaseTarget(target) {
        if (!target) {
            return;
        }

        for (const framebuffer of target.framebuffers) {
            this.gl.deleteFramebuffer(framebuffer);
        }

        this.gl.deleteTexture(target.texture);
    }

    resizeSurface(pixelWidth, pixelHeight) {
        this.canvas.width = Math.max(1, pixelWidth);
        this.canvas.height = Math.max(1, pixelHeight);
    }

    // The scene drawn into a texture for glass to read, and the blurs' textures, at half its size.
    ensureTargets(width, height) {
        if (this.targetWidth === width && this.targetHeight === height) {
            return;
        }

        for (const target of [this.scene, this.half, this.blurredX, this.backdrop]) {
            this.releaseTarget(target);
        }

        const gl = this.gl;
        const halfWidth = Math.ceil(width / 2);
        const halfHeight = Math.ceil(height / 2);
        this.scene = this.makeTarget(width, height, gl.RGBA8);
        this.half = this.makeTarget(halfWidth, halfHeight, this.backdropFormat);
        this.blurredX = this.makeTarget(halfWidth, halfHeight, this.backdropFormat);
        this.backdrop = this.makeTarget(halfWidth, halfHeight, this.backdropFormat, 1);
        this.targetWidth = width;
        this.targetHeight = height;
    }

    ensureAtlas(atlas, size) {
        if (atlas.size === size && atlas.texture) {
            return;
        }

        this.gl.deleteTexture(atlas.texture);
        atlas.texture = this.makeTexture(size, size, atlas.format);
        atlas.size = size;
    }

    uploadAtlas(atlas, size, x, y, width, height, pixels) {
        const gl = this.gl;
        this.ensureAtlas(atlas, size);
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, atlas.texture);
        gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
        gl.texSubImage2D(gl.TEXTURE_2D, 0, x, y, width, height, atlas.upload, gl.UNSIGNED_BYTE, pixels);
    }

    uploadGrayAtlas(size, x, y, width, height, pixels) {
        this.uploadAtlas(this.atlases.gray, size, x, y, width, height, pixels);
    }

    uploadColorAtlas(size, x, y, width, height, pixels) {
        if (this.swapped.length < pixels.length) {
            this.swapped = new Uint8Array(pixels.length);
        }

        const rgba = this.swapped.subarray(0, pixels.length);
        for (let i = 0; i < pixels.length; i += 4) {
            rgba[i] = pixels[i + 2];
            rgba[i + 1] = pixels[i + 1];
            rgba[i + 2] = pixels[i];
            rgba[i + 3] = pixels[i + 3];
        }

        this.uploadAtlas(this.atlases.color, size, x, y, width, height, rgba);
    }

    uploadImageAtlas(size, x, y, width, height, pixels) {
        this.uploadAtlas(this.atlases.image, size, x, y, width, height, pixels);
    }

    // The items' bytes into their texture, made bigger (doubling) when they don't fit: whole rows, then the rest.
    uploadData(data, bytes, count) {
        if (count === 0) {
            return;
        }

        const gl = this.gl;
        if (count > data.capacity) {
            let capacity = Math.max(16, data.capacity);
            while (capacity < count) {
                capacity *= 2;
            }

            gl.deleteTexture(data.texture);
            const rows = Math.ceil((capacity * data.texels) / DATA_WIDTH);
            data.texture = this.makeTexture(DATA_WIDTH, rows, gl.RGBA32F);
            data.capacity = capacity;
        }

        const floats = this.floatsOf(bytes);
        const texels = count * data.texels;
        const rows = Math.floor(texels / DATA_WIDTH);
        const rest = texels - rows * DATA_WIDTH;
        gl.activeTexture(gl.TEXTURE0);
        gl.bindTexture(gl.TEXTURE_2D, data.texture);
        gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
        if (rows > 0) {
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, DATA_WIDTH, rows, gl.RGBA, gl.FLOAT, floats, 0);
        }

        if (rest > 0) {
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, rows, rest, 1, gl.RGBA, gl.FLOAT, floats, rows * DATA_WIDTH * 4);
        }
    }

    floatsOf(bytes) {
        if (bytes.byteOffset % 4 === 0) {
            return new Float32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength / 4);
        }

        if (this.aligned.length * 4 < bytes.byteLength) {
            this.aligned = new Float32Array(bytes.byteLength / 4);
        }

        new Uint8Array(this.aligned.buffer).set(bytes);
        return this.aligned.subarray(0, bytes.byteLength / 4);
    }

    bind(unit, texture, sampler, kind) {
        const gl = this.gl;
        gl.activeTexture(gl.TEXTURE0 + unit);
        gl.bindTexture(kind ?? gl.TEXTURE_2D, texture);
        gl.bindSampler(unit, sampler);
    }

    // Quads first to end into the canvas (framebuffer null) or a texture, scaled and turned over for the canvas.
    drawQuads(framebuffer, width, height, scale, first, end) {
        if (end <= first) {
            return;
        }

        const gl = this.gl;
        const toCanvas = framebuffer === null;
        gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
        gl.viewport(0, 0, width, height);
        gl.useProgram(this.quadProgram);
        gl.enable(gl.BLEND);
        gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
        const uniforms = this.quadUniforms;
        gl.uniform2f(uniforms.viewport, width, height);
        gl.uniform1f(uniforms.scale, scale);
        gl.uniform1ui(uniforms.firstQuad, first);
        gl.uniform2f(uniforms.origin, 0, 0);
        gl.uniform2f(uniforms.window, toCanvas ? 1 : 0, height);
        this.bind(ATLAS_UNIT, this.atlases.gray.texture, this.nearest);
        this.bind(COLOR_ATLAS_UNIT, this.atlases.color.texture, this.nearest);
        this.bind(IMAGE_ATLAS_UNIT, this.atlases.image.texture, this.nearest);
        this.bind(BACKDROP_UNIT, this.backdrop.texture, this.linear, gl.TEXTURE_2D_ARRAY);
        this.bind(LAYER_UNIT, this.noLayer, this.nearest);
        this.bind(QUADS_UNIT, this.data.quads.texture, this.nearest);
        this.bind(TRANSFORMS_UNIT, this.data.transforms.texture, this.nearest);
        this.bind(GLASSES_UNIT, this.data.glasses.texture, this.nearest);
        this.bind(LIQUIDS_UNIT, this.data.liquids.texture, this.nearest);
        gl.bindVertexArray(this.vertexArray);
        gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, end - first);
    }

    blurPass(target, source, sourceWidth, sourceHeight, usedWidth, usedHeight, dirX, dirY, sigma, radius) {
        const gl = this.gl;
        gl.bindFramebuffer(gl.FRAMEBUFFER, target.framebuffers[0]);
        gl.viewport(0, 0, target.width, target.height);
        gl.useProgram(this.blurProgram);
        gl.disable(gl.BLEND);
        const uniforms = this.blurUniforms;
        gl.uniform2f(uniforms.inverseSource, 1 / sourceWidth, 1 / sourceHeight);
        gl.uniform2f(uniforms.direction, dirX, dirY);
        gl.uniform1f(uniforms.sigma, sigma);
        gl.uniform1f(uniforms.radius, radius);
        gl.uniform2f(uniforms.maxUv, (usedWidth - 0.5) / sourceWidth, (usedHeight - 0.5) / sourceHeight);
        gl.uniform2f(uniforms.window, 0, target.height);
        this.bind(0, source.texture, this.linear);
        gl.bindVertexArray(this.vertexArray);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
    }

    // What is drawn so far, halved, then blurred across and down into the backdrop glass reads.
    blurBackdrop(width, height, sigma, radius) {
        const halfWidth = this.half.width;
        const halfHeight = this.half.height;
        this.blurPass(this.half, this.scene, width, height, width, height, 0, 0, 0, 0);
        this.blurPass(this.blurredX, this.half, halfWidth, halfHeight, halfWidth, halfHeight, 1, 0, sigma, radius);
        this.blurPass(this.backdrop, this.blurredX, halfWidth, halfHeight, halfWidth, halfHeight, 0, 1, sigma, radius);
    }

    clear(framebuffer, r, g, b, a) {
        const gl = this.gl;
        gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
        gl.disable(gl.SCISSOR_TEST);
        gl.clearColor(r * a, g * a, b * a, a);
        gl.clear(gl.COLOR_BUFFER_BIT);
    }

    drawFrame(
        pixelWidth, pixelHeight, scale, r, g, b, a, quadCount, quadBytes, transformBytes,
        glassCount, glassBytes, liquidCount, liquidBytes, firstGlassQuad) {
        const gl = this.gl;
        const width = Math.max(1, pixelWidth);
        const height = Math.max(1, pixelHeight);
        this.ensureTargets(width, height);
        this.uploadData(this.data.quads, quadBytes, quadCount);
        this.uploadData(this.data.transforms, transformBytes, transformBytes.byteLength / 48);
        this.uploadData(this.data.glasses, glassBytes, glassCount);
        this.uploadData(this.data.liquids, liquidBytes, liquidCount);
        for (const data of Object.values(this.data)) {
            if (!data.texture) {
                this.uploadData(data, new Uint8Array(data.texels * 16), 1);
            }
        }

        const segments = firstGlassQuad >= 0 && glassCount > 0 && quadCount > 0
            ? backdropSegments(quadBytes, quadCount, glassBytes, glassCount, firstGlassQuad)
            : [];
        if (segments.length === 0) {
            this.clear(null, r, g, b, a);
            this.drawQuads(null, width, height, scale, 0, quadCount);
            return;
        }

        // Glass reads what is under it: the frame is drawn into a texture, blurred before each run of glass, and
        // copied into the canvas at the end.
        const scene = this.scene.framebuffers[0];
        this.clear(scene, r, g, b, a);
        let drawn = 0;
        for (const segment of segments) {
            this.drawQuads(scene, width, height, scale, drawn, segment.start);
            drawn = segment.start;
            const sigma = Math.max(0.75, (segment.blur * scale) / 2);
            this.blurBackdrop(width, height, sigma, Math.min(MAX_BLUR_RADIUS, Math.ceil(3 * sigma)));
        }

        this.drawQuads(scene, width, height, scale, drawn, quadCount);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, scene);
        gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
        gl.blitFramebuffer(0, 0, width, height, 0, height, width, 0, gl.COLOR_BUFFER_BIT, gl.NEAREST);
        gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    }
}

// Where the glass starts runs that each read a fresh backdrop: a glass joins the run before it unless something
// drawn since that run began overlaps it, and with the larger blur of the two (the glass's blur, its lens's x).
function backdropSegments(quadBytes, quadCount, glassBytes, glassCount, firstGlassQuad) {
    const quads = new Float32Array(quadBytes.buffer, quadBytes.byteOffset, quadCount * QUAD_FLOATS);
    const glasses = new Float32Array(glassBytes.buffer, glassBytes.byteOffset, glassCount * GLASS_FLOATS);
    const kindAt = (quad) => quads[quad * QUAD_FLOATS + 22];
    const glassAt = (quad) => quads[quad * QUAD_FLOATS + 25] | 0;
    const transformed = (quad) => quads[quad * QUAD_FLOATS + 24] !== 0;
    const segments = [];
    for (let quad = firstGlassQuad; quad < quadCount; quad++) {
        const kind = kindAt(quad);
        const glass = glassAt(quad);
        if (!(kind === KIND_GLASS || (kind === KIND_LIQUID && glass >= 0)) || glass >= glassCount) {
            continue;
        }

        const blur = glasses[glass * GLASS_FLOATS];
        const current = segments[segments.length - 1];
        if (current && !breaksRun(quads, current.start, quad, transformed)) {
            current.blur = Math.max(current.blur, blur);
            continue;
        }

        segments.push({ start: quad, blur });
    }

    return segments;
}

function breaksRun(quads, start, quad, transformed) {
    const base = quad * QUAD_FLOATS;
    const x0 = quads[base];
    const y0 = quads[base + 1];
    const x1 = x0 + quads[base + 2];
    const y1 = y0 + quads[base + 3];
    for (let other = start; other < quad; other++) {
        if (other === quad - 1 && quads[other * QUAD_FLOATS + 22] === KIND_SHADOW) {
            continue; // the glass's own shadow
        }

        if (transformed(quad) || transformed(other)) {
            return true;
        }

        const otherBase = other * QUAD_FLOATS;
        const otherX0 = quads[otherBase];
        const otherY0 = quads[otherBase + 1];
        const otherX1 = otherX0 + quads[otherBase + 2];
        const otherY1 = otherY0 + quads[otherBase + 3];
        if (otherX1 > x0 && otherX0 < x1 && otherY1 > y0 && otherY0 < y1) {
            return true;
        }
    }

    return false;
}
