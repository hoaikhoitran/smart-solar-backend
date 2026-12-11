using System.Text.RegularExpressions;
using SmartSolar.Modules.Identity.Constants;

namespace SmartSolar.Modules.Files;

/// <summary>What a purpose accepts: content types (detected from magic bytes), extensions, size and key prefix.</summary>
public sealed record FilePurposePolicy(
    string Purpose,
    string KeyPrefix,
    IReadOnlyList<string> AllowedContentTypes,
    long MaxSizeBytes,
    bool RequireVerifiedChecksum);

/// <summary>
/// Configuration section "Storage". The frontend uploads; the backend only verifies. Object keys
/// must be <c>{purpose prefix}{uploader user id}/{name}</c>, which ties every object to the identity that
/// registers it and prevents attaching another user's object.
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public string Provider { get; set; } = "S3";

    /// <summary>Default bucket used when a registration omits it.</summary>
    public string DefaultBucket { get; set; } = "";

    /// <summary>Buckets the backend accepts references to (comma separated). Empty = only <see cref="DefaultBucket"/>.</summary>
    public string AllowedBuckets { get; set; } = "";

    public S3VerificationOptions S3 { get; set; } = new();

    /// <summary>
    /// Absolute https origin through which anonymous visitors reach <c>GET /api/files/public/{fileId}</c> (normally the frontend origin,
    /// whose <c>/api</c> proxy forwards to this API). Uploaded catalog images are stored as <c>{PublicFileBaseUrl}/api/files/public/{id}</c>,
    /// so the bucket stays private: the endpoint redirects to a short-lived presigned URL. Empty = device uploads for catalog images are off
    /// (503 STORAGE_PUBLIC_URL_NOT_CONFIGURED); https links to externally hosted pictures keep working.
    /// </summary>
    public string PublicFileBaseUrl { get; set; } = "";

    public IReadOnlyList<string> Buckets()
    {
        var list = AllowedBuckets.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!string.IsNullOrWhiteSpace(DefaultBucket) && !list.Contains(DefaultBucket)) list.Add(DefaultBucket);
        return list;
    }
}

/// <summary>Read-only credential used only for verification (HEAD + bounded GET). Empty keys = default AWS credential chain.</summary>
public sealed class S3VerificationOptions
{
    public bool Enabled { get; set; }
    public string Region { get; set; } = "ap-southeast-1";
    /// <summary>Custom endpoint for S3-compatible stores (MinIO, R2...). Empty = AWS.</summary>
    public string? ServiceUrl { get; set; }
    public bool ForcePathStyle { get; set; }
    public string? AccessKeyId { get; set; }
    public string? SecretAccessKey { get; set; }
    public int TimeoutSeconds { get; set; } = 15;
    /// <summary>
    /// Only accept objects that carry an S3 version id (bucket versioning enabled), so every reference is
    /// pinned to immutable content. Disable only for stores without versioning, accepting that an upload
    /// to the same key could replace a verified file (detected by the integrity re-check).
    /// </summary>
    public bool RequireObjectVersioning { get; set; } = true;

    public const int MinPresignedUrlTtlSeconds = 30;
    public const int MaxPresignedUrlTtlSeconds = 3600;

    /// <summary>
    /// Lifetime of presigned read URLs (validated at startup to 30–3600 s). A per-request lifetime never exceeds it.
    /// The URL works for anyone who holds it until it expires, so keep it short.
    /// </summary>
    public int PresignedUrlTtlSeconds { get; set; } = 300;

    /// <summary>HEAD the pinned object version before signing, so a deleted object answers 410 instead of a URL that fails.</summary>
    public bool VerifyObjectBeforeSigning { get; set; } = true;
}

public static partial class FilePolicies
{
    public const string Pdf = "application/pdf";
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";
    public const string Webp = "image/webp";
    public const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string PlainText = "text/plain";
    public const string Markdown = "text/markdown";

    private const long Mb = 1024 * 1024;

