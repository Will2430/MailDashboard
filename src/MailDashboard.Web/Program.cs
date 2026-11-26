using System.Net;
using Google;
using Google.Apis.Auth.AspNetCore3;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using MailDashboard.Web.Components;
using Microsoft.AspNetCore.Authentication.Cookies;
using MailDashboard.Web.Data;
using MailDashboard.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.UI;

var builder = WebApplication.CreateBuilder(args);

// .Get<T>() is a method provided by Microsoft's configuration binding library, it essentially binds the config value it obatained from 'GetSection' in a new object of type MailOptions. It can be interpreted
// as: Get me the config represented by this section, in the form of a MailOption object.
var mail = builder.Configuration.GetSection("Mail").Get<MailOptions>() ?? new MailOptions();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

/* - This loads the Mail section from the appsettings.json into the MailOptions object. The defaults in the class are initializers, or fallbacks to use if it was not overide by the setting sources, which actually
   follows a hierachy like: Class default -> appsettings.json -> user-secrets, i.e. Graph option would win.
   - This is still a recipe/instruction for DI later, which basically informs it how to make and inject IOptions later when someone needs it in their constructor, e.g. to bind from the mail section in setting env  
*/
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection("Mail"));

/* - This registration allows Blazor components to recieve current authentification state through [CascadingParameter]
   - So the middleware app.useA&A is the one configuring the the request's authenticated identity using the session established from MicroSoft Identity Web sign in.and The following is the one providing the 
    auth state based on said identity, and exposing them through an Auth object to the Blazor components. 
*/
builder.Services.AddCascadingAuthenticationState();

// Approvals must survive restarts, so unlike the SPC demo this database is kept between runs.
var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDirectory);
builder.Services.AddDbContextFactory<MailDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(dataDirectory, "maildash.db")}"));
builder.Services.AddScoped<DocumentService>();
builder.Services.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(dataDirectory, "applications.db")}"));
builder.Services.AddScoped<ApplicationService>();

// This service's lifetime is scoped because it needs to fetch the Graph client, which then carries user specific info, if it was kept app-wide instead, this request would be stuck with the first user's client
builder.Services.AddScoped<SyncService>();

// INotifier only writes log lines which has no per instance info that needs segmentation, i.e. one copy is enough
builder.Services.AddSingleton<INotifier, LogNotifier>();

// Background syncs for the Applications profile: one shared queue, one worker that runs for the app's whole life.
builder.Services.AddSingleton<SyncJobs>();
builder.Services.AddSingleton<SyncLog>();
builder.Services.AddHostedService<SyncWorker>();
// A model on a CPU can take tens of seconds per email, so the default 100 s timeout is too tight for a cold start.
builder.Services.AddHttpClient("ollama", c => c.Timeout = TimeSpan.FromMinutes(3));

