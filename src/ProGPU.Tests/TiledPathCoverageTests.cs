using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

/// <summary>The selection of an editor: one outline around many lines of text of different width, with rounded corners.</summary>
public sealed class TiledPathCoverageTests
{
    private const uint Width = 1100;
    private const uint Height = 760;

    [Fact]
    public unsafe void ARoundedOutlineOfManyLinesHasTheCoverageOfTheUntiledEntry()
    {
        var (records, segments) = PathAtlas.CompileFillPath(Selection(lines: 48), out _, out _, out _, out _);
        // More arcs than a row of texels lists, if each of them were in every row.
        Assert.True(segments.Count(segment => segment.SegmentType == 3) > 64);
        PathUniforms[] uniforms =
        [
            new()
            {
                XStart = -4.0625f, YStart = -4.1875f, ScaleX = 1f, ScaleY = 1f, OutputRowWords = Width / 4,
                Width = Width, Height = Height, SampleGrid = 4, PathIndexB = uint.MaxValue
            }
        ];
        using var context = new WgpuContext();
        context.Initialize(null);
        using var cache = new RenderPipelineCache(context);
        var shader = cache.GetOrCreateShader("TiledPath", Shaders.PathRasterizerShader);

        byte[] expected = Run("cs_main_single_path");
        byte[] actual = Run("cs_tiled_single_path");

        Assert.Contains((byte)255, actual);
        Assert.Contains(actual, value => value is > 0 and < 255);
        Assert.Equal(expected, actual);

        byte[] Run(string entryPoint)
        {
            var pipeline = cache.GetOrCreateComputePipeline(entryPoint, shader, entryPoint);
            using var uniformBuffer = new GpuBuffer(context, 48, BufferUsage.Storage | BufferUsage.CopyDst);
            using var recordBuffer = new GpuBuffer(context, checked((uint)(records.Length * Marshal.SizeOf<GpuPathRecord>())), BufferUsage.Storage | BufferUsage.CopyDst);
            using var segmentBuffer = new GpuBuffer(context, checked((uint)(segments.Length * Marshal.SizeOf<GpuPathSegment>())), BufferUsage.Storage | BufferUsage.CopyDst);
            using var output = new GpuBuffer(context, Width * Height, BufferUsage.Storage | BufferUsage.CopySrc);
            uniformBuffer.Write<PathUniforms>(uniforms);
            recordBuffer.Write<GpuPathRecord>(records);
            segmentBuffer.Write<GpuPathSegment>(segments);
            var layout = context.Api.ComputePipelineGetBindGroupLayout(pipeline, 0);
            var entries = stackalloc BindGroupEntry[4];
            entries[0] = new() { Binding = 0, Buffer = uniformBuffer.BufferPtr, Size = uniformBuffer.Size };
            entries[1] = new() { Binding = 1, Buffer = recordBuffer.BufferPtr, Size = recordBuffer.Size };
            entries[2] = new() { Binding = 2, Buffer = segmentBuffer.BufferPtr, Size = segmentBuffer.Size };
            entries[3] = new() { Binding = 3, Buffer = output.BufferPtr, Size = output.Size };
            var descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 4, Entries = entries };
            var group = context.Api.DeviceCreateBindGroup(context.Device, &descriptor);
            Assert.True(group != null);
            var encoderDescriptor = new CommandEncoderDescriptor();
            var encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &encoderDescriptor);
            var passDescriptor = new ComputePassDescriptor();
            var pass = context.Api.CommandEncoderBeginComputePass(encoder, &passDescriptor);
            context.Api.ComputePassEncoderSetPipeline(pass, pipeline);
            context.Api.ComputePassEncoderSetBindGroup(pass, 0, group, 0, null);
            context.Api.ComputePassEncoderDispatchWorkgroups(pass, (Width + 63) / 64, (Height + 15) / 16, 1);
            context.Api.ComputePassEncoderEnd(pass);
            context.Api.ComputePassEncoderRelease(pass);
            var commandDescriptor = new CommandBufferDescriptor();
            var commands = context.Api.CommandEncoderFinish(encoder, &commandDescriptor);
            long started = Stopwatch.GetTimestamp();
            context.Submit(1, &commands);
            context.WaitIdle();
            Console.WriteLine(FormattableString.Invariant(
                $"Rounded outline, {segments.Length} segments: {entryPoint} {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms on {context.AdapterName}"));
            byte[] result = output.ReadBytes();
            context.Api.CommandBufferRelease(commands);
            context.Api.CommandEncoderRelease(encoder);
            context.Api.BindGroupRelease(group);
            context.Api.BindGroupLayoutRelease(layout);
            return result;
        }
    }

    private static PathGeometry Selection(int lines)
    {
        const float LineHeight = 15f;
        const float Radius = 3f;
        var figure = new PathFigure(new Vector2(0, 0), isClosed: true);
        float right = 0;
        for (int i = 0; i < lines; i++)
        {
            float next = 200 + ((i * 337) % 850);
            float top = i * LineHeight;
            float turn = next > right ? 1 : -1;
            if (i > 0)
            {
                figure.Segments.Add(new LineSegment(new Vector2(right, top - Radius)));
                figure.Segments.Add(Arc(new Vector2(right + (turn * Radius), top), clockwise: turn < 0));
            }
            figure.Segments.Add(new LineSegment(new Vector2(next - (turn * Radius), top)));
            figure.Segments.Add(Arc(new Vector2(next, top + Radius), clockwise: turn > 0));
            right = next;
        }
        figure.Segments.Add(new LineSegment(new Vector2(right, lines * LineHeight)));
        figure.Segments.Add(new LineSegment(new Vector2(0, lines * LineHeight)));
        var path = new PathGeometry();
        path.Figures.Add(figure);
        return path;

        static ArcSegment Arc(Vector2 end, bool clockwise) =>
            new(end, new Vector2(Radius, Radius), 0f, false, clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise);
    }
}
