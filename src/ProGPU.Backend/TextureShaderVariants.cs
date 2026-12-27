namespace ProGPU.Backend;

/// <summary>Parts of the image shaders that few images need.</summary>
[Flags]
public enum TextureShaderFeatures : byte
{
    /// <summary>Nearest, linear and sampler filters, address modes, tile pages and fixed colors.</summary>
    None = 0,

    /// <summary>The area filter that loads every texel itself.</summary>
    ExplicitFant = 1,

    /// <summary>The cubic filter.</summary>
    Bicubic = 2,

    /// <summary>Atlas sprites, which are blended with a color.</summary>
    AtlasColors = 4,

    All = ExplicitFant | Bicubic | AtlasColors
}

/// <summary>
/// The image shaders without the parts that a drawing does not use, for the same reason as <see cref="VectorShaderVariants"/>:
/// the compiler of Direct3D 12 unrolls the filters, and the first image of a window waits for it.
/// </summary>
/// <remarks>
/// A part is left out by making its branch unreachable. The branches are found by their text, which the shaders with and
/// without masks share; a branch that is not there exactly once throws.
/// </remarks>
public static class TextureShaderVariants
{
    private const string Never = "if (false) {";
    private static readonly string?[] s_sources = new string?[(int)TextureShaderFeatures.All + 1];
    private static readonly string?[] s_unmaskedSources = new string?[(int)TextureShaderFeatures.All + 1];

    private static readonly (TextureShaderFeatures Feature, string Branch)[] s_cuts =
    [
        (TextureShaderFeatures.ExplicitFant, "if (input.cubicResampler.x == -32.0) {"),
        (TextureShaderFeatures.ExplicitFant, "if (input.cubicResampler.x == explicit_fant_coefficient) {"),
        (TextureShaderFeatures.Bicubic, "if (input.color.a < 0.0 || (input.patchKind > 2.5 && input.patchOpacity < 0.0)) {"),
        (TextureShaderFeatures.AtlasColors, "if (input.patchKind > 2.5) {"),
    ];

    /// <summary>The name of the variant: nothing for the whole shader.</summary>
    public static string GetSuffix(TextureShaderFeatures features) =>
        features == TextureShaderFeatures.All ? string.Empty : $"_Without{(byte)(TextureShaderFeatures.All & ~features)}";

    /// <summary>The WGSL source with the common parts and <paramref name="features"/>.</summary>
    public static string GetSource(TextureShaderFeatures features, bool retainedUnmasked)
    {
        features &= TextureShaderFeatures.All;
        string whole = retainedUnmasked ? Shaders.NativeTextureRetainedUnmaskedShader : Shaders.TextureShader;
        if (features == TextureShaderFeatures.All) return whole;
        return (retainedUnmasked ? s_unmaskedSources : s_sources)[(int)features] ??= Create(whole, features);
    }

    /// <summary>The features that a quad with these vertex values needs.</summary>
    public static TextureShaderFeatures ForQuad(float patchKind, float resampler, float alpha, float patchOpacity)
    {
        // As sample_image decides it: -2 is a tile page, 3 and 4 are atlas sprites.
        TextureShaderFeatures features = TextureShaderFeatures.None;
        if (resampler == -256f || (patchKind == -2f && resampler == -32f)) features |= TextureShaderFeatures.ExplicitFant;
        if (alpha < 0f || (patchKind > 2.5f && patchOpacity < 0f)) features |= TextureShaderFeatures.Bicubic;
        if (patchKind > 2.5f) features |= TextureShaderFeatures.AtlasColors;
        return features;
    }

    private static string Create(string source, TextureShaderFeatures features)
    {
        foreach ((TextureShaderFeatures feature, string branch) in s_cuts)
        {
            if ((features & feature) != 0) continue;
            int at = source.IndexOf(branch, StringComparison.Ordinal);
            if (at < 0 || source.IndexOf(branch, at + branch.Length, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException($"The image shader does not have this branch exactly once: {branch}");
            source = string.Concat(source.AsSpan(0, at), Never, source.AsSpan(at + branch.Length));
        }

        return source;
    }
}
