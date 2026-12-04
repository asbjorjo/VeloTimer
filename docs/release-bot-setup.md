# Release bot setup

The publish workflows push commits and tags back to the repository:

- [publish.yml](../.github/workflows/publish.yml) pushes the `chore(release): …` commit (csproj versions, CHANGELOG.md), the `chore(charts): set image tag to …` commit and the `v<version>` tag to the branch it published from (`develop` for alpha builds).
- [charts-publish.yml](../.github/workflows/charts-publish.yml) pushes the `chore(charts): release charts …` commit to `master`.
- [production-release.yml](../.github/workflows/production-release.yml) merges `master` back into `develop` after a stable release (`chore(release): merge … from master into develop`).

The built-in `GITHUB_TOKEN` can't bypass a branch ruleset. Once `develop` and `master` require pull requests and passing checks (see [ci-plan.md](ci-plan.md)), those pushes would be rejected. The fix is a small GitHub App, owned by you and installed only on this repository. The workflows ask it for a token that lasts an hour, push with that token, and the ruleset lets the app through.

Until the app is configured, the workflows keep using `GITHUB_TOKEN`, so this change does nothing on its own.

## 1. Create the app

1. Open <https://github.com/settings/apps/new> (your account, not an organization).
2. **GitHub App name**: something unique, for example `velotime-release-bot`. The name is shown as the author of pushes in the branch history and ruleset bypass log.
3. **Homepage URL**: `https://github.com/asbjorjo/VeloTimer`.
4. **Webhook**: untick **Active**. The app receives no events.
5. **Permissions → Repository permissions**:
   - **Contents**: Read and write.
   - Leave everything else at *No access*. (*Metadata: Read-only* is added automatically.)
6. **Where can this GitHub App be installed?**: *Only on this account*.
7. Click **Create GitHub App**.

## 2. Get the app ID and a private key

1. On the app's settings page (General), note the **App ID** (a number, not the Client ID).
2. Under **Private keys**, click **Generate a private key**. A `.pem` file downloads.

## 3. Install the app on VeloTimer

1. In the app's settings, open **Install App** in the left menu and click **Install** next to your account.
2. Choose **Only select repositories**, pick `asbjorjo/VeloTimer`, and click **Install**.

## 4. Store the ID and key in the repository

In `asbjorjo/VeloTimer` → **Settings → Secrets and variables → Actions**:

- **Variables** tab → **New repository variable**: name `RELEASE_BOT_APP_ID`, value the App ID.
- **Secrets** tab → **New repository secret**: name `RELEASE_BOT_PRIVATE_KEY`, value the whole content of the `.pem` file, including the `-----BEGIN` and `-----END` lines.

Or with the GitHub CLI:

```sh
gh variable set RELEASE_BOT_APP_ID --repo asbjorjo/VeloTimer --body <app-id>
gh secret set RELEASE_BOT_PRIVATE_KEY --repo asbjorjo/VeloTimer < path/to/key.pem
```

Then delete the downloaded `.pem` file. A new key can be generated at any time.

The ID is a variable rather than a secret because the workflows check it to decide whether to use the app (`if: vars.RELEASE_BOT_APP_ID != ''`). Secrets can't be read in an `if`.

## 5. Let the app bypass the rulesets

For each ruleset that protects a branch the workflows push to (today the `main` ruleset on the default branch `master`; and the `devel` ruleset on `develop`):

1. **Settings → Rules → Rulesets** → open the ruleset.
2. Under **Bypass list**, click **Add bypass**, choose the app under *Apps*, and keep it at **Always allow**.
3. **Save changes**.

Only the bot bypasses the ruleset. Your own pushes and pull requests stay under its rules. You can add yourself (Repository admin) as well, for emergencies.

## 6. Check that it works

On the next `feat`/`fix` merge into `develop`:

- The **Publish** job's *Create release bot token* step runs instead of being skipped, and *Push version commit and tag* and *Push chart image tag* succeed.
- The pushed commits trigger **Development Release** again (pushes made with an app token trigger workflows, unlike `GITHUB_TOKEN` pushes). That run is skipped because the pusher is the release bot (`github.actor` is `velotime-release-bot[bot]`), so publishing doesn't loop. If you give the app another name, update the check in development-release.yml.

## Maintenance

- **Rotate the key**: generate a new private key, update `RELEASE_BOT_PRIVATE_KEY`, then delete the old key on the app page.
- **`privateKey option is required`** in *Create release bot token*: the variable is set but the job can't see the secret. Check that `RELEASE_BOT_PRIVATE_KEY` is under the **Secrets** tab (not Variables), and that a workflow calling `publish.yml` passes `secrets: inherit` (a called workflow gets no secrets otherwise). Then re-run the failed Development Release.
- **Turn it off**: delete the `RELEASE_BOT_APP_ID` variable. The workflows go back to `GITHUB_TOKEN`, and pushes to protected branches fail again.
- **Scope**: anyone who can edit workflows in this repository can use the key, so keep the app installed on this repository only, with Contents permission only. Workflows triggered by pull requests from forks never see the secret.
