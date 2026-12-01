using System.Diagnostics;

namespace ResoniteVRCFT;

/// <summary>
/// Thread-safe snapshot of the latest VRCFaceTracking Unified Expressions state received over OSC.
/// Supports VRCFT 5.x/Avalonia Unified Expressions v2 OSC messages/bundles AND VRCFT 6.0's
/// 102-byte /tracking/face/v1 binary OSC blob.
/// </summary>
public sealed class VrcftTrackingState
{
    public const int BinaryFaceBlobLength = 102;
    private const int BinaryEyeByteCount = 14;

    private long _lastAnyPacketTicks;
    private long _lastEyePacketTicks;
    private long _lastFacePacketTicks;
    private long _packetCount;
    private long _binaryBlobCount;

    // Optional explicit status booleans emitted by VRCFaceTracking.Core ConditionalBoolParameter
    private int _eyeTrackingActiveState = -1;        // -1 = unknown, 0 = false, 1 = true
    private int _expressionTrackingActiveState = -1; // -1 = unknown, 0 = false, 1 = true

    // Track whether per-side v2 parameters have been observed so combined/legacy fallbacks never fight them
    private int _hasPerEyeGaze;
    private int _hasPerEyeOpenness;
    private int _hasPerSideEyeWide;
    private int _hasPerSideEyeSquint;
    private int _hasPerSideBrowInner;
    private int _hasPerSideBrowOuter;
    private int _hasPerSideJaw;
    private int _hasPerSideTongue;
    private int _hasPerSideMouthX;
    private int _hasPerSideSmileFrown;
    private int _hasPerSideCheekPuffSuck;
    private int _hasPerSideLipPucker;

    // Track whether real (varying) pupil diameter measurements have been observed (e.g. Pico 4 Pro vs fixed 5mm ALXR/Quest Pro)
    private readonly object _pupilRangeLock = new();
    private float _minPupilCm = float.PositiveInfinity;
    private float _maxPupilCm = float.NegativeInfinity;
    private volatile bool _hasDynamicPupil;

    // Eye gaze & openness
    public volatile float EyeLeftX;
    public volatile float EyeLeftY;
    public volatile float EyeRightX;
    public volatile float EyeRightY;
    public volatile float EyeOpenLeft = 1f;
    public volatile float EyeOpenRight = 1f;
    public volatile float PupilDiameterLeft;  // Stored in cm (mm * 0.1f), matching VRCFT v2/PupilDiameterLeft
    public volatile float PupilDiameterRight; // Stored in cm (mm * 0.1f), matching VRCFT v2/PupilDiameterRight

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

    public long PacketCount => Interlocked.Read(ref _packetCount);
    public long BinaryBlobCount => Interlocked.Read(ref _binaryBlobCount);
    public bool HasDynamicPupilData => _hasDynamicPupil;

    public double SecondsSinceLastAnyPacket => ElapsedSeconds(Interlocked.Read(ref _lastAnyPacketTicks));
    public double SecondsSinceLastEyePacket => ElapsedSeconds(Interlocked.Read(ref _lastEyePacketTicks));
    public double SecondsSinceLastFacePacket => ElapsedSeconds(Interlocked.Read(ref _lastFacePacketTicks));

    public bool IsEyeTrackingActive(double timeoutSeconds)
    {
        int explicitState = Volatile.Read(ref _eyeTrackingActiveState);
        if (explicitState == 0)
        {
            return false;
        }

        bool hasEyeData = Interlocked.Read(ref _lastEyePacketTicks) != 0;
        if (!hasEyeData && explicitState != 1)
        {
            return false;
        }

        // If timeout <= 0, stay active once data/status arrived unless explicitly deactivated.
        if (timeoutSeconds <= 0)
        {
            return true;
        }

        // Delta-only OSC only sends changed values: if VRCFT explicitly told us EyeTrackingActive=true,
        // keep eye tracking alive as long as VRCFT is sending *any* packet or until timeout expires.
        if (explicitState == 1)
        {
            return true;
        }

        return SecondsSinceLastEyePacket <= timeoutSeconds || SecondsSinceLastAnyPacket <= timeoutSeconds;
    }

