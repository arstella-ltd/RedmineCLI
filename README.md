# RedmineCLI

Redmineチケットをコマンドラインから管理するための、GitHub CLI (`gh`) ライクなツールです。

## 特徴

- `gh` コマンドと同様のコマンド体系
- Windows、macOS、Linux に対応した単一の実行ファイル（追加のランタイムは不要）
- API キーは OS のキーリング（Windows の資格情報マネージャー、macOS のキーチェーン、Linux の Secret Service）に保存
- 一覧と詳細の JSON 出力
- Sixel 対応ターミナルでの画像表示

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

[Rust](https://www.rust-lang.org/ja/tools/install) 1.89 以降と C コンパイラーが必要です。

```bash
git clone https://github.com/arstella-ltd/RedmineCLI.git
cd RedmineCLI
cargo build --release
# target/release/redmine（Windows では redmine.exe）ができます
```

## 使い方

### 認証

```bash
# Redmine サーバーに接続（URL と API キーを入力）
redmine auth login

# サブパスにある Redmine に、名前を付けたプロファイルで接続
redmine auth login --url https://example.com/redmine --profile work

# API キーを標準入力から渡す
redmine auth login --url https://redmine.example.com --with-token < api-key.txt

# 接続状態を確認
redmine auth status

# 保存した API キーを削除
redmine auth logout
redmine auth logout --profile work
```

API キーは OS のキーリングに保存します。キーリングを使えない場合はエラーで終了し、平文では保存しません。
平文での保存を選ぶ場合は `--insecure-storage` を付けます。このときだけ、所有者のみが読める `credentials.yml` に保存します。

CI などでは、次の環境変数で保存済みの設定より優先して接続できます。

```bash
export REDMINE_URL=https://redmine.example.com
export REDMINE_API_KEY=...
redmine issue list
```

`REDMINE_URL` は `REDMINE_API_KEY` と一緒に指定した場合だけ有効です。保存済みの API キーを別のサーバーへ送らないためです。

### チケット管理

```bash
# 未完了のチケット一覧を表示
redmine issue list

# 自分に割り当てられたもの
redmine issue list --assignee @me

# 特定のステータスでフィルタ
redmine issue list --status=open

# プロジェクトでフィルタ（プロジェクト名、識別子、IDが使用可能）
redmine issue list --project "管理"
redmine issue list -p my-project

# 優先度でフィルタ（優先度名またはIDが使用可能）
redmine issue list --priority "高"
redmine issue list --priority 5

# キーワードでチケットを検索
redmine issue list --search "会議"
redmine issue list -q "バグ修正"

# 複合検索（検索と他のフィルターの組み合わせ）
redmine issue list --search "会議" --status open --assignee @me --project "開発"

# 複数のフィルターを組み合わせ
redmine issue list --status open --priority "高" --assignee @me

# チケットの詳細を表示
redmine issue view 12345

# チケットの詳細を表示（全てのコメントを表示）
redmine issue view 12345 --comments
# または
redmine issue view 12345 -c

# 添付画像を表示（Sixel 対応ターミナル）
redmine issue view 12345 --image

# 新しいチケットを作成（足りない項目は対話で入力）
redmine issue create
redmine issue create --project my-project --subject "件名" --assignee @me

# チケットを更新
redmine issue edit 12345 --status=closed

# チケットの件名を更新（--title も使えます）
redmine issue edit 12345 --subject "新しい件名"

# チケットの説明を更新
redmine issue edit 12345 --description "新しい説明文"
redmine issue edit 12345 -d "新しい説明文"

# ファイルから説明を読み込んで更新
redmine issue edit 12345 --description-file description.md
redmine issue edit 12345 -D description.md

# 標準入力から説明を読み込んで更新
echo "新しい説明文" | redmine issue edit 12345 -D -

# 複数のフィールドを同時に更新
redmine issue edit 12345 --status=resolved --assignee=@me --done-ratio 100 --notes "問題を解決しました"

# 担当者を設定
redmine issue edit 12345 --assignee john.doe

# 空文字列を渡すと、担当者、対象バージョン、説明を消去
redmine issue edit 12345 --assignee ""
redmine issue edit 12345 --version ""

# チケットを完了にする（複数指定可）
redmine issue close 12345 12346 --comment "対応しました"

# 添付ファイルの一覧とダウンロード
redmine issue attachment list 12345
redmine issue attachment download 12345 --all --output ./files
redmine attachment view 678
redmine attachment download 678

# コメントを追加
redmine issue comment 12345 --message "作業を開始しました"
redmine issue comment 12345 -m "確認しました"

# チケットの説明欄を更新（コメント追加なし）
redmine issue comment 12345 --description "更新された説明文"
redmine issue comment 12345 -d "更新された説明文"

# ファイルから説明欄を読み込んで更新
redmine issue comment 12345 --description-file description.md
redmine issue comment 12345 -D description.md

# 標準入力から説明欄を読み込んで更新
echo "新しい説明" | redmine issue comment 12345 --description-file -
cat description.md | redmine issue comment 12345 -D -

# コメント追加と説明欄更新を同時に実行
redmine issue comment 12345 -m "説明を更新しました" --description "新しい説明文"
```

### 一覧の取得

```bash
redmine project list
redmine user list
redmine status list
redmine priority list
redmine version list --project my-project
```

`--json` を付けると JSON で出力します。

### 設定

```bash
redmine config set default_project my-project
redmine config get default_project
redmine config list
```

| キー | 値 |
| --- | --- |
| `time_format` | 時刻の表示形式。`relative`、`absolute`、`utc` |
| `output_format` | 出力形式の既定値。`table`、`json` |
| `page_size` | `issue list` の件数の既定値。1 から 100 |
| `default_project` | 使用中のプロファイルの既定のプロジェクト |
| `current_profile` | 使用するプロファイル |

## Sixelプロトコルサポート

RedmineCLIは、Sixelプロトコル対応ターミナルでチケットに添付された画像をインライン表示できます。

### 対応ターミナル

- Windows Terminal (v1.22以降)
- iTerm2
- WezTerm
- mlterm
- xterm (sixel有効化時)

### 使い方

`--image` を付けたときだけ画像を表示します。

```bash
redmine issue view 12345 --image
redmine attachment view 678 --image
```

## 設定ファイル

設定は次のディレクトリに保存します。環境変数 `REDMINE_CONFIG_DIR` で変更できます。

- Windows: `%APPDATA%\redmine`
- macOS/Linux: `~/.config/redmine`

| ファイル | 内容 |
| --- | --- |
| `config.yml` | 接続先、ユーザー名、表示の設定。API キーは含みません |
| `credentials.yml` | `--insecure-storage` を付けた場合だけ作られる、平文の API キー。接続先の URL と組で保存し、`config.yml` の URL と一致しなければ使いません |

### C# 版からの移行

接続先と設定は、C# 版の `config.yml` から引き継ぎます。API キーは引き継がないため、`redmine auth login` をもう一度実行してください。

## その他のコマンド

```bash
# ヘルプを表示
redmine --help

# バージョンとライセンス情報を表示
redmine --version
redmine --license

# HTTP の要求と詳細なエラー情報を表示（API キーは表示しません）
redmine --verbose <command>

# AIエージェント向けの使用方法情報を出力
redmine llms
```

`redmine <name>` は、`redmine-<name>` という名前の実行ファイルがあれば拡張機能として起動します。作り方は [docs/EXTENSION.md](docs/EXTENSION.md) を参照してください。

## 開発

```bash
cargo run -- --help
cargo test
cargo fmt --check
cargo clippy --all-targets -- -D warnings
```

依存クレートを変更したら、`python scripts/third-party-notices.py` で `THIRD-PARTY-NOTICES.txt` を更新してください。

## ライセンス

[MIT License](LICENSE)
