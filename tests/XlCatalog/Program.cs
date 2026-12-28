using System;
using System.Linq;
using System.Reflection;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using AllInOne.Mod.Racks;
using AllInOne.Mod.UI;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using UnityEngine;
using UnityEngine.InputSystem;

const int id = XlRackSpec.Id;
const string key = "Furniture/" + XlRackModel.PrefabName;
const string stock = "Furniture/Rack7";
int checks = 0;
var hooks = new Harmony();
XlRackCatalog.Install(hooks);

void Check(bool result, string message)
{
    if (!result) throw new InvalidOperationException(message);
    ++checks;
}

void Reset(bool network = false)
{
    XlRackCatalog.Reset();
    PhotonNetwork.IsConnected = network;
    PhotonAuthority.Current.Native = !network;
    PhotonAuthority.IsLocalMaster = true;
    PhotonNetwork.PrefabPool = new();
    Resources.Assets.Clear();
    IDManager.Instance = new();
    CartManager.Instance = new();
    InventoryManager.Instance = new();
    MoneyManager.Instance = new();
    BoxGenerator.Instance = new();
    XlRackRuntime.SessionReady = XlRackPersistence.Ready = XlRackPersistence.Compatible = true;
    XlRackPersistence.ReviewRequired = XlRackPersistence.NeedsSave = false;
    ComputerSurface.Current = null;
    XlRackRuntime.ReplicaReady = false;
    IDManager.Instance.Furnitures.Add(new RackSO { ID = 7, name = "Basic" });
    IDManager.Instance.Furnitures.Add(new RackSO { ID = 9, Cost = 250 });
}

bool Registered() => XlRackCatalog.TryGet(out _, out _, out _);
GameObject NetworkTemplate()
{
    var obj = new GameObject();
    obj.AddComponent<Rack>();
    obj.AddComponent<NetworkRack>();
    obj.AddComponent<PhotonView>();
    return obj;
}
void Elapse(string field) => typeof(XlRackCatalog).GetField(field,
    BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, 0L);
MarketShoppingCart Order()
{
    Reset();
    Check(Registered(), "fresh registration");
    var shop = CartManager.Instance.MarketShoppingCart;
    shop.CartData.FurnituresInCarts.Add(new(id, 1, 400));
    return shop;
}
void Draw()
{
    ++Time.frameCount;
    Elapse("refreshAt");
    XlRackCatalog.Update();
}

Reset();
var list = IDManager.Instance.Furnitures;
var seven = list[0];
var icon = seven.FurnitureIcon;
Check(XlRackCatalog.TryGet(out var xl, out int slots, out var offset) && slots == 2 &&
    offset.x == .795f && xl.Cost == 400 && xl.ID == id, "ID, cost, slots and offset");
Check(Registered() && list.Count == 3 && list[0] == seven && list[1].ID == 9 &&
    seven.FurnitureIcon == icon && xl.FurnitureIcon != icon &&
    xl.FurnitureIcon.texture.Pixels.Count(c => c.a > 0) > 300, "one thumbnail, originals intact");

var viewer = new FurnituresViewer();
hooks.Call("FurnituresViewer.OnEnable.after", viewer);
Draw();
Check(viewer.m_ShelvesSalesItems.Count == 0, "template remains empty");
var normal = new FurnitureSalesItem();
normal.Setup(7, viewer);
viewer.m_ShelvesSalesItems.Add(normal);
Application.systemLanguage = SystemLanguage.Russian;
hooks.Call("FurnituresViewer.SpawnFurnitures.after", viewer);
Draw();
hooks.Call("FurnituresViewer.OnEnable.after", viewer);
hooks.Call("FurnituresViewer.SwitchLayout.after", viewer);
Draw();
var sale = viewer.m_ShelvesSalesItems.Single(row => row.m_ProductId == id);
Check(viewer.Refreshed == 1 && viewer.m_ShelvesSalesItems[0] == normal &&
    sale.m_ProductNameText.text == "Стеллаж XL" && sale.m_ProductIcon.sprite == xl.FurnitureIcon,
    "single row after repeated openings");
var cart = CartManager.Instance.MarketShoppingCart;
var line = new CartItem { m_ProductID = id };
cart.m_CartItems.Add(line);
Draw();
Check(line.m_ProductNameText.text == "Стеллаж XL" && line.m_ItemVisual.sprite == xl.FurnitureIcon,
    "same cart thumbnail and name");
Application.systemLanguage = SystemLanguage.English;
typeof(XlRackUi).GetField("readLocale", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, 0L);
Draw();
Check(line.m_ProductNameText.text == "XL Rack" && sale.m_ProductNameText.text == "XL Rack",
    "relocalize both surfaces");
