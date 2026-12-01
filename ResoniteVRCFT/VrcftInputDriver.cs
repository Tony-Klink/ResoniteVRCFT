using Elements.Core;
using FrooxEngine;

namespace ResoniteVRCFT;

public enum EyeGazeProjectionMode
{
    /// <summary>
    /// Interprets VRCFT EyeX/EyeY as horizontal/vertical angles in radians.
    /// Exact match for ALXR's NormalizedGaze (Galaxy XR Android XR OpenXR eye gaze pose).
    /// </summary>
    EulerRadians,

    /// <summary>
    /// Interprets VRCFT EyeX/EyeY as normalized tangent vector components (x, y, 1).Normalized.
    /// </summary>
    Tangent,
}

public sealed record VrcftDriverSettings(
    bool Enabled,
    bool EnableEyeTracking,
    bool EnableFaceTracking,
    bool TrackInDesktop,
    bool EnablePupilTracking,
    bool UseCombinedEyeGaze,
    EyeGazeProjectionMode GazeMode,
    float EyeGazeHorizontalScale,
    float EyeGazeVerticalScale,
    float EyePitchOffsetDegrees,
    bool InvertEyeX,
    bool InvertEyeY,
    float TrackingTimeoutSeconds,
    int DevicePriority);

/// <summary>
/// Native FrooxEngine IInputDriver that maps VRCFaceTracking Unified Expressions v2 (ALXR / Galaxy XR)
/// directly to Resonite's Eyes and Mouth input devices so all standard Resonite avatars work out of the box.
/// </summary>
public sealed class VrcftInputDriver : IInputDriver, IDisposable
{
    private const float MaxEyeAngleRadians = 80f * (MathF.PI / 180f);

    private static readonly MouthParameterGroup[] AllMouthParameters =
    [
        MouthParameterGroup.JawPose,
        MouthParameterGroup.JawOpen,
        MouthParameterGroup.TonguePose,
        MouthParameterGroup.TongueRoll,
        MouthParameterGroup.LipRaise,
        MouthParameterGroup.LipHorizontal,
        MouthParameterGroup.SmileFrown,
        MouthParameterGroup.MouthDimple,
        MouthParameterGroup.MouthPout,
        MouthParameterGroup.LipOverturn,
        MouthParameterGroup.LipOverUnder,
        MouthParameterGroup.LipStretchTighten,
        MouthParameterGroup.LipsPress,
        MouthParameterGroup.CheekPuffSuck,
        MouthParameterGroup.CheekRaise,
        MouthParameterGroup.ChinRaise,
        MouthParameterGroup.NoseWrinkle,
    ];

    private readonly VrcftTrackingState _state;
    private readonly VrcftOscClient _oscClient;
    private readonly Func<VrcftDriverSettings> _getSettings;

    private InputInterface? _input;
    private Eyes? _eyes;
    private Mouth? _mouth;

    public int UpdateOrder => 100;

    public VrcftInputDriver(
        VrcftTrackingState state,
        VrcftOscClient oscClient,
        Func<VrcftDriverSettings> getSettings)
    {
        _state = state;
        _oscClient = oscClient;
        _getSettings = getSettings;
    }

    public void CollectDeviceInfos(DataTreeList list)
    {
        var eyeInfo = new DataTreeDictionary();
        eyeInfo.Add("Name", "VRCFaceTracking OSC (Galaxy XR)");
        eyeInfo.Add("Type", "Eye Tracking");
        eyeInfo.Add("Model", "VRCFaceTracking ALXR");
        list.Add(eyeInfo);

        var mouthInfo = new DataTreeDictionary();
        mouthInfo.Add("Name", "VRCFaceTracking OSC (Galaxy XR)");
        mouthInfo.Add("Type", "Lip Tracking");
        mouthInfo.Add("Model", "VRCFaceTracking ALXR");
        list.Add(mouthInfo);
    }

