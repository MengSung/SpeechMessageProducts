/*
檔案整體說明
目的與定位：提供 M2 與 L2 測試教會代碼的部署唯讀預檢。只確認當下已發布欄鍵與現有代碼碰撞。
主要流程：固定 goodshepherd20 正式身分，以兩次聚合盤點 g001–g049 與 g050–g069。收據只保存
總筆數、歷史覆蓋狀態與結構指紋；不查帳戶名稱或主鍵，不選碼，不建立教會。
信任邊界與生命週期：僅明確具名實機開關可進入。借用當輪測試環境鎖、組織鎖與單次 SDK 租約；
同步呼叫完成後反序釋放，取消、讀取不全或環境改變即拒絕，不留下成功證據。
測試：合成唯讀契約確認所有精確代碼、無產品或生命狀態篩選，並區分現況與歷史證據。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>唯讀測試需要獨立選項，與舊 F12 或全方案測試開關分開。</summary>
public sealed class M2CodeOccupancyFactAttribute : FactAttribute
{
    /// <summary>只有指定的受限預檢執行，保持一般 LiveGS2 與離線測試的原分工。</summary>
    public M2CodeOccupancyFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GS2_D365_READBACK") != "M2-code-occupancy")
            Skip = "M2 code occupancy requires its specific readback switch.";
    }
}

/// <summary>M2 和 L2 唯讀資料前置。歷史未知時以需要另外核對的明確狀態記錄。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "M2")]
public sealed class M2CodeOccupancyTests
{
    private const string Organization = "goodshepherd20";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>核對當輪兩段代碼、已發布欄鍵與正式保留表出現狀態，僅供原 03 §6 和 L2 預檢。</summary>
    [M2CodeOccupancyFact]
    public void Read_M2_And_L2_Code_Occupancy_Without_Selecting_Codes()
    {
        var started = DateTimeOffset.UtcNow;
        var root = DeploymentCli.FindRepositoryRoot();
        var shared = DeploymentCli.GetSharedOrganizationLockDirectory();
        var lockPath = Path.Combine(Path.GetDirectoryName(shared)!, "locks", "test-env-d365.lock");
        SchemaDeploymentCli.EnsureNoLinks(lockPath);
        using var lockHandle = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (lockHandle.Length is <= 0 or > 128) throw Rejected();
        using var reader = new StreamReader(lockHandle, new System.Text.UTF8Encoding(false, true), false, 256, leaveOpen: true);
        var localStart = started.ToOffset(TimeSpan.FromHours(8));
        if (reader.ReadLine() is not { } owner ||
            owner != LockOwner(localStart) && owner != LockOwner(localStart.AddMinutes(-1)) || reader.ReadLine() is not null)
            throw Rejected();

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = deadline.Token;
        var artifacts = Path.Combine(root, "artifacts", "d365", Organization);
        using var organizationLock = OrganizationWriteLock.Acquire(artifacts, TimeSpan.FromSeconds(20), shared, ct);
        var target = OrganizationCatalog.Load(root).GetTest(Organization);
        var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
        using var configurationOwner = (IDisposable)configuration;
        var connector = new UserSecretsOrganizationConnector(configuration);
        using var lease = connector.Connect(Organization);
        ProductionGuard.VerifyServer(lease.Service, target, ct);
        var before = SchemaMetadata.Read(lease.Service, target, ct, retrieveAsIfPublished: false);
        var key = RequireAccountCodeKey(before);
        var fingerprint = SchemaFiles.HashValue(before);
        var m2 = Read(lease.Service, isM2: true, ct);
        var l2 = Read(lease.Service, isM2: false, ct);
        if (l2 != Read(lease.Service, isM2: false, ct) || m2 != Read(lease.Service, isM2: true, ct)) throw Rejected();
        var after = SchemaMetadata.Read(lease.Service, target, ct, retrieveAsIfPublished: false);
        if (SchemaFiles.HashValue(after) != fingerprint) throw Rejected();
        ct.ThrowIfCancellationRequested();
        var destination = DeploymentCli.CreateOperationDirectory(artifacts);
        _ = SchemaFiles.WriteNew(destination, "m2-code-occupancy.json", new
        {
            Organization, OrganizationId, StartedUtc = started, CompletedUtc = DateTimeOffset.UtcNow,
            PublishedFingerprint = fingerprint, AccountCodeKey = key, Passes = 2,
            M2CurrentAccountCount = m2, L2CurrentAccountCount = l2, HistoryCoverage = "unverified",
            SelectedCodes = Array.Empty<string>(),
            ReservationTablePublished = after.Entities.Any(entity => entity.LogicalName == "new_f12reservation"),
            ClockAuthorityTablePublished = after.Entities.Any(entity => entity.LogicalName == "new_f12clockauthority")
        });
    }

    /// <summary>核驗正式中的固定 account 代碼唯一鍵與型別才容許讀取碰撞計數。</summary>
    internal static Guid RequireAccountCodeKey(SchemaSnapshot snapshot)
    {
        var account = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == "account");
        if (snapshot.Organization != Organization || snapshot.OrganizationId != OrganizationId ||
            account is not { PrimaryId: "accountid" } || account.Id == Guid.Empty ||
            !account.Fields.Any(field => field.LogicalName == "new_tenantcode" && field.Type == "string" &&
                field.MaxLength >= 4 && field.Id != Guid.Empty) ||
            account.Keys.SingleOrDefault(key => key.LogicalName == "new_ak_tenant") is not
                { Status: "Active", Attributes: ["new_tenantcode"] } codeKey || codeKey.Id == Guid.Empty)
            throw Rejected();
        return codeKey.Id;
    }

    /// <summary>查詢所有狀態與產品的現有代碼碰撞，精確列舉核定範圍，不使用字首或大小比較猜測。</summary>
    internal static string BuildFetch(bool isM2)
    {
        var codes = Enumerable.Range(isM2 ? 1 : 50, isM2 ? 49 : 20)
            .Select(value => new XElement("value", "g" + value.ToString("D3", CultureInfo.InvariantCulture)));
        return new XElement("fetch", new XAttribute("aggregate", "true"), new XElement("entity", new XAttribute("name", "account"),
            new XElement("attribute", new XAttribute("name", "accountid"), new XAttribute("alias", "test_church_rows"),
                new XAttribute("aggregate", "count")), new XElement("filter", new XAttribute("type", "and"),
                new XElement("condition", new XAttribute("attribute", "new_tenantcode"), new XAttribute("operator", "in"), codes))))
            .ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>沿部署專案的既有伺服器聚合契約檢查總筆數，拒絕把缺失或額外欄位視為零。</summary>
    private static long Read(IOrganizationService service, bool isM2, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var page = service.RetrieveMultiple(new FetchExpression(BuildFetch(isM2)));
        ct.ThrowIfCancellationRequested();
        return G52CountReadbackTests.Decode(page, "account", "accountid") ?? throw Rejected();
    }

    /// <summary>唯一受限的線 C 預檢窗口，使用原約定的台北時間與鎖格式。</summary>
    private static string LockOwner(DateTimeOffset localTime) =>
        $"lane=C wp=M2 start={localTime:yyyy-MM-dd HH:mm} purpose=M2CodeOccupancy";

    /// <summary>固定錯誤不揭露原帳戶或任何資料欄值。</summary>
    private static InvalidDataException Rejected() => new("Current rehearsal code occupancy is unverified.");
}
