using KD_Restaurant.Models;

namespace KD_Restaurant.Services;

// Query-construction tests can supply an explicit schema contract without opening a database.
// Runtime uses the metadata inspector unless a trusted composition root supplies this interface.
public interface IStatisticsPaymentSchema
{
    bool HasVnpayRefunds(KDContext db) => false;
    bool HasLedger(KDContext db);
    bool HasDemoTenders(KDContext db);
    bool HasVnpay(KDContext db) => false;
}
