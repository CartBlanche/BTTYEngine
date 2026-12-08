#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DESKTOP_PROJECT="${PROJECT_PATH:-${ROOT_DIR}/VoxelShooter/Desktop/VoxelShooter.csproj}"
ANDROID_PROJECT="${ANDROID_PROJECT:-${ROOT_DIR}/VoxelShooter/Android/VoxelShooter.csproj}"
APP_NAME="${APP_NAME:-VoxelShooter}"
CONFIGURATION="${CONFIGURATION:-Release}"
PKG_IDENTIFIER="${PKG_IDENTIFIER:-com.softsavage.voxelshooter}"
PKG_INSTALL_LOCATION="${PKG_INSTALL_LOCATION:-/Applications}"
DESKTOP_RIDS="${DESKTOP_RIDS:-win-x64,linux-x64,osx-x64,osx-arm64}"
ANDROID_FRAMEWORK="${ANDROID_FRAMEWORK:-net10.0-android}"

BUILD_NUMBER="${BUILD_NUMBER:-$(date +%Y%m%d%H%M%S)}"
PKG_VERSION="${PKG_VERSION:-${BUILD_NUMBER}}"
ARTIFACTS_ROOT="${ROOT_DIR}/artifacts"
DESKTOP_NAME="$(basename "${DESKTOP_PROJECT}" .csproj)"
DESKTOP_OUT_DIR="${DESKTOP_OUT_DIR:-${ARTIFACTS_ROOT}/${DESKTOP_NAME}.${BUILD_NUMBER}}"
ANDROID_OUT_DIR="${ANDROID_OUT_DIR:-${ARTIFACTS_ROOT}/Android.${BUILD_NUMBER}}"

SKIP_PKG=0
SKIP_DESKTOP=0
SKIP_ANDROID=0

usage() {
  cat <<'EOF'
Usage: build-macos-desktop-android.sh [options]

Options:
  --build-number <value>    Build number suffix for artifact folder.
  --configuration <value>   Build configuration. Default: Release
  --desktop-rids <value>    MonoPack RIDs list. Default: win-x64,linux-x64,osx-x64,osx-arm64
  --skip-pkg                Skip macOS .pkg creation after building the .app bundle.
  --skip-desktop            Skip desktop packaging (MonoPack).
  --skip-android            Skip Android publish.
  --sign                     Sign the macOS .app and .pkg with the Developer ID certificates.
  --notarize                 As --sign, then have Apple notarise the .pkg and staple the ticket.
  --help                    Show this help text.

Environment overrides:
  PROJECT_PATH (desktop), ANDROID_PROJECT, APP_NAME, CONFIGURATION,
  PKG_IDENTIFIER, PKG_VERSION, PKG_INSTALL_LOCATION,
  DESKTOP_RIDS, ANDROID_FRAMEWORK,
  BUILD_NUMBER, DESKTOP_OUT_DIR, ANDROID_OUT_DIR

Examples:
  ./build-macos-desktop-android.sh
  BUILD_NUMBER=42 ./build-macos-desktop-android.sh
  ./build-macos-desktop-android.sh --desktop-rids "win-x64,linux-x64,osx-x64,osx-arm64"
  ./build-macos-desktop-android.sh --skip-android
EOF
}

SIGN_ARGS=()
PKG_SCRIPT="${ROOT_DIR}/Tools/package-macos-pkg.sh"
export ENTITLEMENTS="${ENTITLEMENTS:-${ROOT_DIR}/VoxelShooter/Desktop/Entitlements.plist}"

# the .app name Finder shows, and the manifest that tells the itch app what to launch
export BUNDLE_NAME="${BUNDLE_NAME:-VoxelShooter}"
export ITCH_MANIFEST="${ROOT_DIR}/.itch.toml"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --build-number)
      BUILD_NUMBER="$2"
      shift 2
      ;;
    --configuration)
      CONFIGURATION="$2"
      shift 2
      ;;
    --desktop-rids)
      DESKTOP_RIDS="$2"
      shift 2
      ;;
    --skip-pkg)
      SKIP_PKG=1
      shift
      ;;
    --skip-desktop)
      SKIP_DESKTOP=1
      shift
      ;;
    --skip-android)
      SKIP_ANDROID=1
      shift
      ;;
    --sign)
      SIGN_ARGS=(--sign)
      shift
      ;;
    --notarize)
      SIGN_ARGS=(--notarize)
      shift
      ;;
    --help|-h)
      usage
      exit 0
      ;;
    *)
      echo "Unknown argument: $1" >&2
      usage
      exit 1
      ;;
  esac
done

DESKTOP_PROJECT_DIR="$(dirname "${DESKTOP_PROJECT}")"
DESKTOP_INFO_PLIST="${DESKTOP_INFO_PLIST:-${DESKTOP_PROJECT_DIR}/Info.plist}"
DESKTOP_ICON="${DESKTOP_ICON:-${DESKTOP_PROJECT_DIR}/${APP_NAME}.icns}"

log() {
  printf '\n[%s] %s\n' "$(date +%H:%M:%S)" "$*"
}

require_cmd() {
  local cmd="$1"
  if ! command -v "${cmd}" >/dev/null 2>&1; then
    echo "Required command not found: ${cmd}" >&2
    exit 1
  fi
}

