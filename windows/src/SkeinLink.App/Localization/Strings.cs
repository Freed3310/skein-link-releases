using SkeinLink.Transports;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Control;
using SkeinLink.Platform.Windows.Network;
using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;

namespace SkeinLink.App.Localization;

public sealed class Strings
{
    public AppLanguage Language { get; }
    public Strings(AppLanguage language) => Language = language;
    private string Pick(string en, string ru) => Language == AppLanguage.Ru ? ru : en;

    public string NavHome => Pick("Home", "Главная");
    public string NavClipboard => Pick("Clipboard", "Буфер");
    public string NavFiles => Pick("Files", "Файлы");
    public string NavPhotos => Pick("Photos", "Фото");
    public string NavMore => Pick("More", "Ещё");
    public string Settings => Pick("Settings", "Настройки");
    public string AllSettings => Pick("All settings", "Все настройки");
    public string SearchSettings => Pick("Find settings", "Найти настройки");
    public string SettingsSubtitle => Pick("Everything that helps connect your devices.", "Всё, что помогает связать устройства.");
    public string TrayStatus(bool paired, bool connected, string device) =>
        !paired ? Pick("No device linked", "Устройство не привязано") :
        connected ? Pick($"Synchronized with {device}", $"Синхронизация с {device}") :
        Pick($"No connection to {device}", $"Нет связи с {device}");
    public string TrayClipboard(bool enabled) => SyncClipboardToggleTitle + (enabled ? Pick(": On", ": вкл.") : Pick(": Off", ": выкл."));
    public string RefreshQr => Pick("Refresh QR code", "Обновить QR-код");
    public string ClockWarning => Pick("Check the date and time on your PC. If the clock is behind, sync it and refresh the code.",
        "Проверьте дату и время на компьютере. Если часы отстают, синхронизируйте их и обновите код.");
    public string ClockSettings => Pick("Date and time settings", "Настройки даты и времени");
    public string TrayExit => Pick("Exit", "Выйти");

    public string MicTitle => Pick("Android microphone", "Микрофон Android");
    public string MicHelp(MicStatus status, bool lan) => status.State switch
    {
        MicState.Waiting => Pick("Connecting…", "Подключение…"),
        MicState.Streaming => Pick("On · Click to turn off", "Включён · Нажмите, чтобы выключить"),
        _ when !lan => Pick("Connect Android over Wi-Fi", "Подключите Android по Wi-Fi"),
        MicState.CableUnavailable => Pick("Install VB-CABLE in Skein Link setup and enable CABLE Input and Output in Windows", "Установите VB-CABLE через установщик Skein Link. Включите CABLE Input и CABLE Output в настройках звука Windows"),
        MicState.Permission => Pick("Click to open permissions on Android", "Нажмите, чтобы открыть разрешения на Android"),
        MicState.Background => Pick("Open Skein Link on Android", "Откройте Skein Link на Android"),
        MicState.InvalidFormat or MicState.Failed or MicState.TimedOut =>
            Pick("Could not connect · Try again", "Не удалось подключиться · Повторите попытку"),
        _ => Pick("Use Android as your PC microphone", "Используйте Android как микрофон для PC")
    };

    public string PairingTitle => Pick("Pair a new device", "Новое устройство");
    public string PairingSubtitle => Pick("Open Skein Link on your Android and scan this code", "Откройте Skein Link на Android и отсканируйте этот код");
    public string SasTitle => "Android";
    public string SasSubtitle => Pick("Compare this code with the one shown on your Android", "Сравните этот код с кодом на Android");
    public string SasMatch => Pick("Codes match", "Коды совпадают");
    public string SasMismatch => Pick("Doesn't match", "Не совпадают");
    public string AwaitingTitle => Pick("Waiting for activation", "Ожидание активации");
    public string AwaitingSubtitle => Pick("Finish pairing in Skein Link on Android.", "Завершите сопряжение в Skein Link на Android.");
    public string CancelPairing => Pick("Cancel Pairing", "Отменить сопряжение");
    public string Cancel => Pick("Cancel", "Отмена");
    public string SuccessTitle => Pick("Connected to Android", "Подключено к Android");
    public string SuccessSubtitle => Pick("Clipboard sync and notifications are ready to use", "Буфер обмена и уведомления готовы к работе");
    public string Done => Pick("Done", "Готово");
    public string StartingServer => Pick("Starting…", "Запуск…");
    public string ServerErrorTitle => Pick("Could not start server", "Не удалось запустить сервер");

    public string ConnectedViaLan => Pick("Connected · LAN", "Подключено · LAN");
    public string ConnectedWithChannel(string channel) => Pick($"Connected · {channel}", $"Подключено · {channel}");
    public string ConnectingStatus => Pick("Connecting…", "Подключение…");
    public string Disconnected => Pick("Not connected", "Не подключено");
    public string DisconnectedHint => Pick(
        "Open Skein Link on both devices. Connect them to the same Wi-Fi network, move them closer for Bluetooth, or connect them with a USB data cable.",
        "Откройте Skein Link на обоих устройствах. Подключите их к одной сети Wi-Fi, поднесите ближе для Bluetooth или соедините USB-кабелем с передачей данных.");
    public string WhyNoConnection => Pick("Why isn't there a connection?", "Почему нет соединения?");

