using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Wino.Core.Domain;
using Wino.Mail.ViewModels.Suggestions;

namespace Wino.Mail.WinUI.Controls.Suggestions;

/// <summary>
/// The quiet line of the Preview style for one <see cref="SmartSuggestionSource"/>. It decides nothing; the
/// ViewModel owns the suggestion. It appears with a short fade and disappears at once, and its text is replaced in
/// place, so the line never blanks between two results.
/// </summary>
public sealed partial class SuggestionPreviewLine : UserControl
{
    private SmartSuggestionSource? _observed;

    [GeneratedDependencyProperty]
    public partial SmartSuggestionSource? Source { get; set; }

    [GeneratedDependencyProperty(DefaultValue = "")]
    public partial string LineTooltip { get; set; }

    public SuggestionPreviewLine()
    {
        InitializeComponent();
    }

    /// <summary>Puts keyboard focus on the line, for the presenter after the review popup closes.</summary>
    public bool FocusLine() => LineRoot.Visibility == Visibility.Visible && LineButton.Focus(FocusState.Programmatic);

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

        UpdateLine(animate: false);
    }

    private void SourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SmartSuggestionSource.IsLineVisible) or nameof(SmartSuggestionSource.LineText))
            UpdateLine(animate: true);
    }

    private void UpdateLine(bool animate)
    {
        if (_observed is not { IsLineVisible: true } observed)
        {
            LineTooltip = string.Empty;
            LineRoot.Visibility = Visibility.Collapsed;
            LineRoot.Opacity = 0;
            return;
        }

        LineTooltip = string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_LineTooltipFormat, observed.LineText);

        if (LineRoot.Visibility == Visibility.Visible)
            return;

        var fades = animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        LineRoot.Opacity = fades ? 0 : 1;
        LineRoot.Visibility = Visibility.Visible;

        if (fades)
            DispatcherQueue.TryEnqueue(() => LineRoot.Opacity = 1);
    }
}
