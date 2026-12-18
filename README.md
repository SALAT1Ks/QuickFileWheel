# QuickFileWheel

Нативная оффлайн-утилита для **Windows 11** (`.NET 10` + `WPF`), работающая в системном трее. Объединяет прозрачное **радиальное меню** поверх Проводника Windows и компактный **флайаут у трея** в стиле Windows 11 Fluent Design для быстрой конвертации, объединения и обработки выделенных файлов.

> **Скачать готовую версию:** перейдите в раздел [**GitHub Releases**](https://github.com/SALAT1Ks/QuickFileWheel/releases/latest) и скачайте установщик `QuickFileWheel-Setup-1.0.0.exe` (ставится в `%LocalAppData%\Programs\QuickFileWheel` без прав администратора).

---

## Возможности

### `Shift` — Convert (Конвертация)
- **Документы и текст:**
  - `.docx` → **MD** (GitHub-Flavored Markdown через `pandoc.exe`).
  - `.docx` → **PDF** (через Microsoft Word COM → LibreOffice `soffice.exe` → встроенный рендер на `PDFsharp`).
  - `.pdf` → **DOCX** (3-уровневый пайплайн: Microsoft Word COM → LibreOffice `soffice.exe --infilter=writer_pdf_import` → извлечение через `PdfPig` + `pandoc.exe`).
  - `.pdf` → **MD** (нативное извлечение страниц, абзацев и заголовков по размеру шрифта через `UglyToad.PdfPig`).
  - `.pdf` / `.docx` → **TXT** (извлечение чистого текста в UTF-8).
  - `.txt` ↔ `.md` / `.markdown` (конвертация `TXT → MD` с автоподдержкой UTF-8 и Windows-1251, а также `MD → TXT` через `Markdig`).
- **Изображения и сборка PDF:**
  - Конвертация `.png`, `.jpg`, `.jpeg`, `.webp`, `.bmp`, `.gif`, `.heic`, `.heif`, `.avif` в **PNG**, **JPG**, **WEBP**, **BMP**, **ICO** (`Magick.NET-Q8-x64`, нативное чтение HEIC/HEIF/AVIF с фолбэком на `ffmpeg.exe` и упаковкой в 22-байтный заголовок ICO).
  - Сборка **1+ изображений в один PDF** (включая фото с телефона в HEIC/AVIF; каждое изображение на отдельной странице по своему размеру через `PDFsharp`).
- **Видео и аудио (`ffmpeg.exe`):**
  - Видео (`.mp4`, `.mkv`, `.mov`, `.webm`, `.avi`, `.wmv`) → **MP4** (`libx264` + `aac`, `-movflags +faststart`), **WEBM** (`libvpx-vp9` + `libopus`), **GIF** (высококачественная палитра `palettegen`/`paletteuse`), **MP3** (извлечение аудиодорожки).
  - Аудио (`.mp3`, `.wav`, `.flac`, `.ogg`, `.m4a`, `.aac`) → взаимная конвертация в **MP3**, **WAV**, **OGG**, **M4A**.
- **Табличные и структурированные данные:**
  - Взаимная конвертация между **CSV**, **JSON**, **XLSX** и **YAML** (`.csv`, `.json`, `.xlsx`, `.yaml`, `.yml`) с полной поддержкой кириллицы UTF-8 (`CsvHelper`, `ClosedXML`, `System.Text.Json`, `YamlDotNet`).

### `Ctrl` — Tools (Инструменты)
- **MERGE (PDF / документы / фото)** — быстрая склейка 2+ файлов (`.pdf`, `.docx` и изображений в любом сочетании) в один PDF по порядку выделения с умным автоименованием (`Имя1 + Имя2.pdf`, `Имя1 + Имя2 (+N).pdf`).
- **ORDER (PDF / документы / фото)** — открыть выделенные файлы (2+ из набора `.pdf`, `.docx`, изображения) во флайауте для ручной сортировки порядка drag-and-drop перед склейкой в PDF.
- **COMPRESS** — сжатие 1+ видео в H.264/AAC MP4 (`-crf 28`) с сохранением суффикса ` (compressed)`.
- **<10 MB (Discord)** — 2-проходное сжатие видео под целевой бюджет `9.2 МБ` с автоматическим расчётом битрейта и даунскейлом (`720p`/`480p`), суффикс ` (discord)`.
- **NO AUDIO** — мгновенное удаление аудиодорожки из видео без перекодирования (`-c:v copy -an`), суффикс ` (no-audio)`.
- **MERGE (видео)** — быстрая склейка 2+ видеофайлов в MP4 (`concat` copy для однородных `.mp4` с автоматическим фолбэком на `filter_complex`-нормализацию разрешения/SAR/аудио).
- **ORDER (видео)** — открыть 2+ видеофайлов во флайауте для перестановки порядка и редактирования имени перед склейкой в MP4.
- **ZIP** — упаковка любых выбранных файлов и папок в UTF-8 `.zip` архив без перезаписи существующих файлов.

### `Alt` — Actions (Действия)
- **COPY MD** — конвертация выбранного `.docx` или `.pdf` в Markdown сразу в буфер обмена Windows без создания файла на диске.
- **FLYOUT** — передать выделенные файлы в компактный флайаут у трея.

### Дополнительно
- **Неперезаписывающее сохранение (`OutputPathService`):** сохранение рядом с исходником (или в выбранную папку по умолчанию) с автоматическим добавлением ` (1)`, ` (2)` при совпадении имени.
- **Неблокирующие toast-уведомления:** индикация прогресса/результата и кнопка «Открыть в папке» (`explorer.exe /select`).
- **Single Instance с 200 мс батчингом:** при выборе нескольких файлов через контекстное меню ПКМ процессы объединяются в один общий набор и открывают одно радиальное меню.
- **Интеграция с Windows без прав администратора:** автозапуск (`HKCU\...\Run`) и пункт в контекстном меню ПКМ (`HKCU\Software\Classes\*\shell\QuickFileWheel`).

---

## Управление и хоткеи

| Способ вызова | Поведение |
|---|---|
| **Двойное нажатие `Shift`** *(поверх Проводника / Рабочего стола с выделением)* | Открывает радиальное меню сразу на вкладке **Convert** |
| **Двойное нажатие `Ctrl`** *(поверх Проводника / Рабочего стола с выделением)* | Открывает радиальное меню сразу на вкладке **Tools** |
| **Двойное нажатие `Alt`** *(поверх Проводника / Рабочего стола с выделением)* | Открывает радиальное меню сразу на вкладке **Actions** |
| **`Alt + Q`** *(настраивается в параметрах)* | Вызов радиального меню в любой момент (если ничего не выделено — демо-режим) |
| **ЛКМ по иконке в трее** | Открывает/скрывает компактный **флайаут** (Drag & Drop, сортировка PDF, настройки) |
| **ПКМ по иконке в трее** | Контекстное меню: радиальное меню, флайаут, настройки, выход |
| **Контекстное меню ПКМ Проводника** *(при включении в настройках)* | Прямой запуск обработки выбранных файлов |

Внутри открытого радиального меню категории **Shift / Ctrl / Alt** переключаются как нажатием клавиш-модификаторов, так и кликом по нижней капсуле. Клик в центр, `Esc` или потеря фокуса закрывают колесо.

> В модуле `DoubleTapHotkeyService` (`WH_KEYBOARD_LL`) встроен фильтр ложных срабатываний: игнорируется автоповтор при удержании клавиши, учитывается окно `350 мс` между чистыми тапами и сбрасывается состояние при нажатии любой другой клавиши (быстрые `Ctrl+C` → `Ctrl+V`, `Alt+Tab` или ввод текста с `Shift` не вызывают меню). Вызов двойным нажатием можно включать и отключать на лету в настройках.

---

## Требования и внешние движки

- **ОС:** Windows 10 / Windows 11 (x64).
- **Среда выполнения (для запуска без self-contained):** .NET 10 Desktop Runtime (`Microsoft.WindowsDesktop.App 10`).

Опциональные внешние движки (ищутся автоматически через `EngineLocator` сначала в папке **`./tools/`** рядом с `QuickFileWheel.exe`, затем в системном **`PATH`**):

- **FFmpeg (`ffmpeg.exe`)** — требуется для видео/аудио конвертации, GIF, сжатия под Discord (<10 МБ), склейки видео и декодирования `.heic`/`.heif`/`.avif`:
  ```powershell
  winget install Gyan.FFmpeg
  ```
- **Pandoc (`pandoc.exe`)** — требуется для `DOCX → MD` и используется как фолбэк уровня 3 для `PDF → DOCX`:
  ```powershell
  winget install JohnMacFarlane.Pandoc
  ```
- **Microsoft Word** *(если установлен в системе)* или **LibreOffice (`soffice.exe`)** — обеспечивают максимально точное преобразование макета для `DOCX → PDF` и `PDF → DOCX`:
  ```powershell
  winget install TheDocumentFoundation.LibreOffice
  ```

Вы можете скопировать `ffmpeg.exe` и `pandoc.exe` напрямую в подпапку `./tools/` рядом с исполняемым файлом — статус обнаруженных движков отображается в настройках приложения (`Настройки → Внешние движки`).

---

## Сборка из исходников

### Требования для сборки
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows)

