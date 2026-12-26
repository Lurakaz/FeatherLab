#!/usr/bin/env bash
# Builds the hit registration with stand-ins that know Unity's geometry (transforms, colliders, rays) and runs it with the game's own shot
# code, copied out of the server's DLLs (game.txt, ../graft/Graft.cs), and a real Harmony 2:
#   SL14_REFERENCES=<14.2 server>/SCPSL_Data/Managed SL15_REFERENCES=<15.0 server>/SCPSL_Data/Managed HARMONY=<path>/0Harmony.dll tests/hits/build.sh [rounds]
# Optional: SHOTS14 and SHOTS15, the Exiled.Events folders of EXILED's source, to run its own patches of the shots next to FeatherLab.
# "rounds" is how many fights of 90 seconds the shooting range simulates per situation (0 or left out: only the checks).
set -euo pipefail
cd "$(dirname "$0")"
: "${HARMONY:?Set HARMONY to a 0Harmony.dll (Harmony 2)}"
OUT=${OUT:-../out/hits}; API=/usr/lib/mono/4.8-api; ROUNDS=${1:-0}; SRC=../../src/FeatherLab
CSC=$(ls /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll "$HOME"/.dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | head -1 || true); CECIL=$(ls /usr/lib/mono/gac/Mono.Cecil/0.11*/Mono.Cecil.dll | head -1)
cs() { dotnet "$CSC" -nologo -noconfig -nostdlib+ -langversion:9 -optimize+ -r:$API/mscorlib.dll -r:$API/System.dll -r:$API/System.Core.dll -nowarn:67,162,169,219,414,649,660,661,1701,1702,1717 "$@"; }
mkdir -p "$OUT/tools" "$OUT/stub"; cp "$CECIL" "$OUT/tools/"; mcs -nologo -out:"$OUT/tools/graft.exe" -r:"$OUT/tools/Mono.Cecil.dll" ../graft/Graft.cs
cs -target:library -out:"$OUT/stub/0Harmony.dll" ../../stubs/0Harmony/*.cs
status=0
for v in 14 15; do
  var="SL${v}_REFERENCES"; real=${!var:-}; [ -n "$real" ] || continue
  G=Assembly-CSharp; [ $v = 15 ] && G=Northwood.SCPSL; d="$OUT/$v"; mkdir -p "$d/pub"; echo "== Shots, SCP:SL $v"
  U="-r:$d/UnityEngine.CoreModule.dll -r:$d/UnityEngine.PhysicsModule.dll"
  cs -target:library -out:$d/UnityEngine.CoreModule.dll fake/Unity.cs
  cs -target:library -out:$d/UnityEngine.PhysicsModule.dll -r:$d/UnityEngine.CoreModule.dll fake/Physics.cs
  cs -target:library -out:$d/Mirror.dll -r:$d/UnityEngine.CoreModule.dll fake/Mirror.cs
  cs -target:library -out:$d/$G.dll $U -r:$d/Mirror.dll fake/Game.cs
  sed -E "s/#.*//; s/^GAME /$G /" game.txt | awk 'NF>=3' > $d/graft.txt; mono "$OUT/tools/graft.exe" $d "$real" $d/graft.txt; cp "$HARMONY" $d/0Harmony.dll
  R="$U -r:$d/Mirror.dll -r:$d/$G.dll"
  cs -target:library -out:$d/FeatherLab.dll -define:SL$v $R -r:$OUT/stub/0Harmony.dll $SRC/Hits/*.cs $SRC/Infrastructure.cs $SRC/Page.cs $SRC/GameCode.cs $SRC/Patches.cs $SRC/ShotQueue.cs $SRC/FrameClock.cs Shim.cs
  R="$R -r:$d/FeatherLab.dll"; range="range/Body.cs range/Range.cs"
  cs -target:exe -out:$d/range.exe -define:SL$v $R $range range/Main.cs
  cs -target:exe -out:$d/fair.exe -define:SL$v $R $range range/Fair.cs
  cs -target:exe -out:$d/checks.exe -define:SL$v $R -r:"$HARMONY" $range run/Checks.cs
  cs -target:exe -out:$d/cost.exe -define:SL$v $R $range run/Cost.cs
  var="SHOTS$v"; guest=
  if [ -n "${!var:-}" ]; then
    mono "$OUT/tools/graft.exe" -publicize $d/$G.dll $d/pub/$G.dll; p="${!var}/Patches/Events/Player"
    cs -target:library -out:$d/exiled.dll $U -r:$d/Mirror.dll -r:$d/pub/$G.dll -r:"$HARMONY" guests/ExiledStubs.cs "$p/Shooting.cs" "$p/Shot.cs"; guest=exiled.dll
  fi
  (cd $d; mono checks.exe $guest) || status=1
  (cd $d; mono cost.exe)
  if [ "$ROUNDS" -gt 0 ]; then (cd $d; echo "-- The game's own code"; mono range.exe "$ROUNDS"; mono fair.exe "$ROUNDS"; echo "-- With FeatherLab"; mono range.exe -on "$ROUNDS"; mono fair.exe -on "$ROUNDS"); fi
done
exit $status
