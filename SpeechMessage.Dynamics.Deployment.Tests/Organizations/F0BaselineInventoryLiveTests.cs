/*
檔案整體說明
目的與定位：F0 的實機守門驗三個授權測試組織的連線與好牧人測試複本的唯讀盤點。
主要功能與流程：以正式組織清冊及部署 User Secrets 建立當案獨占的 SDK 租約，先讀伺服器名稱與正式 ID，再由既有
ClonedOrganizationInventory 讀取已發布的中繼資料、核定管理清冊及聚合筆數。只將表數與取得聚合的表數寫入測試證據。
使用邊界與維護：只接受程式固定的三個測試組織。持線 A 的 D365 鎖才選取 Live3P／F0，不連產品組織、不查業務列內容，
不呼叫 LINE 或金流。數量只反映該登入身分與當次伺服器的可見範圍，與先前盤點筆數不必相同。
擁有權與生命週期：每案獨占組態、租約、三分鐘取消來源與例外診斷。共用部署 connector 的同步 SDK 傳輸單次上限為兩分鐘，請求返回後再
檢查取消並釋放租約。未使用跨案例 client、快取或背景工作，結束後只保留既有外部證據目錄的測試輸出與失敗診斷。
失敗與驗證：真實測試環境無合成替身。組織不符、無法讀回必驗表的非負聚合、重複表或 SDK 失敗均拒絕，
無跳過。真正例外交共用入口且關閉 LINE，測試宿主只收到固定階段與型別，避免回顯伺服器訊息或欄值。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Organizations;
using SpeechMessage.Dynamics.Deployment.Schema;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Organizations;

/// <summary>驗證 F0 三組織連線與好牧人複本盤點，測試發現階段無檔案、連線或設定副作用。</summary>
[Trait("Category", "Live3P")]
[Trait("WP", "F0")]
public sealed class F0BaselineInventoryLiveTests
{
    private readonly ITestOutputHelper output;

    /// <summary>借用當前案例的測試輸出，只發布核定組織名稱及純值的驗收計數。</summary>
    public F0BaselineInventoryLiveTests(ITestOutputHelper output) => this.output = output;

    /// <summary>
    /// 固定組織須讀回原核身 ID；好牧人另外核對四種必驗業務表及盤點完整性。
    /// 若核身或聚合不符，不產出成功摘要，也不連其他組織補結果。
    /// </summary>
    /// <param name="organization">正式測試清冊中的固定名稱。</param>
    /// <param name="expectedId">由正式部署驗收獨立確認過的測試組織 GUID。</param>
    [Theory]
    [InlineData("goodshepherd20", "ec4d281b-bbe7-f111-8cce-00155d007916")]
    [InlineData("construction", "9fec0fec-d8e7-f111-8cce-00155d007916")]
    [InlineData("association", "8b55234c-f7e7-f111-8cce-00155d007916")]
    public async Task VerifiedTestOrganization_AndApprovedCloneInventory(string organization, string expectedId)
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var logs = Path.Combine(common, "evidence", "F0-inventory-live", Guid.NewGuid().ToString("N"), "Logs");
        await using var diagnostics = new ExceptionDiagnostics(logs,
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        var stage = "d365-lock";
        try
        {
            using var lockOwner = OpenOwnedResourceLock(Path.Combine(common, "locks"));
            stage = "connect";
            var catalog = OrganizationCatalog.LoadDefault();
            var definition = catalog.GetTest(organization);
            var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            using var configurationOwner = (IDisposable)configuration;
            var connector = new UserSecretsOrganizationConnector(configuration);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var token = deadline.Token;
            token.ThrowIfCancellationRequested();
            using var lease = connector.Connect(definition.Name);

            stage = "identity";
            var id = Guid.Parse(expectedId);
            token.ThrowIfCancellationRequested();
            var response = Assert.IsType<RetrieveCurrentOrganizationResponse>(
                lease.Service.Execute(new RetrieveCurrentOrganizationRequest()));
            token.ThrowIfCancellationRequested();
            Assert.Equal(definition.Name, response.Detail?.UniqueName);
            Assert.Equal(id, response.Detail?.OrganizationId);

            if (definition.Name != "goodshepherd20")
            {
                output.WriteLine(organization + " identity verified");
                return;
            }

            stage = "clone-inventory";
            var inventory = ClonedOrganizationInventory.Read(lease.Service, token);
            Assert.Equal(id, inventory.OrganizationId);
            Assert.Equal(inventory.Tables.Count, inventory.Tables.Select(table => table.LogicalName).Distinct(StringComparer.Ordinal).Count());
            foreach (var name in new[] { "contact", "new_present_record", "new_dedication_booking", "annotation" })
            {
                var table = Assert.Single(inventory.Tables, candidate => candidate.LogicalName == name);
                Assert.True(table.Exists && table.RecordCount is >= 0 && table.PrimaryIdAttribute is not null);
            }
            token.ThrowIfCancellationRequested();
            var aggregateCount = inventory.Tables.Count(table => table.RecordCount.HasValue);
            output.WriteLine(FormattableString.Invariant($"{organization} identity verified; summaries={inventory.Tables.Count}; aggregates={aggregateCount}; required=4/4"));
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "F0BaselineInventoryLiveTests." + stage, notify: false);
            throw new InvalidOperationException("F0 Live3P failed at " + stage + " (" +
                exception.GetType().Name + "); sensitive details suppressed.");
        }
    }

    /// <summary>持有本次線 A／F0 的既有鎖直到 SDK 歸還，拒絕仍在過渡的舊鎖、別線、連結及不完整憑據。</summary>
    /// <param name="directory">ProgramData 的正式資源鎖目錄。</param>
    /// <returns>由呼叫端釋放的唯讀 handle。驗證失敗由本方法立即釋放。</returns>
    private static FileStream OpenOwnedResourceLock(string directory)
    {
        var path = Path.Combine(directory, "test-env-d365.lock");
        var legacy = Path.Combine(directory, "test-env.lock");
        SchemaDeploymentCli.EnsureNoLinks(path);
        if (File.Exists(legacy) || Directory.Exists(legacy))
            throw new InvalidDataException("F0 requires the dedicated D365 resource lock.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is < 1 or > 1024)
                throw new InvalidDataException("F0 lock receipt has an invalid size.");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, leaveOpen: true);
            var parts = reader.ReadToEnd().Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || parts[0] != "lane=A" || parts[1] != "wp=F0" ||
                !parts[2].StartsWith("start=", StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(parts[2][6..], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidDataException("F0 lock receipt does not match this operation.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