    public void RegisterInputs(InputInterface inputInterface)
    {
        _input = inputInterface;
        _eyes = new Eyes(inputInterface, "VRCFaceTracking OSC (Galaxy XR)", supportsPupilTracking: true);
        _mouth = new Mouth(inputInterface, "VRCFaceTracking OSC (Galaxy XR)", AllMouthParameters);

        // Start inactive until packets arrive so Resonite's fallback simulation/lipsync remains uninterrupted.
        _eyes.IsEyeTrackingActive = false;
        _eyes.IsDeviceActive = false;
        _eyes.SetTracking(false);

        _mouth.IsTracking = false;
        _mouth.IsDeviceActive = false;
    }

    public void UpdateInputs(float deltaTime)
    {
        if (_input is null || _eyes is null || _mouth is null)
        {
            return;
        }

        var settings = _getSettings();
        _eyes.Priority = settings.DevicePriority;
        _mouth.Priority = settings.DevicePriority;

        if (!settings.Enabled)
        {
            DisableEyes();
            DisableMouth();
            return;
        }

        UpdateEyes(settings);
        UpdateMouth(settings);
    }

    private void UpdateEyes(VrcftDriverSettings settings)
    {
        if (_eyes is null || _input is null)
        {
            return;
        }

        bool allowedInMode = _input.VR_Active || settings.TrackInDesktop;
        bool tracking = settings.EnableEyeTracking
            && allowedInMode
            && _state.IsEyeTrackingActive(settings.TrackingTimeoutSeconds);

        if (!tracking)
        {
            DisableEyes();
            return;
        }

        _eyes.IsDeviceActive = true;
        _eyes.IsEyeTrackingActive = true;
        _eyes.SetTracking(true);
        _eyes.Timestamp = _input.Engine.WorldManager.FocusedWorld?.Time.WorldTime ?? 0.0;

        float leftX = _state.EyeLeftX;
        float leftY = _state.EyeLeftY;
        float rightX = _state.EyeRightX;
        float rightY = _state.EyeRightY;

        float3 leftDir = ComputeGazeDirection(leftX, leftY, settings);
        float3 rightDir = ComputeGazeDirection(rightX, rightY, settings);
        float3 combinedDir = (leftDir + rightDir).Normalized;
        if (combinedDir.SqrMagnitude < 0.0001f)
        {
            combinedDir = float3.Forward;
        }

        if (settings.UseCombinedEyeGaze)
        {
            leftDir = combinedDir;
            rightDir = combinedDir;
        }

        _eyes.LeftEye.UpdateWithDirection(in leftDir);
        _eyes.RightEye.UpdateWithDirection(in rightDir);
        _eyes.CombinedEye.UpdateWithDirection(in combinedDir);

        _eyes.LeftEye.Openness = MathX.Clamp01(_state.EyeOpenLeft);
        _eyes.RightEye.Openness = MathX.Clamp01(_state.EyeOpenRight);
        _eyes.CombinedEye.Openness = (_eyes.LeftEye.Openness + _eyes.RightEye.Openness) * 0.5f;

        _eyes.LeftEye.Widen = MathX.Clamp01(_state.EyeWideLeft);
        _eyes.RightEye.Widen = MathX.Clamp01(_state.EyeWideRight);

        _eyes.LeftEye.Squeeze = MathX.Clamp01(_state.EyeSquintLeft);
        _eyes.RightEye.Squeeze = MathX.Clamp01(_state.EyeSquintRight);

        float leftBrowDown = MathX.Max(_state.BrowLowererLeft, _state.BrowPinchLeft);
        float rightBrowDown = MathX.Max(_state.BrowLowererRight, _state.BrowPinchRight);

        _eyes.LeftEye.Frown = MathX.Clamp01(leftBrowDown);
        _eyes.RightEye.Frown = MathX.Clamp01(rightBrowDown);

        _eyes.LeftEye.InnerBrowVertical = MathX.Clamp(_state.BrowInnerUpLeft - leftBrowDown, -1f, 1f);
        _eyes.LeftEye.OuterBrowVertical = MathX.Clamp(_state.BrowOuterUpLeft - leftBrowDown, -1f, 1f);
        _eyes.RightEye.InnerBrowVertical = MathX.Clamp(_state.BrowInnerUpRight - rightBrowDown, -1f, 1f);
        _eyes.RightEye.OuterBrowVertical = MathX.Clamp(_state.BrowOuterUpRight - rightBrowDown, -1f, 1f);

        // VRCFT PupilDiameterLeft/Right are in cm (mm * 0.1f); Resonite Eye.PupilDiameter is in meters.
        if (settings.EnablePupilTracking && _state.PupilDiameterLeft > 0f && _state.PupilDiameterRight > 0f)
        {
            float leftMeters = _state.PupilDiameterLeft * 0.01f;
            float rightMeters = _state.PupilDiameterRight * 0.01f;
            _eyes.LeftEye.PupilDiameter = leftMeters;
            _eyes.RightEye.PupilDiameter = rightMeters;
            _eyes.CombinedEye.PupilDiameter = (leftMeters + rightMeters) * 0.5f;
        }
        else
        {
            _eyes.LeftEye.PupilDiameter = null;
            _eyes.RightEye.PupilDiameter = null;
            _eyes.CombinedEye.PupilDiameter = null;
        }

        _eyes.ComputeCombinedEyeParameters();
        _eyes.FinishUpdate();
    }

