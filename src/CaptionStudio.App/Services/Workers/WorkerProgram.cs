using System.IO;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.Services.Processes;

namespace CaptionStudio.App.Services.Workers;

/// <summary>The entry point for a caption-worker process.</summary>
public static class WorkerProgram
{
    /// <summary>Runs a worker command line and returns its process exit code.</summary>
    /// <param name="args">The complete command-line arguments.</param>
    /// <returns>Two for an invalid command line, otherwise the worker result.</returns>
    public static async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        if (!WorkerArguments.TryParse(args, out WorkerArguments? parsed) || parsed is null)
        {
            return 2;
        }

        string enginePath = Path.Combine(Environment.SystemDirectory, "LiveCaptions.exe");
        var starter = new SystemProcessStarter();
        var probe = new SystemProcessProbe();
        var terminator = new SystemProcessTerminator();
        var ledger = new OwnedProcessLedger(probe, terminator, [enginePath]);
        var windows = new UiaWindowSource();
        var sandbox = new SandboxieCheck();
        var languages = new RegistryCaptionLanguageStore(sandbox);
        var engine = new LiveCaptionsEngine(
            enginePath,
            parsed.Language,
            parsed.Sandboxed,
            starter,
            probe,
            ledger,
            windows,
            languages,
            sandbox,
            TimeProvider.System);
        var worker = new CaptionWorker(
            parsed.WorkerId,
            engine,
            windows,
            TimeProvider.System,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromSeconds(15),
            new EngineWindowControl());

        return await worker.RunAsync(parsed.Port, parsed.Token, CancellationToken.None).ConfigureAwait(false);
    }
}
