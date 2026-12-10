using System.ComponentModel;
using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Wino.Mail.ViewModels.Suggestions;

namespace Wino.Mail.WinUI.Controls.Suggestions;

/// <summary>
/// The page-level line for one <see cref="SmartSuggestionSource"/>: what was found, with Apply, Dismiss and Undo.
/// It decides nothing; the ViewModel owns the suggestion.
/// </summary>
public sealed partial class SuggestionStrip : UserControl
{
    private SmartSuggestionSource? _observed;

    [GeneratedDependencyProperty]
    public partial SmartSuggestionSource? Source { get; set; }

    public SuggestionStrip()
    {
        InitializeComponent();
    }

    partial void OnSourceChanged(SmartSuggestionSource? newValue)
    {
        if (IsLoaded)
            Observe(newValue);
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => Observe(Source);

    private void OnUnloaded(object sender, RoutedEventArgs e) => Observe(null);

    private void Observe(SmartSuggestionSource? source)
    {
        if (ReferenceEquals(_observed, source))
            return;

        if (_observed is not null)
            _observed.PropertyChanged -= SourcePropertyChanged;

        _observed = source;

        if (source is not null)
            source.PropertyChanged += SourcePropertyChanged;
    }

    private void SourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SmartSuggestionSource.Message) || _observed is not { IsStripVisible: true })
            return;

        // After the binding wrote the new text, so a screen reader reads the current line.
        DispatcherQueue.TryEnqueue(() => FrameworkElementAutomationPeer.FromElement(MessageText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
    }
}
