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
$startup = [Environment]::GetFolderPath("Startup")
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startup "Elevate Print Client.lnk"))
$shortcut.TargetPath = Join-Path $install $exeName
$shortcut.WorkingDirectory = $install
$shortcut.Save()
Write-Host "Installed. Open Elevate Print Client from Start to resume printing."
