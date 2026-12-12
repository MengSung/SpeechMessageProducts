/*
檔案整體說明

目的與定位：驗證 G1-6 設定儲存以同一筆 Dataverse 交易保護衝突及異動紀錄。每案使用
合成組織、教會、操作者與 SDK 替身，不連接測試站或建立外部資源。

主要功能與流程：注入有效設定列、錯誤教會、重複列、舊版本及交易故障。檢查條件更新
攜帶來源 RowVersion，設定與稽核在單筆交易中提交，交易故障原樣傳遞且不重送。另以
合成原子比對量測並行舊版只提交一次。稽核測試以合成品牌資料核對前後值，並注入
未列入規則的設定文字及素材路徑，確認交易的稽核請求排除這些欄位。祝福卡另驗證時間、
門檻與付費開關，並核對同教會標記、F8 與資料租約的拒絕路徑。牧養層名案例以已變更的
整樹版本驗證節點搬移後不能覆寫新版層名。
Logo 案例鎖定設定、換版與稽核須沿用伺服器作業識別。注入異教會、異產品、產品欄缺失及錯誤型別，
確認任何範圍不明的 F5 帳戶都在送出交易前遭拒，操作者轉籍或異產品也在素材登記前遭拒，原 SDK 租約仍歸還。
合成交易將實際資料列更新交給 F5 權威讀取與署名政策，再以另一次租約讀取原宮格換版品牌；
兩路都必須取得新圖，舊作業不得沿用這一版。測試不送 LINE，也不建立或連結宮格。
主題色設定案例在原交易後注入另一筆設定，驗證保留原換版作業可以派工，新換版作業會拒絕舊派工。
C-013 以未解析教會的 LIFF 入口驗證教會設定及牧養寫入皆不觸及 F8、租約或 SDK。

使用邊界與維護：測試方法唯一擁有替身與捕捉的請求，沒有共用可變狀態、背景工作、
租約或連線。測試證明 SDK 合約，實際組織資料及交易結果由 LiveGS2 驗證。
*/
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Microsoft.Crm.Sdk.Messages;
using System.Text;
using Microsoft.AspNetCore.Http;
using Moq;
using Newtonsoft.Json.Linq;
using SpeechMessage.Access;
using SpeechMessage.Assets;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.MenuSets;
using SpeechMessageProducts.GoodShepherd.Core.TenantSettings;
using SpeechMessageProducts.GoodShepherd2.Web.Menus;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.LineRecipients;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定設定更新及 F8 異動紀錄共同提交的 SDK 合約。</summary>
public sealed class D365TenantSettingsStoreTests
{
    /// <summary>重現 D365 9.1 的 entity-only 回應未附鍵集合，要求使用已發布的具名鍵查詢，保留 Active 與雙欄限制。</summary>
    [Theory]
    [InlineData(EntityKeyIndexStatus.Active, "new_settingkey", true)]
    [InlineData(EntityKeyIndexStatus.Pending, "new_settingkey", false)]
    [InlineData(EntityKeyIndexStatus.Active, "new_otherkey", false)]
    public void PublishedKey_UsesNamedMetadataWhenEntityProjectionOmitsKeys(
        EntityKeyIndexStatus status, string keyField, bool expectedSuccess)
    {
        const string entityName = "new_tenantsetting";
        const string keyName = "new_ak_tenantsetting";
        var service = new Mock<IOrganizationService>(MockBehavior.Strict);
        var metadata = new EntityMetadata { LogicalName = entityName };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, Array.Empty<EntityKeyMetadata>());
        var key = new EntityKeyMetadata { LogicalName = keyName, KeyAttributes = [keyField, "new_tenantid"] };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, status);

        service.Setup(client => client.Execute(It.Is<RetrieveEntityRequest>(request =>
                request.LogicalName == entityName && !request.RetrieveAsIfPublished)))
            .Returns(new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } });
        service.Setup(client => client.Execute(It.Is<RetrieveEntityKeyRequest>(request =>
                request.EntityLogicalName == entityName && request.LogicalName == keyName && !request.RetrieveAsIfPublished)))
            .Returns(new RetrieveEntityKeyResponse { Results = new ParameterCollection { ["EntityKeyMetadata"] = key } });

        void Verify() => D365TenantSettingsStore.VerifyPublishedKey(service.Object, entityName, keyName,
            "new_settingkey", requireConcurrency: true);

        if (expectedSuccess)
            Verify();
        else
            Assert.Throws<InvalidOperationException>(Verify);
        service.Verify(client => client.Execute(It.IsAny<RetrieveEntityKeyRequest>()), Times.Once);
        service.Verify(client => client.Execute(It.IsAny<RetrieveEntityRequest>()), Times.Once);
        service.VerifyNoOtherCalls();
    }

    /// <summary>
    /// 模擬 LIFF 未建立具正式教會的主體。所有寫入入口應回 403 且不呼叫權限服務或資料租約。
    /// F6 的不可變主體拒絕空教會識別，正式管線以缺少主體表示此情境。
    /// </summary>
    [Theory]
    [InlineData("identity")]
    [InlineData("blessing")]
    [InlineData("layers")]
    [InlineData("pastoral-create")]
    [InlineData("pastoral-move")]
    public async Task SettingsWrites_MissingChurchScope_RejectBeforeSdk(string operation)
    {
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, Guid.NewGuid());
        var context = new DefaultHttpContext();

        var result = operation switch
        {
            "identity" => await SettingsEndpoints.SaveChurchIdentityAsync(context, host),
            "blessing" => await SettingsEndpoints.SaveBlessingAsync(context, host),
            "layers" => await SettingsEndpoints.SavePastoralLayerNamesAsync(context, host),
            "pastoral-create" => await SettingsEndpoints.EditPastoralTreeAsync(context, host, create: true),
            "pastoral-move" => await SettingsEndpoints.EditPastoralTreeAsync(context, host, create: false),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        access.VerifyNoOtherCalls();
        manager.VerifyNoOtherCalls();
    }

    /// <summary>舊層名可讀回，空白保留其位置，且同名不同層不互相覆蓋。</summary>
    [Fact]
    public void PastoralLayerNames_KeepPositionsAndUnmappedSettings()
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var old = new TenantSettingValue(organization, church, SettingKeys.PastoralStructure, 1,
            """{"version":1,"value":{"layerName":"牧區","extra":"preserved"}}""");
        Assert.Equal(new string?[] { "牧區", null, null, null }, PastoralLayerNamesView.FromStored(old).LayerNames);
        var edit = new PastoralLayerNamesEdit(1, ["甲", null, "甲", " 丁 "]);
        Assert.True(edit.IsValid());
        Assert.False((edit with { LayerNames = ["甲", "乙", "丙", "丁", "戊"] }).IsValid());
        Assert.False((edit with { LayerNames = ["甲", "乙\n", null, null] }).IsValid());
        var candidate = TenantSettingsService.PrepareWrite(organization,
            new SpeechMessageProducts.GoodShepherd.Core.Settings.AuthorizedChurch(church),
            SettingKeys.PastoralStructure, edit.Merge(old), 1, old);
        Assert.Equal(new string?[] { "甲", null, "甲", "丁" }, PastoralLayerNamesView.FromStored(candidate).LayerNames);
        using var json = System.Text.Json.JsonDocument.Parse(candidate.Json);
        Assert.Equal("preserved", json.RootElement.GetProperty("value").GetProperty("extra").GetString());
        var actor = new Actor(Guid.NewGuid(), church, "GoodShepherd2");
        var audit = SettingsAuditWriter.Prepare(actor, Guid.NewGuid(), DateTimeOffset.UtcNow, Guid.NewGuid(), old, candidate).Target;
        using var before = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit["new_before"]));
        using var after = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit["new_after"]));
        Assert.Equal("牧區", before.RootElement.GetProperty("LayerNames")[0].GetString());
        Assert.Equal("丁", after.RootElement.GetProperty("LayerNames")[3].GetString());
        Assert.False(after.RootElement.TryGetProperty("extra", out _));
    }

    /// <summary>模擬節點交易推進牧養版本，舊層名表單應拒絕提交並歸還租約。</summary>
    [Fact]
    public async Task PastoralLayerNames_RejectsVersionAdvancedByTreeEdit()
    {
        var sdk = Setup("stale", out var actor, out var row);
        row["new_settingkey"] = SettingKeys.PastoralStructure;
        var organization = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var current = new LiffActor(actor.ContactId, actor.TenantId, []);
        var context = new DefaultHttpContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = current;
        context.Request.Headers.IfMatch = host.CreatePastoralLayerNamesEditTag(current, 1);
        context.Request.ContentType = "application/json";
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("""{"expectedVersion":1,"layerNames":["牧區",null,null,null]}"""));
        context.Request.Body = requestBody;
        var result = await SettingsEndpoints.SavePastoralLayerNamesAsync(context, host);
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never());
        lease.Verify(x => x.Dispose(), Times.Once());
    }

    /// <summary>鎖定祝福設定的輸入界限與前後值，舊資料不得因此開始付費推播。</summary>
    [Fact]
    public void BlessingSettings_ValidatesTimingLimitsAndLegacyDefaults()
    {
        var old = new TenantSettingValue(Guid.NewGuid(), Guid.NewGuid(), SettingKeys.Blessing, 1,
            """{"version":1,"value":{"enabled":true,"unmapped":"preserve"}}""");
        var previous = BlessingSettingsView.FromStored(old);
        Assert.True(previous.AttendanceReply);
        Assert.False(previous.BirthdayPush);
        Assert.False(previous.AnniversaryPush);
        Assert.Equal("08:00", previous.SendTime);
        Assert.Null(previous.MaximumCount);

        var edit = new BlessingSettingsEdit(1, false, true, true, "09:15", 80, 2);
        Assert.True(edit.IsValid());
        Assert.False((edit with { SendTime = "24:00" }).IsValid());
        Assert.False((edit with { MinimumRoleLevel = 81 }).IsValid());
        Assert.False((edit with { MaximumCount = 0 }).IsValid());
        using var candidate = System.Text.Json.JsonDocument.Parse(edit.Merge(old));
        Assert.Equal("preserve", candidate.RootElement.GetProperty("unmapped").GetString());
        Assert.True(candidate.RootElement.GetProperty("birthdayPush").GetBoolean());
        Assert.False(candidate.RootElement.GetProperty("enabled").GetBoolean());
    }

    /// <summary>以合成 LIFF、F8 及 SDK 執行祝福卡讀寫，核對稽核、拒絕及租約歸還。</summary>
    [Theory]
    [InlineData("read", 200)]
    [InlineData("save", 200)]
    [InlineData("stale", 409)]
    [InlineData("foreign-tag", 412)]
    [InlineData("forbidden", 403)]
    [InlineData("bad-time", 400)]
    public async Task BlessingEndpoint_UsesAuthoritativeVersionAndAudits(string scenario, int expectedStatus)
    {
        var sdk = Setup(scenario == "stale" ? "stale" : "valid", out var actor, out var row);
        if (scenario != "stale")
            row["new_value"] = """{"version":1,"value":{"enabled":true,"unmapped":"preserve"}}""";
        var organization = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(2, transaction.Requests.Count);
            var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            Assert.Equal(row.Id, update.Target.Id);
            Assert.Equal("42", update.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            Assert.Equal(actor.ContactId, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
            Assert.Equal(actor.TenantId, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Equal("v1 enabled=true", audit["new_before"]);
            using var after = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit["new_after"]));
            Assert.True(after.RootElement.GetProperty("BirthdayPush").GetBoolean());
            Assert.False(after.RootElement.GetProperty("AnniversaryPush").GetBoolean());
            Assert.Equal("09:15", after.RootElement.GetProperty("SendTime").GetString());
            Assert.Equal(80, after.RootElement.GetProperty("MinimumRoleLevel").GetInt32());
            Assert.Equal(2, after.RootElement.GetProperty("MaximumCount").GetInt32());
            Assert.False(after.RootElement.TryGetProperty("unmapped", out _));
            return new ExecuteTransactionResponse();
        });
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var operation = scenario == "read" ? AccessOperation.Read : AccessOperation.Update;
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", operation,
            new DataScope(actor.TenantId, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(scenario != "forbidden", ScopeLevel.Tenant, "synthetic"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var current = new LiffActor(actor.ContactId, actor.TenantId, []);
        var tagged = scenario == "foreign-tag" ? new LiffActor(actor.ContactId, Guid.NewGuid(), []) : current;
        var context = new DefaultHttpContext();
        context.Items[LiffAuthenticationFilter.ActorItemKey] = current;
        context.Request.Headers.IfMatch = host.CreateBlessingEditTag(tagged, 1);
        context.Request.ContentType = "application/json";
        var time = scenario == "bad-time" ? "24:00" : "09:15";
        var body = $$"""{"expectedVersion":1,"attendanceReply":true,"birthdayPush":true,"anniversaryPush":false,"sendTime":"{{time}}","minimumRoleLevel":80,"maximumCount":2}""";
        using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Body = requestBody;
        var result = scenario == "read"
            ? await SettingsEndpoints.ReadBlessingAsync(context, host)
            : await SettingsEndpoints.SaveBlessingAsync(context, host);

        Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        Assert.True(requestBody.CanRead);
        if (scenario == "read")
        {
            var view = Assert.IsType<BlessingSettingsView>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
            Assert.True(view.AttendanceReply);
            Assert.False(view.BirthdayPush);
        }
        if (expectedStatus == 200)
            Assert.Equal(host.CreateBlessingEditTag(current, scenario == "read" ? 1 : 2), context.Response.Headers.ETag);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), scenario == "save" ? Times.Once() : Times.Never());
        lease.Verify(x => x.Dispose(), expectedStatus is 200 or 409 ? Times.Once() : Times.Never());
        lease.Verify(x => x.MarkFaulted(), expectedStatus == 409 ? Times.Once() : Times.Never());
    }

    /// <summary>換 Logo 後以 F5 署名政策與原宮格作業讀回同一提交。其他教會、產品及無版本列皆零交易。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("foreign")]
    [InlineData("non-test")]
    [InlineData("no-version")]
    [InlineData("foreign-product")]
    [InlineData("missing-product")]
    [InlineData("malformed-product")]
    public async Task Settings_LogoChange_NextMessageAndMenuUpdated(string scenario)
    {
        var sdk = Setup("valid", out var actor, out var row);
        row["new_settingkey"] = SettingKeys.ChurchIdentity;
        row["new_value"] = """{"version":1,"value":{"churchName":"測試教會","themeColor":"#2F5F4F"}}""";
        var organization = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var accountId = scenario == "foreign" ? Guid.NewGuid() : actor.TenantId;
        var churchAccount = new Entity("account", accountId)
        {
            RowVersion = scenario == "no-version" ? null : "58",
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(scenario == "non-test" ? 100000000 : 100000001)
        };
        if (scenario != "missing-product")
            churchAccount["new_product"] = scenario switch
            {
                "foreign-product" => "OtherProduct",
                "malformed-product" => new OptionSetValue(100000001),
                _ => "GoodShepherd2"
            };
        sdk.Setup(x => x.Retrieve("account", actor.TenantId, It.IsAny<ColumnSet>()))
            .Returns<string, Guid, ColumnSet>((_, _, columns) =>
            {
                Assert.Contains("new_product", columns.Columns);
                return churchAccount;
            });
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "test"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.Setup(x => x.MarkFaulted());
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var asset = new PublicAsset(
            new Uri($"https://assets.example/assets/GoodShepherd2/{actor.TenantId:N}/aaaaaaaaaaaaaaaa-0123456789abcdef.png"),
            new string('a', 64));
        var operationId = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            var setting = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[1]);
            Assert.Equal(3, transaction.Requests.Count);
            var brand = Assert.IsType<UpdateRequest>(transaction.Requests[2]);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, brand.ConcurrencyBehavior);
            Assert.Equal("58", brand.Target.RowVersion);
            Assert.Equal("account", brand.Target.LogicalName);
            Assert.Equal(actor.TenantId, brand.Target.Id);
            Assert.Equal(asset.Url.AbsoluteUri, brand.Target["new_logourl"]);
            Assert.Single(brand.Target.Attributes);
            using var json = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(setting.Target["new_value"]));
            var value = json.RootElement.GetProperty("value");
            Assert.Equal(asset.Url.AbsoluteUri, value.GetProperty("logoUrl").GetString());
            Assert.Equal(asset.Sha256, value.GetProperty("logoVersion").GetString());
            Assert.Equal(operationId.ToString("N"), value.GetProperty("logoSwapOperationId").GetString());
            Assert.Equal(audit.Target["new_eventid"], Guid.ParseExact(value.GetProperty("logoSwapOperationId").GetString()!, "N").ToString("D"));
            using var before = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit.Target["new_before"]));
            using var after = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit.Target["new_after"]));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, before.RootElement.GetProperty("logoVersion").ValueKind);
            Assert.Equal(asset.Sha256, after.RootElement.GetProperty("logoVersion").GetString());
            Assert.False(after.RootElement.TryGetProperty("logoUrl", out _));
            Assert.False(after.RootElement.TryGetProperty("logoSwapOperationId", out _));
            row["new_value"] = setting.Target["new_value"];
            row["new_settingversion"] = setting.Target["new_settingversion"];
            churchAccount["new_logourl"] = brand.Target["new_logourl"];
            return new ExecuteTransactionResponse();
        });

        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        var liffActor = new LiffActor(actor.ContactId, actor.TenantId, []);
        if (scenario == "valid")
        {
            var committed = await host.SavePublishedLogoAsync(liffActor, asset, operationId, 1, CancellationToken.None);
            Assert.Equal(2, committed.Version);
            lease.Verify(x => x.Dispose(), Times.Once);
            await VerifyCommittedLogoConsumersAsync(sdk, organization, channel, churchAccount, operationId, asset);
        }
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                host.SavePublishedLogoAsync(liffActor, asset, operationId, 1, CancellationToken.None));
        access.VerifyAll();
        lease.Verify(x => x.Dispose(), Times.Once);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), scenario == "valid" ? Times.Once() : Times.Never());
    }

    /// <summary>
    /// 從剛寫入的設定與帳戶讀回下一則訊息的署名，以及同 Channel 原宮格作業的品牌資料。
    /// F5 借用單案合成 SDK，宮格讀回各自借用並歸還租約。沒有傳送訊息或異動宮格。
    /// </summary>
    private static async Task VerifyCommittedLogoConsumersAsync(Mock<IOrganizationService> sdk, Guid organization,
        Guid channel, Entity committedAccount, Guid operation, PublicAsset asset)
    {
        const string product = "GoodShepherd2";
        const string channelKey = "1234";
        var church = committedAccount.Id;
        var account = RoleMenuSyncIntentStoreTests.MakeAllocation(church, channel);
        account["name"] = "測試教會";
        account["new_tenantcode"] = "g201";
        account["new_lifecyclestatus"] = new OptionSetValue(100000003);
        account["new_logourl"] = committedAccount["new_logourl"];
        var slot = account.GetAttributeValue<EntityReference>("new_channelslot").Id;
        sdk.Setup(service => service.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(account);
        sdk.Setup(service => service.Retrieve("new_channelslot", slot, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_channelslot", slot)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_slotstatus"] = new OptionSetValue(100000001),
                ["new_tenant"] = new EntityReference("account", church),
                ["new_channel"] = new EntityReference("new_linechannel", channel)
            });
        sdk.Setup(service => service.Retrieve("new_linechannel", channel, It.IsAny<ColumnSet>()))
            .Returns(new Entity("new_linechannel", channel)
            {
                ["statecode"] = new OptionSetValue(0),
                ["new_channelstatus"] = new OptionSetValue(100000002),
                ["new_product"] = product,
                ["new_channelid"] = channelKey
            });
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query =>
                query.EntityName == "account" && query.Criteria.Conditions.Any(condition =>
                    condition.AttributeName == "accountid" && condition.Values.Contains(church)))))
            .Returns(new EntityCollection([account]));

        using (var membership = new DataverseRecipientMembership(sdk.Object, organization, product))
        {
            var facts = Assert.IsType<TenantPushFacts>(await membership.ReadTenantAsync(
                new PushScope(product, channelKey, church, "外部顯示值", "https://synthetic.invalid/old.png"), default));
            var original = JArray.Parse("""[{"type":"text","text":"合成測試"}]""");
            var nextMessage = Assert.IsType<JObject>(Assert.Single(SenderRules.Apply(original, facts.DisplayName, facts.IconUrl)));
            Assert.Equal("測試教會", (string?)nextMessage["sender"]?["name"]);
            Assert.Equal(asset.Url.AbsoluteUri, (string?)nextMessage["sender"]?["iconUrl"]);
            Assert.Null(Assert.Single(original)["sender"]);
        }

        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(value => value.Service).Returns(sdk.Object);
        lease.Setup(value => value.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(value => value.Acquire(default)).Returns(lease.Object);
        var deployment = new SchedulingOptions(product, organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var menus = new MenuJobChannelAuthority(manager.Object, deployment, new LiffOptions("12345", channelKey, ""));
        var scope = new JobScope(product, organization, church);

        var brand = Assert.IsType<MenuJobBrand>(menus.ReadLogoSwapBrand(scope, channel, operation, default));
        Assert.Equal((church, operation, 2), (brand.ChurchId, brand.OperationId, brand.SettingsVersion));
        Assert.Equal("#2F5F4F", brand.ThemeColor);
        Assert.Equal(asset, brand.Logo);
        Assert.Null(menus.ReadLogoSwapBrand(scope, channel, Guid.NewGuid(), default));
        lease.Verify(value => value.Dispose(), Times.Exactly(2));
    }

    /// <summary>有效 F8 仍須透過同一組織的 SDK 重驗操作者與帳戶。範圍衝突在解析素材及登記前停止。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishChurchLogo_RejectsForeignScopeBeforeAssetRegistration(bool actorMoved)
    {
        var organization = Guid.NewGuid();
        var church = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var actor = new Actor(contact, church, "GoodShepherd2");
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", AccessOperation.Update,
            new DataScope(church, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "synthetic"));
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = organization, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", actorMoved ? Guid.NewGuid() : church)
        });
        sdk.Setup(x => x.Retrieve("account", church, It.IsAny<ColumnSet>())).Returns(new Entity("account", church)
        {
            RowVersion = "58",
            ["statecode"] = new OptionSetValue(0),
            ["new_istenant"] = new OptionSetValue(100000001),
            ["new_istesttenant"] = new OptionSetValue(100000001),
            ["new_product"] = "OtherProduct"
        });
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var registry = new SqlTrackedLogoRegistry(() => throw new InvalidOperationException("意外開始素材登記。"));
        var handler = new LogoChangeHandler(new Mock<IPublicAssetStore>(MockBehavior.Strict).Object);
        var assets = new AssetOptions(Path.GetTempPath(), new Uri("https://assets.example/assets/"));
        var authority = new ChurchLogoReferenceAuthority(manager.Object, organization, assets);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, organization);
        using var source = new MemoryStream();

        Task Run() => host.PublishChurchLogoAsync(new LiffActor(contact, church, []), Guid.NewGuid(), 1,
            source, handler, registry, authority, CancellationToken.None);
        if (actorMoved)
            await Assert.ThrowsAsync<TenantSettingsPermissionDeniedException>(Run);
        else
        {
            var rejection = await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Equal("Logo 帳戶範圍或版本無法確認。", rejection.Message);
        }
        sdk.Verify(x => x.Retrieve("account", church, It.IsAny<ColumnSet>()), actorMoved ? Times.Never() : Times.Once());
        lease.Verify(x => x.Dispose(), Times.Once());
    }

    /// <summary>讀取入口只依 LIFF 教會與 F8 權限，拒絕跨教會權威列並釋放租約。</summary>
    [Theory]
    [InlineData("valid", true, 200)]
    [InlineData("missing", true, 200)]
    [InlineData("valid", false, 403)]
    [InlineData("foreign", true, 0)]
    public async Task ChurchIdentity_ReadUsesOnlyAuthorizedTenant(string scenario, bool allowed, int status)
    {
        var sdk = Setup(scenario, out var actor, out var row);
        row["new_settingkey"] = SettingKeys.ChurchIdentity;
        row["new_value"] = """{"version":1,"value":{"churchName":"測試教會","themeColor":"#2F5F4F","signature":"只供品牌消費端"}}""";
        var org = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = org, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", AccessOperation.Read,
            new DataScope(actor.TenantId, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(allowed, allowed ? ScopeLevel.Tenant : null, "test"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, org);
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString($"?tenantId={Guid.NewGuid():D}");
        context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(actor.ContactId, actor.TenantId, []);

        if (status == 0)
            await Assert.ThrowsAsync<InvalidOperationException>(() => SettingsEndpoints.ReadChurchIdentityAsync(context, host));
        else
        {
            var result = await SettingsEndpoints.ReadChurchIdentityAsync(context, host);
            Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
            if (status == 200)
            {
                var view = Assert.IsType<ChurchIdentityView>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
                Assert.Equal(scenario == "missing" ? 0 : 1, view.Version);
                Assert.Equal(scenario == "missing" ? null : "測試教會", view.ChurchName);
                Assert.Equal(scenario == "missing" ? null : "#2F5F4F", view.ThemeColor);
            }
        }

        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        access.VerifyAll();
        manager.Verify(x => x.Acquire(CancellationToken.None), allowed ? Times.Once() : Times.Never());
        lease.Verify(x => x.Dispose(), allowed ? Times.Once() : Times.Never());
        lease.Verify(x => x.MarkFaulted(), status == 0 ? Times.Once() : Times.Never());
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>經實際入口修改品牌。交易一起保存稽核與換版意圖。重送只讀原版本，同版不同資料維持衝突。</summary>
    [Theory]
    [InlineData("""{"expectedVersion":1,"churchName":"更新教會","themeColor":"#2F5F4F"}""", 200)]
    [InlineData("""{"expectedVersion":1,"churchName":"更新教會","themeColor":"#FFFFFF"}""", 400)]
    [InlineData("""{"expectedVersion":1,"churchName":"更新教會","themeColor":"#2F5F4F","churchId":"caller"}""", 400)]
    [InlineData("""{"expectedVersion":1,"churchName":"甲","churchName":"乙","themeColor":"#2F5F4F"}""", 400)]
    [InlineData("""{"expectedVersion":2,"churchName":"更新教會","themeColor":"#2F5F4F"}""", 409)]
    [InlineData("""{"expectedVersion":1,"churchName":"更新教會","themeColor":"#2F5F4F"}""", 412)]
    public async Task ChurchIdentity_ProtectedEditPreservesLogoAndRejectsBadInput(string body, int expectedStatus)
    {
        var sdk = Setup("valid", out var actor, out var row);
        row["new_settingkey"] = SettingKeys.ChurchIdentity;
        row["new_value"] = """{"version":1,"value":{"churchName":"原教會","themeColor":"#173833","logoVersion":"stored-logo","signature":"教會敬上"}}""";
        var org = Guid.NewGuid();
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = org, ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        });
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            var change = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            var json = Assert.IsType<string>(change.Target["new_value"]);
            Assert.Contains("\"logoVersion\":\"stored-logo\"", json, StringComparison.Ordinal);
            using var setting = System.Text.Json.JsonDocument.Parse(json);
            var value = setting.RootElement.GetProperty("value");
            Assert.Equal("教會敬上", value.GetProperty("signature").GetString());
            Assert.Equal("更新教會", value.GetProperty("churchName").GetString());
            Assert.True(Guid.TryParseExact(value.GetProperty("themeSwapOperationId").GetString(), "N", out var operation));
            Assert.NotEqual(Guid.Empty, operation);
            Assert.Contains("\"themeColor\":\"#2F5F4F\"", json, StringComparison.Ordinal);
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            using var before = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit["new_before"]));
            using var after = System.Text.Json.JsonDocument.Parse(Assert.IsType<string>(audit["new_after"]));
            Assert.Equal("原教會", before.RootElement.GetProperty("churchName").GetString());
            Assert.Equal("#173833", before.RootElement.GetProperty("themeColor").GetString());
            Assert.Equal("更新教會", after.RootElement.GetProperty("churchName").GetString());
            Assert.Equal("#2F5F4F", after.RootElement.GetProperty("themeColor").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, after.RootElement.GetProperty("logoVersion").ValueKind);
            Assert.False(after.RootElement.TryGetProperty("signature", out _));
            Assert.Equal(actor.ContactId, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
            row["new_value"] = json;
            row["new_settingversion"] = 2;
            return new ExecuteTransactionResponse();
        });
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", AccessOperation.Update,
            new DataScope(actor.TenantId, null, null), CancellationToken.None))
            .ReturnsAsync(new AccessDecision(true, ScopeLevel.Tenant, "test"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, org);
        var context = new DefaultHttpContext();
        using var request = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.Body = request;
        context.Request.ContentType = "application/json";
        var liffActor = new LiffActor(actor.ContactId, actor.TenantId, []);
        context.Items[LiffAuthenticationFilter.ActorItemKey] = liffActor;
        var editActor = expectedStatus == 412 ? new LiffActor(actor.ContactId, Guid.NewGuid(), []) : liffActor;
        context.Request.Headers.IfMatch = host.CreateEditTag(editActor, expectedStatus == 409 ? 2 : 1);

        var result = await SettingsEndpoints.SaveChurchIdentityAsync(context, host);

        Assert.Equal(expectedStatus, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
        Assert.True(request.CanRead);
        if (expectedStatus == 200)
        {
            var edit = new ChurchIdentityEdit(1, "更新教會", "#2F5F4F");
            var replay = await host.SaveChurchIdentityAsync(liffActor, edit, default);
            Assert.Equal(2, replay.Version);
            await Assert.ThrowsAsync<TenantSettingVersionConflictException>(() =>
                host.SaveChurchIdentityAsync(liffActor, edit with { ChurchName = "其他送件" }, default));
            await VerifyThemeQueueSurvivesUnrelatedVersionAsync(sdk, manager.Object, host, liffActor, org, row, replay, edit);
        }
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), expectedStatus == 200 ? Times.Once() : Times.Never());
        if (expectedStatus == 412)
            manager.Verify(x => x.Acquire(CancellationToken.None), Times.Never);
    }

    /// <summary>
    /// 用正式的 Channel 與品牌讀取器重現派工前版號前進。新作業會拒絕舊派工，
    /// 同作業則依原 ID 派送一次。測試借用本案 SDK 及 F8 替身，沒有外部排程或 LINE 操作。
    /// </summary>
    private static async Task VerifyThemeQueueSurvivesUnrelatedVersionAsync(Mock<IOrganizationService> sdk,
        IDataverseConnectionManager manager, TenantSettingsHostService host, LiffActor actor, Guid organization,
        Entity row, TenantSettingValue original, ChurchIdentityEdit edit)
    {
        var operation = ChurchLogoRevision.ReadThemeOperation(original).GetValueOrDefault();
        Assert.NotEqual(Guid.Empty, operation);
        var channel = Guid.NewGuid();
        var account = RoleMenuSyncIntentStoreTests.MakeAllocation(actor.TenantId, channel);
        account["new_tenantcode"] = "g201";
        account["new_lifecyclestatus"] = new OptionSetValue(100000003);
        sdk.Setup(service => service.RetrieveMultiple(It.Is<QueryExpression>(query =>
                query.EntityName == "account" && query.Criteria.Conditions.Any(condition =>
                    condition.AttributeName == "accountid" && condition.Values.Contains(actor.TenantId)))))
            .Returns(new EntityCollection([account]));

        // 模擬原設定成功後，另一筆同教會設定先提交。每次只替換要驗證的權威欄位。
        void PublishReadback(int version, Guid themeOperation, string themeColor)
        {
            row["new_settingversion"] = version;
            row["new_value"] = System.Text.Json.JsonSerializer.Serialize(new
            {
                version,
                value = new { churchName = "另更新名稱", themeColor, themeSwapOperationId = themeOperation.ToString("N") }
            });
        }

        var deployment = new SchedulingOptions("GoodShepherd2", organization,
            "Server=synthetic.invalid;Database=GoodShepherd2Platform;Integrated Security=true;Encrypt=true");
        var authority = new MenuJobChannelAuthority(manager, deployment, new LiffOptions("12345", "1234", ""));
        var menus = new Mock<IMenuSetService>(MockBehavior.Strict);
        PublishReadback(3, Guid.NewGuid(), "#2F5F4F");
        await Assert.ThrowsAsync<TenantSettingVersionConflictException>(() =>
            host.QueueChurchThemeSwapAsync(actor, edit, original, authority, menus.Object, default));
        PublishReadback(3, operation, "#173833");
        await Assert.ThrowsAsync<TenantSettingVersionConflictException>(() =>
            host.QueueChurchThemeSwapAsync(actor, edit, original, authority, menus.Object, default));
        PublishReadback(1, operation, "#2F5F4F");
        await Assert.ThrowsAsync<TenantSettingVersionConflictException>(() =>
            host.QueueChurchThemeSwapAsync(actor, edit, original, authority, menus.Object, default));
        menus.VerifyNoOtherCalls();

        PublishReadback(3, operation, "#2F5F4F");
        menus.Setup(service => service.SwapForChurchAsync(It.Is<MenuSetOperationRequest>(request =>
                request.ChannelId == channel && request.ChurchId == actor.TenantId && request.IdempotencyKey == operation), default))
            .ReturnsAsync(operation).Verifiable(Times.Once());
        await host.QueueChurchThemeSwapAsync(actor, edit, original, authority, menus.Object, default);
        menus.Verify();
        menus.VerifyNoOtherCalls();
    }

    /// <summary>以真正的 Host 設定服務驗證 F8 操作與租戶範圍，並確認錯誤組織及拒絕路徑不提交。</summary>
    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public async Task HostSave_EnforcesPermissionAndOrganization(bool allowed, bool tenantScope, bool actualOrgMatches, bool create)
    {
        var sdk = Setup(create ? "missing" : "valid", out var actor, out _);
        var org = Guid.NewGuid();
        var identity = new WhoAmIResponse
        {
            Results = new ParameterCollection
            {
                ["OrganizationId"] = actualOrgMatches ? org : Guid.NewGuid(),
                ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid()
            }
        };
        sdk.Setup(x => x.Execute(It.IsAny<WhoAmIRequest>())).Returns(identity);
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns(new ExecuteTransactionResponse());
        var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
        var operation = create ? AccessOperation.Create : AccessOperation.Update;
        access.Setup(x => x.AuthorizeAsync(actor, "new_tenantsetting", operation, new DataScope(actor.TenantId, null, null),
            CancellationToken.None)).ReturnsAsync(new AccessDecision(allowed, tenantScope ? ScopeLevel.Tenant : ScopeLevel.Self, "test"));
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        lease.SetupGet(x => x.Service).Returns(sdk.Object);
        lease.Setup(x => x.MarkFaulted());
        lease.Setup(x => x.Dispose());
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(x => x.Acquire(CancellationToken.None)).Returns(lease.Object);
        var serverActor = new LiffActor(actor.ContactId, actor.TenantId, []);
        var host = new TenantSettingsHostService(access.Object, manager.Object, TimeProvider.System, org);

        var result = await Record.ExceptionAsync(() => host.SaveAsync(serverActor, SettingKeys.Blessing,
            """{"enabled":true}""", create ? 0 : 1, Guid.NewGuid(), CancellationToken.None));

        access.VerifyAll();
        var authorized = allowed && tenantScope;
        manager.Verify(x => x.Acquire(CancellationToken.None), authorized ? Times.Once() : Times.Never());
        lease.Verify(x => x.Dispose(), authorized ? Times.Once() : Times.Never());
        lease.Verify(x => x.MarkFaulted(), authorized && !actualOrgMatches ? Times.Once() : Times.Never());
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), authorized && actualOrgMatches ? Times.Once() : Times.Never());
        if (!authorized)
            Assert.IsType<TenantSettingsPermissionDeniedException>(result);
        else if (!actualOrgMatches)
            Assert.IsType<InvalidOperationException>(result);
        else
            Assert.Null(result);
    }

    /// <summary>驗證同次交易含正式設定 ID、版本條件與完整前後值，並以已驗 Contact 記錄操作者。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Audit_RecordsBeforeAfter(bool existing)
    {
        var sdk = Setup(existing ? "valid" : "missing", out var actor, out var row);
        var eventId = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero);
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(2, transaction.Requests.Count);
            Entity setting;
            if (existing)
            {
                var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal("42", update.Target.RowVersion);
                Assert.Equal(row.Id, update.Target.Id);
                setting = update.Target;
            }
            else
            {
                setting = Assert.IsType<CreateRequest>(transaction.Requests[0]).Target;
                Assert.NotEqual(Guid.Empty, setting.Id);
                Assert.Equal(actor.TenantId, setting.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal(SettingKeys.Blessing, setting["new_settingkey"]);
            }
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            var version = existing ? 2 : 1;
            Assert.Equal(version, setting["new_settingversion"]);
            Assert.Equal("new_auditentry", audit.LogicalName);
            Assert.Equal(eventId.ToString("D"), audit["new_eventid"]);
            Assert.Equal(setting.Id.ToString("D"), audit["new_recordid"]);
            Assert.Equal(actor.TenantId, audit.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Equal(actor.ContactId, audit.GetAttributeValue<EntityReference>("new_actorcontactid").Id);
            Assert.Equal(at.UtcDateTime, audit["new_at"]);
            Assert.Equal(existing ? "v1" : null, audit.GetAttributeValue<string>("new_before"));
            Assert.Equal(existing ? "v2 enabled=true" : "v1 enabled=true", audit["new_after"]);
            return new ExecuteTransactionResponse();
        });

        var committed = D365TenantSettingsStore.Save(sdk.Object, Guid.NewGuid(), actor, SettingKeys.Blessing,
            """{"enabled":true}""", existing ? 1 : 0, eventId, at, CancellationToken.None);

        Assert.Equal(existing ? 2 : 1, committed.Version);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>違反租戶、唯一性或編輯版本的候選不能發出任何提交。</summary>
    [Theory]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("inactive-key")]
    public void Save_RejectsInvalidSourceBeforeTransaction(string scenario)
    {
        var sdk = Setup(scenario, out var actor, out _);
        Assert.ThrowsAny<InvalidOperationException>(() => D365TenantSettingsStore.Save(sdk.Object, Guid.NewGuid(), actor,
            SettingKeys.Blessing, "{}", 1, Guid.NewGuid(), DateTimeOffset.UtcNow, CancellationToken.None));
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Never);
    }

    /// <summary>注入同步 SDK 失敗，原例外保留且沒有第二次交易嘗試。</summary>
    [Fact]
    public void Save_TransactionFaultIsPreservedWithoutRetry()
    {
        var sdk = Setup("valid", out var actor, out _);
        var failure = new TimeoutException("合成逾時");
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Throws(failure);
        Assert.Same(failure, Assert.Throws<TimeoutException>(() => D365TenantSettingsStore.Save(sdk.Object, Guid.NewGuid(),
            actor, SettingKeys.Blessing, "{}", 1, Guid.NewGuid(), DateTimeOffset.UtcNow, CancellationToken.None)));
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>兩個操作讀到同一 RowVersion 時，合成儲存層只接受第一筆條件更新及其稽核。</summary>
    [Fact]
    public async Task Save_ConcurrentSameVersionCommitsOneSettingAndAudit()
    {
        var sdk = Setup("valid", out var actor, out _);
        var organization = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var committed = 0;
        var rejected = new InvalidOperationException("合成版本競爭");
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            Assert.Equal(2, transaction.Requests.Count);
            var update = Assert.IsType<UpdateRequest>(transaction.Requests[0]);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.Equal("42", update.Target.RowVersion);
            Assert.IsType<CreateRequest>(transaction.Requests[1]);
            if (Interlocked.CompareExchange(ref committed, 1, 0) != 0)
                throw rejected;
            return new ExecuteTransactionResponse();
        });

        var first = Task.Run(() => Record.Exception(() => D365TenantSettingsStore.Save(sdk.Object, organization, actor,
            SettingKeys.Blessing, """{"enabled":true}""", 1, Guid.NewGuid(), at, CancellationToken.None)));
        var second = Task.Run(() => Record.Exception(() => D365TenantSettingsStore.Save(sdk.Object, organization, actor,
            SettingKeys.Blessing, """{"enabled":false}""", 1, Guid.NewGuid(), at, CancellationToken.None)));
        var outcomes = await Task.WhenAll(first, second);

        Assert.Single(outcomes, outcome => outcome is null);
        Assert.Single(outcomes, outcome => ReferenceEquals(outcome, rejected));
        Assert.Equal(1, committed);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Exactly(2));
    }

    /// <summary>原始設定含未列入稽核規則的合成文字時，稽核只保存版本與核定布林欄位。</summary>
    [Fact]
    public void Audit_ExcludesUnmappedSettingText()
    {
        var sdk = Setup("valid", out var actor, out _);
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
        {
            var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
            var audit = Assert.IsType<CreateRequest>(transaction.Requests[1]).Target;
            Assert.Equal("v1", audit["new_before"]);
            Assert.Equal("v2 enabled=false", audit["new_after"]);
            return new ExecuteTransactionResponse();
        });

        D365TenantSettingsStore.Save(sdk.Object, Guid.NewGuid(), actor, SettingKeys.Blessing,
            """{"enabled":false,"extra":"synthetic-private-value"}""", 1, Guid.NewGuid(), DateTimeOffset.UtcNow,
            CancellationToken.None);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()), Times.Once);
    }

    /// <summary>每案獨立配置已發布中繼資料、權威會友及可注入錯誤的設定結果。</summary>
    private static Mock<IOrganizationService> Setup(string scenario, out Actor actor, out Entity row)
    {
        var tenant = Guid.NewGuid();
        var contact = Guid.NewGuid();
        actor = new Actor(contact, tenant, "GoodShepherd2");
        var setting = new Entity("new_tenantsetting", Guid.NewGuid())
        {
            RowVersion = "42",
            ["new_tenantid"] = new EntityReference("account", scenario == "foreign" ? Guid.NewGuid() : tenant),
            ["new_settingkey"] = SettingKeys.Blessing,
            ["new_settingversion"] = scenario == "stale" ? 2 : 1,
            ["new_value"] = scenario == "stale" ? """{"version":2,"value":{}}""" : """{"version":1,"value":{}}"""
        };
        row = setting;
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(x => x.Retrieve("contact", contact, It.IsAny<ColumnSet>())).Returns(new Entity("contact", contact)
        {
            ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = new EntityReference("account", tenant)
        });
        sdk.Setup(x => x.Execute(It.IsAny<RetrieveEntityRequest>())).Returns<OrganizationRequest>(request =>
        {
            var metadataRequest = Assert.IsType<RetrieveEntityRequest>(request);
            Assert.False(metadataRequest.RetrieveAsIfPublished);
            var key = new EntityKeyMetadata
            {
                LogicalName = metadataRequest.LogicalName == "new_tenantsetting" ? "new_ak_tenantsetting" : "new_ak_auditevent",
                KeyAttributes = metadataRequest.LogicalName == "new_tenantsetting"
                    ? ["new_tenantid", "new_settingkey"] : ["new_tenantid", "new_eventid"]
            };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key,
                scenario == "inactive-key" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
            var metadata = new EntityMetadata { LogicalName = metadataRequest.LogicalName };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(metadata, true);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!.SetValue(metadata, new[] { key });
            return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
        });
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(2, query.TopCount);
            Assert.Contains(query.Criteria.Conditions, condition =>
                condition.AttributeName == "new_tenantid" && Equals(Assert.Single(condition.Values), tenant));
            return new EntityCollection(scenario switch { "missing" => [], "duplicate" => [setting, setting], _ => [setting] });
        });
        return sdk;
    }
}
