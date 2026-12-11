/*
檔案整體說明
目的與定位：部署工具 G3-0 DateOnly 取樣、受限種子寫入及經核准變更單結構寫入共用的環境鎖讀取器。
只借用固定 ProgramData 鎖檔並核對工作線、工作包、用途與期限；實際組織 SDK 租約由各專用命令獨佔。
主要流程：由同一租約讀雙來源全組織規劃資料、四個既有查閱端點及樣本表完整 SDK 投影。
既有表的表單和檢視先驗雙來源等值，再逐階段與首寫前純值比對。獨立唯讀續驗在單租約內借同樣的
讀取函式，不取得任何鎖或寫入入口，由呼叫端的作業協調避免同時改動。單次續作也納入已存在的樣本表
原生 UI；這是續作當輪基準。獨立參照匯出只讀固定八表，雙來源等值才返回脫離 SDK 的純值。
寫入只有本輪建表與日期欄。
信任邊界：外層程序先依 02 §5.1 建立鎖，本檔僅借用固定名稱、固定工作包的現場鎖（含 CR-A-012 G3-4、CR-A-013 G2-5 與 R2-C-024 G2-2 欄位／快照結構）；共享鎖
是工作線互斥，須由部署人員另行保證 CRM 管理途徑遵守隔離。同一連線讀回組織正式 ID。
生命週期：環境鎖借用期間禁止其他 writer 或刪除，租約在組織鎖之前確定歸還。同步 SDK 返回
前不移交；不使用背景作業或跨命令快取。傳送後即使取消也先把回應交證據 owner 持久化。
失敗與維護：錯組織、前置未齊、端點漂移、SDK 超時與未知投影皆停止，不發布、更新或補送。
合成 SDK 回歸驗證讀取旗標與寫入白名單。環境與伺服器預設仍須獨立實機驗證。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>借用已核定組織的單一 SDK 租約。取樣期間只接受兩種目標固定的建立請求。</summary>
internal static class G3SamplingSdk
{
    /// <summary>固定另行取得的工作線環境鎖，不從命令列接收替代路徑。</summary>
    internal const string EnvironmentLockName = "test-env-d365.lock";

    /// <summary>借用變更單 schema 明列的線 C 工作包鎖；工作包只能是短 ASCII 識別碼。</summary>
    internal static FileStream BorrowChangeOrderEnvironmentLock(string directory, DateTimeOffset now,
        string workPackage, out TimeSpan remaining)
    {
        if (workPackage.Length is < 3 or > 16 || !workPackage.All(character =>
            char.IsAsciiLetterOrDigit(character) || character == '-'))
            throw Unproven();

        var path = Path.Combine(directory, EnvironmentLockName);
        SchemaDeploymentCli.EnsureNoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > 256) throw Unproven();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 256, leaveOpen: true);
            var prefix = "lane=C wp=" + workPackage + " start=";
            var suffix = " purpose=ChangeOrderSchema";
            var line = reader.ReadLine();
            if (line is null || !line.StartsWith(prefix, StringComparison.Ordinal) ||
                !line.EndsWith(suffix, StringComparison.Ordinal) || reader.ReadLine() is not null ||
                !DateTime.TryParseExact(line.AsSpan(prefix.Length, line.Length - prefix.Length - suffix.Length),
                    "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                throw Unproven();
            var started = new DateTimeOffset(local, TimeSpan.FromHours(8));
            var elapsed = now - started;
            remaining = TimeSpan.FromMinutes(45) - elapsed;
            if (elapsed < TimeSpan.Zero || remaining <= TimeSpan.Zero) throw Unproven();
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>按 02 §5.1 核對線 C、工作包、時間和固定用途。僅借用存在的 G2 至 G5 結構批次環境鎖直到命令歸還。</summary>
    internal static FileStream BorrowEnvironmentLock(string directory, DateTimeOffset now, out TimeSpan remaining,
        string purpose = "DateOnlySampling")
    {
        if (purpose is not ("DateOnlySampling" or "Phase11Continuation" or "Phase11CalendarSampling" or "G3Seed" or "R2C024WeeklyPath" or "R2C024WeeklyPersistence" or "R2C024WeeklyPermission" or
            "CrA011VenueBooking" or "CrA012Leave" or "CrA013Course" or "Phase12PlatformFirst" or "Phase13SurveyFirst" or "Phase13SurveyResume")) throw Unproven();
        var path = Path.Combine(directory, EnvironmentLockName);
        SchemaDeploymentCli.EnsureNoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > 256) throw Unproven();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 256, leaveOpen: true);
            var prefix = purpose switch
            {
                "Phase12PlatformFirst" => "lane=C wp=G4-0 start=",
                "Phase13SurveyFirst" or "Phase13SurveyResume" => "lane=C wp=G5-0 start=",
                "CrA011VenueBooking" => "lane=C wp=G3-2 start=",
                "CrA012Leave" => "lane=C wp=G3-4 start=",
                "CrA013Course" => "lane=C wp=G2-5 start=",
                "R2C024WeeklyPath" => "lane=C wp=G2-2 start=",
                "R2C024WeeklyPersistence" => "lane=C wp=G2-2 start=",
                "R2C024WeeklyPermission" => "lane=C wp=G2-2 start=",
                "G3Seed" => "lane=C wp=G3-0 start=",
                _ => "lane=C wp=G3-0 start="
            };
            var suffix = " purpose=" + purpose;
            var line = reader.ReadLine();
            if (line is null || !line.StartsWith(prefix, StringComparison.Ordinal) ||
                !line.EndsWith(suffix, StringComparison.Ordinal) || reader.ReadLine() != null ||
                !DateTime.TryParseExact(line.AsSpan(prefix.Length, line.Length - prefix.Length - suffix.Length),
                    "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                throw Unproven();
            var started = new DateTimeOffset(local, TimeSpan.FromHours(8));
            var elapsed = now - started;
            remaining = TimeSpan.FromMinutes(45) - elapsed;
            if (elapsed < TimeSpan.Zero || remaining <= TimeSpan.Zero) throw Unproven();
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 開立單次租約，先驗正式組織 ID 與已發布 phase 10。取得失敗時由此處歸還，成功時移交取樣 owner。
    /// </summary>
    internal static G3SamplingExecution.Transport Open(IOrganizationConnector connector, OrganizationDefinition target,
        OrganizationCatalog catalog, string repositoryRoot, string workspace, SchemaPlan plan, Guid organizationId, CancellationToken ct,
        SchemaSnapshot? originalBefore = null)
    {
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test" } || plan.Organization != target.Name ||
            plan.OrganizationId != organizationId || organizationId == Guid.Empty)
            throw Unproven();

        var lease = connector.Connect(target.Name);
        try
        {
            var service = lease.Service;
            RequireOrganization(service, target, organizationId, ct);
            var phase10 = new SchemaDeploymentEngine(service, workspace, TimeProvider.System, target, catalog)
                .Verify(SchemaFiles.LoadG2ProductPhase(repositoryRoot), ct);
            if (phase10.Operations.Count != 0 || phase10.PendingKeys.Count != 0 || phase10.Ui?.Changes != 0)
                throw Unproven();
            return CreateTransport(service, target, repositoryRoot, plan, lease.Dispose, originalBefore);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>只持有單輪 SDK 脫離後的雙來源及 UI 純值，不保留租約或任何可寫入 SDK 接點。</summary>
    internal sealed record CurrentObservation(Flow.Readback Metadata, UiViewScope Ui);

    /// <summary>取得固定測試複本的單一唯讀租約。先驗正式組織，再以原方式捕捉雙來源及五表 UI。</summary>
    internal static CurrentObservation ReadCurrentObservation(IOrganizationConnector connector, OrganizationDefinition target,
        Guid organizationId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test" } || organizationId == Guid.Empty) throw Unproven();
        using var lease = connector.Connect(target.Name);
        return ReadCurrentObservation(lease.Service, target, organizationId, ct);
    }

    /// <summary>從已驗證租約借用單一服務，讀取 pinned G3 樣本的兩來源與 UI；不取得或釋放服務所有權。</summary>
    internal static CurrentObservation ReadCurrentObservation(IOrganizationService service, OrganizationDefinition target,
        Guid organizationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test" } || organizationId == Guid.Empty) throw Unproven();
        RequireOrganization(service, target, organizationId, ct);
        var metadata = ReadMetadata(service, target, ct);
        G3ProductPhase.RequireBaseline(metadata.Published.Metadata);
        if (!metadata.Published.Metadata.Entities.Any(entity => entity.LogicalName == G3DateOnlySampling.Table) ||
            !metadata.Working.Metadata.Entities.Any(entity => entity.LogicalName == G3DateOnlySampling.Table))
            throw Unproven();
        var ui = ReadUi(service, SelectUiNames(metadata.Working.Metadata, includeSample: true), includeSample: true, ct);
        return new(metadata, ui);
    }

    private static readonly Guid ReferenceOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly IReadOnlyList<string> ReferenceEntities = Array.AsReadOnly<string>(
        ["account", "list", "new_approval", "new_bulletin", "new_carelog", "new_caretask", "new_memberdraft", "new_present_record"]);

    /// <summary>固定八表的雙來源等值投影，只保存讀回純值與正式組織身分，不保留 SDK 物件。</summary>
    internal sealed record ReferenceWire(Guid OrganizationId, string ServerVersion, IReadOnlyList<string> Entities,
        UiMetadataPublicationGuard.Snapshot Snapshot);

    /// <summary>單一唯讀租約只送正式組織查詢與八表雙來源完整讀取。同步 SDK 返回後才歸還租約。</summary>
    internal static ReferenceWire ReadReferenceWire(IOrganizationConnector connector, OrganizationDefinition target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test" }) throw Unproven();
        using var lease = connector.Connect(target.Name);
        var identity = RequireOrganization(lease.Service, target, ReferenceOrganizationId, ct);
        if (!Version.TryParse(identity.OrganizationVersion, out _)) throw Unproven();
        var wire = UiMetadataPublicationGuard.Check(lease.Service, ReferenceEntities, ct);
        return new(identity.OrganizationId, identity.OrganizationVersion, ReferenceEntities, wire);
    }

    /// <summary>連線後的第一筆訊息只核對正式組織身分，錯誤或取消都停止後續讀取。</summary>
    private static OrganizationDetail RequireOrganization(IOrganizationService service, OrganizationDefinition target, Guid organizationId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var identity = service.Execute(new RetrieveCurrentOrganizationRequest());
        ct.ThrowIfCancellationRequested();
        if (identity is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
            detail.OrganizationId != organizationId || detail.UniqueName != target.Name)
            throw Unproven();
        return detail;
    }

    /// <summary>取樣與續驗共同的雙來源全量投影，完整 wire 限固定四端點及樣本表。</summary>
    private static Flow.Readback ReadMetadata(IOrganizationService service, OrganizationDefinition target, CancellationToken ct, bool calendar = false)
    {
        var published = SchemaMetadata.Read(service, target, ct, retrieveAsIfPublished: false);
        var working = SchemaMetadata.Read(service, target, ct);
        var wire = UiMetadataPublicationGuard.CaptureG3Sampling(service,
            published.Entities.Any(entity => entity.LogicalName == G3DateOnlySampling.Table),
            working.Entities.Any(entity => entity.LogicalName == G3DateOnlySampling.Table), ct,
            calendar && published.Entities.Any(entity => entity.LogicalName == G3CalendarSamplingPlan.Table),
            calendar && working.Entities.Any(entity => entity.LogicalName == G3CalendarSamplingPlan.Table));
        return new(new(published, wire.Published), new(working, wire.Working));
    }

    /// <summary>原有查閱端點再依當前模式包含正式樣本表，名稱只來自已驗組織的 metadata。</summary>
    private static string[] SelectUiNames(SchemaSnapshot metadata, bool includeSample) =>
        metadata.Entities.Select(entity => entity.LogicalName)
            .Where(name => G3ProductPhase.IsExistingTarget(name) || includeSample && name == G3DateOnlySampling.Table).ToArray();

    /// <summary>沿用原 UI 讀法。所有正式表單與檢視必須經兩來源及 pending 守門。</summary>
    private static UiViewScope ReadUi(IOrganizationService service, string[] names, bool includeSample, CancellationToken ct, bool includeCalendar = false)
    {
        if (names.Length != (includeSample ? 5 : 4) + (includeCalendar ? 1 : 0)) throw Unproven();
        var scope = UiViewDeployment.ReadPublicationScope(service, names, ct);
        UiPublishScope.Check(UiViewDeployment.Pending(scope), Array.Empty<Guid>());
        return scope;
    }

    /// <summary>
    /// 由已驗證的租約建立全量唯讀及極窄寫入邊界。只保留本輪 UI 基準與最後一次正式父表 ID；
    /// 兩來源在同一同步命令內捕捉，任何未知投影都停止，不轉嫁 SDK 資源所有權。
    /// </summary>
    internal static G3SamplingExecution.Transport CreateTransport(IOrganizationService service, OrganizationDefinition target,
        string repositoryRoot, SchemaPlan plan, Action dispose, SchemaSnapshot? originalBefore = null)
    {
        UiViewScope? uiBaseline = null;
        string[]? existingNames = null;
        Guid? verifiedParentId = null;
        return new(Read, Send, dispose, token => _ = CaptureUi(token), CaptureUi);

        Flow.Readback Read(CancellationToken ct)
        {
            var metadata = ReadMetadata(service, target, ct);
            var working = metadata.Working.Metadata;
            if (existingNames is null)
            {
                G3ProductPhase.RequireBaseline(metadata.Published.Metadata);
                UiViewDeployment.Validate(service, SchemaFiles.LoadG3ProductPhase(repositoryRoot), originalBefore ?? working, plan.Ui, ct);
                existingNames = SelectUiNames(working, includeSample: originalBefore is not null);
                uiBaseline = ReadUi(service, existingNames, includeSample: originalBefore is not null, ct);
            }

            verifiedParentId = working.Entities.SingleOrDefault(entity => entity.LogicalName == G3DateOnlySampling.Table)?.Id;
            return metadata;
        }

        OrganizationResponse Send(OrganizationRequest request, Guid? parentId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var approved = request switch
            {
                CreateEntityRequest table => parentId is null && verifiedParentId is null &&
                    table.SolutionUniqueName == "SpeechMessageCore" && table.Entity?.SchemaName == G3DateOnlySampling.Table &&
                    table.PrimaryAttribute?.SchemaName == "new_name",
                CreateAttributeRequest column => parentId.HasValue && parentId == verifiedParentId &&
                    column.SolutionUniqueName == "SpeechMessageCore" && column.EntityName == G3DateOnlySampling.Table &&
                    column.Attribute is DateTimeAttributeMetadata date && date.SchemaName == G3DateOnlySampling.Column &&
                    date.DateTimeBehavior?.Value == "DateOnly" && date.Format == DateTimeFormat.DateOnly,
                _ => false
            };
            if (!approved || uiBaseline is null) throw Unproven();
            // 這裡不在 Execute 返回後觀察取消。先將正式回應交給 owner 獨占保全。
            return service.Execute(request);
        }

        UiViewScope CaptureUi(CancellationToken ct)
        {
            if (existingNames is null || uiBaseline is null) throw Unproven();
            var current = ReadUi(service, existingNames, includeSample: originalBefore is not null, ct);
            UiViewDeployment.CheckUnchangedPublicationScope(uiBaseline, current, ct);
            return current;
        }
    }

    /// <summary>
    /// 只打開行事曆取證的固定組織及 9.1 複本。已有的 G2 結構、Active 鍵及檢視先通過已發布驗收，
    /// 成功由外層歸還租約。失敗在此立即釋放。正式寫入版由外層提供開啟前核對過的計畫。
    /// </summary>
    internal static G3SamplingExecution.Transport OpenCalendar(IOrganizationConnector connector, OrganizationDefinition target,
        OrganizationCatalog catalog, string repositoryRoot, string workspace, SchemaPlan original, UiViewPlan originalUi, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: "goodshepherd20", Kind: "test" } || original.Organization != target.Name ||
            original.OrganizationId != ReferenceOrganizationId)
            throw Unproven();
        _ = G3CalendarSamplingPlan.SelectOperations(original);
        var lease = connector.Connect(target.Name);
        try
        {
            var service = lease.Service;
            if (RequireOrganization(service, target, original.OrganizationId, ct).OrganizationVersion != "9.1.49.13")
                throw Unproven();
            var phase10 = new SchemaDeploymentEngine(service, workspace, TimeProvider.System, target, catalog)
                .Verify(SchemaFiles.LoadG2ProductPhase(repositoryRoot), ct);
            if (phase10.Operations.Count != 0 || phase10.PendingKeys.Count != 0 || phase10.Ui is not { Changes: 0 })
                throw Unproven();
            return CreateCalendarTransport(service, target, repositoryRoot, originalUi, lease.Dispose);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 同一借用租約只送固定行事曆 CreateEntity 及 CreateAttribute，第二筆使用當次完整讀回的正式父表。
    /// UI 由資料讀回的作用範圍推導，不能透過命令列追加表或變更別的元件。
    /// </summary>
    internal static G3SamplingExecution.Transport CreateCalendarTransport(IOrganizationService service, OrganizationDefinition target,
        string repositoryRoot, UiViewPlan originalUi, Action dispose)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(repositoryRoot);
        SchemaSnapshot? current = null;
        return new(Read, Send, dispose, captureUi: CaptureUi);

        Flow.Readback Read(CancellationToken ct)
        {
            var readback = ReadMetadata(service, target, ct, calendar: true);
            current = readback.Working.Metadata;
            G3ProductPhase.RequireBaseline(readback.Published.Metadata);
            return readback;
        }

        UiViewScope CaptureUi(CancellationToken ct)
        {
            if (current is null) throw Unproven();
            var calendar = current.Entities.SingleOrDefault(entity => entity.LogicalName == G3CalendarSamplingPlan.Table);
            string[] names = ["account", "contact", "list", "new_approval", G3DateOnlySampling.Table];
            if (calendar is null)
                _ = SchemaDeploymentEngine.PlanG3ContinuationViews(service, definition, current, originalUi, ct);
            else
            {
                _ = SchemaDeploymentEngine.PlanG3CalendarContinuationViews(service, definition, current, originalUi, calendar.Id, ct);
                names = [.. names, G3CalendarSamplingPlan.Table];
            }
            return ReadUi(service, names, includeSample: true, ct, includeCalendar: calendar is not null);
        }

        OrganizationResponse Send(OrganizationRequest request, Guid? parent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (current is null || current.OrganizationId != ReferenceOrganizationId || current.LanguageCode != 1028)
                throw Unproven();
            var calendar = current.Entities.SingleOrDefault(entity => entity.LogicalName == G3CalendarSamplingPlan.Table);
            var allowed = request switch
            {
                CreateEntityRequest table => parent is null && calendar is null &&
                    table.SolutionUniqueName == "SpeechMessageCore" && table.Entity?.SchemaName == G3CalendarSamplingPlan.Table &&
                    table.PrimaryAttribute?.SchemaName == "new_name",
                CreateAttributeRequest field => parent.HasValue && parent == calendar?.Id &&
                    field.SolutionUniqueName == "SpeechMessageCore" && field.EntityName == G3CalendarSamplingPlan.Table &&
                    field.Attribute is PicklistAttributeMetadata { SchemaName: G3CalendarSamplingPlan.Column } choice &&
                    choice.OptionSet is { IsGlobal: false, Options.Count: 8 } &&
                    calendar!.Fields.All(value => value.LogicalName != G3CalendarSamplingPlan.Column),
                _ => false
            };
            if (!allowed) throw Unproven();
            // SDK 返回後，正式回應由外層先保存，再感知命令取消。
            return service.Execute(request);
        }
    }

    /// <summary>固定停止訊息，故障交外層共用通知，不回顯組織設定或鎖本文。</summary>
    private static InvalidDataException Unproven() => new("G3 sampling prerequisites or write scope could not be proven.");
}
