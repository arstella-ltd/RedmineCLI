# CLAUDE.md

このファイルは、このリポジトリで作業する Claude Code (claude.ai/code) への指針です。

## プロジェクト概要

RedmineCLI は、Redmine のチケットを操作する Go 製のコマンドラインツールです。`gh` に近い操作性を目指しています。
実行ファイル名は `redmine`、モジュール名は `github.com/arstella-ltd/RedmineCLI` です。

## 言語

- 会話、issue、pull request、コード内のコメント、コミットメッセージは日本語で書く。
- ヘルプ、エラー、警告など、プログラムが出力する文は英語で書く。

## コマンド

```bash
go build ./...
go test ./...
go vet ./...
gofmt -l .

# リリース相当のビルド
CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bin/redmine ./cmd/redmine
```

依存パッケージを変更したら `sh scripts/third-party-notices.sh` を実行する。

## 構成

| パッケージ | 役割 |
| --- | --- |
| `cmd/redmine` | エントリーポイント |
| `internal/cli` | コマンドの定義、引数の検証、名前から ID への解決、出力 |
| `internal/redmine` | REST API のクライアントとデータ型 |
| `internal/auth` | API キーの保存先と解決順序 |
| `internal/config` | `config.yml` と `credentials.yml` の読み書き、URL の正規化 |
| `internal/extension` | 拡張機能の検索と実行 |
| `internal/output` | 表、時刻、JSON の出力 |
| `internal/sixel` | 画像の Sixel 出力 |

## 守る制約

- `CGO_ENABLED=0` でビルドできる状態を保つ。
- API キーを `config.yml`、標準出力、標準エラー、エラーメッセージに出さない。`/users/current.json` の応答には API キーが含まれるため、応答本文をログに出さない。
- キーリングが使えないときに、平文のファイルへ自動で切り替えない。
- 接続先のサブパス（例: `https://example.com/redmine`）を保つ。
- チケットの更新では、指定された項目だけを送る。`IssueInput` の `nil` は「変更しない」、0 や空文字列は「その値にする」を表す。
- 結果は標準出力、案内とエラーは標準エラーに出す。JSON を端末の幅で折り返さない。
- サーバーから受け取った文字列を表示するときは `output.Line` か `output.Text` で制御文字を除く。

## テスト

- 利用者から見える動作を確かめる。コマンドは `internal/cli/cli_test.go` の模擬 Redmine (`httptest.NewServer`) に対して実行する。
- 実際のキーリングと設定ディレクトリを使わない。手動で確認するときは `REDMINE_CONFIG_DIR` に一時ディレクトリを指定する。
- 不具合の修正では、先に失敗するテストを書く。

## ドキュメント

- `README.md`: 利用方法と .NET 版からの移行
- `docs/EXTENSION.md`: 拡張機能の仕様
- `docs/RELEASE.md`: リリース手順
- `docs/` のそれ以外の文書は .NET 版の設計と計画を記録したもので、現在の実装とは一致しない。
