# AppAutomation Advanced Integration

**English** | [Русский](#русская-версия)

This document covers cases that go beyond the quickstart.

## 1. Nested solution and repo-root discovery

If the solution is under `src/`, do not embed layout knowledge into reusable packages. Keep it in `*.AppAutomation.TestHost`.

Use `AvaloniaDesktopAppDescriptor` + `AvaloniaDesktopLaunchHost`:

```csharp
private static readonly AvaloniaDesktopAppDescriptor DesktopApp = new(
    solutionFileNames: ["MyApp.sln"],
    desktopProjectRelativePaths: ["src\\MyApp.Desktop\\MyApp.Desktop.csproj"],
    desktopTargetFramework: "net8.0",
    executableName: "MyApp.Desktop.exe");
```

## 2. Repeated headless launches

If AUT holds static state, use:

- `BeforeLaunchAsync` for reset;
- `CreateMainWindowAsync` for async bootstrap;
- `TemporaryDirectory` for isolated files.

Example:

```csharp
return AvaloniaHeadlessLaunchHost.Create(
    async cancellationToken =>
    {
        await ResetStaticStateAsync(cancellationToken);
        return MyBootstrap.CreateMainWindow();
    },
    beforeLaunchAsync: cancellationToken =>
    {
        PrepareIsolatedWorkspace();
        return ValueTask.CompletedTask;
    });
```

## 3. Isolated settings and temp files

`TemporaryDirectory` is needed for:

- temporary settings json;
- transient database/filesystem state;
- per-run artifacts.

Example:

```csharp
using var temp = TemporaryDirectory.Create("MyAppAutomation");
var settingsPath = temp.WriteTextFile("settings\\Settings.json", json);
```

## 4. Launch scenarios and preflight

If your smoke path needs deterministic signed-in or server-backed state, use `AutomationLaunchScenario<TPayload>` and read it via `AutomationLaunchContext`.

Desktop example:

```csharp
var scenario = new AutomationLaunchScenario<MyLaunchState>("SignedInSmoke", state);
return AvaloniaDesktopLaunchHost.CreateLaunchOptions(
    desktopAppDescriptor,
    scenario,
    new AvaloniaDesktopLaunchOptions());
```

Headless example:

```csharp
var scenario = new AutomationLaunchScenario<MyLaunchState>("SignedInSmoke", state);
return AvaloniaHeadlessLaunchHost.Create(
    static () => MyAppBootstrap.CreateMainWindow(),
    scenario);
```

Read `AutomationLaunchContext` inside `BeforeLaunchAsync`, `CreateMainWindow`, or `CreateMainWindowAsync`. In headless mode the ambient override is scoped to launch callbacks so parallel scenarios do not leak into each other.

For required inputs, aggregate diagnostics before launch:

```csharp
AutomationPreflight.Create("MyApp login smoke")
    .RequireEnvironmentVariable("MYAPP_TEST_SERVER_URL")
    .RequireEnvironmentVariable("MYAPP_TEST_LOGIN", secret: true)
    .RequireEnvironmentVariable("MYAPP_TEST_PASSWORD", secret: true)
    .ThrowIfInvalid();
```

If launch fails, AppAutomation rethrows the original launch exception. If cleanup also fails, the secondary failure is attached via `exception.Data["AppAutomation.CleanupException"]`.

## 5. Composite controls

If a widget doesn't fit into built-in `UiControlType`, don't rewrite the runtime resolver entirely.

Correct order:

1. try to solve the scenario by simplifying data;
2. if not possible, use `WithAdapters(...)`;
3. if the scenario is similar to search + select, first use `WithSearchPicker(...)`.

Built-in path example:

```csharp
var resolver = new FlaUiControlResolver(window, conditionFactory)
    .WithSearchPicker(
        "ServerPicker",
        SearchPickerParts.ByAutomationIds(
            "ServerPickerInput",
            "ServerPickerResults",
            applyButtonAutomationId: "ServerPickerApply"));
```

Page property example:

```csharp
private static UiControlDefinition ServerPickerDefinition { get; } =
    new("ServerPicker", UiControlType.AutomationElement, "ServerPicker", UiLocatorKind.AutomationId, FallbackToName: false);

public ISearchPickerControl ServerPicker => Resolve<ISearchPickerControl>(ServerPickerDefinition);
```

If a custom popup does not expose a standard `ComboBox` or `ListBox`, register its logical picker hint and a confirmed-selection source before attaching Recorder:

```csharp
var selectionSource = new RecorderSearchPickerSelectionSource();
options.SearchPickerHints.Add(new RecorderSearchPickerHint(
    "CustomPicker",
    SearchPickerParts.ByAutomationIds("CustomPickerInput", "CustomPickerResults")));
options.SearchPickerSelectionSources.Add(selectionSource);

// Call synchronously on the UI thread after commit and before popup cleanup.
selectionSource.ConfirmSelection(searchInput, resultsRoot, selectedDisplayText);
```

Typing or closing the popup does not call `ConfirmSelection`. Replay still resolves the logical `ISearchPickerControl`; a Headless consumer can provide it directly from the ViewModel through `IUiControlAdapter` without popup controls.

Composite parts inherit the logical control's `Scope`; part locators are not permission to search another card. A detached popup must have an existing explicit scope or a provider-proven owner. If ownership cannot be established inside the declared scope, resolution fails instead of selecting the first matching control in the window.

## 6. Dynamic selectors and selector contract

Keep one selector contract for both runtimes:

- `AutomationId` is mandatory for primary controls;
- `AutomationProperties.Name` is required for `WaitUntilName*`;
- repeated entities should use parameterized ids such as `MessageItem_{id}` or `Row_{key}`.

Full contract: [selector-contract.md](selector-contract.md)

## 7. Internal feeds and package-source strategy

If direct `nuget.org` is prohibited in your organization:

- configure internal mirror in `NuGet.Config`;
- keep `PackageReference` to `AppAutomation.*`;
- don't switch to source dependency just because the feed is not configured.

`appautomation doctor` should see a valid `NuGet.Config` before starting integration work.

## 8. Readiness and retry

Use framework helpers:

- `WaitUntil(...)`
- `WaitUntilAsync(...)`
- `RetryUntil(...)`

But don't substitute them for bad selectors. If a control is consistently found only through retry, fix the `AutomationId` first.

`UiWait` checks cancellation before the first read and after callbacks. Polling pauses are capped by the remaining monotonic timeout. A callback already in progress cannot be interrupted, but a result returned after the deadline is not success; no further read starts after timeout or cancellation. `TryUntil` reports failure, while `Until` throws `TimeoutException`; cancellation remains `OperationCanceledException`.

## 9. Isolated desktop build output

If design-time tools or parallel runners lock the AUT output directory, opt into isolated desktop build output:

```csharp
return AvaloniaDesktopLaunchHost.CreateLaunchOptions(
    desktopAppDescriptor,
    new AvaloniaDesktopLaunchOptions
    {
        UseIsolatedBuildOutput = true
    });
```

The isolated mode is opt-in and should be used only when the default in-place build path is operationally noisy.

## 10. When headless shouldn't cover everything

If the application is hard to reset in-process, a normal strategy is:

- `Headless` covers smoke + critical deterministic flows;
- desktop-only unstable paths remain in `FlaUI`;
- after every added headless scenario, re-check repeated launch stability.

---

<a id="русская-версия"></a>

## 11. Recorder persistence and generated pages

Recorder captures UI-affine context and a fixed step snapshot before scheduling project scanning, C# generation and file writes on a worker. Save and autosave remain serialized. A successful Save acknowledges only its captured content revision: a newer recording change keeps its pending autosave; unchanged validation does not create a new dirty revision. Recovery validates the payload structure before replacing the journal; existing valid autosave files keep the same format.

The `[UiControl]` source generator supports non-generic, non-file-local, top-level `partial` pages derived from `UiPage`. It preserves their accessibility and abstract/sealed intent. Generic, file-local, nested and non-partial declarations receive diagnostics instead of a generated incompatible type. Pages with the same short name in different namespaces have distinct deterministic source hints, and locator strings are emitted as escaped C# literals.

## 12. Visibility and read-only cells

In **Check**, choose **Visible** for a control or column header, or **Read-only** for a cell. Select True or False. **Wait until** replaces the immediate assertion with a wait. To check a hidden target, record it while visible, change the expectation to False in **Edit**, then place the step after the action that hides it.

Use a page locator, the grid catalog and the complete row identity. If a typed control can disappear from the automation tree, publish its actual root type with its visibility. No interaction with the control is required. Missing peers, offscreen elements and disabled controls cannot prove that a target is hidden or read-only. Where UI Automation cannot report the actual state, bind a dedicated source with `WithStateSource`. The [sample](../../sample/DotnetDebug.Avalonia/GridPresentationFixture.State.cs) and its [shared page](../../sample/DotnetDebug.AppAutomation.Authoring/Pages/GridStatePage.cs) show both ends of the contract.

If a layout hides a column by removing it from `Columns`, keep its key in the grid catalog and publish `UiStateFact.Column("GridId", "Volume", false)` in the current ready snapshot. Both `ReadIsVisible` and `WaitUntilIsVisible` use that fact. A missing column or UIA header alone does not establish that it is hidden.

## 13. Wait for appearance or removal

While recording, select **Check**, point to the control, choose **Exists…**, then **True** (appearance, default) or **False** (removal) and **Add**. **Edit** changes the expectation. Capture a transient control while it is present, then move the wait after the action that removes it. **Ctrl+Shift+F** still records the positive wait directly.

`Page.WaitUntilExists(p => p.Status, false)` does not require the control to appear first. Hidden, disabled or offscreen controls still exist. Headless checks attached controls. UI Automation may omit hidden controls entirely, so FlaUI requires explicit confirmation of absence via `WithStateSource` and `UiStateFact.Absent`. A missing fact, stale snapshot or missing window is not confirmation. See the [publisher](../../sample/DotnetDebug.Avalonia/MainWindow.axaml.cs) and [binding](../../sample/DotnetDebug.AppAutomation.Authoring/Pages/MainWindowPage.cs).

## 14. Single-element state and virtualized controls

Instead of two separate IDs in `WithStateSource`, reserve the unused ItemStatus of an existing accessible ancestor using `UiStatePublisher.Attach`. Bind the same ID with `WithElementStateSource`. Provide only technical identities and current UI facts, never text field contents. Wire loading and collection changes on the UI thread, invalidate external changes explicitly, and dispose the binding when the view is retired. The [sample](../../sample/DotnetDebug.Avalonia/GridPresentationFixture.State.cs) demonstrates both contracts.

`resolver.WithVirtualizedSearch("OptionsScroll", automationIdPrefix: "Option:")` applies only to exact AutomationId lookups within the caller's explicit parent scope. Use `propertyNames: new[] { "Last" }` instead of a prefix to narrow it to specific page properties. The page can use ordinary `SetChecked` and `WaitUntilIsChecked`; a missing virtual peer alone does not prove removal. See the [shared page](../../sample/DotnetDebug.AppAutomation.Authoring/Pages/VirtualizedSearchPage.cs).

## Русская версия

[English](#appautomation-advanced-integration) | **Русский**

Этот документ описывает случаи, которые выходят за рамки краткого руководства.

## 1. Вложенное решение и поиск корня репозитория

Если решение лежит в `src/`, не встраивайте сведения о структуре каталогов в переиспользуемые пакеты. Храните это в `*.AppAutomation.TestHost`.

Используйте `AvaloniaDesktopAppDescriptor` + `AvaloniaDesktopLaunchHost`:

```csharp
private static readonly AvaloniaDesktopAppDescriptor DesktopApp = new(
    solutionFileNames: ["MyApp.sln"],
    desktopProjectRelativePaths: ["src\\MyApp.Desktop\\MyApp.Desktop.csproj"],
    desktopTargetFramework: "net8.0",
    executableName: "MyApp.Desktop.exe");
```

## 2. Повторные запуски `Headless`

Если AUT хранит статическое состояние, используйте:

- `BeforeLaunchAsync` для сброса;
- `CreateMainWindowAsync` для асинхронной инициализации;
- `TemporaryDirectory` для изолированных файлов.

Пример:

```csharp
return AvaloniaHeadlessLaunchHost.Create(
    async cancellationToken =>
    {
        await ResetStaticStateAsync(cancellationToken);
        return MyBootstrap.CreateMainWindow();
    },
    beforeLaunchAsync: cancellationToken =>
    {
        PrepareIsolatedWorkspace();
        return ValueTask.CompletedTask;
    });
```

## 3. Изолированные настройки и временные файлы

`TemporaryDirectory` нужен для:

- временного файла настроек JSON;
- временного состояния базы данных и файловой системы;
- артефактов отдельного запуска.

Пример:

```csharp
using var temp = TemporaryDirectory.Create("MyAppAutomation");
var settingsPath = temp.WriteTextFile("settings\\Settings.json", json);
```

## 4. Launch scenarios и preflight

Если вашему smoke-сценарию нужен детерминированный signed-in или server-backed state, используйте `AutomationLaunchScenario<TPayload>` и читайте его через `AutomationLaunchContext`.

Пример для desktop:

```csharp
var scenario = new AutomationLaunchScenario<MyLaunchState>("SignedInSmoke", state);
return AvaloniaDesktopLaunchHost.CreateLaunchOptions(
    desktopAppDescriptor,
    scenario,
    new AvaloniaDesktopLaunchOptions());
```

Пример для headless:

```csharp
var scenario = new AutomationLaunchScenario<MyLaunchState>("SignedInSmoke", state);
return AvaloniaHeadlessLaunchHost.Create(
    static () => MyAppBootstrap.CreateMainWindow(),
    scenario);
```

Читайте `AutomationLaunchContext` внутри `BeforeLaunchAsync`, `CreateMainWindow` или `CreateMainWindowAsync`. В headless-режиме ambient override ограничен launch-callback'ами, чтобы параллельные сценарии не перетекали друг в друга.

Для обязательных входов собирайте одну агрегированную диагностику до запуска:

```csharp
AutomationPreflight.Create("MyApp login smoke")
    .RequireEnvironmentVariable("MYAPP_TEST_SERVER_URL")
    .RequireEnvironmentVariable("MYAPP_TEST_LOGIN", secret: true)
    .RequireEnvironmentVariable("MYAPP_TEST_PASSWORD", secret: true)
    .ThrowIfInvalid();
```

Если запуск падает, AppAutomation повторно выбрасывает исходное исключение запуска. Если cleanup тоже падает, вторичная ошибка прикрепляется через `exception.Data["AppAutomation.CleanupException"]`.

## 5. Составные элементы управления

Если виджет не укладывается во встроенный `UiControlType`, не переписывайте весь резолвер среды выполнения.

Правильный порядок:

1. попробовать решить сценарий упрощением данных;
2. если нельзя, использовать `WithAdapters(...)`;
3. если сценарий похож на поиск с выбором, сначала использовать `WithSearchPicker(...)`.

Пример встроенного пути:

```csharp
var resolver = new FlaUiControlResolver(window, conditionFactory)
    .WithSearchPicker(
        "ServerPicker",
        SearchPickerParts.ByAutomationIds(
            "ServerPickerInput",
            "ServerPickerResults",
            applyButtonAutomationId: "ServerPickerApply"));
```

Пример свойства страницы:

```csharp
private static UiControlDefinition ServerPickerDefinition { get; } =
    new("ServerPicker", UiControlType.AutomationElement, "ServerPicker", UiLocatorKind.AutomationId, FallbackToName: false);

public ISearchPickerControl ServerPicker => Resolve<ISearchPickerControl>(ServerPickerDefinition);
```

Если нестандартный popup не предоставляет обычный `ComboBox` или `ListBox`, до подключения Recorder зарегистрируйте hint логического picker и источник подтверждённого выбора:

```csharp
var selectionSource = new RecorderSearchPickerSelectionSource();
options.SearchPickerHints.Add(new RecorderSearchPickerHint(
    "CustomPicker",
    SearchPickerParts.ByAutomationIds("CustomPickerInput", "CustomPickerResults")));
options.SearchPickerSelectionSources.Add(selectionSource);

// Вызвать синхронно в UI-потоке после commit и до очистки popup.
selectionSource.ConfirmSelection(searchInput, resultsRoot, selectedDisplayText);
```

При простом вводе или закрытии popup `ConfirmSelection` не вызывается. Воспроизведение по-прежнему разрешает логический `ISearchPickerControl`; Headless-потребитель может связать его с ViewModel через `IUiControlAdapter` без popup-контролов.

Части составного контрола наследуют `Scope` логического владельца: locator части не разрешает поиск в другой карточке. Для detached popup нужен существующий явный scope либо доказанная провайдером принадлежность. Если принадлежность в объявленном scope установить нельзя, поиск завершается отказом, а не выбирает первое совпадение окна.

## 6. Динамические селекторы и selector contract

Держите один selector contract для обоих runtime:

- `AutomationId` обязателен для primary controls;
- `AutomationProperties.Name` нужен для `WaitUntilName*`;
- повторяющиеся сущности должны использовать параметризованные id вроде `MessageItem_{id}` или `Row_{key}`.

Полный контракт: [selector-contract.md](selector-contract.md)

## 7. Внутренние источники пакетов и стратегия выбора источников

Если в организации запрещён прямой `nuget.org`:

- настройте внутреннее зеркало в `NuGet.Config`;
- держите `PackageReference` на `AppAutomation.*`;
- не переходите на зависимость через исходный код только потому, что источник пакетов не настроен.

`appautomation doctor` должен видеть корректный `NuGet.Config` до начала работ по интеграции.

## 8. Готовность и повторные попытки

Используйте вспомогательные методы фреймворка:

- `WaitUntil(...)`
- `WaitUntilAsync(...)`
- `RetryUntil(...)`

Но не подменяйте ими плохие селекторы. Если элемент стабильно находится только через повторные попытки, сначала исправьте `AutomationId`.

`UiWait` проверяет отмену до первого чтения и после callbacks. Пауза ограничивается остатком монотонного таймаута. Уже начатый callback принудительно не прерывается, но его поздний результат не считается успехом; новое чтение после deadline или отмены не начинается. `TryUntil` возвращает неуспех, `Until` бросает `TimeoutException`, отмена остаётся `OperationCanceledException`.

## 9. Изолированный desktop build output

Если design-time tooling или параллельные раннеры блокируют каталог вывода AUT, включайте isolated desktop build output:

```csharp
return AvaloniaDesktopLaunchHost.CreateLaunchOptions(
    desktopAppDescriptor,
    new AvaloniaDesktopLaunchOptions
    {
        UseIsolatedBuildOutput = true
    });
```

Этот режим opt-in и нужен только там, где стандартная in-place сборка создаёт операционный шум.

## 10. Когда `Headless` не должен покрывать всё

Если приложение трудно сбрасывать внутри процесса, нормальная стратегия такая:

- `Headless` покрывает сценарии быстрой проверки и критичные детерминированные сценарии;
- нестабильные пути, доступные только в настольном режиме, остаются в `FlaUI`;
- после каждого добавленного сценария `Headless` заново проверяйте стабильность повторных запусков.

## 11. Строки без бизнес-Id и текст сложных ячеек

### Ключ конкретного объекта строки

Если строки имеют устойчивый бизнес-Id, продолжайте использовать `IdentifyRowsBy("Id")`.
Для пустых или одинаковых строк без такого Id доступен явный opt-in:

```csharp
var grid = GridAutomationDefinition.ByAutomationIds("ComponentsGrid", "ComponentsGrid", "ComponentsGrid")
    .WithColumns(
        GridColumnDefinition.ObjectKey("RowKey"),
        GridColumnDefinition.Auto("Product"),
        GridColumnDefinition.Auto("Volume").AsValue(GridCellValueKind.Number))
    .IdentifyRowsBy("RowKey");
```

`RowKey` — логическое имя скрытого источника, не новое свойство модели. `GridRowObjectKey.Get(row)` выдаёт ключ по ссылке
на объект; одинаковые `record`-значения не объединяются. Редактирование, перестановка и пересоздание визуального контейнера
не меняют ключ. Registry не добавляет данные в модель/JSON и не удерживает удалённые объекты.

В приложении включите `GridRowObjectKeyPublication.IsEnabled` на **реальных контейнерах строк этой таблицы**.
Механизм из `AppAutomation.Recorder.Avalonia` публикует ключ текущего `DataContext` в `AutomationProperties.ItemStatus`
и не требует активной записи. Не применяйте его к заголовкам, ячейкам или строкам с уже опубликованным бизнес-Id.
Обычный binding-конвертер для этой задачи недостаточен: смена контекста на равный `record` может не вызвать уведомление binding.

Ключ не исправляет ошибочный контекст самого native control. Если после переработки контейнера его индекс уже относится к новой
строке, а `CellData.Row`/`DataContext` всё ещё содержат прежний объект, библиотека должна отказать, а не выбрать value-equal
соседа. Такой случай обнаружен у Eremex при переработке большого набора одинаковых пустых records; исправлением Eremex этот
механизм не является. Корректное соответствие row context фактическому объекту остаётся условием интеграции.

Если Recorder подключён условно, регистрируйте соответствующий row style в automation-bootstrap под тем же
`#if APPAUTOMATION_RECORDER`. Не добавляйте безусловную XAML-ссылку на отсутствующий assembly в обычную сборку приложения.
Например, к уже существующему scoped row style добавляется:

```csharp
#if APPAUTOMATION_RECORDER
rowStyle.Setters.Add(new Setter(GridRowObjectKeyPublication.IsEnabledProperty, true));
#endif
```

Recorder, Headless и UIA-публикация должны использовать этот **общий** owner ключа.
Если приложение публикует полный выбор/текущий view через `GridRowSelectionValue.ToAutomationValue`, для `ObjectKey`-колонки
оно также вызывает `GridRowObjectKey.Get(item)`, а не читает одноимённое свойство VM. Logical column в snapshot и каталоге должна совпадать.
Полный текущий view позволяет FlaUI проверить отсутствие дубликатов без обхода всех viewport.
Для записи множественного выбора со строками вне viewport публикуйте полный выбор на корне грида. Recorder сверяет его
с фактическим набором выбранных объектов. У материализованных строк (роль `DataItem` или включённая публикация ключа)
ключ проверяется на самом контейнере. Панель деталей с тем же `DataContext` контейнером строки не считается.
Нет полного доказательства текущей выборки — нет успешной операции по предположению об уникальности.

В начале каждого запуска тест получает новый runtime selector:

```csharp
var previous = GridRowKeyReader.CaptureFirst(Page.ComponentsGrid);
// После штатного добавления одной пустой строки:
var added = GridRowKeyReader.CaptureFirst(Page.ComponentsGrid, new[] { previous });
```

Исключать нужно все прежние строки, а не только одну, если их несколько. Ключи не переносятся между процессами и новыми
экземплярами после reload/клонирования. Старый selector должен вернуть not found, а не выбрать похожую строку.
Для нового объекта требуется явный новый capture. Два появления того же reference в текущем view неоднозначны.

В Recorder задайте явный источник runtime-строки через Remember → Edit → `Current table row`.
Последующие Check/Copy/Edit/Select/Open и формулы используют этот anchor. Без такого источника новый ObjectKey workflow
не экспортирует GUID из записи и не подставляет произвольную первую строку. Сами object keys никогда не являются replay-литералами.

### Отображаемый текст отдельно от значения

Если приложение уже публикует пользовательский текст реальной ячейки в UIA `Name`, его можно читать одинаково в Recorder,
Headless и FlaUI:

```csharp
GridColumnDefinition.Auto("Components").AtRuntime("Компоненты").ReadDisplayedText();
GridColumnDefinition.Auto("ProductionRate").AtRuntime("Производительность")
    .AsValue(GridCellValueKind.Text).ReadDisplayedText();
```

Формат, единицы, подписи и порядок элементов определяет приложение. Библиотека не склеивает произвольные дочерние `TextBlock`
и не считает `collection.ToString()` отображением шаблона. Пустой опубликованный `Name` допустим; отсутствие доступной
ячейки/источника или неоднозначность не подменяются пустым результатом. Неправильно опубликованный пустой `Name` должен
выявляться интеграционными тестами приложения.

В этом режиме `DisplayValueFrom`/`FormatWith` не применяются одновременно и колонка не используется как identity.
Доступный `RawValue` сохраняется независимо от `DisplayText`: например, `12.345m` и `12,3 кг/час`.
Чтение ничего не округляет и не записывает в бизнес-модель. FlaUI не восстанавливает исходную точность из округлённой подписи:
если отдельного semantic UIA-значения нет, это display-only представление. Для строгих числовых проверок используйте доступный
семантический источник, а не подпись с единицей. Обычные Number/Date/DateTime/Reference/Boolean колонки без opt-in не меняются.

### Миграция адаптера рецептов ARM

Подключение выполняет владелец ARM; изменения его кода не входят в реализацию библиотеки.

1. В таблице компонентов заменить скрытую колонку `AutomationRowKey` на `ObjectKey("RowKey")` и identity на `RowKey`;
   публикацию на реальном row заменить общим `GridRowObjectKeyPublication`. В основной таблице рецептов оставить настоящий `Id`.
2. Согласовать `GridSelectionAutomation`/полный UIA snapshot с новым источником и логическим именем ключа.
3. Только колонки `Components` и `ProductionRate` перевести на `ReadDisplayedText`, убрав их прежние `DisplayValueFrom`/`FormatWith`.
4. Сохранить UI-форматирование производительности (`CustomColumnDisplayText`/`UnitDisplayTextFormatter`) и публикацию этого текста в `Name`.
5. Убрать зависимость `RecipeGridCellDisplayTextConverter` от `AutomationComponentsText`: публиковать подписи списка через UI/automation-слой,
   используя то же представление, что показывает шаблон. **Сам converter не удалять**, пока его не заменяет проверенная эквивалентная UIA-публикация.
6. После проверки нового подключения удалить из VM `AutomationComponentsText`, `AutomationProductionRateText`, `AutomationRowKey`,
   старый helper `PresentationRowIdentity` и только соответствующие им исключения в `ComparisonUtils`.
7. Проверить обычную сборку без Recorder, UI шаблонов и существующие ARM сценарии записи/Headless/FlaUI.
   Зелёные собственные тесты AppAutomation сами по себе не подтверждают такую интеграцию.

### Составной редактор времени

Для подтверждаемого `TimePickerPresenter`, который открывается нажатием на input,
см. [parts, точное UI-значение и протокол владения popup](time-pickers.md).
Это opt-in общего `WithTimePicker`; подключение конкретного host и его UIA-публикации
остаётся отдельным этапом интеграции.

## 12. Сохранение Recorder и генерируемые страницы

Recorder фиксирует UI-контекст и снимок шагов до передачи scan проекта, генерации C# и записи файлов рабочему потоку. Save и autosave по-прежнему выполняются последовательно. Успешный Save подтверждает только захваченную ревизию содержимого: новое действие сохраняет ожидающий autosave, а неизменная повторная валидация не создаёт dirty-ревизию. Структура recovery payload проверяется до замены журнала; формат валидных прежних autosave не меняется.

Генератор `[UiControl]` поддерживает top-level `partial` страницы `UiPage`, не являющиеся generic или file-local, сохраняя accessibility и намеренные abstract/sealed. Для generic, file-local, nested и non-partial выдаётся диагностика, а не несовместимый тип. Страницы с одинаковым коротким именем в разных namespace получают разные детерминированные hint-имена; locator-строки выводятся с корректным C#-экранированием.

## 13. Видимость и режим чтения ячейки

В **Check** выберите **Visible** для элемента или заголовка столбца, **Read-only** — для ячейки. Укажите True или False. Без галочки **Wait until** проверка выполняется сразу, с галочкой — ждёт заданного состояния. Если цель уже скрыта, запишите её в видимом состоянии, в **Edit** выберите False и переместите шаг после действия, которое её скрывает.

```csharp
Page.WaitUntilIsVisible(static page => page.SaveButton, false);
Page.WaitUntilIsVisible(static page => page.Table, "Volume", true);
await Assert.That(Page.ReadIsReadOnly(static page => page.Table, row, "Unit")).IsEqualTo(true);
```

- `row` — ранее привязанный ключ конкретной строки. Для составного ключа нужны все поля из `IdentifyRowsBy`. Номер строки и текст заголовка не являются адресом.
- `IsVisible` проверяет видимость элемента с учётом родителей или столбца в готовой таблице, а не попадание в экран. У таблицы может быть ноль строк. `IsReadOnly` проверяет режим самой ячейки без открытия редактора, а не доступность таблицы.
- Если разметка скрывает столбец, удаляя его из `Columns`, оставьте ключ в каталоге таблицы и публикуйте `UiStateFact.Column("GridId", "Volume", false)` в актуальном готовом снимке. Этот факт читают и `ReadIsVisible`, и `WaitUntilIsVisible`. Одного отсутствия столбца или его заголовка в UIA недостаточно.
- Headless может прочитать видимость элемента и однозначно найденного столбца напрямую. Во FlaUI отсутствие элемента или заголовка в UIA не отличает скрытие от виртуализации. Для скрытых целей во FlaUI, столбцов во FlaUI и правил отдельных ячеек в обоих режимах подключите источник состояния.

```csharp
var resolver = innerResolver.WithGridAutomation(catalog)
    .WithStateSource("StateScope", "StateStatus", nameof(MyPage.Table), nameof(MyPage.SaveButton));
```

Укажите имена свойств страницы при регистрации, а в фактах — фактические AutomationId. Разместите отдельный доступный UIA-узел `StateStatus` рядом с целями внутри общего предка `StateScope`. Не перезаписывайте ItemStatus самой таблицы и её заголовков. Обновляйте состояние по изменению свойств, правил редактирования и состава выборки, включая начало загрузки (`Ready = false`) и её завершение.

```csharp
// Если peer скрытого элемента исчезает, укажите тип фактического корня, а не поля страницы.
var state = new UiStateSnapshot("StateScope", instanceId, ++revision, ready,
[
    UiStateFact.Visible("SaveButtonId", saveButton.IsEffectivelyVisible, UiControlType.Button),
    UiStateFact.Visible("GridId", grid.IsEffectivelyVisible, UiControlType.Grid),
    UiStateFact.Column("GridId", "Volume", volumeColumn.IsVisible),
    UiStateFact.Cell("GridId", row, "Unit", effectiveReadOnly, matchCount)
]);
AutomationProperties.SetItemStatus(scope, state.Stamp);
AutomationProperties.SetItemStatus(status, state.ToAutomationValue());
```

`instanceId` уникален для экземпляра владельца; `revision` возрастает при изменениях. Публикуйте только нужные технические ключи, без содержимого ячеек. `matchCount` — число совпадений **во всей текущей выборке**, включая строки за экраном. Не выводите режим ячейки только из флага столбца, если действует правило для строки. При отсутствии факта исполнитель не подставит False. См. [стенд](../../sample/DotnetDebug.Avalonia/GridPresentationFixture.State.cs) и [общий сценарий](../../sample/DotnetDebug.AppAutomation.Authoring/Pages/GridStatePage.cs).

## 14. Ожидание появления и удаления

При записи нажмите **Check**, укажите элемент в приложении и выберите **Exists…**. Оставьте **True** для появления или выберите **False** для удаления, затем **Add**. Если индикатор исчезает быстро, укажите его заранее и переместите шаг после действия, которое его удалит. Значение можно изменить в **Edit**. **Ctrl+Shift+F** по-прежнему добавляет ожидание появления без диалога.

```csharp
Page.WaitUntilExists(static page => page.DelayedStatusLabel);
Page.WaitUntilExists(static page => page.DelayedStatusLabel, false);
```

Это два отдельных примера. Для False не нужно сначала ждать True. Шаг не доказывает завершение операции, которая ещё не успела начаться. Существующие вызовы с числом вторым аргументом задают таймаут, как прежде. Лимит по умолчанию — 5000 мс.

Headless ищет присоединённые элементы, включая скрытые. В UI Automation скрытый элемент может пропасть из дерева. Поэтому во FlaUI одного отсутствия узла недостаточно: для False подключите источник состояния по **AutomationId**. Укажите адрес реального корня, а не произвольное имя поля. Пример для [стенда](../../sample/DotnetDebug.Avalonia/MainWindow.axaml.cs):

```csharp
// При настройке страницы
resolver = resolver.WithStateSource("DelayedStatusScope", "ShowDelayedStatusButton", "DelayedStatusLabel");

// В приложении: при создании области и каждом изменении состава/видимости
var fact = label is null
    ? UiStateFact.Absent("DelayedStatusLabel", UiControlType.Label)
    : UiStateFact.Visible("DelayedStatusLabel", label.IsEffectivelyVisible, UiControlType.Label);
var snapshot = new UiStateSnapshot("DelayedStatusScope", instanceId, ++revision, true, [fact]);
AutomationProperties.SetItemStatus(status, snapshot.ToAutomationValue());
AutomationProperties.SetItemStatus(scope, snapshot.Stamp);
```

Публикуйте `Absent` только после удаления последнего экземпляра. Для скрытого или отключённого контрола публикуйте его фактическую видимость. Отсутствие факта, устаревшие данные, потеря окна и ошибка поиска не подтверждают удаление. Если элемент только скрывается, выбирайте **Visible… → False**.

## 15. Состояние на существующем элементе

Вместо двух узлов из предыдущего примера выберите **существующую** доступную в UIA область с постоянным AutomationId, например `CardScope`. Выделите для неё свободный ItemStatus. Не используйте для этого поле с привязкой, даже если его значение сейчас пусто.

```csharp
// В представлении Avalonia, namespace AppAutomation.Recorder.Avalonia
var binding = UiStatePublisher.Attach(panel,
    isReady: () => !loader.IsLoading && !loader.HasError,
    read: ReadFacts,
    watch: w => w.Observe(loader, grid, column)
        .ObserveCollection(() => grid.Columns)
        .ObserveCollection(() => grid.ItemsSource as INotifyCollectionChanged));

// Одинаково для Headless и FlaUI, namespace AppAutomation.Abstractions
resolver = resolver.WithElementStateSource("CardScope", "Table", "Card", "Panel");
```

`ReadFacts` — функция приложения, возвращающая `IEnumerable<UiStateFact>`. Она сообщает о реальном состоянии адресованных контролов: например, `UiStateFact.Absent("CardTab", UiControlType.TabItem)` после закрытия вкладки или `UiStateFact.Column("TableGrid", "Volume", false)` для известной удалённой колонки. Строки в регистрации — **имена свойств страницы**, в фактах — **AutomationId**. Для ячейки передавайте полный устойчивый ключ и число совпадений; в новый пакет попадает отпечаток ключа. Не используйте пользовательский текст и секреты как идентификаторы. Не публикуйте объект данных или его значения.

Работайте в UI-потоке. При замене коллекции наблюдайте также владельца свойства. По сигналам вне `Observe` вызывайте `binding.Invalidate()` сразу при изменении исходных данных. При выгрузке области рабочие подписки снимаются, при повторной загрузке создаётся новый экземпляр публикации. При окончательном закрытии вызовите `binding.Dispose()`. До готовности, при ошибке чтения или потере владельца старый ответ не используется. Издатель не заменяет чужое значение. Старые пары `WithStateSource` продолжат работать; меняйте публикацию и чтение конкретной области вместе.

## 16. Поиск перед обращением к флажку

```csharp
// Под внешним резолвером, который задаёт definition.Scope активной карточки:
resolver = resolver.WithVirtualizedSearch("OptionsScroll", automationIdPrefix: "Option:");
// Альтернатива префиксу: propertyNames: new[] { "First", "Last" }
Page.WaitUntilIsChecked(p => p.Last, false);
Page.SetChecked(p => p.Last, true);
```

Укажите AutomationId **самого ScrollViewer** (во FlaUI требуется ScrollPattern). Область поиска задаёт родительский `UiControlScope`, а не всё окно. Префикс выбирает правило, не заменяет полное совпадение ID. Для поиска допускается прокрутка всего диапазона до изменения флажка, чтобы обнаружить дубли. При смене карточки, неоднозначности или невозможности подтвердить движение операция завершается ошибкой. Проверка исчезновения не прокручивает список: для ещё не созданного виртуализированного элемента без явного факта отсутствие не подтверждается.
