using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Singray.Foundation
{
    public enum TofStreamType { Unknown = 0, DeapthStream, IRStream }

    public class XvTofDepth
    {
        private XvCameraBase frameBase;
        public bool IsOn { get; private set; }
        public void StartCapture(XvTofCameraParameter xvTofCameraParameter)
        {
            var parameter = xvTofCameraParameter;
            if (IsOn) return;
            var manager = XvTofManager.GetXvTofManager();
            manager.StartTofStream(parameter);
            if (!manager.LastStartSubmitted) return;
            frameBase = new XvTofCamera(parameter, FrameArrived);
            frameBase.StartCapture();
            IsOn = true;
        }
        internal void ReleaseFrame()
        {
            IsOn = false;
            frameBase?.StopCapture();
            frameBase = null;
        }
        public void StopCapture()
        {
            bool running = IsOn;
            ReleaseFrame();
            if (running) XvTofManager.GetXvTofManager().StopIfUnused();
        }
        private void FrameArrived(cameraData frame) => XvCameraManager.onTofDepthCameraStreamFrameArrived?.Invoke(frame);
        public void Update()
        {
            frameBase?.Update();
            if (frameBase != null && !frameBase.IsOpen) StopCapture();
        }
    }

    public class XvTofIR
    {
        private XvCameraBase frameBase;
        public bool IsOn { get; private set; }
        public void StartCapture(XvTofCameraParameter xvTofIRCameraParameter)
        {
            var parameter = xvTofIRCameraParameter;
            if (IsOn) return;
            var manager = XvTofManager.GetXvTofManager();
            manager.StartTofIRStream(parameter);
            if (!manager.LastStartSubmitted) return;
            frameBase = new XvTofIRCamera(parameter, FrameArrived);
            frameBase.StartCapture();
            IsOn = true;
        }
        internal void ReleaseFrame()
        {
            IsOn = false;
            frameBase?.StopCapture();
            frameBase = null;
        }
        public void StopCapture()
        {
            bool running = IsOn;
            ReleaseFrame();
            if (running) XvTofManager.GetXvTofManager().StopIfUnused();
        }
        private void FrameArrived(cameraData frame) => XvCameraManager.onTofIRCameraStreamFrameArrived?.Invoke(frame);
        public void Update() => frameBase?.Update();
    }

    public sealed class XvTofManager
    {
        private static XvTofManager xvTofManager;
        public static XvTofManager GetXvTofManager() => xvTofManager ?? (xvTofManager = new XvTofManager());
        private XvTofManager() { }
        public bool modelSet = false;
        private XvTofDepth xvTofDepth;
        private XvTofIR xvTofIR;
        private int configuredMode = -1;
        private XvTofCameraParameter activeParameter;
        private bool streamRequested, irRequested, depthRequested;
        private Task<bool> command = Task.FromResult(true);
        private volatile int generation;
        private bool stopping;
        internal bool ReadyForFrames => streamRequested && !TofTransitions.Pending &&
            command.Status == TaskStatus.RanToCompletion && command.Result;
        private int lastUpdateFrame = -1;
        internal bool LastStartSubmitted { get; private set; }

        public void StartCapture(XvTofCameraParameter xvTofCameraParameter)
        {
            var parameter = xvTofCameraParameter;
            if (parameter == null) return;
            if (parameter.streamType == TofStreamType.DeapthStream)
            {
                if (xvTofDepth == null) xvTofDepth = new XvTofDepth();
                xvTofDepth.StartCapture(parameter);
            }
            else if (parameter.streamType == TofStreamType.IRStream)
            {
                if (xvTofIR == null) xvTofIR = new XvTofIR();
                xvTofIR.StartCapture(parameter);
            }
        }
        public void StopCapture(TofStreamType streamType)
        {
            var type = streamType;
            if (type == TofStreamType.DeapthStream) xvTofDepth?.StopCapture();
            else if (type == TofStreamType.IRStream) xvTofIR?.StopCapture();
        }
        public bool IsOn(TofStreamType streamType) => streamType == TofStreamType.DeapthStream ? xvTofDepth != null && xvTofDepth.IsOn
            : streamType == TofStreamType.IRStream && xvTofIR != null && xvTofIR.IsOn;

        internal void StopIfUnused()
        {
            if (!IsOn(TofStreamType.DeapthStream) && !IsOn(TofStreamType.IRStream)) StopTofStream();
        }
        public void StartTofStream(XvTofCameraParameter xvTofIRCameraParameter) => TryStart(xvTofIRCameraParameter, false);
        public void StartTofIRStream(XvTofCameraParameter xvTofIRCameraParameter) => TryStart(xvTofIRCameraParameter, true);

        private bool Matches(XvTofCameraParameter p) => activeParameter != null
            && activeParameter.tofStreamMode == p.tofStreamMode && activeParameter.sonyTofLibMode == p.sonyTofLibMode
            && activeParameter.tofResolution == p.tofResolution && activeParameter.tofFramerate == p.tofFramerate;

        private void TryStart(XvTofCameraParameter p, bool ir)
        {
            LastStartSubmitted = false;
            if (p == null || TofTransitions.MeshActive || TofTransitions.PlaneActive || (!TofTransitions.Pending && !XvTofNative.Ready()))
            {
                Debug.LogWarning("[TOF-LIFE] phase=start-rejected Sensor busy, SDK not ready or parameters missing.");
                return;
            }
            if ((int)p.tofStreamMode < 0 || (int)p.tofStreamMode > 4 || (int)p.tofResolution < 0 || (int)p.tofResolution > 2 || (int)p.sonyTofLibMode < 0
                || (int)p.sonyTofLibMode > 5 || (int)p.tofFramerate < 0 || (int)p.tofFramerate > 5)
            {
                Debug.LogError("[TOF-LIFE] phase=start-rejected invalid ToF configuration.");
                return;
            }
            if (streamRequested && !Matches(p)) StopTofStream();
            SetTofStreamMode((int)p.tofStreamMode);
            if (!modelSet) return;

            // The inspector parameter is mutable and is also used to select IR versus depth.
            var snapshot = new XvTofCameraParameter
            {
                tofStreamMode = p.tofStreamMode, sonyTofLibMode = p.sonyTofLibMode,
                tofResolution = p.tofResolution, tofFramerate = p.tofFramerate, enableGamma = p.enableGamma
            };
            bool start = ir ? !irRequested : !depthRequested;
            activeParameter = snapshot;
            streamRequested = LastStartSubmitted = true;
            if (ir) irRequested = true;
            else depthRequested = true;
            if (start || ir)
            {
                Submit("start", () =>
                {
                    if (ir)
                    {
                        if (start) XvTofNative.Ir((int)snapshot.sonyTofLibMode, (int)snapshot.tofResolution, (int)snapshot.tofFramerate);
#if UNITY_ANDROID && !UNITY_EDITOR
                        API.xslam_tof_enbale_ir_gramma(snapshot.enableGamma);
#endif
                    }
                    else
                    {
                        XvTofNative.Start();
                        XvTofNative.Sony((int)snapshot.sonyTofLibMode, (int)snapshot.tofResolution, (int)snapshot.tofFramerate);
                    }
                    return true;
                });
            }
            CheckFailure();
        }

        // Work submitted from Unity is ordered with Plane and SpatialMesh. A newer stop
        // invalidates pending starts, but can never cancel the preceding native stop.
        private void Submit(string phase, Func<bool> work, bool release = false)
        {
            int ticket = generation;
            var previous = command;
            bool Execute()
            {
                if (!release && (ticket != generation || previous.Status != TaskStatus.RanToCompletion || !previous.Result))
                    return false;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                bool success = false;
                try
                {
                    success = work();
                    return success;
                }
                catch (Exception error)
                {
                    Debug.LogError($"[TOF-LIFE] phase={phase}-failed generation={ticket} {error}");
                    return false;
                }
                finally
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    if (release) TofTransitions.CameraStopFailed = !success;
#endif
                    Debug.Log($"[TOF-LIFE] phase={phase}-returned generation={ticket} ok={success} elapsedMs={watch.ElapsedMilliseconds} thread={System.Threading.Thread.CurrentThread.ManagedThreadId}");
                }
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            command = TofTransitions.Run(Execute);
#else
            // Editor validation injects a synchronous native backend.
            command = Task.FromResult(Execute());
#endif
        }

        private void CheckFailure()
        {
            if (!stopping && command.IsCompleted && (command.Status != TaskStatus.RanToCompletion || !command.Result))
                StopTofStream();
        }

        // RGBD's native pose stop also releases ToF. Pair it with the last reader,
        // and only if its start actually ran on the worker before cancellation.
        private bool poseRequested;
        private Action stopPixelPose;
        internal void StartPixelPose(Action start, Action stop)
        {
            if (poseRequested) return;
            poseRequested = true;
            Submit("pixel-pose", () =>
            {
                stopPixelPose = stop;
                start();
                return true;
            });
        }

        internal Task StopForDevice()
        {
            StopTofStream();
            return command;
        }

        internal void SetExposure(float milliseconds)
        {
            if (!LastStartSubmitted) return;
            Submit("exposure", () =>
            {
                if (!API.xslam_tof_set_exposure(1, 0, milliseconds))
                    Debug.LogWarning("[TOF-LIFE] Native exposure change rejected.");
                return true;
            });
        }

        public void SetTofStreamMode(int mode)
        {
            if (mode < 0 || mode > 4 || TofTransitions.MeshActive || TofTransitions.PlaneActive) return;
            if (modelSet && configuredMode == mode) return;
            if (!TofTransitions.Pending && !XvTofNative.Ready()) return;
            if (!stopping || command.IsCompleted) StopTofStream();
            if (!stopping || (command.IsCompleted && !command.Result)) return;
            stopping = false;
            TofTransitions.CameraActive = true;
            configuredMode = mode;
            modelSet = true;
            Submit("mode", () =>
            {
                if (!XvTofNative.Ready()) return false;
                int result = XvTofNative.Mode(mode);
                if (result != 1) Debug.LogError($"[TOF-LIFE] phase=mode-rejected mode={mode} rawResult={result}");
                return result == 1;
            });
            CheckFailure();
        }

        public void StopTofStream()
        {
            if (stopping && !command.IsCompleted) return;
            generation++;
            LastStartSubmitted = streamRequested = irRequested = depthRequested = poseRequested = false;
            modelSet = false;
            configuredMode = -1;
            activeParameter = null;
            xvTofDepth?.ReleaseFrame();
            xvTofIR?.ReleaseFrame();
            TofTransitions.CameraActive = false;
            if (TofTransitions.PlaneActive || TofTransitions.MeshActive) return;
            stopping = true;
            Submit("stop", () =>
            {
                if (!XvTofNative.Ready()) { stopPixelPose = null; return true; }
                XvTofNative.TimestampFloor = Math.Max(XvTofNative.TimestampFloor, XvTofNative.CurrentTimestamp());
                if (stopPixelPose != null) stopPixelPose();
                else XvTofNative.Stop();
                stopPixelPose = null;
                return true;
            }, true);
        }

        internal void RetryFailedStop()
        {
            if (!TofTransitions.Pending && stopping && TofTransitions.CameraStopFailed) StopTofStream();
        }

        public void Update()
        {
            // Multiple enabled managers share one pair of ToF readers.
            if (Application.isPlaying && lastUpdateFrame == Time.frameCount) return;
            lastUpdateFrame = Time.frameCount;
            CheckFailure();
            if (!ReadyForFrames) return;
            xvTofDepth?.Update();
            xvTofIR?.Update();
        }
    }
}
