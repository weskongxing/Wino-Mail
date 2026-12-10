#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using Wino.AI;
using Wino.Core.Domain;
using Wino.Services.Interfaces;

namespace Wino.Mail.ViewModels.Suggestions;

/// <summary>
/// What a ViewModel proposes for one input. <paramref name="Signature"/> names the proposed change, so the same change
/// is offered once and a dismissed one stays dismissed while the text around it is edited. <paramref name="Apply"/>
/// fills the page's fields and returns the action that takes the change back; both run on the UI thread.
/// </summary>
public sealed record SmartSuggestionProposal(string Signature, string Summary, float Confidence, Func<Action> Apply);

public enum SmartSuggestionState
{
    None,
    Proposed,
    Applied
}

/// <summary>
/// One input of a page and the suggestion the local model has for it. The control only reports its input:
/// <see cref="TextChanged"/> for typed text (analyzed after a pause, a newer text cancels the older one),
/// <see cref="ValueChanged"/> for a picked value that changes what can be proposed, and <see cref="Offer"/> for text
/// that was analyzed elsewhere. The owning ViewModel decides the proposal; the page shows <see cref="Message"/> with
/// <see cref="ApplyCommand"/>, <see cref="DismissCommand"/> and <see cref="UndoCommand"/>, outside the control.
/// </summary>
public sealed partial class SmartSuggestionSource : ObservableObject
{
    /// <summary>Below this nothing is proposed.</summary>
    public const float MinimumConfidence = 0.5f;

    /// <summary>Below this a proposal is only asked about on the strip: never a tip, never filled in on its own.</summary>
    public const float SureConfidence = 0.8f;

    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan TipPause = TimeSpan.FromMilliseconds(900);

