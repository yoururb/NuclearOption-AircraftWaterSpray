#!/usr/bin/env bash
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
XDG_DATA_HOME="${XDG_DATA_HOME:-${HOME}/.local/share}"
XDG_CONFIG_HOME="${XDG_CONFIG_HOME:-${HOME}/.config}"

PLUGIN_ID="AircraftWaterSpray"
PLUGIN_VERSION="1.3.2"
GAME_VERSION="0.35"

discover_game_dir() {
  if [[ -n "${GAME_DIR:-}" ]]; then
    printf '%s\n' "$GAME_DIR"
    return 0
  fi

  # 1. Check NOMM config in XDG_DATA_HOME (native & Flatpak)
  local nomm_cfg
  for nomm_cfg in \
    "${XDG_DATA_HOME}/NOMM/config.json" \
    "${XDG_CONFIG_HOME}/NOMM/config.json" \
    "${HOME}/.var/app/com.app.NOMM/data/NOMM/config.json"; do
    if [[ -f "$nomm_cfg" ]] && command -v python3 >/dev/null 2>&1; then
      local parsed
      parsed="$(python3 -c '
import json, sys
try:
    with open(sys.argv[1], "r", encoding="utf-8") as f:
        p = json.load(f).get("gamePath", "")
    if p:
        print(p)
except Exception:
    pass
' "$nomm_cfg" 2>/dev/null || true)"
      if [[ -n "$parsed" && -f "${parsed}/NuclearOption_Data/Managed/Assembly-CSharp.dll" ]]; then
        printf '%s\n' "$parsed"
        return 0
      fi
    fi
  done

  # 2. Check Steam libraryfolders.vdf under XDG_DATA_HOME / $HOME/.steam
  local vdf
  for vdf in \
    "${XDG_DATA_HOME}/Steam/steamapps/libraryfolders.vdf" \
    "${HOME}/.steam/steam/steamapps/libraryfolders.vdf" \
    "${HOME}/.steam/root/steamapps/libraryfolders.vdf"; do
    if [[ -f "$vdf" ]]; then
      local lib_path
      while IFS= read -r lib_path; do
        local candidate="${lib_path}/steamapps/common/Nuclear Option"
        if [[ -f "${candidate}/NuclearOption_Data/Managed/Assembly-CSharp.dll" ]]; then
          printf '%s\n' "$candidate"
          return 0
        fi
      done < <(sed -n 's/^[[:space:]]*"path"[[:space:]]*"\([^"]*\)".*/\1/p' "$vdf")
    fi
  done

  # 3. Direct XDG Steam fallback
  local direct
  for direct in \
    "${XDG_DATA_HOME}/Steam/steamapps/common/Nuclear Option" \
    "${HOME}/.steam/steam/steamapps/common/Nuclear Option"; do
    if [[ -f "${direct}/NuclearOption_Data/Managed/Assembly-CSharp.dll" ]]; then
      printf '%s\n' "$direct"
      return 0
    fi
  done

  return 1
}

if [[ -z "${MANAGED_DIR:-}" || -z "${BEPINEX_CORE:-}" ]]; then
  GAME_DIR="$(discover_game_dir || true)"
  if [[ -z "${GAME_DIR:-}" ]]; then
    echo "Error: Could not auto-detect Nuclear Option installation." >&2
    echo "Set GAME_DIR=\"/path/to/Nuclear Option\" (or MANAGED_DIR and BEPINEX_CORE) and retry." >&2
    exit 1
  fi
  MANAGED_DIR="${MANAGED_DIR:-$GAME_DIR/NuclearOption_Data/Managed}"
  BEPINEX_CORE="${BEPINEX_CORE:-$GAME_DIR/BepInEx/core}"
fi

if [[ ! -f "${MANAGED_DIR}/Assembly-CSharp.dll" ]]; then
  echo "Error: Assembly-CSharp.dll not found in MANAGED_DIR='${MANAGED_DIR}'." >&2
  exit 1
fi
if [[ ! -f "${BEPINEX_CORE}/BepInEx.dll" ]]; then
  echo "Error: BepInEx.dll not found in BEPINEX_CORE='${BEPINEX_CORE}'." >&2
  exit 1
fi

