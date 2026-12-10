#!/bin/bash
# Compila Inbooox per Windows e crea l'installer dist/Inbooox-Setup-<versione>.exe
# Funziona da macOS (o Linux) con .NET 10 SDK e NSIS (brew install makensis).
set -euo pipefail
cd "$(dirname "$0")"
# NSIS su macOS si blocca se la lingua del terminale non è impostata: per lui si usa UTF-8.
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 PATH="$HOME/.dotnet:$PATH"

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/Inbooox.App/Inbooox.App.csproj)"
echo "Inbooox $VERSION per Windows"

dotnet test tests/Inbooox.Core.Tests --nologo -v quiet
rm -rf publish/win-x64
dotnet publish src/Inbooox.App -c Release -r win-x64 --self-contained true \
  -p:PublishReadyToRun=false -p:DebugType=none -p:GenerateDocumentationFile=false \
  -o publish/win-x64 --nologo -v quiet

mkdir -p dist
LANG=en_US.UTF-8 LC_ALL=en_US.UTF-8 makensis -V2 -DVERSION="$VERSION" -DSOURCE="../publish/win-x64" -DOUTFILE="../dist/Inbooox-Setup-$VERSION.exe" installer/inbooox.nsi
ls -lh "dist/Inbooox-Setup-$VERSION.exe"
