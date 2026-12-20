using Singray.G2;
using TMPro;
using UnityEngine;

namespace Singray.Foundation.SampleScenes
{
    public sealed class DeviceInfoDemo : MonoBehaviour
    {
        [SerializeField] private TMP_Text statusText;
        private SingrayG2Manager manager;
        private bool requested;
        private float refreshAt;
        private string device;

        private void OnEnable()
        {
            manager = SingrayG2Manager.Instance;
            device = $"{SystemInfo.deviceModel}   |   SDK {VersionInfo.version}   |   {manager.ActiveRuntimeMode}";
            statusText.richText = false;
            statusText.enableAutoSizing = true;
            statusText.fontSizeMin = 16;
            statusText.text = device + "\nSelect IMU / Stop to read sensors.";
        }

        public void ToggleImu()
        {
            if (requested)
            {
                StopImu();
                return;
            }
            if (!manager.IsSdkReady)
            {
                statusText.text = device + "\nSDK is starting. Try again.";
                return;
            }
            int result = manager.StartImu();
            requested = result >= 0;
            statusText.text = device + $"\nIMU start returned {result}.";
            refreshAt = Time.unscaledTime + 0.5f;
        }

        private void Update()
        {
            if (!requested || Time.unscaledTime < refreshAt) return;
            refreshAt = Time.unscaledTime + 0.1f;
            statusText.text = manager.IsSdkReady && manager.TryGetImuSample(out var sample)
                ? $"{device}\nAcceleration {sample.Acceleration:F2}\nAngular velocity {sample.AngularVelocity:F2}\nMagnetic field {sample.MagneticField:F2}"
                : device + "\nWaiting for IMU data...";
        }

        private void StopImu()
        {
            if (!requested) return;
            requested = false;
            if (manager != null) manager.StopImu();
            statusText.text = device + "\nIMU stopped.";
        }

        private void OnDisable() => StopImu();
        private void OnApplicationPause(bool paused)
        {
            if (paused) StopImu();
        }
    }
}
