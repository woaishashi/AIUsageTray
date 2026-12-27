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
- ChatGPT: reads the allowance shared by ChatGPT and Codex with the Codex login (`%USERPROFILE%\.codex\auth.json`, or `auth.json` under `CODEX_HOME`) from `chatgpt.com/backend-api/wham/usage`. This is not a published API, so it may stop working. The figures appear on the PC and on the desk gauge. On the PC they are a `GPT` row in the compact view and a GPT card in the full overview. The other providers do not wait for this fetch. The GPT row keeps its previous figures (`確認中` the first time) until the new ones arrive. The tray icon gets no extra bar. The app never modifies the login file. Set `providers[].enabled` to `false` for id `chatgpt` to turn it off.
- Claude: checks `claude --version` and common Claude config locations. Missing CLI/config is reported without crashing the app.
- Claude local usage: scans recent `.jsonl` project logs under `%CLAUDE_CONFIG_DIR%\projects`, `%USERPROFILE%\.config\claude\projects`, `%USERPROFILE%\.claude\projects`, and `%USERPROFILE%\.pi\agent\sessions`.
- OpenAI: uses `OPENAI_ADMIN_KEY` first, then compatible config `providers[].apiKey` for provider `openai`. When configured, it calls the OpenAI Admin API costs and completions usage endpoints and displays only aggregate totals.
- Robot: shows this month's usage of the care robot as one rough yen figure. The numbers come from two sources.
  - Gemini: the Gemini API cost for the current UTC month, read from the Cloud Billing export in BigQuery. The app signs in with a service account key, runs one query, and sums `cost` for the rows whose service name contains `gemini` or `generative language`. `cost` is the amount before credits, so it shows what was used, not what will be invoiced.
    - Set the key file and the table with the environment variables `AIUSAGETRAY_GCP_KEY_FILE` and `AIUSAGETRAY_GCP_BILLING_TABLE`, or with `keyFile` and `billingTable` on the provider entry for id `robot`. The table is written as `project.dataset.table`, for example `my-proj.billing_export.gcp_billing_export_v1_0123AB_CDEF45_678901`.
    - In Google Cloud: turn on the standard usage cost export for the billing account (Billing → Billing export → BigQuery export), create a service account with the roles BigQuery Job User on the project and BigQuery Data Viewer on the dataset, and download its JSON key. A multi-region dataset (US or EU) is filled from the start of the previous month; a single-region dataset only from the day the export was turned on.
    - The export is half a day to a day behind. The app asks Google at most once every 30 minutes, and again when the UTC day changes or the setting changes.
    - When a later request fails, the amount already read for the same month and the same setting stays on show, with the failure written under it and the card marked `要確認`. A failed request is tried again at the next refresh.
    - A cost in JPY is shown as is. A cost in USD is converted at the month's rate (see below). Other currencies are reported as a failure.
    - The key file gives read access to your billing data. Keep it out of the repository and out of shared folders.
  - GPT: the OpenAI Admin API cost for the current UTC month (the same key lookup as the OpenAI provider), converted at the month's rate.
  - The yen per dollar rate is read once a month. At the first refresh of a new UTC month the app asks `api.frankfurter.dev` (the European Central Bank reference rate; no key, no account, and nothing is sent but the request itself), rounds the answer to a whole yen, and uses it for the rest of that month. The rate is saved as `usdjpy.json` next to the config file, and the cards show it (`$0.41 × 162 円`).
    - When the request fails, the app keeps the last saved rate (162 yen when none was ever saved) and tries again an hour later. An answer outside 50 to 500 yen is treated as a failure.
    - To set the rate by hand for the current month, edit `usdjpy.json` (`{"month":"2026-12","rate":162}`) and restart the app.
  - The amounts are rough. The monthly limit (3,000 yen) is fixed in code and cannot be set in the config. Set `providers[].enabled` to `false` for id `robot` to turn the provider off.
  - Both figures cover everything billed under that key or billing account, not only the robot.
  - The app no longer listens on the network. An earlier version received totals from the robot over UDP port `47811`; that was removed on 2026-12-23.

