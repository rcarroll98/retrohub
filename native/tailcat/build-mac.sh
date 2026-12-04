#!/bin/sh
set -eu
cd "$(dirname "$0")"
mkdir -p ../build/tailcat
# Run on the target Mac. Go and clang choose that Mac's architecture.
CGO_ENABLED=1 go build -p 4 -buildmode=c-shared -ldflags='-s -w' -o ../build/tailcat/libretrohub_tailcat.dylib .
