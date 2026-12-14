/*
 * 檔案整體說明
 *
 * 目的與定位：CX-034／CX-036 五個父 Action 的離線部署預檢。以固定 V2 傳輸清冊與獨立核准的
 * 執行繫結，交叉驗證同次 goodshepherd20 盤點，再產生只有 Custom API 父列、請求及回應的新增圖。
 * 主要功能與流程：先重播封存證據，再驗證正式組織、各類元件的完整零筆盤點、目前已發布選項、
 * 分離操作者與執行者，核准與讀回間一致的外掛、有效專用權限及父管線。一般預檢另要求逐動詞同交易回滾證據。
 * 首次註冊使用獨立時鐘讀回，限後續按正式主鍵取證，註冊器另驗核定清冊為空。回應的實體名稱依正式
 * 中繼資料使用 Custom API 回應表的 entitylogicalname 字串欄，並核對該欄可讀且可建立。
 * 使用邊界與維護：此類只比較資料形狀與關聯，不認證證據提供者。未來僅可信部署端可從獨立核准和權威
 * SDK／驗收帳填入純值，不能以 HTML、設定預設或由使用者指定的 JSON 填足。沒有權威來源、同名
 * 已占用或任何不一致都不得產圖。驗收測試的合成資料不表明環境可套用。
 * 生命週期與驗證：不建立 SDK 物件、執行者、角色、程序步驟、連線、快取或背景工作。輸出只含當次
 * 拆離的固定結構與既有 ID。將來的部署端仍須在核定鎖內、首寫前重快照並比對本案預檢。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>父 Action 的只新增圖驗證入口。只收已由可信部署端取得的權威證據及獨立核准。</summary>
internal static class F12ParentDeploymentPreflight
{
    /// <summary>預檢與首寫前重驗使用的七個固定元件範圍。從屬表須以父查詢的名稱定位。</summary>
    internal static IReadOnlyList<ScanScope> ComponentScopes { get; } = Array.AsReadOnly<ScanScope>(
    [
        new("sdkmessage", "name"),
        new("sdkmessagefilter", "name", "sdkmessage", "sdkmessageid"),
        new("sdkmessageprocessingstep", "name", "sdkmessage", "sdkmessageid"),
        new("workflow", "uniquename"),
        new("customapi", "uniquename"),
        new("customapirequestparameter", "uniquename", "customapi", "customapiid"),
        new("customapiresponseproperty", "uniquename", "customapi", "customapiid")
    ]);

    private static readonly (string Table, string Column, string Kind, string? LookupTarget)[] RequiredColumns =
    [
        ("customapi", "uniquename", "String", null), ("customapi", "name", "String", null),
        ("customapi", "bindingtype", "Picklist", null), ("customapi", "isfunction", "Boolean", null),
        ("customapi", "allowedcustomprocessingsteptype", "Picklist", null),
        ("customapi", "plugintypeid", "Lookup", "plugintype"),
        ("customapi", "executeprivilegename", "String", null),
        ("customapirequestparameter", "customapiid", "Lookup", "customapi"),
        ("customapirequestparameter", "uniquename", "String", null), ("customapirequestparameter", "name", "String", null),
        ("customapirequestparameter", "type", "Picklist", null), ("customapirequestparameter", "isoptional", "Boolean", null),
        ("customapiresponseproperty", "customapiid", "Lookup", "customapi"),
        ("customapiresponseproperty", "uniquename", "String", null), ("customapiresponseproperty", "name", "String", null),
        ("customapiresponseproperty", "type", "Picklist", null), ("customapiresponseproperty", "entitylogicalname", "String", null)
    ];

    private static readonly IReadOnlyDictionary<int, string> WireTypes = new Dictionary<int, string>
    {
        [0] = "Boolean", [1] = "DateTime", [5] = "EntityReference", [7] = "Integer", [10] = "String"
    };

    private static readonly OptionRequirement[] OptionRequirements =
    [
        new("customapi", "bindingtype", new Guid("38f545ec-c8cc-4e4c-9838-7637009f9514"),
            new Dictionary<int, string> { [0] = "Global" }),
        new("customapi", "allowedcustomprocessingsteptype", new Guid("527e12f1-8031-4339-b8bc-82521026c392"),
            new Dictionary<int, string> { [0] = "None" }),
        new("customapirequestparameter", "type", new Guid("b3b02164-22bd-4709-b0cb-45ea5ad3d922"), WireTypes, true),
        new("customapiresponseproperty", "type", new Guid("52c2e158-5208-499b-bd29-e27b800b55b5"), WireTypes, true)
    ];

    /// <summary>依組織服務取得的兩份正式識別、已核對版本及本次同鎖取證識別。</summary>
    internal sealed record Target(string Organization, Guid OrganizationId, Guid WhoAmIOrganizationId,
        Version ServerVersion, Guid ObservationId);

    /// <summary>固定的本表名稱，或從屬元件必須沿的正式父欄及父名稱。來源不接受呼叫者提供的查詢或路由。</summary>
    internal sealed record ScanScope(string Table, string NameField, string? ParentTable = null, string? ParentKey = null);

    /// <summary>每個類別按六個保留名稱獨立盤點，並由取證端確認分頁及關聯完整。</summary>
    internal sealed record Scan(string Table, bool Complete, IReadOnlyDictionary<string, int> Counts);

    /// <summary>從已發布且完整的 OptionSet 讀出正式欄位識別及選項數值與精確標籤。</summary>
    internal sealed record OptionSet(string Table, string Column, Guid MetadataId, bool PublishedComplete,
        IReadOnlyDictionary<int, string> Values);

    /// <summary>同一次取證確認正式欄位識別、讀／建旗標、型別與精確 lookup 目標。</summary>
    internal sealed record ComponentColumn(string Table, string Name, string Kind, string? LookupTarget,
        Guid MetadataId, bool Readable, bool Creatable);

    /// <summary>外掛類型及其套件識別由核准檔和正式查詢各自取得，不能以型別顯示名判斷。</summary>
    internal sealed record PluginIdentity(Guid TypeId, string TypeName, Guid AssemblyId, string AssemblySha256);

    /// <summary>F12 專用 ExecutePrivilege 的正式值。此投影只引用既有 privilege。</summary>
    internal sealed record PrivilegeIdentity(Guid Id, string Name);

    /// <summary>獨立核准的固定外掛、執行權限、有效主體及時計權威。ApprovalId 供歸屬驗證。</summary>
    internal sealed record ApprovedRuntime(Guid ApprovalId, Guid OrganizationId, PluginIdentity Plugin,
        PrivilegeIdentity Privilege, Guid ExecutorId, Guid OperatorId, Guid ClockAuthorityId);

    /// <summary>正式唯一可用的類型／套件讀回，及已驗證該類型走 V2 根同步主要操作入口。</summary>
    internal sealed record PluginReadback(Guid EvidenceId, Guid ObservationId, PluginIdentity Identity, bool UniqueEnabledMainOperation,
        string WireVersion, F12ParentActionDeployment.Pipeline Pipeline);

    /// <summary>核對實際角色、有效權限及允許／拒絕對照。未授權組須為不同主體。</summary>
    internal sealed record AccessReadback(Guid EvidenceId, Guid ObservationId, PrivilegeIdentity Privilege, Guid ExecutorId, Guid OperatorId,
        Guid DeniedPrincipalId, bool DedicatedNonAdmin, bool OperatorCanExecute, bool ExecutorHasRequiredAccess,
        bool DeniedPrincipalRejected);

    /// <summary>逐動詞經核准的交易資格證據。Create 須給相同父子 correlation，其他動詞留空。</summary>
    internal sealed record TransactionWitness(string Action, Guid CorrelationId, int Stage, int Mode, int Depth,
        bool HasParent, bool IsInTransaction, Guid? AccountCreateCorrelationId, bool AccountChildGuardVerified,
        bool RollbackReadbackUnchanged);

    /// <summary>同組織與同版外掛的具名驗收結果。獨立時計已驗，並以實際回滾後的新查詢確認。</summary>
    internal sealed record TransactionReadback(Guid EvidenceId, Guid ApprovalId, Guid OrganizationId,
        Version ServerVersion, PluginIdentity Plugin, PrivilegeIdentity Privilege, Guid ExecutorId, Guid OperatorId,
        Guid ClockAuthorityId, bool IndependentClockVerified, IReadOnlyList<TransactionWitness> Witnesses);

    /// <summary>可信部署端一次性提交的純值投影。欄位取證涵蓋實際寫入必需欄及回應的 entitylogicalname 字串欄。</summary>
    internal abstract record Inventory(Target Target, IReadOnlyList<Scan> Components, IReadOnlyList<OptionSet> Options,
        IReadOnlyList<ComponentColumn> Columns, PluginReadback Plugin, AccessReadback Access);

    /// <summary>完整預檢包含五個父動詞的交易資格；缺任一動詞或回滾證據皆拒絕。</summary>
    internal sealed record Observation(Target Target, IReadOnlyList<Scan> Components, IReadOnlyList<OptionSet> Options,
        IReadOnlyList<ComponentColumn> Columns, PluginReadback Plugin, AccessReadback Access,
        TransactionReadback Transactions) : Inventory(Target, Components, Options, Columns, Plugin, Access);

    /// <summary>同一次盤點由獨立時計提供的核驗，本機時間及呼叫參數都不能替代。</summary>
    internal sealed record ClockReadback(Guid EvidenceId, Guid ObservationId, Guid AuthorityId, bool IndependentClockVerified);

    /// <summary>首次占名的限定資料。未建立的父主鍵只能在完整圖讀回後用於取證。</summary>
    internal sealed record FirstRegistration(Target Target, IReadOnlyList<Scan> Components, IReadOnlyList<OptionSet> Options,
        IReadOnlyList<ComponentColumn> Columns, PluginReadback Plugin, AccessReadback Access,
        ClockReadback Clock) : Inventory(Target, Components, Options, Columns, Plugin, Access);

    /// <summary>以父唯一名稱作尚未建立的相依鍵。字段保留 V2 執行期語意，只有請求支援 SDK 的必填值。</summary>
    internal sealed record Child(string Table, string ParentUniqueName, F12ParentWireV2Deployment.Field Field,
        bool? IsOptional);

    /// <summary>先新增無繫結父列，再按原名新增其參數及回應。沒有修改、額外 step 或任意處理器。</summary>
    internal sealed record Parent(string Table, string UniqueName, int BindingType, bool IsFunction,
        int AllowedCustomProcessingStepType, Guid PluginTypeId, string ExecutePrivilegeName,
        IReadOnlyList<Child> Children);

    /// <summary>純新增圖及來源繫結。執行時仍須核定並於鎖內再次驗證；此檔不提供執行入口。</summary>
    internal sealed record Plan(Target Target, Guid ApprovalId, string WireVersion, string WireEvidenceSha256,
        IReadOnlyList<Parent> Parents);

    private sealed record OptionRequirement(string Table, string Column, Guid MetadataId,
        IReadOnlyDictionary<int, string> RequiredValues, bool ForbidNativeGuid = false);

    /// <summary>封存 V2 來源、獨立核准與目前所有必要證據一致才交付完整新增圖。失敗不交付部分欄位。</summary>
    internal static Plan Build(ReadOnlyMemory<byte> wireEvidence, ApprovedRuntime? approval, Observation? observed)
        => BuildCore(wireEvidence, approval, observed);

    /// <summary>受限首次占名沿用所有可在註冊前核對的證據，產出的圖只交由註冊器進行回滾取證準備。</summary>
    internal static Plan BuildForQualification(ReadOnlyMemory<byte> wireEvidence, ApprovedRuntime approval, FirstRegistration initial)
        => BuildCore(wireEvidence, approval, initial);

    /// <summary>公開入口各自固定證據型別，禁止用空回滾清單將一般預檢降為首次占名。</summary>
    private static Plan BuildCore(ReadOnlyMemory<byte> wireEvidence, ApprovedRuntime? approval, Inventory? observed)
    {
        var wire = F12ParentWireV2Deployment.Replay(wireEvidence);
        if (approval is null || observed?.Target is not { } target ||
            target.Organization != wire.Organization || target.OrganizationId != wire.OrganizationId ||
            target.WhoAmIOrganizationId != target.OrganizationId || target.ObservationId == Guid.Empty ||
            target.ServerVersion is not { Major: 9, Minor: 1, Build: >= 0, Revision: >= 0 } ||
            approval.OrganizationId != target.OrganizationId)
            throw Invalid("target identity");

        RequireUnoccupied(observed.Components, target);
        RequireColumns(observed.Columns);
        RequireOptions(observed.Options, observed.Columns);
        RequireRuntime(approval, observed, wire);

        var parents = wire.Actions.Select(action => new Parent("customapi", action.Name, wire.BindingType,
            wire.IsFunction, wire.AllowedCustomProcessingStepType, approval.Plugin.TypeId, approval.Privilege.Name,
            Array.AsReadOnly<Child>(
            [
                .. action.Request.Select(field => new Child("customapirequestparameter", action.Name, field, false)),
                .. action.Response.Select(field => new Child("customapiresponseproperty", action.Name, field, null))
            ]))).ToArray();
        return new(target, approval.ApprovalId, wire.WireVersion, wire.SourceSha256, Array.AsReadOnly(parents));
    }

    /// <summary>六個保留名稱在每種元件皆要有明確零筆；與既有範圍驗證共用名稱、組織及數量不變條件。</summary>
    private static void RequireUnoccupied(IReadOnlyList<Scan>? scans, Target target)
    {
        if (scans is null || scans.Count != ComponentScopes.Count || scans.Any(scan => scan is null) ||
            !scans.Select(scan => scan.Table).Order(StringComparer.Ordinal)
                .SequenceEqual(ComponentScopes.Select(scope => scope.Table).Order(StringComparer.Ordinal)))
            throw Invalid("component scope");
        foreach (var scan in scans)
            F12ParentActionDeployment.ValidateUnoccupiedScope(new(target.Organization, target.OrganizationId,
                scan.Counts, scan.Complete, Array.Empty<string>()));
    }

    /// <summary>每個實際投影用欄位必須已證可讀可建。EntityReference 的業務目標另由固定清冊給定。</summary>
    private static void RequireColumns(IReadOnlyList<ComponentColumn>? columns)
    {
        if (columns is null || columns.Count != RequiredColumns.Length ||
            columns.Any(column => column is not { Readable: true, Creatable: true } || column.MetadataId == Guid.Empty) ||
            columns.Select(column => column.MetadataId).Distinct().Count() != RequiredColumns.Length)
            throw Invalid("component metadata");

        var actual = columns.Select(column => (column.Table, column.Name, column.Kind, column.LookupTarget)).ToHashSet();
        if (actual.Count != RequiredColumns.Length || !RequiredColumns.All(actual.Contains))
            throw Invalid("component metadata");
    }

    /// <summary>每欄同一正式主鍵及已發布選項值須實際存在，GUID 代碼 12 仍缺席。其餘未用選項不進圖。</summary>
    private static void RequireOptions(IReadOnlyList<OptionSet>? options, IReadOnlyList<ComponentColumn> columns)
    {
        if (options is null || options.Count != OptionRequirements.Length || options.Any(option => option is null))
            throw Invalid("option metadata");
        foreach (var required in OptionRequirements)
        {
            var matches = options.Where(item => item.Table == required.Table && item.Column == required.Column).Take(2).ToArray();
            if (matches is not [{ PublishedComplete: true } option] || option.MetadataId != required.MetadataId ||
                !columns.Any(column => column.Table == option.Table && column.Name == option.Column &&
                    column.MetadataId == option.MetadataId) ||
                option.Values is not { Count: > 0 and <= 128 } ||
                required.RequiredValues.Any(pair => !option.Values.TryGetValue(pair.Key, out var value) || pair.Value != value) ||
                required.ForbidNativeGuid && option.Values.ContainsKey(12))
                throw Invalid("option metadata");
        }
    }

    /// <summary>精確關聯核准、正式外掛和實際權限。拒絕單憑可建立旗標、角色名稱或指定類型推定有效。</summary>
    private static void RequireRuntime(ApprovedRuntime approval, Inventory observed, F12ParentWireV2Deployment.Manifest wire)
    {
        if (approval.ApprovalId == Guid.Empty || approval.ExecutorId == Guid.Empty || approval.OperatorId == Guid.Empty ||
            approval.OperatorId == approval.ExecutorId ||
            approval.ClockAuthorityId == Guid.Empty || !ValidPlugin(approval.Plugin) || !ValidPrivilege(approval.Privilege) ||
            observed.Plugin is not { UniqueEnabledMainOperation: true } plugin || plugin.EvidenceId == Guid.Empty ||
            plugin.ObservationId != observed.Target.ObservationId || plugin.Identity != approval.Plugin || plugin.WireVersion != wire.WireVersion || plugin.Pipeline != wire.Pipeline)
            throw Invalid("plugin pipeline");

        if (observed.Access is not { DedicatedNonAdmin: true, OperatorCanExecute: true, ExecutorHasRequiredAccess: true,
                DeniedPrincipalRejected: true } access || access.EvidenceId == Guid.Empty ||
            access.ObservationId != observed.Target.ObservationId || access.Privilege != approval.Privilege || access.ExecutorId != approval.ExecutorId ||
            access.OperatorId != approval.OperatorId || access.DeniedPrincipalId == Guid.Empty ||
            access.DeniedPrincipalId == access.OperatorId || access.DeniedPrincipalId == access.ExecutorId)
            throw Invalid("effective privilege");

        if (observed is FirstRegistration initial)
        {
            if (initial.Clock is not { IndependentClockVerified: true } clock || clock.EvidenceId == Guid.Empty ||
                clock.ObservationId != observed.Target.ObservationId || clock.AuthorityId != approval.ClockAuthorityId)
                throw Invalid("initial clock");
            return;
        }

        if (observed is not Observation { Transactions: { IndependentClockVerified: true } transactions } ||
            transactions.EvidenceId == Guid.Empty || transactions.ApprovalId != approval.ApprovalId ||
            transactions.OrganizationId != approval.OrganizationId || transactions.ServerVersion != observed.Target.ServerVersion ||
            transactions.Plugin != approval.Plugin || transactions.Privilege != approval.Privilege ||
            transactions.ExecutorId != approval.ExecutorId || transactions.OperatorId != approval.OperatorId ||
            transactions.ClockAuthorityId != approval.ClockAuthorityId)
            throw Invalid("transaction identity");
        RequireWitnesses(transactions.Witnesses, wire.Pipeline, wire.Actions.Select(action => action.Name).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>每個動詞須由不同的相關識別提供根同步交易及強制回滾後的等值查詢。建戶另驗子守門同 correlation。</summary>
    internal static void RequireWitnesses(IReadOnlyList<TransactionWitness>? witnesses,
        F12ParentActionDeployment.Pipeline pipeline, IReadOnlySet<string> expectedActions)
    {
        if (witnesses is null || witnesses.Count != expectedActions.Count ||
            witnesses.Any(item => item is null || item.CorrelationId == Guid.Empty ||
                item.Stage != pipeline.Stage || item.Mode != pipeline.Mode || item.Depth != pipeline.Depth ||
                item.HasParent || !item.IsInTransaction || !item.RollbackReadbackUnchanged) ||
            witnesses.Select(item => item.CorrelationId).Distinct().Count() != expectedActions.Count ||
            !expectedActions.SetEquals(witnesses.Select(item => item.Action)))
            throw Invalid("transaction witnesses");

        foreach (var witness in witnesses)
        {
            bool create = witness.Action == "new_F12CreateReservedAccount";
            if (create
                ? !witness.AccountChildGuardVerified || witness.AccountCreateCorrelationId != witness.CorrelationId
                : witness.AccountChildGuardVerified || witness.AccountCreateCorrelationId is not null)
                throw Invalid("child account transaction");
        }
    }

    /// <summary>僅接受有正式主鍵、穩定類型與已核對 SHA-256 的組件識別。</summary>
    private static bool ValidPlugin(PluginIdentity? identity) =>
        identity is { TypeName.Length: > 0 and <= 256, AssemblySha256.Length: 64 } &&
        identity.TypeId != Guid.Empty && identity.AssemblyId != Guid.Empty &&
        !identity.TypeName.Any(char.IsWhiteSpace) && !identity.TypeName.Any(char.IsControl) &&
        identity.AssemblySha256.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    /// <summary>只接受正式權限系統名稱與主鍵。專用與有效由實際角色證據另驗。</summary>
    private static bool ValidPrivilege(PrivilegeIdentity? privilege) =>
        privilege is { Name.Length: > 3 and <= 128 } && privilege.Id != Guid.Empty &&
        privilege.Name.StartsWith("prv", StringComparison.Ordinal) &&
        privilege.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>錯誤只輸出固定檢查類別，沒有複製登入、角色、輸入或 SDK 詳情。</summary>
    private static InvalidDataException Invalid(string gate) =>
        new($"F12 parent deployment cannot project a plan ({gate}).");
}
