namespace ProGPU.Backend;

/// <summary>Parts of the general vector shader that few drawings need.</summary>
[Flags]
public enum VectorShaderFeatures : byte
{
    /// <summary>Boxes, ellipses, lines, curves, arcs, stroke polygons and atlas paths, with solid, gradient and hatch brushes.</summary>
    None = 0,

    /// <summary>Perlin noise (brush type 7), hatch pattern sets (8) and path gradients (10).</summary>
    ProceduralBrushes = 1,

    /// <summary>Analytic caps and joins of paths (shape types 22, 23 and 24).</summary>
    CapsAndJoins = 2,

    /// <summary>Vertex meshes, dot and line grids, and analytic shadows (shape types 18, 21, 25 and 28).</summary>
    SpecialShapes = 4,

    All = ProceduralBrushes | CapsAndJoins | SpecialShapes
}

/// <summary>
/// The general vector shader without the parts that a drawing does not use. The compiler of Direct3D 12 needs many
/// seconds for the whole program on a slow machine and the first frame waits for it; without the rare parts it is a fifth.
/// </summary>
/// <remarks>
/// A part is left out by making its branch unreachable, so the remaining program computes the same pixels. The branches
/// are found by their text in the shared WGSL source; a branch that is not there exactly once throws.
/// </remarks>
public static class VectorShaderVariants
{
    private const string Never = "} else if (false) {";
    private static readonly string?[] s_sources = new string?[(int)VectorShaderFeatures.All + 1];

    private static readonly (VectorShaderFeatures Feature, string Branch, string Replacement)[] s_cuts =
    [
        (VectorShaderFeatures.ProceduralBrushes, "} else if (brush.brushType == 7u) {", Never),
        (VectorShaderFeatures.ProceduralBrushes, "} else if (brush.brushType == 8u) {", Never),
        (VectorShaderFeatures.ProceduralBrushes, "} else if (brush.brushType == 10u) {", Never),
        (VectorShaderFeatures.CapsAndJoins, "} else if (sType == 22u || sType == 24u) {", Never),
        (VectorShaderFeatures.CapsAndJoins, "} else if (sType == 23u) {", Never),
        (VectorShaderFeatures.SpecialShapes, "} else if (sType == 21u) {", Never),
        (VectorShaderFeatures.SpecialShapes, "} else if (sType == 25u) {", Never),
        (VectorShaderFeatures.SpecialShapes, "} else if (sType == 28u) {", Never),
        (VectorShaderFeatures.SpecialShapes, "if (sType == 18u) {", "if (false) {"),
    ];

    private const string FragmentFunction = "fn vector_fs_main(";

    /// <summary>The key of the shader module with these features, for a pipeline cache.</summary>
    public static string GetKey(VectorShaderFeatures features) =>
        features == VectorShaderFeatures.All ? "Vector" : $"Vector_Without{(byte)(VectorShaderFeatures.All & ~features)}";

    /// <summary>The WGSL source with the common parts and <paramref name="features"/>.</summary>
    public static string GetSource(VectorShaderFeatures features)
    {
        features &= VectorShaderFeatures.All;
        return features == VectorShaderFeatures.All ? Shaders.VectorShader : s_sources[(int)features] ??= Create(features);
    }

    /// <summary>The features that a brush of this type needs.</summary>
    public static VectorShaderFeatures ForBrush(uint brushType) => brushType switch
    {
        <= 6u or 9u => VectorShaderFeatures.None,
        7u or 8u or 10u => VectorShaderFeatures.ProceduralBrushes,
        _ => VectorShaderFeatures.All
    };

    /// <summary>The features that a vertex with this encoded shape type needs.</summary>
    public static VectorShaderFeatures ForShape(float encodedShapeType)
    {
        // As vs_main decodes it: 1000 for an aliased edge, 200 and 100 for the transform stage.
        float shape = encodedShapeType >= 1000f ? encodedShapeType - 1000f : encodedShapeType;
        shape = shape >= 195f ? shape - 200f : shape >= 95f ? shape - 100f : shape;
        return MathF.Round(shape) switch
        {
            >= 0f and <= 17f or 19f or 20f or 26f or 27f => VectorShaderFeatures.None,
            22f or 23f or 24f => VectorShaderFeatures.CapsAndJoins,
            18f or 21f or 25f or 28f => VectorShaderFeatures.SpecialShapes,
            _ => VectorShaderFeatures.All
        };
    }

    private static string Create(VectorShaderFeatures features)
    {
        string source = Shaders.VectorShader;
        foreach ((VectorShaderFeatures feature, string branch, string replacement) in s_cuts)
        {
            if ((features & feature) != 0) continue;
            // The vertex stage has branches of the same text, which stay.
            int start = feature == VectorShaderFeatures.ProceduralBrushes
                ? 0 : source.IndexOf(FragmentFunction, StringComparison.Ordinal);
            int at = start < 0 ? -1 : source.IndexOf(branch, start, StringComparison.Ordinal);
            if (at < 0 || source.IndexOf(branch, at + branch.Length, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException($"The vector shader does not have this branch exactly once: {branch}");
            source = string.Concat(source.AsSpan(0, at), replacement, source.AsSpan(at + branch.Length));
        }

        return source;
    }
}
