# WORKLOG

## 2026-09-26: Compact always-visible layout

- Default window reduced from 820 × 580 to 520 × 300 logical pixels (about 67% less area), keeping Codex and Claude side by side.
- Compact cards retain five-hour/weekly usage, reset countdowns, connection status, latest Codex model, and observation times. Full model quotas and additional providers remain accessible via 詳細; 縮小表示 returns to compact mode.
- Layout toggling resets scrolling and keeps the window within its current monitor. Verified build, existing regression checks, and rendered compact layout.

## 2026-09-26: Glass overview and Codex metadata

- Replaced provider tabs with side-by-side Codex/Claude glass-style cards, all model quota rows, overflow scrolling, and retained extra provider cards and settings/refresh actions.
- Fixed the assumption that Codex primary always means five hours: the current account returns a 10,080-minute primary window and no secondary. Both local events and the Codex account usage tool confirmed that it is weekly-only.
- Read the latest local turn model separately from quota data; verified `gpt-6-astra` on the live account. No model quota percentages are invented.
- Skip null/empty/malformed quota records, retain explicit zero, compare event timestamps across files, and flag old/reset snapshots.
- Verified 14 checks including real Codex weekly/model reads; rendered synthetic multi-model and live previews. Claude currently requires reauthentication; no credential files were modified.
- Official protocol reference reviewed: https://learn.chatgpt.com/docs/app-server. This change retains local-log Codex reads rather than introducing app-server authentication.
- Glass styling is painted gradients and translucent cards, not native desktop background blur.

## 2026-07-06

### 今回やったこと

- 空の作業フォルダに `CodexBarWindows` WinForms プロジェクトを作成した。
- フォーム表示ではなく `NotifyIcon` + `ApplicationContext` の通知領域常駐アプリに変更した。
- 右クリックメニューに `Refresh` / `Providers` / `Open config folder` / `Exit` を追加した。
- `IUsageProvider` / `ProviderSnapshot` / `UsageWindow` の provider 抽象を追加した。
- Codex / Claude / OpenAI の MVP provider を追加した。
- CodexBar 互換 config 探索を追加した。
- API key / cookie / auth.json の中身を表示しない方針で実装した。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- `CodexBarWindows.exe` を起動し、プロセスが常駐して初期化で落ちないことを確認した。
- Windows UI 操作用ブリッジがこの環境では起動できなかったため、通知領域アイコンの目視、右クリックメニュー操作、メニュー経由の `Exit` は未確認。

### 既知の制限

- Codex / Claude は CLI と config の存在確認まで。
- OpenAI は Admin API の aggregate 取得のみ。通常 API key や project/service-account key では Admin API 側で失敗する可能性がある。
- 設定 UI、カスタムアイコン、インストーラー、自動起動は未実装。
- UI 自動操作環境の制約により、実際の右クリックメニュー操作は未検証。

### 次にやること

- 通知領域アイコンの目視、右クリックメニュー、`Exit` を実機 UI で確認する。
- Codex / Claude の実 usage window 取得を追加する。

### 追記: 起動確認

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- `CodexBarWindows.exe` を起動し、PID `13676` で常駐していることを確認した。
- アプリは終了せず、ユーザーが通知領域から操作できる状態のままにした。

## 2026-07-06 追記: UI デザイン調整

### 今回やったこと

- 通常のデバッグ風ステータス画面をやめ、元 CodexBar の `docs/codexbar.png` に寄せた小型ポップオーバー UI に作り直した。
- 淡いラベンダー背景、青い選択タブ、プロバイダーのタブ列、細い状態バー、区切り線、下部アクション列に変更した。
- 右クリックメニューと主要表示文言を日本語化した。
- 文字化け対策として、日本語 UI 文字列は C# ソース内で Unicode エスケープとして保持するようにした。
- 起動直後にポップオーバーを表示し、フォーカスが外れても自動で隠れないようにした。
- トレイアイコンを簡易の使用量メーター風アイコンに変更した。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- `CodexBarWindows.exe` を起動し、PID `21348` で応答中であることを確認した。

### 既知の制限

- 元アプリの SwiftUI と完全同一の描画エンジンではないため、WinForms/GDI+ で再現している。
- プロバイダー実使用量が未実装の部分は、元レイアウトに合わせた表示枠に `未取得` / `未設定` を表示している。
- Cursor / Gemini / Copilot タブは元デザインの密度に寄せるための非アクティブ表示。

## 2026-07-06 追記: 設定と使用量表示の改善

### 今回やったこと

- `設定...` で空フォルダだけが開かれる問題を修正した。
- 設定を開くと、存在しない場合だけ安全な `config.json` ひな形と `README.txt` を作成し、`config.json` を開くようにした。
- Codex のローカル `.jsonl` セッションログをスキャンし、直近 7日 / 30日の token 使用量を表示するようにした。
- Claude のローカル `.jsonl` プロジェクトログをスキャンし、直近 7日 / 30日の token 使用量を表示するようにした。
- secret を含む可能性がある `auth.json`、Cookie、API key、ログ本文は表示しないまま、集計値だけを出す方針にした。

### ビルド結果

- 起動中 exe のロックで一度 build が失敗したため、古い `CodexBarWindows` を終了して再ビルドした。
- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- 修正版を起動し、PID `32772` で応答中であることを確認した。

### 既知の制限

- Codex / Claude のリモート quota 窓は未実装。現状はローカルログ由来の token 使用量。
- `.jsonl` ログが無い環境では `no usage found` と表示される。
- OpenAI は Admin API key が無いと usage/cost を取得できない。

## 2026-07-06 追記: 文字被り修正

### 今回やったこと

- 上部プロバイダータブの文字が互いに被らないよう、タブ幅を再計算し、ラベルを枠内で省略表示するようにした。
- 各セクションの左テキストと右テキストが被らないよう、右側の幅を測って左側の描画領域を制限した。
- 下部アクション列と `コスト` セクションの間隔を広げた。
- ポップオーバー幅を少し広げ、DPI 環境でも文字が重なりにくいようにした。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- 修正版を起動し、PID `33984` で応答中であることを確認した。

