# VolumeFlyout — план проекта

Лёгкий оверлей громкости для Windows 11 в стиле системного OSD: тёмная карточка сверху по центру,
управление громкостью и медиа (SMTC), без перехвата фокуса, живёт в трее.

---

## 0. Окружение (проверено)

| Пункт | Значение |
|---|---|
| ОС | Windows 11 25H2, build 26200 |
| .NET SDK | ставится `Microsoft.DotNet.SDK.10` (winget) |
| .NET Runtime | 8.0.34, 10.0.15 (Desktop + Core) |
| Visual Studio | нет и не нужен, только `dotnet` CLI |
| Рабочая папка | `C:\javaProjects\VolumeFlyout` |

---

## 1. Зафиксированные решения

| Решение | Выбор | Почему |
|---|---|---|
| UI-стек | WPF, `net10.0-windows10.0.22621.0` | .NET 8 вне поддержки с 10.11.2026; .NET 10 LTS до 11.2028 |
| «Стекло» | Полупрозрачная карточка (`AllowsTransparency` + свой `Border`) | дёшево, стабильно; acrylic — опция этапа 3 |
| Трей | `H.NotifyIcon.Wpf` | XAML-меню в стиле Win11, активно поддерживается |
| Аудио | `NAudio.Wasapi` | готовый `IAudioEndpointVolume` + колбэки |
| SMTC | WinRT из TFM, без NuGet | `Microsoft.Windows.SDK.Contracts` на .NET 8+ ломает сборку |
| MVVM | ручной `INotifyPropertyChanged` | минус одна зависимость, кода на 20 строк |

**Не ставим:** `Microsoft.Windows.SDK.Contracts`, `NAudio.Wasapi 22.0.0` (неофициальный пакет-подделка).

---

## 2. Архитектура

```
 VK_VOLUME_* / колесо / микшер / другие приложения
        │
        ▼  COM-колбэк (НЕ UI-поток)
 ┌──────────────────────┐
 │ Audio/VolumeService  │  NAudio: IAudioEndpointVolume
 │  • Changed(percent,  │  • подавление self-echo (250 мс)
 │    muted)            │  • re-hook при смене устройства
 └──────┬───────────────┘
        ▼ Dispatcher (SynchronizationContext)
 ┌──────────────────────┐        ┌─────────────────────────┐
 │ Ui/FlyoutController  │───────►│ Media/SmtcService       │  (этап 2)
 │  • state machine     │◄───────│  • pull-модель          │
 │  • hide deadline     │        │  • подписки только      │
 │  • watchdog 100 мс   │        │    пока окно видимо     │
 └──────┬───────────────┘        └─────────────────────────┘
        ▼
 ┌──────────────────────────────────────────┐
 │ Ui/FlyoutWindow                          │
 │  AllowsTransparency, WindowStyle=None    │
 │  ShowActivated=False, Topmost,           │
 │  WS_EX_NOACTIVATE + WM_MOUSEACTIVATE     │
 └──────────────────────────────────────────┘
        ▲
 ┌──────┴──────────┐   ┌──────────────────┐   ┌────────────────┐
 │ Tray/TrayHost   │   │ Services/Startup │   │ Interop/Native │
 │ Показать        │   │ HKCU\...\Run     │   │ no-activate,   │
 │ Автозапуск ☑    │   │ + `--autostart`  │   │ монитор, DPI   │
 │ Выход           │   └──────────────────┘   └────────────────┘
 └─────────────────┘
```

### Ключевые принципы

1. **Фокус не крадём.** Четыре уровня защиты: `WS_EX_NOACTIVATE`, `ShowActivated=False`,
   `WM_MOUSEACTIVATE → MA_NOACTIVATE`, `SetWindowPos(SWP_NOACTIVATE)`.
2. **CPU в покое = 0.** Скрытое окно не рендерится; watchdog-таймер работает только пока окно видимо.
3. **SMTC — pull, не push.** Снимок читается в момент показа; подписки живут только на время видимости.
4. **Один контроллер владеет окном.** `FlyoutController` — единственное место с таймерами и анимациями.

### Контракты

```csharp
interface IVolumeService {
    int  Percent { get; }
    bool IsMuted { get; }
    event EventHandler<VolumeChangedEventArgs> Changed;   // всегда в UI-потоке
    void SetPercent(int value);
    void ToggleMute();
}

interface ISmtcService {                                  // этап 2
    Task<MediaSnapshot?> GetSnapshotAsync(CancellationToken ct);
    Task TogglePlayPauseAsync();
    Task SkipNextAsync();
    Task SkipPreviousAsync();
    Task SeekAsync(TimeSpan position);
    event EventHandler? SessionChanged;
}

sealed record MediaSnapshot(
    string Title, string Artist, string SourceApp,
    BitmapSource? Artwork,
    bool IsPlaying, bool CanSeek,
    TimeSpan Position, TimeSpan Duration);
```

