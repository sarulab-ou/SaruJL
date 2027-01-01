# SaruJL のビルドと検証

Windows x64、.NET 10 SDK、PowerShell 7 を使用します。リポジトリのルートから実行してください。アプリは WPF 製で、実行時の WebView2 や Node.js は不要です。更新処理には Windows PowerShell を使用します。

```powershell
dotnet build SaruJL.slnx -c Release --disable-build-servers -warnaserror
dotnet run --project tests/LogSmoke -c Release --no-build
dotnet run --project tests/WindowSmoke -c Release --no-build
dotnet run --project tests/UpdateSmoke -c Release --no-build
```

- LogSmoke は分割されたエスケープ列、画面消去、行内編集、日本語、不正行などを検証します。
- WindowSmoke は合成ログを使い、記録中の再読み込み、表示モード、検索、折り返し、模擬応答による更新ダイアログを確認します。GUI が短時間開きます。
- UpdateSmoke は模擬 GitHub 応答でバージョン、URL、サイズ、ハッシュ、キャンセルを確認し、一時フォルダー内で置き換え、再起動、失敗時の復旧を検証します。
- 開発時に指定された 38 件のサンプルを追加検証する場合は LogSmoke に `-- <パス>`、WindowSmoke に `-- --sample <パス>` を指定します。実ログはリポジトリや配布物に含めません。

## tmux の検証

同じ親フォルダーにある SaruTerm の `docs/tmux-log-format.md` と `docs/samples/tmux.jsonl` を参照します。サンプルは読み取り専用で、tmux や WSL を起動する必要はありません。

```powershell
$sample = '../SaruTerm/docs/samples/tmux.jsonl'
dotnet run --project tests/LogSmoke -c Release --no-build -- --tmux $sample
dotnet run --project tests/WindowSmoke -c Release --no-build -- --tmux $sample
```

52 件のサンプルから通常端末と 5 ペインの本文を検証します。ペインはファイル内の `(serverId, pane)` で識別します。再接続した build、移動して閉じた experiment、別サーバーで同じ ID を使う deploy を含みます。画面テストでは端末全体・原文との切り替え、検索、コピー対象、F5 も確認します。コピーはクリップボードに書き込む直前に取り消します。

### 画面出力からのペイン推定

引数なしの LogSmoke と WindowSmoke で合成ログを検証します。SSH 接続や tmux サーバーは不要です。LogSmoke は直接記録の優先、代替画面への切り替え、全角文字、入れ子の分割、スクロール、位置の入れ替え、拡大解除、記録中断、誤検出の抑制を確認します。WindowSmoke は推定タブのラベルと本文、通常端末、全体と原文への切り替え、F5 後の選択を確認します。

`TerminalScreen` は `shell.start` と `resize` の列数・行数を使い、通常の `output` をファイル順に処理します。`TmuxFrame` は代替画面の連続した罫線で領域を分けます。既定のステータス行がない場合は同じ分割が連続で現れることを確認します。`TmuxInference` は再描画中の断片をまとめ、最大 2 画面先まで照合します。`PaneHistory` は履歴の末尾と画面の先頭が重なる部分を除いて追記します。識別に使うのは 3 種類以上の異なる非空行です。推定した ID はファイル内の表示用で、tmux の実際の ID とは対応しません。

## 配布物

インストーラーには WSL Ubuntu 24.04 x64 の NSIS を使います。初回のツール準備は固定したパッケージの SHA-256 を確認し、作業ツリーの `.tools` へ展開します。ローカルの deb ファイルを使う場合は `-PackageCache <フォルダー>` を付けます。

```powershell
./scripts/Install-InstallerTools.ps1
./scripts/Build-Installer.ps1
./scripts/Test-Installer.ps1
$version = ([xml](Get-Content -Raw src/SaruJL/SaruJL.csproj)).Project.PropertyGroup.Version
dotnet run --project tests/UpdateSmoke -c Release --no-build -- --restart "artifacts/release/SaruJL-$version-Update-x64.zip"
```

Build-Installer は自己完結型の発行、更新 ZIP 作成、セットアップ作成の順に実行します。Test-Installer は `/NoIntegration` でレジストリ登録やショートカット作成を省き、専用フォルダーでインストール、ファイル照合、再インストール、アンインストール、ユーザーファイルの保護を確認します。UpdateSmoke の `--restart` は指定の配布 ZIP を隔離先に適用し、本物の GUI がログを開き直すことを確認して閉じます。信頼できるローカルビルドだけを指定してください。

アプリアイコンを変更する場合は `scripts/New-AppIcon.ps1` から `src/SaruJL/SaruJL.ico` を再生成します。

## 更新用リリース

`src/SaruJL/SaruJL.csproj` の Version を 3 要素の番号にします。配布するときは `sarulab-ou/SaruJL` の GitHub Releases にタグ `vX.Y.Z` の正式版として `artifacts/release` の以下の 4 点を添付します。ビルド処理は公開を行いません。

- `SaruJL-X.Y.Z-Setup-x64.exe`
- `SaruJL-X.Y.Z-SHA256SUMS.txt`
- `SaruJL-X.Y.Z-Update-x64.zip`
- `SaruJL-X.Y.Z-Update-SHA256SUMS.txt`

アプリは実行中より新しい正式版のみ更新対象にします。ZIP 直下には実行ファイルと `update-manifest.json` を置きます。更新処理は現在のアプリに埋め込まれたスクリプトを使用し、検証した配布ファイルのみ入れ替えます。アンインストーラーとインストール情報は ZIP に含めません。
