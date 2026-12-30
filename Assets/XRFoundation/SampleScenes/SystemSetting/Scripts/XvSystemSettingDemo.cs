using AOT;
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using Singray.SystemEvents;
using Singray.InputSystem.Internal;
using static Singray.Foundation.XvSystemSetting;

namespace Singray.Foundation.SampleScenes
{
    public class XvSystemSettingDemo : MonoBehaviour
    {
        public XvSystemSettingManager settingManager;
        public static Text wearText, lightPerceptiontText, keyTxt, keyStateTxt;
        public Text volumnText;
        public AudioSource audioSourceOfVolumn;
        private Text brightnessValue, ipdValue, battery, cpuInfo, gpuInfo, meInfo, tempInfo;
        private Text electrochromicValue;
        private Text wearLabel, lightLabel, keyLabel, keyStateLabel;
        private float ipd, nextSettingsRefresh, nextStatsRefresh;
        private bool paused, backServiceRequested;
        private volatile bool acceptEvents;
        private volatile int eventGeneration;
        private IDisposable subscription;
        private readonly object eventGate = new object();
        private int pendingFlags, pendingKey, pendingKeyState, pendingWear, pendingLight;
        private static readonly object ActiveGate = new object();
        private static readonly List<XvSystemSettingDemo> Active = new List<XvSystemSettingDemo>();

