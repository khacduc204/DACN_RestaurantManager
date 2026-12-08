$ErrorActionPreference = 'Stop'
$root = 'D:\DACN\KD_Restaurant\KD_Restaurant'
$sqlPath = Join-Path $root 'docs/sql/KD_Restaurant_PromotionFullQuota_FinalReview.sql'
$expectedHash = 'F6ADC7FC5E779C9BAA06E8CA4D9DA46346FB0FC681BAD128592BF9765B585140'
if ((Get-FileHash -LiteralPath $sqlPath -Algorithm SHA256).Hash -cne $expectedHash) { throw 'Reviewed SQL hash mismatch; stop.' }
$script = [IO.File]::ReadAllText($sqlPath)
if ($script -match '(?im)^\s*GO\s*$' -or $script -match '(?im)^\s*(INSERT|UPDATE|DELETE|MERGE|DROP)\s' -or $script.Contains('tblPaymentTender')) { throw 'Unexpected script scope.' }
$backup = Get-Content (Join-Path $root 'docs/ProductionDeploymentBackup.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if (!$backup.BackupCreated -or $backup.VerifyOnly -ne 'PASS WITH CHECKSUM' -or $backup.Database -cne 'KD_Restaurant') { throw 'Existing verified backup evidence is not valid; no new backup requested.' }
$connection = [System.Data.SqlClient.SqlConnection]::new('Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15')
$result = [ordered]@{ Script='docs/sql/KD_Restaurant_PromotionFullQuota_FinalReview.sql'; Sha256=$expectedHash; ExistingBackup=$backup.Path; NewBackupCreated=$false; DdlCommitted=$false; BusinessDmlExecuted=$false; HistoryWritten=$false; DemoScriptExecuted=$false; Error=$null }
function Read-Json([string]$sql) {
    $command=$connection.CreateCommand();$command.CommandText=$sql
    try { [string]$command.ExecuteScalar() } finally { $command.Dispose() }
}
function Read-SafeRows([string]$sql) {
    $command=$connection.CreateCommand();$command.CommandText=$sql
    try {
        $table=[System.Data.DataTable]::new();$table.Load($command.ExecuteReader())
        foreach($row in $table.Rows){$record=[ordered]@{};foreach($column in $table.Columns){$value=$row[$column.ColumnName];if($value -is [DBNull]){$value=$null};if($value -is [datetime]){$value=$value.ToString('O')};$record[$column.ColumnName]=$value};[pscustomobject]$record}
    } finally {$command.Dispose()}
}
function Protected-Digests {
    @(Read-SafeRows @'
SELECT N'Order4043' AS ObjectName,CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.tblOrder WHERE IdOrder=4043 FOR JSON PATH,INCLUDE_NULL_VALUES)),2) AS Digest
UNION ALL SELECT N'Payment4043',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.tblMomoPayment WHERE IdOrder=4043 ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
UNION ALL SELECT N'Snapshot4043',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.tblOrderPromotion WHERE IdOrder=4043 FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
UNION ALL SELECT N'Booking4053',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.tblBooking WHERE IdBooking=4053 FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
UNION ALL SELECT N'OrderLines4043',CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.tblOrder_detail WHERE IdOrder=4043 ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2);
'@)
}
try {
    $connection.Open()
    $identity=@(Read-SafeRows "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,DB_NAME() AS DatabaseName,CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS State,@@TRANCOUNT AS Transactions,SYSUTCDATETIME() AS CapturedAtUtc")
    if($identity.Count -ne 1 -or $identity[0].ServerName -cne 'KHACDUC204\SQLEXPRESS' -or $identity[0].DatabaseName -cne 'KD_Restaurant' -or $identity[0].State -ne 'ONLINE' -or $identity[0].Transactions -ne 0){throw 'Target/state/transaction guard failed.'}
    $result.Identity=$identity
    $before=Protected-Digests
    $historyBefore=Read-Json 'SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH'
    $result.ProtectedBefore=$before
    $command=$connection.CreateCommand();$command.CommandText=$script;$command.CommandTimeout=120
    try { [void]$command.ExecuteNonQuery();$result.DdlCommitted=$true } finally {$command.Dispose()}
    $after=Protected-Digests
    $historyAfter=Read-Json 'SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH'
    $result.ProtectedAfter=$after
    $result.ProtectedObjectsUnchanged=(($before|ConvertTo-Json -Compress) -ceq ($after|ConvertTo-Json -Compress))
    $result.HistoryUnchanged=($historyBefore -ceq $historyAfter)
    $result.Columns=@(Read-SafeRows "SELECT OBJECT_NAME(c.object_id) AS TableName,c.name,TYPE_NAME(c.system_type_id) AS DataType,c.is_nullable,c.is_identity,c.default_object_id,c.scale FROM sys.columns c WHERE (c.object_id=OBJECT_ID(N'dbo.tblPromotion') AND c.name IN(N'MaxUsesPerCustomer',N'MaxTotalUses')) OR c.object_id=OBJECT_ID(N'dbo.tblPromotionUsage') ORDER BY TableName,c.column_id")
    $result.ForeignKeys=@(Read-SafeRows "SELECT name,is_disabled,is_not_trusted,delete_referential_action_desc FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.tblPromotionUsage') ORDER BY name")
    $result.Checks=@(Read-SafeRows "SELECT name,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblPromotionUsage') OR (parent_object_id=OBJECT_ID(N'dbo.tblPromotion') AND name IN(N'CK_tblPromotion_MaxTotalUses',N'CK_tblPromotion_MaxUsesPerCustomer')) ORDER BY name")
    $result.Indexes=@(Read-SafeRows "SELECT name,is_primary_key,is_unique,is_disabled,filter_definition FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND index_id>0 ORDER BY name")
    $result.FinalState=@(Read-SafeRows "SELECT CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS DatabaseState,@@TRANCOUNT AS Transactions,(SELECT COUNT(*) FROM dbo.tblPromotionUsage) AS UsageRows,(SELECT State FROM dbo.tblMomoPayment WHERE Id=2 AND IdOrder=4043) AS Payment2State,(SELECT CASE WHEN PaymentTime IS NULL THEN 0 ELSE 1 END FROM dbo.tblOrder WHERE IdOrder=4043) AS Order4043HasPaymentTime,SYSUTCDATETIME() AS CapturedAtUtc")
    if(!$result.ProtectedObjectsUnchanged -or !$result.HistoryUnchanged){throw 'Protected objects/history changed during deployment window; stop all further deployment and investigate. No automatic repair.'}
    if($result.Columns.Count -ne 8 -or $result.ForeignKeys.Count -ne 3 -or $result.Checks.Count -ne 4 -or $result.Indexes.Count -ne 4 -or $result.FinalState[0].UsageRows -ne 0 -or $result.FinalState[0].Transactions -ne 0){throw 'Postflight count/state mismatch; DDL has committed. Stop; do not replay or automatically drop.'}
} catch {
    $result.Error=$_.Exception.Message
    if($connection.State -eq 'Open'){$result.TransactionStatus=@(Read-SafeRows 'SELECT @@TRANCOUNT AS Transactions,XACT_STATE() AS XactState')}
    throw
} finally {
    $result|ConvertTo-Json -Depth 8|Set-Content (Join-Path $root 'docs/PromotionProductionSchemaDeployment.json') -Encoding UTF8
    [ordered]@{DdlCommitted=$result.DdlCommitted;ProtectedObjectsUnchanged=$result.ProtectedObjectsUnchanged;HistoryUnchanged=$result.HistoryUnchanged;FinalState=$result.FinalState;Error=$result.Error}|ConvertTo-Json -Depth 5
    $connection.Dispose()
}
