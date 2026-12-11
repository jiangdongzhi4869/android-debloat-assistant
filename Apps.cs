namespace DebloatAssistant;

public enum AppKind
{
    Normal,
    Danger,
    Custom,
    Carrier,
}

public sealed record DebloatApp(
    string Name,
    string Package,
    AppKind Kind,
    string Note,
    IReadOnlyList<string> Steps);

/// <summary>
/// 旧脚本备份里各个批处理对应的应用清单。
/// 数据来源：E:\旧脚本备份 下的 32 个 .bat，每个脚本最终执行的都是
///     adb shell pm uninstall --user 0 包名
/// 其中有两对脚本指向同一个包名，合并后共 30 个包。
/// </summary>
public static class Apps
{
    public const string DangerNote = "不要卸载，会卡米";
    public const int ScriptCount = 32; // E:\旧脚本备份 下的 .bat 数量

    /// <summary>普通脚本：只执行一条卸载命令。</summary>
    public static readonly string[] StepsSimple = { "uninstall" };

    /// <summary>“一加快应用.bat”的 6 步强力卸载。</summary>
    public static readonly string[] StepsFull =
    {
        "uninstall", "uninstall_updates", "uninstall_keep", "disable", "hide", "clear_suspend",
    };

    public static readonly IReadOnlyDictionary<string, string> StepNames = new Dictionary<string, string>
    {
        ["uninstall"] = "标准卸载",
        ["uninstall_updates"] = "移除更新",
        ["uninstall_keep"] = "保留数据卸载",
        ["disable"] = "停用",
        ["hide"] = "隐藏",
        ["clear_suspend"] = "清除数据并冻结",
    };

    public static readonly string GroupNormal = "一般应用";
    public static readonly string GroupDanger = "危险应用（原脚本标注：“" + DangerNote + "”）";
    public static readonly string GroupCustom = "自定义应用";
    public static readonly string GroupCarrier = "运营商组件（遥测 / 自注册）";

    public static string GroupOf(AppKind kind) => kind switch
    {
        AppKind.Danger => GroupDanger,
        AppKind.Custom => GroupCustom,
        AppKind.Carrier => GroupCarrier,
        _ => GroupNormal,
    };

