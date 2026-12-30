using System;
using UnityEngine;
using Singray.Engine;

public class XvCenterManager : MonoBehaviour
{
    private XvXRBaseDevice configuredDevice;
    private float nextRead;

    private void OnEnable()
    {
        configuredDevice = null;
        nextRead = 0;
    }

    void Update()
    {
        var device = XvXRManager.CurrentDevice;
        if (device == null || !device.isConnected)
        {
            configuredDevice = null;
            return;
        }
        if (device == configuredDevice || Time.unscaledTime < nextRead) return;
        nextRead = Time.unscaledTime + 0.25f;

        var rig = transform.parent;
        if (rig == null) return;
        var leftcam = rig.Find("LeftCamera");
        var rightcam = rig.Find("RightCamera");
        if (leftcam == null || rightcam == null) return;

        // Prefer the same pair as the renderer, including the active IPD.
        var pair = device.GetFed();
        if (!device.isReadFed || !XvXREye.ValidDisplay(pair))
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!API.xslam_ready()) return;
            // Never index a partially populated pair after a failed native read.
            bool read = false;
            pair = default;
            try { read = XvXRAndroidDevice.readStereoDisplayCalibration(ref pair); }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            if ((!read || !XvXREye.ValidDisplay(pair)) &&
                !API.TryReadDisplayCalibration(out pair, out _)) return;
#else
            return;
#endif
        }

        var left = pair.calibrations[0].extrinsic.translation;
        var right = pair.calibrations[1].extrinsic.translation;
        transform.localPosition = new Vector3((float)(left[0] + right[0]),
            (float)-(left[1] + right[1]), (float)(left[2] + right[2])) * 0.5f;
        transform.localRotation = leftcam.localRotation;
        configuredDevice = device;
    }
}
