/*
檔案整體說明
目的與定位：G4-5 只在已核對 E0 測試組態、同交易付款來源與共通發票持久擁有者就緒時接上帳期開立橋。
主要功能與流程：驗固定部署端點，不接受已知正式主機、無法核對的模式、根端點混用或帶憑證的位置。
轉接由既有帳務 outbox 明確註冊 scoped adapter，並把發票橋的 HandedOff／Deferred 結果原樣交回 publisher；
只有 HandedOff 才能確認 outbox，Deferred 或例外須保留原事件供同鍵重播。
使用邊界與維護：此模組不直接儲存金鑰、申請 E0 或建立 LINE、付款、財政部 HTTP 連線。只借用本次 Host
資料與既有共通發票擁有者，不保存原帳單、聯絡資訊、工作佇列或 request 狀態。真正未知沿原鍵查回。
沒有核定測試端點時功能保持關閉，正式財政部網址出現在發票組態時啟動失敗。離線測試使用非實機 synthetic endpoint。
*/
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;

namespace SpeechMessageProducts.GoodShepherd2.Web.Invoice;

/// <summary>固定測試組合，不接受任何工作 payload 覆蓋測試平台或自行變更發票 owner。</summary>
internal static class InvoiceHosting
{
    /// <summary>
    /// 按既有主機組態拒絕正式 URI，僅在權威接口齊全時註冊單次投遞接點。
    /// 另註冊含 HandedOff／Deferred 結果的 scoped delegate，讓帳務 publisher 僅在發票橋確認交接後 ack；
    /// delegate 不保存 handler、事件或 Host scope，生命週期由目前 DI scope 管理。
    /// </summary>
    internal static void Add(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var section = builder.Configuration.GetSection("Invoicing");
        var selected = section["PlatformApi:TestEndpoint"];
        var issuing = section["GoodShepherd2:TestEndpoint"];
        if (selected is not null)
            _ = ValidateTestEndpoint(selected);
        if (issuing is not null)
            _ = ValidateTestEndpoint(issuing);

        if (!section.GetValue<bool>("GoodShepherd2:Enabled"))
            return;
        if (issuing is null || !section.GetValue<bool>("GoodShepherd2:E0Verified") ||
            !section.GetValue<bool>("GoodShepherd2:TestNumberRangesOnly"))
            throw new InvalidOperationException("好牧人發票只接受完成 E0 且明確限用測試字軌的部署。");

        var services = builder.Services;
        bool Has<T>() => services.Any(item => item.ServiceType == typeof(T));
        if (selected is not null && !string.Equals(selected, issuing, StringComparison.Ordinal))
            throw new InvalidOperationException("共通發票與好牧人測試端點不一致。");

        // 組合只在完整資料端存在時建立成對配接器，禁止把單邊替身和正式資料端混用。
        if (!Has<IBillingInvoiceAuthority>() && !Has<IBillingInvoiceLedger>() &&
            Has<IBillingInvoiceOrigin>() && Has<IBillingPaidEventOutbox>() &&
            Has<SpeechMessage.Invoicing.Abstractions.IInvoiceStore>() && Has<SchedulingOptions>() &&
            Has<IBillingInvoiceStatusStore>())
        {
            services.AddScoped<IBillingInvoiceAuthority, BillingInvoiceAuthority>();
            services.AddScoped<IBillingInvoiceLedger, BillingInvoiceLedger>();
        }
        if (!Has<SchedulingOptions>() || !Has<IBillingInvoiceAuthority>() || !Has<IBillingInvoiceLedger>() ||
            !Has<IBillingInvoiceStatusStore>())
            throw new InvalidOperationException("好牧人發票缺少正式帳期、同交易原付款或共通發票擁有者。");

        services.AddScoped<InvoiceStatusWriter>();
        services.AddScoped(provider => new InvoiceIssueHandler(provider.GetRequiredService<SchedulingOptions>().OrganizationId,
            provider.GetRequiredService<IBillingInvoiceAuthority>(), provider.GetRequiredService<IBillingInvoiceLedger>(),
            provider.GetRequiredService<InvoiceStatusWriter>()));
        services.AddScoped<BillingPaidEventConsumer>();
        services.AddScoped<SpeechMessageProducts.GoodShepherd2.Web.Billing.BillingPaidEventConsumer>(provider =>
            provider.GetRequiredService<BillingPaidEventConsumer>().HandleAsync);
    }

    /// <summary>只接受固定 HTTPS DNS 且無認證文字的已核定測試網址，正式與曖昧主機一律啟動拒絕。</summary>
    internal static Uri ValidateTestEndpoint(string configured)
    {
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.HostNameType != UriHostNameType.Dns)
            throw new InvalidOperationException("好牧人發票需要核對的 HTTPS 測試端點。");

        var host = uri.IdnHost.TrimEnd('.');
        if (host.Equals("www-vc.einvoice.nat.gov.tw", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("einvoice.nat.gov.tw", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("好牧人發票部署拒絕正式財政部平台。");

        return uri;
    }
}
