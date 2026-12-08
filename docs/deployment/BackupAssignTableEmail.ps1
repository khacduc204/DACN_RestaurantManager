param([string]$EvidencePath='docs/deployment/AssignTableEmailProductionBackup_20261130.json')
$ErrorActionPreference='Stop'
$root='D:\DACN\KD_Restaurant\KD_Restaurant'
$evidence=[ordered]@{Server='KHACDUC204\SQLEXPRESS';Database='KD_Restaurant';StartedAtUtc=[DateTime]::UtcNow.ToString('O');Path=$null;Bytes=$null;BackupSucceeded=$false;VerifyOnly=$false}
$connection=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Application Name=BackupAssignTableEmail'
try{
 $connection.Open();$command=$connection.CreateCommand();$command.CommandTimeout=180
 $command.CommandText="SELECT CASE WHEN CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))=N'KHACDUC204\SQLEXPRESS' AND DB_NAME()=N'KD_Restaurant' AND DATABASEPROPERTYEX(DB_NAME(),'Status')=N'ONLINE' THEN 1 ELSE 0 END"
 if([int]$command.ExecuteScalar() -ne 1){throw 'Backup target mismatch'}
 $command.CommandText="SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'))"
 $directory=[string]$command.ExecuteScalar();if([string]::IsNullOrWhiteSpace($directory)){throw 'SQL default backup directory unavailable'}
 $name='KD_Restaurant_Pre_AssignTableEmail_'+(Get-Date -Format 'yyyyMMdd_HHmmss_fff')+'_'+[Guid]::NewGuid().ToString('N')+'.bak'
 $path=Join-Path $directory $name;$evidence.Path=$path
 if(Test-Path -LiteralPath $path){throw 'Backup path already exists'}
 [void]$command.Parameters.Add('@path',[System.Data.SqlDbType]::NVarChar,4000);$command.Parameters['@path'].Value=$path
 $command.CommandText='EXEC master.dbo.xp_fileexist @path';$reader=$command.ExecuteReader();[void]$reader.Read();$exists=[Convert]::ToInt32($reader.GetValue(0));$reader.Close()
 if($exists -ne 0){throw 'SQL Server reports existing backup file'}
 $command.CommandText='BACKUP DATABASE [KD_Restaurant] TO DISK=@path WITH COPY_ONLY,CHECKSUM,NOINIT,STATS=10'
 [void]$command.ExecuteNonQuery();$evidence.BackupSucceeded=$true
 $evidence.Bytes=(Get-Item -LiteralPath $path).Length
 if($evidence.Bytes -le 0){throw 'Empty backup file'}
 $command.CommandText='RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM';[void]$command.ExecuteNonQuery();$evidence.VerifyOnly=$true
 $evidence.CompletedAtUtc=[DateTime]::UtcNow.ToString('O')
}finally{$connection.Dispose();$evidence|ConvertTo-Json|Set-Content (Join-Path $root $EvidencePath) -Encoding UTF8}
$evidence|ConvertTo-Json
