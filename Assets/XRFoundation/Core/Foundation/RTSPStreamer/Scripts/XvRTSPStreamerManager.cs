using System;
using System.Collections;
using System.Runtime.InteropServices;
using UnityEngine;
using Singray.utils;

namespace Singray.Foundation
{
    /// <summary>
    /// Streams the mixed-reality output over RTSP. The SDK does not request audio capture.
    /// The Android backend supplies the local rtsp://host:8554/stream/0 endpoint.
    /// </summary>
    public sealed class XvRTSPStreamerManager : MonoBehaviour
    {
        private XvRTSPStreamerManager() { }

        [SerializeField]
        private XvMRVideoCaptureManager xvMRVideoCaptureManager;
        public XvMRVideoCaptureManager XvMRVideoCaptureManager
        {

            get
            {

                if (xvMRVideoCaptureManager == null)
                {
                    xvMRVideoCaptureManager = FindObjectOfType<XvMRVideoCaptureManager>();
                }

                if (xvMRVideoCaptureManager == null)
                {
                    GameObject newObj = Instantiate(Resources.Load<GameObject>("XvMRVideoCaptureManager"));
                    xvMRVideoCaptureManager = newObj.GetComponent<XvMRVideoCaptureManager>();
                    newObj.name = "XvMRVideoCaptureManager";
                }

                return xvMRVideoCaptureManager;
            }
        }

        public bool autoStreaming;
        // Request/resource ownership, not confirmation of receiver playback.
        private bool nativeRunning;
        private bool nativeCleanupPending;
        private bool renderInitPending;
        private Coroutine nativeStartRoutine;
        private AndroidJavaObject nativeEncoder;
        private AndroidJavaObject encoderBeforeInit;
        private bool isStreeaming;
        // The vendor render callbacks and Android interface are process-wide.
        private static XvRTSPStreamerManager owner;
        private static XvRTSPStreamerManager initializedOwner;
        private bool screenService;
        private bool boundService;
        private bool awaitingServiceActivation;
        internal string Endpoint { get; private set; }
        internal bool EncoderRunning => nativeRunning && Endpoint != null;
        internal bool StartPending => nativeStartRoutine != null;

        internal void UseCapture(XvMRVideoCaptureManager capture)
        {
            if (isStreeaming || nativeCleanupPending) throw new InvalidOperationException("Stop RTSP before changing the source.");
            xvMRVideoCaptureManager = capture;
        }
        private Coroutine pluginRoutine;
        public bool IsStreeaming => isStreeaming;
        private static int renderInit = 0x2;
        private static int renderDraw = 0x4;

        private const string dllName = "WifiDisplayPlugin";
        [DllImport(dllName)]
        private static extern void SetCameraTextureFromUnity(System.IntPtr texture, int width, int height);

        [DllImport(dllName)]
        private static extern IntPtr GetRenderEventFunc();

        private AndroidJavaObject interfaceObject;

        private RenderTexture wifiCameraRenderTexture = null;

        private AndroidJavaObject InterfaceObject
        {
            get
            {
                if (interfaceObject != null) return interfaceObject;
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var bridge = new AndroidJavaClass("com.xv.wifidisply.UnityInterface"))
                {
                    if (activity == null) throw new InvalidOperationException("RTSP needs an Android activity.");
                    interfaceObject = bridge.CallStatic<AndroidJavaObject>("getInstance", activity);
                }
                return interfaceObject ?? throw new InvalidOperationException("RTSP interface is unavailable.");
            }
        }

        private void OnEnable()
        {
            if (autoStreaming) Invoke(nameof(StartRtspStreaming), 5f);
        }

        private string CheckBackend()
        {
            var bridge = InterfaceObject;
            screenService = bridge.GetStatic<bool>("USE_PUSH_SERVICE");
            // The vendor caches rtsp_url in nativeInit. Refresh the address on each
            // request without replacing an initialized GL renderer after an IP change.
            string address;
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var network = new AndroidJavaClass("com.xv.wifidisply.NetworkUtil"))
                address = network.CallStatic<string>("getWifiIpAddress", activity);
            if (!System.Net.IPAddress.TryParse(address, out var ip) || ip.Equals(System.Net.IPAddress.Any) ||
                ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                throw new InvalidOperationException("RTSP requires a local IPv4 address.");
            if (screenService)
            {
                // UnityInterface is a singleton. nativeRelease unbinds but leaves
                // mScreenWrap in place, so startScreenService alone cannot rebind it.
                using (var service = bridge.Get<AndroidJavaObject>("mScreenWrap"))
                {
                    if (service == null) { bridge.Call("startScreenService"); boundService = true; }
                    // The Java proxy guards live bindings. A previous attempt can fail or disconnect.
                    else if (!service.Call<bool>("IsConnected"))
                    {
                        service.Call("Bind");
                        boundService = true;
                    }
                }
            }
            else
            {
                using (var encoder = bridge.Get<AndroidJavaObject>("unitOnlyCamera"))
                    if (encoder != null && encoder.Call<bool>("isStreaming"))
                        throw new InvalidOperationException("RTSP native encoder is already in use.");
            }
            return $"rtsp://{ip}:8554/stream/0";
        }

