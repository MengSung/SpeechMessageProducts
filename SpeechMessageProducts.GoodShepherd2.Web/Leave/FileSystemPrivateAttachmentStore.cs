/*
 * 檔案整體說明
 *
 * 目的與定位：好牧人 2.0 提供差勤私有附件的本機儲存實作。主機只能指定已建立的本機私有目錄，
 * 且該目錄必須在內容根目錄與靜態根目錄之外。端點／權威來源先驗證教會、請假單、附件關聯及操作者。
 *
 * 主要功能與流程：受信任的三段 GUID 只映射同一私有目錄內的單一正式檔及一個暫存檔。上傳逐段計算
 * 真實位元組，在容量內完整寫入並關閉後，以同目錄不覆蓋移動發布。讀取只回傳已發布內容，刪除依完整鍵
 * 清理暫存及正式檔。取消或失敗清理本次取得的暫存；意外程序終止留下的確定鍵暫存由主機對帳或到期清理。
 *
 * 使用邊界與維護：私有根及路徑祖先由部署端維持本機權限，僅主機服務身分及受信任維運人員可改動路徑。
 * 每次 I/O 檢查祖先及既有資料的重新解析點，防止進入連結；依賴作業系統 ACL 保護檢查及開檔間的命名空間。
 * 主機負責請求逾時且不跨請求保留串流；上傳的輸入由呼叫者擁有，緩衝區由本次操作租用、清零並回收。
 * 開讀成功後由回應擁有串流，若途中的驗證或取消失敗，由儲存立即關閉。以合成暫存測試驗證隔離、連結
 * 阻擋、容量、取消清理及相同鍵重入，這個實作不建立網路連線、背景工作或依賴使用者 Session。
 */
using System.Buffers;
using SpeechMessageProducts.GoodShepherd.Core.Leave;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>依內容拒絕一筆上傳，讓 HTTP 可區分空附件或超限，並將真正的檔案故障保留在共用通知邊界。</summary>
internal sealed class PrivateAttachmentContentException : IOException
{
    /// <summary>由儲存層基於已讀長度建立固定訊息，訊息不含檔名、鍵或內容。</summary>
    internal PrivateAttachmentContentException(bool isTooLarge)
        : base(isTooLarge ? "The private attachment exceeds the byte limit." : "The private attachment is empty.")
    {
        IsTooLarge = isTooLarge;
    }

    /// <summary>為 true 表示超過位元組上限，否則為拒絕空附件。</summary>
    public bool IsTooLarge { get; }
}

/// <summary>以每個附件獨立檔案實作私有儲存，實例只保存已驗證的根目錄及固定容量上限。</summary>
internal sealed class FileSystemPrivateAttachmentStore : IPrivateAttachmentStore
{
    /// <summary>預設每筆正式內容最多五 MiB。端點的傳輸上限與此檔案上限各自守住其邊界。</summary>
    public const int DefaultMaximumBytes = 5 * 1024 * 1024;

    private const int CopyBufferBytes = 64 * 1024;
    private readonly string _root;
    private readonly int _maximumBytes;

    /// <summary>
    /// 驗證已部署的本機私有根與主機／靜態路徑不重疊。目錄須事先依部署身分配置存取權限，
    /// 本類別不根據要求自行初始化目錄或放寬 ACL。
    /// </summary>
    /// <param name="root">設定指定的絕對本機私有根目錄。</param>
    /// <param name="contentRoot">主機已設定的絕對內容根目錄。</param>
    /// <param name="webRoot">可空的實際絕對靜態根目錄，可能與內容根目錄分離。</param>
    /// <param name="maximumBytes">每筆上傳及後續讀回允許的最大位元組。</param>
    public FileSystemPrivateAttachmentStore(string root, string contentRoot, string? webRoot,
        int maximumBytes = DefaultMaximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        _root = NormalizeLocalDirectory(root, nameof(root));
        var content = NormalizeLocalDirectory(contentRoot, nameof(contentRoot));
        RejectOverlappingDirectory(_root, content);
        ValidateDirectoryAncestry(content, requireDirectory: true);
        if (!string.IsNullOrEmpty(webRoot))
        {
            var web = NormalizeLocalDirectory(webRoot, nameof(webRoot));
            RejectOverlappingDirectory(_root, web);
            ValidateDirectoryAncestry(web, requireDirectory: false);
        }

        _maximumBytes = maximumBytes;
        EnsurePrivateRoot();
    }

