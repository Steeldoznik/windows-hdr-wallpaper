using System.Globalization;

namespace HdrJxrWallpaper;

internal static class Strings
{
    public static string CurrentOverride { get; set; } = "Auto";

    public static bool IsRu => CurrentOverride.ToLowerInvariant() switch
    {
        "ru" => true,
        "en" => false,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", System.StringComparison.OrdinalIgnoreCase)
    };

    public static string StatusInit => IsRu ? "HDR: инициализация..." : "HDR: initializing...";
    public static string NoFileSelected => IsRu ? "файл не выбран" : "no image selected";
    public static string WaitingHdrMonitor => IsRu ? "ожидание HDR-монитора" : "waiting for HDR monitor";
    public static string WorkerWError => IsRu ? "ошибка WorkerW" : "WorkerW error";
    public static string NoActiveScreens => IsRu ? "нет активных экранов" : "no active displays";

    public static string ChooseFile => IsRu ? "Выбрать HDR-файл..." : "Select HDR image...";
    public static string ChooseFolder => IsRu ? "Выбрать папку (слайд-шоу)..." : "Select folder (slideshow)...";
    public static string SlideshowMenu => IsRu ? "Слайд-шоу" : "Slideshow";
    public static string NextWallpaper => IsRu ? "Следующие обои" : "Next wallpaper";
    public static string SlideshowOff => IsRu ? "Выкл (одно фото)" : "Off (single image)";
    public static string Every5Min => IsRu ? "Каждые 5 мин" : "Every 5 min";
    public static string Every15Min => IsRu ? "Каждые 15 мин" : "Every 15 min";
    public static string Every30Min => IsRu ? "Каждые 30 мин" : "Every 30 min";
    public static string Every60Min => IsRu ? "Каждый час" : "Every 1 hour";
    public static string Shuffle => IsRu ? "Перемешивать" : "Shuffle";
    public static string PauseInFullscreen => IsRu ? "Пауза в полноэкранных играх" : "Pause during fullscreen games";

