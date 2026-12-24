"""Enforce this repository's workflow trust and resource policy.

This is a regression guard, not a proof that arbitrary workflow code is safe.
actionlint separately checks GitHub Actions syntax and expressions.
"""
import copy
import json
import re
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[1]
WORKFLOWS = {"validate.yml", "build-listing.yml", "release-vpm.yml",
             "release-candidate.yml", "check-upstream.yml", "project-activity-relay.yml"}
JOBS = {
    "validate.yml": {"schema"}, "release-candidate.yml": {"candidate"},
    "release-vpm.yml": {"resolve-candidate", "release", "dispatch-listing"},
    "check-upstream.yml": {"inspect"},
    "build-listing.yml": {"changes", "check-listing-builder", "listing-validation", "build-listing"},
}
PAGES_GATE = ("(github.event_name == 'workflow_dispatch' && (github.ref == 'refs/heads/main' "
              "|| startsWith(github.ref, 'refs/tags/v'))) || (github.event_name == 'release' "
              "&& github.event.release.draft == false)")
WRITE_JOBS = {
    ("release-vpm.yml", "release"): {"contents": "write", "actions": "read"},
    ("release-vpm.yml", "dispatch-listing"): {"contents": "read", "actions": "write"},
    ("build-listing.yml", "build-listing"): {"contents": "read", "pages": "write", "id-token": "write"},
}
MIRROR_ENV = {"VPM_MIRROR_TOKEN": "${{ secrets.VPM_MIRROR_TOKEN }}"}
MIRROR_ORG_ENV = dict(MIRROR_ENV, VPM_ORG_MIRROR_TOKEN="${{ secrets.VPM_ORG_MIRROR_TOKEN }}")
PUBLICATION_RUNS = {
    "mirror-preflight": "python3 Tools/sync-vpm-mirrors.py --preflight",
    "prepare-publication": 'python3 Tools/prepare-exporter-publication.py --publication-root Website --official-root "$RUNNER_TEMP/official-exporter-publication"',
    "mirror-deploy-guard": 'python3 Tools/sync-vpm-mirrors.py --verify-before-deployment "$RUNNER_TEMP/official-exporter-publication"',
    "mirrors": 'python3 Tools/sync-vpm-mirrors.py --publication-root "$RUNNER_TEMP/official-exporter-publication"',
}
PUBLICATION_MARKERS = ("VPM_MIRROR_TOKEN", "VPM_ORG_MIRROR_TOKEN", "sync-vpm-mirrors.py", "prepare-exporter-publication.py")
DEPLOYMENT = {"id": "deployment", "uses": "actions/deploy-pages@d6db90164ac5ed86f2b6aed7e0febac5b3c0c03e"}
PR_EVENTS = {"types": ["opened", "synchronize", "reopened", "edited"]}
CANDIDATE_COMMIT = "${{ github.event_name == 'push' && github.sha || inputs.expected_commit }}"
WEBSITE_ONLY_PATHS = ["Website/**", ".github/workflows/release-candidate.yml",
                      "Tools/check-gitflow.py", "Tools/check-pipeline.py", "Tools/test-pipeline.py"]
RESOLVE_GATE = ("github.event_name == 'workflow_run' && github.event.workflow_run.conclusion == 'success' "
                "&& github.event.workflow_run.event == 'push' && github.event.workflow_run.head_branch == 'main' "
                "&& github.event.workflow_run.head_repository.full_name == github.repository")
RELEASE_GATE = ("always() && !cancelled() && ((github.event_name == 'workflow_dispatch' && github.ref == 'refs/heads/main') "
                "|| (github.event_name == 'workflow_run' && needs.resolve-candidate.result == 'success' "
                "&& needs.resolve-candidate.outputs.publish == 'true'))")
RELEASE_SOURCE = "${{ github.event_name == 'workflow_run' && needs.resolve-candidate.outputs.expected_commit || github.sha }}"
CHECKOUT = "actions/checkout@11d5960a326750d5838078e36cf38b85af677262"
PYTHON = "actions/setup-python@a26af69be951a213d495a4c3e4e4022e16d87065"
TAG_GATE = "github.event_name == 'workflow_dispatch' && startsWith(github.ref, 'refs/tags/v')"
TAG_AUTHENTICATION = {"name": "Authenticate published beta tag", "if": TAG_GATE,
                      "env": {"GH_TOKEN": "${{ github.token }}"},
                      "run": "python3 Tools/resolve-staging-beta.py --verify-published-tag"}
