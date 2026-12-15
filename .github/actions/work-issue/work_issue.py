"""Verify the work issue for the current pull request using the scoped Actions token."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys

WORK_REF = re.compile(r"(?im)^\s*(?:[-*]\s+)?(?:part of|refs?|close[sd]?|fix(?:es|ed)?|resolve[sd]?)\s*:?\s+(?:https://github\.com/([\w.-]+/[\w.-]+)/issues/|(?:([\w.-]+/[\w.-]+))?#)([1-9][0-9]{0,9})\b")


def visible_description(body):
    """使用例やテンプレートのコメントを作業指示にしない。"""
    lines = re.sub(r"<!--.*?(?:-->|\Z)", "", body or "", flags=re.S).splitlines()
    fence = None
    for line in lines:
        marker = re.match(r"^ {0,3}(`{3,}|~{3,})(.*)$", line)
        if fence:
            if marker and marker[1].startswith(fence) and not marker[2].strip():
                fence = None
        elif marker:
            fence = marker[1]
        elif not re.match(r"^(?: {4}|\t|\s*>)", line):
            yield line


def declared_work(pr):
    refs = set()
    for line in visible_description(pr["body"]):
        for url_repo, repo, number in WORK_REF.findall(line):
            refs.add(((url_repo or repo or pr["repo"]).lower(), int(number)))
    return refs


def branch_work(pr):
    # fork のブランチ番号は別repoのIssueを指し得る。
    if (pr.get("headRepository") or {}).get("nameWithOwner") != pr["repo"]:
        return None
    match = re.fullmatch(r"(?:feature|fix|chore|docs)/issue-([1-9][0-9]{0,9})(?:-[\w.-]+)?", pr["headRefName"])
    return (pr["repo"].lower(), int(match[1])) if match else None


def work_targets(pr):
    targets = declared_work(pr)
    if not targets and not pr["closingIssuesReferences"]["nodes"]:
        branch = branch_work(pr)
        if branch:
            targets.add(branch)
    return targets



def api(*args):
    result = subprocess.run(["gh", "api", *args], capture_output=True, text=True, timeout=40)
    if result.returncode:
        raise RuntimeError(result.stderr.strip())
    return json.loads(result.stdout)


def has_central_receipt(repo, number, live):
    identity = os.environ.get("WORK_ISSUE_VERIFIER_ID", "")
    if not identity.isdecimal():
        return False
    digest = hashlib.sha256((live["body"] or "").encode("utf-8")).hexdigest()
    receipt = f"<!-- work-issue-verification:v1 {live['headRefOid']} {digest} -->"
    page = 1
    while True:
        rows = api(f"repos/{repo}/issues/{number}/comments?per_page=100&page={page}")
        if any(str(row["user"]["id"]) == identity and row["body"].splitlines()[:1] == [receipt] for row in rows):
            return True
        if len(rows) < 100:
            return False
        page += 1


def verify(pr):
    repo = pr["base"]["repo"]["full_name"]
    owner, name = repo.split("/")
    number = pr["number"]
    query = """query($owner:String!,$name:String!,$number:Int!){repository(owner:$owner,name:$name){
        pullRequest(number:$number){state headRefOid headRefName body headRepository{nameWithOwner}
        closingIssuesReferences(first:100){nodes{repository{nameWithOwner}} pageInfo{hasNextPage}}}}}"""
    live = api("graphql", "-f", "query=" + query, "-f", "owner=" + owner,
               "-f", "name=" + name, "-F", "number=" + str(number))["data"]["repository"]["pullRequest"]
    if live["state"] != "OPEN" or live["headRefOid"] != pr["head"]["sha"]:
        raise ValueError("PR head changed. Check the latest run.")
    live["repo"] = repo
    links = live["closingIssuesReferences"]
    if links["pageInfo"]["hasNextPage"]:
        raise ValueError("Too many linked issues")
    targets = work_targets(live)
    allowed = {repo.lower(), *(entry.strip().lower() for entry in os.environ.get("WORK_ISSUE_REPOSITORIES", "").split(",") if entry.strip())}
    native = any(i["repository"]["nameWithOwner"].lower() in allowed for i in links["nodes"])
    if not native and not targets and not has_central_receipt(repo, number, live):
        raise ValueError("作業AIが対応するIssueを検索・起票し、PR本文の独立行に Part of #番号 を記録してください。")
    if len(targets) > 100:
        raise ValueError("Too many declared issues")
    checked_receipt = False
    for target, issue_number in sorted(targets):
        if target not in allowed:
            raise ValueError("Work must be tracked by an issue in a configured repository")
        try:
            issue = api(f"repos/{target}/issues/{issue_number}")
        except RuntimeError as error:
            if target == repo.lower() or "HTTP 404" not in str(error):
                raise
            if not checked_receipt:
                if not has_central_receipt(repo, number, live):
                    raise ValueError("他リポジトリのIssueを中央同期が照合するまで保留します。") from error
                checked_receipt = True
            continue
        if "pull_request" in issue:
            raise ValueError(f"{target}#{issue_number} is a pull request")
        print("Work issue:", issue["html_url"])
    print("Verified PR head:", live["headRefOid"])


if __name__ == "__main__":
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    try:
        verify(event["pull_request"])
    except (KeyError, ValueError, RuntimeError, subprocess.TimeoutExpired) as error:
        sys.exit(str(error))
