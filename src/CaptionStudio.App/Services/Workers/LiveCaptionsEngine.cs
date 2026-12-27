using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Processes;

namespace CaptionStudio.App.Services.Workers;

/// <summary>
/// Starts one Live Captions engine and owns only the process returned by that
/// start operation. The ownership ledger is the sole route used to stop it.
/// </summary>
public sealed class LiveCaptionsEngine : ICaptionEngine
{
    private const string SandboxMismatchMessage =
        "The caption worker is not running where it should.";
    private const string ExistingWindowMessage =
        "Live Captions is already open. Close it, then press Start again.";
    private const string SandboxLanguageFailureMessage =
        "The language of Live Captions in the sandbox could not be set.";
    private const string StartFailureMessage = "Live Captions could not be started.";
    private const string AdmissionFailureMessage =
        "Live Captions opened but could not be checked. Close it, then press Start again.";

    private readonly string _enginePath;
    private readonly string _language;
    private readonly bool _sandboxed;
    private readonly IProcessStarter _starter;
    private readonly IProcessProbe _probe;
    private readonly OwnedProcessLedger _ledger;
    private readonly IUiaWindowSource _windows;
    private readonly ICaptionLanguageStore _languages;
    private readonly ISandboxCheck _sandbox;
    private readonly TimeProvider _time;
    private readonly Action<TimeSpan> _wait;

    private bool _processStarted;
    private int? _admittedProcessId;
    private DateTime? _processStartTimeUtc;
    private bool _stopRequested;

    /// <summary>Creates an engine controller for one requested language and environment.</summary>
    public LiveCaptionsEngine(
        string enginePath,
        string language,
        bool sandboxed,
        IProcessStarter starter,
        IProcessProbe probe,
        OwnedProcessLedger ledger,
        IUiaWindowSource windows,
        ICaptionLanguageStore languages,
        ISandboxCheck sandbox,
        TimeProvider time,
        Action<TimeSpan>? wait = null)
    {
        ArgumentNullException.ThrowIfNull(enginePath);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(starter);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(languages);
        ArgumentNullException.ThrowIfNull(sandbox);
        ArgumentNullException.ThrowIfNull(time);

        _enginePath = enginePath;
        _language = language;
        _sandboxed = sandboxed;
        _starter = starter;
        _probe = probe;
        _ledger = ledger;
        _windows = windows;
        _languages = languages;
        _sandbox = sandbox;
        _time = time;
        _wait = wait ?? (delay => Thread.Sleep(delay));
    }

    /// <inheritdoc/>
    public int Start()
    {
        if (_processStarted)
        {
            throw new InvalidOperationException("Live Captions has already been started.");
        }

        // These checks deliberately happen before taking the launch timestamp
        // or starting a process. A failed check must not have side effects.
        if (_sandboxed != _sandbox.IsSandboxed)
        {
            throw new InvalidOperationException(SandboxMismatchMessage);
        }

        if (!_sandboxed && _windows.FindCaptionWindow(null) is not null)
        {
            throw new InvalidOperationException(ExistingWindowMessage);
        }

        if (!EnsureLanguage())
        {
            throw new InvalidOperationException(_sandboxed
                ? SandboxLanguageFailureMessage
                : OutsideSandboxLanguageFailureMessage());
        }

        // The ledger uses this timestamp to reject a process that was already
        // running. Take it immediately before the start, with no arguments.
        DateTime launchRequestedUtc = _time.GetUtcNow().UtcDateTime;
        int processId;
        try
        {
            processId = _starter.Start(_enginePath, Array.Empty<string>());
        }
        catch (Exception)
        {
            // Do not expose the starter's exception: it can contain paths or
            // other details that are not useful to the user.
            throw new InvalidOperationException(StartFailureMessage);
        }

        // Once the starter returned an id, do not start a second process if
        // admission fails. The id is not considered owned until Admit accepts it.
        _processStarted = true;
        AdmitResult admission;
        try
        {
            admission = _ledger.Admit(processId, "live-captions", launchRequestedUtc);
            for (int retry = 0;
                 retry < 40 && admission == AdmitResult.RefusedIdentityUnreadable;
                 retry++)
            {
                _wait(TimeSpan.FromMilliseconds(50));
                admission = _ledger.Admit(processId, "live-captions", launchRequestedUtc);
            }
        }
        catch (Exception)
        {
            throw new InvalidOperationException(StartFailureMessage);
        }

        if (admission != AdmitResult.Admitted)
        {
            // In particular, never call Stop here: an unadmitted process is not
            // owned by this engine and must be left alone.
            throw new InvalidOperationException(AdmissionFailureMessage);
        }

        _admittedProcessId = processId;
        try
        {
            // Admit stores its own identity internally. Probe once more to retain
            // the start time used by HasExited to detect PID reuse.
            _processStartTimeUtc = _probe.TryGet(processId)?.StartTimeUtc;
        }
        catch (Exception)
        {
            // An unreadable identity is unknown, not evidence that the process
            // exited. Keep the admitted id so Stop can still use the ledger.
            _processStartTimeUtc = null;
        }

        return processId;
    }

