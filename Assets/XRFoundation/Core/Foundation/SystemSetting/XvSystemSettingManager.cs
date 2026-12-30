using System;
using UnityEngine;
using Singray.Engine;
using Singray.SystemEvents;
using Singray.InputSystem.Internal;
using static Singray.Foundation.XvSystemSetting;

namespace Singray.Foundation
{
    /// <summary>Device settings. Invoke settings methods on the Unity main thread.</summary>
    public sealed class XvSystemSettingManager : MonoBehaviour
    {
        private XvSystemSettingManager() { }
        private int level = 6;
        private int electrochromicLevel = 1;
        /// <summary>Whether this manager has received native acceptance for its cached shading level; not optical readback.</summary>
        public bool HasAppliedElectrochromicLevel { get; private set; }
        private IDisposable deviceEventSubscription;
        internal enum IpdApplicationState { Idle, Pending, NativeAccepted, RenderOnly, Failed }
        /// <summary>Rendering and native submission status, not physical optical readback.</summary>
        internal IpdApplicationState IPDState { get; private set; }
        internal float RequestedIPD { get; private set; }
        internal string IPDStatusMessage { get; private set; }
        internal IpdSaveResult SavedIpd { get; private set; }
        private float ipdDeadline, nextIpdAttempt;
        private bool ipdPaused;
        // gGlassIpd2 is process-wide. Only the latest explicit request may retry it.
        private static long latestIpdRequest;
        private long ipdRequest;
        private int ipdTarget, ipdWrites, ipdEpoch;
        private XvXRBaseDevice ipdDevice;
        private bool calibrationAccepted;
        private const float IpdReadbackDelay = 1f;
        internal static Func<XvXRBaseDevice, bool> IsIpdReady = device => device != null && device.isConnected && device.isReadFed;
        internal static Func<float> IpdClock = () => Time.realtimeSinceStartup;

        // Internal platform boundaries allow validation without calling Android native libraries.
        internal static Func<XvXRBaseDevice> ResolveDevice = FindDevice;
        internal static Func<double, bool> UpdateCalibration = NativeUpdateCalibration;
#if UNITY_ANDROID && !UNITY_EDITOR
        internal static Action<int, bool> WriteGlassIpd = API.xslam_set_glass_ipd2;
        internal static Func<int> ReadGlassIpd = API.xslam_get_glass_ipd2;
#else
        internal static Action<int, bool> WriteGlassIpd;
        internal static Func<int> ReadGlassIpd;
#endif
        internal static Action<int> WriteBrightness = NativeWriteBrightness;
        internal static Func<int, bool> WriteElectrochromic = NativeWriteElectrochromic;
        internal static Func<int> ReadVolume = NativeReadVolume;
        internal static Func<int> ReadVolumeMax = NativeReadVolumeMax;
        internal static Func<int, int> ChangeVolume = NativeChangeVolume;

        /// <summary>Last requested glasses brightness; the native API has no getter/readback.</summary>
        public int GetBrightnessLevel() => level;

        /// <summary>Set the glasses brightness, clamped to the native 0..9 range.</summary>
        public void SetBrightnessLevel(int level)
        {
            level = Mathf.Clamp(level, 0, 9);
            WriteBrightness(level);
            this.level = level;
            MyDebugTool.LogDiagnostic("DISPLAY", "brightness", $"requestedBrightnessLevel={level}", 0f);
        }

        /// <summary>Cached shading level (initially 1); no hardware getter or automatic startup write.</summary>
        public int GetElectrochromicLevel() => electrochromicLevel;

        /// <summary>Set absolute shading 0..7. False leaves the cache unchanged. True is native acceptance, not optical readback.</summary>
        public bool SetElectrochromicLevel(int value)
        {
            int target = Mathf.Clamp(value, 0, 7);
            bool accepted = WriteElectrochromic(target);
            Debug.Log($"[SYSTEM-SETTING] electrochromic requested={target} nativeAccepted={accepted} cached={electrochromicLevel}");
            if (!accepted) return false;
            electrochromicLevel = target;
            HasAppliedElectrochromicLevel = true;
            return true;
        }

