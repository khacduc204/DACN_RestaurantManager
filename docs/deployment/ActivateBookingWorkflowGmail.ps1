# Authorized activation for EventType 1/2 only. No DDL, migrations or business DML.
$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$package=Join-Path $root 'bin/ProductionPublish/20261130_BookingWorkflow_Gmail'
$rollback=Join-Path $root 'bin/ProductionPublish/20261129_StatisticsHourlyFix'
$receipt=Join-Path $root 'docs/BookingWorkflowProductionActivation.json'
if(Test-Path -LiteralPath $receipt){throw 'Activation evidence exists. Do not replay this helper.'}
if([Security.Principal.WindowsIdentity]::GetCurrent().Name -cne 'KHACDUC204\Khacduc204'){throw 'Unexpected application Windows account'}
$smtpProof=Get-Content (Join-Path $root 'docs/BookingWorkflowSmtpTest.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(!$smtpProof.SmtpAccepted -or $smtpProof.Status -ne 'Sent'){throw 'SMTP test not accepted. Activation refused.'}
foreach($folder in @($package,$rollback)){if(!(Test-Path -LiteralPath (Join-Path $folder 'KD_Restaurant.dll'))){throw 'Required new/rollback package missing'}}
$smtpKeys=@('Smtp__Host','Smtp__Port','Smtp__EnableSsl','Smtp__UserName','Smtp__Password','Smtp__FromEmail','Smtp__FromName')
$smtp=@{};foreach($key in $smtpKeys){$smtp[$key]=[Environment]::GetEnvironmentVariable($key,'User');if([string]::IsNullOrWhiteSpace($smtp[$key])){throw 'Required User SMTP environment variable missing. No secret printed.'}}
if($smtp.Smtp__Host -ne 'smtp.gmail.com' -or $smtp.Smtp__Port -ne '587' -or $smtp.Smtp__EnableSsl -ne 'true' -or
 $smtp.Smtp__UserName -ne $smtp.Smtp__FromEmail -or $smtp.Smtp__FromName -ne 'KD_Restaurant'){throw 'SMTP configuration changed or invalid'}
$listeners=@(Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue)
if($listeners.Count -gt 0){throw 'Port now has an owner. Stop and identify that process; no process is killed by this helper.'}
$connection=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;ApplicationIntent=ReadOnly'
$connection.Open()
try{
 $cmd=$connection.CreateCommand();$cmd.CommandText="IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'')<>N'KHACDUC204\SQLEXPRESS' OR DB_NAME()<>N'KD_Restaurant' OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE' THROW 51900,N'Wrong database target/state',1; SELECT MAX(IdBooking) FROM dbo.tblBooking;"
 $boundary=[int]$cmd.ExecuteScalar()
 $cmd.CommandText='SELECT COUNT_BIG(*) FROM dbo.tblBookingEmailOutbox';if([long]$cmd.ExecuteScalar() -ne 0){throw 'Unexpected existing Outbox rows; no historical mail activation allowed'}
 $cmd.CommandText="SELECT COUNT(*) FROM sys.columns WHERE object_id IN(OBJECT_ID(N'dbo.tblBookingConfirmation'),OBJECT_ID(N'dbo.tblBookingRefundRequest'),OBJECT_ID(N'dbo.tblBookingEmailOutbox'))";if([int]$cmd.ExecuteScalar() -ne 32){throw 'Workflow schema mismatch'}
}finally{$connection.Dispose()}
# Remove SMTP credentials inherited from old source appsettings in the NEW package only.
# Live User environment supplies the verified sender; never write App Password to JSON.
foreach($file in Get-ChildItem -LiteralPath $package -File -Filter 'appsettings*.json'){
 $config=Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8|ConvertFrom-Json
 if($null -ne $config.Smtp){foreach($property in @('Password','UserName','FromEmail')){$config.Smtp.PSObject.Properties.Remove($property)}; $config|ConvertTo-Json -Depth 30|Set-Content -LiteralPath $file.FullName -Encoding UTF8}
}
$productionPath=Join-Path $package 'appsettings.Production.json'
$production=Get-Content -LiteralPath $productionPath -Raw -Encoding UTF8|ConvertFrom-Json
if($production.DatabaseMaintenance.RunSeederOnStartup -ne $false -or $production.PaymentDemo.Enabled -ne $false -or $production.MomoPayment.NewPaymentsEnabled -ne $false){throw 'Existing production payment/Seeder safeguards missing'}
$production|Add-Member -NotePropertyName BookingWorkflow -NotePropertyValue ([pscustomobject]@{SelfCancelEnabled=$true;LegacyBookingHighWatermark=$boundary;OutboxWorkerEnabled=$true;MaxEmailAttempts=3;EmailTimeoutSeconds=30}) -Force
$production|ConvertTo-Json -Depth 30|Set-Content -LiteralPath $productionPath -Encoding UTF8
$branch=Get-Content (Join-Path $package 'appsettings.BranchAccess.json') -Raw -Encoding UTF8|ConvertFrom-Json
if(@($branch.Security.SuperAdminUserIds).Count -ne 1 -or $branch.Security.SuperAdminUserIds[0] -ne 11 -or $branch.Smtp -or $branch.BookingWorkflow){throw 'Unexpected high-priority branch configuration'}
# Validate the target routing without printing connection string or any secret.
$baseConfig=Get-Content (Join-Path $package 'appsettings.json') -Raw -Encoding UTF8|ConvertFrom-Json
$routing=[System.Data.Common.DbConnectionStringBuilder]::new();$routing.set_ConnectionString($baseConfig.ConnectionStrings.DefaultConnection)
$serverKey=if($routing.ContainsKey('Server')){'Server'}else{'Data Source'};$databaseKey=if($routing.ContainsKey('Database')){'Database'}else{'Initial Catalog'}
if($routing.get_Item($serverKey) -ne 'KHACDUC204\SQLEXPRESS' -or $routing.get_Item($databaseKey) -ne 'KD_Restaurant'){throw 'Package database target mismatch'}
$envKeys=$smtpKeys+@('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT','DatabaseMaintenance__RunSeederOnStartup','PaymentDemo__Enabled','MomoPayment__NewPaymentsEnabled','LaunchBrowserOnStartup')
$prior=@{};foreach($key in $envKeys){$prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process')}
$stamp=[DateTime]::UtcNow.ToString('yyyyMMdd_HHmmss_fff')
$stdout=Join-Path $root "docs/runtime/BookingWorkflowGmail_$stamp.stdout.log";$stderr=Join-Path $root "docs/runtime/BookingWorkflowGmail_$stamp.stderr.log"
$result=[ordered]@{OldListenerAbsent=$true;SelfCancelEnabled=$true;OutboxWorkerEnabled=$true;EmailEventTypes=@(1,2);LateEmailDeferred=$true;LegacyBookingHighWatermark=$boundary;Package=$package;AssemblySha256=(Get-FileHash (Join-Path $package 'KD_Restaurant.dll')).Hash;NewProcessId=$null;Serving=$false;Environment='Production';SmtpConfigured=$true;PasswordLogged=$false;Stdout=$stdout;Stderr=$stderr;RollbackStarted=$false;Error=$null}
function Start-Release([string]$folder,[bool]$workflow){
 $workflowFlag=$workflow.ToString().ToLowerInvariant()
 $arguments=@((Join-Path $folder 'KD_Restaurant.dll'),'--urls','http://localhost:5123','--environment','Production','--contentRoot',$folder,
 '--DatabaseMaintenance:RunSeederOnStartup=false','--PaymentDemo:Enabled=false','--MomoPayment:NewPaymentsEnabled=false','--LaunchBrowserOnStartup=false',
 "--BookingWorkflow:SelfCancelEnabled=$workflowFlag","--BookingWorkflow:OutboxWorkerEnabled=$workflowFlag","--BookingWorkflow:LegacyBookingHighWatermark=$boundary")
 Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList $arguments -WorkingDirectory $folder -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
}
try{
 foreach($key in $smtpKeys){[Environment]::SetEnvironmentVariable($key,$smtp[$key],'Process')}
 foreach($key in @('ASPNETCORE_ENVIRONMENT','DOTNET_ENVIRONMENT')){[Environment]::SetEnvironmentVariable($key,'Production','Process')}
 foreach($key in @('DatabaseMaintenance__RunSeederOnStartup','PaymentDemo__Enabled','MomoPayment__NewPaymentsEnabled','LaunchBrowserOnStartup')){[Environment]::SetEnvironmentVariable($key,'false','Process')}
 if(@(Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue).Count -gt 0){throw 'Port ownership changed immediately before start'}
 $process=Start-Release $package $true;$result.NewProcessId=$process.Id
 for($i=0;$i -lt 40;$i++){$process.Refresh();if($process.HasExited){throw 'New application exited; inspect private logs'};if(@(Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue|Where-Object OwningProcess -eq $process.Id).Count -gt 0){$result.Serving=$true;break};Start-Sleep -Milliseconds 400}
 if(!$result.Serving){throw 'New application failed to listen'}
 $http=Invoke-WebRequest -Uri 'http://localhost:5123/Account/Login' -UseBasicParsing -TimeoutSec 20
 if($http.StatusCode -ne 200){throw 'Startup HTTP check failed'}
 $result.StartedAtUtc=$process.StartTime.ToUniversalTime().ToString('O');$result.HttpLogin=200
}catch{
 $result.Error=$_.Exception.Message
 if($process -and !$process.HasExited){
  # This helper owns only this newly started PID. Never kill a previous/user process.
  if($process.CloseMainWindow()){[void]$process.WaitForExit(5000)}
  if(!$process.HasExited){Stop-Process -Id $process.Id;[void]$process.WaitForExit(5000)}
 }
 if(@(Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue).Count -eq 0){
  $stdout=Join-Path $root "docs/runtime/BookingWorkflowRollback_$stamp.stdout.log";$stderr=Join-Path $root "docs/runtime/BookingWorkflowRollback_$stamp.stderr.log"
  $restored=Start-Release $rollback $false;$result.RollbackStarted=$true;$result.RollbackProcessId=$restored.Id
 }
 throw
}finally{
 foreach($key in $envKeys){[Environment]::SetEnvironmentVariable($key,$prior[$key],'Process')}
 $smtp.Clear();$result|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $receipt -Encoding UTF8;$result|ConvertTo-Json -Depth 6
}
