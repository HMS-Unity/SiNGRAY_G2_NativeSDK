using AOT;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
namespace Singray.Foundation
{
    /// <summary>
    /// Scans spatial meshes
    /// </summary>
    public sealed class XvSpatialMeshManager : MonoBehaviour
    {
        private XvSpatialMeshManager() { }
        [SerializeField]
        private XvCameraManager cameraManager;


        public XvCameraManager CameraManager
        {
            get
            {

                if (cameraManager == null)
                {
                    cameraManager = FindObjectOfType<XvCameraManager>();
                }

                if (cameraManager == null)
                {
                    cameraManager = new GameObject("XvCameraManager").AddComponent<XvCameraManager>();
                }
                return cameraManager;

            }
        }

        public static int meshSurfaceId;
        private static volatile bool isCreatMesh;
        private static readonly HashSet<XvSpatialMeshManager> detectionOwners = new HashSet<XvSpatialMeshManager>();
        private static int generation, acceptingGeneration;
        private static Task<bool> transition = Task.FromResult(true);
        internal static bool TransitionPending => !transition.IsCompleted;
        internal static bool ReleasedForSwitch => !TransitionPending && !TofTransitions.MeshActive;
        private static Func<bool> readyNative = NativeReady;
        // The native service keeps the callback for the entire scan.
        private static readonly API.xslam_surface_callback callback = OnStartSurfaceCallback;
        private static Func<int> startNative = () => API.xslam_start_surface_callback(true, false, callback);
        private static Action<bool> enableNative = enabled =>
        {
            if (!API.SetSurfaceReconstruction(enabled, meshSurfaceId))
                throw new InvalidOperationException($"Surface toggle rejected: enabled={enabled} id={meshSurfaceId}");
        };

        public static event Action<NowXslamSurface> meshChanged;


        private bool isDetecting;
        private Coroutine startRoutine;
        internal bool IsStarting => startRoutine != null;
        public bool IsDetecting
        {
            get { return isDetecting; }
        }


        /// <summary>
        /// Start spatial mesh scanning
        /// </summary>
        public void StartMeshDetection()
        {
            if (isActiveAndEnabled && !isDetecting && startRoutine == null)
            {
                Debug.Log("[MESH-LIFE] start requested; waiting for SDK readiness.");
                startRoutine = StartCoroutine(StartDetectionWhenReady(Time.realtimeSinceStartup + 10f));
            }
        }

        private static bool NativeReady()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return API.xslam_ready();
#else
            return false;
#endif
        }

        private IEnumerator StartDetectionWhenReady(float deadline)
        {
            yield return null;
            try
            {
                RetryFailedStop();
                while (detectionOwners.Count == 0 && (TransitionPending || TofTransitions.Pending ||
                    TofTransitions.CameraActive || TofTransitions.PlaneActive ||
                    XvSpatialMapManager.HasPendingOperation || !readyNative()))
                {
                    if (XvSpatialMapManager.HasPendingOperation)
                        XvSpatialMapManager.CompleteInactiveOperation();
                    if (Time.realtimeSinceStartup >= deadline)
                    {
                        Debug.LogWarning("[MESH-LIFE] SDK or sensor readiness timeout.");
                        yield break;
                    }
                    yield return null;
                }
                if (detectionOwners.Count == 0 && !ReleasedForSwitch)
                {
                    Debug.LogWarning("[MESH-LIFE] Previous registration could not be released.");
                    yield break;
                }
                if (detectionOwners.Add(this) && detectionOwners.Count == 1)
                {
                    TofTransitions.MeshActive = true;
                    transition = Register(Interlocked.Increment(ref generation));
                }
                var registration = transition;
                deadline = Time.realtimeSinceStartup + 10f;
                while (!registration.IsCompleted)
                {
                    if (Time.realtimeSinceStartup >= deadline)
                    {
                        Debug.LogWarning("[MESH-LIFE] Native startup timed out. Cleanup queued.");
                        yield break;
                    }
                    yield return null;
                }
                if (!registration.Result || !detectionOwners.Contains(this)) yield break;
                isDetecting = true;
                Debug.Log($"[MESH-LIFE] scanning id={meshSurfaceId} owners={detectionOwners.Count}");
            }
            finally
            {
                if (!isDetecting) ReleaseOwner();
                startRoutine = null;
            }
        }

