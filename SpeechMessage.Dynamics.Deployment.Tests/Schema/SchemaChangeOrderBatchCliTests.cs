/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 DeploymentCli 限定 goodshepherd20 的多變更單路由，包括離線規劃／重播、唯讀規劃與中斷後重驗接線及套用前守門。
 * 主要流程：讀取版本庫內一至兩張只新增清冊，沿用合批器測試的合成結構，在隔離目錄中產生原快照及發布快照，
 * 經命令列建立計畫再以原計畫重播，逐筆檢查 JSON 與 Markdown 的來源編號和狀態。
 * 故障注入與驗證：模擬缺件、待建索引、越界路徑、錯組織及重簽計畫、快照漂移、錯工作包環境鎖，
 * 並注入明示通知協調旗標，確認其不能讓離線計畫寫入，也不能用在其他命令。
 * 以退出碼、原件內容、檔案獨占重開及 connector 嘗試次數區分離線結果、合批鎖租期與連線前拒絕；用純路徑測試核對移至協作目錄的標記與原組織鎖分離。
 * 合成證據只驗證命令行為與本機鎖契約，不提供現場發布或執行授權證明。
 * 隔離與生命週期：每案擁有拒絕連線的替身、同步輸出與唯一暫存根。檔案由 SchemaFiles 關閉；
 * 測試離開時釋放文字輸出、測試鎖並以 finally 刪除自己目錄。沒有實際 SDK、機器共享鎖或跨案例快取。
 */
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以正式命令分流、檔案重播及合成鎖驗證，保護合批套用的白名單、原件重算與逐項來源。</summary>
public sealed class SchemaChangeOrderBatchCliTests
{
    /// <summary>合成離線檔即使有 Active 鍵，仍不能證明雙端關聯。缺件與待建索引均保留逐項診斷，且全程零租約。</summary>
    [Theory]
    [InlineData("Active", 1, "UnverifiedRelationship")]
    [InlineData("Pending", 1, "PendingIndex")]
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

