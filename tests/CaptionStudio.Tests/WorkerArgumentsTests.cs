using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Tests for the strict caption-worker command-line representation.</summary>
public class WorkerArgumentsTests
{
    private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ToArguments_NonSandboxed_EmitsExactShape()
    {
        var arguments = new WorkerArguments("english", 12345, Token, "en-US", false);

        Assert.Equal(
            ["--caption-worker", "--id", "english", "--port", "12345", "--token", Token,
                "--language", "en-US"],
            arguments.ToArguments());
    }

    [Fact]
    public void ToArguments_Sandboxed_AppendsFlag()
    {
        var arguments = new WorkerArguments("spanish", 1, Token, "es-MX", true);

        Assert.Equal(
            ["--caption-worker", "--id", "spanish", "--port", "1", "--token", Token,
                "--language", "es-MX", "--sandboxed"],
            arguments.ToArguments());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryParse_RoundTripsValidArguments(bool sandboxed)
    {
        var expected = new WorkerArguments("worker-1", 65535, Token.ToUpperInvariant(), "EN-us", sandboxed);

        bool parsed = WorkerArguments.TryParse(expected.ToArguments(), out var actual);

        Assert.True(parsed);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void IsWorker_ChecksOnlyTheFirstArgument()
    {
        Assert.True(WorkerArguments.IsWorker(["--caption-worker"]));
        Assert.False(WorkerArguments.IsWorker([]));
        Assert.False(WorkerArguments.IsWorker(["--id", "--caption-worker"]));
        Assert.False(WorkerArguments.IsWorker(["--Caption-Worker"]));
        Assert.False(WorkerArguments.IsWorker(null!));
    }

    [Fact]
    public void TryParse_MissingWorkerMarker_ReturnsFalseAndNull()
    {
        string[] args = ValidArguments();
        args = args.Skip(1).ToArray();

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Theory]
    [InlineData("--id")]
    [InlineData("--port")]
    [InlineData("--token")]
    [InlineData("--language")]
    public void TryParse_MissingRequiredOption_ReturnsFalse(string missing)
    {
        var args = ValidArguments().ToList();
        int optionIndex = args.IndexOf(missing);
        args.RemoveAt(optionIndex + 1);
        args.RemoveAt(optionIndex);

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Fact]
    public void TryParse_UnknownOption_ReturnsFalse()
    {
        var args = ValidArguments().ToList();
        args.Add("--unknown");
        args.Add("value");

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Theory]
    [InlineData("--id")]
    [InlineData("--port")]
    [InlineData("--token")]
    [InlineData("--language")]
    public void TryParse_RepeatedValuedOption_ReturnsFalse(string option)
    {
        var args = ValidArguments().ToList();
        int index = args.IndexOf(option);
        args.InsertRange(args.Count, [option, "duplicate"]);

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Fact]
    public void TryParse_RepeatedSandboxedOption_ReturnsFalse()
    {
        var args = ValidArguments(sandboxed: true).ToList();
        args.Add("--sandboxed");

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Theory]
    [InlineData("--id")]
    [InlineData("--port")]
    [InlineData("--token")]
    [InlineData("--language")]
    public void TryParse_MissingOptionValue_ReturnsFalse(string option)
    {
        string[] args = ["--caption-worker", option];

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Fact]
    public void TryParse_OptionUsedAsAnotherOptionsValue_ReturnsFalse()
    {
        var args = ValidArguments().ToList();
        args[args.IndexOf("--id") + 1] = "--port";

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("abc")]
    [InlineData("+123")]
    [InlineData(" 123")]
    public void TryParse_InvalidPort_ReturnsFalse(string port)
    {
        var args = ValidArguments().ToList();
        args[args.IndexOf("--port") + 1] = port;

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Theory]
    [InlineData(63)]
    [InlineData(65)]
    public void TryParse_WrongTokenLength_ReturnsFalse(int length)
    {
        var args = ValidArguments().ToList();
        args[args.IndexOf("--token") + 1] = new string('a', length);

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Fact]
    public void TryParse_NonHexToken_ReturnsFalse()
    {
        var args = ValidArguments().ToList();
        args[args.IndexOf("--token") + 1] = new string('g', 64);

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("---")]
    [InlineData("en_US")]
    [InlineData("en US")]
    [InlineData("en1")]
    [InlineData("en-US!")]
    public void TryParse_InvalidLanguage_ReturnsFalse(string language)
    {
        var args = ValidArguments().ToList();
        args[args.IndexOf("--language") + 1] = language;

        Assert.False(WorkerArguments.TryParse(args, out var parsed));
        Assert.Null(parsed);
    }

    [Fact]
    public void TryParse_NullArguments_ReturnsFalse()
    {
        Assert.False(WorkerArguments.TryParse(null!, out var parsed));
        Assert.Null(parsed);
    }

    private static string[] ValidArguments(bool sandboxed = false) =>
        new WorkerArguments("worker", 12345, Token, "en-US", sandboxed).ToArguments();
}
