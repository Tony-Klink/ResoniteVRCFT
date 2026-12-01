using System.Diagnostics;

namespace ResoniteVRCFT;

/// <summary>
/// Thread-safe snapshot of the latest VRCFaceTracking Unified Expressions v2 state received over OSC.
/// Written by the background OSC receive thread(s) and read on Resonite's input update thread.
/// </summary>
public sealed class VrcftTrackingState
{
    private long _lastAnyPacketTicks;
    private long _lastEyePacketTicks;
    private long _lastFacePacketTicks;

    // Optional explicit status booleans emitted by VRCFaceTracking.Core ConditionalBoolParameter
    private int _eyeTrackingActiveState = -1;        // -1 = unknown, 0 = false, 1 = true
    private int _expressionTrackingActiveState = -1; // -1 = unknown, 0 = false, 1 = true

    // Eye gaze & openness
    public volatile float EyeLeftX;
    public volatile float EyeLeftY;
    public volatile float EyeRightX;
    public volatile float EyeRightY;
    public volatile float EyeOpenLeft = 1f;
    public volatile float EyeOpenRight = 1f;
    public volatile float PupilDiameterLeft;
    public volatile float PupilDiameterRight;

    // Eye & brow expressions
    public volatile float EyeWideLeft;
    public volatile float EyeWideRight;
    public volatile float EyeSquintLeft;
    public volatile float EyeSquintRight;
    public volatile float BrowInnerUpLeft;
    public volatile float BrowInnerUpRight;
    public volatile float BrowOuterUpLeft;
    public volatile float BrowOuterUpRight;
    public volatile float BrowLowererLeft;
    public volatile float BrowLowererRight;
    public volatile float BrowPinchLeft;
    public volatile float BrowPinchRight;

    // Jaw & mouth closed
    public volatile float JawOpen;
    public volatile float JawLeft;
    public volatile float JawRight;
    public volatile float JawForward;
    public volatile float MouthClosed;

    // Cheeks & nose
    public volatile float CheekPuffLeft;
    public volatile float CheekPuffRight;
    public volatile float CheekSuckLeft;
    public volatile float CheekSuckRight;
    public volatile float CheekSquintLeft;
    public volatile float CheekSquintRight;
    public volatile float NoseSneerLeft;
    public volatile float NoseSneerRight;

    // Lips & mouth
    public volatile float MouthUpperUpLeft;
    public volatile float MouthUpperUpRight;
    public volatile float MouthLowerDownLeft;
    public volatile float MouthLowerDownRight;
    public volatile float MouthUpperLeft;
    public volatile float MouthUpperRight;
    public volatile float MouthLowerLeft;
    public volatile float MouthLowerRight;
    public volatile float MouthCornerPullLeft;
    public volatile float MouthCornerPullRight;
    public volatile float MouthFrownLeft;
    public volatile float MouthFrownRight;
    public volatile float MouthDimpleLeft;
    public volatile float MouthDimpleRight;
    public volatile float MouthStretchLeft;
    public volatile float MouthStretchRight;
    public volatile float MouthTightenerLeft;
    public volatile float MouthTightenerRight;
    public volatile float MouthPressLeft;
    public volatile float MouthPressRight;
    public volatile float MouthRaiserUpper;
    public volatile float MouthRaiserLower;
    public volatile float LipPuckerUpperLeft;
    public volatile float LipPuckerUpperRight;
    public volatile float LipPuckerLowerLeft;
    public volatile float LipPuckerLowerRight;
    public volatile float LipFunnelUpperLeft;
    public volatile float LipFunnelUpperRight;
    public volatile float LipFunnelLowerLeft;
    public volatile float LipFunnelLowerRight;
    public volatile float LipSuckUpperLeft;
    public volatile float LipSuckUpperRight;
    public volatile float LipSuckLowerLeft;
    public volatile float LipSuckLowerRight;

    // Tongue
    public volatile float TongueOut;
    public volatile float TongueLeft;
    public volatile float TongueRight;
    public volatile float TongueUp;
    public volatile float TongueDown;
    public volatile float TongueRoll;

