using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FamilyPhotoSync.Core.Data;

/// <summary>
/// Used only by <c>dotnet ef</c> at design time. The runtime host configures the context from
/// <see cref="Options.ServerOptions"/> (local disk, never the SMB share).
/// </summary>
public sealed class FamilyPhotoSyncDbContextFactory : IDesignTimeDbContextFactory<FamilyPhotoSyncDbContext>
{
    public FamilyPhotoSyncDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FamilyPhotoSyncDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;

        return new FamilyPhotoSyncDbContext(options);
    }
}
