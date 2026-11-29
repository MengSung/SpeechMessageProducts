/*
檔案整體說明
目的與定位：FS 平台 UI 匯出在本機封裝驗證失敗後的唯讀原始證據入口，不修改正式封裝器、
不發布或匯入方案，也不能用診斷成功代替 FS 驗收或新增寫入額度。
主要流程：離線案例先保護有界原始 byte[] 的 CreateNew／flush／SHA 收據、取消及碰撞；
明確 Live3P／FSUiArchiveDiagnostics 案例才從既有 User Secrets 取得固定 goodshepherd20，
ProductionGuard 驗身分後只執行 ExportSolution，保存唯一 repo 外 ZIP，再觀察原 Prepare 結果。
信任邊界：原始 ZIP 只包含 SDK 方案匯出的中繼資料，不含業務列；仍作私有證據，不印 XML、
金鑰、Channel userId 或 SDK message。報告只含大小、SHA、固定型別與能否解析，授權旗標固定 false。
資源生命週期：每案一個 client 租約、有限16MiB原始陣列、檔案及有界診斷 owner；同步傳輸回來
才 Dispose，SDK逾時兩分鐘、案例CTS三分鐘，沒有背景工作／共享可變集合或跨組織憑證。
本機寫入用 CreateNew 防覆寫並 Flush(true)，失敗保留本次部分證據供追查；離線暫存目錄由
各案例 finally 清理。Live失敗交同一共用本機診斷、明確停用LINE，排空後只拋安全摘要。
驗證限制：拒絕其他線持D365鎖時驗收，組織鎖只維持讀一致性；不藉未通過的ZIP進入Import。
另有獨立 FSFormConversionDiagnostics，僅要求 SDK 轉換固定 systemform 查詢，保存有界的
中繼資料查詢形狀與 SHA。轉換內容不執行，沒有查詢結果、業務條件或憑證。
*/
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Organizations;

/// <summary>離線證據寫入契約及明確選取的唯讀平台匯出診斷；建構／發現不讀秘密或連網。</summary>
public sealed class PlatformUiArchiveCaptureTests
{
    /// <summary>固定封裝輸入上限，和正式封裝器同為16MiB，不因診斷而增加配置。</summary>
    private const int MaximumBytes = 16 * 1024 * 1024;
    /// <summary>只借用框架安全摘要輸出，不持有 SDK 或機密。</summary>
    private readonly ITestOutputHelper output;

    /// <summary>只保存框架提供的輸出；所有執行期資源由實際案例唯一擁有。</summary>
    /// <param name="output">xUnit擁有的輸出，不由測試Dispose。</param>
    public PlatformUiArchiveCaptureTests(ITestOutputHelper output) => this.output = output;

