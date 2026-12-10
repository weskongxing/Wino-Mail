#nullable enable
using System;
using System.Collections.Generic;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Translations;

namespace Wino.Services.LocalAi;

/// <summary>
/// The languages Wino.AI has a pack for, and which pack <see cref="IPreferencesService.LocalAiLanguage"/> picks: its
/// value when it names a pack or "all", else the display language, else English.
/// </summary>
public static class LocalAiLanguages
{
    public const string All = "all";

    public const string English = "en";

    /// <summary>The seven pack languages, in the order the setting lists them.</summary>
    public static IReadOnlyList<string> Packs { get; } = ["en", "tr", "de", "ru", "es", "fr", "it"];

    /// <summary>The pack's name in its own language, as the setting shows it.</summary>
    public static string NativeName(string language) => language switch
    {
        "en" => "English",
        "tr" => "Türkçe",
        "de" => "Deutsch",
        "ru" => "Русский",
        "es" => "Español",
        "fr" => "Français",
        "it" => "Italiano",
        _ => language
    };

    /// <summary>"en" … "it" or "all", never empty.</summary>
    public static string Resolve(string? preference, AppLanguage displayLanguage)
    {
        var value = (preference ?? string.Empty).Trim().ToLowerInvariant();
        if (value == All || Contains(value))
            return value;

        return ForDisplayLanguage(displayLanguage);
    }

    /// <summary>The pack that follows the display language: its own when it has one, else English.</summary>
    public static string ForDisplayLanguage(AppLanguage displayLanguage)
    {
        var path = WinoTranslationDictionary.GetLanguageFileNameRelativePath(displayLanguage);
        var code = path.Length >= 2 ? path[..2] : English;
        return Contains(code) ? code : English;
    }

    private static bool Contains(string code)
    {
        foreach (var pack in Packs)
        {
            if (string.Equals(pack, code, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
