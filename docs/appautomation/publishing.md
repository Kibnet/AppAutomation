# AppAutomation Publishing

**English** | [Русский](#русская-версия)

This repo publishes not only runtime libraries, but also consumer-adoption assets.

## Packaged Artifacts

The following go into the local package folder:

- `AppAutomation.Abstractions`
- `AppAutomation.Authoring`
- `AppAutomation.Session.Contracts`
- `AppAutomation.Windows.Media`
- `AppAutomation.TUnit`
- `AppAutomation.Avalonia.Headless`
- `AppAutomation.Recorder.Avalonia`
- `AppAutomation.FlaUI`
- `AppAutomation.TestHost.Avalonia`
- `AppAutomation.Tooling`
- `AppAutomation.Templates`

Each GitHub release also includes `appautomation-skill.zip`: the installable Codex skill with one top-level `appautomation/` directory. `eng/pack-skill.ps1` validates its file list and ZIP layout locally and in PR/release CI.

## Version Source

Local source of truth:

- [eng/Versions.props](../../eng/Versions.props)

GitHub release path:

- tag `v<version>` (preferred for new releases); existing `<version>` and `appautomation-v<version>` tags remain supported by the version resolver

## Canonical Release Flow

The canonical publish boundary is a GitHub release transition to `published`.

- create the release/tag first;
- publish the release;
- let `.github/workflows/publish-packages.yml` run from the `release.published` event.
- check that the workflow attached both NuGet packages and `appautomation-skill.zip`, and finished green before reporting the release complete.

If that release-triggered workflow does not appear, use the recovery path below instead of uploading release assets manually.

## Local Pack

```powershell
pwsh -File eng/pack.ps1 -Configuration Release
```

Artifacts:

```text
artifacts/packages/<version>/
```

## Consumer Smoke

```powershell
pwsh -File eng/smoke-consumer.ps1 -Configuration Release
```

Smoke now validates four things:

1. package-only authoring/runtime consumer can restore/build;
2. template package installs from the package source and generates canonical topology;
3. the CLI tool installs through a local tool manifest;
4. `dotnet tool run appautomation doctor --strict` succeeds after smoke applies scripted completion of generated `TestHost` placeholders; untouched `dotnet new` output is expected to remain non-strict until the consumer replaces placeholders.

## Trusted Publishing from GitHub

The `nuget` job in `publish-packages.yml` uses GitHub OIDC to obtain a temporary nuget.org API key immediately before uploading packages and symbols. The build job has no OIDC permission. GitHub Packages and release assets use the repository's `GITHUB_TOKEN`.

1. In GitHub, configure the `nuget` environment with deployment rules for the `master` branch and release tags in the three formats listed above. Anyone allowed to create a matching tag is trusted to select its commit.
2. In [NuGet Trusted Publishing](https://www.nuget.org/account/trustedpublishing), select the package owner `Kibnet`, provider GitHub Actions, repository owner `Kibnet`, repository `AppAutomation`, workflow file `publish-packages.yml` and environment `nuget`. Scope the policy to `AppAutomation.*`. Allow new package IDs only when introducing a package. Check for overlapping policies before enabling the workflow.
3. In **Actions → publish-packages → Run workflow**, select `master`, choose `verify` for `publish`, and leave the version empty. The `nuget` job should show a successful token exchange and a skipped push. No packages, releases or release assets are created by this check.

If login fails, check the NuGet policy status, the username passed to the action, the environment's deployment rules, and the repository and workflow names. A successful login verifies the trust relationship. Check actual package versions and symbols at the next release. Older tags retain their original workflow. Once a real release succeeds, review other users of the old key before removing the old repository secret or revoking the key on nuget.org.

## Local publish

```powershell
pwsh -File eng/publish-nuget.ps1 `
  -Version <version> `
  -Source https://api.nuget.org/v3/index.json `
  -ApiKey <api-key>
```

`publish-nuget.ps1` publishes packages only. It does not run post-publish consumer verification automatically because NuGet feed propagation can lag behind a successful push.

## Release Recovery

`publish-packages.yml` also supports an explicit repair path through `workflow_dispatch`.

The default `publish=false` validates a version without obtaining a key. Use `publish=true` only when you intend to publish that version. It uploads packages to nuget.org, finds the corresponding GitHub release (or creates it at the selected commit), pushes to GitHub Packages and attaches packages, symbols and the skill archive. Recovery is restricted to the same trusted refs as release publishing. The workflow accepts only the official nuget.org feed. For corporate feeds, use the local script with the feed's own credential.

If NuGet succeeds but GitHub delivery fails, the version is already public on nuget.org. Correct the GitHub error and re-run only the failed jobs on that same workflow run so they reuse the successful build artifacts. Do not increment the version to repair missing GitHub assets.

## Published Consumer Verification

Run this explicitly when you need to validate feed propagation or troubleshoot a release:

```powershell
pwsh -File eng/verify-published-consumer.ps1 `
  -Version <version> `
  -Source https://api.nuget.org/v3/index.json
```

Optional environment variables:

- `NUGET_SOURCE`
- `NUGET_API_KEY`
- `NUGET_SYMBOL_SOURCE`
- `NUGET_SYMBOL_API_KEY`

## Enterprise Feed Guidance

If the consumer organization uses an internal mirror:

- publish packages to the corporate feed;
- on the consumer side, configure `NuGet.Config` / `packageSourceMapping`;
- don't switch to source dependency as the primary delivery path.

## Release Checklist

```powershell
dotnet build AppAutomation.sln -c Release
dotnet test AppAutomation.sln -c Release
pwsh -File eng/pack.ps1 -Configuration Release
pwsh -File eng/smoke-consumer.ps1 -Configuration Release
pwsh -File eng/pack-skill.ps1
```

Publishing without these steps is not considered validated.

---

<a id="русская-версия"></a>

## Русская версия

[English](#appautomation-publishing) | **Русский**

Этот репозиторий публикует не только библиотеки среды выполнения, но и материалы для подключения проекта-потребителя.

## Публикуемые артефакты

В локальный каталог пакетов попадают:

- `AppAutomation.Abstractions`
- `AppAutomation.Authoring`
- `AppAutomation.Session.Contracts`
- `AppAutomation.Windows.Media`
- `AppAutomation.TUnit`
- `AppAutomation.Avalonia.Headless`
- `AppAutomation.Recorder.Avalonia`
- `AppAutomation.FlaUI`
- `AppAutomation.TestHost.Avalonia`
- `AppAutomation.Tooling`
- `AppAutomation.Templates`

Каждый GitHub-релиз также содержит `appautomation-skill.zip`: устанавливаемый скилл Codex с одним корневым каталогом `appautomation/`. `eng/pack-skill.ps1` проверяет перечень файлов и структуру ZIP локально, в PR и в релизном CI.

## Источник версии

Локальный источник истины:

- [eng/Versions.props](../../eng/Versions.props)

Тег релиза в GitHub:

- тег `v<version>` (предпочтительно для новых релизов); прежние `<version>` и `appautomation-v<version>` по-прежнему поддерживаются резолвером версии

## Канонический путь релиза

Каноническая граница публикации в этом репозитории: перевод GitHub release в состояние `published`.

- сначала создайте release/tag;
- затем опубликуйте release;
- после этого должен запуститься `.github/workflows/publish-packages.yml` по событию `release.published`.
- до отчёта о завершённом релизе проверьте зелёный статус workflow и наличие как NuGet-пакетов, так и `appautomation-skill.zip` среди файлов релиза.

Если release-triggered workflow не появился, используйте recovery path ниже, а не загружайте release assets вручную.

## Локальная упаковка

```powershell
pwsh -File eng/pack.ps1 -Configuration Release
```

Артефакты:

```text
artifacts/packages/<version>/
```

## Быстрая проверка потребителя

```powershell
pwsh -File eng/smoke-consumer.ps1 -Configuration Release
```

Текущая быстрая проверка подтверждает четыре вещи:

1. потребитель, работающий только через пакеты для `Authoring` и сред выполнения, может восстановить зависимости и собрать решение;
2. пакет шаблонов устанавливается из источника пакетов и создаёт стандартную структуру;
3. CLI-инструмент устанавливается через локальный tool manifest;
4. `dotnet tool run appautomation doctor --strict` успешно проходит после scripted completion placeholder-значений в generated `TestHost`; untouched результат `dotnet new` по-прежнему должен оставаться non-strict, пока потребитель не заменит заглушки.

## Trusted Publishing из GitHub

Задание `nuget` в `publish-packages.yml` получает временный ключ nuget.org через GitHub OIDC непосредственно перед отправкой пакетов и символов. У сборки нет права на выпуск OIDC-токена. Для GitHub Packages и вложений релиза используется `GITHUB_TOKEN` репозитория.

1. В GitHub настройте среду `nuget`. Разрешите ветку `master` и релизные теги трёх указанных выше форматов. Пользователь с правом создать подходящий тег может выбрать его коммит.
2. В [Trusted Publishing на NuGet](https://www.nuget.org/account/trustedpublishing) выберите владельца пакетов `Kibnet`, провайдер GitHub Actions, владельца репозитория `Kibnet`, репозиторий `AppAutomation`, файл workflow `publish-packages.yml` и среду `nuget`. Ограничьте политику шаблоном `AppAutomation.*`. Право публиковать новые ID нужно при добавлении пакета. До переключения workflow проверьте, нет ли пересекающихся политик.
3. В **Actions → publish-packages → Run workflow** выберите `master`, в поле `publish` укажите `verify`, версию оставьте пустой. В задании `nuget` должен успешно пройти обмен токена, а шаг отправки должен быть пропущен. Такая проверка не создаёт пакеты, релиз или вложения.

При ошибке входа сверьте статус политики, имя профиля в action, ограничения среды, имена репозитория и файла workflow. Успешный вход подтверждает связь между сервисами. Версии пакетов и символы проверьте при следующем выпуске. Старые теги сохраняют исходную версию workflow. После первой успешной публикации проверьте, кто ещё использует старый ключ, прежде чем удалять секрет GitHub или отзывать ключ на nuget.org.

## Локальная публикация

```powershell
pwsh -File eng/publish-nuget.ps1 `
  -Version <version> `
  -Source https://api.nuget.org/v3/index.json `
  -ApiKey <api-key>
```

`publish-nuget.ps1` только публикует пакеты. Он не запускает post-publish проверку consumer flow автоматически, потому что распространение пакетов по NuGet feed может отставать от успешного push.

## Recovery релиза

`publish-packages.yml` поддерживает явный recovery path через `workflow_dispatch`.

По умолчанию `publish=false` проверяет версию без получения ключа. Указывайте `publish=true` только для реального выпуска. Этот режим отправляет пакеты в nuget.org, находит соответствующий GitHub Release или создаёт его для выбранного коммита, публикует в GitHub Packages и прикрепляет пакеты, символы и архив скилла. Для восстановления действуют те же ограничения на ветки и теги. Workflow принимает только официальный адрес nuget.org. Для корпоративного реестра используйте локальный скрипт с ключом этого реестра.

Если отправка в NuGet прошла, а шаг доставки в GitHub упал, версия уже опубликована на nuget.org. Исправьте ошибку GitHub и повторите только упавшие задания того же запуска, чтобы использовать артефакты успешной сборки. Для восстановления вложений менять версию не требуется.

## Проверка опубликованного consumer flow

Запускайте этот скрипт отдельно, если нужно проверить распространение пакетов по feed или локализовать проблему релиза:

```powershell
pwsh -File eng/verify-published-consumer.ps1 `
  -Version <version> `
  -Source https://api.nuget.org/v3/index.json
```

Необязательные переменные окружения:

- `NUGET_SOURCE`
- `NUGET_API_KEY`
- `NUGET_SYMBOL_SOURCE`
- `NUGET_SYMBOL_API_KEY`

## Рекомендации для корпоративного источника пакетов

Если организация-потребитель использует внутреннее зеркало:

- публикуйте пакеты в корпоративный источник;
- на стороне потребителя настраивайте `NuGet.Config` / `packageSourceMapping`;
- не переходите на зависимость через исходный код как на основной способ поставки.

## Проверочный список перед выпуском

```powershell
dotnet build AppAutomation.sln -c Release
dotnet test AppAutomation.sln -c Release
pwsh -File eng/pack.ps1 -Configuration Release
pwsh -File eng/smoke-consumer.ps1 -Configuration Release
pwsh -File eng/pack-skill.ps1
```

Публикация без этих шагов не считается подтверждённой.