    /// <summary>
    /// 借用來源串流直到本次作業結束。以唯一的預留鍵建立暫存檔，限制實際讀入容量，關閉後才發布。
    /// 若同鍵已提交，或上一次提交狀態不明，檔案不可覆蓋；由權威參照確認後續處理。
    /// </summary>
    public async Task SaveAsync(LeaveAttachmentKey reservedKey, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(reservedKey);
        var stagedPath = path + ".pending";
        EnsurePrivateRoot();

        var ownsStagedFile = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                BufferSize = 1,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            await using (var staged = new FileStream(stagedPath, options))
            {
                ownsStagedFile = true;
                await CopyBoundedAsync(content, staged, cancellationToken).ConfigureAwait(false);
                await staged.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            EnsurePrivateRoot();
            if (!IsRegularFile(stagedPath))
                throw new IOException("The staged private attachment no longer exists.");

            _ = IsRegularFile(path);
            File.Move(stagedPath, path, overwrite: false);
        }
        catch (Exception failure)
        {
            if (ownsStagedFile)
            {
                try
                {
                    EnsurePrivateRoot();
                    DeleteRegularFile(stagedPath);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("Private attachment upload and staging cleanup failed.", failure, cleanupError);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// 只開啟完整鍵的正式檔，缺檔回空值，重新解析點或格式異常引發可診斷的 I/O 失敗。
    /// 確認內容有界且本次操作未取消後，將讀取串流交給呼叫者。
    /// </summary>
    public Task<Stream?> OpenReadAsync(LeaveAttachmentKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(key);
        EnsurePrivateRoot();
        if (!IsRegularFile(path))
            return Task.FromResult<Stream?>(null);

        FileStream input;
        try
        {
            input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException)
        {
            // 在通過檢查後由同鍵保留工作刪除，仍維持缺檔語意。
            return Task.FromResult<Stream?>(null);
        }

        var transferred = false;
        try
        {
            if (input.Length <= 0 || input.Length > _maximumBytes)
                throw new IOException("The stored private attachment has an invalid length.");

            EnsurePrivateRoot();
            if (!IsRegularFile(path))
                return Task.FromResult<Stream?>(null);

            cancellationToken.ThrowIfCancellationRequested();
            var result = Task.FromResult<Stream?>(input);
            transferred = true;
            return result;
        }
        finally
        {
            if (!transferred)
                input.Dispose();
        }
    }

    /// <summary>
    /// 清除同鍵可能因異常關機未提交的暫存及正式檔，檔案已不存在即視為成功。權威來源只可在確認
    /// 同鍵沒有有效上傳者後執行；保留期工作須先取得永久結案資料列的清理權。
    /// </summary>
    public Task DeleteAsync(LeaveAttachmentKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(key);
        EnsurePrivateRoot();
        DeleteRegularFile(path + ".pending");
        DeleteRegularFile(path);
        return Task.CompletedTask;
    }

    /// <summary>以至多 64 KiB 可重用暫存計算實際大小；讀到第一個超限位元組即停止，清零後歸還暫存。</summary>
    private async Task CopyBoundedAsync(Stream content, FileStream staged, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(CopyBufferBytes, _maximumBytes));
        try
        {
            var remaining = _maximumBytes;
            while (true)
            {
                var nextRead = remaining < buffer.Length ? remaining + 1 : buffer.Length;
                var count = await content.ReadAsync(buffer.AsMemory(0, nextRead), cancellationToken).ConfigureAwait(false);
                if (count == 0)
                    break;
                if (count > remaining)
                    throw new PrivateAttachmentContentException(isTooLarge: true);
                await staged.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                remaining -= count;
            }

            if (remaining == _maximumBytes)
                throw new PrivateAttachmentContentException(isTooLarge: false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>將完整 GUID 組合投影為單一路徑分量，不消費檔名、其他展示資料或任意子路徑。</summary>
    private string GetPath(LeaveAttachmentKey key)
    {
        if (!key.IsValid)
            throw new ArgumentException("A full private attachment identity is required.", nameof(key));

        return Path.Combine(_root, $"{key.TenantId:N}-{key.RequestId:N}-{key.AttachmentId:N}.bin");
    }

    /// <summary>重新檢查部署路徑；Unix 要求只有服務擁有者可讀寫通行，Windows 由佈建私有 ACL。</summary>
    private void EnsurePrivateRoot()
    {
        ValidateDirectoryAncestry(_root, requireDirectory: true);
        if (!OperatingSystem.IsWindows() &&
            (File.GetUnixFileMode(_root) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
            throw new IOException("The private attachment directory grants access beyond its owner.");
    }

    /// <summary>限制至完全限定的本機路徑，Windows 禁止 UNC 與裝置路徑別名。</summary>
    private static string NormalizeLocalDirectory(string path, string parameterName)
    {
        if (!Path.IsPathFullyQualified(path) || (OperatingSystem.IsWindows() &&
            path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).StartsWith(@"\\", StringComparison.Ordinal)))
            throw new ArgumentException("An absolute local directory is required.", parameterName);

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>驗證兩個路徑互非祖先或自身，避免私有檔由內容或靜態範圍暴露。</summary>
    private static void RejectOverlappingDirectory(string root, string publicDirectory)
    {
        if (IsSameOrUnder(root, publicDirectory) || IsSameOrUnder(publicDirectory, root))
            throw new ArgumentException("The private attachment directory overlaps a host directory.", nameof(root));
    }

    /// <summary>路徑比較使用平台原生的相對路徑規則，拒絕同一路徑或位於另一目錄下的情形。</summary>
    private static bool IsSameOrUnder(string path, string parent)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>
    /// 由檔案系統根逐段檢查目錄及重新解析點。未配置靜態檔時允許其尾段尚不存在，但現有祖先仍須完整驗證。
    /// </summary>
    private static void ValidateDirectoryAncestry(string directory, bool requireDirectory)
    {
        var pathRoot = Path.GetPathRoot(directory)!;
        if (!IsOrdinaryDirectory(pathRoot, requireDirectory))
            return;

        var componentStart = pathRoot.Length;
        while (componentStart < directory.Length)
        {
            var separator = directory.IndexOf(Path.DirectorySeparatorChar, componentStart);
            var componentEnd = separator < 0 ? directory.Length : separator;
            if (!IsOrdinaryDirectory(directory[..componentEnd], requireDirectory))
                return;

            componentStart = componentEnd + 1;
        }
    }

    /// <summary>確認目前前綴是實際目錄；允許靜態路徑未建立時，在首個缺少的分量停止。</summary>
    private static bool IsOrdinaryDirectory(string directory, bool requireDirectory)
    {
        try
        {
            if ((File.GetAttributes(directory) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("An attachment storage path contains an invalid directory entry.");

            return true;
        }
        catch (FileNotFoundException) when (!requireDirectory)
        {
            return false;
        }
        catch (DirectoryNotFoundException) when (!requireDirectory)
        {
            return false;
        }
    }

    /// <summary>區分缺檔與會穿越重新解析點的路徑；後者須明確拒絕並提供固定診斷。</summary>
    private static bool IsRegularFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("An attachment storage entry is not a regular file.");

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>僅刪除已檢查的同鍵普通檔，缺檔即成功。連結與目錄需交由維運檢查。</summary>
    private static void DeleteRegularFile(string path)
    {
        if (IsRegularFile(path))
            File.Delete(path);
    }
}