if (mail.UseGraph)
{
    if (string.IsNullOrWhiteSpace(builder.Configuration["AzureAd:ClientId"]) || string.IsNullOrWhiteSpace(builder.Configuration["AzureAd:ClientSecret"]))
        throw new InvalidOperationException("Graph mode needs AzureAd:ClientId and AzureAd:ClientSecret in user-secrets. See README, 'Graph mode' step 2.");

    /* - Sign in with a Microsoft account, then get tokens to read that user's mail through Graph; ClientId / ClientSecret / TenantId come from user-secrets (see README), never from a file in the repo.
       - Turns authentification/sign in on, the first arg is the auth scheme to use, which is the standard sign-in with Microsoft protocol
       - AddMicrosoftIWA configures an OIDC handler(based on the previous line) and a Cookie auth handler, whereby the former constructs an auth request based on the config listed under the section 'AzureAd'.
       The request goes to an endpoint resembling: {Instance}/{TenantId}/oauth2... supposedly including the ClientID, permission, which Microsoft then identifies our app using the Tenant and ClientId provided,
       and whether the user can be authenticated or not. 
       - The callback/redirect URI at 'signin-oidc' then triggers the OIDC handler to process the auth response and obtain the tokens. Once auth suceeds, the cookie auth handler would issue session cookies to 
       the browser (consisting of a payload that represents the authenticated user), which ASP.NET's cookie auth handler also validates (both the issuer and the reader).
       - Note that the cookie itself is encrypted using .NET's Core Data Protection key, which need some persistance mechanism which else would not be able to decrypt the issued cookie, if the key was lost/regenerated.
       - There is 2 kinds of session,  one is the cookie session established between the browser and our application and one is a MicosoftEntraId session established upon user login, if the former expires, the
        Authorization middleware will trigger the auth scheme and OIDC redirects to Microsoft again, but if Entra session is still valid, it may authenticate the user silently without asking for credentials again, and
        Microsoft redirects back and Cookie handler issues a new application cookie.
       - Note that the access token and session can have independent validity period, and is issued separately from the auth session. e.g. EnableToken.. configures our app to acquire the token after the sign in when 
       ít is needed.
    */
    builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
        .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"))
        .EnableTokenAcquisitionToCallDownstreamApi(["User.Read", "Mail.Read"])

        // Thi is the Graph SDK for acquiring token rather then HTTP request.
        .AddMicrosoftGraph("https://graph.microsoft.com/v1.0", ["User.Read", "Mail.Read"])
        .AddInMemoryTokenCaches();

    // The sign-in / sign-out pages that come with Microsoft.Identity.Web.UI.
    /* - Controller refers to the class responsible for handling HTTP request, mapping class methods to URL/HTTP and executes them. Microsoft already provide the controller implementation, HTTP request handling
        for sign-in/out. View is the HTML templates rendered by controller
       - MicrosoftIUI is the extension method which adds the prebuilt account-related controller actions (handle for sign-in/out) and UI resources (.cshtml Razor Pages) 
       - This and the registration below is primarily needed because Ms provisioned package has its own UI implmentation, whilst our app's UI is governed through Blazor component, i.e. unrelated.
    */
    builder.Services.AddControllersWithViews().AddMicrosoftIdentityUI();
    builder.Services.AddRazorPages();

    /* - This registers a rule that states that unless an endpoint specifies otherwise, user must be Authenticated before accessing an endpoint, the fallback = default meant use the default, user must be authenticated 
        requirement if an endpoint hasnt specify its own auth req.
       - This helps secure the endpoint by default, as in we wont accidentally expose a newly created endpoint in case we forgot to add RequireAuthori() or [Authorize](metadata attribute, which the C# compiler read, and
        .NET Core interprets and 'knows' that this endpoint needs auth for access)
    */
    builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);
}
else if (mail.UseGmail)
{
    if (string.IsNullOrWhiteSpace(builder.Configuration["Google:ClientId"]) || string.IsNullOrWhiteSpace(builder.Configuration["Google:ClientSecret"]))
        throw new InvalidOperationException("Gmail mode needs Google:ClientId and Google:ClientSecret in user-secrets. See README, 'Gmail mode'.");

    // Same shape as the Microsoft sign-in above, with Google as the login provider: a cookie keeps you signed in,
    // and the Google handler asks for permission to read Gmail (read-only) at sign-in. Callback path is /signin-oidc.
    builder.Services.AddAuthentication(o =>
        {
            o.DefaultChallengeScheme = GoogleOpenIdConnectDefaults.AuthenticationScheme;
            o.DefaultForbidScheme = GoogleOpenIdConnectDefaults.AuthenticationScheme;
            o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        })
        // Own cookie name: otherwise a leftover sign-in cookie from Graph mode counts as "signed in", but Google rejects it at sync time.
        .AddCookie(o => o.Cookie.Name = ".MailDashboard.Google")
        .AddGoogleOpenIdConnect(o =>
        {
            o.ClientId = builder.Configuration["Google:ClientId"];
            o.ClientSecret = builder.Configuration["Google:ClientSecret"];
            o.Scope.Add(GmailService.Scope.GmailReadonly);
        });
    builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);
}

var app = builder.Build();


// Checks for service availability by creating temporary scoped services with 'using' that are disposed of at end of braces.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MailDbContext>>().CreateDbContext();
    db.Database.EnsureCreated();
    // Write-ahead logging lets the dashboard read while a sync writes.
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    var appDb = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext();
    appDb.Database.EnsureCreated();
    appDb.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");

    // Invoices only: the applications profile needs the Ollama model, and a missing model must not stop the app from starting.
    if (mail.UseFolder && !mail.TrackApplications)
    {
        var result = await scope.ServiceProvider.GetRequiredService<SyncService>().RunNowAsync(AppUser.From(new(), mail));

        // This {} populating by positional order of arg is a feature of. NET called structured logging, ILogger (used by INotifier)
        app.Logger.LogInformation("Startup sync from samples: {Read} emails, {New} new documents, {Seen} already seen",
            result.EmailsRead, result.NewDocuments, result.AlreadySeen);
    }
}

// Configure the HTTP request pipeline.

// This checks for ASPNETCORE_ENV in launchSettings.json
if (!app.Environment.IsDevelopment())
{
    // This runs the request as /Error when a step crashes, which shows Error.razor, instead of stack traces.
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    // This turns a browser initiated HTTP request into a HTTPS for the next 30 days
    app.UseHsts();
}

// When the response is empty, this reruns the request as /not-found, displaying the NotFound.razor.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// This forces browser to send a https, in the case where http is sent, where server would sent back a HTTP 301 Redirect to the https location of the server instead, when the browser sends a http. And in response
// to that, server would then append the HSTS header, such that browser knows to upgrade a http to https for subsequent visits.
app.UseHttpsRedirection();

if (mail.RequiresLogin)
{

    // This invokes the authentification system for incoming requests, i.e. the cookie handler is invoked here as part of request processing.
    app.UseAuthentication();

    // This checks [Authorized]/endpoint metadata and check whether the user is authenticated, e.g. the Service.AddAuthro..'s policy merely registers it.
    // Note that the browser cookies authenticate the user to the application whilst the access token authenticates our application to MS Graph.
    app.UseAuthorization();
}

