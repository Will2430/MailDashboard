namespace MailDashboard.Web.Services;

/// <summary>
/// One line per email the model read (KEPT / REVIEW / DROPPED, with its answer and quote), to the console and to
/// App_Data/sync-log.txt. The database only keeps an id for dropped emails, so this file is how a missing row gets explained.
/// </summary>
public sealed class SyncLog(ILogger<SyncLog> logger, IWebHostEnvironment env)
{
    private readonly string path = Path.Combine(env.ContentRootPath, "App_Data", "sync-log.txt");
    private readonly Lock fileLock = new();

    public void Write(string line)
    {
        logger.LogInformation("{Line}", line);
        lock (fileLock)
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
    }
}