    public static readonly IReadOnlyDictionary<string, FilePurposePolicy> ByPurpose = new Dictionary<string, FilePurposePolicy>
    {
        [FilePurposes.OnSiteSurveyEvidence] = new(FilePurposes.OnSiteSurveyEvidence, "onsite-surveys/", [Jpeg, Png, Webp, Pdf], 15 * Mb, true),
        [FilePurposes.QuotationDocument] = new(FilePurposes.QuotationDocument, "quotations/", [Pdf], 20 * Mb, true),
        [FilePurposes.ContractDocument] = new(FilePurposes.ContractDocument, "contracts/official/", [Pdf], 20 * Mb, true),
        [FilePurposes.SignedContract] = new(FilePurposes.SignedContract, "contracts/signed/", [Pdf], 20 * Mb, true),
        [FilePurposes.InstallationEvidence] = new(FilePurposes.InstallationEvidence, "installations/", [Jpeg, Png, Webp], 15 * Mb, true),
        [FilePurposes.KnowledgeDocument] = new(FilePurposes.KnowledgeDocument, "knowledge/", [Pdf, Docx, PlainText, Markdown], 50 * Mb, true),
        [FilePurposes.ProjectDocument] = new(FilePurposes.ProjectDocument, "project-documents/", [Pdf, Jpeg, Png], 20 * Mb, true),
        [FilePurposes.ServiceEvidence] = new(FilePurposes.ServiceEvidence, "after-sales/", [Jpeg, Png, Webp], 15 * Mb, true),
        [FilePurposes.ProductImage] = new(FilePurposes.ProductImage, "products/", [Jpeg, Png, Webp], 10 * Mb, true),
        [FilePurposes.PackageImage] = new(FilePurposes.PackageImage, "packages/", [Jpeg, Png, Webp], 10 * Mb, true),
        [FilePurposes.PaymentEvidence] = new(FilePurposes.PaymentEvidence, "payments/cash/", [Pdf, Jpeg, Png, Webp], 15 * Mb, true),
        [FilePurposes.SignedContractPage] = new(FilePurposes.SignedContractPage, "contracts/signed-pages/", [Jpeg, Png, Webp, Pdf], 20 * Mb, true),
        // PNG / JPEG only: the image is embedded into the finalized PDF.
        [FilePurposes.ContractSignature] = new(FilePurposes.ContractSignature, "contracts/signatures/", [Png, Jpeg], 2 * Mb, true),
        [FilePurposes.FinalizedContract] = new(FilePurposes.FinalizedContract, "contracts/finalized/", [Pdf], 20 * Mb, true),
        [FilePurposes.AcceptanceEvidence] = new(FilePurposes.AcceptanceEvidence, "installations/acceptance/", [Jpeg, Png, Webp, Pdf], 15 * Mb, true),
        [FilePurposes.CollectionEvidence] = new(FilePurposes.CollectionEvidence, "collections/", [Pdf, Jpeg, Png, Webp], 15 * Mb, true),
    };

    /// <summary>
    /// Roles that may request an upload URL for each purpose: the roles whose endpoints later attach files of that purpose.
    /// Attaching still checks the uploader, the business object and its state.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> UploaderRoles = new Dictionary<string, string[]>
    {
        [FilePurposes.OnSiteSurveyEvidence] = [RoleCodes.Technician],
        [FilePurposes.InstallationEvidence] = [RoleCodes.Technician],
        // Manager/Admin (2026-12-08): the manufacturer's evidence of an approved off-site replacement (attaching checks the off-site device and the approver).
        [FilePurposes.ServiceEvidence] = [RoleCodes.Technician, RoleCodes.Customer, RoleCodes.Manager, RoleCodes.Admin],
        [FilePurposes.QuotationDocument] = [RoleCodes.Sales],
        // Manager/Admin prepare and publish contracts since 2026-11-17 (Sales is consult-only).
        [FilePurposes.ContractDocument] = [RoleCodes.Manager, RoleCodes.Admin],
        // Paper contracts (2026-11-18): the customer may upload the scan, or the Sales owner / a Manager or Admin uploads the scan of the
        // physically signed paper. Attaching still checks the request ownership and the contract state.
        [FilePurposes.SignedContract] = [RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin],
        [FilePurposes.ProjectDocument] = [RoleCodes.Manager, RoleCodes.Admin],
        [FilePurposes.KnowledgeDocument] = [RoleCodes.Admin],
        // The roles that manage the catalog (AdminProductsController) and the package catalog (AdminAfterSalesController).
        [FilePurposes.ProductImage] = [RoleCodes.Admin, RoleCodes.Manager],
        [FilePurposes.PackageImage] = [RoleCodes.Admin],
        // Cash receipts (2026-11-27): the assigned technician photographs the physical receipt; attaching checks the uploader, the open CASH payment
        // of the installment the technician is assigned to and its state. Direct cash confirmations (2026-11-29): Sales (operator) and Admin
        // (fallback) upload their own evidence; a Manager no longer confirms cash, so it no longer uploads payment evidence (the purpose has no other use).
        [FilePurposes.PaymentEvidence] = [RoleCodes.Sales, RoleCodes.Admin, RoleCodes.Technician],
        [FilePurposes.SignedContractPage] = [RoleCodes.Technician, RoleCodes.Manager, RoleCodes.Admin],
        // In-app signing (Business V3): only the signer uploads their own handwriting image; a technician never signs for the customer.
        [FilePurposes.ContractSignature] = [RoleCodes.Customer, RoleCodes.Manager, RoleCodes.Admin],
        // Generated by the backend only: no client may upload it.
        [FilePurposes.FinalizedContract] = [],
        [FilePurposes.AcceptanceEvidence] = [RoleCodes.Customer],
        [FilePurposes.CollectionEvidence] = [RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin],
    };