        private void PrepareBackend()
        {
            // Check the connected service before touching process-wide render state.
            if (screenService && InterfaceObject.Call<bool>("isRtspStreaming"))
                throw new InvalidOperationException("The screen service is already streaming.");
            bool initialize = initializedOwner != this;
            if (initialize) InterfaceObject.Call("nativeInit");
            try { CreateTextureAndPassToPlugin(initialize); }
            catch
            {
                if (initialize)
                {
                    initializedOwner = null;
                    boundService = false;
                    InterfaceObject.Call("nativeRelease");
                }
                throw;
            }
            initializedOwner = this;
            if (pluginRoutine == null) pluginRoutine = StartCoroutine(CallPluginAtEndOfFrames());
            Debug.Log($"[RTSP] preparing backend={(screenService ? "ScreenService" : "UnityOnlyImage")} output={wifiCameraRenderTexture.width}x{wifiCameraRenderTexture.height}", this);
        }

        private void OnDisable()
        {
            CancelInvoke();
            try { StopRtspStreaming(); }
            finally
            {
                if (pluginRoutine != null) StopCoroutine(pluginRoutine);
                pluginRoutine = null;
                // A failed native stop must keep the borrowed texture alive for retry.
                if (!nativeCleanupPending && wifiCameraRenderTexture != null) ReleaseOutput();
            }
        }

        private void ReleaseOutput()
        {
            if (xvMRVideoCaptureManager != null) xvMRVideoCaptureManager.ReleaseOutput(this);
            wifiCameraRenderTexture = null;
        }

        private void CreateTextureAndPassToPlugin(bool initializeRender = false)
        {
            if (initializeRender && !screenService)
            {
                using (var encoder = GetVideoBackend())
                {
                    if (encoder.Call<bool>("isStreaming"))
                        throw new InvalidOperationException("RTSP native encoder is already in use.");
                    encoderBeforeInit?.Dispose();
                    encoderBeforeInit = encoder.Get<AndroidJavaObject>("videoEncoder");
                }
            }
            XvMRVideoCaptureManager.RetainOutput(this);
            wifiCameraRenderTexture = XvMRVideoCaptureManager.CameraRenderTexture;
            MyDebugTool.Log(wifiCameraRenderTexture.width + "     height:" + wifiCameraRenderTexture.height);
            var pointer = wifiCameraRenderTexture.GetNativeTexturePtr();
            if (pointer == IntPtr.Zero) throw new InvalidOperationException("RTSP output texture is not created.");
            SetCameraTextureFromUnity(pointer, wifiCameraRenderTexture.width, wifiCameraRenderTexture.height);

            if (initializeRender)
            {
                renderInitPending = !screenService;
                GL.IssuePluginEvent(GetRenderEventFunc(), renderInit);
            }
            MyDebugTool.Log(initializeRender ? "RTSP texture bound; render initialization queued." : "RTSP texture rebound without encoder reinitialization.");

        }

        private IEnumerator CallPluginAtEndOfFrames()
        {
            var endOfFrame = new WaitForEndOfFrame();
            var renderEvent = GetRenderEventFunc();
            while (true)
            {
                yield return endOfFrame;
                if (nativeRunning && wifiCameraRenderTexture != null && xvMRVideoCaptureManager != null &&
                    xvMRVideoCaptureManager.HasFrame)
                    GL.IssuePluginEvent(renderEvent, renderDraw);
            }
        }

        /// <summary>
        /// Requests video-only streaming. IsStreeaming includes startup and retained
        /// ownership after a stop failure; it does not confirm receiver playback.
        /// </summary>
        public void StartRtspStreaming()
        {
            CancelInvoke(nameof(StartRtspStreaming));
            if (!isActiveAndEnabled) return;
            if (isStreeaming || nativeCleanupPending)
            {
                MyDebugTool.LogWarning("RTSP is starting, running, or awaiting successful stop.");
                return;
            }
            if (owner != null && owner != this)
                throw new InvalidOperationException("Another RTSP source is already active.");
            owner = this;
            isStreeaming = true;
            try
            {
                bool android = Application.platform == RuntimePlatform.Android;
                string url = android ? CheckBackend() : null;
                var capture = XvMRVideoCaptureManager;
                ulong previousFrame = capture.FrameSequence;
                capture.AcquireCapture(this);
                if (android) nativeStartRoutine = StartCoroutine(BeginVideoOnlyStream(previousFrame, url));
            }
            catch
            {
                StopRtspStreaming();
                throw;
            }
        }

