/*
檔案整體說明
目的與定位：提供 G3-3 正式服事預設 D365 adapter 在 goodshepherd20 的 LiveGS2 自有表閉環驗收。
主要流程：先由安全測試入口取得 G3-3 專屬環境鎖，核對 F12 g201 清冊、Published metadata 與本輪唯一前綴沒有既有資料，再呼叫正式 D365ServiceDefaultsStore 並行初始化 61 個職分、5 個互斥群組及其關聯，依穩定代碼／外鍵讀回、重播驗證不重複建立，最後按反向依賴順序使用每列 RowVersion 條件刪除並確認本輪前綴為零筆。
信任邊界與隔離：測試只使用核定的 goodshepherd20／F12 g201，不取得或輸出連線秘密，不呼叫 F4、F5、LINE 或其他組織。角色、群組及關聯均以新 GUID 前綴隔離；同名職分仍以 D365 主鍵區分。資料建立只經正式 adapter，測試程式的清理僅能命中本輪前綴及已讀回的列主鍵。
資源生命週期與失敗處理：連線組態與 ServiceProvider 由單一測試方法擁有，SDK lease 由既有 helper 在操作結束時釋放。測試先寫入不含秘密的 intent，失敗時仍嘗試精確清理；前次程序中斷留下的 intent 只會在 F12 與前綴均通過驗證後復核清理。列集合不完整、欄值漂移、RowVersion 缺失或清理讀回仍有資料時一律失敗並保留 intent 供對帳。
驗證：使用安全入口執行本 LiveGS2 案例，斷言正式 adapter 組織隔離、兩個並行初始化最終同一完整集合、原鍵重播不重複建立、同名資料以不同主鍵保留，並證明關聯先刪、群組次之、職分最後清理且無殘留。這只驗證 G3-3 自有預設資料層，不代表 F8/F4/F5 權威流程已接通，該等 Host 路徑仍依正式權威 fail closed。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>以正式 G3-3 adapter 驗證三張自有表的隔離建立、交易讀回、同鍵重播及條件清理。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G3-3")]
public sealed class D365ServiceDefaultsStoreLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string OrganizationName = "goodshepherd20";
    private const string F12Code = "g201";
    private const int MaximumRows = 101;
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(8);
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>使用兩個同範圍競爭初始化者驗證唯一鍵恢復，並以本輪資料前綴完成可重試清理。</summary>
    [Fact]
    public async Task LiveGS2_G3_3_ServiceDefaultsConcurrentWriteReadReplayAndExactCleanup()
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var lockPath = Path.Combine(common, "lanes", "gs2", "test-env-d365.lock");
        Assert.Equal("G3-3", Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        var owner = File.ReadAllText(lockPath);
        Assert.StartsWith("lane=B wp=G3-3 start=", owner, StringComparison.Ordinal);
        Assert.Contains(" purpose=LiveGS2-", owner, StringComparison.Ordinal);

        var churchId = ReadF12Church(common);
        using var deadline = new CancellationTokenSource(TestTimeout);
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions(Product, OrganizationId,
            "Server=127.0.0.1,1;Database=GoodShepherd2TestOnly;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var store = new D365ServiceDefaultsStore(manager, deployment);
        var evidenceRoot = Path.Combine(common, "evidence", "gs2", "G3-3");
        Directory.CreateDirectory(evidenceRoot);
        await ReconcilePreviousRunsAsync(evidenceRoot, manager, churchId, deadline.Token);

        var token = Guid.NewGuid().ToString("N");
        var prefix = "B33" + token;
        var runDirectory = Path.Combine(evidenceRoot, "service-defaults-live-" + token);
        Directory.CreateDirectory(runDirectory);
        var intentPath = Path.Combine(runDirectory, "intent.json");
        var cleanedPath = Path.Combine(runDirectory, "cleanup-readback.json");
        var seeds = CreateRunSeeds(prefix);
        var intentWritten = false;
        var cleaned = false;
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        IReadOnlyDictionary<string, Guid>? firstRoleIds = null;
        IReadOnlyDictionary<string, Guid>? firstGroupIds = null;

        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
            {
                AttendanceLiveTests.VerifyTestChurch(service, churchId, deadline.Token);
                Assert.Equal(F12Code, service.Retrieve("account", churchId, new ColumnSet("new_tenantcode"))
                    .GetAttributeValue<string>("new_tenantcode"));
                AssertNoRowsForPrefix(service, churchId, prefix);
                return true;
            }, deadline.Token);

            await WriteNewJsonAsync(intentPath,
                new LiveRunIntent(OrganizationName, F12Code, churchId, prefix, DateTimeOffset.UtcNow,
                    seeds.Roles.Count, seeds.Groups.Count, ExpectedMemberCount(seeds)), CancellationToken.None);
            intentWritten = true;

            await Task.WhenAll(
                store.EnsureAsync(OrganizationId, churchId, seeds, deadline.Token),
                store.EnsureAsync(OrganizationId, churchId, seeds, deadline.Token));

            var actual = ReadAndValidateRows(manager, churchId, prefix, seeds, deadline.Token);
            firstRoleIds = actual.RoleIds;
            firstGroupIds = actual.GroupIds;
            output.WriteLine($"G3-3 本輪前綴 {prefix} 正式 adapter 讀回職分={actual.RoleIds.Count}、互斥群組={actual.GroupIds.Count}、關聯={actual.MemberCount}，同名職分以不同 D365 ID 保留。");

            await store.EnsureAsync(OrganizationId, churchId, seeds, deadline.Token);
            var replay = ReadAndValidateRows(manager, churchId, prefix, seeds, deadline.Token);
            Assert.Equal(firstRoleIds.OrderBy(pair => pair.Key), replay.RoleIds.OrderBy(pair => pair.Key));
            Assert.Equal(firstGroupIds.OrderBy(pair => pair.Key), replay.GroupIds.OrderBy(pair => pair.Key));
            output.WriteLine("G3-3 同一教會與本輪角色／群組／關聯鍵重播後，所有正式主鍵均保持不變。");
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }
        finally
        {
            if (intentWritten)
            {
                try
                {
                    using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    var cleanup = GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId,
                        service => CleanupRun(service, churchId, prefix, seeds, cleanupDeadline.Token), cleanupDeadline.Token);
                    cleaned = cleanup.Cleaned;
                    if (!cleaned)
                        cleanupFailure = new InvalidOperationException("G3-3 清理後仍有本輪前綴資料。");
                    else
                    {
                        await WriteNewJsonAsync(cleanedPath,
                            new CleanupReadback(DateTimeOffset.UtcNow, cleanup.RoleCount, cleanup.GroupCount,
                                cleanup.MemberCount, cleanup.RemainingRows), CancellationToken.None);
                        output.WriteLine($"G3-3 RowVersion 條件刪除職分={cleanup.RoleCount}、互斥群組={cleanup.GroupCount}、關聯={cleanup.MemberCount}，精確讀回殘留={cleanup.RemainingRows}。");
                    }
                }
                catch (Exception exception)
                {
                    cleanupFailure = exception;
                }
            }
        }

        if (cleanupFailure is not null)
        {
            if (operationFailure is not null)
                throw new AggregateException("G3-3 LiveGS2 操作失敗且本輪精確清理未能確認，intent 已保留供對帳。",
                    operationFailure, cleanupFailure);
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
        if (operationFailure is not null)
            ExceptionDispatchInfo.Capture(operationFailure).Throw();

        Assert.True(cleaned, "G3-3 LiveGS2 未能確認本輪自有表精確清理。");
        output.WriteLine("G3-3 完成：正式 adapter 並行初始化、原鍵重播及本輪專屬資料精確清理均通過。");
    }

    /// <summary>確認 F12 清冊唯一指定 goodshepherd20／GoodShepherd2／g201，提取核定教會主鍵。</summary>
    private static Guid ReadF12Church(string common)
    {
        var path = Path.Combine(common, "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        if (root.GetProperty("organization").GetString() != OrganizationName ||
            root.GetProperty("product").GetString() != Product ||
            root.GetProperty("code").GetString() != F12Code ||
            root.GetProperty("creationOutcome").GetString() != "confirmed")
            throw new InvalidOperationException("G3-3 F12 清冊不是核定的 goodshepherd20／g201。");
        var churchId = root.GetProperty("records").EnumerateArray()
            .Single(record => record.GetProperty("entity").GetString() == "account")
            .GetProperty("id").GetGuid();
        return churchId == Guid.Empty
            ? throw new InvalidOperationException("G3-3 F12 清冊缺少有效教會主鍵。")
            : churchId;
    }

    /// <summary>為每次實機執行產生互不重疊的角色代碼、群組代碼與同名前綴。</summary>
    private static ServiceDefaultsSnapshot CreateRunSeeds(string prefix)
    {
        var duplicateRoleName = prefix + "-SameRoleName";
        var duplicateGroupName = prefix + "-SameGroupName";
        var source = ServiceRoleDefaults.ReadEmbedded();
        var roleCodes = source.Roles.Select((role, index) => new
            {
                role.Code,
                TestCode = prefix + "-R" + (index + 1).ToString("D3", CultureInfo.InvariantCulture)
            })
            .ToDictionary(item => item.Code, item => item.TestCode, StringComparer.Ordinal);
        var roles = source.Roles.Select(role => role with
        {
            Code = roleCodes[role.Code],
            Name = duplicateRoleName,
            Aliases = Array.AsReadOnly(Array.Empty<string>())
        }).ToArray();
        var groups = source.Groups.Select((group, index) => group with
        {
            Code = prefix + "-G" + (index + 1).ToString("D2", CultureInfo.InvariantCulture),
            Name = duplicateGroupName,
            RoleCodes = Array.AsReadOnly(group.RoleCodes.Select(code => roleCodes[code]).ToArray()),
            Reason = "G3-3 LiveGS2 test-only conflict"
        }).ToArray();
        return new ServiceDefaultsSnapshot(Array.AsReadOnly(roles), Array.AsReadOnly(groups));
    }

    /// <summary>完成前次程序中斷的 intent；只清除仍能依唯一前綴和完整投影驗證的本線測試列。</summary>
    private static async Task ReconcilePreviousRunsAsync(string evidenceRoot, IDataverseConnectionManager manager,
        Guid churchId, CancellationToken ct)
    {
        foreach (var directory in Directory.EnumerateDirectories(evidenceRoot, "service-defaults-live-*"))
        {
            ct.ThrowIfCancellationRequested();
            var intentPath = Path.Combine(directory, "intent.json");
            var cleanedPath = Path.Combine(directory, "cleanup-readback.json");
            if (!File.Exists(intentPath) || File.Exists(cleanedPath))
                continue;

            using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(intentPath, ct));
            var root = document.RootElement;
            var prefix = root.GetProperty("prefix").GetString();
            var priorChurch = root.GetProperty("churchId").GetGuid();
            if (root.GetProperty("organization").GetString() != OrganizationName ||
                root.GetProperty("f12Code").GetString() != F12Code || priorChurch != churchId ||
                prefix is null || !prefix.StartsWith("B33", StringComparison.Ordinal) ||
                prefix.Length != 35 || !prefix.AsSpan(3).ToString().All(Uri.IsHexDigit))
                throw new InvalidOperationException("G3-3 前次 intent 的教會或本輪前綴不符，拒絕自動清理。");

            var seeds = CreateRunSeeds(prefix);
            var cleanup = GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId,
                service => CleanupRun(service, churchId, prefix, seeds, ct), ct);
            if (!cleanup.Cleaned)
                throw new InvalidOperationException("G3-3 前次 intent 的精確清理未達零殘留。");
            await WriteNewJsonAsync(cleanedPath,
                new CleanupReadback(DateTimeOffset.UtcNow, cleanup.RoleCount, cleanup.GroupCount,
                    cleanup.MemberCount, cleanup.RemainingRows), ct);
        }
    }

    /// <summary>依本輪前綴建立有限的讀取條件，基線非空或過量時不得開始寫入。</summary>
    private static void AssertNoRowsForPrefix(IOrganizationService service, Guid churchId, string prefix)
    {
        var roles = ReadTaggedRows(service, "new_servicerole", "new_code", churchId, prefix,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_category", "new_aliases",
                "new_requiredcount", "new_sortorder", "new_isactive", "statecode", "versionnumber"));
        var groups = ReadTaggedRows(service, "new_conflictgroup", "new_code", churchId, prefix,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_level", "statecode", "versionnumber"));
        var members = ReadTaggedRows(service, "new_conflictmember", "new_name", churchId, prefix,
            new ColumnSet("new_name", "new_tenantid", "new_conflictgroupid", "new_serviceroleid", "statecode", "versionnumber"));
        if (roles.Count != 0 || groups.Count != 0 || members.Count != 0)
            throw new InvalidOperationException("G3-3 本輪隨機前綴已有資料，保留既有列並停止。");
    }

    /// <summary>以正式 adapter 完成內部完整讀回，再額外從資料庫讀取三張表核對原鍵及投影。</summary>
    private static LiveRows ReadAndValidateRows(IDataverseConnectionManager manager, Guid churchId, string prefix,
        ServiceDefaultsSnapshot seeds, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId,
            service => ReadAndValidateRows(service, churchId, prefix, seeds), ct);

    /// <summary>核對本輪角色／群組／關聯的完整數量、所有穩定鍵、教會查閱與 RowVersion。</summary>
    private static LiveRows ReadAndValidateRows(IOrganizationService service, Guid churchId, string prefix,
        ServiceDefaultsSnapshot seeds)
    {
        var rows = ReadTaggedRowsAll(service, churchId, prefix);
        var roleMap = ValidateRoleRows(rows.Roles, churchId, seeds);
        var groupMap = ValidateGroupRows(rows.Groups, churchId, seeds);
        ValidateMemberRows(rows.Members, churchId, seeds, roleMap, groupMap);
        return new LiveRows(roleMap, groupMap, rows.Members.Count);
    }

    /// <summary>清理前完整檢核本輪列集合，按關聯、群組、職分反序執行 RowVersion 條件刪除。</summary>
    private static CleanupOutcome CleanupRun(IOrganizationService service, Guid churchId, string prefix,
        ServiceDefaultsSnapshot seeds, CancellationToken ct)
    {
        var rows = ReadTaggedRowsAll(service, churchId, prefix);
        if (rows.Roles.Count == 0 && rows.Groups.Count == 0 && rows.Members.Count == 0)
            return new CleanupOutcome(true, 0, 0, 0, 0);

        var roleMap = ValidateRoleRows(rows.Roles, churchId, seeds);
        var groupMap = ValidateGroupRows(rows.Groups, churchId, seeds);
        ValidateMemberRows(rows.Members, churchId, seeds, roleMap, groupMap);
        var deletes = rows.Members.Concat(rows.Groups).Concat(rows.Roles).Select(ConditionalDelete).ToArray();
        if (deletes.Length > 100)
            throw new InvalidOperationException("G3-3 LiveGS2 清理操作超過單一交易上限。");

        ct.ThrowIfCancellationRequested();
        var requests = new OrganizationRequestCollection();
        foreach (var delete in deletes)
            requests.Add(delete);
        var response = service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false });
        if (response is not ExecuteTransactionResponse)
            throw new InvalidOperationException("G3-3 LiveGS2 RowVersion 清理交易沒有明確回應。");

        var remaining = ReadTaggedRowsAll(service, churchId, prefix);
        var remainingCount = remaining.Roles.Count + remaining.Groups.Count + remaining.Members.Count;
        return new CleanupOutcome(remainingCount == 0, rows.Roles.Count, rows.Groups.Count,
            rows.Members.Count, remainingCount);
    }

    /// <summary>讀取三表唯一測試前綴；每一查詢限制 101 筆以拒絕不完整的清理清冊。</summary>
    private static TaggedRows ReadTaggedRowsAll(IOrganizationService service, Guid churchId, string prefix)
    {
        var roles = ReadTaggedRows(service, "new_servicerole", "new_code", churchId, prefix,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_category", "new_aliases",
                "new_requiredcount", "new_sortorder", "new_isactive", "statecode", "versionnumber"));
        var groups = ReadTaggedRows(service, "new_conflictgroup", "new_code", churchId, prefix,
            new ColumnSet("new_name", "new_tenantid", "new_code", "new_level", "statecode", "versionnumber"));
        var members = ReadTaggedRows(service, "new_conflictmember", "new_name", churchId, prefix,
            new ColumnSet("new_name", "new_tenantid", "new_conflictgroupid", "new_serviceroleid", "statecode", "versionnumber"));
        return new TaggedRows(roles, groups, members);
    }

    /// <summary>只按同教會與本輪前綴查詢，不將其他教會或其他名稱相似資料納入清理。</summary>
    private static List<Entity> ReadTaggedRows(IOrganizationService service, string table, string markerField,
        Guid churchId, string prefix, ColumnSet columns)
    {
        var query = new QueryExpression(table) { ColumnSet = columns, TopCount = MaximumRows };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, churchId);
        query.Criteria.AddCondition(markerField, ConditionOperator.BeginsWith, prefix);
        var rows = service.RetrieveMultiple(query);
        if (rows.MoreRecords || rows.Entities.Count >= MaximumRows)
            throw new InvalidOperationException($"G3-3 {table} 本輪前綴讀回超過清理上限。");
        return rows.Entities.ToList();
    }

    /// <summary>以代碼及正式主鍵建立職分 map，並保留相同顯示名稱但不同主鍵的所有資料列。</summary>
    private static Dictionary<string, Guid> ValidateRoleRows(List<Entity> rows, Guid churchId,
        ServiceDefaultsSnapshot seeds)
    {
        if (rows.Count != seeds.Roles.Count || rows.Select(row => row.Id).Distinct().Count() != rows.Count ||
            seeds.Roles.Select(role => role.Name).Distinct(StringComparer.Ordinal).Count() != 1)
            throw new InvalidOperationException("G3-3 職分數量、D365 主鍵或同名保留斷言不符。");
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);
        for (var index = 0; index < seeds.Roles.Count; index++)
        {
            var seed = seeds.Roles[index];
            var row = rows.SingleOrDefault(item => item.GetAttributeValue<string>("new_code") == seed.Code);
            if (row is null || row.Id == Guid.Empty ||
                row.GetAttributeValue<string>("new_name") != seed.Name ||
                ReferenceId(row, "new_tenantid", "account") != churchId ||
                row.GetAttributeValue<OptionSetValue>("new_category")?.Value != seed.Category ||
                row.GetAttributeValue<string>("new_aliases") != JsonSerializer.Serialize(seed.Aliases) ||
                row.GetAttributeValue<int?>("new_requiredcount") != seed.MinimumCount ||
                row.GetAttributeValue<int?>("new_sortorder") != index + 1 ||
                row.GetAttributeValue<OptionSetValue>("new_isactive")?.Value !=
                    (seed.DefaultEnabled ? 100000001 : 100000000) ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                !HasValidRowVersion(row) || !map.TryAdd(seed.Code, row.Id))
                throw new InvalidOperationException("G3-3 職分主鍵、教會或欄值與本輪 seed 不符。");
        }
        if (rows.Select(row => row.GetAttributeValue<string>("new_name")).Distinct(StringComparer.Ordinal).Count() != 1 ||
            map.Values.Distinct().Count() != seeds.Roles.Count)
            throw new InvalidOperationException("G3-3 同名職分被合併或正式主鍵重複。");
        return map;
    }

    /// <summary>以群組代碼讀回互斥群組，確保同名列仍依 D365 主鍵各自保存。</summary>
    private static Dictionary<string, Guid> ValidateGroupRows(List<Entity> rows, Guid churchId,
        ServiceDefaultsSnapshot seeds)
    {
        if (rows.Count != seeds.Groups.Count || rows.Select(row => row.Id).Distinct().Count() != rows.Count)
            throw new InvalidOperationException("G3-3 互斥群組數量或 D365 主鍵不符。");
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var seed in seeds.Groups)
        {
            var row = rows.SingleOrDefault(item => item.GetAttributeValue<string>("new_code") == seed.Code);
            if (row is null || row.Id == Guid.Empty || row.GetAttributeValue<string>("new_name") != seed.Name ||
                ReferenceId(row, "new_tenantid", "account") != churchId ||
                row.GetAttributeValue<OptionSetValue>("new_level")?.Value != seed.Level ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                !HasValidRowVersion(row) || !map.TryAdd(seed.Code, row.Id))
                throw new InvalidOperationException("G3-3 群組主鍵、教會或欄值與本輪 seed 不符。");
        }
        if (rows.Select(row => row.GetAttributeValue<string>("new_name")).Distinct(StringComparer.Ordinal).Count() != 1 ||
            map.Values.Distinct().Count() != seeds.Groups.Count)
            throw new InvalidOperationException("G3-3 同名群組被合併或正式主鍵重複。");
        return map;
    }

    /// <summary>依 Active 關聯鍵及教會驗證每一互斥成員，不按顯示名稱合併資料。</summary>
    private static void ValidateMemberRows(List<Entity> rows, Guid churchId, ServiceDefaultsSnapshot seeds,
        Dictionary<string, Guid> roleIds, Dictionary<string, Guid> groupIds)
    {
        var expected = seeds.Groups.SelectMany(group => group.RoleCodes.Select(roleCode =>
            (GroupCode: group.Code, RoleCode: roleCode, GroupId: groupIds[group.Code], RoleId: roleIds[roleCode]))).ToArray();
        if (rows.Count != expected.Length || rows.Select(row => row.Id).Distinct().Count() != rows.Count)
            throw new InvalidOperationException("G3-3 互斥關聯數量或 D365 主鍵不符。");
        var seen = new HashSet<(Guid GroupId, Guid RoleId)>();
        foreach (var row in rows)
        {
            var groupId = ReferenceId(row, "new_conflictgroupid", "new_conflictgroup");
            var roleId = ReferenceId(row, "new_serviceroleid", "new_servicerole");
            var expectedLink = expected.SingleOrDefault(item => item.GroupId == groupId && item.RoleId == roleId);
            if (row.Id == Guid.Empty || ReferenceId(row, "new_tenantid", "account") != churchId ||
                expectedLink.GroupId == Guid.Empty || row.GetAttributeValue<string>("new_name") !=
                expectedLink.GroupCode + ":" + expectedLink.RoleCode ||
                row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
                !HasValidRowVersion(row) || !seen.Add((groupId, roleId)))
                throw new InvalidOperationException("G3-3 關聯主鍵、教會或唯一鍵投影不符。");
        }
        if (seen.Count != expected.Length)
            throw new InvalidOperationException("G3-3 互斥關聯存在缺列。");
    }

    /// <summary>只刪除明確核對過的正式列，D365 RowVersion 不符時整筆清理交易回滾。</summary>
    private static DeleteRequest ConditionalDelete(Entity row)
    {
        if (!HasValidRowVersion(row))
            throw new InvalidOperationException("G3-3 清理列缺少有效 RowVersion，拒絕刪除。");
        return new DeleteRequest
        {
            Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = row.RowVersion },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
    }

    /// <summary>確認資料列版本是正整數表示，不能在競爭狀態未知時做無條件刪除。</summary>
    private static bool HasValidRowVersion(Entity row) => row.RowVersion is { Length: >= 1 and <= 20 } version &&
        version[0] != '0' && ulong.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0;

    /// <summary>驗證參照同時具有預期邏輯實體及非空主鍵。</summary>
    private static Guid ReferenceId(Entity row, string field, string target) =>
        row.GetAttributeValue<EntityReference>(field) is { LogicalName: var actual, Id: var id } &&
        actual == target && id != Guid.Empty ? id : Guid.Empty;

    /// <summary>以同一 F12 教會、邏輯表及唯一前綴查回本輪記錄數，確認不影響其他資料。</summary>
    private static int ExpectedMemberCount(ServiceDefaultsSnapshot seeds) =>
        seeds.Groups.Sum(group => group.RoleCodes.Count);

    /// <summary>將非秘密 intent 或清理回執以 CreateNew 寫入，避免覆蓋前次作業證據。</summary>
    private static async Task WriteNewJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await JsonSerializer.SerializeAsync(stream, value, EvidenceJsonOptions, ct);
        await stream.FlushAsync(ct);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>單次有限查詢取得的三張資料表列集合。</summary>
    private sealed record TaggedRows(List<Entity> Roles, List<Entity> Groups, List<Entity> Members);

    /// <summary>完成欄值驗證後依穩定商業鍵索引的主鍵快照。</summary>
    private sealed record LiveRows(IReadOnlyDictionary<string, Guid> RoleIds,
        IReadOnlyDictionary<string, Guid> GroupIds, int MemberCount);

    /// <summary>本輪精確清理結果及交易外殘留數。</summary>
    private sealed record CleanupOutcome(bool Cleaned, int RoleCount, int GroupCount, int MemberCount, int RemainingRows);

    /// <summary>建立資料前持久化的非秘密恢復意圖。</summary>
    private sealed record LiveRunIntent(string Organization, string F12Code, Guid ChurchId, string Prefix,
        DateTimeOffset StartedAtUtc, int ExpectedRoles, int ExpectedGroups, int ExpectedMembers);

    /// <summary>RowVersion 清理與原前綴零殘留的可追溯回執。</summary>
    private sealed record CleanupReadback(DateTimeOffset CleanedAtUtc, int DeletedRoles, int DeletedGroups,
        int DeletedMembers, int RemainingRows);
}
