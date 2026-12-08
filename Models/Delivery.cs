namespace KD_Restaurant.Models;

public enum OrderType : byte { DineIn=1, Delivery=2 }
public enum DeliveryMode : byte { Immediate=1, Scheduled=2 }
public enum DeliveryPaymentChoice : byte { Cod=1, Vnpay=2 }
public enum DeliveryState : byte { AwaitingAcceptance=1,Accepted=2,Preparing=3,OutForDelivery=4,Delivered=5,Cancelled=6,Failed=7 }

public sealed class tblBranchDeliverySetting
{
    public int IdBranch { get; set; }
    public bool IsEnabled { get; set; }
    public int FlatFee { get; set; }
    public int? FreeShippingThreshold { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; }=[];
    public tblBranch Branch { get; set; }=null!;
}
public sealed class tblOrderDelivery
{
    public int IdOrder { get; set; }
    public int IdBranch { get; set; }
    public string RecipientName { get; set; }="";
    public string Phone { get; set; }="";
    public string Address { get; set; }="";
    public string? Note { get; set; }
    public DeliveryMode Mode { get; set; }=DeliveryMode.Immediate;
    public DateTime? ScheduledForUtc { get; set; }
    public DeliveryPaymentChoice PaymentChoice { get; set; }
    public DeliveryState State { get; set; }=DeliveryState.AwaitingAcceptance;
    public int FlatFeeSnapshot { get; set; }
    public int? FreeShippingThresholdSnapshot { get; set; }
    public int FeeBasisSnapshot { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; }=[];
    public tblOrder Order { get; set; }=null!;
    public tblBranch Branch { get; set; }=null!;
}
public sealed class tblOrderDeliveryEvent
{
    public long Id { get; set; }
    public int IdOrder { get; set; }
    public Guid RequestKey { get; set; }
    public DeliveryState? FromState { get; set; }
    public DeliveryState ToState { get; set; }
    public int? ActorUserId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? Reason { get; set; }
    public tblOrderDelivery Delivery { get; set; }=null!;
}
