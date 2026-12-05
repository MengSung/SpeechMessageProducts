/*
 * 檔案整體說明
 * 目的與定位：G1-2 的 ReviewFlex_PushedToOperator 唯讀實機入口。以實際產品送出的首張審核卡為來源，
 * 從 goodshepherd20 讀回一筆已接受的 F5 紀錄，供手機 B 收件驗收對照。
 * 主要流程：借用本輪 D365／LINE 鎖，從受限交接取得固定測試 T00、平台、案件、審核版本及驗收起點。
 * 核對同案版本後以 F5 原事件鍵查唯一批次，驗證單一手機 B 摘要、已接受狀態及時間。本入口只讀，不建立或補推卡片。
 * 信任與隔離：只使用核定的測試組織與 T00。手機 B 的 LINE 識別來自 User Secrets，限本次記憶體計算摘要。
 * 讀回欄位不含卡片、憑證、姓名或電話。F5 接受表示 LINE 平台接受，手機是否看到仍由實機驗收另行記錄。
 * 資源與驗證：單次同步 SDK 租約有傳輸期限，呼叫前後檢查取消，歸還後再釋放容器、組態及鎖。
 * 離線合成資料會注入錯版、遺失回執或錯收件人，只能證明拒絕行為，不當作實機結果。
 */
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>用隔離的測試組織與原案件鍵讀回 G1-2 首張審核卡的 F5 平台接受證據。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-2")]
public sealed class ReviewFlexLiveTests(ITestOutputHelper output)
{
    /// <summary>驗同一核定測試案件及本輪手機 B 的 F5 回執。查無或錯配會失敗，不觸發任何傳送。</summary>
    [Fact]
    public async Task ReviewFlex_PushedToOperator()
    {
        var now = DateTime.UtcNow;
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("GS2_G1_2_REVIEW_APPLICATION"), "D", out var application) ||
            application == Guid.Empty ||
            !int.TryParse(Environment.GetEnvironmentVariable("GS2_G1_2_REVIEW_VERSION"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var version) || version <= 0 ||
            !DateTime.TryParseExact(Environment.GetEnvironmentVariable("GS2_G1_2_REVIEW_STARTED_UTC"),
                "yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start) || start > now)
            throw new InvalidOperationException("The G1-2 review receipt handoff is incomplete.");

        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        string locks = Path.Combine(common, "locks");
        using var d365Lock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-d365.lock"), "G1-2");
        using var lineLock = G1ApplicationLiveLock.Open(Path.Combine(locks, "test-env-line.lock"), "G1-2");
        var handoff = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.ThreeProducts.Handoff", reloadOnChange: false).Build();
        using var handoffOwner = (IDisposable)handoff;
        var web = new ConfigurationBuilder().AddUserSecrets("SpeechMessage.GoodShepherd2.Web", reloadOnChange: false).Build();
        using var webOwner = (IDisposable)web;
        string? channel = handoff["ThreeProducts:Line:T00:ChannelId"];
        string? phone = handoff["GoodShepherd2:Acceptance:G1_2:PhoneBLineUserId"];
        if (!WebhookOptions.IsValidChannelId(channel) ||
            channel == handoff["ThreeProducts:Line:T01:ChannelId"] || channel == handoff["ThreeProducts:Line:T02:ChannelId"] ||
            !PlatformReviewRecipients.ValidUserId(phone) ||
            !Guid.TryParseExact(web[VerificationHosting.PlatformAccountKey], "D", out var platform) || platform == Guid.Empty)
            throw new InvalidOperationException("The G1-2 platform or phone B test configuration is invalid.");

        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var receipt = new ReviewFlexReceipt(platform, channel!, application, version, phone!, start, now);
        try
        {
            var ok = GoodShepherd2SchedulingCrmLease.Execute(
                services.GetRequiredService<IDataverseConnectionManager>(), D365TenantApplicationAccountLookup.TestOrganizationId,
                service => receipt.ReadAccepted(service, deadline.Token), deadline.Token);
            Assert.True(ok, "G1-2 did not confirm one accepted F5 review batch for the coordinated case and phone B.");
        }
        catch (Exception exception) when (exception is not Xunit.Sdk.XunitException)
        {
            // SDK 錯誤本文可能含資料列內容。測試輸出僅保留固定步驟及例外型別。
            throw new InvalidOperationException("G1-2 review receipt readback failed (" + exception.GetType().Name + ").");
        }
        output.WriteLine("G1-2 goodshepherd20: one accepted initial review batch for the coordinated phone B.");
    }
}

/// <summary>固定驗收範圍。只保存本次的手機 B 摘要，不保存識別明碼或 SDK；範圍不得用於其他案件。</summary>
internal sealed class ReviewFlexReceipt(Guid platform, string channel, Guid application, int version, string phone,
    DateTime start, DateTime end)
{
    private const string Product = "GoodShepherd2";
    private const string Record = "new_sendrecord";
    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");
    private readonly string recipientHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { phone })));
    private readonly string correlation = FormattableString.Invariant($"platform:{application:N}:{InitialReviewNotification.OperationPrefix}{version}");

    /// <summary>只取同一案件與唯一批次的必要欄位。所有讀取都在當次租約，沒有等待或重送紀錄。</summary>
    internal bool ReadAccepted(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var @case = service.Retrieve("new_tenantapplication", application, new ColumnSet("new_product", "new_reviewversion"));
        ct.ThrowIfCancellationRequested();
        if (@case is not { LogicalName: "new_tenantapplication" } || @case.Id != application ||
            @case.GetAttributeValue<string>("new_product") != Product || @case.GetAttributeValue<int?>("new_reviewversion") != version)
            return false;

        string key = SendBatchKeys.Create(Product, channel, platform, correlation, 0);
        var query = new QueryExpression(Record)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_sendrecordid", "new_name", "new_product", "new_tenant", "new_channelkey",
                "new_correlationid", "new_batchkey", "new_batchindex", "new_batchcount", "new_category",
                "new_recipientcount", "new_messagecount", "new_retrykey", "new_recipienthash", "new_operationhash",
                "new_payloadhash", "new_sendernote", "new_result", "new_attempts", "new_errorcode", "new_senton")
        };
        query.Criteria.AddCondition("new_batchkey", ConditionOperator.Equal, key);
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return rows is { MoreRecords: false } && rows.Entities.Count == 1 && Matches(rows.Entities[0], key);
    }

    /// <summary>核對本輪 F5 單人首卡的批次、事件、收件摘要、已接受狀態及時間。缺資料一律不確認。</summary>
    private bool Matches(Entity row, string key) =>
        row.LogicalName == Record && row.Id != Guid.Empty && row.GetAttributeValue<Guid>("new_sendrecordid") == row.Id &&
        long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out long rowVersion) && rowVersion > 0 &&
        row.GetAttributeValue<string>("new_name") == key && row.GetAttributeValue<string>("new_batchkey") == key &&
        row.GetAttributeValue<string>("new_product") == Product &&
        row.GetAttributeValue<EntityReference>("new_tenant") is { LogicalName: "account" } tenant &&
        tenant.Id == platform && tenant.KeyAttributes.Count == 0 &&
        row.GetAttributeValue<string>("new_channelkey") == channel && row.GetAttributeValue<string>("new_correlationid") == correlation &&
        row.GetAttributeValue<int?>("new_batchindex") == 0 && row.GetAttributeValue<int?>("new_batchcount") == 1 &&
        row.GetAttributeValue<OptionSetValue>("new_category")?.Value == (int)MessageCategory.Transactional &&
        row.GetAttributeValue<int?>("new_recipientcount") == 1 && row.GetAttributeValue<int?>("new_messagecount") == 1 &&
        Guid.TryParseExact(row.GetAttributeValue<string>("new_retrykey"), "D", out var retry) && retry == SendBatchKeys.RetryKey(key) &&
        row.GetAttributeValue<string>("new_recipienthash") == recipientHash &&
        IsDigest(row.GetAttributeValue<string>("new_operationhash")) && IsDigest(row.GetAttributeValue<string>("new_payloadhash")) &&
        row.GetAttributeValue<string>("new_sendernote") is null or "sender-name-contains-line" &&
        row.GetAttributeValue<OptionSetValue>("new_result")?.Value == (int)SendRecordOutcome.Accepted &&
        row.GetAttributeValue<int?>("new_attempts") is >= 1 and <= 4 && row.GetAttributeValue<string>("new_errorcode") is null &&
        row.GetAttributeValue<DateTime?>("new_senton") is { } sent && sent.Kind != DateTimeKind.Local &&
        sent >= start && sent <= end;

    /// <summary>F5 的非機密完整小寫 SHA-256 形狀，不依賴原卡片內容重算。</summary>
    private static bool IsDigest(string? value) => value is { Length: 64 } && value.AsSpan().IndexOfAnyExcept(LowerHex) < 0;
}