    public bool IsFaceTrackingActive(double timeoutSeconds)
    {
        int explicitState = Volatile.Read(ref _expressionTrackingActiveState);
        if (explicitState == 0)
        {
            return false;
        }

        bool hasFaceData = Interlocked.Read(ref _lastFacePacketTicks) != 0;
        if (!hasFaceData && explicitState != 1)
        {
            return false;
        }

        if (timeoutSeconds <= 0)
        {
            return true;
        }

        if (explicitState == 1)
        {
            return true;
        }

        return SecondsSinceLastFacePacket <= timeoutSeconds || SecondsSinceLastAnyPacket <= timeoutSeconds;
    }

    public void ResetTimestamps()
    {
        Interlocked.Exchange(ref _lastAnyPacketTicks, 0);
        Interlocked.Exchange(ref _lastEyePacketTicks, 0);
        Interlocked.Exchange(ref _lastFacePacketTicks, 0);
        Volatile.Write(ref _eyeTrackingActiveState, -1);
        Volatile.Write(ref _expressionTrackingActiveState, -1);
        lock (_pupilRangeLock)
        {
            _minPupilCm = float.PositiveInfinity;
            _maxPupilCm = float.NegativeInfinity;
            _hasDynamicPupil = false;
        }
    }

    /// <summary>
    /// Decodes VRCFaceTracking 6.0's 102-byte /tracking/face/v1 binary OSC blob
    /// (UnifiedTrackingData.CopyTo layout: 14 eye bytes + 88 UnifiedExpressions shape bytes).
    /// </summary>
    public bool ApplyBinaryFaceBlob(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < BinaryFaceBlobLength)
        {
            return false;
        }

        const float Inv255 = 1f / 255f;
        long now = Stopwatch.GetTimestamp();

        // Eye bytes (0..13): see VRCFaceTracking.Core.Params.Data.UnifiedEyeData.CopyTo
        EyeRightX = (blob[0] - blob[1]) * Inv255;
        EyeRightY = (blob[2] - blob[3]) * Inv255;
        EyeLeftX = (blob[5] - blob[4]) * Inv255;
        EyeLeftY = (blob[6] - blob[7]) * Inv255;
        EyeOpenRight = 1f - blob[8] * Inv255;
        EyeOpenLeft = 1f - blob[9] * Inv255;

        // Pupils: neutral midpoint is 5 mm; 0/0 means unavailable or neutral
        float rightPupilWeight = (blob[10] - blob[12]) * Inv255;
        float leftPupilWeight = (blob[11] - blob[13]) * Inv255;
        if ((blob[10] | blob[12]) != 0)
        {
            float rightCm = 0.5f * (1f + rightPupilWeight);
            PupilDiameterRight = rightCm;
            ObservePupilCm(rightCm);
        }
        else
        {
            PupilDiameterRight = 0f;
        }

        if ((blob[11] | blob[13]) != 0)
        {
            float leftCm = 0.5f * (1f + leftPupilWeight);
            PupilDiameterLeft = leftCm;
            ObservePupilCm(leftCm);
        }
        else
        {
            PupilDiameterLeft = 0f;
        }

        // UnifiedExpressions shapes (indices 0..87 -> blob[14..101])
        ReadOnlySpan<byte> s = blob.Slice(BinaryEyeByteCount);

        EyeSquintRight = s[0] * Inv255;
        EyeSquintLeft = s[1] * Inv255;
        EyeWideRight = s[2] * Inv255;
        EyeWideLeft = s[3] * Inv255;

        BrowPinchRight = s[4] * Inv255;
        BrowPinchLeft = s[5] * Inv255;
        BrowLowererRight = s[6] * Inv255;
        BrowLowererLeft = s[7] * Inv255;
        BrowInnerUpRight = s[8] * Inv255;
        BrowInnerUpLeft = s[9] * Inv255;
        BrowOuterUpRight = s[10] * Inv255;
        BrowOuterUpLeft = s[11] * Inv255;

        CheekSquintRight = s[16] * Inv255;
        CheekSquintLeft = s[17] * Inv255;
        CheekPuffRight = s[18] * Inv255;
        CheekPuffLeft = s[19] * Inv255;
        CheekSuckRight = s[20] * Inv255;
        CheekSuckLeft = s[21] * Inv255;

