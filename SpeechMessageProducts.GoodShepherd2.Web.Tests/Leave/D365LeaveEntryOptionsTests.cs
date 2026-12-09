/*
 * 檔案整體說明
 * 目的與定位：驗證 G3-4 D365LeaveEntryOptions 的唯讀資料隔離及假別未確認邊界。
 * 主要流程：以嚴格 IOrganizationService、固定 goodshepherd20 WhoAmI、合成 Published metadata、Account、StaffProfile 與 Contact 驅動真 adapter。
 * 使用邊界與不變條件：測試不連線 D365、不讀 User Secrets、不存取 LINE／F4／F9。每例只使用一個短期 lease，所有查詢由本例建立，
 * tenant 與 Contact 識別必須精確比對；代理人只可來自本人 StaffProfile 明確設定的 Lookup。未確認的 GS-D8 假別集合必須保持空集合。
 * 故障注入與資源生命週期：覆蓋跨教會本人／代理 Contact、重複有效 Profile、Active key 未就緒及有效同教會代理人；lease 在成功時恰好 Dispose，失敗時先 MarkFaulted 再 Dispose。
 * 決定性斷言：讀回教會／申請者、空假別、代理正式 ID 與同教會名稱，並檢查 TopCount、過濾條件、未查詢全體會友及零假別表讀取。
 * 此 SDK 替身證明離線映射，不代表 D365 實機、假別核准、請假交易或 LiveGS2 驗收。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>保護 G3-4 選項端點只讀固定測試教會及驗證後 StaffProfile，並在權威資料不完整時拒絕發布。</summary>
public sealed class D365LeaveEntryOptionsTests
{
    /// <summary>供同一測試組件的 Kestrel 案例沿用，確保 F6 scope 與 SDK 假資料使用同一測試教會主鍵。</summary>
    internal static readonly Guid TenantId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    /// <summary>供同一測試組件的 Kestrel 案例沿用，避免以其他教會同工識別呼叫嚴格 SDK 替身。</summary>
    internal static readonly Guid ApplicantId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid DeputyId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");
    private static readonly Guid ApplicantProfileId = Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd");
    private static readonly Guid DeputyProfileId = Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee");

    /// <summary>有效代理只由申請者同教會 Profile Lookup 指定，未確認的 GS-D8 類型保持不可選。</summary>
    [Fact]
    public async Task ReadAsync_ReturnsConfiguredSameTenantDeputy_AndNoUnconfirmedTypes()
    {
        QueryExpression? applicantQuery = null;
        QueryExpression? deputyQuery = null;
        var service = CreateService(query =>
        {
            var contact = AssertCondition<Guid>(query, "new_contactid");
            if (contact == ApplicantId) applicantQuery = query;
            else if (contact == DeputyId) deputyQuery = query;
            else throw new InvalidOperationException("Unexpected contact lookup.");
            var row = Profile(contact, contact == ApplicantId ? ApplicantProfileId : DeputyProfileId,
                contact == ApplicantId ? DeputyId : null);
            return new EntityCollection([row]);
        }, deputyTenantId: TenantId);
        var (manager, lease) = CreateManager(service.Object);
        var source = new D365LeaveEntryOptions(manager.Object);

        var result = await source.ReadAsync(new LeaveActorScope(TenantId, ApplicantId), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(TenantId, result.TenantId);
        Assert.Equal(ApplicantId, result.ApplicantId);
        Assert.Empty(result.Types);
        var deputy = Assert.Single(result.Deputies);
        Assert.Equal(DeputyId, deputy.Id);
        Assert.Equal("核定代理", deputy.DisplayName);
        AssertQuery(applicantQuery!, ApplicantId);
        AssertQuery(deputyQuery!, DeputyId);
        service.Verify(value => value.Retrieve("new_leavetype", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        service.Verify(value => value.RetrieveMultiple(It.Is<QueryBase>(query =>
            Assert.IsType<QueryExpression>(query).EntityName == "new_leavetype")), Times.Never);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>Applicant Contact 的 parentcustomerid 不符時不發布選項，且故障租約必定標記並歸還。</summary>
    [Fact]
    public async Task ReadAsync_CrossTenantApplicantContact_FailsClosed()
    {
        var service = CreateService(query => new EntityCollection(
            [Profile(ApplicantId, ApplicantProfileId, null)]), applicantTenantId: Guid.NewGuid());
        var (manager, lease) = CreateManager(service.Object);
        var source = new D365LeaveEntryOptions(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            source.ReadAsync(new LeaveActorScope(TenantId, ApplicantId), CancellationToken.None));

        service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>同一教會與本人若出現兩筆啟用 StaffProfile，必須拒絕發布而不得依顯示欄位任選一筆。</summary>
    [Fact]
    public async Task ReadAsync_DuplicateActiveProfiles_FailsBeforePublishing()
    {
        var service = CreateService(query => new EntityCollection(
        [
            Profile(ApplicantId, ApplicantProfileId, null),
            Profile(ApplicantId, Guid.Parse("ffffffff-ffff-4fff-8fff-ffffffffffff"), null)
        ]));
        var (manager, lease) = CreateManager(service.Object);
        var source = new D365LeaveEntryOptions(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            source.ReadAsync(new LeaveActorScope(TenantId, ApplicantId), CancellationToken.None));

        service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
        service.Verify(value => value.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>代理人即使由本人正式 Lookup 指定，仍須在讀回時屬於同一教會。</summary>
    [Fact]
    public async Task ReadAsync_CrossTenantDeputy_FailsClosed()
    {
        var service = CreateService((query) =>
        {
            var contactId = AssertCondition<Guid>(query, "new_contactid");
            return new EntityCollection([Profile(contactId,
                contactId == ApplicantId ? ApplicantProfileId : DeputyProfileId,
                contactId == ApplicantId ? DeputyId : null)]);
        }, deputyTenantId: Guid.NewGuid());
        var (manager, lease) = CreateManager(service.Object);
        var source = new D365LeaveEntryOptions(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            source.ReadAsync(new LeaveActorScope(TenantId, ApplicantId), CancellationToken.None));

        service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Exactly(2));
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>未啟用 Active StaffProfile 替代鍵時，adapter 在任何 Account 或業務資料查詢前拒絕。</summary>
    [Fact]
    public async Task ReadAsync_PendingStaffAlternateKey_FailsBeforeDataRead()
    {
        var metadata = Metadata();
        SetMetadata(metadata["new_staffprofile"].Keys![0], nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Pending);
        var service = CreateService(_ => throw new InvalidOperationException("No business query is permitted."), metadata);
        var (manager, lease) = CreateManager(service.Object);
        var source = new D365LeaveEntryOptions(manager.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            source.ReadAsync(new LeaveActorScope(TenantId, ApplicantId), CancellationToken.None));

        service.Verify(value => value.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        service.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>建立固定測試組織 SDK 並只提供本案例核定的 Published metadata。</summary>
    internal static Mock<IOrganizationService> CreateService(
        Func<QueryExpression, EntityCollection> staffRows,
        Dictionary<string, EntityMetadata>? metadata = null,
        Guid? applicantTenantId = null,
        Guid? deputyTenantId = null,
        Entity? liffActor = null)
    {
        metadata ??= Metadata();
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is WhoAmIRequest)
                return Identity();
            if (request is RetrieveEntityRequest retrieve && metadata.TryGetValue(retrieve.LogicalName, out var entity))
            {
                Assert.False(retrieve.RetrieveAsIfPublished);
                return MetadataResponse(entity);
            }
            throw new InvalidOperationException("Unexpected organization request.");
        });
        service.Setup(value => value.Retrieve("account", TenantId, It.IsAny<ColumnSet>()))
            .Returns(new Entity("account", TenantId)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            });
        service.Setup(value => value.Retrieve("contact", ApplicantId, It.IsAny<ColumnSet>()))
            .Returns(ContactRow(ApplicantId, applicantTenantId ?? TenantId, "申請同工"));
        service.Setup(value => value.Retrieve("contact", DeputyId, It.IsAny<ColumnSet>()))
            .Returns(ContactRow(DeputyId, deputyTenantId ?? TenantId, "核定代理"));
        service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase request) =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            if (query.EntityName == "contact" && liffActor is not null)
                return new EntityCollection([liffActor]);
            Assert.Equal("new_staffprofile", query.EntityName);
            Assert.Equal(2, query.TopCount);
            var contactId = AssertCondition<Guid>(query, "new_contactid");
            return staffRows(query);
        });
        return service;
    }

    /// <summary>建立含 exact organization identity 的 WhoAmI 回應。</summary>
    private static WhoAmIResponse Identity() => new()
    {
        Results =
        {
            ["OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId,
            ["UserId"] = Guid.Parse("11111111-1111-4111-8111-111111111111"),
            ["BusinessUnitId"] = Guid.Parse("22222222-2222-4222-8222-222222222222")
        }
    };

    /// <summary>建立本案例同工資料列；所有 Lookup 均使用正規 EntityReference。</summary>
    private static Entity Profile(Guid contactId, Guid profileId, Guid? deputyId) => new("new_staffprofile", profileId)
    {
        ["new_tenantid"] = new EntityReference("account", TenantId),
        ["new_contactid"] = new EntityReference("contact", contactId),
        ["new_isemployee"] = new OptionSetValue(100000001),
        ["statecode"] = new OptionSetValue(0),
        ["new_deputycontactid"] = deputyId is { } id ? new EntityReference("contact", id) : null!
    };

    /// <summary>建立同教會或錯教會 Contact，用於證明 adapter 逐人重驗 parentcustomerid。</summary>
    private static Entity ContactRow(Guid id, Guid tenantId, string name) => new("contact", id)
    {
        ["parentcustomerid"] = new EntityReference("account", tenantId),
        ["statecode"] = new OptionSetValue(0),
        ["fullname"] = name
    };

    /// <summary>驗證 query 僅含 exact Tenant／Contact scope、active row filter 及有界結果。</summary>
    private static void AssertQuery(QueryExpression query, Guid contactId)
    {
        Assert.Equal(2, query.TopCount);
        Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_tenantid" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(TenantId));
        Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "new_contactid" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(contactId));
        Assert.Contains(query.Criteria.Conditions, condition => condition.AttributeName == "statecode" &&
            condition.Operator == ConditionOperator.Equal && Assert.Single(condition.Values).Equals(0));
    }

    /// <summary>從精確 SDK 條件中讀出唯一 Guid 值；缺值或重複條件令斷言失敗。</summary>
    private static T AssertCondition<T>(QueryExpression query, string attribute)
    {
        var condition = Assert.Single(query.Criteria.Conditions.Where(item => item.AttributeName == attribute));
        return Assert.IsType<T>(Assert.Single(condition.Values));
    }

    /// <summary>建構包含 Account／Contact／StaffProfile 業務欄位與 Active alternate key 的離線 metadata。</summary>
    internal static Dictionary<string, EntityMetadata> Metadata() => new(StringComparer.Ordinal)
    {
        ["account"] = Entity("account", "accountid", "name",
            [StringField("new_product", 64), ChoiceField("new_istesttenant", 100000001), StateField("statecode", 0)]),
        ["contact"] = Entity("contact", "contactid", "fullname",
            [LookupField("parentcustomerid", ["account", "contact"], required: false), StateField("statecode", 0, 1),
                StringField("fullname", 160)]),
        ["new_staffprofile"] = Entity("new_staffprofile", "new_staffprofileid", "new_name",
            [LookupField("new_tenantid", "account", required: true), LookupField("new_contactid", "contact", required: true),
                LookupField("new_deputycontactid", "contact", required: false), ChoiceField("new_isemployee", 100000000, 100000001),
                StateField("statecode", 0, 1)],
            Key("new_ak_staffprofile", ["new_contactid", "new_tenantid"], EntityKeyIndexStatus.Active))
    };

    /// <summary>建立基本 metadata 並以反射填入 SDK 只讀 metadata 集合。</summary>
    private static EntityMetadata Entity(string logicalName, string primaryId, string primaryName,
        AttributeMetadata[] attributes, EntityKeyMetadata? key = null)
    {
        var entity = new EntityMetadata
        {
            LogicalName = logicalName,
            OwnershipType = OwnershipTypes.UserOwned,
            IsAuditEnabled = new BooleanManagedProperty(true)
        };
        SetMetadata(entity, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(entity, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        SetMetadata(entity, nameof(EntityMetadata.PrimaryNameAttribute), primaryName);
        SetMetadata(entity, nameof(EntityMetadata.Attributes), attributes);
        SetMetadata(entity, nameof(EntityMetadata.Keys), key is null ? Array.Empty<EntityKeyMetadata>() : [key]);
        return entity;
    }

    /// <summary>建立正規字串欄位 metadata。</summary>
    private static StringAttributeMetadata StringField(string name, int maxLength) => new()
    {
        LogicalName = name,
        MaxLength = maxLength
    };

    /// <summary>建立 Lookup 欄位 metadata，並明確限制目標實體。</summary>
    private static LookupAttributeMetadata LookupField(string name, string target, bool required) =>
        LookupField(name, [target], required);

    /// <summary>建立可含多個實體目標的 Lookup 中繼資料，符合標準 Contact parentcustomerid 形狀。</summary>
    private static LookupAttributeMetadata LookupField(string name, string[] targets, bool required) => new()
    {
        LogicalName = name,
        Targets = targets,
        RequiredLevel = new AttributeRequiredLevelManagedProperty(required
            ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None)
    };

    /// <summary>建立包含指定整數值的 local Choice metadata。</summary>
    private static PicklistAttributeMetadata ChoiceField(string name, params int[] values)
    {
        var field = new PicklistAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
        foreach (var value in values)
            field.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
        return field;
    }

    /// <summary>建立 State 欄位中繼資料，避免將標準狀態欄錯當自訂 Picklist。</summary>
    private static StateAttributeMetadata StateField(string name, params int[] values)
    {
        var field = new StateAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
        foreach (var value in values)
            field.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
        return field;
    }

    /// <summary>建立單一 lease manager 並讓每一測試精確斷言 fault 與 Dispose。</summary>
    private static (Mock<IDataverseConnectionManager> Manager, Mock<IClientLease> Lease) CreateManager(IOrganizationService service)
    {
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(service);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
        return (manager, lease);
    }

    /// <summary>建立 SDK RetrieveEntityResponse，metadata 本身不連線任何環境。</summary>
    private static RetrieveEntityResponse MetadataResponse(EntityMetadata metadata)
    {
        var response = new RetrieveEntityResponse();
        response.Results["EntityMetadata"] = metadata;
        return response;
    }

    /// <summary>建立 Dataverse 唯讀屬性的替代鍵中繼資料，供 Active 與 Pending 狀態故障注入。</summary>
    private static EntityKeyMetadata Key(string logicalName, string[] attributes, EntityKeyIndexStatus status)
    {
        var key = new EntityKeyMetadata { LogicalName = logicalName, KeyAttributes = attributes };
        SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), status);
        return key;
    }

    /// <summary>設定 SDK metadata response 的 getter-only 屬性。</summary>
    private static void SetMetadata(object target, string propertyName, object value) =>
        target.GetType().GetProperty(propertyName)!.SetValue(target, value);
}