    public string DevicesCaption => Pick("DEVICES", "УСТРОЙСТВА");
    public string PairedStatusConnected => Pick("Paired · Connected", "Сопряжено · Подключено");
    public string PairedStatusConnecting => Pick("Paired · Connecting", "Сопряжено · Подключение");
    public string PairedStatusDisconnected => Pick("Paired · Disconnected", "Сопряжено · Отключено");
    public string TransportPriorityCaption => Pick("TRANSPORT PRIORITY", "ПРИОРИТЕТ СОЕДИНЕНИЯ");
    public string TransportInternetTitle => "INTERNET";
    public string TransportInternetSubtitle => Pick(
        "Connect both devices to the same Wi-Fi network. If they use different networks, set up your own relay server.",
        "Подключите оба устройства к одной сети Wi-Fi. Для связи из разных сетей настройте свой сервер (relay).");
    public string TransportUsbTitle => Pick("USB cable", "USB-кабель");
    public string UsbConnected => Pick("Connected over the cable", "Подключено по кабелю");
    public string MoveUp => Pick("Move up", "Переместить выше");
    public string MoveDown => Pick("Move down", "Переместить ниже");
    public string UsbDriverHint => Pick(
        "Check the WinUSB driver for Android Accessory or install Android SDK Platform-Tools and authorize USB debugging on this PC.",
        "Проверьте драйвер WinUSB для Android Accessory или установите Android SDK Platform-Tools и разрешите отладку по USB для этого ПК.");
    public string TransportUsbSubtitle => Pick(
        "Connect Android to your PC with a cable. You can send files and share your screen without Wi-Fi.",
        "Подключите Android к ПК кабелем. Можно передавать файлы и показывать экран без Wi-Fi.");
    public string TransportBleTitle => "Bluetooth";
    public string TransportBleSubtitle => Pick(
        "Shares only text and notifications when your devices are nearby.",
        "Передаёт только текст и уведомления, когда устройства рядом.");
    public string TransportPriorityHint => Pick(
        "Drag the rows to change the order. The app tries the first connection it can use.",
        "Перетащите строки, чтобы изменить порядок. Приложение попробует первый доступный вариант.");
    public string CloudFallbackTitle => Pick(
        "Sync over mobile internet when no shared Wi-Fi is available",
        "При отсутствии общего Wi-Fi синхронизироваться через мобильный интернет");
    public string CloudFallbackSubtitle => Pick(
        "Your carrier may charge extra for mobile data.",
        "Оператор может взимать дополнительную плату за мобильный интернет.");
    public string OwnRelayTitle => Pick("Own relay", "Свой relay");
    public string OwnRelaySubtitle => Pick(
        "The address syncs with the paired device. Leave blank to turn off the relay.",
        "Адрес синхронизируется с сопряжённым устройством. Чтобы отключить relay, оставьте поле пустым.");
    // Пример адреса для поля ввода.
    public string OwnRelayPlaceholder => "relay.example.com:58000";
    public string SaveButton => Pick("Save", "Сохранить");
    public string CheckButton => Pick("Check", "Проверить");
    public string CheckingButton => Pick("Checking…", "Проверяем…");
    public string RelayInvalidAddress => Pick(
        "Enter a hostname or IPv4 address, with an optional port.",
        "Введите имя хоста или IPv4-адрес. Порт можно указать после двоеточия.");
    public string RelayReachable => Pick("Relay is reachable", "Relay доступен");
    public string RelayUnreachable => Pick(
        "Could not reach relay. Check the address, port and TLS certificate.",
        "Не удалось подключиться. Проверьте адрес, порт и TLS-сертификат.");
    // Инструкция открывается на языке приложения.
    public string RelaySetupGuideLink => Pick("How to set up a relay server", "Как настроить relay на сервере");
    public string RelayGuideUrl => Language == AppLanguage.Ru
        ? "https://github.com/Freed3310/skein-link-releases#relay-setup-ru"
        : "https://github.com/Freed3310/skein-link-releases#relay-setup-en";
    public string ActiveChannelFormat(string channel) => Pick($"Active channel: {channel}", $"Активный канал: {channel}");
    public string ChannelSupportsFilesHint => Pick(
        "Pairing is saved. This channel supports files, PDF and screen streaming.",
        "Сопряжение сохранено. Этот канал поддерживает файлы, PDF и зеркало экрана.");
    public string ChannelBleOnlyHint => Pick(
        "Pairing is saved. This channel supports text and notifications; files and screens require a data channel.",
        "Сопряжение сохранено. Этот канал поддерживает текст и уведомления; для файлов и экрана нужен канал данных.");
    public string BulkTransportRequiredTitle => Pick("INTERNET or USB required", "Нужен INTERNET или USB");
    public string BulkTransportRequiredBleBody => Pick(
        "You're connected over Bluetooth right now. Connect over Wi-Fi, relay or USB cable to transfer files and browse photos.",
        "Сейчас связь идёт по Bluetooth. Подключитесь по Wi-Fi, через relay или по USB-кабелю для передачи файлов и фото.");
    public string RelayDisabledHintTitle => Pick("Internet relay is disabled", "Интернет-relay выключен");
    public string RelayDisabledHintBody => Pick(
        "Enable mobile internet sync in connection settings to connect across different networks.",
        "Включите синхронизацию через мобильный интернет в настройках подключения, чтобы работать из разных сетей.");
    public string BluetoothOffHintTitle => Pick("Bluetooth is turned off", "Bluetooth выключен");
    public string BluetoothOffHintBody => Pick(
        "Turn Bluetooth on on both devices and bring Android closer to the PC.",
        "Включите Bluetooth на обоих устройствах и поднесите Android ближе к ПК.");
    public string BluetoothUnavailableHintTitle => Pick("Bluetooth is unavailable", "Bluetooth недоступен");
    public string BluetoothUnavailableHintBody => Pick(
        "Wait for Bluetooth to become available, or use a direct network connection or USB cable.",
        "Дождитесь доступности Bluetooth либо используйте прямое соединение по сети или USB-кабель.");
    public string SendFileTitle => Pick("Send file", "Отправить файл");
    public string SendFileDetail => Pick("From PC to Android", "С ПК на Android");
    public string ScanTitle => Pick("Scan", "Сканировать");
    public string ScanDetail => Pick("Document to PDF on PC", "Документ в PDF на ПК");
    public string ToolsTitle => Pick("Tools", "Инструменты");
    public string AlwaysAtHand => Pick("Always at hand", "Всегда под рукой");
    public string FocusSheetTitle => Pick("Time to focus", "Время для фокуса");
    public string HistoryCount(int count) => Pick($"Entries: {count}", $"Записей: {count}");
    public string FocusTitle => Pick("Focus", "Фокус");
    public string FocusClickToOff => Pick("Click to turn off", "Нажмите, чтобы выключить");
    public string FocusDescription => Pick(
        "Pause showing notifications, codes and clipboard sync. File transfers will continue.",
        "Приостановить уведомления, коды и обмен буфером. Передача файлов продолжит работать.");
    public string FocusUntilOff => Pick("Until turned off", "До ручного выключения");
    public string FocusWithoutTimer => Pick("Without a timer", "Без таймера");
    public string FocusAfterHint => Pick(
        "After Focus we will restore your previous settings. Nothing needs to change on your Android.",
        "После выключения Фокуса восстановятся прежние настройки. На Android ничего менять не нужно.");
    public string FocusTurnOn => Pick("Turn Focus on", "Включить Фокус");
    public string FocusTurnOff => Pick("Turn Focus off", "Выключить Фокус");
    public string FocusChangeDuration => Pick("Change duration", "Изменить длительность");
    public string FocusMinutes(int m) => Pick($"{m} min", $"{m} мин");
    public string FocusPausedSyncSummary => Pick("Clipboard and notifications paused by Focus", "Буфер и уведомления на паузе");
    public string AllTools => Pick("All tools", "Все инструменты");
    public string SyncTitle => Pick("Synchronization", "Синхронизация");
    public string SyncDetailOffline => Pick("Resumes when connected", "Возобновится при подключении");
    public string SyncDetailOnline => Pick("Clipboard and notifications", "Буфер и уведомления");
    public string SyncDetailOff => Pick("Everything is off", "Всё выключено");
    public string SyncCountEnabled(int count) => Pick($"{count} of 3 enabled", $"Включено: {count} из 3");
    public string SyncPanelSubtitle => Pick("Choose what to share between your Android and PC.", "Выберите, что передавать между Android и ПК.");
    public string SyncSettingsSubtitle => Pick("What this PC shares with Android", "Что этот ПК делит с Android");
    public string SyncClipboardLabel => Pick("Clipboard exchange", "Буфер обмена");
    public string SyncClipboardDetail => Pick("Text and photos between devices", "Текст и фото между устройствами");
    public string SyncClipboardToggleTitle => Pick("Clipboard sync", "Синхронизация буфера");
    public string SyncOtpLabel => Pick("Automatically copy codes", "Автоматически копировать коды");
    public string SyncOtpDetail => Pick("Codes go only to your paired PC. Occasionally, other text may be mistaken for a code.", "Коды передаются только на связанный ПК. Иногда за код может быть принят другой текст.");
    public string SyncNotificationsDetail => Pick("Show Android notifications on PC", "Показывать уведомления Android на ПК");
    public string AllSyncSettings => Pick("All synchronization settings", "Все настройки синхронизации");
    public string SectionClipboardUpper => Pick("CLIPBOARD", "БУФЕР ОБМЕНА");
    public string SectionHistoryLimitUpper => Pick("HISTORY SIZE", "РАЗМЕР ИСТОРИИ");
    public string ClearHistoryQuestion => Pick("Clear unpinned clipboard history?", "Очистить незакреплённые записи буфера?");
    public string ClearHistoryAction => Pick("Clear History", "Очистить историю");
    public string SettingsClipboardDetail => Pick("Clipboard and history", "Буфер и история");
    public string HistoryLimitLabel => Pick("Clipboard history limit", "Лимит истории буфера");
    public string ClearClipboardHistoryButton => Pick("Clear clipboard history…", "Очистить историю буфера…");

    public string SendLinkTitle => Pick("Send link", "Отправить ссылку");
    public string SendLinkDetail => Pick("Open a web page on Android", "Открыть страницу на Android");
    public string SendLinkDescription(string device) => Pick($"The page will open on {device}.", $"Страница откроется на {device}.");
    public string LinkFieldLabel => Pick("Link", "Ссылка");
    public string OpenOnAndroid => Pick("Open on Android", "Открыть на Android");
    public string LinkSentToast => Pick("Link sent to Android", "Ссылка отправлена на Android");

    public string ClipboardTitle => Pick("Clipboard", "Буфер обмена");
    public string ClipboardSubtitle => Pick("Text and photos from both devices. Pinned entries stay when clearing.", "Текст и фото с обоих устройств. Закреплённое остаётся при очистке.");
    public string ClipboardClear => Pick("Clear", "Очистить");
    public string ClipboardSearch => Pick("Search…", "Поиск...");
    public string ClipboardEmptyTitle => Pick("New entries will appear here", "Новые записи появятся здесь");
    public string ClipboardEmptyDetail => Pick("Pin important entries to keep them when clearing.", "Закрепляйте важные записи, чтобы они не удалялись при очистке.");
    public string ClipboardNoMatchesTitle => Pick("No matches", "Ничего не найдено");
    public string ClipboardNoMatchesDetail => Pick("Try a different search", "Попробуйте другой запрос");
    public string ClipboardPinned => Pick("Pinned", "Закреплённое");
    public string ClipboardRecent => Pick("Recent clipboard entries", "Недавнее");
    public string ClipboardHint => Pick("Click an entry to copy it again.", "Нажмите на запись, чтобы скопировать снова.");
    public string ClipboardCopiedToast => Pick("Entry copied", "Запись скопирована");
    public string ClipboardClearedKeptPinsToast => Pick("History cleared. Pinned entries kept.", "История очищена. Закреплённое осталось.");
    public string ClipboardImageLabel => Pick("Image", "Изображение");
    public string ClipboardRecently => Pick("Recently", "Недавно");
    public string ClipboardFromDevice(string device) => Pick($"from {device}", $"с {device}");
    public string ClipboardPin => Pick("Pin entry", "Закрепить");
    public string ClipboardUnpin => Pick("Unpin entry", "Открепить");
    public string ClipboardExpand => Pick("Show full text", "Показать полностью");
    public string MinimizeWindow => Pick("Minimize", "Свернуть");
    public string ClipboardCollapse => Pick("Collapse", "Свернуть");

