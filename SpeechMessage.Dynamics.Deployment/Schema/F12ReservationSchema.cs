/*
檔案整體說明
目的與定位：CX-034 受限 F12 父 Action 的持久層定義，供離線預檢與測試組織只新增合批共用。
主要流程：核對 goodshepherd20 正式組織及原帳戶鍵，再產生三張新表、帳戶影子欄、彩排基準保留識別及各自索引的新增計畫。保留、核定及啟動識別使用 GUID 的 D 格式，原案與帳戶版次按十九位十進位保存；舊列不回填。
使用邊界與維護：本檔只接收發布純值快照，不連線、不讀取資料列、持有金鑰或發送 SDK。候選與正式註冊、Server UTC、權限及清理 owner 仍須一併驗證。無全域可變資料，所有計畫隨單次呼叫擁有。
*/
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>限定 CX-034 專用表和影子欄，兩種入口從同一規格產生。</summary>
internal static class F12ReservationSchema
{
    /// <summary>舊的專用入口仍限唯讀規劃。</summary>
    internal const string Option = "9-f12-readonly";
    internal const string Organization = "goodshepherd20";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Account = "account";
    private const string Reservation = "new_f12reservation";
    private const string Clock = "new_f12clockauthority";
    private const string RoundGrant = "new_f12roundgrant";
    private const string ShadowCode = "new_f12protectedcode";
    private const string ShadowKey = "new_ak_f12protectedcode";
    private const string TenantKey = "new_ak_tenant";
    private const string OriginalKey = "new_ak_tenantapplication";

    /// <summary>由受限基準建立流程保留正式帳戶識別；一般測試教會留空。</summary>
    internal const string RehearsalBaseline = "new_f12rehearsalbaselineid";

    /// <summary>以原兩把正式帳戶唯一鍵及樂觀並行為前提，回傳純新增或等值納入的候選。</summary>
    internal static SchemaPlan Plan(SchemaSnapshot snapshot, DateTimeOffset utc) =>
        SchemaPlanner.Create(Definition(), snapshot, utc);

    /// <summary>固定定義納入 phase 指紋，其他既有清單及欄不參加這一批。</summary>
    internal static SchemaDefinition Definition() => new()
    {
        SchemaVersion = 1, ActivePhase = 9, PhaseScope = Option, Solution = "SpeechMessageCore",
        Publisher = "SpeechMessagePublisher", Prefix = "new", Entities = Tables(),
    };

    /// <summary>只有本單可在合批中處理三張專表和帳戶影子欄，來源及目標都納入完整清冊雜湊。</summary>
    internal const string Source = "CX-034";

    /// <summary>使用既有只新增清冊契約。父動作註冊與業務授權由獨立流程取證。</summary>
    internal static SchemaDefinition ChangeOrder() => Definition() with
    {
        ChangeOrderId = Source, WorkPackage = "G1-2", PhaseScope = SchemaAddOnlyScope.Option,
        Organization = Organization, OrganizationId = OrganizationId
    };

    /// <summary>其他單不得冒用專屬表、影子欄或原索引。判斷只讀來源中的已驗證欄鍵名稱。</summary>
    internal static bool ContainsStorage(SchemaDefinition definition) => definition.Entities.Any(table =>
        table.LogicalName is Reservation or Clock or RoundGrant ||
        table.LogicalName == Account && (table.Fields.Any(field => field.LogicalName is ShadowCode or RehearsalBaseline) ||
            table.Keys.Any(key => key.LogicalName == ShadowKey || key.Attributes.Contains(ShadowCode) || key.Attributes.Contains(RehearsalBaseline))));

    /// <summary>獨立固定定義的任何值都不能被外部 JSON 或另一階段覆蓋。</summary>
    internal static void RequireExactDefinition(SchemaDefinition definition)
    {
        if (SchemaFiles.HashValue(definition) != SchemaFiles.HashValue(Definition()))
            throw new InvalidDataException("F12 reservation schema must match the dedicated definition.");
    }

