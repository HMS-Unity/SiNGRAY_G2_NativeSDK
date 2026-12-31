using System;
using System.Collections;
using Microsoft.MixedReality.Toolkit.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Singray.Foundation
{
    /// <summary>Device RGB mode controls for Viewer; displays measured frame size, not just the requested mode.</summary>
    public sealed class XvRgbResolutionPanel : MonoBehaviour
    {
        // Limit the Viewer buttons only. Existing integrations can still use the other SDK modes.
        private static readonly RgbResolution[] Modes =
        {
            RgbResolution.RGB_640x480, RgbResolution.RGB_1280x720,
            RgbResolution.RGB_1920x1080, RgbResolution.RGB_3840x2160
        };
        private static readonly string[] Labels = { "640x480", "1280x720", "1920x1080", "3840x2160" };
        private CameraDemo owner;
        private XvCameraManager cameras;
        private GameObject controls;
        private TMP_Text status;
        private Coroutine switchRoutine;
        private bool requested;
        private bool receivedFrame;
        private float startedAt;
        private float nextStatusAt;
        private bool timeoutReported;

        internal void Initialize(CameraDemo demo, XvCameraManager manager)
        {
            owner = demo;
            cameras = manager;
            if (controls != null || owner.arCameraImage == null) return;
            var template = owner.arCameraImage.GetComponentInChildren<Interactable>(true);
            if (template == null)
            {
                Debug.LogWarning("Viewer RGB: missing MRTK button template; resolution controls unavailable.", this);
                return;
            }
            controls = new GameObject("RGB Resolution Controls");
            controls.transform.SetParent(owner.arCameraImage.transform, false);
            controls.SetActive(false);
            TMP_Text templateText = template.GetComponentInChildren<TMP_Text>(true);
            for (int i = 0; i < Modes.Length; i++)
            {
                int index = i;
                var button = Instantiate(template, controls.transform, false);
                button.name = "RGB " + Labels[i];
                button.transform.localPosition = new Vector3(1250, 450 - i * 180, -110);
                button.transform.localScale = Vector3.one * 4500;
                button.OnClick = new UnityEvent();
                button.OnClick.AddListener(() => SelectResolution(Modes[index]));
                var config = button.GetComponent<ButtonConfigHelper>();
                if (config != null) config.MainLabelText = Labels[i];
                else
                {
                    var text = button.GetComponentInChildren<TMP_Text>(true);
                    if (text != null) text.text = Labels[i];
                }
                Singray.UI.MrtkClickGate.Install(button);
                button.gameObject.SetActive(true);
            }
            var background = new GameObject("RGB Status", typeof(RectTransform), typeof(Image));
            background.transform.SetParent(controls.transform, false);
            var rectangle = background.GetComponent<RectTransform>();
            rectangle.sizeDelta = new Vector2(1800, 120);
            rectangle.localPosition = new Vector3(0, -640, -125);
            background.GetComponent<Image>().color = new Color(0, 0, 0, 0.85f);
            background.GetComponent<Image>().raycastTarget = false;
            var label = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            label.transform.SetParent(rectangle, false);
            status = label.GetComponent<TMP_Text>();
            if (templateText != null) status.font = templateText.font;
            status.fontSize = 34;
            status.alignment = TextAlignmentOptions.Center;
            status.color = Color.white;
            status.raycastTarget = false;
            status.rectTransform.sizeDelta = new Vector2(1760, 110);
            SetStatus("RGB stopped. Select a resolution to start.\nModes depend on device/firmware support.");
            controls.SetActive(isActiveAndEnabled);
        }

        internal void SetVisible(bool visible) { if (controls != null) controls.SetActive(visible && isActiveAndEnabled); }

        private void OnEnable()
        {
            XvCameraManager.onARCameraStreamFrameArrived.AddListener(OnFrame);
            if (controls != null) controls.SetActive(true);
        }

        private void OnDisable()
        {
            XvCameraManager.onARCameraStreamFrameArrived.RemoveListener(OnFrame);
            if (owner != null && requested) owner.StopARCamera();
            else NotifyStopped();
            if (controls != null) controls.SetActive(false);
        }

        internal void SelectResolution(RgbResolution mode)
        {
            int index = Array.IndexOf(Modes, mode);
            if (owner == null || cameras == null || !isActiveAndEnabled || index < 0) return;
            if (XvCaptureLease.HasOtherOwners(XvCameraStreamType.ARCameraStream, cameras))
            {
                SetStatus("RGB is in use by another feature. Stop that feature before switching resolution.");
                Debug.LogWarning("[Viewer RGB] resolution switch blocked by another RGB owner: " + mode, this);
                return;
            }
            if (requested && !timeoutReported && cameras.XvARCameraParameter.rgbResolution == mode) return;
            // Keep only the latest selection during the deferred texture release.
            if (switchRoutine == null) owner.StopARCamera();
            else CancelPendingRestart();
            SetStatus("Switching RGB to " + Labels[index] + "...");
            switchRoutine = StartCoroutine(RestartPreview(mode));
        }

        private IEnumerator RestartPreview(RgbResolution mode)
        {
            yield return null;
            yield return null;
            switchRoutine = null;
            if (owner == null || cameras == null || !isActiveAndEnabled) yield break;
            if (XvCaptureLease.HasOtherOwners(XvCameraStreamType.ARCameraStream, cameras))
            {
                SetStatus("RGB is in use by another feature. Select a resolution after it stops.");
                Debug.LogWarning("[Viewer RGB] restart blocked by another RGB owner", this);
                yield break;
            }
            if (!owner.isActiveAndEnabled || !cameras.isActiveAndEnabled)
            {
                NotifyStopped();
                yield break;
            }
            cameras.XvARCameraParameter.rgbResolution = mode;
            owner.StartARCamera();
        }

        private void CancelPendingRestart()
        {
            if (switchRoutine != null) StopCoroutine(switchRoutine);
            switchRoutine = null;
        }

        internal void NotifyStarted()
        {
            // An explicit Start supersedes any delayed restart from a resolution button.
            CancelPendingRestart();
            requested = true;
            receivedFrame = timeoutReported = false;
            startedAt = Time.realtimeSinceStartup;
            nextStatusAt = 0;
            SetStatus("Requested: " + ModeLabel() + "\nWaiting for a real RGB frame...");
            Debug.Log("[Viewer RGB] requested=" + ModeLabel(), this);
        }

        internal void NotifyStopped()
        {
            CancelPendingRestart();
            requested = false;
            SetStatus("RGB stopped. Select a resolution to start.");
        }

        private void Update()
        {
            if (requested && !receivedFrame && !timeoutReported && Time.realtimeSinceStartup - startedAt >= 10f)
            {
                timeoutReported = true;
                SetStatus("Requested: " + ModeLabel() + "\nNo RGB frame after 10s. Try another mode or Stop/Start.");
                Debug.LogWarning("[Viewer RGB] no frame after 10s; requested=" + ModeLabel(), this);
            }
        }

        private void OnFrame(cameraData frame)
        {
            if (!requested || frame == null || frame.tex == null || frame.texWidth <= 0 || frame.texHeight <= 0) return;
            double timestamp = frame.parameter.timeStamp;
            if (timestamp <= 0 || double.IsNaN(timestamp) || double.IsInfinity(timestamp)) return;
            bool first = !receivedFrame;
            receivedFrame = true;
            timeoutReported = false;
            if (!first && Time.realtimeSinceStartup < nextStatusAt) return;
            nextStatusAt = Time.realtimeSinceStartup + 0.5f;
            string actual = frame.texWidth + "x" + frame.texHeight;
            string result = "Requested: " + ModeLabel() + "   Actual: " + actual +
                (ModeLabel() == actual ? "" : "   SIZE MISMATCH") + "\nt=" + frame.parameter.timeStamp.ToString("F3");
            SetStatus(result);
            if (first) Debug.Log("[Viewer RGB] " + result, this);
        }

        private string ModeLabel()
        {
            if (cameras == null) return "unknown";
            int index = Array.IndexOf(Modes, cameras.XvARCameraParameter.rgbResolution);
            return index < 0 ? cameras.Width + "x" + cameras.Height : Labels[index];
        }
        private void SetStatus(string text) { if (status != null) status.text = text; }
    }
}