    public string KindLabel(ClipboardContentKind kind) => kind switch
    {
        ClipboardContentKind.Image => Pick("Image", "Изображение"),
        ClipboardContentKind.Code => Pick("Code", "Код"),
        ClipboardContentKind.Link => Pick("Link", "Ссылка"),
        ClipboardContentKind.Email => "Email",
        ClipboardContentKind.VerificationCode => Pick("Verification code", "Код подтверждения"),
        _ => Pick("Text", "Текст")
    };

    public string RelativeTime(long timestampMs)
    {
        var elapsed = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
        if (elapsed.TotalSeconds < 60) return ClipboardRecently;
        if (elapsed.TotalMinutes < 60)
        {
            int m = Math.Max(1, (int)elapsed.TotalMinutes);
            return Pick($"{m}m ago", $"{m} мин. назад");
        }
        if (elapsed.TotalHours < 24)
        {
            int h = Math.Max(1, (int)elapsed.TotalHours);
            return Pick($"{h}h ago", $"{h} ч назад");
        }
        int d = Math.Max(1, (int)elapsed.TotalDays);
        return Pick($"{d}d ago", $"{d} д назад");
    }

    public string FilesTitle => Pick("Files", "Файлы");
    public string FilesSubtitle => Pick("Android files and transfer history", "Файлы Android и история передач");
    public string FilesEmpty => Pick("File transfer and Android browser arrive in Stage 2C.", "Передача файлов и проводник Android добавятся на Этапе 2C.");
    public string PhotosTitle => Pick("Photos", "Фото");
    public string PhotosEmpty => Pick("Gallery and auto-import into Pictures arrive in Stage 2C.", "Просмотр галереи и автоимпорт в «Изображения» добавятся на Этапе 2C.");
    public string MoreTitle => Pick("More", "Ещё");
    public string MoreSubtitle => Pick("Communication, settings and useful tools.", "Общение, настройки и полезные инструменты.");
    public string YourAndroid => Pick("Your Android", "Ваш Android");
    public string ToolsRowDetail => Pick("All Skein Link capabilities", "Все возможности Skein Link");
    public string ContactsTitle => Pick("Contacts", "Контакты");
    public string ContactsDetail => Pick("Android contacts", "Контакты Android");
    public string MessagesTitle => Pick("Messages", "Сообщения");
    public string MessagesDetail => Pick("Chat from PC", "Общение с PC");
    public string NotificationsTitle => Pick("Notifications", "Уведомления");
    public string NotificationsDetail => Pick("Notification settings", "Настройки уведомлений");
    public string SettingsRowDetail => Pick("Connection, sync and appearance", "Подключение, синхронизация и тема");

    public string SecConnection => Pick("Devices and connection", "Устройства и подключение");
    public string SecConnectionDetail => Pick("Pairing, transports and mobile internet", "Сопряжение, каналы связи, мобильный интернет");
    public string SecSync => Pick("Sync", "Синхронизация");
    public string SecSyncDetail => Pick("Clipboard, codes, notifications", "Буфер, коды, уведомления");
    public string SecNotifications => Pick("Notifications", "Уведомления");
    public string SecNotificationsDetail => Pick("Apps, sound, duplicates", "Приложения, звук, дубликаты");
    public string ExplorerTitle => Pick("Show phone in File Explorer", "Показывать телефон в Проводнике");
    public string ExplorerDetail => Pick("Copy and manage files and folders. Deleting here also deletes them from the phone.", "Копируйте файлы и папки. При удалении в Проводнике они удалятся и с телефона.");
    public string ExplorerSending => Pick("Sending files to the phone…", "Отправляем файлы на телефон…");
    public string ExplorerWriteError => Pick("Transfer not confirmed. Check the phone. Local copies are in %LOCALAPPDATA%\\SkeinLink\\Explorer.", "Запись не подтверждена. Проверьте телефон. Локальные копии в %LOCALAPPDATA%\\SkeinLink\\Explorer.");
    public string ExplorerOffline => Pick("Waiting for a local network or USB connection", "Ожидание подключения по локальной сети или USB");
    public string ExplorerError => Pick("Could not mount the phone. Check file access and try again.", "Не удалось подключить телефон. Проверьте доступ к файлам и повторите попытку.");
    public string MediaSkipped => Pick("Some photos or videos could not be imported. They won’t be downloaded again automatically.", "Часть фото или видео не удалось импортировать. Приложение не будет скачивать их повторно автоматически.");
    public string SecFiles => Pick("Files and media", "Файлы и медиа");
    public string SecFilesDetail => Pick("Folders, photos and video", "Папки, фото и видео");
    public string SecCalls => Pick("Calls", "Звонки");
    public string SecCallsDetail => Pick("Bluetooth audio, ringtone and call widget", "Звук по Bluetooth, рингтон и виджет");
    public string SecMirror => Pick("Screen Streaming", "Трансляция экрана");
    public string SecMirrorDetail => Pick("Screenshots and remote control", "Скриншоты и доступ к управлению");
    public string SecLock => Pick("Locking and control", "Блокировка и управление");
    public string SecLockDetail => Pick("Auto-lock, auto-unlock and Universal Control", "Автоблокировка, разблокировка и Universal Control");
    public string SecAppearance => Pick("Appearance and language", "Оформление и язык");
    public string SecAppearanceDetail => Pick("Theme and app language", "Тема и язык приложения");
    public string SecAbout => Pick("About", "О приложении");
    public string SecAboutDetail => "Skein Link";

    public string UniversalControlCaption => Pick("UNIVERSAL CONTROL", "УПРАВЛЕНИЕ ANDROID");
    public string UniversalControlToggleTitle => Pick(
        "Use PC mouse and keyboard on Android",
        "Использовать мышь и клавиатуру PC на Android");
    public string UniversalControlToggleSubtitle => Pick(
        "Push the pointer through the selected outer edge of the PC screen",
        "Проведите указатель за выбранный внешний край экрана PC");
    public string AndroidPositionLabel => Pick("Android position", "Расположение Android");
    public string SideLeft => Pick("Left", "Слева");
    public string SideRight => Pick("Right", "Справа");
    public string UcExitShortcutLabel => Pick("Exit shortcut", "Сочетание для выхода");
    public string UcExitShortcutSubtitle => Pick(
        "Press to return the pointer to PC",
        "Нажмите, чтобы вернуть указатель на PC");
    public string UcExitShortcutChange => Pick("Change", "Изменить");
    public string UcExitShortcutReset => Pick("Reset", "Сбросить");
    public string UcExitShortcutCancel => Pick("Cancel", "Отмена");
    public string UcExitShortcutPressKeys => Pick("Press keys…", "Нажмите клавиши…");
    public string UcExitShortcutRecordingHint => Pick(
        "Press a new shortcut (Esc to cancel)",
        "Нажмите новое сочетание (Esc – отмена)");
    public string FormatUcShortcutError(string? code) => code switch
    {
        "shortcut_needs_modifier" => Pick(
            "Include Ctrl, Alt, or Win",
            "Добавьте Ctrl, Alt или Win"),
        "shortcut_reserved_system" => Pick(
            "This shortcut is reserved by Windows",
            "Это сочетание зарезервировано Windows"),
        "shortcut_conflicts_uc" => Pick(
            "This shortcut is used while controlling Android",
            "Это сочетание используется при управлении Android"),
        _ => Pick("Unsupported key", "Неподдерживаемая клавиша")
    };
    public string UcConnectingTitle => Pick("Connecting pointer to Android…", "Подключаем указатель к Android…");
    public string UcActiveTitle => Pick("Controlling Android", "Управление Android активно");
    public string UcDisconnectedTitle => Pick("Android is disconnected", "Android не подключён");
    public string UcFailedTitle => Pick("Could not start Universal Control", "Не удалось запустить управление Android");
    public string UcReadyTitle => Pick("Ready for Universal Control", "Готово к управлению Android");
    public string UcExitHint(string shortcut) => Pick(
        $"Press {shortcut} or move the pointer back across the edge to return to PC",
        $"Нажмите {shortcut} или верните указатель за край экрана, чтобы вернуться на PC");
    public string UcReadyHint(string shortcut) => Pick(
        $"Move the pointer through the selected edge to start. Exit: {shortcut} or screen edge",
        $"Проведите указатель за выбранный край, чтобы начать. Выход: {shortcut} или край экрана");
    public string UcActiveHudHint(string shortcut) => Pick(
        $"Controlling Android · Exit: {shortcut} or screen edge",
        $"Управление Android · Выход: {shortcut} или край экрана");
    public string FormatUcError(string? error) => error switch
    {
        "hook_unavailable" => Pick("Could not install input hooks on this PC", "Не удалось перехватить ввод на этом PC"),
        "accessibility_disabled" => Pick(
            "Enable Skein Link in Android Accessibility settings",
            "Включите Skein Link в настройках специальных возможностей Android"),
        "android_screen_off" => Pick("Turn on the Android screen", "Включите экран Android"),
        "android_locked" => Pick("Unlock Android before moving the pointer", "Разблокируйте Android перед переносом указателя"),
        "cursor_overlay_unavailable" => Pick("Android could not show the pointer", "Android не смог показать указатель"),
        "universal_control_timeout" => Pick("Android did not answer in time", "Android не ответил вовремя"),
        "universal_control_inactive" => Pick("The Android control session ended", "Сеанс управления Android завершён"),
        "system_lock" => Pick("Session ended when PC was locked", "Сеанс завершён при блокировке PC"),
        "system_sleep" => Pick("Session ended when PC went to sleep", "Сеанс завершён при переходе PC в сон"),
        "secure_desktop" => Pick("Session ended on secure desktop or UAC prompt", "Сеанс завершён на защищённом рабочем столе или UAC"),
        _ => Pick("Android rejected the control request", "Android отклонил запрос управления")
    };