    /// <summary>必須保留同一測試複本的原帳戶索引與樂觀並行能力，拒絕以缺少舊方案重建。</summary>
    internal static void RequireBaseline(SchemaSnapshot snapshot)
    {
        var account = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == Account);
        if (snapshot.Organization != Organization || snapshot.OrganizationId != OrganizationId ||
            account is not { OptimisticConcurrency: true } || snapshot.Solutions.Count != 1 ||
            !ActiveKey(account, TenantKey, "new_tenantcode") ||
            !ActiveKey(account, OriginalKey, "new_applicationid"))
            throw new InvalidDataException("F12 candidate requires the published account baseline.");

    }

    /// <summary>部署讀回逐表包含 F12 定義內的鍵與原帳戶兩把基線鍵，由同一規格衍生以避免漏驗新元件。</summary>
    internal static IEnumerable<(string Table, IReadOnlyList<SchemaKey> Keys)> PublishedStorageRequirements()
    {
        foreach (var table in Tables())
            yield return (table.LogicalName, table.LogicalName == Account
                ? [Key(TenantKey, "new_tenantcode"), Key(OriginalKey, "new_applicationid"), .. table.Keys]
                : table.Keys);
    }

    /// <summary>逐條限定方案包含操作及新建操作。任何待建構索引、非預期表或 UI 項目拒絕。</summary>
    internal static void RequireAdditions(SchemaPlan plan)
    {
        var tables = Tables().ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        if (plan.Organization != Organization || plan.OrganizationId != OrganizationId ||
            plan.Ui is not null || plan.PendingKeys.Count != 0 || !plan.Operations.All(operation =>
                tables.TryGetValue(operation.Entity, out var table) && Allows(table, operation)))
            throw new InvalidDataException("F12 candidate contains an operation outside its additions.");
    }

    /// <summary>符合精確實體和元件的新增清單；不納入原帳戶整表或原索引。</summary>
    private static bool Allows(SchemaEntity table, SchemaOperation operation) => operation.Kind switch
    {
        "CreateEntity" => table.IsNew && operation.Name == table.PrimaryName,
        "IncludeEntity" => table.IsNew && operation.Name == table.LogicalName,
        "CreateAttribute" or "IncludeAttribute" => table.Fields.Any(field => field.LogicalName == operation.Name),
        "CreateKey" or "IncludeKey" => table.Keys.Any(key => key.LogicalName == operation.Name),
        _ => false,
    };

    /// <summary>既有鍵必須已啟用且只有指定欄，確保本次不經手原唯一性。</summary>
    private static bool ActiveKey(SchemaEntityState entity, string name, string column) =>
        entity.Keys.SingleOrDefault(key => key.LogicalName == name) is { Status: "Active" } key &&
        key.Id != Guid.Empty && key.Attributes.SequenceEqual([column]);

    /// <summary>保留表採不會隨既有業務列 Merge 的正式 GUID 文字，關聯仍由權威交易精確重讀。</summary>
    private static SchemaEntity[] Tables() =>
    [
        new()
        {
            LogicalName = Account, DisplayName = "組織", PluralName = "組織",
            Fields = [Text(ShadowCode, "受保護測試代碼", 4, false),
                Text(RehearsalBaseline, "彩排基準保留帳戶識別", 36, false)],
            Keys = [Key(ShadowKey, ShadowCode)]
        },
        new()
        {
            LogicalName = Reservation, DisplayName = "測試建戶保留", PluralName = "測試建戶保留",
            PrimaryName = "new_name", IsNew = true, OwnershipType = "OrganizationOwned",
            Audit = true, OptimisticConcurrency = true,
            Fields =
            [
                Text("new_name", "保留名稱", 36), Text("new_applicationguid", "原案件正式識別", 36),
                Text("new_applicationversion", "原案件版次", 19), Text("new_code", "測試教會代碼", 4),
                Text("new_reserveoperation", "原保留作業", 36), Text("new_operatorguid", "核定操作者", 36),
                Text("new_roundguid", "核定回合", 36), Choice("new_purpose", "保留用途", "線 A 測試", "彩排", "壓力彩排"),
                Choice("new_status", "保留狀態", "保留中", "已建戶", "已確認", "清理中", "已退休"),
                Number("new_generation", "保留世代"),
                Number("new_clockepoch", "權威時鐘世代"),
                Time("new_lastutc", "最後權威時間", true), Time("new_expiresutc", "保留到期時間", true),
                Text("new_accountguid", "原帳戶正式識別", 36, false),
                Text("new_accountversion", "原帳戶版次", 19, false),
                Number("new_accounttestflag", "原帳戶測試狀態", false, 1),
                Text("new_createoperation", "原建戶作業", 36, false),
                Number("new_createexpectedgeneration", "建戶原請求世代", false),
                Text("new_confirmoperation", "原確認作業", 36, false),
                Number("new_confirmexpectedgeneration", "確認原請求世代", false),
                Number("new_confirmgeneration", "原確認提交世代", false),
                Text("new_receiptguid", "確認回執識別", 36, false),
                Time("new_confirmedutc", "確認提交權威時間", false),
                Text("new_cleanupoperation", "原清理作業", 36, false),
                Number("new_cleanupexpectedgeneration", "清理原請求世代", false),
                Time("new_retiredutc", "退休提交權威時間", false),
            ],
            Keys = [Key("new_ak_f12app", "new_applicationguid"), Key("new_ak_f12code", "new_code"),
                Key("new_ak_f12reservationop", "new_reserveoperation")]
        },
        new()
        {
            LogicalName = RoundGrant, DisplayName = "測試建戶回合核定", PluralName = "測試建戶回合核定",
            PrimaryName = "new_name", IsNew = true, OwnershipType = "OrganizationOwned",
            Audit = true, OptimisticConcurrency = true,
            Fields =
            [
                Text("new_name", "核定清冊名稱", 100),
                Text("new_applicationguid", "原案件正式識別", 36),
                Text("new_applicationversion", "原案件正式版次", 19),
                Text("new_code", "核定測試教會代碼", 4),
                Text("new_executorid", "核定實際執行者", 36), Text("new_operatorid", "核定原始操作者", 36),
                Text("new_roundguid", "核定回合正式識別", 36), Choice("new_purpose", "回合用途", "線 A 測試", "彩排", "壓力彩排"),
                Text("new_reviewerguid", "原核准審核者正式識別", 36),
                Number("new_reviewversion", "原核准審核版次") with { Minimum = 1 },
                Time("new_reviewedutc", "原核准時間", true),
                Number("new_retainbaseline", "保留彩排基準", maximum: 1),
            ],
            Keys = [Key("new_ak_f12roundgrant_application", "new_applicationguid")]
        },
        new()
        {
            LogicalName = Clock, DisplayName = "測試建戶權威時鐘", PluralName = "測試建戶權威時鐘",
            PrimaryName = "new_name", IsNew = true, OwnershipType = "OrganizationOwned",
            Audit = true, OptimisticConcurrency = true,
            Fields =
            [
                Text("new_name", "固定權威時鐘代號", 32), Text("new_host", "核定伺服器節點", 64),
                Text("new_bootidentity", "經核對的啟動識別", 36),
                Number("new_epoch", "權威世代"), Time("new_anchorutc", "UTC 錨點", true),
                Text("new_anchorticks", "同世代單調起點", 20),
                Text("new_tickfrequency", "同世代單調頻率", 20),
                Time("new_validthroughutc", "時鐘錨點有效截止", true),
                Number("new_maxwallskewms", "時鐘最大允許誤差毫秒"),
                Time("new_highwaterutc", "權威 UTC 高水位", true),
            ],
            Keys = [Key("new_ak_f12clockauthority", "new_name")]
        }
    ];

    /// <summary>最長長度與必填由定稿的受限持久資料約束。</summary>
    private static SchemaField Text(string name, string label, int length, bool required = true) =>
        new() { LogicalName = name, DisplayName = label, Type = "string", MaxLength = length, Required = required, Phase = 9 };

    /// <summary>世代由 CAS 遞增，僅允許非負整數。</summary>
    private static SchemaField Number(string name, string label, bool required = true, int maximum = int.MaxValue) =>
        new() { LogicalName = name, DisplayName = label, Type = "integer", Minimum = 0, Maximum = maximum,
            Required = required, Phase = 9 };

    /// <summary>同一權威資料使用 SDK 支援的 UTC 日期時間欄。</summary>
    private static SchemaField Time(string name, string label, bool required) =>
        new() { LogicalName = name, DisplayName = label, Type = "datetime", Behavior = "UserLocal",
            Format = "DateAndTime", Required = required, Phase = 9 };

    /// <summary>狀態以固定本地選項提供穩定數值，候選重跑不改號。</summary>
    private static SchemaField Choice(string name, string label, params string[] labels) =>
        new() { LogicalName = name, DisplayName = label, Type = "choice", Required = true, Phase = 9,
            Options = labels.Select((value, index) => new SchemaOption(100000000 + index, value)).ToArray() };

    /// <summary>各項業務唯一性皆由獨立的正式資料庫索引仲裁。</summary>
    private static SchemaKey Key(string name, string attribute) => new() { LogicalName = name, Attributes = [attribute] };
}
