/*
檔案整體說明

目的與定位：保護 G1 教會業務實體的 D365 同步租戶參照守門器，避免 Create 缺失租戶及 Update 清空或轉移既有租戶。
主要功能與流程：使用 Moq 合成 IServiceProvider 與 IPluginExecutionContext，直接呼叫真正 Platform Plugin。測試 Create 的帳號 lookup 形狀、Update 的稀疏 Target／PreImage 差分、固定實體與事件階段，並驗成功路徑不讀寫資料。C-035 另覆蓋付款方式必填與更新時不可變。
信任邊界與生命週期：僅使用合成 GUID 和記憶體物件，不連線 D365、不建立組織服務、不共享可變狀態；每案例獨占 context、Target、PreImage 及 service provider，結束由測試框架回收。
故障注入與決定性斷言：以缺值、null、錯型別、錯誤 lookup logical name、空 ID、錯 PreImage、不同 account、未知實體、錯 message/stage/mode 逐一注入，斷言 fail closed。合法同租戶更新與正常 Create 通過，訊息不含測試 ID。
驗證邊界：這些測試只證明外掛本體的離線行為；不證明註冊清單、D365 PreImage 支援、直接 SDK 實機拒絕或資源清理。
*/
using System;
using Microsoft.Xrm.Sdk;
using Moq;
using SpeechMessage.Dynamics.Platform.Plugins.ChannelPool;
using SpeechMessage.Dynamics.Platform.Guards;
using Xunit;

namespace SpeechMessage.Dynamics.Platform.Plugins.Tests.TenantReferences;

/// <summary>對真正同步 Plugin 注入合成事件與映像，確認守門拒絕和無資料 I/O 行為。</summary>
public sealed class TenantReferenceGuardPluginTests
{
    private const string EntityName = "new_memberinvite";
    private const string ImageAlias = "TenantBefore";

