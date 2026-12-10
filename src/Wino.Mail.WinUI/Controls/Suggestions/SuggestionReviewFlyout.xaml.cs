using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Wino.Mail.ViewModels.Suggestions;
using WinRT;

namespace Wino.Mail.WinUI.Controls.Suggestions;

/// <summary>
/// The content of the review popup for one <see cref="SmartSuggestionSource"/>. <see cref="SuggestionPresenter"/>
/// hosts it in a flyout under (or above) the input.
/// </summary>
public sealed partial class SuggestionReviewFlyout : UserControl
{
    [GeneratedDependencyProperty]
    public partial SmartSuggestionSource? Source { get; set; }

    /// <summary>The check boxes apply at once; false in the Review style, where Done applies them.</summary>
    [GeneratedDependencyProperty(DefaultValue = true)]
    public partial bool IsLive { get; set; }

    public SuggestionReviewFlyout()
    {
        InitializeComponent();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || Source is not { } source)
            return;

        e.Handled = true;
        source.CompleteReviewCommand.Execute(null);
    }

    [DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        // ItemsRepeater leaves DataContext unset on these rows; the row's item travels in Tag.
        if ((sender as FrameworkElement)?.Tag is SuggestionItemViewModel item)
            Source?.MuteItemCommand.Execute(item);
    }
}
