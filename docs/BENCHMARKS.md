# DiyarDesk Benchmarks & Profiling Methodology

This document defines a reproducible methodology for measuring DiyarDesk memory, process tree footprint, and CPU overhead across **Native Rust + OpenGL 3.3 Core** and **WebView2** modes.

---

## 1. Documented Baseline (Windows x64)

Measured on Windows Task Manager comparing full desktop + settings lifecycle on built-in themes:

| Mode | Host Process WS | WebView2 Processes WS | Total Working Set | Notes |
| --- | --- | --- | --- | --- |
| **Native Rust + OpenGL 3.3** (`0 WebView2`) | `~605 MB` | `0 MB` (`0` processes) | **`~605 MB`** | All `msedgewebview2.exe` processes owned by DiyarDesk deterministically terminated |
| **WebView2 Mode** | `~647 MB` | `~1,485 MB` | **`~2,132 MB`** | Host + WebView2 wallpaper + WebView2 settings renderer processes |
| **Delta** | `-42 MB` | `-1,485 MB` | **`~1,527 MB saved (~72%)`** | Constant `O(1)` scaling across Windows Virtual Desktops |

> **Scope note:** The table above reflects the existing v0.5.x Windows baseline. Hardware-specific GPU usage, VRAM, 4K scaling, and multi-monitor profiles vary by driver and GPU architecture; use the harness below to collect and report reproducible numbers on your hardware.

---

## 2. Why Display Resolution & Buffer Count Matter (4K / Multi-Monitor)

A single fullscreen `RGBA8` offscreen framebuffer (`FboTex` / blur / transition pass) consumes:

- **1920 × 1080:** `1920 × 1080 × 4 ≈ 7.9 MB` per buffer
- **2560 × 1440:** `2560 × 1440 × 4 ≈ 14.1 MB` per buffer
- **3840 × 2160 (4K):** `3840 × 2160 × 4 ≈ 31.6 MB` per buffer

DiyarDesk keeps memory bounded across theme switches via `Renderer::evict_inactive_renderers` (`native/diyardesk-gl/src/renderer.rs`) and `ThemeRegistry::evict_except` (`native/diyardesk-gl/src/theme_registry.rs`), destroying inactive theme FBOs/textures immediately and releasing `swww`-style transition textures once a transition completes.

---

## 3. Reproducible Windows Benchmark Script

Use [`tools/benchmark-windows.ps1`](../tools/benchmark-windows.ps1) while DiyarDesk is running on Windows:

```powershell
# Sample current active mode & theme for 15 seconds:
powershell -ExecutionPolicy Bypass -File tools\benchmark-windows.ps1

# Compare Rust OpenGL vs WebView2 on the same theme (requires IPC enabled):
powershell -ExecutionPolicy Bypass -File tools\benchmark-windows.ps1 -Mode rust-gl -Theme solar-system -DurationSeconds 20 -JsonOut bench-gl.json
powershell -ExecutionPolicy Bypass -File tools\benchmark-windows.ps1 -Mode webview2 -Theme solar-system -DurationSeconds 20 -JsonOut bench-wv2.json
```

### Measurement Rules
1. **Warm up for 3 seconds** after switching themes or engine modes before sampling (the script handles this automatically when `-Mode` or `-Theme` is passed).
2. **Count the full owned process tree:** `tools/benchmark-windows.ps1` sums `DiyarDesk.exe` plus all DiyarDesk-owned `msedgewebview2.exe` child/grandchild processes so WebView2 subprocess memory is never hidden.
3. **Normalize CPU %** across logical cores (`delta TotalProcessorTime / (elapsed * logicalCores)`).
4. **Report GPU, driver, resolution, DPI scale, and power mode** (Balanced ~30 FPS vs Eco Mode ~15 FPS).

---

## 4. Target Hardware Benchmark Matrix (Community Submissions)

Submit verified runs using the **[Performance / Benchmark Report](../.github/ISSUE_TEMPLATE/performance_report.yml)** template to fill in verified numbers across GPU tiers:

| Hardware Profile | Display Setup | Engine Mode | Theme | Total RAM (Host + WebView2) | Avg CPU % |
| --- | --- | --- | --- | --- | --- |
| Intel UHD / Iris Xe (iGPU) | `1920x1080` (100% DPI) | Rust OpenGL 3.3 | `papercut` / `solar-system` | *Community run needed* | *—* |
| AMD Vega / Radeon iGPU | `2560x1440` (125% DPI) | Rust OpenGL 3.3 | `papercut` / `istanbul` | *Community run needed* | *—* |
| NVIDIA RTX 3050 / 4050 | `2560x1440` (100% DPI) | Rust OpenGL 3.3 | `lull-focus` / `liquidglass` | *Community run needed* | *—* |
| 4K Single / Dual Monitor | `3840x2160` + `1920x1080` | Rust OpenGL 3.3 | `solar-system` | *Community run needed* | *—* |