# Public issues, pull requests and comments are written by anyone; no workflow may hand them to an AI model.
AI_MARKERS = re.compile(
    r"anthropics/|openai/|actions/ai-inference|run-gemini-cli|github/copilot|api\.anthropic\.com|api\.openai\.com"
    r"|generativelanguage\.googleapis\.com|aiplatform\.googleapis\.com|models\.github\.ai|models\.inference\.ai\.azure\.com"
    r"|openrouter\.ai|bedrock-runtime|ANTHROPIC_|OPENAI_|CLAUDE_CODE_|GEMINI_|@anthropic-ai/"
    r"|\b(?:claude|codex|gemini|copilot|llm|anthropic|openai|gpt-?[0-9][\w.]*|mistral|ollama|deepseek|grok|groq|cohere"
    r"|huggingface)\b",
    re.IGNORECASE)
# Every event value a workflow reads must be one of these reviewed fields; titles, bodies, comments,
# branch names and the raw payload are written by whoever opened the pull request or issue.
EVENT_REFERENCE = re.compile(r"github\s*\.\s*(?:event_path|event_name|head_ref|event)\b(?:\s*\.\s*[\w-]+|\s*\[[^\]]*\])*",
                             re.IGNORECASE)
APPROVED_EVENT_FIELDS = {
    "github.event_name", "github.event.pull_request.number", "github.event.release.draft",
    "github.event.workflow_run.conclusion", "github.event.workflow_run.event", "github.event.workflow_run.head_branch",
    "github.event.workflow_run.head_repository.full_name", "github.event.workflow_run.head_sha",
}
EVENT_PATH = re.compile(r"github_event_path", re.IGNORECASE)
EVENT_PATH_READER = 'event = json.loads(Path(os.environ[\\"GITHUB_EVENT_PATH\\"]).read_text())\\nnumber = int(event[\\"pull_request\\"][\\"number\\"])'
USES = re.compile(r'"uses":\s*"([^"]*)"')


def event_field(reference):
    field = re.sub(r"\[\s*['\"]?([\w-]+)['\"]?\s*\]", r".\1", re.sub(r"\s+", "", reference)).lower()
    return field if field in APPROVED_EVENT_FIELDS else None


def check_untrusted_input(name, text):
    require(not AI_MARKERS.search(text), name + ": AI actions and model APIs are not approved in public workflows")
    require(all(event_field(item) for item in EVENT_REFERENCE.findall(text)),
            name + ": only reviewed event fields may enter workflows (no titles, bodies, comments or branch names)")
    readers = len(EVENT_PATH.findall(text))
    require(readers == 0 or (name == "build-listing.yml" and readers == 1 and EVENT_PATH_READER in text),
            name + ": the raw event payload may only be read for the pull request number")
    require(all(action.startswith("actions/") for action in USES.findall(text)),
            name + ": only actions published by GitHub are approved")
GITFLOW_STEP = {"name": "Check Gitflow pull request target", "if": "github.event_name == 'pull_request'",
                "env": {"GH_TOKEN": "${{ github.token }}"}, "run": "python3 Tools/check-gitflow.py"}


def release_value(output, manual=None):
    return "${{ github.event_name == 'workflow_run' && needs.resolve-candidate.outputs." + output + " || inputs." + (manual or output) + " }}"


RELEASE_VALUES = {
    "VERSION": release_value("version"),
    "EXPECTED_COMMIT": release_value("expected_commit"),
    "EXPECTED_PACKAGE_SHA256": release_value("package_sha256", "expected_package_sha256"),
    "CANDIDATE_RUN_ID": release_value("candidate_run_id"),
    "RELEASE_CHANNEL": "${{ github.event_name == 'workflow_run' && 'beta' || inputs.channel }}",
}


class WorkflowLoader(yaml.SafeLoader):
    pass


# GitHub uses YAML 1.2 booleans: a workflow's "on" key must stay a string.
WorkflowLoader.yaml_implicit_resolvers = copy.deepcopy(yaml.SafeLoader.yaml_implicit_resolvers)
for key, resolvers in WorkflowLoader.yaml_implicit_resolvers.items():
    WorkflowLoader.yaml_implicit_resolvers[key] = [r for r in resolvers if r[0] != "tag:yaml.org,2002:bool"]