    public string DeviceBatterySuffix(int level) => Pick($" · battery {level}%", $" · заряд {level}%");
    public string FindAndroid => Pick("Find Android", "Найти Android");
    public string FindAndroidDetail => Pick("Play a sound on Android", "Воспроизвести звук на Android");
    public string StopFindAndroid => Pick("Stop Android search", "Остановить поиск Android");
    public string StopFindAndroidDetail => Pick("Android is ringing", "Android звонит");
    public string CallAndroid => Pick("Call", "Позвонить");
    public string CallAndroidDetail => Pick("Dial a number on Android", "Набрать номер на Android");
    public string AndroidSound => Pick("Android sound", "Звук Android");
    public string AndroidSoundDetail => Pick("Calls and notifications", "Звонки и уведомления");
    public string AndroidDnd => Pick("Do Not Disturb", "Не беспокоить");
    public string AndroidDndDetail => Pick("Android mode", "Режим на Android");
    public string AndroidDndHint => Pick(
        "Allow Do Not Disturb access in Skein Link settings on Android",
        "Разрешите доступ к режиму «Не беспокоить» в настройках Skein Link на Android");
    public string ConnectionInfoButton => Pick("Connection information", "Сведения о подключении");
    public string ReconnectTitle => Pick("Restore Android connection", "Вернём связь с Android");
    public string ConnectionAvailable(string name) => Pick($"{name} is available. You can use the clipboard and tools.", $"{name} доступен. Буфер и инструменты готовы к работе.");
    public string NoConnection => Pick("Devices aren’t connected.", "Соединение не установлено.");
    public string ConnectionSteps => Pick("What you can try", "Что можно сделать");
    public string ConnectionInfoTitle => Pick("Connection information", "Сведения о подключении");

    public string NotificationsSettingsTitle => Pick("Notification settings", "Настройки уведомлений");
    public string NotificationsPickerDescription => Pick(
        "Choose which Android apps can show notifications on this PC.",
        "Выберите, какие приложения Android могут показывать уведомления на этом ПК.");
    public string ShowNotificationsFromAndroid => Pick("Show notifications from Android", "Показывать уведомления с Android");
    public string RespectDndTitle => Pick("Respect Do Not Disturb", "Учитывать «Не беспокоить»");
    public string RespectDndSubtitle(string device) => Pick(
        $"Don't show notifications when Do Not Disturb is on on {device}",
        $"Не показывать уведомления, когда на {device} включён режим «Не беспокоить»");
    public string ShowAppIconTitle => Pick("Show app icon", "Показывать иконку приложения");
    public string ShowAppIconSubtitle => Pick(
        "Add the Android app icon to notifications",
        "Добавлять иконку Android-приложения к уведомлениям");
    public string DedupTitle => Pick("Don't duplicate notifications for apps open on this PC",
        "Не дублировать уведомления открытых приложений на этом ПК");
    public string DedupSubtitle => Pick("Hide Android notifications while the same app is open on this PC",
        "Уведомление с Android не показывается, пока то же приложение открыто на ПК");
    public string DedupAppTitle => Pick("Don't duplicate notifications for this app",
        "Не дублировать уведомления для этого приложения");
    public string DedupStatus(string name, bool running) => running
        ? Pick($"{name} is open on this PC", $"Приложение {name} открыто на этом ПК")
        : Pick($"Matches {name} on this PC", $"Совпадает с приложением {name} на этом ПК");
    public string PlayNotifSoundTitle => Pick("Play notification sound", "Воспроизводить звук уведомления");
    public string PlayNotifSoundSubtitle => Pick(
        "Play a sound for notifications received from Android",
        "Воспроизводить звук для уведомлений, полученных с Android");
    public string AllApps => Pick("All apps", "Все приложения");
    public string NotifAppsHeader => Pick("Apps", "Приложения");
    public string NotifSearchPlaceholder => Pick("Find an app", "Найти приложение");
    public string NotifAppsEmpty => Pick(
        "Apps will appear once your Android connects",
        "Приложения появятся после подключения Android");
    public string NotifAppsNoMatches => Pick("No apps found", "Приложения не найдены");
    public string NotifPermissionWarning => Pick(
        "Allow notifications for Skein Link in Windows settings to display Android alerts.",
        "Разрешите уведомления для Skein Link в параметрах Windows, чтобы видеть уведомления с Android.");
    public string OpenWindowsSettings => Pick("Open Windows settings", "Открыть параметры");
    public string RefreshStatus => Pick("Refresh", "Обновить");

    public string SecMusic => Pick("Music", "Музыка");
    public string SecMusicDetail => Pick("Playback controls on your Android", "Управление воспроизведением на Android");
    public string ShowMusicControlsTitle => Pick("Show music controls on PC", "Показывать управление музыкой на ПК");
    public string ShowMusicControlsSubtitle => Pick("Control music playing on your Android", "Управлять музыкой, играющей на Android");
    public string HideMusicControls => Pick("Hide music controls", "Скрыть управление музыкой");
    public string LivePlayback => Pick("Live playback", "Прямой эфир");
    public string AndroidVolume => Pick("Android volume", "Громкость Android");
    public string VolumeUnavailable => Pick(
        "Volume control is unavailable in this player.",
        "Управление громкостью недоступно в этом плеере.");
    public string PlaybackControlsHelp => Pick("Playback controls", "Управление воспроизведением");
    public string PreviousTrack => Pick("Previous track", "Предыдущий трек");
    public string NextTrack => Pick("Next track", "Следующий трек");
    public string PlayLabel => Pick("Play", "Воспроизвести");
    public string PauseLabel => Pick("Pause", "Пауза");
    public string LikeLabel => Pick("Like", "Нравится");
    public string DislikeLabel => Pick("Dislike", "Не нравится");
    public string WaitingForMusic => Pick("Waiting for music…", "Ожидание музыки…");

    public string RemoteScanToolTitle => Pick("QR, barcode or NFC", "QR, штрихкод или NFC");
    public string RemoteScanToolDetail => Pick("Read a code on Android and get the result", "Считать код на Android и получить результат");
    public string RemoteScanWaitingTitle => Pick("Waiting for a code from your Android", "Ожидание кода с Android");
    public string RemoteScanWaitingDetail => Pick("QR code, barcode, or NFC tag", "QR-код, штрихкод или NFC-метка");
    public string RemoteScanWaitingHint => Pick("A QR code, barcode or NFC result will appear here.", "Результат QR-кода, штрихкода или NFC появится здесь.");
    public string RemoteScanSheetTitle => Pick("Scan with Android", "Сканирование с Android");
    public string RemoteScanCardPanTitle => Pick("Payment card number", "Номер банковской карты");
    public string RemoteScanCardPanFormat => Pick("NFC payment card", "Платёжная карта NFC");
    public string RemoteScanWifiTitle => Pick("Wi-Fi configuration received", "Получены настройки Wi-Fi");
    public string RemoteScanLinkTitle => Pick("Link received", "Получена ссылка");
    public string RemoteScanNfcTitle => Pick("NFC tag read", "Считана NFC-метка");
    public string RemoteScanCodeTitle => Pick("Code received", "Код получен");
    public string ShowCardNumber => Pick("Show number", "Показать номер");
    public string HideCardNumber => Pick("Hide number", "Скрыть номер");
    public string InsertLabel => Pick("Insert", "Вставить");
    public string OpenLabel => Pick("Open", "Открыть");

