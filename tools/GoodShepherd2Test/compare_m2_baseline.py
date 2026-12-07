# 檔案整體說明
# 目的與定位：比對 M2 彩排前與清理後的純計數證據，確認資源回到同一回合的基線。
# 主要功能與流程：以固定 goodshepherd20 複本與回合識別核對兩份本機收據，逐項比較
# 佇列、Hangfire、連線、每個 Channel 及每間測試教會的角色、權限、公告與 D365 宮格版本等資源。
# 首寫檢查及正式清理皆要求教會初始計數為零。換部署、工作程序或正式 Channel，或任何範圍、計數缺漏皆中止，
# 不用總和掩蓋個別差異。正式彩排同時核對 F11 原始 CSV 的絕對值和由維運記錄的取樣來源、時窗及檔案雜湊。
# 正式首寫及清理須附 F11 取樣與 CX-027 維運排程回執。維運回執必須繫結同部署、回合與固定儲存，
# 核對三項絕對計數及原始檔雜湊。清理期間以逐筆讀回時刻約束兩個來源的後測。
# M2 腳本的首寫命令另將維運回復索引與三份原件繫結到同回合。核對來源標記、驗證時間及逐檔 SHA-256，
# 不能提供資料庫驗證或實際還原的替代證明。差異只列固定資源位置，雙檔診斷可只比較計數。
# 使用邊界與維護：收據最多 64 KiB。回復原件分段讀取且不超過開啟時檔案大小，每檔確認穩定後即關閉。
# 不建立網路連線、
# 背景工作或暫存檔。數據由彩排腳本的權威來源取得，精確主鍵清理另有讀回清冊。
# 正式清理會以建立時獨立保存的主鍵清冊核對兩份 D365 讀回，避免前後同時漏查。合成測試注入缺漏、跨教會及殘留。

import argparse
import csv
from datetime import datetime
import hashlib
from io import StringIO
import json
import os
from pathlib import Path
import re
import stat
import sys
from uuid import UUID


ORG_ID = "ec4d281b-bbe7-f111-8cce-00155d007916"
HOST = {"webhookRetained", "hangfireEnqueued", "hangfireProcessing", "hangfireScheduled", "activeConnections"}
F11_METRICS = {
    "webhook.queue.depth.current": "webhookRetained",
    "dataverse.leases.active.current": "activeConnections",
}
HANGFIRE_SOURCE = "GoodShepherd2Platform.scheduler_goodshepherd2"
HANGFIRE_METRICS = {
    "Enqueued": "hangfireEnqueued",
    "Processing": "hangfireProcessing",
    "Scheduled": "hangfireScheduled",
}
CHANNEL = {"menus", "aliases", "availableSlots"}
TENANT = {
    "accounts", "contacts", "groups", "nodes", "settings", "importJobs", "invites", "auditEvents",
    "sendRecords", "allocations", "applications", "approvals", "paymentIntents", "memberDrafts",
    "roles", "rolePermissions", "roleAssignments", "bulletins", "menuSets",
}
MAX_BYTES = 64 * 1024
CLEANUP_ENTITIES = {
    "account", "contact", "list", "new_pastoralnode", "new_tenantsetting", "new_importjob",
    "new_testinvite", "new_memberinvite", "new_role", "new_rolepermission", "new_roleassignment",
    "new_auditentry", "new_sendrecord", "new_slotrequest", "new_tenantapplication", "new_approval",
    "new_paymentintent", "new_memberdraft", "new_bulletin", "new_menuset",
}


def distinct_object(pairs):
    """拒絕重複 JSON 屬性，保留計數及其範圍的一對一對應。"""
    result = {}
    for name, value in pairs:
        if name in result:
            raise ValueError("基線含重複欄位。")
        result[name] = value
    return result


def counts(value, expected):
    """先驗完整固定欄集合，各計數必須為非負整數。"""
    if not isinstance(value, dict) or set(value) != expected:
        raise ValueError("基線計數欄位不完整。")
    if any(type(count) is not int or count < 0 for count in value.values()):
        raise ValueError("基線計數必須為非負整數。")
    return value


