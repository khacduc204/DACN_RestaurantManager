using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace KD_Restaurant.Models;

[Table("tblBookingRefundObligation", Schema="dbo")]
public sealed class BookingRefundObligation
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public int BookingId { get; set; }
    public bool NoShow { get; set; }
    public long Basis { get; set; }
    public long Fee { get; set; }
    public long PointValue { get; set; }
    public long UsedPoints { get; set; }
    public long ReversedEarn { get; set; }
    public long Captured { get; set; }
    public long Deducted { get; set; }
    public long Due { get; set; }
    public string SourcesJson { get; set; } = "[]";
    public string HistoryJson { get; set; } = "[]";
    [Timestamp] public byte[] Version { get; set; } = [];
    [NotMapped] public BookingRefundSource[] Sources => JsonSerializer.Deserialize<BookingRefundSource[]>(SourcesJson)!;
    [NotMapped] public BookingRefundEvent[] History => JsonSerializer.Deserialize<BookingRefundEvent[]>(HistoryJson)!;
}

public sealed record BookingRefundSource(int OrderId, Guid? Receipt, LedgerMethod Method, int Captured,
    long AlreadyRefunded, long Held, long Due)
{
    public string Label => Method switch { LedgerMethod.Cash=>"Tiền mặt", LedgerMethod.BankTransfer=>"Chuyển khoản", _=>"VNPAY (mô phỏng)" };
}
public sealed record BookingRefundEvent(int Source, bool Success, int Actor, DateTime AtUtc, string Note);
