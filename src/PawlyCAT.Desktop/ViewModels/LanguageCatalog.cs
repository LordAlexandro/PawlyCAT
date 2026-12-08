using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed class LanguageOption : INotifyPropertyChanged
{
    private readonly string? _locKey;

    public string? Code { get; }
    public string ZhName { get; }
    public string EnName { get; }
    public string EsName { get; }
    public string? FlagCode { get; }
    public Bitmap? FlagIcon => FlagBitmapCache.Get(FlagCode);
    public bool HasFlag => FlagIcon is not null;
    public bool IsUnspecified => string.IsNullOrEmpty(Code);

    public string Name => _locKey is not null
        ? Loc.T(_locKey)
        : Loc.CurrentLanguage switch
        {
            LocalizationService.EnUs => EnName,
            LocalizationService.EsEs => EsName,
            _ => ZhName
        };

    public string DisplayText => IsUnspecified ? Name : $"{Name} ({Code})";
    public string CompactText => IsUnspecified ? Name : Code!;

    public event PropertyChangedEventHandler? PropertyChanged;

    public LanguageOption(string? code, string zhName, string? flagCode, string? locKey = null)
    {
        Code = code;
        ZhName = zhName;
        FlagCode = flagCode;
        _locKey = locKey;

        if (string.IsNullOrWhiteSpace(code))
        {
            EnName = zhName;
            EsName = zhName;
        }
        else
        {
            var (en, es) = LanguageNameResolver.ResolveEnEs(code, zhName);
            EnName = en;
            EsName = es;
        }
    }

    public void NotifyLocalizationChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
        if (IsUnspecified)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompactText)));
    }

    public override string ToString() => DisplayText;
}

internal static class LanguageNameResolver
{
    private static readonly CultureInfo EsCulture = CultureInfo.GetCultureInfo("es-ES");
    private static readonly object CultureLock = new();

    public static (string En, string Es) ResolveEnEs(string code, string fallback)
    {
        try
        {
            var ci = CultureInfo.GetCultureInfo(code);
            var en = ci.EnglishName;
            if (string.IsNullOrWhiteSpace(en)
                || en.Contains("Unknown", StringComparison.OrdinalIgnoreCase)
                || string.Equals(en, code, StringComparison.OrdinalIgnoreCase))
            {
                en = fallback;
            }

            string es;
            lock (CultureLock)
            {
                var prev = CultureInfo.CurrentUICulture;
                try
                {
                    CultureInfo.CurrentUICulture = EsCulture;
                    es = ci.DisplayName;
                }
                finally
                {
                    CultureInfo.CurrentUICulture = prev;
                }
            }

            if (string.IsNullOrWhiteSpace(es)
                || es.Contains("Unknown", StringComparison.OrdinalIgnoreCase)
                || es.Contains("desconocido", StringComparison.OrdinalIgnoreCase)
                || string.Equals(es, code, StringComparison.OrdinalIgnoreCase))
            {
                es = en;
            }
            else if (char.IsLower(es[0]))
            {
                es = char.ToUpper(es[0], EsCulture) + es[1..];
            }

            return (en, es);
        }
        catch
        {
            return (fallback, fallback);
        }
    }
}

internal static class FlagBitmapCache
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? Get(string? flagCode)
    {
        if (string.IsNullOrWhiteSpace(flagCode))
        {
            return null;
        }

        return Cache.GetOrAdd(flagCode.Trim().ToLowerInvariant(), static key =>
        {
            var uri = new Uri($"avares://PawlyCAT.Desktop/Assets/Flags/{key}.png");
            if (!AssetLoader.Exists(uri))
            {
                return null;
            }

            try
            {
                using var stream = AssetLoader.Open(uri);
                return new Bitmap(stream);
            }
            catch
            {
                return null;
            }
        });
    }
}

public static class LanguageCatalog
{
    public static LanguageOption AnyFilterOption { get; } = new(null, "全部语言", null, "Loc.Language.AnyFilter");
    public static LanguageOption UnspecifiedOption { get; } = new(null, "不指定", null, "Loc.Language.Unspecified");
    public static LanguageOption UnspecifiedLibraryOption => UnspecifiedOption;

