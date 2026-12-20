using System;
using AOT;
using UnityEngine;
using Singray.Engine;
using Singray.SystemEvents;
using static Singray.Foundation.XvSystemSetting;

namespace Singray.Foundation
{
    /// <summary>
    /// Provides methods to read and configure system parameters
    /// </summary>
    public sealed class XvSystemSettingManager : MonoBehaviour
    {
        private XvSystemSettingManager() { }

        private int electrochromicLevel = 1;
        /// <summary>Whether this manager has received native acceptance for its cached shading level; not optical readback.</summary>
        public bool HasAppliedElectrochromicLevel { get; private set; }
        /// <summary>Cached shading level (initially 1); no hardware getter or automatic startup write.</summary>
        public int GetElectrochromicLevel() => electrochromicLevel;

        /// <summary>Set absolute shading 0..7. False leaves the cache unchanged. True is native acceptance, not optical readback.</summary>
        public bool SetElectrochromicLevel(int value)
        {
            int target = Mathf.Clamp(value, 0, 7);
            bool accepted = NativeWriteElectrochromic(target);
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

        private int level = 6;
        private System.IDisposable deviceEventSubscription;

        /// <summary>
        /// Get the current brightness
        /// </summary>
        /// <returns></returns>
        public int GetBrightnessLevel() {
            return level;
        }
        /// <summary>
        /// Set glasses brightness
        /// </summary>
        /// <param name="level">1~9</param>
        public void SetBrightnessLevel(int level)
        {
            this.level = level;


#if UNITY_EDITOR
            return;
#endif
            XvSystemSetting.xslam_display_set_brightnesslevel(level);
            MyDebugTool.LogDiagnostic("DISPLAY", "brightness", $"brightnessLevel={level}", 0f);
        }

        /// <summary>
        /// Set the current IPD
        /// </summary>
        /// <param name="ipd">55mm~75mm</param>
        public void SetIPD(float ipd)
        {
#if UNITY_EDITOR
            return;
#endif

            float nowIpd = GetIPD();
            bool nativeUpdated = XvXRAndroidDevice.updateCalibra((2 * ipd - nowIpd) / 10);
            MyDebugTool.LogDiagnostic(
                "DISPLAY",
                "ipd-native-calibration",
                $"requestedIpdMm={ipd:F2} currentIpdMm={nowIpd:F2} nativeUpdated={nativeUpdated}",
                0f);
            XvXRManager.SDK.GetDevice().setFedDis((2 * ipd - nowIpd) / 10);
            XvXREye.EDI = 0;
        }
        /// <summary>
        /// Get the current IPD
        /// </summary>
        /// <returns>Value in millimeters (mm)</returns>
        public float GetIPD()
        {
#if UNITY_EDITOR
            return 0;
#endif
            API.stereo_pdm_calibration fed = XvXRManager.SDK.GetDevice().GetFed();
            float nowIpd = (float)(fed.calibrations[1].extrinsic.translation[0] - fed.calibrations[0].extrinsic.translation[0]);
            nowIpd *= 1000;
            return nowIpd;
        }

        /// <summary>
        /// Listen for glasses button, wear-state and ambient-light events
        /// </summary>
        /// <param name="cb"></param>
        public void XSlamStartEventStream(device_stream_callback cb)
        {
#if UNITY_EDITOR
            return;
#else
            if (cb == null) throw new System.ArgumentNullException(nameof(cb));
            deviceEventSubscription?.Dispose();
            // Preserve the legacy native-thread callback contract. Each manager owns its subscription.
            deviceEventSubscription = Singray.InputSystem.Internal.DeviceEventHub.Subscribe(data => cb(data), true, true);
#endif
        }

        public void XSlamStopEventStream()
        {
            deviceEventSubscription?.Dispose();
            deviceEventSubscription = null;
        }

        private void OnDestroy() => XSlamStopEventStream();

       //Get the current volume
        public int GetVolumeCurrent()
        {
#if UNITY_EDITOR
            return 0;
#endif
            return AndroidConnection.getVolumeCurr();
        }

        //Get the maximum volume
        public int GetVolumeMax()
        {
#if UNITY_EDITOR
            return 0;
#endif
            return AndroidConnection.getVolumeMax();
        }
        /// <summary>
        /// Adjust volume
        /// </summary>
        /// <param name="direction">-1 = decrease volume, 1 = increase volume</param>
        /// <returns></returns>
        public int AdjustVolume(int direction)
        {
#if UNITY_EDITOR
            return 0;
#endif
            return AndroidConnection.adjustVolume(direction);

        }

    }
}
