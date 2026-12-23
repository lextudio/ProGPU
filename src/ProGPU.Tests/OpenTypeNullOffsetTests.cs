using System.Buffers.Binary;
using System.Text;
using ProGPU.Text;
using ProGPU.Text.Shaping;
using Xunit;

namespace ProGPU.Tests;

/// <summary>
/// A null offset in GSUB or GPOS means that the thing is not there: an empty list, or a class definition in which every glyph
/// has class zero. Several Noto fonts of macOS have such tables. The offset is not the start of the parent table.
/// </summary>
public sealed class OpenTypeNullOffsetTests
{
    private const int ScriptList = 10, FeatureList = 40, LookupList = 60, Subtable = 80;

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void NullListIsEmpty(int field)
    {
        byte[] gsub = CreateTable(lookupType: 1);
        WriteSingleSubstitution(gsub);
        Assert.Equal(new uint[] { 9, 2 }, Shape(gsub));

        U16(gsub, field, 0);

        Assert.Equal(new uint[] { 1, 2 }, Shape(gsub));
        Assert.Equal(field == 6 ? [] : new[] { "liga" }, OpenTypeTextShaper.GetFeatureTags(new Face(gsub)));
    }

    [Fact]
    public void FontWithoutTheScriptHasNoFeatures()
    {
        byte[] gsub = CreateTable(lookupType: 1, script: "grek");
        WriteSingleSubstitution(gsub);

        Assert.Equal(new uint[] { 1, 2 }, Shape(gsub));
    }

    // "Glyph 1 before a glyph of the class is replaced": without a class definition, that is class zero.
    [Theory]
    [InlineData(0, 9)]
    [InlineData(1, 1)]
    public void NullClassDefinitionPutsEveryGlyphInClassZero(int nextClass, uint first)
    {
        byte[] gsub = CreateTable(lookupType: 6);
        const int input = Subtable + 16, coverage = input + 10, set = coverage + 6;
        U16s(gsub, Subtable, 2, coverage - Subtable, 0, input - Subtable, 0, 2, 0, set - Subtable);
        U16s(gsub, input, 2, 1, 1, 1, 1); // glyph 1 has class 1
        U16s(gsub, coverage, 1, 1, 1);
        U16s(gsub, set, 1, 4, 0, 1, 1, nextClass, 1, 0, 1); // one rule: nothing before, itself, the next one; lookup 1
        // Read as a class definition, the subtable itself would put glyph 2 in class 1.
        int count = coverage - Subtable;
        for (int range = 0; range < count; range++)
            if (Subtable + 4 + range * 6 >= set + 18) U16s(gsub, Subtable + 4 + range * 6, 0, 0xFFFF, 1);

        Assert.Equal(new[] { first, 2u }, Shape(gsub));
    }

    // One script with one feature, which turns lookup 0 on. Lookup 1 replaces glyph 1 with glyph 9.
    private static byte[] CreateTable(int lookupType, string script = "DFLT")
    {
        var data = new byte[440];
        U16s(data, 0, 1, 0, ScriptList, FeatureList, LookupList);
        U16s(data, ScriptList, 1);
        Encoding.ASCII.GetBytes(script, data.AsSpan(ScriptList + 2));
        U16s(data, ScriptList + 6, 8, 4, 0, 0, 0xFFFF, 1, 0);
        U16s(data, FeatureList, 1);
        Encoding.ASCII.GetBytes("liga", data.AsSpan(FeatureList + 2));
        U16s(data, FeatureList + 6, 8, 0, 1, 0);
        U16s(data, LookupList, 2, 6, 320);
        U16s(data, LookupList + 6, lookupType, 0, 1, Subtable - LookupList - 6);
        U16s(data, LookupList + 320, 1, 0, 1, 8, 2, 8, 1, 9);
        U16s(data, LookupList + 336, 1, 1, 1);
        return data;
    }

    private static void WriteSingleSubstitution(byte[] data) => U16s(data, Subtable, 2, 8, 1, 9, 1, 1, 1);

    private static uint[] Shape(byte[] gsub) =>
        OpenTypeTextShaper.Shape("ab", new Face(gsub), 16f).Select(static glyph => (uint)glyph.GlyphIndex).ToArray();

    private static void U16(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), checked((ushort)value));

    private static void U16s(byte[] data, int offset, params int[] values)
    {
        for (int index = 0; index < values.Length; index++) U16(data, offset + index * 2, values[index]);
    }

    private sealed class Face(byte[] gsub) : IShapingFontFace
    {
        public int FaceIndex => 0;
        public ushort UnitsPerEm => 1000;
        public uint GlyphCount => 10;
        public uint VariationAxisCount => 0;
        public bool HasActiveVariations => false;
        public bool TryGetTable(OpenTypeTag tag, out ReadOnlyMemory<byte> table)
        {
            table = tag == new OpenTypeTag("GSUB") ? gsub : ReadOnlyMemory<byte>.Empty;
            return !table.IsEmpty;
        }
        public uint GetNominalGlyph(uint codePoint) => codePoint is 'a' or 'b' ? codePoint - 'a' + 1 : 0;
        public bool TryGetVariationGlyph(uint codePoint, uint variationSelector, out uint glyphId)
        {
            glyphId = 0;
            return false;
        }
        public int GetHorizontalAdvance(uint glyphId) => 500;
        public int GetVerticalAdvance(uint glyphId) => 1000;
        public int GetHorizontalOrigin(uint glyphId) => 0;
        public int GetVerticalOrigin(uint glyphId) => 0;
        public bool TryGetNormalizedVariationCoordinate(uint axisIndex, out short coordinate)
        {
            coordinate = 0;
            return false;
        }
        public float GetLayoutVariationDelta(ushort outerIndex, ushort innerIndex) => 0;
    }
}
