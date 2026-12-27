# Интеграция с Supermarket Simulator

Проверено 27.12.2026 по файлам Windows x64, Steam AppID `2670630`, build `27571183`, Unity `6000.3.6f1`, IL2CPP metadata v39. В таблицах ниже перечислены символы из этой установки. Порядок вызовов, побочные эффекты, начальные значения полей сцены и работа сетевой сессии требуют проверки в игре по [сценариям SPEC](SPEC.md).

## Как проверить совместимость

1. Сверить `buildid` в `steamapps/appmanifest_2670630.acf` и версию `UnityPlayer.dll`. В корне игры выполнить `Get-FileHash -Algorithm SHA256 -Path 'GameAssembly.dll','Supermarket Simulator_Data/il2cpp_data/Metadata/global-metadata.dat'`.
2. У проверенной пары SHA-256 равны `10C762A3A9565D84698629CB00B172D285DF85A3FC1418285F50725525A7CB52` и `D021CCC7B5F0DE451C8C833DAA6448AA8B0877D2051ABACD8F2E87503161AEF6` соответственно. В метаданных 114 образов, 21 394 определения типов и 161 803 метода. В образе `Assembly-CSharp.dll` 3 132 типа.
3. Для проверки требуются имена, области видимости, типы полей и сигнатуры из таблиц IL2CPP. В исходной установке нет управляемой `Assembly-CSharp.dll` для ссылки из C#. При генерации interop-сборок проверить поддержку v39 и сверить полученные обёртки с картой. Поля могут стать свойствами, коллекции и делегаты могут получить типы IL2CPP. До успешной сверки не менять игровые объекты. Игровые файлы и сгенерированные обёртки остаются локальными.

По умолчанию игровые типы ниже находятся в глобальном пространстве имён `Assembly-CSharp`. Базовые классы `NoktaSingleton<T>` и `NoktaSingletonPunCallbacks<T>` предоставляют статические `HasInstance` и `Instance`. Проверять готовность менеджеров заново при смене сцены и комнаты.

## Сеть и согласование действий

В составе игры есть `PhotonUnityNetworking.dll`, `PhotonRealtime.dll` и `Photon3Unity3D.dll`. Сетевые классы игры наследуют в том числе `MonoBehaviourPunCallbacks`. Наличие Steamworks само по себе не определяет транспорт игровых команд.

| Назначение | Проверенные символы |
|---|---|
| Состояние комнаты | `Photon.Pun.PhotonNetwork.InRoom`, `OfflineMode`, `IsMasterClient`, `MasterClient`, `LocalPlayer`, `CurrentRoom` и `Photon.Realtime.Player.ActorNumber` |
| Отправка | `PhotonNetwork.RaiseEvent(byte, object, RaiseEventOptions, SendOptions) → bool`, `Photon.Realtime.RaiseEventOptions.Receivers`, `TargetActors`, `ReceiverGroup.MasterClient`, `Others`, `All`, `ExitGames.Client.Photon.SendOptions.SendReliable` |
| Приём | `PhotonNetwork.NetworkingClient` имеет тип `Photon.Realtime.LoadBalancingClient` с событием `EventReceived`. У `ExitGames.Client.Photon.EventData` есть `Code`, `Sender` и `CustomData`. Есть также `IOnEventCallback.OnEvent`, `PhotonNetwork.AddCallbackTarget` и `RemoveCallbackTarget`. |
| Присоединение | `NetworkManager.OnSyncRequest` имеет тип `Action<string>`. У `__Project__.Scripts.Multiplayer.NetworkInventoryManager` есть `SyncInventoryData_Request(PlayerInstance)`, `ReceiveBoxDataChunk_RPC` и `CheckSystemSync()`. У `InventoryManager` есть `FinishJoinSync()`. |

Для RC5 нужны одинаковые DLL у всех игроков. В сетевой комнате ведущий должен иметь `ActorNumber = 1`, `HasRejoined = false` и `IsInactive = false`. Это предположение о создателе комнаты требует проверки. При смене ведущего исходный владелец открывает новую комнату. В автономной комнате Photon действует `OfflineMode`.

