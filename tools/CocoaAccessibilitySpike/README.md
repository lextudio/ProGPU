# Cocoa accessibility spike

Throwaway harness for the macOS accessibility question (see the parent estimate).
It proves the native half end to end, not WPF integration.

## What is proven

`Program.cs` hosts a real `NSWindow`, attaches `ProGPU.Backend.CocoaAccessibility`
with a synthetic tree (button, text field, group + nested static text), then queries
the process's own AX tree from a background thread through `AXUIElement` and asserts:

- the window is exposed with its title;
- `AXGroup` / `AXButton` / `AXTextField` / `AXStaticText` roles appear with
  titles, legacy descriptions ("AXDescription"), values and stable `AXIdentifier`;
- frames are reported in AppKit screen coordinates and lie inside the window;
- the button advertises `AXPress`, `AXUIElementPerformAction` reaches the managed
  `ICocoaAccessibilitySource.PerformPress`, and the nested static text value
  changes from `idle` to `pressed` on the next read.

Run it (macOS, main thread, no accessibility permission needed for a self query):

```bash
dotnet run --project tools/CocoaAccessibilitySpike/CocoaAccessibilitySpike.csproj
```

Expected tail: `[client] PASS` and exit code 0. `PROGPU_AX_TRACE=1` prints every
provider callback.

## Findings that shape the real work

1. A transparent overlay `NSView` added to the window's content view is enough to
   publish a tree; no GLFW view subclassing is needed. The overlay must override
   `hitTest:` to stay mouse-transparent.
2. `NSAccessibilityElement` objects must be strongly retained with stable
   identity. Recreating them per `accessibilityChildren` call makes attribute
   reads fail, and an AX client that releases the returned array leaves a borrowed
   element pointer dangling (this cost the first debugging pass).
3. Attribute reads (`accessibilityRole`, value, label, children, ...) are custom
   getters, so a value change is visible without rebuilding the whole tree.
4. AX callbacks arrive synchronously on the AppKit main thread while the app runs
   its normal event loop. Any WPF peer snapshot used there must be reentrancy-safe
   and must not force layout/render.
5. Frames are content-view top-left points converted through
   `convertRect:toView:` + `convertRectToScreen:`; x64 needs the `msgSend_stret`
   variants.
6. Self-querying needs no TCC grant. VoiceOver / Accessibility Inspector are
   external clients and must be qualified against a real app bundle.

## Verified variants

- `--glfw` attaches to a real Silk/GLFW window instead of a plain `NSWindow` and
  passes the same assertions, so the overlay survives the real host content view.
- `LibreWPF/tools/CocoaPeerAdapterSpike` composes this bridge with real WPF
  `AutomationPeer` nodes (button, text field, check box, list rows) and passes an
  end-to-end `--ax` run, including `AXPress` reaching WPF.

## Not covered (the remaining estimate)

- UIA provider event seam (`UIAutomationProvider` P/Invokes are Windows-only);
- text/table accessibility protocols, VoiceOver scripts and packaging evidence;
- product placement of the WPF peer adapter (see the peer spike README).

## Secure fields and live-region coverage in this spike

- A secure `TextField` node is published with a value but the bridge redacts
  reads (`AXValue` empty, `AXNumberOfCharacters` 0, selected range zero) and
  rejects writes: `AXUIElementIsAttributeSettable` reports false and a write
  leaves the value unchanged.
- Pressing the button raises a live-region change on the status element; the
  in-process observer receives `AXLiveRegionChanged`.
- `AXAnnouncementRequested` is posted on `NSApplication.sharedApplication`; AX
  observers do not reliably receive it here (AppKit routes announcements to the
  system/VoiceOver), so the spike reports it without asserting. The combined
  LibreWPF spike observer does receive it.
