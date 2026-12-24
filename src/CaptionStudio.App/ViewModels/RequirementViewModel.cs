using System.Windows.Input;

namespace CaptionStudio.App.ViewModels;

/// <summary>One requirement shown in the "What this app needs" list.</summary>
public sealed class RequirementViewModel : ViewModelBase
{
    private string _name;
    private bool _isReady;
    private string _detail = string.Empty;
    private string? _actionText;
    private ICommand? _actionCommand;
    private string? _websiteText;
    private ICommand? _websiteCommand;

    internal RequirementViewModel(string name) => _name = name;

    public string Name
    {
        get => _name;
        internal set => SetProperty(ref _name, value);
    }

    public bool IsReady
    {
        get => _isReady;
        internal set => SetProperty(ref _isReady, value);
    }

    public string Detail
    {
        get => _detail;
        internal set => SetProperty(ref _detail, value);
    }

    public string? ActionText
    {
        get => _actionText;
        internal set => SetProperty(ref _actionText, value);
    }

    public ICommand? ActionCommand
    {
        get => _actionCommand;
        internal set => SetProperty(ref _actionCommand, value);
    }

    public string? WebsiteText
    {
        get => _websiteText;
        internal set => SetProperty(ref _websiteText, value);
    }

    public ICommand? WebsiteCommand
    {
        get => _websiteCommand;
        internal set => SetProperty(ref _websiteCommand, value);
    }
}
