/*
檔案整體說明
目的與定位：提供音訊科技 OA T00 專用的 A0 預設及 3a 審核通過 RichMenu，供共用 LineRichMenuProvisioningWorkflow 建立及指派。
主要功能與流程：每次 GetDefinitionsAsync 都建立獨立 RichMenu 候選，讀取受信任設定中的 SpeechMessage Login LIFF ID，將申請、費用、試用說明、常見問題及聯絡五個固定區域指向各自的同源 LIFF state；另依 C-044 提供 3a 固定啟用入口，兩個方案只帶顯示提示，遠端唯一預設仍為 A0。PNG 由本 Host WebRoot 固定路徑以新 stream 讀取。
信任與隔離：LIFF ID 只來自 Host 設定，不接受 request、Webhook event 或使用者輸入；Channel token 不參與 URL 組合。Catalog 不保存使用者、教會、申請、HttpContext 或 mutable 跨請求選單模型。
資源與失敗：每次圖片 factory 只開啟一個固定 WebRoot stream，所有權交由 provisioning workflow 並由該 workflow await using Dispose；缺少或格式不符的 LIFF ID、圖檔缺漏及讀取錯誤均 fail closed，不建立空圖或替代目的地。Catalog 不建立背景工作、cache、timer 或網路連線。
驗證方式：SpeechMessageOaA0RichMenuCatalogTests 檢查唯一預設 A0、A0 五個精確 URI action、3a 共用啟用入口、PNG 尺寸與 stream 生命週期；Webhook Kestrel 測試確認正式 T00 DI 可解析 catalog。離線測試不代表 LINE RichMenu 已建立或設為預設。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.RichMenus;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace SpeechMessageProducts.GoodShepherd2.Web.Webhooks.SpeechMessageOa;

/// <summary>建立 T00 的 A0 menu 定義，沒有建立或更新 LINE 遠端狀態的副作用。</summary>
internal sealed class SpeechMessageOaA0RichMenuCatalog(
    IConfiguration configuration,
    IWebHostEnvironment environment) : ILineRichMenuCatalog
{
    /// <summary>兩張宮格與核准通知共用的部署 LIFF ID 設定，呼叫端無法覆寫。</summary>
    internal const string LiffIdKey = "ThreeProducts:Line:SpeechMessageLogin:LiffId";
    private const string ImagePath = "liff/assets/a0.png";
    private const string ActivationImagePath = "liff/assets/3a.png";
    /// <summary>T00 已核准申請人的固定宮格鍵，不用案件或教會名稱組成。</summary>
    internal const string ActivationMenu = "3a";
    private static readonly (string Key, string Label, int X, int Y, int Width, int Height)[] Destinations =
    [
        ("apply", "申請好牧人", 70, 330, 1100, 625),
        ("pricing", "方案與費用", 1200, 330, 590, 625),
        ("trial-help", "試用說明", 1820, 330, 610, 625),
        ("faq", "常見問題", 70, 1000, 1135, 615),
        ("contact", "聯絡我們", 1245, 1000, 1185, 615)
    ];

    private static readonly (string Key, string Label, int X, int Y, int Width, int Height)[] ActivationDestinations =
    [
        ("trial-help/", "試用說明", 0, 0, 2500, 470),
        ("activate/?mode=trial", "免費試用", 20, 485, 1210, 570),
        ("activate/?mode=paid", "直接正式啟用", 1270, 485, 1210, 570),
        ("pricing/", "方案與費用", 20, 1100, 583, 560),
        ("trial-help/", "試用說明", 647, 1100, 583, 560),
        ("faq/", "常見問題", 1270, 1100, 583, 560),
        ("contact/", "聯絡我們", 1897, 1100, 583, 560)
    ];

    private readonly IConfiguration configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    private readonly IWebHostEnvironment environment = environment ?? throw new ArgumentNullException(nameof(environment));

    /// <summary>產生各自獨立的 A0 與 3a 定義快照；所有 mutable LINE model 與 image stream 均由本次呼叫建立。</summary>
    /// <param name="cancellationToken">供目錄及固定資產 stream 開啟使用的呼叫端取消權杖。</param>
    /// <returns>兩張固定宮格定義，其中只有 A0 設為預設；不包含任何申請人或教會資料。</returns>
    public Task<IReadOnlyList<LineRichMenuDefinition>> GetDefinitionsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var liffId = configuration[LiffIdKey];
        if (!IsValidLiffId(liffId))
            throw new InvalidOperationException("SpeechMessage Login LIFF ID is missing or invalid.");

        var image = environment.WebRootFileProvider.GetFileInfo(ImagePath);
        if (!image.Exists || image.IsDirectory)
            throw new FileNotFoundException("SpeechMessageOa A0 image asset is unavailable.");

        var areas = Destinations.Select(destination => new ActionArea
        {
            Bounds = new ImagemapArea(destination.X, destination.Y, destination.Width, destination.Height),
            Action = new UriTemplateAction(destination.Label,
                $"{LiffAppRoot(liffId!)}/{destination.Key}/")
        }).ToList();

        var definition = new LineRichMenuDefinition(
            "A0",
            "speechmessage-oa-a0",
            new RichMenu
            {
                Size = ImagemapSize.RichMenuLong,
                Selected = false,
                ChatBarText = "申請好牧人",
                Areas = areas
            },
            token => OpenImageAsync(environment.WebRootFileProvider.GetFileInfo(ImagePath), token))
        {
            IsDefault = true,
            Description = "音訊科技 OA 申請者預設選單，含申請、方案、試用說明、常見問題及聯絡入口。"
        };

        var activationImage = environment.WebRootFileProvider.GetFileInfo(ActivationImagePath);
        if (!activationImage.Exists || activationImage.IsDirectory)
            throw new FileNotFoundException("SpeechMessageOa 3a image asset is unavailable.");

        var activation = new LineRichMenuDefinition(ActivationMenu, "speechmessage-oa-3a", new RichMenu
        {
            Size = ImagemapSize.RichMenuLong,
            Selected = false,
            ChatBarText = "選擇啟用好牧人",
            Areas = ActivationDestinations.Select(destination => new ActionArea
            {
                Bounds = new ImagemapArea(destination.X, destination.Y, destination.Width, destination.Height),
                Action = new UriTemplateAction(destination.Label, $"{LiffAppRoot(liffId!)}/{destination.Key}")
            }).ToList()
        }, token => OpenImageAsync(environment.WebRootFileProvider.GetFileInfo(ActivationImagePath), token));

        IReadOnlyList<LineRichMenuDefinition> snapshot = Array.AsReadOnly([definition, activation]);
        return Task.FromResult(snapshot);
    }

    /// <summary>只接受有限 ASCII LIFF ID，阻止設定字串改寫 host、path、query 或 fragment。</summary>
    internal static bool IsValidLiffId(string? value) => value is { Length: >= 1 and <= 128 } &&
        value.All(character => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-');

    /// <summary>產生核准通知對應的 3a 連結。案件正式主鍵只供到站查找，後端重新驗證本人。</summary>
    internal static string ActivationLink(string? liffId, Guid applicationId)
    {
        if (!IsValidLiffId(liffId) || applicationId == Guid.Empty)
            throw new InvalidOperationException("SpeechMessage activation link is unavailable.");
        return $"{LiffAppRoot(liffId!)}/activate/?applicationId={applicationId:D}";
    }

    /// <summary>固定 LINE LIFF 起點，輸入只由已驗部署設定提供。</summary>
    private static string LiffAppRoot(string liffId) => $"https://liff.line.me/{Uri.EscapeDataString(liffId)}";

    /// <summary>每次開啟固定 WebRoot 資產的獨立唯讀 stream，不保存 stream 或呼叫端 token。</summary>
    private static Task<Stream> OpenImageAsync(IFileInfo image, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!image.Exists || image.IsDirectory)
            throw new FileNotFoundException("SpeechMessageOa A0 image asset is unavailable.");
        return Task.FromResult(image.CreateReadStream());
    }
}