## 2026-07-06 追記: 使用量表示・リセット通知・高さ固定

### 今回やったこと

- Codex / Claude のクォータ表示を `残量 %` ではなく、元 Claude 画面と同じ `使用量 %` として表示するように変更した。
- バーの塗りも `UsedPercent` をそのまま使うようにし、使用量が高いほど長くなる表示にした。
- 使用量が高い場合は warning / error 色になるようにした。
- `ResetsAt` があるセッション / 週次ウィンドウについて、リセット時刻を過ぎたら Windows 通知を出すタイマーを追加した。
- Codex と Claude でポップオーバー高さが変わらないよう、通常表示の高さを固定した。
- メーター行は常に `セッション` / `週間` / `モデル` の3行に揃え、足りない行は `使用量は未取得` のプレースホルダーで埋めるようにした。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- 修正版を起動し、PID `4320` で応答中であることを確認した。

## 2026-07-06 追記: 下部ボタンのクリップ修正

### 今回やったこと

- 固定高さポップオーバー内で `更新` ボタンが下に切れる問題を修正した。
- 下部アクション領域の開始位置を固定し、ボタン高さと行間を詰めて全行が収まるようにした。
- `更新` / `使用状況ダッシュボード` / `ステータスページ` / `設定` / `終了` が固定高さ内に入るように調整した。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- 修正版を起動し、PID `13552` で応答中であることを確認した。

## 2026-07-06 追記: ポップオーバー縦長化

### 今回やったこと

- 通常表示の高さを増やし、下部アクションと使用量セクションの窮屈さを解消した。
- Codex / Claude 間の高さは固定したまま、全体を縦長にした。
- `更新` ボタンを元の高さに近づけ、行間も自然な余白に戻した。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- 縦長版を起動し、PID `35720` で応答中であることを確認した。

## 2026-07-06 追記: 崩れたポップオーバー UI の作り直し

### 今回やったこと

- layered window 実験版の描画をやめ、通常の WinForms カスタム描画カードに作り直した。
- 右上の不要なウィンドウ操作アイコン、文字化けしやすい記号アイコンを削除した。
- 上部タブ、ヘッダー、3本の使用量バー、追加使用量、コスト、下部アクションが固定レイアウトで切れずに表示されるようにした。
- OpenAI は API key 未設定でも `未設定` provider としてタブに表示するようにした。
- Codex / Claude / OpenAI のタブ数と高さが provider 状態で揺れないようにした。

### ビルド結果

- `dotnet build .\CodexBarWindows\CodexBarWindows.csproj` 成功。
- 警告 0 / エラー 0。
- 整理版を起動し、PID `34884` で応答中であることを確認した。

## 2026-07-06 追記: アカウント接続・半透明・タブ整理

### 今回やったこと

- **Codex アカウント接続**: `~/.codex/sessions/**.jsonl` 末尾の `token_count` イベントにある
  `rate_limits`（primary=セッション5h窓 / secondary=週間窓、used_percent と resets_at、plan_type）を
  読み取り、mac 版と同じ「セッション◯%残り / ◯後にリセット」「週間」「プラン (Plus等)」を表示するようにした
  （`Services/CodexRateLimitReader.cs`）。ネットワークアクセスなし・ローカルログのみ。
- **Claude アカウント接続**: `~/.claude/.credentials.json` の OAuth トークンで
  `GET https://api.anthropic.com/api/oauth/usage`（`anthropic-beta: oauth-2025-04-20`）を呼び、
  five_hour / seven_day / seven_day_opus・sonnet / extra_usage / subscriptionType を表示
  （`Services/ClaudeOAuthUsageClient.cs`）。トークンは Anthropic 公式 API 以外へ送らず、表示・ログにも出さない。
  実機で Team プラン・セッション/週間の実数値取得を確認。
- **不要タブ削除**: Cursor / Gemini / Copilot のダミータブを廃止。タブは有効なプロバイダーだけを
  config (`providers[].enabled`) から動的生成。OpenAI タブは Admin API key がある場合のみ表示。
  既定 config の openai は enabled:false に変更。
- **半透明**: WS_EX_LAYERED + UpdateLayeredWindow の per-pixel アルファ描画に全面移行し、
  背後に SetWindowCompositionAttribute の ACCENT_ENABLE_ACRYLICBLURBEHIND（ラベンダーティント）、
  角丸は DWMWA_WINDOW_CORNER_PREFERENCE=ROUND（Win11）。アクリル不可環境では自動でほぼ不透明にフォールバック。
  `CODEXBAR_NO_ACRYLIC=1` で無効化、`CODEXBAR_DEBUG=1` で `%TEMP%\codexbar-debug.log` に診断出力。
- **文字被り修正**: 固定 468x840 の Form + 子 Control 構成をやめ、論理座標 (幅384) で組んで
  DeviceDpi/96 でスケールする方式に変更（PerMonitorV2 明示）。高さはコンテンツから動的算出。
  行高も全体的に広げ、タブ・使用率・メッセージ行の下端切れを解消。
- 使用状況ダッシュボード / ステータスページの行を実リンク化（プロバイダー別 URL をブラウザで開く）。

### 検証

- `dotnet build` 警告 0 / エラー 0。
- 実機起動し、PrintWindow / BitBlt(CAPTUREBLT) キャプチャで以下を目視確認:
  - タブが Codex / Claude の2つだけになり、選択タブ・ホバーが機能。
  - Codex: Plus プラン、セッション 0% 残り (58m 後にリセット)、週間 75% 残り、過去30日トークン。
  - Claude: Team プラン、セッション 40% 残り (4h33m 後にリセット)、週間 71% 残り、追加使用量 $0.00/$0.00。
  - 角丸 + アクリルの半透明パネルで文字の重なりなし。
