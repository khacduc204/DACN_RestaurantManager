# Approved activation: one instance, EventType 1/2 only. No DDL or business DML.
$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$package=(Get-Content (Join-Path $root 'docs/deployment/StaffCancellationPackagePath_20261130.txt') -Raw -Encoding UTF8).Trim()
$receipt=Join-Path $root 'docs/deployment/StaffCancellationActivationReceipt_20261130.json'
if(Test-Path -LiteralPath $receipt){throw 'Activation receipt already exists. Do not replay.'}
$backup=Get-Content (Join-Path $root 'docs/deployment/StaffCancellationProductionBackup_20261130.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(!$backup.BackupSucceeded -or !$backup.VerifyOnly){throw 'Verified backup required'}
# Re-check immediately before activation, without changing Outbox or business data.
& (Join-Path $root 'docs/deployment/PreflightAssignTableEmail.ps1') -EvidencePath 'docs/deployment/StaffCancellationProductionPreflight_20261130.json' | Out-Null
if(!$?){throw 'Preflight failed'}
$pendingCount=@((Get-Content (Join-Path $root 'docs/deployment/StaffCancellationProductionPreflight_20261130.json') -Raw -Encoding UTF8|ConvertFrom-Json).Outbox|Where-Object Status -eq 0).Count
$old=Get-Content (Join-Path $root 'docs/deployment/StaffCancellationOldInstance_20261130.json') -Raw -Encoding UTF8|ConvertFrom-Json
$owners=@(Get-NetTCPConnection -LocalPort 5123 -State Listen -ErrorAction SilentlyContinue|Select-Object -ExpandProperty OwningProcess -Unique)
if($owners.Count -ne 1 -or $owners[0] -ne $old.ProcessId){throw 'Listener changed. No process stopped.'}
$live=Get-CimInstance Win32_Process -Filter "ProcessId=$($old.ProcessId)"
if($live.CommandLine -cne $old.CommandLine -or (Get-FileHash $old.DllPath).Hash -cne $old.DllHash){throw 'Old instance identity/hash changed'}
$smtpKeys=@('Smtp__Host','Smtp__Port','Smtp__EnableSsl','Smtp__UserName','Smtp__Password','Smtp__FromEmail','Smtp__FromName')
$smtp=@{};foreach($key in $smtpKeys){$smtp[$key]=[Environment]::GetEnvironmentVariable($key,'User');if([string]::IsNullOrWhiteSpace($smtp[$key])){throw 'SMTP User environment configuration missing. No secret printed.'}}
if($smtp.Smtp__Host -ne 'smtp.gmail.com' -or $smtp.Smtp__Port -ne '587' -or $smtp.Smtp__EnableSsl -ne 'true' -or $smtp.Smtp__UserName -cne $smtp.Smtp__FromEmail){throw 'SMTP configuration does not match approved Gmail/TLS setup'}
$settings=[ordered]@{SelfCancelEnabled=$true;LegacyBookingHighWatermark=4059;OutboxWorkerEnabled=$true;MaxEmailAttempts=3;EmailTimeoutSeconds=30}
foreach($entry in $settings.GetEnumerator()){
 $inherited=[Environment]::GetEnvironmentVariable('BookingWorkflow__'+$entry.Key,'Process')
 if($inherited -and $inherited -ine [string]$entry.Value){throw 'Conflicting inherited workflow override'}
}
# Strip inherited SMTP secrets only in the NEW unpublished package. User environment supplies them.
foreach($file in Get-ChildItem -LiteralPath $package -File -Filter 'appsettings*.json'){
 $cfg=Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8|ConvertFrom-Json
 if($cfg.Smtp){foreach($key in @('Password','UserName','FromEmail')){$cfg.Smtp.PSObject.Properties.Remove($key)}
  $cfg|ConvertTo-Json -Depth 30|Set-Content -LiteralPath $file.FullName -Encoding UTF8}
}
$productionFile=Join-Path $package 'appsettings.Production.json'
$production=Get-Content -LiteralPath $productionFile -Raw -Encoding UTF8|ConvertFrom-Json
if($production.DatabaseMaintenance.RunSeederOnStartup -ne $false -or $production.PaymentDemo.Enabled -ne $false -or $production.MomoPayment.NewPaymentsEnabled -ne $false){throw 'Production payment/Seeder guards missing'}
$production|Add-Member -NotePropertyName BookingWorkflow -NotePropertyValue ([pscustomobject]$settings) -Force
$production|ConvertTo-Json -Depth 30|Set-Content -LiteralPath $productionFile -Encoding UTF8
$branch=Get-Content (Join-Path $package 'appsettings.BranchAccess.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(@($branch.Security.SuperAdminUserIds).Count -ne 1 -or $branch.Security.SuperAdminUserIds[0] -ne 11 -or $branch.BookingWorkflow -or $branch.Smtp){throw 'Unexpected branch configuration override'}
$base=Get-Content (Join-Path $package 'appsettings.json') -Raw -Encoding UTF8|ConvertFrom-Json
$cs=[string]$base.ConnectionStrings.DefaultConnection
$server=[regex]::Match($cs,'(?i)(?:^|;)\s*(?:Server|Data Source)\s*=\s*([^;]+)').Groups[1].Value.Trim()
$database=[regex]::Match($cs,'(?i)(?:^|;)\s*(?:Database|Initial Catalog)\s*=\s*([^;]+)').Groups[1].Value.Trim()
if($server -cne 'KHACDUC204\SQLEXPRESS' -or $database -cne 'KD_Restaurant' -or $production.ConnectionStrings.DefaultConnection){throw 'Package database target mismatch or unexpected override'}
foreach($key in @('ConnectionStrings__DefaultConnection','DatabaseMaintenance__RunSeederOnStartup','PaymentDemo__Enabled','MomoPayment__NewPaymentsEnabled')){
 $override=[Environment]::GetEnvironmentVariable($key,'Process');if($override){throw 'Unexpected runtime connection/payment/maintenance override; review required'}
}
$stamp=Get-Date -Format 'yyyyMMdd_HHmmss_fff'
$out=Join-Path $root "docs/runtime/StaffCancellationProduction_$stamp.stdout.log"
$err=Join-Path $root "docs/runtime/StaffCancellationProduction_$stamp.stderr.log"
$result=[ordered]@{OldPid=$old.ProcessId;NewPid=$null;Package=$package;DllHash=(Get-FileHash (Join-Path $package 'KD_Restaurant.dll')).Hash;Environment='Production';ContentRoot=$package;Stdout=$out;Stderr=$err;ExpectedOptions=$settings;StartedAtUtc=$null;WorkerFailureObserved=$false}
$prior=@{}
try{
 foreach($key in $smtpKeys){$prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process');[Environment]::SetEnvironmentVariable($key,$smtp[$key],'Process')}
 # Existing instance has Worker disabled; terminate only the explicitly approved identified host.
 Stop-Process -Id $old.ProcessId
 for($i=0;$i -lt 30;$i++){if(!(Get-NetTCPConnection -LocalPort 5123 -State Listen -ErrorAction SilentlyContinue)){break};Start-Sleep -Milliseconds 100}
 if(Get-NetTCPConnection -LocalPort 5123 -State Listen -ErrorAction SilentlyContinue){throw 'Port did not become free; new instance not started'}
 $args=@(('"'+(Join-Path $package 'KD_Restaurant.dll')+'"'),'--environment','Production','--contentRoot',('"'+$package+'"'),'--urls','http://localhost:5123','--DatabaseMaintenance:RunSeederOnStartup=false')
 $new=Start-Process -FilePath 'dotnet' -ArgumentList $args -WorkingDirectory $package -WindowStyle Hidden -RedirectStandardOutput $out -RedirectStandardError $err -PassThru
 $result.NewPid=$new.Id;$result.StartedAtUtc=$new.StartTime.ToUniversalTime().ToString('O')
 # Stop the newly owned instance if SMTP outcome is unknown/failed; preserve all receipt/lease rows.
 for($i=0;$i -lt 45;$i++){
  Start-Sleep -Milliseconds 1000
  if($new.HasExited){throw 'New process exited. No automatic restart.'}
  $lines=[string]$(if(Test-Path -LiteralPath $out){Get-Content -LiteralPath $out -Raw -Encoding UTF8}else{''})
  if($lines -match 'persisted delivery state (NeedsReview|Failed)' -or $lines -match 'Booking email worker failed'){
   $result.WorkerFailureObserved=$true
   Stop-Process -Id $new.Id
   throw 'Worker delivery failure/unknown observed; new host stopped. No retries or data fixes.'
  }
  $sent=([regex]::Matches($lines,'persisted delivery state Sent')).Count
  $result.ObservedSentLogs=$sent
  if($sent -ge $pendingCount){break}
 }
 $result.StartupLogVerified=($lines -match 'SelfCancel=True, LegacyBoundary=4059, OutboxWorker=True, SmtpConfigured=True, EmailEventTypes=1,2')
 $result.ProductionLogVerified=($lines -match 'Hosting environment: Production')
 $result.ListenerVerified=@(Get-NetTCPConnection -LocalPort 5123 -State Listen -ErrorAction SilentlyContinue|Where-Object OwningProcess -eq $new.Id).Count -gt 0
 if(!$result.StartupLogVerified -or !$result.ProductionLogVerified -or !$result.ListenerVerified){throw 'Runtime startup verification incomplete'}
}finally{
 foreach($key in $prior.Keys){[Environment]::SetEnvironmentVariable($key,$prior[$key],'Process')}
 $smtp.Clear();$result|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $receipt -Encoding UTF8
}
$result|ConvertTo-Json -Depth 8
