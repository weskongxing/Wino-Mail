#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using Wino.AI;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Enums;
using Wino.Mail.ViewModels.Suggestions;
using Wino.Services.Interfaces;

namespace Wino.Mail.ViewModels;

/// <summary>
/// The reader's input is the shown message. Its text goes to the local model once the message is drawn, and what the
/// model is sure of becomes a row of actions the page shows above the message. Nothing is created until one is invoked.
/// </summary>
public partial class MailRenderingPageViewModel
{
    private readonly ILocalAiService? _localAi;
    private readonly SmartSuggestionOptions? _suggestionOptions;
    private int _readerSuggestionVersion;

    public ObservableCollection<ReaderSuggestion> ReaderSuggestions { get; } = [];

    [ObservableProperty]
    public partial bool HasReaderSuggestions { get; set; }

    /// <summary>Call on the UI thread when a message was drawn.</summary>
    private void BeginReaderSuggestions(string? messageText)
    {
        var version = Interlocked.Increment(ref _readerSuggestionVersion);
        ClearReaderSuggestions();

        if (_suggestionOptions is not { HasPresenter: true } options || _localAi is not { IsAvailable: true } localAi ||
            initializedMailItemViewModel?.MailCopy is not { IsDraft: false } mail ||
            options.IsDismissedForMail(mail.UniqueId))
        {
            return;
        }

        var text = string.IsNullOrWhiteSpace(mail.Subject) ? messageText : $"{mail.Subject}\n{messageText}";
        if (string.IsNullOrWhiteSpace(text))
            return;

        _ = LoadReaderSuggestionsAsync(localAi, text, mail, version);
    }

    private async Task LoadReaderSuggestionsAsync(ILocalAiService localAi, string text, MailCopy mail, int version)
    {
        try
        {
            // "Friday" in a message means the Friday after it was sent.
            var request = new TextAnalysisRequest(text, AnalyzerProfile.Read, localAi.CreateContext(mail.CreationDate.ToLocalTime()));
            var analysis = await localAi.AnalyzeAsync(request).ConfigureAwait(false);

            if (version != _readerSuggestionVersion)
                return;

            var suggestions = ReaderSuggestionBuilder.Build(
                analysis,
                DateOnly.FromDateTime(DateTime.Now),
                isSentByUser: mail.AssignedFolder?.RoleInMailbox == SpecialFolderType.Sent,
                hasInvitation: Invitation.IsVisible);

            if (suggestions.Count == 0)
                return;

            await ExecuteUIThread(() =>
            {
                if (version != _readerSuggestionVersion)
                    return;

                foreach (var suggestion in suggestions)
                    ReaderSuggestions.Add(suggestion);

                HasReaderSuggestions = true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the details of the shown message failed.");
        }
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

        Interlocked.Increment(ref _readerSuggestionVersion);
        ClearReaderSuggestions();
    }

    private void ClearReaderSuggestions()
    {
        ReaderSuggestions.Clear();
        HasReaderSuggestions = false;
    }
}