    // 常用翻译语种置顶，其余全部 183 个 ISO 639-1 标准两字母代码按代码字母升序排列
    public static IReadOnlyList<LanguageOption> AllLanguages { get; } =
    [
        // === 常用翻译语种（置顶） ===
        new("zh", "中文", "cn"),
        new("en", "英语", "us"),
        new("ja", "日语", "jp"),
        new("ko", "韩语", "kr"),
        new("fr", "法语", "fr"),
        new("de", "德语", "de"),
        new("es", "西班牙语", "es"),
        new("pt", "葡萄牙语", "pt"),
        new("ru", "俄语", "ru"),
        new("it", "意大利语", "it"),
        new("ar", "阿拉伯语", "lang-ar"),
        new("vi", "越南语", "vn"),
        new("th", "泰语", "th"),
        new("id", "印尼语", "id"),
        new("nl", "荷兰语", "nl"),
        new("pl", "波兰语", "pl"),
        new("tr", "土耳其语", "tr"),

        // === 其余完整 ISO 639-1 语种（A-Z） ===
        new("aa", "阿法尔语", "et--et-af"),
        new("ab", "阿布哈兹语", "ge"),
        new("ae", "阿维斯陀语", "ir"),
        new("af", "南非荷兰语", "za"),
        new("ak", "阿坎语", "gh"),
        new("am", "阿姆哈拉语", "et"),
        new("an", "阿拉贡语", "es--es-ar"),
        new("as", "阿萨姆语", "in--in-as"),
        new("av", "阿瓦尔语", "ru--ru-da"),
        new("ay", "艾马拉语", "bo--wiphala"),
        new("az", "阿塞拜疆语", "az"),
        new("ba", "巴什基尔语", "ru--ru-ba"),
        new("be", "白俄罗斯语", "by"),
        new("bg", "保加利亚语", "bg"),
        new("bi", "比斯拉马语", "vu"),
        new("bm", "班巴拉语", "ml"),
        new("bn", "孟加拉语", "bd"),
        new("bo", "藏语", "cn"),
        new("br", "布列塔尼语", "fr--fr-bre"),
        new("bs", "波斯尼亚语", "ba"),
        new("ca", "加泰罗尼亚语", "es--es-ct"),
        new("ce", "车臣语", "ru--ru-ce"),
        new("ch", "查莫罗语", "us--gu"),
        new("co", "科西嘉语", "fr--fr-20r"),
        new("cr", "克里语", "ca"),
        new("cs", "捷克语", "cz"),
        new("cu", "教会斯拉夫语", "bg"),
        new("cv", "楚瓦什语", "ru--ru-cu"),
        new("cy", "威尔士语", "gb--gb-wls"),
        new("da", "丹麦语", "dk"),
        new("dv", "迪维希语", "mv"),
        new("dz", "宗卡语", "bt"),
        new("ee", "埃维语", "gh--ewe"),
        new("el", "希腊语", "gr"),
        new("eo", "世界语", "lang-eo"),
        new("et", "爱沙尼亚语", "ee"),
        new("eu", "巴斯克语", "es--es-pv"),
        new("fa", "波斯语", "ir"),
        new("ff", "富拉语", "sn"),
        new("fi", "芬兰语", "fi"),
        new("fj", "斐济语", "fj"),
        new("fo", "法罗语", "dk--fo"),
        new("fy", "西弗里斯兰语", "nl--nl-fr"),
        new("ga", "爱尔兰语", "ie"),
        new("gd", "苏格兰盖尔语", "gb--gb-sct"),
        new("gl", "加利西亚语", "es--es-ga"),
        new("gn", "瓜拉尼语", "py--guarani"),
        new("gu", "古吉拉特语", "in--in-gj"),
        new("gv", "马恩语", "gb--im"),
        new("ha", "豪萨语", "ng--hausa"),
        new("he", "希伯来语", "il"),
        new("hi", "印地语", "in"),
        new("ho", "希里莫图语", "pg"),
        new("hr", "克罗地亚语", "hr"),
        new("ht", "海地克里奥尔语", "ht"),
        new("hu", "匈牙利语", "hu"),
        new("hy", "亚美尼亚语", "am"),
        new("hz", "赫雷罗语", "na"),
        new("ia", "国际语", "lang-ia"),
        new("ie", "西方国际语", "lang-ie"),
        new("ig", "伊博语", "ng"),
        new("ii", "四川彝语", "cn"),
        new("ik", "依努庇克语", "us"),
        new("io", "伊多语", "lang-io"),
        new("is", "冰岛语", "is"),
        new("iu", "因纽特语", "ca"),
        new("jv", "爪哇语", "id--id-jt"),
        new("ka", "格鲁吉亚语", "ge"),
        new("kg", "刚果语", "cd--kongo"),
        new("ki", "基库尤语", "ke--kikuyu"),
        new("kj", "宽亚玛语", "ao"),
        new("kk", "哈萨克语", "kz"),
        new("kl", "格陵兰语", "dk--gl"),
        new("km", "高棉语", "kh"),
        new("kn", "卡纳达语", "in--in-ka"),
        new("kr", "卡努里语", "ng--kanuri"),
        new("ks", "克什米尔语", "in"),
        new("ku", "库尔德语", "iq"),
        new("kv", "科米语", "ru--ru-ko"),
        new("kw", "康沃尔语", "gb--gb-con"),
        new("ky", "吉尔吉斯语", "kg"),
        new("la", "拉丁语", "lang-la"),
        new("lb", "卢森堡语", "lu"),
        new("lg", "干达语", "ug"),
        new("li", "林堡语", "nl"),
        new("ln", "林加拉语", "cd--kongo"),
        new("lo", "老挝语", "la"),
        new("lt", "立陶宛语", "lt"),
        new("lu", "卢巴-加丹加语", "cd"),
        new("lv", "拉脱维亚语", "lv"),
        new("mg", "马拉加斯语", "mg"),
        new("mh", "马绍尔语", "mh"),
        new("mi", "毛利语", "nz--maori"),
        new("mk", "马其顿语", "mk"),
        new("ml", "马拉雅拉姆语", "in--malayali"),
        new("mn", "蒙古语", "mn"),
        new("mr", "马拉地语", "in--lang-mr"),
        new("ms", "马来语", "my"),
        new("mt", "马耳他语", "mt"),
        new("my", "缅甸语", "mm"),
        new("na", "瑙鲁语", "nr"),
        new("nb", "书面挪威语", "no"),
        new("nd", "北恩德贝莱语", "zw"),
        new("ne", "尼泊尔语", "np"),
        new("ng", "恩敦加语", "na"),
        new("nn", "新挪威语", "no"),
        new("no", "挪威语", "no"),
        new("nr", "南恩德贝莱语", "za"),
        new("nv", "纳瓦霍语", "us"),
        new("ny", "齐切瓦语", "mw"),
        new("oc", "奥克语", "fr--occitania"),
        new("oj", "奥吉布瓦语", "ca"),
        new("om", "奥罗莫语", "et--et-or"),
        new("or", "奥里亚语", "in--in-or"),
        new("os", "奥塞梯语", "ru"),
        new("pa", "旁遮普语", "in"),
        new("pi", "巴利语", "in"),
        new("ps", "普什图语", "af"),
        new("qu", "克丘亚语", "pe--quechua"),
        new("rm", "罗曼什语", "ch--ch-gr"),
        new("rn", "隆迪语", "bi"),
        new("ro", "罗马尼亚语", "ro"),
        new("rw", "卢旺达语", "rw"),
        new("sa", "梵语", "in"),
        new("sc", "撒丁语", "it--it-88"),
        new("sd", "信德语", "pk--pk-sd"),
        new("se", "北萨米语", "no--sami"),
        new("sg", "桑戈语", "cf"),
        new("si", "僧伽罗语", "lk"),
        new("sk", "斯洛伐克语", "sk"),
        new("sl", "斯洛文尼亚语", "si"),
        new("sm", "萨摩亚语", "ws"),
        new("sn", "修纳语", "zw"),
        new("so", "索马里语", "so"),
        new("sq", "阿尔巴尼亚语", "al"),
        new("sr", "塞尔维亚语", "rs"),
        new("ss", "斯威士语", "sz"),
        new("st", "南索托语", "ls"),
        new("su", "巽他语", "id--id-jb"),
        new("sv", "瑞典语", "se"),
        new("sw", "斯瓦希里语", "ke"),
        new("ta", "泰米尔语", "lk"),
        new("te", "泰卢固语", "in--in-tg"),
        new("tg", "塔吉克语", "tj"),
        new("ti", "提格里尼亚语", "er"),
        new("tk", "土库曼语", "tm"),
        new("tl", "他加禄语", "ph"),
        new("tn", "茨瓦纳语", "bw"),
        new("to", "汤加语", "to"),
        new("ts", "聪加语", "za"),
        new("tt", "鞑靼语", "ru--ru-ta"),
        new("tw", "契维语", "gh"),
        new("ty", "塔希提语", "fr--pf"),
        new("ug", "维吾尔语", "cn"),
        new("uk", "乌克兰语", "ua"),
        new("ur", "乌尔都语", "pk"),
        new("uz", "乌兹别克语", "uz"),
        new("ve", "文达语", "za"),
        new("vo", "沃拉普克语", "lang-vo"),
        new("wa", "瓦隆语", "be"),
        new("wo", "沃洛夫语", "sn"),
        new("xh", "科萨语", "za"),
        new("yi", "意第绪语", "lang-yi"),
        new("yo", "约鲁巴语", "ng--yorubaland"),
        new("za", "壮语", "cn"),
        new("zu", "祖鲁语", "za")
    ];

