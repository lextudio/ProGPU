// Algorithm: Draw filled rectangles with a linear gradient through the coverage of vector_fs_main and the shared gradient functions of RegisteredMaterialCommon.wgsl, without the branches of the other shapes and brushes.
// Time complexity: O(1) per vertex; a fragment reads the gradient's stops up to its position.
// Space complexity: O(1) per invocation; the vertices carry the brush and its two stops, so that only a fragment of a gradient with more stops reads storage.
// Comes after RegisteredMaterialCommon.wgsl. Same vertex buffer and group 0 as Vector.wgsl. Only for draws without a mask that
// are blended with straight alpha; the general shader takes the others and computes the same pixels.
struct Uniforms {
    projection: mat4x4<f32>,
    mvp: mat4x4<f32>,
    view: mat4x4<f32>,
    canvasSize: vec2<f32>,
    dpiScale: f32,
    pad0: f32,
    renderOrigin: vec2<f32>,
    pad1: vec2<f32>,
};

@group(0) @binding(0) var<uniform> uniforms: Uniforms;
@group(0) @binding(1) var<storage, read> brushes: array<Brush>;
@group(0) @binding(2) var<storage, read> gradientStops: array<GradientStop>;

struct VertexInput {
    @location(0) position: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) texCoord: vec2<f32>,
    @location(3) brushIndex: f32,
    @location(4) shapeSize: vec2<f32>,
    @location(5) cornerRadius: f32,
    @location(6) strokeThickness: f32,
    @location(7) shapeType: f32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) texCoord: vec2<f32>,
    @location(1) @interpolate(flat) centerAndSize: vec4<f32>,
    @location(2) @interpolate(flat) gradientStartAndVector: vec4<f32>,
    @location(3) @interpolate(flat) coordinateTransform0: vec4<f32>,
    @location(4) @interpolate(flat) coordinateTransform1: vec4<f32>,
    // brush index, stop count, spread method, 1 for an aliased edge
    @location(5) @interpolate(flat) options: vec4<u32>,
    @location(6) @interpolate(flat) firstColor: vec4<f32>,
    @location(7) @interpolate(flat) lastColor: vec4<f32>,
    @location(8) @interpolate(flat) opacity: f32,
    @location(9) @interpolate(flat) colorInterpolationMode: u32,
};

@vertex
fn vs_gradient_rect(input: VertexInput) -> VertexOutput {
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }

    var position = input.position;
    if (encodedShapeType >= 195.0) {
        position = (uniforms.mvp * vec4<f32>(position, 0.0, 1.0)).xy;
    } else if (encodedShapeType >= 95.0) {
        position = (uniforms.view * vec4<f32>(position, 0.0, 1.0)).xy;
    }

    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(position, 0.0, 1.0);
    output.texCoord = input.texCoord;
    output.centerAndSize = vec4<f32>(input.color.xy, input.shapeSize);

    let brush = u32(round(input.brushIndex));
    let gradientStart = brushes[brush].gradientStart;
    let gradVec = brushes[brush].gradientEnd - gradientStart;
    output.gradientStartAndVector = vec4<f32>(gradientStart, gradVec);
    let stopCount = brushes[brush].stopCount;
    let stopOffset = brushes[brush].stopOffset;
    // The fourth components carry the offsets of the first two stops.
    output.coordinateTransform0 = vec4<f32>(brushes[brush].coordinateTransform0.xyz, 0.0);
    output.coordinateTransform1 = vec4<f32>(brushes[brush].coordinateTransform1.xyz, 1.0);
    output.options = vec4<u32>(brush, stopCount, brushes[brush].spreadMethod, select(0u, 1u, aliasedEdge));
    output.opacity = brushes[brush].opacity;
    output.colorInterpolationMode = brushes[brush].colorInterpolationMode;
    if (stopCount == 2u) {
        output.firstColor = gradientStops[stopOffset].color;
        output.lastColor = gradientStops[stopOffset + 1u].color;
        output.coordinateTransform0.w = gradientStops[stopOffset].offset;
        output.coordinateTransform1.w = gradientStops[stopOffset + 1u].offset;
    }
    return output;
}

@fragment
fn fs_gradient_rect(input: VertexOutput) -> @location(0) vec4<f32> {
    let texDx = dpdx(input.texCoord);
    let texDy = dpdy(input.texCoord);
    let edgeDistance = abs(input.texCoord) - input.centerAndSize.zw * 0.5;
    let edgeWidth = max(
        vec2<f32>(
            select(length(vec2<f32>(texDx.x, texDy.x)), abs(texDx.x), texDy.x == 0.0),
            select(length(vec2<f32>(texDx.y, texDy.y)), abs(texDy.y), texDx.y == 0.0)),
        vec2<f32>(0.0001));
    let antialiasedCoverage = vec2<f32>(1.0) - smoothstep(
        -0.5 * edgeWidth,
        0.5 * edgeWidth,
        edgeDistance);
    let aliasedCoverage = select(
        vec2<f32>(0.0),
        vec2<f32>(1.0),
        edgeDistance <= vec2<f32>(0.0));
    let coverage = select(antialiasedCoverage, aliasedCoverage, input.options.w != 0u);
    let shapeAlpha = coverage.x * coverage.y;
    if (shapeAlpha <= 0.0) {
        discard;
    }

    let p = vec3<f32>(input.centerAndSize.xy + input.texCoord, 1.0);
    let brushCoord = vec2<f32>(
        dot(p, input.coordinateTransform0.xyz),
        dot(p, input.coordinateTransform1.xyz));
    let gradVec = input.gradientStartAndVector.zw;
    let lenSq = dot(gradVec, gradVec);
    var t: f32 = 0.0;
    if (lenSq > 0.0001) {
        t = dot(brushCoord - input.gradientStartAndVector.xy, gradVec) / lenSq;
    }

    let spreadMethod = input.options.z & 0x3fffffffu;
    if (spreadMethod == 3u && (t < 0.0 || t > 1.0)) {
        return vec4<f32>(0.0);
    }
    t = apply_gradient_spread(t, spreadMethod);
    var color: vec4<f32>;
    if (input.options.y == 2u && (input.options.z & 0x40000000u) == 0u) {
        // sample_gradient_color and interpolate_gradient_color for the two stops of the vertices
        let firstOffset = input.coordinateTransform0.w;
        let lastOffset = input.coordinateTransform1.w;
        color = input.lastColor;
        if (t < lastOffset) {
            let factor = clamp((t - firstOffset) / max(lastOffset - firstOffset, 0.0001), 0.0, 1.0);
            if (input.colorInterpolationMode == 1u) {
                let linearColor = mix(srgb_to_linear_color(input.firstColor), srgb_to_linear_color(input.lastColor), factor);
                color = vec4<f32>(linear_to_srgb_color(linearColor), mix(input.firstColor.a, input.lastColor.a, factor));
            } else {
                color = mix(input.firstColor, input.lastColor, factor);
            }
        }
    } else {
        color = sample_gradient_color(brushes[input.options.x], t);
    }
    return vec4<f32>(color.rgb, color.a * input.opacity * shapeAlpha);
}
