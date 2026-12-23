# Nito Controller Studio

A Windows controller utility for creating per-game profiles, recording button macros, and checking exactly what your controller sends. Choose a virtual Xbox 360 or PlayStation 4 controller for games and apps that support it.

**Windows x64 · Free for personal use · Local storage · No API key or account required**

## Get started

1. Install the [Microsoft .NET 10 SDK for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The SDK includes the runtime and build tools.
2. [Download the source ZIP](https://github.com/Mrfunk2fresh4ya/Nito-Controller-Studio/archive/refs/heads/main.zip) and extract the whole folder.
3. Double-click **Start Nito Controller Studio.cmd**. The first run downloads build dependencies from NuGet and compiles the app.
4. Connect an XInput controller or a wired DualShock 4. Check the live buttons, triggers, and sticks. You can capture readings and edit profiles without a virtual controller driver.

## Make a profile

Enter a name under **Profile** and click **Create**. New profiles start with controller passthrough and no active macros. Choose a different profile from the list whenever you switch games.

In **Button macro editor**, choose a trigger, press **Record macro**, perform your sequence, then press **Stop recording macro**. Stopping saves the recorded sequence. Review the steps, adjust timing or repeat behavior, and click **Save** for further edits. Use **Clear** twice to remove a macro.

For existing DS4Windows profiles, stop the remapper and choose **Import DS4Windows profiles…**. Select the folder containing your XML files. The importer reads the originals and converts supported gamepad macros. It skips keyboard, mouse, and unsupported effects. Check the resulting mappings before starting output.

## Use a virtual controller

Virtual output requires a compatible ViGEmBus driver. The driver project has [reached end of life](https://docs.nefarius.at/projects/ViGEm/End-of-Life/). Review the maintainer's guidance and [official release information](https://github.com/nefarius/ViGEmBus/releases) before deciding whether to use it. The app does not install drivers or change system policies.

1. Choose your physical input. For a wired DualShock 4 with Xbox output, explicitly choose **Wired DS4**. For XInput, choose the correct slot.
2. Choose **Xbox 360** for games that expect XInput or **PlayStation 4** for games with compatible controller support.
3. Close competing remappers. A game may see the physical and virtual controllers at the same time. Acknowledge this risk, then click **Start virtual controller**. Automatic start is off by default.
4. Test a single press in a menu or offline session. If the game responds twice, stop the remapper and check the game's input settings.

Compatibility depends on the game, driver, and controller. This app produces gamepad input only. Check each game's rules before using virtual controllers or macros, especially in online or competitive play.

## Record and inspect input

Press **F9** to start a local recording and **F10** to save. Add markers to label observations. Stop virtual output before inspecting a saved session. Replay displays recorded readings without sending them to a game. CSV exports contain samples. Keep the original journal for markers.

Settings, profiles, captures, exports, and diagnostic logs stay under `%LOCALAPPDATA%\NitoControllerStudio\Public\` on your PC. This is a per-user folder. Keep these files private and review screenshots and logs before sharing them in issues.

## Build and test

Run from the extracted folder in PowerShell.

```powershell
dotnet build SteelplayBridge.sln -c Release
dotnet test SteelplayBridge.sln -c Release --no-build
dotnet publish src/SteelplayBridge.App/SteelplayBridge.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -o publish/dashboard
```

For a local self-contained build, launch `publish\dashboard\SteelplayCaptureStudio.exe`. Keep the output folder together. Automated tests cover synthetic inputs, profiles, recording, and virtual output logic. Actual game compatibility requires testing with your hardware.

## License

[Free for personal, non-commercial use](LICENSE). You can build and customize the app privately. Please share the repository link. Redistribution and commercial use require permission. [Third-party components](THIRD-PARTY-NOTICES.md) have their own licenses.
