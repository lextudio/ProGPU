using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend.Native;

public sealed unsafe partial class NativeTextShapingContext
{
    public NativeRendererStatus GetFlowParagraphRequirements(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, out NativeTextParagraphRequirements requirements)
        => GetFlowParagraphRequirementsCore(in input, in options, styles, in flowOptions, out requirements);

    public NativeRendererStatus GetInlineFlowParagraphRequirements(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, out NativeTextParagraphRequirements requirements)
        => GetFlowParagraphRequirementsCore(in input, in options, styles, in flowOptions,
            out requirements, true, metrics, objects);

    private NativeRendererStatus GetFlowParagraphRequirementsCore(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, out NativeTextParagraphRequirements requirements,
        bool inline = false, ReadOnlySpan<NativeTextStyleMetrics> metrics = default,
        ReadOnlySpan<NativeTextInlineObject> objects = default,
        NativeTextExclusionOptions? exclusionOptions = null,
        ReadOnlySpan<NativeTextExclusionRectangle> exclusions = default, double? originY = null)
    {
        if (inline && metrics.Length != styles.Length)
            throw new ArgumentException("Each style requires one metric pair.", nameof(metrics));
        using var use = _owner.Acquire();
        requirements = new() { StructSize = (uint)Unsafe.SizeOf<NativeTextParagraphRequirements>() };
        var flow = flowOptions; flow.StructSize = (uint)Unsafe.SizeOf<NativeTextFlowOptions>();
        var exclusion = exclusionOptions.GetValueOrDefault();
        exclusion.StructSize = (uint)Unsafe.SizeOf<NativeTextExclusionOptions>();
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* pre = input.PreContext)
        fixed (NativeTextScalar* post = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativeTextStyleRun* styleData = styles)
        fixed (NativeTextStyleMetrics* metricData = metrics)
        fixed (NativeTextInlineObject* objectData = objects)
        fixed (NativeTextExclusionRectangle* exclusionData = exclusions)
        fixed (NativeTextParagraphRequirements* output = &requirements)
        {
            var shaping = NativeTextShapingInterop.CreateRequest(in input, null, scalars, pre, post,
                features, coordinates, null, includeOwnedResources: false);
            var layout = CreateParagraphLayoutOptions(in input, in options);
            if (exclusionOptions.HasValue && originY.HasValue)
                return NativeMethods.GetExcludedFlowParagraphRequirementsAt(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                    &exclusion, exclusionData, checked((uint)exclusions.Length), originY.Value, output);
            if (exclusionOptions.HasValue)
                return NativeMethods.GetExcludedFlowParagraphRequirements(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                    &exclusion, exclusionData, checked((uint)exclusions.Length), output);
            if (inline)
                return NativeMethods.GetInlineFlowParagraphRequirements(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length), output);
            return NativeMethods.GetFlowParagraphRequirements(use.Handle, &shaping, &layout, styleData,
                checked((uint)styles.Length), &flow, output);
        }
    }

    public NativeRendererStatus LayoutFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<byte> scratch, out NativeTextParagraphResult result)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            NativeTextWrapping.Emergency, false, out result, out _);

    public NativeRendererStatus LayoutConfiguredFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<byte> scratch, NativeTextWrapping wrapping,
        bool measureIntrinsicWidths, out NativeTextParagraphResult result,
        out NativeTextIntrinsicWidths widths)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            wrapping, measureIntrinsicWidths, out result, out widths);

    public NativeRendererStatus LayoutContinuedFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<byte> scratch, NativeTextWrapping wrapping,
        int inputStart, bool measuredLines, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, out NativeTextParagraphResult result, float? collapseWidth = null)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            wrapping, false, out result, out _, inline: measuredLines, metrics: metrics, objects: objects,
            continuationStart: inputStart, collapseWidth: collapseWidth);

    private NativeRendererStatus LayoutFlowParagraphCore(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<byte> scratch, NativeTextWrapping wrapping, bool measure,
        out NativeTextParagraphResult result, out NativeTextIntrinsicWidths widths, float? collapseWidth = null,
        bool inline = false, ReadOnlySpan<NativeTextStyleMetrics> metrics = default,
        ReadOnlySpan<NativeTextInlineObject> objects = default,
        NativeTextExclusionOptions? exclusionOptions = null,
        ReadOnlySpan<NativeTextExclusionRectangle> exclusions = default,
        Span<NativeTextFragmentPlacement> fragments = default, double? originY = null,
        int? continuationStart = null)
    {
        if (inline && metrics.Length != styles.Length)
            throw new ArgumentException("Each style requires one metric pair.", nameof(metrics));
        using var use = _owner.Acquire();
        result = new() { StructSize = (uint)Unsafe.SizeOf<NativeTextParagraphResult>() };
        widths = new() { StructSize = (uint)Unsafe.SizeOf<NativeTextIntrinsicWidths>() };
        var flow = flowOptions; flow.StructSize = (uint)Unsafe.SizeOf<NativeTextFlowOptions>();
        var exclusion = exclusionOptions.GetValueOrDefault();
        exclusion.StructSize = (uint)Unsafe.SizeOf<NativeTextExclusionOptions>();
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* pre = input.PreContext)
        fixed (NativeTextScalar* post = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativeTextStyleRun* styleData = styles)
        fixed (NativeTextStyleMetrics* metricData = metrics)
        fixed (NativeTextInlineObject* objectData = objects)
        fixed (NativeTextExclusionRectangle* exclusionData = exclusions)
        fixed (NativeTextFragmentPlacement* fragmentData = fragments)
        fixed (NativePositionedTextGlyph* positioned = glyphs)
        fixed (NativePositionedTextLine* positionedLines = lines)
        fixed (byte* scratchData = scratch)
        fixed (NativeTextParagraphResult* output = &result)
        fixed (NativeTextIntrinsicWidths* measured = &widths)
        {
            var shaping = NativeTextShapingInterop.CreateRequest(in input, null, scalars, pre, post,
                features, coordinates, null, includeOwnedResources: false);
            var layout = CreateParagraphLayoutOptions(in input, in options);
            if (continuationStart is { } start)
                return NativeMethods.LayoutContinuedFlowParagraph(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, inline ? metricData : null, objectData,
                    checked((uint)objects.Length), positioned, checked((uint)glyphs.Length),
                    positionedLines, checked((uint)lines.Length), scratchData, checked((nuint)scratch.Length),
                    output, (uint)wrapping, start, collapseWidth ?? -1);
            if (exclusionOptions.HasValue && originY.HasValue)
                return NativeMethods.LayoutExcludedFlowParagraphAt(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                    &exclusion, exclusionData, checked((uint)exclusions.Length), originY.Value,
                    positioned, checked((uint)glyphs.Length), positionedLines, checked((uint)lines.Length),
                    fragmentData, checked((uint)fragments.Length), scratchData, checked((nuint)scratch.Length),
                    output, (uint)wrapping, measure ? measured : null);
            if (exclusionOptions.HasValue)
                return NativeMethods.LayoutExcludedFlowParagraph(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                    &exclusion, exclusionData, checked((uint)exclusions.Length),
                    positioned, checked((uint)glyphs.Length), positionedLines, checked((uint)lines.Length),
                    fragmentData, checked((uint)fragments.Length), scratchData, checked((nuint)scratch.Length),
                    output, (uint)wrapping, measure ? measured : null);
            if (inline)
                return NativeMethods.LayoutInlineFlowParagraph(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                    positioned, checked((uint)glyphs.Length), positionedLines, checked((uint)lines.Length),
                    scratchData, checked((nuint)scratch.Length), output, (uint)wrapping, measure ? measured : null);
            if (collapseWidth is { } width)
                return NativeMethods.LayoutCollapsedFlowParagraph(use.Handle, &shaping, &layout, styleData,
                    checked((uint)styles.Length), &flow, positioned, checked((uint)glyphs.Length),
                    positionedLines, checked((uint)lines.Length), scratchData, checked((nuint)scratch.Length), output,
                    (uint)wrapping, width);
            if (measure || wrapping != NativeTextWrapping.Emergency)
                return NativeMethods.LayoutConfiguredFlowParagraph(use.Handle, &shaping, &layout, styleData,
                checked((uint)styles.Length), &flow, positioned, checked((uint)glyphs.Length),
                positionedLines, checked((uint)lines.Length), scratchData, checked((nuint)scratch.Length), output,
                (uint)wrapping, measure ? measured : null);
            return NativeMethods.LayoutFlowParagraph(use.Handle, &shaping, &layout, styleData,
                checked((uint)styles.Length), &flow, positioned, checked((uint)glyphs.Length),
                positionedLines, checked((uint)lines.Length), scratchData, checked((nuint)scratch.Length), output);
        }
    }

    public NativeRendererStatus LayoutCollapsedFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<byte> scratch, NativeTextWrapping wrapping,
        float collapseWidth, out NativeTextParagraphResult result)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            wrapping, false, out result, out _, collapseWidth);

    public NativeRendererStatus GetExcludedFlowParagraphRequirementsAt(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, in NativeTextExclusionOptions exclusionOptions,
        ReadOnlySpan<NativeTextExclusionRectangle> exclusions, double originY, out NativeTextParagraphRequirements requirements)
        => GetFlowParagraphRequirementsCore(in input, in options, styles, in flowOptions,
            out requirements, true, metrics, objects, exclusionOptions, exclusions, originY);

    public NativeRendererStatus LayoutExcludedFlowParagraphAt(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, in NativeTextExclusionOptions exclusionOptions,
        ReadOnlySpan<NativeTextExclusionRectangle> exclusions, double originY, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<NativeTextFragmentPlacement> fragments,
        Span<byte> scratch, NativeTextWrapping wrapping, bool measureIntrinsicWidths,
        out NativeTextParagraphResult result, out NativeTextIntrinsicWidths widths)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            wrapping, measureIntrinsicWidths, out result, out widths, null, true, metrics, objects,
            exclusionOptions, exclusions, fragments, originY);

    public NativeRendererStatus GetExcludedFlowParagraphRequirements(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, in NativeTextExclusionOptions exclusionOptions,
        ReadOnlySpan<NativeTextExclusionRectangle> exclusions, out NativeTextParagraphRequirements requirements)
        => GetFlowParagraphRequirementsCore(in input, in options, styles, in flowOptions,
            out requirements, true, metrics, objects, exclusionOptions, exclusions);

    public NativeRendererStatus LayoutExcludedFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, in NativeTextExclusionOptions exclusionOptions,
        ReadOnlySpan<NativeTextExclusionRectangle> exclusions, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<NativeTextFragmentPlacement> fragments,
        Span<byte> scratch, NativeTextWrapping wrapping, bool measureIntrinsicWidths,
        out NativeTextParagraphResult result, out NativeTextIntrinsicWidths widths)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            wrapping, measureIntrinsicWidths, out result, out widths, null, true, metrics, objects,
            exclusionOptions, exclusions, fragments);

    public NativeRendererStatus LayoutInlineFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, Span<NativePositionedTextGlyph> glyphs,
        Span<NativePositionedTextLine> lines, Span<byte> scratch, NativeTextWrapping wrapping,
        bool measureIntrinsicWidths, out NativeTextParagraphResult result, out NativeTextIntrinsicWidths widths)
        => LayoutFlowParagraphCore(in input, in options, styles, in flowOptions, glyphs, lines, scratch,
            wrapping, measureIntrinsicWidths, out result, out widths, null, true, metrics, objects);
}

