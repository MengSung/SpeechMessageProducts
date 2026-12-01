/*
檔案整體說明
目的與定位：P7觀察唯讀計數契約，以合成系統作業／trace／待辦保護輸出隱私與不可用資料語意。
主要流程：真reader只能取核定metadata及counts，追蹤例外以安全型別與Plugin型別計數；SDK列含敏感sentinel但回傳JSON不能含名稱、GUID或本文。
資源與隔離：每案獨占假SDK，無網路、真組織或秘密；使用唯讀裝飾器的八個入口防止觀察路徑意外寫入。
決定性斷言：精確數量、trace unavailable不是0、production觀察可用且所有寫入為0。另以合成 SDK 驗證唯讀加密狀態探針只通過精確的空參數型別，拒絕金鑰、變更和偽裝要求，不把離線結果當實機。
*/
using System;
using System.Linq;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Live;
using Xunit;
namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>以實際結果純值驗證counts，欄位本文即使額外返回也不得出現在報告。</summary>
public sealed class ObservationReaderTests
{
    /// <summary>只計核定step與時間窗，其他組件作業不混入；輸出不得含敏感本文或正式記錄GUID。</summary>
    [Fact]
    public void Observe_CountsOnly_NoRecordValuesInOutput()
    {
        using var service = new MemoryOrganization();
        var step = Guid.NewGuid(); var org = Guid.NewGuid(); var now = DateTimeOffset.Parse("2026-11-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        service.Seed(new Entity("organization", org) { ["plugintracelogsetting"] = new OptionSetValue(2) });
        service.Seed(new Entity("asyncoperation", Guid.NewGuid()) { ["owningextensionid"] = new EntityReference("sdkmessageprocessingstep", step),
            ["statecode"] = new OptionSetValue(3), ["statuscode"] = new OptionSetValue(31), ["createdon"] = now.UtcDateTime, ["message"] = "SENTINEL-SECRET-BODY" });
        service.Seed(new Entity("asyncoperation", Guid.NewGuid()) { ["owningextensionid"] = new EntityReference("sdkmessageprocessingstep", Guid.NewGuid()),
            ["statecode"] = new OptionSetValue(3), ["statuscode"] = new OptionSetValue(31), ["createdon"] = now.UtcDateTime });
        service.Seed(new Entity("new_outboundtask", Guid.NewGuid()) { ["new_type"] = new OptionSetValue(100000003), ["new_taskstatus"] = new OptionSetValue(100000003), ["createdon"] = now.AddMinutes(-40).UtcDateTime, ["new_payload"] = "SENTINEL-SECRET-BODY" });
        var report = ObservationReader.Read(service, "production", org, now.AddHours(-1), now, new[] { new ObservationStep(step, "Synthetic.Type") }, Array.Empty<Guid>(), true);
        Assert.Equal(1, Assert.Single(report.Steps).Failed);
        Assert.Equal(1, Assert.Single(report.Tasks).Count);
        Assert.DoesNotContain("SENTINEL", JsonSerializer.Serialize(report), StringComparison.Ordinal);
        Assert.DoesNotContain(step.ToString("D"), JsonSerializer.Serialize(report), StringComparison.Ordinal);
        Assert.Empty(service.Writes);
    }

    /// <summary>production不受測試種別限制；唯讀wrapper所有寫入及未知Execute都直接拒絕。</summary>
    [Fact]
    public void Observe_ProductionAllowed_ReadOnlyNoWrites()
    {
        using var service = new MemoryOrganization();
        var org = Guid.NewGuid();
        service.Seed(new Entity("organization", org) { ["plugintracelogsetting"] = new OptionSetValue(0) });
        var now = DateTimeOffset.Parse("2026-11-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var report = ObservationReader.Read(service, "production", org, now.AddMinutes(-1), now, Array.Empty<ObservationStep>(), Array.Empty<Guid>(), true);
        Assert.True(report.MutualExclusionPassed);
        Assert.Empty(service.Writes);
        var wrapper = new ReadOnlyOrganizationService(service);
        Assert.Throws<InvalidOperationException>(() => wrapper.Create(new Entity("account")));
        Assert.Throws<InvalidOperationException>(() => wrapper.Execute(new OrganizationRequest("SetState")));
    }

    /// <summary>
    /// 注入布林狀態與未核定的通用同名、金鑰讀取及設定訊息。只有無參數的正式 SDK 狀態要求可抵達合成傳輸，且恰好一次。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Observe_EncryptionStatus_AllowsOnlyTypedParameterlessRead(bool active)
    {
        var transport = new EncryptionStatusTransport(active);
        var wrapper = new ReadOnlyOrganizationService(transport);
        Assert.Throws<InvalidOperationException>(() => wrapper.Execute(new OrganizationRequest("IsDataEncryptionActive")));
        Assert.Throws<InvalidOperationException>(() => wrapper.Execute(new RetrieveDataEncryptionKeyRequest()));
        Assert.Throws<InvalidOperationException>(() => wrapper.Execute(new SetDataEncryptionKeyRequest()));
        var unexpectedParameter = new IsDataEncryptionActiveRequest { Parameters = { ["Synthetic"] = true } };
        Assert.Throws<InvalidOperationException>(() => wrapper.Execute(unexpectedParameter));
        var unexpectedName = new IsDataEncryptionActiveRequest { RequestName = "SetDataEncryptionKey" };
        Assert.Throws<InvalidOperationException>(() => wrapper.Execute(unexpectedName));

        var result = Assert.IsType<IsDataEncryptionActiveResponse>(wrapper.Execute(new IsDataEncryptionActiveRequest()));
        Assert.Equal(active, result.IsActive);
        Assert.Equal(1, transport.StatusCalls);
    }

    /// <summary>單一合成案例持有的傳輸，僅回覆指定布林值，沒有連線、背景工作或需釋放的外部資源。</summary>
    private sealed class EncryptionStatusTransport(bool active) : IOrganizationService
    {
        /// <summary>本案例已收的實際狀態要求次數，供檢查其他 SDK 呼叫未穿透。</summary>
        internal int StatusCalls { get; private set; }

        /// <summary>獨立核對正式訊息名稱和空參數，回傳狀態而不保存要求或傳出金鑰。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Assert.IsType<IsDataEncryptionActiveRequest>(request);
            Assert.Equal("IsDataEncryptionActive", request.RequestName);
            Assert.Empty(request.Parameters);
            StatusCalls++;
            return new IsDataEncryptionActiveResponse { Results = { ["IsActive"] = active } };
        }

        /// <summary>收到建立要求表示唯讀邊界失敗。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>此狀態查詢不需要讀取業務列。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        /// <summary>此狀態查詢不需要讀取業務集合。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();
        /// <summary>收到更新要求表示唯讀邊界失敗。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>收到刪除要求表示唯讀邊界失敗。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>此傳輸不允許建立關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>此傳輸不允許解除關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }

    /// <summary>trace關閉為null與available=false；開啟且查詢成功的空結果才是available=true／0。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(2, true)]
    public void Observe_TraceUnavailable_ReportsNoDataNotZero(int setting, bool available)
    {
        using var service = new MemoryOrganization(); var org = Guid.NewGuid();
        service.Seed(new Entity("organization", org) { ["plugintracelogsetting"] = new OptionSetValue(setting) });
        var now = DateTimeOffset.Parse("2026-11-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var report = ObservationReader.Read(service, "test", org, now.AddMinutes(-1), now, Array.Empty<ObservationStep>(), Array.Empty<Guid>(), true);
        Assert.Equal(available, report.TraceAvailable);
        Assert.Equal(available ? 0 : (int?)null, report.TraceExceptions);
    }

    /// <summary>
    /// 注入兩種例外型別與兩個Plugin型別，報告依型別組合計數且絕不保留trace本文；
    /// 合成唯讀SDK由本測試獨占，斷言trace rows不造成寫入。
    /// </summary>
    [Fact]
    public void Observe_TraceExceptions_ReportsTypeNameCountsWithoutMessages()
    {
        const string sensitiveBody = "SENSITIVE-TRACE-MESSAGE";
        using var service = new MemoryOrganization();
        var organizationId = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-11-21T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        service.Seed(new Entity("organization", organizationId)
        {
            ["plugintracelogsetting"] = new OptionSetValue(2)
        });
        service.Seed(new Entity("plugintracelog", Guid.NewGuid())
        {
            ["typename"] = "Synthetic.PluginA",
            ["createdon"] = now.UtcDateTime,
            ["exceptiondetails"] = "System.InvalidOperationException: " + sensitiveBody
        });
        service.Seed(new Entity("plugintracelog", Guid.NewGuid())
        {
            ["typename"] = "Synthetic.PluginA",
            ["createdon"] = now.UtcDateTime,
            ["exceptiondetails"] = "System.InvalidOperationException: another private message"
        });
        service.Seed(new Entity("plugintracelog", Guid.NewGuid())
        {
            ["typename"] = "Synthetic.PluginB",
            ["createdon"] = now.UtcDateTime,
            ["exceptiondetails"] = "System.TimeoutException: private timeout message"
        });

        var report = ObservationReader.Read(service, "test", organizationId, now.AddMinutes(-1), now,
            Array.Empty<ObservationStep>(), Array.Empty<Guid>(), true, ["Synthetic.PluginA", "Synthetic.PluginB"]);
        var json = JsonSerializer.Serialize(report);

        Assert.Contains("System.InvalidOperationException", json, StringComparison.Ordinal);
        Assert.Contains("Synthetic.PluginA", json, StringComparison.Ordinal);
        Assert.Contains("System.TimeoutException", json, StringComparison.Ordinal);
        Assert.Contains("Synthetic.PluginB", json, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveBody, json, StringComparison.Ordinal);
        Assert.DoesNotContain("private message", json, StringComparison.Ordinal);
        Assert.Empty(service.Writes);
    }
}
