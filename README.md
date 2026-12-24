# Sinmai-Assist (`WkJ01N` Fork)

A MelonLoader mod for **maimai DX (`Sinmai.exe`)**, forked from [WYH2004-MC/Sinmai-Assist](https://github.com/WYH2004-MC/Sinmai-Assist) (`ad5cdbe`) and extended with score/DX-score planning, built-in QR code scanning, A/B loop practice, SpeedHack, granular audio mute, batch score farming, runtime presets, and SDGB 1.60.01 compatibility.

- **Current Version**: `v1.0.1`
- **Original Authors**: WYH2004 (Slim) & Error063
- **Fork Maintainer**: [WkJ01N](https://github.com/WkJ01N/Sinmai-Assist)
- **Target Runtime**: **MelonLoader 0.6.4 or lower** (higher versions crash on Unity 2018.4 MonoBleedingEdge)
- **Verified Game Build**: **SDGB 1.60.01 (`26000`)** (previously also verified on SDGB 1.56 / `25500`)

> [!WARNING]
> This is a gameplay modification / cheat mod. Use at your own risk.

---

## What's Different From Upstream (`WYH2004-MC/Sinmai-Assist`)

| Area | Upstream (`WYH2004-MC/Sinmai-Assist`) | This Fork (`WkJ01N/Sinmai-Assist`) |
| --- | --- | --- |
| **AutoPlay** | Fixed judgements (`Critical` / `Perfect` / `Great` / `Good`) and basic `Random*` modes | Adds **Rank / Custom Achievement Range (`Min %–Max %`) AutoPlay**, **minimum combo (`Any` / `FC` / `FC+` / `AP` / `AP+`)**, **DX Score Control (`0–5★` or custom DX `%` / range)**, realistic per-note judgement distributions, and mid-song takeover preserving earlier judgements |
| **DummyLogin QR Input** | Manual paste into the `Code` text box only | Built-in **native Win32 QR Scanner** (**Region drag-select**, **Full Screen**, **Clipboard image/text**) using the game's `zxing.unity.dll`; multi-QR smart selection picks the newest `SGWCMAID` timestamp (`YYMMDDHHMMSS`) and largest QR; auto-fills `Code` with optional auto-trigger `Code Login` |
| **Fast Skip** | `Default` and basic `Custom` achievement skip | Adds **Random Rank Skip** with full-chart native judgement generation for any rank/combo interval, plus SDGB 1.60 note/scoring compatibility |
| **Batch Score Farming** | Not available | Automated frozen queue over songs or categories, current/all difficulties, skip-existing, editable low-level boost probability profiles, native CN chunked uploads, and local recovery journal |
| **Practice Controls** | Basic `ChartController` pause / seek / record / return | Adds **A/B Loop Practice** (fresh judgements & combo per loop, configurable rest interval, non-scoring safety) and **independent Practice Speed (`0.50x–2.00x`) with optional CRI pitch preservation** |
| **SpeedHack** | Not available | Gameplay speed multiplier with optional global speed and CRI audio clock / pitch synchronization |
| **Audio Mute** | Not available | Per-category instant mute (**Song Music/Preview**, **Menu BGM**, **Game Effects**, **Menu Effects**, **Voices**, **Notifications**) plus **Whole-Game Mute** via Windows WASAPI audio sessions |
| **Settings, Presets & Hotkeys** | Static `Config.yml` + limited hardcoded keys in `KeyBindConfig.yml` | **Manual Runtime Settings (`RuntimeSettings.yml`)**, **named presets**, atomic multi-file saves with `.broken.*` backup recovery, and **unified click-to-bind Hotkeys** for all actions (with text-input suppression & conflict detection) |
| **SDGB 1.60 & Quality** | Targeted older builds; no automated test suite | Hardened for **SDGB 1.60.01 (`26000`)** (note profiles, camera enumeration safety, `ShowVersionInfo` field isolation, zero-alloc GUI), plus **offline unit & game-assembly verification tests** (`6.1M+` assertions) |

---

## Fork-Exclusive Features in Detail

### 1. Rank, Custom-Range & DX-Score AutoPlay (`ScorePlanner` / `RankAutoPlay`)
- **Achievement Targets**: Choose a standard rank (`D`–`SSS+`) or toggle **Use custom score range (%)** to target any decimal interval such as `100.5%–100.7%`.
- **Minimum Combo**: Enforce `Any`, `FC`, `FC+`, `AP`, or `AP+` (native theoretical score semantics).
- **DX Score Control**:
  - `Off`: Natural Critical ratio calibrated to the target achievement.
  - `Stars (0-5*)`: Exact SDGB integer-floor star boundaries (`0* <85%`, `1* 85%`, `2* 90%`, `3* 93%`, `4* 95%`, `5* 97%+`).
  - `Percent (%)`: Target a DX percentage interval (`DX Min`–`DX Max`) or enter equal values (e.g. `96`–`96`) to hit the nearest achievable integer DX score.
- **Realistic Judgement Solver**: Respects native reachable timing masks for `Tap`, `Hold`, `Slide`, `Touch`, `TouchHold`, `Break`, `EX`, and `ExSlide`; keeps Touch Critical rates high, distributes non-critical Perfects naturally across Tap/Hold, performs 2-note DX/achievement swaps on tight constraints (e.g. `99% + 5*`), and falls back to bounded exact DFS.
- **Mid-Song Takeover & Verification**: Can be enabled mid-song without overwriting existing judgements, and verifies both final achievement and native `DxScore` at song end.

### 2. Integrated QR Code Scanner for DummyLogin (`QrScreenScanner` / `QrCodeDecoder`)
- **Zero External Tool / Zero WinForms**: Uses pure Win32 GDI/User32 P/Invoke and the game's built-in `zxing.unity.dll`, avoiding `System.Windows.Forms` issues in Unity 2018.4 MonoBleedingEdge.
- **Three Capture Modes** (accessible in the `DummyLogin` tab and bindable in `Hotkeys`):
  - **Region QR**: Multi-monitor aware topmost dimmed overlay; drag a box over the WeChat QR code to decode and fill `Code` immediately (Right-click / `ESC` cancels).
  - **Screen QR**: Full virtual desktop scan on a background thread (never blocks Unity's main thread).
  - **Clipboard**: Decodes `CF_DIB` clipboard screenshots (24/32bpp `BI_RGB` and `BI_BITFIELDS`) or `SGWCMAID` text directly.
- **Multi-QR Smart Priority**: When multiple QR codes are visible (e.g. WeChat chat history thumbnails alongside the active QR popup), collects all candidates and picks by **(1) newest `SGWCMAID` embedded timestamp (`YYMMDDHHMMSS`)**, then **(2) largest pixel bounding box**.
- **Auto-Fill & Optional Auto-Login**: Automatically populates `DummyLoginPanel.DummyLoginCode`, with an optional toggle (`Auto trigger Code Login after QR scan` / `common.dummyLogin.autoLoginAfterQrScan`) to trigger `Code Login` immediately on valid `SGWCMAID` codes.

### 3. Random Rank Fast Skip (`FastSkip`)
- Adds a `Random` mode alongside `Default` and `Custom`, generating a full native judgement set inside the chosen rank and minimum combo bounds before finishing through the native result flow.

### 4. Batch Score Farming (`BatchController`)
- Freeze a song or category queue starting from the current selection (`current` or `all` difficulties, optional `skip existing`, optional `cross categories`).
- Editable **Low-Level Boost** probability profiles per displayed chart level.
- **Chunked CN Uploads & Recovery**: Uploads play logs in native track chunks, resetting track counters only after confirmed acknowledgements, and saves local progress journals for safe review/recovery after pauses or unknown upload responses.

### 5. A/B Loop Practice & Practice Audio (`PracticeLoop` / `PracticeAudio`)
- Mark `A` and `B` timestamps inside `ChartController`, loop with fresh judgements and combo each pass, and configure rest intervals (default `5s`).
- Adjust practice playback speed (`0.50x–2.00x`) independently of `SpeedHack`, with optional CRI pitch preservation.
- Practice sessions do not save or upload scores; use **Exit practice and restart whole song** to return to normal play.

### 6. SpeedHack & Granular Audio Mute (`SpeedHack` / `AudioMute`)
- **SpeedHack**: Adjust gameplay speed (`+0.1` / `-0.1` / `x1.0`) with optional global speed and CRI audio clock/pitch hooks.
- **Mute**: Independently mute Song Music/Preview, Menu BGM, Game Effects, Menu Effects, Voices, and Notifications without stopping song timing, plus **Mute whole game** controlling the game's Windows WASAPI sessions only.

### 7. Runtime Settings, Presets & Unified Hotkeys (`SettingsStore` / `Commands`)
- Startup module toggles stay in `Sinmai-Assist/Config.yml`.
- Live adjustments, presets, and DX/Range/Batch/Mute/Practice states save manually to `Sinmai-Assist/RuntimeSettings.yml` and `Sinmai-Assist/KeyBindConfig.yml` via atomic writes with automatic backup recovery on corrupted files.
- Bind any keyboard shortcut in **Hotkeys** (click `None` to capture, click again or `ESC` to cancel, click an existing key to clear). Hotkeys are suppressed while typing in text fields.

---

## Inherited Upstream Features

All core upstream capabilities remain available (with SDGB 1.60 stability fixes):

- **Cheat**: `AutoPlay` (fixed & legacy random modes), `FastSkip` (`Default` / `Custom`), `ChartController`, `AllCollection`, `UnlockMusic`, `UnlockMaster`, `UnlockEvent`, `UnlockUtage` (including 2P unlock), `ForceCurrentIsBest`, `ResetLoginBonusRecord`, `RewriteLoginBonusStamp`, `SetAllCharacterAsSameAndLock`.
- **Common**: `DummyLogin` (Chime/Aime), `CustomCameraId`, `BlockCoin`, `CustomVersionText`, `DisableMask`, `DisableBackground`, `Graphic` controls, `ForwardATouchRegionToButton`, `ForceQuickRetry`, `NetworkLogger`, `UnityLogger`, `PrintUserData`, `ExportUserData`, `AutoBackupData`, `InfinityTimer` (+ legacy), `ShowFPS`, `ShowInfo` (with server URL masking), `SinglePlayer`, `SkipWarningScreen`, `SkipFade`, `ChangeFadeStyle`, `IgnoreAnyGameInformation`, `ChangeDefaultOption`, `ChangeGameSettings`, `SafeMode`.
- **Fix**: `DisableEnvironmentCheck`, `DisableEncryption`, `DisableIniClear`, `DisableReboot`, `FixCheckAuth`, `FixDebugInput`, `ForceAsServer`, `RestoreCertificateValidation`, `RewriteNoteJudgeTiming`, `SkipVersionCheck`, `SkipCakeHashCheck`, `SkipSpecialNumCheck`.

---

## Installation & Quick Start

1. Install **MelonLoader 0.6.4** (or earlier) into your game `Package` directory.
2. Place `Sinmai-Assist.dll` into `Package/Mods/`.
3. Launch once to generate `Sinmai-Assist/Config.yml`, enable the modules you want (e.g. `dummyLogin`, `autoPlay`, `fastSkip`, `chartController`), and restart.
4. Use the in-game panel to configure AutoPlay / DX Score / QR Scanner / Practice / Mute / Hotkeys. Click **Save settings, presets and shortcuts** in the `Settings` tab to persist changes across restarts.

> [!NOTE]
> Do not run **Batch** simultaneously with AquaMai `ImmediateSave` or other automatic score uploaders.

---

## Building & Testing

### Build `Sinmai-Assist.dll`
1. Install the [.NET Framework 4.7.2 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net472) (or .NET SDK with the project's `Microsoft.NETFramework.ReferenceAssemblies.net472` package).
2. Place compatible SDGB managed DLLs (`Assembly-CSharp.dll`, `ChimeLib.NET.dll`, `AMDaemon.NET.dll`, `zxing.unity.dll`, Unity modules) in `Libs/`.
3. Build:

```powershell
dotnet build Sinmai-Assist.csproj -c Release
```

Output is written to `Output/Sinmai-Assist.dll` (with `YamlDotNet` and `EmbedIO` merged via `ILMerge.Fody`, while `zxing.unity.dll` stays external and resolves from the game's `Sinmai_Data/Managed/`).

### Run Offline Tests (.NET 10 SDK)

```powershell
dotnet run --project Tests/ScorePlanner.Tests.csproj -c Release -p:AllowMissingPrunePackageData=true
dotnet run --project Tests/Flows/Flows.csproj -c Release -p:AllowMissingPrunePackageData=true
```

Optional native game-assembly table & interface checks (requires `ilspycmd` and local game files; never launches the game or sends network requests):

```powershell
dotnet run --project Tests/ScorePlanner.Tests.csproj -c Release -p:AllowMissingPrunePackageData=true -- "GAME/Sinmai_Data/Managed/Assembly-CSharp.dll"
```

---

## Credits & Links

- Upstream repository: [WYH2004-MC/Sinmai-Assist](https://github.com/WYH2004-MC/Sinmai-Assist)
- [MelonLoader Wiki](https://melonwiki.xyz/#/modders/quickstart)
- [Harmony Documentation](https://harmony.pardeike.net/articles/patching-prefix.html)
