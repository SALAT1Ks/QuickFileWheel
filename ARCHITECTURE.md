# ARCHITECTURE.md — QuickFileWheel (Windows 11, .NET 10 + WPF)

## 1. Цель проекта
Лёгкая нативная оффлайн-утилита для Windows 11, постоянно работающая в системном трее.
Два основных UX-режима:
1. **Радиальное меню (Radial Wheel Overlay)** — прозрачное круговое меню, всплывающее поверх Проводника строго под курсором для мгновенных операций над выделенными файлами.
2. **Компактный флайаут у трея (Tray Flyout)** — окно в стиле Windows 11 / Fluent Design для Drag & Drop, ручной перестановки порядка файлов перед склейкой PDF, просмотра прогресса, копирования результата в буфер и настроек.

## 2. Стек и пакеты (NuGet)
- **Платформа:** .NET 10 (`net10.0-windows`), WPF, C# 14.
- **UI и MVVM:** `WPF-UI` (Fluent Design / Mica / TrayIcon), `CommunityToolkit.Mvvm`.
- **Нативные конвертеры (подключаются на Итерации 2):**
  - `PDFsharp` — объединение PDF и сборка картинок в PDF.
  - `UglyToad.PdfPig` — базовое извлечение текста из PDF в Markdown.
  - `SixLabors.ImageSharp` — конвертация изображений (`PNG`, `JPG`, `WEBP`, `BMP`, `ICO`).
  - `CsvHelper`, `ClosedXML`, `YamlDotNet`, `System.Text.Json` — конвертация табличных и текстовых данных (`CSV`, `JSON`, `XLSX`, `YAML`).
- **Внешние CLI-движки (опциональные, через `CliWrap`):**
  - `pandoc.exe` — качественная конвертация `.docx` -> `.md`.
  - `ffmpeg.exe` — конвертация аудио/видео (на будущее).
  - Локальный Python-скрипт (`pymupdf4llm` / `markitdown`) — опциональный продвинутый движок для сложных PDF -> `.md`.

## 3. Архитектура и слои

### 3.1. Системная оболочка (`Services/`)
- **SingleInstanceService (`Mutex` + `NamedPipeServerStream`):** гарантирует работу в одном экземпляре. Повторный запуск с аргументами (например, из контекстного меню ПКМ) передаёт пути файлов в активный процесс и сразу завершается.
- **GlobalHotkeyService (`RegisterHotKey`):** регистрирует системный хоткей вызова радиального меню (по умолчанию `Alt + Q`).
- **ExplorerSelectionService:** получает пути выделенных файлов из активного окна Проводника Windows (или Рабочего стола) через COM `Shell.Application` (использовать late-binding `Type.GetTypeFromProgID("Shell.Application")` и `dynamic`, без привязки к Interop-сборкам).
- **ContextMenuRegistrar:** добавляет/удаляет пункт в контекстном меню ПКМ через `HKCU\Software\Classes\*\shell` (права администратора не требуются).

### 3.2. Радиальное меню (`Views/RadialMenuWindow.xaml`, `Controls/RadialWheelControl.cs`)
- Прозрачное окно без рамок (`AllowsTransparency="True"`, `WindowStyle="None"`, `Background="Transparent"`, `Topmost="True"`, `ShowInTaskbar="False"`).
- Открывается по центру ровно под курсором мыши с обязательным пересчётом системного DPI (`VisualTreeHelper.GetDpi` / `TransformFromDevice`).
- **Геометрия и Hit-Testing:**
  - Сектора кольца рисуются векторной геометрией (`Path` / `StreamGeometry`) с зазорами и скруглёнными углами.
  - Активный сектор определяется математически по полярным координатам курсора относительно центра кольца (`atan2(dy, dx)` и расстояние `r`).
  - Курсор внутри центрального круга снимает выделение сектора (клик в центр или `Esc` закрывают меню без запуска действия).
- **Категории режимов (нижняя капсула):**
  - `Shift` — `Convert`
  - `Ctrl` — `Tools`
  - `Alt` — `Actions`
  - Переключение работает как нажатием клавиш-модификаторов на клавиатуре при открытом окне, так и кликом по соответствующей кнопке в нижней капсуле.

### 3.3. Ядро и роутинг (`Core/`)
- **ActionCategory:** `Convert`, `Tools`, `Actions`.
- **Контракт `IFileConverter`:**
  - `string Id`, `string ShortLabel` (подпись на секторе), `string Description` (подпись в центре колеса), `ActionCategory Category`.
  - `bool CanHandle(IReadOnlyList<FileItem> files)` — определяет применимость к выбранному набору файлов.
  - `bool RequiresInteractiveUi` — `true`, если действие должно открыть флайаут (например, для ручной сортировки порядка PDF).
  - `Task<ConversionResult> ExecuteAsync(IReadOnlyList<FileItem> files, ConversionOptions options, IProgress<double> progress, CancellationToken ct)`.
- **ActionResolver:** фильтрует все зарегистрированные `IFileConverter` под текущие файлы и отдаёт список по активной категории.
- **EngineLocator:** ищет внешние утилиты (`pandoc.exe`, `ffmpeg.exe`) сначала в `./tools/` рядом с `.exe`, затем в системном `PATH`.
- **OutputPathService:** по умолчанию сохраняет результат рядом с исходным файлом, никогда не перезаписывает существующие файлы (добавляет ` (1)`, ` (2)`).

### 3.4. Целевой функционал (MVP)
- **Convert (`Shift`):** `.docx`/`.pdf` -> `MD`, `TXT`; картинки -> `WEBP`, `PNG`, `JPG`, `ICO`, `PDF`; данные (`CSV`, `JSON`, `XLSX`, `YAML`) -> конвертация между собой.
- **Tools (`Ctrl`):** 2+ `.pdf` -> `MERGE` (быстрая склейка) и `ORDER` (открыть флайаут для изменения порядка перед склейкой); любые файлы -> `ZIP`.
- **Actions (`Alt`):** `COPY MD` (конвертация `.docx`/`.pdf` сразу в буфер обмена), `FLYOUT` (открыть выбранные файлы во флайауте).

## 4. Структура проекта
```text
QuickFileWheel/
├── App.xaml / App.xaml.cs
├── ARCHITECTURE.md
├── Models/
│   ├── ActionCategory.cs
│   ├── FileItem.cs
│   ├── ConversionOptions.cs
│   └── ConversionResult.cs
├── Core/
│   ├── IFileConverter.cs
│   ├── ActionResolver.cs
│   ├── EngineLocator.cs
│   └── OutputPathService.cs
├── Services/
│   ├── SingleInstanceService.cs
│   ├── GlobalHotkeyService.cs
│   ├── ExplorerSelectionService.cs
│   └── ContextMenuRegistrar.cs
├── Converters/
├── Controls/
│   └── RadialWheelControl.cs
├── ViewModels/
│   ├── RadialMenuViewModel.cs
│   ├── FlyoutViewModel.cs
│   └── SettingsViewModel.cs
├── Views/
│   ├── RadialMenuWindow.xaml
│   ├── FlyoutWindow.xaml
│   └── SettingsWindow.xaml
└── tools/
