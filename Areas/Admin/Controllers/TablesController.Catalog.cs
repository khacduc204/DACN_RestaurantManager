using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers;

public partial class TablesController
{
    private Task<bool> DuplicateTableAsync(string name,int? branch,int except) => _context.tblTables.AnyAsync(t=>
        t.IdTable!=except && t.Area!=null && t.Area.IdBranch==branch && t.TableName!=null && t.TableName.Trim().ToUpper()==name.Trim().ToUpper());
    private Task<bool> DuplicateAreaAsync(string name,int branch,int except) => _context.tblArea.AnyAsync(a=>
        a.IdArea!=except && a.IdBranch==branch && a.AreaName!=null && a.AreaName.Trim().ToUpper()==name.Trim().ToUpper());

    private async Task LoadCatalogAsync(TableManagementViewModel model,IQueryable<tblBranch> scope)
    {
        model.Areas=await _context.tblArea.AsNoTracking().Where(a=>scope.Any(b=>b.IdBranch==a.IdBranch))
            .OrderBy(a=>a.AreaName).Select(a=>new AreaCatalogRow{Id=a.IdArea,BranchId=a.IdBranch!.Value,
                BranchName=a.Branch!.BranchName??"",AreaName=a.AreaName??"",Description=a.Description,IsActive=a.isActive,TableCount=a.Tables.Count}).ToListAsync();
        model.CreateOptions.Areas=model.Areas.Select(a=>new AreaOption{Id=a.Id,Name=a.AreaName+(a.IsActive?"":" (ngừng hoạt động)"),BranchId=a.BranchId,IsActive=a.IsActive}).ToList();
        model.Types=await _context.tblTable_type.AsNoTracking().OrderBy(t=>t.TypeName)
            .Select(t=>new TypeCatalogRow{Id=t.IdType,TypeName=t.TypeName??"",MaxSeats=t.MaxSeats??0,Description=t.Description,IsActive=t.isActive,
                TableCount=t.Tables.Count,CanManage=!t.Tables.Any(tb=>tb.Area==null||!scope.Any(b=>b.IdBranch==tb.Area.IdBranch))}).ToListAsync();
        model.Inventory=await _context.tblTables.AsNoTracking().Where(t=>t.Area!=null&&scope.Any(b=>b.IdBranch==t.Area.IdBranch))
            .OrderBy(t=>t.TableName).Select(t=>new TableCardViewModel{Id=t.IdTable,TableName=t.TableName??"",AreaId=t.IdArea,
                AreaLabel=t.Area!.AreaName,BranchId=t.Area.IdBranch,BranchLabel=t.Area.Branch!.BranchName,
                TypeId=t.IdType,TypeName=t.Type!=null?t.Type.TypeName:null,MaxSeats=t.Type!=null?t.Type.MaxSeats:null,
                Description=t.Description,IsActive=t.isActive,StatusId=t.IdStatus}).ToListAsync();
        var bookings=(await TableAvailability.ReadAsync(_context,model.Inventory.Select(t=>t.Id).ToArray())).ToLookup(b=>b.IdTable!.Value);
        foreach(var table in model.Inventory)
        {
            table.StatusId=TableAvailability.EffectiveStatus(bookings[table.Id]);
            table.StatusName=TableAvailability.StatusName(table.StatusId.Value);
            table.StatusBadgeClass=TableAvailability.StatusBadge(table.StatusId.Value);
        }
    }

