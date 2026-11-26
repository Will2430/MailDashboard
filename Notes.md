# Study Notes (MailDashboard)

## Table of Contents
1. [Middleware and Auth (Program.cs)](#1-middleware-and-auth-programcs)
2. [EF Core: DbContext and MailDbContext](#2-ef-core-dbcontext-and-maildbcontext)
3. [OData Protocol](#3-odata-protocol)
4. [MimeKit](#4-mimekit)
5. [Razor and Blazor](#5-razor-and-blazor)

---

## 1. Middleware and Auth (Program.cs)

### 1.1 Reading settings: `Get<T>()` vs `Configure<T>()`

```csharp
var mail = builder.Configuration.GetSection("Mail").Get<MailOptions>() ?? new MailOptions();
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection("Mail"));
```

- **`.Get<T>()`:** a method from Microsoft's configuration binding library. It binds the config values obtained from `GetSection` into a **new object** of type `MailOptions`, right now. Read it as: *get me the config represented by this section, in the form of a `MailOptions` object.*
- **`Configure<T>()`:** loads the `Mail` section into `MailOptions` too, but it's still only a **recipe/instruction for DI** (dependency injection, the container that creates objects and hands them to whoever needs them). It tells DI how to make and inject `IOptions<MailOptions>` later, when someone asks for it in their constructor (e.g. the `/sync` endpoint).
- The defaults in the class are **initializers**: fallbacks used if no settings source overrides them. Sources follow a hierarchy, later ones win:
  1. Class defaults
  2. `appsettings.json`
  3. `appsettings.Development.json`
  4. user-secrets
  5. Environment variables, then command-line arguments
- E.g. `"UseGraph": true` in user-secrets wins over `false` in `appsettings.json`, so Graph mode is on.

> **Note:** user-secrets are only loaded when the environment is `Development` (from `ASPNETCORE_ENVIRONMENT` in `launchSettings.json`). In production they don't exist; environment variables take that role.

> **Note:** `Get<T>()` is needed here because `if (mail.UseGraph)` must decide the wiring **before** the app is built, when DI can't hand out anything yet.

### 1.2 Sign-in: `AddAuthentication` + Microsoft Identity Web

```csharp
builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"))
```

- Sign in with a Microsoft account, then get tokens to read that user's mail through Graph. `ClientId` / `ClientSecret` / `TenantId` come from user-secrets (see README), never from a file in the repo.
- **`AddAuthentication(...)`:** turns authentication/sign-in on. The argument is the **default scheme**: the standard *sign in with Microsoft* protocol (OIDC, OpenID Connect).
- **`AddMicrosoftIdentityWebApp`** configures two **handlers** (a handler is the class that knows how to do one kind of login check):
  - **OIDC handler:** constructs an auth request from the config under `AzureAd`. The request goes to an endpoint like `{Instance}/{TenantId}/oauth2/v2.0/authorize`, carrying the `ClientId`, the permissions (scopes) and the redirect URI. Microsoft identifies our app from the Tenant and ClientId, and checks whether the user can be authenticated.
  - **Cookie handler:** remembers the user after login.

**Login, step by step**

1. A request reaches a page that needs a signed-in user, but there's no cookie.
2. The authorization middleware **challenges** the default scheme (OIDC), and the OIDC handler redirects the browser to Microsoft.
3. The user logs in. Microsoft redirects back to the callback URI `/signin-oidc` with a code.
4. The OIDC handler processes that auth response and swaps the code for tokens (using the client secret).
5. Once auth succeeds, the cookie handler issues a **session cookie** to the browser, whose payload represents the authenticated user.
6. On every later request, the cookie handler reads and validates that cookie. It is both the issuer and the reader.

```mermaid
sequenceDiagram
    participant B as Browser
    participant A as Our app
    participant M as Microsoft Entra
    B->>A: GET / (no cookie)
    A-->>B: redirect (OIDC handler challenge)
    B->>M: login page
    M-->>B: redirect to /signin-oidc with code
    B->>A: /signin-oidc + code
    A->>M: code + client secret
    M-->>A: ID token + access token
    A-->>B: Set-Cookie (cookie handler)
    B->>A: later requests + cookie
```

### 1.3 Two sessions and the Data Protection key

- The cookie is **encrypted** with ASP.NET Core's **Data Protection** key. That key needs to persist somewhere; if it were lost/regenerated, the app could no longer decrypt cookies it issued, and everyone would have to log in again.
- There are **two kinds of session**:
  - **Cookie session:** between the browser and our application.
  - **Microsoft Entra session:** established at Microsoft when the user logs in.
- If the cookie session expires, the authorization middleware triggers the auth scheme and OIDC redirects to Microsoft again. If the Entra session is still valid, Microsoft may authenticate the user **silently** without asking for credentials, redirect back, and the cookie handler issues a new application cookie.

> **Note:** On a Windows dev machine the key ring is saved under `%LOCALAPPDATA%\ASP.NET\DataProtection-Keys` by default, so it survives restarts here. It becomes a real problem in containers or on several servers, where each would make its own key.

### 1.4 Tokens for Graph

```csharp
    .EnableTokenAcquisitionToCallDownstreamApi(["User.Read", "Mail.Read"])
    .AddMicrosoftGraph("https://graph.microsoft.com/v1.0", ["User.Read", "Mail.Read"])
    .AddInMemoryTokenCaches();
```

- The access token and the session have **independent validity periods**, and are issued separately.
- **`EnableTokenAcquisitionToCallDownstreamApi`:** configures our app to acquire a token for another API (Graph) when it's needed, with those permissions.
- **`AddMicrosoftGraph`:** registers the **Graph SDK** client (`GraphServiceClient`), so we call Graph through C# methods rather than hand-written HTTP requests.
- **`AddInMemoryTokenCaches`:** keeps the tokens in the server's memory.

> **Correction:** The Graph SDK doesn't acquire the token itself. It asks the token acquisition service (from `EnableTokenAcquisition...`) for one and attaches it to each request.

> **Correction:** The first Graph token is actually obtained at sign-in (step 4 above, the code swap) and put in the cache. Later calls take it from the cache, or renew it silently with the refresh token.

> **Note:** The cache lives in memory, so restarting the app empties it while the browser still has a valid cookie. The next Graph call then throws `MicrosoftIdentityWebChallengeUserException`. That's why `/sync` catches it and sends the user to sign in again:

```csharp
catch (Exception ex) when (NeedsSignIn(ex))
{
    // Token expired or the token cache was cleared by a restart: sign in again, then come back.
    return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [OpenIdConnectDefaults.AuthenticationScheme]);
}
```

### 1.5 Sign-in pages: controllers and views

```csharp
builder.Services.AddControllersWithViews().AddMicrosoftIdentityUI();
builder.Services.AddRazorPages();
```

- **Controller:** the class responsible for handling HTTP requests. It maps class methods to URLs/HTTP verbs and runs them. Microsoft already provides the controller implementation for sign-in/out.
- **View:** the HTML template a controller renders.
- **`AddMicrosoftIdentityUI`:** the extension method that adds the prebuilt account controller actions (sign-in/out handling) and UI resources (`.cshtml` Razor Pages, e.g. *Signed out*).
- This, and the registration below it, is needed because Microsoft's package has its **own** UI implementation, whilst our app's UI is Blazor components, i.e. unrelated.

### 1.6 Authorization: the fallback policy

```csharp
builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);
```

- Registers a rule: unless an endpoint specifies otherwise, the user must be **authenticated** before accessing it.
- **`FallbackPolicy`:** the policy used by endpoints that haven't specified their own requirement. **`DefaultPolicy`:** *the user must be authenticated*. So `fallback = default` means every endpoint without its own rule requires login.
- This secures endpoints **by default**: we won't accidentally expose a newly created endpoint if we forget `RequireAuthorization()` or `[Authorize]`.
- **`[Authorize]`:** a metadata attribute placed above a class or method, marking it as needing auth.

> **Correction:** The C# compiler only stores the attribute in the compiled code; it doesn't act on it. At runtime, ASP.NET's routing reads it into the **endpoint's metadata**, and the authorization middleware checks it on each request. (Same idea as Java annotations: an engine reads the flag.)

### 1.7 Auth state for Blazor: `AddCascadingAuthenticationState`

```csharp
builder.Services.AddCascadingAuthenticationState();
```

- This registration lets Blazor components receive the current authentication state through `[CascadingParameter]`.
- Who does what:
  1. **`app.UseAuthentication()`** (the middleware) sets the request's authenticated identity, using the cookie session established by the Microsoft Identity Web sign-in.
  2. **This registration** provides the auth state based on that identity, and exposes it as an `AuthenticationState` object available to Blazor components.

> **Note:** In an interactive Blazor page, that state is taken from the HTTP request that **opened** the live connection. It isn't re-read on every click, which is also why `/sync` runs as a normal web request (see 1.9).

### 1.8 The request pipeline (`app.Use...`)

Every request passes through these steps **in the order they're written**:

| Step | What it does |
|---|---|
| `UseExceptionHandler("/Error")` | When a later step crashes, reruns the request as `/Error`, which shows `Error.razor` instead of stack traces. Only outside Development. |
| `UseHsts()` | Adds the HSTS header, telling the browser to turn its own HTTP requests into HTTPS for the next 30 days (the default). Only outside Development. |
| `UseStatusCodePagesWithReExecute("/not-found")` | When the response is an error status with an empty body (e.g. 404), reruns the request as `/not-found`, displaying `NotFound.razor`. |
| `UseHttpsRedirection()` | When the browser sends HTTP, the server replies with a redirect to the HTTPS location instead. |
| `UseAuthentication()` | Invokes the authentication system for incoming requests, i.e. the cookie handler runs here and sets the user. |
| `UseAuthorization()` | Checks `[Authorize]` / endpoint metadata and whether the user is authenticated. `Services.AddAuthorization`'s policy only registers the rule; this is where it's enforced. |
| `UseAntiforgery()` | Checks that form posts came from our own pages (CSRF protection, needed because the browser sends the cookie automatically). |

> **Correction:** `UseHttpsRedirection` sends a **307** (temporary redirect) by default, not 301.

> **Correction:** The redirect doesn't append the HSTS header; `UseHsts()` does, and only on **HTTPS** responses (browsers ignore HSTS on HTTP). So: first visit over HTTP → 307 to HTTPS → the HTTPS response carries HSTS → later visits the browser upgrades by itself.

> **Note:** Both `UseAuthentication` and `UseAuthorization` sit inside `if (mail.UseGraph)`, since Folder mode has no login.

### 1.9 `Map...`: opening URLs

- **`MapRazorComponents<App>().AddInteractiveServerRenderMode()`:** what our app uses for UI, exposed through Blazor components (see section 5).
- **`MapControllers()`:** makes the registered controllers' attribute-routed endpoints (sign-in/out) available to the routing system. **`MapRazorPages()`:** the same for the Razor Pages from 1.5.
- **`MapPost("/sync", ...)`:** sync runs as a normal web request (not inside the live page) because that's where the user's sign-in cookie, and so their Graph token, is available. The dashboard's *Sync now* button posts here.

> **Note:** Look-alikes: `Add...` / `Configure` register a recipe in DI; `Get<T>()` creates an object now; `Use...` adds a step every request passes through; `Map...` opens a URL.

---

## 2. EF Core: DbContext and MailDbContext

### 2.1 DbContext and DbContextFactory

- **DbContext** is a base class offered by **Entity Framework Core** (an ORM for .NET, the bridge between C# code and a relational database). It represents an active session with the database and:
  - Manages transactions.
  - Translates LINQ queries into database operations, so we don't write SQL by hand.
  - Retrieves results and turns them back into C# objects (and tracks changes to them).
- **DbContextFactory** is the context creator. Whenever a service needs to work with the database, it creates a fresh `DbContext` for that operation.
- **Why:** a shared `DbContext` is **not thread-safe**. If two separate operations (one adding results, one querying) use the same context at the same time, they both touch the context's internal change-tracking state and interfere with each other. EF Core throws an `InvalidOperationException` when it detects this.
- This doesn't affect **database-level** concurrency. The database has its own mechanisms for handling simultaneous reads and writes.

> **Note:** This matters more in Blazor Server: one user's live page can run several event handlers close together, all in the same DI scope, so a single shared context would be hit by both. Hence `AddDbContextFactory`, and each `DocumentService` method does `await using var db = await dbFactory.CreateDbContextAsync(ct);`.

### 2.2 Registering and creating the database (Program.cs)

```csharp
// Approvals must survive restarts, so unlike the SPC demo this database is kept between runs.
var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDirectory);
builder.Services.AddDbContextFactory<MailDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(dataDirectory, "maildash.db")}"));
```

- **`AddDbContextFactory`:** registers the factory, plus the options lambda (`UseSqlite` + the file path) that it hands to every context it creates.

```csharp
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MailDbContext>>().CreateDbContext();
    db.Database.EnsureCreated();
    // Write-ahead logging lets the dashboard read while a sync writes.
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    ...
}
```

- Creates temporary **scoped** services with `using`, which are disposed of at the end of the braces.
- **`EnsureCreated()`:** creates the database file and tables from the model if they don't exist yet. It does nothing if they do.

> **Correction:** The scope isn't there to check service availability. At startup there's no web request, so there's no scope, and scoped services (`SyncService`) can't be resolved without one. `CreateScope()` makes one by hand so startup can create the database and run the sample sync.

> **Note:** `EnsureCreated()` never changes existing tables. After a model change, delete `maildash.db` (or move to migrations).

### 2.3 The pieces

```csharp
public sealed class MailDbContext(DbContextOptions<MailDbContext> options) : DbContext(options)
{
    public DbSet<TrackedDocument> Documents => Set<TrackedDocument>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<StoredAttachment> Attachments => Set<StoredAttachment>();
```

- **`DbContext`:** EF Core's working session / unit of work with the database. Manages entity tracking, queries, inserts, updates and deletes.
- **`DbContextOptions`:** the configuration that tells EF Core how this particular session should operate, such as the database provider and connection string. The options are what allow the factory to create a correctly configured `DbContext` object, e.g. `IDbContextFactory<MailDbContext>` in `DocumentService`'s declaration.
- **`DbSet<T>`:** an entity set (collection of entities) that EF Core queries and persists through the context. E.g. the entity set for `TrackedDocument` is exposed through a property called `Documents`; it's just an entry point into EF Core's entity set.
- **`Set<T>()`:** retrieves the corresponding `DbSet`; it does **not** register the entity.

> **Correction:** By convention, EF Core **does** name the table after the `DbSet` property (`Documents`). It's only different if overridden with `ToTable("...")`.

### 2.4 Entity discovery

`TrackedDocument` is known to EF Core as an **entity type**. It is discovered, not explicitly registered. EF Core finds entity types three ways:

1. `DbSet<T>` properties on the context.
2. Navigation properties from already-discovered entities.
3. Explicit configuration with `model.Entity<T>()`.

`TrackedDocument` happens to match both 1 and 3; either alone is enough.

### 2.5 `OnModelCreating`

- **`OnModelCreating(ModelBuilder model)`:** configures how the C# entity models are mapped to the database schema (the ORM part).
- **`model.Entity<T>(doc => ...)`:** accesses/configures an entity's metadata. `doc` is the `EntityTypeBuilder` object, which lets you configure how `TrackedDocument` is mapped. Lambda parameter types are inferred from the API's method signatures.
- In `doc.OwnsOne(d => d.Source, s => ...)`, `d` stands for a `TrackedDocument`, used to point at which property (`Source`); `s` is the config object for that `Source` property.

```csharp
doc.OwnsOne(d => d.Source, s =>
{
    s.HasIndex(x => new { x.Owner, x.MessageId, x.AttachmentName }).IsUnique();
    s.HasIndex(x => new { x.Owner, x.ReceivedAtUtc });
});

doc.OwnsOne(d => d.Extracted, e => e.Property(x => x.Type).HasConversion<string>());
doc.OwnsOne(d => d.Decision, d => d.Property(x => x.Status).HasConversion<string>());

doc.HasMany(d => d.History).WithOne().HasForeignKey(a => a.TrackedDocumentId);
```

| Call | What it configures | Here |
|---|---|---|
| **`OwnsOne()`** | An **owned** type: a component whose lifecycle is tied to its owner, not an independently managed entity. By default its properties become columns in the owner's table, not a separate table. | `Source.Owner` → column `Source_Owner` |
| **`HasIndex()`** | A database index to speed up queries. **Composite** = several columns together. **`.IsUnique()`** also blocks duplicate combinations. | Unique on owner + message + attachment; lookup by owner + date |
| **`HasConversion<string>()`** | Stores a property (e.g. an enum) as a string instead of its default number. | `Type`, `Status` |
| **`HasMany().WithOne().HasForeignKey()`** | A one-to-many relationship (below). | `History` ← `AuditEntry.TrackedDocumentId` |

**Owned types**

- The three groups (`Source`, `Extracted`, `Decision`) become columns of the `Documents` table (`Source_Owner`, `Extracted_Amount`, ...).
- E.g. the `Documents` table has no `Source` column. EF Core maps the properties **inside** `Source` into columns of `Documents`.
- Owned doesn't mean the owned object can't have its own table; that's just the default (`ToTable` can split it out).

**One-to-many, piece by piece**

- **`HasMany()`:** the collection navigation property on the principal entity (`History`).
- **`WithOne()`:** each history entry has one owning document.
- **`HasForeignKey()`:** the FK property on the dependent to use (`TrackedDocumentId`).
- Since a principal key isn't specified, EF Core uses the principal's **primary key** as the reference for the FK.
- The JPA equivalent is roughly `@OneToMany` above `List<AuditEntry> history`.

> **Correction:** It isn't `@OneToMany(mappedBy = TrackedDocument, fetch = EAGER)`:
> - `mappedBy` names the **field on the other side**, and `AuditEntry` has no field pointing back here. The closest JPA shape is a one-way `@OneToMany` + `@JoinColumn(name = "tracked_document_id")`.
> - EF Core has no fetch setting on the mapping. `History` is only loaded when the query asks for it with `.Include(d => d.History)` (eager loading, as `DocumentService` does). Without `Include`, it stays empty. Owned types, by contrast, always load with their owner.

### 2.6 Navigation properties

- **CLR** = Common Language Runtime, the .NET runtime that runs compiled C#. A **CLR property** just means a real property on the C# class.
- **CLR navigation properties:** ordinary C# properties that represent relationships between entity objects, so we follow relationships without writing SQL joins by hand.
  - **Collection navigation** (`History`) → one-to-many.
  - **Reference navigation** → many-to-one.
- An **inverse** navigation property is optional when the relationship is already configured through the FK. E.g. the `AuditEntry` side has no CLR reference back to `TrackedDocument`, and EF Core still knows the relationship through the FK.

> **Correction:** The navigation property is the **C# property itself** (`History`), not the relationship mapping. The mapping is what `HasMany().WithOne()` configures on top of it.

### 2.7 Using the context: `DocumentService`

**Opening and closing a context**

```csharp
public sealed class DocumentService(IDbContextFactory<MailDbContext> dbFactory, INotifier notifier) : IDocumentStore
...
    await using var db = await dbFactory.CreateDbContextAsync(ct);
```

- **`using`** is used because the `DbContext` object owns resources (the connection) and internal tracking state, which need to be disposed of upon exiting the scope instead of hanging around unnecessarily.
- `await using` is the async version: it waits for the context to finish closing at the end of the method.
- **`Task<T>`:** a class representing an async operation, which returns a value of type `T` (`bool`, `string`, `int`, ... depending on the operation). While the database works, the method pauses at `await` and the thread is free to do other work; once the result returns, the method resumes.
- **`CancellationToken`:** a mechanism to tell the async operation to stop what it's doing. E.g. when a user closes their browser while the app is still retrieving something from the database, the token lets the cancellation propagate down to the database provider. It **doesn't** guarantee a rollback.

> **Note:** `SaveChangesAsync` wraps its writes in one transaction, so a cancelled save is all-or-nothing: either everything commits, or nothing does. If the cancel arrives after the commit, the data is saved.

**Change tracking vs MongoTemplate**

- Like Spring Data Mongo's `MongoTemplate`, `DbContext` is a class (offered by EF Core) that maps C# classes to database tables. Their biggest difference is that `DbContext` **tracks** modifications by itself.
- `MongoTemplate` needs to be told what to save, e.g. `mongoTemplate.save(doc)`.

> **Correction:** `DbContext` still needs an explicit `SaveChangesAsync()`. What it doesn't need is to be told **which** objects changed: it remembers how each loaded entity looked and works out the changes itself. (Same as the EF Core column in `Notez.md` §15.4.)

**Reading: `AsNoTracking`, `Include`, `FirstOrDefaultAsync`**

```csharp
return await db.Documents.AsNoTracking()
    .Where(d => d.Source.Owner == owner)
    .Include(d => d.History.OrderBy(h => h.AtUtc))
    .OrderByDescending(d => d.Source.ReceivedAtUtc)
    .ToListAsync(ct);
```

- **`.AsNoTracking()`:** disables the tracking mechanism, since there's no need to track these documents: we're only retrieving them to be displayed, with no plan to change them. It also makes the query cheaper.
- **`Include()`:** analogous to the JOIN clause. `History` is actually a list of rows from another table (`AuditEntries`), so `Include()` does **eager loading**: it retrieves the related data immediately as part of the database query, instead of waiting until something accesses that data (the opposite of **lazy loading**).
- `Include(d => d.History.OrderBy(h => h.AtUtc))` also sorts the included entries (a **filtered include**).
- **`=>`:** a lambda expression.
- **`FirstOrDefaultAsync`:** retrieves the first matching document. *Default* refers to what's returned when nothing matches: the type's default value (`null` for a class, `0` for an `int`).

For `DecideAsync`'s query, the SQL might look like:

```sql
SELECT *
FROM Documents d
  LEFT JOIN AuditEntries a
    ON d.Id = a.TrackedDocumentId
WHERE d.Id = @id
  AND d.Source_Owner = @owner
```

> **Correction:** The table is `AuditEntries` (the `DbSet` name) and the FK column is `TrackedDocumentId`. The owner filter belongs in the `WHERE` too: it's what stops one user from deciding on another user's document.

**Writing: `SaveChangesAsync` on a tracked document**

```csharp
var doc = await db.Documents.Include(d => d.History).FirstOrDefaultAsync(d => d.Id == id && d.Source.Owner == user.Owner, ct);
...
var entry = DecisionRules.TryApply(doc, action, user.DisplayName, comment, DateTime.UtcNow);
...
await db.SaveChangesAsync(ct);
```

- **`SaveChangesAsync`** commits the tracked changes to the database. Conceptually it's the Begin → Commit block.
- `doc` was loaded **with** tracking, so `TryApply` only changes plain C# objects, and EF Core works out the SQL at save time:
  - `doc.Decision` changed → an `UPDATE` on that row.
  - A new `AuditEntry` appeared in `doc.History` → an `INSERT`. No `.Add()` is needed, because EF reaches it through a tracked document.
- The `Id` field is populated automatically when a new row is saved: the database generates the number, and EF Core writes it back into the C# object.

> **Note:** In `DecideAsync`, nothing reads the new entry's `Id` afterwards. The write-back matters in `AddAsync` (below), where `file.Id` is needed straight away.

**Writing: new objects with `Add` and a transaction**

```csharp
await using var tx = await db.Database.BeginTransactionAsync(ct);

var files = documents.Where(d => d.Pdf is not null)
    .ToDictionary(d => d, d => new StoredAttachment { FileName = d.Pdf!.FileName, ContentType = "application/pdf", Bytes = d.Pdf.Bytes });
db.Attachments.AddRange(files.Values);
await db.SaveChangesAsync(ct);

foreach (var d in documents)
{
    if (files.TryGetValue(d, out var file))
        d.Document.AttachmentId = file.Id;
    db.Documents.Add(d.Document);
}
await db.SaveChangesAsync(ct);
await tx.CommitAsync(ct);
```

- Save the PDFs first, so each document can point at its file's id.
- Each `IngestedDocument` is a pair: `(TrackedDocument Document, MailAttachment? Pdf)`. The ones that have a PDF are turned into a dictionary, with the `IngestedDocument` as key and a new `StoredAttachment` as value.
- Each value (`StoredAttachment`) is added to the `Attachments` table and saved first, so that its `Id` field gets populated.
- Then, for each document, the dictionary finds its attachment, and that attachment's `Id` is assigned to the document's `AttachmentId` FK.
- **`.Add()`** makes the document a tracked entity that EF Core commits when `SaveChangesAsync` is called. It's needed explicitly because we **created** this object, so by default EF Core doesn't know it. Retrieved records, by contrast, are already tracked.
- **`BeginTransactionAsync` / `CommitAsync`:** there are two `SaveChangesAsync` calls, and each would normally be its own transaction. The outer transaction makes both one all-or-nothing unit: if the second save fails, the PDFs from the first are rolled back too, rather than left behind with no document pointing at them.

> **Note:** `Add()` also picks up everything reachable from the document: its owned parts (`Source`, `Extracted`, `Decision`) and any `History` entries.

---

## 3. OData Protocol

- A standardized protocol/interface for querying data in RESTful APIs. Clients use a common set of query conventions to retrieve, filter, sort, expand (resembles an SQL JOIN) and manipulate data, rather than each API inventing its own.
- OData defines an **EDM (Entity Data Model)**, which specifies the properties, relationships and navigation properties of each entity, i.e. what vocabulary and concepts the API exposes.
- The model can be read through a **metadata endpoint** (`$metadata`), an XML document describing the data model.
- Standardized CRUD operations: GET to read, POST to create, PATCH to update, PUT to replace, DELETE to delete.
- Standard **query options**, all starting with `$`:

| Option | Meaning |
|---|---|
| `$filter` | Rows matching a condition |
| `$orderby` | Sort |
| `$select` | Only these fields |
| `$top` / `$skip` | Paging |
| `$expand` | Include related entities (the JOIN-like part) |

- Comparison operators are words: `eq` (=), `ne` (≠), `gt` (>), `ge` (≥), `lt` (<), `le` (≤).

**In MailDashboard:** Microsoft Graph is an OData API, and the SDK's `QueryParameters` become these options:

```csharp
r.QueryParameters.Filter = $"receivedDateTime ge {since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
r.QueryParameters.Orderby = ["receivedDateTime desc"];
r.QueryParameters.Select = Fields;
r.QueryParameters.Top = 50;
```

> **Correction:** The **service** (the API owner) defines and maintains the EDM, not the database. It describes what the API exposes, which can differ from how the data is actually stored.

> **Note:** When there are more results than `$top`, the response carries `@odata.nextLink`, a ready-made URL for the next page with the same options applied (`page.OdataNextLink` in `GraphMailSource`).

---

## 4. MimeKit

- **MIME (Multipurpose Internet Mail Extensions):** the standard text layout email uses.
  - **Headers** at the top (`From`, `Subject`, `Date`, ...), then a **blank line**, then the **body**.
  - A **multipart** body is split by a **boundary line** into sections. Each section between boundary lines is a **part**, with its own small headers (e.g. text body, HTML body, a PDF attachment).
- **MimeKit:** a library that reads and parses an `.eml` file into a `MimeMessage` object, so you can access the extracted fields/sections, e.g. `Subject`, `Date`, body, attachments.

```
From: billing@vendor.com
Subject: Invoice INV-1042
Content-Type: multipart/mixed; boundary="XYZ"
                                              ← blank line: headers end here
--XYZ
Content-Type: text/plain

Please find the invoice attached.
--XYZ
Content-Type: application/pdf; name="INV-1042.pdf"
Content-Transfer-Encoding: base64

JVBERi0xLjQK...
--XYZ--
```

```csharp
var message = await MimeMessage.LoadAsync(stream, ct);
...
foreach (var part in message.Attachments.OfType<MimePart>())
```

> **Correction:** Headers and body are separated by a **blank line**, not a boundary line. Boundary lines only separate the parts **inside** a multipart body.

> **Note:** Attachments are stored as base64 text inside their part. MimeKit decodes them back into the original bytes.

---

## 5. Razor and Blazor

- **Razor** is a file format that mixes C# with HTML. The C# code is marked with `@` (the `@` transition), and those parts run on every render. The C# never reaches the browser.
- **Blazor** is the runtime on the **server** that runs the C# component in each `.razor` file (each `.razor` file is compiled into a C# class). It:
  1. Executes event handlers like `@onclick`.
  2. Evaluates the Razor markup and builds a **render tree** (an in-memory description of the page).
  3. Calculates the diff between the current and previous render trees.
  4. Sends only the changes to the browser.
- **Blazor's JavaScript runtime** (`blazor.web.js`) then updates the actual DOM on the browser side according to those changes.
- **`AddRazorComponents()`:** registers the server-side services that run those compiled component classes.
- **`AddInteractiveServerComponents()`:** adds the **circuit** machinery (the live two-way connection per user) that keeps the connection open and sends the observed diffs to the browser, so re-renders can happen.

```mermaid
sequenceDiagram
    participant B as Browser (blazor.web.js)
    participant S as Server (Blazor)
    B->>S: click (over the circuit)
    S->>S: run @onclick handler
    S->>S: re-render → new render tree
    S->>S: diff vs previous tree
    S-->>B: only the changes
    B->>B: apply changes to the DOM
```

> **Correction:** The order is render tree first, then diff. Rendering produces the tree; the diff is calculated **between** two trees.

> **Correction:** Only the **first** page load is plain HTML. After that, the server sends the diffs (small binary instructions), not HTML.

> **Correction:** `AddInteractiveServerComponents()` only **registers** the machinery; it doesn't open or send anything. The connection opens when the browser loads `blazor.web.js` and connects to the endpoint opened by `MapRazorComponents<App>().AddInteractiveServerRenderMode()`. And a page only becomes live if it opts in, as `Home.razor` does with `@rendermode InteractiveServer`.
