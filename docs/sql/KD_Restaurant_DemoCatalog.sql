-- KD_Restaurant local demo only. Verify COPY_ONLY backup and all 64 local image files before running.
-- Parameterized batch: @DemoHashes nvarchar(max) JSON map username -> ASP.NET Identity hash,
-- @MediaReady bit. Supply via SqlCommand; no password or hash stored in this file.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 7000;
IF DB_NAME() <> 'KD_Restaurant' OR DB_ID()<>8 OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS' OR CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))<>HOST_NAME() THROW 51000,'Incorrect demo target',1;
IF @@TRANCOUNT<>0 THROW 51001,'Standalone session required',1;
BEGIN TRY
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='KD.DemoCatalog.20261217',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
IF @lock<0 THROW 51002,'Concurrent demo import',1;
DECLARE @seats TABLE(branch nvarchar(150),area nvarchar(100),code nvarchar(50) PRIMARY KEY,seats int,newArea bit);
INSERT @seats VALUES
('CS1-KDRes',N'Tầng 1','T1-04',2,0),
('CS1-KDRes',N'Tầng 1','T1-05',4,0),
('CS1-KDRes',N'Tầng 1','T1-06',4,0),
('CS1-KDRes',N'Tầng 1','T1-07',6,0),
('CS1-KDRes',N'Tầng 1','T1-08',6,0),
('CS1-KDRes',N'Tầng 1','T1-09',8,0),
('CS1-KDRes',N'Tầng 2','T2-04',2,0),
('CS1-KDRes',N'Tầng 2','T2-05',4,0),
('CS1-KDRes',N'Tầng 2','T2-06',4,0),
('CS1-KDRes',N'Tầng 2','T2-07',6,0),
('CS1-KDRes',N'Tầng 2','T2-08',8,0),
('CS1-KDRes',N'Tầng 2','T2-09',10,0),
('CS1-KDRes',N'Khu vip','VIP 02',8,0),
('CS1-KDRes',N'Khu vip','VIP 03',10,0),
('CS1-KDRes',N'Sân vườn','SV-01',2,1),
('CS1-KDRes',N'Sân vườn','SV-02',2,1),
('CS1-KDRes',N'Sân vườn','SV-03',4,1),
('CS1-KDRes',N'Sân vườn','SV-04',4,1),
('CS1-KDRes',N'Sân vườn','SV-05',6,1),
('CS1-KDRes',N'Sân vườn','SV-06',6,1),
('CS1-KDRes',N'Sân vườn','SV-07',8,1),
('CS1-KDRes',N'Phòng riêng','PR-01',6,1),
('CS1-KDRes',N'Phòng riêng','PR-02',8,1),
('CS1-KDRes',N'Phòng riêng','PR-03',10,1),
('CS1-KDRes',N'Phòng riêng','PR-04',10,1),
('CS2-KDRes',N'Ngoài trời','NT-04',2,0),
('CS2-KDRes',N'Ngoài trời','NT-05',4,0),
('CS2-KDRes',N'Ngoài trời','NT-06',4,0),
('CS2-KDRes',N'Ngoài trời','NT-07',6,0),
('CS2-KDRes',N'Ngoài trời','NT-08',6,0),
('CS2-KDRes',N'Ngoài trời','NT-09',8,0),
('CS2-KDRes',N'Tầng 3','T3-02',2,0),
('CS2-KDRes',N'Tầng 3','T3-03',2,0),
('CS2-KDRes',N'Tầng 3','T3-04',4,0),
('CS2-KDRes',N'Tầng 3','T3-05',4,0),
('CS2-KDRes',N'Tầng 3','T3-06',6,0),
('CS2-KDRes',N'Tầng 3','T3-07',8,0),
('CS2-KDRes',N'Tầng 3','T3-08',10,0),
('CS2-KDRes',N'Sảnh chính','SC-01',2,1),
('CS2-KDRes',N'Sảnh chính','SC-02',2,1),
('CS2-KDRes',N'Sảnh chính','SC-03',4,1),
('CS2-KDRes',N'Sảnh chính','SC-04',4,1),
('CS2-KDRes',N'Sảnh chính','SC-05',6,1),
('CS2-KDRes',N'Sảnh chính','SC-06',6,1),
('CS2-KDRes',N'Ban công','BC-01',2,1),
('CS2-KDRes',N'Ban công','BC-02',2,1),
('CS2-KDRes',N'Ban công','BC-03',4,1),
('CS2-KDRes',N'Ban công','BC-04',4,1),
('CS2-KDRes',N'Ban công','BC-05',6,1),
('CS2-KDRes',N'Phòng gia đình','GD-01',6,1),
('CS2-KDRes',N'Phòng gia đình','GD-02',8,1),
('CS2-KDRes',N'Phòng gia đình','GD-03',10,1);
DECLARE @team TABLE(login nvarchar(50) PRIMARY KEY,surname nvarchar(50),givenName nvarchar(50),branch nvarchar(150),job nvarchar(50),phone varchar(20));
INSERT @team VALUES
('khang',N'Nguyễn Minh',N'Khang','CS1-KDRes','Manager','0000500801'),
('thuha',N'Trần Thu',N'Hà','CS1-KDRes','Staff','0000500802'),
('baoan',N'Lê Bảo',N'An','CS1-KDRes','Staff','0000500803'),
('han',N'Phạm Ngọc',N'Hân','CS1-KDRes','Staff','0000500804'),
('nam',N'Võ Hoàng',N'Nam','CS1-KDRes','Staff','0000500805'),
('yen',N'Đặng Hải',N'Yến','CS1-KDRes','Staff','0000500806'),
('tuan',N'Bùi Anh',N'Tuấn','CS1-KDRes','Staff','0000500807'),
('mai',N'Đỗ Mai',N'Chi','CS1-KDRes','Staff','0000500808'),
('tung',N'Phan Thanh',N'Tùng','CS2-KDRes','Manager','0000500809'),
('lananh',N'Hoàng Lan',N'Anh','CS2-KDRes','Staff','0000500810'),
('linh',N'Ngô Khánh',N'Linh','CS2-KDRes','Staff','0000500811'),
('minh',N'Huỳnh Nhật',N'Minh','CS2-KDRes','Staff','0000500812'),
('uyen',N'Đinh Tú',N'Uyên','CS2-KDRes','Staff','0000500813'),
('bao',N'Vũ Quốc',N'Bảo','CS2-KDRes','Staff','0000500814'),
('nhu',N'Trương Quỳnh',N'Như','CS2-KDRes','Staff','0000500815'),
('huy',N'Cao Gia',N'Huy','CS2-KDRes','Staff','0000500816');
DECLARE @food TABLE(pic int PRIMARY KEY,title nvarchar(150),slug nvarchar(150),cat nvarchar(150),price int,cost int,descr nvarchar(500));
INSERT @food VALUES
(9,N'Bò Bulgogi xào hành','bo-bulgogi-xao-hanh','mon-chinh',169000,64000,N'Bò thái mỏng ướp tương ngọt, xào cùng hành tây và mè rang.'),
(10,N'Mực xào cay Ojingeo','muc-xao-cay-ojingeo','mon-chinh',159000,60000,N'Mực giòn xào hành tây, phủ sốt ớt Gochujang cay đậm.'),
(11,N'Cơm chiên kimchi','com-chien-kimchi','mon-chinh',115000,44000,N'Cơm rang kimchi chua cay, thêm trứng ốp la và hành lá.'),
(12,N'Ba chỉ nướng cuốn rau','ba-chi-nuong-cuon-rau','mon-chinh',175000,67000,N'Ba chỉ nướng vàng cạnh, dùng cùng xà lách, tỏi và tương chấm.'),
(13,N'Sườn bò nướng Galbi','suon-bo-nuong-galbi','mon-chinh',229000,87000,N'Sườn bò ướp tương tỏi, nướng thơm và rắc mè.'),
(14,N'Gà xào bắp cải Dakgalbi','ga-xao-bap-cai-dakgalbi','mon-chinh',149000,57000,N'Thịt gà xào sốt cay với bắp cải giòn ngọt và hành.'),
(15,N'Cơm thịt heo chiên xù','com-thit-heo-chien-xu','mon-chinh',135000,51000,N'Thịt heo tẩm bột giòn, cắt lát ăn cùng cơm và bắp cải.'),
(16,N'Cơm cá hồi sốt tương','com-ca-hoi-sot-tuong','mon-chinh',189000,72000,N'Cá hồi áp chảo phủ sốt tương mè, dùng cùng cơm trắng và rau.'),
(17,N'Miến trộn Japchae','mien-tron-japchae','mon-chinh',119000,45000,N'Miến khoai lang dai mềm trộn nấm, cà rốt và rau xanh với dầu mè.'),
(18,N'Canh đậu hũ non hải sản','canh-dau-hu-non-hai-san','mon-chinh',139000,53000,N'Đậu hũ non nấu nghêu trong nước canh cay, thêm trứng và hành.'),
(19,N'Canh tương đậu bí ngòi','canh-tuong-dau-bi-ngoi','mon-chinh',109000,41000,N'Tương đậu lên men nấu cùng đậu hũ và bí ngòi ngọt dịu.'),
(20,N'Gà hầm sâm Hàn Quốc','ga-ham-sam-han-quoc','mon-chinh',239000,91000,N'Gà hầm mềm với sâm, táo đỏ và hành lá trong nước dùng thanh.'),
(21,N'Canh rong biển thịt bò','canh-rong-bien-thit-bo','mon-chinh',119000,45000,N'Rong biển mềm nấu thịt bò, nêm dầu mè thơm nhẹ.'),
(22,N'Canh bánh gạo Tteokguk','canh-banh-gao-tteokguk','mon-chinh',125000,48000,N'Bánh gạo lát nấu nước dùng bò, điểm trứng thái sợi và rong biển.'),
(23,N'Canh hải sản cay','canh-hai-san-cay','mon-chinh',179000,68000,N'Tôm, vẹm và mực nấu nước dùng ớt đỏ đậm vị biển.'),
(24,N'Cá thu nướng chanh','ca-thu-nuong-chanh','mon-chinh',149000,57000,N'Phi lê cá thu nướng giòn da, dùng kèm chanh tươi.'),
(25,N'Cánh gà chiên giòn','canh-ga-chien-gion','mon-chinh',129000,49000,N'Cánh gà tẩm lớp bột mỏng chiên vàng, thịt bên trong mềm mọng.'),
(26,N'Cánh gà sốt Yangnyeom','canh-ga-sot-yangnyeom','mon-chinh',145000,55000,N'Cánh gà giòn áo sốt ớt ngọt kiểu Hàn và mè rang.'),
(27,N'Đùi gà sốt tương tỏi','dui-ga-sot-tuong-toi','mon-chinh',149000,57000,N'Đùi gà chiên phủ sốt tỏi và nước tương sánh thơm.'),
(28,N'Gà cay phô mai','ga-cay-pho-mai','mon-chinh',169000,64000,N'Gà sốt ớt cay nóng phủ phô mai tan chảy trên chảo gang.'),
(29,N'Cơm lươn nướng','com-luon-nuong','mon-chinh',199000,76000,N'Lươn nướng phết tương ngọt, cắt miếng trên cơm nóng với rong biển.'),
(30,N'Canh kimchi ba chỉ','canh-kimchi-ba-chi','mon-chinh',135000,51000,N'Kimchi cải thảo lên men nấu ba chỉ heo và đậu hũ.'),
(31,N'Lẩu quân đội Budae','lau-quan-doi-budae','mon-chinh',259000,98000,N'Lẩu kimchi với mì, xúc xích, bánh gạo và phô mai cho hai người.'),
(32,N'Lẩu bò nấm','lau-bo-nam','mon-chinh',289000,110000,N'Thịt bò thái mỏng, miến, cải thảo và nấm tươi trong nước lẩu thanh cho hai người.'),
(33,N'Kimbap trứng rau củ','kimbap-trung-rau-cu','mon-phu',65000,22000,N'Cơm cuộn rong biển với trứng, cà rốt, rau xanh và củ cải vàng.'),
(34,N'Kimbap cá ngừ','kimbap-ca-ngu','mon-phu',79000,27000,N'Rong biển cuộn cơm, cá ngừ tơi mềm và dưa leo giòn.'),
(35,N'Bánh gạo cay','banh-gao-cay','mon-phu',75000,26000,N'Bánh gạo dẻo nấu sốt ớt Hàn Quốc với chả cá và hành.'),
(36,N'Bánh gạo sốt kem','banh-gao-sot-kem','mon-phu',89000,30000,N'Bánh gạo dai mềm quyện sốt kem phô mai và thịt nguội.'),
(37,N'Mandu áp chảo','mandu-ap-chao','mon-phu',79000,27000,N'Bánh xếp nhân thịt rau củ áp chảo vàng giòn một mặt.'),
(38,N'Mandu hấp','mandu-hap','mon-phu',75000,26000,N'Bánh xếp tròn hấp nóng với nhân thịt băm và rau củ.'),
(39,N'Bánh hành hải sản','banh-hanh-hai-san','mon-phu',99000,34000,N'Bánh hành áp chảo cùng tôm và mực, viền bánh giòn thơm.'),
(40,N'Bánh kimchi áp chảo','banh-kimchi-ap-chao','mon-phu',85000,29000,N'Bánh bột mỏng trộn kimchi cải thảo, chiên giòn thơm vị ớt.'),
(41,N'Kimchi cải thảo','kimchi-cai-thao','mon-phu',35000,12000,N'Cải thảo lên men cùng ớt bột và tỏi, vị chua cay hài hòa.'),
(42,N'Dưa leo trộn cay','dua-leo-tron-cay','mon-phu',35000,12000,N'Dưa leo cắt lát trộn sốt ớt tỏi và mè rang.'),
(43,N'Cải bó xôi trộn mè','cai-bo-xoi-tron-me','mon-phu',39000,13000,N'Cải bó xôi chần vừa chín, trộn dầu mè và hạt mè.'),
(44,N'Giá đỗ trộn kiểu Hàn','gia-do-tron-kieu-han','mon-phu',29000,10000,N'Giá đỗ giòn nhẹ trộn hành và dầu mè thơm.'),
(45,N'Salad khoai tây','salad-khoai-tay','mon-phu',49000,17000,N'Khoai tây nghiền béo mịn trộn rau củ thái nhỏ.'),
(46,N'Trứng cuộn rau củ','trung-cuon-rau-cu','mon-phu',59000,20000,N'Trứng cuộn nhiều lớp với cà rốt và hành thái nhỏ.'),
(47,N'Trứng hấp thố đá','trung-hap-tho-da','mon-phu',55000,19000,N'Trứng đánh bông hấp nóng trong thố đen, rắc hành lá.'),
(48,N'Đậu hũ chiên hành','dau-hu-chien-hanh','mon-phu',49000,17000,N'Đậu hũ cắt khối chiên vàng ngoài, mềm bên trong, thêm hành tươi.'),
(49,N'Tôm chiên Tempura','tom-chien-tempura','mon-phu',95000,32000,N'Tôm áo bột mỏng chiên xốp giòn, dùng nóng.'),
(50,N'Mực khoanh chiên giòn','muc-khoanh-chien-gion','mon-phu',89000,30000,N'Mực cắt khoanh tẩm bột vàng giòn, giữ vị ngọt tự nhiên.'),
(51,N'Khoai lang chiên','khoai-lang-chien','mon-phu',45000,15000,N'Khoai lang cắt thanh, chiên vàng thơm và bùi ngọt.'),
(52,N'Bắp nướng phô mai','bap-nuong-pho-mai','mon-phu',65000,22000,N'Hạt bắp ngọt phủ phô mai nướng nóng trên chảo nhỏ.'),
(53,N'Salad rau củ tươi','salad-rau-cu-tuoi','mon-phu',55000,19000,N'Xà lách và cà chua bi trộn cùng rau củ nhiều màu.'),
(54,N'Salad gà nướng','salad-ga-nuong','mon-phu',85000,29000,N'Thịt gà nướng thái lát kết hợp rau xanh và cà chua.'),
(55,N'Salad rong biển','salad-rong-bien','mon-phu',49000,17000,N'Rong biển xanh giòn mát trộn mè rang.'),
(56,N'Chả cá xiên nước dùng','cha-ca-xien-nuoc-dung','mon-phu',65000,22000,N'Chả cá gấp xiên nấu nước dùng thanh ngọt.'),
(57,N'Trà chanh đá','tra-chanh-da','do-uong',35000,10000,N'Trà ủ thơm kết hợp chanh lát và đá mát lạnh.'),
(58,N'Trà đào','tra-dao','do-uong',45000,13000,N'Trà thanh nhẹ với những lát đào chín vàng mọng.'),
(59,N'Nước cam ép','nuoc-cam-ep','do-uong',49000,14000,N'Cam tươi ép giữ vị chua ngọt tự nhiên.'),
(60,N'Nước ép dưa hấu','nuoc-ep-dua-hau','do-uong',39000,11000,N'Dưa hấu ép mát dịu với sắc đỏ tự nhiên.'),
(61,N'Nước ép dứa','nuoc-ep-dua','do-uong',39000,11000,N'Dứa chín ép tươi, thơm nhẹ và chua ngọt.'),
(62,N'Sinh tố bơ','sinh-to-bo','do-uong',55000,16000,N'Bơ chín xay với sữa và đá cho kết cấu mịn béo.'),
(63,N'Sinh tố xoài','sinh-to-xoai','do-uong',49000,14000,N'Xoài chín xay mịn cùng sữa, vị ngọt thơm.'),
(64,N'Matcha sữa đá','matcha-sua-da','do-uong',55000,16000,N'Bột trà xanh đánh mịn kết hợp sữa tươi và đá.'),
(65,N'Cà phê sữa đá','ca-phe-sua-da','do-uong',39000,11000,N'Cà phê đậm vị hòa cùng sữa đặc, dùng lạnh.'),
(66,N'Chanh dâu tây','chanh-dau-tay','do-uong',49000,14000,N'Dâu tây kết hợp nước chanh tươi, vị chua ngọt.'),
(67,N'Sinh tố việt quất sữa chua','sinh-to-viet-quat-sua-chua','do-uong',59000,17000,N'Việt quất xay cùng sữa chua, thơm dịu và mịn.'),
(68,N'Sữa tươi trân châu đường đen','sua-tuoi-tran-chau-duong-den','do-uong',55000,16000,N'Sữa tươi mát lạnh cùng trân châu dai và đường đen.'),
(69,N'Bingsu xoài','bingsu-xoai','trang-mieng',89000,28000,N'Đá bào sữa mềm mịn phủ xoài chín cắt khối.'),
(70,N'Bingsu dâu tây','bingsu-dau-tay','trang-mieng',95000,30000,N'Đá bào sữa mát lạnh ăn kèm dâu tây tươi.'),
(71,N'Kem trà xanh','kem-tra-xanh','trang-mieng',55000,18000,N'Kem matcha mịn, vị trà thanh nhẹ cân bằng vị sữa.'),
(72,N'Bánh flan caramel','banh-flan-caramel','trang-mieng',39000,12000,N'Bánh trứng sữa mềm mượt với lớp caramel thơm.');
DECLARE @tag nvarchar(50)=N'KD Demo 20261217';
IF (SELECT COUNT(*) FROM dbo.tblMenuItem WHERE CreatedBy=@tag)=64 AND
   (SELECT COUNT(*) FROM dbo.tblUser WHERE Description=@tag)=16 AND
   (SELECT COUNT(*) FROM dbo.tblTables WHERE Description=@tag)=52 AND
   (SELECT COUNT(*) FROM dbo.tblArea WHERE Description=@tag)=5
