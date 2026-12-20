using System;
using System.Runtime.InteropServices;

namespace XvXR.Foundation
{
    /// <summary>Read every camera/resolution in the SDK's extended SEUCM calibration.</summary>
    public static class XvFisheyeCalibration
    {
        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct SeucmCamera
        {
            public int cameraIndex, modelIndex, width, height;
            // Native SEUCM order; eu/ev are preserved independently of alpha/beta.
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public double[] intrinsic;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)] public double[] rotation;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public double[] translation;
        }

        [DllImport("launcher-calibration", EntryPoint = "launcher_read_fisheye_seucm_v1", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ReadNative(IntPtr output, int capacity, out int cameraCount);

        public static bool TryReadSeucm(out SeucmCamera[] cameras, out int cameraCount, out string error)
        {
            cameras = null; cameraCount = 0; error = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            const int capacity = 64;
            int stride = Marshal.SizeOf<SeucmCamera>();
            if (stride != 176) { error = "SEUCM managed ABI size mismatch"; return false; }
            IntPtr buffer = Marshal.AllocHGlobal(stride * capacity);
            try
            {
                int count = ReadNative(buffer, capacity, out int physicalCameras);
                if (count <= 0)
                {
                    error = "SEUCM native read failed (" + count + "): " + NativeError(count);
                    return false;
                }
                if (count > capacity || physicalCameras <= 0 || physicalCameras > 16 || count < physicalCameras)
                    throw new InvalidOperationException("Invalid SEUCM camera/model counts");
                var records = new SeucmCamera[count];
                var seen = new bool[physicalCameras, 4];
                for (int i = 0; i < count; i++)
                {
                    var camera = Marshal.PtrToStructure<SeucmCamera>(IntPtr.Add(buffer, stride * i));
                    if (camera.cameraIndex < 0 || camera.cameraIndex >= physicalCameras || camera.modelIndex < 0 || camera.modelIndex >= 4 || seen[camera.cameraIndex, camera.modelIndex])
                        throw new InvalidOperationException("Invalid or duplicate SEUCM camera/model index");
                    seen[camera.cameraIndex, camera.modelIndex] = true;
                    records[i] = camera;
                }
                for (int i = 0; i < physicalCameras; i++)
                    if (!seen[i, 0]) throw new InvalidOperationException("Missing SEUCM physical camera");
                cameras = records; cameraCount = physicalCameras;
                return true;
            }
            catch (Exception e) { error = e.GetType().Name + ": " + e.Message; return false; }
            finally { Marshal.FreeHGlobal(buffer); }
#else
            error = "SEUCM calibration requires the Android device.";
            return false;
#endif
        }

        private static string NativeError(int code)
        {
            switch (code)
            {
                case -1: return "Invalid output buffer";
                case -2: return "SDK not ready";
                case -3: return "Extended calibration read rejected";
                case -4: return "No extended camera calibration";
                case -5: return "SEUCM model is not available for every camera";
                case -6: return "Output capacity insufficient";
                case -7: return "SDK raised a native exception";
                default: return "Unexpected native return value";
            }
        }
    }
}
