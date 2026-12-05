/*
檔案整體說明
目的與定位：把 G1-4 首次建立或品牌換版的已授權品牌投影接到同教會整組宮格合成。借用 Host 的
F7 固定公開根與合成器，只讀同教會已發布 PNG。首次無 Logo 或 C-052 的主題色換版可用透明 PNG 合成，換版仍須有已提交設定版本。
主要功能與流程：先核對品牌、候選與前置權威帳，依固定部署及已確認的教會、檔名和摘要
重建素材路徑。開啟正規檔案，以有界緩衝讀回完整內容並驗 SHA-256。關閉檔案後，只用
同一份已驗證位元組依序合成，整組交由建置工作管理。
使用邊界與維護：網址只能核對來源，不用於網路連線或決定本機根。拒絕跨教會、異來源、
reparse point、超量及內容衝突；部署根的專用 ACL 仍是阻止本機替換競態的前提。讀取有
十秒合作期限，與呼叫端取消分流。檔案、計時器、取消註冊和原圖緩衝都由本次操作管理，
回傳前已釋放，中途故障由建置入口釋放已完成圖面。不持有租約、憑證、快取或背景工作。
*/
using System.Security.Cryptography;
using Line.Messaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SpeechMessage.Assets;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;

namespace SpeechMessageProducts.GoodShepherd2.Web.Menus;

/// <summary>在 F4 已持有 Channel 閘門後，以原作業同教會素材開啟七張候選。</summary>
/// <param name="assets">Host 已驗證的 F7 部署快照。</param>
/// <param name="composer">同一 Host 借用的固定範本合成器。</param>
internal sealed class MenuLogoJobPreparation(AssetOptions assets, MenuComposer composer)
{
    private const int MaximumLogoBytes = 300 * 1024;

    /// <summary>以權威訂閱狀態規劃首次或換版候選，再使用符合組織與帳戶範圍的已發布圖檔。</summary>
    /// <remarks>只有成功回傳的 session 接手新圖面。原圖由本方法借讀，所有 I/O 返回前不釋放。</remarks>
    internal async Task<MenuBuildSession> OpenAsync(MenuJobBrand brand, int perChurchLimit,
        IMenuBuildLedger ledger, ILineMessagingClient line,
        (Guid OperationId, IReadOnlyList<D365MenuSetRecord> Menus)? previous, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(brand);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(line);
        if (brand.OrganizationId == Guid.Empty || brand.OperationId == Guid.Empty || brand.SettingsVersion < 0 ||
            ((brand.Logo is not null || previous is not null) && brand.SettingsVersion == 0) ||
            (previous is { } prior && (prior.OperationId == Guid.Empty || prior.OperationId == brand.OperationId)))
            throw new InvalidOperationException("The menu logo does not match the authorized candidate.");

        var candidate = composer.PlanChurchCandidate(brand, perChurchLimit);
        ledger.VerifyChannel(ct);
        using var logo = brand.Logo is { } publishedLogo
            ? await ReadVerifiedLogoAsync(brand, publishedLogo, ct).ConfigureAwait(false)
            : await CreateNeutralLogoAsync(ct).ConfigureAwait(false);
        return await MenuBuildSession.OpenComposedAsync(candidate, (entry, token) =>
        {
            logo.Position = 0;
            return composer.ComposeForJobAsync(brand.OrganizationId, candidate.ChannelId, candidate.ChurchId,
                brand.OperationId, entry, brand.ChurchName, logo, brand.ThemeColor, token);
        }, ledger, line, ct, previous).ConfigureAwait(false);
    }

    /// <summary>產生只供本次合成的透明像素；成品不包含其他教會或產品的 Logo。</summary>
    private static async Task<MemoryStream> CreateNeutralLogoAsync(CancellationToken ct)
    {
        using var pixel = new Image<Rgba32>(1, 1);
        var stream = new MemoryStream();
        try
        {
            await pixel.SaveAsPngAsync(stream, ct).ConfigureAwait(false);
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>固定根內開啟一次，有限量讀取並驗證實際交給合成器的同一份內容。</summary>
    private async Task<MemoryStream> ReadVerifiedLogoAsync(MenuJobBrand brand, PublicAsset publishedLogo, CancellationToken ct)
    {
        _ = ChurchLogoRevision.FromPublished(brand.ChurchId, publishedLogo, brand.OperationId);
        var root = assets.RootPath;
        var publicBase = assets.PublicBaseUrl;
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal) ||
            !publicBase.IsAbsoluteUri || publicBase.Scheme != Uri.UriSchemeHttps || publicBase.AbsolutePath != "/assets/" ||
            publicBase.UserInfo.Length != 0 || publicBase.Query.Length != 0 || publicBase.Fragment.Length != 0)
            throw new InvalidOperationException("The menu logo deployment source is invalid.");

        var leaf = Path.GetFileName(publishedLogo.Url.AbsolutePath);
        var relative = $"{GoodShepherd2Product.Name}/{brand.ChurchId:N}/{leaf}";
        if (publishedLogo.Url.AbsoluteUri != new Uri(publicBase, relative).AbsoluteUri)
            throw new InvalidOperationException("The menu logo is outside the configured public asset source.");

        var filePath = Path.Combine(Path.GetFullPath(root), GoodShepherd2Product.Name, brand.ChurchId.ToString("N"), leaf);
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(filePath)!); directory is not null;
            directory = directory.Parent)
        {
            if ((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) !=
                FileAttributes.Directory)
                throw new IOException("The menu logo directory boundary is not regular.");
        }
        if ((File.GetAttributes(filePath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("The menu logo is not a regular file.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var fileLength = file.Length;
            if (fileLength is <= 0 or > MaximumLogoBytes)
                throw new InvalidDataException("The menu logo violates the F7 size limit.");
            // 多讀一個位元組，避免檔案長度在讀取過程增加時，只驗到符合原摘要的前段。
            var bytes = new byte[fileLength + 1];
            var length = await file.ReadAtLeastAsync(bytes, bytes.Length, false, deadline.Token)
                .ConfigureAwait(false);
            if (length != fileLength ||
                Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, length))) != publishedLogo.Sha256)
                throw new InvalidDataException("The menu logo content does not match the committed asset.");
            deadline.Token.ThrowIfCancellationRequested();
            return new MemoryStream(bytes, 0, length, writable: false, publiclyVisible: false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("The menu logo read exceeded its bounded deadline.");
        }
    }
}
