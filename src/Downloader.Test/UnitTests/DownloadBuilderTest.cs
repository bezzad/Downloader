using Downloader.Exceptions;

namespace Downloader.Test.UnitTests;

public class DownloadBuilderTest : BaseTestClass
{
    // arrange
    private string _url;
    private string _filename;
    private string _folder;
    private string _path;

    public DownloadBuilderTest(ITestOutputHelper output) : base(output)
    {
        // arrange
        _url = DummyFileHelper.GetFileUrl(DummyFileHelper.FileSize16Kb);
        _filename = Path.GetRandomFileName();
        _folder = Path.GetTempPath().TrimEnd('\\', '/');
        _path = Path.Combine(_folder, _filename);
    }

    [Fact]
    public void TestCorrect()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithFileLocation(_path)
            .Configure(config => {
                config.ParallelDownload = true;
            })
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestSetFolderAndName()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithDirectory(_folder)
            .WithFileName(_filename)
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestSetFolder()
    {
        // arrange
        string dir = Path.GetTempPath();

        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithDirectory(dir)
            .Build();

        // assert
        Assert.Equal(dir, download.Folder);
        Assert.Null(download.Filename);
    }

    [Fact]
    public void TestSetName()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithFileLocation(_path)
            .WithFileName(_filename)
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestWithUrlUri()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(new Uri(_url))
            .WithFileLocation(_path)
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestWithFileLocationUri()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithFileLocation(new Uri(_path))
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestWithFileLocationFileInfo()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithFileLocation(new FileInfo(_path))
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestWithFolderUri()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithFolder(new Uri(_folder))
            .WithFileName(_filename)
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestWithFolderDirectoryInfo()
    {
        // act
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .WithFolder(new DirectoryInfo(_folder))
            .WithFileName(_filename)
            .Build();

        // assert
        Assert.Equal(_folder, download.Folder);
        Assert.Equal(_filename, download.Filename);
    }

    [Fact]
    public void TestBuildWithPackageAndConfiguration()
    {
        // arrange
        DownloadPackage package = new() { Urls = [_url], IsSupportDownloadInRange = true };
        DownloadConfiguration config = new() { ChunkCount = 4 };

        // act
        IDownload download = DownloadBuilder.New().WithUrl(_url).Build(package, config);

        // assert
        Assert.NotNull(download);
        Assert.Equal(package, download.Package);
    }

    [Fact]
    public void TestUrlless()
    {
        // act
        Action act = () => DownloadBuilder.New().WithFileLocation(_path).Build();

        // assert
        Assert.ThrowsAny<ArgumentNullException>(act);
    }

    [Fact]
    public void TestPathless()
    {
        // act
        IDownload result = DownloadBuilder.New()
            .WithUrl(_url)
            .Build();

        // assert
        Assert.NotNull(result);
    }

    [Fact]
    public void TestEqualityIsStableAndBasedOnConstructionInputs()
    {
        // arrange
        IDownload first = DownloadBuilder.New().WithUrl(_url).WithFileLocation(_path).Build();
        IDownload same = DownloadBuilder.New().WithUrl(_url).WithFileLocation(_path).Build();
        IDownload different = DownloadBuilder.New().WithUrl(_url + "/other").WithFileLocation(_path).Build();

        // act
        int hashBeforeStart = first.GetHashCode();

        // assert — equal by construction inputs, and the hash code is stable (not tied to
        // mutable download progress) so the instance is safe to use as a dictionary key.
        Assert.Equal(same, first);
        Assert.Equal(same.GetHashCode(), first.GetHashCode());
        Assert.NotEqual(different, first);
        Assert.Equal(hashBeforeStart, first.GetHashCode());
    }

    [Fact]
    public void TestEqualityDoesNotThrowForPackageBuiltDownloadWithoutUrl()
    {
        // arrange — a package-based download has a null Url; equality must not throw.
        DownloadPackage package = new() { Urls = [_url], IsSupportDownloadInRange = true };
        IDownload download = DownloadBuilder.New().Build(package);

        // act & assert
        Assert.Equal(download, download);
        _ = download.GetHashCode(); // must not throw (NRE on null Url previously)
    }

    [Fact]
    public async Task TestPackageWhenNewUrl()
    {
        // arrange
        IDownload download = DownloadBuilder.New()
            .WithUrl(_url)
            .Build();

        // act
        DownloadPackage beforePackage = download.Package;
        await download.StartAsync();

        // assert
        Assert.NotNull(beforePackage);
        Assert.NotNull(download.Package);
        Assert.Equal(beforePackage, download.Package);
        Assert.True(beforePackage.IsSaveComplete);
    }

    [Fact]
    public async Task TestPackageWhenResume()
    {
        // arrange
        DownloadPackage package = new() {
            Urls = [_url],
            IsSupportDownloadInRange = true
        };
        IDownload download = DownloadBuilder.New().Build(package);
        DownloadPackage beforeStartPackage = download.Package;

        // act
        await download.StartAsync();

        // assert
        Assert.NotNull(beforeStartPackage);
        Assert.NotNull(download.Package);
        Assert.Equal(beforeStartPackage, download.Package);
        Assert.Equal(beforeStartPackage, package);
        Assert.True(package.IsSaveComplete);
    }