- 注意: Graphics.CopyFromScreen 既定ではレイヤードウィンドウが写らない。検証時は CAPTUREBLT 付き BitBlt を使うこと。
  150% DPI モニターでは DPI 非対応プロセスからのキャプチャが不安定（実表示は問題なし）。

### 既知の制限

- Codex のクォータはローカルログ由来のため、Codex CLI を最後に使った時点のスナップショット
  （ヘッダーの「◯分前に更新」はデータ時刻を表す）。
- Claude の extra_usage 金額フィールドはレスポンス形状の推測を含む（used/limit 系の数値を拾う寛容パース）。
- mac 版にある「概要」タブ、Codex Spark 枠、コストのドル換算は未実装。
- 自動更新タイマーは未実装（手動更新のみ）。

## 2026-07-06 追記: ウィンドウ操作アイコンとコンパクト表示

### 今回やったこと

- ポップオーバー上部に操作アイコン列（高さ30）を追加した。右端から
  「閉じる ✕」「最小化 −」（どちらもトレイへ隠す）「コンパクト切替 ❐」。
  グリフは Segoe MDL2 Assets、閉じるのみホバーで赤ハイライト。
- コンパクト表示を追加した。タブ・タイトル・セッション/週間メーターだけを残し、
  追加使用量・コスト・メッセージ・下部アクション列を省略（高さ 560→330 程度）。
- 高さが変わるとき下端を維持するようにした（トレイ近くに張り付いたまま縮む）。
- 操作アイコン列の空き部分をドラッグするとウィンドウを移動できるようにした
  （WM_NCLBUTTONDOWN + HTCAPTION）。

### 検証

- ビルド警告 0 / エラー 0。実機起動し PrintWindow ダンプで確認:
  - フル表示にアイコン3つが描画され、位置・ホバー判定が機能。
  - コンパクト切替クリックで 384x560 → 384x330 に縮小し、メーターのみ表示。
    アイコンが「元に戻す」形状に切り替わる。
- コンパクト状態はセッション内のみ保持（再起動で全体表示に戻る）。

## 2026-07-06 追記: フォント縮小と全体サイズの圧縮

### 今回やったこと

- 全フォントを一回り縮小（タイトル 15.5→13.5pt、セクション見出し 11→10pt、
  本文 9.6→8.8pt、アクション行 10.2→9.4pt、タブ 8.6→8.2pt など）。
- 行間・バー高さ・区切り余白も比例して圧縮し、タブ列 58→52、
  メーター1区画 74→66、アクション行 26→24 に変更。
- ポップオーバー幅 384→364。フル表示の高さは 560→506 程度に縮小。
- タブ文字の下端切れを修正（ラベル描画枠 +2px）。

### 検証

- ビルド警告 0 / エラー 0。PrintWindow ダンプで文字切れ・重なりが無いことを確認。

## 2026-07-06 追記: 縦長プロポーション化と文字見切れの根本対応

### 今回やったこと

- 幅 364→330 に絞り、メーター区画の縦間隔を +6px 広げて mac 版に近い縦長比率にした
  （フル表示 364x506 → 330x520）。
- 文字の縦見切れを根本修正: Yu Gothic UI は行高が約1.9倍と大きく、固定高さの描画枠では
  下端が切れていた。`DrawTrimmed` が `font.GetHeight(g)+2` を最低高さとして常に確保するよう変更し、
  タブのアイコン・ラベル枠もフォント実行高から算出するようにした。
  以後、フォントサイズを変えても枠の高さ調整は不要。

### 検証

- ビルド警告 0 / エラー 0。PrintWindow ダンプでタブ・使用率・メッセージ・アクション行の
  全テキストが切れていないことを確認。

## 2026-07-06 追記: 自動更新・更新ボタン・プラン表示・設定の修正

### 今回やったこと

- **5分ごとの自動更新**を追加（`_autoRefreshTimer`）。Claude は usage API を再取得、
  Codex はローカルログを再読込。手動更新（ボタン / トレイメニュー / Ctrl+R）も併用可。
- **更新をボタン化**: テキスト行をやめ、幅いっぱいの青い角丸ボタン（高さ30、
  リサイクルグリフ付き、ホバーで明るく）に変更。押しやすく見た目も明確に。
- **Team/Plus カプセルの文字切れ修正**: カプセル高さをフォント実行高から算出し、
  文字を上下中央寄せに変更。
- **「設定...」が何も起きない問題を修正**: config.json を関連付けで開く方式だと
  ダイアログが最前面ポップオーバーの裏に隠れる等で無反応に見えるため、
  `explorer.exe /select` で設定フォルダーを開いて config.json を選択表示する方式に変更。

### 検証

- ビルド警告 0 / エラー 0。PrintWindow ダンプで更新ボタン・カプセル表示を確認。

## 2026-07-08 追記: 「モデル」行が表示されない問題を修正

### 症状

- Claude の使用量表示で「モデル」行が常に `使用量は未取得` のままだった。

### 原因

- Anthropic の OAuth usage API (`/api/oauth/usage`) が、モデル別の週間枠を新形式の
  `limits` 配列（各エントリが `kind:"weekly_scoped"` / `group:"weekly"` / `percent` と
  `scope.model.display_name` を持つ）で返すようになり、従来の平坦な
  `seven_day_sonnet` / `seven_day_opus` キーを置き換えつつある。
- Windows 版は旧キーしか読んでいなかったため、`limits` でモデル枠が来るアカウントでは
  モデル別データを取得できず「モデル」行が空だった（上流 CodexBar の
  `ClaudeScopedWeeklyLimitMapper` に対応する処理が欠落）。

### 今回やったこと

