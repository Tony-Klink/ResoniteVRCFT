using System.Text.Json;
using System.Text.RegularExpressions;
using ResoniteModLoader;

namespace ResoniteVRCFT;

internal static class VrcftAvatarConfig
{
    public const string AvatarId = "resonite_vrcft";
    public const string AvatarName = "Resonite VRCFT (Galaxy XR)";

    internal readonly record struct ParameterSpec(string Name, string Address, string Type);

    /// <summary>
    /// Exact Unified Expressions v2 and status parameters consumed by ResoniteVRCFT.
    /// Matches VRCFaceTracking.Core's BaseParam regex and AvatarConfigFile JSON schema.
    /// </summary>
    public static readonly ParameterSpec[] Parameters =
    [
        // Tracking status booleans (no v2/ prefix in VRCFaceTracking.Core)
        new("EyeTrackingActive", "/avatar/parameters/EyeTrackingActive", "Bool"),
        new("ExpressionTrackingActive", "/avatar/parameters/ExpressionTrackingActive", "Bool"),
        new("LipTrackingActive", "/avatar/parameters/LipTrackingActive", "Bool"),

        // Eye gaze, openness, and pupils
        new("v2/EyeLeftX", "/avatar/parameters/v2/EyeLeftX", "Float"),
        new("v2/EyeLeftY", "/avatar/parameters/v2/EyeLeftY", "Float"),
        new("v2/EyeRightX", "/avatar/parameters/v2/EyeRightX", "Float"),
        new("v2/EyeRightY", "/avatar/parameters/v2/EyeRightY", "Float"),
        new("v2/EyeOpenLeft", "/avatar/parameters/v2/EyeOpenLeft", "Float"),
        new("v2/EyeOpenRight", "/avatar/parameters/v2/EyeOpenRight", "Float"),
        new("v2/PupilDiameterLeft", "/avatar/parameters/v2/PupilDiameterLeft", "Float"),
        new("v2/PupilDiameterRight", "/avatar/parameters/v2/PupilDiameterRight", "Float"),

        // Eye & brow expressions
        new("v2/EyeWideLeft", "/avatar/parameters/v2/EyeWideLeft", "Float"),
        new("v2/EyeWideRight", "/avatar/parameters/v2/EyeWideRight", "Float"),
        new("v2/EyeSquintLeft", "/avatar/parameters/v2/EyeSquintLeft", "Float"),
        new("v2/EyeSquintRight", "/avatar/parameters/v2/EyeSquintRight", "Float"),
        new("v2/BrowInnerUpLeft", "/avatar/parameters/v2/BrowInnerUpLeft", "Float"),
        new("v2/BrowInnerUpRight", "/avatar/parameters/v2/BrowInnerUpRight", "Float"),
        new("v2/BrowOuterUpLeft", "/avatar/parameters/v2/BrowOuterUpLeft", "Float"),
        new("v2/BrowOuterUpRight", "/avatar/parameters/v2/BrowOuterUpRight", "Float"),
        new("v2/BrowLowererLeft", "/avatar/parameters/v2/BrowLowererLeft", "Float"),
        new("v2/BrowLowererRight", "/avatar/parameters/v2/BrowLowererRight", "Float"),
        new("v2/BrowPinchLeft", "/avatar/parameters/v2/BrowPinchLeft", "Float"),
        new("v2/BrowPinchRight", "/avatar/parameters/v2/BrowPinchRight", "Float"),

        // Jaw & mouth closed
        new("v2/JawOpen", "/avatar/parameters/v2/JawOpen", "Float"),
        new("v2/JawLeft", "/avatar/parameters/v2/JawLeft", "Float"),
        new("v2/JawRight", "/avatar/parameters/v2/JawRight", "Float"),
        new("v2/JawForward", "/avatar/parameters/v2/JawForward", "Float"),
        new("v2/MouthClosed", "/avatar/parameters/v2/MouthClosed", "Float"),

        // Cheeks & nose
        new("v2/CheekPuffLeft", "/avatar/parameters/v2/CheekPuffLeft", "Float"),
        new("v2/CheekPuffRight", "/avatar/parameters/v2/CheekPuffRight", "Float"),
        new("v2/CheekSuckLeft", "/avatar/parameters/v2/CheekSuckLeft", "Float"),
        new("v2/CheekSuckRight", "/avatar/parameters/v2/CheekSuckRight", "Float"),
        new("v2/CheekSquintLeft", "/avatar/parameters/v2/CheekSquintLeft", "Float"),
        new("v2/CheekSquintRight", "/avatar/parameters/v2/CheekSquintRight", "Float"),
        new("v2/NoseSneerLeft", "/avatar/parameters/v2/NoseSneerLeft", "Float"),
        new("v2/NoseSneerRight", "/avatar/parameters/v2/NoseSneerRight", "Float"),

        // Lips & mouth
        new("v2/MouthUpperUpLeft", "/avatar/parameters/v2/MouthUpperUpLeft", "Float"),
        new("v2/MouthUpperUpRight", "/avatar/parameters/v2/MouthUpperUpRight", "Float"),
        new("v2/MouthLowerDownLeft", "/avatar/parameters/v2/MouthLowerDownLeft", "Float"),
        new("v2/MouthLowerDownRight", "/avatar/parameters/v2/MouthLowerDownRight", "Float"),
        new("v2/MouthUpperLeft", "/avatar/parameters/v2/MouthUpperLeft", "Float"),
        new("v2/MouthUpperRight", "/avatar/parameters/v2/MouthUpperRight", "Float"),
        new("v2/MouthLowerLeft", "/avatar/parameters/v2/MouthLowerLeft", "Float"),
        new("v2/MouthLowerRight", "/avatar/parameters/v2/MouthLowerRight", "Float"),
        new("v2/MouthCornerPullLeft", "/avatar/parameters/v2/MouthCornerPullLeft", "Float"),
        new("v2/MouthCornerPullRight", "/avatar/parameters/v2/MouthCornerPullRight", "Float"),
        new("v2/MouthFrownLeft", "/avatar/parameters/v2/MouthFrownLeft", "Float"),
        new("v2/MouthFrownRight", "/avatar/parameters/v2/MouthFrownRight", "Float"),
        new("v2/MouthDimpleLeft", "/avatar/parameters/v2/MouthDimpleLeft", "Float"),
        new("v2/MouthDimpleRight", "/avatar/parameters/v2/MouthDimpleRight", "Float"),
        new("v2/MouthStretchLeft", "/avatar/parameters/v2/MouthStretchLeft", "Float"),
        new("v2/MouthStretchRight", "/avatar/parameters/v2/MouthStretchRight", "Float"),
        new("v2/MouthTightenerLeft", "/avatar/parameters/v2/MouthTightenerLeft", "Float"),
        new("v2/MouthTightenerRight", "/avatar/parameters/v2/MouthTightenerRight", "Float"),
        new("v2/MouthPressLeft", "/avatar/parameters/v2/MouthPressLeft", "Float"),
        new("v2/MouthPressRight", "/avatar/parameters/v2/MouthPressRight", "Float"),
        new("v2/MouthRaiserUpper", "/avatar/parameters/v2/MouthRaiserUpper", "Float"),
        new("v2/MouthRaiserLower", "/avatar/parameters/v2/MouthRaiserLower", "Float"),
        new("v2/LipPuckerUpperLeft", "/avatar/parameters/v2/LipPuckerUpperLeft", "Float"),
        new("v2/LipPuckerUpperRight", "/avatar/parameters/v2/LipPuckerUpperRight", "Float"),
        new("v2/LipPuckerLowerLeft", "/avatar/parameters/v2/LipPuckerLowerLeft", "Float"),
        new("v2/LipPuckerLowerRight", "/avatar/parameters/v2/LipPuckerLowerRight", "Float"),
        new("v2/LipFunnelUpperLeft", "/avatar/parameters/v2/LipFunnelUpperLeft", "Float"),
        new("v2/LipFunnelUpperRight", "/avatar/parameters/v2/LipFunnelUpperRight", "Float"),
        new("v2/LipFunnelLowerLeft", "/avatar/parameters/v2/LipFunnelLowerLeft", "Float"),
        new("v2/LipFunnelLowerRight", "/avatar/parameters/v2/LipFunnelLowerRight", "Float"),
        new("v2/LipSuckUpperLeft", "/avatar/parameters/v2/LipSuckUpperLeft", "Float"),
        new("v2/LipSuckUpperRight", "/avatar/parameters/v2/LipSuckUpperRight", "Float"),
        new("v2/LipSuckLowerLeft", "/avatar/parameters/v2/LipSuckLowerLeft", "Float"),
        new("v2/LipSuckLowerRight", "/avatar/parameters/v2/LipSuckLowerRight", "Float"),

        // Tongue (Galaxy XR Android XR supports Out, Left, Right, Up, Down; Roll kept for broader VRCFT support)
        new("v2/TongueOut", "/avatar/parameters/v2/TongueOut", "Float"),
        new("v2/TongueLeft", "/avatar/parameters/v2/TongueLeft", "Float"),
        new("v2/TongueRight", "/avatar/parameters/v2/TongueRight", "Float"),
        new("v2/TongueUp", "/avatar/parameters/v2/TongueUp", "Float"),
        new("v2/TongueDown", "/avatar/parameters/v2/TongueDown", "Float"),
        new("v2/TongueRoll", "/avatar/parameters/v2/TongueRoll", "Float"),
    ];

