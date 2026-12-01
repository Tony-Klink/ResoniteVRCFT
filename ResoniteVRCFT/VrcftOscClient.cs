using System.Net;
using System.Net.Sockets;
using ResoniteModLoader;
using Rug.Osc;

namespace ResoniteVRCFT;

public enum VrcftHandshakeMode
{
    /// <summary>
    /// Advertises OSCQuery (for Windows VRCFT 5.2+/5.4.5/6.0), writes resonite_vrcft.json and sends /avatar/change,
    /// and automatically falls back to /vrcft/settings/forceRelevant if VRCFT does not respond.
    /// </summary>
    Auto,

    /// <summary>
    /// Only uses /avatar/change "resonite_vrcft" with the generated JSON parameter file.
    /// </summary>
    AvatarConfig,

    /// <summary>
    /// Sends /vrcft/settings/forceRelevant true directly (no avatar JSON lookup needed).
    /// </summary>
    ForceRelevant,
}

/// <summary>
/// Receives OSC messages, OSC bundles, and VRCFT 6.0 /tracking/face/v1 binary blobs from
/// VRCFaceTracking (Avalonia or Windows 5.x/6.0), and performs automatic handshake & OSCQuery discovery.
/// </summary>
public sealed class VrcftOscClient : IDisposable
{
    private readonly VrcftTrackingState _state;
    private readonly object _lifecycleLock = new();

    private OscReceiver? _receiver;
    private VrcftOscQueryServer? _oscQueryServer;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Task? _handshakeTask;

    private IPAddress _address = IPAddress.Loopback;
    private int _receivePort = 9000;
    private int _vrcftSendPort = 9001;
    private VrcftHandshakeMode _handshakeMode = VrcftHandshakeMode.Auto;
    private bool _enableOscQuery = true;
    private bool _preferBinaryBlob = true;
    private volatile bool _debugLogging;

    private int _loggedFirstPacket;
    private int _loggedFirstBinaryBlob;
    private int _loggedOscQueryConnect;
    private bool _disposed;

    public VrcftOscClient(VrcftTrackingState state)
    {
        _state = state;
    }

    public void SetDebugLogging(bool enabled) => _debugLogging = enabled;

    public void StartOrReconfigure(
        string address,
        int receivePort,
        int vrcftSendPort,
        VrcftHandshakeMode handshakeMode,
        bool enableOscQuery = true,
        bool preferBinaryBlob = true)
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            if (!IPAddress.TryParse(address, out var parsedIp))
            {
                ResoniteMod.Warn($"[ResoniteVRCFT] Invalid IP address '{address}', falling back to 127.0.0.1");
                parsedIp = IPAddress.Loopback;
            }

            StopInternal();

            _address = parsedIp;
            _receivePort = receivePort;
            _vrcftSendPort = vrcftSendPort;
            _handshakeMode = handshakeMode;
            _enableOscQuery = enableOscQuery;
            _preferBinaryBlob = preferBinaryBlob;

            Volatile.Write(ref _loggedFirstPacket, 0);
            Volatile.Write(ref _loggedFirstBinaryBlob, 0);
            Volatile.Write(ref _loggedOscQueryConnect, 0);

            if (_handshakeMode is VrcftHandshakeMode.Auto or VrcftHandshakeMode.AvatarConfig || _enableOscQuery)
            {
                VrcftAvatarConfig.EnsureConfigFilesWritten();
            }

            try
            {
                _receiver = new OscReceiver(_address, _receivePort);
                _receiver.Connect();
                ResoniteMod.Msg($"[ResoniteVRCFT] Listening for VRCFaceTracking OSC on {_address}:{_receivePort} (handshake -> {_address}:{_vrcftSendPort}, mode={_handshakeMode}, oscQuery={_enableOscQuery})");
            }
            catch (Exception ex)
            {
                ResoniteMod.Error($"[ResoniteVRCFT] Failed to bind OSC receiver on {_address}:{_receivePort}: {ex.Message}");
                _receiver?.Dispose();
                _receiver = null;
                return;
            }

            if (_enableOscQuery)
            {
                _oscQueryServer = new VrcftOscQueryServer(_receivePort, _preferBinaryBlob, OnOscQueryClientQueried);
                _oscQueryServer.Start();
            }

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var receiver = _receiver;