    // All delete checks run inside a serializable transaction; FK errors remain a final safety net.
    private async Task<IActionResult> CatalogWriteAsync(Func<Task<string>> write)
    {
        if(!ModelState.IsValid)return BadRequest(new{success=false,message=ModelState.Values.SelectMany(v=>v.Errors).FirstOrDefault()?.ErrorMessage??"Dữ liệu không hợp lệ."});
        try
        {
            await using var tx=await PaymentTransaction.BeginAsync(_context);
            var message=await write();
            await _context.SaveChangesAsync();await tx.CommitAsync();
            return Json(new{success=true,message,redirectUrl=Url.Action(nameof(Index))});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(OrderValueException ex){return Conflict(new{success=false,message=ex.Message});}
        catch(DbUpdateException ex){_logger.LogWarning(ex,"Không lưu được danh mục bàn");return Conflict(new{success=false,message="Dữ liệu đang được sử dụng hoặc vừa thay đổi. Vui lòng tải lại trang."});}
    }

    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> EditArea(AreaEditRequest request)=>CatalogWriteAsync(async()=>
    {
        var scope=ScopedBranches();
        var area=await _context.tblArea.SingleOrDefaultAsync(a=>a.IdArea==request.Id&&scope.Any(b=>b.IdBranch==a.IdBranch))??throw new UnauthorizedAccessException();
        if(!await scope.AnyAsync(b=>b.IdBranch==request.BranchId&&b.IsActive))throw new UnauthorizedAccessException();
        if(string.IsNullOrWhiteSpace(request.AreaName))throw new OrderValueException("Vui lòng nhập tên khu vực.");
        if(area.IdBranch!=request.BranchId && await _context.tblTables.AnyAsync(t=>t.IdArea==area.IdArea))
            throw new OrderValueException("Không chuyển khu vực có bàn sang cơ sở khác. Hãy quản lý từng bàn trước.");
        if(!request.IsActive&&await _context.tblTables.AnyAsync(t=>t.IdArea==area.IdArea&&t.isActive))
            throw new OrderValueException("Khu vực còn bàn hoạt động. Hãy ngừng các bàn đủ điều kiện trước.");
        if(await DuplicateAreaAsync(request.AreaName,request.BranchId,request.Id))throw new OrderValueException("Tên khu vực đã tồn tại trong cơ sở này.");
        area.AreaName=request.AreaName.Trim();area.IdBranch=request.BranchId;area.Description=request.Description?.Trim();area.isActive=request.IsActive;
        return "Đã cập nhật khu vực.";
    });

    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteArea(int id)=>CatalogWriteAsync(async()=>
    {
        var scope=ScopedBranches();var area=await _context.tblArea.SingleOrDefaultAsync(a=>a.IdArea==id&&scope.Any(b=>b.IdBranch==a.IdBranch))??throw new UnauthorizedAccessException();
        if(await _context.tblTables.AnyAsync(t=>t.IdArea==id))throw new OrderValueException("Không xóa khu vực đang có bàn, kể cả bàn đã ngừng hoạt động.");
        _context.tblArea.Remove(area);return "Đã xóa khu vực chưa được sử dụng.";
    });

    private async Task<tblTable_type> TypeForWriteAsync(int id)
    {
        var type=await _context.tblTable_type.SingleOrDefaultAsync(t=>t.IdType==id)??throw new OrderValueException("Không tìm thấy loại bàn.");
        var scope=ScopedBranches();
        if(await _context.tblTables.AnyAsync(t=>t.IdType==id&&(t.Area==null||!scope.Any(b=>b.IdBranch==t.Area.IdBranch))))throw new UnauthorizedAccessException();
        return type;
    }
    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> CreateType(TableTypeRequest request)=>SaveType(request,false);
    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> EditType(TableTypeRequest request)=>SaveType(request,true);
    private Task<IActionResult> SaveType(TableTypeRequest request,bool edit)=>CatalogWriteAsync(async()=>
    {
        if(string.IsNullOrWhiteSpace(request.TypeName))throw new OrderValueException("Vui lòng nhập tên loại bàn.");
        if(!await ScopedBranches().AnyAsync())throw new UnauthorizedAccessException();
        var type=edit?await TypeForWriteAsync(request.Id):new tblTable_type();
        if(await _context.tblTable_type.AnyAsync(t=>t.IdType!=type.IdType&&t.TypeName!=null&&t.TypeName.Trim().ToUpper()==request.TypeName.Trim().ToUpper()))throw new OrderValueException("Tên loại bàn đã tồn tại.");
        if(edit&&(type.MaxSeats!=request.MaxSeats||!request.IsActive))
        {
            var ids=await _context.tblTables.Where(t=>t.IdType==type.IdType).Select(t=>t.IdTable).ToArrayAsync();
            if((await TableAvailability.ReadAsync(_context,ids)).Any(b=>!TableAvailability.ReservationExpired(b)))
                throw new OrderValueException("Không đổi sức chứa/ngừng loại bàn khi còn lịch hoặc lượt phục vụ hoạt động.");
            if(!request.IsActive&&await _context.tblTables.AnyAsync(t=>t.IdType==type.IdType&&t.isActive))throw new OrderValueException("Loại bàn còn bàn hoạt động.");
        }
        type.TypeName=request.TypeName.Trim();type.Description=request.Description?.Trim();type.MaxSeats=request.MaxSeats;type.isActive=request.IsActive;
        if(!edit)_context.tblTable_type.Add(type);
        return edit?"Đã cập nhật loại bàn.":"Đã thêm loại bàn.";
    });
    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteType(int id)=>CatalogWriteAsync(async()=>
    {
        var type=await TypeForWriteAsync(id);
        if(await _context.tblTables.AnyAsync(t=>t.IdType==id))throw new OrderValueException("Không xóa loại bàn đang được sử dụng.");
        _context.tblTable_type.Remove(type);return "Đã xóa loại bàn chưa được sử dụng.";
    });
    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> Delete(int id)=>CatalogWriteAsync(async()=>
    {
        var scope=ScopedBranches();var table=await _context.tblTables.SingleOrDefaultAsync(t=>t.IdTable==id&&t.Area!=null&&scope.Any(b=>b.IdBranch==t.Area.IdBranch))??throw new UnauthorizedAccessException();
        await PaymentTransaction.LockTableAsync(_context,id);
        if(await _context.tblBooking.AnyAsync(b=>b.IdTable==id)||await _context.tblOrder.AnyAsync(o=>o.IdTable==id)||
            await _context.BookingConfirmations.AnyAsync(c=>c.FirstTableId==id))
            throw new OrderValueException("Bàn đã có lịch sử Booking/Order. Không xóa; chỉ ngừng hoạt động khi không còn lịch/phục vụ.");
        _context.tblTables.Remove(table);return "Đã xóa bàn chưa được sử dụng.";
    });
}
