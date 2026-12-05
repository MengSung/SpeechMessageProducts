/*
 * 檔案整體說明
 * 目的與定位：補齊 G1-3 在 goodshepherd20 的雙教會配發讀回。由受控測試流程先完成並行啟用，
 * 並保留兩份 F12 清冊、零配發寫前基線，以及能與原意圖對應的同輪並行執行回執。
 * 主要流程：先核對本輪兩組獨立代碼、帳戶與原意圖和時間窗，借用 D365 鎖及具組織守門的短期 SDK 租約。
 * 對每間教會查正式測試帳戶、已確認原付款意圖，以及完整 F3 替代鍵對應的唯一配發結果，
 * 最後驗兩個不同名額各自回指其教會與產品 Channel。同一 Channel 可以承載不同教會的不同名額。
 * 使用邊界與維護：本項只讀取 D365，不能用現存付款列證明銀行幣別或呼叫重疊，不連銀行、不寫付款或名額。
 * 本次只保留純值與有限資料列，無跨案例快取或背景工作。同步 SDK 結束後才檢查取消並歸還租約，
 * 由測試釋放其組態、容器與唯讀鎖把手，真正的清理與鎖所有權由原 F12 測試輪次保留。
 * 合成測試驗錯關聯、舊列、重複、池滿及錯歸屬，實機結果只輸出固定訊息。
 */
using System.Globalization;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Channels;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>使用線 A 固定測試組織、原 F12 交接及 D365 實機鎖，讀回兩間教會各自的配發。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G1-3")]
public sealed class ActivationAllocationLiveTests(ITestOutputHelper output)
{
    /// <summary>
    /// 核對同輪兩筆已確認的付款意圖及不同名額。上游並行觸發、驗簽與幣別的授權證據由本輪受控操作另行留存。
    /// </summary>
    [Fact]
    public async Task Activation_TwoChurchesConcurrent_DistinctSlots()
    {
        DateTime end = DateTime.UtcNow;
        if (!DateTime.TryParseExact(Environment.GetEnvironmentVariable("GS2_G1_3_ALLOCATION_STARTED_UTC"),
                "yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime start))
            throw new InvalidOperationException("The coordinated G1-3 UTC start is missing.");

        var readback = new ActivationAllocationReadback(ReadFixture("A"), ReadFixture("B"), start, end);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        using var resourceLock = G1ApplicationLiveLock.Open(
            Path.Combine(common, "SpeechMessage", "locks", "test-env-d365.lock"), "G1-3");
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2").BuildServiceProvider();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        bool accepted;
        try
        {
            accepted = GoodShepherd2SchedulingCrmLease.Execute(
                services.GetRequiredService<IDataverseConnectionManager>(), D365TenantApplicationAccountLookup.TestOrganizationId,
                service => readback.Matches(service, deadline.Token), deadline.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // SDK 訊息可能含教會資料，失敗輸出只保留固定操作和例外型別。
            throw new InvalidOperationException("G1-3 allocation readback failed (" + exception.GetType().Name + ").");
        }
        Assert.True(accepted, "G1-3 did not confirm two different current slots for the coordinated payment intents.");
        output.WriteLine("G1-3 goodshepherd20: read back two current slots for two coordinated paid intents.");
    }

    /// <summary>只解析本輪原 F12 交接的標準正式主鍵與代碼，不把環境值回顯至輸出。</summary>
    private static ActivationAllocationFixture ReadFixture(string suffix)
    {
        string prefix = "GS2_G1_3_ALLOCATION_" + suffix + "_";
        string? code = Environment.GetEnvironmentVariable(prefix + "CODE");
        if (code is null ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable(prefix + "ACCOUNT"), "D", out Guid account) ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable(prefix + "INTENT"), "D", out Guid intent))
            throw new InvalidOperationException("A coordinated G1-3 F12 and payment intent handoff is required.");

        return new ActivationAllocationFixture(code, account, intent);
    }
}

/// <summary>保存本輪測試交接的純值，讀回時由 SDK 重驗各項身分與付款關聯。</summary>
/// <param name="Code">原 F12 清冊中的線 A 測試教會代碼。</param>
/// <param name="Account">清冊指定的正式教會主鍵。</param>
/// <param name="Intent">與同輪執行回執相符的原付款意圖主鍵。</param>
internal sealed record ActivationAllocationFixture(string Code, Guid Account, Guid Intent);

/// <summary>借用呼叫端已核對測試組織的 SDK，從兩份交接的正式識別與時間窗驗證 F3 成對結果。</summary>
internal sealed class ActivationAllocationReadback
{
    private const string Product = "GoodShepherd2";
    private const string AccountEntity = "account";
    private const string IntentEntity = "new_paymentintent";
    private const string RequestEntity = "new_slotrequest";
    private const string SlotEntity = "new_channelslot";
    private const string ChannelEntity = "new_linechannel";
    private readonly ActivationAllocationFixture first;
    private readonly ActivationAllocationFixture second;
    private readonly DateTime start;
    private readonly DateTime end;