// This is to prevent CSRF, which introduces a separate cookie on top of the auth cookie. The <AntiforgeryToken /> component in /sync generates a field with an antiforgery request token. And the server validates
// the antiforge, auth cookie and the hidden form token together.
app.UseAntiforgery();

// This loads the .css, blazor.web.js, the href for app.css is a URL that includes a fingerprint of the file's content, if app.css changes, the URL does too.
app.MapStaticAssets();

// This is what our app uses for UI, exposed through Blazor components.
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
if (mail.UseGraph)
{
    // This makes the registered controller's attribute-routed endpoints (sign-in/out) available to the application's routing system.
    app.MapControllers();
    app.MapRazorPages();
}

// Sync runs as a normal web request (not inside the live page) because that's where the user's sign-in cookie, and so their Graph token, is available. The dashboard's "Sync now" button posts here.
/* If this endpoint is configured to recieve IFormFile, then antiforgery validation is done by default, however because this receives a HttpContext instead, it doesnt automatically infer that it needs to proces
 form data, and we to call ValidateRequest explicitly. */
app.MapPost("/sync", async (HttpContext http, SyncService sync, IAntiforgery antiforgery, IOptions<MailOptions> options) =>
{
    await antiforgery.ValidateRequestAsync(http);
    try
    {
        var r = await sync.RunAsync(AppUser.From(http.User, options.Value), http.RequestAborted);
        // Handed to the background worker: go straight back, the board fills in live.
        if (r is null)
            return Results.Redirect("/");

        /* NOTE that this is not a GET operation,so the server needs to serves the result at an URL the browser and initiate a GET with.
         e.g. HTTP response:
                HTTP / 1.1 302 Found
                Location: /? read=100&added=15&seen=85
        */ 
        var note = r.Note is null ? "" : $"&note={Uri.EscapeDataString(r.Note)}";
        return Results.Redirect($"/?read={r.EmailsRead}&added={r.NewDocuments}&seen={r.AlreadySeen}{note}");
    }
    catch (Exception ex) when (NeedsSignIn(ex))
    {
        // Token expired or the token cache was cleared by a restart: sign in again, then come back.
        if (!options.Value.UseGmail)
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [OpenIdConnectDefaults.AuthenticationScheme]);
        // prompt=consent makes Google show the permission screen again, so an unticked Gmail box can be ticked this time.
        return Results.Challenge(new OpenIdConnectChallengeProperties { RedirectUri = "/", Prompt = "consent" }, [GoogleOpenIdConnectDefaults.AuthenticationScheme]);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Sync failed");
        
        // EscapeDataString() encodes a string so it can be used as a URL value. e.g. the exception message contains a '&' symbol, which separates query parameters in URLs, i.e. when its encoded the complete
        // URL can be treated as a single query parameter.
        // This message can be thrown by any party along the request, in this case it could be the Graph SDK, .NET framework, or from the method. 
        return Results.Redirect($"/?error={Uri.EscapeDataString(ex.Message)}");
    }
});

// The board's "Stop sync" button. Emails already read are kept; the rest stay unread for the next Sync now.
app.MapPost("/sync/stop", async (HttpContext http, SyncJobs jobs, IAntiforgery antiforgery, IOptions<MailOptions> options) =>
{
    await antiforgery.ValidateRequestAsync(http);
    jobs.Stop(AppUser.From(http.User, options.Value).Owner);
    return Results.Redirect("/");
});

if (mail.UseGmail)
{
    // Ends the app's Google sign-in (deletes our cookie). Your Google account itself stays signed in, so the next visit may only show the account picker.
    app.MapGet("/signout", async (HttpContext http) =>
    {
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.Redirect("/");
    }).AllowAnonymous();
}

app.MapGet("/documents/{id:int}/pdf", async (int id, HttpContext http, DocumentService docs, IOptions<MailOptions> options) =>
{
    var file = await docs.GetAttachmentAsync(id, AppUser.From(http.User, options.Value).Owner, http.RequestAborted);
    // No file name passed, so the browser shows the PDF instead of downloading it.
    return file is null ? Results.NotFound() : Results.File(file.Bytes, file.ContentType);
});

app.Run();


// There can be multiple layers of exceptions, e.g. An outer exception that describes the failure at a higher level (Email sync failed), and an inner which perserves the underlying cause (Could not contact Graph)
static bool NeedsSignIn(Exception? ex)
{

    // checks one level deeper at each iteration
    for (; ex is not null; ex = ex.InnerException)
        if (ex is MicrosoftIdentityWebChallengeUserException)
            return true;
        // Google's versions: the refresh token was refused (in Testing status it expires after 7 days), or Gmail said 401.
        else if (ex is TokenResponseException || ex is GoogleApiException { HttpStatusCode: HttpStatusCode.Unauthorized } || ex is GmailPermissionMissingException)
            return true;
    return false;
}
