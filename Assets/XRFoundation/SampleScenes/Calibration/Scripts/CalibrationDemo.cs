using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Singray.Foundation;
using TMPro;
using UnityEngine;
using XvXR.Foundation;

namespace Singray.Foundation.SampleScenes
{
    /// <summary>Exports the device's camera calibration without changing its stored values.</summary>
    public sealed class CalibrationDemo : MonoBehaviour
    {
        [SerializeField] private XvCameraManager cameraManager;
        [SerializeField] private TMP_Text statusText;
        private readonly object captureOwner = new object();
        private Coroutine readRoutine;
        private XvCameraStreamType? activeStream;
        private bool frameReady;

        [Serializable]
        private sealed class CameraRecord
        {
            public int cameraIndex, modelIndex, width, height;
            public string model, intrinsicOrder;
            public double[] intrinsic, rotation, translation;
        }

        [Serializable]
        private sealed class Result
        {
            public string status = "not_read", error;
            public int cameraCount;
            public bool hasImuFisheyeShift;
            public int imuFisheyeShiftUs;
            public List<CameraRecord> records = new List<CameraRecord>();
        }

        [Serializable]
        private sealed class Report
        {
            public int schemaVersion = 1;
            public string capturedAtUtc, deviceModel, status;
            public Result rgb = new Result(), tof = new Result(), fisheyeSeucm = new Result(),
                fisheyeUnified = new Result(), fisheyePdm = new Result();
        }

        public void ReadAndSave()
        {
            if (!isActiveAndEnabled || readRoutine != null) return;
            if (Application.isEditor || Application.platform != RuntimePlatform.Android)
            {
                Show("Calibration reads require the Android device.");
                return;
            }
            if (cameraManager == null)
            {
                Show("The calibration scene has no camera manager.");
                return;
            }
            readRoutine = StartCoroutine(Capture());
        }

        private IEnumerator Capture()
        {
            try
            {
                Show("Waiting for device initialization...");
                yield return null;
                var report = new Report { deviceModel = SystemInfo.deviceModel };
                float deadline = Time.realtimeSinceStartup + 15f;
                while (!Ready() && Time.realtimeSinceStartup < deadline) yield return null;
                if (!Ready())
                {
                    report.status = "sdk_timeout";
                    Save(report);
                    yield break;
                }

                yield return ReadWithFrame(XvCameraStreamType.ARCameraStream, report.rgb, ReadRgb);
                yield return ReadWithFrame(XvCameraStreamType.TofDepthCameraStream, report.tof, ReadTof);
                Show("Reading fisheye calibration...");
                Read(report.fisheyeSeucm, ReadSeucm);
                if (report.fisheyeSeucm.status == "success")
                {
                    report.fisheyeUnified.status = report.fisheyePdm.status = "not_needed";
                }
                else
                {
                    Read(report.fisheyeUnified, ReadUnified);
                    Read(report.fisheyePdm, ReadPdm);
                }
                bool complete = report.rgb.status == "success" && report.tof.status == "success"
                    && report.fisheyeSeucm.status == "success" && report.fisheyeSeucm.cameraCount == 4;
                report.status = complete ? "success" : HasRecords(report) ? "partial" : "failed";
                Save(report);
            }
            finally
            {
                ReleaseStream();
                readRoutine = null;
            }
        }

        private IEnumerator ReadWithFrame(XvCameraStreamType stream, Result result, Action<Result> reader)
        {
            Show(stream == XvCameraStreamType.ARCameraStream ? "Waiting for an RGB frame..." : "Waiting for a ToF frame...");
            try
            {
                if (!Ready()) throw new InvalidOperationException("Device is not ready.");
                frameReady = false;
                FrameEvent(stream).AddListener(OnFrame);
                activeStream = stream;
                cameraManager.AcquireCapture(stream, captureOwner);
            }
            catch (Exception error)
            {
                Fail(result, error.Message);
                ReleaseStream();
            }
            if (result.status == "failed") yield break;
            try
            {
                float deadline = Time.realtimeSinceStartup + 10f;
                while (!frameReady && Time.realtimeSinceStartup < deadline) yield return null;
                if (frameReady) Read(result, reader);
                else Fail(result, "No valid sensor frame within 10 seconds.");
            }
            finally { ReleaseStream(); }
        }

        private static UnityEngine.Events.UnityEvent<cameraData> FrameEvent(XvCameraStreamType stream) =>
            stream == XvCameraStreamType.ARCameraStream ? XvCameraManager.onARCameraStreamFrameArrived
                : XvCameraManager.onTofDepthCameraStreamFrameArrived;

