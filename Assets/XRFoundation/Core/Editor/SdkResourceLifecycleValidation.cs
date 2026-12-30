using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Singray.Foundation.SampleScenes;
using Singray.G2;
using UnityEditor;
using UnityEditor.Build.Player;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace Singray.Foundation
{
    // Explicitly invoked only. Uses a preview scene; never opens or saves customer/sample scenes.
    public static class SdkResourceLifecycleValidation
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static int checks;

        [MenuItem("Singray/Validation/Resource Lifecycle %&F9")]
        public static void Run()
        {
            const string output = "Builds/ResourceLifecycle";
            Directory.CreateDirectory(output);
            checks = 0;
            Scene scene = EditorSceneManager.NewPreviewScene();
            GameObject root = new GameObject("Resource lifecycle validation");
            root.SetActive(false);
            SceneManager.MoveGameObjectToScene(root, scene);
            try
            {
                CheckPointBuffer(root, output);
                CheckRgbTexture();
                CheckFisheyes(root);
                CheckMeshWait(root);
                CheckScreenshotGate(root);
                var result = PlayerBuildInterface.CompilePlayerScripts(new ScriptCompilationSettings
                {
                    target = BuildTarget.Android,
                    group = BuildTargetGroup.Android,
                    options = ScriptCompilationOptions.None
                }, output + "/AndroidScripts");
                Require(result.assemblies != null && result.assemblies.Count > 0,
                    "Android script compilation produced no assemblies.");
                string report = $"PASS: {checks} resource lifecycle checks; Android script compilation: {result.assemblies.Count} assemblies.\n" +
                    "Editor checks cover bounded point buffering and writer cleanup, RGB texture replacement/stop, " +
                    "four-channel fisheye routing, nonblocking mesh wait/timeout, and screenshot fresh-frame/timeout gates.\n" +
                    "G2 native streams, rendering, file capture and device lifecycle still require hardware testing.\n";
                File.WriteAllText(output + "/validation.txt", report);
                Debug.Log(report);
            }
            catch (Exception error)
            {
                File.WriteAllText(output + "/validation.txt", "FAIL: " + error);
                Debug.LogException(error);
                throw;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                UnityEngine.Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static bool ReadFisheye(int index, IntPtr pixels, int width, int height, ref double timestamp)
        {
            timestamp = 100 + index;
            return true;
        }

        private static void CheckFisheyes(GameObject root)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var streams = new[] { SingrayG2SensorStream.Fisheye0, SingrayG2SensorStream.Fisheye1,
                SingrayG2SensorStream.Fisheye2, SingrayG2SensorStream.Fisheye3 };
            var types = new[] { XvCameraStreamType.LeftStereoCameraStream, XvCameraStreamType.RightStereoCameraStream,
                XvCameraStreamType.Fisheye2, XvCameraStreamType.Fisheye3 };
            Require((int)streams[0] == 3 && (int)streams[1] == 4 && (int)SingrayG2SensorStream.ComputeCamera == 5 &&
                streams[0] == SingrayG2SensorStream.LeftTrackingCamera && streams[1] == SingrayG2SensorStream.RightTrackingCamera,
                "Legacy stream IDs changed.");
            var assembly = typeof(XvCameraManager).Assembly;
            var native = assembly.GetType("Singray.Foundation.XvStereoNative", true);
            var adapter = typeof(SingrayG2Manager).Assembly.GetType("Singray.G2.SingrayG2NativeBackend", true);
            var mapping = adapter.GetMethod("ToVendorStream", flags);
            var manager = root.AddComponent<XvCameraManager>();
            var demo = root.AddComponent<CameraDemo>();
            Set(demo, "cameManager", manager);
            var saved = new Dictionary<FieldInfo, object>();
            void Mock(string name, Delegate value)
            {
                var field = native.GetField(name, flags);
                saved.Add(field, field.GetValue(null));
                field.SetValue(null, value);
            }

            int starts = 0, stops = 0, count = 4;
            var frames = new Dictionary<SingrayG2SensorStream, double>();
            Action<SingrayG2SensorStream, SingrayG2CameraFrame> receive = (stream, frame) =>
                frames.Add(stream, frame.Timestamp);
            var backend = (IDisposable)Activator.CreateInstance(adapter, new object[] { root.transform });
            try
            {
                adapter.GetEvent("CameraFrameArrived").AddEventHandler(backend, receive);
                Mock("Ready", (Func<bool>)(() => true));
                Mock("Start", (Action)(() => starts++));
                Mock("Stop", (Action)(() => stops++));
                Mock("CameraCount", (Func<int>)(() => count));
                Mock("Width", (Func<int>)(() => 4));
                Mock("Height", (Func<int>)(() => 2));
                Mock("Read", Delegate.CreateDelegate(native.GetField("Read", flags).FieldType,
                    typeof(SdkResourceLifecycleValidation).GetMethod("ReadFisheye", flags)));
                demo.StartLeftStereoCamera();
                demo.StartRightStereoCamera();
                demo.StartFisheyeCamera2();
                demo.StartFisheyeCamera2();
                demo.StartFisheyeCamera3();
                Call(manager, "Update");
                Require(starts == 1 && frames.Count == 4, "Expected one hardware start and four frame events.");
                for (int i = 0; i < 4; i++)
                {
                    Require((XvCameraStreamType)mapping.Invoke(null, new object[] { streams[i] }) == types[i] &&
                        manager.IsOn(types[i]) && frames[streams[i]] == 100 + i, "Fisheye routing failed for " + i);
                }
                demo.StopFisheyeCamera2();
                Require(!manager.IsOn(types[2]) && manager.IsOn(types[0]) && manager.IsOn(types[1]) &&
                    manager.IsOn(types[3]) && stops == 0, "Single-channel stop interrupted other readers.");
                demo.StartFisheyeCamera2();
                Require(manager.IsOn(types[2]) && starts == 1, "Restart interrupted the shared stream.");
                Call(demo, "OnDisable");
                Require(stops == 1 && Array.TrueForAll(types, type => !manager.IsOn(type)), "Viewer leaked a reader.");
                count = 2;
                demo.StartLeftStereoCamera();
                demo.StartFisheyeCamera2();
                demo.StartFisheyeCamera3();
                Require(manager.IsOn(types[0]) && !manager.IsOn(types[2]) && !manager.IsOn(types[3]),
                    "Two-camera device accepted an unavailable index.");
            }
            finally
            {
                Call(demo, "OnDisable");
                backend.Dispose();
                foreach (var pair in saved) pair.Key.SetValue(null, pair.Value);
            }

            var simType = adapter.Assembly.GetType("Singray.G2.SingrayG2SimulationBackend", true);
            using (var sim = (IDisposable)Activator.CreateInstance(simType))
            {
                frames.Clear();
                simType.GetEvent("CameraFrameArrived").AddEventHandler(sim, receive);
                foreach (var stream in streams) simType.GetMethod("StartSensor").Invoke(sim, new object[] { stream });
                simType.GetMethod("StartSensor").Invoke(sim, new object[] { SingrayG2SensorStream.LeftTrackingCamera });
                simType.GetMethod("Tick").Invoke(sim, new object[] { 1.0 });
                Require(frames.Count == 4, "Simulation duplicated a legacy alias.");
                frames.Clear();
                simType.GetMethod("StopSensor").Invoke(sim, new object[] { SingrayG2SensorStream.RightTrackingCamera });
                simType.GetMethod("Tick").Invoke(sim, new object[] { 2.0 });
                Require(frames.Count == 3 && !frames.ContainsKey(streams[1]), "Simulation ignored legacy stop.");
            }
        }

        private static void CheckPointBuffer(GameObject root, string output)
        {
            var cloud = root.AddComponent<XvParticlesCloudPoint>();
            cloud.ps = root.AddComponent<ParticleSystem>();
            var samples = new Vector3[5000];
            for (int frame = 0; frame < 200; frame++)
            {
                for (int i = 0; i < samples.Length; i++) samples[i] = new Vector3(frame, i, 1);
                cloud.StartDraw(samples);
                int count = Get<List<Vector3>>(cloud, "t_FilterVec").Count;
                if (count > 131072) throw new Exception("Point buffer grew beyond its cap.");
            }
            var buffered = Get<List<Vector3>>(cloud, "t_FilterVec");
            int first = Get<int>(cloud, "bufferStart");
            Require(buffered.Count == 131072 && buffered[(first + buffered.Count - 1) % buffered.Count].x == 199
                && buffered[first].x == 68 && buffered[first].y == 4640,
                "Point buffer must retain recent samples at a fixed cap.");
            cloud.ClearPointCloud();
            Require(buffered.Count == 0 && Get<List<Vector3>>(cloud, "FilterVec").Count == 0,
                "Point clear must discard pending samples.");
            cloud.StartDraw(new[] { Vector3.one });
            Set(cloud, "_saveFolder", Path.GetFullPath(output));
            cloud.savePointCloud();
            var writer = Get<StreamWriter>(cloud, "_currentWriter");
            Require(writer != null && buffered.Count == 0, "Point save must drain buffered data.");
            Call(cloud, "OnDisable");
            Require(Get<StreamWriter>(cloud, "_currentWriter") == null, "Disable must release the ASC writer.");
            bool disposed = false;
            try { writer.WriteLine("must not write"); } catch (ObjectDisposedException) { disposed = true; }
            Require(disposed, "ASC writer remained open after disable.");
        }

        private static void CheckRgbTexture()
        {
            var rgb = new XvARCamera(new XvARCameraParameter(), null);
            try
            {
                Call(rgb, "EnsureTexture", 16, 8);
                var first = Get<Texture2D>(rgb, "tex");
                Call(rgb, "EnsureTexture", 16, 8);
                Require(Get<Texture2D>(rgb, "tex") == first, "Unchanged RGB size must reuse its texture.");
                Call(rgb, "EnsureTexture", 8, 4);
                Require(first == null, "Replaced RGB texture was not released.");
                var buffer = Get<System.Runtime.InteropServices.SafeHandle>(rgb, "pixels");
                Require(!buffer.IsInvalid && Get<int>(buffer, "Length") == 8 * 4 * 4, "RGB byte buffer size mismatch.");
                for (int i = 0; i < 40; i++) Call(rgb, "EnsureTexture", 8 + i % 2, 4);
                Require(buffer.IsClosed, "Old RGB buffer was not released on resize.");
                var lastBuffer = Get<System.Runtime.InteropServices.SafeHandle>(rgb, "pixels");
                var last = Get<Texture2D>(rgb, "tex");
                rgb.needOpenCamera = true;
                rgb.StopCapture(); // isOpen is false: no device/native call.
                Require(last == null && lastBuffer.IsClosed && Get<object>(rgb, "pixels") == null && !rgb.needOpenCamera,
                    "RGB stop must release buffers and cancel a pending start.");
                Call(rgb, "EnsureTexture", 16, 8);
                Require(Get<Texture2D>(rgb, "tex") != null, "RGB buffers must be recreatable after stop.");
            }
            finally { rgb.StopCapture(); }
        }

        private static void CheckMeshWait(GameObject root)
        {
            var mesh = root.AddComponent<XvSpatialMeshManager>();
            var wait = (IEnumerator)Call(mesh, "StartDetectionWhenReady", Time.realtimeSinceStartup + 10f);
            Require(wait.MoveNext() && wait.MoveNext() && wait.Current == null && !mesh.IsDetecting,
                "Unready mesh startup must yield rather than block or report detecting.");
            ((IDisposable)wait).Dispose();
            mesh.StopMeshDetection();
            Require(!mesh.IsDetecting && Get<Coroutine>(mesh, "startRoutine") == null,
                "Mesh cancellation must leave no pending startup.");
            var timeout = (IEnumerator)Call(mesh, "StartDetectionWhenReady", Time.realtimeSinceStartup - 1f);
            Require(timeout.MoveNext() && !timeout.MoveNext() && !mesh.IsDetecting,
                "Mesh readiness timeout must exit without starting detection.");
        }

        private static void CheckScreenshotGate(GameObject root)
        {
            // Keep components inactive so their device/recorder Awake/Start paths never run.
            var capture = root.AddComponent<XvMRVideoCaptureManager>();
            var recorder = root.AddComponent<XvMediaRecorderManager>();
            Set(capture, "hasFrame", true);
            Set(capture, "<FrameSequence>k__BackingField", 5UL);
            var wait = (IEnumerator)Call(recorder, "CaptureScreenshotWhenReady", capture, 5UL,
                Time.realtimeSinceStartup + 10f);
            Require(wait.MoveNext() && wait.MoveNext() && wait.Current == null,
                "A stale frame must not satisfy a new photo request.");
            Set(capture, "<FrameSequence>k__BackingField", 6UL);
            Require(wait.MoveNext() && wait.Current is WaitForEndOfFrame,
                "Fresh camera data must wait for compositing before JPG capture.");
            int callbacks = 0;
            UnityAction<string> failure = path => { callbacks++; Require(path == null, "Failed photo returned a path."); };
            Set(recorder, "pendingScreenshotCallback", failure);
            Set(capture, "hasFrame", false);
            Require(!wait.MoveNext() && callbacks == 1,
                "Capture stopped before rendering must fail without starting JPG.");
            Set(recorder, "pendingScreenshotCallback", failure);
            var timeout = (IEnumerator)Call(recorder, "CaptureScreenshotWhenReady", capture, 6UL,
                Time.realtimeSinceStartup - 1f);
            Require(timeout.MoveNext() && !timeout.MoveNext() && callbacks == 2 && !recorder.IsTakingScreenshots(),
                "Photo timeout must notify once and clear pending state.");
            Call(capture, "onFrameArrived", new cameraData());
            Require(!capture.HasFrame, "An empty camera event must not be accepted as a real frame.");
        }

        private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, Private).GetValue(target);
        private static void Set(object target, string field, object value) => target.GetType().GetField(field, Private).SetValue(target, value);
        private static object Call(object target, string method, params object[] args) => target.GetType().GetMethod(method, Private).Invoke(target, args);
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }
    }
}
