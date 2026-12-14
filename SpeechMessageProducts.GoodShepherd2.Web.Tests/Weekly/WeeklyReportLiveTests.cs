/*
檔案整體說明
目的與定位：G2-2 在 goodshepherd20 的 LiveGS2 驗收，使用 F12 已確認的 g201 教會與正式週報資料端，
驗證 D365 週報同鍵並行建立、權威讀回，以及完整快照的 Create／RowVersion CAS Update。
主要流程：先排他取得線 B D365 鎖，載入原有 D365 測試站組態與受限 F12 清冊，核對固定組織、教會旗標、
以本輪兩層牧養節點與 List，使用下一週合成期間通過歷史時間界線。只驗本輪沒有週報與簽到的
正式小組，先讀回空快照基線，再保存不含連線設定的本輪意圖。接著以原週報 ID／鍵並行建立及重送，
讀回原文、路徑和主鍵，再以快照版本 1、2 驗證建立與 RowVersion CAS 更新。
清理只刪除可逐欄確認屬於本輪的快照和週報；週報刪除前必須確認沒有任何出席列引用它。若資料衝突、
結果未知或讀回欄位變更，保留原意圖並停止擴大清理。額外測資於確認解除引用後按原主鍵反序清理，F8 授權另由第二輪驗證。
使用邊界與維護：只允許 goodshepherd20 與 g201，使用本站既有測試組態，不連 LINE、不部署、不操作結構，
也不輸出或複製 User Secrets／連線字串。歷史失敗的清理案例只讀既有證據中的主鍵與標記，逐欄比對完全一致才按 RowVersion 移除。D365 鎖、服務提供者、SDK pool、證據串流各由本案例
唯一擁有者釋放；SDK 租約由共用 lease owner 於每次同步操作後歸還。所有測試資料含隨機本輪標記並有界於單一
教會和合成週期，沒有快取、Session 狀態或背景工作。
失敗處理與驗證：未取得鎖、清冊、schema、空基線或唯一無簽到小組時，在寫入前拒絕。交易逾時只能沿
原正式鍵唯讀對帳；清理僅在主鍵、教會、週鍵、List、內容／版本及唯一鍵全吻合時進行。Category=LiveGS2
與 WP=G2-2 明確篩選才執行本測試；一般 Release 守門會略過此實機案例。此回執不代表 LINE、F5 推播或手機驗收。
*/
#nullable enable
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>在 g201 驗證真正的週報 writer、並行重送、快照 CAS 與本輪資料精確清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-2")]
public sealed class WeeklyReportLiveTests(ITestOutputHelper output)
{
    /// <summary>
    /// 對帳前次因正式讀回拒絕而保留的週報意圖。逐欄不符只報欄名並保留資料，
    /// 全部符合才以讀回的 RowVersion 刪除；不掃描或清理其他週報。
    /// </summary>
    [Fact]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G2-2-Reconcile")]
    public async Task ReconcileFailedOwnedReportBySavedIntent()
    {
        using var liveLock = D365LiveLock.Acquire();
        var f12 = ReadF12Identities();
        var intentDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-2",
            "weekly-writer-live-799b47672efd438590f3244e20439596");
        var intent = JsonSerializer.Deserialize<LiveIntent>(File.ReadAllBytes(Path.Combine(intentDirectory, "report-intent.json")))
            ?? throw new InvalidOperationException("保存的 G2-2 原週報意圖無效。");
        using var mappingDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(intentDirectory, "mapping.json")));
        var mapping = mappingDocument.RootElement;
        var areaId = mapping.GetProperty("area").GetGuid();
        var groupId = mapping.GetProperty("group").GetGuid();
        var listId = mapping.GetProperty("list").GetGuid();
        if (intent.F12Code != "g201" || intent.AccountId != f12.AccountId ||
            intent.ReportId == Guid.Empty || areaId == Guid.Empty || groupId != intent.GroupId || listId != intent.ListId)
            throw new InvalidOperationException("G2-2 保存意圖不屬於原 g201 本輪範圍。");

        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
        {
            AttendanceLiveTests.VerifyTestChurch(service, intent.AccountId, token);
            var period = WeeklyPeriod.At(new WeeklyScope(Organization, intent.AccountId), new ChurchClock(), intent.StartedAtUtc);
            if (period.WeekKey != intent.WeekKey)
                throw new InvalidOperationException("保存的週報意圖週鍵與原提交時間不一致。");
            var ownedReportQuery = new QueryExpression("new_group_present_weekly_report")
            {
                TopCount = 2,
                ColumnSet = new ColumnSet("new_name", "new_list_group_present_weekly_report", "new_sunday_date", "new_weekkey",
                    "new_submittedon", "new_nodepath", "new_dedupekey", "new_gs2presentcount",
                    "new_gs2newcomercount", "new_gs2prayer", "new_gs2notes", "new_gs2expiresweek",
                    "new_gs2retentionstatus", "new_nodepathsnapshot", "statecode", "versionnumber")
            };
            ownedReportQuery.Criteria.AddCondition("new_group_present_weekly_reportid", ConditionOperator.Equal, intent.ReportId);
            var ownedReports = service.RetrieveMultiple(ownedReportQuery).Entities;
            if (ownedReports.Count == 0)
            {
                var orphanedAttendance = new QueryExpression("new_present_record")
                {
                    TopCount = 1,
                    ColumnSet = new ColumnSet(false)
                };
                orphanedAttendance.Criteria.AddCondition("new_group_present_weekly_report_prese",
                    ConditionOperator.Equal, intent.ReportId);
                Assert.Empty(service.RetrieveMultiple(orphanedAttendance).Entities);
                output.WriteLine("保存意圖的原週報主鍵已不存在，且無出席關聯，對帳確認零殘留。");
                return true;
            }
            var row = Assert.Single(ownedReports);
            var expectedName = $"Gs2Weekly:{intent.AccountId:N}:{groupId:N}:{period.WeekKey}";
            var expectedPath = $"{areaId:N}/{groupId:N}";
            var expectedSnapshot = JsonSerializer.Serialize(new
            {
                Version = 1,
                OrganizationId = Organization,
                ChurchId = intent.AccountId,
                WeekKey = period.WeekKey,
                GroupId = groupId,
                Nodes = new[]
                {
                    new { Id = areaId, ParentId = (Guid?)null, Name = $"B22-{intent.Tag}-0" },
                    new { Id = groupId, ParentId = (Guid?)areaId, Name = $"B22-{intent.Tag}-1" }
                }
            });
            var mismatches = new List<string>();
            void Check(bool matches, string field) { if (!matches) mismatches.Add(field); }
            Check(row.Id == intent.ReportId && row.LogicalName == "new_group_present_weekly_report", "new_group_present_weekly_reportid");
            Check(row.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0, "statecode");
            Check(row.GetAttributeValue<EntityReference>("new_list_group_present_weekly_report") is
                { LogicalName: "list", Id: var actualList } && actualList == listId, "new_list_group_present_weekly_report");
            Check(row.GetAttributeValue<string>("new_name") == expectedName, "new_name");
            Check(row.GetAttributeValue<string>("new_weekkey") == period.WeekKey, "new_weekkey");
            Check(row.GetAttributeValue<string>("new_dedupekey") == $"{intent.AccountId:N}_{groupId:N}_{period.WeekKey}", "new_dedupekey");
            var storedSunday = row.GetAttributeValue<DateTime?>("new_sunday_date");
            Check(storedSunday is { } sunday && D365WeeklyReportStore.IsWeekDate(sunday, period, new ChurchClock()), "new_sunday_date");
            if (storedSunday is { } diagnosticSunday)
                output.WriteLine("new_sunday_date actual={0:o} kind={1} expected-taipei={2:yyyy-MM-dd}", diagnosticSunday, diagnosticSunday.Kind, period.LocalSunday);
            Check(row.GetAttributeValue<DateTime?>("new_submittedon") is { } submitted &&
                DateTime.SpecifyKind(submitted, DateTimeKind.Utc).Ticks ==
                DateTime.SpecifyKind(intent.StartedAtUtc.UtcDateTime.AddTicks(-(intent.StartedAtUtc.UtcDateTime.Ticks % TimeSpan.TicksPerSecond)), DateTimeKind.Utc).Ticks,
                "new_submittedon");
            Check(row.GetAttributeValue<string>("new_nodepath") == expectedPath, "new_nodepath");
            Check(row.GetAttributeValue<string>("new_nodepathsnapshot") == expectedSnapshot, "new_nodepathsnapshot");
            Check(row.GetAttributeValue<int?>("new_gs2presentcount") == 3, "new_gs2presentcount");
            Check(row.GetAttributeValue<int?>("new_gs2newcomercount") == 1, "new_gs2newcomercount");
            Check(row.GetAttributeValue<string>("new_gs2prayer") == "G2-2 LiveGS2 synthetic prayer " + intent.Tag, "new_gs2prayer");
            Check(row.GetAttributeValue<string>("new_gs2notes") == "G2-2 LiveGS2 synthetic note " + intent.Tag, "new_gs2notes");
            var storedExpiry = row.GetAttributeValue<string>("new_gs2expiresweek");
            var expectedExpiry = period.LocalSunday.AddDays(52 * 7).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            Check(storedExpiry == expectedExpiry, "new_gs2expiresweek");
            output.WriteLine("new_gs2expiresweek actual={0} expected={1}", storedExpiry, expectedExpiry);
            Check(row.GetAttributeValue<OptionSetValue>("new_gs2retentionstatus")?.Value == RetentionActive, "new_gs2retentionstatus");
            if (mismatches.Count != 0)
            {
                output.WriteLine("原主鍵逐欄不符：" + string.Join(",", mismatches));
                throw new InvalidOperationException("保存的 G2-2 週報與目前讀回不完全相符，保留資料供人工對帳。");
            }

            var attendance = new QueryExpression("new_present_record") { TopCount = 1, ColumnSet = new ColumnSet(false) };
            attendance.Criteria.AddCondition("new_group_present_weekly_report_prese", ConditionOperator.Equal, intent.ReportId);
            Assert.Empty(service.RetrieveMultiple(attendance).Entities);
            if (string.IsNullOrWhiteSpace(row.RowVersion))
                throw new InvalidOperationException("G2-2 原週報缺少 RowVersion，拒絕清理。");
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            var remaining = new QueryExpression(row.LogicalName) { TopCount = 1, ColumnSet = new ColumnSet(false) };
            remaining.Criteria.AddCondition("new_group_present_weekly_reportid", ConditionOperator.Equal, intent.ReportId);
            Assert.Empty(service.RetrieveMultiple(remaining).Entities);
            output.WriteLine("原週報 intent 主鍵逐欄確認，RowVersion 清理後零殘留。");
            return true;
        }, token);
    }


    private const string Product = "GoodShepherd2";
    private const string F12Code = "g201";
    private const string ManifestPath = @"C:\ProgramData\SpeechMessage\evidence\gs2\G1-7\cx008-g201-handoff\g201.json";
    private const int Active = 0;
    private const int RetentionActive = 100000000;
    private static readonly Guid Organization = D365WeeklyDirectories.GoodShepherd20Organization;
    private static readonly string[] SnapshotDiagnosticFields =
    ["new_name", "new_tenantid", "new_weekkey", "new_version", "new_payload", "new_expiresweek", "new_retentionstatus"];

    /// <summary>要求持有 D365 鎖及空基線，並以精確原鍵驗收真正的 D365 建立與清理。</summary>
    [Fact]
    public async Task LiveGS2_G2_2_ConcurrentReportAndSnapshotCasReadBackAndCleanup()
    {
        using var liveLock = D365LiveLock.Acquire();
        var f12 = ReadF12Identities();
        var tag = Guid.NewGuid().ToString("N");
        var evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-2", "weekly-writer-live-" + tag);
        Directory.CreateDirectory(evidenceDirectory);
        var snapshotIntentPath = Path.Combine(evidenceDirectory, "snapshot-intent.json");
        var reportIntentPath = Path.Combine(evidenceDirectory, "report-intent.json");

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = services.GetRequiredService<IDataverseConnectionManager>();

        // List 的建立與修改必須早於該週週日，故移動合成業務週期，保留 D365 真實時間。
        var instant = DateTimeOffset.UtcNow.AddDays(7);
        var clock = new ChurchClock();
        var scheduling = new SchedulingOptions(Product, Organization,
            "Server=127.0.0.1,1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var deployment = new WeeklyDeployment(Organization);
        var directories = new D365WeeklyDirectories(manager, scheduling, clock);
        var trees = new D365PastoralTreeReader(manager, scheduling);
        var identityReader = new D365WeeklyReportIdentityReader(manager, deployment, clock, directories);
        var reports = new D365WeeklyReportStore(manager, deployment, clock, directories, trees, identityReader);
        var snapshots = new D365WeeklySnapshotStore(manager, deployment);
        var attendance = new D365AttendanceWeeklyStore(clock, manager, scheduling);
        var area = Node(f12.AccountId, tag, 0);
        var group = Node(f12.AccountId, tag, 1);
        group["new_parentnodeid"] = area.ToEntityReference();
        var list = new Entity("list", Guid.NewGuid())
        {
            ["listname"] = "B22-" + tag,
            ["new_pastoralnodeid"] = group.ToEntityReference(),
            ["createdfromcode"] = new OptionSetValue(2),
            ["type"] = false
        };
        Entity[] fixtures = [area, group, list];
        bool attempted = false;

        WeeklyPeriod? period = null;
        WeeklyReport? candidate = null;
        WeeklySnapshot[] snapshotCandidates = [];
        Guid listId = Guid.Empty;
        Guid snapshotId = Guid.Empty;
        bool reportWriteAttempted = false;
        bool snapshotWriteAttempted = false;
        bool reportRemoved = false;
        bool snapshotRemoved = false;
        bool reportIntentWritten = false;
        int concurrentReturns = 0;
        long reportReadBackCount = 0;
        string? snapshotSchemaDiagnostic = null;
        int? mappingCount = null;
        int? pastoralNodeCount = null;
        string stage = "manifest";
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;

        try
        {
            await WriteNewJsonAsync(Path.Combine(evidenceDirectory, "mapping.json"),
                new { tag, church = f12.AccountId, area = area.Id, group = group.Id, list = list.Id }, deadline.Token);
            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                AttendanceLiveTests.VerifyTestChurch(service, f12.AccountId, deadline.Token);
                var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
                foreach (var row in fixtures)
                {
                    Assert.Empty(service.RetrieveMultiple(ExactFixture(row)).Entities);
                    transaction.Requests.Add(new CreateRequest { Target = row });
                }
                attempted = true;
                var result = Assert.IsType<ExecuteTransactionResponse>(service.Execute(transaction));
                Assert.Equal(3, result.Responses.Count);
                return true;
            }, deadline.Token);
            period = WeeklyPeriod.At(new WeeklyScope(Organization, f12.AccountId), clock, instant);
            try
            {
                snapshotSchemaDiagnostic = ReadSnapshotSchemaDiagnostic(manager, deadline.Token);
            }
            catch (Exception schemaReadFailure)
            {
                snapshotSchemaDiagnostic = "read-failed:" + schemaReadFailure.GetType().Name;
            }
            if (await snapshots.ReadAsync(period.Value, deadline.Token) is not null)
                throw new InvalidOperationException("G2-2 snapshot baseline is not empty for g201 and this week.");

            stage = "snapshot-cas-publish";
            await WriteNewJsonAsync(snapshotIntentPath,
                new SnapshotIntent(instant, F12Code, tag, f12.AccountId, period.Value.WeekKey,
                    $"Gs2Weekly:{f12.AccountId:N}:{period.Value.WeekKey}"), deadline.Token);
            var firstSnapshot = new WeeklySnapshot(period.Value, 1, Array.Empty<WeeklyRollupRow>());
            var secondSnapshot = new WeeklySnapshot(period.Value, 2, Array.Empty<WeeklyRollupRow>());
            snapshotCandidates = [firstSnapshot, secondSnapshot];
            snapshotWriteAttempted = true;
            if (!await snapshots.TryPublishAsync(firstSnapshot, 0, deadline.Token))
                throw new InvalidOperationException("G2-2 initial snapshot Create was not confirmed.");
            snapshotId = ReadSnapshotId(manager, period.Value, firstSnapshot, deadline.Token);
            if (!await snapshots.TryPublishAsync(secondSnapshot, 1, deadline.Token))
                throw new InvalidOperationException("G2-2 snapshot RowVersion CAS update was not confirmed.");
            var snapshotReadback = await snapshots.ReadAsync(period.Value, deadline.Token)
                ?? throw new InvalidOperationException("G2-2 snapshot readback was empty after CAS update.");
            if (snapshotReadback.Version != 2 || snapshotReadback.Rows.Count != 0)
                throw new InvalidOperationException("G2-2 empty-baseline snapshot CAS readback did not match version two.");

            stage = "weekly-list-tree-and-attendance-preflight";
            var tree = await trees.ReadAsync(Organization, f12.AccountId, deadline.Token)
                ?? throw new InvalidOperationException("G2-2 g201 pastoral tree was not readable.");
            pastoralNodeCount = tree.Nodes.Count;
            mappingCount = 0;
            var mappings = await directories.ReadAsync(period.Value, null, deadline.Token);
            mappingCount = mappings.Rows.Count;
            var groups = new List<(WeeklyGroup Group, PastoralPathSnapshot Path, Guid ListId)>();
            foreach (var mapping in mappings.Rows)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (mapping.NodeId != group.Id || mapping.ListId != list.Id) continue;
                var path = tree.FindPath(mapping.NodeId);
                if (path is null || path.Nodes.Count < 2 || mapping.ListId == Guid.Empty) continue;
                if (await reports.FindAsync(period.Value, mapping.NodeId, deadline.Token) is not null)
                    continue;
                // 週報依節點識別，G2-1 原始出席查詢依同輪映射後的 List 主鍵限縮。
                if ((await attendance.ReadWeekAsync(new AttendanceScope(Organization, f12.AccountId),
                    period.Value.LocalSunday, null, mapping.ListId, deadline.Token)).Count != 0)
                    continue;
                groups.Add((new WeeklyGroup(period.Value.Scope, mapping.NodeId, path.Nodes[^2].Id), path, mapping.ListId));
                break;
            }
            var selected = Assert.Single(groups);
            listId = selected.ListId;
            Assert.Equal(area.Id, selected.Path.Nodes[^2].Id);
            // 僅以自有表入口驗證資料層，完整操作者授權由第二輪使用實際指派驗證。
            candidate = new WeeklyReport(Guid.NewGuid(), period.Value, selected.Group, selected.Path, instant,
                new WeeklySubmission(3, 1, "G2-2 LiveGS2 synthetic prayer " + tag,
                    "G2-2 LiveGS2 synthetic note " + tag), Array.Empty<Guid>());
            await WriteNewJsonAsync(reportIntentPath, new LiveIntent(instant, F12Code, tag, f12.AccountId, f12.ContactId,
                candidate.Id, candidate.GroupId, listId, candidate.Period.WeekKey), deadline.Token);
            reportIntentWritten = true;

            stage = "weekly-report-concurrent-create";
            reportWriteAttempted = true;
            var results = await Task.WhenAll(
                reports.CreateOnceAsync(candidate, deadline.Token),
                reports.CreateOnceAsync(candidate, deadline.Token));
            concurrentReturns = results.Length;
            if (results.Any(result => result.Id != candidate.Id || result.Period != candidate.Period ||
                result.GroupId != candidate.GroupId || result.Content != candidate.Content))
                throw new InvalidOperationException("G2-2 concurrent report result did not resolve to the original candidate.");

            stage = "weekly-report-readback";
            var report = await reports.FindAsync(period.Value, candidate.GroupId, deadline.Token)
                ?? throw new InvalidOperationException("G2-2 report readback was empty after the confirmed transaction.");
            var identity = await identityReader.FindAsync(period.Value, candidate.GroupId, deadline.Token)
                ?? throw new InvalidOperationException("G2-2 original report identity readback was empty.");
            if (report.Id != candidate.Id || report.Content != candidate.Content || identity.ListId != listId)
                throw new InvalidOperationException("G2-2 report readback did not match the original candidate.");
            reportReadBackCount = 1;

            stage = "readback-complete";
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }

        try
        {
            using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            if (snapshotWriteAttempted && period is not null && snapshotCandidates.Length == 2)
            {
                var snapshotAtCleanup = await snapshots.ReadAsync(period.Value, cleanupDeadline.Token);
                if (snapshotAtCleanup is null)
                    snapshotRemoved = true;
                else if (snapshotCandidates.Any(expected => SameSnapshot(snapshotAtCleanup, expected)))
                    snapshotRemoved = CleanupSnapshot(manager, period.Value, snapshotAtCleanup, snapshotId,
                        cleanupDeadline.Token);
                else
                    throw new InvalidOperationException("G2-2 snapshot cleanup refused a changed or foreign payload.");
                if (!snapshotRemoved) throw new InvalidOperationException("G2-2 exact snapshot cleanup was not confirmed.");
                if (await snapshots.ReadAsync(period.Value, cleanupDeadline.Token) is not null)
                    throw new InvalidOperationException("G2-2 snapshot baseline was not restored.");
            }
            if (reportWriteAttempted && candidate is not null)
            {
                var cleanupReadback = await reports.FindAsync(candidate.Period, candidate.GroupId, cleanupDeadline.Token)
                    ;
                if (cleanupReadback is not null && !SameReport(cleanupReadback, candidate))
                    throw new InvalidOperationException("G2-2 report cleanup refused a row that did not match the saved intent.");
                reportRemoved = cleanupReadback is null || CleanupReport(manager, candidate, listId, cleanupDeadline.Token);
                if (!reportRemoved) throw new InvalidOperationException("G2-2 exact report cleanup was not confirmed.");
                if (await reports.FindAsync(candidate.Period, candidate.GroupId, cleanupDeadline.Token) is not null)
                    throw new InvalidOperationException("G2-2 report baseline was not restored.");
            }
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        if (attempted && (!reportWriteAttempted || reportRemoved))
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
                {
                    AttendanceLiveTests.VerifyTestChurch(service, f12.AccountId, cleanup.Token);
                    CleanupFixtures(service, fixtures);
                    return true;
                }, cleanup.Token);
                output.WriteLine("本輪兩層牧養節點與 List 殘留 0。");
            }
            catch (Exception error)
            {
                cleanupFailure = cleanupFailure is null ? error : new AggregateException(cleanupFailure, error);
            }
        }

        var receipt = new LiveReceipt(DateTimeOffset.UtcNow, F12Code, stage, concurrentReturns, reportReadBackCount,
            reportRemoved, snapshotRemoved, operationFailure?.GetType().Name, cleanupFailure?.GetType().Name,
            snapshotSchemaDiagnostic, mappingCount, pastoralNodeCount);
        await WriteNewJsonAsync(Path.Combine(evidenceDirectory, "receipt.json"), receipt, CancellationToken.None)
            ;
        if (File.Exists(snapshotIntentPath))
        {
            var snapshotIntentHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(snapshotIntentPath)));
            output.WriteLine("G2-2 snapshot intent SHA-256: " + snapshotIntentHash);
        }
        if (reportIntentWritten)
        {
            var reportIntentHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(reportIntentPath)));
            output.WriteLine("G2-2 report intent SHA-256: " + reportIntentHash);
        }
        var receiptHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(
            Path.Combine(evidenceDirectory, "receipt.json"))));
        output.WriteLine("G2-2 LiveGS2 evidence directory: " + evidenceDirectory);
        output.WriteLine("G2-2 receipt SHA-256: " + receiptHash);
        if (operationFailure is not null && cleanupFailure is not null)
            throw new AggregateException("G2-2 LiveGS2 operation and exact cleanup both failed.", operationFailure, cleanupFailure);
        if (operationFailure is not null) throw new InvalidOperationException("G2-2 LiveGS2 failed during " + stage + ".", operationFailure);
        if (cleanupFailure is not null) throw new InvalidOperationException("G2-2 LiveGS2 exact cleanup failed.", cleanupFailure);
        Assert.True(reportRemoved && snapshotRemoved);
    }

    /// <summary>每個節點使用新主鍵與本輪名稱。父節點只由呼叫端以同批實體連結。</summary>
    private static Entity Node(Guid church, string tag, int level)
    {
        var id = Guid.NewGuid();
        return new Entity("new_pastoralnode", id)
        {
            ["new_name"] = $"B22-{tag}-{level}", ["new_code"] = id.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_level"] = level, ["new_isactive"] = new OptionSetValue(100000001)
        };
    }

    /// <summary>查詢只讀本輪主鍵、標記、範圍及版本，排除同名異列被誤刪。</summary>
    private static QueryExpression ExactFixture(Entity row)
    {
        var query = new QueryExpression(row.LogicalName)
        {
            ColumnSet = row.LogicalName == "list"
                ? new ColumnSet("listname", "new_pastoralnodeid", "versionnumber")
                : new ColumnSet("new_name", "new_code", "new_tenantid", "new_parentnodeid", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition(row.LogicalName + "id", ConditionOperator.Equal, row.Id);
        return query;
    }

    /// <summary>先拒絕殘留的週報與出席關聯，再以本輪名稱、原始主鍵、父鍵及版本反序交易刪除。</summary>
    private static void CleanupFixtures(IOrganizationService service, Entity[] fixtures)
    {
        foreach (var (table, link) in new[]
        {
            ("new_group_present_weekly_report", "new_list_group_present_weekly_report"),
            ("new_present_record", "new_list_new_present_record")
        })
        {
            var query = new QueryExpression(table) { TopCount = 1, ColumnSet = new ColumnSet(false) };
            query.Criteria.AddCondition(link, ConditionOperator.Equal, fixtures[2].Id);
            Assert.Empty(service.RetrieveMultiple(query).Entities);
        }
        var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = true };
        foreach (var row in fixtures.Reverse())
        {
            var found = service.RetrieveMultiple(ExactFixture(row));
            if (found.Entities.Count == 0) continue;
            var actual = Assert.Single(found.Entities);
            Assert.Equal(row.Id, actual.Id);
            foreach (var key in row.LogicalName == "list" ? new[] { "listname", "new_pastoralnodeid" }
                : new[] { "new_name", "new_code", "new_tenantid", "new_parentnodeid" })
            {
                row.Attributes.TryGetValue(key, out var expected);
                actual.Attributes.TryGetValue(key, out var value);
                if (expected is EntityReference reference)
                {
                    var target = Assert.IsType<EntityReference>(value);
                    Assert.Equal(reference.Id, target.Id);
                    Assert.Equal(reference.LogicalName, target.LogicalName);
                }
                else Assert.Equal(expected, value);
            }
            Assert.False(string.IsNullOrEmpty(actual.RowVersion));
            transaction.Requests.Add(new DeleteRequest
            {
                Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = actual.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }
        if (transaction.Requests.Count > 0)
            Assert.IsType<ExecuteTransactionResponse>(service.Execute(transaction));
        foreach (var row in fixtures)
            Assert.Empty(service.RetrieveMultiple(ExactFixture(row)).Entities);
    }

    /// <summary>解析唯讀的 F12 g201 回執，只接受唯一已確認的教會 Account 與 Contact。</summary>
    private static F12Identities ReadF12Identities()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(ManifestPath));
        var root = document.RootElement;
        if (ReadText(root, "organization") != "goodshepherd20" || ReadText(root, "product") != Product ||
            ReadText(root, "code") != F12Code || ReadText(root, "creationOutcome") != "confirmed" ||
            !root.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("G2-2 F12 manifest is not the confirmed g201 test church.");
        Guid One(string entity)
        {
            var ids = records.EnumerateArray().Where(row => ReadText(row, "entity") == entity)
                .Select(row => Guid.TryParseExact(ReadText(row, "id"), "D", out var id) ? id : Guid.Empty).ToArray();
            return ids.Length == 1 && ids[0] != Guid.Empty
                ? ids[0]
                : throw new InvalidOperationException("G2-2 F12 manifest has an invalid " + entity + " identity count.");
        }
        return new F12Identities(One("account"), One("contact"));
    }

    /// <summary>讀取 JSON 字串欄位且拒絕錯型，讓清冊驗證不依賴寬鬆轉型。</summary>
    private static string? ReadText(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    /// <summary>沿唯一教會週鍵取快照正式主鍵，後續清理仍須重新比對 tenant、週、版次與唯一 payload。</summary>
    private static Guid ReadSnapshotId(IDataverseConnectionManager manager, WeeklyPeriod period,
        WeeklySnapshot expected, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
        {
            var query = new QueryExpression("new_gs2weeklysnapshot")
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_weekkey", "new_version", "new_name", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, period.Scope.ChurchId);
            query.Criteria.AddCondition("new_weekkey", ConditionOperator.Equal, period.WeekKey);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, Active);
            ct.ThrowIfCancellationRequested();
            var rows = service.RetrieveMultiple(query);
            if (rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
                rows.Entities[0].GetAttributeValue<string>("new_version") != expected.Version.ToString("D19", CultureInfo.InvariantCulture) ||
                rows.Entities[0].GetAttributeValue<string>("new_name") != $"Gs2Weekly:{period.Scope.ChurchId:N}:{period.WeekKey}")
                throw new InvalidOperationException("G2-2 snapshot row identity did not match this test operation.");
            return rows.Entities[0].Id;
        }, ct);

    /// <summary>產生只含 Published schema 型別、容量、RequiredLevel 與 key 名稱的非個資診斷。</summary>
    private static string ReadSnapshotSchemaDiagnostic(IDataverseConnectionManager manager, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
        {
            var response = service.Execute(new RetrieveEntityRequest
            {
                LogicalName = "new_gs2weeklysnapshot",
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            }) as RetrieveEntityResponse;
            var metadata = response?.EntityMetadata;
            if (metadata is null) return "entity:missing";
            var fieldShapes = SnapshotDiagnosticFields.Select(name =>
            {
                var matches = metadata.Attributes?.Where(attribute => attribute.LogicalName == name).Take(2).ToArray() ?? [];
                if (matches.Length != 1) return name + ":count=" + matches.Length.ToString(CultureInfo.InvariantCulture);
                var attribute = matches[0];
                var length = attribute switch
                {
                    StringAttributeMetadata text => " length=" + Convert.ToString(text.MaxLength, CultureInfo.InvariantCulture),
                    MemoAttributeMetadata memo => " length=" + Convert.ToString(memo.MaxLength, CultureInfo.InvariantCulture),
                    _ => string.Empty
                };
                var targets = attribute is LookupAttributeMetadata lookup
                    ? " targets=" + string.Join(",", lookup.Targets ?? [])
                    : string.Empty;
                return name + "=" + attribute.AttributeType + length + targets +
                    " required=" + attribute.RequiredLevel?.Value +
                    " audit=" + attribute.IsAuditEnabled?.Value;
            });
            var keys = metadata.Keys?.Select(key => key.LogicalName + "/" + key.EntityKeyIndexStatus + "/" +
                string.Join(",", key.KeyAttributes ?? [])).ToArray() ?? [];
            var primaryIdCount = metadata.Attributes?.Count(attribute =>
                attribute.LogicalName == metadata.PrimaryIdAttribute && attribute is UniqueIdentifierAttributeMetadata) ?? 0;
            var primaryIdAttributes = metadata.Attributes?.Where(attribute =>
                    string.Equals(attribute.LogicalName, metadata.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase))
                .Select(attribute => attribute.LogicalName + "/" + attribute.GetType().Name + "/" + attribute.AttributeType +
                    "/primary=" + attribute.IsPrimaryId)
                .ToArray() ?? [];
            return "entity=" + metadata.LogicalName + "; id=" + metadata.PrimaryIdAttribute +
                "; primaryIdSpecializedClrTypeCount=" + primaryIdCount.ToString(CultureInfo.InvariantCulture) +
                "; primaryIdAttributes=" + string.Join(",", primaryIdAttributes) +
                "; owner=" + metadata.OwnershipType +
                "; audit=" + metadata.IsAuditEnabled?.Value + "; concurrency=" + metadata.IsOptimisticConcurrencyEnabled +
                "; versionnumber=" + metadata.Attributes?.SingleOrDefault(attribute => attribute.LogicalName == "versionnumber")?.AttributeType +
                "; fields=" + string.Join("|", fieldShapes) + "; keys=" + string.Join("|", keys);
        }, ct);

    /// <summary>僅在本輪週報主鍵、內容、教會、List、週鍵與所有出席引用均精確相符時刪除。</summary>
    private static bool CleanupReport(IDataverseConnectionManager manager, WeeklyReport expected, Guid listId,
        CancellationToken ct) => GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
    {
        var row = service.Retrieve("new_group_present_weekly_report", expected.Id,
            new ColumnSet("new_name", "new_list_group_present_weekly_report", "new_sunday_date", "new_weekkey",
                "new_submittedon", "new_nodepath", "new_dedupekey", "new_gs2presentcount", "new_gs2newcomercount",
                "new_gs2prayer", "new_gs2notes", "new_gs2expiresweek", "new_gs2retentionstatus", "statecode"));
        if (row.Id != expected.Id || row.GetAttributeValue<string>("new_dedupekey") != expected.DedupeKey ||
            row.GetAttributeValue<string>("new_weekkey") != expected.Period.WeekKey ||
            row.GetAttributeValue<EntityReference>("new_list_group_present_weekly_report") is not
                { LogicalName: "list", Id: var actualList } || actualList != listId ||
            row.GetAttributeValue<string>("new_name") != $"Gs2Weekly:{expected.Period.Scope.ChurchId:N}:{expected.GroupId:N}:{expected.Period.WeekKey}" ||
            row.GetAttributeValue<DateTime?>("new_sunday_date") is not { } sunday || !D365WeeklyReportStore.IsWeekDate(sunday, expected.Period, new ChurchClock()) ||
            row.GetAttributeValue<string>("new_nodepath") != string.Join("/", expected.Path.Nodes.Select(node => node.Id.ToString("N"))) ||
            row.GetAttributeValue<int?>("new_gs2presentcount") != expected.Content.Present ||
            row.GetAttributeValue<int?>("new_gs2newcomercount") != expected.Content.Newcomers ||
            row.GetAttributeValue<string>("new_gs2prayer") != expected.Content.Prayer ||
            row.GetAttributeValue<string>("new_gs2notes") != expected.Content.Notes ||
            row.GetAttributeValue<OptionSetValue>("new_gs2retentionstatus") is not { Value: RetentionActive } ||
            row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: Active })
            throw new InvalidOperationException("G2-2 report cleanup found a row that did not match the saved intent.");
        var attendance = new QueryExpression("new_present_record") { ColumnSet = new ColumnSet("new_present_recordid"), TopCount = 2 };
        attendance.Criteria.AddCondition("new_group_present_weekly_report_prese", ConditionOperator.Equal, expected.Id);
        if (service.RetrieveMultiple(attendance).Entities.Count != 0)
            throw new InvalidOperationException("G2-2 cleanup refused to cascade-delete an attendance row.");
        service.Delete("new_group_present_weekly_report", expected.Id);
        var verify = new QueryExpression("new_group_present_weekly_report")
        {
            ColumnSet = new ColumnSet("new_group_present_weekly_reportid"), TopCount = 2
        };
        verify.Criteria.AddCondition("new_group_present_weekly_reportid", ConditionOperator.Equal, expected.Id);
        return service.RetrieveMultiple(verify).Entities.Count == 0;
    }, ct);

    /// <summary>只有 CAS 後仍是同一版完整快照時才移除該主鍵，否則保留資料並回報清理衝突。</summary>
    private static bool CleanupSnapshot(IDataverseConnectionManager manager, WeeklyPeriod period,
        WeeklySnapshot persisted, Guid expectedId, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
        {
            var query = new QueryExpression("new_gs2weeklysnapshot")
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_weekkey", "new_version", "new_name", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, period.Scope.ChurchId);
            query.Criteria.AddCondition("new_weekkey", ConditionOperator.Equal, period.WeekKey);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, Active);
            var rows = service.RetrieveMultiple(query);
            if (rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
                expectedId != Guid.Empty && rows.Entities[0].Id != expectedId ||
                rows.Entities[0].GetAttributeValue<string>("new_version") != persisted.Version.ToString("D19", CultureInfo.InvariantCulture) ||
                rows.Entities[0].GetAttributeValue<string>("new_name") != $"Gs2Weekly:{period.Scope.ChurchId:N}:{period.WeekKey}")
                throw new InvalidOperationException("G2-2 snapshot cleanup found a row that did not match the saved intent.");
            service.Delete("new_gs2weeklysnapshot", expectedId);
            var verify = new QueryExpression("new_gs2weeklysnapshot")
            {
                ColumnSet = new ColumnSet("new_gs2weeklysnapshotid"), TopCount = 2
            };
            verify.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, period.Scope.ChurchId);
            verify.Criteria.AddCondition("new_weekkey", ConditionOperator.Equal, period.WeekKey);
            return service.RetrieveMultiple(verify).Entities.Count == 0;
        }, ct);

    /// <summary>確認回報完整純值仍與本輪 candidate 相符，不以同名、週鍵或 display text 代替正式 ID。</summary>
    private static bool SameReport(WeeklyReport actual, WeeklyReport expected) =>
        actual.Id == expected.Id && actual.Period == expected.Period && actual.GroupId == expected.GroupId &&
        actual.AreaId == expected.AreaId && actual.Content == expected.Content && actual.Path.Nodes.Count == expected.Path.Nodes.Count &&
        actual.Path.Nodes.Zip(expected.Path.Nodes).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.ParentId == pair.Second.ParentId && pair.First.Name == pair.Second.Name) &&
        actual.AttendanceIds.Count == 0;

    /// <summary>逐列比對快照正式小組鍵、版本、路徑與純計數後，才允許清理本輪快照。</summary>
    private static bool SameSnapshot(WeeklySnapshot actual, WeeklySnapshot expected) =>
        actual.Period == expected.Period && actual.Version == expected.Version && actual.Rows.Count == expected.Rows.Count &&
        actual.Rows.Zip(expected.Rows).All(pair => pair.First.GroupId == pair.Second.GroupId &&
            pair.First.AreaId == pair.Second.AreaId && pair.First.Present == pair.Second.Present &&
            pair.First.Newcomers == pair.Second.Newcomers && pair.First.LinkedAttendance == pair.Second.LinkedAttendance &&
            pair.First.Path.Nodes.Count == pair.Second.Path.Nodes.Count &&
            pair.First.Path.Nodes.Zip(pair.Second.Path.Nodes).All(node => node.First.Id == node.Second.Id &&
                node.First.ParentId == node.Second.ParentId && node.First.Name == node.Second.Name));

    /// <summary>以 CreateNew、WriteThrough 與 FlushAsync 寫入不含秘密的可恢復意圖與固定欄位回執。</summary>
    private static async Task WriteNewJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, value, cancellationToken: ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>記錄已確認的回合範圍與主鍵，不序列化週報原文、Contact 個資或任何認證設定。</summary>
    private sealed record LiveIntent(DateTimeOffset StartedAtUtc, string F12Code, string Tag, Guid AccountId,
        Guid ContactId, Guid ReportId, Guid GroupId, Guid ListId, string WeekKey);

    /// <summary>週快照唯一鍵及固定名稱已在第一筆資料列寫入前持久化，供不確定結果按原鍵續查。</summary>
    private sealed record SnapshotIntent(DateTimeOffset StartedAtUtc, string F12Code, string Tag,
        Guid AccountId, string WeekKey, string SnapshotName);

    /// <summary>留下有限結果計數與錯誤型別，供後續以 intent 和 D365 原鍵對帳。</summary>
    private sealed record LiveReceipt(DateTimeOffset CompletedAtUtc, string F12Code, string Stage,
        int ConcurrentReturns, long ReportReadBackCount, bool ReportCleanupConfirmed,
        bool SnapshotCleanupConfirmed, string? OperationFailureType, string? CleanupFailureType,
        string? SnapshotSchemaDiagnostic, int? MappingCount, int? PastoralNodeCount);

    /// <summary>只允許建立本輪鎖且內容仍一致時由此案例釋放，既有 owner 一律拒絕。</summary>
    private sealed class D365LiveLock : IDisposable
    {
        private readonly string path;
        private readonly string content;
        private readonly FileStream stream;
        private D365LiveLock(string path, string content, FileStream stream)
        { this.path = path; this.content = content; this.stream = stream; }

        internal static D365LiveLock Acquire()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "locks");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "test-env-d365.lock");
            var start = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var content = $"lane=B wp=G2-2 start={start} purpose=LiveGS2\r\n";
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024, FileOptions.WriteThrough);
            try
            {
                stream.Write(new UTF8Encoding(false, true).GetBytes(content));
                stream.Flush(flushToDisk: true);
                return new D365LiveLock(path, content, stream);
            }
            catch
            {
                stream.Dispose();
                if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content) File.Delete(path);
                throw;
            }
        }

        public void Dispose()
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content) File.Delete(path);
        }
    }

    /// <summary>清冊只保留本輪固定教會與操作 Contact 的正式識別，不保留 JSON document。</summary>
    private sealed record F12Identities(Guid AccountId, Guid ContactId);

}
