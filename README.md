# RedmineCLI（Blood 版）

Redmine のチケットをコマンドラインから操作する、GitHub CLI（`gh`）風のツールです。実行ファイル名は `redmine` です。
C# 版を [Blood](https://github.com/anomalyco/blood) 0.0.26 で書き直しました。

> **警告: 評価用です。本番環境では使わないでください。**
>
> - Blood はプレアルファ版で、言語と標準ライブラリは予告なく変わります。
> - HTTPS に使う `pkg/tls` と暗号の実装は純 Blood 製で、**第三者の監査を受けていません**。開発元も本番環境で使わないよう求めています。
>   API キーと通信内容の安全性は保証できません。
> - TLS は 1.3 だけに対応します。TLS 1.2 までのサーバーには接続できません。

## 使い方

### 認証

```bash
redmine auth login --url https://redmine.example.com          # API キーを画面に出さずに尋ねる
printf '%s' "$KEY" | redmine auth login --url https://example.com/redmine --with-token
redmine auth status
redmine auth logout
```

API キーは、サーバーへの接続（`GET /users/current.json`）に成功したときだけ保存します。
コマンドライン引数で渡す方法は、プロセス一覧やシェルの履歴に残るため用意していません。

API キーは次の順で探します。見つからなければ終了コード 1 で終わり、別の保存先へは切り替えません。

```text
REDMINE_API_KEY（環境変数。保存はしない）
   └─ 無ければ、プロファイルの auth_storage に従う
        ├─ keyring（既定）… OS のキーリング
        └─ file ………………… credentials.yml（平文。--insecure-storage を付けてログインしたときだけ）
```

`REDMINE_API_KEY` と一緒に `REDMINE_URL` を指定すると、プロファイルの代わりにその URL へ接続します。
`REDMINE_URL` だけを指定しても無視します。保存済みの API キーを別のサーバーへ送らないためです。

保存した API キーは、確かめたサーバーの URL に結び付けます。`config.yml` の URL だけを書き換えると、キーは使われず `auth login` を求めます。

| OS | キーリング | 呼び方 | 確認状況 |
| --- | --- | --- | --- |
| Windows | 資格情報マネージャー | `advapi32` の FFI | E2E テスト済み |
| macOS | キーチェーン | `security -i` の標準入力 | 未検証 |
| Linux | Secret Service | `secret-tool` の標準入力 | 未検証（`libsecret-tools` が必要） |

キーリングが使えないときは、`--insecure-storage` か `REDMINE_API_KEY` を案内して失敗します。平文へ自動で切り替えることはありません。

### チケット

```bash
redmine issue list                                  # 未完了のチケット
redmine issue list -a @me -s open --sort priority:desc
redmine issue list --search "ログイン" --project web --json
redmine issue view 123 --comments
redmine issue view 123 --image                      # 添付画像を Sixel で表示
redmine issue create --project web --subject "件名" --assignee @me
redmine issue edit 123 --status "In Progress" --done-ratio 50 --notes "着手"
redmine issue edit 123 --assignee ""                # 担当者を外す
redmine issue comment 123 -m "コメント"
redmine issue close 123 124 -m "完了"
redmine issue attachment list 123
redmine issue attachment download 123 -o ./files
redmine attachment view 45
redmine attachment download 45
```

`issue edit` は指定した項目だけを送ります。`--assignee`、`--version`、`--description` は、指定なし（変更しない）、`""`（消す）、値あり（設定する）の 3 通りを区別します。

### 一覧と設定

```bash
redmine user list
redmine project list
redmine status list
redmine priority list
redmine version list --project web
redmine config set time_format absolute             # relative、absolute、utc
redmine config list
redmine llms                                        # LLM 向けのコマンド一覧
```

一覧と表示のコマンドには `--json` があります。サーバーの応答の項目を落とさず、途中で折り返さずに出します。
`--verbose` は要求の URL と応答の状態を標準エラーへ書きます。API キーは書きません。サーバーがエラーや転送先の URL にキーを含めて返しても、`[REDACTED]` に置き換えます。

### 設定ファイル

| ファイル | 内容 |
| --- | --- |
| `config.yml` | 秘密でない設定。`current_profile`、`time_format`、`output_format`、`page_size`、`profiles.<名前>.{url, auth_storage, user_name, default_project}` |
| `credentials.yml` | `--insecure-storage` で保存した平文の API キー。見出しは `<URL>\|<プロファイル名>`。Unix では `0600`、Windows では本人だけの ACL |

