using System.Globalization;
using System.Text.RegularExpressions;

namespace IterVC.Desktop.Services;

/// <summary>
/// The <c>{scroll}</c> Chatbox token: the template line that contains it keeps a fixed width and, when its
/// text is longer, scrolls through it like a marquee, a few characters per update. <c>{scroll:N}</c> sets
/// the width in characters. Pure functions, so the behavior is unit tested without OSC.
/// </summary>
internal static partial class ChatboxMarquee
{
    /// <summary>
    /// About one Chatbox line of typical text: VRChat uses a proportional font, so there is no exact
    /// count, but 28 text characters are close to the 30-character {flakes} bar without wrapping.
    /// {scroll:N} is only needed for another width.
    /// </summary>
    public const int DefaultWidth = 28;
    public const int MinimumWidth = 8;

    /// <summary>The Chatbox accepts 144 characters in total.</summary>
    public const int MaximumWidth = 144;

    /// <summary>Characters the text moves per update (the worker updates once per second).</summary>
    public const int StepPerUpdate = 3;

    /// <summary>Space between the end of the text and its next repetition.</summary>
    public const string Gap = "   ";

    [GeneratedRegex(@"\{scroll(?::(\d{1,3}))?\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    public static bool HasToken(string template) => TokenPattern().IsMatch(template);

    /// <summary>
    /// Splits a template into lines. A line with the token gets its scroll width and loses the token;
    /// other lines get null. Windows line breaks are normalized.
    /// </summary>
    public static IReadOnlyList<(string Line, int? Width)> ParseLines(string template)
    {
        var lines = template.Replace("\r\n", "\n").Split('\n');
        var result = new List<(string, int?)>(lines.Length);
        foreach (var line in lines)
        {
            var match = TokenPattern().Match(line);
            if (!match.Success)
            {
                result.Add((line, null));
                continue;
            }

            var width = match.Groups[1].Success && int.TryParse(match.Groups[1].Value, out var requested)
                ? Math.Clamp(requested, MinimumWidth, MaximumWidth)
                : DefaultWidth;
            result.Add((TokenPattern().Replace(line, string.Empty), width));
        }

        return result;
    }

    /// <summary>
    /// The part of <paramref name="text"/> shown at <paramref name="tick"/>: the whole text when it fits,
    /// otherwise <paramref name="width"/> characters of the text looping with a gap. Counts user-perceived
    /// characters, so emoji and accented letters are never cut in half.
    /// </summary>
    public static string Window(string text, int width, int tick)
    {
        var characters = TextElements(text.Trim());
        if (characters.Count <= width) return text.Trim();

        var loop = characters.Concat(TextElements(Gap)).ToList();
        var start = (int)((long)Math.Max(tick, 0) * StepPerUpdate % loop.Count);
        var window = new System.Text.StringBuilder();
        for (var i = 0; i < width; i++) window.Append(loop[(start + i) % loop.Count]);
        return window.ToString();
    }

    private static List<string> TextElements(string text)
    {
        var elements = new List<string>(text.Length);
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext()) elements.Add(enumerator.GetTextElement());
        return elements;
    }
}