    private readonly ILocalAiService? _localAi;
    private readonly SmartSuggestionOptions? _options;
    private readonly AnalyzerProfile _profile;
    private readonly Func<string, TextAnalysis, ValueTask<SmartSuggestionProposal?>> _propose;
    private readonly Func<Action, Task> _runOnUiThread;
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);

    private CancellationTokenSource? _pending;
    private string _text = string.Empty;
    private SmartSuggestionProposal? _proposal;
    private Action? _undo;
    private bool _isFollowing;
    private bool _isDeclined;
    private bool _wasTipShown;

    public SmartSuggestionSource(
        ILocalAiService? localAi,
        SmartSuggestionOptions? options,
        AnalyzerProfile profile,
        Func<string, TextAnalysis, ValueTask<SmartSuggestionProposal?>> propose,
        Func<Action, Task> runOnUiThread)
    {
        _localAi = localAi;
        _options = options;
        _profile = profile;
        _propose = propose ?? throw new ArgumentNullException(nameof(propose));
        _runOnUiThread = runOnUiThread ?? throw new ArgumentNullException(nameof(runOnUiThread));
    }

    /// <summary>Raised on the UI thread after a proposal filled the page's fields.</summary>
    public event EventHandler? Filled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProposed))]
    [NotifyPropertyChangedFor(nameof(IsApplied))]
    [NotifyPropertyChangedFor(nameof(IsStripVisible))]
    [NotifyPropertyChangedFor(nameof(IsTipOpen))]
    [NotifyPropertyChangedFor(nameof(Message))]
    public partial SmartSuggestionState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Message))]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Message))]
    public partial bool IsUnsure { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStripVisible))]
    [NotifyPropertyChangedFor(nameof(IsTipOpen))]
    public partial bool UsesTip { get; set; }

    public bool IsProposed => State == SmartSuggestionState.Proposed;

    public bool IsApplied => State == SmartSuggestionState.Applied;

    public bool IsStripVisible => State == SmartSuggestionState.Applied || (IsProposed && !UsesTip);

    /// <summary>Two-way for a tip: closing the tip dismisses the proposal.</summary>
    public bool IsTipOpen
    {
        get => IsProposed && UsesTip;
        set
        {
            if (!value && IsTipOpen)
                Dismiss();
        }
    }

    /// <summary>The line the page shows and a screen reader announces.</summary>
    public string Message => State switch
    {
        SmartSuggestionState.Applied => string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_AppliedFormat, Summary),
        SmartSuggestionState.Proposed when IsUnsure => string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_UnsureFormat, Summary),
        _ => Summary
    };

    /// <summary>The text the current state is about, and what the model found in it.</summary>
    public string? AnalyzedText { get; private set; }

    public TextAnalysis? Analysis { get; private set; }

    /// <summary>False when the head shows no suggestions or the AI Features are not available: nothing is analyzed.</summary>
    public bool IsActive => _options is { HasPresenter: true } && _localAi is { IsAvailable: true };

    private SuggestionPresentation Presentation => _options?.Presentation ?? SuggestionPresentation.Strip;

    /// <summary>The input's text changed. Call on the UI thread.</summary>
    public void TextChanged(string? text)
    {
        _text = text ?? string.Empty;
        CancelPending();

        if (string.IsNullOrWhiteSpace(_text))
        {
            Withdraw();
            Forget();
            return;
        }

        if (!IsActive || string.Equals(_text, AnalyzedText, StringComparison.Ordinal))
            return;

        var pending = new CancellationTokenSource();
        _pending = pending;
        _ = AnalyzeAfterPauseAsync(_text, pending.Token);
    }

    /// <summary>
    /// A picked value changed what can be proposed (another list, a time the user set by hand): the proposal is built
    /// again from the analysis at hand, without running the model.
    /// </summary>
    public void ValueChanged()
    {
        if (Analysis is not { } analysis || AnalyzedText is not { } text || !string.Equals(text, _text, StringComparison.Ordinal))
            return;

        _ = EvaluateSafelyAsync(text, analysis, CancellationToken.None);
    }

    /// <summary>Text that is complete as given (a submitted field, a shown message) and what the model found in it.</summary>
    public Task OfferAsync(string text, TextAnalysis analysis)
    {
        CancelPending();
        _text = text ?? string.Empty;

        return EvaluateSafelyAsync(_text, analysis ?? TextAnalysis.Empty, CancellationToken.None);
    }

    /// <summary>
    /// Before the input is committed: when its details are being followed (filled automatically, or accepted once by
    /// the user), a text typed faster than the pause is analyzed now. A proposal nobody accepted is never applied here.
    /// </summary>
    public async Task FlushAsync(string? text)
    {
        CancelPending();

        if (!IsActive || _localAi is not { } localAi || string.IsNullOrWhiteSpace(text) ||
            string.Equals(text, AnalyzedText, StringComparison.Ordinal) || _isDeclined ||
            (!_isFollowing && Presentation != SuggestionPresentation.AutoFill))
        {
            return;
        }

        try
        {
            var analysis = await localAi.AnalyzeAsync(text, _profile).ConfigureAwait(false);
            await EvaluateAsync(text, analysis, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the details of an input before saving failed; it is saved as typed.");
        }
    }

    /// <summary>
    /// The fields the proposal fills were set anew (another selection behind the same text): what was filled is not
    /// taken back, and the proposal is built again for the new values. Dismissals stay.
    /// </summary>
    public void Rebase()
    {
        _undo = null;
        _proposal = null;
        State = SmartSuggestionState.None;
        Summary = string.Empty;
        ValueChanged();
    }

    /// <summary>The input was committed or closed: nothing is taken back, and dismissals are forgotten.</summary>
    public void Reset()
    {
        CancelPending();
        _text = string.Empty;
        _undo = null;
        Forget();
    }

    [RelayCommand]
    private void Apply()
    {
        if (!IsProposed || _proposal is not { } proposal)
            return;

        _isFollowing = true;
        Fill(proposal);
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (!IsProposed || _proposal is not { } proposal)
            return;

        Decline(proposal);
    }

    [RelayCommand]
    private void Undo()
    {
        if (!IsApplied || _proposal is not { } proposal)
            return;

        RunUndo();
        Decline(proposal);
    }

    private async Task AnalyzeAfterPauseAsync(string text, CancellationToken cancellationToken)
    {
        if (_localAi is not { } localAi)
            return;

        try
        {
            await Task.Delay(Presentation == SuggestionPresentation.Tip ? TipPause : TypingPause, cancellationToken).ConfigureAwait(false);

            var analysis = await localAi.AnalyzeAsync(text, _profile, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return;

            await EvaluateAsync(text, analysis, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Reading the details of an input failed.");
        }
    }

    private async Task EvaluateSafelyAsync(string text, TextAnalysis analysis, CancellationToken cancellationToken)
    {
        try
        {
            await EvaluateAsync(text, analysis, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Building a suggestion for an input failed.");
        }
    }

    private async Task EvaluateAsync(string text, TextAnalysis analysis, CancellationToken cancellationToken)
    {
        var proposal = IsActive ? await _propose(text, analysis).ConfigureAwait(false) : null;

        await _runOnUiThread(() =>
        {
            if (cancellationToken.IsCancellationRequested || !string.Equals(text, _text, StringComparison.Ordinal))
                return;

            AnalyzedText = text;
            Analysis = analysis;
            Show(proposal);
        }).ConfigureAwait(false);
    }

    private void Show(SmartSuggestionProposal? proposal)
    {
        if (proposal is null || proposal.Confidence < MinimumConfidence)
        {
            Withdraw();
            return;
        }

        if (State != SmartSuggestionState.None && string.Equals(_proposal?.Signature, proposal.Signature, StringComparison.Ordinal))
            return;

        if (_isFollowing)
        {
            RunUndo();
            Fill(proposal);
            return;
        }

        if (_dismissed.Contains(proposal.Signature))
        {
            Withdraw();
            return;
        }

        var isSure = proposal.Confidence >= SureConfidence;
        if (isSure && !_isDeclined && Presentation == SuggestionPresentation.AutoFill)
        {
            _isFollowing = true;
            Fill(proposal);
            return;
        }

        var usesTip = isSure && !_isDeclined && Presentation == SuggestionPresentation.Tip && (!_wasTipShown || IsTipOpen);
        _wasTipShown |= usesTip;

        _proposal = proposal;
        Summary = proposal.Summary;
        IsUnsure = !isSure;
        UsesTip = usesTip;
        State = SmartSuggestionState.Proposed;
    }

    private void Fill(SmartSuggestionProposal proposal)
    {
        _undo = proposal.Apply();
        _proposal = proposal;
        Summary = proposal.Summary;
        IsUnsure = false;
        UsesTip = false;
        State = SmartSuggestionState.Applied;
        Filled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The text no longer holds the details: what they filled is taken back, and nothing is shown.</summary>
    private void Withdraw()
    {
        if (IsApplied)
            RunUndo();

        _proposal = null;
        State = SmartSuggestionState.None;
        Summary = string.Empty;
        IsUnsure = false;
    }

    /// <summary>
    /// The user said no: this change is not offered again, and for the rest of this input nothing is filled in on its
    /// own and no tip opens. A different change may still be asked about on the strip.
    /// </summary>
    private void Decline(SmartSuggestionProposal proposal)
    {
        _dismissed.Add(proposal.Signature);
        _isFollowing = false;
        _isDeclined = true;
        _proposal = null;
        State = SmartSuggestionState.None;
        Summary = string.Empty;
    }

    private void RunUndo()
    {
        var undo = _undo;
        _undo = null;
        undo?.Invoke();
    }

    private void Forget()
    {
        AnalyzedText = null;
        Analysis = null;
        _proposal = null;
        _isFollowing = false;
        _isDeclined = false;
        _wasTipShown = false;
        _dismissed.Clear();
        State = SmartSuggestionState.None;
        Summary = string.Empty;
    }

    private void CancelPending()
    {
        var pending = Interlocked.Exchange(ref _pending, null);
        if (pending is null)
            return;

        pending.Cancel();
        pending.Dispose();
    }
}
