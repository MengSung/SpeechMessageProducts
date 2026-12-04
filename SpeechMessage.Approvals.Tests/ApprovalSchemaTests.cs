/*
 * 檔案整體說明
 * 目的與定位：保護 F9 正式審核表的離線 metadata 契約，確保資料庫事件唯一鍵、CAS、租戶／決定者 lookup 與 token hash 欄位符合服務使用方式。
 * 主要功能與流程：讀本工作樹 JSON，以獨立字面清單驗證正式表、完整欄位及鍵，再呼叫同組態已建置部署器的真正 LoadForOrganization，逐一確認三產品都可合併。
 * 故障注入與斷言：檔案尚未建立時先得到明確失敗；未知欄位、欄位重複或不合法 lookup 由正式解析器拒絕，而非只做寬鬆 JSON 可讀測試。
 * 使用邊界與維護：沒有 SDK、網路或 User Secrets；每份 JsonDocument 由 using 釋放，反射只叫純檔案解析，不啟動 CLI。離線通過不能宣稱實機已有 Active 索引或 CAS 能力，部署與 Live3P 證據另驗。
 */
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Xunit;

namespace SpeechMessage.Approvals.Tests;

/// <summary>正式持久化契約而非服務常數的自我比對；不執行任何實機操作。</summary>
public sealed class ApprovalSchemaTests
{
    private static readonly JsonSerializerOptions SchemaJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    /// <summary>缺檔或事件鍵／CAS 變動必須先紅燈，四個 key 欄必填；activePhase=9 與正式分層部署階段一致，欄位 phase=1；兩者不是工作包 F9 的編號；明文 token 不可出現在 schema。</summary>
    [Fact]
    public void Schema_ApprovalIdentityKeyAndCapability_AreExact()
    {
        string path = Path.Combine(Root(), "d365", "schema", "platform", "f9-approval.schema.json");
        Assert.True(File.Exists(path), "Missing F9 approval schema.");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32()); Assert.Equal(9, root.GetProperty("activePhase").GetInt32());
        var entity = Assert.Single(root.GetProperty("entities").EnumerateArray());
        Assert.Equal("new_approval", entity.GetProperty("logicalName").GetString()); Assert.True(entity.GetProperty("isNew").GetBoolean());
        Assert.Equal("UserOwned", entity.GetProperty("ownershipType").GetString()); Assert.True(entity.GetProperty("optimisticConcurrency").GetBoolean());
        var fields = entity.GetProperty("fields").EnumerateArray().ToArray();
        string[] expected = ["new_name", "new_tenantid", "new_type", "new_subjectentity", "new_subjectid", "new_status", "new_tokenhash", "new_expiresat",
            "new_decidedby", "new_decidedat", "new_rejectreason", "new_approverfeature", "new_rejectreasons"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), fields.Select(f => f.GetProperty("logicalName").GetString()!).Order(StringComparer.Ordinal));
        var key = Assert.Single(entity.GetProperty("keys").EnumerateArray());
        Assert.Equal("new_ak_approval_event", key.GetProperty("logicalName").GetString());
        string[] keys = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"];
        Assert.Equal(keys.Order(StringComparer.Ordinal), key.GetProperty("attributes").EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal));
        foreach (string name in keys) Assert.True(Assert.Single(fields, f => f.GetProperty("logicalName").GetString() == name).GetProperty("required").GetBoolean());
        var hash = Assert.Single(fields, f => f.GetProperty("logicalName").GetString() == "new_tokenhash");
        Assert.Equal(64, hash.GetProperty("maxLength").GetInt32()); Assert.True(hash.GetProperty("required").GetBoolean());
        var statuses = Assert.Single(fields, f => f.GetProperty("logicalName").GetString() == "new_status").GetProperty("options").EnumerateArray();
        int[] expectedStatuses = [100000000, 100000001, 100000002, 100000003];
        Assert.Equal(expectedStatuses, statuses.Select(x => x.GetProperty("value").GetInt32()));
        foreach (var pair in new[] { ("new_tenantid", "account"), ("new_decidedby", "contact") })
        {
            var lookup = Assert.Single(fields, f => f.GetProperty("logicalName").GetString() == pair.Item1);
            Assert.Equal("lookup", lookup.GetProperty("type").GetString()); Assert.Equal(pair.Item2, lookup.GetProperty("target").GetString());
            Assert.Equal("Cascade", lookup.GetProperty("cascadeMerge").GetString());
        }
    }

    /// <summary>三產品使用同一正式部署分層解析器，不能只因 JSON 可讀就宣稱部署契約有效。</summary>
    [Theory]
    [InlineData("goodshepherd20")]
    [InlineData("construction")]
    [InlineData("association")]
    public void FormalSchema_AllThreeProducts_IncludeApproval(string organization)
    {
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string assemblyPath = Path.Combine(Root(), "SpeechMessage.Dynamics.Deployment", "bin", configuration, "net10.0", "SpeechMessage.Dynamics.Deployment.dll");
        Assert.True(File.Exists(assemblyPath), "Build the same-worktree Deployment dependency before this test.");
        var type = Assembly.LoadFrom(assemblyPath).GetType("SpeechMessage.Dynamics.Deployment.Schema.SchemaFiles", true)!;
        var method = type.GetMethod("LoadForOrganization", BindingFlags.Static | BindingFlags.NonPublic)!;
        object schema;
        try { schema = method.Invoke(null, [Root(), organization])!; }
        catch (TargetInvocationException failure) when (failure.InnerException is not null)
        { ExceptionDispatchInfo.Capture(failure.InnerException).Throw(); throw; }
        var json = JsonSerializer.SerializeToElement(schema, schema.GetType(), SchemaJson);
        var approval = Assert.Single(json.GetProperty("entities").EnumerateArray(), e => e.GetProperty("logicalName").GetString() == "new_approval");
        Assert.Equal("UserOwned", approval.GetProperty("ownershipType").GetString()); Assert.True(approval.GetProperty("optimisticConcurrency").GetBoolean());
        Assert.Equal(13, approval.GetProperty("fields").GetArrayLength());
    }

    /// <summary>從測試輸出只向上找目前工作樹的方案，不回退其他工作樹或歷史版本。</summary>
    private static string Root()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Current test worktree was not found.");
    }
}
