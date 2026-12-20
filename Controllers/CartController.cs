using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using KD_Restaurant.Models;
using KD_Restaurant.Extensions;
using Microsoft.EntityFrameworkCore;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Utilities;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Net.Mail;

namespace KD_Restaurant.Controllers
{
    public class CartController : Controller
    {
        private readonly KDContext _context;
        private readonly IMomoPaymentService _momoPaymentService;
        private readonly IMembershipService _membershipService;
        private readonly ILogger<CartController> _logger;
        private readonly MomoSettlementService _settlement;

        public CartController(
            KDContext context,
            IMomoPaymentService momoPaymentService,
            IMembershipService membershipService,
            ILogger<CartController> logger,
            MomoSettlementService settlement)
        {
            _context = context;
            _momoPaymentService = momoPaymentService;
            _membershipService = membershipService;
            _logger = logger;
            _settlement = settlement;
        }

        // Hiển thị giỏ hàng
        public async Task<IActionResult> Index(OrderType? orderType=null)
        {
            List<CartItem> cart;
            try { cart = ReadValidCart(); }
            catch (OrderValueException ex)
            {
                ViewBag.CartValidationError = ex.Message;
                cart = new(); // Keep the original session; do not render unsafe arithmetic.
            }
            if(orderType.HasValue)
                try{await new ComboCatalog(_context).SelectCartTypeAsync(HttpContext.Session,cart,orderType.Value);}
                catch(OrderValueException ex){ViewBag.CartValidationError=ex.Message;}
            ViewBag.CartOrderType=ComboCatalog.SelectedType(HttpContext.Session);

            var branches = await _context.tblBranch
                .Where(b => b.IsActive)
                .OrderBy(b => b.BranchName)
                .AsNoTracking()
                .ToListAsync();

            string? defaultName = null;
            string? defaultPhone = null;
            string? defaultEmail = null;

            if (User.Identity?.IsAuthenticated == true)
            {
                var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (int.TryParse(userIdValue, out var userId))
                {
                    var currentUser = await _context.tblUser
                        .AsNoTracking()
                        .FirstOrDefaultAsync(u => u.IdUser == userId);

                    if (currentUser != null)
                    {
                        var linkedCustomer = await _context.tblCustomer
                            .AsNoTracking()
                            .FirstOrDefaultAsync(c => c.IdUser == currentUser.IdUser);

                        var parts = new[] { currentUser.LastName, currentUser.FirstName }
                            .Where(part => !string.IsNullOrWhiteSpace(part))
                            .ToArray();

                        var fallbackName = parts.Length > 0 ? string.Join(" ", parts) : currentUser.UserName;
                        var fallbackEmail = NormalizeEmail(currentUser.UserName);

                        if (linkedCustomer != null)
                        {
                            defaultName = !string.IsNullOrWhiteSpace(linkedCustomer.FullName)
                                ? linkedCustomer.FullName
                                : fallbackName;

                            defaultPhone = !string.IsNullOrWhiteSpace(linkedCustomer.PhoneNumber)
                                ? linkedCustomer.PhoneNumber
                                : currentUser.PhoneNumber;

                            var customerEmail = NormalizeEmail(linkedCustomer.Email);
                            defaultEmail = !string.IsNullOrWhiteSpace(customerEmail)
                                ? customerEmail
                                : fallbackEmail;
                        }
                        else
                        {
                            defaultName = fallbackName;
                            defaultPhone = currentUser.PhoneNumber;
                            if (!string.IsNullOrWhiteSpace(fallbackEmail))
                            {
                                defaultEmail = fallbackEmail;
                            }
                        }
                    }
                }
            }

            var model = new CartPageViewModel
            {
                Items = cart,
                Branches = branches,
                TimeSlots = BookingTimeSlotProvider.GetDefaultSlots(),
                DefaultFullName = defaultName,
                DefaultPhoneNumber = defaultPhone,
                DefaultEmail = defaultEmail,
                IsAuthenticated = User.Identity?.IsAuthenticated == true
            };

            var promotionSchema = await PromotionSchema.ReadAsync(_context);
            model.PromotionSchemaReady = promotionSchema.Ready;
            model.PromotionSchemaMessage = promotionSchema.Ready ? null : PromotionSchema.UnavailableMessage;
            if (!promotionSchema.Ready) model.PromotionCode = HttpContext.Session.GetString("CartPromotionCode");
            if (promotionSchema.Ready && int.TryParse(HttpContext.Session.GetString("CartPromotionBranch"), out var previewBranch) && branches.Any(b => b.IdBranch == previewBranch))
            {
                model.SelectedBranchId = previewBranch;
                var catalog = new PromotionCatalogService(_context, _settlement);
                model.PromotionOffers = await catalog.OffersAsync(previewBranch, OrderMoney.CartTotal(cart), ComboTotal(cart));
                var selectedCode = HttpContext.Session.GetString("CartPromotionCode");
                if (!string.IsNullOrWhiteSpace(selectedCode))
                {
                    try {
                        var customerId = await PromotionCustomerIdentity.RequireAsync(_context, User);
                        if (HttpContext.Session.GetInt32("CartPromotionCustomer") != customerId)
                            throw new OrderValueException("Vui lòng áp dụng lại mã cho tài khoản đang đăng nhập.");
                        var quote = await catalog.QuoteAsync(previewBranch, OrderMoney.CartTotal(cart), selectedCode, ComboTotal(cart));
                        var promotionId = await _context.tblPromotion.Where(p => p.Code == quote.Code).Select(p => p.IdPromotion).SingleAsync();
                        await new PromotionUsageService(_context, _settlement).CheckAvailableAsync(promotionId, customerId);
                        model.PromotionCode = quote.Code; model.PromotionDiscount = quote.DiscountAmount;
                    }
                    catch (OrderValueException ex) { HttpContext.Session.Remove("CartPromotionCode"); TempData["PromotionError"] = ex.Message; }
                }
            }

            return View(model);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> PreviewPromotion(int branchId, string? code, bool remove)
        {
            if (!ModelState.IsValid) return BadRequest();
            if (!remove && !string.IsNullOrWhiteSpace(code) && User.Identity?.IsAuthenticated != true)
            {
                TempData["PromotionError"] = "Vui lòng đăng nhập để sử dụng mã khuyến mãi. Giỏ hàng được giữ nguyên.";
                return RedirectToAction("Login", "Account", new { returnUrl = Url.Action(nameof(Index), "Cart") });
            }
            HttpContext.Session.SetString("CartPromotionBranch", branchId.ToString());
            if (remove) { HttpContext.Session.Remove("CartPromotionCode"); return RedirectToAction(nameof(Index)); }
            if (string.IsNullOrWhiteSpace(code)) { HttpContext.Session.Remove("CartPromotionCode"); return RedirectToAction(nameof(Index)); }
            try
            {
                var customerId = await PromotionCustomerIdentity.RequireAsync(_context, User);
                var quote = await new PromotionCatalogService(_context).QuoteAsync(branchId, OrderMoney.CartTotal(ReadValidCart()), code, ComboTotal(ReadValidCart()));
                var promotionId = await _context.tblPromotion.Where(p => p.Code == quote.Code).Select(p => p.IdPromotion).SingleAsync();
                await new PromotionUsageService(_context, _settlement).CheckAvailableAsync(promotionId, customerId);
                HttpContext.Session.SetString("CartPromotionCode", quote.Code);
                HttpContext.Session.SetInt32("CartPromotionCustomer", customerId);
                TempData["PromotionNotice"] = "Đã tính khuyến mãi theo giỏ hàng và chi nhánh đã chọn.";
            }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException) { TempData["PromotionError"] = ex.Message; }
            return RedirectToAction(nameof(Index));
        }

