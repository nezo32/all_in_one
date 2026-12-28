using System;
using System.Reflection;

namespace AllInOne.Mod.Logistics;

// Interop exposes the game's serialized fields as properties. Resolve the entire
// contract first so that a changed build cannot leave half the hooks installed.
internal sealed class LimitBindings
{
    public readonly PropertyInfo CartLimit, BoxLimit, ItemCount, Quantity, NetworkCart;
    public readonly MethodInfo Products, Add, Buy, BuyNetwork, Request, Response,
        Maxed, Passive, Excess, Incoming, Capacity, CartId, Clean, Debit, DebitRequest, Delivery;
    public readonly int Product;
    private readonly PropertyInfo hasStreet, street, count;
    private readonly MethodInfo boxes;

    public LimitBindings(Assembly game)
    {
        Type Require(string name) => game.GetType(name, throwOnError: true)!;
        var cart = Require("MarketShoppingCart");
        var network = Require("NetworkMarketShoppingCart");
        var limiter = Require("NetworkLimiter");
        var storage = Require("StorageStreet");
        var item = Require("ItemQuantity");
        var sale = Require("SalesType");
        if (!sale.IsEnum || Enum.GetUnderlyingType(sale) != typeof(int))
            throw new TypeLoadException("Expected SalesType : Int32.");
        Product = (int)Enum.Parse(sale, "PRODUCT");
        CartLimit = Property(cart, "m_MaxItemCount", typeof(int), writable: true);
        BoxLimit = Property(limiter, "m_MaxProductBoxCount", typeof(int), writable: true);
        ItemCount = Property(cart, "ItemCountInCart", typeof(int));
        Quantity = Property(item, "FirstItemCount", typeof(int));
        Products = Method(cart, "GetAllProductBoxCountInCart", typeof(int));
        Add = Method(cart, "TryAddProduct", typeof(bool), item, sale);
        Buy = Method(cart, "Purchase", typeof(void), typeof(bool));
        BuyNetwork = Method(cart, "PurchaseNetwork", typeof(void), typeof(bool));
        NetworkCart = Property(network, "MarketShoppingCart", cart);
        Request = Method(network, "Purchase_Request", typeof(void), typeof(bool));
        Response = Method(network, "Purchase_Response", typeof(void), typeof(bool));
        CartId = Method(cart, "GetInstanceID", typeof(int));
        Clean = Method(cart, "CleanCart", typeof(void));
        var transition = Require("MoneyManager+TransitionType");
        Debit = Method(Require("MoneyManager"), "MoneyTransition", typeof(void),
            typeof(float), transition, typeof(bool));
        DebitRequest = Method(Require("__Project__.Scripts.Multiplayer.NetworkMoneyManager"),
            "OnMoneyTransition_MasterRequest", typeof(void), typeof(float), transition, typeof(bool));
        Delivery = Method(Require("DeliveryManager"), "Delivery", typeof(void), Require("CartData"));
        Maxed = Method(cart, "CartMaxed", typeof(bool), typeof(bool));
        Passive = Method(cart, "CartMaxedPassive", typeof(bool), typeof(bool));
        Excess = Method(cart, "get_ExcessItemsCount", typeof(int));

        const string check = "IsEnoughSpaceToAddBox_ProductBoxBox";
        Incoming = Method(limiter, check, typeof(bool), typeof(int));
        Capacity = Method(limiter, check, typeof(bool), typeof(int).MakeByRefType());
        if (!Capacity.GetParameters()[0].IsOut)
            throw new MissingMethodException(limiter.FullName, check + "(out int)");
        hasStreet = Property(storage, "HasInstance", typeof(bool), singleton: true);
        street = Property(storage, "Instance", storage, singleton: true);
        boxes = Method(storage, "GetAllBoxesFromStreet", null);
        var list = boxes.ReturnType;
        if (list.Name != "List`1" || list.GetGenericArguments()[0] != Require("Box"))
            throw new TypeLoadException("Expected StorageStreet.GetAllBoxesFromStreet() -> List<Box>.");
        count = Property(list, "Count", typeof(int));
    }

    public int? StreetCount(bool includeUnregistered)
    {
        if (!(bool)hasStreet.GetValue(null)!) return null;
        var instance = street.GetValue(null);
        if (instance == null) return null;
        var current = boxes.Invoke(instance, null);
        if (current == null) return null;
        int registered = (int)count.GetValue(current)!;
        return includeUnregistered ? StreetOccupancy.Count(registered) : registered;
    }

    private static PropertyInfo Property(Type type, string name, Type expected,
        bool writable = false, bool singleton = false)
    {
        var scope = singleton ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance;
        var property = type.GetProperty(name, scope | BindingFlags.Public | BindingFlags.NonPublic);
        if (property == null || property.PropertyType != expected || property.GetMethod == null ||
            property.GetIndexParameters().Length != 0 || (writable && property.SetMethod == null))
            throw new MissingMemberException(type.FullName, name);
        return property;
    }

    private static MethodInfo Method(Type type, string name, Type? result, params Type[] parameters)
    {
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding,
            null, parameters, null);
        if (method == null || (result != null && method.ReturnType != result))
            throw new MissingMethodException(type.FullName, name);
        return method;
    }
}
