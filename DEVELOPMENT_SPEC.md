# SoundGuard — Development Specification

**Revision 3 (approved stack + strict offline-only requirement) — December 2026**

This document replaces the previous SoundGuard development prompt and architecture completely.
It is the single source of truth for design, implementation, and testing.
If this document conflicts with any earlier instruction, this document wins.

---

## 0. Mission

Build **SoundGuard**, a lightweight Windows desktop utility that monitors the user's microphone, shows the live input level in dBFS, alerts the user when the volume stays above a limit, and keeps history.

The application must:

- Be a real, working Windows desktop application. It must not be a mockup.
- Use the actual microphone of the computer.
- Use **WASAPI shared mode** so that other applications can use the same microphone at the same time.
- Run quietly in the background and stay light on CPU and memory.
- Never save audio recordings.
- **Operate fully offline (offline-only).** Never access the internet for any purpose. Outbound network access for the executable is blocked by a Windows Firewall rule created during setup (Section 8).

Do not start by generating another HTML prototype. The supplied HTML/CSS/JavaScript code is a **visual reference only** (see Appendix A). It is rebuilt in WPF and XAML and is not shipped or embedded in the application.

---

## 1. Approved Technology Stack (FINAL)

| Component | Technology |
|---|---|
| Language and Runtime | C# with .NET 10 (LTS), `net10.0-windows` |
| Desktop UI | WPF |
| Microphone Capture | NAudio.Wasapi (`WasapiCapture`) |
| Audio Capture Mode | WASAPI Shared Mode |
| System Tray | H.NotifyIcon.Wpf |
| History and Statistics | SQLite (`Microsoft.Data.Sqlite`) |
| Application Settings | Local JSON file (`System.Text.Json`) |
| Windows Startup | Current user's Startup Registry Entry (`HKCU\...\Run`) |
| Offline Operation | Offline-only: no network code; Windows Firewall outbound block rule for `SoundGuard.exe` |
| Packaging | `dotnet publish` (Release, win-x64, self-contained) |

### 1.1 NuGet packages (pin these versions)

| Package | Version | Use |
|---|---|---|
| `NAudio.Wasapi` | 3.3.0 | WASAPI capture and device enumeration. Pulls `NAudio.Core` 3.3.0. |
| `H.NotifyIcon.Wpf` | 2.3.2 | System tray icon and context menu. |
| `Microsoft.Data.Sqlite` | 10.0.15 | SQLite storage. |

Notes:

- NAudio.Wasapi 3.3.0 targets `net9.0` and works from `net10.0-windows`. Check NuGet for a newer stable 3.x release at install time. Do not pick 22.0.0: it depends on the older NAudio.Core 2.2.0.
- Do not add other frameworks or packages unless a real technical limit requires it. If you add a package, write the reason in `README.md`.
- `System.Text.Json` is part of .NET. Use it for JSON settings. Do not use `System.Net.Http` or any other network type (Section 8.1).
- Restore all NuGet packages at build time only. The published application bundles every library it needs and never downloads anything at runtime (Section 8.2).

### 1.2 Forbidden (removed from this project)

Do not use any of these anywhere in this project:

- Python, PySide6, SoundCard, QtWebEngine, PyInstaller (old stack, discarded).
- HTML/CSS/JavaScript embedding, WebView2, Electron, Node.js, React.
- Cloud services, remote APIs, telemetry, analytics, crash reporting, usage tracking.
- Automatic update checks, background downloads, online license checks or activation, remote logging.
- Any network code: `System.Net.*`, `HttpClient`, `WebRequest`, `WebClient`, `Socket`, `TcpClient`, `UdpClient`, `Dns`, `HttpListener`, `WebSocket`, `Windows.Networking`, or any package that opens connections (Section 8.1).
- External URLs or online assets: fonts, images, icons, scripts, styles (Section 8.2).
- Extra UI frameworks (WinUI 3, MAUI, Avalonia) or MVVM frameworks (CommunityToolkit.Mvvm, Prism).

The project folder must contain only C#/.NET project files, XAML, setup and tool scripts, and the docs described in Section 9.

### 1.3 Build environment (verified on this machine)

- .NET SDK 10.0.103 is installed.
- `Microsoft.WindowsDesktop.App` 10.0.x is installed.
- Target: `net10.0-windows`, x64, WPF enabled, nullable enabled.
- Internet access is needed only on the development machine, and only at build time (`dotnet restore` / publish). The built application never needs it.

### 1.4 Offline-only rule (summary)

SoundGuard is **offline-only**, not offline-first. It must never access the internet, and it must **never** get an option to enable network access later. This rule is enforced in four ways:

1. No network code, no network packages, no external assets (Sections 8.1 and 8.2).
2. All dependencies are bundled at build time in a self-contained publish (Sections 7.5 and 8.2).
3. A Windows Firewall outbound block rule for `SoundGuard.exe` applies to the Domain, Private, and Public profiles (Section 8.3).
4. Every release passes **runtime network testing** in Stage 11 (socket checks, disconnected and reconnect tests, NetProbe control test) in addition to a static scan. The scan is only a guard (Sections 8.5 and 11.3).

---

## 2. UI Migration (HTML reference → WPF)

The supplied HTML/CSS/JavaScript (Appendix A) is the visual reference. Rebuild the complete interface in WPF/XAML and keep the design language, layout, visual hierarchy, navigation, and interactions.

### 2.1 Design tokens

| Token | Value | Use |
|---|---|---|
| Accent `--v` | `#8D89E8` | Ring, chart line, nav highlight, sliders, chart dot |
| Alert red `--red` | `#FF777C` | Loud ring glow, alert accent, "Above the limit" value |
| Text `--text` | `#E9E9F2` | Main text |
| Muted `--mute` | `#8B8B9E` | Labels, small text, inactive nav |
| Line `--line` | `#FFFFFF12` | Panel borders and row separators |
| Panel `--panel` | `#0E0E15` | Cards, buttons, selects |
| Window | `#08080D` | App window background |
| Page base | `#030305` | Deep background |
| Ambient glow 1 | `#1A1A28` at 90% 20% | Radial gradient behind the window |
| Ambient glow 2 | `#141224` at 0% 100% | Radial gradient behind the window |
| Selected nav | `#1A1930` with 3 px left bar `#8D89E8` | `aria-current` style |
| Pressed range button | `#4A477F` | 1h / 6h / 24h toggle |
| Online dot | `#4FBF7A` | Monitoring status pill |

- Font: `Segoe UI Variable Text`, fallback `Segoe UI`, 14 px, line height 1.45.
- Numbers: `tabular-nums` equivalent (`Typography.NumeralAlignment="Tabular"`).
- Corner radii: window 16, panels 14, buttons/inputs 8, pills 20, alert card 18.
- Dark theme only.

### 2.2 Window shell

- Default size 1080 × 680. Minimum size 900 × 600. Resizable. Centered on first start. Remember last size/position/state? Optional; not required.
- Custom title bar (the WPF window uses `WindowStyle="None"` and `AllowsTransparency` is **not** needed; use a normal opaque window with custom chrome):
  - Height about 58 px, padding 14 × 24.
  - Waveform icon (30 px, accent color), title "SoundGuard" (18 px, SemiBold).
  - Window buttons on the right: Minimize (−), Maximize/Restore (□), Close (✕). Style them like the prototype's `−□✕` text controls.
  - Drag the title bar to move the window (`DragMove`). Double-click toggles maximize. When maximized, corner radius becomes 0.
  - Close and Minimize go to the system tray when "Minimize to system tray" is on (see Section 7.1). Otherwise they act as normal minimize and exit.
  - A `WindowChrome` or native resize border must allow resizing on all edges.
