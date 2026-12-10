#!/usr/bin/env bash
# runtime-deps contains the OS prerequisites, but no dotnet host/SDK/runtime.
set -euo pipefail
executable=$(cd -- "$(dirname -- "${1:?executable required}")" && pwd)/$(basename -- "$1")
version=${2:?version required}
docker run --rm --network none \
  --mount "type=bind,src=$executable,dst=/bundle/elblik,readonly" \
  --env EXPECTED_VERSION="$version" \
  --entrypoint /bin/bash mcr.microsoft.com/dotnet/runtime-deps:10.0-noble -euc '
    ! command -v dotnet
    export HOME=/tmp/elblik-user XDG_DATA_HOME=/tmp/elblik-user/data ELBLIK_DATA_DIR=/tmp/elblik-user/state
    mkdir -p "$XDG_DATA_HOME"
    cd "$HOME"
    test "$(/bundle/elblik --version)" = "$EXPECTED_VERSION"
    /bundle/elblik --help | grep -q meters
    /bundle/elblik auth status --json > status.json
    grep -q "\"state\":\"not_configured\"" status.json
    code=0
    /bundle/elblik meters link 000000000000000001 --json > error.json || code=$?
    test "$code" = 2
    grep -q "\"code\":\"invalid_arguments\"" error.json
  '