    public static IReadOnlyList<LanguageOption> FilterLanguages { get; } =
        [AnyFilterOption, .. AllLanguages];

    public static IReadOnlyList<LanguageOption> OptionalLanguages { get; } =
        [UnspecifiedOption, .. AllLanguages];

    public static IReadOnlyList<LanguageOption> TbFilterLanguages { get; } =
        [UnspecifiedOption, .. AllLanguages];

    public static IReadOnlyList<LanguageOption> TbOptionalLanguages { get; } =
        [UnspecifiedOption, .. AllLanguages];

    private static readonly Dictionary<string, LanguageOption> ByCode =
        AllLanguages.ToDictionary(l => l.Code!, StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, LanguageOption> FallbackCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static LanguageOption DefaultSourceLanguage => ByCode["en"];
    public static LanguageOption DefaultTargetLanguage => ByCode["zh"];

    public static string NormalizeIso6391(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            return string.Empty;
        }

        var trimmed = rawCode.Trim().ToLowerInvariant();
        var sepIndex = trimmed.IndexOfAny(['-', '_']);
        var primary = sepIndex > 0 ? trimmed[..sepIndex] : trimmed;

        return primary switch
        {
            "iw" => "he",
            "in" => "id",
            "ji" => "yi",
            "mo" => "ro",
            "bh" => "hi",
            "sh" => "sr",
            "fil" => "tl",
            "chs" or "cht" or "zho" or "chi" => "zh",
            "eng" => "en",
            "jpn" => "ja",
            "kor" => "ko",
            "fra" or "fre" => "fr",
            "deu" or "ger" => "de",
            "spa" => "es",
            "por" => "pt",
            "rus" => "ru",
            "ita" => "it",
            "ara" => "ar",
            _ => primary
        };
    }

