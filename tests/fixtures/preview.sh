#!/usr/bin/env bash
# Lossless PNG encoding of the same Gray8 buffers used by the tests.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p ../../docs/cases
preview() {
    gzip -dc "$1.gray.gz" | convert -size "$2" -depth 8 gray:- -strip "../../docs/cases/$1.png"
}
preview recorded2 240x244
preview recorded6 240x88
preview recorded8 240x244
preview recorded14 240x88
preview strong 300x175
preview aunt 300x175
preview xiaoman 300x175
preview village 300x110
preview lawn 240x88
preview fisher 320x240
preview fisherHover 300x175
preview costumes 320x320
# Size 18, Regular, with @. Record 40 of the 70 test rows, zero-based.
gzip -dc remaining.gray.gz | { dd bs=10240 iflag=fullblock skip=40 count=1 status=none; cat >/dev/null; } |
    convert -size 256x40 -depth 8 gray:- -strip ../../docs/cases/remaining.png
preview director 300x110
preview dotted 300x110
