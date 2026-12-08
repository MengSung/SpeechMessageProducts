/*
 * 檔案整體說明
 * 目的與定位：描述線 C 的 G1-7 綁定／邀請結構新增，對應 CX-017／026、CR-A-007、CR-B-003、009 及 010。
 * 主要流程：延伸已核定 phase 9 定義，新增 Contact 綁定與邀請兌換欄位，並為同 Channel／主體摘要加入
 * OrganizationOwned 稽核失敗限制摘要表及 Data Protection 保護碼欄；再確認測試複本、正式中繼資料識別及既有鍵。
 * 正式 SchemaPlanner 逐欄比較後再限制新增／納入集合。鍵未啟用、跨組織或未核定操作均拒絕。
 * 使用邊界與維護：純值方法不取時鐘、不持有連線、憑證、業務記錄或跨次可變資料。
 * 欄位定義進入雜湊。只允許固定 goodshepherd20 phase，計畫與套用共用精確操作白名單並禁止稽核補正。
 * 失敗摘要只保存有界的伺服器作業識別與時間，不保存 LINE userId；跨 Host CAS 與去重由交易服務負責。
 * 驗證：合成測試注入稽核、欄位型別、目標、擁有權、鍵及額外操作錯誤，另以指定已發布匯出計畫。
 */
using System;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>固定測試複本的綁定與邀請只新增約束，只在命令區域產生純值候選。</summary>
internal static class G1BindingInvitePhase
{
    internal const string Option = "9-binding-invite";
    internal const string Contact = "contact";
    internal const string BindingField = "new_gs2linebindingkey";
    private const string Invite = "new_memberinvite";
    private const string Channel = "new_linechannel";
    private const string BindingKey = "new_ak_gs2linebinding";
    private const string IssuedChannel = "new_channelid";
    private const string Operation = "new_redeemoperationid";
    private const string Digest = "new_redeemersubjectdigest";
    private const string ProtectedCode = "new_codeprotected";
    private const string FailureEntity = "new_inviteredeemfailure";
    private const string FailureKey = "new_ak_inviteredeemfailure";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid ContactId = new("608861bc-50a4-4c5f-a02c-21fe1943e2cf");
    private static readonly Guid InviteId = new("ee61bfa7-b2ef-f111-8cd2-00155d007916");
    private static readonly Guid ChannelId = new("28fee595-d3d9-f111-8cca-00155d007916");

    /// <summary>在已核定的付款試用階段基線加入四個選填欄及單欄唯一鍵。保留原追加欄及鍵，不納入 UI。</summary>
    internal static SchemaDefinition Extend(SchemaDefinition baseline)
    {
        if (baseline.PhaseScope != G1SecondBatch.TrialStageOption || baseline.ActivePhase != 9)
            throw new InvalidDataException("Binding and invite additions require the phase 9 trial-stage baseline.");

        return baseline with
        {
            PhaseScope = Option,
            Views = [],
            Forms = [],
            Entities = baseline.Entities.Select(entity => entity.LogicalName switch
            {
                Contact => entity with
                {
                    Fields = [.. entity.Fields, ContactField()],
                    Keys = [.. entity.Keys, new SchemaKey { LogicalName = BindingKey, Attributes = [BindingField] }]
                },
                Invite => entity with { Fields = [.. entity.Fields, .. InviteFields()] },
                _ => entity
            }).Append(FailureEntityDefinition()).ToArray()
        };
    }

    /// <summary>比對既有綁定／邀請欄與失敗摘要實體的完整純值及鍵欄集合，拒絕同名結構漂移。</summary>
    internal static void Validate(SchemaDefinition definition)
    {
        var contact = definition.Entities.SingleOrDefault(entity => entity.LogicalName == Contact);
        var invite = definition.Entities.SingleOrDefault(entity => entity.LogicalName == Invite);
        var failures = definition.Entities.SingleOrDefault(entity => entity.LogicalName == FailureEntity);
        var key = contact?.Keys.SingleOrDefault(item => item.LogicalName == BindingKey);
        if (definition.ActivePhase != 9 || definition.Views is not { Count: 0 } || definition.Forms.Count != 0 ||
            contact is not { IsNew: false } || invite is not { IsNew: true, Audit: true } ||
            key is null || !key.Attributes.SequenceEqual([BindingField]) ||
            !ContainsExactField(contact, ContactField()) || !InviteFields().All(field => ContainsExactField(invite, field)) ||
            failures is null || !HasExactFailureEntity(failures))
            throw new InvalidDataException("Binding and invite schema does not match the approved definitions.");
    }

