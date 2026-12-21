<p align="center">
  <img src="Assets/app.png" alt="Windows Audio Route Map" width="128" height="128" />
</p>

<h1 align="center">Windows Audio Route Map</h1>

<p align="center">
  Real-time Windows audio stack visualizer, path health diagnostics, and live configurator.<br/>
  Traces every audio path from <strong>Applications</strong> → <strong>Client APIs</strong> → <strong>WASAPI Engine</strong> → <strong>APOs / DSP Routers</strong> → <strong>KS Topology</strong> → <strong>Kernel Drivers (.sys)</strong> → <strong>Hardware / Jacks / Bluetooth</strong>.
</p>

---

## Features

- **7-Layer Live Routing Map**
  - Interactive GPU-accelerated zoom/pan canvas with smooth `requestAnimationFrame` camera transitions and mouse-wheel/trackpad zoom.
  - Real-time signal meters, active vs. silent path highlighting, click-only wire labels, and expandable selected node cards with inline Volume, Mute, Default Role (`Device` / `Comms` / `Both`), Spatial Audio, Exclusive Mode (`Ex.A` / `Ex.C`), and SysFx icons.
  - Transparent visibility toggles for **MME / DS / MIDI**, **ASIO**, **KS Devices**, **Loaded MME/DS Links**, **Router Internal Bridges**, **Unplugged / Offline**, **Hide Self**, and **Group Apps per Device**.
  - Accurate **Virtual Cable loopback** (`CABLE Input` → `.sys` → `CABLE Output`) and **Voicemeeter Potato / Banana / Standard** live strip → bus → hardware routing via `VoicemeeterRemote64.dll`.

- **Path Health & Mismatch Diagnostics + 1-Click Auto-Fix**
  - Automatically flags **Sample Rate mismatches** (real `Mix SR ≠ Device SR`, VB-Audio internal SR vs. endpoints, Voicemeeter cross-path, Virtual Cable), **bit-depth truncation**, **channel downmix**, **muted active endpoints/buses/strips**, **`Ex.C` while `Ex.A` is OFF**, **Windows 11 Voice Clarity / Offload / Composite APOs**, **driver problem codes**, and **active driver idle sleep > 0s**.
  - **1-click `Fix`** button beside `Locate` on every auto-fixable issue plus **`Fix All Auto-Fixable`**.

- **Raw Mic Mode (Bypass All Mic Effects)**
  - One-click bypass per mic or across all active mics: sets `Disable_SysFx = 1` (bypasses Windows 11 Voice Clarity `VocaEffectPack` & APOs), turns **Communications Ducking OFF**, enables **Exclusive Mode Bypass Prep** (`Ex.A + Priority`), and disables hardware KS **`IAudioAutoGainControl` (AGC)** and **`IAudioLoudness`** whenever exposed by the driver.

- **Per-App Output & Input Routing + System Tray Quick Mixer (Ultra-Low ~5 MB Idle RAM)**
  - True tray-only host: closing the Route Map window disposes WebView2 completely, leaving only a single ~5 MB background tray process (`--tray` flag supported).
  - Left-click the tray icon anytime for a sleek dark floating mixer that **auto-grows up to full screen height** (scrolls only past screen limit) with **two tabs**: **`Apps`** (collapsible Default OUT/MIC & per-app cards with `Collapse all`/`Expand all`, live meters, volume, mute, per-app OUT/IN dropdowns, and separate per-effect chips) and **`Devices`** (collapsible **Output** & **Input** groups with every device expandable to full Routing Map details & controls: role buttons `Device`/`Comms`/`Both`, `Disable`/`Enable`, sample rate/bit depth format picker, latency/dB readout, and per-effect icon chips).
  - Persistent settings saved automatically to `Documents\AudioRouteMap\settings.json` (OneDrive-synced automatically if Windows Documents is redirected).
  - Single-instance enforcement prevents duplicate `AudioRouteMap` processes from appearing on the map.

- **Multi-Node Selection & Bulk Endpoint Configurator**
  - `Ctrl+Click` / `Shift+Click` nodes to align **Sample Rate / Bit Depth**, **Engine Period (ms)**, **Exclusive Mode**, **SysFx / APO bypass**, **Mute**, **OEM Reset**, and **VB-Audio internal SR** across multiple devices at once.

