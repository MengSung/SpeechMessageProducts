/*
檔案整體說明
目的與定位：G2-2 在 goodshepherd20 的 LiveGS2 驗收，使用 F12 已確認的 g201 教會與正式週報資料端，
驗證 D365 週報同鍵並行建立、權威讀回，以及完整快照的 Create／RowVersion CAS Update。
主要流程：先排他取得線 B D365 鎖，載入原有 D365 測試站組態與受限 F12 清冊，核對固定組織、教會旗標、
週報 Published 欄鍵、有效歷史 List、牧養路徑與 F8 小組 Create 權限。僅選本週沒有週報且沒有簽到資料的
正式小組，先讀回空快照基線，再保存不含連線設定的本輪意圖。接著以原週報 ID／鍵並行建立及重送，
讀回原文、路徑和主鍵，再以快照版本 1、2 驗證建立與 RowVersion CAS 更新。
清理只刪除可逐欄確認屬於本輪的快照和週報；週報刪除前必須確認沒有任何出席列引用它。若資料衝突、
結果未知或讀回欄位變更，保留原意圖並停止擴大清理。既有教會、牧養節點、List、Contact、權限與出席列不建立、不改寫。
使用邊界與維護：只允許 goodshepherd20 與 g201，使用本站既有測試組態，不連 LINE、不部署、不操作結構，
也不輸出或複製 User Secrets／連線字串。D365 鎖、服務提供者、SDK pool、診斷物件及證據串流各由本案例
唯一擁有者釋放；SDK 租約由共用 lease owner 於每次同步操作後歸還。所有測試資料含隨機本輪標記並有界於單一
教會和當週，沒有快取、Session 狀態或背景工作。
失敗處理與驗證：未取得鎖、清冊、schema、F8、空基線或唯一無簽到小組時，在寫入前拒絕。交易逾時只能沿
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
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Pastoral;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>在 g201 驗證真正的週報 writer、並行重送、快照 CAS 與本輪資料精確清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-2")]
public sealed class WeeklyReportLiveTests(ITestOutputHelper output)
{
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
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(evidenceDirectory, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        await using var services = new ServiceCollection().AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = services.GetRequiredService<IDataverseConnectionManager>();

        var instant = DateTimeOffset.UtcNow;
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
        var access = new DataverseAccessPolicy(token => new AccessLease(manager.Acquire(token)), diagnostics, Product);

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
                var path = tree.FindPath(mapping.NodeId);
                if (path is null || path.Nodes.Count < 2 || mapping.ListId == Guid.Empty) continue;
                if (await reports.FindAsync(period.Value, mapping.NodeId, deadline.Token) is not null)
                    continue;
                if ((await attendance.ReadWeekAsync(new AttendanceScope(Organization, f12.AccountId),
                    period.Value.LocalSunday, null, mapping.NodeId, deadline.Token)).Count != 0)
                    continue;
                groups.Add((new WeeklyGroup(period.Value.Scope, mapping.NodeId, path.Nodes[^2].Id), path, mapping.ListId));
                break;
            }
            var selected = Assert.Single(groups);
            listId = selected.ListId;
            var decision = await access.AuthorizeAsync(new Actor(f12.ContactId, f12.AccountId, Product),
                D365WeeklyAccessAuthority.FeatureCode, AccessOperation.Create,
                new DataScope(f12.AccountId, null, selected.Group.GroupId), deadline.Token);
            if (!decision.Allowed || decision.Scope != ScopeLevel.Group)
                throw new InvalidOperationException("G2-2 F8 Group Create was not confirmed for the selected g201 group.");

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
            row.GetAttributeValue<DateTime?>("new_sunday_date") is not { } sunday || sunday.Date != expected.Period.LocalSunday.Date ||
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

    /// <summary>將共用 lease 暫借給 F8 executor；不擁有 connection pool，按 executor 指示標故障及歸還。</summary>
    private sealed class AccessLease(IClientLease lease) : IAccessDataverseLease
    {
        public IOrganizationService Service => lease.Service;
        public void MarkFaulted() => lease.MarkFaulted();
        public void Dispose() => lease.Dispose();
    }
}
