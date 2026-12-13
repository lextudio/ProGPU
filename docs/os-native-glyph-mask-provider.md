# OS-native glyph masks through a provider

Date: 2026-12-13

## Problem

On macOS and Linux every glyph pixel comes from ProGPU's own rasterizer: its
sfnt reader, outline hinting and analytic grayscale coverage, followed by the
text shader's gamma/contrast transfer. Small code text therefore looks thinner
and more Windows-like than text drawn by AppKit, Xcode or a browser. Chrome
(Skia) and Firefox (WebRender) take the opposite route on macOS: CoreText draws
the glyph mask and the engine composites it on its own GPU path. This document
adds that route to ProGPU without moving layout or compositing out of ProGPU.

The design is clean-room. Skia's and WebRender's public documentation and
observable behavior informed the approach; no foreign source was copied or
translated. CoreText and CoreGraphics are called only through Apple's public
API.

## Where coverage is produced today

All grayscale glyph coverage passes through one function:
`GlyphAtlas.GetOrCreateGlyphByIndex(font, glyphIndex, size, subpixelX,
preferGlyphAtlas)` in `src/ProGPU.Text/GlyphAtlas.cs`. The compositor calls it
from `CompileGlyphRunCommand` (`src/ProGPU.Scene/Compositor.cs`) after
`ResolveTextPlacement` has snapped the pen to the physical pixel grid and picked
a quarter-pixel horizontal phase (`subpixelX` 0-3).

For a cache miss the atlas:

1. derives the raster box from the outline bounds at `size` (physical pixels),
   padded by 4 pixels: origin `(xStart, yStart)` relative to the pen and
   baseline, size `W x H`;
2. allocates an R8 atlas region (`TryAllocateAtlasRegion`);
3. fills it by one of three mechanisms selected by `GpuComputeExecutionPath`:
   - GPU compute (`GlyphRasterizer.wgsl` via `RasterizeGpuGlyph`), the default,
     which writes packed coverage to a ring buffer and copies it to the atlas;
   - the raster-shader path for adapters without compute;
   - the explicit CPU paths (`RasterizeGlyphCoverageCpu`, scalar or SIMD; see
     `GLYPH_CPU_FALLBACK_SIMD_RESEARCH.md`), which upload with
     `WritePixelsSubRect`;
4. caches a `GlyphInfo` under `GlyphKey(font, glyphIndex, size, subpixelX)`.

Gamma and contrast are not part of the coverage. The text shader applies them
when sampling (`text_coverage_to_alpha` in
`src/ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl`:
`pow(clamp(a * contrast), gamma)`, defaults `Compositor.DefaultTextGamma = 1.43`
and `DefaultTextContrast = 1.15`), or the source grayscale transfer when a
command selects it (`GlyphCoverageTransferPolicy`). Hinted-geometry glyphs
(`GlyphAtlas.HintedGeometry.cs`) and color/bitmap glyphs use separate entry
points and are out of scope.

The provider plugs in at step 3: after the box is fixed and the region is
allocated, before the built-in mechanisms.

## Division of labor

- **LibreWPF owns the policy**: which rasterizer each OS uses and with which
  settings. macOS: CoreText with font smoothing. Linux: follow fontconfig
  (`hintstyle`, `rgba`, `lcdfilter`), later possibly through FreeType. Windows
  uses Microsoft's WPF (DirectWrite/ClearType) and is not touched.
- **ProGPU owns the mechanism**: the provider interface, the atlas, cache,
  upload, tinting and compositing. Its own rasterizer stays the default and the
  fallback for anything a provider declines.

## Provider contract

```csharp
public readonly record struct GlyphMaskRequest(
    TtfFont Font, ushort GlyphIndex, float PixelSize, float SubpixelX,
    int OriginX, int OriginY, uint Width, uint Height, bool LightInk = false);

public interface IGlyphMaskProvider
{
    bool CanRasterize(TtfFont font, ushort glyphIndex, float pixelSize);
    bool TryRasterize(in GlyphMaskRequest request, Span<byte> coverage);
}
```

- Inputs: the face (`TtfFont`, including its face index in a collection), the
  glyph id ProGPU's shaping produced, the em size in physical pixels, the
  horizontal subpixel phase, and the raster box ProGPU already chose.
- Output: top-down A8 coverage of exactly `Width * Height` bytes. It is final
  coverage: the atlas marks the entry `GlyphInfo.HasFinalCoverage` and the
  compositor applies no gamma or contrast to it. The origin is implied by the
  box, so a provider cannot move a glyph.
- `LightInk` asks for the mask of light text on a dark background (see below).
- `CanRasterize` is cheap and decides eligibility; `TryRasterize` may still
  return false (for example when the OS cannot load the face) and the atlas
  then falls back to its own rasterizer for that glyph.
