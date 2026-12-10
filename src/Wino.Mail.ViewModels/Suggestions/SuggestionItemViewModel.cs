#nullable enable
using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;

namespace Wino.Mail.ViewModels.Suggestions;

/// <summary>
/// One row of the review popup. <see cref="IsAccepted"/> is the row's check box: its owner applies or leaves out the
/// field when it changes.
/// </summary>
public sealed partial class SuggestionItemViewModel : ObservableObject
{
    private readonly Action<SuggestionItemViewModel>? _acceptedChanged;
    private bool _isSilent;

    public SuggestionItemViewModel(SuggestionItem item, bool isAccepted, Action<SuggestionItemViewModel>? acceptedChanged)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        _acceptedChanged = acceptedChanged;

        _isSilent = true;
        IsAccepted = isAccepted;
        _isSilent = false;
    }

    public SuggestionItem Item { get; }

    public SuggestionField Field => Item.Field;

    public string Label => Item.Label;

    public string ValueText => Item.ValueText;

    public string SourceText => Item.SourceText;

    public float Confidence => Item.Confidence;

    public bool IsSure => Item.Band == SuggestionConfidenceBand.Sure;

    public bool CanMute => !string.IsNullOrEmpty(Item.MuteKey);

    public WinoIconGlyph Icon => Field switch
    {
        SuggestionField.When => WinoIconGlyph.Calendar,
        SuggestionField.Repeat => WinoIconGlyph.ArrowRepeatAll,
        SuggestionField.Location => WinoIconGlyph.Location,
        SuggestionField.Priority => WinoIconGlyph.Important,
        _ => WinoIconGlyph.Rename
    };

    /// <summary>The second line of the row: the field and the words it was read from.</summary>
    public string DetailText => string.IsNullOrWhiteSpace(SourceText)
        ? Label
        : string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_RowDetailFormat, Label, SourceText);

    /// <summary>What a screen reader says for the row; the check box adds its state.</summary>
    public string AutomationName => string.IsNullOrWhiteSpace(SourceText)
        ? string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_LabeledFormat, Label, ValueText)
        : string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_RowNameFormat, Label, ValueText, SourceText);

    public string MuteText => string.Format(CultureInfo.CurrentCulture, Translator.SmartSuggestion_MuteFormat, SourceText);

    [ObservableProperty]
    public partial bool IsAccepted { get; set; }

    /// <summary>Changes the check box without asking the owner to apply it.</summary>
    internal void SetAcceptedSilently(bool value)
    {
        _isSilent = true;
        IsAccepted = value;
        _isSilent = false;
    }

    partial void OnIsAcceptedChanged(bool value)
    {
        if (!_isSilent)
            _acceptedChanged?.Invoke(this);
    }
}
