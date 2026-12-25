namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// Frequent Portuguese and French words, plus words shared by English and
/// Spanish that their original lists intentionally leave out.
/// </summary>
internal static class LanguageWordLists
{
    internal static readonly HashSet<string> Portuguese =
    [
        // articles, pronouns, determiners
        "o", "a", "os", "as", "um", "uma", "uns", "umas",
        "do", "da", "dos", "das", "num", "numa", "pelo", "pela",
        "eu", "tu", "você", "vocês", "ele", "ela", "eles", "elas",
        "nós", "nos", "te", "me", "lhe", "lhes", "se",
        "seu", "sua", "seus", "suas", "meu", "minha", "meus", "minhas",
        "teu", "tua", "nosso", "nossa", "isso", "este", "esta", "estes",
        "estas", "esse", "essa", "aquele", "aquela", "que", "qual", "quem",

        // prepositions, conjunctions, adverbs
        "de", "em", "por", "para", "com", "sem", "no", "na", "nas",
        "ao", "aos", "à", "às", "sobre", "entre", "até", "desde",
        "antes", "depois", "e", "ou", "mas", "porque", "porquê", "quando",
        "onde", "como", "então", "muito", "muita", "muitos", "muitas", "pouco",
        "tudo", "todo", "toda", "outro", "outra", "também", "não", "sim",
        "aqui", "lá", "agora", "hoje", "ontem", "amanhã", "sempre", "nunca",
        "já", "ainda", "mais", "menos", "bem", "mal",

        // forms of common verbs
        "ser", "sou", "somos", "é", "são", "seja", "era", "foi", "estar", "estou",
        "está", "estão", "estava", "estamos", "ter", "tenho", "tem", "têm", "tinha", "temos", "haver", "há",
        "ir", "vou", "vai", "vão", "vamos", "fazer", "faço", "faz", "fazem", "fazendo",
        "poder", "posso", "pode", "podem", "querer", "quero", "quer",
        "querem", "dizer", "digo", "diz", "dizem", "falar", "falo",
        "fala", "ver", "vejo", "saber", "sei", "gostaria", "mudar",
        "preciso", "precisa", "ficar", "ficou", "dar", "dou", "dá",
        "vir", "venho", "vem",

        // greetings, family and everyday speech
        "olá", "oi", "bom", "boa", "dia", "noite", "tarde", "obrigado",
        "obrigada", "favor", "desculpe", "claro", "filha", "filho",
        "mãe", "pai", "senhor", "senhora",

        // phone and medical words
        "telefone", "número", "nome", "consulta", "mensagem", "farmácia",
        "enfermeira", "escritório", "clínica", "seguro", "saúde", "problema",
        "dor", "medicamento", "pílula", "receita", "emergência", "médico",
        "hospital", "cabeça", "ajuda",

        // days
        "segunda", "terça", "quarta", "quinta", "sexta", "sábado", "domingo",

        // number words
        "zero", "dois", "três", "quatro", "cinco", "seis", "sete", "oito",
        "nove", "dez", "onze", "doze", "treze", "catorze", "quinze",
        "dezesseis", "dezassete", "dezoito", "dezenove", "dezasseis",
        "dezessete", "dezanove", "vinte", "trinta",
        "quarenta", "cinquenta", "cem", "mil",
    ];

