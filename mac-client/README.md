# Mac client

The universal app supports Apple silicon and Intel Macs running macOS 13 or later. Its Overview, Print Jobs, Printer Settings, and Account pages show queue status and recent jobs, allow reprinting retained jobs, and save starting printer values. It keeps a local IPP service available while signed in and adds **HP Color LaserJet Enterprise 5700** to the normal print dialog. macOS renders app documents to PDF before sending them to the queue; each job's settings can still be changed in that dialog.

## Install

1. Unzip `Elevate-Print-Server-macOS.zip` and move **Elevate Print Server.app** into **Applications** before opening it.
2. If macOS blocks this internally built, ad-hoc signed app, Control-click it in Applications, choose **Open**, then confirm once.
3. Enter `https://elevate-print-server-test.elevatesocial.workers.dev` in the server field.
4. Create an account using the private setup code, then sign in with that email and password.
5. Choose **Add HP 5700 to this Mac** and approve the macOS administrator prompt. This installs a local-only printer queue and starts the client at sign-in.
6. In any app's system print dialog, select **HP Color LaserJet Enterprise 5700**.

The menu bar item **Elevate Print** opens the client. Keep it running while printing. The queue uses a local IPP listener on `127.0.0.1`; it does not publish the user's queue to the network.

## Build

From macOS, run `bash build-mac-client.sh`. The script creates a universal Apple silicon/Intel app bundle and zip in `dist/`. This development build is ad-hoc signed; organization-wide distribution should use the organization's Apple Developer ID and notarization.
