using KD_Restaurant.Utilities;

namespace KD_Restaurant.Security;

// Existing module keys remain View gates. Mutations require a separate, explicit grant.
public static class PermissionCatalog
{
    public static readonly IReadOnlyDictionary<string, string> Modules = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Home"] = PermissionKeys.Dashboard, ["Menu"] = PermissionKeys.MenuStructure,
        ["Combo"] = PermissionKeys.MenuCatalog, ["MenuItem"] = PermissionKeys.MenuCatalog, ["MenuCategory"] = PermissionKeys.MenuCatalog,
        ["MenuReview"] = PermissionKeys.MenuReviewManagement, ["Contact"] = PermissionKeys.ContactManagement,
        ["Bookings"] = PermissionKeys.BookingManagement, ["Book"] = PermissionKeys.OrderManagement,
        ["MomoPayments"] = PermissionKeys.OrderManagement, ["Tables"] = PermissionKeys.TableManagement,
        ["Customer"] = PermissionKeys.CustomerManagement, ["Employee"] = PermissionKeys.EmployeeManagement,
        ["Role"] = PermissionKeys.RoleManagement, ["Branch"] = PermissionKeys.BranchManagement,
        ["UserBranch"] = PermissionKeys.EmployeeManagement,
        ["Slider"] = PermissionKeys.SliderManagement, ["RestaurantInfo"] = PermissionKeys.RestaurantSettings,
        ["Promotion"] = PermissionKeys.PromotionManagement, ["PaymentDesk"] = PermissionKeys.BookingManagement,
        ["PaymentLedger"] = PermissionKeys.BookingManagement,
        ["VnpayTransactions"] = PermissionKeys.BookingManagement,
        ["BookingWorkflow"] = PermissionKeys.BookingManagement
        ,["Delivery"] = PermissionKeys.BookingManagement
    };
    public static readonly string[] Actions = ["create", "edit", "delete", "confirm", "cancel", "settle", "void", "finish", "reconcile", "invoice", "promote", "export", "adjust", "refund"];
    private static readonly IReadOnlyDictionary<string, string> Operations = new Dictionary<string, string>
    {
        [PermissionKeys.Dashboard] = "export", [PermissionKeys.MenuStructure] = "create edit delete",
        [PermissionKeys.MenuCatalog] = "create edit delete", [PermissionKeys.MenuReviewManagement] = "edit delete",
        [PermissionKeys.ContactManagement] = "edit delete", [PermissionKeys.BookingManagement] = "create edit confirm cancel settle void finish invoice promote adjust reconcile refund",
        [PermissionKeys.OrderManagement] = "create reconcile", [PermissionKeys.TableManagement] = "create edit",
        [PermissionKeys.CustomerManagement] = "create edit", [PermissionKeys.EmployeeManagement] = "create edit assign",
        [PermissionKeys.RoleManagement] = "edit", [PermissionKeys.BranchManagement] = "create edit delete",
        [PermissionKeys.SliderManagement] = "create edit delete", [PermissionKeys.RestaurantSettings] = "edit",
        [PermissionKeys.PromotionManagement] = "create edit delete"
    };
    public static IEnumerable<string> Keys => Operations.SelectMany(m => new[] { m.Key }.Concat(m.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a => m.Key + "." + a)));
    public static bool Known(string key) => Keys.Contains(key, StringComparer.Ordinal);
    public static bool GlobalOnly(string controller) => controller is "Combo" or "Role" or "Employee" or "UserBranch" or "Customer" or "Contact" or "Menu" or "MenuItem" or "MenuCategory" or "MenuReview" or "Slider" or "RestaurantInfo" or "Promotion";
    // Shared catalog/content is global data, not an implicit Admin-only permission.
    public static bool RestrictedAdministration(string controller) => controller is "Role" or "Employee";
    public static bool ConfigurableForRole(string role, string key) =>
        key != PermissionKeys.BranchManagement + ".create" && RoleAllowsPermission(role, key);
    // A grant is necessary, but cannot exceed the business role's capability ceiling.
    // These rules grant nothing by themselves and are shared by endpoint and UI checks.
    public static bool RoleAllows(string role, string controller, string action)
    {
        if (controller == "MenuItem" && action == "Featured" && role != RoleNames.Admin) return false;
        var key = Required(controller, action);
        return key != null && RoleAllowsPermission(role, key);
    }
    public static bool RoleAllowsPermission(string role, string key)
    {
        if(key==PermissionKeys.BookingManagement+".refund")return role==RoleNames.Admin;
        if(key==PermissionKeys.BookingManagement+".reconcile")return role is RoleNames.Admin or RoleNames.Manager;
        if (!RoleNames.IsEmployee(role)) return false;
        if (key == PermissionKeys.RoleManagement || key.StartsWith(PermissionKeys.RoleManagement + ".", StringComparison.Ordinal) ||
            key == PermissionKeys.EmployeeManagement+".create" || key == PermissionKeys.EmployeeManagement+".edit") return role == RoleNames.Admin;
        if (key == PermissionKeys.EmployeeManagement+".assign") return role is RoleNames.Admin or RoleNames.Manager;
        if (key.StartsWith(PermissionKeys.BranchManagement + ".", StringComparison.Ordinal) ||
            key.StartsWith(PermissionKeys.PromotionManagement + ".", StringComparison.Ordinal) || key == PermissionKeys.OrderManagement + ".reconcile")
            return role is RoleNames.Admin or RoleNames.Manager;
        return true;
    }
    public static string? Required(string controller, string action)
    {
        if (!Modules.TryGetValue(controller, out var module)) return null;
        if (controller=="MenuItem" && action=="Featured") return module+".edit";
        if(controller=="Combo"&&action=="Save")return module; // Save authorizes Create/Edit using the server-validated target.
        if(controller=="Delivery")return action switch{"Index" or "Details"=>module,"Settings"=>PermissionKeys.BranchManagement+".edit","Transition"=>module,"Collect"=>module+".settle","Invoice"=>module+".invoice",_=>null};
        if(controller=="VnpayTransactions")return action switch{"Index" or "Details"=>module,"Query"=>module+".reconcile","Refund"=>module+".refund",_=>null};
        if(controller=="BookingWorkflow")return action switch{"Index"=>module,"RetryEmail"=>module+".confirm","ProcessRefund"=>module+".adjust",_=>null};
        if (controller == "Bookings" && action == "CancelInternalTestOrder3043") return module + ".cancel";
        if (controller == "PaymentDesk") return action switch { "Index" or "Collect" or "Resolve" => module + ".settle", "Adjust" => module + ".adjust", _ => null };
        if(controller=="PaymentLedger")return action switch{"Index" or "Confirm" or "Vnpay" or "VnpayQr"=>module+".settle","VnpayQuery"=>module+".reconcile","Adjust"=>module+".adjust",_=>null};
        if (controller == "Bookings" && action is "Counter" or "CounterQuote") return module + ".create";
        if (controller == "Home" && action == "Export") return module + ".export";
        if (controller == "UserBranch" && action == "Edit") return module + ".assign";
        if (controller == "Tables" && action is "CreateType") return module + ".create";
        if (controller == "Tables" && action is "EditArea" or "DeleteArea" or "EditType" or "DeleteType" or "Delete") return module + ".edit";
        var operation = action switch
        {
            "Index" or "History" or "Details" or "AvailableTables" or "CurrentOrder" => null,
            "Create" or "CreateArea" or "CreateWalkIn" or "CreateAdditionalOrder" => "create",
            "Edit" or "Update" or "ToggleStatus" or "ToggleRead" or "IsActive" or "UpdateStatus" or "Save" or "AddMenuItem" or "UpdateOrderItem" => "edit",
            "Delete" => "delete", "AssignTable" or "CheckIn" => "confirm", "Cancel" => "cancel",
            "SettleOrder" or "CompleteOrder" => "settle", "VoidOrder" => "void", "FinishBooking" => "finish",
            "Reconcile" => "reconcile", "Invoice" => "invoice", "ApplyPromotion" => "promote", _ => "UNKNOWN"
        };
        return operation == "UNKNOWN" ? null : operation == null ? module : module + "." + operation;
    }
}
