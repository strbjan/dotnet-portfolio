#!/usr/bin/env bash
set -euo pipefail

src="$(cd "$(dirname "$0")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
swiftc -swift-version 5 -parse-as-library "$src/Sources/DiskScanner.swift" "$src/tests/ScannerSmoke.swift" -o "$work/scanner-smoke"
"$work/scanner-smoke"
