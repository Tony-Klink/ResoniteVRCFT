{
  description = "ResoniteVRCFT - Resonite mod bridging VRCFaceTracking (Avalonia / ALXR) for Galaxy XR eye and face tracking";

  inputs = {
    nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";
  };

  outputs = { self, nixpkgs, ... }:
    let
      systems = [ "x86_64-linux" "aarch64-linux" ];
      forAllSystems = nixpkgs.lib.genAttrs systems;
      pkgsFor = system: import nixpkgs { inherit system; };
    in
    {
      devShells = forAllSystems (system:
        let
          pkgs = pkgsFor system;
          dotnet = pkgs.dotnetCorePackages.dotnet_11;
          libs = with pkgs; [
            icu
            zlib
            openssl
          ];
        in
        {
          default = pkgs.mkShell {
            packages = [
              dotnet.sdk
              dotnet.runtime
            ] ++ libs;

            DOTNET_ROOT = "${dotnet.sdk}/share/dotnet";
            DOTNET_CLI_TELEMETRY_OPTOUT = "1";
            RESONITE_PATH = "/mnt/data_0/SteamLibrary/steamapps/common/Resonite/";

            shellHook = ''
              export LD_LIBRARY_PATH="${pkgs.lib.makeLibraryPath libs}''${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
            '';
          };
        });
    };
}
