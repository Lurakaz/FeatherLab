#!/usr/bin/env bash
# Builds stand-ins for the game, Mirror and LabAPI, and runs every scenario against the real FeatherLab.dll under Mono, for each
# game version whose dedicated server is given:
#   SL14_REFERENCES=<14.2 server>/SCPSL_Data/Managed SL15_REFERENCES=<15.0 server>/SCPSL_Data/Managed tests/build.sh
# The methods FeatherLab takes the place of are the game's own, copied out of the server's DLLs into the stand-ins (graft/Graft.cs,
# graft/game.txt); everything else is as small as the tests need. The sets (14.2 has all of them, 15.0 the first and the last two):
#   (none)        the normal stand-ins, no Harmony installed
#   no079         a game update removed or changed members FeatherLab uses (SCP-079's camera, ThrownProjectile, the toys' movement
#                 smoothing, Mirror's sync interval, the vision layer mask, SCP-3114's disguise, the ammo box limit, the game's
#                 interest management, Unity's canvas, and the code of the methods FeatherLab takes the place of)
#   notimesample  a Mirror without TimeSample, and with a way to decide who gets an object that FeatherLab does not know; and a game
#                 whose flash has other code
#   harmonydebug  Harmony loaded, but the game's shot queue compiled without optimizations (different IL)
#   harmony       the normal stand-ins with a (fake) Harmony 2 loaded the way LabAPI loads dependencies
#   guests        only with the variables below: CedMod's and EXILED's own patches of the position updates, compiled from their
#                 source and applied with a real Harmony 2, together with FeatherLab
#   HARMONY=<a real 0Harmony.dll>  CEDMOD14=, CEDMOD15=<folder with CedMod's FpcServerPositionDistributorPatch.cs for that version>
#   EXILED14=, EXILED15=<folder with EXILED's GhostModePatch.cs and RoleSyncExtraFunctionality.cs for that version>
# SETS="main harmony guests" runs only some of them (main is everything but the last two).
# What hit registration does to a shot has checks and a shooting range of its own: hits/build.sh.
# The fake game is compiled with Roslyn (optimized, like the game's build) so that the shot queue's IL has the game's shape;
# everything else with Mono's mcs.
set -euo pipefail
cd "$(dirname "$0")"
[ -n "${SL14_REFERENCES:-}${SL15_REFERENCES:-}" ] || { echo "Set SL14_REFERENCES and/or SL15_REFERENCES to a dedicated server's SCPSL_Data/Managed folder."; exit 1; }
API=/usr/lib/mono/4.8-api
CSC=$(ls /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll | head -1)
CECIL=$(ls /usr/lib/mono/gac/Mono.Cecil/0.11*/Mono.Cecil.dll | head -1)
roslyn() { dotnet "$CSC" -nologo -noconfig -nostdlib+ -langversion:9 -r:$API/mscorlib.dll -r:$API/System.dll -r:$API/System.Core.dll "$@"; }
mkdir -p out/graft
cp "$CECIL" out/graft/
mcs -nologo -out:out/graft/graft.exe -r:out/graft/Mono.Cecil.dll graft/Graft.cs