WorkflowLoader.add_implicit_resolver("tag:yaml.org,2002:bool", re.compile(r"^(?:true|false)$", re.I), list("tTfF"))


def mapping(loader, node):
    result = {}
    for key_node, value_node in node.value:
        key = loader.construct_object(key_node)
        if key in result:
            raise ValueError("Duplicate YAML key: " + str(key))
        result[key] = loader.construct_object(value_node)
    return result


WorkflowLoader.add_constructor(yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, mapping)


def load_workflow(text):
    value = yaml.load(text, Loader=WorkflowLoader)
    if not isinstance(value, dict):
        raise ValueError("Workflow must be a mapping")
    return value


def require(condition, message):
    if not condition:
        raise ValueError(message)


def release_environment(*names):
    return {name: RELEASE_VALUES[name] for name in names}


def require_release_step(steps, name, environment):
    matches = [step for step in steps if step.get("name") == name]
    require(len(matches) == 1, "Exactly one " + name + " step is required")
    step = matches[0]
    require(step.get("env") == environment,
            name + ": release values must come from explicit manual inputs or authenticated candidate outputs")
    require(set(step) <= {"name", "env", "run"},
            name + ": preserve unconditional default-shell release checks")
    return step


def check_automatic_beta(workflow, jobs):
    require(not workflow.get("defaults") and not workflow.get("env"),
            "Automatic publication must not inherit command or source overrides")
    for job in jobs.values():
        require(not job.get("defaults") and not job.get("env"),
                "Publication jobs must not inherit command or source overrides")
    resolver = jobs["resolve-candidate"]
    outputs = ("publish", "version", "expected_commit", "package_sha256", "candidate_run_id")
    require(resolver.get("outputs") == {name: "${{ steps.candidate.outputs." + name + " }}" for name in outputs},
            "Automatic release outputs must come only from candidate authentication")
    require(resolver.get("steps") == [
        {"uses": CHECKOUT, "with": {"ref": "${{ github.event.workflow_run.head_sha }}",
                                    "fetch-depth": 0, "persist-credentials": False}},
        {"uses": PYTHON, "with": {"python-version": "3.12"}},
        {"name": "Authenticate completed staging candidate", "id": "candidate",
         "env": {"GH_TOKEN": "${{ github.token }}"}, "run": "python3 Tools/resolve-staging-beta.py"},
    ], "Authenticate automatic release inputs in the read-only candidate checkout without overrides")

    steps = jobs["release"]["steps"]
    checkouts = [step for step in steps if str(step.get("uses", "")).startswith("actions/checkout@")]
    require(checkouts == [{"uses": CHECKOUT, "with": {"ref": RELEASE_SOURCE, "fetch-depth": 0,
                                                     "persist-credentials": False}}]
            and steps[0] == checkouts[0],
            "Publish only the exact authenticated candidate or current manually dispatched main commit")
    versions = dict(release_environment("RELEASE_CHANNEL", "EXPECTED_COMMIT"),
                    EXPORTER_VERSION=RELEASE_VALUES["VERSION"], GH_TOKEN="${{ github.token }}")
    version_step = require_release_step(steps, "Verify versions", versions)
    require(version_step.get("run", "").strip() == "python3 Tools/release_policy.py > release-flags.txt",
            "Always enforce manual main policy and hardcoded automatic beta publication")
    receipt = require_release_step(steps, "Verify authentic candidate receipt before publication",
                                   dict(release_environment("CANDIDATE_RUN_ID", "EXPECTED_COMMIT", "VERSION",
                                                            "EXPECTED_PACKAGE_SHA256"), GH_TOKEN="${{ github.token }}"))
    require(receipt.get("run", "").strip() == (
        "python3 Tools/verify-release-candidate.py \\\n"
        '  --run-id "$CANDIDATE_RUN_ID" --commit "$EXPECTED_COMMIT" \\\n'
        '  --version "$VERSION" --package-sha256 "$EXPECTED_PACKAGE_SHA256"'),
        "Always authenticate the exact candidate commit, version and ZIP before publication")
    package = require_release_step(steps, "Build exporter package",
                                   release_environment("VERSION", "EXPECTED_PACKAGE_SHA256"))
    publish = require_release_step(steps, "Publish release",
                                   dict(release_environment("VERSION", "EXPECTED_COMMIT"),
                                        GH_TOKEN="${{ github.token }}"))
    require(re.findall(r"--target\s+(\S+)", publish.get("run", "")) == ['"${EXPECTED_COMMIT}"'],
            "Release tags must target the authenticated source commit rather than a moving workflow SHA")
    require("python3 Tools/build-installer.py --version \"$VERSION\"" in package.get("run", "")
            and 'assets+=("artifacts/com.vrvlog.liltoon-vrm-exporter-installer-${VERSION}.unitypackage")'
            in publish.get("run", ""), "Attach the installer built for the released version")
    # The external creator runs before the ZIP is built, so the candidate hash check covers its effects.
    package_run = package.get("run", "")
    require(package_run.find("Tools/build-installer.py") < package_run.find("Tools/build-package.py"),
            "Build the installer before the exporter ZIP that is checked against the candidate")
    notices = require_release_step(steps, "Check third-party notices", release_environment("VERSION"))
    require(notices.get("run", "").strip() == (
        "python3 Tools/oss_notices.py check \\\n"
        '  --artifact "artifacts/com.vrvlog.liltoon-vrm-exporter-${VERSION}.zip" \\\n'
        '  --artifact "artifacts/com.vrvlog.liltoon-vrm-exporter-installer-${VERSION}.unitypackage"'),
        "Check the third-party notices of every published file without a warning-only mode")
    require(steps.index(version_step) < steps.index(receipt) < steps.index(package)
            < steps.index(notices) < steps.index(publish),
            "Keep version policy, candidate receipt, reproducible build, notice check and publication ordered")
    # UniVRM is bundled inside the exporter: no input, output, build or asset may bring back its packages.
    require(not re.search(r"(?i)univrm|com\.vrmc", json.dumps(workflow)),
            "Release only the exporter ZIP; UniVRM is bundled, not a dependency package")

    dispatch = jobs["dispatch-listing"]
    require(dispatch.get("needs") == ["release", "resolve-candidate"]
            and dispatch.get("if") == "always() && !cancelled() && needs.release.result == 'success'",
            "Only a successful release may dispatch its listing, including manual releases")
    expected_run = '''listing_state=$(gh api "repos/${GITHUB_REPOSITORY}/actions/workflows/build-listing.yml" --jq .state)
if [ "$listing_state" = "active" ]; then
  listing_ref=main
  if [ "$RELEASE_CHANNEL" = beta ]; then
    listing_ref="v${VERSION}"
  fi
  gh workflow run build-listing.yml --repo "$GITHUB_REPOSITORY" --ref "$listing_ref"
else
  echo "Release published. Website/VPM deployment remains paused (workflow state: ${listing_state})." >> "$GITHUB_STEP_SUMMARY"
fi
'''
    require(dispatch.get("steps") == [{"name": "Start VPM listing deployment when enabled",
                                      "env": dict(release_environment("VERSION", "RELEASE_CHANNEL"),
                                                  GH_TOKEN="${{ github.token }}"), "run": expected_run}],
            "Beta listing dispatch must use its published immutable version tag and preserve disabled publication")


