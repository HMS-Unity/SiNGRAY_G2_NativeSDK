using AOT;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Events;
using Debug = UnityEngine.Debug;

namespace Singray.Foundation
{
    /// <summary>AprilTag/QR recognition with shared native sessions and main-thread results.</summary>
    public sealed class XvTagRecognizerManager : MonoBehaviour
    {
        private XvTagRecognizerManager() { }
        [SerializeField] private XvCameraManager xvCameraManager;
        public XvCameraManager XvCameraManager
        {
            get
            {
                if (xvCameraManager == null) xvCameraManager = FindFirstObjectByType<XvCameraManager>();
                if (xvCameraManager == null) xvCameraManager = new GameObject("XvCameraManager").AddComponent<XvCameraManager>();
                return xvCameraManager;
            }
        }
        private string tagGroupName = "36h11";
        public string TagGroupName
        {
            get => tagGroupName;
            set
            {
                if (string.IsNullOrEmpty(value) || value == tagGroupName) return;
                if (session != null && session.Owners.Count > 1)
                { Debug.LogWarning("[TAG-LIFE] Family change refused while another manager shares this detector."); return; }
                if (currentRecognizerMode != RecognizerMode.None) StartConfigured(currentRecognizerMode, value);
                else tagGroupName = value;
            }
        }
        [SerializeField, Tooltip("Physical tag size in meters")] private double size = 0.16f;
        public double Size
        {
            get => size;
            set
            {
                if (!XvAprilTag.ValidSize(value)) { Debug.LogWarning("[TAG-LIFE] Invalid tag size ignored."); return; }
                if (size == value) return;
                if (session != null && session.Owners.Count > 1)
                { Debug.LogWarning("[TAG-LIFE] Size change refused while another manager shares this detector."); return; }
                size = value;
                if (currentRecognizerMode != RecognizerMode.None) StartConfigured(currentRecognizerMode, tagGroupName);
            }
        }
        [SerializeField, Tooltip("Confidence threshold")] private float confidence;
        public float Confidence { get => confidence; set => confidence = value; }
        private bool IsDetection;
        private UnityEvent<TagDetection[]> onDetectedAprilTagEvent;
        public UnityEvent<TagDetection[]> OnDetectedAprilTagEvent => onDetectedAprilTagEvent ?? (onDetectedAprilTagEvent = new UnityEvent<TagDetection[]>());
        [SerializeField] private RecognizerMode currentRecognizerMode;
        public RecognizerMode RecognizerMode => currentRecognizerMode;

        private sealed class Session
        {
            internal RecognizerMode Mode;
            internal string Family;
            internal double Size;
            internal readonly HashSet<XvTagRecognizerManager> Owners = new HashSet<XvTagRecognizerManager>();
            internal readonly object FrameLock = new object();
            internal volatile bool Cancelled, Complete;
            internal bool NativeStarted;
            internal bool PollRgb;
            internal object RgbOwner;
            internal float StartDeadline, NextPoll;
            internal double PreviousRgbTime, LastReadTime;
            internal int RgbWidth, RgbHeight;
            internal bool HasFreshPair;
            internal API.TagData RgbTags;