internal static unsafe partial class NativeMethods
{
    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_excluded_flow_paragraph_requirements_at")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus GetExcludedFlowParagraphRequirementsAtDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount, double originY, NativeTextParagraphRequirements* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_excluded_flow_paragraph_requirements_at_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus GetExcludedFlowParagraphRequirementsAtPacked(ulong* arguments, uint count);

    // 13 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus GetExcludedFlowParagraphRequirementsAt(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount, double originY, NativeTextParagraphRequirements* result)
    {
        if (!NativePackedCalls.Required)
        {
            return GetExcludedFlowParagraphRequirementsAtDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, exclusionOptions, exclusions, exclusionCount, originY, result);
        }

        ulong* arguments = stackalloc ulong[14];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)exclusionOptions;
        arguments[10] = (nuint)exclusions;
        NativePackedCalls.Write(arguments + 11, &exclusionCount);
        NativePackedCalls.Write(arguments + 12, &originY);
        arguments[13] = (nuint)result;
        return GetExcludedFlowParagraphRequirementsAtPacked(arguments, 14);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_excluded_flow_paragraph_at")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutExcludedFlowParagraphAtDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount, double originY,
        NativePositionedTextGlyph* glyphs, uint glyphCapacity, NativePositionedTextLine* lines, uint lineCapacity,
        NativeTextFragmentPlacement* fragments, uint fragmentCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_excluded_flow_paragraph_at_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutExcludedFlowParagraphAtPacked(ulong* arguments, uint count);

    // 23 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutExcludedFlowParagraphAt(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount, double originY,
        NativePositionedTextGlyph* glyphs, uint glyphCapacity, NativePositionedTextLine* lines, uint lineCapacity,
        NativeTextFragmentPlacement* fragments, uint fragmentCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutExcludedFlowParagraphAtDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, exclusionOptions, exclusions, exclusionCount, originY, glyphs, glyphCapacity, lines, lineCapacity, fragments, fragmentCapacity, scratch, scratchSize, result, wrapping, widths);
        }

        ulong* arguments = stackalloc ulong[24];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)exclusionOptions;
        arguments[10] = (nuint)exclusions;
        NativePackedCalls.Write(arguments + 11, &exclusionCount);
        NativePackedCalls.Write(arguments + 12, &originY);
        arguments[13] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 14, &glyphCapacity);
        arguments[15] = (nuint)lines;
        NativePackedCalls.Write(arguments + 16, &lineCapacity);
        arguments[17] = (nuint)fragments;
        NativePackedCalls.Write(arguments + 18, &fragmentCapacity);
        arguments[19] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 20, &scratchSize);
        arguments[21] = (nuint)result;
        NativePackedCalls.Write(arguments + 22, &wrapping);
        arguments[23] = (nuint)widths;
        return LayoutExcludedFlowParagraphAtPacked(arguments, 24);
    }
    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_excluded_flow_paragraph_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus GetExcludedFlowParagraphRequirementsDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount, NativeTextParagraphRequirements* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_excluded_flow_paragraph_requirements_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus GetExcludedFlowParagraphRequirementsPacked(ulong* arguments, uint count);

    // 13 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus GetExcludedFlowParagraphRequirements(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount, NativeTextParagraphRequirements* result)
    {
        if (!NativePackedCalls.Required)
        {
            return GetExcludedFlowParagraphRequirementsDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, exclusionOptions, exclusions, exclusionCount, result);
        }

        ulong* arguments = stackalloc ulong[13];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)exclusionOptions;
        arguments[10] = (nuint)exclusions;
        NativePackedCalls.Write(arguments + 11, &exclusionCount);
        arguments[12] = (nuint)result;
        return GetExcludedFlowParagraphRequirementsPacked(arguments, 13);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_excluded_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutExcludedFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount,
        NativePositionedTextGlyph* glyphs, uint glyphCapacity, NativePositionedTextLine* lines, uint lineCapacity,
        NativeTextFragmentPlacement* fragments, uint fragmentCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_excluded_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutExcludedFlowParagraphPacked(ulong* arguments, uint count);

    // 23 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutExcludedFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextExclusionOptions* exclusionOptions,
        NativeTextExclusionRectangle* exclusions, uint exclusionCount,
        NativePositionedTextGlyph* glyphs, uint glyphCapacity, NativePositionedTextLine* lines, uint lineCapacity,
        NativeTextFragmentPlacement* fragments, uint fragmentCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutExcludedFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, exclusionOptions, exclusions, exclusionCount, glyphs, glyphCapacity, lines, lineCapacity, fragments, fragmentCapacity, scratch, scratchSize, result, wrapping, widths);
        }

        ulong* arguments = stackalloc ulong[23];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)exclusionOptions;
        arguments[10] = (nuint)exclusions;
        NativePackedCalls.Write(arguments + 11, &exclusionCount);
        arguments[12] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 13, &glyphCapacity);
        arguments[14] = (nuint)lines;
        NativePackedCalls.Write(arguments + 15, &lineCapacity);
        arguments[16] = (nuint)fragments;
        NativePackedCalls.Write(arguments + 17, &fragmentCapacity);
        arguments[18] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 19, &scratchSize);
        arguments[20] = (nuint)result;
        NativePackedCalls.Write(arguments + 21, &wrapping);
        arguments[22] = (nuint)widths;
        return LayoutExcludedFlowParagraphPacked(arguments, 23);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_inline_flow_paragraph_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetInlineFlowParagraphRequirements(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextParagraphRequirements* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_inline_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutInlineFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_inline_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutInlineFlowParagraphPacked(ulong* arguments, uint count);

    // 18 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutInlineFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutInlineFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, glyphs, glyphCapacity, lines, lineCapacity, scratch, scratchSize, result, wrapping, widths);
        }

        ulong* arguments = stackalloc ulong[18];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 10, &glyphCapacity);
        arguments[11] = (nuint)lines;
        NativePackedCalls.Write(arguments + 12, &lineCapacity);
        arguments[13] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 14, &scratchSize);
        arguments[15] = (nuint)result;
        NativePackedCalls.Write(arguments + 16, &wrapping);
        arguments[17] = (nuint)widths;
        return LayoutInlineFlowParagraphPacked(arguments, 18);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_collapsed_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutCollapsedFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, float collapseWidth);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_collapsed_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutCollapsedFlowParagraphPacked(ulong* arguments, uint count);

    // 14 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutCollapsedFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, float collapseWidth)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutCollapsedFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, glyphs, glyphCapacity, lines, lineCapacity, scratch, scratchSize, result, wrapping, collapseWidth);
        }

        ulong* arguments = stackalloc ulong[15];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 7, &glyphCapacity);
        arguments[8] = (nuint)lines;
        NativePackedCalls.Write(arguments + 9, &lineCapacity);
        arguments[10] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 11, &scratchSize);
        arguments[12] = (nuint)result;
        NativePackedCalls.Write(arguments + 13, &wrapping);
        NativePackedCalls.Write(arguments + 14, &collapseWidth);
        return LayoutCollapsedFlowParagraphPacked(arguments, 15);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_flow_paragraph_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial NativeRendererStatus GetFlowParagraphRequirements(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextParagraphRequirements* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize, NativeTextParagraphResult* result);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutFlowParagraphPacked(ulong* arguments, uint count);

    // 13 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize, NativeTextParagraphResult* result)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, glyphs, glyphCapacity, lines, lineCapacity, scratch, scratchSize, result);
        }

        ulong* arguments = stackalloc ulong[13];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 7, &glyphCapacity);
        arguments[8] = (nuint)lines;
        NativePackedCalls.Write(arguments + 9, &lineCapacity);
        arguments[10] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 11, &scratchSize);
        arguments[12] = (nuint)result;
        return LayoutFlowParagraphPacked(arguments, 13);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_configured_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutConfiguredFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_configured_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutConfiguredFlowParagraphPacked(ulong* arguments, uint count);

    // 15 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutConfiguredFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, NativeTextIntrinsicWidths* widths)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutConfiguredFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, glyphs, glyphCapacity, lines, lineCapacity, scratch, scratchSize, result, wrapping, widths);
        }

        ulong* arguments = stackalloc ulong[15];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 7, &glyphCapacity);
        arguments[8] = (nuint)lines;
        NativePackedCalls.Write(arguments + 9, &lineCapacity);
        arguments[10] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 11, &scratchSize);
        arguments[12] = (nuint)result;
        NativePackedCalls.Write(arguments + 13, &wrapping);
        arguments[14] = (nuint)widths;
        return LayoutConfiguredFlowParagraphPacked(arguments, 15);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_continued_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutContinuedFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, int inputStart, float collapseWidth);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_continued_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutContinuedFlowParagraphPacked(ulong* arguments, uint count);

    // 18 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutContinuedFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, void* scratch, nuint scratchSize,
        NativeTextParagraphResult* result, uint wrapping, int inputStart, float collapseWidth)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutContinuedFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, glyphs, glyphCapacity, lines, lineCapacity, scratch, scratchSize, result, wrapping, inputStart, collapseWidth);
        }

        ulong* arguments = stackalloc ulong[19];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 10, &glyphCapacity);
        arguments[11] = (nuint)lines;
        NativePackedCalls.Write(arguments + 12, &lineCapacity);
        arguments[13] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 14, &scratchSize);
        arguments[15] = (nuint)result;
        NativePackedCalls.Write(arguments + 16, &wrapping);
        NativePackedCalls.Write(arguments + 17, &inputStart);
        NativePackedCalls.Write(arguments + 18, &collapseWidth);
        return LayoutContinuedFlowParagraphPacked(arguments, 19);
    }
}