---

## 3. Структура решения

```
VolumeFlyout/
├─ PLAN.md
├─ VolumeFlyout.sln
├─ tools/make-icon.ps1              генерация Assets/tray.ico
└─ src/VolumeFlyout/
   ├─ VolumeFlyout.csproj
   ├─ app.manifest                  PerMonitorV2
   ├─ App.xaml / App.xaml.cs        composition root, mutex, ShutdownMode
   ├─ Assets/tray.ico
   ├─ Audio/VolumeService.cs
   ├─ Audio/VolumeChangedEventArgs.cs
   ├─ Interop/NativeMethods.cs
   ├─ Interop/WindowInterop.cs      no-activate, позиция, DPI
   ├─ Services/StartupService.cs    HKCU Run
   ├─ Services/Log.cs               файловый лог в %LocalAppData%
   ├─ Tray/TrayIconHost.cs
   ├─ Ui/FlyoutWindow.xaml(.cs)
   ├─ Ui/FlyoutController.cs
   ├─ Ui/FlyoutViewModel.cs
   ├─ Themes/Theme.xaml             цвета, стили кнопок и слайдера
   ├─ Media/SmtcService.cs          этап 2
   ├─ Input/VolumeKeyHook.cs        этап 3: WH_KEYBOARD_LL, скрытие штатного OSD
   └─ Services/SettingsStore.cs     этап 3: settings.json
```

---

## 4. NuGet

| Пакет | Версия | Зачем |
|---|---|---|
| `NAudio.Wasapi` | 3.3.0 | Core Audio: endpoint volume, mute, колбэки |
| `H.NotifyIcon.Wpf` | 2.4.1 | иконка в трее + меню |
| — | — | WinRT/SMTC берётся из TFM, отдельный пакет не нужен |

---

## 5. Этапы

### Этап 1 — каркас: трей + громкость + flyout без перехвата фокуса

- [x] SDK 10, solution, csproj, app.manifest
- [x] single-instance mutex, `ShutdownMode=OnExplicitShutdown`, лог исключений
- [x] трей: Показать / Автозапуск / Выход
- [x] `StartupService` (HKCU Run + `--autostart`)
- [x] `VolumeService` (NAudio): чтение, установка, mute, self-echo guard, смена устройства
- [x] `FlyoutWindow`: no-activate plumbing, topmost, tool-window
- [x] позиционирование: work area монитора активного окна, top-center, DPI-aware
- [x] pre-warm окна (первый показ без задержки)
- [x] анимации in/out (fade + slide), отмена hide при новом событии
- [x] hide deadline 2.5 с + watchdog 100 мс + удержание при наведении
- [x] Win11-слайдер, кнопка mute, число 0–100

**Приёмка:** клавиши громкости → одна плавная карточка; фокус остаётся в активном окне;
скрытие через 2.5 с; наведение удерживает; drag слайдера не вызывает рекурсию.

### Этап 2 — SMTC

- [x] `SmtcService`: `RequestAsync` с таймаутом, кэш менеджера, graceful degradation
- [x] снимок: media properties + playback info + timeline (`MediaSnapshot`, `CapturedAt` для экстраполяции)
- [x] обложка: `IRandomAccessStreamReference` → `BitmapImage` (`OnLoad` + `Freeze`), кэш по сессии/треку, `DecodePixelWidth=128`
- [x] layout compact/full по `PlaybackStatus == Playing` на момент показа
- [x] прогресс: локальный тик 1 с только при видимости и воспроизведении, sync по `TimelinePropertiesChanged`
- [x] seek кликом по полосе (`TryChangePlaybackPositionAsync`, учёт `IsPlaybackPositionEnabled`)
- [x] кнопки prev / play-pause / next с учётом `Controls.*`
- [x] человекочитаемый источник (`SourceAppUserModelId` → имя): `PackageManager` → реестр → процесс → словарь
- [x] подписки на менеджер и сессию живут всегда (нужно знать, играет ли что-то, ещё до показа);
      тик прогресса идёт только при видимом окне

**Приёмка:** Spotify / YouTube в Edge / Яндекс.Музыка — обложка ≤150 мс, кнопки и seek работают,
тайминг не уезжает; без медиа — компактная полоска.

> Отклонение от плана: подписки не снимаются при скрытии. Иначе при показе карточки
> неизвестно, играет ли медиа, и пришлось бы ждать WinRT после нажатия клавиши громкости.
> Стоимость — несколько событий на смену трека/паузу, тик прогресса всё равно только при видимом окне.

### Этап 3 — полировка

