/*
 * 檔案整體說明
 * 目的與定位：區隔好牧人測試組織第一批與 C-037 放行的 CR-A-004／005／006。
 * 主要功能與流程：重用第一批正式分層定義以維持既有欄位、鍵和方案比對，加入核定的新欄位、
 * 付款意圖及替代鍵。第二批另以操作白名單拒絕補寫第一批漂移。付款金額以整數新台幣元保存。
 * CR-A-008 使用獨立的試用提交階段清單，只允許新增一個已啟用稽核的選填欄及納入方案。
 * 使用邊界與維護：此檔只轉換單次命令的純資料，無 SDK、憑證、背景作業或跨組織快取。
 * 原有 UI 由第一批 SDK verify 驗證，第二批不做 UI 操作。核定清單由離線快照測試逐項比對。
 */
using System;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>唯一的第二批結構與操作範圍。資料種子另由其權威讀回及固定寫入流程驗證。</summary>
internal static class G1SecondBatch
{
    internal const string Organization = "goodshepherd20";
    internal const string Option = "9-second";
    internal const string TrialStageOption = "9-trial-stage";
    internal const string TrialStageField = "new_trialsubmissionstage";
    internal const string PaymentIntent = "new_paymentintent";
    private const string Account = "account";
    private const string Application = "new_tenantapplication";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid PaymentIntentId = new("f1af6102-49f0-f111-8cd3-00155d007916");
    private static readonly SchemaField TrialStage = Choice(TrialStageField, "試用提交階段",
        "尚未提交", "綁卡提交已保留", "綁卡已確認", "原訂單提交已保留") with { Required = false };

    /// <summary>保留既有欄與鍵，關閉本批的 UI 作業。第二批不能套到其他組織的分層定義。</summary>
    internal static SchemaDefinition Extend(SchemaDefinition baseline)
    {
        if (baseline.ActivePhase != 9 || baseline.PhaseScope is not null ||
            !baseline.Entities.Any(entity => entity.LogicalName == Application))
            throw new InvalidDataException("G1 second batch requires the approved phase 9 definition.");

        var existing = baseline.Entities.Select(entity => entity.LogicalName switch
        {
            Account => entity with
            {
                Fields = [.. entity.Fields, Text("new_product", "產品", 64)],
                Keys = [.. entity.Keys, new SchemaKey
                {
                    LogicalName = "new_ak_tenantapplication", Attributes = ["new_applicationid"]
                }]
            },
            Application => entity with
            {
                Fields = [.. entity.Fields, Time("new_consenton", "同意時間"), Time("new_verifiedon", "最終審核時間")]
            },
            _ => entity
        });
        return baseline with { PhaseScope = Option, Entities = [.. existing, Intent()], Views = [], Forms = [] };
    }

    /// <summary>
    /// 加入試用提交階段的可空局部選項。新試用意圖由 Host 明確保存尚未提交，舊資料缺值仍為未知。
    /// 帳戶與付款意圖原本的鍵、欄位、稽核及擁有權繼續由完整第二批清單驗證。
    /// </summary>
    internal static SchemaDefinition ExtendTrialStage(SchemaDefinition baseline)
    {
        if (baseline.PhaseScope != Option) throw new InvalidDataException("Trial stage requires the approved second batch.");
        return baseline with
        {
            PhaseScope = TrialStageOption,
            Entities = baseline.Entities.Select(entity => entity.LogicalName == PaymentIntent
                ? entity with { OptimisticConcurrency = true, Fields = [.. entity.Fields, TrialStage] }
                : entity).ToArray()
        };
    }

    /// <summary>
    /// 確認目標是既有付款意圖的正式複本。已有欄時，值集須精確相同，不可藉補選項改寫既存欄。
    /// 呼叫端持有唯讀快照，這裡只同步比較純值，不連線或改變任何資料。
    /// </summary>
    internal static void RequireTrialStageBaseline(SchemaSnapshot snapshot)
    {
        var entity = snapshot.Entities.SingleOrDefault(item => item.LogicalName == PaymentIntent);
        if (snapshot.Organization != Organization || snapshot.OrganizationId != OrganizationId ||
            entity is not { Audit: true, OptimisticConcurrency: true } || entity.Id != PaymentIntentId)
            throw new InvalidDataException("Trial stage requires the approved audited payment intent baseline.");
        var existing = entity.Fields.SingleOrDefault(field => field.LogicalName == TrialStageField);
        if (existing is not null && (!SchemaPlanner.Matches(TrialStage, existing, requireAudit: true) ||
            existing.ChoiceIsGlobal != false || !existing.Options.Order().SequenceEqual(TrialStage.Options.Select(option => option.Value))))
            throw new InvalidDataException("Existing trial stage must match the complete audited local choice.");
    }

    /// <summary>先核對原組織及替代鍵皆已就緒，只接受試用欄的新增或等值納入。其他漂移拒絕執行。</summary>
    internal static void RequireTrialStageAdditions(SchemaPlan plan)
    {
        if (plan.Organization != Organization || plan.OrganizationId != OrganizationId ||
            plan.Ui is not null || plan.PendingKeys.Count != 0 ||
            plan.Operations.Any(operation => operation.Entity != PaymentIntent || operation.Name != TrialStageField ||
                operation.Kind is not ("CreateAttribute" or "IncludeAttribute")))
            throw new InvalidDataException("Trial stage plan is outside the approved additions.");
    }

