# VoiceMoniter (SoundGuard)

SoundGuard is a Windows desktop app that watches your microphone level. When your voice stays above a limit, a small alert pops up in the bottom-right corner of the screen.

- C# / .NET 10, WPF, Windows only
- WASAPI shared-mode microphone capture (NAudio.Wasapi)
- Voice-only detection: bundled Silero VAD model (ONNX) ignores fan/wind noise, notifications, clicks, and other non-speech sounds
- Local loudness analysis with a manual limit or a limit set from your average
- Alert popup with a live "High for N s" counter, cooldown and preview
- Daily history and recent alerts in a local SQLite database
- Settings, tray icon, launch on Windows startup
- No network code; optional firewall rule blocks outbound connections for the app

## Voice detection

SoundGuard only counts human speech. Every captured microphone chunk is resampled to 16 kHz and checked by the Silero VAD v5 neural model, which is embedded in the executable and runs locally through the `Microsoft.ML.OnnxRuntime` package (its only added dependency, needed for the neural network inference). The model file lives in `SoundGuard/Assets/Models/silero_vad.onnx` (MIT, Silero Team) and is bundled offline — nothing is downloaded at runtime and no audio is stored.

Chunks the model classifies as non-speech (fan or wind noise, phone notifications, clicks, clipping artifacts, and other background sounds) are treated as silence: they do not raise live/average levels, chart history, today's counters, the auto limit, or alerts. A short hangover keeps speech active across brief pauses between words.

## Run

```powershell
dotnet build SoundGuard/SoundGuard.csproj
SoundGuard\bin\Debug\net10.0-windows\SoundGuard.exe
```

Start and pause monitoring with the round microphone button on the Dashboard. Use "Preview notification" to check the alert popup.

## Data

Settings and history are stored in `%LOCALAPPDATA%\SoundGuard\`. Delete that folder for a clean start.

## Project layout

- `SoundGuard/` — WPF app: views, view models, audio capture, analysis, services, SQLite data layer
- `setup/` — offline protection (outbound firewall rule) installer
- `tools/` — icon generator and microphone capture test helper
- `DEVELOPMENT_SPEC.md` — full specification
