using KD_Restaurant.Models;
using KD_Restaurant.Utilities;

namespace KD_Restaurant.Services;

// Guest customer profiles remain valid. A linked account must have the actual Customer role.
// Current schema has one Role FK per account; unknown, missing and internal roles fail closed.
public static class CustomerDirectory
{
    public static IQueryable<tblCustomer> Query(KDContext db) => db.tblCustomer.Where(c =>
        !c.IdUser.HasValue || c.User != null && c.User.Role != null && c.User.Role.RoleName == RoleNames.Customer);
}
