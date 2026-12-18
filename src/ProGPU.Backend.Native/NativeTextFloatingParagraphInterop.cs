using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend.Native;

public sealed unsafe partial class NativeTextShapingContext
{
    /// <summary>Gets one arena size for source-ordered floating paragraph shaping and layout.</summary>
    public NativeRendererStatus GetFloatingFlowParagraphRequirements(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, in NativeTextFloatingOptions floatingOptions,
        ReadOnlySpan<NativeTextFloatingItem> events, ReadOnlySpan<NativeTextExclusionRectangle> exclusions,
        out NativeTextParagraphRequirements requirements)
    {
        if (metrics.Length != styles.Length)
            throw new ArgumentException("Each style requires one metric pair.", nameof(metrics));
        using var use = _owner.Acquire();
        requirements = new() { StructSize = (uint)Unsafe.SizeOf<NativeTextParagraphRequirements>() };
        var flow = flowOptions; flow.StructSize = (uint)Unsafe.SizeOf<NativeTextFlowOptions>();
        var floating = floatingOptions; floating.StructSize = (uint)Unsafe.SizeOf<NativeTextFloatingOptions>();
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* pre = input.PreContext)
        fixed (NativeTextScalar* post = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativeTextStyleRun* styleData = styles)
        fixed (NativeTextStyleMetrics* metricData = metrics)
        fixed (NativeTextInlineObject* objectData = objects)
        fixed (NativeTextFloatingItem* eventData = events)
        fixed (NativeTextExclusionRectangle* exclusionData = exclusions)
        fixed (NativeTextParagraphRequirements* output = &requirements)
        {
            var shaping = NativeTextShapingInterop.CreateRequest(in input, null, scalars, pre, post,
                features, coordinates, null, includeOwnedResources: false);
            var layout = CreateParagraphLayoutOptions(in input, in options);
            return NativeMethods.GetFloatingFlowParagraphRequirements(use.Handle, &shaping, &layout,
                styleData, checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                &floating, eventData, checked((uint)events.Length), exclusionData, checked((uint)exclusions.Length), output);
        }
    }

    /// <summary>
    /// Shapes and fits one complete floating paragraph under a single context lease.
    /// Event indices are scalar boundaries, not UTF-16 offsets. Lines are fragments;
    /// result describes parent text and floatingResult also includes child extents.
    /// </summary>
    public NativeRendererStatus LayoutFloatingFlowParagraph(in NativeTextShapeInput input,
        in NativeTextParagraphOptions options, ReadOnlySpan<NativeTextStyleRun> styles,
        in NativeTextFlowOptions flowOptions, ReadOnlySpan<NativeTextStyleMetrics> metrics,
        ReadOnlySpan<NativeTextInlineObject> objects, in NativeTextFloatingOptions floatingOptions,
        ReadOnlySpan<NativeTextFloatingItem> events, ReadOnlySpan<NativeTextExclusionRectangle> exclusions,
        Span<NativePositionedTextGlyph> glyphs, Span<NativePositionedTextLine> lines,
        Span<NativeTextFragmentPlacement> fragments, Span<NativeTextFloatingPlacement> floats,
        Span<byte> scratch, NativeTextWrapping wrapping, out NativeTextParagraphResult result,
        out NativeTextFloatingResult floatingResult)
    {
        if (metrics.Length != styles.Length)
            throw new ArgumentException("Each style requires one metric pair.", nameof(metrics));
        using var use = _owner.Acquire();
        result = new() { StructSize = (uint)Unsafe.SizeOf<NativeTextParagraphResult>() };
        floatingResult = new() { StructSize = (uint)Unsafe.SizeOf<NativeTextFloatingResult>() };
        var flow = flowOptions; flow.StructSize = (uint)Unsafe.SizeOf<NativeTextFlowOptions>();
        var floating = floatingOptions; floating.StructSize = (uint)Unsafe.SizeOf<NativeTextFloatingOptions>();
        fixed (NativeTextScalar* scalars = input.Input)
        fixed (NativeTextScalar* pre = input.PreContext)
        fixed (NativeTextScalar* post = input.PostContext)
        fixed (NativeTextFeature* features = input.Features)
        fixed (short* coordinates = input.NormalizedCoordinates)
        fixed (NativeTextStyleRun* styleData = styles)
        fixed (NativeTextStyleMetrics* metricData = metrics)
        fixed (NativeTextInlineObject* objectData = objects)
        fixed (NativeTextFloatingItem* eventData = events)
        fixed (NativeTextExclusionRectangle* exclusionData = exclusions)
        fixed (NativePositionedTextGlyph* glyphData = glyphs)
        fixed (NativePositionedTextLine* lineData = lines)
        fixed (NativeTextFragmentPlacement* fragmentData = fragments)
        fixed (NativeTextFloatingPlacement* floatData = floats)
        fixed (byte* scratchData = scratch)
        fixed (NativeTextParagraphResult* output = &result)
        fixed (NativeTextFloatingResult* floatOutput = &floatingResult)
        {
            var shaping = NativeTextShapingInterop.CreateRequest(in input, null, scalars, pre, post,
                features, coordinates, null, includeOwnedResources: false);
            var layout = CreateParagraphLayoutOptions(in input, in options);
            return NativeMethods.LayoutFloatingFlowParagraph(use.Handle, &shaping, &layout,
                styleData, checked((uint)styles.Length), &flow, metricData, objectData, checked((uint)objects.Length),
                &floating, eventData, checked((uint)events.Length), exclusionData, checked((uint)exclusions.Length),
                glyphData, checked((uint)glyphs.Length), lineData, checked((uint)lines.Length),
                fragmentData, checked((uint)fragments.Length), floatData, checked((uint)floats.Length),
                scratchData, checked((nuint)scratch.Length), output, floatOutput, (uint)wrapping);
        }
    }
}

