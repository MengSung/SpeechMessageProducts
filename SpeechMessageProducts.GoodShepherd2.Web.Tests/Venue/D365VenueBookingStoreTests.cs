/*
 * 檔案整體說明
 * 目的與定位：保護 G3-2 Dataverse 候選資料端將場地預約與全系列時段鎖提交為單一原子交易。
 * 主要流程：用純 Core 快照建立一筆多週、多格候選，檢查產生的 ExecuteTransactionRequest
 * 同時包含唯一預約列、每一個場地／時段鎖以及可由原始教會、申請人和請求鍵回查的持久業務鍵。
 * 合成 Published metadata 涵蓋申請人 Lookup 選填與必填兩種已發布形狀，並驗證正式建立仍明寫同教會 Contact。
 * 使用邊界與不變條件：測試只用合成 GUID 和候選 metadata，不連線 D365、F9、F4 或 LINE；
 * fixture 回傳精確的合成 Published shape，另以欄位缺漏與意圖查閱稽核關閉故障證明業務列讀取與交易前拒絕。
 * 故障注入與決定性斷言：非法跨教會候選必須在交易前拒絕；成功後需以原請求鍵讀回同案，
 * 交易提交後回覆遺失時只能用同鍵恢復；時段唯一鍵衝突時必須沒有部分列留下。每把鎖都須指向
 * 同一正式預約與同教會資源，request key 不可由顯示文字或時段值代替，未知核准選項必須 fail closed。
 * 資源生命週期：只使用合成 IOrganizationService 與短期 lease mock，不連線 D365。各次 SDK lease
 * 由測試 fixture 單次提供並斷言確定 Dispose；結果不保留 SDK Entity、lease、Host 或背景工作。
 */
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using System.Globalization;
using System.ServiceModel;
using Moq;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Venue;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Venue;