def contains_secret_reference(value):
    return re.search(r"\bsecrets\s*[.\[]", json.dumps(value)) is not None


def publication_environment(identity):
    # Preparation reads only the personal-owner official site; other mirror
    # commands also access the separately scoped organization compatibility site.
    return MIRROR_ENV if identity == "prepare-publication" else MIRROR_ORG_ENV


def check_publication_step(name, job_name, step):
    """Only the reviewed publication commands may handle the mirror credential."""
    identity = step.get("id")
    text = json.dumps(step)
    if identity not in PUBLICATION_RUNS and not any(marker in text for marker in PUBLICATION_MARKERS):
        return
    require((name, job_name) == ("build-listing.yml", "build-listing"),
            "Mirror preparation and credentials belong only to the Pages publication job")
    require(identity in PUBLICATION_RUNS and step.get("run") == PUBLICATION_RUNS[identity],
            "Unreviewed mirror command or destination override")
    allowed = {"id", "name", "run", "env"}
    require(step.get("env") == publication_environment(identity), "Mirror credential must use only the dedicated step environment")
    require(set(step) <= allowed, "Publication steps must use default success, shell and working directory")


def check_step_secrets(name, job_name, step):
    if not contains_secret_reference(step):
        return
    require((name, job_name) == ("build-listing.yml", "build-listing"),
            "Only the existing Pages publication job may reference secrets")
    if step.get("id") in PUBLICATION_RUNS:
        require(step.get("env") == publication_environment(step["id"]), "Mirror credential environment is not approved")
    else:
        require(step.get("name") == "Generate VPM listing"
                and step.get("env") == {"GITHUB_TOKEN": "${{ secrets.GITHUB_TOKEN }}"},
                "Unreviewed secret reference outside the mirror steps or existing listing builder")
    require(not contains_secret_reference({key: value for key, value in step.items() if key != "env"}),
            "Secrets must enter only the approved step environment")