def receipt(document):
    """同一固定複本使用唯一回合與具時區的實際取樣時間。"""
    if not isinstance(document, dict) or set(document) != {
        "organization", "organizationId", "runId", "capturedAt", "deploymentSha", "workerProcess", "host", "channels", "tenants"
    }:
        raise ValueError("基線收據欄位不符。")
    if document["organization"] != "goodshepherd20" or document["organizationId"] != ORG_ID:
        raise ValueError("基線收據組織不符。")
    if not isinstance(document["runId"], str):
        raise ValueError("彩排回合識別不符。")
    run = UUID(document["runId"])
    if run.int == 0 or not isinstance(document["capturedAt"], str):
        raise ValueError("彩排回合識別或時間不符。")
    captured = datetime.fromisoformat(document["capturedAt"])
    if captured.utcoffset() is None:
        raise ValueError("基線時間須含時區。")

    deployment = document["deploymentSha"]
    if not isinstance(deployment, str) or re.fullmatch(r"[0-9a-f]{40}", deployment) is None or deployment == "0" * 40:
        raise ValueError("基線部署 SHA 不符。")

    worker = worker_identity(document["workerProcess"])
    if worker[1] > captured:
        raise ValueError("基線工作程序時序不符。")

    host = counts(document["host"], HOST)
    channels = document["channels"]
    if not isinstance(channels, dict) or not channels or set(channels) - {"T00", "T01", "T02"}:
        raise ValueError("基線 Channel 範圍不符。")
    channel_ids = {}
    channel_counts = {}
    for code, sample in channels.items():
        if not isinstance(sample, dict) or set(sample) != CHANNEL | {"lineChannelId"}:
            raise ValueError("基線 Channel 欄位不完整。")
        channel_id = sample["lineChannelId"]
        if not isinstance(channel_id, str) or re.fullmatch(r"[0-9]{10,20}", channel_id) is None:
            raise ValueError("基線缺正式 LINE Channel ID。")
        channel_ids[code] = channel_id
        channel_counts[f"channel.{code}"] = counts({field: sample[field] for field in CHANNEL}, CHANNEL)
    if len(set(channel_ids.values())) != len(channel_ids):
        raise ValueError("基線正式 LINE Channel ID 重複。")
    tenants = document["tenants"]
    if not isinstance(tenants, dict) or len(tenants) < 2 or any(
        re.fullmatch(r"g0(?:0[1-9]|[1-4][0-9])", code) is None for code in tenants
    ):
        raise ValueError("基線測試教會範圍不符。")
    return run, captured, (deployment, worker, channel_ids), {
        "host": host,
        **channel_counts,
        **{f"tenant.{key}": counts(value, TENANT) for key, value in tenants.items()},
    }


def worker_identity(worker):
    """驗證取樣程序的 PID 與具時區的啟動時刻，保留其值供前後核對。"""
    if not isinstance(worker, dict) or set(worker) != {"pid", "startedAt"}:
        raise ValueError("基線工作程序識別不完整。")
    pid = worker["pid"]
    started = worker["startedAt"]
    if type(pid) is not int or pid <= 0 or not isinstance(started, str):
        raise ValueError("基線工作程序識別不符。")
    started_at = datetime.fromisoformat(started)
    if started_at.utcoffset() is None:
        raise ValueError("基線工作程序時間須含時區。")
    return pid, started_at


def require_empty_tenants(samples):
    """首寫前的彩排教會各項資料須為零，Host 與 Channel 可保留既有基線。"""
    if any(count for scope, metrics in samples.items() if scope.startswith("tenant.")
           for count in metrics.values()):
        raise ValueError("首寫前的彩排教會基線含既有資料。")