        /// <summary>Adjust cached shading by a relative delta, clamped to 0..7; return the cache, not hardware readback.</summary>
        public int AdjustElectrochromicLevel(int delta)
        {
            if (delta == 0) return electrochromicLevel;
            int target = (int)Math.Max(0L, Math.Min(7L, (long)electrochromicLevel + delta));
            if (target != electrochromicLevel) SetElectrochromicLevel(target);
            return electrochromicLevel;
        }

        /// <summary>Request IPD in millimeters (55..75). Wait up to 30 seconds for calibration.
        /// On Android verify the SDK configuration after one second and retry one mismatch.
        /// GetIPD reads the Unity baseline. Configuration readback cannot verify optical changes.</summary>
        public void SetIPD(float ipd)
        {
            if (float.IsNaN(ipd) || float.IsInfinity(ipd)) return;
            if (!isActiveAndEnabled || ipdPaused) return;
            ipdRequest = ++latestIpdRequest;
            SavedIpd = IpdSaveResult.None;
            ipdDevice = null;
            ipdWrites = 0;
            ipdTarget = Mathf.RoundToInt(Mathf.Clamp(ipd, 55f, 75f) * 1000f);
            RequestedIPD = ipdTarget / 1000f;
            IPDState = IpdApplicationState.Pending;
            IPDStatusMessage = "Waiting for device and stereo calibration.";
            nextIpdAttempt = IpdClock();
            ipdDeadline = nextIpdAttempt + 30f;
            ProcessIpdRequest();
        }

        private void Update() => ProcessIpdRequest();

        private void ProcessIpdRequest()
        {
            if (IPDState != IpdApplicationState.Pending || ipdPaused) return;
            if (ipdRequest != latestIpdRequest)
            {
                FailIpd("Superseded by a newer IPD request.");
                return;
            }
            float now = IpdClock();
            if (ipdWrites == 0 && now >= ipdDeadline)
            {
                FailIpd("Timed out waiting for device and stereo calibration.");
                return;
            }
            if (now < nextIpdAttempt) return;
            nextIpdAttempt = now + 0.25f;
            var device = ResolveDevice();
            if (ipdWrites != 0 && (ipdEpoch != XvDeviceManager.IpdDeviceEpoch || !ReferenceEquals(ipdDevice, device)))
            {
                FailIpd("Device changed before configuration verification.");
                return;
            }
            if (XvDeviceManager.IpdSuspended || !IsIpdReady(device) || !TryReadIpd(device, out float current))
            {
                if (ipdWrites != 0) FailIpd("Device or calibration unavailable during verification.");
                return;
            }
            if (ipdWrites != 0 && !NeedsIpdRetry()) return;
            ApplyIpd(device, current);
        }

        private void ApplyIpd(XvXRBaseDevice device, float current)
        {
            // Configuration takes thousandths of a millimeter. Both stereo APIs take centimeters.
            double distance = ipdTarget / 10000.0;
            string writeError = null;
            if (WriteGlassIpd != null)
            {
                ipdDevice = device;
                ipdEpoch = XvDeviceManager.IpdDeviceEpoch;
#if UNITY_ANDROID && !UNITY_EDITOR
                if (ipdWrites == 0)
                {
                    try
                    {
                        int previous = API.xslam_get_glass_ipd2();
                        Debug.Log($"[SYSTEM-SETTING] IPD config-read phase=before-write request={ipdRequest} gGlassIpd2={previous} baselineMm={current:F3}");
                    }
                    catch (Exception error)
                    {
                        Debug.LogWarning("[SYSTEM-SETTING] IPD pre-write read failed: " + error.Message);
                    }
                }
                IpdStorage.Prepare();
#endif
                try
                {
                    // The Android wrapper selects shared storage for isroot=false.
                    // The setter is void. A matching process value cannot confirm a file write.
                    Debug.Log($"[SYSTEM-SETTING] IPD config-write request={ipdRequest} attempt={ipdWrites + 1} targetUm={ipdTarget} isroot=false expectedPath=/sdcard/xv/xvxrapi_config.txt");
                    WriteGlassIpd(ipdTarget, false);
                    ipdWrites++;
                }
                catch (Exception error) { writeError = error.Message; }
#if UNITY_ANDROID && !UNITY_EDITOR
                if (writeError == null) SavedIpd = IpdStorage.VerifyOrSave(ipdTarget);
                else SavedIpd = IpdSaveResult.Failed;
#endif
            }

            // Keep the existing render fallback when the optional native hook is absent.
            calibrationAccepted = false;
            try { calibrationAccepted = UpdateCalibration(distance); }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            catch (Exception error)
            {
                FailIpd("Native calibration call failed: " + error.Message);
                return;
            }
            device.setFedDis(distance);
            XvXREye.EDI = 0;
            if (writeError != null) FailIpd("Stereo baseline updated. Configuration write failed: " + writeError);
            else if (ipdWrites != 0)
            {
                nextIpdAttempt = IpdClock() + IpdReadbackDelay;
                IPDStatusMessage = "Waiting for gGlassIpd2 readback.";
            }
            else CompleteIpd("Configuration write unavailable on this platform.");
            Debug.Log($"[SYSTEM-SETTING] IPD requestedMm={RequestedIPD:F3} previousMm={current:F3} baselineMm={GetIPD():F3} state={IPDState} native={calibrationAccepted} target={ipdTarget} writes={ipdWrites}");
        }

