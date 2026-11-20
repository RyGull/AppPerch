#!/usr/bin/env bash
# Prints the CHANGELOG.md section for the given version (without its heading).
set -euo pipefail
version="${1:?usage: release-notes.sh <version>}"
awk -v v="$version" '
  /^## \[/ { if (found) exit; found = index($0, "## [" v "]") == 1; next }
  found { print }
' "$(dirname "$0")/../CHANGELOG.md" | sed -e '/./,$!d'