XlRackPersistence.Ready = false;
Draw();
Check(sale.Action.text == "XL unavailable in this store" && !hooks.Allow("FurnitureSalesItem.AddToCart", sale) &&
    hooks.Allow("FurnitureSalesItem.AddToCart", normal), "no persistence, action visibly blocked for XL only");
Check(sale.Action.enableAutoSizing && sale.Action.textWrappingMode == TMPro.TextWrappingModes.Normal,
    "allow the explanation to wrap");
XlRackPersistence.Ready = true;
Draw();
Check(!sale.Action.enableAutoSizing && sale.Action.textWrappingMode == TMPro.TextWrappingModes.NoWrap &&
    sale.Action.fontSizeMax == 20, "restore original label style");
Check(sale.Action.text == "Add" && hooks.Allow("FurnitureSalesItem.AddToCart", sale) &&
    !hooks.Allow("FurnitureSalesItem.AddToCart", sale), "single activation across input devices");
Check(hooks.Allow("MarketShoppingCart.TryAddProduct", cart, sale.m_ProductQuantity, SalesType.SHELF) &&
    MoneyManager.Instance.Money == 1000, "adding does not debit");
var wrong = new ItemQuantity(id, 1, 200);
Check(!hooks.Allow("MarketShoppingCart.TryAddProduct", cart, wrong, SalesType.SHELF), "stale price");
wrong.ProductPrice.Clear();
Check(hooks.Allow("MarketShoppingCart.TryAddProduct", cart, wrong, SalesType.SHELF), "stock count-only addition");
wrong.ItemProcessData[7] = true;
Check(!hooks.Allow("MarketShoppingCart.TryAddProduct", cart, wrong, SalesType.SHELF), "wrong process flags");
var already = new FurnitureSalesItem();
already.Setup(id, viewer);
viewer.m_ShelvesSalesItems.Add(already);
Draw();
Check(viewer.m_ShelvesSalesItems.Count == 2 && already.gameObject.Destroyed && !normal.gameObject.Destroyed,
    "duplicate is removed, ordinary item remains");
XlRackPersistence.NeedsReload = true;
Draw();
Check(sale.Action.text == "Save and reload the store" && !hooks.Allow("FurnitureSalesItem.AddToCart", sale),
    "explain first native save and reload");
XlRackPersistence.NeedsReload = false;
XlRackPersistence.NeedsSave = true;
Draw();
Check(sale.Action.text == "Save the store to enable XL", "save prerequisite visible");
sale.Setup(9, viewer);
hooks.Call("FurnitureSalesItem.Setup.after", sale);
Check(sale.Action.text == "Add" && sale.gameObject.GetComponent<UnityEngine.UI.Button>().IsInteractable(),
    "new binding clears an old guard");
XlRackCatalog.Reset();
Check(!sale.gameObject.Destroyed && list.Count == 2 && xl.Destroyed && xl.FurnitureIcon.Destroyed,
    "pooled stock row survives unloading, model and icon released");

Reset();
var foreign = new FurnitureSO { ID = id };
IDManager.Instance.Furnitures.Add(foreign);
Check(XlRackCatalog.Foreign(), "recognize pre-existing SKU before first registration");
Check(!Registered() && XlRackCatalog.Foreign() && IDManager.Instance.FurnitureSO(id) == foreign,
    "collision never overwrites another SKU");
Reset();
IDManager.Instance.WrongLookup = true;
Check(!Registered() && IDManager.Instance.Furnitures.Count == 2 && XlRackModel.Built == XlRackModel.Released,
    "lookup failure unwinds registration");
Reset();
IDManager.Instance.Furnitures.Add(new FurnitureSO { ID = 7 });
Check(!Registered(), "duplicate base");
Reset(true);
Check(!Registered(), "no verified network template");
Resources.Assets[stock] = NetworkTemplate();
hooks.Call("DefaultPool.Instantiate.before", PhotonNetwork.PrefabPool, stock);
Check(Registered() && XlRackCatalog.NetworkKey == key &&
    PhotonNetwork.PrefabPool.ResourceCache[key] == IDManager.Instance.FurnitureSO(id).FurniturePrefab, "observe native PUN path");
