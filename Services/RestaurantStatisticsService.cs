using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Read projections only: no entities are tracked and no payment/state writes are performed.
public sealed class RestaurantStatisticsService(KDContext db,IStatisticsPaymentSchema? paymentSchema=null)
{
    private bool HasLedger=>paymentSchema?.HasLedger(db)??PaymentLedgerStore.Available(db);
    public sealed class PaidRow
    {
        public int Id { get; set; }
        public int? BookingId { get; set; }
        public int BranchId { get; set; }
        public int? CustomerId { get; set; }
        public DateTime Date { get; set; }
        public string Method { get; set; } = "";
        public decimal Revenue { get; set; }
        public decimal Goods { get; set; }
        public decimal DeliveryFee { get; set; }
        public decimal Original { get; set; }
        public decimal Promotion { get; set; }
        public decimal Redeemed { get; set; }
        public decimal Payable { get; set; }
        public int PointsUsed { get; set; }
        public int PointsEarned { get; set; }
        public bool MissingSnapshot { get; set; }
        public int DetailLines { get; set; }
        public int CostedLines { get; set; }
        public decimal KnownCost { get; set; }
    }

    public IQueryable<tblOrder> Orders(IQueryable<tblBranch> branches) => db.tblOrder.AsNoTracking()
        .Where(o => o.Booking != null && o.Booking.CheckoutCompleted && branches.Any(b => b.IdBranch == o.Booking.IdBranch));

    // FinishBooking timestamps the whole visit in UTC. All paid orders share that completion.
    private IQueryable<tblOrder> FinishedOrders(IQueryable<tblBranch> branches) =>
        Orders(branches).Where(o => o.OrderType == OrderType.DineIn && o.Booking!.IdStatus == 4 &&
            !o.Booking.isActive && o.Booking.ServiceEndedAtUtc != null);