    public static string BrightnessMenu => IsRu ? "Яркость и OLED-защита" : "Brightness && OLED Care";
    public static string BrightnessLabel => IsRu ? "Яркость / Exposure" : "Brightness / Exposure";
    public static string ResetBrightness => IsRu ? "Сбросить яркость (100%)" : "Reset brightness (100%)";
    public static string PeakCapHeader => IsRu ? "Лимит пиков (HDR roll-off):" : "Peak Nits Cap (HDR roll-off):";
    public static string PeakCapOff => IsRu ? "Без ограничений (нативный HDR)" : "Unlimited (native HDR)";
    public static string OledBlackout => IsRu ? "Черный экран (Blackout)" : "Pure Black (Blackout)";
    public static string OledPixelShift => IsRu ? "OLED Pixel Shift (сдвиг ±6 px / 5 мин)" : "OLED Pixel Shift (±6 px / 5 min)";
    public static string IdleBlackoutMenu => IsRu ? "Blackout по бездействию (OLED)" : "Idle Blackout (OLED Screensaver)";
    public static string IdleBlackoutHeader => IsRu ? "Авто-Blackout (OLED):" : "Idle Blackout (OLED):";
    public static string IdleBlackoutOff => IsRu ? "Выкл" : "Off";
    public static string IdleBlackoutShort(int m) => m <= 0 ? (IsRu ? "Выкл" : "Off") : (IsRu ? $"{m}м" : $"{m}m");
    public static string IdleBlackoutMinutes(int m) => IsRu ? $"Через {m} мин" : $"After {m} min";
    public static string BlackoutSyncBackdrop => IsRu ? "Черный фон панели задач при Blackout" : "Black taskbar backdrop during Blackout";
    public static string BlackoutModeHeader => IsRu ? "Режим Blackout:" : "Blackout scope:";
    public static string BlackoutModeFullScreen => IsRu ? "Весь экран (поверх окон и панели)" : "Full screen (covers windows && taskbar)";
    public static string BlackoutModeWallpaper => IsRu ? "Только обои (окна остаются видны)" : "Wallpaper only (keep windows visible)";
    public static string IdleBlackoutTag => IsRu ? "Авто-Blackout" : "Idle Blackout";
    public static string NightModeMenu => IsRu ? "Ночной режим..." : "Night Mode...";
    public static string NightModeTitle => IsRu ? "Ночной режим" : "Night Mode";
    public static string NightModeEnable => IsRu ? "Включить автоматический ночной режим" : "Enable automatic Night Mode";
    public static string NightModeBySchedule => IsRu ? "По расписанию (фиксированные часы)" : "Fixed schedule (hours)";
    public static string NightModeBySolar => IsRu ? "По закату и рассвету (координаты, оффлайн)" : "Sunrise / Sunset (coordinates, offline)";
    public static string CityPresetLabel => IsRu ? "Город:" : "City:";
    public static string ChooseCityPlaceholder => IsRu ? "Выбрать город..." : "Select city...";
    public static string AutoTimezoneButton => IsRu ? "По часовому поясу" : "By timezone";
    public static string PreviewNightButton => IsRu ? "Предпросмотр ночи" : "Preview Night";
    public static string StopPreviewNightButton => IsRu ? "Остановить просмотр" : "Stop Preview";
    public static string NightStartLabel => IsRu ? "Начало:" : "Start:";
    public static string NightEndLabel => IsRu ? "Конец:" : "End:";
    public static string LatitudeLabel => IsRu ? "Широта:" : "Lat:";
    public static string LongitudeLabel => IsRu ? "Долгота:" : "Lon:";
    public static string SolarTodayPrefix => IsRu ? "Сегодня" : "Today";
    public static string SunriseWord => IsRu ? "рассвет" : "Sunrise";
    public static string SunsetWord => IsRu ? "закат" : "Sunset";
    public static string SolarPolarDay => IsRu ? "Полярный день (ночь не наступает)" : "Polar day (no sunset today)";
    public static string SolarPolarNight => IsRu ? "Полярная ночь (постоянный ночной режим)" : "Polar night (night mode all day)";
    public static string SolarTimezoneWarning(double tzOffsetHours)
    {
        string tz = tzOffsetHours >= 0
            ? $"UTC+{tzOffsetHours.ToString("0.#", CultureInfo.InvariantCulture)}"
            : $"UTC{tzOffsetHours.ToString("0.#", CultureInfo.InvariantCulture)}";
        return IsRu
            ? $"Внимание: долгота не совпадает с часовым поясом ({tz})"
            : $"Warning: longitude differs from local timezone ({tz})";
    }
    public static string InvalidCoordsHint => IsRu ? "Введите широту (-90..90) и долготу (-180..180)" : "Enter latitude (-90..90) and longitude (-180..180)";
    public static string InvalidTimeFormat => IsRu ? "Укажите время в формате ЧЧ:ММ (например, 22:00)." : "Please enter time as HH:MM (e.g. 22:00).";
    public static string NightTransitionLabel => IsRu ? "Плавный переход:" : "Smooth transition:";
    public static string NightExposureLabel => IsRu ? "Ночная яркость:" : "Night brightness:";
    public static string NightPeakCapLabel => IsRu ? "Ночной лимит пиков:" : "Night Peak Nits Cap:";
    public static string NightPeakKeepDay => IsRu ? "Как днем" : "Keep daytime cap";
    public static string ApplyButton => IsRu ? "Применить" : "Apply";
    public static string CancelButton => IsRu ? "Отмена" : "Cancel";
    public static string NightTag => IsRu ? "ночь" : "night";
    public static string BlackoutTag => IsRu ? "Черный экран" : "Blackout";
    public static string GlobalHotkeys => IsRu ? "Горячие клавиши (Ctrl+Shift+Alt+B черный / N далее)" : "Global hotkeys (Ctrl+Shift+Alt+B blackout / N next)";
    public static string HotkeyRegisterFailed(string keys) => IsRu
        ? $"Не удалось зарегистрировать горячую клавишу ({keys}) - возможно, она занята другим приложением."
        : $"Could not register global hotkey ({keys}) - it may already be in use by another app.";
    public static string DropHintShort => IsRu ? "Перетащите HDR-файл на карточку монитора" : "Drop an HDR file onto any monitor card";
    public static string CheckUpdates => IsRu ? "Проверить обновления..." : "Check for updates...";
    public static string CopyDiagnostics => IsRu ? "Копировать диагностику (для баг-репорта)" : "Copy diagnostics (for bug reports)";
    public static string DiagnosticsCopied => IsRu
        ? "Диагностика скопирована в буфер обмена (пути к файлам и имя пользователя замаскированы)."
        : "Diagnostics copied to clipboard (file paths and username sanitized).";
    public static string UpdateUpToDate(string ver) => IsRu
        ? $"У вас установлена последняя версия ({ver})."
        : $"You are running the latest version ({ver}).";
    public static string UpdateAvailable(string latest, string current) => IsRu
        ? $"Доступна новая версия {latest} (установлена {current}).\n\nОткрыть страницу загрузки на GitHub?"
        : $"A new version {latest} is available (current: {current}).\n\nOpen the GitHub Releases page?";
    public static string UpdateCheckFailed(string err) => IsRu
        ? $"Не удалось проверить обновления:\n{err}"
        : $"Could not check for updates:\n{err}";