        // Compatibility with the bundled UnityOnlyImage backend is intentionally isolated
        // here. Recheck these private fields when upgrading xvxrlib-release.aar.
        private AndroidJavaObject GetVideoBackend()
        {
            var encoder = InterfaceObject.Get<AndroidJavaObject>("unitOnlyCamera");
            if (encoder == null) throw new InvalidOperationException("RTSP UnityOnlyImage backend is unavailable.");
            return encoder;
        }

        private bool IsRenderInitialized()
        {
            if (!renderInitPending) return true;
            using (var encoder = GetVideoBackend())
            using (var video = encoder.Get<AndroidJavaObject>("videoEncoder"))
            using (var gl = encoder.Call<AndroidJavaObject>("getGlInterface"))
            {
                if (video == null || gl == null || !gl.Get<bool>("initialized")) return false;
                if (encoderBeforeInit != null &&
                    AndroidJNI.IsSameObject(video.GetRawObject(), encoderBeforeInit.GetRawObject())) return false;
            }
            // init() publishes a new video encoder after initializing its shared GL context.
            encoderBeforeInit?.Dispose();
            encoderBeforeInit = null;
            renderInitPending = false;
            return true;
        }

        private IEnumerator BeginVideoOnlyStream(ulong previousFrame, string url)
        {
            // Always yield once so the routine handle is assigned before completion/cancel.
            yield return null;
            float deadline = Time.realtimeSinceStartup + 10f;
            bool prepared = false;
            var delay = new WaitForSecondsRealtime(0.1f);
            while (isStreeaming && isActiveAndEnabled)
            {
                bool ready;
                try
                {
                    bool fresh = xvMRVideoCaptureManager.HasFrame && xvMRVideoCaptureManager.FrameSequence != previousFrame;
                    bool available = fresh && (!screenService || ServiceConnected());
                    ready = available && prepared && (screenService || IsRenderInitialized());
                    if (available && !prepared)
                    {
                        PrepareBackend();
                        prepared = true;
                    }
                }
                catch (Exception error) { FailStart(error); yield break; }
                if (ready) break;
                if (Time.realtimeSinceStartup >= deadline)
                {
                    FailStart(new TimeoutException("RTSP timed out waiting for a fresh frame and the video backend."));
                    yield break;
                }
                yield return delay;
            }
            if (!isStreeaming || !isActiveAndEnabled) yield break;
            try { StartNativeVideoOnly(url); }
            catch (Exception error) { FailStart(error); yield break; }
            if (screenService)
            {
                // A successful start request can precede the binder's active state.
                deadline = Time.realtimeSinceStartup + 3f;
                while (true)
                {
                    bool running;
                    try { running = InterfaceObject.Call<bool>("isRtspStreaming"); }
                    catch (Exception error) { FailStart(error); yield break; }
                    if (running) { awaitingServiceActivation = false; break; }
                    if (Time.realtimeSinceStartup >= deadline)
                    {
                        FailStart(new TimeoutException("RTSP service did not confirm streaming."));
                        yield break;
                    }
                    yield return delay;
                }
            }
            nativeStartRoutine = null;
            Endpoint = url;
            Debug.Log($"[RTSP] backend active url={url} frame={xvMRVideoCaptureManager.FrameSequence}", this);
        }

        private bool ServiceConnected()
        {
            // Avoid entering the Java retry/sleep loop before Android has bound the service.
            using (var service = InterfaceObject.Get<AndroidJavaObject>("mScreenWrap"))
                return service != null && service.Call<bool>("IsConnected");
        }

        private void StartNativeVideoOnly(string url)
        {
            InterfaceObject.Call("setUseDLNA", false);
            if (screenService)
            {
                if (InterfaceObject.Call<bool>("isRtspStreaming"))
                    throw new InvalidOperationException("The screen service is already streaming.");
                nativeCleanupPending = true;
                // The SDK spells these methods Steam. The explicit size avoids a deferred start.
                InterfaceObject.Call("startRtspSteam", wifiCameraRenderTexture.width, wifiCameraRenderTexture.height);
                if (!InterfaceObject.Get<bool>("isRtspStreaming"))
                    throw new InvalidOperationException("The screen service rejected the shared texture or stream.");
                awaitingServiceActivation = true;
            }
            else StartEncoder(url);
            nativeRunning = true;
        }

