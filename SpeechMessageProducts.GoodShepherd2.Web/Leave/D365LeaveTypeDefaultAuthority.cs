/*
檔案整體說明
目的與定位：G3-4 的固定 GS-D8 v1／v2 暫定範本持久化 adapter，實作 `ILeaveTypeDefaultAuthority`，只在 goodshepherd20 測試組織使用。
主要功能與流程：每次初始化重新核對 `leave.configure` Tenant Update、當前 Contact 的有效同工資料、WhoAmI、測試教會旗標及
`new_leavetype` Published metadata／Active key。範本以 `(tenant, code, version)` 唯一鍵建立；既有同鍵列逐欄比對，
重播相同內容回讀原列，不同內容拒絕。`ExecuteTransactionRequest` 建立缺少的版本列，回覆遺失時改借新租約按原鍵唯讀恢復。
使用邊界與維護：只保存範本原有 provisional 規則；v2 數值與法律依據保持原始 JSON，不由本 adapter 解讀或作為額度，亦不推定生效狀態。options adapter 仍不提供未確認假別。
manager 與 AccessPolicy 由 Host 擁有。本類每個階段只借用單次同步租約，任何不確定提交的舊租約立即淘汰，再用新租約恢復；
不保存 SDK、權限、同工或教會狀態，無 cache、timer、背景工作或檔案資源。
失敗處理與驗證：缺少 Active key、欄位形狀、同工、F8 Tenant 權限或測試旗標即在 Create 前拒絕。合成 SDK 測試驗證
跨教會隔離、pending 規則保留、同鍵逐值恢復及未知提交回讀；這不代表 CR-A-012 欄鍵、附件、F9／F4 outbox 或 LiveGS2 已完成。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Leave;

/// <summary>只保存原規則範本；教會確認前不將任何列投影成可用假別。</summary>
/// <param name="Code">固定範本代碼。</param>
/// <param name="Version">固定範本版本。</param>
/// <param name="Name">固定範本名稱。</param>
/// <param name="EffectiveFrom">教會本地 DateOnly 生效候選日。</param>
/// <param name="RulesJson">來源中原樣解析並已驗證的規則 JSON。</param>
internal sealed record LeaveTypeTemplateRow(string Code, int Version, string Name, DateTime EffectiveFrom, string RulesJson);

/// <summary>表示原子建立可能已提交但 SDK 回覆遺失，只能以另一租約按原唯一鍵恢復。</summary>
internal sealed class LeaveTemplateCommitUnknownException(Exception inner)
    : InvalidOperationException("GS-D8 範本交易結果未知，必須依原鍵讀回。", inner);

/// <summary>以教會、代碼及版次的 Active key 保存 GS-D8 範本，並完整回讀原值。</summary>
/// <param name="manager">Host 唯一擁有的 Dataverse 連線管理器。</param>
/// <param name="access">既有即時 F8 權限入口。</param>
/// <param name="entryOptions">唯讀重驗當次 Contact 仍是教會有效同工。</param>
internal sealed class D365LeaveTypeDefaultAuthority(IDataverseConnectionManager manager,
    IAccessPolicy access, ILeaveEntryOptions entryOptions) : ILeaveTypeDefaultAuthority
{
    private const string EntityName = "new_leavetype";
    private const string TenantField = "new_tenantid";
    private const string CodeField = "new_code";
    private const string VersionField = "new_version";
    private const string NameField = "new_name";
    private const string RulesField = "new_rules";
    private const string EffectiveField = "new_effectivefrom";
    private const string KeyName = "new_ak_leavetype";
    private const string Feature = "leave.configure";
    private const int TestTenant = 100000001;
    private static readonly ColumnSet TemplateColumns = new(
        "new_leavetypeid", NameField, TenantField, CodeField, VersionField, RulesField, EffectiveField, "statecode");

    /// <summary>經 F8 與 F6 同工重驗後，原子保存或核對此教會的完整版本化範本清冊。</summary>
    /// <param name="actor">由已驗 F6 身分產生的當次教會及 Contact。</param>
    /// <param name="templates">固定 parser 產生的 bounded GS-D8 範本，不含呼叫端編輯內容。</param>
    /// <param name="cancellationToken">原 HTTP 取消訊號。同步 SDK 返回前完整等待並確定歸還租約。</param>
    public async Task EnsureInitializedAsync(LeaveActorScope actor, IReadOnlyList<LeaveTypeDefault> templates,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (actor.TenantId == Guid.Empty || actor.ContactId == Guid.Empty)
            throw new ArgumentException("A verified leave actor scope is required.", nameof(actor));
        ValidateTemplates(templates);

        var identity = new Actor(actor.ContactId, actor.TenantId, GoodShepherd2Product.Name);
        var decision = await access.AuthorizeAsync(identity, Feature, AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!decision.Allowed || decision.Scope != ScopeLevel.Tenant)
            throw new UnauthorizedAccessException("差勤假別範本初始化未獲教會級授權。");

        if (await entryOptions.ReadAsync(actor, cancellationToken).ConfigureAwait(false) is null)
            throw new UnauthorizedAccessException("差勤假別範本初始化者不是目前有效同工。");

        var expected = templates.Select(Map).ToArray();
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, D365TenantApplicationAccountLookup.TestOrganizationId,
                service => PersistWithinLease(service, actor.TenantId, expected, cancellationToken), cancellationToken);
        }
        catch (LeaveTemplateCommitUnknownException uncertain) when (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                bool recovered = GoodShepherd2SchedulingCrmLease.Execute(manager,
                    D365TenantApplicationAccountLookup.TestOrganizationId,
                    service => ReadAllMatch(service, actor.TenantId, expected, cancellationToken), cancellationToken);
                if (recovered) return;
            }
            catch (Exception readbackFailure) when (readbackFailure is not OperationCanceledException)
            {
                throw new AggregateException("差勤範本初始化結果未知，原鍵讀回亦失敗。", uncertain.InnerException!, readbackFailure);
            }
            ExceptionDispatchInfo.Capture(uncertain.InnerException!).Throw();
            throw;
        }
    }

    /// <summary>資料庫唯一鍵仲裁併發；只對不存在的鍵建立，整批由單一 D365 transaction 提交。</summary>
    private static bool PersistWithinLease(IOrganizationService service, Guid tenantId,
        LeaveTypeTemplateRow[] expected, CancellationToken ct)
    {
        VerifyOrganization(service, tenantId);
        VerifyTestTenant(service, tenantId, ct);
        RequirePublishedShape(service);
        var missing = new List<LeaveTypeTemplateRow>(expected.Length);
        foreach (var row in expected)
        {
            ct.ThrowIfCancellationRequested();
            var matches = Find(service, tenantId, row, ct);
            if (matches.Count > 1) throw new InvalidOperationException("差勤範本 Active key 回傳重複資料。");
            if (matches.Count == 0) missing.Add(row);
            else EnsureSame(matches[0], tenantId, row);
        }

        if (missing.Count == 0) return true;
        var requests = new OrganizationRequestCollection();
        foreach (var row in missing)
        {
            ct.ThrowIfCancellationRequested();
            requests.Add(new CreateRequest { Target = CreateEntity(tenantId, row) });
        }
        ct.ThrowIfCancellationRequested();
        try
        {
            _ = service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new LeaveTemplateCommitUnknownException(exception);
        }
        ct.ThrowIfCancellationRequested();
        return ReadAllMatch(service, tenantId, expected, ct);
    }

    /// <summary>確認交易成功或回覆遺失後，每一個原鍵均唯一且逐欄等於範本。</summary>
    private static bool ReadAllMatch(IOrganizationService service, Guid tenantId,
        LeaveTypeTemplateRow[] expected, CancellationToken ct)
    {
        VerifyOrganization(service, tenantId);
        VerifyTestTenant(service, tenantId, ct);
        RequirePublishedShape(service);
        foreach (var row in expected)
        {
            ct.ThrowIfCancellationRequested();
            var matches = Find(service, tenantId, row, ct);
            if (matches.Count != 1) return false;
            EnsureSame(matches[0], tenantId, row);
        }
        return true;
    }

    /// <summary>固定組織身份與帳戶測試旗標先於任何假別資料查詢或建立。</summary>
    private static void VerifyOrganization(IOrganizationService service, Guid tenantId)
    {
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse current ||
            current.Detail is not { UniqueName: "goodshepherd20" } detail ||
            detail.OrganizationId != D365TenantApplicationAccountLookup.TestOrganizationId || tenantId == Guid.Empty)
            throw new InvalidOperationException("GS-D8 假別初始化 Dataverse 組織不符固定測試組織。");
    }

    /// <summary>教會須是目前啟用的 GoodShepherd2 測試帳戶，呼叫端不得用其他教會覆寫。</summary>
    private static void VerifyTestTenant(IOrganizationService service, Guid tenantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", tenantId, new ColumnSet("new_product", "new_istesttenant", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (account.Id != tenantId || account.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != TestTenant ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new UnauthorizedAccessException("差勤假別範本只可寫入啟用的 GoodShepherd2 測試教會。");
    }

    /// <summary>Published shape 必須有 UserOwned、Audit、唯一 Active key 及精確欄位；不依賴未發布候選。</summary>
    private static void RequirePublishedShape(IOrganizationService service)
    {
        var metadata = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = EntityName,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) is RetrieveEntityResponse response ? response.EntityMetadata : null;
        if (metadata is null || metadata.LogicalName != EntityName || metadata.PrimaryIdAttribute != "new_leavetypeid" ||
            metadata.PrimaryNameAttribute != NameField || metadata.OwnershipType != OwnershipTypes.UserOwned ||
            metadata.IsAuditEnabled?.Value != true ||
            metadata.Keys?.Count(key => key?.LogicalName == KeyName &&
                key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active &&
                key.KeyAttributes?.SequenceEqual([TenantField, CodeField, VersionField], StringComparer.Ordinal) == true) != 1 ||
            !HasLookup(metadata, TenantField, "account", required: true) ||
            !HasString(metadata, NameField, 100, required: true) ||
            !HasString(metadata, CodeField, 30, required: true) ||
            !HasInteger(metadata, VersionField, required: true) ||
            !HasMemo(metadata, RulesField, 2000) || !HasDateOnly(metadata, EffectiveField))
            throw new InvalidOperationException("GS-D8 new_leavetype Published metadata 尚未符合版本化範本契約。");
    }

    /// <summary>以唯一 Active key 讀單一教會、代碼及版次的至多兩列。</summary>
    private static List<Entity> Find(IOrganizationService service, Guid tenantId, LeaveTypeTemplateRow row, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(EntityName)
        {
            ColumnSet = TemplateColumns,
            TopCount = 2,
            Criteria = { Conditions =
            {
                new ConditionExpression(TenantField, ConditionOperator.Equal, tenantId),
                new ConditionExpression(CodeField, ConditionOperator.Equal, row.Code),
                new ConditionExpression(VersionField, ConditionOperator.Equal, row.Version)
            } }
        };
        var rows = service.RetrieveMultiple(query).Entities.Take(2).ToList();
        ct.ThrowIfCancellationRequested();
        return rows;
    }

    /// <summary>同鍵既有資料必須精確保存原內容，不改寫歷史列或用最後寫入覆蓋教會資料。</summary>
    private static void EnsureSame(Entity row, Guid tenantId, LeaveTypeTemplateRow expected)
    {
        if (row.LogicalName != EntityName || row.Id == Guid.Empty ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: "account" } tenant || tenant.Id != tenantId ||
            row.GetAttributeValue<string>(CodeField) != expected.Code ||
            row.GetAttributeValue<int?>(VersionField) != expected.Version ||
            row.GetAttributeValue<string>(NameField) != expected.Name ||
            !string.Equals(row.GetAttributeValue<string>(RulesField), expected.RulesJson, StringComparison.Ordinal) ||
            row.GetAttributeValue<DateTime>(EffectiveField).Date != expected.EffectiveFrom.Date)
            throw new InvalidOperationException("差勤範本同鍵既有列內容不同，拒絕覆寫。");
    }

    /// <summary>建立新版本列時保存原始 provisional JSON；此資料不能單獨構成有效假別政策。</summary>
    private static Entity CreateEntity(Guid tenantId, LeaveTypeTemplateRow row) => new(EntityName, Guid.NewGuid())
    {
        [NameField] = row.Name,
        [TenantField] = new EntityReference("account", tenantId),
        [CodeField] = row.Code,
        [VersionField] = row.Version,
        [RulesField] = row.RulesJson,
        [EffectiveField] = DateTime.SpecifyKind(row.EffectiveFrom.Date, DateTimeKind.Unspecified)
    };

    /// <summary>固定 parser 產生範本須完整且一致；未驗證規則、重複代碼版次及非法長度都拒絕。</summary>
    private static void ValidateTemplates(IReadOnlyList<LeaveTypeDefault> templates)
    {
        if (templates is null || templates.Count is < 1 or > 64) throw new ArgumentException("GS-D8 範本數量不符。", nameof(templates));
        var keys = new HashSet<(string Code, int Version)>();
        foreach (var row in templates)
        {
            if (row is null || row.Rules.Status is not (LeaveTypeDefaultStatus.PendingChurchConfirmation or LeaveTypeDefaultStatus.Confirmed) ||
                row.Code is not { Length: > 0 and <= 30 } || row.Version <= 0 || row.Name is not { Length: > 0 and <= 100 } ||
                row.RulesJson is not { Length: > 0 and <= 2000 } || row.EffectiveFrom == default ||
                !keys.Add((row.Code, row.Version)))
                throw new ArgumentException("GS-D8 假別範本內容無效或同教會鍵重複。", nameof(templates));
            using var document = JsonDocument.Parse(row.RulesJson, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("GS-D8 假別範本規則狀態與來源不一致。", nameof(templates));
            var hasEntitlementMarker = root.TryGetProperty("entitlementValues", out var entitlementValues);
            var hasPendingEntitlementMarker = hasEntitlementMarker &&
                entitlementValues.ValueKind == JsonValueKind.String &&
                entitlementValues.GetString() == "pending-church-confirmation";
            if (root.GetProperty("status").GetString() != "provisional" ||
                !root.GetProperty("churchConfirmationRequired").GetBoolean() ||
                (!hasPendingEntitlementMarker && row.Version == 1) ||
                (hasEntitlementMarker && !hasPendingEntitlementMarker) ||
                row.Rules.Status != LeaveTypeDefaultStatus.PendingChurchConfirmation || !row.Rules.EmployeeOnly ||
                row.Rules.EligibilityField != "new_isemployee" || !row.Rules.EligibilityValue ||
                !row.Rules.ChurchConfirmationRequired || !row.Rules.EntitlementValuesPendingConfirmation ||
                !root.GetProperty("employeeOnly").GetBoolean() ||
                root.GetProperty("eligibilityField").GetString() != row.Rules.EligibilityField ||
                !root.GetProperty("eligibilityValue").GetBoolean() ||
                (row.Version > 1 && !root.TryGetProperty("legalBasis", out _)))
                throw new ArgumentException("GS-D8 假別範本規則狀態與來源不一致。", nameof(templates));
        }
    }

    /// <summary>複製 parser 所擁有的固定模板純值，避免將其他範圍或可變 SDK 狀態帶入交易。</summary>
    private static LeaveTypeTemplateRow Map(LeaveTypeDefault template) =>
        new(template.Code, template.Version, template.Name, template.EffectiveFrom, template.RulesJson);

    /// <summary>逐一核對 Lookup 目標與 RequiredLevel，缺少或重複欄位均視為未就緒。</summary>
    private static bool HasLookup(EntityMetadata metadata, string name, string target, bool required) =>
        metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is LookupAttributeMetadata lookup && lookup.Targets?.Contains(target, StringComparer.Ordinal) == true &&
            IsRequired(attribute, required)) == 1;

    /// <summary>驗證文字欄位長度與必填形狀。</summary>
    private static bool HasString(EntityMetadata metadata, string name, int length, bool required) =>
        metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is StringAttributeMetadata text && text.MaxLength == length && IsRequired(attribute, required)) == 1;

    /// <summary>驗證版本必須是整數而不是 BigInt 或字串。</summary>
    private static bool HasInteger(EntityMetadata metadata, string name, bool required) =>
        metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is IntegerAttributeMetadata && IsRequired(attribute, required)) == 1;

    /// <summary>驗證規則 JSON 儲存空間足以容納有界原文。</summary>
    private static bool HasMemo(EntityMetadata metadata, string name, int length) =>
        metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is MemoAttributeMetadata memo && memo.MaxLength == length && IsRequired(attribute, required: false)) == 1;

    /// <summary>生效日期必須是 DateOnly，而不是帶時區的時間點。</summary>
    private static bool HasDateOnly(EntityMetadata metadata, string name) =>
        metadata.Attributes?.Count(attribute => attribute?.LogicalName == name &&
            attribute is DateTimeAttributeMetadata date && date.Format == DateTimeFormat.DateOnly &&
            date.DateTimeBehavior?.Value == DateTimeBehavior.DateOnly && IsRequired(attribute, required: false)) == 1;

    /// <summary>必填欄只接受 ApplicationRequired／SystemRequired，選填欄只接受 None。</summary>
    private static bool IsRequired(AttributeMetadata attribute, bool required) => required
        ? attribute.RequiredLevel?.Value is AttributeRequiredLevel.ApplicationRequired or AttributeRequiredLevel.SystemRequired
        : attribute.RequiredLevel?.Value == AttributeRequiredLevel.None;
}
