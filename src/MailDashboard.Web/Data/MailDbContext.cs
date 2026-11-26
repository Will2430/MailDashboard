using MailDashboard.Core.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Graph.Models;

namespace MailDashboard.Web.Data;


/* - DBContext is a working session that EF core established with the database, DBContextOptions are configuration that tells EF Core how this particular session should operate. The options is what
 * allows the factory create a correctly configured DBContext Object. e.g. IDbContextFactory in DocumentService class declaration
   - DBSet<T> is the collection of entities that EF Core query and persist, e.g. the entity set for TrackedDocuments are exposed through a property called Documents, as in the underlying table may not be necessarily
   named 'Documents', its just an entry point into EF Core's entity set
   - TrackedDocument class is known to EF Core as an Entity type. However the entity itself is actually discovered because its exposed via DbSet and explicitly configured in OnModelCreating, and not because its
    explicitly registered, And Set<T>() retrieves the entity set.
 */
public sealed class MailDbContext(DbContextOptions<MailDbContext> options) : DbContext(options)
{
    public DbSet<TrackedDocument> Documents => Set<TrackedDocument>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<StoredAttachment> Attachments => Set<StoredAttachment>();


    // This configures how the C# entity models are mapped to the database(ORM)
    protected override void OnModelCreating(ModelBuilder model)
    {
        // Entity<T> accepts an optional config for entity type, i.e. doc is the EntityTypeBuilder object, which lets you configure how TrackedDocument is mapped
        // 'd' is a parameter used to identify a property, and 's' is the config object for the 'Source' property of TrackedDocument
        model.Entity<TrackedDocument>(doc =>
        {
            /* The three groups become columns of the Documents table (Source_Owner, Extracted_Amount, ...).
             - Owns mean Source is a component of TrackedDocument and not an independently managed entity, as in its an 'owned entity mapped to the column of owner's table', though it doesn't signify that 
               the owned object couldnt can its own table tho.
             - e.g. The Document database table doesn't necessary have a Source column, but what this means is just that EF Core would map the properties inside Source into columns of the Document. */
            doc.OwnsOne(d => d.Source, s =>
            {
                // This is to create indexing for the database, e.g. isUnique enforced the following key combination to be unique, and the 2nd creates a composite index for lookup by allowing filter by owner + date
                s.HasIndex(x => new { x.Owner, x.MessageId, x.AttachmentName }).IsUnique();
                s.HasIndex(x => new { x.Owner, x.ReceivedAtUtc });
            });

            // HasConversion configures how enum values are stored in db, e.g. instead of storing them as numeric value, store them as strings.
            doc.OwnsOne(d => d.Extracted, e => e.Property(x => x.Type).HasConversion<string>());
            doc.OwnsOne(d => d.Decision, d => d.Property(x => x.Status).HasConversion<string>());

            /* - This is the @OnetoMany(mappedby=TrackedDocument, fetch=FetchType.Eager) defined above List<AuditEntry> History = new ArrayList<>();
               - WithOne() denotes that each history entry has one owning document; HasFK denotes the key to use, and since a principal key is not specified, EF Core simply uses the PK of the principal entity as
                the REFERECE for the FK.
               - There is something called CLR (Common Language Runtime) navigation property which is just the OnetoMany and ManytoOne relationship mapping, without manually writing SQL joins.e.g. in this case, 
                AuditEntry side has no explicit CLR Reference that maps it back to TrackDocument, as EF Core already knew about the relationship through the FK. */
            doc.HasMany(d => d.History).WithOne().HasForeignKey(a => a.TrackedDocumentId);
        });
    }
}
