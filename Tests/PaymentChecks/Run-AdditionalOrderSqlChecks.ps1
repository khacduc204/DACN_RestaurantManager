param(
    [Parameter(Mandatory)][ValidateSet('Provision','Preflight','Run','Cleanup')][string]$Mode,
    [string]$RunId,
    [string]$TestAssembly
)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '.artifacts/additional-orders'
if ($Mode -eq 'Provision') {
    if ($RunId) { throw 'Provision creates a fresh run ID.' }
    $RunId = [Guid]::NewGuid().ToString('N')
    $instance = 'KD_PaymentChecks_' + $RunId.Substring(0, 8)
    if ($instance -eq 'KD_PaymentChecks_bec67a74') { throw 'The Phase 3.6 instance is reserved.' }
    $existing = @(& SqlLocalDB.exe info)
    if ($LASTEXITCODE -ne 0 -or $existing.Trim() -contains $instance) { throw 'Cannot establish that the instance name is unused.' }
    & SqlLocalDB.exe create $instance -s
    if ($LASTEXITCODE -ne 0) { throw 'LocalDB creation failed.' }
    $catalog = @(& SqlLocalDB.exe info)
    if ($LASTEXITCODE -ne 0 -or $catalog.Trim() -notcontains $instance) { throw 'LocalDB instance was not created.' }
    if (!(Test-Path -LiteralPath $root)) { New-Item -ItemType Directory -Path $root -Force | Out-Null }
    $run = New-Item -ItemType Directory -Path (Join-Path $root $RunId)
    Set-Content -LiteralPath (Join-Path $run.FullName 'provisioned.txt') -Value $RunId -Encoding ascii
    Write-Output "Run ID: $RunId. Instance: $instance. Next step: Preflight."
    return
}
if ($RunId -cnotmatch '\A[0-9a-f]{32}\z') { throw 'A provisioned run ID is required.' }
if (!$TestAssembly) { $TestAssembly = Join-Path $PSScriptRoot 'bin/Debug/net8.0/PaymentChecks.dll' }
$assembly = (Resolve-Path -LiteralPath $TestAssembly).Path
$runDirectory = Join-Path $root $RunId
if (!(Test-Path -LiteralPath (Join-Path $runDirectory 'provisioned.txt'))) { throw 'Missing provisioning record.' }
$log = Join-Path $runDirectory ($Mode.ToLowerInvariant() + '-' + [Guid]::NewGuid().ToString('N') + '.log')
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
Push-Location -LiteralPath $repo
try {
    & dotnet $assembly --additional-orders-sql $Mode.ToLowerInvariant() $RunId | Tee-Object -FilePath $log
    if ($LASTEXITCODE -ne 0) { throw "Additional Order SQL $Mode failed. Evidence: $log" }
} finally { Pop-Location }