- **Real Windows Controls & OS Tuning**
  - Per-endpoint hardware format probing (Exclusive `IsFormatSupported`), `IAudioClient3` engine period, per-channel balance, Exclusive Mode bypass status (`audiodg.exe` Shared vs. Exclusive/KS), and Windows 11 `Disable_SysFx` / Voice Clarity (`VocaEffectPack`) bypass.
  - **OS Tuning** panel for **Communications Ducking**, **Accessibility Mono Mix**, **MMCSS** (`SystemResponsiveness`, `Tasks\Audio`, `Tasks\Pro Audio`), and per-driver **`PowerSettings` idle sleep timeout** (`0s` = disable sleep to stop pops/clicks/stutter).
  - Sticky **"Unsaved changes — live refresh paused"** guard so live polls never revert your edits before saving.

- **Native Real-Time VST2 & VST3 x64 Audio Engine (`Plugins` button)**
  - Disabled by default for zero CPU/RAM/scanning overhead; enable anytime with 1 click.
  - Pure C# x64 **native VST2 & VST3 host** (`Native\Vst2Host.cs` + `Native\Vst3Host.cs`, zero C++ SDK dependencies!) running `WASAPI Capture/Loopback → [Serial Plugin Chain: VST2 / VST3 / Built-In DSP] → WASAPI Render` with MMCSS `Pro Audio` thread priority, smooth adaptive clock-drift resampling, lock-free ring buffer, per-stage `In`/`Out` peak metering, latency/CPU/xrun telemetry, and **native plugin GUI windows** (`effEditOpen` / `IPlugView`).
  - **Serial plugin-to-plugin chaining**: wire `Endpoint → Plugin A → Plugin B → … → Endpoint` and run the entire chain inside a single zero-drift real-time WASAPI pipeline with cycle detection.
  - Live-verified against **Denise Audio `Bass XXL.dll` (VST2)**, **`Bass XXL.vst3` (VST3)**, and **ChowDSP `ChowMultiTool.vst3` (VST3)**.
- **Event-Driven CoreAudio Push Watcher & Live Bluetooth Telemetry**
  - `IMMNotificationClient` instant device hot-plug, default switch, and Bluetooth state notifications.
  - Real Bluetooth PnP telemetry via `CfgMgr32`: live `IsConnected` status and HFP **Battery %** (matched by MAC address). *(Note: Windows does not expose active A2DP codec/bitrate via standard PnP/WinRT APIs.)*
- **Extended Voicemeeter DSP Controls, Hardware Tone & Speaker Layout**
  - Inline Voicemeeter `Solo`, `Mono`, `Comp`, `Gate`, `Bus EQ ON/OFF`, `Bus Mode (Normal / Mix A / Mix B)`, and `Restart VM Audio Engine` controls.
  - Physical **Speaker Layout** selector (`Stereo 2.0 / Quad 4.0 / 5.1 / 7.1`) and live **Hardware Tone** sliders (`IAudioBass` / `IAudioMidrange` / `IAudioTreble`) automatically shown on any driver that exposes those KS topology subunits. *(Note: Windows restricts programmatic Spatial Audio engine switching to the companion app owning each format's identity, so Spatial Audio remains read-only.)*

- **5 Deep Inspector Tabs**
  1. `Routing Map`
  2. `Endpoints & Latency`
  3. `APOs & Effects`
  4. `MME / DSound / ASIO / MIDI`
  5. `Kernel Drivers & Bus`

---

## Downloads

Download either build from the [**Releases**](../../releases) page:

- **`AudioRouteMap-v3.0.0-win-x64-framework-dependent.zip`** — Small (~1 MB). Requires [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) and WebView2 Runtime (pre-installed on Windows 11).
- **`AudioRouteMap-v3.0.0-win-x64-self-contained.zip`** — Standalone (~68 MB). Includes .NET 8 runtime; no install required (uses Windows WebView2 Runtime).

> **Note:** Click **Run as Admin** inside the app when editing protected `HKLM` settings (MMCSS, VB-Audio registry, Driver `PowerSettings`).

## Build from Source

Requires **.NET 8 SDK** on Windows 10/11:

```powershell
dotnet build -c Release
```

Output: `bin\Release\net8.0-windows\AudioRouteMap.exe`