def compare(before, after):
    """逐範圍比較同一回合的前後觀察值，回傳固定的差異位置。"""
    prior_run, prior_time, prior_scope, prior = receipt(before)
    next_run, next_time, next_scope, current = receipt(after)
    if prior_run != next_run or prior_time >= next_time or prior_scope != next_scope or prior.keys() != current.keys():
        raise ValueError("前後收據的回合、時序或資源範圍不符。")
    return [
        f"{scope}.{metric}"
        for scope in sorted(prior)
        for metric in sorted(prior[scope])
        if prior[scope][metric] != current[scope][metric]
    ]


def identity_receipt(document, baseline, stage):
    """驗證建立清冊與清理讀回的正式 ID。清理前每筆須存在，清理後須有明確布林結果。"""
    if not isinstance(document, dict) or set(document) != {
        "organization", "organizationId", "runId", "capturedAt", "tenants", "records"
    } or any(document[key] != baseline[key] for key in ("organization", "organizationId", "runId")):
        raise ValueError("清理回執範圍不符。")
    capture = document["capturedAt"]
    if not isinstance(capture, str):
        raise ValueError("清理讀回時間不符。")
    captured_at = datetime.fromisoformat(capture)
    if captured_at.utcoffset() is None:
        raise ValueError("清理讀回時間須含時區。")
    tenants = document["tenants"]
    if not isinstance(tenants, dict) or set(tenants) != set(baseline["tenants"]):
        raise ValueError("清理教會範圍不符。")
    owners = {code: formal_id(value) for code, value in tenants.items()}
    if len(set(owners.values())) != len(owners):
        raise ValueError("清理教會主鍵重複。")
    rows = document["records"]
    if not isinstance(rows, list) or not 1 <= len(rows) <= 256:
        raise ValueError("正式主鍵清冊容量不符。")
    evidence = {}
    fields = {"entity", "id", "tenantCode"}
    if stage != "created":
        fields.add("present")
    for row in rows:
        if not isinstance(row, dict) or set(row) != fields:
            raise ValueError("正式主鍵回執欄位不符。")
        entity, tenant = row["entity"], row["tenantCode"]
        if not isinstance(entity, str) or entity not in CLEANUP_ENTITIES or not isinstance(tenant, str) or tenant not in owners:
            raise ValueError("清理實體或教會不符。")
        present = row.get("present")
        if stage != "created" and (type(present) is not bool or stage == "before" and not present):
            raise ValueError("正式主鍵的存在證據不符。")
        identifier = formal_id(row["id"])
        identity = (entity, identifier)
        if identity in evidence or (entity == "account" and identifier != owners[tenant]):
            raise ValueError("清理主鍵重複或教會不符。")
        evidence[identity] = (tenant, present)
    if {identity[1] for identity in evidence if identity[0] == "account"} != set(owners.values()):
        raise ValueError("缺少正式教會主鍵讀回。")
    return captured_at, owners, evidence


def formal_id(value):
    """只接受非空、標準連字號格式的正式 GUID，正規化大小寫後比較。"""
    if not isinstance(value, str):
        raise ValueError("正式主鍵格式不符。")
    identifier = UUID(value)
    if identifier.int == 0 or str(identifier) != value.lower():
        raise ValueError("正式主鍵格式不符。")
    return identifier


def compare_cleanup(before, after, prior, current, created):
    """逐筆核對建立清冊與兩次讀回的範圍及時序，僅回傳殘留實體類型。"""
    first_run, first_sample, first_scope, first_counts = receipt(before)
    require_empty_tenants(first_counts)
    last_run, last_sample, last_scope, _ = receipt(after)
    if first_run != last_run or first_scope != last_scope:
        raise ValueError("清理前後部署、工作程序或正式 Channel 範圍不符。")
    inventory_time, owners, identities = identity_receipt(created, before, "created")
    first_check, first_owners, first_rows = identity_receipt(prior, before, "before")
    last_check, last_owners, last_rows = identity_receipt(current, after, "after")
    if not first_sample < inventory_time <= first_check < last_check <= last_sample:
        raise ValueError("建立清冊或清理讀回的時序不符。")
    if owners != first_owners or owners != last_owners:
        raise ValueError("清理教會與建立清冊不符。")
    if identities.keys() != first_rows.keys() or identities.keys() != last_rows.keys():
        raise ValueError("清理主鍵與建立清冊不符。")
    if any(identities[key][0] != first_rows[key][0] or identities[key][0] != last_rows[key][0] for key in identities):
        raise ValueError("清理的資料歸屬與建立清冊不符。")
    return sorted({entity for (entity, _), (_, present) in last_rows.items() if present})