            // Keep scalar frame metadata only. The camera reuses its texture and frame object.
            internal void ObserveRgb(cameraData data)
            {
                if (Cancelled || data == null || data.tex == null || data.texWidth <= 0 || data.texHeight <= 0) return;
                double stamp = data.parameter.timeStamp;
                if (stamp <= 0 || double.IsNaN(stamp) || double.IsInfinity(stamp) || stamp == PreviousRgbTime) return;
                HasFreshPair = PreviousRgbTime > 0 && stamp > PreviousRgbTime &&
                    RgbWidth == data.texWidth && RgbHeight == data.texHeight;
                PreviousRgbTime = stamp;
                RgbWidth = data.texWidth;
                RgbHeight = data.texHeight;
            }
            internal Thread Worker;
            internal XvStereoCamera FishInput;
            internal SynchronizationContext MainThread;
            internal TagDetection[] Latest;
            internal double ReceivedAt;
            internal long Frames;
            internal volatile string Failure;
        }
        private static volatile Session activeSession;
        private Session session;
        private Session dispatchedSession;
        private long dispatchedSequence;
        private double dispatchedAt;
        private Coroutine startRoutine;
        private RecognizerMode resumeMode;
        private readonly object rgbOwner = new object();
        private bool rgbAcquired;
        private float nextLog;
        private static Func<bool> readyNative = PlatformReady;
        private static Func<string, double, TagDetection[]> fishNative = XvAprilTag.StartFishEyeDetector;
        private static Action stopFishNative = XvAprilTag.StopFishEyeDetector;
        private static Action<string, double, XvAprilTag.TagArrayCallback> startRgbNative = XvAprilTag.StartRgbDetector;
        private static Action stopRgbNative = XvAprilTag.StopRgbDetector;
        private static readonly XvAprilTag.TagArrayCallback rgbCallback = OnDetecterTags;
        private static Action<XvTagRecognizerManager> acquireRgb = m => m.XvCameraManager.AcquireCapture(XvCameraStreamType.ARCameraStream, m.rgbOwner);
        private static Action<XvTagRecognizerManager> releaseRgb = m => Singray.Foundation.XvCameraManager.ReleaseCapture(XvCameraStreamType.ARCameraStream, m.rgbOwner);
        // The preview and recorder must keep their normal cadence when sharing RGB.
        internal static bool IsExclusiveRgbReader
        {
            get
            {
                var s = activeSession;
                return s != null && s.PollRgb && !s.Cancelled && s.Owners.Count == 1 &&
                    XvCaptureLease.HasOwners(XvCameraStreamType.ARCameraStream) &&
                    !XvCaptureLease.HasOtherOwners(XvCameraStreamType.ARCameraStream, s.RgbOwner);
            }
        }

        internal bool IsStarting => startRoutine != null || (session != null && session.PollRgb && !session.NativeStarted);
        // Delivery metadata for consumers that must not count the cached render-frame
        // dispatch as a new detection. Sequence is local to this native session;
        // age measures managed delivery time, not a sensor exposure timestamp.
        internal bool TryGetFrameDelivery(out long sequence, out double age)
        {
            sequence = 0; age = double.PositiveInfinity;
            if (!IsDetection || session == null || !ReferenceEquals(session, dispatchedSession)) return false;
            sequence = dispatchedSequence;
            age = Clock() - dispatchedAt;
            return sequence > 0;
        }
        private static double Clock() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        private static bool PlatformReady()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return API.xslam_ready();
#else
            return false;
#endif
        }
        private void OnEnable()
        {
            var mode = currentRecognizerMode != RecognizerMode.None ? currentRecognizerMode : resumeMode;
            if (mode != RecognizerMode.None) StartTagDetector(mode);
        }
        private void OnDisable()
        {
            var mode = currentRecognizerMode;
            StopTagDetector(); resumeMode = mode;
        }
        private void OnDestroy() => StopTagDetector();
        private void Update()
        {
            RetireCompletedSession();
            if (!IsDetection || session == null) return;
            if (session.Mode == RecognizerMode.RGB_QRCode && !session.NativeStarted && !session.Cancelled && session.Failure == null)
            {
                if (XvARCameraManager.GetXvARCameraManager().HasFreshFrame)
                {
                    try
                    {
                        startRgbNative(session.Family, session.Size, rgbCallback);
                        session.NativeStarted = true;
                    }
                    catch (Exception e) { session.Failure = e.Message; }
                }
                else if (Time.realtimeSinceStartup >= session.StartDeadline)
                    session.Failure = "RGB frame timeout before QR start.";
                else return;
            }
            if (session.PollRgb && !session.Cancelled && session.Failure == null)
                UpdateRgbDetector(session);
            if (session.Failure != null)
            {
                Debug.LogWarning("[TAG-LIFE] detector failed: " + session.Failure);
                StopTagDetector(); return;
            }
            if (session.PollRgb && !session.NativeStarted) return;
            TagDetection[] frame; double age; long frames;
            lock (session.FrameLock)
            { age = Clock() - session.ReceivedAt; frame = age <= 2.0 ? session.Latest : null; frames = session.Frames; }
            var running = session;
            dispatchedSession = running; dispatchedSequence = frames; dispatchedAt = Clock() - age;
            // One dispatch per render frame, retaining existing continuous pose/Found event behavior.
            OnDetectedAprilTagEvent.Invoke(frame);
            if (!ReferenceEquals(session, running)) return;
            if (Time.unscaledTime >= nextLog)
            {
                Debug.Log($"[TAG-LIFE] mode={currentRecognizerMode} batches={frames} tags={frame?.Length ?? 0} fresh={age <= 2.0} owners={session.Owners.Count}");
                nextLog = Time.unscaledTime + 5f;
            }
        }
        private static void UpdateRgbDetector(Session s)
        {
            float now = Time.realtimeSinceStartup;
            if (!s.NativeStarted && now >= s.StartDeadline)
            {
                s.Failure = "RGB frame timeout before AprilTag start.";
                return;
            }
            if (!s.HasFreshPair || s.PreviousRgbTime == s.LastReadTime || now < s.NextPoll) return;

            try
            {
                if (!readyNative()) return;
                // All owners use the same session. Poll once per new camera frame, at most 20 Hz.
                s.LastReadTime = s.PreviousRgbTime;
                s.NextPoll = now + 0.05f;
                if (!s.NativeStarted)
                {
                    Debug.Log($"[TAG-LIFE] RGB ready {s.RgbWidth}x{s.RgbHeight} timestamp={s.LastReadTime:F6} path=poll");
                    int result = API.xslam_start_rgb_detect_tags(s.Family, s.Size);
                    s.NativeStarted = true;
                    Debug.Log($"[TAG-LIFE] RGB polling start returned {result}; waiting for results.");
                    return;
                }

                int count = API.xslam_get_rgb_detect_tags(ref s.RgbTags, 64);
                if (count < 0 || count > 64)
                {
                    s.Failure = "Invalid RGB AprilTag result count: " + count;
                    return;
                }
                Publish(s, XvAprilTag.ConvertTags(s.RgbTags, count));
            }
            catch (Exception error)
            {
                s.Failure = "RGB AprilTag polling failed: " + error.Message;
            }
        }