BEGIN
    COMMIT;
    SELECT 'Already imported' AS Result;
    RETURN;
END;
IF ISNULL(@MediaReady,0)<>1 OR ISNULL(ISJSON(@DemoHashes),0)<>1 THROW 51003,'Missing local media or Identity parameters',1;
IF (SELECT COUNT(DISTINCT h.value) FROM OPENJSON(@DemoHashes) h JOIN @team e ON h.[key] COLLATE DATABASE_DEFAULT=e.login
    WHERE LEN(h.value)=84 AND h.value LIKE 'AQAAAA%')<>16 THROW 51004,'Invalid Identity parameters',1;
IF EXISTS(SELECT 1 FROM @team e WHERE e.job NOT IN ('Manager','Staff') OR
    (SELECT COUNT(*) FROM dbo.tblRole WHERE RoleName=e.job)<>1 OR
    (SELECT COUNT(*) FROM dbo.tblBranch WHERE BranchName=e.branch AND isActive=1)<>1)
    THROW 51005,'Branch or role mismatch',1;
IF EXISTS(SELECT 1 FROM dbo.tblUser u WITH(UPDLOCK,HOLDLOCK) JOIN @team e ON LTRIM(RTRIM(u.UserName))=e.login OR u.PhoneNumber=e.phone)
    THROW 51006,'Employee collision',1;
