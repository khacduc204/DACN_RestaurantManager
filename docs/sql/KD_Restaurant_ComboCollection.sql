-- Only after verified COPY_ONLY backup and deployment of the combo images.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF DB_NAME() <> N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) <> N'KHACDUC204\SQLEXPRESS' OR @@TRANCOUNT <> 0
    THROW 51000, 'Unexpected target or ambient transaction.', 1;
DECLARE @sets TABLE (k int PRIMARY KEY, Name nvarchar(200) UNIQUE, Description nvarchar(1000), Image nvarchar(500), Price int);
INSERT @sets VALUES
(1,N'Trưa Seoul',N'Cho 1 người. Cơm chiên kimchi, Kimchi cải thảo, Trà chanh đá.',N'/uploads/combos/kd-seoul.jpg',169000),
(2,N'Cơm cá hồi Jeju',N'Cho 1 người. Cơm cá hồi sốt tương, Salad rong biển, Trà đào.',N'/uploads/combos/kd-jeju.jpg',255000),
(3,N'Japchae thanh vị',N'Cho 1 người. Miến trộn Japchae, Mandu áp chảo, Nước ép dưa hấu.',N'/uploads/combos/kd-japchae.jpg',215000),
(4,N'Hẹn hò Bulgogi',N'Cho 2 người. Bò Bulgogi xào hành, Cơm chiên kimchi, Trứng cuộn rau củ, 2 × Trà đào.',N'/uploads/combos/kd-bulgogi.jpg',389000),
(5,N'Gà cay Hongdae',N'Cho 2 người. Gà xào bắp cải Dakgalbi, Kimbap trứng rau củ, Bánh gạo cay, 2 × Trà chanh đá.',N'/uploads/combos/kd-hongdae.jpg',325000),
(6,N'Đôi vị Busan',N'Cho 2 người. Mực xào cay Ojingeo, Miến trộn Japchae, Mandu hấp, 2 × Nước ép dứa.',N'/uploads/combos/kd-busan.jpg',389000),
(7,N'Sum vầy Budae',N'Cho 4 người. Lẩu quân đội Budae, Cánh gà sốt Yangnyeom, 2 × Kimbap trứng rau củ, Bắp nướng phô mai, 4 × Trà chanh đá.',N'/uploads/combos/kd-budae.jpg',659000),
(8,N'Gia đình Galbi',N'Cho 4 người. Sườn bò nướng Galbi, Bò Bulgogi xào hành, 2 × Cơm chiên kimchi, Salad rau củ tươi, Kimchi cải thảo, 4 × Trà đào.',N'/uploads/combos/kd-galbi.jpg',809000),
(9,N'Quà vặt Myeongdong',N'Cho 2 người. Bánh gạo cay, Chả cá xiên nước dùng, Khoai lang chiên, 2 × Trà chanh đá.',N'/uploads/combos/kd-myeongdong.jpg',229000),
(10,N'Bingsu đôi',N'Cho 2 người. Bingsu xoài, Bingsu dâu tây.',N'/uploads/combos/kd-bingsu.jpg',165000);
DECLARE @menu TABLE (id int PRIMARY KEY, title nvarchar(500), retail int, cost int, img nvarchar(500));
INSERT @menu VALUES
(18,N'Bò Bulgogi xào hành',169000,64000,N'/assets/img/menu/sp9.jpg'),
(19,N'Mực xào cay Ojingeo',159000,60000,N'/assets/img/menu/sp10.jpg'),
(20,N'Cơm chiên kimchi',115000,44000,N'/assets/img/menu/sp11.jpg'),
(22,N'Sườn bò nướng Galbi',229000,87000,N'/assets/img/menu/sp13.jpg'),
(23,N'Gà xào bắp cải Dakgalbi',149000,57000,N'/assets/img/menu/sp14.jpg'),
(25,N'Cơm cá hồi sốt tương',189000,72000,N'/assets/img/menu/sp16.jpg'),
(26,N'Miến trộn Japchae',119000,45000,N'/assets/img/menu/sp17.jpg'),
(35,N'Cánh gà sốt Yangnyeom',145000,55000,N'/assets/img/menu/sp26.jpg'),
(40,N'Lẩu quân đội Budae',259000,98000,N'/assets/img/menu/sp31.jpg'),
(42,N'Kimbap trứng rau củ',65000,22000,N'/assets/img/menu/sp33.jpg'),
(44,N'Bánh gạo cay',75000,26000,N'/assets/img/menu/sp35.jpg'),
(46,N'Mandu áp chảo',79000,27000,N'/assets/img/menu/sp37.jpg'),
(47,N'Mandu hấp',75000,26000,N'/assets/img/menu/sp38.jpg'),
(50,N'Kimchi cải thảo',35000,12000,N'/assets/img/menu/sp41.jpg'),
(55,N'Trứng cuộn rau củ',59000,20000,N'/assets/img/menu/sp46.jpg'),
(60,N'Khoai lang chiên',45000,15000,N'/assets/img/menu/sp51.jpg'),
(61,N'Bắp nướng phô mai',65000,22000,N'/assets/img/menu/sp52.jpg'),
(62,N'Salad rau củ tươi',55000,19000,N'/assets/img/menu/sp53.jpg'),
(64,N'Salad rong biển',49000,17000,N'/assets/img/menu/sp55.jpg'),
(65,N'Chả cá xiên nước dùng',65000,22000,N'/assets/img/menu/sp56.jpg'),
(66,N'Trà chanh đá',35000,10000,N'/assets/img/menu/sp57.jpg'),
(67,N'Trà đào',45000,13000,N'/assets/img/menu/sp58.jpg'),
(69,N'Nước ép dưa hấu',39000,11000,N'/assets/img/menu/sp60.jpg'),
(70,N'Nước ép dứa',39000,11000,N'/assets/img/menu/sp61.jpg'),
(78,N'Bingsu xoài',89000,28000,N'/assets/img/menu/sp69.jpg'),
(79,N'Bingsu dâu tây',95000,30000,N'/assets/img/menu/sp70.jpg');
DECLARE @parts TABLE (k int,id int,qty int,PRIMARY KEY(k,id));
INSERT @parts VALUES
(1,20,1),(1,50,1),(1,66,1),
(2,25,1),(2,64,1),(2,67,1),
(3,26,1),(3,46,1),(3,69,1),
(4,18,1),(4,20,1),(4,55,1),(4,67,2),
(5,23,1),(5,42,1),(5,44,1),(5,66,2),
(6,19,1),(6,26,1),(6,47,1),(6,70,2),
(7,40,1),(7,35,1),(7,42,2),(7,61,1),(7,66,4),
(8,22,1),(8,18,1),(8,20,2),(8,62,1),(8,50,1),(8,67,4),
(9,44,1),(9,65,1),(9,60,1),(9,66,2),
(10,78,1),(10,79,1);
DECLARE @added TABLE (id int PRIMARY KEY, name nvarchar(200));
BEGIN TRY
 BEGIN TRAN;
 DECLARE @lock int;
 EXEC @lock=sys.sp_getapplock @Resource='KD_ComboCollection', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=5000;
 IF @lock<0 THROW 51001,'Catalog is busy.',1;
 IF EXISTS (SELECT id,title,retail,cost,img FROM @menu EXCEPT
    SELECT m.IdMenuItem,m.Title,CASE WHEN m.PriceSale>0 THEN m.PriceSale ELSE m.Price END,m.PriceCost,m.Image
    FROM dbo.tblMenuItem m WITH(HOLDLOCK) JOIN dbo.tblMenuCategory g WITH(HOLDLOCK) ON g.IdCategory=m.IdCategory
    WHERE m.IsActive=1 AND g.IsActive=1)
    THROW 51002,'Menu or category changed.',1;
 IF EXISTS(SELECT s.k FROM @sets s JOIN @parts p ON p.k=s.k JOIN @menu m ON m.id=p.id
    GROUP BY s.k,s.Price HAVING s.Price<=SUM(m.cost*p.qty) OR s.Price NOT BETWEEN SUM(m.retail*p.qty)*0.85 AND SUM(m.retail*p.qty)*0.95)
    THROW 51003,'Invalid price.',1;
 DECLARE @existing TABLE(id int, name nvarchar(200), img nvarchar(500), parts varchar(max));
 INSERT @existing
 SELECT c.IdCombo,c.Name,c.Image,STRING_AGG(CONCAT(i.IdMenuItem,':',i.Quantity),',') WITHIN GROUP(ORDER BY i.IdMenuItem)
 FROM dbo.tblCombo c WITH(UPDLOCK,HOLDLOCK) LEFT JOIN dbo.tblComboItem i WITH(HOLDLOCK) ON i.IdCombo=c.IdCombo
 GROUP BY c.IdCombo,c.Name,c.Image;
 IF EXISTS (SELECT 1 FROM @sets s
   JOIN (SELECT k,STRING_AGG(CONCAT(id,':',qty),',') WITHIN GROUP(ORDER BY id) sig FROM @parts GROUP BY k) p ON p.k=s.k
   JOIN @existing e ON e.name=s.Name OR e.img=s.Image OR e.parts=p.sig
   JOIN dbo.tblCombo c ON c.IdCombo=e.id
   WHERE e.name<>s.Name OR ISNULL(e.img,'')<>s.Image OR e.parts<>p.sig OR c.Price<>s.Price OR ISNULL(c.Description,'')<>s.Description
      OR c.IsActive<>1 OR c.ApplyToAllBranches<>1 OR c.OrderTypeScope<>3)
    THROW 51004,'Conflicting name, image, composition or updated combo.',1;
 INSERT dbo.tblCombo(Name,Description,Image,Price,IsActive,ApplyToAllBranches,CreatedAtUtc,OrderTypeScope)
 OUTPUT inserted.IdCombo,inserted.Name INTO @added
 SELECT Name,Description,Image,Price,1,1,SYSUTCDATETIME(),3 FROM @sets s WHERE NOT EXISTS(SELECT 1 FROM @existing e WHERE e.name=s.Name);
 INSERT dbo.tblComboItem(IdCombo,IdMenuItem,Quantity)
 SELECT a.id,p.id,p.qty FROM @added a JOIN @sets s ON a.name=s.Name JOIN @parts p ON p.k=s.k;
 IF (SELECT COUNT(*) FROM dbo.tblCombo c JOIN @sets s ON c.Name=s.Name)<>10 OR EXISTS(
   SELECT k,id,qty FROM @parts EXCEPT SELECT s.k,i.IdMenuItem,i.Quantity FROM @sets s JOIN dbo.tblCombo c ON c.Name=s.Name JOIN dbo.tblComboItem i ON i.IdCombo=c.IdCombo)
    THROW 51005,'Incomplete combo collection.',1;
 COMMIT;
 SELECT COUNT(*) AS Added FROM @added;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