    private void UpdateMouth(VrcftDriverSettings settings)
    {
        if (_mouth is null)
        {
            return;
        }

        bool tracking = settings.EnableFaceTracking
            && _state.IsFaceTrackingActive(settings.TrackingTimeoutSeconds);

        if (!tracking)
        {
            DisableMouth();
            return;
        }

        _mouth.IsDeviceActive = true;
        _mouth.IsTracking = true;

        // Jaw & mouth closed (matches FrooxEngine.SteamLinkOSC_Driver conventions)
        float jawX = MathX.Clamp(_state.JawRight - _state.JawLeft, -1f, 1f);
        float mouthClosed = MathX.Clamp01(_state.MouthClosed);
        float jawForward = MathX.Clamp01(_state.JawForward);
        _mouth.Jaw = new float3(jawX, -mouthClosed, jawForward);
        _mouth.JawOpen = MathX.Clamp01(_state.JawOpen - mouthClosed);

        // Tongue (Galaxy XR Android XR tracks Out, Left, Right, Up, Down)
        float tongueX = MathX.Clamp(_state.TongueRight - _state.TongueLeft, -1f, 1f);
        float tongueY = MathX.Clamp(_state.TongueUp - _state.TongueDown, -1f, 1f);
        float tongueZ = MathX.Clamp01(_state.TongueOut);
        _mouth.Tongue = new float3(tongueX, tongueY, tongueZ);
        _mouth.TongueRoll = MathX.Clamp01(_state.TongueRoll);

        // Smile / frown & dimple
        _mouth.MouthLeftSmileFrown = MathX.Clamp(_state.MouthCornerPullLeft - _state.MouthFrownLeft, -1f, 1f);
        _mouth.MouthRightSmileFrown = MathX.Clamp(_state.MouthCornerPullRight - _state.MouthFrownRight, -1f, 1f);
        _mouth.MouthLeftDimple = MathX.Clamp01(_state.MouthDimpleLeft);
        _mouth.MouthRightDimple = MathX.Clamp01(_state.MouthDimpleRight);

        // Cheeks & nose
        _mouth.CheekLeftPuffSuck = MathX.Clamp(_state.CheekPuffLeft - _state.CheekSuckLeft, -1f, 1f);
        _mouth.CheekRightPuffSuck = MathX.Clamp(_state.CheekPuffRight - _state.CheekSuckRight, -1f, 1f);
        _mouth.CheekLeftRaise = MathX.Clamp01(_state.CheekSquintLeft);
        _mouth.CheekRightRaise = MathX.Clamp01(_state.CheekSquintRight);
        _mouth.NoseWrinkleLeft = MathX.Clamp01(_state.NoseSneerLeft);
        _mouth.NoseWrinkleRight = MathX.Clamp01(_state.NoseSneerRight);

        // Lip raise & horizontal shift
        _mouth.LipUpperLeftRaise = MathX.Clamp01(_state.MouthUpperUpLeft);
        _mouth.LipUpperRightRaise = MathX.Clamp01(_state.MouthUpperUpRight);
        _mouth.LipLowerLeftRaise = MathX.Clamp01(_state.MouthLowerDownLeft);
        _mouth.LipLowerRightRaise = MathX.Clamp01(_state.MouthLowerDownRight);
        _mouth.LipUpperHorizontal = MathX.Clamp(_state.MouthUpperRight - _state.MouthUpperLeft, -1f, 1f);
        _mouth.LipLowerHorizontal = MathX.Clamp(_state.MouthLowerRight - _state.MouthLowerLeft, -1f, 1f);

        // Lip pucker / pout
        _mouth.MouthPoutLeft = MathX.Clamp01((_state.LipPuckerUpperLeft + _state.LipPuckerLowerLeft) * 0.5f);
        _mouth.MouthPoutRight = MathX.Clamp01((_state.LipPuckerUpperRight + _state.LipPuckerLowerRight) * 0.5f);

        // Lip funnel (overturn) & lip suck (over/under -> negative)
        _mouth.LipTopLeftOverturn = MathX.Clamp01(_state.LipFunnelUpperLeft);
        _mouth.LipTopRightOverturn = MathX.Clamp01(_state.LipFunnelUpperRight);
        _mouth.LipBottomLeftOverturn = MathX.Clamp01(_state.LipFunnelLowerLeft);
        _mouth.LipBottomRightOverturn = MathX.Clamp01(_state.LipFunnelLowerRight);

        _mouth.LipTopLeftOverUnder = -MathX.Clamp01(_state.LipSuckUpperLeft);
        _mouth.LipTopRightOverUnder = -MathX.Clamp01(_state.LipSuckUpperRight);
        _mouth.LipBottomLeftOverUnder = -MathX.Clamp01(_state.LipSuckLowerLeft);
        _mouth.LipBottomRightOverUnder = -MathX.Clamp01(_state.LipSuckLowerRight);

        // Lip stretch/tighten & press (positive = stretch, negative = tighten, matching SteamLinkOSC_Driver)
        _mouth.LipLeftStretchTighten = MathX.Clamp(_state.MouthStretchLeft - _state.MouthTightenerLeft, -1f, 1f);
        _mouth.LipRightStretchTighten = MathX.Clamp(_state.MouthStretchRight - _state.MouthTightenerRight, -1f, 1f);
        _mouth.LipsLeftPress = MathX.Clamp01(_state.MouthPressLeft);
        _mouth.LipsRightPress = MathX.Clamp01(_state.MouthPressRight);

        // Chin raise (Android XR Chin_Raiser_B -> MouthRaiserLower, Chin_Raiser_T -> MouthRaiserUpper)
        _mouth.ChinRaiseBottom = MathX.Clamp01(_state.MouthRaiserLower);
        _mouth.ChinRaiseTop = MathX.Clamp01(_state.MouthRaiserUpper);
    }

