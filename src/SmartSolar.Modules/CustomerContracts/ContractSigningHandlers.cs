using System.Security.Cryptography;
using System.Text;
using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Modules.CustomerContracts;

public sealed record SignContractInput(string? DocumentHash, int? ApprovedRevision, bool AcceptTerms, string? AcceptanceStatementVersion, Guid? SignatureFileId);

public sealed record AcceptanceStatement(string Version, string Text);

public sealed record InAppSignatureView(Guid SignatureId, string Party, string SignerRole, Guid? SignerUserId, string? SignatoryTitle, string Method, string DocumentHash,
    int ApprovedRevision, string SignatureFileSha256, string AcceptanceStatementVersion, DateTimeOffset SignedAt, int SigningSession = 1,
    string Status = InAppSignatureStatuses.Valid, DateTimeOffset? WithdrawnAt = null, string? WithdrawalReason = null);

/// <summary>A company-requested reset waiting for the customer's confirmation.</summary>
public sealed record SigningResetRequestView(Guid RequestId, int SigningSession, DateTimeOffset RequestedAt, string Reason);

/// <summary>
/// What a signer reads and signs: the complete approved contract (summary, configuration, pricing, payment terms, item-level warranty schedule, terms), the
/// signing-document hash and approved revision to send back, the acceptance statement, the signing state and what still blocks it.
/// </summary>
public sealed record SigningPackageView(Guid ContractId, string ContractNumber, string ContractStatus, string State, string? DocumentHash, int? ApprovedRevision,
    AcceptanceStatement Statement, IReadOnlyList<string> Blockers, IReadOnlyList<InAppSignatureView> Signatures, ContractTechnicalReviewView Contract, string Disclaimer,
    int SigningSession = 1, SigningResetRequestView? PendingResetRequest = null, ContractFinalDocumentView? FinalDocument = null,
    ContractSigningContent? SigningContent = null, bool SigningContentFrozen = false);

public sealed record SignatoryInput(Guid UserId, string? Title, string? MandateReference);

public sealed record SignatoryView(Guid SignatoryId, Guid UserId, string Title, string? MandateReference, Guid AuthorizedByUserId, DateTimeOffset AuthorizedAt,
    DateTimeOffset? RevokedAt, string? RevokeReason);

public static class SigningStates
{
    public const string NotReady = "NOT_READY";
    public const string AwaitingCustomer = "AWAITING_CUSTOMER_SIGNATURE";
    public const string AwaitingCompany = "AWAITING_COMPANY_SIGNATURE";
    public const string SignedInApp = "SIGNED_IN_APP";
    public const string SignedOnPaper = "SIGNED_ON_PAPER";
}