    /// <summary>Declared content type, file name extension and size against the purpose; null when they are acceptable.</summary>
    public static (string Code, string Message)? CheckTypeAndSize(FilePurposePolicy policy, string declaredContentType, string fileName, long sizeBytes)
    {
        if (!policy.AllowedContentTypes.Contains(declaredContentType) || !ExtensionMatches(declaredContentType, fileName))
            return (FileErrorCodes.TypeNotAllowed,
                $"Allowed types for {policy.Purpose}: {string.Join(", ", policy.AllowedContentTypes)} with a matching file extension.");
        if (sizeBytes <= 0 || sizeBytes > policy.MaxSizeBytes)
            return (FileErrorCodes.TooLarge, $"Files for {policy.Purpose} must be between 1 byte and {policy.MaxSizeBytes} bytes.");
        return null;
    }

    private static readonly IReadOnlyDictionary<string, string[]> Extensions = new Dictionary<string, string[]>
    {
        [Pdf] = [".pdf"], [Jpeg] = [".jpg", ".jpeg"], [Png] = [".png"], [Webp] = [".webp"], [Docx] = [".docx"],
        [PlainText] = [".txt"], [Markdown] = [".md", ".markdown"],
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-/]{0,510}$")]
    private static partial Regex KeyCharacters();

    /// <summary>Rejects traversal, absolute paths, URLs, empty segments and foreign owners.</summary>
    public static string? ValidateKey(FilePurposePolicy policy, string objectKey, Guid uploaderUserId)
    {
        if (string.IsNullOrWhiteSpace(objectKey) || !KeyCharacters().IsMatch(objectKey))
            return "The object key contains characters that are not allowed.";
        if (objectKey.Contains("..") || objectKey.Contains("//") || objectKey.EndsWith('/'))
            return "The object key must not contain '..', empty segments or end with '/'.";
        var expected = $"{policy.KeyPrefix}{uploaderUserId:D}/";
        if (!objectKey.StartsWith(expected, StringComparison.Ordinal) || objectKey.Length == expected.Length)
            return $"The object key must start with '{policy.KeyPrefix}{{yourUserId}}/'.";
        return null;
    }

    /// <summary>The first registered extension of a content type (".jpg" for image/jpeg), or null for an unknown type.</summary>
    public static string? CanonicalExtension(string contentType) => Extensions.TryGetValue(contentType, out var extensions) ? extensions[0] : null;

    /// <summary>
    /// Defence in depth before signing a read URL for a stored object key: no traversal, no absolute path, no empty segment,
    /// only allowed characters, and the key must sit under the purpose prefix (so a row can never be used to sign an
    /// object outside its purpose's area of the bucket).
    /// </summary>
    public static bool IsSignableKey(FilePurposePolicy policy, string? objectKey)
        => !string.IsNullOrWhiteSpace(objectKey) && KeyCharacters().IsMatch(objectKey) && !objectKey.Contains("..") && !objectKey.Contains("//")
           && !objectKey.StartsWith('/') && !objectKey.EndsWith('/') && objectKey.StartsWith(policy.KeyPrefix, StringComparison.Ordinal)
           && objectKey.Length > policy.KeyPrefix.Length;

    public static bool ExtensionMatches(string contentType, string fileName)
        => Extensions.TryGetValue(contentType, out var extensions)
           && extensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    /// <summary>Content type from the first bytes of the object; null when unknown. Text types are accepted only by declared type.</summary>
    public static string? DetectContentType(ReadOnlySpan<byte> prefix, string declaredContentType)
    {
        if (prefix.StartsWith("%PDF-"u8)) return Pdf;
        if (prefix.Length >= 3 && prefix[0] == 0xFF && prefix[1] == 0xD8 && prefix[2] == 0xFF) return Jpeg;
        if (prefix.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return Png;
        if (prefix.Length >= 12 && prefix[..4].SequenceEqual("RIFF"u8) && prefix[8..12].SequenceEqual("WEBP"u8)) return Webp;
        if (prefix.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 })) return declaredContentType == Docx ? Docx : null;
        if (declaredContentType is PlainText or Markdown && LooksLikeText(prefix)) return declaredContentType;
        return null;
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> prefix)
    {
        foreach (var b in prefix)
        {
            if (b == 0) return false;
            if (b < 0x09 || (b > 0x0D && b < 0x20)) return false;
        }
        return true;
    }
}
