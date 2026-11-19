$ErrorActionPreference = 'Stop'
$csPath = Join-Path $PSScriptRoot "GecitWinAgent.cs"
$code = Get-Content -Path $csPath -Raw -Encoding UTF8
Add-Type -TypeDefinition $code -Language CSharp
[GecitWinAgent.Program]::Run()
