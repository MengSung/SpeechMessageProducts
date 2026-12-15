/*
檔案整體說明
目的與定位：驗收 G4-4 正式儀表板快照資料端，隸屬 GoodShepherd2 Web.Tests Dashboard 測試模組。
主要功能與流程：依線 C 受限 Host 設定提供的平台測試 Account 與 DataBindingId，先經正式 D365DashboardDataAuthority 驗證 goodshepherd20 Published 結構與唯一鍵，再確認平台帳戶沒有既有快照，接著建立一筆合成快照、按唯一鍵讀回完整值，最後只以本測例建立的列識別與 RowVersion 條件精確刪除。
呼叫端與輸入輸出：由 Invoke-Gs2ProjectTest.ps1 以 LiveGS2／G4-4-D365 選取；Dataverse 連線來自既有測試組態，平台識別只由本次測試程序環境變數接收，不輸出到 TRX 或一般日誌。受限回執只寫組織、表名、結果數量與清理結果。
使用邊界與維護：只連 goodshepherd20，操作線 C 明確建立的平台測試 Account；不使用 g201 教會 Account，不讀寫既有快照，不呼叫 F4、F5、LINE、銀行或其他外部服務。若 Active key 已有任何資料、Published shape 不符或設定缺漏，寫入前拒絕。操作輸入只來自本次測試程序組態，證據不保存 Account／Binding GUID。
失敗與驗證方式：正式 adapter 寫入或讀回失敗後仍以唯一鍵搜尋；只有唯一列的綁定、世代、時間及兩個數值全部符合本案例候選且具有 RowVersion 才允許刪除。異值、重複列或版本衝突時保留資料並讓案例失敗。SDK 租約、組態、DI 容器及安全入口鎖均由本測例或安全入口依序釋放。
隔離與資源生命週期：每個案例有獨立期限、唯一時間／數值標記及獨立證據目錄；不保存 SDK 連線、組織識別或組態於靜態狀態。清理使用獨立有限逾時，並在 Dispose 前驗證零殘留。
*/
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Dashboard;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Dashboard;

/// <summary>
/// 驗證 G4-4 正式 D365 快照 adapter 在核定測試平台範圍內能建立、讀回及精確清理自有資料列。
/// 測例不呼叫來源 Action、排程、F4、F5 或外部服務；Published 閘門與唯一鍵由正式 adapter 實際執行。
/// 另以離線案例鎖定尚未執行寫入時不可宣稱清理成功或殘留為零的回執語意。
/// </summary>
public sealed class DashboardSnapshotLiveTests(ITestOutputHelper output)
{
    private const string Product = "GoodShepherd2";
    private const string Organization = "goodshepherd20";
    private const string EntityName = "new_gs2operationssnapshot";
    private const string PlatformAccountEnvironmentKey = "GS2_G4_4_PLATFORM_ACCOUNT_ID";
    private const string DataBindingEnvironmentKey = "GS2_G4_4_DATA_BINDING_ID";
    private const string Sql = "Data Source=tcp:D365APP01,1433;Initial Catalog=GoodShepherd2Platform;Integrated Security=True;Encrypt=Strict";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly ColumnSet SnapshotColumns = new(
        "new_name", "new_platformaccountid", "new_databindingid", "new_generation", "new_capturedon",
        "new_availableslots", "new_remainingquota", "versionnumber");

