using System.Collections.Generic;
using System.Linq;

namespace KD_Restaurant.Utilities
{
    public static class PermissionKeys
    {
        public const string PromotionManagement = "promotion.manage";
        public const string Dashboard = "dashboard.view";
        public const string MenuStructure = "menu.structure";
        public const string MenuCatalog = "menu.catalog";
        public const string MenuReviewManagement = "menu.review";
        public const string ContactManagement = "contact.manage";
        public const string BookingManagement = "booking.manage";
        public const string OrderManagement = "order.manage";
        public const string TableManagement = "table.manage";
        public const string SliderManagement = "slider.manage";
        public const string CustomerManagement = "customer.manage";
        public const string EmployeeManagement = "employee.manage";
        public const string RoleManagement = "role.manage";
        public const string BranchManagement = "branch.manage";
        public const string RestaurantSettings = "restaurant.settings";

        public static readonly IReadOnlyList<string> Legacy = new[]
        {
            Dashboard,
            MenuStructure,
            MenuCatalog,
            MenuReviewManagement,
            ContactManagement,
            BookingManagement,
            OrderManagement,
            TableManagement,
            SliderManagement,
            CustomerManagement,
            EmployeeManagement,
            RoleManagement,
            BranchManagement,
            RestaurantSettings
        };

        public static IReadOnlyList<string> All => KD_Restaurant.Security.PermissionCatalog.Keys.ToArray();

        public static string Label(string key)
        {
            if (DisplayNames.TryGetValue(key, out var label)) return label + " · Xem";
            var split = key.LastIndexOf('.');
            var module = split > 0 ? key[..split] : key;
            var action = split > 0 ? key[(split + 1)..] : key;
            if (action == "export" && DisplayNames.TryGetValue(module, out var reportName)) return reportName + " · Xuất báo cáo";
            var verb = action switch { "adjust" => "Điều chỉnh phương thức kế toán", "assign" => "Phân công chi nhánh", "create" => "Thêm", "edit" => "Sửa / bật tắt", "delete" => "Xóa", "confirm" => "Xếp bàn / check-in", "cancel" => "Hủy", "settle" => "Thanh toán", "void" => "Void Order", "finish" => "Kết thúc", "reconcile" => "Đối soát", "invoice" => "Hóa đơn", "promote" => "Áp dụng khuyến mãi", _ => action };
            return (DisplayNames.TryGetValue(module, out var name) ? name : module) + " · " + verb;
        }

        public static readonly IReadOnlyDictionary<string, string> DisplayNames = new Dictionary<string, string>
        {
            [PromotionManagement] = "Khuyến mãi",
            [Dashboard] = "Bảng điều khiển",
            [MenuStructure] = "Menu điều hướng",
            [MenuCatalog] = "Món ăn & danh mục",
            [MenuReviewManagement] = "Đánh giá món ăn",
            [ContactManagement] = "Liên hệ khách hàng",
            [BookingManagement] = "Quản lý đặt bàn",
            [OrderManagement] = "Quản lý hoá đơn",
            [TableManagement] = "Quản lý bàn",
            [SliderManagement] = "Slider & media",
            [CustomerManagement] = "Khách hàng",
            [EmployeeManagement] = "Nhân viên",
            [RoleManagement] = "Phân quyền",
            [BranchManagement] = "Cơ sở nhà hàng",
            [RestaurantSettings] = "Thông tin nhà hàng"
        };
    }
}
