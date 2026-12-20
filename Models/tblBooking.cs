using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace KD_Restaurant.Models
{
    public class tblBooking
    {
        public int IdBooking { get; set; }
        public bool CheckoutCompleted { get; set; } = true;
        public Guid? CheckoutRequestKey { get; set; }
        public int? IdCustomer { get; set; }
        public int? IdBranch { get; set; }

        public string? Email { get; set; }

        public int? IdTable { get; set; }
        public DateTime BookingDate { get; set; }
        public string? TimeSlot { get; set; }
        public int? NumberGuests { get; set; }
        public int? PrePayment { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(255)]
        public string? Note { get; set; }
        public bool isActive { get; set; }

        public int? IdStatus { get; set; }
        public DateTime? ServiceStartedAtUtc { get; set; }
        public DateTime? ServiceEndedAtUtc { get; set; }
        public int? FinishedByUserId { get; set; }

        [ForeignKey("IdCustomer")]
        public virtual tblCustomer Customer { get; set; } = null!;

        [ForeignKey("IdBranch")]
        public virtual tblBranch Branch { get; set; } = null!;

        [ForeignKey("IdTable")]
        public virtual tblTable? Table { get; set; }

        [ForeignKey("IdStatus")]
        public virtual tblBooking_status? Status { get; set; }

        public BookingCancellation? Cancellation { get; set; }

        public virtual ICollection<tblOrder> tblOrder { get; set; } = new HashSet<tblOrder>();
    }
}
