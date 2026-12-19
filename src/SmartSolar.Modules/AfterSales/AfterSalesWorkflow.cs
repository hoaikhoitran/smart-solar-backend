using SmartSolar.Modules.Installations;

namespace SmartSolar.Modules.AfterSales;

/// <summary>Audit events and in-app notifications (always written in the caller's transaction).</summary>
public static class AfterSalesHistory
{
    public static void Record(IAfterSalesUnitOfWork data, string subjectType, Guid subjectId, string eventType, Guid? actorUserId, string? detail, DateTimeOffset now)
        => data.Add(new AfterSalesEvent
        {
            Id = Guid.NewGuid(), SubjectType = subjectType, SubjectId = subjectId, EventType = eventType, ActorUserId = actorUserId,
            Detail = Text.Trim(detail, 2000), CreatedAt = now,
        });

    public static void Notify(IAfterSalesUnitOfWork data, Guid recipientUserId, string type, string message, DateTimeOffset now,
        Guid? requestId = null, Guid? subscriptionId = null)
        => data.Add(NewNotification(recipientUserId, type, message, now, requestId, subscriptionId));

    /// <summary>The in-app notification row (also written by the pre-installation units of work through IInAppNotificationWriter).</summary>
    public static AfterSalesNotification NewNotification(Guid recipientUserId, string type, string message, DateTimeOffset now,
        Guid? requestId = null, Guid? subscriptionId = null)
        => new()
        {
            Id = Guid.NewGuid(), RecipientUserId = recipientUserId, Type = type, Message = Text.Trim(message, 500)!, RequestId = requestId,
            SubscriptionId = subscriptionId, CreatedAt = now,
        };

    public static void NotifyAll(IAfterSalesUnitOfWork data, IEnumerable<Guid> recipients, string type, string message, DateTimeOffset now,
        Guid? requestId = null, Guid? subscriptionId = null)
    {
        foreach (var recipient in recipients.Distinct()) Notify(data, recipient, type, message, now, requestId, subscriptionId);
    }
}

public static class Text
{
    /// <summary>Trimmed text cut to <paramref name="max"/> characters; null for blank input.</summary>
    public static string? Trim(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}

/// <summary>
/// Request progress and money bookkeeping shared by every Flow 3 handler, so each rule exists exactly once.
/// </summary>
public static class AfterSalesWorkflow
{
    /// <summary>
    /// Where a FAULT (or one-time maintenance) request goes once nobody is working on site, derived from its items:
    /// a coverage decision is missing → AWAITING_DECISION; chargeable items without an open quotation → AWAITING_QUOTATION;
    /// a quotation waits for the customer → AWAITING_CUSTOMER; authorized work is left, or a replacement the customer pays for waits for the decision on the
    /// REPLACEMENT_PURCHASE offered by the technician during a visit (2026-12-18: never quoted here) → READY_FOR_WORK;
    /// every item was declined (the customer rejected all paid work) → CANCELLED; otherwise the work is done →
    /// PENDING_CUSTOMER_ACCEPTANCE (one final acceptance for the whole request).
    /// </summary>
    public static string NextStatus(IReadOnlyList<ServiceItem> items)
    {
        if (items.Any(i => i.Coverage == ItemCoverages.Pending && i.Status == ItemStatuses.Open)) return ServiceRequestStatuses.AwaitingDecision;
        if (items.Any(ItemCoverages.AwaitsQuotation)) return ServiceRequestStatuses.AwaitingQuotation;
        if (items.Any(i => i.Status == ItemStatuses.Quoted)) return ServiceRequestStatuses.AwaitingCustomer;
        if (items.Any(i => i.Status == ItemStatuses.Authorized || ItemCoverages.AwaitsReplacementPurchase(i))) return ServiceRequestStatuses.ReadyForWork;
        if (items.Count > 0 && items.All(i => i.Status == ItemStatuses.Declined)) return ServiceRequestStatuses.Cancelled;
        return ServiceRequestStatuses.PendingCustomerAcceptance;
    }

