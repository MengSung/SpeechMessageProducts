/*
檔案整體說明
目的與定位：保護使用者 2026-12-04 核定的 G1-0b 驗收組織範圍。
主要功能與流程：直接檢查正式 G1 實機測試類別的 xUnit 資料列，每個入口均須有參數，且固定指向
goodshepherd20。若未來有人加回另外兩個組織，離線測試即拒絕，避免全工作包篩選誤選實機目標。
使用邊界與維護：只讀測試組件的反射資料及版本庫的註冊清單，逐表核對 C-013 情境。實機案例發現不需要環境設定、鎖或連線。以正式版控定義核對合成案件的欄長，避免正向控制提早失敗。
測試不擁有背景工作或外部資源，所有讀出的案例資料只活到當次斷言。
*/
using System;
using System.Linq;
using System.Reflection;
using SpeechMessage.Dynamics.Deployment;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>離線驗證正常的工作包測試篩選只會發現核定組織的案例。</summary>
public sealed class G1ReadbackScopeTests
{
    private static readonly string[] RejectionScenarios = ["missing", "clear", "replace"];

    /// <summary>即使直接呼叫驗收入口，錯組織也須在鎖、部署設定及 SDK 之前失敗。</summary>
    [Theory]
    [InlineData("construction")]
    [InlineData("association")]
    public void DataReadbackEntryRejectsDeferredOrganizations(string organization)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            Gs2ReadbackTestBase.Run(organization, _ => throw new InvalidOperationException("Unexpected callback.")));
        Assert.Contains("organization allowlist", error.Message, StringComparison.Ordinal);
    }


    /// <summary>將實際 C-013 部署清單與實機矩陣逐項對照，每個已列實體都須覆蓋三個故障。</summary>
    [Fact]
    public void EveryRegisteredTenantEntityHasAllSdkRejectionScenarios()
    {
        var assembly = RegistrationManifestLoader.LoadTenantGuards(
            DeploymentCli.FindRepositoryRoot(), Gs2ReadbackTestBase.OrganizationName);
        var expected = assembly.Steps.Select(step => step.Entity).Distinct(StringComparer.Ordinal)
            .SelectMany(entity => RejectionScenarios.Select(scenario => (Entity: entity, Scenario: scenario)))
            .OrderBy(pair => pair.Entity, StringComparer.Ordinal).ThenBy(pair => pair.Scenario, StringComparer.Ordinal);
        var method = typeof(G1DataReadbackTests).GetMethod(nameof(G1DataReadbackTests.Tenant_Lookup_Required_PluginRejectsInvalidSdkWrite))!;
        var rows = method.GetCustomAttributes<InlineDataAttribute>().SelectMany(attribute => attribute.GetData(method));
        var actual = rows.Select(row => (Entity: Assert.IsType<string>(row[1]), Scenario: Assert.IsType<string>(row[2])))
            .OrderBy(pair => pair.Entity, StringComparer.Ordinal).ThenBy(pair => pair.Scenario, StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }


    /// <summary>從正式 schema 核對案件正向控制的字串長度，避免欄長故障遮蔽第三列的鍵拒重。</summary>
    [Fact]
    public void ApplicationKeyControlFitsPublishedFieldLengths()
    {
        var schema = SchemaFiles.LoadForOrganization(DeploymentCli.FindRepositoryRoot(), Gs2ReadbackTestBase.OrganizationName);
        var application = Assert.Single(schema.Entities, entity => entity.LogicalName == "new_tenantapplication");
        var row = G1DataReadbackTests.NewKeyRow(application.LogicalName, Gs2ReadbackTestBase.OrganizationName, null);
        foreach (var field in application.Fields.Where(field => field is { Type: "string", MaxLength: > 0 }))
        {
            if (row.Attributes.TryGetValue(field.LogicalName, out var value))
                Assert.InRange(Assert.IsType<string>(value).Length, 1, field.MaxLength);
        }
    }
    /// <summary>檢查所有 G1 實機理論測試的第一個參數，明確拒絕延期同步的測試組織。</summary>
    [Theory]
    [InlineData(typeof(G1ReadbackTests))]
    [InlineData(typeof(G1DataReadbackTests))]
    public void EveryLiveCaseTargetsGoodshepherd20(Type testClass)
    {
        var tests = testClass.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(method => method.IsDefined(typeof(G1ReadbackTheoryAttribute))).ToArray();
        Assert.NotEmpty(tests);
        foreach (var method in tests)
        {
            var rows = method.GetCustomAttributes<InlineDataAttribute>().SelectMany(attribute => attribute.GetData(method)).ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, row => Assert.Equal("goodshepherd20", row[0]));
        }
    }
}
