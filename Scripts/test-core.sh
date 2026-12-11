#!/usr/bin/env bash
# Portable Core checks; runs anywhere the .NET 10 SDK is installed.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet run --project Tests/CoreChecks/CoreChecks.csproj --configuration Release
