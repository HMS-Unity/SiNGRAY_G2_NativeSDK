using UnityEngine;

namespace Singray.Foundation
{
    public sealed class XvStereoCameraManager
    {
        private static readonly XvStereoCameraManager[] channels = new XvStereoCameraManager[4];
        private XvStereoCamera reader;
        private StereoCameraIndex index;
        private int lastFrame = -1;

        private XvStereoCameraManager() { }

        public static XvStereoCameraManager GetXvStereoCameraManager(bool left) => Get(left ? 0 : 1);

        private static XvStereoCameraManager Get(int channel) =>
            channels[channel] ?? (channels[channel] = new XvStereoCameraManager());

        internal static int Channel(XvCameraStreamType stream)
        {
            switch (stream)
            {
                case XvCameraStreamType.LeftStereoCameraStream: return 0;
                case XvCameraStreamType.RightStereoCameraStream: return 1;
                case XvCameraStreamType.Fisheye2: return 2;
                case XvCameraStreamType.Fisheye3: return 3;
                default: return -1;
            }
        }

        internal static void Start(int channel)
        {
            var manager = Get(channel);
            if (!manager.IsOn)
                manager.StartCapture(new XvStereoCameraParameter { cameraIndex = (StereoCameraIndex)channel });
        }

        internal static void Stop(int channel) => channels[channel]?.StopCapture();
        internal static bool Running(int channel) => channels[channel]?.IsOn == true;

        internal static void UpdateAll()
        {
            foreach (var manager in channels) manager?.Update();
        }

        public bool IsOn => reader != null && reader.IsOpen;

        public void StartCapture(XvStereoCameraParameter xvStereoCameraParameter)
        {
#if UNITY_EDITOR
            if (!XvStereoNative.Ready()) return;
#endif
            if (IsOn) return;
            index = xvStereoCameraParameter.cameraIndex;
            reader = new XvStereoCamera(xvStereoCameraParameter, FrameArrived);
            lastFrame = -1;
            reader.StartCapture();
        }

        public void StopCapture()
        {
            reader?.StopCapture();
            reader = null;
        }

        private void FrameArrived(cameraData data)
        {
            switch (index)
            {
                case StereoCameraIndex.LeftEye: XvCameraManager.onLeftStereoStreamFrameArrived?.Invoke(data); break;
                case StereoCameraIndex.RightEye: XvCameraManager.onRightStereoStreamFrameArrived?.Invoke(data); break;
                case StereoCameraIndex.Camera2: XvCameraManager.onFisheye2FrameArrived?.Invoke(data); break;
                case StereoCameraIndex.Camera3: XvCameraManager.onFisheye3FrameArrived?.Invoke(data); break;
            }
        }

        public void Update()
        {
            // Multiple camera managers can drive the same physical channel.
            if (!IsOn || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            reader.Update();
        }
    }
}
