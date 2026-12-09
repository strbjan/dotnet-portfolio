#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet publish Client/Linienlage.Client.csproj -c Release
mkdir -p Server/wwwroot
cp -R Client/bin/Release/net10.0/publish/wwwroot/. Server/wwwroot/
dotnet build Server/Linienlage.Server.csproj -c Release
