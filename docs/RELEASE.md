# リリース手順

`v` で始まるタグを push すると、`.github/workflows/release.yml` がテストと GoReleaser を実行し、GitHub Release を公開します。設定は `.goreleaser.yaml` にあります。

## 手順

1. `main` の CI が成功していることを確認する。
2. タグを作成して push する。

   ```bash
   VERSION=v1.0.0
   git tag -a "$VERSION" -m "Release $VERSION"
   git push origin "$VERSION"
   ```

3. [Releases](https://github.com/arstella-ltd/RedmineCLI/releases) で成果物を確認し、リリースノートを編集する。

`v1.0.0-beta.1` のように `-` を含むタグは、プレリリースとして公開します。

## 成果物

| ファイル | 対象 |
| --- | --- |
| `redmine-cli-<version>-win-x64.zip` | Windows x64 |
| `redmine-cli-<version>-osx-x64.zip` | macOS Intel |
| `redmine-cli-<version>-osx-arm64.zip` | macOS Apple Silicon |
| `redmine-cli-<version>-linux-x64.zip` | Linux x64 |
| `redmine-cli-<version>-linux-arm64.zip` | Linux ARM64 |
| `checksums-<version>.txt` | 上記の SHA-256 |

ファイル名は、パッケージマネージャーの定義が参照するため .NET 版から変えていません。zip には実行ファイル、`LICENSE`、`THIRD-PARTY-NOTICES.txt` が入ります。

## バージョン番号

リリースではタグから設定します。タグを使わない `go build` では、`internal/cli/root.go` の `version` の値（現在は `0.9.3`）を表示します。

## 手元での確認

公開せずに、全対象の成果物を `dist/` に作成します。

```bash
goreleaser release --snapshot --clean
```

## パッケージマネージャー

- Scoop: [scoop-bucket](https://github.com/arstella-ltd/scoop-bucket) が 6 時間ごとに新しいリリースを確認する。
- Homebrew: [homebrew-tap](https://github.com/arstella-ltd/homebrew-tap) の `Formula/redmine.rb` の `version` と `sha256` を手動で更新する。