    public static readonly IReadOnlyList<DebloatApp> List = new DebloatApp[]
    {
        new("Analytics", "com.miui.analytics", AppKind.Normal, "", StepsSimple),
        new("Joyose", "com.xiaomi.joyose", AppKind.Normal, "", StepsSimple),
        new("USIM卡应用", "com.android.stk", AppKind.Normal, "", StepsSimple),
        new("一加快应用", "com.nearme.instant.platform", AppKind.Normal, "原脚本为 6 步强力卸载", StepsFull),
        new("全球上网", "com.miui.virtualsim", AppKind.Normal, "", StepsSimple),
        new("内容中心", "com.miui.newhome", AppKind.Normal, "", StepsSimple),
        new("卸载msa / 智能服务", "com.miui.systemAdSolution", AppKind.Normal, "两个脚本对应同一个包", StepsSimple),
        new("天星金融", "com.xiaomi.jr", AppKind.Normal, "", StepsSimple),
        new("安全守护服务", "com.miui.greenguard", AppKind.Normal, "", StepsSimple),
        new("小爱同学", "com.miui.voiceassist", AppKind.Normal, "", StepsSimple),
        new("小米卡包", "com.xiaomi.pass", AppKind.Normal, "", StepsSimple),
        new("小米商城系统组件", "com.xiaomi.ab", AppKind.Normal, "", StepsSimple),
        new("小米安全键盘", "com.miui.securityinputmethod", AppKind.Normal, "提示：移除后可能无法输入密码", StepsSimple),
        new("小米视频", "com.miui.video", AppKind.Normal, "", StepsSimple),
        new("小米钱包", "com.mipay.wallet", AppKind.Normal, "", StepsSimple),
        new("快应用", "com.miui.hybrid", AppKind.Normal, "", StepsSimple),
        new("指南针", "com.miui.compass", AppKind.Normal, "", StepsSimple),
        new("搜狗输入法小米版", "com.sohu.inputmethod.sogou.xiaomi", AppKind.Normal, "", StepsSimple),
        new("服务与反馈", "com.miui.miservice", AppKind.Normal, "", StepsSimple),
        new("浏览器", "com.android.browser", AppKind.Normal, "", StepsSimple),
        new("游戏", "com.xiaomi.gamecenter", AppKind.Normal, "", StepsSimple),
        new("游戏服务", "com.xiaomi.gamecenter.sdk.service", AppKind.Normal, "", StepsSimple),
        new("用户反馈", "com.miui.bugreport", AppKind.Normal, "", StepsSimple),
        new("用户手册", "com.miui.userguide", AppKind.Normal, "", StepsSimple),
        new("米币支付", "com.xiaomi.payment", AppKind.Normal, "含“米币支付(小米4)”脚本，对应同一个包", StepsSimple),
        new("邮件", "com.android.email", AppKind.Normal, "", StepsSimple),
        new("音乐", "com.miui.player", AppKind.Normal, "", StepsSimple),
        new("黄页", "com.miui.yellowpage", AppKind.Normal, "", StepsSimple),
        new("应用商店", "com.xiaomi.market", AppKind.Danger, DangerNote, StepsSimple),
        new("系统更新", "com.android.updater", AppKind.Danger, DangerNote, StepsSimple),

        // 运营商遥测 / 自注册组件，参考 Eynnzerr/TelemetryCleaner 的内置清单
        new("SystemHelper", "com.mobiletools.systemhelper", AppKind.Carrier, "跨厂商 · 中国联通 · 运营商系统助手（SystemHelper）", StepsSimple),
        new("OPPO 自注册", "com.oppo.ctautoregist", AppKind.Carrier, "OPPO / 一加 / realme · 中国电信 · 终端自注册（CTAutoRegist）", StepsSimple),
        new("OPPO RegService", "com.coloros.regservice", AppKind.Carrier, "OPPO / 一加 / realme · 中国移动 · 注册服务（RegService）", StepsSimple),
        new("小米 自注册", "com.xiaomi.registration", AppKind.Carrier, "小米 / Redmi / POCO · 中国电信 · 终端自注册（registration）", StepsSimple),
        new("小米 RegService", "com.miui.dmregservice", AppKind.Carrier, "小米 / Redmi / POCO · 中国移动 · 注册服务（dmregservice）", StepsSimple),
        new("vivo DeviceReg", "com.vivo.devicereg", AppKind.Carrier, "vivo · 中国移动 / 中国电信 · 设备注册（纯 shell 可能被 ROM 拦截，需 Dhizuku 或 Root）", StepsSimple),
        new("华为 UEInfoCheck", "com.huawei.android.UEInfoCheck", AppKind.Carrier, "华为及旧荣耀 · 中国电信（数据）· UEInfoCheck", StepsSimple),
        new("华为 AutoRegSms", "com.huawei.android.AutoRegSms", AppKind.Carrier, "华为及旧荣耀 · 中国电信（短信）· AutoRegSms", StepsSimple),
        new("华为 RegService", "com.huawei.regservice", AppKind.Carrier, "华为 · 中国移动 · 注册服务（regservice）", StepsSimple),
        new("荣耀 UEInfoCheck", "com.hihonor.android.UEInfoCheck", AppKind.Carrier, "荣耀 · 中国电信（数据）· UEInfoCheck", StepsSimple),
        new("荣耀 AutoRegSms", "com.hihonor.android.AutoRegSms", AppKind.Carrier, "荣耀 · 中国电信（短信）· AutoRegSms", StepsSimple),
        new("荣耀 RegService", "com.hihonor.regservice", AppKind.Carrier, "荣耀 · 中国移动 · 注册服务（regservice）", StepsSimple),
        new("魅族 RegService", "com.meizu.regservice", AppKind.Carrier, "魅族 / Flyme · 中国移动 · 注册服务（regservice）", StepsSimple),
        new("红魔 终端注册", "cn.nubia.register", AppKind.Carrier, "初代红魔 · 中国电信 · 终端注册（社区未验证）", StepsSimple),
    };

    /// <summary>把一个步骤翻译成 adb shell 命令（不含前面的 "adb shell"）。</summary>
    public static string[][] StepCommands(string step, string package) => step switch
    {
        "uninstall" => new[] { new[] { "pm", "uninstall", "--user", "0", package } },
        "uninstall_updates" => new[] { new[] { "cmd", "package", "uninstall-system-updates", package } },
        "uninstall_keep" => new[] { new[] { "pm", "uninstall", "-k", "--user", "0", package } },
        "disable" => new[] { new[] { "pm", "disable-user", "--user", "0", package } },
        "hide" => new[] { new[] { "pm", "hide", package } },
        "clear_suspend" => new[]
        {
            new[] { "pm", "clear", package },
            new[] { "pm", "suspend", package },
        },
        _ => throw new ArgumentException("未知步骤: " + step),
    };

    public static string[][] RestoreCommands(string package) => new[]
    {
        new[] { "cmd", "package", "install-existing", "--user", "0", package },
        new[] { "pm", "enable", "--user", "0", package },
    };
}
