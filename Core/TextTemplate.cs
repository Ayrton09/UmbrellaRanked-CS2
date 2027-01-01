using System.Text.RegularExpressions;

namespace UmbrellaRanked.Core;

/// <summary>Formats the texts of the language files, which server owners edit by hand.</summary>
public static partial class TextTemplate
{
    // Escaped braces, numbered parameters such as {0}, {0, -5} or {0:n1} (string.Format allows
    // spaces around the alignment), and any other brace.
    [GeneratedRegex(@"\{\{|\}\}|\{(?<index>[0-9]{1,4}) *(?:, *-?[0-9]{1,4} *)?(?::[^{}]*)?\}|[{}]")]
    private static partial Regex Braces();

    /// <summary>
    /// string.Format that shows what is not a parameter, such as "{lightredd}", as written.
    /// </summary>
    public static string Format(string template, object[] args)
    {
        var escaped = Braces().Replace(template, match =>
        {
            var index = match.Groups["index"];
            var isValid = index.Success ? int.Parse(index.Value) < args.Length : match.Length == 2;
            return isValid ? match.Value : match.Value.Replace("{", "{{").Replace("}", "}}");
        });

        try
        {
            return string.Format(escaped, args);
        }
        catch (FormatException)
        {
            // A parameter with a format its value does not accept, such as {0:q}.
            return template;
        }
    }
}
