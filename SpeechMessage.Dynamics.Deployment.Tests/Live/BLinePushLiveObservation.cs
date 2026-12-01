/*
檔案整體說明
目的與定位：線B F7／F9 實機測試的單輪LINE推播證據；與F5決定性發送記錄配對，不提供另一個產品推播入口。
主要功能與流程：只允許向固定HTTPS單一推播API做POST，借已設定嚴格TLS且無轉址/Cookie的傳輸，留存固定計數、數字狀態與單個安全request-id。
使用邊界與維護：本owner不讀token、名單、本文，也不自行重送；HttpClient由整輪唯一擁有。取消或未知回應不生成成功證據，資源釋放後不保留任何租戶狀態。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>由一個實機回合唯一建立的HTTP觀察器，不傳遞其他API或轉址。</summary>
internal sealed class BLinePushLiveObservation(HttpMessageHandler inner, string? approvedBearer = null) : DelegatingHandler(inner)
{
    private const string Endpoint = "https://api.line.me/v2/bot/message/push";
    private readonly object gate = new();
    private int attempts;
    private int status;
    private IReadOnlyList<string> requestIds = [];

    /// <summary>當前純值快照，不保存request或response本身。</summary>
    internal (int Attempts, int Status, IReadOnlyList<string> RequestIds) Snapshot
    {
        get { lock (gate) return (attempts, status, requestIds); }
    }

    /// <summary>以固定安全條件開始記錄，等待送出返回才發布數字狀態。</summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Post ||
            !string.Equals(request.RequestUri?.OriginalString, Endpoint, StringComparison.Ordinal))
            throw new InvalidDataException("Live LINE push destination is not approved.");
        // F3 目錄可能在 401 後刷新；真傳輸每次都比對獨立交接的 T01，不能讓錯標 Channel 帶正式 token 外送。
        if (approvedBearer is not null && (request.Headers.Authorization is not { Scheme: "Bearer" } header ||
            !string.Equals(header.Parameter, approvedBearer, StringComparison.Ordinal)))
            throw new InvalidDataException("Live LINE credential is not the approved test Channel.");
        cancellationToken.ThrowIfCancellationRequested();
        int attempt;
        lock (gate)
        {
            attempt = checked(++attempts);
            status = 0;
            requestIds = [];
        }
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        try
        {
            var captured = ReadRequestId(response);
            lock (gate)
            {
                // 只發布最新一次嘗試，先完成的舊回應不得覆蓋後送或失敗的嘗試。
                if (attempt == attempts)
                {
                    status = (int)response.StatusCode;
                    requestIds = captured is null ? [] : Array.AsReadOnly([captured]);
                }
            }
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>最多檢查兩個header值，只有唯一安全識別才複製；其他回應和本文都不讀取或保留。</summary>
    private static string? ReadRequestId(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("x-line-request-id", out var values)) return null;
        using var reader = values.GetEnumerator();
        if (!reader.MoveNext()) return null;
        string value = reader.Current;
        return F9ApprovalLiveEvidence.SafeRequestId(value) && !reader.MoveNext() ? value : null;
    }
}
