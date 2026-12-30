# 拡張機能

`redmine-<名前>` という実行ファイルを用意すると、`redmine <名前>` で呼び出せます。拡張機能は別のプロセスとして動くため、実装する言語は問いません。

```bash
redmine report --month 12   # redmine-report --month 12 を実行する
```

組み込みのコマンドと同じ名前の拡張機能は呼び出されません。名前に使える文字は英数字、`-`、`_` です。

## 検索する場所

次の順に探し、最初に見つかったものを実行します。

1. ユーザーの拡張機能ディレクトリ
   - Windows: `%LOCALAPPDATA%\redmine\extensions`
   - macOS / Linux: `~/.local/share/redmine/extensions`
2. `redmine` の実行ファイルと同じディレクトリ
3. `PATH` のディレクトリ（相対パスは除く）

Windows では `.exe`、`.cmd`、`.bat` を対象とします。macOS と Linux では、拡張子なしまたは `.sh` で、実行権限があるファイルを対象とします。

## 受け渡し

- 引数はそのまま渡します。標準入力、標準出力、標準エラーは `redmine` と共有します。
- 拡張機能の終了コードが、`redmine` の終了コードになります。
- `.cmd` と `.bat` には、改行を含む引数を渡せません。奇数個の `"` を含む引数は、バッチファイルから呼び出すプログラムによって区切りの解釈が変わります。任意の文字列を受け取る拡張機能は `.exe` で用意してください。

次の環境変数を設定します。

| 環境変数 | 内容 |
| --- | --- |
| `REDMINE_URL` | 接続先の URL。末尾の `/` は付かない |
| `REDMINE_API_KEY` | API キー |
| `REDMINE_USER` | ログイン名。不明な場合は空 |
| `REDMINE_PROJECT` | `default_project` の値。未設定の場合は空 |
| `REDMINE_TIME_FORMAT` | `relative`、`absolute`、`utc` のいずれか |
| `REDMINE_OUTPUT_FORMAT` | `table` または `json` |
| `REDMINE_CONFIG_DIR` | 設定ディレクトリ |

API キーを取得できない場合は、警告を出したうえで `REDMINE_URL`、`REDMINE_API_KEY`、`REDMINE_USER`、`REDMINE_PROJECT` を設定せずに実行します。

拡張機能は API キーを受け取ります。信頼できるものだけを配置してください。

## 例

macOS / Linux 用のシェルスクリプトです。`~/.local/share/redmine/extensions/redmine-mine` として保存し、実行権限を付けます。

```sh
#!/bin/sh
set -eu
: "${REDMINE_API_KEY:?Run 'redmine auth login' first}"
printf 'X-Redmine-API-Key: %s\n' "$REDMINE_API_KEY" |
  curl -fsS -H @- "$REDMINE_URL/issues.json?assigned_to_id=me"
```

拡張機能の中から `redmine` を呼び出すこともできます。環境変数が引き継がれるため、同じ接続先を使います。