- [x] опция настоящего acrylic (`DWMWA_SYSTEMBACKDROP_TYPE`) с fallback
- [x] типографика Win11 (`Segoe UI Variable`), тени, hover-состояния
- [x] опциональное скрытие штатного OSD (`WH_KEYBOARD_LL`), по умолчанию выкл.
- [x] настройки в трее → `settings.json`
- [x] robustness: `TaskbarCreated`, `PowerModeChanged`, смена аудиоустройства
- [x] perf-пасс: замеры памяти/CPU через `Get-Process`, idle-профиль
- [x] publish: R2R + single-file, иконка, версия 0.3.0, README

---

## 6. Грабли и обходы

| Грабли | Обход |
|---|---|
| Нет SDK | `winget install Microsoft.DotNet.SDK.10` |
| .NET 8 EOL | TFM `net10.0-windows` |
| `Microsoft.Windows.SDK.Contracts` конфликтует с .NET 8+ | не ставить; WinRT из TFM |
| WinRT-события не в UI-потоке | иммутабельные DTO + `Dispatcher` |
| `RequestAsync` зависает | timeout 3 с + `try/catch` |
| Обложка течёт / держит поток | `CacheOption=OnLoad` + `Freeze()` + лимит размера |
| Тайминг «застывает» | локальный тик 1 с при видимости |
| Feedback-loop громкости | подавление колбэков 250 мс после своей записи |
| Смена устройства вывода | `IMMNotificationClient` → re-hook |
| Кража фокуса | 4 уровня: NOACTIVATE + ShowActivated=false + MA_NOACTIVATE + SWP_NOACTIVATE |
| `AllowsTransparency` несовместим с DWM-скруглением | свой `Border CornerRadius` |
| `Topmost` не выше exclusive fullscreen | ограничение ОС; borderless — ок |
| `MouseLeave` не приходит | watchdog по `IsMouseOver` вместо событий |
| Первый показ тормозит | pre-warm окна на старте |
| `Close()` убивает прогрев | только `Hide()` |
| `ShutdownMode` по умолчанию | `OnExplicitShutdown` |
| Иконка трея после рестарта explorer | `TaskbarCreated` |
| `PublishTrimmed` ломает WPF | выключен |
| DPI / второй монитор | `PerMonitorV2` + `GetDpiForMonitor` |

---

## 7. Бюджет

| Метрика | Цель |
|---|---|
| Idle working set | 55–90 MB |
| CPU в покое | 0% |
| CPU при анимации | 1–3% |
| First show (после pre-warm) | 10–20 мс |
| Память после 100 циклов | без роста |

---

## 8. Как проверить вручную

### Быстрый прогон (5 минут)

1. Запустить `src\VolumeFlyout\bin\Release\net10.0-windows10.0.22621.0\VolumeFlyout.exe`.
   В трее появляется иконка динамика, карточка показывается один раз при ручном старте.
2. **Громкость.** Нажать клавиши громкости на клавиатуре (или Fn-комбинацию).
   Карточка плавно выезжает сверху по центру, число и ползунок совпадают с системными.
3. **Фокус.** Открыть Блокнот, поставить туда курсор, нажать клавишу громкости.
   Курсор в Блокноте должен продолжать мигать — фокус не уходит.
4. **Автоскрытие.** Ничего не трогать — карточка исчезает примерно через 2.5 с.
5. **Удержание.** Навести курсор на карточку и подождать 5–10 с — она остаётся.
   Увести курсор — исчезает через 2.5 с.
6. **Ползунок.** Кликнуть в любое место трека и протащить — громкость плавно меняется,
   число обновляется, звук в колонках меняется.
7. **Mute.** Клик по динамику — иконка становится перечёркнутой, звук пропадает.
   Повторный клик возвращает.
