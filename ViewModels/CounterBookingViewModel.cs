using KD_Restaurant.Models;
namespace KD_Restaurant.ViewModels;
public sealed class CounterBookingViewModel : BookingCreateRequest
{
    public List<tblBranch> Branches { get; set; } = [];
    public List<tblCustomer> Customers { get; set; } = [];
    public List<tblMenuItem> Menu { get; set; } = [];
    public List<tblTable> Tables { get; set; } = [];
}
