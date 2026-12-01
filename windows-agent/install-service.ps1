param(
  [Parameter(Mandatory = $true)][string]$PublishDirectory,
  [Parameter(Mandatory = $true)][string]$ApiUrl,
  [Parameter(Mandatory = $true)][string]$PrinterQueueName,
  [Parameter(Mandatory = $true)][string]$SumatraPath,
  [Parameter(Mandatory = $true)][string]$LibreOfficePath,
  [Parameter(Mandatory = $true)][string]$GhostscriptPath
)

$ErrorActionPreference = "Stop"
$serviceName = "ElevatePrintAgent"
$installDirectory = Join-Path $env:ProgramFiles "Elevate Print Agent"
$dataDirectory = Join-Path $env:ProgramData "ElevatePrintAgent"

if (-not (Test-Path $PublishDirectory)) { throw "Publish directory not found: $PublishDirectory" }
New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
Copy-Item -Path (Join-Path $PublishDirectory "*") -Destination $installDirectory -Recurse -Force

if (-not $ApiUrl.StartsWith("https://", [StringComparison]::OrdinalIgnoreCase)) { throw "ApiUrl must use HTTPS." }
New-Item -ItemType Directory -Force -Path $dataDirectory | Out-Null
icacls.exe $dataDirectory /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" /T /C | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not restrict access to the agent configuration directory." }

$secureToken = Read-Host "Print agent token" -AsSecureString
$tokenPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureToken)
try {
  $configuration = @{
    ApiUrl = $ApiUrl.TrimEnd('/')
    AgentToken = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($tokenPointer)
    PrinterQueueName = $PrinterQueueName
    SumatraPath = $SumatraPath
    LibreOfficePath = $LibreOfficePath
    GhostscriptPath = $GhostscriptPath
  } | ConvertTo-Json
  $configurationPath = Join-Path $dataDirectory "agent.json"
  Set-Content -Path $configurationPath -Value $configuration -Encoding UTF8
  $configuration = $null
}
finally {
  [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($tokenPointer)
  $secureToken.Dispose()
}

if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
  Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
  sc.exe delete $serviceName | Out-Null
  Start-Sleep -Seconds 2
}

sc.exe create $serviceName binPath= "`"$installDirectory\Elevate.PrintAgent.exe`"" start= auto DisplayName= "Elevate Print Agent" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not create the print agent service." }
sc.exe description $serviceName "Receives authenticated print jobs from Elevate and submits them to the configured local Windows printer queue." | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not set the print agent service description." }
sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not configure automatic service recovery." }
sc.exe failureflag $serviceName 1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not enable recovery for non-zero service exits." }
Start-Service $serviceName
Remove-Variable configuration -ErrorAction SilentlyContinue
Write-Host "Installed and started $serviceName. Check Event Viewer > Windows Logs > Application for agent logs."
