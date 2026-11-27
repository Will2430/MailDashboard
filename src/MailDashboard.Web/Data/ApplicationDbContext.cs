using MailDashboard.Core.Applications;
using Microsoft.EntityFrameworkCore;

namespace MailDashboard.Web.Data;

/// <summary>
/// The job-application tables, in their own database file (applications.db), fully apart from the invoice one.
/// That also means adding them didn't require deleting maildash.db and losing your approvals.
/// </summary>
public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<ApplicationEvent> Events => Set<ApplicationEvent>();
    public DbSet<ReviewItem> Reviews => Set<ReviewItem>();
    public DbSet<SeenEmail> SeenEmails => Set<SeenEmail>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<JobApplication>(app =>
        {   

            // This index is for optimizing query retrieval which uses the owner, which in this case because we often want to retreive the applications by owner, well still not multi-tenant tho, so kinda 
            // redundant now.
            app.HasIndex(a => a.Owner);
            app.OwnsOne(a => a.Job);
            app.OwnsOne(a => a.Progress, p => p.Property(x => x.Stage).HasConversion<string>());
            app.OwnsOne(a => a.Notes);

            // Without IsRequired, a group whose columns are all empty (e.g. Notes before you type anything) loads back as null.
            // This tells EF to instantiate Notes's column even if their values are NULL, as in we want default column values for all fields in Note, which it would otherwise just treat the fields just a single null.
            app.Navigation(a => a.Notes).IsRequired();
            app.HasMany(a => a.History).WithOne().HasForeignKey(e => e.JobApplicationId);
        });

        model.Entity<ApplicationEvent>(e =>
        {
            e.Property(x => x.Stage).HasConversion<string>();
            e.OwnsOne(x => x.Mail);
        });

        model.Entity<ReviewItem>(r =>
        {
            r.HasIndex(x => x.Owner);
            r.OwnsOne(x => x.Mail);
            r.OwnsOne(x => x.Guess, g =>
            {
                g.Property(x => x.Stage).HasConversion<string>();

                // this is because needsReview is not persisted data, its calculated property of the Read record. This tells EF to not include the property in database mapping.
                g.Ignore(x => x.NeedsReview);
            });
            r.Property(x => x.Status).HasConversion<string>();

            // Set FK delete behaviour when the suggestedApplication is deleted, this sets the FK to NULL
            r.HasOne(x => x.Suggested).WithMany().HasForeignKey(x => x.SuggestedApplicationId).OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<SeenEmail>(s => s.HasIndex(x => new { x.Owner, x.MessageId }).IsUnique());
    }
}