    /// <summary>
    /// 候選排除後若只剩一張，仍走同一只新增計畫和逐項來源讀回。封存快照未含該單新增項，
    /// 故 verify 必須逐項回 Missing、回傳非零且不開 SDK；同一原件也不得用於線上 apply。
    /// 明示通知協調旗標也不能讓離線計畫取得寫入能力，並且只能出現在 goodshepherd20 合批 apply。
    /// </summary>
    [Fact]
    public void SingleRemainingChangeOrder_PreservesReadbackAndApplyGuards()
    {
        var root = Directory.CreateTempSubdirectory("gs2-single-batch-cli-");
        try
        {
            var target = root.CreateSubdirectory("goodshepherd20").FullName;
            var (source, _) = Sources();
            var definition = SchemaFiles.LoadChangeOrder(source);
            var before = SchemaChangeOrderBatchTests.Snapshot([definition], includePublisher: true);
            var baseline = SchemaFiles.WriteNew(target, "before.json", before);
            var connector = new RejectConnection();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Exception? failure = null;
            string[] batch = ["--org", "goodshepherd20", "--phase", "change-order-batch", "--schema", source];
            int Run(string[] args) => DeploymentCli.Run(args, connector, output, error => failure = error, root.FullName);

            Assert.Equal(0, Run(["plan", .. batch, "--before", baseline]));
            var path = Assert.Single(Directory.GetFiles(target, "schema-change-order-batch-plan.json", SearchOption.AllDirectories));
            var plan = SchemaFiles.ReadPlan(path);
            Assert.Equal(definition.ChangeOrderId, Assert.Single(plan.ChangeOrderSources!).ChangeOrderId);
            Assert.NotEmpty(plan.Operations);
            Assert.All(plan.Operations, op => Assert.Equal(definition.ChangeOrderId, op.ChangeOrderId));
            Assert.Equal(2, Run(["apply", .. batch, "--plan", path, "--plan-sha256", plan.Sha256]));
            Assert.Equal(2, Run(["apply", .. batch, "--plan", path, "--plan-sha256", plan.Sha256, "--coordination-notified"]));
            Assert.Equal(2, Run(["plan", .. batch, "--before", baseline, "--coordination-notified"]));
            Assert.Equal(2, Run(["verify", .. batch, "--plan", path, "--plan-sha256", plan.Sha256]));
            Assert.Equal(1, Run(["verify", .. batch, "--plan", path, "--before", baseline, "--published", baseline]));
            var receipt = Assert.Single(Directory.GetFiles(target, "schema-change-order-batch-readback.json", SearchOption.AllDirectories));
            var result = JsonSerializer.Deserialize<SchemaChangeOrderBatchReadback>(File.ReadAllText(receipt), SchemaFiles.Json)!;
            Assert.Equal(plan.Operations.Count, result.Items.Count);
            Assert.All(result.Items, item =>
            {
                Assert.Equal(definition.ChangeOrderId, item.ChangeOrderId);
                Assert.Equal("Missing", item.Status);
            });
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
            Assert.Equal(2, Run(["verify", "--org", "goodshepherd20", .. batch, "--plan", inside, "--published", inside]));
            var hash = new string('A', 64);
            Assert.Equal(2, Run(["apply", "--org", "construction", .. batch, "--plan", outside, "--plan-sha256", hash]));
            string[] online = ["--org", "goodshepherd20", .. batch, "--plan", inside];
            Assert.Equal(2, Run(["apply", .. online]));
            Assert.Equal(2, Run(["verify", .. online]));
            Assert.Equal(2, Run(["verify", .. online, "--plan-sha256", hash, "--before", inside]));
            Assert.Equal(2, Run(["verify", .. online, "--plan-sha256", hash, "--published", inside]));
            Assert.Equal(2, Run(["apply", .. online, "--plan-sha256", hash.ToLowerInvariant()]));
            Assert.Equal(2, Run(["apply", .. online, "--plan-sha256", hash, "--before", inside]));
            Assert.Equal(2, Run(["apply", .. online, "--plan-sha256", hash, "--published", inside]));
            Assert.Equal(2, Run(["apply", .. online, "--plan-sha256", hash, "--plan-sha256", hash]));
            Assert.Equal(2, Run(["apply", "--org", "goodshepherd20", .. batch, "--plan", outside, "--plan-sha256", hash]));
            Assert.Equal(2, Run(["plan", "--org", "goodshepherd20", .. batch, "--before", outside]));
            Assert.Equal(2, Run(["plan", .. options, "--schema", inside]));
            Assert.Equal(2, Run(["plan", .. options, "--before", inside]));
            Assert.Equal(2, Run(["plan", .. options, "--published", inside]));
            Assert.Equal(2, Run(["verify", .. options, "--plan", inside]));
            Assert.Equal(2, Run(["verify", .. options, "--published", inside, "--plan", outside]));
            Assert.Equal(2, Run(["verify", .. options, "--published", outside, "--plan", inside]));
            Assert.Equal(2, Run(["plan", "--org", "goodshepherd20", "--phase", "change-order-batch", "--before", inside]));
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

    /// <summary>
    /// 送入精確雙清冊及看似有效的核定 SHA，分別置入離線時間戳、重簽來源操作、漂移原件或錯誤 SHA。
    /// 以退出碼 2、無例外通報和零 connector 嘗試證明拒絕發生在借鎖前，原計畫與 before 保持可重播。
    /// </summary>
    [Theory]
    [InlineData("Offline")]
    [InlineData("ResignedOperation")]
    [InlineData("DifferentBefore")]
    [InlineData("WrongHash")]
    public void Apply_RejectsUnusableApprovalBeforeBorrowingResources(string fault)
    {
        var root = Directory.CreateTempSubdirectory("gs2-batch-cli-approval-");
        try
        {
            var target = root.CreateSubdirectory("goodshepherd20").FullName;
            var evidence = Directory.CreateDirectory(Path.Combine(target, "reviewed")).FullName;
            var (first, second) = Sources();
            SchemaDefinition[] definitions = [SchemaFiles.LoadChangeOrder(first), SchemaFiles.LoadChangeOrder(second)];
            var before = SchemaChangeOrderBatchTests.Snapshot(definitions, includePublisher: true);
            var catalog = OrganizationCatalog.LoadDefault();
            var reviewedAt = fault == "Offline" ? DateTimeOffset.UnixEpoch : DateTimeOffset.UnixEpoch.AddDays(1);
            var plan = SchemaChangeOrderBatch.Create(definitions, before, reviewedAt, catalog);
            if (fault == "ResignedOperation")
            {
                var firstOperation = plan.Operations[0];
                var otherSourceId = definitions.Single(definition => definition.ChangeOrderId != firstOperation.ChangeOrderId).ChangeOrderId;
                plan = plan with
                {
                    Operations = [firstOperation with { ChangeOrderId = otherSourceId }, .. plan.Operations.Skip(1)],
                    Sha256 = ""
                };
                plan = plan with { Sha256 = SchemaFiles.HashValue(plan) };
            }

            var original = SchemaFiles.WriteNew(evidence, "schema-change-order-batch-plan.json", plan);
            var baseline = SchemaFiles.WriteNew(evidence, "schema-change-order-batch-before.json",
                fault == "DifferentBefore" ? before with { Version = "9.1.0.1" } : before);
            var originalText = File.ReadAllText(original);
            var baselineText = File.ReadAllText(baseline);
            var connector = new RejectConnection();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Exception? failure = null;
            var reviewedHash = fault == "WrongHash" ? new string('A', 64) : plan.Sha256;

            var exit = DeploymentCli.Run(["apply", "--org", "goodshepherd20", "--phase", "change-order-batch",
                "--schema", first, "--schema", second, "--plan", original, "--plan-sha256", reviewedHash],
                connector, output, error => failure = error, root.FullName);

            Assert.Equal(2, exit);
            Assert.Null(failure);
            Assert.Equal(0, connector.Attempts);
            Assert.Equal(originalText, File.ReadAllText(original));
            Assert.Equal(baselineText, File.ReadAllText(baseline));
            Assert.Equal(2, Directory.GetFileSystemEntries(target, "*", SearchOption.AllDirectories).Count(File.Exists));
            Assert.Single(Directory.GetDirectories(target));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 以合成線上原件模擬套用中斷。重驗只能從原目錄重建計畫，錯誤雜湊不連線，
    /// 正確雜湊只嘗試一次唯讀租約；若誤走套用路由會先被缺少環境鎖拒絕。
    /// </summary>
    [Fact]
    public void VerifyOnline_RequiresOriginalDigestAndDoesNotAcquireWriteLock()
    {
        var root = Directory.CreateTempSubdirectory("gs2-batch-cli-online-verify-");
        try
        {
            var target = root.CreateSubdirectory("goodshepherd20").FullName;
            var (first, second) = Sources();
            SchemaDefinition[] definitions = [SchemaFiles.LoadChangeOrder(first), SchemaFiles.LoadChangeOrder(second)];
            var before = SchemaChangeOrderBatchTests.Snapshot(definitions, includePublisher: true);
            var plan = SchemaChangeOrderBatch.Create(definitions, before, DateTimeOffset.UtcNow, OrganizationCatalog.LoadDefault());
            var original = SchemaFiles.WriteNew(target, "schema-change-order-batch-plan.json", plan);
            _ = SchemaFiles.WriteNew(target, "schema-change-order-batch-before.json", before);
            var connector = new RejectConnection();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Exception? failure = null;
            int Run(string hash) => DeploymentCli.Run(["verify", "--org", "goodshepherd20", "--phase", "change-order-batch",
                "--schema", first, "--schema", second, "--plan", original, "--plan-sha256", hash],
                connector, output, error => failure = error, root.FullName);

            Assert.Equal(2, Run(new string('A', 64)));
            Assert.Equal(0, connector.Attempts);
            Assert.Equal(1, Run(plan.Sha256));
            Assert.Same(connector.Denied, failure);
            Assert.Equal(1, connector.Attempts);
            Assert.Empty(Directory.GetDirectories(target));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 省略 before 只會走一個唯讀租約入口。注入拒絕租約的合成 connector，據原例外、嘗試次數與零輸出確認
    /// 分流沒有誤走離線規劃或要求機器寫鎖，且失敗時尚未建立證據目錄。
    /// </summary>
    [Fact]
    public void PlanWithoutBefore_UsesExactlyOneConnectorAttempt()
    {
        var root = Directory.CreateTempSubdirectory("gs2-batch-cli-online-plan-");
        try
        {
            var (first, second) = Sources();
            var connector = new RejectConnection();
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Exception? failure = null;

            var exit = DeploymentCli.Run(["plan", "--org", "goodshepherd20", "--phase", "change-order-batch",
                "--schema", first, "--schema", second], connector, output, error => failure = error, root.FullName);

            Assert.Equal(1, exit);
            Assert.Same(connector.Denied, failure);
            Assert.Equal(1, connector.Attempts);
            Assert.Empty(root.GetFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>合批環境標記與機器組織鎖各有固定位置。測試只檢查路徑，無機器共享檔案操作。</summary>
    [Fact]
    public void BatchEnvironmentLockDirectory_IsSeparateFromTheOriginalOrganizationAndEnvironmentLocks()
    {
        var machine = Path.Combine(Path.GetTempPath(), "SpeechMessage");
        var sharedOrganization = Path.Combine(machine, "d365-locks");
        var batch = SchemaDeploymentCli.GetChangeOrderBatchEnvironmentLockDirectory(sharedOrganization);

        Assert.Equal(Path.Combine(machine, "lanes", "gs2"), batch);
        Assert.NotEqual(Path.Combine(machine, "locks"), batch);
        Assert.NotEqual(sharedOrganization, batch);
    }

    /// <summary>
    /// 用唯一暫存鎖驗合批工作包、目的、scope、窗口和單行格式。錯誤拒絕與成功歸還後都嘗試獨占開檔，
    /// 確認元件沒有保留 FileStream。測試始終以固定時鐘做臺北時間換算，無須讀實機鎖。
    /// </summary>
    [Theory]
    [InlineData("G1-0b", "20:00", " scope=change-order-batch", false, true)]
    [InlineData("G1-0b", "20:00", "", false, false)]
    [InlineData("G1-0b", "20:00", " scope=change-order-add-only", false, false)]
    [InlineData("G2-1", "20:00", " scope=change-order-batch", false, false)]
    [InlineData("G1-0b", "19:20", " scope=change-order-batch", false, false)]
    [InlineData("G1-0b", "20:07", " scope=change-order-batch", false, false)]
    [InlineData("G1-0b", "20:00", " scope=change-order-batch", true, false)]
    public void EnvironmentLock_PreservesExactBatchWindowAndReleasesHandle(string workPackage, string time, string scope,
        bool extraLine, bool accepted)
    {
        var root = Directory.CreateTempSubdirectory("gs2-batch-cli-lock-");
        try
        {
            var path = Path.Combine(root.FullName, G3SamplingSdk.EnvironmentLockName);
            var record = $"lane=C wp={workPackage} start=2026-12-12 {time} purpose=ChangeOrderSchema{scope}\r\n";
            if (extraLine) record += "\r\n";
            File.WriteAllText(path, record);
            var now = new DateTimeOffset(2026, 12, 12, 12, 5, 0, TimeSpan.Zero);

            if (accepted)
            {
                using var borrowed = SchemaDeploymentCli.BorrowChangeOrderBatchEnvironmentLock(root.FullName, now, out var remaining);
                Assert.Equal(TimeSpan.FromMinutes(40), remaining);
                Assert.True(borrowed.CanRead);
                Assert.False(borrowed.CanWrite);
                Assert.ThrowsAny<IOException>(() =>
                {
                    using var conflictingWriter = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                });
            }
            else
            {
                Assert.Throws<InvalidDataException>(() =>
                {
                    using var borrowed = SchemaDeploymentCli.BorrowChangeOrderBatchEnvironmentLock(root.FullName, now, out _);
                });
            }

            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.CanWrite);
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
        /// <summary>記錄當次租約嘗試，用於區分唯讀規劃入口與不得連線的路由。</summary>
        internal int Attempts { get; private set; }

        /// <summary>當案唯一的合成例外，讓測試確認共用診斷收到原物件。</summary>
        internal InvalidOperationException Denied { get; } = new("Synthetic batch CLI connection failure.");

        /// <summary>登記租約嘗試後拋出當案的合成原例外；沒有建立服務或任何借用資源。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw Denied;
        }
    }
}