    public string ToolSearchPlaceholder => Pick("Find a tool…", "Найти инструмент…");
    public string ToolGroupConcentrate => Pick("Concentrate", "Сосредоточиться");
    public string FocusToolDetail => Pick("Pause notifications, codes and clipboard", "Приостановить уведомления, коды и буфер");
    public string ToolGroupTransfer => Pick("Send and receive", "Передать и получить");
    public string ToolGroupMedia => Pick("Screen and sound", "Экран и звук");
    public string ToolDocScanTitle => Pick("Scan document", "Сканировать документ");
    public string ToolDocScanDetail => Pick("Scan a document and get PDF on PC", "Отсканировать документ и получить PDF на ПК");
    public string ShareClose => Pick("Close", "Закрыть");
    public string WifiScan => Pick("Scan with Android to join. The QR contains network access details.", "Сканируйте камерой Android. В коде содержатся данные для доступа к сети.");
    public string WifiFailure(WifiError error) => error switch
    {
        WifiError.Offline => Pick("Connect this PC to Wi-Fi first.", "Сначала подключите ПК к Wi-Fi."),
        WifiError.AccessDenied => Pick("Windows denied access. Check location permissions or use Wi-Fi properties in Settings.", "Windows запретила доступ. Проверьте разрешение на геолокацию или откройте свойства Wi-Fi в параметрах Windows."),
        WifiError.Unsupported => Pick("This network cannot be shared by QR.", "Для этой сети нельзя создать QR-код."),
        _ => Pick("Cannot read Wi-Fi settings. Check the adapter and try again.", "Не удалось получить данные Wi-Fi. Проверьте адаптер и повторите попытку.")
    };
    public string ExplorerUnavailable => Pick("Pair Android and select an available local file.", "Подключите Android и выберите доступный локальный файл.");
    public string NoSharedWifi => Pick("No shared Wi-Fi", "Нет общего Wi-Fi");
    public string HideHotspot => Pick("Hide until restart", "Скрыть до перезапуска");
    public string HotspotHidden => Pick("Hint hidden until restart", "Подсказка скрыта до перезапуска");
    public string HotspotHintText(HotspotState state) => state switch
    {
        HotspotState.Idle => Pick("Android can share its network. Data charges may apply.", "Android может раздать интернет. Возможна плата за трафик."),
        HotspotState.AwaitingUser => Pick("Enable the hotspot on your phone", "Включите точку доступа на телефоне"),
        _ => HotspotDetail(state, true, false)
    };
    public string HotspotActionTitle(HotspotState state) => state switch
    {
        HotspotState.Failed => TryAgain,
        HotspotState.AwaitingUser => OpenOnAndroid,
        HotspotState.Active => "Wi-Fi",
        _ => Pick("Turn on", "Включить")
    };
    public string HotspotDetail(HotspotState state, bool connected, bool lan) => !connected
        ? Pick("Connect Android first", "Сначала подключите Android")
        : state switch
        {
            HotspotState.Requesting => Pick("Waiting for Android…", "Ждём ответа Android…"),
            HotspotState.AwaitingUser => Pick("Enable on Android · Click to cancel request", "Включите на Android · Нажмите для отмены запроса"),
            HotspotState.Active when lan => Pick("Sharing enabled · LAN connected", "Раздача включена · LAN подключена"),
            HotspotState.Active => Pick("Sharing enabled · Select the network in Windows", "Раздача включена · Выберите сеть в Windows"),
            HotspotState.Failed => Pick("No confirmation · Click to retry", "Нет подтверждения · Нажмите для повтора"),
            _ => Pick("Open settings on Android · Data charges may apply", "Открыть настройки на Android · Возможна плата за трафик")
        };
    public string ToolWifiShareTitle => Pick("Share Wi-Fi", "Поделиться Wi-Fi");
    public string ToolWifiShareDetail => Pick("Show network QR code for Android", "Показать QR-код сети для Android");
    public string ToolNoMatches => Pick("No tool found. Try document or screen.", "Инструмент не найден. Попробуйте документ или экран.");
    public string ShowAllTools => Pick("Show all tools", "Показать все инструменты");

    public string AppearanceHeader => Pick("APPEARANCE", "ОФОРМЛЕНИЕ");
    public string LanguageHeader => Pick("LANGUAGE", "ЯЗЫК");
    public string ThemeLabel => Pick("App theme", "Тема приложения");
    public string ThemeSystem => Pick("Follow system", "Как в системе");
    public string ThemeLight => Pick("Light", "Светлая");
    public string ThemeDark => Pick("Dark", "Тёмная");
    public string LanguageLabel => Pick("App language", "Язык приложения");
    public string TransportPriorityTitle => Pick("Transport priority", "Приоритет транспортов");
    public string NotPairedValue => Pick("Not paired", "Не сопряжено");
    public string Copy => Pick("Copy", "Копировать");
    public string Copied => Pick("Copied", "Скопировано");
    public string UnpairButton => Pick("Unpair Android", "Отвязать Android");
    public string UnpairDialogTitle => Pick("Unpair Android?", "Отвязать Android?");
    public string UnpairDialogContent => Pick("You will need to scan a new QR code to reconnect.", "Для повторного подключения понадобится отсканировать новый QR-код.");
    public string UnpairConfirm => Pick("Unpair", "Отвязать");
    public string StageLaterNote => Pick("This section will be activated in the next port stage.", "Этот раздел будет подключён на следующем этапе портирования.");
    public string Stage2BChip => Pick("Stage 2B", "Этап 2B");
    public string Stage2CChip => Pick("Stage 2C", "Этап 2C");
    public string Stage3Chip => Pick("Stage 3", "Этап 3");

    public string SendFilesSheetTitle => Pick("Send files", "Отправить файлы");
    public string SendFilesSubtitle(string device) => Pick($"To {device} – directly from your PC.", $"На {device} – прямо с вашего ПК.");
    public string DropFilesHere => Pick("Drag files here", "Перетащите файлы сюда");
    public string OrChooseOnPc => Pick("or choose them on this PC", "или выберите их на ПК");
    public string ChooseFilesButton => Pick("Choose files", "Выбрать файлы");
    public string SendFilesKindsHint => Pick("Documents, photos and other files", "Документы, фотографии и другие файлы");
    public string SendFilesOfflineHint => Pick("Files will be sent when a connection is available.", "Файлы будут отправлены, как только появится подключение.");
    public string NoFilesSelected => Pick("No files selected", "Файлы ещё не выбраны");
    public string SelectedFilesSummary(int count, string size) => Pick($"{count} files selected · {size}", $"Выбрано файлов: {count} · {size}");
    public string SendButton => Pick("Send", "Отправить");
    public string FilesOnAndroidTitle => Pick("Files on Android", "Файлы на Android");
    public string BrowseFoldersOn(string device) => Pick($"Browse folders on {device}", $"Просмотреть папки {device}");
    public string NoTransfersYet => Pick("No transfers yet", "Передач пока нет");
    public string NoTransfersDetail => Pick("Files you send or receive appear here", "Здесь появятся отправленные и полученные файлы");
    public string LocalCopiesInQueue(string size) => Pick($"Local copies in queue: {size}", $"Локальные копии в очереди: {size}");
    public string ResumeLabel => Pick("Resume", "Продолжить");
    public string OpenFileButton => Pick("Open file", "Открыть файл");
    public string ShowInExplorerButton => Pick("Show in Explorer", "Показать в Проводнике");
    public string FileSentToAndroid => Pick("File sent to Android", "Файл отправлен на Android");
    public string FileSentToAndroidDetail => Pick("The file was delivered to your Android.", "Файл доставлен на ваш Android.");
    public string FileReadyToUse => Pick("File ready to use", "Файл готов к использованию");
    public string FileReadyToUseDetail => Pick("Open it in the default app on your PC.", "Откройте его в приложении по умолчанию на ПК.");
    public string FileUnavailableOnPc => Pick("File unavailable on this PC", "Файл недоступен на ПК");
    public string FileUnavailableDetail => Pick("It may have been moved or deleted. Check its folder in Explorer.", "Возможно, он был перемещён или удалён. Проверьте папку в Проводнике.");
    public string RefreshFilesButton => Pick("Refresh files", "Обновить файлы");
    public string OpenFullFileBrowser => Pick("Open file manager", "Открыть файловый менеджер");
    public string FolderEmptyTitle => Pick("This folder is empty", "Эта папка пуста");
    public string FolderEmptyDetail => Pick("Choose another folder or refresh the list.", "Выберите другую папку или обновите список.");
    public string LoadMore => Pick("Load more", "Загрузить ещё");
    public string NoPhotosTitle => Pick("No photos", "Нет фотографий");
    public string NoPhotosDetail => Pick("Open the photo library on your Android", "Откройте медиатеку на Android");
    public string OpenPhotoLibrary => Pick("Open photo library", "Открыть медиатеку");
    public string PermissionRequiredFiles => Pick("Allow file access in Skein Link on Android.", "Разрешите доступ к файлам в Skein Link на Android.");
    public string PermissionRequiredPhotos => Pick("Allow photo access in Skein Link on Android.", "Разрешите доступ к фото в Skein Link на Android.");
    public string OpenAndroidSettingsButton => Pick("Open Android settings", "Открыть настройки на Android");
    public string UploadToAndroid => Pick("Upload", "Загрузить");
    public string NavBack => Pick("Back", "Назад");
    public string NavForward => Pick("Forward", "Вперёд");
    public string FileManagerTitle => Pick("File manager", "Файловый менеджер");
    public string SearchThisFolderPlaceholder => Pick("Search this folder", "Поиск в папке");
    public string ColNameUpper => Pick("NAME", "ИМЯ");
    public string ColSizeUpper => Pick("SIZE", "РАЗМЕР");
    public string ColModifiedUpper => Pick("MODIFIED", "ИЗМЕНЕНО");
    public string ViewLargeIcons => Pick("Large icons", "Большие иконки");
    public string ViewSmallIcons => Pick("Small icons", "Маленькие иконки");
    public string ViewList => Pick("List", "Список");
    public string ViewModeTooltip => Pick("View", "Вид");
    public string SelectMultiple => Pick("Select multiple", "Выбрать несколько");
    public string ExitSelectionMode => Pick("Exit selection mode", "Выйти из выбора");
    public string TodayLabel => Pick("Today", "Сегодня");
    public string YesterdayLabel => Pick("Yesterday", "Вчера");
    public string AlbumsSectionTitle => Pick("Albums", "Альбомы");
    public string DownloadedStatus(string name) => Pick($"Downloaded {name}", $"Загружено: {name}");
    public string FooterItemsSelected(int total, int selected)
    {
        if (Language == AppLanguage.En)
            return $"{total} {(total == 1 ? "item" : "items")} · {selected} selected";
        int mod100 = Math.Abs(total) % 100;
        int mod10 = mod100 % 10;
        string word = mod100 is >= 11 and <= 14 ? "объектов"
            : mod10 == 1 ? "объект"
            : mod10 is >= 2 and <= 4 ? "объекта"
            : "объектов";
        return $"{total} {word} · {selected} выбрано";
    }
    public string SortByName => Pick("Name", "Имя");
    public string SortBySize => Pick("Size", "Размер");
    public string SortByDate => Pick("Date", "Дата");
    public string MediaAll => Pick("All", "Все");
    public string MediaPhotos => Pick("Photos", "Фото");
    public string MediaVideos => Pick("Videos", "Видео");
    public string MediaAlbums => Pick("Albums", "Альбомы");
    public string ShortcutsHeader => Pick("Shortcuts", "Быстрый доступ");
    public string SaveToShort => Pick("Save to", "Сохранение");
    public string SavesToFormat(string path) => Pick($"Saves to {path}", $"Сохранение в {path}");
    public string PreparingPreview => Pick("Preparing preview…", "Готовим предпросмотр…");
    public string TryAgain => Pick("Try again", "Повторить");
    public string PreviewLabel => Pick("Preview", "Предпросмотр");
    public string DownloadLabel => Pick("Download", "Скачать");
    public string PasteLabel => Pick("Paste", "Вставить");
    public string RenameLabel => Pick("Rename", "Переименовать");
    public string DuplicateLabel => Pick("Duplicate", "Дублировать");
    public string DeleteLabel => Pick("Delete", "Удалить");
    public string DeleteConfirmTitle => Pick("Delete selected items?", "Удалить выбранные элементы?");
    public string DeleteConfirmBody => Pick("This action cannot be undone on Android.", "Это действие нельзя отменить на Android.");
    public string FolderTypeLabel => Pick("Folder", "Папка");
    public string InternalStorageLabel => Pick("Internal storage", "Внутренняя память");
    public string PhotosAndVideosLabel => Pick("Photos & Videos", "Фото и видео");

