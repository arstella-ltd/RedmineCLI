# RedmineCLI 拡張機能の仕様

`redmine <name>` に該当するコマンドがない場合、RedmineCLI は `redmine-<name>` という名前の実行ファイルを探して起動します。GitHub CLI（`gh`）の拡張機能と同じ考え方で、開発言語は問いません。

```bash
redmine forum list      # redmine-forum list を実行
redmine report generate # redmine-report generate を実行
```

## 検索順

1. ユーザーの拡張機能ディレクトリ
   - Windows: `%LOCALAPPDATA%\redmine\extensions\`
   - macOS/Linux: `~/.local/share/redmine/extensions/`
2. `redmine` の実行ファイルと同じディレクトリ
3. 環境変数 `PATH` のディレクトリ（相対パスと空の要素は対象外）

| OS | 対象のファイル名 |
| --- | --- |
| Windows | `redmine-<name>.exe`、`.cmd`、`.bat` の順 |
| macOS/Linux | `redmine-<name>`、`redmine-<name>.sh` の順。実行権限が必要 |

## 引数と終了コード

- `<name>` より後の引数は、シェルを通さず、変更せずに渡します。`--help` も拡張機能が受け取ります。
- 標準入力、標準出力、標準エラー出力はそのまま引き継ぎます。
- 拡張機能の終了コードが `redmine` の終了コードになります。

## 環境変数

| 環境変数 | 内容 | 設定される条件 |
| --- | --- | --- |
| `REDMINE_URL` | Redmine サーバーの URL（サブパスを含む） | 接続先が決まっている場合 |
| `REDMINE_API_KEY` | API キー | 認証済みの場合 |
| `REDMINE_USER` | ユーザー名 | 使用中のプロファイルに記録がある場合 |
| `REDMINE_PROJECT` | 既定のプロジェクト | `default_project` を設定している場合 |
| `REDMINE_CONFIG_DIR` | 設定ディレクトリ | 常に |
| `REDMINE_TIME_FORMAT` | `relative`、`absolute`、`utc` | 常に |
| `REDMINE_OUTPUT_FORMAT` | `table`、`json` | 常に |

API を使わない拡張機能は、ログイン前でも起動できます。

## 例

[examples/redmine-example.rs](../examples/redmine-example.rs) は、受け取った引数と環境変数を表示します。

```bash
cargo build --example redmine-example
PATH="$PWD/target/debug/examples:$PATH" cargo run -- example hello
```

## セキュリティ

拡張機能は API キーを受け取ります。信頼できる配布元のものだけを配置してください。
