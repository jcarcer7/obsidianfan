using System;
using System.Collections.Generic;
using System.Globalization;

namespace ObsidianFan.Services;

public sealed record LanguageOption(string Code, string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Instant 9-language localization engine (ES, EN, PT, DE, IT, FR, JA, ZH, HI)
/// with automatic Windows OS language detection on first launch.
/// </summary>
public static class LocalizationService
{
    public static readonly IReadOnlyList<LanguageOption> AvailableLanguages = new[]
    {
        new LanguageOption("es", "ES · Español"),
        new LanguageOption("en", "EN · English"),
        new LanguageOption("pt", "PT · Português"),
        new LanguageOption("de", "DE · Deutsch"),
        new LanguageOption("it", "IT · Italiano"),
        new LanguageOption("fr", "FR · Français"),
        new LanguageOption("ja", "JA · 日本語"),
        new LanguageOption("zh", "ZH · 中文"),
        new LanguageOption("hi", "HI · हिन्दी")
    };

    private static readonly HashSet<string> SupportedCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "es", "en", "pt", "de", "it", "fr", "ja", "zh", "hi"
    };

    public static string CurrentLanguage { get; private set; } = "es";

    public static string ResolveLanguageCode(string? savedCode)
    {
        if (!string.IsNullOrWhiteSpace(savedCode) &&
            !savedCode.Equals("auto", StringComparison.OrdinalIgnoreCase) &&
            SupportedCodes.Contains(savedCode))
        {
            return savedCode.ToLowerInvariant();
        }

        string osLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        return SupportedCodes.Contains(osLang) ? osLang : "en";
    }

    public static void SetLanguage(string? code)
    {
        CurrentLanguage = ResolveLanguageCode(code);
    }

    public static string T(string key)
    {
        if (Strings.TryGetValue(CurrentLanguage, out var langDict) && langDict.TryGetValue(key, out var val))
            return val;
        if (Strings["en"].TryGetValue(key, out var enVal))
            return enVal;
        if (Strings["es"].TryGetValue(key, out var esVal))
            return esVal;
        return key;
    }

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["es"] = new()
        {
            ["win_title_suffix"] = "Dashboard Térmico Universal",
            ["lbl_profile"] = "Perfil:",
            ["btn_save"] = "Guardar",
            ["btn_delete"] = "Eliminar",
            ["btn_auto"] = "Auto",
            ["kpi_cpu"] = "CPU HOTSPOT",
            ["kpi_gpu"] = "GPU ACTIVA",
            ["kpi_fan"] = "VENTILACIÓN ACTIVA",
            ["kpi_watchdog"] = "WATCHDOG TÉRMICO",
            ["hdr_fans"] = "Control de Ventiladores",
            ["hdr_sensors"] = "Sensores de Hardware",
            ["flt_all"] = "Todos",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "Sistema",
            ["chart_title"] = "Tendencia Térmica en Vivo (90 s)",
            ["btn_fullblast"] = "Full Blast 100%",
            ["btn_tray"] = "Bandeja",
            ["btn_prefs"] = "Preferencias...",
            ["btn_audit_pro"] = "✦ Auditoría Térmica (Pasta y Polvo)...",
            ["btn_audit_locked"] = "✦ Auditoría Térmica (Pro)...",
            ["btn_sys_audit_pro"] = "◈ Auditoría Disco y Equipo...",
            ["btn_sys_audit_locked"] = "◈ Auditoría Disco y Equipo (Pro)...",
            ["btn_diag"] = "Diagnóstico...",
            ["btn_about"] = "Acerca de...",
            ["btn_activate_pro"] = "Activar Pro...",
            ["banner_com_title"] = "Edición Open Source (Gratis)",
            ["banner_com_desc"] = "Ingresa tu clave Gumroad ($5 pago único) para desbloquear Temas OLED, Gráfico en Vivo y Auditoría.",
            ["wd_protected"] = "PROTEGIDO",
            ["wd_monitor"] = "SOLO MONITOREO",
            ["wd_pawnio"] = "FALTA PAWNIO",
            ["wd_offline"] = "SIN CONEXIÓN",
            ["wd_emergency"] = "EMERGENCIA",
            ["wd_disabled"] = "DESACTIVADO",
            ["btn_rescan"] = "Reescanear hardware",
            ["btn_install_pawnio"] = "Instalar PawnIO oficial (1 clic)",
            ["btn_run_audit"] = "✦ Ejecutar Auditoría Térmica",
            ["tray_show"] = "Mostrar",
            ["tray_exit"] = "Salir (restaurar ventiladores a Auto)"
        },
        ["en"] = new()
        {
            ["win_title_suffix"] = "Universal Thermal Dashboard",
            ["lbl_profile"] = "Profile:",
            ["btn_save"] = "Save",
            ["btn_delete"] = "Delete",
            ["btn_auto"] = "Auto",
            ["kpi_cpu"] = "CPU HOTSPOT",
            ["kpi_gpu"] = "ACTIVE GPU",
            ["kpi_fan"] = "ACTIVE COOLING",
            ["kpi_watchdog"] = "THERMAL WATCHDOG",
            ["hdr_fans"] = "Fan Control",
            ["hdr_sensors"] = "Hardware Sensors",
            ["flt_all"] = "All",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "System",
            ["chart_title"] = "Live Thermal Trend (90 s)",
            ["btn_fullblast"] = "Full Blast 100%",
            ["btn_tray"] = "Tray",
            ["btn_prefs"] = "Preferences...",
            ["btn_audit_pro"] = "✦ Thermal Audit (Paste & Dust)...",
            ["btn_audit_locked"] = "✦ Thermal Audit (Pro)...",
            ["btn_sys_audit_pro"] = "◈ Disk & PC Health Audit...",
            ["btn_sys_audit_locked"] = "◈ Disk & PC Health Audit (Pro)...",
            ["btn_diag"] = "Diagnostics...",
            ["btn_about"] = "About...",
            ["btn_activate_pro"] = "Activate Pro...",
            ["banner_com_title"] = "Open Source Edition (Free)",
            ["banner_com_desc"] = "Enter your Gumroad key ($5 one-time) to unlock OLED Dark Themes, Live Chart & Thermal Audit.",
            ["wd_protected"] = "PROTECTED",
            ["wd_monitor"] = "MONITOR ONLY",
            ["wd_pawnio"] = "PAWNIO NEEDED",
            ["wd_offline"] = "DISCONNECTED",
            ["wd_emergency"] = "EMERGENCY",
            ["wd_disabled"] = "DISABLED",
            ["btn_rescan"] = "Rescan hardware",
            ["btn_install_pawnio"] = "Install official PawnIO (1 click)",
            ["btn_run_audit"] = "✦ Run Thermal Audit",
            ["tray_show"] = "Show",
            ["tray_exit"] = "Exit (restore fans to Auto)"
        },
        ["pt"] = new()
        {
            ["win_title_suffix"] = "Painel Térmico Universal",
            ["lbl_profile"] = "Perfil:",
            ["btn_save"] = "Salvar",
            ["btn_delete"] = "Excluir",
            ["btn_auto"] = "Auto",
            ["kpi_cpu"] = "CPU HOTSPOT",
            ["kpi_gpu"] = "GPU ATIVA",
            ["kpi_fan"] = "VENTILAÇÃO ATIVA",
            ["kpi_watchdog"] = "WATCHDOG TÉRMICO",
            ["hdr_fans"] = "Controle de Ventoinhas",
            ["hdr_sensors"] = "Sensores de Hardware",
            ["flt_all"] = "Todos",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "Sistema",
            ["chart_title"] = "Tendência Térmica ao Vivo (90 s)",
            ["btn_fullblast"] = "Full Blast 100%",
            ["btn_tray"] = "Bandeja",
            ["btn_prefs"] = "Preferências...",
            ["btn_audit_pro"] = "✦ Auditoria Térmica (Pasta e Poeira)...",
            ["btn_audit_locked"] = "✦ Auditoria Térmica (Pro)...",
            ["btn_sys_audit_pro"] = "◈ Auditoria Disco e PC...",
            ["btn_sys_audit_locked"] = "◈ Auditoria Disco e PC (Pro)...",
            ["btn_diag"] = "Diagnóstico...",
            ["btn_about"] = "Sobre...",
            ["btn_activate_pro"] = "Ativar Pro...",
            ["banner_com_title"] = "Edição Open Source (Grátis)",
            ["banner_com_desc"] = "Insira sua chave Gumroad ($5 único) para desbloquear Temas OLED, Gráfico ao Vivo e Auditoria.",
            ["wd_protected"] = "PROTEGIDO",
            ["wd_monitor"] = "SÓ MONITORAMENTO",
            ["wd_pawnio"] = "FALTA PAWNIO",
            ["wd_offline"] = "DESCONECTADO",
            ["wd_emergency"] = "EMERGÊNCIA",
            ["wd_disabled"] = "DESATIVADO",
            ["btn_rescan"] = "Reescanear hardware",
            ["btn_install_pawnio"] = "Instalar PawnIO oficial (1 clique)",
            ["btn_run_audit"] = "✦ Executar Auditoria Térmica",
            ["tray_show"] = "Mostrar",
            ["tray_exit"] = "Sair (restaurar ventoinhas para Auto)"
        },
        ["de"] = new()
        {
            ["win_title_suffix"] = "Universelles Wärme-Dashboard",
            ["lbl_profile"] = "Profil:",
            ["btn_save"] = "Speichern",
            ["btn_delete"] = "Löschen",
            ["btn_auto"] = "Auto",
            ["kpi_cpu"] = "CPU HOTSPOT",
            ["kpi_gpu"] = "AKTIVE GPU",
            ["kpi_fan"] = "AKTIVE KÜHLUNG",
            ["kpi_watchdog"] = "WÄRME-WATCHDOG",
            ["hdr_fans"] = "Lüftersteuerung",
            ["hdr_sensors"] = "Hardware-Sensoren",
            ["flt_all"] = "Alle",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "System",
            ["chart_title"] = "Live-Temperaturverlauf (90 s)",
            ["btn_fullblast"] = "Vollgas 100%",
            ["btn_tray"] = "Tray",
            ["btn_prefs"] = "Einstellungen...",
            ["btn_audit_pro"] = "✦ Wärme-Audit (Paste & Staub)...",
            ["btn_audit_locked"] = "✦ Wärme-Audit (Pro)...",
            ["btn_sys_audit_pro"] = "◈ SSD- & System-Audit...",
            ["btn_sys_audit_locked"] = "◈ SSD- & System-Audit (Pro)...",
            ["btn_diag"] = "Diagnose...",
            ["btn_about"] = "Über...",
            ["btn_activate_pro"] = "Pro aktivieren...",
            ["banner_com_title"] = "Open-Source-Edition (Kostenlos)",
            ["banner_com_desc"] = "Gumroad-Schlüssel ($5 einmalig) für OLED-Themes, Live-Diagramm & Audit eingeben.",
            ["wd_protected"] = "GESCHÜTZT",
            ["wd_monitor"] = "NUR ÜBERWACHUNG",
            ["wd_pawnio"] = "PAWNIO FEHLT",
            ["wd_offline"] = "GETRENNT",
            ["wd_emergency"] = "NOTFALL",
            ["wd_disabled"] = "DEAKTIVIERT",
            ["btn_rescan"] = "Hardware neu scannen",
            ["btn_install_pawnio"] = "Offizielles PawnIO installieren",
            ["btn_run_audit"] = "✦ Wärme-Audit starten",
            ["tray_show"] = "Öffnen",
            ["tray_exit"] = "Beenden (Lüfter auf Auto)"
        },
        ["it"] = new()
        {
            ["win_title_suffix"] = "Dashboard Termica Universale",
            ["lbl_profile"] = "Profilo:",
            ["btn_save"] = "Salva",
            ["btn_delete"] = "Elimina",
            ["btn_auto"] = "Auto",
            ["kpi_cpu"] = "CPU HOTSPOT",
            ["kpi_gpu"] = "GPU ATTIVA",
            ["kpi_fan"] = "VENTILAZIONE ATTIVA",
            ["kpi_watchdog"] = "WATCHDOG TERMICO",
            ["hdr_fans"] = "Controllo Ventole",
            ["hdr_sensors"] = "Sensori Hardware",
            ["flt_all"] = "Tutti",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "Sistema",
            ["chart_title"] = "Andamento Termico Live (90 s)",
            ["btn_fullblast"] = "Massimo 100%",
            ["btn_tray"] = "Tray",
            ["btn_prefs"] = "Preferenze...",
            ["btn_audit_pro"] = "✦ Audit Termico (Pasta e Polvere)...",
            ["btn_audit_locked"] = "✦ Audit Termico (Pro)...",
            ["btn_sys_audit_pro"] = "◈ Audit Disco e PC...",
            ["btn_sys_audit_locked"] = "◈ Audit Disco e PC (Pro)...",
            ["btn_diag"] = "Diagnostica...",
            ["btn_about"] = "Info...",
            ["btn_activate_pro"] = "Attiva Pro...",
            ["banner_com_title"] = "Edizione Open Source (Gratis)",
            ["banner_com_desc"] = "Inserisci chiave Gumroad ($5 una tantum) per Temi OLED, Grafico Live e Audit.",
            ["wd_protected"] = "PROTETTO",
            ["wd_monitor"] = "SOLO MONITORAGGIO",
            ["wd_pawnio"] = "MANCA PAWNIO",
            ["wd_offline"] = "DISCONNESSO",
            ["wd_emergency"] = "EMERGENZA",
            ["wd_disabled"] = "DISATTIVATO",
            ["btn_rescan"] = "Riscansiona hardware",
            ["btn_install_pawnio"] = "Installa PawnIO ufficiale",
            ["btn_run_audit"] = "✦ Avvia Audit Termico",
            ["tray_show"] = "Mostra",
            ["tray_exit"] = "Esci (ripristina ventole Auto)"
        },
        ["fr"] = new()
        {
            ["win_title_suffix"] = "Tableau de Bord Thermique",
            ["lbl_profile"] = "Profil :",
            ["btn_save"] = "Enregistrer",
            ["btn_delete"] = "Supprimer",
            ["btn_auto"] = "Auto",
            ["kpi_cpu"] = "CPU HOTSPOT",
            ["kpi_gpu"] = "GPU ACTIF",
            ["kpi_fan"] = "VENTILATION ACTIVE",
            ["kpi_watchdog"] = "WATCHDOG THERMIQUE",
            ["hdr_fans"] = "Contrôle Ventilateurs",
            ["hdr_sensors"] = "Capteurs Matériels",
            ["flt_all"] = "Tous",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "Système",
            ["chart_title"] = "Tendance Thermique Live (90 s)",
            ["btn_fullblast"] = "Full Blast 100%",
            ["btn_tray"] = "Barre",
            ["btn_prefs"] = "Préférences...",
            ["btn_audit_pro"] = "✦ Audit Thermique (Pâte & Poussière)...",
            ["btn_audit_locked"] = "✦ Audit Thermique (Pro)...",
            ["btn_sys_audit_pro"] = "◈ Audit Disque & PC...",
            ["btn_sys_audit_locked"] = "◈ Audit Disque & PC (Pro)...",
            ["btn_diag"] = "Diagnostic...",
            ["btn_about"] = "À propos...",
            ["btn_activate_pro"] = "Activer Pro...",
            ["banner_com_title"] = "Édition Open Source (Gratuite)",
            ["banner_com_desc"] = "Entrez votre clé Gumroad (5 $ unique) pour Thèmes OLED, Graphique Live et Audit.",
            ["wd_protected"] = "PROTÉGÉ",
            ["wd_monitor"] = "SURVEILLANCE SEULE",
            ["wd_pawnio"] = "PAWNIO REQUIS",
            ["wd_offline"] = "DÉCONNECTÉ",
            ["wd_emergency"] = "URGENCE",
            ["wd_disabled"] = "DÉSACTIVÉ",
            ["btn_rescan"] = "Analyser le matériel",
            ["btn_install_pawnio"] = "Installer PawnIO officiel",
            ["btn_run_audit"] = "✦ Lancer Audit Thermique",
            ["tray_show"] = "Afficher",
            ["tray_exit"] = "Quitter (ventilateurs en Auto)"
        },
        ["ja"] = new()
        {
            ["win_title_suffix"] = "ユニバーサル熱管理ダッシュボード",
            ["lbl_profile"] = "プロファイル:",
            ["btn_save"] = "保存",
            ["btn_delete"] = "削除",
            ["btn_auto"] = "自動",
            ["kpi_cpu"] = "CPU 最高温度",
            ["kpi_gpu"] = "GPU 温度",
            ["kpi_fan"] = "ファン回転数",
            ["kpi_watchdog"] = "熱保護ウォッチドッグ",
            ["hdr_fans"] = "ファン制御",
            ["hdr_sensors"] = "ハードウェアセンサー",
            ["flt_all"] = "すべて",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "システム",
            ["chart_title"] = "リアルタイム温度推移 (90秒)",
            ["btn_fullblast"] = "最大 100%",
            ["btn_tray"] = "トレイ",
            ["btn_prefs"] = "設定...",
            ["btn_audit_pro"] = "✦ サーマル診断（グリス・ホコリ）...",
            ["btn_audit_locked"] = "✦ サーマル診断 (Pro)...",
            ["btn_sys_audit_pro"] = "◈ SSD・PC総合診断...",
            ["btn_sys_audit_locked"] = "◈ SSD・PC総合診断 (Pro)...",
            ["btn_diag"] = "診断レポート...",
            ["btn_about"] = "情報...",
            ["btn_activate_pro"] = "Pro を有効化...",
            ["banner_com_title"] = "オープンソース版（無料）",
            ["banner_com_desc"] = "Gumroadキー（$5 買い切り）でOLEDダークテーマ、ライブグラフ、サーマル診断を解放。",
            ["wd_protected"] = "保護中",
            ["wd_monitor"] = "監視のみ",
            ["wd_pawnio"] = "PawnIO必要",
            ["wd_offline"] = "未接続",
            ["wd_emergency"] = "緊急保護",
            ["wd_disabled"] = "無効",
            ["btn_rescan"] = "再スキャン",
            ["btn_install_pawnio"] = "公式PawnIOをインストール",
            ["btn_run_audit"] = "✦ サーマル診断を実行",
            ["tray_show"] = "表示",
            ["tray_exit"] = "終了（ファンを自動に戻す）"
        },
        ["zh"] = new()
        {
            ["win_title_suffix"] = "通用温控仪表盘",
            ["lbl_profile"] = "配置:",
            ["btn_save"] = "保存",
            ["btn_delete"] = "删除",
            ["btn_auto"] = "自动",
            ["kpi_cpu"] = "CPU 热点温度",
            ["kpi_gpu"] = "显卡温度",
            ["kpi_fan"] = "当前散热",
            ["kpi_watchdog"] = "温控看门狗",
            ["hdr_fans"] = "风扇控制",
            ["hdr_sensors"] = "硬件传感器",
            ["flt_all"] = "全部",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "系统",
            ["chart_title"] = "实时温度曲线 (90秒)",
            ["btn_fullblast"] = "满转 100%",
            ["btn_tray"] = "托盘",
            ["btn_prefs"] = "偏好设置...",
            ["btn_audit_pro"] = "✦ 散热体检（硅脂与积灰）...",
            ["btn_audit_locked"] = "✦ 散热体检 (Pro)...",
            ["btn_sys_audit_pro"] = "◈ 硬盘与整机健康审计...",
            ["btn_sys_audit_locked"] = "◈ 硬盘与整机健康审计 (Pro)...",
            ["btn_diag"] = "诊断报告...",
            ["btn_about"] = "关于...",
            ["btn_activate_pro"] = "激活 Pro...",
            ["banner_com_title"] = "开源免费版 (Community)",
            ["banner_com_desc"] = "输入 Gumroad 授权密钥（$5 一次性）解锁深黑 OLED 主题、实时曲线与散热体检。",
            ["wd_protected"] = "保护中",
            ["wd_monitor"] = "仅监测模式",
            ["wd_pawnio"] = "缺少 PawnIO",
            ["wd_offline"] = "未连接",
            ["wd_emergency"] = "紧急散热",
            ["wd_disabled"] = "已禁用",
            ["btn_rescan"] = "重新扫描硬件",
            ["btn_install_pawnio"] = "一键安装官方 PawnIO",
            ["btn_run_audit"] = "✦ 运行散热体检",
            ["tray_show"] = "显示主窗口",
            ["tray_exit"] = "退出（恢复风扇自动）"
        },
        ["hi"] = new()
        {
            ["win_title_suffix"] = "यूनिवर्सल थर्मल डैशबोर्ड",
            ["lbl_profile"] = "प्रोफ़ाइल:",
            ["btn_save"] = "सहेजें",
            ["btn_delete"] = "हटाएँ",
            ["btn_auto"] = "ऑटो",
            ["kpi_cpu"] = "CPU हॉटस्पॉट",
            ["kpi_gpu"] = "सक्रिय GPU",
            ["kpi_fan"] = "सक्रिय कूलिंग",
            ["kpi_watchdog"] = "थर्मल वॉचडॉग",
            ["hdr_fans"] = "फैन नियंत्रण",
            ["hdr_sensors"] = "हार्डवेयर सेंसर",
            ["flt_all"] = "सभी",
            ["flt_cpu"] = "CPU",
            ["flt_gpu"] = "GPU",
            ["flt_sys"] = "सिस्टम",
            ["chart_title"] = "लाइव तापमान ग्राफ़ (90 सेकंड)",
            ["btn_fullblast"] = "फुल 100%",
            ["btn_tray"] = "ट्रे",
            ["btn_prefs"] = "सेटिंग्स...",
            ["btn_audit_pro"] = "✦ थर्मल ऑडिट (पेस्ट व धूल)...",
            ["btn_audit_locked"] = "✦ थर्मल ऑडिट (Pro)...",
            ["btn_sys_audit_pro"] = "◈ डिस्क व पीसी ऑडिट...",
            ["btn_sys_audit_locked"] = "◈ डिस्क व पीसी ऑडिट (Pro)...",
            ["btn_diag"] = "डायग्नोस्टिक्स...",
            ["btn_about"] = "परिचय...",
            ["btn_activate_pro"] = "Pro सक्रिय करें...",
            ["banner_com_title"] = "ओपन सोर्स संस्करण (मुफ़्त)",
            ["banner_com_desc"] = "OLED थीम, लाइव ग्राफ़ और ऑडिट के लिए Gumroad कुंजी ($5 एक बार) दर्ज करें।",
            ["wd_protected"] = "सुरक्षित",
            ["wd_monitor"] = "केवल निगरानी",
            ["wd_pawnio"] = "PawnIO आवश्यक",
            ["wd_offline"] = "डिस्कनेक्ट",
            ["wd_emergency"] = "आपातकालीन",
            ["wd_disabled"] = "निष्क्रिय",
            ["btn_rescan"] = "हार्डवेयर पुनः स्कैन करें",
            ["btn_install_pawnio"] = "आधिकारिक PawnIO इंस्टॉल करें",
            ["btn_run_audit"] = "✦ थर्मल ऑडिट चलाएँ",
            ["tray_show"] = "दिखाएँ",
            ["tray_exit"] = "बंद करें (फैन ऑटो करें)"
        }
    };
}
