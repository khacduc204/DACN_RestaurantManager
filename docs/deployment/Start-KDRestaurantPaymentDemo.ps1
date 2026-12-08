param([switch]$ConfigureSandbox,[string]$TmnCode,[string]$QueryDrServerIp,[switch]$RestartOwnDemo)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dll=Join-Path $repo 'bin/VnpayMainDemo/KD_Restaurant.dll'
if(-not(Test-Path -LiteralPath $dll)){throw 'Build Release with OutputPath=bin/VnpayMainDemo/ first'}
$demoPid=$null
foreach($port in @(5124,7069)){
    $listeners=@(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue)
    foreach($listener in $listeners){
        if(-not $RestartOwnDemo){throw "Port $port occupied. To explicitly restart only this demo build, use -RestartOwnDemo."}
        $p=Get-CimInstance Win32_Process -Filter "ProcessId=$($listener.OwningProcess)"
        if($p.Name -ne 'dotnet.exe' -or $p.CommandLine -notmatch [regex]::Escape($dll) -or ($null -ne $demoPid -and $demoPid -ne $p.ProcessId)){throw 'Port belongs to a different process/build; no stop permitted'}
        $demoPid=$p.ProcessId
    }
}
$settings=@{
 'ASPNETCORE_ENVIRONMENT'='Development';'ASPNETCORE_URLS'='https://localhost:7069;http://localhost:5124';'ASPNETCORE_HTTPS_PORT'='7069'
 'ConnectionStrings__DefaultConnection'='Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;MultipleActiveResultSets=False'
 'DatabaseMaintenance__RunSeederOnStartup'='false';'LaunchBrowserOnStartup'='false'
 'PaymentDemo__VerifySchemaOnStartup'='true';'PaymentLedger__Enabled'='true';'Vnpay__Environment'='Sandbox'
 'Vnpay__Enabled'='false';'Vnpay__QueryDrEnabled'='false';'Vnpay__RefundEnabled'='false'
 'Logging__LogLevel__Default'='Warning';'Logging__LogLevel__Microsoft.AspNetCore.Hosting.Diagnostics'='None'
 'Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command'='Warning'
}
function Hidden([string]$label){$s=Read-Host $label -AsSecureString;$p=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($s);try{[Runtime.InteropServices.Marshal]::PtrToStringBSTR($p)}finally{[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p);$s.Dispose()}}
if($ConfigureSandbox){
    if([string]::IsNullOrWhiteSpace($TmnCode)){$TmnCode=Read-Host 'Sandbox TmnCode'}
    if($TmnCode -cnotmatch '^[A-Za-z0-9]{8}$'){throw 'Invalid TmnCode'}
    $parsed=$null
    if(-not[Net.IPAddress]::TryParse($QueryDrServerIp,[ref]$parsed) -or [Net.IPAddress]::IsLoopback($parsed) -or $parsed.Equals([Net.IPAddress]::Any) -or $parsed.Equals([Net.IPAddress]::IPv6Any)){throw 'Supply the observed/confirmed outbound server IP using -QueryDrServerIp; no guessed default'}
    $secret=Hidden 'Vnpay:Sandbox:HashSecret (hidden, Sandbox only)'
    if([string]::IsNullOrWhiteSpace($secret)){throw 'Missing Sandbox HashSecret'}
    $settings['Vnpay__Sandbox__TmnCode']=$TmnCode;$settings['Vnpay__Sandbox__HashSecret']=$secret
    $settings['Vnpay__Sandbox__PaymentUrl']='https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html'
    $settings['Vnpay__Sandbox__ReturnUrl']='https://localhost:7069/Vnpay/Return'
    $settings['Vnpay__AllowLocalhostSandboxReturn']='true'
    $settings['Vnpay__QueryDrServerIp']=$QueryDrServerIp
    $settings['Vnpay__Enabled']='true';$settings['Vnpay__QueryDrEnabled']='true';$settings['Vnpay__RefundEnabled']='true'
    # Preserve an existing IPN URL if present; no fake public IPN is invented. Outbound APIs do not require IPN.
    Write-Warning 'Sandbox only. Return localhost must be accepted by the merchant; on a phone use staff QueryDR if the return cannot reach this computer. Refund with points remains blocked.'
}else{Write-Host 'Main website + Payment Ledger. VNPAY outbound disabled until secure Sandbox configuration is supplied.'}
$saved=@{};foreach($key in $settings.Keys){$saved[$key]=[Environment]::GetEnvironmentVariable($key,'Process')}
try{
    # Explicit user switch; never stop a different app/build, and only after all prompts passed.
    if($null -ne $demoPid){
        $p=Get-CimInstance Win32_Process -Filter "ProcessId=$demoPid"
        if($p.Name -ne 'dotnet.exe' -or $p.CommandLine -notmatch [regex]::Escape($dll)){throw 'Demo process changed; stop refused'}
        Stop-Process -Id $demoPid -ErrorAction Stop
        $deadline=[DateTime]::UtcNow.AddSeconds(10)
        while(Get-NetTCPConnection -State Listen -LocalPort 5124,7069 -ErrorAction SilentlyContinue){if([DateTime]::UtcNow -gt $deadline){throw 'Ports still occupied; no retry'};Start-Sleep -Milliseconds 200}
    }
    foreach($key in $settings.Keys){[Environment]::SetEnvironmentVariable($key,$settings[$key],'Process')}
    Push-Location $repo
    try{& dotnet $dll;if($LASTEXITCODE -ne 0){throw 'Main demo website stopped with an error; no automatic restart'}}finally{Pop-Location}
}finally{foreach($key in $settings.Keys){[Environment]::SetEnvironmentVariable($key,$saved[$key],'Process')};$secret=$null;$settings.Clear()}
