using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Aiflow.Server.Data;

/// <summary>
/// The context for <c>dotnet ef</c> (migrations): Aiflow.Web is a library without a host the tools could ask.
/// Generating a migration does not open the database.
/// </summary>
public sealed class AiflowDbContextFactory : IDesignTimeDbContextFactory<AiflowDbContext>
{
    public AiflowDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AiflowDbContext>().UseSqlite("Data Source=aiflow-design.db").Options);
}
