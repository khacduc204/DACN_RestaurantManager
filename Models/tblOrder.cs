using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KD_Restaurant.Models
{
    public class tblOrder
    {
        public int IdOrder { get; set; }
        public OrderType OrderType { get; set; }=OrderType.DineIn;
        public int DeliveryFeeAmount { get; set; }
        public virtual tblOrderDelivery? Delivery { get; set; }
        public int? IdCustomer { get; set; }
        public int? IdBooking { get; set; }
        public int? IdTable { get; set; }
        public int? IdUser { get; set; }
        public DateTime OrderDate { get; set; }
        public DateTime? TimeIn { get; set; }
        public DateTime? TimeOut { get; set; }
        public int? TotalCost { get; set; }
        public int? OriginalAmount { get; set; }
        public int? TotalAmount { get; set; }
        public int? RedeemAmount { get; set; }
        public int? PointsRedeemed { get; set; }
        public int? PointsEarned { get; set; }
        public string? PaymentMethod { get; set; }
        public DateTime? PaymentTime { get; set; }
        public int? Status { get; set; }
        [MaxLength(255)]
        public string? Notes { get; set; }
        public bool? IsPristineDraft { get; set; }
        public DateTime? VoidedAtUtc { get; set; }
        public int? VoidedByUserId { get; set; }
        [MaxLength(500)]
        public string? VoidReason { get; set; }

        [NotMapped]
        public bool HasVoidMarker => VoidedAtUtc.HasValue || VoidedByUserId.HasValue || VoidReason != null;

        [NotMapped]
        public int PayableAmount => KD_Restaurant.Utilities.OrderMoney.Payable(
            TotalAmount ?? 0, RedeemAmount ?? 0, PromotionDiscountAmount, DeliveryFeeAmount);

        [NotMapped]
        public int PromotionDiscountAmount => Promotion?.DiscountAmount ?? 0;

        [NotMapped]
        public int AmountAfterPromotion => KD_Restaurant.Utilities.OrderMoney.Payable(
            TotalAmount ?? 0, 0, PromotionDiscountAmount);

        public virtual tblOrderPromotion? Promotion { get; set; }

        [ForeignKey("IdBooking")]
        public virtual tblBooking Booking { get; set; } = null!;

        [ForeignKey("IdCustomer")]
        public virtual tblCustomer Customer { get; set; } = null!;

        [ForeignKey("IdUser")]
        public virtual tblUser? User { get; set; }

        [InverseProperty("Order")]
        public virtual ICollection<tblOrder_detail> tblOrder_detail { get; set; } = new HashSet<tblOrder_detail>();

        [InverseProperty(nameof(tblOrder_cancelled.Order))]
        public virtual ICollection<tblOrder_cancelled> Cancellations { get; set; } = new HashSet<tblOrder_cancelled>();
    }
}
