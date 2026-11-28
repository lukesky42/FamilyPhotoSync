using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Tests;

internal sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue { get; } = value;

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

internal sealed class TestEnvironment : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly string _root;
    private readonly bool _ownsRoot;
    private readonly List<IServiceScope> _scopes = [];

    private TestEnvironment(SqliteConnection connection, string root, bool ownsRoot, ServiceProvider provider)
    {
        _connection = connection;
        _root = root;
        _ownsRoot = ownsRoot;
        Provider = provider;
    }

    public ServiceProvider Provider { get; }

    public string NasRoot => _root;

    public IAssetStorageService Storage => Provider.GetRequiredService<IAssetStorageService>();

    public FamilyPhotoSyncDbContext CreateDbContext()
    {
        var scope = Provider.CreateScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
    }

    public static TestEnvironment Create(
        IMediaDateResolver? dateResolver = null,
        bool allowLocalPaths = true,
        string? nasRootOverride = null,
        DateFolderLayout layout = DateFolderLayout.Month)
    {
        var root = nasRootOverride ?? Path.Combine(Path.GetTempPath(), $"fps-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<FamilyPhotoSyncDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IActivityLog, ActivityLog>();
        services.AddSingleton(dateResolver ?? new MediaDateResolver(NullLogger<MediaDateResolver>.Instance));
        services.AddSingleton<IOptionsMonitor<AssetStorageOptions>>(
            new TestOptionsMonitor<AssetStorageOptions>(new AssetStorageOptions
            {
                AllowNonUncTargets = allowLocalPaths,
                DateFolderLayout = layout
            }));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAssetStorageService, AssetStorageService>();

        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            // Exercises the real migrations, so a broken migration fails the test suite.
            scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>().Database.Migrate();
        }

        return new TestEnvironment(connection, root, ownsRoot: nasRootOverride is null, provider);
    }

    public Stream Content(string text) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));

    public void Dispose()
    {
        foreach (var scope in _scopes)
        {
            scope.Dispose();
        }

        Provider.Dispose();
        _connection.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        if (!_ownsRoot)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup of the temp NAS folder.
        }
    }
}