IF EXISTS(SELECT 1 FROM dbo.tblMenuItem m WITH(UPDLOCK,HOLDLOCK) JOIN @food f ON LTRIM(RTRIM(m.Title))=f.title OR m.Alias=f.slug OR m.Image=CONCAT('/assets/img/menu/sp',f.pic,'.jpg'))
 OR EXISTS(SELECT 1 FROM @food f WHERE (SELECT COUNT(*) FROM dbo.tblMenuCategory WHERE Alias=f.cat AND IsActive=1)<>1)
    THROW 51007,'Catalog mismatch',1;
IF EXISTS(SELECT 1 FROM dbo.tblTables t WITH(UPDLOCK,HOLDLOCK) JOIN @seats s ON REPLACE(t.TableName,' ','')=REPLACE(s.code,' ',''))
 OR EXISTS(SELECT 1 FROM @seats s JOIN dbo.tblBranch b ON b.BranchName=s.branch
    WHERE (SELECT COUNT(*) FROM dbo.tblArea a WITH(UPDLOCK,HOLDLOCK) WHERE a.IdBranch=b.IdBranch AND a.AreaName=s.area)<>1-s.newArea)
    THROW 51008,'Area or table collision',1;
IF NOT EXISTS(SELECT 1 FROM dbo.tblTable_type WITH(UPDLOCK,HOLDLOCK) WHERE MaxSeats=8 OR TypeName=N'Bàn 8 người')
    INSERT dbo.tblTable_type(TypeName,MaxSeats,isActive,Description) VALUES(N'Bàn 8 người',8,1,@tag);
