# Overlay cube measurements

Revision `e54bd90` ran on Debian 13 x64 with .NET 10 in Release mode. Both variants used a 960 × 600 Vulkan swapchain with immediate presentation on Mesa llvmpipe (LLVM 19.1.7), a **software renderer**. Xvfb and xcompmgr provided the composited X11 display. The web panel was 210 × 178. No recording ran during timing.

Each row below pairs two fresh processes. Order alternated. Each got two seconds of warmup after readiness and six seconds of sampling. The counts are successful React status requests during the timed interval. Frame intervals include main-loop dispatch, rendering and presentation waits.

| Pair | First | Bare FPS | Overlay FPS | FPS change | Bare p95 ms | Overlay p95 ms | Calls |
|---|---|---:|---:|---:|---:|---:|---:|
| 1 | Bare | 94.5 | 60.7 | -35.8% | 32.80 | 44.55 | 24 |
| 2 | Overlay | 53.8 | 34.2 | -36.4% | 51.02 | 70.20 | 22 |
| 3 | Bare | 39.1 | 48.6 | +24.2% | 78.85 | 47.77 | 22 |
| 4 | Overlay | 90.6 | 48.4 | -46.6% | 35.53 | 56.73 | 23 |
| 5 | Bare | 167.4 | 208.1 | +24.3% | 14.40 | 12.39 | 23 |
| 6 | Overlay | 189.6 | 66.0 | -65.2% | 14.68 | 45.46 | 24 |

## Median of six runs per mode

| Metric | Bare | Overlay |
|---|---:|---:|
| FPS | 92.58 | 54.64 |
| p50 frame interval (ms) | 6.92 | 12.19 |
| p95 frame interval (ms) | 34.16 | 46.61 |
| p99 frame interval (ms) | 65.82 | 95.52 |

The median within-pair FPS change was **-36.1%**. The overlay ran slower in 4 of six pairs. Bare runs ranged from 39.1 to 189.6 FPS. The shared CPU, browser and software graphics stack compete for time. This variation makes an exact overhead estimate unreliable. A Windows hardware run is needed for WebView2 and discrete GPU conclusions.

[Raw measurements](linux-llvmpipe.json) · [Reproduction steps](README.md#measure)