def read_bounded(path):
    """取得單份有界原始證據，讀完立即關閉檔案。"""
    with path.open("rb") as stream:
        source = stream.read(MAX_BYTES + 1)
    if not source or len(source) > MAX_BYTES:
        raise ValueError("基線收據大小不符。")
    return source


def read_receipt(path):
    """保留原始 JSON 的 SHA-256，拒絕同名屬性。"""
    source = read_bounded(path)
    return json.loads(source.decode("utf-8"), object_pairs_hook=distinct_object), hashlib.sha256(source).hexdigest()


def verify_f11_csv(path, host_counts, window=None):
    """驗證具名絕對值與共同取樣秒，有來源證據時據本機取樣時區比對時窗。"""
    source = read_bounded(path)
    samples = {metric: set() for metric in F11_METRICS}
    with StringIO(source.decode("utf-8-sig"), newline="") as stream:
        rows = csv.reader(stream, strict=True)
        if next(rows, None) != ["Timestamp", "Provider", "Counter Name", "Counter Type", "Mean/Increment"]:
            raise ValueError("F11 CSV 表頭不符。")
        for row in rows:
            if len(row) != 5:
                raise ValueError("F11 CSV 列格式不符。")
            raw_time, provider, metric, kind, value = row
            if provider != "SpeechMessage.Hosting" or kind != "Metric" or metric not in F11_METRICS:
                raise ValueError("F11 CSV 含未核定的指標來源。")
            stamp = datetime.strptime(raw_time, "%m/%d/%Y %H:%M:%S")
            if window is not None:
                start, end = window
                # CSV 時間只有整秒且沒有偏移。取樣跨偏移已在來源回執拒絕。
                stamp = stamp.replace(tzinfo=start.tzinfo)
                if not start.replace(microsecond=0) <= stamp <= end:
                    raise ValueError("F11 CSV 的樣本超出記錄時窗。")
            if stamp in samples[metric] or value != str(host_counts[F11_METRICS[metric]]):
                raise ValueError("F11 CSV 含重複取樣、變動值或與基線不符。")
            samples[metric].add(stamp)
    queue, leases = samples.values()
    if queue != leases or len(queue) < 2:
        raise ValueError("F11 CSV 缺兩項指標的完整共同取樣。")
    return hashlib.sha256(source).hexdigest()


def verify_f11_sample(csv_path, source_path, baseline, sample_after=None):
    """核對維運來源回執與原始 CSV，有時序下界時，須在下界後開始取樣。"""
    if source_path is None:
        return verify_f11_csv(csv_path, baseline["host"]).upper(), None

    source, source_hash = read_receipt(source_path)
    if not isinstance(source, dict) or set(source) != {
        "machine", "site", "runId", "deploymentSha", "collectorVersion", "exitCode",
        "startedAt", "endedAt", "workerBefore", "workerAfter", "csvSha256"
    } or source["machine"] != "D365APP01" or source["site"] != "GoodShepherd2Test":
        raise ValueError("F11 來源回執的欄位或主機不符。")
    if (source["runId"] != baseline["runId"] or source["deploymentSha"] != baseline["deploymentSha"]
            or source["collectorVersion"] != "10.0.750501" or type(source["exitCode"]) is not int
            or source["exitCode"] != 0):
        raise ValueError("F11 來源回執的回合、部署或取樣工具不符。")
    _, captured, (_, worker, _), _ = receipt(baseline)
    if worker_identity(source["workerBefore"]) != worker or worker_identity(source["workerAfter"]) != worker:
        raise ValueError("F11 取樣前後的工作程序與基線不符。")

    if not isinstance(source["startedAt"], str) or not isinstance(source["endedAt"], str):
        raise ValueError("F11 取樣時窗不符。")
    start = datetime.fromisoformat(source["startedAt"])
    end = datetime.fromisoformat(source["endedAt"])
    if (start.utcoffset() is None or start.utcoffset() != end.utcoffset()
            or not worker[1] <= start < end <= captured
            or sample_after is not None and start <= sample_after):
        raise ValueError("F11 取樣時窗不符。")

    csv_hash = verify_f11_csv(csv_path, baseline["host"], (start, end)).upper()
    if csv_hash != source["csvSha256"]:
        raise ValueError("F11 CSV 與來源回執的雜湊不符。")
    return csv_hash, source_hash.upper()


