#nullable enable
using System.IO;
using System.Text.Json;
using System.Windows;

namespace CaptionStudio.App.Views;

public record SavedWindow(double Left, double Top, double Width, double Height);

public record SavedPlacement(SavedWindow? FullView, SavedWindow? CaptionsOnly, bool IsMaximized);

public sealed class WindowPlacementStore
{
    private readonly string _filePath;

    public WindowPlacementStore(string filePath) => _filePath = filePath;

    public SavedPlacement? Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return null;
            return JsonSerializer.Deserialize<SavedPlacement>(File.ReadAllText(_filePath));
        }
        catch
        {
            return null;
        }
    }

    public void Save(SavedPlacement placement)
    {
        string? temporaryPath = null;
        try
        {
            var folder = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);

            temporaryPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(placement));
            File.Move(temporaryPath, _filePath, true);
            temporaryPath = null;
        }
        catch
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch
                {
                }
            }
        }
    }

    public static Rect? Fit(SavedWindow? saved, Size minimum, Rect screens)
    {
        if (saved is null ||
            !double.IsFinite(saved.Left) ||
            !double.IsFinite(saved.Top) ||
            !double.IsFinite(saved.Width) ||
            !double.IsFinite(saved.Height) ||
            saved.Width <= 0 ||
            saved.Height <= 0)
            return null;

        var width = Math.Min(screens.Width, Math.Max(minimum.Width, saved.Width));
        var height = Math.Min(screens.Height, Math.Max(minimum.Height, saved.Height));
        var left = Math.Max(screens.Left, Math.Min(saved.Left, screens.Right - width));
        var top = Math.Max(screens.Top, Math.Min(saved.Top, screens.Bottom - height));
        return new Rect(left, top, width, height);
    }
}
