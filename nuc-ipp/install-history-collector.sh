#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 1 ]]; then
  echo "Usage: sudo ./install-history-collector.sh <test-or-production-api-url>" >&2
  exit 2
fi

api_url="$1"
source_dir="$(cd -- "$(dirname -- "$0")" && pwd)"
read -r -s -p "Enter the Cloudflare PRINT_AGENT_TOKEN: " agent_token
printf '\n'
if [[ -z "$agent_token" ]]; then
  echo "The agent token is required." >&2
  exit 1
fi

install -d -m 0700 /etc/elevate-print-history /var/lib/elevate-print-history /opt/elevate-print-history
install -m 0750 "$source_dir/collector.py" /opt/elevate-print-history/collector.py
install -m 0644 "$source_dir/elevate-print-history.service" /etc/systemd/system/elevate-print-history.service
PRINT_AGENT_TOKEN="$agent_token" python3 - "$api_url" <<'PY'
import json
import os
import sys
from pathlib import Path

path = Path("/etc/elevate-print-history/config.json")
path.write_text(json.dumps({
    "api_url": sys.argv[1],
    "agent_token": os.environ.pop("PRINT_AGENT_TOKEN"),
}), encoding="utf-8")
path.chmod(0o600)
PY
unset agent_token
systemctl daemon-reload
systemctl enable --now elevate-print-history.service
echo "Print history collector installed. The token is stored in /etc/elevate-print-history/config.json with root-only permissions."
