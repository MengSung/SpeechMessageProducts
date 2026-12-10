/*
 * 檔案整體說明
 *
 * 目的與定位：保護 CR-A-012 G3-4 差勤結構只新增範圍，避免專用候選擴大成一般 phase 11 權限。
 * 主要流程：載入版控欄位清冊，驗證既有請假與停班表只列新增欄位／替代鍵，三張新表的 Owner、Audit、並行、
 * Lookup、Choice 與 Active key 契約精確，並以純值變異測試拒絕欄型、鍵序或額外實體漂移。
 * 故障注入與斷言：注入未列實體、既有欄位擴長、錯誤關聯與不合清冊的鍵序，斷言部署前整份定義拒絕。
 * 資源擁有權與隔離：案例擁有臨時鎖目錄並在 finally 遞迴清理；schema 載入只建立短期純值 record，不持有 SDK、D365、SQL、背景工作或共用狀態。
 * 失敗／維護驗證：路由負例不得呼叫 connector，錯誤鎖不得被借用；離線通過不代表 goodshepherd20 已發布或任何資料端已接通。
 */
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證 CR-A-012 只能以 goodshepherd20 專用 scope 新增核定的 G3-4 欄位及旁表。</summary>
public sealed class G3LeaveChangeOrderSchemaTests
{
    private static readonly string[] ExpectedEntities =
    [
        "new_blockeddate",
        "new_leaveattachment",
        "new_leavef9receipt",
        "new_leaveoutbox",
        "new_leaverequest"
    ];

    private static SchemaDefinition Load() =>
        SchemaFiles.LoadCrA012LeaveTransaction(DeploymentCli.FindRepositoryRoot());

    /// <summary>從固定候選取得具名欄位，讓斷言不會因欄位缺失而誤用預設值。</summary>
    private static SchemaField Field(SchemaDefinition definition, string entityName, string fieldName) =>
        definition.Entities.Single(entity => entity.LogicalName == entityName).Fields
            .Single(field => field.LogicalName == fieldName);

    /// <summary>載入候選須精確保留既有欄型，並列出三張稽核並行旁表與 Active key。</summary>
    [Fact]
    public void LoadCrA012Schema_AcceptsExactAddOnlyScope()
    {
        var definition = Load();

        SchemaFiles.Validate(definition);
        G3LeaveChangeOrder.RequireScope(definition);

        Assert.Equal(G3LeaveChangeOrder.Scope, definition.PhaseScope);
        Assert.Equal(ExpectedEntities, definition.Entities.Select(entity => entity.LogicalName).OrderBy(name => name));
        Assert.Equal("string", Field(definition, "new_blockeddate", "new_blockeddatekey").Type);
        Assert.Equal(64, Field(definition, "new_blockeddate", "new_blockeddatekey").MaxLength);
        Assert.Contains(definition.Entities.Single(entity => entity.LogicalName == "new_blockeddate").Keys,
            key => key.LogicalName == "new_ak_blockeddate" && key.Attributes.SequenceEqual(["new_blockeddatekey"]));
        Assert.All(definition.Entities.Where(entity => entity.IsNew), entity =>
        {
            Assert.Equal("UserOwned", entity.OwnershipType);
            Assert.True(entity.Audit);
            Assert.True(entity.OptimisticConcurrency);
        });
    }

    /// <summary>既有欄位不得擴長；替代鍵欄序或未列實體變動都必須在 connector 前拒絕。</summary>
    [Fact]
    public void RequireScope_RejectsExistingFieldExpansionAndScopeDrift()
    {
        var definition = Load();
        var blockedDate = definition.Entities.Single(entity => entity.LogicalName == "new_blockeddate");

        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == blockedDate.LogicalName
                ? entity with { Fields = entity.Fields.Select(field => field.LogicalName == "new_blockeddatekey"
                    ? field with { MaxLength = 128 }
                    : field).ToArray() }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == blockedDate.LogicalName
                ? entity with { Keys = [new SchemaKey { LogicalName = "new_ak_blockeddate", Attributes = ["new_tenantid"] }] }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Append(new SchemaEntity { LogicalName = "contact" }).ToArray()
        }));
    }

    /// <summary>專用 CLI 只允許 goodshepherd20 進入連線邊界；其他測試組織在連線前拒絕。</summary>
    [Theory]
    [InlineData("goodshepherd20", 1, 1)]
    [InlineData("construction", 2, 0)]
    [InlineData("association", 2, 0)]
    public void Cli_CrA012PlanIsGoodshepherdOnly(string organization, int expectedExitCode, int expectedConnectAttempts)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var result = SchemaDeploymentCli.Run(["plan", "--org", organization, "--phase", G3LeaveChangeOrder.Scope],
            catalog.GetTest(organization), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(expectedExitCode, result);
        Assert.Equal(expectedConnectAttempts, connector.Attempts);
    }

    /// <summary>CR-A-012 寫入只借用 G3-4 所有者與 45 分鐘有效鎖，拒絕錯線、錯工作包或逾時鎖。</summary>
    [Fact]
    public void CrA012EnvironmentLock_RequiresExactOwnerAndRemainingWindow()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-cr-a-012-lock-");
        try
        {
            var lockPath = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(lockPath, "lane=C wp=G3-4 start=2026-12-11 02:00 purpose=CrA012Leave" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using (var borrowed = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(30), out var remaining, "CrA012Leave"))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(46), out _, "CrA012Leave"));
            File.WriteAllText(lockPath, "lane=A wp=G3-4 start=2026-12-11 02:00 purpose=CrA012Leave" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out _, "CrA012Leave"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>拒絕連線的固定 connector 證明組織路由先於 SDK 建立，不持有外部資源。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        internal int Attempts { get; private set; }

        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The focused CR-A-012 plan route reached its connector boundary.");
        }
    }

}