    [Fact]
    public async Task TestPauseAndResume()
    {
        // arrange
        int pauseCount = 0;
        // Allow at least ten progress callbacks even if each read fills the buffer.
        string url = DummyFileHelper.GetFileUrl(16L * new DownloadConfiguration().BufferBlockSize);
        IDownload downloader = DownloadBuilder.New()
            .WithUrl(url)
            .WithFileLocation(_path)
            .Build();

        downloader.ChunkDownloadProgressChanged += (_, _) => {
            if (pauseCount < 10)
            {
                downloader.Pause();
                pauseCount++;
                downloader.Resume();
            }
        };

        // act
        await downloader.StartAsync();

        // assert
        Assert.True(downloader.Package?.IsSaveComplete);
        Assert.Equal(10, pauseCount);
        Assert.True(File.Exists(_path));

        // clean up
        File.Delete(_path);
    }

    [Fact]
    public async Task TestOverwriteFileWithDownloadSameLocation()
    {
        // arrange
        string content = "THIS IS TEST CONTENT WHICH MUST BE OVERWRITE WITH THE DOWNLOADER";
        IDownload downloader = DownloadBuilder.New()
            .Configure(c => c.FileExistPolicy = FileExistPolicy.Delete)
            .WithUrl(_url)
            .WithFileLocation(_path)
            .Build();

        // act
        await File.WriteAllTextAsync(_path, content); // create file
        await downloader.StartAsync(); // overwrite file
        string file = await File.ReadAllTextAsync(_path);

        // assert
        Assert.True(downloader.Package?.IsSaveComplete);
        Assert.True(File.Exists(_path));
        Assert.False(file.StartsWith(content));
        Assert.Equal(DummyFileHelper.FileSize16Kb, Encoding.ASCII.GetByteCount(file));

        // clean up
        File.Delete(_path);
    }

    [Fact]
    public async Task TestOverwriteFileWithDownloadSameFileName()
    {
        // arrange
        string content = "THIS IS TEST CONTENT WHICH MUST BE OVERWRITE WITH THE DOWNLOADER";
        IDownload downloader = DownloadBuilder.New()
            .Configure(c => {
                c.DownloadFileExtension = "test";
                c.FileExistPolicy = FileExistPolicy.Delete;
            })
            .WithUrl(_url)
            .WithDirectory(_folder)
            .WithFileName(_filename)
            .Build();

        // act
        await File.WriteAllTextAsync(_path, content); // create file
        await downloader.StartAsync(); // overwrite file
        string file = await File.ReadAllTextAsync(_path);

        // assert
        Assert.True(downloader.Package?.IsSaveComplete);
        Assert.True(File.Exists(_path));
        Assert.False(file.StartsWith(content));
        Assert.Equal(DummyFileHelper.FileSize16Kb, Encoding.ASCII.GetByteCount(file));

        // clean up
        File.Delete(_path);
    }

    [Fact]
    public async Task ShouldThrowExceptionIfFileExist()
    {
        // arrange
        string content = "THIS IS TEST CONTENT WHICH SHOULD NOT BE OVERWRITE WITH THE DOWNLOADER";
        Exception exception = null;
        IDownload downloader = DownloadBuilder.New()
            .Configure(c => {
                c.FileExistPolicy = FileExistPolicy.Exception;
            })
            .WithUrl(_url)
            .WithFileLocation(_path)
            .Build();

        downloader.DownloadFileCompleted += (s, e) => {
            exception = e.Error;
        };

        // act
        await File.WriteAllTextAsync(_path, content); // create file
        await downloader.StartAsync();
        string file = await File.ReadAllTextAsync(_path);

        // assert
        Assert.IsType<FileExistException>(exception);
        Assert.True(File.Exists(_path));
        Assert.StartsWith(content, file);

        // clean up
        File.Delete(_path);
    }

    [Fact]
    public async Task ShouldCreateNewOneIfFileExist()
    {
        // arrange
        string content = "THIS IS TEST CONTENT WHICH SHOULD NOT BE OVERWRITE WITH THE DOWNLOADER";
        IDownload downloader = DownloadBuilder.New()
            .Configure(c => {
                c.FileExistPolicy = FileExistPolicy.Rename;
            })
            .WithUrl(_url)
            .WithFileLocation(_path)
            .Build();

        // act
        await File.WriteAllTextAsync(_path, content); // create file
        await downloader.StartAsync();
        string file = await File.ReadAllTextAsync(_path);

        // assert
        Assert.True(File.Exists(_path));
        Assert.True(File.Exists(downloader.Package.FileName));
        Assert.False(File.Exists(downloader.Package.DownloadingFileName));
        Assert.NotEqual(_path, downloader.Filename);
        Assert.Equal(content, file);
        Assert.True(downloader.Package?.IsSaveComplete);

        // clean up
        File.Delete(_path);
        File.Delete(downloader.Filename);
    }
}