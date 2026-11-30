# Win11 Volume & Media Flyout

A lightweight custom volume overlay for Windows — a small card that glides down from the top of the screen when you press the volume keys, with a media block (track, artwork, transport) powered by Windows SMTC. It lives in the system tray and never steals focus from your game or app.

![Volume Flyout](docs/screenshot.png)

## Features

- **Featherweight** — ~35–45 MB RAM, 0% CPU while idle. No polling loop: the card is shown on demand and the app sleeps between events.
- **Zero focus theft** — the overlay is a non-activating tool window (`WS_EX_NOACTIVATE` + `MA_NOACTIVATE` + `SWP_NOACTIVATE`). Your keyboard stays exactly where it was.
- **Smooth animations** — slides in from the top, flies back up on dismiss (real DWM-driven window motion in acrylic mode), stays open while your cursor hovers over it, auto-hides after ~2.5 s.
- **Media integration via Windows SMTC** — album art (including YouTube previews in the browser), title, artist, progress bar with click-to-seek, prev / play-pause / next. Works with Spotify, browsers, Windows Media Player, Yandex Music and any SMTC-aware app. Paused sessions are shown too.
- **System volume done right** — WASAPI per-app-aware master volume, mute, live slider, re-attaches automatically when you switch audio devices.
- **Tray app with autostart** — right-click menu for appearance, settings and launch-at-login (HKCU Run key, no admin required).
- **Two looks** — dense dark card, or real Windows 11 acrylic (DWM system backdrop with live blur) with automatic fallback on older builds. Switches live, no restart.
- **Optional native OSD suppression** — a low-level keyboard hook can swallow the stock Windows volume overlay so only this card is shown. Media keys still pass through when no media session is active.
- **Sleep-resilient** — re-connects audio, SMTC and the tray icon after resume or an `explorer.exe` restart.

## Requirements

- Windows 10 19041+ / Windows 11 (acrylic mode needs Windows 11 22H2+; everything degrades gracefully below that)
- Nothing else — the release `.exe` is **self-contained**, no runtime or SDK installation required

## Quick start

**Option A — download:** grab `VolumeFlyout.exe` from [Releases](../../releases/latest) (~160 MB, self-contained single file), run it. Done — the icon appears in the tray.

**Option B — build from source:**

```powershell
dotnet build -c Release
dotnet run --project src/VolumeFlyout -c Release
```

Publish a single-file build:

```powershell
dotnet publish src/VolumeFlyout -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Using it

1. Press **volume up / down / mute** keys — the card glides in at the top center of the screen.
2. Drag anywhere on the slider track to set volume; click the speaker to mute.
3. With music or a video playing, the media block appears below: artwork, title, artist, transport buttons and a seekable progress bar.
4. Hover the card to keep it open; it auto-dismisses ~2.5 s after your cursor leaves.
5. Right-click the tray icon: **Show**, **Appearance** (dense card / acrylic), **Hide native indicator**, **Autostart**, **Exit**.

Settings persist in `%LocalAppData%\VolumeFlyout\settings.json`. Diagnostic log: `%LocalAppData%\VolumeFlyout\app.log`.

## Tech stack

C# · .NET 10 · WPF · [NAudio](https://github.com/naudio/NAudio) (WASAPI master volume) · Windows SMTC (WinRT / System.Media.TransportControls) · DWM APIs (acrylic backdrop, rounded corners) · low-level keyboard hook

## Notes & known limits

- The release build is self-contained (single ~160 MB exe, zero dependencies). To build a smaller framework-dependent version (~30 MB, needs [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)), use `--self-contained false`.
- UI text (tray menu, tooltips) is currently Russian only.
- Between login and app start (first second) the native OSD may flash once if you hit volume immediately — unavoidable for any autostarted overlay.
- While native OSD suppression is on, volume keys work only while the app is running; if you exit it, Windows keys fall back to stock behavior instantly.

## License

[MIT](LICENSE)

<details>
<summary>Русская версия (кратко)</summary>

Лёгкий кастомный оверлей громкости для Windows 11: тёмная карточка сверху по центру экрана, управление системной громкостью и медиа (SMTC: обложки, таймлайн, транспорт), без перехвата фокуса. Живёт в трее, умеет автозапуск.

- **Память/CPU:** ~35–45 МБ ОЗУ, 0% CPU в простое.
- **Анимации:** плавный выезд сверху, уход вверх, удержание при наведении, автоскрытие через ~2.5 с.
- **Медиа:** обложки (включая превью YouTube), название, артист, прогресс с seek, prev/play/next; пауза тоже показывается.
- **Оформление:** плотная карточка или настоящий акрил DWM (Win11 22H2+), переключение живьём, фолбэк на старых системах.
- **Скрытие штатного OSD:** опционально, через низкоуровневый хук клавиатуры; медиа-клавиши без сессии пропускаются.
- **Надёжность:** восстановление после рестарта explorer и выхода из сна, переподключение аудио-устройства.

Запуск: скачать `VolumeFlyout.exe` из Releases (self-contained, ничего ставить не нужно) или `dotnet build -c Release` / `dotnet run --project src/VolumeFlyout -c Release`.

Настройки: `%LocalAppData%\VolumeFlyout\settings.json`, лог: `%LocalAppData%\VolumeFlyout\app.log`.

</details>