        private void OnFrame(cameraData frame)
        {
            if (frame != null && frame.tex != null && frame.tex.width > 0 && frame.tex.height > 0
                && Finite(frame.parameter.timeStamp) && frame.parameter.timeStamp > 0) frameReady = true;
        }

        private void ReleaseStream()
        {
            if (!activeStream.HasValue) return;
            var stream = activeStream.Value;
            activeStream = null;
            FrameEvent(stream).RemoveListener(OnFrame);
            if (!XvCaptureLease.HasOwners(stream)) return;
            try { XvCameraManager.ReleaseCapture(stream, captureOwner); }
            catch (Exception error) { Debug.LogWarning("[Calibration] Capture release failed: " + error.Message, this); }
        }

        private void CancelRead()
        {
            if (readRoutine != null) StopCoroutine(readRoutine);
            readRoutine = null;
            ReleaseStream();
        }

        private void OnDisable() => CancelRead();
        private void OnApplicationPause(bool paused)
        {
            if (!paused || readRoutine == null) return;
            CancelRead();
            Show("Read cancelled while paused. Select Read and Save to retry.");
        }

        private static bool Ready()
        {
            try { return API.xslam_ready(); }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        private static void Read(Result result, Action<Result> reader)
        {
            try
            {
                if (!Ready()) throw new InvalidOperationException("Device is not ready.");
                reader(result);
                result.status = "success";
            }
            catch (Exception error) { Fail(result, error.Message); }
        }

        private static void Fail(Result result, string error)
        {
            result.status = result.records.Count == 0 ? "failed" : "partial";
            result.error = error;
        }

        private static bool HasRecords(Report r) => r.rgb.records.Count + r.tof.records.Count +
            r.fisheyeSeucm.records.Count + r.fisheyeUnified.records.Count + r.fisheyePdm.records.Count > 0;

        private static API.ctransform Extrinsic() =>
            new API.ctransform { rotation = new double[9], translation = new double[3] };
        private static API.pdm Pdm() => new API.pdm { K = new double[11] };

        private static void ReadRgb(Result result)
        {
            var calib = new API.rgb_calibration
            {
                extrinsic = Extrinsic(), intrinsic1080 = Pdm(), intrinsic720 = Pdm(), intrinsic480 = Pdm()
            };
            if (!API.readRGBCalibration(ref calib)) throw new InvalidOperationException("readRGBCalibration returned false.");
            result.cameraCount = 1;
            var models = new[] { calib.intrinsic1080, calib.intrinsic720, calib.intrinsic480 };
            var widths = new[] { 1920, 1280, 640 };
            var heights = new[] { 1080, 720, 480 };
            var invalid = new List<string>();
            for (int i = 0; i < models.Length; i++)
            {
                try
                {
                    var record = LegacyRecord(0, i, models[i].K, calib.extrinsic, false);
                    if (record.width != widths[i] || record.height != heights[i])
                        throw new InvalidOperationException("Calibration size mismatch.");
                    result.records.Add(record);
                }
                catch (InvalidOperationException error) { invalid.Add(widths[i] + "x" + heights[i] + ": " + error.Message); }
            }
            if (invalid.Count != 0) throw new InvalidOperationException(string.Join(" | ", invalid));
        }

        private static void ReadTof(Result result)
        {
            var calib = new API.pdm_calibration { extrinsic = Extrinsic(), intrinsic = Pdm() };
            if (!API.readToFCalibration(ref calib)) throw new InvalidOperationException("readToFCalibration returned false.");
            result.records.Add(LegacyRecord(0, 0, calib.intrinsic.K, calib.extrinsic, false));
            result.cameraCount = 1;
        }

        private static void ReadSeucm(Result result)
        {
            if (!XvFisheyeCalibration.TryReadSeucm(out var cameras, out int count, out string error))
                throw new InvalidOperationException(error);
            var records = new List<CameraRecord>(cameras.Length);
            foreach (var camera in cameras)
                records.Add(Record(camera.cameraIndex, camera.modelIndex, camera.width, camera.height,
                    "SEUCM", "fx,fy,cx,cy,eu,ev,alpha,beta", camera.intrinsic, 8, camera.rotation, camera.translation));
            records.Sort((left, right) => left.cameraIndex == right.cameraIndex
                ? left.modelIndex.CompareTo(right.modelIndex) : left.cameraIndex.CompareTo(right.cameraIndex));
            result.records = records;
            result.cameraCount = count;
        }

        private static void ReadUnified(Result result)
        {
            var calib = new API.stereo_fisheyes { calibrations = new API.unified_calibration[2] };
            for (int i = 0; i < 2; i++)
                calib.calibrations[i] = new API.unified_calibration { extrinsic = Extrinsic(), intrinsic = new API.unified { K = new double[7] } };
            int shift = 0;
            if (!API.readStereoFisheyesCalibration(ref calib, ref shift))
                throw new InvalidOperationException("readStereoFisheyesCalibration returned false.");
            if (calib.calibrations?.Length != 2) throw new InvalidOperationException("Incomplete Unified stereo calibration.");
            for (int i = 0; i < 2; i++)
                result.records.Add(LegacyRecord(i, 0, calib.calibrations[i].intrinsic.K, calib.calibrations[i].extrinsic, true));
            result.cameraCount = 2;
            result.hasImuFisheyeShift = true;
            result.imuFisheyeShiftUs = shift;
        }

        private static void ReadPdm(Result result)
        {
            var calib = new API.stereo_pdm_calibration { calibrations = new API.pdm_calibration[2] };
            for (int i = 0; i < 2; i++)
                calib.calibrations[i] = new API.pdm_calibration { extrinsic = Extrinsic(), intrinsic = Pdm() };
            if (!API.readStereoFisheyesPDMCalibration(ref calib))
                throw new InvalidOperationException("readStereoFisheyesPDMCalibration returned false.");
            if (calib.calibrations?.Length != 2) throw new InvalidOperationException("Incomplete PDM stereo calibration.");
            for (int i = 0; i < 2; i++)
                result.records.Add(LegacyRecord(i, 0, calib.calibrations[i].intrinsic.K, calib.calibrations[i].extrinsic, false));
            result.cameraCount = 2;
        }

        private static CameraRecord LegacyRecord(int index, int modelIndex, double[] values, API.ctransform extrinsic, bool unified)
        {
            int length = unified ? 7 : 11;
            Validate(values, length);
            int width = ImageSize(values[length - 2]), height = ImageSize(values[length - 1]);
            var intrinsic = new double[length - 2];
            Array.Copy(values, intrinsic, intrinsic.Length);
            return Record(index, modelIndex, width, height, unified ? "Unified" : "PDM",
                unified ? "fx,fy,cx,cy,xi" : "fx,fy,cx,cy,k1,k2,p1,p2,k3",
                intrinsic, intrinsic.Length, extrinsic.rotation, extrinsic.translation);
        }

        private static int ImageSize(double value)
        {
            if (value <= 0 || value > int.MaxValue || value != Math.Truncate(value))
                throw new InvalidOperationException("Invalid image size.");
            return (int)value;
        }

        private static CameraRecord Record(int index, int modelIndex, int width, int height,
            string model, string order, double[] intrinsic, int length, double[] rotation, double[] translation)
        {
            Validate(intrinsic, length);
            Validate(rotation, 9);
            Validate(translation, 3);
            if (width <= 0 || height <= 0 || intrinsic[0] <= 0 || intrinsic[1] <= 0)
                throw new InvalidOperationException("Invalid focal length or image size.");
            return new CameraRecord { cameraIndex = index, modelIndex = modelIndex, width = width, height = height,
                model = model, intrinsicOrder = order, intrinsic = intrinsic, rotation = rotation, translation = translation };
        }

        private static void Validate(double[] values, int length)
        {
            if (values == null || values.Length != length || Array.Exists(values, value => !Finite(value)))
                throw new InvalidOperationException("Missing or invalid calibration values.");
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private void Save(Report report)
        {
            var now = DateTime.UtcNow;
            report.capturedAtUtc = now.ToString("O");
            try
            {
                string file = "camera_calibration_" + now.ToString("yyyyMMdd_HHmmss_fff") + ".json";
                string path = Path.Combine(Application.persistentDataPath, file);
                File.WriteAllText(path, JsonUtility.ToJson(report, true));
                string summary = "RGB " + report.rgb.status + " | ToF " + report.tof.status +
                    "\nSEUCM " + report.fisheyeSeucm.status + " (" + report.fisheyeSeucm.cameraCount + " cameras)" +
                    "\nLegacy Unified " + report.fisheyeUnified.status + " | PDM " + report.fisheyePdm.status;
                Show(report.status + "\n" + summary + "\nSaved " + file);
                Debug.Log("[Calibration] " + report.status + " saved " + path + "\n" + summary, this);
            }
            catch (Exception error)
            {
                Show("Could not save calibration. See the device log.");
                Debug.LogException(error, this);
            }
        }

        private void Show(string message)
        {
            if (statusText != null) statusText.text = message;
        }
    }
}
