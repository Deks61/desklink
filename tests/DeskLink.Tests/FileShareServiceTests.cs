using System.Text;
using DeskLink.Core;
using Xunit;

namespace DeskLink.Tests;

public sealed class FileShareServiceTests : IDisposable
{
    private readonly string _root;
    private readonly FileShareService _service;

    public FileShareServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "desklink-files-tests-" + Guid.NewGuid().ToString("N"));
        _service = new FileShareService(() => _root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public async Task SaveListReadDelete_RoundTrip()
    {
        byte[] payload = Encoding.UTF8.GetBytes("hello desklink");
        await using var ms = new MemoryStream(payload);
        var saved = await _service.SaveFileAsync("notes.txt", ms, CancellationToken.None);

        Assert.Equal("notes.txt", saved.Name);
        Assert.Equal(payload.Length, saved.Size);

        var list = _service.ListFiles();
        Assert.Single(list);
        Assert.Equal("notes.txt", list[0].Name);

        await using (var rs = _service.OpenRead("notes.txt"))
        using (var reader = new StreamReader(rs, Encoding.UTF8))
        {
            Assert.Equal("hello desklink", await reader.ReadToEndAsync());
        }

        Assert.True(_service.DeleteFile("notes.txt"));
        Assert.False(_service.DeleteFile("notes.txt"));
        Assert.Empty(_service.ListFiles());
    }

    [Fact]
    public async Task SaveDuplicateName_CreatesUniqueSuffix()
    {
        await using var ms1 = new MemoryStream("one"u8.ToArray());
        await using var ms2 = new MemoryStream("two"u8.ToArray());
        var f1 = await _service.SaveFileAsync("photo.jpg", ms1, CancellationToken.None);
        var f2 = await _service.SaveFileAsync("photo.jpg", ms2, CancellationToken.None);

        Assert.Equal("photo.jpg", f1.Name);
        Assert.Equal("photo (1).jpg", f2.Name);
    }

    [Theory]
    [InlineData(@"..\secret.txt")]
    [InlineData("../secret.txt")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData("..")]
    public void ResolveSafePath_RejectsTraversalAndAbsolutePaths(string badName)
    {
        Assert.Throws<UnauthorizedAccessException>(() => _service.ResolveSafePath(badName));
    }
}