IF EXISTS(SELECT 1 FROM @seats s WHERE (SELECT COUNT(*) FROM dbo.tblTable_type WHERE MaxSeats=s.seats AND isActive=1)<>1)
 OR (SELECT COUNT(*) FROM dbo.tblTable_status WHERE StatusName=N'Bàn trống' AND isActive=1 AND IdStatus=1)<>1
    THROW 51009,'Capacity or status mismatch',1;
INSERT dbo.tblArea(AreaName,IdBranch,isActive,Description)
SELECT DISTINCT s.area,b.IdBranch,1,@tag FROM @seats s JOIN dbo.tblBranch b ON b.BranchName=s.branch AND b.isActive=1 WHERE s.newArea=1;
IF @@ROWCOUNT<>5 THROW 51010,'Area count mismatch',1;
INSERT dbo.tblTables(TableName,IdArea,IdType,IdStatus,isActive,Description)
SELECT s.code,a.IdArea,t.IdType,st.IdStatus,1,@tag FROM @seats s JOIN dbo.tblBranch b ON b.BranchName=s.branch AND b.isActive=1
JOIN dbo.tblArea a ON a.AreaName=s.area AND a.IdBranch=b.IdBranch AND a.isActive=1
JOIN dbo.tblTable_type t ON t.MaxSeats=s.seats AND t.isActive=1
JOIN dbo.tblTable_status st ON st.StatusName=N'Bàn trống' AND st.IdStatus=1 AND st.isActive=1;
IF @@ROWCOUNT<>52 THROW 51011,'Table count mismatch',1;
DECLARE @added TABLE(uid int PRIMARY KEY,login nvarchar(50));
INSERT dbo.tblUser(UserName,[Password],LastName,FirstName,PhoneNumber,IdRole,isActive,Description)
OUTPUT inserted.IdUser,inserted.UserName INTO @added
SELECT e.login,h.value,e.surname,e.givenName,e.phone,r.IdRole,1,@tag FROM @team e JOIN dbo.tblRole r ON e.job=r.RoleName
JOIN OPENJSON(@DemoHashes) h ON h.[key] COLLATE DATABASE_DEFAULT=e.login;
IF @@ROWCOUNT<>16 THROW 51012,'Employee count mismatch',1;
INSERT dbo.tblUserBranch(IdUser,IdBranch,IsActive,AssignedAtUtc)
SELECT a.uid,b.IdBranch,1,SYSUTCDATETIME() FROM @added a JOIN @team e ON a.login=e.login JOIN dbo.tblBranch b ON b.BranchName=e.branch AND b.isActive=1;
IF @@ROWCOUNT<>16 THROW 51013,'Assignment count mismatch',1;
INSERT dbo.tblMenuItem(Title,Alias,Description,Detail,Price,PriceCost,Quantity,Star,Image,IdCategory,CreatedDate,CreatedBy,IsActive)
SELECT f.title,f.slug,f.descr,f.descr,f.price,f.cost,CASE WHEN f.price>=180000 THEN 12 WHEN f.price>=100000 THEN 18 ELSE 25 END,
0,CONCAT('/assets/img/menu/sp',f.pic,'.jpg'),c.IdCategory,GETDATE(),@tag,1
FROM @food f JOIN dbo.tblMenuCategory c ON f.cat=c.Alias AND c.IsActive=1;
IF @@ROWCOUNT<>64 THROW 51014,'Dish count mismatch',1;
IF (SELECT COUNT(*) FROM @team e JOIN dbo.tblUser u ON u.UserName=e.login AND u.isActive=1 AND u.Description=@tag
 JOIN dbo.tblRole r ON r.IdRole=u.IdRole AND r.RoleName=e.job JOIN dbo.tblUserBranch x ON x.IdUser=u.IdUser AND x.IsActive=1
 JOIN dbo.tblBranch b ON b.IdBranch=x.IdBranch AND b.BranchName=e.branch JOIN OPENJSON(@DemoHashes) h ON h.[key] COLLATE DATABASE_DEFAULT=e.login AND u.[Password]=h.value)<>16
 OR (SELECT COUNT(*) FROM @food f JOIN dbo.tblMenuItem m ON m.Title=f.title AND m.Alias=f.slug AND m.CreatedBy=@tag AND m.Price=f.price AND m.PriceCost=f.cost AND m.Image=CONCAT('/assets/img/menu/sp',f.pic,'.jpg'))<>64
 OR (SELECT COUNT(*) FROM @seats s JOIN dbo.tblTables t ON t.TableName=s.code AND t.Description=@tag AND t.IdStatus=1
 JOIN dbo.tblArea a ON a.IdArea=t.IdArea AND a.AreaName=s.area JOIN dbo.tblBranch b ON b.IdBranch=a.IdBranch AND b.BranchName=s.branch
 JOIN dbo.tblTable_type ty ON ty.IdType=t.IdType AND ty.MaxSeats=s.seats)<>52 THROW 51015,'Verification failed',1;
COMMIT;
SELECT 'Imported' AS Result;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