    /// <summary>核對已發布快照中固定複本、正式表 ID、稽核及並行能力。三個原鍵須為 Active，不能混入重建操作。</summary>
    internal static void RequireBaseline(SchemaSnapshot snapshot)
    {
        var contact = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == Contact);
        var invite = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == Invite);
        var channel = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == Channel);
        if (snapshot.Organization != G1SecondBatch.Organization || snapshot.OrganizationId != OrganizationId ||
            contact is not { Audit: true, OptimisticConcurrency: true } || contact.Id != ContactId ||
            invite is not { Audit: true, OptimisticConcurrency: true } || invite.Id != InviteId || channel?.Id != ChannelId ||
            !HasActiveKey(invite, "new_ak_memberinvite_codehash", "new_codehash") ||
            !HasActiveKey(snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == "new_auditentry"),
                "new_ak_auditevent", "new_eventid", "new_tenantid") ||
            !HasActiveKey(snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == "new_roleassignment"),
                "new_ak_roleassignment", "new_contactid", "new_roleid"))
            throw new InvalidDataException("Binding and invite additions require the approved goodshepherd20 published baseline.");
    }

    /// <summary>只接受綁定欄、邀請欄、失敗摘要實體與其鍵的新增或等值納入。</summary>
    internal static void RequireAdditions(SchemaPlan plan)
    {
        if (plan.Organization != G1SecondBatch.Organization || plan.OrganizationId != OrganizationId ||
            plan.Ui is not null || plan.PendingKeys.Count != 0 || !plan.Operations.All(Allows))
            throw new InvalidDataException("Binding and invite plan is outside the approved additions.");
    }

    /// <summary>此階段不能藉補正入口修改既有欄，結構套用只可由明確 plan 進入。</summary>
    internal static void RejectAuditRepair(SchemaDefinition definition)
    {
        if (definition.PhaseScope == Option)
            throw new InvalidDataException("The binding and invite phase cannot repair existing metadata.");
    }

    /// <summary>以欄位 canonical 純值校驗固定形狀，包括 SDK 需求及基礎語言名稱。</summary>
    private static bool ContainsExactField(SchemaEntity entity, SchemaField expected) =>
        entity.Fields.SingleOrDefault(field => field.LogicalName == expected.LogicalName) is { } actual &&
        SchemaFiles.HashValue(actual) == SchemaFiles.HashValue(expected);

    /// <summary>失敗摘要表的 owner、稽核、並行、欄位與替代鍵都必須符合同一固定純值定義。</summary>
    private static bool HasExactFailureEntity(SchemaEntity actual)
    {
        var expected = FailureEntityDefinition();
        return actual.IsNew == expected.IsNew && actual.DisplayName == expected.DisplayName &&
            actual.PluralName == expected.PluralName && actual.PrimaryName == expected.PrimaryName &&
            actual.OwnershipType == expected.OwnershipType && actual.Audit == expected.Audit &&
            actual.OptimisticConcurrency == expected.OptimisticConcurrency &&
            actual.Fields.Count == expected.Fields.Count && expected.Fields.All(field => ContainsExactField(actual, field)) &&
            actual.Keys.Count == expected.Keys.Count && expected.Keys.All(key =>
                actual.Keys.SingleOrDefault(candidate => candidate.LogicalName == key.LogicalName) is { } found &&
                found.Attributes.SequenceEqual(key.Attributes));
    }

    /// <summary>驗證正式鍵識別及唯一欄集合並確認索引已完成，禁止把不存在或建置中的鍵視為可用。</summary>
    private static bool HasActiveKey(SchemaEntityState? entity, string name, params string[] attributes) =>
        entity?.Keys.SingleOrDefault(key => key.LogicalName == name) is { Status: "Active" } key &&
        key.Id != Guid.Empty && key.Attributes.Order(StringComparer.Ordinal).SequenceEqual(attributes.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>操作種類、表與元件三者皆須命中。建立Lookup不能改走一般欄位命令。</summary>
    private static bool Allows(SchemaOperation operation) => (operation.Entity, operation.Kind, operation.Name) switch
    {
        (Contact, "CreateAttribute" or "IncludeAttribute", BindingField) => true,
        (Contact, "CreateKey" or "IncludeKey", BindingKey) => true,
        (Invite, "CreateLookup" or "IncludeAttribute", IssuedChannel) => true,
        (Invite, "CreateAttribute" or "IncludeAttribute", Operation or Digest or ProtectedCode) => true,
        (FailureEntity, "CreateEntity", "new_name") => true,
        (FailureEntity, "IncludeEntity", FailureEntity) => true,
        (FailureEntity, "CreateLookup" or "IncludeAttribute", "new_channelid") => true,
        (FailureEntity, "CreateAttribute" or "IncludeAttribute", "new_name" or "new_subjectdigest" or "new_recentattempts" or
            "new_failedattempts" or "new_lockoutuntil" or "new_lastattempton") => true,
        (FailureEntity, "CreateKey" or "IncludeKey", FailureKey) => true,
        _ => false
    };

    /// <summary>Contact 的既有實體維持原政策，只對本次新增的綁定鍵欄明確要求稽核。</summary>
    private static SchemaField ContactField() => Text(BindingField, "好牧人 LINE 綁定鍵", 64) with { RequiresAudit = true };

    /// <summary>
    /// 邀請資料延續稽核實體。既有列可保留新欄空值，發碼服務只寫 Data Protection 保護內容而不寫明碼；
    /// 實體稽核政策要求新欄讀回具欄位稽核，故呼叫端仍須限制保護金鑰與到期／撤銷後的解封行為。
    /// </summary>
    private static SchemaField[] InviteFields() =>
    [
        new() { LogicalName = IssuedChannel, DisplayName = "發碼 Channel", Type = "lookup",
            Target = Channel, CascadeMerge = "NoCascade", Phase = 9 },
        Text(Operation, "原兌換作業識別", 36),
        Text(Digest, "兌換主體摘要", 64),
        new() { LogicalName = ProtectedCode, DisplayName = "Data Protection 保護邀請碼", Type = "memo",
            MaxLength = 4000, Required = true, Phase = 9 }
    ];

    /// <summary>
    /// 建立同 Channel 與固定主體摘要唯一的組織擁有失敗摘要表。摘要事件上限與期限由服務驗證，
    /// 本資料結構只持有受限 JSON 與作業時間，不接收或保存原始 LINE 身分。
    /// </summary>
    private static SchemaEntity FailureEntityDefinition() => new()
    {
        LogicalName = FailureEntity,
        DisplayName = "邀請兌換失敗摘要",
        PluralName = "邀請兌換失敗摘要",
        IsNew = true,
        OwnershipType = "OrganizationOwned",
        Audit = true,
        OptimisticConcurrency = true,
        PrimaryName = "new_name",
        Fields =
        [
            Text("new_name", "邀請兌換失敗摘要", 100, required: true),
            new() { LogicalName = "new_channelid", DisplayName = "LINE Channel", Type = "lookup", Target = Channel,
                CascadeMerge = "NoCascade", Required = true, Phase = 9 },
            Text("new_subjectdigest", "LINE 主體固定摘要", 64, required: true),
            new() { LogicalName = "new_recentattempts", DisplayName = "近期失敗作業摘要", Type = "memo", MaxLength = 4000,
                Required = true, Phase = 9 },
            new() { LogicalName = "new_failedattempts", DisplayName = "近期失敗次數", Type = "integer", Required = true, Phase = 9 },
            DateTimeField("new_lockoutuntil", "鎖定截止時間", required: false),
            DateTimeField("new_lastattempton", "最後失敗時間", required: true)
        ],
        Keys = [new SchemaKey { LogicalName = FailureKey, Attributes = ["new_channelid", "new_subjectdigest"] }]
    };

    /// <summary>建立新增欄位的台北可讀日期時間定義，明確保留欄位是否必填。</summary>
    private static SchemaField DateTimeField(string name, string label, bool required) =>
        new() { LogicalName = name, DisplayName = label, Type = "datetime", Behavior = "UserLocal", Format = "DateAndTime",
            Required = required, Phase = 9 };

    /// <summary>建立邀請欄位的定長字串定義，必要性由呼叫端明確指定。</summary>
    private static SchemaField Text(string name, string label, int length, bool required = false) =>
        new() { LogicalName = name, DisplayName = label, Type = "string", MaxLength = length, Required = required, Phase = 9 };
}
