namespace Glar;

/// <summary>
/// Windows Settings pages and classic Windows tools the launcher can find, with names in
/// every supported language and the words people actually type ("gpu", "hz", "dns").
/// </summary>
internal static class SettingsCatalog
{
    internal sealed record Page(string Uri, string En, string Fr, string Es, string Pt, string De, string Keywords)
    {
        /// <summary>A classic tool (an .msc, .cpl or program) rather than a Settings page.</summary>
        public bool IsTool => !Uri.StartsWith("ms-settings:", StringComparison.Ordinal);
    }

    public static readonly Page[] Pages =
    [
        // ---------------------------------------------------------------- System
        new("ms-settings:display", "Display", "Affichage", "Pantalla", "Tela", "Anzeige", "screen resolution scale scaling brightness monitor hdr orientation multiple displays bildschirm auflösung skalierung écran résolution pantalla resolución tela resolução"),
        new("ms-settings:display-advancedgraphics", "Graphics", "Graphiques", "Gráficos", "Gráficos", "Grafik", "gpu graphics card video card nvidia amd radeon geforce intel arc hardware accelerated gpu scheduling high performance power saving per app gpu preference variable refresh rate auto hdr carte graphique tarjeta gráfica placa de vídeo grafikkarte"),
        new("ms-settings:display-advanced", "Advanced display", "Affichage avancé", "Pantalla avanzada", "Vídeo avançado", "Erweiterte Anzeige", "refresh rate hz fps 60hz 120hz 144hz 165hz 240hz monitor information bildwiederholrate bildwiederholfrequenz fréquence taux de rafraîchissement frecuencia taxa de atualização"),
        new("ms-settings:nightlight", "Night light", "Éclairage nocturne", "Luz nocturna", "Luz noturna", "Nachtmodus", "blue light filter warm eye strain schedule blaulicht lumière bleue luz azul"),
        new("ms-settings:sound", "Sound", "Son", "Sonido", "Som", "Sound", "audio speakers headphones microphone input output volume mono audio ton lautsprecher kopfhörer haut-parleurs altavoces auriculares alto-falantes fones"),
        new("ms-settings:sound-devices", "All sound devices", "Tous les périphériques audio", "Todos los dispositivos de sonido", "Todos os dispositivos de som", "Alle Audiogeräte", "audio devices disable speaker microphone properties"),
        new("ms-settings:apps-volume", "Volume mixer", "Mélangeur de volume", "Mezclador de volumen", "Mixer de volume", "Lautstärkemixer", "app volume per app audio output mixer lautstärke"),
        new("ms-settings:notifications", "Notifications", "Notifications", "Notificaciones", "Notificações", "Benachrichtigungen", "do not disturb focus toasts banners alerts nicht stören ne pas déranger no molestar não incomodar"),
        new("ms-settings:powersleep", "Power", "Alimentation", "Energía", "Energia", "Netzbetrieb", "power mode screen timeout sleep hibernate shutdown lid energy best performance energie energiesparen ruhezustand veille suspensión suspensão"),
        new("ms-settings:batterysaver", "Battery", "Batterie", "Batería", "Bateria", "Akku", "battery saver usage percentage energiesparmodus économiseur ahorro"),
        new("ms-settings:storagesense", "Storage", "Stockage", "Almacenamiento", "Armazenamento", "Speicher", "disk space drive ssd hdd storage sense temporary files cleanup free up space speicherplatz espace disque espacio"),
        new("ms-settings:multitasking", "Multitasking", "Multitâche", "Multitarea", "Multitarefas", "Multitasking", "snap windows layouts alt tab virtual desktops title bar shake fenster andocken ancrer"),
        new("ms-settings:clipboard", "Clipboard", "Presse-papiers", "Portapapeles", "Área de transferência", "Zwischenablage", "copy paste history win v sync"),
        new("ms-settings:project", "Projecting to this PC", "Projection sur ce PC", "Proyección en este equipo", "Projetando para este computador", "Projizieren auf diesen PC", "miracast wireless display cast"),
        new("ms-settings:remotedesktop", "Remote Desktop", "Bureau à distance", "Escritorio remoto", "Área de Trabalho Remota", "Remotedesktop", "rdp remote access mstsc"),
        new("ms-settings:troubleshoot", "Troubleshoot", "Résolution des problèmes", "Solucionar problemas", "Solução de problemas", "Problembehandlung", "fix problems repair troubleshooter"),
        new("ms-settings:recovery", "Recovery", "Récupération", "Recuperación", "Recuperação", "Wiederherstellung", "reset this pc reinstall factory reset advanced startup safe mode bios uefi zurücksetzen réinitialiser restablecer restaurar"),
        new("ms-settings:activation", "Activation", "Activation", "Activación", "Ativação", "Aktivierung", "product key license windows edition pro home lizenz licence licencia licença"),
        new("ms-settings:about", "About", "Informations système", "Acerca de", "Sobre", "Info", "system specs specifications pc name rename computer ram memory processor cpu device id windows version build info"),
        new("ms-settings:developers", "For developers", "Pour les développeurs", "Para programadores", "Para desenvolvedores", "Für Entwickler", "developer mode sudo dev drive file extensions hidden files terminal entwicklermodus"),

        // ---------------------------------------------------------------- Devices
        new("ms-settings:bluetooth", "Bluetooth & devices", "Bluetooth et appareils", "Bluetooth y dispositivos", "Bluetooth e dispositivos", "Bluetooth und Geräte", "bluetooth pair headphones earbuds airpods controller add device geräte appareils dispositivos"),
        new("ms-settings:printers", "Printers & scanners", "Imprimantes et scanners", "Impresoras y escáneres", "Impressoras e scanners", "Drucker und Scanner", "print printer scanner drucker imprimante impresora impressora"),
        new("ms-settings:mousetouchpad", "Mouse", "Souris", "Mouse", "Mouse", "Maus", "mouse pointer speed sensitivity scroll wheel lines primary button maus souris ratón"),
        new("ms-settings:devices-touchpad", "Touchpad", "Pavé tactile", "Panel táctil", "Touchpad", "Touchpad", "trackpad gestures tap scroll pavé tactile"),
        new("ms-settings:typing", "Typing", "Saisie", "Escritura", "Digitação", "Eingabe", "autocorrect spelling text suggestions touch keyboard rechtschreibung orthographe"),
        new("ms-settings:pen", "Pen & Windows Ink", "Stylet et Windows Ink", "Lápiz y Windows Ink", "Caneta e Windows Ink", "Stift und Windows Ink", "pen stylus ink handwriting stift stylet lápiz caneta"),
        new("ms-settings:autoplay", "AutoPlay", "Exécution automatique", "Reproducción automática", "Reprodução Automática", "Automatische Wiedergabe", "autoplay usb drive memory card"),
        new("ms-settings:usb", "USB", "USB", "USB", "USB", "USB", "usb notifications power"),
        new("ms-settings:camera", "Cameras", "Caméras", "Cámaras", "Câmeras", "Kameras", "camera webcam brightness contrast kamera caméra cámara câmera"),

        // ---------------------------------------------------------------- Network
        new("ms-settings:network-status", "Network & internet", "Réseau et Internet", "Red e Internet", "Rede e Internet", "Netzwerk und Internet", "network internet connection status netzwerk réseau red rede"),
        new("ms-settings:network-wifi", "Wi-Fi", "Wi-Fi", "Wi-Fi", "Wi-Fi", "WLAN", "wifi wlan wireless hotspot network known networks password random hardware addresses drahtlos sans fil inalámbrica sem fio"),
        new("ms-settings:network-ethernet", "Ethernet", "Ethernet", "Ethernet", "Ethernet", "Ethernet", "cable lan wired ip address dns metered kabel câble"),
        new("ms-settings:network-vpn", "VPN", "VPN", "VPN", "VPN", "VPN", "vpn virtual private network"),
        new("ms-settings:network-proxy", "Proxy", "Proxy", "Proxy", "Proxy", "Proxy", "proxy server pac script"),
        new("ms-settings:network-mobilehotspot", "Mobile hotspot", "Point d'accès sans fil mobile", "Zona con cobertura inalámbrica móvil", "Hotspot móvel", "Mobiler Hotspot", "hotspot share internet tethering teilen partager compartir"),
        new("ms-settings:network-airplanemode", "Airplane mode", "Mode Avion", "Modo avión", "Modo avião", "Flugzeugmodus", "airplane flight mode flugmodus avion avión avião"),
        new("ms-settings:network-advancedsettings", "Advanced network settings", "Paramètres réseau avancés", "Configuración de red avanzada", "Configurações de rede avançadas", "Erweiterte Netzwerkeinstellungen", "network adapter reset dns ip ipv4 ipv6 mac address data usage netzwerkadapter carte réseau adaptador"),
        new("ms-settings:datausage", "Data usage", "Consommation des données", "Uso de datos", "Uso de dados", "Datennutzung", "data limit bandwidth traffic datenvolumen"),

        // ---------------------------------------------------------------- Personalisation
        new("ms-settings:personalization-background", "Background", "Arrière-plan", "Fondo", "Tela de fundo", "Hintergrund", "wallpaper desktop picture slideshow spotlight hintergrundbild fond d'écran fondo de pantalla papel de parede"),
        new("ms-settings:colors", "Colours", "Couleurs", "Colores", "Cores", "Farben", "dark mode light mode accent colour color transparency effects dunkelmodus mode sombre modo oscuro modo escuro"),
        new("ms-settings:themes", "Themes", "Thèmes", "Temas", "Temas", "Designs", "theme desktop icons cursor sounds design thème"),
        new("ms-settings:lockscreen", "Lock screen", "Écran de verrouillage", "Pantalla de bloqueo", "Tela de bloqueio", "Sperrbildschirm", "lock screen picture status screen saver bildschirmschoner économiseur"),
        new("ms-settings:fonts", "Fonts", "Polices", "Fuentes", "Fontes", "Schriftarten", "font typeface install fonts schrift police fuente fonte"),
        new("ms-settings:personalization-start", "Start", "Démarrer", "Inicio", "Iniciar", "Start", "start menu pinned recommended folders startmenü menu démarrer menú inicio"),
        new("ms-settings:taskbar", "Taskbar", "Barre des tâches", "Barra de tareas", "Barra de tarefas", "Taskleiste", "taskbar alignment system tray icons hide widgets search taskleiste"),

        // ---------------------------------------------------------------- Apps
        new("ms-settings:appsfeatures", "Installed apps", "Applications installées", "Aplicaciones instaladas", "Aplicativos instalados", "Installierte Apps", "uninstall remove programs apps software repair reset désinstaller deinstallieren desinstalar"),
        new("ms-settings:defaultapps", "Default apps", "Applications par défaut", "Aplicaciones predeterminadas", "Aplicativos padrão", "Standard-Apps", "default browser file type open with pdf mail standardbrowser navigateur par défaut navegador predeterminado"),
        new("ms-settings:startupapps", "Startup apps", "Applications de démarrage", "Aplicaciones de arranque", "Aplicativos de inicialização", "Autostart", "startup boot launch at login autostart démarrage inicio"),
        new("ms-settings:optionalfeatures", "Optional features", "Fonctionnalités facultatives", "Características opcionales", "Recursos opcionais", "Optionale Features", "optional features wsl hyper-v sandbox .net features add"),
        new("ms-settings:videoplayback", "Video playback", "Lecture vidéo", "Reproducción de vídeo", "Reprodução de vídeo", "Videowiedergabe", "video hdr streaming playback"),

        // ---------------------------------------------------------------- Accounts
        new("ms-settings:yourinfo", "Your info", "Vos informations", "Tu información", "Suas informações", "Ihre Infos", "account profile picture microsoft account local account konto compte cuenta conta"),
        new("ms-settings:signinoptions", "Sign-in options", "Options de connexion", "Opciones de inicio de sesión", "Opções de entrada", "Anmeldeoptionen", "password pin windows hello face fingerprint dynamic lock passwort mot de passe contraseña senha"),
        new("ms-settings:emailandaccounts", "Email & accounts", "E-mail et comptes", "Correo electrónico y cuentas", "Email e contas", "E-Mail und Konten", "email mail accounts outlook"),
        new("ms-settings:otherusers", "Other users", "Autres utilisateurs", "Otros usuarios", "Outros usuários", "Andere Benutzer", "add user family guest kiosk benutzer hinzufügen utilisateur usuario"),
        new("ms-settings:backup", "Windows Backup", "Sauvegarde Windows", "Copia de seguridad de Windows", "Backup do Windows", "Windows-Sicherung", "backup onedrive sync restore sicherung sauvegarde copia"),

        // ---------------------------------------------------------------- Time & language
        new("ms-settings:dateandtime", "Date & time", "Date et heure", "Fecha y hora", "Data e hora", "Datum und Uhrzeit", "clock time zone sync time daylight saving uhr zeitzone horloge fuseau reloj zona horaria relógio fuso"),
        new("ms-settings:regionlanguage", "Language & region", "Langue et région", "Idioma y región", "Idioma e região", "Sprache und Region", "language display language keyboard layout input region format sprache tastatur langue clavier idioma teclado"),
        new("ms-settings:speech", "Speech", "Voix", "Voz", "Fala", "Spracherkennung", "voice speech recognition text to speech microphone"),

        // ---------------------------------------------------------------- Gaming
        new("ms-settings:gaming-gamemode", "Game Mode", "Mode Jeu", "Modo de juego", "Modo de Jogo", "Spielmodus", "gaming games performance fps"),
        new("ms-settings:gaming-gamebar", "Game Bar", "Game Bar", "Game Bar", "Game Bar", "Game Bar", "xbox game bar controller overlay win g"),
        new("ms-settings:gaming-gamedvr", "Captures", "Captures", "Capturas", "Capturas", "Aufnahmen", "record screen recording clips screenshot game dvr aufnehmen enregistrer grabar gravar"),

        // ---------------------------------------------------------------- Accessibility
        new("ms-settings:easeofaccess-display", "Text size", "Taille du texte", "Tamaño del texto", "Tamanho do texto", "Textgröße", "text size font size bigger text accessibility schriftgröße taille police"),
        new("ms-settings:easeofaccess-mousepointer", "Mouse pointer and touch", "Pointeur de souris et interaction tactile", "Puntero del mouse y función táctil", "Ponteiro do mouse e toque", "Mauszeiger und Toucheingabe", "cursor size colour pointer mauszeiger curseur cursor"),
        new("ms-settings:easeofaccess-colorfilter", "Colour filters", "Filtres de couleur", "Filtros de color", "Filtros de cor", "Farbfilter", "color blind colorblind grayscale invert farbenblind daltonien daltonismo"),
        new("ms-settings:easeofaccess-highcontrast", "Contrast themes", "Thèmes de contraste", "Temas de contraste", "Temas de contraste", "Kontrastdesigns", "high contrast kontrast"),
        new("ms-settings:easeofaccess-narrator", "Narrator", "Narrateur", "Narrador", "Narrador", "Sprachausgabe", "screen reader narrator voice"),
        new("ms-settings:easeofaccess-magnifier", "Magnifier", "Loupe", "Lupa", "Lupa", "Bildschirmlupe", "zoom magnify lupe"),
        new("ms-settings:easeofaccess-keyboard", "Keyboard (accessibility)", "Clavier (accessibilité)", "Teclado (accesibilidad)", "Teclado (acessibilidade)", "Tastatur (Barrierefreiheit)", "sticky keys filter keys on-screen keyboard print screen snipping einrabtasten touches rémanentes"),
        new("ms-settings:easeofaccess-closedcaptioning", "Captions", "Sous-titres", "Subtítulos", "Legendas", "Untertitel", "subtitles live captions"),
        new("ms-settings:easeofaccess", "Accessibility", "Accessibilité", "Accesibilidad", "Acessibilidade", "Barrierefreiheit", "ease of access accessibility visual effects animations"),

        // ---------------------------------------------------------------- Privacy & security
        new("ms-settings:privacy", "Privacy & security", "Confidentialité et sécurité", "Privacidad y seguridad", "Privacidade e segurança", "Datenschutz und Sicherheit", "privacy permissions diagnostics telemetry tracking datenschutz confidentialité privacidad privacidade"),
        new("ms-settings:windowsdefender", "Windows Security", "Sécurité Windows", "Seguridad de Windows", "Segurança do Windows", "Windows-Sicherheit", "antivirus defender virus scan malware protection firewall sicherheit sécurité seguridad segurança"),
        new("ms-settings:privacy-location", "Location", "Localisation", "Ubicación", "Localização", "Standort", "location gps standort position ubicación"),
        new("ms-settings:privacy-webcam", "Camera permissions", "Autorisations de la caméra", "Permisos de la cámara", "Permissões da câmera", "Kameraberechtigungen", "camera access webcam permission apps"),
        new("ms-settings:privacy-microphone", "Microphone permissions", "Autorisations du microphone", "Permisos del micrófono", "Permissões do microfone", "Mikrofonberechtigungen", "microphone access mic permission apps mikrofon micro micrófono microfone"),
        new("ms-settings:findmydevice", "Find my device", "Localiser mon appareil", "Encontrar mi dispositivo", "Localizar meu dispositivo", "Mein Gerät suchen", "lost stolen find"),

        // ---------------------------------------------------------------- Windows Update
        new("ms-settings:windowsupdate", "Windows Update", "Windows Update", "Windows Update", "Windows Update", "Windows Update", "update updates check for updates upgrade patch mise à jour actualización atualização aktualisierung"),
        new("ms-settings:windowsupdate-history", "Update history", "Historique des mises à jour", "Historial de actualizaciones", "Histórico de atualizações", "Updateverlauf", "installed updates uninstall updates"),
        new("ms-settings:windowsupdate-options", "Advanced options (Windows Update)", "Options avancées (Windows Update)", "Opciones avanzadas (Windows Update)", "Opções avançadas (Windows Update)", "Erweiterte Optionen (Windows Update)", "active hours optional updates driver updates delivery optimization"),
        new("ms-settings:windowsinsider", "Windows Insider Program", "Programme Windows Insider", "Programa Windows Insider", "Programa Windows Insider", "Windows-Insider-Programm", "insider preview beta dev canary"),

        // ---------------------------------------------------------------- Classic tools
        new("devmgmt.msc", "Device Manager", "Gestionnaire de périphériques", "Administrador de dispositivos", "Gerenciador de Dispositivos", "Geräte-Manager", "drivers driver update gpu graphics card hardware devices treiber pilotes controladores driver"),
        new("dxdiag", "DirectX Diagnostic Tool", "Outil de diagnostic DirectX", "Herramienta de diagnóstico de DirectX", "Ferramenta de Diagnóstico do DirectX", "DirectX-Diagnoseprogramm", "gpu graphics card vram directx driver version specs dxdiag grafikkarte"),
        new("msinfo32", "System Information", "Informations système", "Información del sistema", "Informações do Sistema", "Systeminformationen", "specs hardware bios uefi motherboard mainboard gpu ram cpu components msinfo"),
        new("diskmgmt.msc", "Disk Management", "Gestion des disques", "Administración de discos", "Gerenciamento de Disco", "Datenträgerverwaltung", "partition format drive letter disk ssd hdd volume festplatte partitionieren"),
        new("services.msc", "Services", "Services", "Servicios", "Serviços", "Dienste", "services background service start stop"),
        new("eventvwr.msc", "Event Viewer", "Observateur d'événements", "Visor de eventos", "Visualizador de Eventos", "Ereignisanzeige", "logs errors crash event log fehler"),
        new("taskschd.msc", "Task Scheduler", "Planificateur de tâches", "Programador de tareas", "Agendador de Tarefas", "Aufgabenplanung", "scheduled tasks schedule"),
        new("compmgmt.msc", "Computer Management", "Gestion de l'ordinateur", "Administración de equipos", "Gerenciamento do Computador", "Computerverwaltung", "management users groups shares"),
        new("cmd", "Command Prompt", "Invite de commandes", "Símbolo del sistema", "Prompt de Comando", "Eingabeaufforderung", "cmd command line prompt console terminal shell dos konsole kommandozeile"),
        new("powershell", "Windows PowerShell", "Windows PowerShell", "Windows PowerShell", "Windows PowerShell", "Windows PowerShell", "powershell command line console terminal shell konsole"),
        new("regedit", "Registry Editor", "Éditeur du Registre", "Editor del Registro", "Editor do Registro", "Registrierungs-Editor", "regedit registry registre registro registrierung"),
        new("taskmgr", "Task Manager", "Gestionnaire des tâches", "Administrador de tareas", "Gerenciador de Tarefas", "Task-Manager", "taskmgr processes end task startup performance prozesse"),
        new("resmon", "Resource Monitor", "Moniteur de ressources", "Monitor de recursos", "Monitor de Recursos", "Ressourcenmonitor", "cpu memory disk network usage processes"),
        new("control", "Control Panel", "Panneau de configuration", "Panel de control", "Painel de Controle", "Systemsteuerung", "control panel classic"),
        new("shell:::{D20EA4E1-3957-11d2-A40B-0C5020524153}", "Windows Tools", "Outils Windows", "Herramientas de Windows", "Ferramentas do Windows", "Windows-Tools", "administrative tools admin"),
        new("ncpa.cpl", "Network Connections", "Connexions réseau", "Conexiones de red", "Conexões de Rede", "Netzwerkverbindungen", "network adapter adapters ethernet wifi ip dns ipv4 static ip netzwerkadapter"),
        new("mmsys.cpl", "Sound (Control Panel)", "Son (Panneau de configuration)", "Sonido (Panel de control)", "Som (Painel de Controle)", "Sound (Systemsteuerung)", "playback recording devices sample rate exclusive mode sounds communications"),
        new("appwiz.cpl", "Programs and Features", "Programmes et fonctionnalités", "Programas y características", "Programas e Recursos", "Programme und Features", "uninstall programs remove software"),
        new("sysdm.cpl", "System Properties", "Propriétés système", "Propiedades del sistema", "Propriedades do Sistema", "Systemeigenschaften", "environment variables path computer name domain virtual memory pagefile performance options system protection umgebungsvariablen variables d'environnement variables de entorno variáveis de ambiente"),
        new("powercfg.cpl", "Power Options", "Options d'alimentation", "Opciones de energía", "Opções de Energia", "Energieoptionen", "power plan high performance ultimate performance balanced energiesparplan"),
        new("main.cpl", "Mouse Properties", "Propriétés de la souris", "Propiedades del mouse", "Propriedades do Mouse", "Eigenschaften von Maus", "pointer acceleration enhance pointer precision double click speed dpi mausbeschleunigung"),
        new("inetcpl.cpl", "Internet Options", "Options Internet", "Opciones de Internet", "Opções da Internet", "Internetoptionen", "internet proxy certificates"),
        new("firewall.cpl", "Windows Defender Firewall", "Pare-feu Windows Defender", "Firewall de Windows Defender", "Firewall do Windows Defender", "Windows Defender Firewall", "firewall ports allow app block"),
        new("shell:::{1206F5F1-0569-412C-8FEC-3204630DFB70}", "Credential Manager", "Gestionnaire d'identification", "Administrador de credenciales", "Gerenciador de Credenciais", "Anmeldeinformationsverwaltung", "saved passwords credentials windows credentials"),
        new("netplwiz", "User Accounts", "Comptes d'utilisateurs", "Cuentas de usuario", "Contas de Usuário", "Benutzerkonten", "users auto login automatic sign in"),
        new("cleanmgr", "Disk Cleanup", "Nettoyage de disque", "Liberador de espacio en disco", "Limpeza de Disco", "Datenträgerbereinigung", "clean temp files free space cleanup"),
        new("dfrgui", "Defragment and Optimise Drives", "Défragmenter et optimiser les lecteurs", "Desfragmentar y optimizar unidades", "Desfragmentar e Otimizar Unidades", "Laufwerke defragmentieren und optimieren", "defrag defragment ssd trim optimise optimize"),
        new("msconfig", "System Configuration", "Configuration du système", "Configuración del sistema", "Configuração do Sistema", "Systemkonfiguration", "boot safe mode msconfig startup services"),
        new("rstrui", "System Restore", "Restauration du système", "Restaurar sistema", "Restauração do Sistema", "Systemwiederherstellung", "restore point rollback wiederherstellungspunkt point de restauration"),
        new("colorcpl", "Colour Management", "Gestion des couleurs", "Administración del color", "Gerenciamento de Cores", "Farbverwaltung", "icc profile calibration monitor color profile"),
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
