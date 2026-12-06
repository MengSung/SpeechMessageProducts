/*
檔案整體說明
目的與定位：驗證 C-036 讀回教會識別設定及 F5 帳戶標誌欄位的唯讀權威邊界。
主要功能與流程：以合成 Dataverse 回應注入同教會一致版本、無 Logo、欄位分歧、
不完整意圖、異教會、異產品、缺少產品標記、非測試帳戶、缺少設定、跨組織來源與 SDK 逾時。
產品歸屬不明時須在讀取教會設定前拒絕。只有可確認的兩處結果能返回。
同作業恢復另驗證 F8 修改權限、Contact 歸屬、原作業、完整摘要及公開網址。
使用邊界與維護：每案持有獨立的嚴格替身，要求只發送權威讀取，並確認租約故障標記及歸還。
不開啟資料庫、LINE 或素材檔，不建立背景工作，無實機回收或無其他來源引用的證明。
*/
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定兩個 D365 Logo 來源一致性及短期租約的唯一生命週期。</summary>
public sealed class ChurchLogoReferenceAuthorityTests
{
    /// <summary>用實際查詢入口驗證教會與來源不符會中止，成功也只返回脫離租約的純值。</summary>
    [Theory]
    [InlineData("committed")]
    [InlineData("no-logo")]
    [InlineData("account-mismatch")]
    [InlineData("incomplete-intent")]
    [InlineData("wrong-host")]
    [InlineData("foreign-account")]
    [InlineData("foreign-product")]
    [InlineData("missing-product")]
    [InlineData("invalid-product-type")]
    [InlineData("not-test-account")]
    [InlineData("missing-settings")]
    [InlineData("duplicate-settings")]
    [InlineData("foreign-organization")]
    [InlineData("read-timeout")]
    [InlineData("pre-cancelled")]
    [InlineData("recover-match")]
    [InlineData("recover-other-operation")]
    [InlineData("recover-other-digest")]
    [InlineData("recover-other-url")]
    [InlineData("recover-other-contact")]
    [InlineData("recover-denied")]
    public async Task Read_RequiresConsistentScopedSources(string scenario)
    {
        var org = Guid.NewGuid();
        var church = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var digest = new string('a', 64);
        const string product = "GoodShepherd2";
        var publicBase = new Uri("https://assets.example/assets/");
        var url = $"https://{(scenario == "wrong-host" ? "outside.example" : publicBase.Host)}/assets/{product}/{church:N}/{digest[..16]}-1111111111111111.png";
        var account = new Entity("account", scenario == "foreign-account" ? Guid.NewGuid() : church)
        {
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(scenario == "not-test-account" ? 100000000 : 100000001),
            ["new_logourl"] = scenario == "no-logo" ? null : scenario == "account-mismatch" ? url + "?changed=1" : url
        };
        if (scenario != "missing-product")
            account["new_product"] = scenario switch
            {
                "foreign-product" => "GoodButler",
                "invalid-product-type" => new OptionSetValue(100000001),
                _ => product
            };
        var fields = new Dictionary<string, object?> { ["churchName"] = "測試教會" };
        if (scenario != "no-logo")
        {
            fields["logoVersion"] = digest;
            fields["logoUrl"] = url;
            if (scenario != "incomplete-intent")
                fields["logoSwapOperationId"] = operation.ToString("N");
        }
        var setting = new Entity("new_tenantsetting", Guid.NewGuid())
        {
            RowVersion = "1",
            ["new_tenantid"] = new EntityReference("account", church),
            ["new_settingkey"] = SettingKeys.ChurchIdentity,
            ["new_settingversion"] = 1,
            ["new_value"] = JsonSerializer.Serialize(new { version = 1, value = fields })
        };
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = scenario == "foreign-organization" ? Guid.NewGuid() : org,
                ["UserId"] = Guid.NewGuid(),
                ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(service => service.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(account);
        sdk.Setup(service => service.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", scenario == "recover-other-contact" ? Guid.NewGuid() : church)
        });
        sdk.Setup(service => service.Execute(It.Is<RetrieveEntityRequest>(request =>
            request.LogicalName == "new_tenantsetting" && !request.RetrieveAsIfPublished))).Returns(PublishedSettingKey());
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal("new_tenantsetting", query.EntityName);
            Assert.Equal(new object[] { church, SettingKeys.ChurchIdentity },
                query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
            if (scenario == "read-timeout")
                throw new TimeoutException("合成的設定讀取逾時。");
            return new EntityCollection(scenario switch
            {
                "missing-settings" => [],
                "duplicate-settings" => [setting, setting],
                _ => [setting]
            });
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.MarkFaulted());
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var authority = new ChurchLogoReferenceAuthority(manager.Object, org,
            new AssetOptions(Path.GetTempPath(), publicBase));
        var scope = new JobScope(product, org, church);

        if (scenario.StartsWith("recover-", StringComparison.Ordinal))
        {
            var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
            access.Setup(value => value.AuthorizeAsync(new Actor(contact, church, product), "new_tenantsetting",
                AccessOperation.Update, new DataScope(church, null, null), default))
                .ReturnsAsync(new AccessDecision(scenario != "recover-denied", ScopeLevel.Tenant, "synthetic"));
            var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, org);
            var subject = new LiffActor(contact, church, []);
            var expected = new PublicAsset(new Uri(scenario == "recover-other-url"
                ? url.Replace("1111111111111111", "2222222222222222", StringComparison.Ordinal) : url),
                scenario == "recover-other-digest" ? digest[..63] + "b" : digest);
            var expectedOperation = scenario == "recover-other-operation" ? Guid.NewGuid() : operation;
            if (scenario == "recover-denied")
            {
                await Assert.ThrowsAsync<TenantSettingsPermissionDeniedException>(() =>
                    host.ReadPublishedLogoAsync(subject, expectedOperation, expected, authority, default));
                manager.VerifyNoOtherCalls();
                sdk.VerifyNoOtherCalls();
                return;
            }
            if (scenario == "recover-other-contact")
            {
                await Assert.ThrowsAsync<TenantSettingsPermissionDeniedException>(() =>
                    host.ReadPublishedLogoAsync(subject, expectedOperation, expected, authority, default));
                sdk.Verify(value => value.Retrieve("account", It.IsAny<Guid>(), It.IsAny<ColumnSet>()), Times.Never());
            }
            else
            {
                var restored = await host.ReadPublishedLogoAsync(subject, expectedOperation, expected, authority, default);
                if (scenario == "recover-match")
                    Assert.Equal((org, church, 1), (restored!.OrganizationId, restored.ChurchId, restored.Version));
                else
                    Assert.Null(restored);
            }
            manager.Verify(value => value.Acquire(default), Times.Once);
            lease.Verify(value => value.Dispose(), Times.Once);
            sdk.Verify(value => value.Update(It.IsAny<Entity>()), Times.Never());
            sdk.Verify(value => value.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never());
            return;
        }

