/*
檔案整體說明
目的與定位：線 C 以部署測試入口供 G5-2 準備清單讀回固定測試組織的分表筆數。
主要功能與流程：核同一來源兩次已發布結構，對原 53 表清冊及 phase 13 問卷三表逐表建立唯一的正式教會路徑。
聚合只回正式主鍵計數，教會端同時限定產品、教會旗標與測試旗標，不以名稱代碼或啟用狀態作判斷。
完整兩輪計數相同才保留總數。缺正式欄鍵、超過聚合限制、無權限或回應漂移各自保留未核驗狀態。
使用邊界與維護：合成測試不連線。具名 LiveGS2 只借 goodshepherd20 的部署 SDK 及此回合機器鎖，
單次同步讀取後依序歸還 SDK、取消和鎖；不持有業務列、租戶 ID、資料本文、祕密、背景作業或跨回合快取。
未提供間接路徑時不猜測。全組織的筆數不同於單次 F12 清場，不能用本回執授權正式清理或切換。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>此 readback 需要獨立的明確開關，不能被一般 G5 或方案測試啟動。</summary>
public sealed class G52CountReadbackFactAttribute : FactAttribute
{
    /// <summary>缺固定值時案例僅出現在專用實機篩選中，普通方案由 LiveGS2 分類事前排除。</summary>
    public G52CountReadbackFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "G5-2-count-readback")
            Skip = "G5-2 aggregate count readback requires its explicit read-only switch.";
    }
}

/// <summary>固定 53 表清冊及 phase 13 問卷三表中可由已發布結構核證正式教會歸屬的業務列。全程僅取伺服器聚合值。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G5-2")]
[Trait("Kind", "D365Readback")]
public sealed class G52CountReadbackTests
{
    private const string Organization = "goodshepherd20";
    private const string Product = "GoodShepherd2";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Alias = "test_church_rows";
    private static readonly IReadOnlyList<string> Scope = Array.AsReadOnly(new[]
    {
        "account", "list", "new_billingcharge", "new_billingcontact", "new_billingperiod", "new_blockeddate",
        "new_bulletin", "new_calendarday", "new_calendarevent", "new_carelog", "new_caretask", "new_conflictgroup",
        "new_conflictmember", "new_dedication", "new_dedication_booking", "new_disciple_lessons", "new_eventreminder",
        "new_fee", "new_greetinglog", "new_group_present_weekly_report", "new_importjob", "new_leavedetail",
        "new_leaveledger", "new_leaverequest", "new_leavetype", "new_memberdraft", "new_memberinvite", "new_menuset",
        "new_offeringcategory", "new_pastoralnode", "new_paymentattempt", "new_paymentintent", "new_platformquotasnapshot",
        "new_present_record", "new_quotaledger", "new_quotamonth", "new_registration_form", "new_servicehistory",
        "new_servicerole", "new_serviceschedule", "new_serviceslot", "new_serviceteam", "new_serviceteammember",
        "new_slotcandidate", "new_staffprofile", "new_stor_lessons", "new_tenantapplication", "new_tenantsetting",
        "new_survey", "new_surveyanswer", "new_surveyhandraise", "new_venue", "new_venuebooking",
        "new_venueslotlock", "new_verse", "new_workschedule"
    });

    /// <summary>由已發布結構建出的單一資料查詢，不含任何範圍內正式教會 ID。</summary>
    internal sealed record CountQuery(string Entity, string PrimaryId, string Coverage, string? Fetch);

    /// <summary>同輪只傳邏輯表、完成時間、來源狀態及數量。失敗從未投影成零。</summary>
    private sealed record CountResult(string Entity, string Coverage, long? Count, DateTimeOffset ObservedUtc);

    /// <summary>
    /// 需由線 C 先以 CreateNew 取得本次環境鎖。用一個租約取得兩次已發布結構及相向的雙輪聚合，
    /// 確認表範圍及同輪結果一致才寫 totals。case 不使用遷移工具或呼叫任何寫入 SDK 訊息。
    /// </summary>
    [G52CountReadbackFact]
    public void Capture_Exact_TestChurch_Aggregate_Counts()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockRoot = Path.Combine(Path.GetDirectoryName(shared)!, "locks");
        var lockPath = Path.Combine(lockRoot, "test-env-d365.lock");
        SchemaDeploymentCli.EnsureNoLinks(lockPath);
        var started = DateTimeOffset.UtcNow;
        using var lockHandle = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (lockHandle.Length is <= 0 or > 128) throw Rejected();
        using var reader = new StreamReader(lockHandle, new System.Text.UTF8Encoding(false, true), false, 256, leaveOpen: true);
        var lockTime = started.ToOffset(TimeSpan.FromHours(8));
        var now = $"lane=C wp=G5-2 start={lockTime:yyyy-MM-dd HH:mm} purpose=TestChurchAggregateReadback";
        var priorMinute = $"lane=C wp=G5-2 start={lockTime.AddMinutes(-1):yyyy-MM-dd HH:mm} purpose=TestChurchAggregateReadback";
        if (reader.ReadLine() is not { } owner || owner != now && owner != priorMinute || reader.ReadLine() is not null)
            throw Rejected();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var artifacts = Path.Combine(root, "artifacts", "d365", Organization);
        using var organizationLock = OrganizationWriteLock.Acquire(artifacts, TimeSpan.FromSeconds(20), shared, ct);
        var catalog = OrganizationCatalog.Load(root);
        var target = catalog.GetTest(Organization);
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var lease = connector.Connect(Organization);
        ProductionGuard.VerifyServer(lease.Service, target, ct);
        var before = SchemaMetadata.Read(lease.Service, target, ct, retrieveAsIfPublished: false);
        var fingerprint = SchemaFiles.HashValue(before);
        var candidates = BuildQueries(before);
        var rootQuery = candidates.Single(query => query.Entity == "account");
        var rootFirst = Read(lease.Service, rootQuery, ct);
        var rootSecond = Read(lease.Service, rootQuery, ct);
        if (!IsUniqueTestChurch(rootQuery.Entity, rootFirst.Coverage, rootFirst.Count) ||
            !IsUniqueTestChurch(rootQuery.Entity, rootSecond.Coverage, rootSecond.Count))
            throw Rejected();
        var scopedCandidates = candidates.Where(query => query.Entity != "account").ToArray();
        var first = scopedCandidates.Select(query => Read(lease.Service, query, ct)).ToArray();
        var confirmed = scopedCandidates.Reverse().Select(query => Read(lease.Service, query, ct))
            .ToDictionary(row => row.Entity, StringComparer.Ordinal);
        var after = SchemaMetadata.Read(lease.Service, target, ct, retrieveAsIfPublished: false);
        if (SchemaFiles.HashValue(after) != fingerprint) throw Rejected();
        var results = new[] { rootSecond }.Concat(first.Select(row =>
        {
            var second = confirmed[row.Entity];
            return row.Count == second.Count && row.Coverage == second.Coverage
                ? second
                : second with { Count = null, Coverage = "changed-between-passes" };
        })).ToArray();
        ct.ThrowIfCancellationRequested();
        var destination = DeploymentCli.CreateOperationDirectory(artifacts);
        _ = SchemaFiles.WriteNew(destination, "g52-test-church-counts.json", new
        {
            Organization, OrganizationId, StartedUtc = started, CompletedUtc = DateTimeOffset.UtcNow,
            MetadataFingerprint = fingerprint, PublishedOnly = true, StableAcrossTwoPasses = true,
            StateFilter = false, Rows = results
        });
    }

    /// <summary>
    /// 路徑僅限原清冊的明確單目標正式 Lookup。場地時格依線 A 原單經原約借列連入教會；
    /// account、教會直連及有一段經核定的間接關聯之外都留下原因及空值，不猜業務歸屬。
    /// </summary>
    internal static IReadOnlyList<CountQuery> BuildQueries(SchemaSnapshot snapshot)
    {
        if (snapshot.Organization != Organization || snapshot.OrganizationId != OrganizationId) throw Rejected();
        var tables = snapshot.Entities.ToDictionary(row => row.LogicalName, StringComparer.Ordinal);
        if (!tables.TryGetValue("account", out var account) || !HasPrimary(account) ||
            !HasField(account, "new_istenant", "choice", field => field.Options.Contains(100000001)) ||
            !HasField(account, "new_istesttenant", "choice", field => field.Options.Contains(100000001)) ||
            !HasField(account, "new_product", "string", field => field.MaxLength >= Product.Length))
            throw Rejected();
        return Scope.Select(name =>
        {
            if (!tables.TryGetValue(name, out var table)) return new CountQuery(name, "", "unpublished", null);
            if (!HasPrimary(table)) return new CountQuery(name, "", "primary-key-unverified", null);
            if (name == account.LogicalName) return Create(table, "test-church-root", TenantFilter());
            if (name == "new_survey" && Lookup(table, "new_tenantid", "account"))
                return Create(table, "direct-published-tenant-lookup", Join(account, "new_tenantid", TenantFilter(), "survey_tenant"));
            if (name == "new_surveyanswer")
            {
                if (tables.TryGetValue("new_survey", out var answerSurvey) && HasPrimary(answerSurvey) &&
                    Lookup(table, "new_surveyid", answerSurvey.LogicalName) && Lookup(answerSurvey, "new_tenantid", "account"))
                    return Create(table, "via-original-survey", Join(answerSurvey, "new_surveyid",
                        Join(account, "new_tenantid", TenantFilter(), "survey_tenant"), "original_survey"));
                return new CountQuery(name, table.PrimaryId, "ownership-unverified", null);
            }
            if (name == "new_surveyhandraise")
            {
                if (tables.TryGetValue("new_survey", out var handraiseSurvey) && HasPrimary(handraiseSurvey) &&
                    Lookup(table, "new_tenantid", "account") && Lookup(table, "new_surveyid", handraiseSurvey.LogicalName) &&
                    Lookup(handraiseSurvey, "new_tenantid", "account"))
                    return CreateWithLinks(table, "direct-and-original-survey-tenant",
                        Join(account, "new_tenantid", TenantFilter(), "tenant_direct"),
                        Join(handraiseSurvey, "new_surveyid",
                            Join(account, "new_tenantid", TenantFilter(), "survey_tenant"), "original_survey"));
                return new CountQuery(name, table.PrimaryId, "ownership-unverified", null);
            }
            if (name == "new_venueslotlock" && tables.TryGetValue("new_venuebooking", out var booking) &&
                HasPrimary(booking) && Lookup(table, "new_bookingid", booking.LogicalName) && Lookup(booking, "new_tenantid", "account"))
                return Create(table, "via-original-booking", Join(booking, "new_bookingid", Join(account, "new_tenantid", TenantFilter())));
            if (Lookup(table, "new_tenantid", "account"))
                return Create(table, "direct-published-tenant-lookup", Join(account, "new_tenantid", TenantFilter()));
            return new CountQuery(name, table.PrimaryId, "ownership-unverified", null);
        }).ToArray();
    }

    /// <summary>主鍵必須是正式同表識別；不可把顯示名稱或外鍵當成業務計數鍵。</summary>
    private static bool HasPrimary(SchemaEntityState table) => table.Id != Guid.Empty && table.PrimaryId == table.LogicalName + "id" &&
        HasField(table, table.PrimaryId, "Uniqueidentifier", field => field.Targets.Count == 0);

    /// <summary>已發布正式型別及目前正式欄 ID 均必須吻合。</summary>
    private static bool HasField(SchemaEntityState table, string name, string type, Func<SchemaFieldState, bool> check) =>
        table.Fields.SingleOrDefault(field => field.LogicalName == name) is { } field && field.Id != Guid.Empty &&
            field.Type == type && check(field);

    /// <summary>多型欄不取得推定教會歸屬，即使其中包含 account。</summary>
    private static bool Lookup(SchemaEntityState entity, string field, string target) =>
        HasField(entity, field, "lookup", value => value.Targets is [var actual] && actual == target);

    /// <summary>固定測試旗標同時成立，並刻意不排除停用、取消或過期的資料。</summary>
    private static XElement TenantFilter() => new("filter", new XAttribute("type", "and"),
        Condition("new_istenant", "100000001"), Condition("new_istesttenant", "100000001"), Condition("new_product", Product));

    /// <summary>封閉核定欄值在伺服器精確比較。</summary>
    private static XElement Condition(string field, string value) => new("condition", new XAttribute("attribute", field),
        new XAttribute("operator", "eq"), new XAttribute("value", value));

    /// <summary>每段由子查閱到唯一父正式主鍵，聚合時不擴張一對多資料。</summary>
    private static XElement Join(SchemaEntityState target, string fromSource, XElement contents) =>
        new("link-entity", new XAttribute("name", target.LogicalName), new XAttribute("from", target.PrimaryId),
            new XAttribute("to", fromSource), new XAttribute("link-type", "inner"), contents);

    /// <summary>重複連結同一表時提供固定別名，避免查詢形狀含糊或把兩個教會路徑合併。</summary>
    private static XElement Join(SchemaEntityState target, string fromSource, XElement contents, string alias) =>
        new("link-entity", new XAttribute("name", target.LogicalName), new XAttribute("from", target.PrimaryId),
            new XAttribute("to", fromSource), new XAttribute("link-type", "inner"), new XAttribute("alias", alias), contents);

    /// <summary>只有固定組織內恰有一筆符合全部測試教會旗標的 Account 才可查詢子表。</summary>
    internal static bool IsUniqueTestChurch(string entity, string coverage, long? count) =>
        entity == "account" && coverage == "test-church-root" && count == 1;

    /// <summary>僅要求計數 alias。沒有查 worker/process、業務欄內容、教會名稱或正式記錄 ID。</summary>
    private static CountQuery Create(SchemaEntityState table, string coverage, XElement condition)
    {
        var query = new XElement("fetch", new XAttribute("aggregate", "true"), new XElement("entity",
            new XAttribute("name", table.LogicalName), new XElement("attribute", new XAttribute("name", table.PrimaryId),
                new XAttribute("alias", Alias), new XAttribute("aggregate", "count")), condition));
        return new(table.LogicalName, table.PrimaryId, coverage, query.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>將各條單一 Lookup 路徑作為根實體的平行連結，讓伺服器同時驗證兩個教會歸屬。</summary>
    private static CountQuery CreateWithLinks(SchemaEntityState table, string coverage, params XElement[] links)
    {
        var query = new XElement("fetch", new XAttribute("aggregate", "true"), new XElement("entity",
            new XAttribute("name", table.LogicalName), new XElement("attribute", new XAttribute("name", table.PrimaryId),
                new XAttribute("alias", Alias), new XAttribute("aggregate", "count")), links));
        return new(table.LogicalName, table.PrimaryId, coverage, query.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>只能把 SDK 明確回傳的完整一筆數量公布。已知聚合上限或實體權限故障保留未核驗。</summary>
    private static CountResult Read(IOrganizationService service, CountQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (query.Fetch is null) return new(query.Entity, query.Coverage, null, DateTimeOffset.UtcNow);
        EntityCollection page;
        try { page = service.RetrieveMultiple(new FetchExpression(query.Fetch)); }
        catch (FaultException<OrganizationServiceFault> error) when (error.Detail?.ErrorCode is
            unchecked((int)0x8004E023) or unchecked((int)0x80040220))
        {
            ct.ThrowIfCancellationRequested();
            return new(query.Entity, "aggregate-unavailable", null, DateTimeOffset.UtcNow);
        }
        ct.ThrowIfCancellationRequested();
        var count = Decode(countPage: page, query.Entity, query.PrimaryId);
        return new(query.Entity, count.HasValue ? query.Coverage : "aggregate-response-incomplete", count, DateTimeOffset.UtcNow);
    }

    /// <summary>伺服器聚合的唯一非負整數，截斷、額外識別、換欄及非數值皆保持未核驗。</summary>
    internal static long? Decode(EntityCollection countPage, string entity, string primary)
    {
        if (countPage is not { MoreRecords: false, TotalRecordCountLimitExceeded: false, Entities.Count: 1 } ||
            !string.IsNullOrEmpty(countPage.PagingCookie) || !string.IsNullOrEmpty(countPage.EntityName) && countPage.EntityName != entity)
            return null;
        var row = countPage.Entities[0];
        if (row is null || row.Id != Guid.Empty || row.Attributes.Count != 1 || row.RelatedEntities.Count != 0 || row.KeyAttributes.Count != 0 ||
            !string.IsNullOrEmpty(row.LogicalName) && row.LogicalName != entity ||
            !row.Attributes.TryGetValue(Alias, out var raw) || raw is not AliasedValue value ||
            value.EntityLogicalName != entity || value.AttributeLogicalName != primary)
            return null;
        return value.Value switch { int count when count >= 0 => count, long count when count >= 0 => count, _ => null };
    }

    /// <summary>只交不含資料列、查閱內容或憑證的固定失敗。</summary>
    private static InvalidDataException Rejected() => new("G5-2 test-church count scope or stability could not be verified.");
}
