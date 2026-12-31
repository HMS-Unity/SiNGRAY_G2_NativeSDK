# SiNGRAY G2 Native SDK API Reference

**Version 4.2.0.11** · [Setup and samples](Demo-and-User-Guide.md) · [Release notes](../RELEASE_NOTES.md)

For a camera preview, start with [RGB](#rgb-preview) or [four fisheye cameras](#four-fisheye-cameras). For scene features such as mapping and recognition, use the corresponding [Foundation manager](#foundation-apis).

| Integration task | Entry point |
| --- | --- |
| Configure sensors, subscribe to frames and read motion data | [`Singray.G2.SingrayG2Manager`](../Assets/XRFoundation/Core/SingrayG2/Runtime/SingrayG2Manager.cs) and [public types](../Assets/XRFoundation/Core/SingrayG2/Runtime/SingrayG2Types.cs) |
| Work with geometry | [Point clouds and RGBD](#point-clouds-and-rgbd) |
| Control display and device settings | [System settings](#system-settings) and [device events](#device-events-and-brightness) |
| Handle device keys and hand interaction | [G2 input and diagnostics](#g2-input-and-diagnostics) and [key mappings](Keys-and-Buttons.md) |
| Integrate directly with Android libraries | [Native interop](#native-interop) and [compatibility](#compatibility) |

`Singray.Foundation.VersionInfo.version` identifies the SDK release. Firmware and native library versions are independent.

## Manager lifecycle

Access `SingrayG2Manager.Instance` on the Unity main thread. It finds a manager in the scene or creates one. By default a manager on a root GameObject persists across scene loads. On G2, keep the project's XR initialization in place and wait for `IsSdkReady` before requesting hardware.

| Member | Use |
| --- | --- |
| `ProductName`, `ProductCode` | String constants `"Singray G2"` and `"SINGRAY_G2"` |
| `ConfiguredRuntimeMode`, `ActiveRuntimeMode` | Read the requested mode and the resolved backend |
| `IsSimulation`, `IsSdkReady` | Check the data source and its readiness. Simulation is immediately ready. |
| `void SetRuntimeMode(SingrayG2RuntimeMode mode)` | Change the backend. Stop owned features first. Wait for readiness and start the features again after the change. |
| `DiagnosticsEnabled`, `void SetDiagnosticsEnabled(bool enabled)` | Read the manager setting or change it together with the shared diagnostics flag |

`SingrayG2RuntimeMode.Auto` selects [`NativeDevice`](../Assets/XRFoundation/Core/SingrayG2/Runtime/SingrayG2NativeBackend.cs) in an Android player and [`Simulation`](../Assets/XRFoundation/Core/SingrayG2/Runtime/SingrayG2SimulationBackend.cs) elsewhere. Select `Simulation` explicitly for synthetic data. Selecting `NativeDevice` in the Editor leaves the native backend unready.

## Camera streams

Give each stream one owner per manager. Share its frames with other components. A subscriber can receive frames from other active streams, so always check the stream identifier.

| Method or event | Contract |
| --- | --- |
| `void ConfigureRgb(SingrayG2RgbSettings settings)` | Set RGB capture parameters before starting the stream |
| `void ConfigureTof(SingrayG2TofSettings settings)` | Set ToF parameters before starting depth, infrared or point cloud capture |
| `void StartSensor(SingrayG2SensorStream stream)` | Request capture after subscribing to the frame event |
| `bool IsSensorRunning(SingrayG2SensorStream stream)` | Read capture state. Use a new frame to confirm image delivery. |
| `event Action<SingrayG2SensorStream, SingrayG2CameraFrame> CameraFrameArrived` | Receive a stream identifier and a borrowed frame |
| `void StopSensor(SingrayG2SensorStream stream)` | Release the requested stream. Native RGB and ToF shutdown can finish asynchronously. |

Both configuration methods retain the settings object and throw `ArgumentNullException` for `null`. To change capture settings, stop the affected streams, configure them and start again. Release preview references when stopping. Wait for fresh frames with the expected dimensions before using the new image.

| `SingrayG2SensorStream` | Foundation stream | Usage |
| --- | --- | --- |
| `Rgb` | `ARCameraStream` | Color preview |
| `TofDepth` | `TofDepthCameraStream` | Depth preview |
| `TofInfrared` | `TofIRCameraStream` | Infrared preview |
| `Fisheye0`, `Fisheye1` | `LeftStereoCameraStream`, `RightStereoCameraStream` | Left and right tracking cameras |
| `Fisheye2`, `Fisheye3` | `Fisheye2`, `Fisheye3` | Additional tracking cameras |
| `ComputeCamera` | `WebCameraStream` | Web camera where available |

### Capture settings

| Class | Field | Default | Options |
| --- | --- | --- | --- |
| `SingrayG2RgbSettings` | `resolution` | `R1280x720` | Viewer offers `R640x480`, `R1280x720`, `R1920x1080` and `R3840x2160`. `SingrayG2RgbResolution` also retains `R320x240` and `R2560x1920` for compatibility. |
| `SingrayG2RgbSettings` | `framesPerSecond` | `30` | The adapter clamps this value to 1–60. Simulation uses it for scheduling. The native RGB reader leaves the hardware frame rate under device control. |
| `SingrayG2TofSettings` | `resolution` | `Qvga` | `SingrayG2TofResolution` offers `Hqvga`, `Qvga` and `Vga` |
| `SingrayG2TofSettings` | `frameRate` | `Fps30` | `SingrayG2TofFrameRate` offers `Fps5`, `Fps10`, `Fps15`, `Fps20`, `Fps25` and `Fps30` |
| `SingrayG2TofSettings` | `enableInfraredGamma` | `false` | Enable gamma adjustment for the infrared image |

The [Viewer sample](Demo-and-User-Guide.md#camera-viewer) uses a default of 1920 × 1080. Stop MR preview before changing RGB resolution because both use the color camera. Depth and infrared can run together. Stop each reader separately and release both before changing the shared ToF mode.

### RGB preview

Save this component as `G2RgbPreview.cs` and assign a UI `RawImage` to **Preview**. The component waits for SDK readiness, subscribes once and releases its stream when disabled. Re-enable it to retry after the example's ten-second readiness timeout.

```csharp
using Singray.G2;
using UnityEngine;
using UnityEngine.UI;

public sealed class G2RgbPreview : MonoBehaviour
{
    [SerializeField] private RawImage preview = null;
    private SingrayG2Manager sdk;
    private float deadline;
    private bool requested;

    private void OnEnable()
    {
        sdk = SingrayG2Manager.Instance;
        deadline = Time.realtimeSinceStartup + 10f;
    }

    private void Update()
    {
        if (requested) return;
        if (preview == null || sdk == null || Time.realtimeSinceStartup >= deadline)
        {
            Debug.LogWarning("Check the preview target and SDK readiness.");
            enabled = false;
            return;
        }
        if (!sdk.IsSdkReady) return;

        sdk.ConfigureRgb(new SingrayG2RgbSettings
        {
            resolution = SingrayG2RgbResolution.R1280x720,
            framesPerSecond = 30
        });
        sdk.CameraFrameArrived += OnFrame;
        requested = true;
        sdk.StartSensor(SingrayG2SensorStream.Rgb);
    }

    private void OnFrame(SingrayG2SensorStream stream, SingrayG2CameraFrame frame)
    {
        if (stream == SingrayG2SensorStream.Rgb && preview != null)
            preview.texture = frame.Texture;
    }

    private void OnDisable()
    {
        if (requested && sdk != null)
        {
            sdk.CameraFrameArrived -= OnFrame;
            sdk.StopSensor(SingrayG2SensorStream.Rgb);
        }
        requested = false;
        if (preview != null) preview.texture = null;
    }
}
```

### Four fisheye cameras

`Fisheye0` and `Fisheye1` alias `LeftTrackingCamera` and `RightTrackingCamera`. The four enum values are 3, 4, 6 and 7. Casting a physical camera index to the enum selects the wrong stream, and `Enum.GetValues` includes the aliases twice. Use an explicit list.

Save this component as `G2FisheyePreview.cs`. Assign four `RawImage` targets to **Views** in physical camera order, starting with camera 0.

```csharp
using Singray.G2;
using UnityEngine;
using UnityEngine.UI;

public sealed class G2FisheyePreview : MonoBehaviour
{
    private static readonly SingrayG2SensorStream[] Channels =
    {
        SingrayG2SensorStream.Fisheye0, SingrayG2SensorStream.Fisheye1,
        SingrayG2SensorStream.Fisheye2, SingrayG2SensorStream.Fisheye3
    };

    [SerializeField] private RawImage[] views = new RawImage[4];
    private SingrayG2Manager sdk;
    private bool requested;

    private void OnEnable()
    {
        sdk = SingrayG2Manager.Instance;
    }

    private void Update()
    {
        if (requested || sdk == null || !sdk.IsSdkReady) return;
        if (views == null || views.Length != Channels.Length ||
            System.Array.Exists(views, view => view == null))
        {
            Debug.LogWarning("Assign four fisheye preview targets.");
            enabled = false;
            return;
        }

        sdk.CameraFrameArrived += OnFrame;
        requested = true;
        foreach (var channel in Channels) sdk.StartSensor(channel);
    }

    private void OnFrame(SingrayG2SensorStream stream, SingrayG2CameraFrame frame)
    {
        int index = System.Array.IndexOf(Channels, stream);
        if (index >= 0 && views != null && index < views.Length && views[index] != null)
            views[index].texture = frame.Texture;
    }

    private void OnDisable()
    {
        if (!requested) return;
        if (sdk != null)
        {
            sdk.CameraFrameArrived -= OnFrame;
            foreach (var channel in Channels) sdk.StopSensor(channel);
        }
        requested = false;
        if (views == null) return;
        foreach (var view in views)
            if (view != null) view.texture = null;
    }
}
```

To pause camera 2, call `sdk.StopSensor(SingrayG2SensorStream.Fisheye2)` outside the callback and clear its preview. Call `StartSensor` for the same channel to resume it. The shared hardware stream stays active until its last reader releases it. Repeated starts on the same manager do not create additional owners.

On G2, cameras 2 and 3 require corresponding calibration entries. A native reader closes if its channel is unavailable or its first frame times out after ten seconds. Check the stream identifier and timestamp of incoming frames for each camera.

### Frame data and ownership

`SingrayG2CameraFrame` is a read-only struct. The SDK can update or release its texture. Copy the pixels if you need a snapshot. Never destroy a texture supplied by the SDK.

| Property | Type | Meaning |
| --- | --- | --- |
| `Width`, `Height` | `int` | Reported image dimensions in pixels |
| `Texture` | `UnityEngine.Texture` | Preview surface. In simulation the texture may be smaller than the reported image. Use its own width and height for pixel operations. |
| `Timestamp` | `double` | Backend frame time |
| `Position`, `Rotation` | `Vector3`, `Quaternion` | Camera pose when available |
| `ExtrinsicPosition`, `ExtrinsicRotation` | `Vector3`, `Quaternion` | Calibration translation and rotation when available |
| `Intrinsics` | `Vector4` | Focal lengths and principal point in the order `fx, fy, cx, cy` |
| `Distortion`, `DistortionK3` | `Vector4`, `float` | Distortion coefficients `k1, k2, p1, p2` and `k3` |

For 3840 × 2160 RGB, the SDK derives projection intrinsics from the available 16:9 calibration. It scales focal lengths and principal point by two from 1920 × 1080, or by three from 1280 × 720. Distortion and extrinsic parameters keep their original values. Use the source calibration when you need the original factory values.

Camera callbacks are forwarded directly. Keep handlers short. Calibration fields vary by stream, and the manager preserves backend time and coordinate conventions. Check those conventions before combining streams.

## Point clouds and RGBD

Use one ToF mode at a time. Stop point cloud capture before starting RGBD, Plane Detection or SpatialMesh. Poll from `Update` after starting the selected feature and use output only when the query returns `true`.

| Method | Behavior |
| --- | --- |
| `void StartTofPointCloud()` | Start cloud capture using the configured ToF resolution and frame rate |
| `bool TryGetTofPointCloud(out Vector3[] points)` | Read the current point buffer. Copy the array before retaining it or using it on another thread. |
| `void StopTofPointCloud()` | Stop cloud capture. In simulation also stop the `TofDepth` stream if you own it. |
| `void StartRgbd()` | Start color and depth processing for pixel queries |
| `bool TryGetRgbPixelWorldPosition(Vector2 pixel, out Vector3 worldPosition)` | Look up a world position for a pixel in the RGB image |
| `void StopRgbd()` | End pixel queries and release RGBD resources |

Map the displayed point back through the preview's crop and orientation. Pass image pixel coordinates, with any normalized UV coordinates converted using the actual image size. Discard a failed lookup even if the output vector is zero. Simulation uses a fixed illustrative depth of 1.5 m.

## IMU

Call `int StartImu()` once, poll `bool TryGetImuSample(out SingrayG2ImuSample sample)` and call `int StopImu()` when finished. On the native backend, startup returns `-2` while the SDK is unready. Native start and stop return `-1` outside an Android player. A return of `0` from the Android wrappers means the native command returned. Wait for a successful sample read before using the data.

`SingrayG2ImuSample` contains `Timestamp` (`double`) and three `Vector3` values, `Acceleration`, `AngularVelocity` and `MagneticField`. The manager forwards the backend units unchanged.

## Device events and brightness

Subscribe before calling `void StartDeviceEvents()`. Call `void StopDeviceEvents()` and detach the handlers when the owner shuts down.

| Member | Behavior |
| --- | --- |
| `event Action<SingrayG2DeviceEvent> DeviceEventArrived` | The manager delivers queued device events in Unity `Update`. |
| `event Action<int, double> AmbientLightChanged` | For type 6 the manager then sends the raw state and host timestamp. The state has no lux conversion. |
| `void SetDisplayBrightness(int level)` | The product manager clamps the level to 1–9. Simulation stores the level locally. |

`SingrayG2DeviceEvent` exposes `HostTimestamp` (`double`), `DeviceTimestampMicroseconds` (`long`), `Type` and `State` (`int`), and `IsAmbientLight` (`bool`, true for type 6). Keep the two timestamp sources separate.

## Foundation APIs

Use `Singray.Foundation` for the managers below. Start with the configured prefab or a working sample so that Unity can resolve its serialized references. Call the managers on the Unity main thread. Remove listeners when the owner stops or leaves the scene.

### Camera manager and events

`XvCameraManager` exposes `void StartCapture(XvCameraStreamType cameraType)`, `void StopCapture(XvCameraStreamType cameraType)` and `bool IsOn(XvCameraStreamType cameraType)`. Configure `XvARCameraParameter`, `XvWebCameraParameter` and `XvTofCameraParameter` before starting.

Subscribe to the static `UnityEvent<cameraData>` for each stream with `AddListener`. Pass the same handler to `RemoveListener`.

| `XvCameraStreamType` | Event on `XvCameraManager` |
| --- | --- |
| `ARCameraStream` | `onARCameraStreamFrameArrived` |
| `TofDepthCameraStream` | `onTofDepthCameraStreamFrameArrived` |
| `TofIRCameraStream` | `onTofIRCameraStreamFrameArrived` |
| `LeftStereoCameraStream`, `RightStereoCameraStream` | `onLeftStereoStreamFrameArrived`, `onRightStereoStreamFrameArrived` |
| `Fisheye2`, `Fisheye3` | `onFisheye2FrameArrived`, `onFisheye3FrameArrived` |
| `WebCameraStream` | `onWebCameraStreamFrameArrived` |

**Ownership.** For RGB, depth, IR and fisheye streams, each camera manager counts once per stream. Coordinate callers sharing a manager. A stop releases that manager's interest. Other SDK consumers can keep the stream running. Manage the compute camera (`WebCameraStream`) separately. Direct native calls bypass this coordination.

**Frame delivery.** `IsOn` can become true while startup is pending. Wait for a frame and check `cameraData.tex`, `texWidth`, `texHeight` and `parameter.timeStamp`. The SDK reuses frame objects and textures and can destroy textures on stop or resize. Clear UI references on stop. Copy any content you need to keep.

**RGB changes.** Release all RGB consumers before changing resolution, including any MR preview or recording. Native stop runs asynchronously. The next start waits for the pending stop. If that stop fails, stop and retry. On G2, the reader checks for stable dimensions and fresh timestamps. It requires the requested size for 640 × 480, 1280 × 720, 1920 × 1080 and 3840 × 2160. Legacy 320 × 240 and 2560 × 1920 requests allow a firmware-selected size. `Width`, `Height` and `Fps` describe configuration. The RGB reader does not set a hardware frame rate from `fps`.

**Calibration.** `CameraParameter` includes `position`, `rotation`, raw `rgb_position` and `rgb_rotation`, extrinsics `rgb_extrinsic_pos` and `rgb_extrinsic_rot`, calibration dimensions, `focal`, `fx`, `fy`, `cx`, `cy`, `k1`, `k2`, `p1`, `p2` and `k3`. Check availability per frame. G2 estimates 4K intrinsics from a valid 1080p record or, failing that, 720p. It assumes the same field of view, scales the focal lengths in pixels and principal point, and preserves distortion. If neither record is valid, 4K calibration remains unavailable.

**Direct fisheye access.** `CameraDemo` uses the four automatically updated manager channels. For manual control, construct `XvStereoCamera` with an `XvStereoCameraParameter` and frame callback. Set `cameraIndex` before `StartCapture()`, call `Update()` on the main thread and call `StopCapture()` on disable. `StereoCameraIndex` maps `LeftEye = 0`, `RightEye = 1`, `Camera2 = 2` and `Camera3 = 3`. Indices 2 and 3 require corresponding calibration records. The first reader starts the shared stream and the last stops it. Stopping releases that reader's pinned buffer and texture.

### ToF and RGBD managers

Depth and IR can run together with compatible settings. Stop other ToF users before changing to cloud, plane or mesh acquisition. A profile change can release existing readers. On Android, point cloud and RGBD startup wait up to ten seconds for SDK readiness, pending transitions and plane or mesh release. Stop cancels pending startup. The Foundation paths require a device.

| `XvCameraManager` method | Behavior |
| --- | --- |
| `void StartTofPointCloud()` | Can stop depth capture. Uses the configured ToF resolution and frame rate with `CloudOnLeftHandSlam` and `M2MIX_DF`. |
| `bool GetPointCloudData(out Vector3[] data)` | Use the borrowed array only on success. Copy it before retaining it. |
| `void StopTofPointCloud()` | Stops cloud acquisition and releases its buffers. |
| `void SetTofExposure(int exposureTimeMs)` | Sends a device-specific HID value in the range 0 through 255. |
| `void SetTofExposure(int libmode, int resulution, int fps, float exposureTimeMs)` | Reconfigures ToF and requests exposure. Preserve the parameter spelling and use the supplier's mode, resolution and rate codes. |

| `XvRgbdManager` method | Behavior |
| --- | --- |
| `void StartRgbPose()` | Acquires RGB and depth for the shared pixel-pose session. |
| `bool GetRgbPixel3DPose(Vector2 rgbPoint, ref Vector3 spacePoint)` | Leaves `spacePoint` unchanged on failure. |
| `bool GetRgbPixelPoseList(Vector2[] rgbPoint, ref API.pointer_3dpose[] spacePose)` | Supply a nonempty input and an output at least as long. Check each result's `isValid`. The unused output tail stays untouched. |
| `void StopRgbPose()` | Also called on disable. The final RGBD owner releases its camera shares. Native pixel-pose teardown waits for the final ToF reader because it also stops ToF. |

Queries require a ready ToF stream and a real RGB texture with a positive, finite, increasing timestamp. Supply finite image pixels inside the actual texture bounds. The manager rejects duplicate or backward frames and negates native Y for valid results. Apply your own freshness limit.

The `RgbdDemo` sample accounts for preview orientation and actual image size, limits frame age to two seconds and hides invalid world points.

### Spatial mapping

Use one active `XvSpatialMapManager` with a ready Android SDK. Save and load share an operation across managers. Finish the current operation before resetting, saving or loading again.

| Member | Behavior |
| --- | --- |
| `void StartSlamMap()` | Resets SLAM to a new origin. Save separately to create a file. Feature points have a separate switch. |
| `string SaveSlamMap()` | Returns null when busy, unavailable or rejected. An accepted request returns the intended output path. Wait for completion and verify the file. |
| `void LoadSlamMap(string mapPath)` | Requires an existing nonempty file. Waits for reset and a fresh pose before native submission. A rejected request produces no completion event. |
| `bool ShowFeaturePoint`, `void SwitchFeaturePointState()` | Read or toggle feature-point acquisition. |
| `List<Vector3> GetFeaturePoint()` | Returns null when disabled, unavailable or given an invalid native pointer or count. Positions have Y inverted. The SDK owns the native buffers. |
| `long ConvertDateTimeTotTmeStamp(System.DateTime time)`, `long GetNowStamp()` | Existing timestamp helpers. |

The static events are `onMapSaveCompleteEvent` (`UnityEvent<int, int>`), `onMapLoadCompleteEvent` (`UnityEvent<int>`) and `onMapMatchingEvent` (`UnityEvent<float>`). They expose raw native status or quality values. Matching updates coalesce to the latest value. Keep a manager active for prompt main-thread delivery.

Disabling stops feature-point acquisition and can cancel a load before submission. Submitted operations and the shared callback queue survive disable. A timeout warning leaves the operation pending. Wait for completion before retrying. Pose updates can pause during SLAM reset.

### Spatial meshes and planes

Call `XvSpatialMeshManager.StartMeshDetection()` and check `IsDetecting`. The first owner waits up to ten seconds for SDK and sensor availability, then allows up to ten seconds for registration. Registration runs on a worker while pose reads pause. A negative `meshSurfaceId` indicates rejection. `StopMeshDetection()` or disable releases that owner, including pending startup. The last owner queues native cleanup.

The static `meshChanged` event delivers `NowXslamSurface` on the native callback thread. Its vertex, normal and triangle lists are managed copies. Leave native pointers untouched and dispatch Unity work to the main thread. `XvSpatialMeshVisualizer` coalesces work there, applies the Unity Y convention and triangle winding, and owns the generated meshes. Use `MeshDic`, `autoDetection`, `AutoDetection`, `EnableCollider`, `EnableRender`, `SetCollider(bool enable)` and `SetVisualizer(bool enable)` to inspect or control it.

The Plane Detection sample uses `Singray.Foundation.SampleScenes.PlaneReconstructionDemo`. Its `ToggleScan()`, `ToggleFill()`, `ToggleVisibility()` and `ShutdownSample()` control the sample. ToF reconstruction bindings are private to the sample. Release the scan before opening another ToF consumer.

### AprilTag and QR recognition

Configure `XvTagRecognizerManager.XvCameraManager`, `TagGroupName`, `Size` (positive, finite meters) and `Confidence`. Read `RecognizerMode` for the selected mode. Use `StartTagDetector(RecognizerMode recognizerMode)`, `StopTagDetector()` or `SetDetectStatus(bool isDetect)` to start, stop or suspend and resume detection. The default families are `36h11` for AprilTag and `qr-code` for QR.

| `RecognizerMode` | Manager behavior on G2 |
| --- | --- |
| `None = 0` | Stops detection. |
| `RGB_QRCode = 1` | Waits for RGB and uses a native callback. |
| `RGB_Apriltag = 2` | Waits for two successive RGB frames with matching dimensions and increasing timestamps, then polls once per new frame at most 20 times per second. |
| `FishEye_Apriltag = 3` | Shares fisheye input and runs detection on a worker. |

`OnDetectedAprilTagEvent` is a `UnityEvent<TagDetection[]>`. While detection runs, the main thread can deliver the latest result each render frame for up to two seconds. Repeated events can describe the same observation. Empty or expired results and stopping an active session produce null. Use the sample’s Found and Lost handlers to control target visibility.

`TagDetection` contains `int id`, `Vector3 translation`, `Vector3 rotation`, `Vector4 quaternion`, `float confidence` and `byte[] qrcode`. The converter copies QR bytes, bounds native results to 64 entries and rejects missing arrays and nonfinite observations. For text QR data, decode UTF-8 up to the first zero byte.

Managers can share a matching session. Changing size or family restarts a single-owner session. Stop other owners before changing a shared configuration. Final-owner stop initiates native cleanup. If the fisheye worker is still in a native call, a new detector must wait. The QR callback carries no session token, so a callback first delivered after a same-mode restart may be indistinguishable from a new result.

**Direct access.** The static `XvAprilTag` methods bypass manager ownership. Keep native pointers within the callback and leave their lifetime to the SDK. `CameraType` retains `Rgb = 0` and `FishEye = 1`. The sample uses the Resources keys `XvTagRecognizerManager` and `XvTagRecognizerBehavior`.

| Member | Return type |
| --- | --- |
| `StartFishEyeDetector(string tagFamily, double size)` | `TagDetection[]` |
| `StopFishEyeDetector()` | `void` |
| `StartRgbDetector(string tagFamily, double size, TagArrayCallback tagArrayCallback)` | `void` |
| `GetRgbDetectTags()` | `TagDetection[]` |
| `StopRgbDetector()` | `void` |
| `TagArrayCallback(IntPtr tagData, int count)` | `void` delegate |

### Static gestures

Query `XvStaticGestureManager` from the frame update loop. Queries can run before `Start` and share one snapshot per render frame. Keep the hand tracker and MRTK provider configuration from a working sample.

| Method | Result |
| --- | --- |
| `StaticGestureStatus GetCurrentStaticGesture(HandType handType)` | Native tracking state. Invalid or untracked input gives `UNKONOW`. |
| `bool GetKeyDown(StaticGestureStatus gestureStatus, HandType handType)` | True on the first pressed frame. |
| `bool GetKey(StaticGestureStatus buttonKey, HandType handType)` | True from the first pressed frame until release. |
| `bool GetKeyUp(StaticGestureStatus buttonKey, HandType handType)` | One-frame pulse on release or tracking loss. |

`HandType` values are `None = 0`, `Left = 1` and `Right = 2`. `StaticGestureStatus` keeps the spelling `UNKONOW = -1` and values from `GRAB = 0` to `Pinch = 9`. Numeric keyboard simulation contributes to key queries only. Pause and disable clear local state. The shared native hand tracker continues independently.

Direct helper users call `GestureState.Update()` or `GestureKeyState.LateUpdate()` each frame. The constructors are `GestureState(StaticGestureStatus buttonKey, int handIndex)` and `GestureKeyState(int hanIndex)`. Both expose `GetKeyDown`, `GetKeyUp`, `GetKey` and `GetDoubleClick`. The latter class takes a gesture argument for each query and exposes `buttonKeyDic`.

### MR preview, recording and RTSP

Use the configured `Resources/XvMRVideoCaptureManager` and `Resources/XvMediaRecorderManager` prefabs or supply equivalent references. Both managers expose `StartCapture()` and `StopCapture(bool closeCamera = false)`. Preview, recorder and RTSP have separate ownership of the shared compositor. Repeated public starts count as one public owner.

**Preview.** `XvMRVideoCaptureManager` exposes `CameraManager`, `BgCamera`, `CaptureType`, `CameraRenderTexture`, `IsOn` and `HasFrame`. Choose `OnlyCamera`, `OnlyUnityScene` or `MR`. RGB and MR wait for a real texture, valid calibration and a positive, finite, increasing timestamp. The compositor calculates offsets from the original background position each frame. Unity-only readiness follows the render loop.

**Cleanup.** When the last compositor consumer stops, `StopCapture(false)` keeps RGB open through the camera manager. Later call `CameraManager.StopCapture(XvCameraStreamType.ARCameraStream)` to release that ownership. Use `StopCapture(true)` to release the current consumer's camera share immediately. Other owners can keep capture active. Output dimensions follow the camera configuration at allocation. Treat the render texture as borrowed and refresh the reference after restart. Disable clears the RGB subscription and borrowed frame. The output can be destroyed after its final holder releases it.

| `XvMediaRecorderManager` method | Behavior |
| --- | --- |
| `bool IsCameraFrameReady()` | Checks capture readiness. |
| `void StartRecording()` | Waits up to ten seconds for readiness if needed. |
| `bool IsVideoRecording()` | Includes a pending start. |
| `void StopRecording(UnityAction<string> callback)` | Wait for the output path before disposing dependencies. Cancelling a pending start returns null through the callback. |
| `void SaveScreenshot(UnityAction<string> callback)` | Waits for a fresh frame. The callback receives the path or null on rejection, timeout, cancellation or save failure. |
| `bool IsTakingScreenshots()` | Indicates a pending screenshot. |

Configure `XvMRVideoCaptureManager` on the recorder and inspect `Width` and `Height` for the output size. Disable cleans up pending work and the JPG writer. The optional `MRVideoCaptureDemo` excludes the UI layer during capture. A standalone compositor uses its configured camera mask.

**RTSP.** Configure `XvRTSPStreamerManager` using the sample, including its `XvMRVideoCaptureManager` reference and `autoStreaming` setting. `StartRtspStreaming()` requests video only. One source can own the stream. A second start on that source while active or pending is ignored. Confirm playback at the receiver. The property `IsStreeaming` includes startup and ownership retained after a failed stop. `StopRtspStreaming()` cancels startup or stops streaming and releases capture and output on success. If native cleanup throws, retry stop before restarting.

## System settings

Call `Singray.Foundation.XvSystemSettingManager` methods on the Unity main thread.

| Member | Contract |
| --- | --- |
| `void SetBrightnessLevel(int level)`, `int GetBrightnessLevel()` | Clamps to 0 through 9 and caches the request, initially 6. Hardware brightness readback is unavailable. The product manager's `SetDisplayBrightness` uses 1 through 9. |
| `int GetVolumeCurrent()`, `int GetVolumeMax()`, `int AdjustVolume(int direction)` | Read the current or maximum level. A positive or negative direction requests one step and returns the resulting level. Zero reads the current level. |
| `bool SetElectrochromicLevel(int value)` | Clamps to 0 through 7. Native acceptance updates the cache. A rejected request leaves it unchanged. |
| `int AdjustElectrochromicLevel(int delta)`, `int GetElectrochromicLevel()` | Adjust or read the cache, initially 1. Initialization alone does not set the physical tint. |
| `bool HasAppliedElectrochromicLevel` | Indicates an accepted request. Verify the optical effect on the device. |
| `void SetIPD(float ipd)`, `float GetIPD()` | Request IPD in millimeters. Read the current Unity stereo baseline in millimeters, or zero when unavailable. |
| `void XSlamStartEventStream(XvSystemSetting.device_stream_callback cb)`, `void XSlamStopEventStream()` | The legacy callback can run on a native thread. Dispatch UI work to the main thread or use the product manager's queued events. |

### IPD application and persistence

Pass millimeters to the manager, for example `settings.SetIPD(66f)`. It clamps finite requests to 55 through 75 mm and waits up to 30 seconds for the device and stereo calibration. Keep the component active. Pause or disable cancels pending work. A newer request supersedes an earlier one.

On Android the manager converts millimeters to integer micrometers. For 66 mm the configuration call is `API.xslam_set_glass_ipd2(66000, false)`. The manager also requests native calibration, updates the Unity eye separation and resets the eye cache. It checks the in-process `gGlassIpd2` value with `API.xslam_get_glass_ipd2()` after one second and retries one mismatch.

The manager checks the shared configuration independently. If it cannot verify a matching value after a write, it attempts to save an **App only** preference. At startup a valid shared value takes priority when shared access is available or there is no valid local value. Otherwise the app uses a valid local preference, then the native value. A native default of 65000 alone leaves the calibrated baseline unchanged.

Use `GetIPD()` to inspect the Unity baseline. The native getter reports configuration in micrometers. Neither value alone confirms storage across restarts or the optical result.

## Native interop

The XR stack owns initialization and shutdown. Keep it running while managers are active. Use the [global API bindings](../Assets/XRFoundation/Core/Sdk/Xslam/Scripts/API.cs) for exact attributes, entry points, buffer sizes and layouts. Keep callback delegates alive for the full registration. Pass correctly sized arrays and pointers. Check the [ARM64 compatibility notes](#arm64-compatibility) before calling a native export directly.

### Managed signatures and native results

The following signatures belong to the public C# `API` class. Several compatibility methods call a native `void` function and then return a fixed value. Confirm delivery through sensor data and frame timestamps.

| C# signature on `API` | Meaning |
| --- | --- |
| `bool xslam_ready()` | Native SDK readiness. Check each stream separately. |
| `bool xslam_get_6dof(ref Vector3 position, ref Vector3 orientation, ref long timestamp)` | Pose using Euler orientation. `API.Quaternion` is a separate interop type from `UnityEngine.Quaternion`. |
| `bool xslam_get_imu_array(Vector3[] imu, ref double timestamp)` | Allocate three `Vector3` entries. |
| `int xslam_start_imu()`, `int xslam_stop_imu()` | Return 0 after the native call returns. |
| `bool xslam_start_rgb_stream()`, `bool xslam_stop_rgb_stream()` | Return true after the native call returns. |
| `bool xslam_start_stereo_stream()`, `bool xslam_stop_stereo_stream()` | Return true after the native call returns. |
| `bool xslam_start_tof_stream()`, `bool xslam_stop_tof_stream()` | Return true after the native call returns. |
| `bool xslam_start_sony_tof_stream(int libmode, int resulution, int fps)`, `bool xslam_tof_set_exposure(int aecMode, int exposureGain, float exposureTimeMs)` | Return true after the native call returns. |
| `void xslam_start_tofir_stream(int libmode, int resulution, int fps)` | Requests IR with the selected profile. |
| `bool xslam_tof_set_steam_mode(int cmd)` | Returns true only for native result 1. Preserve the spelling `steam`. |

### Calibration reads

Use [`CalibrationDemo.ReadAndSave()`](../Assets/XRFoundation/SampleScenes/Calibration/Scripts/CalibrationDemo.cs) for a [JSON export](Demo-and-User-Guide.md#calibration). To read the same data in your own component, wait for device readiness and a valid frame from each required RGB or ToF stream. Initialize the nested arrays before calling the native bindings and check the return value before consuming the output.

| Data | Entry point | Output |
| --- | --- | --- |
| RGB | `API.readRGBCalibration(ref calib)` | `API.rgb_calibration` holds `intrinsic1080`, `intrinsic720`, `intrinsic480` and the shared `extrinsic`. |
| ToF | `API.readToFCalibration(ref calib)` | `API.pdm_calibration` holds `intrinsic` and `extrinsic`. |
| Fisheye | [`XvXR.Foundation.XvFisheyeCalibration`](../Assets/XRFoundation/Core/Sdk/Xslam/Scripts/XvFisheyeCalibration.cs)`.TryReadSeucm(out SeucmCamera[] cameras, out int cameraCount, out string error)` | Read the physical camera count separately from the number of model records. Group by `cameraIndex` and distinguish records by `modelIndex`. |
| Stereo display | `API.readStereoDisplayCalibration(ref API.stereo_pdm_calibration calib)` | Read display calibration. To change the eye separation, use [`SetIPD`](#ipd-application-and-persistence). |

Allocate 11 doubles for each RGB or ToF `pdm.K` array. Each extrinsic transform has nine rotation elements and three translation elements. For 4K projection, use the [scaled RGB intrinsics](#frame-data-and-ownership).

On ARM64, `liblauncher-calibration.so` supplies fisheye SEUCM records. Each record includes width, height, eight intrinsic values (`fx, fy, cx, cy, eu, ev, alpha, beta`), a 3 × 3 rotation matrix and a three-element translation vector. When this read fails, the Calibration sample tries the legacy Unified and PDM models for the stereo pair.

For separate text dumps, [`XvSensorCalibrationDump`](../Assets/XRFoundation/SampleScenes/Viewer/Scripts/XvSensorCalibrationDump.cs) exposes `DumpRGBCalibration()`, `DumpTofCalibration()` and `DumpStereoCalibration()`.

## Compatibility

### Binding and namespace migration

Replace `XvNativeAPI.Method(...)` with `API.Method(...)`. Keep `libxv-wrapper.so` and the required AARs. The bindings use `DllImport("xv-wrapper")` and preserve the original array attributes `[In, Out]`. Verify buffer lengths, status codes and device support against the supplier contract. Similarly named `xslam_*` functions have separate contracts.

| Return type | Migrated declarations |
| --- | --- |
| `bool` | `initXvDevice()` |
| `bool` | `xv_test_get_6dof(double[] poseData, ref long timestamp, double prediction)` |
| `void` | `rgb_set_exposure(int aecMode, int exposureGain, float exposureTimeMs)` maps to `xv_rgb_set_exposure` |
| `void` | `startRgbStream()`, `stopRgbStream()`, `startTofStream()`, `stopTofStream()`, `startTofIRStream()` |
| `bool` | `setPmdTofIRFunction()`, `xvReadStereoFisheyesCalibration()` |
| `int` | `xv_start_skeleton_ex_with_cb()` |
| `bool` | `xv_get_prob(double[] poseData)`, `xv_get_tofir_image(IntPtr data, int width, int height)` |

`XvGazeButton` moved from `Xvisio.Input.UI` to `Singray.UI.Input`. Update the namespace import. The Unity asset GUID remains unchanged for serialized references.

### ARM64 compatibility

The bundled G2 ARM64 library lacks exports for `xv_get_sony_tof_image`, `xslam_stop_skeleton_with_cb` and `xv_rgb_device_get_rgba`. These declarations remain for source compatibility. Avoid calling them with the bundled libraries.

### Removed in 4.2.0.4

| Legacy feature | Removed interfaces |
| --- | --- |
| Plane detection | `XvPlaneManager`, `API.plane`, `xslam_start_detect_plane_from_tof`, `xslam_start_detect_plane_from_tof_nosurface`, `xslam_get_plane_from_tof`, `xslam_stop_detect_plane_from_tof`. The current Plane Detection sample uses separate ToF reconstruction bindings. |
| Eye tracking | `XvEyeTrackingManager`, `start_et_gaze_callback` |
| Speech | `XvSpeechVoiceManager`, `xv_recognize_from_local`, `xv_audio_recognize_switch_source` |

### Android library upgrades

Upgrade `xvsdk-release.aar`, `xvxrlib-release.aar`, the SDK scripts and the Android manifest together. The five `xv_irsphere_*` exports were removed in 4.2.0.7. Remove direct calls to them. See [Upgrade an existing project](Demo-and-User-Guide.md#upgrade-an-existing-project) for file locations.

## G2 input and diagnostics

For device key mappings, event subscriptions and MRTK physical press handling, see [Keys and MRTK Buttons](Keys-and-Buttons.md) and the [Key Input API Guide](../Assets/XRFoundation/Core/Input/README.md).

The **Left Hand Ray** settings on the active `Singray.XvXRInput` component affect the left MRTK pointer. Access them through `LeftHandRay`. Apply compensation once.

| Field | Default | Effect |
| --- | --- | --- |
| `inwardDegrees` | 6 degrees | Turns the ray inward in headset space. |
| `maxIndexAssistDegrees` | 2 degrees | Limits index-finger guidance in either direction. |
| `webOffsetRatio`, `maxOffsetMm` | 0.32, 18 mm | Moves the origin toward the thumb, subject to the distance limit. |
| `smoothingMs` | 55 ms | Controls smoothing. Zero applies changes immediately. |
| `freezeDistanceMm` | 50 mm | Freezes aim adjustments below this fingertip separation while the palm can still move. MRTK controls selection independently. |

Set `MyDebugTool.MinimumSeverity = MyDebugTool.Severity.Warning` to suppress informational messages. Other levels are `Info` (default) and `Error`. The `logEnable` and `diagnosticsEnable` switches still apply. Direct Unity and native logs have separate controls.