Для одиночной игры без комнаты [NativeSolo](../src/AllInOne.Mod/Persistence/NativeSolo.cs) связывает явный выбор слота или «Продолжить» с загрузкой, доступностью игрока и денег, отсутствием сетевого перехода. Управление идёт через локальную очередь без сетевых отправок. Потеря связи не даёт права управлять магазином локально. После выхода необходим новый выбор. Сначала проверить явный выбор слота и `shop session ready (solo)`, отдельно — «Продолжить», создание и смену магазина.

| Событие Photon | Реализация RC5 |
|---|---|
| 174 | [RackController](../src/AllInOne.Mod/Racks/RackController.cs) синхронизирует пары секций. |
| 175 | [PhotonBridge](../src/AllInOne.Mod/Network/PhotonBridge.cs) передаёт команды магазина и состояние. Для [AIO v3](../src/AllInOne.Core/Session/SessionCodec.cs) наём занимает 70 байт с ценой и дневной ставкой в центах, остальные команды занимают 54 байта. Снимок занимает 70 байт, включая флаг `PaymentBlocked` и восьмибайтовый номер `SupplyReview`. [Квитанция](../src/AllInOne.Mod/Network/SessionReply.cs) добавляет к снимку заголовок, идентификатор и результат. Сообщения AIO v1 и v2 отклоняются. |
| 176 | [StaffController](../src/AllInOne.Mod/Staff/StaffController.cs) передаёт позы сотрудников в формате [AOS v2](../src/AllInOne.Mod/Staff/StaffPose.cs). Поза содержит признак видимости и до 35 кодовых единиц UTF-16 для текущего действия. Пакет передаётся без гарантии доставки. Более новая поза заменяет предыдущую. Проверить задержку и видимость у клиента отдельно от подтверждения найма. |

На двух ПК проверить возможные коллизии номеров событий и отставание отображения от состояния штата. В RC5 сохранены версии из RC4. Отдельно версионируются сетевые команды AIO v3, позы AOS v2 и данные на диске AIOS v2.

[SessionChannel](../src/AllInOne.Mod/Network/SessionChannel.cs) адресует клиентскую команду ведущему по номеру участника. Команды хоста проходят через ту же очередь. Ведущий определяет отправителя по `EventData.Sender`, проверяет идентификатор сессии, версию состояния и повтор команды. Успешный `RaiseEvent` не подтверждает покупку или наём. По истечении 8 секунд без квитанции клиент запрашивает состояние без повторения операции. Обычный интервал рассылки снимков составляет 15 секунд. При отсутствии подтверждения 45 секунд клиент сбрасывает свою копию и заново запрашивает состояние. Для принятия новой сессии требуется ответ на текущий запрос. Проверить в игре смену слота, потерю сообщения о паузе и позднее подключение.

## Привязка к сохранению

[SaveBinding](../src/AllInOne.Mod/Persistence/SaveBinding.cs) наблюдает вызовы `SaveManager.Load`, `LoadLast`, `Clear`, `CreateLoadNewSave`, `CreateLoadNewSave_MP`, `ShowSaveErrorMessage` и события `OnSaveLoaded`, `OnSaveRequested`, `OnSaveFinished`. Перед запуском очереди хоста [GameRuntime](../src/AllInOne.Mod/Runtime/GameRuntime.cs) проверяет загрузку магазина и восстанавливает штат, настройки, финансовый журнал, историю сборщика и пары XL. При запросе сохранения фиксируется отдельная копия. Сигнал завершения разрешает запись только при однозначной привязке к запросу, той же сессии и выбранному слоту. После пересечения нескольких запросов требуется дождаться их завершения и выполнить новую одиночную запись.

Если за 120 обновлений завершение не подтверждено, ведущий видит предупреждение. Само истечение срока запись не разрешает. Новая однозначно связанная запись может восстановить работу. При пересечении сохранения с оплатой найма, зарплаты или закупки спорный снимок помечается для сверки. В исходной сессии после окончания расчёта сверить баланс и сохранить игру повторно.

