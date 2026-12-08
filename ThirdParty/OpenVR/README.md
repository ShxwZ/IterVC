# OpenVR SDK

IterVC's optional SteamVR integration uses Valve's OpenVR SDK:
https://github.com/ValveSoftware/openvr

Pinned release: **v2.18.4**

| File | Upstream path | Notes |
| --- | --- | --- |
| `openvr_api.dll` | `bin/win64/openvr_api.dll` | x64 loader, Authenticode-signed by Valve Corp. SHA-256 `5d2ab20db40a68d5042ae52b1caaeabe55e9df09ffe9445ae07e1a3969ef7135` |
| `openvr_api.cs` | `headers/openvr_api.cs` | Generated C# bindings, unchanged. Compiled into `IterVC.SteamVR`. |
| `LICENSE` | `LICENSE` | BSD-3-Clause |

The DLL is bundled in the .NET single-file executable like the RNNoise backend. It is only
loaded after the user enables the SteamVR integration **and** SteamVR is running; with the
integration off, IterVC never touches it.

To update: download the three files from a newer tagged release, update the version and hash
above, and run the SteamVR tests (`dotnet test --filter SteamVr`).