def verify_hangfire_sample(path, baseline, sample_after=None):
    """核對既有維運監控原件的儲存、回合、部署、時序及三項值，回傳該原件 SHA-256。"""
    source, source_hash = read_receipt(path)
    if not isinstance(source, dict) or set(source) != {
        "source", "runId", "deploymentSha", "capturedAt", "counts"
    } or source["source"] != HANGFIRE_SOURCE:
        raise ValueError("Hangfire 維運回執的欄位或儲存來源不符。")
    if source["runId"] != baseline["runId"] or source["deploymentSha"] != baseline["deploymentSha"]:
        raise ValueError("Hangfire 維運回執的回合或部署不符。")

    _, captured, (_, worker, _), _ = receipt(baseline)
    sampled_at = source["capturedAt"]
    if not isinstance(sampled_at, str):
        raise ValueError("Hangfire 維運回執的取樣時間不符。")
    sample_time = datetime.fromisoformat(sampled_at)
    if (sample_time.utcoffset() is None or not worker[1] <= sample_time <= captured
            or sample_after is not None and sample_time <= sample_after):
        raise ValueError("Hangfire 維運回執的取樣時間不符。")

    observed = counts(source["counts"], HANGFIRE_METRICS.keys())
    if any(observed[name] != baseline["host"][field] for name, field in HANGFIRE_METRICS.items()):
        raise ValueError("Hangfire 維運回執與基線計數不符。")
    return source_hash.upper()


def evidence_time(value):
    """以具偏移的瞬間核對維運回執；只接受可排序的原時間。"""
    if not isinstance(value, str):
        raise ValueError("回復證據時間不符。")
    parsed = datetime.fromisoformat(value)
    if parsed.utcoffset() is None:
        raise ValueError("回復證據缺時區。")
    return parsed


def hash_recovery_artifact(path):
    """一次最多保留一 MiB，僅讀初始長度的正式檔案。讀取途中同控制代碼觀察到變動即拒絕。"""
    if not path.is_file():
        raise ValueError("回復原件須為檔案。")
    proof = hashlib.sha256()
    with path.open("rb") as stream:
        initial = os.fstat(stream.fileno())
        if not stat.S_ISREG(initial.st_mode) or initial.st_size <= 0:
            raise ValueError("回復原件格式或大小不符。")
        remaining = initial.st_size
        while remaining:
            block = stream.read(min(remaining, 1024 * 1024))
            if not block:
                raise ValueError("回復原件在讀取期間縮短。")
            proof.update(block)
            remaining -= len(block)
        final = os.fstat(stream.fileno())
        if (initial.st_size, initial.st_mtime_ns) != (final.st_size, final.st_mtime_ns):
            raise ValueError("回復原件在讀取期間變動。")
    return proof.hexdigest().upper()