        JawOpen = s[22] * Inv255;
        JawRight = s[23] * Inv255;
        JawLeft = s[24] * Inv255;
        JawForward = s[25] * Inv255;
        MouthClosed = s[29] * Inv255;

        LipSuckUpperRight = s[30] * Inv255;
        LipSuckUpperLeft = s[31] * Inv255;
        LipSuckLowerRight = s[32] * Inv255;
        LipSuckLowerLeft = s[33] * Inv255;

        LipFunnelUpperRight = s[36] * Inv255;
        LipFunnelUpperLeft = s[37] * Inv255;
        LipFunnelLowerRight = s[38] * Inv255;
        LipFunnelLowerLeft = s[39] * Inv255;

        LipPuckerUpperRight = s[40] * Inv255;
        LipPuckerUpperLeft = s[41] * Inv255;
        LipPuckerLowerRight = s[42] * Inv255;
        LipPuckerLowerLeft = s[43] * Inv255;

        MouthUpperUpRight = s[44] * Inv255;
        MouthUpperUpLeft = s[45] * Inv255;
        NoseSneerRight = s[48] * Inv255;
        NoseSneerLeft = s[49] * Inv255;
        MouthLowerDownRight = s[50] * Inv255;
        MouthLowerDownLeft = s[51] * Inv255;

        MouthUpperRight = s[52] * Inv255;
        MouthUpperLeft = s[53] * Inv255;
        MouthLowerRight = s[54] * Inv255;
        MouthLowerLeft = s[55] * Inv255;

        MouthCornerPullRight = s[56] * Inv255;
        MouthCornerPullLeft = s[57] * Inv255;
        MouthFrownRight = s[60] * Inv255;
        MouthFrownLeft = s[61] * Inv255;
        MouthStretchRight = s[62] * Inv255;
        MouthStretchLeft = s[63] * Inv255;
        MouthDimpleRight = s[64] * Inv255;
        MouthDimpleLeft = s[65] * Inv255;

        MouthRaiserUpper = s[66] * Inv255;
        MouthRaiserLower = s[67] * Inv255;
        MouthPressRight = s[68] * Inv255;
        MouthPressLeft = s[69] * Inv255;
        MouthTightenerRight = s[70] * Inv255;
        MouthTightenerLeft = s[71] * Inv255;

        TongueOut = s[72] * Inv255;
        TongueUp = s[73] * Inv255;
        TongueDown = s[74] * Inv255;
        TongueRight = s[75] * Inv255;
        TongueLeft = s[76] * Inv255;
        TongueRoll = s[77] * Inv255;

        // Detect whether lower-face channels are actually populated so eye-only users keep Resonite voice lip-sync.
        bool anyLowerFaceActive = false;
        for (int i = 16; i <= 77; i++)
        {
            if (s[i] != 0)
            {
                anyLowerFaceActive = true;
                break;
            }
        }

        Volatile.Write(ref _hasPerEyeGaze, 1);
        Volatile.Write(ref _hasPerEyeOpenness, 1);
        Interlocked.Exchange(ref _lastAnyPacketTicks, now);
        Interlocked.Exchange(ref _lastEyePacketTicks, now);
        if (anyLowerFaceActive)
        {
            Interlocked.Exchange(ref _lastFacePacketTicks, now);
        }

        Interlocked.Increment(ref _binaryBlobCount);
        Interlocked.Increment(ref _packetCount);
        return true;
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
            if (Volatile.Read(ref _hasPerEyeOpenness) == 0)
            {
                float openness = Math.Clamp(1f - closedAmount, 0f, 1f);
                EyeOpenLeft = openness;
                EyeOpenRight = openness;
            }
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
            // Dedicated per-eye gaze & openness
            case "EyeLeftX": EyeLeftX = f; Volatile.Write(ref _hasPerEyeGaze, 1); MarkEye(now); return true;
            case "EyeLeftY": EyeLeftY = f; Volatile.Write(ref _hasPerEyeGaze, 1); MarkEye(now); return true;
            case "EyeRightX": EyeRightX = f; Volatile.Write(ref _hasPerEyeGaze, 1); MarkEye(now); return true;
            case "EyeRightY": EyeRightY = f; Volatile.Write(ref _hasPerEyeGaze, 1); MarkEye(now); return true;
            case "EyeOpenLeft": EyeOpenLeft = Math.Clamp(f, 0f, 1f); Volatile.Write(ref _hasPerEyeOpenness, 1); MarkEye(now); return true;
            case "EyeOpenRight": EyeOpenRight = Math.Clamp(f, 0f, 1f); Volatile.Write(ref _hasPerEyeOpenness, 1); MarkEye(now); return true;
            case "PupilDiameterLeft": PupilDiameterLeft = f; ObservePupilCm(f); MarkEye(now); return true;
            case "PupilDiameterRight": PupilDiameterRight = f; ObservePupilCm(f); MarkEye(now); return true;

