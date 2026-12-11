using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Modules.CustomerContracts;

/// <summary>
/// SmartSolar's own identity printed on finalized contracts (section <c>ContractDocument:Company</c>). Never invented: while the legal name or address is
/// missing, generation stays FAILED with COMPANY_IDENTITY_NOT_CONFIGURED and the readiness check reports it. Frozen into each document when it is finalized.
/// </summary>
public sealed class ContractDocumentOptions
{
    public const string SectionName = "ContractDocument";
    public CompanyIdentity Company { get; set; } = new();
    /// <summary>Automatic retries of a failed generation (the sweep); the authorized retry endpoint is not limited.</summary>
    public int MaxAutomaticAttempts { get; set; } = 5;

    public bool IsCompanyConfigured => !string.IsNullOrWhiteSpace(Company.LegalName) && !string.IsNullOrWhiteSpace(Company.Address);
}

public sealed class CompanyIdentity
{
    public string LegalName { get; set; } = "";
    public string Address { get; set; } = "";
    public string? TaxCode { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
}

public sealed record FinalSignature(string Party, string SignerName, string SignerRole, string? SignatoryTitle, DateTimeOffset SignedAtLocal, Guid SignatureFileId,
    string SignatureFileSha256, string Method);

/// <summary>
/// What is stored for a finalized contract: the EXACT frozen signing content both parties signed (as its serialized text, so its SHA-256 can be re-verified)
/// plus the actual signature records. Nothing contractual is reconstructed from current records.
/// </summary>
public sealed record FinalDocumentPackage(string SnapshotJson, string SnapshotSha256, IReadOnlyList<FinalSignature> Signatures, DateTimeOffset FinalizedAtLocal);

/// <summary>The renderer input: the verified frozen content, its hash and the signature records.</summary>
public sealed record FinalContractModel(ContractSigningContent Content, string DocumentHash, IReadOnlyList<FinalSignature> Signatures, DateTimeOffset FinalizedAtLocal);

/// <summary>Renders the finalized contract PDF (implemented in Infrastructure). Pure: the same inputs give the same document content.</summary>
public interface IContractPdfRenderer
{
    string Version { get; }
    byte[] Render(FinalContractModel model, IReadOnlyDictionary<Guid, byte[]> signatureImages);
}

public sealed record ContractFinalDocumentView(Guid ContractId, string Status, int Attempts, string? LastError, DateTimeOffset RequestedAt, DateTimeOffset? LastAttemptAt,
    DateTimeOffset? GeneratedAt, string DocumentHash, int ApprovedRevision, int SigningSession, string PackageSha256, string? PdfSha256, long? PdfSizeBytes,
    string? RendererVersion, Guid? FileId);

/// <summary>
/// Server-side generation of the finalized signed contract PDF (Business V3). The package (frozen signing content + signature records) is stored PENDING in the
/// completing signing transaction; rendering and storage happen afterwards, claimed by one worker at a time (lease on the row, optimistic revision), from the
/// verified package only (package SHA-256 and signing-content SHA-256 re-checked). GENERATED is recorded only with a stored, registered, hashed file; any
/// failure records FAILED with a sanitized code (details only in logs), never touches the signatures, and an object whose registration failed is removed when no
/// other worker holds the document. One object key per package (no accumulation of orphan objects across retries).
/// </summary>
public sealed class ContractFinalDocumentService(IContractUnitOfWork contracts, IFileStore fileStore, IServerStorageObjects storage, StorageOptions storageOptions,
    ContractDocumentOptions options, TimeProvider time, ILogger<ContractFinalDocumentService> logger, IContractPdfRenderer? renderer = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const long MaxSignatureBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>Builds the PENDING row from the verified frozen snapshot and the signature records (inside the completing signing transaction).</summary>
    public static ContractFinalDocument CreatePending(ContractSigningSnapshot snapshot, IReadOnlyList<FinalSignature> signatures, Guid requestedByUserId, DateTimeOffset finalizedAtLocal,
        DateTimeOffset now)
    {
        var json = JsonSerializer.Serialize(new FinalDocumentPackage(snapshot.ContentJson, snapshot.ContentSha256, signatures, finalizedAtLocal), Json);
        return new ContractFinalDocument
        {
            Id = Guid.NewGuid(), ContractId = snapshot.ContractId, Status = ContractFinalDocumentStatuses.Pending, PackageJson = json,
            PackageSha256 = SigningContentSerializer.Sha256(json), DocumentHash = snapshot.ContentSha256, ApprovedRevision = snapshot.ApprovedRevision,
            SigningSession = snapshot.SigningSession, RequestedByUserId = requestedByUserId, RequestedAt = now, UpdatedAt = now,
        };
    }

    public async Task<OperationResult<ContractFinalDocumentView>> StatusAsync(Guid contractId, CancellationToken cancellationToken)
        => await contracts.FindFinalDocumentAsync(contractId, false, cancellationToken) is { } doc
            ? OperationResult<ContractFinalDocumentView>.Ok(View(doc))
            : OperationResult<ContractFinalDocumentView>.Fail(ContractSigningErrorCodes.FinalDocumentNotFound, "No finalized document exists for this contract (not signed in the app).");

    /// <summary>Authorized retry (Manager / Admin): generates the PDF when it is not GENERATED yet (not limited by the automatic attempt count).</summary>
    public async Task<OperationResult<ContractFinalDocumentView>> RetryAsync(Guid staffUserId, Guid contractId, CancellationToken cancellationToken)
    {
        var allowed = await contracts.IsActiveStaffAsync(staffUserId, [RoleCodes.Manager, RoleCodes.Admin], cancellationToken);
        if (!allowed) return OperationResult<ContractFinalDocumentView>.Fail(CommonErrorCodes.Forbidden, "Only an active Manager or Admin can retry the document generation.");
        return await GenerateAsync(contractId, cancellationToken);
    }

    /// <summary>Background retry of PENDING / FAILED (and expired GENERATING) documents below the automatic attempt limit.</summary>
    public async Task<int> RetryPendingAsync(int max, CancellationToken cancellationToken)
    {
        var due = await contracts.ListFinalDocumentsToGenerateAsync(time.GetUtcNow().AddMinutes(-2), Math.Clamp(options.MaxAutomaticAttempts, 1, 20), max, cancellationToken);
        var done = 0;
        foreach (var contractId in due)
            if ((await GenerateAsync(contractId, cancellationToken)).Value?.Status == ContractFinalDocumentStatuses.Generated) done++;
        return done;
    }

    public async Task<OperationResult<ContractFinalDocumentView>> GenerateAsync(Guid contractId, CancellationToken cancellationToken)
    {
        // 1. Claim (one worker at a time): GENERATING with a lease token; a concurrent claimer loses on the revision and leaves.
        var leaseToken = Guid.NewGuid();
        ContractFinalDocument? claimed;
        try
        {
            claimed = await contracts.ExecuteInTransactionAsync<ContractFinalDocument?>(async token =>
            {
                var doc = await contracts.FindFinalDocumentAsync(contractId, true, token);
                var now = time.GetUtcNow();
                if (doc is null || doc.Status == ContractFinalDocumentStatuses.Generated
                    || (doc.Status == ContractFinalDocumentStatuses.Generating && doc.LeaseUntil > now)) return (null, false);
                doc.Status = ContractFinalDocumentStatuses.Generating;
                doc.LeaseToken = leaseToken;
                doc.LeaseUntil = now + Lease;
                doc.Attempts++;
                doc.LastAttemptAt = now;
                doc.UpdatedAt = now;
                doc.Revision++;
                await contracts.SaveChangesAsync(token);
                return (doc, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            claimed = null;
        }
        if (claimed is null)
            return await contracts.FindFinalDocumentAsync(contractId, false, cancellationToken) is { } current
                ? OperationResult<ContractFinalDocumentView>.Ok(View(current))
                : OperationResult<ContractFinalDocumentView>.Fail(ContractSigningErrorCodes.FinalDocumentNotFound, "No finalized document exists for this contract.");

        // Location of THIS attempt's object (set before the write), so cancellation or a failure can remove exactly this object and nothing else.
        StorageObjectLocation? attempted = null;
        try
        {
            // 2. Verify, render and store outside any transaction.
            string? failure = null;
            StoredFile? registered = null;
            StorageObjectLocation? uploaded = null;
            string? pdfSha = null;
            long size = 0;
            try
            {
                failure = Prepare(claimed, out var model);
                if (failure is null)
                {
                    var images = new Dictionary<Guid, byte[]>();
                    foreach (var signature in model!.Signatures)
                    {
                        var file = await fileStore.FindAsync(signature.SignatureFileId, cancellationToken);
                        var bytes = file is null ? null
                            : await storage.GetAsync(new StorageObjectLocation(file.Bucket, file.ObjectKey, file.ObjectVersionId), MaxSignatureBytes, cancellationToken);
                        if (bytes is null || SigningContentSerializer.Sha256Bytes(bytes) != signature.SignatureFileSha256.ToLowerInvariant())
                        {
                            failure = $"SIGNATURE_IMAGE_UNAVAILABLE_OR_CHANGED_{signature.Party}";
                            break;
                        }
                        images[signature.SignatureFileId] = bytes;
                    }
                    if (failure is null)
                    {
                        byte[] pdf;
                        try
                        {
                            pdf = renderer!.Render(model, images);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogError(ex, "Finalized contract PDF of {ContractId}: rendering failed.", contractId);
                            throw new GenerationFailure("RENDERING_FAILED");
                        }
                        pdfSha = SigningContentSerializer.Sha256Bytes(pdf);
                        size = pdf.LongLength;
                        // One object per generation attempt (lease token): an attempt whose lease expired can never overwrite or remove another attempt's object.
                        var key = $"{FilePolicies.ByPurpose[FilePurposes.FinalizedContract].KeyPrefix}{contractId}/{claimed.PackageSha256}-{leaseToken:N}.pdf";
                        attempted = new StorageObjectLocation(storageOptions.DefaultBucket, key);
                        try
                        {
                            uploaded = await storage.PutAsync(storageOptions.DefaultBucket, key, pdf, FilePolicies.Pdf, cancellationToken);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogError(ex, "Finalized contract PDF of {ContractId}: storage write failed.", contractId);
                            throw new GenerationFailure("STORAGE_WRITE_FAILED");
                        }
                        var now = time.GetUtcNow();
                        registered = new StoredFile
                        {
                            Id = Guid.NewGuid(), Purpose = FilePurposes.FinalizedContract, Provider = storageOptions.Provider, Bucket = uploaded.Bucket, ObjectKey = uploaded.ObjectKey,
                            OriginalFileName = $"{model.Content.ContractNumber}-signed.pdf", DeclaredContentType = FilePolicies.Pdf, DeclaredSizeBytes = size,
                            DeclaredChecksumSha256 = pdfSha, ObjectVersionId = uploaded.VersionId, VerifiedContentType = FilePolicies.Pdf, VerifiedSizeBytes = size,
                            VerifiedChecksumSha256 = pdfSha, Status = FileStatuses.Verified, UploadedByUserId = claimed.RequestedByUserId, VerifiedAt = now, CreatedAt = now, UpdatedAt = now,
                        };
                    }
                }
            }
            catch (GenerationFailure ex)
            {
                failure = ex.Code;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Finalized contract PDF of {ContractId}: unexpected failure.", contractId);
                failure = "GENERATION_FAILED";
            }

            // 3. Record the outcome only while still holding the lease.
            var recorded = false;
            try
            {
                recorded = await contracts.ExecuteInTransactionAsync<bool>(async token =>
                {
                    var tracked = await contracts.FindFinalDocumentAsync(contractId, true, token);
                    if (tracked is null || tracked.LeaseToken != leaseToken || tracked.Status != ContractFinalDocumentStatuses.Generating) return (false, false);
                    var now = time.GetUtcNow();
                    tracked.LeaseToken = null;
                    tracked.LeaseUntil = null;
                    tracked.UpdatedAt = now;
                    tracked.Revision++;
                    if (failure is not null || registered is null)
                    {
                        tracked.Status = ContractFinalDocumentStatuses.Failed;
                        tracked.LastError = failure ?? "GENERATION_FAILED";
                    }
                    else
                    {
                        fileStore.Add(registered);
                        tracked.Status = ContractFinalDocumentStatuses.Generated;
                        tracked.LastError = null;
                        tracked.FileId = registered.Id;
                        tracked.PdfSha256 = pdfSha;
                        tracked.PdfSizeBytes = size;
                        tracked.RendererVersion = renderer!.Version;
                        tracked.GeneratedAt = now;
                        contracts.AddEvent(new ContractEvent { Id = Guid.NewGuid(), ContractId = contractId, EventType = "FINAL_DOCUMENT_GENERATED", ActorUserId = tracked.RequestedByUserId,
                            Detail = $"pdf sha256={pdfSha} ({size} bytes); package sha256={tracked.PackageSha256}; signing content sha256={tracked.DocumentHash}", CreatedAt = now });
                    }
                    await contracts.SaveChangesAsync(token);
                    return (true, true);
                }, cancellationToken);
            }
            catch (Exception ex) when (ex is PersistenceConflictException or DuplicateObjectKeyException or FileConcurrencyException)
            {
                logger.LogWarning(ex, "Finalized contract PDF of {ContractId}: outcome not recorded (concurrent change).", contractId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Database failure: nothing recorded; the lease expires and the document is retried (the attempt's object is removed below).
                logger.LogError(ex, "Finalized contract PDF of {ContractId}: outcome not recorded (database failure).", contractId);
                recorded = false;
            }

            // 4. This attempt's own object is removed when it was not registered as the winning file (the key is unique to the attempt: another attempt's
            //    object, and a registered winner, are never touched).
            if (attempted is not null && (!recorded || registered is null || failure is not null))
                await RemoveOwnObjectAsync(uploaded ?? attempted, contractId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cancelled after (or during) the write: remove this attempt's own object unless it was registered; the lease expires and the sweep retries.
            if (attempted is not null) await RemoveOwnObjectAsync(attempted, contractId, CancellationToken.None);
            throw;
        }
        return await StatusAsync(contractId, cancellationToken);
    }

    /// <summary>
    /// Removes the object THIS attempt wrote (unique per-lease key), unless a file registration exists for it (e.g. the commit succeeded although its result
    /// was not observed). Best effort: a failure is logged and the object stays unregistered (never served).
    /// </summary>
    private async Task RemoveOwnObjectAsync(StorageObjectLocation own, Guid contractId, CancellationToken cancellationToken)
    {
        try
        {
            if (await fileStore.ExistsAsync(own.Bucket, own.ObjectKey, cancellationToken)) return;
            await storage.DeleteAsync(own, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || cancellationToken == CancellationToken.None)
        {
            logger.LogWarning(ex, "Finalized contract PDF of {ContractId}: this attempt's unregistered object was not removed.", contractId);
        }
    }

    /// <summary>Checks configuration and the integrity of the stored package (package SHA-256, signing-content SHA-256 = signed hash); null = ready.</summary>
    private string? Prepare(ContractFinalDocument doc, out FinalContractModel? model)
    {
        model = null;
        if (renderer is null) return "RENDERER_NOT_CONFIGURED";
        if (!storage.IsEnabled) return "STORAGE_NOT_CONFIGURED";
        if (SigningContentSerializer.Sha256(doc.PackageJson) != doc.PackageSha256) return "PACKAGE_INTEGRITY_FAILED";
        var package = JsonSerializer.Deserialize<FinalDocumentPackage>(doc.PackageJson, Json);
        if (package is null || SigningContentSerializer.Sha256(package.SnapshotJson) != package.SnapshotSha256 || package.SnapshotSha256 != doc.DocumentHash)
            return "SIGNING_CONTENT_INTEGRITY_FAILED";
        var content = SigningContentSerializer.Deserialize(package.SnapshotJson);
        if (string.IsNullOrWhiteSpace(content.Company.LegalName) || string.IsNullOrWhiteSpace(content.Company.Address)) return "COMPANY_IDENTITY_MISSING_IN_SIGNED_CONTENT";
        model = new FinalContractModel(content, package.SnapshotSha256, package.Signatures, package.FinalizedAtLocal);
        return null;
    }

    private sealed class GenerationFailure(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    public static ContractFinalDocumentView View(ContractFinalDocument d) => new(d.ContractId, d.Status, d.Attempts, d.LastError, d.RequestedAt, d.LastAttemptAt, d.GeneratedAt,
        d.DocumentHash, d.ApprovedRevision, d.SigningSession, d.PackageSha256, d.PdfSha256, d.PdfSizeBytes, d.RendererVersion, d.FileId);
}
