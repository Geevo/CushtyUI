#!/usr/bin/env bash
# Fetches the pinned test data into tests/corpus/data (ignored by git). Safe to run again.
# Another place: fetch.sh <dir>, and CUSHTY_CORPUS=<dir> for the tests.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/pins.sh"
data="${1:-$here/data}"
mkdir -p "$data"

fetch_zip() { # name url sha256
  local dir="$data/$1" zip="$data/$1.zip"
  if [ -f "$dir/.sha256" ] && [ "$(cat "$dir/.sha256")" = "$3" ]; then
    return
  fi
  curl --fail --silent --show-error --location --output "$zip" "$2"
  echo "$3  $zip" | sha256sum --check --quiet
  rm -rf "$dir"
  mkdir -p "$dir"
  unzip -q "$zip" -d "$dir"
  rm "$zip"
  echo "$3" > "$dir/.sha256"
}

fetch_tgz() { # name url sha256
  local dir="$data/$1" archive="$data/$1.tgz"
  if [ -f "$dir/.sha256" ] && [ "$(cat "$dir/.sha256")" = "$3" ]; then
    return
  fi
  curl --fail --silent --show-error --location --output "$archive" "$2"
  echo "$3  $archive" | sha256sum --check --quiet
  rm -rf "$dir"
  mkdir -p "$dir"
  tar --extract --gzip --file "$archive" --directory "$dir" --no-same-owner
  rm "$archive"
  echo "$3" > "$dir/.sha256"
}

fetch_zip ucd "$UCD_URL" "$UCD_SHA256"
fetch_tgz pngsuite "$PNGSUITE_URL" "$PNGSUITE_SHA256"
