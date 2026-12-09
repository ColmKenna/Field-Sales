using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace FieldSales.Api.Coverage;

// Proofs are deliberately process-local. Restart/another instance requires a fresh
// preview, never a guessed or stale confirmation. No new schema or persisted secret.
public sealed class AssignmentPreviewProofs(TimeProvider clock)
{
    private readonly IDataProtector protector = new EphemeralDataProtectionProvider().CreateProtector("FieldSales.AssignmentPreview.v1");
    public string Issue(string actor, string command, string fingerprint) => protector.Protect(JsonSerializer.Serialize(
        new Proof(actor, command, fingerprint, clock.GetUtcNow().AddMinutes(30))));

    public bool Matches(string? value, bool confirmed, string actor, string command, string fingerprint)
    {
        if (!confirmed || string.IsNullOrEmpty(value) || value.Length > 16384)
            throw new CoverageValidationException("PreviewProof", "Review the impact and explicitly confirm this assignment change.");
        Proof? proof;
        try { proof = JsonSerializer.Deserialize<Proof>(protector.Unprotect(value)); }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        { throw new CoverageValidationException("PreviewProof", "This preview is invalid. Review the impact again."); }
        if (proof is null || proof.Actor != actor || proof.Command != command)
            throw new CoverageValidationException("PreviewProof", "This preview does not confirm this assignment change. Review it again.");
        return proof.ExpiresAt > clock.GetUtcNow() && proof.Fingerprint == fingerprint;
    }
    private sealed record Proof(string Actor, string Command, string Fingerprint, DateTimeOffset ExpiresAt);
}