    private long _packetCount;

    public long PacketCount => Interlocked.Read(ref _packetCount);

    public double SecondsSinceLastAnyPacket => ElapsedSeconds(Interlocked.Read(ref _lastAnyPacketTicks));
    public double SecondsSinceLastEyePacket => ElapsedSeconds(Interlocked.Read(ref _lastEyePacketTicks));
    public double SecondsSinceLastFacePacket => ElapsedSeconds(Interlocked.Read(ref _lastFacePacketTicks));

    public bool IsEyeTrackingActive(double timeoutSeconds)
    {
        if (Volatile.Read(ref _eyeTrackingActiveState) == 0)
        {
            return false;
        }
        return SecondsSinceLastEyePacket <= timeoutSeconds;
    }

    public bool IsFaceTrackingActive(double timeoutSeconds)
    {
        if (Volatile.Read(ref _expressionTrackingActiveState) == 0)
        {
            return false;
        }
        return SecondsSinceLastFacePacket <= timeoutSeconds;
    }

    public void ResetTimestamps()
    {
        Interlocked.Exchange(ref _lastAnyPacketTicks, 0);
        Interlocked.Exchange(ref _lastEyePacketTicks, 0);
        Interlocked.Exchange(ref _lastFacePacketTicks, 0);
        Volatile.Write(ref _eyeTrackingActiveState, -1);
        Volatile.Write(ref _expressionTrackingActiveState, -1);
    }

