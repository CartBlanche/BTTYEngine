#!/usr/bin/env bash
set -euo pipefail

# Builds a macOS installer (.pkg) from MonoPack's macOS output and, if asked, signs and notarises it.
#
# Usage: package-macos-pkg.sh <monopack-output-dir> <output.pkg> <identifier> <version> [--sign] [--notarize]
#
#   --sign      Sign the .app (Developer ID Application, hardened runtime) and the .pkg (Developer ID Installer),
#               then delete the unsigned macOS archive so it is not uploaded by mistake.
#   --notarize  As --sign, then send the .pkg to Apple, wait, and staple the ticket.
#   --check     Only check that signing (and, with --notarize, the notary profile) will work. Needs no other arguments;
#               a build script calls it before spending time building.
#
# Environment: ENTITLEMENTS (needed to sign), NOTARY_PROFILE (default savage-notary; create it with
# "xcrun notarytool store-credentials"), SIGN_APP_IDENTITY and SIGN_PKG_IDENTITY (default: the keychain's
# Developer ID certificates that expire last), PKG_INSTALL_LOCATION (default /Applications), KEEP_MACOS_ARCHIVE=1 to
# keep the unsigned archive, BUNDLE_NAME to rename the .app (e.g. "My Game", which is what Finder shows), ITCH_MANIFEST
# (an .itch.toml) to also make, when notarising, a zip of the stapled .app for the itch app. No names, passwords or team ids belong in this file.

ENTITLEMENTS="${ENTITLEMENTS:-}"
NOTARY_PROFILE="${NOTARY_PROFILE:-savage-notary}"
INSTALL_LOCATION="${PKG_INSTALL_LOCATION:-/Applications}"
KEEP_MACOS_ARCHIVE="${KEEP_MACOS_ARCHIVE:-0}"
SIGN_APP_IDENTITY="${SIGN_APP_IDENTITY:-}"
SIGN_PKG_IDENTITY="${SIGN_PKG_IDENTITY:-}"

SIGN=0
NOTARIZE=0
CHECK=0
ARGS=()
for arg in "$@"; do
  case "${arg}" in
    --sign) SIGN=1 ;;
    --notarize) SIGN=1; NOTARIZE=1 ;;
    --check) CHECK=1 ;;
    *) ARGS+=("${arg}") ;;
  esac
done

fail() { echo "$*" >&2; exit 1; }

# The SHA-1 hash of the valid "$1" certificate that expires last: a renewed certificate has the same name as the
# one it replaces, so a name alone could pick the old one, or be refused as ambiguous.
find_identity() {
  local hash end epoch best="" best_epoch=0
  for hash in $(security find-identity -v | awk -v kind="\"$1:" 'index($0, kind) { print $2 }'); do
    end="$(security find-certificate -a -c "$1" -Z -p |
      awk -v hash="${hash}" '/^SHA-1 hash:/ { on = ($3 == hash) } on && /BEGIN CERT/ { pem = 1 } pem { print } /END CERT/ { pem = 0 }' |
      openssl x509 -noout -enddate | cut -d= -f2)"
    epoch="$(LC_ALL=C date -j -u -f "%b %e %T %Y %Z" "${end}" +%s)"
    if (( epoch > best_epoch )); then best="${hash}"; best_epoch="${epoch}"; fi
  done
  echo "${best}"
}

check_signing() {
  [[ -f "${ENTITLEMENTS}" ]] || fail "Set ENTITLEMENTS to the hardened runtime entitlements file (not found: '${ENTITLEMENTS}')"
  [[ -n "${SIGN_APP_IDENTITY}" ]] || SIGN_APP_IDENTITY="$(find_identity 'Developer ID Application')"
  [[ -n "${SIGN_PKG_IDENTITY}" ]] || SIGN_PKG_IDENTITY="$(find_identity 'Developer ID Installer')"
  [[ -n "${SIGN_APP_IDENTITY}" && -n "${SIGN_PKG_IDENTITY}" ]] ||
    fail "Could not find both a Developer ID Application and a Developer ID Installer identity (security find-identity -v)."
  if [[ "${NOTARIZE}" -eq 1 ]]; then
    xcrun notarytool history --keychain-profile "${NOTARY_PROFILE}" >/dev/null 2>&1 ||
      fail "Notary profile '${NOTARY_PROFILE}' is not working. Create it with:
  xcrun notarytool store-credentials \"${NOTARY_PROFILE}\" --apple-id <id> --team-id <team>"
  fi
}

