using System;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using UnityEngine;
using Singray.Engine;
using static API;
using Quaternion = UnityEngine.Quaternion;

namespace Singray.Foundation
{
    public enum ExposureMode
    { 
      AutoExposure=0,
      ManualExposure=1,
    }

    [Serializable]
    public class XvARCameraParameter: XvCameraParameterSetting {
        public RgbResolution rgbResolution;
        public ExposureMode exposureMode;//0:auto exposure 1:manual exposure
        [Range(100,1550)]
        public int exposureGain=1500;//exposureGain Only valid in manual exposure mode, [100,1550]
        public float exposureTimeMs=30;//exposureTimeMs Only valid in manual exposure mode    milliseconds

        public int fps;
    }
    public  class XvARCamera : XvCameraBase
    {
        public XvARCamera(XvARCameraParameter cameraParameter, FrameArrived frameArrived) : base(cameraParameter, frameArrived)
        {
            this.cameraParameter = cameraParameter;
        }
        
        private Texture2D tex = null;
       
        // Keep the native staging allocation out of the managed heap. A stream owns
        // exactly one buffer, released on resize or stop even if native stop fails.
        private sealed class FrameBuffer : SafeHandle
        {
            internal readonly int Length;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Dedicated anonymous pages can be returned on close without
            // flushing the allocator used by the rest of the application.
            [DllImport("libc", EntryPoint = "mmap")]
            private static extern IntPtr Map(IntPtr address, UIntPtr length, int protection, int flags, int fd, IntPtr offset);
            [DllImport("libc", EntryPoint = "munmap")]
            private static extern int Unmap(IntPtr address, UIntPtr length);
            private readonly bool mapped;
#endif
            internal bool Released { get; private set; }
            internal FrameBuffer(int bytes) : base(IntPtr.Zero, true)
            {
                Length = bytes;
#if UNITY_ANDROID && !UNITY_EDITOR
                const int readWrite = 3, privateAnonymous = 0x22;
                IntPtr address = IntPtr.Zero;
                try { address = Map(IntPtr.Zero, (UIntPtr)(uint)bytes, readWrite, privateAnonymous, -1, IntPtr.Zero); }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                if (address != IntPtr.Zero && address != new IntPtr(-1))
                {
                    mapped = true;
                    SetHandle(address);
                    Debug.Log($"[RGB-LIFE] mapped scratchBytes={bytes}");
                    return;
                }
                Debug.LogWarning("[RGB-LIFE] Mapping unavailable, using native heap.");
#endif
                SetHandle(Marshal.AllocHGlobal(bytes));
            }
            public override bool IsInvalid => handle == IntPtr.Zero;
            protected override bool ReleaseHandle()
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (mapped) return Released = Unmap(handle, (UIntPtr)(uint)Length) == 0;
#endif
                Marshal.FreeHGlobal(handle);
                return Released = true;
            }
        }
        private FrameBuffer pixels;
        private double nextTagRead, lastFresh, nextReport;
        private int reads, uploaded, unavailable, stale;

        private double rgbTimestamp = 0;
        private int lastWidth = 0;
        private int lastHeight = 0;
        private int countTime = 0;
        private int pendingWidth, pendingHeight;
        private RgbResolution requestedResolution;
        private bool waitingForSize;

        private XvARCameraParameter cameraParameter;


        public bool needOpenCamera;

        private bool startIssued, firstUpload, g2Clock;
        private double sessionFloor, firstSample, startTime;
        private static Task<bool> pendingStop;
        internal static bool NativeStopPending => pendingStop != null && !pendingStop.IsCompleted;