[NativeSnapshot](../src/AllInOne.Mod/Persistence/NativeSnapshot.cs) использует `m_SlotInfo.SlotIndex`, абсолютный путь из `GetSlotPath` и SHA-256 содержимого файла из `CurrentSaveFilePath` или `m_SlotInfo.Path`. Файлы вне `Application.persistentDataPath` отклоняются. [AIOS v2](../src/AllInOne.Core/Persistence/SaveCodec.cs) хранит `SupplyRevision` и признак `SupplyPending`. Если ревизия изменилась за время записи, сохраняемый снимок требует сверки. Чтение v1 из RC2 и RC3 всегда включает первичную сверку, как и отсутствие снимка у существующего магазина. Подтверждённое создание магазина начинается без этого требования. После записи v2 для запуска RC2 или RC3 потребуется [комплект данных до обновления](RELEASE.md#сохранение-и-восстановление).

[SaveStore](../src/AllInOne.Core/Persistence/SaveStore.cs) записывает в подкаталоге `AllInOne` предыдущую подтверждённую версию либо отметку её отсутствия в `.aio.rollback`, затем обновляет `.aio` и `.aio.bak`. Удаление журнала завершает запись. До этого при восстановлении приоритет у журнала. После завершения приоритет у исправной основной копии. Неизвестный формат блокирует восстановление и перезапись. Общей транзакции с записью игры нет. [Копировать каталог целиком](RELEASE.md#сохранение-и-восстановление).

Проверить в Unity порядок вызовов, поток событий и доступность файла после завершения записи. Отдельно проверить смену пути, загрузку резервного файла, использование прежнего слота для нового магазина и возврат на те же байты. На обоих компьютерах пройти [сценарии игрока](GAMEPLAY.md), особенно синхронизацию денег и физических объектов при прерывании действий.

**Диагностика на базе RC3.** В тестовом магазине B зафиксированы локальная готовность без комнаты, отсутствие `NetworkLimiter` и `NetworkObjectGenerator` в момент проверки и движение двух временных моделей. Ранее запуск пробных моделей сопровождался аварией. На RC4 подтверждены готовность одиночного сеанса и размеры двух стеллажей. На RC5 заново проверить стабильность, пути сотрудников после найма, фактическую выдачу и размещение ящиков и работу сборщика. [Границы одиночного опыта](RELEASE.md#одиночная-проверка).

## F1a и F1b. Корзина и выгрузка

В RC5 [StreetSurvey](../src/AllInOne.Mod/Delivery/StreetSurvey.cs) проверяет габариты, границы области грузчиков, опору, препятствия и подходы. Для поиска пути используются `NavMesh.SamplePosition` и `CalculatePath` с маской областей грузчика. [StreetRoutes](../src/AllInOne.Mod/Delivery/StreetRoutes.cs) проверяет проходы к прежним и новым ящикам. Даже при полном пути на NavMesh проверяется физический коридор от поста до цели или входа в обход, включая последний промежуток. Если пост не определён, расчёт от точки выгрузки не подтверждает путь от магазина. Для прямых участков обхода требуются свободный коридор и полный путь из двух точек с отклонением концов не более 1 мм.

[DeliverySurvey](../src/AllInOne.Mod/Delivery/DeliverySurvey.cs) учитывает даже один прежний ящик. Для чётного числа полных рядов на пустой площадке сетка сдвигается на полшага от поста. Если на занятой площадке для всей партии хватило мест, но расстановка перекрыла проход, поиск можно один раз начать примерно на пять метров дальше от поста. На все варианты вместе отводится 4096 проверок мест. Границы `StorageStreet` не расширяются.

При `Delivery layout incomplete` сравнить `best` и `probes` с размером партии, отдельно сверить отказы `outside`, `floor`, `blocked`, `route` и `cutOff`. Это диагностика поиска мест. Полноту доставки проверять по фактическим ящикам. При отсутствии `NetworkObjectGenerator`, смешанной корзине или невозможности составить полный план [DeliveryController](../src/AllInOne.Mod/Delivery/DeliveryController.cs) оставляет размещение игре. При расхождении состава во время создания ящиков это касается оставшейся части партии.

| Объект | Проверенные поля и методы |
|---|---|
| `CartManager` | Публичное поле `MarketShoppingCart`, свойство `CartData`, метод `SyncCartData_RPC(string)` |
| `MarketShoppingCart` | Закрытые `int m_MaxItemCount` и `List<ShippingCost> m_ShippingCosts`. Публичные `CartMaxed(bool willBeAddedMore = false)` и `CartMaxedPassive(bool willBeAddedMore = false)` возвращают `bool`. Есть `ExcessItemsCount`, `ItemCountInCart`, `GetAllProductBoxCountInCart()`, `GetHasMoneyForPurchase()`, `GetTotalPrice()`, `CurrentShippingCost`, `TooLateToOrderGoods`, `TryAddProduct(ItemQuantity, SalesType)`, `Purchase(bool fromTablet)` и `PurchaseNetwork(bool fromTablet)`. |
| `CartData` | `ProductInCarts`, `FurnituresInCarts`, `BucketsInCarts`, `FloorBoxesInCarts` имеют тип `List<ItemQuantity>`. У `ItemQuantity` есть `Products` типа `Dictionary<int,int>`, `ProductPrice` типа `Dictionary<int,float>` и `FirstItemCount`. |
| `NetworkMarketShoppingCart` | `TryAddProduct_Request(ItemQuantity, SalesType)`, `Purchase_Request`, `Purchase_Response`, `Purchase_Broadcast` и `Purchase_RPC` с одним аргументом `bool fromTablet` у каждого метода покупки. |
| `NetworkLimiter` | Закрытые `int m_MaxProductBoxCount`, `m_MaxFurnitureBoxCount`, `m_MaxFloorBoxCount`. Публичные `IsEnoughSpaceToAddBox_ProductBoxBox(int incomingBoxCount)` и `IsEnoughSpaceToAddBox_ProductBoxBox(out int limitCount)` возвращают `bool`. При поиске второй перегрузки использовать тип параметра `Int32&`. |
| `DeliveryManager` | `Delivery(CartData)`, публичные `float space`, `Action<List<GameObject>> OnDeliveryCompleted`, закрытое `Transform m_DeliveryPosition`. |
| Ящики | `NetworkObjectGenerator.SpawnNetworkBox(Vector3, Quaternion, BoxData, int, int) → Box`, `Box.Data`, `Box.Racked`, `Box.Bounds`, `BoxData.UID`, `ProductID`, `ProductCount`, `NetworkBox.ViewId`, `RestockAreaBoxController.HasLeftArea`. |

Для F1a сравнивать размер заказа с пределом, для F1b сравнивать **число уже купленных ящиков в зоне до покупки** с порогом. При пороге 50 и 49 ящиках на площадке заказ ещё двух проходит. Имя `incomingBoxCount` не доказывает, что штатный метод проверяет такую формулу или учитывает только зону. Перед применением проверить обе перегрузки и происхождение счётчика. Проверить влияние `m_MaxItemCount` на смешанную корзину. Сохранить проверки денег, времени, лицензий, мебели и полов.

В тесте на 51 ящик сверить доставку по диапазонам `ShippingCost.ItemCount` (`Vector2Int`) и `ShippingPrice` (`float`). Значения диапазонов и штатный лимит из метаданных не видны. Сравнить момент вызовов покупки, изменения баланса, появления сетевых ящиков и завершения доставки. Выбрать одну точку принятия решения до списания. Не вызывать вручную все этапы RPC. Для расширения определить свободные места с учётом габаритов, препятствий и доступа грузчиков до размещения первой коробки. Проверить, где штатная доставка назначает координаты, и сверить их у обоих игроков.

## F2 и F3. Сотрудники

Штатный `HrEmployeeKind` перечисляет Restocker, CustomerHelper, Cashier, IceCreamHelper, Janitor, Baker, SecurityGuard и Courier. Отдельных значений для закупщика и сборщика в этой сборке нет.

| Задача | Точки интеграции |
|---|---|
| Наём | Статические `HrHiring.CanHire`, `HiringCost`, `DailyWage`, `Hire` принимают `(HrEmployeeKind, int employeeId)`. У `EmployeeManager` есть `HireRestocker(int, float)`, `GetRestockerByID(int)`, `FireRestocker(int)`, `IsEmployeeHired(HrEmployeeKind, int)`. |
| Сеть и движение | `__Project__.Scripts.Multiplayer.NetworkEmployeeManager` предоставляет `HireRestocker_Request(int, float)`, `FireRestocker_Request(int)`, `SpawnRestocker(Clerk, int, Vector3)`, `SyncEmployeeData_RPC(string)`. Возвращаемый NPC — `SupermarketSimulator.Clerk.Clerk`. Есть `EmployeeId`, `ManualUpdate()`, закрытые `m_NavmeshAgent` и `m_Animation`. У `ClerkAnimationController` есть `ManualUpdate()` и запись `Carrying`. |
| Зарплата и баланс | `EmployeeManager.ChargeDailyWages() → PlayerPaymentData`, `EmployeeLevelManager.PayrollWage(HrEmployeeKind, int)`, `DayCycleManager.CurrentDay`, `MoneyManager.Money`, `MoneyTransition(float, MoneyManager.TransitionType, bool)`, `__Project__.Scripts.Multiplayer.NetworkMoneyManager.OnMoneyTransition_MasterRequest`. |

В RC5 [строки найма](../src/AllInOne.Mod/UI/ShopPages.cs) встроены в штатную вкладку. Новые должности ведёт [EmployeeRoster](../src/AllInOne.Core/Employees/EmployeeRoster.cs). Из шаблонов грузчиков мод берёт модель, стоимость и ставку. Он не занимает вакансии грузчиков и не назначает им работу новых ролей. Ведущий сверяет подтверждённые суммы с каталогом перед созданием модели и непосредственно перед оплатой. При неопределённом результате блокировка платежей передаётся клиенту даже при свободной вакансии. Проверить независимость от грузчиков, расчётный день, одно списание, увольнение и повторное подключение.

[StaffNavigation](../src/AllInOne.Mod/Staff/StaffNavigation.cs) подбирает место появления и доступные точки подхода. Новый агент использует радиус, скорость и ускорение из шаблона грузчика. [StaffAvatar](../src/AllInOne.Mod/Staff/StaffAvatar.cs) управляет параметрами штатного Animator на копии визуальной иерархии без обработчиков Clerk. Для приёмки проверить узкие проходы, смену пути и рабочие анимации. [StaffLabel](../src/AllInOne.Mod/Staff/StaffLabel.cs) показывает подпись при прямой видимости с расстояния менее семи единиц Unity. В строке найма сбой отображения модели имеет приоритет над паузой из-за нулевого бюджета. Наблюдение «В штате» само по себе не подтверждает наличие модели у обоих игроков.

## F2. Учёт запаса и заказ

| Исходные данные | Проверенные символы |
|---|---|
| Цель в единицах товара | `RackManager.GetAllRackslotsWithLabel(int) → List<RackSlot>`, закрытый `InventoryManager.GetSlotBoxCapacity(RackSlot, int) → int`, `IDManager.ProductSO(int)` и `ProductSO.ProductAmountOnPurchase` |
| Остаток | `RackSlotData.RackedBoxDatas` имеет тип `List<BoxData>`. Есть `RackSlotData.TotalProductCount`, `DisplayManager.GetDisplayedProductCount(int)`, `InventoryManager.Boxes`, `InventoryManager.DisplayedProductsDict`, `InventoryManager.GetInventoryAmountEach(int) → (int, int, int)`. |
| Цена и подтверждение | `PriceManager.TotalBoxPrice(int) → float`, `ProductSO.BoxPrice`, `MarketShoppingCart.GetTotalPrice()`, `InventoryManager.OnPurchaseCompleted` типа `Action<bool>`, `OnInventoryChanged` типа `Action` и `DeliveryManager.OnDeliveryCompleted` |

На тестовых остатках проверить, что вместимость измеряется в ящиках, а количество в заказе преобразуется в штуки по `ProductAmountOnPurchase`. [BoxInventory](../src/AllInOne.Mod/Buying/BoxInventory.cs) сводит сведения о ящике по `BoxData.UID`. Для замеченных поставок он отслеживает переход от выгрузки к стеллажу. Без подтверждения расхода исчезновение UID блокирует дозаказ товара.

Перед сохранением [GameRuntime.Capture](../src/AllInOne.Mod/Runtime/GameRuntime.cs) вызывает `ManualSupply.Flush()`. Если ранее замеченный ящик исчез без подтверждения расхода или проверить его невозможно, устанавливается `SupplyPending`. Для непрерывно видимого UID лишней паузы быть не должно. Сигнал о расходах на поставку не содержит идентификаторов ящиков. Отдельно проверить задержку между оплатой и первым появлением товара.

[SupplyWatch](../src/AllInOne.Mod/Buying/SupplyWatch.cs) следит за ручными поставками с момента открытия магазина, в том числе до найма, при нулевом бюджете и занятом ПК. [ManualSupply](../src/AllInOne.Mod/Buying/ManualSupply.cs) сопоставляет списание и изменение баланса с товарной корзиной и новыми ящиками в пределах одного оформления. Для автоматического снятия паузы нужны все ожидаемые UID, товар, наполнение и размер. Повторная проверка через 500 мс ограничивает частоту чтения. Ожидание любой длины само по себе не разрешает покупку. Отдельные RPC без доказанной связи, смешанная корзина и неполная выдача требуют [сверки игроком](RELEASE.md#как-сверить-поставку).

Положительный `SupplyReview` приостанавливает автоматические закупки отдельно от `PaymentBlocked`. Только исходный контроллер может автоматически снять паузу, когда все пропавшие ящики снова учтены и номер сверки прежний. После загрузки нужна ручная проверка, поскольку в снимке v2 нет списка UID. `ConfirmSupply` передаёт полный номер сверки в `Value`. Ведущий проверяет текущую сессию, версию и номер. Успех снимает паузу без оплаты. Новая покупка возможна после пересчёта, в том числе ошибочная, если игрок не дождался всей партии.

До покупки заново проверить баланс, резерв и остаток бюджета дня с учётом доставки. Сверить округление цен игры с суммой в минимальных денежных единицах мода. Заказ закупщика не должен забирать товары из незавершённой корзины игрока.

## F3. Сборка и передача заказа

До завершения инициализации списка заказов [PickingController](../src/AllInOne.Mod/Picking/PickingController.cs) приостанавливает поиск и завершение маршрута. После загрузки он может продолжить передачу только с подтверждённым полным маркированным пакетом. Если начатый заказ не удаётся однозначно связать с пакетом, нужна [ручная сверка](RELEASE.md#как-проверить-работу-сборщика) без повторного отбора. Номер спорного заказа проверяют у ведущего.

[PickRecovery](../src/AllInOne.Mod/Picking/PickRecovery.cs) сохраняет спор в той же комнате по номеру, дню и времени заказа, даже если игра заменила объект или показала его позже. Подтверждённая смена слота отделяет другой магазин. При неизвестном слоте или новом магазине в прежнем слоте возможно лишнее предупреждение.

1. Для приёма есть `OrderManager.GeneratedOrderLists`, `OrderIssued`, `OrderRemoved`, `OrderDelivered`, `GetOrder(int)`. У `OrderListData` есть `ID`, `IsExpired`, `IsAttachedToBag` и `OrderItems` типа `List<OrderData>` с `ProductID` и `ProductCount`. Сверять занятость через `NetworkOrderManager.IsBeingWorkedOn(int, string, out string)`, `RegisterWorking(string, int)`, `UnregisterWorking(string, int)` и `SupermarketSimulator.Courier.CourierManager.IsClaimedByCourier(int)`. Атомарность регистрации из сигнатур не следует.
2. Сначала проверить доступность всей партии. Для полок есть `DisplayManager.GetDisplaySlots(int, bool, List<DisplaySlot>)` и статический `OnlineOrderService.TryTakeProductIntoBag(DisplaySlot, OrderPaperBag, int, Vector3, Action<int,int>)`. Возможные результаты `OnlineOrderService.TakeProductStatus` включают `Success`, `NoProduct`, `BagFull` и `ItemNull`. Сетевой метод `NetworkOnlineOrderInteraction.TakeProductFromDisplay_Broadcast(int, int)` принимает идентификатор витрины и индекс места.
3. Для недостающего количества на складе есть `RackSlot.WholesaleOrderRemoveProductFromBox(int) → int`, `NetworkRack.RemoveBoxFromRack_Broadcast(int, int)` и `OrderPaperBag.AddProduct(int)`. Проверить отдельно, что означает возвращённое число и кто рассылает изменения. Метод оптового заказа требует проверки на совместимость с онлайн-заказом. При нехватке освободить резерв под другие заказы и повторить попытку после изменения запаса.
4. Упаковка доступна через статический `OnlineOrderService.SealBag(OrderPaperBag, OrderListData, Action<int,bool>)`. В пространстве имён `SupermarketSimulator.Courier` есть `Courier.CanReceiveBag`, `ReceiveBag(OrderPaperBag) → bool`, `RequestDispatch() → bool`, `NetworkCourier.GiveBag_Master(int bagViewId)` и `Dispatch_Master()`. Проверить одну цепочку передачи, включая случай отсутствия свободного курьера. При отказе или исключении в `ReceiveBag` [PickerBag](../src/AllInOne.Mod/Picking/PickerBag.cs) разрешает ручной доступ только к тому же свободному пакету с подтверждёнными содержимым, маркировкой и отсутствием посылки у курьера. Если результат неоднозначен, нужна сверка без автоматического повтора. Расчёт с покупателем через `OnlineOrderService.SettleDelivery` — отдельный этап.

## F5. Крупные стеллажи

В RC5 доступна только пара одинаковых штатных секций с общей рамой через Ctrl+K. Вместимость дают реальные места двух секций. Отдельного товара XL в каталоге нет. В одиночном запуске RC4 каталог содержал стеллажи с ID 7 и 9. Измеренные габариты у обоих 1,59 × 2,60 × 1,79 единицы Unity. Число мест в этой пробе определить не удалось. Ниже перечислены точки для проверки возможности регистрации XL.

- Каталог и создание используют `RackSO : FurnitureSO`, `FurnitureSO.ID`, `FurniturePrefab`, `IDManager.FurnitureSO(int)` и `NetworkObjectGenerator.SpawnNetworkRack(FurnitureSO, Vector3, Quaternion, int) → GameObject`.
- Геометрию и места связывают закрытое поле `Rack.m_RackSlots` типа `RackSlot[]`, свойство `Rack.RackSlots` типа `List<RackSlot>`, `GetIndexOfRackSlot(RackSlot)`, `GetRackSlotFromIndex(int)`, `RackSlot.InteractionPosition`, `RackSlot.Full` и `RackSlot.Data`.
- Для синхронизации есть `RackData.FurnitureID`, `RackData.RackSlots` типа `List<RackSlotData>`, `NetworkRack.ViewId`, `RackDataUpdate_Broadcast()`, `RequestRackData_Broadcast(string)`, `ReceiveRackData_RPC(string, RackData)`, `RackManager.RegisterNetworkRack(Rack)`, `UnregisterNetworkRack(Rack)` и `OnRackCountChanged`.

Для нового вида нужны согласованные идентификатор, габариты, коллайдеры, доступные грузчику позиции и одинаковый порядок мест у всех игроков до обработки содержимого. Изменение одного масштаба не добавляет мест в `RackData`. Проверить установку и удаление, заполнение последнего места, переход ящика в локальное представление на стеллаже, повторный вход и пересчёт цели закупки. Формат регистрации нового вида мебели и предел сериализации числа мест требуют проверки на тестовой сборке.
