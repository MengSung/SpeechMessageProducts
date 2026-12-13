/*
檔案整體說明
目的與定位：G3-2 專用 LiveGS2 案例，驗證正式場地資料端在 goodshepherd20 的多格預約與重送。
主要流程：持線 A 操作鎖，核對 F12 建立回執與有效測試教會，以隨機主鍵建立無聯絡管道的測試申請人及場地，
重播同一請求並逐筆比對父案、兩格時鎖與一筆待派送意圖，驗證唯一鍵保護與父子關聯。權威派送另驗。
使用邊界與維護：短期租約受固定組織限制。即使中途失敗，另用獨立時限核對測試標記與主鍵，
只依版本條件在一筆交易內反序回收自己的資料並重查空集合。異常或外部改動即拒絕清理。
測試結束依序釋放租約、容器、組態與借用的鎖把手，輸出僅含測項結果。
*/
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Venue;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using SpeechMessageProducts.GoodShepherd2.Web.Venue;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Venue;

/// <summary>限定已核定的測試組織與 g201 清冊，所有候選識別只存在於本次測試。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G3-2")]
public sealed class VenueBookingLiveTests(ITestOutputHelper output)
{
    /// <summary>注入同鍵重送，核對正式資料端回傳原主鍵，並以實際關聯集合證明沒有增加時格及意圖。</summary>
    [Fact]
    public async Task VenueBooking_ReplayPreservesBothSlotsAndOneIntent()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resource = G1ApplicationLiveLock.Open(Path.Combine(root, "locks", "test-env-d365.lock"), "G3-2");
        using var file = File.OpenRead(Path.Combine(root, "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json"));
        Assert.InRange(file.Length, 1, 16384);
        using var document = JsonDocument.Parse(file);
        var manifest = document.RootElement;
        Assert.True(manifest.GetProperty("organization").GetString() == "goodshepherd20" &&
            manifest.GetProperty("product").GetString() == "GoodShepherd2" &&
            manifest.GetProperty("code").GetString() == "g201" &&
            manifest.GetProperty("creationOutcome").GetString() == "confirmed");
        var tenant = Assert.Single(manifest.GetProperty("records").EnumerateArray(),
            record => record.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, tenant);
        var org = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)config;
        await using var provider = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var store = new D365VenueBookingStore(manager, new SchedulingOptions("GoodShepherd2", org,
            "Server=unused.invalid;Database=GoodShepherd2;Integrated Security=true;Encrypt=true"));
        var actor = new VenueActor(tenant, Guid.NewGuid());
        var venue = Guid.NewGuid();
        var id = Guid.NewGuid();
        var request = Guid.NewGuid();
        var tag = $"GS2T-{request:N}";
        var start = new DateTimeOffset(2098, 11, 5, 1, 0, 0, TimeSpan.Zero);
        SlotKey[] slots = [SlotKey.FromInstant(start), SlotKey.FromInstant(start.AddMinutes(30))];
        var contact = new Entity("contact", actor.ContactId)
        {
            ["lastname"] = tag, ["parentcustomerid"] = new EntityReference("account", tenant)
        };
        var room = new Entity("new_venue", venue)
        {
            ["new_name"] = tag, ["new_code"] = tag, ["new_tenantid"] = new EntityReference("account", tenant),
            ["new_capacity"] = 20, ["new_bufferminutes"] = 0, ["new_isactive"] = new OptionSetValue(100000001),
            ["new_needsapproval"] = true, ["new_holdhours"] = 24, ["new_beforebufferslots"] = 0,
            ["new_afterbufferslots"] = 0, ["new_maximumattendance"] = 20, ["new_maximumquantity"] = 1
        };
        var seedTransactionAttempted = false;
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
            {
                var account = service.Retrieve("account", tenant,
                    new ColumnSet("new_tenantcode", "new_product", "new_istenant", "new_istesttenant", "statecode"));
                Assert.True(account.Id == tenant && account.GetAttributeValue<string>("new_tenantcode") == "g201" &&
                    account.GetAttributeValue<string>("new_product") == "GoodShepherd2" &&
                    account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value == 100000001 &&
                    account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value == 100000001 &&
                    account.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0);
                Assert.Empty(ReadOwnedRows(service));
                seedTransactionAttempted = true;
                service.Execute(new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection
                    {
                        new CreateRequest { Target = contact }, new CreateRequest { Target = room }
                    }
                });
                return true;
            }, ct);
            var policy = Assert.IsType<VenueResourcePolicy>(await store.ReadPolicyAsync(actor, venue, ct));
            var now = DateTimeOffset.UtcNow;
            var booking = new VenueBookingSnapshot(tenant, id, actor.ContactId, request, venue, start, start.AddHours(1),
                now, now.AddDays(1), 1, VenueBookingState.Pending, null, null, 0)
            {
                Purpose = tag, Attendance = 2, Quantity = 1, WeeklyOccurrences = 1, CalendarScope = policy.CalendarScope
            };
            var candidate = new VenueCreateCandidate(booking, policy, slots,
                new[] { new VenueIntent(VenueIntentKind.OpenApproval, tenant, id, 1) });
            Assert.Equal(VenueBookingOutcome.Created, (await store.TryCreateAsync(candidate, ct)).Outcome);
            var replay = await store.TryCreateAsync(candidate, ct);
            Assert.Equal(VenueBookingOutcome.Existing, replay.Outcome);
            Assert.Equal(id, replay.Booking?.BookingId);
            Assert.Equal(id, (await store.ReadByRequestAsync(actor, request, ct))?.BookingId);
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
            {
                var rows = ReadOwnedRows(service);
                Assert.Equal(6, rows.Count);
                var savedBooking = Assert.Single(rows.Where(row => row.LogicalName == "new_venuebooking"));
                Assert.Equal(id, savedBooking.Id);
                Assert.Equal(tag, savedBooking.GetAttributeValue<string>("new_purpose"));
                Assert.Equal(100000000, savedBooking.GetAttributeValue<OptionSetValue>("new_bookingstatus")?.Value);
                var savedIntent = Assert.Single(rows.Where(row => row.LogicalName == "new_venueintent"));
                Assert.Equal(tenant, savedIntent.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                Assert.Equal(100000000, savedIntent.GetAttributeValue<OptionSetValue>("new_status")?.Value);
                var savedLocks = rows.Where(row => row.LogicalName == "new_venueslotlock").ToArray();
                Assert.Equal(slots.Select(slot => slot.Value), savedLocks.Select(row => row.GetAttributeValue<string>("new_slotkey")).Order());
                Assert.All(savedLocks, row => Assert.Equal(id,
                    row.GetAttributeValue<EntityReference>("new_bookingid")?.Id));
                return true;
            }, ct);
            output.WriteLine("goodshepherd20 g201 Created / Existing / booking=1 slots=2 intent=1");
        }
        finally
        {
            if (seedTransactionAttempted)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                GoodShepherd2SchedulingCrmLease.Execute(manager, org, service =>
                {
                    var deletes = new OrganizationRequestCollection();
                    foreach (var row in ReadOwnedRows(service))
                    {
                        var version = Assert.IsType<long>(row["versionnumber"]).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        deletes.Add(new DeleteRequest
                        {
                            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = version },
                            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                        });
                    }
                    if (deletes.Count > 0) service.Execute(new ExecuteTransactionRequest { Requests = deletes });
                    Assert.Empty(ReadOwnedRows(service));
                    output.WriteLine($"CAS cleanup={deletes.Count} remaining=0");
                    return true;
                }, cleanup.Token);
            }
        }

        // 清理辨識使用本輪自行產生的主鍵與唯一標記，不以可能已部分寫入的父子關係推導刪除範圍。
        List<Entity> ReadOwnedRows(IOrganizationService service)
        {
            var intents = Rows("new_venueintent", "new_bookingid", id, "new_venueintentid", "new_tenantid", "new_status", "new_name");
            var locks = Rows("new_venueslotlock", "new_bookingid", id, "new_venueslotlockid", "new_bookingid",
                "new_venueid", "new_slotkey");
            var bookings = Rows("new_venuebooking", "new_venuebookingid", id, "new_tenantid", "new_venueid",
                "new_requestercontactid", "new_purpose", "new_bookingstatus", "new_originalrequestid");
            var rooms = Rows("new_venue", "new_venueid", venue, "new_venueid", "new_tenantid", "new_code");
            var people = Rows("contact", "contactid", actor.ContactId, "contactid", "parentcustomerid", "lastname");
            if (intents.Length > 1 || locks.Length > slots.Length || bookings.Length > 1 || rooms.Length > 1 || people.Length > 1)
                throw new InvalidOperationException("The venue cleanup identity is ambiguous.");
            if (intents.Any(row => row.GetAttributeValue<EntityReference>("new_tenantid")?.Id != tenant ||
                    row.GetAttributeValue<OptionSetValue>("new_status")?.Value != 100000000 ||
                    row.GetAttributeValue<string>("new_name")?.StartsWith($"{id:N}:", StringComparison.Ordinal) != true) ||
                locks.Any(row => row.GetAttributeValue<EntityReference>("new_venueid")?.Id != venue ||
                    !slots.Any(slot => slot.Value == row.GetAttributeValue<string>("new_slotkey"))) ||
                bookings.Any(row => row.GetAttributeValue<EntityReference>("new_tenantid")?.Id != tenant ||
                    row.GetAttributeValue<EntityReference>("new_venueid")?.Id != venue ||
                    row.GetAttributeValue<EntityReference>("new_requestercontactid")?.Id != actor.ContactId ||
                    row.GetAttributeValue<string>("new_purpose") != tag ||
                    row.GetAttributeValue<string>("new_originalrequestid") != request.ToString("D")) ||
                rooms.Any(row => row.GetAttributeValue<EntityReference>("new_tenantid")?.Id != tenant ||
                    row.GetAttributeValue<string>("new_code") != tag) ||
                people.Any(row => row.GetAttributeValue<EntityReference>("parentcustomerid")?.Id != tenant ||
                    row.GetAttributeValue<string>("lastname") != tag))
                throw new InvalidOperationException("The venue cleanup identity no longer matches this test run.");
            return [.. intents, .. locks, .. bookings, .. rooms, .. people];

            Entity[] Rows(string table, string field, Guid key, params string[] columns)
            {
                var query = new QueryExpression(table) { TopCount = 3, ColumnSet = new ColumnSet(columns) };
                query.ColumnSet.AddColumn("versionnumber");
                query.Criteria.AddCondition(field, ConditionOperator.Equal, key);
                var result = service.RetrieveMultiple(query);
                Assert.False(result.MoreRecords);
                return result.Entities.ToArray();
            }
        }
    }
}
