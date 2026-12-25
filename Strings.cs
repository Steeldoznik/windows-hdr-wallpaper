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

    public static string BrightnessMenu => IsRu ? "Яркость HDR" : "HDR Brightness";
    public static string BrightnessLabel => IsRu ? "Яркость / Exposure" : "Brightness / Exposure";
    public static string ResetBrightness => IsRu ? "Сбросить (100%)" : "Reset (100%)";

    public static string MonitorMenu => IsRu ? "Монитор" : "Monitor";
    public static string AllHdrMonitors => IsRu ? "Все HDR-мониторы (--all-hdr)" : "All HDR monitors (--all-hdr)";
    public static string GammaMenu => IsRu ? "Компенсация гаммы (Gloam / MHC2)" : "Gamma compensation (Gloam / MHC2)";
    public static string GammaOff => IsRu ? "Выкл (Windows Default)" : "Off (Windows Default)";
    public static string Gamma22 => IsRu ? "Компенсация Gamma 2.2 (для Gloam Gamma 2.2)" : "Gamma 2.2 compensation (for Gloam Gamma 2.2)";
    public static string Gamma24 => IsRu ? "Компенсация Gamma 2.4 (для Gloam Gamma 2.4)" : "Gamma 2.4 compensation (for Gloam Gamma 2.4)";
    public static string LanguageMenu => IsRu ? "Язык" : "Language";
    public static string LanguageAuto => IsRu ? "Авто (язык Windows)" : "Auto (Windows language)";
    public static string SyncBackdrop => IsRu ? "Фон панели задач (Mica / Acrylic)" : "Sync taskbar blur (Mica / Acrylic)";
    public static string Reattach => IsRu ? "Перепривязать обои" : "Reattach wallpaper";
    public static string Autostart => IsRu ? "Автозагрузка с Windows" : "Start with Windows";
    public static string OpenLog => IsRu ? "Открыть лог" : "Open log";
    public static string Exit => IsRu ? "Выход" : "Exit";
    public static string NitsUnit => IsRu ? "нит" : "nits";

    public static string DialogTitle => IsRu ? "Выберите HDR-обои" : "Select an HDR wallpaper";
    public static string FolderDialogTitle => IsRu ? "Выберите папку с HDR-обоями для слайд-шоу" : "Select folder with HDR wallpapers for slideshow";
    public static string NoImagesInFolder => IsRu ? "В выбранной папке не найдено поддерживаемых изображений." : "No supported image files found in the selected folder.";
    public static string DialogFilter => IsRu
        ? "HDR-изображения (*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.jpg;*.jpeg;*.tif;*.tiff)|*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.jpg;*.jpeg;*.tif;*.tiff|Все файлы (*.*)|*.*"
        : "HDR Images (*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.jpg;*.jpeg;*.tif;*.tiff)|*.jxr;*.wdp;*.hdp;*.png;*.avif;*.heic;*.heif;*.hif;*.jxl;*.hdr;*.jpg;*.jpeg;*.tif;*.tiff|All Files (*.*)|*.*";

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
