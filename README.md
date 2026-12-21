# AppAutomation

[English](#appautomation) | [Русский](#-русская-версия)

[![NuGet Version](https://img.shields.io/nuget/v/AppAutomation.Abstractions?label=NuGet%20(AppAutomation.Abstractions))](https://www.nuget.org/packages/AppAutomation.Abstractions)

`AppAutomation` is a framework for UI automation of Avalonia desktop applications. The target consumer flow is:

1. You integrate the framework via NuGet, not by downloading source code;
2. You create the canonical test topology with a single command;
3. You write page objects and shared scenarios once;
4. You run the same scenarios in both `Headless` and `FlaUI`.

The resulting structure of a consumer repository should look like this:

```text
tests/
  MyApp.UiTests.Authoring/
  MyApp.UiTests.Headless/
  MyApp.UiTests.FlaUI/
  MyApp.AppAutomation.TestHost/
```

`Authoring` owns page objects and shared tests. `Headless` and `FlaUI` only run these scenarios through different runtime adapters.

## Compatibility

Supported baseline:

| Component | Support |
| --- | --- |
| `AppAutomation.Abstractions` | `net8.0+` |
| `AppAutomation.Session.Contracts` | `net8.0+` |
| `AppAutomation.TUnit` | `net8.0+` |
| `AppAutomation.TestHost.Avalonia` | `net8.0+` |
| `AppAutomation.Avalonia.Headless` | `net8.0`, `net10.0` |
| `AppAutomation.Recorder.Avalonia` | `net8.0`, `net10.0` |
| `AppAutomation.FlaUI` | `net8.0-windows7.0`, `net10.0-windows7.0` |
| `FlaUI` runtime | Windows only |
| Template package | `dotnet new` |
| CLI tool | `.NET tool`, command `appautomation` |

Full matrix: [docs/appautomation/compatibility.md](docs/appautomation/compatibility.md)

Physical mouse gestures and cursor restoration: [pointer input](docs/appautomation/pointer-input.md).

## Codex skill for AppAutomation

The [AppAutomation skill](skills/appautomation/SKILL.md) guides an agent from an Avalonia project with no UI tests to a working `Authoring`/`Headless`/`FlaUI` setup, shared user scenarios, diagnostics, and visual review using real PNGs from Headless tests. It is an **agent workflow**; the NuGet packages, template, and CLI below are still required in the consumer project. Invoke it as `$appautomation`, for example: “`$appautomation Add a Headless UI test for the login flow and show me the resulting screen.`”

Install the skill for the current Codex user from the [latest release](https://github.com/Kibnet/AppAutomation/releases/latest) in PowerShell:

```powershell
$appAutoSkillsRoot = if ([string]::IsNullOrWhiteSpace($env:CODEX_HOME)) {
    Join-Path ([Environment]::GetFolderPath("UserProfile")) ".codex\skills"
} else {
    Join-Path $env:CODEX_HOME "skills"
}
$appAutoSkillDir = Join-Path $appAutoSkillsRoot "appautomation"
if (Test-Path -LiteralPath $appAutoSkillDir) { throw "AppAutomation skill already exists: $appAutoSkillDir" }
$appAutoArchive = Join-Path ([System.IO.Path]::GetTempPath()) ("appautomation-skill-" + [Guid]::NewGuid().ToString("N") + ".zip")
Invoke-WebRequest "https://github.com/Kibnet/AppAutomation/releases/latest/download/appautomation-skill.zip" -OutFile $appAutoArchive
New-Item -ItemType Directory -Path $appAutoSkillsRoot -Force | Out-Null
Expand-Archive -LiteralPath $appAutoArchive -DestinationPath $appAutoSkillsRoot
if (-not (Test-Path -LiteralPath (Join-Path $appAutoSkillDir "SKILL.md"))) { throw "Skill archive layout is invalid" }
Get-Content -LiteralPath (Join-Path $appAutoSkillDir "SKILL.md") -TotalCount 5
```

For a pinned version, replace `/latest/download/` with `/download/v1.8.0/` (or another published tag). To update, inspect and preserve any local edits in `$appAutoSkillDir`, remove only that skill directory, then repeat the installation. Codex discovers the installed skill on the next turn/new session.

## Fast Path

The commands below use the latest version available from your configured feed.
The generated AppAutomation package references also float to the latest available version by default.

### 1. Install template package

```powershell
dotnet new install AppAutomation.Templates
```

### 2. Install CLI tool

Recommended local tool manifest in the consumer repo:

```powershell
dotnet new tool-manifest
dotnet tool install AppAutomation.Tooling
```

Fallback global install:

```powershell
dotnet tool install --global AppAutomation.Tooling
```

### 3. Generate canonical topology

From the root of your consumer repository:

```powershell
dotnet new appauto-avalonia --name MyApp
```

Explicit floating package-version override:

```powershell
dotnet new appauto-avalonia --name MyApp --AppAutomationVersion "*"
```

The template will create:

- `tests/MyApp.UiTests.Authoring`
- `tests/MyApp.UiTests.Headless`
- `tests/MyApp.UiTests.FlaUI`
- `tests/MyApp.AppAutomation.TestHost`
- `APPAUTOMATION_NEXT_STEPS.md`

### 4. Run doctor immediately

If the tool is installed via local manifest:

```powershell
dotnet tool run appautomation doctor --repo-root .
```

If the tool is installed globally:

```powershell
appautomation doctor --repo-root .
```

`doctor` checks:

- whether canonical topology exists;
- whether you've switched to source dependency instead of `PackageReference`;
- whether generated scaffold still contains placeholder values;
- whether `TargetFramework` is compatible;
- whether `NuGet.Config` exists anywhere under the repository root;
- whether SDK is pinned via `global.json`.

## What to do in consumer repo after generation

The template creates the correct topology, but cannot know your AUT-specific bootstrap. Next, you need to do exactly the following things.

### 1. Fill in the real launch/bootstrap in `TestHost`

File:

```text
tests/MyApp.AppAutomation.TestHost/MyAppAppLaunchHost.cs
```

You need to replace placeholder values:

- solution file name;
- relative path to desktop `.csproj`;
- `TargetFramework` of AUT;
- desktop executable name;
- `AvaloniaAppType` used by generated headless hooks;
- `CreateHeadlessLaunchOptions()` with real `Window` creation.

Framework helpers that are already available out of the box:

- `AppAutomation.TestHost.Avalonia.AvaloniaDesktopLaunchHost`
- `AppAutomation.TestHost.Avalonia.AvaloniaHeadlessLaunchHost`
- `AppAutomation.TestHost.Avalonia.TemporaryDirectory`

### 2. Set `AutomationId` in the application

Minimum for the first iteration:

- root window;
- main tabs / navigation anchors;
- critical input/button/result controls;
- key child controls for composite widgets.
- explicit `AutomationProperties.Name` for controls you assert via `WaitUntilName*`.

Example:

```xml
<TabControl automation:AutomationProperties.AutomationId="MainTabs">
  <TabItem automation:AutomationProperties.AutomationId="SmokeTabItem" />
</TabControl>
```

### 3. Connect Headless session hooks

File:

```text
tests/MyApp.UiTests.Headless/Infrastructure/HeadlessSessionHooks.cs
```

The generated hooks start `RenderedHeadlessAppBuilder` and call `HeadlessRuntime.SetSession(...)`. Replace the placeholder `MyAppAppLaunchHost.AvaloniaAppType` in `TestHost`; the builder uses it to enable pixel rendering for screenshots.

### 4. Describe page objects and shared scenarios

In the `Authoring` project you:

- declare `[UiControl(...)]` for simple controls;
- manually add composite abstractions if necessary;
- write shared scenarios once.

### Optional: bootstrap scenarios with the Avalonia recorder

If you want to reduce the first manual authoring pass, attach `AppAutomation.Recorder.Avalonia` to your AUT and let it generate `Authoring` partials instead of runtime-specific tests.

- Keep page classes `partial`.
- Keep the shared scenario base class `partial` too, because recorder output is emitted as an extra partial with `[Test]` methods.
- Prefer stable `AutomationId`; `Name` locators are opt-in and intentionally treated as a weaker fallback.
- Recorder keeps one `<Page>.RecorderControls.g.cs` beside the Page source and appends tests to one `<ScenarioClass>.RecorderScenarios.g.cs` per destination; the source generator merges all Page partials into one `<Page>.UiControls.g.cs`, while `Export...` changes only the scenario destination.
- Invalid or ambiguous steps can stay visible in overlay preview for debugging, but they are skipped on save and reported as `persisted/skipped`.
- The overlay keeps a step journal with `Remove`, `Ignore`, `Retry`, and `Copy` actions, so you can clean up a recording session without restarting it.
- Save and export are single-flight operations: while a save/export is running, the overlay shows a busy summary and blocks duplicate save/export clicks.
- The recorder UI is hosted in a separate opaque window, so it no longer follows or overlays the AUT window.
- `Check` records typed TUnit assertions for equality/inequality and empty/non-empty values, or compares with a replay-time checkpoint; configured composite and grid parts resolve to their logical control.
- Date steps can remain exact or be changed in the journal to `DateTime.Today ± days`; range boundaries are configured independently.
- Hotkeys, overlay behavior, selector validation, and custom assertion capture are configurable through `AppAutomationRecorderOptions`.

To choose an existing scenario class at runtime, opt in to project discovery:

```csharp
var recorderOptions = new AppAutomationRecorderOptions
{
    AuthoringProjectDirectory = authoringProjectDirectory,
    PageNamespace = "MyApp.UiTests.Authoring.Pages",
    PageClassName = "MainWindowPage",
    ScenarioName = "RecordedSmoke",
    ScenarioSelection = new RecorderScenarioSelectionOptions
    {
        IsEnabled = true,
        ScenarioNamespaceRoot = "MyApp.UiTests.Authoring.Tests",
        OutputSubdirectoryRoot = "Recorded"
    }
};
```

The overlay scans source `partial` classes under the namespace root, including generic classes, and keeps `Record` disabled until a destination and valid scenario name are selected. It never silently falls back to another class: save/autosave revalidate the selected source class, and later saves to the same destination append another unique `[Test]` method to its recorder-owned canonical partial. A relative output root is resolved below the authoring project; an absolute root remains absolute. `Export...` still writes directly to the explicitly chosen folder. Existing preset `ScenarioNamespace`, `ScenarioClassName`, `ScenarioName`, and `OutputSubdirectory` configuration remains supported when interactive selection is disabled.

Reference smoke path in this repository:

```powershell
$env:APPAUTOMATION_RECORDER='1'
$env:APPAUTOMATION_RECORDER_SCENARIO='SmokeFlow'
dotnet run --project sample/DotnetDebug.Avalonia/DotnetDebug.Avalonia.csproj -c Debug
```

The sample writes scenario methods to `sample/DotnetDebug.AppAutomation.Authoring/Recorded` and keeps generated Page controls beside the Page source. The overlay can start or stop capture, save canonical partials, export scenarios to another folder, keep a review-first step journal, and show either the latest AppAutomation DSL statement or the diagnostics that explain why a step is warning-only or invalid.

Custom assertion capture can be extended without forking the recorder:

```csharp
var recorderOptions = new AppAutomationRecorderOptions();
recorderOptions.AssertionExtractors.Add(new MyStatusBadgeAssertionExtractor());
AppAutomationRecorder.Attach(mainWindow, recorderOptions);
```

### 5. Stabilize `Headless` first, then enable `FlaUI`

Commands:

```powershell
dotnet test --project tests/MyApp.UiTests.Headless/MyApp.UiTests.Headless.csproj -c Debug
dotnet test --project tests/MyApp.UiTests.FlaUI/MyApp.UiTests.FlaUI.csproj -c Debug
```

For `FlaUI` on multi-monitor workstations, keep desktop placement as an opt-in `TestHost` parameter. The default `CreateDesktopLaunchOptions()` path keeps the old Windows/application placement behavior, while scenarios that need deterministic geometry can pass an explicit placement:

```csharp
public static DesktopAppLaunchOptions CreateDesktopLaunchOptions(
    string? buildConfiguration = null,
    DesktopWindowPlacement? windowPlacement = null)
{
    return AvaloniaDesktopLaunchHost.CreateLaunchOptions(
        DesktopApp,
        new AvaloniaDesktopLaunchOptions
        {
            BuildConfiguration = buildConfiguration ?? BuildConfigurationDefaults.ForAssembly(typeof(MyAppAppLaunchHost).Assembly),
            WindowPlacement = windowPlacement
        });
}
```

Most `FlaUI` tests can keep the default launch:

```csharp
DesktopAppSession.Launch(MyAppAppLaunchHost.CreateDesktopLaunchOptions());
```

Tests that need a dedicated monitor and outer size can opt in:

```csharp
DesktopAppSession.Launch(MyAppAppLaunchHost.CreateDesktopLaunchOptions(
    windowPlacement: DesktopWindowPlacement.Centered(
        monitor: DesktopMonitorSelector.FromIndex(1),
        width: 1280,
        height: 900)));
```

Monitor indexes are zero-based after stable ordering: primary monitor first, then virtual desktop coordinates. `DesktopMonitorSelector.LastAvailable` selects the last monitor in that order, and resolves to the primary monitor on a single-monitor desktop. If `Size` is omitted, placement keeps the app's current outer window size. Placement uses the monitor working area by default, so taskbars and docked shell UI are avoided. `WindowPlacement = null` keeps the old launch behavior. `FlaUI` is still interactive desktop automation and may take focus; this option makes placement predictable and reduces interference, but does not make the run headless.

To run the whole generated solution from the repo root:

```powershell
dotnet test --solution MyApp.sln -c Debug
```

If you see `Headless session is not initialized. Call HeadlessRuntime.SetSession from test hooks.`, verify:

- `tests/MyApp.UiTests.Headless/Infrastructure/HeadlessSessionHooks.cs` is still active in your test runner hooks;
- the hooks call `HeadlessRuntime.SetSession(...)` before tests and clear it afterwards;
- `MyAppAppLaunchHost.AvaloniaAppType` is no longer a placeholder;
- you're running the intended target with `dotnet test --project ...` or `dotnet test --solution MyApp.sln -c Debug`.

## What's already available out of the box

`AppAutomation` now covers typical integration gaps that consumers used to write manually:

- `dotnet new` template for canonical Avalonia topology;
- `appautomation doctor`;
- reusable `AppAutomation.TestHost.Avalonia`;
- desktop launch helpers with repo-root / project-path / build-before-launch;
- headless launch helpers on top of `BeforeLaunchAsync`, `CreateMainWindow`, `CreateMainWindowAsync`;
- adapter registration API via `WithAdapters(...)`;
- built-in composite abstraction `ISearchPickerControl` and `WithSearchPicker(...)`, with a confirmed-selection Recorder hook for custom popup roots;
- provider-neutral multi-select popup abstraction `IMultiSelectControl` with `WithMultiSelect(...)`;
- cardinality-neutral combo-box filter abstraction `IComboBoxFilterControl` with `WithComboBoxFilter(...)`;
- logical spinner actions through `ISpinnerControl`; custom text-backed wrappers can use `WithSpinnerTextBoxProxy(...)`;
- lossless time-of-day actions through `ITimePickerControl`; composite popup wrappers register stable parts with `WithTimePicker(...)`;
- idempotent expanded-state actions through `IExpanderControl` and `SetExpanded(...)`;
- popup color selection through `IColorPickerControl`, `WithColorPicker(...)`, and canonical `SetColor(...)` values;
- menu leaf invocation through `InvokeMenuItem(...)`, using either a stable direct item or an exact root-to-leaf path;
- owner-scoped context-menu invocation through `InvokeContextMenuItem(...)` with an exact nested path;
- ordinary single-selection editors keep `IComboBoxControl`/`SelectComboItem(...)`; composite wrappers register their input/results/commit parts with `WithSingleSelect(...)` and `RecorderSingleSelectHint`;
- provider-neutral search abstraction `ISearchControl` with `WithSearchControl(...)` and optional history;
- stable grid row selectors through `GridRowSelector` and `WithGridColumns(...)`;
- package-based smoke path via `eng/smoke-consumer.ps1`.

Register a multi-select popup from stable primitive parts, then use one authoring command in both runtimes:

```csharp
var resolver = innerResolver.WithMultiSelect(
    "Categories",
    MultiSelectParts.ByAutomationIds(
        "CategoriesEditor",
        "CategoriesEditor_OpenButton",
        "CategoriesEditor_Results",
        "CategoriesEditor_ApplyButton",
        "CategoriesEditor_CancelButton"));

Page.SelectMultiItems(static page => page.Categories, ["Alpha", "Gamma"]);
Page.CancelMultiSelection(static page => page.Categories, ["Beta"]);
```

Registration is opt-in. `RootLocator` identifies the real multi-select editor (for example, an Eremex `ComboBoxEditor` with `SelectionMode="Multiple"`); popup state is observed through the real selectable-items container. Open/results/Apply IDs can be assigned by consumer-side template instrumentation. The cancel locator is optional when the control exposes confirmation only. Recorder persists Apply as `SelectMultiItems` and Cancel as `CancelMultiSelection`, including pending items outside the current viewport: Avalonia containers are realized by index from the nearest current edge during capture, while FlaUI replay uses bounded, position-aware passes through standard UIA Scroll/RangeValue patterns. Provider-neutral projects do not require Eremex template-part names. Existing search-picker and index-based grid APIs keep their current behavior.

Register a logical combo-box filter with the same stable popup parts. The values are always one set (`0..N`), regardless of the physical editor's selection mode:

```csharp
var resolver = innerResolver.WithComboBoxFilter(
    "StatusFilter",
    ComboBoxFilterParts.ByAutomationIds(
        "StatusFilter",
        "StatusFilter_OpenButton",
        "StatusFilter_Results",
        "StatusFilter_ApplyButton",
        "StatusFilter_CancelButton"));

Page.ApplyFilterSelection(static page => page.StatusFilter, ["Open", "Pending"]);
Page.CancelFilterSelection(static page => page.StatusFilter, []);
```

`Classes="filterComboBox"` may remain a visual style marker, but it is not a locator. Recorder recognition is opt-in through `RecorderComboBoxFilterHint`, and generated code always targets the logical filter property. Apply/OK and Cancel are preserved; internal popup controls do not leak into the scenario.

If the selectable-items surface is a single-selection `ComboBox`, pass `itemsKind: MultiSelectItemsKind.ComboBox`; the same filter contract then carries a set of `0..1` values.

Register a search field once, regardless of whether its history is currently empty or populated:

```csharp
var searchParts = SearchControlParts.ByAutomationIds(
    "TableSearchInput",
    "TableSearchHistoryItemButton",
    historyRootAutomationId: "TableSearchHistoryRoot");

var resolver = innerResolver.WithSearchControl("TableSearch", searchParts);
var options = new AppAutomationRecorderOptions();
options.SearchControlHints.Add(new RecorderSearchControlHint("TableSearch", searchParts));

Page.EnterSearch(static page => page.TableSearch, "orders");
Page.ClearSearch(static page => page.TableSearch);
Page.ApplySearchFromHistory(static page => page.TableSearch, "previous orders");
```

`EnterSearch`, `ClearSearch`, and `ApplySearchFromHistory` cover input, clearing, and history selection. History remains optional state of the same control; use `SearchHistoryResultsKind.ListBox` only when its results are a `ListBox`. `ISearchPickerControl` remains the separate abstraction for relation pickers such as `ServerSearchComboBox`.

Use one catalog for Recorder, Headless, and FlaUI. Native grids can supply their own metadata; a templated grid needs only declarative columns, editor kinds, and a stable row identity:

```csharp
var grids = new GridAutomationCatalog().Add(
    GridAutomationDefinition.ByAutomationIds(
            "ItemsGrid",
            "ItemsGridVisual",
            "ItemsGrid")
        .WithColumns(
            GridColumnDefinition.Auto("Code"),
            GridColumnDefinition.Map("Item")
                .FromField("ItemReference")
                .DisplayValueFrom("ItemReference.Name"),
            GridColumnDefinition.Auto("Quantity")
                .AsValue(GridCellValueKind.Number)
                .EditWith(GridCellEditorKind.Number),
            GridColumnDefinition.Auto("State")
                .EditWith(GridCellEditorKind.ComboBox))
        .IdentifyRowsBy("Code"));

var recorderOptions = new AppAutomationRecorderOptions { GridAutomation = grids };
var resolver = innerResolver.WithGridAutomation(grids);
var row = GridRowSelector.ByCell("Code", "ITEM-42");

Page.WaitUntilGridCellEquals(static page => page.ItemsGrid, row, "State", "Ready");
```

Stable addresses are re-resolved for the action and its postcondition, so sorting, filtering, insertion, and virtualization do not turn a row into a stale index. Ambiguous or missing identity blocks new catalog capture. Legacy `WithGridColumns(...)` and public index overloads remain available.

## What remains consumer responsibility

The framework cannot automate these honestly and completely, so these things remain on the consumer side:

- domain-specific test data and permissions;
- auth bypass / login story;
- exact startup semantics of AUT;
- decision on which secondary controls are better simplified with data;
- adding `AutomationId` in the AUT itself.

## Do Not

- Do not pull `src/AppAutomation.*` into your consumer repo as source dependency unless there's an extreme reason.
- Do not duplicate tests from `Authoring` in runtime projects.
- Do not start with a complex end-to-end path. Start with one critical smoke scenario.
- Do not automate all controls before login / startup / settings path is stabilized.
- Do not hide repo-specific bootstrap inside a reusable framework package.

## Reference Implementation

Working reference in this repository:

- [sample/DotnetDebug.AppAutomation.Authoring](sample/DotnetDebug.AppAutomation.Authoring)
- [sample/DotnetDebug.AppAutomation.Avalonia.Headless.Tests](sample/DotnetDebug.AppAutomation.Avalonia.Headless.Tests)
- [sample/DotnetDebug.AppAutomation.FlaUI.Tests](sample/DotnetDebug.AppAutomation.FlaUI.Tests)
- [sample/DotnetDebug.AppAutomation.TestHost](sample/DotnetDebug.AppAutomation.TestHost)

## Next Steps

- Step-by-step consumer flow: [docs/appautomation/quickstart.md](docs/appautomation/quickstart.md)
- Capture rendered PNGs in headless tests: [docs/appautomation/headless-screenshots.md](docs/appautomation/headless-screenshots.md)
- Pre-flight checklist: [docs/appautomation/adoption-checklist.md](docs/appautomation/adoption-checklist.md)
- Canonical project responsibilities: [docs/appautomation/project-topology.md](docs/appautomation/project-topology.md)
- Selector contract for both runtimes: [docs/appautomation/selector-contract.md](docs/appautomation/selector-contract.md)
- Advanced bootstrap and composite controls: [docs/appautomation/advanced-integration.md](docs/appautomation/advanced-integration.md)
- Packaging and release flow: [docs/appautomation/publishing.md](docs/appautomation/publishing.md)

---

# 🇷🇺 Русская версия

[English](#appautomation) | [Русский](#-русская-версия)

`AppAutomation` — это фреймворк для автоматизации пользовательского интерфейса настольных приложений на Avalonia. Типовой сценарий использования выглядит так:

1. вы подключаете фреймворк через NuGet, а не скачиваете исходный код;
2. одной командой создаёте стандартную структуру тестов;
3. один раз описываете объекты страниц и общие сценарии;
4. запускаете те же сценарии и в `Headless`, и в `FlaUI`.

Итоговая структура репозитория-потребителя должна выглядеть так:

```text
tests/
  MyApp.UiTests.Authoring/
  MyApp.UiTests.Headless/
  MyApp.UiTests.FlaUI/
  MyApp.AppAutomation.TestHost/
```

`Authoring` содержит объекты страниц и общие тесты. `Headless` и `FlaUI` только запускают эти же сценарии через разные адаптеры выполнения.

## Совместимость

Поддерживаемая базовая конфигурация:

| Компонент | Поддержка |
| --- | --- |
| `AppAutomation.Abstractions` | `net8.0+` |
| `AppAutomation.Session.Contracts` | `net8.0+` |
| `AppAutomation.TUnit` | `net8.0+` |
| `AppAutomation.TestHost.Avalonia` | `net8.0+` |
| `AppAutomation.Avalonia.Headless` | `net8.0`, `net10.0` |
| `AppAutomation.Recorder.Avalonia` | `net8.0`, `net10.0` |
| `AppAutomation.FlaUI` | `net8.0-windows7.0`, `net10.0-windows7.0` |
| Среда выполнения `FlaUI` | только Windows |
| Пакет шаблонов | `dotnet new` |
| Инструмент командной строки | `.NET tool`, команда `appautomation` |

Полная матрица: [docs/appautomation/compatibility.md](docs/appautomation/compatibility.md)

## Скилл AppAutomation для Codex

[Скилл AppAutomation](skills/appautomation/SKILL.md) помогает агенту пройти путь от Avalonia-проекта без UI-тестов до работающей структуры `Authoring`/`Headless`/`FlaUI`, общих пользовательских сценариев, диагностики и визуальной проверки по реальным PNG из Headless-тестов. Это **инструкция для агента**; пакеты NuGet, шаблон и CLI из быстрого старта ниже всё равно нужны проекту-потребителю. Вызовите `$appautomation`, например: «`$appautomation Добавь Headless UI-тест для входа и покажи снимок получившегося экрана`».

Установка скилла для текущего пользователя Codex из [последнего релиза](https://github.com/Kibnet/AppAutomation/releases/latest) в PowerShell:

```powershell
$appAutoSkillsRoot = if ([string]::IsNullOrWhiteSpace($env:CODEX_HOME)) {
    Join-Path ([Environment]::GetFolderPath("UserProfile")) ".codex\skills"
} else {
    Join-Path $env:CODEX_HOME "skills"
}
$appAutoSkillDir = Join-Path $appAutoSkillsRoot "appautomation"
if (Test-Path -LiteralPath $appAutoSkillDir) { throw "AppAutomation skill already exists: $appAutoSkillDir" }
$appAutoArchive = Join-Path ([System.IO.Path]::GetTempPath()) ("appautomation-skill-" + [Guid]::NewGuid().ToString("N") + ".zip")
Invoke-WebRequest "https://github.com/Kibnet/AppAutomation/releases/latest/download/appautomation-skill.zip" -OutFile $appAutoArchive
New-Item -ItemType Directory -Path $appAutoSkillsRoot -Force | Out-Null
Expand-Archive -LiteralPath $appAutoArchive -DestinationPath $appAutoSkillsRoot
if (-not (Test-Path -LiteralPath (Join-Path $appAutoSkillDir "SKILL.md"))) { throw "Skill archive layout is invalid" }
Get-Content -LiteralPath (Join-Path $appAutoSkillDir "SKILL.md") -TotalCount 5
```

Для закреплённой версии замените `/latest/download/` на `/download/v1.8.0/` (или другой опубликованный тег). Для обновления сначала проверьте и сохраните локальные правки в `$appAutoSkillDir`, удалите только этот каталог скилла и повторите установку. Codex обнаружит установленный скилл на следующем ходе или в новой сессии.

## Быстрый старт

Команды ниже используют последнюю доступную версию из настроенного feed.
Сгенерированные `PackageReference` для AppAutomation по умолчанию тоже используют последнюю доступную версию.

### 1. Установите пакет шаблонов

```powershell
dotnet new install AppAutomation.Templates
```

### 2. Установите инструмент командной строки

Рекомендуемый локальный tool manifest в репозитории-потребителе:

```powershell
dotnet new tool-manifest
dotnet tool install AppAutomation.Tooling
```

Резервный глобальный вариант:

```powershell
dotnet tool install --global AppAutomation.Tooling
```

### 3. Сгенерируйте стандартную структуру тестов

Из корня вашего репозитория-потребителя:

```powershell
dotnet new appauto-avalonia --name MyApp
```

Явный floating override для версии пакетов:

```powershell
dotnet new appauto-avalonia --name MyApp --AppAutomationVersion "*"
```

Шаблон создаст:

- `tests/MyApp.UiTests.Authoring`
- `tests/MyApp.UiTests.Headless`
- `tests/MyApp.UiTests.FlaUI`
- `tests/MyApp.AppAutomation.TestHost`
- `APPAUTOMATION_NEXT_STEPS.md`

### 4. Сразу запустите `doctor`

Если инструмент установлен через локальный manifest:

```powershell
dotnet tool run appautomation doctor --repo-root .
```

Если инструмент установлен глобально:

```powershell
appautomation doctor --repo-root .
```

`doctor` проверяет:

- существует ли стандартная структура тестов;
- не перешли ли вы на зависимость в виде исходного кода вместо `PackageReference`;
- содержит ли сгенерированный scaffold ещё неубранные placeholder-значения;
- совместимы ли `TargetFramework`;
- есть ли `NuGet.Config` где-либо под корнем репозитория;
- закреплён ли SDK через `global.json`.

## Что сделать в репозитории-потребителе после генерации

Шаблон создаёт правильную структуру, но не может знать особенности запуска вашего AUT. После генерации нужно сделать следующее.

### 1. Задать реальную логику запуска в `TestHost`

Файл:

```text
tests/MyApp.AppAutomation.TestHost/MyAppAppLaunchHost.cs
```

Нужно заменить значения-заглушки:

- имя файла решения;
- относительный путь к настольному `.csproj`;
- `TargetFramework` для AUT;
- имя исполняемого файла настольного приложения;
- `AvaloniaAppType`, который используют сгенерированные headless hooks;
- `CreateHeadlessLaunchOptions()` с реальным созданием `Window`.

Вспомогательные классы фреймворка, которые уже доступны:

- `AppAutomation.TestHost.Avalonia.AvaloniaDesktopLaunchHost`
- `AppAutomation.TestHost.Avalonia.AvaloniaHeadlessLaunchHost`
- `AppAutomation.TestHost.Avalonia.TemporaryDirectory`

### 2. Проставить `AutomationId` в приложении

Минимум для первой итерации:

- корневое окно;
- основные вкладки и опорные элементы навигации;
- критичные поля ввода, кнопки и элементы с результатами;
- ключевые дочерние элементы в составных элементах интерфейса.
- явный `AutomationProperties.Name` для тех элементов, которые будут участвовать в `WaitUntilName*`.

Пример:

```xml
<TabControl automation:AutomationProperties.AutomationId="MainTabs">
  <TabItem automation:AutomationProperties.AutomationId="SmokeTabItem" />
</TabControl>
```

### 3. Подключить обработчики сеанса `Headless`

Файл:

```text
tests/MyApp.UiTests.Headless/Infrastructure/HeadlessSessionHooks.cs
```

Сгенерированные hooks запускают `RenderedHeadlessAppBuilder` и вызывают `HeadlessRuntime.SetSession(...)`. Замените placeholder `MyAppAppLaunchHost.AvaloniaAppType` в `TestHost`: builder использует его для рендеринга скриншотов.

### 4. Описать объекты страниц и общие сценарии

В проекте `Authoring` вы:

- объявляете `[UiControl(...)]` для простых элементов управления;
- при необходимости вручную добавляете составные абстракции;
- один раз пишете общие сценарии.

### Опционально: ускорить старт через Avalonia recorder

Если не хочется вручную проходить весь первый цикл authoring-кода, можно подключить `AppAutomation.Recorder.Avalonia` к AUT и генерировать partial-файлы прямо в `Authoring`, а не отдельные runtime-specific тесты.

- Классы страниц должны оставаться `partial`.
- Общий scenario base class тоже должен быть `partial`, потому что recorder добавляет новые `[Test]`-методы в отдельный partial.
- Основной контракт селекторов для recorder-а это `AutomationId`; `Name` включается только осознанно и считается более слабым fallback.
- Recorder хранит один `<Page>.RecorderControls.g.cs` рядом с исходным Page и добавляет тесты в один `<ScenarioClass>.RecorderScenarios.g.cs` для каждого назначения; source generator объединяет все partial-файлы Page в один `<Page>.UiControls.g.cs`, а `Export...` меняет только назначение сценария.
- Невалидные или неоднозначные шаги можно оставить в preview для отладки, но при сохранении они пропускаются и попадают в статус как `persisted/skipped`.
- Overlay держит step journal с действиями `Remove`, `Ignore`, `Retry` и `Copy`, так что плохой шаг можно выкинуть или отложить без полного перезапуска записи.
- `Save` и `Export...` теперь single-flight: пока идёт запись файлов, overlay показывает busy summary и не даёт запустить второй save/export поверх первого.
- Recorder UI теперь живёт в отдельном непрозрачном окне и больше не привязан к позиции или состоянию окна AUT.
- `Check` записывает типизированные TUnit-проверки равенства/неравенства и пустого/непустого значения либо сравнение с checkpoint; части составных контролов и таблиц разрешаются в логический элемент.
- `Copy value` копирует текущий видимый текст, а `Remember value` сохраняет значение с его типом. В сценарии обе команды читают источник заново. Для табличной строки используйте уже захваченную ссылку, подтверждённую позицию в текущей выборке или явно задайте ключ в `Edit`. Позиция зависит от текущих фильтров и сортировки. Настроенные ключи редакторов, например `"шт"` и `"кг"`, по-прежнему выбирают конкретную единицу измерения.
- Шаг с датой можно оставить фиксированным либо переключить в journal на `DateTime.Today ± days`; границы диапазона настраиваются независимо.
- Hotkeys, поведение overlay, selector validation и кастомный assertion capture настраиваются через `AppAutomationRecorderOptions`.

Чтобы выбирать существующий класс сценариев при запуске, включите сканирование authoring-проекта:

```csharp
var recorderOptions = new AppAutomationRecorderOptions
{
    AuthoringProjectDirectory = authoringProjectDirectory,
    PageNamespace = "MyApp.UiTests.Authoring.Pages",
    PageClassName = "MainWindowPage",
    ScenarioName = "RecordedSmoke",
    ScenarioSelection = new RecorderScenarioSelectionOptions
    {
        IsEnabled = true,
        ScenarioNamespaceRoot = "MyApp.UiTests.Authoring.Tests",
        OutputSubdirectoryRoot = "Recorded"
    }
};
```

Overlay асинхронно находит исходные `partial`-классы внутри корневого namespace, включая generic-классы, и не активирует `Record`, пока назначение и корректное имя сценария не выбраны. Silent fallback на другой класс отсутствует: перед save/autosave выбранный исходный класс проверяется повторно, а следующие сохранения в то же назначение добавляют новый уникальный `[Test]`-метод в принадлежащий Recorder canonical partial. Относительный output root считается от authoring-проекта, абсолютный остаётся абсолютным; `Export...` по-прежнему пишет прямо в явно выбранную папку. Старый режим с заранее заданными `ScenarioNamespace`, `ScenarioClassName`, `ScenarioName` и `OutputSubdirectory` сохраняется, если интерактивный выбор выключен.

`Generate value` создаёт переиспользуемые значения. Формат `Text` даёт строку вида `Recorded_20260911_a7K3m2_1`. При каждом запуске теста серия новая; абсолютную уникальность между машинами без общего хранилища генератор не гарантирует.

`Generate value → Number` создаёт `decimal`. Выберите точное число цифр до запятой и знак либо включительные границы диапазона и необязательный шаг. Для десятичного числа можно задать число знаков и исключить целые значения. Для фиксированного нуля включите `Generate only zero`; выбранное число знаков после запятой сохраняется. Другие фиксированные числа можно задать одинаковыми границами. В сохранённом сценарии значения генерируются при запуске и переиспользуются в вводе и проверках. В текстовом поле Recorder сохраняет выбранную точность и использует текущую культуру; для обычного спиннера поддерживается до 15 цифр суммарно и проверяется фактически введённое значение.

Для оконного `NumericUpDown` при активной Windows UI Automation нужна Avalonia 12.1.0 или выше: предыдущая версия могла аварийно завершать приложение при уведомлении об изменении `decimal` ([Avalonia #21491](https://github.com/AvaloniaUI/Avalonia/issues/21491)).

Для scoped popup его настроенный корень должен быть доступен провайдеру. В Avalonia декоративному контейнеру может потребоваться `AutomationProperties.AccessibilityView="Control"`; при отсутствии корня FlaUI не подставляет список из другого поля.

Референсный smoke path в этом репозитории:

```powershell
$env:APPAUTOMATION_RECORDER='1'
$env:APPAUTOMATION_RECORDER_SCENARIO='SmokeFlow'
dotnet run --project sample/DotnetDebug.Avalonia/DotnetDebug.Avalonia.csproj -c Debug
```

Sample сохраняет scenario-методы в `sample/DotnetDebug.AppAutomation.Authoring/Recorded`, а generated Page controls — рядом с исходным Page. Overlay позволяет запускать и останавливать запись, сохранять канонические partials, экспортировать сценарии в другую директорию, просматривать и править session-level step journal и сразу видеть либо последний AppAutomation DSL-вызов, либо диагностику, почему конкретный шаг остался warning-only или invalid.

Во время записи выбранный метод можно [выполнить в уже открытом клиенте](docs/appautomation/recorder-live-method.md) кнопкой **▶ Выполнить**. Нужен подключённый локальный исполнитель Windows. Само добавление по-прежнему ничего не запускает.

Кастомный assertion capture можно подключить без форка recorder-а:

```csharp
var recorderOptions = new AppAutomationRecorderOptions();
recorderOptions.AssertionExtractors.Add(new MyStatusBadgeAssertionExtractor());
AppAutomationRecorder.Attach(mainWindow, recorderOptions);
```

### 5. Сначала стабилизировать `Headless`, потом включать `FlaUI`

Команды:

```powershell
dotnet test --project tests/MyApp.UiTests.Headless/MyApp.UiTests.Headless.csproj -c Debug
dotnet test --project tests/MyApp.UiTests.FlaUI/MyApp.UiTests.FlaUI.csproj -c Debug
```

Для `FlaUI` на рабочих станциях с несколькими мониторами держите положение окна как opt-in параметр `TestHost`. Обычный путь `CreateDesktopLaunchOptions()` сохраняет прежнее поведение Windows/приложения, а сценарии с требованием к геометрии могут передать явный placement:

```csharp
public static DesktopAppLaunchOptions CreateDesktopLaunchOptions(
    string? buildConfiguration = null,
    DesktopWindowPlacement? windowPlacement = null)
{
    return AvaloniaDesktopLaunchHost.CreateLaunchOptions(
        DesktopApp,
        new AvaloniaDesktopLaunchOptions
        {
            BuildConfiguration = buildConfiguration ?? BuildConfigurationDefaults.ForAssembly(typeof(MyAppAppLaunchHost).Assembly),
            WindowPlacement = windowPlacement
        });
}
```

Большинство `FlaUI`-тестов могут оставаться на обычном запуске:

```csharp
DesktopAppSession.Launch(MyAppAppLaunchHost.CreateDesktopLaunchOptions());
```

Тесты, которым нужен отдельный монитор и внешний размер окна, включают placement явно:

```csharp
DesktopAppSession.Launch(MyAppAppLaunchHost.CreateDesktopLaunchOptions(
    windowPlacement: DesktopWindowPlacement.Centered(
        monitor: DesktopMonitorSelector.FromIndex(1),
        width: 1280,
        height: 900)));
```

Индексы мониторов начинаются с нуля после стабильной сортировки: сначала основной монитор, затем координаты виртуального рабочего стола. `DesktopMonitorSelector.LastAvailable` выбирает последний монитор в этом порядке, а на одномониторной машине резолвится в основной монитор. Если `Size` не задан, placement сохраняет текущий внешний размер окна приложения. По умолчанию используется рабочая область монитора, поэтому taskbar и docked shell UI не перекрываются. `WindowPlacement = null` сохраняет прежнее поведение запуска. `FlaUI` остаётся интерактивной desktop-автоматизацией и может забирать фокус; эта настройка делает размещение предсказуемым и снижает помехи, но не превращает запуск в headless.

Чтобы запустить всё сгенерированное решение из корня репозитория:

```powershell
dotnet test --solution MyApp.sln -c Debug
```

Если вы видите `Headless session is not initialized. Call HeadlessRuntime.SetSession from test hooks.`, проверьте:

- что `tests/MyApp.UiTests.Headless/Infrastructure/HeadlessSessionHooks.cs` по-прежнему подключён в hooks тестового раннера;
- что hooks вызывают `HeadlessRuntime.SetSession(...)` до тестов и очищают его после завершения;
- что `MyAppAppLaunchHost.AvaloniaAppType` уже не содержит placeholder;
- что вы запускаете нужную цель через `dotnet test --project ...` или `dotnet test --solution MyApp.sln -c Debug`.

## Что уже доступно

`AppAutomation` уже закрывает типичные проблемы интеграции, которые раньше приходилось решать вручную:

- шаблон `dotnet new` для стандартной структуры проектов Avalonia;
- `appautomation doctor`;
- переиспользуемый `AppAutomation.TestHost.Avalonia`;
- вспомогательные средства запуска настольного приложения с `repo-root`, `project-path` и `build-before-launch`;
- вспомогательные средства запуска `Headless` поверх `BeforeLaunchAsync`, `CreateMainWindow`, `CreateMainWindowAsync`;
- API регистрации адаптеров через `WithAdapters(...)`;
- встроенная составная абстракция `ISearchPickerControl` и `WithSearchPicker(...)`;
- provider-neutral абстракция popup-мультиселектора `IMultiSelectControl` с `WithMultiSelect(...)`;
- cardinality-neutral абстракция combo-box фильтра `IComboBoxFilterControl` с `WithComboBoxFilter(...)`;
- логические действия Spinner через `ISpinnerControl`; для custom wrapper с текстовой частью есть `WithSpinnerTextBoxProxy(...)`;
- точные действия со временем через `ITimePickerControl`; составной popup-wrapper регистрируется по stable parts через `WithTimePicker(...)`;
- идемпотентные действия раскрытия через `IExpanderControl` и `SetExpanded(...)`;
- выбор цвета в popup через `IColorPickerControl`, `WithColorPicker(...)` и канонические значения `SetColor(...)`;
- вызов конечного пункта меню через `InvokeMenuItem(...)` по стабильному прямому элементу или точному пути от корня;
- вызов пункта контекстного меню через `InvokeContextMenuItem(...)` по владельцу и точному вложенному пути;
- обычные одиночные селекторы сохраняют `IComboBoxControl`/`SelectComboItem(...)`; составной wrapper регистрирует input/results/commit parts через `WithSingleSelect(...)` и `RecorderSingleSelectHint`;
- provider-neutral абстракция поиска `ISearchControl` с `WithSearchControl(...)` и необязательной историей;
- стабильные селекторы строк таблиц через `GridRowSelector` и `WithGridColumns(...)`;
- готовый сценарий быстрой проверки через `eng/smoke-consumer.ps1`.

Мультиселектор регистрируется по стабильным primitive parts, после чего в обоих runtime используется одна authoring-команда:

```csharp
var resolver = innerResolver.WithMultiSelect(
    "Categories",
    MultiSelectParts.ByAutomationIds(
        "CategoriesEditor",
        "CategoriesEditor_OpenButton",
        "CategoriesEditor_Results",
        "CategoriesEditor_ApplyButton",
        "CategoriesEditor_CancelButton"));

Page.SelectMultiItems(static page => page.Categories, ["Alpha", "Gamma"]);
Page.CancelMultiSelection(static page => page.Categories, ["Beta"]);
```

Регистрация выполняется явно. `RootLocator` указывает на настоящий редактор-мультиселектор (например, Eremex `ComboBoxEditor` с `SelectionMode="Multiple"`), а состояние popup определяется по настоящему контейнеру выбираемых элементов. ID для open/results/Apply могут назначаться consumer-side инструментированием шаблона. Cancel locator необязателен для контрола только с подтверждением. Recorder сохраняет Apply как `SelectMultiItems`, а Cancel как `CancelMultiSelection`, включая отмеченные пункты вне текущей видимой области: при записи Avalonia-контейнеры последовательно реализуются по индексам от ближайшего края текущей позиции, а FlaUI-replay выполняет ограниченные позиционные проходы через стандартные UIA Scroll/RangeValue patterns. Provider-neutral проекты не зависят от имён template parts Eremex. Поведение существующих SearchPicker API и index-based grid API не меняется.

Логический combo-box фильтр регистрируется по тем же стабильным popup parts. Значения всегда представляют один набор `0..N`, независимо от физического режима editor:

```csharp
var resolver = innerResolver.WithComboBoxFilter(
    "StatusFilter",
    ComboBoxFilterParts.ByAutomationIds(
        "StatusFilter",
        "StatusFilter_OpenButton",
        "StatusFilter_Results",
        "StatusFilter_ApplyButton",
        "StatusFilter_CancelButton"));

Page.ApplyFilterSelection(static page => page.StatusFilter, ["Open", "Pending"]);
Page.CancelFilterSelection(static page => page.StatusFilter, []);
```

`Classes="filterComboBox"` может оставаться визуальным маркером стиля, но не является locator. Recorder распознаёт фильтр через явный `RecorderComboBoxFilterHint`, а generated code всегда указывает на логическое свойство фильтра. Apply/OK и Cancel сохраняются, внутренние popup controls в сценарий не попадают.

Если элементы представлены одиночным `ComboBox`, передайте `itemsKind: MultiSelectItemsKind.ComboBox`; тот же контракт фильтра будет работать с набором `0..1` значений.

Поле поиска регистрируется один раз независимо от того, пуста ли его история сейчас:

```csharp
var searchParts = SearchControlParts.ByAutomationIds(
    "TableSearchInput",
    "TableSearchHistoryItemButton",
    historyRootAutomationId: "TableSearchHistoryRoot");

var resolver = innerResolver.WithSearchControl("TableSearch", searchParts);
var options = new AppAutomationRecorderOptions();
options.SearchControlHints.Add(new RecorderSearchControlHint("TableSearch", searchParts));

Page.EnterSearch(static page => page.TableSearch, "orders");
Page.ClearSearch(static page => page.TableSearch);
Page.ApplySearchFromHistory(static page => page.TableSearch, "previous orders");
```

`EnterSearch`, `ClearSearch` и `ApplySearchFromHistory` покрывают ввод, очистку и выбор из истории. История остаётся необязательным состоянием того же контрола; `SearchHistoryResultsKind.ListBox` нужен только для результатов в `ListBox`. `ISearchPickerControl` остаётся отдельной абстракцией для relation picker, например `ServerSearchComboBox`.

Для составного селектора `SingleSelectParts.SelectedValueLocator` указывает на **подтверждённое значение**, доступное и при закрытом popup, а не на поисковый input. Пустой источник означает отсутствие выбора; недоступный — ошибку конфигурации/чтения. Для `SearchAndSelect` используйте существующую композицию:

```csharp
var resolver = innerResolver
    .WithSingleSelect("ItemPickerResults", new SingleSelectParts(
        "ItemPickerRoot", "ItemPickerPopupItems",
        OpenButtonLocator: "ItemPickerOpen", SelectedValueLocator: "ItemPickerValue",
        ResultsKind: SingleSelectResultsKind.ListBox))
    .WithSearchPicker("ItemPicker", new SearchPickerParts("ItemPickerInput", "ItemPickerRoot"));
```

Одинаковая регистрация применяется в Headless и FlaUI. Суффикс `Results` — имя составной части SearchPicker; это не требование к CLR-типу внешнего редактора. Пример с реальной связанной UI-частью есть в `SampleSearchPicker`.

Один catalog передаётся Recorder, Headless и FlaUI. Native grid может отдать metadata автоматически; для templated grid достаточно декларативно указать колонки, типы редакторов и стабильный ключ строки:

```csharp
var grids = new GridAutomationCatalog().Add(
    GridAutomationDefinition.ByAutomationIds(
            "ItemsGrid",
            "ItemsGridVisual",
            "ItemsGrid")
        .WithColumns(
            GridColumnDefinition.Auto("Code"),
            GridColumnDefinition.Map("Item")
                .FromField("ItemReference")
                .DisplayValueFrom("ItemReference.Name"),
            GridColumnDefinition.Auto("Quantity")
                .AsValue(GridCellValueKind.Number)
                .EditWith(GridCellEditorKind.Number),
            GridColumnDefinition.Auto("State")
                .EditWith(GridCellEditorKind.ComboBox))
        .IdentifyRowsBy("Code"));

var recorderOptions = new AppAutomationRecorderOptions { GridAutomation = grids };
var resolver = innerResolver.WithGridAutomation(grids);
var row = GridRowSelector.ByCell("Code", "ITEM-42");

Page.WaitUntilGridCellEquals(static page => page.ItemsGrid, row, "State", "Ready");
```

Стабильный адрес заново разрешается для действия и postcondition, поэтому сортировка, фильтрация, вставка и виртуализация не превращают строку в устаревший индекс. При неоднозначном или отсутствующем ключе новый catalog capture не сохраняется. Legacy `WithGridColumns(...)` и публичные index overloads остаются доступны.

## Что остаётся на стороне потребителя

Фреймворк не может полностью и надёжно автоматизировать следующие вещи, поэтому они остаются на стороне потребителя:

- предметно-ориентированные тестовые данные и права доступа;
- обход аутентификации и сценарий входа;
- точное поведение AUT при запуске;
- решение о том, какие второстепенные элементы лучше упростить данными;
- добавление `AutomationId` в самом AUT.

## Чего не делать

- Не подтягивайте `src/AppAutomation.*` в репозиторий-потребитель как зависимость в виде исходного кода, если для этого нет совсем крайней причины.
- Не дублируйте тесты из `Authoring` в проектах `Headless` и `FlaUI`.
- Не начинайте со сложного сквозного сценария. Сначала нужен один критичный сценарий быстрой проверки.
- Не автоматизируйте все элементы подряд, пока не стабилизированы вход, запуск и путь через настройки.
- Не прячьте специфичную для репозитория логику запуска внутрь переиспользуемого пакета фреймворка.

## Эталонная реализация

В этом репозитории есть рабочий пример:

- [sample/DotnetDebug.AppAutomation.Authoring](sample/DotnetDebug.AppAutomation.Authoring)
- [sample/DotnetDebug.AppAutomation.Avalonia.Headless.Tests](sample/DotnetDebug.AppAutomation.Avalonia.Headless.Tests)
- [sample/DotnetDebug.AppAutomation.FlaUI.Tests](sample/DotnetDebug.AppAutomation.FlaUI.Tests)
- [sample/DotnetDebug.AppAutomation.TestHost](sample/DotnetDebug.AppAutomation.TestHost)

## Дальше

- Пошаговый сценарий подключения: [docs/appautomation/quickstart.md](docs/appautomation/quickstart.md)
- Как сохранить и проверить PNG в headless-тесте: [docs/appautomation/headless-screenshots.md](docs/appautomation/headless-screenshots.md)
- Проверочный список перед стартом: [docs/appautomation/adoption-checklist.md](docs/appautomation/adoption-checklist.md)
- Роли проектов в стандартной структуре: [docs/appautomation/project-topology.md](docs/appautomation/project-topology.md)
- Контракт селекторов для обоих рантаймов: [docs/appautomation/selector-contract.md](docs/appautomation/selector-contract.md)
- Расширенная инициализация и составные элементы управления: [docs/appautomation/advanced-integration.md](docs/appautomation/advanced-integration.md)
- Упаковка и процесс выпуска: [docs/appautomation/publishing.md](docs/appautomation/publishing.md)