- `ClaudeOAuthUsageClient` に `limits` 配列の解析を追加。`kind=weekly_scoped` かつ
  `group=weekly` のエントリから `scope.model.display_name` と `percent` を取り出し、
  `weekly_scoped:<modelId>` というキーの週間枠として生成する（`Label` にモデル名を保持）。
  `limits` が無い場合のみ従来の `seven_day_sonnet` / `seven_day_opus` にフォールバック。
- `ClaudeUsageWindow` に `Label`（モデル表示名）を追加。
- `ParseWindow` を堅牢化: `utilization` / `used_percent` がどちらも数値で存在しない枠
  （`resets_at` だけの null ペイロード等）は破棄し、明示的な 0% とは区別するようにした。
- `resets_at` 解析を `ParseResetsAt` に共通化。
- `ClaudeUsageProvider` で `weekly_scoped:` キーを `週間 (<モデル名>)` の
  `ModelWeekly` 枠にマッピング。`UiText.WeeklyModelFormat` を追加。
- `utilization` / `percent` は 0–100 のまま（値域変換は不要なことを上流実装で確認）。

### 検証

- `dotnet build` 警告 0 / エラー 0。
- ビルド済みアセンブリの `ParseUsage` をリフレクションで直接呼び、以下を確認:
  - 新 `limits` 形式 → `weekly_scoped:claude-opus-4`(Opus 33.5%) /
    `weekly_scoped:claude-sonnet-4`(Sonnet 12%) のモデル枠が生成される。
  - 旧形式 → `seven_day_opus` へ正しくフォールバック。
  - `resets_at` だけの枠は破棄、明示的 0% は保持。
- 修正版 exe を起動し、PID 6752 で常駐することを確認。

### 既知の制限

- UI のメーターは `セッション` / `週間` / `モデル` の 3 行固定のため、複数モデルの
  週間枠がある場合は先頭の 1 つだけを「モデル」行に表示する（mac 版は全モデルを列挙）。

## 2026-12-19 残量計（Arduino UNO＋丸型LCD）へ残量を送る

### 変更

- `device/firmware/`：UNO 用のプログラム（PlatformIO）。Waveshare 1.28インチ丸型LCD に、5時間枠と週枠の残りを二重の輪で表示する。
  超音波センサー（HC-SR04）に手をかざすと Claude と Codex を切り替える。
- `Services/GaugeLine.cs`：取得結果から、残量計へ送る1行（`U,残り%,リセットまでの分,週の残り%,…`）を作る。
- `Services/DeviceGaugeLink.cs`：Arduino の COM ポートを探し、取得のたびと30秒ごとに1行を送る。未接続なら何もしない。
- `TrayApplicationContext`：取得が終わるたびに `DeviceGaugeLink.Update` を呼ぶ。
- シリアル通信のため NuGet の `System.IO.Ports`（Microsoft 製）を追加した。

### 判断

- リセット時刻を過ぎた Codex のローカルログは、その後の記録が無いものとして残り100%で送る。ほかの端末での利用は反映されない。
- 取得に失敗した枠は 0% ではなく -1（不明）で送り、残量計は「--」と表示する。
- 配線は `device/完成図.html`。センサーは Trig→3、Echo→2。

### 検証

- `dotnet run --project tests/AIUsageTray.Tests.csproj`：19 checks passed（うち `gauge line` 5件を追加）。`-- --live`：21 checks passed。
- UNO へ `U,62,134,81,34,47,58` を送り `OK` が返ること、形の違う行は無視されることをシリアルで確認。
- アプリ起動後に COM8 がアプリに使用されることを確認。画面の表示は本人の目視。

### 既知の制限

- アプリが動いている間は COM ポートをアプリが使う。UNO のプログラムを書き換えるときは、先にアプリを終了する。
- 自動起動は未設定。残量計に本物の値を出すには、アプリを起動しておく。
- 互換品の UNO（USB ID が Arduino 純正と違うもの）は自動で見つからない。環境変数 `AIUSAGETRAY_GAUGE_PORT` に COM ポート名を入れる。

## 2026-12-19 縮小表示を小さな帯にし、Claude だけの表示を選べるようにする

### 変更

- 縮小表示を 520×300 のカードから、1 社 1 行・枠ごとに 1 列の帯に変えた。列は 5時間・週間・モデル別の週間枠（いまは Fable）。各欄に使用率、リセットまでの時間（1 日未満は `2:59`、それ以上は `2日14h`）、細いバーを出す。
- Claude だけの行が既定。窓の右クリックで「Codex も表示」を切り替え、`%LOCALAPPDATA%\AIUsageTray\view.txt` に覚える（`Services/ViewPrefs.cs`）。
- 窓のダブルクリックか右クリック →「詳細表示」で、今までの詳細画面に切り替える。縮小表示ではどこをつかんでも動かせる。動かし始めてから移動に入るので、ダブルクリックも届く。
- 縮小表示からは設定・更新・終了のボタンを外した。右クリックのメニューとトレイのメニューから操作する。

### 判断

- 本人が実寸の見本（`.tmp/compact-options-2.html` の案 A）から選んだ。Codex は最近使っていないので、Claude だけを既定にした。
- モデル別の列は届いた枠の名前で作り、決め打ちしない（最大 3 列）。

### 検証

- 本体の Debug 版 exe が起動中で上書きできないため、`dotnet build tests/AIUsageTray.Tests.csproj --artifacts-path .tmp/artifacts` で別の場所にビルドして実行した。21 checks passed、`--live` で 22 checks passed。
- 実データの描画（`.tmp/compact-claude-live.png`：280×49、`.tmp/overview-live.png`：280×73）を目で確かめた。
- 実際の窓でのダブルクリック・ドラッグ・右クリックは未確認（起動中のアプリを入れ替えてから本人が確かめる）。

## 2026-12-19 縮小表示の文字が切れる不具合を直す

### 原因と変更

