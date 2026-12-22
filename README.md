# ripAudio (.NET 8 / Windows)

A dark WPF desktop app for extracting audio from supported public media URLs and converting local video files.

## Requirements

- Windows 10/11 (64-bit)
- .NET 8 SDK to build
- The Windows media-tool binaries listed below at build time

## Bundle yt-dlp and FFmpeg into the app

This project is configured to embed the media tools as resources inside `ripAudio.exe`. At runtime, ripAudio silently extracts them to `%LOCALAPPDATA%\ripAudio\Tools` and runs them from there. They do not need to sit beside the application, and the user does not need to install them separately.

1. Create this folder if it does not already exist: `ripAudio\ripAudio\tools\`
2. Put these Windows x64 executables in that folder:
   - `yt-dlp.exe` — from https://github.com/yt-dlp/yt-dlp/releases/latest
   - `ffmpeg.exe` — from a Windows build linked by https://ffmpeg.org/download.html
   - `ffprobe.exe` — recommended alongside FFmpeg; use the matching build
   - `deno.exe` — required for full YouTube JavaScript challenge support (Deno 2.3.0 or newer; download the Windows x64 `deno.exe`, not `denort.exe`)
3. Build/publish using the command below. The files present in `tools` at build time are embedded in the app. If they are missing, the project still builds, but the app will fall back to looking beside itself or on PATH.

**Important:** FFmpeg builds have different licensing configurations (LGPL/GPL and optional codec dependencies). Check the exact build's license and redistribution terms before bundling or distributing it. Include any required notices/source offer. Keep yt-dlp and FFmpeg updated as sites and codecs change.

## Build

Open a terminal in the folder containing `ripAudio.sln` and run:

```powershell
dotnet restore .\ripAudio\ripAudio.csproj
dotnet build .\ripAudio\ripAudio.csproj -c Release
```

The executable will be in:

`ripAudio\bin\Release\net8.0-windows\ripAudio.exe`

For one self-contained 64-bit Windows executable (does not require the .NET Desktop Runtime on the target PC):

```powershell
dotnet publish .\ripAudio\ripAudio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The single executable will be under `ripAudio\bin\Release\net8.0-windows\win-x64\publish\ripAudio.exe`. The media tools (including deno.exe) are embedded; do not copy them beside the published EXE. If you omit deno.exe at build time, YouTube downloads will show a clear setup warning; other supported extractors can still work.

## How it works

- URL downloads use the embedded yt-dlp with its audio extraction postprocessor and embedded FFmpeg. At first use, the app extracts these helper executables into the current Windows user profile under LocalAppData.
- For YouTube URLs, ripAudio passes the embedded Deno executable to yt-dlp using `--js-runtimes`, and enables the EJS GitHub remote-component fallback. Official yt-dlp Windows executables bundle EJS scripts; the remote fallback covers compatible builds that do not.
- YouTube may still return HTTP 403 for formats requiring a valid Proof of Origin (PO) Token or authorized session. Deno/EJS solves JavaScript challenges but does not generate every required PO Token. YouTube downloads now retain verbose yt-dlp diagnostics so a missing token can be distinguished from an FFmpeg conversion error. See the official yt-dlp PO Token Guide for supported setup options.
- MP3 uses the selected constant bitrate (320, 256, 192, 128, or 96 kbps).
- WAV uses uncompressed 32-bit PCM.
- Local video conversion uses FFmpeg and processes the first audio stream in each input file. Use **Save MP3** or **Save WAV** to write the converted files to the selected output folder. Multiple dropped files are supported.
- Output is saved to `%USERPROFILE%\Music\ripAudio`.

## Audio quality notes

WAV is an uncompressed PCM container, not a way to recover detail that was already removed from a lossy source. It avoids adding another lossy encoding step when extracting/decoding the source. An MP3 made at 320 kbps is still a lossy re-encode; it cannot improve the original source quality. The downloader selects the best audio stream yt-dlp can access for the supplied URL.

## Usage and platform limitations

Use this app only for media you own or are authorized to download and convert, and follow each service's terms and applicable copyright law. The app does not bypass DRM, paywalls, private-account restrictions, or login controls. Some sites may restrict automated access, change their delivery methods, or require an authorized official download method; in those cases a URL may not work. This app does not collect or store account credentials or browser cookies.


## Troubleshooting YouTube HTTP 403

A 403 is a server refusal of a particular media request, not inherently an MP3 encoder error. Deno and yt-dlp-ejs address YouTube JavaScript challenges, but some YouTube player clients additionally require a Proof of Origin (PO) Token. The verbose error output in ripAudio should identify the affected client and whether a token is missing. See the official [yt-dlp EJS guide](https://github.com/yt-dlp/yt-dlp/wiki/EJS) and [PO Token Guide](https://github.com/yt-dlp/yt-dlp/wiki/PO-Token-Guide).
