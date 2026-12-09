# 開発

## 前提

- Windows 11（製品の動作環境。ビルド・試験は Windows 10 でも行える）
- .NET SDK 10.0.401 以上（`global.json` で 10.0 系に固定）
- Visual Studio 2022 は net10 を公式に対応しないため、CLI か VS Code を使う

## ビルド・試験・起動

```powershell
dotnet build ClipInstant.sln                 # ビルド
dotnet test ClipInstant.sln                  # 試験（xUnit）
dotnet run --project src/ClipInstant         # 起動
```

ビルド後は `src/ClipInstant/bin/Debug/net10.0-windows/ClipInstant.exe` を直接起動してもよい。起動中のアプリが実行ファイルをロックしている場合は、終了してからビルドする。

| 起動引数 | 用途 |
| --- | --- |
| `--data-dir <path>` | 設定・ログの保存先を変える（確認用）。既定は `%LOCALAPPDATA%\ClipInstant` |
| `--auto-exit-ms <ms>` | 指定時間後に自動で終了する。異常終了時のダイアログも出さない |
| `--simulate-crash` | 表示直後に例外を起こし、異常終了の経路を確かめる |

## 保存先

- 設定: `%LOCALAPPDATA%\ClipInstant\settings.json`（言語・テーマ・ログレベル・注釈の書式など）
- ログ: `%LOCALAPPDATA%\ClipInstant\logs\clipinstant-YYYYMMDD.jsonl`（JSON Lines、日付ごとに1ファイル）
- 一時フォルダ: `%TEMP%\ClipInstant\drag`（他のアプリへのドラッグ。終了時と次の起動時に消す）、`%TEMP%\ClipInstant\session`（一覧の保持。設定でオンのときだけ。`--data-dir` を指定したときはその下）

設定画面（歯車・ファイル＞設定・Ctrl+,）の「診断」からフォルダを開ける。ログには画像の画素・クリップボードの内容・注釈の本文・ファイルパスを出さない。

## アプリのアイコン

`src/ClipInstant/Resources/AppIcon/Source.svg`が形と配色の編集元。9色を重ならない放射状のパーツでC形に並べ、右側に60度の開口を設ける。Windows上のPowerShellで`./scripts/New-IconSource.ps1`を実行すると透過PNGの`Source.png`を生成し、`./scripts/New-IconAssets.ps1`で16〜256pxの複数サイズを含むICOと、MSIX用のPNG素材を再作成する。

ICOは実行ファイルとメイン画面に組み込む。`Square44x44Logo.png`、`Square150x150Logo.png`、`StoreLogo.png`、14サイズの`targetsize`別PNG（通常・unplated・lightunplated）を生成する。MSIX作成時はMakePriで画像の選択情報をresources.priへ登録し、明暗のタスクバー用透過画像を選択できるようにする。44/150/50pxのロゴには100/125/150/200/400%素材も生成する。梱包時は画像一覧を使ってAssetsからの相対パスを維持し、マニフェストの参照先・明暗各14候補・各ロゴ5倍率のPRI登録を検査する。

## 配布用ZIP

`./scripts/New-Zip.ps1`を実行すると、Releaseの`win-x64`自己完結・単一ファイルで発行し、`artifacts/zip/<版>/ClipInstant-<版>-win-x64.zip`（`ClipInstant.exe`と`LICENSE.txt`）と`SHA256SUMS.txt`を生成する。版は`src/ClipInstant/ClipInstant.csproj`の`Version`を使う。署名はしない。

## Microsoft Store用MSIX

`./scripts/New-Msix.ps1 -Store -Version 1.0.0.0`で、Partner Centerで予約した識別名（`Getperf.ClipInstant`、発行者`CN=23AC604C-6803-421F-8152-B36628D2ED05`、表示名`Getperf`）の署名なしMSIXを`artifacts/msix-store/<版>/`に生成する。署名はStoreが行う。版の末尾（リビジョン）は0にする。提出前にWindows App Certification Kitで検査する。第三者が独自に配布する場合は、自分の発行元・識別名に置き換える。

## 検証用MSIX（Windows 11 x64）

Windows SDKのMakeAppx・MakePri・SignToolと.NET SDKがあるWindowsで、`./scripts/New-Msix.ps1`を実行する。Releaseの`win-x64`自己完結発行を梱包し、`artifacts/msix/<版>/`と配布用ZIPを生成する。版は`-Version 0.2.15.0`のように指定する（省略時は`0.2.1.0`）。同じ識別名で更新するときは、前回より大きい版にする。成果物はGit管理しない。

初回は`CN=ClipInstant Development`の検証用コード署名証明書をCurrentUser/Myへ作り、以後は同じ有効な証明書を再利用する。秘密鍵は非エクスポート設定で作成PCに保持し、配布物には公開CERだけを含める。証明書を失うと同じ署名で更新できないため、作成環境を維持する。既存証明書の明示指定は`-CertificateThumbprint`を使う。タイムスタンプを付けない検証用署名のため、証明書期限前に再発行する。

開発者・検証者向けの`INSTALL-ja.txt`（配布物に同梱）に従い、検証先で管理者がCERをLocalMachine/TrustedPeopleへ登録した後、通常ユーザーでMSIXをインストールする。.NETは同梱する。作成スクリプトは信頼登録やインストールを自動実行しない。

`scripts/Test-Msix.ps1 -PackagePath <msix> -CertificatePath <cer>`でCMS署名・配布証明書の一致・格納ファイルのブロックハッシュを確認できる。MakeAppxのマニフェスト検証と合わせた作成時の検査であり、Windowsの証明書信頼判定・実インストール・更新試験を代替しない。MSIX版の設定とログの保存場所は、アプリの設定「診断」から確認する。
