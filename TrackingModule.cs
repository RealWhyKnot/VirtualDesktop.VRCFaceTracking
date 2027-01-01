using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using VRCFaceTracking;
using VRCFaceTracking.Core.Library;
using VRCFaceTracking.Core.Params.Data;
using VRCFaceTracking.Core.Params.Expressions;

namespace VirtualDesktop.FaceTracking
{
    public unsafe class TrackingModule : ExtTrackingModule
    {
        #region Constants
        private const string BodyStateMapName = "VirtualDesktop.BodyState";
        private const string BodyStateEventName = "VirtualDesktop.BodyStateEvent";
        #endregion

        #region Fields
        private readonly object _resourceLock = new object();
        private readonly string _bodyStateMapName;
        private readonly string _bodyStateEventName;
        private MemoryMappedFile _mappedFile;
        private MemoryMappedViewAccessor _mappedView;
        private FaceState* _faceState;
        private bool _pointerAcquired;
        private bool _eyeAvailable, _expressionAvailable;
        private EventWaitHandle _faceStateEvent;
        private bool? _isTracking = null;
        private long _eyeFollowingLostTicks;
        #endregion

        #region Constructors
        public TrackingModule() : this(BodyStateMapName, BodyStateEventName)
        {
        }

        protected TrackingModule(string bodyStateMapName, string bodyStateEventName)
        {
            _bodyStateMapName = bodyStateMapName;
            _bodyStateEventName = bodyStateEventName;
        }
        #endregion

        #region Properties
        private bool? IsTracking
        {
            get { return _isTracking; }
            set
            {
                if (value != _isTracking)
                {
                    _isTracking = value;
                    if ((bool)value)
                    {
                        Logger.LogInformation("[VirtualDesktop] Tracking is now active!");
                    }
                    else
                    {
                        Logger.LogWarning("[VirtualDesktop] Tracking is not active. Make sure you are connected to your computer, 'Forward tracking data to PC' is checked in the Streaming tab and that a VR game or SteamVR is launched.");
                    }
                }
            }
        }
        #endregion

        #region Overrides
        public override (bool SupportsEye, bool SupportsExpression) Supported => (true, true);

        public override (bool eyeSuccess, bool expressionSuccess) Initialize(bool eyeAvailable, bool expressionAvailable)
        {
            ModuleInformation.Name = "Virtual Desktop";

            var stream = GetType().Assembly.GetManifestResourceStream("VirtualDesktop.FaceTracking.Resources.Logo256.png");
            if (stream != null)
            {
                ModuleInformation.StaticImages = new List<Stream> { stream };
            }

            lock (_resourceLock)
            {
                try
                {
                    ReleaseResourcesLocked();

                    var size = Marshal.SizeOf<FaceState>();
                    _mappedFile = MemoryMappedFile.OpenExisting(_bodyStateMapName, MemoryMappedFileRights.ReadWrite);
                    _mappedView = _mappedFile.CreateViewAccessor(0, size);

                    byte* ptr = null;
                    _mappedView.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
                    _pointerAcquired = true;
                    _faceState = (FaceState*)ptr;

                    _faceStateEvent = EventWaitHandle.OpenExisting(_bodyStateEventName);
                }
                catch
                {
                    ReleaseResourcesLocked();
                    Logger?.LogError("[VirtualDesktop] Failed to open MemoryMappedFile. Make sure the Virtual Desktop Streamer (v1.30 or later) is running.");
                    return (false, false);
                }

                (_eyeAvailable, _expressionAvailable) = (eyeAvailable, expressionAvailable);
                return (_eyeAvailable, _expressionAvailable);
            }
        }

