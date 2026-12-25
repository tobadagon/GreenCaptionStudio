namespace CaptionStudio.App.Models;

public static class CaptionLanguages
{
    public static IReadOnlyList<CaptionLanguage> All { get; } =
    [
        new("zh-CN", "Chinese (Simplified, China)", "Chinese"),
        new("zh-HK", "Chinese (Traditional, Hong Kong)", "Chinese"),
        new("zh-TW", "Chinese (Traditional, Taiwan)", "Chinese"),
        new("da-DK", "Danish", "Danish"),
        new("en-AU", "English (Australia)", "English"),
        new("en-CA", "English (Canada)", "English"),
        new("en-IN", "English (India)", "English"),
        new("en-IE", "English (Ireland)", "English"),
        new("en-NZ", "English (New Zealand)", "English"),
        new("en-GB", "English (United Kingdom)", "English"),
        new("en-US", "English (United States)", "English"),
        new("fr-CA", "French (Canada)", "French"),
        new("fr-FR", "French (France)", "French"),
        new("de-DE", "German", "German"),
        new("it-IT", "Italian", "Italian"),
        new("ja-JP", "Japanese", "Japanese"),
        new("ko-KR", "Korean", "Korean"),
        new("pt-BR", "Portuguese (Brazil)", "Portuguese"),
        new("pt-PT", "Portuguese (Portugal)", "Portuguese"),
        new("es-MX", "Spanish (Mexico)", "Spanish"),
        new("es-ES", "Spanish (Spain)", "Spanish"),
    ];

    private static readonly Dictionary<string, string> GoogleCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["English"] = "en",
        ["Spanish"] = "es",
        ["French"] = "fr",
        ["Portuguese"] = "pt",
        ["German"] = "de",
        ["Italian"] = "it",
        ["Danish"] = "da",
        ["Japanese"] = "ja",
        ["Korean"] = "ko",
        ["Chinese (Simplified)"] = "zh-CN",
        ["Chinese (Traditional)"] = "zh-TW",
    };

    public static string? GoogleCode(string? translationName) =>
        translationName is not null && GoogleCodes.TryGetValue(translationName, out var code)
            ? code
            : null;

    public static CaptionLanguage? Find(string? code) =>
        All.FirstOrDefault(language =>
            string.Equals(language.Code, code, StringComparison.OrdinalIgnoreCase));

    public static (CaptionLanguage First, CaptionLanguage Second) PairFor(string? first, string? second)
    {
        CaptionLanguage? firstLanguage = Find(first);
        CaptionLanguage? secondLanguage = Find(second);
        if (firstLanguage is null
            || secondLanguage is null
            || string.Equals(firstLanguage.Language, secondLanguage.Language, StringComparison.OrdinalIgnoreCase))
        {
            return (Find("en-US")!, Find("es-MX")!);
        }

        return (firstLanguage!, secondLanguage!);
    }

    public static string TestSentence(CaptionLanguage language) =>
        language.Code switch
        {
            "zh-CN" => "您好，请问有什么可以帮您？",
            "zh-HK" or "zh-TW" => "您好，請問有什麼可以幫您？",
            _ => language.Language switch
            {
                "en" => "Good morning, how can I help you?",
                "es" => "Buenos días, ¿en qué le puedo ayudar?",
                "pt" => "Bom dia, em que posso ajudar?",
                "fr" => "Bonjour, comment puis-je vous aider ?",
                "de" => "Guten Tag, wie kann ich Ihnen helfen?",
                "it" => "Buongiorno, come posso aiutarla?",
                "da" => "Goddag, hvordan kan jeg hjælpe?",
                "ja" => "おはようございます。ご用件は何でしょうか。",
                "ko" => "안녕하세요, 무엇을 도와드릴까요?",
                _ => throw new ArgumentOutOfRangeException(nameof(language)),
            },
        };
}