XlRackCatalog.ChangeSession();
Check(Registered(), "recheck on live room switch");
var other = new GameObject();
PhotonNetwork.PrefabPool.ResourceCache[key] = other;
Check(!Registered() && PhotonNetwork.PrefabPool.ResourceCache[key] == other, "never replace evicted key");
PhotonNetwork.PrefabPool.ResourceCache.Remove(key);
hooks.Call("DefaultPool.Instantiate.before", PhotonNetwork.PrefabPool, key);
Check(Registered(), "late-join lookup restores a validated key");
PhotonNetwork.PrefabPool = new();
Check(Registered() && PhotonNetwork.PrefabPool.ResourceCache.ContainsKey(key), "pool replacement revalidated");
Reset(true);
PhotonNetwork.PrefabPool.ResourceCache.Add(stock, NetworkTemplate());
Check(Registered(), "existing validated cache");
Reset(true);
Resources.Assets[stock] = NetworkTemplate();
XlRackCatalog.PrepareNetwork(key);
Check(Registered(), "host suggests verifiable stock key to a joining peer");
PhotonAuthority.IsLocalMaster = false;
XlRackRuntime.SessionReady = false;
XlRackRuntime.ReplicaReady = true;
Check(hooks.Allow("NetworkMarketShoppingCart.AddProduct_RPC", new Il2CppStructArray<int>(id),
    new Il2CppStructArray<int>(1), new Il2CppStructArray<float>(400), (int)SalesType.SHELF) &&
    !hooks.Allow("NetworkMarketShoppingCart.AddProduct_RPC", new Il2CppStructArray<int>(id),
    new Il2CppStructArray<int>(1), new Il2CppStructArray<float>(2), (int)SalesType.SHELF),
    "replica validates ID and price");
Check(!XlRackCatalog.Keys("Rack7/Rack7", "Rack7", out _, out _) &&
    !XlRackCatalog.Keys("../Rack7", "Rack7", out _, out _) &&
    XlRackCatalog.Keys("Rack7_PUN", "Rack7", out var src, out var dst) && src == "Rack7_PUN" &&
    dst == XlRackModel.PrefabName + "_PUN", "reject ambiguous keys, support suffix");

cart = Order();
var networkCart = new NetworkMarketShoppingCart();
Check(!hooks.Allow("NetworkMarketShoppingCart.Purchase_Request", networkCart) &&
    !hooks.Allow("NetworkMarketShoppingCart.Purchase_Response", networkCart) &&
    !hooks.Allow("NetworkMarketShoppingCart.TryAddProduct_RPC", new Il2CppStructArray<int>(id), (int)SalesType.SHELF),
    "remote request cannot authorize XL");
XlRackCatalog.Reset();
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null) &&
    !hooks.Allow("MarketShoppingCart.TryAddProduct", cart, new ItemQuantity(id, 1, 400), SalesType.SHELF),
    "retained cart after losing registration");
cart = Order();
XlRackRuntime.SessionReady = false;
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null), "room compatibility required");
XlRackRuntime.SessionReady = true;
XlRackPersistence.Compatible = false;
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null), "unprojectable cart rejected");
XlRackPersistence.Compatible = true;
BoxGenerator.Instance.Box.Size = 0;
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null), "wrong box size");
cart = Order();
cart.CartData.FurnituresInCarts[0].ProductPrice[id] = 320;
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null) &&
    cart.CartData.FurnituresInCarts[0].ProductPrice[id] == 400 &&
    !hooks.Allow("MarketShoppingCart.Purchase", cart, null), "price refresh cannot reuse confirmation");
Draw();
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null), "unseen quote still blocked");
cart.m_CartItems.Add(new CartItem { m_ProductID = id });
Draw();
Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null), "allow time to read the new quote");
Elapse("nextBuy");
object?[] repriced = [cart, null];
Check(hooks.Allow("MarketShoppingCart.Purchase", repriced), "fresh confirmation of updated quote");
hooks.Call("MarketShoppingCart.Purchase.finish", cart, repriced[1], null);
cart = Order();
cart.CartData.FurnituresInCarts.Add(new(7, 1, 200));
cart.m_CartItems.Add(new CartItem { m_ProductID = 7, m_TotalPrice = 200 });
cart.m_CartItems.Add(new CartItem { m_ProductID = id });
cart.Amount = 605;
object?[] attempt = [cart, null];
Check(hooks.Allow("MarketShoppingCart.Purchase", attempt) && XlRackCatalog.CheckoutInProgress &&
    !hooks.Allow("MarketShoppingCart.Purchase", cart, null), "mixed cart accepted exactly once");
hooks.Call("MarketShoppingCart.Purchase.finish", cart, attempt[1], null);
Check(!XlRackCatalog.CheckoutInProgress && cart.ItemCountInCart == 2 && MoneyManager.Instance.Money == 1000,
    "native refusal leaves everything editable");
