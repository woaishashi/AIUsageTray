# AIUsageTray

Unofficial Windows notification-area MVP inspired by [steipete/CodexBar](https://github.com/steipete/CodexBar).

The upstream app is a macOS menu bar app. AIUsageTray is a separate .NET WinForms tray app with no third-party dependencies (the only NuGet package is Microsoft's `System.IO.Ports`).

## Run

```powershell
dotnet run --project .\CodexBarWindows\CodexBarWindows.csproj
```

After launch, AIUsageTray appears in the Windows notification area. Right-click the tray icon for:

- `Refresh`
- `Providers`
- `Open config folder`
- `Exit`

## Providers

- Codex was removed on 2026-12-21. ChatGPT and Codex now share one usage allowance, and the local Codex session logs cannot show it correctly. A `codex` entry in an existing config is ignored.
- Claude: checks `claude --version` and common Claude config locations. Missing CLI/config is reported without crashing the app.
- Claude local usage: scans recent `.jsonl` project logs under `%CLAUDE_CONFIG_DIR%\projects`, `%USERPROFILE%\.config\claude\projects`, `%USERPROFILE%\.claude\projects`, and `%USERPROFILE%\.pi\agent\sessions`.
- OpenAI: uses `OPENAI_ADMIN_KEY` first, then compatible config `providers[].apiKey` for provider `openai`. When configured, it calls the OpenAI Admin API costs and completions usage endpoints and displays only aggregate totals.

## Compatible Config Lookup

Config resolution follows the MVP-compatible order:

1. `CODEXBAR_CONFIG`
2. `%USERPROFILE%\.config\codexbar\config.json`
3. `%USERPROFILE%\.codexbar\config.json`

The app reads provider settings from config but does not print, log, or write secrets. Opening Settings creates a safe default `config.json` and `README.txt` if the folder is empty, then opens `config.json`.

## Overview

- The glass-style overview is a single Claude card (420 wide), including all returned model-specific quota windows. Scroll to see additional providers or overflow rows.
- The default compact view is a small strip: one Claude row, one column per quota (five-hour, weekly, and each model-specific weekly window such as Fable), each with used percent, time until reset (`2:59` under a day, `2日14h` otherwise), and a thin bar. Hover a cell for the exact reset time.
- Double-click the window (or right-click → `詳細表示`) for the full overview; `縮小表示` returns. Drag anywhere in the compact view to move it.
- Claude continues to use the existing OAuth usage client. If its login has expired, sign in through Claude Code and refresh this app.
- The glass appearance uses layered gradients and translucent cards; it does not blur the desktop behind the window.

## Desk gauge (Arduino UNO + round LCD)

- When an Arduino UNO running `device/firmware` is plugged in over USB, AIUsageTray sends the used percent of the five-hour and weekly quota (the same figure the app shows) for Claude to it after every refresh and every 30 seconds. Nothing happens when no Arduino is connected.
- The port is found by the Arduino USB ID. Set `AIUSAGETRAY_GAUGE_PORT` (for example `COM8`) to choose one explicitly, such as for a clone board.
- Wiring is in `device/完成図.html`. Build and upload the firmware with PlatformIO: `pio run -d device/firmware -t upload`. Exit AIUsageTray first, because it keeps the port open.
- The line keeps its six-value format (`U,<5h used>,<minutes to reset>,<weekly used>,-1,-1,-1`); the last three were Codex and are always `-1`, so an older firmware keeps working.
- The gauge shows only the Claude screen. The ultrasonic sensor is no longer used (2026-12-21).
- A window whose reset time has passed is sent as 0% used until the next fetch.

## Verification

```powershell
dotnet run --project tests/AIUsageTray.Tests.csproj
# Optional: verify the configured Claude account and render a preview.
dotnet run --project tests/AIUsageTray.Tests.csproj -- --live
```

Preview images are written under the ignored `.tmp/` folder.

## Current Limits

- This is a tray-only MVP; there is no settings window yet.
- Claude quotas require a valid Claude Code OAuth login.
- OpenAI Admin API errors are intentionally summarized without response bodies to avoid exposing sensitive data.
- No installer, auto-start entry, custom icon, or release packaging is included yet.

## TODO

- Add a settings window for provider enablement and config editing with secret-safe controls.
- Add a custom tray icon and richer provider status presentation.
- Add packaging and startup integration for Windows.
