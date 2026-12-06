/*
 * 檔案整體說明
 * 目的與定位：M2 第 4 步的合成 F4 工作帳與 LINE 逐格讀回，覆蓋兩個試用教會同 Channel 下的原宮格作業。
 * 主要流程：接收產品排入的版本化 payload，以原工作鍵檢查 scope、期限與重送內容。待兩案完成後，使用正式模板
 * 清冊、規劃器與 alias 衝突規則，將每格以 Channel、教會、原作業、角色鍵入合成供應商資料。
 * 使用邊界與維護：工作帳與宮格帳只活在單一案例，沒有 SQL、LINE、網路、憑證、佇列或背景工作。
 * 假排程的 JobKey 競爭以記憶體原子插入保護，讀回同一測試的全部宮格才進入下一步。模板只取已部署到測試輸出的
 * 編譯資產，不繪製圖片。此替身不代表真實 F4 worker、容量帳、LINE 上架或公開 alias。
 * 失敗與驗證：不同 payload 使用同鍵、工作越界、錯租戶 alias 或重播產生新列都應使測試失敗。
 */
using System.Collections.Concurrent;
using System.Text.Json;
using LineMessagingProcessor.RichMenus;
using Moq;
using SixLabors.Fonts;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using Xunit;
using static SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding.M2Step4ActivationTests;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>單一案例持有的合成工作和供應商資料。產品服務只經記錄用 IJobScheduler 對外。</summary>
internal sealed class M2Step4MenuLedger
{
    private readonly M2Step4SyntheticSdk sdk;
    private readonly ConcurrentDictionary<JobKey, RecordedJob> jobs = new();
    private readonly Dictionary<(Guid Channel, Guid Church, Guid Operation, MenuRole Role), MenuRow> menuRows = new();
    private readonly Mock<IJobScheduler> scheduler = new(MockBehavior.Strict);

    /// <summary>相同工作鍵重播只能沿用完整原 scope、時間與 payload，後到者不可覆蓋。</summary>
    internal M2Step4MenuLedger(M2Step4SyntheticSdk sdk)
    {
        this.sdk = sdk;
        scheduler.Setup(s => s.ScheduleAsync(It.IsAny<JobKey>(), It.IsAny<DateTimeOffset>(), It.IsAny<JobScope>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((JobKey key, DateTimeOffset at, JobScope scope, string payload, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var candidate = new RecordedJob(key, at, scope, payload);
                Assert.Equal(candidate, jobs.GetOrAdd(key, candidate));
                return Task.CompletedTask;
            });
    }

    /// <summary>供正式 MenuSetService 和 TrialExpiryJob 排入合成工作帳。</summary>
    internal IJobScheduler Scheduler => scheduler.Object;
    /// <summary>已入帳的唯一工作數。</summary>
    internal int JobCount => jobs.Count;

    /// <summary>依原 Account 的正式試用工作鍵讀回同一筆預約。</summary>
    internal RecordedJob ReadTrialJob(Guid account) =>
        jobs[new JobKey(Product, "trial-expiry", account.ToString("N"))];

    /// <summary>兩案排空後，從已保存的正式 F4 payload 規劃模板，再依原作業讀回合成 LINE 列。</summary>
    internal IReadOnlyList<MenuRow> DrainMenuJobs(CancellationToken ct)
    {
        var catalog = MenuTemplateCatalog.Load(Path.Combine(AppContext.BaseDirectory, "Menus", "Templates"));
        var composer = new MenuComposer(catalog,
            new RichMenuBrandRenderer(LoadTestFont()), "12345678", "abcdefgh");
        foreach (var job in jobs.Values.Where(job => job.Key.Name == MenuSetService.HandlerName))
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Product, job.Scope.Product);
            Assert.Equal(sdk.Organization, job.Scope.OrganizationId);
            var church = Assert.IsType<Guid>(job.Scope.TenantId);
            var payload = Assert.IsType<MenuSetJobPayload>(
                JsonSerializer.Deserialize<MenuSetJobPayload>(job.Payload, JsonSerializerOptions.Web));
            Assert.Equal(1, payload.Version);
            Assert.Equal("build", payload.Operation);
            Assert.Null(payload.ContactId);
            Assert.Null(payload.Role);
            var channel = Guid.ParseExact(payload.ChannelId, "N");
            var operation = Guid.ParseExact(payload.IdempotencyKey, "N");
            Assert.Equal(new JobKey(Product, MenuSetService.HandlerName, $"{channel:N}-build-{operation:N}"), job.Key);
            var code = sdk.RequireTrialCode(church, channel, operation);
            var brand = new MenuJobBrand(sdk.Organization, church, operation, new MenuJobChannel(channel, ChannelKey),
                code, "合成同名教會", "#2F5F4F", null, 1, MenuSubscriptionStatus.Trial);
            var candidate = composer.PlanChurchCandidate(brand, 7);
            MenuAliasNaming.EnsureAvailable(candidate, menuRows.Values
                .Where(item => item.ChannelId == channel && item.Alias is not null)
                .Select(item => new MenuAliasBinding(item.ChannelId, item.ChurchId, item.Alias!, item.ProviderId)));
            foreach (var entry in candidate.Entries)
            {
                var key = (channel, church, operation, entry.Role);
                if (menuRows.TryGetValue(key, out var saved))
                    Assert.Equal(entry.Alias, saved.Alias);
                else
                    menuRows.Add(key, new MenuRow(channel, church, operation, entry.Role, entry.Alias,
                        "synthetic-" + Guid.NewGuid().ToString("N")));
            }
        }
        return menuRows.Values.OrderBy(item => item.ChurchId).ThenBy(item => item.Role).ToArray();
    }

    /// <summary>只讀版控的既有測試字型，不依賴主機已安裝字型。不執行渲染。</summary>
    private static Font LoadTestFont()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "SpeechMessageProducts.ChurchReport", "wwwroot",
                "css", "devextreme", "fonts", "Roboto-700.ttf");
            if (File.Exists(path))
                return new FontCollection().Add(path, System.Globalization.CultureInfo.InvariantCulture).CreateFont(83);
        }
        throw new FileNotFoundException("The repository's RichMenu test font was not found.");
    }

    /// <summary>不帶憑證的排程純值，讀回需匹配原 scope、期限與命令。</summary>
    internal sealed record RecordedJob(JobKey Key, DateTimeOffset RunAt, JobScope Scope, string Payload);

    /// <summary>LINE 替身的一格讀回，保留原宮格作業和 Channel／教會，前三個角色沒有獨立 alias。</summary>
    internal sealed record MenuRow(Guid ChannelId, Guid ChurchId, Guid OperationId, MenuRole Role, string? Alias,
        string ProviderId);
}