            _receiveTask = Task.Run(() => ReceiveLoop(receiver, ct), ct);
            _handshakeTask = Task.Run(() => HandshakeLoop(ct), ct);
        }
    }

    private void OnOscQueryClientQueried(string endpoint)
    {
        if (Interlocked.Exchange(ref _loggedOscQueryConnect, 1) == 0)
        {
            ResoniteMod.Msg($"[ResoniteVRCFT] VRCFaceTracking connected via OSCQuery ({endpoint}).");
        }
        else if (_debugLogging)
        {
            ResoniteMod.Msg($"[ResoniteVRCFT][Debug] OSCQuery request: {endpoint}");
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        _cts?.Cancel();

        try
        {
            _oscQueryServer?.Dispose();
        }
        catch
        {
            // Ignore shutdown errors
        }
        _oscQueryServer = null;

        try
        {
            _receiver?.Close();
            _receiver?.Dispose();
        }
        catch
        {
            // Ignore close errors during shutdown/reconfigure
        }

        _receiver = null;
        _cts?.Dispose();
        _cts = null;
        _receiveTask = null;
        _handshakeTask = null;
    }

    private void ReceiveLoop(OscReceiver receiver, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && receiver.State == OscSocketState.Connected)
        {
            try
            {
                OscPacket packet = receiver.Receive();
                ProcessPacket(packet);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested || receiver.State != OscSocketState.Connected)
                {
                    break;
                }

                if (ex is SocketException se && se.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted)
                {
                    break;
                }

                ResoniteMod.Warn($"[ResoniteVRCFT] OSC receive error: {ex.Message}");
            }
        }
    }

    internal void ProcessPacket(OscPacket packet)
    {
        if (packet is OscBundle bundle)
        {
            foreach (OscPacket element in bundle)
            {
                ProcessPacket(element);
            }
        }
        else if (packet is OscMessage message)
        {
            ProcessMessage(message);
        }
    }

    internal void ProcessMessage(OscMessage message)
    {
        if (message.Count == 0)
        {
            return;
        }

        // VRCFaceTracking 6.0 binary full-face tracking stream (/tracking/face/v1, 102-byte OSC blob)
        if (message.Address == "/tracking/face/v1" && message[0] is byte[] blob)
        {
            if (_state.ApplyBinaryFaceBlob(blob))
            {
                if (Interlocked.Exchange(ref _loggedFirstBinaryBlob, 1) == 0)
                {
                    ResoniteMod.Msg($"[ResoniteVRCFT] Receiving VRCFaceTracking 6.0 binary face stream (/tracking/face/v1, {blob.Length} bytes).");
                }
                Volatile.Write(ref _loggedFirstPacket, 1);
            }
            return;
        }

        // VRCFT native eye gaze fallback sends two floats (pitchDeg, yawDeg)
        if (message.Address == "/tracking/eye/CenterPitchYaw" && message.Count >= 2 &&
            message[0] is float pitchDeg && message[1] is float yawDeg)
        {
            _state.ApplyCenterPitchYaw(pitchDeg, yawDeg);
            LogFirstOscPacket(message.Address);
            return;
        }

        bool applied = _state.ApplyParameter(message.Address, message[0]);
        if (applied)
        {
            LogFirstOscPacket(message.Address);
        }
        else if (_debugLogging && _state.PacketCount < 20)
        {
            ResoniteMod.Msg($"[ResoniteVRCFT][Debug] Ignored OSC message: {message.Address} = {message[0]} ({message[0]?.GetType().Name})");
        }
    }

    private void LogFirstOscPacket(string address)
    {
        if (Interlocked.Exchange(ref _loggedFirstPacket, 1) == 0)
        {
            ResoniteMod.Msg($"[ResoniteVRCFT] Receiving VRCFaceTracking OSC data (first parameter: {address}).");
        }
    }

    private async Task HandshakeLoop(CancellationToken ct)
    {
        int idleAttempts = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool neverConnected = _state.PacketCount == 0;
                double idleSeconds = _state.SecondsSinceLastAnyPacket;

                // Before first connection, retry every ~3s so startup order doesn't matter.
                // Once connected, DO NOT spam /avatar/change on brief pauses (VRCFT sends delta-only OSC!);
                // only probe gently after 15s of total silence in case VRCFT was restarted.
                if (neverConnected || idleSeconds > 15.0)
                {
                    long countBefore = _state.PacketCount;

                    // Re-announce OSCQuery via mDNS in case VRCFT launched after Resonite
                    _oscQueryServer?.SendAnnouncement();

                    switch (_handshakeMode)
                    {
                        case VrcftHandshakeMode.AvatarConfig:
                            SendAvatarChange();
                            break;

                        case VrcftHandshakeMode.ForceRelevant:
                            SendForceRelevant(true);
                            break;

                        case VrcftHandshakeMode.Auto:
                        default:
                            if (idleAttempts % 2 == 0)
                            {
                                SendAvatarChange();
                                await Task.Delay(1500, ct);
                                if (_state.PacketCount == countBefore)
                                {
                                    if (neverConnected && idleAttempts == 0)
                                    {
                                        ResoniteMod.Msg("[ResoniteVRCFT] No response to /avatar/change yet; sending /vrcft/settings/forceRelevant fallback.");
                                    }
                                    SendForceRelevant(true);
                                }
                            }
                            else
                            {
                                SendForceRelevant(true);
                            }
                            break;
                    }

                    idleAttempts++;
                    await Task.Delay(neverConnected ? 3000 : 10000, ct);
                }
                else
                {
                    idleAttempts = 0;
                    await Task.Delay(3000, ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ResoniteMod.Warn($"[ResoniteVRCFT] Handshake loop warning: {ex.Message}");
                try
                {
                    await Task.Delay(3000, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public void SendAvatarChange()
    {
        SendOscMessage(new OscMessage("/avatar/change", VrcftAvatarConfig.AvatarId));
    }

    public void SendForceRelevant(bool enabled)
    {
        SendOscMessage(new OscMessage("/vrcft/settings/forceRelevant", enabled));
    }

    private void SendOscMessage(OscMessage message)
    {
        var targetIp = _address.Equals(IPAddress.Any) ? IPAddress.Loopback : _address;
        try
        {
            using var sender = new OscSender(targetIp, 0, _vrcftSendPort);
            sender.Connect();
            sender.Send(message);
        }
        catch (Exception ex)
        {
            ResoniteMod.Debug($"[ResoniteVRCFT] Failed sending '{message.Address}' to {targetIp}:{_vrcftSendPort}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            StopInternal();
        }
    }
}
