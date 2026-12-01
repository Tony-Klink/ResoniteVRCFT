using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ResoniteModLoader;

namespace ResoniteVRCFT;

/// <summary>
/// Lightweight, zero-admin OSCQuery HTTP + mDNS responder compatible with official
/// Windows VRCFaceTracking (5.2.3, 5.4.5, and Steam 6.0.0.0) without requiring VRChat
/// to be installed or running.
/// </summary>
internal sealed class VrcftOscQueryServer : IDisposable
{
    private const string ServiceInstanceName = "VRChat-Client-ResoniteVRCFT";
    private const int MdnsPort = 5353;
    private static readonly IPAddress MdnsAddress = IPAddress.Parse("224.0.0.251");
    private static readonly IPEndPoint MdnsEndpoint = new(MdnsAddress, MdnsPort);

    private readonly int _oscReceivePort;
    private readonly bool _preferBinaryBlob;
    private readonly Action<string>? _onClientQueried;

    private TcpListener? _httpListener;
    private UdpClient? _mdnsReceiver;
    private readonly List<UdpClient> _mdnsSenders = [];
    private CancellationTokenSource? _cts;
    private bool _disposed;

    private readonly string _hostInfoJson;
    private readonly string _avatarJson;
    private readonly string _avatarChangeJson;
    private readonly string _avatarFullFaceJson;
    private readonly string _avatarParametersJson;
    private readonly string _rootJson;

    public int HttpPort { get; private set; }

    public VrcftOscQueryServer(int oscReceivePort, bool preferBinaryBlob, Action<string>? onClientQueried = null)
    {
        _oscReceivePort = oscReceivePort;
        _preferBinaryBlob = preferBinaryBlob;
        _onClientQueried = onClientQueried;

        _hostInfoJson = BuildHostInfoJson(oscReceivePort);
        (_rootJson, _avatarJson, _avatarChangeJson, _avatarFullFaceJson, _avatarParametersJson) =
            BuildOscQueryTreeJson(preferBinaryBlob);
    }

    public bool Start()
    {
        if (IsVrChatRunning())
        {
            ResoniteMod.Msg("[ResoniteVRCFT] VRChat process detected; skipping OSCQuery mDNS advertisement to avoid conflict.");
            return false;
        }

        _cts = new CancellationTokenSource();

        try
        {
            // Pure TcpListener on 127.0.0.1:0 needs no Windows URLACL or administrator privileges.
            _httpListener = new TcpListener(IPAddress.Loopback, 0);
            _httpListener.Start();
            HttpPort = ((IPEndPoint)_httpListener.LocalEndpoint).Port;
        }
        catch (Exception ex)
        {
            ResoniteMod.Warn($"[ResoniteVRCFT] Failed to start OSCQuery HTTP server: {ex.Message}");
            Stop();
            return false;
        }

        _ = Task.Run(() => AcceptHttpLoop(_httpListener, _cts.Token), _cts.Token);
        StartMdns(_cts.Token);

        ResoniteMod.Msg($"[ResoniteVRCFT] OSCQuery server listening on http://127.0.0.1:{HttpPort}/ (OSC port {_oscReceivePort}, fullFaceBlob={_preferBinaryBlob})");
        return true;
    }

    public void SendAnnouncement()
    {
        if (_disposed || HttpPort <= 0 || _mdnsSenders.Count == 0)
        {
            return;
        }

        byte[] packet = BuildMdnsResponsePacket(HttpPort);
        foreach (var sender in _mdnsSenders)
        {
            try
            {
                sender.Send(packet, packet.Length, MdnsEndpoint);
            }
            catch
            {
                // Ignore transient interface send errors
            }
        }
    }

