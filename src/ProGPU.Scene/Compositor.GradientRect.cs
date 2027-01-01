using System.Numerics;
using System.Runtime.CompilerServices;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    // After the variants of the general vector shader, which begin at 3.
    private const byte GradientRectPipelineKind = 3 + (byte)VectorShaderFeatures.All + 1;

    // A batch of its own costs a draw call and a change of the pipeline, which a small rectangle does not earn back.
    internal float MinimumGradientRectArea { get; set; } = 128f * 128f;

    // A large linear gradient without a stroke. The general shader draws the batch where a mask or the blend mode needs it; its parts
    // that such a rectangle uses are in every variant, so NoteVectorFeatures has nothing to add for it.
    private bool UsesGradientRectPipeline(in RenderCommand command, in Matrix4x4 transform)
    {
        if (ActiveCompilationContext != null || command.Brush is not LinearGradientBrush) return false;
        if (_currentBatchType == BatchType.GradientRect) return true;
        float scale = MathF.Abs(transform.M11 * transform.M22 - transform.M12 * transform.M21);
        return command.Rect.Width * command.Rect.Height * scale >= MinimumGradientRectArea;
    }

    // For tests: whether the last frame had a batch of such rectangles.
    internal bool DrawsGradientRects => _drawCalls.Exists(static drawCall => drawCall.IsGradientRect);

    private RenderPipeline* GetGradientRectPipeline(GpuBlendMode blendMode, bool isOffscreen)
    {
        isOffscreen = RequiresSeparateOffscreenPipeline(isOffscreen, DrawCallType.Vector);
        var key = new PipelineSelectionKey(DrawCallType.Vector, GradientRectPipelineKind, blendMode, isOffscreen, null, GpuTextureAlphaMode.Straight, false);
        if (_selectedPipelines.TryGetValue(key, out nint selected)) return (RenderPipeline*)selected;

        var shaderModule = _pipelineCache.GetOrCreateShader("VectorGradientRect", Shaders.VectorGradientRectShader, "VectorGradientRectShader");
        VertexAttribute* attributes = stackalloc VertexAttribute[8]
        {
            new() { Format = VertexFormat.Float32x2, Offset = 0, ShaderLocation = 0 },
            new() { Format = VertexFormat.Float32x4, Offset = 8, ShaderLocation = 1 },
            new() { Format = VertexFormat.Float32x2, Offset = 24, ShaderLocation = 2 },
            new() { Format = VertexFormat.Float32, Offset = 32, ShaderLocation = 3 },
            new() { Format = VertexFormat.Float32x2, Offset = 36, ShaderLocation = 4 },
            new() { Format = VertexFormat.Float32, Offset = 44, ShaderLocation = 5 },
            new() { Format = VertexFormat.Float32, Offset = 48, ShaderLocation = 6 },
            new() { Format = VertexFormat.Float32, Offset = 52, ShaderLocation = 7 }
        };
        ReadOnlySpan<VertexBufferLayout> layouts =
        [
            new()
            {
                ArrayStride = (uint)Unsafe.SizeOf<VectorVertex>(),
                StepMode = VertexStepMode.Vertex,
                AttributeCount = 8,
                Attributes = attributes
            }
        ];
        var pipeline = _pipelineCache.GetOrCreateRenderPipeline(
            $"VectorGradientRect_{(isOffscreen ? "Offscreen_" : string.Empty)}{blendMode}",
            shaderModule,
            layouts,
            "vs_gradient_rect",
            "fs_gradient_rect",
            RenderFormat,
            PrimitiveTopology.TriangleList,
            enableBlend: true,
            enableDepthStencil: false,
            sampleCount: isOffscreen ? 1u : Options.PrimarySampleCount,
            blendMode: blendMode,
            pipelineLayout: isOffscreen ? _vectorPipelineLayoutOffscreen : _vectorPipelineLayout,
            sourceAlphaMode: GetPipelineSourceAlphaMode(DrawCallType.Vector, blendMode, GpuTextureAlphaMode.Straight, writesOpacityMask: false));
        _selectedPipelines[key] = (nint)pipeline;
        return pipeline;
    }
}