def check_mirror_publication(workflow, job):
    require(workflow.get("env") == {"listPublishDirectory": "Website", "pathToCi": "ci"},
            "Preserve the fixed publication paths and command environment")
    require(not workflow.get("defaults") and not job.get("defaults") and not job.get("env"),
            "Publication commands must not inherit shell, directory or credential overrides")
    require(job.get("environment") == {"name": "github-pages", "url": "${{ steps.deployment.outputs.page_url }}"},
            "Preserve the existing Pages environment and approval boundary")
    steps = job.get("steps", [])
    require(steps[:2] == [
        {"uses": CHECKOUT, "with": {"persist-credentials": False, "fetch-depth": 0}},
        TAG_AUTHENTICATION,
    ], "Authenticate published beta tags in their exact checkout before exposing mirror credentials")
    positions = {}
    for identity in PUBLICATION_RUNS:
        matches = [i for i, step in enumerate(steps) if step.get("id") == identity]
        require(len(matches) == 1, "Exactly one reviewed " + identity + " step is required")
        positions[identity] = matches[0]
    deployments = [i for i, step in enumerate(steps) if str(step.get("uses", "")).startswith("actions/deploy-pages@")]
    require(len(deployments) == 1 and steps[deployments[0]] == DEPLOYMENT,
            "Preserve the sole successful canonical Pages deployment")
    uploads = [i for i, step in enumerate(steps) if str(step.get("uses", "")).startswith("actions/upload-pages-artifact@")]
    require(len(uploads) == 1, "Exactly one canonical Pages artifact upload is required")
    checks = [i for i, step in enumerate(steps)
              if step.get("run") == 'python3 Tools/check-listing.py --listing "$listPublishDirectory/index.json"'
              and set(step) <= {"name", "run"}]
    require(len(checks) == 1 and checks[0] < positions["prepare-publication"],
            "Validate the complete listing before preparing publication")
    require(positions["mirror-preflight"] < positions["prepare-publication"] < uploads[0]
            < positions["mirror-deploy-guard"] < deployments[0] < positions["mirrors"],
            "Preserve preflight, preparation, upload, fresh deployment guard, deployment and mirror order")
    require(positions["mirror-deploy-guard"] == deployments[0] - 1,
            "The fresh mirror guard must immediately precede canonical deployment")
    require(positions["mirrors"] == len(steps) - 1, "Mirror publication must be the final Pages publication step")


