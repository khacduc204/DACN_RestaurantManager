param([switch]$Seeder, [switch]$CheckIn, [switch]$MenuItem, [switch]$Menu, [switch]$Slider, [switch]$Money, [switch]$OrderState, [switch]$Consistency, [switch]$Identity, [switch]$AdditionalOrders, [string]$TestAssembly = 'bin/Debug/net8.0/PaymentChecks.dll')
$ErrorActionPreference = 'Stop'
if ($AdditionalOrders) {
    throw 'Use Run-AdditionalOrderSqlChecks.ps1 for isolated provisioning, preflight, evidence retention and explicit cleanup.'
}
$instance = 'KD_PaymentChecks_' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
if ($instance -notmatch '^KD_PaymentChecks_[a-f0-9]{8}$') { throw 'Unsafe LocalDB instance name.' }
if (@(& SqlLocalDB.exe info).Trim() -contains $instance) { throw 'Test instance name already exists.' }
$created = $false
try {
    & SqlLocalDB.exe create $instance -s
    $createExit = $LASTEXITCODE
    $created = @(& SqlLocalDB.exe info).Trim() -contains $instance
    if ($createExit -ne 0 -or !$created) { throw 'Cannot verify creation of an isolated LocalDB instance.' }
    $runtime = Join-Path $PSScriptRoot '.runtime8/dotnet.exe'
    if (!(Test-Path -LiteralPath $runtime)) { throw 'Prepare the isolated .NET 8 runtime first.' }
    $mode = if ($Identity) { '--identity' } elseif ($Consistency) { '--consistency' } elseif ($OrderState) { '--orderstate' } elseif ($Money) { '--money' } elseif ($Slider) { '--slider' } elseif ($Menu) { '--menu' } elseif ($MenuItem) { '--menuitem' } elseif ($CheckIn) { '--checkin' } elseif ($Seeder) { '--seeder' } else { '--sqlserver' }
    & $runtime (Join-Path $PSScriptRoot $TestAssembly) $mode $instance
    if ($LASTEXITCODE -ne 0) { throw 'SQL Server checks failed; see test output.' }
}
finally {
    if ($created) {
        & SqlLocalDB.exe stop $instance -k
        & SqlLocalDB.exe delete $instance
    }
}
