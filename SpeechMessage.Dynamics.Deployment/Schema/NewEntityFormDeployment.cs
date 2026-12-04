/*
檔案整體說明

目的與定位：本檔是新實體主表單的最小 SDK 寫入邊界，供 UiViewDeployment 在完成規劃後建立 systemform 並加入 SpeechMessagePlatformUi。
主要功能與流程：呼叫端提供已驗證的 FormManifest、確定性 FormXml 及本次命令 CancellationToken；本檔建立 type 2 主表單，僅採用 SDK Create 回傳的正式非空 ID，再以 component type 60 加入固定 UI solution。
輸入輸出與依賴：借用呼叫端持有的 IOrganizationService，不建立或 Dispose 連線；建立成功回傳正式表單 ID，Create 或 AddSolutionComponent 發生錯誤則保留原例外並停止後續流程。
使用邊界與不變條件：只建立新實體清單表單，不查找、更新、覆寫或刪除任何既有表單；同名候選的歧義及 XML 漂移由上層完整盤點拒絕。solution 名稱與主表單型別固定，不接受呼叫端改變元件類型或目標方案。
資源與隔離：本檔無快取、Session、跨組織狀態、背景工作或自有可 Dispose 資源；SDK、取消 token 與輸入字串均由單一部署命令持有，取消在每個同步寫入邊界前後檢查，部分成功建立後可由上層重新盤點同一正式 ID 接續方案納入。
失敗處理與驗證：SDK 未回正式 ID 或回應型別錯誤時 fail closed；AddSolutionComponent 失敗保留已建立表單及原例外，不自動刪除或假稱完成。NewEntityFormDeploymentTests 用合成 SDK 注入納入故障並斷言 request、ID、取消與錯誤保真；離線證據不代表 D365 實機讀回。
*/
using System;
using System.IO;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Ui;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>只建立缺少的新實體 type 2 主表單並加入平台 UI solution，借用呼叫端 SDK 與取消生命週期。</summary>
internal static class NewEntityFormDeployment
{
    private const string SolutionName = "SpeechMessagePlatformUi";

    /// <summary>建立新主表單並以正式 SDK ID 加入平台 UI solution，不修改任何既有 systemform。</summary>
    /// <param name="service">由單次部署命令擁有的 SDK 服務，本方法不 Dispose 或保留它。</param>
    /// <param name="manifest">已通過組織 schema 清單驗證的新實體表單定義。</param>
    /// <param name="formXml">由確定性產生器輸出的有界表單 XML。</param>
    /// <param name="ct">命令取消權杖，用於每個同步 SDK 寫入邊界前後檢查。</param>
    /// <returns>SDK Create 回傳且已加入 component type 60 的正式 systemform ID。</returns>
    /// <exception cref="ArgumentNullException">服務、manifest 或 FormXml 為 null。</exception>
    /// <exception cref="InvalidDataException">SDK 未回傳正式非空表單 ID 或 solution request 回應型別不符。</exception>
    internal static Guid CreateAndInclude(IOrganizationService service, FormManifest manifest, string formXml, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(formXml);
        ct.ThrowIfCancellationRequested();

        var id = service.Create(new Entity("systemform")
        {
            ["objecttypecode"] = manifest.Entity,
            ["name"] = manifest.Name,
            ["type"] = new OptionSetValue(2),
            ["formxml"] = formXml
        });
        if (id == Guid.Empty)
            throw new InvalidDataException("Created main form has no stable SDK identity.");
        ct.ThrowIfCancellationRequested();

        var request = new AddSolutionComponentRequest
        {
            ComponentType = 60,
            ComponentId = id,
            SolutionUniqueName = SolutionName,
            AddRequiredComponents = false,
            DoNotIncludeSubcomponents = false
        };
        if (service.Execute(request) is not AddSolutionComponentResponse)
            throw new InvalidDataException("Unexpected main form solution component response.");
        ct.ThrowIfCancellationRequested();
        return id;
    }
}
