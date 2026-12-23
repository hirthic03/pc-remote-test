#!/usr/bin/env bash
# Builds everything from scratch rules (warnings are errors) and runs every gateway test. A failed build runs nothing.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -d web/node_modules ] || (cd web && npm ci --no-fund --no-audit)
(cd web && { said=$(npm run build --silent 2>&1) || { echo "$said"; exit 1; }; })
scripts/think.sh
for p in src/Eyes/Eyes.csproj tests/Gateway.Tests/Gateway.Tests.csproj; do dotnet build "$p" -c Release -v q -clp:ErrorsOnly --nologo; done
dotnet build tests/Stage/Stage.csproj -c Release -v q -clp:ErrorsOnly --nologo
exec dotnet tests/Gateway.Tests/bin/Release/net10.0/PcRemote.Gateway.Tests.dll -noColor "$@"