        private Text Label(string path) => transform.Find("UI/Canvas/" + path)?.GetComponent<Text>();
        private static void SetText(Text label, string value) { if (label != null) label.text = value; }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private void Awake()
        {
            if (settingManager == null) settingManager = FindObjectOfType<XvSystemSettingManager>(true);
            if (settingManager == null) settingManager = new GameObject("XvSystemSettingManager").AddComponent<XvSystemSettingManager>();
            brightnessValue = Label("Brightness/brightnessValue"); ipdValue = Label("Ipd/IpdValue");
            if (ipdValue != null)
            {
                ipdValue.resizeTextMaxSize = Mathf.Max(10, ipdValue.fontSize);
                ipdValue.resizeTextMinSize = Mathf.Max(6, ipdValue.fontSize / 2);
                ipdValue.resizeTextForBestFit = true;
            }
            electrochromicValue = Label("Electrochromic/Value");
            wearLabel = Label("Wear/Wear"); lightLabel = Label("LightPerceptiont/LightPerceptiont");
            keyLabel = Label("Key/KeyTxt"); keyStateLabel = Label("Key/KeyStateTxt");
            battery = Label("Battery/Value"); cpuInfo = Label("CPUInfo/Value"); gpuInfo = Label("GPUInfo/Value");
            meInfo = Label("MemoryInfo/Value"); tempInfo = Label("TempInfo/Value");
            foreach (var button in GetComponentsInChildren<Microsoft.MixedReality.Toolkit.UI.Interactable>(true))
                Singray.UI.MrtkClickGate.Install(button);
        }
        private void OnEnable() { if (!paused) ResumeEvents(); }
        private void ResumeEvents()
        {
            if (acceptEvents) return;
            int epoch;
            lock (eventGate) { pendingFlags = 0; epoch = ++eventGeneration; acceptEvents = true; }
            lock (ActiveGate)
            {
                if (!Active.Contains(this)) Active.Add(this);
                BindAliases();
            }
            subscription = DeviceEventHub.Subscribe(data => QueueDeviceEvent(data, epoch), true, true);
            nextSettingsRefresh = nextStatsRefresh = 0;
            RefreshSettings();
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!backServiceRequested)
            {
                try { AndroidConnection.startBackService(); backServiceRequested = true; }
                catch (Exception error) { Debug.LogWarning("[SYSTEM-SETTING] background service not ready: " + error.Message); }
            }
#endif
            MyDebugTool.LogDiagnostic("SYSTEM-SETTING", "subscribe", "sample event subscription enabled", 0f);
        }
        private void SuspendEvents()
        {
            acceptEvents = false;
            var previous = subscription; subscription = null; previous?.Dispose();
            lock (eventGate) { eventGeneration++; pendingFlags = 0; }
            lock (ActiveGate)
            {
                Active.Remove(this);
                var fallback = Active.Count > 0 ? Active[Active.Count - 1] : null;
                if (ReferenceEquals(wearText, wearLabel)) wearText = fallback != null ? fallback.wearLabel : null;
                if (ReferenceEquals(lightPerceptiontText, lightLabel)) lightPerceptiontText = fallback != null ? fallback.lightLabel : null;
                if (ReferenceEquals(keyTxt, keyLabel)) keyTxt = fallback != null ? fallback.keyLabel : null;
                if (ReferenceEquals(keyStateTxt, keyStateLabel)) keyStateTxt = fallback != null ? fallback.keyStateLabel : null;
            }
            if (audioSourceOfVolumn != null) audioSourceOfVolumn.Stop();
        }
        private void BindAliases()
        {
            wearText = wearLabel; lightPerceptiontText = lightLabel; keyTxt = keyLabel; keyStateTxt = keyStateLabel;
        }
        private void OnDisable() { SuspendEvents(); }
        private void OnDestroy() { SuspendEvents(); }
        private void OnApplicationPause(bool value)
        {
            paused = value;
            if (value) SuspendEvents();
            else if (isActiveAndEnabled) ResumeEvents();
        }
        private void Update()
        {
            if (paused || !acceptEvents) return;
            ApplyPendingEvents();
            if (Time.unscaledTime >= nextSettingsRefresh) { nextSettingsRefresh = Time.unscaledTime + 1f; RefreshSettings(); }
            if (Time.unscaledTime >= nextStatsRefresh) { nextStatsRefresh = Time.unscaledTime + 2f; RefreshStats(); }
        }
        private void RefreshSettings()
        {
            if (settingManager == null) return;
            try
            {
                SetText(brightnessValue, settingManager.GetBrightnessLevel().ToString(CultureInfo.InvariantCulture));
                SetText(electrochromicValue, settingManager.GetElectrochromicLevel().ToString(CultureInfo.InvariantCulture)
                    + (settingManager.HasAppliedElectrochromicLevel ? " (set)" : " (cached)"));
                float current = settingManager.GetIPD();
                var state = settingManager.IPDState;
                ipd = state == XvSystemSettingManager.IpdApplicationState.Pending
                    ? settingManager.RequestedIPD : (Finite(current) && current > 0 ? current : 0);
                string ipdText = ipd > 0 ? ipd.ToString("0.0", CultureInfo.InvariantCulture) + " mm" : "-- mm";
                if (state == XvSystemSettingManager.IpdApplicationState.Pending) ipdText += " (wait)";
                else if (state == XvSystemSettingManager.IpdApplicationState.RenderOnly) ipdText += " (XR only)";
                else if (state == XvSystemSettingManager.IpdApplicationState.NativeAccepted) ipdText += " (set)";
                else if (state == XvSystemSettingManager.IpdApplicationState.Failed) ipdText += " (failed)";
#if UNITY_ANDROID && !UNITY_EDITOR
                if (state != XvSystemSettingManager.IpdApplicationState.Pending)
                {
                    var saved = settingManager.SavedIpd;
                    // A resume after a permission change may select a different storage source.
                    if (saved != IpdSaveResult.Failed)
                    {
                        if (IpdStorage.UsingAppValue) saved = IpdSaveResult.AppOnly;
                        else if (saved == IpdSaveResult.AppOnly) saved = IpdSaveResult.None;
                    }
                    if (saved == IpdSaveResult.AppOnly) ipdText += "\nApp only";
                    else if (saved == IpdSaveResult.Shared) ipdText += "\nSaved";
                    else if (saved == IpdSaveResult.Failed) ipdText += "\nNot saved";
                }
#endif
                SetText(ipdValue, ipdText);
                SetText(volumnText, settingManager.GetVolumeCurrent().ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error) { MyDebugTool.LogDiagnosticWarning("SYSTEM-SETTING", "read", "setting read failed: " + error.Message, 5f); }
        }
        private void RefreshStats()
        {
            float charge = SystemInfo.batteryLevel;
            SetText(battery, Finite(charge) && charge >= 0 ? (Mathf.Clamp01(charge) * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "--");
#if UNITY_ANDROID && !UNITY_EDITOR
            try { ApplyCpuInfo(AndroidConnection.getCpuInfo()); }
            catch (Exception error) { ApplyCpuInfo(null); MyDebugTool.LogDiagnosticWarning("SYSTEM-SETTING", "cpu", "status read failed: " + error.Message, 5f); }
            try { int value = AndroidConnection.getGpuLoad(); SetText(gpuInfo, value >= 0 && value <= 100 ? value.ToString(CultureInfo.InvariantCulture) + "%" : "--"); }
            catch (Exception error) { SetText(gpuInfo, "--"); MyDebugTool.LogDiagnosticWarning("SYSTEM-SETTING", "gpu", "GPU read failed: " + error.Message, 5f); }
#endif
        }
        private void ApplyCpuInfo(string value)
        {
            string[] parts = string.IsNullOrEmpty(value) ? Array.Empty<string>() : value.Split('|');
            SetText(cpuInfo, parts.Length > 0 && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0] : "--");
            SetText(tempInfo, parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : "--");
            SetText(meInfo, parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : "--");
        }
        private bool CanApply => isActiveAndEnabled && !paused && settingManager != null;
        public void BrightnessUp() { if (CanApply) SetBrightness(settingManager.GetBrightnessLevel() + 1); }
        public void BrightnessDown() { if (CanApply) SetBrightness(settingManager.GetBrightnessLevel() - 1); }
        public void SetBrightness(float value)
        {
            if (!CanApply || !Finite(value)) return;
            settingManager.SetBrightnessLevel((int)Mathf.Clamp(value, 0, 9));
            SetText(brightnessValue, settingManager.GetBrightnessLevel().ToString(CultureInfo.InvariantCulture));
        }
        public void IpdUp() { StepIpd(1); }
        public void ElectrochromicUp() { AdjustElectrochromic(1); }
        public void ElectrochromicDown() { AdjustElectrochromic(-1); }
        private void AdjustElectrochromic(int delta)
        {
            if (!CanApply) return;
            settingManager.AdjustElectrochromicLevel(delta);
            RefreshSettings();
        }
        public void IpdDown() { StepIpd(-1); }
        private void StepIpd(int direction)
        {
            if (!CanApply) return;
            float current = settingManager.IPDState == XvSystemSettingManager.IpdApplicationState.Pending
                ? settingManager.RequestedIPD : settingManager.GetIPD();
            // During startup queue the requested step relative to the nominal G2 baseline.
            // Only the manager may write after the real display calibration is ready.
            if (!Finite(current) || current <= 0) current = 65f;
            SetIpd(current + direction);
        }
        public void SetIpd(float value)
        {
            if (!CanApply || !Finite(value)) return;
            settingManager.SetIPD(Mathf.Clamp(value, 55, 75));
            RefreshSettings();
        }
        [MonoPInvokeCallback(typeof(device_stream_callback))]
        public static void OnDevice_stream_callback(XvEvent data)
        {
            // This public legacy callback can run on a native worker. Never touch Unity objects here.
            lock (ActiveGate)
                foreach (var target in Active) target.QueueDeviceEvent(data, target.eventGeneration);
        }
        private void QueueDeviceEvent(XvEvent data, int epoch)
        {
            lock (eventGate)
            {
                if (!acceptEvents || epoch != eventGeneration) return;
                switch (data.type)
                {
                    case 14: case 1: case 13: case 3: case 17: case 18:
                        pendingKey = data.type; pendingKeyState = data.state; pendingFlags |= 1; break;
                    case 2: pendingWear = data.state; pendingFlags |= 2; break;
                    case 6: pendingLight = data.state; pendingFlags |= 4; break;
                }
            }
        }
        private void ApplyPendingEvents()
        {
            int flags, key, state, wear, light;
            lock (eventGate)
            {
                flags = pendingFlags; pendingFlags = 0; key = pendingKey; state = pendingKeyState; wear = pendingWear; light = pendingLight;
            }
            if ((flags & 1) != 0) { SetText(keyLabel, key.ToString(CultureInfo.InvariantCulture)); SetText(keyStateLabel, state.ToString(CultureInfo.InvariantCulture)); }
            if ((flags & 2) != 0) SetText(wearLabel, wear == 1 ? "Worn" : "Not worn");
            if ((flags & 4) != 0) SetText(lightLabel, light.ToString(CultureInfo.InvariantCulture));
        }
        public void VolumnUp() { AdjustVolume(1); }
        public void VolumnDown() { AdjustVolume(-1); }
        internal void AdjustVolume(int direction)
        {
            if (!CanApply || direction == 0) return;
            int volume = settingManager.AdjustVolume(direction);
            SetText(volumnText, volume.ToString(CultureInfo.InvariantCulture));
            if (audioSourceOfVolumn != null) { audioSourceOfVolumn.Stop(); audioSourceOfVolumn.Play(); }
        }
    }
}
