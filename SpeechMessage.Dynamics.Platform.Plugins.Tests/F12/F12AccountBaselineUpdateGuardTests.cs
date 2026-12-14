/*
檔案整體說明
目的與定位：以 net48 宿主執行受限 F12 的真 net462 帳戶更新守門，防止彩排基準保留識別或唯一影子代碼經一般 Update 被偽造或清除。
主要流程：在正確同步平台內容及合成 Account 更新中插入新值、覆寫值、同值、明示 null、大小寫別名或偽造父內容，逐一要求固定拒絕。正常更新與只帶確認旗標的更新不得被改寫；錯組織、階段、目標與主鍵一律拒絕。
使用邊界與維護：測試擁有每個可變實體及 Moq 平台替身，只給守門當次 context。任何多餘服務要求都會由嚴格替身拒絕，無連線或持久資源。證明離線入口行為及父動作、兩個守門的公開型別，註冊與實機路徑另驗。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.F12.Plugins;
using SpeechMessage.Dynamics.Platform.Plugins.F12;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.F12;

/// <summary>保護只可由核定同交易建戶建立的基準識別、唯一影子代碼及一般更新相容性。</summary>
public sealed class F12AccountBaselineUpdateGuardTests
{
    /// <summary>不接受保留欄的任何明示輸入。原值、型別與父身分皆不能成為例外。</summary>
    [Theory]
    [InlineData("insert")]
    [InlineData("overwrite")]
    [InlineData("unchanged")]
    [InlineData("clear")]
    [InlineData("foreign-type")]
    [InlineData("alias")]
    [InlineData("parent")]
    public void RejectsAnyExplicitBaselineMutation(string variant)
    {
        var target = Account();
        var context = Context(target);
        var column = F12AccountCreation.RehearsalBaseline;
        var original = target.Id.ToString("D");
        if (variant is "overwrite" or "unchanged" or "clear")
            context.SetupGet(value => value.PreEntityImages).Returns(new EntityImageCollection
            {
                ["Before"] = new Entity("account", target.Id) { [column] = original },
            });
        if (variant == "parent")
        {
            var parent = Context(target);
            parent.SetupGet(value => value.MessageName).Returns(F12ParentRequest.CreateMessage);
            context.SetupGet(value => value.ParentContext).Returns(parent.Object);
        }

        target[variant == "alias" ? column.ToUpperInvariant() : column] = variant switch
        {
            "clear" => null,
            "foreign-type" => true,
            "overwrite" => Guid.NewGuid().ToString("D"),
            _ => original,
        };

        var error = Assert.Throws<InvalidPluginExecutionException>(() => Execute(context));
        Assert.Equal("GS2_F12_BASELINE_UPDATE_REJECTED", error.Message);
    }

    /// <summary>同一帳戶的唯一影子代碼只可在受限子 Create 建立，明示寫入、清除或別名都須在 SDK 服務前拒絕。</summary>
    [Theory]
    [InlineData("new_f12protectedcode", "g115")]
    [InlineData("new_f12protectedcode", null)]
    [InlineData("NEW_F12PROTECTEDCODE", "g116")]
    public void RejectsAnyExplicitShadowCodeMutation(string column, string? value)
    {
        var target = Account();
        target[column] = value;
        var context = Context(target);
        context.SetupGet(entry => entry.PreEntityImages).Returns(new EntityImageCollection
        {
            ["Before"] = new Entity("account", target.Id) { [F12AccountCreation.ProtectedCode] = "g115" },
        });

        var error = Assert.Throws<InvalidPluginExecutionException>(() => Execute(context));
        Assert.Equal("GS2_F12_BASELINE_UPDATE_REJECTED", error.Message);
    }

    /// <summary>一般更新只借用 Target 檢查，確保欄位與輸出均原樣。</summary>
    [Fact]
    public void AllowsOrdinaryUpdateWithoutMutatingTarget()
    {
        var target = Account();
        var context = Context(target);

        Execute(context);

        var attribute = Assert.Single(target.Attributes);
        Assert.Equal("name", attribute.Key);
        Assert.Equal("合成教會", attribute.Value);
    }

    /// <summary>確認工序的稽核旗標 CAS 不寫專用識別，因此同步守門須讓原欄位繼續交給 SDK。</summary>
    [Fact]
    public void AllowsConfirmationFlagUpdateWithoutChangingTarget()
    {
        var flag = new OptionSetValue(100000001);
        var target = new Entity("account", Guid.NewGuid()) { ["new_istesttenant"] = flag, RowVersion = "37" };

        Execute(Context(target));

        var attribute = Assert.Single(target.Attributes);
        Assert.Equal("new_istesttenant", attribute.Key);
        Assert.Same(flag, attribute.Value);
        Assert.Equal("37", target.RowVersion);
    }

    /// <summary>非核定測試組織或錯工作步驟均拒絕，避免把錯註冊當作可用守門。</summary>
    [Theory]
    [InlineData("organization-id")]
    [InlineData("organization-name")]
    [InlineData("stage")]
    [InlineData("async")]
    [InlineData("transaction")]
    [InlineData("message")]
    [InlineData("entity")]
    [InlineData("target")]
    [InlineData("identity")]
    public void RejectsUnexpectedPipelineBeforeOrdinaryUpdate(string variant)
    {
        var target = Account();
        var context = Context(target);
        switch (variant)
        {
            case "organization-id": context.SetupGet(value => value.OrganizationId).Returns(Guid.NewGuid()); break;
            case "organization-name": context.SetupGet(value => value.OrganizationName).Returns("association"); break;
            case "stage": context.SetupGet(value => value.Stage).Returns(10); break;
            case "async": context.SetupGet(value => value.Mode).Returns(1); break;
            case "transaction": context.SetupGet(value => value.IsInTransaction).Returns(false); break;
            case "message": context.SetupGet(value => value.MessageName).Returns("Create"); break;
            case "entity": context.SetupGet(value => value.PrimaryEntityName).Returns("contact"); break;
            case "target": context.SetupGet(value => value.InputParameters).Returns(new ParameterCollection()); break;
            case "identity": context.SetupGet(value => value.PrimaryEntityId).Returns(Guid.NewGuid()); break;
        }

        Assert.Throws<InvalidPluginExecutionException>(() => Execute(context));
    }

    /// <summary>以已建置的產品 DLL 核對公開入口，確保未變動既有 F3 與 C-019 組件身分。</summary>
    [Fact]
    public void DedicatedAssemblyExportsOnlyParentAndGuardCandidates()
    {
        var type = typeof(F12AccountBaselineUpdateGuardPlugin);
        Assert.Equal("SpeechMessage.Dynamics.F12.Plugins", type.Assembly.GetName().Name);
        Assert.Equal(new[] { type, typeof(F12AccountCreateGuardPlugin), typeof(F12ParentV2Plugin) },
            type.Assembly.GetExportedTypes().OrderBy(entry => entry.Name, StringComparer.Ordinal));
        Assert.Equal(type.Assembly, typeof(F12ReservationAction).Assembly);
        Assert.True(typeof(IPlugin).IsAssignableFrom(type));
    }

    /// <summary>外掛唯一可取得本次平台 context，無授權服務、外部 SDK 或需要交還的資源。</summary>
    private static void Execute(Mock<IPluginExecutionContext> context)
    {
        var services = new Mock<IServiceProvider>(MockBehavior.Strict);
        services.Setup(value => value.GetService(typeof(IPluginExecutionContext))).Returns(context.Object);
        new F12AccountBaselineUpdateGuardPlugin().Execute(services.Object);
    }

    /// <summary>建立獨立測試帳戶及可通過的一般更新欄，識別皆由本地測試產生。</summary>
    private static Entity Account() => new("account", Guid.NewGuid()) { ["name"] = "合成教會" };

    /// <summary>提供同組織同步更新原始內容，單案可變更一個條件，無可用 SDK 連線。</summary>
    private static Mock<IPluginExecutionContext> Context(Entity target)
    {
        var context = new Mock<IPluginExecutionContext>();
        context.SetupGet(value => value.OrganizationName).Returns("goodshepherd20");
        context.SetupGet(value => value.OrganizationId).Returns(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"));
        context.SetupGet(value => value.MessageName).Returns("Update");
        context.SetupGet(value => value.Mode).Returns(0);
        context.SetupGet(value => value.Stage).Returns(20);
        context.SetupGet(value => value.IsInTransaction).Returns(true);
        context.SetupGet(value => value.PrimaryEntityName).Returns("account");
        context.SetupGet(value => value.PrimaryEntityId).Returns(target.Id);
        context.SetupGet(value => value.InputParameters).Returns(new ParameterCollection { ["Target"] = target });
        return context;
    }
}
