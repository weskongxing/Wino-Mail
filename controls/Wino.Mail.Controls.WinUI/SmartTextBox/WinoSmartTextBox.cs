using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Wino.AI;
using Wino.Mail.Controls.AccountIcon;

namespace Wino.Mail.Controls.SmartTextBox;

/// <summary>
/// A text box that asks a <see cref="ITextAnalyzer"/> what its text contains after a pause in typing and shows each
/// recognized detail as a removable chip under the text. It decides nothing: the page or ViewModel reads
/// <see cref="Analysis"/> and chooses what to fill. Without an analyzer, or when the analyzer returns nothing, it is a
/// plain text box.
/// </summary>
public sealed partial class WinoSmartTextBox : TextBox
{
    private const string AnnouncementActivityId = "WinoSmartTextBoxDetails";

    private static readonly EntityKind[] TitleKinds =
    [
        EntityKind.Date, EntityKind.Time, EntityKind.DateRange, EntityKind.TimeRange,
        EntityKind.Duration, EntityKind.Recurrence, EntityKind.Priority
    ];

    private readonly HashSet<EntityKind> _dismissedKinds = [];
    private CancellationTokenSource? _pendingAnalysis;
    private TextAnalysis _rawAnalysis = TextAnalysis.Empty;
    private StackPanel? _chipPanel;
    private int _announcedCount;

    public WinoSmartTextBox()
    {
        TextChanged += SmartTextChanged;
    }

    /// <summary>Raised on the UI thread when <see cref="Analysis"/> changes, also when a chip is removed.</summary>
    public event EventHandler? AnalysisChanged;

    /// <summary>The analyzer, usually Wino's <c>ILocalAiService</c>. Null keeps the box plain.</summary>
    public ITextAnalyzer? Analyzer { get; set; }

    /// <summary>The user's clock, time zone and languages, with "now" as the reference.</summary>
    public Func<AnalysisContext>? ContextProvider { get; set; }

    public AnalyzerProfile Profile { get; set; } = AnalyzerProfile.QuickAdd;

    /// <summary>The visible text of a chip; null or an empty string shows the recognized text itself.</summary>
    public Func<TextEntity, AnalysisContext, string?>? ChipLabelProvider { get; set; }

    /// <summary>The last analysis without the dismissed kinds. Its CleanTitle is null when a dismissed detail would have left the title.</summary>
    public TextAnalysis Analysis { get; private set; } = TextAnalysis.Empty;

    /// <summary>The text <see cref="Analysis"/> belongs to.</summary>
    public string AnalyzedText { get; private set; } = string.Empty;

    /// <summary>Kinds the user removed; they stay removed until the text is cleared.</summary>
    public IReadOnlyCollection<EntityKind> DismissedKinds => _dismissedKinds;

    [GeneratedDependencyProperty(DefaultValue = 250)]
    public partial int DebounceMilliseconds { get; set; }

    /// <summary>The automation name of a chip; {0} is its label.</summary>
    [GeneratedDependencyProperty(DefaultValue = "{0}, remove")]
    public partial string RemoveChipNameFormat { get; set; }

    /// <summary>Announced when several details are recognized; {0} is the count.</summary>
    [GeneratedDependencyProperty(DefaultValue = "{0} details recognized")]
    public partial string RecognizedCountFormat { get; set; }

    /// <summary>Announced when one detail is recognized.</summary>
    [GeneratedDependencyProperty(DefaultValue = "1 detail recognized")]
    public partial string RecognizedOneText { get; set; }

    /// <summary>Removes a recognized detail, and every later one of its kind, for this text.</summary>
    public void Dismiss(TextEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        if (!_dismissedKinds.Add(entity.Kind))
            return;

        Publish(AnalyzedText, _rawAnalysis);
    }

    /// <summary>Analyzes the current text now unless it was already analyzed, for a submit that comes before the pause ends.</summary>
    public async Task<TextAnalysis> AnalyzeNowAsync()
    {
        var text = Text ?? string.Empty;
        if (string.Equals(text, AnalyzedText, StringComparison.Ordinal))
            return Analysis;

        var cancellation = RestartPendingAnalysis();
        try
        {
            var analysis = await AnalyzeCoreAsync(text, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
                Publish(text, analysis);
        }
        catch (OperationCanceledException)
        {
        }

        return string.Equals(text, AnalyzedText, StringComparison.Ordinal) ? Analysis : TextAnalysis.Empty;
    }

    private void SmartTextChanged(object sender, TextChangedEventArgs e)
    {
        var text = Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            RestartPendingAnalysis();
            _dismissedKinds.Clear();
            Publish(text, TextAnalysis.Empty);
            return;
        }

        if (Analyzer is null || string.Equals(text, AnalyzedText, StringComparison.Ordinal))
            return;

        _ = AnalyzeAfterPauseAsync(text, RestartPendingAnalysis());
    }