    public static LanguageOption Resolve(string? code)
    {
        var normalized = NormalizeIso6391(code);
        if (string.IsNullOrEmpty(normalized))
        {
            return UnspecifiedLibraryOption;
        }

        if (ByCode.TryGetValue(normalized, out var found))
        {
            return found;
        }

        return FallbackCache.GetOrAdd(normalized, static key =>
            new LanguageOption(key, key.ToUpperInvariant(), key.Length == 2 ? key : null));
    }

    public static LanguageOption ResolveFilter(string? code)
        => string.IsNullOrWhiteSpace(code) ? AnyFilterOption : Resolve(code);

    public static LanguageOption ResolveOptional(string? code)
        => string.IsNullOrWhiteSpace(code) ? UnspecifiedLibraryOption : Resolve(code);

    public static string FormatPairText(string? sourceCode, string? targetCode, string? emptyText = null)
    {
        if (string.IsNullOrWhiteSpace(sourceCode) && string.IsNullOrWhiteSpace(targetCode))
        {
            return emptyText ?? Loc.T("Loc.Language.UnspecifiedGeneral");
        }

        var unspecified = Loc.T("Loc.Language.Unspecified");
        var src = string.IsNullOrWhiteSpace(sourceCode) ? unspecified : Resolve(sourceCode).DisplayText;
        var tgt = string.IsNullOrWhiteSpace(targetCode) ? unspecified : Resolve(targetCode).DisplayText;
        return Loc.F("Loc.Language.PairFormat", src, tgt);
    }

    public static void NotifyLanguageChanged()
    {
        AnyFilterOption.NotifyLocalizationChanged();
        UnspecifiedOption.NotifyLocalizationChanged();
        foreach (var option in AllLanguages)
            option.NotifyLocalizationChanged();
        foreach (var option in FallbackCache.Values)
            option.NotifyLocalizationChanged();
    }
}