    /// <summary>原始未知封裝亦須完整保全；精確位元組／SHA與可立即獨占再開檔是決定性斷言。</summary>
    [Fact]
    public void Capture_PreservesExactBytesAndClosesStream()
    {
        var directory = TemporaryDirectory();
        try
        {
            byte[] bytes = [0x50, 0x4b, 0x01, 0x02, 0x03];
            var path = Path.Combine(directory, "raw.zip");
            var sha = Capture(path, bytes, CancellationToken.None);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), sha);
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Equal(bytes.Length, exclusive.Length);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>
    /// 擷取 9.1 對固定 metadata 欄位、兩個明列 scope 及首頁的唯讀查詢轉換。
    /// 只以有界共用收據保全 SDK 回傳，從不執行該 FetchXML；原始字串不進測試輸出。
    /// </summary>
    /// <returns>組織 lease、組態、取消來源與告警 owner 皆關閉後返回。</returns>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "FSFormConversionDiagnostics")]
    public async Task ReadOnly_FixedFormConversion_CapturesSdkWireShape()
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var directory = Path.Combine(common, "evidence", "FS-form-conversion-readonly", Guid.NewGuid().ToString("N"));
        await using var diagnostics = new ExceptionDiagnostics(Path.Combine(directory, "Logs"),
            outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            if (File.Exists(Path.Combine(common, "locks", "test-env-d365.lock"))
                || File.Exists(Path.Combine(common, "locks", "test-env.lock")))
                throw new InvalidOperationException("Form conversion diagnostic refused during D365 writes.");
            var catalog = OrganizationCatalog.LoadDefault();
            var target = catalog.GetTest("goodshepherd20");
            _ = ProductionGuard.Authorize(["verify", "--org", target.Name], catalog, null, ct);
            using var organizationLock = OrganizationWriteLock.Acquire(Path.Combine(directory, target.Name),
                TimeSpan.FromSeconds(20), DeploymentCli.GetSharedOrganizationLockDirectory(), ct);
            var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            using var configurationOwner = (IDisposable)configuration;
            using var lease = new UserSecretsOrganizationConnector(configuration).Connect(target.Name);
            Assert.IsType<OnPremiseClient>(lease.Service).Timeout = TimeSpan.FromMinutes(2);
            ProductionGuard.VerifyServer(lease.Service, target, ct);
            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "objecttypecode", "name", "type", "formactivationstate", "ismanaged", "formxml"),
                PageInfo = new PagingInfo { Count = 256, PageNumber = 1 }
            };
            query.Criteria.AddCondition("objecttypecode", ConditionOperator.In, "account", "new_linechannel");
            query.AddOrder("formid", OrderType.Ascending);
            _ = UiFormXmlReader.ValidateQuery(query);
            ct.ThrowIfCancellationRequested();
            var response = lease.Service.Execute(new QueryExpressionToFetchXmlRequest { Query = query });
            ct.ThrowIfCancellationRequested();
            var converted = (response as QueryExpressionToFetchXmlResponse)?.FetchXml;
            if (string.IsNullOrEmpty(converted) || converted.Length > 64 * 1024)
                throw new InvalidDataException("Missing or excessive form conversion evidence.");
            var codec = new UTF8Encoding(false, true);
            if (codec.GetByteCount(converted) > 64 * 1024)
                throw new InvalidDataException("Form conversion evidence exceeds the byte budget.");
            var sha = Capture(Path.Combine(directory, "fixed-form-query.xml"), codec.GetBytes(converted), ct);
            output.WriteLine("Fixed form conversion evidence SHA=" + sha);
        }
        catch (Exception exception)
        {
            _ = diagnostics.Report(exception, "FS.FormConversionDiagnostic", notify: false);
            throw new InvalidOperationException("Form conversion diagnostic failed (" + exception.GetType().Name + ").");
        }
    }

    /// <summary>已存在證據不得覆寫；合成同名碰撞必須拒絕且原位元組完全不變。</summary>
    [Fact]
    public void Capture_ExistingEvidenceIsNeverOverwritten()
    {
        var directory = TemporaryDirectory();
        try
        {
            var path = Path.Combine(directory, "raw.zip");
            File.WriteAllText(path, "previous", new UTF8Encoding(false));
            Assert.Throws<IOException>(() => Capture(path, [1], CancellationToken.None));
            Assert.Equal("previous", File.ReadAllText(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>空值與超額陣列在開檔前拒絕，不能留下看似成功的 ZIP。</summary>
    /// <param name="length">零長度或超出固定16MiB一個byte的合成輸入。</param>
    [Theory]
    [InlineData(0)]
    [InlineData(MaximumBytes + 1)]
    public void Capture_InvalidSizeCreatesNoFile(int length)
    {
        var directory = TemporaryDirectory();
        try
        {
            var path = Path.Combine(directory, "raw.zip");
            Assert.Throws<InvalidDataException>(() => Capture(path, new byte[length], CancellationToken.None));
            Assert.False(File.Exists(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>預取消不接管輸入或開檔；caller token及零檔案斷言保護取消邊界。</summary>
    [Fact]
    public void Capture_PreCancelledCreatesNoFile()
    {
        var directory = TemporaryDirectory();
        try
        {
            var path = Path.Combine(directory, "raw.zip");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var error = Assert.Throws<OperationCanceledException>(() => Capture(path, [1], cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.False(File.Exists(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>
    /// 明確選取才唯讀取得真平台封裝，保存原始ZIP後觀察正式封裝器，不呼叫Import或Publish。
    /// parser拒絕另交共用告警但診斷報告仍可完整落檔，canAuthorizeImport始終為false。
    /// </summary>
    /// <returns>原始證據及安全報告完整關閉、租約與診斷排空後完成；成功不是FS驗收。</returns>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("WP", "FSUiArchiveDiagnostics")]
    public async Task ReadOnly_PlatformUiExport_CapturesRawArchiveAndParserOutcome()
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var directory = Path.Combine(common, "evidence", "FS-ui-archive-readonly", Guid.NewGuid().ToString("N"));
        ExceptionDiagnostics? diagnostics = null;
        Exception? failure = null;
        try
        {
            diagnostics = new ExceptionDiagnostics(Path.Combine(directory, "Logs"),
                outputOptions: new ExceptionOutputOptions(writeExceptionLog: true, sendLine: false));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            if (File.Exists(Path.Combine(common, "locks", "test-env-d365.lock"))
                || File.Exists(Path.Combine(common, "locks", "test-env.lock")))
                throw new InvalidOperationException("UI readonly evidence refused during D365 writes.");
            var catalog = OrganizationCatalog.LoadDefault();
            var target = catalog.GetTest("goodshepherd20");
            using var organizationLock = OrganizationWriteLock.Acquire(Path.Combine(directory, target.Name),
                TimeSpan.FromSeconds(20), DeploymentCli.GetSharedOrganizationLockDirectory(), ct);
            var configuration = DeploymentConfiguration.Create(typeof(UserSecretsOrganizationConnector).Assembly);
            using var configurationOwner = (IDisposable)configuration;
            using var lease = new UserSecretsOrganizationConnector(configuration).Connect(target.Name);
            Assert.IsType<OnPremiseClient>(lease.Service).Timeout = TimeSpan.FromMinutes(2);
            ProductionGuard.VerifyServer(lease.Service, target, ct);
            ct.ThrowIfCancellationRequested();
            var response = lease.Service.Execute(new OrganizationRequest("ExportSolution")
            {
                Parameters = { ["SolutionName"] = "SpeechMessagePlatformUi", ["Managed"] = false }
            });
            ct.ThrowIfCancellationRequested();
            var archive = Assert.IsType<byte[]>(response.Results["ExportSolutionFile"]);
            var sha = Capture(Path.Combine(directory, "raw-platform-ui.zip"), archive, ct);
            string? rejection = null;
            try { _ = UiSolutionArchive.Prepare(archive, "SpeechMessagePlatformUi"); }
            catch (InvalidDataException exception)
            {
                rejection = exception.GetType().Name;
                _ = diagnostics.Report(exception, "FS.UiArchiveDiagnostic.Prepare", notify: false);
            }
            var report = JsonSerializer.Serialize(new
            {
                organization = target.Name, solution = "SpeechMessagePlatformUi", archiveBytes = archive.Length,
                archiveSha256 = sha, parserAccepted = rejection is null, rejectionType = rejection,
                canAuthorizeImport = false
            });
            var reportBytes = Encoding.UTF8.GetBytes(report);
            var reportSha = Capture(Path.Combine(directory, "archive-diagnostic.json"), reportBytes, ct);
            output.WriteLine("Readonly UI evidence; bytes=" + archive.Length + "; parserAccepted="
                + (rejection is null) + "; reportSHA=" + reportSha + "; canAuthorizeImport=false.");
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            if (diagnostics is not null)
            {
                if (failure is not null) _ = diagnostics.Report(failure, "FS.UiArchiveDiagnostic", notify: false);
                try { await diagnostics.DisposeAsync(); }
                catch (Exception exception) { failure = failure is null ? exception : new AggregateException(failure, exception); }
            }
        }
        if (failure is not null)
            throw new InvalidOperationException("Readonly UI archive diagnostic failed (" + failure.GetType().Name + "); sensitive details suppressed.");
    }

    /// <summary>本次caller擁有的原始陣列有界落檔，CreateNew禁止覆寫，flush／關閉後讀SHA才回收據。</summary>
    /// <param name="path">測試owner建立的唯一絕對路徑，不接受request或組態路徑。</param>
    /// <param name="bytes">已由SDK或合成案例擁有的輸入，不另保留或複製。</param>
    /// <param name="ct">caller取消；同步檔案返回才釋放owner。</param>
    /// <returns>完整檔案讀回SHA；任何失敗不宣稱證據完成。</returns>
    private static string Capture(string path, byte[] bytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (bytes.Length is <= 0 or > MaximumBytes)
            throw new InvalidDataException("Raw UI evidence size rejected.");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        ct.ThrowIfCancellationRequested();
        using var readback = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(readback));
    }

    /// <summary>每個離線案例唯一暫存根；只由其finally在所有stream關閉後刪除。</summary>
    /// <returns>已存在的合成案例專用根，不和正式artifacts共用。</returns>
    private static string TemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "FS-ui-capture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
