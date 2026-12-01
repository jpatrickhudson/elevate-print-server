#!/bin/bash
set -euo pipefail

PPD="$1"
NAME="HP_Color_LaserJet_Enterprise_5700"
URI="ipp://127.0.0.1:9631/ipp/print"

lpadmin -x "$NAME" 2>/dev/null || true
lpadmin -p "$NAME" -E -v "$URI" -P "$PPD" -D "HP Color LaserJet Enterprise 5700" -o printer-is-shared=false
cupsenable "$NAME"
accept "$NAME"
echo "Installed HP Color LaserJet Enterprise 5700"