    public static float3 ComputeGazeDirection(float x, float y, VrcftDriverSettings settings)
    {
        float sx = x * settings.EyeGazeHorizontalScale * (settings.InvertEyeX ? -1f : 1f);
        float sy = y * settings.EyeGazeVerticalScale * (settings.InvertEyeY ? -1f : 1f);
        float pitchOffsetRad = settings.EyePitchOffsetDegrees * (MathF.PI / 180f);

        if (settings.GazeMode == EyeGazeProjectionMode.Tangent)
        {
            float3 raw = new(sx, sy + MathF.Tan(pitchOffsetRad), 1f);
            return raw.Normalized;
        }

        float yaw = Math.Clamp(sx, -MaxEyeAngleRadians, MaxEyeAngleRadians);
        float pitch = Math.Clamp(sy + pitchOffsetRad, -MaxEyeAngleRadians, MaxEyeAngleRadians);
        float cosPitch = MathF.Cos(pitch);

        float3 dir = new(
            MathF.Sin(yaw) * cosPitch,
            MathF.Sin(pitch),
            MathF.Cos(yaw) * cosPitch);

        return dir.Normalized;
    }

    private void DisableEyes()
    {
        if (_eyes is null)
        {
            return;
        }
        _eyes.IsEyeTrackingActive = false;
        _eyes.IsDeviceActive = false;
        _eyes.SetTracking(false);
    }

    private void DisableMouth()
    {
        if (_mouth is null)
        {
            return;
        }
        _mouth.IsTracking = false;
        _mouth.IsDeviceActive = false;
    }

    public void Dispose()
    {
        DisableEyes();
        DisableMouth();
        _oscClient.Dispose();
    }
}