        // Thêm món vào giỏ hàng
        [HttpPost,ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCombo(int id,int quantity,int? branchId)
        {
            if(id<=0||quantity<=0)return BadRequest();
            if(ComboCatalog.SelectedType(HttpContext.Session) is OrderType selected)
                try{await new ComboCatalog(_context).RequireCartScopeAsync([new CartItem{IdCombo=id}],selected);}
                catch(OrderValueException ex){TempData["BookingError"]=ex.Message;return RedirectToAction(nameof(Index));}
            if(await new ComboCatalog(_context).ProductAsync(-id,branchId,ComboCatalog.SelectedType(HttpContext.Session))==null)
            {TempData["BookingError"]="Combo không còn khả dụng tại chi nhánh đã chọn.";return RedirectToAction(nameof(Index));}
            var result=await AddToCart(-id,quantity);
            if(result is BadRequestObjectResult)return result;
            return RedirectToAction(nameof(Index));
        }
        [HttpPost]
        public async Task<IActionResult> AddToCart(int id, int quantity)
        {
            if (!ModelState.IsValid || quantity <= 0) return BadRequest(new { success = false, message = "Số lượng phải lớn hơn 0." });
            if(id<0&&id!=int.MinValue&&ComboCatalog.SelectedType(HttpContext.Session) is OrderType selected)
                try{await new ComboCatalog(_context).RequireCartScopeAsync([new CartItem{IdCombo=-id}],selected);}
                catch(OrderValueException ex){return Json(new{success=false,message=ex.Message});}
            var menuItem = await new ComboCatalog(_context).ProductAsync(id,null,ComboCatalog.SelectedType(HttpContext.Session));
            if (menuItem == null) return Json(new { success = false, message = "Món/Combo không khả dụng cho hình thức phục vụ đã chọn." });

            try
            {
                var cart = ReadValidCart();
                var item = cart.FirstOrDefault(x => x.ProductKey == id);
                if (item != null)
                {
                    var combined = (long)item.Quantity + quantity;
                    if (combined > int.MaxValue) throw new OrderValueException("Số lượng vượt giới hạn lưu trữ.");
                    item.Quantity = (int)combined;
                }
                else
                {
                    cart.Add(new CartItem
                    {
                        IdMenuItem = menuItem.IdMenuItem>0?menuItem.IdMenuItem:0,
                        IdCombo = menuItem.IdMenuItem<0?-menuItem.IdMenuItem:null,
                        ComponentSummary = menuItem.IdMenuItem<0?menuItem.Detail:null,
                        Title = menuItem.Title,
                        Image = menuItem.Image,
                        Price = OrderMoney.CatalogPrice(menuItem.Price, menuItem.PriceSale),
                        OriginalPrice = OrderMoney.NonNegative(menuItem.Price),
                        Quantity = quantity
                    });
                }
                OrderMoney.CartTotal(cart);
                HttpContext.Session.SetObjectAsJson("Cart", cart);
                return Json(new { success = true, cartCount = cart.Sum(i => (long)i.Quantity), message = "Đã thêm vào giỏ hàng" });
            }
            catch (OrderValueException ex) { return BadRequest(new { success = false, message = ex.Message }); }
        }

        // Xóa món khỏi giỏ hàng
        [HttpPost]
        public IActionResult RemoveFromCart(int id)
        {
            var cart = HttpContext.Session.GetObjectFromJson<List<CartItem>>("Cart") ?? new List<CartItem>();
            var item = cart.FirstOrDefault(x => x.ProductKey == id);
            if (item != null)
            {
                cart.Remove(item);
                HttpContext.Session.SetObjectAsJson("Cart", cart);
            }
            return Json(new { success = true });
        }

        // Cập nhật số lượng
        [HttpPost]
        public async Task<IActionResult> UpdateQuantity(int id, int quantity)
        {
            if (!ModelState.IsValid || quantity <= 0) return BadRequest(new { success = false, message = "Số lượng phải lớn hơn 0." });
            try
            {
                var cart = ReadValidCart();
                var item = cart.FirstOrDefault(x => x.ProductKey == id);
                if (item != null)
                {
                    if(quantity>item.Quantity&&item.IdCombo.HasValue&&ComboCatalog.SelectedType(HttpContext.Session) is OrderType selected)
                        await new ComboCatalog(_context).RequireCartScopeAsync([item],selected);
                    item.Quantity = quantity;
                    OrderMoney.CartTotal(cart);
                    HttpContext.Session.SetObjectAsJson("Cart", cart);
                }
                return Json(new { success = true });
            }
            catch (OrderValueException ex) { return BadRequest(new { success = false, message = ex.Message }); }
        }
        
        private sealed class CheckoutSubmission
        {
            public readonly SemaphoreSlim Gate = new(1, 1);
            public bool Started;
            public int BookingId;
            public int? OrderId;
            public DateTime CreatedAtUtc = DateTime.UtcNow;
        }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,CheckoutSubmission> CheckoutSubmissions = new();
        private const string DraftSessionKey = "BookingCheckoutDraft";

        [HttpPost, ValidateAntiForgeryToken]
        public Task<IActionResult> PlaceOrder(int IdBranch, DateTime BookingDate, string TimeSlot, int NumberGuests,
            string Note, string FullName, string PhoneNumber, string Email, bool reservationOnly = false)
            => ProcessBookingDraft(IdBranch,BookingDate,TimeSlot,NumberGuests,Note,FullName,PhoneNumber,Email,reservationOnly);

        [HttpGet]
        public async Task<IActionResult> BookingCheckout(int? id=null,Guid? requestKey=null)
        {
            BookingVnpayNotice.ClearLegacy(TempData);
            if(id.HasValue) return await Checkout(id.Value);
            var draft=HttpContext.Session.GetObjectFromJson<BookingCheckoutDraft>(DraftSessionKey);
            var resumeKey=requestKey??draft?.RequestKey;
            if(resumeKey.HasValue&&User.Identity?.IsAuthenticated==true)
            {
                var saved=await BookingAccess.Own(_context,User).Where(b=>b.CheckoutRequestKey==resumeKey.Value).Select(b=>new{b.IdBooking,b.CheckoutCompleted,OrderId=b.tblOrder.OrderBy(o=>o.IdOrder).Select(o=>(int?)o.IdOrder).FirstOrDefault()}).SingleOrDefaultAsync();
                if(saved!=null)return saved.OrderId is int oid?RedirectToAction(nameof(BookingCheckout),new{id=oid}):RedirectToAction(nameof(BookingConfirmation),new{id=saved.IdBooking});
            }
            if(draft==null||draft.RequestKey==Guid.Empty||draft.UserId!=User.FindFirstValue(ClaimTypes.NameIdentifier)||DateTime.UtcNow>draft.CreatedAtUtc.AddMinutes(30))
                return RedirectToAction(nameof(Index));
            if(CheckoutSubmissions.TryGetValue(draft.RequestKey,out var submitted)&&submitted.BookingId>0)
                return submitted.OrderId is int savedOrder
                    ?RedirectToAction(nameof(BookingCheckout),new{id=savedOrder})
                    :RedirectToAction(nameof(BookingConfirmation),new{id=submitted.BookingId});
            try{await PopulateDraftCheckoutAsync(draft);return View();}
            catch(OrderValueException ex){TempData["BookingError"]=ex.Message;return RedirectToAction(nameof(Index));}
        }

        private async Task PopulateDraftCheckoutAsync(BookingCheckoutDraft draft)
        {
            var branch=await _context.tblBranch.AsNoTracking().SingleOrDefaultAsync(b=>b.IdBranch==draft.IdBranch&&b.IsActive)
                ??throw new OrderValueException("Chi nhánh hiện không nhận đặt bàn.");
            await new ComboCatalog(_context).ValidateCartAsync(draft.Cart,draft.IdBranch);
            tblCustomer? owner=null;
            if(int.TryParse(draft.UserId,out var userId))
                owner=await _context.tblCustomer.AsNoTracking().SingleOrDefaultAsync(c=>c.IdUser==userId&&c.IsActive&&
                    _context.tblUser.Any(u=>u.IdUser==userId&&u.IsActive));
            var contact=new tblCustomer{IdCustomer=owner?.IdCustomer??0,IdUser=owner?.IdUser,FullName=draft.FullName,
                PhoneNumber=draft.PhoneNumber,Email=draft.Email,IsActive=true};
            var booking=new tblBooking{IdBranch=draft.IdBranch,Branch=branch,Customer=contact,IdCustomer=owner?.IdCustomer,
                BookingDate=draft.BookingDate,TimeSlot=draft.TimeSlot,NumberGuests=draft.NumberGuests,Note=draft.Note,
                isActive=true,IdStatus=1};
            var order=new tblOrder{Booking=booking,Customer=contact,IdCustomer=owner?.IdCustomer,TotalAmount=OrderMoney.CartTotal(draft.Cart),
                OriginalAmount=OrderMoney.CartOriginalTotal(draft.Cart),RedeemAmount=0,PointsRedeemed=0,Status=1};
            var menuIds=draft.Cart.Where(i=>!i.IdCombo.HasValue).Select(i=>i.IdMenuItem).ToArray();
            var menus=await _context.tblMenuItem.AsNoTracking().Where(m=>menuIds.Contains(m.IdMenuItem)).ToDictionaryAsync(m=>m.IdMenuItem);
            var details=draft.Cart.Select(i=>{var line=ComboCatalog.Line(i);line.MenuItem=menus.GetValueOrDefault(i.IdMenuItem)!;return line;}).ToList();
            var comboIds=details.Where(d=>d.IdCombo.HasValue).Select(d=>d.IdCombo!.Value).Distinct().ToArray();
            var previewCombos=await new ComboCatalog(_context).Available(draft.IdBranch).Where(c=>comboIds.Contains(c.IdCombo)).ToDictionaryAsync(c=>c.IdCombo);
            foreach(var line in details.Where(d=>d.IdCombo.HasValue))
            {
                var combo=previewCombos[line.IdCombo!.Value];line.ComboNameSnapshot=combo.Name;
                // Preview only. Persisted lines are rebuilt and snapshotted server-side in the Order transaction.
                line.ComboComponents=combo.Items.Select(i=>new tblOrderComboComponent{IdMenuItem=i.IdMenuItem,
                    MenuItemNameSnapshot=i.MenuItem.Title??$"Món #{i.IdMenuItem}",QuantityPerCombo=i.Quantity}).ToList();
            }
            order.tblOrder_detail=details;
            string? error=menus.Count!=menuIds.Distinct().Count()?"Có món không còn tồn tại. Vui lòng cập nhật giỏ hàng.":null;
            var schema=await PromotionSchema.ReadAsync(_context);
            var picker=new OrderPromotionPickerViewModel{IsDraft=true,IsAdmin=false,DraftRequestKey=draft.RequestKey,CanEdit=draft.Cart.Count>0,
                SchemaReady=schema.Ready,SchemaMessage=schema.Ready?null:PromotionSchema.UnavailableMessage,AppliedCode=draft.PromotionCode};
            draft.PromotionPreviewDiscount=null;
            if(schema.Ready&&draft.Cart.Count>0)
            {
                var catalog=new PromotionCatalogService(_context,_settlement);
                picker.Offers=await catalog.OffersAsync(draft.IdBranch,order.TotalAmount!.Value, ComboTotal(draft.Cart));
                if(!string.IsNullOrWhiteSpace(draft.PromotionCode))
                {
                    try
                    {
                        var customerId=await PromotionCustomerIdentity.RequireAsync(_context,User);
                        var quote=await catalog.QuoteAsync(draft.IdBranch,order.TotalAmount.GetValueOrDefault(),draft.PromotionCode, ComboTotal(draft.Cart));
                        var promotionId=await _context.tblPromotion.Where(p=>p.Code==quote.Code).Select(p=>p.IdPromotion).SingleAsync();
                        await new PromotionUsageService(_context,_settlement).CheckAvailableAsync(promotionId,customerId);
                        draft.PromotionPreviewDiscount=quote.DiscountAmount;
                        picker.AppliedName=quote.Name;
                        order.Promotion=new tblOrderPromotion{DiscountAmount=quote.DiscountAmount,PromotionCodeSnapshot=quote.Code,PromotionNameSnapshot=quote.Name};
                    }
                    catch(OrderValueException ex){error=ex.Message;}
                }
            }
            else if(!string.IsNullOrWhiteSpace(draft.PromotionCode))error=PromotionSchema.UnavailableMessage;
            var membership=await BuildMembershipInfoAsync(order);
            membership.CurrentRedeemPoints=Math.Clamp(draft.RequestedRedeemPoints,0,Math.Max(0,membership.MaxRedeemPoints));
            membership.RedeemAmount=_membershipService.ConvertPointsToAmount(membership.CurrentRedeemPoints);
            membership.PayableAmount=OrderMoney.Payable(order.TotalAmount??0,membership.RedeemAmount,order.PromotionDiscountAmount);
            ViewBag.CheckoutDraft=draft;ViewBag.Order=order;ViewBag.OrderDetails=details;ViewBag.MembershipInfo=membership;
            ViewBag.Money=new OrderMoneySummaryViewModel{OriginalAmount=order.OriginalAmount,GoodsAmount=order.TotalAmount,
                PromotionDiscountAmount=order.PromotionDiscountAmount,PromotionCode=draft.PromotionCode,RedeemedAmount=0,
                PreviewRedeemAmount=membership.RedeemAmount,PayableAmount=membership.PayableAmount,ConsistencyError=error};
            ViewBag.PromotionPicker=picker;ViewBag.CanConfirmPayment=error==null;
            ViewBag.MomoNewPaymentsEnabled=draft.Cart.Count>0&&_momoPaymentService.NewPaymentsAllowed;
            ViewBag.CanUseVnpay=draft.Cart.Count>0;
            ViewBag.PaymentError=TempData["PaymentError"];
            HttpContext.Session.SetObjectAsJson(DraftSessionKey,draft);
        }

        [HttpPost,ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyDraftPromotion(Guid requestKey,string? code,bool remove)
        {
            var draft=HttpContext.Session.GetObjectFromJson<BookingCheckoutDraft>(DraftSessionKey);
            if(!ModelState.IsValid||requestKey==Guid.Empty||draft==null||draft.RequestKey!=requestKey||draft.UserId!=User.FindFirstValue(ClaimTypes.NameIdentifier)||
                DateTime.UtcNow>draft.CreatedAtUtc.AddMinutes(30))return BadRequest();
            var submission=CheckoutSubmissions.GetOrAdd(requestKey,_=>new());
            await submission.Gate.WaitAsync();
            try
            {
                if(submission.Started)return Conflict("Yêu cầu đang xử lý; không thể sửa mã.");
                if(remove){draft.PromotionCode=null;draft.PromotionPreviewDiscount=null;}
                else
                {
                    var customerId=await PromotionCustomerIdentity.RequireAsync(_context,User);
                    var quote=await new PromotionCatalogService(_context,_settlement).QuoteAsync(draft.IdBranch,OrderMoney.CartTotal(draft.Cart),code??"", ComboTotal(draft.Cart));
                    var promotionId=await _context.tblPromotion.Where(p=>p.Code==quote.Code).Select(p=>p.IdPromotion).SingleAsync();
                    await new PromotionUsageService(_context,_settlement).CheckAvailableAsync(promotionId,customerId);
                    draft.PromotionCode=quote.Code;draft.PromotionPreviewDiscount=quote.DiscountAmount;
                    HttpContext.Session.SetInt32("CartPromotionCustomer",customerId);
                }
                HttpContext.Session.SetObjectAsJson(DraftSessionKey,draft);
            }
            catch(Exception ex)when(ex is OrderValueException or PromotionSchemaUnavailableException){TempData["PromotionError"]=ex.Message;}
            finally{submission.Gate.Release();}
            return RedirectToAction(nameof(BookingCheckout));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitBooking(Guid requestKey,string paymentMethod,int? redeemPoints,string? aiFullName=null,string? aiPhone=null,string? aiEmail=null)
        {
            var draft=HttpContext.Session.GetObjectFromJson<BookingCheckoutDraft>(DraftSessionKey);
            if(ModelState.IsValid&&requestKey!=Guid.Empty&&User.Identity?.IsAuthenticated==true)
            {
                var saved=await BookingAccess.Own(_context,User).Where(b=>b.CheckoutRequestKey==requestKey).Select(b=>new{b.IdBooking,b.CheckoutCompleted,OrderId=b.tblOrder.OrderBy(o=>o.IdOrder).Select(o=>(int?)o.IdOrder).FirstOrDefault()}).SingleOrDefaultAsync();
                if(saved!=null)return saved.CheckoutCompleted?RedirectToAction(nameof(BookingConfirmation),new{id=saved.IdBooking}):saved.OrderId is int oid?await ConfirmPayment(oid,paymentMethod,redeemPoints):RedirectToAction(nameof(BookingCheckout));
            }
            if(!ModelState.IsValid||requestKey==Guid.Empty||draft==null||draft.RequestKey!=requestKey||draft.UserId!=User.FindFirstValue(ClaimTypes.NameIdentifier)||
                DateTime.UtcNow>draft.CreatedAtUtc.AddMinutes(30))return BadRequest("Phiên đặt bàn đã hết hạn. Vui lòng nhập lại thông tin.");
            // An AI draft contains no PII. Complete contact details only in the
            // existing checkout form, then use the unchanged final validators.
            if(string.IsNullOrWhiteSpace(draft.FullName)||string.IsNullOrWhiteSpace(draft.PhoneNumber)||string.IsNullOrWhiteSpace(draft.Email))
            {
                if(string.IsNullOrWhiteSpace(aiFullName)||aiFullName.Length>200||string.IsNullOrWhiteSpace(aiPhone)||aiPhone.Length>30||
                    !System.Text.RegularExpressions.Regex.IsMatch(aiPhone,@"^[+0-9 ()\-]{8,30}$")||string.IsNullOrWhiteSpace(aiEmail)||aiEmail.Length>255||NormalizeEmail(aiEmail)==null)
                {TempData["PaymentError"]="Nhập tên, số điện thoại và email hợp lệ để hoàn tất đặt bàn.";return RedirectToAction(nameof(BookingCheckout));}
                draft.FullName=aiFullName.Trim();draft.PhoneNumber=aiPhone.Trim();draft.Email=NormalizeEmail(aiEmail)!;
                HttpContext.Session.SetObjectAsJson(DraftSessionKey,draft);
            }
            paymentMethod=paymentMethod?.Trim()??"";
            if(!CustomerMethodAllowed(paymentMethod,draft.Cart.Count>0))
            {TempData["PaymentError"]="Vui lòng chọn phương thức thanh toán đang được hỗ trợ.";return RedirectToAction(nameof(BookingCheckout));}
            var requestedPoints=redeemPoints.GetValueOrDefault();
            if(requestedPoints<0||(requestedPoints>0&&(!IsMomoPayment(paymentMethod)&&paymentMethod!="VNPAY")))
            {TempData["PaymentError"]="Điểm quy đổi chỉ áp dụng cho thanh toán online. Vui lòng nhập lại số điểm.";return RedirectToAction(nameof(BookingCheckout));}
            var submission=CheckoutSubmissions.GetOrAdd(requestKey,_=>new());
            await submission.Gate.WaitAsync();
            try
            {
                if(submission.BookingId>0)
                {
                    if(draft.UserId==null)
                    {
                        BookingAccess.GrantCreated(HttpContext.Session,submission.BookingId);
                        if(submission.OrderId is int knownOrder)OrderAccess.GrantCreatedOrder(HttpContext.Session,knownOrder);
                    }
                    return submission.OrderId is int oid?await ConfirmPayment(oid,paymentMethod,redeemPoints):RedirectToAction(nameof(BookingConfirmation),new{id=submission.BookingId});
                }
                if(submission.Started)return Conflict("Yêu cầu trước cần được kiểm tra. Vui lòng liên hệ nhà hàng, không gửi thêm đặt bàn.");
                submission.Started=true;
                HttpContext.Session.SetString("BookingDraftSubmissionStarted:"+draft.RequestKey,"1");
                draft.RequestedRedeemPoints=requestedPoints;
                HttpContext.Session.SetObjectAsJson(DraftSessionKey,draft);
                // Re-run validation and retain the server-side cart/contact/promotion snapshots.
                return await ProcessBookingDraft(draft.IdBranch,draft.BookingDate,draft.TimeSlot,draft.NumberGuests,
                    draft.Note,draft.FullName,draft.PhoneNumber,draft.Email,draft.ReservationOnly,draft,paymentMethod);
            }
            catch(OrderValueException ex)
            {
                if(submission.BookingId==0)submission.Started=false;
                TempData["PaymentError"]=ex.Message;
                return submission.OrderId is int saved?RedirectToAction(nameof(Checkout),new{id=saved}):RedirectToAction(nameof(BookingCheckout));
            }
            finally{submission.Gate.Release();}
        }
        private bool CustomerMethodAllowed(string method,bool hasItems)
        {
            if(method is "IN_STORE" or "BANK_TRANSFER")return true;
            if(!hasItems)return false;
            if(IsMomoPayment(method))return _momoPaymentService.NewPaymentsAllowed;
            var v=HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<KD_Restaurant.Options.VnpayOptions>>().Value;
            var l=HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<KD_Restaurant.Options.PaymentLedgerOptions>>().Value;
            return method=="VNPAY"&&User.IsInRole("Customer")&&v.Enabled&&l.Enabled&&v.Environment=="Sandbox";
        }

        private async Task<IActionResult> ProcessBookingDraft(
            int IdBranch,
            DateTime BookingDate,
            string TimeSlot,
            int NumberGuests,
            string Note,
            string FullName,
            string PhoneNumber,
            string Email,
            bool reservationOnly, BookingCheckoutDraft? draft = null, string? selectedMethod = null)
        {
            List<CartItem> cart;
            int total, originalTotal;
            try { cart = draft?.Cart ?? (reservationOnly ? new List<CartItem>() : ReadValidCart()); total = OrderMoney.CartTotal(cart); originalTotal = OrderMoney.CartOriginalTotal(cart); }
            catch (OrderValueException ex) { return BadRequest(ex.Message); }
            try { TimeSlot = BookingSchedule.RequireFuture(BookingDate, TimeSlot); }
            catch (OrderValueException ex) { TempData["BookingError"] = ex.Message; return RedirectToAction(nameof(Index)); }
            if (NumberGuests is < 1 or > 100 || string.IsNullOrWhiteSpace(FullName) || string.IsNullOrWhiteSpace(PhoneNumber))
                return BadRequest("Nhập tên, số điện thoại và số khách từ 1 đến 100.");
            if (Note?.Length > 255) return BadRequest("Ghi chú tối đa 255 ký tự.");

            try{await new ComboCatalog(_context).ValidateCartAsync(cart,IdBranch);HttpContext.Session.SetInt32("CartOrderType",(int)OrderType.DineIn);}
            catch(OrderValueException ex){if(draft!=null)throw;TempData["BookingError"]=ex.Message;return RedirectToAction(nameof(Index));}
            var menuIds = cart.Where(item=>!item.IdCombo.HasValue).Select(item => item.IdMenuItem).Distinct().ToList();
            if (await _context.tblMenuItem.CountAsync(item => menuIds.Contains(item.IdMenuItem)) != menuIds.Count)
                return BadRequest("Giỏ hàng có món không còn tồn tại. Vui lòng cập nhật giỏ hàng.");

            if (!await _context.tblBranch.AnyAsync(b => b.IdBranch == IdBranch && b.IsActive))
                return BadRequest("Chi nhánh không hợp lệ.");

            var normalizedEmail = NormalizeEmail(Email);
            if (string.IsNullOrWhiteSpace(normalizedEmail))
            {
                TempData["BookingError"] = "Vui lòng nhập email hợp lệ để nhận thông báo đặt bàn.";
                return RedirectToAction(nameof(Index));
            }

            var trimmedPhone = string.IsNullOrWhiteSpace(PhoneNumber) ? null : PhoneNumber.Trim();
            var trimmedName = string.IsNullOrWhiteSpace(FullName) ? null : FullName.Trim();

            int? currentUserId = null;
            var requestedPromotion = cart.Count == 0 ? null : (draft==null?HttpContext.Session.GetString("CartPromotionCode"):draft.PromotionCode);
            if (!string.IsNullOrWhiteSpace(requestedPromotion))
            {
                if (!(await PromotionSchema.ReadAsync(_context)).Ready)
                {
                    TempData["PromotionError"] = PromotionSchema.UnavailableMessage;
                    return RedirectToAction(nameof(Index));
                }
                if (User.Identity?.IsAuthenticated != true)
                {
                    TempData["PromotionError"] = "Vui lòng đăng nhập để sử dụng mã khuyến mãi.";
                    return RedirectToAction("Login", "Account", new { returnUrl = Url.Action(nameof(Index), "Cart") });
                }
                try
                {
                    var identity = await PromotionCustomerIdentity.RequireAsync(_context, User);
                    if (HttpContext.Session.GetInt32("CartPromotionCustomer") != identity)
                        throw new OrderValueException("Vui lòng áp dụng lại mã cho tài khoản đang đăng nhập.");
                }
                catch (OrderValueException ex) { TempData["PromotionError"] = ex.Message; return RedirectToAction(nameof(Index)); }
            }
            if (User.Identity?.IsAuthenticated == true)
            {
                var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (int.TryParse(userIdValue, out var parsedUserId))
                {
                    currentUserId = parsedUserId;
                }
                if (!currentUserId.HasValue || !await _context.tblUser.AnyAsync(u => u.IdUser == currentUserId && u.IsActive))
                    return Forbid();
            }

            if(draft==null)
            {
                var prepared=new BookingCheckoutDraft{UserId=User.FindFirstValue(ClaimTypes.NameIdentifier),IdBranch=IdBranch,
                    BranchName=await _context.tblBranch.Where(b=>b.IdBranch==IdBranch).Select(b=>b.BranchName).SingleAsync(),
                    BookingDate=BookingDate.Date,TimeSlot=TimeSlot,NumberGuests=NumberGuests,Note=Note??"",
                    FullName=trimmedName!,PhoneNumber=trimmedPhone!,Email=normalizedEmail!,ReservationOnly=reservationOnly,
                    PromotionCode=requestedPromotion,Cart=cart};
                HttpContext.Session.SetObjectAsJson(DraftSessionKey,prepared);
                foreach(var entry in CheckoutSubmissions.Where(e=>e.Value.CreatedAtUtc<DateTime.UtcNow.AddHours(-2)).ToArray())
                    CheckoutSubmissions.TryRemove(entry.Key,out _);
                return RedirectToAction(nameof(BookingCheckout));
            }
            await using var transaction = await PaymentTransaction.BeginAsync(_context);
            try{await new ComboCatalog(_context).ValidateCartAsync(cart,IdBranch);}
            catch(OrderValueException ex){if(draft!=null)throw;TempData["BookingError"]=ex.Message;return RedirectToAction(nameof(Index));}
            await RequireBookingAvailabilityAsync(IdBranch,BookingDate,TimeSlot,null,null,NumberGuests);

            tblCustomer? customer = null;
            if (currentUserId.HasValue)
            {
                customer = await _context.tblCustomer.FirstOrDefaultAsync(c => c.IdUser == currentUserId.Value);
            }

            // A phone number is contact information, not proof of ownership.
            // Guests get an unlinked customer; authenticated users update only their own profile.

            if (customer == null)
            {
                customer = new tblCustomer
                {
                    IdUser = currentUserId,
                    FullName = trimmedName,
                    PhoneNumber = trimmedPhone,
                    Email = normalizedEmail,
                    IsActive = true
                };
                _context.tblCustomer.Add(customer);
                await _context.SaveChangesAsync();
            }
            else
            {

                if (!string.IsNullOrWhiteSpace(trimmedName))
                {
                    customer.FullName = trimmedName;
                }

                if (!string.IsNullOrWhiteSpace(trimmedPhone))
                {
                    customer.PhoneNumber = trimmedPhone;
                }

                if (string.IsNullOrWhiteSpace(customer.Email) ||
                    !string.Equals(customer.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase))
                {
                    customer.Email = normalizedEmail;
                }

                if (!customer.IsActive)
                {
                    customer.IsActive = true;
                }
            }

            var persistedCustomer = customer!;
            var created=await BookingCheckoutWriter.StageAsync(_context,draft,persistedCustomer,_settlement,_membershipService.RedeemUnitVnd);
            var booking=created.Booking;
            if(created.Order==null)
            {
                await BookingCheckoutLifecycle.CompleteAsync(_context,booking,null,_membershipService.RedeemUnitVnd);
                await transaction.CommitAsync();
                CheckoutSubmissions[draft.RequestKey].BookingId=booking.IdBooking;
                BookingAccess.GrantCreated(HttpContext.Session,booking.IdBooking);
                return RedirectToAction(nameof(BookingConfirmation),new{id=booking.IdBooking});
            }
            var order=created.Order;
            if(draft.RequestedRedeemPoints>0)
            {
                await PaymentTransaction.LockCardAsync(_context,persistedCustomer.IdCustomer);
                var redemption=await PrepareRedemptionPreviewAsync(order,draft.RequestedRedeemPoints);
                if(redemption.error!=null||redemption.points!=draft.RequestedRedeemPoints)
                    throw new OrderValueException(redemption.error??"Số điểm khả dụng đã thay đổi. Vui lòng kiểm tra lại Checkout.");
            }
            await transaction.CommitAsync();
            CheckoutSubmissions[draft.RequestKey].BookingId=booking.IdBooking;
            CheckoutSubmissions[draft.RequestKey].OrderId=order.IdOrder;
            await transaction.DisposeAsync(); // The payment service owns its next transaction.
            BookingAccess.GrantCreated(HttpContext.Session,booking.IdBooking);

            if (!currentUserId.HasValue)
                OrderAccess.GrantCreatedOrder(HttpContext.Session, order.IdOrder);
            // Retain the server-side draft/cart until checkout is actually completed.
            TempData.Remove("BookingError");

            return await ConfirmPayment(order.IdOrder, selectedMethod!, draft.RequestedRedeemPoints);
        }

        private async Task RequireBookingAvailabilityAsync(int branchId,DateTime date,string slot,int? bookingId,int? tableId=null,int? guests=null)
        {
            if(bookingId.HasValue)
            {
                var reserved=await _context.tblBooking.AsNoTracking().SingleOrDefaultAsync(b=>b.IdBooking==bookingId.Value);
                if(reserved!=null&&TableAvailability.ReservationExpired(reserved))
                    throw new OrderValueException("Đặt bàn đã hết khung giờ. Vui lòng liên hệ nhà hàng để xử lý lại lịch hẹn trước khi xác nhận.");
            }
            if(!await _context.tblBranch.AnyAsync(b=>b.IdBranch==branchId&&b.IsActive))
                throw new OrderValueException("Chi nhánh hiện không nhận đặt bàn.");
            var ids=await _context.tblTables.Where(t=>t.isActive&&t.Area!=null&&t.Area.isActive&&t.Area.IdBranch==branchId&&
                (!tableId.HasValue||t.IdTable==tableId)&&(!guests.HasValue||t.Type==null||!t.Type.MaxSeats.HasValue||t.Type.MaxSeats>=guests))
                .Select(t=>t.IdTable).ToArrayAsync();
            var bookings=await TableAvailability.ReadAsync(_context,ids);
            if(!ids.Any(id=>TableAvailability.Fits(bookings.Where(b=>b.IdTable==id),date,slot,bookingId)))
                throw new OrderValueException("Chưa còn bàn phù hợp trong khoảng sử dụng. Vui lòng chọn giờ khác.");
            // Customer does not select/reserve a physical table. AssignTable remains the only confirmation path.
        }

        [HttpGet]
        public async Task<IActionResult> BookingConfirmation(int id)
        {
            if (!await BookingAccess.CanReadAsync(_context, User, HttpContext.Session, id)) return NotFound();
            var booking = await _context.tblBooking.AsNoTracking().Include(b => b.Branch).SingleAsync(b => b.IdBooking == id);
            if(!booking.CheckoutCompleted)
            {
                var pendingOrder=await _context.tblOrder.Where(o=>o.IdBooking==id).Select(o=>(int?)o.IdOrder).SingleOrDefaultAsync();
                return pendingOrder is int oid?RedirectToAction(nameof(BookingCheckout),new{id=oid}):RedirectToAction(nameof(BookingCheckout),new{requestKey=booking.CheckoutRequestKey});
            }
            BookingVnpayNotice.ClearLegacy(TempData);
            foreach(var oid in await _context.tblOrder.Where(o=>o.IdBooking==id).Select(o=>o.IdOrder).ToListAsync())TempData.Remove(BookingVnpayNotice.Key(oid));
            if(!booking.isActive||booking.IdStatus is 3 or 4)return RedirectToAction("Details","Reservations",new{id});
            var orders=await _context.tblOrder.Include(o=>o.Booking).Include(o=>o.tblOrder_detail).Where(o=>o.IdBooking==id).ToListAsync();
            if(orders.Count>0)
            {
                var evidence=await BookingFinancialEvidence.ReadAsync(_context,_settlement,booking,orders);
                foreach(var row in orders)
                {
                    var readiness=BookingOrderGuards.GetOrderReadiness(evidence[row.IdOrder]);
                    if(readiness==OrderReadiness.Paid)continue;
                    if(readiness!=OrderReadiness.Open||row.PaymentMethod is not("Thanh toán tại nhà hàng" or "Chuyển khoản ngân hàng"))
                        return RedirectToAction(nameof(Checkout),new{id=row.IdOrder});
                }
                ViewData["HasOrders"]=true;
                ViewData["Paid"]=orders.All(o=>BookingOrderGuards.GetOrderReadiness(evidence[o.IdOrder])==OrderReadiness.Paid);
            }
            return View(new KD_Restaurant.ViewModels.BookingConfirmationViewModel { Id = booking.IdBooking, Branch = booking.Branch?.BranchName,
                Date = booking.BookingDate, Time = booking.TimeSlot, Guests = booking.NumberGuests });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyPromotion(int id, string? code, bool remove,
            [FromServices] OrderPromotionService promotions)
        {
            if (!ModelState.IsValid || id <= 0) return BadRequest();
            if (!remove && User.Identity?.IsAuthenticated != true)
            {
                TempData["PromotionError"] = "Vui lòng đăng nhập để sử dụng mã khuyến mãi.";
                return RedirectToAction("Login", "Account", new { returnUrl = Url.Action(nameof(Checkout), new { id }) });
            }
            if (!await OrderAccess.CanAccessAsync(_context, User, HttpContext.Session, id)) return NotFound();
            try
            {
                if (!remove) await PromotionCustomerIdentity.RequireAsync(_context, User);
                if (remove) await promotions.RemoveAsync(id);
                else await promotions.ApplyAsync(id, code ?? string.Empty);
                TempData["PromotionNotice"] = remove ? "Đã gỡ mã khuyến mãi." : "Đã tính lại và áp dụng khuyến mãi. Vui lòng kiểm tra số tiền trước khi thanh toán.";
                return RedirectToAction(nameof(Checkout), new { id });
            }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException) { TempData["PromotionError"] = ex.Message; return RedirectToAction(nameof(Checkout), new { id }); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
            {
                _logger.LogWarning(ex, "Không thể cập nhật khuyến mãi cho đơn {OrderId}", id);
                return PaymentError(id, "Chưa thể cập nhật khuyến mãi. Vui lòng tải lại để kiểm tra.");
            }
        }

        public async Task<IActionResult> Checkout(int id)
        {
            Response.Headers.CacheControl="no-store";
            if (!await OrderAccess.CanAccessAsync(_context, User, HttpContext.Session, id)) return NotFound();
            var order = await _context.tblOrder
                .Include(o => o.Booking)
                    .ThenInclude(b => b.Customer)
                .Include(o => o.Booking)
                    .ThenInclude(b => b.Branch)
                .FirstOrDefaultAsync(o => o.IdOrder == id);

            if (order == null)
            {
                TempData["PaymentError"] = "Không tìm thấy đơn đặt bàn để thanh toán.";
                return RedirectToAction(nameof(Index));
            }

            var orderDetails = await _context.tblOrder_detail
                .Where(d => d.IdOrder == id)
                .Include(d => d.MenuItem)
                .ToListAsync();

            ViewBag.Order = order;
            ViewBag.OrderDetails = orderDetails;
            ViewBag.Money = await OrderMoneyDisplay.BuildAsync(_context, _settlement, order);
            BookingVnpayNotice.ClearLegacy(TempData);
            ViewBag.VnpayNoticeKey=BookingVnpayNotice.Take(TempData,id,order.Booking?.CheckoutCompleted!=false);
            ViewBag.PaymentError = TempData["PaymentError"];
            ViewBag.MembershipInfo = await BuildMembershipInfoAsync(order);
            ViewBag.CanReconcileMomo = await _settlement.HasOutstandingAsync(id);
            ViewBag.MomoNewPaymentsEnabled = _momoPaymentService.NewPaymentsAllowed;
            // Do not advertise cross-provider conversion that the existing settlement guards prohibit.
            var hasLedger=await PaymentLedgerStore.IsLedgerAsync(_context,id);
            ViewBag.PointsSnapshotLocked=hasLedger;
            ViewBag.MomoNewPaymentsEnabled = _momoPaymentService.NewPaymentsAllowed&&!hasLedger;
            ViewBag.CanUseVnpay = !await _context.tblMomoPayment.AnyAsync(p=>p.IdOrder==id);
            var orderEvidence = order.Booking == null ? null :
                (await BookingFinancialEvidence.ReadAsync(_context, _settlement, order.Booking, [order]))[id];
            var readiness = orderEvidence == null ? OrderReadiness.Unknown : BookingOrderGuards.GetOrderReadiness(orderEvidence);
            ViewBag.CanConfirmPayment = !MomoSettlementService.IsClosed(order) && order.Booking?.PrePayment.GetValueOrDefault() == 0 &&
                orderEvidence is { HasItems: true } && readiness == OrderReadiness.Open;
            ViewBag.FinancialReadiness = readiness;
            if(hasLedger&&ViewBag.Money is OrderMoneySummaryViewModel checkoutMoney)
            {
                // Open with verified failed receipts is retryable. Partial/Pending/Unknown stays locked.
                checkoutMoney.HasOutstanding=readiness is not(OrderReadiness.Open or OrderReadiness.Paid);
            }
            ViewBag.PromotionPicker = await new OrderPromotionService(_context, _settlement).PickerAsync(order);
            if (order.Promotion != null && !((OrderPromotionPickerViewModel)ViewBag.PromotionPicker).SchemaReady)
                ViewBag.CanConfirmPayment = false;

            return View("Checkout");
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmPayment(int id, string paymentMethod, int? redeemPoints)
        {
            if (!await OrderAccess.CanAccessAsync(_context, User, HttpContext.Session, id)) return NotFound();
            if (!ModelState.IsValid) return BadRequest("Thông tin thanh toán không hợp lệ.");
            var method = paymentMethod?.Trim() ?? string.Empty;
            if(!CustomerMethodAllowed(method,true))return PaymentError(id,"Vui lòng chọn phương thức thanh toán hợp lệ.");
            if (method == "VNPAY")
            {
                if (!User.IsInRole("Customer")) return Forbid();
                try
                {
                    if(await PrepareVnpayRedemptionAsync(id,redeemPoints.GetValueOrDefault()))
                        return RedirectToAction(nameof(Success),new{id});
                    var keyName="CustomerVnpayRequest:"+id;
                    var previous=HttpContext.Session.GetString(keyName);
                    if(!Guid.TryParse(previous,out var key)){key=Guid.NewGuid();HttpContext.Session.SetString(keyName,key.ToString());}
                    else if(await _context.OrderPayments.AnyAsync(p=>p.IdOrder==id&&p.RequestIdempotencyKey==key&&p.Status==LedgerStatus.Failed))
                    {
                        // The provider service still verifies all terminal evidence under locks.
                        key=Guid.NewGuid();HttpContext.Session.SetString(keyName,key.ToString());
                    }
                    var provider=HttpContext.RequestServices.GetRequiredService<VnpayPaymentService>();
                    var vnpayStartResult=await provider.StartAsync(User,id,key,HttpContext.Connection.RemoteIpAddress?.ToString()??"127.0.0.1");
                    return Redirect(vnpayStartResult.Url);
                }
                catch(OrderValueException ex){return PaymentError(id,ex.Message);}
                catch(Exception ex)when(ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
                {_logger.LogWarning("VNPAY start unavailable for Order {OrderId} ({Type})",id,ex.GetType().Name);return PaymentError(id,"Chưa thể xác minh yêu cầu thanh toán. Vui lòng kiểm tra lại trạng thái, không gửi thêm giao dịch.");}
            }
            if (IsMomoPayment(method) && !_momoPaymentService.NewPaymentsAllowed)
                return PaymentError(id, "MoMo đã ngừng nhận giao dịch mới. Giao dịch cũ vẫn được giữ để đối soát; vui lòng chọn thanh toán tại nhà hàng cho đơn chưa có giao dịch.");
            if (!IsMomoPayment(method) && method is not ("IN_STORE" or "BANK_TRANSFER"))
                return BadRequest("Phương thức thanh toán không hợp lệ.");
            var requestedPoints = redeemPoints.GetValueOrDefault();
            tblMomoPayment? payment = null;
            try
            {
                await using var transaction = await PaymentTransaction.BeginAsync(_context);
                await PaymentTransaction.LockOrderAsync(_context, id);
                var order = await _context.tblOrder.Include(o => o.Booking).ThenInclude(b => b.Customer)
                    .Include(o => o.tblOrder_detail)
                    .FirstOrDefaultAsync(o => o.IdOrder == id);
                if (order == null) return NotFound();
                await _context.Entry(order).ReloadAsync();
                if (order.Booking == null) return PaymentError(id, "Chưa xác minh được đặt bàn của đơn.");
                if(await PaymentLedgerStore.IsLedgerAsync(_context,id))
                {
                    // Only a verified terminal failure can change to pay-at-restaurant.
                    var rows=await _context.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==id).ToListAsync();
                    var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(_context,rows));
                    var ledgerProof=(await BookingFinancialEvidence.ReadAsync(_context,_settlement,order.Booking,[order]))[id];
                    if(method is not("IN_STORE" or "BANK_TRANSFER")||!summary.Verified||rows.Any(p=>p.Status!=LedgerStatus.Failed)||
                        BookingOrderGuards.GetOrderReadiness(ledgerProof)!=OrderReadiness.Open||
                        order.PointsRedeemed.GetValueOrDefault()!=0||order.RedeemAmount.GetValueOrDefault()!=0||
                        order.PaymentTime.HasValue||MomoSettlementService.IsClosed(order)||order.Booking.PrePayment.GetValueOrDefault()!=0)
                        return PaymentError(id,"Giao dịch chưa cho phép đổi phương thức. Vui lòng kiểm tra trạng thái thanh toán hiện có.");
                    if(await _context.tblMomoPayment.AnyAsync(p=>p.IdOrder==id&&p.State!=MomoPaymentState.Failed||p.IdOrder==id&&p.TransId.HasValue))
                        return PaymentError(id,"Có giao dịch chưa rõ kết quả. Không thể chuyển phương thức.");
                    await RequireBookingAvailabilityAsync(order.Booking.IdBranch!.Value,order.Booking.BookingDate,order.Booking.TimeSlot!,order.IdBooking,order.Booking.IdTable,order.Booking.NumberGuests);
                    await new PromotionUsageService(_context,_settlement).ReserveAsync(order);
                    await BookingCheckoutLifecycle.ValidateAsync(_context,order.Booking,order,_membershipService.RedeemUnitVnd);
                    await BookingCheckoutLifecycle.SelectRestaurantMethodAsync(_context,order,ResolvePaymentMethodName(method));
                    await BookingCheckoutLifecycle.CompleteAsync(_context,order.Booking,order,_membershipService.RedeemUnitVnd);
                    await transaction.CommitAsync();
                    return RedirectToAction(nameof(BookingConfirmation),new{id=order.IdBooking});
                }
                if (order.PaymentTime.HasValue)
                {
                    var paidEvidence = (await BookingFinancialEvidence.ReadAsync(_context, _settlement, order.Booking, [order]))[id];
                    if (BookingOrderGuards.GetOrderReadiness(paidEvidence) != OrderReadiness.Paid)
                        return PaymentError(id, "Chưa xác minh được thanh toán của đơn. Vui lòng đối soát.");
                    TempData["SuccessMessage"] = "Đơn đã được ghi nhận thanh toán.";
                    return RedirectToAction(nameof(Success),new{id});
                }
                if (MomoSettlementService.IsClosed(order))
                    return PaymentError(id, "Đơn đã hoàn tất hoặc đã huỷ, không thể thanh toán.");
                // Also guard retries of a frozen Pending request: never issue a promo payment
                // while its mandatory quota storage cannot be verified.
                if (order.Promotion != null) await PromotionSchema.RequireAsync(_context);
                if (await TenderStore.HasObligationAsync(_context, id))
                    return PaymentError(id, "Đơn đang có khoản thu tại quầy; cần xử lý tại lịch sử từng khoản thu, không tạo MoMo thêm.");
                if (requestedPoints < 0 || (requestedPoints > 0 && !IsMomoPayment(method)))
                    return PaymentError(id, "Sử dụng điểm chỉ áp dụng cho thanh toán online qua MoMo.");

                if (requestedPoints > 0 && order.Booking.IdCustomer is int customerId)
                    await PaymentTransaction.LockCardAsync(_context, customerId);
                var evidence = (await BookingFinancialEvidence.ReadAsync(_context, _settlement, order.Booking, [order]))[id];
                var readiness = BookingOrderGuards.GetOrderReadiness(evidence);
                if (order.Booking.PrePayment.GetValueOrDefault() != 0 ||
                    readiness is not (OrderReadiness.Open or OrderReadiness.Pending) || !evidence.HasItems)
                    return PaymentError(id, "Chưa đủ bằng chứng để thanh toán. Vui lòng kiểm tra đơn và giao dịch hiện có.");

                var pending = readiness == OrderReadiness.Pending
                    ? await _context.tblMomoPayment.SingleAsync(p => p.IdOrder == id && p.State == MomoPaymentState.Pending)
                    : null;
                if (pending != null)
                {
                    if (!IsMomoPayment(method) || pending.PaymentMethod != ResolvePaymentMethodName(method) ||
                        pending.RedeemPoints != requestedPoints || pending.RedeemPoints != order.PointsRedeemed.GetValueOrDefault() ||
                        pending.RedeemAmount != order.RedeemAmount.GetValueOrDefault() ||
                        !PromotionMoney.MatchesPayment(pending, order))
                        return PaymentError(id, "Đang có giao dịch MoMo chờ xác nhận; cần đối soát trước khi đổi phương thức hoặc số tiền.");
                    payment = pending;
                }
                else
                {
                    if(!IsMomoPayment(method))
                        await RequireBookingAvailabilityAsync(order.Booking.IdBranch!.Value,order.Booking.BookingDate,order.Booking.TimeSlot!,order.IdBooking,order.Booking.IdTable,order.Booking.NumberGuests);
                    if (order.Promotion is { } quote && DateTime.UtcNow >= quote.QuoteExpiresAtUtc)
                        return PaymentError(id, "Báo giá khuyến mãi đã hết hạn. Vui lòng áp dụng lại.");
                    order.PointsRedeemed = 0;
                    order.RedeemAmount = 0;
                    if (requestedPoints > 0)
                    {
                        var preview = await PrepareRedemptionPreviewAsync(order, requestedPoints);
                        if (preview.error != null) return PaymentError(id, preview.error);
                        order.PointsRedeemed = preview.points;
                        order.RedeemAmount = preview.amount;
                    }
                    OrderMoney.AssertInvariant(order, order.tblOrder_detail, _membershipService.RedeemUnitVnd);
                    await new PromotionUsageService(_context, _settlement).ReserveAsync(order);
                    if (IsMomoPayment(method))
                    {
                        PromotionMoney.ConfirmForPayment(order, DateTime.UtcNow);
                        if (order.TotalAmount.GetValueOrDefault() <= 0)
                            return PaymentError(id, "Đơn chưa có tổng tiền hợp lệ.");
                        if (order.PayableAmount == 0)
                        {
                            await _settlement.MarkOrderPaidAsync(order, "Điểm thành viên");
                            await transaction.CommitAsync();
                            HttpContext.Session.Remove("Cart");
                            TempData["SuccessMessage"] = "Bạn đã dùng điểm để thanh toán toàn bộ đơn.";
                            return RedirectToAction(nameof(Success),new{id});
                        }
                        var configurationError = _momoPaymentService.ConfigurationError();
                        if (configurationError != null) return PaymentError(id, configurationError);
                        if (order.PayableAmount < 1000 || order.PayableAmount > 50000000)
                            return PaymentError(id, "Số tiền MoMo phải từ 1.000 đến 50.000.000 đồng.");
                        payment = new tblMomoPayment
                        {
                            IdOrder = id,
                            PartnerCode = _momoPaymentService.PartnerCode,
                            RequestId = Guid.NewGuid().ToString("N"),
                            MomoOrderId = $"{id}-{Guid.NewGuid():N}",
                            OrderInfo = $"Thanh toán MoMo cho đơn #{id}",
                            ExtraData = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { orderId = id }))),
                            Amount = order.PayableAmount,
                            OrderTotal = order.TotalAmount!.Value,
                            RedeemPoints = order.PointsRedeemed.GetValueOrDefault(),
                            RedeemAmount = order.RedeemAmount.GetValueOrDefault(),
                            PaymentMethod = ResolvePaymentMethodName(method)
                        };
                        _context.tblMomoPayment.Add(payment);
                    }
                    order.PaymentMethod = ResolvePaymentMethodName(method);
                    // Never reset PaymentTime or rewind booking status to pending.
                    await _context.SaveChangesAsync();
                }
                if(payment==null)await BookingCheckoutLifecycle.CompleteAsync(_context,order.Booking,order,_membershipService.RedeemUnitVnd);
                await transaction.CommitAsync();
                if (payment == null)
                {
                    HttpContext.Session.Remove("Cart");
                    TempData["SuccessMessage"] = "Đặt bàn thành công! Bạn sẽ thanh toán tại nhà hàng.";
                    return RedirectToAction(nameof(BookingConfirmation),new{id=order.IdBooking});
                }
            }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException) { return PaymentError(id, ex.Message); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.Data.Common.DbException || ex is DbUpdateException)
            {
                _logger.LogWarning("Không thể chuẩn bị thanh toán đơn {OrderId}: {Reason} ({Type}).", id,
                    ex is OrderValueException ? ex.Message : "Lỗi giao dịch cơ sở dữ liệu", ex.GetType().Name);
                return PaymentError(id, "Không thể chuẩn bị giao dịch. Vui lòng thử lại hoặc liên hệ nhà hàng để đối soát.");
            }

            // Persist request identifiers BEFORE the network call; never hold SQL locks across HTTP.
            if (!string.IsNullOrWhiteSpace(payment.PayUrl)) return Redirect(payment.PayUrl);
            var result = await _momoPaymentService.CreatePaymentAsync(new MomoPaymentRequest
            {
                RequestId = payment.RequestId,
                OrderId = payment.MomoOrderId,
                Amount = payment.Amount,
                OrderInfo = payment.OrderInfo,
                ExtraData = payment.ExtraData,
                ReturnUrl = BuildAbsoluteUrl(nameof(MomoReturn)) ?? string.Empty,
                NotifyUrl = BuildAbsoluteUrl(nameof(MomoNotify)) ?? string.Empty
            });
            await _settlement.RecordCreationResultAsync(payment.Id, result);
            if (!result.Success || string.IsNullOrWhiteSpace(result.PayUrl))
                return PaymentError(id, result.Message ?? "Không tạo được liên kết MoMo. Yêu cầu vẫn được giữ để đối soát.");
            return Redirect(result.PayUrl);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReconcilePayment(int id)
        {
            if (!await OrderAccess.CanAccessAsync(_context, User, HttpContext.Session, id)) return NotFound();
            if (!await _settlement.PaymentStoreAvailableAsync()) return PaymentError(id, "Chưa có kho giao dịch MoMo.");
            var attempts = _context.tblMomoPayment.AsNoTracking().Where(p => p.IdOrder == id);
            var unresolved = await attempts.Where(p => p.State != MomoPaymentState.Failed || p.TransId.HasValue)
                .Take(2).ToListAsync();
            if (unresolved.Count > 1)
                return PaymentError(id, "Có nhiều giao dịch cần đối soát. Không thanh toán thêm.");
            var payment = unresolved.SingleOrDefault() ?? await attempts.OrderByDescending(p => p.Id).FirstOrDefaultAsync();
            if (payment == null) return PaymentError(id, "Không tìm thấy yêu cầu thanh toán MoMo.");
            try
            {
                if (!await _settlement.ReconcileAsync(payment.Id))
                    return PaymentError(id, "Chưa xác định được kết quả MoMo. Không thanh toán thêm; vui lòng thử kiểm tra lại hoặc liên hệ nhà hàng.");
                payment = await _context.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == payment.Id);
                if (payment.State == MomoPaymentState.Succeeded)
                {
                    TempData["SuccessMessage"] = "Thanh toán MoMo đã được đối soát và xác nhận.";
                    return RedirectToAction(nameof(Success),new{id});
                }
                return PaymentError(id, payment.State == MomoPaymentState.Failed
                    ? "MoMo xác nhận giao dịch thất bại. Bạn có thể chọn phương thức khác."
                    : payment.State == MomoPaymentState.NeedsReview
                        ? "MoMo đã xác nhận thu tiền; nhà hàng cần đối soát điểm hoặc nội dung đơn. Không thanh toán thêm."
                        : "Giao dịch vẫn đang chờ MoMo xử lý. Không thanh toán thêm.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
            {
                _logger.LogWarning("Chưa thể đối soát giao dịch {PaymentId} ({Type}).", payment.Id, ex.GetType().Name);
                return PaymentError(id, "Chưa thể hoàn tất đối soát. Vui lòng thử kiểm tra lại; không thanh toán thêm.");
            }
        }

        private IActionResult PaymentError(int id, string message)
        {
            TempData["PaymentError"] = message;
            return RedirectToAction(nameof(Checkout), new { id });
        }

        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> MomoReturn([FromQuery] MomoCallbackModel callback)
        {
            if (!ModelState.IsValid) return BadRequest();
            var payment = await _settlement.FindVerifiedAsync(callback);
            if (payment == null) return BadRequest("Phản hồi thanh toán không hợp lệ.");
            if (payment.State == MomoPaymentState.Succeeded)
            {
                if (!await _settlement.IsVerifiedPaidAsync(payment.IdOrder))
                    return PaymentError(payment.IdOrder, "Chưa xác minh được thanh toán của đơn. Vui lòng đối soát.");
                // PlaceOrder clears the submitted cart after commit. A Return cannot identify the current cart.
                TempData["SuccessMessage"] = "Thanh toán MoMo đã được xác nhận.";
                return RedirectToAction(nameof(Success),new{id=payment.IdOrder});
            }
            return PaymentError(payment.IdOrder, payment.State == MomoPaymentState.Failed && !payment.TransId.HasValue
                ? "Giao dịch MoMo không thành công. Bạn có thể chọn thanh toán lại."
                : payment.State is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview
                    ? "MoMo đã xác nhận thu tiền; nhà hàng cần đối soát giao dịch. Không thanh toán thêm."
                : "Đang chờ xác nhận thanh toán từ MoMo. Vui lòng kiểm tra lại sau.");
        }

        [AllowAnonymous]
        [HttpPost]
        [IgnoreAntiforgeryToken]
        [RequestSizeLimit(16384)]
        public async Task<IActionResult> MomoNotify()
        {
            MomoCallbackModel? callback;
            try
            {
                callback = await JsonSerializer.DeserializeAsync<MomoCallbackModel>(Request.Body,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException) { return BadRequest(); }
            if (callback == null || !_momoPaymentService.ValidateCallback(callback)) return BadRequest();
            try
            {
                return await _settlement.ProcessAsync(callback) ? NoContent() : Conflict();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.Data.Common.DbException || ex is DbUpdateException)
            {
                _logger.LogWarning("Chưa thể ghi nhận IPN MoMo ({Type}); cần gửi lại hoặc đối soát.", ex.GetType().Name);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        // Trang thông báo thành công
        public async Task<IActionResult> Success(int? id)
        {
            if(!id.HasValue||!await OrderAccess.CanAccessAsync(_context,User,HttpContext.Session,id.Value))return RedirectToAction(nameof(Index));
            var order=await _context.tblOrder.Include(o=>o.Booking).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==id);
            if(order.Booking==null)return NotFound();
            var proof=(await BookingFinancialEvidence.ReadAsync(_context,_settlement,order.Booking,[order]))[order.IdOrder];
            if(BookingOrderGuards.GetOrderReadiness(proof)!=OrderReadiness.Paid)return RedirectToAction(nameof(Checkout),new{id});
            ViewBag.SuccessMessage="Khoản thanh toán đã được xác minh. Nhà hàng tiếp nhận yêu cầu và sẽ xác nhận xếp bàn riêng.";
            ViewBag.BookingId=order.IdBooking;
            return View();
        }

        // Preview becomes a frozen snapshot before a provider receipt is created; points
        // are spent only by the existing settlement, never by the draft GET/JS preview.
        private async Task<bool> PrepareVnpayRedemptionAsync(int orderId,int requestedPoints)
        {
            if(requestedPoints<0)throw new OrderValueException("Số điểm không hợp lệ.");
            await using var tx=await PaymentTransaction.BeginAsync(_context);
            var bookingId=await _context.tblOrder.Where(o=>o.IdOrder==orderId).Select(o=>o.IdBooking).SingleAsync()
                ??throw new OrderValueException("Không tìm thấy đặt bàn của đơn.");
            await PaymentTransaction.LockBookingAsync(_context,bookingId);
            await PaymentTransaction.LockOrderAsync(_context,orderId);
            var order=await _context.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Customer)
                .Include(o=>o.Booking).ThenInclude(b=>b.Branch).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
            await _context.Entry(order).ReloadAsync();await _context.Entry(order.Booking).ReloadAsync();
            if(requestedPoints==order.PointsRedeemed.GetValueOrDefault())return false;
            if(order.PaymentTime.HasValue||order.TotalCost.HasValue||MomoSettlementService.IsClosed(order)||
                order.Booking.Branch?.IsActive!=true||!BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(order.Booking))||
                order.Booking.PrePayment.GetValueOrDefault()!=0||order.Booking.IdCustomer!=order.IdCustomer||
                await PaymentLedgerStore.IsLedgerAsync(_context,orderId)||await _context.tblMomoPayment.AnyAsync(p=>p.IdOrder==orderId)||
                await _context.tblPointHistory.AnyAsync(p=>p.ReferenceId==orderId)||await TenderStore.HasObligationAsync(_context,orderId))
                throw new OrderValueException("Điểm đã được chốt theo lịch sử thanh toán; không thể thay đổi snapshot. Vui lòng dùng số điểm đã chốt.");
            if(order.IdCustomer is not int customerId)throw new OrderValueException("Chưa xác minh khách hàng để quy đổi điểm.");
            await PaymentTransaction.LockCardAsync(_context,customerId);
            var preview=requestedPoints==0?(points:0,amount:0,error:(string?)null):await PrepareRedemptionPreviewAsync(order,requestedPoints);
            if(preview.error!=null||preview.points!=requestedPoints)throw new OrderValueException(preview.error??"Số điểm khả dụng đã thay đổi.");
            order.PointsRedeemed=preview.points;order.RedeemAmount=preview.amount;
            OrderMoney.AssertInvariant(order,order.tblOrder_detail,_membershipService.RedeemUnitVnd);
            if(order.PayableAmount==0)
            {
                await _settlement.MarkOrderPaidAsync(order,"Điểm thành viên");
                await tx.CommitAsync();return true;
            }
            await _context.SaveChangesAsync();await tx.CommitAsync();return false;
        }

        private static int ComboTotal(IEnumerable<CartItem> cart) => OrderMoney.Sum(cart.Where(c=>c.IdCombo.HasValue).Select(c=>OrderMoney.Line(c.Quantity,c.Price)));

        private List<CartItem> ReadValidCart()
        {
            List<CartItem> cart;
            try { cart = HttpContext.Session.GetObjectFromJson<List<CartItem>>("Cart") ?? new(); }
            catch (Newtonsoft.Json.JsonException) { throw new OrderValueException("Dữ liệu giỏ hàng không hợp lệ."); }
            OrderMoney.CartTotal(cart);
            return cart;
        }

        private async Task<MembershipCheckoutViewModel> BuildMembershipInfoAsync(tblOrder order)
        {
            var model = new MembershipCheckoutViewModel
            {
                EarnUnit = _membershipService.EarnUnitVnd,
                RedeemUnit = _membershipService.RedeemUnitVnd,
                PayableAmount = 0,
                CurrentRedeemPoints = order.PointsRedeemed ?? 0,
                RedeemAmount = order.RedeemAmount ?? 0
            };

            try { model.PayableAmount = order.PayableAmount; }
            catch (OrderValueException) { model.Message = "Dữ liệu tiền cần kiểm tra."; }
            var customer = order.Booking?.Customer;
            if (customer == null)
            {
                model.Message = "Không tìm thấy thông tin khách hàng để hiển thị ưu đãi thành viên.";
                return model;
            }

            var card = await _membershipService.GetCardByCustomerIdAsync(customer.IdCustomer, cancellationToken: default);
            if (card == null)
            {
                model.Message = "Đăng nhập và kích hoạt thẻ thành viên để tích lũy & dùng điểm.";
                return model;
            }

            model.IsMember = true;
            model.Status = card.Status;
            model.CardNumber = card.CardNumber;
            model.AvailablePoints = card.Points;
            model.CanRedeem = string.Equals(card.Status, "Active", StringComparison.OrdinalIgnoreCase);
            var baseAmount = order.AmountAfterPromotion;
            model.MaxRedeemPoints = model.CanRedeem
                ? Math.Min(card.Points, _membershipService.ConvertAmountToPoints(baseAmount))
                : 0;

            if (!model.CanRedeem)
            {
                model.Message = "Thẻ thành viên đang tạm khóa, vui lòng liên hệ lễ tân để kích hoạt lại.";
            }
            else if (model.AvailablePoints <= 0)
            {
                model.Message = "Bạn chưa có điểm thưởng để sử dụng.";
            }

            return model;
        }

        private async Task<(int points, int amount, string? error)> PrepareRedemptionPreviewAsync(tblOrder order, int requestedPoints)
        {
            if (requestedPoints <= 0)
            {
                return (0, 0, "Số điểm yêu cầu không hợp lệ.");
            }

            var customer = order.Booking?.Customer;
            if (customer == null)
            {
                return (0, 0, "Không tìm thấy khách hàng để tính điểm.");
            }

            // ConfirmPayment has already locked this card before reading financial evidence.
            var card = await _context.tblMembershipCard.AsNoTracking()
                .FirstOrDefaultAsync(c => c.IdCustomer == customer.IdCustomer);
            if (card == null)
            {
                return (0, 0, "Bạn chưa có thẻ thành viên để sử dụng điểm.");
            }

            if (!string.Equals(card.Status, "Active", StringComparison.OrdinalIgnoreCase))
            {
                return (0, 0, "Thẻ thành viên đang tạm khóa, không thể sử dụng điểm.");
            }

            var baseAmount = order.AmountAfterPromotion;
            var maxByAmount = _membershipService.ConvertAmountToPoints(baseAmount);
            var sanitizedPoints = Math.Min(Math.Min(requestedPoints, card.Points), maxByAmount);
            if (sanitizedPoints <= 0)
            {
                return (0, 0, "Số điểm yêu cầu vượt quá giới hạn cho phép.");
            }

            var redeemAmount = _membershipService.ConvertPointsToAmount(sanitizedPoints);
            if (redeemAmount <= 0)
            {
                return (0, 0, "Số điểm chưa đủ để quy đổi thành tiền.");
            }

            redeemAmount = Math.Min(redeemAmount, baseAmount);
            return (sanitizedPoints, redeemAmount, null);
        }

        private string? BuildAbsoluteUrl(string actionName)
        {
            var host = Request.Host.HasValue ? Request.Host.Value : null;
            return Url.Action(actionName, "Cart", values: null, protocol: Request.Scheme, host: host);
        }

        private static string? NormalizeEmail(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            try
            {
                var address = new MailAddress(value.Trim());
                return address.Address;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsMomoPayment(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return false;
            }

            return code.Equals("MOMO", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("MOMO_", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolvePaymentMethodName(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return "Thanh toán tại nhà hàng";
            }

            return code.ToUpperInvariant() switch
            {
                "MOMO" or "MOMO_WALLET" => "Ví MoMo",
                "MOMO_ATM" => "Thẻ ATM nội địa (qua MoMo)",
                "MOMO_CARD" => "Visa/Master/JCB (qua MoMo)",
                "BANK_TRANSFER" => "Chuyển khoản ngân hàng",
                _ => "Thanh toán tại nhà hàng"
            };
        }
    }
}
