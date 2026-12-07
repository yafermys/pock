using System.Globalization;

namespace PhoneControl;

/// <summary>
/// Two-language text (Turkish / English). Each user-facing string is written inline with both
/// versions: <c>L.T("Kilitlendi.", "Locked.")</c>. No resource files, nothing to keep in sync.
///
/// The language comes from the "language" setting (system / tr / en). A phone request can
/// override it for the duration of that request (<see cref="Use"/>), so error messages come
/// back in the phone's language.
/// </summary>
public static class L
{
    private static volatile string _setting = "system";
    private static readonly AsyncLocal<string?> Override = new();

    /// <summary>"system", "tr" or "en".</summary>
    public static string Setting
    {
        get => _setting;
        set => _setting = IsLanguage(value) ? value : "system";
    }

    public static bool IsLanguage(string? s) => s is "system" or "tr" or "en";

    /// <summary>Resolved language: "tr" or "en".</summary>
    public static string Current => Resolve(Override.Value ?? _setting);

    public static bool English => Current == "en";

    public static string T(string tr, string en) => English ? en : tr;

    public static string Resolve(string? setting) => setting switch
    {
        "tr" => "tr",
        "en" => "en",
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? "tr" : "en",
    };

    /// <summary>Use a language for the current async flow (one phone request).</summary>
    public static IDisposable Use(string? language)
    {
        string? previous = Override.Value;
        Override.Value = language is "tr" or "en" ? language : null;
        return new Restore(previous);
    }

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => Override.Value = previous;
    }
}