def check_project_relay(workflow):
    """Only the fixed, metadata-free dispatch is allowed to use the dedicated App."""
    check_untrusted_input("project-activity-relay.yml", json.dumps(workflow))
    require(set(workflow) == {"name", "on", "permissions", "jobs"} and workflow["permissions"] == {},
            "Relay must have no global token scope, shell defaults, inputs or environment")
    events = workflow["on"]
    require(set(events) == {"workflow_dispatch", "push", "issues", "issue_comment", "pull_request_target", "release"}
            and events["workflow_dispatch"] is None and events["push"] == {"branches":["develop"]},
            "Relay accepts only reviewed repository events")
    allowed = {"issues":{"opened","reopened","edited","closed","labeled","unlabeled","transferred","deleted"},
               "issue_comment":{"created","edited","deleted"},
               "pull_request_target":{"opened","reopened","synchronize","edited","closed","ready_for_review","converted_to_draft"},
               "release":{"published","edited","unpublished","deleted"}}
    for event, types in allowed.items():
        require(set(events[event]) == {"types"} and set(events[event]["types"]) == types, "Unexpected relay trigger")
    jobs = workflow["jobs"]
    require(set(jobs) == {"queue","notify"}, "Unexpected relay job")
    for key, job in jobs.items():
        extra = "permissions" if key == "queue" else "environment"
        require(set(job) == {"if","runs-on","timeout-minutes","concurrency","steps",extra}
                and job["runs-on"] == "ubuntu-latest" and job["timeout-minutes"] == 3
                and job["concurrency"] == {"group":"project-activity-"+key,"cancel-in-progress":False},
                "Relay jobs require bounded, hosted execution")
    queue, notify = jobs["queue"], jobs["notify"]
    repo = "github.repository == 'VR-Vlog/VR-Vlog-Avatar-Exporter' && "
    require(queue["permissions"] == {"actions":"write"} and queue["if"] == repo +
            "github.event_name != 'workflow_dispatch' && github.actor != 'vr-vlog-project-epic-sync[bot]' && vars.PROJECT_SYNC_WAKE_APP_ID != ''",
            "Only non-recursive events may queue the default branch")
    require(notify["environment"] == "project-activity-relay" and notify["if"] == repo +
            "github.event_name == 'workflow_dispatch' && github.ref == 'refs/heads/develop'",
            "Relay credential requires the protected default branch environment")
    def without_name(steps):
        return [{k:v for k,v in step.items() if k != "name"} for step in steps]
    require(without_name(queue["steps"]) == [{"env":{"GH_TOKEN":"${{ github.token }}"},
            "run":'gh workflow run project-activity-relay.yml --repo "$GITHUB_REPOSITORY" --ref develop >/dev/null'}],
            "Queue may only dispatch the same workflow on develop")
    require(without_name(notify["steps"]) == [
        {"id":"app", "uses":"actions/create-github-app-token@fee1f7d63c2ff003460e3d139729b119787bc349",
         "with":{"app-id":"${{ vars.PROJECT_SYNC_WAKE_APP_ID }}","private-key":"${{ secrets.PROJECT_SYNC_WAKE_PRIVATE_KEY }}",
                 "owner":"VR-Vlog","repositories":"VR-Vlog","permission-actions":"write"}},
        {"env":{"GH_TOKEN":"${{ steps.app.outputs.token }}"},
         "run":"gh workflow run project-activity-sync.yml --repo VR-Vlog/VR-Vlog --ref develop >/dev/null"}],
        "Protected relay must only dispatch its fixed destination")