/// <summary>
/// In-app handwritten contract signing (Business V3, 2026-12-11), alongside the paper-page flow. After the Manager's technical approval and the verified 30%
/// deposit (contract AWAITING_SIGNATURE), the customer signs in their own account, then an Admin-authorized company signatory counter-signs; the second
/// signature makes the contract SIGNED (no paper signature needed). Each signature binds the signer, role, method, server time, the approved contract revision
/// and the SHA-256 of the signing document; a changed document, a replay or a second signature of a party is refused. The paper flow stays available until
/// an in-app signature exists (and vice versa). The signatures are images of handwriting tied to authenticated accounts — not certified digital signatures.
/// </summary>
public sealed class ContractSigningHandlers(IContractUnitOfWork contracts, IWarrantyUnitOfWork warranty, FileService files, ContractTechnicalReviewHandlers reviews,
    WorkingCalendar calendar, TimeProvider time, Installations.IContractPaidFollowUp? readyFollowUp = null, ContractFinalDocumentService? finalDocuments = null,
    ContractDocumentOptions? documentOptions = null)
{
    public const string StatementVersion = "CONTRACT-SIGNING-V3-2026-12-11";
    public const string Disclaimer =
        "Chữ ký tay trên ứng dụng là hình ảnh chữ ký gắn với tài khoản đã xác thực và băm SHA-256 của văn bản hợp đồng; không phải chữ ký số được chứng thực (không dùng chứng thư số).";

    public static AcceptanceStatement Statement(string contractNumber) => new(StatementVersion,
        $"Tôi đã đọc toàn bộ hợp đồng {contractNumber}, bao gồm cấu hình thiết bị, giá, điều khoản thanh toán 30/70, bảng bảo hành chi tiết từng hạng mục và các điều khoản hợp đồng, "
        + "và đồng ý ký hợp đồng bằng chữ ký tay trên ứng dụng. " + Disclaimer);

    /// <summary>Only VALID signatures count; WITHDRAWN ones are kept as evidence.</summary>
    private static List<ContractInAppSignature> Valid(IEnumerable<ContractInAppSignature> signatures)
        => signatures.Where(s => s.Status == InAppSignatureStatuses.Valid).ToList();

    // ================================================================== reads

    public async Task<OperationResult<SigningPackageView>> CustomerPackageAsync(Guid customerUserId, Guid contractId, CancellationToken cancellationToken)
    {
        var c = await contracts.FindAsync(contractId, false, cancellationToken);
        if (c is null || c.CustomerUserId != customerUserId || !ContractStatuses.IsCustomerVisible(c)) return NotFound<SigningPackageView>();
        return OperationResult<SigningPackageView>.Ok(await PackageAsync(c, ContractReviewer.Customer, customerUserId, forStaff: false, cancellationToken));
    }

    public async Task<OperationResult<SigningPackageView>> StaffPackageAsync(Guid staffUserId, Guid contractId, CancellationToken cancellationToken)
    {
        var c = await contracts.FindAsync(contractId, false, cancellationToken);
        return c is null ? NotFound<SigningPackageView>()
            : OperationResult<SigningPackageView>.Ok(await PackageAsync(c, ContractReviewer.Staff, staffUserId, forStaff: true, cancellationToken));
    }

    // ================================================================== signing

    /// <summary>Customer: signs their own approved, deposit-verified contract with their own verified signature image. A technician can never call this.</summary>
    public Task<OperationResult<SigningPackageView>> SignAsCustomerAsync(Guid customerUserId, Guid contractId, SignContractInput input, CancellationToken cancellationToken)
        => SignAsync(SigningParties.Customer, customerUserId, contractId, input, cancellationToken);

    /// <summary>
    /// Company: an active Manager / Admin holding an active signatory authorization counter-signs after the customer. The Manager's technical approval is not
    /// this signature. Completes the contract: AWAITING_SIGNATURE → SIGNED.
    /// </summary>
    public Task<OperationResult<SigningPackageView>> SignAsCompanyAsync(Guid staffUserId, Guid contractId, SignContractInput input, CancellationToken cancellationToken)
        => SignAsync(SigningParties.Company, staffUserId, contractId, input, cancellationToken);

    private async Task<OperationResult<SigningPackageView>> SignAsync(string party, Guid signerUserId, Guid contractId, SignContractInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var hash = input.DocumentHash?.Trim().ToLowerInvariant();
        if (hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) errors["documentHash"] = ["The 64-character SHA-256 of the signing package you read."];
        if (input.ApprovedRevision is null) errors["approvedRevision"] = ["Required (from the signing package)."];
        if (input.SignatureFileId is null || input.SignatureFileId == Guid.Empty) errors["signatureFileId"] = ["Required: your verified CONTRACT_SIGNATURE image."];
        if (errors.Count > 0) return OperationResult<SigningPackageView>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);
        if (!input.AcceptTerms || input.AcceptanceStatementVersion != StatementVersion)
            return OperationResult<SigningPackageView>.Fail(ContractSigningErrorCodes.TermsNotAccepted,
                $"Explicitly accept the contractual terms (acceptTerms = true) with the current statement version {StatementVersion}.");

        // Who may sign: the contract's own customer; or an active Manager / Admin with an active signatory authorization.
        var contract = await contracts.FindAsync(contractId, false, cancellationToken);
        if (contract is null || (party == SigningParties.Customer && contract.CustomerUserId != signerUserId)) return NotFound<SigningPackageView>();
        string signerRole;
        ContractSignatory? signatory = null;
        if (party == SigningParties.Customer)
        {
            signerRole = RoleCodes.Customer;
        }
        else
        {
            signerRole = await warranty.IsActiveUserWithRoleAsync(signerUserId, RoleCodes.Admin, cancellationToken) ? RoleCodes.Admin
                : await warranty.IsActiveUserWithRoleAsync(signerUserId, RoleCodes.Manager, cancellationToken) ? RoleCodes.Manager : "";
            signatory = signerRole.Length == 0 ? null : await contracts.FindActiveSignatoryAsync(signerUserId, cancellationToken);
            if (signatory is null)
                return OperationResult<SigningPackageView>.Fail(ContractSigningErrorCodes.SignatoryNotAuthorized,
                    "Only an active Manager / Admin explicitly authorized by an Admin as company signatory can sign contracts.");
        }

        // The signer's own verified image (purpose, uploader, state), re-checked against storage before the transaction.
        var verified = await files.RequireVerifiedAsync([input.SignatureFileId!.Value], FilePurposes.ContractSignature, signerUserId, cancellationToken);
        if (!verified.Succeeded) return verified.As<SigningPackageView>();
        var file = verified.Value![0];
        if (file.ChecksumSha256 is null) return OperationResult<SigningPackageView>.Fail(FileErrorCodes.NotVerified, "The signature image checksum was not verified.");
        var intact = await files.VerifyIntegrityAsync(file.FileId, cancellationToken);
        if (!intact.Succeeded) return intact.As<SigningPackageView>();

        var completed = false;
        try
        {
            var outcome = await contracts.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                // Same contract lock as the deposit, the paper pages and the review steps: one signing step at a time.
                await contracts.LockContractAsync(contractId, token);
                var c = (await contracts.FindAsync(contractId, true, token))!;
                var signatures = Valid(await contracts.GetInAppSignaturesAsync(contractId, token));
                var mine = signatures.FirstOrDefault(s => s.Party == party);
                if (mine is not null)
                    return (mine.SignatureFileId == file.FileId && mine.DocumentHash == hash && mine.SignerUserId == signerUserId
                        ? OperationResult<bool>.Ok(false)   // replay of the same signature: idempotent, nothing written
                        : OperationResult<bool>.Fail(ContractSigningErrorCodes.AlreadySigned, $"The {party.ToLowerInvariant()} already signed this contract."), false);
                if (await contracts.IsSignatureFileUsedAsync(file.FileId, token))
                    return (OperationResult<bool>.Fail(FileErrorCodes.AlreadyLinked, "This signature image was already used."), false);
                var schedule = await warranty.ListContractItemsAsync(contractId, token);
                // Blockers include: approval not current, deposit, state, paper flow, company identity not configured, a pending reset request.
                if (await BlockersAsync(c, schedule, signatures, token) is { Count: > 0 } blockers)
                    return (OperationResult<bool>.Fail(ContractSigningErrorCodes.NotReady, "The contract cannot be signed in the app now.", new { blockers }), false);
                if (party == SigningParties.Company && signatures.All(s => s.Party != SigningParties.Customer))
                    return (OperationResult<bool>.Fail(ContractSigningErrorCodes.CustomerSignatureRequired, "The company counter-signs after the customer signed."), false);
                if (party == SigningParties.Company)
                {
                    // Re-checked under the contract lock: the authorization may have been revoked (or the role removed) since the request started.
                    var stillAuthorized = await contracts.FindActiveSignatoryAsync(signerUserId, token);
                    if (stillAuthorized?.Id != signatory!.Id || !await contracts.IsActiveStaffAsync(signerUserId, [signerRole], token))
                        return (OperationResult<bool>.Fail(ContractSigningErrorCodes.SignatoryNotAuthorized, "The company signatory authorization is no longer active."), false);
                }
                // The immutable signing content: frozen at the customer's signature (the first one), re-verified at the company's.
                ContractSigningSnapshot snapshot;
                if (party == SigningParties.Customer)
                {
                    if (await contracts.FindSigningSnapshotAsync(contractId, c.SigningSession, token) is not null)
                        return (OperationResult<bool>.Fail(ContractSigningErrorCodes.AlreadySigned, "This signing session already has frozen content."), false);
                    var contentJson = SigningContentSerializer.Serialize(await BuildContentAsync(c, schedule, token));
                    var contentHash = SigningContentSerializer.Sha256(contentJson);
                    if (hash != contentHash || input.ApprovedRevision != c.TechnicalApprovedRevision)
                        return (DocumentChanged(contentHash, c.TechnicalApprovedRevision), false);
                    snapshot = new ContractSigningSnapshot
                    {
                        Id = Guid.NewGuid(), ContractId = contractId, SigningSession = c.SigningSession, ApprovedRevision = c.TechnicalApprovedRevision!.Value,
                        ContentJson = contentJson, ContentSha256 = contentHash, FrozenByUserId = signerUserId, FrozenAt = time.GetUtcNow(),
                    };
                    contracts.AddSigningSnapshot(snapshot);
                }
                else
                {
                    var frozen = await contracts.FindSigningSnapshotAsync(contractId, c.SigningSession, token);
                    var customerSigned = signatures.First(s => s.Party == SigningParties.Customer);
                    if (frozen is null || SigningContentSerializer.Sha256(frozen.ContentJson) != frozen.ContentSha256 || customerSigned.DocumentHash != frozen.ContentSha256)
                        return (OperationResult<bool>.Fail(ContractSigningErrorCodes.NotReady, "The frozen signing content of this session is missing or does not match the customer's signature.",
                            new { blockers = new[] { "SIGNING_CONTENT_INTEGRITY" } }), false);
                    if (hash != frozen.ContentSha256 || input.ApprovedRevision != frozen.ApprovedRevision)
                        return (DocumentChanged(frozen.ContentSha256, frozen.ApprovedRevision), false);
                    snapshot = frozen;
                }
                var current = snapshot.ContentSha256;
                var now = time.GetUtcNow();
                contracts.AddInAppSignature(new ContractInAppSignature
                {
                    Id = Guid.NewGuid(), ContractId = contractId, Party = party, SignerUserId = signerUserId, SignerRole = signerRole, SignatoryId = signatory?.Id,
                    Method = SigningMethods.InAppHandwritten, SignatureFileId = file.FileId, SignatureFileSha256 = file.ChecksumSha256!, DocumentHash = current,
                    ApprovedRevision = c.TechnicalApprovedRevision!.Value, TermsAccepted = true, AcceptanceStatementVersion = StatementVersion, SignedAt = now,
                    SigningSession = c.SigningSession, Status = InAppSignatureStatuses.Valid,
                });
                Event(c, $"{party}_SIGNED_IN_APP", c.Status, c.Status, signerUserId,
                    $"{SigningMethods.InAppHandwritten} as {signerRole}{(signatory is null ? "" : $" ({signatory.Title})")}; document sha256={current}; approved revision {c.TechnicalApprovedRevision}; "
                    + $"signature image sha256={file.ChecksumSha256}", now);
                if (party == SigningParties.Customer)
                {
                    foreach (var signer in await contracts.ListActiveSignatoryUserIdsAsync(token))
                        contracts.AddNotification(signer, "CONTRACT_AWAITING_COMPANY_SIGNATURE", $"Khách hàng đã ký hợp đồng {c.ContractNumber}; cần đại diện công ty ký xác nhận.", now);
                }
                else
                {
                    // Both parties signed: the contract is SIGNED (ready for the readiness review); its content and warranty snapshot stay frozen.
                    contracts.AddEvent(new ContractEvent { Id = Guid.NewGuid(), ContractId = c.Id, EventType = "STATUS_CHANGED", FromStatus = c.Status,
                        ToStatus = ContractStatuses.Signed, ActorUserId = signerUserId, Detail = "signed in the app by the customer and the company (handwritten images; not a certified digital signature)",
                        CreatedAt = now });
                    c.Status = ContractStatuses.Signed;
                    c.SignedAt = now;
                    c.SignedSubmittedAt = signatures.First(s => s.Party == SigningParties.Customer).SignedAt;
                    contracts.AddNotification(c.CustomerUserId, CustomerNotificationTypes.ContractPaperSigned,
                        $"Hợp đồng {c.ContractNumber} đã được hai bên ký trên ứng dụng và được lưu trữ.", now);
                    if (await contracts.GetSurveyTechnicianAsync(c.SurveyRequestId, token) is { } technician)
                        contracts.AddNotification(technician, "CONTRACT_SIGNED_IN_APP", $"Hợp đồng {c.ContractNumber} đã được ký đầy đủ trên ứng dụng.", now);
                    // The finalized document package: exactly the frozen signing content + the actual signature records (PENDING; rendered after the commit).
                    var customerSignature = signatures.First(s => s.Party == SigningParties.Customer);
                    var names = await contracts.GetUserNamesAsync([customerSignature.SignerUserId, signerUserId], token);
                    DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, calendar.TimeZone);
                    contracts.AddFinalDocument(ContractFinalDocumentService.CreatePending(snapshot,
                    [
                        new FinalSignature(SigningParties.Customer, names.GetValueOrDefault(customerSignature.SignerUserId, "Khách hàng"), customerSignature.SignerRole, null,
                            Local(customerSignature.SignedAt), customerSignature.SignatureFileId, customerSignature.SignatureFileSha256, customerSignature.Method),
                        new FinalSignature(SigningParties.Company, names.GetValueOrDefault(signerUserId, "Đại diện SmartSolar"), signerRole, signatory!.Title, Local(now), file.FileId,
                            file.ChecksumSha256!, SigningMethods.InAppHandwritten),
                    ], signerUserId, Local(now), now));
                    completed = true;
                }
                c.UpdatedAt = now;
                c.Revision++;
                await contracts.SaveChangesAsync(token);
                return (OperationResult<bool>.Ok(true), true);
            }, cancellationToken);
            if (!outcome.Succeeded) return outcome.As<SigningPackageView>();
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<SigningPackageView>.Fail(ContractSigningErrorCodes.AlreadySigned, "The contract was signed or changed meanwhile. Reload it.");
        }
        if (completed && finalDocuments is not null)
        {
            try
            {
                await finalDocuments.GenerateAsync(contractId, cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Recorded as PENDING / FAILED: the sweep and the authorized retry generate it later; the signatures stand.
            }
        }
        if (completed && readyFollowUp is not null)
        {
            try
            {
                await readyFollowUp.ContractPaidAsync(contractId, cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The installation sweep confirms the schedule of ready contracts; the signature stands.
            }
        }
        return party == SigningParties.Customer ? await CustomerPackageAsync(signerUserId, contractId, cancellationToken) : await StaffPackageAsync(signerUserId, contractId, cancellationToken);
    }

    // ================================================================== one-sided signing resolution

    /// <summary>
    /// Customer: withdraws their own in-app signature while the company has not counter-signed (reason required). The signature stays as WITHDRAWN evidence,
    /// the signing session moves on (new document hash: the old signature cannot be replayed; its image cannot be reused) and the paper method is open again.
    /// The approved content and the deposit are untouched.
    /// </summary>
    public Task<OperationResult<SigningPackageView>> WithdrawAsCustomerAsync(Guid customerUserId, Guid contractId, string? reason, int? signingSession,
        CancellationToken cancellationToken)
        => ResetAsync(customerUserId, contractId, cancellationToken, async (c, signatures, now, token) =>
        {
            var text = Trim(reason, 500);
            if (text is null) return OperationResult<bool>.Fail(ContractErrorCodes.ReasonRequired, "A reason (at most 500 characters) is required.");
            if (signingSession != c.SigningSession)
                return OperationResult<bool>.Fail(ContractSigningErrorCodes.SessionMismatch, "The signing session changed meanwhile. Reload it.", new { currentSigningSession = c.SigningSession });
            return await WithdrawAsync(c, signatures, customerUserId, $"withdrawn by the customer: {text}", now, token);
        }, customerOnly: true);

    /// <summary>
    /// Company: an Admin or an authorized signatory asks to reset the one-sided in-app signing (reason required). Nothing changes until the customer confirms.
    /// </summary>
    public async Task<OperationResult<SigningPackageView>> RequestResetAsync(Guid staffUserId, Guid contractId, string? reason, CancellationToken cancellationToken)
    {
        var text = Trim(reason, 500);
        if (text is null) return OperationResult<SigningPackageView>.Fail(ContractErrorCodes.ReasonRequired, "A reason (at most 500 characters) is required.");
        if (!await warranty.IsActiveUserWithRoleAsync(staffUserId, RoleCodes.Admin, cancellationToken)
            && (await contracts.FindActiveSignatoryAsync(staffUserId, cancellationToken) is null
                || !await warranty.IsActiveUserWithRoleAsync(staffUserId, RoleCodes.Manager, cancellationToken)))
            return OperationResult<SigningPackageView>.Fail(ContractSigningErrorCodes.SignatoryNotAuthorized, "Only an Admin or an authorized company signatory can request a signing reset.");
        return await ResetAsync(staffUserId, contractId, cancellationToken, (c, signatures, now, _) =>
        {
            if (!signatures.Any(s => s.Party == SigningParties.Customer) || signatures.Any(s => s.Party == SigningParties.Company))
                return Task.FromResult(OperationResult<bool>.Fail(ContractSigningErrorCodes.NothingToReset, "Only a contract signed by the customer alone can be reset."));
            if (c.SigningResetRequestedAt is not null)
                return Task.FromResult(OperationResult<bool>.Fail(ContractSigningErrorCodes.NothingToReset, "A reset request is already waiting for the customer."));
            c.SigningResetRequestId = Guid.NewGuid();
            c.SigningResetRequestedAt = now;
            c.SigningResetRequestedByUserId = staffUserId;
            c.SigningResetReason = text;
            Event(c, "IN_APP_SIGNING_RESET_REQUESTED", c.Status, c.Status, staffUserId, $"session {c.SigningSession}: {text}", now);
            contracts.AddNotification(c.CustomerUserId, "CONTRACT_SIGNING_RESET_REQUESTED",
                $"SmartSolar đề nghị ký lại hợp đồng {c.ContractNumber}: {text}. Vui lòng xác nhận hoặc từ chối trong ứng dụng.", now);
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, customerOnly: false);
    }

    /// <summary>Customer: confirms (signature withdrawn, new session) or declines (request cleared) a company-requested reset.</summary>
    public Task<OperationResult<SigningPackageView>> AnswerResetAsync(Guid customerUserId, Guid contractId, bool confirm, int? signingSession, Guid? resetRequestId,
        CancellationToken cancellationToken)
        => ResetAsync(customerUserId, contractId, cancellationToken, async (c, signatures, now, token) =>
        {
            if (c.SigningResetRequestedAt is null || c.SigningResetRequestId is null)
                return OperationResult<bool>.Fail(ContractSigningErrorCodes.NothingToReset, "There is no pending signing reset request.");
            // The answer is bound to the request and session the customer saw (a newer request or session needs a new answer).
            if (resetRequestId != c.SigningResetRequestId || signingSession != c.SigningSession)
                return OperationResult<bool>.Fail(ContractSigningErrorCodes.SessionMismatch, "The reset request or signing session changed meanwhile. Reload it.",
                    new { currentSigningSession = c.SigningSession, currentResetRequestId = c.SigningResetRequestId });
            var reason = c.SigningResetReason;
            var requester = c.SigningResetRequestedByUserId;   // captured before the request is cleared
            if (!confirm)
            {
                ClearResetRequest(c);
                Event(c, "IN_APP_SIGNING_RESET_DECLINED", c.Status, c.Status, customerUserId, $"session {c.SigningSession}: the customer declined ({reason})", now);
                if (requester is { } signer)
                    contracts.AddNotification(signer, "CONTRACT_SIGNING_RESET_DECLINED", $"Khách hàng từ chối ký lại hợp đồng {c.ContractNumber}.", now);
                return OperationResult<bool>.Ok(true);
            }
            if (requester is { } notified)
                contracts.AddNotification(notified, "CONTRACT_SIGNING_RESET_CONFIRMED", $"Khách hàng đã đồng ý ký lại hợp đồng {c.ContractNumber}.", now);
            return await WithdrawAsync(c, signatures, customerUserId, $"reset requested by the company ({reason}) and confirmed by the customer", now, token);
        }, customerOnly: true);

    private async Task<OperationResult<bool>> WithdrawAsync(CustomerContract c, IReadOnlyList<ContractInAppSignature> valid, Guid actorUserId, string why, DateTimeOffset now,
        CancellationToken token)
    {
        var customer = valid.FirstOrDefault(s => s.Party == SigningParties.Customer);
        if (customer is null || valid.Any(s => s.Party == SigningParties.Company))
            return OperationResult<bool>.Fail(ContractSigningErrorCodes.NothingToReset, "Only a signing signed by the customer alone can be withdrawn; a fully signed contract cannot be reset.");
        await contracts.WithdrawSignatureAsync(customer.Id, actorUserId, why.Length <= 500 ? why : why[..500], now, token);
        var previous = c.SigningSession;
        c.SigningSession++;
        ClearResetRequest(c);
        Event(c, "IN_APP_SIGNING_SESSION_RESET", c.Status, c.Status, actorUserId,
            $"session {previous} closed ({why}); customer signature {customer.Id} kept as WITHDRAWN evidence; session {c.SigningSession} needs fresh consent", now);
        return OperationResult<bool>.Ok(true);
    }

    private static void ClearResetRequest(CustomerContract c)
    {
        c.SigningResetRequestId = null;
        c.SigningResetRequestedAt = null;
        c.SigningResetRequestedByUserId = null;
        c.SigningResetReason = null;
    }

    private async Task<OperationResult<SigningPackageView>> ResetAsync(Guid actorUserId, Guid contractId, CancellationToken cancellationToken,
        Func<CustomerContract, IReadOnlyList<ContractInAppSignature>, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, bool customerOnly)
    {
        var contract = await contracts.FindAsync(contractId, false, cancellationToken);
        if (contract is null || (customerOnly && contract.CustomerUserId != actorUserId)) return NotFound<SigningPackageView>();
        try
        {
            var outcome = await contracts.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                await contracts.LockContractAsync(contractId, token);
                var c = (await contracts.FindAsync(contractId, true, token))!;
                if (c.Status != ContractStatuses.AwaitingSignature)
                    return (OperationResult<bool>.Fail(ContractSigningErrorCodes.NothingToReset, $"The contract is {c.Status}: only an unfinished signing can be reset."), false);
                var now = time.GetUtcNow();
                var result = await change(c, Valid(await contracts.GetInAppSignaturesAsync(contractId, token)), now, token);
                if (!result.Succeeded) return (result, false);
                c.UpdatedAt = now;
                c.Revision++;
                await contracts.SaveChangesAsync(token);
                return (result, true);
            }, cancellationToken);
            if (!outcome.Succeeded) return outcome.As<SigningPackageView>();
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<SigningPackageView>.Fail(ContractSigningErrorCodes.AlreadySigned, "The contract was signed or changed meanwhile. Reload it.");
        }
        return customerOnly ? await CustomerPackageAsync(actorUserId, contractId, cancellationToken) : await StaffPackageAsync(actorUserId, contractId, cancellationToken);
    }

    // ================================================================== finalized document package

    /// <summary>The candidate signing content of the current session from the approved records and SmartSolar's configured identity.</summary>
    private async Task<ContractSigningContent> BuildContentAsync(CustomerContract c, IReadOnlyList<ContractWarrantyItem> schedule, CancellationToken token)
    {
        var view = (await reviews.GetAsync(ContractReviewer.Staff, c.CustomerUserId, c.Id, token)).Value!;
        var installments = await contracts.GetInstallmentsAsync(c.Id, false, token);
        return SigningContentSerializer.Build(c, view, schedule, installments, documentOptions?.Company ?? new CompanyIdentity(), StatementVersion, Disclaimer);
    }

    private static OperationResult<bool> DocumentChanged(string currentHash, int? approvedRevision)
        => OperationResult<bool>.Fail(ContractSigningErrorCodes.DocumentChanged,
            "The contract you read is not the current signing content. Reload it and read it again before signing.",
            new { currentDocumentHash = currentHash, approvedRevision });

    private static string? Trim(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > max ? null : trimmed;
    }

    // ================================================================== company signatories (Admin)

    public async Task<IReadOnlyList<SignatoryView>> ListSignatoriesAsync(bool includeRevoked, CancellationToken cancellationToken)
        => (await contracts.ListSignatoriesAsync(includeRevoked, cancellationToken)).Select(View).ToList();

    /// <summary>Admin: authorizes an active Manager / Admin account to sign contracts for SmartSolar (title / mandate recorded).</summary>
    public async Task<OperationResult<SignatoryView>> AuthorizeSignatoryAsync(Guid adminUserId, SignatoryInput input, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(warranty, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<SignatoryView>();
        var title = input.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 200 || input.MandateReference?.Trim().Length > 300)
            return OperationResult<SignatoryView>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["title"] = ["Required, at most 200 characters (mandateReference at most 300)."] });
        if (!await warranty.IsActiveUserWithRoleAsync(input.UserId, RoleCodes.Manager, cancellationToken)
            && !await warranty.IsActiveUserWithRoleAsync(input.UserId, RoleCodes.Admin, cancellationToken))
            return OperationResult<SignatoryView>.Fail(ContractSigningErrorCodes.SignatoryNotAuthorized, "Only an active Manager or Admin account can be a company signatory.");
        var signatory = new ContractSignatory
        {
            Id = Guid.NewGuid(), UserId = input.UserId, Title = title, MandateReference = string.IsNullOrWhiteSpace(input.MandateReference) ? null : input.MandateReference.Trim(),
            AuthorizedByUserId = adminUserId, AuthorizedAt = time.GetUtcNow(),
        };
        try
        {
            await contracts.ExecuteInTransactionAsync<bool>(async token =>
            {
                contracts.AddSignatory(signatory);
                await contracts.SaveChangesAsync(token);
                return (true, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<SignatoryView>.Fail(ContractSigningErrorCodes.SignatoryNotAuthorized, "This account already holds an active signatory authorization.");
        }
        return OperationResult<SignatoryView>.Ok(View(signatory));
    }

    /// <summary>Admin: revokes an authorization (reason required). Signatures already given stay valid history.</summary>
    public async Task<OperationResult<SignatoryView>> RevokeSignatoryAsync(Guid adminUserId, Guid signatoryId, string? reason, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(warranty, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<SignatoryView>();
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 500) return OperationResult<SignatoryView>.Fail(ContractErrorCodes.ReasonRequired, "A reason (at most 500 characters) is required.");
        ContractSignatory? signatory = null;
        var result = await contracts.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
        {
            signatory = await contracts.FindSignatoryAsync(signatoryId, true, token);
            if (signatory is null) return (OperationResult<bool>.Fail(ContractSigningErrorCodes.SignatoryNotFound, "Signatory authorization was not found."), false);
            if (signatory.RevokedAt is not null) return (OperationResult<bool>.Ok(false), false);
            signatory.RevokedAt = time.GetUtcNow();
            signatory.RevokedByUserId = adminUserId;
            signatory.RevokeReason = text;
            await contracts.SaveChangesAsync(token);
            return (OperationResult<bool>.Ok(true), true);
        }, cancellationToken);
        return result.Succeeded ? OperationResult<SignatoryView>.Ok(View(signatory!)) : result.As<SignatoryView>();
    }

    /// <summary>The signature image of a signature of this contract (read access decided by the caller: owning customer or staff).</summary>
    public async Task<OperationResult<ContractInAppSignature>> FindSignatureAsync(Guid contractId, Guid signatureId, CancellationToken cancellationToken)
        => (await contracts.GetInAppSignaturesAsync(contractId, cancellationToken)).FirstOrDefault(s => s.Id == signatureId) is { } signature
            ? OperationResult<ContractInAppSignature>.Ok(signature)
            : OperationResult<ContractInAppSignature>.Fail(ContractSigningErrorCodes.SignatureNotFound, "The signature was not found.");

    // ================================================================== internals

    /// <summary>Why the contract cannot be signed in the app now (empty = signable).</summary>
    private async Task<List<string>> BlockersAsync(CustomerContract c, IReadOnlyList<ContractWarrantyItem> schedule, IReadOnlyList<ContractInAppSignature> signatures,
        CancellationToken token)
    {
        var blockers = new List<string>();
        if (c.PaymentPlan is null || c.TechnicalReviewStatus is null) blockers.Add("LEGACY_CONTRACT_PAPER_FLOW_ONLY");
        if (c.TechnicalReviewStatus != ContractTechnicalReviewStatuses.Approved || c.TechnicalApprovedRevision is null
            || c.TechnicalApprovedFingerprint != $"{c.CanonicalHash}:{ContractWarrantySchedule.Fingerprint(schedule)}")
            blockers.Add("MANAGER_TECHNICAL_APPROVAL_NOT_CURRENT");
        if ((await contracts.GetInstallmentsAsync(c.Id, false, token)).FirstOrDefault(i => i.Kind == InstallmentKinds.Deposit)?.Status != InstallmentStatuses.Paid)
            blockers.Add("DEPOSIT_NOT_VERIFIED");
        if (c.Status != ContractStatuses.AwaitingSignature) blockers.Add($"CONTRACT_{c.Status}");
        // SmartSolar's legal identity is part of the signed content: never signed (nor shown) blank.
        if (documentOptions?.IsCompanyConfigured != true) blockers.Add("COMPANY_IDENTITY_NOT_CONFIGURED");
        // A pending reset must be answered by the customer before anyone signs (the company cannot counter-sign around it).
        if (c.SigningResetRequestedAt is not null) blockers.Add("SIGNING_RESET_PENDING");
        var sets = await contracts.GetSignatureSetsAsync(c.Id, false, token);
        if (sets.Any(s => s.Status == SignatureSetStatuses.Finalized)) blockers.Add("SIGNED_ON_PAPER");
        else if (sets.Any(s => s.Status == SignatureSetStatuses.Uploading)
                 && (await contracts.GetSignedPagesAsync(c.Id, false, token)).Any(p => p.ReplacedAt is null && sets.Any(s => s.Id == p.SignatureSetId && s.Status == SignatureSetStatuses.Uploading)))
            blockers.Add("PAPER_SIGNATURE_IN_PROGRESS");
        return blockers;
    }

    private async Task<SigningPackageView> PackageAsync(CustomerContract c, ContractReviewer reviewer, Guid actorUserId, bool forStaff, CancellationToken token)
    {
        var schedule = await warranty.ListContractItemsAsync(c.Id, token);
        var all = await contracts.GetInAppSignaturesAsync(c.Id, token);
        var signatures = Valid(all);
        var blockers = await BlockersAsync(c, schedule, signatures, token);
        var signatories = (await contracts.ListSignatoriesAsync(includeRevoked: true, token)).ToDictionary(s => s.Id);
        var paper = (await contracts.GetSignatureSetsAsync(c.Id, false, token)).Any(s => s.Status == SignatureSetStatuses.Finalized);
        var state = paper ? SigningStates.SignedOnPaper
            : signatures.Any(s => s.Party == SigningParties.Company) ? SigningStates.SignedInApp
            : blockers.Count > 0 ? SigningStates.NotReady
            : signatures.Any(s => s.Party == SigningParties.Customer) ? SigningStates.AwaitingCompany
            : SigningStates.AwaitingCustomer;
        var view = (await reviews.GetAsync(reviewer, actorUserId, c.Id, token)).Value!;
        if (!forStaff && view.TechnicalSurvey is { } survey) view = view with { TechnicalSurvey = survey with { TechnicianUserId = Guid.Empty } };
        var approvalCurrent = !blockers.Contains("MANAGER_TECHNICAL_APPROVAL_NOT_CURRENT");
        // What is signed: the frozen content of the session once the customer signed; before that, the candidate content (null while the approval is not
        // current or SmartSolar's identity is not configured — nothing incomplete is ever offered for signature).
        var frozen = await contracts.FindSigningSnapshotAsync(c.Id, c.SigningSession, token);
        string? contentJson = frozen?.ContentJson;
        if (contentJson is null && approvalCurrent && documentOptions?.IsCompanyConfigured == true)
            contentJson = SigningContentSerializer.Serialize(await BuildContentAsync(c, schedule, token));
        var content = contentJson is null ? null : SigningContentSerializer.Deserialize(contentJson);
        if (content is not null && !forStaff && content.TechnicalSurvey is { } frozenSurvey) content = content with { TechnicalSurvey = frozenSurvey with { TechnicianUserId = Guid.Empty } };
        return new SigningPackageView(c.Id, c.ContractNumber, c.Status, state, frozen?.ContentSha256 ?? (contentJson is null ? null : SigningContentSerializer.Sha256(contentJson)),
            frozen?.ApprovedRevision ?? (contentJson is null ? null : c.TechnicalApprovedRevision),
            Statement(c.ContractNumber), blockers,
            all.Select(s => new InAppSignatureView(s.Id, s.Party, s.SignerRole, forStaff || s.Party == SigningParties.Customer ? s.SignerUserId : null,
                s.SignatoryId is { } id && signatories.TryGetValue(id, out var signatory) ? signatory.Title : null, s.Method, s.DocumentHash, s.ApprovedRevision,
                s.SignatureFileSha256, s.AcceptanceStatementVersion, TimeZoneInfo.ConvertTime(s.SignedAt, calendar.TimeZone), s.SigningSession, s.Status,
                s.WithdrawnAt is { } w ? TimeZoneInfo.ConvertTime(w, calendar.TimeZone) : null, s.WithdrawalReason)).ToList(),
            view, Disclaimer, c.SigningSession,
            c.SigningResetRequestedAt is { } requested && c.SigningResetRequestId is { } requestId
                ? new SigningResetRequestView(requestId, c.SigningSession, TimeZoneInfo.ConvertTime(requested, calendar.TimeZone), c.SigningResetReason!) : null,
            await contracts.FindFinalDocumentAsync(c.Id, false, token) is { } final ? ContractFinalDocumentService.View(final) : null, content, frozen is not null);
    }

    private SignatoryView View(ContractSignatory s) => new(s.Id, s.UserId, s.Title, s.MandateReference, s.AuthorizedByUserId,
        TimeZoneInfo.ConvertTime(s.AuthorizedAt, calendar.TimeZone), s.RevokedAt is { } r ? TimeZoneInfo.ConvertTime(r, calendar.TimeZone) : null, s.RevokeReason);

    private void Event(CustomerContract c, string type, string? from, string? to, Guid actor, string detail, DateTimeOffset now)
        => contracts.AddEvent(new ContractEvent { Id = Guid.NewGuid(), ContractId = c.Id, EventType = type, FromStatus = from, ToStatus = to, ActorUserId = actor,
            Detail = detail.Length <= 500 ? detail : detail[..500], CreatedAt = now });

    private static OperationResult<T> NotFound<T>() => OperationResult<T>.Fail(ContractErrorCodes.NotFound, "Contract was not found.");
}
