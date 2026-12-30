# リリースワークフロー

このドキュメントでは、RedmineCLIのリリース手順について説明します。

## 現在のリリースワークフロー

### 自動化されているプロセス

1. **トリガー**: `v*`形式のタグがプッシュされると自動的にリリースワークフローが開始
2. **バージョンの照合**: タグと `Cargo.toml` の `version` が違う場合は、リリースを作らずに失敗
3. **リリース作成**: GitHubリリースが自動作成（softprops/action-gh-release@v2使用）
4. **ビルド**: 以下のプラットフォーム向けにテストとビルドを行い、`LICENSE` と `THIRD-PARTY-NOTICES.txt` を同梱した zip を添付
   - Windows x64 (`win-x64`)
   - macOS x64/ARM64 (`osx-x64`、`osx-arm64`)
   - Linux x64/ARM64 (`linux-x64`、`linux-arm64`)
5. **checksums生成**: 全アセットのSHA256ハッシュを `checksums-{version}.txt` に自動生成
6. **Scoop更新**: scoop-bucketリポジトリで6時間ごとに自動チェック

## 推奨されるリリースプロセス

### 1. リリース準備

1. `Cargo.toml` の `version` を更新する
2. `cargo test` と `cargo build --release` を実行する（`Cargo.lock` も更新される）
3. 依存クレートを変更していた場合は `python scripts/third-party-notices.py` を実行する
4. 変更を取り込む

### 2. タグの作成とプッシュ

```bash
# Cargo.toml の version と同じ番号にする
VERSION=v0.10.0

# タグを作成
git tag -a $VERSION -m "Release $VERSION"

# タグをプッシュ（これによりGitHub Actionsが起動）
git push origin $VERSION
```

### 3. リリースの確認

GitHub Actionsによって以下が自動的に実行されます：

1. 全プラットフォーム向けのバイナリビルド（`redmine-cli-{version}-{platform}.zip`）
2. リリースの作成（現在は即座に公開）
3. checksums-{version}.txtの生成とアップロード（全バイナリのSHA256ハッシュを含む）

### 4. リリースノートの確認と編集

1. [GitHub Releases](https://github.com/arstella-ltd/RedmineCLI/releases)ページを開く
2. 作成されたリリースを確認
3. 必要に応じてリリースノートを編集：
   - 主な変更点
   - 新機能
   - バグ修正
   - Breaking Changes（ある場合）

## 今後の改善案

1. **ドラフトリリースの有効化**
   ```yaml
   draft: true  # 現在はfalse
   ```
   - リリースノートを編集する時間を確保
   - 誤った公開を防ぐ

2. **リリースノートの自動生成**
   - コミットメッセージから自動生成
   - Conventional Commitsの活用

## プレリリース版の考え方

### プレリリースの種類と用途

1. **アルファ版** (`v0.9.0-alpha.1`)
   - 内部テスト用
   - 新機能の初期実装
   - 不安定な可能性あり
   - 限定的な配布

2. **ベータ版** (`v0.9.0-beta.1`)
   - 公開テスト用
   - 機能はほぼ完成
   - フィードバック収集目的
   - 広く配布

3. **リリース候補版** (`v0.9.0-rc.1`)
   - 最終テスト用
   - 安定版とほぼ同等
   - 最終確認のみ
   - 本番環境での使用可

### プレリリースの命名規則

```
v<メジャー>.<マイナー>.<パッチ>-<プレリリース>.<番号>

例:
- v0.9.0-alpha.1
- v0.9.0-beta.1
- v0.9.0-beta.2
- v0.9.0-rc.1
```

### プレリリースのリリース手順

```bash
# Cargo.toml の version を 0.9.0-beta.1 にしてから、プレリリース版のタグを作成
VERSION=v0.9.0-beta.1
git tag -a $VERSION -m "Release $VERSION"
git push origin $VERSION
```

### プレリリース版の特徴

1. **自動化**
   - GitHub Actionsが自動的にprereleaseフラグを設定
   - `-`を含むバージョンは自動的にプレリリースとして扱われる

2. **配布**
   - GitHubリリースページで入手可能
   - Homebrewの自動更新はスキップ
   - Scoopは手動更新が必要

3. **バージョン表示**
   - `Cargo.toml` の値をそのまま表示（例: `0.9.0-beta.1`）

### プレリリースの進行例

```bash
# 新機能開発開始
v0.9.0-alpha.1  # 初期実装
v0.9.0-alpha.2  # バグ修正
v0.9.0-alpha.3  # 機能追加

# ベータテスト開始
v0.9.0-beta.1   # 公開テスト開始
v0.9.0-beta.2   # フィードバック反映
v0.9.0-beta.3   # バグ修正

# リリース候補
v0.9.0-rc.1     # 最終確認
v0.9.0-rc.2     # 微調整

# 正式リリース
v0.9.0          # 安定版リリース
```

## トラブルシューティング

### リリースが失敗した場合

1. [Actions](https://github.com/arstella-ltd/RedmineCLI/actions)ページでエラーを確認
2. 必要に応じてタグを削除して再実行：
   ```bash
   git tag -d $VERSION
   git push origin :refs/tags/$VERSION
   ```

### Homebrew更新（手動）

Homebrew Formulaの更新は手動で行います：

```bash
# Homebrew tapリポジトリをクローン
git clone https://github.com/arstella-ltd/homebrew-tap
cd homebrew-tap

# macOS x64とARM64のハッシュを取得
curl -L https://github.com/arstella-ltd/RedmineCLI/releases/download/v$VERSION/redmine-cli-osx-x64.zip | sha256sum
curl -L https://github.com/arstella-ltd/RedmineCLI/releases/download/v$VERSION/redmine-cli-osx-arm64.zip | sha256sum

# Formula/redmine.rb を編集
# - version を更新
# - sha256 を更新（x64とarm64それぞれ）

# 変更をコミット
git add Formula/redmine.rb
git commit -m "Update RedmineCLI to $VERSION"
git push origin main
```

注意: 現在のGitHub Actionsワークフローには自動更新が含まれていません。

## Scoop更新の確認

リリース後、Scoop bucketの自動更新を確認：

1. [scoop-bucket](https://github.com/arstella-ltd/scoop-bucket)リポジトリを確認
2. GitHub Actionsで`excavator`ワークフローが実行されることを確認
3. 自動更新が失敗した場合は手動で更新：
   ```bash
   # scoop-bucketリポジトリで
   scoop hash https://github.com/arstella-ltd/RedmineCLI/releases/download/v$VERSION/redmine-cli-win-x64.zip
   # bucket/redmine.jsonのhashを更新
   ```

## 注意事項

- セマンティックバージョニングに従う（MAJOR.MINOR.PATCH）
- Breaking Changesがある場合はメジャーバージョンを上げる
- リリース前に必ずテストを実行する
- リリースノートには日本語で記載する（技術用語は英語可）
- checksums.txtが正しく生成されることを確認（Scoop自動更新に必要）
