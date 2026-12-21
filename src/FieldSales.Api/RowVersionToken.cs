using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api;

internal static class RowVersionToken
{
    public const int Length = 8;

    public static bool TryParse(string? value, [NotNullWhen(true)] out byte[]? version)
    {
        if (string.IsNullOrEmpty(value))
        {
            version = null;
            return false;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(value);
            if (bytes.Length == Length)
            {
                version = bytes;
                return true;
            }
        }
        catch (FormatException)
        {
        }

        version = null;
        return false;
    }

    public static byte[] Parse(string? value, Func<Exception> createValidationException) =>
        TryParse(value, out byte[]? version) ? version : throw createValidationException();

    public static byte[] EnsureMatch(byte[] current, string? supplied, Func<Exception> createValidationException)
    {
        byte[] version = Parse(supplied, createValidationException);
        if (!current.SequenceEqual(version))
            throw new DbUpdateConcurrencyException();
        return version;
    }
}