foreach (string scenario in new[] { "success", "missing box", "double debit", "exception", "no clear" })
{
    cart = Order();
    attempt = [cart, null];
    Check(hooks.Allow("MarketShoppingCart.Purchase", attempt), scenario + " begin");
    for (int i = 0; i < (scenario == "double debit" ? 2 : 1); ++i)
    {
        hooks.Call("MoneyManager.MoneyTransition.before", -405f);
        MoneyManager.Instance.Money -= 405;
    }
    hooks.Call("DeliveryManager.Delivery.before", cart.CartData);
    if (scenario != "missing box") InventoryManager.Instance.m_ShelfBoxes.Add(new());
    if (scenario != "no clear") cart.CartData.FurnituresInCarts.Clear();
    hooks.Call("MarketShoppingCart.Purchase.finish", cart, attempt[1],
        scenario == "exception" ? new InvalidOperationException() : null);
    Check(!XlRackCatalog.CheckoutInProgress && XlRackCatalog.RequiresReview == (scenario != "success"),
        scenario + " completion guard");
    Check(!hooks.Allow("MarketShoppingCart.Purchase", cart, null), scenario + " immediate retry");
    if (scenario != "success")
    {
        cart.CartData.FurnituresInCarts.Clear();
        cart.CartData.FurnituresInCarts.Add(new(9, 1, 250));
        Check(hooks.Allow("MarketShoppingCart.Purchase", cart, null), scenario + " ordinary checkout unaffected");
    }
}

cart = Order();
viewer = new FurnituresViewer();
normal = new FurnitureSalesItem();
normal.Setup(7, viewer);
viewer.m_ShelvesSalesItems.Add(normal);
cart.m_CartItems.Add(new CartItem { m_ProductID = id });
var purchaseLabel = cart.m_PurchaseButton.gameObject.AddComponent<TMPro.TMP_Text>();
purchaseLabel.text = "Buy";
XlRackPersistence.ReviewRequired = true;
ComputerSurface.Current = viewer.m_computerRef;
hooks.Call("FurnituresViewer.OnEnable.after", viewer);
Draw();
sale = viewer.m_ShelvesSalesItems.Single(row => row.m_ProductId == id);
Check(sale.Action.text == "Check payment. Remove XL" && purchaseLabel.text == sale.Action.text &&
    !hooks.Allow("MarketShoppingCart.Purchase", cart, null), "retain disputed XL until manual removal");
cart.CartData.FurnituresInCarts.Clear();
cart.m_CartItems.Clear();
cart.CartData.FurnituresInCarts.Add(new(7, 1, 200));
Draw();
Check(purchaseLabel.text == "Buy" && sale.Action.text == "Check balance and delivery" &&
    hooks.Allow("MarketShoppingCart.Purchase", cart, null), "only XL awaits review");
Check(!hooks.Allow("FurnitureSalesItem.AddToCart", sale), "synthetic callback has no consent");

bool Enter(bool release = true)
{
    var enter = Keyboard.current.enterKey;
    if (release) enter.isPressed = false;
    ++Time.frameCount;
    XlRackUi.ReviewTick();
    System.Threading.Thread.Sleep(700);
    ++Time.frameCount;
    enter.wasPressedThisFrame = !enter.isPressed;
    enter.isPressed = true;
    bool allowed = hooks.Allow("FurnitureSalesItem.AddToCart", sale);
    enter.wasPressedThisFrame = false;
    return allowed;
}
Check(!Enter() && !hooks.Allow("FurnitureSalesItem.AddToCart", sale), "first action and double click do not add");
Draw();
Check(sale.Action.text == "Checked, enable XL" && !Enter(release: false) && XlRackPersistence.ReviewRequired,
    "hold cannot confirm");
foreach (float scale in new[] { 0f, 1f })
{
    Time.timeScale = scale;
    EscapeMenuManager.Instance.IsPauseMenuOpened = true;
    Keyboard.current.escapeKey.isPressed = true;
    Draw();
    Keyboard.current.escapeKey.isPressed = false;
    Check(!Enter() && XlRackPersistence.ReviewRequired, $"submit behind Escape at time scale {scale}");
    EscapeMenuManager.Instance.IsPauseMenuOpened = false;
    Time.timeScale = 1;
    Draw();
    Check(sale.Action.text == "Check balance and delivery" && !Enter() && XlRackPersistence.ReviewRequired,
        "resume starts at the first step");
    Draw();
}
ComputerSurface.Current = null;
Draw();
ComputerSurface.Current = viewer.m_computerRef;
Draw();
Check(sale.Action.text == "Check balance and delivery" && !Enter(), "leaving the PC cancels pending consent");
Draw();
Check(!Enter() && !XlRackPersistence.ReviewRequired && !hooks.Allow("FurnitureSalesItem.AddToCart", sale),
    "acknowledgement never reaches stock AddToCart");
Draw();
Check(!Enter(release: false) && sale.Action.text == "Add" && cart.ItemCountInCart == 1 &&
    cart.CartData.FurnituresInCarts[0].FirstItemID == 7 && MoneyManager.Instance.Money == 1000 &&
    InventoryManager.Instance.m_ShelfBoxes.Count == 0, "nothing ordered, original cart retained");
Check(Enter(), "only a later independent click admits a new addition");
XlRackCatalog.Reset();
Check(XlRackModel.Built == XlRackModel.Released, "no model leaks");
Console.WriteLine($"XL catalog: {checks} checks passed");
