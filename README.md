# ResoniteVRCFT

A [ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) mod for `.NET 11` that bridges modern **VRCFaceTracking** (**Windows 5.x**, **Steam VRCFaceTracking 6.0**, and **[VRCFaceTracking.Avalonia](https://github.com/dfgHiatus/VRCFaceTracking.Avalonia)**) with **Resonite's native `Eyes` and `Mouth` tracking drivers**.

Tested and tuned for **Samsung Galaxy XR** (ALXR), **PICO 4 Pro / Enterprise** ([UnifiedPicoModule](https://github.com/WolalaQAQ/UnifiedPicoModule)), and **Meta Quest Pro** (Meta Quest Link / OpenXR, Virtual Desktop, ALXR).

## Features

- **Native Resonite `IInputDriver`**: Registers both `Eyes` and `Mouth` devices (all 17 `MouthParameterGroup`s) in `InputInterface`, so standard Resonite avatars (`EyeManager`, `AvatarRawEyeData`, `AvatarRawMouthData`, `AvatarExpressionDriver`) work out of the box with no manual Dynamic Variable wiring.
- **Works with every modern VRCFaceTracking release**:
  - **Built-in OSCQuery HTTP + mDNS responder** (pure sockets, no admin permissions needed on Windows) so **Windows VRCFT 5.2.3 / 5.4.5 / Steam 6.0** auto-discovers Resonite without requiring VRChat to be installed or running. Auto-skips if VRChat is running.
  - **Steam VRCFaceTracking 6.0 binary stream (`/tracking/face/v1`)**: Decodes the 102-byte `UnifiedTrackingData` OSC blob at full module frame rate (e.g. 90 Hz on Pico 4 Pro `PicoET-Enhance`), while preserving voice lip-sync for eye-only users.
  - **Full OSC Bundle & v2 parameter support**: Parses both `OscBundle` packets (VRCFT 5.2+ / Avalonia 1.1.1.0) and standalone `OscMessage` packets, with automatic `resonite_vrcft.json` generation, `/avatar/change` handshake, and `/vrcft/settings/forceRelevant` fallback.
- **Headset-aware behavior**:
  - **Auto pupil tracking (`pupil_tracking_mode = Auto`)**: Automatically forwards real measured pupil diameter (e.g. PICO 4 Pro via `UnifiedPicoModule` + `PicoFacialBridge`) while ignoring fixed 5 mm placeholders (Galaxy XR / Quest Pro) so Resonite simulates natural pupils.
  - **Clean Quest Pro priority handoff**: Elevates `Eyes`/`Mouth` priority when VRCFT is active (overriding Resonite's built-in `SteamLinkOSC_Driver`) and drops priority when idle so native drivers remain undisturbed.
  - **Delta-safe liveness**: Respects VRCFT's delta-only OSC behavior and `EyeTrackingActive`/`ExpressionTrackingActive` status booleans so holding still never causes tracking dropouts or `/avatar/change` spam.
  - **Live ResoniteModSettings tuning**: Ports, OSCQuery/binary blob toggles, handshake mode, gaze projection (`EulerRadians` / `Tangent`), horizontal/vertical gaze scale, vertical pitch offset, combined gaze toggle, desktop testing mode, and debug logging.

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
