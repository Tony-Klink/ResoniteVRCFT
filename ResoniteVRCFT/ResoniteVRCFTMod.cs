using FrooxEngine;
using ResoniteModLoader;

namespace ResoniteVRCFT;

public sealed class ResoniteVRCFTMod : ResoniteMod
{
    internal const string VERSION_CONSTANT = "1.0.0";

    public override string Name => "ResoniteVRCFT";
    public override string Author => "Klink";
    public override string Version => VERSION_CONSTANT;
    public override string Link => "https://github.com/Tony-Klink/ResoniteVRCFT";

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyEnabled = new(
        "enabled",
        "Enable VRCFaceTracking OSC eye and face tracking driver.",
        () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<string> KeyListenAddress = new(
        "osc_address",
        "IP address shared with VRCFaceTracking.Avalonia (default 127.0.0.1).",
        () => "127.0.0.1");

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<int> KeyReceivePort = new(
        "osc_receive_port",
        "UDP port Resonite listens on (must match VRCFaceTracking OSCOutPort, default 9000).",
        () => 9000);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<int> KeyVrcftSendPort = new(
        "osc_vrcft_in_port",
        "UDP port VRCFaceTracking listens on for handshakes (must match VRCFaceTracking OSCInPort, default 9001).",
        () => 9001);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<VrcftHandshakeMode> KeyHandshakeMode = new(
        "handshake_mode",
        "How to activate parameter streaming in VRCFaceTracking.Avalonia (Auto tries AvatarConfig then falls back to ForceRelevant).",
        () => VrcftHandshakeMode.Auto);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyEnableEyeTracking = new(
        "enable_eye_tracking",
        "Drive Resonite's native Eyes input device from VRCFaceTracking.",
        () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyEnableFaceTracking = new(
        "enable_face_tracking",
        "Drive Resonite's native Mouth / facial expressions input device from VRCFaceTracking.",
        () => true);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyTrackInDesktop = new(
        "track_in_desktop",
        "Allow eye tracking to stay active in Desktop mode (useful for testing).",
        () => false);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyEnablePupilTracking = new(
        "enable_pupil_tracking",
        "Forward VRCFT pupil diameter to Resonite (leave disabled for Galaxy XR / ALXR which reports a fixed 5mm pupil).",
        () => false);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyUseCombinedEyeGaze = new(
        "use_combined_eye_gaze",
        "Use averaged left/right gaze for both eyes (enable if you notice independent eye vergence jitter).",
        () => false);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<EyeGazeProjectionMode> KeyGazeMode = new(
        "eye_gaze_projection",
        "Projection mode for VRCFT EyeX/EyeY (EulerRadians matches ALXR NormalizedGaze on Galaxy XR; Tangent matches tan-vector modules).",
        () => EyeGazeProjectionMode.EulerRadians);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<float> KeyEyeHorizontalScale = new(
        "eye_gaze_horizontal_scale",
        "Multiplier applied to horizontal eye gaze angle.",
        () => 1.0f);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<float> KeyEyeVerticalScale = new(
        "eye_gaze_vertical_scale",
        "Multiplier applied to vertical eye gaze angle.",
        () => 1.0f);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<float> KeyEyePitchOffsetDegrees = new(
        "eye_pitch_offset_degrees",
        "Vertical eye gaze calibration offset in degrees (positive shifts gaze up; helpful for headset tilt on Galaxy XR).",
        () => 0.0f);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyInvertEyeX = new(
        "invert_eye_x",
        "Invert horizontal eye gaze direction.",
        () => false);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<bool> KeyInvertEyeY = new(
        "invert_eye_y",
        "Invert vertical eye gaze direction.",
        () => false);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<float> KeyTrackingTimeout = new(
        "tracking_timeout_seconds",
        "Seconds without OSC packets before eye/face tracking is considered inactive.",
        () => 5.0f);

    [AutoRegisterConfigKey]
    private static readonly ModConfigurationKey<int> KeyDevicePriority = new(
        "device_priority",
        "InputDevice priority for Resonite's Eyes and Mouth selection when tracking is active.",
        () => 100);

    private ModConfiguration? _config;
    private VrcftTrackingState? _state;
    private VrcftOscClient? _oscClient;
    private VrcftInputDriver? _driver;

    public override void OnEngineInit()
    {
        _config = GetConfiguration();
        _config?.Save(true);

        _state = new VrcftTrackingState();
        _oscClient = new VrcftOscClient(_state);
        _driver = new VrcftInputDriver(_state, _oscClient, ReadDriverSettings);

        Engine.Current.OnReady += OnEngineReady;
        Engine.Current.OnShutdown += OnEngineShutdown;

        if (_config is not null)
        {
            _config.OnThisConfigurationChanged += OnConfigurationChanged;
        }
    }

    private void OnEngineReady()
    {
        if (_driver is null || _oscClient is null)
        {
            return;
        }

        Engine.Current.InputInterface.RegisterInputDriver(_driver);
        Msg("[ResoniteVRCFT] Registered native Eyes & Mouth input driver.");

        ApplyOscSettings();
    }

    private void OnEngineShutdown()
    {
        _driver?.Dispose();
    }

    private void OnConfigurationChanged(ConfigurationChangedEvent change)
    {
        if (change.Key == KeyEnabled
            || change.Key == KeyListenAddress
            || change.Key == KeyReceivePort
            || change.Key == KeyVrcftSendPort
            || change.Key == KeyHandshakeMode)
        {
            ApplyOscSettings();
        }
    }

    private void ApplyOscSettings()
    {
        if (_oscClient is null || _config is null)
        {
            return;
        }

        if (!_config.GetValue(KeyEnabled))
        {
            _oscClient.Stop();
            _state?.ResetTimestamps();
            Msg("[ResoniteVRCFT] OSC receiver stopped (mod disabled in config).");
            return;
        }

        string address = _config.GetValue(KeyListenAddress) ?? "127.0.0.1";
        int receivePort = _config.GetValue(KeyReceivePort);
        int sendPort = _config.GetValue(KeyVrcftSendPort);
        VrcftHandshakeMode mode = _config.GetValue(KeyHandshakeMode);

        _oscClient.StartOrReconfigure(address, receivePort, sendPort, mode);
    }

    private VrcftDriverSettings ReadDriverSettings()
    {
        if (_config is null)
        {
            return new VrcftDriverSettings(
                Enabled: true,
                EnableEyeTracking: true,
                EnableFaceTracking: true,
                TrackInDesktop: false,
                EnablePupilTracking: false,
                UseCombinedEyeGaze: false,
                GazeMode: EyeGazeProjectionMode.EulerRadians,
                EyeGazeHorizontalScale: 1f,
                EyeGazeVerticalScale: 1f,
                EyePitchOffsetDegrees: 0f,
                InvertEyeX: false,
                InvertEyeY: false,
                TrackingTimeoutSeconds: 5f,
                DevicePriority: 100);
        }

        return new VrcftDriverSettings(
            Enabled: _config.GetValue(KeyEnabled),
            EnableEyeTracking: _config.GetValue(KeyEnableEyeTracking),
            EnableFaceTracking: _config.GetValue(KeyEnableFaceTracking),
            TrackInDesktop: _config.GetValue(KeyTrackInDesktop),
            EnablePupilTracking: _config.GetValue(KeyEnablePupilTracking),
            UseCombinedEyeGaze: _config.GetValue(KeyUseCombinedEyeGaze),
            GazeMode: _config.GetValue(KeyGazeMode),
            EyeGazeHorizontalScale: _config.GetValue(KeyEyeHorizontalScale),
            EyeGazeVerticalScale: _config.GetValue(KeyEyeVerticalScale),
            EyePitchOffsetDegrees: _config.GetValue(KeyEyePitchOffsetDegrees),
            InvertEyeX: _config.GetValue(KeyInvertEyeX),
            InvertEyeY: _config.GetValue(KeyInvertEyeY),
            TrackingTimeoutSeconds: Math.Max(0.5f, _config.GetValue(KeyTrackingTimeout)),
            DevicePriority: _config.GetValue(KeyDevicePriority));
    }
}
