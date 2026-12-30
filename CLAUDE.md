# CLAUDE.md

このファイルは、このリポジトリでコード作業を行う際のClaude Code (claude.ai/code) への指針を提供します。

## プロジェクト概要

RedmineCLIは、Redmineチケットを管理するためのコマンドラインインターフェースツールで、GitHub CLI (`gh`) のような体験を提供するよう設計されています。
高速起動（< 100ms）と小さなバイナリサイズ（< 10MB）を実現するため、同期処理だけの Rust で実装しています。
実行ファイル名は`redmine`、クレート名は`redmine-cli`です。

## 会話の言語

このリポジトリでは、**すべての会話は日本語で行ってください**。これにはGitHubのissue、pull request、コード内のコメント、コミットメッセージなどが含まれます。
英語の技術用語（例：API、JSON など）はそのまま使用して構いませんが、説明や文章は日本語で記述してください。

### エラーメッセージとログの言語

**エラーメッセージ、例外メッセージ、ログメッセージは英語で記述してください。**

理由：
- エラーメッセージは検索性が重要であり、英語の方がStack OverflowやGitHub Issuesでの検索が容易
- 国際的なユーザーベースを考慮
- ログファイルの可搬性と標準化

例：
```rust
// 良い例：エラーメッセージは英語
return Err(Error::invalid("status 'resolved' was not found"));

// 悪い例：エラーメッセージを日本語にしない
return Err(Error::invalid("ステータス 'resolved' が見つかりません"));
```

注意：
- ユーザー向けのヘルプテキストやドキュメントは日本語でも可
- コード内のコメントは日本語
- コミットメッセージは日本語

## ビルドと検証

```bash
cargo run -- issue list                      # 実行
cargo test                                   # 全テスト
cargo test --test issues                     # 1 つの統合テスト
cargo fmt --check
cargo clippy --all-targets -- -D warnings
cargo build --release                        # target/release/redmine
python scripts/third-party-notices.py        # 依存を変えたときに THIRD-PARTY-NOTICES.txt を更新
```

## テスト

- 単体テストは各ソースファイルの `mod tests` に置く
- 統合テストは `tests/` に置く。`tests/support` の擬似 Redmine サーバーと偽のキーリングを使い、実際のサーバーや OS のキーリングには触れない

### t-wada流のテスト方針

このプロジェクトでは、和田卓人（t-wada）氏が推奨するテスト手法に従います。

1. **テスト駆動開発（TDD）**
   - Red → Green → Refactorのサイクルを徹底
   - まずは失敗するテストを書いてから実装

2. **テストのAAA（Arrange-Act-Assert）パターン**
   - 準備、実行、検証の順に書く

3. **テストコードの品質**
   - プロダクションコードと同等の品質を保つ
   - テストの意図が明確になる命名
   - 1テスト1アサーション原則

4. **テストダブルの使い分け**
   - スタブ：依存オブジェクトの代替（状態の検証）
   - モック：振る舞いの検証が必要な場合のみ使用
   - できるだけ本物のオブジェクトを使用

5. **テストピラミッド**
   - 単体テスト（多） > 統合テスト（中） > E2Eテスト（少）
   - 高速でフィードバックを得られるテストを重視

## アーキテクチャ

```
引数 → cli.rs（clap） → commands/ → api.rs → Redmine API
                          │  │
                          │  └→ output.rs / sixel.rs → 標準出力
                          └→ auth.rs → keystore.rs（OS のキーリング）
                                     → config.rs（config.yml / credentials.yml）
```

- `lib.rs` の `run` が入口。終了コードは成功 0、失敗 1、引数の誤り 2
- 環境変数、入出力、キーリングには `context.rs` の `Context` を通して触れる
- 名前から ID への変換は `resolve.rs`、拡張機能の起動は `extension.rs`

## コマンド構造

```bash
redmine auth login       # 対話的な認証
redmine issue list       # チケット一覧（デフォルト：未完了のもの）
redmine issue view <ID>  # チケット詳細の表示
redmine issue create     # 新規チケット作成（対話的）
redmine config set <key> <value>  # 設定の変更
```

## 重要な制約

- API キーを画面、ログ、`config.yml` に出さない。`--verbose` でも同じ
- キーリングが使えないときに、平文の保存へ自動で切り替えない
- API キーを別のホストへ送らない
- 接続先 URL のサブパスを保つ
- 起動時間は 100ms 以下、実行ファイルは 10MB 以下を保つ。非同期ランタイムは使わない

## ドキュメント

- `docs/EXTENSION.md`: 拡張機能の仕様
- `docs/RELEASE.md`: リリース手順
- `docs/RULES.md`: ドキュメント作成ルール
- `docs/PRODUCT.md`、`docs/REQUIREMENTS.md`、`docs/DESIGN.md`、`docs/TECH.md`、`docs/TODO.md`、`docs/STRUCTURE.md`、`docs/TEST.md`: C# 版の時点の記述。現在の実装はソースを正とする
