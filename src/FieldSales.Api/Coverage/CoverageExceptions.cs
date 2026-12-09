using FieldSales.Directory.Contracts;

// CoverageEndpoints.GuardAsync maps each of these to its HTTP answer.

namespace FieldSales.Api.Coverage;

// The request is invalid: answered with 400 and the field to correct.
public sealed class CoverageValidationException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

// The actor may not read or change this: answered with 403.
public sealed class CoverageReadForbiddenException : Exception;

// The data changed or already holds this: answered with 409.
public sealed class CoverageConflictException(string message) : Exception(message);

// The confirmed preview no longer matches the data: answered with 409 and the refreshed preview.
public sealed class CoveragePreviewChangedException(AssignmentImpactDetails preview) : Exception("The data changed. Review the refreshed impact before saving.")
{
    public AssignmentImpactDetails Preview { get; } = preview;
}

// Staff identities could not be verified, so nothing is saved: answered with 503.
public sealed class CoverageIdentityUnavailableException : Exception
{
    public CoverageIdentityUnavailableException() : base("Staff identities could not be verified. Try again before saving.") { }
    public CoverageIdentityUnavailableException(Exception inner) : base("Staff identities could not be verified. Try again before saving.", inner) { }
}
