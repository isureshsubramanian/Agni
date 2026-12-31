#!/usr/bin/env bash
# Build the example's feed with this checkout's compiler and runtime.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p feed
rm -f feed/*.nupkg
export NUGET_PACKAGES="$PWD/packages"
compiler="$PWD/../artifacts/bin/Agni.Cli/release/agni.dll"
dotnet build ../src/Agni.Cli -c Release -v q -nologo
dotnet pack ../src/Agni.Runtime -c Release --no-build --no-restore -o feed -v q -nologo
rm -rf packages/agni.web packages/agni.web.wire packages/agni.web.tool packages/agni.runtime
dotnet build front -c Release -v q -nologo
dotnet pack wire -c Release -o feed -v q -nologo
dotnet pack tool -c Release -o feed -v q -nologo
dotnet pack watch-tool -c Release -o feed -v q -nologo
for folder in library example; do
    printf '<configuration><packageSources><clear /><add key="agniweb-here" value="%s/feed" /></packageSources></configuration>\n' "$PWD" > "$folder/nuget.config"
done
rm -rf library/bin library/agni.lock example/bin example/agni.lock library/.agni example/.agni
(cd library && export AGNI_NUGET_CONFIG="$PWD/nuget.config" && dotnet "$compiler" add && dotnet "$compiler" build web.agni --pack)
cp library/bin/*.nupkg feed/
(cd example && export AGNI_NUGET_CONFIG="$PWD/nuget.config" && dotnet "$compiler" add && dotnet "$compiler" check main.agni)