OUT_DIR="${OUT_DIR:-$PROJECT_DIR/dist}"
OUT_DLL="${OUT_DIR}/${PLUGIN_ID}.dll"
mkdir -p "$OUT_DIR"

compile_with_mcs() {
  local compiler_cmd=("$@")
  "${compiler_cmd[@]}" \
    -target:library \
    -optimize+ \
    -nostdlib \
    -noconfig \
    -r:"${MANAGED_DIR}/mscorlib.dll" \
    -r:"${MANAGED_DIR}/netstandard.dll" \
    -r:"${MANAGED_DIR}/System.dll" \
    -r:"${MANAGED_DIR}/System.Core.dll" \
    -r:"${MANAGED_DIR}/UnityEngine.dll" \
    -r:"${MANAGED_DIR}/UnityEngine.AudioModule.dll" \
    -r:"${MANAGED_DIR}/UnityEngine.CoreModule.dll" \
    -r:"${MANAGED_DIR}/UnityEngine.InputLegacyModule.dll" \
    -r:"${MANAGED_DIR}/UnityEngine.ParticleSystemModule.dll" \
    -r:"${MANAGED_DIR}/UnityEngine.PhysicsModule.dll" \
    -r:"${MANAGED_DIR}/Mirage.dll" \
    -r:"${MANAGED_DIR}/Assembly-CSharp.dll" \
    -r:"${BEPINEX_CORE}/BepInEx.dll" \
    -r:"${BEPINEX_CORE}/0Harmony.dll" \
    -out:"${OUT_DLL}" \
    "${PROJECT_DIR}/AircraftWaterSprayPlugin.cs"
}

if [[ -n "${MCS_EXE:-}" ]]; then
  compile_with_mcs env WINEDEBUG=-all wine "$MCS_EXE"
elif command -v mcs >/dev/null 2>&1; then
  compile_with_mcs mcs
elif command -v dotnet >/dev/null 2>&1; then
  dotnet build "${PROJECT_DIR}/AircraftWaterSpray.csproj" \
    -c Release \
    -p:ManagedDir="${MANAGED_DIR}" \
    -p:BepInExCoreDir="${BEPINEX_CORE}" \
    -o "${OUT_DIR}"
else
  WINEPREFIX_DIR="${WINEPREFIX:-${HOME}/.wine}"
  DEFAULT_WINE_MCS="${WINEPREFIX_DIR}/drive_c/windows/mono/mono-2.0/lib/mono/4.5/mcs.exe"
  if [[ -f "$DEFAULT_WINE_MCS" ]] && command -v wine >/dev/null 2>&1; then
    compile_with_mcs env WINEDEBUG=-all wine "$DEFAULT_WINE_MCS"
  else
    echo "Error: No C# compiler found. Install dotnet SDK, mono (mcs), or Wine Mono (or set MCS_EXE)." >&2
    exit 1
  fi
fi

SHA256="$(sha256sum "$OUT_DLL" | awk '{print $1}')"
cat > "${OUT_DIR}/meta.json" <<EOF
{"id":"${PLUGIN_ID}","artifact":{"fileName":"${PLUGIN_ID}.dll","version":"${PLUGIN_VERSION}","category":"release","type":"plugin","gameVersion":"${GAME_VERSION}","downloadUrl":null,"downloadURL":null,"hash":"sha256:${SHA256}","extends":null,"dependencies":[],"incompatibilities":[]}}
EOF

OUT_ZIP="${OUT_DIR}/${PLUGIN_ID}-${PLUGIN_VERSION}.zip"
python3 -c '
import os, sys, zipfile
zip_path, dll_path, readme_path, license_path = sys.argv[1:5]
with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
    zf.write(dll_path, os.path.basename(dll_path))
    if os.path.isfile(readme_path):
        zf.write(readme_path, "README.md")
    if os.path.isfile(license_path):
        zf.write(license_path, "LICENSE")
' "$OUT_ZIP" "$OUT_DLL" "${PROJECT_DIR}/README.md" "${PROJECT_DIR}/LICENSE"

ZIP_SHA256="$(sha256sum "$OUT_ZIP" | awk '{print $1}')"

echo "Built: ${OUT_DLL}"
echo "DLL SHA256: ${SHA256}"
echo "Archive: ${OUT_ZIP}"
echo "ZIP SHA256: ${ZIP_SHA256}"
