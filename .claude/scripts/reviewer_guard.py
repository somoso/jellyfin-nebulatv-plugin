"""PreToolUse hook for pr-reviewer: allows only read commands, the tests and post_review.py.

It is set in settings.json, not in the agent's own file, because hooks there are skipped in folders
that nobody has marked as trusted. Other agents and the main session are not affected.
"""
import json
import re
import shlex
import sys

POST = re.compile(
    r"python3 \.claude/scripts/post_review\.py \d+( --dry-run)? <<'REVIEW'\n(?P<body>.*)\nREVIEW\s*", re.DOTALL)
GIT_READS = {"diff", "log", "show", "status", "blame", "rev-parse"}
# Options that write files or run programs. Git accepts shortened names, so match on the start.
GIT_UNSAFE = ("--ou", "--ext", "--textc")
REF = re.compile(r"[\w./][\w./-]*")
# Outside single quotes, only characters that the shell passes on unchanged.
PLAIN = re.compile(r"[A-Za-z0-9_./:=,@%+^ -]*")
# jq can read environment variables, where tokens may be.
JQ_UNSAFE = re.compile(r"^\s*-|env", re.IGNORECASE)


def allowed(command):
    post = POST.fullmatch(command)
    if post:
        # A second terminator would end the text early and run what follows it.
        return "REVIEW" not in post["body"].split("\n")

    # Single-quoted text is inert. The rest must hold nothing that the shell would expand.
    if not PLAIN.fullmatch(re.sub(r"'[^']*'", "", command)):
        return False
    words = shlex.split(command)

    if words[:1] == ["git"]:
        if words[1:3] == ["fetch", "origin"]:
            return all(REF.fullmatch(word) for word in words[3:])
        return len(words) > 1 and words[1] in GIT_READS and not any(w.startswith(GIT_UNSAFE) for w in words[2:])

    if words[:2] == ["gh", "api"]:
        # Without a method or fields, gh sends a GET.
        rest = words[2:]
        paths = []
        while rest:
            word = rest.pop(0)
            if word in ("--jq", "-q") and rest:
                if JQ_UNSAFE.search(rest.pop(0)):
                    return False
            elif word != "--paginate":
                paths.append(word)
        return len(paths) == 1 and re.match(r"/?repos/", paths[0]) is not None

    return words in (["dotnet", "test"], ["dotnet", "test", "--no-restore"])


def main():
    call = json.load(sys.stdin)
    if call.get("agent_type") != "pr-reviewer":
        return
    try:
        ok = allowed(call["tool_input"]["command"].strip())
    except Exception:  # Anything unreadable is refused.
        ok = False
    if not ok:
        print("Blocked: pr-reviewer may only read, run `dotnet test` and post through post_review.py. "
              "Run one command at a time, without pipes, using single quotes.", file=sys.stderr)
        sys.exit(2)


if __name__ == "__main__":
    main()
