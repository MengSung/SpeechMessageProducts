/*
 * 檔案整體說明
 *
 * 目的與定位：以獨占的合成暫存路徑驗證請假附件實體儲存的安全界線，全程不讀產品環境或真實附件。
 *
 * 主要功能與流程：確認三段識別隔離、同鍵不可覆蓋、執行中取消清理、容量上限及重新解析點拒絕。
 * 以外部測試檔證明讀取、上傳及刪除都不會越出附件根目錄；平行測試使用各自保留的合成附件。
 *
 * 使用邊界與維護：每個測試擁有一組唯一暫存路徑，串流與取消來源在測試返回前關閉，
 * 最後只移除 fixture 自建的資料夾。以明確的檔案存在性與內容作為成功和回收的判準。
 */
using System.Diagnostics;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>以真實本機暫存檔測試儲存行為，不取得主機身分或部署路徑。</summary>
public sealed class FileSystemPrivateAttachmentStoreTests : IDisposable
{
    private readonly string _basePath = Directory.CreateTempSubdirectory("gs2-leave-").FullName;

    /// <summary>本測試的私有、非靜態附件根目錄，使用 fixture 明確建立。</summary>
    private string Root => Path.Combine(_basePath, "private");

    /// <summary>本測試的合成內容根目錄，與私有目錄同階。</summary>
    private string Content => Path.Combine(_basePath, "host");

    /// <summary>使用相同附件 ID 變更租戶或請假單不能讀取。相同完整鍵不能覆蓋，刪除完整鍵則可重試。</summary>
    [Fact]
    public async Task Leave_AttachmentScopesAndAtomicNoOverwrite()
    {
        var store = CreateStore();
        var key = NewKey();
        await using var first = new MemoryStream([42]);
        await using var duplicate = new MemoryStream([99]);
        var ct = CancellationToken.None;

        await store.SaveAsync(key, first, ct);
        await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync(key, duplicate, ct));
        Assert.Null(await store.OpenReadAsync(key with { TenantId = Guid.NewGuid() }, ct));
        Assert.Null(await store.OpenReadAsync(key with { RequestId = Guid.NewGuid() }, ct));
        Assert.Single(Directory.GetFiles(Root));
        await using (var found = await store.OpenReadAsync(key, ct))
        {
            Assert.NotNull(found);
            Assert.Equal(42, found.ReadByte());
        }