    internal static readonly HashSet<string> French =
    [
        // articles, pronouns, determiners and apostrophe forms
        "le", "la", "les", "un", "une", "des", "du", "moi", "toi", "je",
        "tu", "il", "elle", "on", "nous", "vous", "ils", "elles", "ce",
        "me", "te", "se", "lui", "y", "cette", "ces", "son", "sa", "ses",
        "mon", "ma", "mes", "ton", "ta", "tes", "notre", "nos", "votre",
        "vos", "leur", "leurs", "quel", "quelle", "quels", "quelles", "qui",
        "que", "quoi", "dont", "c'est", "j'ai", "n'est", "qu'il", "d'accord",
        "s'il", "l'heure", "aujourd'hui", "j'avais", "j'aimerais", "n'ai",
        "n'a", "qu'elle", "qu'on", "l'ai", "d'un", "d'une", "c'était",

        // prepositions, conjunctions, adverbs
        "à", "de", "en", "dans", "sur", "sous", "avec", "sans", "pour", "par",
        "entre", "chez", "vers", "pendant", "depuis", "après", "avant",
        "contre", "selon", "comme", "au", "aux", "quand", "où", "pourquoi",
        "parce", "mais", "ou", "donc", "et", "ni", "si", "ne", "pas", "très",
        "beaucoup", "peu", "aussi", "enfin", "déjà", "encore", "toujours", "jamais",
        "souvent", "parfois", "maintenant", "ici", "là", "oui", "non", "cela",
        "ça", "rien", "personne", "trop", "car", "bien", "mal", "même", "autre",
        "tout", "toute", "tous", "toutes", "plus", "moins", "ainsi", "alors",

        // forms of common verbs
        "être", "suis", "es", "est", "sommes", "êtes", "sont", "était",
        "étaient", "été", "avoir", "ai", "as", "a", "avons", "avez", "ont",
        "avait", "avaient", "eu", "faire", "fais", "fait", "faisons",
        "faites", "font", "aller", "vais", "vas", "va", "allons", "allez",
        "vont", "pouvoir", "peux", "peut", "pouvons", "pouvez", "peuvent",
        "vouloir", "veux", "veut", "voulons", "voulez", "veulent", "voudrais",
        "dire", "dis", "dit", "disons", "dites", "disent", "parler", "parle",
        "parles", "parlons", "parlez", "parlent", "voir", "vois", "voit",
        "voyons", "voyez", "voient", "savoir", "sais", "sait", "savons",
        "savez", "savent", "venir", "viens", "vient", "venons", "venez",
        "viennent", "prendre", "prends", "prend", "prenons", "prenez",
        "prennent", "donner", "donne", "donnes", "donnons", "donnez",
        "donnent", "rester", "reste", "restes", "restons", "restez",
        "restent", "changer", "m'appelle", "attendez",

        // greetings, family and everyday speech
        "bonjour", "bonsoir", "salut", "revoir", "merci", "pardon", "plaît",
        "demain", "hier", "soir", "matin", "monsieur", "madame", "fils",
        "mère", "père", "bon", "bonne", "jour", "heure",

        // phone and medical words
        "téléphone", "numéro", "nom", "message", "bureau", "clinique",
        "infirmière", "assurance", "santé", "problème", "douleur", "tête",
        "médicament", "pharmacie", "ordonnance", "urgence", "médecin",
        "hôpital", "l'hôpital", "examen", "horaire", "consultation", "fille", "grave",
        "aide", "besoin",

        // days
        "lundi", "mardi", "mercredi", "jeudi", "vendredi", "samedi", "dimanche",

        // number words
        "zéro", "deux", "trois", "quatre", "cinq", "six", "sept", "huit",
        "neuf", "dix", "onze", "douze", "treize", "quatorze", "quinze",
        "seize", "vingt", "trente", "quarante", "cinquante", "cent", "mille",
    ];

    internal static readonly HashSet<string> German =
    [
        // articles, pronouns, determiners
        "der", "die", "das", "den", "dem", "des", "ein", "eine", "einer",
        "einem", "einen", "ihm", "ihn", "eines", "ich", "du", "er", "sie",
        "es", "wir", "ihr", "ihnen", "mich", "dich", "uns", "euch", "mir",
        "dir", "sich", "mein", "meine", "meinen", "dein", "deine", "sein",
        "ihre", "ihren", "unser", "unsere", "euer", "dieser", "diese",
        "dieses", "diesen", "diesem", "wer", "wen", "was", "welche", "kein",
        "keine", "keinen", "etwas", "alles", "alle", "man", "nichts",

        // prepositions, conjunctions, adverbs
        "und", "oder", "aber", "denn", "weil", "dass", "wenn", "als", "ob",
        "bis", "von", "zu", "zum", "zur", "vom", "im", "in", "ins", "am",
        "an", "auf", "für", "mit", "um", "durch", "gegen", "bei", "aus",
        "ohne", "nach", "über", "unter", "vor", "hinter", "seit", "während",
        "zwischen", "dann", "jetzt", "heute", "gestern", "morgen", "hier",
        "dort", "sehr", "mehr", "wenig", "nicht", "doch", "ja", "nein",
        "auch", "nur", "immer", "nie", "so", "wo", "wann", "wie", "noch",
        "schon", "wieder", "also", "da", "mal", "viel", "viele", "ganz",
        "vielleicht", "genau", "damit", "warum", "bitte", "danke",

        // forms of common verbs
        "sein", "ist", "sind", "war", "waren", "habe", "hast", "habt",
        "bin", "bist", "seid", "haben", "hat", "hatte", "werden", "wird",
        "wurde", "würde", "würden", "hätte", "kann", "können", "könnte",
        "könnten", "muss", "müssen", "soll", "sollen", "will", "wollen",
        "möchte", "möchten", "denke", "denkt", "sage", "sagt", "sagen",
        "gebe", "gibt", "gehe", "gehen", "geht", "komme", "kommen", "kommt",
        "mache", "machen", "macht", "sehe", "sieht", "weiß", "wissen",
        "brauche", "braucht", "ändere", "ändert", "frage", "ruft", "helfen",

        // greetings, family and everyday speech
        "guten", "gute", "gut", "tag", "abend", "nacht", "hallo", "hi",
        "tschüss", "entschuldigung", "herr", "frau", "vater", "mutter",
        "tochter", "sohn", "bruder", "schwester", "kind", "freund", "familie",

        // phone and medical words
        "telefon", "telefonnummer", "nummer", "name", "namen", "termin",
        "nachricht", "büro", "klinik", "krankenhaus", "apotheke", "arzt",
        "ärztin", "versicherung", "gesundheit", "problem", "schmerz",
        "schmerzen", "kopfschmerzen", "medikament", "tablette", "rezept",
        "notfall", "adresse", "hilfe",

        // days
        "montag", "dienstag", "mittwoch", "donnerstag", "freitag", "samstag",
        "sonntag",

        // number words
        "null", "eins", "zwei", "drei", "vier", "fünf", "sechs", "sieben",
        "acht", "neun", "zehn", "elf", "zwölf", "dreizehn", "vierzehn",
        "fünfzehn", "sechzehn", "siebzehn", "zwanzig", "dreißig", "vierzig",
        "fünfzig", "hundert", "tausend", "million",
    ];

