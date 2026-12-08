$ErrorActionPreference = 'Stop'
$root = 'D:\DACN\KD_Restaurant\KD_Restaurant'
$config = Get-Content (Join-Path $root 'appsettings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$raw = $config.ConnectionStrings.DefaultConnection
$prodFile = Join-Path $root 'appsettings.Production.json'
if (Test-Path -LiteralPath $prodFile) {
    $prod = Get-Content -LiteralPath $prodFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($prod.ConnectionStrings.DefaultConnection) { $raw = $prod.ConnectionStrings.DefaultConnection }
}
if ($env:ConnectionStrings__DefaultConnection) { $raw = $env:ConnectionStrings__DefaultConnection }
$parsed = [System.Data.Common.DbConnectionStringBuilder]::new()
$parsed.set_ConnectionString($raw)
$targetServer = $null; $targetDatabase = $null
foreach ($key in $parsed.Keys) {
    if ($key -match '^(Server|Data Source|Address|Addr|Network Address)$') { $targetServer = $parsed.get_Item($key) }
    if ($key -match '^(Database|Initial Catalog)$') { $targetDatabase = $parsed.get_Item($key) }
}
if ($targetServer -cne 'KHACDUC204\SQLEXPRESS' -or $targetDatabase -cne 'KD_Restaurant') { throw 'Unexpected Production configured target. No connection attempted.' }
$connection = [System.Data.SqlClient.SqlConnection]::new('Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;ApplicationIntent=ReadOnly;Connect Timeout=15')
function Read-Records([string]$sql) {
    $command = $connection.CreateCommand(); $command.CommandText = $sql; $command.CommandTimeout = 30
    try {
        $table = [System.Data.DataTable]::new(); $table.Load($command.ExecuteReader())
        foreach ($row in $table.Rows) {
            $record = [ordered]@{}
            foreach ($column in $table.Columns) { $value = $row[$column.ColumnName]; if ($value -is [DBNull]) { $value = $null }; $record[$column.ColumnName] = $value }
            [pscustomobject]$record
        }
    } finally { $command.Dispose() }
}
try {
    $connection.Open()
    $identity = @(Read-Records "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS ServerName, DB_NAME() AS DatabaseName, CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')) AS DatabaseState, CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')) AS Updateability, CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion')) AS ProductVersion, CONVERT(nvarchar(128),SERVERPROPERTY('Edition')) AS Edition, CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath')) AS BackupDirectory, SYSUTCDATETIME() AS CapturedAtUtc, @@TRANCOUNT AS OpenTransactions")
    if ($identity.Count -ne 1 -or $identity[0].ServerName -cne 'KHACDUC204\SQLEXPRESS' -or $identity[0].DatabaseName -cne 'KD_Restaurant' -or $identity[0].DatabaseState -ne 'ONLINE' -or $identity[0].OpenTransactions -ne 0) { throw 'Server/database/state guard failed.' }
    $history = @(Read-Records 'SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId')
    $columns = @(Read-Records "SELECT s.name AS SchemaName,t.name AS TableName,c.name AS ColumnName,TYPE_NAME(c.system_type_id) AS DataType,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,dc.name AS DefaultName,dc.definition AS DefaultDefinition FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id WHERE s.name=N'dbo' AND t.name IN(N'tblPromotion',N'tblPromotionBranch',N'tblPromotionUsage',N'tblOrderPromotion',N'tblOrder',N'tblCustomer',N'tblMomoPayment') ORDER BY t.name,c.column_id")
    $indexes = @(Read-Records "SELECT OBJECT_SCHEMA_NAME(i.object_id) AS SchemaName,OBJECT_NAME(i.object_id) AS TableName,i.name,i.is_primary_key,i.is_unique,i.is_unique_constraint,i.is_disabled,i.filter_definition,ic.key_ordinal,c.name AS ColumnName FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE i.object_id IN(OBJECT_ID(N'dbo.tblPromotion'),OBJECT_ID(N'dbo.tblPromotionUsage'),OBJECT_ID(N'dbo.tblOrderPromotion'),OBJECT_ID(N'dbo.tblOrder'),OBJECT_ID(N'dbo.tblCustomer')) ORDER BY TableName,i.name,ic.key_ordinal")
    $constraints = @(Read-Records "SELECT OBJECT_SCHEMA_NAME(parent_object_id) AS SchemaName,OBJECT_NAME(parent_object_id) AS TableName,name,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblPromotion'),OBJECT_ID(N'dbo.tblPromotionUsage'),OBJECT_ID(N'dbo.tblOrderPromotion')) ORDER BY TableName,name")
    $foreignKeys = @(Read-Records "SELECT f.name,OBJECT_NAME(f.parent_object_id) AS TableName,pc.name AS ColumnName,OBJECT_NAME(f.referenced_object_id) AS PrincipalTable,rc.name AS PrincipalColumn,f.delete_referential_action_desc,f.is_disabled,f.is_not_trusted FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id JOIN sys.columns pc ON pc.object_id=k.parent_object_id AND pc.column_id=k.parent_column_id JOIN sys.columns rc ON rc.object_id=k.referenced_object_id AND rc.column_id=k.referenced_column_id WHERE f.parent_object_id IN(OBJECT_ID(N'dbo.tblPromotion'),OBJECT_ID(N'dbo.tblPromotionUsage'),OBJECT_ID(N'dbo.tblOrderPromotion')) ORDER BY f.name,k.constraint_column_id")
    $order = @(Read-Records "SELECT o.IdOrder,o.IdBooking,o.Status,o.PaymentTime,o.PaymentMethod,o.TotalAmount,o.RedeemAmount,op.IdPromotion,op.DiscountAmount,op.ConfirmedAtUtc FROM dbo.tblOrder o LEFT JOIN dbo.tblOrderPromotion op ON op.IdOrder=o.IdOrder WHERE o.IdOrder=4043")
    $payments = @(Read-Records "SELECT Id AS PaymentId,IdOrder,State,Amount,OrderTotal,RedeemPoints,RedeemAmount,ResultCode,CASE WHEN TransId IS NULL THEN CONVERT(bit,0) ELSE CONVERT(bit,1) END AS HasTransId,CreatedAt,CompletedAt FROM dbo.tblMomoPayment WHERE IdOrder=4043 ORDER BY Id")
    $unresolved = @(Read-Records "SELECT DISTINCT o.IdOrder,m.Id AS PaymentId,m.State,CASE WHEN m.TransId IS NULL THEN CONVERT(bit,0) ELSE CONVERT(bit,1) END AS HasTransId FROM dbo.tblOrderPromotion p JOIN dbo.tblOrder o ON o.IdOrder=p.IdOrder JOIN dbo.tblMomoPayment m ON m.IdOrder=p.IdOrder WHERE m.State IN(0,3,4) OR (m.State=2 AND m.TransId IS NOT NULL) OR (m.State=1 AND o.PaymentTime IS NULL) ORDER BY o.IdOrder,m.Id")
    $result = [ordered]@{ Mode='SELECT ONLY'; Identity=$identity; History=$history; Columns=$columns; Indexes=$indexes; Checks=$constraints; ForeignKeys=$foreignKeys; Order4043=$order; Payments4043=$payments; UnresolvedPromotionPayments=$unresolved; SourceOnlyConfigurationChecked=$true; LiveProcessEnvironmentInspected=$false }
    $result | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $root 'docs/ProductionDeploymentPreflight.json') -Encoding UTF8
    [ordered]@{ Identity=$identity; History=$history; Order4043=$order; Payments4043=$payments; UnresolvedPromotionPayments=$unresolved; SchemaColumnsCaptured=$columns.Count } | ConvertTo-Json -Depth 6
} finally { $connection.Dispose() }