- `GlyphAtlas.MaskProvider` holds the provider. Changing it calls
  `GlyphAtlas.Clear()`, which advances the atlas generation, so retained scenes
  rebuild their glyphs on the next frame; set it between frames.
- The compositor offers a glyph to the provider only for `Grayscale` text
  (`allowMaskProvider`). ClearType text would sample a grayscale mask with
  subpixel offsets, and aliased text has its own threshold transfer.
- An RGB (LCD) mask is a later extension: it needs a second output format and
  the existing ClearType shader branch, not a different contract shape.
- The transform input is reduced to "axis-aligned, no transform" in this first
  contract: only such glyphs reach the atlas path the provider sits on (see
  below). A transform field is added when a provider can honour it.

## Layout stays with WPF and ProGPU

Glyph ids, advances, kerning, positions, line metrics and the raster box come
from ProGPU's shaping and font tables, never from CoreText. CoreText only fills
pixels inside a box ProGPU picked, at a pen position ProGPU picked. Text
therefore measures, wraps, hit-tests and selects identically whichever
rasterizer draws it, and switching rasterizer never reflows a document. A glyph
whose CoreText ink extends past the padded box is clipped; at editor sizes the
4-pixel pad covers smoothing dilation.

## Which text goes to the OS rasterizer

Only small, axis-aligned text:

- The compositor already sends rotated, skewed, mirrored, CFF-upscaled,
  zoomed-beyond-atlas and explicitly vector text to
  `CompileVectorGlyphFallback`, before the atlas is asked. That text never
  reaches a provider and stays on the GPU path.
- `CanRasterize` additionally bounds the em size (`MinPixelSize` 6 to
  `MaxPixelSize` 48 physical pixels by default; the policy can narrow it).
  Large text gains nothing from OS hinting or smoothing and is cheaper on the
  GPU rasterizer.
