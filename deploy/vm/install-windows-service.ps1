<#
.SYNOPSIS
  Installs the MedIO MLLP worker as a Windows Service.
.PARAMETER PublishDir
  Output of: dotnet publish samples/MedIO.Mllp.Worker -c Release -r win-x64 --self-contained
.PARAMETER Port
  MLLP port to open in Windows Firewall.
.NOTES
  Run elevated. Settings go in machine environment variables (MedIO__Mllp__...) or appsettings.Production.json beside
  the exe; secrets come from Key Vault through the VM's managed identity, never from files in this repo.
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)] [string] $PublishDir,
  [int] $Port = 2575,
  [string] $InstallDir = 'C:\Program Files\MedIO.Mllp',
  [string] $ServiceName = 'MedIO.Mllp'
)
$ErrorActionPreference = 'Stop'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrator')) {
  throw 'Run this script elevated.'
}
if (-not (Test-Path (Join-Path $PublishDir 'MedIO.Mllp.Worker.exe'))) {
  throw "MedIO.Mllp.Worker.exe not found in $PublishDir. Publish self-contained for win-x64."
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
  Stop-Service $ServiceName -Force   # the worker drains in-flight messages for up to 30 s
  $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(45))
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path (Join-Path $PublishDir '*') -Destination $InstallDir -Recurse -Force

$exe = Join-Path $InstallDir 'MedIO.Mllp.Worker.exe'
if (-not $existing) {
  # Virtual service account: no password, minimal rights.
  New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'MedIO MLLP server' `
    -StartupType Automatic -Description 'HL7 v2 over MLLP server' | Out-Null
  & sc.exe config $ServiceName obj= 'NT SERVICE\MedIO.Mllp' | Out-Null
  & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
}

if (-not (Get-NetFirewallRule -DisplayName "MedIO MLLP $Port" -ErrorAction SilentlyContinue)) {
  New-NetFirewallRule -DisplayName "MedIO MLLP $Port" -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
}

Write-Host "Installed $ServiceName. Set MedIO__* machine environment variables, then: Start-Service $ServiceName"
Write-Host "Open TCP $Port in the NSG too (deploy/vm/nsg.bicep)."
