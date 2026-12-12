/*
檔案整體說明

目的與定位：以合成 SDK 驗證線 C 唯讀方案封存入口，不讀真實組態或連線。重用既有 metadata 替身，
額外只允許兩個 ExportSolution 訊息，用本輪獨占暫存資料夾模擬受限證據根。
主要情境：成功路徑驗 SDK 順序、Published 旗標、原始 ZIP bytes、metadata 及回執逐檔 SHA-256。
故障路徑注入錯複本、異組織、錯方案、Managed、快照漂移、SDK 回覆失敗／取消；
預期沒有發布資料夾或成功回執，並確認所有開啟的租約均已歸還。
使用邊界與維護：只向合成服務送出固定命令。證據目錄每案獨占，測試結束清除；無共享帳戶、
憑證、程序或工作。驗收只保護保存格式與資源界線，不能代替 D365 的真實匯出。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>覆蓋結案備份的固定複本、單租約唯讀、失敗原子發布與可重驗來源。</summary>
public sealed class Gs2SolutionBackupCliTests
{
    private static readonly Guid Id = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>由正常 CLI 路徑取得同輪兩份原件。用回執列及獨立 SHA 驗完整封存與租約歸還。</summary>
    [Fact]
    public void CreatesOneArchiveOfTwoOriginalZipsAndStablePublishedMetadata()
    {
        using var fixture = new Case("ok");
        var result = fixture.Run("goodshepherd20");

        Assert.Equal(0, result);
        Assert.Equal(1, fixture.Connects);
        Assert.Equal(1, fixture.Releases);
        Assert.Equal(0, fixture.Service.Writes);
        Assert.Collection(fixture.Service.Exports, name => Assert.Equal("SpeechMessageCore", name),
            name => Assert.Equal("SpeechMessagePlatformUi", name));
        Assert.Equal(2, fixture.Service.MetadataReads);
        var receipt = Assert.Single(Directory.EnumerateFiles(fixture.Root, "receipt.json", SearchOption.AllDirectories));
        var directory = Path.GetDirectoryName(receipt)!;
        using var document = JsonDocument.Parse(File.ReadAllText(receipt));
        var data = document.RootElement;
        Assert.True(data.GetProperty("publishedSchemaBeforeAfterEqual").GetBoolean());
        Assert.Equal(Id, data.GetProperty("organizationId").GetGuid());
        var files = data.GetProperty("artifacts").EnumerateArray().ToArray();
        Assert.Equal(3, files.Length);
        foreach (var item in files)
        {
            var relative = item.GetProperty("file").GetString()!;
            var bytes = File.ReadAllBytes(Path.Combine(directory, relative));
            Assert.Equal(bytes.Length, item.GetProperty("bytes").GetInt64());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), item.GetProperty("sha256").GetString());
            if (fixture.Service.Returned.TryGetValue(relative, out var original))
                Assert.Equal(original, bytes);
        }
        Assert.Equal(4, Directory.EnumerateFiles(directory).Count());
        Assert.Equal("goodshepherd20", SchemaFiles.ReadBeforeSnapshot(Path.Combine(directory, "metadata.json")).Organization);
    }

    /// <summary>即使名稱在部署目錄內，其他測試組織與有額外選項的呼叫都不能借到 SDK。</summary>
    [Theory]
    [InlineData("construction", false)]
    [InlineData("goodshepherdback", false)]
    [InlineData("goodshepherd20", true)]
    public void RejectsOtherOrganizationsAndExtraOptionsBeforeConnection(string organization, bool extra)
    {
        using var fixture = new Case("ok");
        Assert.Equal(2, fixture.Run(organization, extra));
        Assert.Equal(0, fixture.Connects);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
    }

    /// <summary>注入同名錯複本、錯方案、Managed、漂移、第二份匯出故障與取消，驗無成功回執及立即歸還租約。</summary>
    [Theory]
    [InlineData("wrong-copy", 1, 0)]
    [InlineData("wrong-name", 1, 2)]
    [InlineData("managed", 1, 2)]
    [InlineData("duplicate-manifest", 1, 2)]
    [InlineData("drift", 1, 2)]
    [InlineData("unavailable", 1, 2)]
    [InlineData("cancel", 130, 2)]
    public void NeverPublishesPartialArchives(string failure, int code, int exports)
    {
        using var fixture = new Case(failure);
        Assert.Equal(code, fixture.Run("goodshepherd20"));
        Assert.Equal(exports, fixture.Service.Exports.Count);
        Assert.Equal(1, fixture.Releases);
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "*.pending", SearchOption.AllDirectories));
        Assert.Equal(0, fixture.Service.Writes);
        Assert.Equal(code == 1 ? 1 : 0, fixture.Reported.Count);
        Assert.DoesNotContain("synthetic diagnostics payload", fixture.Output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>每案有獨立 Temp 根、呼叫端取消與 writer，合成租約只記錄歸還並由 CLI 釋放。</summary>
    private sealed class Case : IOrganizationConnector, IDisposable
    {
        private readonly CancellationTokenSource cancellation = new();

        /// <summary>以唯一合成資料初始化，不接觸實際程式 secrets 或共享環境鎖。</summary>
        internal Case(string failure)
        {
            Root = Directory.CreateTempSubdirectory("gs2-solution-").FullName;
            Service = new Fake(failure, cancellation)
            {
                OrganizationName = "goodshepherd20",
                OrganizationId = failure == "wrong-copy" ? Guid.NewGuid() : Id
            };
        }

        /// <summary>本案唯一證據目錄，程式只允許往下建立新目錄。</summary>
        internal string Root { get; }
        /// <summary>逐案合成 SDK，供最後取證請求順序及寫入計數。</summary>
        internal Fake Service { get; }
        /// <summary>借出 SDK 的次數，選項拒絕必為零。</summary>
        internal int Connects { get; private set; }
        /// <summary>歸還 SDK 的次數，已借出必恰好一次。</summary>
        internal int Releases { get; private set; }
        /// <summary>本案獨占的共用報告替身，保留原故障供檢查。</summary>
        internal List<Exception> Reported { get; } = [];
        /// <summary>本案安全輸出僅在 Dispose 前可供斷言。</summary>
        internal StringWriter Output { get; } = new();

        /// <summary>以正常 route 呼叫，測試僅注入 fake 與唯一證據根，沒有標準輸入或正式身分。</summary>
        internal int Run(string organization, bool extra = false)
        {
            string[] args = extra ? [Gs2SolutionBackupCli.Command, "--org", organization, "--apply"] :
                [Gs2SolutionBackupCli.Command, "--org", organization];
            return DeploymentCli.Run(args, this, Output, Reported.Add, Root, cancellationToken: cancellation.Token);
        }

        /// <summary>只借出同輪合成 SDK，具名確認其組織參數及唯一歸還。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Connects++;
            return new OrganizationLease(Service, () => Releases++);
        }

        /// <summary>測試持有取消與 writer，並只移除本案構造時建立的 Temp 路徑。</summary>
        public void Dispose()
        {
            cancellation.Dispose();
            Output.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    /// <summary>既有唯讀替身加兩份合成 ZIP。沒有背景工作、憑證或資料列，所有 bytes 隨本案釋放。</summary>
    private sealed class Fake : SchemaMetadataTests.MetadataService
    {
        private readonly string failure;
        private readonly CancellationTokenSource cancellation;

        /// <summary>建立本案獨占 Core 元件身分並配置指定故障，不影響相鄰案例。</summary>
        internal Fake(string failure, CancellationTokenSource cancellation)
        {
            this.failure = failure;
            this.cancellation = cancellation;
            SolutionRows.Add(new Entity("solution", Guid.NewGuid())
            {
                ["uniquename"] = "SpeechMessageCore", ["ismanaged"] = false,
                ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
            });
        }

        /// <summary>SDK 匯出名稱按呼叫順序保存，其他資料讀取由基底檢查。</summary>
        internal List<string> Exports { get; } = [];
        /// <summary>原始合成 ZIP 保留於本案，與檔案逐位元組比對。</summary>
        internal Dictionary<string, byte[]> Returned { get; } = new(StringComparer.Ordinal);
        /// <summary>只有明示 Published 的快照才計數。</summary>
        internal int MetadataReads { get; private set; }

        /// <summary>核對只匯出未受管理方案，故障依第二份 ZIP 或第二次 Published metadata 注入。</summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveAllEntitiesRequest read)
            {
                Assert.False(read.RetrieveAsIfPublished);
                if (++MetadataReads == 2 && failure == "drift")
                    Entities.Add(BaseEntity("new_drift", "new_name"));
            }
            if (request.RequestName != "ExportSolution")
                return base.Execute(request);

            Assert.False(Assert.IsType<bool>(request.Parameters["Managed"]));
            var name = Assert.IsType<string>(request.Parameters["SolutionName"]);
            Assert.Equal(2, request.Parameters.Count);
            Exports.Add(name);
            var next = Exports.Count == 2 ? failure : "ok";
            if (next == "unavailable")
                throw new IOException("synthetic diagnostics payload");
            if (next == "cancel")
                cancellation.Cancel();
            var bytes = MakeZip(next == "wrong-name" ? "OtherUi" : name, next == "managed", next == "duplicate-manifest");
            Returned.Add(name + ".zip", bytes);
            return new OrganizationResponse { Results = { ["ExportSolutionFile"] = bytes } };
        }

        /// <summary>保留 ZIP 原件並可注入同名不同大小寫的第二筆 manifest，不解壓到檔案系統。</summary>
        private static byte[] MakeZip(string name, bool managed, bool duplicate)
        {
            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                Add(archive, "solution.xml", $"<ImportExportXml><SolutionManifest><UniqueName>{name}</UniqueName><Managed>{(managed ? 1 : 0)}</Managed></SolutionManifest></ImportExportXml>");
                Add(archive, "customizations.xml", "<ImportExportXml/>");
                if (duplicate) Add(archive, "SOLUTION.XML", "<ImportExportXml/>");
            }
            return memory.ToArray();
        }

        /// <summary>每個 ZIP 項目擁有自己的 writer，寫完同步釋放後才能發布原件。</summary>
        private static void Add(ZipArchive archive, string path, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(path).Open());
            writer.Write(text);
        }
    }
}
