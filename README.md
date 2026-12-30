# RedmineCLI

Redmineチケットをコマンドラインから管理するための、GitHub CLI (`gh`) ライクなツールです。

## 特徴

- **単一の実行ファイル**: ランタイムや追加のライブラリは不要です
- **シンプルな操作**: `gh` コマンドに近いコマンド体系です
- **クロスプラットフォーム**: Windows、macOS、Linux に対応します
- **安全な認証**: API キーは OS のキーリングに保存します
- **自動化に対応**: 主要なコマンドは `--json` で出力できます
- **画像表示**: Sixel 対応の端末で添付画像を表示できます

## インストール

### Homebrew (macOS/Linux)

```bash
brew tap arstella-ltd/homebrew-tap
brew install redmine
```

### Scoop (Windows)

```bash
# Scoopバケットを追加
scoop bucket add arstella https://github.com/arstella-ltd/scoop-bucket

# RedmineCLIをインストール
scoop install redmine
```

### mise

[mise](https://mise.jdx.dev/)はasdfプラグインと互換性のある高速なランタイムバージョン管理ツールです。

```bash
# プラグインを追加してインストール
mise plugin add redmine https://github.com/arstella-ltd/asdf-redmine.git
mise install redmine@latest
mise use -g redmine@latest

# または.mise.tomlに記載
[tools]
redmine = "latest"
```

### バイナリから

各プラットフォーム向けのバイナリをダウンロードして、パスの通った場所に配置してください。

```bash
# Linux/macOS
chmod +x redmine
sudo mv redmine /usr/local/bin/

# Windows
# redmine.exe をパスの通ったフォルダに配置
```

### ソースからビルド

Go 1.27.5 以降が必要です。

```bash
git clone https://github.com/arstella-ltd/RedmineCLI.git
cd RedmineCLI
CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bin/redmine ./cmd/redmine
```

## 使い方

### 認証

```bash
# URL と API キーを対話的に入力する（API キーは画面に表示されない）
redmine auth login

# API キーを標準入力から渡す
redmine auth login --url https://redmine.example.com --with-token < token.txt

# 複数のサーバーを使い分ける
redmine auth login --profile work --url https://work.example.com/redmine
redmine config set current_profile work

# 接続先、API キーの取得元、接続結果を確認する
redmine auth status

# 保存した API キーを削除する
redmine auth logout
```

API キーは次の順に探します。

1. 環境変数 `REDMINE_API_KEY`
2. プロファイルの保存先（既定は OS のキーリング）

キーリングが使えない場合はエラーになります。平文のファイルへ自動で切り替えることはありません。平文での保存を選ぶ場合は `auth login --insecure-storage` を使います。

環境変数だけで使う場合は、`REDMINE_API_KEY` と一緒に `REDMINE_URL` を指定します。`REDMINE_URL` は `REDMINE_API_KEY` がないときは無視されます。

### チケット

```bash
# 一覧（既定は未完了のチケット 30 件）
redmine issue list
redmine issue list -a @me -p my-project
redmine issue list --status all --priority "高" --sort updated_on:desc
redmine issue list --project my-project --version "v1.0"
redmine issue list --search "会議" --json
redmine issue list -a @me --web

# 詳細（既定は最新のコメントだけを表示）
redmine issue view 12345
redmine issue view 12345 --comments
redmine issue view 12345 --image

# 作成
redmine issue create -p my-project --subject "ログインの修正" --description "再現手順"
redmine issue create -p my-project --subject "調査" --tracker Bug -a @me -D description.md

# 更新（指定した項目だけを変更する）
redmine issue edit 12345 --status Resolved --done-ratio 100 --notes "修正しました"
redmine issue edit 12345 --assignee john.doe
redmine issue edit 12345 --assignee=          # 担当者を外す
echo "新しい説明" | redmine issue edit 12345 -D -

# コメントとクローズ
redmine issue comment 12345 -m "確認しました"
redmine issue close 12345 12346 -m "リリース済み"
```

プロジェクト、ユーザー、ステータス、優先度、トラッカー、バージョンは、名前でも ID でも指定できます。ユーザーを名前で指定するには、Redmine でユーザー一覧を参照できる権限が必要です。

### 添付ファイル

```bash
redmine issue attachment list 12345
redmine issue attachment download 12345 -o ./files   # すべて保存する
redmine attachment view 678
redmine attachment download 678 --force              # 同名のファイルを上書きする
```

`issue view --image` と `attachment view --image` は、Sixel に対応した端末（Windows Terminal 1.22 以降、iTerm2、WezTerm、mlterm など）で画像を表示します。

### マスター情報

```bash
redmine user list
redmine project list
redmine status list
redmine priority list
redmine version list --project my-project
```

### 設定

```bash
redmine config list
redmine config get time_format
redmine config set default_project my-project
```

| キー | 内容 | 既定値 |
| --- | --- | --- |
| `current_profile` | 使用するプロファイル | `default` |
| `default_project` | `issue create` と `version list` で使うプロジェクト | なし |
| `time_format` | 日時の表示（`relative`、`absolute`、`utc`） | `relative` |
| `output_format` | 一覧と詳細の出力形式（`table`、`json`） | `table` |
| `page_size` | 一覧の件数（1 から 100） | `30` |

設定ディレクトリは次のとおりです。環境変数 `REDMINE_CONFIG_DIR` で変更できます。

- Windows: `%APPDATA%\redmine`
- macOS / Linux: `~/.config/redmine`

`config.yml` に API キーは含まれません。`--insecure-storage` を選んだプロファイルの API キーだけを、接続先の URL と組にして（`<URL>|<プロファイル名>` を見出しにして）`credentials.yml` に保存し、本人だけが読める権限を設定します。

### その他

```bash
redmine --help
redmine --version
redmine --license
redmine --verbose issue list   # HTTP 要求の概要を標準エラーに出す（API キーは出さない）
redmine llms                   # AI エージェント向けのコマンド一覧
```

`redmine-<名前>` という実行ファイルを用意すると、`redmine <名前>` で呼び出せます。詳しくは [docs/EXTENSION.md](docs/EXTENSION.md) を参照してください。

## .NET 版からの移行

- .NET 版の `config.yml` は読み込めません。移動または削除してから、`redmine auth login` を実行してください。元のファイルを自動で書き換えることはありません。
- `redmine mcp`、`redmine-board`、パスワードの保存（`--save-password`）は廃止しました。
- `auth login --api-key` は廃止しました。`--with-token` を使ってください。
- `issue edit --remove-assignee` は `--assignee=` に変わりました。
- `issue comment` はコメントの追加だけを行います。ほかの項目と同時に更新する場合は、`issue edit --notes` を使ってください。
- `issue edit` の対話式の項目選択と、`issue create`、`issue edit` の `--web` は廃止しました。
- `issue attachment download` は、選択画面を出さずにすべての添付ファイルを保存します。
- 設定の `time.timezone` と `editor` は廃止しました。

## 開発

```bash
go test ./...
go vet ./...
gofmt -l .
```

依存パッケージを変更したら、`sh scripts/third-party-notices.sh` で `THIRD-PARTY-NOTICES.txt` を更新します。

## ライセンス

[MIT License](LICENSE)