    public static string ScaleModeMenu => IsRu ? "Масштабирование" : "Scale mode";
    public static string ScaleFill => IsRu ? "Заполнение (Fill / кроп)" : "Fill (center crop)";
    public static string ScaleFit => IsRu ? "Вписать целиком (Fit / черные поля)" : "Fit (letterbox, pure black)";
    public static string ScaleStretch => IsRu ? "Растянуть (Stretch)" : "Stretch";

    public static string MonitorMenu => IsRu ? "Мониторы" : "Monitors";
    public static string ManageMonitors => IsRu ? "Настроить обои по мониторам..." : "Configure per-monitor wallpapers...";
    public static string IdentifyMonitors => IsRu ? "Определить мониторы (1 / 2)" : "Identify monitors (1 / 2)";
    public static string IdentifyShort => IsRu ? "Определить (1 / 2)" : "Identify (1 / 2)";
    public static string HdrTestMenu => IsRu ? "Проверить HDR-сигнал (10-bit тест)" : "Test HDR signal (10-bit pattern)";
    public static string HdrTestButton => IsRu ? "HDR-тест (10-bit)" : "HDR Test (10-bit)";
    public static string HdrTestActiveButton => IsRu ? "Выкл. HDR-тест" : "Stop HDR Test";
    public static string HdrTestTag => IsRu ? "10-bit HDR тест" : "10-bit HDR test";
    public static string AllHdrMonitors => IsRu ? "Все HDR-мониторы" : "All HDR monitors";
    public static string MonitorsWindowTitle => IsRu ? "Настройка мониторов" : "Per-Monitor HDR Setup";
    public static string MonitorPickShort => IsRu ? "Выбрать..." : "Choose...";
    public static string MonitorResetShort => IsRu ? "Сбросить" : "Reset";
    public static string MonitorUsingWindowsWallpaper => IsRu ? "Обычные обои Windows (выкл)" : "System Windows wallpaper (off)";
    public static string GlobalWallpaperPrefix => IsRu ? "Общие" : "Global";
    public static string GlobalShort => IsRu ? "Общие" : "Global";
    public static string CustomShort => IsRu ? "Свои" : "Custom";
    public static string UnlimitedShort => IsRu ? "Без огр." : "Unlimited";
    public static string GammaOffShort => IsRu ? "Выкл" : "Off";
    public static string ScaleShort => IsRu ? "Масштаб" : "Scale";
    public static string ExposureShort => IsRu ? "Яркость" : "Brightness";
    public static string PeakCapShort => IsRu ? "Пик" : "Peak Cap";
    public static string CustomWallpaperTag => IsRu ? "свои" : "custom";
    public static string GammaMenu => IsRu ? "Компенсация гаммы (Gloam / MHC2)" : "Gamma compensation (Gloam / MHC2)";
    public static string GammaHeader => IsRu ? "Компенсация гаммы (Gloam / MHC2):" : "Gamma compensation (Gloam / MHC2):";
    public static string GammaOff => IsRu ? "Выкл (Windows Default)" : "Off (Windows Default)";
    public static string Gamma22 => IsRu ? "Компенсация Gamma 2.2 (для Gloam Gamma 2.2)" : "Gamma 2.2 compensation (for Gloam Gamma 2.2)";
    public static string Gamma24 => IsRu ? "Компенсация Gamma 2.4 (для Gloam Gamma 2.4)" : "Gamma 2.4 compensation (for Gloam Gamma 2.4)";
    public static string LanguageMenu => IsRu ? "Язык" : "Language";
    public static string LanguageHeader => IsRu ? "Язык интерфейса:" : "Interface language:";
    public static string SettingsMenu => IsRu ? "Настройки" : "Settings";
    public static string DiagnosticsMenu => IsRu ? "Диагностика и обновления" : "Diagnostics && Updates";
    public static string LanguageAuto => IsRu ? "Авто (язык Windows)" : "Auto (Windows language)";
    public static string SyncBackdrop => IsRu ? "Фон панели задач (Mica / Acrylic)" : "Sync taskbar blur (Mica / Acrylic)";
    public static string RestoreOnExit => IsRu ? "Восстанавливать обои Windows при выходе" : "Restore Windows wallpaper on exit";
    public static string ExplorerContextMenu => IsRu ? "Меню Проводника (Установить как HDR-обои)" : "Explorer menu (Set as HDR Wallpaper)";
    public static string ExplorerVerbLabel => IsRu ? "Установить как HDR-обои" : "Set as HDR Wallpaper";
    public static string Reattach => IsRu ? "Перепривязать обои" : "Reattach wallpaper";
    public static string Autostart => IsRu ? "Автозагрузка с Windows" : "Start with Windows";
    public static string OpenLog => IsRu ? "Открыть лог" : "Open log";
    public static string Exit => IsRu ? "Выход" : "Exit";
    public static string NitsUnit => IsRu ? "нит" : "nits";

