using System.Data;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

// Database locks, not process-local locks: also protects multiple application instances.
public static class PaymentTransaction
{
    public static Task<IDbContextTransaction> BeginAsync(KDContext context) =>
        context.Database.BeginTransactionAsync(IsolationLevel.Serializable);

    internal static async Task LockBookingAsync(KDContext context, int bookingId)
    {
        if (context.Database.IsSqlServer())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdBooking] FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK) WHERE [IdBooking] = {bookingId}");
    }

    internal static async Task LockBookingOrdersAsync(KDContext context, int bookingId)
    {
        if (context.Database.IsSqlServer())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdOrder] FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK) WHERE [IdBooking] = {bookingId} ORDER BY [IdOrder]");
    }

    internal static async Task LockTableAsync(KDContext context, int tableId)
    {
        if (context.Database.IsSqlServer())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdTable] FROM [tblTables] WITH (UPDLOCK, HOLDLOCK) WHERE [IdTable] = {tableId}");
    }

    internal static async Task LockOrderForBookingAsync(KDContext context, int bookingId, int orderId)
    {
        if (context.Database.IsSqlServer())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdOrder] FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK) WHERE [IdOrder] = {orderId} AND [IdBooking] = {bookingId}");
    }

    public static async Task LockOrderAsync(KDContext context, int orderId)
    {
        if (context.Database.IsSqlServer())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdOrder] FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK) WHERE [IdOrder] = {orderId}");
    }

    public static async Task LockCardAsync(KDContext context, int customerId, CancellationToken token = default)
    {
        if (context.Database.IsSqlServer())
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdCard] FROM [tblMembershipCard] WITH (UPDLOCK, HOLDLOCK) WHERE [IdCustomer] = {customerId}", token);
    }
}
