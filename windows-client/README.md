# Windows Print Client

The Windows client is a per-user tray app. It signs in to the Print Server once, keeps its bearer session protected with Windows DPAPI, and runs a loopback-only IPP endpoint. The installer adds the HP queue using the Microsoft IPP Class Driver; print jobs then follow the normal Windows print dialog into the Cloudflare job queue for pickup by the NUC agent.

The app is designed for one signed-in Windows user per workstation. It must run in the user's session for the local queue to submit jobs. Install with an administrator account once, then sign in with the staff member's Print Server account. Do not expose the local IPP listener beyond the computer.

Build the Windows installer package on Windows with `./build-win-client.ps1`, then run `./install-client.ps1 -PublishDirectory ./publish` from an elevated PowerShell window. The signed-in user should open **Elevate Print Client**, sign in, and choose **Add HP 5700 to this PC**. The tray app starts automatically at that user's next sign-in.

The local listener is restricted to loopback and its HTTP URL reservation is assigned to the signed-in Windows user. Windows IPP Class Driver format negotiation and print settings still require a real test on Windows 11 before team rollout.
