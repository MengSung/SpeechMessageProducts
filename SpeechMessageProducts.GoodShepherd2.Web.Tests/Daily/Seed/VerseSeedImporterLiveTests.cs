/*
檔案整體說明
目的與定位：G2-1 專用 LiveGS2 驗收，將版控 CUVt 經文目錄冪等匯入固定 goodshepherd20 測試組織。
主要流程：先以不存在才建立方式取得 D365 測試環境鎖，從 User Secrets 借用已設定的測試組織憑證，
由正式 GoodShepherd2 Host 組合根解析匯入操作，套用 500 筆固定來源並逐列讀回。結果以新檔寫入
受限證據目錄，只記錄 UTC、來源雜湊、建立數與既有相符數，不保存經文內容、主鍵或連線設定。
使用邊界與維護：僅允許固定 goodshepherd20 OrganizationId 與固定服務端點；本案例只新增缺漏的
new_verse 列，不更新或刪除既有資料。SDK 租約由正式匯入操作在同步讀寫完成後釋放，測試擁有並
確定釋放本輪鎖、Host、scope、秘密組態與來源串流。逾時或部分失敗保留既有建立列，使用同一來源
安全重跑並先核對原值。測試必須明確以 Category=LiveGS2、WP=G2-1 執行，離線測試不代替本回執。
Host 必需的 Platform 設定使用不可連線的 loopback 端點；案例不啟動 Host、不解析 F4、不開啟 SQL。
*/
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SpeechMessageProducts.GoodShepherd2.Web;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily.Seed;

/// <summary>以固定測試組織執行實際經文目錄匯入，並保存不含個資的受限完成回執。</summary>
[Collection(LiveGs2D365TestSuite.Name)]
[Trait("Category", "LiveGS2")]
[Trait("WP", "G2-1")]
public sealed class VerseSeedImporterLiveTests(ITestOutputHelper output)
{
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string OrganizationUrl = "https://goodshepherd20.speechmessage.com.tw/XRMServices/2011/Organization.svc";

