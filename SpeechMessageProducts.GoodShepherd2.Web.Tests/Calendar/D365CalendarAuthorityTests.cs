/*
檔案整體說明
目的與定位：驗證 G3-1 唯讀 D365 authority 依 F6 Contact／教會範圍隔離，並在原來源欄或 audience authority 不足時拒絕事件清單。
主要功能與流程：以固定 goodshepherd20 WhoAmI、兩間合成測試教會、兩位 Contact 及 12 月 8 日離線讀回欄鍵形狀建構 SDK。
Viewer 測試讓第二個 actor 提交不屬於其租戶的 Contact，確定不取得任何他教會 scope。Read 測試讓兩個合法 scope 各自
讀取 metadata，注入正式讀回中缺少或長度錯誤的 source kind／String(36) GUID／String(19) version／owner 欄，驗證不回傳合法空清單且不執行資料列查詢。
使用邊界與維護：Moq 僅在測試方法區域模擬 SDK，所有 lease 均由 fixture 計數並在操作返回時 Dispose；測試以合成負向 metadata 驗證 OrganizationOwned、未稽核或無 RowVersion 能力不會進入資料列查詢。測試沒有網路、LINE、D365 寫入或跨測例共享資料。結果只證明離線範圍隔離與 fail-closed，不代表實機 audience、來源交易或 LiveGS2 通過。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>固定組織下驗證 G3-1 viewer 身分與事件來源缺口不會洩漏成合法零資料清單。</summary>
public sealed class D365CalendarAuthorityTests
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>同一 authority 逐次核驗 Contact 與 Account 關係，前一位 actor 的範圍不能替後一位授權。</summary>
    [Fact]
    public async Task ReadViewerAsync_RevalidatesEachActorAndRejectsForeignContact()
    {
        var fixture = new Fixture();
        var first = await fixture.Authority.ReadViewerAsync(new LiffActor(fixture.ContactA, fixture.ChurchA, []), default);
        var foreign = await fixture.Authority.ReadViewerAsync(new LiffActor(fixture.ContactA, fixture.ChurchB, []), default);

        Assert.Equal(new CalendarScope(Organization, fixture.ChurchA, fixture.ContactA, "Asia/Taipei"), first);
        Assert.Null(foreign);
        Assert.Equal(2, fixture.LeaseDisposals);
        Assert.Equal(0, fixture.LeaseFaults);
        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>讀回欄位雖含受眾及 Active event key，但缺來源種類／ID／版次時不得製造完整零筆快照。</summary>
    [Fact]
    public async Task ReadAsync_MissingOriginalSourceIdentity_FailsBeforeAnyEventRowQuery()
    {
        var fixture = new Fixture();
        var requestA = Fixture.Request(fixture.ChurchA, fixture.ContactA);
        var requestB = Fixture.Request(fixture.ChurchB, fixture.ContactB);

        var firstFailure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Authority.ReadAsync(requestA, 500, default));
        var secondFailure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Authority.ReadAsync(requestB, 500, default));

        Assert.Contains("原來源識別或版本", firstFailure.Message, StringComparison.Ordinal);
        Assert.Contains("原來源識別或版本", secondFailure.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(6, fixture.MetadataReads);
        Assert.Equal(2, fixture.LeaseDisposals);
        Assert.Equal(2, fixture.LeaseFaults);
    }

    /// <summary>即使合成補齊來源欄型與既有 Active key，沒有正式 audience resolver 仍拒絕且不查事件列。</summary>
    [Fact]
    public async Task ReadAsync_SourceIdentityWithoutAudienceAuthority_FailsBeforeAnyEventRowQuery()
    {
        var fixture = new Fixture(includeSourceIdentity: true);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Authority.ReadAsync(Fixture.Request(fixture.ChurchA, fixture.ContactA), 500, default));

        Assert.Contains("受眾", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(3, fixture.MetadataReads);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>自訂來源欄的原生 GUID／BigInt 型別不可通過；其字串長度亦須分別精確為 36 與 19。</summary>
    [Theory]
    [InlineData(35, 19)]
    [InlineData(36, 18)]
    public async Task ReadAsync_RejectsNonCanonicalSourceStringLengths(int sourceIdLength, int sourceVersionLength)
    {
        var fixture = new Fixture(includeSourceIdentity: true, sourceIdLength: sourceIdLength,
            sourceVersionLength: sourceVersionLength);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Authority.ReadAsync(Fixture.Request(fixture.ChurchA, fixture.ContactA), 500, default));

        Assert.Contains("原來源識別或版本", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>任一日曆實體缺少個人擁有權、稽核或 RowVersion 時，在任何事件資料列查詢前拒絕。</summary>
    [Theory]
    [InlineData("new_calendarevent", "ownership")]
    [InlineData("new_calendarevent", "audit")]
    [InlineData("new_calendarevent", "concurrency")]
    [InlineData("new_eventreminder", "ownership")]
    [InlineData("new_eventreminder", "audit")]
    [InlineData("new_eventreminder", "concurrency")]
    [InlineData("new_blockeddate", "ownership")]
    [InlineData("new_blockeddate", "audit")]
    [InlineData("new_blockeddate", "concurrency")]
    public async Task ReadAsync_UnsafePublishedTableSettingsFailBeforeAnyEventRowQuery(string table, string fault)
    {
        var fixture = new Fixture();
        fixture.AlterMetadata(table, metadata =>
        {
            switch (fault)
            {
                case "ownership": metadata.OwnershipType = OwnershipTypes.OrganizationOwned; break;
                case "audit": metadata.IsAuditEnabled = new BooleanManagedProperty(false); break;
                case "concurrency":
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!
                        .SetValue(metadata, false);
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(fault));
            }
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Authority.ReadAsync(Fixture.Request(fixture.ChurchA, fixture.ContactA), 500, default));

        Assert.Equal(0, fixture.RowQueries);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(3, fixture.MetadataReads);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>錯誤部署組織在任何 SDK lease 前拒絕，不能借用同一連線池去探測其他組織。</summary>
    [Fact]
    public async Task ReadViewerAsync_WrongDeploymentOrganizationDoesNotAcquireLease()
    {
        var fixture = new Fixture(deploymentOrganization: Guid.NewGuid());

        var scope = await fixture.Authority.ReadViewerAsync(new LiffActor(fixture.ContactA, fixture.ChurchA, []), default);

        Assert.Null(scope);
        Assert.Equal(0, fixture.LeaseAcquisitions);
        Assert.Equal(0, fixture.RowQueries);
    }

    /// <summary>本次同時持有的合成 contact／account map 只供單一 fixture，lease 與 SDK 均在測試 owner 內釋放。</summary>
    private sealed class Fixture
    {
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);
        private readonly Dictionary<string, EntityMetadata> metadata = CreateCurrentPublishedMetadata();

        internal Fixture(Guid? deploymentOrganization = null, bool includeSourceIdentity = false,
            int sourceIdLength = 36, int sourceVersionLength = 19)
        {
            if (includeSourceIdentity)
            {
                var entity = metadata["new_calendarevent"];
                Set(entity, nameof(EntityMetadata.Attributes), entity.Attributes!
                    .Append(new PicklistAttributeMetadata { LogicalName = "new_sourcekind" })
                    .Append(new StringAttributeMetadata { LogicalName = "new_sourceid", MaxLength = sourceIdLength })
                    .Append(new StringAttributeMetadata { LogicalName = "new_sourceversion", MaxLength = sourceVersionLength })
                    .Append(new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] })
                    .ToArray());
            }
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(value => value.Service).Returns(service.Object);
            lease.Setup(value => value.MarkFaulted()).Callback(() => LeaseFaults++);
            lease.Setup(value => value.Dispose()).Callback(() => LeaseDisposals++);
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                LeaseAcquisitions++;
                return lease.Object;
            });

            service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                {
                    var response = new WhoAmIResponse();
                    response.Results["OrganizationId"] = Organization;
                    response.Results["UserId"] = Guid.NewGuid();
                    response.Results["BusinessUnitId"] = Guid.NewGuid();
                    return response;
                }

                if (request is RetrieveEntityRequest read)
                {
                    MetadataReads++;
                    Assert.False(read.RetrieveAsIfPublished);
                    Assert.True(metadata.TryGetValue(read.LogicalName, out var entity));
                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = entity;
                    return response;
                }

                Writes++;
                throw new InvalidOperationException("Calendar authority is read-only.");
            });
            service.Setup(value => value.Retrieve("contact", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, _) => Contacts.TryGetValue(id, out var contact)
                    ? contact : throw new InvalidOperationException("Unexpected Contact lookup."));
            service.Setup(value => value.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, _) => Churches.TryGetValue(id, out var church)
                    ? church : throw new InvalidOperationException("Unexpected Account lookup."));
            service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(_ =>
            {
                RowQueries++;
                throw new InvalidOperationException("Incomplete calendar authority must not query data rows.");
            });

            Churches[ChurchA] = ChurchEntity(ChurchA);
            Churches[ChurchB] = ChurchEntity(ChurchB);
            Contacts[ContactA] = ContactEntity(ContactA, ChurchA);
            Contacts[ContactB] = ContactEntity(ContactB, ChurchB);
            Authority = new D365CalendarAuthority(manager.Object,
                new SchedulingOptions("GoodShepherd2", deploymentOrganization ?? Organization,
                    "Server=unused;Database=Synthetic;Integrated Security=true"));
        }

        internal D365CalendarAuthority Authority { get; }
        internal Guid ChurchA { get; } = Guid.NewGuid();
        internal Guid ChurchB { get; } = Guid.NewGuid();
        internal Guid ContactA { get; } = Guid.NewGuid();
        internal Guid ContactB { get; } = Guid.NewGuid();
        internal Dictionary<Guid, Entity> Churches { get; } = [];
        internal Dictionary<Guid, Entity> Contacts { get; } = [];
        internal int LeaseAcquisitions { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }
        internal int MetadataReads { get; private set; }
        internal int RowQueries { get; private set; }
        internal int Writes { get; private set; }

        /// <summary>只改動本 fixture 的合成已發布 metadata，用於注入表級設定漂移。</summary>
        internal void AlterMetadata(string logicalName, Action<EntityMetadata> alter) => alter(metadata[logicalName]);

        /// <summary>固定日期窗口只供核心輸入檢查，測試不解釋或跨轉換本地時間。</summary>
        internal static CalendarReadRequest Request(Guid church, Guid contact) => new(
            new CalendarScope(Organization, church, contact, "Asia/Taipei"),
            new DateTimeOffset(2026, 12, 6, 16, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 7, 16, 0, 0, TimeSpan.Zero));

        /// <summary>建立只含 12 月 8 日發布讀回欄位與已回讀 Active key 的三表 metadata。</summary>
        private static Dictionary<string, EntityMetadata> CreateCurrentPublishedMetadata() =>
            new(StringComparer.Ordinal)
            {
                ["new_calendarevent"] = CurrentEventMetadata(),
                ["new_eventreminder"] = CurrentReminderMetadata(),
                ["new_blockeddate"] = CurrentBlockedDateMetadata()
            };

        /// <summary>建立 Phase 11 公告事件的欄位與 Active alternate key。</summary>
        private static EntityMetadata CurrentEventMetadata()
        {
            var entity = CurrentUserOwnedAuditedConcurrentEntity("new_calendarevent");
            Set(entity, nameof(EntityMetadata.PrimaryIdAttribute), "new_calendareventid");
            Set(entity, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_calendareventid" },
                new StringAttributeMetadata { LogicalName = "new_name" },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                new PicklistAttributeMetadata { LogicalName = "new_eventtype" },
                DateField("new_starton"),
                DateField("new_endon"),
                new PicklistAttributeMetadata { LogicalName = "new_audience" },
                new LookupAttributeMetadata { LogicalName = "new_audiencelistid", Targets = ["list"] },
                new PicklistAttributeMetadata { LogicalName = "new_ismandatory" },
                new StringAttributeMetadata { LogicalName = "new_eventkey" },
                new PicklistAttributeMetadata { LogicalName = "new_eventstatus" }
            });
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_calendarevent",
                KeyAttributes = ["new_eventkey", "new_tenantid"]
            };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                .SetValue(key, EntityKeyIndexStatus.Active);
            Set(entity, nameof(EntityMetadata.Keys), new[] { key });
            return entity;
        }

        /// <summary>建立 Phase 11 提醒原始欄位及 new_reminderkey Active key。</summary>
        private static EntityMetadata CurrentReminderMetadata()
        {
            var entity = CurrentUserOwnedAuditedConcurrentEntity("new_eventreminder");
            Set(entity, nameof(EntityMetadata.PrimaryIdAttribute), "new_eventreminderid");
            Set(entity, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_eventreminderid" },
                new StringAttributeMetadata { LogicalName = "new_name" },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                new LookupAttributeMetadata { LogicalName = "new_eventid", Targets = ["new_calendarevent"] },
                new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] },
                DateField("new_remindon", "UserLocal"),
                new StringAttributeMetadata { LogicalName = "new_reminderkey" },
                new PicklistAttributeMetadata { LogicalName = "new_reminderstatus" },
                new StringAttributeMetadata { LogicalName = "new_sendrecordkey" }
            });
            var key = new EntityKeyMetadata
            {
                LogicalName = "new_ak_eventreminder",
                KeyAttributes = ["new_reminderkey"]
            };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                .SetValue(key, EntityKeyIndexStatus.Active);
            Set(entity, nameof(EntityMetadata.Keys), new[] { key });
            return entity;
        }

        /// <summary>建立 Phase 11 無法服事日 DateOnly 欄位；此 entity 沒有核對來源版本欄。</summary>
        private static EntityMetadata CurrentBlockedDateMetadata()
        {
            var entity = CurrentUserOwnedAuditedConcurrentEntity("new_blockeddate");
            Set(entity, nameof(EntityMetadata.PrimaryIdAttribute), "new_blockeddateid");
            Set(entity, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_blockeddateid" },
                new StringAttributeMetadata { LogicalName = "new_name" },
                new LookupAttributeMetadata { LogicalName = "new_tenantid", Targets = ["account"] },
                new LookupAttributeMetadata { LogicalName = "new_contactid", Targets = ["contact"] },
                DateField("new_startdate", "DateOnly"),
                DateField("new_enddate", "DateOnly"),
                new StringAttributeMetadata { LogicalName = "new_reason" }
            });
            return entity;
        }

        /// <summary>建立 phase11 UserLocal DateTime 欄，不加入未讀回的來源或本人欄位。</summary>
        private static DateTimeAttributeMetadata DateField(string name, string behavior = "UserLocal") => new()
        {
            LogicalName = name,
            DateTimeBehavior = behavior == "DateOnly" ? DateTimeBehavior.DateOnly : DateTimeBehavior.UserLocal
        };

        /// <summary>建構已發布基線要求的表級 metadata，不代表 SDK 實機讀回。</summary>
        private static EntityMetadata CurrentUserOwnedAuditedConcurrentEntity(string logicalName)
        {
            var metadata = new EntityMetadata
            {
                LogicalName = logicalName,
                OwnershipType = OwnershipTypes.UserOwned,
                IsAuditEnabled = new BooleanManagedProperty(true)
            };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!
                .SetValue(metadata, true);
            return metadata;
        }

        /// <summary>以獨立 Entity 回傳已啟用本產品測試租戶及正式時區。</summary>
        private static Entity ChurchEntity(Guid id) => new("account", id)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["new_product"] = GoodShepherd2Product.Name,
            ["new_timezone"] = "Asia/Taipei"
        };

        /// <summary>建立已啟用並屬於指定 Account 的合成 Contact。</summary>
        private static Entity ContactEntity(Guid id, Guid church) => new("contact", id)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", church)
        };

        /// <summary>為 SDK metadata 的唯讀陣列建立合成 setter。</summary>
        private static void Set(EntityMetadata metadata, string property, object value) =>
            typeof(EntityMetadata).GetProperty(property)!.SetValue(metadata, value);
    }
}