    public static string BuildJson()
    {
        var payload = new
        {
            id = AvatarId,
            name = AvatarName,
            parameters = Parameters.Select(p => new
            {
                name = p.Name,
                input = new { address = p.Address, type = p.Type },
                output = new { address = p.Address, type = p.Type },
            }).ToArray(),
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Writes resonite_vrcft.json into all VRCFaceTracking.Avalonia OSC avatar config directories
    /// so VRCFT's AvatarConfigParser can resolve it cleanly on both Linux and Windows.
    /// </summary>
    public static void EnsureConfigFilesWritten()
    {
        var json = BuildJson();
        var targets = GetTargetOscDirectories();

        foreach (var oscRoot in targets)
        {
            try
            {
                var avatarDir = Path.Combine(oscRoot, "resonite", "Avatars");
                Directory.CreateDirectory(avatarDir);
                var filePath = Path.Combine(avatarDir, $"{AvatarId}.json");

                if (!File.Exists(filePath) || File.ReadAllText(filePath) != json)
                {
                    File.WriteAllText(filePath, json);
                    ResoniteMod.Msg($"[ResoniteVRCFT] Wrote VRCFT avatar config to {filePath}");
                }
            }
            catch (Exception ex)
            {
                ResoniteMod.Warn($"[ResoniteVRCFT] Failed to write VRCFT avatar config under '{oscRoot}': {ex.Message}");
            }
        }
    }

    internal static List<string> GetTargetOscDirectories()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(localAppData))
            {
                result.Add(Path.Combine(localAppData + "Low", "VRChat", "VRChat", "OSC"));
            }
            return result.ToList();
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            return result.ToList();
        }

