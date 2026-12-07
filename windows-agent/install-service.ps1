param(
  [Parameter(Mandatory = $true)][string]$PublishDirectory,
  [Parameter(Mandatory = $true)][string]$ApiUrl,
  [Parameter(Mandatory = $true)][string]$PrinterUri,
  [string]$PrinterName = "HP Color LaserJet Enterprise 5700"
)

$ErrorActionPreference = "Stop"
$serviceName = "ElevatePrintAgent"
$installDirectory = Join-Path $env:ProgramFiles "Elevate Print Agent"
$dataDirectory = Join-Path $env:ProgramData "ElevatePrintAgent"

if (-not (Test-Path $PublishDirectory)) { throw "Publish directory not found: $PublishDirectory" }
if (-not $ApiUrl.StartsWith("https://", [StringComparison]::OrdinalIgnoreCase)) { throw "ApiUrl must use HTTPS." }
New-Item -ItemType Directory -Force -Path $installDirectory | Out-Null
New-Item -ItemType Directory -Force -Path $dataDirectory | Out-Null
icacls.exe $dataDirectory /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" /T /C | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not restrict access to the agent configuration directory." }

$configurationPath = Join-Path $dataDirectory "agent.json"
$agentToken = $null
if (Test-Path $configurationPath) {
  try { $agentToken = (Get-Content $configurationPath -Raw | ConvertFrom-Json).AgentToken } catch { $agentToken = $null }
}

if ([string]::IsNullOrWhiteSpace($agentToken)) {
  $secureToken = Read-Host "Print agent token" -AsSecureString
  $tokenPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureToken)
  try { $agentToken = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($tokenPointer) }
  finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($tokenPointer)
    $secureToken.Dispose()
  }
} else {
  Write-Host "Using the existing print agent token."
}

try {
  $configuration = @{
    ApiUrl = $ApiUrl.TrimEnd('/')
    AgentToken = $agentToken
    PrinterUri = $PrinterUri.TrimEnd('/')
    PrinterName = $PrinterName
  } | ConvertTo-Json
  Set-Content -Path $configurationPath -Value $configuration -Encoding UTF8
  $configuration = $null
}
finally {
  Remove-Variable agentToken -ErrorAction SilentlyContinue
  Remove-Variable configuration -ErrorAction SilentlyContinue
}

# Stop the existing service before replacing its executable, which Windows locks while running.
if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
  Stop-Service $serviceName -Force -ErrorAction SilentlyContinue
  Start-Sleep -Seconds 2
}
Copy-Item -Path (Join-Path $PublishDirectory "*") -Destination $installDirectory -Recurse -Force

if (Get-Service $serviceName -ErrorAction SilentlyContinue) {
  sc.exe delete $serviceName | Out-Null
  Start-Sleep -Seconds 2
}

sc.exe create $serviceName binPath= "`"$installDirectory\Elevate.PrintAgent.exe`"" start= auto DisplayName= "Elevate Print Agent" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not create the print agent service." }
sc.exe description $serviceName "Receives authenticated print jobs from Elevate and submits original PDFs to the configured printer over IPP." | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not set the print agent service description." }
sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not configure automatic service recovery." }
sc.exe failureflag $serviceName 1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not enable recovery for non-zero service exits." }
Start-Service $serviceName
Write-Host "Installed and started $serviceName. Check Event Viewer > Windows Logs > Application for agent logs."
