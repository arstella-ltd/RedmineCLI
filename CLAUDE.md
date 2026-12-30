# CLAUDE.md

RedmineCLI は Redmine のチケットを操作する `gh` 風の CLI で、Blood 0.0.26 で書かれている。実行ファイル名は `redmine`。
使い方、制約、ビルド手順は [README.md](README.md) にある。

## 言語

- 会話、issue、PR、コミットメッセージ、コード内のコメントは日本語で書く。
- CLI の出力、エラーメッセージ、ヘルプは英語で書く。

## 構成

```text
src/main.blood        入口。サービスの配線とコマンドへの振り分け
src/cli.blood         コマンド表、引数の解析、ヘルプ、llms
src/auth.blood        auth と config
src/issue.blood       issue
src/attachment.blood  添付ファイル
src/lists.blood       user、project、status、priority、version
src/api.blood         HTTP の呼び出し、応答の型、名前から ID への変換
src/config.blood      config.yml、credentials.yml、API キーの探索
src/keyring.blood     OS のキーリング (Keyring サービス)
src/win32.blood       資格情報マネージャーと ACL の FFI
src/extension.blood   redmine-<name> の起動
src/sixel.blood       Sixel への変換
src/core.blood        失敗の型、表、端末向けの文字列処理
src/timefmt.blood     日時の表示
src/redmine_tests.blood  単体テスト
tests/e2e.py          模擬サーバーを使う E2E テスト
```

コマンドやオプションを足すときは `src/cli.blood` の表に加える。ヘルプと `llms` は表から作られる。

## 守ること

- API キーを標準出力、標準エラー、コマンドライン引数、`config.yml` に出さない。標準エラーへは必ず `say_err` で書く。
- 保存したキーは `key_account`（URL とプロファイル名）で探し、確かめた URL 以外へ送らない。
- キーリングの失敗時に平文の保存へ切り替えない。
- URL は `profile.url` に相対パスをつなげて作り、サブパスを落とさない。
- サーバーから来た文字列は `clean` を通して端末へ出す。
- 変更後は `scripts/build.ps1 test`、`scripts/build.ps1`、`uv run --no-project python tests/e2e.py` を実行する。