    private async Task AnalyzeAfterPauseAsync(string text, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(Math.Max(0, DebounceMilliseconds), cancellation.Token);
            var analysis = await AnalyzeCoreAsync(text, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
                Publish(text, analysis);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<TextAnalysis> AnalyzeCoreAsync(string text, CancellationToken cancellationToken)
    {
        if (Analyzer is not { } analyzer || ContextProvider is not { } contextProvider || string.IsNullOrWhiteSpace(text))
            return TextAnalysis.Empty;

        try
        {
            return await analyzer.AnalyzeAsync(new TextAnalysisRequest(text, Profile, contextProvider()), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // The analyzer contract never throws on content; a host fault leaves the box plain.
            return TextAnalysis.Empty;
        }
    }

    private CancellationTokenSource RestartPendingAnalysis()
    {
        _pendingAnalysis?.Cancel();
        _pendingAnalysis?.Dispose();
        _pendingAnalysis = new CancellationTokenSource();
        return _pendingAnalysis;
    }

    private void Publish(string text, TextAnalysis rawAnalysis)
    {
        _rawAnalysis = rawAnalysis;
        AnalyzedText = text;
        Analysis = WithoutDismissed(rawAnalysis);

        UpdateChips();
        Announce(Analysis.Entities.Count);
        AnalysisChanged?.Invoke(this, EventArgs.Empty);
    }

    private TextAnalysis WithoutDismissed(TextAnalysis analysis)
    {
        if (_dismissedKinds.Count == 0 || analysis.Entities.Count == 0)
            return analysis;

        var kept = new List<TextEntity>(analysis.Entities.Count);
        var titleChanged = false;
        foreach (var entity in analysis.Entities)
        {
            if (!_dismissedKinds.Contains(entity.Kind))
                kept.Add(entity);
            else if (Array.IndexOf(TitleKinds, entity.Kind) >= 0)
                titleChanged = true;
        }

        if (kept.Count == analysis.Entities.Count)
            return analysis;

        return analysis with
        {
            Entities = kept.ToArray(),
            CleanTitle = titleChanged ? null : analysis.CleanTitle
        };
    }

    private void UpdateChips()
    {
        var entities = Analysis.Entities;
        if (entities.Count == 0)
        {
            _chipPanel?.Children.Clear();
            Description = null;
            return;
        }

        _chipPanel ??= new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        _chipPanel.Children.Clear();

        var context = ContextProvider?.Invoke();
        foreach (var entity in entities)
        {
            var label = context is null ? null : ChipLabelProvider?.Invoke(entity, context);
            if (string.IsNullOrWhiteSpace(label))
                label = entity.Text;

            var chip = new WinoSmartTextChip(entity, label);
            AutomationProperties.SetName(chip, string.Format(RemoveChipNameFormat, label));
            chip.Click += ChipClicked;
            _chipPanel.Children.Add(chip);
        }

        Description = _chipPanel;
    }

    private void ChipClicked(object sender, RoutedEventArgs e)
    {
        if (sender is WinoSmartTextChip { Entity: { } entity })
        {
            Dismiss(entity);
            Focus(FocusState.Programmatic);
        }
    }

    private void Announce(int count)
    {
        if (count == _announcedCount)
            return;

        _announcedCount = count;
        if (count == 0)
            return;

        var peer = FrameworkElementAutomationPeer.FromElement(this) ?? FrameworkElementAutomationPeer.CreatePeerForElement(this);
        peer?.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            count == 1 ? RecognizedOneText : string.Format(RecognizedCountFormat, count),
            AnnouncementActivityId);
    }
}

/// <summary>One recognized detail under a <see cref="WinoSmartTextBox"/>; clicking it removes the detail.</summary>
public sealed partial class WinoSmartTextChip : Button
{
    internal WinoSmartTextChip(TextEntity entity, string label)
    {
        Entity = entity;
        Padding = new Thickness(10, 2, 8, 3);
        MinHeight = 24;
        FontSize = 12;
        CornerRadius = new CornerRadius(12);
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
                new WinoFontIcon { Glyph = WinoIconCodes.Dismiss, FontSize = 10, VerticalAlignment = VerticalAlignment.Center }
            }
        };
    }

    public TextEntity? Entity { get; }
}