        private bool NeedsIpdRetry()
        {
            int actual;
            try { actual = ReadGlassIpd(); }
            catch (Exception error)
            {
                FailIpd("gGlassIpd2 readback failed for request " + ipdRequest + ": " + error.Message);
                return false;
            }
            if (actual == ipdTarget)
            {
                string detailText = "The in-process gGlassIpd2 value matched the request.";
                if (SavedIpd == IpdSaveResult.AppOnly) detailText += " App only. Shared storage was not verified.";
                if (SavedIpd == IpdSaveResult.Shared) detailText += " Shared configuration verified.";
                if (SavedIpd == IpdSaveResult.Failed) detailText += " IPD was not saved.";
                CompleteIpd(detailText);
                Debug.Log($"[SYSTEM-SETTING] IPD gGlassIpd2={actual} verified=true writes={ipdWrites} state={IPDState} request={ipdRequest} scope=process");
                return false;
            }
            string detail = $"gGlassIpd2 expected={ipdTarget} actual={actual} writes={ipdWrites} request={ipdRequest} scope=process";
            if (ipdWrites == 1)
            {
                Debug.LogWarning("[SYSTEM-SETTING] IPD " + detail + ". Retrying once.");
                return true;
            }
            FailIpd(detail + ". Configuration did not match after retry.");
            return false;
        }

        private void CompleteIpd(string detail)
        {
            ipdDevice = null;
            IPDState = calibrationAccepted ? IpdApplicationState.NativeAccepted : IpdApplicationState.RenderOnly;
            IPDStatusMessage = detail + (calibrationAccepted ? " Native calibration accepted." : " Only the Unity baseline was applied to rendering.");
        }

        private void FailIpd(string reason)
        {
            ipdDevice = null;
            IPDState = IpdApplicationState.Failed;
            IPDStatusMessage = reason;
            Debug.LogWarning("[SYSTEM-SETTING] IPD " + reason);
        }

        private void CancelIpdRequest()
        {
            if (IPDState != IpdApplicationState.Pending) return;
            IPDState = IpdApplicationState.Failed;
            ipdDevice = null;
            IPDStatusMessage = "Pending IPD request cancelled on disable or pause.";
        }

        private void OnApplicationPause(bool paused)
        {
            ipdPaused = paused;
            if (paused) CancelIpdRequest();
        }

        /// <summary>Current Unity stereo baseline in millimeters; not hardware readback. Zero means unavailable.</summary>
        public float GetIPD() => TryReadIpd(ResolveDevice(), out float ipd) ? ipd : 0f;

