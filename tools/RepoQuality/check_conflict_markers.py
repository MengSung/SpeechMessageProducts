"""檔案整體說明

目的與定位：提交、推送、GS2 專案測試與方案 CI 的共用檢查，避免未完成合併的頁面或程式被發布。
主要功能與流程：從目前工作樹根分別檢查工作檔（含未忽略的新檔）與索引，不依賴本輪差異才找標記。
另拒絕尚未解決的索引階段，並對兩個差異層執行 Git 原生空白與衝突檢查。
使用邊界與維護：限 Git 文字檔，不解析二進位或被忽略的本機產物。只輸出 Git 報告的檔名與檢查項目，
不回顯程式行或衝突標籤。同步子程序由單次檢查擁有，逾時由 subprocess 回收，Git 異常一律拒絕。
"""

import subprocess
import sys


def git(*args):
    """固定執行唯讀 Git 指令，將診斷與來源本文隔離，呼叫端按子命令判定結束碼。"""
    return subprocess.run(["git", "--no-pager", *args], capture_output=True, timeout=90)


def main():
    """僅 grep 的 1 表示未命中，其他失敗不可當作乾淨工作樹。"""
    try:
        root = git("rev-parse", "--show-prefix")
        if root.returncode or root.stdout.strip():
            raise RuntimeError
        stages = git("ls-files", "--unmerged", "-z")
        if stages.returncode:
            raise RuntimeError
        failed = bool(stages.stdout)
        if failed:
            print("Unmerged index entries", file=sys.stderr)
        # 第一行有 UTF-8 BOM 時仍視為行首，不比對行內文字或單獨的等號分隔線。
        for layer, scope in (("worktree", "--untracked"), ("index", "--cached")):
            scan = git("grep", scope, "--no-color", "-I", "-l", "-E",
                       r"^(" + "\ufeff" + r")?(<<<<<<<|>>>>>>>)", "--", ".")
            if scan.returncode == 0:
                failed = True
                print(f"Conflict marker ({layer}):", file=sys.stderr)
                print(scan.stdout.decode("utf-8", "replace").rstrip(), file=sys.stderr)
            elif scan.returncode != 1:
                raise RuntimeError
        for args in (("diff", "--check"), ("diff", "--cached", "--check")):
            if git(*args).returncode:
                failed = True
                print("Failed: git", *args, file=sys.stderr)
        return int(failed)
    except (RuntimeError, OSError, subprocess.TimeoutExpired):
        print("Unable to verify Git worktree and index.", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