    private void StartMdns(CancellationToken ct)
    {
        try
        {
            var localIps = GetLocalNonLoopbackIpv4Addresses();
            foreach (var ip in localIps)
            {
                try
                {
                    var sender = new UdpClient(AddressFamily.InterNetwork);
                    sender.Client.ExclusiveAddressUse = false;
                    sender.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    sender.Client.Bind(new IPEndPoint(ip, MdnsPort));
                    sender.JoinMulticastGroup(MdnsAddress, ip);
                    sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
                    _mdnsSenders.Add(sender);
                }
                catch
                {
                    // Try remaining interfaces
                }
            }

            // Fallback sender on ephemeral port if port 5353 bind was unavailable on individual interfaces
            if (_mdnsSenders.Count == 0)
            {
                foreach (var ip in localIps)
                {
                    try
                    {
                        var sender = new UdpClient(AddressFamily.InterNetwork);
                        sender.Client.Bind(new IPEndPoint(ip, 0));
                        sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
                        _mdnsSenders.Add(sender);
                    }
                    catch
                    {
                        // Ignore
                    }
                }
            }

            // Receiver to answer VRCFT's _oscjson._tcp.local queries when VRCFT starts after Resonite
            try
            {
                _mdnsReceiver = new UdpClient(AddressFamily.InterNetwork);
                _mdnsReceiver.Client.ExclusiveAddressUse = false;
                _mdnsReceiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _mdnsReceiver.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
                foreach (var ip in localIps)
                {
                    try
                    {
                        _mdnsReceiver.JoinMulticastGroup(MdnsAddress, ip);
                    }
                    catch
                    {
                        // Ignore per-interface join failures
                    }
                }

                _ = Task.Run(() => MdnsListenLoop(_mdnsReceiver, ct), ct);
            }
            catch (Exception ex)
            {
                ResoniteMod.Debug($"[ResoniteVRCFT] mDNS listener bind skipped ({ex.Message}); proactive announcements still active.");
            }

            SendAnnouncement();
        }
        catch (Exception ex)
        {
            ResoniteMod.Warn($"[ResoniteVRCFT] mDNS setup warning (OSCQuery HTTP still active): {ex.Message}");
        }
    }

    private async Task MdnsListenLoop(UdpClient receiver, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await receiver.ReceiveAsync(ct);
                if (IsOscJsonQuery(result.Buffer))
                {
                    SendAnnouncement();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task AcceptHttpLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleHttpClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch
            {
                client?.Dispose();
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleHttpClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 2000;
                client.SendTimeout = 2000;

                using var stream = client.GetStream();
                var buffer = new byte[4096];
                int read = await stream.ReadAsync(buffer, ct);
                if (read <= 0)
                {
                    return;
                }

                string requestText = Encoding.ASCII.GetString(buffer, 0, read);
                int lineEnd = requestText.IndexOf("\r\n", StringComparison.Ordinal);
                string requestLine = lineEnd > 0 ? requestText.Substring(0, lineEnd) : requestText;
                string[] parts = requestLine.Split(' ');
                string rawTarget = parts.Length >= 2 ? parts[1] : "/";

                string body;
                int statusCode = 200;
                string statusText = "OK";

                if (rawTarget.Contains("HOST_INFO", StringComparison.OrdinalIgnoreCase))
                {
                    body = _hostInfoJson;
                    _onClientQueried?.Invoke("HOST_INFO");
                }
                else
                {
                    int qIdx = rawTarget.IndexOf('?');
                    string path = (qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget).TrimEnd('/');
                    if (string.IsNullOrEmpty(path)) path = "/";

                    switch (path)
                    {
                        case "/":
                            body = _rootJson;
                            _onClientQueried?.Invoke("/");
                            break;
                        case "/avatar":
                            body = _avatarJson;
                            _onClientQueried?.Invoke("/avatar");
                            break;
                        case "/avatar/change":
                            body = _avatarChangeJson;
                            break;
                        case "/avatar/avatarfullfacetracking":
                            body = _avatarFullFaceJson;
                            break;
                        case "/avatar/parameters":
                            body = _avatarParametersJson;
                            _onClientQueried?.Invoke("/avatar/parameters");
                            break;
                        default:
                            statusCode = 404;
                            statusText = "Not Found";
                            body = "{}";
                            break;
                    }
                }

                byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
                string header =
                    $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                    "Content-Type: application/json; charset=utf-8\r\n" +
                    "Pragma: no-cache\r\n" +
                    $"Content-Length: {bodyBytes.Length}\r\n" +
                    "Connection: close\r\n\r\n";
                byte[] headerBytes = Encoding.ASCII.GetBytes(header);

                await stream.WriteAsync(headerBytes, ct);
                await stream.WriteAsync(bodyBytes, ct);
                await stream.FlushAsync(ct);
            }
            catch
            {
                // Ignore client disconnect errors
            }
        }
    }

