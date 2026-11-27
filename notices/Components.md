# Distributed components

The Stillwall code, sample wallpapers, and depth template were written for this project. The implementation uses these separately maintained components.

| Component | Upstream distribution |
|---|---|
| mpv 0.42.0 | [Exact Windows binary and upstream source](https://github.com/mpv-player/mpv/releases/tag/v0.42.0). The build script checks the release archive SHA-256. The mpv copyright and license files accompany the installer. |
| MiDaS v2.1 small | [Model weights and release](https://github.com/isl-org/MiDaS/releases/tag/v2_1). Stillwall runs the model locally using ONNX Runtime. |
| ONNX Runtime 1.22.1 | [Microsoft ONNX Runtime](https://github.com/microsoft/onnxruntime/tree/v1.22.1) |
| WebView2 | [Microsoft WebView2 SDK and runtime](https://developer.microsoft.com/microsoft-edge/webview2/) |
| Windows App SDK 1.7 | [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) |
| CefSharp and Chromium Embedded Framework | [CefSharp](https://github.com/cefsharp/CefSharp) and [CEF](https://bitbucket.org/chromiumembedded/cef). The native player is an optional MSI feature. |
| NAudio 2.2.1 | [NAudio](https://github.com/naudio/NAudio/tree/v2.2.1) |
| .NET runtime | [Microsoft .NET runtime](https://github.com/dotnet/runtime) |

VLC integration loads the user's installed 64-bit VLC 3 runtime. FFmpeg, WiX, and PresentMon are build or verification tools.

