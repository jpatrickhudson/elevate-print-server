#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 2 ]]; then
  echo "Usage: sudo ./setup-cups.sh <printer-ip> <queue-name>" >&2
  exit 2
fi

printer_ip="$1"
queue_name="$2"
printer_uri="ipp://${printer_ip}/ipp/print"
config_source="$(cd -- "$(dirname -- "$0")" && pwd)/cupsd.conf"

if [[ ! -f "$config_source" ]]; then
  echo "Missing cupsd.conf next to this script." >&2
  exit 1
fi

apt-get update
DEBIAN_FRONTEND=noninteractive apt-get install -y cups cups-client cups-ipp-utils python3-cups
install -m 0644 "$config_source" /etc/cups/cupsd.conf
systemctl enable --now cups
systemctl restart cups

lpadmin -x "$queue_name" 2>/dev/null || true
lpadmin -p "$queue_name" -E -v "$printer_uri" -m everywhere -o printer-is-shared=true
cupsenable "$queue_name"
cupsaccept "$queue_name"

echo "IPP queue is configured: ipp://<NUC-LAN-IP>:631/printers/${queue_name}"
echo "Printer target: ${printer_uri}"
echo "This queue is intended for the office LAN only. Do not expose TCP 631 to the internet."
