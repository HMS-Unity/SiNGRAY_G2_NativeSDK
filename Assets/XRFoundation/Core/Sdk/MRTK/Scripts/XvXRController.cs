using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Utilities;

using Unity.Profiling;
using UnityEngine;
using Singray;

namespace Singray.MixedReality.Toolkit.XvXR.Input
{
    [MixedRealityController(SupportedControllerType.ArticulatedHand, new[] { Handedness.Left, Handedness.Right })]
    public class XvXRController : BaseHand
    {
        /// <summary>
        /// Constructor for a XvXR Articulated Hand
        /// </summary>
        /// <param name="trackingState">Tracking state for the controller</param>
        /// <param name="controllerHandedness">Handedness of this controller (Left or Right)</param>
        /// <param name="inputSource">The origin of user input for this controller</param>
        /// <param name="interactions">The controller interaction map between physical inputs and the logical representation in MRTK</param>
        public XvXRController(
            Microsoft.MixedReality.Toolkit.TrackingState trackingState,
            Handedness controllerHandedness,
            IMixedRealityInputSource inputSource = null,
            MixedRealityInteractionMapping[] interactions = null)
            : base(trackingState, controllerHandedness, inputSource, interactions, new ArticulatedHandDefinition(inputSource, controllerHandedness))
        { }

        // Joint poses of the MRTK hand based on the XvXR hand data
        private readonly Dictionary<TrackedHandJoint, MixedRealityPose> jointPoses = new Dictionary<TrackedHandJoint, MixedRealityPose>();

        #region IMixedRealityHand Implementation

        /// <inheritdoc/>
        public override bool TryGetJoint(TrackedHandJoint joint, out MixedRealityPose pose) => jointPoses.TryGetValue(joint, out pose);

        #endregion IMixedRealityHand Implementation

        private ArticulatedHandDefinition handDefinition;
        internal ArticulatedHandDefinition HandDefinition => handDefinition ?? (handDefinition = Definition as ArticulatedHandDefinition);

        /// <summary>
        /// If true, the current joint pose supports far interaction via the default controller ray.  
        /// </summary>
        public override bool IsInPointingPose => HandDefinition.IsInPointingPose;

        /// <summary>
        /// If true, the hand is in air tap gesture, also called the pinch gesture.
        /// </summary>
        public bool IsPinching => HandDefinition.IsPinching;

        // Array of TrackedHandJoint names
        private static readonly TrackedHandJoint[] TrackedHandJointEnum = (TrackedHandJoint[])Enum.GetValues(typeof(TrackedHandJoint));

        // The XvXR AttachmentHand contains the joint poses for the current XvXR hand in frame. There is one AttachmentHand, either 
        // left or right, associated with a XvXRMotionArticulatedHand.
        private XvXRHand xvxrHand = null;

      


        private List<TrackedHandJoint> metacarpals = new List<TrackedHandJoint>
        {
            TrackedHandJoint.IndexMetacarpal,
            TrackedHandJoint.MiddleMetacarpal,
            TrackedHandJoint.RingMetacarpal,
        };

        /// <summary>
        /// Set the XvXR hands required for retrieving joint pose data.  A XvXR AttachmentHand contains AttachmentPointFlags which are equivalent to 
        /// MRTK's TrackedHandJoint.  The XvXR AttachmentHand contains all joint poses for a hand except the metacarpals.  The XvXR Hand is 
        /// used to retrieve the metacarpal joint poses.
        /// </summary>
        internal void SetAttachmentHands(XvXRHand xvhand)
        {
            // Set the XvXR hand with the corresponding handedness
            xvxrHand = xvhand;          
        }


        /// <summary>
        /// Adds the joint poses calculated from the NRSDK to the jointPoses Dictionary.
        /// </summary>
        private void SetJointPoses()
        {
            foreach (TrackedHandJoint joint in TrackedHandJointEnum)
            {
                if (xvxrHand != null && xvxrHand.GetHandState().isTracked)
                {
                    IsPositionAvailable = IsRotationAvailable = true;

                    HandJointID jointID = ConvertMRTKJointToXvXRJoint(joint);
                    // Get the pose of the XvXR joint
                    HandState hand= xvxrHand.GetHandState();
                    Pose p= hand.jointsPoseDict[jointID];
                    Vector3 forward = p.up;
                    Vector3 up = p.forward;
                    
                    // Set the pose calculated by the XvXR to a mixed reality pose
                    MixedRealityPose pose = new MixedRealityPose(p.position, Quaternion.LookRotation(forward, -up));
                    jointPoses[joint] = pose;
                }
                else
                {
                    IsPositionAvailable = IsRotationAvailable = false;

                    jointPoses[joint] = MixedRealityPose.ZeroIdentity;
                }
            }
        }



