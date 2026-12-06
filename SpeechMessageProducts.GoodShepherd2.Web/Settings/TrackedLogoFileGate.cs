/*
檔案整體說明
目的與定位：C-036 的檔案層互斥。線 B 追蹤發布與回收共用 F7 固定本機根下的教會級鎖。
主要功能與流程：經授權的固定產品與正式教會衍生唯一鎖名，以獨占檔案把手立即進入或拒絕。
鎖定檔留在只供維運的目錄，每個教會一份，避免移除後有另一程序開到不同文件。
使用邊界與維護：固定部署根及專用 ACL 為信任邊界，檢查目錄及檔案不得是重新解析點。
同一台主機上的發布及回收須使用相同根，先取得平台鎖再取得檔案鎖，持鎖完成權威讀回與檔案操作。
鎖把手唯一由該次呼叫持有，回呼排空後關閉；此型別不等待鎖、不開背景工作、不保留把手或快取。
不同教會以不同鎖名隔離。既有 F7 入口不使用此鎖，離線並行測試驗證拒絕、排空及可重取。
*/
using SpeechMessage.Assets;

namespace SpeechMessageProducts.GoodShepherd2.Web.Settings;

/// <summary>以 F7 單一部署根建立追蹤素材的教會級檔案互斥。服務本身只保存固定目錄。</summary>
internal sealed class TrackedLogoFileGate
{
    private readonly string _directory;

    /// <summary>只從 Host 已核准的 F7 本機設定取得根目錄，建構時不開啟磁碟資源。</summary>
    /// <param name="options">與 F7 檔案儲存器相同的受信任組態。</param>
    internal TrackedLogoFileGate(AssetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Path.IsPathFullyQualified(options.RootPath) || options.RootPath.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Logo 鎖須使用專用本機路徑。", nameof(options));
        _directory = Path.Combine(Path.GetFullPath(options.RootPath), ".gs2-logo-locks");
    }

    /// <summary>立即借入獨占把手，已有其他操作時以原始 I/O 錯誤拒絕。成功後由呼叫端唯一處置。</summary>
    /// <param name="scope">伺服器已授權的固定產品及教會。</param>
    /// <param name="ct">借入前檢查取消，沒有等待鎖或取消註冊。</param>
    /// <returns>只作互斥的檔案把手，內容不得寫入，也不能移除鎖檔。</returns>
    internal FileStream Acquire(AssetScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Product != GoodShepherd2Product.Name || scope.TenantId == Guid.Empty)
            throw new ArgumentException("Logo 鎖的產品或教會範圍無效。", nameof(scope));
        ct.ThrowIfCancellationRequested();
        VerifyDirectoryHierarchy(_directory);
        Directory.CreateDirectory(_directory);
        VerifyDirectoryHierarchy(_directory);

        var path = Path.Combine(_directory, scope.TenantId.ToString("N") + ".lock");
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Logo 鎖須為一般檔案。");
        }
        catch (FileNotFoundException)
        {
            // 尚未使用過的教會由下方原子開啟建立。受到相同部署 ACL 保護。
        }
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>逐層檢查本機既有祖先，未建立的目錄交給受信任的部署根建立。</summary>
    internal static void VerifyDirectoryHierarchy(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            try
            {
                var attributes = File.GetAttributes(directory.FullName);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
                    throw new IOException("Logo 鎖目錄邊界無效。");
            }
            catch (DirectoryNotFoundException) { }
            catch (FileNotFoundException) { }
        }
    }
}
