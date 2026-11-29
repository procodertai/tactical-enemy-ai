#!/bin/bash
# Usage: run-ml-parity.sh <model.json> <parity.json> [Unity Scripting dir]. Compiles MLTreeModel/MLFeatureEncoder + ParityHost with Unity's bundled csc and runs it on Unity's .NET 8.
set -euo pipefail
S="${3:-/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/Resources/Scripting}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$(mktemp -d)"; trap 'rm -rf "$OUT"' EXIT
DN="$S/DotNetSdk/dotnet"; RT="$(echo "$S"/DotNetSdk/shared/Microsoft.NETCore.App/*)"
{
  echo /nologo /target:exe /nostdlib+ /langversion:9 "/out:$OUT/host.dll"
  for f in "$RT"/*.dll; do case "$(basename "$f")" in System.*|mscorlib.dll|netstandard.dll|Microsoft.Win32.*) echo "\"/reference:$f\"";; esac; done
  # FromJson is never called here; the Unity DLLs only satisfy the compiler
  echo "\"/reference:$S/Managed/UnityEngine/UnityEngine.CoreModule.dll\"" "\"/reference:$S/Managed/UnityEngine/UnityEngine.JSONSerializeModule.dll\""
  echo "\"$ROOT/Assets/TacticalGame/Scripts/MLData/MLTreeModel.cs\"" "\"$ROOT/Assets/TacticalGame/Scripts/MLData/MLFeatureEncoder.cs\"" "\"$ROOT/ML/tests/csharp/ParityHost.cs\""
} > "$OUT/c.rsp"
"$DN" "$S"/DotNetSdk/sdk/*/Roslyn/bincore/csc.dll "@$OUT/c.rsp" > "$OUT/log" || { cat "$OUT/log"; exit 2; }
printf '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}' > "$OUT/host.runtimeconfig.json"
cp "$S/Managed/UnityEngine/UnityEngine.CoreModule.dll" "$S/Managed/UnityEngine/UnityEngine.JSONSerializeModule.dll" "$OUT/" 2>/dev/null || true
"$DN" exec --runtimeconfig "$OUT/host.runtimeconfig.json" "$OUT/host.dll" "$1" "$2"
