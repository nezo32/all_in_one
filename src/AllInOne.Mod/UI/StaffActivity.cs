using AllInOne.Core.Employees;
using AllInOne.Mod.Staff;

namespace AllInOne.Mod.UI;

internal sealed partial class ShopPanel
{
    static partial void ReadActivity(EmployeeRole role, ref string? status) =>
        status = StaffController.Activity(role);
}
