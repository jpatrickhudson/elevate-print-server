# Test deployment: first setup

This installs the independent Print Server test environment. It does not deploy or change the Elevate agency app. Staff print from their normal Windows or Mac print dialog.

## 1. Download the installers

Open the latest successful **Build desktop print clients** run in the repository's GitHub Actions page. Download and unzip:

- `elevate-print-windows` on the NUC and each Windows workstation.
- `elevate-print-macos` on each Mac.

The Windows artifact contains the tray client, NUC service, and their install scripts. The Mac artifact contains a universal Apple silicon/Intel app.

## 2. Prepare the NUC

On the Windows 11 Pro NUC:

1. Install the HP Color LaserJet Enterprise 5700 in Windows on the NUC and confirm a direct test print from the NUC has no clipping. Keep its current stable IP address (`192.168.50.2`).
2. Extract the Windows artifact and open PowerShell **as Administrator** in its top folder.
3. Run the installer below, replacing the IP address with the printer's stable network address. The script asks for the private agent token without showing it while you type.

```powershell
.\windows-agent\install-service.ps1 `
  -PublishDirectory .\windows-agent\publish `
  -ApiUrl https://elevate-print-server-test.elevatesocial.workers.dev `
  -PrinterUri 'ipp://192.168.50.2/ipp/print'
```

The `PrinterUri` value is retained for compatibility with prior agent installs; the new agent sends jobs through the installed Windows printer queue. If its name in **Settings > Bluetooth & devices > Printers & scanners** differs from `HP Color LaserJet Enterprise 5700`, add `-PrinterName 'the exact queue name'` to the command. The service stores its token in a folder readable only by Windows Local System and Administrators and starts automatically after reboot.

## 3. Install the Windows workstation client

On each Windows PC, extract the same Windows artifact. Open PowerShell **as Administrator** in its top folder and run:

```powershell
.\windows-client\install-client.ps1 -PublishDirectory .\windows-client\publish
```

Open **Elevate Print Client** from the Start menu, enter the test server address shown in the Mac instructions, sign in, and choose **Add HP 5700 to this PC**. Approve the Windows administrator prompt. The tray app starts at the signed-in user's next login. The Microsoft IPP Class Driver is already part of Windows; this client is the only added program.

## 4. Install each Mac client

On each Mac running macOS 13 or later:

1. Unzip the Mac artifact and move **Elevate Print Server.app** to **Applications** before opening it.
2. For this internal ad-hoc signed build, Control-click the app, choose **Open**, and confirm once if Gatekeeper blocks the first launch.
3. Enter `https://elevate-print-server-test.elevatesocial.workers.dev`.
4. Create a user account with the private setup code, then sign in with that user's email and password. Share the setup code privately; it is only for account creation.
5. Choose **Add HP 5700 to this Mac** and approve the administrator prompt. The app starts in the menu bar and at the next sign-in.

## 5. Send a test job

From an ordinary app, open its system print dialog, select **HP Color LaserJet Enterprise 5700**, and print a one-page document. The NUC agent renders the PDF at 300 DPI and fits the full page inside a half-inch margin before submitting it through the Windows printer driver. Open the client’s **Print Jobs** page to view recent jobs and reprint a retained job. **Printer Settings** sets the defaults used when you open the system print dialog; you can still change settings for an individual print there. Job files are retained for up to 30 days for reprints. **Submitted** means the NUC's Windows queue accepted the job; confirm the paper actually printed at the device.

For agency dashboard display, the separate agency app needs its own release with the connector in [`elevate-integration/`](elevate-integration/README.md) and the `PRINT_SERVER_API_URL` and `PRINT_SERVER_API_TOKEN` server environment variables. Print Server user login stays local and is not shared with agency authentication.

## Current test-build limit

The Mac and Windows packages are built automatically in GitHub Actions. The Mac build is ad-hoc signed rather than notarized. Confirm the installed HP queue name and a physical test page with the office printer before staff-wide rollout.
