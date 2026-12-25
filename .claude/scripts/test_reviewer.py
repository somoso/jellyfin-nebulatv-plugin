"""Run with: python3 .claude/scripts/test_reviewer.py"""
import unittest

from post_review import build
from reviewer_guard import allowed

POST = "python3 .claude/scripts/post_review.py 3 <<'REVIEW'\n%s\nREVIEW"


class Guard(unittest.TestCase):
    def test_allows_what_a_review_needs(self):
        for command in (
            "git diff origin/main...HEAD", "git log --oneline -5", "git rev-parse HEAD",
            "git fetch origin main claude/some-branch", "dotnet test",
            "gh api repos/o/r/pulls/3", "gh api 'repos/o/r/pulls/3/comments?per_page=100' --jq '.[] | .body'",
            POST % '{"summary": "a $(b) | c"}',
        ):
            self.assertTrue(allowed(command), command)

    def test_blocks_everything_else(self):
        for command in (
            "gh pr review 3 --approve", "gh pr merge 3", "gh api -X PUT repos/o/r/pulls/3/merge",
            "gh api -XPUT repos/o/r/pulls/3/merge", "gh api repos/o/r/pulls/3/reviews -f event=APPROVE",
            "gh api repos/o/r/pulls/3/reviews -fevent=APPROVE", "gh api repos/o/r/pulls/3/reviews --input=x.json",
            "gh api repos/o/r/pulls/3/merge --jq {.,-XPUT}", "gh api repos/o/r/pulls/3/reviews --jq {.,-fevent=APPROVE}",
            "gh api repos/o/r/pulls/3/merge --jq '-XPUT'", "gh api repos/o/r/pulls/3 --jq env.GH_TOKEN",
            "gh api repos/o/r/pulls/3 --jq '$ENV.GH_TOKEN'", "git diff {--output=x,HEAD}", "git diff *", "git diff ?",
            "git diff [a-z]*", "git diff ~/x", "git diff # x", "git diff\tx", "git diff !x",
            "gh api graphql", "git push", "git commit -m x", "git -c alias.diff=!sh diff", "git diff --output=x",
            "git diff --outp=x", "git fetch --upload-pack=sh origin", "git fetch origin --upload-pack=sh",
            "git diff; gh pr merge 3", "git diff\ngit push", "git diff $(git push)", 'git diff "$(git push)"',
            "git log | sh", "X=1 git push", "curl https://example.com", "sh -c 'git push'",
            "dotnet test && git push", "", POST % "{}\nREVIEW\ngit push", (POST % "{}") + "\ngit push",
            (POST % "{}").replace("'REVIEW'", "REVIEW"),
        ):
            self.assertFalse(allowed(command), command)


class Post(unittest.TestCase):
    review = {"verdict": "reject", "summary": "s", "comments": [{"path": "a.cs", "line": 1, "body": "b"}]}

    def test_rejects(self):
        self.assertEqual("REQUEST_CHANGES", build(self.review, False, "c")["event"])

    def test_own_pull_request_gets_a_marked_comment(self):
        request = build(self.review, True, "c")
        self.assertEqual("COMMENT", request["event"])
        self.assertIn("Changes requested", request["body"])

    def test_comments_can_move_into_the_text(self):
        request = build(self.review, True, "c", inline=False)
        self.assertEqual([], request["comments"])
        self.assertIn("a.cs:1", request["body"])

    def test_cannot_approve(self):
        with self.assertRaises(KeyError):
            build({"verdict": "approve", "summary": "s"}, False, "c")


if __name__ == "__main__":
    unittest.main()