    internal static bool IsOscJsonQuery(byte[] packet)
    {
        // Minimum DNS header is 12 bytes; QR bit (0x8000) must be 0 (query) and QDCOUNT > 0
        if (packet.Length < 12)
        {
            return false;
        }

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2, 2));
        if ((flags & 0x8000) != 0)
        {
            return false;
        }

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        if (qdCount == 0)
        {
            return false;
        }

        // Check for "_oscjson" label anywhere in the question section
        string ascii = Encoding.ASCII.GetString(packet, 12, packet.Length - 12);
        return ascii.Contains("_oscjson", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds an mDNS response packet matching VRCFaceTracking.Core.mDNS.MulticastDnsService.ResolveVrChatClient:
    /// QR=1, ANCOUNT=1 (PTR _oscjson._tcp.local -> VRChat-Client-ResoniteVRCFT._oscjson._tcp.local),
    /// ARCOUNT=3 (TXT, SRV with HTTP port, A with 127.0.0.1).
    /// </summary>
    internal static byte[] BuildMdnsResponsePacket(int httpPort)
    {
        var buf = new List<byte>(256);

        // Header: ID=0, Flags=0x8400 (QR=1, AA=1), QD=0, AN=1, NS=0, AR=3
        WriteUInt16(buf, 0);
        WriteUInt16(buf, 0x8400);
        WriteUInt16(buf, 0);
        WriteUInt16(buf, 1);
        WriteUInt16(buf, 0);
        WriteUInt16(buf, 3);

        string[] serviceType = ["_oscjson", "_tcp", "local"];
        string[] qualifiedName = [ServiceInstanceName, "_oscjson", "_tcp", "local"];
        string[] targetHost = [ServiceInstanceName, "oscjson", "tcp"];

        // Answer 0: PTR (Type=12)
        var ptrData = new List<byte>();
        WriteDomainLabels(ptrData, qualifiedName);
        WriteResourceRecord(buf, serviceType, type: 12, ttlSeconds: 120, ptrData);

        // Additional 0: TXT (Type=16) "txtvers=1"
        var txtData = new List<byte>();
        byte[] txtBytes = Encoding.ASCII.GetBytes("txtvers=1");
        txtData.Add((byte)txtBytes.Length);
        txtData.AddRange(txtBytes);
        WriteResourceRecord(buf, qualifiedName, type: 16, ttlSeconds: 120, txtData);

        // Additional 1: SRV (Type=33) priority=0, weight=0, port=httpPort, target=targetHost
        var srvData = new List<byte>();
        WriteUInt16(srvData, 0);
        WriteUInt16(srvData, 0);
        WriteUInt16(srvData, (ushort)httpPort);
        WriteDomainLabels(srvData, targetHost);
        WriteResourceRecord(buf, qualifiedName, type: 33, ttlSeconds: 120, srvData);

        // Additional 2: A (Type=1) 127.0.0.1
        var aData = new List<byte> { 127, 0, 0, 1 };
        WriteResourceRecord(buf, targetHost, type: 1, ttlSeconds: 120, aData);

        return buf.ToArray();
    }

    internal static string BuildHostInfoJson(int oscReceivePort)
    {
        var hostInfo = new Dictionary<string, object>
        {
            ["NAME"] = ServiceInstanceName,
            ["EXTENSIONS"] = new Dictionary<string, bool>
            {
                ["ACCESS"] = true,
                ["CLIPMODE"] = false,
                ["RANGE"] = true,
                ["TYPE"] = true,
                ["VALUE"] = true,
            },
            ["OSC_IP"] = "127.0.0.1",
            ["OSC_PORT"] = oscReceivePort,
            ["OSC_TRANSPORT"] = "UDP",
        };
        return JsonSerializer.Serialize(hostInfo);
    }

    internal static (string Root, string Avatar, string Change, string FullFace, string Parameters)
        BuildOscQueryTreeJson(bool preferBinaryBlob)
    {
        var v2Contents = new Dictionary<string, object>(StringComparer.Ordinal);
        var paramContents = new Dictionary<string, object>(StringComparer.Ordinal);

        foreach (var spec in VrcftAvatarConfig.Parameters)
        {
            bool isBool = spec.Type == "Bool";
            var leaf = new Dictionary<string, object>
            {
                ["FULL_PATH"] = spec.Address,
                ["ACCESS"] = 3,
                ["TYPE"] = isBool ? "T" : "f",
                ["VALUE"] = isBool ? new object[] { false } : new object[] { 0.0f },
            };

            if (spec.Name.StartsWith("v2/", StringComparison.Ordinal))
            {
                string shortName = spec.Name.Substring(3);
                v2Contents[shortName] = leaf;
            }
            else
            {
                paramContents[spec.Name] = leaf;
            }
        }

        paramContents["v2"] = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/avatar/parameters/v2",
            ["ACCESS"] = 0,
            ["CONTENTS"] = v2Contents,
        };

        var changeNode = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/avatar/change",
            ["ACCESS"] = 1,
            ["TYPE"] = "s",
            ["VALUE"] = new object[] { VrcftAvatarConfig.AvatarId },
        };

        var nameNode = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/avatar/name",
            ["ACCESS"] = 1,
            ["TYPE"] = "s",
            ["VALUE"] = new object[] { VrcftAvatarConfig.AvatarName },
        };

        var fullFaceNode = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/avatar/avatarfullfacetracking",
            ["ACCESS"] = 1,
            ["TYPE"] = preferBinaryBlob ? "T" : "F",
            ["VALUE"] = new object[] { preferBinaryBlob },
        };

        var parametersNode = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/avatar/parameters",
            ["ACCESS"] = 0,
            ["CONTENTS"] = paramContents,
        };

        var avatarNode = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/avatar",
            ["ACCESS"] = 0,
            ["CONTENTS"] = new Dictionary<string, object>
            {
                ["change"] = changeNode,
                ["name"] = nameNode,
                ["avatarfullfacetracking"] = fullFaceNode,
                ["parameters"] = parametersNode,
            },
        };

        var rootNode = new Dictionary<string, object>
        {
            ["FULL_PATH"] = "/",
            ["ACCESS"] = 0,
            ["CONTENTS"] = new Dictionary<string, object>
            {
                ["avatar"] = avatarNode,
            },
        };

        return (
            JsonSerializer.Serialize(rootNode),
            JsonSerializer.Serialize(avatarNode),
            JsonSerializer.Serialize(changeNode),
            JsonSerializer.Serialize(fullFaceNode),
            JsonSerializer.Serialize(parametersNode));
    }

    private static List<IPAddress> GetLocalNonLoopbackIpv4Addresses()
    {
        var list = new List<IPAddress>();
        try
        {
            foreach (var net in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (net.OperationalStatus != OperationalStatus.Up ||
                    net.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                if (OperatingSystem.IsWindows() &&
                    (!net.SupportsMulticast || net.GetIPProperties().MulticastAddresses.Count == 0))
                {
                    continue;
                }

                foreach (var addr in net.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        list.Add(addr.Address);
                        break;
                    }
                }
            }
        }
        catch
        {
            // Ignore enumeration errors
        }
        return list;
    }

    private static bool IsVrChatRunning()
    {
        try
        {
            return Process.GetProcessesByName("VRChat").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteResourceRecord(List<byte> buf, string[] labels, ushort type, uint ttlSeconds, List<byte> rdata)
    {
        WriteDomainLabels(buf, labels);
        WriteUInt16(buf, type);
        WriteUInt16(buf, 1); // Class IN
        WriteUInt32(buf, ttlSeconds);
        WriteUInt16(buf, (ushort)rdata.Count);
        buf.AddRange(rdata);
    }

    private static void WriteDomainLabels(List<byte> buf, string[] labels)
    {
        foreach (var label in labels)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(label);
            buf.Add((byte)bytes.Length);
            buf.AddRange(bytes);
        }
        buf.Add(0);
    }

    private static void WriteUInt16(List<byte> buf, ushort value)
    {
        buf.Add((byte)(value >> 8));
        buf.Add((byte)(value & 0xFF));
    }

    private static void WriteUInt32(List<byte> buf, uint value)
    {
        buf.Add((byte)((value >> 24) & 0xFF));
        buf.Add((byte)((value >> 16) & 0xFF));
        buf.Add((byte)((value >> 8) & 0xFF));
        buf.Add((byte)(value & 0xFF));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _httpListener?.Stop(); } catch { }
        _httpListener = null;

        try { _mdnsReceiver?.Close(); _mdnsReceiver?.Dispose(); } catch { }
        _mdnsReceiver = null;

        foreach (var sender in _mdnsSenders)
        {
            try { sender.Close(); sender.Dispose(); } catch { }
        }
        _mdnsSenders.Clear();

        _cts?.Dispose();
        _cts = null;
        HttpPort = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
