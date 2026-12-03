# Модуль «Экспорт листов в DWG»

## Статус

Реализовано и запушено в `main` коммитом `5af4d2d`.
Сборка `Debug.R21` и `Debug.R25` проходит без ошибок и предупреждений.
Ручная проверка в Revit — по списку ниже.

## Задача

Убрать ручное протыкивание листов при экспорте в DWG: своё окно с деревом листов,
поиском и групповыми галочками, пакетный экспорт по одному DWG на лист.

Склейку в один DWG с вкладками делает пользователь в AutoCAD через ModPlus
«Объединение листов Revit» (команда `_mpRevitSheetsMerging`). Поэтому модуль обязан
выгружать именно так, как требует ModPlus:

- один DWG на один лист;
- без внешних ссылок (в API `DWGExportOptions.MergedViews = true`, в UI это
  выключенная галка «Экспортировать виды на листах и связи как внешние ссылки»);
- имя файла начинается с номера листа, чтобы ModPlus сортировал вкладки по порядку.

## Что делаем

### Кнопка

Вкладка «Assembling Manager» → панель «Листы» → «Экспорт в DWG».

### Окно экспорта

- Дерево листов как в диспетчере проекта (`BrowserGroupService.BuildSheetTree`).
- У групп тройная галочка: клик выбирает/снимает всю группу.
- Поиск по номеру и имени листа; при совпадении с именем группы показываются все её листы.
- «Выбрать всё» работает по видимым (отфильтрованным) листам, «Снять всё» — по всем.
- Счётчик «Выбрано: N из M».
- Настройки:
  - схема экспорта DWG из модели (`BaseExportOptions.GetPredefinedSetupNames`,
    `DWGExportOptions.GetPredefinedOptions`) или стандартные настройки Revit;
  - папка выгрузки + «Обзор…»;
  - необязательный префикс имени;
  - формат имени: `{префикс}{номер} - {имя}.dwg`;
  - «Открыть папку после экспорта».
- Настройки запоминаются в `%APPDATA%\AssemblingManager\dwg-export-settings.json`.

### Экспорт

- Проверка `OptionalFunctionalityUtils.IsDWGExportAvailable()`.
- Листы-заполнители и `!CanBePrinted` показываются серыми и не экспортируются.
- Экспорт по одному листу в цикле: управляем именами, видим ошибки по каждому листу.
- `DWGExportOptions.MergedViews = true`.
- Прогресс-окно с отменой между листами (модель не блокируется намертво).
- Отчёт: сколько выгружено, пропущено, ошибок, перезаписано, время; кнопка «Открыть папку».
- Перед перезаписью существующих файлов — подтверждение.
- Транзакции не нужны: модель только читается.

## Файлы

Новые:

- `src/AssemblingManager.Core/Models/DwgExportModels.cs`
- `src/AssemblingManager.Revit/Commands/ExportSheetsCommand.cs`
- `src/AssemblingManager.Revit/Services/DwgSheetExportService.cs`
- `src/AssemblingManager.Revit/Services/ExportSettingsStorage.cs`
- `src/AssemblingManager.Revit/Views/ExportSheetTreeItem.cs`
- `src/AssemblingManager.Revit/Views/ExportSheetsDialog.xaml` + `.cs`
- `src/AssemblingManager.Revit/Views/ExportProgressDialog.xaml` + `.cs`
- `src/AssemblingManager.Revit/Views/ExportReportDialog.xaml` + `.cs`
- `src/AssemblingManager.Revit/Resources/ExportDwg32.png`, `ExportDwg16.png`

Правки:

- `src/AssemblingManager.Revit/App.cs` — кнопка на панели «Листы».
- `README.md` — раздел про новый модуль.
- `docs/realized/export-sheets-dwg.md` — этот план.

## Ручная проверка

1. Собрать и развернуть плагин, открыть Revit.
2. Кнопка «Экспорт в DWG» появилась на панели «Листы».
3. Окно открывается, дерево совпадает с диспетчером листов.
4. Галочка на группе выбирает все листы группы; поиск фильтрует; счётчик правильный.
5. Выгрузить 2–3 листа:
   - получилось 2–3 DWG, по одному на лист;
   - нет папок/файлов с XRef;
   - имена начинаются с номеров листов.
6. Открыть DWG в AutoCAD: есть вкладка листа, рамка и чертёж на месте.
7. Прогнать ModPlus «Объединение листов Revit»: вкладки в порядке номеров листов.
8. Проверить отмену экспорта, пустой выбор, лист-заполнитель, имя с запрещёнными символами.
9. Проверить на целевой версии Revit (2021 и/или 2025).

## Итог

- [x] Core-модели и хранение настроек
- [x] Сервис экспорта
- [x] Дерево, окно экспорта, прогресс, отчёт
- [x] Команда и кнопка на ленте
- [x] Иконки
- [x] Сборка (`Debug.R21` и `Debug.R25` — без ошибок и предупреждений)
- [x] README
- [x] Ручная проверка пользователем в Revit
- [x] Коммит и пуш

Коммит: `5af4d2d feat(sheets): add batch DWG export module`.
