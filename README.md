# ResoniteVRCFT

A [ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) mod for `.NET 11` that bridges modern **[VRCFaceTracking.Avalonia](https://github.com/dfgHiatus/VRCFaceTracking.Avalonia)** (v1.1.1.0+) with **Resonite's native `Eyes` and `Mouth` tracking drivers**, tuned for the **Samsung Galaxy XR (Android XR)** using the **ALXR** module.

## Features

- **Native Resonite `IInputDriver`**: Registers both `Eyes` and `Mouth` devices (all 17 `MouthParameterGroup`s) in `InputInterface`, so standard Resonite avatars (`EyeManager`, `AvatarRawEyeData`, `AvatarRawMouthData`, `AvatarExpressionDriver`) work out of the box with no manual Dynamic Variable wiring.
- **Full OSC Bundle support**: Uses Resonite's bundled `Rug.Osc` to parse both `OscBundle` packets (sent by modern VRCFT 5.2+ / `VRCFaceTracking.Avalonia 1.1.1.0`) and standalone `OscMessage` packets.
- **Zero-config VRCFT handshake & auto-reconnect**:
  - Automatically generates `resonite_vrcft.json` (76 exact Unified Expressions v2 + status parameters) in both `~/.local/share/VRChat/vrchat/OSC/resonite/Avatars/` and Steam VRChat compatdata (if present) and sends `/avatar/change`.
  - Automatically falls back to `/vrcft/settings/forceRelevant true` if VRCFT does not respond to `/avatar/change`.
  - Automatically reconnects if VRCFaceTracking is launched after Resonite or restarted mid-session.
- **Galaxy XR / ALXR Eye & Face Tuning**:
  - Exact inverse of ALXR's `NormalizedGaze` OpenXR radian eye gaze (`EulerRadians` mode) plus optional `Tangent` mode.
  - Full Android XR 68-expression mapping including independent eye gaze, eye widen/squint, inner/outer brows, jaw pose/open/lips-toward, cheeks, nose sneer, chin raise, lip funnel/suck/pucker/stretch/tighten/press, and 3-axis tongue tracking (`Out`, `Left/Right`, `Up/Down`).
  - Live-configurable settings via ResoniteModSettings (ports, handshake mode, gaze scale, vertical pitch offset, combined gaze toggle, desktop tracking toggle, device priority).

## Building (Nix + direnv)

```bash
cd ResoniteVRCFT
direnv allow
dotnet build -c Release
```

By default, building copies `ResoniteVRCFT.dll` directly into `/mnt/data_0/SteamLibrary/steamapps/common/Resonite/rml_mods/`.
Pass `-p:CopyToMods=false` to build without copying, or `-p:ResonitePath=/path/to/Resonite/` to override the Resonite directory.

## License

Licensed under the [GNU Affero General Public License v3.0](LICENSE).

