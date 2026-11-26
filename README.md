# Mail Dashboard (demo)

Pulls invoices, purchase orders and quotations out of email, reads the key fields, shows them on one dashboard per user,
and lets you approve / reject them with a history. No Copilot: it reads mail directly through Microsoft Graph.

```
email source ──> recognise (rules + PDF text) ──> SQLite ──> dashboard (approve / reject / reopen)
  Folder: samples/*.eml           Core/Recognition          Web/Data      Web/Components/Pages/Home.razor
  Graph:  your Outlook inbox
```

## Projects

| Folder | What it is |
|---|---|
| `src/MailDashboard.Core` | No web code. Email shape, document model, classifier, field rules, PDF text, sync loop |
| `src/MailDashboard.Web` | Blazor app: SQLite, Graph mail source, Microsoft sign-in, dashboard page |
| `tools/MailDashboard.SampleGen` | Writes the fake emails in `samples/` (and loose PDFs in `samples/pdfs/`) |
| `tests/*` | Core rules + the real SQLite mapping, run with `dotnet test` |

## Run it: Folder mode (no login)

1. `dotnet run --project src/MailDashboard.Web --launch-profile https`
2. Open https://localhost:7181. On startup it has already synced the 10 sample emails.
3. Check:
   - **Invoices** tab: 5 rows. The Fajar one shows **Needs OCR**, and the Kopi one says "email body".
   - **Purchase orders**: 3 rows. **Quotations**: 2 rows. The newsletter appears nowhere.
   - Approve one invoice. Reject one, which needs a comment. Open **History**.
   - Stop the app (Ctrl+C), start it again, and confirm the decisions are still there.
   - Press **Sync now**: it should say "0 new, 10 already on the dashboard".

To regenerate the samples: `dotnet run --project tools/MailDashboard.SampleGen`.
To start from an empty database: delete `src/MailDashboard.Web/App_Data/`.

## Run it: Graph mode (your personal Outlook.com inbox)

1. **App registration** (Azure portal → App registrations → your app):
   - **Authentication** → add platform **Web** → redirect URI `https://localhost:7181/signin-oidc`.
     Front-channel logout URL: `https://localhost:7181/signout-callback-oidc`.
   - **API permissions** → Microsoft Graph → **Delegated** → `User.Read`, `Mail.Read`, `offline_access`.
   - **Certificates & secrets** → new client secret → copy the **Value** (shown once).
   - Note the **Application (client) ID**, and which account types the app allows (Overview → Supported account types).
2. **Secrets.** These are stored in your Windows profile, not in the repo. Run from the repo root:
   ```
   dotnet user-secrets --project src/MailDashboard.Web set "AzureAd:ClientId" "<application client id>"
   dotnet user-secrets --project src/MailDashboard.Web set "AzureAd:ClientSecret" "<secret value>"
   dotnet user-secrets --project src/MailDashboard.Web set "AzureAd:TenantId" "consumers"
   ```
   Use `consumers` if the app allows personal accounts only, or `common` if it allows both work and personal accounts.
3. **Switch mode:** `dotnet user-secrets --project src/MailDashboard.Web set "Mail:Source" "Graph"`. This overrides appsettings without editing it.
   Switch back with `dotnet user-secrets --project src/MailDashboard.Web remove "Mail:Source"`.
4. Send a few test emails to your Outlook.com inbox from another account, with PDFs from `samples/pdfs/` attached.
   Reuse the sample subjects, e.g. "Invoice INV-2231 for October".
5. Run as above, sign in with the Outlook.com account, and accept the consent screen. Then press **Sync now**.
   - Rows get an **Outlook ↗** link to the original email.
   - If you sign in with a second Microsoft account, that account sees only its own documents.

**If it goes wrong:**
- *AADSTS50011 redirect URI mismatch*: the URI in step 1 must match exactly, including `https` and port `7181`.
- *AADSTS700016 / unauthorized_client*: TenantId doesn't match the account types; try `consumers` or `common`.
- *Sync bounces you to the login page*: expected after an app restart, because tokens are only kept in memory.
- *"Sync failed: ..." banner*: the message comes from Graph. The full error is in the console log.

## Run it: Applications profile (job-application tracker)

The same app can track job applications instead of invoices: one row per application, with its latest stage
(Applied → Assessment → Interview, or Rejected). A local model (Ollama) reads each email; job alerts are dropped,
and emails it isn't sure about go to **Needs review**. It uses its own database file (`App_Data/applications.db`),
so the invoice data isn't touched.