    public string DocScanWaiting => Pick("Scanning on your Android", "Сканирование на Android");
    public string DocScanWaitingHint => Pick("The completed PDF will appear here.", "Готовый PDF появится здесь.");
    public string DocScanTtl => Pick("Request lasts 10 minutes", "Запрос действует 10 минут");
    public string DocScanReceiving => Pick("Receiving PDF…", "Получение PDF…");
    public string DocScanReady => Pick("PDF ready", "PDF готов");
    public string DocScanFailed => Pick("Could not receive the PDF", "Не удалось получить PDF");
    public string OpenPdfButton => Pick("Open PDF", "Открыть PDF");

    public string SectionFileStorageUpper => Pick("FILE STORAGE", "ХРАНЕНИЕ ФАЙЛОВ");
    public string SaveReceivedFilesLabel => Pick("Save received files to", "Сохранять полученные файлы");
    public string ChooseEllipsis => Pick("Choose…", "Выбрать…");
    public string ChangeEllipsis => Pick("Change…", "Изменить…");
    public string CreateSkeinLinkFolderTitle => Pick("Create Skein Link folder", "Создавать папку Skein Link");
    public string CreateSkeinLinkFolderDetail => Pick("Keep received files in a separate folder", "Хранить полученные файлы в отдельной папке");
    public string SectionPhotosAndVideosUpper => Pick("PHOTOS & VIDEOS", "ФОТО И ВИДЕО");
    public string AutoImportMediaTitle => Pick("Automatically import to PC", "Автоматически переносить на ПК");
    public string AutoImportMediaDetail => Pick("Copies photos and videos from Android", "Копии фото и видео с Android");
    public string ImportModeLabel => Pick("Import mode", "Режим переноса");
    public string ImportModeNew => Pick("Only new photos and videos", "Только новые фото и видео");
    public string ImportModeAll => Pick("Entire library", "Вся медиатека");
    public string FolderLabel => Pick("Folder", "Папка");
    public string ImportingMediaStatus => Pick("Importing photos and videos…", "Перенос фото и видео…");
    public string SectionSyncFolderUpper => Pick("SKEIN LINK FOLDER", "ПАПКА SKEIN LINK");
    public string SyncedFolderTitle => Pick("Synchronized folder", "Синхронизируемая папка");
    public string NotSelected => Pick("Not selected", "Не выбрана");
    public string DisableButton => Pick("Disable", "Отключить");
    public string SyncFolderEnabled => Pick("Folder synchronization is enabled", "Синхронизация папки включена");
    public string SyncFolderSyncing => Pick("Synchronizing…", "Синхронизация…");
    public string SyncFolderPending(int count) => Pick($"{count} changes pending", $"Ожидают отправки: {count}");
    public string SyncFolderLastSynced(string when) => Pick($"Last synchronized: {when}", $"Синхронизировано: {when}");
    public string SyncFolderHint => Pick(
        "New and changed files sync automatically while both devices are reachable. Deleted files are moved to a local trash folder.",
        "Новые и изменённые файлы синхронизируются автоматически, пока оба устройства доступны. Удалённые файлы перемещаются в локальную корзину.");

    public string TransferStatusText(FileTransferItem item)
    {
        return item.State switch
        {
            FileTransferState.Preparing => Pick("Saving a local copy…", "Сохранение локальной копии…"),
            FileTransferState.Waiting => Pick("Waiting for connection", "Ожидание подключения"),
            FileTransferState.Queued => Pick("Transfer queued", "В очереди"),
            FileTransferState.Paused => Pick("Transfer paused", "На паузе"),
            FileTransferState.InProgress => Pick($"Transferring · {(int)(Math.Clamp(item.Progress, 0, 1) * 100)}%",
                $"Передача · {(int)(Math.Clamp(item.Progress, 0, 1) * 100)}%"),
            FileTransferState.Failed => Pick("Transfer failed", "Ошибка передачи"),
            FileTransferState.Cancelled => Pick("Transfer cancelled", "Передача отменена"),
            _ => item.Direction == FileTransferDirection.Sent
                ? Pick($"Sent to {item.PeerName} · {FileSizeFormatter.Format(item.SizeBytes, Language)}",
                    $"Отправлено на {item.PeerName} · {FileSizeFormatter.Format(item.SizeBytes, Language)}")
                : Pick($"Received from {item.PeerName} · {FileSizeFormatter.Format(item.SizeBytes, Language)}",
                    $"Получено с {item.PeerName} · {FileSizeFormatter.Format(item.SizeBytes, Language)}")
        };
    }

    public string FormatDocScanError(string? code) => code switch
    {
        "expired" => Pick("The document request expired. Start scanning again.", "Срок запроса на сканирование истёк. Начните заново."),
        "peer_changed" => Pick("The paired device changed. Start scanning again.", "Сопряжённое устройство изменилось. Начните заново."),
        "connection_required" => Pick("Connect over Wi-Fi or USB to receive a scanned PDF.", "Подключитесь по Wi-Fi или USB, чтобы получить PDF."),
        "invalid_pdf" => Pick("Android returned an invalid PDF.", "Android вернул некорректный PDF."),
        "transfer_failed" => Pick("The PDF transfer failed. Open Files to retry or check the connection.", "Не удалось передать PDF. Проверьте подключение в разделе «Файлы»."),
        _ => Pick("Android could not scan the document. Try again.", "Android не смог отсканировать документ. Попробуйте снова.")
    };