        private static bool TryReadIpd(XvXRBaseDevice device, out float ipd)
        {
            ipd = 0f;
            if (device == null) return false;
            var values = device.GetFed().calibrations;
            if (values == null || values.Length < 2 || values[0].extrinsic.translation == null || values[1].extrinsic.translation == null || values[0].extrinsic.translation.Length < 3 || values[1].extrinsic.translation.Length < 3) return false;
            for (int eye = 0; eye < 2; eye++)
                for (int axis = 0; axis < 3; axis++)
                    if (double.IsNaN(values[eye].extrinsic.translation[axis]) || double.IsInfinity(values[eye].extrinsic.translation[axis])) return false;
            double value = (values[1].extrinsic.translation[0] - values[0].extrinsic.translation[0]) * 1000;
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0 || value > 100) return false;
            ipd = (float)value;
            return true;
        }

        /// <summary>Legacy native-thread event callback; callers must marshal Unity UI themselves.</summary>
        public void XSlamStartEventStream(device_stream_callback cb)
        {
            if (cb == null) throw new ArgumentNullException(nameof(cb));
            XSlamStopEventStream();
            if (!isActiveAndEnabled) return;
            deviceEventSubscription = DeviceEventHub.Subscribe(data => cb(data), true, true);
        }
        public void XSlamStopEventStream()
        {
            var subscription = deviceEventSubscription;
            deviceEventSubscription = null;
            subscription?.Dispose();
        }
        private void OnDisable() { CancelIpdRequest(); XSlamStopEventStream(); }
        private void OnDestroy() => XSlamStopEventStream();
        public int GetVolumeCurrent() => ClampVolume(ReadVolume());
        public int GetVolumeMax() => Mathf.Max(0, ReadVolumeMax());
        public int AdjustVolume(int direction) => direction == 0 ? GetVolumeCurrent() : ClampVolume(ChangeVolume(Math.Sign(direction)));
        private int ClampVolume(int value)
        {
            int maximum = GetVolumeMax();
            return maximum > 0 ? Mathf.Clamp(value, 0, maximum) : Mathf.Max(0, value);
        }

        private static XvXRBaseDevice FindDevice()
        {
            return XvXRManager.CurrentDevice;
        }
        private static bool NativeUpdateCalibration(double distance)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return XvXRAndroidDevice.updateCalibra(distance);
#else
            return false;
#endif
        }
        private static void NativeWriteBrightness(int value)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!API.xslam_ready())
            {
                Debug.LogWarning("[SYSTEM-SETTING] brightness request received before device readiness; cached request is not hardware readback.");
                return;
            }
            XvSystemSetting.xslam_display_set_brightnesslevel(value);
#endif
        }
        private static int NativeReadVolume()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidConnection.getVolumeCurr();
#else
            return 0;
#endif
        }
        private static bool NativeWriteElectrochromic(int value)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try { return API.xslam_ready() && API.xslam_set_hms_electrochromic_level(value); }
            catch (EntryPointNotFoundException error)
            {
                Debug.LogWarning("[SYSTEM-SETTING] Electrochromic native entry is unavailable: " + error.Message);
                return false;
            }
            catch (DllNotFoundException error)
            {
                Debug.LogWarning("[SYSTEM-SETTING] Electrochromic native library is unavailable: " + error.Message);
                return false;
            }
#else
            return false;
#endif
        }
        private static int NativeReadVolumeMax()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidConnection.getVolumeMax();
#else
            return 0;
#endif
        }
        private static int NativeChangeVolume(int direction)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidConnection.adjustVolume(direction);
#else
            return 0;
#endif
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetBackend()
        {
            IsIpdReady = device => device != null && device.isConnected && device.isReadFed;
            IpdClock = () => Time.realtimeSinceStartup;
            latestIpdRequest = 0;
#if UNITY_ANDROID && !UNITY_EDITOR
            WriteGlassIpd = API.xslam_set_glass_ipd2;
            ReadGlassIpd = API.xslam_get_glass_ipd2;
#else
            WriteGlassIpd = null;
            ReadGlassIpd = null;
#endif
            ResolveDevice = FindDevice; UpdateCalibration = NativeUpdateCalibration; WriteBrightness = NativeWriteBrightness;
            WriteElectrochromic = NativeWriteElectrochromic;
            ReadVolume = NativeReadVolume; ReadVolumeMax = NativeReadVolumeMax; ChangeVolume = NativeChangeVolume;
        }
    }
}
