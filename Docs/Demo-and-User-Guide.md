# SiNGRAY G2 Native SDK User Guide

Use the **SDK Samples Hub** to explore 15 modules in one app. For a camera-only build, select **Viewer**. For hardware keys or camera calibration, build **KeyInput** or **Calibration** separately.

[Project overview](../README.md) · [API reference](API-Reference.md) · [Release notes](../RELEASE_NOTES.md)

## Set up the project

| Component | Configuration for SDK 4.2.0.11 |
| --- | --- |
| Unity Editor | 2022.3.62f3 with Android Build Support, Android SDK and NDK Tools, and OpenJDK |
| Android player | IL2CPP, ARM64, minimum API 30, target API 35 |
| MRTK | 2.8.3, supplied as local packages under `Packages/MixedReality` |
| Sample app | **singray SDK** · `com.singray.ToFViewer` |

Install Git and Git LFS. From a terminal, download the project and its binary dependencies.

```sh
git lfs install
git clone --branch dev/4.2 https://github.com/HMS-Unity/SiNGRAY_G2_NativeSDK.git
cd SiNGRAY_G2_NativeSDK
git lfs pull
git lfs fsck
```

Open the repository root in Unity Hub. Keep Git available while Unity resolves the packages listed in [the package manifest](../Packages/manifest.json). Wait for import to finish and resolve any Console errors before building.

### Upgrade an existing project

Update the SDK scripts, [Android manifest](../Assets/Plugins/Android/AndroidManifest.xml) and both Android libraries together. Keep the other plug-ins and their Android import settings in place. Keep the Unity `.meta` files with their assets. The two libraries are under `Assets/XRFoundation/Core/Sdk/`.

- `Xslam/Plugins/Android/xvsdk-release.aar`
- `XR/Plugins/Android/xvxrlib-release.aar`

Review the [upgrade notes](../RELEASE_NOTES.md) if your app calls native functions directly. In particular, remove calls to the five retired `xv_irsphere_*` symbols before upgrading from a version earlier than 4.2.0.7.

## Build and install

1. In Unity, open **File > Build Settings**, select **Android** and choose **Switch Platform** if needed. Confirm the player settings above.
2. Choose **Singray > Toolkit > Build Scenes > SDKSamples**. The command builds the Hub and prints the APK path in the Console. For a single demo, choose its name from the same menu.
3. Connect the G2, enable USB debugging and accept the computer authorization prompt. Run the commands below from the repository root, replacing the example filename with the generated name.

   ```sh
   adb devices
   adb install -r "build/SDKSamples_yyyyMMdd_HHmmss.apk"
   ```

4. Open **singray SDK** from the headset launcher. Grant the permissions needed by the selected sample.

The samples share an Android application identifier. Installing another sample with the same signing key replaces the installed build. Back up any files you need before removing a previous installation.

### Select a scene manually

The supplied [Build Settings](../ProjectSettings/EditorBuildSettings.asset) enable **Viewer** and leave **TofPointCloud** disabled. For a manual Hub build, open `Assets/XRFoundation/SampleScenes/SDKSampleHub/Scenes/SDKSamples.unity`, use **Add Open Scenes**, and make it the only enabled scene. Choose **Build** to create an APK. Simply opening a Unity scene leaves the configured build order unchanged.

## SDK Samples Hub

Select a category and then a module. Raise your left palm to access the menu. **Home** returns to the catalog and releases the active sample. **Hide** dismisses the catalog. Raise your palm and choose **Samples** to reopen it. With a keyboard connected, Escape or Backspace also returns home from a module.