    /// <summary>先拒絕重疊、空值或越界代碼及不合法的 UTC 區間，避免以舊帳戶資料作本輪替身。</summary>
    internal ActivationAllocationReadback(ActivationAllocationFixture first, ActivationAllocationFixture second,
        DateTime start, DateTime end)
    {
        if (!IsLineAFixture(first) || !IsLineAFixture(second) || first.Code == second.Code ||
            first.Account == second.Account || first.Intent == second.Intent ||
            start.Kind != DateTimeKind.Utc || end.Kind != DateTimeKind.Utc || start >= end)
            throw new InvalidOperationException("The G1-3 allocation handoff is invalid.");

        this.first = first;
        this.second = second;
        this.start = start;
        this.end = end;
    }

    /// <summary>只在兩筆獨立 F3 請求及不同正式名額均符合，且反向歸屬仍有效時交付成功。</summary>
    internal bool Matches(IOrganizationService sdk, CancellationToken ct)
    {
        var firstAllocation = ReadAllocation(sdk, first, ct);
        if (firstAllocation is null) return false;
        var secondAllocation = ReadAllocation(sdk, second, ct);
        return secondAllocation is not null && firstAllocation.RequestId != secondAllocation.RequestId &&
            firstAllocation.SlotId != secondAllocation.SlotId &&
            IsCurrent(sdk, first.Account, firstAllocation, ct) &&
            IsCurrent(sdk, second.Account, secondAllocation, ct);
    }

    /// <summary>以正式帳戶及原意圖查核本輪付款與 F3 唯一鍵，並重驗帳戶持有同一名額。</summary>
    private ActivationSlotResult? ReadAllocation(IOrganizationService sdk, ActivationAllocationFixture fixture,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = sdk.Retrieve(AccountEntity, fixture.Account,
            new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode", "new_channelslot"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: AccountEntity } || account.Id != fixture.Account ||
            account.GetAttributeValue<string>("new_tenantcode") != fixture.Code ||
            account.GetAttributeValue<string>("new_product") != Product || Choice(account, "statecode") != 0 ||
            Choice(account, "new_istenant") != 100000001 || Choice(account, "new_istesttenant") != 100000001 ||
            ReferenceId(account, "new_channelslot", SlotEntity) is not { } accountSlot)
            return null;

        var intent = sdk.Retrieve(IntentEntity, fixture.Intent,
            new ColumnSet("new_tenantid", "new_product", "new_purpose", "new_intentstatus", "new_merchantorderno", "createdon"));
        ct.ThrowIfCancellationRequested();
        if (intent is not { LogicalName: IntentEntity } || intent.Id != fixture.Intent ||
            ReferenceId(intent, "new_tenantid", AccountEntity) != fixture.Account ||
            intent.GetAttributeValue<string>("new_product") != Product ||
            Choice(intent, "new_purpose") != 100000000 || Choice(intent, "new_intentstatus") != 100000002 ||
            intent.GetAttributeValue<string>("new_merchantorderno") != fixture.Intent.ToString("N") ||
            !InRound(intent))
            return null;

        string correlation = fixture.Intent.ToString("D");
        var query = new QueryExpression(RequestEntity)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenant", "new_operation", "new_correlationid", "new_result", "new_slot", "new_channel", "createdon")
        };
        query.Criteria.AddCondition("new_tenant", ConditionOperator.Equal, fixture.Account);
        query.Criteria.AddCondition("new_operation", ConditionOperator.Equal, ActivationSlotRequest.Allocate);
        query.Criteria.AddCondition("new_correlationid", ConditionOperator.Equal, correlation);
        var requests = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (requests is not { MoreRecords: false } || requests.Entities.Count != 1 ||
            requests.Entities[0] is not { LogicalName: RequestEntity } request || request.Id == Guid.Empty ||
            ReferenceId(request, "new_tenant", AccountEntity) != fixture.Account ||
            Choice(request, "new_operation") != ActivationSlotRequest.Allocate ||
            request.GetAttributeValue<string>("new_correlationid") != correlation ||
            Choice(request, "new_result") != 100000000 || !InRound(request) ||
            ReferenceId(request, "new_slot", SlotEntity) != accountSlot ||
            ReferenceId(request, "new_channel", ChannelEntity) is not { } channel)
            return null;

