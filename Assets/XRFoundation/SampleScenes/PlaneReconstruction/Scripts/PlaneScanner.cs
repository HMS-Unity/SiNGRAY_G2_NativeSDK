using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;

namespace Singray.Foundation.SampleScenes
{
    // The native worker owns ToF. Keep ownership across Hub navigation until the stop is accepted.
    // A successful read is a cached snapshot, not evidence of a new sensor frame.
    internal sealed class PlaneScanner
    {
        internal delegate bool ReadSnapshot(IntPtr data, ref int bytes);
        // A successful native stop queues worker cleanup. The wrapper exposes no
        // completion signal. Keep the guard across module destruction and Home.
        private const double DrainSeconds = 0.5;
        private static double drainUntil;
        private static PlaneScanner owner;
        private static Task sensorRelease = Task.CompletedTask;
        private static Func<bool> failedRelease;
        internal static bool Quitting;
        internal static bool HoldsTof => owner != null || !sensorRelease.IsCompleted || failedRelease != null ||
            Time.realtimeSinceStartupAsDouble < drainUntil;
        internal Func<bool> ExclusiveSampleScene;
        private bool ownsSampleSensor;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOwnership()
        {
            owner = null;
            TofTransitions.PlaneActive = false;
            drainUntil = 0;
            sensorRelease = Task.CompletedTask;
            failedRelease = null;
            Quitting = false;
        }

        internal static void RetryFailedStop()
        {
            if (owner != null && owner.stopPending) owner.Release("Ready");
            if (failedRelease != null && sensorRelease.IsCompleted)
            {
                var retry = failedRelease;
                failedRelease = null;
                sensorRelease = FinishSensorRelease(retry);
            }
        }

        // Inspect Unity objects and the managed lease table on the main thread only.
        private static bool ReadersFree()
        {
            if (TofTransitions.CameraActive || TofTransitions.MeshActive) return false;
            if (XvCaptureLease.HasOwners(XvCameraStreamType.TofDepthCameraStream) ||
                XvCaptureLease.HasOwners(XvCameraStreamType.TofIRCameraStream)) return false;
            var tof = XvTofManager.GetXvTofManager();
            if (tof.LastStartSubmitted || tof.IsOn(TofStreamType.DeapthStream) ||
                tof.IsOn(TofStreamType.IRStream)) return false;
            foreach (var mesh in UnityEngine.Object.FindObjectsByType<XvSpatialMeshManager>(FindObjectsSortMode.None))
                if (mesh.IsDetecting || mesh.IsStarting) return false;
            foreach (var map in UnityEngine.Object.FindObjectsByType<XvSpatialMapManager>(FindObjectsSortMode.None))
                if (map.IsBusy) return false;
            return true;
        }

