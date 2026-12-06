/*
檔案整體說明
目的與定位：G1-9 本人通知的 D365 第一手原案讀回。呼叫端已驗當次產品、組織、教會、會友、LINE 與配發。
主要功能與流程：限同一草稿及雙向 F9，讀原建立稽核與稽核細節，核對正式寫入身分及原作業與 Channel。
讀回 Channel 並重驗三列版本，外層再與通知初始快照比對。缺證、錯配或重複時回空值供原拒絕路徑處理。
使用邊界與維護：只借用當次已授權的同步 SDK 租約，取消在呼叫前後檢查，SDK 同步返回後才由外層歸還。
每筆查詢限兩個候選，草稿原資料及稽核細節只活到單次讀回完成，沒有背景作業、寫入、共享快取或個資診斷。
以合成 SDK 調換寫入者、原作業與列版本驗證拒絕，實際稽核權限及來源以 GoodShepherd2Test 同案回執驗證。
*/
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd2.Web.Members;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>依既有建立稽核解析同案的原始 Channel，僅接受固定部署核對過的寫入者。</summary>
internal sealed class D365BulletinRegistrationOriginAuthority(Guid writerId) : IBulletinRegistrationOriginAuthority
{
    private const string Draft = "new_memberdraft";
    private const string Approval = "new_approval";
    private const string Channel = "new_linechannel";
    private const string Version = "versionnumber";
    private const string Payload = "new_payload";
    private static readonly JsonSerializerOptions PayloadOptions = new() { AllowDuplicateProperties = false, MaxDepth = 4 };

    /// <summary>由外層傳入已驗會友範圍。只有同案歷史稽核與當前列版本皆一致時交付純值回執。</summary>
    public BulletinRegistrationOrigin? Read(IOrganizationService service, BulletinNoticeScope scope, Guid draftId,
        Guid approvalId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var viewer = scope.Viewer;
        if (writerId == Guid.Empty || draftId == Guid.Empty || approvalId == Guid.Empty ||
            viewer.ChurchId == Guid.Empty || viewer.ContactId == Guid.Empty || scope.ChannelId == Guid.Empty)
            return null;

        var draft = ReadRow(service, Draft, draftId, ct, "new_tenantid", "new_contactid", "new_lineuserid",
            "new_approvalid", "statecode", Payload, "createdon", "createdby", "createdonbehalfby", Version);
        if (draft is null || draft.GetAttributeValue<long?>(Version) is not (> 0) ||
            !Active(draft) || !Lookup(draft, "new_tenantid", "account", viewer.ChurchId) ||
            !Lookup(draft, "new_contactid", "contact", viewer.ContactId) ||
            !Lookup(draft, "new_approvalid", Approval, approvalId) ||
            !Lookup(draft, "createdby", "systemuser", writerId) || draft.GetAttributeValue<EntityReference>("createdonbehalfby") is not null ||
            draft.GetAttributeValue<string>("new_lineuserid") != scope.Subject ||
            draft.GetAttributeValue<DateTime?>("createdon") is not { Kind: DateTimeKind.Utc } created ||
            ParsePayload(draft) is not { } origin || origin.ChannelId != scope.ChannelId)
            return null;
        long draftVersion = draft.GetAttributeValue<long>(Version);

        var approval = ReadOriginalApproval(service, viewer.ChurchId, draftId, approvalId, ct);
        if (approval is null || approval.GetAttributeValue<long?>(Version) is not (> 0))
            return null;
        long approvalVersion = approval.GetAttributeValue<long>(Version);

        var channel = ReadRow(service, Channel, scope.ChannelId, ct, "new_product", "new_channeltype", "statecode", Version);
        if (channel is null || channel.GetAttributeValue<long?>(Version) is not (> 0) || !Active(channel) ||
            channel.GetAttributeValue<string>("new_product") != GoodShepherd2Product.Name ||
            channel.GetAttributeValue<OptionSetValue>("new_channeltype") is not { Value: 100000001 })
            return null;
        long channelVersion = channel.GetAttributeValue<long>(Version);

        if (!HasOriginalCreateAudit(service, draftId, created, origin, ct) ||
            ReadRow(service, Draft, draftId, ct, Version)?.GetAttributeValue<long>(Version) != draftVersion ||
            ReadRow(service, Approval, approvalId, ct, Version)?.GetAttributeValue<long>(Version) != approvalVersion ||
            ReadRow(service, Channel, scope.ChannelId, ct, Version)?.GetAttributeValue<long>(Version) != channelVersion)
            return null;

        return new BulletinRegistrationOrigin(draftId, origin.OperationId, approvalId, viewer.ChurchId, scope.ChannelId,
            viewer.ContactId, scope.Subject, writerId, draftVersion, approvalVersion);
    }

