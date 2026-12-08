param([Parameter(Mandatory=$true)][ValidateSet('Before','After')][string]$Stage,[string]$EvidencePrefix='AssignTableBusinessState')
$ErrorActionPreference='Stop'
$c=New-Object System.Data.SqlClient.SqlConnection 'Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Application Name=AssignTableBusinessStateReadOnly'
$rows=@()
try{$c.Open();foreach($table in @('tblBooking','tblOrder','tblOrder_detail','tblMomoPayment','tblPointHistory','tblPromotionUsage','tblBookingConfirmation','BookingCancellation','tblBookingRefundRequest','tblTables','__EFMigrationsHistory')){
 $q=$c.CreateCommand();$q.CommandTimeout=15;$q.CommandText="SELECT COUNT_BIG(*) AS [RowCount],CHECKSUM_AGG(BINARY_CHECKSUM(*)) AS ContentChecksum FROM dbo.[$table]"
 $r=$q.ExecuteReader();[void]$r.Read();$rows+=[pscustomobject]@{Table=$table;Rows=$r.GetInt64(0);Checksum=if($r.IsDBNull(1)){$null}else{$r.GetInt32(1)}};$r.Close()
}}finally{$c.Dispose()}
$rows|ConvertTo-Json|Set-Content "D:\DACN\KD_Restaurant\KD_Restaurant\docs\deployment\${EvidencePrefix}${Stage}_20261130.json" -Encoding UTF8
$rows|ConvertTo-Json