    public static string DialogTitle => IsRu ? "Выберите HDR-обои" : "Select an HDR wallpaper";
    public static string FolderDialogTitle => IsRu ? "Выберите папку с HDR-обоями для слайд-шоу" : "Select folder with HDR wallpapers for slideshow";
    public static string NoImagesInFolder => IsRu ? "В выбранной папке не найдено поддерживаемых изображений." : "No supported image files found in the selected folder.";
    public static string DialogFilter => IsRu
        ? "HDR-изображения (*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.exr;*.jpg;*.jpeg;*.webp;*.tif;*.tiff)|*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.exr;*.jpg;*.jpeg;*.webp;*.tif;*.tiff|Все файлы (*.*)|*.*"
        : "HDR Images (*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.exr;*.jpg;*.jpeg;*.webp;*.tif;*.tiff)|*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.exr;*.jpg;*.jpeg;*.webp;*.tif;*.tiff|All Files (*.*)|*.*";

    public static string LoadErrorPrefix => IsRu ? "Не удалось загрузить файл:" : "Failed to load image:";
    public static string FirstRunBalloon => IsRu
        ? "Иконка HDR находится в трее (ПКМ для выбора файла, монитора, яркости и компенсации Gloam)."
        : "HDR icon is in the system tray (right-click to pick an image, monitor, brightness, or Gloam compensation).";

    public static string MissingCodecHint(string ext) => ext switch
    {
        ".avif" => IsRu
            ? "Установите бесплатное расширение 'AV1 Video Extension' из Microsoft Store."
            : "Install the free 'AV1 Video Extension' from Microsoft Store.",
        ".heic" or ".heif" or ".hif" => IsRu
            ? "Установите 'HEIF Image Extensions' из Microsoft Store."
            : "Install 'HEIF Image Extensions' from Microsoft Store.",
        ".jxl" => IsRu
            ? "Требуется системный декодер JPEG XL (Windows 11)."
            : "Requires the system JPEG XL decoder (Windows 11).",
        _ => IsRu ? "Кодек WIC для этого формата не найден." : "No WIC codec found for this format."
    };

    public static string MissingCodecMessage(string ext) => IsRu
        ? $"Не найден кодек для {ext}. {MissingCodecHint(ext)}"
        : $"Codec not found for {ext}. {MissingCodecHint(ext)}";
}
