namespace CaptionStudio.App.ViewModels;

/// <summary>Sidebar navigation entry, bound to the view model it displays.</summary>
/// <param name="Id">Stable identifier.</param>
/// <param name="Title">Text shown in the sidebar.</param>
/// <param name="ViewModel">The view model rendered in the main content area.</param>
public sealed record NavigationItem(string Id, string Title, ViewModelBase ViewModel);