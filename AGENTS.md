# ClipInstant での作業

AI エージェントと開発者向けの作業規則。ビルド・試験・起動は [docs/development.md](docs/development.md)、構成は [docs/architecture.md](docs/architecture.md) を参照する。

## 範囲
- 本リポジトリは製品のソース・試験・梱包スクリプトと、公開向けの文書（README、PRIVACY、docs/development.md、docs/architecture.md、本 AGENTS.md）を置く。
- 製品仕様・判断・受入・実装計画は非公開の別リポジトリで管理する。作者の環境では `../clip_image-original` にあり、使えるときは先にその AGENTS.md と docs/README.md を読み、仕様の変更はそちらも同じ作業で更新する。内部の判断・受入・未決事項を本リポジトリへ複製しない。

## 責務
- Domain は編集状態と規則、Application は操作の調整、Presentation は入力と表示、Infrastructure は OS・保存・画像資源を担当する。
- メニュー・リボン・ショートカット・右クリックは共通の操作窓口（コマンド）へ接続する。
- 表示文字列はキーで管理し、日本語・英語の資源の両方を更新する。

## 文書と検証
- 公開向け文書は利用者・開発者向けの事実だけを書き、機能や手順を変えたら同じ変更で直す。
- 変更後はビルドと xUnit の試験を通し、必要に応じて `--auto-exit-ms` で起動・終了を確かめる。
- 内部試験・実機での確認を区別し、確かめていないことを成功として扱わない。