        switch (scenario)
        {
            case "committed":
                var reference = Assert.IsType<ChurchLogoRevision>(authority.ReadCommitted(scope, default));
                Assert.Equal(url, reference.PublicUrl);
                Assert.True(reference.IsOperation(operation));
                break;
            case "no-logo":
                Assert.Null(authority.ReadCommitted(scope, default));
                break;
            case "pre-cancelled":
                Assert.Throws<OperationCanceledException>(() => authority.ReadCommitted(scope, new CancellationToken(true)));
                manager.VerifyNoOtherCalls();
                lease.VerifyNoOtherCalls();
                sdk.VerifyNoOtherCalls();
                return;
            case "read-timeout":
                Assert.Throws<TimeoutException>(() => authority.ReadCommitted(scope, default));
                break;
            default:
                Assert.Throws<InvalidOperationException>(() => authority.ReadCommitted(scope, default));
                break;
        }
        manager.Verify(value => value.Acquire(default), Times.Once);
        lease.Verify(value => value.Dispose(), Times.Once);
        lease.Verify(value => value.MarkFaulted(), scenario is "committed" or "no-logo" ? Times.Never() : Times.Once());
        if (scenario is "foreign-product" or "missing-product" or "invalid-product-type")
        {
            sdk.Verify(service => service.Retrieve("account", church,
                It.Is<ColumnSet>(columns => columns.Columns.Contains("new_product"))), Times.Once());
            sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never());
        }
        sdk.Verify(service => service.Update(It.IsAny<Entity>()), Times.Never());
        sdk.Verify(service => service.Delete(It.IsAny<string>(), It.IsAny<Guid>()), Times.Never());
    }

    /// <summary>建立合成的已發布雙欄鍵，SDK 屬性由測試投影設定，沒有連線或結構寫入。</summary>
    private static RetrieveEntityResponse PublishedSettingKey()
    {
        var metadata = new EntityMetadata { LogicalName = "new_tenantsetting" };
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_tenantsetting", KeyAttributes = ["new_tenantid", "new_settingkey"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(key.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata, new[] { key });
        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
    }
}