    /// <inheritdoc/>
    public bool HasExited
    {
        get
        {
            if (_admittedProcessId is not int processId)
            {
                return true;
            }

            ProcessIdentity? identity;
            try
            {
                identity = _probe.TryGet(processId);
            }
            catch (Exception)
            {
                // If the live identity cannot be read, do not claim that the
                // process exited.
                return false;
            }

            if (identity is null)
            {
                return true;
            }

            // A missing expected or actual start time is unknown. It must not
            // be interpreted as a match or as proof that the process exited.
            return _processStartTimeUtc is DateTime expected &&
                   identity.StartTimeUtc is DateTime actual &&
                   actual != expected;
        }
    }

    /// <inheritdoc/>
    public void Stop()
    {
        if (_admittedProcessId is not int processId || _stopRequested)
        {
            return;
        }

        // Mark it before calling the ledger so even a throwing ledger cannot
        // result in a second termination request.
        _stopRequested = true;
        _ledger.Stop(processId);
    }

    private bool EnsureLanguage()
    {
        try
        {
            string? current = _languages.Read();
            bool matches = _sandboxed
                ? string.Equals(current, _language, StringComparison.OrdinalIgnoreCase)
                : LanguageMatches(current, _language);
            if (matches)
            {
                return true;
            }

            if (!_sandboxed)
            {
                // The host registry belongs to the user. Never write it from
                // the non-sandboxed worker, even when the language is wrong.
                return false;
            }

            _languages.Write(_language);
            current = _languages.Read();
            return string.Equals(current, _language, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            // Language-store failures are presented by Start as the appropriate
            // language error, and no process is started after a false result.
            return false;
        }
    }

    private string OutsideSandboxLanguageFailureMessage()
    {
        string? primary = PrimaryLanguage(_language);
        string languageName = CaptionLanguages.All
            .FirstOrDefault(language =>
                string.Equals(language.Language, primary, StringComparison.OrdinalIgnoreCase))
            ?.ShortName ?? _language;

        return $"Live Captions is set to another language. Set it to {languageName} in its settings, then press Start again.";
    }

    private static bool LanguageMatches(string? actual, string requested)
    {
        string? actualPrimary = PrimaryLanguage(actual);
        string? requestedPrimary = PrimaryLanguage(requested);
        return actualPrimary is not null && requestedPrimary is not null &&
               string.Equals(actualPrimary, requestedPrimary, StringComparison.OrdinalIgnoreCase);
    }

    private static string? PrimaryLanguage(string? language)
    {
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        int separator = language.IndexOf('-');
        string primary = separator < 0 ? language : language[..separator];
        return primary.Length == 0 ? null : primary;
    }
}
