namespace CaptionStudio.App.Models;

public sealed record CaptionLanguage(string Code, string Name, string ShortName)
{
    public string Language => Code.Split('-', 2)[0];

    public string TranslationName => Code switch
    {
        "zh-CN" => "Chinese (Simplified)",
        "zh-HK" or "zh-TW" => "Chinese (Traditional)",
        _ => ShortName,
    };
}