    /// <summary>建立鎖、Host 與 scope 後只新增缺漏種子列，成功回執含來源摘要與逐列讀回數。</summary>
    [Fact]
    public async Task LiveGS2_G2_1_ImportsAndReadsBackVersionedVerseCatalog()
    {
        using var liveLock = D365LiveLock.Acquire();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var seedPath = FindSeedPath();
        var seedBytes = await File.ReadAllBytesAsync(seedPath, deadline.Token);
        var seedHash = Convert.ToHexString(SHA256.HashData(seedBytes));
        var evidenceDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G2-1", "verse-seed-live-" +
            DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(evidenceDirectory);

        await using var host = BuildHost(evidenceDirectory);
        await using var scope = host.Services.CreateAsyncScope();
        var operation = scope.ServiceProvider.GetRequiredService<D365VerseSeedImportOperation>();
        await using var seed = new MemoryStream(seedBytes, writable: false);
        var result = operation.Import(seed, deadline.Token);
        Assert.Equal(500, result.CreatedCount + result.AlreadyPresentCount);

        var receipt = new SeedImportReceipt(DateTimeOffset.UtcNow, Organization, seedHash,
            result.CreatedCount, result.AlreadyPresentCount, 500);
        var receiptPath = Path.Combine(evidenceDirectory, "readback.json");
        await using (var stream = new FileStream(receiptPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, receipt, cancellationToken: deadline.Token);
            await stream.FlushAsync(deadline.Token);
            stream.Flush(flushToDisk: true);
        }

        output.WriteLine("G2-1 goodshepherd20 verse catalog readback verified. Evidence SHA-256: " +
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(receiptPath, deadline.Token))));
    }

    /// <summary>僅從工作樹固定版控來源讀取種子；不接受測試參數或其他路徑覆寫。</summary>
    private static string FindSeedPath()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln")))
            directory = directory.Parent;
        if (directory is null)
            throw new InvalidOperationException("無法定位目前工作樹的方案根目錄。");

        var seedPath = Path.Combine(directory.FullName, "SpeechMessageProducts.GoodShepherd2.Web", "Daily", "Seed", "verses-cuv.json");
        if (!File.Exists(seedPath))
            throw new FileNotFoundException("版控經文種子不存在。", seedPath);
        return seedPath;
    }

    /// <summary>使用現有 D365 User Secrets 建構正式 Host；讀值只注入記憶體組態，絕不記錄或複製秘密。</summary>
    private static WebApplication BuildHost(string evidenceDirectory)
    {
        const string prefix = "Deployment:Organizations:goodshepherd20:";
        var secrets = new ConfigurationBuilder()
            .AddUserSecrets("SpeechMessage.Dynamics.Deployment.P0", reloadOnChange: false)
            .Build();
        using var secretOwner = (IDisposable)secrets;
        if (secrets[prefix + "OrganizationUrl"] != OrganizationUrl ||
            string.IsNullOrWhiteSpace(secrets[prefix + "Username"]) ||
            string.IsNullOrWhiteSpace(secrets[prefix + "Password"]))
            throw new InvalidOperationException("固定 goodshepherd20 測試組織憑證尚未完整設定。");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = [],
            EnvironmentName = Environments.Development,
            ApplicationName = typeof(Program).Assembly.FullName,
            ContentRootPath = evidenceDirectory
        });
        try
        {
            builder.WebHost.UseKestrel();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CrmConnection:ServerUrl"] = OrganizationUrl,
                ["CrmConnection:Username"] = secrets[prefix + "Username"],
                ["CrmConnection:Password"] = secrets[prefix + "Password"],
                ["GoodShepherd2:AllowedDevelopmentOrganizations:0"] = "goodshepherd20.speechmessage.com.tw",
                ["Channels:OrganizationId"] = Organization.ToString("D"),
                ["Scheduling:OrganizationId"] = Organization.ToString("D"),
                // BuildApplication 會驗證 Platform 設定。本案例不啟動 Host，也不解析或連接 SQL/F4。
                ["ConnectionStrings:Platform"] = "Server=127.0.0.1,1;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=Strict;TrustServerCertificate=false;Connect Timeout=1",
                ["LineChannels:TokenKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["ExceptionNotifications:SendLine"] = "false"
            });
            return Program.BuildApplication(builder);
        }
        catch
        {
            ((IDisposable)builder.Configuration).Dispose();
            throw;
        }
    }

    /// <summary>一次 LiveGS2 匯入的純值回執，不包含行資料或憑證。</summary>
    private sealed record SeedImportReceipt(DateTimeOffset CompletedAtUtc, Guid OrganizationId, string SeedSha256,
        int CreatedCount, int AlreadyPresentCount, int VerifiedCount);

    /// <summary>以 CreateNew 排他建立並持有 D365 環境鎖，離開案例時只移除本案例建立的鎖。</summary>
    private sealed class D365LiveLock : IDisposable
    {
        private readonly string path;
        private readonly string content;
        private readonly FileStream stream;

        private D365LiveLock(string path, string content, FileStream stream)
        {
            this.path = path;
            this.content = content;
            this.stream = stream;
        }

        /// <summary>鎖已存在、路徑不安全或寫入失敗時拒絕進行任何 D365 操作。</summary>
        internal static D365LiveLock Acquire()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "SpeechMessage", "locks");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "test-env-d365.lock");
            var start = DateTimeOffset.UtcNow.AddHours(8).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var content = $"lane=B wp=G2-1 start={start} purpose=LiveGS2\r\n";
            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1024,
                FileOptions.WriteThrough);
            try
            {
                var bytes = new UTF8Encoding(false, true).GetBytes(content);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
                return new D365LiveLock(path, content, stream);
            }
            catch
            {
                stream.Dispose();
                if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                    File.Delete(path);
                throw;
            }
        }

        /// <summary>關閉鎖把手後核對原始內容，只刪除此案例建立且未被替換的鎖檔。</summary>
        public void Dispose()
        {
            stream.Dispose();
            if (File.Exists(path) && File.ReadAllText(path, new UTF8Encoding(false, true)) == content)
                File.Delete(path);
        }
    }
}
