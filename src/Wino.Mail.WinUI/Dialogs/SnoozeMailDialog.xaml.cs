using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Wino.Core.Domain;
using Wino.Core.Domain.Models.Reminders;
using Wino.Mail.ViewModels.Suggestions;
using Wino.Services.Interfaces;

namespace Wino.Mail.WinUI.Dialogs;

/// <summary>One preset row of the snooze dialog.</summary>
public sealed partial class SnoozeDialogPreset
{
    public SnoozeDialogPreset(string title, DateTime local, DateTime nowLocal)
    {
        Title = title;
        Local = local;
        TimeText = SnoozePresets.FormatShort(local, nowLocal);
    }

    public string Title { get; }
    public DateTime Local { get; }
    public string TimeText { get; }
    public string AccessibleName => $"{Title}, {TimeText}";
}

/// <summary>
/// Asks until when a conversation is snoozed, when a draft is sent later, or by when a sent message should get a reply.
/// A preset row closes the dialog at once; the primary button takes the picked date and time, which must lie in the
/// future. With AI Features on, a typed date or time fills the pickers (<see cref="TypedTimeSuggestion"/>).
/// </summary>
public sealed partial class SnoozeMailDialog : ContentDialog
{
    private readonly bool _startAtCustomTime;
    private (DateTimeOffset Date, TimeSpan Time)? _beforeTypedTime;
    private bool _isFillingTypedTime;

    public SnoozeMailDialog(bool startAtCustomTime, string? dialogTitle = null, string? confirmButtonText = null, bool isFollowUp = false)
    {
        _startAtCustomTime = startAtCustomTime;
        DialogTitle = dialogTitle ?? Translator.MailSnooze_DialogTitle;
        ConfirmButtonText = confirmButtonText ?? Translator.MailOperation_Snooze;

        var now = DateTime.Now;
        if (isFollowUp)
        {
            foreach (var preset in FollowUpPresets.For(now))
            {
                Presets.Add(new SnoozeDialogPreset(preset.Title, preset.Local, now));
            }
        }
        else
        {
            foreach (var preset in SnoozePresets.ForMail(now))
            {
                Presets.Add(new SnoozeDialogPreset(preset.Title, preset.Local, now));
            }
        }

        TypedTime = new TypedTimeSuggestion(
            WinoApplication.Current.Services.GetService<ILocalAiService>(),
            RunOnUiThreadAsync,
            () => TimeOnly.FromTimeSpan(SnoozeTimePicker.Time));
        TypedTime.Resolved += TypedTimeResolved;
        TypedTime.Cleared += TypedTimeCleared;

        InitializeComponent();

        TypedTimePanel.Visibility = TypedTime.IsActive ? Visibility.Visible : Visibility.Collapsed;

        var initial = isFollowUp
            ? now.AddDays(3)
            : SnoozePresets.Resolve(SnoozePresetKind.TomorrowMorning, now) ?? now.AddDays(1);
        SnoozeDatePicker.Date = new DateTimeOffset(initial.Date);
        SnoozeTimePicker.Time = isFollowUp ? new TimeSpan(initial.Hour, initial.Minute, 0) : initial.TimeOfDay;
    }

    internal List<SnoozeDialogPreset> Presets { get; } = [];

    internal TypedTimeSuggestion TypedTime { get; }

    internal string DialogTitle { get; }

    internal string ConfirmButtonText { get; }

    /// <summary>The chosen wake time in UTC; null when the dialog was cancelled.</summary>
    public DateTime? SelectedUntilUtc { get; private set; }

