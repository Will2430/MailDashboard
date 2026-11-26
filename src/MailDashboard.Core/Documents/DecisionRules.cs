namespace MailDashboard.Core.Documents;

public enum DecisionAction { Approve, Reject, Reopen }
 
public static class DecisionRules
{
    /// <summary>
    /// Applies a person's action. Approve/Reject only work on a Pending document, and Reopen undos the action and user can A/R again,
    /// so a double-click can't approve the same thing twice.e.g.: - Clicks in quick succession results in 2 history entries and notification. (dont that mean we need deduplication or idempotency?)
    ///                                                            - In a shared mailbox, an entry is acted on by two person with diff decision (this should either be persimistic locking no)
    /// - Returns the history entry, or null if not allowed.
    /// </summary>
    public static AuditEntry? TryApply(TrackedDocument doc, DecisionAction action, string by, string? comment, DateTime nowUtc)
    {
        var current = doc.Decision.Status;

        // if the decision is reopened, and current decision status cannot be Pending, ELSE if action was not Reopen, then only if the status is pending, can you approve/reject a decision.
        var allowed = action == DecisionAction.Reopen ? current != DocStatus.Pending : current == DocStatus.Pending;
        if (!allowed)
            return null;

        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        // Edit the existing Decision object rather than swapping in a new one; the database layer tracks this exact object.
        var reopen = action == DecisionAction.Reopen;

        // status == pending if reopen is true, else (if action is Approve, status == Approved, else Rejected)
        doc.Decision.Status = reopen ? DocStatus.Pending : action == DecisionAction.Approve ? DocStatus.Approved : DocStatus.Rejected;
        doc.Decision.By = reopen ? null : by;
        doc.Decision.AtUtc = reopen ? null : nowUtc;
        doc.Decision.Comment = reopen ? null : comment;

        var entry = new AuditEntry { TrackedDocumentId = doc.Id, Action = action.ToString(), By = by, AtUtc = nowUtc, Comment = comment };
        doc.History.Add(entry);
        return entry;
    }
}
