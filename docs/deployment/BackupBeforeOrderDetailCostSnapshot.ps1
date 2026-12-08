if (Test-Path -LiteralPath 'D:\DACN\KD_Restaurant\KD_Restaurant\docs\OrderDetailCostSnapshotBackup.json') { throw 'Existing backup evidence found; do not overwrite or replay.' }
$ErrorActionPreference = 'Stop'
$root = 'D:\DACN\KD_Restaurant\KD_Restaurant'
$connection = [System.Data.SqlClient.SqlConnection]::new('Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15')
$result = [ordered]@{ Purpose='Full backup before approved OrderDetail cost snapshot DDL'; Server='KHACDUC204\SQLEXPRESS'; Database='KD_Restaurant'; BackupCreated=$false; VerifyOnly='NOT RUN'; BusinessDataWrites=$false; ExistingBackupsOverwritten=$false; Path=$null; FileBytes=$null; Error=$null }
$messages = [System.Text.StringBuilder]::new()
$handler = [System.Data.SqlClient.SqlInfoMessageEventHandler]{ param($sender,$eventArgs) [void]$messages.AppendLine($eventArgs.Message) }
$connection.add_InfoMessage($handler)
function Execute-Scalar([string]$sql) {
    $command = $connection.CreateCommand(); $command.CommandText = $sql
    try { $command.ExecuteScalar() } finally { $command.Dispose() }
}
try {
    $connection.Open()
    $guard = "IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>N'KHACDUC204\SQLEXPRESS' OR ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2<>N'KD_Restaurant' OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE' OR @@TRANCOUNT<>0 THROW 51400,N'Backup target/state/transaction guard failed.',1;"
    [void](Execute-Scalar ($guard + ' SELECT 1;'))
    $directory = [string](Execute-Scalar "SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))")
    if ([string]::IsNullOrWhiteSpace($directory)) { throw 'No default backup directory; backup stopped.' }
    $serverUtc = [datetime](Execute-Scalar 'SELECT SYSUTCDATETIME()')
    $filename = 'KD_Restaurant_Pre_OrderDetailCostSnapshot_' + $serverUtc.ToString('yyyyMMdd_HHmmss_fff') + '_' + [guid]::NewGuid().ToString('N') + '.bak'
    $path = [IO.Path]::Combine($directory,$filename)
    $result.Path = $path
    $check = $connection.CreateCommand()
    try {
        $check.CommandText = 'SELECT CASE WHEN file_exists=0 AND parent_directory_exists=1 THEN 1 ELSE 0 END FROM sys.dm_os_file_exists(@file);'
        [void]$check.Parameters.Add('@file',[System.Data.SqlDbType]::NVarChar,4000); $check.Parameters['@file'].Value = $path
        if ([int]$check.ExecuteScalar() -ne 1) { throw 'Backup file already exists or parent directory missing. No overwrite permitted.' }
    } finally { $check.Dispose() }
    $backup = $connection.CreateCommand(); $backup.CommandTimeout = 600
    try {
        $backup.CommandText = $guard + ' BACKUP DATABASE [KD_Restaurant] TO DISK=@file WITH COPY_ONLY,CHECKSUM,NOINIT,NOFORMAT,NAME=@label,STATS=10;'
        [void]$backup.Parameters.Add('@file',[System.Data.SqlDbType]::NVarChar,4000); $backup.Parameters['@file'].Value = $path
        [void]$backup.Parameters.Add('@label',[System.Data.SqlDbType]::NVarChar,128); $backup.Parameters['@label'].Value = 'KD_Restaurant before OrderDetail cost snapshot DDL ' + $serverUtc.ToString('O')
        $result.BackupStartedAtUtc = $serverUtc.ToString('O')
        [void]$backup.ExecuteNonQuery(); $result.BackupCreated = $true
    } finally { $backup.Dispose() }
    $file = Get-Item -LiteralPath $path
    $result.FileBytes = $file.Length
    if ($file.Length -le 0) { throw 'Backup file is empty.' }
    $verify = $connection.CreateCommand(); $verify.CommandTimeout = 600
    try {
        $verify.CommandText = $guard + ' RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM;'
        [void]$verify.Parameters.Add('@file',[System.Data.SqlDbType]::NVarChar,4000); $verify.Parameters['@file'].Value = $path
        [void]$verify.ExecuteNonQuery(); $result.VerifyOnly = 'PASS WITH CHECKSUM'
    } finally { $verify.Dispose() }
    $history = $connection.CreateCommand()
    try {
        $history.CommandText = "SELECT TOP(1) CONVERT(nvarchar(30),bs.backup_start_date,126) AS BackupStartServerLocal,CONVERT(nvarchar(30),bs.backup_finish_date,126) AS BackupFinishServerLocal,bs.type,bs.is_copy_only,bs.has_backup_checksums,CONVERT(bigint,bs.backup_size) AS BackupSize,CONVERT(bigint,bs.compressed_backup_size) AS CompressedBackupSize FROM msdb.dbo.backupset bs JOIN msdb.dbo.backupmediafamily mf ON mf.media_set_id=bs.media_set_id WHERE bs.database_name=N'KD_Restaurant' AND mf.physical_device_name=@file ORDER BY bs.backup_set_id DESC"
        [void]$history.Parameters.Add('@file',[System.Data.SqlDbType]::NVarChar,4000); $history.Parameters['@file'].Value = $path
        $table=[System.Data.DataTable]::new();$table.Load($history.ExecuteReader())
        if ($table.Rows.Count -ne 1 -or $table.Rows[0].type -ne 'D' -or !$table.Rows[0].is_copy_only -or !$table.Rows[0].has_backup_checksums) { throw 'Backup history flags do not match required full/COPY_ONLY/CHECKSUM.' }
        $row=$table.Rows[0]
        $result.History=[ordered]@{ Type=$row.type; CopyOnly=$row.is_copy_only; Checksum=$row.has_backup_checksums; BackupStartServerLocal=$row.BackupStartServerLocal; BackupFinishServerLocal=$row.BackupFinishServerLocal; BackupBytes=$row.BackupSize; CompressedBytes=$row.CompressedBackupSize }
    } finally { $history.Dispose() }
    $result.CompletedAtUtc = ([datetime](Execute-Scalar 'SELECT SYSUTCDATETIME()')).ToString('O')
} catch {
    $result.Error = $_.Exception.Message
    if ($result.BackupCreated -and $result.VerifyOnly -eq 'NOT RUN') { $result.VerifyOnly = 'NOT CONFIRMED - stop' }
    throw
} finally {
    $result.SqlMessages=$messages.ToString()
    $result | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $root 'docs/OrderDetailCostSnapshotBackup.json') -Encoding UTF8
    $result | ConvertTo-Json -Depth 5
    $connection.remove_InfoMessage($handler); $connection.Dispose()
}