## Compatible Config Lookup

Config resolution follows the MVP-compatible order:

1. `CODEXBAR_CONFIG`
2. `%USERPROFILE%\.config\codexbar\config.json`
3. `%USERPROFILE%\.codexbar\config.json`

The app reads provider settings from config but does not print, log, or write secrets. Opening Settings creates a safe default `config.json` and `README.txt` if the folder is empty, then opens `config.json`.

## Overview

- The glass-style overview shows one card at a time (420 wide). The Claude card includes all returned model-specific quota windows. The window is as tall as the card on show, so there is no scrolling.
- When there is more than one card (Claude, then other providers, then Robot), click inside the card to move to the next one. Small dots under the card show how many cards there are and which one is on show. The buttons inside a card keep their own action.
- The default compact view is a small strip: one Claude row, one column per quota (five-hour, weekly, and each model-specific weekly window such as Fable), each with used percent, time until reset (`2:59` under a day, `2日14h` otherwise), and a thin bar. Hover a cell for the exact reset time.
- When the Robot provider is on, the compact view gets one more column, `ロボット今月`: this month's rough yen total against the 3,000 yen limit, with a thin bar. Hover the column for the breakdown (Gemini, GPT, today).
- The full overview also gets a Robot card (this month's total, the Gemini part and the GPT part).
- Double-click the window (or right-click → `詳細表示`) for the full overview; `縮小表示` returns. The cards are Claude, GPT, then Robot. Double-clicking the `GPT` row opens the GPT card. The `ロボット今月` column on the first row opens the Robot card. Anywhere else opens the Claude card. Drag anywhere in the compact view to move it.
- Claude continues to use the existing OAuth usage client. If its login has expired, sign in through Claude Code and refresh this app.
- The glass appearance uses layered gradients and translucent cards; it does not blur the desktop behind the window.

## Desk gauge (Arduino UNO + round LCD)

- When an Arduino UNO running `device/firmware` is plugged in over USB, AIUsageTray sends the Claude, GPT (the ChatGPT and Codex shared allowance), Fable and robot figures to it after every refresh and every 30 seconds. Percentages are the used share, the same figure the app shows. Nothing happens when no Arduino is connected.
- The port is found by the Arduino USB ID. Set `AIUSAGETRAY_GAUGE_PORT` (for example `COM8`) to choose one explicitly, such as for a clone board.
- Wiring is in `device/完成図.html`. Build and upload the firmware with PlatformIO: `pio run -d device/firmware -t upload`. Exit AIUsageTray first, because it keeps the port open.
- The line has ten values: `U,<Claude 5h used>,<Claude minutes to reset>,<Claude weekly used>,<GPT 5h used>,<GPT minutes to reset>,<GPT weekly used>,<Fable weekly used>,<robot yen this month>,<Gemini yen>,<OpenAI API yen>`. A value that is not known is `-1`. The line is at most 51 characters.
- The gauge has three screens (CLAUDE, GPT, ROBOT); hold a hand over the ultrasonic sensor (Trig on pin 3, Echo on pin 2) to switch. A hand counts when it is closer than 12 cm. If something near the sensor (a keyboard, the desk) keeps reflecting at a short distance, the gauge learns that distance after about three seconds and then needs the hand to be at least 3 cm closer than it. Take the hand away before the next switch.
- CLAUDE shows the five-hour quota (outer ring, large number, time to reset) and, on the second line, the weekly quota (`7d`) and the Fable weekly quota (`Fb`). GPT shows the same for the ChatGPT and Codex shared allowance. ROBOT shows this month's yen (the ring is the share of the 3,000 yen limit) and the Gemini (`G`) and OpenAI API (`O`) parts; a part of 1,000 yen or more is shown in thousands (`2k`).
- For checking over the serial port (115200 bps): `D` returns the measured distance and the current threshold, `N` moves to the next screen, `P` reads the sensor pins.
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