- 文字をポイントで作っていた。画面描画の Graphics の DPI はシステムの DPI（メイン画面の 125%）なので、ポイントがその分大きくなり、さらに画面ごとの拡大（ScaleTransform）が重なっていた。テストの絵は 96 DPI で描くため気づかなかった。
- 文字をピクセルで作る `UiFont` に揃えた。詳細画面の文字も、125% の画面では前より小さくなる（本来の大きさに戻る）。
- 本人の「小さすぎる」に合わせ、縮小表示の列と文字をひと回り大きくした（Claude だけで 334×55、Codex も出すと 334×82）。

### 検証

- 描画先の DPI を 96 と 120 で描き比べ、同じ絵になる検査を足した。文字をポイントに戻すとこの検査が落ちることを確かめた。22 checks passed、`--live` で 23 checks passed。
- 実際の窓の見た目は本人が確かめる。

## 2026-12-19 残量計の表示をアプリと同じ「使用」にそろえる

### 変更

- 残量計は「残り」、アプリは「使用」を出していて、同じ枠の数字が逆向きだった。本人の指定で「使用」にそろえた。
- `GaugeLine`：残りではなく使用%を送る。丸め方はアプリの表示（`{0:0}%`）と同じ。リセット時刻を過ぎた Codex の枠は 0% 使用として送る。
- `device/firmware`：輪・中央の数字・週の数字は受け取った値をそのまま出すので、意味を「使用」に読み替えた。色の境目を、残り 50%・20% と同じ位置の、使用 50% 未満＝緑・80% 未満＝橙・80% 以上＝赤に変えた。見本の数字も使用に直した。
- `device/画面案*.html` は検討時の資料なので「残り」のまま残した。

### 検証

- 22 checks passed（gauge line の期待値を使用%に直した）。
- `pio run -t upload` で UNO に書き込み、21464 bytes の照合が通った。アプリを起動し直した。残量計の画面は本人が目で確かめる。


## 2026-12-21 Codex を外し、アプリと残量計を Claude だけにする

### 理由

- 2026 年 12 月から ChatGPT と Codex の使用量が 1 つの枠を共有するようになった（報道による。OpenAI の公式の説明は未確認）。Codex の数字はローカルの Codex CLI の記録から読んでいたため、ChatGPT で使った分が入らず、実態と合わない。
- 本人が「Claude だけにする」案を選び、画面案（`.tmp/案-codexを外す/index.html`）の決めてほしいこと 4 点をすべて勧めどおりにした。

### 変更

- Codex の取得（`CodexUsageProvider`・`CodexRateLimitReader`・`CodexModelReader`）と、縮小表示の「Codex も表示」と、その記憶（`ViewPrefs`）を消した。既存の設定に `codex` があっても無視する。
- 詳細表示を幅 820 の 2 列から、幅 420 の Claude のカード 1 枚にした。上の更新ボタンは記号「↻」だけにした。
- 残量計へ送る 1 行は 6 つの値の形のまま、Codex の 3 つは常に -1 を送る（古い残量計でも崩れない）。
- 残量計のプログラムは CLAUDE の画面だけを出す。画面の切り替えと超音波センサーの読み取りを外した。

### 検証

- テスト 11 件が通る。新しい期待値は、直す前のコードで落ちることを確かめた（残量計の 1 行、右クリックのメニュー）。
- 写しの中で変えた行を 5 か所壊し、5 か所ともテストが落ちることを確かめた（初回は「詳細に Codex のカードを出す」が素通りだったので、検査「details ignore Codex data」を足した）。C# 用の道具は無いので手で壊した。
- 詳細表示の描画（`.tmp/overview-expanded.png`）が画面案と合うことを目で確かめた。違いは下の「設定」「終了」が右寄せのままな点だけ。
- 残量計のプログラムはビルドが通る（Flash 20242 bytes）。

## 2026-12-23 ロボットの使用量を出す

### 理由

- 本人の依頼：「このケアロボットのトークンもUSAGEトレイで管理できないですか？」「ドルのところは概算でいいよ」。画面は案2で進める承認を得た。
- 縮小表示に「ロボット今月」の列を 1 つ、詳細表示にロボットのカードを足す。数字の元は 2 つ。Gemini は機体（CoreS3）が LAN へ送る今月の合計（UDP 47811）、GPT は OpenAI の Admin API の今月の額（1 ドル 150 円、概算）。
- この作業はトレイ側だけ。機体から送る側は別の作業。

### 変更

- `Services/RobotUsagePacket.cs`：電文（JSON、512 バイト以下）の読み取りと検査。外れたら例外なしで false。
- `Services/RobotUsageStore.cs`：機体の id と提供元ごとの今月の合計・今日の起点・往復数を持ち、`%LOCALAPPDATA%\AIUsageTray\robot-usage.json` に保存する。PC の今月より先の月の電文は捨てる。65 件目の鍵は、過ぎた月の分を捨ててから入れ、それでも一杯なら捨てる。ファイルへ書くのは 10 秒に 1 回までで、終了時にもう一度書く。
- `Services/RobotUsageListener.cs`：UDP を専有で開いて受け、store へ入れる。開けなくても例外を出さない。
- `Services/OpenAIAdminClient.cs`：`OpenAIUsageProvider` の取得と読み取りを移した（動きは同じ。「今日」の境目だけ引数の `now` から作る）。
- `Providers/RobotUsageProvider.cs`：機体の数字と OpenAI の額を合わせた「ロボット」の提供元。上限 3,000 円は固定。
- `ProviderSnapshot.cs`：`WindowKind.RobotTotal`・`RobotPart` と `UsageWindow.Value` を足した。
- `PopoverView.cs`：縮小表示の最後に「ロボット今月」の列、詳細表示にロボットのカード。ポインタの下の文を返す `TipAt` を足した。
- `TrayApplicationContext.cs`：提供元の並びに `robot` を足し、受信のたびに通信なしで画面を更新する。続けて届いた電文の描き直しは 1 本にまとめる。更新の途中に届いた機体の数字は、更新の結果で上書きしない。通知領域のアイコンの棒は増やさない。
- `ConfigLocator.cs`・`.gitignore`・`README.md`：既定の設定に `robot`、説明、`.claude/worktrees/` の除外。

