"""檔案整體說明

目的與定位：用真正的暫存 Git 儲存庫驗證好牧人共用守門，防止提交帶有衝突標記的進度頁。
主要功能與流程：依序建立正常、未追蹤、索引與工作樹不同、已提交的合成頁面，檢查拒絕碼與路徑。
使用邊界與維護：不使用產品檔案、遠端或身分設定。測試獨占暫存目錄及限時子程序，結束後自動回收。
斷言輸出不洩漏標記後的文字，合法的內嵌範例與二進位檔則不應被誤拒。
"""

from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

GUARD = Path(__file__).resolve().parents[1] / "check_conflict_markers.py"


class ConflictGuardTests(unittest.TestCase):
    """所有狀態在獨立索引中建立，避免真正索引與全域提交身分受測試影響。"""

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.page = self.root / "彩排 頁.html"
        self.git("init", "-q")
        self.page.write_bytes(b"valid\n")
        self.commit()

    def git(self, *args):
        subprocess.run(["git", "-c", "core.autocrlf=false", *args],
                       cwd=self.root, check=True, timeout=15, capture_output=True)

    def commit(self):
        self.git("add", ".")
        self.git("-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                 "commit", "-qm", "fixture")

    def check_guard(self, code, diagnostic=b""):
        result = subprocess.run([sys.executable, str(GUARD)], cwd=self.root,
                                capture_output=True, timeout=30)
        self.assertEqual(code, result.returncode, result.stderr)
        self.assertIn(diagnostic, result.stderr)
        self.assertNotIn(b"private-label", result.stderr + result.stdout)

    def test_embedded_examples_and_binary_are_allowed(self):
        self.page.write_bytes(b"example <<<<<<< text\n >>>>>>>\n======\n")
        (self.root / "image.bin").write_bytes(b"\0\n<<<<<<< binary")
        self.check_guard(0)

    def test_unmerged_index_with_clean_worktree_is_rejected(self):
        """真正的雙分支合併失敗後只清掉工作檔標記，未解的索引仍必須擋下。"""
        base = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root, timeout=15).strip().decode()
        self.git("checkout", "-qb", "first")
        self.page.write_bytes(b"left\n")
        self.commit()
        self.git("checkout", "-qb", "second", base)
        self.page.write_bytes(b"right\n")
        self.commit()
        with self.assertRaises(subprocess.CalledProcessError):
            self.git("-c", "user.name=Test", "-c", "user.email=test@example.invalid", "merge", "first")
        self.page.write_bytes(b"apparently clean\n")
        self.check_guard(1, b"Unmerged index")

    def test_each_marker_in_worktree_or_untracked_is_rejected(self):
        for path in (self.page, self.root / "new.js"):
            for token in (b"<", b">"):
                with self.subTest(path=path, token=token):
                    path.write_bytes(b"ok\r\n" + token * 7 + b" private-label\r\n")
                    self.check_guard(1, b"worktree")
                    path.write_bytes(b"ok\n")

    def test_staged_only_even_if_worktree_looks_clean(self):
        self.page.write_bytes(b">>>>>>>private-label")
        self.git("add", ".")
        self.page.write_bytes(b"clean\n")
        self.check_guard(1, b"index")

    def test_unchanged_committed_marker_and_bom(self):
        self.page.write_bytes(b"\xef\xbb\xbf<<<<<<< private-label\n")
        self.commit()
        self.check_guard(1, b"worktree")

    def test_diff_checks_reject_whitespace_in_each_layer(self):
        self.page.write_bytes(b"bad \n")
        self.check_guard(1, b"diff --check")
        self.git("add", ".")
        self.check_guard(1, b"diff --cached --check")

    def test_missing_repository_fails_closed(self):
        with tempfile.TemporaryDirectory() as directory:
            result = subprocess.run([sys.executable, str(GUARD)], cwd=directory,
                                    capture_output=True, timeout=30)
            self.assertNotEqual(0, result.returncode)


if __name__ == "__main__":
    unittest.main()
