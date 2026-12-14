/*
 * 檔案整體說明
 *
 * 目的與定位：提供 F12 首次註冊前的單權限角色受控指派入口，隸屬 Dynamics 部署 CLI。
 * 主要流程：只接受 goodshepherd20、明確寫入窗口確認及固定 ACL 受限路徑。先以 CreateNew 持有並 flush
 * 未完成回執，再建立獨占 SDK 租約，委派 F12MinimalRoleGrant 核對三個固定測試主體、建立最小角色、
 * 指派執行者與操作者並讀回。以同一 OnPremiseClient 的 CallerId 逐一驗讀取執行權，拒絕者必須得到
 * 指定存取拒絕 fault；每次探測 finally 清空 CallerId。成功後才覆寫回執為完整結果並 flush。
 * 使用邊界與隔離：命令不接受帳號、組織或 privilege 識別輸入，不建立使用者、不授權拒絕者、不連接
 * 其他組織。寫入前由線 C 在協作檔公告窗口，窗口外不得執行。身分、角色和組織 GUID 只落在受限回執。
 * 生命週期與失敗：單一 SDK 租約由命令持有；CallerId 在每個子探測後重設為空。角色 helper 負責已提交
 * 角色／權限／關聯的補償清理。執行失敗時，ACL 封閉回執保留有界作業階段、request 類型與巢狀平台 fault；
 * 一般終端只顯示固定錯誤型別摘要，不能自動重送。
 * 驗證：合成部署測試檢查錯組織、錯路徑、缺少窗口確認、caller probe 次序、CallerId 清除及拒絕者授權
 * 失敗時的零殘留。離線測試不代表 goodshepherd20 已完成指派或正式 F12 已啟用。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using PowerPlatform.Dataverse.Client;
using System.ServiceModel;

namespace SpeechMessage.Dynamics.Deployment;

internal static partial class DeploymentCli
{
    internal const string F12MinimalRoleGrantCommand = "grant-f12-minimal-role";
    internal const string F12FailedRoleCleanupCommand = "rollback-f12-failed-role";
    private const string F12WriteWindowAcknowledgement = "GS2-C-F12-ROLE-GRANT";
    private const string F12CleanupWindowAcknowledgement = "GS2-C-F12-ROLE-ROLLBACK";
    private const int F12AccessDeniedFaultCode = unchecked((int)0x80040220);
    private const int F12PrincipalHasNoRoleFaultCode = -2147209463;
    private static readonly Guid F12MinimalRoleGrantOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>驗證固定目標、窗口標記與受限回執路徑後才建立角色及指派。</summary>
    /// <param name="args">嚴格格式的單次 CLI 參數。</param>
    /// <param name="target">已由共同組織白名單核定的目標。</param>
    /// <param name="connector">由程序組合根提供的獨占 SDK 租約來源。</param>
    /// <param name="output">程序擁有的安全摘要輸出。</param>
    /// <param name="report">租約釋放後使用的共用例外回報器。</param>
    /// <param name="ct">呼叫端持有的取消訊號。</param>
    /// <returns>成功為零、參數拒絕為二、操作失敗為一、正常取消為一百三十。</returns>
    private static int RunF12MinimalRoleGrant(string[] args, OrganizationDefinition target,
        IOrganizationConnector connector, TextWriter output, Action<Exception> report, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20" ||
            args is not [F12MinimalRoleGrantCommand, "--org", "goodshepherd20", "--window-open",
                F12WriteWindowAcknowledgement, "--output", var candidate] ||
            !TryValidateEvidencePath(candidate, out var outputPath))
        {
            output.WriteLine("F12 minimal-role grant requires goodshepherd20, an open-window acknowledgement, and a protected evidence path.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            using var evidence = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            WriteEvidence(evidence, new { status = "started", organization = "goodshepherd20", startedUtc = DateTimeOffset.UtcNow });
            using var lease = connector.Connect(target.Name);
            if (lease.Service is not OnPremiseClient client || client.CallerId != Guid.Empty)
                throw new InvalidDataException("F12 CallerId probe requires an unimpersonated dedicated OnPremiseClient.");

            Schema.F12MinimalRoleGrant.Grant? grant = null;
            try
            {
                try
                {
                    grant = Schema.F12MinimalRoleGrant.Apply(lease.Service, ct,
                        principal => ProbeF12ReadAsCaller(principal, () => client.CallerId,
                            value => client.CallerId = value, () => ReadF12Marker(lease.Service, ct)));
                }
                catch (Exception failure)
                {
                    _ = WriteEvidence(evidence, new
                    {
                        status = failure is AggregateException ? "reconciliation-required" : "failed-rolled-back-or-readonly",
                        organization = "goodshepherd20",
                        failureType = failure.GetType().Name,
                        failureHResult = failure.HResult,
                        diagnostic = CreateF12FailureDiagnostic(failure),
                        retry = "先以唯讀盤點及原始日誌完成對帳，不得直接重試。",
                        observedUtc = DateTimeOffset.UtcNow
                    });
                    throw;
                }
                ct.ThrowIfCancellationRequested();
                var receipt = new
                {
                    status = "verified",
                    organization = "goodshepherd20",
                    organizationId = F12MinimalRoleGrantOrganizationId,
                    roleId = grant.RoleId,
                    privilegeId = grant.PrivilegeId,
                    businessUnitId = grant.BusinessUnitId,
                    executorSystemUserId = grant.ExecutorId,
                    operatorSystemUserId = grant.OperatorId,
                    deniedSystemUserId = grant.DeniedPrincipalId,
                    roleCreated = grant.RoleCreated,
                    uniquePrivilegeAdded = grant.PrivilegeAdded,
                    executorAssignmentAdded = grant.ExecutorAssignmentAdded,
                    operatorAssignmentAdded = grant.OperatorAssignmentAdded,
                    executorCallerIdReadAllowed = true,
                    operatorCallerIdReadAllowed = true,
                    deniedCallerIdReadDenied = true,
                    callerIdResetAfterEachProbe = true,
                    grantedUtc = grant.GrantedUtc,
                    revoke = "移除本次 executor/operator role association，再移除唯一 privilege 並刪除本次 role，最後讀回零殘留。"
                };
                var sha256 = WriteEvidence(evidence, receipt);
                output.WriteLine(JsonSerializer.Serialize(new { status = "verified", path = outputPath, sha256 }));
                return 0;
            }
            catch (Exception failure) when (grant is not null)
            {
                try
                {
                    Schema.F12MinimalRoleGrant.RollbackConfirmedGrant(lease.Service, grant);
                    _ = WriteEvidence(evidence, new
                    {
                        status = "rolled-back",
                        organization = "goodshepherd20",
                        roleId = grant.RoleId,
                        failureType = failure.GetType().Name,
                        residualRoleOrAssignments = false,
                        rolledBackUtc = DateTimeOffset.UtcNow
                    });
                }
                catch (Exception rollbackFailure)
                {
                    throw new AggregateException("F12 minimal-role grant failed and reconciliation is required.",
                        failure, rollbackFailure);
                }
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("F12 minimal-role grant cancelled; reconcile the protected pending receipt before retry.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("F12 minimal-role grant diagnostic reporting failed."); } catch { } }
            output.WriteLine($"F12 minimal-role grant stopped ({exception.GetType().Name}); do not retry before reconciling the protected receipt.");
            return 1;
        }
    }

    /// <summary>在明確窗口內只回收 03:48 失敗嘗試建立的固定角色複本及執行者關聯。</summary>
    private static int RunF12FailedRoleCleanup(string[] args, OrganizationDefinition target,
        IOrganizationConnector connector, TextWriter output, Action<Exception> report, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20" ||
            args is not [F12FailedRoleCleanupCommand, "--org", "goodshepherd20", "--window-open",
                F12CleanupWindowAcknowledgement, "--output", var candidate] ||
            !TryValidateEvidencePath(candidate, out var outputPath))
        {
            output.WriteLine("F12 failed-role cleanup requires goodshepherd20, an open-window acknowledgement, and a protected evidence path.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            using var evidence = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            WriteEvidence(evidence, new { status = "started", organization = "goodshepherd20", startedUtc = DateTimeOffset.UtcNow });
            using var lease = connector.Connect(target.Name);
            try
            {
                var removedRoleIds = Schema.F12MinimalRoleGrant.RollbackFailedRoleCopies(lease.Service, CancellationToken.None);
                var sha256 = WriteEvidence(evidence, new
                {
                    status = "verified-zero-residual",
                    organization = "goodshepherd20",
                    removedRoleIds,
                    roleAndAssignmentReadbackZero = true,
                    completedUtc = DateTimeOffset.UtcNow
                });
                output.WriteLine(JsonSerializer.Serialize(new { status = "verified-zero-residual", path = outputPath, sha256 }));
                return 0;
            }
            catch (Exception failure)
            {
                _ = WriteEvidence(evidence, new
                {
                    status = "reconciliation-required",
                    organization = "goodshepherd20",
                    failureType = failure.GetType().Name,
                    failureHResult = failure.HResult,
                    platformFault = failure is FaultException<OrganizationServiceFault> fault
                        ? new
                        {
                            errorCode = fault.Detail?.ErrorCode,
                            message = BoundFaultText(fault.Detail?.Message, 4_096),
                            traceText = BoundFaultText(fault.Detail?.TraceText, 8_192)
                        }
                        : null,
                    retry = "先讀回固定角色複本及所有直接關聯，不得盲目重試。",
                    observedUtc = DateTimeOffset.UtcNow
                });
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("F12 failed-role cleanup cancelled; reconcile the protected receipt before continuing.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("F12 failed-role cleanup diagnostic reporting failed."); } catch { } }
            output.WriteLine($"F12 failed-role cleanup stopped ({exception.GetType().Name}); inspect the protected receipt and readback.");
            return 1;
        }
    }

    /// <summary>受限故障回執保留有界原始平台診斷，避免一般輸出暴露錯誤內容。</summary>
    private static string? BoundFaultText(string? value, int maximumLength) =>
        value is null ? null : value.Length <= maximumLength ? value : value[..maximumLength];

    /// <summary>將巢狀例外轉為有界摘要，僅供已驗證 ACL 的受限回執保存平台 fault 本文。</summary>
    /// <param name="failure">本次角色授權或補償失敗的原始例外。</param>
    /// <returns>最多八個例外節點及固定作業階段／request 類型，不含密碼或憑證。</returns>
    internal static object CreateF12FailureDiagnostic(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        string? operation = null;
        string? requestType = null;
        object? observedRolePrivileges = null;
        var pending = new Stack<object>();
        var faults = new List<object>(8);
        pending.Push(failure);
        while (pending.Count > 0 && faults.Count < 8)
        {
            var current = pending.Pop();
            if (current is Exception exception)
            {
                operation ??= ReadFailureContext(exception, Schema.F12MinimalRoleGrant.FailureOperationDataKey);
                requestType ??= ReadFailureContext(exception, Schema.F12MinimalRoleGrant.FailureRequestTypeDataKey);
                if (observedRolePrivileges is null &&
                    exception.Data[Schema.F12MinimalRoleGrant.ObservedRolePrivilegesDataKey] is
                        Schema.F12MinimalRoleGrant.RolePrivilegeReadback projection)
                {
                    observedRolePrivileges = new
                    {
                        totalCount = projection.TotalCount,
                        truncated = projection.Privileges.Length < projection.TotalCount,
                        privileges = projection.Privileges.Select(item => new
                        {
                            privilegeId = item.PrivilegeId,
                            depth = item.Depth
                        }).ToArray()
                    };
                }
                var platform = exception is FaultException<OrganizationServiceFault> fault ? fault.Detail : null;
                faults.Add(new
                {
                    type = exception.GetType().FullName,
                    hResult = exception.HResult,
                    errorCode = platform?.ErrorCode,
                    message = BoundFaultText(platform?.Message ?? exception.Message, 4_096),
                    traceText = BoundFaultText(platform?.TraceText, 8_192),
                    observedRolePrivileges
                });
                if (platform?.InnerFault is not null) pending.Push(platform.InnerFault);
                if (exception is AggregateException aggregate)
                {
                    for (var index = aggregate.InnerExceptions.Count - 1; index >= 0; index--)
                        pending.Push(aggregate.InnerExceptions[index]);
                }
                else if (exception.InnerException is not null) pending.Push(exception.InnerException);
            }
            else if (current is OrganizationServiceFault platformFault)
            {
                faults.Add(new
                {
                    type = nameof(OrganizationServiceFault),
                    hResult = (int?)null,
                    errorCode = (int?)platformFault.ErrorCode,
                    message = BoundFaultText(platformFault.Message, 4_096),
                    traceText = BoundFaultText(platformFault.TraceText, 8_192)
                });
                if (platformFault.InnerFault is not null) pending.Push(platformFault.InnerFault);
            }
        }
        return new { operation, requestType, errors = faults };
    }

    /// <summary>只讀取 helper 寫入的固定診斷鍵，拒絕任意物件轉字串或輸出。</summary>
    private static string? ReadFailureContext(Exception exception, string key) =>
        exception.Data[key] is string value ? BoundFaultText(value, 128) : null;

    /// <summary>以固定主體 CallerId 執行單次唯讀權限探測，任何返回路徑都將 client 身分重設為空。</summary>
    /// <summary>以指定單一測試主體執行唯讀探測，只把明確存取拒絕或 D365 無角色缺 privilege fault 判為拒絕。</summary>
    /// <remarks>CallerId 僅在這次同步探測期間有效；無論成功、拒絕或其他例外，都在 finally 還原為空值。</remarks>
    /// <param name="callerId">本輪已核對的測試 systemuserid。</param>
    /// <param name="getCallerId">讀取專屬 SDK client 目前 CallerId 的委派。</param>
    /// <param name="setCallerId">設定或清除專屬 SDK client CallerId 的委派。</param>
    /// <param name="probe">在 CallerId 範圍內執行一次固定唯讀查詢的委派。</param>
    /// <returns>查詢成功回傳 true；已辨識的拒絕 fault 回傳 false。</returns>
    /// <exception cref="FaultException{OrganizationServiceFault}">遇到非預期或未核准分類的平台 fault 時原樣傳出。</exception>
    internal static bool ProbeF12ReadAsCaller(Guid callerId, Func<Guid> getCallerId,
        Action<Guid> setCallerId, Func<bool> probe)
    {
        ArgumentNullException.ThrowIfNull(getCallerId);
        ArgumentNullException.ThrowIfNull(setCallerId);
        ArgumentNullException.ThrowIfNull(probe);
        if (callerId == Guid.Empty || getCallerId() != Guid.Empty)
            throw new InvalidDataException("F12 caller identity scope is invalid.");
        var assignmentStarted = false;
        try
        {
            assignmentStarted = true;
            setCallerId(callerId);
            return probe();
        }
        catch (FaultException<OrganizationServiceFault> fault) when (
            fault.Detail?.ErrorCode is F12AccessDeniedFaultCode or F12PrincipalHasNoRoleFaultCode)
        {
            return false;
        }
        finally
        {
            if (assignmentStarted)
                setCallerId(Guid.Empty);
        }
    }

    /// <summary>以當前 CallerId 執行一次固定實體唯讀查詢，只有指定的存取拒絕錯誤可回傳拒絕。</summary>
    private static bool ReadF12Marker(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = service.RetrieveMultiple(new QueryExpression("new_f12execute")
        {
            ColumnSet = new ColumnSet("new_f12executeid"),
            TopCount = 1
        });
        return true;
    }

    /// <summary>以同一受限檔案 handle 原子更新 pending／完成回執並要求磁碟 flush。</summary>
    private static string WriteEvidence(FileStream stream, object document)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        var newline = Encoding.UTF8.GetBytes(Environment.NewLine);
        stream.Position = 0;
        stream.SetLength(0);
        stream.Write(bytes);
        stream.Write(newline);
        stream.Flush(true);
        byte[] content = [.. bytes, .. newline];
        return Convert.ToHexString(SHA256.HashData(content));
    }
}