    /// <summary>Moves a request to <paramref name="status"/> with an audit event (no-op when unchanged).</summary>
    public static void Move(IAfterSalesUnitOfWork data, ServiceRequest request, string status, Guid? actorUserId, string? detail, DateTimeOffset now)
    {
        if (request.Status == status) return;
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "STATUS_CHANGED", actorUserId, $"{request.Status} → {status}{(detail is null ? "" : $": {detail}")}", now);
        request.Status = status;
        if (status == ServiceRequestStatuses.PendingCustomerAcceptance)
        {
            request.AcceptanceRequestedAt = now;
            request.LastAcceptanceReminderAt = null;
        }
        request.UpdatedAt = now;
        request.Revision++;
    }

    // ------------------------------------------------------------------ disaster support balance

    /// <summary>Reserves support on the claim and on the term that covered the incident (check constraints forbid overspending).</summary>
    public static void Reserve(DisasterClaim claim, ServiceSubscription term, decimal amount, DateTimeOffset now)
    {
        if (amount <= 0) return;
        claim.SupportReserved += amount;
        term.SupportReserved += amount;
        Touch(claim, term, now);
    }

    public const string SupportLedgerMismatch = "DISASTER_SUPPORT_LEDGER_MISMATCH";

    /// <summary>
    /// Gives back support reserved by a quotation that will not be used (declined, expired, superseded, cancelled). Releasing more than
    /// is reserved means the balance is already inconsistent (for example a double release): the balance never goes negative (the
    /// check constraints forbid it), but the mismatch is recorded as a DISASTER_SUPPORT_LEDGER_MISMATCH event on the claim so it is
    /// investigated instead of being hidden.
    /// </summary>
    public static void Release(IAfterSalesUnitOfWork data, DisasterClaim claim, ServiceSubscription term, decimal amount, DateTimeOffset now)
    {
        if (amount <= 0) return;
        if (amount > claim.SupportReserved || amount > term.SupportReserved)
            AfterSalesHistory.Record(data, EventSubjects.Claim, claim.Id, SupportLedgerMismatch, null,
                $"release of {amount:0} exceeds the reserved support (claim {claim.SupportReserved:0}, term {term.SupportReserved:0}); clamped to 0", now);
        claim.SupportReserved = Math.Max(0, claim.SupportReserved - amount);
        term.SupportReserved = Math.Max(0, term.SupportReserved - amount);
        Touch(claim, term, now);
    }

    /// <summary>Turns reserved support into consumed support (at the customer's final acceptance).</summary>
    public static void Consume(IAfterSalesUnitOfWork data, DisasterClaim claim, ServiceSubscription term, decimal amount, DateTimeOffset now)
    {
        if (amount <= 0) return;
        Release(data, claim, term, amount, now);
        claim.SupportConsumed += amount;
        term.SupportConsumed += amount;
    }

    private static void Touch(DisasterClaim claim, ServiceSubscription term, DateTimeOffset now)
    {
        claim.UpdatedAt = now;
        claim.Revision++;
        term.UpdatedAt = now;
        term.Revision++;
    }

