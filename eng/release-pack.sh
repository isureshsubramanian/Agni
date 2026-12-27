#!/usr/bin/env bash
set -euo pipefail

version="${1:?Usage: bash eng/release-pack.sh <version>}"
for project in src/Agni.Cli/Agni.Cli.csproj src/Agni.Runtime/Agni.Runtime.csproj libraries/Agni.Database/Agni.Database.csproj src/Agni.Sdk/Agni.Sdk.csproj; do
  dotnet pack "$project" -c Release -o packages \
    -p:Version="$version" \
    -p:ContinuousIntegrationBuild=true
done
