param([string]$EvidencePath='docs/deployment/AssignTableEmailProductionPreflight_20261130.json')
# Read-only production preflight. Never sends mail or changes database/business state.
$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$connection=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Application Name=AssignTableEmailPreflight'
$result=[ordered]@{ObservedAtUtc=[DateTime]::UtcNow.ToString('O');Target=$null;Outbox=@();Blockers=@();LatestFullBackup=$null}
try {
 $connection.Open()
 $command=$connection.CreateCommand();$command.CommandTimeout=20
 $command.CommandText="SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,DB_NAME() AS DatabaseName,CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS DatabaseStatus"
 $reader=$command.ExecuteReader();[void]$reader.Read()
 $result.Target=@{Server=$reader.GetString(0);Database=$reader.GetString(1);Status=$reader.GetString(2)};$reader.Close()
 if($result.Target.Server -cne 'KHACDUC204\SQLEXPRESS' -or $result.Target.Database -cne 'KD_Restaurant' -or $result.Target.Status -ne 'ONLINE'){throw 'Wrong database target/state'}
 $command.CommandText=@'
SELECT e.Id,e.BookingId,e.EventType,e.Status,e.AttemptCount,e.CreatedAtUtc,e.LastAttemptAtUtc,e.SentAtUtc,e.LockedUntilUtc,e.LastErrorCode,e.Recipient,e.Subject,e.HtmlBody,
 b.IdBooking AS ExistingBooking,b.IdBranch,b.IdStatus AS BookingStatus,b.isActive,b.BookingDate,b.TimeSlot,b.NumberGuests,b.IdTable,
 br.BranchName,br.IsActive AS BranchActive,c.FirstTableId,c.ConfirmedByUserId,c.ConfirmedAtUtc,
 t.TableName AS FirstTableName,a.IdBranch AS FirstTableBranch,u.IdUser AS ExistingActor,
 ca.BookingId AS CancellationBooking,ca.CancelledAtUtc,
 (SELECT COUNT_BIG(*) FROM dbo.tblBookingEmailOutbox d WHERE d.BookingId=e.BookingId AND d.EventType=e.EventType) AS EventCopies
FROM dbo.tblBookingEmailOutbox e
LEFT JOIN dbo.tblBooking b ON b.IdBooking=e.BookingId
LEFT JOIN dbo.tblBranch br ON br.IdBranch=b.IdBranch
LEFT JOIN dbo.tblBookingConfirmation c ON c.BookingId=e.BookingId
LEFT JOIN dbo.tblTables t ON t.IdTable=c.FirstTableId
LEFT JOIN dbo.tblArea a ON a.IdArea=t.IdArea
LEFT JOIN dbo.tblUser u ON u.IdUser=c.ConfirmedByUserId
LEFT JOIN dbo.BookingCancellation ca ON ca.BookingId=e.BookingId
ORDER BY e.CreatedAtUtc,e.Id
'@
 $data=New-Object System.Data.DataTable;$adapter=New-Object System.Data.SqlClient.SqlDataAdapter $command;[void]$adapter.Fill($data)
 foreach($row in $data.Rows) {
  $issues=@();$pending=[int]$row.Status -eq 0
  $summary=[ordered]@{OutboxId=[string]$row.Id;BookingId=[int]$row.BookingId;EventType=[int]$row.EventType;Status=[int]$row.Status;AttemptCount=[int]$row.AttemptCount;CreatedAtUtc=([DateTime]$row.CreatedAtUtc).ToString('O');LastAttemptAtUtc=$null;SentAtUtc=$null;LastErrorCode=$null;PendingChecks=$null}
  foreach($field in @('LastAttemptAtUtc','SentAtUtc')){if($row[$field] -ne [DBNull]::Value){$summary[$field]=([DateTime]$row[$field]).ToString('O')}}
  if($row.LastErrorCode -ne [DBNull]::Value){$summary.LastErrorCode=[string]$row.LastErrorCode}
  if([int]$row.EventType -notin @(1,2)){$issues+='Unsupported event type'}
  if([int]$row.Status -in @(1,4)){$issues+='Sending/NeedsReview requires review before activation'}
  if([long]$row.EventCopies -ne 1){$issues+='Duplicate event'}
  if($pending) {
   if($row.ExistingBooking -eq [DBNull]::Value){$issues+='Missing Booking'}
   if($row.IsNull('BranchActive') -or !$row.BranchActive){$issues+='Inactive/missing branch'}
   $validRecipient=$false
   try{$address=New-Object System.Net.Mail.MailAddress ([string]$row.Recipient);$validRecipient=([string]$row.Recipient).Length -le 254 -and $address.Address -ceq ([string]$row.Recipient).Trim()}catch{}
   if(!$validRecipient){$issues+='Invalid recipient snapshot'}
   if([int]$row.AttemptCount -ne 0 -or $row.LastAttemptAtUtc -ne [DBNull]::Value -or $row.SentAtUtc -ne [DBNull]::Value -or $row.LockedUntilUtc -ne [DBNull]::Value){$issues+='Previously attempted Pending needs explicit review'}
   $body=[System.Net.WebUtility]::HtmlDecode([string]$row.HtmlBody)
   $contentValid=$body.Contains("Mã đặt bàn: $($row.BookingId)") -and
    $body.Contains("Chi nhánh: $($row.BranchName)") -and
    $body.Contains("Ngày đến: $(([DateTime]$row.BookingDate).ToString('dd/MM/yyyy'))") -and
    $body.Contains("Giờ đến: $($row.TimeSlot)") -and $body.Contains("Số khách: $($row.NumberGuests)") -and
    ([string]$row.Subject).Contains("#"+[string]$row.BookingId)
   if(!$contentValid){$issues+='Content snapshot differs from Booking branch/date/time/guests/id'}
   if([int]$row.EventType -eq 1){
    if($row.FirstTableId -eq [DBNull]::Value -or $row.ExistingActor -eq [DBNull]::Value -or $row.ConfirmedAtUtc -eq [DBNull]::Value){$issues+='Missing confirmation evidence'}
    if($row.FirstTableBranch -eq [DBNull]::Value -or $row.FirstTableBranch -ne $row.IdBranch){$issues+='Confirmation table branch mismatch'}
    if($row.IdTable -eq [DBNull]::Value -or $row.IdTable -ne $row.FirstTableId){$issues+='Snapshot table is no longer current; needs review before activation'}
    if(!$row.isActive -or [int]$row.BookingStatus -notin @(1,2)){$issues+='Booking no longer eligible for confirmation email'}
    if(!$body.Contains("Bàn được bố trí: $($row.FirstTableName)")){$issues+='Table content mismatch'}
   }else{
    if($row.CancellationBooking -eq [DBNull]::Value -or $row.isActive -or [int]$row.BookingStatus -ne 3){$issues+='Invalid cancellation evidence/state'}
   }
   $summary.PendingChecks=@{RecipientValid=$validRecipient;ContentMatches=$contentValid;Issues=$issues;Passed=($issues.Count -eq 0)}
  }
  foreach($issue in $issues){$result.Blockers+="Outbox $($row.Id) / Booking $($row.BookingId): $issue"}
  $result.Outbox+=[pscustomobject]$summary
 }
 $command.CommandText="SELECT TOP(1) bs.backup_finish_date,bs.is_copy_only,bs.has_backup_checksums,bmf.physical_device_name,bs.backup_size FROM msdb.dbo.backupset bs JOIN msdb.dbo.backupmediafamily bmf ON bmf.media_set_id=bs.media_set_id WHERE bs.database_name=N'KD_Restaurant' AND bs.type='D' ORDER BY bs.backup_finish_date DESC"
 $reader=$command.ExecuteReader();if($reader.Read()){$result.LatestFullBackup=@{FinishServerLocal=$reader.GetDateTime(0).ToString('O');CopyOnly=$reader.GetBoolean(1);Checksum=$reader.GetBoolean(2);Path=$reader.GetString(3);Bytes=[long]$reader.GetDecimal(4)}};$reader.Close()
}finally{$connection.Dispose()}
$result|ConvertTo-Json -Depth 10|Set-Content (Join-Path $root $EvidencePath) -Encoding UTF8
$result|ConvertTo-Json -Depth 10
if($result.Blockers.Count -gt 0){throw 'Preflight blocked. No activation, no emails sent.'}
