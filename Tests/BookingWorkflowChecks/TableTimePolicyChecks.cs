using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;

internal static class TableTimePolicyChecks
{
    public static void Run()
    {
        var day=new DateTime(2030,1,10);var before=day.AddDays(-1);var count=0;
        void Check(bool pass,string name){if(!pass)throw new Exception(name);count++;}
        var a=new tblBooking{IdBooking=1,IdTable=1,BookingDate=day,TimeSlot="12:00",IdStatus=1,isActive=true};
        foreach(var slot in new[]{"09:30","10:00","14:00","14:30","15:00","18:00"})Check(TableAvailability.Fits([a],day,slot,localNow:before),"available "+slot);
        foreach(var slot in new[]{"10:30","11:00","12:00","12:30","13:00"})Check(!TableAvailability.Fits([a],day,slot,localNow:before),"conflict "+slot);
        Check(!BookingSchedule.Overlaps("12:00","14:00"),"adjacent bookings need no buffer");
        Check(TableAvailability.Fits([a],day.AddDays(1),"12:00",localNow:before),"next day");
        Check(TableAvailability.EffectiveStatus([a],before)==1,"future does not block current status");
        Check(TableAvailability.EffectiveStatus([a],day.AddHours(11).AddMinutes(45))==2,"near appointment");
        a.IdStatus=2;a.ServiceStartedAtUtc=day.AddHours(5); // 12:00 Vietnam.
        Check(TableAvailability.EffectiveStatus([a],day.AddHours(16))==3,"overstay serving");
        Check(!TableAvailability.Fits([a],day,"16:00",seating:true,localNow:day.AddHours(16)),"overstay blocks actual seating");
        Check(TableAvailability.Fits([a],day.AddDays(1),"12:00",localNow:day.AddHours(16)),"serving permits future schedule");
        Check(!TableAvailability.Fits([a],day,"14:00",seating:true,localNow:day.AddHours(14)),"14:00 cannot check in while previous guest remains");
        Check(TableAvailability.Fits([],day,"12:00",seating:true,localNow:day.AddHours(12)),"empty transfer destination accepts actual seating");
        var next=new tblBooking{IdBooking=2,IdTable=2,BookingDate=day,TimeSlot="13:00",IdStatus=1,isActive=true};
        Check(!TableAvailability.Fits([next],day,"12:00",seating:true,localNow:day.AddHours(12)),"transfer destination rejects conflicting future reservation");
        a.IdTable=2;
        Check(TableAvailability.EffectiveStatus(new[]{a}.Where(b=>b.IdTable==1),day.AddHours(12))==1,"transfer releases old table immediately");
        Check(TableAvailability.EffectiveStatus(new[]{a}.Where(b=>b.IdTable==2),day.AddHours(12))==3,"transfer new table serving");
        Check(TableAvailability.EffectiveStatus([next],day.AddHours(13))==2,"other due booking keeps old table reserved");
        a.ServiceEndedAtUtc=day.AddHours(6);a.isActive=false;a.IdStatus=4; // 13:00 Vietnam.
        Check(TableAvailability.Fits([a],day,"13:00",seating:true,localNow:day.AddHours(13)),"finish releases immediately");
        Check(TableAvailability.EffectiveStatus([a],day.AddHours(13))==1,"finished table immediately empty");
        a.isActive=true;a.IdStatus=1;a.ServiceStartedAtUtc=null;a.ServiceEndedAtUtc=null;a.TimeSlot="23:00 - 01:00";
        Check(!TableAvailability.Fits([a],day.AddDays(1),"00:30",localNow:before),"legacy overnight conflict");
        Check(TableAvailability.Fits([a],day.AddDays(1),"01:00",localNow:before),"legacy overnight adjacent endpoint");
        a.TimeSlot="unknown";Check(!TableAvailability.Fits([a],day,"18:00",localNow:before),"unknown historical interval fail closed");
        a.TimeSlot="12:00";
        Check(!TableAvailability.Fits([a],day,"10:30",seating:true,localNow:day.AddHours(10).AddMinutes(30)),"walk-in needs full interval before next booking");
        Check(!BookingCancellationPolicy.CanRequest(a,true,day.AddHours(12).AddMinutes(14)),"no show grace");
        Check(BookingCancellationPolicy.CanRequest(a,true,day.AddHours(12).AddMinutes(16)),"no show after grace");
        Check(TableAvailability.EffectiveStatus([a],day.AddHours(13).AddMinutes(59))==2,"unseated reservation holds before 120 minutes");
        Check(TableAvailability.EffectiveStatus([a],day.AddHours(14))==1,"unseated reservation expires at 120 minutes");
        Check(TableAvailability.Describe([a],day.AddDays(1)).Booking==null,"expired reservation not shown as upcoming or customer");
        Check(TableAvailability.Fits([a],day,"15:00",seating:true,localNow:day.AddHours(15)),"expired no show releases actual seating without cancellation");
        Check(TableAvailability.Fits([a],day.AddDays(1),"12:00",seating:true,localNow:day.AddDays(1).AddHours(12)),"previous day unseated booking releases table");
        Check(!TableAvailability.CanCheckIn(a,day.AddHours(11).AddMinutes(44)),"check-in before early allowance denied");
        Check(TableAvailability.CanCheckIn(a,day.AddHours(11).AddMinutes(45)),"check-in 15 minutes early allowed");
        Check(TableAvailability.CanCheckIn(a,day.AddHours(13).AddMinutes(59)),"late arrival inside window requires availability but not auto no-show");
        Check(!TableAvailability.CanCheckIn(a,day.AddHours(14)),"expired booking cannot check in directly");
        Check(!TableAvailability.Fits([a],day,"13:30",seating:true,localNow:day.AddHours(13).AddMinutes(30)),"unexpired reservation still blocks seating");
        var later=new tblBooking{IdBooking=3,IdTable=1,BookingDate=day,TimeSlot="14:00",IdStatus=1,isActive=true};
        Check(TableAvailability.Describe([a,later],day.AddHours(14)).Booking?.IdBooking==3,"next effective booking supplies table state");
        Check(!TableAvailability.Fits([a,later],day,"14:00",seating:true,localNow:day.AddHours(14)),"release does not ignore another effective reservation");
        Check(TableAvailability.Fits([a,later],day,"14:00",ignore:3,seating:true,localNow:day.AddHours(14)),"next reservation can take expired predecessor table");
        a.IdStatus=2;a.ServiceStartedAtUtc=day.AddHours(5);
        Check(!TableAvailability.ReservationExpired(a,day.AddDays(1)),"check-in never expires");
        Check(TableAvailability.EffectiveStatus([a],day.AddDays(1))==3,"serving remains across midnight");
        Check(!TableAvailability.Fits([a],day.AddDays(1),"12:00",seating:true,localNow:day.AddDays(1).AddHours(12)),"overnight service blocks actual seating");
        a.IdStatus=1; // Timestamp remains authoritative even if a legacy status disagrees.
        Check(TableAvailability.EffectiveStatus([a],day.AddDays(1))==3,"service timestamp protects occupied table with legacy status");
        a.ServiceStartedAtUtc=null;a.TimeSlot="23:00 - 04:00";
        Check(TableAvailability.ReservationExpired(a,day.AddDays(1).AddHours(1)),"legacy range expiry uses start plus 120 minutes");
        a.TimeSlot="unknown";
        Check(!TableAvailability.ReservationExpired(a,day.AddDays(1))&&TableAvailability.EffectiveStatus([a],day.AddDays(1))==2,"unknown appointment does not release speculatively");
        Console.WriteLine($"PASS: {count} table-time policy checks; no database, SMTP or provider access.");
    }
}
