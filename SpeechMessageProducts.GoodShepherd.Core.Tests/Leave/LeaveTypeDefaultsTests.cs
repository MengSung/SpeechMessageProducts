/*
 * 檔案整體說明
 * 目的與定位：驗證 G3-4 版本化假別清冊 parser 及 GS-D8 v1／v2 的 fail-closed 初始化閘門。
 * 主要功能與流程：合成 JSON 注入同代碼不同版次、重複鍵、資格／狀態變形與巢狀規則重複欄位，並讀取 v2 內嵌資源，
 * 驗證只限 new_isemployee=true 的同工、法規數值仍維持 provisional，暫定範本可冪等保存但不會啟用成有效政策。
 * 使用邊界與維護：測試不推定法律數值或假別政策已獲核准；新確認流程須另提供可驗證的教會核定輸入與 authority contract。
 * 測試使用本機純值與呼叫計數替身，JSON owner 在解析後立即 Dispose，不開啟連線、測試 Host 或 SDK。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Leave;

/// <summary>驗證線 C GS-D8 v1／v2 清冊的有界格式、唯一身份與暫定狀態不升級契約。</summary>
public sealed class LeaveTypeDefaultsTests
{
    private const string First = """{"code":"fixture","name":"合成名稱","version":1,"effectiveFrom":"2027-02-01","rules":{"status":"provisional","employeeOnly":true,"eligibilityField":"new_isemployee","eligibilityValue":true,"churchConfirmationRequired":true,"entitlementValues":"pending-church-confirmation"}}""";
    private const string Second = """{"code":"fixture","name":"同一名稱","version":2,"effectiveFrom":"2027-03-01","rules":{"status":"provisional","employeeOnly":true,"eligibilityField":"new_isemployee","eligibilityValue":true,"churchConfirmationRequired":true,"entitlementValues":"pending-church-confirmation"}}""";

    /// <summary>同教會同代碼不同權威版次皆保留，不以名稱或代碼隱藏個別版本。</summary>
    [Fact]
    public void LeaveSeed_PreservesDifferentVersions()
    {
        var rows = LeaveTypeDefaults.Parse(Catalog(First, Second));
        Assert.Equal(2, rows.Count);
        Assert.Equal(1, rows[0].Version);
        Assert.Equal(2, rows[1].Version);
        Assert.All(rows, row => Assert.Equal(LeaveTypeDefaultStatus.PendingChurchConfirmation, row.Rules.Status));
    }

    /// <summary>精確重複原鍵時拒絕整組，沒有可交給交易的部分清冊。</summary>
    [Fact]
    public void LeaveSeed_DuplicateStableKeyFailsClosed() =>
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Catalog(First, First)));

    /// <summary>缺清冊或過大時先拒絕，無法產生空預設覆蓋已核定內容。</summary>
    [Fact]
    public void LeaveSeed_BoundedSourceRequired()
    {
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Catalog()));
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(new byte[65_537]));
    }

    /// <summary>目前由線 C 提供的 v2 內嵌清冊須保留九種暫定範本，不得解讀為已核定或已生效。</summary>
    [Fact]
    public void LeaveSeed_EmbeddedGsD8TemplateRemainsProvisionalUntilChurchConfirmation()
    {
        Assert.True(LeaveTypeDefaults.HasEmbeddedSource);
        using var stream = typeof(LeaveTypeDefaults).Assembly.GetManifestResourceStream(
            "SpeechMessageProducts.GoodShepherd.Core.Leave.leave-types.json")
            ?? throw new InvalidOperationException("The GS-D8 provisional template resource is missing.");
        using var source = new MemoryStream();
        stream.CopyTo(source);
        var rows = LeaveTypeDefaults.Parse(source.ToArray());
        Assert.Equal(9, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(2, row.Version);
            Assert.Equal(LeaveTypeDefaultStatus.PendingChurchConfirmation, row.Rules.Status);
            Assert.True(row.Rules.EmployeeOnly);
            Assert.Equal("new_isemployee", row.Rules.EligibilityField);
            Assert.True(row.Rules.EligibilityValue);
            Assert.True(row.Rules.ChurchConfirmationRequired);
            Assert.True(row.Rules.EntitlementValuesPendingConfirmation);
            using var rules = System.Text.Json.JsonDocument.Parse(row.RulesJson);
            var root = rules.RootElement;
            Assert.Equal("provisional", root.GetProperty("status").GetString());
            Assert.True(root.GetProperty("employeeOnly").GetBoolean());
            Assert.Equal("new_isemployee", root.GetProperty("eligibilityField").GetString());
            Assert.True(root.GetProperty("eligibilityValue").GetBoolean());
            Assert.True(root.GetProperty("churchConfirmationRequired").GetBoolean());
            Assert.True(root.GetProperty("legalBasis").GetArrayLength() > 0);
        });
    }

    /// <summary>拒絕 v2 巢狀法規欄位重複或來源取消教會確認，保護 parser 與資料端只讀取無歧義暫定規則。</summary>
    [Fact]
    public void LeaveSeed_V2DuplicateNestedFieldOrMissingConfirmationFailsClosed()
    {
        var v2 = Encoding.UTF8.GetString(ReadEmbeddedSource());
        var duplicateField = ReplaceOnceOrdinal(v2, "\"days\": 14", "\"days\": 14, \"days\": 30");
        var missingConfirmation = ReplaceOnceOrdinal(v2, "\"churchConfirmationRequired\": true",
            "\"churchConfirmationRequired\": false");

        Assert.NotEqual(v2, duplicateField);
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Encoding.UTF8.GetBytes(duplicateField)));
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Encoding.UTF8.GetBytes(missingConfirmation)));
    }

    /// <summary>錯誤資格、擅自標為生效或插入額度欄位都不能進入初始化權威。</summary>
    [Theory]
    [InlineData("\"status\":\"provisional\"", "\"status\":\"active\"")]
    [InlineData("\"employeeOnly\":true", "\"employeeOnly\":false")]
    [InlineData("\"entitlementValues\":\"pending-church-confirmation\"", "\"entitlementValues\":\"30-days\"")]
    public void LeaveSeed_RejectsUnapprovedRulesAndUnknownEntitlements(string expected, string replacement)
    {
        var row = ReplaceOnceOrdinal(First, expected, replacement);

        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Catalog(row)));
        Assert.Throws<InvalidDataException>(() => LeaveTypeDefaults.Parse(Catalog(ReplaceOnceOrdinal(First,
            "\"rules\":{", "\"rules\":{\"minimumMinutes\":60,"))));
    }

    /// <summary>固定 v2 暫定範本可送入冪等 seed 權威，但不得被標為已確認或作為有效選項。</summary>
    [Fact]
    public async Task Initialize_ProvisionalTemplateCallsAuthorityWithoutPromotingRules()
    {
        var authority = new RecordingAuthority();
        var defaults = new LeaveTypeDefaults(authority);

        await defaults.InitializeAsync(new LeaveActorScope(Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(1, authority.Calls);
        Assert.Equal(9, authority.Templates.Count);
        Assert.All(authority.Templates, template =>
            Assert.Equal(LeaveTypeDefaultStatus.PendingChurchConfirmation, template.Rules.Status));
    }

    /// <summary>組出單測隔離的來源與原列，不持有任何正式政策資料。</summary>
    private static byte[] Catalog(params string[] rows) => Encoding.UTF8.GetBytes(
        "{\"schemaVersion\":1,\"source\":{\"document\":\"fixture\",\"templateVersion\":1,\"status\":\"provisional\",\"churchConfirmationRequired\":true,\"entitlementValues\":\"pending-church-confirmation\"},\"rows\":[" +
        string.Join(",", rows) + "]}");

    /// <summary>以單一 owner 暫存固定內嵌資源，回傳獨立位元組後立即釋放原始串流。</summary>
    private static byte[] ReadEmbeddedSource()
    {
        using var stream = typeof(LeaveTypeDefaults).Assembly.GetManifestResourceStream(
            "SpeechMessageProducts.GoodShepherd.Core.Leave.leave-types.json")
            ?? throw new InvalidOperationException("The GS-D8 provisional template resource is missing.");
        using var source = new MemoryStream();
        stream.CopyTo(source);
        return source.ToArray();
    }

    /// <summary>測試用序數替換，避免依目前文化比對 JSON 欄名或值。</summary>
    private static string ReplaceOnceOrdinal(string source, string oldValue, string newValue)
    {
        int start = source.IndexOf(oldValue, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException("The fixture text did not contain the expected token.");

        int suffixStart = start + oldValue.Length;
        return new StringBuilder(source.Length + newValue.Length - oldValue.Length)
            .Append(source, 0, start)
            .Append(newValue)
            .Append(source, suffixStart, source.Length - suffixStart)
            .ToString();
    }

    /// <summary>故障測試用的權威呼叫計數器，沒有外部資源與資料狀態。</summary>
    private sealed class RecordingAuthority : ILeaveTypeDefaultAuthority
    {
        public int Calls { get; private set; }
        public IReadOnlyList<LeaveTypeDefault> Templates { get; private set; } = Array.Empty<LeaveTypeDefault>();

        /// <summary>記錄是否越過初始化前的暫定狀態閘門。</summary>
        public Task EnsureInitializedAsync(LeaveActorScope actor, IReadOnlyList<LeaveTypeDefault> templates,
            CancellationToken cancellationToken)
        {
            Calls++;
            Templates = templates;
            return Task.CompletedTask;
        }
    }
}