    /// <summary>
    /// 驗證 D365 查詢在發布前失敗時，受限回執將清理結果與殘留數量保留為未知。
    /// 此離線測例注入「未嘗試寫入」狀態，檢查 JSON 欄位仍明確標示沒有清理；暫存目錄由測例建立並於 finally 移除。
    /// </summary>
    [Fact]
    public void DashboardSnapshotReceipt_DoesNotClaimCleanupWhenWriteWasNotAttempted()
    {
        var directory = Path.Combine(Path.GetTempPath(), "gs2-g44-receipt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            WriteReceipt(directory, attempted: false, published: false, readback: false, cleanup: null, remainingRows: null);
            using var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "receipt.json")));
            var root = receipt.RootElement;

            Assert.False(root.GetProperty("createAttempted").GetBoolean());
            Assert.False(root.GetProperty("cleanupAttempted").GetBoolean());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("preciseCleanupPassed").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("remainingRows").ValueKind);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// 以正式 adapter 在 goodshepherd20 建立單一快照，讀回所有欄值後，以唯一鍵及 RowVersion 精確刪除。
    /// 前置若已有任何平台快照即停止，以免本測例更新或清除既有資料；清理故障則保留證據並使測例失敗。
    /// </summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G4-4-D365")]
    public async Task DashboardSnapshot_PublishesReadsAndPreciselyCleansOwnRow()
    {
        var platformAccountId = ReadRequiredGuid(PlatformAccountEnvironmentKey);
        var dataBindingId = ReadRequiredGuid(DataBindingEnvironmentKey);
        using var sharedLock = G1ApplicationLiveLock.OpenD365("G4-4-D365");

        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection()
            .AddToolUtility(configuration, Product)
            .BuildServiceProvider();
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        using var operationDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var operationToken = operationDeadline.Token;

        var schedule = new SchedulingOptions(Product, OrganizationId, Sql);
        var binding = new DashboardDataBinding(platformAccountId, dataBindingId);
        var scope = new DashboardScope(Product, OrganizationId, platformAccountId);
        var authority = new D365DashboardDataAuthority(manager, schedule, binding);
        var capturedAt = TruncateToMinute(DateTimeOffset.UtcNow);
        var availableSlots = Random.Shared.Next(1, 10_000);
        var remainingQuota = Random.Shared.Next(10_000, 100_000);
        var candidate = new DashboardSnapshot(scope, dataBindingId, 1, capturedAt, availableSlots, remainingQuota);
        var evidenceDirectory = CreateEvidenceDirectory();
        var publishAttempted = false;
        var publishReturned = false;
        var readbackMatched = false;
        bool? cleanupPassed = null;
        int? remainingRows = null;
        Exception? operationFailure = null;

        try
        {
            var initial = await authority.ReadLatestAsync(scope, operationToken);
            Assert.Null(initial);
            var existing = ReadRows(manager, platformAccountId, operationToken);
            Assert.Empty(existing);

            // 世代固定為 1。任何並行的正式來源若已先建立較新世代，adapter 會拒絕降版；同世代異值亦會拒絕。
            publishAttempted = true;
            await authority.PublishAsync(candidate, operationToken);
            publishReturned = true;

            var readback = await authority.ReadLatestAsync(scope, operationToken);
            Assert.NotNull(readback);
            Assert.Equal(scope, readback.Scope);
            Assert.Equal(dataBindingId, readback.CurrentDataBindingId);
            Assert.Equal(candidate, readback.Snapshot);
            readbackMatched = true;
            output.WriteLine("G4-4 正式快照 adapter 已建立並完整讀回一筆核定平台測試資料列。");
        }
        catch (Exception exception)
        {
            operationFailure = exception;
            output.WriteLine("G4-4 LiveGS2 執行失敗，保留原始例外供 TRX 診斷，型別=" + exception.GetType().Name);
        }
        finally
        {
            if (publishAttempted)
            {
                try
                {
                    using var cleanupDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    cleanupPassed = CleanupExactCandidate(manager, candidate, cleanupDeadline.Token);
                    if (cleanupPassed.Value)
                        remainingRows = 0;
                }
                catch (Exception cleanupException)
                {
                    cleanupPassed = false;
                    output.WriteLine("G4-4 精確清理失敗，資料保留供稽核，型別=" + cleanupException.GetType().Name);
                }
            }

            WriteReceipt(evidenceDirectory, publishAttempted, publishReturned, readbackMatched, cleanupPassed, remainingRows);
        }

        if (operationFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operationFailure).Throw();

        Assert.True(publishReturned, "正式 adapter 未確認快照寫入完成。");
        Assert.True(readbackMatched, "正式 adapter 快照提交後未能讀回完全相同的資料。");
        Assert.True(cleanupPassed == true, "未能以本案例原鍵與 RowVersion 精確清理，或清理後仍有資料殘留。");
        output.WriteLine("G4-4 LiveGS2 完成：建立=1、完整讀回=1、精確清理=1、殘留=0。");
    }

    /// <summary>只接受安全入口從線 C 受限 Host 設定傳入的標準非空 GUID；錯誤訊息不回顯設定內容。</summary>
    private static Guid ReadRequiredGuid(string key)
    {
        var value = Environment.GetEnvironmentVariable(key);
        if (!Guid.TryParseExact(value, "D", out var id) || id == Guid.Empty ||
            !string.Equals(value, id.ToString("D"), StringComparison.Ordinal))
            throw new InvalidOperationException("G4-4 核定平台測試設定缺少有效識別，設定鍵=" + key);
        return id;
    }

    /// <summary>在精確分鐘邊界建立 UserLocal 時間，避免 Dataverse 日期時間精度截斷造成非預期讀回差異。</summary>
    private static DateTimeOffset TruncateToMinute(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, TimeSpan.Zero);

    /// <summary>以平台 Active key 封頂讀取，並逐項核對列完全等於本案例候選後才允許條件式刪除。</summary>
    private static bool CleanupExactCandidate(
        IDataverseConnectionManager manager,
        DashboardSnapshot candidate,
        CancellationToken cancellationToken)
    {
        var before = ReadRows(manager, candidate.Scope.PlatformAccountId, cancellationToken);
        if (before.Count == 0)
            return true;
        if (before.Count != 1 || !MatchesCandidate(before[0], candidate) ||
            string.IsNullOrWhiteSpace(before[0].RowVersion))
            return false;

        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference(EntityName, before[0].Id) { RowVersion = before[0].RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }, cancellationToken);

        return ReadRows(manager, candidate.Scope.PlatformAccountId, cancellationToken).Count == 0;
    }

    /// <summary>讀取 Active key 的最多兩列；重複鍵或版本讀回異常一律由呼叫端拒絕清理。</summary>
    private static List<Entity> ReadRows(
        IDataverseConnectionManager manager,
        Guid platformAccountId,
        CancellationToken cancellationToken) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, OrganizationId, service =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new QueryExpression(EntityName)
            {
                ColumnSet = SnapshotColumns,
                TopCount = 2
            };
            query.Criteria.AddCondition("new_platformaccountid", ConditionOperator.Equal, platformAccountId);
            return service.RetrieveMultiple(query).Entities.Take(2).ToList();
        }, cancellationToken);

    /// <summary>逐欄比較平台關聯、資料綁定、世代、時間及數值，不以顯示名稱或測試操作鍵替代列身分。</summary>
    private static bool MatchesCandidate(Entity row, DashboardSnapshot candidate)
    {
        var actualTime = row.GetAttributeValue<DateTime>("new_capturedon");
        var actualCapturedAt = actualTime == default
            ? default
            : new DateTimeOffset(DateTime.SpecifyKind(actualTime, DateTimeKind.Utc));
        var expectedName = $"{candidate.Scope.PlatformAccountId:N}-{candidate.Generation:D19}";
        return row.Id != Guid.Empty &&
            row.GetAttributeValue<EntityReference>("new_platformaccountid") is { LogicalName: "account" } account &&
            account.Id == candidate.Scope.PlatformAccountId &&
            string.Equals(row.GetAttributeValue<string>("new_databindingid"), candidate.DataBindingId.ToString("D"), StringComparison.Ordinal) &&
            string.Equals(row.GetAttributeValue<string>("new_generation"), candidate.Generation.ToString("D19", CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
            actualCapturedAt == candidate.CapturedAtUtc &&
            string.Equals(row.GetAttributeValue<string>("new_name"), expectedName, StringComparison.Ordinal) &&
            string.Equals(row.GetAttributeValue<string>("new_availableslots"), candidate.AvailableSlots.ToString("D19", CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
            string.Equals(row.GetAttributeValue<string>("new_remainingquota"), candidate.RemainingMessageQuota.ToString("D19", CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>在受限 ProgramData 證據目錄保存不含平台 GUID 或 Host 設定的結果摘要。</summary>
    private static string CreateEvidenceDirectory()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G4-4");
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("G4-4 證據目錄不可為連結路徑。");
        var directory = Path.Combine(root, DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>即使主要操作失敗也保存建立、讀回與清理狀態；不寫入帳戶識別、綁定識別或連線資料。</summary>
    private static void WriteReceipt(
        string directory,
        bool attempted,
        bool published,
        bool readback,
        bool? cleanup,
        int? remainingRows)
    {
        var receipt = new
        {
            package = "G4-4",
            organization = Organization,
            entity = EntityName,
            createAttempted = attempted,
            publishReturned = published,
            completeReadbackMatched = readback,
            cleanupAttempted = attempted,
            preciseCleanupPassed = cleanup,
            remainingRows,
            externalCalls = 0
        };
        File.WriteAllText(Path.Combine(directory, "receipt.json"), JsonSerializer.Serialize(receipt), new System.Text.UTF8Encoding(false));
    }
}
