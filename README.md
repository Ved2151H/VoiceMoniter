# VoiceMoniter (SoundGuard)

SoundGuard is a Windows desktop app that watches your microphone level. When your voice stays above a limit, a small alert pops up in the bottom-right corner of the screen.

- C# / .NET 10, WPF, Windows only
- WASAPI shared-mode microphone capture (NAudio.Wasapi)
- Local loudness analysis with a manual limit or a limit set from your average
- Alert popup with a live "High for N s" counter, cooldown and preview
- Daily history and recent alerts in a local SQLite database
- Settings, tray icon, launch on Windows startup
- No network code; optional firewall rule blocks outbound connections for the app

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