    /// <summary>避免第一批待補或結構漂移搭上本批。計畫和套用均重驗，尚未入場即拒絕未核定操作。</summary>
    internal static void RequireApproved(SchemaPlan plan)
    {
        if (plan.Organization != Organization || plan.OrganizationId != OrganizationId ||
            plan.Operations.Any(operation => !Allows(operation)))
            throw new InvalidDataException("G1 second batch contains operations outside the approved additions.");
    }

    /// <summary>同時核對操作、實體與元件，既有欄位等值但未納入時僅接受本批所列的新元件。</summary>
    internal static bool Allows(SchemaOperation operation) => (operation.Entity, operation.Kind) switch
    {
        (Account, "CreateAttribute" or "IncludeAttribute") => operation.Name == "new_product",
        (Account, "CreateKey" or "IncludeKey") => operation.Name == "new_ak_tenantapplication",
        (Application, "CreateAttribute" or "IncludeAttribute") => operation.Name is "new_consenton" or "new_verifiedon",
        (PaymentIntent, "CreateEntity") => operation.Name == "new_name",
        (PaymentIntent, "IncludeEntity") => operation.Name == PaymentIntent,
        (PaymentIntent, "CreateLookup") => operation.Name == "new_tenantid",
        (PaymentIntent, "CreateAttribute") => operation.Name != "new_tenantid" && IsPaymentField(operation.Name),
        (PaymentIntent, "IncludeAttribute") => IsPaymentField(operation.Name),
        (PaymentIntent, "CreateKey" or "IncludeKey") => operation.Name is "new_ak_paymentintent_order" or "new_ak_paymentintent_tenant",
        _ => false
    };

    /// <summary>只接受第二批所列的付款意圖欄位，額外欄位即使型別相同也不在部署範圍。</summary>
    private static bool IsPaymentField(string name) => name is
        "new_name" or "new_tenantid" or "new_product" or "new_purpose" or "new_merchantorderno" or "new_intentstatus"
        or "new_providerstatus" or "new_providercode" or "new_providermessage" or "new_amount" or "new_lastqueriedon"
        or "new_activationmode";

    /// <summary>付款意圖由教會擁有並啟用稽核，保留原四態數值，只有查單確認的取消進入第五態。</summary>
    private static SchemaEntity Intent() => new()
    {
        LogicalName = PaymentIntent, DisplayName = "付款意圖", PluralName = "付款意圖",
        IsNew = true, OwnershipType = "UserOwned", Audit = true, PrimaryName = "new_name",
        Fields =
        [
            Text("new_name", "付款意圖名稱", 100, true),
            new SchemaField { LogicalName = "new_tenantid", DisplayName = "教會", Type = "lookup",
                Phase = 9, Target = Account, CascadeMerge = "Cascade", Required = true },
            Text("new_product", "產品", 64, true),
            Choice("new_purpose", "付款用途", "啟用"),
            Text("new_merchantorderno", "商家訂單編號", 40, true),
            Choice("new_intentstatus", "付款意圖狀態", "待付款", "結果未知", "成功", "失敗", "已取消"),
            Text("new_providerstatus", "供應商狀態", 50),
            Text("new_providercode", "供應商代碼", 64),
            new SchemaField { LogicalName = "new_providermessage", DisplayName = "供應商說明", Type = "memo",
                Phase = 9, MaxLength = 2000 },
            new SchemaField { LogicalName = "new_amount", DisplayName = "金額（新台幣元）", Type = "integer",
                Phase = 9, Required = true, Minimum = 1, Maximum = 2_000_000 },
            Time("new_lastqueriedon", "最近查詢時間"),
            Choice("new_activationmode", "啟用方式", "試用綁卡", "直接付款")
        ],
        Keys =
        [
            new SchemaKey { LogicalName = "new_ak_paymentintent_order", Attributes = ["new_product", "new_merchantorderno"] },
            new SchemaKey { LogicalName = "new_ak_paymentintent_tenant", Attributes = ["new_tenantid", "new_purpose"] }
        ]
    };

    /// <summary>建立固定長度文字欄；舊 account 的產品欄維持選填相容。</summary>
    private static SchemaField Text(string name, string label, int length, bool required = false) =>
        new() { LogicalName = name, DisplayName = label, Type = "string", Phase = 9, MaxLength = length, Required = required };

    /// <summary>建立可空的日期時間。由業務服務在實際事件時間以 UTC 儲存。</summary>
    private static SchemaField Time(string name, string label) =>
        new() { LogicalName = name, DisplayName = label, Type = "datetime", Phase = 9, Behavior = "UserLocal", Format = "DateAndTime" };

    /// <summary>依核定順序固定 D365 選項對應；既有數值永不重排。</summary>
    private static SchemaField Choice(string name, string label, params string[] options) =>
        new() { LogicalName = name, DisplayName = label, Type = "choice", Phase = 9, Required = true,
            Options = options.Select((text, index) => new SchemaOption(100000000 + index, text)).ToArray() };
}