        private static void RetireCompletedSession()
        {
            if (activeSession != null && activeSession.Cancelled && activeSession.Complete && activeSession.Owners.Count == 0)
            {
                ReleaseFishInput(activeSession);
                activeSession = null;
            }
        }

        private static bool StartFishWorker(Session s)
        {
            try
            {
                // G2 resolves tag poses against the timestamp of the shared stereo image.
                // Keep that stream live without reading pixels or creating preview textures.
                if (!Application.isEditor && XvStereoNative.CameraCount() == 4)
                {
                    s.MainThread = SynchronizationContext.Current;
                    if (s.MainThread == null)
                        throw new InvalidOperationException("Unity synchronization context is unavailable.");
                    s.FishInput = new XvStereoCamera(new XvStereoCameraParameter(), null);
                    s.FishInput.StartCapture();
                    if (!s.FishInput.HasStream)
                        throw new InvalidOperationException("Shared stereo input is unavailable.");
                    Debug.Log("[TAG-LIFE] Fisheye detector acquired shared stereo input.");
                }
                s.Worker = new Thread(() => RunFish(s)) { IsBackground = true, Name = "SDK TagRecognition" };
                s.NativeStarted = true;
                s.Worker.Start();
                return true;
            }
            catch (Exception error)
            {
                s.NativeStarted = false;
                s.Complete = true;
                Debug.LogWarning("[TAG-LIFE] Fisheye startup failed: " + error.Message);
                return false;
            }
        }

        private static void ReleaseFishInput(Session s)
        {
            var input = s.FishInput;
            if (input == null) return;
            s.FishInput = null;
            input.StopCapture();
            Debug.Log("[TAG-LIFE] Fisheye detector released shared stereo input.");
        }

