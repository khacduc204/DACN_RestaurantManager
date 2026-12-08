using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Single policy for scheduling and actual seating. All writer callers retain their SQL locks.
public static class TableAvailability
{
    public static bool Fits(IEnumerable<tblBooking> bookings,DateTime date,string? slot,int? ignore=null,
        bool seating=false,DateTime? localNow=null)
    {
        var now=localNow??BookingSchedule.VietnamNow;
        var requested=BookingSchedule.Usage(date,slot);
        if(requested==null)return false;
        var start=seating?now:requested.Value.Start;
        var end=seating?new[]{requested.Value.End,now.AddMinutes(BookingSchedule.UsageMinutes)}.Max():requested.Value.End;
        foreach(var b in bookings.Where(b=>b.CheckoutCompleted&&b.IdBooking!=ignore))
        {
            if(!IsActiveOccupancy(b))continue;
            if(ReservationExpired(b,now))continue;
            var planned=BookingSchedule.Usage(b.BookingDate,b.TimeSlot);
            if(planned==null)return false;
            var actual=b.IdStatus==2||b.ServiceStartedAtUtc.HasValue;
            if(seating&&actual)return false; // Overstay never releases an occupied table.
            var occupiedStart=b.ServiceStartedAtUtc.HasValue?BookingSchedule.VietnamTime(b.ServiceStartedAtUtc.Value):planned.Value.Start;
            var occupiedEnd=actual?new[]{planned.Value.End,occupiedStart.AddMinutes(BookingSchedule.UsageMinutes),now}.Max()
                :planned.Value.Start.AddMinutes(BookingSchedule.UsageMinutes);
            if(BookingSchedule.Intersects(start,end,occupiedStart,occupiedEnd))return false;
        }
        return true;
    }

    public static Task<List<tblBooking>> ReadAsync(KDContext db,int[] tables)
        =>db.tblBooking.AsNoTracking().Where(b=>b.CheckoutCompleted&&b.IdTable.HasValue&&tables.Contains(b.IdTable.Value)&&
            b.isActive&&b.ServiceEndedAtUtc==null&&b.IdStatus!=3&&b.IdStatus!=4).ToListAsync();

    public static async Task<bool> AvailableAsync(KDContext db,int tableId,DateTime date,string? slot,
        int? ignore=null,bool seating=false,int? branchId=null,int? guests=null)
    {
        if(!await db.tblTables.AnyAsync(t=>t.IdTable==tableId&&t.isActive&&t.Area!=null&&t.Area.isActive&&
            t.Area.Branch!=null&&t.Area.Branch.IsActive&&(!branchId.HasValue||t.Area.IdBranch==branchId)&&
            (!guests.HasValue||t.Type==null||!t.Type.MaxSeats.HasValue||t.Type.MaxSeats>=guests)))return false;
        return Fits(await ReadAsync(db,[tableId]),date,slot,ignore,seating);
    }

    public static int EffectiveStatus(IEnumerable<tblBooking> rows,DateTime? localNow=null)
        => Describe(rows,localNow).StatusId;

    private static bool IsActiveOccupancy(tblBooking b) =>
        b.CheckoutCompleted && b.isActive && b.ServiceEndedAtUtc==null && b.IdStatus is not (3 or 4);

    // Expiry releases only the reservation's claim on a table, never the Booking or its finances.
    // A legacy range contributes its start; the approved reservation window is always 120 minutes.
    public static bool ReservationExpired(tblBooking b,DateTime? localNow=null) =>
        b.IdStatus==1&&!b.ServiceStartedAtUtc.HasValue&&
        BookingSchedule.Appointment(b.BookingDate,b.TimeSlot) is DateTime start&&
        (localNow??BookingSchedule.VietnamNow)>=start.AddMinutes(BookingSchedule.UsageMinutes);

