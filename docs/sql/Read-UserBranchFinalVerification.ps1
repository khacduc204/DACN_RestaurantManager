$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Data
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$reference=Get-Content (Join-Path $root 'docs/UserBranchDDL_20261124_204018.json') -Raw|ConvertFrom-Json
$connection=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10;Application Name=KD_UserBranch_FinalReadVerification'
function Read-FinalVerification([string]$sql) {
    $cmd=$connection.CreateCommand();$cmd.CommandText=$sql;$cmd.CommandTimeout=90
    $adapter=New-Object System.Data.SqlClient.SqlDataAdapter $cmd;$table=New-Object System.Data.DataTable;[void]$adapter.Fill($table);return ,$table
}
try {
    $connection.Open()
    $state=(Read-FinalVerification "SELECT DB_NAME() AS DatabaseName,CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,state_desc,is_read_only,@@TRANCOUNT AS Transactions FROM sys.databases WHERE database_id=DB_ID();").Rows[0]
    if($state.DatabaseName -cne 'KD_Restaurant' -or $state.ServerName -cne 'KHACDUC204\SQLEXPRESS' -or $state.state_desc -ne 'ONLINE' -or $state.is_read_only -or $state.Transactions -ne 0) {throw 'Final database state mismatch'}
    $rows=Read-FinalVerification 'SELECT a.IdUser,u.UserName,r.RoleName,a.IdBranch,b.BranchName,a.IsActive,a.AssignedAtUtc FROM dbo.tblUserBranch a JOIN dbo.tblUser u ON u.IdUser=a.IdUser JOIN dbo.tblRole r ON r.IdRole=u.IdRole JOIN dbo.tblBranch b ON b.IdBranch=a.IdBranch ORDER BY a.IdUser,a.IdBranch;'
    $actual=@($rows.Rows|ForEach-Object {$_.IdUser.ToString()+'|'+$_.IdBranch.ToString()+'|'+$_.IsActive.ToString()})
    if(($actual -join ',') -cne '14|1|True,14|2|True,15|1|True,17|2|True') {throw 'Final approved assignments differ'}
    foreach($property in $reference.CountsBefore.PSObject.Properties) {
        $parts=$property.Name.Split('.');$schema=$parts[0].Replace(']',']]');$name=$parts[1].Replace(']',']]')
        $count=(Read-FinalVerification ('SELECT COUNT_BIG(*) AS Records FROM ['+$schema+'].['+$name+'];')).Rows[0].Records
        if([long]$count -ne [long]$property.Value) {throw ('Legacy row count mismatch: '+$property.Name)}
    }
    $history=@((Read-FinalVerification 'SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;').Rows|ForEach-Object {$_.MigrationId+'|'+$_.ProductVersion})
    # This exact pre-DDL SELECT result was recorded in the deployment preflight tool output.
    # Original receipt's HistoryBefore is NOT authoritative: the former helper collided with Get-History alias.
    $observedPreflightHistory=@('20261117113258_AddOrderOriginalPriceSnapshot|9.0.5')
    if(($history -join '|') -cne ($observedPreflightHistory -join '|')) {throw 'Actual migration history differs from pre-DDL SELECT observation'}
    $query=@'
SELECT N'tblBooking' AS TableName,COUNT_BIG(*) AS Records,CHECKSUM_AGG(BINARY_CHECKSUM(IdBooking,IdBranch,IdCustomer,IdTable,IdStatus,isActive,BookingDate,ServiceStartedAtUtc,ServiceEndedAtUtc,FinishedByUserId)) AS Fingerprint FROM dbo.tblBooking
UNION ALL SELECT N'tblOrder',COUNT_BIG(*),CHECKSUM_AGG(BINARY_CHECKSUM(IdOrder,IdBooking,IdCustomer,IdTable,TotalAmount,TotalCost,RedeemAmount,PointsRedeemed,PointsEarned,PaymentTime,Status)) FROM dbo.tblOrder
UNION ALL SELECT N'tblOrder_detail',COUNT_BIG(*),CHECKSUM_AGG(BINARY_CHECKSUM(Id,IdOrder,IdMenuItem,Quantity,PriceSale,Amount)) FROM dbo.tblOrder_detail
UNION ALL SELECT N'tblMomoPayment',COUNT_BIG(*),CHECKSUM_AGG(BINARY_CHECKSUM(Id,IdOrder,Amount,State,TransId,ResultCode)) FROM dbo.tblMomoPayment;
'@
    $fingerprints=@((Read-FinalVerification $query).Rows|ForEach-Object {$_.TableName+'|'+$_.Records+'|'+$_.Fingerprint})
    if(($fingerprints -join '|') -cne ($reference.FinancialFingerprintsBefore -join '|')) {throw 'Financial fingerprint mismatch'}
    $hash=(Get-FileHash (Join-Path $PSScriptRoot 'KD_Restaurant_UserBranch_Proposal.sql') -Algorithm SHA256).Hash
    if($hash -cne '75EED3433FADCCB16D962ABEB9BA3DF32B0BE68B1E93A19E07C59B08C123603D') {throw 'Final approved SQL hash differs'}
    $proof=[ordered]@{VerifiedAt=(Get-Date).ToString('o');Server=[string]$state.ServerName;Database=[string]$state.DatabaseName;DatabaseState='ONLINE READ_WRITE';Transactions=0;
        Rows=@($rows.Rows|ForEach-Object {[ordered]@{IdUser=[int]$_.IdUser;UserName=[string]$_.UserName;RoleName=[string]$_.RoleName;IdBranch=[int]$_.IdBranch;BranchName=[string]$_.BranchName;IsActive=[bool]$_.IsActive;AssignedAtUtc=$_.AssignedAtUtc.ToString('o')}});
        LegacyTablesCompared=@($reference.CountsBefore.PSObject.Properties).Count;LegacyCountsUnchanged=$true;FinancialFingerprintsUnchanged=$true;
        MigrationHistoryUnchanged=$true;ObservedPreflightHistory=$observedPreflightHistory;ActualHistory=$history;OriginalReceiptHistoryCaptureReliable=$false;HistoryComparisonMethod='Direct SQL observation before DDL and direct SQL recheck; old History helper alias collision corrected';SqlSHA256=$hash}
    [IO.File]::WriteAllText((Join-Path $root 'docs/UserBranchFinalVerification.json'),($proof|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($false)))
    $proof|ConvertTo-Json -Depth 6
} finally {$connection.Dispose()}
