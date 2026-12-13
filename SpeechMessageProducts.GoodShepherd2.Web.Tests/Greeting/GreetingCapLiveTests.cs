/*
檔案整體說明
目的與定位：G2-4 在 goodshepherd20 F12 g201 驗證正式 Greeting 持久額度帳本的年意圖與日槽交易。
主要流程：取得 G2-4 專屬 D365 鎖，驗證核定教會及 Published schema，建立一個本輪 Contact，
呼叫正式 D365GreetingCapStore Reserve／Complete，核對原意圖與日額度計數，最後按原鍵及 RowVersion 精確清理。
測試日期固定選在遠離目前七日排程的未來年份，且寫入前必須證明年意圖及日槽均為零筆，避免改動既有資料。
每次資料寫入前，將唯一 Contact、原 OperationId、日期與預期零基線以 CreateNew／Flush 保存至受限證據目錄；失敗清理先完整讀回所有原鍵，再以同一 D365 交易回復本輪保留槽並移除年意圖。
使用邊界與維護：不呼叫 F4、F5、LINE 或真實使用者身分。SDK lease、組態、容器、鎖及測試 Contact
由本測試唯一擁有。未知交易先沿原意圖讀回，清理僅可刪本輪 Contact、年意圖與日槽，所有刪除用原列 RowVersion。
*/
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Greeting;

