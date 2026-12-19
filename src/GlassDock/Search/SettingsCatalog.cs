namespace GlassDock;

/// <summary>Windows Settings pages the launcher can find, with names in every supported language.</summary>
internal static class SettingsCatalog
{
    internal sealed record Page(string Uri, string En, string Fr, string Es, string Pt, string De, string Keywords);

    public static readonly Page[] Pages =
    [
        new("ms-settings:display", "Display", "Affichage", "Pantalla", "Tela", "Anzeige", "screen resolution scale brightness monitor hdr bildschirm écran"),
        new("ms-settings:nightlight", "Night light", "Éclairage nocturne", "Luz nocturna", "Luz noturna", "Nachtmodus", "blue light"),
        new("ms-settings:sound", "Sound", "Son", "Sonido", "Som", "Sound", "audio speakers microphone volume ton lautsprecher"),
        new("ms-settings:notifications", "Notifications", "Notifications", "Notificaciones", "Notificações", "Benachrichtigungen", "focus do not disturb"),
        new("ms-settings:powersleep", "Power & sleep", "Alimentation et mise en veille", "Inicio/apagado y suspensión", "Energia e suspensão", "Netzbetrieb und Energiesparen", "battery energy"),
        new("ms-settings:batterysaver", "Battery", "Batterie", "Batería", "Bateria", "Akku", "battery saver"),
        new("ms-settings:storagesense", "Storage", "Stockage", "Almacenamiento", "Armazenamento", "Speicher", "disk space cleanup"),
        new("ms-settings:bluetooth", "Bluetooth & devices", "Bluetooth et appareils", "Bluetooth y dispositivos", "Bluetooth e dispositivos", "Bluetooth und Geräte", "headphones mouse keyboard pair"),
        new("ms-settings:printers", "Printers & scanners", "Imprimantes et scanners", "Impresoras y escáneres", "Impressoras e scanners", "Drucker und Scanner", "print"),
        new("ms-settings:mousetouchpad", "Mouse", "Souris", "Mouse", "Mouse", "Maus", "pointer cursor speed touchpad"),
        new("ms-settings:network-wifi", "Wi-Fi", "Wi-Fi", "Wi-Fi", "Wi-Fi", "WLAN", "wifi wireless internet network réseau red rede netzwerk"),
        new("ms-settings:network-ethernet", "Ethernet", "Ethernet", "Ethernet", "Ethernet", "Ethernet", "cable lan network"),
        new("ms-settings:network-vpn", "VPN", "VPN", "VPN", "VPN", "VPN", "proxy"),
        new("ms-settings:personalization-background", "Background", "Arrière-plan", "Fondo", "Tela de fundo", "Hintergrund", "wallpaper fond d'écran hintergrundbild"),
        new("ms-settings:colors", "Colours", "Couleurs", "Colores", "Cores", "Farben", "dark mode light mode accent theme thème"),
        new("ms-settings:themes", "Themes", "Thèmes", "Temas", "Temas", "Designs", "theme"),
        new("ms-settings:lockscreen", "Lock screen", "Écran de verrouillage", "Pantalla de bloqueo", "Tela de bloqueio", "Sperrbildschirm", ""),
        new("ms-settings:fonts", "Fonts", "Polices", "Fuentes", "Fontes", "Schriftarten", ""),
        new("ms-settings:appsfeatures", "Installed apps", "Applications installées", "Aplicaciones instaladas", "Aplicativos instalados", "Installierte Apps", "uninstall programs remove désinstaller deinstallieren"),
        new("ms-settings:defaultapps", "Default apps", "Applications par défaut", "Aplicaciones predeterminadas", "Aplicativos padrão", "Standard-Apps", "browser default"),
        new("ms-settings:startupapps", "Startup apps", "Applications de démarrage", "Aplicaciones de inicio", "Aplicativos de inicialização", "Autostart", "startup boot"),
        new("ms-settings:yourinfo", "Your account", "Votre compte", "Tu cuenta", "Sua conta", "Ihr Konto", "account profile picture"),
        new("ms-settings:signinoptions", "Sign-in options", "Options de connexion", "Opciones de inicio de sesión", "Opções de entrada", "Anmeldeoptionen", "password pin windows hello"),
        new("ms-settings:dateandtime", "Date & time", "Date et heure", "Fecha y hora", "Data e hora", "Datum und Uhrzeit", "clock time zone"),
        new("ms-settings:regionlanguage", "Language & region", "Langue et région", "Idioma y región", "Idioma e região", "Sprache und Region", "language keyboard"),
        new("ms-settings:gaming-gamemode", "Game Mode", "Mode Jeu", "Modo de juego", "Modo de jogo", "Spielmodus", "gaming games"),
        new("ms-settings:gaming-gamebar", "Game Bar", "Game Bar", "Game Bar", "Game Bar", "Game Bar", "xbox record"),
        new("ms-settings:easeofaccess", "Accessibility", "Accessibilité", "Accesibilidad", "Acessibilidade", "Barrierefreiheit", "narrator magnifier text size"),
        new("ms-settings:privacy", "Privacy & security", "Confidentialité et sécurité", "Privacidad y seguridad", "Privacidade e segurança", "Datenschutz und Sicherheit", "camera microphone location permissions"),
        new("ms-settings:windowsdefender", "Windows Security", "Sécurité Windows", "Seguridad de Windows", "Segurança do Windows", "Windows-Sicherheit", "antivirus defender firewall virus"),
        new("ms-settings:windowsupdate", "Windows Update", "Windows Update", "Windows Update", "Windows Update", "Windows Update", "update updates mise à jour actualización atualização aktualisierung"),
        new("ms-settings:about", "About this PC", "Informations système", "Acerca de", "Sobre", "Info", "system specs pc name ram processor"),
        new("ms-settings:clipboard", "Clipboard", "Presse-papiers", "Portapapeles", "Área de transferência", "Zwischenablage", "copy paste history"),
        new("ms-settings:multitasking", "Multitasking", "Multitâche", "Multitarea", "Multitarefas", "Multitasking", "snap windows virtual desktops"),
    ];

    public static string Name(Page p) => L.Current switch
    {
        "fr" => p.Fr,
        "es" => p.Es,
        "pt" => p.Pt,
        "de" => p.De,
        _ => p.En,
    };
}
