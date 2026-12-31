
namespace Singray.Foundation
{
    #region AR glasses camera

    public sealed class XvARCameraManager
    {
        private static XvARCameraManager xvARCameraManager;

        public static XvARCameraManager GetXvARCameraManager() {
            if (xvARCameraManager==null) {
                xvARCameraManager=new XvARCameraManager();
            }
            return xvARCameraManager;
        }

        private XvARCameraManager () { }

        

        private XvCameraBase frameBase;
        private bool isOn;
        private int lastUpdateFrame = -1;
        internal bool HasFreshFrame => isOn && frameBase != null && frameBase.IsOpen;

        internal System.Threading.Tasks.Task<bool> StopForDevice()
        {
            StopCapture();
            return XvARCamera.QueueNativeStop(API.RequestRgbStop);
        }

        public bool IsOn { get { return isOn; } }
        public void StartCapture(XvARCameraParameter xvARCameraParameter)
        {
#if UNITY_EDITOR
            return;
#endif
            if (IsOn)
            {
                return;
            }

            //StopCapture();
            frameBase = new XvARCamera(xvARCameraParameter, FrameArrived);
            isOn = true;
            frameBase.StartCapture();
        }

        public void StopCapture()
        {
#if UNITY_EDITOR
            return;
#endif
            var current = frameBase;
            frameBase = null;
            isOn = false;
            current?.StopCapture();
        }



        private void FrameArrived(cameraData cameraData)
        {
            XvCameraManager.onARCameraStreamFrameArrived?.Invoke(cameraData);
        }

        public void Update()
        {
            if (!IsOn)
            {
                return;
            }
#if UNITY_EDITOR
            return;
#endif
            // Several scene managers can drive this shared reader in the same Unity frame.
            int frame = UnityEngine.Time.frameCount;
            if (lastUpdateFrame == frame) return;
            lastUpdateFrame = frame;
            frameBase?.Update();
        }
    }

    #endregion
}
