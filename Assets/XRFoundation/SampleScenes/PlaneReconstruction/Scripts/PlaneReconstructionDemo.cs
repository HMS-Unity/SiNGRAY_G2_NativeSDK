using Microsoft.MixedReality.Toolkit.UI;
using Singray.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Singray.Foundation.SampleScenes
{
    /// <summary>ToF reconstruction viewer for standalone and Hub scenes. Use one instance in an XR scene.</summary>
    [DisallowMultipleComponent]
    public sealed class PlaneReconstructionDemo : MonoBehaviour, ISdkSampleLifecycle
    {
        [SerializeField] private MeshFilter overlay;
        [SerializeField] private TMP_Text status, stats, horizontal, vertical, inclined;
        [SerializeField] private ButtonConfigHelper scanButton, fillButton, visibilityButton;

        private readonly PlaneScanner scanner = new PlaneScanner();
        private PlaneGeometry geometry;
        private Mesh mesh;
        private bool filled = true, visible = true, paused;
        private int frames;
        private float sampleStart, fps, nextLog;
        private string lastStatus;
        private bool geometryPending;

        private static bool IsBundledSampleScene()
        {
            if (SceneManager.sceneCount != 1) return false;
            string path = SceneManager.GetActiveScene().path;
            return path == "Assets/XRFoundation/SampleScenes/SDKSampleHub/Scenes/SDKSamples.unity" ||
                path == "Assets/XRFoundation/SampleScenes/PlaneReconstruction/Scenes/PlaneDetectionDemo.unity";
        }

        private void Awake()
        {
            scanner.ExclusiveSampleScene = IsBundledSampleScene;
            foreach (var button in GetComponentsInChildren<Interactable>(true))
                MrtkClickGate.Install(button);
        }

        private void OnEnable()
        {
            scanner.Suspend(paused);
            sampleStart = Time.realtimeSinceStartup;
            frames = 0;
            Refresh();
        }

        public void ToggleScan()
        {
            if (!isActiveAndEnabled) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            scanner.Request(!scanner.Requested);
            if (!scanner.Requested) ClearGeometry();
            nextLog = Time.realtimeSinceStartup + 5f;
            Refresh();
#else
            status.text = "G2 required";
#endif
        }

        public void ToggleFill()
        {
            filled = !filled;
            Draw();
            Refresh();
        }

        public void ToggleVisibility()
        {
            visible = !visible;
            overlay.gameObject.SetActive(visible);
            Refresh();
        }

        private void Update()
        {
            float now = Time.realtimeSinceStartup;
            // Keep native snapshot read/parsing and rebuilding the corresponding Unity mesh on separate frames.
            if (geometryPending)
            {
                geometryPending = false;
                Draw();
            }
            else geometryPending = scanner.Tick(now);
            if (mesh != null && !scanner.Running) ClearGeometry();
            if (scanner.Status != lastStatus) Refresh();

            frames++;
            if (now - sampleStart >= 1f)
            {
                fps = frames / (now - sampleStart);
                frames = 0;
                sampleStart = now;
                stats.SetText("{0:0} FPS", fps);
            }
            if (scanner.Running && now >= nextLog)
            {
                nextLog = now + 5f;
                Debug.Log($"[PLANE] state={scanner.Status} reads={scanner.Reads} changes={scanner.Changes} " +
                    $"rejected={scanner.Rejected} skipped={scanner.Current?.SkippedCount ?? 0} " +
                    $"horizontal={geometry?.Horizontal ?? 0} vertical={geometry?.Vertical ?? 0} " +
                    $"inclined={geometry?.Inclined ?? 0} vertices={mesh?.vertexCount ?? 0} fps={fps:F1}");
            }
        }

        private void Draw()
        {
            if (scanner.Current == null) return;
            if (mesh == null)
            {
                mesh = new Mesh { name = "Reconstructed planes", indexFormat = IndexFormat.UInt32 };
                mesh.MarkDynamic();
                overlay.sharedMesh = mesh;
                geometry = new PlaneGeometry();
            }
            geometry.Build(scanner.Current, mesh, filled);
            UpdateCounts();
        }

        private void UpdateCounts()
        {
            horizontal.SetText("Horizontal   {0}", geometry?.Horizontal ?? 0);
            vertical.SetText("Vertical   {0}", geometry?.Vertical ?? 0);
            inclined.SetText("Sloped   {0}", geometry?.Inclined ?? 0);
        }

        private void Refresh()
        {
            lastStatus = scanner.Status;
            status.text = lastStatus;
            scanButton.MainLabelText = scanner.Requested ? "Stop scan" : "Start scan";
            fillButton.MainLabelText = filled ? "Outlines" : "Fill planes";
            visibilityButton.MainLabelText = visible ? "Hide planes" : "Show planes";
            UpdateCounts();
        }

        private void ClearGeometry()
        {
            geometryPending = false;
            if (mesh == null) return;
            overlay.sharedMesh = null;
            Destroy(mesh);
            mesh = null;
            geometry = null;
            UpdateCounts();
        }

        private void OnApplicationPause(bool value)
        {
            paused = value;
            scanner.Suspend(value);
            if (!scanner.Running) ClearGeometry();
        }

        private void OnDisable() => ShutdownSample();

        public void ShutdownSample()
        {
            scanner.Request(false);
            ClearGeometry();
        }

        private void OnApplicationQuit()
        {
            PlaneScanner.Quitting = true;
            scanner.Request(false);
        }
    }
}
