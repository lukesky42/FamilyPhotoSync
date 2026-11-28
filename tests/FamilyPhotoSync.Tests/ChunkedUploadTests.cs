using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FamilyPhotoSync.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyPhotoSync.Tests;

/// <summary>Writable archive root so uploads can actually be committed.</summary>
public sealed class WritableArchiveFactory : FamilyPhotoSyncAppFactory
{
    public WritableArchiveFactory()
        : base(requireAdminAuth: false, useLocalArchive: true)
    {
    }
}

/// <summary>
/// The Android client re-posts an upload as a chunked body when the provider reports a stale length
/// (`Content-Length` absent). That fallback only works if the server accepts a body without a length,
/// which is what these tests pin down.
/// </summary>
public sealed class ChunkedUploadTests : IClassFixture<WritableArchiveFactory>
{
    private readonly WritableArchiveFactory _factory;
    private readonly HttpClient _client;

    public ChunkedUploadTests(WritableArchiveFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Upload_accepts_a_chunked_body_without_a_content_length()
    {
        var (_, token) = await EnrollDeviceAsync("ChunkedPhone");
        var bytes = Encoding.UTF8.GetBytes(new string('x', 8192));
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/upload")
        {
            Content = new ByteArrayContent(bytes)
        };
        request.Headers.TransferEncodingChunked = true;
        request.Headers.Add("X-Device-Token", token);
        request.Headers.Add("X-File-Name", "chunked.jpg");
        request.Headers.Add("X-Sha256", sha);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("stored", payload.RootElement.GetProperty("status").GetString());
        var relativePath = payload.RootElement.GetProperty("relativePath").GetString()!;
        Assert.False(string.IsNullOrEmpty(relativePath));

        var stored = Path.Combine(_factory.ArchiveRoot!, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(stored), $"Expected the file at {stored}");
        Assert.Equal(bytes, await File.ReadAllBytesAsync(stored));
    }

    [Fact]
    public async Task Upload_rejects_a_chunked_body_whose_hash_does_not_match()
    {
        var (_, token) = await EnrollDeviceAsync("ChunkedHashPhone");
        var bytes = Encoding.UTF8.GetBytes(new string('y', 2048));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/upload")
        {
            Content = new ByteArrayContent(bytes)
        };
        request.Headers.TransferEncodingChunked = true;
        request.Headers.Add("X-Device-Token", token);
        request.Headers.Add("X-File-Name", "chunked-bad.jpg");
        request.Headers.Add("X-Sha256", new string('a', 64));

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    private async Task<(int DeviceId, string Token)> EnrollDeviceAsync(string name)
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync(name, "Test device", retentionDaysOverride: null);
        return (enrollment.DeviceId, enrollment.Token);
    }
}
