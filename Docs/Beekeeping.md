# Пчеловодство RedStar

База проверки — `beekeeping/dev` от `6c93b74b`. Движок RobustToolbox закреплён на `df4fc30b`. При подготовке окружения используйте указатели подмодулей из Git без обновления до вершины master.

## Где искать логику

* В `Content.Shared/_RedStar/Beekeeping` компоненты Beehive, BeeQueen и BeeFrame хранят состояние улья, матки и рамок. Части SharedBeehiveSystem отвечают за поимку, рамки, хранение и признаки. BeekeepingCVars задаёт серверные лимиты колоний и агрессивных пчёл на карте.
* В `Content.Server/_RedStar/Beekeeping/Systems` BeehiveSystem реагирует на изменение контейнеров, создаёт колонию при подселении матки, обновляет популяцию и производство. BeeScoutSystem ищет источники, BeeErrandSystem управляет вылетами. BeeQueenSystem и BeeSwarmSystem ведут цикл матки и роение. Для диких и мясных ульев см. WildBeehiveRuleSystem и части MeatBeehiveSystem, для вентиляции — BeeVentSystem.
* ApiaryAnalyzerSystem и общий контракт UI связывают сервер с ApiaryAnalyzerWindow в `Content.Client/_RedStar/Beekeeping/UI`. Клиентские визуализаторы находятся рядом в Visuals.
* В `Resources/Prototypes/_RedStar/Beekeeping` описаны признаки, типы мяса и модификаторы роя. Предметы и пчёлы находятся в `Resources/Prototypes/_RedStar/Entities/Objects/Specific/Beekeeping`. При изменении ID сверяйте ссылки с классами прототипов в Shared и сохраняйте атрибуцию ресурсов.

## Воспроизведение

Из корня репозитория с Python 3 и SDK .NET 10 выполните команды ниже. Нужен доступ к NuGet.org и каналу dotnet-eng на pkgs.dev.azure.com для Microsoft.DotNet.RemoteExecutor.

```bash
python3 RUN_THIS.py
git submodule status --recursive
project=Content.IntegrationTests/Content.IntegrationTests.csproj
dotnet restore "$project"
dotnet build "$project" -c DebugOpt --no-restore
dotnet test "$project" -c DebugOpt --no-build \
  --filter 'FullyQualifiedName~Content.IntegrationTests.Tests._RedStar.Beekeeping.' \
  -- RunConfiguration.TreatNoTestsAsError=true NUnit.ConsoleOut=0 NUnit.MapWarningTo=Failed
dotnet test Content.Tests/Content.Tests.csproj -c DebugOpt --no-build \
  -- RunConfiguration.TreatNoTestsAsError=true NUnit.ConsoleOut=0
```

Проект интеграционных тестов ссылается на клиент, сервер, общий код и Content.Tests. В каталоге `Content.IntegrationTests/Tests/_RedStar/Beekeeping` есть проверки размножения и опыления (BeeRulesTest), хранения и рамок, признаков, одежды, анализатора, охоты и прохода через вентиляцию. Два сценария MeatHuntTest могут вызвать Assert.Ignore при случайном выборе растительного роя. Проверяйте число реально выполненных тестов в TRX.

## Автоматические проверки

Стандартный Build & Test Debug слушает push и целевые ветки PR только для master, staging и stable. Вариант T3M4Z/RedStar на b031c453 ограничен их репозиторием и beekeeping/ci. Собственный workflow `.github/workflows/beekeeping.yml` запускается на push в beekeeping/** и PR в эти ветки, если workflow присутствует в проверяемой ревизии. Он сохраняет журналы и TRX на 14 дней в Actions → Beekeeping → Artifacts. При отказе сборки доступны только уже созданные файлы. Публикации и развёртывания в этом задании нет.

## Результаты на d21cda8360

[GitHub Actions, запуск 51963543005](https://github.com/AmbassadorCove/RedStar/actions/runs/51963543005) успешно восстановил зависимости без переопределений, собрал DebugOpt, выполнил оба тестовых шага и сохранил артефакт.

Локально на Debian 13 с SDK 10.0.405 прокси вернул HTTP 403 для dotnet-eng. Для проверки контента внешний файл MSBuild через CustomAfterMicrosoftCommonTargets исключил только ссылку Robust.UnitTesting на Robust.Shared.Maths.Tests. Пакеты восстановлены с NuGet.org. Этот вариант не проверяет математические тесты движка. После MSB4166 при параллельной сборке помогли `-m:1 --disable-build-servers`. Итог сборки — 0 ошибок, 623 предупреждения. По локальным TRX:

| Набор | Прошли | Ошибки | Пропуски |
| --- | ---: | ---: | ---: |
| Beekeeping | 96 | 0 | 0 |
| Content.Tests | 421 | 0 | 1 |

TestAlertManager заранее помечен Ignore из-за ограничения RobustUnitTest при загрузке дополнительных систем. Полный набор интеграционных тестов SS14 и ручная проверка в игре не проводились.

## Дальнейшие задачи

* Разрешить доступ к dotnet-eng в облаке и повторить штатный restore без локального исключения.
* Отдельно оценить предупреждения NuGet NU1903 для System.Text.Json 10.0.0 и YamlDotNet 18.1.0 в закреплённых зависимостях.
* Подготовить миграцию AngryBeehiveSystem на StatusEffectNew и обновить устаревшие вызовы SpawnEntity в тестах. Сохранить регрессионные проверки защиты одеждой, агрессии и хранения.
* Сделать выбор типа роя в MeatHuntTest воспроизводимым для обоих вариантов без изменения игровых вероятностей.