def verify_recovery_set(paths, baseline):
    """以 CX-021 維運索引與本輪基線逐項核對原件；不解析備份或啟動還原。"""
    index, index_hash = read_receipt(paths[0])
    scope = ("organization", "organizationId", "runId", "deploymentSha")
    if (not isinstance(index, dict) or set(index) != set(scope) | {"startedAt", "ui", "platform", "previous"}
            or any(index[key] != baseline[key] for key in scope)):
        raise ValueError("回復資料的組織、部署或回合不符。")
    ui, platform, previous = (index[key] for key in ("ui", "platform", "previous"))
    shapes = (
        (ui, {"solution", "exportedAt", "sha256"}),
        (platform, {"database", "completedAt", "verifiedAt", "verified", "sha256"}),
        (previous, {"site", "deploymentSha", "retainedAt", "sha256"}),
    )
    if any(not isinstance(value, dict) or set(value) != fields for value, fields in shapes):
        raise ValueError("回復原件的索引欄位不符。")
    if (ui["solution"] != "SpeechMessagePlatformUi" or platform["database"] != "GoodShepherd2Platform"
            or platform["verified"] is not True or previous["site"] != "GoodShepherd2Test"
            or not isinstance(previous["deploymentSha"], str) or previous["deploymentSha"] == "0" * 40
            or re.fullmatch(r"[a-f0-9]{40}", previous["deploymentSha"]) is None):
        raise ValueError("回復原件來源不符或備份未由維運驗證。")
    start = evidence_time(index["startedAt"])
    captured = evidence_time(baseline["capturedAt"])
    if (not start <= evidence_time(platform["completedAt"]) <= evidence_time(platform["verifiedAt"]) <= captured
            or not start <= evidence_time(ui["exportedAt"]) <= captured
            or not start <= evidence_time(previous["retainedAt"]) <= captured):
        raise ValueError("回復原件未在本輪基線前備妥。")

    expected = [entry["sha256"] for entry in (ui, platform, previous)]
    if (any(not isinstance(value, str) or re.fullmatch(r"[0-9A-F]{64}", value) is None for value in expected)
            or len(set(expected)) != len(expected)):
        raise ValueError("回復原件雜湊缺漏或重複。")
    for path, digest in zip(paths[1:], expected, strict=True):
        if hash_recovery_artifact(path) != digest:
            raise ValueError("回復原件與索引雜湊不符。")
    return dict(recoveryReceiptSha256=index_hash.upper(), uiExportSha256=expected[0],
                platformBackupSha256=expected[1], previousPackageSha256=expected[2])


