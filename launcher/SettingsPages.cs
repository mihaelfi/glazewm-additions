namespace GlazeLauncher;

/// <summary>Where a page lives: the Settings category (named as on Windows 10, then as on Windows 11) or a classic
/// tool's home. Each has a glyph (Segoe MDL2 Assets code points, which Segoe Fluent Icons keeps).</summary>
internal enum SettingsArea
{
    System, Devices, Phone, Network, Personalization, Apps, Accounts, Time, Gaming, Accessibility, Search, Privacy, Update,
    ControlPanel, Tools,
}

/// <summary>
/// One Windows Settings page (<c>ms-settings:</c>) or classic tool (Control Panel item, MMC console). The title is the
/// Windows 10 1809 one; <see cref="Renamed"/> gives later ones by build, and every other title also finds the page.
/// <see cref="MinBuild"/> and <see cref="MaxBuild"/> (exclusive) bound the builds that have it; at run time the pages the
/// Settings app itself knows narrow that further (<see cref="SettingsCatalog"/>).
/// </summary>
/// <param name="Target">An <c>ms-settings:</c> URI, or the program or file to start (found the way Win+R finds it).</param>
internal sealed record SettingsPage(string Id, string Title, SettingsArea Area, string Target, string[] Keywords,
    int MinBuild = 0, int MaxBuild = int.MaxValue)
{
    public const string Scheme = "ms-settings:";

    public string? Arguments { get; init; }
    /// <summary>Later titles: from that build on, the page is called this.</summary>
    public (int Build, string Title)[] Renamed { get; init; } = [];
    /// <summary>Its category on Windows 11, when it moved.</summary>
    public SettingsArea? Area11 { get; init; }
    /// <summary>Needs an administrator: Enter asks for elevation (UAC), and the subtitle says so.</summary>
    public bool Admin { get; init; }
    /// <summary>A classic tool's file in System32: the entry shows only when it's there (Home editions lack some).</summary>
    public string? SystemFile { get; init; }
    /// <summary>The Control Panel item's canonical name, for the DisallowCpl and RestrictCpl policies.</summary>
    public string? CplName { get; init; }
    /// <summary>The Start menu already has it (Windows Tools), so the Apps section finds it: only in the <c>$</c> scope.</summary>
    public bool InStartMenu { get; init; }
    /// <summary>Only on a PC with a battery.</summary>
    public bool NeedsBattery { get; init; }

    public bool IsSettingsPage => Target.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>The Settings page's name (<c>display</c> for <c>ms-settings:display</c>), as policies and the Settings app
    /// name it; null for a classic tool.</summary>
    public string? PageName => IsSettingsPage ? Target[Scheme.Length..].Split('?')[0].ToLowerInvariant() : null;

    public string UsageKey => "set:" + Id;

    /// <summary>The title on that build.</summary>
    public string TitleFor(int build)
    {
        var title = Title;
        foreach (var (from, name) in Renamed) if (build >= from) title = name;
        return title;
    }

    /// <summary>Every name the page has had, so an old or a new name finds it on any build.</summary>
    public IEnumerable<string> AllTitles => Renamed.Select(r => r.Title).Prepend(Title);

    public SettingsArea AreaFor(int build) => build >= SettingsPages.Windows11 && Area11 is { } moved ? moved : Area;

    /// <summary>What <see cref="Process"/> starts and with which arguments (environment variables expanded).</summary>
    public string CommandLine => Arguments is null ? Target : $"{Target} {Environment.ExpandEnvironmentVariables(Arguments)}";
}

/// <summary>
/// The curated table of Windows Settings pages and classic tools (the <c>$</c> scope), from Windows 10 1809 (build 17763)
/// to Windows 11. Sources: Microsoft Learn's "Launch the Windows Settings app" (URIs and version notes) and the pages the
/// Settings app on Windows 10 and 11 knows. Keywords are lower case: other words people use for the page ("wifi",
/// "resolution", "uninstall", "dark", "path"). To add a page, add a row; a test checks the table's shape.
/// </summary>
internal static class SettingsPages
{
    public const int Windows10_1809 = 17763, Windows10_1903 = 18362, Windows10_2004 = 19041;
    public const int Windows11 = 22000, Windows11_22H2 = 22621, Windows11_24H2 = 26100;