場所は Windows が `%APPDATA%\redmine`、macOS と Linux が `~/.config/redmine` です。環境変数 `REDMINE_CONFIG_DIR` で変えられます。
`config.yml` を書き直すとき、上の表にない鍵とコメントは残りません。C# 版の設定ファイルは引き継がないので、`auth login` をやり直してください。

### 拡張

知らないコマンド `redmine <名前>` は、`redmine-<名前>` という実行ファイルとして起動します。探す順は次のとおりです。

1. `%LOCALAPPDATA%\redmine\extensions`（macOS と Linux は `~/.local/share/redmine/extensions`）
2. `redmine` のあるフォルダー
3. `PATH`

引数は 1 語ずつそのまま渡し、標準入出力と終了コードも引き継ぎます。渡す環境変数は `REDMINE_URL`、`REDMINE_API_KEY`、`REDMINE_USER`、`REDMINE_PROJECT`、`REDMINE_TIME_FORMAT`、`REDMINE_OUTPUT_FORMAT`、`REDMINE_CONFIG_DIR` です。

## 制約

Blood 0.0.26 による制約:

- **TLS:** 1.3 だけに対応し、実装は未監査です。
- **ネットワーク:** 接続は IPv4 だけです。`HTTP_PROXY` などのプロキシ設定は無視します。
- **Windows の拡張:** `.exe` と `.com` だけを起動します。`.cmd` と `.bat` は、引数を安全に渡せないため理由を示して拒みます。
- **ダウンロード:** 応答の全体をメモリーに載せます。上限は 1 ファイル 1 GiB です。
- **終了コード:** 子プロセスの終了コードを 8 ビットでしか受け取れません。256 以上を返す拡張では値が変わります。

設計上の判断:

- JSON API と `auth login` はリダイレクトに従わず、転送先の URL を示して失敗します。転送された更新が、反映されないまま成功に見えるのを防ぐためです。
- 添付ファイルは、応答の `content_url` ではなく設定済みの URL から読みます。ダウンロードだけはリダイレクトに 5 回まで従います。API キーは設定済みの URL と同じオリジン（スキーム、ホスト、ポート）にだけ送り、HTTPS から HTTP への転送と、API キーを含む URL への転送は拒みます。
- `issue close` は更新後にチケットを読み直します。ワークフローが許さずステータスが変わっていなければ、失敗として終了コード 1 を返します。終了済みのチケットは変更せず、`--json` の `closed` に含めます。
- `--search` は検索 API で見つけた番号を読み直し、残りの条件で絞り込みます。`--limit` は検索結果に掛かるため、表示が `--limit` より少なくなることがあります。
- 名前での利用者の指定には、Redmine の管理者権限が要ります。権限が無いときは ID か `@me` を使います。

C# 版にあり、この版に無いもの: Board 拡張、`redmine mcp`、パスワードの保存、`issue create` と `issue edit` の対話入力、エディターの起動、`--description-file`、`--add-assignee`、`--remove-assignee`、`time.timezone`。

## ビルド

Windows では次のものが要ります。

- Blood 0.0.26 と LLVM 21.1.8。`BLOOD_HOME` の下に `dist\bin\blood.exe` と `llvm\bin\clang.exe` を置く
- Visual Studio 2022 の C++ ツールと Windows SDK
- PowerShell 7

```powershell
$env:BLOOD_HOME = 'C:\path\to\blood'
.\scripts\build.ps1            # redmine.exe を作る
.\scripts\build.ps1 test       # 単体テスト
uv run --no-project python tests/e2e.py   # 模擬サーバーを使う E2E テスト
```

`build.ps1` が実行するのは次のコマンドです。

```text
blood pkg fetch
blood build redmine.main --opt z --lto full -o redmine.exe
```

初回の `blood pkg fetch` は、`package.lock` で固定した `http`、`image`、`yaml` などを GitHub から取得します。
Blood はキャッシュを作業ツリーの中に置けないため、既定では一時フォルダーの `redminecli-blood-cache` を使います（`BLOOD_CACHE_DIR` で変更可）。

## ライセンス

MIT License。[LICENSE](LICENSE) と [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) を参照してください。
