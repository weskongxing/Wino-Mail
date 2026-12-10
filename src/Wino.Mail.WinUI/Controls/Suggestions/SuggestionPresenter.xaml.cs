using System.ComponentModel;
using CommunityToolkit.WinUI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using Wino.Mail.ViewModels.Suggestions;

namespace Wino.Mail.WinUI.Controls.Suggestions;

/// <summary>
/// Shows one <see cref="SmartSuggestionSource"/> in the style its options name and wires the shared keyboard and screen
/// reader rules. <see cref="Target"/> is the input the details were read from: the tip and the review popup point at it,
/// and focus returns to it when the popup closes.
/// </summary>
public sealed partial class SuggestionPresenter : UserControl
{
    private const double LineHeight = 32;
    private const double PopupRoomNeeded = 280;
    private const VirtualKey PeriodKey = (VirtualKey)190;

    private SmartSuggestionSource? _observed;
    private bool _isShowingReview;
    private bool _returnsFocusAfterTip;

    [GeneratedDependencyProperty]
    public partial SmartSuggestionSource? Source { get; set; }

    [GeneratedDependencyProperty]
    public partial FrameworkElement? Target { get; set; }

    /// <summary>
    /// Keeps the line's height while the input is in use, so the line appearing or going never moves the controls
    /// around it. Only the Preview and Review styles reserve it.
    /// </summary>
    [GeneratedDependencyProperty(DefaultValue = false)]
    public partial bool ReserveSpace { get; set; }

    public SuggestionPresenter()
    {
        InitializeComponent();
    }

    /// <summary>
    /// The input's keys, from its PreviewKeyDown: Esc closes the popup, then takes the details back, then lets the
    /// input's own Esc run; Ctrl+. and Alt+Down open the review popup. Tab is never taken. True when handled.
    /// </summary>
    public bool HandleInputKey(KeyRoutedEventArgs e)
    {
        if (_observed is not { } source)
            return false;

        if (e.Key == VirtualKey.Escape)
            return source.HandleEscape();

        var opensReview = (e.Key is PeriodKey or VirtualKey.Decimal && IsDown(VirtualKey.Control)) ||
                          (e.Key == VirtualKey.Down && (e.KeyStatus.IsMenuKeyDown || IsDown(VirtualKey.Menu)));

        return opensReview && source.OpenReview();
    }

    partial void OnSourceChanged(SmartSuggestionSource? newValue)
    {
        if (IsLoaded)
            Observe(newValue);
    }

    partial void OnReserveSpaceChanged(bool newValue) => UpdateVariant();

    private void OnLoaded(object sender, RoutedEventArgs e) => Observe(Source);

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Observe(null);
        ReviewFlyout.Hide();
        Tip.IsOpen = false;
    }

    private void Observe(SmartSuggestionSource? source)
    {
        if (ReferenceEquals(_observed, source))
        {
            UpdateVariant();
            return;
        }

        if (_observed is not null)
        {
            _observed.PropertyChanged -= SourcePropertyChanged;
            _observed.AnnouncementRequested -= SourceAnnouncementRequested;
        }

        _observed = source;

        if (source is not null)
        {
            source.PropertyChanged += SourcePropertyChanged;
            source.AnnouncementRequested += SourceAnnouncementRequested;
        }

        UpdateVariant();
        UpdateTip();
    }

    private void SourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SmartSuggestionSource.State):
                UpdateVariant();
                break;
            case nameof(SmartSuggestionSource.IsReviewOpen):
                UpdateReview();
                break;
            case nameof(SmartSuggestionSource.IsTipOpen):
                UpdateTip();
                break;
        }
    }

    /// <summary>
    /// The tip is opened from code, and only while this presenter is loaded: a page that was navigated away from keeps
    /// its bindings, and a bound tip would open with no target at the window's corner.
    /// </summary>
    private void UpdateTip() => Tip.IsOpen = IsLoaded && _observed is { IsTipOpen: true };

    /// <summary>Apply or Dismiss in the tip had focus; the closing tip would drop it at the window's first control.</summary>
    private void Tip_ButtonClick(TeachingTip sender, object args) => _returnsFocusAfterTip = true;

    private void Tip_Closed(TeachingTip sender, TeachingTipClosedEventArgs args)
    {
        if (args.Reason != TeachingTipCloseReason.Programmatic && _observed is { } source)
            source.IsTipOpen = false;

        if (_returnsFocusAfterTip)
        {
            _returnsFocusAfterTip = false;
            DispatcherQueue.TryEnqueue(() => Target?.Focus(FocusState.Programmatic));
        }
    }

    /// <summary>The style can change at any time (Debug setting), so it is read again with every state change.</summary>
    private void UpdateVariant()
    {
        var presentation = _observed?.Presentation ?? SuggestionPresentation.Preview;
        var usesLine = presentation is SuggestionPresentation.Preview or SuggestionPresentation.Review;

        Line.Visibility = usesLine ? Visibility.Visible : Visibility.Collapsed;
        StripHost.Visibility = usesLine ? Visibility.Collapsed : Visibility.Visible;
        PresenterRoot.MinHeight = usesLine && ReserveSpace && _observed is { IsActive: true } ? LineHeight : 0;
    }

    private void UpdateReview()
    {
        if (_observed is not { } source)
            return;

        if (!source.IsReviewOpen)
        {
            if (_isShowingReview)
                ReviewFlyout.Hide();

            return;
        }

        if (_isShowingReview || Target is not { XamlRoot: not null } target)
            return;

        ReviewContent.IsLive = source.IsReviewLive;
        _isShowingReview = true;
        ReviewFlyout.ShowAt(target, new FlyoutShowOptions
        {
            Placement = HasRoomBelow(target) ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.TopEdgeAlignedLeft,
            ShowMode = source.IsReviewOpenedByUser ? FlyoutShowMode.Standard : FlyoutShowMode.Transient
        });
    }

    private void ReviewFlyout_Closed(object sender, object e)
    {
        _isShowingReview = false;

        if (_observed is not { } source)
            return;

        var wasOpenedByUser = source.IsReviewOpenedByUser;
        source.CloseReview();

        if (!wasOpenedByUser)
            return;

        // Esc, Enter and Done hand focus back to the input; a click elsewhere keeps the focus it moved to.
        DispatcherQueue.TryEnqueue(ReturnFocusToTarget);
    }

    [WinRT.DynamicWindowsRuntimeCast(typeof(DependencyObject))]
    private void ReturnFocusToTarget()
    {
        if (Target is not { XamlRoot: { } root } target)
            return;

        var focused = FocusManager.GetFocusedElement(root) as DependencyObject;
        if (focused is null || IsInside(focused, this) || IsInside(focused, ReviewContent) || ReferenceEquals(focused, target))
            target.Focus(FocusState.Programmatic);
    }

    private void SourceAnnouncementRequested(object? sender, string text)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(this) ?? FrameworkElementAutomationPeer.CreatePeerForElement(this);
        peer?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.MostRecent,
            text,
            "wino-suggestion");
    }

    private static bool HasRoomBelow(FrameworkElement target)
    {
        if (target.XamlRoot is not { Content: { } content } root)
            return true;

        var bottom = target.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, target.ActualHeight)).Y;
        return root.Size.Height - bottom >= PopupRoomNeeded;
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    private static bool IsDown(VirtualKey key)
        => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
}
