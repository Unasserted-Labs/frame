# FRAME overlay cube

A native BRUTAL / GLFW / Vulkan window hosts a 210 × 178 web panel. React sends commands through FRAME's local document bridge and requests the current frame rate four times a second. The cube uses a procedural vertex shader and a single draw. No game frames travel through the bridge.

## Run from the repository root

Install Python 3, Node 22+ with npm, .NET 10, a Vulkan driver and `glslangValidator` on PATH (Vulkan SDK or glslang-tools). On Windows x64 use the Visual Studio C++ desktop workload, Windows SDK and WebView2 runtime. On Linux x64 use a composited X11 desktop with GTK 3, WebKitGTK 4.1, libnotify development packages and pkg-config. On a Wayland desktop use an X11 session for this preview. The build fetches dependencies and the official white BRUTAL logo, verifies its digest and prepares the offline assets.

```sh
python samples/OverlayCube/build.py
dotnet run -c Release --no-build --project samples/OverlayCube
dotnet run -c Release --no-build --project samples/OverlayCube -- --bare
```

Use **Recolor** or **Pause** in the panel. Drag in the viewport to orbit. Escape quits. F11 requests GLFW monitor switching. Desktop composition must remain enabled for the panel to appear. Avoid exclusive fullscreen. The BRUTAL notice, license and splash are required for this sample. See [BRUTAL branding](https://ahwoo.com/brutal-branding) and the licenses supplied by the NuGet packages before redistribution.

## Integrate with another renderer

Reference `src/Frame.Overlay`. Keep your native top-level window alive for the entire FRAME loop. Start on the main thread (STA on Windows). Pass its HWND or X11 window ID. Use a local file URI or IPv4 loopback HTTP origin. Load frame.js before the application and wait for frame-ready before calling commands. The renderer, its graphics device, presentation and native input belong to the host application.

```csharp
using Frame.Overlay;

var app = FrameOverlay.Create("Inspector");
app.Run(ui =>
{
    var panel = ui.Attach("tools", nativeHandle, localPage, 300, 180, 16, 16,
        view => view.Bind("reset", () => { ResetView(); return "ok"; }));
    void Tick()
    {
        if (!RenderAndPoll()) { ui.Exit(); return; }
        ui.Post(Tick);
    }
    Tick();
});
```

The returned FrameWindow supports binding, events, resize, show, hide and close. Use separate panels for separate interactive areas. Transparency is visual. Pointer events anywhere inside a panel belong to the browser, including empty CSS areas. Outside, the viewport receives native input. This preview targets pointer controls, keeps keyboard focus in the game and does not implement keyboard text entry, per-pixel hit testing, automatic edge anchors, occlusion clipping or XR composition. The application is responsible for bounds and owner lifetime. X11 uses a transient RGBA window, Windows uses an owned DirectComposition popup. macOS and native Wayland attachment are unsupported.

## Measure

[Linux software Vulkan measurements](BENCHMARK.md)

```sh
python samples/OverlayCube/benchmark.py --pairs 6 --seconds 6 --output measurements.json
```

Each pair starts two fresh processes, with order reversed every pair. Both show the same startup logo before measurement. The overlay run waits for a React mount acknowledgement. Each run warms up for two seconds and reports host frame intervals in ms, average FPS, adapter, present mode and successful HUD calls. The harness rejects crashes, wrong modes, changing dimensions or adapters between runs and stale HUDs. Keep the window visible and leave input alone. The summary reports the median of run-level statistics. The median within-pair change compares FPS in each pair before taking the median. Immediate presentation is preferred with FIFO fallback. FPS measures the application loop including presentation waits, independent of monitor refresh in immediate mode. It does not measure GPU execution time or input latency.

The bare loop calls GLFW directly. The overlay loop adds FRAME dispatch, web processes, compositing and the polling workload. Their combined cost is the quantity under test. This sample has no Vox3D workload. A busy main thread can delay web input. For a larger game, benchmark a separate render worker with bounded state snapshots.
