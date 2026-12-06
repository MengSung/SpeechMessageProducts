/*
檔案整體說明
目的與定位：將本教會本人已完成的會友註冊 F9 審核，轉為 G1-9 我的通知。
主要功能與流程：重驗目前 Contact 的教會與 LINE 綁定，讀同一正式會友及原 LINE 主體的註冊草稿。
由原單 Lookup 聯結 F9，確認正式審核、草稿、教會、流程類型及決定時間。比對來源證據中的草稿及 F9 列版本，並確認原 Channel；固定摘要只顯示決定。
使用邊界與維護：只借用入口已驗組織的同步 SDK。本檔無寫入、背景工作或跨請求快取。不讀報名本文、
核退理由、卡片憑證或審核者資訊。所有結果當次派送前都受租約排空及身份重驗，錯配或超量拒絕整批。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Bulletin;
using SpeechMessageProducts.GoodShepherd2.Web.Members;

namespace SpeechMessageProducts.GoodShepherd2.Web.Bulletin;

/// <summary>權威來源確認的原案、原作業、原 Channel 與已驗寫入者。各主鍵與正整數列版本均來自同次權威讀回。</summary>
internal sealed record BulletinRegistrationOrigin(Guid DraftId, Guid OperationId, Guid ApprovalId, Guid ChurchId,
    Guid ChannelId, Guid ContactId, string Subject, Guid WriterId, long DraftVersion, long ApprovalVersion)
{
    /// <summary>來源識別及 LINE 主體僅供本次授權比對，診斷輸出只保留型別。</summary>
    public override string ToString() => nameof(BulletinRegistrationOrigin);
}

/// <summary>用同案受限回執核對原草稿、原作業、雙向 F9、原 Channel 與寫入來源。</summary>
internal interface IBulletinRegistrationOriginAuthority
{
    /// <summary>只借用當次唯讀 SDK。驗證來源後重讀原草稿和 F9 的正式列版本，缺回執、錯配或驗證期間列版本改變回空值，故障保留原錯。</summary>
    BulletinRegistrationOrigin? Read(IOrganizationService service, BulletinNoticeScope scope, Guid draftId, Guid approvalId, CancellationToken ct);
}

/// <summary>從既有 G1-7 草稿及 F9 正式原單取得有權顯示的會友審核結果。</summary>
internal sealed class D365RegistrationApprovalNotices(IBulletinRegistrationOriginAuthority origin) : IBulletinPersonalNoticeSource
{
    private const string Draft = "new_memberdraft";
    private const string Approval = "new_approval";
    private const string ApprovalId = "new_approvalid";
    private const string ApprovalType = "memberregistration";
    private const int Approved = 100000001;
    private const int Rejected = 100000002;

    /// <summary>原 F9 核准及退回皆以正式審核主鍵識別，不把草稿或審核狀態標成其他通知。</summary>
    public MyNoticeKind Kind => MyNoticeKind.ApprovalResult;

    /// <summary>只查目前有效會友且保留正式本人 Lookup 的原單。無法證明時拒絕交付，無法證明本人 Lookup 的舊案不納入查詢。</summary>
    public IReadOnlyList<MyNoticeRow> Read(IOrganizationService service, BulletinNoticeScope scope, DateTimeOffset asOf, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var viewer = scope.Viewer;
        if (viewer.ChurchId == Guid.Empty || viewer.ContactId == Guid.Empty || scope.ChannelId == Guid.Empty)
            throw InvalidNotice();
        var member = service.Retrieve("contact", viewer.ContactId,
            new ColumnSet("parentcustomerid", "new_lineid", "statecode"));
        ct.ThrowIfCancellationRequested();
        if (member is not { LogicalName: "contact" } || member.Id != viewer.ContactId ||
            member.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
            !Same(member.GetAttributeValue<EntityReference>("parentcustomerid"), "account", viewer.ChurchId) ||
            member.GetAttributeValue<string>("new_lineid") is not { Length: 33 } subject || subject[0] != 'U' || subject != scope.Subject ||
            subject.Skip(1).Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw InvalidNotice();

        var rows = service.RetrieveMultiple(BuildQuery(viewer, subject, asOf.UtcDateTime));
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count > MyNoticesQuery.MaximumCandidates)
            throw InvalidNotice();

        var ids = new HashSet<Guid>();
        var drafts = new HashSet<Guid>();
        var notices = new List<MyNoticeRow>(rows.Entities.Count);
        foreach (var row in rows.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (row is not { LogicalName: Draft } || row.Id == Guid.Empty || !drafts.Add(row.Id) ||
                row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 } ||
                !Same(row.GetAttributeValue<EntityReference>("new_tenantid"), "account", viewer.ChurchId) ||
                !Same(row.GetAttributeValue<EntityReference>("new_contactid"), "contact", viewer.ContactId) ||
                row.GetAttributeValue<string>("new_lineuserid") != subject ||
                row.GetAttributeValue<long?>("versionnumber") is not > 0 ||
                Proof(row, "versionnumber") is not long approvalVersion || approvalVersion <= 0 ||
                row.GetAttributeValue<EntityReference>(ApprovalId) is not { LogicalName: Approval, Id: var approvalId } ||
                approvalId == Guid.Empty || !ids.Add(approvalId) || !Equals(Proof(row, ApprovalId), approvalId) ||
                !Same(Proof(row, "new_tenantid"), "account", viewer.ChurchId) ||
                !Equals(Proof(row, "new_type"), ApprovalType) || !Equals(Proof(row, "new_subjectentity"), Draft) ||
                !Equals(Proof(row, "new_subjectid"), row.Id.ToString("N")) ||
                !Equals(Proof(row, "new_approverfeature"), RegistrationReviewHandler.Feature) ||
                Proof(row, "statecode") is not OptionSetValue { Value: 0 } ||
                Proof(row, "new_status") is not OptionSetValue { Value: Approved or Rejected } status ||
                Proof(row, "new_decidedat") is not DateTime { Kind: DateTimeKind.Utc } decided || decided > asOf.UtcDateTime)
                throw InvalidNotice();

            var evidence = origin.Read(service, scope, row.Id, approvalId, ct);
            ct.ThrowIfCancellationRequested();
            if (evidence is null || evidence.DraftId != row.Id || evidence.ApprovalId != approvalId ||
                evidence.ChurchId != viewer.ChurchId || evidence.ChannelId != scope.ChannelId ||
                evidence.ContactId != viewer.ContactId || evidence.Subject != subject ||
                evidence.OperationId == Guid.Empty || evidence.WriterId == Guid.Empty ||
                evidence.DraftVersion != row.GetAttributeValue<long>("versionnumber") || evidence.ApprovalVersion != approvalVersion)
                throw InvalidNotice();

            notices.Add(new MyNoticeRow(approvalId, viewer.ChurchId, viewer.ContactId, Kind,
                status.Value == Approved ? "會友註冊審核已核准" : "會友註冊審核已退回", decided));
        }

        return notices.AsReadOnly();
    }

    /// <summary>以同教會、正式本人、LINE 主體及固定 F9 流程限制 SDK 查詢，欄位不含識別憑證或原表單。</summary>
    private static QueryExpression BuildQuery(BulletinViewer viewer, string subject, DateTime asOf)
    {
        var query = new QueryExpression(Draft)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_lineuserid", ApprovalId, "statecode", "versionnumber"),
            TopCount = MyNoticesQuery.MaximumCandidates + 1
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, viewer.ChurchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, viewer.ContactId);
        query.Criteria.AddCondition("new_lineuserid", ConditionOperator.Equal, subject);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var approval = query.AddLink(Approval, ApprovalId, ApprovalId, JoinOperator.Inner);
        approval.EntityAlias = "approval";
        approval.Columns = new ColumnSet(ApprovalId, "new_tenantid", "new_type", "new_subjectentity", "new_subjectid",
            "new_approverfeature", "new_status", "new_decidedat", "statecode", "versionnumber");
        approval.LinkCriteria.AddCondition("new_tenantid", ConditionOperator.Equal, viewer.ChurchId);
        approval.LinkCriteria.AddCondition("new_type", ConditionOperator.Equal, ApprovalType);
        approval.LinkCriteria.AddCondition("new_subjectentity", ConditionOperator.Equal, Draft);
        approval.LinkCriteria.AddCondition("new_approverfeature", ConditionOperator.Equal, RegistrationReviewHandler.Feature);
        approval.LinkCriteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        approval.LinkCriteria.AddCondition("new_status", ConditionOperator.In, Approved, Rejected);
        approval.LinkCriteria.AddCondition("new_decidedat", ConditionOperator.LessEqual, asOf);
        return query;
    }

    /// <summary>聯結欄必須同時吻合預期實體及原屬性，錯配不得參與投影。</summary>
    private static object? Proof(Entity row, string name) =>
        row.GetAttributeValue<AliasedValue>("approval." + name) is { EntityLogicalName: Approval } field &&
        field.AttributeLogicalName == name ? field.Value : null;

    /// <summary>比較正式 Lookup 的實體名及識別，主鍵相同但型別不同時拒絕。</summary>
    private static bool Same(object? value, string entity, Guid id) =>
        value is EntityReference reference && reference.LogicalName == entity && reference.Id == id;

    /// <summary>固定診斷，不輸出原列、審核本文或會友資料。</summary>
    private static InvalidOperationException InvalidNotice() => new("本人審核通知缺少可證明的正式歸屬或原單資料。");
}