    public bool ApplyParameter(string address, object? value)
    {
        if (string.IsNullOrEmpty(address) || value is null)
        {
            return false;
        }

        long now = Stopwatch.GetTimestamp();

        // Handle VRCFT native eye tracking fallback addresses if ever emitted
        if (address == "/tracking/eye/EyesClosedAmount" && TryGetFloat(value, out float closedAmount))
        {
            float openness = Math.Clamp(1f - closedAmount, 0f, 1f);
            EyeOpenLeft = openness;
            EyeOpenRight = openness;
            MarkEye(now);
            return true;
        }

        string paramName = ExtractParameterName(address);

        if (value is bool boolVal)
        {
            switch (paramName)
            {
                case "EyeTrackingActive":
                    Volatile.Write(ref _eyeTrackingActiveState, boolVal ? 1 : 0);
                    Interlocked.Exchange(ref _lastAnyPacketTicks, now);
                    if (boolVal)
                    {
                        Interlocked.Exchange(ref _lastEyePacketTicks, now);
                    }
                    Interlocked.Increment(ref _packetCount);
                    return true;
                case "ExpressionTrackingActive":
                case "LipTrackingActive":
                    Volatile.Write(ref _expressionTrackingActiveState, boolVal ? 1 : 0);
                    Interlocked.Exchange(ref _lastAnyPacketTicks, now);
                    if (boolVal)
                    {
                        Interlocked.Exchange(ref _lastFacePacketTicks, now);
                    }
                    Interlocked.Increment(ref _packetCount);
                    return true;
                default:
                    // Ignore VRCFT EParam boolean companion messages (e.g. forceRelevant sends bool + float per shape)
                    return false;
            }
        }

        if (!TryGetFloat(value, out float f) || float.IsNaN(f) || float.IsInfinity(f))
        {
            return false;
        }

        switch (paramName)
        {
            // Eyes & gaze
            case "EyeLeftX": EyeLeftX = f; MarkEye(now); return true;
            case "EyeLeftY": EyeLeftY = f; MarkEye(now); return true;
            case "EyeRightX": EyeRightX = f; MarkEye(now); return true;
            case "EyeRightY": EyeRightY = f; MarkEye(now); return true;
            case "EyeOpenLeft": EyeOpenLeft = Math.Clamp(f, 0f, 1f); MarkEye(now); return true;
            case "EyeOpenRight": EyeOpenRight = Math.Clamp(f, 0f, 1f); MarkEye(now); return true;
            case "PupilDiameterLeft": PupilDiameterLeft = f; MarkEye(now); return true;
            case "PupilDiameterRight": PupilDiameterRight = f; MarkEye(now); return true;

            // Eye & brow expressions
            case "EyeWideLeft": EyeWideLeft = f; MarkEye(now); return true;
            case "EyeWideRight": EyeWideRight = f; MarkEye(now); return true;
            case "EyeSquintLeft": EyeSquintLeft = f; MarkEye(now); return true;
            case "EyeSquintRight": EyeSquintRight = f; MarkEye(now); return true;
            case "BrowInnerUpLeft": BrowInnerUpLeft = f; MarkEye(now); return true;
            case "BrowInnerUpRight": BrowInnerUpRight = f; MarkEye(now); return true;
            case "BrowOuterUpLeft": BrowOuterUpLeft = f; MarkEye(now); return true;
            case "BrowOuterUpRight": BrowOuterUpRight = f; MarkEye(now); return true;
            case "BrowLowererLeft": BrowLowererLeft = f; MarkEye(now); return true;
            case "BrowLowererRight": BrowLowererRight = f; MarkEye(now); return true;
            case "BrowPinchLeft": BrowPinchLeft = f; MarkEye(now); return true;
            case "BrowPinchRight": BrowPinchRight = f; MarkEye(now); return true;

            // Jaw & mouth closed
            case "JawOpen": JawOpen = f; MarkFace(now); return true;
            case "JawLeft": JawLeft = f; MarkFace(now); return true;
            case "JawRight": JawRight = f; MarkFace(now); return true;
            case "JawForward": JawForward = f; MarkFace(now); return true;
            case "MouthClosed": MouthClosed = f; MarkFace(now); return true;

            // Cheeks & nose
            case "CheekPuffLeft": CheekPuffLeft = f; MarkFace(now); return true;
            case "CheekPuffRight": CheekPuffRight = f; MarkFace(now); return true;
            case "CheekSuckLeft": CheekSuckLeft = f; MarkFace(now); return true;
            case "CheekSuckRight": CheekSuckRight = f; MarkFace(now); return true;
            case "CheekSquintLeft": CheekSquintLeft = f; MarkFace(now); return true;
            case "CheekSquintRight": CheekSquintRight = f; MarkFace(now); return true;
            case "NoseSneerLeft": NoseSneerLeft = f; MarkFace(now); return true;
            case "NoseSneerRight": NoseSneerRight = f; MarkFace(now); return true;

            // Lips & mouth
            case "MouthUpperUpLeft": MouthUpperUpLeft = f; MarkFace(now); return true;
            case "MouthUpperUpRight": MouthUpperUpRight = f; MarkFace(now); return true;
            case "MouthLowerDownLeft": MouthLowerDownLeft = f; MarkFace(now); return true;
            case "MouthLowerDownRight": MouthLowerDownRight = f; MarkFace(now); return true;
            case "MouthUpperLeft": MouthUpperLeft = f; MarkFace(now); return true;
            case "MouthUpperRight": MouthUpperRight = f; MarkFace(now); return true;
            case "MouthLowerLeft": MouthLowerLeft = f; MarkFace(now); return true;
            case "MouthLowerRight": MouthLowerRight = f; MarkFace(now); return true;
            case "MouthCornerPullLeft": MouthCornerPullLeft = f; MarkFace(now); return true;
            case "MouthCornerPullRight": MouthCornerPullRight = f; MarkFace(now); return true;
            case "MouthFrownLeft": MouthFrownLeft = f; MarkFace(now); return true;
            case "MouthFrownRight": MouthFrownRight = f; MarkFace(now); return true;
            case "MouthDimpleLeft": MouthDimpleLeft = f; MarkFace(now); return true;
            case "MouthDimpleRight": MouthDimpleRight = f; MarkFace(now); return true;
            case "MouthStretchLeft": MouthStretchLeft = f; MarkFace(now); return true;
            case "MouthStretchRight": MouthStretchRight = f; MarkFace(now); return true;
            case "MouthTightenerLeft": MouthTightenerLeft = f; MarkFace(now); return true;
            case "MouthTightenerRight": MouthTightenerRight = f; MarkFace(now); return true;
            case "MouthPressLeft": MouthPressLeft = f; MarkFace(now); return true;
            case "MouthPressRight": MouthPressRight = f; MarkFace(now); return true;
            case "MouthRaiserUpper": MouthRaiserUpper = f; MarkFace(now); return true;
            case "MouthRaiserLower": MouthRaiserLower = f; MarkFace(now); return true;
            case "LipPuckerUpperLeft": LipPuckerUpperLeft = f; MarkFace(now); return true;
            case "LipPuckerUpperRight": LipPuckerUpperRight = f; MarkFace(now); return true;
            case "LipPuckerLowerLeft": LipPuckerLowerLeft = f; MarkFace(now); return true;
            case "LipPuckerLowerRight": LipPuckerLowerRight = f; MarkFace(now); return true;
            case "LipFunnelUpperLeft": LipFunnelUpperLeft = f; MarkFace(now); return true;
            case "LipFunnelUpperRight": LipFunnelUpperRight = f; MarkFace(now); return true;
            case "LipFunnelLowerLeft": LipFunnelLowerLeft = f; MarkFace(now); return true;
            case "LipFunnelLowerRight": LipFunnelLowerRight = f; MarkFace(now); return true;
            case "LipSuckUpperLeft": LipSuckUpperLeft = f; MarkFace(now); return true;
            case "LipSuckUpperRight": LipSuckUpperRight = f; MarkFace(now); return true;
            case "LipSuckLowerLeft": LipSuckLowerLeft = f; MarkFace(now); return true;
            case "LipSuckLowerRight": LipSuckLowerRight = f; MarkFace(now); return true;

            // Tongue
            case "TongueOut": TongueOut = f; MarkFace(now); return true;
            case "TongueLeft": TongueLeft = f; MarkFace(now); return true;
            case "TongueRight": TongueRight = f; MarkFace(now); return true;
            case "TongueUp": TongueUp = f; MarkFace(now); return true;
            case "TongueDown": TongueDown = f; MarkFace(now); return true;
            case "TongueRoll": TongueRoll = f; MarkFace(now); return true;

            default:
                return false;
        }
    }

