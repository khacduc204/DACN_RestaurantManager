param([Parameter(Mandatory=$true)][string]$TmnCode,[Parameter(Mandatory=$true)][string]$QueryDrServerIp,[switch]$AllowPreviouslyExposedSandboxSecret)
$ErrorActionPreference='Stop'
if(-not $AllowPreviouslyExposedSandboxSecret){throw 'Explicit Sandbox-only consent required'}
Write-Warning 'Synthetic LocalDB / VNPAY Sandbox only. No Production credentials or real funds.'
if($TmnCode -cnotmatch '^[A-Za-z0-9]{8}$'){throw 'Invalid Sandbox merchant format'}
if(Get-NetTCPConnection -State Listen -LocalPort 7193 -ErrorAction SilentlyContinue){throw 'Port 7193 occupied; stop without killing any process'}
$repo=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dll=Join-Path $repo 'Tests/VnpayAdminLocalHost/bin/VnpayRefundReview/VnpayAdminLocalHost.dll'
if(-not(Test-Path -LiteralPath $dll)){throw 'Build isolated local host first'}
$names=@('Vnpay__Sandbox__TmnCode','Vnpay__Sandbox__HashSecret','Vnpay__QueryDrServerIp','SandboxP32__LoginToken','SandboxP32__AllowPreviouslyExposedSandboxSecret');$saved=@{}
foreach($n in $names){$saved[$n]=[Environment]::GetEnvironmentVariable($n,'Process')}
function Hidden([string]$label){$s=Read-Host $label -AsSecureString;$p=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($s);try{[Runtime.InteropServices.Marshal]::PtrToStringBSTR($p)}finally{[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p);$s.Dispose()}}
try{
    [Environment]::SetEnvironmentVariable('Vnpay__Sandbox__TmnCode',$TmnCode,'Process');[Environment]::SetEnvironmentVariable('Vnpay__QueryDrServerIp',$QueryDrServerIp,'Process')
    [Environment]::SetEnvironmentVariable('Vnpay__Sandbox__HashSecret',(Hidden 'Sandbox HashSecret (hidden)'),'Process');[Environment]::SetEnvironmentVariable('SandboxP32__LoginToken',(Hidden 'Choose fixture login token, 24+ characters'),'Process')
    [Environment]::SetEnvironmentVariable('SandboxP32__AllowPreviouslyExposedSandboxSecret','yes','Process')
    Push-Location $repo
    try{& dotnet $dll --serve;if($LASTEXITCODE -ne 0){throw 'Local host stopped; no automatic retry'}}finally{Pop-Location}
}finally{foreach($n in $names){[Environment]::SetEnvironmentVariable($n,$saved[$n],'Process')}}
