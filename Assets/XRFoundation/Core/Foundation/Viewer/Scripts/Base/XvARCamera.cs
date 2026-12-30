using System;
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
            internal FrameBuffer(int length) : base(IntPtr.Zero, true)
            {
                Length = length;
                SetHandle(Marshal.AllocHGlobal(length));
            }
            public override bool IsInvalid => handle == IntPtr.Zero;
            protected override bool ReleaseHandle()
            {
                Marshal.FreeHGlobal(handle);
                return true;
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

        int count = 0;

        public override void StartCapture()
        {

            MyDebugTool.Log("Create RGB texture rgbResolution:" + cameraParameter.rgbResolution);

            requestedResolution = cameraParameter.rgbResolution;
            waitingForSize = true;
            pendingWidth = pendingHeight = 0;
            switch (requestedResolution)
            {
                case RgbResolution.RGB_1920x1080:
                    API.xslam_set_rgb_resolution(0);
                    MyDebugTool.Log("Create RGB texture set_rgb_resolution:0");

                    break;
                case RgbResolution.RGB_1280x720:
                    API.xslam_set_rgb_resolution(1);
                    MyDebugTool.Log("Create RGB texture set_rgb_resolution:1");

                    break;
                case RgbResolution.RGB_640x480:
                    API.xslam_set_rgb_resolution(2);
                    MyDebugTool.Log("Create RGB texture set_rgb_resolution:2");

                    break;
                case RgbResolution.RGB_320x240:
                    API.xslam_set_rgb_resolution(3);
                    MyDebugTool.Log("Create RGB texture set_rgb_resolution:3");

                    break;
                case RgbResolution.RGB_2560x1920:
                    API.xslam_set_rgb_resolution(4);
                    MyDebugTool.Log("Create RGB texture set_rgb_resolution:4");


                    break;
                case RgbResolution.RGB_3840x2160:
                    API.xslam_set_rgb_resolution(5);
                    MyDebugTool.Log("Create RGB texture set_rgb_resolution:5");

                    break;
                default:
                    break;
            }

          

            needOpenCamera = true;

            //API.xslam_rgb_set_exposure(1, 0, 5);

        }
        public override void StopCapture()
        {
            needOpenCamera = false;
            bool stop = IsOpen;
            isOpen = false;
            int releasedBytes = pixels?.Length ?? 0;
            try
            {
                if (stop) API.xslam_stop_rgb_stream();
            }
            finally
            {
                ReleaseTexture();
                countTime = 0;
                nextTagRead = nextReport = lastFresh = 0;
                if (stop || releasedBytes != 0)
                    Debug.Log($"[RGB-LIFE] stopped reads={reads} uploaded={uploaded} unavailable={unavailable} stale={stale} stagingReleased={releasedBytes}");
                reads = uploaded = unavailable = stale = 0;
            }
        }

        private void ReleaseTexture()
        {
            DestroyTexture(tex);
            tex = null;
            pixels?.Dispose();
            pixels = null;
            cameraData.tex = null;
            cameraData.texWidth = cameraData.texHeight = 0;
            lastWidth = lastHeight = 0;
            rgbTimestamp = 0;
            readRgbCalibrationFlag = false;
        }

        private static void DestroyTexture(Texture2D texture)
        {
            if (texture == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) { UnityEngine.Object.DestroyImmediate(texture); return; }
#endif
            UnityEngine.Object.Destroy(texture);
        }

        private bool CanReadFrame(int width, int height)
        {
            // The native dimensions can still describe the previous stream on the first update.
            if (width <= 0 || height <= 0 || width > 3840 || height > 2160 ||
                (waitingForSize && requestedResolution == RgbResolution.RGB_1280x720 && (width != 1280 || height != 720)))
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
            var nextPixels = new FrameBuffer(checked(width * height * 4));
            Texture2D nextTexture;
            try { nextTexture = new Texture2D(width, height, TextureFormat.RGBA32, false); }
            catch
            {
                nextPixels.Dispose();
                throw;
            }
            ReleaseTexture();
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
                else if (double.IsNaN(stamp) || double.IsInfinity(stamp) ||
                         (stamp <= rgbTimestamp && (stamp != 0 || rgbTimestamp > 0 || tagOnly)))
                    stale++;
                else
                {
                    tex.LoadRawTextureData(ptr, buffer.Length);
                    tex.Apply(false, false);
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
            if (API.xslam_ready())
            {
                count++;
                if (count < 100)
                {
                    return;
                }


                if (needOpenCamera)
                {
                    if (!isOpen)
                    {
                        //// Stop streams due to firmware not stable
                        MyDebugTool.Log("XvisioDeviceManager stop streams");
                        bool preStartStopResult = API.xslam_stop_rgb_stream();

                        //if (!API.xslam_set_rgb_source(1))
                        //{
                        //    MyDebugTool.Log("XvisioDeviceManager set rgb source faild");
                        //}
                        //else
                        //{
                        //    MyDebugTool.Log("XvisioDeviceManager set rgb source success");
                        //}

                        //if (!API.xslam_set_rgb_resolution(0))
                        //{
                        //    MyDebugTool.Log("XvisioDeviceManager set rgb resolustion faild");
                        //}
                        //else
                        //{
                        //    MyDebugTool.Log("XvisioDeviceManager set rgb resolustion success");
                        //}
                        //// Start image streams
                        MyDebugTool.Log("XvisioDeviceManager start xslam_start_rgb_stream");
                        bool started = API.xslam_start_rgb_stream();
                        MyDebugTool.LogDiagnostic(
                            "RGB",
                            "native-start",
                            $"preStartStopResult={preStartStopResult} startResult={started}",
                            0f);

                        isOpen = started;
                    }
                }

            }
            else
            {
                if (XvXRSdkConfig.XvXR_PLATFORM == XvXRSdkConfig.PLATFORM.XvXR_UNITY_EDITOR)
                {
                    API.xslam_init();

                }
            }

            if (isOpen)
            {
                if (API.xslam_ready())
                {

                    if (!readRgbCalibrationFlag)
                    {
                        ReadRgbCalibration();
                    }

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
                        // MyDebugTool.Log("====================================");
                    }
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

        void ReadRgbCalibration()
        {
            API.rgb_calibration rgb_Calibration = default(API.rgb_calibration);
            if (API.readRGBCalibration(ref rgb_Calibration))
            {
                float near = 0.3f;
                float far = 1000f;
                MyDebugTool.Log("readRGBCalibration");
                pdm pdm = rgb_Calibration.intrinsic720;



                switch (cameraParameter.rgbResolution)
                {
                    case RgbResolution.RGB_1920x1080:
                        pdm = rgb_Calibration.intrinsic1080;

                        break;
                    case RgbResolution.RGB_1280x720:
                        pdm = rgb_Calibration.intrinsic720;

                        break;
                    case RgbResolution.RGB_640x480:
                        pdm = rgb_Calibration.intrinsic480;

                        break;
                    case RgbResolution.RGB_320x240:
                        break;
                    case RgbResolution.RGB_2560x1920:
                        break;
                    default:
                        break;
                }


                //intrinsic720
                //Matrix4x4 proj = Singray.Engine.XvXRBaseDevice.PerspectiveOffCenter((float)pdm.K[0], (float)pdm.K[1],
                //     (float)pdm.K[2], (float)pdm.K[3], (float)pdm.K[9], (float)pdm.K[10], near, far);

                //camera.fieldOfView = 2 * Mathf.Atan(1 / proj[1, 1]) * Mathf.Rad2Deg;
                //camera.projectionMatrix = proj;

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
                MyDebugTool.Log("RGBRecord readStereoFisheyesCalibration faild");
            }
        }
    }
}
