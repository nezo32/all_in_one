# Сборка All In One 1.0.0-rc.1

Проверена компиляция плагина с локальными ссылками игры. Работу в Unity и совместную сессию проверяйте отдельно по [спецификации](SPEC.md).

## Сборка без запуска игры

Используйте Windows x64, PowerShell 7.3+ x64 и .NET SDK 10. Авторская сборка сделана с SDK 10.0.200. Для полного набора тестов нужны также среда выполнения .NET 9 и Python 3.10+ с командой `python`. Выполните из корня репозитория, подставив путь к локальной установке Steam 27571183. Если уже есть `.plan/interop` для этой сборки, пропустите генерацию.

```powershell
$game = 'D:\SteamLibrary\steamapps\common\Supermarket Simulator'
./scripts/prepare-interop.ps1 -GameRoot $game
./scripts/build.ps1
```

Первый скрипт проверяет SHA-256 двух [файлов игры](INTEGRATION.md), читает их и создаёт локальные ссылки для компиляции в `.plan/interop`. Установка загрузчика для этого не нужна. При первом запуске понадобятся пакеты NuGet и [библиотеки Unity](https://unity.bepinex.dev/libraries/6000.3.6.zip). Путь к локальной копии архива можно передать через `-UnityArchive`. Не распространяйте сгенерированные сборки и не копируйте их в игру.

Для повторной сборки той же версии достаточно запустить `./scripts/build.ps1`. Генератор откажется перезаписывать существующий каталог. Для повторной генерации сначала перенесите старый каталог в другое локальное место вне Git.

Второй скрипт собирает Release. Для отладочной сборки добавьте `-Configuration Debug`. Нужен доступ к NuGet.org, nuget.bepinex.dev и nuget.samboy.dev для получения недостающих пакетов. Версии и хеши зависимостей закреплены в [packages.lock.json](../src/AllInOne.Mod/packages.lock.json). Скрипт включает проверку файла блокировки.

Результат находится в `src/AllInOne.Mod/bin/Release/net6.0/`. Скрипт выводит SHA-256 двух файлов в следующем порядке.

1. `AllInOne.Mod.dll` содержит точку входа BepInEx для .NET 6 и игровые контроллеры.
2. `AllInOne.Core.dll` содержит общую логику для .NET Standard 2.1.

## Архив кандидата

Единая версия задаётся в [Directory.Build.props](../src/Directory.Build.props). У обеих DLL ожидается `ProductVersion` 1.0.0-rc.1. Та же строка записана в атрибут плагина BepInEx. При несовпадении версии Core с ожидаемой плагин сообщает об ошибке и не устанавливает перехватчики.

После подготовки interop можно сразу собрать пакет. Отдельный запуск `build.ps1` для этого не нужен.

```powershell
pwsh -NoProfile -File scripts/package.ps1
```

Скрипт заново собирает Release в `artifacts/build` и создаёт `artifacts/AllInOne-1.0.0-rc.1.zip` и `artifacts/AllInOne-1.0.0-rc.1.zip.sha256`. Для другого выходного каталога задайте `-OutputDirectory`. Повторный запуск заменяет одноимённые результаты. Внешняя сумма содержит 64 шестнадцатеричных знака, два пробела и имя архива.

В архив входят `BepInEx/plugins/AllInOne/AllInOne.Mod.dll` и `AllInOne.Core.dll` в той же папке, `scripts/install.ps1`, `scripts/update.ps1`, `docs/RELEASE.md` и `SHA256SUMS.txt` с суммами пяти файлов. Не добавляйте игровой interop, загрузчик или PDB. Сохраните проверенный ZIP и передайте обоим игрокам его доверенную сумму.

## Автономные проверки

Для сборки нового архива и проверки всего проекта выполните одну команду.

```powershell
pwsh -NoProfile -File scripts/test.ps1
```

Для проверки уже собранного кандидата оставьте рядом его `.zip.sha256` и укажите `-PackagePath`. Скрипт сравнит SHA-256 с новой сборкой в `artifacts/verification`, сохранив исходный архив. Используйте те же исходники, окончания строк, зависимости и версию инструментов. Изменения руководства или установочных скриптов тоже меняют хеш ZIP.

```powershell
pwsh -NoProfile -File scripts/test.ps1 -PackagePath .\artifacts\AllInOne-1.0.0-rc.1.zip
```

В обоих режимах можно добавить `-LoaderZip 'D:\Downloads\loader.zip'` с [официальным архивом be.794](INSTALL.md#выбор-операции), чтобы не скачивать его во время теста. Для работы без сети заранее подготовьте ссылки и кэш NuGet. Ожидайте код 0 и заключительную строку `PASS All In One` с суммой проверенного ZIP.

| Проверка | Что подтверждает |
|---|---|
| Runtime, Network, Session | Запуск цикла на тестовых адаптерах, режимы комнаты, команды, смену ведущего, обработку потери связи. |
| LimitBindings, Logistics, Delivery, Racks | Перехват тестовых классов Harmony с парой Release, поведение без игровой сборки, пороги, геометрию выкладки и правила объединения секций. |
| Employees, Staff, Buying, Picking | Расчёт запаса и ограничений, работу журнала платежей, отказ от повторов при неопределённом результате, порядок обработки заказов. |
| UI | Правила редактирования, конфликты, фокус, прокрутку и подсказки. Рендер, сцены и ввод Unity требуют [игровой проверки](UI.md). |
| Python и Packaging | Ведение локальных записей, состав ZIP и суммы, установку, обновление и откат на временных копиях с фиктивными файлами игры. |

Для отдельных проверок после обычной сборки `./scripts/build.ps1` выполните нужную команду.

```powershell
dotnet run --project tests/Runtime -c Release
dotnet run --project tests/LimitBindings -c Release -p:RestoreLockedMode=true
pwsh -NoProfile -File tests/Installer/Run.ps1
pwsh -NoProfile -File tests/Update/Run.ps1
```

Два последних стенда по умолчанию берут DLL из `src/AllInOne.Mod/bin/Release/net6.0`. Если использовали упаковщик, укажите `-ReleasePath .\artifacts\build\bin\AllInOne.Mod\release`. Стенд установщика принимает также `-LoaderZip`. Предупреждение NETSDK1138 относится к окончившейся поддержке .NET 6, выбранной для совместимости с загрузчиком.

## Выбор загрузчика

Для Steam 27571183 на Windows x64 выбран кандидат [BepInEx Unity.IL2CPP 6.0.0-be.794+54792c7](https://builds.bepinex.dev/projects/bepinex_be) от 18 декабря 2026 года. Это предварительная версия. В [проекте загрузчика](https://github.com/BepInEx/BepInEx/blob/54792c7/Runtimes/Unity/BepInEx.Unity.IL2CPP/BepInEx.Unity.IL2CPP.csproj) указаны .NET 6, Il2CppInterop 1.6.0-ci.1191 и Cpp2IL 2022.1.0-development.1772. [Код чтения метаданных](https://github.com/SamboyCoding/Cpp2IL/blob/e57e5d5/LibCpp2IL/Metadata/Il2CppMetadata.cs) учитывает формат v39, обнаруженный у игры с Unity 6000.3.6f1. Локальная генерация interop для компиляции выполнена. Генерация при запуске игры проверяется отдельно.

## Проверка загрузки

Установите одну сборку на тестовые машины по [инструкции](INSTALL.md). При первом запуске дождитесь создания `BepInEx/interop`. В `BepInEx/LogOutput.*` найдите следующие сообщения уровня Info.

```text
All In One loaded. Mod MVID=…, Core MVID=…
Product box limit hooks installed.
All In One game loop attached.
```

Первая строка появляется до установки перехватчиков. Проверьте все три сообщения и отсутствие последующих ошибок. Сравните оба MVID и SHA-256 у всех участников. При ошибке остановите испытание до входа в магазин и сохраните обезличенный текст ошибки. При успешной загрузке проверяйте действия на отдельном тестовом сохранении по [сценариям хоста и клиента](SPEC.md#общая-проверка-мультиплеера).

После входа дождитесь `All In One shop session ready (host).` на хосте и `All In One shop session ready (client).` у клиента. Для одиночной комнаты ожидается `All In One shop session ready (offline).`. Сообщение появляется при наличии снимка сеанса, MoneyManager и локального игрока. Для проверки реального взаимодействия нужен [прогон с двух сторон](RELEASE.md#сценарий-для-двух-игроков).