        await store.DeleteAsync(key with { RequestId = Guid.NewGuid() }, ct);
        Assert.Single(Directory.GetFiles(Root));
        await store.DeleteAsync(key, ct);
        await store.DeleteAsync(key, ct);
        Assert.Empty(Directory.GetFiles(Root));
    }

    /// <summary>首個同鍵上傳只寫入部分內容時，讀取必須找不到附件，另一寫入者也不能取代占用。</summary>
    [Fact]
    public async Task Leave_AttachmentStagedBytesAreInvisibleAndSingleWriter()
    {
        var store = CreateStore();
        var key = NewKey();
        var ct = CancellationToken.None;
        await using var source = new PausingBody();
        await using var other = new MemoryStream([99]);
        var pending = store.SaveAsync(key, source, ct);

        try
        {
            Assert.Same(source.Staged, await Task.WhenAny(source.Staged, pending).WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Null(await store.OpenReadAsync(key, ct));
            await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync(key, other, ct));
        }
        finally
        {
            source.Release();
            await pending;
        }

        await using (var file = await store.OpenReadAsync(key, ct))
        {
            Assert.NotNull(file);
            Assert.Equal(42, file.ReadByte());
            Assert.Equal(-1, file.ReadByte());
        }

        await store.DeleteAsync(key, ct);
        Assert.Empty(Directory.GetFiles(Root));
    }

    /// <summary>注入超限本文及第二次讀取的取消，檢查借入本文仍存活且沒有殘留 staging 或可讀附件。</summary>
    [Fact]
    public async Task Leave_AttachmentUploadLimitsAndMidCopyCancelLeaveNoFiles()
    {
        var store = CreateStore(4);
        var key = NewKey();
        await using var empty = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        await using var tooLarge = new MemoryStream([1, 2, 3, 4, 5]);
        await using var canceled = new CancelAfterFirstRead(cancellation);

        var emptyFailure = await Assert.ThrowsAsync<PrivateAttachmentContentException>(
            () => store.SaveAsync(key, empty, CancellationToken.None));
        Assert.False(emptyFailure.IsTooLarge);
        var oversizeFailure = await Assert.ThrowsAsync<PrivateAttachmentContentException>(
            () => store.SaveAsync(key, tooLarge, CancellationToken.None));
        Assert.True(oversizeFailure.IsTooLarge);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(key, canceled, cancellation.Token));
        Assert.True(canceled.CanRead);
        Assert.Null(await store.OpenReadAsync(key, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(Root));
    }

    /// <summary>
    /// 同一份附件識別跨兩個教會反覆並發寫讀，每組請假單完成時只得到自己的內容。
    /// 所有嚴格容量上限的串流關閉後刪除同鍵，完整批次最後不得有正式或暫存檔殘留。
    /// </summary>
    [Fact]
    public async Task Leave_AttachmentConcurrentTenantIsolationAndDrain()
    {
        const int batchSize = 32;
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var store = CreateStore(4);
        var ct = CancellationToken.None;

        await Task.WhenAll(Enumerable.Range(0, batchSize).Select(async value =>
        {
            var keyA = NewKey() with { TenantId = tenantA };
            var keyB = keyA with { TenantId = tenantB };
            await Task.WhenAll(WriteReadAndDelete(keyA, (byte)value), WriteReadAndDelete(keyB, (byte)(value + batchSize)));
        }));

        Assert.Empty(Directory.GetFiles(Root));

        async Task WriteReadAndDelete(LeaveAttachmentKey key, byte value)
        {
            await using var source = new MemoryStream([value, 1, 2, 3]);
            await store.SaveAsync(key, source, ct);
            await using (var result = await store.OpenReadAsync(key, ct))
            {
                Assert.NotNull(result);
                Assert.Equal(value, result.ReadByte());
                Assert.Equal(4, result.Length);
            }

            await store.DeleteAsync(key, ct);
        }
    }

    /// <summary>阻止在內容根目錄、獨立靜態根目錄及重新解析指向的根目錄建立儲存。</summary>
    [Fact]
    public async Task Leave_AttachmentStoreRejectsPublicAndLinkedRoots()
    {
        CreateStore();
        var contentChild = Directory.CreateDirectory(Path.Combine(Content, "private")).FullName;
        var independentWebRoot = Directory.CreateDirectory(Path.Combine(_basePath, "public")).FullName;
        Assert.ThrowsAny<ArgumentException>(() => new FileSystemPrivateAttachmentStore(contentChild, Content, independentWebRoot));
        Assert.ThrowsAny<ArgumentException>(() => new FileSystemPrivateAttachmentStore(independentWebRoot, Content, independentWebRoot));

        var link = Path.Combine(_basePath, "linked");
        try
        {
            await CreateDirectoryLinkAsync(link, Root);
            Assert.ThrowsAny<IOException>(() => new FileSystemPrivateAttachmentStore(link, Content, independentWebRoot));
        }
        finally
        {
            RemoveDirectoryLink(link);
        }
    }

    /// <summary>附件名換成外部合成目標的重新解析點後，查詢與刪除均須拒絕且留下外部證據。</summary>
    [Fact]
    public async Task Leave_AttachmentStoreRejectsLinkedFile()
    {
        var store = CreateStore();
        var key = NewKey();
        var ct = CancellationToken.None;
        await using var source = new MemoryStream([42]);
        await store.SaveAsync(key, source, ct);
        var original = Assert.Single(Directory.GetFiles(Root));
        var outside = Directory.CreateDirectory(Path.Combine(_basePath, "outside")).FullName;
        var external = Path.Combine(outside, "synthetic.bin");
        await File.WriteAllBytesAsync(external, [99], ct);
        File.Delete(original);
        try
        {
            if (OperatingSystem.IsWindows())
                await CreateDirectoryLinkAsync(original, outside);
            else
                File.CreateSymbolicLink(original, external);

            await Assert.ThrowsAnyAsync<IOException>(async () =>
            {
                await using var unexpected = await store.OpenReadAsync(key, ct);
            });
            await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteAsync(key, ct));
            Assert.Equal(new byte[] { 99 }, await File.ReadAllBytesAsync(external, ct));
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                RemoveDirectoryLink(original);
            else
                File.Delete(original);
        }
    }

    /// <summary>
    /// Windows 使用不需符號連結特權的 junction，其他平台使用目錄符號連結。子程序只建立本測試所有
    /// 的目錄入口，輸出由 fixture 排空，逾時會終止並釋放，不修改作業系統的權限或設定。
    /// </summary>
    private static async Task CreateDirectoryLinkAsync(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, target })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Synthetic junction process did not start.");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }

                await Task.WhenAll(output, errors);
            }

            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
    }

    /// <summary>以非遞迴刪除釋放測試擁有的連結入口，Windows junction 必須先移除再刪除暫存資料樹。</summary>
    private static void RemoveDirectoryLink(string link)
    {
        if (Directory.Exists(link) && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0)
            Directory.Delete(link, recursive: false);
    }

    /// <summary>測試串流關閉後移除本 fixture 專用的樹，不觸及其父目錄或其他測試。</summary>
    public void Dispose() => Directory.Delete(_basePath, recursive: true);

    /// <summary>以同等於部署前置的私有資料夾建立儲存層，沒有設定或使用者狀態。</summary>
    private FileSystemPrivateAttachmentStore CreateStore(int maximumBytes = FileSystemPrivateAttachmentStore.DefaultMaximumBytes)
    {
        Directory.CreateDirectory(Content);
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Root);
        else
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new FileSystemPrivateAttachmentStore(Root, Content, Path.Combine(Content, "wwwroot"), maximumBytes);
    }

    /// <summary>建立三個相互獨立的合成鍵，模擬權威來源預留值。</summary>
    private static LeaveAttachmentKey NewKey() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    /// <summary>產生單一位元組並在產品消費後暫停，測試必須在 finally 釋放閘門並排空。</summary>
    private sealed class PausingBody : MemoryStream
    {
        private readonly TaskCompletionSource _staged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _first = true;

        /// <summary>測試等待此訊號，確認產品已將第一段內容寫入。</summary>
        internal Task Staged => _staged.Task;

        /// <summary>釋放上傳中的阻塞點，讓儲存可以完成提交及清理。</summary>
        internal void Release() => _release.TrySetResult();

        /// <summary>第一次立即傳回一位元組，後續等待測試釋放並回報資料讀畢。</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_first)
            {
                _first = false;
                buffer.Span[0] = 42;
                return 1;
            }

            _staged.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return 0;
        }
    }

    /// <summary>第一次產生一個位元組，第二次讀取要求取消，使故障落在已有部分寫入之後。</summary>
    private sealed class CancelAfterFirstRead(CancellationTokenSource owner) : MemoryStream
    {
        private bool _first = true;

        /// <summary>可決定性地回傳部分內容後取消，不轉移取消來源的所有權。</summary>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_first)
            {
                owner.Cancel();
                return ValueTask.FromCanceled<int>(cancellationToken);
            }

            _first = false;
            buffer.Span[0] = 42;
            return ValueTask.FromResult(1);
        }
    }
}
