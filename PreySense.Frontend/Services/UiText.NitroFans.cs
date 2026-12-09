using System.Collections.Generic;

namespace PreySense.Frontend.Services;

internal static partial class UiText
{
    private static void AddNitroFanControls()
    {
        AddNitroFanEntries(
            Chinese,
            idleStopHyst: "待机停转滞后",
            idleStopHystTip: "低于首个生效曲线点时，回到静音待机或 0 RPM 所需的独立降温幅度（°C；0 = 继承温度滞后）。",
            allowZeroRpm: "允许 0 RPM 静音待机",
            allowZeroRpmTip: "当校准确认手动 0% 可停转风扇时，在低温待机（CPU < 55°C，GPU < 48°C）启用真正的 0 RPM 停转。",
            curveTip: "实线 = 自定义曲线；虚线 = 原厂 EC 参考曲线。拖动节点调整；双击添加，右键删除。",
            zeroFanStop: "0 RPM -> 停转 (0 RPM)",
            zeroCapable: "支持 0 RPM",
            directEcTitle: "直连 EC 80 级风扇控制",
            directEcSmoothTitle: "直连 EC 平滑风扇控制",
            directEcStepsTitle: "直连 EC {0} 级风扇控制",
            directEcTip: "在已验证的 Compal EC 笔记本上绕过 WMI 10% 粗档与 3000 RPM 跳变区，使用平滑多级 PWM 控制并带自动高温/退出安全恢复。",
            directEcZeroStop: "0 RPM -> 直连 EC 停转 (0/79)",
            directEcZeroStopFmt: "0 RPM -> 直连 EC 停转 (0/{0})",
            directEcActiveFmt: "直连 EC {0} 级已启用",
            calibrateAutoTip: "自动验证本机最佳风扇控制方案（Compal 直连 EC PWM 或 WMI）并校准真实转速响应，无需额外操作。",
            directEcTestBtn: "直连 EC 测试",
            directEcTestTip: "运行约 11 秒温和直连 EC 安全验证（低速 -> 0 RPM -> 自动恢复；绝不拉满转速）。",
            acousticBalanceTitle: "声学风扇平衡（交叉散热）",
            acousticBalanceTip: "非对称提升较慢风扇转速以辅助共享热管散热，并柔和降低峰值风扇转速以减少噪音，保持 200 RPM 防拍频差并在高温时解除降速（CPU ≥ 88°C / GPU ≥ 82°C）。",
            idleBehaviorTitle: "待机风扇行为",
            idleBehaviorTip: "选择曲线目标为 0 RPM 时风扇的行为：真正的 0 RPM 停转（支持时）、静音 EC 自动或最低手动转速。",
            idleOptZero: "0 RPM（停转）",
            idleOptAuto: "静音 EC 自动",
            idleOptMinManual: "最低手动转速",
            advDiagHeader: "高级与诊断");

        AddNitroFanEntries(
            Hindi,
            idleStopHyst: "आइडल स्टॉप हिस्टैरिसिस",
            idleStopHystTip: "साइलेंट आइडल या 0 RPM पर लौटने से पहले पहले सक्रिय कर्व बिंदु से नीचे अलग तापमान गिरावट (°C; 0 = हिस्टैरिसिस उपयोग करें)।",
            allowZeroRpm: "0 RPM साइलेंट आइडल अनुमति दें",
            allowZeroRpmTip: "जब कैलिब्रेशन पुष्टि करे कि मैनुअल 0% पंखे रोकता है, तो ठंडे आइडल (CPU < 55°C, GPU < 48°C) में वास्तविक 0 RPM सक्षम करें।",
            curveTip: "ठोस रेखा = आपका कस्टम कर्व; डैश रेखा = फ़ैक्टरी EC संदर्भ। बिंदु खींचें; जोड़ने के लिए डबल-क्लिक, हटाने के लिए राइट-क्लिक करें।",
            zeroFanStop: "0 RPM -> पंखा बंद (0 RPM)",
            zeroCapable: "0 RPM समर्थित",
            directEcTitle: "डायरेक्ट EC 80-स्टेप फैन नियंत्रण",
            directEcSmoothTitle: "डायरेक्ट EC स्मूथ फैन नियंत्रण",
            directEcStepsTitle: "डायरेक्ट EC {0}-स्टेप फैन नियंत्रण",
            directEcTip: "सत्यापित Compal EC लैपटॉप पर मोटे WMI 10% गियर और 3000 RPM किक-ज़ोन को बायपास कर सुगम PWM नियंत्रण व स्वचालित थर्मल/एग्ज़िट सुरक्षा बहाली।",
            directEcZeroStop: "0 RPM -> डायरेक्ट-EC पंखा बंद (0/79)",
            directEcZeroStopFmt: "0 RPM -> डायरेक्ट-EC पंखा बंद (0/{0})",
            directEcActiveFmt: "डायरेक्ट-EC {0}-स्टेप सक्रिय",
            calibrateAutoTip: "अपने लैपटॉप का सर्वोत्तम समर्थित फैन नियंत्रण (Compal Direct-EC PWM या WMI) स्वतः सत्यापित व कैलिब्रेट करें — किसी अतिरिक्त चरण की आवश्यकता नहीं।",
            directEcTestBtn: "डायरेक्ट-EC परीक्षण",
            directEcTestTip: "सौम्य 11-सेकंड डायरेक्ट-EC सत्यापन चलाएँ (लो स्पीड -> 0 RPM -> ऑटो बहाली; कभी मैक्स नहीं चलाता)।",
            acousticBalanceTitle: "ध्वनिक फैन संतुलन (क्रॉस-कूलिंग)",
            acousticBalanceTip: "साझा हीटपाइप पर कूलिंग में सहायता हेतु धीमे पंखे को बढ़ाता है और कम शोर हेतु शीर्ष RPM को हल्का कम करता है; 200 RPM अंतर व उच्च तापमान सुरक्षा (CPU ≥ 88°C / GPU ≥ 82°C) बनाए रखता है।",
            idleBehaviorTitle: "आइडल फैन व्यवहार",
            idleBehaviorTip: "कर्व 0 RPM लक्षित होने पर पंखे का व्यवहार चुनें: वास्तविक 0 RPM स्टॉप (समर्थित होने पर), साइलेंट EC ऑटो, या न्यूनतम मैनुअल RPM।",
            idleOptZero: "0 RPM (फैन बंद)",
            idleOptAuto: "साइलेंट EC ऑटो",
            idleOptMinManual: "न्यूनतम मैनुअल RPM",
            advDiagHeader: "उन्नत और निदान");

        AddNitroFanEntries(
            Spanish,
            idleStopHyst: "Histéresis de parada en reposo",
            idleStopHystTip: "Descenso de temperatura independiente (°C) por debajo del primer punto activo antes de volver al reposo silencioso o 0 RPM (0 = usar Histéresis).",
            allowZeroRpm: "Permitir reposo silencioso a 0 RPM",
            allowZeroRpmTip: "Activa parada real a 0 RPM en reposo frío (CPU < 55°C, GPU < 48°C) si la calibración confirmó que Manual 0% detiene los ventiladores.",
            curveTip: "Línea sólida = tu curva personalizada; línea discontinua = referencia EC de fábrica. Arrastra puntos; doble clic añade, clic derecho elimina.",
            zeroFanStop: "0 RPM -> Parada de ventilador (0 RPM)",
            zeroCapable: "Compatible con 0 RPM",
            directEcTitle: "Control directo EC de 80 pasos",
            directEcSmoothTitle: "Control directo EC fluido",
            directEcStepsTitle: "Control directo EC de {0} pasos",
            directEcTip: "Evita los saltos WMI del 10% y la zona de 3000 RPM en portátiles Compal EC verificados con PWM fluido y restauración automática por temperatura/salida.",
            directEcZeroStop: "0 RPM -> Parada Direct-EC (0/79)",
            directEcZeroStopFmt: "0 RPM -> Parada Direct-EC (0/{0})",
            directEcActiveFmt: "Direct-EC {0} pasos activo",
            calibrateAutoTip: "Verifica y calibra automáticamente el mejor control de ventiladores compatible (Compal Direct-EC PWM o WMI) sin pasos adicionales.",
            directEcTestBtn: "Prueba Direct-EC",
            directEcTestTip: "Ejecuta una verificación suave de 11 s Direct-EC (velocidad baja -> 0 RPM -> restaurar Auto; nunca pone velocidad máxima).",
            acousticBalanceTitle: "Equilibrio acústico de ventiladores",
            acousticBalanceTip: "Eleva asimétricamente el ventilador más lento para ayudar en los heatpipes compartidos y reduce suavemente el pico de RPM manteniendo un desfase de 200 RPM y protección térmica (CPU ≥ 88°C / GPU ≥ 82°C).",
            idleBehaviorTitle: "Comportamiento en reposo",
            idleBehaviorTip: "Elige qué hacen los ventiladores cuando la curva apunta a 0 RPM: parada real a 0 RPM (si es compatible), EC Auto silencioso o RPM manual mínimo.",
            idleOptZero: "0 RPM (Parada)",
            idleOptAuto: "EC Auto silencioso",
            idleOptMinManual: "RPM manual mínimo",
            advDiagHeader: "Avanzado y Diagnóstico");

        AddNitroFanEntries(
            French,
            idleStopHyst: "Hystérésis d'arrêt au repos",
            idleStopHystTip: "Baisse de température dédiée (°C) sous le premier point actif avant de revenir au repos silencieux ou 0 tr/min (0 = hériter de l'hystérésis).",
            allowZeroRpm: "Autoriser le repos silencieux à 0 tr/min",
            allowZeroRpmTip: "Active l'arrêt réel à 0 tr/min au repos frais (CPU < 55°C, GPU < 48°C) si la calibration a confirmé que Manuel 0% arrête les ventilateurs.",
            curveTip: "Ligne pleine = votre courbe personnalisée ; pointillés = référence EC d'usine. Glissez les points ; double-clic pour ajouter, clic droit pour supprimer.",
            zeroFanStop: "0 tr/min -> Arrêt ventilateur (0 tr/min)",
            zeroCapable: "Compatible 0 tr/min",
            directEcTitle: "Contrôle Direct EC 80 paliers",
            directEcSmoothTitle: "Contrôle Direct EC fluide",
            directEcStepsTitle: "Contrôle Direct EC {0} paliers",
            directEcTip: "Contourne les paliers WMI 10% et le saut à 3000 tr/min sur les PC Compal EC vérifiés avec PWM fluide et restauration auto thermique/fermeture.",
            directEcZeroStop: "0 tr/min -> Arrêt Direct-EC (0/79)",
            directEcZeroStopFmt: "0 tr/min -> Arrêt Direct-EC (0/{0})",
            directEcActiveFmt: "Direct-EC {0} paliers actif",
            calibrateAutoTip: "Vérifie et calibre automatiquement le meilleur contrôle de ventilateur pris en charge (Compal Direct-EC PWM ou WMI) sans étape supplémentaire.",
            directEcTestBtn: "Test Direct-EC",
            directEcTestTip: "Lance une vérification douce de 11 s Direct-EC (basse vitesse -> 0 tr/min -> retour Auto ; ne commande jamais Max).",
            acousticBalanceTitle: "Équilibrage acoustique des ventilateurs",
            acousticBalanceTip: "Augmente asymétriquement le ventilateur le plus lent pour aider les caloducs partagés et réduit légèrement le pic RPM avec un décalage de 200 RPM et une sécurité thermique (CPU ≥ 88°C / GPU ≥ 82°C).",
            idleBehaviorTitle: "Comportement au repos",
            idleBehaviorTip: "Choisissez le comportement des ventilateurs à 0 tr/min : arrêt réel à 0 tr/min (si pris en charge), EC Auto silencieux ou tr/min manuel minimal.",
            idleOptZero: "0 tr/min (Arrêt)",
            idleOptAuto: "EC Auto silencieux",
            idleOptMinManual: "Tr/min manuel minimal",
            advDiagHeader: "Avancé et Diagnostic");

        AddNitroFanEntries(
            Turkish,
            idleStopHyst: "Boşta Durma Histerezisi",
            idleStopHystTip: "Sessiz boşta veya 0 RPM'e dönmeden önce ilk aktif eğri noktasının altına inilmesi gereken ayrı sıcaklık farkı (°C; 0 = Histerezisi kullan).",
            allowZeroRpm: "0 RPM Sessiz Boşta İzni",
            allowZeroRpmTip: "Kalibrasyon Manuel %0'ın fanları durdurduğunu doğruladıysa serin boşta (CPU < 55°C, GPU < 48°C) gerçek 0 RPM duruşunu etkinleştirir.",
            curveTip: "Düz çizgi = özel eğriniz; kesikli çizgi = fabrika EC referansı. Noktaları sürükleyin; çift tıkla ekleyin, sağ tıkla silin.",
            zeroFanStop: "0 RPM -> Fan Durdurma (0 RPM)",
            zeroCapable: "0 RPM Destekli",
            directEcTitle: "Direct EC 80 Kademeli Fan Kontrolü",
            directEcSmoothTitle: "Direct EC Pürüzsüz Fan Kontrolü",
            directEcStepsTitle: "Direct EC {0} Kademeli Fan Kontrolü",
            directEcTip: "Doğrulanmış Compal EC cihazlarda kaba WMI %10 viteslerini ve 3000 RPM sıçramasını atlayıp pürüzsüz çok kademeli PWM ve otomatik ısı/çıkış koruması sağlar.",
            directEcZeroStop: "0 RPM -> Direct-EC Fan Durdurma (0/79)",
            directEcZeroStopFmt: "0 RPM -> Direct-EC Fan Durdurma (0/{0})",
            directEcActiveFmt: "Direct-EC {0} Kademe Aktif",
            calibrateAutoTip: "Cihazınızın desteklediği en iyi fan kontrolünü (Compal Direct-EC PWM veya WMI) tek tıkla güvenli şekilde doğrular, kalibre eder ve otomatik etkinleştirir.",
            directEcTestBtn: "Direct-EC Test",
            directEcTestTip: "Nazik 11 saniyelik Direct-EC doğrulaması çalıştırır (düşük hız -> 0 RPM -> Auto dönüş; asla Max basmaz).",
            acousticBalanceTitle: "Akustik Fan Dengeleme (Çapraz Soğutma)",
            acousticBalanceTip: "Ortak ısı borularında soğutmaya destek için yavaş fanı asimetrik olarak yükseltir ve daha sessiz çalışma için tepe devri hafifçe kırpar; 200 RPM vuruş önleme farkı ve yüksek ısı kilidi (CPU ≥ 88°C / GPU ≥ 82°C) korur.",
            idleBehaviorTitle: "Boşta Fan Davranışı",
            idleBehaviorTip: "Eğri 0 RPM hedeflediğinde fanların ne yapacağını seçin: gerçek 0 RPM durdurma (destekleniyorsa), sessiz EC Auto veya minimum manuel devir.",
            idleOptZero: "0 RPM (Fan Durdur)",
            idleOptAuto: "Sessiz EC Auto",
            idleOptMinManual: "Min. Manuel Devir",
            advDiagHeader: "Gelişmiş ve Tanılama");
    }