if [[ "${CHECK}" -eq 1 ]]; then
  SIGN=1
  check_signing
  exit 0
fi

[[ ${#ARGS[@]} -eq 4 ]] || fail "Usage: package-macos-pkg.sh <monopack-output-dir> <output.pkg> <identifier> <version> [--sign] [--notarize]"
OUT_DIR="${ARGS[0]}"
PKG_PATH="${ARGS[1]}"
IDENTIFIER="${ARGS[2]}"
VERSION="${ARGS[3]}"
for cmd in pkgbuild ditto tar mktemp find; do command -v "${cmd}" >/dev/null || fail "Required command not found: ${cmd}"; done
[[ "${SIGN}" -eq 0 ]] || check_signing

TEMP_DIR="$(mktemp -d)"
trap 'rm -rf "${TEMP_DIR}"' EXIT

# MonoPack leaves the universal .app as a folder or only inside the macOS archive; find it in either.
app="$(find "${OUT_DIR}" -type d -name "*.app" | head -n 1)"
if [[ -z "${app}" ]]; then
  archive="$(find "${OUT_DIR}" -type f \( -name "*osx*" -o -name "*universal*" -o -name "*macos*" \) \( -name "*.zip" -o -name "*.tar.gz" \) | head -n 1)"
  [[ -n "${archive}" ]] || fail "No macOS .app or archive in ${OUT_DIR}"
  mkdir "${TEMP_DIR}/archive"
  if [[ "${archive}" == *.zip ]]; then ditto -x -k "${archive}" "${TEMP_DIR}/archive"; else tar -xzf "${archive}" -C "${TEMP_DIR}/archive"; fi
  app="$(find "${TEMP_DIR}/archive" -type d -name "*.app" | head -n 1)"
  [[ -n "${app}" ]] || fail "No .app inside ${archive}"
fi

# Finder shows the bundle's file name, whatever its Info.plist says. Renaming it does not touch the signature.
if [[ -n "${BUNDLE_NAME:-}" && "$(basename "${app}")" != "${BUNDLE_NAME}.app" ]]; then
  renamed="$(dirname "${app}")/${BUNDLE_NAME}.app"
  rm -rf "${renamed}"
  mv "${app}" "${renamed}"
  app="${renamed}"
fi

# the installer makes root the owner, so a file only its owner can read could not be read by the player
chmod -R u+rwX,go+rX "${app}"

# codesign takes everything in Contents/MacOS for code and refuses a bundle with other files there. Debug symbols and
# the itch manifest (no use inside the .app) are dropped; anything else moves to Resources and leaves a link behind,
# so a game that reads it from beside its program still finds it.
tidy_app() {
  local macos="$1/Contents/MacOS" file rel up
  find "${macos}" -type f \( -name "*.pdb" -o -name ".itch.toml" \) -delete
  while IFS= read -r file; do
    file -b "${file}" | grep -q "Mach-O" && continue
    rel="${file#"${macos}/"}"
    up="$(sed 's:[^/]*/:../:g; s:[^/]*$::' <<<"${rel}")"
    mkdir -p "$1/Contents/Resources/$(dirname "${rel}")"
    if [[ ! -e "$1/Contents/Resources/${rel}" ]]; then
      mv "${file}" "$1/Contents/Resources/${rel}"
    else
      # Usually the icon, which MonoPack puts in Resources (the one macOS shows) and a project may copy beside the
      # program too: that one stays. Anything else must be the same file in both places.
      [[ "${rel}" == *.icns ]] || cmp -s "${file}" "$1/Contents/Resources/${rel}" ||
        fail "Cannot move ${rel}: Resources has a different file of that name"
      rm "${file}"
    fi
    ln -s "../${up}Resources/${rel}" "${file}"
  done < <(find "${macos}" -type f)
}

# The libraries first. The main program is signed with the bundle, last: codesign refuses to sign it while anything
# beside it is still unsigned. The hardened runtime and a secure timestamp are what notarisation needs.
sign_app() {
  local file main
  main="$1/Contents/MacOS/$(/usr/libexec/PlistBuddy -c "Print :CFBundleExecutable" "$1/Contents/Info.plist")"
  while IFS= read -r file; do
    [[ "${file}" != "${main}" ]] || continue
    if file -b "${file}" | grep -q "Mach-O"; then
      codesign --force --options runtime --timestamp --entitlements "${ENTITLEMENTS}" --sign "${SIGN_APP_IDENTITY}" "${file}"
    fi
  done < <(find "$1/Contents" -type f)
  codesign --force --options runtime --timestamp --entitlements "${ENTITLEMENTS}" --sign "${SIGN_APP_IDENTITY}" "$1"
  codesign --verify --deep --strict --verbose=2 "$1"
}

sign_args=()
if [[ "${SIGN}" -eq 1 ]]; then
  echo "Signing ${app}"
  tidy_app "${app}"
  sign_app "${app}"
  sign_args=(--sign "${SIGN_PKG_IDENTITY}")
fi

# Left to itself the installer "relocates": it updates any copy of the app it knows of, wherever that is, instead of
# installing into /Applications. A component list turns that off, and pkgbuild takes one only with a root folder.
mkdir -p "$(dirname "${PKG_PATH}")"
ditto "${app}" "${TEMP_DIR}/root/$(basename "${app}")"
pkgbuild --analyze --root "${TEMP_DIR}/root" "${TEMP_DIR}/components.plist"
/usr/libexec/PlistBuddy -c "Set :0:BundleIsRelocatable false" "${TEMP_DIR}/components.plist"
pkgbuild --root "${TEMP_DIR}/root" --component-plist "${TEMP_DIR}/components.plist" --install-location "${INSTALL_LOCATION}" \
  --identifier "${IDENTIFIER}" --version "${VERSION}" ${sign_args[@]+"${sign_args[@]}"} "${PKG_PATH}"

if [[ "${NOTARIZE}" -eq 1 ]]; then
  echo "Sending ${PKG_PATH} to Apple (this can take a few minutes)"
  output="$(xcrun notarytool submit "${PKG_PATH}" --keychain-profile "${NOTARY_PROFILE}" --wait 2>&1)" || true
  echo "${output}"
  if ! grep -q "status: Accepted" <<<"${output}"; then
    id="$(sed -n 's/^ *id: *//p' <<<"${output}" | head -n 1)"
    fail "Notarisation was not accepted. See why with: xcrun notarytool log ${id} --keychain-profile ${NOTARY_PROFILE}"
  fi
  xcrun stapler staple "${PKG_PATH}"
  spctl -a -vv -t install "${PKG_PATH}" || true
fi

if [[ "${SIGN}" -eq 1 ]]; then
  [[ "${KEEP_MACOS_ARCHIVE}" -eq 1 ]] || find "${OUT_DIR}" -maxdepth 1 -type f \( -name "*osx*" -o -name "*universal*" -o -name "*macos*" \) \( -name "*.zip" -o -name "*.tar.gz" \) -delete
  [[ "${NOTARIZE}" -eq 1 ]] || echo "The pkg is signed but not notarised (use --notarize for a release)"
fi
# The itch app cannot run an installer, so it gets the app itself, with Apple's ticket stapled to it, and the manifest.
# Made after the clean-up above, which would take it for an unsigned archive.
if [[ "${NOTARIZE}" -eq 1 && -n "${ITCH_MANIFEST:-}" ]]; then
  itch_zip="${PKG_PATH%.pkg}-itch.zip"
  mkdir "${TEMP_DIR}/itch"
  ditto "${app}" "${TEMP_DIR}/itch/$(basename "${app}")"
  xcrun stapler staple "${TEMP_DIR}/itch/$(basename "${app}")"
  cp "${ITCH_MANIFEST}" "${TEMP_DIR}/itch/.itch.toml"
  chmod 644 "${TEMP_DIR}/itch/.itch.toml"
  ditto -c -k --norsrc "${TEMP_DIR}/itch" "${itch_zip}"
  echo "Wrote ${itch_zip}"
fi
echo "Wrote ${PKG_PATH}"