### 検証

- `dotnet run --project tests/AIUsageTray.Tests.csproj`：235 checks passed（既存 11 件を含む）。
- レビュー（シンプルさ・正しさ）の指摘を受けて直した所：先の月を受けない、一杯のとき過ぎた月から捨てる、保存は 10 秒に 1 回、描き直しを 1 本にまとめる、更新中に届いた数字を上書きしない。
- 2 周目のレビューの指摘（1 件）：「終了」を通らない終わり方だと、書かずにおいた分が残らない。後始末（`Dispose`）でも `Flush` を呼ぶようにした。
- 変えた行を、写しの中で 1 か所ずつ壊して数えた（C# 用の道具が無いので、置き換えの一覧を作って回した）。
  - 1 回目：182 か所のうち 114 か所でテストが落ち、68 か所が素通りした。
  - 素通りに検査を足した（電文の境目、保存と読み直し、受け口、丸め、取り消し、鍵の優先順、要求の URI、メニューの文、棒の幅など）。
  - 足す途中で、失敗の文に設定した鍵そのものが出る場合が見つかった。文から消すように直した。
  - 最後：211 か所のうち 170 か所で落ち、41 か所が素通り。
  - 素通りの内訳：壊しても動きが変わらないもの 11、受け口の専有の設定 1、通知領域の配線（private）10、画面の文字と 1 画素の位置 19。
  - 通知領域の配線のうち、電文から画面への反映と保存先は、起動して確かめた。画面の文字と位置は、絵を見て確かめた。どちらもテストでは固定していない。
- 作業用のビルドを起動し、`127.0.0.1:47811` へ見本の電文を送った。縮小表示に「ロボット今月 ¥212 /3,000」が出て、2 通目で ¥2,790（赤）に変わった。確かめ用の数字のファイルは消した。
- `dotnet build CodexBarWindows/CodexBarWindows.csproj -c Release`：警告 0・エラー 0（変更前も警告 0）。
- 検査は group ごとに「書く → 落ちるのを見る → 実装する → 通るのを見る」で進めた。縮小表示で Claude の失敗文の幅を直す行を一度わざと戻し、検査 F7 が落ちることを確かめた。
- 描画は `.tmp/compact-robot-test.png`（縮小表示）と `.tmp/overview-robot-test.png`（詳細表示を下まで送った絵）で目視した。
- 実機（CoreS3）からの受信、Windows ファイアウォールの許可、実物の OpenAI の鍵での取得は未確認。
## 2026-12-23 詳細表示をカード 1 枚にし、Gemini の額を Google の請求から読む

### 理由

- 本人の依頼：「機体からは別に処理しなくてよくてAPIのところからAIUSAGEつなげばいい」「詳細行ったときにスクロールしたくない」「枠をクリックしたら切り替えるとかでいいかも」。
- 画面は案2、A1、B1、C1 で進める承認を得た（`mockup/2026-12-23_詳細表示の切り替え_案.html`）。
  - 案2：詳細表示に出すカードは 1 枚。枠の中を押すと次のカードへ替わる。カードの下に点を並べる。
  - A1：縮小表示をダブルクリックした場所で、開くカードが決まる。
  - B1：Gemini の額は、Google Cloud の請求の書き出し（BigQuery）から読む。
  - C1：機体からの受け口（UDP 47811）を外す。
- Gemini（AI Studio）は、API の鍵だけでは今月の額を読めない。機械で読める道は、請求の書き出しだけだった。

### 変更

- 消したもの：`Services/RobotUsagePacket.cs`・`RobotUsageStore.cs`・`RobotUsageListener.cs`。アプリはネットワークの受け口を開かなくなった。保存ファイル `robot-usage.json` も使わない。
- `Services/GcpBillingClient.cs`（新規）：サービスアカウントの鍵で署名し、トークンを受け取り、BigQuery へ 1 本だけ問い合わせる。今月と今日の `cost` の合計と通貨を返す。
- `Providers/RobotUsageProvider.cs`：Gemini は Google の請求、GPT は OpenAI の Admin API。片方が未設定・失敗でも、もう片方を出す。Google への問い合わせは 30 分に 1 回まで（日付か設定が変わったら取り直す）。
- `Services/ConfigLocator.cs`：提供元の設定に `keyFile` と `billingTable` を足した。
- `PopoverView.cs`：詳細表示はカード 1 枚。枠の中を押すと次のカード、カードの下に点。窓の高さは出ているカードに合わせ、スクロールを外した。縮小表示のダブルクリックは、押した場所で開くカードを決める。
- `TrayApplicationContext.cs`：受け口・保存・受信のたびの描き直しを外した。
- `README.md`：Robot の設定（環境変数、Google 側の手順、遅れ、通貨）と、詳細表示の操作を書き直した。

### 検証

- `dotnet run --project tests/AIUsageTray.Tests.csproj`：264 checks passed。
- `dotnet build CodexBarWindows/CodexBarWindows.csproj -c Release`：警告 0・エラー 0。
- レビュー（シンプルさ・正しさ・テスト）を受けて直した所：
  - カードの並びを 1 回の描画で何度も作り直していたのを、`DetailState()` にまとめた。列の左端の式は `ColumnX` の 1 か所にした。
  - 一度取れた Gemini の額は、後の取得が失敗しても、同じ月（UTC）・同じ設定なら残す。文は「Google の取得に失敗: …」、状態は「要確認」。「今日」に入れるのは、その額を取った日（UTC）のうちだけ。
  - 公開鍵だけの鍵のファイルは、署名で失敗する。その文も「鍵のファイルを読めません」に替えた。