        // Reconstruction unregisters its callback but can leave the sensor running.
        // Only stop a physical stream owned by this sample while the Hub blocks a new reader.
        private static async Task FinishSensorRelease(Func<bool> exclusive)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(DrainSeconds));
                if (Quitting || !exclusive() || !ReadersFree() || !XvTofNative.Ready())
                {
                    Debug.Log("[PLANE] sensor stop skipped after scene, reader or device change");
                    return;
                }
                await TofTransitions.Run(() =>
                {
                    XvTofNative.Stop();
                    return true;
                });
                Debug.Log("[PLANE] sensor stop returned");
            }
            catch (Exception error)
            {
                failedRelease = exclusive;
                Debug.LogError("[PLANE] sensor stop failed: " + error);
            }
            finally
            {
                if (failedRelease == null) TofTransitions.PlaneActive = false;
            }
        }

        // Keep the optional reconstruction entry points out of the existing SDK API.
        [DllImport("xslam-unity-wrapper")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool xslam_start_tof_reconstruction();

        [DllImport("xslam-unity-wrapper")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool xslam_stop_tof_reconstruction();

        [DllImport("xslam-unity-wrapper")]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool xslam_get_tof_reconstruction_plane(IntPtr data, ref int len);

        internal Func<bool> Ready = () => !Quitting && !HoldsTof && !TofTransitions.Pending && XvTofNative.Ready() && ReadersFree();
        internal Func<bool> Start = xslam_start_tof_reconstruction;
        internal Func<bool> Stop = xslam_stop_tof_reconstruction;
        internal ReadSnapshot Read = xslam_get_tof_reconstruction_plane;

        internal bool Requested { get; private set; }
        internal bool Running { get; private set; }
        internal string Status { get; private set; } = "Ready";
        internal ReconstructionPacket Current { get; private set; }
        internal int Changes { get; private set; }
        internal int Reads { get; private set; }
        internal int Rejected { get; private set; }

        private const int InitialBytes = 128 * 1024, MaxBytes = 4 * 1024 * 1024;
        private byte[] incoming, accepted;
        private int lastSize;
        private ReconstructionPacket spare;
        private float nextPoll, waitSince, lastValid, started;
        private bool suspended, stopPending, preparing, cancelled;

        internal void Request(bool on)
        {
            if (Requested == on && (on || !stopPending)) return;
            Requested = on;
            if (on)
            {
                if (failedRelease != null) RetryFailedStop();
                WaitForDevice();
            }
            else Release("Ready");
        }

        internal void Suspend(bool value)
        {
            if (suspended == value) return;
            suspended = value;
            if (value) Release("Paused");
            else if (Requested) WaitForDevice();
            else Status = "Ready";
        }

        private void WaitForDevice()
        {
            if (suspended) return;
            nextPoll = 0;
            waitSince = -1;
            Status = "Waiting for device";
        }

        private void Release(string status)
        {
            Status = status;
            if (preparing) cancelled = true;
            if (Running || stopPending)
            {
                Running = false;
                stopPending = true;
                try
                {
                    stopPending = !Stop();
                    Debug.Log($"[PLANE] stop accepted={!stopPending} reads={Reads} changes={Changes} rejected={Rejected}");
                }
                catch (Exception e) { Debug.LogError("[PLANE] stop failed: " + e.Message); }
                if (stopPending) Status = "Stop failed";
                else ReleaseOwnership(true);
            }
            incoming = accepted = null;
            Current = spare = null;
            lastSize = 0;
        }

        private void ReleaseOwnership(bool drain)
        {
            if (owner != this) return;
            owner = null;
            if (drain) drainUntil = Time.realtimeSinceStartupAsDouble + DrainSeconds;
            if (ownsSampleSensor)
                sensorRelease = FinishSensorRelease(ExclusiveSampleScene);
            else
                TofTransitions.PlaneActive = false;
            ownsSampleSensor = false;
        }

        // The reconstruction worker reuses the previous sensor profile. A cloud stream
        // leaves mode 4 and M2MIX_DF selected, even after its physical stream stops.
        private static int PrepareDepth()
        {
            if (!XvTofNative.Ready()) return -1;
            int result = XvTofNative.Mode((int)TofStreamMode.DepthOnly);
            if (result == 1)
                XvTofNative.Sony((int)SonyTofLibMode.IQMIX_DF, (int)TofResolution.QVGA, (int)TofFramerate.FPS_5);
            return result;
        }

        // Continue on Unity's context even if the module was disabled while configuring
        // the sensor. No additional Tick is required to release a cancelled start.
        private async Task BeginScan()
        {
            owner = this;
            TofTransitions.PlaneActive = true;
            preparing = true;
            cancelled = false;
            try
            {
                ownsSampleSensor = ExclusiveSampleScene?.Invoke() == true;
                if (ownsSampleSensor)
                {
                    int result = await TofTransitions.Run(PrepareDepth);
                    Debug.Log($"[PLANE] depth mode=0 result={result} profile=IQMIX_DF/QVGA/FPS_5 cancelled={cancelled}");
                    if (cancelled || Quitting) return;
                    if (result != 1) { Fail("Depth mode rejected"); return; }
                    if (!ExclusiveSampleScene() || !ReadersFree() || !XvTofNative.Ready())
                    {
                        Fail("Device not ready");
                        return;
                    }
                }
                if (!Start()) { Fail("Start failed"); return; }
                Running = true;
                Reads = Changes = Rejected = 0;
                started = lastValid = Time.realtimeSinceStartup;
                Status = "Waiting for data";
                incoming = new byte[InitialBytes];
                spare = new ReconstructionPacket();
                Debug.Log("[PLANE] start accepted, waiting for first snapshot");
            }
            catch (EntryPointNotFoundException) { Fail("Reconstruction unavailable"); }
            catch (DllNotFoundException) { Fail("Reconstruction unavailable"); }
            catch (Exception e)
            {
                Debug.LogError("[PLANE] start failed: " + e);
                Fail("SDK error");
            }
            finally
            {
                preparing = false;
                if (!Running && !stopPending) ReleaseOwnership(ownsSampleSensor);
            }
        }

        // Called on the Unity thread. Native start and stop enqueue worker commands.
        // Poll once per interval without waiting or retrying in a loop.
        internal bool Tick(float now)
        {
            if (!Requested || suspended || preparing || now < nextPoll) return false;
            nextPoll = now + 0.25f;
            try
            {
                if (!Running)
                {
                    if (stopPending)
                    {
                        Release("Waiting for device");
                        if (stopPending) Requested = false;
                        return false;
                    }
                    if (waitSince < 0) waitSince = now;
                    if (!Ready())
                    {
                        if (now - waitSince >= 15) Fail("Device not ready");
                        return false;
                    }
                    _ = BeginScan();
                    return false;
                }

                int length = incoming.Length;
                bool ok;
                GCHandle pin = GCHandle.Alloc(incoming, GCHandleType.Pinned);
                try { ok = Read(pin.AddrOfPinnedObject(), ref length); }
                finally { pin.Free(); }
                if (ok && length >= 4 && length <= incoming.Length)
                {
                    if (length == lastSize && incoming.AsSpan(0, length).SequenceEqual(accepted.AsSpan(0, lastSize)))
                    {
                        Received(now);
                        return false;
                    }
                    var result = spare.Parse(incoming, length);
                    if (result == ReconstructionPacket.Result.Complete)
                    {
                        var previous = Current;
                        Current = spare;
                        spare = previous ?? new ReconstructionPacket();
                        var buffer = accepted;
                        accepted = incoming;
                        incoming = buffer != null && buffer.Length == accepted.Length ? buffer : new byte[accepted.Length];
                        lastSize = length;
                        Changes++;
                        if (Reads == 0)
                            Debug.Log($"[PLANE] first snapshot ms={(now - started) * 1000:F0} bytes={length} surfaces={Current.Surfaces.Count}");
                        Received(now);
                        return true;
                    }
                    if (result == ReconstructionPacket.Result.Truncated && incoming.Length < MaxBytes)
                        incoming = new byte[incoming.Length * 2];
                    Reject(result.ToString(), length);
                }
                else if (ok) Reject("Invalid length", length);

                if (now - lastValid >= 3) Status = "Waiting for data";
                if (now - lastValid >= 20) Fail("No data - retry");
            }
            catch (EntryPointNotFoundException) { Fail("Reconstruction unavailable"); }
            catch (DllNotFoundException) { Fail("Reconstruction unavailable"); }
            catch (Exception e)
            {
                Debug.LogError("[PLANE] " + e);
                Fail("SDK error");
            }
            return false;
        }

        private void Received(float now)
        {
            Reads++;
            lastValid = now;
            Status = Current.Surfaces.Count > 0 ? "Scanning" : "Finding planes";
        }

        private void Reject(string reason, int length)
        {
            if (++Rejected == 1 || Rejected % 20 == 0)
                Debug.LogWarning($"[PLANE] rejected={Rejected} reason={reason} bytes={length} capacity={incoming.Length}");
        }

        private void Fail(string reason)
        {
            Debug.LogWarning("[PLANE] " + reason);
            Requested = false;
            Release(reason);
        }
    }
}
