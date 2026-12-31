# Internal test environment

Automated deployment of RadPlan Studio to a single cloud VM for internal testing (F1.6).

**INTERNAL TEST ENVIRONMENT ONLY.** This environment hosts synthetic or de-identified data
only and must never contain PHI (real patient data). It is an explicit exemption from the
controlled clinical release pipeline ([controlled deployment](../../docs/engineering/controlled-deployment.md)):
the `candidate → verified → approved → site_qualified → activated` promotion flow does **not**
apply here. The exemption is valid only because this tooling cannot serve as a clinical
channel: the deploy workflow holds no registry or release credentials, never invokes
`deployment/release/promote.mjs`, and deploys only to the single host named by the
`TESTENV_*` secrets. See the [F1.6 entry review](../../docs/WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.6-internal-test-environment-deployment/entry-review.md)
and [threat model T-20](../../docs/security/threat-model.md).

## Components

| File | Purpose |
|---|---|
| `docker-compose.yml` | Server container + PostgreSQL 16 stack; credentials, keys, ports and image reference injected from `.env`; PostgreSQL is reachable only on the compose-internal network. |
| `.env.example` | Template for the on-host `.env`; copy and fill in real values. Never commit the populated file. |
| `deploy.sh` | Deploy/rollback script: `--tar` (docker load) or `--tag` → compose up → poll `/health/ready` → on success atomically record the tag → on failure automatically redeploy the previous good tag. Also runnable as `--rollback`. |
| `.github/workflows/deploy-testenv.yml` | GitHub Actions pipeline: after CI succeeds on `main` (or manual dispatch), build the image from the CI-gated Dockerfile, transfer it over SSH and run `deploy.sh`. |

## One-time target host initialization

Engineering assumes any SSH-reachable Linux host (Ubuntu/Debian assumed in examples); the
cloud vendor is a procurement decision and does not change this checklist.

1. **Install Docker Engine + compose plugin** (Docker Engine 24+ recommended):

   ```bash
   curl -fsSL https://get.docker.com | sh
   sudo usermod -aG docker <deploy-user>   # or keep sudo and use a dedicated account
   docker compose version                  # plugin must be available
   ```

2. **Create the compose directory** (default `/opt/radplan-testenv`; override with
   `TESTENV_COMPOSE_DIR` as a repository variable/secret):

   ```bash
   sudo mkdir -p /opt/radplan-testenv
   sudo chown <deploy-user>:<deploy-user> /opt/radplan-testenv
   ```

   The deploy workflow copies `docker-compose.yml` and `deploy.sh` into this directory on
   every deployment, so only `.env` and the `.deploy-state/` directory (created by
   `deploy.sh`) persist between deployments.

3. **Create `.env`** from `.env.example` and fill in real values:

   ```bash
   cd /opt/radplan-testenv
   cp .env.example .env    # after the first workflow run has copied the template, or scp it
   # generate secrets, e.g.:
   #   openssl rand -base64 24          (RADPLAN_DB_PASSWORD)
   #   openssl rand -base64 32          (RADPLAN_AUTH_SIGNING_KEY, RADPLAN_ARTIFACT_ACCESS_KEY)
   chmod 600 .env
   ```

4. **Firewall / cloud security group**: allow inbound only
   - SSH (TCP 22, ideally restricted to the GitHub Actions IP ranges or a bastion),
   - the server port (`RADPLAN_SERVER_PORT`, default 8080) **only if** external tester
     access is required; the default compose binding is `127.0.0.1`, so remote access then
     works over an SSH tunnel (`ssh -L 8080:127.0.0.1:8080 <host>`), which is the
     recommended configuration.
   - Do **not** expose PostgreSQL; the compose stack publishes no PostgreSQL port.

5. **SSH account least privilege** (recommended): a dedicated account (e.g. `radplan-deploy`)
   that owns the compose directory, is in the `docker` group and has shell access — no sudo.
   If sudo is unavoidable, restrict it to the specific docker/compose commands. Add the
   public key of a dedicated deploy key pair; store the private key only in
   `TESTENV_SSH_KEY`. Rotate the key when team membership changes.

6. **Host key pinning (recommended)**: capture the host public key once from a trusted
   channel and store it in the optional `TESTENV_KNOWN_HOSTS` secret (output of
   `ssh-keyscan -p <port> <host>`, ideally run from a trusted network and verified
   out-of-band). Without it, the workflow performs a trust-on-first-use keyscan at deploy
   time and logs a warning — acceptable for an ephemeral test host, not for anything
   clinical.

