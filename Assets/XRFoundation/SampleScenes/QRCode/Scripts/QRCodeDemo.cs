using TMPro;
using UnityEngine;

namespace Singray.Foundation.SampleScenes
{
    public sealed class QRCodeDemo : MonoBehaviour
    {
        [SerializeField] private XvTagRecognizerManager detector;
        [SerializeField] private TMP_Text statusText;
        private bool scanning;
        private TagDetection[] lastBatch;

        private void Awake()
        {
            statusText.richText = false;
            statusText.enableAutoSizing = true;
            statusText.fontSizeMin = 16;
            statusText.overflowMode = TextOverflowModes.Ellipsis;
        }

        public void ToggleScan()
        {
            if (scanning)
            {
                StopScan();
                return;
            }

            scanning = true;
            statusText.text = "Waiting for camera...";
            detector.OnDetectedAprilTagEvent.AddListener(ShowResult);
            detector.StartTagDetector(RecognizerMode.RGB_QRCode);
        }

        private void Update()
        {
            if (scanning && detector.RecognizerMode == RecognizerMode.None)
            {
                StopScan();
                statusText.text = "Camera unavailable. Select Scan / Stop to retry.";
            }
        }

        private void ShowResult(TagDetection[] detections)
        {
            if (detections != null && ReferenceEquals(lastBatch, detections)) return;
            lastBatch = detections;
            if (detections != null)
            {
                foreach (var detection in detections)
                {
                    if (detection == null || detection.confidence < detector.Confidence) continue;
                    string content = XvAprilTag.QrText(detection.qrcode);
                    if (content.Length == 0) continue;
                    statusText.text = content;
                    return;
                }
            }
            statusText.text = "Scanning...";
        }

        private void StopScan()
        {
            if (!scanning) return;
            scanning = false;
            lastBatch = null;
            detector.OnDetectedAprilTagEvent.RemoveListener(ShowResult);
            detector.StopTagDetector();
            statusText.text = "Select Scan / Stop to scan a QR code.";
        }

        private void OnDisable() => StopScan();
        private void OnApplicationPause(bool paused)
        {
            if (paused) StopScan();
        }
    }
}
