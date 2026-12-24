using System.Globalization;

namespace CaptionStudio.App.Services.Workers;

/// <summary>The complete command line supplied to one caption worker.</summary>
/// <param name="WorkerId">The stable identifier of the worker.</param>
/// <param name="Port">The loopback port used by the worker.</param>
/// <param name="Token">The one-time worker token.</param>
/// <param name="Language">The Live Captions language tag.</param>
/// <param name="Sandboxed">Whether the worker runs inside a sandbox.</param>
public sealed record WorkerArguments(
    string WorkerId,
    int Port,
    string Token,
    string Language,
    bool Sandboxed)
{
    private const string WorkerOption = "--caption-worker";

    /// <summary>Serializes this worker configuration to command-line arguments.</summary>
    public string[] ToArguments()
    {
        var arguments = new List<string>
        {
            WorkerOption,
            "--id", WorkerId,
            "--port", Port.ToString(CultureInfo.InvariantCulture),
            "--token", Token,
            "--language", Language,
        };
        if (Sandboxed)
        {
            arguments.Add("--sandboxed");
        }

        return arguments.ToArray();
    }

    /// <summary>
    /// Parses exactly one complete worker command line. Required options must
    /// occur once; <c>--sandboxed</c> is optional and may not be repeated.
    /// </summary>
    public static bool TryParse(IReadOnlyList<string> args, out WorkerArguments? arguments)
    {
        arguments = null;
        if (args is null || !IsWorker(args))
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? workerId = null;
        string? portText = null;
        string? token = null;
        string? language = null;
        bool sandboxed = false;

        for (int i = 1; i < args.Count; i++)
        {
            string option = args[i];
            if (option is null || !seen.Add(option))
            {
                return false;
            }

            if (option == "--sandboxed")
            {
                sandboxed = true;
                continue;
            }

            if (option is not ("--id" or "--port" or "--token" or "--language") ||
                i + 1 >= args.Count)
            {
                return false;
            }

            string value = args[++i];
            if (string.IsNullOrEmpty(value) || value.StartsWith("--", StringComparison.Ordinal))
            {
                return false;
            }

            switch (option)
            {
                case "--id":
                    workerId = value;
                    break;
                case "--port":
                    portText = value;
                    break;
                case "--token":
                    token = value;
                    break;
                case "--language":
                    language = value;
                    break;
            }
        }

        if (!seen.Contains("--id") || !seen.Contains("--port") ||
            !seen.Contains("--token") || !seen.Contains("--language") ||
            string.IsNullOrWhiteSpace(workerId) ||
            token is null || language is null ||
            !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            port is < 1 or > 65535 ||
            !IsValidToken(token) ||
            !IsValidLanguage(language))
        {
            return false;
        }

        arguments = new WorkerArguments(workerId, port, token, language, sandboxed);
        return true;
    }

    /// <summary>Whether the first argument identifies a caption worker.</summary>
    public static bool IsWorker(IReadOnlyList<string> args) =>
        args is not null && args.Count > 0 && args[0] == WorkerOption;

    private static bool IsValidToken(string? token)
    {
        if (token is null || token.Length != 64)
        {
            return false;
        }

        foreach (char c in token)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidLanguage(string? language)
    {
        if (string.IsNullOrEmpty(language))
        {
            return false;
        }

        bool hasLetter = false;
        foreach (char c in language)
        {
            if (char.IsLetter(c))
            {
                hasLetter = true;
            }
            else if (c != '-')
            {
                return false;
            }
        }

        return hasLetter;
    }
}
