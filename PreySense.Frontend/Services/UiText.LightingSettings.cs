namespace PreySense.Frontend.Services;

internal static partial class UiText
{
    private static void AddLightingSettings()
    {
        Chinese["Fan Settings"] = "风扇设置";
        Chinese["Fan RPM Calibration"] = "风扇转速校准";
        Chinese["Calibrate"] = "校准";
        Hindi["Fan Settings"] = "पंखे की सेटिंग्स";
        Hindi["Fan RPM Calibration"] = "पंखे की RPM कैलिब्रेशन";
        Hindi["Calibrate"] = "कैलिब्रेट करें";
        Spanish["Fan Settings"] = "Ajustes de ventiladores";
        Spanish["Fan RPM Calibration"] = "Calibración de RPM";
        Spanish["Calibrate"] = "Calibrar";
        French["Fan Settings"] = "Paramètres des ventilateurs";
        French["Fan RPM Calibration"] = "Étalonnage des RPM";
        French["Calibrate"] = "Étalonner";
        Turkish["Fan Settings"] = "Fan Ayarları";
        Turkish["Fan RPM Calibration"] = "Fan RPM Kalibrasyonu";
        Turkish["Calibrate"] = "Kalibre Et";
        Chinese["Effect"] = "效果";
        Hindi["Effect"] = "प्रभाव";
        Spanish["Effect"] = "Efecto";
        French["Effect"] = "Effet";
        Turkish["Effect"] = "Efekt";
        Chinese["Lighting Settings"] = "灯光模式设置";
        Chinese["Mode Colors"] = "模式颜色";
        Hindi["Lighting Settings"] = "लाइटिंग मोड सेटिंग्स";
        Hindi["Mode Colors"] = "मोड के रंग";
        Spanish["Lighting Settings"] = "Ajustes del modo de iluminación";
        Spanish["Mode Colors"] = "Colores de modo";
        French["Lighting Settings"] = "Paramètres du mode d’éclairage";
        French["Mode Colors"] = "Couleurs des modes";
        Turkish["Lighting Settings"] = "Aydınlatma Modu Ayarları";
        Turkish["Mode Colors"] = "Mod Renkleri";

        void AddAll(string key, string zh, string hi, string es, string fr, string tr)
        {
            Chinese[key] = zh;
            Hindi[key] = hi;
            Spanish[key] = es;
            French[key] = fr;
            Turkish[key] = tr;
        }

        AddAll("Live battery charge/discharge wattage and power status.",
            "实时电池充放电功率和电源状态。",
            "लाइव बैटरी चार्ज/डिस्चार्ज वाट और पावर स्थिति।",
            "Potencia de carga/descarga de batería y estado de energía en vivo.",
            "Puissance de charge/décharge de la batterie et état d’alimentation en direct.",
            "Anlık batarya şarj/deşarj gücü ve güç durumu.");
        AddAll("Hardware Diagnostics",
            "硬件诊断", "हार्डवेयर डायग्नोस्टिक्स", "Diagnóstico de hardware", "Diagnostics matériels", "Donanım Tanılama");
        AddAll("View and export a sanitized report of EC modes, MUX capabilities, CPU registers, and battery telemetry.",
            "查看并导出经过脱敏处理的 EC 模式、MUX 能力、CPU 寄存器和电池遥测报告。",
            "EC मोड, MUX क्षमता, CPU रजिस्टर और बैटरी टेलीमेट्री की सुरक्षित रिपोर्ट देखें और निर्यात करें।",
            "Ver y exportar un informe anonimizado de modos EC, capacidades MUX, registros CPU y telemetría de batería.",
            "Afficher et exporter un rapport anonymisé des modes EC, capacités MUX, registres CPU et télémétrie batterie.",
            "EC modları, MUX yetenekleri, CPU kayıtları ve batarya telemetrisinin anonim raporunu görüntüleyin ve dışa aktarın.");
        AddAll("LCD Overdrive",
            "LCD 响应加速", "LCD ओवरड्राइव", "LCD Overdrive", "Overdrive LCD", "LCD Overdrive");
        AddAll("Reduce internal LCD panel pixel response time for sharper motion on supported Acer displays.",
            "在支持的宏碁屏幕上缩短内置 LCD 面板像素响应时间以获得更清晰的动态画面。",
            "समर्थित Acer डिस्प्ले पर स्पष्ट मोशन के लिए आंतरिक LCD पैनल पिक्सेल रिस्पॉन्स समय कम करें।",
            "Reduce el tiempo de respuesta de píxeles del panel LCD interno en pantallas Acer compatibles.",
            "Réduit le temps de réponse des pixels de la dalle LCD interne sur les écrans Acer compatibles.",
            "Desteklenen Acer ekranlarda daha net hareket için dahili LCD panel piksel tepki süresini azaltır.");
        AddAll("Scan",
            "扫描", "स्कैन", "Escanear", "Analyser", "Tara");
        AddAll("Auto-scan installed Steam, Epic Games, GOG, and Xbox games.",
            "自动扫描已安装的 Steam、Epic Games、GOG 和 Xbox 游戏。",
            "इंस्टॉल किए गए Steam, Epic Games, GOG और Xbox गेम्स को ऑटो-स्कैन करें।",
            "Escanear automáticamente juegos instalados de Steam, Epic Games, GOG y Xbox.",
            "Analyser automatiquement les jeux installés depuis Steam, Epic Games, GOG et Xbox.",
            "Yüklü Steam, Epic Games, GOG ve Xbox oyunlarını otomatik tara.");
        AddAll("Personal info and paths are automatically redacted.",
            "个人信息和路径已自动脱敏处理。",
            "व्यक्तिगत जानकारी और पथ स्वचालित रूप से हटा दिए जाते हैं।",
            "La información personal y las rutas se ocultan automáticamente.",
            "Les informations personnelles et les chemins sont automatiquement masqués.",
            "Kişisel bilgiler ve dosya yolları otomatik olarak gizlenir.");
        AddAll("Refresh",
            "刷新", "रीफ़्रेश", "Actualizar", "Actualiser", "Yenile");
        AddAll("Copy",
            "复制", "कॉपी", "Copiar", "Copier", "Kopyala");
        AddAll("Export",
            "导出", "निर्यात", "Exportar", "Exporter", "Dışa Aktar");
    }
}
