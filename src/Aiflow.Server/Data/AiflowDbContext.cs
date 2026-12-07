using Microsoft.EntityFrameworkCore;

namespace Aiflow.Server.Data;

public class AiflowDbContext(DbContextOptions<AiflowDbContext> options) : DbContext(options)
{
    public DbSet<Node> Nodes => Set<Node>();

    public DbSet<Token> Tokens => Set<Token>();

    public DbSet<Snapshot> Snapshots => Set<Snapshot>();

    public DbSet<Command> Commands => Set<Command>();

    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Node>(e =>
        {
            e.ToTable("Nodes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(43);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Status).HasMaxLength(16);
            e.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<Token>(e =>
        {
            e.ToTable("Tokens");
            e.HasKey(x => x.Hash);
            e.Property(x => x.NodeId).HasMaxLength(43);
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.NodeId);
        });

        modelBuilder.Entity<Snapshot>(e =>
        {
            e.ToTable("Snapshots");
            e.HasKey(x => x.NodeId);
            e.Property(x => x.NodeId).HasMaxLength(43);
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Command>(e =>
        {
            e.ToTable("Commands");
            e.HasKey(x => x.Id);
            e.Property(x => x.NodeId).HasMaxLength(43);
            e.Property(x => x.Status).HasMaxLength(16);
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.NodeId, x.Status });
        });

        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("Audit");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => x.At);
        });
    }
}
