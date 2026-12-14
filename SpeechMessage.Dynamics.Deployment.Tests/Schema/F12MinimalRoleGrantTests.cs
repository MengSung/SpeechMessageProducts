/*
 * 檔案整體說明
 *
 * 目的與定位：保護 F12 最小自訂角色授權流程，不讓測試主體取得廣泛角色或拒絕者取得 F12 權限。
 * 主要流程：合成 goodshepherd20 SDK 服務提供固定 privilege、根業務單位與三個不同啟用使用者，
 * 驗證建立的角色只含一項 Global Read，僅執行者與操作者被指派；注入關聯回覆遺失、取消、同名角色
 * 競爭及 CallerId 允許／通用拒絕／D365 無角色缺 privilege 拒絕／未知 fault，斷言僅回收本次角色及關聯並清空 impersonation 狀態。
 * 隔離與資源生命週期：每測例獨占可變狀態與服務，沒有實機連線、共用快取或外部持久資料；所有寫入均
 * 由替身記錄並在測例結束釋放。錯組織、非根 BU 主體、既有角色或權限深度漂移都需拒絕；新角色平台預設權限會被故障替身注入並逐項移除，只保留 F12 Read。
 * 故障注入與決定性斷言：注入第二個角色關聯已提交後拋出 FaultException，確認補償移除兩個主體關聯、
 * 單一 privilege 與本次新角色；另注入取消訊號與已存在同名角色，確認取消時仍完成回收、既有角色不被採用。
 * 固定失敗角色複本的補救測試另驗證全使用者關聯先盤點、僅移除指定執行者及四個精確角色識別。
 * 角色關聯讀回測試分別注入 SDK 可能回傳的 Guid 與 EntityReference Lookup，確認兩者都維持主體／角色 ID 驗證。
 * 拒絕者有效權限於建立角色後變成非零時，測試要求受限診斷精確標示條件，並驗證補償回到零殘留。
 * 權限替換故障測試注入 Dataverse fault、平台預設權限保留及拒絕移除，確認診斷、最終集合比對與精確回滾。
 * 這些合成斷言不代表 D365 9.1 實機寫入已通過。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>用完全隔離的合成 SDK 狀態驗證 F12 單權限角色、拒絕者隔離與失敗回滾。</summary>
public sealed class F12MinimalRoleGrantTests
{
    private static readonly Guid Organization = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid BusinessUnit = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Caller = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Executor = new("189ac788-bcf7-f111-8cd5-00155d007916");
    private static readonly Guid Operator = new("44444444-4444-4444-8444-444444444444");
    private static readonly Guid Denied = new("55555555-5555-4555-8555-555555555555");
    private static readonly Guid Privilege = new("66666666-6666-4666-8666-666666666666");
    private static readonly Guid FailedRootRole = new("299f2612-72a7-49c1-8a94-17cd14eceb52");
    private static readonly Guid FailedRootBusinessUnit = new("f49a8529-c541-e611-babc-00155d006408");
    private static readonly Guid FailedSecondRole = new("65801270-590a-400d-bba3-625460c4b7be");
    private static readonly Guid FailedThirdRole = new("1b88d1f6-4a21-41a7-a801-e0bee094e87f");
    private static readonly Guid FailedRecentRole = new("3df8cf1c-dcf9-4bdf-9af4-6d161a701d8f");
    private static readonly Guid SecondBusinessUnit = new("b74e970c-4f34-e711-80d6-00155d00640b");
    private static readonly Guid ThirdBusinessUnit = new("45c65cc2-b361-ea11-8113-00155d006601");
    private static readonly string[] ExpectedRoleColumns = ["roleid", "name", "businessunitid", "roletemplateid"];

    /// <summary>成功時恰好一個 Global Read 權限，只把角色連到兩個核定主體，拒絕者無角色與有效權限。</summary>
    [Fact]
    public void Apply_CreatesSinglePrivilegeRoleAndAssignsOnlyAllowedPrincipals()
    {
        var service = new GrantService();

        var grant = F12MinimalRoleGrant.Apply(service, default);

        Assert.True(grant.RoleCreated);
        Assert.True(grant.PrivilegeAdded);
        Assert.True(grant.ExecutorAssignmentAdded);
        Assert.True(grant.OperatorAssignmentAdded);
        Assert.Single(service.Roles.Keys);
        Assert.Single(Assert.Single(service.RolePrivileges.Values));
        Assert.Equal(PrivilegeDepth.Global, Assert.Single(service.RolePrivileges[grant.RoleId]).Depth);
        Assert.Contains(grant.RoleId, service.UserRoles[Executor]);
        Assert.Contains(grant.RoleId, service.UserRoles[Operator]);
        Assert.Empty(service.UserRoles[Denied]);
        Assert.Equal(0, service.WriteCallsToDenied);
    }

    /// <summary>驗證角色關聯查詢接受 Guid 與 EntityReference 兩種 SDK Lookup 投影，並仍只授權核定主體。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Apply_ReadsRoleAssignmentsFromGuidOrEntityReferenceLookups(bool useGuidLookups)
    {
        var service = new GrantService { AssignmentLookupsAreGuids = useGuidLookups };

        var grant = F12MinimalRoleGrant.Apply(service, default);

        Assert.Contains(grant.RoleId, service.UserRoles[Executor]);
        Assert.Contains(grant.RoleId, service.UserRoles[Operator]);
        Assert.Empty(service.UserRoles[Denied]);
    }

    /// <summary>指派回讀遇未知 SDK Lookup 表示時輸出無個資型別診斷，並精確回滾已提交的寫入。</summary>
    [Fact]
    public void Apply_RollsBackWhenAssignmentLookupShapeIsUnexpected()
    {
        var service = new GrantService { UnexpectedAssignmentLookupType = true };

        var failure = Assert.Throws<InvalidDataException>(() => F12MinimalRoleGrant.Apply(service, default));

        Assert.Contains("lookup-systemuserid-type-String", failure.Message, StringComparison.Ordinal);
        Assert.True(service.WriteCalls > 0);
        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
    }

    /// <summary>新角色若帶有平台預設權限，必須只取代本次新角色的完整權限集合為 F12 Read。</summary>
    [Fact]
    public void Apply_ReplacesPlatformDefaultsOnNewRoleWithOnlyF12Read()
    {
        var service = new GrantService
        {
            NewRoleHasDefaultPrivileges = true,
            PreserveDefaultPrivilegesAfterReplace = true
        };

        var grant = F12MinimalRoleGrant.Apply(service, default);

        Assert.True(service.ReplacePrivilegesCalled);
        Assert.Single(service.RolePrivileges[grant.RoleId]);
        Assert.Equal(Privilege, service.RolePrivileges[grant.RoleId].Single().PrivilegeId);
        Assert.Equal(PrivilegeDepth.Global, service.RolePrivileges[grant.RoleId].Single().Depth);
        Assert.Equal(4, service.RemovedPrivilegeIds.Count);
    }

    /// <summary>模擬平台拒絕移除四項預設權限，確認最終清單不符時授權被拒絕並完整回滾。</summary>
    [Fact]
    public void Apply_RejectsRoleWhenPlatformPrivilegesCannotBeRemoved()
    {
        var service = new GrantService
        {
            NewRoleHasDefaultPrivileges = true,
            PreserveDefaultPrivilegesAfterReplace = true,
            IgnorePrivilegeRemoval = true
        };

        var failure = Assert.Throws<InvalidDataException>(() => F12MinimalRoleGrant.Apply(service, default));

        Assert.Contains("final-role-privilege-set-count-5-matches-1-depth-Global", failure.Message, StringComparison.Ordinal);
        Assert.True(service.ReplacePrivilegesCalled);
        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
        var diagnostic = System.Text.Json.JsonSerializer.SerializeToElement(
            DeploymentCli.CreateF12FailureDiagnostic(failure));
        var readback = diagnostic.GetProperty("errors").EnumerateArray().First()
            .GetProperty("observedRolePrivileges");
        Assert.Equal(5, readback.GetProperty("totalCount").GetInt32());
        Assert.False(readback.GetProperty("truncated").GetBoolean());
        var observed = readback.GetProperty("privileges").EnumerateArray().ToArray();
        Assert.Equal(5, observed.Length);
        Assert.Equal(new[]
        {
            "d71fc8d0-99bc-430e-abd7-d95c64f11e9c",
            "fecbd29c-df64-4ede-a611-47226b402c22",
            "cfdd12cf-090b-4599-8302-771962d2350a",
            "5eb85025-363b-46ea-a77e-ce24159cd231",
            Privilege.ToString()
        }.Order(), observed.Select(item => item.GetProperty("privilegeId").GetGuid().ToString()).Order());
        Assert.All(observed, item => Assert.Equal(nameof(PrivilegeDepth.Global), item.GetProperty("depth").GetString()));
    }

    /// <summary>權限替換 fault 需保留原始平台錯誤、定位 request，有界保存本文並回滾本次角色資源。</summary>
    [Fact]
    public void Apply_PreservesBoundedPrivilegeFaultDiagnosticAndRollsBack()
    {
        var service = new GrantService { NewRoleHasDefaultPrivileges = true, FailReplacePrivileges = true };
        var failure = Assert.Throws<System.ServiceModel.FaultException<OrganizationServiceFault>>(
            () => F12MinimalRoleGrant.Apply(service, default));

        Assert.Equal("replace-role-privileges", failure.Data[F12MinimalRoleGrant.FailureOperationDataKey]);
        Assert.Equal(nameof(ReplacePrivilegesRoleRequest), failure.Data[F12MinimalRoleGrant.FailureRequestTypeDataKey]);
        var diagnostic = System.Text.Json.JsonSerializer.SerializeToElement(
            DeploymentCli.CreateF12FailureDiagnostic(failure));
        Assert.Equal("replace-role-privileges", diagnostic.GetProperty("operation").GetString());
        Assert.Equal(nameof(ReplacePrivilegesRoleRequest), diagnostic.GetProperty("requestType").GetString());
        var error = Assert.Single(diagnostic.GetProperty("errors").EnumerateArray());
        Assert.Equal(-2147220891, error.GetProperty("errorCode").GetInt32());
        Assert.Equal(4_096, error.GetProperty("message").GetString()!.Length);
        Assert.Equal(8_192, error.GetProperty("traceText").GetString()!.Length);
        var expanded = new AggregateException(new Exception[] { failure }.Concat(
            Enumerable.Range(0, 12).Select(_ => new InvalidOperationException("bounded nested fault"))));
        var bounded = System.Text.Json.JsonSerializer.SerializeToElement(
            DeploymentCli.CreateF12FailureDiagnostic(expanded));
        Assert.Equal(8, bounded.GetProperty("errors").GetArrayLength());
        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
        Assert.Equal(0, service.WriteCallsToDenied);
    }

    /// <summary>補救只回收 fresh readback 中預先核對的三個角色複本及唯一執行者關聯。</summary>
    [Fact]
    public void RollbackFailedRoleCopies_RemovesExactCopiesAndExecutorAssignment()
    {
        var service = new GrantService();
        service.SeedFailedRoleCopies();

        var removed = F12MinimalRoleGrant.RollbackFailedRoleCopies(service, CancellationToken.None);

        Assert.Equal(new[] { FailedRootRole, FailedSecondRole, FailedThirdRole, FailedRecentRole }.Order(), removed);
        Assert.Equal(FailedRootRole, service.DeletedRoleIds[0]);
        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
    }

    /// <summary>首寫後的 CallerId 權限探測必須允許執行者與操作者，並拒絕第三個主體。</summary>
    [Fact]
    public void Apply_RequiresCallerIdProbeToAllowOnlyExecutorAndOperator()
    {
        var service = new GrantService();
        var observed = new List<Guid>();

        var grant = F12MinimalRoleGrant.Apply(service, default, principal =>
        {
            observed.Add(principal);
            return principal is var id && (id == Executor || id == Operator);
        });

        Assert.Equal([Executor, Operator, Denied], observed);
        Assert.Contains(grant.RoleId, service.UserRoles[Executor]);
        Assert.Contains(grant.RoleId, service.UserRoles[Operator]);
        Assert.Empty(service.UserRoles[Denied]);
    }

    /// <summary>任一 CallerId 實測結果不符時，撤銷本次兩項指派與唯一權限並讀回零殘留。</summary>
    [Fact]
    public void Apply_RollsBackWhenCallerIdProbeDoesNotMatchExpectedPermission()
    {
        var service = new GrantService();

        Assert.Throws<InvalidDataException>(() => F12MinimalRoleGrant.Apply(service, default, _ => true));

        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
        Assert.Equal(0, service.WriteCallsToDenied);
    }

    /// <summary>拒絕者有效 F12 權限讀回非零時，診斷需指出確切條件並回收本次角色與所有指派。</summary>
    [Fact]
    public void Apply_ReportsDeniedEffectivePrivilegeAndRollsBack()
    {
        var service = new GrantService { DeniedGetsF12AfterRoleCreated = true };

        var failure = Assert.Throws<InvalidDataException>(() => F12MinimalRoleGrant.Apply(service, default));

        Assert.Contains("denied-effective-privilege-present", failure.Message, StringComparison.Ordinal);
        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
    }

    /// <summary>CallerId 探測正常回傳後會清空身分，避免下一個 SDK 呼叫沿用被測主體。</summary>
    [Fact]
    public void ProbeAsCaller_ResetsCallerIdAfterSuccessfulRead()
    {
        var currentCallerId = Guid.Empty;
        var observedCallerId = Guid.Empty;

        var allowed = DeploymentCli.ProbeF12ReadAsCaller(Executor, () => currentCallerId,
            value => currentCallerId = value, () =>
            {
                observedCallerId = currentCallerId;
                return true;
            });

        Assert.True(allowed);
        Assert.Equal(Executor, observedCallerId);
        Assert.Equal(Guid.Empty, currentCallerId);
    }

    /// <summary>只有固定存取拒絕 SOAP fault 可驗成拒絕，其餘錯誤會傳出且 CallerId 仍歸零。</summary>
    [Fact]
    public void ProbeAsCaller_RecognizesAccessDeniedAndAlwaysResetsCallerId()
    {
        var currentCallerId = Guid.Empty;
        var observedCallerId = Guid.Empty;

        var allowed = DeploymentCli.ProbeF12ReadAsCaller(Denied, () => currentCallerId,
            value => currentCallerId = value, () =>
            {
                observedCallerId = currentCallerId;
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220) }, "Access denied");
            });

        Assert.False(allowed);
        Assert.Equal(Denied, observedCallerId);
        Assert.Equal(Guid.Empty, currentCallerId);
    }

    /// <summary>拒絕主體沒有任何角色時，將 D365 明確的缺 privilege fault 視為拒絕並重設 CallerId。</summary>
    [Fact]
    public void ProbeAsCaller_RecognizesD365NoRolePrivilegeFaultAndAlwaysResetsCallerId()
    {
        var currentCallerId = Guid.Empty;
        var observedCallerId = Guid.Empty;

        var allowed = DeploymentCli.ProbeF12ReadAsCaller(Denied, () => currentCallerId,
            value => currentCallerId = value, () =>
            {
                observedCallerId = currentCallerId;
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault
                    {
                        ErrorCode = -2147209463,
                        Message = "The user has not been assigned any roles and needs the F12 Read privilege."
                    }, "Missing role privilege");
            });

        Assert.False(allowed);
        Assert.Equal(Denied, observedCallerId);
        Assert.Equal(Guid.Empty, currentCallerId);
    }

    /// <summary>未知 SOAP fault 不會被誤判為拒絕，且例外離開探測前仍清空 impersonation 狀態。</summary>
    [Fact]
    public void ProbeAsCaller_PropagatesUnexpectedFaultAndResetsCallerId()
    {
        var currentCallerId = Guid.Empty;

        Assert.Throws<System.ServiceModel.FaultException<OrganizationServiceFault>>(() =>
            DeploymentCli.ProbeF12ReadAsCaller(Executor, () => currentCallerId,
                value => currentCallerId = value, () => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -1 }, "Unexpected fault")));

        Assert.Equal(Guid.Empty, currentCallerId);
    }

    /// <summary>第二個 Associate 已生效但回覆遺失時，需清理本次全部授權並刪除新角色。</summary>
    [Fact]
    public void Apply_RollsBackAllMutationsWhenOperatorAssignmentReplyIsLost()
    {
        var service = new GrantService { FailAfterOperatorAssociate = true };

        Assert.ThrowsAny<Exception>(() => F12MinimalRoleGrant.Apply(service, default));

        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
        Assert.Equal(0, service.WriteCallsToDenied);
    }

    /// <summary>交易中途收到呼叫端取消後仍以獨立清理 token 回收已提交的角色授權。</summary>
    [Fact]
    public void Apply_RollsBackMutationsAfterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var service = new GrantService { CancellationToTrigger = cancellation };

        Assert.Throws<OperationCanceledException>(() => F12MinimalRoleGrant.Apply(service, cancellation.Token));

        Assert.Empty(service.Roles);
        Assert.Empty(service.RolePrivileges);
        Assert.All(service.UserRoles.Values, Assert.Empty);
    }

    /// <summary>同名角色併發出現時拒絕授權並只刪除本次建立的 RoleId，不觸碰外部角色。</summary>
    [Fact]
    public void Apply_RollsBackOnlyOwnedRoleWhenConcurrentNamedRoleAppears()
    {
        var service = new GrantService { ConcurrentNamedRoleAfterCreate = true };

        Assert.Throws<InvalidDataException>(() => F12MinimalRoleGrant.Apply(service, default));

        var remaining = Assert.Single(service.Roles);
        Assert.Equal(Guid.Parse("77777777-7777-4777-8777-777777777777"), remaining.Key);
        Assert.Empty(service.RolePrivileges[remaining.Key]);
        Assert.All(service.UserRoles.Values, Assert.Empty);
        Assert.Equal(0, service.WriteCallsToDenied);
    }

    /// <summary>只要根業務單位已有同名角色就首寫前拒絕，不接管或修改既有角色。</summary>
    [Fact]
    public void Apply_RejectsPreexistingNamedRoleBeforeWriting()
    {
        var service = new GrantService { ExistingNamedRole = true };

        Assert.Throws<InvalidDataException>(() => F12MinimalRoleGrant.Apply(service, default));

        Assert.Equal(0, service.WriteCalls);
        Assert.Empty(service.UserRoles[Executor]);
        Assert.Empty(service.UserRoles[Operator]);
        Assert.Empty(service.UserRoles[Denied]);
    }

    /// <summary>錯誤複本、既有主體權限或不在根業務單位的帳號都必須在首寫前拒絕。</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Apply_RejectsUnsafeBaselineBeforeWriting(bool wrongOrganization, bool existingGrant, bool wrongBusinessUnit)
    {
        var service = new GrantService
        {
            WrongOrganization = wrongOrganization,
            ExistingGrant = existingGrant,
            WrongBusinessUnit = wrongBusinessUnit
        };

        Assert.ThrowsAny<Exception>(() => F12MinimalRoleGrant.Apply(service, default));

        Assert.Equal(0, service.WriteCalls);
        Assert.Empty(service.Roles);
        Assert.All(service.UserRoles.Values, Assert.Empty);
    }

    /// <summary>每測例獨占的記憶體 SDK 替身，保留角色、權限與關聯供前後讀回及清理斷言。</summary>
    private sealed class GrantService : IOrganizationService
    {
        private readonly Dictionary<Guid, Entity> users;
        internal bool WrongOrganization { get; init; }
        internal bool ExistingGrant { get; init; }
        internal bool WrongBusinessUnit { get; init; }
        internal bool FailAfterOperatorAssociate { get; init; }
        internal bool ExistingNamedRole { get; init; }
        internal bool ConcurrentNamedRoleAfterCreate { get; init; }
        internal bool NewRoleHasDefaultPrivileges { get; init; }
        internal bool FailReplacePrivileges { get; init; }
        internal bool PreserveDefaultPrivilegesAfterReplace { get; init; }
        internal bool IgnorePrivilegeRemoval { get; init; }
        internal bool AssignmentLookupsAreGuids { get; init; }
        internal bool UnexpectedAssignmentLookupType { get; set; }
        internal bool DeniedGetsF12AfterRoleCreated { get; init; }
        internal bool ReplacePrivilegesCalled { get; private set; }
        internal CancellationTokenSource? CancellationToTrigger { get; init; }
        internal Dictionary<Guid, Entity> Roles { get; } = [];
        internal Dictionary<Guid, List<RolePrivilege>> RolePrivileges { get; } = [];
        internal Dictionary<Guid, HashSet<Guid>> UserRoles { get; }
        internal int WriteCalls { get; private set; }
        internal int WriteCallsToDenied { get; private set; }
        internal List<Guid> DeletedRoleIds { get; } = [];
        internal List<Guid> RemovedPrivilegeIds { get; } = [];

        /// <summary>建立三個不同啟用主體及空角色基線；測例可注入既有權限與角色狀態。</summary>
        internal GrantService()
        {
            UserRoles = new Dictionary<Guid, HashSet<Guid>>
            {
                [Executor] = [], [Operator] = [], [Denied] = []
            };
            users = new Dictionary<Guid, Entity>
            {
                [Executor] = User(Executor, "gs2f12exec", WrongBusinessUnit),
                [Operator] = User(Operator, "gs2f12op", false),
                [Denied] = User(Denied, "gs2f12deny", false)
            };
            if (ExistingGrant)
                users[Denied]["_test_f12grant"] = true;
        }

        /// <summary>建立本次故障回收測例所觀察到的三個角色複本及單一執行者關聯。</summary>
        internal void SeedFailedRoleCopies()
        {
            SeedFailedRole(FailedRootRole, FailedRootBusinessUnit);
            SeedFailedRole(FailedSecondRole, SecondBusinessUnit);
            SeedFailedRole(FailedThirdRole, ThirdBusinessUnit);
            SeedFailedRole(FailedRecentRole, FailedRootBusinessUnit);
            UserRoles[Executor].Add(FailedRootRole);
            UserRoles[Executor].Add(FailedRecentRole);
        }

        /// <summary>模擬組織、權限、角色權限及角色權限變更請求，拒絕任何未列明的 SDK 訊息。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results =
                    {
                        ["Detail"] = new OrganizationDetail
                        {
                            UniqueName = WrongOrganization ? "construction" : "goodshepherd20",
                            OrganizationId = WrongOrganization ? Guid.NewGuid() : Organization
                        }
                    }
                };
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Caller } };
            if (request is RetrieveUserPrivilegesRequest effective)
            {
                if (!users.TryGetValue(effective.UserId, out var effectiveUser)) throw new InvalidOperationException();
                var rolePrivileges = UserRoles[effective.UserId].SelectMany(roleId => RolePrivileges[roleId]).ToList();
                if (ExistingGrant && effective.UserId == Denied || effectiveUser.GetAttributeValue<bool>("_test_f12grant") ||
                    DeniedGetsF12AfterRoleCreated && effective.UserId == Denied && Roles.Count > 0)
                    rolePrivileges.Add(new RolePrivilege { PrivilegeId = Privilege, Depth = PrivilegeDepth.Global });
                var response = new RetrieveUserPrivilegesResponse();
                response.Results["RolePrivileges"] = rolePrivileges.ToArray();
                return response;
            }
            if (request is RetrieveRolePrivilegesRoleRequest rolePrivilegeRequest)
            {
                if (!RolePrivileges.TryGetValue(rolePrivilegeRequest.RoleId, out var privileges))
                    throw new InvalidOperationException("Role does not exist.");
                var response = new RetrieveRolePrivilegesRoleResponse();
                response.Results["RolePrivileges"] = privileges.ToArray();
                return response;
            }
            if (request is AddPrivilegesRoleRequest add)
            {
                WriteCalls++;
                if (!RolePrivileges.TryGetValue(add.RoleId, out var privileges)) throw new InvalidOperationException();
                privileges.AddRange(add.Privileges);
                return new AddPrivilegesRoleResponse();
            }
            if (request is ReplacePrivilegesRoleRequest replace)
            {
                WriteCalls++;
                if (!RolePrivileges.TryGetValue(replace.RoleId, out var privileges)) throw new InvalidOperationException();
                if (FailReplacePrivileges)
                    throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault
                        {
                            ErrorCode = -2147220891,
                            Message = new string('m', 5_000),
                            TraceText = new string('t', 9_000)
                        }, "Injected privilege replacement failure.");
                ReplacePrivilegesCalled = true;
                var preservedPrivileges = PreserveDefaultPrivilegesAfterReplace
                    ? privileges.Where(item => item.PrivilegeId != replace.Privileges.Single().PrivilegeId).ToArray()
                    : [];
                privileges.Clear();
                privileges.AddRange(preservedPrivileges);
                privileges.AddRange(replace.Privileges);
                return new ReplacePrivilegesRoleResponse();
            }
            if (request is RemovePrivilegeRoleRequest remove)
            {
                WriteCalls++;
                if (!IgnorePrivilegeRemoval)
                {
                    RolePrivileges[remove.RoleId].RemoveAll(item => item.PrivilegeId == remove.PrivilegeId);
                    RemovedPrivilegeIds.Add(remove.PrivilegeId);
                }
                return new RemovePrivilegeRoleResponse();
            }
            throw new InvalidOperationException("Unexpected organization request.");
        }

        /// <summary>回傳本測例固定的 privilege、根 BU、主體、角色或關聯清單。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            return read.EntityName switch
            {
                "privilege" => new EntityCollection([new Entity("privilege", Privilege) { ["name"] = F12MinimalRoleGrant.PrivilegeName }]),
                "businessunit" => new EntityCollection([new Entity("businessunit", BusinessUnit)
                {
                    ["businessunitid"] = BusinessUnit,
                    ["name"] = "GS2 根業務單位",
                    ["parentbusinessunitid"] = null
                }]),
                "systemuser" => ReadUsers(),
                "role" => ReadRoles(read),
                "systemuserroles" => ReadAssignments(read),
                _ => throw new InvalidOperationException("Unexpected query entity.")
            };
        }

        /// <summary>只接受帶預先產生 ID 的角色 Create，便於故障回覆遺失後精確清除。</summary>
        public Guid Create(Entity entity)
        {
            WriteCalls++;
            if (entity.LogicalName != "role" || entity.Id == Guid.Empty || Roles.ContainsKey(entity.Id))
                throw new InvalidOperationException("Unexpected create.");
            entity["roleid"] = entity.Id;
            entity["statecode"] = new OptionSetValue(0);
            Roles.Add(entity.Id, entity);
            RolePrivileges.Add(entity.Id, NewRoleHasDefaultPrivileges
                ? DefaultRolePrivileges()
                : []);
            if (ConcurrentNamedRoleAfterCreate)
            {
                var concurrentId = Guid.Parse("77777777-7777-4777-8777-777777777777");
                Roles.Add(concurrentId, new Entity("role", concurrentId)
                {
                    ["roleid"] = concurrentId,
                    ["name"] = F12MinimalRoleGrant.RoleName,
                    ["businessunitid"] = new EntityReference("businessunit", BusinessUnit),
                    ["roletemplateid"] = null
                });
                RolePrivileges.Add(concurrentId, []);
            }
            return entity.Id;
        }

        /// <summary>記錄角色關聯，可在操作者關聯提交後注入回覆遺失或取消訊號。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            WriteCalls++;
            if (entityName != "systemuser" || relationship.SchemaName != F12MinimalRoleGrant.RoleAssignmentRelationship ||
                relatedEntities.Count != 1 || relatedEntities[0].LogicalName != "role")
                throw new InvalidOperationException("Unexpected association.");
            if (entityId == Denied) WriteCallsToDenied++;
            UserRoles[entityId].Add(relatedEntities[0].Id);
            if (entityId == Operator)
                CancellationToTrigger?.Cancel();
            if (FailAfterOperatorAssociate && entityId == Operator)
                throw new InvalidOperationException("Injected reply loss after role assignment.");
        }

        /// <summary>從替身基線移除指定的單一使用者與角色關聯。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities)
        {
            WriteCalls++;
            UserRoles[entityId].Remove(relatedEntities.Single().Id);
        }

        /// <summary>只刪除本測例建立的角色並移除其記憶體 privilege 集合。</summary>
        public void Delete(string entityName, Guid id)
        {
            WriteCalls++;
            Assert.Equal("role", entityName);
            DeletedRoleIds.Add(id);
            Roles.Remove(id);
            RolePrivileges.Remove(id);
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
            throw new InvalidOperationException("Unexpected Retrieve.");
        public void Update(Entity entity) => throw new InvalidOperationException("Unexpected Update.");

        /// <summary>依錯誤 BU 故障旗標回傳完整三主體清單或單一範圍漂移版本。</summary>
        private EntityCollection ReadUsers()
        {
            if (!WrongBusinessUnit)
                return new EntityCollection(users.Values.ToArray());
            var rows = users.Values.Select(user =>
            {
                if (user.Id != Executor)
                    return user;
                var changed = new Entity(user.LogicalName, user.Id);
                foreach (var pair in user.Attributes)
                    changed[pair.Key] = pair.Value;
                changed["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid());
                return changed;
            }).ToArray();
            return new EntityCollection(rows);
        }

        /// <summary>回傳權限角色查詢或固定名稱安全角色查詢所需的完整列。</summary>
        private EntityCollection ReadRoles(QueryExpression query)
        {
            if (query.Criteria.Conditions.Any(condition => condition.AttributeName == "roleid"))
            {
                return new EntityCollection(query.Criteria.Conditions.SelectMany(condition => condition.Values)
                    .OfType<Guid>().Where(Roles.ContainsKey).Select(id => new Entity("role", id)
                    {
                        ["roleid"] = id,
                        ["name"] = Roles[id].GetAttributeValue<string>("name"),
                        ["businessunitid"] = Roles[id].GetAttributeValue<EntityReference>("businessunitid"),
                        ["roletemplateid"] = null
                    }).ToArray());
            }
            Assert.Equal(ExpectedRoleColumns, query.ColumnSet.Columns);
            var rows = Roles.Values.Where(role => role.GetAttributeValue<string>("name") == F12MinimalRoleGrant.RoleName).ToArray();
            if (ExistingNamedRole)
            {
                rows = rows.Append(new Entity("role", Guid.Parse("77777777-7777-4777-8777-777777777777"))
                {
                    ["roleid"] = Guid.Parse("77777777-7777-4777-8777-777777777777"),
                    ["name"] = F12MinimalRoleGrant.RoleName,
                    ["businessunitid"] = new EntityReference("businessunit", BusinessUnit),
                    ["roletemplateid"] = null
                }).ToArray();
            }
            return new EntityCollection(rows);
        }

        /// <summary>只回傳查詢中指定主體的全部直接角色聯結。</summary>
        private EntityCollection ReadAssignments(QueryExpression query)
        {
            if (query.Criteria.Conditions.SingleOrDefault(condition => condition.AttributeName == "roleid") is { } roleCondition)
            {
                var roleIds = roleCondition.Values.OfType<Guid>().ToHashSet();
                return new EntityCollection(UserRoles.SelectMany(pair => pair.Value
                    .Where(roleIds.Contains)
                    .Select(roleId => new Entity("systemuserroles")
                    {
                        ["systemuserid"] = pair.Key,
                        ["roleid"] = roleId
                    })).ToArray());
            }
            var userId = query.Criteria.Conditions.Single(condition => condition.AttributeName == "systemuserid")
                .Values.Single() is Guid id ? id : throw new InvalidOperationException();
            var assignments = UserRoles[userId].Select(roleId => new Entity("systemuserroles")
            {
                ["systemuserid"] = AssignmentLookupsAreGuids ? userId : new EntityReference("systemuser", userId),
                ["roleid"] = AssignmentLookupsAreGuids ? roleId : new EntityReference("role", roleId)
            }).ToArray();
            if (UnexpectedAssignmentLookupType && assignments.Length > 0)
            {
                UnexpectedAssignmentLookupType = false;
                assignments[0]["systemuserid"] = "unexpected-sdk-shape";
            }
            return new EntityCollection(assignments);
        }

        /// <summary>建立只供失敗回收案例使用的既知角色複本與唯一 F12 權限。</summary>
        private void SeedFailedRole(Guid roleId, Guid businessUnitId)
        {
            Roles.Add(roleId, new Entity("role", roleId)
            {
                ["roleid"] = roleId,
                ["name"] = F12MinimalRoleGrant.RoleName,
                ["businessunitid"] = new EntityReference("businessunit", businessUnitId)
            });
            RolePrivileges.Add(roleId, [new RolePrivilege { PrivilegeId = Privilege, Depth = PrivilegeDepth.Global }]);
        }

        /// <summary>模擬 Dataverse 建立安全角色時自動附加的四項 SharePoint 權限。</summary>
        private static List<RolePrivilege> DefaultRolePrivileges() =>
        [
            new() { PrivilegeId = Guid.Parse("d71fc8d0-99bc-430e-abd7-d95c64f11e9c"), Depth = PrivilegeDepth.Global },
            new() { PrivilegeId = Guid.Parse("fecbd29c-df64-4ede-a611-47226b402c22"), Depth = PrivilegeDepth.Global },
            new() { PrivilegeId = Guid.Parse("cfdd12cf-090b-4599-8302-771962d2350a"), Depth = PrivilegeDepth.Global },
            new() { PrivilegeId = Guid.Parse("5eb85025-363b-46ea-a77e-ce24159cd231"), Depth = PrivilegeDepth.Global }
        ];

        /// <summary>建立含固定網域名稱及 BU 查閱的測試主體，不保存憑證或外部狀態。</summary>
        private static Entity User(Guid id, string name, bool wrongBusinessUnit) => new("systemuser", id)
        {
            ["systemuserid"] = id,
            ["domainname"] = "SPEECHMESSAGE\\" + name,
            ["isdisabled"] = false,
            ["businessunitid"] = new EntityReference("businessunit", wrongBusinessUnit ? Guid.NewGuid() : BusinessUnit)
        };
    }

}
