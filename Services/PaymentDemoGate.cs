using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public sealed class PaymentDemoGate(IConfiguration configuration, IHostEnvironment environment)
{
    public bool Allows(KDContext db)
    {
        if (!(environment.IsDevelopment() || environment.IsEnvironment("Demo")) || !configuration.GetValue<bool>("PaymentDemo:Enabled")) return false;
        if (!db.Database.IsRelational()) return environment.IsEnvironment("Demo") && configuration.GetValue<bool>("PaymentDemo:IsolatedFixture");
        var connection = db.Database.GetDbConnection();
        // A Development launch must never turn this application's real database into a demo ledger.
        return db.Database.IsSqlServer() && connection.Database.StartsWith("KD_Demo_Isolated_", StringComparison.Ordinal) &&
            connection.Database == configuration["PaymentDemo:Database"] && connection.DataSource == configuration["PaymentDemo:Server"];
    }
    public TenderState Outcome()
    {
        // Server configuration, never a request result/amount/signature chosen by the browser.
        return configuration["PaymentDemo:Outcome"] switch {
            "Success" => TenderState.Succeeded, "Failure" => TenderState.Failed,
            "Cancel" => TenderState.Cancelled, "Pending" => TenderState.Pending,
            _ => throw new InvalidOperationException("Chưa cấu hình kịch bản ATM TEST phía server.") };
    }
}
