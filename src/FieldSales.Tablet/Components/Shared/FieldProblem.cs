namespace FieldSales.Tablet.Components.Shared;

/// <summary>
///     Ties an input to the problem shown under it (WCAG 2.2 SC 3.3.1, 4.1.2): while there is a problem the input is
///     <c>aria-invalid</c> and described by the message, so a screen reader says what is wrong when the input has focus.
///     Splat <see cref="For"/> onto the input and give the message <see cref="MessageId"/>.
/// </summary>
public static class FieldProblem
{
    private static readonly IReadOnlyDictionary<string, object> None = new Dictionary<string, object>();

    public static string MessageId(string inputId) => inputId + "-problem";

    public static IReadOnlyDictionary<string, object> For(string inputId, string? problem) => problem is null ? None
        : new Dictionary<string, object> { ["aria-invalid"] = "true", ["aria-describedby"] = MessageId(inputId) };
}
