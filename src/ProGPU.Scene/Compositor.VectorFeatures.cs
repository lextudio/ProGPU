using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    // What the compositors of one device have drawn with the general vector shader and with the image shaders. It only grows, so that a frame needs
    // one variant of the shader and a popup takes the one that its window has compiled.
    private sealed class DrawnVectorFeatures
    {
        internal int Value;
        internal int Texture;
    }

    private static readonly ConditionalWeakTable<WgpuDeviceIdentity, DrawnVectorFeatures> s_drawnVectorFeatures = new();
    private DrawnVectorFeatures? _drawnVectorFeatures;

    private DrawnVectorFeatures VectorFeatures => _drawnVectorFeatures ??= CreateDrawnVectorFeatures();

    private DrawnVectorFeatures CreateDrawnVectorFeatures()
    {
        DrawnVectorFeatures features = s_drawnVectorFeatures.GetOrCreateValue(_deviceIdentity);
        // The whole program is there from the start.
        if (Options.PrecompileBasePipelines)
        {
            Interlocked.Or(ref features.Value, (int)VectorShaderFeatures.All);
            Interlocked.Or(ref features.Texture, (int)TextureShaderFeatures.All);
        }

        return features;
    }

    private void NoteVectorFeatures(uint indexStart, uint indexCount)
    {
        DrawnVectorFeatures drawn = VectorFeatures;
        var known = (VectorShaderFeatures)Volatile.Read(ref drawn.Value);
        if (known == VectorShaderFeatures.All) return;

        ReadOnlySpan<uint> indices = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice((int)indexStart, (int)indexCount);
        ReadOnlySpan<VectorVertex> vertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
        ReadOnlySpan<GpuBrush> brushes = CollectionsMarshal.AsSpan(_activeBrushes);
        VectorShaderFeatures features = known;
        float lastShape = 0f, lastBrush = -1f;
        // The vertices of a triangle have the same shape and brush.
        for (int index = 0; index < indices.Length; index += 3)
        {
            ref readonly VectorVertex vertex = ref vertices[(int)indices[index]];
            if (vertex.ShapeType != lastShape)
            {
                lastShape = vertex.ShapeType;
                features |= VectorShaderVariants.ForShape(lastShape);
            }

            if (vertex.BrushIndex != lastBrush)
            {
                lastBrush = vertex.BrushIndex;
                int brush = (int)MathF.Round(lastBrush);
                features |= (uint)brush < (uint)brushes.Length
                    ? VectorShaderVariants.ForBrush(brushes[brush].Type)
                    : VectorShaderFeatures.All;
            }
        }

        if (features != known) Interlocked.Or(ref drawn.Value, (int)features);
    }

    internal string GeneralVectorShaderKey => VectorShaderVariants.GetKey(GetVectorShaderFeatures());

    private VectorShaderFeatures GetVectorShaderFeatures() => (VectorShaderFeatures)Volatile.Read(ref VectorFeatures.Value);

    private void NoteTextureFeatures(float patchKind, float resampler, float alpha, float patchOpacity)
    {
        DrawnVectorFeatures drawn = VectorFeatures;
        int features = (int)TextureShaderVariants.ForQuad(patchKind, resampler, alpha, patchOpacity);
        if ((Volatile.Read(ref drawn.Texture) & features) != features) Interlocked.Or(ref drawn.Texture, features);
    }

    internal string TextureShaderSuffix => TextureShaderVariants.GetSuffix(GetTextureShaderFeatures());

    private TextureShaderFeatures GetTextureShaderFeatures() => (TextureShaderFeatures)Volatile.Read(ref VectorFeatures.Texture);
}