8. **Трей.** Правый клик по иконке: «Показать» / «Автозапуск» / «Выход».
   «Автозапуск» ставит галочку и пишет `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
9. **Второй экземпляр.** Запустить exe ещё раз — второй процесс молча завершится.
10. **Автозапуск без окна.** Запустить `VolumeFlyout.exe --autostart` — карточка не появляется.

### Проверка ресурсов

```powershell
$p = Get-Process VolumeFlyout
"{0} MB private, {1} MB ws" -f [int]($p.PrivateMemorySize64/1MB), [int]($p.WorkingSet64/1MB)
# подождать 10 секунд и сравнить CPU — дельта должна быть 0.000
```

### Лог

`%LocalAppData%\VolumeFlyout\app.log` — старт, prewarm, ошибки.

---

## 9. Статус

**Этап 1 — готов** (проверено вживую 29.11.2026):

| Проверка | Результат |
|---|---|
| Клавиши громкости → карточка | ✅ |
| Фокус не перехватывается (показ и клик) | ✅ `GetForegroundWindow` не меняется |
| Удержание при наведении > 4 с | ✅ |
| Автоскрытие после ухода курсора | ✅ |
| Drag ползунка с любого места трека | ✅ |
| Mute по клику | ✅ |
| Внешние изменения громкости подхватываются | ✅ |
| `--autostart` без показа окна | ✅ |
| Single instance | ✅ второй процесс выходит за ~370 мс |
| Память: idle | 57 MB private / ~110 MB WS |
| Память: 380 циклов показа | 66 MB private, вышла на плато (утечки нет) |
| CPU в покое | 0% (дельта 0.000 за 5 с) |
| CPU на показ | ~19 мс на цикл (анимация 160–220 мс) |

**Этап 2 — готов** (проверено вживую 30.11.2026):

| Проверка | Результат |
|---|---|
| Реальная сессия из Firefox (YouTube / Яндекс.Музыка) | ✅ заголовок, артист, обложка |
| Локальный файл с ID3-тегами | ✅ «Paid» / San Quinn… / встроенная обложка |
| Обложка | ✅ `BitmapImage` 128 px, `Freeze`, кэш по сессии+треку |
| Пауза / плей с карточки | ✅ глиф меняется, позиция замирает |
| Seek кликом по полосе | ✅ 50 % → 1:46 из 3:30 |
| Тайминг | ✅ 0:53 / 2:13 совпадает с плеером, тик только при видимости |
| Ничего не играет / пауза → компакт | ✅ высота окна 94 DIP вместо 198 |
| Имя источника | ✅ Firefox, Яндекс.Музыка, Медиаплеер Windows, ModernFlyouts |
| Ошибки в логе | ✅ после фикса `IgnoreImageCache` — ни одной |
| Память после 12 показов с медиа | 59 MB private / 128 MB WS |
| CPU в покое | 0.000 за 10 с |

Что чинилось по ходу:
- `BitmapCreateOptions.IgnoreImageCache` при потоковом источнике роняет WPF в `ImagingCache.RemoveFromCache(null)` — убрано.
- `SourceAppUserModelId` для распакованных приложений приходит как `app.exe`, а `GetApplicationUserModelId` отдаёт полный путь — добавлено сравнение по имени файла.
- Имя упакованного приложения берётся из `PackageManager.FindPackagesForUser("", familyName)` (локализованное), с фолбэками на реестр и словарь.

Отложено на этап 3: полировка, настройки, скрытие штатного OSD, acrylic.

**Этап 3 — готов** (проверено вживую 30.11.2026):

| Проверка | Результат |
|---|---|
| Правки конца этапа 2: обложка за переключением трека | ✅ next/prev в реальной сессии — обложка и текст обновляются оба раза |
| Медиа-блок на паузе | ✅ сессия на паузе показывается с обложкой и кнопкой play |
| Анимация ухода (улетает вверх) | ✅ glass: fade + slide; acrylic: slide самого окна |
| Акрил (`DWMWA_SYSTEMBACKDROP_TYPE = TransientWindow`) | ✅ настоящее размытие, скругление DWM, тёмный tint |
| Живое переключение оформления из трея | ✅ acrylic → glass без перезапуска, окно пересоздаётся |
| Fallback акрила | ✅ ниже 22621 пункт меню выключен; при отказе DWM — плотный фон |
| Скрытие штатного OSD (`WH_KEYBOARD_LL`) | ✅ клавиши громкости и медиа глотаются, работают через сервисы; медиа-клавиши без сессии пропускаются |
| `settings.json` | ✅ `%LocalAppData%\VolumeFlyout\settings.json`, атомарная запись |
| Меню трея | ✅ Показать / Оформление (Плотная карточка, Акрил) / Скрывать системный индикатор / Автозапуск / Выход |
| `TaskbarCreated` | ✅ message-only окно + `ForceCreate` иконки |
| `PowerModeChanged` (Resume) | ✅ re-attach аудио, refresh SMTC, пересоздание иконки |
| Фокус при показе и кликах | ✅ `GetForegroundWindow` не меняется |
| Стресс: 12 нажатий подряд + показ посреди анимации ухода | ✅ карточка стабильна, повторный показ корректен |
| Память idle | 49 MB private / 128 MB WS |
| CPU в покое | 0.000 за 10 с |
| Publish | ✅ `dist\VolumeFlyout.exe`, single-file + R2R, ~30 MB, версия 0.3.0 |

Что чинилось по ходу:
- `Window.Opacity < 1` делает окно layered и ломает DWM-backdrop — в акриловом режиме prewarm без opacity.
- Акриловое окно нельзя фейдить — анимация in/out двигает само окно покадрово (`CompositionTarget.Rendering`).
- Вычисляемое свойство `IsAcrylic` попадало в JSON — `[JsonIgnore]`.