| Category | Modules |
| --- | --- |
| Sensors & Cameras | [Camera Viewer](#camera-viewer), [RGBD](#rgbd), [ToF Point Cloud](#tof-point-cloud), [MR Video Capture](#mr-video-capture) |
| Spatial Understanding | [QR Code](#qr-code), [Spatial Map](#spatial-map), [Spatial Mesh](#spatial-mesh), [Tag Recognizer](#tag-recognizer), [Plane Detection](#plane-detection) |
| Interaction | [Keyboard](#keyboard), [Static Gesture](#static-gesture), [MRTK2](#mrtk2) |
| Media & System | [Media Recorder](#media-recorder), [Device Info & IMU](#device-info--imu), [System Settings](#system-settings) |

The hand menu also provides [MR recording](#media-recorder) and [RTSP streaming](#rtsp-streaming). Stop these actions explicitly when finished. When switching between depth features, wait for the current sensor to stop before starting another scan.

## Sensors & Cameras

### Camera Viewer

Open **Sensors & Cameras > Camera Viewer**. Use **StartCapture** and **StopCapture** on the panel for each stream. Start one stream at a time so you can identify each view.

- **RGB** shows the color camera. Select a resolution to start or switch the preview. Wait for **Actual** to match **Requested** and the timestamp to advance.
- **ToF Depth** and **ToF IR** show depth and infrared data. Start both, then stop either one to keep the other running. The default ToF request is QVGA at 30 FPS.
- **Fisheyes** provide left and right views plus **Fisheye 2** and **Fisheye 3** on supported devices. Each view has independent controls.
- **MR** combines the color camera with virtual content. Stop MR and any other RGB consumers before changing the RGB resolution.

| RGB setting | Values |
| --- | --- |
| Viewer preset | 1920 × 1080 at 30 FPS |
| Viewer buttons | `640x480`, `1280x720`, `1920x1080`, `3840x2160` |
| Product API default | 1280 × 720 at 30 FPS |
| Additional API modes | 320 × 240 and 2560 × 1920, subject to device support |

RGB frame rate is a configuration value. The camera determines the actual capture rate. At 4K, the SDK scales the available 16:9 camera intrinsics for projection. Use a lower resolution if the preview falls behind head movement.

### RGBD

Wait for the RGB preview to appear. Use the directional controls to move the selection to a visible surface. The panel reports the image pixel, world coordinates and **Headset distance** in meters. The sphere marks the recovered 3D point. Distance is measured from the viewing camera to that point. If the frame expires or no depth is available, select a different surface and wait for the marker to return.

### ToF Point Cloud

Start point capture and look at nearby objects. With **Color By Distance** enabled, points range from yellow nearby through green to blue farther away. The color scale covers 0.5 to 5 meters. Stop capture before opening Plane Detection or Spatial Mesh.

### MR Video Capture

Choose **Start** and wait for a live camera image with virtual objects overlaid. Choose **Stop** to end the preview. To save a clip, use [MR recording](#media-recorder).

## Spatial Understanding

### QR Code

Select **Scan / Stop** and hold the code in view. The first accepted nonempty result appears as plain text. Links stay inactive. The display returns to scanning when the result expires. Select **Scan / Stop** again to release the camera.

### Spatial Map

1. Choose **Create Map** to reset tracking and establish a new origin. Allow tracking to resume before moving.
2. Look around a textured area. Enable **FeaturePoint** to see the features collected during mapping.
3. Choose **Save Map** and wait for the saved entry to appear before starting another operation.
4. Select an existing entry to load its map. Look at the original surroundings to help the device localize. The similarity indicator describes localization against the saved map.

### Spatial Mesh

Choose **StartDetection** to scan and **StopDetection** to end or cancel the scan. **Render** controls mesh visibility. **Collider** independently controls collision geometry. Use **Arrow** or **Line** for annotations and the corresponding **Clear** control to remove them.

### Tag Recognizer

Choose a printed AprilTag from the `36h11` family. Set its physical size with a centimeter preset or enter the size in meters. For an 8 cm tag, enter `0.08`. Select **FishEye_Apriltag** or **RGB_Apriltag** and hold the entire tag in view. For the RGB detector, allow time for two fresh camera frames. Use **RGB_QRCode** for QR targets. Select **StopTagDetector** to end recognition.

### Plane Detection

Choose **Start scan** and slowly look across a floor, tabletop or wall. Switch between **Fill planes** and **Outlines**. **Hide planes** and **Show planes** control visibility while scanning continues. Choose **Stop scan** to clear the geometry and release the depth sensor.

This Hub sample uses ToF reconstruction. The legacy `XvPlaneManager` API remains unavailable.

## Interaction

### Keyboard

Select **Open Keyboard** and type a short message. The Hub uses the MRTK **NonNativeKeyboard**. To work with the SDK's separate keyboard example, build **Keyboard** from the Unity menu.

### Static Gesture

Hold one hand in view, make a gesture and read the corresponding left or right label. Repeat with the other hand. In the Editor, number keys 0 through 9 simulate press states. The current gesture label uses native tracking.

### MRTK2

Aim a hand ray at a control and pinch to select it. Move closer and press a near-interaction control directly. When reusing the sample, keep a single XR rig and input system.

## Media & System

### Media Recorder

Use the recording controls to capture a screenshot or record a video. In the Hub hand menu, select **Start Recording** and wait for the MR camera. **Cancel Recording** cancels preparation. Select **Stop Recording** to finish and wait for the saved path before exiting. A screenshot also needs a fresh camera frame.

### RTSP streaming

1. Connect the G2 and the receiving computer to the same network. Select **Media & System > Start RTSP** or use **Start Streaming** in the hand menu. Both controls operate the same session. Press either control only once while it starts.
2. Wait for the app to display the stream address. In VLC, choose **Media > Open Network Stream** and open the displayed URL, in the form `rtsp://<G2-IP>:8554/stream/0`.
3. Select **Stop RTSP** in the catalog or **Stop Streaming** in the hand menu to end the session. To reconnect, start streaming again, wait for the URL and reopen it in the player.

The endpoint carries MR video only. Streaming stops when the app pauses. Recording and streaming share the MR camera, so stop both before changing the RGB resolution.

### Device Info & IMU

Read the device model, SDK version and active runtime mode. Select **IMU / Stop**, gently turn the headset and watch the motion readings change. The panel refreshes up to ten times per second. Select the same control to stop.

### System Settings

Use the plus and minus controls to adjust brightness, volume, lens tint or interpupillary distance (IPD).

| Setting | What to expect |
| --- | --- |
| Brightness | The settings manager accepts levels 0–9. The product API `SetDisplayBrightness` accepts 1–9. |
| Volume | Each press changes one step. The maximum comes from the device. |
| Electrochromic | Levels 0–7 control lens tint. The displayed level is cached. |
| IPD | Each press changes 1 mm within 55–75 mm. Wait for stereo calibration to finish before making another adjustment. |

For IPD, **XR only** indicates a rendering adjustment. **Saved** indicates a verified shared value. **App only** keeps the value in the current app without additional storage permission. **Not saved** indicates that persistence failed. The SDK can restore the saved setting after resume or reconnection. See [IPD application and persistence](API-Reference.md#ipd-application-and-persistence) for the relationship between saved settings and eye separation.

## Standalone samples

Use **Singray > Toolkit > Build Scenes** to build a sample directly. The paths below are relative to `Assets/XRFoundation/SampleScenes/`.

| Menu item | Scene |
| --- | --- |
| SDKSamples | `SDKSampleHub/Scenes/SDKSamples.unity` |
| Viewer | `Viewer/Scenes/Viewer.unity` |
| Rgbd | `Rgbd/Scenes/Rgbd.unity` |
| TofPointCloud | `TofPointCloud/Scenes/TofPointCloud.unity` |
| MRVideoCapture | `MRVideoCapture/Scenes/MRVideoCapture.unity` |
| QRCode | `QRCode/Scenes/QRCode.unity` |
| SpatialMap | `SpatialMap/Scenes/SpatialMap.unity` |
| SpatialMesh | `SpatialMesh/Scenes/SpatialMesh.unity` |
| TagRecognizer | `TagRecognizer/Scenes/TagRecognizer.unity` |
| Keyboard | `Keyboard/Scenes/Keyboard.unity` |
| StaticGesture | `StaticGesture/Scenes/StaticGesture.unity` |
| MRTK2 | `MRTK2/Scenes/MRTK2.unity` |
| MediaRecorder | `MediaRecorder/Scenes/MediaRecorder.unity` |
| DeviceInfo | `DeviceInfo/Scenes/DeviceInfo.unity` |
| SystemSetting | `SystemSetting/Scenes/SystemSetting.unity` |
| KeyInput | `KeyInput/Scenes/KeyInput.unity` |
| Calibration | `Calibration/Scenes/Calibration.unity` |
| Gaze | `Gaze/Scenes/Gaze.unity` |
| IRToWorld | `IRToWorld/Scenes/IRToWorld.unity` |

The Hub creates Plane Detection from the ToF reconstruction sample and offers RTSP as an action. Neither has a dedicated **Build Scenes** command. For a standalone streaming scene, open [RTSPStreamer](../Assets/XRFoundation/SampleScenes/RTSPStreamer/Scenes/RTSPStreamer.unity) and follow the [manual build steps](#select-a-scene-manually).

### KeyInput

Press and release Confirm, Back or a volume key, then turn the rotary control. The panel shows the mapping, held state, click count, rotary totals and recent events with raw type and state. **Clear Log** clears the history. The Editor provides simulation buttons. KnobButton and Adjustment need explicit mappings in a custom profile. See [Keys and MRTK Buttons](Keys-and-Buttons.md).

### Calibration

Choose **Read and Save** after the device is ready. Keep the sensors available until the operation finishes. Look for the `[Calibration]` entry in the Android log. It gives the path to `camera_calibration_*.json` under `Application.persistentDataPath`. Inspect the status for each section before using the data.

The [calibration report](API-Reference.md#calibration-reads) covers RGB at 1920 × 1080, 1280 × 720 and 640 × 480, ToF and up to four fisheye cameras indexed 0–3. When SEUCM is unavailable, the legacy Unified and PDM readers cover the stereo pair. The 4K preview uses scaled intrinsics.

## Editor simulation and integration

In `Auto` mode, `Singray.G2.SingrayG2Manager` uses simulation in the Editor and native services in an Android player. Synthetic preview textures are 512 × 288 for RGB and 320 × 240 for ToF. Configured frame metadata may differ. Foundation samples that call native libraries directly require the device.

1. Start from a sample with the required XR and MRTK components. Keep one active XR rig. The [XvXRManager](../Assets/XRFoundation/Core/Sdk/XR/Resources/XvXRManager.prefab) and [XvXRInput](../Assets/XRFoundation/Core/Sdk/XR/Resources/XvXRInput.prefab) prefabs are in `Assets/XRFoundation/Core/Sdk/XR/Resources/`. Preserve their names and paths. If your scene already has an initialized rig, add the feature prefab and assign its manager references in the Inspector.
2. Resolve `SingrayG2Manager.Instance` on the Unity main thread. Wait for `IsSdkReady`, apply settings, subscribe to frame events and start capture.
3. Use image coordinates for RGBD queries. Copy data you need to retain from SDK-owned textures or buffers.
4. On disable, unsubscribe and stop the streams your component owns. When restarting, acquire the new texture reference.

See the [API reference](API-Reference.md) for stream settings, events and Foundation managers.

## Troubleshooting

| Symptom | Action |
| --- | --- |
| Unity cannot import a package or Android library | Run `git lfs pull` and `git lfs fsck`. Confirm the `.tgz` and `.aar` files contain binaries and Git is available to Unity. |
| The wrong sample opens | Build **SDKSamples** explicitly or check the first enabled scene. Install the newly generated APK. |
| Android rejects the update | Check the application identifier and signing key against the installed app. |
| RGB is busy or the resolution stays unchanged | Stop MR preview, recording and streaming. Select the desired resolution again. If no frame arrives within ten seconds, try a lower mode. |
| A depth module is waiting for the sensor | Stop the previous capture, return Home and allow shutdown to finish. Reopen the module when the sensor is free. |
| VLC cannot connect | Wait for the displayed URL, check network reachability on port 8554 and reopen the stream after each restart. |
| A setting or camera works differently in the Editor | Check the runtime mode and run the Android build on the G2 with the required permissions. |
