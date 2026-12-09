/*
檔案整體說明
目的與定位：保護 G2-1 經文種子匯入 new_verse 的測試組織邊界、可重跑及完整讀回契約。
主要功能與流程：以 Moq 的合成 IOrganizationService 模擬 WhoAmI、new_verse 查詢及 Create，測試完整 500 筆候選首輪建立與再次匯入、既有內容衝突、錯誤組織、部分建立後重試及讀回缺列。測試資料由案例即時合成，不讀正式經文資料、不觸及網路或外部服務。
信任邊界與生命週期：SDK 替身及其最多 500 列的資料字典由每個測試案例擁有，方法結束即釋放；輸入 MemoryStream 由案例擁有並明確 Dispose。故障注入以 Create 拋出、讀回漏列及不同 WhoAmI 組織進行，決定性斷言確認不會跨組織寫入、不覆蓋異動列，且失敗不會宣告讀回成功。
驗證：使用 dotnet test 的單檔篩選執行；所有 SDK 呼叫均由嚴格 Moq 設定接管，沒有真實 D365、LINE、部署或正式資料。
*/
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>驗證經文種子固定來源在合成 SDK 中可冪等建立且以完整讀回作成功條件。</summary>
public sealed class VerseSeedImporterTests
{
    /// <summary>500 筆完整資料首次建立，第二次完全相同匯入不得增加或覆蓋列。</summary>
    [Fact]
    public void Import_CompleteSeed_IsIdempotentAndReadsBackAllRows()
    {
        var fixture = new Fixture();

        using var firstStream = SeedStream();
        var first = VerseSeedImporter.Import(fixture.Service.Object, firstStream);
        using var secondStream = SeedStream();
        var second = VerseSeedImporter.Import(fixture.Service.Object, secondStream);

        Assert.Equal(500, first.CreatedCount);
        Assert.Equal(0, first.AlreadyPresentCount);
        Assert.Equal(0, second.CreatedCount);
        Assert.Equal(500, second.AlreadyPresentCount);
        Assert.Equal(500, fixture.Rows.Count);
        Assert.All(fixture.Rows.Values, row => Assert.Equal(100000001, row.GetAttributeValue<OptionSetValue>("new_isactive")?.Value));
        Assert.Equal(4, fixture.QueryCount);
        Assert.Equal(2, fixture.WhoAmICount);
    }

    /// <summary>相同正式代碼已有不同正文時停止且保留原列，不能將種子當覆寫工具。</summary>
    [Fact]
    public void Import_ExistingCodeWithDifferentContent_FailsWithoutOverwrite()
    {
        var fixture = new Fixture();
        var existing = ToEntity(SeedRows()[0]);
        existing["new_text"] = "先前內容";
        fixture.Rows.Add((string)existing["new_code"], existing);

        using var stream = SeedStream();
        Assert.Throws<InvalidDataException>(() => VerseSeedImporter.Import(fixture.Service.Object, stream));

        Assert.Equal("先前內容", fixture.Rows[(string)existing["new_code"]].GetAttributeValue<string>("new_text"));
        Assert.Single(fixture.Rows);
        Assert.Equal(1, fixture.QueryCount);
        Assert.Equal(0, fixture.CreateCount);
    }

    /// <summary>SDK 回報其他組織時在任何經文查詢及建立前拒絕。</summary>
    [Fact]
    public void Import_WrongOrganization_FailsBeforeVerseAccess()
    {
        var fixture = new Fixture(Guid.NewGuid());

        using var stream = SeedStream();
        Assert.Throws<InvalidDataException>(() => VerseSeedImporter.Import(fixture.Service.Object, stream));

        Assert.Empty(fixture.Rows);
        Assert.Equal(0, fixture.QueryCount);
        Assert.Equal(0, fixture.CreateCount);
        Assert.Equal(1, fixture.WhoAmICount);
    }

    /// <summary>中途 Create 故障後保留已成功列，使用同一固定來源重試可補齊並完整讀回。</summary>
    [Fact]
    public void Import_PartialCreateFailure_CanBeRetriedWithoutDuplicates()
    {
        var fixture = new Fixture { FailOnCreateNumber = 203 };
        using var firstStream = SeedStream();

        Assert.Throws<InvalidOperationException>(() => VerseSeedImporter.Import(fixture.Service.Object, firstStream));
        Assert.Equal(202, fixture.Rows.Count);

        fixture.FailOnCreateNumber = null;
        using var retryStream = SeedStream();
        var result = VerseSeedImporter.Import(fixture.Service.Object, retryStream);

        Assert.Equal(298, result.CreatedCount);
        Assert.Equal(202, result.AlreadyPresentCount);
        Assert.Equal(500, fixture.Rows.Count);
        Assert.Equal(3, fixture.QueryCount);
    }

    /// <summary>最終讀回缺一列時失敗而不產生成功摘要，守住發布前完整性契約。</summary>
    [Fact]
    public void Import_ReadbackMissingRow_FailsClosed()
    {
        var fixture = new Fixture { HideLastReadbackRow = true };
        using var stream = SeedStream();

        Assert.Throws<InvalidDataException>(() => VerseSeedImporter.Import(fixture.Service.Object, stream));

        Assert.Equal(500, fixture.Rows.Count);
        Assert.Equal(2, fixture.QueryCount);
        Assert.Equal(500, fixture.CreateCount);
    }

