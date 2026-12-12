/*
 * 檔案整體說明
 *
 * 目的與定位：驗證部署工具從 DeploymentCli 入口分派 goodshepherd20 多變更單離線規劃與讀回重播。
 * 主要流程：讀取版本庫內兩張只新增清冊，沿用合批器測試的合成結構，在隔離目錄中產生原快照及發布快照，
 * 經命令列建立計畫再以原計畫重播，逐筆檢查 JSON 與 Markdown 的來源編號和狀態。
 * 故障注入與驗證：模擬缺件、待建索引、越界路徑、錯組織與錯誤命令；以退出碼、輸出件數及零連線斷言
 * 區分離線比對結果與參數拒絕。合成證據只驗證命令行為，不能代表 D365 已發布或有任何套用授權。
 * 隔離與生命週期：每案各自持有拒絕連線的替身、同步輸出及唯一暫存根。檔案由 SchemaFiles 讀寫關閉，
 * 測試離開時釋放文字輸出並以 finally 刪除自己的目錄，沒有 SDK、使用者資料、外部服務或跨案例快取。
 */
using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以正式命令分流和實際檔案往返，保護合批器只能離線重播且每一項都有可核對的原單。</summary>
public sealed class SchemaChangeOrderBatchCliTests
{
    /// <summary>只有完整合成發布才可回零。缺件與待建索引仍應輸出同一批次的逐項診斷，且全程零租約。</summary>
    [Theory]
    [InlineData("Active", 0, "Published")]
    [InlineData("Pending", 3, "PendingIndex")]
    [InlineData("Missing", 1, "Missing")]
    public void PlanAndVerify_PreserveSourcesWithoutConnecting(string state, int expectedExit, string expectedStatus)
    {
        var root = Directory.CreateTempSubdirectory("gs2-batch-cli-");
        try
        {
            var target = root.CreateSubdirectory("goodshepherd20").FullName;
            var (first, second) = Sources();
            SchemaDefinition[] definitions = [SchemaFiles.LoadChangeOrder(first), SchemaFiles.LoadChangeOrder(second)];
            var before = SchemaChangeOrderBatchTests.Snapshot(definitions, includePublisher: true);
            var published = state == "Missing" ? before : SchemaChangeOrderBatchTests.Published(definitions, before, state);
            var baseline = SchemaFiles.WriteNew(target, "before.json", before);
            var current = SchemaFiles.WriteNew(target, "published.json", published);
            var connector = new RejectConnection();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Exception? failure = null;
            string[] options = ["--org", "goodshepherd20", "--phase", "change-order-batch",
                "--schema", first, "--schema", second, "--before", baseline];

            int Run(string[] args) => DeploymentCli.Run(args, connector, output, error => failure = error, root.FullName);

            Assert.Equal(0, Run(["plan", .. options]));
            var planPath = Assert.Single(Directory.GetFiles(target, "schema-change-order-batch-plan.json", SearchOption.AllDirectories));
            var plan = SchemaFiles.ReadPlan(planPath);
            var planText = File.ReadAllText(Path.Combine(Path.GetDirectoryName(planPath)!, "schema-plan.md"));
            Assert.Equal(2, plan.ChangeOrderSources!.Count);
            Assert.NotEmpty(plan.Operations);
            Assert.Equal(DateTimeOffset.UnixEpoch, plan.CreatedUtc);
            Assert.Equal(2, Run(["apply", "--org", "goodshepherd20", "--phase", "change-order-add-only",
                "--schema", first, "--plan", planPath]));
            Assert.Equal(expectedExit, Run(["verify", .. options, "--plan", planPath, "--published", current]));
            var receipt = Assert.Single(Directory.GetFiles(target, "schema-change-order-batch-readback.json", SearchOption.AllDirectories));
            var result = JsonSerializer.Deserialize<SchemaChangeOrderBatchReadback>(File.ReadAllText(receipt), SchemaFiles.Json)!;
            var text = File.ReadAllText(Path.ChangeExtension(receipt, ".md"));
            Assert.Equal(plan.Sha256, result.PlanSha256);
            Assert.Equal(plan.Operations.Count, result.Items.Count);
            Assert.Contains(result.Items, item => item.Status == expectedStatus);
            for (var index = 0; index < plan.Operations.Count; index++)
            {
                var operation = plan.Operations[index];
                var item = result.Items[index];
                Assert.Equal(operation.ChangeOrderId, item.ChangeOrderId);
                var identity = operation.Kind + ": " + operation.Entity + "." + operation.Name;
                Assert.Contains(identity + "; ChangeOrderId=" + operation.ChangeOrderId, planText, StringComparison.Ordinal);
                Assert.Contains("ChangeOrderId=" + item.ChangeOrderId + "; " + identity + "; status=" + item.Status,
                    text, StringComparison.Ordinal);
            }
            Assert.Null(failure);
            Assert.Equal(0, connector.Attempts);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>以不存在的檔案區分參數界線與讀檔失敗。所有無效路由均應先拒絕，不能開檔、建輸出或建立連線。</summary>
    [Fact]
    public void RejectsWriteInvalidInputsAndEscapedPathsBeforeReading()
    {
        var root = Directory.CreateTempSubdirectory("gs2-batch-cli-reject-");
        try
        {
            var (first, second) = Sources();
            var inside = Path.Combine(root.FullName, "goodshepherd20", "missing.json");
            var outside = Path.Combine(root.FullName, "construction", "missing.json");
            var connector = new RejectConnection();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Exception? failure = null;
            string[] batch = ["--phase", "change-order-batch", "--schema", first, "--schema", second];
            string[] options = ["--org", "goodshepherd20", .. batch, "--before", inside];

            int Run(string[] args) => DeploymentCli.Run(args, connector, output, error => failure = error, root.FullName);

            Assert.Equal(2, Run(["apply", .. options, "--plan", inside]));
            Assert.Equal(2, Run(["plan", "--org", "construction", .. batch, "--before", outside]));
            Assert.Equal(2, Run(["plan", "--org", "goodshepherd20", .. batch]));
            Assert.Equal(2, Run(["plan", "--org", "goodshepherd20", .. batch, "--before", outside]));
            Assert.Equal(2, Run(["plan", .. options, "--schema", inside]));
            Assert.Equal(2, Run(["plan", .. options, "--before", inside]));
            Assert.Equal(2, Run(["plan", .. options, "--published", inside]));
            Assert.Equal(2, Run(["verify", .. options, "--plan", inside]));
            Assert.Equal(2, Run(["verify", .. options, "--published", inside, "--plan", outside]));
            Assert.Equal(2, Run(["verify", .. options, "--published", outside, "--plan", inside]));
            Assert.Equal(2, Run(["plan", "--org", "goodshepherd20", "--phase", "change-order-batch",
                "--schema", first, "--before", inside]));
            Assert.Equal(2, Run(["plan", "--org", "goodshepherd20", "--phase", "change-order-add-only",
                "--schema", first, "--schema", second, "--before", inside]));
            Assert.Null(failure);
            Assert.Equal(0, connector.Attempts);
            Assert.Empty(root.GetFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>選用不同工作包的兩份互不重疊清冊，經真實版本庫路徑檢查及嚴格解析。</summary>
    private static (string First, string Second) Sources()
    {
        var directory = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "schema");
        return (Path.Combine(directory, "cr-a-011-venue-intent.schema.json"), Path.Combine(directory, "cr-b-009.schema.json"));
    }

    /// <summary>只記當案同步嘗試次數。任何進入 SDK 的路徑都立即失敗，替身不建立或持有租約。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        /// <summary>拒絕或完成後皆須為零，避免以故障結束碼掩蓋已嘗試連線。</summary>
        internal int Attempts { get; private set; }

        /// <summary>先登記意外連線再中止，讓呼叫端可在報告攔截例外後仍驗證此邊界。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("Offline batch attempted to connect.");
        }
    }
}
