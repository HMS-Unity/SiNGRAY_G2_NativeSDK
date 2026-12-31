# SiNGRAY G2 Native SDK Release Notes

## 4.2.0.11 - December 31, 2026

### Changed

- Limited the RGB resolution controls in Viewer to 640x480, 1280x720, 1920x1080 and 3840x2160. Existing SDK resolution values remain available.

### Fixed

- Prevented stale RGB frames after a resolution change or preview restart.
- Corrected 4K RGB projection by scaling the camera intrinsics from the available 16:9 calibration.
- Moved RGB and ToF shutdown off the Unity main thread. RGB previews now release textures and frame buffers on resize or stop.
- Restored depth data when switching from ToF Point Cloud to Plane Detection.
- Reduced rendering stalls during SpatialMesh startup.

## 4.2.0.10 - December 30, 2026

### Fixed

- Fixed a startup error when stereo display calibration was incomplete.
- Corrected the SDK and Android app version labels.

## 4.2.0.9 - December 30, 2026

### Changed

- System Settings now shows **App only** when shared IPD storage is unavailable. Local storage requires no additional permission.

### Fixed

- Restored IPD controls in System Settings and applied adjustments to both eyes.
- Restored saved IPD settings after the app resumes or the device reconnects.

## 4.2.0.8 - December 30, 2026

### Fixed

- Fixed an issue where stopping one ToF reader interrupted other readers. The SDK now skips duplicate infrared frames.
- Released point cloud preview buffers and canceled pending captures on stop.
- Fixed an issue that could prevent SpatialMesh from restarting after a scan.

## 4.2.0.7 - December 30, 2026

### Fixed

- Reduced redundant RGB frame reads and texture uploads during AprilTag detection.
- Restored video-only RTSP streaming in the Samples Hub and fixed an issue that prevented streaming from restarting after a service disconnect.
- Restored Plane Detection in the Samples Hub using ToF reconstruction. The legacy plane detection API remains unavailable.

### Breaking changes

- Update `xvsdk-release.aar`, `xvxrlib-release.aar`, the SDK scripts and the Android manifest together.
- The native wrapper no longer exports the five `xv_irsphere_*` symbols. Remove direct calls to these symbols before upgrading. Public C# signatures and prefab paths are unchanged.

## 4.2.0.6 - December 30, 2026

### Fixed

- Fixed the Viewer controls for starting and stopping ToF infrared and depth streams independently.
- Fixed a null reference during stereo camera startup.
- Fixed MRTK camera profile deserialization errors on G2.
- Fixed a freeze when starting RGB AprilTag detection and restored fisheye AprilTag recognition.

## 4.2.0.5 - December 22, 2026

### Added

- Added independent control and frame events for [four fisheye cameras](Docs/API-Reference.md#four-fisheye-cameras) (`Fisheye0` through `Fisheye3`). Existing left and right stream names and values remain valid.

### Removed

- Removed the unused `BackgroudLoadRGB` sample script. Use `SingrayG2SensorStream.Rgb` for RGB previews.

## 4.2.0.4 - December 21, 2026

### Breaking changes

- Removed legacy plane detection, eye tracking, speech recognition and wake words, including the associated samples and speech AAR. Head gaze, hand tracking and audio recording remain available.
- Removed `LoadHandAR`, `Fire`, `RayCastTest` and `XSlamCameraController`. Use `XvSpatialMapManager.StartSlamMap()` to reset SLAM.
- Remove references to [retired APIs](Docs/API-Reference.md#removed-in-4204) and components from scripts, scenes and prefabs. Delete obsolete SDK files when upgrading in place.

## 4.2.0.3 - December 21, 2026

### Fixed

- Reduced the risk of a freeze when **Create Map** or **Load Map** resets SLAM.
- Fixed a false **Save Map** error and clarified when a map is saved but the map list cannot be updated.

## 4.2.0.2 - October 7, 2026

### Changed

- Updated the project to Unity `2022.3.62f3`. Install Android Build Support and fetch Git LFS assets before opening the project.
- Aligned the SDK and Android app versions. Android builds use IL2CPP and ARM64, with minimum API level 30 and target API level 35.

### Fixed

- Added a fallback for missing RGBD previews and enabled ToF point cloud rendering on startup.
- Made Plane Detection startup cancellable and improved camera cleanup. Stop streams you own and remove event listeners when leaving a scene.
- Fixed Spatial Map callback handling and feature point cleanup. Wait for the completion event before using a saved map.

### Removed

- Removed AI Talk and its sample, legacy Android demo activities and the Android branding postprocessor.

### Breaking changes

- Replace `XvNativeAPI` calls with the corresponding `API` methods.
- Update the namespace for `XvGazeButton` from `Xvisio.Input.UI` to `Singray.UI.Input`. The Unity asset GUID is unchanged.

## 4.2.0.1 - October 6, 2026

### Changed

- Updated the native Android SDK library `xvsdk-release.aar`.
- Updated the English [Demo and User Guide](Docs/Demo-and-User-Guide.md) and [API Reference](Docs/API-Reference.md).

### Removed

- Removed the previous custom logo and loading screen images.