    public void ApplyCenterPitchYaw(float pitchDegrees, float yawDegrees)
    {
        // Convert VRCFT native /tracking/eye/CenterPitchYaw (degrees) into radians matching ALXR gaze state
        float yawRad = yawDegrees * (MathF.PI / 180f);
        float pitchRad = -pitchDegrees * (MathF.PI / 180f);
        EyeLeftX = yawRad;
        EyeRightX = yawRad;
        EyeLeftY = pitchRad;
        EyeRightY = pitchRad;
        MarkEye(Stopwatch.GetTimestamp());
    }

    internal static string ExtractParameterName(string address)
    {
        int slash = address.LastIndexOf('/');
        return slash >= 0 && slash + 1 < address.Length
            ? address.Substring(slash + 1)
            : address;
    }

    private static bool TryGetFloat(object value, out float result)
    {
        switch (value)
        {
            case float f:
                result = f;
                return true;
            case double d:
                result = (float)d;
                return true;
            case int i:
                result = i;
                return true;
            default:
                result = 0f;
                return false;
        }
    }

    private void MarkEye(long now)
    {
        Interlocked.Exchange(ref _lastAnyPacketTicks, now);
        Interlocked.Exchange(ref _lastEyePacketTicks, now);
        Interlocked.Increment(ref _packetCount);
    }

    private void MarkFace(long now)
    {
        Interlocked.Exchange(ref _lastAnyPacketTicks, now);
        Interlocked.Exchange(ref _lastFacePacketTicks, now);
        Interlocked.Increment(ref _packetCount);
    }

    private static double ElapsedSeconds(long lastTicks)
    {
        if (lastTicks == 0)
        {
            return double.PositiveInfinity;
        }
        long delta = Stopwatch.GetTimestamp() - lastTicks;
        return delta <= 0 ? 0.0 : (double)delta / Stopwatch.Frequency;
    }
}