        /// <summary>
        /// Converts a TrackedHandJoint to a XvXR AttachmentPointFlag. An AttachmentPointFlag is XvXR's version of MRTK's TrackedHandJoint.
        /// </summary>
        /// <param name="joint">TrackedHandJoint to be mapped to a XvXR Hand Joint</param>
        /// <returns>XvXR AttachmentPointFlag pose</returns>
        static internal HandJointID ConvertMRTKJointToXvXRJoint(TrackedHandJoint joint)
        {
            switch (joint)
            {
                case TrackedHandJoint.Palm: return HandJointID.Palm;//AttachmentPointFlags.Palm;
                case TrackedHandJoint.Wrist: return HandJointID.Wrist;//AttachmentPointFlags.Wrist;

                case TrackedHandJoint.ThumbProximalJoint: return HandJointID.ThumbProximalJoint;//AttachmentPointFlags.ThumbProximalJoint;
                case TrackedHandJoint.ThumbDistalJoint: return HandJointID.ThumbDistalJoint;//AttachmentPointFlags.ThumbDistalJoint;
                case TrackedHandJoint.ThumbTip: return HandJointID.ThumbTip;//AttachmentPointFlags.ThumbTip;
                case TrackedHandJoint.ThumbMetacarpalJoint: return HandJointID.ThumbMetacarpalJoint;

                case TrackedHandJoint.IndexMetacarpal: return HandJointID.IndexMetacarpal;//AttachmentPointFlags.IndexKnuckle;
                case TrackedHandJoint.IndexKnuckle: return HandJointID.IndexKnuckle;//AttachmentPointFlags.IndexKnuckle;
                case TrackedHandJoint.IndexMiddleJoint: return HandJointID.IndexMiddleJoint;//.IndexMiddleJoint;
                case TrackedHandJoint.IndexDistalJoint: return HandJointID.IndexDistalJoint;//AttachmentPointFlags.IndexDistalJoint;
                case TrackedHandJoint.IndexTip: return HandJointID.IndexTip;//AttachmentPointFlags.IndexTip;

                case TrackedHandJoint.MiddleMetacarpal: return HandJointID.MiddleMetacarpal;
                case TrackedHandJoint.MiddleKnuckle: return HandJointID.MiddleKnuckle;//AttachmentPointFlags.MiddleKnuckle;
                case TrackedHandJoint.MiddleMiddleJoint: return HandJointID.MiddleMiddleJoint;//AttachmentPointFlags.MiddleMiddleJoint;
                case TrackedHandJoint.MiddleDistalJoint: return HandJointID.MiddleDistalJoint;//AttachmentPointFlags.MiddleDistalJoint;
                case TrackedHandJoint.MiddleTip: return HandJointID.MiddleTip;//AttachmentPointFlags.MiddleTip;

                case TrackedHandJoint.RingMetacarpal: return HandJointID.RingMetacarpal;//AttachmentPointFlags.RingKnuckle;
                case TrackedHandJoint.RingKnuckle: return HandJointID.RingKnuckle;//AttachmentPointFlags.RingKnuckle;
                case TrackedHandJoint.RingMiddleJoint: return HandJointID.RingMiddleJoint;//AttachmentPointFlags.RingMiddleJoint;
                case TrackedHandJoint.RingDistalJoint: return HandJointID.RingDistalJoint;//AttachmentPointFlags.RingDistalJoint;
                case TrackedHandJoint.RingTip: return HandJointID.RingTip;//AttachmentPointFlags.RingTip;

                case TrackedHandJoint.PinkyKnuckle: return HandJointID.PinkyKnuckle;//AttachmentPointFlags.PinkyKnuckle;
                case TrackedHandJoint.PinkyMiddleJoint: return HandJointID.PinkyMiddleJoint;//AttachmentPointFlags.PinkyMiddleJoint;
                case TrackedHandJoint.PinkyDistalJoint: return HandJointID.PinkyDistalJoint;//AttachmentPointFlags.PinkyDistalJoint;
                case TrackedHandJoint.PinkyTip: return HandJointID.PinkyTip;//AttachmentPointFlags.PinkyTip;
                case TrackedHandJoint.PinkyMetacarpal: return HandJointID.PinkyMetacarpal;

                // Metacarpals are not included in AttachmentPointFlags
                default: return HandJointID.Wrist;//AttachmentPointFlags.Wrist;
            }
        }

