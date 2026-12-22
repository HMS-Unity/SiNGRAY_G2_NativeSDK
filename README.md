# SiNGRAY G2 Native SDK

Native SDK and Unity integration for SiNGRAY G2 AR devices, including Android native libraries, MRTK2 integration, sensor APIs, and sample applications.

## Update log

### 2026-12-22 | Four fisheye cameras

- Start, stop and monitor [four fisheye channels](Docs/API-Reference.md#four-fisheye-cameras) through `SingrayG2Manager`. Existing left and right stream identifiers remain valid.

### 2026-12-21 | SDK cleanup

- Removed plane detection, eye tracking, speech recognition and legacy test scripts. Review the [breaking changes](RELEASE_NOTES.md#4204---december-21-2026) before upgrading.

### 2026-12-21 | Spatial Map

- Reduced the risk of freezing during SLAM reset and corrected a false error in Save Map. See [Release Notes](RELEASE_NOTES.md#4203---december-21-2026).

### 2026-12-20 | G2 sample catalog and input settings

- Open [SDKSamples](Assets/XRFoundation/SampleScenes/SDKSampleHub/Scenes/SDKSamples.unity) for the 14-module Hub. **Spatial Understanding > QR Code** displays decoded text. **Media & System > Device Info & IMU** shows the device model, SDK version, runtime mode and motion data.
- Choose **Singray > Toolkit > Build Scenes** for separate [QRCode](Assets/XRFoundation/SampleScenes/QRCode/Scenes/QRCode.unity), [DeviceInfo](Assets/XRFoundation/SampleScenes/DeviceInfo/Scenes/DeviceInfo.unity) and [Calibration](Assets/XRFoundation/SampleScenes/Calibration/Scenes/Calibration.unity) builds. Calibration exports RGB, ToF and fisheye data to JSON.
- RGBD shows the selected pixel, world coordinates and distance from the viewing camera in meters. The Hub uses the standalone preview orientation. System Settings adds electrochromic levels 0 through 7 and hides IPD controls pending verification.
- Tune **XvXRInput > Left Hand Ray** and filter SDK messages by severity. See [input and diagnostics](Docs/API-Reference.md#g2-input-and-diagnostics).
- Removed redundant Viewer and point cloud variants and the standalone eye tracking and plane detection scenes. Retired legacy BaseScene, speech, eye tracking, plane detection and AR301 build shortcuts. RTSP controls are hidden pending playback verification. Shared APIs and Hub source scenes remain available.
- Unity checks covered six scenes, all 14 Hub module references, Hub regeneration, 21 resource lifecycle checks and Android script compilation. Camera accuracy, decoded content, motion data, lens shading and hand interaction still need G2 verification.

## Documentation

- [Customer SDK Delivery](Docs/Delivery/README.md): integration files, dependency inventories, local review scope and clean-project acceptance checklist.

- [Release Notes](RELEASE_NOTES.md): versioned development changes since October 6, 2026, validation results, and upgrade notes.
- [Demo and User Guide](Docs/Demo-and-User-Guide.md): environment setup, demo scenes, Android builds, device operation, integration, and troubleshooting.
- [API Reference](Docs/API-Reference.md): product interfaces, sensor settings, events, data types, Foundation feature managers, and native interop guidance.
- [Keys and MRTK Buttons](Docs/Keys-and-Buttons.md): device-key setup, default mappings, MRTK press-cycle protection, and verification steps.
- [Key Input API Guide](Assets/XRFoundation/Core/Input/README.md): complete C# examples, mapping profiles, event lifecycle, and simulation.

## SiNGRAY G2 Configure for Windows

SiNGRAY G2 Configure is a Windows desktop companion for managing G2 devices over USB or a local network. Use it to install apps, transfer files, preview and download photos or videos, perform device OTA updates, and access device controls and diagnostic logs.

**Configure version: 2.3.8.16**

- [Download the Windows installer](https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK/releases/download/configure-v2.3.8.16/SiNGRAY_G2Configure_Setup_2.3.8.16.exe)
- [Download the English Quick User Guide](https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK/releases/download/configure-v2.3.8.16/01_User_Manual_EN.html) — open the downloaded HTML in a browser; all screenshots are embedded.
- [Release details and installation notes](https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK/releases/tag/configure-v2.3.8.16)

Run the installer, open Configure, and select your connected G2 device. Configure has its own version number, separate from the Native SDK version below.

## Development branch

The `dev/4.2` branch contains the `4.2.0.2` development project. Use Unity **2022.3.62f3** with Android Build Support. This is the recorded Unity 2022 editor version; Unity 6 migration is not part of this branch. The current Android configuration uses IL2CPP, ARM64, minimum API 30, and target API 35.

```sh
git lfs install
git clone --branch dev/4.2 git@github.com:HMS-Unity/SiNGRAY_G2_NativeSDK.git
cd SiNGRAY_G2_NativeSDK
git lfs pull
git lfs fsck
```

Open the repository root in Unity Hub and allow package import to finish. The current enabled build scene is `Assets/XRFoundation/SampleScenes/Viewer/Scenes/Viewer.unity`. For the categorized demo hub, open `Assets/XRFoundation/SampleScenes/SDKSampleHub/Scenes/SDKSamples.unity` and configure it as the entry scene in Build Settings.

### Android entry scene

![Android Build Settings with Viewer enabled](Docs/images/android-build-settings.jpg)

Actual Editor screenshot captured on October 7, 2026. It shows the Android target and Viewer entry scene, not an APK build result or live device output. To test the reported sample issues, replace the entry scene with `SDKSamples.unity` before building.

## Current integration changes

- Consolidated the supported `xv-wrapper` bindings into the global `API` class. Update callers of the removed `XvNativeAPI` class to use `API`.
- Moved `XvGazeButton` to `Singray.UI.Input` while preserving its asset identity.
- Removed the obsolete branding postprocessor, legacy Java demo activities, and AI Talk implementation and sample. Required native libraries remain.
- Updated RGBD preview setup, ToF point-cloud display startup, plane-detection initialization and parsing, and spatial-map callback and native-memory handling.

## Validation status

Managed runtime and Editor compilation completed with no errors; existing warnings remain. Eight plane-parser checks passed. RGBD, ToF Point Cloud and Spatial Map still require regression testing on G2 hardware. These code changes do not establish that the reported device failures are resolved.

This is a development build. Editor simulation does not validate native device behavior; test the selected features on the target G2 hardware and firmware before deployment. See the [device regression checklist](Docs/Demo-and-User-Guide.md#device-regression-checklist) for expected results and evidence to collect.

## Sample lifecycle update (November 2026)

The sample display name is **singray SDK**. CameraDemo, RGBD, point clouds, MR capture, spatial maps/meshes, tag recognition and static gestures received sample or lifecycle updates. Existing standalone, legacy-menu and Hub layouts are retained.

Diagnostic APKs are built from this same Unity project with one standalone sample scene selected per build. The SDK Samples Hub remains a separate centralized entry scene using module prefabs; these tests did not merge all samples into one scene.

See [change notes](Docs/SDK-Changes-20261102.txt) and [customer delivery plan](Docs/SDK-Customer-Delivery-Plan.txt) for scope, historical checks, user feedback and known limitations. User testing found no obvious issues in the exercised samples; this does not establish native reset root-cause resolution, full long-run coverage or clean customer-project acceptance.

## Optional RGB alignment diagnostic

[RGB AprilTag Alignment Demo](Assets/XRFoundation/SampleScenes/RgbTagAlignment/README.md):
independent RGB-only 36h11/ID0 detection and 80 mm PnP, timestamped world Plane,
lock comparison and left-palm MR recording. Includes technical route, reproduction
steps and evidence limits; original sample scenes remain unchanged.

## English SDK wording

SDK comments, UI and documentation use English. The repository-wide audit also
checks escaped serialized text and legacy encodings, with explicit hash-bound
exceptions for approved functional language data. See
[SDK English wording audit](Docs/SDK-English-Language-Audit.md) and run
`python Tools/Validation/check_sdk_english.py` before publishing wording changes.