- Window background `#08080D` with a 1 px border `#FFFFFF24` and a soft outer shadow where possible. On Windows 11, ask DWM for rounded corners (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`); otherwise keep square corners.

### 2.3 Layout

- Left navigation, width 190 px:
  - Buttons: `⌂ Dashboard`, `◷ History`, `⚙ Settings`, `ⓘ About`.
  - Inactive: muted text, transparent background. Selected: background `#1A1930`, text `#E9E9F2`, 3 px accent bar on the left edge, right corners rounded 10 px.
  - Bottom status pill (background `--panel`): green dot + status text ("Monitoring…", "Paused", "Microphone unavailable", …) from Appendix B.
- Right content area: scrollable, padding 0 16 16 8, sections stacked with 12 px gap.
- Panels: `--panel` background, 1 px `--line` border, radius 14, padding 16 × 20.
- `h1` section titles: 20 px.
- Hero and strip panels: 3 equal columns, centered text, 1 px vertical separators between columns.

### 2.4 Sections (keep the prototype structure)

#### Dashboard (`DashboardView`)

1. **Hero panel**
   - Column 1: round mic button (ring), 108 px, 4 px accent border, soft accent glow (`DropShadowEffect`), mic icon inside. Click = pause / resume monitoring. When live level is over the threshold, the ring turns red `#FF777C` with a red glow. Label "Live volume" and the value (dBFS, one decimal, e.g. `-32.4 dBFS`). Small line under it: `Peak -6.2 dBFS`. When paused or unavailable, value is `—`.
   - Column 2: label "Average (1h)", big value in dBFS, small line `15 s: -38.2 dBFS` (rolling average).
   - Column 3: label "Limit", big threshold value in dBFS, small text `Manual` or `Auto (+13 dB)`.
2. **Volume trend panel**
   - Header: "Volume trend" on the left; range buttons `1h` `6h` `24h` on the right (pill pressed state `#4A477F`; only one is pressed).
   - Chart 190 px high, left margin for y labels. Y axis in dBFS: fixed range −80 to 0, labels `0`, `-20`, `-40`, `-60`, `-80`. Five horizontal grid lines `#FFFFFF10`.
   - Area fill `#8D89E822`, line `#8D89E8` 2 px, threshold line `#C9C9D8` dashed (7 6) at the current threshold (clamped into view).
   - Hover: nearest point dot (11 px accent, 2 px white border) and tooltip (`#1B1B27`, radius 8) showing time and dBFS.
   - X axis: 5–6 time labels spread across the range. Gaps show a break in the line (no fake data while paused or not monitoring).
   - Chart range data: 1h → 5 s buckets (max 720 points), 6h → 1 min buckets (360 points), 24h → 5 min buckets (288 points). Live data comes from the in-memory ring buffers; on startup, prefill from SQLite `volume_buckets`.
   - Redraw at most 1 time per second. **Do not redraw while the window is hidden/minimized to tray.** Refresh once when restored.
3. **Strip 1**: "Above the limit for" (red value, today's total, `m:ss` or `h:mm:ss`) · "Last alert" (`Never` or relative time, e.g. `2 min ago`) · "Alerts today".
4. **Strip 2**: "Loudest" · "Quietest" (today's max / min live RMS in dBFS; `—` if none) · "Monitoring for" (current session duration `h:mm:ss` or `m:ss`).
5. **Footer**: `Preview notification` button + muted status text (e.g. "Monitoring · Microphone (…) · WASAPI shared mode", or the current problem with microphone).

#### History (`HistoryView`)

- `h1` "History".
- Panel with a table: `Day | Monitored | Average | Above limit | Alerts`, newest day first. Data from SQLite `daily_stats` (last 14 days, including today). Empty state: a muted "No history yet." row.
- Optional second panel "Recent alerts": `Time | Level | Limit | Mode` from `alerts` (latest 20). Keep it simple and in the same style.

#### Settings (`SettingsView`)

Rows: label left, control right, 1 px bottom separator, 9 px vertical padding.

| Row | Control | Range / default |
|---|---|---|
| Microphone | ComboBox of active capture devices (+ "System default") | default = system default |
| Input sensitivity | Slider | −20 … +20 dB, step 1 dB, default 0 |
| Set limit from my average | CheckBox | default off |
| Margin above average | Slider | 5 … 30 dB, step 1, default 13 (enabled only in Auto mode) |
| Manual limit | Slider | −60 … 0 dBFS, step 1, default −18 (enabled only in Manual mode) |
| Alert after loud audio for | ComboBox | 0.5 s (default), 1 s, 2 s, 3 s |
| Show notifications | CheckBox | default on |
| Alert duration | ComboBox | 3 / 5 / 8 seconds (default 5) |
| Alert cooldown | ComboBox | 10 s / 30 s (default) / 2 min |
| Launch on Windows startup | CheckBox | default off |
| Start monitoring automatically | CheckBox | default on |
| Minimize to system tray | CheckBox | default on |

- When the selected device is a Bluetooth hands-free device, show a small muted hint: "Bluetooth microphones can lower playback quality while monitoring." (see Section 3.6).
- Every change applies immediately and is saved to JSON (debounced, see Section 6.2).
- The prototype's 0–100 scale is replaced by dBFS everywhere. Do not label values as dB SPL.

#### About (`AboutView`)

- `h1` "About SoundGuard".
- Text: "Audio is analyzed locally. Actual calibrated room decibels are not displayed." (keep).
- Version, short privacy note ("No recordings are saved. No data leaves this computer."), storage paths, and the license note for NAudio, H.NotifyIcon, and SQLite. Keep it short.
- **Offline protection panel** (dark panel, same style):
  - Status line from `OfflineProtectionService` (exact texts in the 8.3 table): green only after all six checks pass for the current exe; red "not verified" for a missing rule, a stale path, cancelled setup, or firewall off; muted for unknown. Never green unless verified.
  - Short line: "SoundGuard has no network code and never accesses the internet."
  - Button `Set up offline protection` (or `Repair offline protection` when the rule is missing or stale; `Verify offline protection` when it is already correct). It runs the setup script with one UAC prompt and waits for the real result.
  - Show the real result: success, failure message, or "cancelled by user". If setup fails or is cancelled, show the message in red (`#FF777C`) and keep the rule status honest. Never claim protection that was not verified.

### 2.5 WPF implementation notes

- `MainWindow` hosts the title bar, nav, status pill, and a `ContentControl` that shows the selected view.
- Use `RadioButton`s (or a simple selected index) for navigation. Keep one instance of each view and toggle `Visibility`, so chart state and scroll position stay.
- Custom-draw the chart in a small `FrameworkElement` (`Controls/VolumeChart.cs`) with `OnRender` and `StreamGeometry`. Do not add a chart library.
- Use styles in `Resources/Theme.xaml`. Restyle `Button`, `ComboBox`, `Slider`, `CheckBox`, `ScrollBar` for the dark theme. Native dark title bars do not matter because the title bar is custom.
- The floating alert is a separate `Window` (Section 5), not part of the main window.
- Use `PerMonitorV2` DPI awareness in `app.manifest`.
- Update UI from the UI thread only. Use a 100 ms `DispatcherTimer` for numbers (10 Hz). Do not raise property-change events when the rounded display text did not change.

---

## 3. Microphone Capture (critical requirement)

### 3.1 General rules

- Use `NAudio.Wasapi` only (`MMDeviceEnumerator`, `WasapiCapture`).
- Data flow: `DataFlow.Capture`, state `DeviceState.Active`.
- **Always use WASAPI shared mode** (`WasapiCapture.ShareMode = AudioClientShareMode.Shared`, which is the default). Never request exclusive mode. Never call exclusive-mode APIs.
- Use the device mix format (`WasapiCapture` default constructor). Do not force a format. Downmix to mono in code.
- Processing chunk size: 20–50 ms. Target 20 ms (960 frames at 48 kHz; if the mix rate differs, 20 ms of frames at that rate, rounded to the block align).
- Capture runs on NAudio's background thread. Keep the `DataAvailable` handler very short (see Section 9.3).
- Process audio in memory only. Discard the raw buffer right after the RMS/peak calculation. Never write audio to disk, never keep a recording buffer, never send audio anywhere.

### 3.2 Device management (`AudioDeviceManager`)

- List active capture devices: `MMDeviceEnumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)`.
- Show `FriendlyName`; store the stable endpoint `ID`. Store both in settings (ID is the key, name is for display/fallback).
- "System default" = default capture device for communications if available, else the default capture device. Follow changes of the default device.
- Register an `IMMNotificationClient` with `MMDeviceEnumerator.RegisterEndpointNotificationCallback` to get device added/removed/state-changed/default-changed events. Refresh the device list in the UI when it changes.
- Microphone selection changes: stop the current capture, release it, start capture on the new device. Keep the selected device if it still exists.

### 3.3 Start / pause / resume

- **Start/Resume**: create `WasapiCapture` for the selected device, attach `DataAvailable` and `RecordingStopped`, call `StartRecording()`.
- **Pause**: call `StopRecording()`, dispose the capture object, and release the device. While paused, the microphone is not held (important for Bluetooth and for other apps). Status = Paused.
- Monitoring continues while the main window is minimized/hidden to the tray. Only capture errors, pause, or exit stop it.

### 3.4 Errors, conflicts, disconnection, reconnection

Handle these cases explicitly. The app must never crash because of them.

| Case | Detection | Behavior |
|---|---|---|
| Device removed / unplugged | `RecordingStopped` with `COMException` (`AUDCLNT_E_DEVICE_INVALIDATED` 0x88890004), or endpoint notification `OnDeviceStateChanged`/`OnDeviceRemoved` for the active device | Release capture, status `DeviceUnavailable` ("Microphone disconnected — waiting for it to return…"), retry every 2 s. When the same endpoint ID returns active, restart capture automatically. If it does not return within 30 s and the user chose "System default", fall back to the current default device. |
| Device taken in exclusive mode by another app | Start/initialize fails with `AUDCLNT_E_DEVICE_IN_USE` (0x8889000A) or `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED` (0x8889000E), or `RecordingStopped` with a device-in-use error | Status `ExclusiveConflict` ("Microphone is in exclusive use by another application — waiting…"), retry every 2 s, resume automatically when it becomes free. |
| Unsupported format / other init error | Any other `COMException` / `Exception` from capture start | Release capture, status `Error` with a short message, retry every 2 s (max backoff 5 s). |
| No capture devices at all | Device list empty | Status `DeviceUnavailable` ("No microphone found."), retry every 2 s. |
| Device busy at app start | Start throws | Show the status above; do not show a crash dialog; keep the UI usable. |
| Pause / resume | User clicks the ring or tray menu | Clean stop and clean start. |

- All retries use a single timer/loop in `MonitoringService`. Log each failure once per state change (not every retry) to a small in-memory log or `Debug.WriteLine`. Do not spam the UI.
- On stop: unsubscribe events, call `StopRecording()` if recording, dispose the capture, and release the `MMDevice`/enumerator objects.

### 3.5 Simultaneous access (must be tested, not assumed)

Shared mode is the default because other apps must be able to capture at the same time.

Before building the full UI, build the capture test tool in `tools/MicCaptureTest` (Section 11, Stage 0) and verify:

1. Device detection lists all active capture devices.
2. Shared-mode capture works on the selected device and live dBFS changes with sound.
3. While SoundGuard (or the test tool) is capturing, **Google Meet**, **WhatsApp Desktop**, and **Windows Voice Recorder** can each use the same microphone at the same time, and both apps get audio.
4. A second capture process (two instances of the test tool on the same device) also works.
5. If another app holds the device in exclusive mode, the tool shows the conflict status and recovers when the device is free.
6. Unplug/reconnect (or disable/enable in Windows Sound settings) recovers without a crash.
7. CPU and memory stay within targets while capturing (Section 11.4).

Write down the actual test results (device name, Windows version, what was tested, measured numbers). Do not claim "works with Meet" without trying it.

### 3.6 Bluetooth headsets (known limitation, document it)

When the microphone of a Bluetooth headset is active, Windows usually switches the headset to the Hands-Free (call) profile. Playback quality drops (low sample rate, mono) while monitoring. SoundGuard cannot prevent this in shared mode.

- Pausing monitoring releases the microphone and lets playback return to high quality.
- Show a short hint in Settings when a Bluetooth/hands-free device is selected.
- Document this in `README.md`.
- Do not promise universal compatibility with every microphone or driver. Report what was tested.

---

## 4. Volume Analysis and Detection (`VolumeAnalyzer`)

All levels use **dBFS** (decibels relative to digital full scale). Never call them dB SPL. Convert amplitudes to dB before any comparison: never compare a linear RMS with a dB threshold.

### 4.1 Per-chunk values (20 ms chunk, mono float, range −1 … +1)

After downmix to mono, apply input sensitivity gain: `g = 10^(inputGainDb / 20)`, `x = x * g`, clamp to [−1, 1] (or let it clip; define clamp). Then:

- `rms = sqrt(mean(x_i^2))` ; `peak = max(|x_i|)`.
- `rmsDbfs = clamp(20 * log10(max(rms, 1e-5)) + inputGainDb, -100, 0)`.
  (Gain may be applied to the samples before RMS; either way the result is identical in dB. Floor: amplitude 1e-5 = −100 dBFS.)
- `peakDbfs = clamp(20 * log10(max(peak, 1e-5)) + inputGainDb, -100, 0)`.
- Silence: `rmsDbfs <= -90` is treated as silence. It is still counted in time and in averages.

### 4.2 Calculated values

| Value | Definition |
|---|---|
| Live RMS | Power-domain EMA of chunk power with attack τ = 0.08 s, release τ = 0.30 s, shown in dBFS. |
| Peak | Largest `peakDbfs` in the current display tick (100 ms), decaying display; also track today's loudest. |
| Rolling average | Power-domain EMA of chunk power, τ = 15 s → dBFS. |
| 1-hour average | Energy average of the last 3600 s: keep 3600 one-second buckets (mean power + count). `avg = 10*log10(max(meanPower, 1e-10))`. Uses only buckets inside the last 3600 s (and only elapsed buckets at start). |
| Detection level | Power-domain EMA of chunk power, τ = 0.20 s → dBFS. Used only for threshold comparison. |
| Loudest / Quietest | Today's max / min of the live RMS dBFS while monitoring. |
| Above-limit time | Accumulated time where detection level > threshold (today). |
| Monitoring duration | Current session time while capturing (excludes paused and unavailable time). |

One-second buckets are finalized once per second on the UI timer from the accumulated chunk powers. No per-sample disk writes.

### 4.3 Threshold modes

- **Manual (Mode A)**: `threshold = manualThresholdDbfs` (range −60 … 0 dBFS, default −18).
- **Automatic (Mode B)**: `threshold = clamp(avg1hDbfs + autoMarginDb, -60, -3)`.
  - Example: avg1h = −25 dBFS, margin = 10 dB → threshold = −15 dBFS.
  - Warm-up: before 60 minutes of data, use the average over elapsed monitoring time. Show the mode text `Auto (+13 dB)`.
  - Silence safety: with digital silence the 1h average sits at the −100 dBFS floor; the clamp to −60 dBFS prevents an absurdly low threshold and false alerts.
  - Mode changes apply immediately. The chart threshold line follows the active threshold (auto threshold updates at most once per second).

### 4.4 Alert trigger logic

- `aboveSince` is set the first tick where `detectionDb > threshold`, and cleared when `detectionDb <= threshold`.
- The above-threshold timer uses the detection level, so single-chunk spikes do not trigger an alert. The 0.20 s EMA plus the sustained hold filter short spikes.
- An alert condition is met when the detection level stays above the threshold continuously for `sustainedSeconds` (default **0.5 s**, selectable 0.5 / 1 / 2 / 3 s).
- When the condition is met, call `AlertService.RaiseAlert(levelDbfs, thresholdDbfs, mode, aboveSeconds)`.
  - `AlertService` checks `showNotifications` and the cooldown (Section 5). If the cooldown blocks the alert, do not count it and do not show the window.
  - After the alert is shown, set `aboveSince = now` so continued loud audio needs another sustained period; the cooldown still prevents rapid repeats.
- Count the alert, set "last alert", and store an `alerts` row only when the alert is actually shown (not when previewing and not when blocked by cooldown).
- Target: from the moment the sound becomes clearly louder than the limit to the visible alert window ≤ 1 s (τ 0.2 s + hold 0.5 s + fade-in 0.2 s ≈ 0.9 s).

---

## 5. Alert System (`AlertService`, `Views/AlertWindow.xaml`)

An independent WPF floating window, with its own visibility and lifetime. It is not part of the main window and not HTML.

### 5.1 Window properties

- `WindowStyle="None"`, `AllowsTransparency="True"`, `Background="Transparent"`, `ResizeMode="NoResize"`, `ShowInTaskbar="False"`, `Topmost="True"`, `ShowActivated="False"`.
- Do not steal keyboard focus: handle `WM_MOUSEACTIVATE` and return `MA_NOACTIVATE` (also set `WS_EX_NOACTIVATE` / `WS_EX_TOOLWINDOW` as needed). The Dismiss button must still receive mouse clicks. This keeps Google Meet and other apps uninterrupted.
- Size: width `min(440, workArea.Width - 32)`, height about 86 px, `SizeToContent="Height"`.
- Position: top-center of the screen that contains the mouse cursor (fall back to primary screen), 32 px from the top of the work area.
- Stay above normal windows (Chrome, Meet, Voice Recorder). Re-assert topmost on show.
- Reuse one instance. If an alert is visible and a new alert fires, restart the auto-dismiss timer.

### 5.2 Visual design (matches the prototype `#toast`)

- Card: rounded 18 px, border 1 px `#55FF777C`, soft red shadow, background linear gradient 100° from `#F224101A` to `#F2101017` (45% stop). Slight translucency, still readable over light and dark apps.
- Left: waveform icon (34 px, `#FF777C`), same path as the title icon:
  `M2 11v2 M6 8v8 M10 3v18 M14 7v10 M18 9v6 M22 11v2` (stroke 2, round caps).
- Vertical separator (`#30FFFFFF`).
- Text: title 18 px SemiBold: `Your volume is ` + red `too high!`; second line muted: `Please lower your voice.`
- Dismiss button `✕` top-right, transparent, hover feedback, `AutomationProperties.Name="Dismiss"`.
- The click target is the Dismiss button only. The rest of the card ignores clicks (no focus change).

### 5.3 Animation and timing

- Show: opacity 0 → 1 and translate Y −10 px → 0 over 200 ms (ease-out). `Show()` first, then start the animation.
- Hide: opacity 1 → 0 and Y 0 → −10 px over 180 ms, then hide the window.
- Auto-dismiss after `alertDurationSeconds` (3 / 5 / 8 s), counted from the end of the show animation. Dismiss click hides immediately.
- **Cooldown**: `cooldownSeconds` (10 / 30 / 120 s) since the last shown alert. While the cooldown is active, `RaiseAlert` returns without showing or counting.
- **Preview**: `Preview notification` button and tray menu item show the alert window with current limit/level sample text for the configured duration. Preview ignores the cooldown and does not change alert count, last alert, or `alerts` table.
- Works when the main window is hidden to tray or minimized. Alert must still appear when the main window is hidden, and monitoring must keep running.

---

## 6. Storage

Store app data in `%LOCALAPPDATA%\SoundGuard\`:

- `settings.json` — user settings (Section 6.2).
- `soundguard.db` — SQLite database (Section 6.1).

Create the folder on first start. Never store audio.

### 6.1 SQLite (history and statistics)

`Microsoft.Data.Sqlite`, one connection owned by `DatabaseService` and used only from its background writer. Enable `PRAGMA journal_mode=WAL;` and `PRAGMA synchronous=NORMAL;`. Create the schema if it does not exist. Use parameterized commands.

```sql
CREATE TABLE IF NOT EXISTS daily_stats (
    day                  TEXT PRIMARY KEY,            -- local date 'YYYY-MM-DD'
    monitored_seconds    REAL NOT NULL DEFAULT 0,
    above_limit_seconds  REAL NOT NULL DEFAULT 0,
    avg_power            REAL NOT NULL DEFAULT 0,     -- mean square (linear)
    avg_dbfs             REAL NOT NULL DEFAULT -100,  -- 10*log10(max(avg_power,1e-10))
    max_dbfs             REAL NOT NULL DEFAULT -100,
    min_dbfs             REAL NOT NULL DEFAULT 0,
    alert_count          INTEGER NOT NULL DEFAULT 0,
    updated_utc          TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS alerts (
    id               INTEGER PRIMARY KEY AUTOINCREMENT,
    timestamp_utc    TEXT NOT NULL,                   -- ISO-8601 UTC
    day              TEXT NOT NULL,                   -- local date
    level_dbfs       REAL NOT NULL,
    threshold_dbfs   REAL NOT NULL,
    mode             TEXT NOT NULL,                   -- 'Manual' | 'Auto'
    above_seconds    REAL NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_alerts_day ON alerts(day, id DESC);

CREATE TABLE IF NOT EXISTS volume_buckets (
    bucket_start_utc TEXT PRIMARY KEY,                -- UTC minute start, ISO-8601
    avg_power        REAL NOT NULL,
    avg_dbfs         REAL NOT NULL,
    sample_seconds   REAL NOT NULL
);
```

Batching rules (important for performance and disk wear):

- Keep live data in memory. Finalize 1 s buckets into per-minute in-memory buckets.
- Flush to SQLite on a background worker every **60 s**: upsert the current day row in `daily_stats`, upsert new `volume_buckets` rows, insert alert rows. Also flush when monitoring is paused and on exit (wait up to 2 s).
- Insert an `alerts` row when an alert is shown, inside the next flush (or immediately on a background task; never on the audio callback).
- Prune `volume_buckets` older than 48 h and `daily_stats` older than 365 days during the periodic flush. Keep `alerts` as is (small).
- On day change (local midnight): start a new `daily_stats` row, reset today's counters (above time, alerts today, loudest/quietest), keep the session running.
- On startup, load the last 14 `daily_stats` for the History view, the last 20 alerts, and the last 24 h of `volume_buckets` for chart prefill.

### 6.2 JSON settings (`settings.json`)

`SettingsService` loads at startup, validates and clamps every value, applies defaults on missing/invalid fields, and saves with a 500 ms debounce and on exit. Write atomically: write `settings.json.tmp`, then replace `settings.json`.

```json
{
  "schemaVersion": 1,
  "microphone": { "deviceId": "", "deviceName": "" },
  "inputGainDb": 0,
  "useAutoThreshold": false,
  "manualThresholdDbfs": -18.0,
  "autoMarginDb": 13.0,
  "sustainedSeconds": 0.5,
  "showNotifications": true,
  "alertDurationSeconds": 5,
  "cooldownSeconds": 30,
  "launchAtStartup": false,
  "startMonitoringAutomatically": true,
  "minimizeToTray": true
}
```

Validation ranges: `inputGainDb` −20…20; `manualThresholdDbfs` −60…0; `autoMarginDb` 5…30; `sustainedSeconds` ∈ {0.5, 1, 2, 3}; `alertDurationSeconds` ∈ {3, 5, 8}; `cooldownSeconds` ∈ {10, 30, 120}; `microphone.deviceId` empty = system default. Mode is `Auto` when `useAutoThreshold` is true, else `Manual`.

---

## 7. Windows Integration

### 7.1 System tray (H.NotifyIcon.Wpf)

- `TaskbarIcon` with `Assets/Icons/soundguard.ico` (waveform glyph on accent, legible at 16 px; include 16/20/24/32/48/256 sizes).
- Context menu: **Open SoundGuard** (default, bold), **Pause monitoring / Resume monitoring** (text follows state), **Preview notification**, separator, **Exit**.
- Left click (or double click) restores the window. Reopen from tray shows, activates, and refreshes the chart.
- Tooltip: `SoundGuard — Monitoring · -34.2 dBFS` / `Paused` / status text. Update at most once per second.
- Minimize button and Close button hide the window to the tray when `minimizeToTray` is on. Hidden window = `Hide()`, not minimized-to-taskbar. If `minimizeToTray` is off: minimize goes to the taskbar, close exits.
- Tray **Exit** always exits the application. Monitoring never stops just because the window is hidden.
- While the window is hidden: stop chart redraws and numeric UI refreshes; keep capture, analysis, history, and alerts running.

### 7.2 Single instance

Use a named mutex `Local\SoundGuard.SingleInstance` (and a named pipe or registered window message). A second launch signals the first instance to show/activate its window and then exits.

### 7.3 Launch on Windows startup (`StartupService`)

- Registry key: `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`, value name `SoundGuard`, value data = `"<full path to SoundGuard.exe>"` (quoted). Current user only. No administrator rights.
- Use `Environment.ProcessPath` for the exe path (works for `dotnet run` apphost and published exe; if it points to `dotnet.exe`, use the `SoundGuard.dll` path via `dotnet "…\SoundGuard.dll"`).
- `IsEnabled()` reads the value and checks that the path exists; repair a stale path when the setting is on.
- Changing the checkbox changes the registry immediately and saves `launchAtStartup`. On startup, if the setting is on, re-check the registry entry.
- `startMonitoringAutomatically` (default on) decides whether monitoring starts at launch. If off, start in `Paused` status with the ring inviting the user to start.

### 7.4 Shutdown

- Tray Exit, Alt+F4 (when not hiding), and Windows session end (`SessionEnding`) all call one shutdown path:
  1. Stop the UI timers and chart updates.
  2. `MonitoringService.Stop()`: stop capture, dispose capture and device objects, unregister endpoint notifications.
  3. `AlertService.Close()`: close and dispose the alert window.
  4. `HistoryService.FlushAndClose()`: final SQLite flush, checkpoint, close connection.
  5. `SettingsService.Save()` now.
  6. Dispose the tray icon and call `Application.Shutdown()`.
- The microphone indicator must go off and the process must exit. No background threads left running (`ShutdownMode`, explicit `Environment.Exit` only as a last resort).

### 7.5 Build and publish (offline bundle)

- `SoundGuard.csproj`: `TargetFramework=net10.0-windows`, `UseWPF=true`, `Nullable=enable`, `ImplicitUsings=enable`, `Platforms=x64`, `ApplicationIcon=Assets\Icons\soundguard.ico`, `ApplicationManifest=app.manifest`, `AssemblyName=SoundGuard`, `RootNamespace=SoundGuard`.
- Restore packages only at build time (`dotnet restore`). No runtime package download is possible or allowed.
- Publish **self-contained** so the target machine needs no .NET runtime download and no other prerequisite. Use the folder layout (not single-file) so nothing is extracted at runtime:
  `dotnet publish SoundGuard/SoundGuard.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o publish`
  The `publish` folder includes the .NET runtime, WPF, NAudio, H.NotifyIcon, and the native SQLite library (`e_sqlite3.dll`).
- Install step: copy the `publish` folder to its final location (for example `%LOCALAPPDATA%\Programs\SoundGuard\`), then run `setup\Install-OfflineProtection.cmd` (UAC prompt). That creates the Windows Firewall outbound block rule for the final `SoundGuard.exe` path (Section 8.3). Rerun it if the exe moves.
- Verify the published `publish\SoundGuard.exe` starts, captures the mic, shows alerts, is blocked by the firewall for outbound traffic, and exits cleanly.
- Keep temp files out of the repo. Add `bin/`, `obj/`, `publish/` to `.gitignore`.

---

## 8. Offline-Only Operation and Firewall Protection (critical requirement)

SoundGuard is **offline-only**. Once built and installed, it must never access the internet for any purpose. This is an architectural rule, not a user setting. Do not add a switch, flag, or hidden option to enable network access later.

### 8.1 No network communication in code

- Do not write, link, or call any network API. Forbidden: `System.Net.Http` (`HttpClient`), `WebRequest`, `WebClient`, `HttpListener`, `System.Net.Sockets` (`Socket`, `TcpClient`, `UdpClient`), `System.Net.Dns`, `WebSocket`, `Windows.Networking`, WinHTTP/WinINet P/Invoke, or any equivalent.
- Do not add packages that use the network: no update checkers, telemetry, analytics, crash reporting, remote logging, online licensing, cloud SDKs.
- Do not resolve host names. Do not open TCP, UDP, or named-pipe connections to remote machines. A local named pipe for the single-instance signal is allowed because it never leaves the computer.
- No HTTP or HTTPS requests. No ping. No DNS lookups started by the application.
- No external resources: every icon, image, font, and style is bundled in the app or is an operating-system resource. System fonts only (`Segoe UI Variable Text`, `Segoe UI`). No CDN, no remote URLs in XAML, code, JSON, or the manifest.
- XAML XML namespace strings (`http://schemas.microsoft.com/...`) and the manifest schema URLs are identifiers. They are never requested. Do not use any other URL in markup.
- No auto-update code, no "check for updates", no background downloads, no online activation.
- Reading Windows Firewall state for the About status display (Section 8.3) is local only.

**Static guard:** `tools/check-offline.ps1` scans `SoundGuard/**` (`*.cs`, `*.xaml`, `*.csproj`, `*.json`, `*.manifest`) and fails on forbidden patterns: `System.Net`, `HttpClient`, `WebRequest`, `WebClient`, `HttpListener`, `Socket`, `TcpClient`, `UdpClient`, `Dns.`, `WebSocket`, `Windows.Networking`, `WinHttp`, `WinInet`, `http://`, `https://`, `ws://`, `wss://`, `ftp://`. Allow only the standard XML namespace URLs (`schemas.microsoft.com`, `schemas.openxmlformats.org`, `w3.org`) inside XAML/manifest `xmlns` attributes. Run this script before every publish and record its result in `README.md`. A failed scan blocks the release.

**Limit of the static scan:** the scan is a guard, not proof. It can miss network code that uses reflection, P/Invoke, generated code, or a dependency's hidden behavior. It cannot show that the running app makes no network requests. **Runtime network testing stays in Stage 11** (Sections 8.5 and 11.3). Never replace the runtime tests with the static scan.

### 8.2 Local-only functionality and bundled dependencies

| Functionality | Local implementation |
|---|---|
| Microphone monitoring | NAudio WASAPI shared-mode capture (local) |
| Audio analysis | Local C# processing in `VolumeAnalyzer` |
| Notifications | Local WPF `AlertWindow` |
| History and statistics | Local SQLite file in `%LOCALAPPDATA%\SoundGuard\` |
| Settings | Local JSON file in `%LOCALAPPDATA%\SoundGuard\` |
| Charts | Locally computed from in-memory and SQLite data |
| Startup with Windows | Current user's registry entry (`HKCU\...\Run`) |
| Icons and assets | Bundled application resources (pack URIs / files in the publish folder) |

- NuGet restore happens during development/build only. The published app is self-contained (Section 7.5) and has no runtime dependency download.
- No ClickOnce, no MSIX/App Installer, no dynamic code download, no plugin store.
- No dependency in the package graph may require an online service. The approved three packages (`NAudio.Wasapi`, `H.NotifyIcon.Wpf`, `Microsoft.Data.Sqlite`) are fully local.
- If a new dependency is ever proposed, it must work offline and pass the static scan. Write the reason in `README.md`.

### 8.3 Windows Firewall outbound block rule

A single program-scoped rule blocks all outbound network traffic for the SoundGuard executable on every network profile.

| Property | Value |
|---|---|
| Rule name (constant, `OfflineProtectionService.RuleName`) | `SoundGuard (Block Outbound)` |
| Rule group (constant, `OfflineProtectionService.RuleGroup`) | `SoundGuard` |
| Direction | Outbound |
| Action | Block |
| Program | Full path to `SoundGuard.exe` in its final install location |
| Profiles | Domain, Private, Public (all) |
| Protocol / ports / addresses | Any (no narrowing) |
| Enabled | True |
| Edge traversal | Block (default) |

Rules of behavior:

- Create the rule only during **installation or setup** (`setup\Install-OfflineProtection.cmd` / `.ps1`), which requests elevation with a UAC prompt. Normal application operation never needs administrator rights and never changes firewall settings.
- Do not change global firewall policy, default profiles, or rules of other programs. Create, update, or remove only rules in the `SoundGuard` group (plus the temporary test rule of `tools/NetProbe`, see 8.5).
- The setup script removes stale rules in the `SoundGuard` group that point to an old exe path, adds the new rule, then reads it back and verifies: Direction = Outbound, Action = Block, Enabled = True, Profiles = Domain + Private + Public, Program = the given `SoundGuard.exe`. Print the verified values.
- The rule must be created for the **final** exe path, after the publish folder is copied to its install location. If the exe moves, the rule must be rerun. The app detects a stale path and shows the red `StalePath` status ("not verified for this copy").
- If the setup fails, is cancelled at UAC, or Windows Defender Firewall is off, the script and the app must say so clearly, using the exact texts in the status table below. Never claim that internet access is blocked unless the rule was verified.
- Firewall rules persist across reboots. Verify after a restart. If the rule is later removed (user, policy, third-party firewall), the app shows the red not-verified status again; it never claims protection it does not have.
- The app still works without the rule (it has no network code), but the status in About stays honest.

**Verification criteria (all six checks must pass for a green status):**

A rule that merely exists is not enough. "Protected" is shown only when the shared verifier checks all of these against the **current running executable** (`Environment.ProcessPath`):

1. **Rule exists:** a rule named `SoundGuard (Block Outbound)` in group `SoundGuard` exists.
2. **Rule is enabled:** `Enabled = True`.
3. **Correct direction and action:** `Direction = Outbound`, `Action = Block`.
4. **Targets the current executable:** the rule's program filter (`Get-NetFirewallApplicationFilter` → `Program`) is a full path that equals the current `SoundGuard.exe` path. Normalize both paths before comparing (absolute path, quotes removed, long path form, case-insensitive). A rule whose program is empty or `Any` is invalid (it would be a global rule) and fails. A rule for a different path is **stale** and fails.
5. **Covers all three profiles:** `Profile` is `Any`, or includes Domain, Private, and Public.
6. **Windows Firewall is actually on:** `Get-NetFirewallProfile` reports `Enabled = True` for Domain, Private, and Public, and the firewall service (`MpsSvc`) is running. If any profile is off (also when turned off by policy), the rule is not effective and the status is not green.

Keep this logic in one place: `setup\Install-OfflineProtection.ps1 -VerifyOnly -ProgramPath <exe> -Json` returns one object with a result for each check, the expected path, the rule's program path, and an overall result: `Protected`, `NotSetUp`, `StalePath`, `FirewallOff`, or `Unknown` (with a reason). Both the setup script and the app call this same verifier, so the setup result and the About status cannot disagree.

**Status shown in About** (evaluated at startup, when About is opened, and after every setup or verify action):

| Verification result | Status text | Color |
|---|---|---|
| `Protected` (all six checks pass for the current exe) | Outbound network blocked by Windows Firewall (Domain, Private, Public). | green `#4FBF7A` |
| `NotSetUp` (no rule) | Offline protection not verified — outbound network is not blocked by Windows Firewall. | red `#FF777C` |
| `StalePath` (rule points to another exe path, for example after a move or reinstall, or a second copy is running) | Offline protection not verified for this copy of SoundGuard — the firewall rule targets another path. | red `#FF777C` |
| `FirewallOff` (rule exists, but Windows Firewall is off or the service is not running) | Windows Firewall is off — outbound network is not blocked. | red `#FF777C` |
| `Unknown` (status could not be read) | Offline protection not verified — status could not be read. | muted (never green) |
| UAC cancelled (exit code 2) | Offline protection not verified — setup was cancelled. Outbound network is not blocked by Windows Firewall. | red `#FF777C` |
| Setup running / succeeded / failed | Show the real result text from the setup process. | per result |

- **Stale executable paths:** the check always compares the rule's program path with the current process exe path. When SoundGuard is moved, reinstalled to a new folder, or started from another copy, a rule for the old path must never give a green status. Repair removes all rules in the group `SoundGuard` that point to other paths, adds one rule for the current exe, then runs verification again. On startup, stale rules are reported only; the app never repairs or elevates on its own.
- **UAC cancellation:** the application stays fully usable (microphone, alerts, history, tray, settings). It does not retry elevation on its own and does not ask again. It shows the cancelled status above (red) and keeps the `Set up offline protection` button so the user can try again. Cancelling changes nothing else.
- The `Set up offline protection` / `Repair offline protection` button in About runs the setup script elevated (`Start-Process` with `-Verb RunAs`) and waits for the exit code plus the script's JSON result. It never runs elevated in the background. When verification already passes, the button reads `Verify offline protection` and runs the read-only check.
- The app still works without a verified rule (it has no network code). It shows green only after the verifier returns `Protected`.

### 8.4 Setup script

`setup\Install-OfflineProtection.ps1` (called by `setup\Install-OfflineProtection.cmd`; double-click runs it):

- Parameters: `-ProgramPath <path>` (default: `..\publish\SoundGuard.exe` relative to the script; the app always passes its current exe path), `-VerifyOnly` (read-only check, no elevation needed), `-Json` (machine-readable result for the app), `-Remove` (remove the rules in the chosen group), `-RuleName` (default `SoundGuard (Block Outbound)`), `-RuleGroup` (default `SoundGuard`).
- Self-elevates when needed: if not administrator, it starts itself with `Start-Process powershell -Verb RunAs -Wait` and passes the result back through a temp result file; the `.cmd` wrapper also requests elevation. If the user cancels UAC, it exits with code `2` and prints "Offline protection not verified — setup was cancelled."
- Add or repair: removes stale rules in the chosen group that point to other exe paths (and lists the removed paths), creates one rule for `-ProgramPath` with `New-NetFirewallRule` (fallback: `netsh advfirewall firewall add rule ... dir=out action=block profile=any enable=yes`; see Appendix D), then runs the same six checks as 8.3 and prints the result. Exit `0` only when the verifier returns `Protected` for that path.
- Exit codes: `0` = verified `Protected`; `2` = UAC cancelled / not elevated; `3` = `FirewallOff` (Windows Firewall off or service stopped); `4` = `StalePath` or the rule does not target the requested path after setup; `5` = verification could not be read (`Unknown`); `1` = other error. Every exit prints a clear one-line result. The `-Json` result carries the same fields.
- Never touches other programs, never creates a rule with an empty program filter, and never changes firewall defaults.

### 8.5 Verification and testing of offline operation

Offline operation is verified by layers (full checklist in Section 11.3). **Stage 11 must include runtime network testing.** The static scan runs too, but it cannot prove that the app makes no network requests: it can miss reflection, P/Invoke, generated code, or a dependency's hidden behavior. Runtime network testing stays in Stage 11 and is never replaced by the scan.

1. **Static scan (guard only):** `tools/check-offline.ps1` reports zero forbidden matches; `dotnet list SoundGuard/SoundGuard.csproj package --include-transitive` lists only the approved packages and their local dependencies. This reduces risk. It is not proof.
2. **Runtime socket check:** during a 10+ minute session (monitoring, trigger an alert, preview, switch tabs, tray hide/show, change settings), `Get-NetTCPConnection -OwningProcess <pid>` and `Get-NetUDPEndpoint -OwningProcess <pid>` return nothing, and `netstat -ano` shows no sockets for the process. Check repeatedly: at startup, while monitoring, while the alert is visible, and after a restore from the tray.
3. **Disconnected test:** disable Wi-Fi/Ethernet (or airplane mode) and run the full feature checklist. Everything must work.
4. **Reconnect test:** reconnect the network while the app runs. Still no sockets and no traffic for the process (Resource Monitor or Task Manager). The app makes no reconnection attempts because it has no network code.
5. **Firewall verification (all six checks from 8.3):** run the shared verifier for the current `SoundGuard.exe` path. It must return `Protected`: rule enabled, direction Outbound, action Block, program = current exe path, profiles Domain + Private + Public, Windows Firewall on for all three profiles with the service running. Confirm after a reboot. The existence of a rule alone is not enough.
6. **NetProbe blocking test (control test with baseline):** this must show that Windows Firewall blocks outbound traffic for the protected executable. It must not only show that the computer has no internet.

   `tools\NetProbe` is a small console tool (test-only, never shipped) that tries a TCP connect to a fixed numeric endpoint (default `1.1.1.1:443`, 5 s timeout) and optionally a DNS lookup. It prints the endpoint, the resolved address, the elapsed time, and a specific exit code: `0` connected, `10` blocked/timed out, `11` DNS failed, `12` invalid arguments.

   Run this test only while the internet is reachable. Use the same machine, the same probe file, and the same endpoint, in this order:

   | Step | Rule for `NetProbe.exe` | Expected NetProbe result |
   |---|---|---|
   | A. Baseline (no rule for the probe) | none | **Succeeds** (exit `0`, fast). If it fails: the test is **inconclusive** (no usable internet). Do not mark it passed. |
   | B. Add test rule | `SoundGuard NetProbe (Test)` in group `SoundGuard Test`, created by the same setup script with the same fields (Outbound, Block, all profiles, program = probe exe) | Verifier returns `Protected` for the probe path. Probe **fails** (exit `10`, blocked/timeout). |
   | C. Remove test rule | removed with `-Remove` (same name and group) | Probe **succeeds** again (exit `0`). |

   The firewall blocking is **confirmed** only when A succeeds, B is blocked while the test rule verifies as enabled/Block/all profiles, and C succeeds again. This A → B → C control removes the other cause (internet down). If A fails, report "inconclusive — no internet baseline". Always remove the test rule afterwards and confirm it is gone (`Get-NetFirewallRule -Group 'SoundGuard Test'` returns nothing).

   SoundGuard.exe never makes a network request, so there is nothing to block on it. The probe proves that the rule fields and the setup script used for `SoundGuard (Block Outbound)` really block outbound traffic in Windows Firewall.

---

## 9. Revised Project Architecture

### 9.1 Structure

```
SoundGuard/
|-- SoundGuard.sln
|-- .gitignore
|-- README.md
|-- DEVELOPMENT_SPEC.md
|
|-- SoundGuard/
|   |-- SoundGuard.csproj
|   |-- app.manifest
|   |-- App.xaml
|   |-- App.xaml.cs
|   |-- MainWindow.xaml
|   |-- MainWindow.xaml.cs
|   |
|   |-- Audio/
|   |   |-- AudioCaptureService.cs    (wraps WasapiCapture, events, mono downmix)
|   |   |-- AudioDeviceManager.cs     (enumerate devices, endpoint notifications)
|   |   |-- VolumeAnalyzer.cs         (RMS/peak, dBFS, EMAs, buckets, threshold, detection)
|   |
|   |-- Services/
|   |   |-- AlertService.cs           (cooldown, AlertWindow lifetime, preview)
|   |   |-- MonitoringService.cs      (start/pause/resume, retry loop, 10 Hz UI tick, state)
|   |   |-- SettingsService.cs        (JSON load/save/validate, change events)
|   |   |-- HistoryService.cs         (in-memory buckets, daily rollup, batched flush)
|   |   |-- StartupService.cs         (HKCU Run key)
|   |   |-- TrayService.cs            (H.NotifyIcon host, menu, tooltip)
|   |   |-- OfflineProtectionService.cs (runs script -VerifyOnly/-Json; honest status; setup elevated)
|   |
|   |-- Models/
|   |   |-- AudioReading.cs           (per-chunk or snapshot reading struct)
|   |   |-- MonitoringStatistics.cs   (live, avg, threshold, peak, counts, durations)
|   |   |-- ApplicationSettings.cs    (settings POCO with defaults)
|   |   |-- DailySummary.cs
|   |   |-- AlertRecord.cs
|   |   |-- MonitoringStatus.cs       (enum + status text helper)
|   |
|   |-- ViewModels/
|   |   |-- MainViewModel.cs          (INotifyPropertyChanged, binds views)
|   |
|   |-- Views/
|   |   |-- DashboardView.xaml (.cs)
|   |   |-- HistoryView.xaml (.cs)
|   |   |-- SettingsView.xaml (.cs)
|   |   |-- AboutView.xaml (.cs)
|   |   |-- AlertWindow.xaml (.cs)
|   |
|   |-- Controls/
|   |   |-- VolumeChart.cs            (custom-drawn chart, hover, ranges)
|   |
|   |-- Data/
|   |   |-- DatabaseService.cs        (schema, batched writes, queries, prune)
|   |
|   |-- Resources/
|   |   |-- Theme.xaml                (colors, brushes, control styles)
|   |
|   |-- Assets/
|   |   |-- Icons/soundguard.ico
|   |   |-- Icons/soundguard.png
|   |
|-- setup/
|   |-- Install-OfflineProtection.ps1 (elevated firewall rule setup, verify, remove)
|   |-- Install-OfflineProtection.cmd (double-click UAC wrapper)
|
|-- tools/
|   |-- MicCaptureTest/
|   |   |-- MicCaptureTest.csproj     (Stage 0 console test tool)
|   |   |-- Program.cs
|   |-- NetProbe/
|   |   |-- NetProbe.csproj           (offline verification probe, not shipped)
|   |   |-- Program.cs
|   |-- check-offline.ps1             (static scan for network code / URLs)
|
|-- publish/                          (build output, not committed)
```

Use manual `INotifyPropertyChanged` (a small base class) — no MVVM framework. Views may use code-behind for local interactions. Keep classes small and focused.

### 9.2 Data flow

```
WasapiCapture (shared mode, WASAPI thread, 20 ms chunks)
  → AudioCaptureService: downmix to mono float, apply gain, raise ChunkReady(power, peak, frames)
      → VolumeAnalyzer: per-chunk RMS/peak dBFS, live EMA, rolling avg, 1h buckets,
        detection level, aboveSince, threshold, daily/session counters
      → HistoryService: 1 s buckets → 1 min buckets → batched SQLite writes
  → MonitoringService (UI thread, 100 ms timer): snapshot → MainViewModel → views
        |-- 1 s: tray tooltip, finalize bucket, chart refresh (only if visible)
        |-- alert condition met → AlertService.RaiseAlert → AlertWindow (topmost)
SettingsService → pushes changes to analyzer, MonitoringService, StartupService
OfflineProtectionService → firewall rule status + elevated setup (About view only)
```

There is no network layer anywhere in this design. Keep it that way.

### 9.3 Threading and performance rules

- **Audio callback**: one pass over samples for power + peak; fix the chunk to mono; no allocations in steady state where practical; no UI, no SQLite, no file I/O, no logging per chunk. Push power/peak/frames to `VolumeAnalyzer` under a short lock (or a single-producer ring).
- **Analyzer**: all math in `double`/`float`, `Math.Log10`. `Snapshot()` returns a copy under the same lock.
- **UI timer**: 100 ms; update text only when the rounded string changes. Chart redraw ≤ 1 Hz, and never when the window is hidden.
- **SQLite**: background writer only; batched every 60 s, on pause, and on exit.
- **Memory**: ring buffers are fixed size (3600 one-second buckets ≈ 3600 × 16 bytes; 1440 one-minute buckets; 288 five-minute chart buckets). Do not keep audio buffers. Target working set < 100 MB.
- **CPU target**: < 1% average while monitoring with the window visible or hidden. Measure and report.
- **Alert latency target**: ≤ 1 s. Measure and report.

### 9.4 Session counters

- `Monitoring for`: time since monitoring started (pause/unavailable time excluded). Resets when the app starts a new monitoring session.
- `Above the limit for`, `Alerts today`, `Loudest`, `Quietest`: today's values (local date), reset at midnight, restored from `daily_stats` for today on startup.
- `Last alert`: last shown alert time (today or earlier), shown as relative time (updates once per second while visible).

---

## 10. Development Stages

Keep the solution building and runnable at every stage.
Follow the order. **Stage 0 must pass before Stage 1–12 start.**

### Stage 0 — Microphone capture test tool (`tools/MicCaptureTest`)

A small console app using only `NAudio.Wasapi`:

- Lists capture devices (index, name, ID, default flag).
- Captures the selected device (or default) in **shared mode** with a 20 ms callback.
- Every 250 ms prints: RMS dBFS, peak dBFS, chunk ms, elapsed time, status.
- Prints CPU % (process `TotalProcessorTime` delta) and working set MB every 5 s.
- Handles start errors, `RecordingStopped`, device removal/re-add, and retries.
- Keys/commands: `L` list, `S <index>` select, `R` restart, `Q` quit.

Validate with the checklist in Section 3.5 and Section 11. The test tool opens no network sockets (check with `Get-NetTCPConnection -OwningProcess <pid>`). Record the results in `README.md` or a test notes file. Only then continue.

### Stage 1 — WPF project setup

- Create `SoundGuard.sln`, the `SoundGuard` WPF project, `Theme.xaml` tokens, `app.manifest`, icon.
- Main window shell: custom title bar, nav, status pill, empty sections. `dotnet build` passes, app runs.

### Stage 2 — Dashboard UI migration

- Build the Dashboard view with static placeholder text in the prototype layout (hero, chart panel, strips, footer). No fake live data: show `—`. Chart control scaffolding.
- History, Settings, About views with their real controls (not wired yet).

### Stage 3 — Microphone capture (`AudioCaptureService`, `AudioDeviceManager`)

- Port the Stage 0 capture into the service. Device list in Settings. Start/pause/resume via the ring. Status pill and footer reflect real state.
- Error table from Section 3.4 implemented; endpoint notifications; auto-reconnect.

### Stage 4 — Audio analysis (`VolumeAnalyzer`)

- Per-chunk RMS/peak dBFS, live RMS, peak, rolling average, 1h ring buffer, loudest/quietest, monitoring duration. Hero and strip 2 live. Verify the math with a synthetic sine test (e.g., 1 kHz at amplitude 0.5 → RMS −9.03 dBFS, peak −6.02 dBFS).

### Stage 5 — Threshold detection

- Manual and auto threshold, threshold line on chart, ring red state, above-limit time, alert count, sustained 0.5 s hold, detection EMA, cooldown gate in `AlertService` (no window yet — log or debug output for now).

### Stage 6 — Floating notification (`AlertWindow`, `AlertService`)

- The independent topmost alert window, animation, auto-dismiss, dismiss button, preview button, cooldown, no focus steal. Works with the main window hidden.

### Stage 7 — History and SQLite (`DatabaseService`, `HistoryService`)

- 1 s → 1 min buckets, chart data for 1h/6h/24h, daily rollup, batched flush, alerts table, History view table, chart prefill after restart, prune, day rollover.

### Stage 8 — JSON settings (`SettingsService`, Settings view wiring)

- Load/validate/save JSON, immediate apply, wiring of all rows, defaults. Verify persistence across restarts.

### Stage 9 — System tray (`TrayService`, H.NotifyIcon)

- Tray icon, menu, tooltip, restore, hide to tray, pause/resume from tray, exit path, no chart redraw while hidden.

### Stage 10 — Windows startup integration (`StartupService`)

- Registry read/write, stale path repair, checkbox wiring. Test enable → verify value → disable → verify value removed. Leave the entry disabled after testing unless the user turns it on.

### Stage 11 — Offline-only enforcement and firewall setup

- Add `OfflineProtectionService`, the About offline protection panel, and the elevated setup script `setup\Install-OfflineProtection.ps1` (plus the `.cmd` wrapper) with the shared six-check verifier (Section 8.3).
- Add `tools/check-offline.ps1` and `tools/NetProbe`. Run the static scan and fix any match. Treat the scan as a guard only.
- Publish self-contained to `publish\`, copy it to the final install location, run the setup script with UAC, and confirm the About status shows the verified green text. Test these cases and confirm the exact status text: UAC cancel (app stays usable, red "not verified — setup was cancelled", no auto-retry), rule removed by hand, rule pointing to an old path (move the exe), and Windows Firewall off.
- **Runtime network testing (required in this stage):** socket check at startup, while monitoring, while an alert is shown, and after a tray restore; disconnected-network test; reconnect test; NetProbe A → B → C control test with a real internet baseline (Section 8.5 item 6). An inconclusive NetProbe run (no internet) is not a pass.
- Record the results (including the verified rule fields and the six check results) in `README.md`.

### Stage 12 — Testing, offline verification, and optimization

- Run the full test matrix (Section 11), including the offline-only checklist (11.3). Measure CPU, memory, and alert latency. Fix issues.
- Publish the final Release build, rerun the static scan and the socket check on the published exe, verify the firewall rule after a reboot, and verify that the published exe starts, captures, alerts, and exits cleanly.

---

## 11. Testing and Acceptance Requirements

Test on the real machine with the real microphone. Do not claim a feature works unless you tested it. Report actual measured values and name anything you could not test (for example, if Google Meet is not installed).

### 11.1 Functional checklist

- [ ] Active microphones are listed; the selected microphone captures; "System default" follows the default device.
- [ ] Live RMS/peak increase when speaking and fall when quiet.
- [ ] dBFS math is correct (synthetic sine test for RMS, peak, averaging).
- [ ] Rolling average and 1-hour average are correct (compare with a hand calculation on synthetic input).
- [ ] Manual threshold triggers an alert after ~0.5 s sustained loud audio and ignores short spikes.
- [ ] Automatic threshold = 1h average + margin; updates as the average changes; safe with silence and warm-up.
- [ ] Alert sound is not triggered when the level is below the threshold.
- [ ] Alert cooldown blocks repeats; a new alert appears after cooldown if the level is still high.
- [ ] Alert auto-dismisses after the configured duration; Dismiss works; Preview works and is not counted.
- [ ] Alert appears above Chrome / Meet / other windows and does not take focus or interrupt typing.
- [ ] Dashboard updates continuously at 10 Hz; chart updates at ≤ 1 Hz.
- [ ] Pause releases the microphone; Resume reopens it.
- [ ] Minimize to tray: monitoring continues, history continues, alerts still appear, chart does not redraw.
- [ ] Restore from tray works (double-click, menu).
- [ ] Settings persist across restart and apply immediately.
- [ ] SQLite: daily stats and alerts are stored in batches; History view shows them; chart prefills after restart.
- [ ] Startup registry entry can be enabled and disabled; correct quoted exe path.
- [ ] Graceful exit releases the microphone and the process ends; no orphan process.
- [ ] Second launch focuses the existing window (single instance).

### 11.2 Microphone compatibility checklist

- [ ] Shared-mode capture works while **Google Meet** uses the same microphone (both get audio).
- [ ] Shared-mode capture works while **WhatsApp Desktop** uses the same microphone.
- [ ] Shared-mode capture works while **Windows Voice Recorder** uses the same microphone.
- [ ] Two capture processes on the same microphone work at the same time.
- [ ] Exclusive-mode conflict: hold the device exclusively (other app or test tool) → SoundGuard shows a clear status, does not crash, and resumes when free.
- [ ] Disconnect the microphone while monitoring → status updates, no crash; reconnect → capture resumes automatically.
- [ ] Disable/enable the device in Windows Sound settings → recovers.
- [ ] Switch microphone in Settings while monitoring → new device captures.
- [ ] Bluetooth headset microphone: note the observed behavior (Hands-Free call-mode quality drop) and document it in `README.md`.
- [ ] Test on at least the built-in microphone array and a second device (USB/Bluetooth) if available; list which devices were tested.

### 11.3 Offline-only verification checklist

Static checks are listed first as guards only. The runtime network tests are mandatory and cannot be replaced by the static scan.

- [ ] Static scan (guard): `tools/check-offline.ps1` reports zero forbidden matches in `SoundGuard/**`.
- [ ] Package list: `dotnet list SoundGuard/SoundGuard.csproj package --include-transitive` contains only NAudio, `Microsoft.Data.Sqlite`, `H.NotifyIcon` and their local dependencies (such as SQLitePCLRaw). No telemetry, update, or network package.
- [ ] Published folder is self-contained: it starts on a machine without .NET installed and without internet.
- [ ] Socket check: during a 10+ minute session (monitor, trigger an alert, preview, switch tabs, tray hide/show, change settings), `Get-NetTCPConnection -OwningProcess <pid>` and `Get-NetUDPEndpoint -OwningProcess <pid>` return nothing; `netstat -ano | findstr <pid>` is empty. Repeat at startup, while the alert is visible, and after a restore from the tray.
- [ ] Disconnected test: with Wi-Fi/Ethernet disabled (or airplane mode), microphone monitoring, dBFS readings, both threshold modes, alerts, preview, cooldown, chart, history, settings saved across a restart, tray, startup registry, and shutdown all work.
- [ ] Reconnect test: connect the network while the app runs. No sockets appear for the process, and Resource Monitor or Task Manager shows no network traffic from `SoundGuard.exe`. The app does not try to reconnect or check for updates.
- [ ] Firewall verification returns `Protected` for the current exe, with all six checks shown: rule exists, Enabled = True, Direction = Outbound, Action = Block, Program = current `SoundGuard.exe` full path, Profile covers Domain + Private + Public, `Get-NetFirewallProfile` shows Enabled = True for Domain, Private, and Public, and the firewall service (`MpsSvc`) is running.
- [ ] Firewall verification still returns `Protected` after a Windows restart.
- [ ] Stale path test: create a rule for an old path (or copy the app to a second folder, run setup there, then run the first copy) → the copy whose path is not in the rule shows red "not verified for this copy — the firewall rule targets another path", never green. Repair removes the old group rule and verifies the current exe.
- [ ] UAC cancel test: remove the rule, click `Set up offline protection`, cancel the UAC prompt → the app stays usable (monitoring, alerts, history, tray all work), shows red "Offline protection not verified — setup was cancelled. Outbound network is not blocked by Windows Firewall.", makes no automatic retry, and the script exits with code 2.
- [ ] NetProbe control test (Section 8.5 item 6) with a real internet baseline: A (no rule) succeeds; B (test rule for `NetProbe.exe`, verified `Protected` for the probe path) is blocked with exit `10`; C (rule removed) succeeds again. Remove the test rule and confirm it is gone. If the baseline failed, report "inconclusive — no internet baseline", not a pass.
- [ ] Rule removed by hand → About shows red "not verified — outbound network is not blocked by Windows Firewall". Windows Firewall profiles off → About shows the firewall-off status, not green. Status cannot be read → "not verified — status could not be read", never green.
- [ ] About view shows the honest offline protection status. No option exists anywhere to enable network access.
- [ ] After a restart, the app contacts no server, resolves no DNS name, and opens no socket at startup.

### 11.4 Performance measurement

Use the published Release build.

- **CPU**: sample `Process.TotalProcessorTime` over 60 s while monitoring (window visible, then hidden to tray). Report average % of one core and % of total CPU (Task Manager style). Target < 1%.
- **Memory**: `Process.WorkingSet64` after 5 minutes of monitoring. Target < 100 MB.
- **Alert latency**: log timestamps (monotonic) when the detection level crosses the threshold and when the alert window becomes visible. Report the total (target ≤ 1 s).

### 11.5 Reporting

In the final report and in `README.md`, state:

- What was tested and what passed, including every offline-only check (static scan, socket check, disconnected test, firewall rule, reboot persistence, reconnect test).
- The firewall rule name, program path, and profile coverage as read back from Windows.
- Measured CPU, memory, and alert latency.
- What could not be tested (for example, an app not installed, or a firewall check that needs elevation) — say so clearly.
- Known limits (Bluetooth call mode, exclusive-mode apps, driver-specific issues, firewall rule removed by policy or third-party tools).

### 11.6 Final acceptance criteria (offline-only)

The application is accepted only when:

- It works completely without an internet connection.
- It makes zero intentional network requests.
- It does not transmit user data anywhere.
- It does not depend on external services.
- Its outbound network traffic is blocked by Windows Firewall for `SoundGuard.exe` on the Domain, Private, and Public profiles: the rule is enabled, action Block, targets the current exe path, and Windows Firewall is on.
- All audio processing and data storage stay on the local machine.
- It has no setting that can enable internet connectivity later.

---

## 12. Non-Goals and Constraints

- No audio recording or storage of voice. No cloud, no accounts, no telemetry.
- **No internet access of any kind, ever.** SoundGuard is offline-only, not offline-first. No option may enable network access later. No update checks, no online licensing, no remote logging.
- No calibrated acoustic dB SPL values. dBFS only.
- No HTML, no browser engine, no web UI.
- No database of audio, no per-sample disk writes.
- No MSI installer required. The self-contained publish folder plus `setup\Install-OfflineProtection.cmd` is the installation. (Code signing is out of scope.)
- Do not redesign the app beyond the WPF migration and the dBFS changes described here.

---

## 13. Risks and Mitigations

| Risk | Mitigation |
|---|---|
| Another app opens the microphone in exclusive mode | Shared mode by default; detect `AUDCLNT_E_DEVICE_IN_USE`; pause with status; retry every 2 s. |
| Bluetooth headset switches to Hands-Free mode | Document clearly; show hint in Settings; releasing on pause restores playback quality. |
| Device driver reports unusual formats | Use the device mix format in shared mode; downmix in code; handle init errors and allow device switch. |
| Device disappears or is disabled | Endpoint notifications + `RecordingStopped` handling + retry + auto-resume. |
| WPF chart causes CPU spikes | Custom drawing, 1 Hz max, skip while hidden, fixed-size buffers. |
| SQLite write overhead | Batched background writes every 60 s, WAL, prune. |
| Alert steals focus from a call | `ShowActivated=false`, `WS_EX_NOACTIVATE`, `WM_MOUSEACTIVATE` → `MA_NOACTIVATE`, no taskbar entry. |
| Registry entry points to a moved exe | Self-heal on startup when the setting is on; validate path. |
| Firewall rule points to an old exe path after a move | Setup script removes stale `SoundGuard` group rules and adds the current path; About shows `StalePath` (red, "not verified for this copy") and a Repair button when the path is wrong. |
| Firewall rule removed by the user, policy, or a third-party firewall | About shows the real status; the setup script can recreate the rule. The app stays offline by design. |
| Windows Firewall service is off | Setup script and About report it clearly; outbound blocking needs the firewall to be on. |
| UAC cancelled or setup fails | Script exits non-zero with a clear message; status stays red "not verified"; the app stays usable; never claim protection. |
| A later change adds network code or an online package | Static scan `tools/check-offline.ps1` blocks the release; socket checks and disconnected tests catch regressions. |
| .NET runtime tries to phone home | The app uses no telemetry; the self-contained publish needs no runtime acquisition; the firewall rule blocks any outbound traffic from the process anyway. |
| Static scan gives a false sense of safety | The scan is only a guard; Stage 11 requires runtime socket checks, disconnected and reconnect tests, and the NetProbe control test. |
| Stale rule for an old exe path looks like protection | Verification compares the rule's program with the current process exe path; a mismatch is `StalePath` (red); repair removes old group rules. |
| NetProbe "passes" only because the computer has no internet | A → B → C control test with a successful baseline (A); without a baseline the result is "inconclusive", not a pass. |
| Rule exists but is disabled, Allow, or missing a profile | All six checks must pass; existence alone never gives green. |
| UAC cancelled | App stays usable; status is red "not verified — setup was cancelled"; no automatic retry; no false green. |

---

## Appendix A — Original HTML/CSS/JavaScript Visual Reference

**Reference only. Do not embed, ship, or execute this file in the application.** It defines the look, layout, and interaction targets that the WPF views must reproduce (with dBFS values instead of the 0–100 scale and with the independent WPF alert window instead of the in-page toast).

```html
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>SoundGuard</title>
<style>
:root{--v:#8d89e8;--red:#ff777c;--text:#e9e9f2;--mute:#8b8b9e;--line:#ffffff12;--panel:#0e0e15;color-scheme:dark}
*{box-sizing:border-box;margin:0}
body{min-height:100vh;display:grid;place-content:center;justify-items:center;gap:16px;padding:16px;background:radial-gradient(70% 50% at 90% 20%,#1a1a28,transparent),radial-gradient(60% 60% at 0 100%,#141224,transparent),#030305;color:var(--text);font:14px/1.45 "Segoe UI Variable Text","Segoe UI",system-ui,sans-serif}
button,select{font:inherit;color:inherit;background:#0e0e15;border:1px solid var(--line);border-radius:8px;padding:6px 14px;cursor:pointer}
:focus-visible{outline:2px solid var(--v);outline-offset:2px}
#toast{width:min(440px,100%);min-height:86px;display:flex;align-items:center;gap:18px;padding:12px 16px;background:linear-gradient(100deg,#24101af2,#101017f2 45%);border:1px solid #ff777c55;border-radius:18px;box-shadow:0 8px 30px #ff777c14;opacity:0;transform:translateY(-10px);visibility:hidden;transition:.25s}
#toast.show{opacity:1;transform:none;visibility:visible}
#toast svg{color:var(--red)}
#toast div{flex:1;border-left:1px solid #ffffff30;padding-left:22px}
#toast strong{font-size:18px;font-weight:600;display:block}#toast em{font-style:normal;color:var(--red)}
#toast button{align-self:start;border:0;background:none}
.win{width:min(1080px,calc(100vw - 32px));height:680px;display:flex;flex-direction:column;background:#08080d;border:1px solid #ffffff24;border-radius:16px;overflow:hidden;box-shadow:0 30px 80px #000}
.title{display:flex;align-items:center;gap:16px;padding:14px 24px;font-size:18px;font-weight:600}
.title svg{color:var(--v)}.title span{margin-left:auto;color:var(--mute);letter-spacing:18px;font-weight:400}
.body{flex:1;display:flex;min-height:0}
nav{width:190px;display:flex;flex-direction:column;gap:6px;padding:8px 12px 18px 0}
nav button{border:0;background:none;text-align:left;padding:13px 24px;color:var(--mute);border-radius:0 10px 10px 0}
nav button[aria-current]{background:#1a1930;color:var(--text);box-shadow:inset 3px 0 var(--v)}
nav small{margin:auto 0 0 18px;padding:8px 14px;border-radius:20px;background:var(--panel)}
nav small:before{content:"●";color:#4fbf7a;margin-right:10px}nav small.off:before{color:var(--mute)}
main{flex:1;min-width:0;overflow:auto;padding:0 16px 16px 8px}
section{display:none}section.on{display:flex;flex-direction:column;gap:12px}
.panel{background:var(--panel);border:1px solid var(--line);border-radius:14px;padding:16px 20px}
.hero,.strip{display:grid;grid-template-columns:repeat(3,1fr);align-items:center;text-align:center}
.hero>div+div,.strip>div+div{border-left:1px solid var(--line)}
.ring{width:108px;height:108px;margin:0 auto 6px;border-radius:50%;border:4px solid var(--v);display:grid;place-items:center;box-shadow:0 0 22px #7f8cff55,inset 0 0 18px #7f8cff22;cursor:pointer;background:none;color:#c9c8fa;transition:border-color .3s,box-shadow .3s}
.ring.loud{border-color:var(--red);box-shadow:0 0 24px #ff777c66}
.big{font-size:34px;font-weight:600;font-variant-numeric:tabular-nums}
.mid{font-size:22px;font-weight:600;font-variant-numeric:tabular-nums}
.mute,small{color:var(--mute)}
.head{display:flex;justify-content:space-between;align-items:center;margin-bottom:10px}
[data-r]{border-radius:20px}[data-r][aria-pressed=true]{background:#4a477f}
.chart{position:relative;height:190px;margin-left:30px}
.chart svg{width:100%;height:100%;display:block}
.y{position:absolute;right:calc(100% + 8px);transform:translateY(-50%);font-size:12px;color:var(--mute)}
#tip{position:absolute;transform:translate(-50%,-130%);background:#1b1b27;border-radius:8px;padding:3px 10px;font-size:12px;white-space:nowrap}
#dot{position:absolute;width:11px;height:11px;margin:-6px;border-radius:50%;background:var(--v);border:2px solid #fff}
.x{display:flex;justify-content:space-between;margin:6px 0 0 30px;font-size:12px;color:var(--mute)}
h1{font-size:20px}
.row{display:flex;justify-content:space-between;align-items:center;gap:14px;padding:9px 0;border-bottom:1px solid var(--line)}
input{accent-color:var(--v)}input[type=range]{width:170px}
table{width:100%;border-collapse:collapse}td,th{text-align:left;padding:8px 0;border-bottom:1px solid var(--line);font-weight:400}th{color:var(--mute)}
@media(max-width:700px){nav{width:110px}nav button{padding:10px}nav small{display:none}.win{height:80vh}.big{font-size:24px}}
@media(prefers-reduced-motion:reduce){*{transition:none!important}}
</style></head><body>
<div id="toast" role="status"><svg width="34" height="34" viewBox="0 0 24 24" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M2 11v2M6 8v8M10 3v18M14 7v10M18 9v6M22 11v2"/></svg><div><strong>Your volume is <em id="tE">too high!</em></strong><span class="mute">Please lower your voice.</span></div><button id="x" aria-label="Dismiss">✕</button></div>
<div class="win">
<div class="title"><svg width="30" height="30" viewBox="0 0 24 24" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M2 11v2M6 8v8M10 3v18M14 7v10M18 9v6M22 11v2"/></svg>SoundGuard<span aria-hidden="true">−□✕</span></div>
<div class="body">
<nav><button data-p="dash" aria-current="page">⌂&ensp;Dashboard</button><button data-p="hist">◷&ensp;History</button><button data-p="set">⚙&ensp;Settings</button><button data-p="about">ⓘ&ensp;About</button><small id="state">Monitoring…</small></nav>
<main>
<section id="dash" class="on">
<div class="panel hero"><div><button class="ring" id="ring" aria-label="Pause or resume monitoring"><svg width="46" height="46" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><rect x="9" y="3" width="6" height="12" rx="3" fill="currentColor"/><path d="M5 11a7 7 0 0014 0M12 18v3M8 21h8"/></svg></button>Live volume<div class="mid" id="live"></div></div>
<div><span class="mute">Average (1h)</span><div class="big" id="avg"></div></div>
<div><span class="mute">Limit</span><div class="big" id="lim"></div><small id="mode"></small></div></div>
<div class="panel"><div class="head"><b>Volume trend</b><span><button data-r="1" aria-pressed="true">1h</button> <button data-r="6" aria-pressed="false">6h</button> <button data-r="24" aria-pressed="false">24h</button></span></div>
<div class="chart"><span class="y" style="top:0">100</span><span class="y" style="top:50%">50</span><span class="y" style="top:100%">0</span>
<svg viewBox="0 0 240 100" preserveAspectRatio="none" aria-label="Volume trend"><path d="M0 0H240M0 25H240M0 50H240M0 75H240M0 100H240" stroke="#ffffff10" vector-effect="non-scaling-stroke"/><path id="area" fill="#8d89e822"/><path id="trace" fill="none" stroke="#8d89e8" stroke-width="2" vector-effect="non-scaling-stroke"/><path id="limit" stroke="#c9c9d8" stroke-dasharray="7 6" vector-effect="non-scaling-stroke"/></svg><i id="dot"></i><span id="tip"></span></div><div class="x" id="x-axis"></div></div>
<div class="panel strip"><div><small>Above the limit for</small><div class="mid" style="color:var(--red)" id="above"></div></div><div><small>Last alert</small><div class="mid" id="lastA"></div></div><div><small>Alerts today</small><div class="mid" id="count"></div></div></div>
<div class="panel strip"><div><small>Loudest</small><div id="max"></div></div><div><small>Quietest</small><div id="min"></div></div><div><small>Monitoring for</small><div id="dur"></div></div></div>
<p><button id="test">Preview notification</button> <small>Microphone monitoring status will appear here.</small></p>
</section>
<section id="hist"><h1>History</h1><div class="panel"><table><tr><th>Day</th><th>Monitored</th><th>Average</th><th>Above limit</th><th>Alerts</th></tr></table></div></section>
<section id="set"><h1>Settings</h1><div class="panel">
<label class="row">Microphone<select id="dev"></select></label>
<label class="row">Input sensitivity<input id="gain" type="range" min="-20" max="20" value="0"></label>
<label class="row">Set limit from my average<input id="auto" type="checkbox"></label>
<label class="row">Margin above average<input id="mar" type="range" min="5" max="30" value="13"></label>
<label class="row">Manual limit<input id="man" type="range" min="30" max="90" value="72"></label>
<label class="row">Show notifications<input id="notify" type="checkbox" checked></label>
<label class="row">Alert duration<select id="secs"><option value="3">3 seconds</option><option value="5" selected>5 seconds</option><option value="8">8 seconds</option></select></label>
<label class="row">Alert cooldown<select id="cool"><option value="10">10 seconds</option><option value="30" selected>30 seconds</option><option value="120">2 minutes</option></select></label>
<label class="row">Launch on Windows startup<input type="checkbox"></label>
<label class="row">Start monitoring automatically<input type="checkbox" checked></label>
<label class="row">Minimize to system tray<input type="checkbox" checked></label></div></section>
<section id="about"><h1>About SoundGuard</h1><p class="mute">Audio is analyzed locally. Actual calibrated room decibels are not displayed.</p></section>
</main></div></div>
</body></html>
```

Icon SVG path used in the title and alert card:
`<path d="M2 11v2M6 8v8M10 3v18M14 7v10M18 9v6M22 11v2"/>` (24 × 24 viewBox, stroke 2, round caps).
Microphone icon path used in the ring:
`<rect x="9" y="3" width="6" height="12" rx="3" fill="currentColor"/><path d="M5 11a7 7 0 0014 0M12 18v3M8 21h8"/>` (stroke 1.8, round caps).

---

## Appendix B — Monitoring States and Status Text

| Enum | Status pill / footer text | Dot color |
|---|---|---|
| `Starting` | Starting microphone… | muted |
| `Monitoring` | Monitoring… | green `#4FBF7A` |
| `Paused` | Paused | muted |
| `DeviceUnavailable` | Microphone unavailable — waiting… (footer names the device) | muted |
| `ExclusiveConflict` | Microphone in exclusive use — waiting… | muted |
| `Error` | Microphone error — retrying… (footer shows the short error) | muted |

Pill texts stay short. The footer under the dashboard shows the detail (device name, WASAPI shared mode, or the problem message).

---

## Appendix C — Quick Reference Constants

| Constant | Value |
|---|---|
| Chunk duration | 20 ms (960 frames @ 48 kHz; scaled to the mix rate) |
| UI update interval | 100 ms (10 Hz) |
| Chart redraw | ≤ 1 Hz; paused while hidden |
| Live RMS EMA | attack 0.08 s, release 0.30 s |
| Rolling average EMA | 15 s |
| Detection EMA | 0.20 s |
| Sustained above limit | default 0.5 s (0.5 / 1 / 2 / 3 s) |
| 1-hour window | 3600 × 1 s buckets |
| Buckets | 1 s (memory) → 1 min (memory + SQLite) → 5 min (chart 24h) |
| dBFS floor | −100 dBFS (amplitude 1e-5) |
| Silence threshold | −90 dBFS |
| Threshold clamp | −60 … −3 dBFS (auto), −60 … 0 dBFS (manual) |
| Default manual limit | −18 dBFS |
| Default auto margin | 13 dB |
| Alert duration | 3 / 5 / 8 s (default 5) |
| Cooldown | 10 / 30 / 120 s (default 30) |
| SQLite flush | every 60 s, on pause, on exit |
| Data folder | `%LOCALAPPDATA%\SoundGuard\` |
| Tray tooltip update | ≤ 1 Hz |
| Firewall rule name | `SoundGuard (Block Outbound)` |
| Firewall rule group | `SoundGuard` |
| Firewall test rule (NetProbe only) | `SoundGuard NetProbe (Test)` / group `SoundGuard Test` |
| Firewall profiles | Domain, Private, Public |
| Setup script | `setup\Install-OfflineProtection.cmd` (elevates via UAC) |
| NetProbe default endpoint | `1.1.1.1:443`, 5 s timeout (test tool only, not shipped) |
| NetProbe exit codes | `0` connected, `10` blocked/timeout, `11` DNS failed, `12` bad arguments |

---

## Appendix D — Firewall Rule Setup Reference

Rule values:

| Field | Value |
|---|---|
| Display name | `SoundGuard (Block Outbound)` |
| Group | `SoundGuard` |
| Direction | Outbound |
| Action | Block |
| Program | `<install folder>\SoundGuard.exe` (full path) |
| Profiles | Domain, Private, Public |
| Protocol | Any |
| Enabled | True |

PowerShell (run elevated, or let `setup\Install-OfflineProtection.ps1` do it):

```powershell
$exe = 'C:\Path\To\Install\SoundGuard.exe'
Get-NetFirewallRule -Group 'SoundGuard' -ErrorAction SilentlyContinue |
    Remove-NetFirewallRule
New-NetFirewallRule -DisplayName 'SoundGuard (Block Outbound)' `
    -Group 'SoundGuard' -Direction Outbound -Action Block `
    -Program $exe -Profile Domain,Private,Public -Protocol Any -Enabled True
```

`netsh` equivalent (fallback, also elevated):

```bat
netsh advfirewall firewall delete rule name="SoundGuard (Block Outbound)"
netsh advfirewall firewall add rule name="SoundGuard (Block Outbound)" dir=out action=block program="C:\Path\To\Install\SoundGuard.exe" profile=any enable=yes
```

Verify (read-only; run against the **current** exe path; a rule that only exists is not enough):

```powershell
$exe   = (Get-Process SoundGuard -ErrorAction Stop).Path
$group = 'SoundGuard'
$name  = 'SoundGuard (Block Outbound)'

# 1-3: rule exists in the group, enabled, outbound, block, profiles
$rule = Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue |
        Where-Object DisplayName -eq $name
$rule | Select-Object DisplayName, Enabled, Direction, Action, Profile

# 4: program filter must equal the current exe path (normalized, case-insensitive)
$prog = $rule | Get-NetFirewallApplicationFilter | Select-Object -ExpandProperty Program
$prog -and ([IO.Path]::GetFullPath($prog) -ieq [IO.Path]::GetFullPath($exe))

# 5: all three profiles covered (Profile = Any covers all three)
($rule.Profile -match 'Any|Domain') -and ($rule.Profile -match 'Any|Private') -and ($rule.Profile -match 'Any|Public')

# 6: Windows Firewall on for all three profiles, service running
Get-NetFirewallProfile -Profile Domain,Private,Public | Select-Object Name, Enabled
Get-Service MpsSvc | Select-Object Status, StartType
```

A green status requires all six checks to pass. `setup\Install-OfflineProtection.ps1 -VerifyOnly -ProgramPath <exe> -Json` returns this result in one object (Section 8.3).

Remove only the SoundGuard rules:

```powershell
Get-NetFirewallRule -Group 'SoundGuard' | Remove-NetFirewallRule
```

---

## Appendix E — Offline Verification Commands

```powershell
# 1. Static scan and package list (build machine)
powershell -NoProfile -ExecutionPolicy Bypass -File tools\check-offline.ps1
dotnet list SoundGuard\SoundGuard.csproj package --include-transitive

# 2. Runtime socket check for a running SoundGuard.exe (repeat at startup, alert, tray restore)
$p = Get-Process SoundGuard
Get-NetTCPConnection -OwningProcess $p.Id -ErrorAction SilentlyContinue
Get-NetUDPEndpoint -OwningProcess $p.Id -ErrorAction SilentlyContinue
netstat -ano | findstr " $($p.Id)"

# 3. Firewall verification for the current exe (the six checks; exit 0 = Protected)
powershell -NoProfile -ExecutionPolicy Bypass -File .\setup\Install-OfflineProtection.ps1 -VerifyOnly -ProgramPath $p.Path

# 4. Firewall profile state (Domain, Private, Public must be Enabled = True)
Get-NetFirewallProfile -Profile Domain,Private,Public | Select-Object Name, Enabled
Get-Service MpsSvc | Select-Object Status, StartType

# 5. NetProbe A -> B -> C control test (elevated; run while the internet is reachable)
$probe = '.\tools\NetProbe\publish\NetProbe.exe'
& $probe                                   # A: baseline, no rule -> must succeed (exit 0)
.\setup\Install-OfflineProtection.ps1 -ProgramPath $probe -RuleName 'SoundGuard NetProbe (Test)' -RuleGroup 'SoundGuard Test'
& $probe                                   # B: with test rule -> must be blocked (exit 10)
.\setup\Install-OfflineProtection.ps1 -Remove -RuleName 'SoundGuard NetProbe (Test)' -RuleGroup 'SoundGuard Test'
& $probe                                   # C: rule removed -> must succeed again (exit 0)
Get-NetFirewallRule -Group 'SoundGuard Test' -ErrorAction SilentlyContinue   # must be empty
# If A fails: report "inconclusive — no internet baseline" (not a pass).
```
