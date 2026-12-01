using System.Net;
using System.Net.Sockets;
using ResoniteModLoader;
using Rug.Osc;

namespace ResoniteVRCFT;

public enum VrcftHandshakeMode
{
    /// <summary>
    /// Writes resonite_vrcft.json and sends /avatar/change first for minimal bandwidth;
    /// automatically falls back to /vrcft/settings/forceRelevant if VRCFT does not respond.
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
/// Receives OSC messages and OSC bundles from VRCFaceTracking.Avalonia and performs
/// automatic handshake and reconnection against VRCFT's OSC input port.
/// </summary>
public sealed class VrcftOscClient : IDisposable
{
    private readonly VrcftTrackingState _state;
    private readonly object _lifecycleLock = new();

    private OscReceiver? _receiver;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private Task? _handshakeTask;

    private IPAddress _address = IPAddress.Loopback;
    private int _receivePort = 9000;
    private int _vrcftSendPort = 9001;
    private VrcftHandshakeMode _handshakeMode = VrcftHandshakeMode.Auto;
    private bool _disposed;

    public VrcftOscClient(VrcftTrackingState state)
    {
        _state = state;
    }

    public void StartOrReconfigure(string address, int receivePort, int vrcftSendPort, VrcftHandshakeMode handshakeMode)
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

            if (_handshakeMode is VrcftHandshakeMode.Auto or VrcftHandshakeMode.AvatarConfig)
            {
                VrcftAvatarConfig.EnsureConfigFilesWritten();
            }

            try
            {
                _receiver = new OscReceiver(_address, _receivePort);
                _receiver.Connect();
                ResoniteMod.Msg($"[ResoniteVRCFT] Listening for VRCFaceTracking OSC on {_address}:{_receivePort} (handshake -> {_address}:{_vrcftSendPort}, mode={_handshakeMode})");
            }
            catch (Exception ex)
            {
                ResoniteMod.Error($"[ResoniteVRCFT] Failed to bind OSC receiver on {_address}:{_receivePort}: {ex.Message}");
                _receiver?.Dispose();
                _receiver = null;
                return;
            }

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var receiver = _receiver;

            _receiveTask = Task.Run(() => ReceiveLoop(receiver, ct), ct);
            _handshakeTask = Task.Run(() => HandshakeLoop(ct), ct);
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

        // VRCFT native eye gaze fallback sends two floats (pitchDeg, yawDeg)
        if (message.Address == "/tracking/eye/CenterPitchYaw" && message.Count >= 2 &&
            message[0] is float pitchDeg && message[1] is float yawDeg)
        {
            _state.ApplyCenterPitchYaw(pitchDeg, yawDeg);
            return;
        }

        _state.ApplyParameter(message.Address, message[0]);
    }

    private async Task HandshakeLoop(CancellationToken ct)
    {
        int consecutiveIdleAttempts = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Re-send handshake whenever we haven't received packets recently (e.g. startup or VRCFT restart)
                if (_state.SecondsSinceLastAnyPacket > 3.0)
                {
                    long countBefore = _state.PacketCount;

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
                            if (consecutiveIdleAttempts % 2 == 0)
                            {
                                SendAvatarChange();
                                await Task.Delay(1500, ct);
                                if (_state.PacketCount == countBefore)
                                {
                                    ResoniteMod.Msg("[ResoniteVRCFT] No response to /avatar/change yet; sending /vrcft/settings/forceRelevant fallback.");
                                    SendForceRelevant(true);
                                }
                            }
                            else
                            {
                                SendForceRelevant(true);
                            }
                            break;
                    }

                    consecutiveIdleAttempts++;
                }
                else
                {
                    consecutiveIdleAttempts = 0;
                }

                await Task.Delay(3000, ct);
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