        private static readonly ProfilerMarker UpdateStatePerfMarker = new ProfilerMarker("[MRTK] XvXRMotionArticulatedHand.UpdateState");

        /// <summary>
        /// Updates the joint poses and interactions for the articulated hand.
        /// </summary>
        public void UpdateState()
        {

            // Debug.Log("XvXRController .........:UpdateState");
            using (UpdateStatePerfMarker.Auto())
            {
                // Get and set the joint poses provided by the XvXR Controller 
                SetJointPoses();

                // Update hand joints and raise event via handDefinition
                HandDefinition?.UpdateHandJoints(jointPoses);

                UpdateInteractions();

                UpdateVelocity();
                if(xvxrHand!=null){
                    //MyDebugTool.Log("XvXRController .........:"+(int)xvxrHand.HandEnum);
                }
               

               
            }
        }

        // G2 left-hand trim in headset space. The MR view is off-axis, so this is a
        // starting calibration, not an angle measured directly from the recording.
        private XvXRInput.LeftRaySettings leftRay;
        private Vector3 leftWebOffset;
        private float leftIndexAssist;
        private bool leftAnchorReady;

        private void AdjustLeftPointer(ref MixedRealityPose pointer, MixedRealityPose palm, Transform head)
        {
            if (leftRay == null)
            {
                var input = UnityEngine.Object.FindFirstObjectByType<XvXRInput>();
                leftRay = input != null ? input.LeftHandRay : new XvXRInput.LeftRaySettings();
            }
            float freezeDistance = leftRay.freezeDistanceMm * 0.001f;
            Vector3 knuckle = pointer.Position;
            Vector3 fromPalm = knuckle - palm.Position;
            float reach = fromPalm.sqrMagnitude;
            if (!(reach > .005f * .005f && reach < .12f * .12f))
            {
                // The SDK may temporarily return a missing joint at (0, 0, 100).
                pointer.Position = palm.Position;
                leftAnchorReady = false;
            }
            else
            {
                // Stop adapting before the tips meet. The ray can still be dragged
                // with the hand, without chasing the curling index finger or thumb.
                bool closing = TryGetJoint(TrackedHandJoint.ThumbTip, out var thumbTip)
                    && TryGetJoint(TrackedHandJoint.IndexTip, out var indexTip)
                    && (thumbTip.Position - indexTip.Position).sqrMagnitude < freezeDistance * freezeDistance;
                if (!closing && TryGetJoint(TrackedHandJoint.ThumbProximalJoint, out var thumb)
                    && TryGetJoint(TrackedHandJoint.IndexMiddleJoint, out var index))
                {
                    Vector3 web = thumb.Position - knuckle;
                    Vector3 finger = index.Position - knuckle;
                    if (web.sqrMagnitude > .012f * .012f && web.sqrMagnitude < .12f * .12f
                        && finger.sqrMagnitude > .012f * .012f && finger.sqrMagnitude < .08f * .08f)
                    {
                        // Anchor near the web, using the proximal joints rather than the tips.
                        Vector3 offset = Quaternion.Inverse(palm.Rotation) * Vector3.ClampMagnitude(web * leftRay.webOffsetRatio, leftRay.maxOffsetMm * 0.001f);
                        float lateral = Vector3.Dot(finger.normalized - pointer.Forward, head.right);
                        float assist = Mathf.Clamp(lateral * 6f, -leftRay.maxIndexAssistDegrees, leftRay.maxIndexAssistDegrees);
                        float blend = leftAnchorReady && leftRay.smoothingMs > 0f
                            ? 1f - Mathf.Exp(-Time.unscaledDeltaTime * 1000f / leftRay.smoothingMs)
                            : 1f;
                        leftWebOffset = Vector3.Lerp(leftWebOffset, offset, blend);
                        leftIndexAssist = Mathf.Lerp(leftIndexAssist, assist, blend);
                        leftAnchorReady = true;
                    }
                }
                if (leftAnchorReady)
                    pointer.Position += palm.Rotation * leftWebOffset;
            }

            float yaw = leftRay.inwardDegrees + (leftAnchorReady ? leftIndexAssist : 0f);
            pointer.Rotation = Quaternion.AngleAxis(yaw, head.up) * pointer.Rotation;
        }

