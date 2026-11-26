# Handoff: Job-application tracker profile for MailDashboard

> For a fresh Claude Code session. Read first:
> - `C:\Users\wei-lim.chong\.claude\projects\C--Users-wei-lim-chong\memory\feedback_explanation_method.md` (how every answer to this user must be shaped)
> - `C:\Users\wei-lim.chong\source\repos\MailDashboard\Notes.md` (the user's own study notes on this codebase)
> - The user's global `CLAUDE.md`: **propose before implementing**, never delete/reflow their comments, group state into structs instead of growing parameter lists.
>
> **Status 2026-11-26:** decisions made and steps 1-6 built (see README, "Applications profile"). Decisions as taken:
> separate entity in its own `applications.db`; swap point is `IMailProfile` (sync level, not per email); Approve/Reject
> replaced by posting-link + notes and a "Needs review" tab; `Mail:Source = Folder | Graph | Gmail`; keyword rules first.
> Open: user's manual Folder-mode check, then Google setup and a real Gmail sync.
> **Update 2026-11-26 (later):** Gmail mode works for the user. Added: `IApplicationReader` (`RuleReader` | `OllamaReader`,
> `Mail:Reader`), background sync (`SyncJobs` Channel + `SyncWorker`, live board refresh), Gmail batch requests,
> SeenEmail table. Later ideas: few-shot examples from review corrections (embeddings), a browser extension to save
> the job posting at apply time.
> **Update 2026-11-26 (last):** the regex approach was dropped (each new company needed a new pattern). Removed
> ApplicationRules/Recognizer/Extractor, RuleReader, `Mail:Reader`, MailItem.Headers. The model (`OllamaReader`, behind
> `IApplicationReader`) is now the only reader; it picks the posting link by number from "[link N]" tags. Kept:
> HtmlText, ApplicationKeys (matching), tracker, storage, background sync. Open: user runs it with Ollama at home and
> tunes the prompt against `samples/applications/`. Sections below are the original plan, kept for history.

## Goal

Add a second, swappable **profile** next to the current invoice one. It reads the user's **Gmail** inbox, finds job-application emails ("thanks for applying", "application received", interview invites, rejections, offers), and shows one row per application with its current stage.

- Invoice profile must keep working unchanged.
- Approve/Reject can stay, but it isn't the point for this profile.
- Out of scope here: the LinkedIn/people-finder idea (separate tool, see the end).

## How the current code splits (what is reusable)

| Piece | File | Reusable for applications? |
|---|---|---|
| Email shape | `src/MailDashboard.Core/Mail/MailItem.cs` (`MailItem`, `IMailSource`) | **Yes, as is.** |
| .eml → `MailItem` | `src/MailDashboard.Core/Mail/FolderMailSource.cs` (`ToMailItem(MimeMessage, ...)`) | **Yes.** Gmail can return raw MIME, which goes straight into this. |
| Mail source choice | `src/MailDashboard.Web/Services/SyncService.cs`, `MailOptions.cs` (`Source = Folder / Graph`) | Extend with `Gmail`. |
| Email → documents | `src/MailDashboard.Core/Recognition/Ingestor.cs`, `DocClassifier.cs`, `FieldExtractor.cs`, `PdfText.cs` | **No.** Invoice/PDF-specific. This is the part to swap. |
| Sync loop + dedupe | `src/MailDashboard.Core/Sync/SyncRunner.cs` (`IDocumentStore`, calls `Ingestor.Ingest`) | Mostly; it calls `Ingestor` directly today. |
| Storage | `src/MailDashboard.Web/Data/MailDbContext.cs`, `DocumentService.cs`, `src/MailDashboard.Core/Documents/TrackedDocument.cs` | Partly. Dedupe key and fields differ (below). |
| Auth | `src/MailDashboard.Web/Program.cs` (Microsoft Identity Web, inside `if (mail.UseGraph)`), `AppUser.From` in `MailOptions.cs` (uses Microsoft-only `GetObjectId()`) | **No.** Google needs its own branch. |
| UI | `src/MailDashboard.Web/Components/Pages/Home.razor` | Needs a view for applications. |

## The real differences from invoices

1. **One row per application, not per email.** An application gets several emails over time: received → assessment → interview → rejected/offer. Later emails must **update** the existing row, not add a new one. The dedupe key becomes roughly (owner, company, role), not (owner, message id, attachment name).
2. **No PDFs.** Everything comes from sender, subject and body text.
3. **The stage only moves through known steps.** E.g. `Applied → Assessment → Interview → Offer`, with `Rejected` reachable from any of them. Each email that moves the stage is a natural `AuditEntry` (reuse the history table).
4. **Many emails come from hiring systems,** not the company itself: `greenhouse.io`, `lever.co`, `myworkdayjobs.com`, `ashbyhq.com`, `smartrecruiters.com`, LinkedIn's `jobs-noreply@linkedin.com`, JobStreet, Indeed. So the company name usually has to come from the subject/body ("Your application to *Backend Engineer* at *Acme*"), not the sender domain.

## Gmail: what's needed (it's not Passport)

- **Passport** is Node's login library; it doesn't exist in .NET. The **protocol** is the same one as the Node project and the Microsoft one: OAuth 2.0 + OIDC. In ASP.NET the Passport "Google strategy" becomes a Google **auth handler**.
- **Google Cloud setup (user does this by hand):**
  1. Create a Google Cloud project and enable the **Gmail API**.
  2. OAuth consent screen: type **External**, status **Testing**, add the user's own Gmail as a **test user**.
  3. Create an OAuth client of type **Web application**, with redirect URI `https://localhost:7181/signin-oidc` (confirm the callback path the chosen library uses).
  4. Put the client id/secret in **user-secrets**, never in a file in the repo (same rule as `AzureAd`).
- **Libraries (verify current versions on NuGet):**
  - `Google.Apis.Auth.AspNetCore3`: `AddGoogleOpenIdConnect(...)` (OIDC + cookie, like `AddMicrosoftIdentityWebApp`), plus `IGoogleAuthProvider` to get the user's credential per request.
  - `Google.Apis.Gmail.v1`: `GmailService`, the Graph SDK equivalent.
  - Scope: `https://www.googleapis.com/auth/gmail.readonly`.
- **Reading mail:**
  - `users.messages.list` with `q` = Gmail search syntax, **not** OData. E.g. `newer_than:30d (subject:application OR "thank you for applying" OR interview)`. It returns ids only, paged with `nextPageToken`.
  - `users.messages.get` with `format=raw` → base64url-decode → `MimeMessage.Load` → `FolderMailSource.ToMailItem`. That reuses all the existing MIME parsing.
- **Gotchas to tell the user up front:**
  - `gmail.readonly` is a **restricted** scope. That's fine while the app stays in Testing for your own account; publishing to other people needs Google's verification and a security assessment.
  - In Testing status, Google **refresh tokens expire after 7 days**, so re-login is expected weekly. The existing `/sync` re-sign-in path (`NeedsSignIn` → `Results.Challenge`) is the pattern to copy.
  - `AppUser.From` must read the Google `sub` claim (`ClaimTypes.NameIdentifier`) as the owner, not `GetObjectId()`.
- **Cheaper first step:** no Google setup at all. Export a few real application emails from Gmail as `.eml` ("Download message") into a new samples folder, and build the whole recognizer against **Folder** mode first.

## Decisions to make (ask the user, recommend the first option)

1. **How the profile is swapped.** Recommended: a small `IMailRecognizer` interface (`Ingest(MailItem, owner)`) with `InvoiceRecognizer` (today's `Ingestor`) and `ApplicationRecognizer`, chosen by a new `Mail:Profile` setting. `SyncRunner` takes the recognizer instead of calling `Ingestor` directly. Alternative: a separate app sharing only `Core/Mail`.
2. **Where application data lives.** Recommended: a **new entity** `JobApplication` (Company, Role, Stage, FirstSeenUtc, LastEmailUtc, Source link), reusing `AuditEntry`-style history, rather than adding nullable fields to `TrackedDocument`/`DocExtracted`. The user's rule is no fields per profile in one struct, so propose this grouping before coding.
3. **Approve/Reject for applications.** Options: hide it; repurpose it as Archive / Follow up; or keep it as is.
4. **Source switch.** `MailOptions.Source` = `Folder | Graph | Gmail`, with `Program.cs` auth branching on the source (today it's a single `UseGraph` bool).
5. **Classifier approach.** Recommended: keyword + sender rules first (same style as `DocClassifier`), fully unit-tested on samples; an LLM extraction step for company/role can come later as an option.

## Suggested order (each step ends with `dotnet build` + `dotnet test`)

1. Sample `.eml` files for each stage (applied, assessment, interview, rejected, offer, plus a job-alert newsletter that must be **ignored**). Extend `tools/MailDashboard.SampleGen` or add real exported ones.
2. `ApplicationRecognizer` + stage rules + tests in `tests/MailDashboard.Core.Tests` (pure Core, no web).
3. Profile switch (`IMailRecognizer`, `Mail:Profile`) with the invoice tests still passing unchanged.
4. Storage: `JobApplication` entity, upsert by (owner, company, role), history on stage change. The DB is created with `EnsureCreated`, so delete `App_Data/maildash.db` after model changes.
5. UI: an applications table (company, role, stage badge, last email date, link to the email).
6. `GmailMailSource : IMailSource` + Google auth branch in `Program.cs`. **The user runs the app and does the Google login themselves** (don't launch servers to check; see the global CLAUDE.md).

## Verification

- `dotnet build` and `dotnet test` from `C:\Users\wei-lim.chong\source\repos\MailDashboard` (stop the running app first: it locks `bin\`). The existing 30 Core + 3 Web tests must still pass.
- Manual: Folder mode with the application samples shows one row per application with the right latest stage. Then Gmail mode after the user's Google setup.

## Separate idea, not this repo: finding people at a company

- Discussed in chat 2026-11-26. LinkedIn has no public API for searching people, and automated scraping breaks LinkedIn's User Agreement (accounts get restricted).
- Allowed routes: LinkedIn Sales Navigator (manual title/company filters, saved lead lists) or a people-data provider with an API and its own terms, plus a small local tool that **ranks** an exported list by how close each title is to "engineering manager / team lead / hiring manager".
- Possible link to this tracker later: feed it the company names from tracked applications.