            // Combined / inverted eye fallbacks (only applied if dedicated per-eye v2 params are absent)
            case "EyeX":
                if (Volatile.Read(ref _hasPerEyeGaze) == 0) { EyeLeftX = f; EyeRightX = f; }
                MarkEye(now);
                return true;
            case "EyeY":
                if (Volatile.Read(ref _hasPerEyeGaze) == 0) { EyeLeftY = f; EyeRightY = f; }
                MarkEye(now);
                return true;
            case "EyeOpen":
                if (Volatile.Read(ref _hasPerEyeOpenness) == 0)
                {
                    float open = Math.Clamp(f, 0f, 1f);
                    EyeOpenLeft = open;
                    EyeOpenRight = open;
                }
                MarkEye(now);
                return true;
            case "EyeClosedLeft":
                if (Volatile.Read(ref _hasPerEyeOpenness) == 0) { EyeOpenLeft = Math.Clamp(1f - f, 0f, 1f); }
                MarkEye(now);
                return true;
            case "EyeClosedRight":
                if (Volatile.Read(ref _hasPerEyeOpenness) == 0) { EyeOpenRight = Math.Clamp(1f - f, 0f, 1f); }
                MarkEye(now);
                return true;
            case "EyeClosed":
                if (Volatile.Read(ref _hasPerEyeOpenness) == 0)
                {
                    float open = Math.Clamp(1f - f, 0f, 1f);
                    EyeOpenLeft = open;
                    EyeOpenRight = open;
                }
                MarkEye(now);
                return true;

            // Eye & brow expressions
            case "EyeWideLeft": EyeWideLeft = f; Volatile.Write(ref _hasPerSideEyeWide, 1); MarkEye(now); return true;
            case "EyeWideRight": EyeWideRight = f; Volatile.Write(ref _hasPerSideEyeWide, 1); MarkEye(now); return true;
            case "EyeWide":
                if (Volatile.Read(ref _hasPerSideEyeWide) == 0) { EyeWideLeft = f; EyeWideRight = f; }
                MarkEye(now);
                return true;
            case "EyeSquintLeft": EyeSquintLeft = f; Volatile.Write(ref _hasPerSideEyeSquint, 1); MarkEye(now); return true;
            case "EyeSquintRight": EyeSquintRight = f; Volatile.Write(ref _hasPerSideEyeSquint, 1); MarkEye(now); return true;
            case "EyeSquint":
            case "EyesSquint":
                if (Volatile.Read(ref _hasPerSideEyeSquint) == 0) { EyeSquintLeft = f; EyeSquintRight = f; }
                MarkEye(now);
                return true;
            case "BrowInnerUpLeft": BrowInnerUpLeft = f; Volatile.Write(ref _hasPerSideBrowInner, 1); MarkEye(now); return true;
            case "BrowInnerUpRight": BrowInnerUpRight = f; Volatile.Write(ref _hasPerSideBrowInner, 1); MarkEye(now); return true;
            case "BrowInnerUp":
                if (Volatile.Read(ref _hasPerSideBrowInner) == 0) { BrowInnerUpLeft = f; BrowInnerUpRight = f; }
                MarkEye(now);
                return true;
            case "BrowOuterUpLeft": BrowOuterUpLeft = f; Volatile.Write(ref _hasPerSideBrowOuter, 1); MarkEye(now); return true;
            case "BrowOuterUpRight": BrowOuterUpRight = f; Volatile.Write(ref _hasPerSideBrowOuter, 1); MarkEye(now); return true;
            case "BrowOuterUp":
                if (Volatile.Read(ref _hasPerSideBrowOuter) == 0) { BrowOuterUpLeft = f; BrowOuterUpRight = f; }
                MarkEye(now);
                return true;
            case "BrowLowererLeft": BrowLowererLeft = f; MarkEye(now); return true;
            case "BrowLowererRight": BrowLowererRight = f; MarkEye(now); return true;
            case "BrowPinchLeft": BrowPinchLeft = f; MarkEye(now); return true;
            case "BrowPinchRight": BrowPinchRight = f; MarkEye(now); return true;