        // The shared task survives scene removal. Only the native calls run on a worker.
        private static async Task<bool> Register(int session)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                XvSpatialMapManager.PausePoseReads();
                try
                {
                    Debug.Log($"[MESH-LIFE] register session={session} posePaused=true");
                    bool started = await TofTransitions.Run(() =>
                    {
                        // The renderer stop flag does not join an in-flight pose read.
                        Thread.Sleep(60);
                        if (Volatile.Read(ref generation) != session) return false;
                        Volatile.Write(ref acceptingGeneration, session);
                        if (Volatile.Read(ref generation) != session) return false;
                        meshSurfaceId = startNative();
                        isCreatMesh = meshSurfaceId >= 0;
                        return isCreatMesh;
                    });
                    if (!started && generation == session)
                        Debug.LogWarning($"[MESH-LIFE] registration rejected id={meshSurfaceId}");
                    return started;
                }
                finally
                {
                    XvSpatialMapManager.ResumePoseReads();
                    Debug.Log($"[MESH-LIFE] pose resumed session={session} id={meshSurfaceId} elapsedMs={timer.ElapsedMilliseconds}");
                }
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[MESH-LIFE] registration failed: {error.Message}");
                return false;
            }
        }

        private static async Task<bool> Unregister(Task<bool> previous)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // Enqueue immediately, even if a scene was disabled during registration.
                // G2 removes the callback on stop. A restart requires a fresh callback ID.
                var release = TofTransitions.Run(() =>
                {
                    if (isCreatMesh) enableNative(false);
                    isCreatMesh = false;
                    return true;
                });
                await previous;
                await release;
                TofTransitions.MeshActive = false;
                Debug.Log($"[MESH-LIFE] released id={meshSurfaceId} elapsedMs={timer.ElapsedMilliseconds}");
                return true;
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[MESH-LIFE] unregister failed id={meshSurfaceId}: {error.Message}");
                return false;
            }
        }

        internal static void RetryFailedStop()
        {
            if (!TransitionPending && detectionOwners.Count == 0 && TofTransitions.MeshActive)
                transition = Unregister(transition);
        }

        private void ReleaseOwner()
        {
            if (!detectionOwners.Remove(this) || detectionOwners.Count != 0) return;
            Interlocked.Increment(ref generation);
            Volatile.Write(ref acceptingGeneration, 0);
            transition = Unregister(transition);
        }

        /// <summary>
        /// Stop spatial mesh scanning
        /// </summary>
        public void StopMeshDetection()
        {
            RetryFailedStop();
            if (startRoutine != null) StopCoroutine(startRoutine);
            startRoutine = null;
            isDetecting = false;
            ReleaseOwner();
        }

        private void OnDisable() => StopMeshDetection();

       

        /// <summary>
        /// Callback when a mesh is detected
        /// </summary>
        /// <param name="surfaces"></param>
        /// <param name="size"></param>
        [MonoPInvokeCallback(typeof(API.xslam_surface_callback))]
        public static void OnStartSurfaceCallback(IntPtr surfaces, int size)
        {
            // Native memory is borrowed for this callback only. Never destroy or retain it.
            int session = Volatile.Read(ref acceptingGeneration);
            if (surfaces == IntPtr.Zero || size <= 0 || size > 4096 || session == 0 || session != Volatile.Read(ref generation))
                return;
            try
            {
                int stride = Marshal.SizeOf(typeof(XslamSurface));
                for (int i = 0; i < size; i++)
                {
                    var item = (XslamSurface)Marshal.PtrToStructure(IntPtr.Add(surfaces, checked(i * stride)), typeof(XslamSurface));
                    if (item.verticesSize > 1000000 || item.trianglesSize > 2000000 ||
                        (item.verticesSize > 0 && (item.vertices == IntPtr.Zero || item.vertexNormals == IntPtr.Zero)) ||
                        (item.trianglesSize > 0 && item.triangles == IntPtr.Zero))
                        continue;
                    var vertices = new List<Vector3>((int)item.verticesSize);
                    var normals = new List<Vector3>((int)item.verticesSize);
                    var triangles = new List<Vector3uint>((int)item.trianglesSize);
                    bool valid = true;
                    for (int n = 0; n < item.verticesSize; n++)
                    {
                        var vertex = (Vector3)Marshal.PtrToStructure(IntPtr.Add(item.vertices, n * 12), typeof(Vector3));
                        var normal = (Vector3)Marshal.PtrToStructure(IntPtr.Add(item.vertexNormals, n * 12), typeof(Vector3));
                        if (!Finite(vertex) || !Finite(normal)) { valid = false; break; }
                        vertices.Add(vertex); normals.Add(normal);
                    }
                    if (!valid) continue;
                    for (int n = 0; n < item.trianglesSize; n++)
                    {
                        var triangle = (Vector3uint)Marshal.PtrToStructure(IntPtr.Add(item.triangles, n * 12), typeof(Vector3uint));
                        if (triangle.x >= item.verticesSize || triangle.y >= item.verticesSize || triangle.z >= item.verticesSize)
                        { valid = false; break; }
                        triangles.Add(triangle);
                    }
                    if (valid && session == Volatile.Read(ref generation))
                        getCreatMeshData(vertices, normals, triangles, item.mapId.ToString());
                }
            }
            catch (Exception e)
            {
                // Do not propagate managed subscriber/copy failures through the native ABI.
                Debug.LogWarning("[MESH-LIFE] callback rejected: " + e.Message);
            }
        }

        private static bool Finite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
            !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
            !float.IsNaN(value.z) && !float.IsInfinity(value.z);

        private static void getCreatMeshData(List<Vector3> vList0, List<Vector3> vList1, List<Vector3uint> tList1, string mapID)
        {
           // MyDebugTool.Log($"getCreatMeshData{vList0.Count}   {vList1.Count}   {tList1.Count}   {mapID}");

            //for (int i = 0; i < tList1.Count; i++)
            //{
            //    Debug.Log($"tList1[{i}]:{tList1[i].x},{tList1[i].y},{tList1[i].z}");
            //}

            if (mapID == "")
            {
                return;
            }
            NowXslamSurface surface = new NowXslamSurface();
            surface.vList0_t = vList0;
            surface.vList1_t = vList1;
            surface.vListt_t = tList1;
            surface.mapID = mapID;

            meshChanged?.Invoke(surface);
           
            //infoTxt.text += mapID + " | ";
            //infoTxt.text = nowSurfaceList.Count + "";
        }

        
        private void OnDestroy()
        {
            StopMeshDetection();
        }

        private void OnApplicationQuit()
        {
            StopMeshDetection();

        }
    }

    public class NowXslamSurface
    {
        public List<Vector3> vList0_t;//Vertex coordinates
        public List<Vector3> vList1_t;//Normals
        public List<Vector3uint> vListt_t;//Triangle indices
        public string mapID;
    }
    public struct Vector3uint
    {
        public uint x;
        public uint y;
        public uint z;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct XslamSurface
    {
        public uint mapId;
        public uint version;
        public uint id;

        public uint verticesSize;

        public IntPtr vertices;

        public IntPtr vertexNormals;

        public uint trianglesSize;

        public IntPtr triangles;

        public IntPtr textureCoordinates;
        public uint textureWidth;
        public uint textureHeight;
        //[MarshalAs(UnmanagedType.LPArray)] 
        //public byte[] textureRgba;
    };
}