    // The deployed unique (PartnerCode,TransId) index is backed by a defensive distinct-receipt
    // predicate. A callback never creates a second revenue row; ambiguous multiple receipts are excluded.
    public IQueryable<PaidRow> Paid(IQueryable<tblBranch> branches)
    {
        var hasLedger=HasLedger;
        var receipts = db.tblMomoPayment.AsNoTracking().Where(p =>
            p.State == MomoPaymentState.Succeeded && p.TransId > 0 && p.CompletedAt != null &&
            (p.ResultCode == 0 || p.ResultCode == 9000) && p.Amount > 0 && p.PartnerCode != "" &&
            p.RequestId != "" && p.MomoOrderId != "" && p.PaymentMethod != "" &&
            !db.tblMomoPayment.Any(x => x.PartnerCode == p.PartnerCode && x.TransId == p.TransId &&
                x.State == MomoPaymentState.Succeeded && x.Id < p.Id));
        var orders = FinishedOrders(branches).Where(o => o.PaymentTime != null && o.IsPristineDraft != true && o.VoidedAtUtc == null &&
            o.VoidedByUserId == null && o.VoidReason == null && (o.Status == null || o.Status == 1));
        if(hasLedger)orders=orders.Where(o=>!db.OrderPayments.Any(p=>p.IdOrder==o.IdOrder));
        var projection = orders.Select(o => new
        {
            Order = o,
            ReceiptCount = receipts.Count(p => p.IdOrder == o.IdOrder),
            Receipt = receipts.Where(p => p.IdOrder == o.IdOrder).Select(p => (decimal?)p.Amount).Sum(),
            Matched = receipts.Any(p => p.IdOrder == o.IdOrder && p.PaymentMethod == o.PaymentMethod &&
                p.OrderTotal == o.TotalAmount && p.RedeemAmount == (o.RedeemAmount ?? 0) &&
                p.RedeemPoints == (o.PointsRedeemed ?? 0) &&
                p.Amount == (long)(o.TotalAmount ?? 0) - (o.RedeemAmount ?? 0) - (o.Promotion == null ? 0 : o.Promotion.DiscountAmount) &&
                (o.Promotion == null || o.Promotion.ConfirmedAtUtc != null)),
            HasLiveRequest = db.tblMomoPayment.Any(p => p.IdOrder == o.IdOrder && (p.State != MomoPaymentState.Failed || p.TransId != null))
        });
        var legacy=projection.Where(x => (x.ReceiptCount == 1 && x.Matched) ||
                (!x.HasLiveRequest && x.Order.PaymentMethod == "Tiền mặt" && x.Order.TotalCost >= 0) ||
                (!x.HasLiveRequest && x.Order.PaymentMethod == "Điểm thành viên" && x.Order.PointsRedeemed > 0 &&
                    x.Order.TotalAmount != null && (long)x.Order.TotalAmount - (x.Order.RedeemAmount ?? 0) -
                    (x.Order.Promotion == null ? 0 : x.Order.Promotion.DiscountAmount) <= 0))
            .Select(x => new PaidRow
            {
                Id = x.Order.IdOrder, BookingId = x.Order.IdBooking, BranchId = x.Order.Booking.IdBranch!.Value,
                CustomerId = x.Order.IdCustomer, Date = x.Order.Booking!.ServiceEndedAtUtc!.Value.AddHours(7),
                Method = x.ReceiptCount == 1 ? "MoMo" : x.Order.PaymentMethod!,
                Revenue = x.ReceiptCount == 1 ? (x.Receipt ?? 0) : x.Order.PaymentMethod == "Điểm thành viên" ? 0 : (decimal)(x.Order.TotalCost ?? 0),
                Goods = (decimal)(x.Order.TotalAmount ?? 0), DeliveryFee=0, Original = (decimal)(x.Order.OriginalAmount ?? 0),
                Promotion = x.Order.Promotion == null ? 0 : (decimal)x.Order.Promotion.DiscountAmount,
                Redeemed = (decimal)(x.Order.RedeemAmount ?? 0), PointsUsed = x.Order.PointsRedeemed ?? 0,
                PointsEarned = x.Order.PointsEarned ?? 0,
                Payable = (long)(x.Order.TotalAmount ?? 0) - (x.Order.RedeemAmount ?? 0) -
                    (x.Order.Promotion == null ? 0 : x.Order.Promotion.DiscountAmount) > 0
                    ? (decimal)(x.Order.TotalAmount ?? 0) - (x.Order.RedeemAmount ?? 0) -
                        (x.Order.Promotion == null ? 0 : x.Order.Promotion.DiscountAmount) : 0,
                DetailLines = db.tblOrder_detail.Count(d => d.IdOrder == x.Order.IdOrder),
                CostedLines = db.tblOrder_detail.Count(d => d.IdOrder == x.Order.IdOrder && d.Quantity > 0 && d.UnitCostSnapshot >= 0 && d.CostSnapshotAtUtc != null),
                KnownCost = db.tblOrder_detail.Where(d => d.IdOrder == x.Order.IdOrder && d.Quantity > 0 && d.UnitCostSnapshot >= 0 && d.CostSnapshotAtUtc != null)
                    .Sum(d => (decimal?)d.Quantity * d.UnitCostSnapshot) ?? 0,
                MissingSnapshot = x.Order.TotalAmount == null || x.Order.OriginalAmount == null ||
                    !db.tblOrder_detail.Any(d => d.IdOrder == x.Order.IdOrder) ||
                    db.tblOrder_detail.Any(d => d.IdOrder == x.Order.IdOrder && (d.OriginalPrice == null || d.PriceSale == null || d.Quantity == null))
            });
        return hasLedger?legacy.Concat(LedgerPaid(branches)).Concat(DeliveryPaid(branches)):legacy;
    }
    private IQueryable<PaidRow> LedgerPaid(IQueryable<tblBranch> branches)
    {
        var hasRefunds=paymentSchema?.HasVnpayRefunds(db)??VnpayRefundStore.AvailableAsync(db).GetAwaiter().GetResult();
        if(paymentSchema==null&&hasRefunds&&db.VnpayRefunds.Any(r=>r.State==VnpayRefundState.Succeeded&&!db.VnpayRefundAudits.Any(a=>a.RefundId==r.Id&&a.Outcome=="SUCCEEDED"&&a.AmountDelta==-r.Amount)))
            throw new InvalidOperationException("Refund thành công thiếu bút toán đối ứng; dừng báo cáo tài chính.");
        var hasVnpay=paymentSchema?.HasVnpay(db)??VnpayStore.AvailableAsync(db).GetAwaiter().GetResult();
        var orders=FinishedOrders(branches).Where(o=>o.PaymentTime!=null&&o.VoidedAtUtc==null&&o.VoidedByUserId==null&&o.VoidReason==null&&
            o.IsPristineDraft!=true&&(o.Status==null||o.Status==1)&&o.TotalAmount!=null&&
            !db.tblMomoPayment.Any(p=>p.IdOrder==o.IdOrder)&&db.OrderPayments.Any(p=>p.IdOrder==o.IdOrder)&&
            db.OrderPayments.Where(p=>p.IdOrder==o.IdOrder&&p.Status==LedgerStatus.Confirmed).Sum(p=>(long)p.Amount)==
                (long)o.TotalAmount-(o.Promotion==null?0:o.Promotion.DiscountAmount)-(o.RedeemAmount??0)&&
            !db.OrderPayments.Any(p=>p.IdOrder==o.IdOrder&&(p.Status==LedgerStatus.Pending||p.Status==LedgerStatus.NeedsReview||p.Status==LedgerStatus.ReceivedUnallocated||
                p.IsDisputed||p.RefundedAtUtc!=null||p.Currency!="VND"||p.Amount<=0||p.ActorId<=0||
                !((p.PaymentProvider==LedgerProvider.None&&(p.PaymentMethod==LedgerMethod.Cash||p.PaymentMethod==LedgerMethod.BankTransfer))||
                  (hasVnpay&&p.PaymentProvider==LedgerProvider.Vnpay&&p.PaymentMethod==LedgerMethod.Vnpay))||
                (p.PaymentMethod==LedgerMethod.BankTransfer&&(p.Evidence==null||p.Evidence==""))||
                p.GoodsSnapshot!=o.TotalAmount||p.PromotionSnapshot!=(o.Promotion==null?0:o.Promotion.DiscountAmount)||p.RedeemSnapshot!=(o.RedeemAmount??0)||
                p.PointsSnapshot!=(o.PointsRedeemed??0)||p.PayableSnapshot!=(long)o.TotalAmount-(o.Promotion==null?0:o.Promotion.DiscountAmount)-(o.RedeemAmount??0)||
                (p.Status==LedgerStatus.Confirmed&&(p.ConfirmedAtUtc==null||p.ConfirmedAtUtc<p.CreatedAtUtc))))&&
            !db.tblPointHistory.Any(h=>h.ReferenceId==o.IdOrder&&(h.MembershipCard==null||h.MembershipCard.IdCustomer!=o.IdCustomer||(h.ChangeType!="Earn"&&h.ChangeType!="Use")))&&
            db.tblPointHistory.Where(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Earn").Sum(h=>(int?)h.Points).GetValueOrDefault()==(o.PointsEarned??0)&&
            db.tblPointHistory.Count(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Earn")==((o.PointsEarned??0)>0?1:0)&&
            db.tblPointHistory.Where(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Use").Sum(h=>(int?)h.Points).GetValueOrDefault()==(o.PointsRedeemed??0)&&
            db.tblPointHistory.Count(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Use")==((o.PointsRedeemed??0)>0?1:0));
        if(paymentSchema?.HasDemoTenders(db)??TenderStore.AvailableAsync(db).GetAwaiter().GetResult())orders=orders.Where(o=>!db.PaymentTenders.Any(p=>p.IdOrder==o.IdOrder));
        if(hasVnpay)orders=orders.Where(o=>!db.OrderPayments.Any(p=>p.IdOrder==o.IdOrder&&p.PaymentProvider==LedgerProvider.Vnpay&&
            !db.VnpayPayments.Any(v=>v.OrderPaymentId==p.Id&&v.IdOrder==o.IdOrder&&v.Amount==p.Amount&&v.Currency==p.Currency&&
                v.CustomerUserId==p.ActorId&&v.CreatedAtUtc==p.CreatedAtUtc&&v.Environment=="Sandbox"&&
                ((p.Status==LedgerStatus.Confirmed&&v.State==VnpayState.Succeeded&&v.ReviewReason==null&&v.TransactionNo!=null&&v.ResponseCode=="00"&&v.TransactionStatus=="00"&&v.IpnReceivedAtUtc!=null&&v.ConfirmedAtUtc==p.ConfirmedAtUtc)||
                 (p.Status==LedgerStatus.Failed&&(v.State==VnpayState.Failed||v.State==VnpayState.Expired)&&v.IpnReceivedAtUtc!=null)))));
        return orders.Select(o=>new PaidRow{Id=o.IdOrder,BookingId=o.IdBooking,BranchId=o.Booking.IdBranch!.Value,CustomerId=o.IdCustomer,
            Date=o.Booking!.ServiceEndedAtUtc!.Value.AddHours(7),Method=o.PaymentMethod??"Ledger",Revenue=db.OrderPayments.Where(p=>p.IdOrder==o.IdOrder&&p.Status==LedgerStatus.Confirmed).Sum(p=>(decimal)p.Amount)+
                (hasRefunds?(from a in db.VnpayRefundAudits join r in db.VnpayRefunds on a.RefundId equals r.Id where r.IdOrder==o.IdOrder&&r.State==VnpayRefundState.Succeeded&&a.Outcome=="SUCCEEDED" select (decimal?)a.AmountDelta).Sum()??0:0),
            Goods=o.TotalAmount??0,DeliveryFee=0,Original=o.OriginalAmount??0,Promotion=o.Promotion==null?0:o.Promotion.DiscountAmount,Redeemed=o.RedeemAmount??0,
            PointsUsed=o.PointsRedeemed??0,PointsEarned=o.PointsEarned??0,Payable=(long)(o.TotalAmount??0)-(o.Promotion==null?0:o.Promotion.DiscountAmount)-(o.RedeemAmount??0),
            DetailLines=db.tblOrder_detail.Count(d=>d.IdOrder==o.IdOrder),CostedLines=db.tblOrder_detail.Count(d=>d.IdOrder==o.IdOrder&&d.Quantity>0&&d.UnitCostSnapshot>=0&&d.CostSnapshotAtUtc!=null),
            KnownCost=db.tblOrder_detail.Where(d=>d.IdOrder==o.IdOrder&&d.Quantity>0&&d.UnitCostSnapshot>=0&&d.CostSnapshotAtUtc!=null).Sum(d=>(decimal?)d.Quantity*d.UnitCostSnapshot)??0,
            MissingSnapshot=o.OriginalAmount==null||!db.tblOrder_detail.Any(d=>d.IdOrder==o.IdOrder)||db.tblOrder_detail.Any(d=>d.IdOrder==o.IdOrder&&(d.OriginalPrice==null||d.PriceSale==null||d.Quantity==null))});
    }
    private IQueryable<PaidRow> DeliveryPaid(IQueryable<tblBranch> branches)
    {
        var orders=db.tblOrder.AsNoTracking().Where(o=>o.OrderType==OrderType.Delivery&&o.IdBooking==null&&o.IdTable==null&&o.Delivery!=null&&
            o.Delivery.State==DeliveryState.Delivered&&o.TimeOut!=null&&branches.Any(b=>b.IdBranch==o.Delivery.IdBranch)&&(o.Delivery.PaymentChoice==DeliveryPaymentChoice.Cod||o.Delivery.PaymentChoice==DeliveryPaymentChoice.Vnpay)&&
            o.PaymentTime!=null&&(o.Delivery.PaymentChoice==DeliveryPaymentChoice.Cod&&o.PaymentMethod=="Ledger / COD"||o.Delivery.PaymentChoice==DeliveryPaymentChoice.Vnpay&&o.PaymentMethod=="Ledger / VNPAY")&&o.Status==1&&o.VoidedAtUtc==null&&o.VoidedByUserId==null&&o.VoidReason==null&&
            o.TotalAmount!=null&&o.OriginalAmount!=null&&o.Delivery.FeeBasisSnapshot==o.TotalAmount-(o.Promotion==null?0:o.Promotion.DiscountAmount)&&
            o.DeliveryFeeAmount==(o.Delivery.FreeShippingThresholdSnapshot!=null&&o.Delivery.FeeBasisSnapshot>=o.Delivery.FreeShippingThresholdSnapshot?0:o.Delivery.FlatFeeSnapshot)&&
            !db.tblMomoPayment.Any(p=>p.IdOrder==o.IdOrder)&&
            db.tblOrder_detail.Any(d=>d.IdOrder==o.IdOrder)&&db.tblOrder_detail.Where(d=>d.IdOrder==o.IdOrder).Sum(d=>(long)d.Amount)==o.TotalAmount&&
            !db.tblOrder_detail.Any(d=>d.IdOrder==o.IdOrder&&(d.Quantity==null||d.Quantity<=0||d.PriceSale==null||(long)d.Quantity*d.PriceSale!=d.Amount))&&
            (o.Promotion==null||o.Promotion.OrderTypeScopeSnapshot!=1&&db.tblPromotionUsage.Any(u=>u.IdOrder==o.IdOrder&&u.IdPromotion==o.Promotion.IdPromotion&&u.IdCustomer==o.IdCustomer&&u.State==PromotionUsageState.Redeemed))&&
            db.OrderPayments.Where(p=>p.IdOrder==o.IdOrder&&p.Status==LedgerStatus.Confirmed).Sum(p=>(long?)p.Amount).GetValueOrDefault()==
                (long)o.TotalAmount-(o.Promotion==null?0:o.Promotion.DiscountAmount)-(o.RedeemAmount??0)+o.DeliveryFeeAmount&&
            !db.OrderPayments.Any(p=>p.IdOrder==o.IdOrder&&(p.Status!=LedgerStatus.Failed&&(p.Status!=LedgerStatus.Confirmed||
                !(o.Delivery.PaymentChoice==DeliveryPaymentChoice.Cod&&p.PaymentMethod==LedgerMethod.Cash&&p.PaymentProvider==LedgerProvider.None||
                  o.Delivery.PaymentChoice==DeliveryPaymentChoice.Vnpay&&p.PaymentMethod==LedgerMethod.Vnpay&&p.PaymentProvider==LedgerProvider.Vnpay&&
                    db.VnpayPayments.Any(v=>v.OrderPaymentId==p.Id&&v.IdOrder==o.IdOrder&&v.Amount==p.Amount&&v.Currency==p.Currency&&v.CustomerUserId==p.ActorId&&v.State==VnpayState.Succeeded&&v.ReviewReason==null&&v.ResponseCode=="00"&&v.TransactionStatus=="00"&&v.TransactionNo!=null&&v.IpnReceivedAtUtc!=null&&v.ConfirmedAtUtc==p.ConfirmedAtUtc))||
                p.IsDisputed||p.RefundedAtUtc!=null||p.Currency!="VND"||p.ActorId<=0||p.ConfirmedAtUtc==null||p.ConfirmedAtUtc<p.CreatedAtUtc||
                p.GoodsSnapshot!=o.TotalAmount||p.DeliveryFeeSnapshot!=o.DeliveryFeeAmount||p.PromotionSnapshot!=(o.Promotion==null?0:o.Promotion.DiscountAmount)||
                p.RedeemSnapshot!=(o.RedeemAmount??0)||p.PointsSnapshot!=(o.PointsRedeemed??0)||p.PayableSnapshot!=(long)o.TotalAmount-(o.Promotion==null?0:o.Promotion.DiscountAmount)-(o.RedeemAmount??0)+o.DeliveryFeeAmount)))&&
            !db.tblPointHistory.Any(h=>h.ReferenceId==o.IdOrder&&(h.MembershipCard==null||h.MembershipCard.IdCustomer!=o.IdCustomer||(h.ChangeType!="Earn"&&h.ChangeType!="Use")))&&
            db.tblPointHistory.Where(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Earn").Sum(h=>(int?)h.Points).GetValueOrDefault()==(o.PointsEarned??0)&&
            db.tblPointHistory.Where(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Use").Sum(h=>(int?)h.Points).GetValueOrDefault()==(o.PointsRedeemed??0));
        var net=from o in orders
            let refunded=(from r in db.VnpayRefunds join a in db.VnpayRefundAudits on r.Id equals a.RefundId where r.IdOrder==o.IdOrder&&r.State==VnpayRefundState.Succeeded&&a.Outcome=="SUCCEEDED" select (long?)-a.AmountDelta).Sum()??0
            select new{Order=o,Refunded=refunded};
        return net.Select(x=>new PaidRow{Id=x.Order.IdOrder,BookingId=x.Order.IdBooking,BranchId=x.Order.Delivery!.IdBranch,CustomerId=x.Order.IdCustomer,Date=x.Order.TimeOut!.Value,Method=x.Order.PaymentMethod!,
            Revenue=(db.OrderPayments.Where(p=>p.IdOrder==x.Order.IdOrder&&p.Status==LedgerStatus.Confirmed).Sum(p=>(decimal?)p.Amount)??0)-x.Refunded,
            Goods=x.Order.TotalAmount??0,DeliveryFee=x.Order.DeliveryFeeAmount-(x.Refunded>(long)(x.Order.TotalAmount??0)-(x.Order.Promotion==null?0:x.Order.Promotion.DiscountAmount)-(x.Order.RedeemAmount??0)?x.Refunded-((long)(x.Order.TotalAmount??0)-(x.Order.Promotion==null?0:x.Order.Promotion.DiscountAmount)-(x.Order.RedeemAmount??0)):0),Original=x.Order.OriginalAmount??0,Promotion=x.Order.Promotion==null?0:x.Order.Promotion.DiscountAmount,Redeemed=x.Order.RedeemAmount??0,
            PointsUsed=x.Order.PointsRedeemed??0,PointsEarned=x.Order.PointsEarned??0,Payable=(long)(x.Order.TotalAmount??0)-(x.Order.Promotion==null?0:x.Order.Promotion.DiscountAmount)-(x.Order.RedeemAmount??0)+x.Order.DeliveryFeeAmount,
            DetailLines=db.tblOrder_detail.Count(d=>d.IdOrder==x.Order.IdOrder),CostedLines=db.tblOrder_detail.Count(d=>d.IdOrder==x.Order.IdOrder&&d.Quantity>0&&d.UnitCostSnapshot>=0&&d.CostSnapshotAtUtc!=null),
            KnownCost=db.tblOrder_detail.Where(d=>d.IdOrder==x.Order.IdOrder&&d.Quantity>0&&d.UnitCostSnapshot>=0&&d.CostSnapshotAtUtc!=null).Sum(d=>(decimal?)d.Quantity*d.UnitCostSnapshot)??0,
            MissingSnapshot=false});
    }
    public static IQueryable<PaidRow> InPeriod(IQueryable<PaidRow> query, StatisticsPeriod period) =>
        query.Where(x => x.Date >= period.Start && x.Date < period.EndExclusive);

    private IQueryable<tblBooking> Bookings(IQueryable<tblBranch> branches, StatisticsPeriod period) =>
        db.tblBooking.AsNoTracking().Where(b => b.CheckoutCompleted && branches.Any(br => br.IdBranch == b.IdBranch) &&
            b.BookingDate >= period.Start && b.BookingDate < period.EndExclusive);

    public async Task<StatisticsTotals> TotalsAsync(IQueryable<tblBranch> branches, StatisticsPeriod period, CancellationToken ct)
    {
        var all = Paid(branches);
        var paid = InPeriod(all, period);
        var result = await paid.GroupBy(x => 1).Select(g => new StatisticsTotals
        {
            DetailLines = g.Sum(x => x.DetailLines), CostedLines = g.Sum(x => x.CostedLines), KnownCost = g.Sum(x => x.KnownCost),
            CompleteCostOrders = g.Count(x => x.DetailLines > 0 && x.DetailLines == x.CostedLines),
            CostCoveredRevenue = g.Sum(x => x.DetailLines > 0 && x.DetailLines == x.CostedLines ? x.Revenue : 0),
            CompleteCost = g.Sum(x => x.DetailLines > 0 && x.DetailLines == x.CostedLines ? x.KnownCost : 0),
            PaidOrders = g.Count(), Revenue = g.Sum(x => x.Revenue), Goods = g.Sum(x => x.Goods), DeliveryFee=g.Sum(x=>x.DeliveryFee),
            Original = g.Sum(x => x.Original), Promotion = g.Sum(x => x.Promotion), Redeemed = g.Sum(x => x.Redeemed),
            Payable = g.Sum(x => x.Payable), PointsUsed = g.Sum(x => (long)x.PointsUsed), PointsEarned = g.Sum(x => (long)x.PointsEarned),
            PromotionOrders = g.Count(x => x.Promotion > 0), MissingSnapshots = g.Count(x => x.MissingSnapshot),
            MismatchedCash = g.Count(x => x.Method == "Tiền mặt" && !x.MissingSnapshot && x.Revenue != x.Payable)
        }).SingleOrDefaultAsync(ct) ?? new();
        var customerIds = CustomerDirectory.Query(db).Select(c=>c.IdCustomer);
        var customerOrders = paid.Where(x=>x.CustomerId.HasValue && customerIds.Contains(x.CustomerId.Value));
        result.Customers = await customerOrders.Select(x => x.CustomerId).Distinct().CountAsync(ct);
        result.BenefitCustomers = await customerOrders.Where(x => x.Promotion > 0 || x.PointsUsed > 0)
            .Select(x => x.CustomerId).Distinct().CountAsync(ct);
        result.ReturningCustomers = await customerOrders.Where(x =>
            all.Any(p => p.CustomerId == x.CustomerId && p.Date < period.Start)).Select(x => x.CustomerId).Distinct().CountAsync(ct);
        result.Bookings = await Bookings(branches, period).CountAsync(ct);
        return result;
    }

    public IQueryable<StatisticsRow> Items(IQueryable<PaidRow> paid) =>
        from detail in db.tblOrder_detail.AsNoTracking()
        join order in paid on detail.IdOrder equals order.Id
        let allocatable = order.Goods > 0 && db.tblOrder_detail.Where(d => d.IdOrder == order.Id).Sum(d => (decimal?)d.Amount) == order.Goods
        group new { detail, order, allocatable } by new { detail.IdMenuItem, detail.IdCombo, Name = detail.IdCombo.HasValue ? detail.ComboNameSnapshot : detail.MenuItem.Title } into g
        select new StatisticsRow
        {
            Id = g.Key.IdMenuItem ?? -(g.Key.IdCombo ?? 0), Label = g.Key.Name ??
                (g.Key.IdCombo.HasValue ? "Combo #" + g.Key.IdCombo.Value : "Món không còn danh mục"),
            Quantity = g.Sum(d => (long)(d.detail.Quantity ?? 0)), Goods = g.Sum(d => (decimal)d.detail.Amount),
            Amount = g.Sum(d => d.allocatable ? (d.order.Revenue-d.order.DeliveryFee) * d.detail.Amount / d.order.Goods : 0),
            RevenueAllocated = g.All(d => d.allocatable), IncompleteCostOrders = 0, Count = g.Count(), DetailLines = g.Count(),
            CostedLines = g.Count(d => d.detail.Quantity > 0 && d.detail.UnitCostSnapshot >= 0 && d.detail.CostSnapshotAtUtc != null),
            KnownCost = g.Sum(d => d.detail.Quantity > 0 && d.detail.UnitCostSnapshot >= 0 && d.detail.CostSnapshotAtUtc != null ?
                (decimal)d.detail.Quantity * d.detail.UnitCostSnapshot!.Value : 0)
        };

    public IQueryable<StatisticsRow> OrderRows(IQueryable<PaidRow> paid) => paid.Select(x => new StatisticsRow
    {
        Id = x.Id, BookingId = x.BookingId, BranchId = x.BranchId, Date = x.Date, Label = x.Method,
        Amount = x.Revenue, Goods = x.Goods, Promotion = x.Promotion, Redeemed = x.Redeemed, Count = 1,
        DetailLines = x.DetailLines, CostedLines = x.CostedLines, KnownCost = x.KnownCost, RevenueAllocated = true, IncompleteCostOrders = x.DetailLines == 0 || x.DetailLines != x.CostedLines ? 1 : 0
    });
    public IQueryable<StatisticsRow> Daily(IQueryable<PaidRow> paid) => paid.GroupBy(x => x.Date.Date)
        .Select(g => new StatisticsRow { Date = g.Key, Amount = g.Sum(x => x.Revenue), Count = g.Count(),
            Goods = g.Sum(x => x.Goods), Promotion = g.Sum(x => x.Promotion), Redeemed = g.Sum(x => x.Redeemed),
            DetailLines = g.Sum(x => x.DetailLines), CostedLines = g.Sum(x => x.CostedLines), KnownCost = g.Sum(x => x.KnownCost), RevenueAllocated = true, IncompleteCostOrders = g.Count(x => x.DetailLines == 0 || x.DetailLines != x.CostedLines) });
    private static IQueryable<StatisticsRow> LegacyMethods(IQueryable<PaidRow> paid) => paid.GroupBy(x => x.Method)
        .Select(g => new StatisticsRow { Label = g.Key, Amount = g.Sum(x => x.Revenue), Count = g.Count(),
            Goods = g.Sum(x => x.Goods), Promotion = g.Sum(x => x.Promotion), Redeemed = g.Sum(x => x.Redeemed),
            DetailLines = g.Sum(x => x.DetailLines), CostedLines = g.Sum(x => x.CostedLines), KnownCost = g.Sum(x => x.KnownCost), RevenueAllocated = true, IncompleteCostOrders = g.Count(x => x.DetailLines == 0 || x.DetailLines != x.CostedLines) });
    public IQueryable<StatisticsRow> Methods(IQueryable<PaidRow> paid)
    {
        if(!HasLedger)return LegacyMethods(paid);
        var legacy=LegacyMethods(paid.Where(o=>!db.OrderPayments.Any(p=>p.IdOrder==o.Id)));
        var allocations=from p in db.OrderPayments.AsNoTracking()
            join o in paid on p.IdOrder equals o.Id
            where p.Status==LedgerStatus.Confirmed
            let method=db.OrderPaymentAdjustments.Where(a=>a.IdOrderPayment==p.Id).OrderByDescending(a=>a.Revision).Select(a=>(LedgerMethod?)a.AfterMethod).FirstOrDefault()??p.PaymentMethod
            select new{p.IdOrder,Method=method,Amount=(decimal)p.Amount};
        if (paymentSchema?.HasVnpayRefunds(db) ?? VnpayRefundStore.AvailableAsync(db).GetAwaiter().GetResult())
            allocations = allocations.Concat(from r in db.VnpayRefunds
                join a in db.VnpayRefundAudits on r.Id equals a.RefundId
                join o in paid on r.IdOrder equals o.Id
                where r.State == VnpayRefundState.Succeeded && a.Outcome == "SUCCEEDED" && a.AmountDelta == -r.Amount
                select new { r.IdOrder, Method = LedgerMethod.Vnpay, Amount = (decimal)a.AmountDelta });
        var grouped=allocations.GroupBy(x=>x.Method).Select(g=>new StatisticsRow{Label=g.Key==LedgerMethod.Cash?"Tiền mặt":g.Key==LedgerMethod.Vnpay?"VNPAY":"Chuyển khoản ngân hàng",
            Amount=g.Sum(x=>(decimal)x.Amount),Count=g.Select(x=>x.IdOrder).Distinct().Count(),RevenueAllocated=true,
            Goods=0,Promotion=0,Redeemed=0,DetailLines=0,CostedLines=0,KnownCost=0,IncompleteCostOrders=0});
        // Method rows count distinct orders per method; overall Order/COGS totals use Paid(), not this allocation table.
        return legacy.Concat(grouped).GroupBy(x=>x.Label).Select(g=>new StatisticsRow{Label=g.Key,Amount=g.Sum(x=>x.Amount),Count=g.Sum(x=>x.Count),
            Goods=g.Sum(x=>x.Goods),Promotion=g.Sum(x=>x.Promotion),Redeemed=g.Sum(x=>x.Redeemed),DetailLines=g.Sum(x=>x.DetailLines),
            CostedLines=g.Sum(x=>x.CostedLines),KnownCost=g.Sum(x=>x.KnownCost),RevenueAllocated=true,IncompleteCostOrders=g.Sum(x=>x.IncompleteCostOrders)});
    }

    public IQueryable<StatisticsRow> DetailQuery(IQueryable<tblBranch> branches, StatisticsPeriod period, StatisticsFilter filter)
    {
        var paid = InPeriod(Paid(branches), period);
        var q = filter.Table switch
        {
            "items" => Items(paid), "daily" => Daily(paid), "payments" => Methods(paid),
            "branches" => BranchRows(branches, period), _ => OrderRows(paid)
        };
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var text = filter.Search.Trim();
            if (filter.Table == "daily")
            {
                if (DateTime.TryParse(text, System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), out var date)) q = q.Where(x => x.Date == date.Date);
                else q = q.Where(x => false);
            }
            else if (filter.Table != "payments" && int.TryParse(text, out var id)) q = q.Where(x => x.Id == id || x.Label.Contains(text));
            else q = q.Where(x => x.Label.Contains(text));
        }
        var sorted = filter.Sort switch
        {
            "profit_desc" => q.OrderByDescending(x => x.IncompleteCostOrders == 0 && x.RevenueAllocated && x.DetailLines > 0 && x.DetailLines == x.CostedLines)
                .ThenByDescending(x => x.IncompleteCostOrders == 0 && x.RevenueAllocated && x.DetailLines > 0 && x.DetailLines == x.CostedLines ? (decimal?)(x.Amount - x.KnownCost) : null),
            "margin_desc" => q.OrderByDescending(x => x.IncompleteCostOrders == 0 && x.RevenueAllocated && x.Amount > 0 && x.DetailLines > 0 && x.DetailLines == x.CostedLines)
                .ThenByDescending(x => x.IncompleteCostOrders == 0 && x.RevenueAllocated && x.Amount > 0 && x.DetailLines > 0 && x.DetailLines == x.CostedLines ? (decimal?)((x.Amount - x.KnownCost) / x.Amount) : null),
            "amount_desc" => q.OrderByDescending(x => x.Amount),
            "amount_asc" => q.OrderBy(x => x.Amount),
            "quantity_desc" when filter.Table == "items" => q.OrderByDescending(x => x.Quantity),
            "name" when filter.Table != "daily" => q.OrderBy(x => x.Label),
            _ when filter.Table is "orders" or "daily" => q.OrderByDescending(x => x.Date),
            _ => q.OrderByDescending(x => x.Amount)
        };
        return filter.Table switch { "daily" => sorted.ThenBy(x => x.Date), "payments" => sorted.ThenBy(x => x.Label),
            "items" => sorted.ThenBy(x => x.Id).ThenBy(x => x.Label), _ => sorted.ThenBy(x => x.Id) };
    }

    public IQueryable<StatisticsRow> BranchRows(IQueryable<tblBranch> branches, StatisticsPeriod period)
    {
        var paid = InPeriod(Paid(branches), period);
        // Aggregate the verified, period/branch-filtered projection ONCE. Previously each
        // metric embedded the entire legacy + ledger + refund predicate as a correlated subquery.
        var totals=paid.GroupBy(x=>x.BranchId).Select(g=>new
        {
            BranchId=g.Key,Amount=g.Sum(x=>x.Revenue),Goods=g.Sum(x=>x.Goods),Promotion=g.Sum(x=>x.Promotion),
            Redeemed=g.Sum(x=>x.Redeemed),DetailLines=g.Sum(x=>x.DetailLines),CostedLines=g.Sum(x=>x.CostedLines),
            KnownCost=g.Sum(x=>x.KnownCost),IncompleteCostOrders=g.Count(x=>x.DetailLines==0||x.DetailLines!=x.CostedLines),Count=g.Count()
        });
        var bookings=Bookings(branches,period).GroupBy(x=>x.IdBranch).Select(g=>new{BranchId=g.Key,Count=g.Count()});
        return from b in branches
            join t in totals on b.IdBranch equals t.BranchId into paidGroup
            from t in paidGroup.DefaultIfEmpty()
            join c in bookings on (int?)b.IdBranch equals c.BranchId into bookingGroup
            from c in bookingGroup.DefaultIfEmpty()
            select new StatisticsRow{Id=b.IdBranch,Label=b.BranchName??"Chi nhánh",RevenueAllocated=true,
                Amount=(decimal?)t.Amount??0,Goods=(decimal?)t.Goods??0,Promotion=(decimal?)t.Promotion??0,Redeemed=(decimal?)t.Redeemed??0,
                DetailLines=(int?)t.DetailLines??0,CostedLines=(int?)t.CostedLines??0,KnownCost=(decimal?)t.KnownCost??0,
                IncompleteCostOrders=(int?)t.IncompleteCostOrders??0,Count=(int?)t.Count??0,Bookings=(int?)c.Count??0};
    }

    public async Task<RestaurantStatisticsViewModel> BuildAsync(IQueryable<tblBranch> branches,
        StatisticsFilter filter, StatisticsPeriod period, CancellationToken ct)
    {
        var paid = InPeriod(Paid(branches), period);
        var model = new RestaurantStatisticsViewModel { Filter = filter, Period = period, Totals = await TotalsAsync(branches, period, ct) };
        if (filter.Compare) model.Previous = await TotalsAsync(branches, period.Previous, ct);
        var t = model.Totals; var p = model.Previous;
        model.Metrics = [
            new("Doanh thu thuần", t.Revenue, p?.Revenue, "Đơn đã hoàn tất, có chứng từ hợp lệ, trừ khoản hoàn đã xác minh. Không trừ khuyến mãi/điểm lần hai.", true),
            new("Giá vốn hàng bán", t.Cogs, p?.Cogs, "SUM Quantity × UnitCostSnapshot của Order thanh toán hợp lệ. Chỉ xác định toàn kỳ khi tất cả dòng đủ snapshot.", true),
            new("Lợi nhuận gộp", t.GrossProfit, p?.GrossProfit, "Doanh thu thuần − giá vốn. Chưa trừ lương, thuê mặt bằng, vận hành hoặc thuế.", true),
            new("Biên lợi nhuận gộp", t.GrossMargin, p?.GrossMargin, "Lợi nhuận gộp / doanh thu thuần × 100; không chia khi doanh thu bằng 0.", false, true),
            new("Đơn đã thanh toán", t.PaidOrders, p?.PaidOrders, "Mỗi Order có bằng chứng thanh toán hợp lệ được đếm một lần.", false),
            new("Giá trị trung bình / đơn", t.Average, p?.Average, "Doanh thu thuần / số Order thanh toán hợp lệ.", true)
        ];
        model.TopRevenue = await Items(paid).OrderByDescending(x => x.Amount).ThenBy(x => x.Id).Take(10).ToListAsync(ct);
        model.BranchStats = await BranchRows(branches, period).OrderByDescending(x => x.Amount).ThenBy(x => x.Id).ToListAsync(ct);
        model.PaymentStats = await Methods(paid).OrderBy(x => x.Label).ToListAsync(ct);
        model.PromotionStats = await (from o in paid join promo in db.tblOrderPromotion on o.Id equals promo.IdOrder
            group o by promo.PromotionCodeSnapshot into g select new StatisticsRow { Label = g.Key, Count = g.Count(), Amount = g.Sum(o => o.Revenue),
                Promotion = g.Sum(o => o.Promotion), DetailLines = g.Sum(o => o.DetailLines), CostedLines = g.Sum(o => o.CostedLines), KnownCost = g.Sum(o => o.KnownCost), IncompleteCostOrders = g.Count(o => o.DetailLines == 0 || o.DetailLines != o.CostedLines) })
            .OrderByDescending(x => x.Amount).Take(10).ToListAsync(ct);
        var startUtc = period.Start.AddHours(-7);
        var endUtc = period.EndExclusive.AddHours(-7);
        model.ExcludedOrders = await FinishedOrders(branches).CountAsync(o => o.PaymentTime != null &&
            o.Booking!.ServiceEndedAtUtc >= startUtc && o.Booking.ServiceEndedAtUtc < endUtc, ct)
            + await db.tblOrder.CountAsync(o => o.OrderType == OrderType.Delivery && o.PaymentTime != null &&
                o.Delivery != null && o.Delivery.State == DeliveryState.Delivered && branches.Any(b => b.IdBranch == o.Delivery.IdBranch) &&
                o.TimeOut >= period.Start && o.TimeOut < period.EndExclusive, ct) - t.PaidOrders;
        var rows = DetailQuery(branches, period, filter);
        model.RowCount = await rows.CountAsync(ct);
        filter.Page = Math.Clamp(filter.Page, 1, model.TotalPages);
        model.Rows = await rows.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToListAsync(ct);
        model.Chart = await ChartAsync(paid, period, ct);
        model.GeneratedAtUtc = DateTime.UtcNow;
        return model;
    }

    public async Task<List<StatisticsChartPoint>> ChartAsync(IQueryable<PaidRow> paid, StatisticsPeriod period, CancellationToken ct)
    {
        // Only aggregated buckets enter memory. No raw Order/Payment collections are loaded.
        var mode = period.Days == 1 ? "hour" : period.Days <= 90 ? "day" : period.Days <= 730 ? "week" : "month";
        var query = mode switch
        {
            // SQL Server cannot DATEADD(hour, ..., CONVERT(date, PaymentTime)).
            // The period start is a datetime2 parameter and the hourly query covers one day.
            "hour" => paid.GroupBy(x => period.Start.AddHours(x.Date.Hour)),
            "day" => paid.GroupBy(x => x.Date.Date),
            "week" => paid.GroupBy(x => period.Start.AddDays(EF.Functions.DateDiffDay(period.Start, x.Date) / 7 * 7)),
            _ => paid.GroupBy(x => new DateTime(x.Date.Year, x.Date.Month, 1))
        };
        var data = await query.Select(g => new { Date = g.Key, Revenue = g.Sum(x => x.Revenue), Orders = g.Count(),
            Complete = g.All(x => x.DetailLines > 0 && x.DetailLines == x.CostedLines), Cost = g.Sum(x => x.KnownCost) }).ToListAsync(ct);
        var lookup = data.ToDictionary(x => x.Date);
        var result = new List<StatisticsChartPoint>();
        var cursor = mode == "month" ? new DateTime(period.Start.Year, period.Start.Month, 1) : period.Start;
        while (cursor < period.EndExclusive)
        {
            lookup.TryGetValue(cursor, out var value);
            result.Add(new() { Label = cursor.ToString(mode == "hour" ? "HH:mm" : mode == "month" ? "MM/yyyy" : "dd/MM/yyyy"),
                Revenue = value?.Revenue ?? 0, Orders = value?.Orders ?? 0,
                Cogs = value == null ? 0 : value.Complete ? value.Cost : null,
                GrossProfit = value == null ? 0 : value.Complete ? value.Revenue - value.Cost : null });
            cursor = mode switch { "hour" => cursor.AddHours(1), "week" => cursor.AddDays(7), "month" => cursor.AddMonths(1), _ => cursor.AddDays(1) };
        }
        return result;
    }
}