/// <summary>限定 g201 的正式年意圖與日額度 adapter 生命週期驗收，不證明祝福授權或 LINE 派送。</summary>
[Collection(LiveGs2D365TestSuite.Name)]
[Trait("Category", "LiveGS2")]
public sealed class GreetingCapLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string F12Code = "g201";
    private static readonly Guid Organization = D365GreetingSchemaCapability.GoodsShepherd20Organization;

    /// <summary>原子保留後明確拒絕，確認日額度回復，再只清除本輪唯一鍵。</summary>
    [Fact]
    [Trait("WP", "G2-4")]
    public async Task LiveGS2_G2_4_ReserveRejectReadbackAndCleanup()
    {
        using var liveLock = AcquireD365Lock();
        var churchId = AttendanceLiveTests.ReadF12Account();
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var store = new D365GreetingCapStore(manager, new SchedulingOptions(Product, Organization,
            "Server=127.0.0.1,1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true;Connect Timeout=1"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = deadline.Token;
        var localDate = new DateTime(2040, 1, 3, 0, 0, 0, DateTimeKind.Unspecified);
        var contactId = Guid.NewGuid();
        var intent = new GreetingIntent(new GreetingScope(Organization, churchId), contactId,
            GreetingEventKind.Birthday, localDate.Year);
        var request = new GreetingReserveRequest(intent, localDate, "card-2040-a", 10, 1);
        var prefix = "GS2B-G24-" + Guid.NewGuid().ToString("N");
        var contactName = prefix + "-contact";
        var evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-4", "live-intents");
        Directory.CreateDirectory(evidenceDirectory);
        var intentEvidencePath = Path.Combine(evidenceDirectory, prefix + ".json");
        WriteIntentEvidence(intentEvidencePath, new
        {
            createdAtUtc = DateTimeOffset.UtcNow,
            organization = "goodshepherd20",
            package = "G2-4",
            churchId,
            contactId,
            contactName,
            eventKind = intent.Kind.ToString(),
            year = intent.Year,
            date = localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            operationId = intent.GetRetryKey().ToString("D"),
            cardCode = request.CardCode,
            expectedInitialAnnualRows = 0,
            expectedInitialDailyRows = 0
        });
        try
        {
            var readiness = D365GreetingSchemaCapability.Read(manager, Organization);
            Assert.True(readiness.AnnualLogSchemaReady && readiness.DailyCapSchemaReady,
                string.Join("；", readiness.Blockers.Where(blocker =>
                    blocker.Contains("new_greetinglog", StringComparison.Ordinal) ||
                    blocker.Contains("new_greetingdailycap", StringComparison.Ordinal))));
            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
            {
                AttendanceLiveTests.VerifyTestChurch(sdk, churchId, ct);
                Assert.Empty(ReadRows(sdk, "new_greetinglog", intent));
                Assert.Empty(ReadDailyRows(sdk, churchId, localDate));
                var contact = new Entity("contact", contactId)
                {
                    ["firstname"] = contactName, ["lastname"] = "合成祝福額度驗收",
                    ["parentcustomerid"] = new EntityReference("account", churchId)
                };
                Assert.Empty(FindContacts(sdk, churchId, contactName));
                Assert.IsType<ExecuteTransactionResponse>(sdk.Execute(new ExecuteTransactionRequest
                {
                    Requests = [new CreateRequest { Target = contact }], ReturnResponses = true
                }));
                Assert.Single(FindContacts(sdk, churchId, contactName));
                return true;
            }, ct);

            var reservation = await store.ReserveAsync(request, ct);
            Assert.Equal(intent, reservation.Claim.Intent);
            var original = await store.ReadAsync(intent, ct);
            Assert.NotNull(original);
            Assert.Equal(reservation.Claim.ReservationId, original.Value.Claim.ReservationId);

            await store.CompleteAsync(reservation.Claim,
                GreetingDeliveryOutcome.RejectedBeforeAcceptance, ct);
            var final = await store.ReadAsync(intent, ct);
            Assert.NotNull(final);
            Assert.Equal(GreetingReservationState.Failed, final.Value.State);

            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
            {
                var daily = Assert.Single(ReadDailyRows(sdk, churchId, localDate));
                Assert.Equal(0, daily.GetAttributeValue<int>("new_reservedcount"));
                Assert.Equal(0, daily.GetAttributeValue<int>("new_acceptedcount"));
                var annual = Assert.Single(ReadRows(sdk, "new_greetinglog", intent));
                Assert.Equal(reservation.Claim.ReservationId, annual.Id);
                Assert.Equal(churchId, annual.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
                Assert.Equal(contactId, annual.GetAttributeValue<EntityReference>("new_contactid")?.Id);
                Assert.Equal(localDate.Year, annual.GetAttributeValue<int>("new_year"));
                Assert.Equal(100000002, annual.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value);
                output.WriteLine("g201 G2-4 reserve=1 rejected=1 dailyReserved=0 annualReadback=1");
                DeleteExact(sdk, annual, "new_greetinglog");
                DeleteExact(sdk, daily, "new_greetingdailycap");
                var contacts = FindContacts(sdk, churchId, contactName);
                Assert.Single(contacts);
                DeleteExact(sdk, contacts[0], "contact");
                Assert.Empty(ReadRows(sdk, "new_greetinglog", intent));
                Assert.Empty(ReadDailyRows(sdk, churchId, localDate));
                Assert.Empty(FindContacts(sdk, churchId, contactName));
                output.WriteLine("g201 exact cleanup annual=1 daily=1 contact=1 residual=0");
                return true;
            }, ct);
        }
        catch (Exception failure)
        {
            Exception? reconciliationFailure = null;
            try
            {
                using var reconcileDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                var prior = await store.ReadAsync(intent, reconcileDeadline.Token);
                if (prior is { State: GreetingReservationState.Acquired })
                    await store.CompleteAsync(prior.Value.Claim,
                        GreetingDeliveryOutcome.RejectedBeforeAcceptance, reconcileDeadline.Token);
            }
            catch (Exception error)
            {
                reconciliationFailure = error;
            }

            try
            {
                CleanupIfOwned(manager, churchId, request, contactId, contactName);
            }
            catch (Exception cleanupFailure)
            {
                throw reconciliationFailure is null
                    ? new AggregateException("G2-4 original intent requires retained cleanup reconciliation.",
                        failure, cleanupFailure)
                    : new AggregateException("G2-4 original intent and precise cleanup require reconciliation.",
                        failure, reconciliationFailure, cleanupFailure);
            }

            if (reconciliationFailure is not null)
                throw new AggregateException("G2-4 original intent requires readback reconciliation.",
                    failure, reconciliationFailure);
            throw;
        }
    }

    /// <summary>依前次只讀回執執行一次限定修復，只能回收本線已證實建立且未被其他交易改動的 orphan daily cap。</summary>
    [Fact]
    [Trait("WP", "G2-4-Cap-Cleanup")]
    public async Task LiveGS2_G2_4_CleanupKnownOrphanDailyCap()
    {
        using var liveLock = AcquireD365Lock();
        var churchId = AttendanceLiveTests.ReadF12Account();
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var contactId = Guid.Parse("b4805ba5-061a-4899-8ff5-dd08a1166950");
        var dailyId = Guid.Parse("e1a29101-06f7-f111-8cd5-00155d007916");
        var date = new DateTime(2040, 1, 3, 0, 0, 0, DateTimeKind.Unspecified);
        const string contactName = "GS2B-G24-3be4d79084684494bc71a35c6d79f1a4-contact";

        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            AttendanceLiveTests.VerifyTestChurch(sdk, churchId, deadline.Token);
            var intent = new GreetingIntent(new GreetingScope(Organization, churchId), contactId,
                GreetingEventKind.Birthday, date.Year);
            var contact = sdk.Retrieve("contact", contactId,
                new ColumnSet("firstname", "parentcustomerid", "statecode", "versionnumber"));
            if (contact.Id != contactId || contact.LogicalName != "contact" ||
                contact.GetAttributeValue<string>("firstname") != contactName ||
                contact.GetAttributeValue<EntityReference>("parentcustomerid")?.Id != churchId ||
                contact.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                string.IsNullOrWhiteSpace(contact.RowVersion))
                throw new InvalidOperationException("G2-4 recovery refuses an unverified Contact.");

            var operationQuery = new QueryExpression("new_greetinglog")
            {
                TopCount = 2, ColumnSet = new ColumnSet("new_tenantid", "new_contactid",
                    "new_eventtype", "new_year", "new_deliveryoperationid", "statecode", "versionnumber")
            };
            operationQuery.Criteria.AddCondition("new_deliveryoperationid", ConditionOperator.Equal,
                intent.GetRetryKey().ToString("D"));
            var annual = sdk.RetrieveMultiple(operationQuery);
            if (annual.MoreRecords || annual.Entities.Count != 0)
                throw new InvalidOperationException("G2-4 recovery preserves the intent until annual-row reconciliation.");

            var daily = sdk.Retrieve("new_greetingdailycap", dailyId,
                new ColumnSet("new_tenantid", "new_localdate", "new_reservedcount", "new_acceptedcount",
                    "new_maximumcount", "new_policyversion", "statecode", "versionnumber"));
            var storedDate = daily.GetAttributeValue<DateTime>("new_localdate");
            var localDate = DateTime.SpecifyKind(storedDate, DateTimeKind.Utc).AddHours(8).Date;
            if (daily.LogicalName != "new_greetingdailycap" || daily.Id != dailyId ||
                daily.GetAttributeValue<EntityReference>("new_tenantid")?.Id != churchId ||
                localDate != date.Date || daily.GetAttributeValue<int?>("new_reservedcount") != 1 ||
                daily.GetAttributeValue<int?>("new_acceptedcount") != 0 ||
                daily.GetAttributeValue<int?>("new_maximumcount") != 10 ||
                daily.GetAttributeValue<string>("new_policyversion") != "0000000000000000001" ||
                daily.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                daily.RowVersion != "37793495")
                throw new InvalidOperationException("G2-4 recovery refuses a daily cap that differs from the observed orphan.");

            var restore = new Entity("new_greetingdailycap", dailyId)
            {
                RowVersion = daily.RowVersion,
                ["new_reservedcount"] = 0
            };
            sdk.Execute(new UpdateRequest
            {
                Target = restore,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            var restored = sdk.Retrieve("new_greetingdailycap", dailyId,
                new ColumnSet("new_tenantid", "new_localdate", "new_reservedcount", "new_acceptedcount",
                    "new_maximumcount", "new_policyversion", "statecode", "versionnumber"));
            if (restored.GetAttributeValue<int?>("new_reservedcount") != 0 ||
                restored.GetAttributeValue<int?>("new_acceptedcount") != 0 ||
                string.IsNullOrWhiteSpace(restored.RowVersion))
                throw new InvalidOperationException("G2-4 recovery did not read back the zero-count original cap.");

            sdk.Execute(new DeleteRequest
            {
                Target = new EntityReference("new_greetingdailycap", dailyId) { RowVersion = restored.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            DeleteExact(sdk, contact, "contact");
            var remainingDaily = sdk.RetrieveMultiple(new QueryExpression("new_greetingdailycap")
            {
                TopCount = 2, ColumnSet = new ColumnSet("new_greetingdailycapid"),
                Criteria = new FilterExpression { Conditions = { new ConditionExpression(
                    "new_greetingdailycapid", ConditionOperator.Equal, dailyId) } }
            });
            if (remainingDaily.Entities.Count != 0)
                throw new InvalidOperationException("G2-4 recovery could not confirm exact daily cap deletion.");
            output.WriteLine("verified orphan reservation restored and own cap/contact cleaned; residual=0");
            return true;
        }, deadline.Token);

        var evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-4", "reconcile-unknown");
        var evidencePath = Path.Combine(evidenceDirectory, "cleanup.json");
        File.WriteAllText(evidencePath, System.Text.Json.JsonSerializer.Serialize(new
        {
            completedAtUtc = DateTimeOffset.UtcNow,
            organization = "goodshepherd20",
            package = "G2-4",
            restoredReservedCount = 0,
            removedDailyCap = true,
            removedSyntheticContact = true,
            remainingOriginalOperationRows = 0
        }), new System.Text.UTF8Encoding(false, true));
    }

    /// <summary>只讀對帳先前未知額度提交，不建立或清理資料，將原 Contact／年度／日槽主鍵留作受限證據。</summary>
    [Fact]
    [Trait("WP", "G2-4-Cap-Reconcile")]
    public async Task LiveGS2_G2_4_ReconcilePriorUnknownIntent()
    {
        using var liveLock = AcquireD365Lock();
        var churchId = AttendanceLiveTests.ReadF12Account();
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var results = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            AttendanceLiveTests.VerifyTestChurch(sdk, churchId, deadline.Token);
            var contactQuery = new QueryExpression("contact")
            {
                TopCount = 10,
                ColumnSet = new ColumnSet("firstname", "parentcustomerid", "statecode", "versionnumber")
            };
            contactQuery.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, churchId);
            contactQuery.Criteria.AddCondition("firstname", ConditionOperator.BeginsWith, "GS2B-G24-");
            var contacts = sdk.RetrieveMultiple(contactQuery);
            if (contacts.MoreRecords) throw new InvalidOperationException("G2-4 reconciliation prefix exceeded its bound.");
            var intentRows = new List<object>();
            foreach (var contact in contacts.Entities)
            {
                var intent = new GreetingIntent(new GreetingScope(Organization, churchId), contact.Id,
                    GreetingEventKind.Birthday, 2040);
                var annualQuery = new QueryExpression("new_greetinglog")
                {
                    TopCount = 10, ColumnSet = new ColumnSet(true)
                };
                annualQuery.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
                annualQuery.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, contact.Id);
                var annualResult = sdk.RetrieveMultiple(annualQuery);
                if (annualResult.MoreRecords)
                    throw new InvalidOperationException("G2-4 reconciliation annual rows exceeded their bound.");
                var annual = annualResult.Entities.ToList();
                var operationQuery = new QueryExpression("new_greetinglog")
                {
                    TopCount = 2,
                    ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_eventtype", "new_year",
                        "new_cardcode", "new_deliveryoperationid", "new_localdate", "new_deliverystate",
                        "new_result", "new_policyversion", "statecode", "versionnumber")
                };
                operationQuery.Criteria.AddCondition("new_deliveryoperationid", ConditionOperator.Equal,
                    intent.GetRetryKey().ToString("D"));
                var operationResult = sdk.RetrieveMultiple(operationQuery);
                if (operationResult.MoreRecords || operationResult.Entities.Count > 1)
                    throw new InvalidOperationException("G2-4 original operation key is not unique.");
                intentRows.Add(new
                {
                    contactId = contact.Id,
                    firstName = contact.GetAttributeValue<string>("firstname"),
                    annualByContact = annual.Select(row => new
                    {
                        id = row.Id,
                        tenantId = row.GetAttributeValue<EntityReference>("new_tenantid")?.Id,
                        contactId = row.GetAttributeValue<EntityReference>("new_contactid")?.Id,
                        eventType = row.GetAttributeValue<OptionSetValue>("new_eventtype")?.Value,
                        year = row.GetAttributeValue<int?>("new_year"),
                        localDate = row.GetAttributeValue<DateTime?>("new_localdate"),
                        state = row.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value,
                        card = row.GetAttributeValue<string>("new_cardcode"),
                        rowVersion = row.RowVersion,
                        attributes = row.Attributes.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray()
                    }).ToArray(),
                    annualByOperation = operationResult.Entities.Select(row => new
                    {
                        id = row.Id,
                        tenantId = row.GetAttributeValue<EntityReference>("new_tenantid")?.Id,
                        contactId = row.GetAttributeValue<EntityReference>("new_contactid")?.Id,
                        eventType = row.GetAttributeValue<OptionSetValue>("new_eventtype")?.Value,
                        year = row.GetAttributeValue<int?>("new_year"),
                        localDate = row.GetAttributeValue<DateTime?>("new_localdate"),
                        state = row.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value,
                        card = row.GetAttributeValue<string>("new_cardcode"),
                        rowVersion = row.RowVersion
                    }).ToArray()
                });
            }

            var daily = ReadDailyRows(sdk, churchId, new DateTime(2040, 1, 3));
            var receipt = new
            {
                observedAtUtc = DateTimeOffset.UtcNow,
                organization = "goodshepherd20",
                churchId,
                date = "2040-01-03",
                contacts = intentRows,
                daily = daily.Select(row => new
                {
                    id = row.Id,
                    tenantId = row.GetAttributeValue<EntityReference>("new_tenantid")?.Id,
                    localDate = row.GetAttributeValue<DateTime?>("new_localdate"),
                    reserved = row.GetAttributeValue<int?>("new_reservedcount"),
                    accepted = row.GetAttributeValue<int?>("new_acceptedcount"),
                    maximum = row.GetAttributeValue<int?>("new_maximumcount"),
                    policyVersion = row.GetAttributeValue<string>("new_policyversion"),
                    rowVersion = row.RowVersion
                }).ToArray()
            };
            var evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "evidence", "gs2", "G2-4", "reconcile-unknown");
            Directory.CreateDirectory(evidenceDirectory);
            var evidencePath = Path.Combine(evidenceDirectory, DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".json");
            File.WriteAllText(evidencePath, System.Text.Json.JsonSerializer.Serialize(receipt),
                new System.Text.UTF8Encoding(false, true));
            output.WriteLine("read-only reconciliation contacts={0} dailyRows={1}; IDs retained in restricted evidence",
                contacts.Entities.Count, daily.Count);
            return receipt;
        }, deadline.Token);
        Assert.NotNull(results);
    }

    /// <summary>於獨立作業開始前確認唯一鎖空缺，持有排他把手至資料清理及讀回完畢。</summary>
    private static ExclusiveD365Lock AcquireD365Lock()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "locks");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "test-env-d365.lock");
        var content = "lane=B wp=G2-4 start=" +
            DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
            " purpose=LiveGS2\r\n";
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024,
            FileOptions.WriteThrough);
        try
        {
            stream.Write(new System.Text.UTF8Encoding(false, true).GetBytes(content));
            stream.Flush(true);
            return new ExclusiveD365Lock(path, content, stream);
        }
        catch
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path) == content) File.Delete(path);
            throw;
        }
    }

    /// <summary>使用原組織及唯一年意圖鍵查年列，不接受多筆或分頁結果。</summary>
    private static List<Entity> ReadRows(IOrganizationService sdk, string table, GreetingIntent intent)
    {
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = new ColumnSet(true) };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, intent.Scope.ChurchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, intent.ContactId);
        query.Criteria.AddCondition("new_eventtype", ConditionOperator.Equal, (int)intent.Kind);
        query.Criteria.AddCondition("new_year", ConditionOperator.Equal, intent.Year);
        var result = sdk.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        Assert.InRange(result.Entities.Count, 0, 1);
        return result.Entities.ToList();
    }

    /// <summary>按教會與精確 DateOnly 原鍵讀取日槽，缺主鍵或多筆均視為不可安全清理。</summary>
    private static List<Entity> ReadDailyRows(IOrganizationService sdk, Guid church, DateTime date)
    {
        var query = new QueryExpression("new_greetingdailycap")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_localdate", "new_reservedcount",
                "new_acceptedcount", "new_maximumcount", "new_policyversion", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, church);
        query.Criteria.AddCondition("new_localdate", ConditionOperator.Equal, date);
        var result = sdk.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        Assert.InRange(result.Entities.Count, 0, 1);
        return result.Entities.ToList();
    }

    /// <summary>以教會與唯一本輪名牌讀回 Contact；清理不得擴大至其他測試使用者。</summary>
    private static List<Entity> FindContacts(IOrganizationService sdk, Guid church, string name)
    {
        var query = new QueryExpression("contact")
        {
            TopCount = 2, ColumnSet = new ColumnSet("firstname", "parentcustomerid", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("firstname", ConditionOperator.Equal, name);
        query.Criteria.AddCondition("parentcustomerid", ConditionOperator.Equal, church);
        var result = sdk.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        return result.Entities.ToList();
    }

    /// <summary>只有讀回主鍵、歸屬和版本吻合時，以該版本刪除本輪資料並確認原鍵歸零。</summary>
    private static void DeleteExact(IOrganizationService sdk, Entity current, string table)
    {
        if (current.Id == Guid.Empty || current.LogicalName != table ||
            string.IsNullOrWhiteSpace(current.RowVersion) || current.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("G2-4 cleanup identity or row version is invalid.");
        sdk.Execute(new DeleteRequest
        {
            Target = new EntityReference(table, current.Id) { RowVersion = current.RowVersion },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        });
    }

    /// <summary>先讀齊本輪原鍵，再以 CAS 交易回復保留槽與刪除原意圖，避免先刪一側留下半清理狀態。</summary>
    private static void CleanupIfOwned(IDataverseConnectionManager manager, Guid church,
        GreetingReserveRequest request, Guid contactId, string contactName)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
        {
            AttendanceLiveTests.VerifyTestChurch(sdk, church, deadline.Token);
            var annualRows = ReadRows(sdk, "new_greetinglog", request.Intent);
            var dailyRows = ReadDailyRows(sdk, church, request.LocalDate);
            var contacts = FindContacts(sdk, church, contactName);
            if (contacts.Count > 1)
                throw new InvalidOperationException("G2-4 cleanup refuses duplicate synthetic Contacts.");
            var contact = contacts.SingleOrDefault();
            if (contact is not null && (contact.Id != contactId ||
                contact.GetAttributeValue<string>("firstname") != contactName ||
                contact.GetAttributeValue<EntityReference>("parentcustomerid")?.Id != church ||
                string.IsNullOrWhiteSpace(contact.RowVersion)))
                throw new InvalidOperationException("G2-4 cleanup refuses a Contact outside the persisted intent.");

            var annual = annualRows.SingleOrDefault();
            if (annual is not null && (annual.Id == Guid.Empty || annual.LogicalName != "new_greetinglog" ||
                annual.GetAttributeValue<EntityReference>("new_tenantid")?.Id != church ||
                annual.GetAttributeValue<EntityReference>("new_contactid")?.Id != contactId ||
                annual.GetAttributeValue<OptionSetValue>("new_eventtype")?.Value != (int)request.Intent.Kind ||
                annual.GetAttributeValue<int?>("new_year") != request.Intent.Year ||
                annual.GetAttributeValue<string>("new_deliveryoperationid") != request.Intent.GetRetryKey().ToString("D") ||
                annual.GetAttributeValue<string>("new_cardcode") != request.CardCode ||
                !IsTaipeiDate(annual, "new_localdate", request.LocalDate) || string.IsNullOrWhiteSpace(annual.RowVersion)))
                throw new InvalidOperationException("G2-4 cleanup refuses an annual row outside the persisted operation intent.");

            var daily = dailyRows.SingleOrDefault();
            if (daily is not null && (daily.Id == Guid.Empty || daily.LogicalName != "new_greetingdailycap" ||
                daily.GetAttributeValue<EntityReference>("new_tenantid")?.Id != church ||
                !IsTaipeiDate(daily, "new_localdate", request.LocalDate) ||
                daily.GetAttributeValue<int?>("new_maximumcount") != request.MaximumPerDay ||
                daily.GetAttributeValue<string>("new_policyversion") != request.PolicyVersion.ToString("D19", CultureInfo.InvariantCulture) ||
                daily.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || string.IsNullOrWhiteSpace(daily.RowVersion)))
                throw new InvalidOperationException("G2-4 cleanup refuses a daily cap outside the persisted request.");

            var annualState = annual?.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value;
            if (annualState is not null && annualState is not (100000000 or 100000002 or 100000003 or 100000004))
                throw new InvalidOperationException("G2-4 cleanup refuses an accepted or unknown annual outcome.");

            if (daily is not null)
            {
                var reserved = daily.GetAttributeValue<int?>("new_reservedcount");
                var accepted = daily.GetAttributeValue<int?>("new_acceptedcount");
                if (reserved is not { } reservedCount || reservedCount < 0 ||
                    accepted is not { } acceptedCount || acceptedCount < 0)
                    throw new InvalidOperationException("G2-4 cleanup refuses invalid daily cap counts.");
                var needsRelease = annualState == 100000000 || annual is null && reservedCount == 1 && acceptedCount == 0;
                if (annualState == 100000000 && reservedCount < 1)
                    throw new InvalidOperationException("G2-4 cleanup cannot release a missing reservation.");
                if (annual is null && reservedCount > 0 && !needsRelease)
                    throw new InvalidOperationException("G2-4 cleanup cannot attribute the shared daily reservations.");
                if (annualState is 100000002 or 100000003 or 100000004 && reservedCount != 0)
                    throw new InvalidOperationException("G2-4 terminal non-accepted intent has an unexpected reserved count.");

                var cleanupRequests = new OrganizationRequestCollection();
                if (needsRelease)
                {
                    cleanupRequests.Add(new UpdateRequest
                    {
                        Target = new Entity("new_greetingdailycap", daily.Id)
                        {
                            RowVersion = daily.RowVersion,
                            ["new_reservedcount"] = reservedCount - 1
                        },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                }
                if (annual is not null)
                {
                    cleanupRequests.Add(new DeleteRequest
                    {
                        Target = new EntityReference("new_greetinglog", annual.Id) { RowVersion = annual.RowVersion },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                }
                if (cleanupRequests.Count > 0)
                    sdk.Execute(new ExecuteTransactionRequest { Requests = cleanupRequests, ReturnResponses = false });

                var remainingDaily = ReadDailyRows(sdk, church, request.LocalDate);
                if (remainingDaily.Count != 1)
                    throw new InvalidOperationException("G2-4 cleanup could not read back its original daily cap.");
                daily = remainingDaily[0];
                if (daily.GetAttributeValue<int?>("new_reservedcount") == 0 &&
                    daily.GetAttributeValue<int?>("new_acceptedcount") == 0)
                    DeleteExact(sdk, daily, "new_greetingdailycap");
            }

            if (ReadRows(sdk, "new_greetinglog", request.Intent).Count != 0)
                throw new InvalidOperationException("G2-4 cleanup could not confirm original annual intent deletion.");
            if (daily is not null)
            {
                var remainingDaily = ReadDailyRows(sdk, church, request.LocalDate);
                if (remainingDaily.Count > 1)
                    throw new InvalidOperationException("G2-4 cleanup found duplicate daily cap rows.");
                if (remainingDaily.Count == 1 &&
                    remainingDaily[0].GetAttributeValue<int?>("new_reservedcount") == 0 &&
                    remainingDaily[0].GetAttributeValue<int?>("new_acceptedcount") == 0)
                    throw new InvalidOperationException("G2-4 cleanup could not confirm exact zero-count cap deletion.");
            }
            if (contact is not null)
            {
                DeleteExact(sdk, contact, "contact");
                if (FindContacts(sdk, church, contactName).Count != 0)
                    throw new InvalidOperationException("G2-4 cleanup could not confirm synthetic Contact deletion.");
            }
            return true;
        }, deadline.Token);
    }

    /// <summary>依 D365 UserLocal 欄位回傳 UTC 值或 SDK 台北牆上日期比對固定台北曆日。</summary>
    private static bool IsTaipeiDate(Entity row, string field, DateTime expected)
    {
        if (row.GetAttributeValue<DateTime?>(field) is not { } value) return false;
        DateTime? taipei = value.Kind switch
        {
            DateTimeKind.Utc => new DateTimeOffset(value).ToOffset(TimeSpan.FromHours(8)).DateTime,
            DateTimeKind.Unspecified => value,
            _ => null
        };
        return taipei is { } local && local.TimeOfDay == TimeSpan.Zero && local.Date == expected.Date;
    }

    /// <summary>在任何測試資料寫入之前，以排他新檔與 Flush 持久保存本輪原鍵及預期基線。</summary>
    private static void WriteIntentEvidence<T>(string path, T value)
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
            4096, FileOptions.WriteThrough);
        stream.Write(bytes);
        stream.Flush(true);
    }

    /// <summary>只持有本測試建立的單一鎖檔，把手關閉後比對原文才刪除鎖。</summary>
    private sealed class ExclusiveD365Lock(string path, string content, FileStream stream) : IDisposable
    {
        /// <summary>結束本輪獨占操作，鎖內容改變時保留他人狀態。</summary>
        public void Dispose()
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path) == content) File.Delete(path);
        }
    }
}
