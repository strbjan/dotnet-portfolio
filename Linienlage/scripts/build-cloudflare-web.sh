#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
sdk_version=10.0.405
sdk_hash=04194d97c08e371b9a91fa0617ad23dc6b228d3f7c776201c01af1433d569f95f3f30c88c6617c3bbc70f54eb8b4c4333a8b02bdb3ec80fb684dce54e2a37da5
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="$PWD/.ci-dotnet/home" XDG_RUNTIME_DIR="$PWD/.ci-dotnet/run"
mkdir -p "$DOTNET_CLI_HOME" "$XDG_RUNTIME_DIR"
chmod 700 "$XDG_RUNTIME_DIR"
if ! command -v dotnet >/dev/null || [[ "$(dotnet --version)" != "$sdk_version" ]]; then
  test "$(uname -s)-$(uname -m)" = Linux-x86_64
  export DOTNET_ROOT="$PWD/.ci-dotnet"
  if [[ ! -x "$DOTNET_ROOT/dotnet" ]]; then
    tmp="$(mktemp -d)"
    trap 'rm -rf -- "$tmp"' EXIT
    curl -fsSL --retry 2 --max-time 120 \
      "https://dotnetcli.blob.core.windows.net/dotnet/Sdk/$sdk_version/dotnet-sdk-$sdk_version-linux-x64.tar.gz" \
      -o "$tmp/dotnet.tar.gz"
    printf '%s  %s\n' "$sdk_hash" "$tmp/dotnet.tar.gz" | sha512sum -c
    mkdir -p "$DOTNET_ROOT"
    tar -xzf "$tmp/dotnet.tar.gz" -C "$DOTNET_ROOT"
  fi
  export PATH="$DOTNET_ROOT:$PATH"
fi
test "$(dotnet --version)" = "$sdk_version"
npm ci --include=dev --ignore-scripts --no-audit --no-fund
node --test HostedGateway/*.test.mjs
dotnet publish Client/Linienlage.Client.csproj -c Release -o .web-build
test -s .web-build/wwwroot/index.html
test -s .web-build/wwwroot/data/network.json