- 変えた行を、写しの中で 1 か所ずつ壊して数えた（C# 用の道具が無いので、置き換えの一覧を作って回した）。
  - 1 回目（実装の直後、182 checks）：239 か所のうち 176 か所でテストが落ち、63 か所が素通りした。
  - 素通りに検査を足した。問い合わせの文の全文、POST と本文の種類、引数の型、UTC への換算、失敗の文、表の名前の字の端、点の大きさと位置、カードの四角の端、提供元が減ったとき、など。
  - 最後（264 checks）：255 か所のうち 250 か所で落ち、5 か所が素通り。
  - 素通りの内訳：
    - 未設定のときに覚える時刻（どこでも使わない）：1
    - DPI の換算（テストは 96 dpi で動く。125% の画面で手で確かめた）：1
    - 設定の鍵の名前の大文字・小文字（読むときは区別しない）：2
    - 設定フォルダに置く注意書きの文：1
- 作業用のビルドを仮の設定で起動し、窓へクリックを送って確かめた（100% と 125% の画面）。
  - 縮小表示の「ロボット今月」の列でダブルクリックすると、ロボットのカードが開く。それ以外では Claude のカード。
  - カードの中を押すと次のカードへ替わり、窓の高さが変わる（Claude 670、ロボット 559）。窓は画面の下へはみ出さない。
  - カードの外（点、下の文字、左の余白）を押しても替わらない。
- 受け口を外したので、UDP 47811 は開かない。
- 実物の Google の鍵と請求の書き出しでの取得は未確認。請求の書き出しの設定は、本人の作業待ち。
- 分かっている動き：詳細表示でカードの中を続けて 2 回押すと、1 回目で次のカードへ替わり、2 回目（ダブルクリック）で縮小表示へ戻る。
- 範囲の外で見つけたこと：12/23 16:27 にアプリが終了した記録（イベントログ）では、後始末（`Dispose`）が破棄済みの `CancellationTokenSource` を取り消そうとして、例外で終わっていた。前からある行で、今回は直していない。破棄が先に走る道筋は未確認。

## 2026-12-27 1 ドルの値を月に一度取り直す

### 理由

- ロボットの額は 1 ドル 150 円の固定で円にしていた。実勢は 162 円前後（2026-12-25 の終値 161.98 円）で、ドル建ての分が約 7% 少なく出ていた。本人の依頼は「毎月為替を直すようにして」。

### 変更

- `Services/UsdJpyRate.cs`（新設）：月（UTC）が変わって最初の更新で `api.frankfurter.dev`（欧州中央銀行の参考レート。鍵・アカウントなし）から取り、円の単位に丸めて、設定のフォルダの `usdjpy.json` に覚える。その月のあいだは取り直さない。
  - 取れないときは前の値のまま（一度も取れていなければ 162 円）、1 時間あけて取り直す。50〜500 円の外の値は取れなかった扱いにする。
  - 為替が取れなくても、ロボットのカードの状態は変えない（掛けた値は `× 162 円` の形でカードに出ている）。
- `Providers/RobotUsageProvider.cs`：固定の `UsdJpy = 150m` をやめ、上の値を使う。
- `README.md`：為替の節を直した。
- 画面の作りは変えていない。変わるのは額と、カードの「× 150 円」の数字だけ。

### 検証

- `dotnet run --project tests/AIUsageTray.Tests.csproj`：409 checks passed（着手前は 347）。
- `dotnet build CodexBarWindows/CodexBarWindows.csproj -c Debug`：警告 0・エラー 0。
- 変えた行を、写しの中で 1 か所ずつ壊して数えた（置き換えの一覧を作って回した）。51 か所のうち 50 か所でテストが落ち、1 か所が素通り。素通りは、成功のあとに失敗の時刻を消す行で、消さなくても動きが変わらないため、行そのものを外した。
- API の応答の形は実物で確かめた（2026-12-27、`{"amount":1.0,"base":"USD","date":"2026-12-24","rates":{"JPY":161.95}}`）。
- 未確認：通知領域で動いているアプリでの表示（main へ取り込んで作り直すまで、動いている exe は 150 円のまま）。

## 2026-12-27 残量計に GPT・ROBOT・Fable を足し、超音波センサーで画面を替える

### 理由

- 本人の依頼：「GPT の利用料が見えなくなった」「ロボットも見たい」「Fable の容量も見たい」「超音波センサーで画面を切り替える」。
- GPT は、ChatGPT と Codex の共用になった枠のこと。12/21 に Codex を外したのは、手元の記録では ChatGPT 側で使った分が入らなかったため。今回はサーバーから読む。
- 画面は案1 で承認を得た（`mockup/2026-12-27_丸型LCDにGPTとロボットとFable_案.html`）。

### 変更

- `Services/ChatGptUsageClient.cs`・`Providers/ChatGptUsageProvider.cs`（新規）：Codex のログイン（`auth.json`）で `chatgpt.com/backend-api/wham/usage` を読む。
  - 認証ファイルは読むだけで、書き換えない。ログインが切れたら「不明」を送る。Codex を開けば戻る。
  - 窓の種類は秒数で決める。6 時間以下を 5時間枠、それより長いものを週枠にする。
  - この提供元は PC の画面に出さない。残量計へ渡す一覧にだけ足す。
