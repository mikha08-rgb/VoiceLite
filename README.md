# VoiceLite

Windows speech-to-text app. Press a hotkey, speak, press it again, and the text appears wherever your cursor is. Speech recognition runs on your own PC, powered by [Sherpa-ONNX](https://github.com/k2-fsa/sherpa-onnx) running NVIDIA speech models.

[![Download](https://img.shields.io/github/v/release/mikha08-rgb/VoiceLite)](https://github.com/mikha08-rgb/VoiceLite/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

## Install

**Requirements:** Windows 10/11 (64-bit), 8 GB RAM

1. Download [VoiceLite installer](https://github.com/mikha08-rgb/VoiceLite/releases/latest)
2. Run installer, launch from Start Menu

The installer includes the .NET 8 runtime and the Microsoft VC++ Redistributable. If the VC++ part does not get installed (for example, because you don't have administrator rights), VoiceLite tells you when it starts and opens Microsoft's download page.

## Usage

**Default hotkey:** `Ctrl+Alt+Space`

Press the hotkey → speak → press it again → text appears in the active window. If you would rather hold the key while you talk, choose push-to-talk in Settings.

To change the hotkey, open the VoiceLite window and click **Settings** (or press `Ctrl+,`). If the window is hidden, double-click the tray icon.

## Speech Engine

VoiceLite v2.0 uses **Parakeet TDT 0.6B v3** (~488MB download), an NVIDIA transducer model that runs entirely on CPU via [Sherpa-ONNX](https://github.com/k2-fsa/sherpa-onnx). NVIDIA reports an average word error rate of about 6.3% on English benchmarks for the original model. VoiceLite uses a smaller int8 version. It recognizes 25 European languages, and accuracy varies by language.

The model isn't bundled with the installer. On first launch, VoiceLite downloads it from GitHub Releases and extracts it to `%LocalAppData%\VoiceLite\models\parakeet-v3\`.

Settings also includes an opt-in **Translate to English** mode (Pro). It uses NVIDIA Canary 180M Flash to translate Spanish, French, or German speech directly to English on-device. Its separate ~154MB int8 model downloads only when requested.

## Features

- Works in most Windows apps (programs running as administrator do not accept text from VoiceLite unless it also runs as administrator)
- Silero VAD preprocessing (trims silence before transcription)
- Customizable hotkeys

## FAQ

**Offline?** Dictation is. Your voice is processed on your PC and is never uploaded. VoiceLite goes online to download the speech model on first launch (and the translation model if you ask for it), to check GitHub for updates when it starts and every 24 hours (you can turn this off), and to activate a Pro license once per PC.

**Languages?** Parakeet automatically recognizes 25 European languages. The optional Translate to English mode (Pro) currently accepts Spanish, French, or German speech.

**Works in games?** Yes. Use windowed mode if fullscreen blocks hotkey.

**Commercial use?** Yes, MIT license.

## Troubleshooting

| Problem | Fix |
|---------|-----|
| Windows Defender warning | Click "More info" → "Run anyway" |
| Hotkey doesn't work | Change in Settings — another app may use it |
| Low accuracy | Reduce background noise; speak more clearly. |

## Building from Source

```bash
# Build
dotnet build VoiceLite/VoiceLite.sln

# Run
dotnet run --project VoiceLite/VoiceLite/VoiceLite.csproj

# Test
dotnet test VoiceLite/VoiceLite.Tests/VoiceLite.Tests.csproj

# Release build + installer (requires Inno Setup)
dotnet publish VoiceLite/VoiceLite/VoiceLite.csproj -c Release -r win-x64 --self-contained
"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" VoiceLite/Installer/VoiceLiteSetup.iss
```

## Tech Stack

- .NET 8 / WPF
- [Sherpa-ONNX](https://github.com/k2-fsa/sherpa-onnx) (speech recognition runtime, in-process via P/Invoke)
- [Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) (NVIDIA, CC-BY-4.0) — speech model
- [Canary 180M Flash](https://huggingface.co/nvidia/canary-180m-flash) (NVIDIA, CC-BY-4.0) — optional speech-translation model
- [Silero VAD](https://github.com/snakers4/silero-vad) (voice activity detection, ONNX)
- [NAudio](https://github.com/naudio/NAudio) (audio capture)

## Credits & Attribution

VoiceLite uses NVIDIA's **Parakeet TDT 0.6B v3** and optional **Canary 180M Flash** models under the [Creative Commons Attribution 4.0 International (CC-BY-4.0)](https://creativecommons.org/licenses/by/4.0/) license. VoiceLite uses int8 ONNX conversions of both models made by the [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) project and does not change those files. The full license text and usage notices are included in the `LICENSES/` directory of the installation.

## Contributing

[Report bugs](https://github.com/mikha08-rgb/VoiceLite/issues) · [Request features](https://github.com/mikha08-rgb/VoiceLite/issues) · [Submit PRs](https://github.com/mikha08-rgb/VoiceLite/pulls)

## License

MIT
