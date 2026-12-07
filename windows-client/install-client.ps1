param([Parameter(Mandatory = $true)][string]$PublishDirectory)
$ErrorActionPreference = "Stop"
$exeName = "Elevate.PrintClient.exe"
$source = Join-Path $PublishDirectory $exeName
if (-not (Test-Path $source)) { throw "Windows client executable not found: $source. Run build-win-client.ps1 first." }
$process = Get-Process -Name "Elevate.PrintClient" -ErrorAction SilentlyContinue
if ($process) { $process | Stop-Process -Force; Start-Sleep -Milliseconds 500 }
$install = Join-Path $env:ProgramFiles "Elevate Print Client"
New-Item -ItemType Directory -Force -Path $install | Out-Null
Copy-Item -Path (Join-Path $PublishDirectory "*") -Destination $install -Recurse -Force

# Reserve the loopback HTTP prefix for the signed-in Windows user so the app can
# start its local IPP listener before Windows discovers the printer queue.
$url = "http://127.0.0.1:9631/ipp/"
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$aclText = (& netsh.exe http show urlacl "url=$url" 2>&1 | Out-String)
if ($LASTEXITCODE -ne 0 -or $aclText -notmatch [regex]::Escape($user)) {
  & netsh.exe http delete urlacl "url=$url" | Out-Null
  & netsh.exe http add urlacl "url=$url" "user=$user" | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "Could not reserve the local printer connection for $user." }
}

$startup = [Environment]::GetFolderPath("Startup")
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startup "Elevate Print Client.lnk"))
$shortcut.TargetPath = Join-Path $install $exeName
$shortcut.WorkingDirectory = $install
$shortcut.Save()

$programs = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"
New-Item -ItemType Directory -Force -Path $programs | Out-Null
$startShortcut = $shell.CreateShortcut((Join-Path $programs "Elevate Print Client.lnk"))
$startShortcut.TargetPath = Join-Path $install $exeName
$startShortcut.WorkingDirectory = $install
$startShortcut.Save()
Write-Host "Installed. Elevate Print Client is available from Start and starts when you sign in."
