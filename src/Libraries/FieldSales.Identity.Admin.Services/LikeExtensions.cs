using System.Text;

namespace FieldSales.Identity.Services;

public static class LikeExtensions
{
    /// <summary>
    ///     Escapes characters used as wildcards in SQL LIKE statements (%, _, [, ])
    ///     so they can be searched as literal characters.
    /// </summary>
    /// <param name="input">The string to escape.</param>
    /// <returns>The escaped string.</returns>
    public static string? EscapeLikePattern(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var escaped = new StringBuilder(input.Length);
        foreach (char character in input)
        {
            switch (character)
            {
                case '[':
                    escaped.Append("[[]");
                    break;
                case ']':
                    escaped.Append("[]]");
                    break;
                case '%':
                    escaped.Append("[%]");
                    break;
                case '_':
                    escaped.Append("[_]");
                    break;
                default:
                    escaped.Append(character);
                    break;
            }
        }

        return escaped.ToString();
    }

    /// <summary>
    ///     Escapes SQL LIKE wildcard characters (%, _, [, ]) and the escape character itself
    ///     using the specified escape character, for use with <c>EF.Functions.Like(value, pattern, escapeCharacter)</c>
    ///     across both SQL Server and SQLite.
    /// </summary>
    /// <param name="input">The string to escape.</param>
    /// <param name="escapeCharacter">The LIKE ESCAPE character (for example, <c>'\'</c>).</param>
    /// <returns>The escaped string.</returns>
    public static string? EscapeLikePattern(string? input, char escapeCharacter)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var escaped = new StringBuilder(input.Length);
        foreach (char character in input)
        {
            if (character == escapeCharacter || character is '%' or '_' or '[' or ']')
            {
                escaped.Append(escapeCharacter);
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }
}