- The CoreText provider declines variable-font instances (it would need the
  instance's variation coordinates; a later step) and glyphs with color layers.
- Animated transforms are not special-cased: while a transform is rotated or
  scaled the compositor uses the vector path; when it settles the next
  compile hits the atlas again.

## Cache key: subpixel buckets and DPI

The key stays `(font instance, glyph id, physical size, phase byte)`. The phase
byte keeps the quarter-pixel phase in bits 0-1; bit 7 marks a provider-eligible
request and bit 6 light ink, so provider masks, light-ink masks and built-in
coverage of the same glyph never share an entry.

- Subpixel position: the compositor quantizes the horizontal pen phase to four
  buckets (0, 0.25, 0.5, 0.75 px). The provider receives the bucket's phase and
  draws CoreText at that fractional pen position with subpixel positioning on
  and quantization off, so each bucket is a distinct CoreText mask. No vertical
  buckets: the baseline is snapped.
- DPI: the key uses physical pixel size (`fontSize * dpiScale`), so 1x and 2x
  displays, or a window moving between them, get separate entries. CoreText is
  always called with the physical size and an identity transform; it never
  sees a DIP size plus a scale.
- The provider's identity is not in the key, so changing the provider clears
  the atlas (see the contract above).

## Gamma and stem darkening are applied once

CoreText's smoothed mask already contains Apple's stem darkening and its
intended tone curve; applying ProGPU's shader transfer on top would darken
twice. The atlas sets `GlyphInfo.HasFinalCoverage` on provider entries, and
`Compositor.CompileGlyphRunCommand`/`CompileTextCommand` then encode the glyph
instance with `GlyphCoverageTransfer.DirectBackgroundExponentStep(16)`. That
existing transfer computes `alpha = 1 - (1 - coverage)^e` with `e = 1.0`, the
identity (quantized to bytes), so the shader applies neither the legacy
`pow(clamp(a * 1.15), 1.43)` nor a command's own transfer. No shader changes.

### Light text on dark backgrounds

macOS draws light ink heavier than dark ink. Measured with Menlo through
`CTLineDraw`, total white ink on black exceeds total black ink on white by
21-22% at 12-14 px and 12-16% at 24-28 px. A mask rasterized black on white
and blended as light text would therefore look thinner than AppKit in a dark
theme. The provider is asked for a separate light-ink mask (`LightInk`): the
compositor classifies a solid brush with Rec. 709 luma above 0.5 as light, and
CoreText draws such glyphs white on black, coverage `mean(R, G, B)`. This is
the luminance-dependent mask selection Skia's documentation describes;
gradient and other non-solid brushes use the dark-ink mask.

ProGPU's own dilation or emboldening must not be added to native masks either;
synthetic bold (the compositor's second pass) is unaffected because it is a
placement offset, not a coverage change.

## How the CoreText provider draws

`CoreTextGlyphMaskProvider` (`src/ProGPU.Text/CoreTextGlyphMaskProvider.cs`):

- Loads the face from `TtfFont.FontData` with
  `CTFontManagerCreateFontDescriptorsFromData`, picking `FaceIndex`, so
  collections such as Menlo.ttc work and the drawn face is byte-identical to
  the face ProGPU shaped with. One descriptor per font and one `CTFont` per
  physical size are cached.
- macOS does not apply font smoothing in an alpha-only bitmap context, so each
  glyph is drawn black on an opaque white 32-bit RGB context with smoothing,
  antialiasing and subpixel positioning enabled and subpixel quantization off.
  Coverage is `255 - mean(R, G, B)` (dark ink) or `mean(R, G, B)` when drawn
  white on black (light ink). This is the same technique Skia's macOS scaler
  context is documented to use.
- Coverage is copied into the atlas region with `WritePixelsSubRect`, the
  upload path the CPU rasterizer modes already use; GPU-raster failure tickets
  are not taken for such entries.

## Deterministic screenshots and pixel tests

- `PROGPU_FORCE_BUILTIN_GLYPH_RASTERIZER=1` (or
  `GlyphAtlas.ForceBuiltInRasterizer = true`) ignores every provider. Pixel and
  screenshot suites set it so their references stay independent of the macOS
  version and the user's smoothing preference.
- Tests that cover the provider compare against references captured per macOS
  major version, or assert structural properties (ink inside the box, matching
  ink between subpixel buckets within a tolerance) rather than exact bytes.
- LibreWPF exposes the policy as `ProGpuWpfTextRendering.UseNativeGlyphRasterization`
  (AppContext switch `ProGPU.Wpf.UseNativeGlyphRasterization`), default off; the
  environment override above wins over it.

## Linux follow-up

The same contract carries a fontconfig/FreeType provider: LibreWPF reads the
fontconfig pattern for the face (`hintstyle`, `antialias`, `rgba`,
`lcdfilter`) and configures the provider; FreeType renders A8 (or LCD with the
RGB extension) at the requested phase via `FT_Outline_Translate`. Nothing in the
atlas changes.

## Prototype results (2026-12-13)

Menlo 12/13/14 DIP at 1x and 2x, one line of C#. Rows per size: A ProGPU CPU
coverage with the default shader transfer, B CoreText provider (smoothing) in
ProGPU's boxes and positions, C CoreText without smoothing, D the same line
drawn natively by `CTLineDraw`. B matches D in stem weight and shape; A is
visibly lighter, which is the complaint this work addresses. Advances are
ProGPU's in A-C and CoreText's in D and agree for this font.

## Variable fonts, protected system faces and CFF

- A variable-font instance is drawn at its axis coordinates: the provider applies
  every axis of `TtfFont.VariationSettings` with
  `CTFontDescriptorCreateCopyWithVariation`. The default instance gets each
  axis's `fvar` default explicitly, because CoreText does not necessarily draw a
  face loaded from data at its defaults (SF Pro came out at its lightest
  weight). Checked with SF Pro at wght 100, 400 and 900: CoreText ink is
  1.09-1.45x ProGPU's at every weight (font smoothing), not a fixed weight.
- CoreText refuses to load some system faces from memory (the reserved UI faces
  such as PingFang UI return no descriptors). When `TtfFont.FilePath` is known
  the provider loads the file's descriptors instead and picks the one with the
  same PostScript name, glyph count and em size; otherwise the glyph stays on the
  built-in rasterizer.
- The compositor sends CFF glyphs down the vector path. A provider-eligible CFF
  glyph (`GlyphAtlas.CanUseMaskProvider`, grayscale text) now stays in the atlas,
  so Hiragino and other CFF faces get CoreText masks too.

## End-to-end check (2026-12-13)

OpenDevelop's Debug build with LibreWPF's switch on, overlaid with ProGPU
built from source: Latin text in the editor, document tabs, pad headers and the
status bar is drawn by CoreText in the light and dark themes, at unchanged
positions. CJK text in the editor falls back to Maple Mono CN (OpenDevelop's
editor family is `OpenMono, Maple Mono CN`) and is drawn by CoreText as well.
On macOS the menu bar is AppKit's own and unaffected.

## Remaining work

1. Native C++/Rust ports if the provider is proposed upstream, as
   `CONTRIBUTING.md` requires for cross-implementation features.
2. First-use cost: one CoreGraphics context per glyph miss; batch misses into
   one context if profiling shows stalls when a large file first scrolls in.
3. A Linux provider driven by fontconfig (see above).
4. Faces whose outlines ProGPU cannot read (Apple's `hvgl` table in PingFang
   UI) are never chosen by ProGPU's font fallback, so CoreText cannot help
   there without a layout change.