        public override void Update()
        {
            if (Status != ModuleState.Active)
            {
                Thread.Sleep(10);
                return;
            }

            EventWaitHandle faceStateEvent;
            lock (_resourceLock)
            {
                faceStateEvent = _faceStateEvent;
            }

            if (faceStateEvent == null)
            {
                Thread.Sleep(10);
                return;
            }

            bool signaled;
            try
            {
                signaled = faceStateEvent.WaitOne(50);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            FaceState snapshot;
            bool hasState;
            bool eyeAvailable;
            bool expressionAvailable;
            lock (_resourceLock)
            {
                if (_faceState != null)
                {
                    snapshot = *_faceState;
                    hasState = true;
                    eyeAvailable = _eyeAvailable;
                    expressionAvailable = _expressionAvailable;
                }
                else
                {
                    snapshot = default;
                    hasState = false;
                    eyeAvailable = false;
                    expressionAvailable = false;
                }
            }

            if (!hasState)
            {
                return;
            }

            if (signaled)
            {
                UpdateTracking(ref snapshot, eyeAvailable, expressionAvailable);
            }
            else
            {
                IsTracking = snapshot.LeftEyeIsValid || snapshot.RightEyeIsValid || snapshot.IsEyeFollowingBlendshapesValid || (snapshot.FaceFlags & 0b0001) != 0;
            }
        }

        public override void Teardown()
        {
            lock (_resourceLock)
            {
                ReleaseResourcesLocked();
                _isTracking = null;
            }
        }
        #endregion

        #region Methods
        private void ReleaseResourcesLocked()
        {
            _faceState = null;

            if (_pointerAcquired)
            {
                _pointerAcquired = false;
                _mappedView?.SafeMemoryMappedViewHandle.ReleasePointer();
            }

            if (_mappedView != null)
            {
                _mappedView.Dispose();
                _mappedView = null;
            }

            if (_mappedFile != null)
            {
                _mappedFile.Dispose();
                _mappedFile = null;
            }

            if (_faceStateEvent != null)
            {
                _faceStateEvent.Dispose();
                _faceStateEvent = null;
            }
        }

        /// <summary>
        /// Credit https://github.com/regzo2/VRCFaceTracking-QuestProOpenXR for calculations on converting from OpenXR weigths to VRCFT shapes
        /// </summary>
        private void UpdateTracking(ref FaceState faceState, bool eyeAvailable, bool expressionAvailable)
        {
            var isTracking = false;

            fixed (float* expressions = faceState.ExpressionWeights)
            {
                TrackEyeFollowing(faceState.IsEyeFollowingBlendshapesValid, (faceState.FaceFlags & 0b0001) != 0);

                if (eyeAvailable && (faceState.LeftEyeIsValid || faceState.RightEyeIsValid))
                {
                    var leftEyePose = faceState.LeftEyePose;
                    var rightEyePose = faceState.RightEyePose;
                    UpdateEyeData(UnifiedTracking.Data.Eye, leftEyePose.Orientation, rightEyePose.Orientation);
                    isTracking = true;
                }

                if (eyeAvailable && ((faceState.FaceFlags & 0b0001) != 0 || faceState.IsEyeFollowingBlendshapesValid))
                {
                    UpdateEyeExpressions(UnifiedTracking.Data.Eye, UnifiedTracking.Data.Shapes, expressions);
                    isTracking = true;
                }

                if (expressionAvailable && (faceState.FaceFlags & 0b0001) != 0)
                {
                    UpdateMouthExpressions(UnifiedTracking.Data.Shapes, expressions, faceState.FaceFlags);
                    isTracking = true;
                }
            }
            IsTracking = isTracking;
        }

        private void TrackEyeFollowing(bool eyeFollowingValid, bool faceValid)
        {
            if (!eyeFollowingValid && faceValid)
            {
                if (_eyeFollowingLostTicks == 0)
                {
                    _eyeFollowingLostTicks = Stopwatch.GetTimestamp();
                }
                return;
            }

            if (_eyeFollowingLostTicks != 0)
            {
                var lostMs = (Stopwatch.GetTimestamp() - _eyeFollowingLostTicks) * 1000.0 / Stopwatch.Frequency;
                _eyeFollowingLostTicks = 0;
                if (lostMs >= 100)
                {
                    Logger.LogDebug("[VirtualDesktop] Eye-following blendshapes were invalid for {Ms:N0} ms while the face was tracked", lostMs);
                }
            }
        }

        private void UpdateEyeData(UnifiedEyeData eye, Quaternion orientationL, Quaternion orientationR)
        {
            #region Eye Data to UnifiedEye

            eye.Right.Gaze = orientationR.Cartesian();
            eye.Left.Gaze = orientationL.Cartesian();

            // Eye dilation code, automated process maybe?
            eye.Left.PupilDiameter_MM = 5f;
            eye.Right.PupilDiameter_MM = 5f;

            // Force the normalization values of Dilation to fit avg. pupil values.
            eye._minDilation = 0;
            eye._maxDilation = 10;

            #endregion
        }

        private void UpdateEyeExpressions(UnifiedEyeData eye, UnifiedExpressionShape[] unifiedExpressions, float* expressions)
        {
            #region Eye Openness parsing

            eye.Left.Openness = 1f - Math.Clamp
            (
                expressions[(int)Expressions.EyesClosedL] + expressions[(int)Expressions.EyesClosedL] * expressions[(int)Expressions.LidTightenerL],
                0f, 1f
            );
            eye.Right.Openness = 1f - Math.Clamp
            (
                expressions[(int)Expressions.EyesClosedR] + expressions[(int)Expressions.EyesClosedR] * expressions[(int)Expressions.LidTightenerR],
                0f, 1f
            );

            #endregion

            // Eye Expressions Set
            unifiedExpressions[(int)UnifiedExpressions.EyeWideLeft].Weight = expressions[(int)Expressions.UpperLidRaiserL];
            unifiedExpressions[(int)UnifiedExpressions.EyeWideRight].Weight = expressions[(int)Expressions.UpperLidRaiserR];

            unifiedExpressions[(int)UnifiedExpressions.EyeSquintLeft].Weight = expressions[(int)Expressions.LidTightenerL];
            unifiedExpressions[(int)UnifiedExpressions.EyeSquintRight].Weight = expressions[(int)Expressions.LidTightenerR];

            // Brow Expressions Set
            unifiedExpressions[(int)UnifiedExpressions.BrowInnerUpLeft].Weight = expressions[(int)Expressions.InnerBrowRaiserL];
            unifiedExpressions[(int)UnifiedExpressions.BrowInnerUpRight].Weight = expressions[(int)Expressions.InnerBrowRaiserR];
            unifiedExpressions[(int)UnifiedExpressions.BrowOuterUpLeft].Weight = expressions[(int)Expressions.OuterBrowRaiserL];
            unifiedExpressions[(int)UnifiedExpressions.BrowOuterUpRight].Weight = expressions[(int)Expressions.OuterBrowRaiserR];

            unifiedExpressions[(int)UnifiedExpressions.BrowPinchLeft].Weight = expressions[(int)Expressions.BrowLowererL];
            unifiedExpressions[(int)UnifiedExpressions.BrowLowererLeft].Weight = expressions[(int)Expressions.BrowLowererL];
            unifiedExpressions[(int)UnifiedExpressions.BrowPinchRight].Weight = expressions[(int)Expressions.BrowLowererR];
            unifiedExpressions[(int)UnifiedExpressions.BrowLowererRight].Weight = expressions[(int)Expressions.BrowLowererR];
        }

        private void UpdateMouthExpressions(UnifiedExpressionShape[] unifiedExpressions, float* expressions, byte faceFlags)
        {
            // Jaw Expression Set                        
            unifiedExpressions[(int)UnifiedExpressions.JawOpen].Weight = expressions[(int)Expressions.JawDrop];
            unifiedExpressions[(int)UnifiedExpressions.JawLeft].Weight = expressions[(int)Expressions.JawSidewaysLeft];
            unifiedExpressions[(int)UnifiedExpressions.JawRight].Weight = expressions[(int)Expressions.JawSidewaysRight];
            unifiedExpressions[(int)UnifiedExpressions.JawForward].Weight = expressions[(int)Expressions.JawThrust];

            // Mouth Expression Set   
            unifiedExpressions[(int)UnifiedExpressions.MouthClosed].Weight = expressions[(int)Expressions.LipsToward];

            unifiedExpressions[(int)UnifiedExpressions.MouthUpperLeft].Weight = expressions[(int)Expressions.MouthLeft];
            unifiedExpressions[(int)UnifiedExpressions.MouthLowerLeft].Weight = expressions[(int)Expressions.MouthLeft];
            unifiedExpressions[(int)UnifiedExpressions.MouthUpperRight].Weight = expressions[(int)Expressions.MouthRight];
            unifiedExpressions[(int)UnifiedExpressions.MouthLowerRight].Weight = expressions[(int)Expressions.MouthRight];

            unifiedExpressions[(int)UnifiedExpressions.MouthCornerPullLeft].Weight = expressions[(int)Expressions.LipCornerPullerL];
            unifiedExpressions[(int)UnifiedExpressions.MouthCornerSlantLeft].Weight = expressions[(int)Expressions.LipCornerPullerL]; // Slant (Sharp Corner Raiser) is baked into Corner Puller.
            unifiedExpressions[(int)UnifiedExpressions.MouthCornerPullRight].Weight = expressions[(int)Expressions.LipCornerPullerR];
            unifiedExpressions[(int)UnifiedExpressions.MouthCornerSlantRight].Weight = expressions[(int)Expressions.LipCornerPullerR]; // Slant (Sharp Corner Raiser) is baked into Corner Puller.
            unifiedExpressions[(int)UnifiedExpressions.MouthFrownLeft].Weight = expressions[(int)Expressions.LipCornerDepressorL];
            unifiedExpressions[(int)UnifiedExpressions.MouthFrownRight].Weight = expressions[(int)Expressions.LipCornerDepressorR];

            unifiedExpressions[(int)UnifiedExpressions.MouthLowerDownLeft].Weight = expressions[(int)Expressions.LowerLipDepressorL];
            unifiedExpressions[(int)UnifiedExpressions.MouthLowerDownRight].Weight = expressions[(int)Expressions.LowerLipDepressorR];

            unifiedExpressions[(int)UnifiedExpressions.MouthUpperUpLeft].Weight = Math.Max(0, expressions[(int)Expressions.UpperLipRaiserL] - expressions[(int)Expressions.NoseWrinklerL]); // Workaround for upper lip up wierd tracking quirk.
            unifiedExpressions[(int)UnifiedExpressions.MouthUpperDeepenLeft].Weight = Math.Max(0, expressions[(int)Expressions.UpperLipRaiserL] - expressions[(int)Expressions.NoseWrinklerL]); // Workaround for upper lip up wierd tracking quirk.
            unifiedExpressions[(int)UnifiedExpressions.MouthUpperUpRight].Weight = Math.Max(0, expressions[(int)Expressions.UpperLipRaiserR] - expressions[(int)Expressions.NoseWrinklerR]); // Workaround for upper lip up wierd tracking quirk.
            unifiedExpressions[(int)UnifiedExpressions.MouthUpperDeepenRight].Weight = Math.Max(0, expressions[(int)Expressions.UpperLipRaiserR] - expressions[(int)Expressions.NoseWrinklerR]); // Workaround for upper lip up wierd tracking quirk.

            unifiedExpressions[(int)UnifiedExpressions.MouthRaiserUpper].Weight = expressions[(int)Expressions.ChinRaiserT];
            unifiedExpressions[(int)UnifiedExpressions.MouthRaiserLower].Weight = expressions[(int)Expressions.ChinRaiserB];

            unifiedExpressions[(int)UnifiedExpressions.MouthDimpleLeft].Weight = expressions[(int)Expressions.DimplerL];
            unifiedExpressions[(int)UnifiedExpressions.MouthDimpleRight].Weight = expressions[(int)Expressions.DimplerR];

            unifiedExpressions[(int)UnifiedExpressions.MouthTightenerLeft].Weight = expressions[(int)Expressions.LipTightenerL];
            unifiedExpressions[(int)UnifiedExpressions.MouthTightenerRight].Weight = expressions[(int)Expressions.LipTightenerR];

            unifiedExpressions[(int)UnifiedExpressions.MouthPressLeft].Weight = expressions[(int)Expressions.LipPressorL];
            unifiedExpressions[(int)UnifiedExpressions.MouthPressRight].Weight = expressions[(int)Expressions.LipPressorR];

            unifiedExpressions[(int)UnifiedExpressions.MouthStretchLeft].Weight = expressions[(int)Expressions.LipStretcherL];
            unifiedExpressions[(int)UnifiedExpressions.MouthStretchRight].Weight = expressions[(int)Expressions.LipStretcherR];

            // Lip Expression Set   
            unifiedExpressions[(int)UnifiedExpressions.LipPuckerUpperRight].Weight = expressions[(int)Expressions.LipPuckerR];
            unifiedExpressions[(int)UnifiedExpressions.LipPuckerLowerRight].Weight = expressions[(int)Expressions.LipPuckerR];
            unifiedExpressions[(int)UnifiedExpressions.LipPuckerUpperLeft].Weight = expressions[(int)Expressions.LipPuckerL];
            unifiedExpressions[(int)UnifiedExpressions.LipPuckerLowerLeft].Weight = expressions[(int)Expressions.LipPuckerL];

            unifiedExpressions[(int)UnifiedExpressions.LipFunnelUpperLeft].Weight = expressions[(int)Expressions.LipFunnelerLt];
            unifiedExpressions[(int)UnifiedExpressions.LipFunnelUpperRight].Weight = expressions[(int)Expressions.LipFunnelerRt];
            unifiedExpressions[(int)UnifiedExpressions.LipFunnelLowerLeft].Weight = expressions[(int)Expressions.LipFunnelerLb];
            unifiedExpressions[(int)UnifiedExpressions.LipFunnelLowerRight].Weight = expressions[(int)Expressions.LipFunnelerRb];

            unifiedExpressions[(int)UnifiedExpressions.LipSuckUpperLeft].Weight = SafeUpperLipSuck(expressions[(int)Expressions.UpperLipRaiserL], expressions[(int)Expressions.LipSuckLt]);
            unifiedExpressions[(int)UnifiedExpressions.LipSuckUpperRight].Weight = SafeUpperLipSuck(expressions[(int)Expressions.UpperLipRaiserR], expressions[(int)Expressions.LipSuckRt]);
            unifiedExpressions[(int)UnifiedExpressions.LipSuckLowerLeft].Weight = expressions[(int)Expressions.LipSuckLb];
            unifiedExpressions[(int)UnifiedExpressions.LipSuckLowerRight].Weight = expressions[(int)Expressions.LipSuckRb];

            // Cheek Expression Set   
            unifiedExpressions[(int)UnifiedExpressions.CheekPuffLeft].Weight = expressions[(int)Expressions.CheekPuffL];
            unifiedExpressions[(int)UnifiedExpressions.CheekPuffRight].Weight = expressions[(int)Expressions.CheekPuffR];
            unifiedExpressions[(int)UnifiedExpressions.CheekSuckLeft].Weight = expressions[(int)Expressions.CheekSuckL];
            unifiedExpressions[(int)UnifiedExpressions.CheekSuckRight].Weight = expressions[(int)Expressions.CheekSuckR];
            unifiedExpressions[(int)UnifiedExpressions.CheekSquintLeft].Weight = expressions[(int)Expressions.CheekRaiserL];
            unifiedExpressions[(int)UnifiedExpressions.CheekSquintRight].Weight = expressions[(int)Expressions.CheekRaiserR];

            // Nose Expression Set             
            unifiedExpressions[(int)UnifiedExpressions.NoseSneerLeft].Weight = expressions[(int)Expressions.NoseWrinklerL];
            unifiedExpressions[(int)UnifiedExpressions.NoseSneerRight].Weight = expressions[(int)Expressions.NoseWrinklerR];

            // Tongue Expression Set   
            // Future placeholder
            if ((faceFlags & 0b0010) != 0)
            {
                unifiedExpressions[(int)UnifiedExpressions.TongueOut].Weight = expressions[63];
                unifiedExpressions[(int)UnifiedExpressions.TongueLeft].Weight = expressions[64];
                unifiedExpressions[(int)UnifiedExpressions.TongueRight].Weight = expressions[65];
                unifiedExpressions[(int)UnifiedExpressions.TongueUp].Weight = expressions[66];
                unifiedExpressions[(int)UnifiedExpressions.TongueDown].Weight = expressions[67];
            }
            else
            {
                unifiedExpressions[(int)UnifiedExpressions.TongueOut].Weight = expressions[(int)Expressions.TongueOut];
                unifiedExpressions[(int)UnifiedExpressions.TongueCurlUp].Weight = expressions[(int)Expressions.TongueTipAlveolar];
            }
        }

        private static float SafeUpperLipSuck(float upperLipRaiser, float lipSuck)
        {
            var clampedRaiser = float.IsFinite(upperLipRaiser) ? Math.Clamp(upperLipRaiser, 0f, 1f) : 0f;
            var safeLipSuck = float.IsFinite(lipSuck) ? lipSuck : 0f;
            return Math.Min(1f - (float)Math.Pow(clampedRaiser, 1f / 6f), safeLipSuck);
        }
        #endregion
    }
}