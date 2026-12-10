#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;
using Wino.AI;
using Wino.Core.Domain;
using Wino.Services.LocalAi;

namespace Wino.Mail.ViewModels;

/// <summary>One choice of the AI Features language row. An empty <see cref="Value"/> follows the display language.</summary>
public sealed record LocalAiLanguageOption(string Value, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// The AI Features language row: which language pack Wino.AI reads text with. Changing it unloads the idle model so the
/// next analysis loads the new pack and the old one leaves memory.
/// </summary>
public partial class AppPreferencesPageViewModel
{
    private readonly IAiRuntime? _aiRuntime;
    private bool _isApplyingLocalAiLanguages;

    public List<LocalAiLanguageOption> LocalAiLanguageOptions { get; private set; } = [];

    [ObservableProperty]
    public partial LocalAiLanguageOption? SelectedLocalAiLanguage { get; set; }

    /// <summary>The chosen pack is not downloaded or copied to this device yet; the row says so.</summary>
    [ObservableProperty]
    public partial bool IsLocalAiLanguageMissing { get; set; }

    private void LoadLocalAiLanguages()
    {
        var displayPack = LocalAiLanguages.ForDisplayLanguage(PreferencesService.CurrentLanguage);
        var options = new List<LocalAiLanguageOption>(LocalAiLanguages.Packs.Count + 2)
        {
            new(string.Empty, string.Format(CultureInfo.CurrentCulture, Translator.SettingsAppPreferences_AiLanguage_SameAsWino, LocalAiLanguages.NativeName(displayPack)))
        };

        foreach (var pack in LocalAiLanguages.Packs)
            options.Add(new LocalAiLanguageOption(pack, LocalAiLanguages.NativeName(pack)));

        options.Add(new LocalAiLanguageOption(LocalAiLanguages.All, Translator.SettingsAppPreferences_AiLanguage_All));

        var stored = (PreferencesService.LocalAiLanguage ?? string.Empty).Trim().ToLowerInvariant();

        _isApplyingLocalAiLanguages = true;
        try
        {
            LocalAiLanguageOptions = options;
            OnPropertyChanged(nameof(LocalAiLanguageOptions));
            SelectedLocalAiLanguage = options.Find(option => option.Value == stored) ?? options[0];
        }
        finally
        {
            _isApplyingLocalAiLanguages = false;
        }

        UpdateLocalAiLanguageState();
    }

    partial void OnSelectedLocalAiLanguageChanged(LocalAiLanguageOption? value)
    {
        if (_isApplyingLocalAiLanguages || value is null || string.Equals(PreferencesService.LocalAiLanguage, value.Value, StringComparison.Ordinal))
            return;

        PreferencesService.LocalAiLanguage = value.Value;
        UpdateLocalAiLanguageState();
        _ = TrimLocalAiAsync();
    }

    private void UpdateLocalAiLanguageState()
    {
        if (_aiRuntime is null)
        {
            IsLocalAiLanguageMissing = false;
            return;
        }

        var pack = LocalAiLanguages.Resolve(PreferencesService.LocalAiLanguage, PreferencesService.CurrentLanguage);
        IsLocalAiLanguageMissing = _aiRuntime.GetModelState(AiModelIds.NluPack(pack)) != AiModelState.Ready;
    }

    private async System.Threading.Tasks.Task TrimLocalAiAsync()
    {
        if (_aiRuntime is null)
            return;

        try
        {
            await _aiRuntime.TrimAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Unloading the local AI model after a language change failed.");
        }
    }

    private void AiRuntimeStateChanged(object? sender, EventArgs e)
        => _ = ExecuteUIThread(UpdateLocalAiLanguageState);
}
