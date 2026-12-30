#!/bin/sh
# go.mod の全モジュールのライセンスを THIRD-PARTY-NOTICES.txt にまとめる。
# 依存を変更したら、リポジトリのルートで実行する: sh scripts/third-party-notices.sh
set -eu
export LC_ALL=C
go mod download
{
  echo "THIRD-PARTY NOTICES"
  echo
  echo "RedmineCLI includes the Go standard library and the following modules."
  printf '\n================================================================================\n'
  printf 'Go standard library\n\n'
  tr -d '\r' < "$(go env GOROOT)/LICENSE"
  go list -m -f '{{if not .Main}}{{.Path}} {{.Version}}|{{.Dir}}{{end}}' all | tr -d '\r' | while IFS='|' read -r name dir; do
    [ -n "$name" ] || continue
    grep -qF "	$name" go.mod || continue
    printf '\n================================================================================\n%s\n\n' "$name"
    found=
    for file in "$dir"/LICENSE* "$dir"/LICENCE* "$dir"/COPYING* "$dir"/license* "$dir"/NOTICE*; do
      [ -f "$file" ] || continue
      case "$found" in *"|$(basename "$file" | tr '[:upper:]' '[:lower:]')|"*) continue ;; esac
      found="$found|$(basename "$file" | tr '[:upper:]' '[:lower:]')|"
      tr -d '\r' < "$file"
    done
    [ -n "$found" ] || { echo "no license file: $name" >&2; exit 1; }
  done
} > THIRD-PARTY-NOTICES.tmp
mv THIRD-PARTY-NOTICES.tmp THIRD-PARTY-NOTICES.txt
