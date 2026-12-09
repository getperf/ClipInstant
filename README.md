# ClipInstant

[English](README.en.md)

スクリーンショットを貼り付けて、切り抜きや書き込みをして、すぐにコピーし直すための Windows 用の小さな画像エディタです。

<img src="docs/images/main.png" alt="ClipInstant の起動画面" width="50%">

## 特徴

- **貼り付けて、直して、コピーするだけ**: 起動して Ctrl+V、編集して Ctrl+C。AI への質問や資料に画像を添える前のひと手間に絞っています。
- **複数の画像をまとめて扱える**: 貼り付けた画像を一覧に並べ、選んでそのままコピーできます。
- **撮影は OS に任せる**: 撮影機能は持たず、Win+Shift+S などでコピーした画像を受け取ります。
- **画像を外へ送らない**: ネットワークを使いません。

## 主な機能

- 貼り付け・コピー（選択範囲または画像全体）。Explorer でコピーした画像ファイルも元の形式のまま貼り付けられる
- 切り抜き・モザイク
- 文字・矢印・四角い枠の書き込み
- リサイズ・左右90°の回転・ズーム
- 元に戻す・やり直し
- 一覧とタブで複数の画像を切り替え
- 一覧で複数の画像を選んで、まとめて閉じる・1枚ずつ順にコピーする・他のアプリへファイルとしてドラッグする
- 画像ファイル（PNG・JPEG・GIF・BMP）を開く・保存する
- 終了時の一覧を次回の起動に戻す（設定でオンにしたとき）
- 日本語・英語、明るい配色・暗い配色

## 入手

- **Microsoft Store**: [ClipInstant](https://apps.microsoft.com/detail/9N0BWLCX789C)（自動で更新されます）
- **ZIP**: [Releases](../../releases) から `ClipInstant-<版>-win-x64.zip` を取得し、展開した `ClipInstant.exe` を起動します。初回に SmartScreen の確認が出たときは「詳細情報」から実行します。

## 動作環境

Windows 11（x64）

## ライセンス

[MIT License](LICENSE)。[プライバシーポリシー](PRIVACY.md)

## 開発

- [環境構築・起動・テスト](docs/development.md)
- [構成](docs/architecture.md)