    public static bool CanCheckIn(tblBooking b,DateTime? localNow=null)
    {
        var now=localNow??BookingSchedule.VietnamNow;
        return IsActiveOccupancy(b)&&b.IdStatus==1&&!b.ServiceStartedAtUtc.HasValue&&
            BookingSchedule.Appointment(b.BookingDate,b.TimeSlot) is DateTime start&&
            now>=start.AddMinutes(-BookingSchedule.EarlyCheckInMinutes)&&!ReservationExpired(b,now);
    }

    public static string StatusName(int status) => status switch
    { 1=>"Bàn trống",2=>"Đã đặt trước",3=>"Đang phục vụ",_=>"Không xác định" };
    public static string StatusBadge(int status) => status switch
    { 1=>"bg-success",2=>"bg-warning text-dark",3=>"bg-danger",_=>"bg-secondary" };

    // The screen describes NOW, not all future slots. Keep the displayed customer
    // tied to the Booking that establishes the state; future appointments are previews.
    public static (int StatusId,tblBooking? Booking,bool Upcoming) Describe(IEnumerable<tblBooking> rows,DateTime? localNow=null)
    {
        var now=localNow??BookingSchedule.VietnamNow;
        var bookings=rows.Where(b=>IsActiveOccupancy(b)&&!ReservationExpired(b,now)).ToArray();
        var serving=bookings.Where(b=>b.IdStatus==2||b.ServiceStartedAtUtc.HasValue)
            .OrderBy(b=>b.ServiceStartedAtUtc??DateTime.MaxValue).ThenBy(b=>b.IdBooking).FirstOrDefault();
        if(serving!=null)return(3,serving,false);
        var reservations=bookings.OrderBy(b=>BookingSchedule.Appointment(b.BookingDate,b.TimeSlot)??DateTime.MinValue)
            .ThenBy(b=>b.IdBooking).ToArray();
        // Unknown historical times remain fail-closed; valid unseated reservations expire independently of cancellation.
        var reserved=reservations.FirstOrDefault(b=>BookingSchedule.Usage(b.BookingDate,b.TimeSlot) is not {} range||
            now>=range.Start.AddMinutes(-BookingSchedule.EarlyCheckInMinutes));
        if(reserved!=null)return(2,reserved,false);
        return(1,reservations.FirstOrDefault(),reservations.Length>0);
    }

    public static async Task RefreshAsync(KDContext db,params int[] ids)
    {
        var tables=await db.tblTables.Where(t=>ids.Contains(t.IdTable)).ToListAsync();
        var rows=await ReadAsync(db,ids);
        foreach(var tracked in db.ChangeTracker.Entries<tblBooking>().Where(e=>e.State!=EntityState.Unchanged&&e.State!=EntityState.Detached))
        {
            rows.RemoveAll(b=>b.IdBooking==tracked.Entity.IdBooking);
            if(tracked.State!=EntityState.Deleted&&tracked.Entity.IdTable.HasValue&&ids.Contains(tracked.Entity.IdTable.Value))rows.Add(tracked.Entity);
        }
        foreach(var table in tables)table.IdStatus=EffectiveStatus(rows.Where(b=>b.IdTable==table.IdTable));
    }

    // Used by the table screen only when its cached DB state differs from the live policy.
    // Match mutation lock order (Bookings, then tables). Re-read under locks, never persist the screen's old snapshot.
    public static async Task SynchronizeStoredAsync(KDContext db,int[] ids)
    {
        if(ids.Length==0||db.Database.CurrentTransaction!=null)return;
        ids=ids.Distinct().OrderBy(id=>id).ToArray();
        await using var tx=await PaymentTransaction.BeginAsync(db);
        if(db.Database.IsSqlServer())
        {
            var json=System.Text.Json.JsonSerializer.Serialize(ids);
            await db.Database.SqlQuery<int>($"SELECT IdBooking AS Value FROM dbo.tblBooking WITH(UPDLOCK,HOLDLOCK) WHERE IdTable IN (SELECT CONVERT(int,value) FROM OPENJSON({json}))").OrderBy(id=>id).ToArrayAsync();
        }
        foreach(var id in ids)await PaymentTransaction.LockTableAsync(db,id);
        await RefreshAsync(db,ids);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
}