internal static unsafe partial class NativeMethods
{
    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_floating_flow_paragraph_requirements")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus GetFloatingFlowParagraphRequirementsDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextFloatingOptions* options,
        NativeTextFloatingItem* events, uint eventCount, NativeTextExclusionRectangle* exclusions,
        uint exclusionCount, NativeTextParagraphRequirements* requirements);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_get_floating_flow_paragraph_requirements_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus GetFloatingFlowParagraphRequirementsPacked(ulong* arguments, uint count);

    // 15 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus GetFloatingFlowParagraphRequirements(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextFloatingOptions* options,
        NativeTextFloatingItem* events, uint eventCount, NativeTextExclusionRectangle* exclusions,
        uint exclusionCount, NativeTextParagraphRequirements* requirements)
    {
        if (!NativePackedCalls.Required)
        {
            return GetFloatingFlowParagraphRequirementsDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, options, events, eventCount, exclusions, exclusionCount, requirements);
        }

        ulong* arguments = stackalloc ulong[15];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)options;
        arguments[10] = (nuint)events;
        NativePackedCalls.Write(arguments + 11, &eventCount);
        arguments[12] = (nuint)exclusions;
        NativePackedCalls.Write(arguments + 13, &exclusionCount);
        arguments[14] = (nuint)requirements;
        return GetFloatingFlowParagraphRequirementsPacked(arguments, 15);
    }

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_floating_flow_paragraph")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutFloatingFlowParagraphDirect(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextFloatingOptions* options,
        NativeTextFloatingItem* events, uint eventCount, NativeTextExclusionRectangle* exclusions,
        uint exclusionCount, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, NativeTextFragmentPlacement* fragments,
        uint fragmentCapacity, NativeTextFloatingPlacement* floats, uint floatCapacity,
        void* scratch, nuint scratchSize, NativeTextParagraphResult* result,
        NativeTextFloatingResult* floatingResult, uint wrapping);

    [LibraryImport(LibraryName, EntryPoint = "progpu_native_text_context_layout_floating_flow_paragraph_packed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial NativeRendererStatus LayoutFloatingFlowParagraphPacked(ulong* arguments, uint count);

    // 27 integer-class arguments: more than the browser interpreter passes directly (see NativePackedCalls).
    internal static NativeRendererStatus LayoutFloatingFlowParagraph(nint context,
        NativeTextShapeRequest* shaping, NativeTextLayoutOptions* layout, NativeTextStyleRun* styles,
        uint styleCount, NativeTextFlowOptions* flow, NativeTextStyleMetrics* metrics,
        NativeTextInlineObject* objects, uint objectCount, NativeTextFloatingOptions* options,
        NativeTextFloatingItem* events, uint eventCount, NativeTextExclusionRectangle* exclusions,
        uint exclusionCount, NativePositionedTextGlyph* glyphs, uint glyphCapacity,
        NativePositionedTextLine* lines, uint lineCapacity, NativeTextFragmentPlacement* fragments,
        uint fragmentCapacity, NativeTextFloatingPlacement* floats, uint floatCapacity,
        void* scratch, nuint scratchSize, NativeTextParagraphResult* result,
        NativeTextFloatingResult* floatingResult, uint wrapping)
    {
        if (!NativePackedCalls.Required)
        {
            return LayoutFloatingFlowParagraphDirect(context, shaping, layout, styles, styleCount, flow, metrics, objects, objectCount, options, events, eventCount, exclusions, exclusionCount, glyphs, glyphCapacity, lines, lineCapacity, fragments, fragmentCapacity, floats, floatCapacity, scratch, scratchSize, result, floatingResult, wrapping);
        }

        ulong* arguments = stackalloc ulong[27];
        NativePackedCalls.Write(arguments + 0, &context);
        arguments[1] = (nuint)shaping;
        arguments[2] = (nuint)layout;
        arguments[3] = (nuint)styles;
        NativePackedCalls.Write(arguments + 4, &styleCount);
        arguments[5] = (nuint)flow;
        arguments[6] = (nuint)metrics;
        arguments[7] = (nuint)objects;
        NativePackedCalls.Write(arguments + 8, &objectCount);
        arguments[9] = (nuint)options;
        arguments[10] = (nuint)events;
        NativePackedCalls.Write(arguments + 11, &eventCount);
        arguments[12] = (nuint)exclusions;
        NativePackedCalls.Write(arguments + 13, &exclusionCount);
        arguments[14] = (nuint)glyphs;
        NativePackedCalls.Write(arguments + 15, &glyphCapacity);
        arguments[16] = (nuint)lines;
        NativePackedCalls.Write(arguments + 17, &lineCapacity);
        arguments[18] = (nuint)fragments;
        NativePackedCalls.Write(arguments + 19, &fragmentCapacity);
        arguments[20] = (nuint)floats;
        NativePackedCalls.Write(arguments + 21, &floatCapacity);
        arguments[22] = (nuint)scratch;
        NativePackedCalls.Write(arguments + 23, &scratchSize);
        arguments[24] = (nuint)result;
        arguments[25] = (nuint)floatingResult;
        NativePackedCalls.Write(arguments + 26, &wrapping);
        return LayoutFloatingFlowParagraphPacked(arguments, 27);
    }
}