    /// <summary>
    /// Cancels a quotation that will not be paid and releases its disaster support. Items go back to OPEN (a new quotation can be
    /// issued) unless <paramref name="itemStatus"/> says otherwise (DECLINED when the customer rejected it).
    /// </summary>
    public static async Task CloseQuotationAsync(IAfterSalesUnitOfWork data, ServiceQuotation quotation, string status, string itemStatus, Guid? actorUserId,
        DateTimeOffset now, CancellationToken token)
    {
        if (!QuotationStatuses.IsOpen(quotation.Status)) return;
        if (quotation.DisasterSupportAmount > 0 && quotation.DisasterClaimId is not null)
        {
            var claim = await data.FindClaimForRequestAsync(quotation.RequestId, true, token);
            var term = claim?.SubscriptionId is { } termId ? await data.FindSubscriptionAsync(termId, true, token) : null;
            if (claim is not null && term is not null) Release(data, claim, term, quotation.DisasterSupportAmount, now);
        }
        quotation.Status = status;
        if (status == QuotationStatuses.Rejected) quotation.RejectedAt = now;
        quotation.UpdatedAt = now;
        quotation.Revision++;
        foreach (var item in (await data.ListItemsAsync(quotation.RequestId, true, token)).Where(i => i.QuotationId == quotation.Id && i.Status == ItemStatuses.Quoted))
        {
            // Partial warranty: declining the payable portion stops the item's inseparable work (one repair job), but its warranty coverage is kept as decided —
            // a refusal is never recorded as a loss of entitlement; other items of the request (independently executable) continue.
            if (itemStatus == ItemStatuses.Declined && !string.IsNullOrEmpty(item.ChargeableRemedies))
                AfterSalesHistory.Record(data, EventSubjects.Request, quotation.RequestId, "PAYABLE_PORTION_DECLINED", actorUserId,
                    $"item {item.Id}: payable {item.ChargeableRemedies} not accepted ({status}); its inseparable work is stopped; warranty coverage {item.Coverage} unchanged", now);
            item.Status = itemStatus;
            if (itemStatus == ItemStatuses.Open) item.QuotationId = null;
            item.UpdatedAt = now;
        }
        AfterSalesHistory.Record(data, EventSubjects.Request, quotation.RequestId, "QUOTATION_" + status, actorUserId, $"quotation v{quotation.Version}", now);
    }

    // ------------------------------------------------------------------ open work

    /// <summary>Cancels every open visit of a request and frees its technician interval.</summary>
    public static async Task CancelOpenVisitsAsync(IAfterSalesUnitOfWork data, Guid requestId, string reason, DateTimeOffset now, CancellationToken token)
    {
        foreach (var visit in (await data.ListVisitsAsync(requestId, true, token)).Where(v => VisitStatuses.IsOpen(v.Status)))
        {
            visit.Status = VisitStatuses.Cancelled;
            visit.UpdatedAt = now;
            if (await data.FindCurrentAssignmentAsync(visit.Id, true, token) is { } assignment)
            {
                assignment.Status = AssignmentStatuses.Cancelled;
                assignment.ClosedAt = now;
                assignment.ResponseReason ??= Text.Trim(reason, 500);
            }
        }
    }

    /// <summary>Closes the open Sales tasks of a request (the work they were for is gone).</summary>
    public static async Task CloseTasksAsync(IAfterSalesUnitOfWork data, Guid requestId, DateTimeOffset now, CancellationToken token)
    {
        foreach (var type in SalesTaskTypes.All)
        {
            if (await data.FindOpenTaskAsync(requestId, type, true, token) is not { } task) continue;
            task.Status = SalesTaskStatuses.Cancelled;
            task.CompletedAt = now;
            task.UpdatedAt = now;
            task.Revision++;
        }
    }

    /// <summary>Creates a Sales queue task once (an open task of the same type for the same work is reused).</summary>
    public static async Task<SalesTask> OpenTaskAsync(IAfterSalesUnitOfWork data, string taskType, Guid customerUserId, Guid? requestId,
        string? note, DateTimeOffset now, CancellationToken token)
    {
        if (await data.FindOpenTaskAsync(requestId, taskType, false, token) is { } existing) return existing;
        var task = new SalesTask
        {
            Id = Guid.NewGuid(), TaskType = taskType, Status = SalesTaskStatuses.Open, RequestId = requestId,
            CustomerUserId = customerUserId, Note = Text.Trim(note, 2000), CreatedAt = now, UpdatedAt = now,
        };
        data.Add(task);
        AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(Identity.Constants.RoleCodes.Sales, token), "SALES_TASK_CREATED",
            $"New after-sales task: {taskType}.", now, requestId);
        return task;
    }

    /// <summary>
    /// A quotation was paid (verified PayOS payment, or nothing to pay): its items are authorized and the request moves on (normally
    /// READY_FOR_WORK). A supplementary quotation paid while the technician is on site keeps the request IN_PROGRESS.
    /// </summary>
    public static async Task MarkQuotationPaidAsync(IAfterSalesUnitOfWork data, ServiceQuotation quotation, ServiceRequest request, Guid? actorUserId,
        DateTimeOffset paidAt, DateTimeOffset now, CancellationToken token)
    {
        quotation.Status = QuotationStatuses.Paid;
        quotation.PaidAt = paidAt;
        quotation.UpdatedAt = now;
        quotation.Revision++;
        var items = await data.ListItemsAsync(request.Id, true, token);
        foreach (var item in items.Where(i => i.QuotationId == quotation.Id && i.Status == ItemStatuses.Quoted))
        {
            item.Status = ItemStatuses.Authorized;
            item.UpdatedAt = now;
        }
        AfterSalesHistory.Record(data, EventSubjects.Request, request.Id, "QUOTATION_PAID", actorUserId, $"v{quotation.Version}: {quotation.CustomerAmount:0} VND", now);
        if (request.Status is not (ServiceRequestStatuses.InProgress or ServiceRequestStatuses.Scheduled))
        {
            var next = request.Kind == ServiceRequestKinds.OneTimeMaintenance ? ServiceRequestStatuses.ReadyForWork : NextStatus(items);
            Move(data, request, next, actorUserId, "quotation paid", now);
        }
        AfterSalesHistory.NotifyAll(data, await data.ListActiveUserIdsWithRoleAsync(Identity.Constants.RoleCodes.Admin, token), "WORK_AUTHORIZED",
            $"{request.RequestNumber}: paid work can be scheduled.", now, request.Id);
    }

    public static string NewRequestNumber(DateTimeOffset now)
        => $"AS-{now:yyyyMMdd}-{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}";
}