    /// <summary>按正式四欄事件範圍查唯一的 F9，確保反向所指的原單與草稿 Lookup 相符。</summary>
    private static Entity? ReadOriginalApproval(IOrganizationService service, Guid church, Guid draft, Guid approval, CancellationToken ct)
    {
        var query = new QueryExpression(Approval)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_type", "new_subjectentity", "new_subjectid", "new_approverfeature", "statecode", Version)
        };
        var subject = draft.ToString("N");
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("new_type", ConditionOperator.Equal, "memberregistration");
        query.Criteria.AddCondition("new_subjectentity", ConditionOperator.Equal, Draft);
        query.Criteria.AddCondition("new_subjectid", ConditionOperator.Equal, subject);
        ct.ThrowIfCancellationRequested();
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false } || result.Entities.Count != 1)
            return null;
        var row = result.Entities[0];
        return row.LogicalName == Approval && row.Id == approval && Active(row) &&
               Lookup(row, "new_tenantid", "account", church) && row.GetAttributeValue<string>("new_type") == "memberregistration" &&
               row.GetAttributeValue<string>("new_subjectentity") == Draft && row.GetAttributeValue<string>("new_subjectid") == subject &&
               row.GetAttributeValue<string>("new_approverfeature") == RegistrationReviewHandler.Feature ? row : null;
    }

    /// <summary>只讀建立事件，精確核對單一稽核主鍵、建立者與原作業。更新當下同一欄位不能補證歷史來源。</summary>
    private bool HasOriginalCreateAudit(IOrganizationService service, Guid draft, DateTime created,
        RegistrationOriginPayload origin, CancellationToken ct)
    {
        var query = new QueryExpression("audit")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("objectid", "userid", "callinguserid", "createdon", "operation")
        };
        query.Criteria.AddCondition("objectid", ConditionOperator.Equal, draft);
        query.Criteria.AddCondition("operation", ConditionOperator.Equal, 1);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false } || rows.Entities.Count != 1)
            return false;
        var audit = rows.Entities[0];
        if (audit.Id == Guid.Empty || !IsOriginalCreate(audit, audit.Id, draft, created))
            return false;
        var details = service.Execute(new RetrieveAuditDetailsRequest { AuditId = audit.Id });
        ct.ThrowIfCancellationRequested();
        return details is RetrieveAuditDetailsResponse { AuditDetail: AttributeAuditDetail detail } &&
            detail.AuditRecord is { } record && IsOriginalCreate(record, audit.Id, draft, created) &&
            detail.NewValue is { LogicalName: Draft } payload && payload.Id == draft && ParsePayload(payload) == origin;
    }

    /// <summary>不接受代理或不同範圍的稽核。時點固定 UTC，容許稽核提交晚於記錄建立至多一秒。</summary>
    private bool IsOriginalCreate(Entity row, Guid audit, Guid draft, DateTime created) =>
        row.LogicalName == "audit" && row.Id == audit && Lookup(row, "objectid", Draft, draft) &&
        Lookup(row, "userid", "systemuser", writerId) && row.GetAttributeValue<EntityReference>("callinguserid") is null &&
        row.GetAttributeValue<OptionSetValue>("operation") is { Value: 1 } &&
        row.GetAttributeValue<DateTime?>("createdon") is { Kind: DateTimeKind.Utc } audited &&
        audited >= created && audited - created <= TimeSpan.FromSeconds(1);

    /// <summary>以有界欄位及正式主鍵讀單列，不快取 SDK 的可變 Entity。</summary>
    private static Entity? ReadRow(IOrganizationService service, string table, Guid id, CancellationToken ct,
        params string[] columns)
    {
        ct.ThrowIfCancellationRequested();
        var row = service.Retrieve(table, id, new ColumnSet(columns));
        ct.ThrowIfCancellationRequested();
        return row?.LogicalName == table && row.Id == id ? row : null;
    }

    /// <summary>固定 Lookup 比對正式表名與主鍵。</summary>
    private static bool Lookup(Entity row, string column, string entity, Guid id) =>
        row.GetAttributeValue<EntityReference>(column) is { } reference && reference.LogicalName == entity && reference.Id == id;

    /// <summary>缺啟用狀態不參與本人通知。</summary>
    private static bool Active(Entity row) => row.GetAttributeValue<OptionSetValue>("statecode") is { Value: 0 };

    /// <summary>只投影必要的原始識別。解析異常視為缺證，不輸出原欄位或例外內容。</summary>
    private static RegistrationOriginPayload? ParsePayload(Entity row)
    {
        if (row.GetAttributeValue<string>(Payload) is not { Length: > 0 and <= 4000 } json)
            return null;
        try
        {
            var payload = JsonSerializer.Deserialize<RegistrationOriginPayload>(json, PayloadOptions);
            return payload is { Version: 1 } && payload.OperationId != Guid.Empty && payload.ChannelId != Guid.Empty ? payload : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>短期純值投影，避免讀回型別保存個資或把正式識別帶入診斷。</summary>
    private sealed record RegistrationOriginPayload(int Version, Guid ChannelId, Guid OperationId)
    {
        /// <summary>只顯示純值投影型別。</summary>
        public override string ToString() => nameof(RegistrationOriginPayload);
    }
}
