namespace MailDashboard.Core.Documents;

public enum DocType { Unknown, Invoice, PurchaseOrder, Quotation }

public enum DocStatus { Pending, Approved, Rejected }

// One row on the dashboard. Its fields are split into three groups because each group changes at a different time:
//  - Source:    set once, when the email is first seen. It also forms the "already seen?" key, so it must never change,
//               or pressing Sync again would add the same invoice twice.
//  - Extracted: what the rules read out of the PDF. Kept apart so the rules can be re-run later (e.g. after adding OCR)
//               without touching what a person decided.
//  - Decision:  what a person did. Only Approve / Reject / Reopen change it (see DecisionRules), and every change also
//               writes an AuditEntry so the history survives.
// Example: a vendor's amount was misread, we fix the rule and re-extract -> Extracted changes, "Approved by Alice" stays.

/* - sealed modifier prevents other class from inheriting or override specific virtual methods/properties, and it allows for runtime optimization as the compiler realizing that there is no subclasses, it can 
    devirtualize the method calls (e.g. with a sealed 'override' method, the runtime doesnt need to check whether the class has any subclasses which overrides the method again, it can execute the method call directly
    without the lookup and inline (pasting the method instruction directly in place, rather than jumping to another memory location to run the method) for faster execution  
   - new() is an empty initializer, creates a class with default values
*/
public sealed class TrackedDocument
{
    public int Id { get; set; }
    public DocSource Source { get; set; } = new();
    public DocExtracted Extracted { get; set; } = new();
    public DocDecision Decision { get; set; } = new();

    /// <summary> The original PDF, stored in its own table so listing documents doesn't load every file.</summary>
    public int? AttachmentId { get; set; }

    public List<AuditEntry> History { get; set; } = [];
}

public sealed class DocSource
{
    /// <summary> Whose mailbox this came from. The dashboard only shows a user their own documents.</summary>
   
    // this is the account Id retrieved from Graph? 
    public string Owner { get; set; } = "";

    // unique id set by sender's email server, not Graph's id
    public string MessageId { get; set; } = "";
    
    /// <summary>Empty when the document came from the email body (no PDF).</summary>
    public string AttachmentName { get; set; } = "";
    public string From { get; set; } = "";
    public string? FromName { get; set; }
    public string Subject { get; set; } = "";
    public DateTime ReceivedAtUtc { get; set; }

    /// <summary> Opens the original email in Outlook on the web. Graph's property.</summary>
    public string? WebLink { get; set; }

    // we still need a dedupe mechanism for identical file by hashing the content of each PDF, in the case of a corrected invoice with the same number, flag it as possible duplicate/continuation of the first?
    // and pass it to user to decide
    public DocKey Key => new(Owner, MessageId, AttachmentName);
}

public sealed class DocExtracted
{
    public DocType Type { get; set; }
    public string? Vendor { get; set; }
    public string? DocNumber { get; set; }

    // PO no. refers to the PO corresponding to the Invoice, changed to RefPo instead.
    public string? RefPoNumber { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }

    /// <summary>The PDF had (almost) no text, so it's probably a scan and needs OCR to read.</summary>
    public bool NeedsOcr { get; set; }
}

public sealed class DocDecision
{
    public DocStatus Status { get; set; } = DocStatus.Pending;
    public string? By { get; set; }
    public DateTime? AtUtc { get; set; }
    public string? Comment { get; set; }
}

public sealed class AuditEntry
{
    public int Id { get; set; }
    public int TrackedDocumentId { get; set; }
    public string Action { get; set; } = "";
    public string By { get; set; } = "";
    public DateTime AtUtc { get; set; }
    public string? Comment { get; set; }
}

public sealed class StoredAttachment
{
    public int Id { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/pdf";
    public byte[] Bytes { get; set; } = [];
}

/// <summary>"Have we seen this document before?" One email can hold several PDFs, so the file name is part of the key.</summary>
public readonly record struct DocKey(string Owner, string MessageId, string AttachmentName);
