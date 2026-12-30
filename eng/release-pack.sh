#!/usr/bin/env bash
set -euo pipefail

version="${1:?Usage: bash eng/release-pack.sh <version>}"
for project in src/Agni.Cli/Agni.Cli.csproj src/Agni.Runtime/Agni.Runtime.csproj \
  libraries/Agni.Sql/Agni.Sql.csproj libraries/Agni.Sqlite/Agni.Sqlite.csproj \
  libraries/Agni.Postgres/Agni.Postgres.csproj libraries/Agni.SqlServer/Agni.SqlServer.csproj \
  libraries/Agni.Redis/Agni.Redis.csproj libraries/Agni.Money/Agni.Money.csproj \
  src/Agni.Sdk/Agni.Sdk.csproj; do
  dotnet pack "$project" -c Release -o packages \
    -p:Version="$version" \
    -p:ContinuousIntegrationBuild=true
done

if [ "$version" = 2.1.0 ]; then
  for project in web/wire web/tool web/watch-tool; do
    dotnet pack "$project" -c Release -o packages \
      -p:AgniDistribution=true -p:ContinuousIntegrationBuild=true
  done

  root="$PWD"
  stage="$(mktemp -d "$root/artifacts/web-pack.XXXXXXXX")"
  cp web/library/agni.toml web/library/web.agni "$stage/"
  cat > "$stage/nuget.config" <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="release" value="../../packages" />
  </packageSources>
</configuration>
XML
  (
    cd "$stage"
    export NUGET_PACKAGES="$stage/cache" NUGET_HTTP_CACHE_PATH="$stage/http" AGNI_NUGET_CONFIG="$stage/nuget.config"
    dotnet "$root/artifacts/bin/Agni.Cli/release/agni.dll" build web.agni --pack
  )
  cp "$stage/bin/Agni.Web.0.3.0.nupkg" packages/
  for name in Agni.Web Agni.Web.Wire Agni.Web.Tool Agni.Watch.Tool; do
    test -s "packages/$name.0.3.0.nupkg"
  done
fi
