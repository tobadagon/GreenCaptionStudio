using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

public sealed class LiveSessionViewModelTests
{
    [Fact]
    public void CaptionsOnlyStartsFalseAndCommandAlwaysTogglesIt()
    {
        var viewModel = CreateLiveSessionViewModel();

        Assert.False(viewModel.IsCaptionsOnly);
        Assert.True(viewModel.ToggleCaptionsOnlyCommand.CanExecute(null));

        viewModel.ToggleCaptionsOnlyCommand.Execute(null);

        Assert.True(viewModel.IsCaptionsOnly);
        Assert.True(viewModel.ToggleCaptionsOnlyCommand.CanExecute(null));

        viewModel.ToggleCaptionsOnlyCommand.Execute(null);

        Assert.False(viewModel.IsCaptionsOnly);
    }

    [Fact]
    public void CaptionsOnlyRaisesPropertyChanged()
    {
        var viewModel = CreateLiveSessionViewModel();
        string? propertyName = null;
        viewModel.PropertyChanged += (_, args) => propertyName = args.PropertyName;

        viewModel.IsCaptionsOnly = true;

        Assert.Equal(nameof(LiveSessionViewModel.IsCaptionsOnly), propertyName);
    }

    [Fact]
    public void SelectingAnotherPageTurnsOffCaptionsOnly()
    {
        var viewModel = CreateMainViewModel();
        viewModel.LiveSession.IsCaptionsOnly = true;

        viewModel.SelectedNavigationItem = viewModel.NavigationItems.Single(item => item.Id == "settings");

        Assert.False(viewModel.LiveSession.IsCaptionsOnly);
    }

    [Fact]
    public void SelectingLiveSessionKeepsCaptionsOnly()
    {
        var viewModel = CreateMainViewModel();
        viewModel.SelectedNavigationItem = viewModel.NavigationItems.Single(item => item.Id == "diagnostics");
        viewModel.LiveSession.IsCaptionsOnly = true;

        viewModel.SelectedNavigationItem = viewModel.NavigationItems[0];

        Assert.True(viewModel.LiveSession.IsCaptionsOnly);
    }

    private static LiveSessionViewModel CreateLiveSessionViewModel()
    {
        var conversation = (ConversationViewModel)RuntimeHelpers.GetUninitializedObject(typeof(ConversationViewModel));
        var session = (SessionViewModel)RuntimeHelpers.GetUninitializedObject(typeof(SessionViewModel));
        return new LiveSessionViewModel(conversation, session);
    }

    private static MainViewModel CreateMainViewModel()
    {
        var config = (AppConfig)RuntimeHelpers.GetUninitializedObject(typeof(AppConfig));
        var discovery = DispatchProxy.Create<IEnvironmentDiscovery, DefaultProxy>();
        var settings = (SettingsViewModel)RuntimeHelpers.GetUninitializedObject(typeof(SettingsViewModel));
        var clipboard = DispatchProxy.Create<IClipboardService, DefaultProxy>();

        return new MainViewModel(config, discovery, settings, clipboard, null, "Unavailable", _ => { });
    }
}

public class DefaultProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.ReturnType == typeof(void))
        {
            return null;
        }

        return targetMethod?.ReturnType.IsValueType == true
            ? Activator.CreateInstance(targetMethod.ReturnType)
            : null;
    }
}