/// <summary>合成 SDK 只允許已定界的案件及批次讀取；覆蓋舊版、錯收件人、未接受、舊回執與重複資料。</summary>
public sealed class ReviewFlexReceiptTests
{
    /// <summary>驗證同一案件和手機的本輪回執可確認，任一關聯或終態缺口均拒絕且零寫入。</summary>
    [Theory]
    [InlineData("accepted", true)]
    [InlineData("old-version", false)]
    [InlineData("other-phone", false)]
    [InlineData("uncertain", false)]
    [InlineData("old-receipt", false)]
    [InlineData("duplicate", false)]
    [InlineData("missing", false)]
    public void ReviewFlexReadback_RequiresOneCurrentAcceptedReceipt(string fault, bool accepted)
    {
        var platform = Guid.NewGuid();
        var application = Guid.NewGuid();
        const string channel = "1234";
        const string phone = "U0123456789abcdef0123456789abcdef";
        const int version = 2;
        var start = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var receipt = new ReviewFlexReceipt(platform, channel, application, version, phone, start, start.AddMinutes(1));
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Retrieve("new_tenantapplication", application, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_tenantapplication", application)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_reviewversion"] = fault == "old-version" ? version - 1 : version
            });
        string correlation = $"platform:{application:N}:onboarding-review:2";
        string key = SendBatchKeys.Create("GoodShepherd2", channel, platform, correlation, 0);
        var id = Guid.NewGuid();
        var row = new Entity("new_sendrecord", id)
        {
            RowVersion = "1",
            ["new_sendrecordid"] = id,
            ["new_name"] = key,
            ["new_product"] = "GoodShepherd2",
            ["new_tenant"] = new EntityReference("account", platform),
            ["new_channelkey"] = channel,
            ["new_correlationid"] = correlation,
            ["new_batchkey"] = key,
            ["new_batchindex"] = 0,
            ["new_batchcount"] = 1,
            ["new_category"] = new OptionSetValue((int)MessageCategory.Transactional),
            ["new_recipientcount"] = 1,
            ["new_messagecount"] = 1,
            ["new_retrykey"] = SendBatchKeys.RetryKey(key).ToString("D"),
            ["new_operationhash"] = new string('a', 64),
            ["new_payloadhash"] = new string('b', 64),
            ["new_recipienthash"] = fault == "other-phone" ? new string('d', 64) :
                Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { phone }))),
            ["new_result"] = new OptionSetValue((int)(fault == "uncertain" ? SendRecordOutcome.Uncertain : SendRecordOutcome.Accepted)),
            ["new_attempts"] = 1,
            ["new_senton"] = fault == "old-receipt" ? start.AddSeconds(-1) : start.AddSeconds(1)
        };
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) =>
        {
            Assert.Equal("new_sendrecord", query.EntityName);
            Assert.Equal(2, query.TopCount);
            Assert.False(query.ColumnSet.AllColumns);
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_batchkey", condition.AttributeName);
            Assert.Equal(key, Assert.Single(condition.Values));
            return fault == "missing" ? new EntityCollection() : new EntityCollection(fault == "duplicate" ? [row, row] : [row]);
        });

        Assert.Equal(accepted, receipt.ReadAccepted(sdk.Object, CancellationToken.None));
        sdk.Verify(service => service.Retrieve("new_tenantapplication", application, It.IsAny<ColumnSet>()), Times.Once);
        sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryExpression>()), fault == "old-version" ? Times.Never() : Times.Once());
        sdk.VerifyNoOtherCalls();
    }
}