### Сборка и запуск
```powershell
git clone https://github.com/SALAT1Ks/QuickFileWheel.git
cd QuickFileWheel
dotnet build -c Release
dotnet run --configuration Release
```

### Публикация в компактный одиночный `.exe`
```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ./publish
```
Готовый файл будет расположен в `./publish/QuickFileWheel.exe` (при необходимости положите `ffmpeg.exe` и `pandoc.exe` рядом в `./publish/tools/`).

### Сборка Windows-установщика (`Inno Setup 6`)
```powershell
.\build-installer.ps1                 # лайт-установщик (без ffmpeg/pandoc)
.\build-installer.ps1 -IncludeTools   # полная версия с ffmpeg.exe и pandoc.exe
```
Готовый установщик сохраняется в `./dist/QuickFileWheel-Setup-1.0.0.exe`.

---

## Структура проекта

```text
QuickFileWheel/
├── Assets/
│   └── app.ico                     # Иконка приложения (.exe и меню ПКМ Проводника)
├── App.xaml / App.xaml.cs          # Точка входа, трей, IPC, хоткеи и жизненный цикл окон
├── ARCHITECTURE.md                 # Архитектурная спецификация проекта
├── QuickFileWheel.csproj           # Конфигурация .NET 10 WPF и NuGet-зависимости
├── Controls/
│   └── RadialWheelControl.cs       # Кастомная векторная отрисовка секторов и полярный hit-test
├── Converters/                     # Реализации IFileConverter и каталог ConverterCatalog
├── Core/
│   ├── ActionResolver.cs           # Фильтрация доступных действий под набор файлов
│   ├── EngineLocator.cs            # Поиск pandoc.exe / soffice.exe в ./tools/ и PATH
│   ├── IFileConverter.cs           # Единый контракт конвертеров
│   └── OutputPathService.cs        # Умное именование и защита от перезаписи
├── Models/                         # FileItem, AppSettings, ActionCategory, Options/Result
├── Services/
│   ├── DoubleTapHotkeyService.cs   # WH_KEYBOARD_LL детектор двойного Shift / Ctrl / Alt
│   ├── GlobalHotkeyService.cs      # Системный хоткей (Alt + Q) через RegisterHotKey
│   ├── ExplorerSelectionService.cs # Получение выделения из Проводника/Рабочего стола (COM)
│   ├── SingleInstanceService.cs    # Mutex + NamedPipe с батчингом (200 мс)
│   ├── SettingsService.cs          # Сохранение настроек в %AppData%\QuickFileWheel\settings.json
│   ├── ContextMenuRegistrar.cs     # Регистрация в меню ПКМ через HKCU
│   └── StartupRegistrar.cs         # Автозапуск через HKCU\...\Run
├── ViewModels/                     # RadialMenuViewModel, FlyoutViewModel, SettingsViewModel
├── Views/                          # RadialMenuWindow, FlyoutWindow, ToastNotificationWindow, TrayHostWindow
└── tools/                          # Папка для локальных бинарников (исключена из Git)
```