    private const SettingsArea Sys = SettingsArea.System, Dev = SettingsArea.Devices, Net = SettingsArea.Network,
        Pers = SettingsArea.Personalization, Apps = SettingsArea.Apps, Acc = SettingsArea.Accounts, Time = SettingsArea.Time,
        Game = SettingsArea.Gaming, Ease = SettingsArea.Accessibility, Priv = SettingsArea.Privacy, Upd = SettingsArea.Update,
        Cpl = SettingsArea.ControlPanel, Tools = SettingsArea.Tools;

    private static SettingsPage P(string page, string title, SettingsArea area, string[] keywords, int min = 0, int max = int.MaxValue) =>
        new(page, title, area, SettingsPage.Scheme + page, keywords, min, max);

    /// <summary>A classic tool started by its file name (<paramref name="file"/> in System32).</summary>
    private static SettingsPage C(string id, string title, SettingsArea area, string file, string[] keywords) =>
        new(id, title, area, file, keywords) { SystemFile = file };

    public static readonly SettingsPage[] All =
    [
        // ---- System ----
        P("display", "Display", Sys, ["resolution", "screen resolution", "monitor", "screen", "scale", "scaling", "dpi", "text size",
            "brightness", "orientation", "rotate screen", "refresh rate", "hdr", "multiple displays", "second monitor", "projector"]),
        P("nightlight", "Night light", Sys, ["blue light", "night mode", "warm colors", "eye strain"]),
        P("display-advancedgraphics", "Graphics settings", Sys, ["gpu", "graphics card", "gpu preference", "high performance gpu",
            "hardware-accelerated gpu scheduling", "variable refresh rate", "auto hdr"]) with { Renamed = [(Windows11, "Graphics")] },
        P("sound", "Sound", Sys, ["audio", "volume", "speakers", "headphones", "output device", "input device", "microphone level",
            "mic volume", "spatial sound"]),
        P("sound-devices", "Manage sound devices", Sys, ["enable audio device", "disable audio device", "audio devices"]) with
            { Renamed = [(Windows11, "All sound devices")] },
        P("apps-volume", "App volume and device preferences", Sys, ["volume mixer", "mixer", "per-app volume", "app volume",
            "audio output per app"], min: Windows10_1903) with { Renamed = [(Windows11, "Volume mixer")] },
        P("notifications", "Notifications & actions", Sys, ["notification", "toasts", "banners", "alerts", "action center",
            "do not disturb", "dnd"]) with { Renamed = [(Windows11, "Notifications")] },
        P("quiethours", "Focus assist", Sys, ["focus", "do not disturb", "dnd", "quiet hours", "focus sessions"]) with
            { Renamed = [(Windows11_22H2, "Focus")] },
        P("powersleep", "Power & sleep", Sys, ["power", "sleep", "screen timeout", "turn off display", "power mode", "power plan",
            "hibernate", "battery", "energy"]) with { Renamed = [(Windows11, "Power & battery")] },
        P("batterysaver", "Battery saver", Sys, ["battery", "energy saver", "low battery"]) with { NeedsBattery = true,
            Renamed = [(Windows11_24H2, "Energy saver")] },
        P("batterysaver-usagedetails", "Battery usage", Sys, ["battery", "battery by app", "power usage"]) with { NeedsBattery = true },
        P("energyrecommendations", "Energy recommendations", Sys, ["power saving", "eco", "reduce energy"], min: Windows11_22H2),
        P("storagesense", "Storage", Sys, ["disk space", "free up space", "drive space", "cleanup", "clean up", "temporary files",
            "temp files", "hard drive", "ssd", "disk usage"]),
        P("storagepolicies", "Storage Sense", Sys, ["automatic cleanup", "clean recycle bin", "clean downloads", "free up space"]),
        P("storagerecommendations", "Cleanup recommendations", Sys, ["free up space", "large files", "unused apps", "cleanup"],
            min: Windows11),
        P("disksandvolumes", "Disks & volumes", Sys, ["partition", "drive letter", "format drive", "volumes", "disk management",
            "rename drive"], min: Windows11),
        P("savelocations", "Default save locations", Sys, ["save location", "new apps drive", "where new content is saved",
            "install apps to"]) with { Renamed = [(Windows11, "Where new content is saved")] },
        P("tabletmode", "Tablet mode", Sys, ["tablet", "touch mode"], max: Windows11),
        P("multitasking", "Multitasking", Sys, ["snap", "snap windows", "snap layouts", "alt tab", "alt+tab", "virtual desktops",
            "timeline", "title bar shake", "aero shake"]),
        P("project", "Projecting to this PC", Sys, ["miracast", "wireless display", "cast to this pc", "screen mirroring"]),
        P("crossdevice", "Shared experiences", Sys, ["nearby sharing", "share across devices", "continue on pc"]) with
            { Renamed = [(Windows11, "Nearby sharing")] },
        P("clipboard", "Clipboard", Sys, ["clipboard history", "win+v", "sync clipboard", "paste history"]),
        P("remotedesktop", "Remote Desktop", Sys, ["rdp", "remote access", "remote connection", "mstsc"]),
        P("about", "About", Sys, ["pc name", "computer name", "rename pc", "rename this pc", "device name", "specs",
            "device specifications", "system info", "windows version", "winver", "build number", "processor", "cpu", "ram", "memory",
            "product id", "system"]),
        P("activation", "Activation", Upd, ["product key", "license", "activate windows", "edition"]) with { Area11 = Sys },
        P("troubleshoot", "Troubleshoot", Upd, ["troubleshooter", "fix problems", "repair"]) with { Area11 = Sys },
        P("recovery", "Recovery", Upd, ["reset this pc", "reset pc", "reinstall windows", "advanced startup", "uefi", "bios",
            "safe mode", "go back", "boot options"]) with { Area11 = Sys },
        P("developers", "For developers", Upd, ["developer mode", "dev mode", "sideload", "sudo", "dev drive", "show file extensions",
            "long paths"]) with { Area11 = Sys },

        // ---- Devices ----
        P("bluetooth", "Bluetooth & other devices", Dev, ["bluetooth", "pair", "pairing", "add device", "add a device", "headphones",
            "earbuds", "headset", "speaker", "keyboard", "mouse", "devices"]) with { Renamed = [(Windows11, "Devices")] },
        P("devices", "Bluetooth & devices", Dev, ["bluetooth", "devices", "pair", "add device"], min: Windows11),
        P("printers", "Printers & scanners", Dev, ["printer", "printers", "scanner", "print", "add printer", "default printer",
            "print queue"]),
        P("mousetouchpad", "Mouse", Dev, ["mouse speed", "pointer speed", "scroll", "scrolling", "wheel", "primary button",
            "left handed", "cursor speed", "mouse settings"]),
        P("devices-touchpad", "Touchpad", Dev, ["trackpad", "gestures", "tap to click", "precision touchpad"]),
        P("pen", "Pen & Windows Ink", Dev, ["pen", "stylus", "ink", "handwriting"]),
        P("typing", "Typing", Dev, ["autocorrect", "spell check", "spelling", "text suggestions", "touch keyboard", "typing settings"]) with
            { Area11 = Time },
        P("keyboard", "Advanced keyboard settings", Dev, ["keyboard", "input method", "default input method", "language bar",
            "switch input", "keyboard layout"]) with { Area11 = Time },
        P("autoplay", "AutoPlay", Dev, ["autorun", "usb drive", "removable drive", "memory card", "cd", "dvd"]),
        P("usb", "USB", Dev, ["usb notifications", "usb problems", "usb battery saver"]),
        P("camera", "Cameras", Dev, ["camera", "webcam", "camera settings", "connected cameras"], min: Windows11),
        P("mobile-devices", "Phone", SettingsArea.Phone, ["phone link", "your phone", "link phone", "android", "iphone",
            "mobile devices"]) with { Renamed = [(Windows11, "Mobile devices")], Area11 = Dev },

        // ---- Network & internet ----
        P("network-status", "Network status", Net, ["network", "internet", "connection", "connectivity", "network & internet",
            "network reset", "network settings"]) with { Renamed = [(Windows11, "Network & internet")] },
        P("network-wifi", "Wi-Fi", Net, ["wifi", "wi fi", "wireless", "wlan", "wireless network", "ssid"]),
        P("network-wifisettings", "Manage known networks", Net, ["forget network", "saved networks", "known networks",
            "wifi password", "wi-fi networks"]),
        P("network-ethernet", "Ethernet", Net, ["lan", "wired", "cable", "ip address", "dns", "metered connection"]),
        P("network-vpn", "VPN", Net, ["vpn connection", "virtual private network", "add vpn"]),
        P("network-proxy", "Proxy", Net, ["proxy server", "pac", "automatic proxy", "auto detect settings", "setup script"]),
        P("network-mobilehotspot", "Mobile hotspot", Net, ["hotspot", "tethering", "share internet", "share connection"]),
        P("network-airplanemode", "Airplane mode", Net, ["flight mode", "airplane", "radios", "wireless off"]),
        P("network-dialup", "Dial-up", Net, ["modem", "pppoe", "broadband connection"]),
        P("datausage", "Data usage", Net, ["bandwidth", "data limit", "metered", "network usage"]),
        P("network-advancedsettings", "Advanced network settings", Net, ["network adapters", "adapter", "reset network",
            "network reset", "hardware and connection properties"], min: Windows11),

        // ---- Personalization ----
        P("personalization-background", "Background", Pers, ["wallpaper", "desktop background", "slideshow", "desktop picture"]),
        P("colors", "Colors", Pers, ["dark mode", "dark", "dark theme", "light mode", "light", "accent color", "accent", "theme color",
            "transparency", "title bar color"]),
        P("lockscreen", "Lock screen", Pers, ["lock screen picture", "spotlight", "screen saver", "screensaver"]),
        P("themes", "Themes", Pers, ["theme", "desktop icons", "desktop icon settings", "cursor theme", "sound scheme"]),
        P("fonts", "Fonts", Pers, ["font", "install font", "typeface"]),
        P("personalization-start", "Start", Pers, ["start menu", "recently added", "most used", "pinned", "recommended"]),
        P("personalization-start-places", "Choose which folders appear on Start", Pers, ["start folders", "folders on start",
            "folders next to power button"]) with { Renamed = [(Windows11, "Folders")] },
        P("taskbar", "Taskbar", Pers, ["taskbar alignment", "system tray", "notification area", "tray icons", "hidden icons",
            "widgets", "task view", "auto hide", "autohide", "combine taskbar buttons", "search box"]),
        P("personalization-textinput", "Text input", Pers, ["touch keyboard theme", "emoji panel", "ime", "voice typing"],
            min: Windows11),
        P("personalization-lighting", "Dynamic Lighting", Pers, ["rgb", "lighting", "led", "keyboard lighting"], min: Windows11_22H2),

        // ---- Apps ----
        P("appsfeatures", "Apps & features", Apps, ["uninstall", "uninstall app", "uninstall program", "remove program",
            "remove app", "installed programs", "programs", "app list", "repair app", "reset app", "modify", "installed apps"]) with
            { Renamed = [(Windows11_22H2, "Installed apps")] },
        P("defaultapps", "Default apps", Apps, ["default browser", "default program", "default programs", "file associations",
            "file type", "open with", "protocol", "default mail"]),
        P("optionalfeatures", "Optional features", Apps, ["add a feature", "capabilities", "features on demand", "openssh", "rsat",
            "fonts on demand"]),
        P("appsforwebsites", "Apps for websites", Apps, ["open links in app", "web links"]),
        P("videoplayback", "Video playback", Apps, ["hdr video", "video", "streaming video"]),
        P("startupapps", "Startup apps", Apps, ["startup", "autostart", "auto start", "run at startup", "run at login", "launch at login",
            "boot"]),
        P("maps", "Offline maps", Apps, ["maps", "download maps", "map updates"]),

        // ---- Accounts ----
        P("yourinfo", "Your info", Acc, ["account", "account picture", "profile picture", "microsoft account", "your account"]),
        P("emailandaccounts", "Email & accounts", Acc, ["email", "mail accounts", "work account", "add account", "accounts used by apps"]),
        P("signinoptions", "Sign-in options", Acc, ["password", "change password", "pin", "windows hello", "fingerprint",
            "face recognition", "dynamic lock", "security key", "picture password", "login", "sign in"]),
        P("workplace", "Access work or school", Acc, ["work account", "school account", "azure ad", "entra", "domain", "join domain",
            "mdm", "intune", "enroll"]),
        P("otherusers", "Family & other users", Acc, ["add user", "other users", "new user", "local account", "guest", "kiosk",
            "assigned access"]) with { Renamed = [(Windows11, "Other users")] },
        P("family-group", "Family", Acc, ["family safety", "parental controls", "child account"], min: Windows11),
        P("sync", "Sync your settings", Acc, ["sync", "sync settings", "remember my preferences", "backup settings", "windows backup"]) with
            { Renamed = [(Windows11, "Windows backup")] },
        P("backup", "Backup", Upd, ["file history", "back up files", "backup files", "backup"], max: Windows11),

        // ---- Time & language ----
        P("dateandtime", "Date & time", Time, ["date", "time", "clock", "time zone", "timezone", "set time automatically",
            "sync time", "time sync", "ntp", "daylight saving"]),
        P("regionformatting", "Region", Time, ["country", "regional format", "date format", "time format", "number format",
            "locale", "first day of week", "currency"]),
        P("regionlanguage", "Language", Time, ["display language", "add language", "input language", "keyboard layout",
            "add keyboard", "language pack", "region & language"]) with { Renamed = [(Windows11, "Language & region")] },
        P("speech", "Speech", Time, ["voice", "speech recognition", "text to speech", "tts", "voices", "speech language"]),

        // ---- Gaming ----
        P("gaming-gamebar", "Game bar", Game, ["xbox game bar", "win+g", "xbox", "controller", "record clips"]) with
            { Renamed = [(Windows11, "Xbox Game Bar")] },
        P("gaming-gamedvr", "Captures", Game, ["screen recording", "game clips", "game dvr", "record", "captures folder"]),
        P("gaming-gamemode", "Game Mode", Game, ["gaming performance", "game mode", "gaming"]),

        // ---- Ease of Access / Accessibility ----
        P("easeofaccess-display", "Make text bigger", Ease, ["text size", "font size", "larger text", "bigger text",
            "make everything bigger", "accessibility display"]) with { Renamed = [(Windows11, "Text size")] },
        P("easeofaccess-visualeffects", "Visual effects", Ease, ["animation effects", "animations", "transparency effects",
            "always show scrollbars", "scrollbars", "dismiss notifications after"], min: Windows11),
        P("easeofaccess-mousepointer", "Cursor & pointer", Ease, ["cursor size", "pointer size", "pointer color", "bigger cursor",
            "mouse pointer"]) with { Renamed = [(Windows10_1903, "Mouse pointer"), (Windows11, "Mouse pointer and touch")] },
        P("easeofaccess-cursor", "Text cursor", Ease, ["caret", "text cursor indicator", "cursor thickness"], min: Windows10_1903),
        P("easeofaccess-magnifier", "Magnifier", Ease, ["zoom", "magnify", "screen zoom"]),
        P("easeofaccess-colorfilter", "Color filters", Ease, ["colorblind", "color blind", "grayscale", "greyscale", "invert colors"]),
        P("easeofaccess-highcontrast", "High contrast", Ease, ["contrast", "high contrast", "contrast themes"]) with
            { Renamed = [(Windows11, "Contrast themes")] },
        P("easeofaccess-narrator", "Narrator", Ease, ["screen reader", "read aloud", "narrator voice"]),
        P("easeofaccess-audio", "Audio", Ease, ["mono audio", "flash screen", "accessibility audio"]),
        P("easeofaccess-closedcaptioning", "Closed captions", Ease, ["captions", "subtitles", "live captions", "caption style"]) with
            { Renamed = [(Windows11, "Captions")] },
        P("easeofaccess-keyboard", "Keyboard", Ease, ["sticky keys", "filter keys", "toggle keys", "on-screen keyboard", "osk",
            "underline access keys", "print screen key"]),
        P("easeofaccess-mouse", "Mouse", Ease, ["mouse keys", "numeric keypad mouse", "keypad mouse"]),
        P("easeofaccess-hearingaids", "Hearing devices", Ease, ["hearing aids", "hearing aid"], min: Windows11_24H2),

        // ---- Search (Windows 10) / Privacy & security ----
        P("search-permissions", "Permissions & history", SettingsArea.Search, ["search permissions", "safe search", "safesearch",
            "cloud content search", "search history"], min: Windows10_1903) with { Renamed = [(Windows11, "Search permissions")], Area11 = Priv },
        P("cortana-windowssearch", "Searching Windows", SettingsArea.Search, ["search index", "indexer", "indexing",
            "enhanced search", "exclude folders from search"], min: Windows10_1903) with { Area11 = Priv },

        // ---- Privacy (the common pages) ----
        P("privacy", "Privacy", Priv, ["privacy settings", "permissions", "advertising id", "tailored experiences",
            "privacy general"]) with { Renamed = [(Windows11, "Privacy & security")] },
        P("privacy-webcam", "Camera", Priv, ["camera access", "camera permission", "webcam access", "webcam"]),
        P("privacy-microphone", "Microphone", Priv, ["mic", "mic access", "microphone access", "microphone permission"]),
        P("privacy-location", "Location", Priv, ["gps", "location services", "location access", "location history"]),
        P("privacy-notifications", "Notification access", Priv, ["notifications permission", "apps reading notifications"]),
        P("privacy-contacts", "Contacts", Priv, ["contacts access", "people"]),
        P("privacy-calendar", "Calendar", Priv, ["calendar access"]),
        P("privacy-broadfilesystemaccess", "File system", Priv, ["file access", "files access", "file permission", "files"]),
        P("privacy-feedback", "Diagnostics & feedback", Priv, ["telemetry", "diagnostic data", "feedback frequency",
            "diagnostics"]),
        P("privacy-activityhistory", "Activity history", Priv, ["timeline", "activity", "history"]),
        P("privacy-speech", "Speech", Priv, ["online speech recognition", "speech privacy"], min: Windows10_1903),
        P("privacy-speechtyping", "Speech, inking, & typing", Priv, ["inking", "typing personalization", "custom dictionary",
            "typing data"]) with { Renamed = [(Windows10_1903, "Inking & typing personalization")] },
        P("privacy-appdiagnostics", "App diagnostics", Priv, ["diagnostic info", "app diagnostic"]),
        P("privacy-backgroundapps", "Background apps", Priv, ["background", "run in background", "apps in background"],
            max: Windows11),
        P("privacy-voiceactivation", "Voice activation", Priv, ["voice assistant", "wake word", "hey cortana"], min: Windows10_1903),

        // ---- Update & Security / Windows Update ----
        P("windowsupdate", "Windows Update", Upd, ["update", "updates", "check for updates", "patch", "patches", "upgrade",
            "cumulative update", "wu"]),
        P("windowsupdate-history", "Update history", Upd, ["installed updates", "kb", "uninstall updates", "updates history"]),
        P("windowsupdate-options", "Advanced update options", Upd, ["advanced options", "update options",
            "other microsoft products", "metered updates", "pause updates"]),
        P("windowsupdate-activehours", "Active hours", Upd, ["restart hours", "no restart", "update restart"]),
        P("windowsupdate-optionalupdates", "Optional updates", Upd, ["driver updates", "drivers", "optional driver"],
            min: Windows10_2004),
        P("delivery-optimization", "Delivery Optimization", Upd, ["download bandwidth", "update bandwidth", "peer to peer",
            "p2p updates"]),
        P("windowsdefender", "Windows Security", Upd, ["defender", "antivirus", "anti virus", "virus", "malware", "virus scan",
            "firewall", "security"]) with { Area11 = Priv },
        P("findmydevice", "Find my device", Upd, ["lost device", "locate device", "find my pc"]) with { Area11 = Priv },
        P("deviceencryption", "Device encryption", Upd, ["bitlocker", "encryption", "encrypt drive"]) with { Area11 = Priv },

        // ---- Control Panel classics ----
        new("control", "Control Panel", Cpl, "control.exe", ["classic control panel", "cpl"]) { SystemFile = "control.exe", InStartMenu = true },
        C("ncpa", "Network Connections", Cpl, "ncpa.cpl", ["network adapters", "adapter settings", "change adapter options",
            "ipv4", "ipv6", "ip address", "static ip", "dns", "ethernet properties", "adapter"]),
        new("network-sharing", "Network and Sharing Center", Cpl, "control.exe", ["sharing", "advanced sharing settings",
            "network discovery", "file sharing", "printer sharing"])
            { Arguments = "/name Microsoft.NetworkAndSharingCenter", CplName = "Microsoft.NetworkAndSharingCenter", SystemFile = "control.exe" },
        C("mmsys", "Sound Control Panel", Cpl, "mmsys.cpl", ["playback devices", "recording devices", "sound devices",
            "sound scheme", "system sounds", "communications", "audio enhancements", "default device", "mmsys"])
            with { CplName = "Microsoft.Sound" },
        C("sysdm", "System Properties", Cpl, "sysdm.cpl", ["computer name", "rename computer", "domain", "workgroup",
            "system protection", "restore point", "system restore", "remote assistance", "sysdm"]) with { CplName = "Microsoft.System" },
        new("sysdm-advanced", "Advanced system settings", Cpl, "control.exe", ["performance", "page file", "pagefile",
            "virtual memory", "user profiles", "startup and recovery", "system properties advanced"])
            { Arguments = "sysdm.cpl,,3", CplName = "Microsoft.System", SystemFile = "sysdm.cpl" },
        C("performance", "Performance options", Cpl, "SystemPropertiesPerformance.exe", ["visual effects", "animations",
            "adjust for best performance", "best performance", "font smoothing", "cleartype", "processor scheduling"]),
        new("envvars", "Environment variables", Cpl, "rundll32.exe", ["path", "env", "environment", "user variables",
            "%path%", "set path", "edit path", "variables"]) { Arguments = "sysdm.cpl,EditEnvironmentVariables", SystemFile = "sysdm.cpl" },
        C("devmgmt", "Device Manager", Cpl, "devmgmt.msc", ["drivers", "driver", "hardware", "update driver", "unknown device",
            "devmgmt"]) with { CplName = "Microsoft.DeviceManager" },
        C("appwiz", "Programs and Features", Cpl, "appwiz.cpl", ["uninstall", "uninstall a program", "add or remove programs",
            "add remove programs", "installed programs", "appwiz"]) with { CplName = "Microsoft.ProgramsAndFeatures" },
        C("windowsfeatures", "Windows Features", Cpl, "OptionalFeatures.exe", ["turn windows features on or off", "hyper-v",
            "wsl", "windows subsystem for linux", ".net framework 3.5", "iis", "telnet", "sandbox", "windows sandbox"])
            with { Admin = true },
        new("credentials", "Credential Manager", Cpl, "control.exe", ["passwords", "saved passwords", "windows credentials",
            "web credentials", "vault", "credentials"])
            { Arguments = "/name Microsoft.CredentialManager", CplName = "Microsoft.CredentialManager", SystemFile = "control.exe" },
        C("powercfg", "Power Options", Cpl, "powercfg.cpl", ["power plan", "high performance", "balanced", "ultimate performance",
            "lid close", "power button", "sleep settings"]) with { CplName = "Microsoft.PowerOptions" },
        C("main", "Mouse Properties", Cpl, "main.cpl", ["pointer scheme", "cursor scheme", "double-click speed", "double click",
            "pointer trails", "mouse"]) with { CplName = "Microsoft.Mouse" },
        C("inetcpl", "Internet Options", Cpl, "inetcpl.cpl", ["proxy", "lan settings", "internet properties", "trusted sites",
            "security zones", "intranet", "certificates", "inetcpl"]) with { CplName = "Microsoft.InternetOptions" },
        C("intl", "Region (Control Panel)", Cpl, "intl.cpl", ["system locale", "non-unicode programs", "unicode", "utf-8",
            "date format", "regional settings", "copy settings", "welcome screen language"])
            with { CplName = "Microsoft.RegionAndLanguage" },
        C("timedate", "Date and Time (Control Panel)", Cpl, "timedate.cpl", ["additional clocks", "internet time", "time server",
            "time zone", "clock"]) with { CplName = "Microsoft.DateAndTime" },
        C("firewall", "Windows Defender Firewall", Cpl, "firewall.cpl", ["firewall", "allow an app through firewall", "ports",
            "firewall rules"]) with { CplName = "Microsoft.WindowsFirewall" },
        new("folderoptions", "File Explorer Options", Cpl, "control.exe", ["folder options", "show hidden files", "hidden files",
            "file extensions", "show extensions", "file name extensions", "navigation pane", "open file explorer to", "explorer"])
            { Arguments = "folders", CplName = "Microsoft.FolderOptions", SystemFile = "control.exe" },
        new("indexing", "Indexing Options", Cpl, "control.exe", ["search index", "rebuild index", "indexed locations", "indexer"])
            { Arguments = "/name Microsoft.IndexingOptions", CplName = "Microsoft.IndexingOptions", SystemFile = "control.exe" },
        new("useraccounts", "User Accounts", Cpl, "control.exe", ["user account control", "uac", "change account type",
            "account type"]) { Arguments = "/name Microsoft.UserAccounts", CplName = "Microsoft.UserAccounts", SystemFile = "control.exe" },
        new("desktopicons", "Desktop icon settings", Cpl, "rundll32.exe", ["desktop icons", "this pc on desktop", "computer icon",
            "recycle bin icon"]) { Arguments = "shell32.dll,Control_RunDLL desk.cpl,,0", CplName = "Microsoft.Personalization", SystemFile = "desk.cpl" },
        new("admintools", "Administrative Tools", Cpl, "control.exe", ["admin tools", "windows tools", "administrative tools"])
            { Arguments = "admintools", CplName = "Microsoft.AdministrativeTools", SystemFile = "control.exe",
              Renamed = [(Windows11, "Windows Tools")] },
        C("certmgr", "Manage user certificates", Cpl, "certmgr.msc", ["certificates", "certs", "personal certificates",
            "trusted root", "certmgr", "my certificates"]),

        // ---- Windows Tools (MMC consoles) ----
        C("services", "Services", Tools, "services.msc", ["windows services", "start service", "stop service", "services.msc"])
            with { InStartMenu = true },
        C("eventvwr", "Event Viewer", Tools, "eventvwr.msc", ["event log", "logs", "windows logs", "errors", "eventvwr"])
            with { InStartMenu = true },
        C("taskschd", "Task Scheduler", Tools, "taskschd.msc", ["scheduled tasks", "schedule task", "cron", "taskschd"])
            with { InStartMenu = true },
        C("compmgmt", "Computer Management", Tools, "compmgmt.msc", ["compmgmt", "management console", "shared folders"])
            with { InStartMenu = true },
        C("diskmgmt", "Disk Management", Tools, "diskmgmt.msc", ["partition", "partitions", "format drive", "drive letter",
            "volumes", "extend volume", "shrink volume", "initialize disk", "vhd", "diskmgmt"]) with { Admin = true },
        C("lusrmgr", "Local Users and Groups", Tools, "lusrmgr.msc", ["local users", "groups", "administrators group",
            "local accounts", "lusrmgr"]) with { Admin = true },
        C("gpedit", "Local Group Policy Editor", Tools, "gpedit.msc", ["group policy", "gpo", "policies", "gpedit"])
            with { Admin = true },
    ];