    private void DialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (_startAtCustomTime)
        {
            SnoozeDatePicker.Focus(FocusState.Programmatic);
        }
        else
        {
            PresetList.Focus(FocusState.Programmatic);
        }
    }

    private void PresetClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SnoozeDialogPreset preset) return;

        SelectedUntilUtc = DateTime.SpecifyKind(preset.Local, DateTimeKind.Local).ToUniversalTime();
        Hide();
    }

    private async void SnoozeClicked(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Text typed faster than the pause is read before the pickers are taken.
        if (TypedTime.IsActive && !string.IsNullOrWhiteSpace(TypedTimeBox.Text) && TypedTime.Result is null)
        {
            var deferral = args.GetDeferral();
            try
            {
                await TypedTime.ResolveNowAsync(TypedTimeBox.Text);
            }
            finally
            {
                ConfirmPickedTime(args);
                deferral.Complete();
            }

            return;
        }

        ConfirmPickedTime(args);
    }

    private void ConfirmPickedTime(ContentDialogButtonClickEventArgs args)
    {
        var picked = SnoozeDatePicker.Date.Date + SnoozeTimePicker.Time;
        if (picked <= DateTime.Now)
        {
            args.Cancel = true;
            PastTimeErrorText.Visibility = Visibility.Visible;
            return;
        }

        SelectedUntilUtc = DateTime.SpecifyKind(picked, DateTimeKind.Local).ToUniversalTime();
    }

    private void PickedDateChanged(object sender, DatePickerValueChangedEventArgs e) => PickerChanged();

    private void PickedTimeChanged(object sender, TimePickerValueChangedEventArgs e) => PickerChanged();

    private void PickerChanged()
    {
        PastTimeErrorText.Visibility = Visibility.Collapsed;

        // A time picked by hand is the user's: Esc in the box no longer puts the earlier one back.
        if (!_isFillingTypedTime)
            _beforeTypedTime = null;
    }

    private void TypedTimeBox_TextChanged(object sender, TextChangedEventArgs e) => TypedTime.TextChanged(TypedTimeBox.Text);

    private async void TypedTimeBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && _beforeTypedTime is not null)
        {
            // The first Esc takes the filled time back and keeps the text; the next one closes the dialog.
            e.Handled = true;
            RestorePickers();
            return;
        }

        if (e.Key != VirtualKey.Enter || string.IsNullOrWhiteSpace(TypedTimeBox.Text) || !TypedTime.IsActive)
            return;

        // Enter uses a sure time at once; an unsure or past one stays in the dialog with its caption.
        e.Handled = true;
        var result = await TypedTime.ResolveNowAsync(TypedTimeBox.Text);
        if (result is { IsPast: false, Band: SuggestionConfidenceBand.Sure })
        {
            SelectedUntilUtc = DateTime.SpecifyKind(result.Local, DateTimeKind.Local).ToUniversalTime();
            Hide();
        }
    }

    private void TypedTimeUnsure_Click(object sender, RoutedEventArgs e) => TypedTime.AcceptUnsure();

    private void TypedTimeResolved(object? sender, TypedTime time)
    {
        _beforeTypedTime ??= (SnoozeDatePicker.Date, SnoozeTimePicker.Time);

        _isFillingTypedTime = true;
        try
        {
            SnoozeDatePicker.Date = new DateTimeOffset(time.Local.Date);
            SnoozeTimePicker.Time = time.Local.TimeOfDay;
        }
        finally
        {
            _isFillingTypedTime = false;
        }

        PickersHighlight.Play();
        Announce(string.Format(CultureInfo.CurrentCulture, Translator.TypedTime_FilledFormat, time.ValueText));
    }

    private void TypedTimeCleared(object? sender, EventArgs e) => RestorePickers();

    private void RestorePickers()
    {
        if (_beforeTypedTime is not { } before)
            return;

        _beforeTypedTime = null;
        _isFillingTypedTime = true;
        try
        {
            SnoozeDatePicker.Date = before.Date;
            SnoozeTimePicker.Time = before.Time;
        }
        finally
        {
            _isFillingTypedTime = false;
        }
    }

    private void Announce(string text)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(TypedTimeBox) ?? FrameworkElementAutomationPeer.CreatePeerForElement(TypedTimeBox);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, text, "wino-typed-time");
    }

    private Task RunOnUiThreadAsync(Action action) => DispatcherQueue.EnqueueAsync(action);
}