build_set() { # <14|15> <dir> <defines, ;-separated> <optimize +/-> <graft: yes/no>
  local v=$1 out=$2 defs=$3 opt=$4 graft=$5
  local game=Assembly-CSharp; [ "$v" = 15 ] && { game=Northwood.SCPSL; defs="SL15;$defs"; }
  [ "$graft" = yes ] && defs="GRAFTED;$defs"
  local d="-define:HARNESS;${defs%;}"
  mkdir -p "$out"
  mcs -nologo -target:library "$d" -out:"$out"/UnityEngine.CoreModule.dll fake/UnityCore.cs
  mcs -nologo -target:library "$d" -out:"$out"/UnityEngine.PhysicsModule.dll -r:"$out"/UnityEngine.CoreModule.dll fake/Physics.cs
  mcs -nologo -target:library "$d" -out:"$out"/UnityEngine.AnimationModule.dll -r:"$out"/UnityEngine.CoreModule.dll fake/Animation.cs
  mcs -nologo -target:library "$d" -out:"$out"/UnityEngine.UIModule.dll -r:"$out"/UnityEngine.CoreModule.dll fake/Canvas.cs
  mcs -nologo -target:library "$d" -out:"$out"/Unity.RenderPipelines.Core.Runtime.dll -r:"$out"/UnityEngine.CoreModule.dll fake/Rendering.cs
  mcs -nologo -target:library "$d" -out:"$out"/Pooling.dll -r:"$out"/UnityEngine.CoreModule.dll fake/Pooling.cs
  mcs -nologo -target:library "$d" -nowarn:169,649,414 -out:"$out"/Mirror.dll -r:"$out"/UnityEngine.CoreModule.dll fake/Mirror.cs
  mcs -nologo -target:library "$d" -out:"$out"/CommandSystem.Core.dll fake/CommandSystem.cs
  local more=(); [[ "$defs" == *GUESTS* ]] && more=(fake/Guests.cs)
  roslyn -target:library "$d" -optimize$opt -nowarn:169,649,414,67,649 -out:"$out"/$game.dll -r:"$out"/UnityEngine.CoreModule.dll -r:"$out"/UnityEngine.PhysicsModule.dll -r:"$out"/Mirror.dll \
    -r:"$out"/UnityEngine.AnimationModule.dll -r:"$out"/Pooling.dll -r:"$out"/CommandSystem.Core.dll fake/AssemblyCSharp.cs fake/Players.cs fake/Effects.cs fake/Firearms.cs fake/Shots.cs fake/Models.cs fake/Map.cs fake/Cameras.cs fake/Scene.cs "${more[@]}"
  mcs -nologo -target:library "$d" -nowarn:169,649,414 -out:"$out"/LabApi.dll -r:System.Core.dll -r:"$out"/UnityEngine.CoreModule.dll -r:"$out"/UnityEngine.PhysicsModule.dll -r:"$out"/Mirror.dll -r:"$out"/CommandSystem.Core.dll -r:"$out"/Pooling.dll -r:"$out"/$game.dll fake/LabApi.cs
  cp ../artifacts/plugin$v/FeatherLab.dll "$out"/
  if [ "$graft" = yes ]; then
    local refs="SL${v}_REFERENCES"
    local skip="-"; [[ "$defs" == *NO_TIMESAMPLE* ]] && skip="RebuildObserversDefault|Flashed Update"
    sed -E "s/#.*//; s/^GAME /$game /" graft/game.txt | awk -v v=$v -v skip="($skip)\$" 'NF==4 && $4!=v {next} ($2 " " $3) ~ skip {next} NF>=3 {print $1, $2, $3}' > "$out"/graft.txt
    mono out/graft/graft.exe "$out" "${!refs}" "$out"/graft.txt
  fi
}
harness_exe() { # <dir>
  local game=Assembly-CSharp d=""; [ -f "$1"/Northwood.SCPSL.dll ] && { game=Northwood.SCPSL; d="-define:SL15"; }
  mcs -nologo $d -out:"$1"/harness.exe -r:System.Core.dll -r:"$1"/UnityEngine.CoreModule.dll -r:"$1"/UnityEngine.UIModule.dll -r:"$1"/Unity.RenderPipelines.Core.Runtime.dll -r:"$1"/UnityEngine.PhysicsModule.dll -r:"$1"/UnityEngine.AnimationModule.dll -r:"$1"/Pooling.dll -r:"$1"/Mirror.dll -r:"$1"/CommandSystem.Core.dll -r:"$1"/$game.dll -r:"$1"/LabApi.dll run/*.cs
}
with_harmony() { # <dir>: Harmony goes into a folder Mono does not probe; the harness loads it from bytes, as LabAPI does.
  mkdir -p "$1"/deps
  mcs -nologo -target:library -out:"$1"/deps/0Harmony.dll fake/Harmony.cs
}
guests() { # <14|15> <dir>: CedMod's and EXILED's own patches, compiled like theirs (against everything made public), and the tests
  local v=$1 out=$2 game=Assembly-CSharp d="-define:GUESTS"; [ "$v" = 15 ] && { game=Northwood.SCPSL; d="-define:GUESTS;SL15"; }
  local ced="CEDMOD$v" ex="EXILED$v" all=() refs=()
  mkdir -p "$out"/deps "$out"/public
  cp "$HARMONY" "$out"/deps/0Harmony.dll
  for a in $game Mirror UnityEngine.CoreModule; do mono out/graft/graft.exe -publicize "$out"/$a.dll "$out"/public/$a.dll; refs+=(-r:"$out"/public/$a.dll); done
  for a in LabApi UnityEngine.PhysicsModule UnityEngine.AnimationModule Pooling; do refs+=(-r:"$out"/$a.dll); done
  roslyn -target:library -unsafe+ "$d" -optimize+ -nowarn:169,649,414,219,168,1701,1702 -out:"$out"/CedModV3.dll -r:"$out"/deps/0Harmony.dll "${refs[@]}" guests/CedMod.cs "${!ced}"/FpcServerPositionDistributorPatch.cs
  roslyn -target:library -unsafe+ "$d" -optimize+ -nowarn:169,649,414,1701,1702 -out:"$out"/Exiled.Events.dll -r:"$out"/deps/0Harmony.dll "${refs[@]}" guests/Exiled.cs "${!ex}"/GhostModePatch.cs "${!ex}"/RoleSyncExtraFunctionality.cs
  for a in UnityEngine.CoreModule UnityEngine.UIModule Unity.RenderPipelines.Core.Runtime UnityEngine.PhysicsModule UnityEngine.AnimationModule Pooling Mirror CommandSystem.Core $game LabApi CedModV3 Exiled.Events; do all+=(-r:"$out"/$a.dll); done
  roslyn -target:exe "$d" -nowarn:169,649,414,219,168,1701,1702,162,8632 -out:"$out"/harness.exe "${all[@]}" run/*.cs guests/Guests.cs
}
run() { mono "$1"/harness.exe "$1"/FeatherLab.dll "$2" "${ARGS[@]}" || status=1; }
ARGS=("$@")
status=0
want() { [[ -z "${SETS:-}" || " $SETS " == *" $1 "* ]]; }
for v in 14 15; do
  refs="SL${v}_REFERENCES"
  [ -n "${!refs:-}" ] || continue
  o=out/$v
  echo "==== SCP:SL $v ===="
  if want main || want harmony; then
    rm -rf $o $o-no079 $o-notimesample $o-harmonydebug $o-harmony
    build_set $v $o "" + yes
    harness_exe $o
    if want main; then
      run $o ""
      if [ $v = 14 ]; then
        build_set $v $o-no079 "NO_079;NO_THROWN;NO_SMOOTHING;NO_SYNCINTERVAL;NO_VISION;NO_3114;NO_MAXAMMO;NO_IM;NO_UI" + no
        build_set $v $o-notimesample "NO_TIMESAMPLE" + yes
        build_set $v $o-harmonydebug "" - yes
        with_harmony $o-harmonydebug
        for x in no079 notimesample harmonydebug; do cp $o/harness.exe $o-$x/; run $o-$x $x; done
      fi
    fi
    if want harmony; then
      build_set $v $o-harmony "" + yes
      with_harmony $o-harmony
      cp $o/harness.exe $o-harmony/
      run $o-harmony harmony
    fi
  fi
  if want guests && [ -n "${HARMONY:-}" ]; then
    rm -rf $o-guests
    build_set $v $o-guests "GUESTS" + yes
    guests $v $o-guests
    run $o-guests guests
  fi
done
exit $status