- `Services/GaugeLine.cs`：1 行を 10 個の値にした（Claude 3 つ、GPT 3 つ、Fable、ロボットの合計・Gemini・OpenAI の円）。最大 51 字。
- `Providers/ProviderSnapshot.cs`・`RobotUsageProvider.cs`：窓に額（円）を持たせた。額が 1 つも取れていないときは、合計も「不明」にする（0 円と出さない）。
- `TrayApplicationContext.cs`：画面の更新は ChatGPT の取得を待たない。残量計へは、取得が済んでから送る。
- `device/firmware/src/main.cpp`：画面を CLAUDE・GPT・ROBOT の 3 つにし、超音波センサーに手をかざすと次へ進むようにした。
  - CLAUDE の 2 行目に、週枠（7d）と Fable（Fb）を並べた。行の位置は 156・180 から 152・172 に上げた（内の輪に重ならないようにするため）。
  - 一度進んだら、手を離すまで次へ進まない。起動した直後も、近くない状態を見るまでは進まない。
  - 置き場所によっては、前の物（キーボードなど）が近い距離で反射し続ける。約 3 秒同じ距離が続いたら「ふだんの距離」として覚え、それより 3cm 以上近いときだけ反応する。
  - 値が 6 個の行（前の版のアプリ）も読む。最後の値の後ろに何か残る行は捨てる。
  - 確認用の命令 `D`（距離）・`N`（次の画面）・`P`（センサーのピン）を入れた。
- `README.md`：提供元と残量計の節を直した。

### 検証

- `dotnet run --project tests/AIUsageTray.Tests.csproj`：347 checks passed（着手前は 264）。
- `dotnet build CodexBarWindows/CodexBarWindows.csproj -c Debug`：警告 0・エラー 0。
- 変えた行を、写しの中で 1 か所ずつ壊して数えた（C# 用の道具が無いので、置き換えの一覧を作って回した）。
  - 1 回目（328 checks）：112 か所のうち 89 か所でテストが落ち、23 か所が素通りした。
  - 素通りに検査を足した。認証ファイルや応答の型の違い、空の `account_id`、小数の割合と額、窓の並び順、文の長さの切り詰め、残量計へ送る関数など。
  - 最後（347 checks）：121 か所のうち 112 か所で落ち、9 か所が素通り。
  - 素通りの内訳：
    - 壊しても動きが変わらないもの：5（使わない時刻、最後の周の `continue`、今の窓の名前では同じ窓が選ばれる条件 2 つ、捨てているタスクの例外）
    - 通知領域の配線（`TrayApplicationContext` を丸ごと作らないと固定できない）：4。実物で確かめる対象
- 実物の Codex のログインで読んだ（`--live`）。残量計へ送る 1 行は `U,40,39,39,0,300,3,60,-1,-1,-1`（Claude、GPT、Fable が入る）。
- ファームは UNO へ書き込み、シリアルで確かめた。容量は 32,256 バイトのうち 23,916（74%）。
  - 10 個の値の行と 6 個の値の行を受け付ける。5 個、末尾にごみ、2 行がつながったもの、11 個、末尾がコンマの行は捨てる。
  - `N` で画面が CLAUDE → GPT → ROBOT → CLAUDE と一巡する。
  - 前にキーボードがあると 7〜8cm が続いた。どけた後は 15cm で、切り替えの距離は 12cm。
- 未確認：LCD の見た目（字の位置は計算で合わせた。目では見ていない）、手をかざしての切り替え、OpenAI の API の額（Admin キーが未設定）。
- 分かっている動き：ポートを開いた直後の最初の 1 行は、返事が無いことがある。アプリは 30 秒ごとに送り直す。
- 範囲の外で見つけたこと：`--live` を付けると「robot view F1」の確認で止まる。今回の変更が原因かは未確認。

## 2026-12-27 PC の画面に GPT を出す

### 理由

- 本人の指摘：「GPT のトークンが PC のトレイに出てない」。同じ日の前の作業で、GPT を残量計にだけ送る作りにしていた。
- 画面は案1 で承認を得た（`mockup/2026-12-27_PCの画面にGPTを出す_案.html`）。名前は「GPT」、リセットの通知は GPT でも出す。

### 変更

- `PopoverView.cs`
  - 縮小表示：Claude の下に GPT の行を足した（5時間・週間）。幅は変わらず、高さは 55 → 82。色は青緑（126, 214, 190）。
  - 値が取れていないあいだ、GPT の行は「—」を出さず、理由の文（確認中、ログイン切れなど）を行いっぱいに出す。
  - 詳細表示：カードの並びを Claude → GPT → ほかの提供元 → ロボットにした。GPT のカードは「モデル別の週間枠」の欄を出さない（高さ 155 + 77 × 段数）。
  - 「使用状況 ↗」は `chatgpt.com/codex/settings/usage` を開く。
  - 縮小表示の GPT の行（y=51 から下）でダブルクリックすると、GPT のカードが開く。
- `TrayApplicationContext.cs`
  - ChatGPT の取得が済んだら、残量計へ送るのと一緒に画面の一覧も新しくする。ほかの提供元の表示は ChatGPT を待たない。待つあいだは前の値（初回は「確認中」）を出す。
  - 通知領域のアイコンの棒は増やさない（ロボットと ChatGPT を除く）。右クリックのメニューとリセットの通知には GPT が入る。
- `ChatGptUsageProvider.cs`：名前を「ChatGPT」から「GPT」にした。
- `README.md`：提供元と画面の節を直した。

### 検証

- `dotnet run --project tests/AIUsageTray.Tests.csproj`：394 checks passed（着手前は 347）。
- 変えた行を、写しの中で 1 か所ずつ壊して数えた（置き換えの一覧を手で作った。変えた行の全部ではなく、条件・境目・色・寸法・並び・文の 27 か所）。
  - 1 回目：27 か所のうち 26 か所でテストが落ち、1 か所が素通りした（取得済みで窓が無い GPT の行）。検査を 1 件足した。
  - 最後：27 か所すべてで落ちる。
  - 壊していない所：`ShowSnapshots` と残量計の送り先の配線（`TrayApplicationContext` を丸ごと作らないと固定できない）。実物で確かめた。
- Release 版を作り直して起動し、実物の窓を撮って見た。縮小表示は 422 × 82（125% の画面で 528 × 103）で、GPT の行に 5時間と週間の値が出る。
- 未確認：実物での詳細表示の GPT のカード（テストの絵では見た）、ログインが切れたときの実物の表示、GPT のリセットの通知。