install_monopack_if_missing() {
  if command -v monopack >/dev/null 2>&1; then
    return
  fi

  log "MonoPack not found. Installing as a global dotnet tool..."
  dotnet tool install --global MonoPack

  if [[ ":${PATH}:" != *":${HOME}/.dotnet/tools:"* ]]; then
    export PATH="${HOME}/.dotnet/tools:${PATH}"
  fi

  if ! command -v monopack >/dev/null 2>&1; then
    echo "MonoPack installed but not in PATH. Add ${HOME}/.dotnet/tools to PATH and rerun." >&2
    exit 1
  fi
}

publish_android_release() {
  if [[ ! -f "${ANDROID_PROJECT}" ]]; then
    echo "Android project not found: ${ANDROID_PROJECT}" >&2
    exit 1
  fi

  mkdir -p "${ANDROID_OUT_DIR}"

  log "Publishing Android release binaries"
  log "Project: ${ANDROID_PROJECT}"
  log "Framework: ${ANDROID_FRAMEWORK}"
  log "Output: ${ANDROID_OUT_DIR}"

  dotnet publish "${ANDROID_PROJECT}" \
    -c "${CONFIGURATION}" \
    -f "${ANDROID_FRAMEWORK}" \
    -o "${ANDROID_OUT_DIR}" \
    -p:AndroidKeyStore=False

  # the signed files are stamped 1981 (reproducible zip), so give them the build time
  find "${ANDROID_OUT_DIR}" \( -name "*.apk" -o -name "*.aab" \) -exec touch {} +

  log "Android artifacts generated"
  find "${ANDROID_OUT_DIR}" -type f \( -name "*.apk" -o -name "*.aab" -o -name "*.dll" \) | sort || true
}

package_desktop() {
  if [[ ! -f "${DESKTOP_PROJECT}" ]]; then
    echo "Desktop project not found: ${DESKTOP_PROJECT}" >&2
    exit 1
  fi
  if [[ ! -f "${DESKTOP_INFO_PLIST}" ]]; then
    echo "Info.plist required for MonoPack was not found: ${DESKTOP_INFO_PLIST}" >&2
    exit 1
  fi

  mkdir -p "${DESKTOP_OUT_DIR}"

  log "Packaging Desktop bundles with MonoPack"
  log "Project: ${DESKTOP_PROJECT}"
  log "RIDs: ${DESKTOP_RIDS}"
  log "Configuration: ${CONFIGURATION}"
  log "Output: ${DESKTOP_OUT_DIR}"

  local common_args
  common_args=(
    -p "${DESKTOP_PROJECT}"
    -o "${DESKTOP_OUT_DIR}"
    -rids "${DESKTOP_RIDS}"
    -i "${DESKTOP_INFO_PLIST}"
    -v
    --macos-universal
    --publish-args "-p:Configuration=${CONFIGURATION} -p:PublishSingleFile=true"
  )

  if [[ -f "${DESKTOP_ICON}" ]]; then
    log "Using icon: ${DESKTOP_ICON}"
    monopack "${common_args[@]}" -c "${DESKTOP_ICON}"
  else
    log "No macOS icon found at ${DESKTOP_ICON}; packaging without custom icon"
    monopack "${common_args[@]}"
  fi

  "${ROOT_DIR}/Tools/add-itch-manifest.sh" "${DESKTOP_OUT_DIR}" "${ITCH_MANIFEST}"

  log "Desktop artifacts generated"
  find "${DESKTOP_OUT_DIR}" -type f \( -name "*.zip" -o -name "*.tar.gz" \) | sort || true

  if [[ "${SKIP_PKG}" -eq 0 ]]; then
    export PKG_INSTALL_LOCATION
    "${PKG_SCRIPT}" "${DESKTOP_OUT_DIR}" "${DESKTOP_OUT_DIR}/${APP_NAME}-macos-${BUILD_NUMBER}.pkg" "${PKG_IDENTIFIER}" "${PKG_VERSION}" ${SIGN_ARGS[@]+"${SIGN_ARGS[@]}"}
  else
    log "Skipping macOS pkg creation"
  fi
}

main() {
  require_cmd dotnet
  require_cmd bash
  require_cmd find
  require_cmd head
  require_cmd mktemp
  require_cmd tar
  require_cmd ditto
  require_cmd sort
  require_cmd mkdir

  if [[ "${SKIP_DESKTOP}" -eq 0 && "${SKIP_PKG}" -eq 0 ]]; then
    require_cmd pkgbuild
  fi

  mkdir -p "${ARTIFACTS_ROOT}"

  if [[ "${SKIP_DESKTOP}" -eq 0 ]]; then
    if [[ ${#SIGN_ARGS[@]} -gt 0 ]]; then
      if [[ "${SKIP_PKG}" -eq 1 ]]; then echo "--sign and --notarize need the .pkg step" >&2; exit 1; fi
      # fail now, not after the builds, if signing cannot work
      "${PKG_SCRIPT}" "${SIGN_ARGS[@]}" --check
    fi
    install_monopack_if_missing
    package_desktop
  else
    log "Skipping Desktop packaging"
  fi

  if [[ "${SKIP_ANDROID}" -eq 0 ]]; then
    publish_android_release
  else
    log "Skipping Android publish"
  fi

  log "Build complete"
  log "Artifacts root: ${ARTIFACTS_ROOT}"
}

main