def main():
    """首寫證據有效或前後一致回傳 0，清理差異回傳 1，證據不符回傳 2。"""
    parser = argparse.ArgumentParser(description="比對 M2 彩排資源的前後計數。")
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path, nargs="?")
    parser.add_argument("--first-write-baseline", action="store_true", help="驗證首寫基線及 F11、Hangfire 來源。")
    parser.add_argument("--cleanup-before", type=Path)
    parser.add_argument("--cleanup-after", type=Path)
    parser.add_argument("--created-records", type=Path)
    parser.add_argument("--f11-before-csv", type=Path)
    parser.add_argument("--f11-after-csv", type=Path)
    parser.add_argument("--f11-before-source", type=Path)
    parser.add_argument("--f11-after-source", type=Path)
    parser.add_argument("--hangfire-before-source", type=Path)
    parser.add_argument("--hangfire-after-source", type=Path)
    parser.add_argument("--recovery-set", type=Path, nargs=4,
                        metavar=("索引", "UI匯出", "平台備份", "前版包"), help="核對 M2 腳本首寫用三份回復原件。")
    options = parser.parse_args()
    if options.recovery_set and not options.first_write_baseline:
        parser.error("回復原件只供首寫基線核對。")
    cleanup_paths = (options.cleanup_before, options.cleanup_after, options.created_records)
    hangfire_sources = options.hangfire_before_source, options.hangfire_after_source
    if options.first_write_baseline:
        if (options.after is not None or any(cleanup_paths) or options.f11_after_csv
                or options.f11_after_source or options.hangfire_after_source):
            parser.error("首寫核對只接受一份資源基線。")
        if not options.f11_before_csv or not options.f11_before_source:
            parser.error("正式首寫須提供 F11 原始 CSV 及來源回執。")
        if not options.hangfire_before_source:
            parser.error("正式首寫須提供 Hangfire 維運回執。")
    elif options.after is None:
        parser.error("比對須提供前後兩份資源基線。")
    if not options.first_write_baseline and bool(options.f11_before_csv) != bool(options.f11_after_csv):
        parser.error("前後比對須一併提供兩份 F11 原始 CSV。")
    sources = options.f11_before_source, options.f11_after_source
    if options.f11_before_source and not options.f11_before_csv:
        parser.error("F11 來源回執須附原始 CSV。")
    if not options.first_write_baseline and any(sources) and not all(sources):
        parser.error("前後比對須一併提供兩份 F11 來源回執。")
    if options.f11_after_source and not options.f11_after_csv:
        parser.error("F11 來源回執須附原始 CSV。")
    if any(cleanup_paths):
        if not all(cleanup_paths):
            parser.error("正式清理驗收須提供建立清冊及前後兩份主鍵讀回。")
        if not all(sources):
            parser.error("正式清理驗收須提供前後兩份 F11 原始 CSV 及來源回執。")
        if not all(hangfire_sources):
            parser.error("正式清理驗收須提供前後兩份 Hangfire 維運回執。")
    elif not options.first_write_baseline and any(hangfire_sources):
        parser.error("Hangfire 維運回執只供正式首寫或清理驗收。")
    try:
        before, before_hash = read_receipt(options.before)
        if options.first_write_baseline:
            _, _, _, first_counts = receipt(before)
            require_empty_tenants(first_counts)
            csv_hash, source_hash = verify_f11_sample(options.f11_before_csv, options.f11_before_source, before)
            hangfire_hash = verify_hangfire_sample(options.hangfire_before_source, before)
            result = {
                "beforeSha256": before_hash.upper(),
                "f11BeforeCsvSha256": csv_hash,
                "f11BeforeSourceSha256": source_hash,
                "hangfireBeforeSourceSha256": hangfire_hash,
            }
            if options.recovery_set:
                result.update(verify_recovery_set(options.recovery_set, before))
            print(json.dumps(result))
            return 0
        after, after_hash = read_receipt(options.after)
        differences = compare(before, after)
        result = {
            "beforeSha256": before_hash.upper(),
            "afterSha256": after_hash.upper(),
            "differentCounters": differences,
        }
        remaining = []
        cleanup_finished_at = None
        if options.cleanup_before is not None:
            prior, prior_hash = read_receipt(options.cleanup_before)
            current, current_hash = read_receipt(options.cleanup_after)
            created, created_hash = read_receipt(options.created_records)
            remaining = compare_cleanup(before, after, prior, current, created)
            cleanup_finished_at = datetime.fromisoformat(current["capturedAt"])
            result.update(cleanupBeforeSha256=prior_hash.upper(), cleanupAfterSha256=current_hash.upper(),
                          createdRecordsSha256=created_hash.upper(), residualEntityTypes=remaining)
            result.update(
                hangfireBeforeSourceSha256=verify_hangfire_sample(options.hangfire_before_source, before),
                hangfireAfterSourceSha256=verify_hangfire_sample(
                    options.hangfire_after_source, after, sample_after=cleanup_finished_at),
            )
        if options.f11_before_csv is not None:
            before_csv, before_source = verify_f11_sample(options.f11_before_csv, options.f11_before_source, before)
            # 正式清理以逐筆讀回完成為時序下界，早於清理的相同絕對值不足以證明排空。
            sample_after = cleanup_finished_at or datetime.fromisoformat(before["capturedAt"])
            after_csv, after_source = verify_f11_sample(
                options.f11_after_csv, options.f11_after_source, after, sample_after=sample_after)
            if before_csv == after_csv:
                raise ValueError("F11 首寫與清理 CSV 必須為各自取樣。")
            result.update(f11BeforeCsvSha256=before_csv, f11AfterCsvSha256=after_csv)
            if before_source:
                result.update(f11BeforeSourceSha256=before_source, f11AfterSourceSha256=after_source)
    except (OSError, ValueError, RecursionError, csv.Error):
        print("無法驗證 M2 基線收據。", file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 1 if differences or remaining else 0


if __name__ == "__main__":
    raise SystemExit(main())
