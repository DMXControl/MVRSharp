#!/usr/bin/env bash
# Downloads the official MVR schema into MVRSharp.Tests/TestData/External (git-ignored). It is not committed because it
# comes without a license. Tests that need it are skipped when it is missing.
set -euo pipefail
target="$(cd "$(dirname "$0")/.." && pwd)/MVRSharp.Tests/TestData/External"
mkdir -p "$target"
curl -fsSL -o "$target/mvr.xsd" "https://raw.githubusercontent.com/mvrdevelopment/tools/main/mvr.xsd"
echo "Done: $target"
