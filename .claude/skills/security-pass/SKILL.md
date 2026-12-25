---
name: security-pass
description: Runs a security review of this repository, has the coder agent fix what it finds in a pull request, and has the reviewer agent check the result. With a pull request number, only runs the review and fix rounds on it.
argument-hint: "[pull request number | part of the code to audit]"
disable-model-invocation: true
---
Target: $ARGUMENTS (empty means the whole code base)

Run these agents one at a time, in this checkout, and wait for each. They don't share your conversation, so give each one everything it needs. Pass findings on word for word.

1. **Prepare.** The checkout must have no uncommitted changes; if it has, stop and ask. For a pull request number, check that it is open and its branch is in this repository, not a fork. Then check that branch out, take the requirements from its description and feedback, and go to step 4. Otherwise start from the latest `main`, on the branch this session was told to use or a new `claude/security-<date>`.
2. **Find.** Run `security-reviewer` on the target. If it reports no issues, tell the user and stop.
3. **Fix.** Run `coder` with the full findings and the branch name. If it pushed changes, open a pull request into `main` that lists what was fixed and declined. The repository is public: leave out steps for attacking the released version. Running this skill is the user's request for that pull request.
4. **Check.** Run `pr-reviewer` with the pull request number and the full requirements, including the coder's reasons for anything declined.
5. **Repeat.** If it posted anything, run `coder` with the pull request number, the branch and the review, then go back to step 4. Stop after three checks, or earlier if the same point comes back unchanged.

Never approve or merge, and don't publish a release. Finish by telling the user: the pull request link, each issue and its state, points the agents disagree on, unconfirmed findings, and that the decision to merge is theirs.