        // Evaluate the left palm as a virtual right palm in the headset's mirror plane.
        // MRTK levels the pivot, so swapping only its handedness is asymmetric under roll.
        private Quaternion PointerRotation(Vector3 palm, Transform head)
        {
            Vector3 normal = GetPalmNormal();
            if (ControllerHandedness != Handedness.Left)
                return Aim(palm, normal, head, ControllerHandedness);

            // HandRay belongs to this controller. No live right hand or shared filter is needed.
            Vector3 axis = head.right;
            Vector3 mirroredPalm = head.position + Vector3.Reflect(palm - head.position, axis);
            Quaternion rotation = Aim(mirroredPalm, Vector3.Reflect(normal, axis), head, Handedness.Right).normalized;

            // Reflect the pitch-adjusted basis before the left-only web and index correction.
            return Quaternion.LookRotation(
                Vector3.Reflect(rotation * Vector3.forward, axis),
                Vector3.Reflect(rotation * Vector3.up, axis));
        }

        private Quaternion Aim(Vector3 palm, Vector3 normal, Transform head, Handedness side)
        {
            HandRay.Update(palm, normal, head, side);
            Quaternion rotation = Quaternion.LookRotation(HandRay.Ray.direction);
            rotation.x *= 0.8f; // Keep the existing G2 right-hand response.
            return rotation;
        }

        /// <summary>
        /// Updates the visibility of the hand ray and raises input system events based on joint pose data.
        /// </summary>
        protected void UpdateInteractions()
        {
            MixedRealityPose gripPose = jointPoses[TrackedHandJoint.Palm];
            MixedRealityPose pointerPose = gripPose;
            if (IsInPointingPose)
            {
                Transform head = CameraCache.Main.transform;
                pointerPose.Position = jointPoses[TrackedHandJoint.IndexKnuckle].Position;
                pointerPose.Rotation = PointerRotation(gripPose.Position, head);
                if (ControllerHandedness == Handedness.Left)
                    AdjustLeftPointer(ref pointerPose, gripPose, head);
            }
            else
            {
                leftAnchorReady = false;
            }

            CoreServices.InputSystem?.RaiseSourcePoseChanged(InputSource, this, gripPose);
           
            for (int i = 0; i < Interactions?.Length; i++)
            {
                switch (Interactions[i].InputType)
                {
                    case DeviceInputType.SpatialPointer:
                        Interactions[i].PoseData = pointerPose;
                        if (Interactions[i].Changed)
                        {
                            CoreServices.InputSystem?.RaisePoseInputChanged(InputSource, ControllerHandedness, Interactions[i].MixedRealityInputAction, pointerPose);
                        }
                        break;
                    case DeviceInputType.SpatialGrip:
                        Interactions[i].PoseData = gripPose;
                        if (Interactions[i].Changed)
                        {
                            CoreServices.InputSystem?.RaisePoseInputChanged(InputSource, ControllerHandedness, Interactions[i].MixedRealityInputAction, gripPose);
                        }
                        break;
                    case DeviceInputType.Select:
                    case DeviceInputType.TriggerPress:
                    case DeviceInputType.GripPress:
                        Interactions[i].BoolData = IsPinching;
                        if (Interactions[i].Changed)
                        {
                            if (Interactions[i].BoolData)
                            {
                                CoreServices.InputSystem?.RaiseOnInputDown(InputSource, ControllerHandedness, Interactions[i].MixedRealityInputAction);
                            }
                            else
                            {
                                CoreServices.InputSystem?.RaiseOnInputUp(InputSource, ControllerHandedness, Interactions[i].MixedRealityInputAction);
                            }
                        }
                        break;
                    case DeviceInputType.IndexFinger:
                        HandDefinition?.UpdateCurrentIndexPose(Interactions[i]);
                        break;
                    case DeviceInputType.ThumbStick:
                        HandDefinition?.UpdateCurrentTeleportPose(Interactions[i]);
                        break;
                }
            }
        }
    }
}
