/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 CX-034／CX-036 父元件離線預檢只能由完整證據產生五個固定新增節點。
 * 主要功能與流程：讀取既有固定 V2 封存取證檔並驗雜湊。其餘資料為案內合成，包括當次
 * 組織、名稱盤點、欄位、外掛、有效角色、獨立時計與回滾。逐動詞比對原清冊及完整子欄。
 * 回應欄使用已發布的 entitylogicalname 和正式欄位 ID，注入舊拼法、欄型及可讀／可建旗標偏差。
 * 注入組織不符、占名、欄位／選項異動、通用角色、交易／回滾證據不完整及不同權威等故障，
 * 以 InvalidDataException 及沒有可用計畫作決定性斷言。並注入組件內容或世代漂移、帳戶同步步驟缺漏、歧義、錯篩選及冒用身分，逐例斷言沒有送出新增。
 * 以同一 SDK 替身確認 ExecutePrivilege 正式名稱及 ID 和兩個主體的有效權限，注入已撤銷、拒絕組誤授及回覆無效，驗證無新增及證據。
 * 以獨立欄鍵清單驗證當輪專用 SDK 訊息。注入未啟用、錯表、錯欄、重複正式識別與並行能力缺漏。
 * 註冊前重新查七種元件，模擬封存盤點後出現保留名稱、舊別名或從屬欄位，以及分頁或回覆缺件。
 * 逐列成功後重新查完整父子圖，注入後段漏列、重號、錯父、錯型及額外綁定，確認沒有成功回執或重送。
 * 首次註冊以獨立時計與無核定回合的前後查詢隔離，模擬授權競爭後須保留逐筆證據且無完成圖。
 * 以獨立租約模擬首次註冊回收；驗收失敗、取消或部分成功均須依正式識別及版本回滾。額外子列、錯誤主體、
 * 執行與操作主體重合、部署者兼任、錯誤版本與讀回殘留均不得產生清理成功回執。每案核對租約歸零，替身只保存合成 SDK 列。
 * 以單案 SDK 替身回放父子新增、讀回與回覆中斷，按發送筆數及原件目錄驗證中止，最後由測試刪除暫存目錄。
 * 使用邊界與維護：測試不讀真正角色、憑證或資料，不連 D365 或 SQL，不發布也不註冊。
 * 唯一輸入檔明示且限 32 KiB，同步關閉。所有合成主鍵只活在測試方法，沒有共用狀態或背景工作。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Preflight = SpeechMessage.Dynamics.Deployment.Schema.F12ParentDeploymentPreflight;
using WireFact = SpeechMessage.Dynamics.Deployment.Tests.Schema.F12ParentWireV2DeploymentTests.F12WireV2EvidenceFactAttribute;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>離線通過只證明新增圖與拒絕路徑，實環境證據需由可信部署端另取得。</summary>
public sealed class F12ParentDeploymentPreflightTests
{
    private const string Create = "new_F12CreateReservedAccount";
    private const string Legacy = "F12CreateReservedAccount";
    private const string ResponseEntityLogicalName = "entitylogicalname";