        return new ActivationSlotResult(request.Id, accountSlot, channel);
    }

    /// <summary>重驗正式名額仍分配給原教會，Channel 屬同一產品的有效名額池。全程只取必要欄位。</summary>
    private static bool IsCurrent(IOrganizationService sdk, Guid account, ActivationSlotResult allocation, CancellationToken ct)
    {
        if (allocation.SlotId is not { } slotId || allocation.ChannelId is not { } channelId) return false;

        ct.ThrowIfCancellationRequested();
        var slot = sdk.Retrieve(SlotEntity, slotId, new ColumnSet("new_tenant", "new_channel", "new_slotstatus", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (slot is not { LogicalName: SlotEntity } || slot.Id != slotId || Choice(slot, "statecode") != 0 ||
            Choice(slot, "new_slotstatus") != (int)SlotStatus.Allocated ||
            ReferenceId(slot, "new_tenant", AccountEntity) != account ||
            ReferenceId(slot, "new_channel", ChannelEntity) != channelId)
            return false;

        var channel = sdk.Retrieve(ChannelEntity, channelId, new ColumnSet("new_product", "new_channeltype", "new_channelstatus", "statecode"));
        ct.ThrowIfCancellationRequested();
        return channel is { LogicalName: ChannelEntity } && channel.Id == channelId &&
            channel.GetAttributeValue<string>("new_product") == Product &&
            Choice(channel, "statecode") == 0 && Choice(channel, "new_channeltype") == 100000001 &&
            Choice(channel, "new_channelstatus") is (int)DirectoryChannelStatus.Operating or (int)DirectoryChannelStatus.Full;
    }

    /// <summary>SDK 可將 UTC 標為 Unspecified，拒絕本地時區、缺時間及本輪之前的舊資料。</summary>
    private bool InRound(Entity row) =>
        row.GetAttributeValue<DateTime?>("createdon") is { } created && created.Kind != DateTimeKind.Local &&
        created >= start && created <= end;

    /// <summary>只接受線 A 的 g101–g199 及兩筆非空正式主鍵，實際歸屬與旗標仍由帳戶讀回判定。</summary>
    private static bool IsLineAFixture(ActivationAllocationFixture fixture) =>
        fixture.Code is { Length: 4 } code && code.StartsWith("g1", StringComparison.Ordinal) &&
        char.IsAsciiDigit(code[2]) && char.IsAsciiDigit(code[3]) && code != "g100" &&
        fixture.Account != Guid.Empty && fixture.Intent != Guid.Empty;

    /// <summary>讀取明確的正式選項，缺欄不使用零值代替啟用狀態。</summary>
    private static int? Choice(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value;

    /// <summary>只接受實體、正式主鍵均正確且不帶替代鍵的 Lookup。</summary>
    private static Guid? ReferenceId(Entity row, string column, string logicalName) =>
        row.GetAttributeValue<EntityReference>(column) is { } reference &&
        reference.LogicalName == logicalName && reference.Id != Guid.Empty && reference.KeyAttributes.Count == 0
            ? reference.Id : null;
}
