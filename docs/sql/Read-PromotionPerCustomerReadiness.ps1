$ErrorActionPreference = 'Stop'
$connection = New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Pooling=False;Application Name=PromotionPerCustomerReadOnly'
try {
    $connection.Open()
    $guard = $connection.CreateCommand()
    $guard.CommandText = "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) + N'/' + DB_NAME()"
    if ($guard.ExecuteScalar() -cne 'KHACDUC204\SQLEXPRESS/KD_Restaurant') { throw 'Wrong server/database.' }
    $command = $connection.CreateCommand()
    $command.CommandText = @'
SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName,DB_NAME() AS DatabaseName,
CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS Status;
SELECT t.name AS TableName,c.name AS ColumnName,ty.name AS DataType,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,dc.definition AS DefaultDefinition
FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
JOIN sys.types ty ON c.user_type_id=ty.user_type_id LEFT JOIN sys.default_constraints dc ON c.default_object_id=dc.object_id
WHERE s.name='dbo' AND t.name IN ('tblPromotion','tblPromotionBranch','tblOrderPromotion','tblPromotionUsage','tblCustomer','tblOrder','tblOrder_detail','tblMomoPayment','tblUser','tblBooking','tblUserBranch')
AND c.name NOT IN ('Password','Token','RefreshToken','SecurityStamp','ConcurrencyStamp') ORDER BY t.name,c.column_id;
SELECT t.name AS TableName,i.name AS IndexName,i.is_unique,i.is_primary_key,i.filter_definition,ic.key_ordinal,c.name AS ColumnName
FROM sys.tables t JOIN sys.indexes i ON t.object_id=i.object_id JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
WHERE t.name IN ('tblPromotion','tblOrderPromotion','tblCustomer','tblOrder','tblUser','tblUserBranch') ORDER BY t.name,i.name,ic.key_ordinal;
SELECT OBJECT_NAME(f.parent_object_id) AS TableName,f.name,pc.name AS ColumnName,OBJECT_SCHEMA_NAME(f.referenced_object_id) AS PrincipalSchema,
OBJECT_NAME(f.referenced_object_id) AS PrincipalTable,rc.name AS PrincipalColumn,f.delete_referential_action_desc,f.is_disabled,f.is_not_trusted
FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id=f.object_id
JOIN sys.columns pc ON pc.object_id=fc.parent_object_id AND pc.column_id=fc.parent_column_id
JOIN sys.columns rc ON rc.object_id=fc.referenced_object_id AND rc.column_id=fc.referenced_column_id
WHERE OBJECT_NAME(f.parent_object_id) IN ('tblPromotionBranch','tblOrderPromotion','tblCustomer','tblOrder','tblBooking');
SELECT OBJECT_NAME(parent_object_id) AS TableName,name,definition,is_disabled,is_not_trusted FROM sys.check_constraints
WHERE OBJECT_NAME(parent_object_id) IN ('tblPromotion','tblOrderPromotion');
SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;
SELECT p.IdOrder,p.IdPromotion,o.IdCustomer,b.IdCustomer AS BookingCustomerId,c.IdUser,c.isActive AS CustomerIsActive,
o.PaymentTime,o.PaymentMethod,o.Status,p.ConfirmedAtUtc,p.QuoteExpiresAtUtc,
m.Id AS PaymentId,m.State AS PaymentState,m.TransId,m.ResultCode,m.CompletedAt
FROM dbo.tblOrderPromotion p JOIN dbo.tblOrder o ON o.IdOrder=p.IdOrder LEFT JOIN dbo.tblBooking b ON b.IdBooking=o.IdBooking
LEFT JOIN dbo.tblCustomer c ON c.IdCustomer=b.IdCustomer LEFT JOIN dbo.tblMomoPayment m ON m.IdOrder=o.IdOrder ORDER BY p.IdOrder,m.Id;
SELECT COUNT(*) AS DuplicateActiveCustomerUserGroups FROM
(SELECT IdUser FROM dbo.tblCustomer WHERE IdUser IS NOT NULL AND isActive=1 GROUP BY IdUser HAVING COUNT(*)>1) d;
'@
    $dataset = New-Object System.Data.DataSet
    $adapter = New-Object System.Data.SqlClient.SqlDataAdapter $command
    [void]$adapter.Fill($dataset)
    $names = @('Target','Columns','Indexes','ForeignKeys','Checks','MigrationHistory','LegacyPromotionOrders','DuplicateCustomerLinks')
    $evidence = [ordered]@{ CapturedAtUtc = [DateTime]::UtcNow.ToString('o'); Mode = 'SELECT ONLY; no account authentication values selected' }
    for ($index=0; $index -lt $dataset.Tables.Count; $index++) {
        $table = $dataset.Tables[$index]
        $evidence[$names[$index]] = @(foreach ($row in $table.Rows) {
            $item = [ordered]@{}
            foreach ($column in $table.Columns) {
                $item[$column.ColumnName] = if ($row.IsNull($column)) { $null } elseif ($row[$column] -is [DateTime]) { $row[$column].ToString('o') } else { $row[$column] }
            }
            [pscustomobject]$item
        })
    }
    $path = Join-Path $PSScriptRoot '../PromotionPerCustomerSchemaReadiness.json'
    [IO.File]::WriteAllText([IO.Path]::GetFullPath($path), ($evidence | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding($false)))
    $evidence.Target | Format-Table | Out-String | Write-Output
    $evidence.LegacyPromotionOrders | ConvertTo-Json -Depth 5 | Write-Output
    Write-Output 'Read-only evidence written to docs/PromotionPerCustomerSchemaReadiness.json.'
} finally { $connection.Dispose() }