/// <summary>驗證候選欄位映射和整個場地系列使用單一 Dataverse 交易。</summary>
public sealed class D365VenueBookingStoreTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid Contact = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb");
    private static readonly Guid Resource = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    /// <summary>兩週各三格的全部鎖、同一父預約及唯一業務鍵必須只出現在一筆 ExecuteTransactionRequest。</summary>
    [Fact]
    public void BuildCreateTransaction_IncludesBookingAndEverySlotLockInOneAtomicRequest()
    {
        var candidate = Candidate();

        ExecuteTransactionRequest transaction = D365VenueBookingStore.BuildCreateTransaction(candidate);

        Assert.Equal(7, transaction.Requests.Count);
        var booking = Assert.Single(transaction.Requests.OfType<CreateRequest>()
            .Where(request => request.Target.LogicalName == "new_venuebooking")).Target;
        Assert.Equal(candidate.Booking.BookingId, booking.Id);
        Assert.Equal(new EntityReference("account", Tenant), booking.GetAttributeValue<EntityReference>("new_tenantid"));
        Assert.Equal(new EntityReference("contact", Contact), booking.GetAttributeValue<EntityReference>("new_requestercontactid"));
        Assert.Equal(candidate.Booking.RequestKey.ToString("D"), booking.GetAttributeValue<string>("new_originalrequestid"));
        Assert.Equal(64, booking.GetAttributeValue<string>("new_requestkey")?.Length);

        var locks = transaction.Requests.OfType<CreateRequest>()
            .Where(request => request.Target.LogicalName == "new_venueslotlock")
            .Select(request => request.Target)
            .ToArray();
        Assert.Equal(candidate.Slots.Count, locks.Length);
        Assert.Equal(candidate.Slots.Select(slot => slot.Value).Order(StringComparer.Ordinal),
            locks.Select(row => row.GetAttributeValue<string>("new_slotkey")).Order(StringComparer.Ordinal));
        Assert.All(locks, row =>
        {
            Assert.Equal(new EntityReference("new_venue", Resource), row.GetAttributeValue<EntityReference>("new_venueid"));
            Assert.Equal(new EntityReference("new_venuebooking", candidate.Booking.BookingId),
                row.GetAttributeValue<EntityReference>("new_bookingid"));
        });
    }

    /// <summary>以待簽核預約驗證原子交易含一筆待處理意圖，初建時沒有工作者取得租約。</summary>
    [Fact]
    public void IntentContract_NewIntentIsPendingInBookingTransaction()
    {
        var candidate = Candidate();
        var booking = candidate.Booking;
        var intent = new VenueIntent(VenueIntentKind.OpenApproval, Tenant, booking.BookingId, booking.Version);
        var transaction = D365VenueBookingStore.BuildCreateTransaction(candidate with { Intents = [intent] });
        var row = Assert.Single(transaction.Requests.OfType<CreateRequest>()
            .Where(request => request.Target.LogicalName == "new_venueintent")).Target;
        Assert.Equal(100000000, row.GetAttributeValue<OptionSetValue>("new_status")?.Value);
        Assert.False(row.Contains("new_leaseexpireson"));
    }

    /// <summary>
    /// 故障注入將 Published requester Lookup 的 RequiredLevel 設為 None，重現 goodshepherd20 現場欄型。
    /// 確認 metadata gate 接受原結構，同時交易仍寫入已驗證的同教會 Contact，鍵讀回成功且 lease 確定 Dispose。
    /// </summary>
    [Fact]
    public async Task TryCreateAsync_OptionalPublishedRequesterLookupStillWritesVerifiedContact()
    {
        var fixture = CreateFixture(optionalRequesterLookup: true);

        var result = await fixture.Store.TryCreateAsync(Candidate(), CancellationToken.None);

        Assert.Equal(VenueBookingOutcome.Created, result.Outcome);
        var transaction = Assert.Single(fixture.Transactions);
        var row = Assert.Single(transaction.Requests.OfType<CreateRequest>()
            .Where(request => request.Target.LogicalName == "new_venuebooking")).Target;
        Assert.Equal(new EntityReference("contact", Contact),
            row.GetAttributeValue<EntityReference>("new_requestercontactid"));
        Assert.Equal(result.Booking?.BookingId, row.Id);
        var lease = Assert.Single(fixture.Leases);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>重現查閱稽核關閉與派送欄缺漏，核對只讀結構即拒絕、零交易且租約釋放。</summary>
    [Theory]
    [InlineData("new_tenantid", null)]
    [InlineData("new_bookingid", null)]
    [InlineData(null, "new_venueintent.new_status")]
    [InlineData(null, "new_venueintent.new_leaseexpireson")]
    public async Task IntentContract_IncompletePublicationRejectsBeforeRows(string? unaudited, string? missing)
    {
        var fixture = CreateFixture(unauditedIntentLookup: unaudited, missingPublishedField: missing);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.TryCreateAsync(Candidate(), CancellationToken.None));
        fixture.Service.Verify(s => s.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(s => s.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Transactions);
        Assert.Single(fixture.Leases).Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>租戶與預約候選不一致時不得建立含跨教會 Lookup 的交易候選。</summary>
    [Fact]
    public void BuildCreateTransaction_CrossTenantCandidateIsRejectedBeforeSdkWrite()
    {
        var candidate = Candidate() with
        {
            Booking = Candidate().Booking with { TenantId = Guid.NewGuid() }
        };

        Assert.Throws<ArgumentException>(() => D365VenueBookingStore.BuildCreateTransaction(candidate));
    }

    /// <summary>缺少正式場地政策欄時，metadata gate 必須先拒絕，不能查教會或場地資料列。</summary>
    [Fact]
    public async Task ReadPolicyAsync_MissingPublishedFieldFailsBeforeBusinessRows()
    {
        var fixture = CreateFixture(missingPublishedField: "new_venue.new_holdhours");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.ReadPolicyAsync(new VenueActor(Tenant, Contact), Resource, CancellationToken.None));

        fixture.Service.Verify(service => service.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.Retrieve("new_venue", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Transactions);
        var lease = Assert.Single(fixture.Leases);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>替代鍵欄序不符時，在任何教會或場地列查詢前拒絕服務。</summary>
    [Fact]
    public async Task ReadPolicyAsync_VenueActiveKeyOrderMismatchFailsBeforeBusinessRows()
    {
        var fixture = CreateFixture(reverseVenueKey: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.ReadPolicyAsync(new VenueActor(Tenant, Contact), Resource, CancellationToken.None));

        fixture.Service.Verify(service => service.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.Retrieve("new_venue", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Transactions);
    }

    /// <summary>durable intent 實體未發布時，整個預約／時段鎖交易須在任何業務資料讀取前拒絕。</summary>
    [Fact]
    public async Task TryCreateAsync_MissingPublishedIntentEntityFailsBeforeBusinessRowsOrTransaction()
    {
        var fixture = CreateFixture(omitIntentEntity: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.TryCreateAsync(Candidate(), CancellationToken.None));

        fixture.Service.Verify(service => service.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.Retrieve("new_venue", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Transactions);
        Assert.Empty(fixture.CommittedRows);
        var lease = Assert.Single(fixture.Leases);
        lease.Verify(value => value.MarkFaulted(), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
    }

    /// <summary>建立候選重用相同業務請求但變更正式案件 ID 時，仍以同一請求鍵識別而不依賴顯示欄位。</summary>
    [Fact]
    public void BuildCreateTransaction_RequestKeyIsStableAcrossCandidatePrimaryIds()
    {
        var first = Candidate();
        var second = first with { Booking = first.Booking with { BookingId = Guid.NewGuid() } };

        var firstBooking = Assert.Single(D365VenueBookingStore.BuildCreateTransaction(first).Requests
            .OfType<CreateRequest>().Where(request => request.Target.LogicalName == "new_venuebooking")).Target;
        var secondBooking = Assert.Single(D365VenueBookingStore.BuildCreateTransaction(second).Requests
            .OfType<CreateRequest>().Where(request => request.Target.LogicalName == "new_venuebooking")).Target;

        Assert.Equal(firstBooking.GetAttributeValue<string>("new_requestkey"),
            secondBooking.GetAttributeValue<string>("new_requestkey"));
        Assert.NotEqual(firstBooking.Id, secondBooking.Id);
    }

    /// <summary>合成 SDK 接受單一完整交易後，資料端只在原業務鍵讀回相符預約時回報建立成功。</summary>
    [Fact]
    public async Task TryCreateAsync_AtomicCreateReadsBackOriginalBookingAndReleasesLease()
    {
        var candidate = Candidate();
        var fixture = CreateFixture();

        VenueStoreCreateResult result = await fixture.Store.TryCreateAsync(candidate, CancellationToken.None);

        Assert.NotEmpty(fixture.Leases);
        Assert.Equal(VenueBookingOutcome.Created, result.Outcome);
        Assert.Equal(candidate.Booking.RequestKey, result.Booking?.RequestKey);
        Assert.Single(fixture.Transactions);
        Assert.Equal(7, fixture.Transactions[0].Requests.Count);
        Assert.Collection(fixture.CommittedRows,
            row => Assert.Equal("new_venuebooking", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName));
        var lease = Assert.Single(fixture.Leases);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>既有 booking Lookup 可維持選填；新交易仍須逐把鎖寫入原父預約並原子提交。</summary>
    [Fact]
    public async Task TryCreateAsync_OptionalPublishedBookingLookupStillWritesEveryParentReference()
    {
        var candidate = Candidate();
        var fixture = CreateFixture(optionalBookingLookup: true);

        VenueStoreCreateResult result = await fixture.Store.TryCreateAsync(candidate, CancellationToken.None);

        Assert.Equal(VenueBookingOutcome.Created, result.Outcome);
        var transaction = Assert.Single(fixture.Transactions);
        var lockCreates = transaction.Requests.OfType<CreateRequest>()
            .Select(request => request.Target)
            .Where(target => target.LogicalName == "new_venueslotlock")
            .ToArray();
        Assert.Equal(candidate.Slots.Count, lockCreates.Length);
        Assert.All(lockCreates, target => Assert.Equal(candidate.Booking.BookingId,
            target.GetAttributeValue<EntityReference>("new_bookingid")?.Id));
    }

    /// <summary>交易已完整提交但呼叫回覆遺失時，只允許依原申請鍵讀回同案並排空故障租約。</summary>
    [Fact]
    public async Task TryCreateAsync_LostAcknowledgementRecoversSameRequestWithoutResubmitting()
    {
        var candidate = Candidate();
        var fixture = CreateFixture(_ => throw new IOException("Synthetic acknowledgement loss."), persistBeforeCallback: true);

        VenueStoreCreateResult result = await fixture.Store.TryCreateAsync(candidate, CancellationToken.None);

        Assert.Equal(VenueBookingOutcome.Created, result.Outcome);
        Assert.Equal(candidate.Booking.RequestKey, result.Booking?.RequestKey);
        Assert.Single(fixture.Transactions);
        Assert.Collection(fixture.CommittedRows,
            row => Assert.Equal("new_venuebooking", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName),
            row => Assert.Equal("new_venueslotlock", row.LogicalName));
        Assert.Equal(2, fixture.Leases.Count);
        fixture.Leases[0].Verify(lease => lease.MarkFaulted(), Times.Once);
        fixture.Leases[0].Verify(lease => lease.Dispose(), Times.Once);
        fixture.Leases[1].Verify(lease => lease.MarkFaulted(), Times.Never);
        fixture.Leases[1].Verify(lease => lease.Dispose(), Times.Once);
    }

    /// <summary>第二個時段鎖遇唯一鍵競爭時，Dataverse 交易錯誤不得留下其他時段或父案列。</summary>
    [Fact]
    public async Task TryCreateAsync_SlotLockConflictLeavesNoPartialRowsAndReleasesLease()
    {
        var candidate = Candidate();
        var fixture = CreateFixture(_ => throw new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault
        {
            FaultedRequestIndex = 2,
            ErrorCode = unchecked((int)0x80060892)
        }));

        VenueStoreCreateResult result = await fixture.Store.TryCreateAsync(candidate, CancellationToken.None);

        Assert.Equal(VenueBookingOutcome.Conflict, result.Outcome);
        Assert.Single(fixture.Transactions);
        Assert.Equal(7, fixture.Transactions[0].Requests.Count);
        Assert.Empty(fixture.CommittedRows);
        Assert.Single(fixture.Leases);
        fixture.Leases[0].Verify(lease => lease.Dispose(), Times.Once);
        fixture.Leases[0].Verify(lease => lease.MarkFaulted(), Times.Never);
    }

    /// <summary>已發布 Boolean 核准政策必須依 SDK 原生 bool 值精確映射，不可按 Choice 讀取。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ReadPolicyAsync_BooleanApprovalValueMapsToCorePolicy(bool approvalRequired, bool expected)
    {
        var fixture = CreateFixture(approvalRequired: approvalRequired);

        VenueResourcePolicy? policy = await fixture.Store.ReadPolicyAsync(
            new VenueActor(Tenant, Contact), Resource, CancellationToken.None);

        Assert.NotNull(policy);
        Assert.Equal(expected, policy.NeedsApproval);
        Assert.Empty(fixture.Transactions);
        Assert.Empty(fixture.CommittedRows);
        var lease = Assert.Single(fixture.Leases);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), Times.Never);
    }

    /// <summary>Published metadata 若把 Boolean 政策漂移成 Choice，必須在讀取教會或場地資料前拒絕。</summary>
    [Fact]
    public async Task ReadPolicyAsync_ApprovalMetadataTypeMismatchFailsBeforeBusinessRows()
    {
        var fixture = CreateFixture(approvalMetadataIsBoolean: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.ReadPolicyAsync(new VenueActor(Tenant, Contact), Resource, CancellationToken.None));

        fixture.Service.Verify(service => service.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.Retrieve("new_venue", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never);
        fixture.Service.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        Assert.Empty(fixture.Transactions);
    }

    /// <summary>只建立四個工作包表所需的合成 metadata；不存在實機連線或機器組態讀取。</summary>
    private static EntityMetadata CreatePublishedMetadata(string logicalName, string? missingField,
        bool omitIntentEntity, bool reverseVenueKey, bool optionalBookingLookup, bool approvalMetadataIsBoolean,
        bool optionalRequesterLookup)
    {
        if (logicalName == "new_venueintent" && omitIntentEntity)
            return new EntityMetadata { LogicalName = logicalName };
        var entity = logicalName switch
        {
            "new_venue" => CreateEntity(logicalName, "new_venueid", OwnershipTypes.UserOwned,
            [
                StringField("new_name", 100), StringField("new_code", 50), LookupField("new_tenantid", "account", true),
                IntegerField("new_capacity"), IntegerField("new_bufferminutes"), IntegerField("new_holdhours"),
                IntegerField("new_beforebufferslots"), IntegerField("new_afterbufferslots"),
                IntegerField("new_maximumattendance"), IntegerField("new_maximumquantity"),
                ChoiceField("new_isactive", 100000000, 100000001),
                approvalMetadataIsBoolean ? BooleanField("new_needsapproval") : ChoiceField("new_needsapproval", 100000000, 100000001),
                StateField("statecode", 0, 1)
            ], Key("new_ak_venue", reverseVenueKey
                ? ["new_tenantid", "new_code"]
                : ["new_code", "new_tenantid"])),
            "new_venuebooking" => CreateEntity(logicalName, "new_venuebookingid", OwnershipTypes.UserOwned,
            [
                StringField("new_name", 100), StringField("new_purpose", 200), StringField("new_requestkey", 64),
                StringField("new_originalrequestid", 36), LookupField("new_tenantid", "account", true),
                LookupField("new_venueid", "new_venue", true),
                LookupField("new_requestercontactid", "contact", !optionalRequesterLookup),
                LookupField("new_approvalid", "new_approval", false), DateField("new_starton"), DateField("new_endon"),
                DateField("new_holdexpireson"), ChoiceField("new_bookingstatus", 100000000, 100000001, 100000002,
                    100000003, 100000004, 100000005), StringField("new_approvalversion", 19),
                IntegerField("new_escalationstage"), IntegerField("new_attendance"), IntegerField("new_quantity"),
                IntegerField("new_weeklyoccurrences"), StateField("statecode", 0, 1)
            ], Key("new_ak_venuebooking", ["new_requestkey"])),
            "new_venueslotlock" => CreateEntity(logicalName, "new_venueslotlockid", OwnershipTypes.OrganizationOwned,
            [
                StringField("new_name", 100), StringField("new_slotkey", 12),
                LookupField("new_venueid", "new_venue", true),
                LookupField("new_bookingid", "new_venuebooking", !optionalBookingLookup)
            ], Key("new_ak_venueslotlock", ["new_slotkey", "new_venueid"])),
            "new_venueintent" => CreateEntity(logicalName, "new_venueintentid", OwnershipTypes.UserOwned,
            [
                StringField("new_name", 100), StringField("new_operationkey", 64),
                LookupField("new_tenantid", "account", true), LookupField("new_bookingid", "new_venuebooking", true),
                ChoiceField("new_intentkind", 100000000, 100000001, 100000002, 100000003, 100000004, 100000005,
                    100000006, 100000007), StringField("new_bookingversion", 19),
                ChoiceField("new_status", 100000000, 100000001, 100000002, 100000003),
                DateField("new_leaseexpireson")
            ], Key("new_ak_venueintent", ["new_operationkey"])),
            _ => throw new InvalidOperationException($"Unexpected synthetic metadata request for '{logicalName}'.")
        };

        if (missingField is not null)
        {
            var separator = missingField.IndexOf('.', StringComparison.Ordinal);
            if (separator >= 0 && missingField[..separator] == logicalName)
            {
                var fieldName = missingField[(separator + 1)..];
                SetMetadata(entity, nameof(EntityMetadata.Attributes),
                    entity.Attributes!.Where(attribute => attribute.LogicalName != fieldName).ToArray());
            }
        }
        return entity;
    }

    /// <summary>建立主鍵、名稱、擁有者、稽核、並行與替代鍵metadata，供 adapter gate 做精確比對。</summary>
    private static EntityMetadata CreateEntity(string logicalName, string primaryId, OwnershipTypes ownership,
        AttributeMetadata[] attributes, EntityKeyMetadata key)
    {
        var entity = new EntityMetadata
        {
            LogicalName = logicalName,
            OwnershipType = ownership,
            IsAuditEnabled = new BooleanManagedProperty(true)
        };
        SetMetadata(entity, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        SetMetadata(entity, nameof(EntityMetadata.PrimaryNameAttribute), "new_name");
        SetMetadata(entity, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        SetMetadata(entity, nameof(EntityMetadata.Attributes), attributes);
        SetMetadata(entity, nameof(EntityMetadata.Keys), new[] { key });
        return entity;
    }

    /// <summary>建立合成字串欄位metadata。</summary>
    private static StringAttributeMetadata StringField(string name, int length) => new()
    {
        LogicalName = name,
        MaxLength = length
    };

    /// <summary>建立指定目標與 RequiredLevel 的 Lookup metadata。</summary>
    private static LookupAttributeMetadata LookupField(string name, string target, bool required) => new()
    {
        LogicalName = name,
        Targets = [target],
        RequiredLevel = new AttributeRequiredLevelManagedProperty(required
            ? AttributeRequiredLevel.ApplicationRequired : AttributeRequiredLevel.None)
    };

    /// <summary>建立合成整數欄位metadata。</summary>
    private static IntegerAttributeMetadata IntegerField(string name) => new() { LogicalName = name };

    /// <summary>建立原生 Dataverse Boolean 欄位 metadata，避免測試替身把型別漂移掩蓋掉。</summary>
    private static BooleanAttributeMetadata BooleanField(string name) => new() { LogicalName = name };

    /// <summary>建立符合候選 UTC 轉換契約的 UserLocal 時間欄位metadata。</summary>
    private static DateTimeAttributeMetadata DateField(string name) => new()
    {
        LogicalName = name,
        DateTimeBehavior = DateTimeBehavior.UserLocal,
        Format = DateTimeFormat.DateAndTime
    };

    /// <summary>建立包含已知業務值的合成 Picklist metadata。</summary>
    private static PicklistAttributeMetadata ChoiceField(string name, params int[] values)
    {
        var field = new PicklistAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
        foreach (var value in values)
            field.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
        return field;
    }

    /// <summary>建立標準 State 欄位metadata，不把狀態映射成自訂 Choice。</summary>
    private static StateAttributeMetadata StateField(string name, params int[] values)
    {
        var field = new StateAttributeMetadata { LogicalName = name, OptionSet = new OptionSetMetadata() };
        foreach (var value in values)
            field.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
        return field;
    }

    /// <summary>建立 Active key metadata，精確保留替代鍵欄序。</summary>
    private static EntityKeyMetadata Key(string name, string[] attributes)
    {
        var key = new EntityKeyMetadata { LogicalName = name, KeyAttributes = attributes };
        SetMetadata(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
        return key;
    }

    /// <summary>設定 SDK metadata getter-only 屬性。</summary>
    private static void SetMetadata(object target, string propertyName, object value) =>
        target.GetType().GetProperty(propertyName)!.SetValue(target, value);

    /// <summary>包裝純合成 metadata 為 RetrieveEntityResponse。</summary>
    private static RetrieveEntityResponse MetadataResponse(EntityMetadata metadata)
    {
        var response = new RetrieveEntityResponse();
        response.Results["EntityMetadata"] = metadata;
        return response;
    }

    /// <summary>建構只存在於程序記憶體的 SDK fixture；交易回呼可精確注入提交前後的結果。</summary>
    private static SyntheticFixture CreateFixture(Action<ExecuteTransactionRequest>? onTransaction = null,
        bool persistBeforeCallback = false, bool approvalRequired = true, string? missingPublishedField = null,
        bool approvalMetadataIsBoolean = true,
        bool omitIntentEntity = false, bool reverseVenueKey = false, bool optionalBookingLookup = true,
        string? unauditedIntentLookup = null, bool optionalRequesterLookup = false)
    {
        var committedRows = new List<Entity>();
        var transactions = new List<ExecuteTransactionRequest>();
        var leases = new List<Mock<IClientLease>>();
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) =>
        {
            if (request is RetrieveEntityRequest retrieve)
            {
                var metadata = CreatePublishedMetadata(retrieve.LogicalName, missingPublishedField,
                    omitIntentEntity, reverseVenueKey, optionalBookingLookup, approvalMetadataIsBoolean,
                    optionalRequesterLookup);
                if (metadata.LogicalName == "new_venueintent" && metadata.Attributes is not null)
                    foreach (var lookup in metadata.Attributes.OfType<LookupAttributeMetadata>())
                        lookup.IsAuditEnabled = new BooleanManagedProperty(lookup.LogicalName != unauditedIntentLookup);
                return MetadataResponse(metadata);
            }
            if (request is WhoAmIRequest) return new WhoAmIResponse
            {
                Results =
                {
                    ["OrganizationId"] = Organization,
                    ["UserId"] = Guid.Parse("99999999-9999-4999-8999-999999999999"),
                    ["BusinessUnitId"] = Guid.Parse("88888888-8888-4888-8888-888888888888")
                }
            };
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            transactions.Add(transaction);
            if (persistBeforeCallback) Persist(transaction);
            onTransaction?.Invoke(transaction);
            if (!persistBeforeCallback) Persist(transaction);
            return new ExecuteTransactionResponse();
        });
        service.Setup(value => value.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns((string logicalName, Guid id, ColumnSet _) => (logicalName, id) switch
            {
                ("account", var accountId) when accountId == Tenant => new Entity("account", Tenant)
                {
                    ["new_product"] = "GoodShepherd2",
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["statecode"] = new OptionSetValue(0)
                },
                ("contact", var contactId) when contactId == Contact => new Entity("contact", Contact)
                {
                    ["parentcustomerid"] = new EntityReference("account", Tenant),
                    ["statecode"] = new OptionSetValue(0)
                },
                ("new_venue", var resourceId) when resourceId == Resource => new Entity("new_venue", Resource)
                {
                    ["new_tenantid"] = new EntityReference("account", Tenant),
                    ["new_capacity"] = 100,
                    ["new_bufferminutes"] = 0,
                    ["new_isactive"] = new OptionSetValue(100000001),
                    ["new_needsapproval"] = approvalRequired,
                    ["new_holdhours"] = 24,
                    ["new_beforebufferslots"] = 0,
                    ["new_afterbufferslots"] = 0,
                    ["new_maximumattendance"] = 100,
                    ["new_maximumquantity"] = 2,
                    ["statecode"] = new OptionSetValue(0),
                    ["versionnumber"] = 1L
                },
                _ => throw new InvalidOperationException("Unexpected synthetic SDK retrieve.")
            });
        service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase queryBase) =>
        {
            var query = Assert.IsType<QueryExpression>(queryBase);
            if (query.EntityName != "new_venuebooking")
                throw new InvalidOperationException("Unexpected synthetic SDK query.");
            return new EntityCollection(committedRows.Where(row => row.LogicalName == "new_venuebooking").ToArray());
        });

        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
        {
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(service.Object);
            lease.Setup(value => value.MarkFaulted());
            lease.Setup(value => value.Dispose());
            leases.Add(lease);
            return lease.Object;
        });
        var deployment = new SchedulingOptions("GoodShepherd2", Organization,
            "Server=synthetic.invalid;Database=GoodShepherd2;Integrated Security=true;Encrypt=true");
        return new SyntheticFixture(new D365VenueBookingStore(manager.Object, deployment), leases, transactions,
            committedRows, service);

        void Persist(ExecuteTransactionRequest transaction)
        {
            foreach (var create in transaction.Requests.OfType<CreateRequest>())
            {
                var row = new Entity(create.Target.LogicalName, create.Target.Id);
                foreach (var attribute in create.Target.Attributes) row[attribute.Key] = attribute.Value;
                if (row.LogicalName == "new_venuebooking")
                {
                    row["createdon"] = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
                    row["versionnumber"] = 1L;
                }
                committedRows.Add(row);
            }
        }
    }

    /// <summary>持有各測試自己的 mock、交易紀錄與純記憶體列，避免跨案例殘留可變狀態。</summary>
    private sealed record SyntheticFixture(D365VenueBookingStore Store, List<Mock<IClientLease>> Leases,
        List<ExecuteTransactionRequest> Transactions, List<Entity> CommittedRows,
        Mock<IOrganizationService> Service);

    /// <summary>建立固定雙週候選，所有日期和租戶均為離線純值，供交易欄位測試重複使用。</summary>
    private static VenueCreateCandidate Candidate()
    {
        var booking = new VenueBookingSnapshot(Tenant, Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"), Contact,
            Guid.Parse("eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee"), Resource,
            new DateTimeOffset(2027, 1, 4, 1, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 5, 0, 0, 0, TimeSpan.Zero), 1,
            VenueBookingState.Pending, null, null, 0)
        {
            Purpose = "合成用途",
            Attendance = 12,
            Quantity = 1,
            WeeklyOccurrences = 2,
            CalendarScope = new CalendarScope(Organization, Tenant, Contact, "Asia/Taipei")
        };
        var policy = new VenueResourcePolicy(Tenant, Resource, 1, true, 24, 0, 0, 100, 2,
            new CalendarScope(Organization, Tenant, Contact, "Asia/Taipei"));
        var slots = Array.AsReadOnly(new[]
        {
            SlotKey.FromInstant(booking.StartsAt),
            SlotKey.FromInstant(booking.StartsAt.AddMinutes(30)),
            SlotKey.FromInstant(booking.StartsAt.AddMinutes(60)),
            SlotKey.FromInstant(booking.StartsAt.AddDays(7)),
            SlotKey.FromInstant(booking.StartsAt.AddDays(7).AddMinutes(30)),
            SlotKey.FromInstant(booking.StartsAt.AddDays(7).AddMinutes(60))
        });
        return new VenueCreateCandidate(booking, policy, slots, Array.Empty<VenueIntent>());
    }
}