            // Jaw & mouth closed
            case "JawOpen": JawOpen = f; MarkFace(now); return true;
            case "JawLeft": JawLeft = f; Volatile.Write(ref _hasPerSideJaw, 1); MarkFace(now); return true;
            case "JawRight": JawRight = f; Volatile.Write(ref _hasPerSideJaw, 1); MarkFace(now); return true;
            case "JawX":
                if (Volatile.Read(ref _hasPerSideJaw) == 0) { JawRight = Math.Max(0f, f); JawLeft = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "JawForward": JawForward = f; MarkFace(now); return true;
            case "JawZ":
                if (Volatile.Read(ref _hasPerSideJaw) == 0) { JawForward = Math.Max(0f, f); }
                MarkFace(now);
                return true;
            case "MouthClosed": MouthClosed = f; MarkFace(now); return true;

            // Cheeks & nose
            case "CheekPuffLeft": CheekPuffLeft = f; Volatile.Write(ref _hasPerSideCheekPuffSuck, 1); MarkFace(now); return true;
            case "CheekPuffRight": CheekPuffRight = f; Volatile.Write(ref _hasPerSideCheekPuffSuck, 1); MarkFace(now); return true;
            case "CheekSuckLeft": CheekSuckLeft = f; Volatile.Write(ref _hasPerSideCheekPuffSuck, 1); MarkFace(now); return true;
            case "CheekSuckRight": CheekSuckRight = f; Volatile.Write(ref _hasPerSideCheekPuffSuck, 1); MarkFace(now); return true;
            case "CheekPuffSuckLeft":
                if (Volatile.Read(ref _hasPerSideCheekPuffSuck) == 0) { CheekPuffLeft = Math.Max(0f, f); CheekSuckLeft = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "CheekPuffSuckRight":
                if (Volatile.Read(ref _hasPerSideCheekPuffSuck) == 0) { CheekPuffRight = Math.Max(0f, f); CheekSuckRight = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "CheekSquintLeft": CheekSquintLeft = f; MarkFace(now); return true;
            case "CheekSquintRight": CheekSquintRight = f; MarkFace(now); return true;
            case "NoseSneerLeft": NoseSneerLeft = f; MarkFace(now); return true;
            case "NoseSneerRight": NoseSneerRight = f; MarkFace(now); return true;

            // Lips & mouth
            case "MouthUpperUpLeft": MouthUpperUpLeft = f; MarkFace(now); return true;
            case "MouthUpperUpRight": MouthUpperUpRight = f; MarkFace(now); return true;
            case "MouthLowerDownLeft": MouthLowerDownLeft = f; MarkFace(now); return true;
            case "MouthLowerDownRight": MouthLowerDownRight = f; MarkFace(now); return true;
            case "MouthUpperLeft": MouthUpperLeft = f; Volatile.Write(ref _hasPerSideMouthX, 1); MarkFace(now); return true;
            case "MouthUpperRight": MouthUpperRight = f; Volatile.Write(ref _hasPerSideMouthX, 1); MarkFace(now); return true;
            case "MouthLowerLeft": MouthLowerLeft = f; Volatile.Write(ref _hasPerSideMouthX, 1); MarkFace(now); return true;
            case "MouthLowerRight": MouthLowerRight = f; Volatile.Write(ref _hasPerSideMouthX, 1); MarkFace(now); return true;
            case "MouthUpperX":
                if (Volatile.Read(ref _hasPerSideMouthX) == 0) { MouthUpperRight = Math.Max(0f, f); MouthUpperLeft = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "MouthLowerX":
                if (Volatile.Read(ref _hasPerSideMouthX) == 0) { MouthLowerRight = Math.Max(0f, f); MouthLowerLeft = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "MouthCornerPullLeft": MouthCornerPullLeft = f; Volatile.Write(ref _hasPerSideSmileFrown, 1); MarkFace(now); return true;
            case "MouthCornerPullRight": MouthCornerPullRight = f; Volatile.Write(ref _hasPerSideSmileFrown, 1); MarkFace(now); return true;
            case "MouthFrownLeft": MouthFrownLeft = f; Volatile.Write(ref _hasPerSideSmileFrown, 1); MarkFace(now); return true;
            case "MouthFrownRight": MouthFrownRight = f; Volatile.Write(ref _hasPerSideSmileFrown, 1); MarkFace(now); return true;
            case "SmileFrownLeft":
                if (Volatile.Read(ref _hasPerSideSmileFrown) == 0) { MouthCornerPullLeft = Math.Max(0f, f); MouthFrownLeft = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "SmileFrownRight":
                if (Volatile.Read(ref _hasPerSideSmileFrown) == 0) { MouthCornerPullRight = Math.Max(0f, f); MouthFrownRight = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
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
            case "LipPuckerUpperLeft": LipPuckerUpperLeft = f; Volatile.Write(ref _hasPerSideLipPucker, 1); MarkFace(now); return true;
            case "LipPuckerUpperRight": LipPuckerUpperRight = f; Volatile.Write(ref _hasPerSideLipPucker, 1); MarkFace(now); return true;
            case "LipPuckerLowerLeft": LipPuckerLowerLeft = f; Volatile.Write(ref _hasPerSideLipPucker, 1); MarkFace(now); return true;
            case "LipPuckerLowerRight": LipPuckerLowerRight = f; Volatile.Write(ref _hasPerSideLipPucker, 1); MarkFace(now); return true;
            case "LipPuckerLeft":
                if (Volatile.Read(ref _hasPerSideLipPucker) == 0) { LipPuckerUpperLeft = f; LipPuckerLowerLeft = f; }
                MarkFace(now);
                return true;
            case "LipPuckerRight":
                if (Volatile.Read(ref _hasPerSideLipPucker) == 0) { LipPuckerUpperRight = f; LipPuckerLowerRight = f; }
                MarkFace(now);
                return true;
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
            case "TongueLeft": TongueLeft = f; Volatile.Write(ref _hasPerSideTongue, 1); MarkFace(now); return true;
            case "TongueRight": TongueRight = f; Volatile.Write(ref _hasPerSideTongue, 1); MarkFace(now); return true;
            case "TongueUp": TongueUp = f; Volatile.Write(ref _hasPerSideTongue, 1); MarkFace(now); return true;
            case "TongueDown": TongueDown = f; Volatile.Write(ref _hasPerSideTongue, 1); MarkFace(now); return true;
            case "TongueX":
                if (Volatile.Read(ref _hasPerSideTongue) == 0) { TongueRight = Math.Max(0f, f); TongueLeft = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "TongueY":
                if (Volatile.Read(ref _hasPerSideTongue) == 0) { TongueUp = Math.Max(0f, f); TongueDown = Math.Max(0f, -f); }
                MarkFace(now);
                return true;
            case "TongueRoll": TongueRoll = f; MarkFace(now); return true;

            default:
                return false;
        }
    }

    public void ApplyCenterPitchYaw(float pitchDegrees, float yawDegrees)
    {
        if (Volatile.Read(ref _hasPerEyeGaze) == 0)
        {
            float yawRad = yawDegrees * (MathF.PI / 180f);
            float pitchRad = -pitchDegrees * (MathF.PI / 180f);
            EyeLeftX = yawRad;
            EyeRightX = yawRad;
            EyeLeftY = pitchRad;
            EyeRightY = pitchRad;
        }
        MarkEye(Stopwatch.GetTimestamp());
    }

    private void ObservePupilCm(float cm)
    {
        if (cm <= 0.05f || cm > 1.5f || _hasDynamicPupil)
        {
            return;
        }

        lock (_pupilRangeLock)
        {
            if (cm < _minPupilCm) _minPupilCm = cm;
            if (cm > _maxPupilCm) _maxPupilCm = cm;
            // Real measured pupil trackers (e.g. Pico 4 Pro / Vive Pro Eye) vary continuously,
            // whereas ALXR / Quest Pro report a hardcoded constant 5mm (0.5 cm).
            if (_maxPupilCm - _minPupilCm > 0.005f)
            {
                _hasDynamicPupil = true;
            }
        }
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