    /// <summary>非 500 筆資料在執行 SDK 經文查詢前拒絕，避免部分清冊寫入。</summary>
    [Fact]
    public void Import_IncompleteSeed_FailsBeforeVerseAccess()
    {
        var fixture = new Fixture();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(SeedRows().Take(499));
        using var stream = new MemoryStream(bytes);

        Assert.Throws<InvalidDataException>(() => VerseSeedImporter.Import(fixture.Service.Object, stream));

        Assert.Empty(fixture.Rows);
        Assert.Equal(0, fixture.QueryCount);
        Assert.Equal(0, fixture.CreateCount);
    }

    /// <summary>建立符合平台欄位的合成 Entity，沒有真實會友或組織資料。</summary>
    private static Entity ToEntity(SeedRow row) => new("new_verse")
    {
        ["new_code"] = row.Code,
        ["new_name"] = row.Reference,
        ["new_text"] = row.Text,
        ["new_translation"] = row.Translation,
        ["new_isactive"] = new OptionSetValue(100000001),
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>以確定性規則產生 500 筆獨立測試值。</summary>
    private static List<SeedRow> SeedRows() => Enumerable.Range(1, 500)
        .Select(index => new SeedRow($"CUV89T-TST-{index:D3}", $"測試卷 {index}:1", $"合成經文正文 {index}", "CUVt"))
        .ToList();

    /// <summary>建立由呼叫端持有的 JSON 記憶體串流。</summary>
    private static MemoryStream SeedStream() => new(JsonSerializer.SerializeToUtf8Bytes(SeedRows()));

    /// <summary>僅存不可變測試欄位，序列化時對應版控 JSON 的小寫欄名。</summary>
    private sealed record SeedRow(
        [property: System.Text.Json.Serialization.JsonPropertyName("code")] string Code,
        [property: System.Text.Json.Serialization.JsonPropertyName("reference")] string Reference,
        [property: System.Text.Json.Serialization.JsonPropertyName("text")] string Text,
        [property: System.Text.Json.Serialization.JsonPropertyName("translation")] string Translation);

    /// <summary>案例擁有的有限合成 SDK 與資料列，沒有連線、背景工作或共享狀態。</summary>
    private sealed class Fixture
    {
        /// <summary>接收合成 new_verse 列的本地字典。</summary>
        internal Dictionary<string, Entity> Rows { get; } = new(StringComparer.Ordinal);
        /// <summary>由每案設定 WhoAmI 的合成服務。</summary>
        internal Mock<IOrganizationService> Service { get; }
        /// <summary>統計經文查詢次數以確定前置拒絕不碰資料表。</summary>
        internal int QueryCount { get; private set; }
        /// <summary>統計 Create 呼叫，包含注入失敗的那次嘗試。</summary>
        internal int CreateCount { get; private set; }
        /// <summary>統計 SDK 組織身分查詢。</summary>
        internal int WhoAmICount { get; private set; }
        /// <summary>統計查詢次數以確定性觸發寫後讀回缺列。</summary>
        internal bool HideLastReadbackRow { get; init; }
        /// <summary>可在指定 Create 次序注入故障，模擬批次中途失敗。</summary>
        internal int? FailOnCreateNumber { get; set; }

        /// <summary>所有 SDK 操作均在此替身內完成，預設使用固定測試組織 GUID。</summary>
        internal Fixture(Guid? organizationId = null)
        {
            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            Service.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>()))
                .Returns(() =>
                {
                    WhoAmICount++;
                    return new WhoAmIResponse
                    {
                        Results = new ParameterCollection { ["OrganizationId"] = organizationId ?? VerseSeedImporter.TestOrganizationId }
                    };
                });
            Service.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(ReadRows);
            Service.Setup(service => service.Create(It.IsAny<Entity>()))
                .Returns<Entity>(CreateRow);
        }

        /// <summary>只接受固定實體及固定 500 筆上限的合成查詢。</summary>
        private EntityCollection ReadRows(QueryBase query)
        {
            QueryCount++;
            var expression = Assert.IsType<QueryExpression>(query);
            Assert.Equal("new_verse", expression.EntityName);
            Assert.Equal(501, expression.TopCount);
            var condition = Assert.Single(expression.Criteria.Conditions);
            Assert.Equal("new_code", condition.AttributeName);
            Assert.Equal(ConditionOperator.In, condition.Operator);
            var values = condition.Values.SelectMany(value => value is object[] array ? array : [value]).Cast<string>().ToHashSet(StringComparer.Ordinal);
            var results = Rows.Where(pair => values.Contains(pair.Key)).Select(pair => pair.Value).ToList();
            if (HideLastReadbackRow && QueryCount == 2 && results.Count > 0)
                results.RemoveAt(results.Count - 1);
            return new EntityCollection(results);
        }

        /// <summary>模擬原子單筆建立；唯一代碼重複或指定故障均保留既有列。</summary>
        private Guid CreateRow(Entity entity)
        {
            CreateCount++;
            if (CreateCount == FailOnCreateNumber)
                throw new InvalidOperationException("Synthetic Create failure.");
            Assert.Equal("new_verse", entity.LogicalName);
            var code = entity.GetAttributeValue<string>("new_code");
            Assert.False(string.IsNullOrWhiteSpace(code));
            if (Rows.ContainsKey(code!))
                throw new InvalidOperationException("Synthetic alternate-key conflict.");
            var stored = new Entity("new_verse", Guid.NewGuid());
            foreach (var attribute in entity.Attributes)
                stored[attribute.Key] = attribute.Value;
            stored["statecode"] = new OptionSetValue(0);
            Rows.Add(code!, stored);
            return stored.Id;
        }
    }
}
