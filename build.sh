#!/usr/bin/env bash
# Builds FeatherLab.dll for SCP:SL 14.2 and 15.0 on Linux with the .NET SDK (net48 via Mono's reference assemblies: package
# mono-devel, /usr/lib/mono/4.8-api). Each build compiles against that version's own dedicated server:
#   SL14_REFERENCES=<14.2 server>/SCPSL_Data/Managed SL15_REFERENCES=<15.0 server>/SCPSL_Data/Managed ./build.sh
# Leave one out to build only the other version.
set -euo pipefail
cd "$(dirname "$0")"
[ -n "${SL14_REFERENCES:-}${SL15_REFERENCES:-}" ] || { echo "Set SL14_REFERENCES and/or SL15_REFERENCES to a dedicated server's SCPSL_Data/Managed folder."; exit 1; }
for v in 14 15; do
  var="SL${v}_REFERENCES"
  [ -n "${!var:-}" ] || continue
  dotnet build src/FeatherLab/FeatherLab.csproj -c Release -nologo -v q -p:SL=$v -p:SL_REFERENCES="${!var}"
  echo "Built artifacts/plugin$v/FeatherLab.dll"
done
