param(
    [Parameter(Mandatory=$true)][string]$PublicUrl,
    [Parameter(Mandatory=$true)][string]$TmnCode,
    [switch]$ConfirmRotatedSecret,
    [switch]$AllowPreviouslyExposedSandboxSecret
)
$ErrorActionPreference = 'Stop'
if ($ConfirmRotatedSecret.IsPresent -eq $AllowPreviouslyExposedSandboxSecret.IsPresent) { throw 'Choose exactly one: -ConfirmRotatedSecret or -AllowPreviouslyExposedSandboxSecret.' }
if ($AllowPreviouslyExposedSandboxSecret) { Write-Warning 'Previously exposed key permitted ONLY for VNPAY Sandbox with synthetic data. NEVER use it for Production.' }
if ($TmnCode -cnotmatch '^[A-Za-z0-9]{8}$') { throw 'Invalid Sandbox TmnCode format' }
$origin = $null
if (-not [Uri]::TryCreate($PublicUrl,[UriKind]::Absolute,[ref]$origin) -or $origin.Scheme -ne 'https' -or $origin.Port -ne 443 -or $origin.IsLoopback -or $origin.HostNameType -ne [UriHostNameType]::Dns -or -not $origin.Host.TrimEnd('.').Contains('.') -or $origin.Host.TrimEnd('.') -match '\.(localhost|local|localdomain|internal|lan|home|arpa)$' -or $PublicUrl -notmatch '\Ahttps://[^/?#\\\s]+/?\z' -or $origin.AbsolutePath -ne '/' -or $origin.Query -ne '' -or $origin.Fragment -ne '' -or $origin.UserInfo -ne '') { throw 'Supply only a public DNS HTTPS origin on port 443, without path, query or fragment' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$hostDll = Join-Path $repo 'Tests/VnpaySandboxHost/bin/P32QueryDr/VnpaySandboxHost.dll'
if (-not (Test-Path -LiteralPath $hostDll)) { throw 'Isolated host must be built first' }
if (Get-NetTCPConnection -State Listen -LocalPort 5192 -ErrorAction SilentlyContinue) { throw 'Port 5192 occupied; do not stop another process' }
$names = @('Vnpay__Sandbox__TmnCode','Vnpay__Sandbox__HashSecret','SandboxP32__PublicUrl','SandboxP32__LoginToken','SandboxP32__RotatedSecretConfirmed','SandboxP32__AllowPreviouslyExposedSandboxSecret')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
function Read-PrivateValue([string]$Prompt) {
    $secure = Read-Host $Prompt -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr); $secure.Dispose() }
}
try {
    [Environment]::SetEnvironmentVariable('Vnpay__Sandbox__TmnCode',$TmnCode,'Process')
    [Environment]::SetEnvironmentVariable('Vnpay__Sandbox__HashSecret',(Read-PrivateValue 'Sandbox HashSecret (hidden; never paste into chat)'),'Process')
    [Environment]::SetEnvironmentVariable('SandboxP32__LoginToken',(Read-PrivateValue 'Choose a fixture-only login token, 24+ characters; remember it for the browser'),'Process')
    [Environment]::SetEnvironmentVariable('SandboxP32__PublicUrl',$PublicUrl.TrimEnd('/'),'Process')
    [Environment]::SetEnvironmentVariable('SandboxP32__RotatedSecretConfirmed',$(if ($ConfirmRotatedSecret) { 'yes' } else { 'no' }),'Process')
    [Environment]::SetEnvironmentVariable('SandboxP32__AllowPreviouslyExposedSandboxSecret',$(if ($AllowPreviouslyExposedSandboxSecret) { 'yes' } else { 'no' }),'Process')
    Push-Location $repo
    try { & dotnet $hostDll --serve; if ($LASTEXITCODE -ne 0) { throw 'Isolated Sandbox host stopped with an error' } }
    finally { Pop-Location }
}
finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$saved[$name],'Process') }
}
