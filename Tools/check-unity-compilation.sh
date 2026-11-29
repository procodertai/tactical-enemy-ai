#!/bin/bash
# macOS twin of Tools/Check-UnityCompilation.ps1: compiles Assets/TacticalGame/**/*.cs against Unity 6000.6's managed DLLs.
set -euo pipefail
S="${1:-/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/Resources/Scripting}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/Artifacts/CompileCheck"; mkdir -p "$OUT"
RSP="$OUT/compile.rsp"
{
  echo /nologo /target:library /nostdlib+ /langversion:9
  echo "/define:UNITY_EDITOR;UNITY_EDITOR_OSX;UNITY_6000_6_OR_NEWER;UNITY_6000_0_OR_NEWER;UNITY_2023_1_OR_NEWER;UNITY_2022_2_OR_NEWER"
  echo "\"/out:$OUT/TacticalGame.CompileCheck.dll\""
  for f in "$S"/NetStandard/ref/2.1.0/*.dll "$S"/Managed/UnityEngine/*.dll; do echo "\"/reference:$f\""; done
  find "$ROOT/Assets/TacticalGame" -name '*.cs' | sed 's/.*/"&"/'
} > "$RSP"
if "$S/DotNetSdk/dotnet" "$S"/DotNetSdk/sdk/*/Roslyn/bincore/csc.dll "@$RSP" > "$OUT/log.txt" 2>&1; then
  echo "PASS: all game and editor C# scripts compile"
else
  grep "error" "$OUT/log.txt" | head -20; exit 1
fi