        public void SetDetectStatus(bool isDetect)
        {
            if (isDetect)
            {
                var mode = currentRecognizerMode != RecognizerMode.None ? currentRecognizerMode : resumeMode;
                if (mode != RecognizerMode.None) StartTagDetector(mode);
            }
            else
            {
                var mode = currentRecognizerMode; StopTagDetector(); resumeMode = mode;
            }
        }
        public void StartTagDetector(RecognizerMode recognizerMode) =>
            StartConfigured(recognizerMode, recognizerMode == RecognizerMode.RGB_QRCode ? "qr-code" : "36h11");
        private void StartConfigured(RecognizerMode recognizerMode, string family)
        {
            if (!Enum.IsDefined(typeof(RecognizerMode), recognizerMode)) { Debug.LogWarning("[TAG-LIFE] Unknown recognition mode ignored."); return; }
            if (recognizerMode == RecognizerMode.None) { StopTagDetector(); return; }
            if (IsDetection && session != null && session.Mode == recognizerMode && session.Size == size && session.Family == family) return;
            if (session != null && session.Owners.Count > 1)
            { Debug.LogWarning("[TAG-LIFE] Mode change refused while another manager shares this detector."); return; }
            StopTagDetector();
            currentRecognizerMode = recognizerMode; resumeMode = recognizerMode; tagGroupName = family;
            if (!isActiveAndEnabled) return;
            Debug.Log($"[TAG-LIFE] start requested mode={recognizerMode} size={size}");
            startRoutine = StartCoroutine(StartWhenReady(Time.realtimeSinceStartup + 10f));
        }
        private IEnumerator StartWhenReady(float deadline)
        {
            yield return null;
            try
            {
                while (true)
                {
                    RetireCompletedSession();
                    if (readyNative() && (activeSession == null || !activeSession.Cancelled)) break;
                    if (Time.realtimeSinceStartup >= deadline)
                    {
                        Debug.LogWarning("[TAG-LIFE] Start timeout: SDK not ready or previous native worker still stopping.");
                        currentRecognizerMode = RecognizerMode.None; yield break;
                    }
                    yield return null;
                }
                if (!XvAprilTag.ValidSize(size)) { Debug.LogWarning("[TAG-LIFE] Start rejected: invalid physical tag size."); currentRecognizerMode = RecognizerMode.None; yield break; }
                if (activeSession != null && (activeSession.Mode != currentRecognizerMode || activeSession.Family != tagGroupName || activeSession.Size != size))
                { Debug.LogWarning("[TAG-LIFE] Another manager owns a different detector configuration."); currentRecognizerMode = RecognizerMode.None; yield break; }
                bool first = activeSession == null;
                if (first) activeSession = new Session { Mode = currentRecognizerMode, Family = tagGroupName, Size = size };
                session = activeSession; session.Owners.Add(this);
                if (currentRecognizerMode != RecognizerMode.FishEye_Apriltag)
                { acquireRgb(this); rgbAcquired = true; }
                if (first)
                {
                    var started = session;
                    if (currentRecognizerMode == RecognizerMode.FishEye_Apriltag)
                    {
                        if (!StartFishWorker(started)) yield break;
                    }
                    else if (started.Mode == RecognizerMode.RGB_Apriltag && !Application.isEditor)
                    {
                        // AcquireCapture queues a delayed stop/start. Register the native detector only
                        // after two successive frames prove the new RGB stream is running.
                        started.RgbOwner = rgbOwner;
                        started.PollRgb = true;
                        started.StartDeadline = Time.realtimeSinceStartup + 10f;
                        XvCameraManager.onARCameraStreamFrameArrived.AddListener(started.ObserveRgb);
                    }
                    else if (!Application.isEditor)
                    {
                        // The native QR detector must not start against a retiring RGB session.
                        started.StartDeadline = Time.realtimeSinceStartup + 10f;
                    }
                    else
                    {
                        started.NativeStarted = true;
                        startRgbNative(started.Family, started.Size, rgbCallback);
                    }
                }
                IsDetection = true;
                Debug.Log($"[TAG-LIFE] {(session.NativeStarted ? "started" : "waiting for RGB")} mode={currentRecognizerMode} owners={session.Owners.Count}");
            }
            finally
            {
                startRoutine = null;
                if (!IsDetection && session != null) StopTagDetector();
            }
        }
        public void StopTagDetector()
        {
            if (startRoutine != null) StopCoroutine(startRoutine);
            startRoutine = null;
            var stopped = session; session = null;
            dispatchedSession = null; dispatchedSequence = 0;
            bool wasActive = IsDetection || currentRecognizerMode != RecognizerMode.None;
            IsDetection = false; currentRecognizerMode = RecognizerMode.None; resumeMode = RecognizerMode.None;
            try
            {
                if (stopped != null)
                {
                    stopped.Owners.Remove(this);
                    if (stopped.Owners.Count == 0)
                    {
                        stopped.Cancelled = true;
                        if (stopped.PollRgb)
                        {
                            XvCameraManager.onARCameraStreamFrameArrived.RemoveListener(stopped.ObserveRgb);
                            stopped.RgbTags = default;
                        }
                        lock (stopped.FrameLock) stopped.Latest = null;
                        if (stopped.Mode == RecognizerMode.FishEye_Apriltag)
                        {
                            RetireCompletedSession();
                        }
                        else
                        {
                            try { if (stopped.NativeStarted) stopRgbNative(); stopped.Complete = true; RetireCompletedSession(); }
                            catch (Exception e) { stopped.Failure = e.Message; Debug.LogWarning("[TAG-LIFE] Native RGB stop failed; detector gate retained: " + e.Message); }
                        }
                    }
                }
            }
            finally
            {
                if (rgbAcquired) { rgbAcquired = false; releaseRgb(this); }
                if (wasActive)
                {
                    OnDetectedAprilTagEvent.Invoke(null);
                    Debug.Log($"[TAG-LIFE] stopped owners={stopped?.Owners.Count ?? 0} nativePending={stopped != null && stopped.Cancelled && !stopped.Complete}");
                }
            }
        }
        private static void RunFish(Session s)
        {
            try
            {
                while (!s.Cancelled)
                {
                    var frame = fishNative(s.Family, s.Size);
                    Publish(s, frame);
                    // Poll at most 50 times/second; never busy-spin while no tags are visible.
                    for (int i = 0; i < 4 && !s.Cancelled; i++) Thread.Sleep(5);
                }
            }
            catch (Exception e) { s.Failure = e.Message; }
            finally
            {
                try { if (s.NativeStarted) stopFishNative(); s.Complete = true; Debug.Log("[TAG-LIFE] fisheye worker exited; native stop returned."); }
                catch (Exception e) { s.Failure = e.Message; Debug.LogWarning("[TAG-LIFE] Native fisheye stop failed; detector gate retained: " + e.Message); }
                finally
                {
                    // A disabled Hub module may never receive Update again. Release on Unity's
                    // thread after the final native call, even if another session has started.
                    s.MainThread?.Post(state => ReleaseFishInput((Session)state), s);
                }
            }
        }
        private static void Publish(Session s, TagDetection[] frame)
        {
            lock (s.FrameLock)
            {
                if (s.Cancelled) return;
                s.Latest = frame; s.ReceivedAt = Clock(); s.Frames++;
            }
        }
        [MonoPInvokeCallback(typeof(XvAprilTag.TagArrayCallback))]
        private static void OnDetecterTags(IntPtr pointer, int count)
        {
            var s = activeSession;
            if (s == null || s.Cancelled || s.Mode == RecognizerMode.FishEye_Apriltag || s.PollRgb) return;
            try
            {
                if (count < 0 || count > 64 || (count > 0 && pointer == IntPtr.Zero)) return;
                var frame = count == 0 ? null : XvAprilTag.ConvertTags(Marshal.PtrToStructure<API.TagData>(pointer), count);
                Publish(s, frame);
            }
            catch (Exception e) { Debug.LogWarning("[TAG-LIFE] invalid RGB callback: " + e.Message); }
        }
    }
    public enum CameraType { Rgb = 0, FishEye = 1 }
    public enum RecognizerMode { None, RGB_QRCode, RGB_Apriltag, FishEye_Apriltag }
}
