$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$publish=Join-Path $root 'bin/ProductionPublish/20261129_Promotion_MomoDisabled'
$dll=Join-Path $publish 'KD_Restaurant.dll'
$expectedHash='E8E4F7A8A5FF0AF5487AC1095D288ACBC25B34505E41CEBF9C98975E4D075289'
if((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -cne $expectedHash){throw 'Published assembly hash mismatch'}
$schema=Get-Content (Join-Path $root 'docs/PromotionProductionSchemaDeployment.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(!$schema.DdlCommitted -or !$schema.ProtectedObjectsUnchanged -or !$schema.HistoryUnchanged -or $schema.Error){throw 'Schema deployment postflight has not passed'}
$manifest=Get-Content (Join-Path $root 'docs/PromotionProductionPublishManifest.json') -Raw -Encoding UTF8|ConvertFrom-Json
$config=Get-Content (Join-Path $publish 'appsettings.Production.json') -Raw -Encoding UTF8|ConvertFrom-Json
if($config.DatabaseMaintenance.RunSeederOnStartup -ne $false -or $config.PaymentDemo.Enabled -ne $false -or $config.MomoPayment.NewPaymentsEnabled -ne $false){throw 'Unsafe Production configuration'}
$oldId=25520
$expectedOld='D:\DACN\KD_Restaurant\KD_Restaurant\bin\Debug\net8.0\KD_Restaurant.exe'
$old=Get-CimInstance Win32_Process -Filter "ProcessId=$oldId"
if(!$old -or $old.ExecutablePath -cne $expectedOld){throw 'Expected old executable identity changed; no process stopped'}
$ports=@(Get-NetTCPConnection -State Listen|Where-Object {$_.LocalPort -eq 5123})
if($ports.Count -eq 0 -or @($ports|Where-Object {$_.OwningProcess -ne $oldId}).Count -ne 0){throw 'Port 5123 ownership mismatch; no process stopped'}
$runtime=Join-Path $root 'docs/runtime'
[void](New-Item -ItemType Directory -Path $runtime -Force)
$stamp=[datetime]::UtcNow.ToString('yyyyMMdd_HHmmss_fff')
$stdout=Join-Path $runtime ('PromotionProduction_'+$stamp+'.stdout.log')
$stderr=Join-Path $runtime ('PromotionProduction_'+$stamp+'.stderr.log')
$result=[ordered]@{OldProcessId=$oldId;OldExecutable=$expectedOld;OldProcessStopped=$false;NewProcessId=$null;Started=$false;Serving=$false;PublishedDirectory=$publish;AssemblySha256=$expectedHash;Environment='Production';Url='http://localhost:5123';SeederEnabled=$false;PaymentDemoEnabled=$false;MomoNewPaymentsEnabled=$false;Stdout=$stdout;Stderr=$stderr;Error=$null}
$envKeys=@('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT','DatabaseMaintenance__RunSeederOnStartup','PaymentDemo__Enabled','MomoPayment__NewPaymentsEnabled','LaunchBrowserOnStartup')
$prior=@{};foreach($key in $envKeys){$prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process')}
try{
    $process=Get-Process -Id $oldId
    $closed=$process.CloseMainWindow()
    if($closed){[void]$process.WaitForExit(5000)}
    if(!$process.HasExited){
        # User explicitly authorized replacement of this exact application. Never
        # stop any other dotnet/VS/IIS/browser process or a reused process ID.
        $again=Get-CimInstance Win32_Process -Filter "ProcessId=$oldId"
        if(!$again -or $again.ExecutablePath -cne $expectedOld -or $again.CreationDate -ne $old.CreationDate){throw 'Old process identity changed before stopping'}
        Stop-Process -Id $oldId -ErrorAction Stop
        [void]$process.WaitForExit(5000)
        $result.StopMethod='Exact PID/executable/creation-time validated; Stop-Process after CloseMainWindow unavailable'
    }else{$result.StopMethod='CloseMainWindow'}
    $result.OldProcessStopped=$true
    [Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT','Production','Process')
    [Environment]::SetEnvironmentVariable('DOTNET_ENVIRONMENT','Production','Process')
    [Environment]::SetEnvironmentVariable('DatabaseMaintenance__RunSeederOnStartup','false','Process')
    [Environment]::SetEnvironmentVariable('PaymentDemo__Enabled','false','Process')
    [Environment]::SetEnvironmentVariable('MomoPayment__NewPaymentsEnabled','false','Process')
    [Environment]::SetEnvironmentVariable('LaunchBrowserOnStartup','false','Process')
    $dotnet=(Get-Command dotnet).Source
    $arguments=@($dll,'--urls','http://localhost:5123','--environment','Production','--contentRoot',$publish,
        '--DatabaseMaintenance:RunSeederOnStartup=false','--PaymentDemo:Enabled=false','--MomoPayment:NewPaymentsEnabled=false','--LaunchBrowserOnStartup=false')
    $new=Start-Process -FilePath $dotnet -ArgumentList $arguments -WorkingDirectory $publish -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $result.NewProcessId=$new.Id;$result.Started=$true
    for($attempt=0;$attempt -lt 30;$attempt++){
        $new.Refresh();if($new.HasExited){throw ('New application exited with code '+$new.ExitCode+'. See private runtime logs.')}
        $listeners=@(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue|Where-Object {$_.LocalPort -eq 5123 -and $_.OwningProcess -eq $new.Id})
        if($listeners.Count -gt 0){$result.Serving=$true;break}
        Start-Sleep -Milliseconds 500
    }
    if(!$result.Serving){throw 'New application did not listen on port 5123 before deadline. No automatic restart/replay.'}
    $result.StartedAtUtc=$new.StartTime.ToUniversalTime().ToString('O')
    $manifest.Deployed=$true
    $manifest.StopReason=$null
    $manifest|Add-Member -NotePropertyName RunningProcessId -NotePropertyValue $new.Id -Force
    $manifest|Add-Member -NotePropertyName Environment -NotePropertyValue 'Production' -Force
    $manifest|Add-Member -NotePropertyName ServingUrl -NotePropertyValue 'http://localhost:5123' -Force
    $manifest|ConvertTo-Json -Depth 5|Set-Content (Join-Path $root 'docs/PromotionProductionPublishManifest.json') -Encoding UTF8
}catch{$result.Error=$_.Exception.Message;throw}
finally{
    foreach($key in $envKeys){[Environment]::SetEnvironmentVariable($key,$prior[$key],'Process')}
    $result|ConvertTo-Json -Depth 5|Set-Content (Join-Path $root 'docs/PromotionProductionActivation.json') -Encoding UTF8
    $result|ConvertTo-Json -Depth 5
}
