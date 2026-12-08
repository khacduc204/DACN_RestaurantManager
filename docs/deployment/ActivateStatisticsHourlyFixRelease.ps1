$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$publish=Join-Path $root 'bin/ProductionPublish/20261129_StatisticsHourlyFix'
$oldPublish=Join-Path $root 'bin/ProductionPublish/20261129_InternalTest3043Cancelled'
$dll=Join-Path $publish 'KD_Restaurant.dll'
if(!(Test-Path -LiteralPath $dll)){throw 'Release package missing'}
$production=Get-Content (Join-Path $publish 'appsettings.Production.json') -Raw -Encoding UTF8|ConvertFrom-Json
if($production.DatabaseMaintenance.RunSeederOnStartup -ne $false -or $production.PaymentDemo.Enabled -ne $false -or $production.MomoPayment.NewPaymentsEnabled -ne $false){throw 'Production safeguards missing'}
foreach($name in @('appsettings.json','appsettings.Production.json','appsettings.BranchAccess.json')){
    if((Get-FileHash (Join-Path $publish $name)).Hash -cne (Get-FileHash (Join-Path $oldPublish $name)).Hash){throw "Configuration changed: $name"}
}
$branch=Get-Content (Join-Path $publish 'appsettings.BranchAccess.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(@($branch.Security.SuperAdminUserIds).Count -ne 1 -or $branch.Security.SuperAdminUserIds[0] -ne 11){throw 'Unexpected Super Admin configuration'}
$after=Get-Content (Join-Path $root 'docs/Order3043ExceptionAfter.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(($after.Orders|Where-Object IdOrder -eq 3043).VoidedByUserId -ne 11 -or ($after.Payments|Where-Object Id -eq 1).State -ne 0){throw 'Cancellation evidence missing'}
$oldId=24484
$old=Get-CimInstance Win32_Process -Filter "ProcessId=$oldId"
$listeners=@(Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue)
$replaceOld=$listeners.Count -gt 0
if($replaceOld){
    if(!$old -or $old.Name -ne 'dotnet.exe' -or !$old.CommandLine.Contains((Join-Path $oldPublish 'KD_Restaurant.dll'))){throw 'Old process identity mismatch; no process stopped'}
    if(@($listeners|Where-Object OwningProcess -ne $oldId).Count -ne 0){throw 'Port ownership mismatch'}
}elseif($old){throw 'Expected process exists without expected listener; no process stopped'}
$stamp=[DateTime]::UtcNow.ToString('yyyyMMdd_HHmmss_fff')
$stdout=Join-Path $root "docs/runtime/StatisticsHourlyFix_$stamp.stdout.log"
$stderr=Join-Path $root "docs/runtime/StatisticsHourlyFix_$stamp.stderr.log"
$result=[ordered]@{OldProcessId=$oldId;NewProcessId=$null;OldStopped=$false;Serving=$false;PublishedDirectory=$publish;AssemblySha256=(Get-FileHash $dll).Hash;Environment='Production';SeederEnabled=$false;PaymentDemoEnabled=$false;MomoNewPaymentsEnabled=$false;Stdout=$stdout;Stderr=$stderr;Error=$null}
$envKeys=@('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT','DatabaseMaintenance__RunSeederOnStartup','PaymentDemo__Enabled','MomoPayment__NewPaymentsEnabled','LaunchBrowserOnStartup')
$prior=@{};foreach($key in $envKeys){$prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process')}
try{
    if($replaceOld){
    $again=Get-CimInstance Win32_Process -Filter "ProcessId=$oldId"
    if(!$again -or $again.CreationDate -ne $old.CreationDate -or $again.CommandLine -cne $old.CommandLine){throw 'Process identity changed'}
    $process=Get-Process -Id $oldId
    if($process.CloseMainWindow()){[void]$process.WaitForExit(5000)}
    if(!$process.HasExited){Stop-Process -Id $oldId -ErrorAction Stop;[void]$process.WaitForExit(5000)}
    $result.OldStopped=$true
    }else{
        $result.OldProcessId=$null
        $result.OldProcessAbsent=$true
    }
    foreach($key in @('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT')){[Environment]::SetEnvironmentVariable($key,'Production','Process')}
    foreach($key in @('DatabaseMaintenance__RunSeederOnStartup','PaymentDemo__Enabled','MomoPayment__NewPaymentsEnabled','LaunchBrowserOnStartup')){[Environment]::SetEnvironmentVariable($key,'false','Process')}
    $arguments=@($dll,'--urls','http://localhost:5123','--environment','Production','--contentRoot',$publish,'--DatabaseMaintenance:RunSeederOnStartup=false','--PaymentDemo:Enabled=false','--MomoPayment:NewPaymentsEnabled=false','--LaunchBrowserOnStartup=false')
    $new=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList $arguments -WorkingDirectory $publish -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $result.NewProcessId=$new.Id
    for($attempt=0;$attempt -lt 30;$attempt++){
        $new.Refresh();if($new.HasExited){throw "New application exited: $($new.ExitCode)"}
        if(@(Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue|Where-Object OwningProcess -eq $new.Id).Count -gt 0){$result.Serving=$true;break}
        Start-Sleep -Milliseconds 400
    }
    if(!$result.Serving){throw 'New application did not listen; inspect runtime logs. Do not replay helper.'}
    $result.StartedAtUtc=$new.StartTime.ToUniversalTime().ToString('O')
}catch{$result.Error=$_.Exception.Message;throw}
finally{
    foreach($key in $envKeys){[Environment]::SetEnvironmentVariable($key,$prior[$key],'Process')}
    $result|ConvertTo-Json -Depth 5|Set-Content (Join-Path $root 'docs/StatisticsHourlyFixProductionActivation.json') -Encoding UTF8
    $result|ConvertTo-Json -Depth 5
}