/// <summary>
/// User-facing progress of an after-sales request (2026-12-14): 1 Kiểm tra (INSPECTION) → 2 Sửa chữa (REPAIR; quotation and payment are conditional sub-steps
/// of chargeable work, off-site repair and the return / replacement installation happen here) → 3 Nghiệm thu (ACCEPTANCE). Derived from the detailed internal
/// status, which is unchanged; CLOSED = cancelled or closed as a duplicate.
/// </summary>
public static class ServiceRequestStages
{
    public const string Inspection = "INSPECTION";
    public const string Repair = "REPAIR";
    public const string Acceptance = "ACCEPTANCE";
    public const string Closed = "CLOSED";

    /// <param name="inspected">True once the inspection was reported (or the work visit is not an inspection); null when unknown (list rows): then the
    /// stage of SCHEDULED / IN_PROGRESS is null.</param>
    public static string? Of(string status, bool? inspected) => status switch
    {
        ServiceRequestStatuses.Submitted or ServiceRequestStatuses.AwaitingDecision => Inspection,
        ServiceRequestStatuses.Scheduled or ServiceRequestStatuses.InProgress => inspected switch { true => Repair, false => Inspection, null => null },
        ServiceRequestStatuses.AwaitingQuotation or ServiceRequestStatuses.AwaitingCustomer or ServiceRequestStatuses.ReadyForWork
            or ServiceRequestStatuses.ReworkRequired => Repair,
        ServiceRequestStatuses.PendingCustomerAcceptance or ServiceRequestStatuses.Disputed or ServiceRequestStatuses.Completed
            or ServiceRequestStatuses.NotCompleted => Acceptance,
        _ => Closed,
    };

    /// <summary>1, 2 or 3 for the progress bar; 0 for CLOSED / unknown.</summary>
    public static int StepOf(string? stage) => stage switch { Inspection => 1, Repair => 2, Acceptance => 3, _ => 0 };

    /// <summary>The conditional sub-step shown under the stage (null when none): entitlement evaluation, quotation, customer approval and payment, ready to start…</summary>
    public static string? DetailOf(string status) => status switch
    {
        ServiceRequestStatuses.AwaitingDecision => "ENTITLEMENT_EVALUATION",
        ServiceRequestStatuses.AwaitingQuotation => "QUOTATION",
        ServiceRequestStatuses.AwaitingCustomer => "CUSTOMER_APPROVAL_AND_PAYMENT",
        ServiceRequestStatuses.ReadyForWork => "READY_TO_START",
        ServiceRequestStatuses.ReworkRequired => "REWORK",
        ServiceRequestStatuses.Disputed => "DISPUTE",
        _ => null,
    };
}
