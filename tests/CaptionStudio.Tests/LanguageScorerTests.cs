using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Captions;
using Xunit;

namespace CaptionStudio.Tests;

public class LanguageScorerTests
{
    [Theory]
    [InlineData("the cat is here")]
    [InlineData("Hello, this is my phone.")]
    [InlineData("I'm not sure, don't call me")]
    [InlineData("hola, está en mi casa")]
    [InlineData("gracias por la ayuda")]
    [InlineData("MAÑANA es lunes")]
    [InlineData("teléfono número")]
    [InlineData("the hola, I'm adiós")]
    [InlineData("ESTÁ, don't; mañana I'm")]
    [InlineData("")]
    [InlineData("12345 !!!")]
    [InlineData("a no me he son")]
    public void Scorer_MatchesLanguageWords(string text)
    {
        var englishFirst = new LanguageScorer("en", "es");
        var spanishFirst = new LanguageScorer("es", "en");

        Assert.Equal(LanguageWords.Score(text, SpokenLanguage.English), englishFirst.Score(text, true));
        Assert.Equal(LanguageWords.Score(text, SpokenLanguage.Spanish), englishFirst.Score(text, false));
        Assert.Equal(LanguageWords.Score(text, SpokenLanguage.Spanish), spanishFirst.Score(text, true));
        Assert.Equal(LanguageWords.Score(text, SpokenLanguage.English), spanishFirst.Score(text, false));
    }

    [Fact]
    public void WordLists_DoNotOverlapInLookupForm()
    {
        var english = LanguageWords.English.Select(LanguageWords.ToLookupForm).ToHashSet();
        var spanish = LanguageWords.Spanish.Select(LanguageWords.ToLookupForm).ToHashSet();

        Assert.Empty(english.Intersect(spanish));
    }

    [Fact]
    public void LookupFor_IgnoresCaseAndRejectsUnknown()
    {
        Assert.Same(LanguageWords.LookupFor("en"), LanguageWords.LookupFor("EN"));
        Assert.Same(LanguageWords.LookupFor("es"), LanguageWords.LookupFor("ES"));
        Assert.Null(LanguageWords.LookupFor("xx"));
    }

    [Theory]
    [InlineData("xx", "en")]
    [InlineData("en", "xx")]
    public void Constructor_UnknownLanguage_Throws(string first, string second)
    {
        Assert.Throws<ArgumentException>(() => new LanguageScorer(first, second));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("es", "ES")]
    public void Constructor_SameLanguage_Throws(string first, string second)
    {
        Assert.Throws<ArgumentException>(() => new LanguageScorer(first, second));
    }

    [Theory]
    [InlineData("en", "Good morning, I would like to change my appointment, please.")]
    [InlineData("en", "Can you tell me your name and your phone number?")]
    [InlineData("es", "Buenos días, quisiera cambiar mi cita, por favor.")]
    [InlineData("es", "¿Me puede decir su nombre y su número de teléfono?")]
    [InlineData("es", "No, mi hija tiene dolor de cabeza desde ayer.")]
    [InlineData("pt", "Bom dia, eu gostaria de mudar a minha consulta, por favor.")]
    [InlineData("pt", "Você pode me dizer o seu nome e o seu número de telefone?")]
    [InlineData("pt", "Não, a minha filha está com dor de cabeça desde ontem.")]
    [InlineData("fr", "Bonjour, je voudrais changer mon rendez-vous, s'il vous plaît.")]
    [InlineData("fr", "Pouvez-vous me donner votre nom et votre numéro de téléphone ?")]
    [InlineData("fr", "Non, ma fille a mal à la tête depuis hier, c’est grave ?")]
    [InlineData("fr", "Je ne peux pas venir, je n'ai pas de voiture.")]
    [InlineData("fr", "Elle a besoin de voir le médecin de garde.")]
    [InlineData("pt", "A senhora precisa do número da sala dos exames?")]
    [InlineData("pt", "Eu não tenho o endereço do hospital.")]
    [InlineData("es", "Necesito la dirección del hospital, no la tengo.")]
    [InlineData("en", "I do not have the address of the hospital.")]
    [InlineData("de", "Guten Morgen, ich möchte bitte meinen Termin ändern.")]
    [InlineData("de", "Können Sie mir Ihren Namen und Ihre Telefonnummer sagen?")]
    [InlineData("de", "Nein, meine Tochter hat seit gestern Kopfschmerzen.")]
    [InlineData("de", "Ich habe das noch nicht gemacht, wie geht das?")]
    [InlineData("de", "Ich bin um acht Uhr wieder da.")]
    [InlineData("it", "Buongiorno, vorrei cambiare il mio appuntamento, per favore.")]
    [InlineData("it", "Mi può dire il suo nome e il suo numero di telefono?")]
    [InlineData("it", "No, mia figlia ha mal di testa da ieri, c'è un medico?")]
    [InlineData("it", "Allora, cosa devo fare adesso?")]
    [InlineData("it", "Sono stata dal medico della clinica.")]
    [InlineData("da", "Godmorgen, jeg vil gerne ændre min aftale, tak.")]
    [InlineData("da", "Kan du sige mig dit navn og dit telefonnummer?")]
    [InlineData("da", "Nej, min datter har haft ondt i hovedet siden i går.")]
    [InlineData("da", "Hvordan har du det, og hvornår kommer du?")]
    [InlineData("da", "Jeg tror, at der er noget, som ikke er godt.")]
    public void Scorer_OwnLanguageScoresPositive(string language, string text)
    {
        foreach (string other in new[] { "en", "es", "pt", "fr", "de", "it", "da" })
        {
            if (other == language)
            {
                continue;
            }

            var scorer = new LanguageScorer(language, other);
            Assert.True(scorer.Score(text, true) > 0);
        }
    }

    [Fact]
    public void Score_NullText_ReturnsZero()
    {
        var scorer = new LanguageScorer("en", "es");

        Assert.Equal(0, scorer.Score(null, true));
        Assert.Equal(0, scorer.Score(null, false));
    }

    [Theory]
    [InlineData("ja", "en")]
    [InlineData("en", "ja")]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]
    public void TryCreate_InvalidLanguagePair_ReturnsNull(string first, string second)
    {
        Assert.Null(LanguageScorer.TryCreate(first, second));
    }
}