    public string FormatEntryTitle(StorageEntry entry)
    {
        if (entry.EntryId == FileBrowserStore.MediaAllDirectoryId) return PhotosAndVideosLabel;
        if (entry.EntryId.StartsWith("volume-", StringComparison.Ordinal) && entry.Name == "Internal storage")
            return InternalStorageLabel;
        return entry.Name;
    }

    public string FormatLocationName(string id, string name)
    {
        if (string.IsNullOrEmpty(id)) return Pick("Storage", "Хранилище");
        if (id == FileBrowserStore.MediaAllDirectoryId) return PhotosAndVideosLabel;
        if (id.StartsWith("volume-", StringComparison.Ordinal) && name == "Internal storage")
            return InternalStorageLabel;
        return name;
    }

    public string MessagesAndContactsTitle => Pick("Messages & Contacts", "Сообщения и контакты");
    public string MessagesAndContactsWindowTitle(string device) => Pick($"{device} – Messages & Contacts", $"{device} – Сообщения и контакты");
    public string MessagesSectionTitle => Pick("Messages", "Сообщения");
    public string ContactsSectionTitle => Pick("Contacts", "Контакты");
    public string GoogleMessagesSectionTitle => Pick("Google Messages", "Google Сообщения");
    public string BackLabel => Pick("Back", "Назад");
    public string SearchLabel => Pick("Search", "Поиск");
    public string MarkAllAsRead => Pick("Mark all as read", "Прочитать все");
    public string MarkAllAsReadTooltip => Pick("Mark all loaded conversations as read on this PC", "Отметить все загруженные диалоги прочитанными на этом PC");
    public string LoadingContacts => Pick("Loading contacts…", "Загружаем контакты…");
    public string LoadingConversations => Pick("Loading conversations…", "Загружаем переписки…");
    public string UnavailableTitle => Pick("Unavailable", "Недоступно");
    public string NoMatchesTitle => Pick("No matches", "Ничего не найдено");
    public string NoMatchesHint => Pick("Try a different search", "Попробуйте заменить поисковый запрос");
    public string NoContactsYet => Pick("No contacts yet", "Контактов пока нет");
    public string NoContactsHint => Pick("Android has not shared any contacts", "Android ещё не прислал ни одного контакта");
    public string NoConversationsYet => Pick("No conversations yet", "Переписок пока нет");
    public string NoConversationsHint => Pick("Conversations appear here once Android shares them", "Переписки появятся, когда Android их пришлёт");
    public string AccessRequiredTitle => Pick("Access required", "Требуется доступ");
    public string AccessRequiredBody(string section) => Pick(
        $"Allow access to {section} in Skein Link settings on your Android.",
        $"Разрешите доступ к разделу «{section}» в настройках Skein Link на Android.");
    public string OpenSettingsLabel => Pick("Open Settings", "Открыть настройки");
    public string GotItLabel => Pick("Got it", "Понятно");
    public string ContactsFromAndroid => Pick("Contacts from your Android.", "Контакты с Android.");
    public string OpenContactEditor => Pick("Open contact editor", "Открыть редактор контактов");
    public string FindContactPlaceholder => Pick("Find a contact…", "Найти контакт…");
    public string NoNumberLabel => Pick("No number", "Нет номера");
    public string NewContactTitle => Pick("New contact", "Новый контакт");
    public string EditContactTitle => Pick("Edit contact", "Изменить контакт");
    public string ContactNameLabel => Pick("Name", "Имя");
    public string NumbersLabel => Pick("Numbers", "Номера");
    public string NumberLabelTitle => Pick("Label", "Метка");
    public string NumberPlaceholder => Pick("Number", "Номер");
    public string AddNumberLabel => Pick("Add number", "Добавить номер");
    public string RemoveNumberLabel => Pick("Remove number", "Удалить номер");
    public string EditLabel => Pick("Edit", "Редактировать");
    public string MessageActionLabel => Pick("Message", "Сообщение");
    public string CallActionLabel => Pick("Call", "Позвонить");
    public string ChangesWrittenToAndroid => Pick("Changes are written to Android.", "Изменения записываются на Android.");
    public string SavedOnAndroid => Pick("Saved on Android", "Сохраняется на Android");
    public string DeleteContactTitle => Pick("Delete contact?", "Удалить контакт?");
    public string DeleteContactBody => Pick("The contact will be deleted from Android.", "Контакт будет удалён с Android.");
    public string NewMessageTitle => Pick("New message", "Новое сообщение");
    public string OrPickContact => Pick("Or pick a contact", "Или выберите контакт");
    public string StartConversation => Pick("Start", "Начать");
    public string MessageComposerPlaceholder => Pick("Message…", "Сообщение…");
    public string SendLabel => Pick("Send", "Отправить");
    public string SendAsMms => Pick("Send as MMS", "Отправить как MMS");
    public string SendingFromAsSms(string device) => Pick($"Sending from {device} as SMS · carrier rates apply", $"Отправка с {device} по SMS · по тарифу оператора");
    public string AttachmentLabel => Pick("Attachment", "Вложение");
    public string DeleteConversation => Pick("Delete conversation", "Удалить диалог");
    public string DeleteConversationTitle => Pick("Delete conversation?", "Удалить диалог?");
    public string DeleteConversationBody => Pick("The conversation will be deleted from Android.", "Диалог будет удалён с Android.");
    public string DeleteMessage => Pick("Delete message", "Удалить сообщение");
    public string DeleteMessageTitle => Pick("Delete message?", "Удалить сообщение?");
    public string DeleteMessageBody => Pick("Android only allows the default SMS app to delete messages.", "Android разрешает удалять сообщения только приложению SMS по умолчанию.");
    public string GoogleMessagesNetworkHint => Pick("Google Messages uses this PC's network connection", "Google Сообщения использует сетевое подключение этого PC");
    public string ReloadLabel => Pick("Reload", "Обновить");
    public string SignOutLabel => Pick("Sign out", "Выйти");
    public string GoogleMessagesUnavailable => Pick(
        "WebView2 runtime is unavailable. Please install Microsoft Edge WebView2 Runtime.",
        "WebView2 недоступен. Установите Microsoft Edge WebView2 Runtime.");

    public string CallsSettingsSubtitle => Pick(
        "Pair your Android phone with this computer over Bluetooth. On Android, turn on “Phone calls” for this computer. During a call, choose “Computer” or “Android” to switch both the speakers and microphone.",
        "Подключите телефон к компьютеру по Bluetooth. На Android в настройках пары включите «Телефонные звонки». Звук и микрофон переключатся на компьютер. Чтобы продолжить разговор на телефоне, выберите «Android».");
    public string CallsSectionUpper => Pick("CALLS", "ЗВОНКИ");
    public string PlayRingtoneTitle => Pick("Play a ringtone for incoming calls", "Воспроизводить рингтон при входящем звонке");
    public string ShowCallWidgetTitle => Pick("Show active call widget", "Отображать виджет активного звонка");
    public string RespectDndCallTitle => Pick("Respect Do Not Disturb", "Учитывать «Не беспокоить»");
    public string RespectDndCallSubtitle(string device) => Pick(
        $"Don't show the call widget or play the ringtone while Do Not Disturb is active on {device}",
        $"Не показывать виджет звонка и не включать рингтон, когда на {device} включён режим «Не беспокоить»");
    public string RingtoneTitle => Pick("Ringtone", "Рингтон");
    public string SystemRingtone => Pick("System ringtone", "Системный рингтон");
    public string ResetLabel => Pick("Reset", "Сбросить");
    public string CallFromAndroidTitle => Pick("Call from Android", "Позвонить с Android");
    public string CallWillBeMadeOn(string device) => Pick($"The call will be made on {device}.", $"Вызов будет выполнен на {device}.");
    public string IncomingCallHeader(string device) => Pick($"INCOMING CALL · {device}", $"ВХОДЯЩИЙ ЗВОНОК · {device}");
    public string ActiveCallHeader(string device) => Pick($"ON CALL · {device}", $"АКТИВНЫЙ ЗВОНОК · {device}");
    public string DeclineLabel => Pick("Decline", "Отклонить");
    public string AnswerLabel => Pick("Answer", "Ответить");
    public string HangUpLabel => Pick("Hang Up", "Положить трубку");
    public string CallComputer => Pick("Computer", "Компьютер");
    public string CallPhone => "Android";
    public string CallAudioTitle => Pick("Audio and microphone", "Звук и микрофон");
    public string CallAudioRinging => Pick("With Bluetooth connected, you can talk on this PC.", "Если телефон подключён по Bluetooth, можно говорить через компьютер.");
    public string CallAudioConnect => Pick("Connecting via Bluetooth…", "Подключаемся по Bluetooth…");
    public string CallAudioMissing => Pick("Connect your phone via Bluetooth", "Подключите телефон по Bluetooth");
    public string CallAudioDenied => Pick("Check call access and turn off calls in Phone Link", "Проверьте доступ к звонкам и отключите звонки в «Связи с телефоном»");
    public string CallAudioBusy => Pick("Multiple calls in progress", "Сейчас несколько звонков");
    public string MuteAndroidMicTooltip => Pick("Mute microphone", "Выключить микрофон");
    public string UnmuteAndroidMicTooltip => Pick("Unmute microphone", "Включить микрофон");

