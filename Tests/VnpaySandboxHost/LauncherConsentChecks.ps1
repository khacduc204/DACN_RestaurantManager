$ErrorActionPreference = 'Stop'
$launcher = Join-Path $PSScriptRoot '../../docs/deployment/Start-VnpaySandboxP32.ps1'
$tokens=$null; $errors=$null
[System.Management.Automation.Language.Parser]::ParseFile($launcher,[ref]$tokens,[ref]$errors) > $null
if ($errors.Count) { throw 'Launcher parser failed' }
$global:P32LauncherState=@{Calls=0;Prompts=0;Warnings=0;ExpectedOld=$false;FailChild=$false}
# Mocks intercept all operational calls. No Kestrel, SQL, ngrok or real credentials.
function Get-NetTCPConnection { [CmdletBinding()]param($State,$LocalPort) }
function Read-Host {
    param($Prompt,[switch]$AsSecureString)
    if (-not $AsSecureString) { throw 'Credential prompt must be hidden' }
    $global:P32LauncherState.Prompts++
    ConvertTo-SecureString 'SYNTHETIC-LAUNCHER-CHECK-ONLY' -AsPlainText -Force
}
function Write-Warning {
    param($Message)
    if ($Message -notmatch 'ONLY.*Sandbox.*NEVER.*Production') { throw 'Sandbox warning missing' }
    $global:P32LauncherState.Warnings++
}
function dotnet {
    $global:P32LauncherState.Calls++
    if ($args[-1] -ne '--serve') { throw 'Unexpected launch mode' }
    $old=[Environment]::GetEnvironmentVariable('SandboxP32__AllowPreviouslyExposedSandboxSecret','Process')
    $rotated=[Environment]::GetEnvironmentVariable('SandboxP32__RotatedSecretConfirmed','Process')
    $isOld=($old -eq 'yes'); $isRotated=($rotated -eq 'yes')
    if (($isOld -ne $global:P32LauncherState.ExpectedOld) -or ($isRotated -eq $global:P32LauncherState.ExpectedOld)) { throw "Incorrect consent passed to child: old=$isOld rotated=$isRotated expectedOld=$global:P32LauncherState.ExpectedOld" }
    if ([Environment]::GetEnvironmentVariable('Vnpay__Sandbox__HashSecret','Process') -ne 'SYNTHETIC-LAUNCHER-CHECK-ONLY') { throw 'Hidden input not passed to child' }
    if ($global:P32LauncherState.FailChild) { throw 'Synthetic child failure' }
    $global:LASTEXITCODE=0
}
$names=@('Vnpay__Sandbox__TmnCode','Vnpay__Sandbox__HashSecret','SandboxP32__PublicUrl','SandboxP32__LoginToken','SandboxP32__RotatedSecretConfirmed','SandboxP32__AllowPreviouslyExposedSandboxSecret')
$before=@{}; foreach($n in $names){$before[$n]=[Environment]::GetEnvironmentVariable($n,'Process')}
function Assert-Restored {
    foreach($n in $names){if([Environment]::GetEnvironmentVariable($n,'Process') -cne $before[$n]){throw 'Launcher did not restore process environment'}}
}
$base=@{PublicUrl='https://p32-fixture.example';TmnCode='FIXTURE1'}
function Assert-Denied($extra) {
    $prior=$global:P32LauncherState.Calls;$denied=$false
    try { & $launcher @base @extra } catch { $denied=$true }
    if(-not $denied -or $global:P32LauncherState.Calls -ne $prior){throw 'Unsafe launcher input accepted'}
    Assert-Restored
}
Assert-Denied @{}
Assert-Denied @{ConfirmRotatedSecret=$true;AllowPreviouslyExposedSandboxSecret=$true}
$global:P32LauncherState.ExpectedOld=$true
& $launcher @base -AllowPreviouslyExposedSandboxSecret
Assert-Restored
if($global:P32LauncherState.Calls -ne 1 -or $global:P32LauncherState.Prompts -ne 2 -or $global:P32LauncherState.Warnings -ne 1){throw 'Old-secret mode/prompt/warning incorrect'}
$global:P32LauncherState.ExpectedOld=$false
& $launcher @base -ConfirmRotatedSecret
Assert-Restored
if($global:P32LauncherState.Calls -ne 2 -or $global:P32LauncherState.Prompts -ne 4 -or $global:P32LauncherState.Warnings -ne 1){throw 'Rotated mode incorrect'}
$base.PublicUrl='http://p32-fixture.example'
Assert-Denied @{AllowPreviouslyExposedSandboxSecret=$true}
$base.PublicUrl='https://p32-fixture.example'; $base.TmnCode='bad'
Assert-Denied @{AllowPreviouslyExposedSandboxSecret=$true}
$base.TmnCode='FIXTURE1';$global:P32LauncherState.ExpectedOld=$true;$global:P32LauncherState.FailChild=$true
$failed=$false;try{& $launcher @base -AllowPreviouslyExposedSandboxSecret}catch{$failed=$true}
if(-not $failed){throw 'Synthetic child failure not propagated'}
Assert-Restored
'PASS: parser + 7 mocked launcher cases (missing/both consent, old/rotated, HTTP, merchant, child failure); hidden prompts and environment restoration verified. No host/SQL/tunnel/provider.'

