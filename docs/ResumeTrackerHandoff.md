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
> **Update 2026-11-27 (home laptop, RTX 4060):** model moved to `qwen2.5:7b` on GPU, Stop sync button, warm UI restyle,
> per-email sync log, prompt reworked (no `isApplication`; `quote` written first). All real applications are now found;
> open problem is junk getting in (NASA newsletter, Glassdoor alerts). **Nothing is committed yet.** Details and the
> pending proposal: "Progress 2026-11-27" at the end of this file.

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

## Progress 2026-11-27 (home laptop)

### Setting up a new machine

- **.NET:** SDK 10.0.4xx; every project targets `net10.0`. VS Code with the C# Dev Kit opens `MailDashboard.slnx` fine.
  Run: `dotnet run --project src/MailDashboard.Web --launch-profile https` (Gmail mode reads its settings from user-secrets).
- **user-secrets are per machine** (`%APPDATA%\Microsoft\UserSecrets\<id>`), so they don't travel with the repo. Re-run the
  `dotnet user-secrets set` lines in the README (`Google:ClientId`, `Google:ClientSecret`, `Mail:Source`, `Mail:Profile`).
  If the browser warns about https on localhost: `dotnet dev-certs https --trust`.
- **Model:** one `docker run` is enough; Compose isn't worth it for a single service.
  ```
  docker run -d --gpus all --name ollama -p 11434:11434 -v ollama:/root/.ollama ollama/ollama
  docker exec -it ollama ollama pull qwen2.5:7b
  ```
  Without a GPU, 7B is slow; `--Mail:Ollama:Model=qwen2.5:3b` works but lets more junk through (see below).

### Done (all uncommitted)

| What | Where |
|---|---|
| Default model 3B → **7B** (~1.7 s/email on an 8 GB laptop GPU). 3B kept flipping on borderline emails. | `OllamaReader.cs` (`OllamaSettings.Model`), README |
| **Stop sync** button: per-person stop switch; emails the model already read are saved, the rest stay unread. | `SyncJobs.cs` (`Stop`, `StopTokenOf`, `Finished`), `Program.cs` (`POST /sync/stop`), `ApplicationsBoard.razor`, `MailProfile.cs` (last save uses `CancellationToken.None`) |
| **Sync log:** one line per email (KEPT / REVIEW / DROPPED + stage, company, confidence, quote), plus the Gmail search count and a "sync started" header with model and settings. Console + `App_Data/sync-log.txt` (git-ignored; holds real subjects). No DB column, because `EnsureCreated` can't add columns to an existing DB. | `SyncLog.cs` (new), `OllamaReader.cs` (`log` callback), `GmailMailSource.cs` (`log` callback), `SyncService.cs`, `Program.cs` |
| **Prompt / schema:** `isApplication` removed; `stage = "none"` alone means drop. `quote` is now the **first** field. Reason: the model writes fields top to bottom and can't go back, so a yes/no written first was decided before it had read anything and contradicted the stage written after it (Stronium, Bybit, Horizontal, Randstad were dropped with `isApplication=False stage=applied confidence=1.00`). | `OllamaReader.cs` (`Prompt`, `Schema`, `Answer`) |
| The user then added a rule to the `quote` description: it must be about the reader's own application; "applications are now open" / "apply now" don't count. | `OllamaReader.cs` (`Prompt`) |
| `GmailQuery` also excludes `-from:match.indeed.com` (Indeed "could be a match" suggestions). | `MailOptions.cs` |
| UI: warm beige / clay palette with matching dark mode (follows the system setting), coloured stage pills and tile dots, shorter rows (link + Save on one line), stray "s" removed (`</body>s` typo). | `wwwroot/app.css`, `ApplicationsBoard.razor`, `Home.razor`, `App.razor` |
| Samples `a10`/`a11`: trimmed Indeed job-match emails (must be dropped). README now says 13 emails. | `samples/applications/` |
| Tests: stop keeps already-read emails; quote is sent before stage. 59 Core pass; the 6 Web tests passed before the last prompt change and need a re-run (the running app locked the Web build). | `ApplicationTrackerTests.cs`, `OllamaReaderTests.cs` |

### Where the reader stands (latest real Gmail run: 87 emails, last 30 days)

- **Found:** all 21 real application emails, including the 4 previously missed.
- **Wrongly kept (4):** NASA newsletter ("Applications are now open…") and 3 of 12 Glassdoor job alerts. The alerts match
  the Gmail search because the job *titles* contain "Application". Their "quotes" are job cards or just a company name,
  not sentences; the stage follows whatever the model quoted.
- **Wrongly dropped:** none found.
- Lesson: with 7B, extra prompt rules have stopped helping. Each one flips some borderline emails one way and some the
  other (the NASA sentence was literally the rule's own example and still got through).
- 2C2P: the only 2C2P emails within 30 days are LinkedIn "Your application was viewed by 2C2P" notices. The real
  interview invitation is older than the 30-day window (`Mail:LookbackDays`), so it was never downloaded.

### Proposed next (waiting for the user's go)

1. **Safety net instead of more rules:** add a `kind` field right *after* `quote` ("update on my application" /
   "job alert or recommendation" / "newsletter or marketing" / "other"). `kind` and `stage` agree → KEPT or DROPPED;
   they disagree → **Needs review** with both shown. Borderline flips then land in review instead of on the board or in
   the bin. Fold the user's quote rule into the `kind` description and fix its typos ("must says", "recieved").
2. **Filter noise before the model** (62 of 87 emails were noise) in `GmailQuery`: `-from:jobalert.indeed.com`,
   `-from:substack.com`, `-from:hq-newsletter@nasa.gov`, `-subject:"more jobs"` (Glassdoor alerts; don't block all of
   glassdoor.com, it may also send real "application submitted" emails).
3. **Test on real emails, not just the trimmed samples.** Trimmed samples (~1 KB) hid the noise that confuses the model
   (real ones are 30-75 KB). Keep full real `.eml` copies in a **git-ignored** folder (e.g. `samples/private/`) and score
   every prompt change against them: Stronium, Bybit, Horizontal, Randstad, NASA, a Glassdoor alert, the LinkedIn
   "application viewed" and "Your update from Maybank" (possibly a rejection the model dropped). So far only the
   Horizontal and two Indeed `.eml` files were exported (to the laptop's Downloads folder).
4. Optional: `Mail:LookbackDays` 60 to include older interview invitations.

### How the prompt was scored

A throwaway console app (not in the repo) referencing `MailDashboard.Core`: for each `.eml` it calls
`FolderMailSource.ToMailItem` + `OllamaReader.ReadAsync` with a chosen model and compares the result with an expected
stage per file ("-" = dropped). Run each set at least twice: temperature 0 doesn't make borderline answers stable.
Worth adding to the repo as `tools/MailDashboard.Eval` when the real-email folder exists.
