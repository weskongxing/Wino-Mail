#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Models.Reader;
using Wino.Mail.ViewModels.Suggestions;
using Wino.Services.Interfaces;

namespace Wino.Mail.ViewModels;

/// <summary>
/// The reader asks the local model once per shown message (the engine's analysis pass, which also underlines its dates),
/// and what the model is sure of becomes a row of actions the page shows above the message. Nothing is created until
/// one is invoked. The row is announced once per message, politely, and never takes focus.
/// </summary>
public partial class MailRenderingPageViewModel
{
    private readonly ILocalAiService? _localAi;
    private readonly SmartSuggestionOptions? _suggestionOptions;
    private Guid? _announcedSuggestionMailId;

    public ObservableCollection<ReaderSuggestion> ReaderSuggestions { get; } = [];

    [ObservableProperty]
    public partial bool HasReaderSuggestions { get; set; }

    /// <summary>
    /// Raised on the UI thread with the text a screen reader announces when a message first shows suggestions. The head
    /// announces it without moving focus, and a newer announcement replaces an older one.
    /// </summary>
    public event EventHandler<string>? ReaderSuggestionsAnnounced;

    /// <summary>Builds the row from the model's answer that came with the reader's insights. Call on the UI thread.</summary>
    private void ShowReaderSuggestions(MailReaderInsights insights)
    {
        ClearReaderSuggestions();

        if (insights is not AnalyzedReaderInsights analyzed ||
            _suggestionOptions is not { HasPresenter: true } options || _localAi is not { IsAvailable: true } ||
            initializedMailItemViewModel?.MailCopy is not { IsDraft: false } mail ||
            options.IsDismissedForMail(mail.UniqueId))
        {
            return;
        }

        var suggestions = ReaderSuggestionBuilder.Build(
            analyzed.Analysis,
            DateOnly.FromDateTime(DateTime.Now),
            isSentByUser: mail.AssignedFolder?.RoleInMailbox == SpecialFolderType.Sent,
            hasInvitation: Invitation.IsVisible,
            analyzed.ReferenceLocal);

        if (suggestions.Count == 0)
            return;

        foreach (var suggestion in suggestions)
            ReaderSuggestions.Add(suggestion);

        HasReaderSuggestions = true;

        if (_announcedSuggestionMailId == mail.UniqueId)
            return;

        _announcedSuggestionMailId = mail.UniqueId;
        ReaderSuggestionsAnnounced?.Invoke(this, suggestions.Count == 1
            ? Translator.ReaderSuggestion_AnnouncementOne
            : string.Format(CultureInfo.CurrentCulture, Translator.ReaderSuggestion_AnnouncementFormat, suggestions.Count));
    }

    [RelayCommand]
    private async Task InvokeReaderSuggestionAsync(ReaderSuggestion? suggestion)
    {
        if (suggestion is null)
            return;

        try
        {
            switch (suggestion.Kind)
            {
                case ReaderSuggestionKind.AddToCalendar when initializedMailItemViewModel?.MailCopy is { } mail && _connectedItems is not null:
                    await _connectedItems.CreateEventFromMailAsync(mail, suggestion.Start, suggestion.End, suggestion.IsAllDay);
                    break;
                case ReaderSuggestionKind.CreateTask when initializedMailItemViewModel?.MailCopy is { } mail && _connectedItems is not null:
                    await _connectedItems.CreateTaskFromMailAsync(mail, suggestion.Start);
                    break;
                case ReaderSuggestionKind.CopyCode when suggestion.Code is { } code:
                    await CopyClipboard(code);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "A reader suggestion failed.");
            _dialogService.InfoBarMessage(Translator.Info_RequestCreationFailedTitle, ex.Message, InfoBarMessageType.Error);
        }
    }

    /// <summary>Hides the row for this message until the app closes; reopening the message does not bring it back.</summary>
    [RelayCommand]
    private void DismissReaderSuggestions()
    {
        if (initializedMailItemViewModel?.MailCopy is { } mail)
            _suggestionOptions?.DismissForMail(mail.UniqueId);

        ClearReaderSuggestions();
    }

    private void ClearReaderSuggestions()
    {
        ReaderSuggestions.Clear();
        HasReaderSuggestions = false;
    }
}
