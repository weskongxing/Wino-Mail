using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace Wino.Mail.WinUI.Controls.Suggestions;

/// <summary>The accent tint that marks fields a suggestion just filled, for about 1.5 seconds.</summary>
public sealed partial class SuggestionFillHighlight : UserControl
{
    private static readonly TimeSpan StaticDuration = TimeSpan.FromSeconds(1.5);
    private static readonly UISettings UiSettings = new();

    private DispatcherQueueTimer? _staticTimer;

    public SuggestionFillHighlight()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    public void Play()
    {
        if (UiSettings.AnimationsEnabled)
        {
            _staticTimer?.Stop();
            FillStoryboard.Begin();
            return;
        }

        FillStoryboard.Stop();
        Tint.Opacity = 1;

        _staticTimer ??= CreateTimer();
        _staticTimer.Stop();
        _staticTimer.Start();
    }

    private DispatcherQueueTimer CreateTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = StaticDuration;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Tint.Opacity = 0;
        return timer;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _staticTimer?.Stop();
        FillStoryboard.Stop();
        Tint.Opacity = 0;
    }
}
