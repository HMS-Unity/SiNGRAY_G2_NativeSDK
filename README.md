# SiNGRAY G2 Native SDK for Unity

**4.2.0.11** · [User guide](Docs/Demo-and-User-Guide.md) · [API reference](Docs/API-Reference.md) · [Release notes](RELEASE_NOTES.md)

Build Android applications for the SiNGRAY G2 headset with Unity. This project includes the C# SDK, Android libraries, XR and MRTK input components, and sample scenes. Start with the **SDK Samples Hub** to explore the device or open a standalone scene to study one feature.

## Quick start

Install **Unity 2022.3.62f3** with Android Build Support, Android SDK and NDK Tools, and OpenJDK. Install Git and Git LFS before downloading the project.

```sh
git lfs install
git clone --branch dev/4.2 https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK.git
cd SiNGRAY_G2_NativeSDK
git lfs pull
git lfs fsck
```

1. Open the repository root in Unity Hub and wait for package import to finish. The project includes MRTK 2.8.3 packages.
2. In **File > Build Settings**, switch to **Android**. The project uses IL2CPP, ARM64, minimum API 30 and target API 35.
3. Select **Singray > Toolkit > Build Scenes > SDKSamples**. Unity writes the Hub APK to `build/SDKSamples_yyyyMMdd_HHmmss.apk`.
4. [Install the APK](Docs/Demo-and-User-Guide.md#build-and-install) and open **singray SDK** on G2. Select **Sensors & Cameras > Camera Viewer** to start a preview.

The build command selects the [SDKSamples scene](Assets/XRFoundation/SampleScenes/SDKSampleHub/Scenes/SDKSamples.unity) directly. Unity's default Build Settings select [Viewer](Assets/XRFoundation/SampleScenes/Viewer/Scenes/Viewer.unity) for a camera-only build.

## Explore the samples

The [Hub](Docs/Demo-and-User-Guide.md#sdk-samples-hub) contains 15 modules in four categories.

| Category | Modules |
| --- | --- |
| Sensors & Cameras | Camera Viewer, RGBD, ToF Point Cloud, MR Video Capture |
| Spatial Understanding | QR Code, Spatial Map, Spatial Mesh, Tag Recognizer, Plane Detection |
| Interaction | Keyboard, Static Gesture, MRTK2 |
| Media & System | Media Recorder, Device Info & IMU, System Settings |

For [video-only RTSP streaming](Docs/Demo-and-User-Guide.md#rtsp-streaming), choose **Media & System > Start RTSP**. This control operates independently of the module list.

Use [standalone samples](Docs/Demo-and-User-Guide.md#standalone-samples) for focused builds. **KeyInput** displays hardware key events. **Calibration** exports camera calibration data to JSON. Each sample uses the same application ID, `com.singray.ToFViewer`, by default.

## Integrate the SDK

| Task | Where to start |
| --- | --- |
| Set up your Unity scene | [XR setup and sensor lifecycle](Docs/Demo-and-User-Guide.md#editor-simulation-and-integration) |
| Display camera frames | [RGB preview](Docs/API-Reference.md#rgb-preview) and [four fisheye cameras](Docs/API-Reference.md#four-fisheye-cameras) |
| Read depth and motion | [Point clouds and RGBD](Docs/API-Reference.md#point-clouds-and-rgbd) and [IMU](Docs/API-Reference.md#imu) |
| Add spatial features, recognition or recording | [Foundation APIs](Docs/API-Reference.md#foundation-apis) |
| Handle device keys and hand input | [Key input API](Assets/XRFoundation/Core/Input/README.md) and [MRTK buttons](Docs/Keys-and-Buttons.md) |
| Adjust brightness, volume, lens tint or IPD | [System settings](Docs/API-Reference.md#system-settings) |

When upgrading, keep the SDK scripts, Unity `.meta` files, [Android manifest](Assets/Plugins/Android/AndroidManifest.xml), `xvsdk-release.aar` and `xvxrlib-release.aar` together. Review the [compatibility notes](Docs/API-Reference.md#compatibility) before using direct native bindings.

## Optional Windows companion

SiNGRAY G2 Configure **2.3.8.16** installs apps, transfers files and manages devices over USB or a local network. It has its own release cycle.

[Windows installer](https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK/releases/download/configure-v2.3.8.16/SiNGRAY_G2Configure_Setup_2.3.8.16.exe) · [English quick guide](https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK/releases/download/configure-v2.3.8.16/01_User_Manual_EN.html) · [Installation notes](https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK/releases/tag/configure-v2.3.8.16)