## GitHub Secrets and variables

| Name | Type | Required | Purpose |
|---|---|---|---|
| `TESTENV_HOST` | Secret | Yes (to deploy) | Public IP or DNS name of the test VM. |
| `TESTENV_PORT` | Secret | No | SSH port (defaults to `22`). |
| `TESTENV_USER` | Secret | Yes (to deploy) | SSH account name on the VM. |
| `TESTENV_SSH_KEY` | Secret | Yes (to deploy) | Private key of the dedicated deploy key pair (PEM format). |
| `TESTENV_KNOWN_HOSTS` | Secret | No | Pinned host key(s) (`ssh-keyscan` output). Falls back to logged trust-on-first-use keyscan. |
| `TESTENV_COMPOSE_DIR` | Variable or Secret | No | Compose directory on the VM (defaults to `/opt/radplan-testenv`). |

Until `TESTENV_HOST`/`TESTENV_USER`/`TESTENV_SSH_KEY` are configured, the pipeline's guard
job **skips deployment with an explanatory job summary and the run stays green** — an
unprovisioned test host never breaks the merge pipeline.

Never store production/clinical credentials, registry credentials or release signing keys in
this workflow's secrets.

## Deploy / rollback runbook

- **Automatic:** every successful CI run on `main` triggers the pipeline; the job summary
  records the deployed image tag (short commit SHA), commit and health-check outcome.
- **Manual dispatch:** run the "Deploy test environment" workflow from the Actions tab.
- **Manual deploy on the host:** `scp` an image archive (built with
  `docker save radplan-server:<tag> | gzip > image.tar.gz`) to the host, then
  `cd /opt/radplan-testenv && ./deploy.sh --tar image.tar.gz` (or `--tag <reference>` for an
  image already loaded).
- **Automatic rollback:** if the new image fails `/health/ready` within the timeout,
  `deploy.sh` redeploys the previous recorded-good tag and exits non-zero; the workflow then
  emits rollback guidance and fails visibly.
- **Manual rollback:** `ssh <host> 'cd /opt/radplan-testenv && ./deploy.sh --rollback'`.
- **State inspection:** `/opt/radplan-testenv/.deploy-state/current-tag` and
  `previous-tag` hold the last verified-good and prior tags (written atomically via temp
  file + rename). Exit codes: `0` success, `1` deploy/health failure (rollback attempted),
  `2` rollback itself failed (manual intervention), `3` usage/configuration error.

## Synthetic data policy

This environment must contain only synthetic or de-identified data. Use the T1.4.4 governed
tooling as the source of synthetic fixtures and their vocabulary:
`tools/ci/generate-clinical-fixtures.mjs` (deterministic synthetic, PHI-free fixtures) and
`tools/ci/datasets.mjs` (dataset manifest/index governance,
[docs/engineering/test-dataset-governance.md](../../docs/engineering/test-dataset-governance.md)).

TODO (blocked on F2): seeding synthetic clinical records into the test PostgreSQL database —
the clinical data schema does not exist until F2.1–F2.5 land. Until then the database
contains only the platform schema created by startup migrations. Do not import DICOM folders
or any real data exports into this environment.

## Known limitations

- Single VM, single compose stack; no blue-green/canary, no autoscaling, no multi-host
  topology (`deployment/on-prem` remains the placeholder for qualified site deployments).
- No TLS termination or reverse proxy is provisioned by this feature; the server binds to
  loopback by default and remote access is via SSH tunnel (add a TLS proxy as a follow-up if
  broader access is needed).
- The runtime container has no curl/wget by design, so there is no container-level server
  healthcheck; `deploy.sh` polling `/health/ready` from the host is the authoritative gate.
- No automated monitoring/alerting or log retention on the test host; the F1.5
  observability samples (`deployment/observability/`) can be added later.
- Image retention is manual: old `radplan-server:<sha>` images stay on the VM for rollback;
  prune them periodically (`docker image prune`) keeping at least `current-tag` and
  `previous-tag`.
- Live end-to-end deployment evidence (real VM, real SSH transfer) is a feature release
  gate pending cloud procurement; CI currently proves the workflow/tooling shape and the
  deploy script behaviour.
