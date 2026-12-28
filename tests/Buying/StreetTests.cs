using System.Linq;
using AllInOne.Mod.Logistics;
using AllInOne.Mod.Network;
using Photon.Pun;

internal sealed partial class ControllerTests
{
    public static void RecentStreet()
    {
        try
        {
            foreach (bool native in new[] { false, true })
            {
                PhotonNetwork.InRoom = !native;
                PhotonAuthority.NativeGeneration = native ? () => 1 : null;
                using var test = new ControllerTests();
                var street = StorageStreet.Instance.Street;
                for (int i = 0; i < 49; ++i) street.Add(new(new(700 + i, 3, 10)));
                int? pending = 2;
                int checks = 0;
                StreetOccupancy.Adjust = registered => { ++checks; return registered + pending; };
                test.Tick(0, "Освободите зону выгрузки", zone: 50);
                pending = 1;
                test.Tick(4000, "Освободите зону выгрузки", zone: 50);
                pending = null;
                test.Tick(8000, "Ждёт данных о выгрузке", zone: 50);
                Check(test.moves.Count == 0 && checks == 3);

                // A delivery may arrive on the walk back to the PC.
                pending = 0;
                test.Tick(12000, "Проверяет запасы", zone: 50);
                pending = 2;
                test.Tick(12900, "Освободите зону выгрузки", zone: 50);
                Check(Orders.Count == 0 && Money.Charges == 0 && test.roster.Ledger.Spent == 0);
                pending = 0;
                test.Tick(16900, "Проверяет запасы", zone: 50);
                test.Tick(17800, "Заказ оплачен и доставлен", zone: 50);
                test.Tick(21800, "Запаса достаточно", zone: 50);
                Check(street.Count == 51 && Orders.Single().ProductInCarts.Count == 2 &&
                    Money.Charges == 1 && Money.Money == 96.5f && test.roster.Ledger.Spent == 350);
            }
        }
        finally
        {
            StreetOccupancy.Adjust = null;
            PhotonAuthority.NativeGeneration = null;
            PhotonNetwork.InRoom = true;
        }

        foreach (int? late in new int?[] { 2, null })
        {
            using var test = new ControllerTests();
            var street = StorageStreet.Instance.Street;
            for (int i = 0; i < 49; ++i) street.Add(new(new(700 + i, 3, 10)));
            // One paid loose SKU is already known independently of the zone count.
            InventoryManager.Instance.Boxes.Add(new(900, 1, 10));
            int? pending = 0;
            int checks = 0;
            try
            {
                StreetOccupancy.Adjust = registered => { ++checks; return registered + pending; };
                test.Tick(0, "Проверяет запасы", zone: 50);
                NetworkLimiter.Instance.DuringCheck = () => pending = late;
                test.Tick(900, late == null ? "Ждёт данных о выгрузке" : "Освободите зону выгрузки", zone: 50);
                Check(checks == 3 && Orders.Count == 0 && Money.Charges == 0 && !test.roster.Ledger.Uncertain);

                NetworkLimiter.Instance.Allow = false;
                test.Tick(4900, "Игра отклонила число ящиков");
                NetworkLimiter.Instance.Allow = true;
                // A higher threshold allows the order. Disabling F1b skips even
                // an inconclusive correction. Neither changes the missing SKU.
                int zone = late == null ? 0 : 80;
                test.Tick(8900, "Проверяет запасы", limit: 1, zone: zone);
                test.Tick(9800, "Заказ оплачен и доставлен", limit: 1, zone: zone);
                test.Tick(13800, "Запаса достаточно", limit: 1, zone: zone);
                Check(checks == (zone == 0 ? 3 : 6) && street.Count == 50 &&
                    Orders.Single().ProductInCarts.Single().FirstItemID == 2 &&
                    Money.Charges == 1 && Money.Money == 97.5f && test.roster.Ledger.Spent == 250);
            }
            finally { StreetOccupancy.Adjust = null; }
        }
    }
}