    private static void AddNitroFanEntries(
        Dictionary<string, string> table,
        string idleStopHyst,
        string idleStopHystTip,
        string allowZeroRpm,
        string allowZeroRpmTip,
        string curveTip,
        string zeroFanStop,
        string zeroCapable,
        string directEcTitle,
        string directEcSmoothTitle,
        string directEcStepsTitle,
        string directEcTip,
        string directEcZeroStop,
        string directEcZeroStopFmt,
        string directEcActiveFmt,
        string calibrateAutoTip,
        string directEcTestBtn,
        string directEcTestTip,
        string acousticBalanceTitle,
        string acousticBalanceTip,
        string idleBehaviorTitle,
        string idleBehaviorTip,
        string idleOptZero,
        string idleOptAuto,
        string idleOptMinManual,
        string advDiagHeader)
    {
        table["Idle Stop Hysteresis"] = idleStopHyst;
        table["Separate temperature drop (°C) below the first active curve point before returning to silent idle or 0 RPM (0 = inherit Hysteresis)."] = idleStopHystTip;
        table["Allow 0 RPM Silent Idle"] = allowZeroRpm;
        table["Opt-in true 0 RPM fan stop during cool idle (CPU < 55°C, GPU < 48°C) when calibration confirmed Manual 0% stops fans."] = allowZeroRpmTip;
        table["Solid line = your custom curve; dashed line = factory EC reference. Drag points to adjust; double-click to add, right-click to remove."] = curveTip;
        table["0 RPM -> Fan Stop (0 RPM)"] = zeroFanStop;
        table["0 RPM Capable"] = zeroCapable;
        table["Direct EC 80-Step Fan Control"] = directEcTitle;
        table["Direct EC Smooth Fan Control"] = directEcSmoothTitle;
        table["Direct EC {0}-Step Fan Control"] = directEcStepsTitle;
        table["Bypass coarse WMI 10% gears and 3000 RPM kick-zone on verified AN515-58 EC 2.12 with smooth 0..79 PWM control and automatic thermal/exit safety restore."] = directEcTip;
        table["Bypass coarse WMI 10% gears and 3000 RPM kick-zone on verified Compal EC laptops with smooth N-step PWM control and automatic thermal/exit safety restore."] = directEcTip;
        table["0 RPM -> Direct-EC Fan Stop (0/79)"] = directEcZeroStop;
        table["0 RPM -> Direct-EC Fan Stop (0/{0})"] = directEcZeroStopFmt;
        table["Direct-EC {0}-Step Active"] = directEcActiveFmt;
        table["Automatically verify your laptop's best supported fan control (Compal Direct-EC PWM or WMI) and calibrate real RPM-to-duty response with zero extra setup."] = calibrateAutoTip;
        table["Direct-EC Test"] = directEcTestBtn;
        table["Run a gentle 11-second AN515-58 Direct-EC verification (15/79 -> 0/79 -> Auto restore; never commands Max)."] = directEcTestTip;
        table["Acoustic Fan Balancing (Cross-Cooling)"] = acousticBalanceTitle;
        table["Asymmetrically raises the slower fan to assist cooling across shared heatpipes and gently trims peak fan RPM for quieter acoustics, keeping a 200 RPM anti-beat offset and disengaging trim at high temperatures (CPU ≥ 88°C / GPU ≥ 82°C)."] = acousticBalanceTip;
        table["Idle Fan Behavior"] = idleBehaviorTitle;
        table["Choose what fans do when the curve targets 0 RPM: true 0 RPM stop (when supported), silent EC Auto, or minimum manual RPM."] = idleBehaviorTip;
        table["0 RPM (Fan Stop)"] = idleOptZero;
        table["Silent EC Auto"] = idleOptAuto;
        table["Minimum Manual RPM"] = idleOptMinManual;
        table["Advanced & Diagnostics"] = advDiagHeader;
    }
}
