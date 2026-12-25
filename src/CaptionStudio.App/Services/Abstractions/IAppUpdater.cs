namespace CaptionStudio.App.Services.Abstractions;

public enum UpdateCheckResult
{
    UpToDate,
    Available,
    NoRelease,
    NoInternet,
    Failed,
}

public record AppUpdate(Version Version, Uri Address, string Sha256);

public record UpdateCheck(UpdateCheckResult Result, AppUpdate? Update);

public interface IAppUpdater
{
    Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken);

    Task<string?> DownloadAsync(AppUpdate update, CancellationToken cancellationToken);
}