def check(name, workflow):
    if name == "project-activity-relay.yml":
        return check_project_relay(workflow)
    events = workflow.get("on")
    require(isinstance(events, dict), name + ": explicit event mapping required")
    allowed = {"pull_request", "push", "workflow_dispatch", "release"}
    if name == "release-vpm.yml":
        allowed.add("workflow_run")
    require(set(events) <= allowed, name + ": unsafe or unreviewed trigger")
    check_untrusted_input(name, json.dumps(workflow))
    require(workflow.get("permissions") in ({}, {"contents": "read"}), name + ": default permissions must be read-only")
    require(isinstance(workflow.get("concurrency"), dict), name + ": concurrency required")
    jobs = workflow.get("jobs", {})
    require(set(jobs) == JOBS[name], name + ": job inventory requires review")
    require(not contains_secret_reference(workflow.get("env", {})), name + ": global secrets are not approved")
    metadata = {key: value for key, value in workflow.items() if key != "jobs"}
    require(not contains_secret_reference(metadata), name + ": global secret references are not approved")
    require(not any(marker in json.dumps(metadata) for marker in PUBLICATION_MARKERS),
            name + ": mirror commands and credentials must be step scoped")
    for job_name, job in jobs.items():
        prefix = name + ": " + job_name
        require(job.get("runs-on") == "ubuntu-latest", prefix + ": only standard hosted Ubuntu is approved")
        timeout = job.get("timeout-minutes")
        require(type(timeout) is int and 1 <= timeout <= 30, prefix + ": bounded timeout required")
        require(job.get("continue-on-error", False) is False, prefix + ": job failures must block")
        permissions = job.get("permissions", workflow["permissions"])
        require(isinstance(permissions, dict), prefix + ": explicit permissions mapping required")
        if "write" in permissions.values():
            require(permissions == WRITE_JOBS.get((name, job_name)), prefix + ": unexpected write permission")
            require(job.get("if"), prefix + ": publication trigger gate required")
        else:
            require(set(permissions.values()) <= {"read", "none"}, prefix + ": unknown permission")
            require(not contains_secret_reference(job), prefix + ": read-only jobs must not receive secrets")
        require(job.get("container") is None and job.get("services") is None,
                prefix + ": unreviewed containers/services")
        metadata = {key: value for key, value in job.items() if key != "steps"}
        require(not contains_secret_reference(metadata), prefix + ": secrets must be step scoped")
        require(not any(marker in json.dumps(metadata) for marker in PUBLICATION_MARKERS),
                prefix + ": mirror commands and credentials must be step scoped")
        for step in job.get("steps", []):
            require(step.get("continue-on-error", False) is False, prefix + ": step failures must block")
            action = step.get("uses")
            if action:
                require(re.fullmatch(r"[\w.-]+/[\w./-]+@[0-9a-f]{40}", action), prefix + ": action must be SHA pinned")
                if action.startswith("actions/checkout@"):
                    require(step.get("with", {}).get("persist-credentials") is False, prefix + ": checkout credentials must not persist")
                if action.startswith("actions/upload-artifact@") or action.startswith("actions/upload-pages-artifact@"):
                    days = step.get("with", {}).get("retention-days")
                    require(type(days) is int and 1 <= days <= 7, prefix + ": artifact retention must be bounded")
                    path = step.get("with", {}).get("path", "")
                    require(path in {"work/candidate", "work/installer", "${{ env.listPublishDirectory }}"}, prefix + ": artifact upload scope is not approved")
            require("${{" not in step.get("run", ""), prefix + ": expressions must enter scripts through env")
            check_publication_step(name, job_name, step)
            check_step_secrets(name, job_name, step)

    if name == "validate.yml":
        require(set(events) == {"pull_request", "push"}, "Validate must run on every PR and develop push")
        require(events["pull_request"] == {"types":[*PR_EVENTS["types"], "labeled"]}, "Validate must recheck every PR target edit")
        require(events["push"] == {"branches": ["develop"]}, "Validate push must target develop; main is validated by its candidate")
        require("schema" in jobs, "Required schema check must be preserved")
        steps = jobs["schema"].get("steps", [])
        guards = [i for i, step in enumerate(steps) if "Tools/check-gitflow.py" in step.get("run", "")]
        require(len(guards) == 1 and steps[guards[0]] == GITFLOW_STEP,
                "Every PR needs the required Gitflow target guard")
        validation = [i for i, step in enumerate(steps)
                      if step.get("run") == "python3 Tools/run-validation.py --report work/validation.json"]
        require(len(validation) == 1 and guards[0] < validation[0], "Check Gitflow before complete host validation")
    if name == "check-upstream.yml":
        require(set(events) == {"workflow_dispatch"}, name + ": manual trigger required")
    if name == "release-candidate.yml":
        require(set(events) == {"push", "workflow_dispatch"}
                and events["push"] == {"branches": ["main"], "paths-ignore": WEBSITE_ONLY_PATHS},
                "Staging candidates must run on package main pushes or explicit manual dispatch only")
        steps = jobs["candidate"].get("steps", [])
        source = [step for step in steps if step.get("name") == "Require exact main source"]
        build = [step for step in steps if step.get("name") == "Build and inspect the candidate"]
        require(len(source) == len(build) == 1, "Require one exact-source guard and candidate build")
        require(source[0] == {"name": "Require exact main source", "env": {"EXPECTED_COMMIT": CANDIDATE_COMMIT},
                              "run": 'test "$GITHUB_SHA" = "$EXPECTED_COMMIT"\ntest "$GITHUB_REF" = refs/heads/main\n'},
                "Bind push candidates to the event SHA and manual candidates to the expected SHA")
        require(build[0] == {"name": "Build and inspect the candidate", "env": {"EXPECTED_COMMIT": CANDIDATE_COMMIT},
                             "run": 'python3 Tools/build-release-candidate.py --expected-commit "$EXPECTED_COMMIT" --report work/validation.json'},
                "Build the candidate from the same event-specific expected SHA")
        require(steps.index(source[0]) < steps.index(build[0]), "Verify the main source before building its candidate")
    if name in {"release-vpm.yml", "release-candidate.yml"}:
        inputs = events["workflow_dispatch"].get("inputs", {})
        require(inputs.get("expected_commit", {}).get("required") is True, name + ": expected commit required")
        if name == "release-candidate.yml":
            require(jobs["candidate"].get("if") == "github.ref == 'refs/heads/main'",
                    name + ": main-only job required")
        group = "release-vpm" if name == "release-vpm.yml" else "release-candidate"
        require(workflow["concurrency"] == {"group": group, "cancel-in-progress": False, "queue": "max"},
                name + ": preserve and serialize queued manual runs")
    if name in {"validate.yml", "release-vpm.yml", "release-candidate.yml"}:
        job_name = {"validate.yml": "schema", "release-vpm.yml": "release", "release-candidate.yml": "candidate"}[name]
        require(any(step.get("run") == "python3 Tools/run-validation.py --report work/validation.json"
                    and not step.get("if") for step in jobs[job_name]["steps"]), name + ": unconditional complete validation required")
    if name == "release-vpm.yml":
        require(set(events) == {"workflow_dispatch", "workflow_run"}
                and events["workflow_run"] == {"workflows": ["Build release candidate"],
                                               "types": ["completed"], "branches": ["main"]},
                "Automatic beta publication must follow only completed main candidates")
        resolver = jobs["resolve-candidate"]
        require(resolver.get("if") == RESOLVE_GATE,
                "Only a successful same-repository main push candidate may resolve automatic beta inputs")
        require(resolver.get("permissions") == {"contents": "read", "actions": "read"},
                "Automatic beta resolution must remain read-only")
        require(jobs["release"].get("needs") == "resolve-candidate"
                and jobs["release"].get("if") == RELEASE_GATE,
                "Publication must require authenticated beta inputs or an explicit main dispatch")
        require(inputs.get("candidate_run_id", {}).get("required") is True, "Publication requires a successful candidate run")
        steps = jobs["release"]["steps"]
        runs = [step.get("run", "") for step in steps]
        gates = [step for step in steps if "Tools/verify-release-candidate.py" in step.get("run", "")]
        require(len(gates) == 1 and not gates[0].get("if"), "Unconditional candidate receipt gate required")
        require(steps.index(gates[0]) < next(i for i, step in enumerate(steps) if step.get("name") == "Publish release"),
                "Candidate verification must precede publication")
        require(any("Tools/run-validation.py" in run for run in runs), "Full publication validation missing")
        check_automatic_beta(workflow, jobs)
    if name == "build-listing.yml":
        require(set(events) == {"workflow_dispatch", "pull_request", "release"}
                and events["release"] == {"types": ["published", "released"]}
                and events["pull_request"] == PR_EVENTS,
                "Preserve the existing listing validation and approved publication events")
        require("listing-validation" in jobs, "Required listing-validation check must be preserved")
        require(jobs["changes"].get("if") == "github.event_name == 'pull_request'"
                and jobs["check-listing-builder"].get("if") == "github.event_name == 'pull_request' && needs.changes.outputs.relevant == 'true'"
                and jobs["check-listing-builder"].get("needs") == "changes"
                and jobs["listing-validation"].get("if") == "${{ always() && github.event_name == 'pull_request' }}"
                and jobs["listing-validation"].get("needs") == ["changes", "check-listing-builder"],
                "Preserve PR listing detection, builder and unconditional required gate")
        gate = jobs["build-listing"].get("if", "")
        require(gate == PAGES_GATE,
                "Pages manual deployment must target main or an authenticated published beta tag")
        require(workflow["concurrency"] == {"group": "listing-${{ github.event.pull_request.number || github.run_id }}",
                                            "cancel-in-progress": "${{ github.event_name == 'pull_request' }}"},
                "Do not replace pending publication workflows")
        require(jobs["build-listing"].get("concurrency") == {"group": "pages", "cancel-in-progress": False, "queue": "max"},
                "Preserve pending Pages deployments")
        check_mirror_publication(workflow, jobs["build-listing"])


def check_all(root=ROOT):
    files = {p.name: p for p in (root / ".github/workflows").iterdir()
             if p.suffix in {".yml", ".yaml"}}
    require(set(files) == WORKFLOWS, "Workflow inventory changed; review the trust and cost policy")
    for name, path in sorted(files.items()):
        check(name, load_workflow(path.read_text(encoding="utf-8")))


if __name__ == "__main__":
    check_all()
    print("Workflow trust/resource policy passed; standard Ubuntu, bounded jobs, pinned actions.")