        // Primary Linux path checked by VRCFaceTracking.Avalonia (VRChat.cs) when VRChat isn't running:
        // ~/.local/share/VRChat/vrchat/OSC
        result.Add(Path.Combine(home, ".local", "share", "VRChat", "vrchat", "OSC"));

        // Secondary Linux path checked by VRCFaceTracking.Avalonia: Steam Proton compatdata for VRChat (AppID 438100).
        // Writing here as well guarantees /avatar/change works even if VRCFT launched before ~/.local/share/VRChat existed.
        foreach (var steamLibrary in FindSteamLibrariesWithApp(home, "438100"))
        {
            var compatOsc = Path.Combine(
                steamLibrary,
                "steamapps",
                "compatdata",
                "438100",
                "pfx",
                "drive_c",
                "users",
                "steamuser",
                "AppData",
                "LocalLow",
                "VRChat",
                "VRChat",
                "OSC");

            var compatPrefix = Path.Combine(steamLibrary, "steamapps", "compatdata", "438100", "pfx");
            if (Directory.Exists(compatPrefix))
            {
                result.Add(compatOsc);
            }
        }

        return result.ToList();
    }

    private static IEnumerable<string> FindSteamLibrariesWithApp(string home, string appId)
    {
        string[] steamRoots =
        [
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"),
        ];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in steamRoots)
        {
            var vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
            {
                continue;
            }

            string content;
            try
            {
                content = File.ReadAllText(vdfPath);
            }
            catch
            {
                continue;
            }

            // Lightweight VDF library block parser (no external VDF library needed)
            var pathMatches = Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"");
            for (int i = 0; i < pathMatches.Count; i++)
            {
                int start = pathMatches[i].Index;
                int end = i + 1 < pathMatches.Count ? pathMatches[i + 1].Index : content.Length;
                var section = content.Substring(start, end - start);
                if (section.Contains($"\"{appId}\"", StringComparison.Ordinal))
                {
                    var libPath = pathMatches[i].Groups[1].Value.Replace("\\\\", "\\");
                    if (seen.Add(libPath))
                    {
                        yield return libPath;
                    }
                }
            }
        }
    }
}