    /// <summary>
    /// 第一輪不能預先取得尚未存在的父主鍵。以獨立時計與空回合清冊啟動受限登錄，前後任一查詢
    /// 發現核定或不完整結果都拒絕簽發元件圖。一般預檢仍須拒絕空白交易證據。
    /// </summary>
    [WireFact]
    public void FirstRegistration_RequiresClockAndEmptyGrantsUntilFullReadback()
    {
        var wire = ReadWire();
        foreach (var fault in new[] { "ok", "clock", "clock-round", "clock-authority", "principal", "occupied",
            "granted", "partial", "cookie", "late-grant", "deployer", "same-principal" })
        {
            var (approval, observed) = NewFixture();
            var clock = new Preflight.ClockReadback(Guid.NewGuid(), observed.Target.ObservationId,
                approval.ClockAuthorityId, IndependentClockVerified: fault != "clock");
            if (fault == "clock-round") clock = clock with { ObservationId = Guid.NewGuid() };
            if (fault == "clock-authority") clock = clock with { AuthorityId = Guid.NewGuid() };
            var initial = new Preflight.FirstRegistration(observed.Target, observed.Components, observed.Options,
                observed.Columns, observed.Plugin, observed.Access, clock);
            if (fault == "same-principal")
            {
                approval = approval with { OperatorId = approval.ExecutorId };
                initial = initial with { Access = observed.Access with { OperatorId = approval.ExecutorId } };
                Assert.Throws<InvalidDataException>(() => Preflight.BuildForQualification(wire, approval, initial));
            }
            if (fault == "principal")
                initial = initial with { Access = observed.Access with { OperatorId = Guid.NewGuid() } };
            if (fault == "occupied")
                initial = initial with { Components = [] };
            Assert.Throws<InvalidDataException>(() => Preflight.Build(wire, approval, observed with { Transactions = null! }));

            using var cancellation = new CancellationTokenSource();
            var deployer = fault == "deployer" ? approval.OperatorId : Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-first-");
            try
            {
                var error = Record.Exception(() => F12ParentRegistration.RegisterForQualification(sdk, directory.FullName,
                    wire, approval, initial, deployer, sdk, _ => { }, cancellation.Token));
                if (fault == "ok") Assert.Null(error);
                else Assert.IsType<InvalidDataException>(error);
                Assert.Equal(fault is "ok" or "late-grant" ? 121 : 0, sdk.Creates);
                Assert.Equal(fault == "ok", File.Exists(Path.Combine(directory.FullName, "f12-registered-graph.json")));
                if (fault != "ok") continue;
                Assert.Equal(2, sdk.GrantReads);
                Assert.Equal(121, sdk.Deleted);
                Assert.Equal(0, sdk.OpenLeases);
                Assert.True(File.Exists(Path.Combine(directory.FullName, "f12-rollback-verified.json")));
                using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-qualification-only.json")));
                Assert.Equal(clock.EvidenceId, json.RootElement.GetProperty("clock").GetProperty("evidenceId").GetGuid());
                Assert.False(json.RootElement.GetProperty("businessEnabled").GetBoolean());
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>
    /// 以獨立讀回替身重播首輪失敗。授權圖外的子列、欄位或版本變動均須阻止整批刪除；
    /// 已提交但讀回殘留或回覆遺失時不可重送或簽發成功回執。取消只停止驗收，仍須排空清理。
    /// </summary>
    [WireFact]
    public void QualificationRollbackRequiresOwnedGraphAndVerifiedAbsence()
    {
        var wire = ReadWire();
        foreach (var fault in new[] { "qualification-failure", "cancel", "lost", "lost-first", "lost-child", "rollback-extra", "rollback-replaced", "rollback-version",
            "rollback-shape", "rollback-deployer", "rollback-residue", "rollback-name", "rollback-unknown" })
        {
            var (approval, observed) = NewFixture();
            var clock = new Preflight.ClockReadback(Guid.NewGuid(), observed.Target.ObservationId, approval.ClockAuthorityId, true);
            var initial = new Preflight.FirstRegistration(observed.Target, observed.Components, observed.Options,
                observed.Columns, observed.Plugin, observed.Access, clock);
            using var cancellation = new CancellationTokenSource();
            var deployer = Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-rollback-");
            try
            {
                var failure = Record.Exception(() => F12ParentRegistration.RegisterForQualification(sdk, directory.FullName,
                    wire, approval, initial, deployer, sdk, _ =>
                    {
                        if (fault == "qualification-failure") throw new InvalidOperationException();
                    }, cancellation.Token));
                if (fault == "qualification-failure") Assert.IsType<InvalidOperationException>(failure);
                else if (fault == "cancel") Assert.IsType<OperationCanceledException>(failure);
                else if (fault is "lost" or "lost-first" or "rollback-unknown") Assert.IsType<TimeoutException>(failure);
                else if (fault == "lost-child")
                    Assert.Collection(Assert.IsType<AggregateException>(failure).InnerExceptions,
                        error => Assert.IsType<TimeoutException>(error), error => Assert.IsType<InvalidDataException>(error));
                else Assert.IsType<InvalidDataException>(failure);
                var expected = fault switch
                {
                    "cancel" => 2,
                    "lost" => 1,
                    "qualification-failure" or "rollback-residue" or "rollback-name" or "rollback-unknown" => 121,
                    _ => 0
                };
                Assert.Equal(expected, sdk.Deleted);
                Assert.Equal(expected == 0 ? 0 : 1, sdk.Transactions);
                Assert.Equal(0, sdk.OpenLeases);
                Assert.Equal(fault is "qualification-failure" or "cancel" or "lost" or "lost-first",
                    File.Exists(Path.Combine(directory.FullName, "f12-rollback-verified.json")));
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>逐列檢查同一父動作的正式主鍵，模擬錯綁、重複回應和逾時後立即停止，原始送出紀錄應保留。</summary>
    [WireFact]
    public void Registration_StopsAtUncertainChildWithoutRepeatingCreates()
    {
        var bytes = ReadWire();
        foreach (var fault in new[] { "ok", "guard-all-update", "lost", "duplicate", "foreign", "wrong-parent", "cancel", "wrong-deployer", "wrong-type", "denied-deployer" })
        {
            var (approval, observed) = NewFixture();
            using var cancellation = new CancellationTokenSource();
            var deployer = fault == "denied-deployer" ? observed.Access.DeniedPrincipalId : Guid.NewGuid();
            if (fault == "wrong-type")
            {
                // 即便三份來源彼此吻合，錯誤入口仍不可取得註冊權。
                var other = approval.Plugin with { TypeName = "Synthetic.Other" };
                approval = approval with { Plugin = other };
                observed = observed with
                {
                    Plugin = observed.Plugin! with { Identity = other },
                    Transactions = observed.Transactions! with { Plugin = other }
                };
            }
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access!, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-sdk-");
            try
            {
                var error = Record.Exception(() => F12ParentRegistration.Apply(sdk, directory.FullName,
                    bytes, approval, observed, deployer, cancellation.Token));
                bool success = fault is "ok" or "guard-all-update";
                if (success)
                {
                    Assert.Null(error);
                    Assert.Equal(5, sdk.Parents.Count);
                    Assert.Equal(37, sdk.Requests);
                    Assert.Equal(79, sdk.Responses);
                    Assert.Equal(121, sdk.Reads);
                    Assert.Equal(11, sdk.GuardReads);
                    Assert.Equal(new[] { approval.OperatorId, observed.Access!.DeniedPrincipalId }, sdk.PrivilegePrincipals);
                    using var privilegeReceipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-execute-privilege.json")));
                    var privilegeJson = privilegeReceipt.RootElement;
                    Assert.Equal(observed.Target.ObservationId, privilegeJson.GetProperty("observationId").GetGuid());
                    Assert.Equal(approval.Privilege.Id, privilegeJson.GetProperty("privilege").GetProperty("id").GetGuid());
                    Assert.Equal(approval.OperatorId, privilegeJson.GetProperty("operatorId").GetGuid());
                    Assert.Equal(observed.Access.DeniedPrincipalId, privilegeJson.GetProperty("deniedPrincipalId").GetGuid());
                    using var storageReceipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-published-storage.json")));
                    var storage = storageReceipt.RootElement;
                    Assert.Equal(observed.Target.ObservationId, storage.GetProperty("observationId").GetGuid());
                    var tables = storage.GetProperty("tables").EnumerateArray().ToArray();
                    Assert.Equal(4, tables.Length);
                    Assert.All(tables, table => Assert.True(table.GetProperty("optimisticConcurrency").GetBoolean()));
                    var keys = tables.SelectMany(table => table.GetProperty("keys").EnumerateArray()).ToArray();
                    Assert.Equal(8, keys.Length);
                    Assert.Equal(8, keys.Select(key => key.GetProperty("metadataId").GetGuid()).Distinct().Count());
                    Assert.All(keys, key => Assert.Equal("Active", key.GetProperty("status").GetString()));
                    Assert.Equal(8, sdk.StorageKeyReads);
                    using var namesReceipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-unoccupied-names.json")));
                    var names = namesReceipt.RootElement;
                    Assert.Equal(observed.Target.ObservationId, names.GetProperty("observationId").GetGuid());
                    Assert.Equal(7, sdk.NameReads.Count);
                    Assert.Equal(7, names.GetProperty("tables").GetArrayLength());
                    Assert.Equal(6, names.GetProperty("names").GetArrayLength());
                    Assert.Equal(3, sdk.GraphReads.Count);
                    using var graphReceipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-registered-graph.json")));
                    var graph = graphReceipt.RootElement;
                    Assert.Equal(observed.Target.ObservationId, graph.GetProperty("target").GetProperty("observationId").GetGuid());
                    Assert.Equal(approval.ApprovalId, graph.GetProperty("approvalId").GetGuid());
                    Assert.Equal(approval.Plugin.AssemblySha256, graph.GetProperty("plugin").GetProperty("assemblySha256").GetString());
                    var parents = graph.GetProperty("actions").EnumerateArray().Select(row => row.GetProperty("customApiId").GetGuid());
                    Assert.True(sdk.Parents.SetEquals(parents));
                    using var planDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-plan.json")));
                    using var componentsDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-components.json")));
                    Assert.Equal(SchemaFiles.HashValue(planDoc.RootElement), graph.GetProperty("planSha256").GetString());
                    Assert.Equal(SchemaFiles.HashValue(new
                        {
                            Plan = planDoc.RootElement,
                            Plugin = graph.GetProperty("plugin"),
                            Privilege = graph.GetProperty("privilege"),
                            Components = componentsDoc.RootElement
                        }),
                        graph.GetProperty("graphSha256").GetString());
                    using var guardReceipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory.FullName, "f12-account-guards.json")));
                    var guardJson = guardReceipt.RootElement;
                    Assert.Equal(observed.Target.ObservationId, guardJson.GetProperty("observationId").GetGuid());
                    Assert.Equal(approval.Plugin.AssemblyId, guardJson.GetProperty("assemblyId").GetGuid());
                    var assembly = guardJson.GetProperty("assembly");
                    Assert.Equal(31L, assembly.GetProperty("rowVersion").GetInt64());
                    Assert.Equal(approval.Plugin.TypeId, assembly.GetProperty("parentTypeId").GetGuid());
                    Assert.Equal(approval.Plugin.AssemblySha256, assembly.GetProperty("sha256").GetString());
                    var rows = guardJson.GetProperty("guards").EnumerateArray().ToArray();
                    Assert.Collection(rows,
                        row => Assert.Equal("Create", row.GetProperty("message").GetString()),
                        row => Assert.Equal("Update", row.GetProperty("message").GetString()));
                    Assert.Equal(new[] { true, fault == "guard-all-update" },
                        rows.Select(row => row.GetProperty("allAttributes").GetBoolean()));
                    Assert.Equal(2, rows.Select(row => row.GetProperty("stepId").GetGuid()).Distinct().Count());
                }
                else
                {
                    if (fault == "lost") Assert.IsType<TimeoutException>(error);
                    else if (fault == "cancel")
                    {
                        Assert.IsType<OperationCanceledException>(error);
                        Assert.True(File.Exists(Path.Combine(directory.FullName, "f12-002-created.json")));
                        Assert.Equal(1, sdk.Reads);
                    }
                    else Assert.IsType<InvalidDataException>(error);
                    var early = fault is "denied-deployer" or "foreign" or "wrong-deployer" or "wrong-type";
                    Assert.Equal(early ? 0 : 2, sdk.Creates);
                    if (early) Assert.Empty(directory.GetFiles());
                    else Assert.True(File.Exists(Path.Combine(directory.FullName, "f12-002-intent.json")));
                }
                Assert.Equal(success, File.Exists(Path.Combine(directory.FullName, "f12-components.json")));
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>固定父圖即使合格，空步驟、不完整分頁、錯組織關聯或未覆蓋保留欄等故障均須在首寫前拒絕。</summary>
    [WireFact]
    public void RegistrationRejectsUnprovenAccountGuardsBeforeAnyCreate()
    {
        var bytes = ReadWire();
        foreach (var fault in new[] { "guard-absent", "guard-duplicate", "guard-incomplete", "guard-inactive",
            "guard-async", "guard-stage", "guard-unsupported", "guard-impersonation", "guard-filter",
            "guard-foreign-message", "guard-foreign-filter", "guard-foreign-assembly", "guard-shared-type",
            "guard-unscoped-create", "assembly-stale", "assembly-duplicate", "assembly-malformed", "assembly-replaced",
            "assembly-foreign", "assembly-content-too-large", "assembly-wrong-parent" })
        {
            var (approval, observed) = NewFixture();
            using var cancellation = new CancellationTokenSource();
            var deployer = Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access!, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-guard-reject-");
            try
            {
                var rejected = Record.Exception(() => F12ParentRegistration.Apply(sdk, directory.FullName,
                    bytes, approval, observed, deployer, cancellation.Token));
                Assert.True(rejected is InvalidDataException, fault);
                Assert.Equal(0, sdk.Creates);
                Assert.Empty(directory.GetFiles());
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>重驗專用權限 ID、兩主體有效授權及結果形狀。即使封存預檢合格，漂移時仍須在首寫前停止。</summary>
    [WireFact]
    public void RegistrationRejectsExecutePrivilegeDriftBeforeAnyCreate()
    {
        var bytes = ReadWire();
        foreach (var fault in new[] { "privilege-missing", "privilege-wrong-id", "privilege-wrong-name",
            "privilege-incomplete", "privilege-revoked", "privilege-denied-granted", "privilege-result-missing",
            "privilege-empty-id", "privilege-local", "privilege-denied-local" })
        {
            var (approval, observed) = NewFixture();
            using var cancellation = new CancellationTokenSource();
            var deployer = Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access!, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-privilege-reject-");
            try
            {
                var rejected = Record.Exception(() => F12ParentRegistration.Apply(sdk, directory.FullName,
                    bytes, approval, observed, deployer, cancellation.Token));
                Assert.True(rejected is InvalidDataException, fault);
                Assert.Equal(0, sdk.Creates);
                Assert.Empty(directory.GetFiles());
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>部署前須直接讀發布版的專用鍵訊息及並行旗標。故障時既不能送 Create，也不能寫成功回執。</summary>
    [WireFact]
    public void RegistrationRejectsUnprovenPublishedStorageBeforeAnyCreate()
    {
        var bytes = ReadWire();
        foreach (var fault in new[] { "no-concurrency", "unknown-concurrency", "foreign-table", "no-table",
            "key-missing", "key-disabled", "key-wrong-column", "key-wrong-table", "key-empty-id", "key-duplicate-id" })
        {
            var (approval, observed) = NewFixture();
            using var cancellation = new CancellationTokenSource();
            var deployer = Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access!, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-storage-reject-");
            try
            {
                var rejected = Record.Exception(() => F12ParentRegistration.Apply(sdk, directory.FullName,
                    bytes, approval, observed, deployer, cancellation.Token));
                Assert.True(rejected is InvalidDataException, fault);
                Assert.Equal(0, sdk.Creates);
                Assert.Empty(directory.GetFiles());
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>盤點檔曾查無，當次看到新元件、舊別名、子列或不完整回覆時仍須零 Create。</summary>
    [WireFact]
    public void RegistrationRejectsNameDriftBeforeAnyCreate()
    {
        var bytes = ReadWire();
        foreach (var fault in new[] { "names-legacy", "names-parent", "names-child", "names-paged", "names-cookie",
            "names-unknown", "names-wrong-collection", "names-canceled" })
        {
            var (approval, observed) = NewFixture();
            using var cancellation = new CancellationTokenSource();
            var deployer = Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access!, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-occupancy-reject-");
            try
            {
                var rejected = Record.Exception(() => F12ParentRegistration.Apply(sdk, directory.FullName,
                    bytes, approval, observed, deployer, cancellation.Token));
                if (fault == "names-canceled")
                    Assert.IsType<OperationCanceledException>(rejected);
                else
                    Assert.True(rejected is InvalidDataException, fault);
                Assert.NotEmpty(sdk.NameReads);
                Assert.Equal(0, sdk.Creates);
                Assert.Empty(directory.GetFiles());
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>各列最初均通過。最後依同版同輪父子範圍整批重查，任何圖形偏差不得產生完整回執。</summary>
    [WireFact]
    public void RegistrationRejectsGraphDriftAfterAllCreates()
    {
        var bytes = ReadWire();
        foreach (var fault in new[] { "graph-legacy", "graph-missing", "graph-duplicate", "graph-wrong-id",
            "graph-wrong-plugin", "graph-wrong-parent", "graph-type", "graph-extra-reference", "graph-paged", "graph-canceled" })
        {
            var (approval, observed) = NewFixture();
            using var cancellation = new CancellationTokenSource();
            var deployer = Guid.NewGuid();
            var sdk = new RegistrationService(observed.Target, approval.Plugin, observed.Access!, fault, cancellation, deployer);
            var directory = Directory.CreateTempSubdirectory("f12-graph-reject-");
            try
            {
                var error = Record.Exception(() => F12ParentRegistration.Apply(sdk, directory.FullName,
                    bytes, approval, observed, deployer, cancellation.Token));
                if (fault == "graph-canceled") Assert.IsType<OperationCanceledException>(error);
                else Assert.True(error is InvalidDataException, fault);
                Assert.Equal(121, sdk.Creates);
                Assert.Equal(121, sdk.Reads);
                Assert.NotEmpty(sdk.GraphReads);
                Assert.True(File.Exists(Path.Combine(directory.FullName, "f12-121-created.json")));
                Assert.False(File.Exists(Path.Combine(directory.FullName, "f12-registered-graph.json")));
                Assert.False(File.Exists(Path.Combine(directory.FullName, "f12-components.json")));
            }
            finally { directory.Delete(true); }
        }
    }

    /// <summary>單案保存有界合成元件，供逐列及成圖讀回；未預期 SDK 訊息立即失敗。</summary>
    private sealed class RegistrationService(Preflight.Target target, Preflight.PluginIdentity parent, Preflight.AccessReadback access, string fault,
        CancellationTokenSource cancellation, Guid deployer) : SchemaMetadataTests.MetadataService, IOrganizationConnector
    {
        /// <summary>依序計算清理連線、交易及刪除數，以檢查不確定回覆沒有觸發重送。</summary>
        internal int OpenLeases, Transactions, Deleted;
        private int connections;

        /// <summary>各租約共用案例內的合成資料庫，釋放時扣除持有數，禁止超出核定複本。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Assert.Equal(0, OpenLeases);
            if (fault == "lost-first") NameReads.Clear();
            connections++;
            OpenLeases++;
            return new OrganizationLease(this, () => OpenLeases--);
        }

        private Entity? last;
        private readonly List<Entity> registered = new(121);
        /// <summary>保存當次成功建立的父動作主鍵供子列驗證，隨測試替身一起釋放。</summary>
        internal readonly HashSet<Guid> Parents = new();
        /// <summary>每案獨立計數，用於驗證中斷後停止操作與成功情境的完整基數。</summary>
        internal int Creates, Reads, Requests, Responses;

        /// <summary>空核定清冊必須在首次新增前及完整讀回後各驗一次，測試用此值注入第二次才出現的核定列。</summary>
        internal int GrantReads { get; private set; }
        private const string AssemblyName = "SpeechMessage.Dynamics.F12.Plugins";
        private const string ParentName = "SpeechMessage.Dynamics.Platform.Plugins.F12.F12ParentV2Plugin";
        private readonly Guid[] typeIds = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid[] messageIds = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid[] filterIds = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid[] stepIds = [Guid.NewGuid(), Guid.NewGuid()];

        /// <summary>測試內的唯讀組件與步驟查詢次數，確定首寫前已向同一個 SDK 取證。</summary>
        internal int GuardReads { get; private set; }

        /// <summary>保存兩個合成主體的權限查詢順序，確定首寫前核對原核准操作者及另一拒絕對照。</summary>
        internal readonly List<Guid> PrivilegePrincipals = new();

        /// <summary>以合成借用租約記錄各保留名稱查詢。重複同表請求會立即失敗。</summary>
        internal readonly HashSet<string> NameReads = new(StringComparer.Ordinal);

        /// <summary>完整圖重查須在最後一次逐列讀回後依元件表各查一次。</summary>
        internal readonly HashSet<string> GraphReads = new(StringComparer.Ordinal);

        private readonly Guid duplicatedKeyId = Guid.NewGuid();
        private readonly Dictionary<(string Table, string Key), string> expectedStorageKeys = new()
        {
            [("account", "new_ak_tenant")] = "new_tenantcode",
            [("account", "new_ak_tenantapplication")] = "new_applicationid",
            [("account", "new_ak_f12protectedcode")] = "new_f12protectedcode",
            [("new_f12reservation", "new_ak_f12app")] = "new_applicationguid",
            [("new_f12reservation", "new_ak_f12code")] = "new_code",
            [("new_f12reservation", "new_ak_f12reservationop")] = "new_reserveoperation",
            [("new_f12roundgrant", "new_ak_f12roundgrant_application")] = "new_applicationguid",
            [("new_f12clockauthority", "new_ak_f12clockauthority")] = "new_name",
        };

        /// <summary>每把必要鍵應以指定表及名稱讀一次。消耗合成清單供逐筆斷言。</summary>
        internal int StorageKeyReads => 8 - expectedStorageKeys.Count;

        /// <summary>提供專屬型別及同一 account 訊息、篩選器與執行步驟。實際查詢參數須夠窄；單案可擾動任一正式值。</summary>
        public override EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal(1, read.PageInfo.PageNumber);
            if (read.EntityName == "new_f12roundgrant")
            {
                Assert.Equal(1, read.PageInfo.Count);
                Assert.Empty(read.ColumnSet.Columns);
                Assert.False(read.ColumnSet.AllColumns);
                Assert.Empty(read.Criteria.Conditions);
                GrantReads++;
                var grants = new EntityCollection { MoreRecords = fault == "partial" };
                if (fault == "cookie") grants.PagingCookie = "next-page";
                if (fault == "granted" || fault == "late-grant" && GrantReads == 2)
                    grants.Entities.Add(new Entity(read.EntityName, Guid.NewGuid()));
                return grants;
            }
            if (connections == 1 && fault != "lost-first")
            {
                var rows = registered.Where(item => item.LogicalName == read.EntityName).ToList();
                Assert.Equal(fault == "lost-child" && read.EntityName != "customapi" ? 1 : rows.Count + 1, read.PageInfo.Count);
                if (read.EntityName == "customapiresponseproperty" && fault == "rollback-extra")
                    rows.Add(new Entity(read.EntityName, Guid.NewGuid()));
                if (read.EntityName == "customapi" && fault == "rollback-replaced") rows[0]["versionnumber"] = 999L;
                if (read.EntityName == "customapi" && fault == "rollback-version") rows[0]["versionnumber"] = 0L;
                if (read.EntityName == "customapi" && fault == "rollback-shape") rows[0]["executeprivilegename"] = "foreign";
                return new EntityCollection(rows) { EntityName = read.EntityName };
            }
            if (connections == 2 || fault == "lost-first" && connections == 1)
            {
                Assert.Empty(registered);
                if (read.Criteria.Conditions.SingleOrDefault()?.AttributeName == read.EntityName + "id")
                {
                    var ids = read.Criteria.Conditions.Single().Values.Cast<Guid>();
                    Assert.All(ids, id => Assert.NotEqual(Guid.Empty, id));
                    var remaining = new EntityCollection { EntityName = read.EntityName };
                    if (fault == "rollback-residue") remaining.Entities.Add(new Entity(read.EntityName, ids.First()));
                    return remaining;
                }
                return ReadReservedNames(read);
            }
            if (Creates != 0) return ReadRegisteredGraph(read);
            if (read.EntityName is "workflow" or "customapi" or "customapirequestparameter" or "customapiresponseproperty" ||
                read.PageInfo.Count == 1)
                return ReadReservedNames(read);
            Assert.Equal(2, read.PageInfo.Count);
            object Value(string column) => Assert.Single(read.Criteria.Conditions.Where(c => c.AttributeName == column)).Values[0];
            if (read.EntityName == "privilege")
            {
                Assert.Equal(access.Privilege.Name, Value("name"));
                Assert.Equal("name", Assert.Single(read.ColumnSet.Columns));
                var privileges = new EntityCollection { MoreRecords = fault == "privilege-incomplete" };
                if (fault != "privilege-missing")
                    privileges.Entities.Add(new Entity("privilege", fault == "privilege-wrong-id" ? Guid.NewGuid() : access.Privilege.Id)
                    {
                        ["name"] = fault == "privilege-wrong-name" ? "prvDifferent" : access.Privilege.Name
                    });
                return privileges;
            }
            GuardReads++;
            if (read.EntityName == "pluginassembly")
            {
                bool content = read.ColumnSet.Columns.Contains("content");
                Assert.Equal(content ? parent.AssemblyId : AssemblyName,
                    Value(content ? "pluginassemblyid" : "name"));
                var assembly = new Entity("pluginassembly", fault == "assembly-foreign" ? Guid.NewGuid() : parent.AssemblyId)
                {
                    ["name"] = AssemblyName,
                    ["version"] = "1.0.0.0",
                    ["versionnumber"] = content && fault == "assembly-replaced" ? 32L : 31L
                };
                if (content)
                    assembly["content"] = fault switch
                    {
                        "assembly-stale" => "AwIB",
                        "assembly-malformed" => "$",
                        "assembly-content-too-large" => new string('A', 5_600_000),
                        _ => "AQID",
                    };
                var assemblies = new EntityCollection();
                assemblies.Entities.Add(assembly);
                if (fault == "assembly-duplicate") assemblies.MoreRecords = true;
                return assemblies;
            }
            if (read.EntityName == "plugintype" && Equals(Value("typename"), ParentName))
            {
                Assert.Equal(parent.AssemblyId, Value("pluginassemblyid"));
                var types = new EntityCollection();
                types.Entities.Add(new Entity("plugintype", fault == "assembly-wrong-parent" ? Guid.NewGuid() : parent.TypeId)
                {
                    ["typename"] = ParentName,
                    ["pluginassemblyid"] = new EntityReference("pluginassembly", parent.AssemblyId)
                });
                return types;
            }
            var index = read.EntityName switch
            {
                "plugintype" => Assert.IsType<string>(Value("typename")).Contains("Create", StringComparison.Ordinal) ? 0 : 1,
                "sdkmessage" => Assert.IsType<string>(Value("name")) == "Create" ? 0 : 1,
                "sdkmessagefilter" => Array.IndexOf(messageIds, Assert.IsType<Guid>(Value("sdkmessageid"))),
                "sdkmessageprocessingstep" => Array.IndexOf(typeIds, Assert.IsType<Guid>(Value("eventhandler"))),
                _ => throw new InvalidOperationException("Unexpected fixture table.")
            };
            Assert.InRange(index, 0, 1);

            var message = index == 0 ? "Create" : "Update";
            if (read.EntityName == "plugintype") Assert.Equal(parent.AssemblyId, Value("pluginassemblyid"));
            if (read.EntityName == "sdkmessagefilter") Assert.Equal("account", Value("primaryobjecttypecode"));
            bool AtUpdate(string name) => index == 1 && fault == name;
            var row = read.EntityName switch
            {
                "plugintype" => new Entity(read.EntityName, AtUpdate("guard-shared-type") ? parent.TypeId : typeIds[index])
                {
                    ["typename"] = Value("typename"),
                    ["pluginassemblyid"] = new EntityReference("pluginassembly",
                        AtUpdate("guard-foreign-assembly") ? Guid.NewGuid() : parent.AssemblyId)
                },
                "sdkmessage" => new Entity(read.EntityName, messageIds[index]) { ["name"] = message },
                "sdkmessagefilter" => new Entity(read.EntityName, filterIds[index])
                {
                    ["primaryobjecttypecode"] = "account",
                    ["sdkmessageid"] = new EntityReference("sdkmessage", messageIds[index])
                },
                _ => new Entity(read.EntityName, stepIds[index])
                {
                    ["eventhandler"] = new EntityReference("plugintype", typeIds[index]),
                    ["sdkmessageid"] = new EntityReference("sdkmessage", messageIds[AtUpdate("guard-foreign-message") ? 0 : index]),
                    ["sdkmessagefilterid"] = new EntityReference("sdkmessagefilter", filterIds[AtUpdate("guard-foreign-filter") ? 0 : index]),
                    ["stage"] = new OptionSetValue(AtUpdate("guard-stage") ? 40 : 20),
                    ["mode"] = new OptionSetValue(AtUpdate("guard-async") ? 1 : 0),
                    ["statecode"] = new OptionSetValue(AtUpdate("guard-inactive") ? 1 : 0),
                    ["supporteddeployment"] = new OptionSetValue(AtUpdate("guard-unsupported") ? 1 : 0),
                    ["impersonatinguserid"] = AtUpdate("guard-impersonation") ? new EntityReference("systemuser", Guid.NewGuid()) : null,
                    ["filteringattributes"] = index == 0 ? (fault == "guard-unscoped-create" ? "name" : null)
                        : AtUpdate("guard-all-update") ? null : AtUpdate("guard-filter") ? "new_f12protectedcode"
                        : "new_f12protectedcode,new_f12rehearsalbaselineid"
                }
            };

            var result = new EntityCollection();
            if (read.EntityName == "sdkmessageprocessingstep" && AtUpdate("guard-absent")) return result;
            result.Entities.Add(row);
            if (read.EntityName != "sdkmessageprocessingstep") return result;
            if (AtUpdate("guard-duplicate")) result.Entities.Add(new Entity(read.EntityName, Guid.NewGuid()));
            result.MoreRecords = AtUpdate("guard-incomplete");
            return result;
        }

        /// <summary>
        /// 以獨立清單檢查單次 SDK 查詢涵蓋五個父名與舊別名。從屬元件必須以父正式欄定位；
        /// 注入有列、缺回覆、續頁、錯集合與取消，不能繼續註冊。
        /// </summary>
        private EntityCollection ReadReservedNames(QueryExpression read)
        {
            Assert.Equal(1, read.PageInfo.Count);
            Assert.True(NameReads.Add(read.EntityName));
            var (parentTable, parentColumn, nameColumn) = read.EntityName switch
            {
                "sdkmessage" => (null, null, "name"),
                "workflow" or "customapi" => (null, null, "uniquename"),
                "sdkmessagefilter" or "sdkmessageprocessingstep" => ("sdkmessage", "sdkmessageid", "name"),
                "customapirequestparameter" or "customapiresponseproperty" => ("customapi", "customapiid", "uniquename"),
                _ => throw new InvalidOperationException("Unexpected reservation scope.")
            };
            ConditionExpression filter;
            if (parentTable is null)
            {
                Assert.Empty(read.LinkEntities);
                filter = Assert.Single(read.Criteria.Conditions);
            }
            else
            {
                Assert.Empty(read.Criteria.Conditions);
                var link = Assert.Single(read.LinkEntities);
                Assert.Equal(parentTable, link.LinkToEntityName);
                Assert.Equal(parentColumn, link.LinkToAttributeName);
                Assert.Equal(parentColumn, link.LinkFromAttributeName);
                Assert.Equal(JoinOperator.Inner, link.JoinOperator);
                filter = Assert.Single(link.LinkCriteria.Conditions);
            }
            Assert.Equal(nameColumn, filter.AttributeName);
            Assert.Equal(ConditionOperator.In, filter.Operator);
            var names = filter.Values.Cast<string>().ToArray();
            Assert.Equal(F12ParentActionDeployment.NamesToInspect(), names);
            Assert.Contains(Legacy, names);
            Assert.Contains(F12ParentDeploymentPreflightTests.Create, names);
            var result = new EntityCollection { EntityName = read.EntityName };
            if (connections == 2 && fault == "rollback-name") result.MoreRecords = true;
            if ((fault, read.EntityName) is ("names-legacy", "sdkmessage") or ("names-parent", "customapi")
                or ("names-child", "customapiresponseproperty"))
                result.Entities.Add(new Entity(read.EntityName, Guid.NewGuid()));
            if (fault == "names-paged") result.MoreRecords = true;
            if (fault == "names-cookie") result.PagingCookie = "synthetic-next-page";
            if (fault == "names-wrong-collection") result.EntityName = "contact";
            if (fault == "names-canceled") cancellation.Cancel();
            return fault == "names-unknown" ? null! : result;
        }

        /// <summary>
        /// 核對有界查詢的父名稱與父 GUID。故障只作用於最後一份讀回，不改合成 Create 或個別 Retrieve。
        /// </summary>
        private EntityCollection ReadRegisteredGraph(QueryExpression read)
        {
            Assert.Equal(121, Reads);
            Assert.True(GraphReads.Add(read.EntityName));
            Assert.Empty(read.LinkEntities);
            var filter = Assert.Single(read.Criteria.Conditions);
            Assert.Equal(ConditionOperator.In, filter.Operator);
            var isParent = read.EntityName == "customapi";
            Assert.Equal(isParent ? "uniquename" : "customapiid", filter.AttributeName);
            var rows = new List<Entity>();
            foreach (var item in registered.Where(item => item.LogicalName == read.EntityName).Reverse())
            {
                var copy = new Entity(item.LogicalName, item.Id);
                foreach (var pair in item.Attributes) copy[pair.Key] = pair.Value;
                rows.Add(copy);
            }
            Assert.NotEmpty(rows);
            Assert.Equal(rows.Count + 1, read.PageInfo.Count);
            if (isParent)
                Assert.Equal(F12ParentActionDeployment.NamesToInspect(), filter.Values.Cast<string>());
            else
                Assert.True(Parents.SetEquals(filter.Values.Cast<Guid>()));
            var first = rows[0];
            if (isParent && fault == "graph-legacy")
                rows.Add(new Entity("customapi", Guid.NewGuid()) { ["uniquename"] = Legacy });
            if (isParent && fault == "graph-wrong-plugin")
                first["plugintypeid"] = new EntityReference("plugintype", Guid.NewGuid());
            if (read.EntityName == "customapirequestparameter")
            {
                if (fault == "graph-missing") rows.RemoveAt(0);
                if (fault == "graph-duplicate") rows[^1] = first;
                if (fault == "graph-wrong-id") first.Id = Guid.NewGuid();
                if (fault == "graph-wrong-parent")
                    first["customapiid"] = new EntityReference("customapi",
                        Parents.First(id => id != first.GetAttributeValue<EntityReference>("customapiid").Id));
                if (fault == "graph-type") first["type"] = new OptionSetValue(12);
            }
            if (read.EntityName == "customapiresponseproperty" && fault == "graph-extra-reference")
                rows.First(item => !item.Contains("entitylogicalname"))["entitylogicalname"] = "contact";
            if (fault == "graph-canceled") cancellation.Cancel();
            return new EntityCollection(rows) { EntityName = read.EntityName, MoreRecords = fault == "graph-paged" };
        }

        /// <summary>實際接收 SDK Create 及 Retrieve，從父正式主鍵檢查關聯。第二列故障時禁止送第三列。</summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse { Results = { ["Detail"] = new OrganizationDetail
                {
                    OrganizationId = fault == "foreign" ? Guid.NewGuid() : target.OrganizationId,
                    UniqueName = target.Organization, OrganizationVersion = target.ServerVersion.ToString()
                } } };
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = target.OrganizationId,
                    ["UserId"] = fault == "wrong-deployer" || connections > 0 && fault == "rollback-deployer" ? Guid.NewGuid() : deployer } };
            if (request is RetrieveUserPrivilegesRequest readPrivileges)
            {
                Assert.Equal(0, Creates);
                var isOperator = readPrivileges.UserId == access.OperatorId;
                Assert.True(isOperator || readPrivileges.UserId == access.DeniedPrincipalId);
                PrivilegePrincipals.Add(readPrivileges.UserId);
                var response = new RetrieveUserPrivilegesResponse();
                if (!isOperator || fault != "privilege-result-missing")
                {
                    var hasAccess = isOperator ? fault != "privilege-revoked" : fault is "privilege-denied-granted" or "privilege-denied-local";
                    response.Results["RolePrivileges"] = hasAccess
                        ? new[] { new RolePrivilege
                        {
                            PrivilegeId = fault == "privilege-empty-id" ? Guid.Empty : access.Privilege.Id,
                            Depth = fault is "privilege-local" or "privilege-denied-local" ? PrivilegeDepth.Local : PrivilegeDepth.Global
                        } }
                        : Array.Empty<RolePrivilege>();
                }
                return response;
            }
            if (request is ExecuteTransactionRequest transaction)
            {
                Assert.Equal(1, connections);
                Assert.Equal(1, ++Transactions);
                Assert.True(transaction.ReturnResponses);
                Assert.Equal(registered.Count, transaction.Requests.Count);
                var responses = new OrganizationResponseCollection();
                foreach (var item in transaction.Requests)
                {
                    var delete = Assert.IsType<DeleteRequest>(item);
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
                    var row = Assert.Single(registered, candidate => candidate.Id == delete.Target.Id);
                    Assert.Equal(row.LogicalName, delete.Target.LogicalName);
                    Assert.Equal(row.GetAttributeValue<long>("versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture),
                        delete.Target.RowVersion);
                    Assert.DoesNotContain(registered, other => other.GetAttributeValue<EntityReference>("customapiid")?.Id == row.Id);
                    registered.Remove(row);
                    Deleted++;
                    responses.Add(new DeleteResponse());
                }
                NameReads.Clear();
                if (fault == "rollback-unknown") throw new TimeoutException();
                return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
            }
            if (request is CreateRequest create)
            {
                Assert.Equal("SpeechMessageCore", create.Parameters["SolutionUniqueName"]);
                Creates++;
                if (Creates == 2 && fault == "lost" || Creates == 1 && fault == "lost-first") throw new TimeoutException();
                var row = create.Target;
                Assert.Equal(Guid.Empty, row.Id);
                var id = Guid.NewGuid();
                if (row.LogicalName == "customapi")
                {
                    Assert.True(Parents.Add(id));
                    Assert.Equal(0, row.GetAttributeValue<OptionSetValue>("bindingtype").Value);
                    Assert.False(Assert.IsType<bool>(row["isfunction"]));
                }
                else
                {
                    Assert.Contains(row.GetAttributeValue<EntityReference>("customapiid").Id, Parents);
                    if (row.LogicalName == "customapirequestparameter")
                    {
                        Assert.False(Assert.IsType<bool>(row["isoptional"]));
                        Requests++;
                    }
                    else
                    {
                        Assert.Equal("customapiresponseproperty", row.LogicalName);
                        Responses++;
                    }
                    if (fault == "duplicate") id = Parents.First();
                }
                last = new Entity(row.LogicalName, id);
                foreach (var pair in row.Attributes) last[pair.Key] = pair.Value;
                last["versionnumber"] = (long)Creates;
                registered.Add(last);
                if (fault == "lost-child" && Creates == 2) throw new TimeoutException();
                if (fault == "wrong-parent" && Creates == 2)
                    last["customapiid"] = new EntityReference("customapi", Guid.NewGuid());
                if (fault == "cancel" && Creates == 2) cancellation.Cancel();
                return new CreateResponse { Results = { ["id"] = id } };
            }
            if (request is RetrieveEntityRequest table)
            {
                Assert.Equal(0, Creates);
                Assert.False(table.RetrieveAsIfPublished);
                Assert.Equal(EntityFilters.Entity, table.EntityFilters);
                Assert.True(table.LogicalName is "account" or "new_f12reservation" or "new_f12clockauthority" or "new_f12roundgrant");
                var affected = table.LogicalName == "new_f12reservation";
                var metadata = new EntityMetadata
                {
                    LogicalName = affected && fault == "foreign-table" ? "contact" : table.LogicalName,
                    MetadataId = Guid.NewGuid()
                };
                if (!affected || fault != "unknown-concurrency")
                    SetResponse(metadata, "IsOptimisticConcurrencyEnabled", !affected || fault != "no-concurrency");
                var response = new RetrieveEntityResponse();
                if (!affected || fault != "no-table") response.Results["EntityMetadata"] = metadata;
                return response;
            }
            if (request is RetrieveEntityKeyRequest key)
            {
                Assert.Equal(0, Creates);
                Assert.False(key.RetrieveAsIfPublished);
                Assert.True(expectedStorageKeys.Remove((key.EntityLogicalName, key.LogicalName), out var column));
                var metadata = new EntityKeyMetadata
                {
                    LogicalName = key.LogicalName,
                    KeyAttributes = [fault == "key-wrong-column" ? "new_other" : column!],
                    MetadataId = fault switch
                    {
                        "key-empty-id" => Guid.Empty,
                        "key-duplicate-id" => duplicatedKeyId,
                        _ => Guid.NewGuid()
                    }
                };
                SetResponse(metadata, "EntityLogicalName", fault == "key-wrong-table" ? "contact" : key.EntityLogicalName);
                SetResponse(metadata, "EntityKeyIndexStatus", fault == "key-disabled" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
                var response = new RetrieveEntityKeyResponse();
                if (fault != "key-missing") response.Results["EntityKeyMetadata"] = metadata;
                return response;
            }
            var read = Assert.IsType<RetrieveRequest>(request);
            Assert.Equal(last!.Id, read.Target.Id);
            Assert.Equal(last.LogicalName, read.Target.LogicalName);
            Reads++;
            return new RetrieveResponse { Results = { ["Entity"] = last } };
        }
    }

    /// <summary>預檢沒有封存 V2 取證時拒絕，即使呼叫端傳入其他證據也沒有預設值。</summary>
    [Fact]
    public void Rejects_Missing_Wire_Evidence()
    {
        var fixture = NewFixture();
        Assert.Throws<InvalidDataException>(() => Preflight.Build(ReadOnlyMemory<byte>.Empty, fixture.Approval, fixture.Observed));
    }

    /// <summary>五動詞順序、所有子欄和既有權限繫結，須與已重播 V2 契約逐筆吻合。</summary>
    [WireFact]
    public void Projects_Only_Five_Parents_And_Their_Exact_Wire_Children()
    {
        var wireBytes = ReadWire();
        var wire = F12ParentWireV2Deployment.Replay(wireBytes);
        var fixture = NewFixture();
        var plan = Preflight.Build(wireBytes, fixture.Approval, fixture.Observed);

        Assert.Equal(fixture.Observed.Target, plan.Target);
        Assert.Equal(fixture.Approval.ApprovalId, plan.ApprovalId);
        Assert.Equal("2", plan.WireVersion);
        Assert.Equal(F12ParentWireV2Deployment.EvidenceSha256, plan.WireEvidenceSha256);
        Assert.Equal(5, plan.Parents.Count);
        Assert.DoesNotContain(plan.Parents, parent => parent.UniqueName == Legacy);
        Assert.Equal(wire.Actions.Select(action => action.Name), plan.Parents.Select(parent => parent.UniqueName));
        Assert.Equal(37, plan.Parents.SelectMany(parent => parent.Children).Count(child => child.Table == "customapirequestparameter"));
        Assert.Equal(79, plan.Parents.SelectMany(parent => parent.Children).Count(child => child.Table == "customapiresponseproperty"));
        foreach (var (parent, action) in plan.Parents.Zip(wire.Actions))
        {
            Assert.Equal("customapi", parent.Table);
            Assert.Equal(0, parent.BindingType);
            Assert.Equal(0, parent.AllowedCustomProcessingStepType);
            Assert.False(parent.IsFunction);
            Assert.Equal(fixture.Approval.Plugin.TypeId, parent.PluginTypeId);
            Assert.Equal(fixture.Approval.Privilege.Name, parent.ExecutePrivilegeName);
            Assert.Equal(action.Request, parent.Children.Where(child => child.Table == "customapirequestparameter")
                .Select(child => child.Field));
            Assert.Equal(action.Response, parent.Children.Where(child => child.Table == "customapiresponseproperty")
                .Select(child => child.Field));
            Assert.All(parent.Children, child =>
            {
                Assert.Equal(parent.UniqueName, child.ParentUniqueName);
                Assert.Equal(child.Table == "customapirequestparameter" ? (bool?)false : null, child.IsOptional);
                Assert.NotEqual(12, child.Field.WireType);
            });
            Assert.Equal("new_tenantapplication", Assert.Single(parent.Children,
                child => child.Field.Name == "ApplicationLookup").Field.ReferenceTarget);
        }
    }

    /// <summary>只接受已發布的回應字串欄及雙能力旗標。逐項故障必須由元件欄位守門拒絕。</summary>
    [WireFact]
    public void Requires_Exact_Published_Response_Entity_Logical_Name_String_And_Flags()
    {
        var bytes = ReadWire();
        var (approval, observed) = NewFixture();
        int responseColumn = Array.FindIndex(observed.Columns.ToArray(), column =>
            column.Table == "customapiresponseproperty" && column.Name == ResponseEntityLogicalName);

        var plan = Preflight.Build(bytes, approval, observed);
        Assert.Equal(5, plan.Parents.Count);

        Preflight.ComponentColumn[] invalidColumns =
        [
            observed.Columns[responseColumn] with { Name = "logicalentityname" },
            observed.Columns[responseColumn] with { Kind = "Picklist" },
            observed.Columns[responseColumn] with { Readable = false },
            observed.Columns[responseColumn] with { Creatable = false }
        ];
        foreach (var invalid in invalidColumns)
        {
            var changed = observed with { Columns = Replace(observed.Columns, responseColumn, _ => invalid) };
            var failure = Assert.Throws<InvalidDataException>(() => Preflight.Build(bytes, approval, changed));
            Assert.Contains("(component metadata)", failure.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>封存來源即使是真的，也不足以代替核准、組織、正式查詢或交易資格。</summary>
    [WireFact]
    public void Rejects_Missing_Or_Mismatched_Identity_And_Metadata()
    {
        var bytes = ReadWire();
        var (approval, observed) = NewFixture();
        Assert.Throws<InvalidDataException>(() => Preflight.Build(bytes, null, observed));
        Assert.Throws<InvalidDataException>(() => Preflight.Build(bytes, approval, null));
        Assert.Throws<InvalidDataException>(() => Preflight.Build(bytes, approval with { OrganizationId = Guid.NewGuid() }, observed));

        RejectObservations(bytes, approval,
        [
            ("wrong organization", observed with { Target = observed.Target with { Organization = "construction" } }),
            ("wrong WhoAmI", observed with { Target = observed.Target with { WhoAmIOrganizationId = Guid.NewGuid() } }),
            ("missing scope", observed with { Components = observed.Components.Skip(1).ToArray() }),
            ("incomplete inventory", observed with { Components = Replace(observed.Components, 1, scan => scan with { Complete = false }) }),
            ("duplicate table", observed with { Components = Replace(observed.Components, 1, _ => observed.Components[0]) }),
            ("occupied legacy alias", observed with { Components = Replace(observed.Components, 3, scan => scan with
            {
                Counts = scan.Counts.Select(pair => (pair.Key, Count: pair.Key == Legacy ? 1 : 0))
                    .ToDictionary(pair => pair.Key, pair => pair.Count, StringComparer.Ordinal)
            }) }),
            ("occupied response property", observed with { Components = Replace(observed.Components, 6, scan => scan with
            {
                Counts = scan.Counts.Select(pair => (pair.Key, Count: pair.Key == Create ? 1 : 0))
                    .ToDictionary(pair => pair.Key, pair => pair.Count, StringComparer.Ordinal)
            }) }),
            ("missing response reference metadata", observed with { Columns = observed.Columns
                .Where(column => column.Name != ResponseEntityLogicalName).ToArray() }),
            ("lookup target drift", observed with { Columns = Replace(observed.Columns, 5,
                column => column with { LookupTarget = "systemuser" }) }),
            ("column denied create", observed with { Columns = Replace(observed.Columns, 5,
                column => column with { Creatable = false }) }),
            ("option-column mismatch", observed with { Columns = Replace(observed.Columns, 2,
                column => column with { MetadataId = Guid.NewGuid() }) }),
            ("unknown request schema", observed with { Options = Replace(observed.Options, 2,
                option => option with { MetadataId = Guid.NewGuid() }) }),
            ("incomplete option inventory", observed with { Options = Replace(observed.Options, 2,
                option => option with { PublishedComplete = false }) }),
            ("wrong option label", observed with { Options = Replace(observed.Options, 1,
                option => option with { Values = new Dictionary<int, string> { [0] = "Async" } }) }),
            ("observed native Guid", observed with { Options = Replace(observed.Options, 3,
                option => option with { Values = new Dictionary<int, string>(option.Values) { [12] = "Guid" } }) })
        ]);
    }

    /// <summary>任何異動使外掛、權限、執行主體、時計或父子同交易證據失真時，整批停止。</summary>
    [WireFact]
    public void Rejects_Pipeline_Privilege_And_Transaction_Drift()
    {
        var bytes = ReadWire();
        var (approval, observed) = NewFixture();
        // 即使核准、權限與交易三份資料一致，保留表的組織讀權仍會洩露其他回合，必須拒絕。
        var dataRead = approval.Privilege with { Name = "prvReadnew_f12reservation" };
        Assert.Throws<InvalidDataException>(() => Preflight.Build(bytes, approval with { Privilege = dataRead },
            observed with
            {
                Access = observed.Access with { Privilege = dataRead },
                Transactions = observed.Transactions with { Privilege = dataRead }
            }));
        var plugin = observed.Plugin;
        var access = observed.Access;
        var tx = observed.Transactions;
        int createIndex = Array.FindIndex(tx.Witnesses.ToArray(), witness => witness.Action == Create);
        RejectObservations(bytes, approval,
        [
            ("wrong assembly digest", observed with { Plugin = plugin with { Identity = plugin.Identity with { AssemblySha256 = new string('B', 64) } } }),
            ("stale plugin inventory", observed with { Plugin = plugin with { ObservationId = Guid.NewGuid() } }),
            ("wrong Stage", observed with { Plugin = plugin with { Pipeline = plugin.Pipeline with { Stage = 20 } } }),
            ("wrong version", observed with { Plugin = plugin with { WireVersion = "1" } }),
            ("generic privilege", observed with { Access = access with { DedicatedNonAdmin = false } }),
            ("wrong privilege id", observed with { Access = access with { Privilege = access.Privilege with { Id = Guid.NewGuid() } } }),
            ("wrong executing principal", observed with { Access = access with { ExecutorId = Guid.NewGuid() } }),
            ("permission probe failed", observed with { Access = access with { OperatorCanExecute = false } }),
            ("unauthorized probe succeeded", observed with { Access = access with { DeniedPrincipalRejected = false } }),
            ("unbound transaction receipt", observed with { Transactions = tx with { ApprovalId = Guid.NewGuid() } }),
            ("different platform revision", observed with { Transactions = tx with { ServerVersion = new Version(9, 1, 49, 14) } }),
            ("clock unproven", observed with { Transactions = tx with { IndependentClockVerified = false } }),
            ("wrong clock authority", observed with { Transactions = tx with { ClockAuthorityId = Guid.NewGuid() } }),
            ("missing action qualification", observed with { Transactions = tx with { Witnesses = tx.Witnesses.Skip(1).ToArray() } }),
            ("root async", WithWitness(observed, 0, witness => witness with { Mode = 1 })),
            ("non-root depth", WithWitness(observed, 0, witness => witness with { Depth = 2, HasParent = true })),
            ("root not in transaction", WithWitness(observed, 0, witness => witness with { IsInTransaction = false })),
            ("rollback not verified", WithWitness(observed, 0, witness => witness with { RollbackReadbackUnchanged = false })),
            ("different child correlation", WithWitness(observed, createIndex,
                witness => witness with { AccountCreateCorrelationId = Guid.NewGuid() })),
            ("child guard unverified", WithWitness(observed, createIndex,
                witness => witness with { AccountChildGuardVerified = false }))
        ]);
    }

    /// <summary>每個故障都須拒絕，測試診斷提供固定案例名稱。</summary>
    private static void RejectObservations(byte[] bytes, Preflight.ApprovedRuntime approval,
        (string Name, Preflight.Observation Value)[] attempts)
    {
        foreach (var (name, value) in attempts)
        {
            var result = Record.Exception(() => Preflight.Build(bytes, approval, value));
            Assert.True(result is InvalidDataException, name + ": " + result?.GetType().Name);
        }
    }

    /// <summary>複製回執後只擾動指定動詞，避免其他測試案例共享寫入。</summary>
    private static Preflight.Observation WithWitness(Preflight.Observation observed, int index,
        Func<Preflight.TransactionWitness, Preflight.TransactionWitness> change) => observed with
    {
        Transactions = observed.Transactions with { Witnesses = Replace(observed.Transactions.Witnesses, index, change) }
    };

    /// <summary>從案例原始快照建立一份獨立故障樣本。</summary>
    private static T[] Replace<T>(IReadOnlyList<T> input, int index, Func<T, T> change) =>
        input.Select((item, position) => position == index ? change(item) : item).ToArray();

    /// <summary>與既有回執重播測試共用明示環境值，限固定大小且在驗證前釋放檔案。</summary>
    private static byte[] ReadWire()
    {
        using var stream = File.OpenRead(Environment.GetEnvironmentVariable("GS2_CX034_OPTIONS_EVIDENCE")!);
        Assert.InRange(stream.Length, 1L, 32L * 1024);
        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        return data;
    }

    /// <summary>合成部署資格及讀回。只有已確認的回應欄與選項欄使用 9.1 正式 MetadataId，其他主鍵無環境含義。</summary>
    private static (Preflight.ApprovedRuntime Approval, Preflight.Observation Observed) NewFixture()
    {
        var candidate = F12ParentActionDeployment.Candidate();
        var scope = new Preflight.Target(candidate.Organization, candidate.OrganizationId, candidate.OrganizationId,
            new Version(9, 1, 49, 13), Guid.NewGuid());
        var type = new Preflight.PluginIdentity(Guid.NewGuid(), "SpeechMessage.Dynamics.Platform.Plugins.F12.F12ParentV2Plugin", Guid.NewGuid(), Convert.ToHexString(SHA256.HashData([1, 2, 3])));
        var privilege = new Preflight.PrivilegeIdentity(Guid.NewGuid(), "prvReadnew_f12execute");
        var approval = new Preflight.ApprovedRuntime(Guid.NewGuid(), scope.OrganizationId, type, privilege,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string[] tables =
        [
            "sdkmessage", "sdkmessagefilter", "sdkmessageprocessingstep", "workflow", "customapi",
            "customapirequestparameter", "customapiresponseproperty"
        ];
        var scans = tables.Select(table => new Preflight.Scan(table, true, F12ParentActionDeployment.NamesToInspect()
            .ToDictionary(name => name, _ => 0, StringComparer.Ordinal))).ToArray();
        var types = new Dictionary<int, string> { [0] = "Boolean", [1] = "DateTime", [5] = "EntityReference", [7] = "Integer", [10] = "String" };
        Preflight.OptionSet[] options =
        [
            new("customapi", "bindingtype", new Guid("38f545ec-c8cc-4e4c-9838-7637009f9514"), true,
                new Dictionary<int, string> { [0] = "Global" }),
            new("customapi", "allowedcustomprocessingsteptype", new Guid("527e12f1-8031-4339-b8bc-82521026c392"), true,
                new Dictionary<int, string> { [0] = "None" }),
            new("customapirequestparameter", "type", new Guid("b3b02164-22bd-4709-b0cb-45ea5ad3d922"), true, types),
            new("customapiresponseproperty", "type", new Guid("52c2e158-5208-499b-bd29-e27b800b55b5"), true, types)
        ];
        var api = "customapi";
        var request = "customapirequestparameter";
        var response = "customapiresponseproperty";
        Preflight.ComponentColumn Column(string table, string name, string kind, string? lookup = null) =>
            new(table, name, kind, lookup, options.SingleOrDefault(item => item.Table == table && item.Column == name)?.MetadataId
                ?? Guid.NewGuid(), true, true);
        Preflight.ComponentColumn[] columns =
        [
            Column(api, "uniquename", "String"), Column(api, "name", "String"),
            Column(api, "bindingtype", "Picklist"), Column(api, "isfunction", "Boolean"),
            Column(api, "allowedcustomprocessingsteptype", "Picklist"), Column(api, "plugintypeid", "Lookup", "plugintype"),
            Column(api, "executeprivilegename", "String"),
            Column(request, "customapiid", "Lookup", api), Column(request, "uniquename", "String"),
            Column(request, "name", "String"), Column(request, "type", "Picklist"), Column(request, "isoptional", "Boolean"),
            Column(response, "customapiid", "Lookup", api), Column(response, "uniquename", "String"),
            Column(response, "name", "String"), Column(response, "type", "Picklist"),
            new(response, ResponseEntityLogicalName, "String", null, new Guid("8868d801-67ee-4531-b0bd-2e900b471e81"), true, true)
        ];
        var plugin = new Preflight.PluginReadback(Guid.NewGuid(), scope.ObservationId, type, true, "2", candidate.Pipeline);
        var access = new Preflight.AccessReadback(Guid.NewGuid(), scope.ObservationId, privilege, approval.ExecutorId,
            approval.OperatorId, Guid.NewGuid(), true, true, true, true);
        var witnesses = candidate.Actions.Select(action =>
        {
            var correlation = Guid.NewGuid();
            bool isCreate = action.Name == Create;
            return new Preflight.TransactionWitness(action.Name, correlation, 30, 0, 1, false, true,
                isCreate ? correlation : null, isCreate, true);
        }).ToArray();
        var transactions = new Preflight.TransactionReadback(Guid.NewGuid(), approval.ApprovalId, scope.OrganizationId,
            scope.ServerVersion, type, privilege, approval.ExecutorId, approval.OperatorId, approval.ClockAuthorityId, true, witnesses);
        return (approval, new Preflight.Observation(scope, scans, options, columns, plugin, access, transactions));
    }
}
