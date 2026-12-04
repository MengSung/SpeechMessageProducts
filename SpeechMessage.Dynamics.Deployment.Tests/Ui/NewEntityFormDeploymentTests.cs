/*
檔案整體說明

目的與定位：驗證線 C 新實體主表單部署 helper 只建立 systemform 並以正式 SDK 身份加入核准 UI solution。
主要功能與流程：每案以合成 IOrganizationService 記錄 Create 欄位與 AddSolutionComponentRequest，故障控制可注入方案納入錯誤；測試檢查 type=2、objecttypecode、name、FormXml、type 60、固定 solution 名稱與 SDK 回傳 ID。
依賴與隔離：服務替身只在單一測試案例存活，不讀 User Secrets、不連接 D365、不持有 client、檔案或背景工作；每個案例使用固定合成 ID，沒有跨案例可變狀態。
受保護契約與故障注入：測試確認建立後用 SDK ID 納入方案、取消在首寫前零 request、AddSolutionComponent 故障原樣傳遞且不回傳成功 ID。
決定性斷言與清理：每案精確比對 request 數量、型別、欄位及身份；純記憶體替身沒有外部資源或 Dispose 責任。測試通過只證明離線 SDK request 形狀，不代表組織已建立或發布表單。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Ui;

/// <summary>以專屬合成服務驗證新實體 systemform 建立與 solution 納入契約。</summary>
public sealed class NewEntityFormDeploymentTests
{
    private static readonly Guid FormId = Guid.Parse("9a21a357-c251-4822-b05d-c99cc76f7f33");

    /// <summary>建立主表單需使用核定名稱與 XML，並將 SDK 回傳的正式 ID 以 component type 60 納入 UI solution。</summary>
    [Fact]
    public void CreateAndInclude_UsesSdkIdAndFormComponentType()
    {
        var service = new FormService(FormId);
        var manifest = Form();

        var result = NewEntityFormDeployment.CreateAndInclude(service, manifest, "<form />", CancellationToken.None);

        Assert.Equal(FormId, result);
        var created = Assert.Single(service.Created);
        Assert.Equal("new_example", created.GetAttributeValue<string>("objecttypecode"));
        Assert.Equal("一般資料", created.GetAttributeValue<string>("name"));
        Assert.Equal(2, created.GetAttributeValue<OptionSetValue>("type")?.Value);
        Assert.Equal("<form />", created.GetAttributeValue<string>("formxml"));
        var request = Assert.IsType<AddSolutionComponentRequest>(Assert.Single(service.Executed));
        Assert.Equal(60, request.ComponentType);
        Assert.Equal(FormId, request.ComponentId);
        Assert.Equal("SpeechMessagePlatformUi", request.SolutionUniqueName);
        Assert.False(request.AddRequiredComponents);
    }

    /// <summary>呼叫端已取消時必須在任何 D365 SDK request 前退出，避免建立孤兒表單。</summary>
    [Fact]
    public void CreateAndInclude_CancelledBeforeEntry_PerformsNoSdkRequest()
    {
        var service = new FormService(FormId);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => NewEntityFormDeployment.CreateAndInclude(
            service, Form(),
            "<form />", cancellation.Token));

        Assert.Empty(service.Created);
        Assert.Empty(service.Executed);
    }

    /// <summary>方案納入失敗不得被吞掉或回報成功；保留原例外物件供上層記錄同一失敗事件。</summary>
    [Fact]
    public void CreateAndInclude_SolutionFailure_PropagatesOriginalException()
    {
        var failure = new InvalidOperationException("synthetic include failure");
        var service = new FormService(FormId, failure);

        var actual = Assert.Throws<InvalidOperationException>(() => NewEntityFormDeployment.CreateAndInclude(
            service, Form(),
            "<form />", CancellationToken.None));

        Assert.Same(failure, actual);
        Assert.Single(service.Created);
        Assert.Single(service.Executed);
    }

    /// <summary>每案例專屬的合成 SDK 邊界；只接受預期 Create 與 type 60 solution component request。</summary>
    private sealed class FormService : IOrganizationService
    {
        private readonly Guid formId;
        private readonly Exception? includeFailure;

        /// <summary>建立本案例固定 SDK 回應及可選的方案納入故障。</summary>
        internal FormService(Guid formId, Exception? includeFailure = null)
        {
            this.formId = formId;
            this.includeFailure = includeFailure;
        }

        /// <summary>由合成 SDK Create 呼叫建立的深拷貝列，避免 caller 後續修改掩蓋 request 內容。</summary>
        internal List<Entity> Created { get; } = new();

        /// <summary>由合成 SDK 收到的 operation-local solution request。</summary>
        internal List<OrganizationRequest> Executed { get; } = new();

        /// <summary>記錄唯一允許的 AddSolutionComponent request，或注入同一原例外。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Executed.Add(request);
            if (includeFailure is not null) throw includeFailure;
            if (request is not AddSolutionComponentRequest { ComponentType: 60, ComponentId: var id } || id != formId)
                throw new InvalidDataException("Unexpected synthetic deployment request.");
            return new AddSolutionComponentResponse();
        }

        /// <summary>只接受 systemform Create 並回傳本案例正式合成 ID。</summary>
        public Guid Create(Entity entity)
        {
            if (entity.LogicalName != "systemform")
                throw new InvalidDataException("Unexpected synthetic create entity.");
            var copy = new Entity(entity.LogicalName, formId);
            copy.Attributes.AddRange(entity.Attributes);
            Created.Add(copy);
            return formId;
        }

        /// <summary>此 helper 不更新表單或既有元件。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();

        /// <summary>此 helper 不刪除任何列。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();

        /// <summary>此 helper 不查詢單筆列。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();

        /// <summary>此 helper 不執行一般列查詢。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();

        /// <summary>此 helper 不建立資料列關聯。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship,
            EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        /// <summary>此 helper 不移除資料列關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship,
            EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }

    /// <summary>建立單一 tab／section 的合成新實體 manifest，欄位清單只有主要名稱欄。</summary>
    private static FormManifest Form() => new()
    {
        Entity = "new_example",
        Name = "一般資料",
        Tabs =
        [
            new FormTabManifest
            {
                Name = "general",
                Label = "一般資料",
                Sections =
                [
                    new FormSectionManifest
                    {
                        Name = "details",
                        Label = "詳細資料",
                        Columns = 1,
                        Attributes = ["new_name"]
                    }
                ]
            }
        ]
    };
}
