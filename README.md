# Yoosee Modern

**English** | [Português](README.pt-BR.md)

An unofficial Windows client for Yoosee cameras: live view, SD card recordings and a motion timeline. Built with WPF on .NET 10, with a C++/CLI bridge to the IoTVideo PC SDK.

> This project is not affiliated with or endorsed by Yoosee or Gwell/GWTimes. Use it only with cameras on your own account. The interface is currently in Brazilian Portuguese.

![Live view with four cameras](docs/images/live-view.png)

## Why this project?

The original Yoosee PC client kept freezing for me, and I didn't enjoy using it. So I built a smoother, simpler alternative for watching my cameras and finding what matters in the recordings.

## Features

- **Sign in** by scanning a QR code with the Yoosee mobile app.
- **Live view** in grids of 1, 2, 4, 6 or 8 cameras, with full screen, audio and PTZ controls.
- **SD card recordings**, with a calendar, a list of clips and a 24-hour timeline.
- **Motion highlights** on the timeline, with a photo on hover and previous/next buttons.
- **Timeline zoom**, from the whole day down to 10 minutes.
- **Two themes**, and a **demo mode** that needs no account or camera.

## Screenshots

All images come from demo mode, with fictional cameras.

**Recordings with motion highlighted on the timeline**

![Recordings screen with motion marks on the 24-hour timeline](docs/images/motion-timeline.png)

**Zoomed timeline**

![Timeline zoomed in to about three hours](docs/images/timeline-zoom.png)

**Blue theme**

![Live view in the blue theme](docs/images/blue-theme.png)

## SDK used

Video is handled by the IoTVideo PC SDK from GWTimes: **https://github.com/GWTimes/IoTVideo-PC**

- **The public version is not enough.** That repository dates from 2020; its DLL looks for cameras on a different server and has a different interface. This project uses the newer `IotVideoSDK.dll` (7,926,784 bytes, built June 6, 2024) that ships with the Yoosee PC client.
- **The header needs changes.** There is no public header for the newer DLL, so the build uses the 2020 one, adapted to the functions the DLL exports. See [Preparing the SDK](#preparing-the-sdk).
- **The SDK is not included.** Its repository states no license. Get it separately and check its terms before redistributing it.

## Requirements

- Windows x64
- .NET 10 SDK
- Visual Studio 2022 with C++ desktop tools and C++/CLI support for .NET
- The IoTVideo SDK, prepared as described below
- Visual C++ x64 runtime on the machine that runs the app

## Preparing the SDK

1. Download [GWTimes/IoTVideo-PC](https://github.com/GWTimes/IoTVideo-PC) into `vendor\IoTVideo-PC`.
2. Replace `Bin\IotVideoSDK.dll` with the newer version described above.
3. Create a `.def` file listing the functions that DLL exports, then recreate the `.lib` from a Visual Studio developer prompt:

   ```powershell
   lib /machine:x64 /def:IotVideoSDK.def /out:IotVideoSDK.lib
   ```

4. Adapt `IotVideoSDK\interface\IoTVideoPlayer.h` to those exports. The calls the bridge needs are in `VideoBridge/VideoBridge.cpp`. Recordings and motion history also need:

   ```cpp
   struct PlaybackNode    { uint64_t startTime; uint64_t endTime; std::string recordType; };
   struct PLaybackMessage { std::string deviceId; std::vector<PlaybackNode> nodes; };
   struct RecordDateList  { std::string deviceId; std::vector<uint64_t> dates; };

   // In IoTVideoSdk:
   unsigned int sendServiceMesg(std::string topic, std::string message);
   void addSendServiceRespListener(std::function<void(unsigned int, unsigned short, void*, unsigned int)> fn);
   ```

## Build

```powershell
.\Build-YooseeModern.ps1 -Configuration Release
```

If the SDK is somewhere else, add `-IoTVideoSdkRoot 'C:\path\to\IoTVideo-PC'`. The app is written to `YooseeModern\bin\Release\net10.0-windows`.

To try the interface with fictional cameras, with no account or network access:

```powershell
.\YooseeModern\bin\Release\net10.0-windows\YooseeModern.exe --demo
```

## Shortcuts

**Live view**

- `1` to `8`: select a camera
- Arrow keys: move the camera
- `M`: sound
- `F11`: full screen
- `Esc`: go back

**Recordings**

- `Space`: play or pause
- `←` / `→`: skip 10 seconds
- `P` / `N`: previous or next motion
- Mouse wheel, `+` / `-`: zoom the timeline
- Drag, or `Shift` + wheel: move the timeline
- `0`: show the whole day
- `M`: sound
- `Esc`: back to live view

## Known limitations

- **Unofficial services:** sign-in, the camera list and motion history depend on Yoosee servers and may stop working if they change.
- **One session at a time:** signing in to the same account on another PC client can end the video session. Scan a new QR code to reconnect.
- **Motion history:** the server keeps about 7 days. For older dates, only cameras that record on alarm show motion.
- **Playback start:** cameras can only start at certain points in a recording. One night recording started 21 seconds before the requested time.
- **Fast playback:** only 4x, at about one image per second. It sometimes freezes, and the app then reopens the video.
- **Intercom:** the controls exist, but sending microphone audio still needs an encoder compatible with the camera.
- **Not implemented:** downloading or deleting recordings, and reading an SD card inserted in the PC.

## Privacy and security

- The session is stored on your PC, encrypted with Windows DPAPI.
- Motion photos are kept in memory only.
- Diagnostic logging is off by default. Logs omit tokens, signatures and account or camera identifiers.
- **Do not redirect the app's standard output to a file:** the SDK writes the access token there.

## Tests

```powershell
dotnet run --project YooseeModern.Tests/YooseeModern.Tests.csproj
```

The tests use simulated responses and need no account, camera or SDK. The exit code is nonzero if any test fails.

## Technical notes

- **Camera list:** requests are signed as in the original client (`Core/RequestSigner.cs`). Only the first 96 characters of `accessToken` are sent; the next 32 form the HMAC-SHA1 key.
- **QR code:** the server holds the request until sign-in is authorized, or answers HTTP 504 after about 60 seconds. The app keeps trying until the code expires.
- **Connection:** the SDK opens cameras only after the server reports state 1 (online). State 3 means another sign-in ended the session.
- **Playback speed:** the SDK plays 15 fps recordings about 33% too fast. The bridge holds each frame until its time (`FrameRenderer::setPaced`).
- **Recording queries:** they run one at a time, because SDK answers do not identify the request.
- **Themes:** each file in `YooseeModern/Themes` is a theme. To add one, copy a file, change `ThemeName` and the colors, and rebuild.

## License

The code in this repository is under the [MIT License](LICENSE). The license does not cover the IoTVideo SDK, anything in `vendor/`, or the Yoosee name and brand, which belong to their respective owners.
