param([ValidateSet('DDL','Assignments')][string]$Stage)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Data
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$sqlPath=Join-Path $PSScriptRoot 'KD_Restaurant_UserBranch_Proposal.sql'
$bytes=[IO.File]::ReadAllBytes($sqlPath)
$sha=[Security.Cryptography.SHA256]::Create()
try {$hash=([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','')} finally {$sha.Dispose()}
if($hash -cne '75EED3433FADCCB16D962ABEB9BA3DF32B0BE68B1E93A19E07C59B08C123603D') {throw 'Approved SQL hash mismatch'}
$backup='D:\SQL Backup\KD_Res\KD_Restaurant_Pre_UserBranch_20261124.bak'
$backupFile=Get-Item -LiteralPath $backup
$backupHash=(Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash
$receipt=Join-Path $root ('docs\UserBranch'+$Stage+'_'+(Get-Date -Format 'yyyyMMdd_HHmmss')+'.json')
$record=[ordered]@{Stage=$Stage;Server='KHACDUC204\SQLEXPRESS';Database='KD_Restaurant';SqlSHA256=$hash;Backup=$backup;BackupBytes=$backupFile.Length;BackupSHA256=$backupHash;BackupVerification='VERIFYONLY WITH CHECKSUM and Google Drive hash verified by user';Submitted=$false;Status='Preflight';StartedAt=(Get-Date).ToString('o')}
function Save-Receipt {[IO.File]::WriteAllText($receipt,($record|ConvertTo-Json -Depth 12),(New-Object Text.UTF8Encoding($false)))}
$connection=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10;Application Name=KD_UserBranch_Authorized_Deployment'
function Read-Table([string]$query) {
    $cmd=$connection.CreateCommand(); $cmd.CommandText=$query; $cmd.CommandTimeout=90
    $adapter=New-Object System.Data.SqlClient.SqlDataAdapter $cmd
    $table=New-Object System.Data.DataTable; [void]$adapter.Fill($table); return ,$table
}
function Counts {
    $result=[ordered]@{}
    $tables=Read-Table 'SELECT SCHEMA_NAME(schema_id) AS SchemaName,name FROM sys.tables WHERE is_ms_shipped=0 ORDER BY SCHEMA_NAME(schema_id),name;'
    foreach($t in $tables.Rows) {
        $schema=([string]$t.SchemaName).Replace(']',']]'); $name=([string]$t.name).Replace(']',']]')
        $data=Read-Table ('SELECT COUNT_BIG(*) AS Records FROM ['+$schema+'].['+$name+'];')
        $result[$t.SchemaName+'.'+$t.name]=[long]$data.Rows[0].Records
    }
    return $result
}
function Read-DeploymentMigrationHistory {return @((Read-Table 'SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;').Rows | ForEach-Object {$_.MigrationId+'|'+$_.ProductVersion})}
function Fingerprints {
    $query=@'
SELECT N'tblBooking' AS TableName,COUNT_BIG(*) AS Records,CHECKSUM_AGG(BINARY_CHECKSUM(IdBooking,IdBranch,IdCustomer,IdTable,IdStatus,isActive,BookingDate,ServiceStartedAtUtc,ServiceEndedAtUtc,FinishedByUserId)) AS Fingerprint FROM dbo.tblBooking
UNION ALL SELECT N'tblOrder',COUNT_BIG(*),CHECKSUM_AGG(BINARY_CHECKSUM(IdOrder,IdBooking,IdCustomer,IdTable,TotalAmount,TotalCost,RedeemAmount,PointsRedeemed,PointsEarned,PaymentTime,Status)) FROM dbo.tblOrder
UNION ALL SELECT N'tblOrder_detail',COUNT_BIG(*),CHECKSUM_AGG(BINARY_CHECKSUM(Id,IdOrder,IdMenuItem,Quantity,PriceSale,Amount)) FROM dbo.tblOrder_detail
UNION ALL SELECT N'tblMomoPayment',COUNT_BIG(*),CHECKSUM_AGG(BINARY_CHECKSUM(Id,IdOrder,Amount,State,TransId,ResultCode)) FROM dbo.tblMomoPayment;
'@
    return @((Read-Table $query).Rows | ForEach-Object {$_.TableName+'|'+$_.Records+'|'+$_.Fingerprint})
}
function Assert-Actors {
    $users=Read-Table 'SELECT u.IdUser,u.UserName,u.IdRole,r.RoleName,u.IsActive FROM dbo.tblUser u LEFT JOIN dbo.tblRole r ON r.IdRole=u.IdRole WHERE u.IdUser IN(11,14,15,17) ORDER BY u.IdUser;'
    $expected=@(@(11,'admin',1,'Admin'),@(14,'duc',3,'Manager'),@(15,'ckduc',4,'Staff'),@(17,'test',4,'Staff'))
    if($users.Rows.Count -ne 4) {throw 'Approved user missing'}
    for($i=0;$i -lt 4;$i++) {$u=$users.Rows[$i]; $x=$expected[$i]; if($u.IdUser -ne $x[0] -or $u.UserName -cne $x[1] -or $u.IdRole -ne $x[2] -or $u.RoleName -cne $x[3] -or -not $u.IsActive) {throw 'Approved user differs'}}
    $b=Read-Table 'SELECT IdBranch,BranchName,IsActive FROM dbo.tblBranch WHERE IdBranch IN(1,2) ORDER BY IdBranch;'
    if($b.Rows.Count -ne 2 -or $b.Rows[0].IdBranch -ne 1 -or $b.Rows[0].BranchName -cne 'CS1-KDRes' -or -not $b.Rows[0].IsActive -or $b.Rows[1].IdBranch -ne 2 -or $b.Rows[1].BranchName -cne 'CS2-KDRes' -or -not $b.Rows[1].IsActive) {throw 'Approved branch differs'}
}
try {
    $connection.Open()
    $target=(Read-Table "SELECT DB_NAME() AS DatabaseName,CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,state_desc,is_read_only,@@TRANCOUNT AS Transactions FROM sys.databases WHERE database_id=DB_ID();").Rows[0]
    if($target.DatabaseName -cne 'KD_Restaurant' -or $target.ServerName -cne 'KHACDUC204\SQLEXPRESS' -or $target.state_desc -ne 'ONLINE' -or $target.is_read_only -or $target.Transactions -ne 0) {throw 'Target or transaction preflight failed'}
    Assert-Actors
    $exists=(Read-Table "SELECT OBJECT_ID(N'dbo.tblUserBranch',N'U') AS Id;").Rows[0].Id
    if($Stage -eq 'DDL' -and $exists -isnot [DBNull]) {throw 'Table already exists; no DDL submitted'}
    if($Stage -eq 'Assignments' -and $exists -is [DBNull]) {throw 'Assignment table missing'}
    $before=Counts; $historyBefore=Read-DeploymentMigrationHistory; $moneyBefore=Fingerprints
    $record['CountsBefore']=$before; $record['HistoryBefore']=$historyBefore; $record['FinancialFingerprintsBefore']=$moneyBefore
    Save-Receipt
    $command=$connection.CreateCommand(); $command.CommandTimeout=120
    if($Stage -eq 'DDL') {
        # The approved bytes, without rewriting or adding an outer transaction.
        $command.CommandText=[Text.Encoding]::UTF8.GetString($bytes)
    } else {
        $command.CommandText=@'
SET XACT_ABORT ON;
IF DB_NAME() <> N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) <> N'KHACDUC204\SQLEXPRESS' THROW 51100,'Wrong target',1;
IF @@TRANCOUNT <> 0 THROW 51101,'Unexpected open transaction',1;
BEGIN TRY
    BEGIN TRANSACTION;
    IF (SELECT COUNT(*) FROM dbo.tblUser u WITH(UPDLOCK,HOLDLOCK) JOIN dbo.tblRole r ON r.IdRole=u.IdRole WHERE u.IsActive=1 AND
        ((u.IdUser=11 AND u.UserName=N'admin' AND u.IdRole=1 AND r.RoleName=N'Admin') OR
         (u.IdUser=14 AND u.UserName=N'duc' AND u.IdRole=3 AND r.RoleName=N'Manager') OR
         (u.IdUser=15 AND u.UserName=N'ckduc' AND u.IdRole=4 AND r.RoleName=N'Staff') OR
         (u.IdUser=17 AND u.UserName=N'test' AND u.IdRole=4 AND r.RoleName=N'Staff'))) <> 4
        THROW 51102,'User approval differs',1;
    IF (SELECT COUNT(*) FROM dbo.tblBranch WITH(UPDLOCK,HOLDLOCK) WHERE IsActive=1 AND
        ((IdBranch=1 AND BranchName=N'CS1-KDRes') OR (IdBranch=2 AND BranchName=N'CS2-KDRes'))) <> 2
        THROW 51103,'Branch approval differs',1;
    IF EXISTS (SELECT 1 FROM dbo.tblUserBranch WITH(UPDLOCK,HOLDLOCK) WHERE IsActive<>1 OR
        NOT ((IdUser=14 AND IdBranch IN(1,2)) OR (IdUser=15 AND IdBranch=1) OR (IdUser=17 AND IdBranch=2)))
        THROW 51104,'Unexpected existing assignment; no changes allowed',1;
    INSERT INTO dbo.tblUserBranch(IdUser,IdBranch)
    SELECT expected.IdUser,expected.IdBranch FROM (VALUES(14,1),(14,2),(15,1),(17,2)) expected(IdUser,IdBranch)
    WHERE NOT EXISTS(SELECT 1 FROM dbo.tblUserBranch existing WITH(UPDLOCK,HOLDLOCK)
        WHERE existing.IdUser=expected.IdUser AND existing.IdBranch=expected.IdBranch);
    IF (SELECT COUNT(*) FROM dbo.tblUserBranch)<>4 OR EXISTS(SELECT 1 FROM dbo.tblUserBranch a
        LEFT JOIN dbo.tblUser u ON u.IdUser=a.IdUser LEFT JOIN dbo.tblBranch b ON b.IdBranch=a.IdBranch
        LEFT JOIN dbo.tblRole r ON r.IdRole=u.IdRole WHERE a.IsActive<>1 OR u.IdUser IS NULL OR b.IdBranch IS NULL OR r.RoleName=N'Customer')
        THROW 51105,'Assignment postcondition failed',1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
'@
    }
    $record['Submitted']=$true; $record['Status']='Submitted once'; Save-Receipt
    [void]$command.ExecuteNonQuery()
    $record['Status']='COMMIT returned successfully'; $record['FinishedAt']=(Get-Date).ToString('o'); Save-Receipt
    # Read transaction state in a standalone statement, before metadata queries open their own statement transaction.
    $state=(Read-Table 'SELECT @@TRANCOUNT AS Transactions,XACT_STATE() AS TransactionState;').Rows[0]
    if($state.Transactions -ne 0 -or $state.TransactionState -ne 0) {throw 'Unexpected open transaction after command'}
    $tableInfo=(Read-Table "SELECT object_id,create_date FROM sys.tables WHERE object_id=OBJECT_ID(N'dbo.tblUserBranch',N'U');").Rows[0]
    $rows=Read-Table 'SELECT IdUser,IdBranch,IsActive,AssignedAtUtc FROM dbo.tblUserBranch ORDER BY IdUser,IdBranch;'
    if(($Stage -eq 'DDL' -and $rows.Rows.Count -ne 0) -or ($Stage -eq 'Assignments' -and $rows.Rows.Count -ne 4)) {throw 'New table row count mismatch; do not retry'}
    $after=Counts
    foreach($key in $before.Keys) {if($key -ne 'dbo.tblUserBranch' -and $before[$key] -ne $after[$key]) {throw ('Existing row count changed: '+$key)}}
    $historyAfter=Read-DeploymentMigrationHistory; $moneyAfter=Fingerprints
    if(($historyBefore -join '|') -cne ($historyAfter -join '|') -or ($moneyBefore -join '|') -cne ($moneyAfter -join '|')) {throw 'History or financial fingerprint differs; stop'}
    $record['ObjectId']=[int]$tableInfo.object_id; $record['ObjectCreatedAt']=$tableInfo.create_date.ToString('o')
    $record['RowCount']=$rows.Rows.Count; $record['TransactionCountAfter']=0; $record['LegacyCountsUnchanged']=$true
    $record['HistoryUnchanged']=$true; $record['FinancialFingerprintsUnchanged']=$true; $record['CountsAfter']=$after
    $record['Rows']=@($rows.Rows | ForEach-Object {[ordered]@{IdUser=[int]$_.IdUser;IdBranch=[int]$_.IdBranch;IsActive=[bool]$_.IsActive;AssignedAtUtc=$_.AssignedAtUtc.ToString('o')}})
    Save-Receipt
    [pscustomobject]@{Stage=$Stage;Status=$record.Status;ObjectId=$record.ObjectId;Rows=$record.RowCount;Transactions=0;LegacyTables=$before.Count;LegacyCountsUnchanged=$true;HistoryUnchanged=$true;FinancialFingerprintsUnchanged=$true;Evidence=$receipt}|ConvertTo-Json
} catch {
    $record['Error']=$_.Exception.Message
    if($connection.State -eq 'Open') {try {
        $failure=(Read-Table 'SELECT @@TRANCOUNT AS Transactions,XACT_STATE() AS TransactionState;').Rows[0]
        $record['FailureTransactions']=[int]$failure.Transactions; $record['FailureTransactionState']=[int]$failure.TransactionState
        $record['FailureTableExists']=((Read-Table "SELECT OBJECT_ID(N'dbo.tblUserBranch',N'U') AS Id;").Rows[0].Id -isnot [DBNull])
    } catch {$record['FailureStateUnavailable']=$true}}
    Save-Receipt; throw
} finally {$connection.Dispose()}
