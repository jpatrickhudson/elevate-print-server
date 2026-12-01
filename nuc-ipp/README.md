# NUC system printer queue

This is the system-wide print path for the office HP Color LaserJet Enterprise 5700. Staff print from any Windows or Mac application using the ordinary print dialog. The queue is named `HP5700` here; use a display name of `HP Color LaserJet Enterprise 5700` when installing it on clients.

## How it works

1. The NUC runs Ubuntu under WSL2 with CUPS, an IPP print server.
2. The CUPS queue forwards jobs to the HP over IPP.
3. Windows and Mac computers install that queue once. After that, applications use their normal system print dialog.
4. The NUC's history collector will send print metadata to the separate Cloudflare API. It will not upload document contents to Cloudflare.

This bypasses Windows printer sharing. It does not expose the printer service through Cloudflare or the public internet.

## NUC setup

Requirements: Windows 11 22H2 or later, WSL2, an Ubuntu distribution, and the NUC and HP on the same office network. Reserve stable LAN addresses for the NUC and printer in DHCP.

Enable WSL mirrored networking in `%UserProfile%\.wslconfig`:

```ini
[wsl2]
networkingMode=mirrored
```

Inside the Ubuntu distribution, enable systemd in `/etc/wsl.conf`:

```ini
[boot]
systemd=true
```

Restart WSL from an elevated PowerShell window with `wsl --shutdown`, then start Ubuntu again. Microsoft documents mirrored WSL networking as allowing LAN devices to connect directly to WSL; the Hyper-V firewall still controls inbound access.

Copy this folder into Ubuntu and run:

```bash
sudo ./setup-cups.sh <HP-printer-IP> HP5700
```

The script installs CUPS, creates a driverless IPP queue to the HP, and configures CUPS to accept print requests from the local subnet. It does not enable CUPS's remote administration page. Permit inbound TCP 631 to WSL only from the office subnet in Windows/Hyper-V Firewall. Keep the NUC's LAN IP stable and arrange for Ubuntu/WSL to start automatically after a Windows restart before treating this as production.

Apply the Cloudflare D1 migration `print-server-app/migrations/0003_ipp_print_history.sql` to the Print Server test database. Then install the metadata collector from this folder:

```bash
sudo ./install-history-collector.sh https://elevate-print-server-test.elevatesocial.workers.dev
```

It prompts for the existing `PRINT_AGENT_TOKEN` without displaying it, stores it in a root-only configuration file, and reports completed CUPS job metadata over HTTPS. It does not upload the document. The NUC's token must match the test Worker secret.

If the HP's IPP endpoint differs from `/ipp/print`, replace `printer_uri` in `setup-cups.sh` with the URI shown by the printer's Embedded Web Server or IPP discovery.

## Add the queue to Windows 11

On each Windows computer, go to **Settings → Bluetooth & devices → Printers & scanners → Add device → Add manually → Add a printer using an IP address or hostname**. Choose the IPP device type and enter the NUC's stable LAN address. If Windows asks for a printer driver, use **Microsoft IPP Class Driver**. Name the queue **HP Color LaserJet Enterprise 5700**.

## Add the queue to macOS

On each Mac, go to **System Settings → Printers & Scanners → Add Printer**, select the IP tab, choose IPP, and enter the queue URI:

```text
ipp://<NUC-LAN-IP>:631/printers/HP5700
```

Choose AirPrint or IPP Everywhere when offered, then name the printer **HP Color LaserJet Enterprise 5700**.

After this one-time setup, users print from any app by choosing the familiar printer in the system print dialog. No browser print portal is involved.

## Security and attribution

The initial internal setup limits printing to devices on the office subnet and does not prompt users for a password on every job. CUPS records the username and host supplied by the operating system's print client. That is useful for internal history but is not strong identity verification; require printer authentication only if verified per-user identity becomes a requirement, because it adds client credential setup and may interfere with Windows IPP printing.

Do not forward TCP 631 through the router, Cloudflare, or a public tunnel. Cloudflare is used only for metadata reporting from the NUC.

## Current limitation

The CUPS queue setup is scaffolded here. The Windows 11 NUC still needs this setup, client queues must be installed, and the Cloudflare event collector/API still need implementation before this is a working team print system.
