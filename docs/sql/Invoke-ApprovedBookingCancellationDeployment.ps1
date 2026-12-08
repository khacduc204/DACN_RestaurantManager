param([Parameter(Mandatory=$true)][ValidateSet('Backup','Deploy')][string]$Stage)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$sqlPath=Join-Path $PSScriptRoot 'KD_Restaurant_BookingCancellation_Review.sql'
$evidencePath=Join-Path $root 'docs\BookingCancellationDeploymentEvidence_20261127.json'
$expectedHash='48EBDB125C5B0934269148B6349F210998DACA73526827B8A2BC69D24A3DEA69'
function NowLocal { [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(7)).ToString('o') }
function Assert-Script {
    if((Get-FileHash -LiteralPath $sqlPath -Algorithm SHA256).Hash -cne $expectedHash){throw 'Approved SQL hash mismatch; stopping without execution.'}
}
function Save-Evidence { [IO.File]::WriteAllText($evidencePath,($script:evidence|ConvertTo-Json -Depth 60),(New-Object Text.UTF8Encoding($false))) }
function New-Connection {
    $c=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Pooling=False;Application Name=ApprovedBookingCancellationDeployment'
    $c.Open();return $c
}
function Query($connection,[string]$sql,[hashtable]$parameters=@{}) {
    $cmd=$connection.CreateCommand();$cmd.CommandText=$sql;$cmd.CommandTimeout=120
    foreach($key in $parameters.Keys){[void]$cmd.Parameters.AddWithValue($key,$parameters[$key])}
    $table=New-Object System.Data.DataTable
    try{$adapter=New-Object System.Data.SqlClient.SqlDataAdapter $cmd;[void]$adapter.Fill($table);return ,$table}finally{$cmd.Dispose()}
}
function Rows($table) {
    return ,@(foreach($row in $table.Rows){$item=[ordered]@{};foreach($col in $table.Columns){$item[$col.ColumnName]=if($row.IsNull($col)){$null}elseif($row[$col] -is [DateTime]){$row[$col].ToString('o')}else{$row[$col]}};[pscustomobject]$item})
}
function Assert-Ready($connection) {
    $target=(Rows (Query $connection @'
SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,DB_NAME() AS DatabaseName,
CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS DatabaseStatus,
CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')) AS Updateability,
@@TRANCOUNT AS TransactionCount,CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath')) AS BackupDirectory;
'@))[0]
    if($target.ServerName -cne 'KHACDUC204\SQLEXPRESS' -or $target.DatabaseName -cne 'KD_Restaurant' -or
        $target.DatabaseStatus -ne 'ONLINE' -or $target.Updateability -ne 'READ_WRITE' -or $target.TransactionCount -ne 0){throw 'Target/state/transaction preflight failed.'}
    $checks=(Rows (Query $connection @'
SELECT
(SELECT COUNT(*) FROM sys.objects WHERE name IN ('BookingCancellation','PK_BookingCancellation','FK_BookingCancellation_tblBooking_BookingId','FK_BookingCancellation_tblUser_CancelledByUserId')) AS ObjectCollisions,
(SELECT COUNT(*) FROM sys.indexes WHERE name='IX_BookingCancellation_CancelledByUserId') AS IndexCollisions,
(SELECT COUNT(*) FROM sys.triggers WHERE parent_class=0 AND is_disabled=0) AS DatabaseDdlTriggers,
(SELECT COUNT(*) FROM sys.server_triggers WHERE is_disabled=0) AS ServerDdlTriggers,
HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION') AS ViewDefinition,
HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE TABLE') AS CreateTable,
HAS_PERMS_BY_NAME('dbo','SCHEMA','ALTER') AS AlterSchema,
HAS_PERMS_BY_NAME('dbo.tblBooking','OBJECT','REFERENCES') AS ReferencesBooking,
HAS_PERMS_BY_NAME('dbo.tblUser','OBJECT','REFERENCES') AS ReferencesUser,
HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','BACKUP DATABASE') AS BackupDatabase,
(SELECT COUNT(*) FROM sys.columns c WHERE ((c.object_id=OBJECT_ID('dbo.tblBooking','U') AND c.name='IdBooking') OR
(c.object_id=OBJECT_ID('dbo.tblUser','U') AND c.name='IdUser')) AND c.system_type_id=56 AND c.user_type_id=56 AND c.is_nullable=0 AND c.is_computed=0) AS CompatibleColumns,
(SELECT COUNT(*) FROM sys.key_constraints k JOIN sys.indexes i ON i.object_id=k.parent_object_id AND i.index_id=k.unique_index_id
WHERE k.type='PK' AND i.is_disabled=0 AND ((k.parent_object_id=OBJECT_ID('dbo.tblBooking','U') AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=k.parent_object_id AND ic.index_id=k.unique_index_id AND ic.key_ordinal=1 AND c.name='IdBooking')) OR
(k.parent_object_id=OBJECT_ID('dbo.tblUser','U') AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=k.parent_object_id AND ic.index_id=k.unique_index_id AND ic.key_ordinal=1 AND c.name='IdUser')))
AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=k.parent_object_id AND ic.index_id=k.unique_index_id AND ic.key_ordinal>0)=1) AS CompatiblePrimaryKeys;
'@))[0]
    foreach($name in @('ObjectCollisions','IndexCollisions','DatabaseDdlTriggers','ServerDdlTriggers')){if($checks.$name -ne 0){throw "Preflight failed: $name"}}
    foreach($name in @('ViewDefinition','CreateTable','AlterSchema','ReferencesBooking','ReferencesUser','BackupDatabase')){if($checks.$name -ne 1){throw "Required permission missing: $name"}}
    if($checks.CompatibleColumns -ne 2 -or $checks.CompatiblePrimaryKeys -ne 2){throw 'Parent PK/type preflight failed.'}
    return [pscustomobject]@{CheckedAt=NowLocal;Target=$target;Checks=$checks}
}
function Snapshot($connection) {
    $tables=Rows (Query $connection "SELECT s.name AS SchemaName,t.name AS TableName,QUOTENAME(s.name)+'.'+QUOTENAME(t.name) AS QuotedName FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id WHERE t.is_ms_shipped=0 ORDER BY s.name,t.name")
    $counts=@(foreach($t in $tables){$count=(Rows (Query $connection ("SELECT COUNT_BIG(*) AS [RowCount] FROM "+$t.QuotedName)))[0].RowCount;[pscustomobject]@{Schema=$t.SchemaName;Table=$t.TableName;Count=$count}})
    $objects=Rows (Query $connection "SELECT o.object_id AS ObjectId,s.name AS SchemaName,o.name AS ObjectName,o.type AS ObjectType,o.parent_object_id AS ParentId,o.modify_date AS ModifiedAt,CONVERT(varchar(64),HASHBYTES('SHA2_256',OBJECT_DEFINITION(o.object_id)),2) AS DefinitionHash FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id WHERE o.is_ms_shipped=0 ORDER BY o.object_id")
    $columns=Rows (Query $connection "SELECT c.object_id AS ObjectId,c.column_id AS ColumnId,c.name AS ColumnName,c.system_type_id AS TypeId,c.user_type_id AS UserTypeId,c.max_length AS MaxLength,c.precision AS PrecisionValue,c.scale AS ScaleValue,c.is_nullable AS IsNullable,c.is_identity AS IsIdentity,c.is_computed AS IsComputed,c.collation_name AS CollationName,c.default_object_id AS DefaultId FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id WHERE t.is_ms_shipped=0 ORDER BY c.object_id,c.column_id")
    $indexes=Rows (Query $connection "SELECT i.object_id AS ObjectId,i.index_id AS IndexId,i.name AS IndexName,i.type AS IndexType,i.is_unique AS IsUnique,i.is_primary_key AS IsPrimaryKey,i.is_disabled AS IsDisabled,i.has_filter AS HasFilter,i.filter_definition AS FilterDefinition,ic.index_column_id AS IndexColumnId,ic.column_id AS ColumnId,ic.key_ordinal AS KeyOrdinal,ic.is_included_column AS IsIncluded,ic.is_descending_key AS IsDescending FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id LEFT JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id WHERE t.is_ms_shipped=0 ORDER BY i.object_id,i.index_id,ic.index_column_id")
    $fks=Rows (Query $connection "SELECT f.object_id AS ObjectId,f.parent_object_id AS ParentId,f.referenced_object_id AS ReferencedId,f.name AS Name,f.is_disabled AS IsDisabled,f.is_not_trusted AS IsNotTrusted,f.delete_referential_action AS DeleteAction,f.update_referential_action AS UpdateAction,fc.constraint_column_id AS Ordinal,fc.parent_column_id AS ColumnId,fc.referenced_column_id AS ReferencedColumnId FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id WHERE f.is_ms_shipped=0 ORDER BY f.object_id,fc.constraint_column_id")
    $history=Rows (Query $connection 'SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId')
    return [pscustomobject]@{TakenAt=NowLocal;RowCounts=$counts;Objects=$objects;Columns=$columns;Indexes=$indexes;ForeignKeys=$fks;History=$history}
}
function Json($value){ConvertTo-Json -InputObject @($value) -Depth 30 -Compress}
Assert-Script
if($Stage -eq 'Backup'){
    if(Test-Path -LiteralPath $evidencePath){throw 'Evidence file already exists; inspect it rather than repeat the operation.'}
    $script:evidence=[pscustomobject]@{Status='BACKUP_IN_PROGRESS';ScriptPath=$sqlPath;ScriptSha256=$expectedHash;StartedAt=NowLocal;BackupPreflight=$null;Backup=$null;Preflight=$null;Before=$null;ExecutionAttempted=$false;ExecutionStartedAt=$null;ExecutionCompletedAt=$null;SqlResult=$null;SqlMessages=@();After=$null;Postflight=$null;Error=$null;RollbackState=$null}
    Save-Evidence
    $connection=$null
    try{
        $connection=New-Connection;$evidence.BackupPreflight=Assert-Ready $connection;Save-Evidence
        $directory=$evidence.BackupPreflight.Target.BackupDirectory
        if([string]::IsNullOrWhiteSpace($directory) -or ![IO.Directory]::Exists($directory)){throw 'Default backup directory missing or not readable. Do not create a directory automatically.'}
        $suffix=[DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(7)).ToString('yyyyMMdd_HHmmss_fff')+'_'+[Guid]::NewGuid().ToString('N').Substring(0,8)
        $path=Join-Path $directory ("KD_Restaurant_Pre_BookingCancellation_"+$suffix+'.bak')
        if([IO.File]::Exists($path)){throw 'Backup file already exists; refusing reuse.'}
        $evidence.Backup=[pscustomobject]@{Path=$path;StartedAt=NowLocal;CompletedAt=$null;SizeBytes=$null;Sha256=$null;Header=$null;VerifyOnlySucceeded=$false;VerifiedAt=$null;Messages=@()};Save-Evidence
        $messages=New-Object 'System.Collections.Generic.List[string]'
        $handler=[System.Data.SqlClient.SqlInfoMessageEventHandler]{param($sender,$eventArgs) foreach($entry in $eventArgs.Errors){$messages.Add($entry.Message)}}
        $connection.add_InfoMessage($handler)
        $command=$connection.CreateCommand();$command.CommandTimeout=600
        $command.CommandText='BACKUP DATABASE [KD_Restaurant] TO DISK=@path WITH COPY_ONLY,CHECKSUM,NOINIT,NOFORMAT,NAME=@name,STATS=10;'
        [void]$command.Parameters.AddWithValue('@path',$path);[void]$command.Parameters.AddWithValue('@name',('Pre BookingCancellation '+$suffix))
        [void]$command.ExecuteNonQuery();$command.Dispose();$evidence.Backup.CompletedAt=NowLocal
        $file=Get-Item -LiteralPath $path
        if($file.Length -le 0){throw 'New backup file is empty.'}
        $evidence.Backup.SizeBytes=$file.Length
        $header=(Rows (Query $connection 'RESTORE HEADERONLY FROM DISK=@path' @{'@path'=$path}))[0]
        if($header.DatabaseName -cne 'KD_Restaurant' -or $header.BackupType -ne 1 -or !$header.IsCopyOnly -or !$header.HasBackupChecksums -or $header.IsDamaged){throw 'Backup header does not match a checksum-protected copy-only full backup.'}
        $evidence.Backup.Header=[pscustomobject]@{DatabaseName=$header.DatabaseName;BackupType=$header.BackupType;IsCopyOnly=$header.IsCopyOnly;HasBackupChecksums=$header.HasBackupChecksums;IsDamaged=$header.IsDamaged;BackupStartDate=$header.BackupStartDate;BackupFinishDate=$header.BackupFinishDate;Position=$header.Position};Save-Evidence
        $command=$connection.CreateCommand();$command.CommandTimeout=600;$command.CommandText='RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM;';[void]$command.Parameters.AddWithValue('@path',$path);[void]$command.ExecuteNonQuery();$command.Dispose()
        $evidence.Backup.VerifyOnlySucceeded=$true;$evidence.Backup.VerifiedAt=NowLocal
        $evidence.Backup.Sha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        $evidence.Backup.Messages=@($messages);$evidence.Status='BACKUP_VERIFIED';Save-Evidence
        [pscustomobject]@{Status=$evidence.Status;Backup=$evidence.Backup}|ConvertTo-Json -Depth 10
    }catch{$evidence.Status='STOPPED_BEFORE_EXECUTION';$evidence.Error=$_.Exception.Message;Save-Evidence;throw}finally{if($connection){$connection.Dispose()}}
    exit
}
$script:evidence=Get-Content -LiteralPath $evidencePath -Raw -Encoding UTF8|ConvertFrom-Json
if($evidence.ExecutionAttempted -or $evidence.Status -notin @('BACKUP_VERIFIED','STOPPED_BEFORE_EXECUTION') -or !$evidence.Backup.VerifyOnlySucceeded){throw 'Deployment cannot be repeated or started without the verified new backup.'}
if($evidence.Status -eq 'STOPPED_BEFORE_EXECUTION'){
    $previous=@()
    if($evidence.PSObject.Properties.Name -contains 'ReadOnlyPreflightIncidents'){$previous=@($evidence.ReadOnlyPreflightIncidents)}
    $previous+= [pscustomobject]@{RecordedAt=NowLocal;Error=$evidence.Error;DdlAttempted=$false;Resolution='Corrected quoted RowCount alias in the read-only inventory helper; approved SQL file unchanged. All preflight conditions will be rechecked.'}
    $evidence|Add-Member -NotePropertyName ReadOnlyPreflightIncidents -NotePropertyValue $previous -Force
    $evidence.Error=$null;Save-Evidence
}
if((Get-Item -LiteralPath $evidence.Backup.Path).Length -ne $evidence.Backup.SizeBytes -or (Get-FileHash -LiteralPath $evidence.Backup.Path -Algorithm SHA256).Hash -cne $evidence.Backup.Sha256){throw 'New backup integrity changed; stopping.'}
$connection=$null
try{
    $connection=New-Connection;$evidence.Preflight=Assert-Ready $connection
    $evidence.Before=Snapshot $connection;Save-Evidence
    Assert-Script
    $scriptText=[IO.File]::ReadAllText($sqlPath)
    $evidence.ExecutionAttempted=$true;$evidence.ExecutionStartedAt=NowLocal;$evidence.Status='EXECUTING_APPROVED_DDL';Save-Evidence
    $messages=New-Object 'System.Collections.Generic.List[string]'
    $handler=[System.Data.SqlClient.SqlInfoMessageEventHandler]{param($sender,$eventArgs) foreach($entry in $eventArgs.Errors){$messages.Add($entry.Message)}}
    $connection.add_InfoMessage($handler)
    $evidence.SqlResult=Rows (Query $connection $scriptText)
    $evidence.ExecutionCompletedAt=NowLocal;$evidence.SqlMessages=@($messages);$evidence.Status='DDL_RETURNED';Save-Evidence
    $evidence.After=Snapshot $connection
    $auditId=[int](Rows (Query $connection "SELECT OBJECT_ID(N'dbo.BookingCancellation',N'U') AS Id"))[0].Id
    $allowedNames=@('BookingCancellation','PK_BookingCancellation','FK_BookingCancellation_tblBooking_BookingId','FK_BookingCancellation_tblUser_CancelledByUserId')
    $newObjects=@($evidence.After.Objects|Where-Object{$_.ObjectId -notin @($evidence.Before.Objects.ObjectId)})
    $beforeIds=@($evidence.Before.Objects.ObjectId)
    $sameObjects=(Json $evidence.Before.Objects) -ceq (Json @($evidence.After.Objects|Where-Object{$_.ObjectId -in $beforeIds}))
    $sameColumns=(Json $evidence.Before.Columns) -ceq (Json @($evidence.After.Columns|Where-Object{$_.ObjectId -ne $auditId}))
    $sameIndexes=(Json $evidence.Before.Indexes) -ceq (Json @($evidence.After.Indexes|Where-Object{$_.ObjectId -ne $auditId}))
    $sameFks=(Json $evidence.Before.ForeignKeys) -ceq (Json @($evidence.After.ForeignKeys|Where-Object{$_.ParentId -ne $auditId}))
    $sameCounts=(Json $evidence.Before.RowCounts) -ceq (Json @($evidence.After.RowCounts|Where-Object{$_.Schema -ne 'dbo' -or $_.Table -ne 'BookingCancellation'}))
    $sameHistory=(Json $evidence.Before.History) -ceq (Json $evidence.After.History)
    $state=(Rows (Query $connection "SELECT CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS DatabaseStatus,@@TRANCOUNT AS TransactionCount,XACT_STATE() AS TransactionState,(SELECT COUNT_BIG(*) FROM dbo.BookingCancellation) AS AuditRows"))[0]
    $evidence.Postflight=[pscustomobject]@{CheckedAt=NowLocal;State=$state;AuditObjectId=$auditId;NewObjects=$newObjects;ExistingObjectsUnchanged=$sameObjects;ExistingColumnsUnchanged=$sameColumns;ExistingIndexesUnchanged=$sameIndexes;ExistingForeignKeysUnchanged=$sameFks;ExistingRowCountsUnchanged=$sameCounts;MigrationHistoryUnchanged=$sameHistory;DataVerificationLimit='Row counts and schema metadata comparison; no byte-for-byte scan of business or authentication data.'}
    $expectedNew=$newObjects.Count -eq 4 -and @($newObjects|Where-Object{$_.SchemaName -cne 'dbo' -or $_.ObjectName -notin $allowedNames}).Count -eq 0
    if($auditId -le 0 -or !$expectedNew -or !$sameObjects -or !$sameColumns -or !$sameIndexes -or !$sameFks -or !$sameCounts -or !$sameHistory -or $state.DatabaseStatus -ne 'ONLINE' -or $state.TransactionCount -ne 0 -or $state.TransactionState -ne 0 -or $state.AuditRows -ne 0){$evidence.Status='DEPLOYED_BUT_POSTFLIGHT_DIFFERENCES';Save-Evidence;throw 'Postflight differences detected; no automatic repair or further DDL allowed.'}
    $evidence.Status='DDL_DEPLOYED_AND_METADATA_VERIFIED';Save-Evidence
    [pscustomobject]@{Status=$evidence.Status;StartedAt=$evidence.ExecutionStartedAt;CompletedAt=$evidence.ExecutionCompletedAt;SqlResult=$evidence.SqlResult;Postflight=$evidence.Postflight}|ConvertTo-Json -Depth 12
}catch{
    $evidence.Error=$_.Exception.Message
    if($evidence.Status -eq 'EXECUTING_APPROVED_DDL'){
        try{
            $rollback=(Rows (Query $connection 'SELECT @@TRANCOUNT AS TransactionCount,XACT_STATE() AS TransactionState'))[0]
            if($rollback.TransactionCount -gt 0 -or $rollback.TransactionState -ne 0){[void](Query $connection 'IF XACT_STATE() <> 0 ROLLBACK TRANSACTION; SELECT @@TRANCOUNT AS TransactionCount,XACT_STATE() AS TransactionState;')}
            $evidence.RollbackState=(Rows (Query $connection "SELECT @@TRANCOUNT AS TransactionCount,XACT_STATE() AS TransactionState,OBJECT_ID(N'dbo.BookingCancellation',N'U') AS AuditObjectId"))[0]
            $evidence.Status=if($evidence.RollbackState.TransactionCount -eq 0 -and $evidence.RollbackState.TransactionState -eq 0 -and $null -eq $evidence.RollbackState.AuditObjectId){'EXECUTION_FAILED_AND_ROLLED_BACK'}else{'EXECUTION_OUTCOME_REQUIRES_REVIEW'}
        }catch{$evidence.Status='EXECUTION_OUTCOME_REQUIRES_REVIEW'}
    }elseif(!$evidence.ExecutionAttempted){$evidence.Status='STOPPED_BEFORE_EXECUTION'}
    Save-Evidence;throw
}finally{if($connection){$connection.Dispose()}}