    internal static readonly HashSet<string> Italian =
    [
        // articles, pronouns, determiners and apostrophe forms
        "il", "lo", "la", "i", "gli", "le", "un", "una", "uno", "dei", "delle",
        "al", "allo", "alla", "ai", "agli", "alle", "del", "dello", "della",
        "degli", "dal", "dalla", "nel", "nella", "sul", "sulla",
        "io", "tu", "lui", "lei", "noi", "voi", "loro", "mi", "ti", "ci", "vi",
        "si", "ne", "me", "te", "se", "mio", "mia", "tuo", "tua", "suo", "sua",
        "nostro", "nostra", "vostro", "vostra", "questo", "questa", "quello",
        "quella", "questi", "queste", "quanto", "quanti", "chi", "che", "cui",
        "quale", "quali", "ogni", "cosa", "cos'è", "qualcosa", "niente",
        "c'è", "c'era", "c'erano", "l'ho", "l'ha", "dell'ora", "dell'aeroporto",
        "dell'appuntamento", "dell'altra", "dell'altro", "un'altra", "dov'è",
        "dov'era", "com'è", "com'era", "all'ospedale", "all'appuntamento",
        "all'aeroporto", "l'altro", "un'ora", "d'accordo", "po'",

        // prepositions, conjunctions, adverbs
        "di", "a", "da", "in", "con", "su", "per", "tra", "fra", "senza",
        "sopra", "sotto", "davanti", "dietro", "dentro", "fuori", "verso",
        "contro", "durante", "fino", "prima", "dopo", "quando", "dove", "come",
        "perché", "però", "ma", "o", "e", "anche", "se", "non", "né", "sì",
        "no", "molto", "poco", "poca", "troppo", "più", "meno", "bene", "male",
        "mal", "sempre", "mai", "già", "ancora", "qui", "là", "oggi", "ieri",
        "domani", "ora", "tutto", "tutti", "tutta", "così", "allora", "quindi",
        "poi", "solo", "adesso",

        // forms of common verbs
        "essere", "sono", "sei", "è", "siamo", "siete", "era", "erano",
        "stato", "stata", "sto", "stai", "sta", "stanno", "avere", "ho",
        "hai", "ha", "abbiamo", "hanno", "avevo", "aveva", "fare", "faccio",
        "fai", "fa", "fanno", "devo", "devi", "deve", "dobbiamo", "andare",
        "vado", "vai", "va", "vanno", "potere", "posso", "puoi", "può",
        "possono", "volere", "voglio", "vuoi", "vuole", "vorrei", "vogliono",
        "dire", "dico", "dici", "dice", "dicono", "vedere", "vedo", "vedi",
        "vede", "sapere", "so", "sai", "sa", "cambiare", "cambio", "cambi",
        "cambia",

        // greetings, family and everyday speech
        "buongiorno", "buonasera", "salve", "ciao", "arrivederci", "grazie", "favore",
        "scusa", "scusi", "prego", "signore", "signora", "padre", "madre",
        "figlio", "figlia", "fratello", "sorella", "amico", "amica", "famiglia",

        // phone and medical words
        "telefono", "numero", "nome", "cognome", "appuntamento", "messaggio",
        "ufficio", "clinica", "ospedale", "farmacia", "medico", "dottore",
        "infermiere", "assicurazione", "salute", "problema", "dolore", "testa",
        "medicina", "ricetta",

        // days
        "lunedì", "martedì", "mercoledì", "giovedì", "venerdì", "sabato",
        "domenica",

        // number words
        "zero", "uno", "due", "tre", "quattro", "cinque", "sei", "sette",
        "otto", "nove", "dieci", "undici", "dodici", "tredici", "quattordici",
        "quindici", "venti", "trenta", "cento", "mille",
    ];

