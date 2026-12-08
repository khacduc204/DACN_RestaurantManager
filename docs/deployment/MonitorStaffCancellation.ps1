# Resume read-only monitoring of the already-started PID. Does not restart or replay activation.
$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$receipt=Get-Content (Join-Path $root 'docs/deployment/StaffCancellationActivationReceipt_20261130.json') -Raw -Encoding UTF8|ConvertFrom-Json
$preflight=Get-Content (Join-Path $root 'docs/deployment/StaffCancellationProductionPreflight_20261130.json') -Raw -Encoding UTF8|ConvertFrom-Json
$expected=@($preflight.Outbox|Where-Object Status -eq 0|ForEach-Object {$_.OutboxId})
$result=[ordered]@{ObservedAtUtc=$null;ProcessId=$receipt.NewPid;StartupVerified=$false;Rows=@();AllExpectedSent=$false;StoppedForFailure=$false}
$c=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Application Name=AssignTableEmailMonitorReadOnly'
try{
 $c.Open();$q=$c.CreateCommand();$q.CommandTimeout=10
 $q.CommandText='SELECT Id,BookingId,EventType,Status,AttemptCount,LastAttemptAtUtc,SentAtUtc,LastErrorCode FROM dbo.tblBookingEmailOutbox ORDER BY CreatedAtUtc'
 for($iteration=0;$iteration -lt 25;$iteration++){
  $rows=@();$r=$q.ExecuteReader();while($r.Read()){
   $rows+=[pscustomobject]@{OutboxId=[string]$r.GetGuid(0);BookingId=$r.GetInt32(1);EventType=[int]$r.GetByte(2);Status=[int]$r.GetByte(3);AttemptCount=$r.GetInt32(4);LastAttemptAtUtc=if($r.IsDBNull(5)){$null}else{$r.GetDateTime(5).ToString('O')};SentAtUtc=if($r.IsDBNull(6)){$null}else{$r.GetDateTime(6).ToString('O')};LastErrorCode=if($r.IsDBNull(7)){$null}else{$r.GetString(7)}}
  };$r.Close();$result.Rows=$rows;$result.ObservedAtUtc=[DateTime]::UtcNow.ToString('O')
  $log=[string](Get-Content -LiteralPath $receipt.Stdout -Raw -Encoding UTF8)
  $live=Get-CimInstance Win32_Process -Filter "ProcessId=$($receipt.NewPid)"
  if(!$live -or !$live.CommandLine.Contains($receipt.Package)){throw 'New PID identity changed/missing; no other process touched'}
  if(@($rows|Where-Object {$_.Status -in @(3,4)}).Count -gt 0 -or $log -match 'Booking email worker failed'){
   Stop-Process -Id $receipt.NewPid;$result.StoppedForFailure=$true
   throw 'SMTP Failed/NeedsReview or Worker failure; owned host stopped, no retries/data fixes'
  }
  $result.StartupVerified=($log -match 'SelfCancel=True, LegacyBoundary=4059, OutboxWorker=True, SmtpConfigured=True, EmailEventTypes=1,2' -and $log -match 'Hosting environment: Production')
  $sentExpected=@($rows|Where-Object {$_.OutboxId -in $expected -and $_.Status -eq 2}).Count
  $result.AllExpectedSent=($sentExpected -eq $expected.Count)
  if($result.AllExpectedSent -and $result.StartupVerified){break}
  Start-Sleep -Milliseconds 2000
 }
}finally{$c.Dispose();$result|ConvertTo-Json -Depth 8|Set-Content (Join-Path $root 'docs/deployment/StaffCancellationProductionResult_20261130.json') -Encoding UTF8}
$result|ConvertTo-Json -Depth 8
if(!$result.AllExpectedSent -or !$result.StartupVerified){throw 'Monitoring incomplete; do not claim all messages sent'}
