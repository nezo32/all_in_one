using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace AllInOne.Mod.Logistics;

// Compare what the guest confirmed, without retaining native objects or
// sending a variable-sized list over Photon. This is not a cart generation:
// rebuilding the very same contents produces the very same fingerprint.
internal static class CheckoutRpcCart
{
    public const int Size = 32;

    public static byte[]? Capture(MarketShoppingCart cart)
    {
        var data = cart.CartData;
        int total = cart.ItemCountInCart, boxes = cart.GetAllProductBoxCountInCart();
        if (data == null || total <= 0 || boxes < 0 || boxes > total) return null;

        var groups = new[] { data.ProductInCarts, data.FurnituresInCarts, data.BucketsInCarts, data.FloorBoxesInCarts };
        var lines = new List<(int Group, int First, int Id, int Quantity)>();
        for (int group = 0; group < groups.Length; ++group)
        {
            var rows = groups[group];
            if (rows == null) continue; // Unused categories can be absent.
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (row?.Products is not { Count: > 0 } products) return null;
                // Native Purchase uses FirstItemID. Preserve its identity even
                // when the remaining dictionary entries arrive in another order.
                int first = row.FirstItemID;
                if (!products.TryGetValue(first, out int count) || count <= 0 || count != row.FirstItemCount) return null;
                if (products.Count == 1)
                {
                    lines.Add((group, first, first, count));
                    continue;
                }
                foreach (var pair in products)
                {
                    if (pair.Value <= 0) return null;
                    lines.Add((group, first, pair.Key, pair.Value));
                }
            }
        }
        if (lines.Count == 0) return null;

        lines.Sort();
        var bytes = new byte[checked(8 + 16 * lines.Count)];
        int offset = 0;
        void Write(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            offset += 4;
        }
        Write(total);
        Write(boxes);
        foreach (var line in lines)
        {
            Write(line.Group);
            Write(line.First);
            Write(line.Id);
            Write(line.Quantity);
        }
        return SHA256.HashData(bytes);
    }
}
