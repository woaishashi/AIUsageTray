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
- Robot: shows this month's usage of the care robot as one rough yen figure. The numbers come from two sources.
  - Gemini: the robot (CoreS3) counts its own month total and sends it over the LAN by UDP to port `47811`. One datagram is one JSON object (UTF-8, at most 512 bytes), for example `{"v":1,"kind":"robot-usage","id":"4F39DC","provider":"gemini","month":202612,"month_yen":150.25,"month_in":1200000,"month_out":86000}`. `month_yen` is the robot's running total for that month, so a lost datagram is made up by the next one. `month_in` and `month_out` (month token totals) are optional.
  - A datagram is accepted only when all of these hold; anything else is dropped silently: 1 to 512 bytes; a JSON object; `v` is the integer 1; `kind` is `"robot-usage"`; `id` is 1 to 16 characters of ASCII `A-Z a-z 0-9 _ -`; `provider` is `"gemini"` or `"openai"` (lower case); `month` is an integer `yyyymm` from 200001 to 209912 with a month of 01 to 12; `month_yen` is a number from 0 to 1,000,000; `month_in` and `month_out`, when present, are integers from 0 to 10^12. `v`, `kind`, `id`, `provider`, `month` and `month_yen` are required.
  - GPT: the OpenAI Admin API cost for the current UTC month (the same key lookup as the OpenAI provider), converted at a fixed 1 USD = 150 JPY.
  - The first time the app runs, Windows Firewall asks whether to allow it on private networks. Allow it, or the robot's datagrams never arrive.
  - The amounts are rough. The rate (150 yen per dollar) and the monthly limit (3,000 yen) are fixed in code and cannot be set in the config. Set `providers[].enabled` to `false` for id `robot` to turn the provider off.
  - A datagram whose `month` is later than this PC's current month is dropped, so a robot with a wrong clock cannot hide the real total. A datagram for a past month is kept but not counted.
  - The totals the robots sent are kept in `%LOCALAPPDATA%\AIUsageTray\robot-usage.json` so they survive a restart. The file is written at most once every 10 seconds and once more when the app exits. At most 64 robot-and-provider pairs are kept; when the table is full, entries for past months are dropped first.
  - There is no authentication. Anyone on the same LAN can send a datagram and change the number shown. Treat the figure as a rough guide, and check the provider's own dashboard before acting on it.

## Compatible Config Lookup

Config resolution follows the MVP-compatible order:

1. `CODEXBAR_CONFIG`
2. `%USERPROFILE%\.config\codexbar\config.json`
3. `%USERPROFILE%\.codexbar\config.json`

The app reads provider settings from config but does not print, log, or write secrets. Opening Settings creates a safe default `config.json` and `README.txt` if the folder is empty, then opens `config.json`.

## Overview

- The glass-style overview is a single Claude card (420 wide), including all returned model-specific quota windows. Scroll to see additional providers or overflow rows.
- The default compact view is a small strip: one Claude row, one column per quota (five-hour, weekly, and each model-specific weekly window such as Fable), each with used percent, time until reset (`2:59` under a day, `2日14h` otherwise), and a thin bar. Hover a cell for the exact reset time.
- When the Robot provider is on, the compact view gets one more column, `ロボット今月`: this month's rough yen total against the 3,000 yen limit, with a thin bar. Hover the column for the breakdown (Gemini, GPT, today).
- The full overview also gets a Robot card below the Claude card (this month's total, the Gemini part and the GPT part). It is reached by scrolling.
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
