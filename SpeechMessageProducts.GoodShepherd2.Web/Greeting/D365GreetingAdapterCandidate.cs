/*
檔案整體說明
目的與定位：G2-4 的 goodshepherd20 規劃來源，供 F4 依已驗證工作範圍與台北原定時點產生七日候選。
主要功能與流程：核對 Published Contact、年度與日額度結構，再由 WhoAmI 已驗租約核對測試教會和祝福設定，
只讀同教會啟用中的正式會友與教會開啟的日期欄位。以 .NET 主鍵順序分頁，缺件、異教會或重複一律拒絕整頁。
使用邊界與維護：只保存部署及借用的時鐘與 manager，單次規劃暫存至多 128000 個主鍵與 500 筆日期，
同步 SDK 返回即檢查取消，由共用 helper 處理故障與歸還租約。回傳唯讀純值頁，無跨次快取、計時器或背景工作。
個人偏好、同意、角色、綁定及 F5 原鍵仍需獨立重驗，授權與派送目前拒絕。年意圖及日額度由 D365GreetingCapStore 擁有。
合成測試核對組織範圍、分頁、取消與日期投影，實機結構及授權另驗。
*/
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Care;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Greeting;

/// <summary>固定 goodshepherd20 的唯讀 Greeting authority candidate；不持久化額度業務資料或呼叫 F5。</summary>
internal sealed class D365GreetingAdapterCandidate : IGreetingPlanAuthority, IGreetingAuthority,
    IGreetingDelivery
{
    private static readonly IReadOnlyList<string> RuntimeBlockers = Array.AsReadOnly(new[]
    {
        "正式祝福授權與 F5 同鍵交易尚未實作",
        "Contact 偏好、同意、角色／Channel 綁定及核定卡片權威尚未讀回",
        "F5 同鍵送出／對帳 owner 尚未就緒"
    });

    private readonly Func<CancellationToken, GreetingSchemaReadiness> readCapability;

    private readonly IDataverseConnectionManager? manager;
    private readonly IChurchClock? clock;

    /// <summary>以固定服務端組態建立唯一測試組織 adapter。</summary>
    /// <param name="manager">Host 擁有的 Dataverse manager，供唯讀結構與分頁 借用短期 lease。</param>
    /// <param name="deployment">啟動時固定的產品及組織設定。</param>
    /// <param name="clock">Host 借用的教會時鐘，負責將 UserLocal 日期轉為台北曆日。</param>
    public D365GreetingAdapterCandidate(IDataverseConnectionManager manager, SchedulingOptions deployment,
        IChurchClock clock)
        : this(CreateCapabilityReader(manager, deployment), ValidateDeployment(deployment))
    {
        this.manager = manager;
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>建立可注入合成 metadata gate 的測試實例，不連線 D365 或保留每次工作狀態。</summary>
    /// <param name="readCapability">只回傳已發布結構能力與固定 blocker 的唯讀合成 gate。</param>
    /// <param name="organizationId">必須等於固定 goodshepherd20 組織。</param>
    internal D365GreetingAdapterCandidate(Func<CancellationToken, GreetingSchemaReadiness> readCapability,
        Guid organizationId)
    {
        this.readCapability = readCapability ?? throw new ArgumentNullException(nameof(readCapability));
        if (organizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("祝福 adapter 僅允許固定 goodshepherd20 組織。");
        OrganizationId = organizationId;
    }

    /// <summary>固定部署組織，不能由 F4 payload 或 LIFF request 指定。</summary>
    internal Guid OrganizationId { get; }

    /// <summary>驗證固定組織與三組結構後才讀取測試教會設定，僅明確停用時回空，結構與授權分開驗證。</summary>
    Task<GreetingPlanPage?> IGreetingPlanAuthority.ReadPageAsync(GreetingScope scope,
        DateTimeOffset scheduledUtc, Guid afterContactId, int maximumRows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(scope);
        if (scheduledUtc.Offset != TimeSpan.Zero || maximumRows is < 1 or > 500)
            throw new ArgumentException("祝福規劃工作時點或分頁上限無效。", nameof(scheduledUtc));

        var readiness = readCapability(ct);
        ct.ThrowIfCancellationRequested();
        if (!readiness.ContactSchemaReady || !readiness.AnnualLogSchemaReady || !readiness.DailyCapSchemaReady ||
            manager is null || clock is null)
            throw new D365GreetingAdapterUnavailableException(nameof(IGreetingPlanAuthority.ReadPageAsync),
                readiness.Blockers.Concat(RuntimeBlockers));
        if (clock.ToChurchTime(scheduledUtc.UtcDateTime, GreetingPlanSchedule.Zone).TimeOfDay != TimeSpan.FromHours(3))
            throw new ArgumentException("祝福規劃須使用原定台北凌晨三點。", nameof(scheduledUtc));

        return Task.FromResult(GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            var policy = ReadPolicy(service, scope, ct);
            return policy is null ? null :
                ReadContacts(service, clock, scope, scheduledUtc, afterContactId, maximumRows, policy, ct);
        }, ct));
    }

    /// <summary>以 F4 的已驗教會重查啟用狀態、產品、測試旗標與設定唯一鍵，沿用管理端的版本化 JSON 契約。</summary>
    private static BlessingSettingsView? ReadPolicy(IOrganizationService service, GreetingScope scope, CancellationToken ct)
    {
        var church = service.Retrieve("account", scope.ChurchId,
            new ColumnSet("statecode", "new_product", "new_istenant", "new_istesttenant", "new_timezone"));
        ct.ThrowIfCancellationRequested();
        if (church is not { LogicalName: "account" } || church.Id != scope.ChurchId ||
            church.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            church.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            church.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            church.GetAttributeValue<string>("new_timezone") != GreetingPlanSchedule.Zone)
            throw new InvalidOperationException("祝福規劃教會的部署範圍無效。");
        var state = church.GetAttributeValue<OptionSetValue>("statecode")?.Value;
        if (state == 1) return null;
        if (state != 0) throw new InvalidOperationException("祝福規劃教會的狀態不明。");

        D365TenantSettingsStore.VerifyPublishedKey(service, D365TenantSettingsStore.EntityName,
            "new_ak_tenantsetting", "new_settingkey", requireConcurrency: false);
        ct.ThrowIfCancellationRequested();
        var row = D365TenantSettingsStore.ReadCurrent(service, scope.ChurchId, SettingKeys.Blessing);
        ct.ThrowIfCancellationRequested();
        if (row is null || row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("祝福設定缺少有效來源。");
        var policy = BlessingSettingsView.FromStored(D365TenantSettingsStore.ReadValue(
            row, scope.OrganizationId, scope.ChurchId, SettingKeys.Blessing));
        return policy.BirthdayPush || policy.AnniversaryPush ? policy : null;
    }

    /// <summary>在同次已驗租約內只讀當頁允許的日期。兩次查詢之間移轉、停用、缺列或重複均阻止發布。</summary>
    internal static GreetingPlanPage ReadContacts(IOrganizationService service, IChurchClock clock,
        GreetingScope scope, DateTimeOffset scheduledUtc, Guid after, int limit, BlessingSettingsView policy,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = ReadIndex(service, scope, policy, ct);
        var selected = ids.Where(id => id.CompareTo(after) > 0).Order().Take(limit + 1).ToArray();
        var sendAt = TimeOnly.ParseExact(policy.SendTime, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
        if (selected.Length == 0)
            return new GreetingPlanPage(scope, scheduledUtc, sendAt, Array.Empty<GreetingContact>(), false);

        var query = ContactQuery(scope, policy);
        query.TopCount = limit + 1;
        query.Criteria.AddCondition("contactid", ConditionOperator.In, selected.Take(limit).Cast<object>().ToArray());
        if (policy.BirthdayPush) query.ColumnSet.AddColumn("birthdate");
        if (policy.AnniversaryPush) query.ColumnSet.AddColumn("anniversary");
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != Math.Min(selected.Length, limit))
            throw InvalidPage();
        var contacts = new SortedDictionary<Guid, GreetingContact>();
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            var id = RequireContact(row, scope);
            var index = Array.BinarySearch(selected, id);
            if (index < 0 || index >= limit ||
                !contacts.TryAdd(id, new GreetingContact(scope, id,
                    policy.BirthdayPush ? ReadDate(row, "birthdate", clock) : null,
                    policy.AnniversaryPush ? ReadDate(row, "anniversary", clock) : null)))
                throw InvalidPage();
        }
        ct.ThrowIfCancellationRequested();
        return new GreetingPlanPage(scope, scheduledUtc, sendAt, Array.AsReadOnly(contacts.Values.ToArray()),
            selected.Length > limit);
    }

    /// <summary>
    /// SDK 主鍵排序與 Guid.CompareTo 的排序契約不同。每次沿 SDK cookie 取同教會有日期的身分索引，
    /// 以 F4 的 256 頁乘 500 筆為硬上限。分頁間重讀索引，避免在 scoped adapter 跨工作保存會友名單。
    /// </summary>
    private static HashSet<Guid> ReadIndex(IOrganizationService service, GreetingScope scope,
        BlessingSettingsView policy, CancellationToken ct)
    {
        var query = ContactQuery(scope, policy);
        query.AddOrder("contactid", OrderType.Ascending);
        var ids = new HashSet<Guid>();
        string? cookie = null;
        for (var page = 1; page <= 256; page++)
        {
            ct.ThrowIfCancellationRequested();
            query.PageInfo = new PagingInfo { Count = 5000, PageNumber = page, PagingCookie = cookie };
            var result = service.RetrieveMultiple(query);
            ct.ThrowIfCancellationRequested();
            if (result is null || result.Entities.Count > 5000) throw InvalidPage();
            foreach (var row in result.Entities)
            {
                ct.ThrowIfCancellationRequested();
                if (ids.Count >= 128000 || !ids.Add(RequireContact(row, scope))) throw InvalidPage();
            }
            if (!result.MoreRecords) return ids;
            if (result.Entities.Count == 0 || string.IsNullOrWhiteSpace(result.PagingCookie) ||
                cookie == result.PagingCookie) throw InvalidPage();
            cookie = result.PagingCookie;
        }
        throw InvalidPage();
    }

    /// <summary>索引與明細共用教會、啟用狀態與有效事件欄位篩選，避免移轉後仍讀回原會友資料。</summary>
    private static QueryExpression ContactQuery(GreetingScope scope, BlessingSettingsView policy)
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet("contactid", "parentcustomerid", "statecode")
        };
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, scope.ChurchId);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var dates = query.Criteria.AddFilter(LogicalOperator.Or);
        if (policy.BirthdayPush) dates.AddCondition("birthdate", ConditionOperator.NotNull);
        if (policy.AnniversaryPush) dates.AddCondition("anniversary", ConditionOperator.NotNull);
        return query;
    }

    /// <summary>兩次結果均須重驗實體主鍵、直接教會及有效狀態，拒絕同 GUID 的其他 Lookup 目標。</summary>
    private static Guid RequireContact(Entity row, GreetingScope scope)
    {
        if (row is not { LogicalName: "contact" } || row.Id == Guid.Empty ||
            row.GetAttributeValue<Guid>("contactid") != row.Id ||
            row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } parent ||
            parent.Id != scope.ChurchId || row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw InvalidPage();
        return row.Id;
    }

    /// <summary>沿本人資料的 UserLocal 契約處理 SDK UTC 與未知年，拒絕工作站 Local 值。</summary>
    private static DateTime? ReadDate(Entity row, string field, IChurchClock clock)
    {
        if (!row.Attributes.TryGetValue(field, out var raw) || raw is null) return null;
        if (raw is not DateTime value || value.Kind == DateTimeKind.Local) throw InvalidPage();
        if (value == default || value.Year == ContactAnniversaryRule.UnknownYear) return null;
        return clock.ToChurchTime(DateTime.SpecifyKind(value, DateTimeKind.Utc), GreetingPlanSchedule.Zone).Date;
    }

    /// <summary>固定診斷避免回顯正式主鍵、SDK 分頁憑證或日期原值。</summary>
    private static InvalidOperationException InvalidPage() => new("祝福規劃會友範圍或分頁不完整。");

    /// <summary>拒絕對單一候選產生授權投影；缺政策時不能把 unknown 變成未同意或查無。</summary>
    Task<GreetingAuthorization?> IGreetingAuthority.ReadAsync(GreetingScheduleCandidate candidate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateScope(candidate.Scope);
        if (candidate.ContactId == Guid.Empty || candidate.DateVersion == Guid.Empty ||
            candidate.Kind is not (GreetingEventKind.Birthday or GreetingEventKind.WeddingAnniversary) ||
            candidate.RunAtUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(candidate.BusinessKey) ||
            candidate.BusinessKey.Length > 64)
            throw new ArgumentException("祝福候選缺少正式識別或原排程範圍。", nameof(candidate));

        ThrowIfUnavailable(nameof(IGreetingAuthority.ReadAsync), ct);
        throw new InvalidOperationException("祝福授權目前沒有權威讀回結果。");
    }

    /// <summary>不送 LINE；送前政策、綁定與原 F5 claim 尚未有可重驗的部署 owner。</summary>
    Task<GreetingDeliveryOutcome> IGreetingDelivery.SendAuthorizedAsync(GreetingDeliveryCommand command,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateClaim(command.Claim);
        if (command.PolicyVersion <= 0 || command.Schedule.ContactId != command.Claim.Intent.ContactId ||
            command.Schedule.Scope != command.Claim.Intent.Scope || command.Schedule.Kind != command.Claim.Intent.Kind ||
            command.Schedule.OccurrenceDate.Year != command.Claim.Intent.Year)
            throw new ArgumentException("祝福 F5 指令與原年意圖不符。", nameof(command));

        ThrowIfUnavailable(nameof(IGreetingDelivery.SendAuthorizedAsync), ct);
        throw new InvalidOperationException("祝福 F5 原鍵派送 owner 尚未就緒。");
    }

    /// <summary>只可沿原年意圖查回 F5；本 adapter 不會以新鍵重送。</summary>
    Task<GreetingDeliveryOutcome> IGreetingDelivery.ReconcileAsync(GreetingClaim claim, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateClaim(claim);
        ThrowIfUnavailable(nameof(IGreetingDelivery.ReconcileAsync), ct);
        throw new InvalidOperationException("祝福 F5 原鍵目前沒有權威對帳 owner。");
    }

    /// <summary>查唯讀結構並合併固定執行期缺項；絕不將 capability 通過解讀成資料權限或資料存在。</summary>
    private void ThrowIfUnavailable(string operation, CancellationToken ct)
    {
        var readiness = readCapability(ct);
        ct.ThrowIfCancellationRequested();
        var blockers = readiness.Blockers.Concat(RuntimeBlockers).Distinct(StringComparer.Ordinal).ToArray();
        throw new D365GreetingAdapterUnavailableException(operation, blockers);
    }

    /// <summary>驗證固定組織與教會識別，不把 caller payload 當作組織權威。</summary>
    private void ValidateScope(GreetingScope scope)
    {
        if (scope.OrganizationId != OrganizationId || scope.ChurchId == Guid.Empty)
            throw new ArgumentException("祝福資料範圍不屬於固定組織或缺少教會。", nameof(scope));
    }

    /// <summary>驗證唯一年度業務鍵可確定導出，且年月範圍有效。</summary>
    private void ValidateIntent(GreetingIntent intent)
    {
        ValidateScope(intent.Scope);
        _ = intent.GetRetryKey();
    }

    /// <summary>驗證原 claim 的識別、年鍵與卡片欄位完整，拒絕重建或替換 claim。</summary>
    private void ValidateClaim(GreetingClaim claim)
    {
        ValidateIntent(claim.Intent);
        if (claim.ReservationId == Guid.Empty || claim.LocalDate.Kind != DateTimeKind.Unspecified ||
            claim.LocalDate.TimeOfDay != TimeSpan.Zero || claim.LocalDate.Year != claim.Intent.Year ||
            string.IsNullOrWhiteSpace(claim.CardCode) || claim.CardCode.Length > 50)
            throw new ArgumentException("祝福原 claim 欄位不完整。", nameof(claim));
    }

    /// <summary>建立每次唯讀 metadata gate 的 closure，不捕捉 request 狀態或 lease。</summary>
    private static Func<CancellationToken, GreetingSchemaReadiness> CreateCapabilityReader(
        IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        ArgumentNullException.ThrowIfNull(manager);
        var organizationId = ValidateDeployment(deployment);
        return ct => D365GreetingSchemaCapability.Read(manager, organizationId, ct);
    }

    /// <summary>只接受啟動時固定的 GoodShepherd2 goodshepherd20 測試部署。</summary>
    private static Guid ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name ||
            value.OrganizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("祝福 adapter 只能使用固定 goodshepherd20 部署。");
        return value.OrganizationId;
    }
}

/// <summary>Greeting D365 candidate 的固定 fail-closed 結果，不包含 Contact、claim 或 SDK 例外本文。</summary>
internal sealed class D365GreetingAdapterUnavailableException(string operation, IEnumerable<string> blockers)
    : InvalidOperationException($"Greeting D365 {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>固定介面操作名稱。</summary>
    internal string Operation { get; } = operation;

    /// <summary>不含個人識別與資料列內容的不可變阻斷清單。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}