    public string MobileLabel => Pick("Mobile", "Мобильный");
    public string FormatPersonalDataError(string? code) => code switch
    {
        "feature_disabled" => Pick("Enable this section in Skein Link settings on Android.", "Включите этот раздел в настройках Skein Link на Android."),
        "permission_required" => Pick("Grant the required permission in Skein Link settings on Android.", "Выдайте необходимое разрешение в настройках Skein Link на Android."),
        "default_sms_app_required" => Pick(
            "Set Skein Link as the default SMS app on Android to delete messages.",
            "Чтобы удалять сообщения, назначьте Skein Link приложением SMS по умолчанию на Android."),
        "Device is disconnected" => Pick("Android is disconnected.", "Android отключён."),
        _ => Pick("Check permissions and the connection to Android.", "Проверьте разрешения и соединение с Android.")
    };

    public string FormatBrowserError(string code) => code switch
    {
        "connection_required" => Pick("File browser requires a data connection.", "Для просмотра файлов нужно подключение по сети."),
        "permission_required" or "access_denied" => Pick("Allow file and photo access on Android.", "Разрешите доступ к файлам и фото на Android."),
        "entry_not_found" => Pick("The folder or file was not found on Android.", "Папка или файл не найдены на Android."),
        "timeout" => Pick("Android did not respond in time.", "Android не ответил вовремя."),
        "open_folder_first" => Pick("Open a folder before uploading files.", "Сначала откройте папку для загрузки."),
        _ => code
    };

    public string SecGeneral => Pick("App behavior", "Работа приложения");
    public string SecGeneralDetail => Pick("Launch at login", "Автозапуск при входе");
    public string GeneralSubtitle => Pick("How Skein Link runs on this PC", "Как Skein Link работает на этом PC");
    public string ShowTrayIconTitle => Pick("Show in system tray", "Показывать в области уведомлений");
    public string LaunchAtLoginTitle => Pick("Launch at login", "Запускать при входе");
    public string LaunchAtLoginSubtitle => Pick(
        "Start Skein Link in the system tray when you sign in",
        "Запускать Skein Link в трее при входе в Windows");
    public string LaunchAtLoginDisabledByWindows => Pick(
        "Disabled in Windows Startup settings. Turn it on here or in Task Manager.",
        "Отключено в параметрах автозагрузки Windows. Включите здесь или в Диспетчере задач.");
    public string LaunchAtLoginError => Pick(
        "Could not update startup settings.",
        "Не удалось изменить настройки автозапуска.");

    public string VersionLabel(string version) => Pick($"Version {version}", $"Версия {version}");
    public string CheckForUpdates => Pick("Check for updates", "Проверить обновления");
    public string CheckingForUpdates => Pick("Checking for updates…", "Проверяем обновления…");
    public string LegalTitle => Pick("Licenses and source code", "Лицензии и исходный код");
    public string LegalError => Pick("Cannot read the license file.", "Не удалось прочитать файл лицензии.");
    public string ReleasesOnGitHub => Pick("Releases on GitHub", "Релизы на GitHub");
    public string UpdateAvailableTitle => Pick("Update available", "Доступно обновление");
    public string UpdateAvailableMessage(string version) => Pick(
        $"Version {version} for Windows is available on GitHub.",
        $"На GitHub доступна версия {version} для Windows.");
    public string UpdateGoToDownload => Pick("Go to download", "Перейти к загрузке");
    public string UpdateMaybeLater => Pick("Maybe later", "Может позже");
    public string UpdateUpToDateTitle => Pick("No new versions found", "Новых версий не обнаружено");
    public string UpdateUpToDateMessage => Pick(
        "You have the latest version of Skein Link.",
        "У вас последняя версия Skein Link.");
    public string UpdateNoWindowsAssetTitle => Pick(
        "No Windows installer yet",
        "Релиз для Windows пока недоступен");
    public string UpdateNoWindowsAssetMessage(string version) => Pick(
        $"Release {version} is on GitHub, but a Windows installer is not published yet.",
        $"На GitHub опубликован релиз {version}, но установщик для Windows пока не добавлен.");
    public string UpdateNoPublishedReleaseMessage => Pick(
        "There are no releases available on GitHub yet.",
        "На GitHub пока нет доступных релизов.");
    public string UpdateRateLimitedMessage => Pick(
        "GitHub has temporarily limited update checks. Open the releases page or try again later.",
        "GitHub временно ограничил проверку обновлений. Откройте страницу релизов или попробуйте позже.");
    public string UpdateUnavailableTitle => Pick(
        "Could not check for updates",
        "Не удалось проверить обновления");
    public string UpdateUnavailableMessage => Pick(
        "Check your internet connection and try again.",
        "Проверьте интернет и попробуйте ещё раз.");
    public string UpdateGotIt => Pick("Got it", "Понятно");

    public string UsbSetupWinUsbButton => Pick("Set up USB (WinUSB)", "Настроить USB (WinUSB)");
    public string UsbSetupFailed => Pick("Could not start USB driver setup.", "Не удалось запустить настройку драйвера USB.");

    public string SecStartMenu => Pick("Start Menu", "Меню «Пуск»");
    public string SecStartMenuDetail => Pick("Quick panel next to the Start menu", "Панель рядом с меню «Пуск»");
    public string StartMenuSettingsSubtitle => Pick(
        "Show Skein Link next to the Windows Start menu and choose which elements appear on the panel.",
        "Показывать Skein Link рядом с меню «Пуск» и выбрать отображаемые элементы панели.");
    public string StartPanelEnableTitle => Pick(
        "Show Skein Link next to Start Menu",
        "Показывать Skein Link рядом с меню «Пуск»");
    public string StartPanelGroupDeviceUpper => Pick("DEVICE", "УСТРОЙСТВО");
    public string StartPanelOptDeviceImage => Pick("Android image", "Изображение Android");
    public string StartPanelOptDeviceName => Pick("Device name", "Имя устройства");
    public string StartPanelOptConnectionStatus => Pick("Connection status", "Статус подключения");
    public string StartPanelOptBattery => Pick("Battery level", "Заряд батареи");
    public string StartPanelGroupActionsUpper => Pick("QUICK ACTIONS", "БЫСТРЫЕ ДЕЙСТВИЯ");
    public string StartPanelActionCall => Pick("Call", "Позвонить");
    public string StartPanelActionPhotos => Pick("Photos", "Фотографии");
    public string StartPanelActionSendFiles => Pick("Send files", "Отправить файлы");
    public string StartPanelActionMirror => Pick("Android screen", "Экран Android");
    public string StartPanelActionClipboard => Pick("Clipboard", "Буфер обмена");
    public string StartPanelActionFindAndroid => Pick("Find Android", "Найти Android");
    public string StartPanelActionStopFind => Pick("Stop searching", "Остановить поиск");
    public string StartPanelGroupRecentUpper => Pick("RECENT", "НЕДАВНИЕ");
    public string StartPanelOptRecentText => Pick("Copied text", "Скопированный текст");
    public string StartPanelOptRecentTextHint => Pick(
        "Text snippets will be visible when opening the Start menu",
        "Фрагменты текста будут видны при открытии меню «Пуск»");
    public string StartPanelOptRecentImages => Pick("Copied images", "Скопированные изображения");
    public string StartPanelOptRecentImagesHint => Pick("Image previews will be visible when you open Start.", "Миниатюры будут видны при открытии меню «Пуск».");
    public string StartPanelOptRecentFiles => Pick("Received files", "Полученные файлы");

    public string StartPanelConnected => Pick("Connected", "Подключено");
    public string StartPanelDisconnected => Pick("Not connected", "Нет подключения");
    public string StartPanelRecentHeading => Pick("Recent", "Недавние");
    public string StartPanelRecentEmpty => Pick("No recent events", "Нет недавних событий");
    public string StartPanelEmptyConfigHint => Pick("Select items in settings", "Выберите элементы в настройках");
    public string StartPanelFileReceived => Pick("Received", "Получено");
    public string StartPanelCopiedNotice => Pick("Copied", "Скопировано");
    public string StartPanelCopyFailedNotice => Pick("Could not copy", "Не удалось скопировать");
    public string StartPanelItemUnavailableNotice => Pick("Item is no longer available", "Запись больше недоступна");
    public string StartPanelDraftNotice => Pick("Finish or close the open form first.", "Сначала завершите ввод или закройте открытую форму.");
    public string StartPanelDisconnectedReason => Pick("Not connected to Android", "Нет подключения к Android");
    public string StartPanelOpenAppName => Pick("Open Skein Link", "Открыть Skein Link");
    public string StartPanelMoreName => Pick("More", "Дополнительно");
}