    /// <summary>缺值、null、錯型別及錯 lookup table 都在 Plugin 入口直接拒絕。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("wrong-type")]
    [InlineData("wrong-table")]
    [InlineData("empty-id")]
    public void Create_InvalidTenantReference_IsRejected(string fault)
    {
        var tenantId = Guid.NewGuid();
        var target = new Entity(EntityName);
        if (fault == "null") target["new_tenantid"] = null;
        if (fault == "wrong-type") target["new_tenantid"] = tenantId.ToString("D");
        if (fault == "wrong-table") target["new_tenantid"] = new EntityReference("contact", tenantId);
        if (fault == "empty-id") target["new_tenantid"] = new EntityReference("account", Guid.Empty);

        var exception = Assert.Throws<InvalidPluginExecutionException>(() =>
            Execute("Create", target, preImage: null));

        Assert.DoesNotContain(tenantId.ToString("D"), exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>非空 account reference 可通過 Create，不建立 organization service 或讀取資料。</summary>
    [Fact]
    public void Create_ValidTenantReference_IsAcceptedWithoutDataAccess()
    {
        var target = new Entity(EntityName)
        {
            ["new_tenantid"] = new EntityReference("account", Guid.NewGuid())
        };

        Execute("Create", target, preImage: null);

    }

    /// <summary>Update 改變 tenant 時必須提供可配對的原列映像，且新舊 account ID 相同。</summary>
    [Theory]
    [InlineData("missing-image")]
    [InlineData("wrong-image-id")]
    [InlineData("wrong-image-entity")]
    [InlineData("missing-original")]
    [InlineData("wrong-original-type")]
    [InlineData("wrong-original-table")]
    [InlineData("empty-original-id")]
    [InlineData("changed-tenant")]
    public void Update_InvalidOriginalOrChangedTenant_IsRejected(string fault)
    {
        var oldTenant = new EntityReference("account", Guid.NewGuid());
        var newTenant = fault == "changed-tenant"
            ? new EntityReference("account", Guid.NewGuid())
            : new EntityReference("account", oldTenant.Id);
        var target = new Entity(EntityName, Guid.NewGuid())
        {
            ["new_tenantid"] = newTenant
        };
        var image = fault switch
        {
            "missing-image" => null,
            "wrong-image-id" => new Entity(EntityName, Guid.NewGuid()) { ["new_tenantid"] = oldTenant },
            "wrong-image-entity" => new Entity("contact", target.Id) { ["new_tenantid"] = oldTenant },
            "missing-original" => new Entity(EntityName, target.Id),
            "wrong-original-type" => new Entity(EntityName, target.Id) { ["new_tenantid"] = oldTenant.Id.ToString("D") },
            "wrong-original-table" => new Entity(EntityName, target.Id) { ["new_tenantid"] = new EntityReference("contact", oldTenant.Id) },
            "empty-original-id" => new Entity(EntityName, target.Id) { ["new_tenantid"] = new EntityReference("account", Guid.Empty) },
            _ => new Entity(EntityName, target.Id) { ["new_tenantid"] = oldTenant }
        };

        Assert.Throws<InvalidPluginExecutionException>(() => Execute("Update", target, image));
    }

    /// <summary>Target 不含 new_tenantid 時不變更租戶；映像須有效，且真正過濾器只在該欄位變更時呼叫。</summary>
    [Fact]
    public void Update_SparseTargetWithoutTenant_IsNoOp()
    {
        var id = Guid.NewGuid();
        var image = new Entity(EntityName, id)
        {
            ["new_tenantid"] = new EntityReference("account", Guid.NewGuid())
        };

        Execute("Update", new Entity(EntityName, id), image);

    }

    /// <summary>同一 account lookup 的合法更新可通過，Target 與原映像仍為各自獨立物件。</summary>
    [Fact]
    public void Update_SameTenantReference_IsAccepted()
    {
        var id = Guid.NewGuid();
        var target = new Entity(EntityName, id);
        var original = new EntityReference("account", Guid.NewGuid());
        target["new_tenantid"] = new EntityReference(original.LogicalName, original.Id);
        var image = new Entity(EntityName, id) { ["new_tenantid"] = original };

        Execute("Update", target, image);

    }

    /// <summary>Plugin 只在精確同步 PreValidation Create／Update 與清單實體執行。</summary>
    [Theory]
    [InlineData("other-entity", "Create", 10, 0)]
    [InlineData("new_memberinvite", "Delete", 10, 0)]
    [InlineData("new_memberinvite", "Create", 20, 0)]
    [InlineData("new_memberinvite", "Create", 10, 1)]
    public void Execute_WrongScopeOrPipeline_IsRejected(string entity, string message, int stage, int mode)
    {
        var target = new Entity(entity)
        {
            ["new_tenantid"] = new EntityReference("account", Guid.NewGuid())
        };

        Assert.Throws<InvalidPluginExecutionException>(() =>
            Execute(message, target, preImage: null, configuredEntity: EntityName, stage: stage, mode: mode));

    }

    /// <summary>外部直接傳入的實體名不能逃離註冊設定的單一目標。</summary>
    [Fact]
    public void Constructor_RejectsUnknownConfiguredEntity()
    {
        Assert.Throws<InvalidPluginExecutionException>(() => CreatePlugin("account"));
        Assert.Throws<InvalidPluginExecutionException>(() => CreatePlugin("new_"));
        Assert.Throws<InvalidPluginExecutionException>(() => CreatePlugin("new_memberinvite;new_memberdraft"));
        Assert.Throws<InvalidPluginExecutionException>(() => new TenantReferenceGuardPlugin("new_memberinvite"));
        Assert.Throws<InvalidPluginExecutionException>(() => new TenantReferenceGuardPlugin("{\"entity\":\"}"));
        Assert.Throws<InvalidPluginExecutionException>(() => new TenantReferenceGuardPlugin("{\"entity\":\"new_memberinvite\",\"tenant\":\"new_other\"}"));
    }

    /// <summary>付款意圖即使租戶合法，建立時缺少選項或超出核准的兩種付款方式仍拒絕。</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(100000000, true)]
    [InlineData(100000001, true)]
    [InlineData(100000002, false)]
    public void PaymentIntent_Create_Requires_Approved_Activation_Mode(int? option, bool allowed)
    {
        const string paymentIntent = "new_paymentintent";
        var target = new Entity(paymentIntent)
        {
            ["new_tenantid"] = new EntityReference("account", Guid.NewGuid())
        };
        if (option is { } selected) target["new_activationmode"] = new OptionSetValue(selected);

        if (allowed) Execute("Create", target, null, paymentIntent);
        else Assert.Throws<InvalidPluginExecutionException>(() => Execute("Create", target, null, paymentIntent));
    }

    /// <summary>狀態回呼可保留原方式，清空或覆寫方式一律拒絕，稀疏 Target 可照常更新其他欄。</summary>
    [Theory]
    [InlineData("sparse", true)]
    [InlineData("same", true)]
    [InlineData("different", false)]
    [InlineData("clear", false)]
    [InlineData("no-image", false)]
    public void PaymentIntent_Update_Protects_Original_Activation_Mode(string mode, bool allowed)
    {
        const string paymentIntent = "new_paymentintent";
        var id = Guid.NewGuid();
        var target = new Entity(paymentIntent, id) { ["new_intentstatus"] = new OptionSetValue(100000002) };
        if (mode != "sparse")
            target["new_activationmode"] = mode == "clear" ? null :
                new OptionSetValue(mode == "different" ? 100000001 : 100000000);

        var before = mode == "no-image" ? null : new Entity(paymentIntent, id)
        {
            ["new_activationmode"] = new OptionSetValue(100000000)
        };

        if (allowed) Execute("Update", target, before, paymentIntent);
        else Assert.Throws<InvalidPluginExecutionException>(() => Execute("Update", target, before, paymentIntent));
    }

    /// <summary>以當案合成上下文呼叫真外掛，禁止建立資料服務。</summary>
    private static void Execute(string message, Entity target, Entity? preImage,
        string configuredEntity = EntityName, int stage = 10, int mode = 0)
    {
        var context = new Mock<IPluginExecutionContext>(MockBehavior.Strict);
        context.SetupGet(value => value.MessageName).Returns(message);
        context.SetupGet(value => value.Stage).Returns(stage);
        context.SetupGet(value => value.Mode).Returns(mode);
        context.SetupGet(value => value.PrimaryEntityName).Returns(target.LogicalName);
        context.SetupGet(value => value.PrimaryEntityId).Returns(target.Id);
        context.SetupGet(value => value.InputParameters)
            .Returns(new ParameterCollection { ["Target"] = target });
        var images = new EntityImageCollection();
        if (preImage is not null) images[ImageAlias] = preImage;
        context.SetupGet(value => value.PreEntityImages).Returns(images);

        var provider = new Mock<IServiceProvider>(MockBehavior.Strict);
        provider.Setup(value => value.GetService(typeof(IPluginExecutionContext))).Returns(context.Object);

        CreatePlugin(configuredEntity).Execute(provider.Object);

        provider.Verify(value => value.GetService(typeof(IPluginExecutionContext)), Times.Once);
    }

    /// <summary>測試以部署工具的固定單欄 JSON 外形建立外掛，驗證註冊內容可直通真建構式。</summary>
    private static TenantReferenceGuardPlugin CreatePlugin(string entity) => new("{\"entity\":\"" + entity + "\"}");
}