        // Camera ownership is changed on the Unity thread. Share a single native
        // stop across readers, device cleanup and rapid Stop -> Start requests.
        internal static Task<bool> QueueNativeStop(Action stop)
        {
            if (pendingStop != null && (!pendingStop.IsCompleted ||
                (pendingStop.Status == TaskStatus.RanToCompletion && pendingStop.Result)))
                return pendingStop;

            pendingStop = TofTransitions.Run(() =>
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    stop();
                    Debug.Log($"[RGB-LIFE] native stop returned workerMs={timer.ElapsedMilliseconds}");
                    return true;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[RGB-LIFE] Native stop failed: " + e.Message);
                    return false;
                }
            });
            return pendingStop;
        }

        public override void StartCapture()
        {
            if (startIssued || needOpenCamera) return;
            requestedResolution = cameraParameter.rgbResolution;
            waitingForSize = true;
            pendingWidth = pendingHeight = 0;
            firstUpload = false;
            sessionFloor = firstSample = rgbTimestamp = 0;
            needOpenCamera = true;
#if !UNITY_EDITOR
            g2Clock = SystemInfo.deviceModel.EndsWith("SiNGRAY G2", StringComparison.OrdinalIgnoreCase);
            if (!TofTransitions.Pending && API.xslam_ready()) QueueNativeStop(API.RequestRgbStop);
#endif
        }

        private bool PrepareStream()
        {
            // Request a firmware reset for the initial open only. A completed
            // previous stop is already a reset; consume it exactly once.
            if (TofTransitions.Pending) return false;
            if (pendingStop == null)
            {
                if (API.xslam_ready()) QueueNativeStop(API.RequestRgbStop);
                return false;
            }
            if (NativeStopPending) return false;
            if (pendingStop.Status != TaskStatus.RanToCompletion || !pendingStop.Result)
            {
                needOpenCamera = false;
                Debug.LogWarning("[RGB-LIFE] Start cancelled after native stop failure. Stop and retry.");
                return false;
            }
            if (!API.xslam_ready()) return false;
            pendingStop = null;
            // The public enum retains the six original native values, including legacy modes.
            int mode = (int)requestedResolution;
            if (mode >= 0 && mode <= 5) API.xslam_set_rgb_resolution(mode);
            if (g2Clock && XvXRManager.CurrentDevice is XvXRAndroidDevice device)
                sessionFloor = device.CurrentPoseSeconds;
            startTime = Time.realtimeSinceStartupAsDouble;
            API.RequestRgbStart();
            startIssued = true;
            Debug.Log($"[RGB-LIFE] start requested={requestedResolution} floor={sessionFloor:F6}");
            return true;
        }

        public override void StopCapture()
        {
            needOpenCamera = false;
            bool stop = startIssued;
            startIssued = isOpen = false;
            int releasedBytes = pixels?.Length ?? 0;
            if (stop) QueueNativeStop(API.RequestRgbStop);
            ReleaseTexture();
            countTime = 0;
            nextTagRead = nextReport = lastFresh = 0;
            if (stop || releasedBytes != 0)
                Debug.Log($"[RGB-LIFE] stopped reads={reads} uploaded={uploaded} unavailable={unavailable} stale={stale} stagingBytes={releasedBytes} pending={NativeStopPending}");
            reads = uploaded = unavailable = stale = 0;
        }

        private void ReleaseTexture()
        {
            DestroyTexture(tex);
            tex = null;
            pixels?.Dispose();
            if (pixels != null && !pixels.Released)
                Debug.LogWarning("[RGB-LIFE] Could not release RGB staging buffer.");
            pixels = null;
            cameraData.tex = null;
            cameraData.parameter = default;
            cameraData.texWidth = cameraData.texHeight = 0;
            lastWidth = lastHeight = 0;
            ResetRgbCalibration();
        }

        private static void DestroyTexture(Texture2D texture)
        {
            if (texture == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) { UnityEngine.Object.DestroyImmediate(texture); return; }
#endif
            UnityEngine.Object.Destroy(texture);
        }

        private bool FreshTimestamp(double candidate)
        {
            if (double.IsNaN(candidate) || double.IsInfinity(candidate) || candidate < 0) return false;
            // Preserve support for legacy devices that supply no timestamps.
            if (candidate == 0) return !g2Clock && rgbTimestamp == 0 && firstSample == 0;
            if (firstUpload) return candidate > rgbTimestamp;
            if (candidate <= sessionFloor) return false;
            // Some firmware retains the previous stream's final image even when
            // its dimensions match. Without tracking, require a second distinct sample.
            if (sessionFloor > 0) return true;
            if (firstSample == 0) firstSample = candidate;
            return candidate > firstSample;
        }

        private bool WaitForDimensions(int width, int height)
        {
            // Dimensions can lag the request even after the first valid frame.
            // Legacy modes continue to accept firmware-selected sizes.
            switch (requestedResolution)
            {
                case RgbResolution.RGB_640x480: return width != 640 || height != 480;
                case RgbResolution.RGB_1280x720: return width != 1280 || height != 720;
                case RgbResolution.RGB_1920x1080: return width != 1920 || height != 1080;
                case RgbResolution.RGB_3840x2160: return width != 3840 || height != 2160;
                default: return false;
            }
        }

        private bool CanReadFrame(int width, int height)
        {
            // The native dimensions can still describe the previous stream on the first update.
            if (width <= 0 || height <= 0 || width > 3840 || height > 2160 ||
                WaitForDimensions(width, height))
            {
                pendingWidth = pendingHeight = 0;
                return false;
            }
            if (!waitingForSize && width == lastWidth && height == lastHeight)
            {
                pendingWidth = pendingHeight = 0;
                return true;
            }
            if (pendingWidth != width || pendingHeight != height)
            {
                pendingWidth = width;
                pendingHeight = height;
                return false;
            }
            if (waitingForSize)
                Debug.Log($"[RGB-LIFE] stable dimensions {width}x{height} requested={requestedResolution}");
            waitingForSize = false;
            return true;
        }

        private void EnsureTexture(int width, int height)
        {
            if (tex != null && lastWidth == width && lastHeight == height) return;
            ReleaseTexture();
            var nextPixels = new FrameBuffer(checked(width * height * 4));
            Texture2D nextTexture;
            try { nextTexture = new Texture2D(width, height, TextureFormat.RGBA32, false, false, true); }
            catch
            {
                nextPixels.Dispose();
                throw;
            }
            tex = nextTexture;
            pixels = nextPixels;
            lastWidth = cameraData.texWidth = width;
            lastHeight = cameraData.texHeight = height;
        }
        private bool ShouldRead(double now, bool tagOnly)
        {
            if (!tagOnly)
            {
                nextTagRead = 0;
                countTime ^= 1;
                return countTime != 0;
            }
            // The detector polls at 20 Hz. Never queue missed reads after a long frame.
            if (now < nextTagRead) return false;
            nextTagRead = Math.Max(now, nextTagRead + 0.05);
            if (nextTagRead <= now) nextTagRead = now + 0.05;
            return true;
        }

        private bool UploadFreshFrame(double now, bool tagOnly)
        {
            if (reads == 0) { lastFresh = now; nextReport = now + 2; }
            reads++;
            double stamp = rgbTimestamp;
            var buffer = pixels;
            var ptr = buffer.DangerousGetHandle();
            try
            {
                if (!API.xslam_get_rgb_image_RGBA(ptr, tex.width, tex.height, ref stamp))
                    unavailable++;
                else if ((tagOnly && stamp == 0) || !FreshTimestamp(stamp) ||
                         (!firstUpload && (API.xslam_get_rgb_width() != lastWidth || API.xslam_get_rgb_height() != lastHeight)))
                    stale++;
                else
                {
                    tex.LoadRawTextureData(ptr, buffer.Length);
                    tex.Apply(false, false);
                    if (!firstUpload)
                        Debug.Log($"[RGB-LIFE] first frame actual={lastWidth}x{lastHeight} stamp={stamp:F6} startMs={(now-startTime)*1000:F1} stagingBytes={buffer.Length}");
                    firstUpload = isOpen = true;
                    rgbTimestamp = stamp;
                    lastFresh = now;
                    uploaded++;
                    return true;
                }
                return false;
            }
            finally
            {
                GC.KeepAlive(buffer);
                if (now >= nextReport)
                {
                    nextReport = now + 2;
                    string stats = $"[RGB-LIFE] tagOnly={tagOnly} reads={reads} uploaded={uploaded} unavailable={unavailable} stale={stale} ageMs={(now-lastFresh)*1000:F0}";
                    if (now - lastFresh >= 1) Debug.LogWarning(stats);
                    else Debug.Log(stats);
                }
            }
        }

        public override void Update()
        {
#if UNITY_EDITOR
            return;
#endif
            if (!needOpenCamera || (!startIssued && !PrepareStream())) return;
            if (NativeStopPending || !API.xslam_ready()) return;
            double now = Time.realtimeSinceStartupAsDouble;
            bool tagOnly = XvTagRecognizerManager.IsExclusiveRgbReader;
            if (!ShouldRead(now, tagOnly)) return;
            int width = API.xslam_get_rgb_width();
            int height = API.xslam_get_rgb_height();

            if (CanReadFrame(width, height))
            {

                if (lastWidth != width || lastHeight != height)
                {
                    try
                    {
                        EnsureTexture(width, height);

                    }
                    catch (Exception e)
                    {
                        MyDebugTool.LogError(e);
                        return;
                    }
                }
                try
                {
                    if (UploadFreshFrame(now, tagOnly))
                    {
                        // Read calibration after accepting the actual frame size, not the requested mode.
                        if (!readRgbCalibrationFlag) ReadRgbCalibration();
                        cameraData.tex = tex;

                        cameraData.parameter.timeStamp = rgbTimestamp;

                        if (rgbTimestamp > 0)
                        {
                            if (API.xslam_get_pose_at(_poseData, rgbTimestamp))
                            {
                                //cameraData.parameter.rotation = new Quaternion(-(float)_poseData[0], (float)_poseData[1], -(float)_poseData[2], (float)_poseData[3])*offsetRotation;
                                //cameraData.parameter.position = new Vector3((float)_poseData[4], -(float)_poseData[5], (float)_poseData[6])+ offsetPosition;

                                cameraData.parameter.rgb_rotation = new Quaternion(-(float)_poseData[0], (float)_poseData[1], -(float)_poseData[2], (float)_poseData[3]);
                                cameraData.parameter.rgb_position = new Vector3((float)_poseData[4], -(float)_poseData[5], (float)_poseData[6]);

                                // Preserve the 4.1.1 public fields for existing clients while
                                // also exposing the new raw RGB pose fields.
                                cameraData.parameter.rotation = cameraData.parameter.rgb_rotation * offsetRotation;
                                cameraData.parameter.position = cameraData.parameter.rgb_position + offsetPosition;

                                if (XvXRSdkConfig.XvXR_PLATFORM == XvXRSdkConfig.PLATFORM.XvXR_UNITY_ANDROID && XvXRManager.SDK.IsUseUserPose)
                                {
                                    Quaternion quaternion = cameraData.parameter.rotation;
                                    ((XvXRAndroidDevice)XvXRManager.SDK.GetDevice()).SetSrcQuaternionUnity(quaternion, (long)rgbTimestamp * 1000000);
                                    //Debug.Log("IsUseUserPose");
                                }
                            }
                            else
                            {
                                MyDebugTool.Log("RGBRecord xslam_get_pose_at faild");
                            }
                        }

                        frameArrived?.Invoke(cameraData);

                    }
                }
                catch (Exception e)
                {
                    MyDebugTool.LogError(e);
                    return;
                }
            }
        }

        private bool readRgbCalibrationFlag = false;
        private double[] _R;
        private double[] _T;
        //Left-eye Euler angles
        private double[] _EulerAngles;

        private double[] _poseData = new double[7];

        private Vector3 offsetPosition;
        private Quaternion offsetRotation;

        private void ResetRgbCalibration()
        {
            readRgbCalibrationFlag = false;
            offsetPosition = Vector3.zero;
            offsetRotation = Quaternion.identity;
            // A failed native read must not expose calibration from the previous texture to MR.
            ref var p = ref cameraData.parameter;
            p.width = p.height = p.focal = p.fx = p.fy = p.cx = p.cy = 0f;
            p.k1 = p.k2 = p.k3 = p.p1 = p.p2 = 0f;
            p.rgb_extrinsic_pos = offsetPosition;
            p.rgb_extrinsic_rot = offsetRotation;
        }

        private static bool ValidIntrinsics(pdm source, int width, int height)
        {
            var k = source.K;
            if (k == null || k.Length < 11 || k[9] != width || k[10] != height || k[0] <= 0 || k[1] <= 0) return false;
            for (int i = 0; i < 9; i++)
                if (double.IsNaN(k[i]) || Math.Abs(k[i]) > float.MaxValue) return false;
            return true;
        }

        internal static pdm SelectIntrinsics(rgb_calibration calibration, int width, int height)
        {
            if (width == 640 && height == 480) return calibration.intrinsic480;
            if (width == 1280 && height == 720) return calibration.intrinsic720;
            if (width == 1920 && height == 1080) return calibration.intrinsic1080;
            if (width != 3840 || height != 2160) return calibration.intrinsic720;

            // G2 exposes no native 4K record. Assume the same field of view as the
            // selected 16:9 source. Scale only pixel coordinates, never distortion.
            var source = calibration.intrinsic1080;
            if (!ValidIntrinsics(source, 1920, 1080))
            {
                source = calibration.intrinsic720;
                if (!ValidIntrinsics(source, 1280, 720)) return default;
            }
            var k = (double[])source.K.Clone();
            double scale = width / k[9];
            for (int i = 0; i < 4; i++) k[i] *= scale;
            k[9] = width;
            k[10] = height;
            var scaled = new pdm { K = k };
            return ValidIntrinsics(scaled, width, height) ? scaled : default;
        }

        void ReadRgbCalibration()
        {
            API.rgb_calibration rgb_Calibration = default(API.rgb_calibration);
            if (API.readRGBCalibration(ref rgb_Calibration))
            {
                pdm pdm = SelectIntrinsics(rgb_Calibration, lastWidth, lastHeight);
                bool legacy = (lastWidth == 320 && lastHeight == 240) || (lastWidth == 2560 && lastHeight == 1920);
                if (!ValidIntrinsics(pdm, legacy ? 1280 : lastWidth, legacy ? 720 : lastHeight) ||
                    rgb_Calibration.extrinsic.translation == null || rgb_Calibration.extrinsic.translation.Length < 3 ||
                    rgb_Calibration.extrinsic.rotation == null || rgb_Calibration.extrinsic.rotation.Length < 9) return;
                if (lastWidth == 3840 && lastHeight == 2160)
                {
                    string source = ValidIntrinsics(rgb_Calibration.intrinsic1080, 1920, 1080) ? "1080p" : "720p";
                    Debug.Log($"[RGB-LIFE] estimated intrinsics source={source} output=3840x2160 fx={pdm.K[0]:F2} fy={pdm.K[1]:F2} cx={pdm.K[2]:F2} cy={pdm.K[3]:F2}");
                }

                _T = new double[3] { rgb_Calibration.extrinsic.translation[0], -rgb_Calibration.extrinsic.translation[1], rgb_Calibration.extrinsic.translation[2] };

                //Convert the left-eye calibration rotation matrix to Euler angles
                _R = new double[9] { rgb_Calibration.extrinsic.rotation[0], -rgb_Calibration.extrinsic.rotation[1], rgb_Calibration.extrinsic.rotation[2], -rgb_Calibration.extrinsic.rotation[3], rgb_Calibration.extrinsic.rotation[4],
                            -rgb_Calibration.extrinsic.rotation[5],rgb_Calibration.extrinsic.rotation[6],-rgb_Calibration.extrinsic.rotation[7],rgb_Calibration.extrinsic.rotation[8]};
                Singray.Engine.XvXREye.RotationMatrixToEulerAngles(ref _EulerAngles, _R);



                offsetPosition = new Vector3((float)_T[0], (float)_T[1], (float)_T[2]);
                Vector3 localEuler = new Vector3((float)_EulerAngles[0], (float)_EulerAngles[1], (float)_EulerAngles[2]);

                offsetRotation = Quaternion.Euler(localEuler);

                //Configure the physical camera
                cameraData.parameter.focal = 3.519f;//RGB camera focal length in millimeters
                cameraData.parameter.fx = (float)pdm.K[0];
                cameraData.parameter.fy = (float)pdm.K[1];
                cameraData.parameter.cx = (float)pdm.K[2];
                cameraData.parameter.cy = (float)pdm.K[3];
                cameraData.parameter.k1 = (float)pdm.K[4];
                cameraData.parameter.k2 = (float)pdm.K[5];
                cameraData.parameter.p1 = (float)pdm.K[6];
                cameraData.parameter.p2 = (float)pdm.K[7];
                cameraData.parameter.k3 = (float)pdm.K[8];
                cameraData.parameter.width = (float)pdm.K[9];
                cameraData.parameter.height = (float)pdm.K[10];

                cameraData.parameter.rgb_extrinsic_pos = offsetPosition;
                cameraData.parameter.rgb_extrinsic_rot = offsetRotation;

                MyDebugTool.Log("RGBRecord ReadRgbCalibration:" + rgb_Calibration);

                MyDebugTool.Log("RGBRecord ReadRgbCalibration camera Fx,Fy: " +
                    pdm.K[0] + "," + pdm.K[1]);

                readRgbCalibrationFlag = true;



            }
            else
            {
                MyDebugTool.Log("RGB calibration read failed.");
            }
        }
    }
}