    /// <summary>A category's name on that build (Windows 10's or Windows 11's), as the subtitle shows it.</summary>
    public static string AreaName(SettingsArea area, int build)
    {
        bool w11 = build >= Windows11;
        return area switch
        {
            SettingsArea.System => "System",
            SettingsArea.Devices => w11 ? "Bluetooth & devices" : "Devices",
            SettingsArea.Phone => "Phone",
            SettingsArea.Network => w11 ? "Network & internet" : "Network & Internet",
            SettingsArea.Personalization => "Personalization",
            SettingsArea.Apps => "Apps",
            SettingsArea.Accounts => "Accounts",
            SettingsArea.Time => w11 ? "Time & language" : "Time & Language",
            SettingsArea.Gaming => "Gaming",
            SettingsArea.Accessibility => w11 ? "Accessibility" : "Ease of Access",
            SettingsArea.Search => "Search",
            SettingsArea.Privacy => w11 ? "Privacy & security" : "Privacy",
            SettingsArea.Update => w11 ? "Windows Update" : "Update & Security",
            SettingsArea.ControlPanel => "Control Panel",
            SettingsArea.Tools => w11 ? "Windows Tools" : "Administrative Tools",
            _ => "Settings",
        };
    }

    /// <summary>The category's glyph.</summary>
    public static string Glyph(SettingsArea area) => area switch
    {
        SettingsArea.System => "\uE7F8",          // DeviceLaptopNoPic
        SettingsArea.Devices => "\uE772",         // Devices
        SettingsArea.Phone => "\uE8EA",           // CellPhone
        SettingsArea.Network => "\uE774",         // Globe
        SettingsArea.Personalization => "\uE771", // Personalize
        SettingsArea.Apps => "\uE71D",            // AllApps
        SettingsArea.Accounts => "\uE77B",        // Contact
        SettingsArea.Time => "\uE775",            // TimeLanguage
        SettingsArea.Gaming => "\uE7FC",          // Game
        SettingsArea.Accessibility => "\uE776",   // EaseOfAccess
        SettingsArea.Search => "\uE721",          // Search
        SettingsArea.Privacy => "\uE72E",         // Lock
        SettingsArea.Update => "\uE895",          // Sync
        SettingsArea.ControlPanel => "\uE713",    // Settings
        SettingsArea.Tools => "\uE90F",           // Repair
        _ => "\uE713",
    };
}
