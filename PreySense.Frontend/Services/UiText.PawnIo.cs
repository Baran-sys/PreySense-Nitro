using System.Collections.Generic;

namespace PreySense.Frontend.Services;

internal static partial class UiText
{
    private const string PawnIoPromptMessageEn =
        "PawnIO is not installed on this PC. PreySense uses the official Microsoft-signed, anti-cheat-safe PawnIO driver for CPU telemetry, power limits (PL1/PL2), and PROCHOT control.\n\nWould you like to download and install PawnIO now?";

    private static void AddPawnIoSetup()
    {
        AddPawnIo(Turkish,
            "PawnIO Sürücüsü Gerekli",
            "Bu bilgisayarda PawnIO kurulu değil. PreySense; CPU telemetrisi, güç limitleri (PL1/PL2) ve PROCHOT kontrolü için resmi Microsoft imzalı ve anti-cheat uyumlu PawnIO sürücüsünü kullanır.\n\nPawnIO'yu şimdi indirip kurmak ister misiniz?",
            "PawnIO İndir ve Kur",
            "Şimdilik Atla",
            "PawnIO başarıyla kuruldu ve etkinleştirildi.");

        AddPawnIo(Chinese,
            "需要 PawnIO 驱动",
            "此电脑尚未安装 PawnIO。PreySense 使用经微软签名且兼容反作弊系统的官方 PawnIO 驱动来进行 CPU 遥测、功耗限制 (PL1/PL2) 和 PROCHOT 控制。\n\n是否立即下载并安装 PawnIO？",
            "安装 PawnIO",
            "暂不安装",
            "PawnIO 已成功安装并启用。");

        AddPawnIo(Hindi,
            "PawnIO ड्राइवर आवश्यक है",
            "इस पीसी पर PawnIO इंस्टॉल नहीं है। PreySense CPU टेलीमेट्री, पावर लिमिट्स (PL1/PL2) और PROCHOT नियंत्रण के लिए आधिकारिक Microsoft-साइन और एंटी-चीट सुरक्षित PawnIO ड्राइवर का उपयोग करता है।\n\nक्या आप अभी PawnIO डाउनलोड और इंस्टॉल करना चाहते हैं?",
            "PawnIO इंस्टॉल करें",
            "अभी छोड़ें",
            "PawnIO सफलतापूर्वक इंस्टॉल और सक्रिय हो गया।");

        AddPawnIo(Spanish,
            "Controlador PawnIO requerido",
            "PawnIO no está instalado en este equipo. PreySense utiliza el controlador oficial PawnIO firmado por Microsoft y compatible con antitrampas para telemetría de CPU, límites de potencia (PL1/PL2) y control PROCHOT.\n\n¿Desea descargar e instalar PawnIO ahora?",
            "Instalar PawnIO",
            "Continuar sin instalar",
            "PawnIO se instaló y activó correctamente.");

        AddPawnIo(French,
            "Pilote PawnIO requis",
            "PawnIO n'est pas installé sur ce PC. PreySense utilise le pilote officiel PawnIO signé par Microsoft et compatible anti-triche pour la télémétrie CPU, les limites de puissance (PL1/PL2) et le contrôle PROCHOT.\n\nSouhaitez-vous télécharger et installer PawnIO maintenant ?",
            "Installer PawnIO",
            "Continuer sans",
            "PawnIO a été installé et activé avec succès.");
    }

    private static void AddPawnIo(
        Dictionary<string, string> table,
        string title,
        string message,
        string install,
        string skip,
        string installed)
    {
        table["PawnIO Driver Required"] = title;
        table[PawnIoPromptMessageEn] = message;
        table["Install PawnIO"] = install;
        table["Continue Without"] = skip;
        table["PawnIO installed and activated successfully."] = installed;
    }
}
