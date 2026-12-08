#!/usr/bin/env bash
set -euo pipefail

# Puts the itch manifest at the root of the Windows and Linux archives in a MonoPack output folder, so the itch app
# knows what to launch (MonoPack leaves dot files out). The macOS one is made by package-macos-pkg.sh.
#
# Usage: add-itch-manifest.sh <monopack-output-dir> <.itch.toml>

OUT_DIR="$(cd "${1:?monopack output directory}" && pwd)"
MANIFEST="${2:?path to .itch.toml}"
TEMP_DIR="$(mktemp -d)"
trap 'rm -rf "${TEMP_DIR}"' EXIT
cp "${MANIFEST}" "${TEMP_DIR}/.itch.toml"
chmod 644 "${TEMP_DIR}/.itch.toml"

for archive in "${OUT_DIR}"/*win*.zip "${OUT_DIR}"/*linux*.zip; do
  [[ -f "${archive}" ]] || continue
  (cd "${TEMP_DIR}" && zip -q "${archive}" .itch.toml)
  echo "Added the itch manifest to ${archive}"
done

for archive in "${OUT_DIR}"/*linux*.tar.gz "${OUT_DIR}"/*win*.tar.gz; do
  [[ -f "${archive}" ]] || continue
  rm -rf "${TEMP_DIR}/files"
  mkdir "${TEMP_DIR}/files"
  tar -xzpf "${archive}" -C "${TEMP_DIR}/files"
  cp "${TEMP_DIR}/.itch.toml" "${TEMP_DIR}/files/.itch.toml"
  # owner 0 and no names, so the archive does not carry the builder's account; COPYFILE_DISABLE stops "._" files
  COPYFILE_DISABLE=1 tar -czf "${archive}" --uid 0 --gid 0 --uname "" --gname "" -C "${TEMP_DIR}/files" .
  echo "Added the itch manifest to ${archive}"
done