    internal static readonly HashSet<string> Danish =
    [
        // articles, pronouns, determiners
        "en", "et", "den", "det", "de", "jeg", "du", "han", "hun", "vi", "i",
        "mig", "dig", "ham", "hende", "os", "jer", "dem", "min", "mit", "mine",
        "din", "dit", "dine", "sin", "sit", "sine", "vores", "deres", "hans",
        "hendes", "denne", "dette", "disse", "hvilken", "hvilket", "hvilke",
        "hvem", "hvad", "hvor", "hvorfor", "ingen", "intet", "nogen", "nogle",
        "alle", "alt", "man", "noget", "ingenting", "mange",

        // prepositions, conjunctions, adverbs
        "og", "eller", "men", "for", "med", "uden", "til", "af", "på", "om",
        "op", "ned", "over", "under", "ved", "fra", "ind", "ud", "efter", "før",
        "siden", "mens", "fordi", "selvom", "hvis", "som", "end", "så", "sådan",
        "nu", "her", "der", "når", "da", "igen", "meget", "lidt", "gerne", "ikke",
        "nej", "ja", "også", "kun", "altid", "aldrig", "ofte", "godt", "dårligt",
        "god", "dårlig", "samme", "andre", "andet", "anden", "hvordan", "hvornår",
        "mere", "bare", "lige", "jo", "nok", "måske", "derfor", "hjem", "tilbage",
        "snart",

        // forms of common verbs
        "at", "være", "er", "var", "været", "have", "har", "havde", "haft",
        "blive", "bliver", "blev", "blevet", "kunne", "kan", "skulle", "skal",
        "vil", "ville", "må", "måtte", "gøre", "gør", "gjorde", "gjort",
        "sige", "siger", "sagde", "sagt", "tror", "synes", "hedder", "hjælpe",
        "give", "giver", "gav", "givet", "tage", "tager", "tog", "taget",
        "komme", "kommer", "kom", "kommet", "gå", "går", "gik", "gået", "se",
        "ser", "så", "set", "vide", "ved", "vidste", "vidst", "finde", "finder",
        "fandt", "fundet", "ændre", "ændrer", "ændrede", "ændret",

        // greetings, family and everyday speech
        "godmorgen", "goddag", "godaften", "godnat", "hej", "farvel", "tak",
        "værsgo", "undskyld", "velkommen", "herre", "frue", "far", "mor",
        "datter", "søn", "bror", "søster", "barn", "børn", "familie", "hus",
        "arbejde", "dag", "aften", "nat",

        // phone and medical words
        "telefon", "telefonnummer", "nummer", "navn", "aftale", "besked",
        "kontor", "klinik", "hospital", "apotek", "læge", "sygeplejerske",
        "forsikring", "sundhed", "problem", "smerte", "smerter", "hovedpine",
        "ondt", "medicin", "tablet", "recept", "hoved", "hovedet", "hjælp",

        // days
        "mandag", "tirsdag", "onsdag", "torsdag", "fredag", "lørdag", "søndag",

        // number words
        "nul", "én", "to", "tre", "fire", "fem", "seks", "syv", "otte",
        "ni", "ti", "elleve", "tolv", "tretten", "fjorten", "femten", "tyve",
        "tredive", "hundrede", "tusinde",
    ];

    internal static readonly HashSet<string> EnglishExtra =
    [
        "a", "i", "no", "me", "he", "son", "has", "once", "come", "hospital", "doctor",
    ];

    internal static readonly HashSet<string> SpanishExtra =
    [
        "a", "no", "me", "he", "son", "has", "once", "come", "del", "al",
        "su", "sus", "sí", "qué", "cómo", "usted", "nosotros", "ha", "han",
        "ser", "estar", "tener", "hacer", "muy", "ya", "sin", "sobre",
        "entre", "otro", "otra",
    ];
}