**1. Start the model (Ollama in Docker).** Download it once; the `-it` step is only for that download, after that the
app just calls its web address:
```
docker run -d --name ollama -p 11434:11434 -v ollama:/root/.ollama ollama/ollama
docker exec -it ollama ollama pull qwen2.5:7b
```
With an NVIDIA GPU, add `--gpus all` to `docker run` (about 2 s per email with 7B on an 8 GB laptop GPU). On CPU use `qwen2.5:3b` instead (roughly 10 s per email), but it lets more job-board "apply now" emails through.
Optional settings: `--Mail:Ollama:Model=qwen2.5:3b`, `--Mail:Ollama:MinConfidence=0.7`, `--Mail:Ollama:Url=http://localhost:11434`.
If Ollama isn't reachable the sync stops with that error on the page; nothing unread is lost, so just sync again.

**2. Folder mode first (no login):**
1. `dotnet run --project src/MailDashboard.Web --launch-profile https -- --Mail:Profile=Applications`
2. Open https://localhost:7181 and press **Sync now**. It reads the 13 emails in `samples/applications/`
   (trimmed real ones, plus 2 marked `-synthetic`). Use them to judge the model: e.g. Guidewire's "if you are not
   selected" should be **Applied**, the LinkedIn saved-job reminder and the two Indeed job matches should appear nowhere, and dtcpay should end at
   **Interview** with History (2).
3. Type a posting link and notes on a row, **Save notes**, restart the app, and confirm they're still there.
4. Emails already handled are never read again. To re-read everything (e.g. after changing the model or prompt),
   delete `App_Data/applications.db`.

**Gmail mode (your real inbox):**
1. **Google Cloud console** (console.cloud.google.com):
   - Create a project, then **APIs & Services → Library → Gmail API → Enable**.
   - **OAuth consent screen**: user type **External**, publishing status **Testing**, add your own Gmail under **Test users**.
   - **Credentials → Create credentials → OAuth client ID**, type **Web application**,
     authorised redirect URI `https://localhost:7181/signin-oidc`. Copy the client ID and secret.
2. **Secrets** (from the repo root):
   ```
   dotnet user-secrets --project src/MailDashboard.Web set "Google:ClientId" "<client id>"
   dotnet user-secrets --project src/MailDashboard.Web set "Google:ClientSecret" "<client secret>"
   dotnet user-secrets --project src/MailDashboard.Web set "Mail:Source" "Gmail"
   dotnet user-secrets --project src/MailDashboard.Web set "Mail:Profile" "Applications"
   ```
3. Run (no extra arguments needed now), sign in with Google, allow "read your email", then press **Sync now**.
   It looks back `Mail:LookbackDays` (30) and reads at most `Mail:MaxMessages` (200) emails matching `Mail:GmailQuery`.
   Rows get an **Email ↗** link that opens the message in Gmail.

Sync runs in the background: the button returns at once, rows appear as each chunk of 10 is saved, and a
"Syncing…" banner shows the running totals. Gmail downloads go 20 per batch request, newest first.
`Mail:GmailQuery` is the only filter before the model, so every email it lets through costs model time: add
`-from:` / `-subject:` terms there for noise you keep seeing.

**If it goes wrong:**
- *redirect_uri_mismatch*: the URI in step 1 must be exactly `https://localhost:7181/signin-oidc`.
- *"Access blocked: app has not completed verification"*: your Gmail isn't on the consent screen's **Test users** list.
- *Sync bounces you to Google's login*: expected. In Testing status Google's refresh tokens expire after 7 days.
- `gmail.readonly` is a restricted scope: fine for your own account in Testing, but letting other people use it needs Google's verification.

## What it deliberately doesn't do yet
- **OCR for scans.** They're flagged "Needs OCR" and counted, so you can see how many real ones there are.
- **Real notifications.** Approve/Reject only logs "Would notify ..." (see `LogNotifier`) until it's decided what should happen after an approval.
- **Background sync.** In Graph mode the permission to read mail lives in your sign-in, so sync runs when you press the button.
  A shared mailbox read with an app-only permission (IT approval needed) would allow a timer.
- **Schema migrations.** If the database model changes, delete `App_Data/` and let the app recreate it.