        private void StartEncoder(string url)
        {
            // These JNI calls execute synchronously on the Unity caller thread. No UI-thread
            // startup is posted behind a failed call or left pending after component disable.
            nativeEncoder = GetVideoBackend();
            if (nativeEncoder.Call<bool>("isStreaming") || nativeEncoder.Get<bool>("audioInitialized"))
            {
                nativeEncoder.Dispose(); nativeEncoder = null;
                throw new InvalidOperationException("RTSP backend is already in use or was prepared with audio.");
            }
            using (var client = nativeEncoder.Get<AndroidJavaObject>("rtspClient"))
            {
                if (client == null) throw new InvalidOperationException("RTSP client is unavailable.");
                client.Call("setOnlyVideo", true);
            }
            // prepareVideo may allocate a codec even when preparation subsequently fails.
            nativeCleanupPending = true;
            if (!nativeEncoder.Call<bool>("prepareVideo"))
                throw new InvalidOperationException("RTSP video encoder preparation failed.");
            nativeEncoder.Call("resetSentVideoFrames");
            nativeEncoder.Call("resetDroppedVideoFrames");
            nativeEncoder.Call("startStream", url);
            if (!nativeEncoder.Call<bool>("isStreaming"))
                throw new InvalidOperationException("RTSP video encoder did not start.");
            InterfaceObject.Set("isStreaming", true);

        }

        private void FailStart(Exception error)
        {
            nativeStartRoutine = null;
            try { StopRtspStreaming(); }
            catch (Exception stopError)
            {
                Debug.LogException(new AggregateException("RTSP startup and rollback failed; resources retained for StopRtspStreaming retry.", error, stopError), this);
                return;
            }
            Debug.LogException(error, this);
        }

        /// <summary>
        /// Stops video streaming. If native cleanup throws, ownership is retained for retry.
        /// </summary>
        public void StopRtspStreaming()
        {
            CancelInvoke(nameof(StartRtspStreaming));
            if (nativeStartRoutine != null) StopCoroutine(nativeStartRoutine);
            nativeStartRoutine = null;
            nativeRunning = false;
            if (pluginRoutine != null) StopCoroutine(pluginRoutine);
            pluginRoutine = null;
            if (nativeCleanupPending && screenService)
            {
                InterfaceObject.Call("stopRtspSteam");
                // The bridge skips StopSteam while a start is accepted but not yet active.
                // A normal stop clears the Java flag before issuing its close command.
                if (owner == this && awaitingServiceActivation && InterfaceObject.Get<bool>("isRtspStreaming"))
                {
                    using (var service = InterfaceObject.Get<AndroidJavaObject>("mScreenWrap"))
                    {
                        if (service != null && service.Call<bool>("IsConnected"))
                        {
                            if (!service.Call<bool>("StopSteam"))
                                throw new InvalidOperationException("RTSP pending start cancellation failed.");
                            InterfaceObject.Set("isRtspStreaming", false);
                        }
                    }
                }
                if (InterfaceObject.Call<bool>("isRtspStreaming"))
                    throw new InvalidOperationException("RTSP screen service has not stopped.");
                awaitingServiceActivation = false;
                nativeCleanupPending = false;
            }
            if (nativeCleanupPending)
            {
                // Do not use tvStopClicked or audio capture: this manager owns video only.
                InterfaceObject.Set("isStreaming", false);
                if (nativeEncoder == null) throw new InvalidOperationException("RTSP cleanup lost its encoder reference.");
                // Always stop, even when the native streaming flag is already false:
                // it is cleared before the bundled stopStream completes codec/GL teardown.
                nativeEncoder.Call("stopStream");
                if (nativeEncoder.Call<bool>("isStreaming"))
                    throw new InvalidOperationException("RTSP native encoder is still streaming.");
                nativeCleanupPending = false;
            }
            nativeEncoder?.Dispose();
            nativeEncoder = null;
            if (isStreeaming && xvMRVideoCaptureManager != null)
                xvMRVideoCaptureManager.ReleaseCapture(this, true);
            isStreeaming = false;
            if (owner == this)
            {
                owner = null;
                Debug.Log("[RTSP] stopped and released camera ownership", this);
            }
            Endpoint = null;
            ReleaseOutput();
        }

        private void OnDestroy()
        {
            try
            {
                if (nativeCleanupPending) StopRtspStreaming();
                if (owner == null && interfaceObject != null)
                {
                    if (initializedOwner == this) interfaceObject.Call("nativeRelease");
                    else if (boundService && initializedOwner == null)
                    {
                        using (var service = interfaceObject.Get<AndroidJavaObject>("mScreenWrap"))
                            service?.Call("Unbind");
                    }
                }
            }
            finally
            {
                encoderBeforeInit?.Dispose();
                interfaceObject?.Dispose();
                if (initializedOwner == this) initializedOwner = null;
            }
        }
    }
}
